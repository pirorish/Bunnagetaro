using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Views;

/// <summary>スクショモード（throw_mode = mark。修正J226）の書き込みの層。窓の中の解答欄に重ね、撮った画像を撮った場所に同じ大きさで出す。
/// ただの左ドラッグは窓を動かす（MoveRequested）。Shift を押しながらの左ドラッグか、右クリックの「ペン」の間の左ドラッグで線を引く。
/// 文字は右クリックの「文字を追加」で箱を置き、箱はドラッグで動かし、四隅で大きさ（文字の大きさも一緒に）を変え、Delete で消す。
/// 太さ・色・元に戻す（Ctrl+Z）・コピーは右クリックから。描き出しは撮った時の画素の大きさのまま</summary>
internal sealed class MarkSurface : Canvas
{
    /// <summary>選べる色（赤・黄・青・黒）</summary>
    internal static readonly Color[] Colors =
    {
        Color.FromRgb(0xE5, 0x39, 0x35), Color.FromRgb(0xFD, 0xD8, 0x35), Color.FromRgb(0x1E, 0x88, 0xE5), Color.FromRgb(0x21, 0x21, 0x21),
    };

    /// <summary>太さ（中の太さに掛ける倍率。細・中・太）</summary>
    internal static readonly double[] WidthScales = { 0.5, 1.0, 2.0 };

    private readonly BitmapSource _src;
    private readonly double _scale;      // 画素 / DIP
    private readonly Canvas _art;        // 画像・線・文字を重ねた物（描き出す時はこれを写す）
    private readonly Canvas _strokes;
    private readonly Canvas _texts;
    private readonly List<UIElement> _history = new();
    private Point _artPos;                // 書く所の左上（この層の中の DIP）
    private int _colorIndex;
    private int _widthIndex = 1;
    private bool _penMode;
    private MarkText? _selected;

    // 押している間の動き
    private enum Drag { None, Pen, Move, Corner }
    private Drag _drag;
    private Polyline? _line;
    private MarkText? _dragBox;
    private int _corner;                 // 0=左上 1=右上 2=左下 3=右下 4=左の縁 5=右の縁（修正J228）
    private Point _dragStart;
    private Rect _boxStart;
    private double _fontStart;
    private Point _menuAt;

    private bool _changePending;

    /// <summary>ただの左ドラッグで、窓を動かしたい（キャプチャ窓ごと動かすのは解答欄の窓の仕事）</summary>
    internal event Action? MoveRequested;
    /// <summary>右クリックの「画像をコピー」（false）・「パスをコピー」（true）。修正J227</summary>
    internal event Action<bool>? CopyRequested;
    /// <summary>書き込みが変わった（線を引いた・文字を打ち終えた・動かした・消した・元に戻した）。続けて変わった時は1回にまとめる。
    /// 画像の自動コピー（修正J225）に使う</summary>
    internal Action<BitmapSource>? Changed { get; set; }
    /// <summary>書き込んだ時に OFF なら、通知の予約と画像の描き出しを省く（修正J229）</summary>
    internal Func<bool>? AutoCopyEnabled { get; set; }

    internal bool PenMode => _penMode;
    internal Color CurrentColor => Colors[_colorIndex];
    internal int ColorIndex => _colorIndex;
    internal int WidthIndex => _widthIndex;
    internal int HistoryCount => _history.Count;
    internal Canvas Strokes => _strokes;
    internal Canvas Texts => _texts;
    internal MarkText? Selected => _selected;
    internal Point ArtPos => _artPos;
    internal BitmapSource Source => _src;

    /// <param name="src">撮った画像</param>
    /// <param name="pixelsPerDip">画面の倍率</param>
    /// <param name="offsetPx">この層の左上から、撮った範囲の左上までの物理px（キャプチャ窓の縁の太さ）</param>
    internal MarkSurface(BitmapSource src, double pixelsPerDip, int offsetPx = 0)
    {
        _src = src;
        _scale = pixelsPerDip > 0 ? pixelsPerDip : 1.0;
        Name = "MarkSurface";
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Background = null;   // 画像の外は素通し（下のキャプチャ窓が受ける）
        double w = src.PixelWidth / _scale, h = src.PixelHeight / _scale;
        var img = new Image { Source = src, Stretch = Stretch.Fill, Width = w, Height = h };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);   // 撮った時と同じ大きさなので画素のまま
        _strokes = new Canvas { Width = w, Height = h, IsHitTestVisible = false, Name = "MarkStrokes" };
        _texts = new Canvas { Width = w, Height = h, Name = "MarkTexts" };
        _art = new Canvas { Width = w, Height = h, ClipToBounds = true, Background = Brushes.Transparent, SnapsToDevicePixels = true };
        _art.Children.Add(img);
        _art.Children.Add(_strokes);
        _art.Children.Add(_texts);
        _artPos = new Point(offsetPx / _scale, offsetPx / _scale);
        SetLeft(_art, _artPos.X);
        SetTop(_art, _artPos.Y);
        Children.Add(_art);

