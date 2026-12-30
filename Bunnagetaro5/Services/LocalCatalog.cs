using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace Bunnagetaro5.Services;

/// <summary>内蔵エンジンで落とせるモデルの1件。Files は Hugging Face の Repo にあるファイル名（本体・絵の部品）。</summary>
public sealed record LocalCatalogEntry(string Name, string TitleJa, string TitleEn, string Repo, string[] Files, long ApproxBytes, string SizeJa, string SizeEn);

/// <summary>
/// 内蔵エンジンで落とせるモデルの一覧（翻訳 0.8B・2B、OCR・数式、表）と、落とす・消す。落とし先は models\&lt;名前&gt;\（持ち運び版は Data の中）。
/// 大きさは 2026-12-06〜07 に Hugging Face で確かめた値。
/// </summary>
public static class LocalCatalog
{
    /// <summary>OCR・数式のモデル（GLM-OCR）</summary>
    public static readonly LocalCatalogEntry Ocr = new("glm-ocr", "OCR・数式", "OCR / Formula", "ggml-org/GLM-OCR-GGUF",
        new[] { "GLM-OCR-Q8_0.gguf", "mmproj-GLM-OCR-Q8_0.gguf" }, 1_430_000_000L, "約 1.4 GB", "~1.4 GB");

    /// <summary>表のモデル（PaddleOCR-VL-1.8。ふつうの版の 1.6 とは別。持ち運び版だけ）</summary>
    public static readonly LocalCatalogEntry Table = new("PaddleOCR-VL-1.8", "表", "Table", "PaddlePaddle/PaddleOCR-VL-1.8-GGUF",
        new[] { "PaddleOCR-VL-1.8-GGUF.gguf", "PaddleOCR-VL-1.8-GGUF-mmproj.gguf" }, 1_820_000_000L, "約 1.8 GB", "~1.8 GB");

    /// <summary>翻訳のモデル（PLaMo 3 Translate 0.8B。既定。文字だけを渡すので絵の部品は無い。J202）</summary>
    public static readonly LocalCatalogEntry TranslateSmall = new(TranslateSmallName, "翻訳（0.8B）", "Translate (0.8B)", "pfnet/plamo-3-translate-0.8b-GGUF",
        new[] { "plamo-3-translate-0.8b-Q4_K_M.gguf" }, 570_000_000L, "約 0.6 GB", "~0.6 GB");

    /// <summary>翻訳のモデル（PLaMo 3 Translate 2B・精度重視。絵の部品は無い。J202）</summary>
    public static readonly LocalCatalogEntry TranslateLarge = new(TranslateLargeName, "翻訳（2B・精度重視）", "Translate (2B, high accuracy)", "pfnet/plamo-3-translate-2b-GGUF",
        new[] { "plamo-3-translate-2b-Q4_K_M.gguf" }, 1_800_000_000L, "約 1.8 GB", "~1.8 GB");

    public static readonly LocalCatalogEntry[] All = { TranslateSmall, TranslateLarge, Ocr, Table };

    /// <summary>モデル名を一覧の名前の書き方にそろえる（前後の空白と大文字小文字の違いだけ）。
    /// 別のモデルへ読み替えはしない（画面の名前と動くモデルを同じにする。読み替えはプリセットを書き換えて見えるようにする）</summary>
    public static string Canonical(string model)
    {
        string m = (model ?? "").Trim();
        return All.FirstOrDefault(e => string.Equals(e.Name, m, StringComparison.OrdinalIgnoreCase))?.Name ?? m;
    }

    /// <summary>内蔵エンジンの翻訳モデルの名前（Hugging Face の名前に合わせた小文字）</summary>
    public const string TranslateSmallName = "plamo-3-translate-0.8b";
    public const string TranslateLargeName = "plamo-3-translate-2b";

