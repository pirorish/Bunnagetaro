using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>
/// J201: 内蔵エンジンと Ollama でモデルの名前が違う物は、対の表で「代わりは…です」と知らせるだけ。
/// 切り替え・起動でプリセットは書き換えない（人が見る設定を、アプリが勝手に変えない）。
/// 新しく入れた人の既定のプリセットだけ、最初から内蔵エンジンの名前で作る。
/// </summary>
public class PresetModelNamesTests : IDisposable
{
    private readonly string _temp;

    public PresetModelNamesTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_names_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
    }

    public void Dispose() { try { Directory.Delete(_temp, true); } catch { } }

    private Paths MakePaths(string id, bool portable)
    {
        string exe = Path.Combine(_temp, "exe_" + id);
        Directory.CreateDirectory(exe);
        if (portable) File.WriteAllText(Path.Combine(exe, Paths.PortableMarker), "p");
        var p = new Paths(Path.Combine(_temp, "data_" + id), exe);
        AppLog.Init(p);
        return p;
    }

    private static string[] ModelsOf(ConfigStore cfg) =>
        ((JsonArray)cfg.Settings.Prompts!).OfType<JsonObject>().Select(p => ConfigStore.NodeToStr(p["model"])).ToArray();

    [Fact]
    public void 対の表は両方向で_latestの違いは許し_ほかの名前は対にしない()
    {
        Assert.Equal("PaddleOCR-VL-1.8", LocalCatalog.BuiltinNameFor("hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF"));
        Assert.Equal("PaddleOCR-VL-1.8", LocalCatalog.BuiltinNameFor("hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF:latest"));
        Assert.Equal("glm-ocr", LocalCatalog.BuiltinNameFor("glm-ocr:latest"));
        Assert.Equal("hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF", LocalCatalog.OllamaNameFor("PaddleOCR-VL-1.8"));
        Assert.Equal("glm-ocr:latest", LocalCatalog.OllamaNameFor("glm-ocr"));
        Assert.Equal("hf.co/pfnet/plamo-3-translate-2b-GGUF:Q4_K_M", LocalCatalog.OllamaNameFor(LocalCatalog.TranslateLargeName));
        Assert.Null(LocalCatalog.BuiltinNameFor("llama3.2-vision"));
        Assert.Null(LocalCatalog.BuiltinNameFor("glm-ocr:q4"));      // 別の印は対にしない
        Assert.Null(LocalCatalog.OllamaNameFor("my-own-model"));
    }

    [Fact]
    public void 知らせの文_内蔵では1_6に代わりの1_8_Ollamaでは1_8に代わりの1_6_合う名前と知らない名前は黙る()
    {
        string a = LocalCatalog.MismatchHint("hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF", true)!;
        Assert.Contains("内蔵エンジンでは「hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF」は使えません", a);
        Assert.Contains("代わりは「PaddleOCR-VL-1.8」です（プリセットのモデル欄を直してください）", a);
        string b = LocalCatalog.MismatchHint("PaddleOCR-VL-1.8", false)!;
        Assert.Contains("Ollama では「PaddleOCR-VL-1.8」は使えません", b);
        Assert.Contains("代わりは「hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF」です", b);
        Assert.Null(LocalCatalog.MismatchHint("PaddleOCR-VL-1.8", true));       // 内蔵で内蔵の名前
        Assert.Null(LocalCatalog.MismatchHint("glm-ocr", false));                // Ollama で glm-ocr は動く
        Assert.Null(LocalCatalog.MismatchHint("glm-ocr:latest", false));
        Assert.Null(LocalCatalog.MismatchHint("my-own-model", true));            // 知らない名前は何も言わない
        Assert.Null(LocalCatalog.MismatchHint("my-own-model", false));
        Assert.Null(LocalCatalog.MismatchHint("", true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 新しく入れた人の既定のプリセットは最初から内蔵エンジンの名前で_ログに出る(bool portable)
    {
        var p = MakePaths("fresh" + portable, portable);
        var cfg = new ConfigStore(p);
        cfg.Load();
        var m = ModelsOf(cfg);
        Assert.Contains("PaddleOCR-VL-1.8", m);
        Assert.Contains("glm-ocr", m);
        Assert.Contains(LocalCatalog.TranslateSmallName, m);
        foreach (string name in m.Where(x => x.Length > 0)) Assert.NotNull(LocalCatalog.Find(name));   // 既定のプリセットのモデルは、どれも内蔵エンジンの一覧にある（J202）
        Assert.DoesNotContain(ConfigStore.TablePresetModel, m);
        Assert.DoesNotContain(ConfigStore.TranslatePresetModel, m);
        string log = File.ReadAllText(p.AppLogFile);
        Assert.Contains("新しく入れたので、既定のプリセット", log);
        Assert.Contains("PaddleOCR-VL-1.8", log);
        // 保存されている
        var cfg2 = new ConfigStore(p);
        cfg2.Load();
        Assert.Equal(m, ModelsOf(cfg2));
    }

    [Fact]
    public void すでに設定がある人のプリセットは_起動しても書き換えない_ふつうの版もOllama_持ち運び版も()
    {
        foreach (bool portable in new[] { false, true })
        {
            var p = MakePaths("old" + portable, portable);
            Directory.CreateDirectory(p.Root);
            File.WriteAllText(p.ConfigJson, portable ? "{ }" : "{ \"engine\": \"local\" }");   // 内蔵エンジンで始めても書き換えない
            var cfg = new ConfigStore(p);
            cfg.Load();
            var m = ModelsOf(cfg);
            Assert.Contains(ConfigStore.TablePresetModel, m);       // Ollama の名前のまま
            Assert.DoesNotContain("PaddleOCR-VL-1.8", m);
            var cfg2 = new ConfigStore(p);
            cfg2.Load();
            Assert.Equal(m, ModelsOf(cfg2));
        }
    }

    [Fact]
    public void 新規でもOllamaで始める時は_既定のプリセットはOllamaの名前のまま()
    {
        var p = MakePaths("ollamafresh", false);
        Directory.CreateDirectory(p.Root);
        File.WriteAllText(p.ConfigJson, "{ \"engine\": \"ollama\" }");
        var cfg = new ConfigStore(p);
        cfg.Load();
        Assert.Contains(ConfigStore.TablePresetModel, ModelsOf(cfg));
    }
}
