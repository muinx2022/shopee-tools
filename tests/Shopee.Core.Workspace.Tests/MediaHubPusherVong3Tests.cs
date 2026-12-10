using System.Net;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;
using Shopee.Core.Tests.MassUpload.Video;

namespace Shopee.Core.Tests;

/// <summary>
/// Vòng sửa 3 của bộ đẩy media (plan 2026-12-01-harvest-day-media-len-hub.md, mục 9) phía máy cào: M1 (SavedAt là giờ TẢI XONG — khác mã video thì không so để bỏ đẩy / xoá), M4 (giữ file mà Harvest vẫn
/// <c>File.Move(overwrite)</c> / <c>File.Delete</c> được), M7 (xoá mp4 / meta mồ côi cũ), M9 (meta có BOM), M10 (chỉ xoá cặp cũ hơn khi CÙNG video). Cổng Hub GIẢ, thư mục TẠM — không đụng ổ / %APPDATA% / Hub thật.
/// </summary>
public sealed class MediaHubPusherVong3Tests
{
    private const string OldVideo = "vn-11110105-cu";
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private static (string Mp4, string Meta, byte[] MetaBytes) Foreign(FakeMediaPort port, long itemId, string savedAt, byte seed, DateTimeOffset? mtime = null, string videoId = PushWorld.DefaultVideoId) =>
        MediaHubPusherVong2Tests.PutForeignPair(port, itemId, savedAt, seed, mtime, videoId);