    /// <summary>内蔵エンジンのモデルの名前と、対になる Ollama の名前（J201）。
    /// 知らせの文（「代わりは…です」）と、新しく入れた人の既定のプリセットを作る時だけに使う。
    /// 切り替えやプリセットの書き換えには使わない（人が見る設定の欄を、アプリが勝手に書き換えない）</summary>
    public static readonly (string Builtin, string Ollama)[] Pairs =
    {
        (Ocr.Name, "glm-ocr:latest"),
        (Table.Name, "hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF"),   // Ollama では 1.8 が動かないため 1.6
        (TranslateSmallName, "hf.co/pfnet/plamo-3-translate-0.8b-GGUF:Q4_K_M"),
        (TranslateLargeName, "hf.co/pfnet/plamo-3-translate-2b-GGUF:Q4_K_M"),
    };

    /// <summary>名前の比べ方: 前後の空白・大文字小文字・Ollama の ":latest" の違いだけ無視する</summary>
    private static string Norm(string name)
    {
        string s = (name ?? "").Trim().ToLowerInvariant();
        return s.EndsWith(":latest", StringComparison.Ordinal) ? s[..^7] : s;
    }

    /// <summary>Ollama の名前に対になる内蔵エンジンの名前（無ければ null）。対の表にそのまま当たる物だけ</summary>
    public static string? BuiltinNameFor(string ollamaName)
    {
        string n = Norm(ollamaName);
        foreach (var (b, o) in Pairs) if (Norm(o) == n) return b;
        return null;
    }

    /// <summary>内蔵エンジンの名前に対になる Ollama の名前（無ければ null）。対の表にそのまま当たる物だけ</summary>
    public static string? OllamaNameFor(string builtinName)
    {
        string n = Norm(builtinName);
        foreach (var (b, o) in Pairs) if (Norm(b) == n) return o;
        return null;
    }

    /// <summary>
    /// エンジンと名前が合わない時の知らせ。合う（または対が無い）なら null。
    /// 内蔵エンジンで Ollama の名前（1.6 など）、Ollama で内蔵の名前（1.8 など）を使おうとした時に、代わりの名前を言う。
    /// 設定の欄は書き換えない（人が直す）
    /// </summary>
    public static string? MismatchHint(string model, bool builtinEngine)
    {
        string m = (model ?? "").Trim();
        if (m.Length == 0) return null;
        if (builtinEngine)
        {
            if (Find(m) is not null) return null;
            if (BuiltinNameFor(m) is not { } alt || Norm(alt) == Norm(m)) return null;
            return Lang.T($"内蔵エンジンでは「{m}」は使えません。代わりは「{alt}」です（プリセットのモデル欄を直してください）",
                          $"The built-in engine cannot use \"{m}\". Use \"{alt}\" instead (fix the model field of the preset)");
        }
        if (OllamaNameFor(m) is not { } alt2 || Norm(alt2) == Norm(m)) return null;
        // 内蔵の名前そのもので書かれている時だけ（Ollama の名前が対の表にも当たる時は知らせない）
        if (BuiltinNameFor(m) is not null) return null;
        return Lang.T($"Ollama では「{m}」は使えません。代わりは「{alt2}」です（プリセットのモデル欄を直してください）",
                      $"Ollama cannot use \"{m}\". Use \"{alt2}\" instead (fix the model field of the preset)");
    }

