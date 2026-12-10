using Shopee.Core.Harvest;
using static Shopee.Core.Tests.LocalMediaTestKit;

namespace Shopee.Core.Tests;

/// <summary>GĐ8 — lưu ảnh của MỘT SP ra ổ theo hợp đồng: tên file / thứ tự / đuôi, manifest ghi CUỐI + nguyên tử, bỏ qua khi đã có,
/// <c>skipped</c>, ổ đầy, cầu dao, huỷ giữa chừng.</summary>
public sealed class HarvestImageSaverTests : IDisposable
{
    private readonly string _root = NewDir();
    private readonly FakeDisk _disk = new();
    private readonly FakeFetcher _fetch = new();
    private string Images => Path.Combine(_root, "images");
    private HarvestImageSaver Saver() => new(_disk, () => Clock);

    public void Dispose() => HarvestTestData.TryDelete(_root);

    private static MediaJob JobOf(string json) => MediaJob.From(HarvestMediaPlan.FromJson(json)!, Clock, imagesDone: false, videoDone: true);

    private string DirOf(long item) => Path.Combine(Images, item.ToString());

    private Task<ImageJobOutcome> Run(MediaJob job, ImageRunStats? stats = null, Func<bool>? timeUp = null, CancellationToken ct = default) =>
        Saver().RunAsync(job, Images, _fetch, stats ?? new ImageRunStats(), timeUp ?? (() => false), ct);

    private static ImageFetchResult Ok(byte[] b) => ImageFetchResult.Ok(b);

    [Fact]
    public async Task LuuDungTenThuTuDuoi_ManifestGhiCuoi_NguyenTu()
    {
        var jpg1 = Jpeg(800, 600, 1);
        var png2 = Png(100, 50);
        var webp3 = Webp(320, 200);
        var jpg4 = Jpeg(640, 640, 4);
        _fetch.Results[Id(1)] = Ok(jpg1);
        _fetch.Results[Id(2)] = Ok(png2);
        _fetch.Results[Id(3)] = Ok(webp3);
        _fetch.Results[Id(4)] = Ok(jpg4);
        // Ảnh SP: 1, 2, 3. Nhóm 1: lựa chọn 1 = ảnh 4, lựa chọn 2 = TRÙNG ảnh SP số 1 (tải một lần, ghi hai file).
        var job = JobOf(SpJson(555, [Id(1), Id(2), Id(3)], tier: ("Màu", ["Đỏ", "Xanh"], [Id(4), Id(1)])));
        var dir = DirOf(555);
        var manifestSeenDuringFetch = false;
        _fetch.OnFetch = _ => manifestSeenDuringFetch |= File.Exists(Path.Combine(dir, "manifest.json"));

        var stats = new ImageRunStats();
        var outcome = await Run(job, stats);

        Assert.True(outcome.Done);
        Assert.Null(outcome.StoppedBy);
        Assert.False(manifestSeenDuringFetch, "manifest chỉ được xuất hiện SAU khi mọi ảnh đã nằm trên ổ");
        Assert.Equal([Id(1), Id(2), Id(3), Id(4)], _fetch.Calls);          // mã trùng chỉ tải một lần
        Assert.Equal(["manifest.json", "p01.jpg", "p02.png", "p03.webp", "v1-01.jpg", "v1-02.jpg"],
            Directory.GetFiles(dir).Select(Path.GetFileName).Order().ToList());   // đuôi theo loại ảnh thật; không sót .tmp
        Assert.Equal(jpg1, File.ReadAllBytes(Path.Combine(dir, "p01.jpg")));
        Assert.Equal(jpg1, File.ReadAllBytes(Path.Combine(dir, "v1-02.jpg")));

        var m = ImageManifest.TryRead(dir, 555)!;
        Assert.Equal(1, m.Version);
        Assert.Equal(Clock.UtcDateTime.ToString("o"), m.SavedAt);
        Assert.Empty(m.Skipped);
        Assert.Equal(
            [("product", 1, "p01.jpg", Id(1), "image/jpeg", 800, 600), ("product", 2, "p02.png", Id(2), "image/png", 100, 50),
             ("product", 3, "p03.webp", Id(3), "image/webp", 320, 200), ("variation", 1, "v1-01.jpg", Id(4), "image/jpeg", 640, 640),
             ("variation", 2, "v1-02.jpg", Id(1), "image/jpeg", 800, 600)],
            m.Images.Select(e => (e.Kind, e.Index, e.File, e.ShopeeHash, e.ContentType, e.Width, e.Height)).ToList());
        Assert.Equal(LocalMediaIo.Md5Hex(jpg1), m.Images[0].Md5);
        Assert.Equal(jpg1.Length, m.Images[0].Bytes);
        Assert.Equal(5, stats.FilesSaved);

        // manifest được ghi SAU mọi file ảnh (đo trên ổ thật).
        var manifestTime = File.GetLastWriteTimeUtc(Path.Combine(dir, "manifest.json"));
        foreach (var f in Directory.GetFiles(dir, "*.*").Where(f => !f.EndsWith("manifest.json")))
            Assert.True(File.GetLastWriteTimeUtc(f) <= manifestTime, f);
    }

