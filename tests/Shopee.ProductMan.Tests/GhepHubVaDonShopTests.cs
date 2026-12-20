using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Import;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Tự gắn shop Shopee theo ghép sẵn trên Hub + tự dọn shop không có bên app check đơn: hàm thuần và ViewModel (ghi file ngay, không đụng sửa chưa lưu).</summary>
public sealed class GhepHubVaDonShopTests : IDisposable
{
    private readonly string _dir = Path.Combine(@"D:\Projects\_tmp_pm_link", "t-" + Guid.NewGuid().ToString("N"));

    public GhepHubVaDonShopTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SellerShopOrdersShop O(long id, string name, string? user = null) => new(id, name, user);

    private static SellerShopInfo S(long id, string name, long? ordersId) =>
        new(id, name, null, null, null, new Dictionary<string, long>(), 0, 0, ordersId);

    private static SellerAccount A(string id, string label, string? login = null, long? ordersId = null, long? shopId = null, bool tay = false) =>
        new() { Id = id, Label = label, ShopeeLogin = login, OrdersShopId = ordersId, ShopeeShopId = shopId, ThemTay = tay ? true : null };

    private static List<(string, long, long)> Link(IEnumerable<SellerAccount> a, IEnumerable<SellerShopOrdersShop> o, IEnumerable<SellerShopInfo> s) =>
        GhepShopCheckDon.KeHoachGanShopTheoGhepHub(a, o, s);

    // ─────────────── gắn theo ghép: hàm thuần ───────────────

    [Fact]
    public void Gan_TheoOrdersShopId()
    {
        Assert.Equal([("a", 100L, 7L)], Link([A("a", "x", ordersId: 7)], [], [S(100, "Shop", 7)]));
    }

    [Fact]
    public void Gan_TheoNhanHoacShopeeLogin_BangUsernameHoacTen_KhongPhanBietHoaThuong()
    {
        var orders = new[] { O(7, "Onicom store", "onicom.store") };
        var sellers = new[] { S(100, "Onicom store", 7) };
        Assert.Equal([("a", 100L, 7L)], Link([A("a", " ONICOM.store ")], orders, sellers));
        Assert.Equal([("a", 100L, 7L)], Link([A("a", "khac", login: "onicom.STORE")], orders, sellers));
        Assert.Equal([("a", 100L, 7L)], Link([A("a", "onicom STORE")], orders, sellers));       // trùng tên
    }

    [Fact]
    public void BoQua_KhiShopCheckDonMoHo()
    {
        var orders = new[] { O(7, "A", "same"), O(8, "B", "same") };
        Assert.Empty(Link([A("a", "same")], orders, [S(100, "S", 7), S(101, "S2", 8)]));
        Assert.Empty(Link([A("a", "khong co")], orders, [S(100, "S", 7)]));
    }

    [Fact]
    public void BoQua_KhiShopShopeeDaDungHoacMoHo()
    {
        var orders = new[] { O(7, "A", "a") };
        Assert.Empty(Link([A("a", "a"), A("b", "k", shopId: 100)], orders, [S(100, "S", 7)]));    // shop Shopee đã là của tài khoản khác
        Assert.Empty(Link([A("a", "a")], orders, [S(100, "S", 7), S(101, "S2", 7)]));            // hai shop Shopee cùng ghép
        Assert.Empty(Link([A("a", "a"), A("b", "k", ordersId: 7)], orders, [S(100, "S", 7)]));   // hai tài khoản cùng nhắm một shop
    }

    [Fact]
    public void BoQua_TaiKhoanDaGan_VaShopShopeeChuaGhep()
    {
        Assert.Empty(Link([A("a", "a", ordersId: 7, shopId: 5)], [O(7, "A", "a")], [S(100, "S", 7)]));
        Assert.Empty(Link([A("a", "a")], [O(7, "A", "a")], [S(100, "S", null)]));
    }

    // ─────────────── dọn shop: hàm thuần ───────────────

    private static GhepShopCheckDon.KeHoachDon Don(IEnumerable<SellerAccount> a, IEnumerable<SellerShopOrdersShop> o, IEnumerable<SellerShopInfo>? s = null,
        params string[] skip) => GhepShopCheckDon.KeHoachDonShopKhongCoBenCheckDon(a, o, s ?? [], skip);

