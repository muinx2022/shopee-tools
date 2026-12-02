using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;

namespace Shopee.Core.Tests;

/// <summary>
/// Vòng sửa 5 của bộ đẩy media (plan 2026-12-01-harvest-day-media-len-hub.md, mục 11): M17 (không bao giờ xoá mp4 mồ côi — đóng khe lệch giờ P1 và khe đọc-rồi-xoá P2), M18 (xoá cặp cũ phải xét meta
/// còn trỏ tới mp4 trên manifest MỚI — P3, ba máy), M19 (nhánh <c>Different</c> + 401/403 của bước xác nhận mp4, trần 32 cặp — P4). Bốn bài <c>P1…P4</c> là bài dò của phản biện vòng 4, đã đổi khẳng định
/// sang hành vi ĐÚNG. Cổng Hub GIẢ, thư mục TẠM — không đụng ổ / %APPDATA% / Hub thật.
/// </summary>
public sealed class MediaHubPusherVong5Tests
{
    private static readonly TimeSpan Old = TimeSpan.FromHours(7);

    private static (string Mp4, string Meta, byte[] MetaBytes) Foreign(FakeMediaPort port, long itemId, string savedAt, byte seed, DateTimeOffset? mtime = null, string videoId = PushWorld.DefaultVideoId) =>
        MediaHubPusherVong2Tests.PutForeignPair(port, itemId, savedAt, seed, mtime, videoId);

    // ── M17: mp4 mồ côi không bao giờ bị xoá ────────────────────────────────────────────────────────────────────────────

    // P1: máy Y lệch giờ +7 giờ. X PUT mp4 MỚI (đường Absent), dừng ngay trước meta. Y thấy mp4 của X "đã cũ ≥ 6 giờ" theo đồng hồ của mình → trước vòng 5 xoá nó; X đẩy meta rồi ghi sổ (đường Absent
    // không có bước xác nhận) → sổ nói "đã đẩy" mà Hub chỉ còn meta.
    [Fact]
    public async Task P1_MayKhacLechGio_Mp4MoiCuaXTrongMatY_KhongBiXoa_XGhiSoVaHubCoDuCap()
    {
        using var x = new PushWorld();
        using var y = new PushWorld(() => DateTimeOffset.UtcNow + TimeSpan.FromHours(7));
        y.ActivePort = x.Port;
        x.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", seed: 1);
        y.AddVideo(1001, savedAt: "2026-12-01T09:00:00Z", seed: 2, videoId: "vn-11110105-cu");
        var xMp4 = x.Mp4Name(1001);
        var xMeta = x.MetaName(1001);
        var atMeta = new TaskCompletionSource();
        using var proceed = new ManualResetEventSlim();
        x.Port.UploadHook = (name, _) =>
        {
            if (name == xMeta && !atMeta.Task.IsCompleted) { atMeta.TrySetResult(); proceed.Wait(TimeSpan.FromSeconds(30)); }   // X dừng NGAY trước khi meta lên Hub
            return null;
        };

        var xRun = x.Pusher.RunAsync();
        await atMeta.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await y.Pusher.RunAsync();                                                             // Y chạy trọn một lượt chen giữa (đồng hồ Y: mp4 của X đã 7 giờ tuổi)
        proceed.Set();
        var rx = await xRun;

        Assert.Empty(x.Port.Deleted);                                                          // Y không xoá mp4 của X
        Assert.Equal(1, rx.Progress.VideosPushed);
        Assert.Contains(xMp4, x.Port.Files.Keys);
        Assert.Contains(xMeta, x.Port.Files.Keys);
        Assert.True(x.LedgerHasVideo(1001));                                                   // sổ "đã đẩy" khớp với Hub: có đủ cặp
    }