    /// <summary>新しく入れた人（設定ファイルが無かった）が内蔵エンジンで始める時、既定のプリセット（作ったばかりで、まだ保存前）の
    /// モデル名（"model"・"ocr_vlm_model"）を、最初から内蔵エンジンの名前で作る。ログに出す。何か所かを返す。
    /// すでにある人のプリセットは決して触らない（呼ぶ側が新規の時だけ呼ぶ）</summary>
    public static int ApplyBuiltinNamesToFreshPresets(JsonNode? prompts)
    {
        int n = 0;
        void Walk(JsonObject o, string preset)
        {
            foreach (var key in o.Select(kv => kv.Key).ToList())
            {
                if (o[key] is JsonObject child) { Walk(child, preset); continue; }
                if (key is not ("model" or "ocr_vlm_model")) continue;
                string cur = ConfigStore.NodeToStr(o[key]).Trim();
                if (BuiltinNameFor(cur) is not { } to || string.Equals(cur, to, StringComparison.Ordinal)) continue;
                o[key] = to;
                n++;
                AppLog.Info(Lang.T($"新しく入れたので、既定のプリセット「{preset}」の {key} は内蔵エンジンの名前「{to}」で作りました（Ollama の名前は「{cur}」）",
                                   $"New install: the default preset \"{preset}\" was created with the built-in engine's name \"{to}\" for {key} (the Ollama name is \"{cur}\")"));
            }
        }
        if (prompts is JsonArray arr)
            foreach (var node in arr)
                if (node is JsonObject p) Walk(p, ConfigStore.NodeToStr(p["name"]));
        return n;
    }

    public static LocalCatalogEntry? Find(string model)
    {
        string c = Canonical(model);
        return All.FirstOrDefault(e => string.Equals(e.Name, c, StringComparison.Ordinal));
    }

    /// <summary>落とすファイルの URL（Hugging Face から直接）</summary>
    /// <summary>落とし先の大元（テストが手元の偽物へ向ける）</summary>
    internal static string UrlBase { get; set; } = "https://huggingface.co/";

    public static string UrlOf(LocalCatalogEntry e, string file) => UrlBase + e.Repo + "/resolve/main/" + file;

    /// <summary>入っているか（本体の .gguf がある）</summary>
    public static bool IsInstalled(string modelsDir, LocalCatalogEntry e) => LocalModels.Resolve(modelsDir, e.Name) is not null;

