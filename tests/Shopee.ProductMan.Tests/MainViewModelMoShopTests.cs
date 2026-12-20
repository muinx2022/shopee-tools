using System.Net.Http;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// Plan 2026-12-01 W4/W5 — nút "Mở shop" trên ViewModel, client pipe GIẢ (<see cref="FakeMoShop"/>, không chạm pipe thật) + Hub giả: bật theo shop_id, đúng chuỗi
/// query → (xác nhận) → open, message từng mã, một lượt một lúc, đổi dòng không huỷ lượt đang chạy, tắt app không treo.
/// </summary>
public sealed class MainViewModelMoShopTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-moshop-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);
    private readonly List<string> _confirms = [];

    /// <summary>Việc chạy NGAY khi hộp xác nhận mở (dựng "user đổi dòng / sửa shop_id lúc hộp xác nhận đang mở").</summary>
    private Action? _onConfirm;

    public MainViewModelMoShopTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SellerShopInfo Shop(long id, string name, long? ordersShop = null) =>
        new(id, name, null, Now, ["live"], new() { ["live"] = 1 }, 0, 0, ordersShop);

    /// <summary>Shop trong danh sách: A→7 (đã ghép shop check đơn 1), B chưa gắn. Hub: 7, 9 (chưa thêm).</summary>
    private (MainViewModel Vm, FakeMoShop Mo, FakeHub Hub) Setup(bool confirm = true, Action<FakeHub>? prep = null)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData
        {
            Accounts =
            [
                new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 },
                new SellerAccount { Id = "a2", Label = "Shop B" },
            ],
        }, browserChecks: false).Saved);
        var hub = new FakeHub();
        hub.Shops.Add(Shop(7, "Shop Bảy", ordersShop: 1));
        hub.Shops.Add(Shop(9, "Chỉ có trên Hub"));
        hub.OrdersShops.Add(new SellerShopOrdersShop(1, "Shop A kiểm đơn", "sub.a"));
        var mo = new FakeMoShop();
        prep?.Invoke(hub);
        var vm = new MainViewModel(store, a => a(), q => { _confirms.Add(q); _onConfirm?.Invoke(); return confirm; }, showBrowserFeatures: false, shopeeShops: hub,
            now: () => Now, delay: (_, _) => Task.CompletedTask, moShop: mo);
        return (vm, mo, hub);
    }

    private static MoShopResult Ok(string? entry = "subacc", string? account = "sub.a", bool stops = false, bool closes = false, string msg = "",
        string? pendingRun = null, bool? running = null) =>
        new(true, MoShopCodes.Ok, msg, entry, account, stops, closes, PendingRun: pendingRun, Running: running);

    // ─────────────── bật / khoá ───────────────

    [Fact]
    public void NutBatKhiDongCoShopIdHopLe_KhoaKhiChuaGanHoacChuaChon()
    {
        var (vm, _, _) = Setup();
        Assert.True(vm.OpenShopCommand.CanExecute(null));                                 // A: shop_id 7

        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Label == "Shop B");       // chưa gắn
        Assert.False(vm.OpenShopCommand.CanExecute(null));

        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.IsHubOnly);                        // dòng nhóm 2 có shop_id (của Hub)
        Assert.True(vm.OpenShopCommand.CanExecute(null));

        vm.SelectedSyncRow = null;
        Assert.False(vm.OpenShopCommand.CanExecute(null));

        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Label == "Shop B");
        vm.Accounts[1].ShopeeShopId = "55";                                               // gõ shop_id → bật ngay (chưa đồng bộ cũng mở được)
        Assert.True(vm.OpenShopCommand.CanExecute(null));
        vm.Accounts[1].ShopeeShopId = "abc";
        Assert.False(vm.OpenShopCommand.CanExecute(null));
        vm.Accounts[1].ShopeeShopId = "0";
        Assert.False(vm.OpenShopCommand.CanExecute(null));
    }

    [Fact]
    public async Task KhongCoClient_MacDinh_BaoMoAppCheckDon_KhongChamPipeThat()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "b.json"), Path.Combine(_dir, "q"));
        store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }] }, browserChecks: false);
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false);   // không tiêm client

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.StartsWith("Shop A (shop_id 7): Mở app Shopee Check Đơn rồi bấm lại.", vm.OpenShopResultText);
    }

    // ─────────────── query → open ───────────────

    [Fact]
    public async Task Bam_QueryRoiOpen_YeuCauMangShopIdVaShopCheckDonDaGhep()
    {
        var (vm, mo, _) = Setup();

        await vm.OpenShopCommand.ExecuteAsync(null);

        var q = Assert.Single(mo.Queries);
        var o = Assert.Single(mo.Opens);
        Assert.Equal(("query", 7L, "sub.a", "Shop A kiểm đơn"), (q.Op, q.SellerShopId, q.OrdersUsername, q.OrdersName));   // lấy từ shop check đơn đã ghép trên Hub
        Assert.Equal(("open", 7L, "sub.a", "Shop A kiểm đơn"), (o.Op, o.SellerShopId, o.OrdersUsername, o.OrdersName));
        Assert.Empty(_confirms);                                                          // không dừng check đơn / đóng cửa sổ → không hỏi
        Assert.StartsWith("Shop A (shop_id 7): ", vm.OpenShopResultText);
        Assert.False(vm.IsOpeningShop);
        Assert.Equal("", vm.OpenShopProgressText);
        Assert.True(vm.OpenShopCommand.CanExecute(null));
    }

    [Fact]
    public async Task ShopChuaGhepShopCheckDon_GuiNullChoUsernameVaTen()
    {
        var (vm, mo, _) = Setup();
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.IsHubOnly);                        // shop 9 chưa ghép

        await vm.OpenShopCommand.ExecuteAsync(null);

        var q = Assert.Single(mo.Queries);
        Assert.Equal((9L, (string?)null, (string?)null), (q.SellerShopId, q.OrdersUsername, q.OrdersName));
    }

    [Fact]
    public async Task LoiVao_HienSauQuery_VaChiChoDungShopDo()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(Ok("subacc", "sub.a"));
        Assert.Equal("", vm.OpenShopEntryText);                                           // chưa hỏi lần nào

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Equal("Lối vào: qua tài khoản phụ sub.a", vm.OpenShopEntryText);
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.IsHubOnly);                        // shop khác: không hiện lối vào của shop 7
        Assert.Equal("", vm.OpenShopEntryText);
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Label == "Shop A");
        Assert.Equal("Lối vào: qua tài khoản phụ sub.a", vm.OpenShopEntryText);

        mo.OnQuery = (_, _) => Task.FromResult(Ok(MoShopResult.EntryDirect, "Shop A"));
        await vm.OpenShopCommand.ExecuteAsync(null);
        Assert.StartsWith("Lối vào: trực tiếp", vm.OpenShopEntryText);
    }

    [Theory]
    [InlineData(MoShopCodes.NotFound)]
    [InlineData(MoShopCodes.Ambiguous)]
    [InlineData(MoShopCodes.WrongShop)]
    [InlineData(MoShopCodes.Busy)]
    [InlineData(MoShopCodes.Flash)]
    [InlineData(MoShopCodes.Error)]
    public async Task QueryBaoKhongMoDuoc_HienMessage_KhongOpen_KhongHoi(string code)
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(new MoShopResult(false, code, "Lý do của server cho " + code));

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Empty(mo.Opens);
        Assert.Empty(_confirms);
        Assert.Equal("Shop A (shop_id 7): Lý do của server cho " + code + MoShopSuffix(code), vm.OpenShopResultText);
        Assert.True(vm.OpenShopResultIsProblem);
        Assert.False(vm.IsOpeningShop);
    }

    private static string MoShopSuffix(string code) =>
        code == MoShopCodes.WrongShop ? " App đã không dùng cửa sổ đó — đừng xoá SP ở đó; kiểm lại shop_id và ghép shop check đơn." : "";

    [Fact]
    public async Task KhongNoiDuocAppCheckDon_HienDungCauHuongDan_KhongOpen()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Equal("Shop A (shop_id 7): Mở app Shopee Check Đơn rồi bấm lại.", vm.OpenShopResultText);
        Assert.Empty(mo.Opens);
        Assert.True(vm.OpenShopResultIsProblem);
    }

    // ─────────────── xác nhận ───────────────

    [Theory]
    [InlineData(true, false, "DỪNG")]
    [InlineData(false, true, "ĐÓNG")]
    [InlineData(true, true, "DỪNG")]
    public async Task Ok_NeuDungCheckDonHoacDongCuaSo_HoiXacNhanNoiRoHauQua(bool stops, bool closes, string keyword)
    {
        var (vm, mo, _) = Setup(confirm: true);
        mo.OnQuery = (_, _) => Task.FromResult(Ok(stops: stops, closes: closes));

        await vm.OpenShopCommand.ExecuteAsync(null);

        var q = Assert.Single(_confirms);
        Assert.Contains(keyword, q);
        Assert.Contains("Shop A (shop_id 7)", q);
        if (stops) Assert.Contains("Check đơn đang chạy sẽ DỪNG", q);
        if (closes) Assert.Contains("sẽ bị ĐÓNG", q);
        Assert.Single(mo.Opens);                                                          // đồng ý → mới open
    }

    [Fact]
    public async Task KhongXacNhan_KhongOpen_GhiDaHuy()
    {
        var (vm, mo, _) = Setup(confirm: false);
        mo.OnQuery = (_, _) => Task.FromResult(Ok(stops: true));

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Single(_confirms);
        Assert.Empty(mo.Opens);
        Assert.Contains("đã huỷ", vm.OpenShopResultText);
        Assert.False(vm.IsOpeningShop);
        Assert.True(vm.OpenShopCommand.CanExecute(null));
    }

    // ─────────────── vòng sửa 1 (X5): đổi dòng / sửa shop_id lúc query treo hoặc lúc hộp xác nhận mở ───────────────

    [Fact]
    public async Task DoiDongLucQueryTreo_OpenVanGuiDungShopDaHoi_KemUsernameDaChup()
    {
        var (vm, mo, _) = Setup();
        var query = new TaskCompletionSource<MoShopResult>();
        mo.OnQuery = (_, _) => query.Task;
        var run = vm.OpenShopCommand.ExecuteAsync(null);

        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.IsHubOnly);                        // user sang shop 9 trong lúc query treo
        query.SetResult(Ok());
        await run;

        var o = Assert.Single(mo.Opens);
        Assert.Equal((7L, "sub.a", "Shop A kiểm đơn"), (o.SellerShopId, o.OrdersUsername, o.OrdersName));   // shop 7, không phải 9; ghép của shop 7
        Assert.StartsWith("Shop A (shop_id 7): ", vm.OpenShopResultText);
    }

    [Fact]
    public async Task DoiDongLucHopXacNhanMo_OpenVanGuiDungShopDaHoi()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(Ok(stops: true));
        _onConfirm = () => vm.SelectedSyncRow = vm.SyncRows.Single(r => r.IsHubOnly);

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Equal(7, Assert.Single(mo.Opens).SellerShopId);
        Assert.Contains("Shop A (shop_id 7)", Assert.Single(_confirms));
    }

    [Fact]
    public async Task SuaShopIdLucQueryTreo_KhongGuiOpen_BaoShopIdVuaDoi()
    {
        var (vm, mo, _) = Setup();
        var query = new TaskCompletionSource<MoShopResult>();
        mo.OnQuery = (_, _) => query.Task;
        var run = vm.OpenShopCommand.ExecuteAsync(null);

        vm.Accounts[0].ShopeeShopId = "9";                                                // shop_id của CHÍNH dòng đang hỏi bị sửa
        query.SetResult(Ok(stops: true));
        await run;

        Assert.Empty(mo.Opens);
        Assert.Empty(_confirms);                                                          // câu trả lời của query đã cũ: không hỏi xác nhận về nó
        Assert.Equal("Shop A (shop_id 7): shop_id vừa đổi, bấm lại.", vm.OpenShopResultText);
        Assert.True(vm.OpenShopResultIsProblem);
        Assert.False(vm.IsOpeningShop);
        Assert.True(vm.OpenShopCommand.CanExecute(null));
    }

    [Fact]
    public async Task SuaShopIdLucHopXacNhanMo_KhongGuiOpen_BaoShopIdVuaDoi()
    {
        var (vm, mo, _) = Setup(confirm: true);
        mo.OnQuery = (_, _) => Task.FromResult(Ok(closes: true));
        _onConfirm = () => vm.Accounts[0].ShopeeShopId = "9";

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Single(_confirms);
        Assert.Empty(mo.Opens);
        Assert.Equal("Shop A (shop_id 7): shop_id vừa đổi, bấm lại.", vm.OpenShopResultText);
        Assert.False(vm.IsOpeningShop);
    }

    [Fact]
    public async Task SuaShopIdRoiGoLaiDungGiaTriCu_TrongLucHoi_VanMo()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(Ok(stops: true));
        _onConfirm = () => { vm.Accounts[0].ShopeeShopId = "55"; vm.Accounts[0].ShopeeShopId = "7"; };    // gõ rồi gõ lại đúng giá trị cũ

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Equal(7, Assert.Single(mo.Opens).SellerShopId);
    }

    // ─────────────── vòng sửa 1 (X8): đã ghép mà chưa tra được shop check đơn → không gọi pipe ───────────────

    [Fact]
    public async Task DanhSachShopCheckDonTaiLoi_DaGhep_KhongGoiPipe_TaiLaiDuocThiGoiBinhThuong()
    {
        var (vm, mo, hub) = Setup();
        vm.OrdersShops.Clear();                                                           // như lúc mở app mà lần tải đầu hỏng (lỗi giữ danh sách cũ = rỗng)
        hub.OrdersShopsError = new HttpRequestException("Hub 503");
        await vm.RefreshShopeeShopsAsync();

        await vm.OpenShopCommand.ExecuteAsync(null);
        Assert.Empty(mo.Queries);

        hub.OrdersShopsError = null;                                                      // bấm Làm mới thành công
        await vm.RefreshShopeeShopsAsync();
        await vm.OpenShopCommand.ExecuteAsync(null);
        var q = Assert.Single(mo.Queries);
        Assert.Equal(("sub.a", "Shop A kiểm đơn"), (q.OrdersUsername, q.OrdersName));
    }

    [Fact]
    public async Task KhongGhepShopCheckDon_VanGoiPipeVoiNull_KhongBiChanNham()
    {
        var (vm, mo, hub) = Setup();
        hub.OrdersShops.Clear();
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.IsHubOnly);                        // shop 9: Hub không ghép

        await vm.OpenShopCommand.ExecuteAsync(null);

        var q = Assert.Single(mo.Queries);
        Assert.Equal((9L, (string?)null, (string?)null), (q.SellerShopId, q.OrdersUsername, q.OrdersName));
    }

    // ─────────────── vòng sửa 1 (X9): câu chữ ───────────────

    [Theory]
    [InlineData(MoShopCodes.Ok)]
    [InlineData(MoShopCodes.OpenedUnverified)]
    [InlineData(MoShopCodes.Highlighted)]
    [InlineData(MoShopCodes.AtPicker)]
    public void CuaSoConLai_VaCheckDonDangDung_NhacCheckDonConDungToiKhiDongCuaSo(string code)
    {
        var with = MainViewModel.DescribeMoShop(new MoShopResult(true, code, "", "subacc", "sub.a", StopsCheck: true), "X");
        var without = MainViewModel.DescribeMoShop(new MoShopResult(true, code, "", "subacc", "sub.a", StopsCheck: false), "X");
        var serverSaid = MainViewModel.DescribeMoShop(new MoShopResult(true, code, "Check đơn đang dừng.", "subacc", "sub.a", StopsCheck: true), "X");

        Assert.Contains("Check đơn vẫn dừng cho tới khi bạn đóng cửa sổ Brave", with);
        Assert.DoesNotContain("Check đơn vẫn dừng", without);
        Assert.DoesNotContain("Check đơn vẫn dừng", serverSaid);                          // server đã nói thì không nhắc lặp
    }

    [Theory]
    [InlineData(MoShopCodes.WrongShop)]
    [InlineData(MoShopCodes.Busy)]
    [InlineData(MoShopCodes.NotFound)]
    public void CuaSoKhongConLai_KhongNhacCheckDonDung(string code) =>
        Assert.DoesNotContain("Check đơn vẫn dừng", MainViewModel.DescribeMoShop(new MoShopResult(false, code, "", "subacc", "sub.a", StopsCheck: true), "X"));

    [Fact]
    public void WrongShop_TheoLoiVao_VaoThangNoiCuaSoDangOShopKhac_QuaTaiKhoanPhuNoiDaKhongDung()
    {
        var direct = MainViewModel.DescribeMoShop(new MoShopResult(false, MoShopCodes.WrongShop, "", MoShopResult.EntryDirect, "Shop A"), "X");
        var sub = MainViewModel.DescribeMoShop(new MoShopResult(false, MoShopCodes.WrongShop, "", MoShopResult.EntrySubAccount, "sub.a"), "X");
        var directServer = MainViewModel.DescribeMoShop(new MoShopResult(false, MoShopCodes.WrongShop, "Câu server.", MoShopResult.EntryDirect, "Shop A"), "X");

        Assert.Contains("ĐANG ở shop khác", direct);
        Assert.Contains("vẫn mở", direct);
        Assert.Contains("đừng xoá SP", direct);
        Assert.DoesNotContain("App đã không dùng cửa sổ đó", direct);
        Assert.Contains("App đã không dùng cửa sổ đó", sub);
        Assert.DoesNotContain("ĐANG ở shop khác", sub);
        Assert.Contains("Câu server.", directServer);                                     // vẫn ưu tiên message server
        Assert.Contains("vẫn mở", directServer);
    }

    [Fact]
    public void NotRunning_ConLyDoThiNoiKemLyDo_KhongLyDoThiGiuCauCu()
    {
        var plain = MainViewModel.DescribeMoShop(MoShopResult.Local(MoShopCodes.NotRunning, ""), "X");
        var perm = MainViewModel.DescribeMoShop(MoShopResult.Local(MoShopCodes.NotRunning, "module check đơn chưa dựng được"), "X");

        Assert.Equal("Mở app Shopee Check Đơn rồi bấm lại.", plain);
        Assert.Equal("Mở app Shopee Check Đơn rồi bấm lại, hoặc module check đơn chưa dựng được.", perm);
    }

    // ─────────────── vòng sửa 2 (Z7): hộp xác nhận hiện message của query ───────────────

    [Fact]
    public async Task HopXacNhan_HienMessageCuaQuery_DaLamSachDongMoi()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(Ok(stops: true, msg: "Check đơn đang hẹn chạy lại lúc 14:30.\r\nNếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng;\n\tđóng sớm hơn thì vẫn chạy lúc 14:30."));

        await vm.OpenShopCommand.ExecuteAsync(null);

        var hoi = Assert.Single(_confirms);
        var dong = Assert.Single(hoi.Split('\n'), l => l.StartsWith("• App check đơn nói: ", StringComparison.Ordinal));   // MỘT dòng (không còn xuống dòng bên trong)
        Assert.Equal("• App check đơn nói: Check đơn đang hẹn chạy lại lúc 14:30. Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy lúc 14:30.", dong);
    }

    [Fact]
    public async Task HopXacNhan_MessageRongThiKhongCoDongThongBao_MessageDaiBiCatBon_Tram()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(Ok(stops: true, msg: ""));
        await vm.OpenShopCommand.ExecuteAsync(null);
        Assert.DoesNotContain("App check đơn nói", Assert.Single(_confirms));

        _confirms.Clear();
        mo.OnQuery = (_, _) => Task.FromResult(Ok(stops: true, msg: new string('x', 1000)));
        await vm.OpenShopCommand.ExecuteAsync(null);
        var dong = Assert.Single(Assert.Single(_confirms).Split('\n'), l => l.StartsWith("• App check đơn nói: ", StringComparison.Ordinal));
        var phan = dong["• App check đơn nói: ".Length..];
        Assert.Equal(400, phan.Length);
        Assert.EndsWith("…", phan);
    }

    [Fact]
    public void CleanServerMessage_KyTuDieuKhienVaKhoangTrangNhieu_ThanhMotDauCach_GioiHanDung()
    {
        Assert.Equal("a b c d", MainViewModel.CleanServerMessage("  a\r\nb\t\tc\u2028d \n "));
        Assert.Equal("", MainViewModel.CleanServerMessage(null));
        Assert.Equal("", MainViewModel.CleanServerMessage(" \n\t "));
        Assert.Equal(new string('x', 400), MainViewModel.CleanServerMessage(new string('x', 400)));                 // đúng 400: giữ nguyên
        var cat = MainViewModel.CleanServerMessage(new string('x', 401));
        Assert.Equal(400, cat.Length);
        Assert.EndsWith("…", cat);
        Assert.Equal("ab…", MainViewModel.CleanServerMessage("abcdef", 3));
    }

    // ─────────────── vòng sửa 3 (N11): hộp xác nhận đọc pendingRun / running ───────────────

    private async Task<string> HopXacNhanCua(MoShopResult query)
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(query);
        await vm.OpenShopCommand.ExecuteAsync(null);
        return Assert.Single(_confirms);
    }

    private const string CauDung = "Check đơn đang chạy sẽ DỪNG";
    private const string CauHen = "Check đơn đang hẹn chạy lại lúc 14:30. Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy lúc 14:30.";

    [Fact]
    public async Task HopXacNhan_ChiCoLuotHen_ThayCauDungBangCauGioHen()
    {
        var hoi = await HopXacNhanCua(Ok(stops: true, pendingRun: "14:30", running: false));

        Assert.DoesNotContain(CauDung, hoi);
        Assert.DoesNotContain("DỪNG", hoi);
        Assert.Contains(CauHen, hoi);
    }

    [Theory]
    [InlineData(true, "14:30")]                                                           // có phiên thật đang chạy / xếp hàng / tạm dừng (kể cả có lượt hẹn nữa)
    [InlineData(true, null)]
    [InlineData(null, "14:30")]                                                           // server cũ: không có `running` → không đoán, giữ câu cũ
    [InlineData(null, null)]                                                              // server cũ hoàn toàn
    [InlineData(false, null)]                                                             // không rõ vì sao stops mà không có lượt hẹn: giữ câu cũ cho chắc
    public async Task HopXacNhan_KhongPhaiChiCoLuotHen_GiuCauDungNhuCu_KhongThemCauHen(bool? running, string? pendingRun)
    {
        var hoi = await HopXacNhanCua(Ok(stops: true, pendingRun: pendingRun, running: running));

        Assert.Contains(CauDung, hoi);
        Assert.DoesNotContain("đang hẹn chạy lại", hoi);
    }

    [Fact]
    public async Task HopXacNhan_ChiCoLuotHen_ServerDaNoiGioHenTrongMessage_KhongNhacLap_ClosesWindowVanHien()
    {
        var hoi = await HopXacNhanCua(Ok(stops: true, closes: true, pendingRun: "14:30", running: false, msg: CauHen));

        Assert.DoesNotContain(CauDung, hoi);
        Assert.Equal(1, (hoi.Length - hoi.Replace("đang hẹn chạy lại", "", StringComparison.Ordinal).Length) / "đang hẹn chạy lại".Length);   // chỉ câu của server
        Assert.Contains("sẽ bị ĐÓNG", hoi);
    }

    [Fact]
    public async Task HopXacNhan_KhongStopsCheck_KhongCoCauDungHayCauHen_DuCoPendingRun()
    {
        var hoi = await HopXacNhanCua(Ok(stops: false, closes: true, pendingRun: "14:30", running: false));

        Assert.DoesNotContain("DỪNG", hoi);
        Assert.DoesNotContain("đang hẹn chạy lại", hoi);
        Assert.Contains("sẽ bị ĐÓNG", hoi);
    }

    // ─────────────── vòng sửa 3 (N10): "chưa tải lần nào" khác "tải lỗi" ───────────────

    /// <summary>Dòng shop 7 đã ghép shop check đơn 1 trên Hub, nhưng chưa từng có lần tải danh sách shop check đơn nào (cũng không có lần nào lỗi): VM dựng bằng Hub tắt rồi nhét thẳng shop Hub vào.</summary>
    private MainViewModel ChuaTaiLanNao(FakeMoShop mo)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "n10.json"), Path.Combine(_dir, "n10p"));
        store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }] }, browserChecks: false);
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, moShop: mo);   // không tiêm Hub: Hub tắt → ListShops ném, KHÔNG có lần tải shop check đơn nào
        vm.HubShops.Add(new HubShopRow(Shop(7, "Shop Bảy", ordersShop: 1), Now));
        vm.Accounts[0].ShopeeShopId = "8";                                                // gõ đi gõ lại để danh sách gộp gắn shop Hub vừa nhét vào
        vm.Accounts[0].ShopeeShopId = "7";
        Assert.Equal(1, vm.SyncRows.Single(r => r.IsApp).Hub?.OrdersShopId);
        Assert.Empty(vm.OrdersShops);
        return vm;
    }

    [Fact]
    public async Task DanhSachShopCheckDonChuaTaiLanNao_DaGhep_KhongGoiPipe_NoiRoChuaTaiLanNao_KhacTaiLoi()
    {
        var mo = new FakeMoShop();
        var vm = ChuaTaiLanNao(mo);

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Empty(mo.Queries);                                                         // KHÔNG được coi là "đã tải mà id không còn" (gửi null)
        Assert.Contains("chưa tải lần nào", vm.OpenShopResultText);
        Assert.DoesNotContain("tải lỗi", vm.OpenShopResultText);
        Assert.Contains("Làm mới", vm.OpenShopResultText);
    }

    [Fact]
    public async Task TaiLoi_NoiRoTaiLoi_KhongNoiChuaTaiLanNao()
    {
        var (vm, mo, _) = Setup(prep: h => h.OrdersShopsError = new HttpRequestException("Hub 503"));

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Empty(mo.Queries);
        Assert.Contains("tải lỗi", vm.OpenShopResultText);
        Assert.DoesNotContain("chưa tải lần nào", vm.OpenShopResultText);
    }

    // ─────────────── vòng sửa 2 (Z9): windowOpen ───────────────

    private static MoShopResult R(string code, string msg = "", bool? windowOpen = null, bool stops = true, string? entry = "subacc") =>
        new(true, code, msg, entry, "sub.a", StopsCheck: stops, WindowOpen: windowOpen);

    [Theory]
    [InlineData(MoShopCodes.Ok)]
    [InlineData(MoShopCodes.OpenedUnverified)]
    [InlineData(MoShopCodes.Highlighted)]
    [InlineData(MoShopCodes.AtPicker)]
    [InlineData(MoShopCodes.Captcha)]
    [InlineData(MoShopCodes.NeedLogin)]
    public void WindowOpenFalse_KhongNoiTimShopTrongCuaSoKhongNoiCheckDonConDungKhongBaoNhinTenShopTrenCuaSo(string code)
    {
        foreach (var msg in new[] { "", "Câu của server." })
        {
            var text = MainViewModel.DescribeMoShop(R(code, msg, windowOpen: false), "Shop A (shop_id 7)");

            Assert.DoesNotContain("tìm shop trong", text);
            Assert.DoesNotContain("tô sáng ở dòng", text);
            Assert.DoesNotContain("Check đơn vẫn dừng", text);
            Assert.DoesNotContain("nhìn tên shop trên cửa sổ", text);
            Assert.DoesNotContain("nằm sẵn đó", text);
            Assert.DoesNotContain("Mở cửa sổ Brave", text);
            Assert.Contains("đã đóng", text);                                             // thay vào đó nói cửa sổ đã đóng + bấm Mở shop lại
            Assert.Contains("Mở shop", text);
            if (msg.Length > 0) Assert.Contains(msg, text);
        }
    }

    [Theory]
    [InlineData(MoShopCodes.Ok)]
    [InlineData(MoShopCodes.OpenedUnverified)]
    [InlineData(MoShopCodes.Highlighted)]
    [InlineData(MoShopCodes.AtPicker)]
    [InlineData(MoShopCodes.WrongShop)]
    [InlineData(MoShopCodes.Captcha)]
    [InlineData(MoShopCodes.NeedLogin)]
    public void WindowOpenTrueHoacThieu_NhuCu_GiongHetNhau(string code)
    {
        var thieu = MainViewModel.DescribeMoShop(R(code, "", windowOpen: null), "X");
        var that = MainViewModel.DescribeMoShop(R(code, "", windowOpen: true), "X");
        Assert.Equal(thieu, that);
        Assert.DoesNotContain("đã đóng", thieu);
        if (code is MoShopCodes.Ok or MoShopCodes.OpenedUnverified or MoShopCodes.Highlighted or MoShopCodes.AtPicker) Assert.Contains("Check đơn vẫn dừng", thieu);
    }

    [Fact]
    public void WindowOpenFalse_WrongShopVaoThang_KhongNoiCuaSoVanMo()
    {
        var text = MainViewModel.DescribeMoShop(R(MoShopCodes.WrongShop, windowOpen: false, entry: MoShopResult.EntryDirect), "X");
        Assert.DoesNotContain("vẫn mở", text);
        Assert.DoesNotContain("ĐANG ở shop khác", text);
        Assert.Contains("đừng xoá SP", text);
    }

    [Fact]
    public void KhongNhacTrungCauServer_DaCoYTuongDuongThiKhongThemLanNua()
    {
        static int Dem(string text, string key) => (text.Length - text.Replace(key, "", StringComparison.OrdinalIgnoreCase).Length) / key.Length;

        var t1 = MainViewModel.DescribeMoShop(R(MoShopCodes.OpenedUnverified, "Hãy tự nhìn tên shop trước khi xoá."), "X");
        Assert.Equal(1, Dem(t1, "tự nhìn tên shop"));
        var t2 = MainViewModel.DescribeMoShop(R(MoShopCodes.Highlighted, "Bấm \"Chi tiết\" ở dòng sáng."), "X");
        Assert.Equal(1, Dem(t2, "Chi tiết"));
        var t3 = MainViewModel.DescribeMoShop(R(MoShopCodes.AtPicker, "Tự bấm Chi tiết nhé."), "X");
        Assert.Equal(1, Dem(t3, "Chi tiết"));
        var t4 = MainViewModel.DescribeMoShop(R(MoShopCodes.WrongShop, "Đừng xoá SP ở đó."), "X");
        Assert.Equal(1, Dem(t4, "xoá SP"));
        var t5 = MainViewModel.DescribeMoShop(R(MoShopCodes.Captcha, "Giải xác minh đi."), "X");
        Assert.Equal(1, Dem(t5, "giải xác minh"));
        var t6 = MainViewModel.DescribeMoShop(R(MoShopCodes.Ok, "Cửa sổ đã đóng rồi.", windowOpen: false), "X");
        Assert.Equal(1, Dem(t6, "đã đóng"));
        var t7 = MainViewModel.DescribeMoShop(R(MoShopCodes.Ok, "Check đơn đang dừng.", windowOpen: true), "X");
        Assert.DoesNotContain("Check đơn vẫn dừng", t7);
    }

    [Fact]
    public async Task WindowOpenFalse_QuaViewModel_KetQuaKhongNhacCuaSoVaCheckDon()
    {
        var (vm, mo, _) = Setup();
        mo.OnOpen = (_, _, _) => Task.FromResult(new MoShopResult(true, MoShopCodes.Highlighted, "", "subacc", "sub.a", StopsCheck: true, WindowOpen: false));

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.DoesNotContain("Chi tiết", vm.OpenShopResultText);
        Assert.DoesNotContain("Check đơn vẫn dừng", vm.OpenShopResultText);
        Assert.Contains("đã đóng", vm.OpenShopResultText);
    }

    // ─────────────── vòng sửa 2 (Z10): chỉ chặn khi danh sách shop check đơn tải lỗi / chưa tải ───────────────

    [Fact]
    public async Task DanhSachShopCheckDonTaiLoiNgayTuDau_DaGhep_KhongGoiPipe_BaoTaiLoi()
    {
        var (vm, mo, _) = Setup(prep: h => h.OrdersShopsError = new HttpRequestException("Hub 503"));

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Empty(mo.Queries);
        Assert.Contains("tải lỗi", vm.OpenShopResultText);
        Assert.Contains("Làm mới", vm.OpenShopResultText);
        Assert.True(vm.OpenShopResultIsProblem);
    }

    [Fact]
    public async Task DanhSachDaTaiNhungIdDaGhepKhongCon_GuiNull_Va_NotFoundThiNhacGhepLai()
    {
        var (vm, mo, hub) = Setup();
        hub.OrdersShops.Clear();                                                          // Hub vẫn nói shop 7 ghép shop check đơn 1, nhưng shop đó đã bị xoá khỏi danh sách
        await vm.RefreshShopeeShopsAsync();                                               // tải THÀNH CÔNG (rỗng)
        mo.OnQuery = (_, _) => Task.FromResult(new MoShopResult(false, MoShopCodes.NotFound, "Chưa thấy tài khoản nào có shop này."));

        await vm.OpenShopCommand.ExecuteAsync(null);

        var q = Assert.Single(mo.Queries);                                                // KHÔNG bị chặn: vẫn hỏi, gửi null
        Assert.Equal((7L, (string?)null, (string?)null), (q.SellerShopId, q.OrdersUsername, q.OrdersName));
        Assert.Contains("Chưa thấy tài khoản nào có shop này.", vm.OpenShopResultText);
        Assert.Contains("Shop check đơn đã ghép không còn trên Hub — ghép lại", vm.OpenShopResultText);
    }

    [Fact]
    public async Task IdDaGhepKhongCon_NhungKetQuaKhongPhaiNotFound_KhongNhacGhepLai_Va_DaCoGhepLaiTrongCauServerThiKhongLap()
    {
        var (vm, mo, hub) = Setup();
        hub.OrdersShops.Clear();
        await vm.RefreshShopeeShopsAsync();

        await vm.OpenShopCommand.ExecuteAsync(null);                                      // query ok (mặc định) rồi open ok
        Assert.Single(mo.Opens);
        Assert.DoesNotContain("ghép lại", vm.OpenShopResultText);

        mo.OnQuery = (_, _) => Task.FromResult(new MoShopResult(false, MoShopCodes.NotFound, "Hãy ghép lại shop trong Product Man."));
        await vm.OpenShopCommand.ExecuteAsync(null);
        var text = vm.OpenShopResultText;
        Assert.Equal(1, (text.Length - text.Replace("ghép lại", "", StringComparison.OrdinalIgnoreCase).Length) / "ghép lại".Length);
    }

    [Fact]
    public async Task ShopKhongGhep_NotFound_KhongNhacGhepLai_NhungShopDaGhepVaTraDuocThiGuiUsername()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(new MoShopResult(false, MoShopCodes.NotFound, ""));

        await vm.OpenShopCommand.ExecuteAsync(null);                                      // shop 7 ghép shop check đơn 1, tra được "sub.a"

        Assert.Equal("sub.a", Assert.Single(mo.Queries).OrdersUsername);
        Assert.DoesNotContain("không còn trên Hub", vm.OpenShopResultText);
    }

    [Fact]
    public async Task TaiLoiSauKhiDaTaiDuoc_IdVanTraDuocTrongDanhSachCu_ThiVanMo_KhongTraDuocThiChan()
    {
        var (vm, mo, hub) = Setup();
        hub.OrdersShopsError = new HttpRequestException("Hub 503");
        await vm.RefreshShopeeShopsAsync();                                               // lần tải gần nhất lỗi, nhưng danh sách cũ vẫn có shop check đơn 1

        await vm.OpenShopCommand.ExecuteAsync(null);
        Assert.Equal("sub.a", Assert.Single(mo.Queries).OrdersUsername);

        mo.Queries.Clear();
        vm.OrdersShops.Clear();                                                           // danh sách cũ cũng mất: giờ không biết đúng sai
        await vm.OpenShopCommand.ExecuteAsync(null);
        Assert.Empty(mo.Queries);
        Assert.Contains("tải lỗi", vm.OpenShopResultText);
    }

    // ─────────────── tiến độ, một lượt một lúc, đổi dòng ───────────────

    [Fact]
    public async Task OpenChayNen_HienTienDoCoTenShop_NutKhoa_ByDoiDongKhongHuy_KetQuaGhiTenShopCu()
    {
        var (vm, mo, _) = Setup();
        var done = new TaskCompletionSource<MoShopResult>();
        Action<string>? report = null;
        CancellationToken seen = default;
        mo.OnOpen = (_, p, ct) => { report = p; seen = ct; return done.Task; };

        var run = vm.OpenShopCommand.ExecuteAsync(null);

        Assert.True(vm.IsOpeningShop);
        Assert.False(vm.OpenShopCommand.CanExecute(null));                                // đang chạy: khoá (cho mọi shop)
        report!("Đang mượn hồ sơ Brave…");
        Assert.Equal("Shop A (shop_id 7): Đang mượn hồ sơ Brave…", vm.OpenShopProgressText);

        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.IsHubOnly);                       // user bấm sang shop khác
        Assert.False(seen.IsCancellationRequested);                                       // KHÔNG huỷ
        Assert.False(vm.OpenShopCommand.CanExecute(null));                                // vẫn khoá, kể cả với dòng có shop_id
        await vm.OpenShopCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(2));   // ép bấm lần hai: không làm gì (nếu lỡ chạy sẽ treo → hết hạn → đỏ)
        Assert.Single(mo.Opens);
        Assert.Single(mo.Queries);

        done.SetResult(new MoShopResult(true, MoShopCodes.Ok, "Đã mở xong.", "subacc", "sub.a"));
        await run;

        Assert.Equal("Shop A (shop_id 7): Đã mở xong.", vm.OpenShopResultText);          // ghi rõ tên shop ĐÃ mở (không phải dòng đang chọn)
        Assert.False(vm.OpenShopResultIsProblem);
        Assert.False(vm.IsOpeningShop);
        Assert.True(vm.OpenShopCommand.CanExecute(null));
        report("tới muộn");                                                               // tiến độ tới sau khi xong bị bỏ
        Assert.Equal("", vm.OpenShopProgressText);
    }

    [Fact]
    public async Task TatAppGiuaChung_ThoiChoKhongTreo_VaNutMoLai()
    {
        var (vm, mo, _) = Setup();
        mo.OnOpen = async (_, _, ct) => { await Task.Delay(Timeout.Infinite, ct); return Ok(); };   // chờ mãi tới khi bị huỷ
        var run = vm.OpenShopCommand.ExecuteAsync(null);
        Assert.True(vm.IsOpeningShop);

        await vm.ShutdownAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));                                     // không treo

        Assert.False(vm.IsOpeningShop);
        Assert.Contains("đã thôi chờ", vm.OpenShopResultText);
    }

    [Fact]
    public async Task ClientNemLoi_KhongLamChetApp_NutMoLai()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => throw new InvalidOperationException("hỏng bất ngờ");

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.Contains("hỏng bất ngờ", vm.OpenShopResultText);
        Assert.False(vm.IsOpeningShop);
        Assert.True(vm.OpenShopCommand.CanExecute(null));
    }

    // ─────────────── message từng mã ───────────────

    public static IEnumerable<object[]> MoiMa() =>
        new[]
        {
            MoShopCodes.Ok, MoShopCodes.OpenedUnverified, MoShopCodes.Highlighted, MoShopCodes.AtPicker, MoShopCodes.NotFound, MoShopCodes.Ambiguous,
            MoShopCodes.WrongShop, MoShopCodes.Busy, MoShopCodes.Flash, MoShopCodes.Captcha, MoShopCodes.NeedLogin, MoShopCodes.Cancelled, MoShopCodes.Error,
            MoShopCodes.BadRequest, MoShopCodes.NotRunning, MoShopCodes.NoReply, MoShopCodes.BadReply, MoShopCodes.Timeout, "ma-la",
        }.Select(c => new object[] { c });

    [Theory]
    [MemberData(nameof(MoiMa))]
    public void MoiMa_CoCauTiengVietKhiServerKhongGuiMessage(string code)
    {
        var text = MainViewModel.DescribeMoShop(new MoShopResult(code is MoShopCodes.Ok, code, ""), "Shop A (shop_id 7)");
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.True(text.Length > 20, text);
        Assert.Contains(' ', text);
    }

    [Theory]
    [MemberData(nameof(MoiMa))]
    public void MoiMa_UuTienMessageCuaServer(string code)
    {
        var text = MainViewModel.DescribeMoShop(new MoShopResult(true, code, "Câu của server XYZ"), "Shop A (shop_id 7)");
        Assert.Contains("Câu của server XYZ", text);
    }

    [Fact]
    public void OpenedUnverified_LuonNhacTuNhinTenShopTruocKhiXoaSp_DuServerNoiGi()
    {
        foreach (var msg in new[] { "", "Đã mở nhưng không đọc được shop_info." })
        {
            var text = MainViewModel.DescribeMoShop(new MoShopResult(true, MoShopCodes.OpenedUnverified, msg), "Shop A (shop_id 7)");
            Assert.Contains("tự nhìn tên shop", text);
            Assert.Contains("trước khi xoá SP", text);
            Assert.Contains("Shop A (shop_id 7)", text);
        }
    }

    [Theory]
    [InlineData(MoShopCodes.Highlighted, "Chi tiết")]
    [InlineData(MoShopCodes.AtPicker, "Chi tiết")]
    [InlineData(MoShopCodes.WrongShop, "đừng xoá SP")]
    [InlineData(MoShopCodes.Captcha, "giải xác minh")]
    [InlineData(MoShopCodes.NeedLogin, "Đăng nhập")]
    public void CacMaPhaiLamGi_NoiRoViecUserPhaiLam(string code, string expect)
    {
        foreach (var msg in new[] { "", "message server" })
            Assert.Contains(expect, MainViewModel.DescribeMoShop(new MoShopResult(code is MoShopCodes.Highlighted, code, msg), "X"));
    }

    [Fact]
    public async Task Highlighted_VaOpenedUnverified_HienMauCanhBao()
    {
        var (vm, mo, _) = Setup();
        mo.OnOpen = (_, _, _) => Task.FromResult(new MoShopResult(true, MoShopCodes.Highlighted, "", "subacc", "sub.a"));
        await vm.OpenShopCommand.ExecuteAsync(null);
        Assert.True(vm.OpenShopResultIsProblem);
        Assert.Contains("Chi tiết", vm.OpenShopResultText);

        mo.OnOpen = (_, _, _) => Task.FromResult(Ok());
        await vm.OpenShopCommand.ExecuteAsync(null);
        Assert.False(vm.OpenShopResultIsProblem);
    }

    [Fact]
    public async Task Log_KhongChuaMessageServerHoacDuLieuNhayCam()
    {
        var (vm, mo, _) = Setup();
        mo.OnOpen = (_, _, _) => Task.FromResult(new MoShopResult(true, MoShopCodes.Ok, "BÍ-MẬT-TRONG-MESSAGE", "subacc", "tk-nhạy-cảm"));

        await vm.OpenShopCommand.ExecuteAsync(null);

        Assert.DoesNotContain("BÍ-MẬT-TRONG-MESSAGE", vm.LogText);
        Assert.DoesNotContain("tk-nhạy-cảm", vm.LogText);
        Assert.Contains("ok", vm.LogText);
    }

    // ─────────────── nút "Mở shop" ở tab Xuất Excel ───────────────

    [Fact]
    public async Task NutMoShopTabXuatExcel_BatTheoShopDangChon_ShopIdHoacTaiKhoanPm()
    {
        var (vm, mo, _) = Setup();
        Assert.True(vm.OpenExportShopCommand.CanExecute(null));                           // Shop A: shop_id 7

        vm.Selected = vm.Accounts[1];                                                     // Shop B: chưa gắn shop_id, chưa gán PM account
        Assert.False(vm.OpenExportShopCommand.CanExecute(null));

        vm.Accounts[1].PmAccountId = 42;                                                  // gán tài khoản Product Man → mở được dù chưa có shop_id
        Assert.True(vm.OpenExportShopCommand.CanExecute(null));

        await vm.OpenExportShopCommand.ExecuteAsync(null);
        var o = Assert.Single(mo.Opens);
        Assert.Equal((0L, 42L, "Shop B"), (o.SellerShopId, o.PmAccountId, o.OrdersUsername));

        vm.Selected = null;
        Assert.False(vm.OpenExportShopCommand.CanExecute(null));
    }

    [Fact]
    public async Task NutMoShopTabXuatExcel_MoDungShopDangChon_DuTabDongBoChonHubOnlyHoacNull()
    {
        var (vm, mo, _) = Setup();
        mo.OnQuery = (_, _) => Task.FromResult(Ok("subacc", "sub.a"));
        // Tab Đồng bộ đang chọn dòng Hub-only (shop 9), trong khi tab Xuất Excel vẫn đang chọn Shop A (shop 7).
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.IsHubOnly);
        Assert.Equal("Shop A", vm.Selected?.Label);
        Assert.True(vm.OpenExportShopCommand.CanExecute(null));

        await vm.OpenExportShopCommand.ExecuteAsync(null);

        var q = Assert.Single(mo.Queries);
        var o = Assert.Single(mo.Opens);
        Assert.Equal((7L, "sub.a", "Shop A kiểm đơn"), (q.SellerShopId, q.OrdersUsername, q.OrdersName));
        Assert.Equal((7L, "sub.a", "Shop A kiểm đơn"), (o.SellerShopId, o.OrdersUsername, o.OrdersName));
        Assert.Equal("Lối vào: qua tài khoản phụ sub.a", vm.ExportOpenShopEntryText);
        Assert.Equal("", vm.OpenShopEntryText);                                           // tab Đồng bộ vẫn đang ở shop 9

        // Tab Đồng bộ không chọn dòng nào (vd bị lọc ẩn) → nút Mở shop tab Xuất Excel vẫn bật và mở đúng Shop A.
        vm.SelectedSyncRow = null;
        Assert.False(vm.OpenShopCommand.CanExecute(null));
        Assert.True(vm.OpenExportShopCommand.CanExecute(null));
    }

    [Fact]
    public async Task NutMoShopTabXuatExcel_DangChayKhoaCaHaiNut_VaSuaShopIdLucChoKhongMo()
    {
        var (vm, mo, _) = Setup();
        var query = new TaskCompletionSource<MoShopResult>();
        mo.OnQuery = (_, _) => query.Task;

        var run = vm.OpenExportShopCommand.ExecuteAsync(null);
        Assert.True(vm.IsOpeningShop);
        Assert.False(vm.OpenExportShopCommand.CanExecute(null));
        Assert.False(vm.OpenShopCommand.CanExecute(null));

        vm.Accounts[0].ShopeeShopId = "9";
        query.SetResult(Ok(stops: true));
        await run;

        Assert.Empty(mo.Opens);
        Assert.Equal("Shop A (shop_id 7): shop_id vừa đổi, bấm lại.", vm.OpenShopResultText);
        Assert.False(vm.IsOpeningShop);
        Assert.True(vm.OpenExportShopCommand.CanExecute(null));
        Assert.True(vm.OpenShopCommand.CanExecute(null));
    }
}
