using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Bunnagetaro5.Services;
using Bunnagetaro5.Session;
using Bunnagetaro5.Views;
using Xunit;
using static Bunnagetaro5.Tests.TestUtil;

namespace Bunnagetaro5.Tests;

/// <summary>修正J226: スクショモードで撮ると、窓の中（撮った場所）にスクショが出て、次に撮った時・プリセットを変えた時にログへ残る</summary>
public class MarkSessionTests : IDisposable
{
    private readonly string _temp;
    private readonly Paths _paths;

    public MarkSessionTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_mark_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        _paths = new Paths(Path.Combine(_temp, "Bunnagetaro5"));
        AppLog.Init(_paths);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temp, true); } catch { }
    }

    private static List<JsonObject> MarkEntries(LogStore store) =>
        store.Snapshot().Where(e => LogStore.GetStr(e, "text") == ThrowController.MarkLogText).ToList();

    private void WithTriggerBar(string preset, bool auto, Action<MainWindow, ToggleButton> check)
    {
        OnSta(() =>
        {
            EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            cfg.Settings.QuickEnabled = false;
            cfg.Settings.Mode = auto ? "auto" : "manual";
            Assert.True(cfg.Settings.SelectPreset(preset));
            var w = new MainWindow(_paths, cfg);
            try
            {
                w.Throw.EnvChecks = false;
                w.Show();
                w.Session.OpenCapture(animate: false);
                Assert.True(WaitUntil(() => w.Session.CaptureWin?.IsVisible == true, 5000));
                check(w, Get<ToggleButton>(Get<ChromeBar>(w.Session, "_bar"), "_autoTgl"));
            }
            finally { w.Close(); }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void J231_スクショモードで自動トリガのボタンと監視を止めて戻すと元の設定に戻る(bool auto)
    {
        WithTriggerBar("翻訳", auto, (w, button) =>
        {
            Assert.Equal(auto, w.Status.TriggerEnabled());
            Assert.True(w.Session.BarPresetSelect("スクショモード"));
            Assert.False(button.IsEnabled);
            Assert.True(ToolTipService.GetShowOnDisabled(button));
            Assert.Equal("スクショモードでは自動トリガは使えません", button.ToolTip);
            Assert.False(w.Status.TriggerEnabled());
            Assert.Equal(auto, w.Session.AutoMode);

            Assert.True(w.Session.BarPresetSelect("翻訳"));
            Assert.True(button.IsEnabled);
            Assert.Equal(auto, button.IsChecked);
            Assert.Equal(auto ? "自動トリガ: ON" : "自動トリガ: OFF", button.ToolTip);
            Assert.Equal(auto, w.Session.AutoMode);
            Assert.Equal(auto, w.Status.TriggerEnabled());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void J231_スクショモードで設定の自動トリガを切り替えると値を保って理由を出す(bool auto)
    {
        WithTriggerBar("スクショモード", auto, (w, _) =>
        {
            var mode = Get<CheckBox>(w.Session.SettingsView!, "_modeChk");
            mode.IsChecked = !auto;
            Assert.Equal("スクショモードでは自動トリガは使えません", w.StatusText.Text);
            Assert.Equal(auto, mode.IsChecked);
            Assert.Equal(auto ? "auto" : "manual", w.Cfg.Settings.Mode);
            Assert.Equal(auto, w.Session.AutoMode);
            Assert.False(w.Status.TriggerEnabled());
        });
    }

    [Fact]
    public void J231_同じプリセットの投げ方だけ変えてもボタンと監視がすぐ切り替わる()
    {
        WithTriggerBar("スクショモード", true, (w, button) =>
        {
            Assert.False(button.IsEnabled);
            Assert.False(w.Status.TriggerEnabled());
            var original = w.Cfg.Settings.Prompts!;
            var presets = original.DeepClone().AsArray();
            var active = presets.OfType<JsonObject>().Single(p => (string?)p["name"] == w.Cfg.Settings.PromptActive);
            active["settings"]!["throw_mode"] = ConfigStore.ThrowModeImage;
            w.Cfg.Settings.Prompts = presets;
            Assert.True(button.IsEnabled);
            Assert.True(w.Status.TriggerEnabled());

            button.IsChecked = false;
            button.IsChecked = true;
            Assert.Contains("監視開始", w.StatusText.Text);
            w.Cfg.Settings.Prompts = original;
            Assert.False(button.IsEnabled);
            Assert.False(w.Status.TriggerEnabled());
            Assert.DoesNotContain("監視開始", w.Status.Tick());
            Assert.True(w.Session.AutoMode);
        });
    }

    private void WithMark(Action<DataObject> copy, Action<MainWindow, ConfigStore, MarkSurface> check, bool auto = false)
    {
        OnSta(() =>
        {
            EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            cfg.Settings.MarkAutoCopy = auto;
            var w = new MainWindow(_paths, cfg);
            try
            {
                w.Throw.SetMarkClipboard = copy;
                w.Show();
                Assert.True(w.Session.BarPresetSelect("スクショモード"));
                w.Session.OpenCapture(animate: false);
                Assert.True(WaitUntil(() => w.Session.CaptureWin?.IsVisible == true, 5000));
                w.Throw.TranslateNow();
                Assert.True(WaitUntil(() => !w.Throw.Status.Busy, 10000));
                Assert.NotNull(w.Throw.MarkSurfaceNow);
                check(w, cfg, w.Throw.MarkSurfaceNow!);
            }
            finally { w.Close(); }
        }, 90);
    }

    [Fact]
    public void J229_差し替えに失敗したら古いパスをコピーせず画像にもファイルを付けない()
    {
        var copies = new List<DataObject>();
        WithMark(copies.Add, (w, _, s) =>
        {
            void Copy(string name) => s.BuildMenu().Items.OfType<MenuItem>().Single(i => i.Name == name)
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            Copy("MarkMenuCopyPath");
            Assert.True(WaitUntil(() => copies.Count == 1, 5000));
            string path = copies[0].GetText();
            Assert.True(File.Exists(path));
            s.AddText(new Point(10, 10), "memo");
            // 前の画像は読めるまま、書き込みだけを失敗させる
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Copy("MarkMenuCopyPath");
            Assert.True(WaitUntil(() => w.StatusText.Text == "パスをコピーできませんでした（ファイルの保存に失敗。app.log参照）", 5000));
            Assert.Single(copies);

            Copy("MarkMenuCopy");
            Assert.True(WaitUntil(() => copies.Count == 2, 5000));
            Assert.True(copies[1].GetDataPresent("PNG"));
            Assert.False(copies[1].ContainsFileDropList());
            Assert.Equal("画像だけコピーしました（ファイルの保存に失敗。app.log参照）", w.StatusText.Text);

            w.Throw.FlushMarkOnClose();
            Assert.True(WaitUntil(() => w.StatusText.Text == "スクショをログに保存できませんでした（app.log参照）", 5000));
            Assert.Null(w.Throw.MarkSurfaceNow);
        });
    }

    [Fact]
    public void J229_初めての保存に失敗したら状態欄に出してスクショを下ろす()
    {
        WithMark(_ => { }, (w, _, _) =>
        {
            Directory.CreateDirectory(_paths.LogsDir);
            File.WriteAllText(_paths.ImagesDir, "画像のフォルダを作れないようにする");
            w.Throw.FlushMarkOnClose();
            Assert.True(WaitUntil(() => w.StatusText.Text == "スクショをログに保存できませんでした（app.log参照）", 5000));
            Assert.Null(w.Throw.MarkSurfaceNow);
        });
    }

    [Fact]
    public void J229_撮った後も自動コピーを入り切りできて下ろした後はコピーしない()
    {
        var copies = new List<DataObject>();
        WithMark(copies.Add, (w, cfg, s) =>
        {
            s.AddText(new Point(10, 10), "memo");
            void WaitForChange() => Assert.True(WaitUntil(() => !Get<bool>(s, "_changePending"), 3000));
            s.SetColor(1);
            WaitForChange();
            Assert.Empty(copies);

            cfg.Settings.MarkAutoCopy = true;
            s.SetColor(2);
            WaitForChange();
            Assert.True(Assert.Single(copies).GetDataPresent("PNG"));
            s.SetColor(3);
            cfg.Settings.MarkAutoCopy = false;   // 通知が来る前に切る
            WaitForChange();
            Assert.Single(copies);
            s.SetColor(0);
            WaitForChange();
            Assert.Single(copies);

            cfg.Settings.MarkAutoCopy = true;
            s.Undo();
            w.Throw.FlushMarkOnClose();
            WaitForChange();
            Assert.True(WaitUntil(() => MarkEntries(Get<LogStore>(w.Throw, "_store")).Count == 1, 5000));
            Assert.Single(copies);
        });
    }

    [Fact]
    public void J229_撮った時の自動コピーの失敗が案内で上書きされない()
    {
        WithMark(_ => throw new InvalidOperationException(), (w, _, _) =>
        {
            Assert.Equal("画像を自動でコピーできませんでした（app.log参照）", w.StatusText.Text);
        }, auto: true);
    }

    [Fact]
    public void J226_撮るとスクショが窓の中に出て_次に撮った時とプリセットを変えた時にログへ残る()
    {
        OnSta(() =>
        {
            EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            cfg.SetStr("result_place", "outside");   // 外の解答欄の設定でも、スクショは窓の中に出す
            var w = new MainWindow(_paths, cfg);
            try
            {
                w.Show();
                w.Session.OpenCapture();
                Pump(600);
                var thr = w.Throw;
                var store = (LogStore)Fld(thr, "_store")!;
                Assert.True(w.Session.BarPresetSelect("スクショモード"));
                Assert.False(thr.AutoFire());   // 自動では撮らない

                thr.TranslateNow();
                Assert.True(WaitUntil(() => thr.MarkSurfaceNow is not null && !thr.Status.Busy, 10000), "スクショが出ない");
                var panel = (AnswerPanel)Fld(w.Session, "_panel")!;
                Assert.True(WaitUntil(() => panel.IsVisible, 3000), "窓の中の解答欄が出ない");
                Assert.Same(thr.MarkSurfaceNow, panel.Mark);
                Assert.True(panel.HasContent);
                Assert.Equal(Visibility.Collapsed, panel.View.Visibility);
                Assert.Empty(MarkEntries(store));   // 出しているうちはログに残さない

                // 書き込んでから、もう一度撮る → 前のスクショがログに残り、新しいスクショになる
                var first = thr.MarkSurfaceNow!;
                first.AddText(new Point(5, 5), "memo");
                first.Select(null);
                thr.TranslateNow();
                Assert.True(WaitUntil(() => thr.MarkSurfaceNow is not null && thr.MarkSurfaceNow != first && !thr.Status.Busy, 10000));
                Assert.True(WaitUntil(() => MarkEntries(store).Count == 1, 5000), "次に撮った時にログに残らない");
                var e1 = MarkEntries(store)[0];
                Assert.Equal("ok", LogStore.GetStr(e1, "status"));
                Assert.NotNull(store.ImagePath(e1));

                // プリセットを変える → ログに残し、絵のままフェードアウトしてから下ろす（修正J233）
                Assert.True(w.Session.BarPresetSelect("翻訳"));
                Assert.Null(thr.MarkSurfaceNow);
                Assert.NotNull(panel.Mark);
                Assert.Equal(Visibility.Collapsed, panel.View.Visibility);
                Assert.True(WindowMotion.IsFadingOut(panel));
                Assert.True(WaitUntil(() => panel.Mark is null && !panel.IsVisible, 3000), "プリセット切替後にフェードアウトして下りない");
                Assert.Equal(Visibility.Visible, panel.View.Visibility);
                Assert.True(WaitUntil(() => MarkEntries(store).Count == 2, 5000), "プリセットを変えた時にログに残らない");
            }
            finally { w.Close(); }
        }, 90);
    }

    [Fact]
    public void J233_スクショモードで窓を閉じると絵のままフェードアウトして解答欄へ戻らない()
    {
        WithMark(_ => { }, (w, _, s) =>
        {
            var panel = Get<AnswerPanel>(w.Session, "_panel");
            var cap = w.Session.CaptureWin!;
            var store = Get<LogStore>(w.Throw, "_store");
            Assert.True(WaitUntil(() => panel.IsVisible, 3000));
            Assert.Same(s, panel.Mark);
            Assert.Equal(Visibility.Collapsed, panel.View.Visibility);

            w.Session.CloseCaptureAll();
            Assert.Null(w.Throw.MarkSurfaceNow);
            Assert.Same(s, panel.Mark);
            Assert.False(s.IsHitTestVisible);
            Assert.Equal(Visibility.Collapsed, panel.View.Visibility);
            Assert.True(WindowMotion.IsFadingOut(panel));
            Assert.True(WindowMotion.IsFadingOut(cap));

            Assert.True(WaitUntil(() => !panel.IsVisible && !cap.IsVisible, 3000), "フェードアウト後に閉じない");
            Assert.True(WaitUntil(() => MarkEntries(store).Count == 1, 5000), "閉じた時にログに残らない");
        });
    }

    [Fact]
    public void J233_スクショモードでクリックホールドするとフェードアウトして離すとフェードインで戻る()
    {
        WithMark(_ => { }, (w, _, _) =>
        {
            var panel = Get<AnswerPanel>(w.Session, "_panel");
            var cap = w.Session.CaptureWin!;
            Assert.True(WaitUntil(() => panel.IsVisible && panel.MarkOpacity == 1.0, 3000));

            var hwnd = new System.Windows.Interop.WindowInteropHelper(cap).Handle;
            var wndProc = typeof(CaptureWindow).GetMethod("WndProc", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            wndProc.Invoke(cap, new object?[] { hwnd, Native.WM_NCLBUTTONDOWN, new IntPtr(Native.HTCAPTION), IntPtr.Zero, false });
            Assert.True(cap.OwnMoving);
            Assert.True(WaitUntil(() => panel.MarkOpacity < 0.01, 2000), "クリックホールド中にフェードアウトしない");

            cap.EndOwnMove();
            Assert.True(WaitUntil(() => panel.MarkOpacity > 0.99, 2000), "離した後にフェードインで戻らない");
        });
    }
}
