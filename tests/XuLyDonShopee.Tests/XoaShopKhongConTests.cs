using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Kiểm chứng luồng XOÁ SHOP KHÔNG CÒN TRONG TÀI KHOẢN khi check đơn / đọc danh sách shop:
/// <list type="bullet">
/// <item>Quét đủ danh sách (<c>complete: true</c> / mặc định) → xoá mọi shop cũ không còn trên Shopee khỏi
/// <c>account_shops</c>, lưới tab "Shops" cập nhật ngay và ghi nhật ký rõ số shop đã xoá.</item>
/// <item>Quét thiếu trang (<c>complete: false</c>) → GIỮ nguyên shop đã lưu, ghi nhật ký giải thích.</item>
/// <item>Mốc <c>last_checked_shop_login</c> trỏ vào shop vừa bị xoá → không đánh tick oan toàn bộ shop còn lại.</item>
/// </list>
/// </summary>
public class XoaShopKhongConTests
{
    [Fact]
    public void GhiDanhSachShopDocDuoc_DayDu_XoaShopCu_CapNhatLuoiVaGhiLog()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var id = services.Accounts.Insert(new Account { Email = "sub@test.com", Password = "p" });

        // Ban đầu tài khoản có 69 shop.
        var banDau = Enumerable.Range(1, 69)
            .Select(i => new ShopListItem(i.ToString(), $"Shop {i}", $"shop{i}.vn"))
            .ToList();
        services.Results.UpsertShops(id, banDau);

        var vm = new AccountsViewModel(services);
        vm.SelectedRow = vm.Accounts.First(a => a.Id == id);
        Assert.Equal(69, vm.ResultRows.Count);

        // Sửa lại tài khoản chỉ còn 16 shop.
        var conLai = Enumerable.Range(1, 16)
            .Select(i => new ShopListItem(i.ToString(), $"Shop {i}", $"shop{i}.vn"))
            .ToList();
        var logs = new List<string>();
        services.GhiDanhSachShopDocDuoc(id, conLai, luotChayMoi: true, logs.Add, danhSachDayDu: true);

