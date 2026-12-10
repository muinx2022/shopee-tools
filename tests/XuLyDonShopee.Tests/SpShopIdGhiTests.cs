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
}
