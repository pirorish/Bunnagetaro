using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bunnagetaro5.Pages;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>J216: ログのサムネイルは、カードが見える所に出た時に読む（立ち上げで全部を一斉に読まない）</summary>
public sealed class LogThumbLazyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "b5_thumb_" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static byte[] SmallPng()
    {
        var px = new byte[64 * 40 * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = 200; px[i + 1] = 100; px[i + 2] = 50; px[i + 3] = 255; }
        var src = BitmapSource.Create(64, 40, 96, 96, PixelFormats.Bgra32, null, px, 64 * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    [Fact]
    public void J216_見えているカードのサムネイルだけ読み_上へ動かすとそこのカードも読む()
    {
        var paths = new Paths(_dir);
        AppLog.Init(paths);
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var store = new LogStore(paths);
            Directory.CreateDirectory(paths.ImagesDir);
            byte[] png = SmallPng();
            const int N = 60;
            for (int i = 0; i < N; i++)
            {
                File.WriteAllBytes(Path.Combine(paths.ImagesDir, $"t{i}.png"), png);
                store.InsertAndDump(new JsonObject
                {
                    ["id"] = "t" + i, ["ts"] = $"2026-12-08 10:{i % 60:00}:00", ["status"] = "ok",
                    ["text"] = "答え " + i, ["image"] = $"t{i}.png",
                });
            }
            var page = new LogPage(store, _ => { }, () => PanelStyle.From(new ConfigStore(paths)));
            var win = new Window { Width = 760, Height = 600, Content = page, ShowActivated = false, ShowInTaskbar = false,
                                   WindowStartupLocation = WindowStartupLocation.Manual, Left = -9000, Top = 0 };
            win.Show();
            try
            {
                var items = TestUtil.Get<System.Collections.ObjectModel.ObservableCollection<object>>(page, "_items");
                var cards = items.OfType<LogCardVm>().ToList();
                Assert.Equal(N, cards.Count);
                page.ShowAtBottom();
                // 見えている（下の方の）カードは読み終わる
                Assert.True(TestUtil.WaitUntil(() => cards[^1].ThumbSource is not null, 10000), "いちばん下のカードのサムネイルが出ない");
                int started = cards.Count(c => c.ThumbStarted);
                Assert.InRange(started, 1, N / 2);                     // 全部は読まない（見えている所と、仮想化の少しの余り）
                var mid = cards[N / 2];
                Assert.False(mid.ThumbStarted);                        // 真ん中のカードはまだ（開いた時に一瞬見える一番上の数枚は読む）
                // そこへ動かすと、そのカードも読む
                ((ListBox)page.FindName("Lst")).ScrollIntoView(mid);
                Assert.True(TestUtil.WaitUntil(() => mid.ThumbSource is not null, 10000), "真ん中へ動かしても、そこのカードのサムネイルが出ない");
            }
            finally { win.Close(); }
        });
    }
}