    // ── M1: SavedAt là giờ TẢI XONG, không phải giờ cào ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("2026-12-01T11:00:00Z")]   // Hub mới hơn
    [InlineData("2026-12-01T10:00:00Z")]   // bằng nhau
    public async Task M1_HubMoiHonHoacBangNhungKhacVideo_VanDayBanMinh_KhongXoaBanKia(string hubSavedAt)
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");                                         // máy này: cào video MỚI, tải xong 10:00
        var (hubMp4, hubMeta, _) = Foreign(w.Port, 1001, hubSavedAt, 7, videoId: OldVideo);        // máy kia: cào video CŨ nhưng hàng đợi video tải xong muộn hơn

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(1, r.Progress.VideosPushed);                                                  // vẫn đẩy bản mình
        Assert.Equal(0, r.Progress.VideosHubNewer);                                                // không coi là "Hub có bản mới hơn"
        Assert.Equal([w.Mp4Name(1001), w.MetaName(1001)], w.Port.Uploads);
        Assert.Empty(w.Port.Deleted);                                                              // KHÔNG xoá bản kia (máy xuất chọn theo mã video hiện hành)
        Assert.Contains(hubMp4, w.Port.Files.Keys);
        Assert.Contains(hubMeta, w.Port.Files.Keys);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task M1_ThieuMaVideoMotBen_KhongChungMinhDuocLaKhacVideo_VanTheoLuatSavedAt_HubMoiHonThiKhongDay()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z", videoId: "");                            // json của máy này thiếu mã video (không so được)
        var (hubMp4, hubMeta, _) = Foreign(w.Port, 1001, "2026-12-01T11:00:00Z", 7, videoId: OldVideo);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosHubNewer);                                                // "không so được" KHÔNG phải "khác video": luật SavedAt cũ giữ nguyên
        Assert.Empty(w.Port.Uploads);
        Assert.Empty(w.Port.Deleted);
        Assert.Contains(hubMp4, w.Port.Files.Keys);
        Assert.Contains(hubMeta, w.Port.Files.Keys);
    }

    [Fact]
    public async Task M1_HubKhacVideo_KiemLaiTatCaBaLuot_KhongXoaVaKhongPutLai_SoLuuLuongKhongTangMai()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (hubMp4, hubMeta, _) = Foreign(w.Port, 1001, "2026-12-01T11:00:00Z", 7, videoId: OldVideo);
        var all = new MediaPushOptions(MediaPushMode.KiemLaiTatCa);
        await w.Pusher.RunAsync(all);
        var traffic = w.Port.Uploads.Count + w.Port.Deleted.Count;

        for (var round = 0; round < 3; round++)
        {
            var again = await w.Pusher.RunAsync(all);
            Assert.Equal(1, again.Progress.VideosOnHub);                                            // bản mình đã có đủ → không PUT lại
            Assert.Equal(0, again.Progress.VideosPushed);
            Assert.Equal(0, again.Progress.VideosHubNewer);
        }

        Assert.Equal(traffic, w.Port.Uploads.Count + w.Port.Deleted.Count);
        Assert.Empty(w.Port.Deleted);
        Assert.Contains(hubMp4, w.Port.Files.Keys);
        Assert.Contains(hubMeta, w.Port.Files.Keys);
    }

    [Fact]
    public async Task M1_HubCoBanCuHonCungVideoVaBanCuHonKhacVideoVaBanMoiHonKhacVideo_DayBanMinh_ChiXoaBanCuHonCungVideo()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (olderMp4, olderMeta, _) = Foreign(w.Port, 1001, "2026-11-30T10:00:00Z", 7);                                          // cũ hơn, CÙNG video → xoá như V1
        var (otherOlderMp4, otherOlderMeta, _) = Foreign(w.Port, 1001, "2026-11-30T11:00:00Z", 9, videoId: "vn-11110105-xua");    // cũ hơn nhưng KHÁC video (M10) → để nguyên
        var (newerMp4, newerMeta, _) = Foreign(w.Port, 1001, "2026-12-01T12:00:00Z", 8, videoId: OldVideo);                       // mới hơn nhưng khác video → để nguyên

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal([olderMeta, olderMp4], w.Port.Deleted);                                       // meta trước, mp4 sau
        foreach (var kept in new[] { otherOlderMp4, otherOlderMeta, newerMp4, newerMeta }) Assert.Contains(kept, w.Port.Files.Keys);
    }

    [Fact]
    public async Task M1_NhieuCapCuaMayKhac_CapMtimeMoiNhatLaBanCu_CapMtimeCuHonCungVideoMoiHon_KhongDay()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var now = DateTimeOffset.UtcNow;
        var (staleMp4, staleMeta, _) = Foreign(w.Port, 1001, "2026-11-30T09:00:00Z", 7, mtime: now);                // đẩy lên Hub SAU CÙNG (Mtime mới nhất) nhưng SavedAt cũ hơn bản mình
        var (hubMp4, hubMeta, _) = Foreign(w.Port, 1001, "2026-12-01T11:00:00Z", 8, mtime: now.AddHours(-1));       // đẩy sớm hơn, SavedAt MỚI hơn, cùng video → phải thấy được cặp thứ hai này

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosHubNewer);
        Assert.Equal(0, r.Progress.VideosPushed);
        Assert.Empty(w.Port.Uploads);
        Assert.Empty(w.Port.Deleted);
        Assert.Contains(staleMeta, w.Port.Files.Keys);
        Assert.Contains(hubMeta, w.Port.Files.Keys);
        Assert.Contains(staleMp4, w.Port.Files.Keys);
        Assert.Contains(hubMp4, w.Port.Files.Keys);
    }

    // ── M10: SavedAt là giờ TẢI XONG — máy đẩy sau mang video CŨ không được xoá cặp video ĐÚNG của máy kia ─────────────────────

    private const string NewVideoId = "vn-11110105-moi";

    /// <summary>Ghi cặp mp4 (dựng bằng <see cref="Mp4Builder"/> — hợp lệ cho máy xuất) + json như Harvest của một máy cào. Trả bytes mp4.</summary>
    private static byte[] AddRealVideo(PushWorld w, long itemId, string savedAt, string videoId, int payload, byte seed)
    {
        var mp4 = Mp4Builder.Build(payload, seed);
        File.WriteAllBytes(w.Settings.VideoFileOf(itemId), mp4);
        var meta = new VideoMeta(VideoMeta.CurrentVersion, itemId, savedAt, "https://example.invalid/v.mp4", videoId, 15, mp4.Length, LocalMediaIo.Md5Hex(mp4), "video/mp4", true, null);
        File.WriteAllText(w.Settings.VideoMetaOf(itemId), JsonSerializer.Serialize(meta, LocalMediaIo.JsonOptions));
        return mp4;
    }

    /// <summary>Nguồn video của MÁY XUẤT trỏ vào CHÍNH kho /files giả mà các máy cào đẩy lên (manifest + tải meta + tải mp4).</summary>
    private sealed class PortHubVideoSource(FakeMediaPort port) : IHubVideoSource
    {
        public Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct) => port.ManifestAsync(ct);
        public Task<byte[]?> DownloadAsync(string name, int maxBytes, CancellationToken ct) => port.DownloadFileAsync(name, maxBytes, ct);

        public async Task<bool> DownloadToFileAsync(string name, string destPath, long maxBytes, CancellationToken ct)
        {
            var b = await port.DownloadFileAsync(name, int.MaxValue, ct);
            if (b is null) return false;
            if (b.Length > maxBytes) throw new InvalidDataException("vượt trần");
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            await File.WriteAllBytesAsync(destPath, b, ct);
            return true;
        }
    }

    /// <summary>Máy xuất (VideoService, ổ video trống, chỉ có Hub) lập kế hoạch cho SP <paramref name="itemId"/> khi Hub JSON báo video hiện hành là <paramref name="currentVideoId"/>. Trả trạng thái + số byte của dòng kế hoạch.</summary>
    private static async Task<(string Status, long Bytes)> ExportPlanAsync(FakeMediaPort hubFiles, long itemId, string currentVideoId)
    {
        using var vw = new VideoWorld();
        vw.HubVideoIds[itemId] = currentVideoId;
        var svc = vw.WithHub(new PortHubVideoSource(hubFiles), Path.Combine(vw.Dir, "cache"), () => DateTimeOffset.UtcNow);
        await vw.Ledger("SKU-" + itemId, itemId);
        var row = (await svc.PlanAsync(VideoWorld.Shop, [new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1), "SKU-" + itemId, "live")], CancellationToken.None))[0];
        return (row.Status, row.Bytes ?? -1);
    }

    [Theory]
    [InlineData(false, true)]    // máy A (video mới, SavedAt sớm) đẩy trước, kiểm lại cả SP đã đẩy
    [InlineData(true, true)]     // máy B (video cũ, SavedAt muộn) đẩy trước
    [InlineData(false, false)]   // như trên nhưng chế độ "SP chưa đẩy"
    [InlineData(true, false)]
    public async Task M10_HaiMayChungMotHub_VideoMoiSavedAtSom_VideoCuSavedAtMuon_CaHaiThuTu_CapDungKhongBaoGioBiXoa_MayXuatChonDung(bool oldVideoMachineFirst, bool recheckAll)
    {
        using var a = new PushWorld();   // máy A: cào video MỚI, tải xong 10:05
        using var b = new PushWorld();   // máy B: cào video CŨ, hàng đợi video tải xong 11:00 (SavedAt LỚN hơn)
        b.ActivePort = a.Port;           // hai máy chung MỘT Hub giả
        var mp4A = AddRealVideo(a, 1001, "2026-12-01T10:05:00Z", NewVideoId, payload: 2500, seed: 1);
        var mp4B = AddRealVideo(b, 1001, "2026-12-01T11:00:00Z", OldVideo, payload: 1500, seed: 2);
        var opts = new MediaPushOptions(recheckAll ? MediaPushMode.KiemLaiTatCa : MediaPushMode.ChuaDay);
        var first = oldVideoMachineFirst ? b : a;
        var second = oldVideoMachineFirst ? a : b;
        var bothPairs = new[] { a.Mp4Name(1001), a.MetaName(1001), b.Mp4Name(1001), b.MetaName(1001) }.OrderBy(x => x, StringComparer.Ordinal).ToList();
        var traffic = new List<int>();

        for (var round = 1; round <= 3; round++)
        {
            await first.Pusher.RunAsync(opts);
            await second.Pusher.RunAsync(opts);
            traffic.Add(a.Port.Uploads.Count + a.Port.Deleted.Count);
            Assert.Empty(a.Port.Deleted);                                                          // KHÔNG máy nào xoá cặp của máy kia (khác video)
            Assert.Equal(bothPairs, a.Port.Files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList());
        }

        Assert.Equal(4, traffic[0]);                                                               // mỗi máy đẩy đúng một cặp (mp4 + meta), không hơn
        Assert.Equal(traffic[0], traffic[1]);                                                      // và lượt sau không tăng
        Assert.Equal(traffic[0], traffic[2]);

        // Máy xuất: video hiện hành là MỚI → cặp của A (dù SavedAt nhỏ hơn); là CŨ → cặp của B.
        var (statusNew, bytesNew) = await ExportPlanAsync(a.Port, 1001, NewVideoId);
        Assert.Equal(VideoPlanRow.Ready, statusNew);
        Assert.Equal(mp4A.Length + Mp4Md5Changer.TrailerBytes, bytesNew);
        var (statusOld, bytesOld) = await ExportPlanAsync(a.Port, 1001, OldVideo);
        Assert.Equal(VideoPlanRow.Ready, statusOld);
        Assert.Equal(mp4B.Length + Mp4Md5Changer.TrailerBytes, bytesOld);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task M10_HaiMayChungMotHub_CungMaVideo_CapCuHonVanBiXoa_ChiConCapMoiHon_BaLuot(bool newerFirst)
    {
        using var a = new PushWorld();   // bản CŨ hơn, cùng video
        using var b = new PushWorld();   // bản MỚI hơn, cùng video
        b.ActivePort = a.Port;
        AddRealVideo(a, 1001, "2026-12-01T10:05:00Z", NewVideoId, payload: 2500, seed: 1);
        var mp4B = AddRealVideo(b, 1001, "2026-12-01T11:00:00Z", NewVideoId, payload: 1500, seed: 2);
        var all = new MediaPushOptions(MediaPushMode.KiemLaiTatCa);
        var first = newerFirst ? b : a;
        var second = newerFirst ? a : b;
        var traffic = new List<int>();

        for (var round = 1; round <= 3; round++)
        {
            await first.Pusher.RunAsync(all);
            await second.Pusher.RunAsync(all);
            traffic.Add(a.Port.Uploads.Count + a.Port.Deleted.Count);
            Assert.Equal(new[] { b.Mp4Name(1001), b.MetaName(1001) }.OrderBy(x => x, StringComparer.Ordinal), a.Port.Files.Keys.OrderBy(x => x, StringComparer.Ordinal));
        }

        // B đẩy sau A thì xoá cặp cũ hơn cùng video của A như trước; A đẩy sau B thì thấy bản mới hơn cùng video nên không đẩy, không có gì để xoá.
        Assert.Equal(newerFirst ? [] : [a.MetaName(1001), a.Mp4Name(1001)], a.Port.Deleted);
        Assert.Equal(traffic[0], traffic[1]);
        Assert.Equal(traffic[0], traffic[2]);

        var (status, bytes) = await ExportPlanAsync(a.Port, 1001, NewVideoId);
        Assert.Equal(VideoPlanRow.Ready, status);
        Assert.Equal(mp4B.Length + Mp4Md5Changer.TrailerBytes, bytes);                             // máy xuất lấy cặp MỚI hơn còn lại
    }

    // ── M4: Harvest đổi tên đè / xoá file trong lúc bộ đẩy đang giữ nó ─────────────────────────────────────────────────
    //
    // Sự thật đã đo (PB3Probe của phản biện vòng 2 + bài dưới đây): trên Windows, File.Delete một file đang mở với FileShare.Delete THÀNH CÔNG (xoá chờ), nhưng
    // File.Move(overwrite) đè lên file đang mở thì BỊ TỪ CHỐI (UnauthorizedAccessException) cho tới khi tay cầm đóng — kể cả khi có bit Delete. Vì vậy bộ đẩy chỉ giữ tay cầm trong lúc đọc
    // một mạch vào bộ nhớ, và Harvest tự thử lại (LocalMediaIo.MoveOver: 3 lần cách 80 ms). Bit Delete là thứ giữ cho File.Delete / xoá cặp cũ của Harvest không bị cản.

    private static HashSet<string> HarvestFiles(PushWorld w, long itemId) => new(StringComparer.OrdinalIgnoreCase)
    {
        Path.Combine(w.Settings.ImageDirOf(itemId), "manifest.json"),
        Path.Combine(w.Settings.ImageDirOf(itemId), "p01.jpg"),
        w.Settings.VideoMetaOf(itemId),
        w.Settings.VideoFileOf(itemId),
    };

    [Fact]
    public async Task M4_BoDayDangGiuFile_HarvestVanFileDeleteDuoc_ManifestAnhMp4()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(1001);
        // json video không thử xoá ở đây: bộ đẩy đọc lại nó ở bước đẩy video (xoá giữa chừng = "đang ghi dở", đúng thiết kế) — manifest, ảnh, mp4 thì đọc xong qua tay cầm đã mở.
        var targets = HarvestFiles(w, 1001);
        targets.Remove(w.Settings.VideoMetaOf(1001));
        var errors = new List<string>();
        w.Pusher.WhileFileOpenForTest = path =>
        {
            if (!targets.Remove(path)) return;   // mỗi file thử một lần
            try { File.Delete(path); }           // đúng thao tác của Harvest xoá cặp cũ / dọn file
            catch (Exception ex) { errors.Add($"xoá {Path.GetFileName(path)}: {ex.GetType().Name}"); }
        };

        var r = await w.Pusher.RunAsync();

        Assert.Empty(errors);                    // thiếu bit FileShare.Delete thì Windows từ chối xoá file đang mở
        Assert.Empty(targets);                   // cả ba file đều đã được thử lúc bộ đẩy đang giữ chúng
        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(1, r.Progress.ImagesPushed);                // đọc xong qua tay cầm đã mở rồi mới xoá hẳn
        Assert.Equal(1, r.Progress.VideosPushed);
    }

    [Fact]
    public async Task M4_BoDayDangGiuFile_HarvestFileMoveOverwriteTuThuLai_RoiThanhCong_BoDayKhongGiuMai()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(1001);
        var targets = HarvestFiles(w, 1001);
        var moves = new List<Task>();
        w.Pusher.WhileFileOpenForTest = path =>
        {
            if (!targets.Remove(path)) return;
            var tmp = path + ".harvest-moi.tmp";
            File.Copy(path, tmp);                                              // Harvest ghi bản mới (cùng nội dung: lượt đọc đang diễn ra vẫn khớp manifest / md5)
            moves.Add(Task.Run(() => LocalMediaIo.MoveOver(tmp, path)));       // rồi đổi tên đè bằng chính hàm của Harvest (thử lại 3 lần cách 80 ms)
        };

        var r = await w.Pusher.RunAsync();
        await Task.WhenAll(moves).WaitAsync(TimeSpan.FromSeconds(20));         // không ném: Harvest vấp lúc ta đang đọc nhưng thử lại là qua

        Assert.Equal(4, moves.Count);
        Assert.Empty(targets);
        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(1, r.Progress.ImagesPushed);
        Assert.Equal(1, r.Progress.VideosPushed);
        foreach (var p in HarvestFiles(w, 1001)) Assert.False(File.Exists(p + ".harvest-moi.tmp"));   // và mọi bản mới đã được đổi tên đè xong
    }

    // ── M7: mp4 / meta mồ côi ───────────────────────────────────────────────────────────────────────────────────────────

    private static readonly TimeSpan Old = TimeSpan.FromHours(7);

    [Fact]
    public void M7_NguongMoCoi_CoTen_ItNhat6Gio()
    {
        Assert.True(MediaHubPusher.OrphanMinAge >= TimeSpan.FromHours(6));
    }

    [Fact]
    public async Task M7_MetaMoCoiDuCu_BiXoa_Mp4MoCoiKhongBaoGioXoa_ConMoiThiGiu_VaCapHopLeCuaMayKhacKhongDung()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var now = DateTimeOffset.UtcNow;
        // mp4 mồ côi (không có meta) cũ 7 giờ — vòng 5 (M17): KHÔNG xoá; meta mồ côi (không có mp4) cũ 8 giờ → xoá; mp4 mồ côi MỚI (1 giờ — máy khác có thể đang đẩy dở); mp4 mồ côi không rõ Mtime
        var (orphanMp4, orphanMp4Meta, _) = Foreign(w.Port, 1001, "2026-11-01T10:00:00Z", 11, now - Old);
        w.Port.Files.Remove(orphanMp4Meta); w.Port.Mtimes.Remove(orphanMp4Meta);
        var (orphanMetaMp4, orphanMeta, _) = Foreign(w.Port, 1001, "2026-11-02T10:00:00Z", 12, now - Old - TimeSpan.FromHours(1));
        w.Port.Files.Remove(orphanMetaMp4); w.Port.Mtimes.Remove(orphanMetaMp4);
        var (freshMp4, freshMeta, _) = Foreign(w.Port, 1001, "2026-11-03T10:00:00Z", 13, now - TimeSpan.FromHours(1));
        w.Port.Files.Remove(freshMeta); w.Port.Mtimes.Remove(freshMeta);
        var (unknownMp4, unknownMeta, _) = Foreign(w.Port, 1001, "2026-11-04T10:00:00Z", 14, now);
        w.Port.Files.Remove(unknownMeta); w.Port.Mtimes.Remove(unknownMeta);
        w.Port.Mtimes[unknownMp4] = default;                                                    // Hub không cho biết Mtime → KHÔNG xoá
        // META mồ côi MỚI (1 giờ) và META mồ côi không rõ Mtime: cũng KHÔNG xoá (vòng 5: chỉ meta mới là ứng viên xoá, nên hai ca tuổi phải thử trên meta)
        var (freshMetaMp4, freshOrphanMeta, _) = Foreign(w.Port, 1001, "2026-11-05T10:00:00Z", 17, now - TimeSpan.FromHours(1));
        w.Port.Files.Remove(freshMetaMp4); w.Port.Mtimes.Remove(freshMetaMp4);
        var (unknownMetaMp4, unknownOrphanMeta, _) = Foreign(w.Port, 1001, "2026-11-06T10:00:00Z", 18, now);
        w.Port.Files.Remove(unknownMetaMp4); w.Port.Mtimes[unknownOrphanMeta] = default;
        // cặp HỢP LỆ của máy khác, cùng video, mới hơn bản mình, cũ 30 giờ: không phải mồ côi
        var (okMp4, okMeta, _) = Foreign(w.Port, 1001, "2026-12-02T10:00:00Z", 15, now - TimeSpan.FromHours(30));
        // mồ côi của SP KHÁC (không có trong lượt này): không đụng
        var (otherItemMp4, otherItemMeta, _) = Foreign(w.Port, 2002, "2026-11-01T10:00:00Z", 16, now - Old);
        w.Port.Files.Remove(otherItemMeta); w.Port.Mtimes.Remove(otherItemMeta);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal([orphanMeta], w.Port.Deleted);                                             // chỉ META mồ côi đủ cũ; mp4 mồ côi 7 giờ KHÔNG bị xoá (M17: mp4 thừa chờ hạn 30 ngày của Hub)
        Assert.DoesNotContain(orphanMeta, w.Port.Files.Keys);
        foreach (var kept in new[] { orphanMp4, freshMp4, unknownMp4, freshOrphanMeta, unknownOrphanMeta, okMp4, okMeta, otherItemMp4 }) Assert.Contains(kept, w.Port.Files.Keys);
        Assert.Equal(1, r.Progress.VideosHubNewer);                                             // cặp hợp lệ mới hơn vẫn được tôn trọng (không đẩy)
        Assert.Contains(w.Logs, l => l.Contains("1 file video mồ côi"));
        Assert.Empty(w.Port.Uploads);
    }

    [Fact]
    public async Task M7_Mp4CuaChinhMinhThieuMeta_DuCu_KhongXoa_ChiDayNotMeta()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.Files[w.Mp4Name(1001)] = File.ReadAllBytes(w.Settings.VideoFileOf(1001));        // lần đẩy trước chết giữa mp4 và meta
        w.Port.Mtimes[w.Mp4Name(1001)] = DateTimeOffset.UtcNow - Old;

        var r = await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Deleted);
        Assert.Equal([w.MetaName(1001)], w.Port.Uploads);
        Assert.Equal(1, r.Progress.VideosPushed);
    }

    [Fact]
    public async Task M7_KiemLaiTatCa_MetaMoCoiCuCungDuocDon()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        await w.Pusher.RunAsync();
        var (orphanMp4, orphanMeta, _) = Foreign(w.Port, 1001, "2026-11-01T10:00:00Z", 11, DateTimeOffset.UtcNow - Old);
        w.Port.Files.Remove(orphanMp4); w.Port.Mtimes.Remove(orphanMp4);                        // meta mồ côi (mp4 mất): dọn được. (mp4 mồ côi thì không bao giờ xoá — M17)

        var r = await w.Pusher.RunAsync(new MediaPushOptions(MediaPushMode.KiemLaiTatCa));

        Assert.Equal([orphanMeta], w.Port.Deleted);
        Assert.Equal(1, r.Progress.VideosOnHub);
    }

    // ── M9: meta có BOM ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task M9_JsonVideoTrenOCoBOM_VanDocDuoc_DayNguyenByte()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        var raw = File.ReadAllBytes(w.Settings.VideoMetaOf(1001));
        File.WriteAllBytes(w.Settings.VideoMetaOf(1001), [.. Bom, .. raw]);                     // file do công cụ khác ghi: UTF-8 có BOM (VideoMeta.TryRead vẫn đọc được)

        var preview = await w.Pusher.PreviewAsync();
        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, preview.VideoItems);
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal([.. Bom, .. raw], w.Port.Files[w.MetaName(1001)]);                         // đẩy nguyên byte (tên theo SHA của chính các byte đó)
    }

    [Fact]
    public async Task M9_MetaHubCoBOM_VanDocDuoc_HubMoiHonCungVideo_KhongDay()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, savedAt: "2026-12-01T10:00:00Z");
        var (hubMp4, hubMeta, good) = Foreign(w.Port, 1001, "2026-12-02T10:00:00Z", 7);
        byte[] withBom = [.. Bom, .. good];
        var bomName = HubVideoFiles.MetaName(1001, HubVideoFiles.TryParse(hubMeta, out var parsed) ? parsed.Md5 : "", withBom);   // tên theo SHA của byte CÓ BOM
        w.Port.Files.Remove(hubMeta); w.Port.Files[bomName] = withBom;

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosHubNewer);                                             // đọc được meta có BOM → thấy Hub mới hơn
        Assert.Empty(w.Port.Uploads);
        Assert.Contains(hubMp4, w.Port.Files.Keys);
    }

    // ── B16c: 401 lúc hỏi lại dung lượng sau ảnh lỗi (mutant sống của vòng 2) ───────────────────────────────────────────

    [Fact]
    public async Task B16c_AnhLoiHttp_HoiLaiDungLuongBi401_ChiCoAnh_DungHan_KhongNhoVideoTinhCoPhatHien()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4, 5, 6]);                       // CHỈ ảnh: không có video nào đi qua bước kiểm dung lượng để "tình cờ" phát hiện token sai
        w.NewPusher(imageParallelism: 1);
        w.Port.PutHook = (_, _) => (HttpStatusCode.InternalServerError, null, null);
        w.Port.StatsError = new HttpRequestException("Hub từ chối token giả", null, HttpStatusCode.Unauthorized);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
        Assert.Equal(3 * (MediaHubPusher.MaxRetries + 1), w.Port.Puts.Count);   // dừng ngay sau ba ảnh lỗi liên tiếp (mỗi ảnh thử 1 + 3 lần) + lần hỏi lại, không cố nốt ba ảnh còn lại
    }
}
