using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;

namespace Shopee.Core.Tests;

/// <summary>
/// Vòng sửa 4 của bộ đẩy media (plan 2026-12-01-harvest-day-media-len-hub.md, mục 10) phía máy cào: M11 (dọn mồ côi đua với máy đang đẩy nốt meta), M12 (xoá cặp cũ không kéo theo mp4 dùng chung),
/// M13 (thiếu mã video một bên không chứng minh được "cùng video"), M15 (không bỏ sót cặp cùng video mới hơn ở vị trí ≥ 5). Ba bài <c>PB4_*</c> là bài tái hiện của phản biện vòng 3, đã đổi
/// khẳng định sang hành vi ĐÚNG. Cổng Hub GIẢ, thư mục TẠM — không đụng ổ / %APPDATA% / Hub thật.
/// </summary>
public sealed class MediaHubPusherVong4Tests
{
    private const string OldVideo = "vn-11110105-cu";
    private static readonly TimeSpan Old = TimeSpan.FromHours(7);

    private static (string Mp4, string Meta, byte[] MetaBytes) Foreign(FakeMediaPort port, long itemId, string savedAt, byte seed, DateTimeOffset? mtime = null, string videoId = PushWorld.DefaultVideoId) =>
        MediaHubPusherVong2Tests.PutForeignPair(port, itemId, savedAt, seed, mtime, videoId);

