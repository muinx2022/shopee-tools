using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// Xoá SP đang bán tiện hơn — phía Product Man: (1) gõ đúng số SP để xác nhận (cả xoá "không bán được" lẫn thủ công) và số đó đi lên Hub làm <c>confirmedCount</c>;
/// (2) từ 09/12/2026 check đơn KHÔNG còn tự xoá: mọi shop (trong hay ngoài vòng check đơn) đều xoá ở cửa sổ xem bằng extension → luôn hiện nút "Mở shop để xoá" (gửi ý định xoá qua pipe) + chữ hướng dẫn "Xoá các SP đã chọn".
/// </summary>
public sealed class MainViewModelXoaTuDongTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-xoatudong-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 3, 0, 0, TimeSpan.Zero);

    public MainViewModelXoaTuDongTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SellerShopProduct P(long id) => new(id, "SP " + id, "SKU" + id, "live", 100000, 100000, 5, null, null, Now, null);

    private (MainViewModel Vm, FakeHub Hub, FakeMoShop Mo, List<(string Q, int N)> Hoi) Setup(Func<string, int, string?>? typed, DateTimeOffset? lastVisit)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }] }, browserChecks: false).Saved);
        var hub = new FakeHub();
        hub.Shops.Add(new SellerShopInfo(7, "Shop Bảy", null, Now, ["live"], new() { ["live"] = 3 }, 0, 0, 1));
        hub.OrdersShops.Add(new SellerShopOrdersShop(1, "Shop A kiểm đơn", "sub.a", LastVisitAt: lastVisit));
        hub.Products[7] = [P(1), P(2), P(3)];
        var mo = new FakeMoShop();
        var hoi = new List<(string, int)>();
        Func<string, int, string?>? t = typed is null ? null : (q, n) => { hoi.Add((q, n)); return typed(q, n); };
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, now: () => Now, delay: (_, _) => Task.CompletedTask, moShop: mo, typedConfirm: t);
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Label == "Shop A");
        foreach (var id in new long[] { 1, 2, 3 }) vm.ShopeeProducts.Single(r => r.ItemId == id).IsSelected = true;      // xoá thủ công (lọc không bán được đang tắt)
        return (vm, hub, mo, hoi);
    }

    [Theory]
    [InlineData("3", 3, true)]
    [InlineData("  3 ", 3, true)]
    [InlineData("03", 3, true)]
    [InlineData("4", 3, false)]
    [InlineData("3.0", 3, false)]
    [InlineData("3 SP", 3, false)]
    [InlineData("-3", 3, false)]
    [InlineData("", 3, false)]
    [InlineData(null, 3, false)]
    [InlineData("0", 0, false)]
    [InlineData("٣", 3, false)]
    public void GoDungSoSp_ChiChapNhanDungSoChuSo(string? typed, int count, bool expected) =>
        Assert.Equal(expected, MainViewModel.GoDungSoSp(typed, count) is not null);

    [Fact]
    public async Task GoDungSo_TaoYeuCau_VaGuiConfirmedCountLenHub()
    {
        var (vm, hub, _, hoi) = Setup((_, n) => n.ToString(), Now.AddHours(-2));

        await vm.RequestDeleteAsync();

        Assert.Single(hoi);
        Assert.Equal(3, hoi[0].N);
        Assert.Single(hub.CreateCalls);
        Assert.Equal([3], hub.ConfirmedCounts);
        Assert.Equal(SellerShopDeleteModes.Manual, hub.CreateCalls[0].Mode);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("ba")]
    [InlineData("")]
    [InlineData(null)]
    public async Task GoSaHoacHuy_KhongTaoYeuCau_BaoRo(string? typed)
    {
        var (vm, hub, _, _) = Setup((_, _) => typed, Now.AddHours(-2));

        await vm.RequestDeleteAsync();

        Assert.Empty(hub.CreateCalls);
        Assert.Contains("chưa tạo yêu cầu", vm.DeleteMessage);
        Assert.False(vm.IsDeleteBusy);
        Assert.Equal(3, vm.SelectedCount);                                                // giữ nguyên lựa chọn để gõ lại
    }

    [Fact]
    public async Task KhongCoHopGoSo_DungHopCoKhong_VanGuiConfirmedCountBangSoSp()
    {
        var (vm, hub, _, _) = Setup(null, Now.AddHours(-2));

        await vm.RequestDeleteAsync();

        Assert.Equal([3], hub.ConfirmedCounts);
    }

    // ─────────────── trong vòng / ngoài vòng check đơn: như nhau ───────────────

    [Theory]
    [InlineData(-2)]         // ghé lần cuối 2 giờ trước = đang trong vòng check đơn: trước đây check đơn tự xoá, nay KHÔNG
    [InlineData(-31)]        // ghé lần cuối quá 30 giờ trước
    [InlineData(null)]       // chưa báo lần nào
    public async Task MoiShop_XoaOCuaSoXemBangExtension_VaHienNutMoShopDeXoa(int? gioTruoc)
    {
        var (vm, _, _, _) = Setup((_, n) => n.ToString(), gioTruoc is { } g ? Now.AddHours(g) : null);

        await vm.RequestDeleteAsync();

        Assert.Contains("Mở list shop trên app check đơn (hoặc bấm \"Mở shop để xoá\")", vm.DeleteRouteLine);
        Assert.Contains("bấm \"Xoá các SP đã chọn\" trên extension", vm.DeleteRouteLine);
        Assert.DoesNotContain("tự xoá", vm.DeleteRouteLine);
        Assert.DoesNotContain("tự xoá", vm.DeleteMessage);
        Assert.Contains("Xoá các SP đã chọn", vm.DeleteMessage);
        Assert.True(vm.ShowOpenShopForDelete);
        Assert.True(vm.OpenShopForDeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task HopXacNhanTaoYeuCau_HuongDanXoaOCuaSoXem_KhongNoiCheckDonTuXoa()
    {
        var (vm, _, _, hoi) = Setup((_, n) => n.ToString(), Now.AddHours(-2));

        await vm.RequestDeleteAsync();

        var cauHoi = Assert.Single(hoi).Q;
        Assert.Contains("Xoá các SP đã chọn", cauHoi);
        Assert.DoesNotContain("check đơn tự xoá", cauHoi);
        Assert.DoesNotContain("khi ghé shop", cauHoi);
    }

    [Fact]
    public async Task MoShopDeXoa_GuiYDinhXoaSp_CuaDungShopDaGhep_CoQuery()
    {
        var (vm, _, mo, _) = Setup((_, n) => n.ToString(), null);
        await vm.RequestDeleteAsync();

        await vm.OpenShopForDeleteCommand.ExecuteAsync(null);

        var open = Assert.Single(mo.Opens);
        Assert.Equal(7, open.SellerShopId);
        Assert.Equal("sub.a", open.OrdersUsername);
        Assert.Equal(MoShopRequest.IntentDeleteProducts, open.Intent);
        Assert.Null(Assert.Single(mo.Queries).Intent);                                    // query vẫn như cũ (không ý định)
    }

    [Fact]
    public async Task NutMoShopThuong_KhongMangYDinh()
    {
        var (vm, _, mo, _) = Setup((_, n) => n.ToString(), null);

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Null(Assert.Single(mo.Opens).Intent);
    }

    [Fact]
    public async Task KhongCoYeuCauPending_KhongHienNutMoShopDeXoa()
    {
        var (vm, _, _, _) = Setup((_, n) => n.ToString(), null);

        Assert.False(vm.ShowOpenShopForDelete);
        Assert.Equal("", vm.DeleteRouteLine);
        await Task.CompletedTask;
    }

    // ─────────────── chữ trạng thái ───────────────

    private static SellerShopDeleteRequestInfo Info(string status, string? claimedBy = null, int? confirmed = 3) =>
        new(5, 7, status, Now, 0, 3, 0, null, null, null, null, null, Mode: SellerShopDeleteModes.Manual, ConfirmedCount: confirmed, ClaimedBy: claimedBy);

    [Fact]
    public void FormatDeleteStatus_Pending_HuongToiCuaSoXem_KhongConNoiCheckDonXoa()
    {
        var cho = MainViewModel.FormatDeleteStatus(Info(SellerShopDeleteStatuses.Pending));
        Assert.DoesNotContain("đang xoá", cho);
        Assert.StartsWith("Đang chờ xoá 3 SP", cho);                         // cách xoá nằm ở dòng DeleteRouteLine, không lặp ở đây
        Assert.Contains("extension đang xoá", MainViewModel.FormatDeleteStatus(Info(SellerShopDeleteStatuses.Pending, "seller-sync:abc")));
        // Yêu cầu cũ do check đơn giữ chỗ (trước 09/12/2026) cũng không còn được gọi là "check đơn đang xoá".
        Assert.DoesNotContain("check đơn", MainViewModel.FormatDeleteStatus(Info(SellerShopDeleteStatuses.Pending, "orders:MAY1")));
    }

    [Fact]
    public void FormatDeleteStatus_Unconfirmed_HuongToiExtensionXacNhanLai_KhongChoCheckDon()
    {
        const string moi = "Đã gửi xoá 3 SP (thủ công) nhưng chưa xác nhận được — mở shop ở cửa sổ xem và dùng extension để xác nhận lại";
        Assert.Equal(moi, MainViewModel.FormatDeleteStatus(Info(SellerShopDeleteStatuses.Unconfirmed)));
        Assert.Equal(moi, MainViewModel.FormatDeleteStatus(Info(SellerShopDeleteStatuses.Unconfirmed, confirmed: null)));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(null)]
    public async Task KhoiTrangThai_Unconfirmed_ChuNhuNhauDuShopTrongVongHayKhong(int? gioTruoc)
    {
        var (vm, hub, _, _) = Setup((_, n) => n.ToString(), gioTruoc is { } g ? Now.AddHours(g) : null);
        hub.Current = Info(SellerShopDeleteStatuses.Unconfirmed);

        await vm.RefreshShopeeProductsAsync();

        Assert.DoesNotContain("chờ check đơn", vm.DeleteStatusText);
        Assert.Contains("dùng extension để xác nhận lại", vm.DeleteStatusText);
    }

    [Fact]
    public async Task LamMoiTrangThaiXoaNen_PendingDoiSangUnconfirmedTrenHub_KhoiTuCapNhat_KhongCanChonLaiShop()
    {
        var (vm, hub, _, _) = Setup((_, n) => n.ToString(), Now.AddHours(-2));
        await vm.RequestDeleteAsync();
        Assert.StartsWith("Đang chờ xoá 3 SP", vm.DeleteStatusText);

        hub.Current = Info(SellerShopDeleteStatuses.Unconfirmed);          // extension đã gửi lệnh xoá rồi báo chưa xác nhận
        await vm.LamMoiTrangThaiXoaNenAsync();

        Assert.Contains("dùng extension để xác nhận lại", vm.DeleteStatusText);
        Assert.False(vm.CanCancelDeleteRequest);

        hub.Current = Info(SellerShopDeleteStatuses.Done) with { DeletedCount = 3, NotDeletedCount = 0, FinishedAt = Now };   // extension xác nhận lại xong
        await vm.LamMoiTrangThaiXoaNenAsync();
        Assert.Contains("đã xoá 3", vm.DeleteStatusText);

        var truoc = vm.DeleteStatusText;
        hub.Current = Info(SellerShopDeleteStatuses.Pending);              // trạng thái cuối (done) không đọc lại nữa
        await vm.LamMoiTrangThaiXoaNenAsync();
        Assert.Equal(truoc, vm.DeleteStatusText);
    }

    // ─────────────── pipe: ý định ───────────────

    [Fact]
    public void MoShopRequest_Intent_ChiGhiKhiCo()
    {
        Assert.DoesNotContain("intent", MoShopWire.SerializeRequest(MoShopRequest.Open(7, "u", "n")));
        Assert.Contains("\"intent\":\"xoa-sp\"", MoShopWire.SerializeRequest(MoShopRequest.Open(7, "u", "n", MoShopRequest.IntentDeleteProducts)));
    }
}
