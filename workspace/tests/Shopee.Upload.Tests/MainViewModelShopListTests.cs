using System.Text.Json.Nodes;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Import;

namespace Shopee.Upload.Tests;

/// <summary>
/// Plan 2026-12-01 W1–W3 — danh sách GỘP ở màn "Đồng bộ Shopee" (shop trong danh sách của app + shop Hub chưa thêm), chuyển Thêm / Bật-Tắt / Xoá / Nhập sang
/// đó, và chọn dòng. Trọng tâm là AN TOÀN của yêu cầu xoá SP trên Shopee: lưới / tick / nút xoá luôn là của ĐÚNG shop Hub đang hiện. Hub GIẢ, không file thật.
/// </summary>
public sealed class MainViewModelShopListTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-shoplist-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);
    private readonly List<string> _confirms = [];

    public MainViewModelShopListTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string FilePath => Path.Combine(_dir, "a.json");

    private SellerAccountStore NewStore() => new(FilePath, Path.Combine(_dir, "p"));

    private void WriteAccounts(params (string Id, string Label, long? ShopId, bool Enabled)[] accounts) =>
        Assert.True(NewStore().Save(new SellerAccountsData
        {
            Accounts = accounts.Select(a => new SellerAccount { Id = a.Id, Label = a.Label, ShopeeShopId = a.ShopId, Enabled = a.Enabled }).ToList(),
        }, browserChecks: false).Saved);

    private MainViewModel NewVm(FakeHub hub, FakeMoShop? mo = null, bool confirm = true, IImportPrompts? prompts = null,
        Func<IReadOnlyList<BigSellerShopInfo>>? bigSeller = null, bool browser = false) =>
        new(NewStore(), a => a(), q => { _confirms.Add(q); _onConfirm?.Invoke(); return confirm; }, prompts: prompts, bigSellerShops: bigSeller, showBrowserFeatures: browser,
            shopeeShops: hub, now: () => Now, delay: (_, _) => Task.CompletedTask, moShop: mo);

    private static SellerShopInfo Shop(long id, string name, long? ordersShop = null) =>
        new(id, name, null, Now, ["live", "draft"], new() { ["live"] = 5 }, 0, 0, ordersShop);

    private static SellerShopProduct P(long id, string status = "live") =>
        new(id, "SP " + id, "SKU" + id, status, 100000, 100000, 5, null, null, Now, null);

    /// <summary>Hub có 3 shop: 7 "Shop Bảy", 8 "Shop Tám", 9 "Chỉ có trên Hub".</summary>
    private static FakeHub StdHub()
    {
        var h = new FakeHub();
        h.Shops.Add(Shop(7, "Shop Bảy"));
        h.Shops.Add(Shop(8, "Shop Tám"));
        h.Shops.Add(Shop(9, "Chỉ có trên Hub"));
        h.Products[7] = [P(1), P(2), P(3, "draft")];
        h.Products[8] = [P(21), P(22)];
        h.Products[9] = [P(31)];
        return h;
    }

    /// <summary>Bốn shop trong danh sách: A→7, B chưa gắn, C→99 (Hub chưa có), D (tắt)→8.</summary>
    private void StdAccounts() => WriteAccounts(("a1", "Shop A", 7, true), ("a2", "Shop B", null, true), ("a3", "Shop C", 99, true), ("a4", "Shop D tắt", 8, false));

    private static ShopListRow RowOf(MainViewModel vm, string label) => vm.SyncRows.Single(r => r.Account?.Label == label);

    private static ShopListRow HubOnlyRow(MainViewModel vm, long shopId) => vm.SyncRows.Single(r => r.IsHubOnly && r.Hub!.ShopId == shopId);

    private static void Tick(MainViewModel vm, params long[] ids)
    {
        foreach (var id in ids) vm.ShopeeProducts.Single(r => r.ItemId == id).IsSelected = true;
    }

    // ─────────────── W1: danh sách gộp ───────────────

    [Fact]
    public void DanhSachGop_NhomMotTheoThuTuApp_NhomHaiLaShopHubChuaGan()
    {
        StdAccounts();
        var vm = NewVm(StdHub());

        Assert.Equal(["Shop A", "Shop B", "Shop C", "Shop D tắt", "Chỉ có trên Hub"], vm.SyncRows.Select(r => r.Title));
        Assert.Equal([true, true, true, true, false], vm.SyncRows.Select(r => r.IsApp));
        Assert.All(vm.SyncRows.Take(4), r => Assert.Equal(ShopListRow.GroupAppName, r.GroupName));
        Assert.Equal(ShopListRow.GroupHubOnlyName, vm.SyncRows[4].GroupName);

        Assert.StartsWith("Đồng bộ", RowOf(vm, "Shop A").SyncText);
        Assert.Equal("chưa gắn shop Shopee", RowOf(vm, "Shop B").SyncText);
        Assert.Equal("chưa đồng bộ", RowOf(vm, "Shop C").SyncText);                    // shop_id 99 chưa có trên Hub
        Assert.Equal("99", RowOf(vm, "Shop C").ShopId.ToString());
        var d = RowOf(vm, "Shop D tắt");
        Assert.True(d.IsDimmed);                                                        // shop tắt vẫn hiện, mờ
        Assert.Equal("đang tắt", d.NoteText);
        Assert.False(RowOf(vm, "Shop A").IsDimmed);
        Assert.Equal("chưa thêm vào danh sách", vm.SyncRows[4].NoteText);
        Assert.Equal(9, vm.SyncRows[4].ShopId);
    }

    [Fact]
    public void HaiShopGanCungMotShopHub_CaHaiDongHien_CungTroShopHub_KhongCoDongNhomHai()
    {
        WriteAccounts(("a1", "Shop A", 7, true), ("a2", "Shop A2", 7, true));
        var vm = NewVm(StdHub());

        Assert.Equal(2, vm.SyncRows.Count(r => r.IsApp && r.Hub?.ShopId == 7));
        Assert.Same(RowOf(vm, "Shop A").Hub, RowOf(vm, "Shop A2").Hub);
        Assert.DoesNotContain(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 7);
        Assert.Contains(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 8);
    }

    [Fact]
    public void MoApp_DongChonBanDauTheoSelected_ShopDau_DocSpMotLan()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub);

        Assert.Same(vm.Accounts[0], vm.Selected);
        Assert.Same(RowOf(vm, "Shop A"), vm.SelectedSyncRow);
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.Equal([7L], hub.ProductCalls);                                            // đúng MỘT lần đọc SP
        Assert.True(vm.IsShopeeTabLive);                                                 // mặc định tab "Đang hoạt động"
        Assert.Equal([1L, 2], vm.ShopeeProducts.Select(r => r.ItemId));
        vm.IsShopeeTabAll = true;
        Assert.Equal([1L, 2, 3], vm.ShopeeProducts.Select(r => r.ItemId));               // tab Tất cả: SP còn (cả bản nháp)
    }

    [Fact]
    public void LamMoiHub_KhongTuNhaySangShopDau_ChoTrongKhiChuaChonGiCung_Va_GiuDongDangChon()
    {
        var hub = StdHub();
        var vm = NewVm(hub);                                                              // không có shop trong danh sách
        Assert.Null(vm.SelectedSyncRow);
        Assert.Null(vm.SelectedHubShop);                                                  // CŨ: tự chọn shop đầu tiên; nay không
        Assert.Empty(hub.ProductCalls);
        Assert.Equal("Chọn một shop ở danh sách bên trái.", vm.ShopeeProductsStatus);

        vm.SelectedSyncRow = HubOnlyRow(vm, 8);
        var callsBefore = hub.ProductCalls.Count;
        Tick(vm, 21);
        Assert.Equal(1, vm.SelectedCount);

        vm.RefreshShopeeShopsCommand.Execute(null);

        Assert.Same(HubOnlyRow(vm, 8), vm.SelectedSyncRow);                               // đúng dòng cũ (đối tượng bền)
        Assert.Equal(8, vm.SelectedHubShop!.ShopId);
        Assert.Equal(0, vm.SelectedCount);                                                // đối tượng shop Hub mới → bỏ tick (an toàn)
        Assert.Equal(callsBefore + 1, hub.ProductCalls.Count);                            // đọc lại SP đúng một lần

        vm.SelectedSyncRow = null;
        vm.RefreshShopeeShopsCommand.Execute(null);
        Assert.Null(vm.SelectedSyncRow);
        Assert.Null(vm.SelectedHubShop);                                                  // không nhảy
    }

    [Fact]
    public async Task DongNhomHaiDangChon_ShopBienMatKhoiHub_BoChonHan_KhongConNutThem()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub);
        vm.SelectedSyncRow = HubOnlyRow(vm, 9);
        Tick(vm, 31);

        hub.Shops.RemoveAll(s => s.ShopId == 9);
        await vm.RefreshShopeeShopsAsync();

        Assert.Null(vm.SelectedSyncRow);                                                  // không để dòng đã biến mất nằm lại làm "dòng đang chọn"
        Assert.Null(vm.SelectedHubShop);
        Assert.Equal(0, vm.SelectedCount);
        Assert.False(vm.AddHubShopToListCommand.CanExecute(null));
        Assert.False(vm.IsHubOnlyRowSelected);
    }

    [Fact]
    public void DongNhomHaiDangChon_ShopKhacVuaGanDungShopDo_DongChonChuyenSangShopTrongDanhSach_ShopHubKhongDoi()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        vm.SelectedSyncRow = HubOnlyRow(vm, 9);
        Tick(vm, 31);
        var hubObj = vm.SelectedHubShop;

        vm.Accounts[1].ShopeeShopId = "9";                                                // shop B (chưa gắn) vừa được gắn shop 9 bằng đường khác

        Assert.Same(RowOf(vm, "Shop B"), vm.SelectedSyncRow);
        Assert.Same(vm.Accounts[1], vm.Selected);
        Assert.Same(hubObj, vm.SelectedHubShop);
        Assert.Equal(0, vm.SelectedCount);                                                // dòng chi tiết đã đổi (dù cùng shop Hub) → bỏ tick cho chắc
        Assert.DoesNotContain(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 9);
    }

    [Fact]
    public async Task NutLamMoiCuaManDongBo_DocSpDungMotLan()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub);
        var before = hub.ProductCalls.Count;

        await vm.RefreshSyncScreenAsync();

        Assert.Equal(before + 1, hub.ProductCalls.Count);
        Assert.Same(RowOf(vm, "Shop A"), vm.SelectedSyncRow);
    }

    // ─────────────── W3: chọn ───────────────

    [Fact]
    public void ChonDongNhomMot_SelectedDoi_ChonDongNhomHai_SelectedKhongDoi()
    {
        StdAccounts();
        var vm = NewVm(StdHub());

        vm.SelectedSyncRow = RowOf(vm, "Shop D tắt");
        Assert.Same(vm.Accounts[3], vm.Selected);
        Assert.Equal(8, vm.SelectedHubShop!.ShopId);

        vm.SelectedSyncRow = HubOnlyRow(vm, 9);
        Assert.Same(vm.Accounts[3], vm.Selected);                                         // `Selected` không đổi
        Assert.Equal(9, vm.SelectedHubShop!.ShopId);
        Assert.True(vm.IsHubOnlyRowSelected);
        Assert.False(vm.IsAppRowSelected);
    }

    [Fact]
    public void DoiSelectedOTabXuatExcel_DongOManDongBoDoiTheo_MotLanDocSp()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub);
        var before = hub.ProductCalls.Count;

        vm.Selected = vm.Accounts[3];

        Assert.Same(RowOf(vm, "Shop D tắt"), vm.SelectedSyncRow);
        Assert.Equal(8, vm.SelectedHubShop!.ShopId);
        Assert.Equal([8L], hub.ProductCalls.Skip(before));
        vm.Selected = vm.Accounts[1];                                                     // shop B chưa gắn
        Assert.Same(RowOf(vm, "Shop B"), vm.SelectedSyncRow);
        Assert.Null(vm.SelectedHubShop);
    }

    [Fact]
    public void ChonDongChuaGan_LuoiTrongCoHuongDan_MoiNutXoaGhepKhoa_KhongTaoYeuCau()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub);
        Tick(vm, 1, 2);                                                                   // đang tick ở shop A

        vm.SelectedSyncRow = RowOf(vm, "Shop B");

        Assert.Null(vm.SelectedHubShop);
        Assert.Empty(vm.ShopeeProducts);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Contains("chưa gắn shop Shopee", vm.ShopeeProductsStatus);
        Assert.False(vm.ShowSelectColumn);
        Assert.False(vm.RequestDeleteCommand.CanExecute(null));
        Assert.False(vm.SelectAllUnsoldCommand.CanExecute(null));
        Assert.False(vm.LinkOrdersShopCommand.CanExecute(null));
        Assert.False(vm.ClearOrdersShopCommand.CanExecute(null));
        Assert.False(vm.UseSuggestedOrdersShopCommand.CanExecute(null));
        Assert.False(vm.HasSelectedHubShop);
        vm.RequestDeleteCommand.Execute(null);                                            // ép gọi (Execute không kiểm CanExecute)
        Assert.Empty(hub.CreateCalls);
        Assert.Empty(_confirms);

        vm.SelectedSyncRow = RowOf(vm, "Shop C");                                         // shop_id 99 chưa đồng bộ
        Assert.Null(vm.SelectedHubShop);
        Assert.Contains("shop_id 99", vm.ShopeeProductsStatus);
    }

    [Fact]
    public async Task SuaShopId_KhiDangTick_ShopHubDoiNgay_BoTickHet_KhongBaoGioTaoYeuCauChoShopKhac()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub);
        vm.IsSyncScreen = true;
        Tick(vm, 1, 2);
        Assert.Equal(2, vm.SelectedCount);
        Assert.True(vm.RequestDeleteCommand.CanExecute(null));

        vm.Accounts[0].ShopeeShopId = "8";                                                // gõ shop_id khác trong lúc tick

        Assert.Equal(8, vm.SelectedHubShop!.ShopId);                                      // theo NGAY
        Assert.Equal(0, vm.SelectedCount);                                                // bỏ tick hết
        Assert.Equal([21L, 22], vm.ShopeeProducts.Select(r => r.ItemId));                 // lưới đã là của shop 8
        Assert.False(vm.RequestDeleteCommand.CanExecute(null));
        await vm.RequestDeleteAsync();
        Assert.Empty(hub.CreateCalls);

        Tick(vm, 21);
        await vm.RequestDeleteAsync();
        var call = Assert.Single(hub.CreateCalls);
        Assert.Equal(8, call.Shop);                                                       // yêu cầu xoá ra đúng shop 8
        Assert.Equal([21L], call.Ids);                                                    // và chỉ có SP của shop 8
        Assert.Contains("shop_id 8", Assert.Single(_confirms));
    }

    [Fact]
    public void SuaShopId_SangShopChuaDongBoHoacXoaTrang_LuoiTrong_BoTick_RoiVeDongChuaGan()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        Tick(vm, 1);

        vm.Accounts[0].ShopeeShopId = "1234";                                             // shop_id chưa đồng bộ

        Assert.Null(vm.SelectedHubShop);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("shop_id 1234", vm.ShopeeProductsStatus);
        Assert.Contains(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 7);             // shop 7 không ai gắn nữa → rơi xuống nhóm 2

        vm.Accounts[0].ShopeeShopId = "";
        Assert.Contains("chưa gắn shop Shopee", vm.ShopeeProductsStatus);

        vm.Accounts[0].ShopeeShopId = "7";                                                // gắn lại → quay về, nhóm 2 mất dòng 7
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.DoesNotContain(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 7);
    }

    [Fact]
    public void ChonShopTrongOChonShopDaDongBo_DoiShopHubNgay()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        vm.IsSyncScreen = true;
        Tick(vm, 1);

        vm.PickedShopeeShop = vm.HubShops.Single(h => h.ShopId == 9);                     // user chọn shop 9 trong ô (dòng A đang chọn)

        Assert.Equal("9", vm.Accounts[0].ShopeeShopId);
        Assert.Equal(9, vm.SelectedHubShop!.ShopId);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Same(RowOf(vm, "Shop A"), vm.SelectedSyncRow);
        Assert.DoesNotContain(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 9);
    }

    [Fact]
    public void XoaDong_KhiDangTick_BoTick_DongRoiVeNhomHai_CauHoiNoiRoSpKhongBiXoa()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        vm.IsSyncScreen = true;
        Tick(vm, 1, 2);

        vm.DeleteCommand.Execute(null);

        Assert.Equal(3, vm.Accounts.Count);
        Assert.Contains("KHÔNG bị xoá", Assert.Single(_confirms));
        Assert.Equal(0, vm.SelectedCount);
        Assert.Contains(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 7);             // shop 7 rơi về nhóm 2
        Assert.Same(vm.Accounts[0], vm.Selected);                                         // tab Xuất Excel vẫn chọn shop kế (như cũ)…
        Assert.Same(HubOnlyRow(vm, 7), vm.SelectedSyncRow);                               // …nhưng màn Đồng bộ chọn dòng nhóm 2 vừa rơi, KHÔNG nhảy sang shop B
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.Equal([1L, 2], vm.ShopeeProducts.Select(r => r.ItemId));                   // tab mặc định "Đang hoạt động" (bản nháp 3 không hiện)
        Assert.Equal(0, vm.SelectedCount);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public void XoaDong_KhongXacNhan_KhongDoiGi()
    {
        StdAccounts();
        var vm = NewVm(StdHub(), confirm: false);
        vm.IsSyncScreen = true;
        Tick(vm, 1);

        vm.DeleteCommand.Execute(null);

        Assert.Equal(4, vm.Accounts.Count);
        Assert.Equal(1, vm.SelectedCount);
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
    }

    [Fact]
    public void XoaDongCuoiCung_KhongConDongChon_LuoiTrong()
    {
        WriteAccounts(("a1", "Shop A", 7, true));
        var vm = NewVm(StdHub());
        vm.IsSyncScreen = true;
        Tick(vm, 1);

        vm.DeleteCommand.Execute(null);

        Assert.Empty(vm.Accounts);
        Assert.Null(vm.Selected);
        Assert.Same(HubOnlyRow(vm, 7), vm.SelectedSyncRow);                               // dòng nhóm 2 vừa rơi
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.Equal(0, vm.SelectedCount);                                                // tick của lần trước đã bỏ
        Assert.True(vm.AddHubShopToListCommand.CanExecute(null));                         // và có thể thêm lại ngay
    }

    [Fact]
    public async Task LamMoiHubTraCham_NguoiDungDoiDongTrongLucCho_KhongNhayVeDongCu()
    {
        StdAccounts();
        var hub = StdHub();
        var gates = new Dictionary<int, TaskCompletionSource>();
        hub.ListShopsGate = call => call == 1 ? Task.CompletedTask : (gates[call] = new TaskCompletionSource()).Task;
        var vm = NewVm(hub);                                                              // lượt 1 (mở app) xong ngay; shop A đang chọn
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);

        var refresh = vm.RefreshShopeeShopsAsync();                                       // lượt 2: treo ở Hub
        vm.SelectedSyncRow = HubOnlyRow(vm, 9);                                           // user chọn shop khác trong lúc chờ
        Tick(vm, 31);
        gates[2].SetResult();
        await refresh;

        Assert.Equal(9, vm.SelectedHubShop!.ShopId);                                      // vẫn là shop user vừa chọn, không nhảy về A / shop đầu
        Assert.Same(HubOnlyRow(vm, 9), vm.SelectedSyncRow);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal([31L], vm.ShopeeProducts.Select(r => r.ItemId));
    }

    [Fact]
    public async Task LamMoiHubTraCham_KetQuaCuVeSau_KhongDeLenKetQuaMoiHon()
    {
        StdAccounts();
        var hub = StdHub();
        var gates = new Dictionary<int, TaskCompletionSource>();
        hub.ListShopsGate = call => call == 1 ? Task.CompletedTask : (gates[call] = new TaskCompletionSource()).Task;
        var vm = NewVm(hub);

        var older = vm.RefreshShopeeShopsAsync();                                         // lượt 2: chụp [7, 8, 9]
        hub.Shops.RemoveAll(s => s.ShopId == 9);                                          // Hub: shop 9 biến mất
        var newer = vm.RefreshShopeeShopsAsync();                                         // lượt 3: chụp [7, 8]
        gates[3].SetResult();
        await newer;
        Assert.DoesNotContain(vm.HubShops, h => h.ShopId == 9);
        gates[2].SetResult();                                                             // lượt cũ về SAU
        await older;

        Assert.Equal([7L, 8], vm.HubShops.Select(h => h.ShopId).Order());                 // vẫn là kết quả của lượt mới
        Assert.DoesNotContain(vm.SyncRows, r => r.Hub?.ShopId == 9);
        Assert.Contains("2 shop", vm.ShopeeShopsStatus);
    }

    [Fact]
    public void LuotDocSpCuVeMuon_SauKhiDoiDong_KhongDeLenLuoiMoi()
    {
        StdAccounts();
        var hub = StdHub();
        var gate7 = new TaskCompletionSource();
        hub.ProductsGate = id => id == 7 ? gate7.Task : Task.CompletedTask;
        var vm = NewVm(hub);                                                              // đọc SP shop 7 treo
        Assert.Empty(vm.ShopeeProducts);

        vm.SelectedSyncRow = RowOf(vm, "Shop D tắt");                                     // đổi sang shop 8 (đọc xong ngay)
        Assert.Equal([21L, 22], vm.ShopeeProducts.Select(r => r.ItemId));
        gate7.SetResult();                                                                // lượt đọc shop 7 về muộn

        Assert.Equal([21L, 22], vm.ShopeeProducts.Select(r => r.ItemId));                 // lưới vẫn của shop 8
        Assert.Equal(8, vm.SelectedHubShop!.ShopId);
    }

    [Fact]
    public void HaiShopCungGanMotShopHub_ChuyenGiuaHaiDong_KhongDocLai_NhungBoTick()
    {
        WriteAccounts(("a1", "Shop A", 7, true), ("a2", "Shop A2", 7, true));
        var hub = StdHub();
        var vm = NewVm(hub);
        Tick(vm, 1, 2);
        var reads = hub.ProductCalls.Count;
        var hubObj = vm.SelectedHubShop;

        vm.SelectedSyncRow = RowOf(vm, "Shop A2");

        Assert.Same(vm.Accounts[1], vm.Selected);
        Assert.Same(hubObj, vm.SelectedHubShop);                                          // cùng shop Hub
        Assert.Equal(reads, hub.ProductCalls.Count);                                      // không đọc lại
        Assert.Equal(0, vm.SelectedCount);                                                // chi tiết đã đổi → bỏ tick cho chắc
        Assert.Equal([1L, 2], vm.ShopeeProducts.Select(r => r.ItemId));                   // cùng shop Hub: giữ tab mặc định "Đang hoạt động"
    }

    // ─────────────── vòng sửa 2 (Z8): thông báo xoá theo ShopId; "Làm mới" giữa lúc xác nhận / gửi / huỷ ───────────────

    private Action? _onConfirm;

    /// <summary>Shop A (7) đang chọn, SP 1 đang tick sẵn (chế độ thủ công).</summary>
    private (MainViewModel Vm, FakeHub Hub) ThuCongShop7(Action<FakeHub>? prep = null)
    {
        StdAccounts();
        var hub = StdHub();
        prep?.Invoke(hub);
        var vm = NewVm(hub);
        vm.IsSyncScreen = true;
        Tick(vm, 1);
        return (vm, hub);
    }

    [Fact]
    public async Task LamMoiLucHopXacNhanMo_KhongGuiYeuCau_ThongBaoCuaCungShopVanHien()
    {
        var (vm, hub) = ThuCongShop7();
        var cu = vm.SelectedHubShop;
        _onConfirm = () => SyncTask.Run(vm.RefreshShopeeShopsAsync());         // "Làm mới" ngay khi hộp xác nhận đang mở

        await vm.RequestDeleteAsync();

        Assert.NotSame(cu, vm.SelectedHubShop);                                           // đối tượng shop Hub đã bị thay, vẫn cùng shop 7
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.Empty(hub.CreateCalls);                                                    // chốt an toàn: câu hỏi đã hiện không còn khớp màn → KHÔNG gửi
        Assert.StartsWith("Shop Bảy (shop_id 7): Danh sách vừa đổi", vm.DeleteMessage);   // và người dùng thấy lý do (so theo ShopId nên không mất)
        Assert.Equal(0, vm.SelectedCount);
        Assert.False(vm.IsDeleteBusy);
    }

    [Fact]
    public async Task DoiSangShopKhacLucHopXacNhanMo_KhongBaoGioGuiChoShopKhac_KhongHienThongBaoCuaShopCu()
    {
        var (vm, hub) = ThuCongShop7();
        _onConfirm = () => vm.SelectedSyncRow = RowOf(vm, "Shop D tắt");                  // user sang shop 8 khi hộp xác nhận (đã hỏi về shop 7) đang mở

        await vm.RequestDeleteAsync();

        Assert.Empty(hub.CreateCalls);                                                    // không gửi cho shop 7 (đã đổi) cũng không gửi cho shop 8
        Assert.Equal(8, vm.SelectedHubShop!.ShopId);
        Assert.Equal("", vm.DeleteMessage);                                               // thông báo của shop 7 không nằm dưới lưới shop 8
        Assert.Contains("Shop Bảy (shop_id 7): Danh sách vừa đổi", vm.LogText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LamMoiLucDangGui_ThanhCong_ThongBaoVaTrangThaiCuaCungShopVanHien(bool doiNoiDungHub)
    {
        var (vm, hub) = ThuCongShop7();
        var gate = new TaskCompletionSource();
        hub.CreateGate = () => gate.Task;
        var run = vm.RequestDeleteAsync();                                                // đang gửi (treo ở Hub)
        Assert.True(vm.IsDeleteBusy);
        var goi = Assert.Single(hub.CreateCalls);
        Assert.Equal(7, goi.Shop);
        Assert.Equal([1L], goi.Ids);
        if (doiNoiDungHub) hub.Shops.RemoveAll(s => s.ShopId == 9);                     // (biến thể) Hub đổi nội dung danh sách, shop 7 vẫn còn

        await vm.RefreshShopeeShopsAsync();                                               // "Làm mới" giữa lúc đang gửi
        gate.SetResult();
        await run;

        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.StartsWith("Shop Bảy (shop_id 7): Đã tạo yêu cầu xoá 1 SP", vm.DeleteMessage);
        Assert.StartsWith("Đang chờ extension xoá 1 SP", vm.DeleteStatusText);
        Assert.True(vm.CancelDeleteRequestCommand.CanExecute(null));
        Assert.Equal(0, vm.SelectedCount);
        Assert.False(vm.IsDeleteBusy);
        Assert.Single(hub.CreateCalls);                                                   // đúng MỘT yêu cầu, đúng shop 7
    }

    [Fact]
    public async Task LamMoiLucDangGui_Loi_ThongBaoLoiCuaCungShopVanHien()
    {
        var (vm, hub) = ThuCongShop7();
        var gate = new TaskCompletionSource();
        hub.CreateGate = () => gate.Task;
        hub.CreateError = new InvalidOperationException("Hub 500 boom");
        var run = vm.RequestDeleteAsync();

        await vm.RefreshShopeeShopsAsync();
        gate.SetResult();
        await run;

        Assert.StartsWith("Shop Bảy (shop_id 7): Hub không tạo được yêu cầu xoá: Hub 500 boom", vm.DeleteMessage);
        Assert.False(vm.IsDeleteBusy);
        Assert.False(vm.HasDeleteStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DoiSangShopKhacLucDangGui_ThanhCongLanLoi_KhongHienThongBaoCuaShopCu_KhongDuaTrangThaiSangShopMoi(bool loi)
    {
        var (vm, hub) = ThuCongShop7();
        var gate = new TaskCompletionSource();
        hub.CreateGate = () => gate.Task;
        if (loi) hub.CreateError = new InvalidOperationException("Hub 500 boom");
        var run = vm.RequestDeleteAsync();

        vm.SelectedSyncRow = RowOf(vm, "Shop D tắt");                                     // sang shop 8 trong lúc đang gửi
        await vm.RefreshShopeeShopsAsync();                                               // rồi còn Làm mới
        gate.SetResult();
        await run;

        Assert.Equal(8, vm.SelectedHubShop!.ShopId);
        Assert.Equal("", vm.DeleteMessage);                                               // thông báo của shop 7 không hiện trên shop 8
        Assert.Contains(loi ? "Shop Bảy (shop_id 7): Hub không tạo được" : "Shop Bảy (shop_id 7): Đã tạo yêu cầu xoá", vm.LogText);
        Assert.False(vm.HasDeleteStatus);                                                 // trạng thái yêu cầu của shop 7 không bị đưa sang shop 8
        Assert.Equal([21L, 22], vm.ShopeeProducts.Select(r => r.ItemId));
        Assert.Equal(0, vm.SelectedCount);
        Assert.All(hub.CreateCalls, c => Assert.Equal(7, c.Shop));
        Assert.False(vm.IsDeleteBusy);
    }

    [Fact]
    public async Task ThongBaoDaHien_LamMoiCungShopThiGiu_DoiShopThiXoa()
    {
        var (vm, hub) = ThuCongShop7();
        await vm.RequestDeleteAsync();
        var thongBao = vm.DeleteMessage;
        Assert.StartsWith("Shop Bảy (shop_id 7): Đã tạo yêu cầu xoá 1 SP", thongBao);

        await vm.RefreshShopeeShopsAsync();
        Assert.Equal(thongBao, vm.DeleteMessage);                                         // Làm mới không làm mất thông báo của cùng shop
        Assert.True(vm.HasDeleteStatus);                                                  // trạng thái đọc lại từ Hub

        vm.SelectedSyncRow = RowOf(vm, "Shop D tắt");
        Assert.Equal("", vm.DeleteMessage);                                               // đổi sang shop khác: xoá
        vm.SelectedSyncRow = RowOf(vm, "Shop A");
        Assert.Equal("", vm.DeleteMessage);                                               // quay lại shop 7: không tự hiện lại
    }

    private static SellerShopDeleteRequestInfo Pending7() =>
        new(41, 7, "pending", Now.AddHours(-1), 30, 2, 0, null, null, null, null, null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HuyYeuCau_LamMoiLucDangHuy_ThanhCongLanLoi_ThongBaoCuaCungShopVanHien(bool loi)
    {
        var (vm, hub) = ThuCongShop7(h => h.Current = Pending7());
        Assert.True(vm.CancelDeleteRequestCommand.CanExecute(null));
        var gate = new TaskCompletionSource();
        hub.CancelGate = () => gate.Task;
        if (loi) hub.CancelError = new InvalidOperationException("delete-request-not-pending");
        var run = vm.CancelDeleteRequestAsync();
        Assert.True(vm.IsDeleteBusy);

        await vm.RefreshShopeeShopsAsync();                                               // Làm mới giữa lúc huỷ
        gate.SetResult();
        await run;

        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.StartsWith(loi ? "Shop Bảy (shop_id 7): Không huỷ được yêu cầu xoá: delete-request-not-pending" : "Shop Bảy (shop_id 7): Đã huỷ yêu cầu xoá.", vm.DeleteMessage);
        if (!loi) Assert.Contains("đã huỷ", vm.DeleteStatusText);
        Assert.False(vm.IsDeleteBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HuyYeuCau_DoiSangShopKhacLucDangHuy_KhongHienThongBaoCuaShopCu(bool loi)
    {
        var (vm, hub) = ThuCongShop7(h => h.Current = Pending7());
        var gate = new TaskCompletionSource();
        hub.CancelGate = () => gate.Task;
        if (loi) hub.CancelError = new InvalidOperationException("delete-request-not-pending");
        var run = vm.CancelDeleteRequestAsync();

        vm.SelectedSyncRow = RowOf(vm, "Shop D tắt");
        gate.SetResult();
        await run;

        Assert.Equal("", vm.DeleteMessage);
        Assert.False(vm.HasDeleteStatus);                                                 // yêu cầu của shop 7 không đổ sang shop 8
        Assert.Contains(loi ? "Shop Bảy (shop_id 7): Không huỷ được yêu cầu xoá" : "Shop Bảy (shop_id 7): Đã huỷ yêu cầu xoá.", vm.LogText);   // chỉ ghi log, không hiện dưới shop 8
    }

    // ─────────────── vòng sửa 1 (X9): tiêu đề, xoá không nhảy, thông báo xoá ───────────────

    [Fact]
    public void SuaNhan_TieuDeChiTietDoiTheo_KhiXoaHetNhanVeMacDinh()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        var seen = new List<string?>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.SyncDetailTitle)) seen.Add(vm.SyncDetailTitle); };
        Assert.Equal("Shop A", vm.SyncDetailTitle);

        vm.Accounts[0].Label = "Tên mới của A";

        Assert.Equal("Tên mới của A", vm.SyncDetailTitle);
        Assert.Contains("Tên mới của A", seen);
        vm.SelectedSyncRow = RowOf(vm, "Shop B");                                         // đổi dòng: tiêu đề theo dòng mới, sửa nhãn dòng CŨ không làm đổi nữa
        vm.Accounts[0].Label = "A lần hai";
        Assert.Equal("Shop B", vm.SyncDetailTitle);
        vm.SelectedSyncRow = null;
        Assert.Equal("Chọn shop bên trái", vm.SyncDetailTitle);
    }

    [Fact]
    public void XoaShopChuaDongBo_BoChonHan_KhongNhaySangShopKe_SelectedVanLaShopKe()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = RowOf(vm, "Shop C");                                         // shop_id 99 chưa đồng bộ: xoá xong không có dòng nhóm 2 nào rơi ra

        vm.DeleteCommand.Execute(null);

        Assert.Equal(["Shop A", "Shop B", "Shop D tắt"], vm.Accounts.Select(a => a.Label));
        Assert.Null(vm.SelectedSyncRow);                                                  // KHÔNG nhảy sang D (shop kế)
        Assert.Null(vm.SelectedHubShop);
        Assert.Same(vm.Accounts[2], vm.Selected);                                         // tab Xuất Excel vẫn chọn shop kế
        Assert.False(vm.IsAppRowSelected);
        Assert.False(vm.DeleteCommand.CanExecute(null));                                  // không có dòng nào chọn → nút khoá, không đụng `Selected` ẩn
    }

    [Fact]
    public async Task ThongBaoYeuCauXoa_KemTenShopVaShopId_BiXoaKhiDoiShop()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub);
        Tick(vm, 1);

        await vm.RequestDeleteAsync();

        Assert.StartsWith("Shop Bảy (shop_id 7): Đã tạo yêu cầu xoá 1 SP", vm.DeleteMessage);
        vm.SelectedSyncRow = RowOf(vm, "Shop D tắt");                                     // đổi sang shop 8
        Assert.Equal("", vm.DeleteMessage);
    }

    // ─────────────── W2: thêm / bật-tắt / xoá / nhập ───────────────

    [Fact]
    public void ThemVaoDanhSach_TuDongNhomHai_TaoShopMoiGanSanChonLuon_ShopHubKhongDoi()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub);
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = HubOnlyRow(vm, 9);
        Tick(vm, 31);
        var hubObj = vm.SelectedHubShop;
        var reads = hub.ProductCalls.Count;
        Assert.False(vm.IsDirty);
        Assert.True(vm.AddHubShopToListCommand.CanExecute(null));

        vm.AddHubShopToListCommand.Execute(null);

        var f = vm.Accounts.Last();
        Assert.Equal("Chỉ có trên Hub", f.Label);
        Assert.Equal("9", f.ShopeeShopId);
        Assert.Same(f, vm.Selected);
        Assert.Same(f, vm.SelectedSyncRow!.Account);
        Assert.True(vm.IsAppRowSelected);
        Assert.DoesNotContain(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 9);       // dòng nhóm 2 mất
        Assert.Same(hubObj, vm.SelectedHubShop);                                          // vẫn đúng shop Hub đó
        Assert.Equal(reads, hub.ProductCalls.Count);
        Assert.True(vm.IsDirty);                                                          // chưa lưu như nút Thêm
        Assert.False(vm.AddHubShopToListCommand.CanExecute(null));
    }

    [Fact]
    public void ChonDongNhomHai_NutXoaBatTatKhoa_KhongTacDongLenSelectedAn()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = HubOnlyRow(vm, 9);
        var hidden = vm.Selected!;
        Assert.Same(vm.Accounts[0], hidden);

        Assert.False(vm.DeleteCommand.CanExecute(null));
        Assert.False(vm.ToggleCommand.CanExecute(null));
        vm.ToggleCommand.Execute(null);                                                   // Execute không kiểm CanExecute: hàm tự chặn
        vm.DeleteCommand.Execute(null);
        vm.PickedShopeeShop = vm.HubShops.Single(h => h.ShopId == 8);                     // ô chọn ẩn nhưng đề phòng

        Assert.True(hidden.Enabled);
        Assert.Equal("7", hidden.ShopeeShopId);
        Assert.Equal(4, vm.Accounts.Count);
        Assert.Empty(_confirms);
        Assert.False(vm.IsDirty);
        Assert.Equal(9, vm.SelectedHubShop!.ShopId);
    }

    [Fact]
    public void ChonDongKhacKhongPhaiSelectedHienTai_NutBatTatChiTacDongDongDangChon()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = RowOf(vm, "Shop B");

        vm.ToggleCommand.Execute(null);

        Assert.False(vm.Accounts[1].Enabled);
        Assert.True(vm.Accounts[0].Enabled);
        Assert.True(RowOf(vm, "Shop B").IsDimmed);                                        // dòng mờ ngay
        Assert.Equal("đang tắt", RowOf(vm, "Shop B").NoteText);
    }

    [Fact]
    public void ThemOManDongBo_ChonDongMoi_CoTheGanShopIdSauDo()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        vm.IsSyncScreen = true;
        Assert.True(vm.AddCommand.CanExecute(null));

        vm.AddCommand.Execute(null);

        var f = vm.Accounts.Last();
        Assert.Equal(5, vm.Accounts.Count);
        Assert.Same(f, vm.Selected);
        Assert.Same(f, vm.SelectedSyncRow!.Account);
        Assert.Null(vm.SelectedHubShop);
        Assert.True(vm.IsDirty);
        Assert.Equal(f, vm.SyncRows[4].Account);                                          // nhóm 1 đứng trước nhóm 2

        f.ShopeeShopId = "9";                                                             // gắn shop 9 → shop Hub đổi theo, dòng 9 rời nhóm 2
        Assert.Equal(9, vm.SelectedHubShop!.ShopId);
        Assert.DoesNotContain(vm.SyncRows, r => r.IsHubOnly && r.Hub!.ShopId == 9);
    }

    private sealed class YesPrompts : IImportPrompts
    {
        public bool ConfirmShops(ShopImportPlan plan) => true;
        public string? PickPasswordFile() => null;
        public OverwriteChoice AskOverwrite(int accounts, int fields) => OverwriteChoice.Cancel;
        public void ShowSummary(string title, string text, bool isError = false) { }
    }

    [Fact]
    public void NhapShopTuBigSeller_ThemXongChonDongMoi()
    {
        StdAccounts();
        var vm = NewVm(StdHub(), prompts: new YesPrompts(), bigSeller: () => [new BigSellerShopInfo("bs1", "BS Một", "Shop Mới Nhập", "SheetX")]);
        vm.IsSyncScreen = true;

        vm.ImportShopsCommand.Execute(null);

        var f = vm.Accounts.Single(a => a.Label == "Shop Mới Nhập");
        Assert.Same(f, vm.Selected);
        Assert.Same(f, vm.SelectedSyncRow!.Account);
        Assert.Contains(vm.SyncRows, r => ReferenceEquals(r.Account, f));
        Assert.Null(vm.SelectedHubShop);
    }

    [Fact]
    public void GoToSyncScreen_VaNutXem_ChonDungDongCuaShopDangChon()
    {
        StdAccounts();
        var vm = NewVm(StdHub());
        vm.Selected = vm.Accounts[3];
        vm.SelectedSyncRow = HubOnlyRow(vm, 9);                                           // màn Đồng bộ đang ở dòng khác
        Assert.Same(vm.Accounts[3], vm.Selected);

        Assert.True(vm.GoToSyncScreenCommand.CanExecute(null));
        vm.GoToSyncScreenCommand.Execute(null);

        Assert.Equal(AppScreen.ShopeeSync, vm.Screen);
        Assert.Same(RowOf(vm, "Shop D tắt"), vm.SelectedSyncRow);
        Assert.Equal(8, vm.SelectedHubShop!.ShopId);

        vm.IsConfigScreen = true;
        vm.Selected = vm.Accounts[0];
        vm.ViewLinkedShopeeShopCommand.Execute(null);
        Assert.Equal(AppScreen.ShopeeSync, vm.Screen);
        Assert.Same(RowOf(vm, "Shop A"), vm.SelectedSyncRow);
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
    }

    // ─────────────── ShowBrowserFeatures = true: giữ màn cũ ───────────────

    [Fact]
    public void BatPhanTrinhDuyet_NutCuHoatDongNhuTruoc_NutDongBoKhongChay()
    {
        StdAccounts();
        var hub = StdHub();
        var vm = NewVm(hub, browser: true);
        vm.Selected = vm.Accounts[3];                                                     // đổi shop ở màn Tài khoản: không kéo thêm lượt đọc Hub nào
        Assert.Empty(hub.ProductCalls);
        Assert.Null(vm.SelectedSyncRow);
        Assert.Null(vm.SelectedHubShop);

        Assert.True(vm.ShowBrowserFeatures);
        Assert.False(vm.ShowExportFeatures);
        Assert.True(vm.AddCommand.CanExecute(null));
        Assert.True(vm.DeleteCommand.CanExecute(null));
        Assert.True(vm.ToggleCommand.CanExecute(null));
        Assert.False(vm.GoToSyncScreenCommand.CanExecute(null));                          // không có tab Đồng bộ
        vm.DeleteCommand.Execute(null);
        Assert.Contains("Thư mục profile Brave", Assert.Single(_confirms));               // câu hỏi bản cũ giữ nguyên
        Assert.Equal(3, vm.Accounts.Count);
        vm.ToggleCommand.Execute(null);                                                   // Selected = dòng kề của shop vừa xoá (D → C)
        Assert.False(vm.Accounts[2].Enabled);
    }

    // ─────────────── JSON cũ không mất trường ───────────────

    [Fact]
    public void SellerAccountsJson_ThemTuNhomHai_SuaNhan_Luu_KhongMatTruongCu()
    {
        var store = NewStore();
        Assert.True(store.Save(new SellerAccountsData
        {
            Accounts =
            [
                new SellerAccount
                {
                    Id = "a1", Label = "Shop A", ShopeeShopId = 7, ShopeePassword = "MatKhau#1", ShopeeLogin = "login.a",
                    Source = new SellerSource { WorkbookPath = @"D:\nguon.xlsx", Sheet = "Áo", FromRow = 3, ToRow = 40 },
                    TemplatePaths = [@"D:\mau\100009.xlsx"],
                },
            ],
        }, browserChecks: false).Saved);
        // Chèn trường lạ (phiên bản sau thêm) ở gốc và ở tài khoản: phải còn nguyên sau khi lưu.
        var root = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        root["truongLaGoc"] = new JsonObject { ["x"] = 1 };
        root["Accounts"]!.AsArray()[0]!.AsObject()["truongLaShop"] = "giu-nguyen";
        File.WriteAllText(FilePath, root.ToJsonString());
        var before = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();

        var vm = NewVm(StdHub());
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = HubOnlyRow(vm, 8);
        vm.AddHubShopToListCommand.Execute(null);                                         // thêm shop từ nhóm 2
        vm.Accounts[0].Label = "Shop A đổi tên";
        Assert.True(vm.TrySave(), string.Join("; ", vm.Errors));

        var after = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        Assert.Equal(2, after["Accounts"]!.AsArray().Count);
        Assert.True(JsonNode.DeepEquals(before["truongLaGoc"], after["truongLaGoc"]));
        var a0Before = before["Accounts"]![0]!.AsObject();
        var a0After = after["Accounts"]![0]!.AsObject();
        foreach (var kv in a0Before)
        {
            if (kv.Key == "Label") continue;
            Assert.True(a0After.ContainsKey(kv.Key), "mất trường " + kv.Key);
            Assert.True(JsonNode.DeepEquals(kv.Value, a0After[kv.Key]), "đổi trường " + kv.Key);
        }
        Assert.Equal("Shop A đổi tên", a0After["Label"]!.GetValue<string>());
        var added = after["Accounts"]![1]!.AsObject();
        Assert.Equal("Shop Tám", added["Label"]!.GetValue<string>());
        Assert.Equal(8, added["ShopeeShopId"]!.GetValue<long>());
    }
}