    /// <summary>Một lượt = chạy các việc rồi <see cref="HarvestImageSaver.SettleAttempts"/> (như <c>HarvestMediaService.RunImagesAsync</c>); việc "đồng
    /// hành" có ảnh về chứng tỏ CDN đang sống nên lỗi tạm của ô kia mới tính một lần thử.</summary>
    private async Task<bool> RoundWithHealthyNeighbour(MediaJob job, int round)
    {
        var stats = new ImageRunStats();
        var o = await Run(job, stats);
        _fetch.Results[Id(100 + round)] = Ok(Jpeg(10, 10, (byte)(100 + round)));
        await Run(JobOf(SpJson(900 + round, [Id(100 + round)])), stats);
        HarvestImageSaver.SettleAttempts(stats);
        return o.Done;
    }

    [Fact]
    public async Task LoiTamKhongCoManifest_QuaSoLanThuThiBoOKemLyDo_RoiMoiGhiManifest()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = ImageFetchResult.Temp("CDN chặn (HTTP 403)");
        var job = JobOf(SpJson(556, [Id(1), Id(2)]));
        var dir = DirOf(556);

        for (var round = 1; round < HarvestImageSaver.MaxSlotAttempts; round++)
        {
            Assert.False(await RoundWithHealthyNeighbour(job, round));
            Assert.False(File.Exists(Path.Combine(dir, "manifest.json")), $"lượt {round}: còn ảnh chờ thì chưa được có manifest");
            Assert.Equal(round, job.Slots[1].Attempts);
        }
        Assert.Equal(1, _fetch.Calls.Count(c => c == Id(1)));              // ảnh đã lưu không tải lại ở các lượt sau

