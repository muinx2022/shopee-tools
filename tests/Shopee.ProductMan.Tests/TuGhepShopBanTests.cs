using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Import;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// Tự ghép shop bán (Hub) ↔ shop check đơn ở nhịp nền của Product Man (phản biện f79845b: bỏ đồng bộ SP khỏi check đơn làm mất chỗ ghi <c>seller_shops.orders_shop_id</c> duy nhất tự động).
/// Luật = <c>DongBoSanPham.QuyetDinhTuGhep</c> cũ: khớp username duy nhất, không ghi đè ghép có sẵn, không giành, không ghép lại sau khi người dùng bỏ ghép, không đoán khi mơ hồ.
/// </summary>
public sealed class TuGhepShopBanTests : IDisposable
{
    private readonly string _dir = Path.Combine(@"D:\Projects\_tmp_pm_tests", "tughep-" + Guid.NewGuid().ToString("N"));

    public TuGhepShopBanTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SellerShopInfo S(long id, string? ten, long? ordersId = null)
        => new(id, ten, null, null, null, new Dictionary<string, long>(), 0, 0, ordersId);

    private static SellerShopOrdersShop O(long id, string name, string? user) => new(id, name, user);

    private static GhepShopCheckDon.KeHoachTuGhep Plan(IEnumerable<SellerShopInfo> s, IEnumerable<SellerShopOrdersShop> o, params long[] co)
        => GhepShopCheckDon.KeHoachTuGhepShopBan(s, o, co);

    // ─────────────── hàm thuần: ma trận luật ───────────────

    [Fact]
    public void KhopUsernameDuyNhat_Ghep_KhongPhanBietHoaThuongVaKhoangTrang()
    {
        var kh = Plan([S(1, "  Shop   Ngoc ")], [O(10, "Tên khác", "shop ngoc"), O(11, "x", "nguoi.khac")]);
        Assert.Equal([(1L, 10L)], kh.Ghep);
        Assert.Empty(kh.DanhDau);
    }

    [Fact]
    public void KhopTheoTenShopCheckDonThoiKhongDuUsername_KhongGhep()
    {
        // luật cũ: ứng viên = username bằng tên đăng nhập; chỉ trùng Name (không phải username) thì KHÔNG tự ghép (chỉ gợi ý tay).
        Assert.Empty(Plan([S(1, "Shop A")], [O(10, "Shop A", "khac")]).Ghep);
        Assert.Empty(Plan([S(1, "Shop A")], [O(10, "Shop A", null)]).Ghep);
    }

    [Fact]
    public void KhongBaoGioGhiDeGhepCoSan_ChiDanhDauCo()
    {
        var kh = Plan([S(1, "a", ordersId: 99)], [O(10, "a", "a")]);
        Assert.Empty(kh.Ghep);
        Assert.Equal([1L], kh.DanhDau);   // S2: thấy đã ghép ⇒ ghi cờ để bỏ ghép sau này không bị ghép lại
        Assert.Empty(Plan([S(1, "a", ordersId: 99)], [O(10, "a", "a")], 1).DanhDau);   // đã có cờ: không ghi lại
    }

    [Fact]
    public void DaCoCo_NguoiDungDaBoGhep_KhongGhepLai()
        => Assert.Empty(Plan([S(1, "a")], [O(10, "a", "a")], 1).Ghep);

    [Fact]
    public void MoHo_NhieuUngVien_KhongDoan_KhongUngVien_KhongLam()
    {
        Assert.Empty(Plan([S(1, "a")], [O(10, "a", "a"), O(11, "A2", " A ")]).Ghep);
        Assert.Empty(Plan([S(1, "a")], [O(10, "x", "khac")]).Ghep);
        Assert.Equal([(1L, 10L)], Plan([S(1, "a")], [O(10, "a", "a"), O(10, "a", "a")]).Ghep);   // hai dòng Hub CÙNG id là một ứng viên
    }

    [Fact]
    public void UngVienDangDuocShopBanKhacGhep_KhongGianh()
        => Assert.Empty(Plan([S(1, "a"), S(2, "khac", ordersId: 10)], [O(10, "a", "a")]).Ghep);

    [Fact]
    public void HaiShopBanChuaGhepCungMotUngVien_BoCaHai_ShopKhacVanGhepDuoc()
    {
        var kh = Plan([S(1, "a"), S(2, "A "), S(3, "b")], [O(10, "a", "a"), O(11, "b", "b")]);
        Assert.Equal([(3L, 11L)], kh.Ghep);
    }

