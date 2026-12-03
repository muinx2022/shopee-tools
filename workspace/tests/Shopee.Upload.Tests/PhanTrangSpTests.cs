using System.Globalization;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Import;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Phân trang + hai ô lọc Tên / SKU của lưới SP (màn "Đồng bộ Shopee") và luật "đã có" theo shop Shopee đã ghép.</summary>
public sealed class PhanTrangSpTests : IDisposable
{
    private readonly string _dir = Path.Combine(@"D:\Projects\_tmp_pm_tests", "pt-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);

    public PhanTrangSpTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ─────────────── hàm thuần ───────────────

    [Theory]
    [InlineData(0, 100, 1)]
    [InlineData(1, 100, 1)]
    [InlineData(100, 100, 1)]
    [InlineData(101, 100, 2)]
    [InlineData(120, 50, 3)]
    [InlineData(500, 200, 3)]
    [InlineData(250, 77, 3)]          // cỡ lạ → về 100
    public void SoTrang(int tong, int coTrang, int muon) => Assert.Equal(muon, PhanTrangSp.SoTrang(tong, coTrang));

    [Fact]
    public void KepTrangVaCat()
    {
        Assert.Equal(1, PhanTrangSp.KepTrang(0, 120, 100));
        Assert.Equal(1, PhanTrangSp.KepTrang(-5, 120, 100));
        Assert.Equal(2, PhanTrangSp.KepTrang(9, 120, 100));
        Assert.Equal(1, PhanTrangSp.KepTrang(3, 0, 100));
        var all = Enumerable.Range(1, 120).ToList();
        Assert.Equal(100, PhanTrangSp.Cat(all, 1, 100).Count);
        Assert.Equal(Enumerable.Range(101, 20), PhanTrangSp.Cat(all, 2, 100));
        Assert.Equal(Enumerable.Range(101, 20), PhanTrangSp.Cat(all, 99, 100));      // kẹp về trang cuối
        Assert.Empty(PhanTrangSp.Cat(new List<int>(), 1, 50));
    }

    [Fact]
    public void LocTenVaSku()
    {
        Assert.True(PhanTrangSp.KhopTen("Áo Thun Nam", "thun"));
        Assert.True(PhanTrangSp.KhopTen("x", "  "));
        Assert.False(PhanTrangSp.KhopTen(null, "a"));
        Assert.True(PhanTrangSp.KhopSku("N0027-A", 5, null, "n0027"));
        Assert.True(PhanTrangSp.KhopSku(null, 123456, null, "3456"));
        Assert.True(PhanTrangSp.KhopSku("z", 1, 4790850, "9085"));
        Assert.False(PhanTrangSp.KhopSku("z", 1, null, "9085"));
        Assert.True(PhanTrangSp.KhopSku(null, 1, null, ""));
    }

    private static SellerShopInfo Hub(long shopId, long? ordersShop) =>
        new(shopId, "n", null, Now, ["live"], new() { ["live"] = 1 }, 0, 0, ordersShop);

    [Fact]
    public void ShopCheckDonDaGhepVoiShopShopeeCuaTaiKhoan_CoiLaDaCo()
    {
        // "Delica Store" gắn shop Shopee 1703138533; trên Hub shop đó ghép với shop check đơn 77 tên "deilca.store" → không thêm.
        var accounts = new[] { new SellerAccount { Id = "seller-1", Label = "Delica Store", ShopeeShopId = 1703138533 } };
        var orders = new[] { new SellerShopOrdersShop(77, "deilca.store", "deilca.store"), new SellerShopOrdersShop(78, "Khac", "khac") };
        var sellers = new[] { Hub(1703138533, 77) };
        Assert.Equal([78L], GhepShopCheckDon.KeHoachThemShopTuCheckDon(accounts, orders, [], sellers).Select(o => o.Id));
        // không có danh sách shop Shopee thì (như cũ) khác tên là thêm
        Assert.Equal([77L, 78L], GhepShopCheckDon.KeHoachThemShopTuCheckDon(accounts, orders, []).Select(o => o.Id));
        // shop Shopee khác / chưa ghép: không bỏ qua
        Assert.Equal([77L, 78L], GhepShopCheckDon.KeHoachThemShopTuCheckDon(accounts, orders, [], [Hub(5, 77), Hub(1703138533, null)]).Select(o => o.Id));
    }

    // ─────────────── ViewModel ───────────────

    private (MainViewModel Vm, UploadUiState Ui) Setup(int count, string? uiPath = null)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "a1", Label = "A", ShopeeShopId = 7 }] }, browserChecks: false).Saved);
        var hub = new FakeHub();
        hub.Shops.Add(Hub(7, null));
        hub.Products[7] = Enumerable.Range(1, count).Select(i => new SellerShopProduct(i, "SP " + i, "SKU" + i, SellerShopStatuses.Live, 1, 1, 1, null, null, Now, null)).ToList();
        var ui = new UploadUiState(uiPath);
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, uiState: ui, now: () => Now,
            delay: (_, _) => Task.CompletedTask);
        vm.SelectedHubShop = vm.HubShops[0];
        return (vm, ui);
    }

    [Fact]
    public async Task MacDinh100_TrangVaTong_TruocSau()
    {
        var (vm, _) = Setup(120);
        await vm.RefreshShopeeProductsAsync();
        Assert.Equal(100, vm.ShopeeProducts.Count);
        Assert.Equal("Trang 1 / 2", vm.ShopeePageText);
        Assert.Equal("120 SP", vm.ShopeeTotalText);
        Assert.False(vm.PrevPageCommand.CanExecute(null));
        Assert.True(vm.NextPageCommand.CanExecute(null));

        vm.NextPageCommand.Execute(null);
        Assert.Equal(20, vm.ShopeeProducts.Count);
        Assert.Equal("Trang 2 / 2", vm.ShopeePageText);
        Assert.False(vm.NextPageCommand.CanExecute(null));
        vm.PrevPageCommand.Execute(null);
        Assert.Equal(100, vm.ShopeeProducts.Count);
    }

    [Fact]
    public async Task DoiLocHoacShop_VeTrang1_LamMoiGiuTrang()
    {
        var (vm, _) = Setup(120);
        await vm.RefreshShopeeProductsAsync();
        vm.NextPageCommand.Execute(null);
        Assert.Equal(2, vm.ShopeePage);

        await vm.RefreshShopeeProductsAsync();                    // làm mới dữ liệu: giữ trang
        Assert.Equal(2, vm.ShopeePage);

        vm.ShopeeNameFilter = "SP 1";                             // SP 1, 10-19, 100-119 = 1 + 10 + 21 = 32
        Assert.Equal(1, vm.ShopeePage);
        Assert.Equal("32 SP", vm.ShopeeTotalText);
        Assert.Equal("Trang 1 / 1", vm.ShopeePageText);
        vm.ShopeeSkuFilter = "sku11";                             // SKU11, SKU110-119 = 11
        Assert.Equal("11 SP", vm.ShopeeTotalText);
        vm.ShopeeNameFilter = "";
        vm.ShopeeSkuFilter = "";
        vm.NextPageCommand.Execute(null);
        vm.IsShopeeTabDraft = true;                               // đổi tab → trang 1
        Assert.Equal(1, vm.ShopeePage);
        Assert.Empty(vm.ShopeeProducts);
        Assert.Equal("Trang 1 / 1", vm.ShopeePageText);
    }

    [Fact]
    public async Task ChonQuaCacTrang_GiuNguyen_ChonTatCaTinhTrenToanBoTapLoc()
    {
        var (vm, _) = Setup(120);
        await vm.RefreshShopeeProductsAsync();
        Assert.True(vm.ShowSelectColumn);
        vm.ShopeeProducts.First(r => r.ItemId == 5).IsSelected = true;
        vm.NextPageCommand.Execute(null);
        vm.ShopeeProducts.First(r => r.ItemId == 110).IsSelected = true;
        Assert.Equal(2, vm.SelectedCount);
        Assert.Equal("Đã chọn 2 SP", vm.SelectedCountText);
        vm.PrevPageCommand.Execute(null);
        Assert.True(vm.ShopeeProducts.First(r => r.ItemId == 5).IsSelected);          // trang 1 còn tick
        vm.NextPageCommand.Execute(null);
        Assert.True(vm.ShopeeProducts.First(r => r.ItemId == 110).IsSelected);

        Assert.Equal("Chọn tất cả (120)", vm.SelectAllText);
        vm.SelectAllUnsoldCommand.Execute(null);
        Assert.Equal(120, vm.SelectedCount);
        vm.PrevPageCommand.Execute(null);
        Assert.All(vm.ShopeeProducts, r => Assert.True(r.IsSelected));
        vm.ClearUnsoldSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
        Assert.All(vm.ShopeeProducts, r => Assert.False(r.IsSelected));
    }

    [Fact]
    public async Task LocBoChon_SpBiLocAn_VanConTrongTapChon()
    {
        var (vm, _) = Setup(120);
        await vm.RefreshShopeeProductsAsync();
        vm.ShopeeProducts.First(r => r.ItemId == 5).IsSelected = true;
        vm.NextPageCommand.Execute(null);
        vm.ShopeeProducts.First(r => r.ItemId == 110).IsSelected = true;
        vm.ShopeeSkuFilter = "sku11";                              // còn SKU11, SKU110-119 trên lưới; SP 5 bị ẩn nhưng VẪN được chọn
        Assert.Equal(2, vm.SelectedCount);
        vm.ShopeeSkuFilter = "";
        Assert.Equal(2, vm.SelectedCount);
    }

    [Fact]
    public async Task CoTrang_DoiVeTrang1_ChiaTrangDung_VaNhoQuaLanMoSau()
    {
        var path = Path.Combine(_dir, "ui.json");
        var (vm, ui) = Setup(120, path);
        await vm.RefreshShopeeProductsAsync();
        vm.NextPageCommand.Execute(null);
        vm.ShopeePageSize = 50;
        Assert.Equal(1, vm.ShopeePage);
        Assert.Equal("Trang 1 / 3", vm.ShopeePageText);
        Assert.Equal(50, vm.ShopeeProducts.Count);
        Assert.Equal(50, new UploadUiState(path).LoadPageSize());

        var (vm2, _) = Setup(120, path);
        Assert.Equal(50, vm2.ShopeePageSize);
        vm2.ShopeePageSize = 77;                                   // giá trị lạ → về mặc định
        Assert.Equal(100, vm2.ShopeePageSize);
    }
}
