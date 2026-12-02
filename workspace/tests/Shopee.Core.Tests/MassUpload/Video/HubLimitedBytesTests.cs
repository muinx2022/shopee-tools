using System.Net;
using System.Net.Sockets;
using System.Text;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>
/// M3 (plan 2026-12-01-harvest-day-media-len-hub.md, mục 9): <see cref="HubClient.DownloadBytesLimitedAsync"/> — tải một meta (≤ 1 MB) vào bộ nhớ có TRẦN cắt giữa luồng, hạn không-có-byte-mới, hạn tổng — qua máy chủ TCP THẬT
/// trên cổng ngẫu nhiên (loopback; <see cref="TcpHub"/>), kiểu <see cref="HubLimitedDownloadTests"/>. Mọi bài có lưới an toàn (huỷ sau 20 giây) để khi một hạn bị gỡ thì bài ĐỎ chứ không treo.
/// </summary>
public sealed class HubLimitedBytesTests
{
    private static readonly TimeSpan Safety = TimeSpan.FromSeconds(20);

    /// <summary>Gọi hàm với lưới an toàn: hạn bị gỡ → bị huỷ ở 20 giây → <see cref="OperationCanceledException"/> (không phải kiểu bài mong đợi) → bài đỏ.</summary>
    private static async Task<T> Run<T>(Func<CancellationToken, Task<T>> call)
    {
        using var cts = new CancellationTokenSource(Safety);
        return await call(cts.Token);
    }

    private static readonly Func<NetworkStream, string, CancellationToken, Task> StallAfterHalf = async (s, _, ct) =>
    {
        await TcpHub.Respond(s, "200 OK", new byte[1000], declared: 2000);   // header khai 2000, gửi 1000 rồi im
        await Task.Delay(Timeout.Infinite, ct);
    };

    [Fact]
    public async Task TaiDayDu_TraDungByte()
    {
        var body = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        using var hub = new TcpHub((s, _, _) => TcpHub.Respond(s, "200 OK", body));
        using var client = hub.Client();

        var got = await Run(ct => client.DownloadBytesLimitedAsync("videos/x.meta.mp4", 10_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20), ct));

