using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Bunnagetaro5.Pages;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>
/// 持ち運び版のモデルを落とす・消す・プリセットを向ける（J193）。
/// Hugging Face には繋がず、作り物の HTTP（HttpMessageHandler）で確かめる。
/// </summary>
public class LocalCatalogTests : IDisposable
{
    private readonly string _temp;
    private readonly string _models;
    private readonly HttpClient _origHttp = OllamaClient.Client;

    public LocalCatalogTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_catalog_" + Guid.NewGuid().ToString("N"));
        _models = Path.Combine(_temp, "models");
        Directory.CreateDirectory(_models);
    }

    public void Dispose()
    {
        LocalEngine.Disable();
        LocalCatalog.UrlBase = "https://huggingface.co/";
        OllamaClient.SetHttp(_origHttp);
        try { Directory.Delete(_temp, true); } catch { }
    }

    /// <summary>Hugging Face の代わり。ファイル名ごとの中身を返し、HEAD・Range・止める合図に答える</summary>
    private sealed class FakeHf : HttpMessageHandler
    {
        public readonly Dictionary<string, byte[]> Files = new();
        public readonly List<(HttpMethod Method, string Url, string? Range)> Requests = new();
        public Func<string, bool>? FailPath;
        public Action<string, long>? OnBytes;   // GET の途中（ファイル名・送った量）

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string url = req.RequestUri!.ToString();
            string? range = req.Headers.Range?.ToString();
            lock (Requests) Requests.Add((req.Method, url, range));
            string file = Path.GetFileName(req.RequestUri.AbsolutePath);
            if (FailPath?.Invoke(file) == true || !Files.TryGetValue(file, out var data))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (req.Method == HttpMethod.Head)
            {
                var h = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
                h.Content.Headers.ContentLength = data.Length;
                return Task.FromResult(h);
            }
            long from = req.Headers.Range?.Ranges.First().From ?? 0;
            var body = new ThrottledStream(data, (int)from, n => OnBytes?.Invoke(file, n));
            var resp = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(body) };
            resp.Content.Headers.ContentLength = data.Length - from;
            return Task.FromResult(resp);
        }
    }

    /// <summary>少しずつ（64KB ずつ）読ませる偽のストリーム。ここで「やめる」を挟める</summary>
    private sealed class ThrottledStream : Stream
    {
        private readonly byte[] _d;
        private int _pos;
        private readonly Action<long> _on;
        public ThrottledStream(byte[] d, int pos, Action<long> on) { _d = d; _pos = pos; _on = on; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadCore(buffer.AsSpan(offset, count));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return new ValueTask<int>(ReadCore(buffer.Span));
        }
        private int ReadCore(Span<byte> dst)
        {
            int n = Math.Min(Math.Min(dst.Length, 65536), _d.Length - _pos);
            if (n <= 0) return 0;
            _d.AsSpan(_pos, n).CopyTo(dst);
            _pos += n;
            _on(_pos);
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static byte[] Bytes(int n, byte seed)
    {
        var b = new byte[n];
        for (int i = 0; i < n; i++) b[i] = (byte)(seed + i % 251);
        return b;
    }

    private static FakeHf FakeFor(LocalCatalogEntry e)
    {
        var f = new FakeHf();
        f.Files[e.Files[0]] = Bytes(300_000, 1);
        f.Files[e.Files[1]] = Bytes(150_000, 9);
        return f;
    }

    // ---- 一覧 ----

    [Fact]
    public void 内蔵エンジンの一覧は翻訳0_8B_2B_OCR数式_表の4つ_翻訳は絵の部品が無い()
    {
        Assert.Equal(new[] { "plamo-3-translate-0.8b", "plamo-3-translate-2b", "glm-ocr", "PaddleOCR-VL-1.8" }, LocalCatalog.All.Select(e => e.Name).ToArray());
        Assert.Equal("pfnet/plamo-3-translate-0.8b-GGUF", LocalCatalog.TranslateSmall.Repo);
        Assert.Equal(new[] { "plamo-3-translate-0.8b-Q4_K_M.gguf" }, LocalCatalog.TranslateSmall.Files);
        Assert.Equal("pfnet/plamo-3-translate-2b-GGUF", LocalCatalog.TranslateLarge.Repo);
        Assert.Equal(new[] { "plamo-3-translate-2b-Q4_K_M.gguf" }, LocalCatalog.TranslateLarge.Files);
        Assert.Equal("https://huggingface.co/pfnet/plamo-3-translate-0.8b-GGUF/resolve/main/plamo-3-translate-0.8b-Q4_K_M.gguf", LocalCatalog.UrlOf(LocalCatalog.TranslateSmall, "plamo-3-translate-0.8b-Q4_K_M.gguf"));
        Assert.Equal("ggml-org/GLM-OCR-GGUF", LocalCatalog.Ocr.Repo);
        Assert.Equal(new[] { "GLM-OCR-Q8_0.gguf", "mmproj-GLM-OCR-Q8_0.gguf" }, LocalCatalog.Ocr.Files);
        Assert.Equal("PaddlePaddle/PaddleOCR-VL-1.8-GGUF", LocalCatalog.Table.Repo);
        Assert.Equal(new[] { "PaddleOCR-VL-1.8-GGUF.gguf", "PaddleOCR-VL-1.8-GGUF-mmproj.gguf" }, LocalCatalog.Table.Files);
        Assert.Equal("https://huggingface.co/ggml-org/GLM-OCR-GGUF/resolve/main/GLM-OCR-Q8_0.gguf", LocalCatalog.UrlOf(LocalCatalog.Ocr, "GLM-OCR-Q8_0.gguf"));
    }

    [Fact]
    public void プリセットのモデル名は読み替えない_対の表で代わりの名前を言うだけ()
    {
        // 黙って読み替えない（Canonical は書き方をそろえるだけ）。代わりの名前は対の表（BuiltinNameFor）で、知らせの文にだけ使う（J201）
        Assert.Equal(ConfigStore.TablePresetModel, LocalCatalog.Canonical(ConfigStore.TablePresetModel));
        Assert.Null(LocalCatalog.Find(ConfigStore.TablePresetModel));
        Assert.Equal("PaddleOCR-VL-1.8", LocalCatalog.Canonical("paddleocr-vl-1.8"));
        Assert.Equal("glm-ocr", LocalCatalog.BuiltinNameFor(ConfigStore.OcrPresetModel));       // glm-ocr:latest（対の表）
        Assert.Equal("glm-ocr", LocalCatalog.BuiltinNameFor(ConfigStore.FormulaPresetModel));
        Assert.Equal("PaddleOCR-VL-1.8", LocalCatalog.BuiltinNameFor(ConfigStore.TablePresetModel));   // 1.6 ↔ 1.8（対の表）
        Assert.Equal(LocalCatalog.TranslateSmallName, LocalCatalog.BuiltinNameFor(ConfigStore.TranslatePresetModel));
        Assert.Null(LocalCatalog.Find(ConfigStore.TranslatePresetModel));
        // ふつうの版（Ollama）の既定は 1.6 のまま
        Assert.Equal("hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF", ConfigStore.TablePresetModel);
    }

    // ---- 落とす ----

    [Fact]
    public async Task 落とすと_4つのファイルがモデルのフォルダに揃い_partは残らず_進み具合は最後に100パーセント()
    {
        var hf = FakeFor(LocalCatalog.Ocr);
        var seen = new List<OllamaClient.PullProgress>();
        await LocalCatalog.DownloadAsync(new HttpClient(hf), _models, LocalCatalog.Ocr, new Prog(seen.Add), CancellationToken.None);
        string dir = Path.Combine(_models, "glm-ocr");
        Assert.Equal(hf.Files["GLM-OCR-Q8_0.gguf"], File.ReadAllBytes(Path.Combine(dir, "GLM-OCR-Q8_0.gguf")));
        Assert.Equal(hf.Files["mmproj-GLM-OCR-Q8_0.gguf"], File.ReadAllBytes(Path.Combine(dir, "mmproj-GLM-OCR-Q8_0.gguf")));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.True(LocalCatalog.IsInstalled(_models, LocalCatalog.Ocr));
        Assert.True(LocalModels.Resolve(_models, "glm-ocr")!.Mmproj is not null);
        Assert.Equal("success", seen[^1].Status);
        Assert.Equal(1.0, seen[^1].Fraction);
        Assert.Contains(seen, p => p.Status.StartsWith("pulling ") && p.Fraction is > 0 and < 1);
        Assert.Contains("https://huggingface.co/ggml-org/GLM-OCR-GGUF/resolve/main/mmproj-GLM-OCR-Q8_0.gguf", hf.Requests.Select(r => r.Url));
        // 進み具合は後戻りしない
        var fr = seen.Where(p => p.Fraction.HasValue).Select(p => p.Fraction!.Value).ToList();
        for (int i = 1; i < fr.Count; i++) Assert.True(fr[i] >= fr[i - 1] - 1e-9);
    }

    private sealed class Prog : IProgress<OllamaClient.PullProgress>
    {
        private readonly Action<OllamaClient.PullProgress> _a;
        public Prog(Action<OllamaClient.PullProgress> a) => _a = a;
        public void Report(OllamaClient.PullProgress v) => _a(v);
    }

    [Fact]
    public async Task やめると_やめた例外で_途中の分は_partに残り_次は続きから落とす()
    {
        var hf = FakeFor(LocalCatalog.Table);
        using var cts = new CancellationTokenSource();
        hf.OnBytes = (file, n) => { if (file == LocalCatalog.Table.Files[0] && n >= 131072) cts.Cancel(); };
        await Assert.ThrowsAsync<OllamaCancelledException>(() =>
            LocalCatalog.DownloadAsync(new HttpClient(hf), _models, LocalCatalog.Table, null, cts.Token));
        string dir = Path.Combine(_models, "PaddleOCR-VL-1.8");
        string part = Path.Combine(dir, LocalCatalog.Table.Files[0] + ".part");
        Assert.True(File.Exists(part));
        Assert.False(File.Exists(Path.Combine(dir, LocalCatalog.Table.Files[0])));
        long had = new FileInfo(part).Length;
        Assert.True(had > 0 && had < 300_000);
        Assert.False(LocalCatalog.IsInstalled(_models, LocalCatalog.Table));   // 途中の物は入っている扱いにしない

        hf.OnBytes = null;
        hf.Requests.Clear();
        await LocalCatalog.DownloadAsync(new HttpClient(hf), _models, LocalCatalog.Table, null, CancellationToken.None);
        Assert.Equal(hf.Files[LocalCatalog.Table.Files[0]], File.ReadAllBytes(Path.Combine(dir, LocalCatalog.Table.Files[0])));
        Assert.Contains(hf.Requests, r => r.Method == HttpMethod.Get && r.Range == "bytes=" + had + "-");
        Assert.True(LocalCatalog.IsInstalled(_models, LocalCatalog.Table));
    }

    [Fact]
    public async Task 相手が無いと言う_404_と_ファイルは入っていないまま()
    {
        var hf = FakeFor(LocalCatalog.Ocr);
        hf.FailPath = f => f.StartsWith("mmproj");
        var ex = await Assert.ThrowsAsync<OllamaException>(() =>
            LocalCatalog.DownloadAsync(new HttpClient(hf), _models, LocalCatalog.Ocr, null, CancellationToken.None));
        Assert.Contains("404", ex.Message);
        Assert.Contains("mmproj-GLM-OCR-Q8_0.gguf", ex.Message);
    }

    [Fact]
    public async Task 入っているファイルは落とし直さない()
    {
        var hf = FakeFor(LocalCatalog.Ocr);
        await LocalCatalog.DownloadAsync(new HttpClient(hf), _models, LocalCatalog.Ocr, null, CancellationToken.None);
        hf.Requests.Clear();
        await LocalCatalog.DownloadAsync(new HttpClient(hf), _models, LocalCatalog.Ocr, null, CancellationToken.None);
        Assert.DoesNotContain(hf.Requests, r => r.Method == HttpMethod.Get);
    }

    // ---- 消す・OllamaClient の入口 ----

    [Fact]
    public async Task OllamaClientの入れる_消すは_内蔵エンジンの時は_落とす_消すへ向く()
    {
        var hf = FakeFor(LocalCatalog.Table);
        OllamaClient.SetHttp(new HttpClient(hf));
        var engine = new LocalEngine(Path.Combine(_temp, "none.exe"), _models);
        LocalEngine.Enable(engine);
        var seen = new List<OllamaClient.PullProgress>();
        await OllamaClient.PullModelAsync("http://127.0.0.1:1", "PaddleOCR-VL-1.8", new Prog(seen.Add), CancellationToken.None);
        Assert.Equal("success", seen[^1].Status);
        Assert.Contains("PaddleOCR-VL-1.8", (await OllamaClient.GetTagInfoAsync("x")).Keys);
        Assert.Equal("ダウンロード中", OllamaClient.FormatPull(seen.First(p => p.Status.StartsWith("pulling ") && p.Status != "pulling manifest" && p.Total > 0)).Substring(0, 7));

        // 内蔵エンジンの一覧に無い名前（Ollama の名前など）ははっきり断り、代わりの名前を言う
        var ex = await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.PullModelAsync("x", ConfigStore.TranslatePresetModel, null, CancellationToken.None));
        Assert.Contains("内蔵エンジンでは", ex.Message);
        Assert.Contains("プリセットのモデル欄を直してください", ex.Message);

        // J197: 黙って読み替えないので、消すのも一覧の名前で（1.6 の名前で 1.8 を消したりしない）
        await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.DeleteModelAsync("x", ConfigStore.TablePresetModel));
        Assert.True(Directory.Exists(Path.Combine(_models, "PaddleOCR-VL-1.8")));
        await OllamaClient.DeleteModelAsync("x", "PaddleOCR-VL-1.8");
        Assert.False(Directory.Exists(Path.Combine(_models, "PaddleOCR-VL-1.8")));
        var ex2 = await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.DeleteModelAsync("x", "PaddleOCR-VL-1.8"));
        Assert.Contains("そのモデルはありません", ex2.Message);
    }

    [Fact]
    public async Task Ollamaの名前のプリセットで内蔵エンジンを立ち上げようとすると_使えないと代わりの名前を知らせる()
    {
        var engine = new LocalEngine(Path.Combine(_temp, "none.exe"), _models);
        var ex = await Assert.ThrowsAsync<OllamaException>(() => engine.EnsureAsync(ConfigStore.TranslatePresetModel, 4096));
        Assert.Contains("内蔵エンジンでは", ex.Message);
        Assert.Contains("プリセットのモデル欄を直してください", ex.Message);
        var ex2 = await Assert.ThrowsAsync<OllamaException>(() => engine.EnsureAsync("PaddleOCR-VL-1.8", 4096));
        Assert.Contains("設定の「モデル」", ex2.Message);   // 落とせるモデルなので「入れてください」
        // J197: ふつうの版の 1.6 の名前は黙って 1.8 へ替えず、代わりの名前を言って断る
        var ex3 = await Assert.ThrowsAsync<OllamaException>(() => engine.EnsureAsync(ConfigStore.TablePresetModel, 4096));
        Assert.Contains("PaddleOCR-VL-1.8", ex3.Message);
    }

    // ---- J194: 落とし専用の接続 ----

    [Fact]
    public void 落としの接続はOllama用の5秒とは別で_全体の時間切れは無い()
    {
        Assert.NotSame(OllamaClient.DefaultHttp, OllamaClient.DefaultDownloadHttp);   // 本番の落としは Ollama 用の5秒の client とは別
        Assert.Equal(Timeout.InfiniteTimeSpan, OllamaClient.DefaultDownloadHttp.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(30), OllamaClient.DownloadConnectTimeout);
        // SetHttp で差し替えると、落としもそれを使う（偽の HTTP のテストが効く）
        var fake = new HttpClient(new FakeHf());
        OllamaClient.SetHttp(fake);
        Assert.Same(fake, OllamaClient.DownloadClient);
    }

    [Fact]
    public async Task 最初の応答が5秒より遅くても_落としは成功する()
    {
        var entry = LocalCatalog.Table;
        var l = new HttpListener();
        var t = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        t.Start(); int port = ((IPEndPoint)t.LocalEndpoint).Port; t.Stop();
        l.Prefixes.Add("http://127.0.0.1:" + port + "/");
        l.Start();
        var data = new Dictionary<string, byte[]> { [entry.Files[0]] = Bytes(70_000, 3), [entry.Files[1]] = Bytes(30_000, 5) };
        var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext c;
                try { c = await l.GetContextAsync(); } catch { return; }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string file = Path.GetFileName(c.Request.Url!.AbsolutePath);
                        if (c.Request.HttpMethod == "HEAD" && file == entry.Files[0]) await Task.Delay(6000);   // 旧い5秒を超える
                        var d = data[file];
                        c.Response.ContentLength64 = d.Length;
                        if (c.Request.HttpMethod != "HEAD") await c.Response.OutputStream.WriteAsync(d);
                        c.Response.Close();
                    }
                    catch { try { c.Response.Abort(); } catch { } }
                });
            }
        });
        try
        {
            LocalCatalog.UrlBase = "http://127.0.0.1:" + port + "/";
            await LocalCatalog.DownloadAsync(OllamaClient.MakeDownloadHttp(OllamaClient.DownloadConnectTimeout), _models, entry, null, CancellationToken.None);   // 本番の落としと同じ作りの client
            Assert.True(LocalCatalog.IsInstalled(_models, entry));
        }
        finally { cts.Cancel(); l.Close(); }
    }

    private sealed class ThrowHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            => throw new TaskCanceledException("connect", new TimeoutException());
    }

    [Fact]
    public async Task つなぐ時間切れは_わかりやすい文で失敗し_やめるとは別()
    {
        var ex = await Assert.ThrowsAsync<OllamaException>(() =>
            LocalCatalog.DownloadAsync(new HttpClient(new ThrowHandler()), _models, LocalCatalog.Ocr, null, CancellationToken.None));
        Assert.Contains("Hugging Face につながるまでに時間切れになりました（30秒）", ex.Message);
        Assert.Contains("もう一度「入れる」", ex.Message);
        Assert.DoesNotContain("canceled", ex.Message);
        // 本当に「やめる」を押した時は、これまで通りやめた例外
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OllamaCancelledException>(() =>
            LocalCatalog.DownloadAsync(new HttpClient(new ThrowHandler()), _models, LocalCatalog.Ocr, null, cts.Token));
    }

    // ---- 設定の画面 ----

    private static bool InTree(DependencyObject? d, DependencyObject root)
    {
        for (; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, root)) return true;
        return false;
    }

    private (string[] Models, bool OtherModelsShown) RecRowsOf(Paths paths, string engine = "")
    {
        string[] models = Array.Empty<string>();
        bool other = false;
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(paths);
            cfg.Load();
            if (engine.Length > 0) cfg.SetStr("engine", engine);
            var page = new SettingsPage(cfg, () => { }, _ => { });
            var win = new Window { Content = page, Width = 760, Height = 820, ShowActivated = false };
            win.Show();
            TestUtil.Pump(200);
            try
            {
                var rows = (IList)TestUtil.Get<object>(page, "_recRows");
                models = rows.Cast<object>().Select(r =>
                {
                    object rec = r.GetType().GetField("Rec")!.GetValue(r)!;
                    return (string)rec.GetType().GetProperty("Model")!.GetValue(rec)!;
                }).ToArray();
                other = InTree((DependencyObject)TestUtil.Get<object>(page, "_pullNameBox"), page);
            }
            finally { win.Close(); TestUtil.Pump(100); }
        });
        return (models, other);
    }

    [Fact]
    public void 内蔵エンジンの既定モデルは翻訳を含む4つで_ほかのモデルは出ない_Ollamaなら4つと_ほかのモデル()
    {
        string exeN = Path.Combine(_temp, "n"); Directory.CreateDirectory(exeN);
        string exeP = Path.Combine(_temp, "p"); Directory.CreateDirectory(exeP);
        File.WriteAllText(Path.Combine(exeP, Paths.PortableMarker), "p");

        var normal = RecRowsOf(new Paths(Path.Combine(_temp, "dn"), exeN), "ollama");   // 前の版から上げた人（J199）
        Assert.Equal(new[]
        {
            "hf.co/pfnet/plamo-3-translate-0.8b-GGUF:Q4_K_M", "hf.co/pfnet/plamo-3-translate-2b-GGUF:Q4_K_M",
            "glm-ocr", "hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF",
        }, normal.Models);
        Assert.True(normal.OtherModelsShown);

        var portable = RecRowsOf(new Paths(Path.Combine(_temp, "dp"), exeP));
        Assert.Equal(new[] { "plamo-3-translate-0.8b", "plamo-3-translate-2b", "glm-ocr", "PaddleOCR-VL-1.8" }, portable.Models);
        Assert.False(portable.OtherModelsShown);

        // ふつうの版でも、新しく入れた人（engine=local）は内蔵エンジンの2つ（J200）
        var fresh = RecRowsOf(new Paths(Path.Combine(_temp, "dfresh"), exeN));
        Assert.Equal(new[] { "plamo-3-translate-0.8b", "plamo-3-translate-2b", "glm-ocr", "PaddleOCR-VL-1.8" }, fresh.Models);
        Assert.False(fresh.OtherModelsShown);
    }

    // ---- J207: 全部のファイルがそろってから「入った」にする ----

    [Fact]
    public async Task J207_絵の部品を落とす途中で失敗すると入っていないままで_もう一度で続きからそろう()
    {
        var hf = FakeFor(LocalCatalog.Ocr);
        hf.FailPath = f => f.StartsWith("mmproj");
        await Assert.ThrowsAsync<OllamaException>(() =>
            LocalCatalog.DownloadAsync(new HttpClient(hf), _models, LocalCatalog.Ocr, null, CancellationToken.None));
        string dir = Path.Combine(_models, "glm-ocr");
        // 本体は落とし終えているが、まだ本名にしない（部品が無いので「入っていない」）
        Assert.False(File.Exists(Path.Combine(dir, LocalCatalog.Ocr.Files[0])));
        Assert.True(File.Exists(Path.Combine(dir, LocalCatalog.Ocr.Files[0] + ".part")));
        Assert.False(LocalCatalog.IsInstalled(_models, LocalCatalog.Ocr));
        Assert.Null(LocalModels.Resolve(_models, "glm-ocr"));
        Assert.DoesNotContain("glm-ocr", LocalModels.Installed(_models).Keys);

        // もう一度: 本体は落とし直さず（.part が最後まである）、部品だけ落として、まとめて本名にする
        hf.FailPath = null;
        hf.Requests.Clear();
        await LocalCatalog.DownloadAsync(new HttpClient(hf), _models, LocalCatalog.Ocr, null, CancellationToken.None);
        Assert.DoesNotContain(hf.Requests, r => r.Method == HttpMethod.Get && Path.GetFileName(new Uri(r.Url).AbsolutePath) == LocalCatalog.Ocr.Files[0]);
        Assert.True(LocalCatalog.IsInstalled(_models, LocalCatalog.Ocr));
        var f = LocalModels.Resolve(_models, "glm-ocr")!;
        Assert.NotNull(f.Mmproj);
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
    }

    [Fact]
    public void J207_一覧のモデルは本体だけでは入っていない_一覧に無いモデルは本体だけで使える()
    {
        string dir = Path.Combine(_models, "glm-ocr");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, LocalCatalog.Ocr.Files[0]), "x");   // 本体だけ（前の版で途中まで入った物）
        Assert.Null(LocalModels.Resolve(_models, "glm-ocr"));
        File.WriteAllText(Path.Combine(dir, LocalCatalog.Ocr.Files[1]), "x");
        Assert.NotNull(LocalModels.Resolve(_models, "glm-ocr"));
        // 一覧に無い（自分で置いた）モデルは今まで通り本体だけで使える
        string own = Path.Combine(_models, "my-model");
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, "my-model.gguf"), "x");
        Assert.NotNull(LocalModels.Resolve(_models, "my-model"));
    }
}
