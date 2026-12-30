using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>J196: 持ち運び版のモデルを落とす時のつなぎ方。IPv4 の宛先を先に、1つずつ短い待ちで試す
/// （IPv6 が届かない PC で、.NET の既定の順〔IPv6 から〕では30秒を使い切っていた）</summary>
public class DownloadConnectTests
{
    [Fact]
    public void J196_IPv4だけで待っている相手にも_localhostの名前ですぐつながる()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);   // IPv4 だけ
        l.Start();
        try
        {
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            var sw = Stopwatch.StartNew();
            using var s = OllamaClient.ConnectIpv4FirstAsync("localhost", port, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            Assert.True(s.CanWrite);
            Assert.True(sw.ElapsedMilliseconds < 3000, sw.ElapsedMilliseconds + "ms");
        }
        finally { l.Stop(); }
    }

    [Fact]
    public void J196_どこにもつながらなければ_つながりませんでしたの例外()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();   // 閉じた口
        var ex = Assert.ThrowsAny<Exception>(() =>
            OllamaClient.ConnectIpv4FirstAsync("127.0.0.1", port, CancellationToken.None).AsTask().GetAwaiter().GetResult());
        Assert.IsType<System.Net.Http.HttpRequestException>(ex);
    }

    [Fact]
    public void J196_落とし用のHttpClientはIPv4を先に試すつなぎ方を使う()
    {
        var h = typeof(System.Net.Http.HttpMessageInvoker).GetField("_handler", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(OllamaClient.DefaultDownloadHttp);
        var sh = Assert.IsType<System.Net.Http.SocketsHttpHandler>(h);
        Assert.NotNull(sh.ConnectCallback);
    }
}
