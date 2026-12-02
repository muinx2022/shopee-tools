using System.Net;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;

namespace Shopee.Core.Tests;

/// <summary>
/// Vòng sửa 1 của bộ đẩy media (plan 2026-12-01-harvest-day-media-len-hub.md, mục 7): N1 phân loại lỗi PUT ảnh + bộ đếm liên tiếp, T3 sổ bị khoá, T4 thư mục biến mất / không đọc được,
/// T6 các chỗ phá còn lọt, T7 tên video bất biến gồm mã nội dung + xoá cặp cũ. Cổng Hub GIẢ, thư mục TẠM — không đụng ổ / %APPDATA% / Hub thật.
/// </summary>
public sealed class MediaHubPusherVong1Tests
{
    private static HttpRequestException Net() => new("lỗi mạng giả");

    private static MediaPushOptions Normal => new();

    // ── N1: phân loại lỗi PUT ảnh ────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.UnsupportedMediaType, "unsupported-type")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "too-large")]
    [InlineData(HttpStatusCode.BadRequest, "corrupt-image")]
    [InlineData(HttpStatusCode.BadRequest, "empty")]
    [InlineData(HttpStatusCode.BadRequest, "bad-id")]
    public async Task N1_ChiTuChoiVinhVien_KhiHubNoiRoLoiOAnh(HttpStatusCode code, string error)
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2]);
        w.Port.PutHook = (id, _) => id == PushWorld.Id(2) ? (code, null, error) : null;

        var r = await w.Pusher.RunAsync();

        Assert.Equal((1, 1), (r.Progress.ImagesPushed, r.Progress.ImagesRejected));
        Assert.Single(w.Port.Puts, PushWorld.Id(2));          // không thử lại
        Assert.True(w.LedgerHasImages(1001, [1, 2]));          // từ chối vĩnh viễn = xong
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, null)]              // 400 không mã: proxy / Cloudflare chen vào, KHÔNG phải lỗi của ảnh
    [InlineData(HttpStatusCode.BadRequest, "ids-required")]    // 400 có mã nhưng không phải lỗi ảnh
    [InlineData(HttpStatusCode.Conflict, null)]
    [InlineData(HttpStatusCode.Gone, null)]
    [InlineData((HttpStatusCode)421, null)]
    [InlineData((HttpStatusCode)422, "x")]
    [InlineData(HttpStatusCode.RequestTimeout, null)]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.BadGateway, null)]
    public async Task N1_MoiLoi4xxKhac_LaTamThoi_ThuLai_KhongGhiSoXong(HttpStatusCode code, string? error)
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.Port.PutHook = (_, _) => (code, null, error);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1 + MediaHubPusher.MaxRetries, w.Port.Puts.Count);   // thử lại đủ số lần
        Assert.Equal((0, 0), (r.Progress.ImagesPushed, r.Progress.ImagesRejected));
        Assert.False(w.LedgerHasImages(1001, [1]));                        // ảnh CHƯA lên Hub thì không được ghi "xong"
        Assert.Equal(0, r.Progress.ItemsDone);
        Assert.Contains($"HTTP {(int)code}", r.Progress.LastError);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task N1_404_405_HubCu_DungAnh_BaoRo_KhongGhiSo_VanDayVideo(HttpStatusCode code)
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4, 5, 6]);
        w.AddVideo(1001);
        w.Port.PutHook = (_, _) => (code, null, null);

        var r = await w.Pusher.RunAsync();

        Assert.NotNull(r.ImagesStopped);
        Assert.Contains("Hub chưa có kho ảnh gốc", r.ImagesStopped);
        Assert.True(w.Port.Puts.Count <= 2 * (1 + MediaHubPusher.MaxRetries), $"đã gửi {w.Port.Puts.Count} lần: phải DỪNG ảnh, không gửi hết");
        Assert.False(w.LedgerHasImages(1001, [1, 2, 3, 4, 5, 6]));
        Assert.Equal(0, r.Progress.ImagesRejected);
        Assert.Equal(1, r.Progress.VideosPushed);   // video là kho khác
    }

    [Fact]
    public async Task N1_TuChoiVinhVienVaLoiKhongDuaBoDemLienTiepVe0()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4, 5, 6]);
        w.NewPusher(imageParallelism: 1);   // một luồng: thứ tự gửi = thứ tự mã
        // lỗi mạng, từ chối, lỗi mạng, từ chối, lỗi mạng → 3 lỗi mạng LIÊN TIẾP (từ chối không phải ảnh OK nên không xoá bộ đếm).
        w.Port.PutThrow = (id, _) => id == PushWorld.Id(1) || id == PushWorld.Id(3) || id == PushWorld.Id(5) ? Net() : null;
        w.Port.PutHook = (id, _) => id == PushWorld.Id(2) || id == PushWorld.Id(4) ? (HttpStatusCode.UnsupportedMediaType, null, "unsupported-type") : null;

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.ConnectionLost, r.Outcome);
        Assert.DoesNotContain(PushWorld.Id(6), w.Port.Puts);
    }

    [Fact]
    public async Task N1_ChiAnhDayThanhCongMoiDuaBoDemVe0()
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1, 2, 3, 4, 5, 6]);
        w.NewPusher(imageParallelism: 1);
        // lỗi, lỗi, OK, lỗi, lỗi, OK: không bao giờ 3 lỗi liên tiếp.
        w.Port.PutThrow = (id, _) => id == PushWorld.Id(1) || id == PushWorld.Id(2) || id == PushWorld.Id(4) || id == PushWorld.Id(5) ? Net() : null;

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(2, r.Progress.ImagesPushed);   // chỉ ảnh 3 và 6 lên được; SP chưa xong nên không vào sổ
        Assert.Contains(PushWorld.Id(6), w.Port.Puts);
    }

    [Fact]
    public async Task N1_HoiHubThieuGiThanhCongKhongXoaBoDemLienTiep()
    {
        // Lô hỏi "thiếu gì" trả lời được không có nghĩa PUT chạy được: bộ đếm "liên tiếp" chỉ do ảnh đẩy THÀNH CÔNG xoá — kể cả khi chuỗi lỗi đi qua ranh giới hai lô.
        using var w = new PushWorld();
        w.AddImages(1001, [.. Enumerable.Range(1, 205)]);   // 205 mã → lô 200 + lô 5
        w.Port.PutThrow = (id, _) => id == PushWorld.Id(199) || id == PushWorld.Id(200) || id == PushWorld.Id(201) ? Net() : null;   // 2 lỗi cuối lô 1 + 1 lỗi đầu lô 2
        w.NewPusher(imageParallelism: 1);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.ConnectionLost, r.Outcome);
        Assert.Equal([200, 5], w.Port.MissingBatchSizes);
        Assert.DoesNotContain(PushWorld.Id(202), w.Port.Puts);
    }

    // ── T6: những chỗ phá còn lọt ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task T6_SPCoAnhLechManifest_KhongGhiSo_DuMaChungAnhDuocSPKhacDayLenHub()
    {
        using var w = new PushWorld();
        w.AddImages(1002, [1, 2]);   // SP A (itemId lớn → được duyệt trước): ảnh mã 2 trên ổ bị hỏng
        w.AddImages(1001, [2, 3]);   // SP B: ảnh mã 2 nguyên vẹn
        var p = Path.Combine(w.Settings.ImageDirOf(1002), "p02.jpg");
        var bad = File.ReadAllBytes(p);
        bad[^3] ^= 0x55;
        File.WriteAllBytes(p, bad);
        w.NewPusher(imageParallelism: 1);

        var r = await w.Pusher.RunAsync();

        Assert.Contains(PushWorld.Id(2), w.Port.Puts);                 // mã 2 lên Hub qua bản nguyên vẹn của SP B
        Assert.False(w.LedgerHasImages(1002, [1, 2]));                  // nhưng SP A có ảnh lệch manifest → KHÔNG ghi sổ (lượt sau xử lý lại)
        Assert.True(w.LedgerHasImages(1001, [2, 3]));
        Assert.Equal(1, r.Progress.ItemsDone);
    }

    [Theory]
    [InlineData("http-408")]
    [InlineData("http-429")]
    [InlineData("no-response")]
    [InlineData("http-503")]
    public async Task T6_UploadVideo_408_429_NoResponse_5xx_LaTamThoi_ThuLaiRoiXong(string code)
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.Port.UploadHook = (name, attempt) => name.EndsWith(".mp4") && !name.EndsWith(".meta.mp4") && attempt == 1 ? new FilePutResponse(false, 0, code) : null;

        var r = await w.Pusher.RunAsync();

        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.Equal(0, r.Progress.VideosFailed);
        Assert.Equal(2, w.Port.Uploads.Count(n => n == w.Mp4Name(1001)));   // lần 1 lỗi tạm, lần 2 xong
    }

    [Theory]
    [InlineData("http-401")]
    [InlineData("http-403")]
    public async Task T6_UploadVideo_401_403_DungHan(string code)
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.AddVideo(1002);
        w.Port.UploadHook = (_, _) => new FilePutResponse(false, 0, code);

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.AuthRejected, r.Outcome);
        Assert.Single(w.Port.Uploads);   // dừng hẳn ngay lần đầu, không thử video thứ hai
    }

    [Fact]
    public async Task T6_UploadVideo_400_TuChoi_KhongThuLai_KhongDungLuot()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.AddVideo(1002);
        w.Port.UploadHook = (name, _) => new FilePutResponse(false, 0, "http-400");

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(2, r.Progress.VideosFailed);
        Assert.Equal(2, w.Port.Uploads.Count);   // mỗi mp4 đúng MỘT lần (từ chối vĩnh viễn: không thử lại)
    }

    [Fact]
    public async Task T6_Video_TuChoiKhongDuaBoDemLienTiepVe0()
    {
        using var w = new PushWorld();
        for (var n = 1; n <= 6; n++) w.AddVideo(2000 + n, savedAt: $"2026-12-0{7 - n}T10:00:00Z");   // 2001 mới nhất … 2006 cũ nhất
        // 2001 lỗi tạm, 2002 từ chối, 2003 lỗi tạm, 2004 từ chối, 2005 lỗi tạm → 3 lỗi mạng liên tiếp (từ chối không xoá bộ đếm).
        w.Port.UploadHook = (name, _) =>
        {
            HubVideoFiles.TryParse(name, out var p);
            return p.ItemId is 2001 or 2003 or 2005 ? new FilePutResponse(false, 0, "http-503") : new FilePutResponse(false, 0, "http-400");
        };

        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.ConnectionLost, r.Outcome);
        Assert.DoesNotContain(w.Port.Uploads, n => HubVideoFiles.TryParse(n, out var p) && p.ItemId == 2006);
    }

    [Fact]
    public async Task T6_KhongGiuTayCamFileLucGui_HarvestDoiTenDe_VaXoaDuoc()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.AddImages(1001, [1]);
        Exception? error = null;
        // Đang giữa lúc gửi (PUT ảnh / mp4): Harvest đổi tên đè / xoá file đó. Nếu bộ đẩy còn giữ tay cầm không chia sẻ thì Windows từ chối.
        w.Port.OnPut = _ =>
        {
            try
            {
                var p = Path.Combine(w.Settings.ImageDirOf(1001), "p01.jpg");
                var tmp = p + ".moi";
                File.Copy(p, tmp);
                File.Move(tmp, p, overwrite: true);
            }
            catch (Exception ex) { error = ex; }
        };
        w.Port.UploadHook = (name, _) =>
        {
            try { File.Delete(w.Settings.VideoFileOf(1001)); }
            catch (Exception ex) { error ??= ex; }
            return null;
        };

        await w.Pusher.RunAsync();

        Assert.Null(error);
    }

    // ── T3: sổ bị khoá lúc nạp ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task T3_SoBiKhoaLucNap_TuChoiChayLuot_KhongGhiDe_MoKhoaThiChayBinhThuong()
    {
        using var w = new PushWorld();
        for (var i = 1; i <= 20; i++) w.AddImages(i, [i]);
        await w.Pusher.RunAsync();
        var before = File.ReadAllBytes(w.LedgerPath);
        Assert.Equal(20, new MediaPushLedger(w.LedgerPath).Count);
        w.AddImages(200, [200]);
        w.Port.Puts.Clear();

        MediaPushResult locked;
        MediaPushPreview lockedPreview;
        using (new FileStream(w.LedgerPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var pusher = w.NewPusher();
            lockedPreview = await pusher.PreviewAsync();
            locked = await pusher.RunAsync();
            await Assert.ThrowsAsync<IOException>(() => File.ReadAllBytesAsync(w.LedgerPath));   // chắc chắn lúc chạy lượt, file vẫn đang bị khoá
        }

        Assert.Equal(MediaPushOutcome.Failed, locked.Outcome);
        Assert.Contains("sổ đẩy", locked.Message);
        Assert.Contains("không ghi đè", locked.Message);
        Assert.Empty(w.Port.Puts);                                      // không đẩy gì (không đoán "sổ trống")
        Assert.NotNull(lockedPreview.Error);                            // hộp xác nhận cũng thấy lỗi
        Assert.Equal(before, File.ReadAllBytes(w.LedgerPath));          // sổ thật còn nguyên từng byte
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(w.LedgerPath)!, "*.bad-*"));   // và KHÔNG bị coi là hỏng rồi đổi tên

        // Mở khoá: lượt kế chạy bình thường, chỉ đẩy SP mới, sổ có 21 SP.
        var again = await w.Pusher.RunAsync();
        Assert.Equal(MediaPushOutcome.Completed, again.Outcome);
        Assert.Equal([PushWorld.Id(200)], w.Port.Puts);
        Assert.Equal(21, new MediaPushLedger(w.LedgerPath).Count);
    }

    // ── T4: thư mục ảnh / video ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task T4_ThuMucChuaTungTaoVaSoTrong_ChuaCoGi_KhongPhaiLoi()
    {
        using var w = new PushWorld();
        Directory.Delete(w.Settings.ImagesDir);
        Directory.Delete(w.Settings.VideosDir);

        var preview = await w.Pusher.PreviewAsync();
        var r = await w.Pusher.RunAsync();

        Assert.Null(preview.Error);
        Assert.Equal(0, preview.Items);
        Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
        Assert.Equal(0, r.Progress.ItemsTotal);
    }

    [Theory]
    [InlineData("ảnh")]
    [InlineData("video")]
    public async Task T4_ThuMucBienMat_SoDaCoDuLieu_Failed_KemTenThuMuc_CaOHopXacNhan(string which)
    {
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        w.AddVideo(1001);
        await w.Pusher.RunAsync();
        Assert.Equal(1, new MediaPushLedger(w.LedgerPath).Count);
        var missing = which == "ảnh" ? w.Settings.ImagesDir : w.Settings.VideosDir;
        Directory.Delete(missing, recursive: true);   // ổ D chưa gắn / thư mục bị xoá
        w.Port.Puts.Clear();
        w.Port.Uploads.Clear();

        var preview = await w.Pusher.PreviewAsync();
        var r = await w.Pusher.RunAsync();

        Assert.Equal(MediaPushOutcome.Failed, r.Outcome);
        Assert.Contains(missing, r.Message);          // kèm tên thư mục
        Assert.Contains(which, r.Message);
        Assert.NotNull(preview.Error);
        Assert.Contains(missing, preview.Error);
        Assert.Empty(w.Port.Puts);
        Assert.Empty(w.Port.Uploads);
        Assert.Equal(1, new MediaPushLedger(w.LedgerPath).Count);   // sổ không bị đụng
    }

    [Fact]
    public async Task T4_ThuMucKhongDocDuoc_Failed_KemTenThuMuc()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var w = new PushWorld();
        w.AddImages(1001, [1]);
        var dir = new DirectoryInfo(w.Settings.ImagesDir);
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var rule = new System.Security.AccessControl.FileSystemAccessRule(sid, System.Security.AccessControl.FileSystemRights.ListDirectory,
            System.Security.AccessControl.AccessControlType.Deny);
        var acl = dir.GetAccessControl();
        acl.AddAccessRule(rule);
        dir.SetAccessControl(acl);
        try
        {
            var preview = await w.Pusher.PreviewAsync();
            var r = await w.Pusher.RunAsync();

            Assert.Equal(MediaPushOutcome.Failed, r.Outcome);
            Assert.Contains(w.Settings.ImagesDir, r.Message);
            Assert.Contains(w.Settings.ImagesDir, preview.Error);
            Assert.Empty(w.Port.Puts);
            Assert.Equal(0, new MediaPushLedger(w.LedgerPath).Count);   // lượt lỗi không ghi sổ
        }
        finally
        {
            var undo = dir.GetAccessControl();
            undo.RemoveAccessRule(rule);
            dir.SetAccessControl(undo);
        }
    }

    // ── T7: tên bất biến gồm mã nội dung, xoá cặp cũ ─────────────────────────────────────────────────────────────────

    [Fact]
    public void T7_TenVideo_NhanDienDungHaiDang_VaChiHaiDang()
    {
        var md5 = new string('a', 32);
        var sha = new string('b', 12);
        var mp4 = HubVideoFiles.Mp4Name(77, md5);
        var meta = HubVideoFiles.MetaName(77, md5, sha);
        Assert.Equal($"videos/hv-77-{md5}.mp4", mp4);
        Assert.Equal($"videos/hv-77-{md5}-{sha}.meta.mp4", meta);

        Assert.True(HubVideoFiles.TryParse(mp4, out var a));
        Assert.Equal((77L, md5, (string?)null), (a.ItemId, a.Md5, a.MetaSha12));
        Assert.True(HubVideoFiles.TryParse(meta, out var b));
        Assert.Equal((77L, md5, (string?)sha), (b.ItemId, b.Md5, b.MetaSha12));

        // Không đúng dạng → không phải video Harvest: dạng cũ không mã, hex hoa, thiếu / thừa ký tự, itemId không phải số, thư mục khác, đuôi lạ.
        foreach (var bad in new[]
                 {
                     "videos/hv-77.mp4", "videos/hv-77.meta.mp4", $"videos/hv-77-{md5.ToUpperInvariant()}.mp4", $"videos/hv-77-{md5[..31]}.mp4", $"videos/hv-77-{md5}x.mp4",
                     $"videos/hv-abc-{md5}.mp4", $"videos/hv--{md5}.mp4", $"videos/hv-0-{md5}.mp4", $"videos/hv-77-{md5}-{sha[..11]}.meta.mp4", $"videos/hv-77-{md5}-{sha}.mp4",
                     $"videos/sub/hv-77-{md5}.mp4", $"Videos/hv-77-{md5}.mp4", $"videos/hv-77-{md5}.mp4.bak", $"videos/xhv-77-{md5}.mp4", "", null!,
                 })
            Assert.False(HubVideoFiles.IsHarvestName(bad), bad ?? "(null)");
    }

    [Fact]
    public async Task T7_CaoLaiRaVideoMoi_DayCapMoi_RoiXoaCapCu_MetaTruoc_KhongBaoGioPutDe()
    {
        using var w = new PushWorld();
        w.AddVideo(1001, seed: 1);
        await w.Pusher.RunAsync();
        var (oldMp4, oldMeta) = (w.Mp4Name(1001), w.MetaName(1001));
        w.AddVideo(1002, seed: 5);   // SP khác: không được đụng
        await w.Pusher.RunAsync();
        var otherPair = new[] { w.Mp4Name(1002), w.MetaName(1002) };
        w.Port.Uploads.Clear();
        w.Port.Deleted.Clear();

        w.AddVideo(1001, seed: 9, savedAt: "2026-12-01T12:00:00Z");   // cào lại ra video khác (SavedAt mới hơn)
        var r = await w.Pusher.RunAsync();

        var (newMp4, newMeta) = (w.Mp4Name(1001), w.MetaName(1001));
        Assert.NotEqual(oldMp4, newMp4);
        Assert.NotEqual(oldMeta, newMeta);
        Assert.Equal([newMp4, newMeta], w.Port.Uploads);                 // mp4 rồi meta, tên MỚI
        Assert.Equal([oldMeta, oldMp4], w.Port.Deleted);                 // cặp cũ: meta TRƯỚC, mp4 sau; không đụng SP khác
        Assert.Equal(new[] { newMp4, newMeta }.Concat(otherPair).OrderBy(x => x, StringComparer.Ordinal), w.Port.Files.Keys.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task T7_KhongBaoGioPutDeMotTenDaCo_QuaNhieuLuotCaoLai()
    {
        using var w = new PushWorld();
        var everUploaded = new List<string>();
        for (var seed = 1; seed <= 4; seed++)
        {
            w.AddVideo(1001, seed: (byte)seed, savedAt: $"2026-12-01T1{seed}:00:00Z");
            await w.Pusher.RunAsync();
            everUploaded.AddRange(w.Port.Uploads);
            w.Port.Uploads.Clear();
        }
        // Quay lại video đời đầu (cào lại ra đúng nội dung cũ): tên cũ đã bị xoá, nên lên lại bằng tên đó — KHÔNG phải ghi đè một tên đang có nội dung khác.
        w.AddVideo(1001, seed: 1, savedAt: "2026-12-01T19:00:00Z");
        await w.Pusher.RunAsync();
        everUploaded.AddRange(w.Port.Uploads);

        Assert.Equal(2, w.Port.Files.Count);   // luôn đúng một cặp
        Assert.All(everUploaded.GroupBy(n => n), g => Assert.True(g.Count() <= 2));
    }

    [Fact]
    public async Task T7_DoiShopeeVideoIdMaBytesGiuNguyen_ChiDayMetaMoi_GiuMp4_GiuMetaCuKhacVideo()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        await w.Pusher.RunAsync();
        var (mp4Name, oldMeta) = (w.Mp4Name(1001), w.MetaName(1001));
        var path = w.Settings.VideoMetaOf(1001);
        var m = VideoMeta.TryRead(path, 1001)! with { ShopeeVideoId = "vn-NEW-vid", SavedAt = "2026-12-01T12:00:00Z" };   // Harvest ghi meta mới = SavedAt mới
        File.WriteAllText(path, JsonSerializer.Serialize(m, LocalMediaIo.JsonOptions));
        w.Port.Uploads.Clear();
        w.Port.Deleted.Clear();

        var r = await w.Pusher.RunAsync();

        Assert.Equal(mp4Name, w.Mp4Name(1001));                          // mp4 không đổi
        Assert.NotEqual(oldMeta, w.MetaName(1001));                      // meta đổi tên (SHA khác)
        Assert.Equal([w.MetaName(1001)], w.Port.Uploads);                // chỉ meta mới, mp4 không PUT lại
        Assert.Empty(w.Port.Deleted);                                    // M10: meta cũ là của video KHÁC (mã video đổi) → không xoá (máy xuất chọn theo mã video hiện hành; Hub dọn sau 30 ngày); mp4 dùng chung
        Assert.Contains(oldMeta, w.Port.Files.Keys);
        Assert.Contains(mp4Name, w.Port.Files.Keys);
        Assert.Equal(1, r.Progress.VideosPushed);
        Assert.True(w.LedgerHasVideo(1001));
    }

    [Fact]
    public async Task T7_CapMoiDaCoDuTrenHub_VanDonCapCuCungItemId_KhongDungSPKhacVaTenLa()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        w.HubHasVideo(1001);
        var staleMd5 = new string('a', 32);
        var staleMetaBytes = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, 1001, "2026-11-01T00:00:00Z", "https://x.invalid/v", PushWorld.DefaultVideoId, 15, 1, staleMd5, "video/mp4", true, null),
            LocalMediaIo.JsonOptions);   // cặp CŨ HỢP LỆ (SavedAt cũ hơn bản trên ổ, CÙNG video)
        var stale = (Mp4: HubVideoFiles.Mp4Name(1001, staleMd5), Meta: HubVideoFiles.MetaName(1001, staleMd5, staleMetaBytes));
        var other = HubVideoFiles.Mp4Name(1002, new string('c', 32));
        w.Port.Files[stale.Mp4] = [1];
        w.Port.Files[stale.Meta] = staleMetaBytes;
        w.Port.Files[other] = [3];
        w.Port.Files["videos/hv-1001.mp4"] = [4];            // dạng cũ không mã: không đúng dạng → bộ đẩy không dám xoá
        w.Port.Files["videos/ban-quay-1001.mp4"] = [5];       // video của người dùng

        var r = await w.Pusher.RunAsync();

        Assert.Empty(w.Port.Uploads);
        Assert.Equal((0, 1), (r.Progress.VideosPushed, r.Progress.VideosOnHub));
        Assert.Equal([stale.Meta, stale.Mp4], w.Port.Deleted);
        Assert.Contains(other, w.Port.Files.Keys);
        Assert.Contains("videos/hv-1001.mp4", w.Port.Files.Keys);
        Assert.Contains("videos/ban-quay-1001.mp4", w.Port.Files.Keys);
    }

    [Fact]
    public async Task T7_XoaCapCuHong_KhongPhaiLoi_VanGhiSo()
    {
        foreach (var mode in new[] { "false", "throw" })
        {
            using var w = new PushWorld();
            w.AddVideo(1001, seed: 1);
            await w.Pusher.RunAsync();
            w.AddVideo(1001, seed: 7, savedAt: "2026-12-01T12:00:00Z");
            if (mode == "false") w.Port.DeleteHook = _ => false;
            else w.Port.DeleteThrow = _ => Net();

            var r = await w.Pusher.RunAsync();

            Assert.Equal(MediaPushOutcome.Completed, r.Outcome);
            Assert.Equal((1, 0), (r.Progress.VideosPushed, r.Progress.VideosFailed));
            Assert.True(w.LedgerHasVideo(1001));
        }
    }

    [Fact]
    public async Task T7_ChuKyVideoGomCaSHAMeta_DoiMetaMaBytesGiuNguyen_ThiThanhChuaDay()
    {
        using var w = new PushWorld();
        w.AddVideo(1001);
        await w.Pusher.RunAsync();
        Assert.Equal(0, (await w.Pusher.PreviewAsync()).Items);

        var path = w.Settings.VideoMetaOf(1001);
        var m = VideoMeta.TryRead(path, 1001)! with { ShopeeVideoId = "vn-doi-id" };
        File.WriteAllText(path, JsonSerializer.Serialize(m, LocalMediaIo.JsonOptions));

        Assert.Equal(1, (await w.Pusher.PreviewAsync()).VideoItems);   // md5 mp4 giữ nguyên nhưng meta khác → phải đẩy lại
    }
}