        Assert.False(await RoundWithHealthyNeighbour(job, HarvestImageSaver.MaxSlotAttempts));   // lần thử thứ 4: ô bị bỏ nhưng manifest ghi ở lần nhặt kế
        Assert.Equal(MediaSlotState.Skipped, job.Slots[1].Status);
        var last = await Run(job);
        Assert.True(last.Done);
        var m = ImageManifest.TryRead(dir, 556)!;
        Assert.Single(m.Images);
        var skip = Assert.Single(m.Skipped);
        Assert.Equal(("product", 2, Id(2)), (skip.Kind, skip.Index, skip.ShopeeHash));
        Assert.Contains("CDN chặn (HTTP 403)", skip.Reason);
        Assert.Contains("đã thử 4 lần", skip.Reason);
    }

    [Fact]
    public async Task LoiRiengAnh_VaoSkippedNgay_AnhConLaVanLuu()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = new ImageFetchResult(ImageFetchKind.Gone, null, "CDN trả HTTP 404");
        _fetch.Results[Id(3)] = new ImageFetchResult(ImageFetchKind.TooLarge, null, "Ảnh quá lớn (9999999 byte > 5242880)");
        _fetch.Results[Id(4)] = Ok(new byte[HarvestImageSaver.MaxImageBytes + 1]);   // vượt trần dù extension không báo
        var job = JobOf(SpJson(557, [Id(1), Id(2), Id(3), Id(4), "https://cf.shopee.vn/file/xxxxxxxxxx"]));

        var stats = new ImageRunStats();
        var outcome = await Run(job, stats);

        Assert.True(outcome.Done);
        var m = ImageManifest.TryRead(DirOf(557), 557)!;
        Assert.Equal(["p01.jpg"], m.Images.Select(e => e.File));
        Assert.Equal([2, 3, 4, 5], m.Skipped.Select(s => s.Index));
        Assert.Contains("404", m.Skipped[0].Reason);
        Assert.Contains("quá lớn", m.Skipped[1].Reason);
        Assert.Contains("quá lớn", m.Skipped[2].Reason);
        Assert.Equal("mã ảnh không hợp lệ", m.Skipped[3].Reason);
        Assert.DoesNotContain("https://cf.shopee.vn/file/xxxxxxxxxx", _fetch.Calls);   // mã sai luật không bao giờ đi ra CDN
        Assert.Equal(3, stats.Skipped);                                          // 3 ô bỏ trong lần chạy này (ô mã sai luật đã bị bỏ từ lúc dựng việc)
        Assert.Equal(4, m.Skipped.Count);
    }

    [Fact]
    public async Task DuLieuKhongPhaiAnh_CoiLaLoiTam_KhongLuuFileRac()
    {
        _fetch.Results[Id(1)] = Ok("<html>captcha</html>"u8.ToArray());
        var job = JobOf(SpJson(558, [Id(1)]));
        var stats = new ImageRunStats();
        var o = await Run(job, stats);
        Assert.False(o.Done);
        Assert.Single(stats.Suspects);
        HarvestImageSaver.SettleAttempts(stats);
        Assert.Equal(0, job.Slots[0].Attempts);                                  // cả lượt không có ảnh nào về → CDN đang chặn, chưa tính lần thử
        Assert.False(Directory.Exists(DirOf(558)) && Directory.GetFiles(DirOf(558)).Length > 0);
    }

    [Fact]
    public async Task DaCoManifestHopLeKhop_BoQuaKhongTaiLai()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = Ok(Png());
        var json = SpJson(559, [Id(1), Id(2)]);
        Assert.True((await Run(JobOf(json))).Done);
        Assert.Equal(2, _fetch.Calls.Count);
        var before = File.ReadAllText(Path.Combine(DirOf(559), "manifest.json"));

        var again = JobOf(json);
        Assert.True(HarvestImageSaver.IsAlreadyComplete(DirOf(559), again.Plan));
        var outcome = await Run(again);
        Assert.True(outcome.Done);
        Assert.Equal(2, _fetch.Calls.Count);                                   // không tải thêm
        Assert.Equal(before, File.ReadAllText(Path.Combine(DirOf(559), "manifest.json")));   // không ghi lại
    }

    [Fact]
    public async Task ManifestHetHopLe_KhiMatFileHoacCutFileHoacSaiItemId_TaiLai()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        var json = SpJson(560, [Id(1)]);
        await Run(JobOf(json));
        var plan = HarvestMediaPlan.FromJson(json)!;
        var dir = DirOf(560);
        Assert.True(HarvestImageSaver.IsAlreadyComplete(dir, plan));

        File.AppendAllText(Path.Combine(dir, "p01.jpg"), "x");                  // người dùng sửa / cắt file → khác dung lượng
        Assert.False(HarvestImageSaver.IsAlreadyComplete(dir, plan));
        var redo = JobOf(json);
        Assert.True((await Run(redo)).Done);
        Assert.Equal(2, _fetch.Calls.Count);                                    // tải lại
        Assert.True(HarvestImageSaver.IsAlreadyComplete(dir, plan));

        File.Delete(Path.Combine(dir, "p01.jpg"));
        Assert.False(HarvestImageSaver.IsAlreadyComplete(dir, plan));

        File.WriteAllText(Path.Combine(dir, "manifest.json"), "{ hỏng");
        Assert.False(HarvestImageSaver.IsAlreadyComplete(dir, plan));
        Assert.False(HarvestImageSaver.IsAlreadyComplete(Path.Combine(_root, "khong-co"), plan));
    }

    [Fact]
    public async Task SpDoiAnhSauKhiCaoLai_DonAnhCuCuaTool_GiuFileLaCuaNguoiDung()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = Ok(Png());
        _fetch.Results[Id(9)] = Ok(Jpeg(20, 20, 9));
        await Run(JobOf(SpJson(561, [Id(1), Id(2)])));
        var dir = DirOf(561);
        File.WriteAllText(Path.Combine(dir, "ghi-chu.txt"), "của người dùng");
        Assert.True(File.Exists(Path.Combine(dir, "p02.png")));

        var changed = JobOf(SpJson(561, [Id(1), Id(9)]));                       // ảnh số 2 đổi
        Assert.False(HarvestImageSaver.IsAlreadyComplete(dir, changed.Plan));
        var seenManifestWhileRedownloading = false;
        _fetch.OnFetch = _ => seenManifestWhileRedownloading |= File.Exists(Path.Combine(dir, "manifest.json"));
        Assert.True((await Run(changed)).Done);

        Assert.False(seenManifestWhileRedownloading, "manifest cũ phải bị gỡ TRƯỚC khi tải lại (không có manifest = chưa xong)");
        Assert.False(File.Exists(Path.Combine(dir, "p02.png")), "ảnh cũ không còn trong kế hoạch phải bị dọn");
        Assert.True(File.Exists(Path.Combine(dir, "p02.jpg")));
        Assert.Equal("của người dùng", File.ReadAllText(Path.Combine(dir, "ghi-chu.txt")));
        Assert.Equal([Id(1), Id(9)], ImageManifest.TryRead(dir, 561)!.Images.Select(e => e.ShopeeHash));
    }

    [Fact]
    public async Task OĐầy_NgungTruocKhiTai_KhongManifest_ConTrongHang_CoChoLaiThiTaiTiep()
    {
        _disk.Free = 1 * OneGb;                                                  // dưới ngưỡng 5 GB
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        var job = JobOf(SpJson(562, [Id(1)]));

        var o = await Run(job);

        Assert.False(o.Done);
        Assert.Equal(MediaRound.StopLowDisk, o.StoppedBy);
        Assert.Empty(_fetch.Calls);
        Assert.Equal(0, job.Slots[0].Attempts);                                  // ổ đầy không tính là lần thử hỏng
        Assert.False(File.Exists(Path.Combine(DirOf(562), "manifest.json")));

        _disk.Free = 50 * OneGb;
        Assert.True((await Run(job)).Done);
        Assert.Equal([Id(1)], _fetch.Calls);
    }

    [Fact]
    public async Task CdnChetCaLuot_KhongOMatLanThu_MuoiLuotLienTiepVanGiuAnh_CdnSongLaiThiXong()
    {
        var job = JobOf(SpJson(569, [Id(1), Id(2)]));                              // CDN chặn hết (mặc định = Temp)
        for (var round = 0; round < 10; round++)
        {
            var stats = new ImageRunStats();
            await Run(job, stats);
            HarvestImageSaver.SettleAttempts(stats);
        }
        Assert.All(job.Slots, s => Assert.Equal((MediaSlotState.Pending, 0), (s.Status, s.Attempts)));
        Assert.False(File.Exists(Path.Combine(DirOf(569), "manifest.json")));

        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = Ok(Png());
        Assert.True((await Run(job)).Done);
    }

    [Fact]
    public async Task CauDaoLoiTam_NamLanLienTiep_DungLuot()
    {
        var job = JobOf(SpJson(563, Enumerable.Range(1, 8).Select(Id).ToArray()));   // CDN chặn hết (mặc định = Temp)
        var stats = new ImageRunStats();
        var o = await Run(job, stats);
        Assert.Equal(MediaRound.StopCdn, o.StoppedBy);
        Assert.Equal(HarvestImageSaver.TempBreaker, _fetch.Calls.Count);
        Assert.Equal(HarvestImageSaver.TempBreaker, stats.TempStreak);
        Assert.Equal(HarvestImageSaver.TempBreaker, stats.Suspects.Count);          // 5 ô hỏng tạm, 3 ô chưa tới lượt
        Assert.All(job.Slots, s => Assert.Equal(0, s.Attempts));                   // chưa ô nào bị tính lần thử (chưa "Settle")
    }

    [Fact]
    public async Task AnhThanhCongGiuaChung_ResetChuoiLoi()
    {
        for (var i = 1; i <= 8; i++) _fetch.Results[Id(i)] = i == 4 ? Ok(Jpeg(10, 10, 4)) : ImageFetchResult.Temp("lỗi");
        var job = JobOf(SpJson(564, Enumerable.Range(1, 8).Select(Id).ToArray()));
        var o = await Run(job);
        Assert.Null(o.StoppedBy);                                                  // 3 lỗi → 1 ảnh được → 4 lỗi: chưa đủ 5 liên tiếp
        Assert.Equal(8, _fetch.Calls.Count);
        Assert.Equal(MediaSlotState.Saved, job.Slots[3].Status);
    }

    [Fact]
    public async Task HetGio_DungTruocAnhKe_GiuTrangThaiDaLam()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = Ok(Jpeg(10, 10, 2));
        var job = JobOf(SpJson(565, [Id(1), Id(2)]));
        var o = await Run(job, timeUp: () => _fetch.Calls.Count >= 1);
        Assert.False(o.Done);
        Assert.Equal(MediaRound.StopDeadline, o.StoppedBy);
        Assert.Equal([Id(1)], _fetch.Calls);
        Assert.Equal([MediaSlotState.Saved, MediaSlotState.Pending], job.Slots.Select(s => s.Status));
    }

    [Fact]
    public async Task HuyGiuaChung_Nem_GiuAnhDaLuu_KhongManifest()
    {
        using var cts = new CancellationTokenSource();
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = Ok(Jpeg(10, 10, 2));
        _fetch.OnFetch = id => { if (id == Id(2)) cts.Cancel(); };
        _fetch.Gate = (_, ct) => { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        var job = JobOf(SpJson(566, [Id(1), Id(2)]));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(job, ct: cts.Token));

        Assert.Equal(MediaSlotState.Saved, job.Slots[0].Status);
        Assert.False(File.Exists(Path.Combine(DirOf(566), "manifest.json")));
    }

    [Fact]
    public async Task ThuMucDichLaFile_LoiGhi_LaLoiTamCuaO_KhongNemRaNgoai()
    {
        Directory.CreateDirectory(Images);
        File.WriteAllText(DirOf(567), "tôi là file, không phải thư mục");          // chặn việc tạo thư mục ảnh
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        var job = JobOf(SpJson(567, [Id(1)]));
        // PurgeOwnFiles bỏ qua (không là thư mục); tạo thư mục thất bại → ném IO cho tầng dịch vụ xử (không nuốt thành "xong").
        await Assert.ThrowsAnyAsync<Exception>(() => Run(job));
        Assert.False(job.ImagesDone);
    }

    [Fact]
    public async Task SpTatCaMaSaiLuat_VanGhiManifestVoiSkipped()
    {
        var job = JobOf(SpJson(568, ["ngan", "https://x/y"]));
        var o = await Run(job);
        Assert.True(o.Done);
        Assert.Empty(_fetch.Calls);
        var m = ImageManifest.TryRead(DirOf(568), 568)!;
        Assert.Empty(m.Images);
        Assert.Equal(2, m.Skipped.Count);
    }

    // ── GĐ8.1 — sửa sau phản biện ───────────────────────────────────────────────────────────────────────────────────

    private Task<ImageJobOutcome> RunAt(MediaJob job, string imagesDir) =>
        Saver().RunAsync(job, imagesDir, _fetch, new ImageRunStats(), () => false, CancellationToken.None);

    [Fact]
    public async Task DoiThuMucAnhGiuaChung_LamLaiTuDau_ManifestKhongLietKeAnhKhongCo()
    {
        var dirA = Path.Combine(_root, "A");
        var dirB = Path.Combine(_root, "B");
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = Ok(Jpeg(10, 10, 2));
        _fetch.Results[Id(3)] = ImageFetchResult.Temp("ổ / CDN trục trặc");
        var job = JobOf(SpJson(600, [Id(1), Id(2), Id(3)]));

        Assert.False((await RunAt(job, dirA)).Done);                               // p01, p02 vào A; p03 hỏng tạm → còn pending
        Assert.Equal([MediaSlotState.Saved, MediaSlotState.Saved, MediaSlotState.Pending], job.Slots.Select(s => s.Status));

        _fetch.Results[Id(3)] = Ok(Jpeg(10, 10, 3));
        _fetch.Calls.Clear();
        Assert.True((await RunAt(job, dirB)).Done);                               // người dùng đổi thư mục ảnh sang B

        Assert.Equal([Id(1), Id(2), Id(3)], _fetch.Calls);                         // tải LẠI cả p01, p02 cho thư mục mới
        var dir = Path.Combine(dirB, "600");
        var m = ImageManifest.TryRead(dir, 600)!;
        Assert.Equal(["p01.jpg", "p02.jpg", "p03.jpg"], m.Images.Select(e => e.File));
        Assert.True(m.IsComplete(dir), "mọi ảnh manifest liệt kê phải có trong thư mục");
        Assert.False(File.Exists(Path.Combine(dirA, "600", "manifest.json")));
        Assert.Equal(dir, job.ImagesDir);
    }

    [Fact]
    public async Task HangDoiCuThieuThuMucAnh_DaBatDauNhungKhongBietODauThiLamLai()
    {
        var dir = Path.Combine(_root, "A");
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = ImageFetchResult.Temp("tạm");
        var job = JobOf(SpJson(601, [Id(1), Id(2)]));
        await RunAt(job, dir);
        Assert.Equal(MediaSlotState.Saved, job.Slots[0].Status);

        job.ImagesDir = null;                                                       // bản hàng đợi ghi trước khi có trường này (đã "started")
        _fetch.Results[Id(2)] = Ok(Jpeg(10, 10, 2));
        _fetch.Calls.Clear();
        Assert.True((await RunAt(job, dir)).Done);
        Assert.Equal([Id(1), Id(2)], _fetch.Calls);                                // không tin ô "saved" không rõ nằm đâu
        Assert.True(ImageManifest.TryRead(Path.Combine(dir, "601"), 601)!.IsComplete(Path.Combine(dir, "601")));
    }

    [Fact]
    public async Task DoiThuMucAnh_OMaSaiLuatVanBiBoNhuCu()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        var job = JobOf(SpJson(602, [Id(1), "ngan"]));
        await RunAt(job, Path.Combine(_root, "A"));
        Assert.True((await RunAt(job, Path.Combine(_root, "B"))).Done);
        var m = ImageManifest.TryRead(Path.Combine(_root, "B", "602"), 602)!;
        Assert.True(m.IsComplete(Path.Combine(_root, "B", "602")));
        Assert.Single(m.Images);
        Assert.Equal("mã ảnh không hợp lệ", Assert.Single(m.Skipped).Reason);
    }

    [Fact]
    public async Task ImgThieuFileTruocManifest_AnhVeHangPending_KhongGhiManifest_LuotSauTaiLai()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = Ok(Jpeg(10, 10, 2));
        var job = JobOf(SpJson(603, [Id(1), Id(2)]));
        var dir = DirOf(603);
        _fetch.OnFetch = id => { if (id == Id(2)) File.Delete(Path.Combine(dir, "p01.jpg")); };   // người dùng / diệt virus xoá p01 sau khi nó đã "saved"

        var o = await Run(job);

        Assert.False(o.Done);                                                       // manifest KHÔNG được liệt kê p01 khi p01 không còn
        Assert.False(File.Exists(Path.Combine(dir, "manifest.json")));
        Assert.Equal(MediaSlotState.Pending, job.Slots[0].Status);
        Assert.Equal(MediaSlotState.Saved, job.Slots[1].Status);

        _fetch.OnFetch = null;
        Assert.True((await Run(job)).Done);
        Assert.Equal([Id(1), Id(2), Id(1)], _fetch.Calls);                         // chỉ tải lại ô thiếu
        Assert.True(ImageManifest.TryRead(dir, 603)!.IsComplete(dir));
    }

    [Fact]
    public async Task FileAnhDoiDungLuongGiuaHaiLuot_TaiLaiTruocKhiTinTrangThai()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = ImageFetchResult.Temp("tạm");
        var job = JobOf(SpJson(604, [Id(1), Id(2)]));
        await Run(job);
        File.AppendAllText(Path.Combine(DirOf(604), "p01.jpg"), "x");              // sai dung lượng so với ô
        _fetch.Results[Id(2)] = Ok(Jpeg(10, 10, 2));
        _fetch.Calls.Clear();
        Assert.True((await Run(job)).Done);
        Assert.Equal([Id(1), Id(2)], _fetch.Calls);
        Assert.True(ImageManifest.TryRead(DirOf(604), 604)!.IsComplete(DirOf(604)));
    }

    [Fact]
    public async Task KhongXoaDuocManifestCu_KhongBatDauTai_KhongDonTiep_RoiMoDuocThiLamDuoc()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        await Run(JobOf(SpJson(605, [Id(1)])));
        var dir = DirOf(605);
        var oldManifest = File.ReadAllText(Path.Combine(dir, "manifest.json"));

        _fetch.Results[Id(9)] = Ok(Jpeg(20, 20, 9));
        var changed = JobOf(SpJson(605, [Id(9)]));                                  // SP đổi ảnh → phải dọn manifest cũ trước
        using (new FileStream(Path.Combine(dir, "manifest.json"), FileMode.Open, FileAccess.Read, FileShare.Read))   // manifest đang bị giữ
        {
            await Assert.ThrowsAsync<MediaDirBusyException>(() => Run(changed));
            Assert.False(changed.ImagesStarted);                                    // việc nằm lại, chưa "started"
            Assert.True(File.Exists(Path.Combine(dir, "p01.jpg")), "manifest xoá ĐẦU TIÊN: hỏng ở đây thì chưa đụng ảnh nào");
            Assert.Equal(oldManifest, File.ReadAllText(Path.Combine(dir, "manifest.json")));
        }
        Assert.Single(_fetch.Calls);                                                // chỉ lần tải đầu; lần bị chặn không gọi CDN

        Assert.True((await Run(changed)).Done);
        Assert.Equal([Id(9)], ImageManifest.TryRead(dir, 605)!.Images.Select(e => e.ShopeeHash));
    }

    [Fact]
    public async Task KhongXoaDuocAnhCu_ManifestDaGo_KhongGhiManifestMoiLenAnhLanLon()
    {
        _fetch.Results[Id(1)] = Ok(Jpeg(10, 10, 1));
        _fetch.Results[Id(2)] = Ok(Png());
        await Run(JobOf(SpJson(606, [Id(1), Id(2)])));
        var dir = DirOf(606);

        _fetch.Results[Id(9)] = Ok(Jpeg(20, 20, 9));
        var changed = JobOf(SpJson(606, [Id(1), Id(9)]));
        using (new FileStream(Path.Combine(dir, "p02.png"), FileMode.Open, FileAccess.Read, FileShare.Read))   // ảnh cũ p02 bị giữ
        {
            await Assert.ThrowsAsync<MediaDirBusyException>(() => Run(changed));
            Assert.False(changed.ImagesStarted);
            Assert.False(File.Exists(Path.Combine(dir, "manifest.json")), "manifest cũ đã gỡ và KHÔNG có manifest mới lên trên ảnh cũ");
        }

        Assert.True((await Run(changed)).Done);                                     // hết khoá → dọn sạch, tải lại
        Assert.False(File.Exists(Path.Combine(dir, "p02.png")));
        Assert.Equal([Id(1), Id(9)], ImageManifest.TryRead(dir, 606)!.Images.Select(e => e.ShopeeHash));
    }
}
