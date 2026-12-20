using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>Máy chủ TCP thật trên cổng ngẫu nhiên (loopback) — mô phỏng Hub: mỗi kết nối đọc hết header request rồi chạy kịch bản. Không mạng ngoài.</summary>
internal sealed class TcpHub : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<NetworkStream, string, CancellationToken, Task> _script;
    public int Accepted;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <param name="script">(luồng, dòng request đầu, huỷ) → kịch bản trả lời.</param>
    public TcpHub(Func<NetworkStream, string, CancellationToken, Task> script)
    {
        _script = script;
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var c = await _listener.AcceptTcpClientAsync(_cts.Token);
                Interlocked.Increment(ref Accepted);
                _ = Task.Run(async () =>
                {
                    using (c)
                    {
                        try
                        {
                            var s = c.GetStream();
                            var request = await ReadHeadAsync(s, _cts.Token);
                            await _script(s, request, _cts.Token);
                        }
                        catch { /* client ngắt / test kết thúc */ }
                    }
                });
            }
        }
        catch { }
    }

    private static async Task<string> ReadHeadAsync(NetworkStream s, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new byte[1];
        while (!sb.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await s.ReadAsync(buf, ct) == 0) break;
            sb.Append((char)buf[0]);
        }
        return sb.ToString().Split("\r\n")[0];
    }

    public static async Task Respond(NetworkStream s, string status, byte[] body, bool contentLength = true, int? declared = null)
    {
        var head = $"HTTP/1.1 {status}\r\n" + (contentLength ? $"Content-Length: {declared ?? body.Length}\r\n" : "") + "Connection: close\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head));
        await s.WriteAsync(body);
        await s.FlushAsync();
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
    }

    public HubClient Client() => new(new HubClientConfig { Enabled = true, BaseUrl = $"http://127.0.0.1:{Port}", ApiToken = "t" }, "may-test");
}

/// <summary>
/// N2 (vòng sửa 1): tải video từ Hub cho Product Man có TRẦN byte cắt giữa luồng, hạn không-có-byte-mới, hạn tổng; tải Hub treo không được chặn việc phục vụ SP có file cục bộ.
/// Máy chủ TCP thật (cổng ngẫu nhiên, loopback) — header + nửa thân rồi im.
/// </summary>
public sealed class HubLimitedDownloadTests : IDisposable
{
    private readonly List<IDisposable> _dispose = [];
    private readonly string _dir = HarvestTestData.NewTempDir();

    public void Dispose()
    {
        foreach (var d in _dispose) try { d.Dispose(); } catch { }
        HarvestTestData.TryDelete(_dir);
    }

    private T Own<T>(T d) where T : IDisposable { _dispose.Add(d); return d; }

    private string Dest(string name = "out.bin") => Path.Combine(_dir, name);

    private static readonly Func<NetworkStream, string, CancellationToken, Task> StallAfterHalf = async (s, _, ct) =>
    {
        await TcpHub.Respond(s, "200 OK", new byte[1000], declared: 2000);   // header khai 2000, gửi 1000 rồi im
        await Task.Delay(Timeout.Infinite, ct);
    };

    [Fact]
    public async Task TaiDayDu_GhiDungByte_TraTrue()
    {
        var body = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        using var hub = new TcpHub((s, _, _) => TcpHub.Respond(s, "200 OK", body));
        using var client = hub.Client();

        var ok = await client.DownloadToFileLimitedAsync("videos/x.mp4", Dest(), 30_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20));