        _art.PreviewMouseLeftButtonDown += OnDown;
        _art.PreviewMouseMove += OnMove;
        _art.PreviewMouseLeftButtonUp += OnUp;
        _art.LostMouseCapture += (_, _) => EndDrag();
        _art.MouseRightButtonUp += OnRightUp;
        PreviewKeyDown += OnKey;
        PreviewKeyUp += (_, _) => SyncCursor();
    }

    // ---------------- 太さ・色・ペン ----------------

    /// <summary>中の太さ（短い辺の 0.6%、3〜12 DIP）</summary>
    internal static double BaseWidth(double w, double h) => Math.Clamp(Math.Min(w, h) * 0.006, 3, 12);

    internal double PenWidth => Math.Max(1.5, BaseWidth(_art.Width, _art.Height) * WidthScales[_widthIndex]);

    /// <summary>置く文字の大きさの初め（短い辺の 4%、14〜40 DIP）</summary>
    internal static double TextSize(double w, double h) => Math.Clamp(Math.Min(w, h) * 0.04, 14, 40);

    internal void SetPenMode(bool on)
    {
        _penMode = on;
        if (on) Select(null);
        SyncCursor();
    }

    internal void SetColor(int i)
    {
        _colorIndex = Math.Clamp(i, 0, Colors.Length - 1);
        if (_selected is { } box)
        {
            box.SetColor(CurrentColor);
            NotifyChanged();
        }
    }

    internal void SetWidth(int i) => _widthIndex = Math.Clamp(i, 0, WidthScales.Length - 1);

    /// <summary>線を引くか（ペンを選んでいるか、Shift を押している）。Shift は窓が前に無くても分かるよう、今のキーの状態で見る</summary>
    private bool PenWanted => _penMode || ShiftDown();

    internal Func<bool> ShiftDown { get; set; } = static () => (Native.GetAsyncKeyState(0x10) & 0x8000) != 0;

    private void SyncCursor() => _art.Cursor = PenWanted ? Cursors.Pen : Cursors.SizeAll;

    // ---------------- 押す・動かす・離す ----------------

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(_art);
        // 文字の箱の上（文字の欄は欄に任せる。縁と四隅は動かす・大きさを変える）
        if (!PenWanted && FindBox(e.OriginalSource as DependencyObject) is { } box && _texts.Children.Contains(box))
        {
            int corner = box.CornerAt(e.GetPosition(box));
            bool onText = box.IsOverText(e.OriginalSource as DependencyObject);
            Select(box);
            if (onText && corner < 0) return;   // 文字を打つ・選ぶ
            // 縁・四隅: パワポと同じく、打つのをやめて箱を選んだ状態にする（Delete で箱が消える。修正J227）。
            // 打ち始める前の空の箱は、入力を奪うと消えてしまうので、そのままにする
            if (box.Box.Text.Trim().Length > 0) Focus();
            BeginBoxDrag(box, corner, p);
            e.Handled = true;
            return;
        }
        Focus();
        if (PenWanted)
        {
            Select(null);
            _line = new Polyline
            {
                Stroke = new SolidColorBrush(CurrentColor),
                StrokeThickness = PenWidth,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            };
            _line.Points.Add(p);
            _line.Points.Add(p);   // 点を1つ押しただけでも丸が残る
            _strokes.Children.Add(_line);
            _drag = Drag.Pen;
            _art.CaptureMouse();
            e.Handled = true;
            return;
        }
        // 何も無い所: 選びを外して、窓を動かす
        Select(null);
        e.Handled = true;
        MoveRequested?.Invoke();
    }

    private void BeginBoxDrag(MarkText box, int corner, Point p)
    {
        if (!_texts.Children.Contains(box)) return;
        _dragBox = box;
        _corner = corner;
        _drag = corner < 0 ? Drag.Move : Drag.Corner;
        _dragStart = p;
        _boxStart = new Rect(GetLeft(box), GetTop(box), box.ActualWidth, box.ActualHeight);
        _fontStart = box.Box.FontSize;
        _art.CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_drag == Drag.None) { SyncCursor(); return; }
        var p = e.GetPosition(_art);
        if (_drag == Drag.Pen && _line is not null)
        {
            var last = _line.Points[^1];
            if ((p - last).LengthSquared >= 0.5) _line.Points.Add(p);
        }
        else if (_drag == Drag.Move && _dragBox is { } mb)
        {
            var d = p - _dragStart;
            SetLeft(mb, _boxStart.X + d.X);
            SetTop(mb, _boxStart.Y + d.Y);
        }
        else if (_drag == Drag.Corner && _dragBox is { } rb)
        {
            if (_corner >= 4) ResizeWidth(rb, _corner, _boxStart, (p - _dragStart).X);
            else ResizeBox(rb, _corner, _boxStart, _fontStart, p - _dragStart);
        }
        e.Handled = true;
    }

    /// <summary>左右の縁のつまみ（4=左・5=右）を引いた分だけ、箱の幅（1行の長さ）だけを変える。文字の大きさは変えず、折り返しが変わる。
    /// 反対の縁は動かさない（修正J228）</summary>
    internal static void ResizeWidth(MarkText box, int side, Rect start, double dx)
    {
        double minW = box.Box.FontSize + 2 * MarkText.Pad;
        double nw = Math.Max(minW, start.Width + (side == 5 ? dx : -dx));
        box.Width = nw;
        if (side == 4) SetLeft(box, start.X + start.Width - nw);
    }

    /// <summary>四隅を引いた分だけ、箱と文字を同じ割合で大きく・小さくする（反対の隅は動かさない）</summary>
    internal static void ResizeBox(MarkText box, int corner, Rect start, double fontStart, Vector d)
    {
        double sx = corner is 1 or 3 ? 1 : -1, sy = corner is 2 or 3 ? 1 : -1;
        double w0 = Math.Max(1, start.Width), h0 = Math.Max(1, start.Height);
        double s = ((w0 + sx * d.X) / w0 + (h0 + sy * d.Y) / h0) / 2;
        s = Math.Clamp(s, 6 / Math.Max(1, fontStart), 20);
        // 文字の外の余白（掴む所）は大きさを変えない。中の文字の欄だけを同じ割合にする（縮めても折り返しが変わらない）
        double pad2 = 2 * MarkText.Pad;
        double nw = Math.Max(1, w0 - pad2) * s + pad2;
        box.Box.FontSize = fontStart * s;
        box.Box.MinWidth = box.Box.FontSize;
        box.Width = nw;
        box.Measure(new Size(nw, double.PositiveInfinity));
        double nh = box.DesiredSize.Height > 0 ? box.DesiredSize.Height : (h0 - pad2) * s + pad2;
        SetLeft(box, sx < 0 ? start.X + w0 - nw : start.X);
        SetTop(box, sy < 0 ? start.Y + h0 - nh : start.Y);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag == Drag.None) return;
        e.Handled = true;
        EndDrag();
    }

    private void EndDrag()
    {
        var was = _drag;
        _drag = Drag.None;
        if (_art.IsMouseCaptured) _art.ReleaseMouseCapture();
        if (was == Drag.Pen && _line is not null)
        {
            _history.Add(_line);
            _line = null;
            NotifyChanged();
        }
        else if (was is Drag.Move or Drag.Corner)
        {
            _dragBox = null;
            NotifyChanged();
        }
        SyncCursor();
    }

    private static MarkText? FindBox(DependencyObject? d)
    {
        while (d is not null)
        {
            if (d is MarkText m) return m;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    // ---------------- 文字の箱 ----------------

    /// <summary>p（書く所の DIP）に文字の箱を置いて、打てるようにする</summary>
    internal MarkText AddText(Point p, string text = "")
    {
        SetPenMode(false);
        double fs = TextSize(_art.Width, _art.Height);
        var box = new MarkText(text, fs, CurrentColor);
        SetLeft(box, Math.Clamp(p.X - MarkText.Pad, 0, Math.Max(0, _art.Width - fs)));
        SetTop(box, Math.Clamp(p.Y - fs * 0.6 - MarkText.Pad, 0, Math.Max(0, _art.Height - fs)));
        box.Box.LostKeyboardFocus += (_, _) =>
        {
            if (!_texts.Children.Contains(box)) return;
            if (box.Box.Text.Trim().Length == 0) { RemoveBox(box, record: true); return; }   // 空のまま離れたら消す（打った文字を消した時もあるので知らせる）
            NotifyChanged();   // 打ち終えた
        };
        _texts.Children.Add(box);
        _history.Add(box);
        Select(box);
        box.Box.Focus();
        Keyboard.Focus(box.Box);
        return box;
    }

    internal void Select(MarkText? box)
    {
        if (_selected == box) return;
        var old = _selected;
        _selected = box;
        old?.SetSelected(false);
        box?.SetSelected(true);
        // 空のまま選びを外したら消す
        if (old is not null && _texts.Children.Contains(old) && old.Box.Text.Trim().Length == 0) RemoveBox(old, record: true);
    }

    private void RemoveBox(MarkText box, bool record)
    {
        _texts.Children.Remove(box);
        _history.Remove(box);
        if (_selected == box) _selected = null;
        if (record) NotifyChanged();
    }

    /// <summary>選んでいる箱を消す（Delete）</summary>
    internal bool DeleteSelected()
    {
        if (_selected is not { } box) return false;
        RemoveBox(box, record: true);
        Focus();
        return true;
    }

    // ---------------- 元に戻す ----------------

    /// <summary>1つ前の書き込み（線1本か文字の箱1つ）を消す</summary>
    internal void Undo()
    {
        if (_history.Count == 0) return;
        var last = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        if (last is Polyline pl) _strokes.Children.Remove(pl);
        else if (last is MarkText mt)
        {
            _texts.Children.Remove(mt);
            if (_selected == mt) _selected = null;
        }
        NotifyChanged();
    }

    // ---------------- キー ----------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        SyncCursor();
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool inText = _selected is { } sb && sb.Box.IsKeyboardFocusWithin;
        if (e.Key == Key.Escape)
        {
            // やめる物がある時だけ受ける（無ければ今まで通り、設定によってはキャプチャ窓を閉じる）
            if (inText) Focus();                 // 打つのをやめる（箱は選んだまま。Delete で消せる）
            else if (_penMode) SetPenMode(false);
            else if (_selected is not null) Select(null);
            else return;
            e.Handled = true;
            return;
        }
        if (inText) return;   // 文字の欄の中の Ctrl+Z・Delete などは欄に任せる
        if (ctrl && e.Key == Key.Z) { Undo(); e.Handled = true; }
        else if (e.Key == Key.Delete && DeleteSelected()) e.Handled = true;
    }

    // ---------------- 右クリック ----------------

    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag != Drag.None) return;
        _menuAt = e.GetPosition(_art);
        var menu = BuildMenu();
        menu.PlacementTarget = _art;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>右クリックのメニュー（ペン・文字を追加・太さ・色・元に戻す・コピー）</summary>
    internal ContextMenu BuildMenu()
    {
        var m = new ContextMenu { Name = "MarkMenu" };
        var pen = new MenuItem { Header = Lang.T("ペン", "Pen"), IsCheckable = true, IsChecked = _penMode, Name = "MarkMenuPen", InputGestureText = Lang.T("Shift+ドラッグ", "Shift+drag") };
        pen.Click += (_, _) => SetPenMode(!_penMode);
        m.Items.Add(pen);
        var text = new MenuItem { Header = Lang.T("文字を追加", "Add text"), Name = "MarkMenuText" };
        text.Click += (_, _) => AddText(_menuAt);
        m.Items.Add(text);
        m.Items.Add(new Separator());

        var width = new MenuItem { Header = Lang.T("太さ", "Width"), Name = "MarkMenuWidth" };
        string[] wn = { Lang.T("細", "Thin"), Lang.T("中", "Medium"), Lang.T("太", "Thick") };
        for (int i = 0; i < wn.Length; i++)
        {
            int k = i;
            var it = new MenuItem { Header = wn[i], IsCheckable = true, IsChecked = _widthIndex == i };
            it.Click += (_, _) => SetWidth(k);
            width.Items.Add(it);
        }
        m.Items.Add(width);
        var color = new MenuItem { Header = Lang.T("色", "Color"), Name = "MarkMenuColor" };
        string[] cn = { Lang.T("赤", "Red"), Lang.T("黄", "Yellow"), Lang.T("青", "Blue"), Lang.T("黒", "Black") };
        for (int i = 0; i < cn.Length; i++)
        {
            int k = i;
            var it = new MenuItem
            {
                Header = cn[i], IsCheckable = true, IsChecked = _colorIndex == i,
                Icon = new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(Colors[i]), Stroke = Brushes.Gray, StrokeThickness = 1 },
            };
            it.Click += (_, _) => SetColor(k);
            color.Items.Add(it);
        }
        m.Items.Add(color);
        m.Items.Add(new Separator());

        var undo = new MenuItem { Header = Lang.T("元に戻す", "Undo"), InputGestureText = "Ctrl+Z", IsEnabled = _history.Count > 0, Name = "MarkMenuUndo" };
        undo.Click += (_, _) => Undo();
        m.Items.Add(undo);
        // コピーは画像とパスに分ける（ターミナルのエージェントは画像があると画像を貼るので、パスは文字だけで入れる。修正J227）
        var copy = new MenuItem { Header = Lang.T("画像をコピー", "Copy image"), Name = "MarkMenuCopy" };
        copy.Click += (_, _) => CopyRequested?.Invoke(false);
        m.Items.Add(copy);
        var copyPath = new MenuItem { Header = Lang.T("パスをコピー", "Copy path"), Name = "MarkMenuCopyPath" };
        copyPath.Click += (_, _) => CopyRequested?.Invoke(true);
        m.Items.Add(copyPath);
        return m;
    }

    // ---------------- 窓の縁で大きさを変えた時 ----------------

    /// <summary>窓の左上が動いた（縁で大きさを変えた）。画像は撮った時の画面の位置に残す</summary>
    internal void ShiftOrigin(int dxPx, int dyPx)
    {
        _artPos = new Point(_artPos.X - dxPx / _scale, _artPos.Y - dyPx / _scale);
        SetLeft(_art, _artPos.X);
        SetTop(_art, _artPos.Y);
    }

    // ---------------- 自動コピー・描き出し ----------------

    private void NotifyChanged()
    {
        if (Changed is null || _changePending || AutoCopyEnabled?.Invoke() == false) return;
        _changePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _changePending = false;
            if (Changed is not { } cb) return;
            try { cb(Render()); }
            catch (Exception ex) { AppLog.Error("mark: 自動コピーの描き出しに失敗", ex); }
        });
    }

    /// <summary>画像・線・文字を重ねて、撮った時の画素の大きさで描き出す（96dpi・凍結済み）。選びの枠は描かない</summary>
    internal BitmapSource Render()
    {
        var sel = _selected;
        sel?.SetSelected(false);
        try
        {
            double w = _art.Width, h = _art.Height;
            if (_art.ActualWidth <= 0)
            {
                // まだ並べていない（テストなど）
                _art.Measure(new Size(w, h));
                _art.Arrange(new Rect(0, 0, w, h));
            }
            _art.UpdateLayout();
            var rtb = new RenderTargetBitmap(_src.PixelWidth, _src.PixelHeight, 96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                dc.DrawRectangle(new VisualBrush(_art)
                {
                    Viewbox = new Rect(0, 0, w, h), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill,
                }, null, new Rect(0, 0, w, h));
            rtb.Render(dv);
            int stride = rtb.PixelWidth * 4;
            var buf = new byte[stride * rtb.PixelHeight];
            rtb.CopyPixels(buf, stride, 0);
            var outBmp = BitmapSource.Create(rtb.PixelWidth, rtb.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, buf, stride);
            outBmp.Freeze();
            return outBmp;
        }
        finally { sel?.SetSelected(true); }
    }

    /// <summary>「画像をコピー」のクリップボードの中身。画像（PNG と Bitmap）と、path があればファイル（パスの文字は入れない。
    /// 文字があると、貼る所によっては画像でなく文字が貼られる。修正J227）</summary>
    internal static DataObject BuildClipData(BitmapSource img, string? path)
    {
        var data = new DataObject();
        var ms = new MemoryStream();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        enc.Save(ms);
        ms.Position = 0;
        data.SetData("PNG", ms);
        data.SetData(DataFormats.Bitmap, img);
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
            data.SetFileDropList(new StringCollection { path });
        return data;
    }

    /// <summary>「パスをコピー」のクリップボードの中身。パスの文字だけ（ターミナルに貼るとパスになる）</summary>
    internal static DataObject BuildPathData(string path)
    {
        var data = new DataObject();
        data.SetText(path, TextDataFormat.UnicodeText);
        return data;
    }
}

