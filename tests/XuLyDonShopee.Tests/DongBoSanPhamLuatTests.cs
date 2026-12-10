using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Luật THUẦN của "Đồng bộ SP": đọc gói extension (<see cref="DongBoSanPham.PhanTichTrang"/> / <see cref="DongBoSanPham.PhanTichKiem"/>), <see cref="DongBoSanPham.XacMinhShop"/> (chặn đẩy SP vào
/// nhầm shop), <see cref="DongBoSanPham.QuyetDinhTuGhep"/> (chặn ghép nhầm), chia phần đẩy Hub. Nguyên tắc chung: KHÔNG CHẮC THÌ KHÔNG ĐẨY, KHÔNG GHÉP.
/// </summary>
public class DongBoSanPhamLuatTests
{
    // ═════════════════════════ 1. PhanTichTrang / PhanTichKiem ═════════════════════════

    private static string SanPham(long id, string? sku = null) =>
        $$"""{"itemId":{{id}},"name":"SP {{id}}","parentSku":{{(sku is null ? "null" : "\"" + sku + "\"")}},"status":"live","priceMin":1000,"priceMax":2000,"stock":5,"coverImage":null,"variations":[{"id":1,"name":"Màu","values":[]}],"createdAt":"2026-11-01T00:00:00.000Z","modifiedAt":null}""";

    private static string Trang(string items, string them = "")
        => "{\"ok\":true,\"items\":[" + items + "],\"next\":null,\"pageInfo\":\"{}\",\"total\":2,\"size\":48,\"soDong\":2,\"soKhongDocDuoc\":0,\"soThieuKhoaSku\":0" + them + "}";

    [Fact]
    public void PhanTichTrang_DocDuMoiTruongVaTiep_B1()
    {
        var kq = DongBoSanPham.PhanTichTrang(Trang(SanPham(1, "SKU1") + "," + SanPham(2), ",\"extra\":1").Replace("\"next\":null", "\"next\":\"cur-2\""));
        Assert.True(kq.Ok, kq.Loi);
        Assert.Equal(2, kq.Items.Count);
        var sp = kq.Items[0];
        Assert.Equal(1, sp.ItemId);
        Assert.Equal("SKU1", sp.ParentSku);
        Assert.Equal("live", sp.Status);
        Assert.Equal(1000, sp.PriceMin);
        Assert.Equal(2000, sp.PriceMax);
        Assert.Equal(5, sp.Stock);
        Assert.NotNull(sp.VariationsJson);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), sp.CreatedAt);
        Assert.Null(sp.ModifiedAt);
        Assert.Equal("cur-2", kq.Tiep);
        Assert.Equal(2, kq.Total);
        Assert.Equal(48, kq.Size);
        Assert.Equal(2, kq.SoDong);
    }

    [Theory]
    [InlineData("\"next\":null", null)]
    [InlineData("\"next\":\"\"", null)]            // con trỏ rỗng = hết (live)
    [InlineData("\"next\":\"abc\"", "abc")]
    [InlineData("\"next\":3", "3")]                 // draft: số trang kế
    public void PhanTichTrang_Tiep_ChuoiSoHoacNull(string nhan, string? mong)
        => Assert.Equal(mong, DongBoSanPham.PhanTichTrang(Trang("").Replace("\"next\":null", nhan)).Tiep);

    [Fact]
    public void PhanTichTrang_ThieuItems_LaLoi_KhongCoSp()
    {
        var kq = DongBoSanPham.PhanTichTrang("{\"ok\":true,\"next\":null}");
        Assert.False(kq.Ok);
        Assert.Empty(kq.Items);
    }

    [Fact]
    public void PhanTichTrang_DongSpKhongCoItemId_TuChoiCaTrang()
    {
        var kq = DongBoSanPham.PhanTichTrang(Trang(SanPham(1) + ",{\"name\":\"hỏng\"}"));
        Assert.False(kq.Ok);
        Assert.Empty(kq.Items);
    }

    [Fact]
    public void PhanTichTrang_TrungItemId_GiuBanDau()
    {
        var kq = DongBoSanPham.PhanTichTrang(Trang(SanPham(1, "A") + "," + SanPham(1, "B")));
        Assert.True(kq.Ok);
        Assert.Equal("A", Assert.Single(kq.Items).ParentSku);
    }

    [Fact]
    public void PhanTichTrang_TrangRong_VanHopLe()
    {
        var kq = DongBoSanPham.PhanTichTrang(Trang(""));
        Assert.True(kq.Ok);
        Assert.Empty(kq.Items);
    }

    [Theory]
    [InlineData(DongBoSanPham.LoiTamBeo)]
    [InlineData(DongBoSanPham.LoiBiChan)]
    [InlineData(DongBoSanPham.LoiCaptcha)]
    [InlineData(DongBoSanPham.LoiDangNhap)]
    [InlineData(DongBoSanPham.LoiChanBot)]
    [InlineData(DongBoSanPham.LoiQuaGio)]
    [InlineData(DongBoSanPham.LoiMatTab)]
    [InlineData(DongBoSanPham.LoiNgoaiSeller)]
    [InlineData(DongBoSanPham.LoiKhac)]
    [InlineData(DongBoSanPham.LoiConTro)]
    public void PhanTichTrang_GoiLoi_GiuNguyenLoai(string loai)
    {
        var kq = DongBoSanPham.PhanTichTrang($"{{\"ok\":false,\"loai\":\"{loai}\",\"error\":\"lý do\"}}");
        Assert.False(kq.Ok);
        Assert.Equal(loai, kq.Loai);
        Assert.Equal("lý do", kq.Loi);
        Assert.Empty(kq.Items);
    }

    [Fact]
    public void PhanTichTrang_LoaiLa_ThanhKhac()
        => Assert.Equal(DongBoSanPham.LoiKhac, DongBoSanPham.PhanTichTrang("{\"ok\":false,\"loai\":\"la-hoac\",\"error\":\"x\"}").Loai);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("không phải json")]
    [InlineData("[1,2]")]
    [InlineData("{\"ok\":true}")]
    [InlineData("{\"ok\":false,\"loai\":42,\"error\":{\"x\":1}}")]
    [InlineData("{\"ok\":true,\"items\":[{\"itemId\":\"abc\"}]}")]
    [InlineData("{\"ok\":true,\"items\":[],\"total\":\"x\",\"size\":{}}")]
    public void PhanTichTrang_RacHoacThieuHoacKieuLa_LaLoiHoacTrangRong_KhongNem(string? duLieu)
    {
        KetQuaTrangSp? kq = null;
        Assert.Null(Record.Exception(() => kq = DongBoSanPham.PhanTichTrang(duLieu)));
        Assert.False(kq!.Ok && kq.Items.Count > 0 && duLieu is not null && duLieu.Contains("abc"));
    }

    [Fact]
    public void PhanTichTrang_ChuoiCoSurrogateLe_KhongNem_VaKhongBoCaSp()
    {
        var json = "{\"ok\":true,\"items\":[{\"itemId\":1,\"name\":\"x\\ud83d\"}],\"next\":null}";
        var r = DongBoSanPham.PhanTichTrang(json);
        Assert.True(r.Ok, r.Loi);
        Assert.Equal("x\uFFFD", Assert.Single(r.Items).Name);   // surrogate lẻ thay bằng U+FFFD, GIỮ phần còn lại của tên, SP vẫn còn
    }

    /// <summary>T1: tên + SKU có surrogate lẻ thay bằng U+FFFD (cặp đủ đôi giữ nguyên); phân loại (variations) có surrogate lẻ bỏ RIÊNG của SP đó; SP khác không ảnh hưởng.</summary>
    [Fact]
    public void T1_PhanTichTrang_SurrogateLe_TenVaSkuThayFFFD_BienTheHongBoRiengSpDo_SpKhacNguyen()
    {
        var json = "{\"ok\":true,\"next\":null,\"items\":["
                   + "{\"itemId\":1,\"status\":\"live\",\"name\":\"Áo \\ud83d\\ude00 đỏ \\ud83d\",\"parentSku\":\"S\\udc00K\",\"variations\":[{\"id\":0,\"name\":\"Màu\\ud83d\",\"values\":[]}]},"
                   + "{\"itemId\":2,\"status\":\"live\",\"name\":\"Quần\",\"variations\":[{\"id\":0,\"name\":\"Cỡ \\ud83d\\ude00\",\"values\":[]}]}]}";

        var r = DongBoSanPham.PhanTichTrang(json);

        Assert.True(r.Ok, r.Loi);
        var sp1 = r.Items[0];
        Assert.Equal("Áo \U0001F600 đỏ \uFFFD", sp1.Name);          // cặp đủ đôi (emoji) giữ nguyên; nửa lẻ thay
        Assert.Equal("S\uFFFDK", sp1.ParentSku);
        Assert.Null(sp1.VariationsJson);                              // phân loại có surrogate lẻ: bỏ RIÊNG của SP này (không serialize được lên Hub)
        var sp2 = r.Items[1];
        Assert.Equal("Quần", sp2.Name);
        Assert.NotNull(sp2.VariationsJson);                           // SP khác giữ phân loại (cặp đủ đôi hợp lệ)
        // Chuỗi mà ta GIỮ lại phải serialize được như HubClient làm (không ném).
        var op = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        Assert.Null(Record.Exception(() => System.Text.Json.JsonSerializer.Serialize(new { name = sp1.Name, sku = sp1.ParentSku, v = System.Text.Json.JsonDocument.Parse(sp2.VariationsJson!).RootElement.Clone() }, op)));
    }

    // ───────── gói kiểm một SP (productCheck) ─────────

    [Theory]
    [InlineData("{\"ok\":true,\"ton\":true,\"code\":0}", true, 0)]
    [InlineData("{\"ok\":true,\"ton\":false,\"code\":4}", false, 4)]
    [InlineData("{\"ok\":true,\"ton\":null,\"code\":null}", null, null)]
    [InlineData("{\"ok\":true}", null, null)]
    [InlineData("{\"ok\":true,\"ton\":\"false\"}", null, null)]    // KHÔNG BAO GIỜ suy ra "không còn" từ gói sai kiểu
    public void PhanTichKiem_Ok_TonTrueFalseNull(string json, bool? ton, int? code)
    {
        var kq = DongBoSanPham.PhanTichKiem(json);
        Assert.True(kq.Ok);
        Assert.Equal(ton, kq.Ton);
        Assert.Equal(code, kq.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("không phải json")]
    [InlineData("[1]")]
    [InlineData("{\"ok\":\"yes\"}")]
    public void PhanTichKiem_RacLaKhongBietNullKhongBaoGioFalse_KhongNem(string? json)
    {
        KetQuaKiemSp? kq = null;
        Assert.Null(Record.Exception(() => kq = DongBoSanPham.PhanTichKiem(json)));
        Assert.NotEqual(false, kq!.Ton);
    }

    [Theory]
    [InlineData("429")]
    [InlineData("403")]
    [InlineData("captcha")]
    [InlineData("dang-nhap")]
    [InlineData("chan-bot")]
    [InlineData("khac-shop")]
    public void PhanTichKiem_GoiLoiChan_GiuLoai(string loai)
    {
        var kq = DongBoSanPham.PhanTichKiem($"{{\"ok\":false,\"loai\":\"{loai}\",\"error\":\"x\"}}");
        Assert.False(kq.Ok);
        Assert.Equal(loai, kq.Loai);
        Assert.Null(kq.Ton);
    }

    [Fact]
    public void LaLoiTatVongNgay_NamLoai_VaLaLoiLapThiTatVong_HaiLoai_T8()
    {
        // Vòng sửa 2, T8. Tắt NGAY: 429, 403, captcha, dang-nhap, chan-bot. Lỗi riêng shop, lặp ở hai shop liền nhau mới tắt: khac, qua-gio.
        // KHÔNG tắt: mat-tab, ngoai-seller, doc-thieu, khac-shop.
        var tatNgay = new[] { "429", "403", "captcha", "dang-nhap", "chan-bot" };
        var lap = new[] { "khac", "qua-gio" };
        var khongTat = new[] { "mat-tab", "ngoai-seller", "doc-thieu", "khac-shop", "con-tro" };
        foreach (var l in tatNgay) { Assert.True(DongBoSanPham.LaLoiTatVongNgay(l), l); Assert.False(DongBoSanPham.LaLoiLapThiTatVong(l), l); }
        foreach (var l in lap) { Assert.False(DongBoSanPham.LaLoiTatVongNgay(l), l); Assert.True(DongBoSanPham.LaLoiLapThiTatVong(l), l); }
        foreach (var l in khongTat) { Assert.False(DongBoSanPham.LaLoiTatVongNgay(l), l); Assert.False(DongBoSanPham.LaLoiLapThiTatVong(l), l); }
        // Ba danh sách phủ KÍN CacLoaiLoi — thêm một loại mới mà quên xếp nhóm là test này đỏ.
        Assert.Equal(DongBoSanPham.CacLoaiLoi.OrderBy(x => x), tatNgay.Concat(lap).Concat(khongTat).OrderBy(x => x));
        Assert.False(DongBoSanPham.LaLoiTatVongNgay(null));
        Assert.False(DongBoSanPham.LaLoiLapThiTatVong(null));
    }

    /// <summary>Danh sách mã lỗi hai phía phải là MỘT: JS sinh <c>loai</c>, C# lọc theo nó — lệch là loại lạ bị xếp "khac" mà không ai biết.</summary>
    [Fact]
    public void CacLoaiLoi_KhopBanExtension()
    {
        var js = File.ReadAllText(Path.Combine(GocRepo(), "extensions", "shopee-orders", "flow-product-sync.js"));
        var m = Regex.Match(js, @"LOAI_LOI_DONG_BO\s*=\s*Object\.freeze\(\[(?<ds>[^\]]+)\]\)", RegexOptions.Singleline);
        Assert.True(m.Success, "không thấy LOAI_LOI_DONG_BO trong flow-product-sync.js");
        var jsLoai = Regex.Matches(m.Groups["ds"].Value, "\"([^\"]+)\"").Select(x => x.Groups[1].Value).OrderBy(x => x).ToArray();
        Assert.Equal(DongBoSanPham.CacLoaiLoi.OrderBy(x => x).ToArray(), jsLoai);
    }

    // ═════════════════════════ 2. Chia phần + ảnh chụp rỗng ═════════════════════════

    private static List<SanPhamAnhChup> Sp(int n) =>
        Enumerable.Range(1, n).Select(i => new SanPhamAnhChup(i, "x", null, "live", null, null, null, null, null, null, null)).ToList();

    [Theory]
    [InlineData(0, new[] { 0 })]                  // shop 0 SP vẫn có MỘT phần (phần cuối rỗng)
    [InlineData(1, new[] { 1 })]
    [InlineData(2000, new[] { 2000 })]
    [InlineData(2001, new[] { 2000, 1 })]
    [InlineData(4500, new[] { 2000, 2000, 500 })]
    public void ChiaPhanDayHub_CoTran2000_VaLuonCoItNhatMotPhan(int n, int[] mong)
        => Assert.Equal(mong, DongBoSanPham.ChiaPhanDayHub(Sp(n)).Select(p => p.Count).ToArray());

    [Fact]
    public void ChiaPhanDayHub_KhongMatVaKhongTrungSp()
    {
        var phan = DongBoSanPham.ChiaPhanDayHub(Sp(4321), 1000);
        Assert.Equal(Enumerable.Range(1, 4321).Select(i => (long)i), phan.SelectMany(p => p).Select(s => s.ItemId));
    }

    // ───────── S3: chốt chống ảnh chụp hỏng, xét riêng SP ĐANG BÁN theo số live Hub đang giữ ─────────

    [Theory]
    [InlineData(0, 120L, true)]      // ảnh live = 0 mà Hub giữ 120 ⇒ từ chối
    [InlineData(0, 1L, true)]        // Hub giữ live ≥ 1 mà ảnh live = 0 ⇒ từ chối (kể cả chỉ 1)
    [InlineData(0, 0L, false)]       // Hub cũng 0 ⇒ shop rỗng thật
    [InlineData(1, 1L, false)]
    [InlineData(4, 9L, false)]       // Hub giữ < 10 ⇒ chỉ luật "0" áp, tụt còn 4/9 vẫn được
    [InlineData(49, 100L, true)]     // Hub giữ ≥ 10 mà ảnh live < 50% ⇒ từ chối
    [InlineData(50, 100L, false)]    // đúng 50% ⇒ được
    [InlineData(4, 10L, true)]       // 4/10 < 50%
    [InlineData(5, 10L, false)]      // 5/10 = 50%
    [InlineData(2000, 2000L, false)]
    [InlineData(1000, 2000L, false)]
    [InlineData(999, 2000L, true)]
    public void LyDoTuChoiTheoSoLive_MaTran(int liveAnh, long hub, bool tuChoi)
    {
        var lyDo = DongBoSanPham.LyDoTuChoiTheoSoLive(liveAnh, hub);
        Assert.Equal(tuChoi, lyDo is not null);
        if (tuChoi)
        {
            // Câu lỗi nói HAI con số và hướng dẫn.
            Assert.Contains(liveAnh.ToString(), lyDo);
            Assert.Contains(hub.ToString(), lyDo);
            Assert.Contains("Đồng bộ SP", lyDo);
            Assert.Contains("Product Man", lyDo);
        }
    }

    [Fact]
    public void LyDoTuChoiTheoSoLive_KhongBietSoTrenHub_KhongDay()
    {
        var lyDo = DongBoSanPham.LyDoTuChoiTheoSoLive(500, null);
        Assert.NotNull(lyDo);
        Assert.Contains("không đẩy", lyDo);
    }

    /// <summary>Đúng ca phản biện dựng được: live 0 + nháp 1 vẫn chốt và Hub đánh mất 2000 SP — luật cũ chỉ bắt "tổng 0 SP".</summary>
    [Fact]
    public void LyDoTuChoiTheoSoLive_AnhCoNhapNhungLiveBang0_VanTuChoi_VaNhapKhongDuocXet()
    {
        var anh = new[] { new SanPhamAnhChup(1, "n", "s", "draft", 1, 1, 1, null, null, null, null) };
        var liveAnh = anh.Count(i => i.Status == "live");
        Assert.NotNull(DongBoSanPham.LyDoTuChoiTheoSoLive(liveAnh, 2000));
        // Hub giữ 0 live mà ảnh chỉ có nháp (shop mới đăng nháp) ⇒ được: số nháp KHÔNG bao giờ bị đem ra so.
        Assert.Null(DongBoSanPham.LyDoTuChoiTheoSoLive(liveAnh, 0));
    }

    // ───────── H4: PhanTich không ném với chuỗi hỏng ─────────

    [Theory]
    [InlineData("\"abc\"", false)]
    [InlineData("\"\\ud83d\\ude00\"", false)]            // cặp đủ đôi
    [InlineData("\"\\ud83d\"", true)]                      // cao đứng một mình
    [InlineData("\"\\ud83dx\"", true)]                     // cao + ký tự thường
    [InlineData("\"\\ude00\"", true)]                      // thấp đứng một mình
    [InlineData("\"\\\\ud83d\"", false)]                   // dấu gạch chéo bị escape: chỉ là chữ \ud83d, không phải surrogate
    [InlineData("\"\\ud83d\\ud83d\"", true)]               // cao rồi cao
    [InlineData("\"\\u00e0\"", false)]
    public void CoSurrogateLe_Ma_T1(string tho, bool le) => Assert.Equal(le, DongBoSanPham.CoSurrogateLe(tho));

    // ───────── Pha 1: PhanTichShop ─────────

    [Fact]
    public void PhanTichShop_Ok_DocShopIdVaTen()
    {
        var r = DongBoSanPham.PhanTichShop("{\"ok\":true,\"shopId\":777,\"shopName\":\"Shop A\"}");
        Assert.True(r.Ok);
        Assert.Equal(777, r.ShopId);
        Assert.Equal("Shop A", r.ShopName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("rác")]
    [InlineData("[1]")]
    [InlineData("{\"ok\":true}")]
    [InlineData("{\"ok\":true,\"shopId\":0}")]
    [InlineData("{\"ok\":true,\"shopId\":\"7\"}")]
    public void PhanTichShop_RacHoacThieu_LaLoi_KhongNem(string? json)
    {
        var r = DongBoSanPham.PhanTichShop(json);
        Assert.False(r.Ok);
        Assert.Equal(DongBoSanPham.LoiKhac, r.Loai);
    }

    [Fact]
    public void PhanTichShop_GoiLoi_GiuLoai()
    {
        var r = DongBoSanPham.PhanTichShop("{\"ok\":false,\"loai\":\"chan-bot\",\"error\":\"x\"}");
        Assert.False(r.Ok);
        Assert.Equal("chan-bot", r.Loai);
        Assert.Equal("x", r.Loi);
        Assert.Equal("khac", DongBoSanPham.PhanTichShop("{\"ok\":false,\"loai\":\"la\"}").Loai);
    }

    // ═════════════════════════ 3. XacMinhShop ═════════════════════════

    private static DongShopTaiKhoan Dong(string login, string? ten = null, string? shopId = null, string? spShopId = null)
        => new(login, ten, shopId, spShopId);

    private static KetQuaXacMinhShop XM(long shopId, string? tenDoc, DongShopTaiKhoan shop, params DongShopTaiKhoan[] cacShop)
        => DongBoSanPham.XacMinhShop(shopId, tenDoc, shop, cacShop.Length == 0 ? new[] { shop } : cacShop);

    [Fact]
    public void XacMinh_TenBangShopLogin_BoQuaHoaThuongVaKhoangTrang_ThiDuoc()
    {
        var shop = Dong("alina99.store", "Alina Store");
        Assert.True(XM(1, "  ALINA99.Store ", shop).DuocPhep);
    }

    [Fact]
    public void XacMinh_TenBangShopNameDuyNhatTrongTaiKhoan_ThiDuoc()
    {
        var a = Dong("sub.a", "Cửa Hàng  Hoa");
        var b = Dong("sub.b", "Shop Khác");
        Assert.True(XM(1, "cửa hàng hoa", a, a, b).DuocPhep);
    }

    [Fact]
    public void XacMinh_TenBangShopNameNhungShopNameKhongDuyNhat_TuChoi()
    {
        var a = Dong("sub.a", "Shop Hoa");
        var b = Dong("sub.b", "shop  hoa");
        var kq = XM(1, "Shop Hoa", a, a, b);
        Assert.False(kq.DuocPhep, "hai shop cùng tên hiển thị ⇒ không biết là shop nào");
        Assert.NotNull(kq.Loi);
    }

    [Fact]
    public void XacMinh_TenKhongKhopCaHai_TuChoi_LoiNoiRoCaHaiBen()
    {
        var shop = Dong("sub.a", "Shop A");
        var kq = XM(123456, "Shop Của Người Khác", shop);
        Assert.False(kq.DuocPhep);
        Assert.Contains("123456", kq.Loi);
        Assert.Contains("Shop Của Người Khác", kq.Loi);
        Assert.Contains("sub.a", kq.Loi);
        Assert.Contains("Shop A", kq.Loi);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void XacMinh_KhongCoTenVaChuaCoSpShopId_TuChoi(string? ten)
        => Assert.False(XM(1, ten, Dong("sub.a", "Shop A")).DuocPhep);

    [Fact]
    public void XacMinh_ShopIdVaoThangKhacSnapshot_TuChoi()
    {
        var shop = Dong("vt.a", "Shop A", shopId: "555");
        var kq = XM(999, "vt.a", shop);   // tên khớp mà shop_id khác ⇒ vẫn TỪ CHỐI
        Assert.False(kq.DuocPhep);
        Assert.Contains("555", kq.Loi);
        Assert.Contains("999", kq.Loi);
    }

    [Fact]
    public void XacMinh_ShopIdVaoThangTrungSnapshot_KhongCanTen()
        => Assert.True(XM(555, "tên gì cũng được", Dong("vt.a", "Shop A", shopId: "555")).DuocPhep);

    [Fact]
    public void XacMinh_SpShopIdDaLuuKhacSnapshot_TuChoi()
    {
        var kq = XM(999, "sub.a", Dong("sub.a", "Shop A", spShopId: "111"));
        Assert.False(kq.DuocPhep);
        Assert.Contains("111", kq.Loi);
    }

    [Fact]
    public void XacMinh_SpShopIdDaLuuTrungSnapshot_KhongCanTenNua()
        => Assert.True(XM(111, "tên đã đổi", Dong("sub.a", "Shop A", spShopId: "111")).DuocPhep);

    [Fact]
    public void XacMinh_SnapshotShopIdDaLaCuaShopKhacCungTaiKhoan_TuChoi_DuTenKhop()
    {
        var a = Dong("sub.a", "Shop A");
        var b = Dong("sub.b", "Shop B", spShopId: "777");
        var kq = XM(777, "sub.a", a, a, b);
        Assert.False(kq.DuocPhep);
        Assert.Contains("sub.b", kq.Loi);
    }

    [Fact]
    public void XacMinh_SnapshotShopIdTrungShopIdVaoThangCuaDongKhac_CungTuChoi()
    {
        var a = Dong("sub.a", "Shop A");
        var b = Dong("sub.b", "Shop B", shopId: "777");
        Assert.False(XM(777, "sub.a", a, a, b).DuocPhep);
    }

    [Fact]
    public void XacMinh_ChinhDongNayCoSpShopIdTrung_KhongBiTinhLaShopKhac()
    {
        var a = Dong("sub.a", "Shop A", spShopId: "777");
        Assert.True(XM(777, "bất kỳ", a, a, Dong("sub.b", "Shop B")).DuocPhep);
    }

    // ───────── S1: TenKhop quyết định có được TỰ GHÉP không (đẩy thì shop_id trùng là đủ) ─────────

    [Fact]
    public void XacMinh_VaoThangShopIdTrungNhungTenKhongKhop_DuocDay_NhungKhongTenKhop()
    {
        var kq = XM(111, "Shop NHẦM", Dong("tk@mail.com", "Shop NHẦM", shopId: "111"));
        Assert.True(kq.DuocPhep);
        Assert.False(kq.TenKhop, "tên shop_info ≠ tên đăng nhập (email) ⇒ KHÔNG được tự ghép dù shop_id trùng");
    }

    [Fact]
    public void XacMinh_VaoThangShopIdTrungVaTenBangShopLogin_TenKhop()
        => Assert.True(XM(111, " TK@Mail.com ", Dong("tk@mail.com", "Shop X", shopId: "111")).TenKhop);

    [Fact]
    public void XacMinh_SpShopIdTrungNhungTenKhongKhop_DuocDay_KhongTenKhop()
    {
        var kq = XM(111, "tên đã đổi", Dong("sub.a", "Shop A", spShopId: "111"));
        Assert.True(kq.DuocPhep);
        Assert.False(kq.TenKhop);
    }

    [Fact]
    public void XacMinh_TenBangShopNameDuyNhat_TenKhop_KhongDuyNhat_KhongKhop()
    {
        var a = Dong("sub.a", "Shop Hoa");
        Assert.True(XM(1, "shop hoa", a, a, Dong("sub.b", "Khác")).TenKhop);
        Assert.False(XM(1, "shop hoa", a, a, Dong("sub.b", "SHOP HOA")).TenKhop);
    }

    [Fact]
    public void XacMinh_TuChoi_ThiTenKhopFalse()
        => Assert.False(XM(999, "sub.a", Dong("sub.a", "A", spShopId: "111")).TenKhop);

    [Theory]
    [InlineData("  Shop   Hoa ", "shop hoa")]
    [InlineData("ĐÀO", "đào")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void ChuanTen_BoHoaThuongKhoangTrangDauCuoiVaLap(string? vao, string ra)
        => Assert.Equal(ra, DongBoSanPham.ChuanTen(vao));

    // ═════════════════════════ 4. QuyetDinhTuGhep ═════════════════════════

    private static SellerShopTrenHub Sell(long id, long? ordersShopId = null, long soSp = 10) => new(id, "n", null, ordersShopId, soSp);

    private static ShopCheckDonTrenHub Ord(long id, string? username) => new(id, "tên " + id, username);

    [Fact]
    public void TuGhep_MotUngVienDungUsername_Ghep_BoQuaHoaThuong()
    {
        var q = DongBoSanPham.QuyetDinhTuGhep(10, false, " Sub.A ", new[] { Sell(10) }, new[] { Ord(1, "sub.a"), Ord(2, "sub.b") });
        Assert.Equal(KetQuaTuGhep.Ghep, q.Kq);
        Assert.Equal(1, q.OrdersShopId);
    }

    [Fact]
    public void TuGhep_SellerShopDaCoGhep_Thoi_KhongBaoGioGhiDe()
    {
        // Đã ghép với shop KHÁC (người dùng ghép tay) ⇒ tuyệt đối không đổi, dù có ứng viên đúng username.
        var q = DongBoSanPham.QuyetDinhTuGhep(10, false, "sub.a", new[] { Sell(10, ordersShopId: 99) }, new[] { Ord(1, "sub.a") });
        Assert.Equal(KetQuaTuGhep.DaCoGhep, q.Kq);
        Assert.Null(q.OrdersShopId);
    }

    [Fact]
    public void TuGhep_DaTuGhepMotLan_NguoiDungBoGhepThiKhongGhepLai()
    {
        var q = DongBoSanPham.QuyetDinhTuGhep(10, true, "sub.a", new[] { Sell(10) }, new[] { Ord(1, "sub.a") });
        Assert.Equal(KetQuaTuGhep.DaTuGhepTruocDo, q.Kq);
    }

    [Fact]
    public void TuGhep_KhongCoDongTrenHub_ChuaGhep_LanSauThuLai()
        => Assert.Equal(KetQuaTuGhep.ChuaCoDongTrenHub,
            DongBoSanPham.QuyetDinhTuGhep(10, false, "sub.a", new[] { Sell(10) }, new[] { Ord(1, "sub.khac"), Ord(2, null) }).Kq);

    [Fact]
    public void TuGhep_HaiUngVienTrungUsername_KhongDoan()
        => Assert.Equal(KetQuaTuGhep.NhieuUngVien,
            DongBoSanPham.QuyetDinhTuGhep(10, false, "sub.a", new[] { Sell(10) }, new[] { Ord(1, "sub.a"), Ord(2, "SUB.A") }).Kq);

    [Fact]
    public void TuGhep_UngVienDangDuocSellerShopKhacGhep_KhongGianh()
        => Assert.Equal(KetQuaTuGhep.UngVienDaCoNguoiGhep,
            DongBoSanPham.QuyetDinhTuGhep(10, false, "sub.a", new[] { Sell(10), Sell(20, ordersShopId: 1) }, new[] { Ord(1, "sub.a") }).Kq);

    [Fact]
    public void TuGhep_SellerShopKhacGhepUngVienKhac_VanGhepDuoc()
        => Assert.Equal(KetQuaTuGhep.Ghep,
            DongBoSanPham.QuyetDinhTuGhep(10, false, "sub.a", new[] { Sell(10), Sell(20, ordersShopId: 2) }, new[] { Ord(1, "sub.a"), Ord(2, "sub.b") }).Kq);

    [Fact]
    public void TuGhep_HubKhongLietKeSellerShopNay_Thoi()
        => Assert.Equal(KetQuaTuGhep.KhongThaySellerShop,
            DongBoSanPham.QuyetDinhTuGhep(10, false, "sub.a", new[] { Sell(11) }, new[] { Ord(1, "sub.a") }).Kq);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void TuGhep_ShopLoginRong_KhongBaoGioKhopUsernameRong(string login)
        => Assert.Equal(KetQuaTuGhep.ChuaCoDongTrenHub,
            DongBoSanPham.QuyetDinhTuGhep(10, false, login, new[] { Sell(10) }, new[] { Ord(1, ""), Ord(2, null) }).Kq);

    [Fact]
    public void TuGhep_DanhSachNull_KhongNem()
        => Assert.Equal(KetQuaTuGhep.KhongThaySellerShop, DongBoSanPham.QuyetDinhTuGhep(10, false, "a", null, null).Kq);

    internal static string GocRepoChoTest() => GocRepo();

    private static string GocRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeSuite.sln")))
        {
            d = d.Parent;
        }

        Assert.NotNull(d);
        return d!.FullName;
    }

    [Fact]
    public void U4_LaLoiGiuNguyenDem_BaLoai_VaBonNhomPhuKinCacLoaiLoi()
    {
        var tatNgay = new[] { "429", "403", "captcha", "dang-nhap", "chan-bot" };
        var lap = new[] { "khac", "qua-gio" };
        var giu = new[] { "mat-tab", "ngoai-seller", "doc-thieu" };
        foreach (var l in giu) { Assert.True(DongBoSanPham.LaLoiGiuNguyenDem(l), l); Assert.False(DongBoSanPham.LaLoiLapThiTatVong(l), l); Assert.False(DongBoSanPham.LaLoiTatVongNgay(l), l); }
        foreach (var l in tatNgay.Concat(lap).Append("khac-shop").Append("con-tro")) { Assert.False(DongBoSanPham.LaLoiGiuNguyenDem(l), l); }
        Assert.False(DongBoSanPham.LaLoiGiuNguyenDem(null));
        Assert.Equal(DongBoSanPham.CacLoaiLoi.OrderBy(x => x), tatNgay.Concat(lap).Concat(giu).Append("khac-shop").Append("con-tro").OrderBy(x => x));
    }
}
