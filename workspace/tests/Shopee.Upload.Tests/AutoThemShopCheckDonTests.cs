using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Import;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Tự thêm shop của app check đơn vào danh sách shop: hàm lập kế hoạch (thuần) + ViewModel (ghi file ngay, không đụng form đang sửa,
/// không dùng lại thư mục profile cũ, nhớ shop đã xoá, thử lại khi Hub lỗi).</summary>
public sealed class AutoThemShopCheckDonTests : IDisposable
{
    private readonly string _dir = Path.Combine(@"D:\Projects\_tmp_pm_tests", "auto-" + Guid.NewGuid().ToString("N"));

    public AutoThemShopCheckDonTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SellerShopOrdersShop O(long id, string name, string? user = null) => new(id, name, user);

    private static SellerAccount A(string label, string? login = null, long? ordersId = null) =>
        new() { Id = "x", Label = label, ShopeeLogin = login, OrdersShopId = ordersId };

    private static List<long> Plan(IEnumerable<SellerAccount> existing, IEnumerable<SellerShopOrdersShop> shops, params long[] skip) =>
        GhepShopCheckDon.KeHoachThemShopTuCheckDon(existing, shops, skip).Select(o => o.Id).ToList();

    // ─────────────── hàm thuần ───────────────

    [Fact]
    public void TrungNhanHoacTaiKhoan_VoiUsernameHoacTen_KhongPhanBietHoaThuongVaKhoangTrang()
    {
        Assert.Empty(Plan([A("  SHOP Ngoc ")], [O(1, "x", "shop ngoc")]));
        Assert.Empty(Plan([A("Shop Ngoc")], [O(1, " shop NGOC ", "khac")]));
        Assert.Empty(Plan([A("k", login: "User.A ")], [O(1, "n", " user.a")]));
        Assert.Empty(Plan([A("k", login: "Ten Shop")], [O(1, "ten shop", null)]));
        Assert.Equal([1L], Plan([A("Shop Ngoc 2")], [O(1, "Shop Ngoc", "ngoc")]));
    }

    [Fact]
    public void TrungOrdersShopId_DuDoiNhan()
    {
        Assert.Empty(Plan([A("Doi ten roi", ordersId: 5)], [O(5, "Ten khac", "user.khac")]));
        Assert.Equal([6L], Plan([A("a", ordersId: 5)], [O(5, "p"), O(6, "q")]));
    }

    [Fact]
    public void BoQuaIdDaXoa_VaShopKhongTenKhongUsername()
    {
        Assert.Equal([2L], Plan([], [O(1, "A"), O(2, "B")], 1));
        Assert.Empty(Plan([], [O(1, "", null), O(2, "  ", "   ")]));
        Assert.Equal([3L], Plan([], [O(3, "", "chi.username")]));
    }

    [Fact]
    public void HaiDongHubTrungNhau_ChiThemMotLan()
    {
        Assert.Equal([1L], Plan([], [O(1, "A", "u"), O(2, "A khac", "U"), O(1, "A", "u")]));
    }

    [Fact]
    public void NhanShop_UuTienUsername()
    {
        Assert.Equal("user", GhepShopCheckDon.NhanShop(O(1, "Ten", " user ")));
        Assert.Equal("Ten", GhepShopCheckDon.NhanShop(O(1, " Ten ", "  ")));
    }

    // ─────────────── ViewModel ───────────────

    private sealed record Ctx(MainViewModel Vm, SellerAccountStore Store, FakeHub Hub, UploadUiState Ui);

    private Ctx Setup(IEnumerable<SellerAccount>? existing = null, Action<FakeHub>? prep = null, UploadUiState? ui = null)
    {
        var profiles = Path.Combine(_dir, "p");
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), profiles);
        if (existing is not null)
            Assert.True(store.Save(new SellerAccountsData { Accounts = [.. existing] }, browserChecks: false).Saved);
        var hub = new FakeHub();
        prep?.Invoke(hub);
        ui ??= new UploadUiState(null);
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, uiState: ui,
            delay: (_, _) => Task.CompletedTask, autoThemShopCheckDon: true);
        return new Ctx(vm, store, hub, ui);
    }

    [Fact]
    public void LucMoApp_ThemShopMoi_GhiFileNgay_FormSach_KhongBanDirty()
    {
        var c = Setup([new SellerAccount { Id = "seller-1", Label = "Da co" }], hub =>
        {
            hub.OrdersShops.Add(O(10, "Shop Moi", "shop.moi"));
            hub.OrdersShops.Add(O(11, "Da co", null));
        });

        Assert.Equal(["Da co", "shop.moi"], c.Vm.Accounts.Select(a => a.Label));
        Assert.False(c.Vm.IsDirty);
        var added = Assert.Single(c.Store.Load().Accounts, a => a.Label == "shop.moi");
        Assert.Equal(10, added.OrdersShopId);
        Assert.True(added.Enabled);
        Assert.False(string.IsNullOrWhiteSpace(added.ImageKey));
        Assert.Equal("seller-2", added.Id);
        Assert.Contains("Tự thêm shop \"shop.moi\" từ app check đơn.", c.Vm.LogText);
    }

    [Fact]
    public async Task ChayLaiLanSau_KhongThemTrung()
    {
        var c = Setup([], hub => hub.OrdersShops.Add(O(10, "A", "a")));
        await c.Vm.RefreshShopeeShopsAsync();
        await c.Vm.TickDongBoNenAsync();
        Assert.Single(c.Vm.Accounts);
        Assert.Single(c.Store.Load().Accounts);
    }

    [Fact]
    public async Task TickNen_KhongDapFormDangSua_VaLuuSauVanGiuShopTuThem()
    {
        var c = Setup([new SellerAccount { Id = "seller-1", Label = "Cu" }]);
        c.Vm.Accounts[0].Label = "Cu da sua";
        c.Vm.AddCommand.Execute(null);
        c.Vm.Accounts[1].Label = "Tay";
        Assert.True(c.Vm.IsDirty);

        c.Hub.OrdersShops.Add(O(20, "Tu Check Don", "tcd"));
        await c.Vm.TickDongBoNenAsync();

        Assert.Equal(["Cu da sua", "Tay", "tcd"], c.Vm.Accounts.Select(a => a.Label));
        Assert.True(c.Vm.IsDirty);
        var disk = c.Store.Load().Accounts;
        Assert.Equal(["Cu", "tcd"], disk.Select(a => a.Label));

        Assert.True(c.Vm.TrySave());
        var saved = c.Store.Load().Accounts;
        Assert.Equal(["Cu da sua", "Tay", "tcd"], saved.Select(a => a.Label));
        Assert.Equal(20, saved.Single(a => a.Label == "tcd").OrdersShopId);
        Assert.Equal(3, saved.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task XoaShopTuThem_KhongTuThemLai_VaThemTayVanDuoc()
    {
        var path = Path.Combine(_dir, "ui.json");
        var c = Setup([], hub => hub.OrdersShops.Add(O(30, "Bi Xoa", "bixoa")), ui: new UploadUiState(path));
        Assert.Single(c.Vm.Accounts);
        c.Vm.Selected = c.Vm.Accounts[0];
        c.Vm.DeleteCommand.Execute(null);
        Assert.Empty(c.Vm.Accounts);
        Assert.Contains(30L, c.Ui.LoadDeletedOrdersShopIds());
        Assert.Contains(30L, new UploadUiState(path).LoadDeletedOrdersShopIds());

        c.Vm.TrySave();
        await c.Vm.RefreshShopeeShopsAsync();
        await c.Vm.TickDongBoNenAsync();
        Assert.Empty(c.Vm.Accounts);
        Assert.Empty(c.Store.Load().Accounts);

        c.Vm.AddCommand.Execute(null);
        Assert.Single(c.Vm.Accounts);
    }

    [Fact]
    public void UiState_GhiManHinhKhongLamMatDanhSachDaXoa()
    {
        var path = Path.Combine(_dir, "ui2.json");
        var ui = new UploadUiState(path);
        ui.AddDeletedOrdersShopId(7);
        ui.SaveScreen("Config");
        var again = new UploadUiState(path);
        Assert.Equal("Config", again.LoadScreen());
        Assert.Equal([7L], again.LoadDeletedOrdersShopIds());
        again.SaveScreen("Settings");
        Assert.Equal([7L], new UploadUiState(path).LoadDeletedOrdersShopIds());
    }

    [Fact]
    public async Task HubLoiLanDau_TickNenThuLai()
    {
        var c = Setup([], hub =>
        {
            hub.OrdersShops.Add(O(40, "Sau", "sau"));
            hub.ListShopsGate = call => call == 1 ? throw new InvalidOperationException("hub flaky") : Task.CompletedTask;
        });
        Assert.Empty(c.Vm.Accounts);
        Assert.Equal(1, c.Hub.ListShopsCalls);
        await c.Vm.TickDongBoNenAsync();
        Assert.Equal(2, c.Hub.ListShopsCalls);
        Assert.Equal(["sau"], c.Vm.Accounts.Select(a => a.Label));
    }

    [Fact]
    public async Task DanhSachShopCheckDonLoi_KhongThemGi_VaKhongNem()
    {
        var c = Setup([], hub => hub.OrdersShopsError = new InvalidOperationException("x"));
        await c.Vm.TickDongBoNenAsync();
        Assert.Empty(c.Vm.Accounts);
    }

    // ─────────────── mã / thư mục profile ───────────────

    [Fact]
    public void MaMoi_BoQuaMaCoThuMucProfileTrenDia_ChoCaTuThemVaThemTay()
    {
        var profiles = Path.Combine(_dir, "p");
        Directory.CreateDirectory(Path.Combine(profiles, "seller-1"));
        Directory.CreateDirectory(Path.Combine(profiles, "SELLER-2"));
        var c = Setup([], hub =>
        {
            hub.OrdersShops.Add(O(50, "A", "a"));
            hub.OrdersShops.Add(O(51, "B", "b"));
        });

        Assert.Equal(["seller-3", "seller-4"], c.Vm.Accounts.Select(a => a.Id));
        c.Vm.AddCommand.Execute(null);
        Assert.Equal("seller-5", c.Vm.Accounts[2].Id);
        Assert.Equal(["seller-3", "seller-4"], c.Store.Load().Accounts.Select(a => a.Id));
    }
}