    [Fact]
    public void Don_CoBenCheckDon_TheoTungDuong_KhongXoaKhongGoiY()
    {
        var orders = new[] { O(7, "Ten Seven", "seven"), O(8, "Eight", null) };
        var sellers = new[] { S(100, "S", 8) };
        var accs = new[]
        {
            A("a", "x", ordersId: 7),                       // OrdersShopId
            A("b", " SEVEN "),                              // nhãn = username
            A("c", "k", login: "eight"),                    // ShopeeLogin = tên
            A("d", "k", shopId: 100),                       // shop_id → shop Hub ghép shop check đơn có thật
        };
        var plan = Don(accs, orders, sellers);
        Assert.Empty(plan.Xoa);
        Assert.Empty(plan.GoiY);
        Assert.Null(plan.CanhBao);
    }

    [Fact]
    public void Don_ChuaDongBoVaDaDongBo_Xoa_ChiThemTay_GoiY()
    {
        var orders = new[] { O(7, "A", "a"), O(8, "B", "b"), O(9, "I", "i") };
        var sellers = new[] { S(100, "S", null) };
        var accs = new[]
        {
            A("a", "a"), A("b", "b"), A("i", "i"), A("c", "b2"), A("d", "c"), A("e", "d", shopId: 100), A("f", "e", tay: true),
            A("g", "h", shopId: 555),                       // shop_id không có trên Hub = chưa đồng bộ → xoá
        };
        var plan = Don(accs, orders, sellers);
        Assert.Equal(["c", "d", "e", "g"], plan.Xoa);        // 4 / 8 không quá nửa ⇒ xoá cả shop đã đồng bộ
        Assert.Equal(["f"], plan.GoiY);
        Assert.Null(plan.CanhBao);
    }

    [Fact]
    public void Don_QuaNuaDanhSach_KhongXoaGi_CoCanhBao()
    {
        var plan = Don([A("a", "a"), A("b", "x"), A("c", "y")], [O(7, "A", "a")]);
        Assert.Empty(plan.Xoa);
        Assert.NotNull(plan.CanhBao);
        Assert.Single(Don([A("a", "a"), A("b", "x")], [O(7, "A", "a")]).Xoa);                  // đúng một nửa thì được
    }

    [Fact]
    public void Don_DanhSachCheckDonRong_KhongLamGi()
    {
        var plan = Don([A("a", "x"), A("b", "y")], []);
        Assert.Empty(plan.Xoa);
        Assert.Empty(plan.GoiY);
        Assert.Null(plan.CanhBao);
    }

    [Fact]
    public void Don_FormDangSua_BoQuaLuotNay()
    {
        var plan = Don([A("a", "a"), A("b", "x"), A("c", "a")], [O(7, "A", "a")], null, "B");
        Assert.Empty(plan.Xoa);
        Assert.Empty(plan.GoiY);
    }

    // ─────────────── ViewModel ───────────────

    private sealed record Ctx(MainViewModel Vm, SellerAccountStore Store, FakeHub Hub);

