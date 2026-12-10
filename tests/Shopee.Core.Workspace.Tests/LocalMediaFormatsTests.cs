using System.Text.Json;
using System.Text.Json.Nodes;
using Shopee.Core.Harvest;
using static Shopee.Core.Tests.LocalMediaTestKit;

namespace Shopee.Core.Tests;

/// <summary>GĐ8 — nhận diện ảnh theo byte, kế hoạch ảnh / video từ JSON SP, giới hạn video Shopee, định dạng manifest / json video.</summary>
public sealed class LocalMediaFormatsTests
{
    // ── Nhận diện ảnh ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Detect_JpegPngWebp_DuoiVaKichThuocDungTheoByteThat()
    {
        var jpg = LocalImageInfo.Detect(Jpeg(800, 600))!;
        Assert.Equal(("image/jpeg", ".jpg", 800, 600), (jpg.ContentType, jpg.Extension, jpg.Width, jpg.Height));
        var png = LocalImageInfo.Detect(Png(321, 123))!;
        Assert.Equal(("image/png", ".png", 321, 123), (png.ContentType, png.Extension, png.Width, png.Height));
        var webp = LocalImageInfo.Detect(Webp(320, 200))!;
        Assert.Equal(("image/webp", ".webp", 320, 200), (webp.ContentType, webp.Extension, webp.Width, webp.Height));
    }

    [Fact]
    public void Detect_JpegCoDuLieuThuaSauEoi_VanLaAnhHopLe_ExtensionCungNhuVay()
    {
        var jpg = Jpeg(800, 600, 7);
        byte[] Plus(byte[] extra) => [.. jpg, .. extra];
        var junk = Enumerable.Range(0, 300).Select(i => (byte)(i % 200)).ToArray();                 // > 64 byte, không có FFD9
        foreach (var (name, bytes) in new (string, byte[])[]
                 {
                     ("dữ liệu đuôi 300 byte", Plus(junk)),
                     ("ảnh thứ hai nối đuôi (MPF / ảnh kèm bản xem trước)", Plus(Jpeg(40, 30, 9))),
                     ("đuôi toàn số 0", Plus(new byte[4096])),
                 })
        {
            var d = LocalImageInfo.Detect(bytes);
            Assert.True(d is not null, name);
            Assert.Equal(("image/jpeg", ".jpg", 800, 600), (d!.ContentType, d.Extension, d.Width, d.Height));
        }
    }

    [Fact]
    public void Detect_JpegCutTruocEoi_VanBiLoai_DuDuoiThuaCoDai()
    {
        var jpg = Jpeg(800, 600, 7);
        Assert.Null(LocalImageInfo.Detect(jpg[..^2]));                                              // mất đúng EOI
        Assert.Null(LocalImageInfo.Detect([.. jpg[..^2], .. new byte[500]]));                       // cắt dở rồi bị đệm rác sau
    }

    [Fact]
    public void Detect_FileCatDoHoacKhongPhaiAnh_Null()
    {
        var jpg = Jpeg();
        Assert.Null(LocalImageInfo.Detect(jpg[..^40]));                                  // JPEG cụt đuôi (thiếu FFD9)
        var png = Png();
        Assert.Null(LocalImageInfo.Detect(png[..^20]));                                  // PNG cụt IEND
        var webp = Webp();
        Assert.Null(LocalImageInfo.Detect(webp[..^6]));                                  // RIFF khai báo dài hơn file
        Assert.Null(LocalImageInfo.Detect("<html>chặn</html>"u8));
        Assert.Null(LocalImageInfo.Detect(Mp4()));
        Assert.Null(LocalImageInfo.Detect([]));
    }

    [Fact]
    public void MaAnh_ChiChuSoGach_KhongCoDauPhanCachDuongDan()
    {
        Assert.True(LocalMediaIds.IsValidImageId("vn-11134207-7ras8-m1vzny7g6fun06"));
        Assert.True(LocalMediaIds.IsValidImageId("sg-11134201-7ra2y-mbeyy7otok7la0"));
        foreach (var bad in new[] { "", "ngan", "../../x-aaaaaaaa", "a/b-aaaaaaaaaaaa", "https://x.y/z", "vn-1134207-aaaa bbbb", "-vn-11134207-abc", new string('a', 129) })
            Assert.False(LocalMediaIds.IsValidImageId(bad), bad);
        Assert.False(LocalMediaIds.IsValidImageId(null));
    }

