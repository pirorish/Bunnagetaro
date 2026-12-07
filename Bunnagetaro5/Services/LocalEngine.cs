using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bunnagetaro5.Services;

/// <summary>
/// 持ち運び版の内蔵エンジン（llama.cpp の llama-server）。Ollama の代わりに、アプリが子プロセスで立ち上げて使う。
/// ・使うモデルが決まったら llama-server を立ち上げ、/health が OK になるまで待つ。別のモデルに替える時は止めて立ち上げ直す。
/// ・窓は出さない。Job Object（閉じると中が終わる）に入れ、アプリが落ちても残らないようにする。終了時は止める。
/// ・話しかけるのは OpenAI 形式（/v1/chat/completions・stream）。OllamaClient.StreamChatAsync と同じ形で呼べる。
/// どちらを使うかは設定 engine（持ち運び版の既定は local）。ふつうの版では Active は常に null。
/// </summary>
public sealed class LocalEngine : IDisposable
{
    /// <summary>いま使っている内蔵エンジン（無ければ null＝Ollama を使う）</summary>
    public static LocalEngine? Active { get; private set; }

    /// <summary>内蔵エンジンを使う。前の物があれば止める</summary>
    public static void Enable(LocalEngine engine)
    {
        var old = Active;
        Active = engine;
        if (!ReferenceEquals(old, engine)) old?.Dispose();
    }

    /// <summary>内蔵エンジンをやめる（止めて、Ollama へ戻す）</summary>
    public static void Disable()
    {
        var old = Active;
        Active = null;
        old?.Dispose();
    }

    /// <summary>設定 engine を読む。ollama でなければ内蔵（local）。engine が無い時は local
    /// （ふつうの版は ConfigStore.Load が起動の時に engine を必ず書くので、無いのは持ち運び版だけ）</summary>
    public static bool WantedFor(Paths paths, ConfigStore cfg)
    {
        _ = paths;
        string e = cfg.GetStr("engine", "local").Trim().ToLowerInvariant();
        return e != "ollama";
    }

    /// <summary>この paths の持ち運び版の内蔵エンジンを作る（まだ立ち上げない）</summary>
    public static LocalEngine CreateFor(Paths paths)
        => new(Path.Combine(paths.EngineDir, "llama-server.exe"), paths.ModelsDir);

    // ---- 立ち上げ ----

    /// <summary>/health が OK になるまで待つ上限（USB メモリからの読み込みは遅いので長め）</summary>
    public TimeSpan HealthTimeout { get; set; } = TimeSpan.FromSeconds(300);

    /// <summary>/health を問い合わせる間隔（ミリ秒。テストで縮める）</summary>
    internal int HealthPollMs { get; set; } = 250;

    /// <summary>llama-server に渡す引数を作る（本体・絵の部品・ポート・文脈の長さ）。テストが差し替える</summary>
    internal Func<LocalModelFiles, int, int, IEnumerable<string>> ArgsBuilder { get; set; } = DefaultArgs;

    /// <summary>空いているポートを選ぶ。テストが差し替える</summary>
    internal Func<int> PickPort { get; set; } = FreePort;

    private readonly string _exePath;
    private readonly string _modelsDir;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly object _tailLock = new();
    private readonly Queue<string> _tail = new();
    private LocalJob? _job;
    private Process? _proc;
    private int _port;
    private string _runKey = "";
    private string _runModel = "";
    private bool _disposed;

