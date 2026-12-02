using System.Security.Cryptography;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>
/// Vòng sửa 3 (plan 2026-12-01-harvest-day-media-len-hub.md, mục 9) phía máy xuất: M1 (lọc cặp theo mã video hiện hành RỒI mới xếp theo SavedAt — SavedAt là giờ TẢI XONG), M2 (bản Hub trượt kiểm thì giữ kết luận
/// CỤC BỘ), M7 (meta rác nhớ trong phiên; dọn kho đệm chỉ đụng tên của mình), M9 (BOM; máy không có nguồn Hub không bao giờ nhận "đang lấy từ Hub"). Hub GIẢ, thư mục TẠM.
/// </summary>
public sealed class VideoServiceVong3Tests : IDisposable
{
    private const string NewVideo = "vn-11110105-moi";
    private const string OldVideo = "vn-11110105-cu";

    private readonly VideoWorld _w = new();
    private readonly FakeHubVideos _hub = new();
    private readonly string _cache;
    private DateTimeOffset _clock = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public VideoServiceVong3Tests() => _cache = Path.Combine(_w.Dir, "cache");

    public void Dispose() => _w.Dispose();

    private VideoService Svc(long? cacheMax = null) => _w.WithHub(_hub, _cache, () => _clock, cacheMaxBytes: cacheMax);

