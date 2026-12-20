using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// Xoá nhiều SP qua check đơn (Bước 3 — Product Man): lựa chọn giữ qua bộ lọc, "Xem đã chọn", gộp với yêu cầu đang chờ, chữ tiến độ.
/// </summary>
public sealed class MainViewModelXoaNhieuTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-xoanhieu-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 3, 0, 0, TimeSpan.Zero);

    public MainViewModelXoaNhieuTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SellerShopProduct P(long id) => new(id, "SP " + id, "SKU" + id, "live", 100000, 100000, 5, null, null, Now, null);

    private (MainViewModel Vm, FakeHub Hub, List<string> Hoi) Setup(SellerShopDeleteRequestInfo? dangCho, Func<string, int, int, KetQuaGopXoa?>? gop, int soSp = 30)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }] }, browserChecks: false).Saved);
        var hub = new FakeHub { Current = dangCho };
        hub.Shops.Add(new SellerShopInfo(7, "Shop Bảy", null, Now, ["live"], new() { ["live"] = soSp }, 0, 0, 1));
        hub.OrdersShops.Add(new SellerShopOrdersShop(1, "Shop A kiểm đơn", "sub.a", LastVisitAt: Now.AddHours(-2)));
        hub.Shops.Add(new SellerShopInfo(8, "Shop Tám", null, Now, ["live"], new() { ["live"] = 1 }, 0, 0, null));
        hub.Products[8] = [P(900)];
        hub.Products[7] = Enumerable.Range(1, soSp).Select(i => P(i)).ToList();
        var hoi = new List<string>();
        Func<string, int, int, KetQuaGopXoa?>? g = gop is null ? null : (q, moi, conLai) => { hoi.Add(q); return gop(q, moi, conLai); };
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, now: () => Now, delay: (_, _) => Task.CompletedTask,
            typedConfirm: (q, n) => { hoi.Add(q); return n.ToString(); }, mergeConfirm: g);
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Label == "Shop A");
        return (vm, hub, hoi);
    }

    private static SellerShopDeleteRequestInfo Cho(int tong, int xong, int conLai, string mode = SellerShopDeleteModes.Manual) =>
        new(800, 7, SellerShopDeleteStatuses.Pending, Now.AddHours(-1), 0, tong, 0, null, null, null, null, null,
            Mode: mode, ConfirmedCount: tong, ClaimedBy: null, DoneCount: xong, RemainingCount: conLai, ProgressAt: Now.AddMinutes(-10));

    [Fact]
    public async Task LuaChon_GiuQuaBoLocSku_DemSpDangAn()
    {
        var (vm, _, _) = Setup(null, null);
        vm.SelectAllUnsoldCommand.Execute(null);
        Assert.Equal(30, vm.SelectedCount);
        Assert.Equal("Đã chọn 30 SP", vm.SelectedCountText);

        vm.ShopeeSkuFilter = "SKU2";                                                       // SKU2, SKU20..SKU29 = 11 SP hiện

        Assert.Equal(30, vm.SelectedCount);                                                // KHÔNG rơi vì bị lọc ẩn
        Assert.Equal("Đã chọn 30 SP (19 đang ẩn do bộ lọc)", vm.SelectedCountText);
        Assert.Equal(11, vm.ShopeeProducts.Count);
        vm.ShopeeSkuFilter = "";
        Assert.Equal("Đã chọn 30 SP", vm.SelectedCountText);
        Assert.All(vm.ShopeeProducts, r => Assert.True(r.IsSelected));                      // quay lại vẫn còn tick
        await Task.CompletedTask;
    }

    [Fact]
    public void LuaChon_CongDonQuaBaLanLocSkuKhacNhau()
    {
        var (vm, _, _) = Setup(null, null);
        foreach (var f in new[] { "SKU1", "SKU2", "SKU3" })
        {
            vm.ShopeeSkuFilter = f;
            vm.SelectAllUnsoldCommand.Execute(null);                                       // chỉ chọn các dòng đang hiện của lần lọc này
        }

        Assert.Equal(24, vm.SelectedCount);                                                // SKU1 (11) + SKU2 (11) + SKU3 (2), không trùng
        vm.ShopeeSkuFilter = "";
        Assert.Equal("Đã chọn 24 SP", vm.SelectedCountText);
    }

    [Fact]
    public void XemDaChon_ChiHienSpDaChon_BoTickDuoc_ThoatVeLuoiThuong()
    {
        var (vm, _, _) = Setup(null, null);
        vm.ShopeeSkuFilter = "SKU1";                                                       // SKU1, SKU10..SKU19 = 11 SP
        vm.SelectAllUnsoldCommand.Execute(null);
        vm.ShopeeSkuFilter = "SKU3";                                                       // SKU3, SKU30 = 2 SP; 11 đã chọn nằm ngoài
        Assert.Equal("Đã chọn 11 SP (11 đang ẩn do bộ lọc)", vm.SelectedCountText);

        vm.ChiXemDaChon = true;

        Assert.Equal(11, vm.ShopeeProducts.Count);                                         // bất kể ô lọc SKU
        Assert.All(vm.ShopeeProducts, r => Assert.True(r.IsSelected));
        Assert.Equal("Đã chọn 11 SP", vm.SelectedCountText);
        vm.ShopeeProducts.First().IsSelected = false;                                      // bỏ tick ngay trong chế độ xem
        Assert.Equal(10, vm.SelectedCount);

        vm.ChiXemDaChon = false;
        Assert.Equal(2, vm.ShopeeProducts.Count);                                          // về lưới SKU3
        Assert.Equal("Đã chọn 10 SP (10 đang ẩn do bộ lọc)", vm.SelectedCountText);
    }

    [Fact]
    public void XemDaChon_HetChon_TuThoat()
    {
        var (vm, _, _) = Setup(null, null);
        vm.SelectAllUnsoldCommand.Execute(null);
        vm.ChiXemDaChon = true;

        vm.ClearUnsoldSelectionCommand.Execute(null);

        Assert.False(vm.ChiXemDaChon);
        Assert.NotEmpty(vm.ShopeeProducts);                                                // lưới thường dựng lại
        Assert.Equal(0, vm.SelectedCount);
    }

    [Fact]
    public void LuaChon_DoiShop_VanXoaHet()
    {
        var (vm, hub, _) = Setup(null, null);
        vm.SelectAllUnsoldCommand.Execute(null);
        Assert.Equal(30, vm.SelectedCount);

        vm.SelectedHubShop = vm.HubShops.First(s => s.ShopId == 8);

        Assert.Equal(0, vm.SelectedCount);
    }

    [Fact]
    public async Task Gop_ThemVaoYeuCauDangCho_GoTong_GuiMergeWithPending()
    {
        var (vm, hub, hoi) = Setup(Cho(150, 90, 60), (_, moi, conLai) => new KetQuaGopXoa(true, (moi + conLai).ToString()));
        Assert.Equal(60, vm.SoConLaiCoTheGop(SellerShopDeleteModes.Manual));
        vm.ShopeeSkuFilter = "SKU2";
        vm.SelectAllUnsoldCommand.Execute(null);                                           // 11 SP
        vm.ShopeeSkuFilter = "";

        await vm.RequestDeleteAsync();

        Assert.Single(hub.CreateCalls);
        Assert.Equal([71], hub.ConfirmedCounts);                                           // 11 mới + 60 còn lại
        Assert.Equal([true], hub.MergeFlags);
        Assert.Equal(11, hub.CreateCalls[0].Ids.Count);                                    // chỉ phần MỚI
        Assert.Contains("còn 60/150 SP", hoi.Single());
        Assert.Contains("Đã gộp vào yêu cầu đang chờ", vm.DeleteMessage);
    }

    [Fact]
    public async Task Gop_GoSaiTong_KhongTaoGi()
    {
        var (vm, hub, _) = Setup(Cho(150, 90, 60), (_, moi, _) => new KetQuaGopXoa(true, moi.ToString()));    // gõ số mới thay vì tổng
        vm.SelectAllUnsoldCommand.Execute(null);

        await vm.RequestDeleteAsync();

        Assert.Empty(hub.CreateCalls);
        Assert.Contains("chưa tạo yêu cầu", vm.DeleteMessage);
        Assert.Equal(30, vm.SelectedCount);
    }

    [Fact]
    public async Task TaoMoi_HuyPhanConLai_GoSoSpMoi_KhongGop()
    {
        var (vm, hub, _) = Setup(Cho(150, 90, 60), (_, moi, _) => new KetQuaGopXoa(false, moi.ToString()));
        vm.SelectAllUnsoldCommand.Execute(null);

        await vm.RequestDeleteAsync();

        Assert.Equal([30], hub.ConfirmedCounts);
        Assert.Equal([false], hub.MergeFlags);
    }

    [Fact]
    public async Task Huy_HopGop_KhongTaoGi()
    {
        var (vm, hub, _) = Setup(Cho(150, 90, 60), (_, _, _) => null);
        vm.SelectAllUnsoldCommand.Execute(null);

        await vm.RequestDeleteAsync();

        Assert.Empty(hub.CreateCalls);
    }

    [Fact]
    public async Task KhongCoPhanConLai_HoacKhacCheDo_KhongHoiGop()
    {
        var (vm, hub, hoi) = Setup(Cho(150, 150, 0), (_, _, _) => throw new InvalidOperationException("không được hỏi gộp"));
        Assert.Null(vm.SoConLaiCoTheGop(SellerShopDeleteModes.Manual));
        vm.SelectAllUnsoldCommand.Execute(null);
        await vm.RequestDeleteAsync();
        Assert.Equal([false], hub.MergeFlags);
        Assert.Equal([30], hub.ConfirmedCounts);

        var (vm2, _, _) = Setup(Cho(150, 90, 60, SellerShopDeleteModes.Unsold), (_, _, _) => null);
        Assert.Null(vm2.SoConLaiCoTheGop(SellerShopDeleteModes.Manual));                  // khác chế độ ⇒ Hub sẽ 409 merge-mode-mismatch, không đề nghị gộp
        Assert.Equal(60, vm2.SoConLaiCoTheGop(null));
        Assert.Empty(hoi.Where(q => q.Contains("chưa xong")));
    }

    [Fact]
    public async Task HubCuKhongBaoSoConLai_KhongHoiGop()
    {
        var cu = Cho(150, 0, 0) with { RemainingCount = null, DoneCount = null, ProgressAt = null };
        var (vm, hub, _) = Setup(cu, (_, _, _) => throw new InvalidOperationException("không được hỏi gộp"));
        Assert.Null(vm.SoConLaiCoTheGop(SellerShopDeleteModes.Manual));
        vm.SelectAllUnsoldCommand.Execute(null);
        await vm.RequestDeleteAsync();
        Assert.Single(hub.CreateCalls);
    }

    [Fact]
    public void ChuTienDo_DangXoaDan_HuongToiCuaSoXem()
    {
        var text = MainViewModel.FormatDeleteStatus(Cho(150, 100, 50));
        Assert.StartsWith("Đang xoá dần (thủ công): đã xoá 100/150, còn 50", text);
        Assert.Contains("bấm \"Xoá các SP đã chọn\" để xoá tiếp", text);
        Assert.DoesNotContain("lượt ghé shop", text);

        var chuaTienDo = MainViewModel.FormatDeleteStatus(Cho(150, 0, 150) with { DoneCount = null, ProgressAt = null });
        Assert.StartsWith("Đang chờ xoá 150 SP", chuaTienDo);                               // chưa có tiến độ ⇒ chữ cũ
    }

    [Fact]
    public async Task NhipNen_LamMoiTrangThai_ThayTienDoMoi()
    {
        var (vm, hub, _) = Setup(Cho(150, 50, 100), null);
        Assert.Contains("đã xoá 50/150", vm.DeleteStatusText);

        hub.Current = Cho(150, 100, 50);
        await vm.LamMoiTrangThaiXoaNenAsync();

        Assert.Contains("đã xoá 100/150, còn 50", vm.DeleteStatusText);
    }

    [Fact]
    public void CheckAll_ChonVaBoChonTatCaDongTrongLuoi_KeCaNhieuTrang()
    {
        var (vm, _, _) = Setup(null, null, soSp: 120);
        vm.ShopeePageSize = 50;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(false, vm.CheckAll);
        Assert.True(vm.CanCheckAll);

        vm.CheckAll = true;                                                                // chọn tất cả 120 SP (3 trang)
        Assert.Equal(true, vm.CheckAll);
        Assert.Equal(120, vm.SelectedCount);
        Assert.All(vm.ShopeeProducts, r => Assert.True(r.IsSelected));
        Assert.Contains(nameof(vm.CheckAll), changed);

        vm.NextPageCommand.Execute(null);                                                  // sang trang 2: vẫn chọn hết
        Assert.Equal(true, vm.CheckAll);
        Assert.All(vm.ShopeeProducts, r => Assert.True(r.IsSelected));

        vm.ShopeeProducts[0].IsSelected = false;                                           // bỏ tick 1 dòng → trạng thái một phần (null)
        Assert.Null(vm.CheckAll);
        Assert.Equal(119, vm.SelectedCount);

        vm.CheckAll = null;                                                                // gán null (một phần) → chọn lại tất cả
        Assert.Equal(true, vm.CheckAll);
        Assert.Equal(120, vm.SelectedCount);
        Assert.All(vm.ShopeeProducts, r => Assert.True(r.IsSelected));

        vm.CheckAll = false;                                                               // bỏ chọn tất cả
        Assert.Equal(false, vm.CheckAll);
        Assert.Equal(0, vm.SelectedCount);
        Assert.All(vm.ShopeeProducts, r => Assert.False(r.IsSelected));
    }

    [Fact]
    public void CheckAll_BoChonTrongBoLoc_GiuNguyenSpDaChonDangAn()
    {
        var (vm, _, _) = Setup(null, null, soSp: 30);

        vm.ShopeeSkuFilter = "SKU1";                                                       // 11 SP
        vm.CheckAll = true;
        Assert.Equal(true, vm.CheckAll);
        Assert.Equal(11, vm.SelectedCount);

        vm.ShopeeSkuFilter = "SKU2";                                                       // 11 SP khác, chưa chọn dòng nào trong lưới này
        Assert.Equal(false, vm.CheckAll);
        Assert.Equal(11, vm.SelectedCount);

        vm.CheckAll = true;                                                                // chọn thêm 11 SP SKU2
        Assert.Equal(true, vm.CheckAll);
        Assert.Equal(22, vm.SelectedCount);

        vm.CheckAll = false;                                                               // bỏ chọn chỉ lưới SKU2, giữ nguyên 11 SP SKU1 đang ẩn
        Assert.Equal(false, vm.CheckAll);
        Assert.Equal(11, vm.SelectedCount);
        Assert.Equal("Đã chọn 11 SP (11 đang ẩn do bộ lọc)", vm.SelectedCountText);

        vm.ShopeeSkuFilter = "";                                                           // 30 SP: 11 đã chọn → một phần (null)
        Assert.Null(vm.CheckAll);
    }

    [Fact]
    public void CheckAll_ChiTinhDongTickDuoc_KhoaKhiKhongCoDongTickDuoc()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "mix.json"), Path.Combine(_dir, "mix-p"));
        Assert.True(store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "a1", Label = "Shop Mix", ShopeeShopId = 7 }] }, browserChecks: false).Saved);
        var hub = new FakeHub();
        hub.Shops.Add(new SellerShopInfo(7, "Shop Mix", null, Now, ["live", "draft"], new() { ["live"] = 2, ["draft"] = 2 }, 1, 0, null));
        hub.Products[7] =
        [
            P(1), P(2),
            new(3, "Nháp 1", "D1", "draft", 100000, 100000, 5, null, null, Now, null),
            new(4, "Nháp 2", "D2", "draft", 100000, 100000, 5, null, null, Now, null),
            new(5, "Đã mất", "G1", "live", 100000, 100000, 5, null, null, Now, Now),
        ];
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, now: () => Now, delay: (_, _) => Task.CompletedTask);
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Label == "Shop Mix");
        vm.IsShopeeTabAll = true;                                                          // 2 live (tick được) + 2 draft (không tick được)

        Assert.Equal(4, vm.ShopeeProducts.Count);
        Assert.Equal(false, vm.CheckAll);
        vm.CheckAll = true;                                                                // chỉ chọn 2 dòng live, CheckAll phải lên true (không kẹt ở null)
        Assert.Equal(true, vm.CheckAll);
        Assert.Equal(2, vm.SelectedCount);
        Assert.Equal([1L, 2L], vm.ShopeeProducts.Where(r => r.IsSelected).Select(r => r.ItemId));

        vm.IsShopeeTabDraft = true;                                                        // không có dòng nào tick được → khoá
        Assert.Equal(false, vm.CheckAll);
        Assert.False(vm.CanCheckAll);
        vm.CheckAll = true;
        Assert.Equal(false, vm.CheckAll);
        Assert.Equal(2, vm.SelectedCount);                                                 // 2 SP live ở tab khác vẫn giữ nguyên, không thêm SP nháp
    }
}
