using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>Chỗ ghi duy nhất của <c>account_shops.sp_shop_id</c> sau khi bỏ đồng bộ SP khỏi check đơn: <see cref="ResultsRepository.GhiSpShopId"/> — chỉ cập nhật dòng có sẵn, không bao giờ ghi đè bằng rỗng.</summary>
public class SpShopIdGhiTests
{
    private static string? DocSpShopId(ResultsRepository r, long id, string login)
        => r.LayShopChoMoShop().FirstOrDefault(s => s.AccountId == id && s.ShopLogin == login)?.SpShopId;

    [Fact]
    public void Ghi_DongCoSan_LuuSpShopId_VaTenShopInfo()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var accounts = new AccountRepository(db);
        var results = new ResultsRepository(db);
        var id = accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        results.UpsertShops(id, [new ShopListItem("", "Shop Một", "shop.mot")], ghiShopId: false);

        Assert.True(results.GhiSpShopId(id, "shop.mot", "5551", "Shop Một"));

        Assert.Equal("5551", DocSpShopId(results, id, "shop.mot"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Ghi_IdRong_KhongGhiDe_GiuGiaTriCu(string rong)
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var accounts = new AccountRepository(db);
        var results = new ResultsRepository(db);
        var id = accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        results.UpsertShops(id, [new ShopListItem("", "Shop Một", "shop.mot")], ghiShopId: false);
        results.GhiSpShopId(id, "shop.mot", "5551");

        Assert.False(results.GhiSpShopId(id, "shop.mot", rong));
        Assert.False(results.GhiSpShopId(id, "", "999"));

        Assert.Equal("5551", DocSpShopId(results, id, "shop.mot"));
    }

    [Fact]
    public void Ghi_ShopChuaCoTrongBang_KhongTaoDongMoi()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var accounts = new AccountRepository(db);
        var results = new ResultsRepository(db);
        var id = accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });

        results.GhiSpShopId(id, "shop.la", "777");

        Assert.Null(DocSpShopId(results, id, "shop.la"));
    }

    // ═════════ Luật an toàn của XacMinhShop cũ (phản biện 10/12/2026) ═════════

    private static DongShopTaiKhoan D(string login, string? ten, string? shopId = null, string? sp = null) => new(login, ten, shopId, sp);

    [Fact]
    public void Quyet_DongSach_ChoGhi_KhongKemTen()
    {
        var (ghi, ly) = ResultsRepository.QuyetDinhGhiSpShopId([D("a", "A"), D("b", "B")], "a", "100", khopTheoTenThoi: false);
        Assert.True(ghi); Assert.Null(ly);
    }

    [Fact]
    public void Quyet_a_DaCoSpShopIdKhac_TuChoi_CungIdThiCho()
    {
        var (ghi, ly) = ResultsRepository.QuyetDinhGhiSpShopId([D("a", "A", sp: "999")], "a", "100", false);
        Assert.False(ghi);
        Assert.Contains("999", ly); Assert.Contains("100", ly);
        Assert.True(ResultsRepository.QuyetDinhGhiSpShopId([D("a", "A", sp: "100")], "a", "100", false).Ghi);   // ghi lại cùng giá trị: ổn
    }

    [Fact]
    public void Quyet_a_ShopIdVaoThangKhac_TuChoi()
    {
        Assert.False(ResultsRepository.QuyetDinhGhiSpShopId([D("a", "A", shopId: "555")], "a", "100", false).Ghi);
        Assert.True(ResultsRepository.QuyetDinhGhiSpShopId([D("a", "A", shopId: "100")], "a", "100", true).Ghi);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Quyet_b_IdDaLaCuaDongKhacCungTaiKhoan_TuChoi(bool laSpShopId)
    {
        var khac = laSpShopId ? D("b", "B", sp: "100") : D("b", "B", shopId: "100");
        var (ghi, ly) = ResultsRepository.QuyetDinhGhiSpShopId([D("a", "A"), khac], "a", "100", false);
        Assert.False(ghi);
        Assert.Contains("\"b\"", ly);
    }

    [Fact]
    public void Quyet_c_KhopChiTheoTen_TenKhongDuyNhat_TuChoi_DuyNhatThiCho()
    {
        var trung = new[] { D("a", "Shop Chung"), D("b", " shop  chung ") };
        Assert.False(ResultsRepository.QuyetDinhGhiSpShopId(trung, "a", "100", khopTheoTenThoi: true).Ghi);
        // cùng tình huống nhưng bằng chứng là shop_id (không chỉ tên) ⇒ vẫn ghi được
        Assert.True(ResultsRepository.QuyetDinhGhiSpShopId(trung, "a", "100", khopTheoTenThoi: false).Ghi);
        // tên duy nhất ⇒ cho
        Assert.True(ResultsRepository.QuyetDinhGhiSpShopId([D("a", "Shop A"), D("b", "Shop B")], "a", "100", true).Ghi);
        // tên rỗng ⇒ không có gì để tin
        Assert.False(ResultsRepository.QuyetDinhGhiSpShopId([D("a", null), D("b", "B")], "a", "100", true).Ghi);
        // tên trùng nhưng bằng tên đăng nhập shop ⇒ đủ chắc (như bản cũ)
        Assert.True(ResultsRepository.QuyetDinhGhiSpShopId([D("shop.a", "Shop.A"), D("b", "Shop.A")], "shop.a", "100", true).Ghi);
    }

    [Fact]
    public void Quyet_DongKhongTonTai_KhongGhi()
        => Assert.False(ResultsRepository.QuyetDinhGhiSpShopId([D("a", "A")], "khong.co", "100", false).Ghi);

    [Fact]
    public void Ghi_DB_KhongGhiDeIdKhac_VaKhongGhiIdCuaDongKhac_VaLyDoTraRa()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var accounts = new AccountRepository(db);
        var results = new ResultsRepository(db);
        var id = accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        results.UpsertShops(id, [new ShopListItem("", "Shop Một", "shop.mot"), new ShopListItem("", "Shop Hai", "shop.hai")], ghiShopId: false);

        Assert.True(results.GhiSpShopId(id, "shop.mot", "5551", "Shop Một"));
        // (a) đè bằng id khác
        Assert.False(results.GhiSpShopId(id, "shop.mot", "6662", null, false, out var ly1));
        Assert.NotNull(ly1);
        Assert.Equal("5551", DocSpShopId(results, id, "shop.mot"));
        // (b) id của shop.mot ghi cho shop.hai
        Assert.False(results.GhiSpShopId(id, "shop.hai", "5551", null, false, out var ly2));
        Assert.Contains("shop.mot", ly2);
        Assert.Null(DocSpShopId(results, id, "shop.hai"));
        // id hợp lệ cho shop.hai vẫn ghi được
        Assert.True(results.GhiSpShopId(id, "shop.hai", "7773", "Shop Hai", false, out var ly3));
        Assert.Null(ly3);
        Assert.Equal("7773", DocSpShopId(results, id, "shop.hai"));
    }

    [Fact]
    public void Ghi_DB_KhopChiTheoTen_TenTrung_KhongGhi()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var accounts = new AccountRepository(db);
        var results = new ResultsRepository(db);
        var id = accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        results.UpsertShops(id, [new ShopListItem("", "Cửa Hàng", "x.1"), new ShopListItem("", "cửa hàng", "x.2")], ghiShopId: false);

        Assert.False(results.GhiSpShopId(id, "x.1", "42", "Cửa Hàng", khopTheoTenThoi: true));
        Assert.Null(DocSpShopId(results, id, "x.1"));
        Assert.True(results.GhiSpShopId(id, "x.1", "42", "Cửa Hàng", khopTheoTenThoi: false));   // có bằng chứng shop_id ⇒ ghi
    }
}