/// <summary>スクショモードの文字の箱。選んでいる間は点線の枠と四隅・左右の縁の印が出る。縁（文字の外の余白）を押して動かし、
/// 四隅で文字ごと大きさを、左右の縁の印で幅（折り返し）だけを変える</summary>
internal sealed class MarkText : Grid
{
    /// <summary>文字の外の余白（掴んで動かす所）</summary>
    internal const double Pad = 6;
    private const double Handle = 8;

    internal TextBox Box { get; }
    private readonly Rectangle _frame;
    private readonly Rectangle[] _handles = new Rectangle[6];

    internal MarkText(string text, double fontSize, Color c)
    {
        Background = Brushes.Transparent;   // 余白も押せるように
        Box = new TextBox
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = FontWeights.Bold,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinWidth = fontSize,
            Padding = new Thickness(0),
            Margin = new Thickness(Pad),
            Effect = new DropShadowEffect { Color = System.Windows.Media.Colors.White, BlurRadius = 3, ShadowDepth = 0, Opacity = 1 },   // どんな地でも読める縁取り
        };
        SetColor(c);
        Children.Add(Box);
        _frame = new Rectangle { Stroke = Brushes.DimGray, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 2 }, IsHitTestVisible = false };
        Children.Add(_frame);
        for (int i = 0; i < 4; i++)
        {
            _handles[i] = new Rectangle
            {
                Width = Handle, Height = Handle, Fill = Brushes.White, Stroke = Brushes.DimGray, StrokeThickness = 1,
                HorizontalAlignment = i is 0 or 2 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = i is 0 or 1 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                Cursor = i is 0 or 3 ? Cursors.SizeNWSE : Cursors.SizeNESW,
            };
            Children.Add(_handles[i]);
        }
        // 左右の縁の真ん中: 幅だけを変える（修正J228）
        for (int i = 4; i < 6; i++)
        {
            _handles[i] = new Rectangle
            {
                Width = Handle, Height = Handle, Fill = Brushes.White, Stroke = Brushes.DimGray, StrokeThickness = 1,
                HorizontalAlignment = i == 4 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.SizeWE,
            };
            Children.Add(_handles[i]);
        }
        Cursor = Cursors.SizeAll;
        Box.Cursor = Cursors.IBeam;
        SetSelected(false);
    }

    internal bool IsSelected => _frame.Visibility == Visibility.Visible;

    internal void SetSelected(bool on)
    {
        var v = on ? Visibility.Visible : Visibility.Hidden;
        _frame.Visibility = v;
        foreach (var h in _handles) h.Visibility = v;
    }

    internal void SetColor(Color c)
    {
        Box.Foreground = new SolidColorBrush(c);
        Box.CaretBrush = new SolidColorBrush(c);
    }

    /// <summary>p（箱の中の DIP）が四隅の印の上なら 0〜3（左上・右上・左下・右下）、左右の縁の真ん中の印なら 4（左）・5（右）、
    /// ちがえば -1。選んでいない時は -1</summary>
    internal int CornerAt(Point p)
    {
        if (!IsSelected) return -1;
        double w = ActualWidth, h = ActualHeight, r = Math.Min(Handle + 2, Math.Min(w, h) / 4);   // 小さい箱で四隅が箱を覆わない
        bool l = p.X <= r, rt = p.X >= w - r, t = p.Y <= r, b = p.Y >= h - r;
        if (t && l) return 0;
        if (t && rt) return 1;
        if (b && l) return 2;
        if (b && rt) return 3;
        if (Math.Abs(p.Y - h / 2) <= r)
        {
            if (l) return 4;
            if (rt) return 5;
        }
        return -1;
    }

    /// <summary>押した所が文字の欄の中か</summary>
    internal bool IsOverText(DependencyObject? d)
    {
        while (d is not null && d != this)
        {
            if (d == Box) return true;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }
}
