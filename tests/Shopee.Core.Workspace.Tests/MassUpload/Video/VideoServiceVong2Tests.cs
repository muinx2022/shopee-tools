using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>
/// Vòng sửa 2 phía máy xuất (plan 2026-12-01-harvest-day-media-len-hub.md, mục 8): V1 chọn cặp theo SavedAt, V5 hỏi thêm Hub khi bản cục bộ hỏng / .none.json / khác video, V7 ngân sách 110 giây + meta ≤ 1 MB + ổ đầy +
/// trần kho đệm trong phiên, V8 các chỗ phá còn lọt (cổng bộ nhớ 2 file, trần 3 lượt tải Hub, md5 ở hai bước, trần 30 MB, hằng 20 / 100 giây). Hub GIẢ, thư mục TẠM.
/// </summary>
public sealed class VideoServiceVong2Tests : IDisposable
{
    private readonly VideoWorld _w = new();
    private readonly FakeHubVideos _hub = new();
    private readonly string _cache;
    private DateTimeOffset _clock = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public VideoServiceVong2Tests() => _cache = Path.Combine(_w.Dir, "cache");

    public void Dispose() => _w.Dispose();

    private VideoService Svc(TimeSpan? planBudget = null, TimeSpan? fileBudget = null, long? cacheMax = null, FakeHubVideos? hub = null) =>
        _w.WithHub(hub ?? _hub, _cache, () => _clock, planBudget, fileBudget, cacheMax);