    /// <summary>Đặt một cặp video lên Hub (mp4 + meta đúng tên / SHA / md5). Trả mp4. KHÔNG đổi mã video hiện hành của SP trên Hub JSON (đặt bằng <c>_w.HubVideoIds</c>).</summary>
    private byte[] PutPair(long itemId, byte seed, string savedAt, string videoId, DateTimeOffset? mtime = null, int payload = 2000)
    {
        var mp4 = Mp4Builder.Build(payload, seed);
        var md5 = Convert.ToHexString(MD5.HashData(mp4)).ToLowerInvariant();
        var meta = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, itemId, savedAt, "https://example.invalid/v.mp4", videoId, 15, mp4.Length, md5, "video/mp4", true, null),
            LocalMediaIo.JsonOptions);
        var (mp4Name, metaName) = (HubVideoFiles.Mp4Name(itemId, md5), HubVideoFiles.MetaName(itemId, md5, meta));
        _hub.Files[mp4Name] = mp4;
        _hub.Files[metaName] = meta;
        if (mtime is { } t) { _hub.Mtimes[metaName] = t; _hub.Mtimes[mp4Name] = t.AddSeconds(-1); }
        return mp4;
    }

    private async Task<VideoPlanRow> PlanAsync(VideoService svc, string sku, long itemId)
    {
        await _w.Ledger(sku, itemId);
        return (await svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), sku, "live")], CancellationToken.None))[0];
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    // ── M1: lọc theo mã video hiện hành TRƯỚC, xếp theo SavedAt SAU ─────────────────────────────────────────────────

    [Fact]
    public async Task PB3_HaiCap_SavedAtMoiHonLaVideoCu_CapDungVideoHienTaiThang()
    {
        var dung = PutPair(10, 1, "2026-12-01T10:05:00Z", NewVideo, T0, payload: 2500);               // máy A: cào 10:00 video MỚI, tải xong 10:05
        PutPair(10, 2, "2026-12-01T11:00:00Z", OldVideo, T0.AddHours(1), payload: 1500);              // máy B: cào 09:00 video CŨ, hàng đợi video tải xong 11:00 (SavedAt lớn hơn)
        _w.HubVideoIds[10] = NewVideo;                                                               // JSON hiện hành trên Hub: video MỚI

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(dung.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);                           // bản đúng video hiện hành, dù SavedAt nhỏ hơn
    }

    [Fact]
    public async Task M1_CapDungVideoLaCapCuNhatTheoMtimeVaSavedAt_SauNamCapSai_VanThayVaChon()
    {
        // 5 cặp SAI video (mới hơn theo cả Mtime lẫn SavedAt) + 1 cặp ĐÚNG ở cuối: không giới hạn "xét tối đa N cặp mới nhất" nào được làm sót cặp đúng.
        var dung = PutPair(10, 100, "2026-11-01T00:00:00Z", NewVideo, T0, payload: 2600);
        for (var i = 1; i <= 5; i++) PutPair(10, (byte)i, $"2026-12-01T0{i}:00:00Z", OldVideo, T0.AddHours(i), payload: 1500 + i);
        _w.HubVideoIds[10] = NewVideo;

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(dung.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
    }

    [Fact]
    public async Task M1_HaiCapCungDungVideoHienTai_ChonSavedAtLonNhatTrongSoDo_KhongTheoMtime()
    {
        PutPair(10, 1, "2026-12-01T05:00:00Z", NewVideo, T0.AddHours(9), payload: 1500);              // đúng video, SavedAt cũ hơn nhưng đẩy lên SAU
        var moi = PutPair(10, 2, "2026-12-01T08:00:00Z", NewVideo, T0, payload: 2500);                // đúng video, SavedAt mới nhất trong các cặp ĐÚNG
        PutPair(10, 3, "2026-12-01T09:00:00Z", OldVideo, T0.AddHours(2), payload: 3500);              // SAI video, SavedAt lớn nhất
        _w.HubVideoIds[10] = NewVideo;

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(moi.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
    }

    [Fact]
    public async Task M1_KhongCapNaoDungVideoHienTai_DifferentVideo_ThieuMaThiUnverifiable()
    {
        PutPair(10, 1, "2026-12-01T10:00:00Z", OldVideo, T0);
        PutPair(10, 2, "2026-12-01T11:00:00Z", "vn-11110105-xua", T0.AddHours(1));
        _w.HubVideoIds[10] = NewVideo;
        Assert.Equal(VideoReasons.DifferentVideo, (await PlanAsync(Svc(), "SKU-1", 10)).Reason);

        PutPair(11, 3, "2026-12-01T10:00:00Z", OldVideo, T0);
        _w.HubVideoIds[11] = null;                                                                   // SP trên Hub không có mã video hiện hành: không chứng minh được gì
        Assert.Equal(VideoReasons.Unverifiable, (await PlanAsync(Svc(), "SKU-2", 11)).Reason);
    }

    // ── M2: bản Hub trượt kiểm → giữ kết luận CỤC BỘ ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PB3_NoneJson_HubCoBanCuKhongQuaDoiChieu_PhaiGiuLyDoCucBo()
    {
        _w.AddNone(10, VideoNoneReason.NoVideo);
        PutPair(10, 5, "2026-12-01T00:00:00Z", OldVideo);
        _w.HubVideoIds[10] = null;                                                                   // SP này KHÔNG còn video (JSON Hub không có mã video)

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Contains("SP gốc không có video", row.Reason);
    }

    [Fact]
    public async Task PB3_Partial_HubCoBanVideoKhac_PhaiGiuPartial()
    {
        var local = _w.AddVideo(10, shopeeVideoId: NewVideo, hubVideoId: NewVideo);
        File.WriteAllBytes(_w.Settings.VideoFileOf(10), [.. local, 0, 0]);                           // đang ghi dở
        PutPair(10, 5, "2026-12-01T00:00:00Z", OldVideo);
        _w.HubVideoIds[10] = NewVideo;

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoReasons.Partial, row.Reason);
    }

    [Fact]
    public async Task M2_NoneJsonKhac_HubCoBanSaiVideo_GiuNguyenLyDoTuNone_KhongPhaiDifferentVideo()
    {
        _w.AddNone(10, VideoNoneReason.CdnGone);
        PutPair(10, 5, "2026-12-01T00:00:00Z", OldVideo);
        _w.HubVideoIds[10] = NewVideo;                                                               // Hub có bản, nhưng là video cũ → trượt kiểm

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Contains("video gốc đã bị gỡ khỏi CDN", row.Reason);
    }

    [Fact]
    public async Task M2_BanCucBoKhoaFile_DangGhi_HoiHub_HubCoBanDung_DungBanHub()
    {
        // CheckDisk: file mp4 đang bị Harvest khoá (đang ghi) → coi là hỏng / dở VÀ phải hỏi Hub (nhánh `catch (IOException)`); Hub có bản đúng thì dùng.
        _w.AddVideo(10, shopeeVideoId: NewVideo, hubVideoId: NewVideo);
        var hubMp4 = PutPair(10, 5, "2026-12-01T00:00:00Z", NewVideo, payload: 3000);
        _w.HubVideoIds[10] = NewVideo;
        using var held = new FileStream(_w.Settings.VideoFileOf(10), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(hubMp4.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
    }

    [Fact]
    public async Task M2_BanCucBoKhoaFile_HubKhongCo_GiuPartial()
    {
        _w.AddVideo(10, shopeeVideoId: NewVideo, hubVideoId: NewVideo);
        using var held = new FileStream(_w.Settings.VideoFileOf(10), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoReasons.Partial, row.Reason);
    }

    // ── M7: meta rác nhớ trong phiên; dọn kho đệm chỉ đụng tên của mình ─────────────────────────────────────────────

    [Fact]
    public async Task M7_MetaRacTrenHub_MoiLanLapKeHoachKhongTaiLai_NhungMetaLoiMangThiThuLai()
    {
        PutPair(10, 1, "2026-12-01T00:00:00Z", NewVideo, T0);
        _w.HubVideoIds[10] = NewVideo;
        var metaName = _hub.Files.Keys.Single(k => k.EndsWith(".meta.mp4", StringComparison.Ordinal));
        _hub.Files[metaName] = [.. _hub.Files[metaName], .. "  "u8.ToArray()];                         // nội dung KHÁC nội dung đã đặt tên (SHA không khớp tên) = rác
        var svc = Svc();

        var first = await PlanAsync(svc, "SKU-1", 10);
        Assert.Equal(VideoReasons.HubUnreadable, first.Reason);
        Assert.Equal(1, _hub.MetaDownloads);

        for (var round = 0; round < 3; round++)
        {
            _clock = _clock.AddMinutes(10);                                                          // manifest hết hạn nhớ → hỏi lại manifest, NHƯNG meta rác đã biết thì không tải lại
            var again = (await svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None))[0];
            Assert.Equal(VideoReasons.HubUnreadable, again.Reason);
        }
        Assert.Equal(1, _hub.MetaDownloads);
        Assert.Equal(4, _hub.ManifestCalls);

        // Lỗi MẠNG khi tải meta thì KHÔNG nhớ là rác: Hub lành lại thì lượt sau dùng được.
        PutPair(11, 2, "2026-12-01T00:00:00Z", NewVideo, T0);
        _w.HubVideoIds[11] = NewVideo;
        _hub.MetaError = new HttpRequestException("rớt mạng giả");
        _clock = _clock.AddMinutes(10);                                                              // manifest hết hạn nhớ → thấy SP 11 vừa lên Hub
        await _w.Ledger("SKU-2", 11);
        var bad = (await svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(2), "SKU-2", "live")], CancellationToken.None))[0];
        Assert.Equal(VideoReasons.HubUnreadable, bad.Reason);
        _hub.MetaError = null;
        _clock = _clock.AddMinutes(10);
        var healed = (await svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(2), "SKU-2", "live")], CancellationToken.None))[0];
        Assert.Equal(VideoPlanRow.Ready, healed.Status);
    }

    [Fact]
    public async Task V7l_TranKhoDem_FileLaTrongKhoDemKhongBaoGioBiXoaDeNhuongCho()
    {
        var size = Mp4Builder.Build(2000, 1).Length;
        foreach (var id in new long[] { 10, 11 }) PutPair(id, (byte)id, "2026-12-01T00:00:00Z", NewVideo, payload: 2000);
        foreach (var id in new long[] { 10, 11 }) _w.HubVideoIds[id] = NewVideo;
        Directory.CreateDirectory(_cache);
        var stranger = Path.Combine(_cache, "ghi-chu-cua-nguoi-dung.mp4");                            // KHÔNG đúng dạng tên của mình
        File.WriteAllBytes(stranger, new byte[size]);
        File.SetLastWriteTimeUtc(stranger, _clock.AddDays(-5).UtcDateTime);                           // cũ nhất, quá "đang dùng" → ứng viên số một nếu code xoá bừa
        var svc = Svc(cacheMax: size + 100);                                                          // chỉ vừa MỘT bản của mình

        Assert.True((await svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None)).Ready);
        _clock = _clock.AddMinutes(10);
        Assert.True((await svc.PrepareFileAsync(VideoWorld.Shop, 11, CancellationToken.None)).Ready); // cần chỗ → dọn bản của mình (10), không động tới file lạ

        Assert.True(File.Exists(stranger));
        Assert.Empty(Directory.GetFiles(_cache, "hv-10-*.mp4"));
        Assert.Single(Directory.GetFiles(_cache, "hv-11-*.mp4"));
    }

    // ── M9 ──────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task M9_MetaHubCoBOM_VanDocDuoc_VaDung()
    {
        var mp4 = Mp4Builder.Build(2000, 4);
        var md5 = Convert.ToHexString(MD5.HashData(mp4)).ToLowerInvariant();
        var json = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, 10, "2026-12-01T00:00:00Z", "u", NewVideo, 15, mp4.Length, md5, "video/mp4", true, null), LocalMediaIo.JsonOptions);
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. json];
        _hub.Files[HubVideoFiles.Mp4Name(10, md5)] = mp4;
        _hub.Files[HubVideoFiles.MetaName(10, md5, withBom)] = withBom;                               // tên theo SHA của byte CÓ BOM
        _w.HubVideoIds[10] = NewVideo;

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);                                                 // đọc như VideoMeta.TryRead (File.ReadAllText bỏ BOM)
        Assert.Equal(mp4.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
    }

    [Fact]
    public void M9_ParseHubMeta_BOM_DocDuoc()
    {
        var md5 = new string('a', 32);
        var json = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, 10, "2026-12-01T00:00:00Z", "u", "vid", 15, 100, md5, "video/mp4", true, null), LocalMediaIo.JsonOptions);
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. json];
        Assert.True(HubVideoFiles.TryParse(HubVideoFiles.MetaName(10, md5, withBom), out var parsed));

        Assert.NotNull(HubVideoFiles.ParseHubMeta(10, parsed, withBom));
        Assert.NotNull(HubVideoFiles.ParseHubMeta(10, parsed with { MetaSha12 = HubVideoFiles.MetaSha12(json) }, json));
    }

    [Fact]
    public async Task M9_MayKhongCoNguonHub_KhongBaoGioNhanLyDoDangLayTuHub_KeHoachVaFile()
    {
        // Hub JSON (đối chiếu mã video) treo mãi: máy CÓ nguồn Hub video thì quá ngân sách → "đang lấy từ Hub"; máy KHÔNG có nguồn Hub (hành vi cũ) thì không có ngân sách nào cắt — chờ tới khi người gọi huỷ.
        _w.AddVideo(10);
        _w.HubGate = ct => Task.Delay(Timeout.Infinite, ct);
        await _w.Ledger("SKU-1", 10);
        var plain = _w.WithoutHub(planBudget: TimeSpan.FromMilliseconds(100), fileBudget: TimeSpan.FromMilliseconds(100));
        Assert.Equal(Timeout.InfiniteTimeSpan, plain.FileBudget);                                     // VideoServer cũng dùng con số này cho bước chờ cổng bộ nhớ

        using var cts = new CancellationTokenSource();
        var plan = plain.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], cts.Token);
        var file = plain.ResolveFileAsync(10, cts.Token);
        await Task.Delay(700);                                                                        // gấp bảy lần ngân sách đã khai
        Assert.False(plan.IsCompleted, "máy không có nguồn Hub bị cắt bởi ngân sách 'đang lấy từ Hub'");
        Assert.False(file.IsCompleted, "máy không có nguồn Hub bị cắt bởi ngân sách 'đang lấy từ Hub'");
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plan);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => file);

        // Có nguồn Hub thì vẫn bị cắt đúng như đã khai.
        var withHub = _w.WithHub(_hub, _cache, () => _clock, planBudget: TimeSpan.FromMilliseconds(100), fileBudget: TimeSpan.FromMilliseconds(100));
        Assert.Equal(TimeSpan.FromMilliseconds(100), withHub.FileBudget);
        var row = (await withHub.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-1", "live")], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)))[0];
        Assert.Equal(VideoReasons.HubFetching, row.Reason);
    }
}