    // ── Kế hoạch từ JSON SP ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void KeHoach_AnhSpTheoThuTuTrenShopee_DanhSoTu1_ToiDa12()
    {
        var ids = Enumerable.Range(1, 15).Select(Id).ToArray();
        var plan = HarvestMediaPlan.FromJson(SpJson(1001, ids))!;
        Assert.Equal(1001, plan.ItemId);
        Assert.Equal(12, plan.Images.Count);
        Assert.All(plan.Images, s => Assert.Equal(ImageSlot.KindProduct, s.Kind));
        Assert.Equal(Enumerable.Range(1, 12), plan.Images.Select(s => s.Index));
        Assert.Equal(ids.Take(12), plan.Images.Select(s => s.Id));
        Assert.Equal(["p01", "p02", "p03", "p04", "p05", "p06", "p07", "p08", "p09", "p10", "p11", "p12"], plan.Images.Select(s => s.BaseName));
    }

    [Fact]
    public void KeHoach_AnhPhanLoaiNhom1_ChiSoLaViTriLuaChon_LuaChonKhongAnhBoTrong()
    {
        var plan = HarvestMediaPlan.FromJson(SpJson(1002, [Id(1), Id(2)],
            tier: ("Màu", ["Đỏ", "Xanh", "Vàng", "Tím"], [Id(10), null, Id(12), ""])))!;
        var v = plan.Images.Where(s => s.Kind == ImageSlot.KindVariation).ToList();
        Assert.Equal([1, 3], v.Select(s => s.Index));                 // lựa chọn 2 không ảnh, lựa chọn 4 ảnh rỗng → không ô
        Assert.Equal([Id(10), Id(12)], v.Select(s => s.Id));
        Assert.Equal(["v1-01", "v1-03"], v.Select(s => s.BaseName));
        Assert.Equal(2, plan.Images.Count(s => s.Kind == ImageSlot.KindProduct));
    }

    [Fact]
    public void KeHoach_SpKhongBienThe_KhongCoAnhPhanLoai()
    {
        var plan = HarvestMediaPlan.FromJson(SpJson(1003, [Id(1), Id(2), Id(3)]))!;   // tier giả { name:"", options:[""] }
        Assert.All(plan.Images, s => Assert.Equal(ImageSlot.KindProduct, s.Kind));
        Assert.Equal(3, plan.Images.Count);
    }

    [Fact]
    public void KeHoach_MaSaiLuat_VaoOVoiLyDo_KhongBiTai()
    {
        var plan = HarvestMediaPlan.FromJson(SpJson(1004, [Id(1), "https://cf.shopee.vn/file/abc", "ngan"]))!;
        Assert.Null(plan.Images[0].InvalidReason);
        Assert.Equal("mã ảnh không hợp lệ", plan.Images[1].InvalidReason);
        Assert.Equal("mã ảnh không hợp lệ", plan.Images[2].InvalidReason);
        Assert.Equal([1, 2, 3], plan.Images.Select(s => s.Index));
    }

    [Fact]
    public void KeHoach_JsonHong_HoacThieuItemId_Null_KhongNem()
    {
        foreach (var bad in new[] { null, "", "  ", "{ không phải json", "[]", "{\"data\":{}}", "{\"data\":{\"item\":{\"item_id\":0}}}" })
            Assert.Null(HarvestMediaPlan.FromJson(bad));
    }

