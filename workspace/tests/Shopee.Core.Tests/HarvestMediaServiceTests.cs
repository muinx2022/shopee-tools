using System.Net;
using System.Net.Http.Headers;
using Shopee.Core.Harvest;
using static Shopee.Core.Tests.LocalMediaTestKit;

namespace Shopee.Core.Tests;

/// <summary>GĐ8 — dịch vụ lưu ảnh / video về ổ: hàng đợi bền, lượt ảnh trong khoảng nghỉ (hạn chót cứng), ổ đầy chỉ cảnh báo một lần
/// và vẫn nhận việc, worker video nền, số liệu cộng dồn.</summary>
public sealed class HarvestMediaServiceTests : IDisposable
{
    private const string VideoUrl = "https://mms.vod.susercontent.com/api/v4/1/mms/vid.default.mp4";

    private readonly string _root = NewDir();
    private readonly FakeDisk _disk = new();
    private readonly FakeFetcher _fetch = new();
    private readonly List<string> _log = [];
    private DateTimeOffset _now = Clock;
    private Func<HttpRequestMessage, Task<HttpResponseMessage>> _http = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    private readonly List<HarvestMediaService> _services = [];

    private LocalMediaSettings Cfg => new(Path.Combine(_root, "img"), Path.Combine(_root, "vid"));
    private string QueuePath => Path.Combine(_root, "media-queue.json");