    /// <summary>
    /// モデルを落とす。ファイルごとに .part へ書き、終わったら名前を替える（途中で切れた物を使わない。
    /// .part が残っていれば続きから）。進み具合は全ファイルを足した割合。やめる（ct）は OllamaCancelledException（.part は残す）。
    /// </summary>
    public static async Task DownloadAsync(HttpClient http, string modelsDir, LocalCatalogEntry e,
        IProgress<OllamaClient.PullProgress>? progress, CancellationToken ct)
    {
        string dir = Path.Combine(modelsDir, LocalModels.DirNameOf(e.Name));
        try
        {
            Directory.CreateDirectory(dir);
            // 先に大きさを集める（全体の割合を出すため。取れなければ 0）
            var sizes = new long[e.Files.Length];
            for (int i = 0; i < e.Files.Length; i++) sizes[i] = await HeadSizeAsync(http, UrlOf(e, e.Files[i]), ct);
            long total = sizes.Sum();
            bool known = sizes.All(s => s > 0);
            long doneBefore = 0;
            progress?.Report(new OllamaClient.PullProgress("pulling manifest", 0, known ? total : 0, known ? 0.0 : null));
            // 全部のファイルを .part で落とし終えてから、まとめて本名にする（J207）。1つずつ本名にすると、
            // 本体だけ本名になった所で切れた時に「入っている」と見えて、絵の部品が無いまま使われていた
            for (int i = 0; i < e.Files.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                string final = Path.Combine(dir, e.Files[i]);
                string part = final + ".part";
                if (File.Exists(final) && (sizes[i] <= 0 || new FileInfo(final).Length == sizes[i]))
                {
                    doneBefore += new FileInfo(final).Length;
                    continue;
                }
                long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (sizes[i] > 0 && have == sizes[i])
                {
                    // このファイルは前に落とし終えている（まとめて本名にする前に切れた）
                    doneBefore += have;
                    Report(progress, e.Files[i], doneBefore, total, known);
                    continue;
                }
                using var req = new HttpRequestMessage(HttpMethod.Get, UrlOf(e, e.Files[i]));
                if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have > 0)
                {
                    // 続きを頼んだら「もう無い」＝ .part は最後まである
                }
                else
                {
                    if (!resp.IsSuccessStatusCode)
                        throw new OllamaException($"HTTP {(int)resp.StatusCode}: {e.Files[i]}");
                    bool append = resp.StatusCode == HttpStatusCode.PartialContent && have > 0;
                    if (!append) have = 0;   // 続きを受けつけない相手なら最初から
                    await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                    await using (var dst = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16, true))
                    {
                        var buf = new byte[1 << 16];
                        long done = have;
                        long lastReport = 0;
                        int n;
                        while ((n = await src.ReadAsync(buf, ct)) > 0)
                        {
                            await dst.WriteAsync(buf.AsMemory(0, n), ct);
                            done += n;
                            if (done - lastReport >= (1 << 20) || done == sizes[i])
                            {
                                lastReport = done;
                                Report(progress, e.Files[i], doneBefore + done, total, known);
                            }
                        }
                    }
                }
                doneBefore += new FileInfo(part).Length;
                Report(progress, e.Files[i], doneBefore, total, known);
            }
            // 全部そろった: まとめて本名にする（本体を最後にする。途中で切れても、本体が無ければ「入っていない」のまま）
            foreach (int i in Enumerable.Range(0, e.Files.Length).OrderBy(i => i == 0 ? 1 : 0))
            {
                string final = Path.Combine(dir, e.Files[i]);
                string part = final + ".part";
                if (File.Exists(part)) File.Move(part, final, true);
            }
            progress?.Report(new OllamaClient.PullProgress("success", doneBefore, known ? total : doneBefore, 1.0));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OllamaCancelledException(); }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is OperationCanceledException || ex is TimeoutException))
        {
            // 「やめる」ではないのに切れた＝つなぐまでの時間切れ
            int sec = (int)OllamaClient.DownloadConnectTimeout.TotalSeconds;
            throw new OllamaException(Lang.T($"Hugging Face につながるまでに時間切れになりました（{sec}秒）。回線を確認して、もう一度「入れる」を押してください",
                $"Timed out connecting to Hugging Face ({sec} s). Check your connection and press \"Install\" again"));
        }
        catch (IOException ex) when (ct.IsCancellationRequested) { _ = ex; throw new OllamaCancelledException(); }
        catch (HttpRequestException ex)
        {
            throw new OllamaException(Lang.T("ダウンロードできません（接続を確認してください）: ", "Cannot download (check the connection): ") + ex.Message);
        }
        catch (IOException ex)
        {
            throw new OllamaException(Lang.T("ファイルに書けません: ", "Cannot write the file: ") + ex.Message);
        }
    }

    private static void Report(IProgress<OllamaClient.PullProgress>? progress, string file, long done, long total, bool known)
    {
        double? f = known && total > 0 ? Math.Min(1.0, (double)done / total) : null;
        progress?.Report(new OllamaClient.PullProgress("pulling " + file, done, known ? total : 0, f));
    }

    private static async Task<long> HeadSizeAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            return resp.IsSuccessStatusCode ? resp.Content.Headers.ContentLength ?? 0 : 0;
        }
        catch (HttpRequestException) { return 0; }
    }

    /// <summary>モデルを消す（フォルダごと）。載せているエンジンは先に止める。無ければ「そのモデルはありません」</summary>
    public static void Delete(string modelsDir, string model, LocalEngine? running = null)
    {
        string name = LocalModels.DirNameOf(Canonical(model));
        string dir = Path.Combine(modelsDir, name);
        if (name.Length == 0 || !Directory.Exists(dir))
            throw new OllamaException(Lang.T("そのモデルはありません: ", "No such model: ") + model);
        running?.StopIfModel(name);   // 消すエンジン自身が渡す（J213）
        try { Directory.Delete(dir, true); }
        catch (Exception ex) { throw new OllamaException(Lang.T("消せませんでした: ", "Could not delete: ") + ex.Message); }
    }
}
