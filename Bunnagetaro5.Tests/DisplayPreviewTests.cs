using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Bunnagetaro5.Pages;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>J210: 設定の「見た目」の見本は、本物の解答欄と同じく背景だけが透ける（文字は透けない）</summary>
public sealed class DisplayPreviewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bt5_preview_" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void J210_見本は背景の色だけに不透明度が入り_箱ごとは透けない_枠の中も外窓も()
    {
        var paths = new Paths(_dir);
        AppLog.Init(paths);
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(paths);
            cfg.Load();
            cfg.Settings.OverlayBg = "#102030";
            cfg.Settings.OverlayAlpha = 0.5;
            cfg.Settings.StripBg = "#405060";
            cfg.Settings.StripAlpha = 0.7;
            var page = new SettingsPage(cfg, () => { }, _ => { });
            typeof(SettingsPage).GetMethod("ApplyPreview", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(page, null);

            var inBox = TestUtil.Get<Border>(page, "_previewBg");
            Assert.Equal(1.0, inBox.Opacity);   // 箱ごと（文字も）透かさない
            Assert.Equal(Color.FromArgb(128, 0x10, 0x20, 0x30), ((SolidColorBrush)inBox.Background).Color);   // 解答欄と同じ丸め（0.5→128）

            var outBox = TestUtil.Get<Border>(page, "_previewStripBg");
            Assert.Equal(1.0, outBox.Opacity);
            Assert.Equal(Color.FromArgb((byte)Math.Round(0.7 * 255.0), 0x40, 0x50, 0x60), ((SolidColorBrush)outBox.Background).Color);   // 外窓の ApplyStyle と同じ丸め（178.5→178）
        });
    }
}