    // P2: cùng đồng hồ. Mp4 của X đã cũ 7 giờ (đường Same, không PUT lại). Y đọc manifest mới (chưa có meta của X) — trong lúc lệnh DELETE của Y "đang bay", X PUT meta + xác nhận (mp4 còn) + ghi sổ,
    // rồi DELETE của Y mới tới: trước vòng 5 mp4 biến mất sau khi X đã ghi sổ.
    [Fact]
    public async Task P2_KheDocRoiXoa_Mp4CuaXKhongBaoGioBiYXoa_KeCaKhiXXongTrongLucDeleteDangBay()
    {
        using var x = new PushWorld();
        using var y = new PushWorld();
        y.ActivePort = x.Port;
        x.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", seed: 1);
        y.AddVideo(1001, savedAt: "2026-12-01T09:00:00Z", seed: 2, videoId: "vn-11110105-cu");
        var xMp4 = x.Mp4Name(1001);
        var xMeta = x.MetaName(1001);
        x.Port.Files[xMp4] = File.ReadAllBytes(x.Settings.VideoFileOf(1001));
        x.Port.Mtimes[xMp4] = DateTimeOffset.UtcNow - Old;
        var atMeta = new TaskCompletionSource();
        using var proceed = new ManualResetEventSlim();
        x.Port.UploadHook = (name, _) =>
        {
            if (name == xMeta && !atMeta.Task.IsCompleted) { atMeta.TrySetResult(); proceed.Wait(TimeSpan.FromSeconds(30)); }
            return null;
        };
        var xRun = x.Pusher.RunAsync();
        await atMeta.Task.WaitAsync(TimeSpan.FromSeconds(30));
        x.Port.DeleteThrow = name =>
        {
            if (name == xMp4) { proceed.Set(); SpinWait.SpinUntil(() => xRun.IsCompleted, TimeSpan.FromSeconds(30)); }          // DELETE của Y "đang bay" trong lúc X làm xong (chỉ xảy ra nếu Y còn xoá mp4)
            return null;
        };

        await y.Pusher.RunAsync();
        proceed.Set();                                                                         // Y không xoá mp4 thì không ai thả X: thả ở đây
        var rx = await xRun;

        Assert.DoesNotContain(xMp4, x.Port.Deleted);
        Assert.Equal(1, rx.Progress.VideosPushed);
        Assert.Contains(xMp4, x.Port.Files.Keys);
        Assert.Contains(xMeta, x.Port.Files.Keys);
        Assert.True(x.LedgerHasVideo(1001));
    }

    // ── M18: xoá cặp cũ — meta trỏ tới mp4 xét trên manifest MỚI ────────────────────────────────────────────────────────

    // P3: ba máy. Cặp cũ A (video V1) và mp4 X. Máy C đẩy meta mới (video V2, bytes TRÙNG mp4 X) SAU ảnh chụp manifest đầu lượt của ta, TRƯỚC lúc ta xoá cặp cũ: xét theo ảnh chụp đầu lượt thì mp4 X
    // "không còn ai dùng" và bị xoá — làm máy C ghi sổ "đã đẩy" mà Hub chỉ còn meta của C.
    [Fact]
    public async Task P3_BaMay_MetaMoiCuaCTroToiMp4CuSauAnhChup_Mp4KhongBiXoa()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", seed: 3, videoId: "vn-11110105-v1");
        var (mp4X, metaA, _) = Foreign(w.Port, 1001, "2026-12-01T09:00:00Z", 7, null, "vn-11110105-v1");
        var metaC = AddMetaCAfterOurMp4(w, mp4X);

        var r = await w.Pusher.RunAsync();