        Assert.Equal(16, services.Results.GetShops(id).Count);
        Assert.Equal(16, vm.ResultRows.Count);
        Assert.Contains(logs, m => m.Contains("Đã xoá 53 shop không còn trong tài khoản", StringComparison.Ordinal)
                                   && m.Contains("và 48 shop khác", StringComparison.Ordinal));
    }

    [Fact]
    public void GhiDanhSachShopDocDuoc_ChuaDuTrang_KhongXoaShopCuVaGhiLog()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var id = services.Accounts.Insert(new Account { Email = "sub@test.com", Password = "p" });

        services.Results.UpsertShops(id, new[]
        {
            new ShopListItem("1", "Shop 1", "s1"),
            new ShopListItem("2", "Shop 2", "s2"),
            new ShopListItem("3", "Shop 3", "s3"),
        });

        var logs = new List<string>();
        services.GhiDanhSachShopDocDuoc(id, new[] { new ShopListItem("1", "Shop 1", "s1") },
            luotChayMoi: true, logs.Add, danhSachDayDu: false);

        Assert.Equal(new[] { "s1", "s2", "s3" }, services.Results.GetShops(id).Select(s => s.ShopLogin));
        Assert.Contains(logs, m => m.Contains("chưa đủ trang", StringComparison.Ordinal));
    }

    [Fact]
    public void KhoiPhucShopDaCheck_ShopMocDaBiXoa_KhongDanhTickToanBoShopConLai()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var id = services.Accounts.Insert(new Account { Email = "sub@test.com", Password = "p" });

        services.Results.UpsertShops(id, new[]
        {
            new ShopListItem("1", "Shop 1", "shop1"),
            new ShopListItem("2", "Shop 2", "shop2"),
            new ShopListItem("3", "Shop 3", "shop3"),
        });
        // Lượt trước dừng ở shop3, nay shop3 bị xoá khỏi tài khoản.
        services.Accounts.SetLastCheckedShop(id, "shop3");

        var vm = new AccountsViewModel(services);
        vm.SelectedRow = vm.Accounts.First(a => a.Id == id);

        services.GhiDanhSachShopDocDuoc(id, new[]
        {
            new ShopListItem("1", "Shop 1", "shop1"),
            new ShopListItem("2", "Shop 2", "shop2"),
        }, luotChayMoi: true, danhSachDayDu: true);

        Assert.Equal(2, vm.ResultRows.Count);
        Assert.False(vm.ResultRows[0].DaKiemTra);
        Assert.False(vm.ResultRows[1].DaKiemTra);
    }

    [Fact]
    public async Task DocDanhSachShop_QuaCauNoi_TonTrongCoComplete()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var id = services.Accounts.Insert(new Account { Email = "sub@test.com", Password = "p" });

        services.Results.UpsertShops(id, new[]
        {
            new ShopListItem("1", "Shop 1", "s1"),
            new ShopListItem("2", "Shop 2", "s2"),
            new ShopListItem("3", "Shop 3", "s3"),
        });

        // 1) Extension báo complete: false → giữ nguyên cả 3 shop.
        var docThieu = OrdersBridgeSession.DocDanhSachShopAsync(
            rig.Channel,
            shops => services.GhiDanhSachShopDocDuoc(id, shops, luotChayMoi: true, danhSachDayDu: rig.Channel.ShopListComplete),
            CancellationToken.None);

        using (var lenh = await rig.NhanLenhAsync())
        {
            Assert.Equal("readShopList", lenh.RootElement.GetProperty("action").GetString());
        }
        await rig.GuiAsync(new
        {
            action = "pageData",
            kind = "shopList",
            data = """[{"rowKey":"1","name":"Shop 1","login":"s1"}]""",
            complete = false,
        });
        await docThieu;

        Assert.False(rig.Channel.ShopListComplete);
        Assert.Equal(3, services.Results.GetShops(id).Count);

        // 2) Extension báo complete: true → xoá s2, s3.
        var docDu = OrdersBridgeSession.DocDanhSachShopAsync(
            rig.Channel,
            shops => services.GhiDanhSachShopDocDuoc(id, shops, luotChayMoi: true, danhSachDayDu: rig.Channel.ShopListComplete),
            CancellationToken.None);

        using (var lenh = await rig.NhanLenhAsync())
        {
            Assert.Equal("readShopList", lenh.RootElement.GetProperty("action").GetString());
        }
        await rig.GuiAsync(new
        {
            action = "pageData",
            kind = "shopList",
            data = """[{"rowKey":"1","name":"Shop 1","login":"s1"}]""",
            complete = true,
        });
        await docDu;

        Assert.True(rig.Channel.ShopListComplete);
        Assert.Equal(new[] { "s1" }, services.Results.GetShops(id).Select(s => s.ShopLogin));

        // 3) Gói kiểu cũ KHÔNG có trường `complete` → mặc định coi là đầy đủ (tương thích ngược).
        services.Results.UpsertShops(id, new[]
        {
            new ShopListItem("1", "Shop 1", "s1"),
            new ShopListItem("2", "Shop 2", "s2"),
        });
        var docCu = OrdersBridgeSession.DocDanhSachShopAsync(
            rig.Channel,
            shops => services.GhiDanhSachShopDocDuoc(id, shops, luotChayMoi: true, danhSachDayDu: rig.Channel.ShopListComplete),
            CancellationToken.None);

        using (var lenh = await rig.NhanLenhAsync())
        {
            Assert.Equal("readShopList", lenh.RootElement.GetProperty("action").GetString());
        }
        await rig.GuiAsync(new
        {
            action = "pageData",
            kind = "shopList",
            data = """[{"rowKey":"1","name":"Shop 1","login":"s1"}]""",
        });
        await docCu;

        Assert.True(rig.Channel.ShopListComplete);
        Assert.Equal(new[] { "s1" }, services.Results.GetShops(id).Select(s => s.ShopLogin));
    }

    [Fact]
    public async Task GhiDanhSachShopDocDuoc_XepHangDoiPrune_QuenDaBao_ChiaLo200_VaGiuKhiLoi()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var id = services.Accounts.Insert(new Account { Email = "sub@test.com", Password = "p" });
        var banDau = Enumerable.Range(1, 206)
            .Select(i => new ShopListItem(i.ToString(), $"Shop {i}", $"s{i}"))
            .ToList();
        services.Results.UpsertShops(id, banDau);

        // Đánh dấu s206 đã báo danh trước đó.
        var baoCalls = new List<string>();
        services.BaoDanhShopLenHub = (_, nhan, _) => { baoCalls.Add(nhan); return Task.FromResult(KetQuaBaoDanhShop.Ok); };
        await services.BaoDanhShop.BaoAsync(id, new[] { new ShopListItem("206", "Shop 206", "s206") }, null);
        Assert.Equal(1, services.BaoDanhShop.SoDaBao);

        // Lượt mới chỉ còn s1 → 205 shop mất vào shop_prune_queue + QuenDaBao("s206").
        services.BaoDanhShopLenHub = null;
        services.GhiDanhSachShopDocDuoc(id, new[] { new ShopListItem("1", "Shop 1", "s1") }, luotChayMoi: true, danhSachDayDu: true);
        Assert.Equal(205, services.Results.GetPendingPruneShops().Count);
        Assert.Equal(0, services.BaoDanhShop.SoDaBao);

        // Khi s206 quay lại, BaoDanhShop phải báo danh lại s206.
        services.BaoDanhShopLenHub = (_, nhan, _) => { baoCalls.Add(nhan); return Task.FromResult(KetQuaBaoDanhShop.Ok); };
        await services.BaoDanhShop.BaoAsync(id, new[] { new ShopListItem("206", "Shop 206", "s206") }, null);
        Assert.Equal(new[] { "s206", "s206" }, baoCalls);

        // Lô 1 (200) thành công, lô 2 (5) thất bại → chỉ còn 5 mục chờ trong DB.
        var calls = new List<(string? Acc, int Count)>();
        services.XoaShopTrenHub = (acc, logins, _) =>
        {
            calls.Add((acc, logins.Count));
            return Task.FromResult(calls.Count == 1);
        };
        await services.FlushPruneShopQueueAsync();

        Assert.Equal(new (string? Acc, int Count)[] { ("sub@test.com", 200), ("sub@test.com", 5) }, calls);
        Assert.Equal(5, services.Results.GetPendingPruneShops().Count);

        // Lần sau thành công → hàng đợi rỗng.
        services.XoaShopTrenHub = (_, _, _) => Task.FromResult(true);
        await services.FlushPruneShopQueueAsync();
        Assert.Empty(services.Results.GetPendingPruneShops());
    }
}