    [Fact]
    public void TenRongHoacUsernameRong_KhongKhop()
        => Assert.Empty(Plan([S(1, null), S(2, "  ")], [O(10, "", null), O(11, " ", " ")]).Ghep);

    // ─────────────── ViewModel: nhịp nền ───────────────

    private sealed record Ctx(MainViewModel Vm, FakeHub Hub, UploadUiState Ui);

    private Ctx Setup(Action<FakeHub> prep, UploadUiState? ui = null)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        var hub = new FakeHub();
        prep(hub);
        ui ??= new UploadUiState(null);
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, uiState: ui,
            delay: (_, _) => Task.CompletedTask, autoThemShopCheckDon: true);
        return new Ctx(vm, hub, ui);
    }

    [Fact]
    public async Task Tick_TuGhepKhopUsername_PutMotLan_CapNhatDong_NhoCo_VaLanSauKhongPutLai()
    {
        var c = Setup(h => { h.Shops.Add(S(1, "Shop Moi")); h.OrdersShops.Add(O(10, "Shop Moi", "shop moi")); });
        await c.Vm.RefreshShopeeShopsAsync();

        await c.Vm.TickDongBoNenAsync();

        Assert.Equal([(1L, (long?)10L)], c.Hub.SetCalls);
        Assert.Equal(10, c.Vm.HubShops.Single().OrdersShopId);
        Assert.Contains(1L, c.Ui.LoadAutoLinkedSellerShopIds());
        Assert.Contains("Tự ghép shop", c.Vm.LogText);

        await c.Vm.TickDongBoNenAsync();
        Assert.Single(c.Hub.SetCalls);
    }

    [Fact]
    public async Task Tick_NguoiDungBoGhepSau_KhongGhepLai()
    {
        var c = Setup(h => { h.Shops.Add(S(1, "Shop Moi")); h.OrdersShops.Add(O(10, "Shop Moi", "shop moi")); });
        await c.Vm.TickDongBoNenAsync();
        Assert.Single(c.Hub.SetCalls);
        // người dùng bỏ ghép trên Hub
        c.Hub.Shops[0] = c.Hub.Shops[0] with { OrdersShopId = null };

        await c.Vm.TickDongBoNenAsync();

        Assert.Single(c.Hub.SetCalls);   // vẫn chỉ lần đầu
    }

    [Fact]
    public async Task Tick_KhongGhiDeGhepCoSan_VaKhongGhepKhiPutLoi_ThuLaiNhipSau()
    {
        var c = Setup(h =>
        {
            h.Shops.Add(S(1, "daco", ordersId: 99)); h.Shops.Add(S(2, "loi"));
            h.OrdersShops.Add(O(10, "daco", "daco")); h.OrdersShops.Add(O(11, "loi", "loi")); h.OrdersShops.Add(O(99, "x", "x"));
            h.SetError = new InvalidOperationException("hub 500");
        });

        await c.Vm.TickDongBoNenAsync();

        Assert.Empty(c.Hub.SetCalls);
        Assert.Contains("chưa được", c.Vm.LogText);
        Assert.DoesNotContain(2L, c.Ui.LoadAutoLinkedSellerShopIds());   // lỗi PUT ⇒ chưa nhớ cờ
        Assert.Contains(1L, c.Ui.LoadAutoLinkedSellerShopIds());          // đã có ghép sẵn ⇒ cờ

        c.Hub.SetError = null;
        await c.Vm.TickDongBoNenAsync();
        Assert.Equal([(2L, (long?)11L)], c.Hub.SetCalls);
        Assert.Equal(99, c.Hub.Shops.First(s => s.ShopId == 1).OrdersShopId);   // ghép có sẵn nguyên vẹn
    }

    [Fact]
    public async Task Tick_DanhSachCheckDonLoi_KhongGhep()
    {
        var c = Setup(h => { h.Shops.Add(S(1, "a")); h.OrdersShops.Add(O(10, "a", "a")); h.OrdersShopsError = new InvalidOperationException("x"); });
        await c.Vm.TickDongBoNenAsync();
        Assert.Empty(c.Hub.SetCalls);
    }

    [Fact]
    public void UiState_NhoCoTuGhep_QuaFile()
    {
        var f = Path.Combine(_dir, "ui.json");
        var a = new UploadUiState(f);
        a.AddAutoLinkedSellerShopIds([5, 3]);
        a.AddDeletedOrdersShopId(7);
        var b = new UploadUiState(f);
        Assert.Equal([3L, 5L], b.LoadAutoLinkedSellerShopIds().Order().ToArray());
        Assert.Equal([7L], b.LoadDeletedOrdersShopIds().ToArray());   // ghi một phần không xoá mất phần kia
    }
}