    [Fact]
    public void KeHoach_Video_LayLinkTuVideoUrlsCuaSp_ThoiLuongVaMaVideo()
    {
        var plan = HarvestMediaPlan.FromJson(SpJson(1005, [Id(1)],
            videoUrls: ["https://mms.vod.susercontent.com/api/v4/1/mms/x.default.mp4", "https://down-zl-vn.vod.susercontent.com/api/v4/1/mms/x.16000081.mp4"],
            duration: 35, vid: "vn-11110105-6v8h4-abc"))!;
        Assert.Equal(["https://mms.vod.susercontent.com/api/v4/1/mms/x.default.mp4", "https://down-zl-vn.vod.susercontent.com/api/v4/1/mms/x.16000081.mp4"], plan.VideoUrls);
        Assert.Equal(35, plan.DurationSec);
        Assert.Equal("vn-11110105-6v8h4-abc", plan.VideoId);

        var none = HarvestMediaPlan.FromJson(SpJson(1006, [Id(1)]))!;
        Assert.Empty(none.VideoUrls);
        Assert.Null(none.DurationSec);
    }

    [Theory]
    [InlineData(9.5, false)]
    [InlineData(60.5, false)]
    [InlineData(10.0, true)]
    [InlineData(60.0, true)]
    public void KeHoach_ThoiLuongGiuNguyenThapPhan_KhongLamTron_DanhGiaGioiHanTheoSoThuc(double duration, bool within)
    {
        var plan = HarvestMediaPlan.FromJson(SpJson(1010, [Id(1)], videoUrls: ["https://mms.vod.susercontent.com/a.mp4"], duration: duration))!;
        Assert.Equal(duration, plan.DurationSec);
        Assert.Equal(within, ShopeeVideoLimits.Evaluate(true, plan.DurationSec, 1024).Within);
    }

    [Fact]
    public void KeHoach_ThoiLuongThapPhan_GhiVaoJsonVideoDungKieuSo_SoNguyenVanLaSoNguyen()
    {
        string Json(double? d) => System.Text.Json.JsonSerializer.Serialize(
            new VideoMeta(1, 1, "t", "u", "v", d, 1, "m", "video/mp4", true, null), LocalMediaIo.JsonOptions);
        Assert.Contains("\"durationSec\": 9.5,", Json(9.5));
        Assert.Contains("\"durationSec\": 35,", Json(35.0));                       // hợp đồng cũ (số nguyên) không đổi với video thời lượng nguyên
        Assert.DoesNotContain("durationSec", Json(null));
        Assert.Contains("thời lượng 9,5 giây < 10 giây", ShopeeVideoLimits.Evaluate(true, 9.5, 1).Reason);
        Assert.Contains("thời lượng 60,5 giây > 60 giây", ShopeeVideoLimits.Evaluate(true, 60.5, 1).Reason);
    }

    [Fact]
    public void KeHoach_FixtureThat_VideoVaPhanLoai()
    {
        var plan = HarvestMediaPlan.FromJson(HarvestTestData.Fixture("pdp-video-1tang-11model-2capdm.json"))!;
        Assert.Equal(24395796182, plan.ItemId);
        Assert.Equal(35, plan.DurationSec);
        Assert.Equal("vn-11110105-6v8h4-mhh2ryt237r838", plan.VideoId);
        Assert.Equal("https://mms.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-6v8h4-mhh2ryt237r838.default.mp4", plan.VideoUrls[0]);
        Assert.Equal(9, plan.Images.Count(s => s.Kind == ImageSlot.KindProduct));
        Assert.Equal(11, plan.Images.Count(s => s.Kind == ImageSlot.KindVariation));
        Assert.Equal(Enumerable.Range(1, 11), plan.Images.Where(s => s.Kind == ImageSlot.KindVariation).Select(s => s.Index));

        var noVariation = HarvestMediaPlan.FromJson(HarvestTestData.Fixture("pdp-khong-bien-the.json"))!;
        Assert.Equal(5, noVariation.Images.Count);
        Assert.All(noVariation.Images, s => Assert.Equal(ImageSlot.KindProduct, s.Kind));
        Assert.Empty(noVariation.VideoUrls);
    }