        Assert.Equal(body, got);
    }

    [Fact]
    public async Task Hub404_TraNull()
    {
        using var hub = new TcpHub((s, _, _) => TcpHub.Respond(s, "404 Not Found", []));
        using var client = hub.Client();

        var got = await Run(ct => client.DownloadBytesLimitedAsync("videos/x.meta.mp4", 10_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20), ct));

        Assert.Null(got);
    }

    [Fact]
    public async Task HeaderKkhaiQuaTran_NemInvalidData_NgayKhongDoByte()
    {
        // Header khai 90 MB rồi KHÔNG gửi gì: nếu không kiểm cỡ khai báo thì phải đợi hạn "không có byte mới" (ở đây 10 giây) mới ra TimeoutException.
        using var hub = new TcpHub(async (s, _, ct) =>
        {
            await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 90000000\r\n\r\n"), ct);
            await Task.Delay(Timeout.Infinite, ct);
        });
        using var client = hub.Client();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<InvalidDataException>(() => Run(ct => client.DownloadBytesLimitedAsync("videos/x.meta.mp4", 1_000_000, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), ct)));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"mất {sw.Elapsed}: phải ném ngay khi đọc header");
    }

    [Fact]
    public async Task ThanKhongKhaiCo_VuotTranGiuaLuong_Cat_KhongTaiHetLuong()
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

        await Assert.ThrowsAsync<InvalidDataException>(() => Run(ct => client.DownloadBytesLimitedAsync("videos/x.meta.mp4", 50_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), ct)));

        Assert.True(Volatile.Read(ref delivered) < 100, "tải hết cả luồng rồi mới báo vượt trần");
    }

    [Fact]
    public async Task HeaderVaNuaThanRoiIm_HetHanKhongByteMoi_TimeoutException()
    {
        using var hub = new TcpHub(StallAfterHalf);
        using var client = hub.Client();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => Run(ct => client.DownloadBytesLimitedAsync("videos/x.meta.mp4", 10_000, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(15), ct)));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}: hạn 'không byte mới' phải cắt sau ~1 giây, không đợi hạn tổng 15 giây");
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

        await Assert.ThrowsAsync<TimeoutException>(() => Run(ct => client.DownloadBytesLimitedAsync("videos/x.meta.mp4", 1_000_000, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1.5), ct)));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}: hạn TỔNG 1,5 giây phải cắt dù server vẫn nhỏ giọt byte");
    }

    [Fact]
    public async Task HubKhongTraLoiHeader_HetHanTong_TimeoutException()
    {
        using var hub = new TcpHub((_, _, ct) => Task.Delay(Timeout.Infinite, ct));   // nhận request rồi im, không gửi cả header
        using var client = hub.Client();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => Run(ct => client.DownloadBytesLimitedAsync("videos/x.meta.mp4", 10_000, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1.5), ct)));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}");
    }

    [Fact]
    public async Task NguoiGoiHuy_NemOperationCanceled_KhongPhaiTimeout()
    {
        using var hub = new TcpHub(StallAfterHalf);
        using var client = hub.Client();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

        var ex = await Record.ExceptionAsync(() => client.DownloadBytesLimitedAsync("videos/x.meta.mp4", 10_000, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), cts.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        Assert.IsNotType<TimeoutException>(ex);
    }

    // ── hằng số + cổng thật dùng đúng hạn cho meta (HB7) ─────────────────────────────────────────────────────────────

    [Fact]
    public void HangSo_TaiMeta_KhongByteMoi10Giay_Tong20Giay_DuoiTaiMp4()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), HubMediaPort.MetaIdleTimeout);
        Assert.Equal(TimeSpan.FromSeconds(20), HubMediaPort.MetaTotalTimeout);
        Assert.True(HubMediaPort.MetaIdleTimeout < HubClient.LimitedDownloadIdleTimeout);

        using var client = new HubClient(new HubClientConfig { Enabled = true, BaseUrl = "http://127.0.0.1:1", ApiToken = "t" }, "may-test");
        var port = new HubMediaPort(client);
        Assert.Equal(HubMediaPort.MetaIdleTimeout, port.IdleTimeout);          // mặc định của cổng thật = hằng
        Assert.Equal(HubMediaPort.MetaTotalTimeout, port.TotalTimeout);
        var source = new HubVideoSource(() => client);
        Assert.Equal(HubMediaPort.MetaIdleTimeout, source.MetaIdleTimeout);    // nguồn video của máy xuất cũng vậy
        Assert.Equal(HubMediaPort.MetaTotalTimeout, source.MetaTotalTimeout);
    }

    [Fact]
    public async Task CongThat_TaiMeta_DungHanKhaiBao_Im_ThiTimeoutNhanh()
    {
        using var hub = new TcpHub(StallAfterHalf);
        using var client = hub.Client();
        var port = new HubMediaPort(client, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(15));
        var source = new HubVideoSource(() => client, metaIdleTimeout: TimeSpan.FromSeconds(1), metaTotalTimeout: TimeSpan.FromSeconds(15));
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => Run(ct => port.DownloadFileAsync("videos/x.meta.mp4", 10_000, ct)));
        await Assert.ThrowsAsync<TimeoutException>(() => Run(ct => source.DownloadAsync("videos/x.meta.mp4", 10_000, ct)));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}: hạn khai báo phải được truyền xuống HubClient");
    }

    [Fact]
    public async Task CongThat_TaiMeta_HanTongKhaiBao_ServerNhoGiot_ThiTimeoutNhanh()
    {
        // Mỗi 200 ms một byte: không bao giờ im quá hạn không-byte-mới (10 giây), chỉ hạn TỔNG khai báo (1,5 giây) cắt được — kiểm hạn tổng cũng được truyền xuống HubClient (không rơi về hằng 20 giây).
        using var hub = new TcpHub(async (s, _, ct) =>
        {
            await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 100000\r\n\r\n"), ct);
            while (true) { await s.WriteAsync(new byte[1], ct); await s.FlushAsync(ct); await Task.Delay(200, ct); }
        });
        using var client = hub.Client();
        var port = new HubMediaPort(client, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1.5));
        var source = new HubVideoSource(() => client, metaIdleTimeout: TimeSpan.FromSeconds(10), metaTotalTimeout: TimeSpan.FromSeconds(1.5));
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => Run(ct => port.DownloadFileAsync("videos/x.meta.mp4", 1_000_000, ct)));
        await Assert.ThrowsAsync<TimeoutException>(() => Run(ct => source.DownloadAsync("videos/x.meta.mp4", 1_000_000, ct)));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}: hạn tổng 1,5 giây × 2 lượt phải cắt");
    }
}
