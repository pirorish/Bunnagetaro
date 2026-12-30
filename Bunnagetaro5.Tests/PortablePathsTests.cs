using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Bunnagetaro5.Pages;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>
/// 持ち運び版の印（exe の横の portable.txt）とデータの置き場所（J189）。
/// 印が無いふつうの版は今まで通り %APPDATA%\Bunnagetaro5 のままであることも確かめる。
/// </summary>
public class PortablePathsTests : IDisposable
{
    private readonly string _temp;

    public PortablePathsTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_portable_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temp, true); } catch { }
    }

    private string MakeExeDir(bool portable)
    {
        string dir = Path.Combine(_temp, portable ? "usb" : "normal");
        Directory.CreateDirectory(dir);
        if (portable) File.WriteAllText(Path.Combine(dir, Paths.PortableMarker), "portable");
        return dir;
    }

    [Fact]
    public void 印が無いと今まで通りAPPDATAのBunnagetaro5()
    {
        string exe = MakeExeDir(false);
        var p = new Paths(null, exe);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        Assert.False(p.Portable);
        Assert.Equal(Path.Combine(appData, "Bunnagetaro5"), p.Root);
        Assert.Equal(Path.Combine(appData, "Bunnagetaro5", "config.json"), p.ConfigJson);
    }

    [Fact]
    public void 印があるとexeの横のDataが置き場所で_ログも設定もその中()
    {
        string exe = MakeExeDir(true);
        var p = new Paths(null, exe);
        Assert.True(p.Portable);
        Assert.Equal(Path.Combine(exe, "Data"), p.Root);
        foreach (string f in new[] { p.ConfigJson, p.ConfigBak, p.LogsDir, p.EntriesJson, p.ImagesDir, p.DefaultShotsDir, p.AppLogFile, p.CrashLog, p.ModelsDir })
            Assert.StartsWith(Path.Combine(exe, "Data") + Path.DirectorySeparatorChar, f);
        Assert.Equal(Path.Combine(exe, "Engine", "llama"), p.EngineDir);
    }

    [Fact]
    public void 持ち運び版の置き場所を決め打ちしても印はexeの横で見る()
    {
        string exe = MakeExeDir(true);
        string root = Path.Combine(_temp, "x");
        var p = new Paths(root, exe);
        Assert.Equal(root, p.Root);
        Assert.True(p.Portable);
    }

    [Fact]
    public void テストを流すフォルダには印が無い_既定のPathsはふつうの版()
    {
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, Paths.PortableMarker)));
        Assert.False(new Paths().Portable);
    }

    [Fact]
    public void 起動のenv行にportableとrootが出る()
    {
        var normal = new Paths(Path.Combine(_temp, "r1"), MakeExeDir(false));
        var port = new Paths(null, MakeExeDir(true));
        Assert.Equal("env portable=no root=" + Path.Combine(_temp, "r1"), EnvInfo.PortableLine(normal));
        Assert.Equal("env portable=yes root=" + Path.Combine(_temp, "usb", "Data"), EnvInfo.PortableLine(port));
    }

    /// <summary>設定の「起動と終了」カードに載っている行の名前を集める</summary>
    private static string[] StartupRowNames(Paths paths)
    {
        string[] names = Array.Empty<string>();
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(paths);
            cfg.Load();
            var page = new SettingsPage(cfg, () => { }, _ => { });
            var win = new Window { Content = page, Width = 760, Height = 820, ShowActivated = false };
            win.Show();
            TestUtil.Pump(200);
            try
            {
                var close = page.CloseToTrayCheck;
                var card = Card(close)!;
                names = Rows(card).Select(r => r.NameBox.Text).ToArray();
            }
            finally { win.Close(); TestUtil.Pump(100); }
        });
        return names;
    }

    private static System.Windows.Controls.Border? Card(DependencyObject d)
    {
        for (var p = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d); p is not null;
             p = System.Windows.Media.VisualTreeHelper.GetParent(p) ?? LogicalTreeHelper.GetParent(p))
            if (p is Border b && b.Parent is StackPanel sp && sp.Children.IndexOf(b) > 0 && sp.Children[sp.Children.IndexOf(b) - 1] is TextBlock) return b;
        return null;
    }

    private static System.Collections.Generic.IEnumerable<SettingRow> Rows(DependencyObject root)
    {
        foreach (object ch in LogicalTreeHelper.GetChildren(root))
        {
            if (ch is SettingRow r) yield return r;
            if (ch is DependencyObject d)
                foreach (var x in Rows(d)) yield return x;
        }
    }

    [Fact]
    public void ふつうの版の起動と終了のカードには_Windowsの起動時の行がある()
    {
        var names = StartupRowNames(new Paths(Path.Combine(_temp, "d1"), MakeExeDir(false)));
        Assert.Equal(new[] { "×で閉じた時はタスクトレイにしまう", "Windows の起動時にトレイで起動する" }, names);
    }

    [Fact]
    public void 持ち運び版の起動と終了のカードには_Windowsの起動時の行が出ない()
    {
        var names = StartupRowNames(new Paths(null, MakeExeDir(true)));
        Assert.Equal(new[] { "×で閉じた時はタスクトレイにしまう" }, names);
    }
}
