using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>S1 — tìm tài khoản check đơn giữ shop <c>sellerShopId</c></b> (hàm thuần): ba bậc (a) shop_id · (b) sp_shop_id · (c) shop_login = ordersUsername, dừng ở bậc đầu tiên có
/// kết quả; một bậc ra hơn một TÀI KHOẢN → ambiguous; bậc (c) mà dòng đã mang id KHÁC → không nhận (wrong-shop). Mở nhầm shop là hỏng nặng nhất nên từng nhánh "từ chối" có test riêng.
/// </summary>
public class MoShopTimTaiKhoanTests
{
    private const long Id = 123;

    private static ShopTaiKhoanMoShop D(long acc, string ten, KieuDangNhap kieu, string login, string? shopId = null, string? spShopId = null)
        => new(acc, ten, kieu, login, shopId, spShopId);

    private static KetQuaTimTaiKhoan Tim(string? username, params ShopTaiKhoanMoShop[] ds) => TimTaiKhoanMoShop.Tim(Id, username, ds);

    [Fact]
    public void BacA_ShopId_Khop_TrucTiep()
    {
        var kq = Tim(null, D(1, "shop.rieng", KieuDangNhap.VaoThang, "shop.rieng", shopId: "123"), D(2, "sub.x", KieuDangNhap.Subaccount, "x1"));
        Assert.Equal("ok", kq.Code);
        Assert.Equal(1, kq.AccountId);
        Assert.Equal("shop.rieng", kq.Account);
        Assert.Equal("truc-tiep", kq.Entry);
        Assert.Equal("shop.rieng", kq.ShopLogin);
    }

    [Fact]
    public void BacB_SpShopId_Khop_Subacc_KhiBacAKhongCo()
    {
        var kq = Tim("khong.lien.quan", D(7, "sub.a", KieuDangNhap.Subaccount, "login.shop", spShopId: "123"));
        Assert.Equal("ok", kq.Code);
        Assert.Equal(7, kq.AccountId);
        Assert.Equal("subacc", kq.Entry);
        Assert.Equal("login.shop", kq.ShopLogin);   // nhãn dùng cho đường lui theo login ở S3
    }

    [Fact]
    public void ThuTuBac_ADungTruocB_BDungTruocC()
    {
        // a thắng b và c
        var kq = Tim("nhan.c",
            D(1, "A", KieuDangNhap.VaoThang, "a", shopId: "123"),
            D(2, "B", KieuDangNhap.Subaccount, "b", spShopId: "123"),
            D(3, "C", KieuDangNhap.Subaccount, "nhan.c"));
        Assert.Equal(1, kq.AccountId);

        // không có a: b thắng c
        kq = Tim("nhan.c",
            D(2, "B", KieuDangNhap.Subaccount, "b", spShopId: "123"),
            D(3, "C", KieuDangNhap.Subaccount, "nhan.c"));
        Assert.Equal(2, kq.AccountId);
    }

    [Fact]
    public void BacA_HaiTaiKhoan_Ambiguous_DungKhiBacBChiCoMotCai()
    {
        var kq = Tim(null,
            D(1, "A", KieuDangNhap.VaoThang, "a", shopId: "123"),
            D(2, "B", KieuDangNhap.VaoThang, "b", shopId: "123"),
            D(3, "C", KieuDangNhap.Subaccount, "c", spShopId: "123"));
        Assert.Equal("ambiguous", kq.Code);
        Assert.Null(kq.AccountId);
        Assert.Contains("A", kq.Message); Assert.Contains("B", kq.Message);
    }

    [Fact]
    public void BacB_HaiTaiKhoan_Ambiguous()
    {
        var kq = Tim("nhan.c",
            D(1, "A", KieuDangNhap.Subaccount, "a", spShopId: "123"),
            D(2, "B", KieuDangNhap.Subaccount, "b", spShopId: "123"),
            D(3, "C", KieuDangNhap.Subaccount, "nhan.c"));
        Assert.Equal("ambiguous", kq.Code);
    }

    [Fact]
    public void BacC_HaiTaiKhoanCungNhan_Ambiguous()
    {
        var kq = Tim("Trung.Ten",
            D(1, "A", KieuDangNhap.Subaccount, "trung.ten"),
            D(2, "B", KieuDangNhap.Subaccount, "TRUNG.TEN"));
        Assert.Equal("ambiguous", kq.Code);
    }

    [Fact]
    public void BacC_BoHoaThuong_NhungKhongKhopMotPhan()
    {
        Assert.Equal("ok", Tim("SUB.A", D(1, "A", KieuDangNhap.Subaccount, "sub.a")).Code);
        Assert.Equal("ok", Tim("  sub.a  ", D(1, "A", KieuDangNhap.Subaccount, "sub.a")).Code);          // cắt khoảng trắng đầu/cuối
        Assert.Equal("not-found", Tim("sub", D(1, "A", KieuDangNhap.Subaccount, "sub.a")).Code);          // Ordinal, KHÔNG chứa
        Assert.Equal("not-found", Tim("sub.a.2", D(1, "A", KieuDangNhap.Subaccount, "sub.a")).Code);
    }