    private Ctx Setup(IEnumerable<SellerAccount> existing, Action<FakeHub>? prep = null)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData { Accounts = [.. existing] }, browserChecks: false).Saved);
        var hub = new FakeHub();
        prep?.Invoke(hub);
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, uiState: new UploadUiState(null),
            delay: (_, _) => Task.CompletedTask, autoThemShopCheckDon: true);
        return new Ctx(vm, store, hub);
    }

    private static SellerAccount Disk(Ctx c, string id) => c.Store.Load().Accounts.Single(a => a.Id == id);

    [Fact]
    public void LucMoApp_GanTheoGhep_GhiFileNgay_FormSach_ShopRoiNhomChuaThem()
    {
        var c = Setup([A("seller-1", "onicom.store")], hub =>
        {
            hub.OrdersShops.Add(O(10, "Onicom store", "onicom.store"));
            hub.Shops.Add(S(1684373312, "Onicom store", 10));
        });

        Assert.Equal("1684373312", c.Vm.Accounts.Single().ShopeeShopId);
        Assert.False(c.Vm.IsDirty);
        var d = Disk(c, "seller-1");
        Assert.Equal(1684373312, d.ShopeeShopId);
        Assert.Equal(10, d.OrdersShopId);
        Assert.Contains("Tự gắn \"onicom.store\" với shop Shopee \"Onicom store\" (1684373312) theo ghép trên Hub.", c.Vm.LogText);
        Assert.DoesNotContain(c.Vm.SyncRows, r => r.IsHubOnly);          // shop Hub rời nhóm "Đã đồng bộ, chưa thêm vào danh sách"
        var row = Assert.Single(c.Vm.SyncRows);
        Assert.Equal(1684373312, row.ShopId);
        Assert.NotNull(row.Hub);
    }

    [Fact]
    public async Task SuaChuaLuuCuaShopKhac_VanGiu_FileChiThemHaiTruong_LuuSauGiuLienKet()
    {
        var c = Setup([A("seller-1", "onicom.store"), A("seller-2", "Sua")], hub =>
        {
            hub.OrdersShops.Add(O(10, "Onicom store", "onicom.store"));
            hub.OrdersShops.Add(O(11, "Sua", "sua"));
        });
        Assert.Equal(2, c.Vm.Accounts.Count);
        c.Vm.Accounts[1].Label = "Sua da sua";
        c.Vm.Accounts[1].WeightGrams = "123";
        Assert.True(c.Vm.IsDirty);

        c.Hub.Shops.Add(S(1684373312, "Onicom store", 10));
        await c.Vm.TickDongBoNenAsync();

        Assert.True(c.Vm.IsDirty);
        Assert.Equal("Sua da sua", c.Vm.Accounts[1].Label);
        Assert.Equal("1684373312", c.Vm.Accounts[0].ShopeeShopId);
        Assert.Equal("Sua", Disk(c, "seller-2").Label);                  // sửa chưa lưu KHÔNG bị ghi
        Assert.Equal(1684373312, Disk(c, "seller-1").ShopeeShopId);
        Assert.Equal(2, c.Vm.Accounts.Count);                            // form sửa dở không bị tự xoá (có sửa chưa lưu)
        Assert.Equal(2, c.Store.Load().Accounts.Count);

        Assert.True(c.Vm.TrySave());
        var saved = c.Store.Load().Accounts;
        Assert.Equal(1684373312, saved.Single(a => a.Id == "seller-1").ShopeeShopId);
        Assert.Equal(10, saved.Single(a => a.Id == "seller-1").OrdersShopId);
        Assert.Equal("Sua da sua", saved.Single(a => a.Id == "seller-2").Label);
    }

    [Fact]
    public async Task OShopIdUserDaGo_KhongBiGhiDe()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "b.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData { Accounts = [A("seller-1", "onicom.store")] }, browserChecks: false).Saved);
        var hub = new FakeHub();
        hub.OrdersShops.Add(O(10, "Onicom store", "onicom.store"));
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, uiState: new UploadUiState(null),
            delay: (_, _) => Task.CompletedTask, autoThemShopCheckDon: true);
        vm.Accounts[0].ShopeeShopId = "999";
        hub.Shops.Add(S(1684373312, "Onicom store", 10));
        await vm.RefreshShopeeShopsAsync();

        Assert.Equal("999", vm.Accounts[0].ShopeeShopId);
        Assert.Null(store.Load().Accounts.Single().ShopeeShopId);
    }

    [Fact]
    public async Task TuXoa_ShopKhongCoBenCheckDonVaChuaDongBo_GiuSuaChuaLuuCuaShopKhac()
    {
        var c = Setup([A("seller-1", "k1"), A("seller-2", "k2"), A("seller-3", "bo")], hub =>
        {
            hub.OrdersShops.Add(O(1, "K1", "k1"));
            hub.OrdersShops.Add(O(2, "K2", "k2"));
        });
        // Lúc mở app "bo" đã bị dọn.
        Assert.Equal(["k1", "k2"], c.Vm.Accounts.Select(a => a.Label));
        Assert.Equal(["seller-1", "seller-2"], c.Store.Load().Accounts.Select(a => a.Id));
        Assert.Contains("Tự xoá shop \"bo\": không có bên app check đơn.", c.Vm.LogText);
        Assert.False(c.Vm.IsDirty);
        Assert.Contains("seller-3", c.Store.Load().RetiredIds);

        c.Vm.Accounts[0].WeightGrams = "321";
        Assert.True(c.Vm.IsDirty);
        await c.Vm.TickDongBoNenAsync();
        Assert.True(c.Vm.IsDirty);
        Assert.Equal("321", c.Vm.Accounts[0].WeightGrams);
        Assert.True(c.Vm.TrySave());
        Assert.Equal(["seller-1", "seller-2"], c.Store.Load().Accounts.Select(a => a.Id));
    }

    [Fact]
    public async Task TuXoa_KhongXoaFormCoSuaChuaLuu_VaKhongHoiSinhSauKhiLuu()
    {
        var c = Setup([A("seller-1", "k1"), A("seller-2", "k2"), A("seller-3", "k3")], hub =>
        {
            hub.OrdersShops.Add(O(1, "K1", "k1"));
            hub.OrdersShops.Add(O(2, "K2", "k2"));
            hub.OrdersShops.Add(O(3, "K3", "k3"));
        });
        c.Vm.Accounts[2].WeightGrams = "77";                             // đang sửa dở
        c.Hub.OrdersShops.RemoveAll(o => o.Id == 3);                     // rồi shop này biến mất bên check đơn
        await c.Vm.TickDongBoNenAsync();
        Assert.Equal(3, c.Vm.Accounts.Count);
        Assert.Equal(3, c.Store.Load().Accounts.Count);
        Assert.True(c.Vm.IsDirty);

        c.Vm.Accounts[2].WeightGrams = c.Vm.Accounts[0].WeightGrams;     // sửa xong (trả về như cũ) thì lượt sau được dọn
        await c.Vm.TickDongBoNenAsync();
        Assert.Equal(2, c.Vm.Accounts.Count);
        Assert.Equal(["seller-1", "seller-2"], c.Store.Load().Accounts.Select(a => a.Id));
        Assert.True(c.Vm.IsDirty);                                       // IsDirty cũ giữ nguyên (chỉ user lưu mới sạch)
        Assert.True(c.Vm.TrySave());
        Assert.Equal(["seller-1", "seller-2"], c.Store.Load().Accounts.Select(a => a.Id));
    }

    [Fact]
    public async Task DaDongBo_TuXoa_VaKhongGhiDeletedOrdersShopIds()
    {
        var uiState = new UploadUiState(null);
        var store = new SellerAccountStore(Path.Combine(_dir, "synced-del.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData
        {
            Accounts = [A("seller-1", "k1", ordersId: 1), A("seller-2", "da dong bo", ordersId: 99, shopId: 5)],
        }, browserChecks: false).Saved);
        var hub = new FakeHub();
        hub.OrdersShops.Add(O(1, "K1", "k1"));
        hub.Shops.Add(S(5, "Shop 5", null));

        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, uiState: uiState,
            delay: (_, _) => Task.CompletedTask, autoThemShopCheckDon: true);
        await vm.RefreshShopeeShopsAsync();

        Assert.Single(vm.Accounts);
        Assert.Equal("seller-1", vm.Accounts[0].Id);
        Assert.Equal(["seller-1"], store.Load().Accounts.Select(a => a.Id));
        Assert.Empty(uiState.LoadDeletedOrdersShopIds());
        Assert.Contains("Tự xoá shop \"da dong bo\": không có bên app check đơn.", vm.LogText);
        Assert.False(vm.IsDirty);
        await vm.FlushPendingHubShopDeletesAsync();
        Assert.Contains(5L, hub.DeletedSellerShopCalls);
    }

    [Fact]
    public void Don_ShopThuocTaiKhoanProductMan_KhongBaoGioBiCheckDonXoaHayGoiY()
    {
        var orders = new[] { O(7, "A", "a") };
        var pmShop = new SellerAccount { Id = "pm-1", Label = "shop.pm", PmAccountId = 10, ShopeeShopId = 555 };
        var accs = new[] { A("a", "a"), pmShop };
        var plan = Don(accs, orders);
        Assert.Empty(plan.Xoa);
        Assert.Empty(plan.GoiY);
        Assert.Null(plan.CanhBao);
    }

    [Fact]
    public async Task NutThem_DatDauThemTay_LuuRoiKhongTuXoa()
    {
        var c = Setup([A("seller-1", "k1")], hub => hub.OrdersShops.Add(O(1, "K1", "k1")));
        c.Vm.AddCommand.Execute(null);
        c.Vm.Accounts[1].Label = "tay";
        Assert.True(c.Vm.Accounts[1].ThemTay);
        Assert.True(c.Vm.TrySave());
        Assert.True(Disk(c, "seller-2").ThemTay);
        Assert.Null(Disk(c, "seller-1").ThemTay);

        await c.Vm.RefreshShopeeShopsAsync();
        Assert.Equal(2, c.Vm.Accounts.Count);
        Assert.Equal(2, c.Store.Load().Accounts.Count);
        Assert.Equal("Không có bên check đơn — nên xoá", c.Vm.Accounts[1].GoiYXoa);
    }

    [Fact]
    public void QuaNuaDanhSach_KhongXoaGi_VaDanhSachCheckDonRong_KhongLamGi()
    {
        var c = Setup([A("seller-1", "x"), A("seller-2", "y"), A("seller-3", "z")], hub => hub.OrdersShops.Add(O(1, "Khac", "khac")));
        // "khac" được tự thêm → 4 shop, 3 ứng viên xoá > nửa.
        Assert.Equal(4, c.Vm.Accounts.Count);
        Assert.Equal(4, c.Store.Load().Accounts.Count);
        Assert.Contains("hơn một nửa", c.Vm.LogText);

        var d = Setup([A("seller-1", "x")]);                               // Hub không có shop check đơn nào
        Assert.Single(d.Vm.Accounts);
        Assert.Single(d.Store.Load().Accounts);
    }
}