    public LocalEngine(string exePath, string modelsDir)
    {
        _exePath = exePath;
        _modelsDir = modelsDir;
        _http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>いま動いているエンジンのプロセス番号（動いていなければ 0）</summary>
    internal int ProcessId => _proc is { HasExited: false } p ? p.Id : 0;

    /// <summary>モデルを置く所（Data の models）</summary>
    internal string ModelsDir => _modelsDir;

    /// <summary>いま載せているモデル名（無ければ空）</summary>
    public string RunningModel => _proc is { HasExited: false } ? _runModel : "";

    /// <summary>いまのエンジンの URL（動いていなければ空）</summary>
    internal string BaseUrl => _port > 0 ? "http://127.0.0.1:" + _port : "";

    /// <summary>テスト用: Job を閉じる（Kill を呼ばずに子が終わることを確かめる）</summary>
    internal void CloseJobForTest() { _job?.Dispose(); }

    internal static IEnumerable<string> DefaultArgs(LocalModelFiles f, int port, int ctx)
    {
        var a = new List<string> { "-m", f.Model };
        if (f.Mmproj is not null) { a.Add("--mmproj"); a.Add(f.Mmproj); }
        a.AddRange(new[] { "--host", "127.0.0.1", "--port", port.ToString(CultureInfo.InvariantCulture), "--jinja",
                           "-c", ctx.ToString(CultureInfo.InvariantCulture), "-np", "1", "--no-webui" });
        return a;
    }

    /// <summary>llama-server に渡す1行の文（記録・テスト用）</summary>
    internal static string CommandLine(string exe, IEnumerable<string> args)
        => "\"" + exe + "\" " + string.Join(" ", args.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));

