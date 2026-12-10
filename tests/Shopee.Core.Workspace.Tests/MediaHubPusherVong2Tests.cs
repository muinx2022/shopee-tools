using System.Net;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;

namespace Shopee.Core.Tests;

/// <summary>
/// Vòng sửa 2 của bộ đẩy media (plan 2026-12-01-harvest-day-media-len-hub.md, mục 8): V1 hai máy cùng đẩy (so SavedAt), V2 ảnh lỗi dai dẳng không chặn video, V3 không cản file Harvest đang ghi,
/// V4 sổ đếm riêng ảnh / video + thư mục lỗi chỉ dừng phần của nó, V8 các chỗ phá còn lọt. Cổng Hub GIẢ, thư mục TẠM — không đụng ổ / %APPDATA% / Hub thật.
/// </summary>
public sealed class MediaHubPusherVong2Tests
{
    private static HttpRequestException Net() => new("lỗi mạng giả");

    private static HttpRequestException Http(HttpStatusCode code) => new("Hub trả lỗi giả", null, code);

    /// <summary>Đặt lên Hub một cặp video HỢP LỆ của máy KHÁC cho itemId (mp4 + meta đúng tên / SHA / md5). Trả (tên mp4, tên meta, bytes meta).</summary>
    /// <param name="videoId">Mã video Shopee của bản máy khác. Mặc định = mã của <see cref="PushWorld.AddVideo"/>: các bài V1 mô tả hai máy cào CÙNG một video. Vòng 3 (M1): mã KHÁC nhau = hai VIDEO khác nhau
    /// (<c>SavedAt</c> là giờ tải xong, không nói bản nào đúng) nên không so SavedAt để bỏ đẩy / xoá — bài V1 cũ vì vậy không còn để mã lạ "vn-may-khac".</param>
    internal static (string Mp4, string Meta, byte[] MetaBytes) PutForeignPair(FakeMediaPort port, long itemId, string savedAt, byte seed, DateTimeOffset? mtime = null, string videoId = PushWorld.DefaultVideoId)
    {
        var mp4 = LocalMediaTestKit.Mp4(3000 + seed);
        mp4[20] = seed;
        var md5 = LocalMediaIo.Md5Hex(mp4);
        var meta = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, itemId, savedAt, "https://other.invalid/v.mp4", videoId, 15, mp4.Length, md5, "video/mp4", true, null),
            LocalMediaIo.JsonOptions);
        var (mp4Name, metaName) = (HubVideoFiles.Mp4Name(itemId, md5), HubVideoFiles.MetaName(itemId, md5, meta));
        port.Files[mp4Name] = mp4;
        port.Files[metaName] = meta;
        port.Mtimes[mp4Name] = mtime ?? DateTimeOffset.UtcNow;
        port.Mtimes[metaName] = mtime ?? DateTimeOffset.UtcNow;
        return (mp4Name, metaName, meta);
    }

    // ── V1: hai máy cùng đẩy ─────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("2026-12-01T11:00:00Z")]   // Hub mới hơn
    [InlineData("2026-12-01T10:00:00Z")]   // bằng nhau
    public async Task V1_HubCoBanMoiHonHoacBang_KhongDay_KhongXoa_GhiSo_Dem(string hubSavedAt)
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (hubMp4, hubMeta, _) = PutForeignPair(w.Port, 1001, hubSavedAt, 7);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Empty(w.Port.Uploads);                                   // không đẩy
        Assert.Empty(w.Port.Deleted);                                   // không xoá
        Assert.Contains(hubMp4, w.Port.Files.Keys);
        Assert.Contains(hubMeta, w.Port.Files.Keys);
        Assert.Equal(1, r.Progress.VideosHubNewer);                     // đếm
        Assert.Equal(0, r.Progress.VideosPushed);
        Assert.Contains("Hub có bản mới hơn 1", r.Summary());
        Assert.True(w.LedgerHasVideo(1001));                            // ghi sổ để không lặp
        Assert.Equal(1, r.Progress.ItemsDone);

        w.Port.Downloaded.Clear();
        var again = await w.Pusher.RunAsync();                          // lượt sau: sổ nhớ → không hỏi, không tải lại
        Assert.Equal(0, again.Progress.ItemsTotal);
        Assert.Empty(w.Port.Downloaded);
    }

    [Fact]
    public async Task V1_HubCoBanCuHon_DayRoiXoaBanCu_MetaTruocMp4Sau()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (oldMp4, oldMeta, _) = PutForeignPair(w.Port, 1001, "2026-11-30T10:00:00Z", 7);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(0, r.Progress.VideosHubNewer);
        Assert.Equal([w.Mp4Name(1001), w.MetaName(1001)], w.Port.Uploads);
        Assert.Equal([oldMeta, oldMp4], w.Port.Deleted);
        Assert.DoesNotContain(oldMp4, w.Port.Files.Keys);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task V1_KhongDocDuocMetaHub_KhongDay_KhongXoa_KhongGhiSo_LoiRiengSP()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (hubMp4, hubMeta, _) = PutForeignPair(w.Port, 1001, "2026-11-30T10:00:00Z", 7);
        w.Port.DownloadThrow = _ => Http(HttpStatusCode.InternalServerError);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Empty(w.Port.Uploads);
        Assert.Empty(w.Port.Deleted);
        Assert.Equal(1, r.Progress.VideosFailed);
        Assert.Contains("meta", r.Progress.LastError);
        Assert.False(w.LedgerHasVideo(1001));
        Assert.Contains(hubMp4, w.Port.Files.Keys);
        Assert.Contains(hubMeta, w.Port.Files.Keys);

        // Hub đọc lại được: lượt kế chạy bình thường (bản cũ hơn → đẩy + xoá).
        w.Port.DownloadThrow = null;
        var again = await w.Pusher.RunAsync();
        Assert.Equal(1, again.Progress.VideosPushed);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task V1_HubTraLoiHttp_BaSPLoiDocMeta_KhongBaoMatKetNoi_NhungKhongNoiDuocThiCo()
    {
        foreach (var answered in new[] { true, false })
        {
            using var w = new PushWorld();
            for (var id = 1; id <= 4; id++)
            {
                w.AddVideo(id, savedAt: $"2026-12-01T1{id}:00:00Z");
                PutForeignPair(w.Port, id, "2026-11-30T10:00:00Z", (byte)id);
            }
            w.Port.DownloadThrow = _ => answered ? Http(HttpStatusCode.BadGateway) : Net();

            var r = await w.Pusher.RunAsync();

            if (answered)
            {
                Assert.Equal(MediaPushOutcome.Completed, r.Outcome);        // Hub trả lời HTTP: lỗi riêng từng SP, bộ đếm mất kết nối không nhúc nhích
                Assert.Equal(4, r.Progress.VideosFailed);
            }
            else
            {
                Assert.Equal(MediaPushOutcome.ConnectionLost, r.Outcome);   // không nối được ở 3 video liên tiếp
            }
            Assert.Empty(w.Port.Uploads);
            Assert.Empty(w.Port.Deleted);
        }
    }

    [Fact]
    public async Task V1_Token401KhiDocMetaHub_DungHan()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        PutForeignPair(w.Port, 1001, "2026-11-30T10:00:00Z", 7);
        w.Port.DownloadThrow = _ => Http(HttpStatusCode.Unauthorized);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
        Assert.Empty(w.Port.Uploads);
    }

    [Theory]
    [InlineData("khongphaijson")]
    [InlineData("sai-itemid")]
    [InlineData("qua-lon")]
    [InlineData("sai-ten")]
    public async Task V1_MetaHubRac_DayBanMinh_KhongXoaRac(string kind)
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (hubMp4, hubMeta, good) = PutForeignPair(w.Port, 1001, "2026-12-02T10:00:00Z", 7);   // trông MỚI hơn nếu đọc được
        w.Port.DownloadOverride = name => name != hubMeta ? w.Port.Files.GetValueOrDefault(name) : kind switch
        {
            "khongphaijson" => "{ khong phai json"u8.ToArray(),
            "sai-itemid" => JsonSerializer.SerializeToUtf8Bytes(JsonSerializer.Deserialize<VideoMeta>(good, LocalMediaIo.JsonOptions)! with { ItemId = 9999 }, LocalMediaIo.JsonOptions),
            "qua-lon" => new byte[HubVideoFiles.MetaMaxBytes + 1],
            _ => [.. good, .. "  "u8.ToArray()],   // nội dung khác nội dung đã đặt tên (SHA không khớp tên)
        };

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(0, r.Progress.VideosFailed);
        Assert.Equal([w.Mp4Name(1001), w.MetaName(1001)], w.Port.Uploads);   // đẩy bản mình
        Assert.Empty(w.Port.Deleted);                                         // không xoá rác
        Assert.Contains(hubMp4, w.Port.Files.Keys);
        Assert.Contains(hubMeta, w.Port.Files.Keys);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task V1_MetaMoCoiTrenHub_MayKhacDangDayDo_KhongTinhLaCapHopLe_DayBanMinh_KhongXoa()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (hubMp4, hubMeta, _) = PutForeignPair(w.Port, 1001, "2026-12-02T10:00:00Z", 7);
        w.Port.Files.Remove(hubMp4);                                  // máy kia mới đẩy meta... mp4 chưa lên / vừa mất: không phải cặp hợp lệ

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(0, r.Progress.VideosHubNewer);
        Assert.Empty(w.Port.Deleted);                                  // không xoá đồ của máy khác
        Assert.Empty(w.Port.Downloaded);                               // và không mất công tải meta mồ côi
        Assert.Contains(hubMeta, w.Port.Files.Keys);
    }

    [Fact]
    public async Task V1_MetaHubVuaBiXoa404_KhongTinh_DayBanMinh()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (_, hubMeta, _) = PutForeignPair(w.Port, 1001, "2026-12-02T10:00:00Z", 7);
        w.Port.DownloadOverride = name => name == hubMeta ? null : w.Port.Files.GetValueOrDefault(name);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(0, r.Progress.VideosHubNewer);
        Assert.Empty(w.Port.Deleted);
    }

    [Fact]
    public async Task V1_KiemLaiTatCa_CungLuat_HubMoiHonKhongDay_HubCuHonDayVaXoa()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (hubMp4, hubMeta, _) = PutForeignPair(w.Port, 1001, "2026-12-03T10:00:00Z", 7);
        await w.Pusher.RunAsync();   // ghi sổ (Hub mới hơn)
        w.Port.Uploads.Clear();
        var all = new MediaPushOptions(MediaPushMode.KiemLaiTatCa);

        var newer = await w.Pusher.RunAsync(all);

        Assert.Empty(w.Port.Uploads);
        Assert.Empty(w.Port.Deleted);
        Assert.Equal(1, newer.Progress.VideosHubNewer);

        // Hub nay chỉ còn bản CŨ hơn (máy kia cào lại bản cũ…): kiểm lại thì đẩy bản mình + xoá bản cũ.
        w.Port.Files.Remove(hubMp4);
        w.Port.Files.Remove(hubMeta);
        PutForeignPair(w.Port, 1001, "2026-11-01T10:00:00Z", 9);
        var older = await w.Pusher.RunAsync(all);
        Assert.Equal(1, older.Progress.VideosPushed);
        Assert.Equal(2, w.Port.Deleted.Count);
    }

    [Theory]
    [InlineData(false)]   // máy A đẩy trước
    [InlineData(true)]    // máy B (bản mới hơn) đẩy trước
    public async Task V1_HaiMayChungMotHub_CaHaiThuTuDay_LapBaLuot_BanMoiLuonCon_SoPutDeleteKhongTangMai(bool newerFirst)
    {
        using var a = new PushWorld();   // bản CŨ
        using var b = new PushWorld();   // bản MỚI
        a.Port.MtimeClock = () => DateTimeOffset.UtcNow;
        b.ActivePort = a.Port;           // hai máy chung MỘT Hub giả
        a.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", seed: 1);
        b.AddVideo(1001, savedAt: "2026-12-01T11:00:00Z", seed: 2);
        var all = new MediaPushOptions(MediaPushMode.KiemLaiTatCa);
        var first = newerFirst ? b : a;
        var second = newerFirst ? a : b;
        var traffic = new List<int>();

        for (var round = 1; round <= 3; round++)
        {
            await first.Pusher.RunAsync(all);
            await second.Pusher.RunAsync(all);
            traffic.Add(a.Port.Uploads.Count + a.Port.Deleted.Count);
            // sau mỗi vòng: Hub CHỈ còn cặp của bản mới hơn (máy B)
            Assert.Equal(new[] { b.Mp4Name(1001), b.MetaName(1001) }.OrderBy(x => x, StringComparer.Ordinal), a.Port.Files.Keys.OrderBy(x => x, StringComparer.Ordinal));
        }

        Assert.Equal(traffic[0], traffic[1]);   // không tăng mãi
        Assert.Equal(traffic[0], traffic[2]);
    }

    // ── V2: ảnh lỗi dai dẳng không được chặn video ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task V2_HubConTraLoiHttp_AnhLoiDaiDang_DungRiengAnh_VanDayVideo_KhongPhaiConnectionLost()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4]);
        w.AddVideo(2002);
        w.NewPusher(imageParallelism: 1);
        w.Port.PutHook = (_, _) => (HttpStatusCode.InternalServerError, null, null);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);               // KHÔNG phải ConnectionLost
        Assert.Contains("Hub liên tục từ chối một số ảnh", r.ImagesStopped);
        Assert.Contains("500", r.ImagesStopped);                            // kèm mã HTTP
        Assert.Equal(1, r.Progress.VideosPushed);                           // video vẫn đẩy
        Assert.Equal([w.Mp4Name(2002), w.MetaName(2002)], w.Port.Uploads);
        Assert.False(w.LedgerHasImages(1001, [1, 2, 3, 4]));
        Assert.True(w.LedgerHasVideo(2002));
    }

    [Fact]
    public async Task V2_HubTraLoiHttpNhungHoiLaiDungLuongCungHong_MatKetNoi_KhongDayVideo()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4]);
        w.AddVideo(2002);
        w.NewPusher(imageParallelism: 1);
        w.Port.PutHook = (_, _) => (HttpStatusCode.BadGateway, null, null);
        w.Port.StatsError = Net();

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.ConnectionLost, r.Outcome);
        Assert.Empty(w.Port.Uploads);
    }

    [Fact]
    public async Task V2_HubTraLoiHttpRoiHoiLaiDungLuongBi401_DungHanVoiTokenSai()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4]);
        w.AddVideo(2002);
        w.NewPusher(imageParallelism: 1);
        w.Port.PutHook = (_, _) => (HttpStatusCode.InternalServerError, null, null);
        w.Port.StatsError = Http(HttpStatusCode.Unauthorized);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
        Assert.Empty(w.Port.Uploads);
    }

    [Fact]
    public async Task V2_KhongNoiDuoc_BaAnhLienTiep_MatKetNoiNgay_KhongHoiLaiDungLuong()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4]);
        w.NewPusher(imageParallelism: 1);
        w.Port.PutThrow = (_, _) => Net();

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.ConnectionLost, r.Outcome);
        Assert.Equal(0, w.Port.StatsCalls);
    }

    [Fact]
    public async Task V2_AnhLoiTamLuotTruoc_XepSauAnhKhacOLuotSau_VaiAnhHongKhongCheAnhTot()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4, 5, 6]);
        w.NewPusher(imageParallelism: 1);
        var bad = new HashSet<string> { PushWorld.Id(1), PushWorld.Id(2), PushWorld.Id(3) };
        w.Port.PutHook = (id, _) => bad.Contains(id) ? (HttpStatusCode.InternalServerError, null, null) : null;

        var first = await w.Pusher.RunAsync();
        Assert.Contains("Hub liên tục từ chối", first.ImagesStopped);
        Assert.Empty(w.Port.Images);                                       // lượt đầu: ba ảnh hỏng đứng đầu → ảnh tốt chưa kịp đi
        w.Port.Puts.Clear();

        var second = await w.Pusher.RunAsync();

        Assert.Equal([PushWorld.Id(4), PushWorld.Id(5), PushWorld.Id(6)], w.Port.Puts.Take(3));   // ảnh tốt đi TRƯỚC
        Assert.True(w.Port.Images.SetEquals([PushWorld.Id(4), PushWorld.Id(5), PushWorld.Id(6)]));
        Assert.Contains("Hub liên tục từ chối", second.ImagesStopped);
        Assert.False(w.LedgerHasImages(1001, [1, 2, 3, 4, 5, 6]));        // SP chưa đủ ảnh → chưa ghi sổ
    }

    [Fact]
    public async Task V2_SauKhiDungRiengAnh_BoDemVe0_MotVideoLoiTamKhongBaoMatKetNoi()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4]);
        w.AddVideo(2002);
        w.NewPusher(imageParallelism: 1);
        w.Port.PutHook = (_, _) => (HttpStatusCode.InternalServerError, null, null);
        w.Port.UploadHook = (_, _) => new FilePutResponse(false, 0, "no-response");   // video cũng lỗi tạm (một video)

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);   // bộ đếm đã về 0 khi dừng riêng ảnh: một video lỗi không đủ 3 liên tiếp
        Assert.Equal(1, r.Progress.VideosFailed);
    }

    // ── V3: không đụng file Harvest đang cần ghi đè ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task V3_SPConViecTrongHangDoiMedia_BoQuaPhanDoLuotNay_DemSPBan_LuotSauDay()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]); w.AddVideo(1001);     // ảnh đang tải lại → bận ảnh
        w.AddImages(1002, [2]); w.AddVideo(1002);     // video đang tải lại → bận video
        w.AddImages(1003, [3]); w.AddVideo(1003);     // rảnh
        var busy = new MediaBusyItems(new HashSet<long> { 1001 }, new HashSet<long> { 1002 });
        w.NewPusher(busy: () => busy);

        var preview = await w.Pusher.PreviewAsync();
        var r = await w.Pusher.RunAsync();

        Assert.Equal(2, preview.Busy);
        Assert.Equal(2, r.Progress.ItemsBusy);
        Assert.Contains("2 SP đang bận", r.Summary());
        Assert.Contains(w.Logs, l => l.Contains("2 SP đang bận"));
        Assert.DoesNotContain(PushWorld.Id(1), w.Port.Puts);                       // ảnh SP 1001 bận
        Assert.Contains(PushWorld.Id(2), w.Port.Puts);                             // ảnh SP 1002 đẩy
        Assert.Contains(w.Mp4Name(1001), w.Port.Uploads);                          // video SP 1001 đẩy
        Assert.DoesNotContain(w.Mp4Name(1002), w.Port.Uploads);                    // video SP 1002 bận
        Assert.Contains(PushWorld.Id(3), w.Port.Puts);
        Assert.Contains(w.Mp4Name(1003), w.Port.Uploads);
        Assert.False(w.LedgerHasImages(1001, [1]));                                // phần bận KHÔNG ghi sổ
        Assert.False(w.LedgerHasVideo(1002));

        busy = MediaBusyItems.None;
        var next = await w.Pusher.RunAsync();
        Assert.Equal(0, next.Progress.ItemsBusy);
        Assert.Contains(PushWorld.Id(1), w.Port.Puts);
        Assert.Contains(w.Mp4Name(1002), w.Port.Uploads);
    }

    [Fact]
    public async Task V3_ManifestHoacJsonBiKhoaLucQuet_SPBan_DemVaBao_KhongPhaiLoiThuMuc()
    {
        foreach (var target in new[] { "manifest", "json" })
        {
            using var w = new PushWorld();
            w.AddImages(1001, [1]); w.AddVideo(1001);
            w.AddImages(1002, [2]); w.AddVideo(1002);
            var lockedPath = target == "manifest" ? Path.Combine(w.Settings.ImageDirOf(1001), "manifest.json") : w.Settings.VideoMetaOf(1001);
            var held = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);   // Harvest đang ghi
            MediaPushPreview preview;
            MediaPushResult r;
            try
            {
                preview = await w.Pusher.PreviewAsync();
                r = await w.Pusher.RunAsync();
            }
            finally { held.Dispose(); }

            Assert.Null(preview.Error);
            Assert.Equal(1, preview.Busy);
            Assert.Equal(MediaPushOutcome.Completed, r.Outcome);                   // không phải "thư mục không đọc được"
            Assert.Equal(1, r.Progress.ItemsBusy);
            Assert.Contains("1 SP đang bận", r.Summary());
            Assert.Contains(PushWorld.Id(2), w.Port.Puts);                         // SP khác vẫn đẩy
            Assert.Contains(w.Mp4Name(1002), w.Port.Uploads);
            Assert.False(target == "manifest" ? w.LedgerHasImages(1001, [1]) : w.LedgerHasVideo(1001));
        }
    }

    [Fact]
    public async Task V3_DocFileCuaHarvest_KhongCanDuocGhiVaXoaCuaHarvest_ManifestJsonAnhMp4()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(1001);
        // Harvest đang giữ các file này MỞ để ghi (chia sẻ ghi + xoá, như File.Move(overwrite) cần): bộ đẩy vẫn phải đọc được, không coi là bận.
        var paths = new[] { Path.Combine(w.Settings.ImageDirOf(1001), "manifest.json"), Path.Combine(w.Settings.ImageDirOf(1001), "p01.jpg"), w.Settings.VideoMetaOf(1001), w.Settings.VideoFileOf(1001) };
        var holders = paths.Select(p => new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)).ToList();
        try
        {
            var r = await w.Pusher.RunAsync();

            Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
            Assert.Equal(0, r.Progress.ItemsBusy);
            Assert.Equal(1, r.Progress.ImagesPushed);
            Assert.Equal(1, r.Progress.VideosPushed);
        }
        finally { foreach (var h in holders) h.Dispose(); }
    }

    // ── V4: sổ đếm riêng ảnh / video; thư mục lỗi chỉ dừng phần của nó ───────────────────────────────────────────────

    [Fact]
    public async Task V4_SoChiCoAnh_ThuMucVideoChuaCo_BinhThuong_KhongLoi()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        await w.Pusher.RunAsync();
        Assert.Equal(1, new MediaPushLedger(w.LedgerPath).ImageCount);
        Assert.Equal(0, new MediaPushLedger(w.LedgerPath).VideoCount);
        Directory.Delete(w.Settings.VideosDir);                 // chưa từng có video

        var preview = await w.Pusher.PreviewAsync();
        var r = await w.Pusher.RunAsync();

        Assert.Null(preview.Error);
        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
    }

    [Fact]
    public async Task V4_SoChiCoVideo_ThuMucAnhChuaCo_BinhThuong_KhongLoi()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        await w.Pusher.RunAsync();
        Directory.Delete(w.Settings.ImagesDir);

        var preview = await w.Pusher.PreviewAsync();
        var r = await w.Pusher.RunAsync();

        Assert.Null(preview.Error);
        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
    }

    [Theory]
    [InlineData("ảnh")]
    [InlineData("video")]
    public async Task V4_MotThuMucBienMat_ChiDungPhanCuaNo_PhanKiaVanDay_KetCucFailedKemTenThuMuc(string missing)
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(2001);
        await w.Pusher.RunAsync();                              // sổ có cả ảnh lẫn video
        w.AddImages(1002, [2]);
        w.AddVideo(2002);
        var dir = missing == "ảnh" ? w.Settings.ImagesDir : w.Settings.VideosDir;
        // Xoá thư mục bị mất NHƯNG giữ lại SP mới của phần kia (nằm ở thư mục còn lại)
        Directory.Delete(dir, recursive: true);
        w.Port.Puts.Clear();
        w.Port.Uploads.Clear();

        var preview = await w.Pusher.PreviewAsync();
        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Failed, r.Outcome);
        Assert.Contains(dir, r.Message);
        Assert.Contains(dir, preview.Error);
        if (missing == "ảnh")
        {
            Assert.Empty(w.Port.Puts);
            Assert.Contains(w.Mp4Name(2002), w.Port.Uploads);   // video vẫn đẩy
            Assert.Equal(1, preview.VideoItems);
            Assert.Equal(1, r.Progress.VideosPushed);
        }
        else
        {
            Assert.Empty(w.Port.Uploads);
            Assert.Contains(PushWorld.Id(2), w.Port.Puts);      // ảnh vẫn đẩy
            Assert.Equal(1, preview.ImageItems);
            Assert.Equal(1, r.Progress.ImagesPushed);
        }
    }

    // Chỉ Windows có ACL (FileSystemAclExtensions…): đánh dấu nền tảng cho CA1416 thay vì tắt cảnh báo; mọi chỗ gọi đã có `if (!OperatingSystem.IsWindows()) return;` ở đầu bài.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IDisposable DenyAccess(string path, System.Security.AccessControl.FileSystemRights rights)
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var rule = new System.Security.AccessControl.FileSystemAccessRule(sid, rights, System.Security.AccessControl.AccessControlType.Deny);
        if (Directory.Exists(path))
        {
            var di = new DirectoryInfo(path);
            var acl = di.GetAccessControl();
            acl.AddAccessRule(rule);
            di.SetAccessControl(acl);
            return new Undo(() => { var u = di.GetAccessControl(); u.RemoveAccessRule(rule); di.SetAccessControl(u); });
        }
        var fi = new FileInfo(path);
        var facl = fi.GetAccessControl();
        facl.AddAccessRule(rule);
        fi.SetAccessControl(facl);
        return new Undo(() => { var u = fi.GetAccessControl(); u.RemoveAccessRule(rule); fi.SetAccessControl(u); });
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    [Theory]
    [InlineData("anh-thu-muc", "ảnh")]
    [InlineData("video-thu-muc", "video")]
    [InlineData("anh-manifest", "ảnh")]
    [InlineData("video-json", "video")]
    public async Task V4_KhongDocDuoc_ThuMucHoacFileTrongThuMuc_ChiDungPhanCuaNo_PhanKiaVanDay(string where, string label)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(2001);
        var (path, rights) = where switch
        {
            "anh-thu-muc" => (w.Settings.ImagesDir, System.Security.AccessControl.FileSystemRights.ListDirectory),
            "video-thu-muc" => (w.Settings.VideosDir, System.Security.AccessControl.FileSystemRights.ListDirectory),
            "anh-manifest" => (Path.Combine(w.Settings.ImageDirOf(1001), "manifest.json"), System.Security.AccessControl.FileSystemRights.ReadData),
            _ => (w.Settings.VideoMetaOf(2001), System.Security.AccessControl.FileSystemRights.ReadData),
        };
        using (DenyAccess(path, rights))
        {
            var preview = await w.Pusher.PreviewAsync();
            var r = await w.Pusher.RunAsync();

            Assert.Equal(MediaPushOutcome.Failed, r.Outcome);
            var dir = label == "ảnh" ? w.Settings.ImagesDir : w.Settings.VideosDir;
            Assert.Contains(dir, r.Message);                    // tên thư mục lỗi
            Assert.Contains(dir, preview.Error);
            if (label == "ảnh")
            {
                Assert.Empty(w.Port.Puts);
                Assert.Contains(w.Mp4Name(2001), w.Port.Uploads);   // video vẫn đẩy
            }
            else
            {
                Assert.Empty(w.Port.Uploads);
                Assert.Contains(PushWorld.Id(1), w.Port.Puts);      // ảnh vẫn đẩy
            }
        }
    }

    [Fact]
    public async Task V4_FileVideoKhongDocDuocOMotSP_ChiDungVideo_AnhCuaCacSPSauVanDay()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddImages(1002, [2]);                                    // SP đứng SAU SP 1001 khi quét
        w.AddVideo(1001);                                          // json video của 1001 sẽ không đọc được
        using (DenyAccess(w.Settings.VideoMetaOf(1001), System.Security.AccessControl.FileSystemRights.ReadData))
        {
            var r = await w.Pusher.RunAsync();

            Assert.Equal(MediaPushOutcome.Failed, r.Outcome);
            Assert.Contains(w.Settings.VideosDir, r.Message);
            Assert.Empty(w.Port.Uploads);
            Assert.Equal([PushWorld.Id(1), PushWorld.Id(2)], w.Port.Puts.OrderBy(x => x));   // ảnh của CẢ HAI SP vẫn đẩy
        }
    }

    [Fact]
    public async Task V4_FileAnhKhongDocDuocOMotSP_ChiDungAnh_VideoCuaCacSPSauVanDay()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(1001);
        w.AddVideo(1002);
        using (DenyAccess(Path.Combine(w.Settings.ImageDirOf(1001), "manifest.json"), System.Security.AccessControl.FileSystemRights.ReadData))
        {
            var r = await w.Pusher.RunAsync();

            Assert.Equal(MediaPushOutcome.Failed, r.Outcome);
            Assert.Contains(w.Settings.ImagesDir, r.Message);
            Assert.Empty(w.Port.Puts);
            Assert.Equal(2, r.Progress.VideosPushed);              // video của cả hai SP vẫn đẩy
        }
    }

    // ── V8: các chỗ phá còn lọt ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task N1k_VideoUploadOK_DuaBoDemLienTiepVe0()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);                                  // hai ảnh lỗi mạng → bộ đếm = 2 (chưa tới 3)
        w.AddVideo(2001, savedAt: "2026-12-01T13:00:00Z");           // video 1: OK → phải đưa bộ đếm về 0
        w.AddVideo(2002, savedAt: "2026-12-01T12:00:00Z");           // video 2, 3: lỗi mạng tạm
        w.AddVideo(2003, savedAt: "2026-12-01T11:00:00Z");
        w.NewPusher(imageParallelism: 1);
        w.Port.PutThrow = (_, _) => Net();
        w.Port.UploadHook = (name, _) => name == w.Mp4Name(2002) || name == w.Mp4Name(2003) ? new FilePutResponse(false, 0, "no-response") : null;

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);        // 0 → 1 → 2: chưa tới 3 liên tiếp; không reset sau video OK thì 2 + 1 = 3 → ConnectionLost
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(2, r.Progress.VideosFailed);
    }

    [Fact]
    public async Task T6d_AnhTrenOKhongDocDuoc_SPKhongGhiSo_DuMaChungAnhDuocSPKhacDayLenHub()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddImages(1002, [1]);                                     // cùng mã ảnh
        w.NewPusher(imageParallelism: 1);
        FileStream? held = null;
        // Giữ file ảnh của SP 1002 khoá SAU khi quét, TRƯỚC khi đọc để gửi.
        w.Port.MissingGate = () =>
        {
            held ??= new FileStream(Path.Combine(w.Settings.ImageDirOf(1002), "p01.jpg"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return Task.CompletedTask;
        };
        try
        {
            await w.Pusher.RunAsync();
            // SP có ảnh sống: nguồn đầu (SP mới hơn / itemId lớn hơn = 1002) đọc lỗi → chuyển sang nguồn kế (1001) → PUT OK → mã xong cho CẢ HAI SP.
            Assert.True(w.LedgerHasImages(1001, [1]));
            Assert.False(w.LedgerHasImages(1002, [1]));             // SP có ảnh không đọc được TUYỆT ĐỐI không ghi sổ
        }
        finally { held?.Dispose(); }

        w.Port.MissingGate = null;
        var again = await w.Pusher.RunAsync();                      // hết khoá: lượt sau đẩy nốt
        Assert.Equal(MediaPushOutcome.Completed, again.Outcome);
        Assert.True(w.LedgerHasImages(1002, [1]));
    }

    [Fact]
    public async Task B12b_Mp4TrenOKhacCoMetaBytes_KhongTinhLaCanDay()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        var mp4Path = w.Settings.VideoFileOf(1001);
        File.WriteAllBytes(mp4Path, [.. File.ReadAllBytes(mp4Path), 0, 0, 0]);   // mp4 dài hơn meta khai (đang ghi dở / bị sửa)

        var preview = await w.Pusher.PreviewAsync();
        var r = await w.Pusher.RunAsync();

        Assert.Equal(0, preview.Items);
        Assert.Equal(0, preview.VideoItems);
        Assert.Equal(0, r.Progress.ItemsTotal);
        Assert.Empty(w.Port.Uploads);
    }

    [Fact]
    public async Task B15c_MaAnhTrungTrongMotSP_DemLechMotLanKhongHaiLan()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 1]);                                  // p01 + p02 cùng mã ảnh
        File.WriteAllBytes(Path.Combine(w.Settings.ImageDirOf(1001), "p01.jpg"), PushWorld.ImageBytes(1, 5));   // cả hai file lệch manifest
        File.WriteAllBytes(Path.Combine(w.Settings.ImageDirOf(1001), "p02.jpg"), PushWorld.ImageBytes(1, 6));
        var dir = w.Settings.ImageDirOf(1001);
        // Giữ nguyên cỡ để IsComplete còn đúng: ghi lại cùng độ dài nhưng khác nội dung
        var m = ImageManifest.TryRead(dir, 1001)!;
        foreach (var e in m.Images)
        {
            var bytes = File.ReadAllBytes(Path.Combine(dir, e.File));
            Array.Resize(ref bytes, (int)e.Bytes);
            File.WriteAllBytes(Path.Combine(dir, e.File), bytes);
        }

        await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Puts);
        Assert.Contains(w.Logs, l => l.Contains("1 ảnh / video trên ổ lệch"));   // một mã trùng = MỘT lần lệch (không đếm hai)
    }

    [Fact]
    public void B15g_MacDinhHaiAnhSongSong_ThucSuChayHaiAnhCungLuc()
    {
        Assert.Equal(2, MediaHubPusher.ImageParallelism);
    }

    [Fact]
    public async Task B15g_PusherMacDinh_DayAnhSongSongToiDaHai()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4, 5, 6]);
        var now = 0;
        var max = 0;
        w.Port.PutGate = async _ =>
        {
            var n = Interlocked.Increment(ref now);
            lock (w.Port) max = Math.Max(max, n);
            await Task.Delay(40);
            Interlocked.Decrement(ref now);
        };
        var pusher = new MediaHubPusher(() => w.Settings, () => w.Port, w.LedgerPath, retryDelay: (_, _) => Task.CompletedTask);   // KHÔNG chỉ định imageParallelism

        await pusher.RunAsync();

        Assert.Equal(2, max);
    }

    [Fact]
    public async Task B16c_Token401KhiKiemDungLuongDeDayVideo_DungHan()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.StatsError = Http(HttpStatusCode.Unauthorized);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
        Assert.Empty(w.Port.Uploads);
    }

    [Fact]
    public async Task T7b_TenDaCoNhungCoKhac_ManifestKhongCoHash_KhongGhiDe_BaoLoi()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.EmptyManifestHash = true;                             // chỉ so cỡ
        w.Port.Files[w.Mp4Name(1001)] = [1, 2, 3];                   // cùng tên, cỡ khác
        w.Port.Mtimes[w.Mp4Name(1001)] = DateTimeOffset.UtcNow;

        var r = await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Uploads);
        Assert.Equal(1, r.Progress.VideosFailed);
        Assert.Contains("trùng tên", r.Progress.LastError);
        Assert.False(w.LedgerHasVideo(1001));
    }

    [Fact]
    public void T3b_SoChuaNap_TuyetDoiKhongGhiRaDia_KhiMoKhoaSoThatConNguyen()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        var path = w.LedgerPath;
        var seed = new MediaPushLedger(path);
        seed.MarkImages(7, "sig");
        seed.Flush();
        var before = File.ReadAllBytes(path);

        MediaPushLedger locked;
        // Sổ KHÔNG đọc được nhưng KHÔNG khoá ghi / đổi tên đè (hết quyền đọc): nếu sổ chưa nạp mà vẫn chịu ghi thì sẽ đè mất sổ thật bằng sổ trống.
        if (!OperatingSystem.IsWindows()) return;
        using (DenyAccess(path, System.Security.AccessControl.FileSystemRights.ReadData))
        {
            locked = new MediaPushLedger(path);
            Assert.False(locked.IsLoaded);
            locked.MarkImages(9, "khac");
            locked.MarkVideo(9, "khac");
            locked.Flush();
            locked.FlushIfDue();
        }

        Assert.Equal(0, locked.WriteCount);                          // chưa nạp = không ghi
        Assert.Equal(before, File.ReadAllBytes(path));               // sổ thật còn nguyên từng byte
        Assert.Equal(1, new MediaPushLedger(path).Count);            // và đọc lại được như cũ
    }
}