    private byte[] PutOnHub(long itemId, byte seed = 1, string savedAt = "2026-12-01T00:00:00Z", DateTimeOffset? mtime = null, string videoId = "vn-11110105-vid0001",
        string? hubVideoId = "same", int payload = 2000, FakeHubVideos? hub = null)
    {
        hub ??= _hub;
        var mp4 = Mp4Builder.Build(payload, seed);
        var md5 = Convert.ToHexString(MD5.HashData(mp4)).ToLowerInvariant();
        var meta = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, itemId, savedAt, "https://example.invalid/v.mp4", videoId, 15, mp4.Length, md5, "video/mp4", true, null),
            LocalMediaIo.JsonOptions);
        var (mp4Name, metaName) = (HubVideoFiles.Mp4Name(itemId, md5), HubVideoFiles.MetaName(itemId, md5, meta));
        hub.Files[mp4Name] = mp4;
        hub.Files[metaName] = meta;
        if (mtime is { } t) { hub.Mtimes[metaName] = t; hub.Mtimes[mp4Name] = t.AddSeconds(-1); }
        _w.HubVideoIds[itemId] = hubVideoId == "same" ? videoId : hubVideoId;
        return mp4;
    }

    private async Task<VideoPlanRow> PlanAsync(VideoService svc, string sku, long itemId)
    {
        await _w.Ledger(sku, itemId);
        return (await svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), sku, "live")], CancellationToken.None))[0];
    }

    // ── hằng số ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void V7_HangSo_NganSachDuoi110Giay_TrenMeta1MB_HubTai20Va100Giay()
    {
        Assert.True(VideoService.DefaultPlanBudget <= TimeSpan.FromSeconds(110));
        Assert.True(VideoService.DefaultFileBudget <= TimeSpan.FromSeconds(110));
        Assert.Equal(1024 * 1024, HubVideoFiles.MetaMaxBytes);
        Assert.Equal(TimeSpan.FromSeconds(20), HubClient.LimitedDownloadIdleTimeout);     // hạn không có byte mới
        Assert.Equal(TimeSpan.FromSeconds(100), HubClient.LimitedDownloadTotalTimeout);   // hạn tổng, dưới 120 giây của extension
        Assert.True(HubClient.LimitedDownloadTotalTimeout < TimeSpan.FromSeconds(120));
    }

    [Fact]
    public void N2_HubVideoSource_MacDinhDungHangCuaHubClient()
    {
        var source = new HubVideoSource(() => null);
        Assert.Equal(HubClient.LimitedDownloadIdleTimeout, source.IdleTimeout);
        Assert.Equal(HubClient.LimitedDownloadTotalTimeout, source.TotalTimeout);
        var custom = new HubVideoSource(() => null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(7));
        Assert.Equal((TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(7)), (custom.IdleTimeout, custom.TotalTimeout));
    }

    [Fact]
    public async Task V7_TaiMetaTranMotMB_TruyenXuongNguonHub()
    {
        PutOnHub(10);
        var row = await PlanAsync(Svc(), "SKU-1", 10);
        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(HubVideoFiles.MetaMaxBytes, _hub.LastMetaMaxBytes);
    }

    [Fact]
    public async Task V7_MetaHubQuaMotMB_HubUnreadable()
    {
        PutOnHub(10);
        var metaName = _hub.Files.Keys.Single(k => k.EndsWith(".meta.mp4", StringComparison.Ordinal));
        _hub.Files[metaName] = new byte[HubVideoFiles.MetaMaxBytes + 1];   // nguồn Hub ném InvalidDataException khi vượt trần
        var row = await PlanAsync(Svc(), "SKU-1", 10);
        Assert.Equal(VideoReasons.HubUnreadable, row.Reason);
    }

    // ── V1: chọn cặp theo SavedAt (không theo Mtime) ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task V1_HaiCapHopLe_ChonSavedAtLonNhat_DuMtimeCuHon()
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var newerMade = PutOnHub(10, seed: 1, savedAt: "2026-12-01T09:00:00Z", mtime: t0, payload: 2500);               // SavedAt MỚI nhưng máy đó đẩy lên Hub TRƯỚC (Mtime cũ)
        PutOnHub(10, seed: 2, savedAt: "2026-12-01T05:00:00Z", mtime: t0.AddHours(5), payload: 1500);                  // SavedAt cũ nhưng đẩy sau (Mtime mới)

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(newerMade.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);   // bản SavedAt lớn nhất, không phải Mtime lớn nhất
    }

    [Fact]
    public async Task V1_SavedAtBang_MtimeMoiHonThang()
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        PutOnHub(10, seed: 1, savedAt: "2026-12-01T09:00:00Z", mtime: t0, payload: 1500);
        var laterPush = PutOnHub(10, seed: 2, savedAt: "2026-12-01T09:00:00Z", mtime: t0.AddHours(2), payload: 2500);

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(laterPush.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
    }

    [Fact]
    public async Task V1_MotTrongHaiCapKhongDocDuocMeta_HubUnreadable_KhongPhucVuBanCuNham()
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        PutOnHub(10, seed: 1, savedAt: "2026-12-01T05:00:00Z", mtime: t0, payload: 1500);
        PutOnHub(10, seed: 2, savedAt: "2026-12-01T09:00:00Z", mtime: t0.AddHours(1), payload: 2500);
        var newerMeta = _hub.Files.Keys.Where(k => k.EndsWith(".meta.mp4", StringComparison.Ordinal)).OrderByDescending(k => _hub.Mtimes[k]).First();
        _hub.MetaGate = (name, _) => name == newerMeta ? throw new HttpRequestException("lỗi mạng giả") : Task.CompletedTask;

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoReasons.HubUnreadable, row.Reason);   // bản có thể là mới nhất chưa đọc được → không đưa bản cũ
    }

    // ── V5: hỏi thêm Hub khi bản cục bộ là của video khác ────────────────────────────────────────────────────────────

    [Fact]
    public async Task V5_BanCucBoLaVideoCu_HubCoBanDungVideoHienTai_DungBanHub()
    {
        _w.AddVideo(10, shopeeVideoId: "vn-11110105-cu", hubVideoId: "vn-11110105-moi");
        var hubMp4 = PutOnHub(10, seed: 5, videoId: "vn-11110105-moi", hubVideoId: "same", payload: 3000);
        var before = Directory.GetFileSystemEntries(_w.Settings.VideosDir).OrderBy(x => x).ToList();
        var svc = Svc();

        var row = await PlanAsync(svc, "SKU-1", 10);
        var file = await svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(hubMp4.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
        Assert.True(file.Ready);
        Assert.Equal(before, Directory.GetFileSystemEntries(_w.Settings.VideosDir).OrderBy(x => x).ToList());   // không đụng thư mục video của Harvest
    }

    [Fact]
    public async Task V5_BanCucBoLaVideoCu_HubCungKhongDungVideoHienTai_GiuDifferentVideo()
    {
        _w.AddVideo(10, shopeeVideoId: "vn-11110105-cu", hubVideoId: "vn-11110105-moi");
        PutOnHub(10, seed: 5, videoId: "vn-11110105-cu", hubVideoId: "vn-11110105-moi");
        var row = await PlanAsync(Svc(), "SKU-1", 10);
        Assert.Equal(VideoReasons.DifferentVideo, row.Reason);
    }

    [Fact]
    public async Task V5_BanCucBoLaVideoCu_HubKhongCo_GiuDifferentVideo_VaBanCucBoHopLeLuonThang()
    {
        _w.AddVideo(10, shopeeVideoId: "vn-11110105-cu", hubVideoId: "vn-11110105-moi");
        Assert.Equal(VideoReasons.DifferentVideo, (await PlanAsync(Svc(), "SKU-1", 10)).Reason);

        // Bản cục bộ HỢP LỆ (đúng video hiện tại) thắng: không hỏi Hub dù Hub có bản khác.
        _w.AddVideo(11);
        PutOnHub(11, seed: 9, payload: 3000);
        var hub2 = new FakeHubVideos();
        var svc = Svc(hub: hub2);
        var row = await PlanAsync(svc, "SKU-2", 11);
        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(0, hub2.ManifestCalls);
    }

    [Theory]
    [InlineData("thieu-mp4")]
    [InlineData("lech-co")]
    public async Task V5_Mp4CucBoThieuHoacLechCo_HubCoBanDung_DungBanHub(string kind)
    {
        var local = _w.AddVideo(10, writeMp4: kind != "thieu-mp4");
        if (kind == "lech-co") File.WriteAllBytes(_w.Settings.VideoFileOf(10), [.. local, 0, 0]);   // mp4 dài hơn json khai (đang ghi dở)
        var hubMp4 = PutOnHub(10, seed: 5, payload: 3000);

        var row = await PlanAsync(Svc(), "SKU-1", 10);

        Assert.Equal(VideoPlanRow.Ready, row.Status);
        Assert.Equal(hubMp4.Length + Mp4Md5Changer.TrailerBytes, row.Bytes);
    }

    // ── V7: ngân sách ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task V7_ManifestHubTreo_QuaNganSach_HubFetching_KhongBaoNhamKhongDocDuocHub()
    {
        PutOnHub(10);
        _hub.ManifestGate = ct => Task.Delay(Timeout.Infinite, ct);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var row = await PlanAsync(Svc(planBudget: TimeSpan.FromMilliseconds(400)), "SKU-1", 10).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}");
        Assert.Equal(VideoReasons.HubFetching, row.Reason);
    }

    [Fact]
    public async Task V7_DoiChieuMaVideoTrenHubTreo_QuaNganSach_HubFetching_KhongGanVideoChuaXacMinh()
    {
        _w.AddVideo(10);                                  // bản cục bộ hợp lệ, chỉ còn bước đối chiếu mã video với JSON Hub
        _w.HubGate = ct => Task.Delay(Timeout.Infinite, ct);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var row = await PlanAsync(Svc(planBudget: TimeSpan.FromMilliseconds(400)), "SKU-1", 10).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}");
        Assert.Equal(VideoPlanRow.Skip, row.Status);
        Assert.Equal(VideoReasons.HubFetching, row.Reason);
    }

    [Fact]
    public async Task V7_LayFile_NganSachChungGomMetaVaTaiMp4_QuaThiTraHubFetching()
    {
        PutOnHub(10);
        _hub.MetaDelay = () => Task.Delay(400);                              // meta ăn 400 ms của ngân sách 900 ms
        _hub.Mp4GateCt = (_, ct) => Task.Delay(Timeout.Infinite, ct);        // mp4 tải mãi
        var svc = Svc(fileBudget: TimeSpan.FromMilliseconds(900));
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var ticket = await svc.ResolveFileAsync(10, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(ticket.Ready);
        Assert.Equal(VideoReasons.HubFetching, ticket.Reason);               // lý do thử lại, không phải "không đọc được Hub"
        Assert.InRange(sw.Elapsed, TimeSpan.FromMilliseconds(700), TimeSpan.FromSeconds(8));
        Assert.Empty(Directory.Exists(_cache) ? Directory.GetFiles(_cache) : []);
    }

    [Fact]
    public async Task V7_LayFile_NguoiGoiHuy_VanNemHuy_KhongNuotThanhHubFetching()
    {
        PutOnHub(10);
        _hub.Mp4GateCt = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        using var cts = new CancellationTokenSource();
        var svc = Svc();
        var t = svc.ResolveFileAsync(10, cts.Token);
        await Task.Delay(100);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
    }

    [Fact]
    public async Task V7_OKhoDemDay_LyDoRieng_KhongBaoKhongDocDuocHub()
    {
        PutOnHub(10);
        _hub.Mp4Error = new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
        var svc = Svc();

        var r = await svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);

        Assert.Equal(VideoReasons.CacheDiskFull, r.Reason);
        Assert.NotEqual(VideoReasons.HubUnreadable, r.Reason);
        Assert.Empty(Directory.GetFiles(_cache));
    }

    [Fact]
    public async Task V7_LoiMangKhiTaiMp4_VanLaHubUnreadable_KhongNhamVoiOĐay()
    {
        PutOnHub(10);
        _hub.Mp4Error = new HttpRequestException("rớt");
        var r = await Svc().PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None);
        Assert.Equal(VideoReasons.HubUnreadable, r.Reason);
    }

    [Fact]
    public async Task V7_TranKhoDem_ApCaTrongPhien_DonBanCuNhatKhongDangDung_TruocKhiTai()
    {
        var size = Mp4Builder.Build(2000, 1).Length;
        foreach (var id in new long[] { 10, 11, 12 }) PutOnHub(id, seed: (byte)id, payload: 2000);
        var svc = Svc(cacheMax: size * 2 + 100);   // chỉ vừa HAI bản
        string Cached(long id) => Directory.GetFiles(_cache, $"hv-{id}-*.mp4").SingleOrDefault() ?? "";

        Assert.True((await svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None)).Ready);
        _clock = _clock.AddMinutes(10);
        Assert.True((await svc.PrepareFileAsync(VideoWorld.Shop, 11, CancellationToken.None)).Ready);
        _clock = _clock.AddMinutes(10);
        Assert.NotEqual("", Cached(10));
        Assert.True((await svc.PrepareFileAsync(VideoWorld.Shop, 12, CancellationToken.None)).Ready);   // thêm bản thứ ba → phải dọn bản cũ nhất (10)

        Assert.Equal("", Cached(10));
        Assert.NotEqual("", Cached(11));
        Assert.NotEqual("", Cached(12));
        Assert.True(Directory.GetFiles(_cache).Sum(f => new FileInfo(f).Length) <= size * 2 + 100);
    }

    [Fact]
    public async Task V7_TranKhoDem_BanVuaDung_KhongBiDonDuTran()
    {
        var size = Mp4Builder.Build(2000, 1).Length;
        foreach (var id in new long[] { 10, 11 }) PutOnHub(id, seed: (byte)id, payload: 2000);
        var svc = Svc(cacheMax: size + 100);       // chỉ vừa MỘT bản
        Assert.True((await svc.PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None)).Ready);
        _clock = _clock.AddSeconds(30);            // bản 10 vừa dùng 30 giây trước: coi là đang dùng

        Assert.True((await svc.PrepareFileAsync(VideoWorld.Shop, 11, CancellationToken.None)).Ready);

        Assert.Single(Directory.GetFiles(_cache, "hv-10-*.mp4"));   // không xoá bản đang dùng (kho tạm vượt trần còn hơn cắt ngang lượt gửi)
        Assert.Single(Directory.GetFiles(_cache, "hv-11-*.mp4"));
    }

    // ── V8 ───────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task B33g_TranTaiMp4_TruyenXuongNguonHubLa30MB()
    {
        PutOnHub(10);
        Assert.True((await Svc().PrepareFileAsync(VideoWorld.Shop, 10, CancellationToken.None)).Ready);
        Assert.Equal(ShopeeVideoLimits.MaxBytes, _hub.LastMp4MaxBytes);
        Assert.Equal(30L * 1024 * 1024, _hub.LastMp4MaxBytes);
    }

    [Fact]
    public async Task B33k_Mp4TrenHubLechMd5CungCo_ResolveKhongSanSang_KhongCoFileNaoTrongKhoDem()
    {
        var mp4 = PutOnHub(10);
        var name = _hub.Files.Keys.Single(k => k.EndsWith(".mp4", StringComparison.Ordinal) && !k.EndsWith(".meta.mp4", StringComparison.Ordinal));
        var tampered = (byte[])mp4.Clone();
        tampered[^1] ^= 0xFF;                                     // cùng cỡ, khác nội dung
        _hub.Files[name] = tampered;

        var ticket = await Svc().ResolveFileAsync(10, CancellationToken.None);

        Assert.False(ticket.Ready);                               // bắt ở bước tải (không để lọt vào kho đệm rồi mới bị bắt ở bước đọc)
        Assert.Equal(VideoReasons.Partial, ticket.Reason);
        Assert.Empty(Directory.GetFiles(_cache));
    }

    [Fact]
    public async Task B33j_BanDemBiThayGiuaHaiBuoc_ReadFileKiemLaiMd5_Partial_XoaBanDem()
    {
        PutOnHub(10);
        var svc = Svc();
        var ticket = await svc.ResolveFileAsync(10, CancellationToken.None);
        Assert.True(ticket.Ready);
        var bytes = File.ReadAllBytes(ticket.Path!);
        bytes[^1] ^= 0xFF;                                        // file bị thay (cùng cỡ) giữa bước 1 và bước 2
        File.WriteAllBytes(ticket.Path!, bytes);

        var r = await svc.ReadFileAsync(ticket, VideoWorld.Shop, 10, CancellationToken.None);

        Assert.Equal(VideoReasons.Partial, r.Reason);
        Assert.False(File.Exists(ticket.Path!));                  // bản đệm hỏng bị xoá: lần sau tải lại
    }

    [Fact]
    public async Task B33a_BanDemKhacCo_KhongDuocDungLai_TaiLai()
    {
        var mp4 = PutOnHub(10);
        var svc = Svc();
        var first = await svc.ResolveFileAsync(10, CancellationToken.None);
        File.WriteAllBytes(first.Path!, [.. mp4, 1, 2, 3]);       // bản đệm dài hơn
        _hub.Mp4Downloads = 0;

        var again = await svc.ResolveFileAsync(10, CancellationToken.None);

        Assert.True(again.Ready);
        Assert.Equal(1, _hub.Mp4Downloads);                       // không dùng lại bản sai cỡ
        Assert.Equal(mp4.Length, new FileInfo(again.Path!).Length);
    }

    [Fact]
    public async Task B32j2_MetaTaiSongSongDungBangBon()
    {
        var inputs = new List<VideoPlanInput>();
        for (var i = 1; i <= 24; i++)
        {
            PutOnHub(100 + i, seed: (byte)i);
            await _w.Ledger($"SKU-{i}", 100 + i);
            inputs.Add(new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(i), $"SKU-{i}", "live"));
        }
        _hub.MetaDelay = () => Task.Delay(60);

        await Svc().PlanAsync(VideoWorld.Shop, inputs, CancellationToken.None);

        Assert.Equal(VideoService.MetaParallelism, _hub.MaxConcurrentMeta);   // đúng 4, không hơn không kém
        Assert.Equal(4, VideoService.MetaParallelism);
    }

    [Fact]
    public async Task V8_TranBaLuotTaiMp4HubCungLuc()
    {
        var gate = new TaskCompletionSource();
        _hub.Mp4Gate = () => gate.Task;
        foreach (var id in new long[] { 1, 2, 3, 4, 5 }) PutOnHub(id, seed: (byte)id);
        var svc = Svc();
        var tickets = new[] { 1L, 2, 3, 4, 5 }.Select(id => svc.ResolveFileAsync(id, CancellationToken.None)).ToList();

        for (var spin = 0; _hub.MaxConcurrentMp4 < 3 && spin < 500; spin++) await Task.Delay(10);
        await Task.Delay(300);                                    // cho dư thời gian để lượt thứ 4, 5 (nếu bị lọt qua) lộ ra
        Assert.Equal(VideoService.HubDownloadParallelism, _hub.MaxConcurrentMp4);
        Assert.Equal(3, VideoService.HubDownloadParallelism);
        gate.SetResult();

        foreach (var t in await Task.WhenAll(tickets)) Assert.True(t.Ready);
        Assert.Equal(3, _hub.MaxConcurrentMp4);
    }

    [Theory]
    [InlineData("hop-le", true)]
    [InlineData("md5-khac-ten", false)]
    [InlineData("md5-khong-phai-hex", false)]
    [InlineData("sai-itemid", false)]
    [InlineData("sai-sha", false)]
    [InlineData("bytes-0", false)]
    [InlineData("bytes-31mb", false)]
    [InlineData("sai-phien-ban", false)]
    [InlineData("khong-phai-json", false)]
    public void B32d_ParseHubMeta_MotLuatChoCaHaiMay(string kind, bool valid)
    {
        var md5 = new string('a', 32);
        var meta = new VideoMeta(VideoMeta.CurrentVersion, 10, "2026-12-01T00:00:00Z", "u", "vid", 15, 100, md5, "video/mp4", true, null);
        meta = kind switch
        {
            "md5-khac-ten" => meta with { Md5 = new string('b', 32) },
            "md5-khong-phai-hex" => meta with { Md5 = new string('z', 32) },
            "sai-itemid" => meta with { ItemId = 11 },
            "bytes-0" => meta with { Bytes = 0 },
            "bytes-31mb" => meta with { Bytes = 31L * 1024 * 1024 },
            "sai-phien-ban" => meta with { Version = 99 },
            _ => meta,
        };
        var bytes = kind == "khong-phai-json" ? "{ xx"u8.ToArray() : JsonSerializer.SerializeToUtf8Bytes(meta, LocalMediaIo.JsonOptions);
        var nameSha = kind == "sai-sha" ? new string('0', 12) : HubVideoFiles.MetaSha12(bytes);
        Assert.True(HubVideoFiles.TryParse(HubVideoFiles.MetaName(10, md5, nameSha), out var parsed));

        var got = HubVideoFiles.ParseHubMeta(10, parsed, bytes);

        Assert.Equal(valid, got is not null);
    }

    // ── VideoServer: cổng bộ nhớ 2 file + ngân sách ──────────────────────────────────────────────────────────────────

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task V8_VideoServer_ToiDaHaiFileTrongBoNhoCungLuc()
    {
        foreach (var id in new long[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }) _w.AddVideo(id);
        using var srv = new VideoServer(_w.Service, () => "tok", FreePort());
        var inGate = 0;
        var max = 0;
        var release = new TaskCompletionSource();
        srv.AfterReadForTest = async () =>
        {
            var n = Interlocked.Increment(ref inGate);
            lock (this) max = Math.Max(max, n);
            await release.Task;
            Interlocked.Decrement(ref inGate);
        };
        Assert.True(srv.Start().IsRunning);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("X-Api-Token", "tok");
        var reqs = new long[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }.Select(id => http.GetAsync($"{srv.Prefix}api/video/file?shopId={VideoWorld.Shop}&itemId={id}")).ToList();

        for (var spin = 0; Volatile.Read(ref inGate) < 8 && spin < 500; spin++) await Task.Delay(10);
        await Task.Delay(300);                                    // dư thời gian để yêu cầu thứ 9 (nếu lọt cổng) lộ ra
        Assert.Equal(8, Volatile.Read(ref max));
        release.SetResult();

        foreach (var t in reqs) { using var res = await t; Assert.Equal(HttpStatusCode.OK, res.StatusCode); }
        Assert.Equal(8, max);
        Assert.Equal(8, VideoServer.TranFileDongThoi);
    }

    [Fact]
    public async Task VideoServer_BaFileChongNhau_KhongBiTuChoiViCong2()
    {
        foreach (var id in new long[] { 1, 2, 3 }) _w.AddVideo(id);
        using var srv = new VideoServer(_w.Service, () => "tok", FreePort());
        var inGate = 0;
        var release = new TaskCompletionSource();
        srv.AfterReadForTest = async () =>
        {
            Interlocked.Increment(ref inGate);
            await release.Task;
            Interlocked.Decrement(ref inGate);
        };
        Assert.True(srv.Start().IsRunning);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("X-Api-Token", "tok");
        var reqs = new[] { 1L, 2, 3 }.Select(id => http.GetAsync($"{srv.Prefix}api/video/file?shopId={VideoWorld.Shop}&itemId={id}")).ToList();
        for (var spin = 0; Volatile.Read(ref inGate) < 3 && spin < 500; spin++) await Task.Delay(10);
        Assert.Equal(3, Volatile.Read(ref inGate));
        release.SetResult();
        foreach (var t in reqs) { using var res = await t; Assert.Equal(HttpStatusCode.OK, res.StatusCode); }
    }

    [Fact]
    public async Task V7_VideoServer_ChoCongBoNhoQuaNganSach_409HubFetching()
    {
        foreach (var id in new long[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }) _w.AddVideo(id);
        var svc = Svc(fileBudget: TimeSpan.FromMilliseconds(800));
        using var srv = new VideoServer(svc, () => "tok", FreePort());
        var release = new TaskCompletionSource();
        var held = 0;
        srv.AfterReadForTest = async () => { Interlocked.Increment(ref held); await release.Task; };   // tám yêu cầu đầu giữ cổng
        Assert.True(srv.Start().IsRunning);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("X-Api-Token", "tok");
        string Url(long id) => $"{srv.Prefix}api/video/file?shopId={VideoWorld.Shop}&itemId={id}";
        var first = new long[] { 1, 2, 3, 4, 5, 6, 7, 8 }.Select(id => http.GetAsync(Url(id))).ToArray();
        for (var spin = 0; Volatile.Read(ref held) < 8 && spin < 500; spin++) await Task.Delay(10);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        using var third = await http.GetAsync(Url(9));                    // chờ cổng bộ nhớ quá ngân sách 800 ms

        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        Assert.Contains(VideoReasons.HubFetching, await third.Content.ReadAsStringAsync());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}");
        release.SetResult();
        foreach (var t in first) { using var res = await t; Assert.Equal(HttpStatusCode.OK, res.StatusCode); }
    }

    [Fact]
    public async Task V7_VideoServer_LayFileQuaNganSach_409HubFetching_KhongTreoDenKhiExtensionHetGio()
    {
        PutOnHub(10);
        _hub.Mp4GateCt = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        var svc = Svc(fileBudget: TimeSpan.FromMilliseconds(700));
        using var srv = new VideoServer(svc, () => "tok", FreePort());
        Assert.True(srv.Start().IsRunning);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("X-Api-Token", "tok");
        var sw = System.Diagnostics.Stopwatch.StartNew();

        using var res = await http.GetAsync($"{srv.Prefix}api/video/file?shopId={VideoWorld.Shop}&itemId=10");
        var body = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains(VideoReasons.HubFetching, body);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"mất {sw.Elapsed}");
    }
}