    internal static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; }
        finally { l.Stop(); }
    }

    /// <summary>モデルが載ったエンジンを用意して URL を返す。同じモデル・文脈なら立ち上げ直さない。違えば止めて立ち上げ直す</summary>
    public async Task<string> EnsureAsync(string model, int ctx, CancellationToken ct = default)
    {
        model = LocalCatalog.Canonical(model);   // 一覧の名前の書き方にそろえるだけ（別のモデルへは読み替えない）
        if (model.Length == 0) throw new OllamaException(Lang.T("モデルが選ばれていません", "No model selected"));
        await _lock.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            string key = model + "|" + ctx.ToString(CultureInfo.InvariantCulture);
            if (_proc is { HasExited: false } && _runKey == key) return BaseUrl;
            StopCore();
            var files = LocalModels.Resolve(_modelsDir, model)
                ?? throw new OllamaException(LocalCatalog.MismatchHint(model, true) is { } hint
                    ? hint   // 「内蔵エンジンでは「…」は使えません。代わりは「…」です（プリセットのモデル欄を直してください）」
                    : LocalCatalog.Find(model) is null
                    ? Lang.T($"内蔵エンジンでは「{model}」は使えません（使えるのは内蔵エンジンの一覧のモデルだけです。プリセットのモデル欄を直してください）",
                             $"The built-in engine cannot use \"{model}\" (only the models in its list; fix the model field of the preset)")
                    : Lang.T($"モデルのファイルがありません: {model}（設定の「モデル」で入れてください）",
                             $"The model file is missing: {model} (install it in Settings > Models)"));
            if (!File.Exists(_exePath))
                throw new OllamaException(Lang.T($"内蔵エンジンがありません: {_exePath}", $"The built-in engine is missing: {_exePath}"));
            int port = PickPort();
            var psi = new ProcessStartInfo(_exePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(_exePath) ?? "",
            };
            var args = ArgsBuilder(files, port, ctx).ToList();
            foreach (string a in args) psi.ArgumentList.Add(a);
            lock (_tailLock) _tail.Clear();
            AppLog.Info("LocalEngine start: " + CommandLine(_exePath, args));
            Process proc;
            try { proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null"); }
            catch (Exception ex)
            {
                throw new OllamaException(Lang.T("内蔵エンジンを立ち上げられません: ", "Cannot start the built-in engine: ") + ex.Message);
            }
            proc.OutputDataReceived += (_, e) => PushTail(e.Data);
            proc.ErrorDataReceived += (_, e) => PushTail(e.Data);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            try
            {
                _job ??= new LocalJob();
                if (!_job.Assign(proc)) AppLog.Warning("LocalEngine: could not assign the process to the job object");
            }
            catch (Exception ex) { AppLog.Warning("LocalEngine: job object failed: " + ex.Message); }
            _proc = proc;
            _port = port;
            _runKey = key;
            _runModel = model;
            try { await WaitHealthAsync(proc, port, ct); }
            catch { StopCore(); throw; }
            AppLog.Info("LocalEngine ready: " + model + " port=" + port);
            return BaseUrl;
        }
        finally { _lock.Release(); }
    }

    private void PushTail(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_tailLock)
        {
            _tail.Enqueue(line);
            while (_tail.Count > 30) _tail.Dequeue();
        }
    }

    private string TailText()
    {
        lock (_tailLock)
        {
            string t = string.Join(" | ", _tail.TakeLast(5));
            return t.Length > 400 ? t[^400..] : t;
        }
    }

    private async Task WaitHealthAsync(Process proc, int port, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string url = "http://127.0.0.1:" + port + "/health";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited)
                throw new OllamaException(Lang.T("内蔵エンジンが立ち上がる前に終わりました（終了コード " + proc.ExitCode + "）: ",
                    "The built-in engine exited before it was ready (exit code " + proc.ExitCode + "): ") + TailText());
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(2));
                using var resp = await _http.GetAsync(url, cts.Token);
                if (resp.IsSuccessStatusCode) return;   // 読み込み中は 503
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (HttpRequestException) { }
            if (sw.Elapsed > HealthTimeout)
                throw new OllamaException(Lang.T($"内蔵エンジンが {(int)HealthTimeout.TotalSeconds} 秒たっても準備できません: ",
                    $"The built-in engine was not ready after {(int)HealthTimeout.TotalSeconds} s: ") + TailText());
            await Task.Delay(HealthPollMs, ct);
        }
    }

    /// <summary>エンジンを止める（動いていなければ何もしない）</summary>
    public void Stop()
    {
        _lock.Wait();
        try { StopCore(); }
        finally { _lock.Release(); }
    }

    /// <summary>そのモデルを載せている時だけ止める（OllamaClient.UnloadModelAsync の相当）</summary>
    public void StopIfModel(string model)
    {
        if (!string.Equals(_runModel, LocalCatalog.Canonical(model), StringComparison.Ordinal)) return;
        Stop();
    }

    private void StopCore()
    {
        var p = _proc;
        _proc = null;
        _port = 0;
        _runKey = "";
        _runModel = "";
        if (p is null) return;
        try
        {
            if (!p.HasExited) p.Kill(true);
            p.WaitForExit(3000);
        }
        catch (Exception ex) { AppLog.Info("LocalEngine stop: " + ex.Message); }
        finally { p.Dispose(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _lock.Wait(TimeSpan.FromSeconds(5)); } catch { }
        try { StopCore(); } catch { }
        try { _job?.Dispose(); } catch { }
        _job = null;
        _http.Dispose();
    }

    // ---- 入っているモデル ----

    /// <summary>入っているモデル（名前→ファイルの大きさ）。OllamaClient.GetTagInfoAsync の相当</summary>
    public Dictionary<string, long> InstalledInfo() => LocalModels.Installed(_modelsDir);

    /// <summary>絵を読めるか（絵の部品 mmproj があるか）。モデルが無ければ null</summary>
    public bool? HasVision(string model)
    {
        var f = LocalModels.Resolve(_modelsDir, LocalCatalog.Canonical(model));
        return f is null ? null : f.Mmproj is not null;
    }

    // ---- 話しかける（/v1/chat/completions） ----

    /// <summary>Ollama 形式の messages（images に base64）を OpenAI 形式（image_url の data URL）へ</summary>
    internal static JsonArray ToOpenAiMessages(JsonArray messages)
    {
        var outp = new JsonArray();
        foreach (var node in messages)
        {
            if (node is not JsonObject m) continue;
            string role = m["role"] is { } r && r.GetValueKind() == JsonValueKind.String ? r.GetValue<string>() : "user";
            string text = m["content"] is { } c && c.GetValueKind() == JsonValueKind.String ? c.GetValue<string>() : "";
            var o = new JsonObject { ["role"] = role };
            if (m["images"] is JsonArray imgs && imgs.Count > 0)
            {
                var parts = new JsonArray();
                foreach (var img in imgs)
                {
                    if (img is null || img.GetValueKind() != JsonValueKind.String) continue;
                    string b64 = img.GetValue<string>();
                    parts.Add(new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject { ["url"] = "data:" + MimeOf(b64) + ";base64," + b64 },
                    });
                }
                parts.Add(new JsonObject { ["type"] = "text", ["text"] = text });
                o["content"] = parts;
            }
            else o["content"] = text;
            outp.Add(o);
        }
        return outp;
    }

    private static string MimeOf(string b64)
    {
        if (b64.StartsWith("/9j/", StringComparison.Ordinal)) return "image/jpeg";
        if (b64.StartsWith("R0lG", StringComparison.Ordinal)) return "image/gif";
        if (b64.StartsWith("UklG", StringComparison.Ordinal)) return "image/webp";
        return "image/png";
    }

    /// <summary>
    /// ぶん投げ1回（OllamaClient.StreamChatAsync と同じ約束）。onDelta / onThinking には「これまでの全文」を渡す。
    /// 「やめる」（ct）は OllamaCancelledException。本文に思考は混ぜない。
    /// </summary>
    public async Task<string> StreamChatAsync(JsonObject cfg, JsonArray messages,
        Action<string>? onDelta, Action<string>? onThinking, CancellationToken ct,
        int? numPredict, double deltaMinIntervalSec, Dictionary<string, object?> stats,
        List<Dictionary<string, object?>>? statsSink)
    {
        string model = OllamaClient.ModelOf(cfg).Trim();
        int ctx = (int)OllamaClient.GenSetting(cfg, "ollama_num_ctx");
        var t0 = Stopwatch.GetTimestamp();
        string baseUrl;
        try { baseUrl = await EnsureAsync(model, ctx, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OllamaCancelledException(); }

        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = ToOpenAiMessages(messages),
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["temperature"] = OllamaClient.GenSetting(cfg, "ollama_temperature"),
            ["max_tokens"] = numPredict ?? (int)OllamaClient.GenSetting(cfg, "ollama_num_predict"),
        };
        bool? think = OllamaClient.ThinkFlag(cfg);
        if (think.HasValue) payload["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = think.Value };

        HttpResponseMessage resp;
        try
        {
            using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v1/chat/completions") { Content = content };
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OllamaCancelledException(); }
        catch (HttpRequestException ex)
        {
            throw new OllamaException(Lang.T("内蔵エンジンに接続できません: ", "Cannot connect to the built-in engine: ") + ex.Message);
        }

        using (resp)
        {
            if ((int)resp.StatusCode != 200)
            {
                string detail;
                try { detail = await resp.Content.ReadAsStringAsync(ct); } catch { detail = ""; }
                try { if (JsonNode.Parse(detail) is JsonObject eo && eo["error"] is JsonObject ee && ee["message"] is { } em) detail = em.ToString(); } catch (JsonException) { }
                throw new OllamaException($"HTTP {(int)resp.StatusCode}: {(detail.Length > 200 ? detail[..200] : detail)}");
            }
            using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(ct));
            var parts = new List<string>();
            var thinkParts = new List<string>();
            string? finish = null;
            bool doneSeen = false;
            double nextPush = 0, nextPushThink = 0;
            var tStream = Stopwatch.GetTimestamp();
            while (true)
            {
                if (ct.IsCancellationRequested) throw new OllamaCancelledException();
                if (Stopwatch.GetElapsedTime(tStream).TotalSeconds > OllamaClient.StreamTotalTimeoutSec)
                    throw new OllamaException($"translation generation exceeded {OllamaClient.StreamTotalTimeoutSec}s");
                string? line;
                try
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(TimeSpan.FromSeconds(OllamaClient.StreamReadTimeoutSec));
                    line = await reader.ReadLineAsync(readCts.Token);
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw new OllamaCancelledException();
                    throw new OllamaException(Lang.T($"model の返事がありません（{OllamaClient.StreamReadTimeoutSec}秒 待ちました）", $"No reply from the model (waited {OllamaClient.StreamReadTimeoutSec} s)"));
                }
                catch (IOException ex)
                {
                    if (ct.IsCancellationRequested) throw new OllamaCancelledException();
                    throw new OllamaException(Lang.T("接続が切れました: ", "Connection lost: ") + ex.Message);
                }
                if (line is null) break;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string data = line[5..].Trim();
                if (data.Length == 0) continue;
                if (data == "[DONE]") { doneSeen = true; break; }
                JsonNode? node;
                try { node = JsonNode.Parse(data); }
                catch (JsonException) { continue; }
                if (node is not JsonObject obj) continue;
                if (obj["error"] is { } err)
                    throw new OllamaException(err is JsonObject eo && eo["message"] is { } em ? em.ToString() : err.ToString());

                if (obj["choices"] is JsonArray ch && ch.Count > 0 && ch[0] is JsonObject c0)
                {
                    if (c0["delta"] is JsonObject delta)
                    {
                        string chunk = StrOf(delta["content"]);
                        if (chunk.Length > 0)
                        {
                            if (!stats.ContainsKey("first_token_sec"))
                                stats["first_token_sec"] = Math.Round(Stopwatch.GetElapsedTime(t0).TotalSeconds, 3);
                            parts.Add(chunk);
                            if (onDelta is not null)
                            {
                                double now = Stopwatch.GetElapsedTime(t0).TotalSeconds;
                                if (now >= nextPush)
                                {
                                    onDelta(string.Concat(parts));
                                    nextPush = Stopwatch.GetElapsedTime(t0).TotalSeconds + deltaMinIntervalSec;
                                }
                            }
                        }
                        string th = StrOf(delta["reasoning_content"]);
                        if (th.Length > 0)
                        {
                            thinkParts.Add(th);
                            if (onThinking is not null)
                            {
                                double tnow = Stopwatch.GetElapsedTime(t0).TotalSeconds;
                                if (tnow >= nextPushThink)
                                {
                                    onThinking(string.Concat(thinkParts));
                                    nextPushThink = Stopwatch.GetElapsedTime(t0).TotalSeconds + deltaMinIntervalSec;
                                }
                            }
                        }
                    }
                    if (c0["finish_reason"] is { } fr && fr.GetValueKind() == JsonValueKind.String) finish = fr.GetValue<string>();
                }
                if (obj["timings"] is JsonObject tm)
                {
                    CopyNum(stats, tm, "prompt_n", "prompt_eval_count");
                    CopyNum(stats, tm, "predicted_n", "eval_count");
                    if (tm["predicted_per_second"] is { } pps && pps.GetValueKind() == JsonValueKind.Number)
                        stats["tokens_per_sec"] = Math.Round(pps.GetValue<double>(), 1);
                }
                if (obj["usage"] is JsonObject us)
                {
                    CopyNum(stats, us, "prompt_tokens", "prompt_eval_count");
                    CopyNum(stats, us, "completion_tokens", "eval_count");
                }
            }
            if (!doneSeen && finish is null)
            {
                if (ct.IsCancellationRequested) throw new OllamaCancelledException();
                throw new OllamaException(Lang.T("生成が途中で切れました（接続を確認してください）", "Generation was cut off (check the connection)"));
            }
            if (thinkParts.Count > 0) stats["thinking_chars"] = string.Concat(thinkParts).Length;
            stats["done_reason"] = finish ?? "stop";
            stats["total_sec"] = Math.Round(Stopwatch.GetElapsedTime(t0).TotalSeconds, 3);
            statsSink?.Add(stats);
            return string.Concat(parts).Trim();
        }
    }

    private static string StrOf(JsonNode? n) => n is not null && n.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : "";

    private static void CopyNum(Dictionary<string, object?> stats, JsonObject obj, string from, string to)
    {
        if (obj[from] is { } v && v.GetValueKind() == JsonValueKind.Number) stats[to] = (long)v.GetValue<double>();
    }
}
