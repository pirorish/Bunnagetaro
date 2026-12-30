using System.IO;
using System.IO.Compression;
using System.Windows;
using Bunnagetaro5.Services;
using Xunit;
using static Bunnagetaro5.Tests.TestUtil;

namespace Bunnagetaro5.Tests;

/// <summary>修正J234: アプリ内アップデート（バージョン判定・展開・Data/portable保護付き差し替え・設定UI・手動確認）</summary>
public class AppUpdaterTests : IDisposable
{
    private readonly string _temp;
    private readonly Paths _paths;

    public AppUpdaterTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_upd_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        _paths = new Paths(Path.Combine(_temp, "Bunnagetaro5"));
        AppLog.Init(_paths);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temp, true); } catch { }
    }

    [Fact]
    public void J234_バージョン比較とReleaseJson解析()
    {
        Assert.True(AppUpdater.IsNewer("v1.8.0", "1.7.0"));
        Assert.True(AppUpdater.IsNewer("1.7.1", "1.7.0"));
        Assert.False(AppUpdater.IsNewer("v1.7.0", "1.7.0"));
        Assert.False(AppUpdater.IsNewer("v1.6.9", "1.7.0"));
        Assert.False(AppUpdater.IsNewer("invalid", "1.7.0"));

        string json = """
        {
          "tag_name": "v1.8.0",
          "body": "新機能を追加しました",
          "html_url": "https://github.com/pirorish/Bunnagetaro/releases/tag/v1.8.0",
          "assets": [
            { "name": "notes.txt", "browser_download_url": "https://example.invalid/notes.txt", "size": 10 },
            { "name": "Bunnagetaro-v1.8.0-src.zip", "browser_download_url": "https://example.invalid/src.zip", "size": 100 },
            { "name": "Bunnagetaro-v1.8.0-win-x64.zip", "browser_download_url": "https://example.invalid/win-x64.zip", "size": 12345 }
          ]
        }
        """;
        var info = AppUpdater.ParseReleaseJson(json);
        Assert.NotNull(info);
        Assert.Equal("1.8.0", info!.Version);
        Assert.Equal("新機能を追加しました", info.Notes);
        Assert.Equal("Bunnagetaro-v1.8.0-win-x64.zip", info.AssetName);
        Assert.Equal("https://example.invalid/win-x64.zip", info.AssetUrl);
        Assert.Equal(12345, info.AssetSize);
    }

    [Fact]
    public void J234_更新パッケージ展開と差し替えでDataとportableは保護され増減が反映される()
    {
        string appDir = Path.Combine(_temp, "app");
        Directory.CreateDirectory(Path.Combine(appDir, "Data"));
        Directory.CreateDirectory(Path.Combine(appDir, "Engine"));
        File.WriteAllText(Path.Combine(appDir, "Bunnagetaro.exe"), "old-exe");
        File.WriteAllText(Path.Combine(appDir, "old.dll"), "obsolete");
        File.WriteAllText(Path.Combine(appDir, "Engine", "old_engine.exe"), "old-eng");
        File.WriteAllText(Path.Combine(appDir, "Data", "config.json"), "user-config");
        File.WriteAllText(Path.Combine(appDir, "portable.txt"), "portable-marker");

        string zipPath = Path.Combine(_temp, "pkg.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            static void Add(ZipArchive z, string entry, string content)
            {
                var e = z.CreateEntry(entry);
                using var w = new StreamWriter(e.Open());
                w.Write(content);
            }
            Add(zip, "Bunnagetaro/Bunnagetaro.exe", "new-exe");
            Add(zip, "Bunnagetaro/new.dll", "added-dll");
            Add(zip, "Bunnagetaro/Engine/new_engine.exe", "new-eng");
            Add(zip, "Bunnagetaro/Data/config.json", "overwrite-attempt");
            Add(zip, "Bunnagetaro/Data/extra.txt", "evil-data");
            Add(zip, "Bunnagetaro/portable.txt", "overwrite-portable");
            Add(zip, "Bunnagetaro/update_delete.txt", "old.dll\nData/config.json\nportable.txt\n../escape.txt\n");
        }

        string extracted = Path.Combine(_temp, "extracted");
        AppUpdater.ExtractZipSafely(zipPath, extracted);
        string root = AppUpdater.ResolvePackageRoot(extracted);
        AppUpdater.CopyPackageFiles(root, appDir);

        Assert.Equal("new-exe", File.ReadAllText(Path.Combine(appDir, "Bunnagetaro.exe")));
        Assert.Equal("added-dll", File.ReadAllText(Path.Combine(appDir, "new.dll")));
        Assert.False(File.Exists(Path.Combine(appDir, "old.dll")));
        Assert.False(File.Exists(Path.Combine(appDir, "Engine", "old_engine.exe")));
        Assert.Equal("new-eng", File.ReadAllText(Path.Combine(appDir, "Engine", "new_engine.exe")));
        // Data と portable.txt は絶対に上書き・削除されない
        Assert.Equal("user-config", File.ReadAllText(Path.Combine(appDir, "Data", "config.json")));
        Assert.False(File.Exists(Path.Combine(appDir, "Data", "extra.txt")));
        Assert.Equal("portable-marker", File.ReadAllText(Path.Combine(appDir, "portable.txt")));
        Assert.False(File.Exists(Path.Combine(appDir, "update_delete.txt")));
    }

    [Fact]
    public void J234_ZipSlipの不正なエントリは展開を拒否する()
    {
        string zipPath = Path.Combine(_temp, "bad.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("../outside.txt");
            using var w = new StreamWriter(e.Open());
            w.Write("bad");
        }
        Assert.Throws<InvalidDataException>(() => AppUpdater.ExtractZipSafely(zipPath, Path.Combine(_temp, "out")));
    }

    [Fact]
    public void J234_設定の起動時チェックをOFFにでき手動確認で最新と更新ありが出る()
    {
        OnSta(() =>
        {
            EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            Assert.True(cfg.Settings.CheckUpdatesOnStartup);   // 既定 ON

            var w = new MainWindow(_paths, cfg);
            try
            {
                w.Show();
                var sp = w.SettingsPageForTray!;
                Assert.True(sp.CheckUpdatesOnStartupCheck.IsChecked == true);

                // チェックを外すと設定に反映される
                sp.CheckUpdatesOnStartupCheck.IsChecked = false;
                Assert.False(cfg.Settings.CheckUpdatesOnStartup);

                // 手動確認: 最新
                w.UpdateChecker = _ => Task.FromResult(new AppUpdater.CheckResult(true, false, null, null));
                sp.CheckUpdateButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(WaitUntil(() => w.StatusText.Text.Contains("最新です"), 3000));

                // 手動確認: 新しい版あり
                AppUpdater.ReleaseInfo? notified = null;
                w.UpdateAvailableHandler = r => notified = r;
                var rel = new AppUpdater.ReleaseInfo("9.9.9", "v9.9.9", "notes", "https://example.invalid", "app-win-x64.zip", "https://example.invalid/app.zip", 100);
                w.UpdateChecker = _ => Task.FromResult(new AppUpdater.CheckResult(true, true, rel, null));
                sp.CheckUpdateButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(WaitUntil(() => notified is not null, 3000));
                Assert.Equal("9.9.9", notified!.Version);
                Assert.Contains("9.9.9", w.StatusText.Text);
            }
            finally { w.Close(); }
        });
    }
}
