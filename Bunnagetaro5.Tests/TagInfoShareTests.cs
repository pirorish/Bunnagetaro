using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>J215: 入っているモデルの一覧の問い合わせは、走っている間に重ねて聞いても1本で済ませる</summary>
public sealed class TagInfoShareTests : IDisposable
{
    private readonly HttpClient _client;
    private readonly SlowTags _handler = new();

    /// <summary>/api/tags に少し遅れて答える（何回聞かれたかを数える）</summary>
    private sealed class SlowTags : HttpMessageHandler
    {
        public int Calls;
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await Release.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"models\":[{\"name\":\"m1:latest\",\"size\":100},{\"name\":\"m2:latest\",\"size\":200}]}", Encoding.UTF8, "application/json"),
            };
        }
    }

    public TagInfoShareTests()
    {
        LocalEngine.Disable();   // Ollama で確かめる
        _client = new HttpClient(_handler);
        OllamaClient.SetHttp(_client);
    }

    public void Dispose()
    {
        OllamaClient.SetHttp(OllamaClient.DefaultHttp);
        _client.Dispose();
    }

    [Fact]
    public async Task J215_走っている間に重ねて聞くと1本で済み_答えはそれぞれ別の入れ物_終わった後はまた聞く()
    {
        const string url = "http://127.0.0.1:11434";
        var a = OllamaClient.GetTagInfoAsync(url);
        var b = OllamaClient.GetTagInfoAsync(url);
        var c = OllamaClient.GetTagInfoAsync(url);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _handler.Calls) >= 1, 5000));
        Assert.Equal(1, _handler.Calls);   // 3回聞いても、送ったのは1回
        _handler.Release.SetResult();
        var ra = await a; var rb = await b; var rc = await c;
        Assert.Equal(new[] { "m1:latest", "m2:latest" }, new SortedSet<string>(ra.Keys));
        Assert.Equal(ra, rb);
        Assert.NotSame(ra, rb);            // 片方を書き換えても、もう片方に響かない
        ra.Clear();
        Assert.Equal(2, rc.Count);
        // 終わった答えは取っておかない: 次に聞いた時はまた送る
        await OllamaClient.GetTagInfoAsync(url);
        Assert.Equal(2, _handler.Calls);
    }

    [Fact]
    public async Task J215_待つ側がやめても_ほかの待つ側は答えを受け取る()
    {
        const string url = "http://127.0.0.1:11435";
        using var cts = new CancellationTokenSource();
        var quitter = OllamaClient.GetTagInfoAsync(url, cts.Token);
        var waiter = OllamaClient.GetTagInfoAsync(url);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => quitter);
        _handler.Release.SetResult();
        Assert.Equal(2, (await waiter).Count);
        Assert.Equal(1, _handler.Calls);
    }
}
