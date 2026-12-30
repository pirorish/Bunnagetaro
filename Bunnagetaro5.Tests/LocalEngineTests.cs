using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>
/// 持ち運び版の内蔵エンジン（J192）。本物の llama-server もモデルも使わない。
/// 偽の llama-server（自分で立てた小さな HTTP: /health と /v1/chat/completions）と、
/// 偽の子プロセス（何もせず待つだけの PowerShell）で、立ち上げ・止め・話しかけを確かめる。
/// </summary>
public class LocalEngineTests : IDisposable
{
    private readonly string _temp;
    private readonly string _models;
    private readonly FakeLlama _fake = new();
    private readonly List<LocalEngine> _engines = new();

    private static readonly string Ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    public LocalEngineTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_local_" + Guid.NewGuid().ToString("N"));
        _models = Path.Combine(_temp, "models");
        Directory.CreateDirectory(_models);
        AddModel("glm-ocr", mmproj: true);
        AddModel("text-only", mmproj: false);
        AddModel("other", mmproj: true);
    }

    public void Dispose()
    {
        LocalEngine.Disable();
        foreach (var e in _engines) e.Dispose();
        _fake.Dispose();
        try { Directory.Delete(_temp, true); } catch { }
    }

    private void AddModel(string name, bool mmproj)
    {
        string d = Path.Combine(_models, name);
        Directory.CreateDirectory(d);
        // 一覧（LocalCatalog）にあるモデルは、一覧どおりのファイルを全部置く（J207: そろっていないと「入っていない」）
        if (LocalCatalog.All.FirstOrDefault(e => e.Name == name) is { } entry)
        {
            foreach (var f in entry.Files) File.WriteAllText(Path.Combine(d, f), "x");
            return;
        }
        File.WriteAllText(Path.Combine(d, name + "-Q8_0.gguf"), "x");
        if (mmproj) File.WriteAllText(Path.Combine(d, "mmproj-" + name + ".gguf"), "x");
    }

    /// <summary>偽の子プロセス（PowerShell で眠るだけ）と偽のポートで動くエンジン</summary>
    private LocalEngine NewEngine(string? sleepCmd = null, string? exe = null)
    {
        var e = new LocalEngine(exe ?? Ps, _models)
        {
            HealthPollMs = 30,
            HealthTimeout = TimeSpan.FromSeconds(20),
            PickPort = () => _fake.Port,
            ArgsBuilder = (_, _, _) => new[] { "-NoProfile", "-NonInteractive", "-Command", sleepCmd ?? "Start-Sleep 600" },
        };
        _engines.Add(e);
        return e;
    }

    private static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static bool WaitDead(int pid, int ms = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (Alive(pid)) { if (sw.ElapsedMilliseconds > ms) return false; Thread.Sleep(30); }
        return true;
    }

    // ---- 偽の llama-server ----

    private sealed class FakeLlama : IDisposable
    {
        private readonly HttpListener _l = new();
        public int Port { get; }
        public int HealthStatus = 200;
        public Func<HttpListenerContext, Task>? Chat;
        public readonly List<string> ChatBodies = new();
        private readonly CancellationTokenSource _cts = new();

        public FakeLlama()
        {
            var t = new TcpListener(IPAddress.Loopback, 0);
            t.Start();
            Port = ((IPEndPoint)t.LocalEndpoint).Port;
            t.Stop();
            _l.Prefixes.Add("http://127.0.0.1:" + Port + "/");
            _l.Start();
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext c;
                try { c = await _l.GetContextAsync(); }
                catch { return; }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string path = c.Request.Url!.AbsolutePath;
                        if (path == "/health") { c.Response.StatusCode = HealthStatus; c.Response.Close(Encoding.UTF8.GetBytes("{}"), false); }
                        else if (path == "/v1/chat/completions")
                        {
                            using (var sr = new StreamReader(c.Request.InputStream, Encoding.UTF8)) lock (ChatBodies) ChatBodies.Add(sr.ReadToEnd());
                            if (Chat is null) { c.Response.StatusCode = 500; c.Response.Close(); }
                            else await Chat(c);
                        }
                        else { c.Response.StatusCode = 404; c.Response.Close(); }
                    }
                    catch { try { c.Response.Abort(); } catch { } }
                });
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _l.Close(); } catch { }
        }

        public static async Task Sse(HttpListenerContext c, params string[] events)
        {
            c.Response.ContentType = "text/event-stream";
            c.Response.SendChunked = true;
            foreach (string e in events)
            {
                byte[] b = Encoding.UTF8.GetBytes("data: " + e + "\n\n");
                await c.Response.OutputStream.WriteAsync(b);
                await c.Response.OutputStream.FlushAsync();
            }
            c.Response.Close();
        }
    }

    private static JsonObject Cfg(string model, string? think = null)
    {
        var o = new JsonObject { ["model"] = model, ["ollama_num_ctx"] = 4096, ["ollama_num_predict"] = 321, ["ollama_temperature"] = 0.25 };
        if (think is not null) o["ollama_think"] = think;
        return o;
    }

    private static JsonArray Msgs() => new()
    {
        new JsonObject { ["role"] = "user", ["content"] = "read this", ["images"] = new JsonArray("iVBORw0KGgoAAA") },
    };

    // ---- モデルの置き場所 ----

    [Fact]
    public void モデルのフォルダ名と本体_mmprojの見つけ方()
    {
        Assert.Equal("hf.co_PaddlePaddle_PaddleOCR-VL-1.8", LocalModels.DirNameOf("hf.co/PaddlePaddle/PaddleOCR-VL-1.8"));
        var f = LocalModels.Resolve(_models, "glm-ocr")!;
        Assert.EndsWith("GLM-OCR-Q8_0.gguf", f.Model);
        Assert.EndsWith("mmproj-GLM-OCR-Q8_0.gguf", f.Mmproj);
        Assert.Null(LocalModels.Resolve(_models, "text-only")!.Mmproj);
        Assert.Null(LocalModels.Resolve(_models, "nothing"));
        // 途中まで落とした .part は数えない
        Directory.CreateDirectory(Path.Combine(_models, "partial"));
        File.WriteAllText(Path.Combine(_models, "partial", "a.gguf.part"), "x");
        Assert.Null(LocalModels.Resolve(_models, "partial"));
        var inst = LocalModels.Installed(_models);
        Assert.Equal(new[] { "glm-ocr", "other", "text-only" }, inst.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal(2, inst["glm-ocr"]);
    }

    [Fact]
    public void llama_serverの引数は_本体_mmproj_ローカル_ポート_jinja_文脈()
    {
        var f = new LocalModelFiles("d", @"C:\m\a.gguf", @"C:\m\mmproj-a.gguf");
        Assert.Equal(new[] { "-m", @"C:\m\a.gguf", "--mmproj", @"C:\m\mmproj-a.gguf", "--host", "127.0.0.1", "--port", "5555", "--jinja", "-c", "8192", "-np", "1", "--no-webui" },
            LocalEngine.DefaultArgs(f, 5555, 8192));
        Assert.DoesNotContain("--mmproj", LocalEngine.DefaultArgs(new LocalModelFiles("d", "a.gguf", null), 1, 2048));
    }

    // ---- 立ち上げ・止め ----

    [Fact]
    public async Task 立ち上げは健康が通ってから返り_同じモデルは立ち上げ直さず_違えば替える()
    {
        var e = NewEngine();
        string url = await e.EnsureAsync("glm-ocr", 4096);
        Assert.Equal("http://127.0.0.1:" + _fake.Port, url);
        int pid = e.ProcessId;
        Assert.True(Alive(pid));
        using (var p = Process.GetProcessById(pid)) Assert.Equal(IntPtr.Zero, p.MainWindowHandle);   // 窓は出さない
        Assert.Equal("glm-ocr", e.RunningModel);

        await e.EnsureAsync("glm-ocr", 4096);
        Assert.Equal(pid, e.ProcessId);

        await e.EnsureAsync("other", 4096);
        Assert.NotEqual(pid, e.ProcessId);
        Assert.True(WaitDead(pid));

        int pid2 = e.ProcessId;
        await e.EnsureAsync("other", 8192);   // 文脈の長さが変わっても立ち上げ直す
        Assert.NotEqual(pid2, e.ProcessId);
        Assert.True(WaitDead(pid2));
    }

    [Fact]
    public async Task 止めると子が終わり_Disposeでも終わる()
    {
        var e = NewEngine();
        await e.EnsureAsync("glm-ocr", 4096);
        int pid = e.ProcessId;
        e.StopIfModel("other");   // 載せていないモデルの降ろしでは止めない
        Assert.True(Alive(pid));
        e.StopIfModel("glm-ocr");
        Assert.True(WaitDead(pid));
        Assert.Equal(0, e.ProcessId);

        await e.EnsureAsync("glm-ocr", 4096);
        int pid2 = e.ProcessId;
        e.Dispose();
        Assert.True(WaitDead(pid2));
    }

    [Fact]
    public async Task J213_使うエンジンは1か所で決まり_内蔵を有効にすると内蔵_やめるとOllama()
    {
        LocalEngine.Disable();
        Assert.Same(OllamaEngine.Instance, LlmEngines.Current);
        Assert.False(LlmEngines.Current.IsBuiltin);
        var e = NewEngine();
        LocalEngine.Enable(e);
        Assert.Same(e, LlmEngines.Current);
        Assert.True(LlmEngines.Current.IsBuiltin);
        // 入口（OllamaClient）からも内蔵へ行く: 入っている一覧・絵を読めるか・一覧と比べる名前
        var info = await OllamaClient.GetTagInfoAsync("http://127.0.0.1:1");
        Assert.Contains("glm-ocr", info.Keys);
        Assert.True(await OllamaClient.ModelHasVisionAsync(new JsonObject(), "glm-ocr"));
        Assert.False(await OllamaClient.ModelHasVisionAsync(new JsonObject(), "text-only"));
        Assert.True(LlmEngines.Current.OnThisPc(new JsonObject { ["base_url"] = "http://192.168.0.9:11434" }));   // 内蔵はいつもこの PC
        LocalEngine.Disable();
        Assert.Same(OllamaEngine.Instance, LlmEngines.Current);
        Assert.False(LlmEngines.Current.OnThisPc(new JsonObject { ["base_url"] = "http://192.168.0.9:11434" }));
        Assert.True(LlmEngines.Current.OnThisPc(new JsonObject { ["base_url"] = "http://localhost:11434" }));
    }

    [Fact]
    public async Task J213_入口から温めると内蔵エンジンが立ち上がり_降ろしは載せているモデルの時だけ止める()
    {
        var e = NewEngine();
        LocalEngine.Enable(e);
        var cfg = new JsonObject();
        await OllamaClient.WarmModelAsync(cfg, "glm-ocr");
        Assert.Equal("glm-ocr", e.RunningModel);
        int pid = e.ProcessId;
        await OllamaClient.UnloadModelAsync(cfg, "other");
        Assert.True(Alive(pid));
        // 前のモデルを渡して別のモデルを温めると、前のは止めて新しい方で立ち上げる
        await OllamaClient.WarmModelAsync(cfg, "other", prevModel: "glm-ocr");
        Assert.Equal("other", e.RunningModel);
        Assert.True(WaitDead(pid));
        await OllamaClient.UnloadModelAsync(cfg, "other");
        Assert.Equal(0, e.ProcessId);
    }

    [Fact]
    public async Task J213_Disposeは錠を返すので_後から呼んだ降ろしが止まったままにならない()
    {
        var e = NewEngine();
        await e.EnsureAsync("glm-ocr", 4096);
        e.Dispose();
        var t = Task.Run(() => e.StopIfModel("glm-ocr"));
        Assert.True(t.Wait(TimeSpan.FromSeconds(5)), "Dispose の後の StopIfModel が錠を待ったまま止まった");
        Assert.Equal(0, e.ProcessId);
    }

    private static JsonObject KeepCfg(string model, int keepMin)
    {
        var o = Cfg(model);
        o["ollama_keep_alive_min"] = keepMin;
        return o;
    }

    [Fact]
    public async Task J214_置いておく時間が過ぎると降ろし_答えを流した後も同じ()
    {
        var e = NewEngine();
        e.KeepAliveMinute = TimeSpan.FromMilliseconds(100);   // 「1分」を 0.1 秒にして確かめる
        await e.LoadAsync(KeepCfg("glm-ocr", 2), "glm-ocr", CancellationToken.None);
        int pid = e.ProcessId;
        Assert.True(Alive(pid));
        Assert.True(WaitDead(pid));            // 2「分」使われなかったので降ろした
        Assert.Equal("", e.RunningModel);
        // 答えを流した後も、そこから数える
        _fake.Chat = c => FakeLlama.Sse(c, "{\"choices\":[{\"delta\":{\"content\":\"a\"},\"finish_reason\":\"stop\"}]}", "[DONE]");
        var cfg = KeepCfg("glm-ocr", 2);
        await e.StreamChatAsync(new ChatRequest(cfg, Msgs(), new JsonObject(), null, null, null, 0, new Dictionary<string, object?>(), null), CancellationToken.None);
        int pid2 = e.ProcessId;
        Assert.NotEqual(0, pid2);
        Assert.True(WaitDead(pid2));
    }

    [Fact]
    public async Task J214_置いておく時間がマイナス1ならずっと置いておき_0ならすぐ降ろす()
    {
        var e = NewEngine();
        e.KeepAliveMinute = TimeSpan.FromMilliseconds(50);
        await e.LoadAsync(KeepCfg("glm-ocr", -1), "glm-ocr", CancellationToken.None);
        int pid = e.ProcessId;
        await Task.Delay(600);
        Assert.True(Alive(pid));               // -1 はずっと
        Assert.Equal("glm-ocr", e.RunningModel);
        await e.LoadAsync(KeepCfg("glm-ocr", 0), "glm-ocr", CancellationToken.None);
        Assert.True(WaitDead(pid));            // 0 はすぐ降ろす（同じモデルなので立ち上げ直さず、同じ子が終わる）
    }

    [Fact]
    public async Task J214_待っている間にまた使うと_降ろす予約はやめて数え直す()
    {
        var e = NewEngine();
        e.KeepAliveMinute = TimeSpan.FromMilliseconds(400);
        await e.LoadAsync(KeepCfg("glm-ocr", 1), "glm-ocr", CancellationToken.None);   // 0.4 秒後に降ろす予約
        int pid = e.ProcessId;
        await e.LoadAsync(KeepCfg("glm-ocr", -1), "glm-ocr", CancellationToken.None);  // また使った（今度は -1＝ずっと）
        await Task.Delay(1000);
        Assert.True(Alive(pid));               // 前の予約では降ろさない
        Assert.Equal(pid, e.ProcessId);
    }

    [Fact]
    public async Task 親が先に落ちてもジョブが閉じられれば子は残らない()
    {
        var e = NewEngine();
        await e.EnsureAsync("glm-ocr", 4096);
        int pid = e.ProcessId;
        e.CloseJobForTest();   // Kill は呼ばない（アプリが強制終了した時と同じ）
        Assert.True(WaitDead(pid));
    }

    [Fact]
    public async Task 健康が通らないと時間切れの文で失敗し_子も止める()
    {
        _fake.HealthStatus = 503;
        var e = NewEngine();
        e.HealthTimeout = TimeSpan.FromSeconds(1);
        var ex = await Assert.ThrowsAsync<OllamaException>(() => e.EnsureAsync("glm-ocr", 4096));
        Assert.Contains("準備できません", ex.Message);
        Assert.Equal(0, e.ProcessId);
    }

    [Fact]
    public async Task 子がすぐ終わると終了コード入りの文で失敗する()
    {
        _fake.HealthStatus = 503;   // 健康は通らない（終わったことを先に見つけるはず）
        var e = NewEngine("exit 3");
        var ex = await Assert.ThrowsAsync<OllamaException>(() => e.EnsureAsync("glm-ocr", 4096));
        Assert.Contains("3", ex.Message);
        Assert.Contains("終わりました", ex.Message);
    }

    [Fact]
    public async Task モデルのファイルが無い_エンジンが無い_はっきりした文で失敗する()
    {
        var e = NewEngine();
        var ex = await Assert.ThrowsAsync<OllamaException>(() => e.EnsureAsync("nothing", 4096));
        Assert.Contains("nothing", ex.Message);
        var e2 = NewEngine(exe: Path.Combine(_temp, "no-such.exe"));
        var ex2 = await Assert.ThrowsAsync<OllamaException>(() => e2.EnsureAsync("glm-ocr", 4096));
        Assert.Contains("no-such.exe", ex2.Message);
    }

    // ---- 話しかける ----

    [Fact]
    public async Task 話しかけは_OpenAI形式で送り_本文と思考を別々に受け_全文を渡す()
    {
        _fake.Chat = c => FakeLlama.Sse(c,
            "{\"choices\":[{\"delta\":{\"reasoning_content\":\"hmm \"}}]}",
            "{\"choices\":[{\"delta\":{\"reasoning_content\":\"ok\"}}]}",
            "{\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}",
            "{\"choices\":[{\"delta\":{\"content\":\"lo \"}}]}",
            "{\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}],\"timings\":{\"prompt_n\":7,\"predicted_n\":3,\"predicted_per_second\":12.34}}",
            "[DONE]");
        var e = NewEngine();
        var deltas = new List<string>();
        var thinks = new List<string>();
        var stats = new Dictionary<string, object?>();
        var sink = new List<Dictionary<string, object?>>();
        string r = await e.StreamChatAsync(Cfg("glm-ocr", think: "on"), Msgs(), deltas.Add, thinks.Add, CancellationToken.None, null, 0, stats, sink);
        Assert.Equal("Hello", r);
        Assert.Equal("Hello ", deltas[^1]);
        Assert.Equal("hmm ok", thinks[^1]);
        Assert.Equal("stop", stats["done_reason"]);
        Assert.Equal(3L, stats["eval_count"]);
        Assert.Equal(7L, stats["prompt_eval_count"]);
        Assert.Equal(12.3, stats["tokens_per_sec"]);
        Assert.Single(sink);

        var body = JsonNode.Parse(_fake.ChatBodies[0])!.AsObject();
        Assert.True(body["stream"]!.GetValue<bool>());
        Assert.Equal(321, body["max_tokens"]!.GetValue<int>());
        Assert.Equal(0.25, body["temperature"]!.GetValue<double>());
        Assert.True(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        var parts = body["messages"]![0]!["content"]!.AsArray();
        Assert.Equal("image_url", parts[0]!["type"]!.GetValue<string>());
        Assert.Equal("data:image/png;base64,iVBORw0KGgoAAA", parts[0]!["image_url"]!["url"]!.GetValue<string>());
        Assert.Equal("read this", parts[1]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task 翻訳のモデル_絵の部品なし_は_文字だけを渡して動き_絵の部品の引数は付かない()
    {
        AddModel(LocalCatalog.TranslateSmallName, mmproj: false);   // 本物と同じ名前・絵の部品なし（偽のファイル）
        _fake.Chat = c => FakeLlama.Sse(c, "{\"choices\":[{\"delta\":{\"content\":\"こんにちは\"}}]}", "[DONE]");
        var e = NewEngine();
        var msgs = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = "[plamo-translate]\ntarget_lang=ja" },
            new JsonObject { ["role"] = "user", ["content"] = "Hello" },   // 絵ではなく文字（文字起こしの後）
        };
        string r = await e.StreamChatAsync(Cfg(LocalCatalog.TranslateSmallName), msgs, null, null, CancellationToken.None, null, 0, new Dictionary<string, object?>(), null);
        Assert.Equal("こんにちは", r);
        Assert.Equal(LocalCatalog.TranslateSmallName, e.RunningModel);
        Assert.False(e.HasVision(LocalCatalog.TranslateSmallName));
        string body = _fake.ChatBodies[0];
        Assert.DoesNotContain("image_url", body);
        Assert.Contains("Hello", body);
        Assert.Contains("target_lang=ja", body);
        var f = LocalModels.Resolve(_models, LocalCatalog.TranslateSmallName)!;
        Assert.DoesNotContain("--mmproj", LocalEngine.DefaultArgs(f, 1, 2048));
    }

    [Fact]
    public async Task 思考をモデル任せにすると_chat_template_kwargsは送らない()
    {
        _fake.Chat = c => FakeLlama.Sse(c, "{\"choices\":[{\"delta\":{\"content\":\"a\"},\"finish_reason\":\"length\"}]}", "[DONE]");
        var e = NewEngine();
        var stats = new Dictionary<string, object?>();
        string r = await e.StreamChatAsync(Cfg("glm-ocr"), Msgs(), null, null, CancellationToken.None, 50, 0, stats, null);
        Assert.Equal("a", r);
        Assert.Equal("length", stats["done_reason"]);
        var body = JsonNode.Parse(_fake.ChatBodies[0])!.AsObject();
        Assert.Null(body["chat_template_kwargs"]);
        Assert.Equal(50, body["max_tokens"]!.GetValue<int>());
    }

    [Fact]
    public async Task 話しかけの途中でやめると_やめた例外で_失敗の例外ではない()
    {
        var gate = new TaskCompletionSource();
        _fake.Chat = async c =>
        {
            c.Response.ContentType = "text/event-stream";
            c.Response.SendChunked = true;
            byte[] b = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"x\"}}]}\n\n");
            await c.Response.OutputStream.WriteAsync(b);
            await c.Response.OutputStream.FlushAsync();
            await gate.Task;   // この先は送らない
        };
        var e = NewEngine();
        using var cts = new CancellationTokenSource();
        var first = new TaskCompletionSource();
        var task = e.StreamChatAsync(Cfg("glm-ocr"), Msgs(), _ => first.TrySetResult(), null, cts.Token, null, 0, new(), null);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(20));
        cts.Cancel();
        await Assert.ThrowsAsync<OllamaCancelledException>(() => task);
        gate.TrySetResult();
    }

    [Fact]
    public async Task エンジンがHTTPの失敗を返すとその文で失敗し_途中で切れた応答は切れた文で失敗する()
    {
        var e = NewEngine();
        var ex = await Assert.ThrowsAsync<OllamaException>(() => e.StreamChatAsync(Cfg("glm-ocr"), Msgs(), null, null, CancellationToken.None, null, 0, new(), null));
        Assert.Contains("HTTP 500", ex.Message);
        _fake.Chat = c => FakeLlama.Sse(c, "{\"choices\":[{\"delta\":{\"content\":\"x\"}}]}");   // finish も DONE も無いまま閉じる
        var ex2 = await Assert.ThrowsAsync<OllamaException>(() => e.StreamChatAsync(Cfg("glm-ocr"), Msgs(), null, null, CancellationToken.None, null, 0, new(), null));
        Assert.Contains("途中で切れました", ex2.Message);
    }

    // ---- OllamaClient からの入口 ----

    [Fact]
    public async Task 内蔵エンジンを有効にすると_OllamaClientの入口が内蔵へ向く()
    {
        _fake.Chat = c => FakeLlama.Sse(c, "{\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}", "[DONE]");
        var e = NewEngine();
        LocalEngine.Enable(e);
        Assert.Equal(3, (await OllamaClient.GetTagInfoAsync("http://127.0.0.1:1")).Count);
        Assert.True(await OllamaClient.ModelHasVisionAsync(Cfg("glm-ocr"), "glm-ocr"));
        Assert.False(await OllamaClient.ModelHasVisionAsync(Cfg("text-only"), "text-only"));
        Assert.Null(await OllamaClient.ModelHasVisionAsync(Cfg("nothing"), "nothing"));

        await OllamaClient.WarmModelAsync(Cfg("glm-ocr"), "glm-ocr");
        Assert.Equal("glm-ocr", e.RunningModel);
        await OllamaClient.WarmModelAsync(Cfg("other"), "other", "glm-ocr");
        Assert.Equal("other", e.RunningModel);

        string r = await OllamaClient.StreamChatAsync(Cfg("glm-ocr"), Msgs(), null, null);
        Assert.Equal("ok", r);
        Assert.Equal("glm-ocr", e.RunningModel);   // 話しかけたモデルへ替わる

        int pid = e.ProcessId;
        await OllamaClient.UnloadModelAsync(Cfg("glm-ocr"), "glm-ocr");
        Assert.True(WaitDead(pid));
    }

    [Fact]
    public void 内蔵エンジンは設定engineで決まり_ollamaなら使わない()
    {
        string exe = Path.Combine(_temp, "app");
        Directory.CreateDirectory(exe);
        var normal = new Paths(Path.Combine(_temp, "d1"), exe);
        var cfgN = new ConfigStore(normal);
        cfgN.Load();
        Assert.True(LocalEngine.WantedFor(normal, cfgN));   // 新しく入れた（設定ファイル無し）ふつうの版は local（J199）
        cfgN.SetStr("engine", "ollama");
        Assert.False(LocalEngine.WantedFor(normal, cfgN));

        File.WriteAllText(Path.Combine(exe, Paths.PortableMarker), "p");
        var port = new Paths(Path.Combine(_temp, "d2"), exe);
        var cfgP = new ConfigStore(port);
        cfgP.Load();
        Assert.True(LocalEngine.WantedFor(port, cfgP));   // 持ち運び版の既定は local
        cfgP.SetStr("engine", "ollama");
        Assert.False(LocalEngine.WantedFor(port, cfgP));
        Assert.Null(LocalEngine.Active);   // ふつうに流す時は Ollama のまま
    }
}
