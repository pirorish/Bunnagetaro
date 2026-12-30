using System;
using System.IO;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>
/// どちらのエンジンで始めるか（J199）。設定 engine が無い時、ふつうの版は
/// 設定ファイルがあった（前の版から上げた）なら ollama、無かった（新しく入れた）なら local を書き込み、ログに出す。
/// 持ち運び版は今まで通り（何も書かず、内蔵エンジン）。
/// </summary>
public class EngineDecisionTests : IDisposable
{
    private readonly string _temp;

    public EngineDecisionTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_engdec_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
    }

    public void Dispose() { try { Directory.Delete(_temp, true); } catch { } }

    private Paths MakePaths(string id, bool portable)
    {
        string exe = Path.Combine(_temp, "exe_" + id);
        Directory.CreateDirectory(exe);
        if (portable) File.WriteAllText(Path.Combine(exe, Paths.PortableMarker), "p");
        return new Paths(Path.Combine(_temp, "data_" + id), exe);
    }

    private static string LogText(Paths p)
    {
        return File.Exists(p.AppLogFile) ? File.ReadAllText(p.AppLogFile) : "";
    }

    [Fact]
    public void 新しく入れた人_設定ファイル無し_は_localを書き込みログに出す()
    {
        var p = MakePaths("new", false);
        AppLog.Init(p);
        var cfg = new ConfigStore(p);
        cfg.Load();
        Assert.Equal("local", cfg.GetStr("engine", ""));
        Assert.True(LocalEngine.WantedFor(p, cfg));
        Assert.Contains("\"engine\": \"local\"", File.ReadAllText(p.ConfigJson));   // 画面の外にも見える形で保存される
        Assert.Contains("engine=local", LogText(p));
    }

    [Fact]
    public void 前の版から上げた人_設定ファイルあり_engine無し_は_ollamaを書き込みログに出す()
    {
        var p = MakePaths("old", false);
        Directory.CreateDirectory(p.Root);
        File.WriteAllText(p.ConfigJson, "{ \"base_url\": \"http://localhost:11434\" }");
        AppLog.Init(p);
        var cfg = new ConfigStore(p);
        cfg.Load();
        Assert.Equal("ollama", cfg.GetStr("engine", ""));
        Assert.False(LocalEngine.WantedFor(p, cfg));
        Assert.Contains("\"engine\": \"ollama\"", File.ReadAllText(p.ConfigJson));
        Assert.Contains("engine=ollama", LogText(p));
        Assert.Contains("Ollama", LogText(p));
    }

    [Fact]
    public void engineがすでにある設定は書き換えない()
    {
        var p = MakePaths("has", false);
        Directory.CreateDirectory(p.Root);
        File.WriteAllText(p.ConfigJson, "{ \"engine\": \"local\" }");
        var cfg = new ConfigStore(p);
        cfg.Load();
        Assert.Equal("local", cfg.GetStr("engine", ""));
    }

    [Fact]
    public void 持ち運び版は今まで通り_engineを書かず内蔵エンジン()
    {
        var p = MakePaths("port", true);
        var cfg = new ConfigStore(p);
        cfg.Load();
        Assert.Equal("", cfg.GetStr("engine", ""));
        Assert.True(LocalEngine.WantedFor(p, cfg));
    }
}