        Assert.True(ok);
        Assert.Equal(body, await File.ReadAllBytesAsync(Dest()));
    }

    [Fact]
    public async Task Hub404_TraFalse_KhongTaoFile()
    {
        using var hub = new TcpHub((s, _, _) => TcpHub.Respond(s, "404 Not Found", []));
        using var client = hub.Client();

        var ok = await client.DownloadToFileLimitedAsync("videos/x.mp4", Dest(), 30_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20));

        Assert.False(ok);
        Assert.False(File.Exists(Dest()));
    }

    [Fact]
    public async Task HeaderVaNuaThanRoiIm_HetHanKhongByteMoi_TimeoutException_XoaFileDo()
    {
        using var hub = new TcpHub(StallAfterHalf);
        using var client = hub.Client();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => client.DownloadToFileLimitedAsync("videos/x.mp4", Dest(), 30_000, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30)));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}: hạn 'không byte mới' phải cắt sau ~1 giây, không đợi hạn tổng / 5 phút của _bulkHttp");
        Assert.False(File.Exists(Dest()));
    }

    [Fact]
    public async Task ThanChayTungGiot_VuotHanTong_TimeoutException()
    {
        // Mỗi 200 ms một byte: không bao giờ "im" quá hạn không-byte-mới (2 s), nhưng tổng vượt hạn tổng (1,5 s).
        using var hub = new TcpHub(async (s, _, ct) =>
        {
            await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 100000\r\n\r\n"), ct);
            while (true) { await s.WriteAsync(new byte[1], ct); await s.FlushAsync(ct); await Task.Delay(200, ct); }
        });
        using var client = hub.Client();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            client.DownloadToFileLimitedAsync("videos/x.mp4", Dest(), 30_000_000, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1.5)).WaitAsync(TimeSpan.FromSeconds(20)));   // WaitAsync: lưới an toàn khi hạn tổng bị gỡ
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}: hạn TỔNG 1,5 giây phải cắt, dù server vẫn nhỏ giọt byte");

        Assert.False(File.Exists(Dest()));
    }

    [Fact]
    public async Task HeaderKhaiQuaTran_NemNgay_KhongTaiByteNao()
    {
        using var hub = new TcpHub(async (s, _, ct) =>
        {
            await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 90000000\r\n\r\n"), ct);
            await Task.Delay(Timeout.Infinite, ct);
        });
        using var client = hub.Client();

        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadToFileLimitedAsync("videos/x.mp4", Dest(), 30_000_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20)));

        Assert.False(File.Exists(Dest()));
    }

    [Fact]
    public async Task ThanKhongKhaiCo_VuotTranGiuaLuong_Cat_XoaFileDo()
    {
        // Không Content-Length (đóng kết nối để báo hết): trần phải cắt GIỮA luồng, không đợi tải xong rồi mới đo.
        var delivered = 0;
        using var hub = new TcpHub(async (s, _, ct) =>
        {
            await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n"), ct);
            for (var i = 0; i < 100; i++)
            {
                await s.WriteAsync(new byte[10_000], ct);
                await s.FlushAsync(ct);
                Interlocked.Increment(ref delivered);
                await Task.Delay(20, ct);
            }
        });
        using var client = hub.Client();

        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadToFileLimitedAsync("videos/x.mp4", Dest(), 50_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)));

        Assert.False(File.Exists(Dest()));
        Assert.True(Volatile.Read(ref delivered) < 100, "tải hết cả luồng rồi mới báo vượt trần");
    }

    [Fact]
    public async Task NguoiGoiHuy_NemOperationCanceled_KhongPhaiTimeout()
    {
        using var hub = new TcpHub(StallAfterHalf);
        using var client = hub.Client();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.DownloadToFileLimitedAsync("videos/x.mp4", Dest(), 30_000, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), cts.Token));

        Assert.False(File.Exists(Dest()));
    }

    [Fact]
    public async Task HamCuKhongDoi_DownloadToFileAsyncVanTaiFileLonHonTranMoi()
    {
        var body = new byte[200_000];
        using var hub = new TcpHub((s, _, _) => TcpHub.Respond(s, "200 OK", body));
        using var client = hub.Client();

        Assert.True(await client.DownloadToFileAsync("videos/x.mp4", Dest()));

        Assert.Equal(body.Length, new FileInfo(Dest()).Length);
    }

    // ── VideoService / VideoServer: Hub treo không chặn SP có file cục bộ ───────────────────────────────────────────

    /// <summary>Manifest + meta lấy từ Hub giả trong bộ nhớ; mp4 tải qua HubClient THẬT tới máy chủ TCP (header + nửa thân rồi im).</summary>
    private sealed class StallMp4Source(FakeHubVideos fake, HubClient client, TimeSpan idle, TimeSpan total) : IHubVideoSource
    {
        private readonly HubVideoSource _real = new(() => client, idle, total);
        public Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct) => fake.ManifestAsync(ct);
        public Task<byte[]?> DownloadAsync(string name, int maxBytes, CancellationToken ct) => fake.DownloadAsync(name, maxBytes, ct);
        public Task<bool> DownloadToFileAsync(string name, string destPath, long maxBytes, CancellationToken ct) => _real.DownloadToFileAsync(name, destPath, maxBytes, ct);
    }

    private static void PutPair(FakeHubVideos hub, VideoWorld w, long id)
    {
        var mp4 = Mp4Builder.Build(2000, (byte)id);
        var md5 = Convert.ToHexString(MD5.HashData(mp4)).ToLowerInvariant();
        var meta = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(1, id, "2026-12-01T00:00:00Z", "https://x.invalid/v", "vn-11110105-vid0001", 15, mp4.Length, md5, "video/mp4", true, null),
            LocalMediaIo.JsonOptions);
        hub.Files[HubVideoFiles.Mp4Name(id, md5)] = mp4;
        hub.Files[HubVideoFiles.MetaName(id, md5, meta)] = meta;
        w.HubVideoIds[id] = "vn-11110105-vid0001";
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task PrepareFile_TaiMp4Treo_HetHan_HubUnreadable_KhongDeLaiFileDo()
    {
        using var hub = new TcpHub(StallAfterHalf);
        using var w = new VideoWorld();
        var fake = new FakeHubVideos();
        PutPair(fake, w, 10);
        var cache = Path.Combine(w.Dir, "cache");
        var svc = w.WithHub(new StallMp4Source(fake, hub.Client(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)), cache);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var r = await svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);

        Assert.Equal(VideoReasons.HubUnreadable, r.Reason);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), $"mất {sw.Elapsed}");
        Assert.Empty(Directory.GetFiles(cache));
    }

    [Fact]
    public async Task MayChuVideo_HubTreoHetMoiLuotTai_SPCoFileCucBoVanPhucVuNgay()
    {
        using var hub = new TcpHub(StallAfterHalf);
        using var w = new VideoWorld();
        var fake = new FakeHubVideos();
        foreach (var id in new long[] { 10, 11, 12, 14 }) PutPair(fake, w, id);
        w.AddVideo(13);   // SP có file cục bộ
        var svc = w.WithHub(new StallMp4Source(fake, hub.Client(), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(30)), Path.Combine(w.Dir, "cache"));
        using var srv = new VideoServer(svc, () => "tok", FreePort());
        Assert.True(srv.Start().IsRunning);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("X-Api-Token", "tok");
        string Url(long id) => $"{srv.Prefix}api/video/file?shopId={VideoWorld.Shop}&itemId={id}";

        // 4 yêu cầu video Hub: đủ chiếm cổng bộ nhớ (2 chỗ) VÀ mọi lượt tải Hub song song (3) — tất cả đều treo ở "nửa thân".
        var hung = new[] { 10L, 11, 12, 14 }.Select(id => http.GetAsync(Url(id))).ToList();
        for (var spin = 0; hub.Accepted < 3 && spin < 500; spin++) await Task.Delay(20);   // các lượt tải đã thực sự treo trên Hub
        Assert.True(hub.Accepted >= 3, "các lượt tải Hub chưa treo");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var local = await http.GetAsync(Url(13)).WaitAsync(TimeSpan.FromSeconds(5));
        var bytes = await local.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, local.StatusCode);                       // SP có file cục bộ phục vụ NGAY
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"mất {sw.Elapsed}");
        Assert.NotEmpty(bytes);
        Assert.All(hung, t => Assert.False(t.IsCompleted));                       // lúc đó các yêu cầu Hub vẫn đang treo

        foreach (var t in hung)
        {
            using var res = await t.WaitAsync(TimeSpan.FromSeconds(30));          // hết hạn không-byte-mới → 409 chứ không treo mãi
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        }
    }
}
