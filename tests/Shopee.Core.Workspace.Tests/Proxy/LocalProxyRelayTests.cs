using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.Proxy;

namespace Shopee.Core.Workspace.Tests.Proxy;

public sealed class LocalProxyRelayTests
{
    private sealed class EchoServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        public int Port { get; }

        public EchoServer(string prefix)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    try
                    {
                        using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                        using var s = client.GetStream();
                        var buf = new byte[1024];
                        var read = await s.ReadAsync(buf, _cts.Token);
                        if (read > 0)
                        {
                            var resp = Encoding.UTF8.GetBytes(prefix + ":" + Encoding.UTF8.GetString(buf, 0, read));
                            await s.WriteAsync(resp, _cts.Token);
                            await s.FlushAsync(_cts.Token);
                        }
                    }
                    catch { break; }
                }
            });
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class FakeHttpProxy : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly string _tag;
        private readonly string? _expectedAuth;
        public int Port { get; }
        public int ConnectCount { get; private set; }

        public FakeHttpProxy(string tag, string? user = null, string? pass = null)
        {
            _tag = tag;
            _expectedAuth = user is null
                ? null
                : "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}"));
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var header = await ReadHeaderAsync(stream, _cts.Token);
                if (header is null) return;

                if (_expectedAuth is not null && !header.Contains($"Proxy-Authorization: {_expectedAuth}", StringComparison.OrdinalIgnoreCase))
                {
                    await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"u8.ToArray(), _cts.Token);
                    return;
                }

                var firstLine = header.Split("\r\n")[0];
                var parts = firstLine.Split(' ');
                if (parts[0] != "CONNECT")
                {
                    await stream.WriteAsync("HTTP/1.1 405 Method Not Allowed\r\n\r\n"u8.ToArray(), _cts.Token);
                    return;
                }

                ConnectCount++;
                var ep = parts[1].Split(':');
                using var target = new TcpClient();
                await target.ConnectAsync(ep[0], int.Parse(ep[1]), _cts.Token);
                await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), _cts.Token);

                var ts = target.GetStream();
                var buf = new byte[1024];
                var n = await stream.ReadAsync(buf, _cts.Token);
                var payload = Encoding.UTF8.GetBytes($"{_tag}|" + Encoding.UTF8.GetString(buf, 0, n));
                await ts.WriteAsync(payload, _cts.Token);
                await ts.FlushAsync(_cts.Token);

                var rBuf = new byte[1024];
                var rn = await ts.ReadAsync(rBuf, _cts.Token);
                if (rn > 0)
                {
                    await stream.WriteAsync(rBuf.AsMemory(0, rn), _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class FakeSocks5Proxy : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly string _tag;
        private readonly string? _expectedUser;
        private readonly string? _expectedPass;
        public int Port { get; }

        public FakeSocks5Proxy(string tag, string? user = null, string? pass = null)
        {
            _tag = tag;
            _expectedUser = user;
            _expectedPass = pass;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var head = new byte[2];
                await stream.ReadExactlyAsync(head, _cts.Token);
                var methods = new byte[head[1]];
                await stream.ReadExactlyAsync(methods, _cts.Token);

                if (_expectedUser is not null)
                {
                    await stream.WriteAsync(new byte[] { 0x05, 0x02 }, _cts.Token);
                    var authHead = new byte[2];
                    await stream.ReadExactlyAsync(authHead, _cts.Token);
                    var uBuf = new byte[authHead[1]];
                    await stream.ReadExactlyAsync(uBuf, _cts.Token);
                    var pLen = new byte[1];
                    await stream.ReadExactlyAsync(pLen, _cts.Token);
                    var pBuf = new byte[pLen[0]];
                    await stream.ReadExactlyAsync(pBuf, _cts.Token);
                    var u = Encoding.UTF8.GetString(uBuf);
                    var p = Encoding.UTF8.GetString(pBuf);
                    var ok = u == _expectedUser && p == _expectedPass;
                    await stream.WriteAsync(new byte[] { 0x01, ok ? (byte)0x00 : (byte)0x01 }, _cts.Token);
                    if (!ok) return;
                }
                else
                {
                    await stream.WriteAsync(new byte[] { 0x05, 0x00 }, _cts.Token);
                }

                var req = new byte[4];
                await stream.ReadExactlyAsync(req, _cts.Token);
                string host;
                if (req[3] == 0x01)
                {
                    var ip = new byte[4];
                    await stream.ReadExactlyAsync(ip, _cts.Token);
                    host = new IPAddress(ip).ToString();
                }
                else
                {
                    var len = new byte[1];
                    await stream.ReadExactlyAsync(len, _cts.Token);
                    var dom = new byte[len[0]];
                    await stream.ReadExactlyAsync(dom, _cts.Token);
                    host = Encoding.ASCII.GetString(dom);
                }
                var portBytes = new byte[2];
                await stream.ReadExactlyAsync(portBytes, _cts.Token);
                var port = (portBytes[0] << 8) | portBytes[1];

                using var target = new TcpClient();
                await target.ConnectAsync(host, port, _cts.Token);
                await stream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0, 0 }, _cts.Token);

                var ts = target.GetStream();
                var buf = new byte[1024];
                var n = await stream.ReadAsync(buf, _cts.Token);
                var payload = Encoding.UTF8.GetBytes($"{_tag}|" + Encoding.UTF8.GetString(buf, 0, n));
                await ts.WriteAsync(payload, _cts.Token);
                await ts.FlushAsync(_cts.Token);

                var rBuf = new byte[1024];
                var rn = await ts.ReadAsync(rBuf, _cts.Token);
                if (rn > 0)
                {
                    await stream.WriteAsync(rBuf.AsMemory(0, rn), _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class SwitchKiotHandler : HttpMessageHandler
    {
        public Func<string, int> PortProvider { get; set; } = _ => 0;
        public int NewCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isNew = request.RequestUri!.AbsolutePath.EndsWith("/new", StringComparison.OrdinalIgnoreCase);
            if (isNew) NewCalls++;
            var port = PortProvider(isNew ? "new" : "current");
            var payload = new
            {
                success = true,
                data = new
                {
                    host = "127.0.0.1",
                    httpPort = port,
                    socks5Port = port,
                    http = $"127.0.0.1:{port}",
                    socks5 = $"127.0.0.1:{port}",
                    realIpAddress = $"127.0.0.1",
                    nextRequestAt = DateTimeOffset.UtcNow.AddSeconds(-10).ToUnixTimeMilliseconds(),
                    ttl = 1500,
                }
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            });
        }
    }

    private static async Task<string?> ReadHeaderAsync(NetworkStream s, CancellationToken ct)
    {
        var buf = new byte[4096];
        var total = 0;
        while (total < buf.Length)
        {
            var n = await s.ReadAsync(buf.AsMemory(total, buf.Length - total), ct);
            if (n == 0) return null;
            total += n;
            var txt = Encoding.ASCII.GetString(buf, 0, total);
            var end = txt.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0) return txt[..end];
        }
        return null;
    }

    private static async Task<string> SendViaRelayAsync(int relayPort, int targetPort, string message)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", relayPort);
        var stream = tcp.GetStream();
        var connectReq = Encoding.ASCII.GetBytes($"CONNECT 127.0.0.1:{targetPort} HTTP/1.1\r\nHost: 127.0.0.1:{targetPort}\r\n\r\n");
        await stream.WriteAsync(connectReq);
        await stream.FlushAsync();

        var respHeader = await ReadHeaderAsync(stream, CancellationToken.None);
        Assert.NotNull(respHeader);
        Assert.StartsWith("HTTP/1.1 200", respHeader);

        await stream.WriteAsync(Encoding.UTF8.GetBytes(message));
        await stream.FlushAsync();

        var buf = new byte[1024];
        var read = await stream.ReadAsync(buf);
        return Encoding.UTF8.GetString(buf, 0, read);
    }

    [Fact]
    public async Task Connect_HttpProxyAuth_VaSocks5_VaBindSlotChuyenNong()
    {
        using var echo = new EchoServer("ECHO");
        using var httpProxy = new FakeHttpProxy("HTTP_AUTH", "u1", "p1");
        using var socksProxy = new FakeSocks5Proxy("SOCKS5");

        using var mgr = new SharedProxyLeaseManager(new SharedProxyConfig
        {
            Entries =
            [
                $"http://u1:p1@127.0.0.1:{httpProxy.Port}",
                $"socks5://127.0.0.1:{socksProxy.Port}",
            ],
        });
        using var relay = new LocalProxyRelay(mgr, initialSlotIndex: 0);

        var r1 = await SendViaRelayAsync(relay.Port, echo.Port, "hello1");
        Assert.Equal("ECHO:HTTP_AUTH|hello1", r1);

        relay.BindSlot(1, resetActiveTunnels: true);
        var r2 = await SendViaRelayAsync(relay.Port, echo.Port, "hello2");
        Assert.Equal("ECHO:SOCKS5|hello2", r2);
    }

    [Fact]
    public async Task Connect_KiotHetHanDotNgot_TuRenewVaHoanTatTunnel()
    {
        using var echo = new EchoServer("ECHO");
        var proxyA = new FakeHttpProxy("OLD_A");
        using var proxyA2 = new FakeHttpProxy("NEW_A2");

        var currentPort = proxyA.Port;
        var handler = new SwitchKiotHandler
        {
            PortProvider = action =>
            {
                if (action == "new") currentPort = proxyA2.Port;
                return currentPort;
            }
        };
        using var http = new HttpClient(handler);
        using var mgr = new SharedProxyLeaseManager(
            new SharedProxyConfig { Entries = ["KIOT_KEY_RELAY"] },
            new SellerKiotApi(http),
            delay: (_, _) => Task.CompletedTask);
        using var relay = new LocalProxyRelay(mgr, initialSlotIndex: 0);

        // Khoi tao lease cho slot 0 (dang tro proxyA)
        var init = await mgr.EnsureSlotLeaseAsync(0);
        Assert.True(init.Ok);
        Assert.Equal(proxyA.Port, init.Lease!.Port);

        // Mo phong KiotProxy het han 30 phut: dong cong proxyA
        proxyA.Dispose();

        // Client ket noi -> relay gap loi TCP, tu goi TryRenewOnFailureAsync -> sang proxyA2
        var reply = await SendViaRelayAsync(relay.Port, echo.Port, "after-renew");
        Assert.Equal("ECHO:NEW_A2|after-renew", reply);
        Assert.Equal(1, handler.NewCalls);
    }

    [Fact]
    public async Task PlainHttp_QuaSocks5CoAuth_EpConnectionClose()
    {
        using var echo = new EchoServer("HTTP_ECHO");
        using var socksProxy = new FakeSocks5Proxy("SOCKS5_AUTH", "su", "sp");
        using var mgr = new SharedProxyLeaseManager(new SharedProxyConfig
        {
            Entries = [$"socks5://su:sp@127.0.0.1:{socksProxy.Port}"],
        });
        using var relay = new LocalProxyRelay(mgr, initialSlotIndex: 0);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", relay.Port);
        var stream = tcp.GetStream();
        var req = Encoding.Latin1.GetBytes(
            $"GET http://127.0.0.1:{echo.Port}/test?a=1 HTTP/1.1\r\nHost: 127.0.0.1:{echo.Port}\r\nConnection: keep-alive\r\n\r\n");
        await stream.WriteAsync(req);
        await stream.FlushAsync();

        var buf = new byte[2048];
        var read = await stream.ReadAsync(buf);
        var text = Encoding.UTF8.GetString(buf, 0, read);
        Assert.StartsWith("HTTP_ECHO:SOCKS5_AUTH|GET /test?a=1 HTTP/1.1", text);
        Assert.Contains("Connection: close", text);
        Assert.DoesNotContain("keep-alive", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Connect_HttpProxyTra403_KhongGoiRenew()
    {
        using var cts = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var proxyPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            using (listener)
            {
                try
                {
                    using var c = await listener.AcceptTcpClientAsync(cts.Token);
                    var s = c.GetStream();
                    _ = await ReadHeaderAsync(s, cts.Token);
                    await s.WriteAsync("HTTP/1.1 403 Forbidden\r\n\r\n"u8.ToArray(), cts.Token);
                }
                catch { }
            }
        });

        var handler = new SwitchKiotHandler { PortProvider = _ => proxyPort };
        using var http = new HttpClient(handler);
        using var mgr = new SharedProxyLeaseManager(
            new SharedProxyConfig { Entries = ["KIOT_403"] },
            new SellerKiotApi(http),
            delay: (_, _) => Task.CompletedTask);
        using var relay = new LocalProxyRelay(mgr, initialSlotIndex: 0);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", relay.Port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\n\r\n"));
        var header = await ReadHeaderAsync(stream, CancellationToken.None);
        cts.Cancel();

        Assert.NotNull(header);
        Assert.StartsWith("HTTP/1.1 403", header);
        Assert.Equal(0, handler.NewCalls);
    }

    [Fact]
    public async Task SlotLeaseUpdated_DongMemTunnelBamIpCu_VaGiaiPhongTunnelKhiCatDotNgot()
    {
        using var target = new TcpListener(IPAddress.Loopback, 0);
        target.Start();
        var targetPort = ((IPEndPoint)target.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            using (target)
            {
                try
                {
                    using var c = await target.AcceptTcpClientAsync();
                    await Task.Delay(5000);
                }
                catch { }
            }
        });

        using var proxyOld = new FakeHttpProxy("OLD");
        using var proxyNew = new FakeHttpProxy("NEW");
        var curPort = proxyOld.Port;
        var handler = new SwitchKiotHandler
        {
            PortProvider = action =>
            {
                if (action == "new") curPort = proxyNew.Port;
                return curPort;
            }
        };
        using var http = new HttpClient(handler);
        using var mgr = new SharedProxyLeaseManager(
            new SharedProxyConfig { Entries = ["KIOT_DRAIN"] },
            new SellerKiotApi(http),
            delay: (_, _) => Task.CompletedTask);
        using var relay = new LocalProxyRelay(mgr, initialSlotIndex: 0, options: new LocalProxyRelayOptions
        {
            StaleTunnelGracePeriod = TimeSpan.FromMilliseconds(150),
            HalfCloseTimeout = TimeSpan.FromMilliseconds(200),
        });

        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", relay.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT 127.0.0.1:{targetPort} HTTP/1.1\r\nHost: 127.0.0.1:{targetPort}\r\n\r\n"));
        var okHeader = await ReadHeaderAsync(stream, CancellationToken.None);
        Assert.StartsWith("HTTP/1.1 200", okHeader);

        // Kích hoạt renew sang IP mới -> phát SlotLeaseUpdated -> tunnel cũ phải tự đóng sau grace period ngắn.
        var oldLease = (await mgr.EnsureSlotLeaseAsync(0)).Lease!;
        var renewed = await mgr.TryRenewOnFailureAsync(0, oldLease);
        Assert.Equal(proxyNew.Port, renewed!.Port);

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (relay.ActiveTunnelCount > 0 && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.Equal(0, relay.ActiveTunnelCount);
    }
}