    [Fact]
    public void BacC_DongDaMangShopIdKhac_KhongNhan_WrongShop()
    {
        var kq = Tim("sub.a", D(1, "A", KieuDangNhap.Subaccount, "sub.a", shopId: "999"));
        Assert.Equal("wrong-shop", kq.Code);
        Assert.Null(kq.AccountId);
        Assert.Contains("999", kq.Message);
        Assert.Contains("123", kq.Message);
    }

    [Fact]
    public void BacC_DongDaMangSpShopIdKhac_KhongNhan_WrongShop()
    {
        var kq = Tim("sub.a", D(1, "A", KieuDangNhap.Subaccount, "sub.a", spShopId: "555"));
        Assert.Equal("wrong-shop", kq.Code);
        Assert.Contains("555", kq.Message);
    }

    [Fact]
    public void BacC_DongXungDotBiLoai_NhungConDongSachThiDungDongSach()
    {
        var kq = Tim("sub.a",
            D(1, "A", KieuDangNhap.Subaccount, "sub.a", shopId: "999"),     // ghép sai → loại
            D(2, "B", KieuDangNhap.Subaccount, "sub.a"));                   // sạch
        Assert.Equal("ok", kq.Code);
        Assert.Equal(2, kq.AccountId);
    }

    [Fact]
    public void BacC_DongCungIdDaDuocBacATraRoi_KhongBaoGioToiBacC()
    {
        // dòng có shop_id = 123 khớp ở bậc (a) nên (c) không bao giờ được xét — kể cả khi tên khác
        var kq = Tim("ten.khac", D(1, "A", KieuDangNhap.VaoThang, "a", shopId: "123"));
        Assert.Equal("ok", kq.Code);
        Assert.Equal("truc-tiep", kq.Entry);
    }

    [Fact]
    public void KhongCoBacNao_NotFound_KemCauHuongDan()
    {
        var kq = Tim("khong.ai", D(1, "A", KieuDangNhap.Subaccount, "a", shopId: "1", spShopId: "2"));
        Assert.Equal("not-found", kq.Code);
        Assert.Equal(TimTaiKhoanMoShop.CauKhongThay, kq.Message);
        // X3: cách CHẮC (ghép trong Product Man) đứng TRƯỚC; check đơn một lần chỉ đủ với tài khoản VÀO THẲNG, tài khoản PHỤ cần đồng bộ SP một lần
        var iGhep = kq.Message.IndexOf("Dùng gợi ý / Ghép", StringComparison.Ordinal);
        var iCheck = kq.Message.IndexOf("chạy check đơn một lần", StringComparison.Ordinal);
        Assert.True(iGhep >= 0 && iCheck > iGhep, "phải nêu ghép shop trong Product Man TRƯỚC câu chạy check đơn");
        Assert.Contains("VÀO THẲNG", kq.Message);
        Assert.Contains("PHỤ", kq.Message);
        // Nút "Đồng bộ SP ngay" của check đơn đã bỏ (10/12/2026): câu hướng dẫn phải trỏ sang Product Man, không nhắc nút không còn.
        Assert.DoesNotContain("Đồng bộ SP ngay", kq.Message);
        Assert.Contains("Product Man → Tự động → Đồng bộ", kq.Message);
        Assert.Contains("\"Ghép\"", kq.Message);
        Assert.Contains("Đồng bộ một lần", kq.Message);
        Assert.Equal("not-found", Tim(null).Code);                                  // danh sách rỗng, không username
        Assert.Equal("not-found", Tim("   ", D(1, "A", KieuDangNhap.Subaccount, "   ")).Code);   // username trắng KHÔNG khớp login trắng
    }

    [Fact]
    public void MotTaiKhoanNhieuDongCungKhop_KhongPhaiAmbiguous()
    {
        // một tài khoản subacc có hai shop cùng sp_shop_id (dữ liệu lặp) vẫn là MỘT tài khoản
        var kq = Tim(null,
            D(5, "sub.a", KieuDangNhap.Subaccount, "shop1", spShopId: "123"),
            D(5, "sub.a", KieuDangNhap.Subaccount, "shop2", spShopId: "123"));
        Assert.Equal("ok", kq.Code);
        Assert.Equal(5, kq.AccountId);
    }

    [Fact]
    public void IdTrongDbCoKhoangTrang_VanKhop()
    {
        Assert.Equal("ok", Tim(null, D(1, "A", KieuDangNhap.VaoThang, "a", shopId: " 123 ")).Code);
        Assert.Equal("not-found", Tim(null, D(1, "A", KieuDangNhap.VaoThang, "a", shopId: "1234")).Code);   // so cả chuỗi, không phải tiền tố
    }

    [Fact]
    public void Entry_TheoKieuDangNhapCuaTaiKhoan()
    {
        Assert.Equal("truc-tiep", Tim(null, D(1, "A", KieuDangNhap.VaoThang, "a", spShopId: "123")).Entry);
        Assert.Equal("subacc", Tim(null, D(1, "A", KieuDangNhap.Subaccount, "a", shopId: "123")).Entry);
    }
}
