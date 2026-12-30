using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Bunnagetaro5.Services;

/// <summary>
/// AI を動かすエンジンの共通の窓口（J213）。Ollama（<see cref="OllamaEngine"/>）と内蔵エンジン（llama.cpp。<see cref="LocalEngine"/>）を並べる。
/// どちらを使うかは <see cref="LlmEngines.Current"/> の1か所で決める（設定 engine。切り替えは設定の「Ollama を使う」）。
/// 呼ぶ側は <see cref="OllamaClient"/> の今までの入口を使う（中で Current へ回す）
/// </summary>
public interface ILlmEngine
{
    /// <summary>内蔵エンジンか（知らせの文の出し分けに使う）</summary>
    bool IsBuiltin { get; }

    /// <summary>この PC の中で動くか（よその PC の AI へ勝手に何GBも積まないための門番に使う）</summary>
    bool OnThisPc(JsonObject cfg);

    /// <summary>入っているモデル（名前→大きさ bytes）</summary>
    Task<Dictionary<string, long>> InstalledAsync(string baseUrl, CancellationToken ct);

    /// <summary>モデルを入れる（名前は空でない・やめていないのを呼ぶ側で確かめてある）</summary>
    Task PullAsync(string baseUrl, string name, IProgress<OllamaClient.PullProgress>? progress, CancellationToken ct);

    /// <summary>モデルを消す（名前は空でないのを呼ぶ側で確かめてある）</summary>
    Task DeleteAsync(string baseUrl, string name, CancellationToken ct);

    /// <summary>絵を読めるか。確かめられなければ null</summary>
    Task<bool?> HasVisionAsync(JsonObject cfg, string model, CancellationToken ct);

    /// <summary>そのモデルを降ろす（載せていなければ何もしない。名前は空でない）</summary>
    Task UnloadAsync(JsonObject cfg, string model, CancellationToken ct);

    /// <summary>そのモデルを載せておく（ぶん投げる時と同じ載せ方で）</summary>
    Task LoadAsync(JsonObject cfg, string model, CancellationToken ct);

    /// <summary>答えを流して受け取る。返り値は本文（思考は混ぜない）。やめると OllamaCancelledException</summary>
    Task<string> StreamChatAsync(ChatRequest req, CancellationToken ct);

    /// <summary>入っている一覧と比べる時の名前（内蔵エンジンは一覧の書き方にそろえる。別のモデルへは読み替えない）</summary>
    string InstalledNameOf(string model);
}

/// <summary>ぶん投げ1回の中身（設定・送る物・受け取り口・記録）。payload は Ollama の /api/chat の形で作ってある</summary>
public sealed record ChatRequest(
    JsonObject Cfg, JsonArray Messages, JsonObject Payload,
    Action<string>? OnDelta, Action<string>? OnThinking,
    int? NumPredict, double DeltaMinIntervalSec,
    Dictionary<string, object?> Stats, List<Dictionary<string, object?>>? StatsSink);

/// <summary>いま使うエンジンを決める1か所</summary>
public static class LlmEngines
{
    /// <summary>内蔵エンジンが有効ならそれ、無ければ Ollama</summary>
    public static ILlmEngine Current => (ILlmEngine?)LocalEngine.Active ?? OllamaEngine.Instance;
}

/// <summary>Ollama（別に動かしている Ollama へ HTTP でつなぐ）。中身は OllamaClient の Ollama 用の所</summary>
public sealed class OllamaEngine : ILlmEngine
{
    public static readonly OllamaEngine Instance = new();
    private OllamaEngine() { }

    public bool IsBuiltin => false;

    public bool OnThisPc(JsonObject cfg)
    {
        var host = ConfigStore.SafeHost(OllamaClient.BaseOf(cfg));
        return host is "localhost" or "127.0.0.1" or "::1" or "[::1]";
    }

    public Task<Dictionary<string, long>> InstalledAsync(string baseUrl, CancellationToken ct) => OllamaClient.OllamaTagInfoAsync(baseUrl, ct);
    public Task PullAsync(string baseUrl, string name, IProgress<OllamaClient.PullProgress>? progress, CancellationToken ct) => OllamaClient.OllamaPullAsync(baseUrl, name, progress, ct);
    public Task DeleteAsync(string baseUrl, string name, CancellationToken ct) => OllamaClient.OllamaDeleteAsync(baseUrl, name, ct);
    public Task<bool?> HasVisionAsync(JsonObject cfg, string model, CancellationToken ct) => OllamaClient.OllamaHasVisionAsync(cfg, model, ct);
    public Task UnloadAsync(JsonObject cfg, string model, CancellationToken ct) => OllamaClient.OllamaUnloadAsync(cfg, model, ct);
    public Task LoadAsync(JsonObject cfg, string model, CancellationToken ct) => OllamaClient.OllamaLoadAsync(cfg, model, ct);
    public Task<string> StreamChatAsync(ChatRequest req, CancellationToken ct) => OllamaClient.OllamaStreamAsync(req, ct);
    public string InstalledNameOf(string model) => model;
}