    private static JsonArray Cases()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(dir.FullName, "Fixtures", "source-image-ids", "cases.json"),
                         Path.Combine(dir.FullName, "tests", "Shopee.Core.Tests", "Fixtures", "source-image-ids", "cases.json"),
                     })
                if (File.Exists(candidate)) return JsonNode.Parse(File.ReadAllText(candidate))!["cases"]!.AsArray();
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Fixtures/source-image-ids/cases.json");
    }

    public static IEnumerable<object[]> CaseNames() => Cases().Select(c => new object[] { c!["name"]!.GetValue<string>() });

    /// <summary>Quy tắc chọn ảnh GIỮ NGUYÊN của GĐ9: cùng fixture với <c>MassUploadExporter.ImageKeys</c> (test SourceImageIdParityTests) —
    /// đổi luật ở một bên mà không đổi bên kia thì một trong hai đỏ.</summary>
    [Theory]
    [MemberData(nameof(CaseNames))]
    public void KeHoach_KhopFixtureChungVoiExporter(string name)
    {
        var c = Cases().First(x => x!["name"]!.GetValue<string>() == name)!;
        var plan = HarvestMediaPlan.FromJson(c["json"]!.ToJsonString());
        if (plan is null)
        {
            // Gốc JSON không có data.item (fixture "gốc là data"): ShopeePdpParser từ chối cả SP — SP đó không bao giờ tới bước lưu ảnh.
            Assert.Throws<HarvestItemRejectedException>(() => ShopeePdpParser.Parse(c["json"]!.ToJsonString()));
            return;
        }
        var expected = c["expected"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        var skipped = c["skipped"]!.AsArray().Select(x => x!.GetValue<string>()).ToHashSet();
        Assert.Equal(expected, plan.Images.Where(s => s.InvalidReason is null).Select(s => s.Id).Distinct().ToList());   // đúng thứ tự: ảnh SP trước, nhóm 1 sau
        Assert.True(skipped.SetEquals(plan.Images.Where(s => s.InvalidReason is not null).Select(s => s.Id)));
    }

    [Fact]
    public void KeHoach_SameMediaAs_PhanBietDoiAnhVaDoiVideo()
    {
        var a = HarvestMediaPlan.FromJson(SpJson(7, [Id(1), Id(2)], videoUrls: ["https://mms.vod.susercontent.com/a.mp4"], duration: 20))!;
        Assert.True(a.SameMediaAs(HarvestMediaPlan.FromJson(SpJson(7, [Id(1), Id(2)], videoUrls: ["https://mms.vod.susercontent.com/a.mp4"], duration: 20))!));
        Assert.False(a.SameMediaAs(HarvestMediaPlan.FromJson(SpJson(7, [Id(1), Id(3)], videoUrls: ["https://mms.vod.susercontent.com/a.mp4"], duration: 20))!));
        Assert.False(a.SameMediaAs(HarvestMediaPlan.FromJson(SpJson(7, [Id(1), Id(2)], videoUrls: ["https://mms.vod.susercontent.com/b.mp4"], duration: 20))!));
        Assert.False(a.SameMediaAs(HarvestMediaPlan.FromJson(SpJson(8, [Id(1), Id(2)], videoUrls: ["https://mms.vod.susercontent.com/a.mp4"], duration: 20))!));
    }

    // ── Giới hạn video Shopee ───────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, 10.0, 1024, true)]
    [InlineData(true, 60.0, 30L * 1024 * 1024, true)]          // biên: đúng 60 giây, đúng 30 MB
    [InlineData(true, 9.0, 1024, false)]
    [InlineData(true, 9.5, 1024, false)]                       // thời lượng thực, KHÔNG làm tròn lên 10
    [InlineData(true, 9.999, 1024, false)]
    [InlineData(true, 10.5, 1024, true)]
    [InlineData(true, 60.5, 1024, false)]                      // không làm tròn xuống 60
    [InlineData(true, 61.0, 1024, false)]
    [InlineData(true, 30.0, 30L * 1024 * 1024 + 1, false)]
    [InlineData(false, 30.0, 1024, false)]
    [InlineData(true, null, 1024, false)]
    public void GioiHanVideoShopee(bool isMp4, double? seconds, long bytes, bool within)
    {
        var (ok, reason) = ShopeeVideoLimits.Evaluate(isMp4, seconds, bytes);
        Assert.Equal(within, ok);
        Assert.Equal(within, reason is null);
    }

    [Fact]
    public void GioiHanVideo_LyDoNeuTungDieuKienHong()
    {
        Assert.Contains("thời lượng 8 giây < 10 giây", ShopeeVideoLimits.Evaluate(true, 8, 100).Reason);
        Assert.Contains("thời lượng 90 giây > 60 giây", ShopeeVideoLimits.Evaluate(true, 90, 100).Reason);
        Assert.Contains("dung lượng", ShopeeVideoLimits.Evaluate(true, 30, 40L * 1024 * 1024).Reason);
        Assert.Contains("không phải MP4", ShopeeVideoLimits.Evaluate(false, 30, 100).Reason);
        Assert.Contains("không rõ thời lượng", ShopeeVideoLimits.Evaluate(true, null, 100).Reason);
        var many = ShopeeVideoLimits.Evaluate(false, 3, 99L * 1024 * 1024).Reason!;
        Assert.Contains("không phải MP4", many);
        Assert.Contains("thời lượng 3 giây", many);
        Assert.Contains("dung lượng", many);
        Assert.True(ShopeeVideoLimits.LooksLikeMp4(Mp4(64)));
        Assert.False(ShopeeVideoLimits.LooksLikeMp4("<html>xxxxxxxxxxxxx"u8));
    }

    // ── Định dạng file hợp đồng ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Manifest_TenTruongDungHopDong_DocLaiDuoc()
    {
        var m = new ImageManifest(1, 24395796182, "2026-11-24T10:00:00.0000000Z",
            [new ImageManifestEntry("product", 1, "p01.jpg", Id(1), "d41d8cd98f00b204e9800998ecf8427e", 1234, "image/jpeg", 800, 600)],
            [new ImageManifestSkip("variation", 2, Id(2), "CDN trả HTTP 404")]);
        var dir = NewDir();
        try
        {
            m.Write(dir);
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")))!.AsObject();
            Assert.Equal(1, (int?)root["version"]);
            Assert.Equal(24395796182, (long?)root["itemId"]);
            Assert.NotNull(root["savedAt"]);
            var img = root["images"]![0]!.AsObject();
            Assert.Equal(["kind", "index", "file", "shopeeHash", "md5", "bytes", "contentType", "width", "height"], img.Select(kv => kv.Key));
            var sk = root["skipped"]![0]!.AsObject();
            Assert.Equal(["kind", "index", "shopeeHash", "reason"], sk.Select(kv => kv.Key));
            var back = ImageManifest.TryRead(dir, 24395796182)!;
            Assert.Equal(m.Images[0], back.Images[0]);
            Assert.Equal(m.Skipped[0], back.Skipped[0]);
            Assert.Equal((m.Version, m.ItemId, m.SavedAt), (back.Version, back.ItemId, back.SavedAt));
            Assert.Null(ImageManifest.TryRead(dir, 999));                                  // sai itemId → không tin
        }
        finally { HarvestTestData.TryDelete(dir); }
    }

    [Fact]
    public void VideoMeta_TenTruongDungHopDong_LyDoBoQuaKhiNull()
    {
        var m = new VideoMeta(1, 5, "2026-11-24T10:00:00Z", "https://mms.vod.susercontent.com/a.mp4", "vn-vid", 35, 2285382, "abc", "video/mp4", true, null);
        var json = JsonSerializer.Serialize(m, LocalMediaIo.JsonOptions);
        var root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(["version", "itemId", "savedAt", "sourceUrl", "shopeeVideoId", "durationSec", "bytes", "md5", "contentType", "withinShopeeLimits"], root.Select(kv => kv.Key));
        var out60 = JsonNode.Parse(JsonSerializer.Serialize(m with { WithinShopeeLimits = false, Reason = "thời lượng 90 giây > 60 giây" }, LocalMediaIo.JsonOptions))!.AsObject();
        Assert.Equal("thời lượng 90 giây > 60 giây", (string?)out60["reason"]);
        Assert.False((bool)out60["withinShopeeLimits"]!);
    }
}