    /// <summary>Thêm một META nữa (SavedAt / mã video riêng) trỏ vào mp4 đã có trên Hub — hai cặp dùng chung một mp4 (mã video đổi mà bytes giữ nguyên).</summary>
    private static string PutMetaFor(FakeMediaPort port, long itemId, string mp4Name, string savedAt, string videoId, DateTimeOffset mtime)
    {
        var mp4 = port.Files[mp4Name];
        var md5 = LocalMediaIo.Md5Hex(mp4);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, itemId, savedAt, "https://other.invalid/v.mp4", videoId, 15, mp4.Length, md5, "video/mp4", true, null), LocalMediaIo.JsonOptions);
        var name = HubVideoFiles.MetaName(itemId, md5, bytes);
        port.Files[name] = bytes;
        port.Mtimes[name] = mtime;
        return name;
    }

    // ── M11: bên ĐẨY xác nhận mp4 còn trên Hub trước khi ghi sổ ─────────────────────────────────────────────────────────

    // Máy X: lần đẩy trước chết giữa mp4 và meta (mp4 lên Hub 7 giờ trước, chưa có meta, sổ chưa ghi). Máy Y cũng cào SP 1001 (video khác md5). Hai lượt đẩy chạy cùng lúc: X đã đọc manifest (thấy mp4 của mình = Same),
    // Y chạy trọn một lượt rồi X PUT meta. Trước vòng 4, Y xoá mp4 của X như "mồ côi" và X ghi sổ "đã đẩy" trong khi Hub chỉ còn meta không mp4. Từ vòng 5 (M17) Y KHÔNG BAO GIỜ xoá mp4 mồ côi,
    // nên X chỉ việc xác nhận mp4 còn (manifest mới) rồi ghi sổ — không phải PUT lại mp4.
    [Fact]
    public async Task PB4_MoCoi_DuaHaiMay_YKhongXoaMp4CuaX_XXacNhanMp4ConVaGhiSo()
    {
        using var x = new PushWorld();
        using var y = new PushWorld();
        y.ActivePort = x.Port;
        x.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", seed: 1);                             // X: video hiện hành
        y.AddVideo(1001, savedAt: "2026-12-01T09:00:00Z", seed: 2, videoId: "vn-11110105-cu"); // Y: video cũ
        var xMp4 = x.Mp4Name(1001);
        var xMeta = x.MetaName(1001);
        x.Port.Files[xMp4] = File.ReadAllBytes(x.Settings.VideoFileOf(1001));
        x.Port.Mtimes[xMp4] = DateTimeOffset.UtcNow - Old;

        var atMeta = new TaskCompletionSource();
        using var proceed = new ManualResetEventSlim();
        x.Port.UploadHook = (name, _) =>
        {
            if (name == xMeta && !atMeta.Task.IsCompleted) { atMeta.TrySetResult(); proceed.Wait(TimeSpan.FromSeconds(30)); }   // X dừng NGAY trước khi meta lên Hub
            return null;
        };

        var xRun = x.Pusher.RunAsync();
        await atMeta.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await y.Pusher.RunAsync();                                                            // Y chạy trọn một lượt chen giữa
        proceed.Set();
        var rx = await xRun;

        Assert.Empty(x.Port.Deleted);                                // Y không xoá mp4 mồ côi của X (M17) — dù meta của X chưa lên và mp4 đã cũ 7 giờ
        Assert.Equal(1, rx.Progress.VideosPushed);
        Assert.Contains(xMeta, x.Port.Files.Keys);                   // X đẩy meta…
        Assert.Contains(xMp4, x.Port.Files.Keys);                    // …mp4 còn nguyên: Hub có đủ cặp của X
        Assert.Equal(0, x.Port.Uploads.Count(n => n == xMp4));       // nên không phải PUT lại mp4
        Assert.True(x.LedgerHasVideo(1001));                         // chỉ ghi sổ khi cặp đủ
        var again = await x.Pusher.RunAsync(new MediaPushOptions(MediaPushMode.KiemLaiTatCa));
        Assert.Equal(1, again.Progress.VideosOnHub);                 // lượt kiểm lại thấy cặp đủ, không đẩy gì thêm
        Assert.Contains(xMp4, x.Port.Files.Keys);
    }

    [Fact]
    public async Task M11_Day_Mp4SanCoNhungMatKhiXacNhanVaManifestMoiLoi_KhongGhiSo_LuotSauDayNot()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.Files[w.Mp4Name(1001)] = File.ReadAllBytes(w.Settings.VideoFileOf(1001));        // lần đẩy trước chết giữa mp4 và meta
        w.Port.Mtimes[w.Mp4Name(1001)] = DateTimeOffset.UtcNow - Old;
        w.Port.ManifestHook = n => { if (n >= 2) throw new HttpRequestException("mất mạng giữa chừng"); };   // manifest ĐẦU lượt thì được, lần xác nhận thì hỏng

        var r = await w.Pusher.RunAsync();

        Assert.Equal(0, r.Progress.VideosPushed);
        Assert.Equal(1, r.Progress.VideosFailed);                                              // không xác nhận được → lỗi riêng SP, không "xong"
        Assert.False(w.LedgerHasVideo(1001));                                                  // KHÔNG ghi sổ

        w.Port.ManifestHook = null;
        var next = await w.Pusher.RunAsync();                                                  // lượt sau: meta đã có, mp4 còn → cặp đủ
        Assert.Equal(1, next.Progress.VideosOnHub);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task M11_Day_Mp4SanCoMoi_XacNhanBangManifestMoi_KhongPutLaiMp4()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.Files[w.Mp4Name(1001)] = File.ReadAllBytes(w.Settings.VideoFileOf(1001));
        w.Port.Mtimes[w.Mp4Name(1001)] = DateTimeOffset.UtcNow - Old;

        var r = await w.Pusher.RunAsync();

        Assert.Equal([w.MetaName(1001)], w.Port.Uploads);                                       // mp4 còn, mới (7 giờ): không PUT lại
        Assert.Equal(2, w.Port.ManifestCalls);                                                 // manifest đầu lượt + một lần xác nhận trước khi ghi sổ
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task M11_Day_Mp4SanCoGanHan30Ngay_PutLaiCungBytesDeLamMoiMtime()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        var mp4Name = w.Mp4Name(1001);
        w.Port.Files[mp4Name] = File.ReadAllBytes(w.Settings.VideoFileOf(1001));
        w.Port.Mtimes[mp4Name] = DateTimeOffset.UtcNow - MediaHubPusher.Mp4RefreshAge - TimeSpan.FromDays(1);   // gần hạn 30 ngày của Hub (xoá theo Mtime từng file)

        var r = await w.Pusher.RunAsync();

        Assert.Equal([w.MetaName(1001), mp4Name], w.Port.Uploads);                              // meta rồi PUT lại mp4 (tên theo nội dung — đè an toàn)
        Assert.True(DateTimeOffset.UtcNow - w.Port.Mtimes[mp4Name] < TimeSpan.FromMinutes(5));   // Mtime được làm mới
        Assert.Equal(File.ReadAllBytes(w.Settings.VideoFileOf(1001)), w.Port.Files[mp4Name]);
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task M11_Day_Mp4SanCoGanHan_PutLaiHong_KhongGhiSo()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        var mp4Name = w.Mp4Name(1001);
        w.Port.Files[mp4Name] = File.ReadAllBytes(w.Settings.VideoFileOf(1001));
        w.Port.Mtimes[mp4Name] = DateTimeOffset.UtcNow - MediaHubPusher.Mp4RefreshAge - TimeSpan.FromDays(1);
        w.Port.UploadHook = (name, _) => name == mp4Name ? new FilePutResponse(false, 0, "http-400") : null;

        var r = await w.Pusher.RunAsync();

        Assert.Equal(0, r.Progress.VideosPushed);
        Assert.Equal(1, r.Progress.VideosFailed);
        Assert.False(w.LedgerHasVideo(1001));
    }

    // ── M11: bên DỌN đọc manifest MỚI ngay trước khi xoá ────────────────────────────────────────────────────────────────

    // M17: mp4 mồ côi (không meta, đủ cũ) KHÔNG BAO GIỜ bị xoá — kể cả khi manifest mới vẫn không có meta. (Trước vòng 5 bài này khẳng định "manifest mới có meta thì không xoá"; luật mới bao trùm: không xoá mp4 mồ côi.)
    [Fact]
    public async Task M17_Don_Mp4MoCoiDuCu_KhongBaoGioXoa_DuManifestMoiVanKhongCoMeta()
    {
        using var y = new PushWorld();
        y.AddVideo(1001, savedAt: "2026-12-01T09:00:00Z", seed: 2, videoId: OldVideo);
        var (xMp4, xMeta, _) = Foreign(y.Port, 1001, "2026-12-01T10:00:00Z", 7, DateTimeOffset.UtcNow - Old);
        y.Port.Files.Remove(xMeta); y.Port.Mtimes.Remove(xMeta);                                  // mp4 mồ côi cũ 7 giờ, chưa có meta

        var r = await y.Pusher.RunAsync();

        Assert.Empty(y.Port.Deleted);                                                             // mp4 mồ côi không bị xoá
        Assert.Contains(xMp4, y.Port.Files.Keys);
        Assert.Equal(1, y.Port.ManifestCalls);                                                    // không có ứng viên (meta) nào nên cũng không đọc manifest lần hai
        Assert.Equal(1, r.Progress.VideosPushed);                                                 // Y vẫn đẩy bản của mình
        Assert.Equal(0, r.Progress.VideosFailed);
    }

    [Fact]
    public async Task M11_Don_MetaMoCoiNhungManifestMoiDaCoMp4_KhongXoa()
    {
        using var y = new PushWorld();
        y.AddVideo(1001, savedAt: "2026-12-01T09:00:00Z", seed: 2, videoId: OldVideo);
        var (xMp4, xMeta, _) = Foreign(y.Port, 1001, "2026-12-01T10:00:00Z", 7, DateTimeOffset.UtcNow - Old);
        var xMp4Bytes = y.Port.Files[xMp4];
        y.Port.Files.Remove(xMp4); y.Port.Mtimes.Remove(xMp4);                                    // ảnh chụp đầu lượt: meta mồ côi (mp4 chưa có / vừa bị xoá)
        y.Port.ManifestHook = n => { if (n == 2) { y.Port.Files[xMp4] = xMp4Bytes; y.Port.Mtimes[xMp4] = DateTimeOffset.UtcNow; } };   // mp4 vừa được PUT lại

        await y.Pusher.RunAsync();

        Assert.Empty(y.Port.Deleted);
        Assert.Contains(xMeta, y.Port.Files.Keys);
        Assert.Contains(xMp4, y.Port.Files.Keys);
    }

    [Fact]
    public async Task M11_Don_ManifestMoiLoi_KhongXoaGi_VanDayBanMinh()
    {
        using var y = new PushWorld();
        y.AddVideo(1001, savedAt: "2026-12-01T09:00:00Z", seed: 2, videoId: OldVideo);
        var (xMp4, xMeta, _) = Foreign(y.Port, 1001, "2026-12-01T10:00:00Z", 7, DateTimeOffset.UtcNow - Old);
        y.Port.Files.Remove(xMp4); y.Port.Mtimes.Remove(xMp4);                                    // META mồ côi đủ cũ (từ vòng 5 chỉ meta mới bị dọn)
        y.Port.ManifestHook = n => { if (n == 2) throw new HttpRequestException("manifest mới lỗi"); };

        var r = await y.Pusher.RunAsync();

        Assert.Equal(2, y.Port.ManifestCalls);                                                    // đã thử đọc manifest mới
        Assert.Empty(y.Port.Deleted);                                                             // không xác nhận được → không xoá
        Assert.Contains(xMeta, y.Port.Files.Keys);
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
    }

    // ── M12: xoá cặp cũ không kéo theo mp4 DÙNG CHUNG ───────────────────────────────────────────────────────────────────

    // Hub: hai cặp DÙNG CHUNG một mp4 X (mã video đổi mà bytes giữ nguyên — đúng ca T7): P_a (video V1, SavedAt 09:00), P_b (video V2 = hiện hành, SavedAt 09:30).
    // Máy này cào V1 (bytes khác, SavedAt 10:00): P_a "cũ hơn, cùng video" bị xoá — nhưng mp4 X còn được P_b (khác video, được GIỮ theo M10) dùng.
    [Fact]
    public async Task PB4_XoaCapCuCungVideo_KhongXoaMp4DungChungVoiCapKhacVideoDuocGiu()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", seed: 3, videoId: "vn-11110105-v1");
        var (mp4X, metaA, _) = Foreign(w.Port, 1001, "2026-12-01T09:00:00Z", 7, videoId: "vn-11110105-v1");
        var metaB = PutMetaFor(w.Port, 1001, mp4X, "2026-12-01T09:30:00Z", "vn-11110105-v2", DateTimeOffset.UtcNow);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal([metaA], w.Port.Deleted);                       // chỉ meta của cặp cũ cùng video; mp4 X còn người dùng
        Assert.Contains(mp4X, w.Port.Files.Keys);
        Assert.Contains(metaB, w.Port.Files.Keys);                   // cặp V2 vẫn nguyên vẹn (meta + mp4)
        Assert.DoesNotContain(metaA, w.Port.Files.Keys);
    }

    [Fact]
    public async Task M12_HaiCapCuCungVideoDungChungMotMp4_CaHaiBiXoa_NenMp4CungBiXoa()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", seed: 3, videoId: "vn-11110105-v1");
        var (mp4X, metaA, _) = Foreign(w.Port, 1001, "2026-12-01T08:00:00Z", 7, videoId: "vn-11110105-v1");
        var metaB = PutMetaFor(w.Port, 1001, mp4X, "2026-12-01T09:00:00Z", "vn-11110105-v1", DateTimeOffset.UtcNow);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(3, w.Port.Deleted.Count);
        Assert.Equal(new[] { metaA, metaB }.OrderBy(n => n, StringComparer.Ordinal), w.Port.Deleted.Take(2).OrderBy(n => n, StringComparer.Ordinal));   // meta trước
        Assert.Equal(mp4X, w.Port.Deleted[2]);                                                        // mp4 sau: không còn meta nào trỏ tới nó
        Assert.DoesNotContain(mp4X, w.Port.Files.Keys);
    }

    // ── M13: thiếu mã video một bên không chứng minh được "cùng video" ───────────────────────────────────────────────────

    // Bản mình THIẾU mã video, SavedAt mới hơn; Hub có cặp CÓ mã video (có thể là video hiện hành) cũ hơn: trước vòng 4 bị xoá như "cùng video".
    [Fact]
    public async Task PB4_BanMinhThieuMaVideo_KhongXoaCapCoMaVideoCuaMayKhac()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", videoId: "");
        var (hubMp4, hubMeta, _) = Foreign(w.Port, 1001, "2026-12-01T09:00:00Z", 7, videoId: "vn-11110105-hienhanh");

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);                    // bản mình vẫn lên Hub
        Assert.Empty(w.Port.Deleted);                                // nhưng KHÔNG xoá cặp có mã (không chứng minh được là cùng video)
        Assert.Contains(hubMp4, w.Port.Files.Keys);
        Assert.Contains(hubMeta, w.Port.Files.Keys);
    }

    [Theory]
    //          mã của mình, mã trên Hub, SavedAt Hub,             bỏ đẩy?, xoá?
    [InlineData("",          "",          "2026-12-01T09:00:00Z", false,   false)]   // cả hai thiếu mã, Hub cũ hơn: đẩy, không xoá (chưa chắc cùng)
    [InlineData("",          "",          "2026-12-01T11:00:00Z", true,    false)]   // cả hai thiếu mã, Hub mới hơn: luật SavedAt cũ → bỏ đẩy
    [InlineData("vn-aaa",    "",          "2026-12-01T09:00:00Z", false,   false)]   // Hub thiếu mã, mình có mã, Hub cũ hơn: đẩy, không xoá
    [InlineData("vn-aaa",    "",          "2026-12-01T11:00:00Z", false,   false)]   // Hub thiếu mã, mình có mã, Hub MỚI hơn: KHÔNG bỏ đẩy (Hub có thể giữ video khác)
    [InlineData("vn-aaa",    "",          "2026-12-01T10:00:00Z", false,   false)]   // bằng nhau cũng vậy
    [InlineData("",          "vn-bbb",    "2026-12-01T11:00:00Z", true,    false)]   // mình thiếu mã, Hub mới hơn: luật SavedAt cũ → bỏ đẩy (bài M1_ThieuMaVideoMotBen)
    [InlineData("vn-aaa",    "vn-aaa",    "2026-12-01T09:00:00Z", false,   true)]    // chắc cùng video, Hub cũ hơn: đẩy rồi xoá
    [InlineData("vn-aaa",    "vn-aaa",    "2026-12-01T11:00:00Z", true,    false)]   // chắc cùng video, Hub mới hơn: bỏ đẩy
    [InlineData("vn-aaa",    "vn-bbb",    "2026-12-01T09:00:00Z", false,   false)]   // chắc KHÁC video: đẩy, không xoá
    public async Task M13_MaVideoThieuMotBen_LuatBoDayVaLuatXoa(string ours, string hub, string hubSavedAt, bool expectSkip, bool expectDelete)
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", videoId: ours);
        var (hubMp4, hubMeta, _) = Foreign(w.Port, 1001, hubSavedAt, 7, videoId: hub);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(expectSkip ? 1 : 0, r.Progress.VideosHubNewer);
        Assert.Equal(expectSkip ? 0 : 1, r.Progress.VideosPushed);
        Assert.Equal(expectDelete ? [hubMeta, hubMp4] : [], w.Port.Deleted);
        Assert.Equal(expectDelete, !w.Port.Files.ContainsKey(hubMeta));
    }

    // ── M15: không bỏ sót cặp cùng video mới hơn ở vị trí ≥ 5 ──────────────────────────────────────────────────────────

    [Fact]
    public async Task M15_BonCapKhacVideoMtimeMoi_MotCapCungVideoSavedAtMoiHonMtimeCu_VanThayVaKhongDay()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var now = DateTimeOffset.UtcNow;
        var others = new List<(string Mp4, string Meta)>();
        for (var i = 1; i <= 4; i++)   // đúng 4 cặp (số cặp bộ đẩy ngày xưa chịu xét)
        {
            var (m, t, _) = Foreign(w.Port, 1001, $"2026-11-0{i}T10:00:00Z", (byte)(20 + i), now.AddMinutes(-i), videoId: $"vn-11110105-khac{i}");   // KHÁC video, đẩy lên gần đây
            others.Add((m, t));
        }
        var (sameMp4, sameMeta, _) = Foreign(w.Port, 1001, "2026-12-01T11:00:00Z", 9, now.AddDays(-3));                 // CÙNG video, SavedAt MỚI hơn bản mình, nhưng Mtime cũ nhất (vị trí thứ 5)

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosHubNewer);                  // thấy cặp thứ 5 → Hub đã có bản mới hơn cùng video
        Assert.Equal(0, r.Progress.VideosPushed);
        Assert.Empty(w.Port.Uploads);
        Assert.Empty(w.Port.Deleted);
        Assert.Contains(sameMeta, w.Port.Files.Keys);
        Assert.Contains(sameMp4, w.Port.Files.Keys);
        foreach (var (m, t) in others) { Assert.Contains(m, w.Port.Files.Keys); Assert.Contains(t, w.Port.Files.Keys); }
    }
}
