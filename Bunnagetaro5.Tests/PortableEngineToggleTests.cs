using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Bunnagetaro5.Pages;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>
/// 持ち運び版の設定「Ollama を使う（内蔵エンジンの代わりに）」（J195）。
/// 切り替えで設定 engine・内蔵エンジン（LocalEngine.Active）・接続のカード・モデルのカードが替わる。
/// ふつうの版にも同じ箱が出る（J200）。
/// </summary>
public class PortableEngineToggleTests : IDisposable
{
    private readonly string _temp;

    public PortableEngineToggleTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_toggle_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
    }

    public void Dispose()
    {
        LocalEngine.Disable();
        try { Directory.Delete(_temp, true); } catch { }
    }

    private Paths MakePaths(bool portable, string id)
    {
        string exe = Path.Combine(_temp, "exe_" + id);
        Directory.CreateDirectory(exe);
        if (portable) File.WriteAllText(Path.Combine(exe, Paths.PortableMarker), "p");
        return new Paths(Path.Combine(_temp, "data_" + id), exe);
    }

    private static T? Find<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        foreach (var ch in LogicalTreeHelper.GetChildren(root))
        {
            if (ch is T t && t.Name == name) return t;
            if (ch is DependencyObject d && Find<T>(d, name) is { } deeper) return deeper;
        }
        return null;
    }

    private static string[] RecModelsOf(SettingsPage page)
    {
        var rows = (IList)TestUtil.Get<object>(page, "_recRows");
        return rows.Cast<object>().Select(r =>
        {
            object rec = r.GetType().GetField("Rec")!.GetValue(r)!;
            return (string)rec.GetType().GetProperty("Model")!.GetValue(rec)!;
        }).ToArray();
    }

    private static bool OtherModelsShown(SettingsPage page)
    {
        var box = (DependencyObject)TestUtil.Get<object>(page, "_pullNameBox");
        for (DependencyObject? d = box; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, page)) return true;
        return false;
    }

    private void Run(bool portable, string engineInConfig, Action<SettingsPage, ConfigStore, Paths> body, bool enableEngine = true)
    {
        var paths = MakePaths(portable, Guid.NewGuid().ToString("N")[..6]);
        AppLog.Init(paths);
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(paths);
            cfg.Load();
            cfg.SetStr("base_url", "http://127.0.0.1:1");   // 本物の Ollama へ行かない
            if (engineInConfig.Length > 0) cfg.SetStr("engine", engineInConfig);
            if (enableEngine && LocalEngine.WantedFor(paths, cfg)) LocalEngine.Enable(LocalEngine.CreateFor(paths));   // App の起動と同じ
            var page = new SettingsPage(cfg, () => { }, _ => { });
            var win = new Window { Content = page, Width = 760, Height = 820, ShowActivated = false };
            win.Show();
            TestUtil.Pump(200);
            try { body(page, cfg, paths); }
            finally { win.Close(); TestUtil.Pump(100); LocalEngine.Disable(); }
        });
    }

    [Fact]
    public void ふつうの版でengineがollama_前の版から上げた人_は箱がONでOllamaのカードと4つが出て_今まで通り()
    {
        Run(false, "ollama", (page, cfg, _) =>
        {
            Assert.True(page.UseOllamaCheck!.IsChecked);
            Assert.Equal(Visibility.Collapsed, Find<Border>(page, "BuiltinEngineInfoCard")!.Visibility);
            Assert.Equal(Visibility.Visible, Find<Border>(page, "OllamaConnCard")!.Visibility);
            Assert.Equal(4, RecModelsOf(page).Length);
            Assert.True(OtherModelsShown(page));
            Assert.Null(LocalEngine.Active);
            Assert.Equal("ollama", cfg.GetStr("engine", ""));
        });
    }

    [Fact]
    public void J210_切り替えたら前のエンジンのモデル一覧は候補から消える_取り直しに失敗しても残らない()
    {
        Run(false, "ollama", (page, cfg, _) =>
        {
            cfg.Settings.ModelList = new JsonArray("old-ollama-model:latest");
            page.ReloadModelList();
            var cb = TestUtil.Get<ComboBox>(page, "_modelCb");
            Assert.Contains("old-ollama-model:latest", ((System.Collections.Generic.IEnumerable<string>)cb.ItemsSource));
            page.UseOllamaCheck!.IsChecked = false;   // 内蔵エンジンへ
            Assert.DoesNotContain("old-ollama-model:latest", ((System.Collections.Generic.IEnumerable<string>)cb.ItemsSource));
            Assert.Empty((JsonArray)cfg.Settings.ModelList!);
        });
    }

    [Fact]
    public void 切り替えてもプリセットのモデル名は書き換えない_Ollamaの名前のまま残り_知らせの文が代わりを言う()
    {
        Run(false, "ollama", (page, cfg, _) =>
        {
            // 新規は内蔵の名前で作るので、前の版から来た人の形（Ollama の名前）を作ってから試す
            ((JsonObject)((JsonArray)cfg.Settings.Prompts!)[0]!)["model"] = ConfigStore.TablePresetModel;
            string before = cfg.Settings.Prompts!.ToJsonString();
            Assert.Contains(ConfigStore.TablePresetModel, before);
            page.UseOllamaCheck!.IsChecked = false;   // 内蔵エンジンへ
            Assert.Equal(before, cfg.Settings.Prompts!.ToJsonString());
            Assert.NotNull(LocalEngine.Active);
            Assert.NotNull(LocalCatalog.MismatchHint(ConfigStore.TablePresetModel, true));
            page.UseOllamaCheck.IsChecked = true;     // Ollama へ戻す
            Assert.Equal(before, cfg.Settings.Prompts!.ToJsonString());
        });
    }

    [Fact]
    public void ふつうの版で新しく入れた人は内蔵エンジン_箱はOFFで案内とモデル4つ_ONでOllamaへ_OFFで戻る()
    {
        Run(false, "", (page, cfg, _) =>
        {
            Assert.Equal("local", cfg.GetStr("engine", ""));   // 新規は Load が local を書く（J199）
            var chk = page.UseOllamaCheck!;
            Assert.False(chk.IsChecked);
            var ollama = Find<Border>(page, "OllamaConnCard")!;
            var info = Find<Border>(page, "BuiltinEngineInfoCard")!;
            Assert.Equal(Visibility.Collapsed, ollama.Visibility);
            Assert.Equal(Visibility.Visible, info.Visibility);
            Assert.Equal(new[] { "plamo-3-translate-0.8b", "plamo-3-translate-2b", "glm-ocr", "PaddleOCR-VL-1.8" }, RecModelsOf(page));
            Assert.False(OtherModelsShown(page));
            Assert.NotNull(LocalEngine.Active);

            chk.IsChecked = true;
            Assert.Equal("ollama", cfg.GetStr("engine", ""));
            Assert.Null(LocalEngine.Active);
            Assert.Equal(Visibility.Visible, ollama.Visibility);
            Assert.Equal(4, RecModelsOf(page).Length);

            chk.IsChecked = false;
            Assert.Equal("local", cfg.GetStr("engine", ""));
            Assert.NotNull(LocalEngine.Active);
            Assert.Equal(Visibility.Visible, info.Visibility);
        });
    }

    [Fact]
    public void 持ち運び版は既定でOFF_内蔵エンジンの案内とモデル4つ_ONでOllamaのカードと4つへ替わり_OFFで戻る()
    {
        Run(true, "", (page, cfg, paths) =>
        {
            int changed = 0;
            page.EngineChanged = () => changed++;
            var chk = page.UseOllamaCheck!;
            Assert.NotNull(chk);
            Assert.False(chk.IsChecked);
            var ollama = Find<Border>(page, "OllamaConnCard")!;
            var info = Find<Border>(page, "BuiltinEngineInfoCard")!;
            Assert.Equal(Visibility.Collapsed, ollama.Visibility);
            Assert.Equal(Visibility.Visible, info.Visibility);
            Assert.Equal(new[] { "plamo-3-translate-0.8b", "plamo-3-translate-2b", "glm-ocr", "PaddleOCR-VL-1.8" }, RecModelsOf(page));
            Assert.False(OtherModelsShown(page));
            Assert.NotNull(LocalEngine.Active);

            chk.IsChecked = true;   // Ollama を使う
            Assert.Equal("ollama", cfg.GetStr("engine", ""));
            Assert.Null(LocalEngine.Active);
            Assert.Equal(Visibility.Visible, ollama.Visibility);
            Assert.Equal(Visibility.Collapsed, info.Visibility);
            Assert.Equal(4, RecModelsOf(page).Length);
            Assert.Equal("hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF", RecModelsOf(page)[3]);
            Assert.True(OtherModelsShown(page));
            Assert.Equal(1, changed);

            chk.IsChecked = false;   // 内蔵エンジンへ戻す
            Assert.Equal("local", cfg.GetStr("engine", ""));
            Assert.NotNull(LocalEngine.Active);
            Assert.Equal(Visibility.Collapsed, ollama.Visibility);
            Assert.Equal(Visibility.Visible, info.Visibility);
            Assert.Equal(new[] { "plamo-3-translate-0.8b", "plamo-3-translate-2b", "glm-ocr", "PaddleOCR-VL-1.8" }, RecModelsOf(page));
            Assert.False(OtherModelsShown(page));
            Assert.Equal(2, changed);
            // データはどちらでも持ち運び版の Data
            Assert.True(paths.Portable);
            Assert.StartsWith(_temp, paths.Root);
        });
    }

    [Fact]
    public void engineがollamaで始めると_箱はON_内蔵エンジンは起動せず_Ollamaのカードと4つが出る()
    {
        Run(true, "ollama", (page, cfg, _) =>
        {
            Assert.True(page.UseOllamaCheck!.IsChecked);
            Assert.Null(LocalEngine.Active);
            Assert.Equal(Visibility.Visible, Find<Border>(page, "OllamaConnCard")!.Visibility);
            Assert.Equal(Visibility.Collapsed, Find<Border>(page, "BuiltinEngineInfoCard")!.Visibility);
            Assert.Equal(4, RecModelsOf(page).Length);
        });
    }

    [Fact]
    public void モデルを入れている途中は切り替えず_箱を元へ戻して知らせる()
    {
        Run(true, "", (page, cfg, _) =>
        {
            typeof(SettingsPage).GetProperty("ModelOpBusy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.SetValue(page, true);
            page.UseOllamaCheck!.IsChecked = true;
            Assert.False(page.UseOllamaCheck.IsChecked);
            Assert.Equal("", cfg.GetStr("engine", ""));
            Assert.NotNull(LocalEngine.Active);
            Assert.Equal(4, RecModelsOf(page).Length);
        });
    }
}
