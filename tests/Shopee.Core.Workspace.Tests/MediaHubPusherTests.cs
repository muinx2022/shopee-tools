using System.Net;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;

namespace Shopee.Core.Tests;

/// <summary>
/// Bộ đẩy ảnh + video lên Hub (<see cref="MediaHubPusher"/>) với cổng Hub GIẢ và thư mục TẠM — không đọc / ghi D:\shopee-images, D:\shopee-videos,
/// %APPDATA% thật, không gọi Hub thật. Mỗi test ứng với một luật của plan 2026-12-01-harvest-day-media-len-hub.md (B1).
/// </summary>
public sealed class MediaHubPusherTests
{
    private static HttpRequestException Net(HttpStatusCode? code = null) => new("lỗi mạng giả", null, code);

    // ── Ảnh: chỉ đẩy phần Hub thiếu ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Anh_ChiDayPhanHubThieu_VaGhiSo()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4, 5]);
        w.Port.Images.Add(PushWorld.Id(1));
        w.Port.Images.Add(PushWorld.Id(2));

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(new[] { 3, 4, 5 }.Select(PushWorld.Id).OrderBy(x => x), w.Port.Puts.OrderBy(x => x));   // 1, 2 đã có → không gửi
        Assert.Equal((3, 2, 0), (r.Progress.ImagesPushed, r.Progress.ImagesOnHub, r.Progress.ImagesRejected));
        Assert.Equal((1, 1), (r.Progress.ItemsDone, r.Progress.ItemsTotal));
        Assert.True(w.LedgerHasImages(1001, [1, 2, 3, 4, 5]));   // sổ đã ra đĩa
        // bytes gửi đi đúng bytes trên ổ
        Assert.Equal(PushWorld.ImageBytes(4), w.Port.PutBytes[PushWorld.Id(4)]);
    }

    [Fact]
    public async Task Anh_MaDungChungNhieuSP_ChiDayMotLan()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.AddImages(1002, [2, 3]);   // mã 2 dùng ở cả hai SP

        var r = await w.Pusher.RunAsync();

        Assert.Equal(3, w.Port.Puts.Count);
        Assert.Single(w.Port.Puts, PushWorld.Id(2));
        Assert.Equal(3, r.Progress.ImagesPushed);
        Assert.Equal(2, r.Progress.ItemsDone);   // cả hai SP đều xong và vào sổ
        Assert.True(w.LedgerHasImages(1001, [1, 2]));
        Assert.True(w.LedgerHasImages(1002, [2, 3]));
    }

    [Fact]
    public async Task Anh_HoiHubTheoLo200()
    {
        using var w = new PushWorld();
        for (var i = 0; i < 45; i++) w.AddImages(2000 + i, [i * 10 + 1, i * 10 + 2, i * 10 + 3, i * 10 + 4, i * 10 + 5]);   // 225 mã

        await w.Pusher.RunAsync();

        Assert.Equal([200, 25], w.Port.MissingBatchSizes);
    }

    [Fact]
    public async Task ChayLanHai_KhongDayGiNua_KhongHoiHub()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.AddVideo(1001);
        await w.Pusher.RunAsync();
        var puts = w.Port.Puts.Count;
        var uploads = w.Port.Uploads.Count;
        var missingCalls = w.Port.MissingBatchSizes.Count;

        var r = await w.Pusher.RunAsync();

        Assert.Equal(0, r.Progress.ItemsTotal);
        Assert.Equal((puts, uploads, missingCalls), (w.Port.Puts.Count, w.Port.Uploads.Count, w.Port.MissingBatchSizes.Count));
    }

    [Fact]
    public async Task CaoLaiRaAnhKhac_DayLai()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        await w.Pusher.RunAsync();
        Assert.Equal(2, w.Port.Puts.Count);

        // Cào lại: ảnh 2 đổi nội dung (cùng mã, md5 khác) → chữ ký khác → đẩy lại. Hub báo đã có nên chỉ hỏi Hub, không gửi lại ảnh Hub còn giữ.
        w.AddImages(1001, [1, 2], variant: 3);
        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.ItemsTotal);                 // chữ ký đổi → SP lại thành "chưa đẩy"
        Assert.Equal(2, w.Port.MissingBatchSizes.Count);        // lượt hai thực sự hỏi lại Hub
        Assert.Equal(2, r.Progress.ImagesOnHub);
        Assert.True(w.LedgerHasImages(1001, [1, 2], variant: 3));
    }

    [Fact]
    public async Task CaoLaiRaMaMoi_DayAnhMoi()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        await w.Pusher.RunAsync();

        w.AddImages(1001, [1, 9]);   // mã 9 là ảnh mới
        await w.Pusher.RunAsync();

        Assert.Contains(PushWorld.Id(9), w.Port.Puts);
        Assert.Single(w.Port.Puts, PushWorld.Id(1));   // mã 1 không gửi lại
    }

    // ── Chế độ ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task HubBiDon_ChuaDay_KhongDayLai_NhungKiemLaiTatCa_DayPhanThieu()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3]);
        w.AddVideo(1001);
        await w.Pusher.RunAsync();
        // Máy xuất dọn Hub: ảnh + video biến mất.
        w.Port.Images.Clear();
        w.Port.Files.Clear();
        w.Port.Puts.Clear();
        w.Port.Uploads.Clear();

        var chuaDay = await w.Pusher.RunAsync(new MediaPushOptions(MediaPushMode.ChuaDay));
        Assert.Equal(0, chuaDay.Progress.ItemsTotal);
        Assert.Empty(w.Port.Puts);       // KHÔNG tự đẩy lại
        Assert.Empty(w.Port.Uploads);

        var kiemLai = await w.Pusher.RunAsync(new MediaPushOptions(MediaPushMode.KiemLaiTatCa));
        Assert.Equal(1, kiemLai.Progress.ItemsTotal);
        Assert.Equal(3, w.Port.Puts.Count);               // hỏi Hub thật, đẩy phần thiếu
        Assert.Equal([w.Mp4Name(1001), w.MetaName(1001)], w.Port.Uploads);
    }

    [Fact]
    public async Task KiemLaiTatCa_HubConDu_KhongGuiLai()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.AddVideo(1001);
        await w.Pusher.RunAsync();
        w.Port.Puts.Clear();
        w.Port.Uploads.Clear();

        var r = await w.Pusher.RunAsync(new MediaPushOptions(MediaPushMode.KiemLaiTatCa));

        Assert.Empty(w.Port.Puts);
        Assert.Empty(w.Port.Uploads);   // video Hub đã có đúng nội dung (cỡ + SHA-256) → bỏ qua
        Assert.Equal((0, 1), (r.Progress.VideosPushed, r.Progress.VideosOnHub));
    }

    [Fact]
    public async Task LocTheoTapItemId()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddImages(1002, [2]);
        w.AddImages(1003, [3]);

        var r = await w.Pusher.RunAsync(new MediaPushOptions(MediaPushMode.ChuaDay, new HashSet<long> { 1002 }));

        Assert.Equal(1, r.Progress.ItemsTotal);
        Assert.Equal([PushWorld.Id(2)], w.Port.Puts);
    }

    [Fact]
    public async Task SPDangTaiDo_BoQuaLuotNay_KhongGhiSo()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        // SP 1002: có file ảnh nhưng CHƯA có manifest (đang tải dở); SP 1003: manifest có mà thiếu một file ảnh.
        var dir = w.Settings.ImageDirOf(1002);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "p01.jpg"), PushWorld.ImageBytes(7));
        w.AddImages(1003, [3, 4]);
        File.Delete(Path.Combine(w.Settings.ImageDirOf(1003), "p02.jpg"));
        // SP 1004: video có mp4 mà chưa có json (đang ghi dở).
        File.WriteAllBytes(w.Settings.VideoFileOf(1004), LocalMediaTestKit.Mp4(2048));

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.ItemsTotal);
        Assert.Equal([PushWorld.Id(1)], w.Port.Puts);
        Assert.Empty(w.Port.Uploads);
        var fresh = new MediaPushLedger(w.LedgerPath);
        Assert.Equal(1, fresh.Count);   // chỉ SP 1001
    }

    [Fact]
    public async Task AnhVaVideoCuaMotSP_DocLapNhau()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(1001);
        // Ảnh bị Hub từ chối vĩnh viễn → vẫn ghi sổ ảnh; video vẫn đẩy bình thường.
        w.Port.PutHook = (_, _) => (HttpStatusCode.UnsupportedMediaType, null, "unsupported-type");

        var r = await w.Pusher.RunAsync();

        Assert.Equal((0, 1), (r.Progress.ImagesPushed, r.Progress.ImagesRejected));
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(1, r.Progress.ItemsDone);
    }

    /// <summary>XÁC ĐỊNH (không phụ thuộc lịch xếp luồng): thứ tự ĐƯA VIỆC của bộ đẩy là SP mới cào nhất trước. Ảnh: thứ tự mã trong lô hỏi Hub (một luồng, không song song) + thứ tự gửi khi
    /// chỉ chạy một luồng; video: thứ tự PUT (tuần tự). Lặp 50 lần — bản cũ so thứ tự gửi với song song 2 nên đỏ ngẫu nhiên.</summary>
    [Fact]
    public async Task ThuTu_SPMoiCaoNhatTruoc()
    {
        for (var round = 0; round < 50; round++)
        {
            using var w = new PushWorld();
            w.AddImages(1001, [1], savedAt: "2026-11-01T10:00:00.0000000Z");
            w.AddImages(1002, [2], savedAt: "2026-12-01T10:00:00.0000000Z");
            w.AddImages(1003, [3], savedAt: "2026-11-15T10:00:00.0000000Z");
            w.AddVideo(1001, savedAt: "2026-11-01T10:00:00Z");
            w.AddVideo(1002, savedAt: "2026-12-01T10:00:00Z");
            w.AddVideo(1003, savedAt: "2026-11-15T10:00:00Z");
            w.NewPusher(imageParallelism: 1);

            await w.Pusher.RunAsync();

            var order = new[] { PushWorld.Id(2), PushWorld.Id(3), PushWorld.Id(1) };
            Assert.Equal(order, w.Port.MissingIds);                                       // thứ tự bộ đẩy đưa việc
            Assert.Equal(order, w.Port.Puts);                                             // một luồng: thứ tự gửi = thứ tự đưa việc
            Assert.Equal([w.Mp4Name(1002), w.MetaName(1002), w.Mp4Name(1003), w.MetaName(1003), w.Mp4Name(1001), w.MetaName(1001)], w.Port.Uploads);
        }
    }

    [Fact]
    public async Task ThuTu_CungNgayCao_SPCoItemIdLonHonTruoc()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddImages(1003, [3]);
        w.AddImages(1002, [2]);   // cùng savedAt → itemId giảm dần
        w.NewPusher(imageParallelism: 1);

        await w.Pusher.RunAsync();

        Assert.Equal([PushWorld.Id(3), PushWorld.Id(2), PushWorld.Id(1)], w.Port.MissingIds);
    }

    // ── Kiểm bytes trước khi gửi ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Md5Lech_KhongGuiKhongGhiSo_SPKhacVanDi()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.AddImages(1002, [3]);
        // Ảnh p02 của SP 1001 bị thay giữa chừng: CÙNG cỡ, khác nội dung → md5 lệch manifest.
        var p2 = Path.Combine(w.Settings.ImageDirOf(1001), "p02.jpg");
        var bytes = File.ReadAllBytes(p2);
        bytes[^3] ^= 0x55;
        File.WriteAllBytes(p2, bytes);

        var r = await w.Pusher.RunAsync();

        Assert.DoesNotContain(PushWorld.Id(2), w.Port.Puts);   // không gửi ảnh lệch
        Assert.Contains(PushWorld.Id(1), w.Port.Puts);
        Assert.Contains(PushWorld.Id(3), w.Port.Puts);
        Assert.False(w.LedgerHasImages(1001, [1, 2]));         // SP 1001 KHÔNG ghi sổ
        Assert.True(w.LedgerHasImages(1002, [3]));
        Assert.Equal(1, r.Progress.ItemsDone);
        Assert.Contains(w.Logs, l => l.Contains("lệch với manifest"));
    }

    // ── Phân loại lỗi ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Loi507_DungAnh_VanDayVideo_BaoGB()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4, 5, 6]);
        w.AddVideo(1001);
        w.Port.PutHook = (id, _) => id == PushWorld.Id(1) ? null : (HttpStatusCode.InsufficientStorage, null, "source-quota-exceeded");
        w.Port.Stats = new SourceImageStatsResponse(500 * FakeMediaPort.Gb, 80 * FakeMediaPort.Gb, 100, 15 * FakeMediaPort.Gb, 15 * FakeMediaPort.Gb, 0, 0, 0);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.NotNull(r.ImagesStopped);
        Assert.Contains("15,0 GB / 15,0 GB", r.ImagesStopped);       // số GB trong câu báo
        Assert.True(w.Port.Puts.Count <= 3);                       // đã DỪNG: không gửi hết 6 ảnh
        Assert.Equal(1, r.Progress.VideosPushed);                  // video vẫn đẩy
        Assert.Equal([w.Mp4Name(1001), w.MetaName(1001)], w.Port.Uploads);
        Assert.False(w.LedgerHasImages(1001, [1, 2, 3, 4, 5, 6]));   // chưa xong ảnh → không ghi sổ ảnh
    }

    [Fact]
    public async Task Loi507DiskLow_CauBaoRieng()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.Port.PutHook = (_, _) => (HttpStatusCode.InsufficientStorage, null, "disk-low");
        w.Port.Stats = new SourceImageStatsResponse(500 * FakeMediaPort.Gb, 3 * FakeMediaPort.Gb, 100, FakeMediaPort.Gb, 15 * FakeMediaPort.Gb, 0, 0, 0);

        var r = await w.Pusher.RunAsync();

        Assert.Contains("sắp hết đĩa", r.ImagesStopped);
        Assert.Contains("3,0 GB", r.ImagesStopped);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Loi401403_DungHan_KhongDayVideo(HttpStatusCode code)
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3]);
        w.AddVideo(1001);
        w.Port.PutHook = (_, _) => (code, null, null);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
        Assert.Contains("token", r.Message);
        Assert.Empty(w.Port.Uploads);                               // dừng HẲN, kể cả video
        Assert.Equal(0, r.Progress.ItemsDone);
        Assert.False(w.LedgerHasImages(1001, [1, 2, 3]));
    }

    [Fact]
    public async Task Loi401_KhiHoiHubThieuGi_DungHan()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(1001);
        w.Port.MissingThrow = () => Net(HttpStatusCode.Unauthorized);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
        Assert.Empty(w.Port.Puts);
        Assert.Empty(w.Port.Uploads);
    }

    [Theory]
    [InlineData(HttpStatusCode.UnsupportedMediaType, "unsupported-type")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "too-large")]
    [InlineData(HttpStatusCode.BadRequest, "corrupt-image")]
    public async Task Loi413_415_400_BoRiengAnhDo_DemVaGhiLog_KhongThuLai(HttpStatusCode code, string error)
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3]);
        w.Port.PutHook = (id, _) => id == PushWorld.Id(2) ? (code, null, error) : null;

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal((2, 1), (r.Progress.ImagesPushed, r.Progress.ImagesRejected));
        Assert.Single(w.Port.Puts, PushWorld.Id(2));                    // bị từ chối vĩnh viễn: gửi ĐÚNG MỘT lần, không thử lại
        Assert.True(w.LedgerHasImages(1001, [1, 2, 3]));                // ảnh bị từ chối vĩnh viễn vẫn tính xong → SP vào sổ
        Assert.Contains(w.Logs, l => l.Contains($"{(int)code}") && l.Contains("×1"));
    }

    [Fact]
    public async Task MangRot_ThuLaiLungDan_RoiThanhCong()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        var delays = new List<int>();
        var pusher = new MediaHubPusher(() => w.Settings, () => w.Port, w.LedgerPath, null, retryDelay: (n, _) => { delays.Add(n); return Task.CompletedTask; });
        w.Port.PutThrow = (_, attempt) => attempt <= 3 ? Net() : null;   // 3 lần đầu rớt, lần 4 (= thử lại thứ 3) được

        var r = await pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(4, w.Port.Puts.Count);
        Assert.Equal([1, 2, 3], delays);   // lùi dần theo số lần
        Assert.Equal(1, r.Progress.ImagesPushed);
    }

    [Fact]
    public async Task MangRot_BaAnhLienTiep_DungBaoMatKetNoi_ChayLaiDayNot()
    {
        using var w = new PushWorld();
        for (var i = 1; i <= 10; i++) w.AddImages(1000 + i, [i]);
        w.Port.PutThrow = (_, _) => Net();

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.ConnectionLost, r.Outcome);
        Assert.Contains("bấm", r.Message);
        Assert.True(w.Port.Puts.Select(x => x).Distinct().Count() <= 4, $"đã thử {w.Port.Puts.Distinct().Count()} mã khác nhau");   // dừng sau 3 ảnh liên tiếp (+ tối đa 1 ảnh đang bay song song)
        Assert.Equal(0, r.Progress.ItemsDone);
        Assert.Empty(w.Port.Uploads);
        Assert.Equal(0, new MediaPushLedger(w.LedgerPath).Count);   // chưa ghi sổ gì

        // Mạng về: chạy lại đẩy nốt TOÀN BỘ.
        w.Port.PutThrow = null;
        w.Port.Puts.Clear();
        var again = await w.Pusher.RunAsync();
        Assert.Equal(MediaPushOutcome.Completed, again.Outcome);
        Assert.Equal(10, w.Port.Puts.Distinct().Count());
        Assert.Equal(10, again.Progress.ItemsDone);
    }

    [Fact]
    public async Task Loi5xx_Va429_CungThuLai()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.Port.PutHook = (id, attempt) => attempt == 1 ? (id == PushWorld.Id(1) ? (HttpStatusCode.TooManyRequests, null, null) : (HttpStatusCode.BadGateway, null, "bad-response")) : null;

        var r = await w.Pusher.RunAsync();

        Assert.Equal((2, 0), (r.Progress.ImagesPushed, r.Progress.ImagesRejected));
        Assert.Equal(4, w.Port.Puts.Count);   // mỗi ảnh gửi 2 lần
    }

    // ── Video ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Video_Mp4RoiMeta_MetaLaJsonNguyenVan()
    {
        using var w = new PushWorld();
        var mp4 = w.AddVideo(1001);

        var r = await w.Pusher.RunAsync();

        Assert.Equal([w.Mp4Name(1001), w.MetaName(1001)], w.Port.Uploads);   // mp4 TRƯỚC, meta SAU
        Assert.Equal(mp4, w.Port.Files[w.Mp4Name(1001)]);
        Assert.Equal(w.MetaBytes(1001), w.Port.Files[w.MetaName(1001)]);
        Assert.Matches(@"^videos/hv-1001-[0-9a-f]{32}\.mp4$", w.Mp4Name(1001));                        // tên GỒM md5 mp4 …
        Assert.Matches(@"^videos/hv-1001-[0-9a-f]{32}-[0-9a-f]{12}\.meta\.mp4$", w.MetaName(1001));    // … và 12 hex SHA-256 của meta
        Assert.True(HubVideoFiles.IsHarvestName(w.Mp4Name(1001)) && HubVideoFiles.IsHarvestName(w.MetaName(1001)));
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.True(Shopee.Core.Scrape.HubVideoRetention.IsVideoName(w.Mp4Name(1001)));
        Assert.True(Shopee.Core.Scrape.HubVideoRetention.IsVideoName(w.MetaName(1001)));
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task Video_Mp4Loi_KhongDayMeta_KhongGhiSo()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.UploadHook = (name, _) => name.EndsWith(".meta.mp4") ? null : new FilePutResponse(false, 0, "http-400");

        var r = await w.Pusher.RunAsync();

        Assert.Equal([w.Mp4Name(1001)], w.Port.Uploads);   // KHÔNG có meta
        Assert.Equal((0, 1), (r.Progress.VideosPushed, r.Progress.VideosFailed));
        Assert.Equal(0, new MediaPushLedger(w.LedgerPath).Count);
    }

    [Fact]
    public async Task Video_UploadOkFalse_LaLoi_KhongCoiLaXong()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.UploadHook = (name, _) => new FilePutResponse(false, 0, "case-variant:Videos/x");

        var r = await w.Pusher.RunAsync();

        Assert.Equal(0, r.Progress.VideosPushed);
        Assert.Equal(1, r.Progress.VideosFailed);
        Assert.Equal(0, new MediaPushLedger(w.LedgerPath).Count);
        Assert.DoesNotContain(w.MetaName(1001), w.Port.Uploads);
    }

    [Fact]
    public async Task Video_MetaLoi_KhongGhiSo_LanSauDayLaiChiMeta()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.UploadHook = (name, _) => name.EndsWith(".meta.mp4") ? new FilePutResponse(false, 0, "http-400") : null;
        await w.Pusher.RunAsync();
        Assert.Equal(0, new MediaPushLedger(w.LedgerPath).Count);

        w.Port.UploadHook = null;
        w.Port.Uploads.Clear();
        var r = await w.Pusher.RunAsync();

        Assert.Equal([w.MetaName(1001)], w.Port.Uploads);   // mp4 Hub đã có đúng nội dung → chỉ đẩy meta
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(1, new MediaPushLedger(w.LedgerPath).Count);
    }

    [Fact]
    public async Task Video_NgoaiGioiHanShopee_KhongDay()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, within: false);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(0, r.Progress.ItemsTotal);
        Assert.Empty(w.Port.Uploads);
        Assert.Equal(0, w.Port.ManifestCalls);
    }

    [Fact]
    public async Task Video_Mp4LechJson_KhongGui()
    {
        using var w = new PushWorld();
        var mp4 = w.AddVideo(1001);
        // mp4 bị cào lại giữa hai lần đọc: cùng cỡ, khác nội dung (json vẫn là của bản cũ).
        mp4[100] ^= 0x7F;
        File.WriteAllBytes(w.Settings.VideoFileOf(1001), mp4);

        var r = await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Uploads);
        Assert.Equal(1, r.Progress.VideosFailed);
        Assert.Equal(0, new MediaPushLedger(w.LedgerPath).Count);
    }

    [Fact]
    public async Task Video_CaoLaiRaVideoMoi_DayDeMp4RoiMeta()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, seed: 1);
        await w.Pusher.RunAsync();
        w.Port.Uploads.Clear();

        var newMp4 = w.AddVideo(1001, seed: 9, savedAt: "2026-12-01T12:00:00Z");   // cào lại ra video khác (SavedAt mới hơn)
        var r = await w.Pusher.RunAsync();

        Assert.Equal([w.Mp4Name(1001), w.MetaName(1001)], w.Port.Uploads);
        Assert.Equal(newMp4, w.Port.Files[w.Mp4Name(1001)]);
        Assert.Equal(1, r.Progress.VideosPushed);
    }

    [Fact]
    public async Task Video_HubDaCoDungNoiDung_BoQua_GhiSo()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.HubHasVideo(1001);

        var r = await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Uploads);
        Assert.Equal((0, 1), (r.Progress.VideosPushed, r.Progress.VideosOnHub));
        Assert.Equal(1, new MediaPushLedger(w.LedgerPath).Count);
        Assert.Equal(1, w.Port.ManifestCalls);   // manifest Hub đọc MỘT lần
    }

    [Fact]
    public async Task Video_ManifestKhongCoSha_TenMangMaNoiDung_CoKhopCoLaDu()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.AddVideo(1002);
        w.HubHasVideo(1001);                         // Hub có đúng cả cặp
        w.HubHasVideo(1002, meta: false);            // mp4 có, meta thiếu
        w.Port.EmptyManifestHash = true;

        var r = await w.Pusher.RunAsync();

        Assert.DoesNotContain(w.Mp4Name(1001), w.Port.Uploads);   // 1001: tên + cỡ khớp → bỏ qua cả cặp
        Assert.DoesNotContain(w.MetaName(1001), w.Port.Uploads);
        Assert.Equal([w.MetaName(1002)], w.Port.Uploads);          // 1002: mp4 đã có (không PUT lại), chỉ đẩy meta
        Assert.Equal((1, 1), (r.Progress.VideosPushed, r.Progress.VideosOnHub));
    }

    [Fact]
    public async Task Video_TenDaCoNhungNoiDungKhac_KhongGhiDe_BaoLoi()
    {
        using var w = new PushWorld();
        var mp4 = w.AddVideo(1001);
        w.Port.Files[w.Mp4Name(1001)] = new byte[mp4.Length + 5];   // cùng tên, khác cỡ (Hub hỏng / bị sửa)

        var r = await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Uploads);                                 // KHÔNG PUT đè một tên đã có với nội dung khác (Cloudflare đã đệm)
        Assert.Equal(1, r.Progress.VideosFailed);
        Assert.Contains("không ghi đè", r.Progress.LastError);
        Assert.Equal(0, new MediaPushLedger(w.LedgerPath).Count);

        // Cùng cỡ nhưng khác SHA-256 (manifest có hash) cũng vậy.
        using var w2 = new PushWorld();
        var mp4b = w2.AddVideo(1001);
        var other = (byte[])mp4b.Clone();
        other[10] ^= 0x7F;
        w2.Port.Files[w2.Mp4Name(1001)] = other;
        var r2 = await w2.Pusher.RunAsync();
        Assert.Empty(w2.Port.Uploads);
        Assert.Equal(1, r2.Progress.VideosFailed);
    }

    [Theory]
    [InlineData(5L)]    // 5 GB
    [InlineData(-1L)]   // không đo được
    public async Task Video_HubDuoi10GB_HoacKhongDoDuoc_KhongDay(long freeGb)
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.AddImages(1001, [1]);
        w.Port.Stats = new SourceImageStatsResponse(500 * FakeMediaPort.Gb, freeGb < 0 ? -1 : freeGb * FakeMediaPort.Gb, 100, FakeMediaPort.Gb, 15 * FakeMediaPort.Gb, 0, 0, 0);

        var r = await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Uploads);
        Assert.Contains(freeGb < 0 ? "không đo được" : "dưới 10,0 GB", r.VideosStopped);
        Assert.Equal(1, r.Progress.ImagesPushed);   // ảnh vẫn đẩy
        Assert.Equal(0, r.Progress.VideosPushed);
    }

    [Fact]
    public async Task Video_KhongDocDuocDungLuongHub_KhongDay()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.StatsError = Net();

        var r = await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Uploads);
        Assert.Contains("dung lượng", r.VideosStopped);
    }

    [Fact]
    public async Task Video_DuongDia10GBTroLen_Day()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.Stats = new SourceImageStatsResponse(500 * FakeMediaPort.Gb, 10 * FakeMediaPort.Gb, 100, 0, 15 * FakeMediaPort.Gb, 0, 0, 0);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Null(r.VideosStopped);
    }

    [Fact]
    public async Task Video_KiemDungLuongCuMoi20Video()
    {
        using var w = new PushWorld();
        for (var i = 1; i <= 45; i++) w.AddVideo(5000 + i, size: 2048 + i);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(45, r.Progress.VideosPushed);
        Assert.Equal(3, w.Port.StatsCalls);   // trước video 1, trước video 21, trước video 41
    }

    [Fact]
    public async Task Video_DungLuongGiamGiuaLuot_DungTaiMoc20()
    {
        using var w = new PushWorld();
        for (var i = 1; i <= 30; i++) w.AddVideo(5000 + i, size: 2048 + i);
        var calls = 0;
        w.Port.Stats = new SourceImageStatsResponse(500 * FakeMediaPort.Gb, 100 * FakeMediaPort.Gb, 100, 0, 15 * FakeMediaPort.Gb, 0, 0, 0);
        w.Port.OnPut = _ => { };
        w.Port.UploadHook = (_, _) =>
        {
            // Sau 20 video (40 PUT) Hub báo cạn đĩa ở lần kiểm kế tiếp.
            if (++calls == 40) w.Port.Stats = w.Port.Stats with { DiskFreeBytes = 2 * FakeMediaPort.Gb };
            return null;
        };

        var r = await w.Pusher.RunAsync();

        Assert.Equal(20, r.Progress.VideosPushed);
        Assert.Contains("dừng đẩy video", r.VideosStopped);
    }

    [Fact]
    public async Task Video_BaVideoLienTiepRotMang_DungBaoMatKetNoi()
    {
        using var w = new PushWorld();
        for (var i = 1; i <= 8; i++) w.AddVideo(5000 + i, size: 2048 + i);
        w.Port.UploadHook = (_, _) => new FilePutResponse(false, 0, "http-503");

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.ConnectionLost, r.Outcome);
        Assert.Equal(3, w.Port.Uploads.Select(u => u).Distinct().Count());   // dừng sau 3 video liên tiếp
        Assert.Equal(0, r.Progress.VideosPushed);
    }

    [Fact]
    public async Task Video_Hub401_DungHan()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.UploadHook = (_, _) => new FilePutResponse(false, 0, "http-401");

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
    }

    // ── Huỷ / một lượt / sổ ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task HuyGiuaChung_GiuSoPhanDaXong_ChayLaiDayNot()
    {
        using var w = new PushWorld();
        for (var i = 1; i <= 12; i++) w.AddImages(1000 + i, [i]);
        using var cts = new CancellationTokenSource();
        w.Port.OnPut = n => { if (n == 5) cts.Cancel(); };

        var r = await w.Pusher.RunAsync(null, cts.Token);

        Assert.Equal(MediaPushOutcome.Cancelled, r.Outcome);
        var onDisk = new MediaPushLedger(w.LedgerPath).Count;
        Assert.True(onDisk >= 3, $"sổ trên đĩa chỉ có {onDisk} SP");   // phần đã xong đã được GHI RA ĐĨA lúc huỷ (không chờ nhịp 2 giây)
        Assert.True(onDisk < 12);

        var done = w.Port.Puts.Distinct().Count();
        w.Port.Puts.Clear();
        var again = await w.Pusher.RunAsync();
        Assert.Equal(MediaPushOutcome.Completed, again.Outcome);
        Assert.Equal(12 - onDisk, again.Progress.ItemsTotal);   // chỉ phần chưa xong
        Assert.True(done > 0);
    }

    [Fact]
    public async Task HuyBangCancel_NgayGiuaLuot()
    {
        using var w = new PushWorld();
        for (var i = 1; i <= 12; i++) w.AddImages(1000 + i, [i]);
        w.Port.OnPut = n => { if (n == 4) w.Pusher.Cancel(); };

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Cancelled, r.Outcome);
        Assert.True(w.Port.Puts.Count < 12);
        Assert.False(w.Pusher.IsRunning);
    }

    [Fact]
    public async Task HaiLuotKhongChong()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        var gate = new TaskCompletionSource();
        w.Port.MissingGate = () => gate.Task;

        var first = w.Pusher.RunAsync();
        while (!w.Pusher.IsRunning) await Task.Delay(5);
        var second = await w.Pusher.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));   // nếu lượt hai chạy thật thì nó chờ cổng mãi → quá hạn = đỏ, không treo

        Assert.Equal(MediaPushOutcome.AlreadyRunning, second.Outcome);
        Assert.Contains("đẩy", second.Message);
        Assert.Empty(w.Port.Puts);
        gate.SetResult();
        var r = await first;
        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Single(w.Port.Puts);
        Assert.Equal(MediaPushOutcome.Completed, w.Pusher.LastResult!.Outcome);   // lượt bị từ chối không ghi đè kết quả
    }

    [Fact]
    public async Task SoHong_DoiTenGiuLai_CoiNhuSoTrong()
    {
        using var w = new PushWorld();
        Directory.CreateDirectory(Path.GetDirectoryName(w.LedgerPath)!);
        File.WriteAllText(w.LedgerPath, "{ đây không phải json");
        w.AddImages(1001, [1]);
        var p = w.NewPusher();

        var r = await p.RunAsync();

        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(w.LedgerPath)!, "media-push.json.bad-*"));
        Assert.Contains(w.Logs, l => l.Contains("sổ đẩy hỏng"));
        Assert.Equal(1, r.Progress.ImagesPushed);                       // coi như sổ trống: đẩy lại
        Assert.True(w.LedgerHasImages(1001, [1]));                      // và sổ mới ghi được
    }

    [Fact]
    public void SoSaiPhienBan_CungDuocGiuLai()
    {
        using var w = new PushWorld();
        Directory.CreateDirectory(Path.GetDirectoryName(w.LedgerPath)!);
        File.WriteAllText(w.LedgerPath, "{\"version\":99,\"items\":{}}");

        _ = w.NewPusher();

        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(w.LedgerPath)!, "media-push.json.bad-*"));
    }

    [Fact]
    public async Task GhiSoTheoNhip_KhongGhiLaiSauTungAnh()
    {
        var t = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        using var w = new PushWorld(() => t);   // đồng hồ đứng: nhịp 2 giây không bao giờ tới
        for (var i = 1; i <= 50; i++) w.AddImages(3000 + i, [i]);

        await w.Pusher.RunAsync();

        Assert.Equal(50, w.Pusher.Ledger.Count);
        Assert.True(w.Pusher.Ledger.WriteCount <= 3, $"đã ghi sổ {w.Pusher.Ledger.WriteCount} lần cho 50 SP");   // lần đầu + lúc kết thúc, không phải 50
        Assert.Equal(50, new MediaPushLedger(w.LedgerPath).Count);
    }

    [Fact]
    public async Task ChuaNoiHub_KhongNem_BaoRo()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.ActivePort = null;

        var r = await w.NewPusher().RunAsync();

        Assert.Equal(MediaPushOutcome.NotConnected, r.Outcome);
        Assert.Contains("Chưa nối Hub", r.Summary());
        Assert.Equal(0, new MediaPushLedger(w.LedgerPath).Count);
    }

    [Fact]
    public async Task Preview_DemSPChuaDay_VaDungLuong()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.AddImages(1002, [2, 3]);   // mã 2 dùng chung: chỉ tính một lần
        var mp4 = w.AddVideo(1002);

        var p = await w.Pusher.PreviewAsync();

        Assert.Equal((2, 2, 1), (p.Items, p.ImageItems, p.VideoItems));
        Assert.Equal(PushWorld.ImageBytes(1).Length + PushWorld.ImageBytes(2).Length + PushWorld.ImageBytes(3).Length, p.ImageBytes);
        Assert.Equal(mp4.Length, p.VideoBytes);

        await w.Pusher.RunAsync();
        var after = await w.Pusher.PreviewAsync();
        Assert.Equal(0, after.Items);
        var all = await w.Pusher.PreviewAsync(new MediaPushOptions(MediaPushMode.KiemLaiTatCa));
        Assert.Equal(2, all.Items);
    }

    [Fact]
    public async Task KhongBaoGioGhiVaoOAnhVideoCuaHarvest()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.AddVideo(1001);
        string Snapshot() => string.Join("|", Directory.EnumerateFiles(w.Dir, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(Path.GetDirectoryName(w.LedgerPath)!, StringComparison.Ordinal))
            .Select(f => f + ":" + new FileInfo(f).Length + ":" + File.GetLastWriteTimeUtc(f).Ticks).OrderBy(x => x));
        var before = Snapshot();

        await w.Pusher.RunAsync();

        Assert.Equal(before, Snapshot());
    }
}
