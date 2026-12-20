using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Import;

namespace Shopee.Upload.Tests;

/// <summary>
/// Nhịp nền 5 phút (<c>TickDongBoNenAsync</c>) KHÔNG được đọc lại / dựng lại lưới SP của shop đang xem khi dữ liệu Hub của shop đó không đổi
/// (người dùng báo: "danh sách SP bên phải tự dưng reload"). Dữ liệu đổi (lần đồng bộ mới) thì đọc lại nhưng giữ trang / tab / bộ lọc. "Làm mới" tay luôn đọc lại.
/// </summary>
public sealed class NhipNenKhongNapLaiSpTests : IDisposable
{
    private readonly string _dir = Path.Combine(@"D:\Projects\_tmp_pm_tests", "nhipnen-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 3, 0, 0, TimeSpan.Zero);

    public NhipNenKhongNapLaiSpTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SellerShopInfo Shop(long id, string name, DateTimeOffset sync, long live = 5) =>
        new(id, name, null, sync, ["live"], new() { ["live"] = live }, 0, 0, null);

    private static SellerShopProduct P(long id) =>
        new(id, "SP " + id, "SKU" + id, "live", 100000, 100000, 5, null, null, T0, null);

    private (MainViewModel Vm, FakeHub Hub) Setup()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        var hub = new FakeHub();
        hub.Shops.Add(Shop(7, "Shop Bảy", T0));
        hub.Shops.Add(Shop(8, "Shop Tám", T0));
        hub.Products[7] = [P(1), P(2), P(3)];
        hub.Products[8] = [P(21)];
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, now: () => T0,
            delay: (_, _) => Task.CompletedTask, autoThemShopCheckDon: true);
        vm.SelectedHubShop = vm.HubShops.Single(h => h.ShopId == 7);
        Assert.Equal([7L], hub.ProductCalls);                     // lần chọn shop: đọc đúng một lần
        return (vm, hub);
    }

    [Fact]
    public async Task Tick_ShopDangXemKhongDoi_KhongDocLaiSp_GiuDongShopHub_VaTrangThai()
    {
        var (vm, hub) = Setup();
        var truoc = vm.SelectedHubShop;
        vm.ShopeeNameFilter = "SP";                                // bộ lọc của người dùng
        var dong = vm.ShopeeProducts.ToList();

        await vm.TickDongBoNenAsync();

        Assert.Equal([7L], hub.ProductCalls);                      // không đọc SP lần nữa
        Assert.Same(truoc, vm.SelectedHubShop);
        Assert.Same(truoc, vm.HubShops.Single(h => h.ShopId == 7));
        Assert.Equal("SP", vm.ShopeeNameFilter);
        Assert.Equal(dong, vm.ShopeeProducts.ToList());            // lưới giữ nguyên từng dòng (không dựng lại)
        Assert.True(hub.ListShopsCalls >= 2);                      // danh sách shop vẫn được đọc lại ở nhịp nền
    }

    [Fact]
    public async Task Tick_ShopKhacDoi_ShopDangXemKhongDoi_VanKhongDocLaiSp()
    {
        var (vm, hub) = Setup();
        hub.Shops[1] = Shop(8, "Shop Tám", T0.AddHours(1), live: 9);

        await vm.TickDongBoNenAsync();

        Assert.Equal([7L], hub.ProductCalls);
        Assert.Equal(T0.AddHours(1), vm.HubShops.Single(h => h.ShopId == 8).Info.LastSyncAt);   // danh sách shop vẫn cập nhật
    }

    [Fact]
    public async Task Tick_LanDongBoCuoiDoi_DocLaiSp_GiuBoLoc()
    {
        var (vm, hub) = Setup();
        var truoc = vm.SelectedHubShop;
        vm.ShopeeNameFilter = "SP";
        hub.Shops[0] = Shop(7, "Shop Bảy", T0.AddMinutes(30));
        hub.Products[7] = [P(1), P(2), P(3), P(4)];

        await vm.TickDongBoNenAsync();

        Assert.Equal([7L, 7L], hub.ProductCalls);                  // đọc lại đúng một lần
        Assert.NotSame(truoc, vm.SelectedHubShop);                 // dòng shop Hub mới
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.Equal("SP", vm.ShopeeNameFilter);                   // không reset bộ lọc
        Assert.Equal([1L, 2, 3, 4], vm.ShopeeProducts.Select(r => r.ItemId));
    }

    [Fact]
    public async Task Tick_SoDemDoi_DocLaiSp()
    {
        var (vm, hub) = Setup();
        hub.Shops[0] = Shop(7, "Shop Bảy", T0, live: 6);

        await vm.TickDongBoNenAsync();

        Assert.Equal([7L, 7L], hub.ProductCalls);
    }

    [Fact]
    public async Task LamMoiTay_LuonDocLaiSp_DuHubKhongDoi()
    {
        var (vm, hub) = Setup();

        await vm.RefreshSyncScreenAsync();                          // nút "Làm mới"
        Assert.Equal(2, hub.ProductCalls.Count(id => id == 7));

        await vm.RefreshShopeeShopsAsync();                         // làm mới danh sách tay: dựng dòng mới ⇒ đọc lại như trước
        Assert.Equal(3, hub.ProductCalls.Count(id => id == 7));
    }
}
