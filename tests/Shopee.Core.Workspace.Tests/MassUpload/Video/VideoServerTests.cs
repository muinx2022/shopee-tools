using System.Text;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>GĐ11a — máy chủ HTTP cục bộ: token, định tuyến, hợp đồng JSON, 409 khi video không còn đạt, chỉ nhận từ máy này, cổng bị chiếm. Cổng trống ngẫu nhiên.</summary>
public sealed class VideoServerTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private const string Token = "token-hub-test";

    private readonly VideoWorld _w = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly List<VideoServer> _servers = [];
    private string? _token = Token;

    public void Dispose()
    {
        _http.Dispose();
        foreach (var s in _servers) s.Dispose();
        _w.Dispose();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private VideoServer StartServer(Func<string?>? token = null, VideoKnownStore? knownStore = null)
    {
        var s = new VideoServer(_w.Service, token ?? (() => _token), FreePort(), _w.Logs.Add, knownStore);
        _servers.Add(s);
        var status = s.Start();
        Assert.True(status.IsRunning, status.Text);
        return s;
    }

    private static HttpRequestMessage Req(VideoServer s, HttpMethod m, string path, string? token = Token, string? body = null)
    {
        var req = new HttpRequestMessage(m, s.Prefix.TrimEnd('/') + path);
        if (token is not null) req.Headers.TryAddWithoutValidation("X-Api-Token", token);
        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return req;
    }

    private async Task<(HttpStatusCode Status, string Body)> Send(HttpRequestMessage req)
    {
        using var res = await _http.SendAsync(req);
        return (res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    private static string PlanBody(long shopId, params string[] skus) =>
        new JsonObject
        {
            ["shopId"] = shopId,
            ["items"] = new JsonArray([.. skus.Select((s, i) => (JsonNode?)new JsonObject { ["productId"] = 100 + i, ["sku"] = s, ["kind"] = "live" })]),
        }.ToJsonString();

    // ── token ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("GET", "/api/video/file?shopId=1&itemId=2")]
    [InlineData("POST", "/api/video/plan")]
    [InlineData("GET", "/khong-co-duong-nay")]
    [InlineData("GET", "/")]
    public async Task ThieuToken_401(string method, string path)
    {
        var s = StartServer();
        var (status, body) = await Send(Req(s, new HttpMethod(method), path, token: null, body: method == "POST" ? PlanBody(1) : null));
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Contains("X-Api-Token", body);
    }

    [Theory]
    [InlineData("GET", "/api/video/file?shopId=1&itemId=2")]
    [InlineData("POST", "/api/video/plan")]
    public async Task SaiToken_401_KhongLoGiHonDoLaSaiToken(string method, string path)
    {
        var s = StartServer();
        foreach (var wrong in new[] { "sai", Token + "x", Token[..^1], Token.ToUpperInvariant() })
        {
            var (status, _) = await Send(Req(s, new HttpMethod(method), path, token: wrong, body: method == "POST" ? PlanBody(1) : null));
            Assert.Equal(HttpStatusCode.Unauthorized, status);
        }
    }

    [Fact]
    public async Task AppChuaCoToken_MoiRequestDeu401_KeCaGuiTokenRong()
    {
        _token = null;
        var s = StartServer();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2", token: ""))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2", token: "bat-ky"))).Status);
    }

    [Fact]
    public async Task TokenDoiGiuaChung_DocLaiMoiRequest()
    {
        var s = StartServer();
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2"))).Status);
        _token = "token-moi";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2"))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2", token: "token-moi"))).Status);
    }

    // ── định tuyến + kiểm tham số ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DuongLa_404_SaiPhuongThuc_405()
    {
        var s = StartServer();
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Req(s, HttpMethod.Get, "/api/video/khac"))).Status);
        var (st1, _) = await Send(Req(s, HttpMethod.Get, "/api/video/plan"));
        var (st2, _) = await Send(Req(s, HttpMethod.Post, "/api/video/file?shopId=1&itemId=2"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, st1);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, st2);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?shopId=1")]
    [InlineData("?itemId=2")]
    [InlineData("?shopId=abc&itemId=2")]
    [InlineData("?shopId=0&itemId=2")]
    [InlineData("?shopId=1&itemId=-5")]
    public async Task File_ThamSoSai_400(string query)
    {
        var s = StartServer();
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Get, "/api/video/file" + query))).Status);
    }

    [Theory]
    [InlineData("khong phai json")]
    [InlineData("[1,2]")]
    [InlineData("{\"items\":[]}")]                         // thiếu shopId
    [InlineData("{\"shopId\":0,\"items\":[]}")]
    [InlineData("{\"shopId\":5}")]                         // thiếu items
    [InlineData("{\"shopId\":5,\"items\":[1]}")]           // dòng không phải đối tượng
    public async Task Plan_BodySai_400(string body)
    {
        var s = StartServer();
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Post, "/api/video/plan", body: body))).Status);
    }

    [Fact]
    public async Task Plan_ToiDaNganDong_NganLinhMotLaTuChoi()
    {
        var s = StartServer();
        var ok = await Send(Req(s, HttpMethod.Post, "/api/video/plan", body: PlanBody(VideoWorld.Shop, [.. Enumerable.Range(0, 1000).Select(i => "S" + i)])));
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal(1000, JsonNode.Parse(ok.Body)!["items"]!.AsArray().Count);

        var tooMany = await Send(Req(s, HttpMethod.Post, "/api/video/plan", body: PlanBody(VideoWorld.Shop, [.. Enumerable.Range(0, 1001).Select(i => "S" + i)])));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.Status);
    }

    [Fact]
    public async Task Plan_BodyQuaLon_413()
    {
        var s = StartServer();
        var huge = new string('x', 5 * 1024 * 1024);
        var (status, _) = await Send(Req(s, HttpMethod.Post, "/api/video/plan", body: "{\"shopId\":1,\"items\":[],\"pad\":\"" + huge + "\"}"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
    }

    // ── hợp đồng ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Plan_TraJsonDungHopDong_CamelCase()
    {
        var mp4 = _w.AddVideo(5001, duration: 21);
        await _w.Ledger("SKU-OK", 5001);
        var s = StartServer();

        var (status, body) = await Send(Req(s, HttpMethod.Post, "/api/video/plan", body: PlanBody(VideoWorld.Shop, "SKU-OK", "SKU-LA")));
        Assert.Equal(HttpStatusCode.OK, status);
        var items = JsonNode.Parse(body)!["items"]!.AsArray();
        Assert.Equal(2, items.Count);

        var ok = items[0]!.AsObject();
        Assert.Equal(["productId", "sku", "status", "reason", "itemIdGoc", "bytes", "durationSec"], ok.Select(kv => kv.Key).ToArray());
        Assert.Equal(100, (int)ok["productId"]!);
        Assert.Equal("SKU-OK", (string)ok["sku"]!);
        Assert.Equal("ready", (string)ok["status"]!);
        Assert.Null(ok["reason"]);
        Assert.Equal(5001, (long)ok["itemIdGoc"]!);
        Assert.Equal(mp4.Length + 40, (long)ok["bytes"]!);
        Assert.Equal(21, (double)ok["durationSec"]!);

        var skip = items[1]!.AsObject();
        Assert.Equal(101, (int)skip["productId"]!);
        Assert.Equal("skip", (string)skip["status"]!);
        Assert.Equal(VideoReasons.NotInLedger, (string)skip["reason"]!);   // tiếng Việt có dấu, không bị \u escape làm mất
        Assert.Null(skip["itemIdGoc"]);
        Assert.Null(skip["bytes"]);
        Assert.Null(skip["durationSec"]);
        Assert.Contains("không có trong sổ", body);
    }

    [Fact]
    public async Task Plan_ShopIdDangChuoiSo_VanNhan()
    {
        var s = StartServer();
        var (status, _) = await Send(Req(s, HttpMethod.Post, "/api/video/plan", body: "{\"shopId\":\"777\",\"items\":[{\"productId\":\"p1\",\"sku\":\"X\",\"kind\":\"draft\"}]}"));
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task File_Dat_200Mp4DaDoiMd5_KhongDoiBytesGoc()
    {
        var mp4 = _w.AddVideo(5001);
        var s = StartServer();

        using var res1 = await _http.SendAsync(Req(s, HttpMethod.Get, $"/api/video/file?shopId={VideoWorld.Shop}&itemId=5001"));
        var bytes1 = await res1.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        Assert.Equal("video/mp4", res1.Content.Headers.ContentType!.MediaType);
        Assert.Equal(mp4.Length + 40, res1.Content.Headers.ContentLength);
        Assert.Equal(mp4.Length + 40, bytes1.Length);
        Assert.True(bytes1.AsSpan(0, mp4.Length).SequenceEqual(mp4));
        Assert.Equal(Mp4Md5Changer.TryAppend(mp4, VideoWorld.Shop, 5001), bytes1);

        // Gọi lại cùng shop → cùng MD5; shop khác → MD5 khác.
        using var again = await _http.SendAsync(Req(s, HttpMethod.Get, $"/api/video/file?shopId={VideoWorld.Shop}&itemId=5001"));
        using var other = await _http.SendAsync(Req(s, HttpMethod.Get, $"/api/video/file?shopId={VideoWorld.Shop + 1}&itemId=5001"));
        var md5Again = Convert.ToHexString(MD5.HashData(await again.Content.ReadAsByteArrayAsync()));
        var md5Other = Convert.ToHexString(MD5.HashData(await other.Content.ReadAsByteArrayAsync()));
        Assert.Equal(Convert.ToHexString(MD5.HashData(bytes1)), md5Again);
        Assert.NotEqual(md5Again, md5Other);

        // Hai SP khác productId trên cùng shop dùng chung itemId gốc → MD5 khác nhau, cùng kích thước orig + 40;
        // gọi lại cùng productId → cùng byte; productId rỗng → y hệt bản cũ không truyền productId.
        using var pidA1 = await _http.SendAsync(Req(s, HttpMethod.Get, $"/api/video/file?shopId={VideoWorld.Shop}&itemId=5001&productId=90001"));
        using var pidA2 = await _http.SendAsync(Req(s, HttpMethod.Get, $"/api/video/file?shopId={VideoWorld.Shop}&itemId=5001&productId=90001"));
        using var pidB = await _http.SendAsync(Req(s, HttpMethod.Get, $"/api/video/file?shopId={VideoWorld.Shop}&itemId=5001&productId=90002"));
        using var pidBlank = await _http.SendAsync(Req(s, HttpMethod.Get, $"/api/video/file?shopId={VideoWorld.Shop}&itemId=5001&productId=%20%20"));

        var bytesA1 = await pidA1.Content.ReadAsByteArrayAsync();
        var bytesA2 = await pidA2.Content.ReadAsByteArrayAsync();
        var bytesB = await pidB.Content.ReadAsByteArrayAsync();
        var bytesBlank = await pidBlank.Content.ReadAsByteArrayAsync();

        Assert.Equal(mp4.Length + 40, bytesA1.Length);
        Assert.Equal(mp4.Length + 40, bytesB.Length);
        Assert.Equal(bytesA1, bytesA2);
        Assert.Equal(bytes1, bytesBlank);
        Assert.NotEqual(Convert.ToHexString(MD5.HashData(bytesA1)), Convert.ToHexString(MD5.HashData(bytesB)));
        Assert.NotEqual(Convert.ToHexString(MD5.HashData(bytes1)), Convert.ToHexString(MD5.HashData(bytesA1)));
    }

    [Fact]
    public async Task File_KhongConDat_409KemLyDo()
    {
        var s = StartServer();
        var (st1, body1) = await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=777&itemId=9999"));
        Assert.Equal(HttpStatusCode.Conflict, st1);
        Assert.Equal(VideoReasons.NotOnDisk, (string)JsonNode.Parse(body1)!["reason"]!);

        _w.AddVideo(5001, shopeeVideoId: "vn-11110105-cu", hubVideoId: "vn-11110105-moi");
        var (st2, body2) = await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=777&itemId=5001"));
        Assert.Equal(HttpStatusCode.Conflict, st2);
        Assert.Equal(VideoReasons.DifferentVideo, (string)JsonNode.Parse(body2)!["reason"]!);

        _w.AddVideo(5002);
        _w.HubError = new HttpRequestException("sập");
        var (st3, body3) = await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=777&itemId=5002"));
        Assert.Equal(HttpStatusCode.Conflict, st3);
        Assert.Equal(VideoReasons.HubUnreadable, (string)JsonNode.Parse(body3)!["reason"]!);
    }

    [Fact]
    public async Task LoiBatNgoTrongService_500_VaServerVanSong()
    {
        var failing = new VideoService(_w.Store, () => throw new InvalidOperationException("hỏng cấu hình"), (_, _) => throw new InvalidOperationException("x"));
        var s = new VideoServer(failing, () => Token, FreePort());
        _servers.Add(s);
        Assert.True(s.Start().IsRunning);
        var (status, body) = await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2"));
        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Contains("hỏng cấu hình", body);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Req(s, HttpMethod.Get, "/api/video/khac"))).Status);   // vẫn phục vụ
    }

    // ── chỉ phục vụ máy này ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Prefix_LaDia127_0_0_1()
    {
        var s = StartServer();
        Assert.Equal($"http://127.0.0.1:{s.Port}/", s.Prefix);
        Assert.True(s.IsRunning);
    }

    [Fact]
    public async Task KetNoiToiIpMangCuaMay_KhongDuocPhucVu_DuGiaHostLoopback()
    {
        var lan = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (lan is null) return;   // máy không có IP mạng → không có gì để thử

        var s = StartServer();
        // Kết nối tới IP mạng của máy (nguồn cũng là IP đó, không phải loopback) nhưng gửi "Host: 127.0.0.1" để HTTP.sys chọn đúng prefix.
        // Hoặc kết nối bị từ chối, hoặc phải nhận 403 (không chạm vào nghiệp vụ, không lộ lý do).
        string? text = null;
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(lan, s.Port, cts.Token);
            var stream = client.GetStream();
            var request = $"GET /api/video/file?shopId=1&itemId=2 HTTP/1.1\r\nHost: 127.0.0.1:{s.Port}\r\nX-Api-Token: {Token}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), cts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            text = await reader.ReadToEndAsync(cts.Token);
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
        {
            output.WriteLine($"IP mạng {lan}: kết nối bị từ chối ({ex.GetType().Name}) — đúng ý.");
        }

        if (text is not null)
        {
            output.WriteLine($"IP mạng {lan}: dòng đầu nhận được: {text.Split('\n')[0].Trim()}");
            Assert.Contains(" 403 ", text.Split('\n')[0]);
            Assert.DoesNotContain("reason", text);
        }
    }

    [Fact]
    public void ChiNhanKetNoiTuChinMayNay()
    {
        // Lớp chặn thứ hai (HTTP.sys chọn đường theo header Host, kẻ gửi giả "Host: 127.0.0.1" vẫn tới được handler nếu socket mở trên IP mạng).
        Assert.True(VideoServer.IsLocalCaller(new IPEndPoint(IPAddress.Loopback, 50000)));
        Assert.True(VideoServer.IsLocalCaller(new IPEndPoint(IPAddress.IPv6Loopback, 50000)));
        Assert.True(VideoServer.IsLocalCaller(new IPEndPoint(IPAddress.Loopback.MapToIPv6(), 50000)));
        Assert.False(VideoServer.IsLocalCaller(new IPEndPoint(IPAddress.Parse("192.168.1.50"), 50000)));
        Assert.False(VideoServer.IsLocalCaller(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 50000)));
        Assert.False(VideoServer.IsLocalCaller(null));
    }

    // ── cổng, vòng đời ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void CongBiChiem_BaoPortBusyHoacLoi_KhongSap()
    {
        var port = FreePort();
        var holder = new TcpListener(IPAddress.Loopback, port);
        holder.Start();
        try
        {
            var s = new VideoServer(_w.Service, () => Token, port);
            _servers.Add(s);
            var status = s.Start();
            Assert.False(status.IsRunning);
            Assert.False(s.IsRunning);
            Assert.Contains(status.State, new[] { VideoServerState.PortBusy, VideoServerState.Error });
            Assert.Contains(port.ToString(), status.Text);
            Assert.StartsWith("Phục vụ video cho extension: lỗi", status.Text);
        }
        finally { holder.Stop(); }
    }

    [Fact]
    public void HaiMayChuCungCong_ThuHaiBaoLoi_ThuNhatVanChay()
    {
        var first = StartServer();
        var second = new VideoServer(_w.Service, () => Token, first.Port);
        _servers.Add(second);
        var status = second.Start();
        Assert.False(status.IsRunning);
        Assert.Equal(VideoServerState.PortBusy, status.State);
        Assert.True(first.IsRunning);
    }

    [Fact]
    public async Task Dispose_DongCong()
    {
        var s = StartServer();
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2"))).Status);
        s.Dispose();
        Assert.False(s.IsRunning);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => Send(Req(s, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2")));
    }

    [Fact]
    public void TryStart_ChuaCoToken_KhongMoCong_BaoLyDo()
    {
        var port = FreePort();
        foreach (var token in new string?[] { null, "", "   " })
        {
            var (server, status) = VideoServerStarter.TryStart(_w.Service, () => token, port, "chưa cấu hình Hub");
            Assert.Null(server);
            Assert.Equal(VideoServerState.NoHub, status.State);
            Assert.False(status.IsRunning);
            Assert.Equal("Phục vụ video cho extension: lỗi — chưa cấu hình Hub", status.Text);
        }
        // Cổng thật sự chưa ai nghe → bind được ngay.
        var probe = new TcpListener(IPAddress.Loopback, port);
        probe.Start();
        probe.Stop();
    }

    [Fact]
    public async Task TryStart_CoToken_MoCong_VaDispose()
    {
        var port = FreePort();
        var (server, status) = VideoServerStarter.TryStart(_w.Service, () => Token, port, "x");
        Assert.NotNull(server);
        _servers.Add(server!);
        Assert.True(status.IsRunning);
        Assert.Equal($"Phục vụ video cho extension: 127.0.0.1:{port}", status.Text);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Req(server!, HttpMethod.Get, "/api/video/file?shopId=1&itemId=2"))).Status);
    }

    [Fact]
    public void TryStart_CongBiChiem_KhongTraMayChu()
    {
        var first = StartServer();
        var (server, status) = VideoServerStarter.TryStart(_w.Service, () => Token, first.Port, "x");
        Assert.Null(server);
        Assert.False(status.IsRunning);
    }

    // ── cổng cấu hình cục bộ ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Settings_MacDinh17890_DocDuocCongTuFile_FileXauThiMacDinhKemCanhBao()
    {
        var path = Path.Combine(_w.Dir, "video-server.json");
        Assert.Equal((17890, null), VideoServerSettings.Load(path));

        File.WriteAllText(path, "{ \"port\": 18123 }");
        Assert.Equal((18123, null), VideoServerSettings.Load(path));

        File.WriteAllText(path, "{ }");
        Assert.Equal((17890, null), VideoServerSettings.Load(path));

        foreach (var bad in new[] { "{ \"port\": \"17890\" }", "{ \"port\": 80 }", "{ \"port\": 70000 }", "{ \"port\": 1.5 }", "[1]", "không phải json" })
        {
            File.WriteAllText(path, bad);
            var (port, warning) = VideoServerSettings.Load(path);
            Assert.Equal(17890, port);
            Assert.NotNull(warning);
        }
    }

    // ── GET / POST /api/video/known ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Known_ThieuSaiToken401_SaiMethod405_ThamSoBodySai400_PostGetKhopDuLieu()
    {
        var path = Path.Combine(_w.Dir, "video-known.json");
        var store = new VideoKnownStore(path);
        var s = StartServer(knownStore: store);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Req(s, HttpMethod.Get, "/api/video/known?shopId=7", token: null))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Req(s, HttpMethod.Post, "/api/video/known", token: "sai", body: "{\"shopId\":7,\"ids\":[1]}"))).Status);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Send(Req(s, HttpMethod.Delete, "/api/video/known?shopId=7"))).Status);

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Get, "/api/video/known"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Get, "/api/video/known?shopId=0"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Get, "/api/video/known?shopId=abc"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Post, "/api/video/known", body: "not-json"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Post, "/api/video/known", body: "{\"shopId\":0,\"ids\":[1]}"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Post, "/api/video/known", body: "{\"shopId\":7}"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Post, "/api/video/known", body: "{\"shopId\":7,\"ids\":[0]}"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Req(s, HttpMethod.Post, "/api/video/known", body: "{\"shopId\":7,\"ids\":[\"abc\"]}"))).Status);

        var (stPost, bodyPost) = await Send(Req(s, HttpMethod.Post, "/api/video/known", body: "{\"shopId\":1443095740,\"ids\":[51473269500,\"51473269501\"]}"));
        Assert.Equal(HttpStatusCode.OK, stPost);
        Assert.Equal(true, (bool?)JsonNode.Parse(bodyPost)?["ok"]);
        Assert.Equal(2, (int?)JsonNode.Parse(bodyPost)?["count"]);

        var (stGet, bodyGet) = await Send(Req(s, HttpMethod.Get, "/api/video/known?shopId=1443095740"));
        Assert.Equal(HttpStatusCode.OK, stGet);
        var ids = JsonNode.Parse(bodyGet)!["ids"]!.AsArray().Select(n => (long)n!).ToArray();
        Assert.Equal([51473269500L, 51473269501L], ids);

        // Bền trên đĩa sau khi nạp lại VideoKnownStore
        var reloaded = new VideoKnownStore(path);
        Assert.Equal([51473269500L, 51473269501L], reloaded.Get(1443095740));
    }
}