    public void Dispose()
    {
        foreach (var s in _services) s.Dispose();
        HarvestTestData.TryDelete(_root);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request);
    }

    private HarvestMediaService NewService(string? queue = null, TimeSpan? grace = null)
    {
        var svc = new HarvestMediaService(() => Cfg, queue, _disk, new HttpClient(new Handler(r => _http(r))), () => _now, s => { lock (_log) _log.Add(s); },
            videoDelay: (_, _) => Task.CompletedTask, grace: grace);
        _services.Add(svc);
        return svc;
    }

    private static HttpResponseMessage Mp4Response(int size = 3000)
    {
        var content = new ByteArrayContent(Mp4(size));
        content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static async Task Until(Func<bool> cond, int ms = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("điều kiện không đạt trong " + ms + " ms");
            await Task.Delay(10);
        }
    }

    // ── Hàng đợi ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Enqueue_XepViecAnhVaVideo_BenQuaKhoiDongLai_KhongXepTrung()
    {
        var svc = NewService(QueuePath);
        _http = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));   // video chưa tải được: việc nằm lại
        var json = SpJson(1, [Id(1), Id(2)], videoUrls: [VideoUrl], duration: 30);

        Assert.True(svc.Enqueue(json));
        Assert.False(svc.Enqueue(json));                                  // y hệt → không xếp lần hai
        Assert.Equal(1, svc.PendingImageItems);
        Assert.Equal(1, svc.PendingVideoItems);
        Assert.Equal(1, svc.Progress.Snapshot().ImagePending);

        var again = NewService(QueuePath);                                // mở lại app: việc dở còn nguyên
        Assert.Equal(1, again.PendingImageItems);
        Assert.Equal(1, again.PendingVideoItems);
        Assert.False(again.Enqueue(json));
    }

    [Fact]
    public void Enqueue_JsonHong_False_KhongNem()
    {
        var svc = NewService();
        foreach (var bad in new[] { null, "", "{ hỏng", "{\"data\":{}}" }) Assert.False(svc.Enqueue(bad));
        Assert.Equal(0, svc.PendingImageItems);
    }

    [Fact]
    public async Task Enqueue_SpCaoLaiDoiAnh_ThayViecCu()
    {
        var svc = NewService(QueuePath);
        Assert.True(svc.Enqueue(SpJson(2, [Id(1)])));
        await svc.VideoWorkerTask;                                        // SP không video: worker ghi `.none.json` ngay; đừng để nó đang nhận việc lúc xếp bản mới
        Assert.True(svc.Enqueue(SpJson(2, [Id(1), Id(2)])));              // JSON mới có thêm ảnh → việc mới thay việc cũ
        Assert.Equal(1, svc.PendingImageItems);
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = ImageFetchResult.Ok(Jpeg(10, 10, 2));
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Equal(2, ImageManifest.TryRead(Cfg.ImageDirOf(2), 2)!.Images.Count);
    }

    [Fact]
    public async Task Enqueue_SpDaDuAnhTrenO_KhongXepViec()
    {
        var svc = NewService(QueuePath);
        var json = SpJson(3, [Id(1)]);
        svc.Enqueue(json);
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);

        var fresh = NewService(QueuePath);                                // app khác / lượt cào lại cùng SP: ổ đã có manifest khớp
        Assert.False(fresh.Enqueue(json));
        Assert.Equal(0, fresh.PendingImageItems);
        Assert.Single(_fetch.Calls);
    }

    // ── Lượt ảnh ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LuotAnh_LamHetViec_GhiSoLieuCongDon_ViecXongRoiHang_FileHangDoiRong()
    {
        var svc = NewService(QueuePath);
        for (var i = 1; i <= 3; i++)
        {
            svc.Enqueue(SpJson(100 + i, [Id(i * 10), Id(i * 10 + 1)]));
            _fetch.Results[Id(i * 10)] = ImageFetchResult.Ok(Jpeg(10, 10, (byte)i));
            _fetch.Results[Id(i * 10 + 1)] = i == 2 ? new ImageFetchResult(ImageFetchKind.Gone, null, "CDN trả HTTP 404") : ImageFetchResult.Ok(Png());
        }
        var changed = 0;
        svc.Progress.Changed += () => changed++;

        var round = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);

        Assert.Equal((3, 5, 1, 0, null), (round.ItemsDone, round.FilesSaved, round.FilesSkipped, round.PendingItems, round.StoppedBy));
        var snap = svc.Progress.Snapshot();
        Assert.Equal((3L, 5L, 1L, 0), (snap.ImageItems, snap.ImageFiles, snap.ImageSkipped, snap.ImagePending));
        Assert.True(changed > 0);
        Assert.Equal("Ảnh trên máy: xong 3 SP (5 ảnh, bỏ 1) · còn chờ 0 SP", round.LogLine());
        Assert.StartsWith("Ảnh trên máy: đã lưu 3 SP (5 ảnh) · bỏ 1 ảnh · video: đã lưu 0", snap.Line());
        Assert.Equal(0, svc.PendingImageItems);
        Assert.Empty(System.Text.Json.JsonDocument.Parse(File.ReadAllText(QueuePath)).RootElement.GetProperty("jobs").EnumerateArray().ToList());
        Assert.Equal(0, NewService(QueuePath).PendingImageItems);          // mở lại app: không còn việc nào
    }

    [Fact]
    public async Task LuotAnh_LoiTam_ViecNamLai_LuotSauLamTiep_KhongTaiLaiAnhDaLuu()
    {
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(5, [Id(1), Id(2)]));
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        // Id(2): CDN chặn

        var r1 = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Equal(0, r1.ItemsDone);
        Assert.Equal(1, r1.PendingItems);
        Assert.Null(ImageManifest.TryRead(Cfg.ImageDirOf(5), 5));         // chưa xong → CHƯA có manifest

        _fetch.Results[Id(2)] = ImageFetchResult.Ok(Png());
        var r2 = await NewService(QueuePath).RunImagesAsync(_fetch, 30_000, CancellationToken.None);   // lượt sau, app mở lại
        Assert.Equal(1, r2.ItemsDone);
        Assert.Equal([Id(1), Id(2), Id(2)], _fetch.Calls);                // Id(1) chỉ tải một lần
        Assert.Equal(2, ImageManifest.TryRead(Cfg.ImageDirOf(5), 5)!.Images.Count);
    }

    [Fact]
    public async Task LuotAnh_HetGio_DungTruocViecKe_ViecConLai_NamTrongHang()
    {
        var svc = NewService();
        for (var i = 1; i <= 3; i++)
        {
            svc.Enqueue(SpJson(200 + i, [Id(i)]));
            _fetch.Results[Id(i)] = ImageFetchResult.Ok(Jpeg(10, 10, (byte)i));
        }
        var round = await svc.RunImagesAsync(_fetch, 500, CancellationToken.None);   // ngân sách < MinStepMs (1 s) → không bắt đầu ảnh nào
        Assert.Equal(MediaRound.StopDeadline, round.StoppedBy);
        Assert.Empty(_fetch.Calls);
        Assert.Equal(3, svc.PendingImageItems);
    }

    [Fact]
    public async Task LuotAnh_BoTaiKhongNgheToken_VanBiCatDungHanChotCung()
    {
        var svc = NewService(grace: TimeSpan.FromMilliseconds(150));
        svc.Enqueue(SpJson(300, [Id(1)]));
        _fetch.Gate = (_, _) => new TaskCompletionSource().Task;             // RPC treo thật, bỏ qua token
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var round = await svc.RunImagesAsync(_fetch, 1_100, CancellationToken.None);
        sw.Stop();
        Assert.Equal(MediaRound.StopDeadline, round.StoppedBy);
        Assert.True(sw.ElapsedMilliseconds < 4_000, $"{sw.ElapsedMilliseconds} ms");
        Assert.Equal(1, svc.PendingImageItems);                              // việc dở giữ lại
        // Việc không bị khoá mãi: lượt sau làm được.
        _fetch.Gate = null;
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        Assert.Equal(1, (await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None)).ItemsDone);
    }

    [Fact]
    public async Task LuotAnh_HuyCuaJob_Nem_ViecKhongBiKhoa()
    {
        var svc = NewService();
        svc.Enqueue(SpJson(301, [Id(1)]));
        using var cts = new CancellationTokenSource();
        _fetch.Gate = (_, ct) => { cts.Cancel(); return Task.Delay(Timeout.Infinite, ct); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.RunImagesAsync(_fetch, 30_000, cts.Token));
        _fetch.Gate = null;
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        Assert.Equal(1, (await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None)).ItemsDone);
    }

    [Fact]
    public async Task LuotAnh_CdnLoiLienTiep_DungLuot_NhungKhongNem()
    {
        var svc = NewService();
        for (var i = 1; i <= 3; i++) svc.Enqueue(SpJson(400 + i, [Id(i * 3), Id(i * 3 + 1), Id(i * 3 + 2)]));   // 9 ảnh, CDN chặn hết
        var round = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Equal(MediaRound.StopCdn, round.StoppedBy);
        Assert.Equal(HarvestImageSaver.TempBreaker, _fetch.Calls.Count);
        Assert.Equal(3, svc.PendingImageItems);
        Assert.Contains("CDN lỗi liên tiếp", round.LogLine());
    }

    [Fact]
    public async Task LuotAnh_LoiGhiFile_DungLuot_GhiLoi_ViecConTrongHang()
    {
        var svc = NewService();
        Directory.CreateDirectory(Cfg.ImagesDir);
        File.WriteAllText(Cfg.ImageDirOf(500), "file chặn thư mục");
        svc.Enqueue(SpJson(500, [Id(1)]));
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        var round = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Equal(MediaRound.StopError, round.StoppedBy);
        Assert.Equal(1, svc.PendingImageItems);
        Assert.NotNull(svc.Progress.Snapshot().LastError);
        Assert.Contains("lỗi ghi ảnh", round.LogLine());
    }

    // ── Ổ đầy ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OĐầy_NgungTai_CanhBaoMotLan_VanNhanViec_CoChoLaiThiTaiTiep()
    {
        _disk.Free = 2 * OneGb;                                              // dưới ngưỡng 5 GB
        var svc = NewService(QueuePath);
        Assert.True(svc.Enqueue(SpJson(600, [Id(1)])));                      // việc cào / xếp việc không bị ổ đầy chặn
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));

        var r1 = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Equal(MediaRound.StopLowDisk, r1.StoppedBy);
        Assert.True(r1.LowDiskChanged);
        Assert.Contains("còn 2,0 GB", r1.LowDiskMessage);
        Assert.StartsWith("⚠ Ổ chứa", r1.LogLine());
        Assert.Empty(_fetch.Calls);
        Assert.Contains("dưới 5,0 GB", svc.Progress.Snapshot().LowDiskMessage);
        await svc.VideoWorkerTask;
        Assert.True(File.Exists(Cfg.VideoNoneOf(600)));                      // GĐ8.4 việc 6: việc chỉ-ghi-file chạy được kể cả khi ổ đầy

        var r2 = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);   // lượt sau, vẫn đầy: không cảnh báo lần hai
        Assert.Equal(MediaRound.StopLowDisk, r2.StoppedBy);
        Assert.False(r2.LowDiskChanged);
        Assert.Null(r2.LogLine());
        Assert.Empty(_fetch.Calls);
        Assert.Equal(1, svc.PendingImageItems);

        _disk.Free = 50 * OneGb;                                             // dọn ổ
        var r3 = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Equal(1, r3.ItemsDone);
        await svc.VideoWorkerTask;                                           // SP không video chỉ còn việc ghi `.none.json` (không gọi mạng): worker đã làm xong dù ổ đầy, đừng để nó dở tay lúc đọc
        Assert.Null(svc.Progress.Snapshot().LowDiskMessage);                 // cảnh báo tự tắt
        Assert.True(File.Exists(Cfg.VideoNoneOf(600)));                      // GĐ8.4 việc 6: ghi `.none.json` KHÔNG bị ổ đầy chặn (vài trăm byte)
    }

    [Fact]
    public async Task OĐầy_VideoCungNgung_KhongGoiMang_ConLaiTaiKhiCoCho()
    {
        _disk.Free = OneGb;
        var calls = 0;
        _http = _ => { calls++; return Task.FromResult(Mp4Response()); };
        var svc = NewService();
        svc.Enqueue(SpJson(601, [], videoUrls: [VideoUrl], duration: 30));
        await svc.VideoWorkerTask;
        Assert.Equal(0, calls);
        Assert.Equal(1, svc.PendingVideoItems);
        Assert.NotNull(svc.Progress.Snapshot().LowDiskMessage);
        Assert.Contains(_log, l => l.StartsWith("⚠ Ổ chứa", StringComparison.Ordinal));

        _disk.Free = 40 * OneGb;
        svc.EnsureVideoWorker();
        await Until(() => svc.Progress.Snapshot().Videos == 1);
        Assert.Equal(1, calls);
        Assert.Null(svc.Progress.Snapshot().LowDiskMessage);
    }

    // ── Video nền ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task VideoNen_TaiVeOngay_KhongCanLuotAnh_VietMp4VaJson_RoiRoiHang()
    {
        _http = _ => Task.FromResult(Mp4Response(4096));
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(700, [], videoUrls: [VideoUrl], duration: 35));   // không có ảnh → chỉ video
        await Until(() => svc.Progress.Snapshot().Videos == 1);
        await svc.VideoWorkerTask;
        Assert.True(File.Exists(Cfg.VideoFileOf(700)));
        var meta = VideoMeta.TryRead(Cfg.VideoMetaOf(700), 700)!;
        Assert.True(meta.WithinShopeeLimits);
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.Equal(0, svc.Progress.Snapshot().VideosOutOfLimits);
        Assert.Empty(System.Text.Json.JsonDocument.Parse(File.ReadAllText(QueuePath)).RootElement.GetProperty("jobs").EnumerateArray().ToList());
    }

    [Fact]
    public async Task VideoNen_NgoaiGioiHan_DemRieng()
    {
        _http = _ => Task.FromResult(Mp4Response(4096));
        var svc = NewService();
        svc.Enqueue(SpJson(701, [], videoUrls: [VideoUrl], duration: 5));
        await Until(() => svc.Progress.Snapshot().Videos == 1);
        Assert.Equal(1, svc.Progress.Snapshot().VideosOutOfLimits);
        Assert.Contains("ngoài giới hạn Shopee", svc.Progress.Snapshot().Line());
        Assert.Contains(_log, l => l.Contains("ngoài giới hạn Shopee") && l.Contains("701"));
    }

    private const string GoodUrl = "https://mms.vod.susercontent.com/api/v4/1/mms/good-";

    /// <summary>Video hỏng tạm dai dẳng khi CDN vẫn trả được video KHÁC: mỗi lần hỏng tính một lần thử, đủ 5 lần thì bỏ + tính lỗi; mỗi lần hỏng nghỉ lùi
    /// (việc chưa hỏng lần nào đi trước nên không bị chặn đầu hàng).</summary>
    [Fact]
    public async Task VideoNen_LoiTamLienTiep_KhiCdnVanTraVideoKhac_NamLanThiBoViec_TinhLoi()
    {
        var badCalls = 0;
        _http = r =>
        {
            if (r.RequestUri!.ToString().StartsWith(GoodUrl, StringComparison.Ordinal)) return Task.FromResult(Mp4Response());
            badCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        };
        var svc = NewService();
        svc.Enqueue(SpJson(702, [], videoUrls: [VideoUrl], duration: 30));
        await svc.VideoWorkerTask;                                           // lần hỏng đầu (chưa có video nào tải được trước đó → KHÔNG tính lần thử)
        var rounds = 0;
        while (svc.Progress.Snapshot().VideosFailed == 0 && rounds < 12)
        {
            rounds++;
            _now = _now.AddMinutes(31);                                      // qua mốc nghỉ lùi (tối đa 30 phút)
            svc.Enqueue(SpJson(7000 + rounds, [], videoUrls: [GoodUrl + rounds + ".mp4"], duration: 30));
            await Until(() => svc.Progress.Snapshot().Videos == rounds);
            await svc.VideoWorkerTask;
        }
        // Mỗi lượt có video khác tải được ngay trước đó → lần hỏng của 702 tính một lần thử; đủ 5 lần thì bỏ.
        Assert.Equal(HarvestMediaService.MaxVideoAttempts, rounds);
        Assert.Equal((rounds + 1) * HarvestVideoSaver.TriesPerUrl, badCalls);
        Assert.Equal(1, svc.Progress.Snapshot().VideosFailed);
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.Contains(_log, l => l.StartsWith("⚠ Video SP 702: bỏ", StringComparison.Ordinal));
    }

    /// <summary>CDN video chặn / mất mạng cả loạt (không video nào tải được): KHÔNG video nào mất lần thử — giữ nguyên hàng đợi, thử lại chậm (nghỉ lùi, tối
    /// đa 30 phút) để khi CDN sống lại thì tải tiếp, không bỏ oan cả mẻ video.</summary>
    [Fact]
    public async Task VideoNen_CdnChetCaLoat_KhongBoViecNao_ThuLaiChamKhiCdnSongLaiThiTai()
    {
        var calls = 0;
        var alive = false;
        _http = _ =>
        {
            calls++;
            return Task.FromResult(alive ? Mp4Response() : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        };
        var svc = NewService();
        svc.Enqueue(SpJson(710, [], videoUrls: [VideoUrl], duration: 30));
        svc.Enqueue(SpJson(711, [], videoUrls: [VideoUrl + "?b"], duration: 30));
        await svc.VideoWorkerTask;
        var first = calls;
        Assert.Equal(2 * HarvestVideoSaver.TriesPerUrl, first);                // mỗi video thử đủ số lần trong lượt đầu
        svc.EnsureVideoWorker();
        Assert.Equal(first, calls);                                          // còn nghỉ lùi → chưa gọi lại

        for (var round = 0; round < 10; round++)
        {
            _now = _now.AddMinutes(31);
            svc.EnsureVideoWorker();
            await svc.VideoWorkerTask;
        }
        Assert.Equal(2, svc.PendingVideoItems);                              // 10 lượt hỏng liên tiếp mà vẫn giữ cả hai
        Assert.Equal(0, svc.Progress.Snapshot().VideosFailed);

        alive = true;
        _now = _now.AddMinutes(31);
        svc.EnsureVideoWorker();
        await Until(() => svc.Progress.Snapshot().Videos == 2);
        Assert.Equal(0, svc.PendingVideoItems);
    }

    /// <summary>Ảnh: CDN chết cả loạt thì không ảnh nào mất lần thử, dù qua nhiều lượt (cùng nguyên tắc với video).</summary>
    [Fact]
    public async Task LuotAnh_CdnChetNhieuLuot_KhongBoAnh_CdnSongLaiThiXong()
    {
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(720, [Id(1), Id(2)]));
        for (var round = 0; round < 8; round++)
            await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);   // CDN chặn hết
        Assert.Equal(1, svc.PendingImageItems);
        Assert.Null(ImageManifest.TryRead(Cfg.ImageDirOf(720), 720));
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = ImageFetchResult.Ok(Png());
        Assert.Equal(1, (await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None)).ItemsDone);
        Assert.Equal(2, ImageManifest.TryRead(Cfg.ImageDirOf(720), 720)!.Images.Count);
        Assert.Empty(ImageManifest.TryRead(Cfg.ImageDirOf(720), 720)!.Skipped);
    }

    [Fact]
    public async Task VideoNen_Link404_BoViecNgay_TinhLoi()
    {
        var svc = NewService();
        svc.Enqueue(SpJson(703, [], videoUrls: [VideoUrl], duration: 30));   // _http mặc định = 404
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.False(File.Exists(Cfg.VideoMetaOf(703)));
    }

    [Fact]
    public async Task VideoNen_Dung_HuyTaiDo_ViecConNguyenTrongHang()
    {
        var started = new TaskCompletionSource();
        _http = async _ =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite);                              // treo tới khi bị huỷ (HttpClient huỷ qua token của request)
            return Mp4Response();
        };
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(704, [], videoUrls: [VideoUrl], duration: 30));
        await started.Task;
        await svc.StopVideoWorkerAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, svc.PendingVideoItems);
        Assert.Equal(0, svc.Progress.Snapshot().VideosFailed);              // Dừng ≠ lỗi
        Assert.Equal(1, NewService(QueuePath).PendingVideoItems);            // mở lại app: còn nguyên
    }

    [Fact]
    public async Task VideoVaAnh_ChayDocLap_ViecChiRoiHangKhiCaHaiXong()
    {
        _http = _ => Task.FromResult(Mp4Response());
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(705, [Id(1)], videoUrls: [VideoUrl], duration: 30));
        await Until(() => svc.Progress.Snapshot().Videos == 1);
        await svc.VideoWorkerTask;
        Assert.Equal(1, svc.PendingImageItems);                              // ảnh chưa chạy → việc còn trong hàng
        Assert.Equal(0, svc.PendingVideoItems);
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Equal(0, svc.PendingImageItems);
        Assert.Empty(System.Text.Json.JsonDocument.Parse(File.ReadAllText(QueuePath)).RootElement.GetProperty("jobs").EnumerateArray().ToList());
    }

    [Fact]
    public void HangDoiHong_DoiTenGiuLai_BatDauTrong_GhiLog_KhongBiGhiDe()
    {
        File.WriteAllText(QueuePath, "{ hỏng");
        var svc = NewService(QueuePath);
        Assert.Equal(0, svc.PendingImageItems);
        Assert.Contains(_log, l => l.Contains("hàng đợi ảnh / video hỏng") && l.Contains("media-queue.json.bad-"));

        var bad = Assert.Single(Directory.GetFiles(_root, "media-queue.json.bad-*"));
        Assert.Matches(@"media-queue\.json\.bad-\d{14}$", bad);
        Assert.Equal("{ hỏng", File.ReadAllText(bad));                       // bản hỏng còn nguyên để người dùng cứu

        Assert.True(svc.Enqueue(SpJson(5, [Id(1)])));                         // lần Save kế tiếp ghi file MỚI, không đè bản hỏng
        Assert.Equal("{ hỏng", File.ReadAllText(bad));
        Assert.Equal(1, NewService(QueuePath).PendingImageItems);
    }

    [Fact]
    public void HangDoiHongHaiLanCungGiay_KhongDeBanBadCu()
    {
        File.WriteAllText(QueuePath, "{ hỏng 1");
        NewService(QueuePath);
        File.WriteAllText(QueuePath, "{ hỏng 2");
        NewService(QueuePath);                                                // _now cố định → cùng nhãn thời gian
        var contents = Directory.GetFiles(_root, "media-queue.json.bad-*").Select(File.ReadAllText).Order().ToList();
        Assert.Equal(["{ hỏng 1", "{ hỏng 2"], contents);
    }

    [Fact]
    public void HangDoiKhongPhaiHangDoi_CungDoiTenGiuLai()
    {
        File.WriteAllText(QueuePath, "null");
        NewService(QueuePath);
        Assert.Single(Directory.GetFiles(_root, "media-queue.json.bad-*"));
        Assert.False(File.Exists(QueuePath));
    }

    [Fact]
    public async Task HangDoiBiKhoaTam_ThuLaiVaiLanNganRoiDocDuoc_KhongMatHang()
    {
        var first = NewService(QueuePath);
        Assert.True(first.Enqueue(SpJson(6, [Id(1), Id(2)])));
        first.Dispose();

        var holder = new FileStream(QueuePath, FileMode.Open, FileAccess.Read, FileShare.None);   // diệt virus / bản khác đang giữ file
        var release = Task.Run(async () => { await Task.Delay(200); holder.Dispose(); });
        var again = NewService(QueuePath);
        await release;

        Assert.Equal(1, again.PendingImageItems);                             // đọc được sau khi nhả khoá — KHÔNG coi là hỏng
        Assert.Empty(Directory.GetFiles(_root, "media-queue.json.bad-*"));
    }

    [Fact]
    public async Task HangDoiKhoaLauLucMoApp_KhongGhiDe_NhaKhoaThiGopVoiHangCu_KhongMatViec()
    {
        var first = NewService(QueuePath);
        first.Enqueue(SpJson(6, [Id(1)]));
        first.Enqueue(SpJson(7, [Id(2)]));
        first.Dispose();

        HarvestMediaService svc;
        var holder = new FileStream(QueuePath, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            svc = NewService(QueuePath);                                      // không đọc được, cũng không đổi tên được (đang bị giữ)
            Assert.Equal(0, svc.PendingImageItems);
            Assert.Contains(_log, l => l.Contains("không đọc được file") && l.Contains("không đổi tên giữ lại được"));
            Assert.Contains("chưa ghi file hàng đợi", svc.Progress.Snapshot().LastError ?? "");
            Assert.Empty(Directory.GetFiles(_root, "media-queue.json.bad-*"));

            _log.Clear();
            Assert.True(svc.Enqueue(SpJson(7, [Id(2), Id(3)])));              // SP 7 cào lại có thêm ảnh: việc MỚI nằm trong RAM
            Assert.Equal(1, svc.PendingImageItems);
            Assert.DoesNotContain(_log, l => l.Contains("không đọc được file"));   // vẫn khoá: không lặp log mỗi lần Enqueue
        }
        finally { holder.Dispose(); }

        Assert.True(svc.Enqueue(SpJson(9, [Id(4)])));                         // hết khoá: lần Enqueue kế tiếp nạp lại + gộp rồi mới ghi
        Assert.Equal(3, svc.PendingImageItems);                               // 6 (cũ, trên ổ) + 7 (bản MỚI trong RAM, không trùng bản cũ) + 9
        Assert.Contains(_log, l => l.Contains("đã đọc lại được hàng đợi"));
        var onDisk = System.Text.Json.JsonDocument.Parse(File.ReadAllText(QueuePath)).RootElement.GetProperty("jobs").EnumerateArray()
            .Select(j => j.GetProperty("plan").GetProperty("itemId").GetInt64()).Order().ToList();
        Assert.Equal([6L, 7L, 9L], onDisk);

        for (var i = 1; i <= 4; i++) _fetch.Results[Id(i)] = ImageFetchResult.Ok(Jpeg(10, 10, (byte)i));
        var round = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Equal(3, round.ItemsDone);
        Assert.Equal(0, svc.PendingImageItems);
        Assert.Single(ImageManifest.TryRead(Cfg.ImageDirOf(6), 6)!.Images);   // việc cũ trên ổ được làm thật
        Assert.Equal(2, ImageManifest.TryRead(Cfg.ImageDirOf(7), 7)!.Images.Count);   // bản mới của SP 7 thắng bản cũ
    }

    [Fact]
    public void HangDayMaxJobs_NapLaiQuaTran_GhiLogVaChiNhanMaxJobs()
    {
        var jobs = Enumerable.Range(1, HarvestMediaService.MaxJobs + 3)
            .Select(i => MediaJob.From(new HarvestMediaPlan(i, [new ImageSlot(ImageSlot.KindProduct, 1, Id(1))], [], null, null), Clock, imagesDone: false, videoDone: true))
            .ToList();
        File.WriteAllText(QueuePath, System.Text.Json.JsonSerializer.Serialize(new MediaQueueFile { Jobs = jobs }, LocalMediaIo.CompactJsonOptions));

        var svc = NewService(QueuePath);

        Assert.Equal(HarvestMediaService.MaxJobs, svc.PendingImageItems);
        Assert.Contains(_log, l => l.Contains($"hàng đợi có {HarvestMediaService.MaxJobs + 3} việc") && l.Contains("3 SP cuối bị bỏ"));
    }

    [Fact]
    public void HangDayMaxJobs_SpMoiBiTuChoi_GhiLogVaLoi()
    {
        var svc = NewService();
        for (var i = 1; i <= HarvestMediaService.MaxJobs; i++) Assert.True(svc.Enqueue(SpJson(i, [Id(1)])));
        _log.Clear();

        Assert.False(svc.Enqueue(SpJson(HarvestMediaService.MaxJobs + 1, [Id(1)])));

        Assert.Contains(_log, l => l.Contains("đầy") && l.Contains((HarvestMediaService.MaxJobs + 1).ToString()));
        Assert.Contains("đầy", svc.Progress.Snapshot().LastError ?? "");
    }

    [Fact]
    public async Task CaoLaiDoiAnhLucViecDangChay_BoLanNay_GhiLog_CungNoiDungThiImLang()
    {
        var svc = NewService(QueuePath);
        var oldJson = SpJson(8, [Id(1)]);
        var newJson = SpJson(8, [Id(1), Id(2)]);
        Assert.True(svc.Enqueue(oldJson));
        bool? duringRun = null, sameDuringRun = null;
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        _fetch.OnFetch = _ =>
        {
            duringRun = svc.Enqueue(newJson);                                 // việc cũ đang được nhận (claimed)
            _log.Clear();
            sameDuringRun = svc.Enqueue(oldJson);                             // y hệt việc đang chạy: không phải "rơi việc"
        };

        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);

        Assert.False(duringRun);
        Assert.False(sameDuringRun);
        Assert.DoesNotContain(_log, l => l.Contains("đang chạy"));
    }

    [Fact]
    public async Task CaoLaiDoiAnhLucViecDangChay_GhiLogViecBiBo()
    {
        var svc = NewService();
        Assert.True(svc.Enqueue(SpJson(9, [Id(1)])));
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        _fetch.OnFetch = _ => svc.Enqueue(SpJson(9, [Id(1), Id(2)]));
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Contains(_log, l => l.Contains("SP 9") && l.Contains("đang chạy"));
    }

    [Fact]
    public async Task ThuMucAnhCuaMotSpBiKhoa_GhiLoiRiengSp_ViecKhacTrongLuotVanChay()
    {
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(11, [Id(1)]));
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = ImageFetchResult.Ok(Jpeg(10, 10, 2));
        _fetch.Results[Id(3)] = ImageFetchResult.Ok(Jpeg(10, 10, 3));
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        var manifest = Path.Combine(Cfg.ImageDirOf(11), "manifest.json");
        Assert.True(File.Exists(manifest));

        Assert.True(svc.Enqueue(SpJson(11, [Id(2)])));                        // SP 11 đổi ảnh → phải dọn manifest cũ
        Assert.True(svc.Enqueue(SpJson(12, [Id(3)])));
        using (new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var round = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
            Assert.Equal(1, round.ItemsDone);                                  // SP 12 vẫn xong
            Assert.True(File.Exists(Path.Combine(Cfg.ImageDirOf(12), "manifest.json")));
            Assert.Contains(_log, l => l.Contains("SP 11") && l.Contains("manifest"));
            Assert.Contains("SP 11", svc.Progress.Snapshot().LastError ?? "");
        }
        Assert.Equal(1, svc.PendingImageItems);                                // SP 11 nằm lại hàng
        _now = _now.AddMinutes(3);                                             // qua nghỉ lùi (2 phút sau lần khoá đầu)
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);      // hết khoá → làm tiếp
        Assert.Equal(0, svc.PendingImageItems);
    }

    [Fact]
    public async Task SpCaoLaiCoVideoMoi_OConVideoCu_XepViecTaiLai_CungMaVideoThiKhong()
    {
        var oldMp4 = Mp4(2048);
        Directory.CreateDirectory(Cfg.VideosDir);
        File.WriteAllBytes(Cfg.VideoFileOf(10), oldMp4);
        var meta = new VideoMeta(VideoMeta.CurrentVersion, 10, Clock.UtcDateTime.ToString("o"), VideoUrl, "vn-cu", 35, oldMp4.Length,
            LocalMediaIo.Md5Hex(oldMp4), "video/mp4", true, null);
        File.WriteAllText(Cfg.VideoMetaOf(10), System.Text.Json.JsonSerializer.Serialize(meta, LocalMediaIo.JsonOptions));

        var svc = NewService(QueuePath);
        Assert.False(svc.Enqueue(SpJson(10, [], videoUrls: [VideoUrl], duration: 35, vid: "vn-cu")));   // cùng video: đã đủ
        Assert.Equal(0, svc.PendingVideoItems);

        var newMp4 = Mp4(4096);
        _http = _ => { var c = new ByteArrayContent(newMp4); c.Headers.ContentType = new MediaTypeHeaderValue("video/mp4"); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = c }); };
        Assert.True(svc.Enqueue(SpJson(10, [], videoUrls: [VideoUrl], duration: 35, vid: "vn-moi")));   // video đổi: phải tải lại
        await Until(() => svc.Progress.Snapshot().Videos == 1);
        await svc.VideoWorkerTask;

        Assert.Equal(newMp4, File.ReadAllBytes(Cfg.VideoFileOf(10)));
        Assert.Equal("vn-moi", VideoMeta.TryReadComplete(Cfg, 10, "vn-moi")!.ShopeeVideoId);
    }

    // ── Thư mục ảnh bị khoá lâu (GĐ8.2) ─────────────────────────────────────────────────────────────────────────────

    private List<int> BusyCountsOnDisk() =>
        [.. System.Text.Json.JsonDocument.Parse(File.ReadAllText(QueuePath)).RootElement.GetProperty("jobs").EnumerateArray()
            .Select(j => j.GetProperty("imageBusyCount").GetInt32())];

    /// <summary>Thư mục ảnh bị khoá vĩnh viễn: nghỉ lùi (lượt không tới hạn không thử lại), báo lần đầu + khi chạm ngưỡng chứ không mỗi khoảng nghỉ, số
    /// lần khoá lưu bền, KHÔNG bỏ việc; hết khoá thì làm tiếp và số đếm về 0.</summary>
    [Fact]
    public async Task ThuMucAnhKhoaMai_NghiLui_BaoLanDauVaKhiChamNguong_KhongBoViec_HetKhoaThiLamTiep()
    {
        var svc = NewService(QueuePath);
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = ImageFetchResult.Ok(Jpeg(10, 10, 2));
        svc.Enqueue(SpJson(13, [Id(1)]));
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        var manifest = Path.Combine(Cfg.ImageDirOf(13), "manifest.json");
        Assert.True(File.Exists(manifest));
        Assert.True(svc.Enqueue(SpJson(13, [Id(2)])));                        // đổi ảnh → phải dọn manifest cũ
        _fetch.Calls.Clear();
        _log.Clear();
        int Lines() => _log.Count(l => l.Contains("SP 13"));

        using (new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r1 = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
            Assert.Equal(1, Lines());                                         // lần đầu: báo
            Assert.Contains("SP 13", r1.LastError ?? "");
            Assert.Equal([1], BusyCountsOnDisk());

            var r2 = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);   // chưa hết nghỉ lùi: không thử lại, không log
            Assert.Equal(1, Lines());
            Assert.Null(r2.LastError);
            Assert.Equal([1], BusyCountsOnDisk());

            for (var n = 2; n <= 8; n++)
            {
                _now = _now.AddMinutes(31);                                   // qua mọi mốc nghỉ lùi
                var r = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
                Assert.Equal([n], BusyCountsOnDisk());                        // số lần khoá lưu bền, tăng mỗi lượt thử thật
                if (n == HarvestMediaService.ImageBusyWarnAt)
                {
                    Assert.Equal(2, Lines());                                 // chạm ngưỡng: báo lần nữa, nói rõ số lần
                    Assert.Contains($"{n} lần liên tiếp", r.LastError ?? "");
                }
                else
                {
                    Assert.Null(r.LastError);                                 // giữa hai mốc: im lặng
                    Assert.Equal(n < HarvestMediaService.ImageBusyWarnAt ? 1 : 2, Lines());
                }
            }
            Assert.Equal(1, svc.PendingImageItems);                           // KHÔNG bỏ việc dù khoá kéo dài
            Assert.Empty(_fetch.Calls);
        }

        _now = _now.AddMinutes(31);
        var done = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);   // hết khoá → làm tiếp
        Assert.Equal(1, done.ItemsDone);
        Assert.Equal(0, svc.PendingImageItems);
        Assert.Equal(Id(2), ImageManifest.TryRead(Cfg.ImageDirOf(13), 13)!.Images.Single().ShopeeHash);
    }

    // ── Cặp video CŨ lỗi thời (GĐ8.2) ───────────────────────────────────────────────────────────────────────────────

    private const string HexVideoId = "0123456789abcdef0123456789abcdef";   // mã video dạng hex cũ: parser KHÔNG dựng được link từ nó

    /// <summary>Cặp video đã tải về từ trước (json + mp4) cho <paramref name="itemId"/>, mã video Shopee <paramref name="vid"/>.</summary>
    private void WriteOldPair(long itemId, string vid, bool withMp4 = true)
    {
        var mp4 = Mp4(2048);
        Directory.CreateDirectory(Cfg.VideosDir);
        if (withMp4) File.WriteAllBytes(Cfg.VideoFileOf(itemId), mp4);
        var meta = new VideoMeta(VideoMeta.CurrentVersion, itemId, Clock.UtcDateTime.ToString("o"), VideoUrl, vid, 35, mp4.Length,
            LocalMediaIo.Md5Hex(mp4), "video/mp4", true, null);
        File.WriteAllText(Cfg.VideoMetaOf(itemId), System.Text.Json.JsonSerializer.Serialize(meta, LocalMediaIo.JsonOptions));
    }

    /// <summary>JSON SP có video mà <c>video_id</c> chỉ là mã hex cũ, không link (parser: <c>VideoUrls</c> rỗng, <c>VideoId</c> = hex).</summary>
    private static string SpJsonHexVideo(long itemId, string hex = HexVideoId)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(SpJson(itemId, [], videoUrls: [VideoUrl], duration: 30))!;
        var video = root["data"]!["product_images"]!["video"]!.AsObject();
        video.Remove("vid");
        video.Remove("default_format");
        video["video_id"] = hex;
        return root.ToJsonString();
    }

    /// <summary>JSON SP có link video nhưng KHÔNG có mã video (không so được với cặp cũ).</summary>
    private static string SpJsonVideoWithoutId(long itemId)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(SpJson(itemId, [], videoUrls: [VideoUrl], duration: 30))!;
        var video = root["data"]!["product_images"]!["video"]!.AsObject();
        video.Remove("vid");
        video.Remove("video_id");
        return root.ToJsonString();
    }

    private bool PairExists(long itemId) => File.Exists(Cfg.VideoMetaOf(itemId)) || File.Exists(Cfg.VideoFileOf(itemId));

    /// <summary>Ca A: có cặp V1, cào lại thấy V2 mà MỌI link V2 hỏng vĩnh viễn (404 / host lạ) → bỏ video mới, cặp V1 phải gỡ — không thì app đăng SP
    /// đăng video cũ.</summary>
    [Theory]
    [InlineData(VideoUrl)]                                                    // CDN 404
    [InlineData("https://evil.example.com/v.mp4")]                            // host ngoài danh sách cho phép
    public async Task SpCaoLaiVideoMoiMaMoiLinkHong_CapVideoCuBiGo_TinhLoi(string url)
    {
        WriteOldPair(20, "vn-cu");
        var svc = NewService(QueuePath);                                      // _http mặc định = 404
        Assert.True(svc.Enqueue(SpJson(20, [], videoUrls: [url], duration: 30, vid: "vn-moi")));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;

        Assert.False(PairExists(20));                                         // json (thứ app đăng SP nhìn) lẫn mp4 đều mất
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.Contains(_log, l => l.Contains("SP 20") && l.Contains("đã gỡ video cũ"));
    }

    /// <summary>Cặp cũ còn nguyên trong lúc video mới còn đang thử; chỉ gỡ khi bỏ hẳn (hết 5 lần thử, lúc CDN video vẫn trả lời bình thường).</summary>
    [Fact]
    public async Task SpCaoLaiVideoMoi_HongTamHetLuotThu_CapCuConDenKhiBoHan_RoiBiGo()
    {
        WriteOldPair(21, "vn-cu");
        _http = r => Task.FromResult(r.RequestUri!.ToString().StartsWith(GoodUrl, StringComparison.Ordinal)
            ? Mp4Response() : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var svc = NewService();
        svc.Enqueue(SpJson(21, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-moi"));
        await svc.VideoWorkerTask;
        Assert.True(File.Exists(Cfg.VideoMetaOf(21)));                        // mới hỏng tạm một lần: cặp cũ còn

        var rounds = 0;
        while (svc.Progress.Snapshot().VideosFailed == 0 && rounds < 12)
        {
            rounds++;
            _now = _now.AddMinutes(31);
            svc.Enqueue(SpJson(7100 + rounds, [], videoUrls: [GoodUrl + rounds + ".mp4"], duration: 30));
            await Until(() => svc.Progress.Snapshot().Videos == rounds);
            await svc.VideoWorkerTask;
            if (svc.Progress.Snapshot().VideosFailed == 0) Assert.True(File.Exists(Cfg.VideoMetaOf(21)));
        }

        Assert.Equal(HarvestMediaService.MaxVideoAttempts, rounds);
        Assert.False(PairExists(21));
        Assert.Equal(0, svc.PendingVideoItems);
    }

    /// <summary>json cũ đang bị giữ (không gỡ được): chưa tính là xong, KHÔNG tải lại link hỏng, hết khoá + hết nghỉ lùi thì gỡ tiếp rồi mới tính lỗi.</summary>
    [Fact]
    public async Task BoVideoMoiNhungJsonCuBiKhoa_LoiTam_ThuLaiGoKhongTaiLai_HetKhoaThiGo()
    {
        WriteOldPair(22, "vn-cu");
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)); };
        var svc = NewService(QueuePath);
        var holder = new FileStream(Cfg.VideoMetaOf(22), FileMode.Open, FileAccess.Read, FileShare.Read);   // app khác đang mở json cũ
        try
        {
            svc.Enqueue(SpJson(22, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-moi"));
            await Until(() => _log.Any(l => l.Contains("chưa gỡ được video cũ")));
            await svc.VideoWorkerTask;
            Assert.Equal(1, requests);
            Assert.True(File.Exists(Cfg.VideoMetaOf(22)));                    // cặp cũ còn nguyên
            Assert.Equal(1, svc.PendingVideoItems);                           // việc nằm lại: chưa xong
            Assert.Equal(0, svc.Progress.Snapshot().VideosFailed);
            Assert.Contains("chưa gỡ được video cũ", svc.Progress.Snapshot().LastError ?? "");

            _now = _now.AddMinutes(3);                                        // qua nghỉ lùi, json VẪN bị khoá
            svc.EnsureVideoWorker();
            await svc.VideoWorkerTask;
            Assert.True(File.Exists(Cfg.VideoMetaOf(22)));
            Assert.Equal(1, svc.PendingVideoItems);
        }
        finally { holder.Dispose(); }

        _now = _now.AddMinutes(30);
        svc.EnsureVideoWorker();
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        Assert.False(PairExists(22));
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.Equal(1, requests);                                            // đã quyết bỏ: gỡ tiếp chứ KHÔNG tải lại link hỏng
        Assert.Equal(0, NewService(QueuePath).PendingVideoItems);
    }

    /// <summary>Ca B: video mới chỉ có mã hex cũ (không dựng được link) mà cặp V1 còn → phải gỡ, không để app đăng SP đăng video cũ.</summary>
    [Fact]
    public async Task SpCaoLaiVideoMoiChiCoMaHexKhongLink_CapVideoCuBiGo()
    {
        WriteOldPair(23, "fedcba9876543210fedcba9876543210");                   // cặp cũ cũng mã hex (cùng loại) → hex mới KHÁC là video đã đổi
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(Mp4Response()); };
        var svc = NewService();
        Assert.Empty(HarvestMediaPlan.FromJson(SpJsonHexVideo(23))!.VideoUrls);   // đúng ca: không có link

        Assert.True(svc.Enqueue(SpJsonHexVideo(23)));                         // trước đây: "không link = xong ngay", cặp cũ nằm lại
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;

        Assert.False(PairExists(23));
        Assert.Equal(0, requests);
        Assert.Equal(0, svc.PendingVideoItems);
    }

    /// <summary>SP không còn video nào (gỡ video) → dữ liệu Hub nói vậy → gỡ cặp cũ; đây KHÔNG phải lỗi tải (không tính video hỏng, không gọi mạng).</summary>
    [Fact]
    public async Task SpGoVideo_CapVideoCuBiGo_KhongTinhLoi_KhongGoiMang()
    {
        WriteOldPair(24, "vn-cu");
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(Mp4Response()); };
        var svc = NewService(QueuePath);

        Assert.True(svc.Enqueue(SpJson(24, [Id(1)], videoUrls: null)));       // có ảnh SP + "video": null → chắc chắn không có video; việc video chỉ là dọn cặp cũ
        await Until(() => !PairExists(24));
        await svc.VideoWorkerTask;

        Assert.Equal(0, svc.PendingVideoItems);
        Assert.Equal(0, svc.Progress.Snapshot().VideosFailed);
        Assert.Equal(0, requests);
        Assert.Contains(_log, l => l.Contains("SP 24") && l.Contains("SP không còn video"));
        Assert.True(File.Exists(Cfg.VideoNoneOf(24)));                        // và đánh dấu không-có-video SAU khi gỡ cặp (việc 9)

        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.Empty(System.Text.Json.JsonDocument.Parse(File.ReadAllText(QueuePath)).RootElement.GetProperty("jobs").EnumerateArray().ToList());

        Assert.False(svc.Enqueue(SpJson(24, [Id(1)], videoUrls: null)));      // dọn xong, ảnh đủ, đã có `.none.json`: không còn gì để xếp
    }

    /// <summary>Cùng mã video (hoặc không so được) → KHÔNG động tới cặp ĐỦ trên ổ, dù video mới không tải được / không có link. Cặp không đủ (json còn, mp4 mất) thì json là mồ côi → gỡ (GĐ8.4 việc 4).</summary>
    [Fact]
    public async Task CungMaVideoHoacKhongCoMa_CapCuKhongBiDongToi()
    {
        // (1) cùng mã hex, không link, cặp đủ → xong ngay, không việc.
        WriteOldPair(25, HexVideoId);
        var svc = NewService();
        Assert.False(svc.Enqueue(SpJsonHexVideo(25)));
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.True(File.Exists(Cfg.VideoMetaOf(25)));
        Assert.True(File.Exists(Cfg.VideoFileOf(25)));

        // (2) cùng mã, thiếu mp4 (cặp chưa đủ), mọi link 404 → bỏ video. GĐ8.4 việc 4: json còn mà mp4 mất là json MỒ CÔI (app đăng SP thấy json sẽ tin có video) → gỡ json, ghi none.
        WriteOldPair(26, "vn-giong", withMp4: false);
        Assert.True(svc.Enqueue(SpJson(26, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-giong")));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        Assert.False(File.Exists(Cfg.VideoMetaOf(26)));
        Assert.True(File.Exists(Cfg.VideoNoneOf(26)));

        // (3) plan có link nhưng không có mã video → không so được; cặp đủ thì coi là đã có (hành vi cũ), cặp nguyên.
        WriteOldPair(27, "vn-cu");
        Assert.False(svc.Enqueue(SpJsonVideoWithoutId(27)));
        Assert.True(File.Exists(Cfg.VideoMetaOf(27)));
        Assert.True(File.Exists(Cfg.VideoFileOf(27)));

        // (4) plan có link, không mã, mọi link 404, cặp thiếu mp4 → bỏ video; không so được mã nên không gọi là "lỗi thời", nhưng json không có mp4 là mồ côi → gỡ + ghi none (việc 4).
        WriteOldPair(28, "vn-cu", withMp4: false);
        Assert.True(svc.Enqueue(SpJsonVideoWithoutId(28)));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 2);
        await svc.VideoWorkerTask;
        Assert.False(File.Exists(Cfg.VideoMetaOf(28)));
        Assert.True(File.Exists(Cfg.VideoNoneOf(28)));
        Assert.Equal(0, svc.PendingVideoItems);
    }

    // ── GĐ8.3 ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static System.Text.Json.JsonElement JobOnDisk(string queuePath, long itemId) =>
        System.Text.Json.JsonDocument.Parse(File.ReadAllText(queuePath)).RootElement.GetProperty("jobs").EnumerateArray()
            .First(j => j.GetProperty("plan").GetProperty("itemId").GetInt64() == itemId).Clone();

    private System.Text.Json.Nodes.JsonObject NoneJson(long itemId) =>
        System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Cfg.VideoNoneOf(itemId)))!.AsObject();

    /// <summary>Việc 1: <c>Gone</c> không gọi mạng (SP chỉ có mã hex không link) KHÔNG phải bằng chứng "CDN khoẻ". CDN chặn cả loạt (403) + một SP hex-không-link
    /// bị bỏ giữa chừng → video khác vẫn không được tính lần thử (không thì bị bỏ oan khi CDN chỉ đang chặn).</summary>
    [Fact]
    public async Task VideoNen_CdnChanCaLoat_MotSpHexKhongLinkBiBo_VideoKhacKhongBiTinhLanThu()
    {
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)); };
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(730, [], videoUrls: [VideoUrl], duration: 30));
        await svc.VideoWorkerTask;                                           // 403 cả ba lần → lỗi tạm lần 1
        Assert.Equal(HarvestVideoSaver.TriesPerUrl, requests);

        svc.Enqueue(SpJsonHexVideo(731));                                    // Gone KHÔNG gọi mạng → bỏ video (không link)
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        Assert.Equal(HarvestVideoSaver.TriesPerUrl, requests);

        _now = _now.AddMinutes(3);                                           // qua nghỉ lùi 2 phút, vẫn trong cửa sổ 30 phút kể từ lúc 731 bị bỏ
        svc.EnsureVideoWorker();
        await svc.VideoWorkerTask;
        Assert.Equal(2 * HarvestVideoSaver.TriesPerUrl, requests);           // 730 thử lại, CDN vẫn chặn

        var job = JobOnDisk(QueuePath, 730);
        Assert.Equal(2, job.GetProperty("videoFailures").GetInt32());
        Assert.Equal(0, job.GetProperty("videoAttempts").GetInt32());        // CDN chưa trả lời bình thường lần nào → không tính lần thử
        Assert.Equal(1, svc.PendingVideoItems);
    }

    /// <summary>Việc 2: việc RAM của SP đã xong + bị Prune lúc hàng đợi trên ổ chưa nạp được → nạp muộn KHÔNG được làm sống lại việc cũ của SP đó.</summary>
    [Fact]
    public async Task HangDoiKhoaLauLucMoApp_ViecRamDaXongVaBiPrune_NapMuonKhongLamSongLaiViecCuTrenO()
    {
        var first = NewService(QueuePath);
        first.Enqueue(SpJson(40, [Id(1)]));                                   // việc CŨ của SP 40 (ảnh Id(1)) nằm trên ổ
        await first.VideoWorkerTask;
        first.Dispose();

        HarvestMediaService svc;
        var holder = new FileStream(QueuePath, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            svc = NewService(QueuePath);                                      // không đọc được, không đổi tên được → chờ nạp
            Assert.True(svc.Enqueue(SpJson(40, [Id(2)])));                    // SP 40 cào lại có ảnh MỚI
            _fetch.Results[Id(2)] = ImageFetchResult.Ok(Jpeg(10, 10, 2));
            var round = await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
            Assert.Equal(1, round.ItemsDone);                                 // xong → Prune: không còn trong _jobs
            Assert.Equal(0, svc.PendingImageItems);
        }
        finally { holder.Dispose(); }

        // Worker video của SP 40 (SP không video: chỉ ghi `.none.json`) có thể còn dở tay — đợi nó xong hẳn rồi mới Enqueue(41), không thì lần nạp muộn + gộp chạy chen với
        // worker (kết quả phụ thuộc ai tới trước).
        await svc.VideoWorkerTask;
        _fetch.Results[Id(3)] = ImageFetchResult.Ok(Jpeg(10, 10, 3));
        Assert.True(svc.Enqueue(SpJson(41, [Id(3)])));                        // hết khoá: lần Enqueue này nạp muộn + gộp
        Assert.Equal(1, svc.PendingImageItems);                               // chỉ SP 41; việc cũ của SP 40 KHÔNG sống lại
        _fetch.Calls.Clear();
        await svc.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.DoesNotContain(Id(1), _fetch.Calls);                           // không tải ảnh bản cũ đè bản mới
        Assert.Equal(Id(2), ImageManifest.TryRead(Cfg.ImageDirOf(40), 40)!.Images.Single().ShopeeHash);
    }

    /// <summary>Việc 3: JSON có item_id mà thiếu khối ảnh / video → "không biết", không phải "SP hết video": cặp tốt còn nguyên, không ghi <c>.none.json</c>.</summary>
    [Fact]
    public async Task SpCaoLaiJsonThieuKhoiAnhVideo_CapVideoTotVaOKhongBiDongToi_KhongGhiNone()
    {
        WriteOldPair(50, "vn-cu");
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(Mp4Response()); };
        var svc = NewService(QueuePath);

        Assert.False(svc.Enqueue("""{"data":{"item":{"item_id":50,"shop_id":7}}}"""));       // rút gọn: không ảnh, không video → không có việc nào
        Assert.True(svc.Enqueue("""{"data":{"item":{"item_id":50,"shop_id":7},"product_images":{"images":["vn-11134207-img0050"]}}}"""));   // có ảnh, thiếu khoá video
        await svc.VideoWorkerTask;

        Assert.True(File.Exists(Cfg.VideoMetaOf(50)));
        Assert.True(File.Exists(Cfg.VideoFileOf(50)));
        Assert.False(File.Exists(Cfg.VideoNoneOf(50)));
        Assert.Equal(0, requests);
        Assert.Equal(0, svc.PendingVideoItems);                               // phần video xong ngay: không gì để làm
    }

    /// <summary>Việc 4 (GĐ8.3, sửa GĐ8.4): lần cào thiếu <c>vid</c> thì mã rơi về đường dẫn <c>video_id</c>. Trước đây coi là khác loại → không so được; nay CÙNG KHOÁ video với
    /// <c>vid</c> trong json = cùng video: cặp đủ thì xong ngay (không việc nào, không tải lại, không gỡ, không none).</summary>
    [Fact]
    public void SpCaoLaiThieuVid_DuongDanCungKhoa_CungVideo_CapDuKhongDongToi()
    {
        WriteOldPair(51, "vn-11110105-vid0001");                              // SpJson dựng video_id = "api/v4/x/mms/<vid>.mp4"
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(Mp4Response()); };
        var svc = NewService(QueuePath);
        var json = System.Text.Json.Nodes.JsonNode.Parse(SpJson(51, [], videoUrls: [VideoUrl], duration: 30))!;
        json["data"]!["product_images"]!["video"]!.AsObject().Remove("vid");   // lần cào thiếu vid
        var plan = HarvestMediaPlan.FromJson(json.ToJsonString())!;
        Assert.True(plan.VideoId!.Contains('/'));                              // mã còn lại là đường dẫn

        Assert.False(svc.Enqueue(json.ToJsonString()));
        Assert.Equal(0, requests);
        Assert.True(File.Exists(Cfg.VideoMetaOf(51)));
        Assert.True(File.Exists(Cfg.VideoFileOf(51)));
        Assert.False(File.Exists(Cfg.VideoNoneOf(51)));
        Assert.Equal(0, svc.PendingVideoItems);
    }

    /// <summary>Lần cào thiếu <c>vid</c>, đường dẫn <c>video_id</c> có KHOÁ KHÁC json (video thật sự đổi) mà link hỏng → cặp cũ lỗi thời bị gỡ, ghi none (cdnGone).</summary>
    [Fact]
    public async Task SpCaoLaiThieuVid_DuongDanKhoaKhac_LinkHong_CapCuBiGo_GhiNone()
    {
        WriteOldPair(52, "vn-cu-khac");
        var svc = NewService(QueuePath);                                      // _http mặc định = 404
        var json = System.Text.Json.Nodes.JsonNode.Parse(SpJson(52, [], videoUrls: [VideoUrl], duration: 30))!;
        json["data"]!["product_images"]!["video"]!.AsObject().Remove("vid");
        Assert.True(svc.Enqueue(json.ToJsonString()));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;

        Assert.False(PairExists(52));
        Assert.Equal("cdnGone", (string?)NoneJson(52)["reasonCode"]);
    }

    /// <summary>Việc 6: nhiều Save đồng thời (mỗi Enqueue một Save + worker video) — file cuối phải là bản chụp MỚI NHẤT, và không Save nào hỏng vì tranh nhau ghi.</summary>
    [Fact]
    public async Task Save_DongThoi_BanChupCuKhongGhiDeBanMoi()
    {
        for (var round = 0; round < 3; round++)
        {
            var path = Path.Combine(_root, $"q{round}.json");
            var svc = NewService(path);
            const int n = 150;
            await Task.WhenAll(Enumerable.Range(1, n).Select(i => Task.Run(() => svc.Enqueue(SpJson(9000 + i, [Id(1)])))));
            await svc.VideoWorkerTask;
            await Task.Delay(200);                                            // worker cũ đã thoát còn đang Save lần cuối: đợi nó xong rồi mới đọc file
            var onDisk = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("jobs").GetArrayLength();
            Assert.Equal(n, svc.PendingImageItems);
            Assert.Equal(n, onDisk);                                          // bản chụp cũ ghi sau sẽ để lại < n
        }
        Assert.DoesNotContain(_log, l => l.Contains("không ghi được hàng đợi"));
    }

    /// <summary>Việc 7: đóng app mà hàng đợi trên ổ vẫn bị khoá → thử nạp lần cuối; vẫn không được thì log SỐ việc sắp mất + báo lỗi hiện cho người dùng.</summary>
    [Fact]
    public async Task DongApp_HangDoiVanBiKhoa_GhiLogSoViecSapMat()
    {
        var first = NewService(QueuePath);
        first.Enqueue(SpJson(60, [Id(1)]));
        first.Dispose();

        using (new FileStream(QueuePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var svc = NewService(QueuePath);
            svc.Enqueue(SpJson(61, [Id(2)]));
            svc.Enqueue(SpJson(62, [Id(3)]));
            await svc.VideoWorkerTask;
            _log.Clear();
            svc.Dispose();
            var line = Assert.Single(_log, l => l.Contains("MẤT"));
            Assert.Contains("2 việc", line);
            Assert.Contains("MẤT", svc.Progress.Snapshot().LastError ?? "");
        }
    }

    /// <summary>Việc 7 (nhánh được): hết khoá trước khi đóng → lần nạp cuối gộp việc cũ và GHI việc đang giữ trong bộ nhớ xuống ổ (không mất, không log mất việc).</summary>
    [Fact]
    public async Task DungWorker_HangDoiVuaHetKhoa_NapGopVaGhiXuongO_KhongMatViec()
    {
        var first = NewService(QueuePath);
        first.Enqueue(SpJson(70, [Id(1)]));
        first.Dispose();

        HarvestMediaService svc;
        using (new FileStream(QueuePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            svc = NewService(QueuePath);
            svc.Enqueue(SpJson(71, [Id(2)]));
            await svc.VideoWorkerTask;                                        // worker video xong hẳn lúc còn khoá: sau khi nhả khoá chỉ còn lần Dừng này động tới file
        }
        await svc.StopVideoWorkerAsync(TimeSpan.FromSeconds(2));              // hết khoá: Dừng / đóng app là cơ hội cuối

        var ids = System.Text.Json.JsonDocument.Parse(File.ReadAllText(QueuePath)).RootElement.GetProperty("jobs").EnumerateArray()
            .Select(j => j.GetProperty("plan").GetProperty("itemId").GetInt64()).Order().ToList();
        Assert.Equal([70L, 71L], ids);
        Assert.DoesNotContain(_log, l => l.Contains("MẤT"));
    }

    // ── `<itemId>.none.json` (việc 9) ───────────────────────────────────────────────────────────────────────────────

    /// <summary>SP chắc chắn không có video, chưa từng có cặp: vẫn ghi <c>.none.json</c> (app đăng SP phân biệt "không có video" với "chưa xử lý"). Đúng khuôn hợp đồng.</summary>
    [Fact]
    public async Task SpKhongCoVideo_KhongCoCapCu_GhiNoneJsonDungKhuon_KhongGoiMang()
    {
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(Mp4Response()); };
        var svc = NewService(QueuePath);
        Assert.True(svc.Enqueue(SpJson(80, [Id(1)])));
        await Until(() => File.Exists(Cfg.VideoNoneOf(80)));
        await svc.VideoWorkerTask;

        var root = NoneJson(80);
        Assert.Equal(["version", "itemId", "reason", "at", "reasonCode", "triedLinks"], root.Select(kv => kv.Key));   // không có shopeeVideoId khi SP không có video; reasonCode + triedLinks THÊM ở cuối (GĐ8.4)
        Assert.Equal(1, (int?)root["version"]);
        Assert.Equal(80L, (long?)root["itemId"]);
        Assert.Equal("SP không có video", (string?)root["reason"]);
        Assert.Equal("noVideo", (string?)root["reasonCode"]);
        Assert.Empty(root["triedLinks"]!.AsArray());
        var at = (string)root["at"]!;
        Assert.EndsWith("Z", at);
        Assert.Equal(Clock.UtcDateTime, DateTimeOffset.Parse(at).UtcDateTime);
        Assert.False(File.Exists(Cfg.VideoMetaOf(80)));
        Assert.Equal(0, requests);
        Assert.Equal(0, svc.Progress.Snapshot().VideosFailed);               // không phải lỗi tải
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.Empty(Directory.GetFiles(Cfg.VideosDir, "*.tmp"));
    }

    /// <summary>Có cặp cũ: gỡ cặp TRƯỚC, ghi none SAU. Cặp đang bị khoá (không gỡ được) thì chưa có none — hai file không bao giờ cùng tồn tại; hết khoá thì làm tiếp.</summary>
    [Fact]
    public async Task SpGoVideo_GoCapCuTruoc_RoiMoiGhiNone_CapKhongGoDuocThiChuaCoNone()
    {
        WriteOldPair(81, "vn-cu");
        var svc = NewService(QueuePath);
        var holder = new FileStream(Cfg.VideoMetaOf(81), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            Assert.True(svc.Enqueue(SpJson(81, [Id(1)])));
            await Until(() => _log.Any(l => l.Contains("chưa gỡ được video cũ")));
            await svc.VideoWorkerTask;
            Assert.True(File.Exists(Cfg.VideoMetaOf(81)));
            Assert.False(File.Exists(Cfg.VideoNoneOf(81)));                   // cặp còn → chưa được có none
        }
        finally { holder.Dispose(); }

        _now = _now.AddMinutes(3);
        svc.EnsureVideoWorker();
        await Until(() => File.Exists(Cfg.VideoNoneOf(81)));
        await svc.VideoWorkerTask;
        Assert.False(PairExists(81));                                         // none xuất hiện thì cặp đã đi
        Assert.Equal("SP không có video", (string?)NoneJson(81)["reason"]);
        Assert.Equal(0, svc.PendingVideoItems);
    }

    /// <summary>Video mới lỗi vĩnh viễn (404): ghi none kèm mã video mới + lý do tiếng Việt; không ghi khi mới lỗi tạm; ghi khi hết lượt thử.</summary>
    [Fact]
    public async Task VideoMoiGone404_GhiNoneKemMaVideo()
    {
        var svc = NewService(QueuePath);                                      // _http mặc định = 404
        svc.Enqueue(SpJson(82, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-82"));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;

        var root = NoneJson(82);
        Assert.Equal("vn-82", (string?)root["shopeeVideoId"]);
        Assert.Contains("404", (string?)root["reason"]);
        Assert.False(File.Exists(Cfg.VideoMetaOf(82)));
    }

    [Fact]
    public async Task VideoMoiLoiTam_KhongGhiNone_HetLuotThuMoiGhi()
    {
        WriteOldPair(83, "vn-cu");
        _http = r => Task.FromResult(r.RequestUri!.ToString().StartsWith(GoodUrl, StringComparison.Ordinal)
            ? Mp4Response() : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(83, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-moi"));
        await svc.VideoWorkerTask;
        Assert.False(File.Exists(Cfg.VideoNoneOf(83)));                       // đang chờ tải / lỗi tạm: KHÔNG ghi none

        var rounds = 0;
        while (svc.Progress.Snapshot().VideosFailed == 0 && rounds < 12)
        {
            rounds++;
            _now = _now.AddMinutes(31);
            svc.Enqueue(SpJson(7200 + rounds, [], videoUrls: [GoodUrl + rounds + ".mp4"], duration: 30));
            await Until(() => svc.Progress.Snapshot().Videos == rounds);
            await svc.VideoWorkerTask;
            if (svc.Progress.Snapshot().VideosFailed == 0) Assert.False(File.Exists(Cfg.VideoNoneOf(83)));
        }
        Assert.Equal(HarvestMediaService.MaxVideoAttempts, rounds);
        Assert.False(PairExists(83));                                         // cặp cũ gỡ rồi mới ghi none
        Assert.Equal("vn-moi", (string?)NoneJson(83)["shopeeVideoId"]);
    }

    [Fact]
    public async Task SpChiCoMaHexKhongLink_KhongCoCap_BoVideoVaGhiNone()
    {
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(Mp4Response()); };
        var svc = NewService(QueuePath);
        Assert.True(svc.Enqueue(SpJsonHexVideo(84)));                         // có video mà không lấy được: app đăng SP không được chờ mãi
        await Until(() => File.Exists(Cfg.VideoNoneOf(84)));
        await svc.VideoWorkerTask;

        var root = NoneJson(84);
        Assert.Equal(HexVideoId, (string?)root["shopeeVideoId"]);
        Assert.Contains("không có link video", (string?)root["reason"]);
        Assert.Equal(0, requests);
    }

    /// <summary>none cũ bị khoá (không gỡ được): GĐ8.4 việc 7 — phát hiện TRƯỚC khi tải (không gọi mạng, không tính lần thử CDN), nghỉ lùi; hết khoá thì tải, 404, ghi none mới.</summary>
    [Fact]
    public async Task NoneCuBiKhoa_LoiTamOCung_KhongTai_KhongTinhLanThu_HetKhoaThiTaiVaGhi()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        VideoNone.Write(Cfg, 85, "cũ", "vn-85-cu", Clock);
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)); };
        var svc = NewService(QueuePath);
        var holder = new FileStream(Cfg.VideoNoneOf(85), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            svc.Enqueue(SpJson(85, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-85-moi"));
            await Until(() => _log.Any(l => l.Contains("chưa gỡ được file đánh dấu")));
            await svc.VideoWorkerTask;
            Assert.Equal(1, svc.PendingVideoItems);
            Assert.Equal(0, svc.Progress.Snapshot().VideosFailed);
            Assert.Equal(0, requests);                                        // không tải rồi mới thấy không ghi được
            Assert.Equal(0, JobOnDisk(QueuePath, 85).GetProperty("videoAttempts").GetInt32());   // không tính lần thử CDN
            Assert.Equal(1, JobOnDisk(QueuePath, 85).GetProperty("videoFailures").GetInt32());   // chỉ tính lần hỏng cho nghỉ lùi
            Assert.Equal("vn-85-cu", (string?)NoneJson(85)["shopeeVideoId"]);
        }
        finally { holder.Dispose(); }

        _now = _now.AddMinutes(3);
        svc.EnsureVideoWorker();
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        var none = NoneJson(85);
        Assert.Equal("vn-85-moi", (string?)none["shopeeVideoId"]);
        Assert.Equal("cdnGone", (string?)none["reasonCode"]);
        Assert.Equal([VideoUrl], none["triedLinks"]!.AsArray().Select(n => (string?)n));
        Assert.Equal(1, requests);
        Assert.Equal(0, svc.PendingVideoItems);
    }

    /// <summary>Ghi none không được (file none cũ bị khoá lúc bỏ video không-cần-tải: không link): chưa bỏ xong, nghỉ lùi; hết khoá thì ghi. (Đường ghi sau khi đã quyết bỏ — <c>VideoGaveUp</c>.)</summary>
    [Fact]
    public async Task GhiNoneKhongDuoc_BoVideoKhongLink_LoiTam_HetKhoaThiGhi()
    {
        Directory.CreateDirectory(Cfg.VideosDir);
        VideoNone.Write(Cfg, 185, "cũ", "vn-185-cu", Clock);
        var svc = NewService(QueuePath);
        var holder = new FileStream(Cfg.VideoNoneOf(185), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            svc.Enqueue(SpJsonHexVideo(185));                                 // có mã hex, không link: không cần tải, chỉ ghi none
            await Until(() => _log.Any(l => l.Contains("chưa ghi được file đánh dấu")));
            await svc.VideoWorkerTask;
            Assert.Equal(1, svc.PendingVideoItems);
            Assert.Equal(0, svc.Progress.Snapshot().VideosFailed);
            Assert.True(JobOnDisk(QueuePath, 185).GetProperty("videoGaveUp").GetBoolean());
            Assert.Equal("noLink", JobOnDisk(QueuePath, 185).GetProperty("videoGiveUpCode").GetString());   // mã lý do bền qua lần thử lại
            Assert.Equal("vn-185-cu", (string?)NoneJson(185)["shopeeVideoId"]);
        }
        finally { holder.Dispose(); }

        _now = _now.AddMinutes(3);
        svc.EnsureVideoWorker();
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        Assert.Equal(HexVideoId, (string?)NoneJson(185)["shopeeVideoId"]);
        Assert.Equal("noLink", (string?)NoneJson(185)["reasonCode"]);
        Assert.Equal(0, svc.PendingVideoItems);
    }

    /// <summary>Enqueue: none KHỚP (SP vẫn không video / cùng mã video đã bỏ) → không xếp lại việc video; mã khác / không so được / chưa có none → xếp như thường.</summary>
    [Fact]
    public async Task Enqueue_NoneKhopTinhTrang_KhongXepLaiViecVideo_MaKhacHoacThieuThiXep()
    {
        // SP không video: có none → xong (sau khi ảnh đủ); xoá none → xếp việc để ghi lại.
        var json = SpJson(86, [Id(1)]);
        var first = NewService(QueuePath);
        first.Enqueue(json);
        await Until(() => File.Exists(Cfg.VideoNoneOf(86)));
        await first.VideoWorkerTask;
        _fetch.Results[Id(1)] = ImageFetchResult.Ok(Jpeg(10, 10, 1));
        await first.RunImagesAsync(_fetch, 30_000, CancellationToken.None);
        Assert.False(NewService(QueuePath).Enqueue(json));
        File.Delete(Cfg.VideoNoneOf(86));
        var again = NewService(QueuePath);
        Assert.True(again.Enqueue(json));
        await Until(() => File.Exists(Cfg.VideoNoneOf(86)));
        await again.VideoWorkerTask;

        // SP có video đã bỏ (lý do chắc chắn, đã thử đúng link này): cùng khoá → không xếp; mã khác / thiếu mã (không so được) → xếp.
        VideoNone.Write(Cfg, 87, "bỏ", "vn-87", Clock, VideoNoneReason.CdnGone, [VideoUrl]);
        var svc = NewService();
        Assert.False(svc.Enqueue(SpJson(87, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-87")));
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.True(svc.Enqueue(SpJson(87, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-87-khac")));
        await svc.VideoWorkerTask;
        VideoNone.Write(Cfg, 88, "bỏ", "vn-88", Clock, VideoNoneReason.CdnGone, [VideoUrl]);
        Assert.True(svc.Enqueue(SpJsonVideoWithoutId(88)));                   // plan có link nhưng không có mã video: không so được
        await svc.VideoWorkerTask;
    }

    /// <summary>Cặp đủ khớp mã mà còn <c>.none.json</c> lạc → gỡ none (hai file không cùng tồn tại); cặp nguyên.</summary>
    [Fact]
    public async Task CapHopLeKhopMa_ConNoneLac_GoNone()
    {
        WriteOldPair(89, "vn-89");
        VideoNone.Write(Cfg, 89, "lạc", "vn-89", Clock);
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(Mp4Response()); };
        var svc = NewService(QueuePath);

        Assert.True(svc.Enqueue(SpJson(89, [], videoUrls: [VideoUrl], duration: 35, vid: "vn-89")));
        await Until(() => !File.Exists(Cfg.VideoNoneOf(89)));
        await svc.VideoWorkerTask;

        Assert.True(File.Exists(Cfg.VideoMetaOf(89)));
        Assert.True(File.Exists(Cfg.VideoFileOf(89)));
        Assert.Equal(0, requests);
        Assert.Equal(0, svc.PendingVideoItems);
    }

    /// <summary>Tải được video mới thì none cũ biến mất, cặp mới xuất hiện — qua cả dịch vụ.</summary>
    [Fact]
    public async Task TaiDuocVideoMoi_NoneCuBiGo_CapMoiGhi()
    {
        VideoNone.Write(Cfg, 90, "bỏ", "vn-cu", Clock);
        _http = _ => Task.FromResult(Mp4Response());
        var svc = NewService(QueuePath);
        Assert.True(svc.Enqueue(SpJson(90, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-moi")));
        await Until(() => svc.Progress.Snapshot().Videos == 1);
        await svc.VideoWorkerTask;

        Assert.False(File.Exists(Cfg.VideoNoneOf(90)));
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 90, "vn-moi"));
    }

    // ── GĐ8.4 ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Việc 2: <c>.none.json</c> cùng khoá video KHÔNG còn vĩnh viễn. Lý do chắc chắn (cdnGone) + cùng link (kể cả đổi host / khác dạng mã vid ↔ video_id) → cào lại không xếp việc,
    /// không tăng "lỗi"; link MỚI (đường dẫn khác) → xếp lại.</summary>
    [Fact]
    public async Task NoneCdnGone_CungKhoa_CungLinkKhongXepLai_LinkMoiThiXepLai()
    {
        var requests = 0;
        _http = _ => { requests++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)); };
        var svc = NewService(QueuePath);
        var json = SpJson(200, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-200");
        Assert.True(svc.Enqueue(json));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        var none = NoneJson(200);
        Assert.Equal("cdnGone", (string?)none["reasonCode"]);
        Assert.Equal([VideoUrl], none["triedLinks"]!.AsArray().Select(n => (string?)n));
        var firstRequests = requests;

        Assert.False(svc.Enqueue(json));                                      // y hệt: không xếp lại, không tải, không tăng lỗi
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.Equal(firstRequests, requests);
        Assert.Equal(1, svc.Progress.Snapshot().VideosFailed);

        Assert.False(svc.Enqueue(json.Replace("mms.vod.susercontent.com", "down-zl-vn.vod.susercontent.com")));   // host CDN luân phiên: cùng link
        var withoutVid = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        withoutVid["data"]!["product_images"]!["video"]!.AsObject().Remove("vid");                                  // lần cào thiếu vid: mã rơi về video_id, cùng khoá
        Assert.False(svc.Enqueue(withoutVid.ToJsonString()));
        Assert.Equal(firstRequests, requests);
        Assert.Equal(1, svc.Progress.Snapshot().VideosFailed);

        // Link MỚI (đường dẫn khác) cho cùng video: cơ hội mới → xếp lại, thử tải, 404 thì ghi none mới kèm link mới.
        var fresh = VideoUrl.Replace("vid.default", "vid.16000081");
        Assert.True(svc.Enqueue(SpJson(200, [], videoUrls: [fresh], duration: 30, vid: "vn-200")));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 2);
        await svc.VideoWorkerTask;
        Assert.Equal(firstRequests + 1, requests);
        Assert.Equal([fresh], NoneJson(200)["triedLinks"]!.AsArray().Select(n => (string?)n));
    }

    /// <summary>Việc 2: <c>hostDenied</c> và <c>attempts</c> KHÔNG phải lý do chắc chắn → cào lại thì xếp việc lại (dù cùng khoá, cùng link); mỗi loại ghi đúng mã.</summary>
    [Fact]
    public async Task NoneHostDenied_VaAttempts_CaoLaiThiXepLai()
    {
        var svc = NewService(QueuePath);
        var denied = SpJson(201, [], videoUrls: ["https://evil.example.com/v.mp4"], duration: 30, vid: "vn-201");
        Assert.True(svc.Enqueue(denied));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        Assert.Equal("hostDenied", (string?)NoneJson(201)["reasonCode"]);
        Assert.True(svc.Enqueue(denied));                                     // cào lại: xếp lại (host chưa chắc còn bị chặn mãi)
        await Until(() => svc.Progress.Snapshot().VideosFailed == 2);
        await svc.VideoWorkerTask;

        VideoNone.Write(Cfg, 202, "hết lượt", "vn-202", Clock, VideoNoneReason.Attempts, [VideoUrl]);   // đúng khuôn mà GiveUpVideo ghi khi hết MaxVideoAttempts
        Assert.True(svc.Enqueue(SpJson(202, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-202")));
        await svc.VideoWorkerTask;
    }

    /// <summary>Việc 2: bỏ video vì HẾT LƯỢT THỬ ghi <c>reasonCode = attempts</c> (kèm link đã thử); cào lại y hệt thì xếp việc lại.</summary>
    [Fact]
    public async Task VideoHetLuotThu_GhiNoneAttempts_CaoLaiThiXepLai()
    {
        _http = r => Task.FromResult(r.RequestUri!.ToString().StartsWith(GoodUrl, StringComparison.Ordinal)
            ? Mp4Response() : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var svc = NewService(QueuePath);
        var json = SpJson(203, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-203");
        svc.Enqueue(json);
        await svc.VideoWorkerTask;
        var rounds = 0;
        while (svc.Progress.Snapshot().VideosFailed == 0 && rounds < 12)
        {
            rounds++;
            _now = _now.AddMinutes(31);
            svc.Enqueue(SpJson(7300 + rounds, [], videoUrls: [GoodUrl + rounds + ".mp4"], duration: 30));
            await Until(() => svc.Progress.Snapshot().Videos == rounds);
            await svc.VideoWorkerTask;
        }
        Assert.Equal(HarvestMediaService.MaxVideoAttempts, rounds);
        Assert.Equal("attempts", (string?)NoneJson(203)["reasonCode"]);
        Assert.Equal([VideoUrl], NoneJson(203)["triedLinks"]!.AsArray().Select(n => (string?)n));
        Assert.True(svc.Enqueue(json));                                       // không chắc → xếp lại
        await svc.VideoWorkerTask;
    }

    /// <summary>Việc 2: bỏ vì quá lớn ghi <c>tooLarge</c>; cào lại y hệt không xếp lại.</summary>
    [Fact]
    public async Task VideoQuaLon_GhiNoneTooLarge_CaoLaiKhongXepLai()
    {
        _http = _ =>
        {
            var content = new StreamContent(new MemoryStream());
            content.Headers.ContentLength = HarvestVideoSaver.MaxDownloadBytes + 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        };
        var svc = NewService(QueuePath);
        var json = SpJson(204, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-204");
        Assert.True(svc.Enqueue(json));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        Assert.Equal("tooLarge", (string?)NoneJson(204)["reasonCode"]);
        Assert.False(svc.Enqueue(json));
        Assert.Equal(1, svc.Progress.Snapshot().VideosFailed);
    }

    /// <summary>Việc 7: SP có cặp KHOÁ KHÁC mà plan không có link → lần cào đầu gỡ cặp + ghi none (noLink); cào lại y hệt thì KHÔNG đi lại GiveUpVideo / tăng "lỗi" /
    /// log "bỏ" (none khớp: cùng khoá, noLink, vẫn không link). Có link mới xuất hiện → xếp lại.</summary>
    [Fact]
    public async Task CapKhoaKhac_PlanKhongLink_GoCapGhiNone_CaoLaiLanHaiKhongBoLai()
    {
        WriteOldPair(240, "vn-cu");
        var svc = NewService(QueuePath);
        Assert.True(svc.Enqueue(SpJsonHexVideo(240)));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 1);
        await svc.VideoWorkerTask;
        Assert.False(PairExists(240));
        Assert.Equal("noLink", (string?)NoneJson(240)["reasonCode"]);
        var gaveUpLogs = _log.Count(l => l.Contains("SP 240") && l.Contains("bỏ"));

        for (var i = 0; i < 3; i++) Assert.False(svc.Enqueue(SpJsonHexVideo(240)));
        Assert.Equal(1, svc.Progress.Snapshot().VideosFailed);
        Assert.Equal(gaveUpLogs, _log.Count(l => l.Contains("SP 240") && l.Contains("bỏ")));
        Assert.Equal(0, svc.PendingVideoItems);

        // Cùng video nhưng nay có link (none "không link" không còn đúng) → xếp lại.
        var withLink = System.Text.Json.Nodes.JsonNode.Parse(SpJson(240, [], videoUrls: [VideoUrl], duration: 30))!;
        withLink["data"]!["product_images"]!["video"]!.AsObject()["vid"] = HexVideoId;
        Assert.True(svc.Enqueue(withLink.ToJsonString()));
        await svc.VideoWorkerTask;
    }

    /// <summary>Việc 3: khối <c>video</c> là OBJECT mà không đọc được mã / link nào → "không biết": không gỡ cặp tốt, không ghi none, không việc video.</summary>
    [Fact]
    public async Task SpCaoLaiVideoObjectRong_KhongBiet_CapTotKhongBiGo_KhongGhiNone()
    {
        WriteOldPair(210, "vn-cu");
        var svc = NewService(QueuePath);
        foreach (var video in new[] { "{}", """{"duration":30}""", """{"vid":"","video_id":null}""" })
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(SpJson(210, [Id(1)]))!;
            root["data"]!["product_images"]!["video"] = System.Text.Json.Nodes.JsonNode.Parse(video);
            var json = root.ToJsonString();
            Assert.False(HarvestMediaPlan.FromJson(json)!.NoVideoConfirmed, video);
            svc.Enqueue(json);                                                // ảnh SP còn việc → có thể true; chỉ quan tâm phần video
            await svc.VideoWorkerTask;
            Assert.True(PairExists(210), video);
            Assert.False(File.Exists(Cfg.VideoNoneOf(210)), video);
            Assert.Equal(0, svc.PendingVideoItems);
        }
        // JSON thật "video": null thì chắc chắn không video → gỡ cặp + ghi none (đối chứng).
        Assert.True(svc.Enqueue(SpJson(210, [Id(1), Id(2)])));
        await Until(() => File.Exists(Cfg.VideoNoneOf(210)));
        await svc.VideoWorkerTask;
        Assert.False(PairExists(210));
    }

    /// <summary>Việc 4: bỏ video mà json còn, mp4 mất / sai dung lượng / json hỏng (cặp KHÔNG đủ) → json là mồ côi: gỡ json TRƯỚC rồi ghi none. Cặp ĐỦ (json cũ thiếu mã, nên không so
    /// được) thì giữ json, không ghi none.</summary>
    [Fact]
    public async Task BoVideo_JsonConMaMp4Mat_GoJsonRoiGhiNone_CapDuThiGiu()
    {
        var svc = NewService(QueuePath);                                      // _http mặc định = 404

        // mp4 mất
        WriteOldPair(260, "vn-giong", withMp4: false);
        Assert.True(svc.Enqueue(SpJson(260, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-giong")));
        await Until(() => File.Exists(Cfg.VideoNoneOf(260)));
        await svc.VideoWorkerTask;
        Assert.False(File.Exists(Cfg.VideoMetaOf(260)));
        Assert.Contains(_log, l => l.Contains("SP 260") && l.Contains("json video mồ côi"));

        // mp4 sai dung lượng (cắt dở)
        WriteOldPair(261, "vn-giong");
        File.WriteAllBytes(Cfg.VideoFileOf(261), Mp4(100));
        Assert.True(svc.Enqueue(SpJson(261, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-giong")));
        await Until(() => File.Exists(Cfg.VideoNoneOf(261)));
        await svc.VideoWorkerTask;
        Assert.False(PairExists(261));

        // json hỏng, plan không mã (không so được → không "lỗi thời") → vẫn là json mồ côi
        Directory.CreateDirectory(Cfg.VideosDir);
        File.WriteAllText(Cfg.VideoMetaOf(262), "{ hỏng");
        File.WriteAllBytes(Cfg.VideoFileOf(262), Mp4());
        Assert.True(svc.Enqueue(SpJsonVideoWithoutId(262)));
        await Until(() => File.Exists(Cfg.VideoNoneOf(262)));
        await svc.VideoWorkerTask;
        Assert.False(File.Exists(Cfg.VideoMetaOf(262)));

        // cặp ĐỦ nhưng json cũ thiếu mã: plan có mã + link hỏng → không chứng minh được cùng video, cũng không lỗi thời → giữ cặp, không none
        var bytes = Mp4();
        File.WriteAllBytes(Cfg.VideoFileOf(263), bytes);
        File.WriteAllText(Cfg.VideoMetaOf(263), System.Text.Json.JsonSerializer.Serialize(
            new VideoMeta(VideoMeta.CurrentVersion, 263, Clock.UtcDateTime.ToString("o"), VideoUrl, null, 35, bytes.Length, LocalMediaIo.Md5Hex(bytes), "video/mp4", true, null),
            LocalMediaIo.JsonOptions));
        Assert.True(svc.Enqueue(SpJson(263, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-263")));
        await Until(() => svc.Progress.Snapshot().VideosFailed == 4);
        await svc.VideoWorkerTask;
        Assert.True(File.Exists(Cfg.VideoMetaOf(263)));
        Assert.True(File.Exists(Cfg.VideoFileOf(263)));
        Assert.False(File.Exists(Cfg.VideoNoneOf(263)));
    }

    /// <summary>Việc 5 (qua dịch vụ): json cũ thiếu <c>shopeeVideoId</c> + plan có mã + link tải được → cặp cũ KHÔNG bị gỡ trong lúc chờ, tải xong json mới có mã; plan có mã mà KHÔNG
    /// link thì giữ cặp im lặng (không việc, không tính lỗi).</summary>
    [Fact]
    public async Task JsonCuThieuMa_KhongBiGo_CoLinkThiTaiLaiGhiMa_KhongLinkThiGiuImLang()
    {
        void OldPairWithoutId(long itemId)
        {
            var bytes = Mp4(2048);
            Directory.CreateDirectory(Cfg.VideosDir);
            File.WriteAllBytes(Cfg.VideoFileOf(itemId), bytes);
            File.WriteAllText(Cfg.VideoMetaOf(itemId), System.Text.Json.JsonSerializer.Serialize(
                new VideoMeta(VideoMeta.CurrentVersion, itemId, Clock.UtcDateTime.ToString("o"), VideoUrl, null, 35, bytes.Length, LocalMediaIo.Md5Hex(bytes), "video/mp4", true, null),
                LocalMediaIo.JsonOptions));
        }
        _http = _ => Task.FromResult(Mp4Response(4096));
        var svc = NewService(QueuePath);

        OldPairWithoutId(270);
        Assert.True(svc.Enqueue(SpJson(270, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-270")));
        await Until(() => svc.Progress.Snapshot().Videos == 1);
        await svc.VideoWorkerTask;
        Assert.NotNull(VideoMeta.TryReadComplete(Cfg, 270, "vn-270"));

        OldPairWithoutId(271);
        Assert.False(svc.Enqueue(SpJsonHexVideo(271)));                       // có mã (hex), không link: không có gì để thử, không gỡ
        Assert.Equal(0, svc.PendingVideoItems);
        Assert.True(File.Exists(Cfg.VideoMetaOf(271)));
        Assert.Equal(0, svc.Progress.Snapshot().VideosFailed);
    }

    /// <summary>Việc 6: việc chỉ-ghi-file (SP không video → ghi none) KHÔNG bị ổ gần đầy chặn — chạy ngay kể cả khi ổ đầy; việc cần TẢI vẫn chờ và cảnh báo.</summary>
    [Fact]
    public async Task OĐầy_ViecChiGhiNoneVanChay_ViecTaiThiChoVaCanhBao()
    {
        _disk.Free = OneGb;
        var calls = 0;
        _http = _ => { calls++; return Task.FromResult(Mp4Response()); };
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(280, [], videoUrls: [VideoUrl], duration: 30));      // cần tải: bị chặn
        svc.Enqueue(SpJson(281, [Id(1)]));                                      // không video: chỉ ghi none
        await svc.VideoWorkerTask;
        Assert.True(File.Exists(Cfg.VideoNoneOf(281)));
        Assert.Equal(0, calls);
        Assert.Equal(1, svc.PendingVideoItems);                               // chỉ video chờ tải
        Assert.NotNull(svc.Progress.Snapshot().LowDiskMessage);

        _disk.Free = 40 * OneGb;
        svc.EnsureVideoWorker();
        await Until(() => svc.Progress.Snapshot().Videos == 1);
        await svc.VideoWorkerTask;
        Assert.Null(svc.Progress.Snapshot().LowDiskMessage);
    }

    /// <summary>Việc 6: việc chỉ-ghi-file đi TRƯỚC các lượt tải (dù xếp sau) và không bị đếm vào "video chờ"; video đang tải dở thì hàng đợi vẫn chạy tiếp ngay khi xong.</summary>
    [Fact]
    public async Task ViecChiGhiNone_ChayTruocViecTai_KhongDemVaoVideoCho()
    {
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var order = new List<string>();
        var noneWrittenWhenBStarted = false;
        _http = async r =>
        {
            var uri = r.RequestUri!.ToString();
            lock (order) order.Add(uri);
            if (uri.EndsWith("a.mp4", StringComparison.Ordinal)) { started.TrySetResult(); await gate.Task; }
            if (uri.EndsWith("b.mp4", StringComparison.Ordinal)) noneWrittenWhenBStarted = File.Exists(Cfg.VideoNoneOf(291));
            return Mp4Response();
        };
        var svc = NewService(QueuePath);
        svc.Enqueue(SpJson(290, [], videoUrls: ["https://mms.vod.susercontent.com/api/v4/1/mms/a.mp4"], duration: 30, vid: "vn-290"));
        await started.Task;                                                   // worker đang tải A (treo)
        svc.Enqueue(SpJson(292, [], videoUrls: ["https://mms.vod.susercontent.com/api/v4/1/mms/b.mp4"], duration: 30, vid: "vn-292"));   // B: cần tải, xếp TRƯỚC
        svc.Enqueue(SpJson(291, [Id(1)]));                                    // C: không video, xếp SAU
        Assert.Equal(2, svc.PendingVideoItems);                               // A + B; C (chỉ ghi none) không đếm
        Assert.Equal(2, svc.Progress.Snapshot().VideoPending);

        gate.SetResult();
        await Until(() => svc.Progress.Snapshot().Videos == 2);
        await svc.VideoWorkerTask;
        Assert.True(noneWrittenWhenBStarted);                                 // C đã ghi none trước khi B bắt đầu tải
        Assert.True(File.Exists(Cfg.VideoNoneOf(291)));
        Assert.Equal(0, svc.PendingVideoItems);
    }

    [Fact]
    public void NganSachKhoangNghi_ChuaMuoiLimLuocTruocLinkKe()
    {
        Assert.Equal(0, HarvestImageBudget.For(24_999));
        Assert.Equal(10_000, HarvestImageBudget.For(25_000));
        Assert.Equal(45_000, HarvestImageBudget.For(60_000));
        Assert.Equal(100_000, HarvestImageBudget.For(240_000));
        Assert.Equal(0, HarvestImageBudget.For(-5));
    }

    // ── BusyItems (plan 2026-12-01-harvest-day-media-len-hub.md, mục 9 M4): bộ đẩy media lên Hub bỏ qua PHẦN SP còn việc trong hàng đợi ─────────────────────

    [Fact]
    public async Task BusyItems_ViecVideoChuaXong_CoTrongTapVideo_ViecAnhChuaXong_CoTrongTapAnh_RoiHetKhiXong()
    {
        _http = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));   // video chưa tải được: việc nằm lại
        var svc = NewService(QueuePath);
        Assert.True(svc.Enqueue(SpJson(1, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-1")));    // chỉ việc VIDEO
        Assert.True(svc.Enqueue(SpJson(2, [Id(1), Id(2)])));                                         // chỉ việc ẢNH

        var busy = svc.BusyItems();

        Assert.Contains(1L, busy.Videos);                // phần video của SP 1 còn việc → bộ đẩy phải bỏ qua video của SP 1
        Assert.DoesNotContain(1L, busy.Images);          // SP 1 không có việc ảnh
        Assert.Contains(2L, busy.Images);                // phần ảnh của SP 2 còn việc → bộ đẩy phải bỏ qua ảnh của SP 2

        // Video tải xong → hết bận phần video.
        var done = NewService(Path.Combine(_root, "media-queue-2.json"));
        _http = _ => Task.FromResult(Mp4Response(4096));
        done.Enqueue(SpJson(3, [], videoUrls: [VideoUrl], duration: 30, vid: "vn-3"));
        await Until(() => done.Progress.Snapshot().Videos == 1);
        await done.VideoWorkerTask;
        Assert.DoesNotContain(3L, done.BusyItems().Videos);
    }
}
