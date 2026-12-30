using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Bunnagetaro5.Pages;
using Bunnagetaro5.Services;
using Bunnagetaro5.Views;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>修正J224〜J226: スクショモード（プリセット）と書き込みの層</summary>
public class MarkSurfaceTests
{
    private static BitmapSource Gray(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = 0x80; px[i + 1] = 0x80; px[i + 2] = 0x80; px[i + 3] = 0xFF; }
        var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        b.Freeze();
        return b;
    }

    private static (byte b, byte g, byte r) At(BitmapSource s, int x, int y)
    {
        var px = new byte[4];
        new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        return (px[0], px[1], px[2]);
    }

    private static bool IsGray((byte b, byte g, byte r) c) => Math.Abs(c.r - 0x80) <= 2 && Math.Abs(c.g - 0x80) <= 2 && Math.Abs(c.b - 0x80) <= 2;

    /// <summary>線を1本引いたのと同じ物を足す（押す・動かす・離すは画面が要るので、出来上がった線を直に置く）</summary>
    private static void AddLine(MarkSurface s, Color c, double x0, double y0, double x1, double y1)
    {
        var pl = new Polyline { Stroke = new SolidColorBrush(c), StrokeThickness = 8 };
        for (int i = 0; i <= 20; i++) pl.Points.Add(new Point(x0 + (x1 - x0) * i / 20, y0 + (y1 - y0) * i / 20));
        s.Strokes.Children.Add(pl);
        var hist = (System.Collections.IList)TestUtil.Fld(s, "_history")!;
        hist.Add(pl);
    }

    [Fact]
    public void J229_スクショの説明にコピーと窓を閉じる時と終了時もログに残ると書いてある()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "b5mark_" + Guid.NewGuid().ToString("N"));
            var paths = new Paths(dir);
            AppLog.Init(paths);
            string before = Lang.Code;
            try
            {
                foreach (string code in new[] { Lang.Ja, Lang.En })
                {
                    Lang.Set(code);
                    var cfg = new ConfigStore(paths);
                    cfg.Load();
                    var page = new SettingsPage(cfg, () => { }, _ => { });
                    try
                    {
                        var card = TestUtil.Get<Border>(page, "_markNote");
                        var rows = ((StackPanel)card.Child).Children.OfType<SettingRow>();
                        string text = rows.First().DescBox.Text;
                        Assert.Contains(Lang.T("画像やパスをコピーした時", "copy the image or path"), text);
                        Assert.Contains(Lang.T("キャプチャ窓を閉じた時", "close the capture window"), text);
                        Assert.Contains(Lang.T("アプリを終了した時にログへ残ります", "quit the app"), text);
                        Assert.Contains(Lang.T("ログへ残ります", "saved to the log"), text);
                    }
                    finally { page.Detach(); }
                }
            }
            finally
            {
                Lang.Set(before);
                try { Directory.Delete(dir, true); } catch { }
            }
        });
    }

    [Fact]
    public void J224_スクショモードは投げ方markとして読まれる()
    {
        var p = ConfigStore.DefaultPresets()[4];
        Assert.Equal("スクショモード", p["name"]!.GetValue<string>());
        var cfg = (JsonObject)p["settings"]!.DeepClone();
        Assert.Equal(ConfigStore.ThrowModeMark, TranslatePipeline.ThrowModeOf(cfg));
        Assert.Equal("", p["model"]!.GetValue<string>());
    }

    [Fact]
    public void J226_描き出しは撮った時の画素の大きさで_縁の分ずらして置いても線と文字が載り_元に戻すで消える()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var s = new MarkSurface(Gray(300, 200), 1.25, offsetPx: 4);   // 画面の倍率 125%・縁 4px
            Assert.Equal(4 / 1.25, s.ArtPos.X, 3);
            var plain = s.Render();
            Assert.Equal(300, plain.PixelWidth);
            Assert.Equal(200, plain.PixelHeight);
            Assert.Equal(96, plain.DpiX, 3);
            Assert.True(IsGray(At(plain, 150, 100)));

            // 赤い線（DIP の座標。画素の 150,100 は DIP の 120,80）。端からはみ出しても画像はずれない
            AddLine(s, MarkSurface.Colors[0], -50, 80, 400, 80);
            var drawn = s.Render();
            var (b1, g1, r1) = At(drawn, 150, 100);
            Assert.True(r1 > 0xC0 && g1 < 0x70 && b1 < 0x70, $"赤くない: {r1},{g1},{b1}");
            Assert.True(IsGray(At(drawn, 150, 20)), "線から離れた所が変わった");

            // 文字の箱
            var box = s.AddText(new Point(10, 20), "abc");
            Assert.Equal(2, s.HistoryCount);
            Assert.Same(box, s.Selected);
            Assert.True(box.IsSelected);
            var withText = s.Render();
            Assert.True(box.IsSelected, "描き出しの後も選びは残る");

            s.Undo();   // 文字が消える
            Assert.Equal(1, s.HistoryCount);
            Assert.Empty(s.Texts.Children);
            Assert.Null(s.Selected);
            s.Undo();   // 線が消える
            Assert.Equal(0, s.HistoryCount);
            Assert.Empty(s.Strokes.Children);
            Assert.True(IsGray(At(s.Render(), 150, 100)));
        });
    }

    [Fact]
    public void J226_文字の箱は四隅で文字ごと大きさが変わり_反対の隅は動かない_Deleteで消える()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var s = new MarkSurface(Gray(400, 300), 1.0);
            var box = s.AddText(new Point(100, 100), "hello");
            double fs = box.Box.FontSize;
            var start = new Rect(50, 60, 100, 40);
            double pad2 = 2 * MarkText.Pad;
            // 右下を右下へ（2倍）。掴む余白は大きさを変えず、中の文字の欄だけ2倍
            MarkSurface.ResizeBox(box, 3, start, fs, new Vector(100, 40));
            Assert.Equal(fs * 2, box.Box.FontSize, 3);
            Assert.Equal((100 - pad2) * 2 + pad2, box.Width, 3);
            Assert.Equal(50, Canvas.GetLeft(box), 3);
            Assert.Equal(60, Canvas.GetTop(box), 3);
            // 左上を右下へ（半分）: 右下の隅は動かない
            MarkSurface.ResizeBox(box, 0, start, fs, new Vector(50, 20));
            Assert.Equal(fs * 0.5, box.Box.FontSize, 3);
            double nw = (100 - pad2) * 0.5 + pad2;
            Assert.Equal(50 + 100 - nw, Canvas.GetLeft(box), 3);
            Assert.Equal(60 + 40, Canvas.GetTop(box) + box.DesiredSize.Height, 3);
            Assert.Equal(box.Box.FontSize, box.Box.MinWidth, 3);

            // 色を変えると選んでいる箱の色も変わる
            s.SetColor(3);
            Assert.Equal(MarkSurface.Colors[3], ((SolidColorBrush)box.Box.Foreground).Color);

            Assert.True(s.DeleteSelected());
            Assert.Empty(s.Texts.Children);
            Assert.Equal(0, s.HistoryCount);
            Assert.False(s.DeleteSelected());

            // 空のまま選びを外した箱は消える
            var empty = s.AddText(new Point(10, 10));
            s.Select(null);
            Assert.Empty(s.Texts.Children);
        });
    }

    [Fact]
    public void J228_文字の箱は左右の縁の印で幅だけ変わり_文字の大きさは変わらず_反対の縁は動かない()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var s = new MarkSurface(Gray(400, 300), 1.0);
            var box = s.AddText(new Point(100, 100), "hello world hello world");
            double fs = box.Box.FontSize;
            var start = new Rect(50, 60, 200, 40);
            // 右の縁を左へ 80: 幅だけ縮み、左は動かない
            MarkSurface.ResizeWidth(box, 5, start, -80);
            Assert.Equal(fs, box.Box.FontSize, 3);
            Assert.Equal(120, box.Width, 3);
            // 左の縁を右へ 50: 右の縁は動かない
            Canvas.SetLeft(box, 50);
            MarkSurface.ResizeWidth(box, 4, start, 50);
            Assert.Equal(150, box.Width, 3);
            Assert.Equal(50 + 200 - 150, Canvas.GetLeft(box), 3);
            // 縮めすぎない（1文字分と余白は残る）
            MarkSurface.ResizeWidth(box, 5, start, -1000);
            Assert.Equal(fs + 2 * MarkText.Pad, box.Width, 3);

            // 印の場所: 選んでいる時、左右の縁の真ん中は 4・5、四隅は 0〜3、真ん中は -1
            s.Select(box);
            box.Width = 200;
            box.Measure(new Size(200, double.PositiveInfinity));
            box.Arrange(new Rect(0, 0, 200, box.DesiredSize.Height));
            double h = box.ActualHeight;
            Assert.Equal(4, box.CornerAt(new Point(1, h / 2)));
            Assert.Equal(5, box.CornerAt(new Point(199, h / 2)));
            Assert.Equal(0, box.CornerAt(new Point(1, 1)));
            Assert.Equal(3, box.CornerAt(new Point(199, h - 1)));
            Assert.Equal(-1, box.CornerAt(new Point(100, h / 2)));
        });
    }

    [Fact]
    public void J226_右クリックのメニューはペン_文字_太さ_色_元に戻す_コピーで_ペンは入り切りできる()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var s = new MarkSurface(Gray(100, 100), 1.0);
            var m = s.BuildMenu();
            var names = m.Items.OfType<MenuItem>().Select(i => i.Name).ToArray();
            Assert.Equal(new[] { "MarkMenuPen", "MarkMenuText", "MarkMenuWidth", "MarkMenuColor", "MarkMenuUndo", "MarkMenuCopy", "MarkMenuCopyPath" }, names);
            var width = m.Items.OfType<MenuItem>().First(i => i.Name == "MarkMenuWidth");
            Assert.Equal(3, width.Items.Count);
            Assert.True(((MenuItem)width.Items[1]!).IsChecked);   // 既定は中
            var color = m.Items.OfType<MenuItem>().First(i => i.Name == "MarkMenuColor");
            Assert.Equal(4, color.Items.Count);
            Assert.False(m.Items.OfType<MenuItem>().First(i => i.Name == "MarkMenuUndo").IsEnabled);   // 書き込みが無い

            // ペン: 選ぶと入り、もう一度選ぶと切れる
            var pen = m.Items.OfType<MenuItem>().First(i => i.Name == "MarkMenuPen");
            pen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(s.PenMode);
            Assert.True(s.BuildMenu().Items.OfType<MenuItem>().First(i => i.Name == "MarkMenuPen").IsChecked);
            s.SetPenMode(false);
            Assert.False(s.PenMode);

            // 太さを変えると線の太さも変わる
            double mid = s.PenWidth;
            s.SetWidth(2);
            Assert.Equal(mid * 2, s.PenWidth, 3);
            s.SetWidth(0);
            Assert.True(s.PenWidth < mid);

            // 修正J227: 「画像をコピー」と「パスをコピー」はいつも出し、どちらを押したか分かる
            var asked = new List<bool>();
            s.CopyRequested += pathOnly => asked.Add(pathOnly);
            var m2 = s.BuildMenu();
            m2.Items.OfType<MenuItem>().First(i => i.Name == "MarkMenuCopy").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            m2.Items.OfType<MenuItem>().First(i => i.Name == "MarkMenuCopyPath").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(new[] { false, true }, asked);
        });
    }

    [Fact]
    public void J226_窓の左上が縁で動いても画像は撮った時の画面の位置に残る()
    {
        TestUtil.OnSta(() =>
        {
            var s = new MarkSurface(Gray(100, 100), 2.0, offsetPx: 4);
            Assert.Equal(2, s.ArtPos.X, 3);
            s.ShiftOrigin(-20, 10);   // 窓の左端が左へ 20px、上端が下へ 10px
            Assert.Equal(2 + 10, s.ArtPos.X, 3);
            Assert.Equal(2 - 5, s.ArtPos.Y, 3);
        });
    }

    [Fact]
    public void J225_書き込むたびにChangedへ書き込んだ画像が1回ずつ渡る()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var s = new MarkSurface(Gray(200, 100), 1.0);
            var got = new List<BitmapSource>();
            s.Changed = b => got.Add(b);

            // 箱を消す・元に戻すのたびに渡り、続けて変わった時は1回にまとめる
            s.AddText(new Point(10, 10), "hi");
            AddLine(s, MarkSurface.Colors[0], 0, 50, 200, 50);
            s.Undo();
            s.Undo();
            Assert.True(TestUtil.WaitUntil(() => got.Count >= 1, 3000));
            TestUtil.Pump(100);
            Assert.Single(got);
            Assert.Equal(200, got[0].PixelWidth);

            var box = s.AddText(new Point(10, 10), "x");
            Assert.True(s.DeleteSelected());
            Assert.True(TestUtil.WaitUntil(() => got.Count == 2, 3000));
        });
    }

    [Fact]
    public void J227_画像をコピーは画像とファイルだけ_パスをコピーはパスの文字だけ()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "b5mark_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = System.IO.Path.Combine(dir, "x.png");
        try
        {
            TestUtil.OnSta(() =>
            {
                var img = Gray(40, 30);
                File.WriteAllBytes(file, ScreenShot.PngBytes(img));
                var d = MarkSurface.BuildClipData(img, file);
                Assert.True(d.GetDataPresent("PNG"));
                Assert.True(d.GetDataPresent(DataFormats.Bitmap));
                Assert.Equal(new[] { file }, d.GetFileDropList().Cast<string>());
                Assert.False(d.GetDataPresent(DataFormats.UnicodeText));   // 文字があると、貼る所によっては文字が貼られる

                var pd = MarkSurface.BuildPathData(file);
                Assert.Equal(file, pd.GetText(TextDataFormat.UnicodeText));
                Assert.False(pd.GetDataPresent("PNG"));
                Assert.False(pd.GetDataPresent(DataFormats.Bitmap));
                Assert.False(pd.ContainsFileDropList());

                var only = MarkSurface.BuildClipData(img, null);
                Assert.True(only.GetDataPresent("PNG"));
                Assert.False(only.ContainsFileDropList());
                Assert.False(only.ContainsText());
            });
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