        Assert.NotNull(metaC.Value);
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal([metaA], w.Port.Deleted);                                                 // chỉ meta của cặp cũ cùng video; mp4 X còn meta C trỏ tới
        Assert.Contains(metaC.Value!, w.Port.Files.Keys);
        Assert.Contains(mp4X, w.Port.Files.Keys);
    }

    /// <summary>Móc: ngay khi ta PUT mp4 của mình, máy C thêm một META (video V2) trỏ vào <paramref name="mp4X"/> — tức SAU ảnh chụp manifest đầu lượt, TRƯỚC lúc ta xoá cặp cũ.</summary>
    private static StrongBox<string?> AddMetaCAfterOurMp4(PushWorld w, string mp4X)
    {
        var box = new StrongBox<string?>(null);
        var ourMp4 = w.Mp4Name(1001);
        w.Port.UploadHook = (name, _) =>
        {
            if (name == ourMp4 && box.Value is null)
            {
                var mp4 = w.Port.Files[mp4X];
                var md5 = LocalMediaIo.Md5Hex(mp4);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, 1001, "2026-12-01T09:30:00Z", "https://c.invalid/v.mp4", "vn-11110105-v2", 15, mp4.Length, md5, "video/mp4", true, null), LocalMediaIo.JsonOptions);
                box.Value = HubVideoFiles.MetaName(1001, md5, bytes);
                w.Port.Files[box.Value] = bytes; w.Port.Mtimes[box.Value] = DateTimeOffset.UtcNow;
            }
            return null;
        };
        return box;
    }

    [Fact]
    public async Task M18_XoaCapCu_ManifestMoiLoi_ChiXoaMeta_GiuMp4_VanDayBanMinh()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", seed: 3, videoId: "vn-11110105-v1");
        var (mp4X, metaA, _) = Foreign(w.Port, 1001, "2026-12-01T09:00:00Z", 7, null, "vn-11110105-v1");
        w.Port.ManifestHook = n => { if (n == 2) throw new HttpRequestException("manifest mới lỗi"); };   // lần 1 = đầu lượt; lần 2 = xác nhận trước khi xoá mp4 cặp cũ

        var r = await w.Pusher.RunAsync();

        Assert.Equal(2, w.Port.ManifestCalls);
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(0, r.Progress.VideosFailed);
        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal([metaA], w.Port.Deleted);                                                 // không xác nhận được mp4 còn ai dùng → chỉ xoá meta, mp4 chờ hạn 30 ngày của Hub
        Assert.Contains(mp4X, w.Port.Files.Keys);
        Assert.True(w.LedgerHasVideo(1001));
    }

    // ── M19: bước xác nhận mp4 (EnsureMp4OnHubAsync) ────────────────────────────────────────────────────────────────────

    // mp4 là "Same" theo manifest đầu lượt, meta chưa có (lần đẩy trước chết giữa mp4 và meta). Trong lúc ta PUT meta, Hub đổi nội dung mp4 cùng tên (hỏng giữa đường / bị sửa): manifest xác nhận thấy
    // Different → KHÔNG PUT đè (Cloudflare có thể đã lưu đệm bản cũ), SP lỗi, không ghi sổ.
    [Fact]
    public async Task M19_XacNhanMp4_HubDoiNoiDungMp4CungTen_KhongPutDe_LoiRiengSP_KhongGhiSo()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        var mp4Name = w.Mp4Name(1001);
        var metaName = w.MetaName(1001);
        w.Port.Files[mp4Name] = File.ReadAllBytes(w.Settings.VideoFileOf(1001));
        w.Port.Mtimes[mp4Name] = DateTimeOffset.UtcNow - Old;
        w.Port.UploadHook = (name, _) =>
        {
            if (name == metaName) w.Port.Files[mp4Name] = [.. w.Port.Files[mp4Name], 0xAB];    // mp4 trên Hub bị đổi ngay trước lúc ta xác nhận (cỡ khác)
            return null;
        };

        var r = await w.Pusher.RunAsync();

        Assert.Equal(0, r.Progress.VideosPushed);
        Assert.Equal(1, r.Progress.VideosFailed);
        Assert.DoesNotContain(mp4Name, w.Port.Uploads);                                        // KHÔNG PUT đè mp4 trùng tên khác nội dung
        Assert.Equal([metaName], w.Port.Uploads);
        Assert.False(w.LedgerHasVideo(1001));
        Assert.Contains("trùng tên", r.Progress.LastError);
    }

    // Xác nhận mp4 gặp 401 / 403: Hub từ chối token → dừng HẲN (như mọi chỗ khác), không đi tiếp video sau, không ghi sổ.
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task M19_XacNhanMp4_Manifest401Or403_DungHan_KhongDiTiepVideoSau_KhongGhiSo(HttpStatusCode status)
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.AddVideo(1002);
        foreach (var id in new long[] { 1001, 1002 })                                          // cả hai SP đều ở tình trạng "mp4 có sẵn, meta chưa có" → đều phải qua bước xác nhận
        {
            w.Port.Files[w.Mp4Name(id)] = File.ReadAllBytes(w.Settings.VideoFileOf(id));
            w.Port.Mtimes[w.Mp4Name(id)] = DateTimeOffset.UtcNow - Old;
        }
        w.Port.ManifestHook = n => { if (n == 2) throw new HttpRequestException("Hub từ chối token giả", null, status); };   // lần 2 = bước xác nhận của SP đầu

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
        Assert.Equal(0, r.Progress.VideosPushed);
        Assert.Single(w.Port.Uploads);                                                         // chỉ meta của SP đầu tiên đã lên; SP sau không được đụng tới (dừng hẳn)
        Assert.False(w.LedgerHasVideo(1001));
        Assert.False(w.LedgerHasVideo(1002));
    }

    // ── M19: trần số cặp của máy khác bộ đẩy chịu tải meta để so ─────────────────────────────────────────────────────────

    private static async Task<MediaPushResult> RunWithSameVideoPairAtPosition(int position)
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var now = DateTimeOffset.UtcNow;
        for (var i = 1; i < position; i++)   // position-1 cặp KHÁC video, Mtime mới (xếp trước)
            Foreign(w.Port, 1001, "2026-11-01T10:00:00Z", (byte)(20 + i), now.AddMinutes(-i), $"vn-11110105-khac{i}");
        Foreign(w.Port, 1001, "2026-12-01T11:00:00Z", 9, now.AddDays(-3));                      // CÙNG video, SavedAt mới hơn bản mình, Mtime cũ nhất → đúng vị trí `position`
        var r = await w.Pusher.RunAsync();
        Assert.Empty(w.Port.Deleted);
        return r;
    }

    [Fact]
    public void M19_TranSoCapSoSanh_LaDung32()
    {
        Assert.Equal(32, MediaHubPusher.MaxOtherPairsCompared);
    }

    // Cặp cùng video mới hơn ở vị trí 32 (cuối cùng bộ đẩy còn chịu tải meta) vẫn được thấy → không đẩy thừa. Đổi trần xuống 5 (hay bất cứ số < 32) thì bài này đỏ.
    [Fact]
    public async Task M19_Tran32_CapCungVideoMoiHonOViTri32_VanThay_KhongDay()
    {
        var r = await RunWithSameVideoPairAtPosition(32);

        Assert.Equal(1, r.Progress.VideosHubNewer);
        Assert.Equal(0, r.Progress.VideosPushed);
    }

    // P4 — hành vi ĐÃ CHẤP NHẬN: vị trí 33 vượt trần nên không được so → đẩy bản mình (tốn một cặp thừa, không xoá gì). Nâng trần lên ≥ 33 thì bài này đỏ: trần phải đúng 32, không "rộng tuỳ ý".
    [Fact]
    public async Task P4_Tran32_CapCungVideoViTri33_BoSot_DayBanMinh_KhongXoaGi()
    {
        var r = await RunWithSameVideoPairAtPosition(33);

        Assert.Equal(0, r.Progress.VideosHubNewer);
        Assert.Equal(1, r.Progress.VideosPushed);
    }
}
