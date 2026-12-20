using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// Tự xoá SP đang bán theo yêu cầu (plans/2026-12-11-tu-xoa-sp-theo-yeu-cau.md) phía Product Man: tạo yêu cầu có số xác nhận ⇒ nhờ host tự xoá; nhịp nền gom yêu cầu pending có số xác nhận;
/// + tab Vi phạm không rỗng vì bộ lọc phụ (dòng giải thích lưới rỗng, lọc "không bán được" không áp ở tab khác).
/// </summary>
public sealed class MainViewModelTuXoaSpTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-tuxoa-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 3, 0, 0, TimeSpan.Zero);

    public MainViewModelTuXoaSpTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class FakeAuto : IMoCuaSoXem
    {
        public List<(IReadOnlyList<AutoDeleteLiveTarget> Targets, bool User)> Requests { get; } = [];
        public List<bool> DongCuaSo { get; } = [];
        public bool CuaSoNguoiDung { get; set; }
        public bool CuaSoListShopCuaNguoiDung => CuaSoNguoiDung;
        public AutoDeleteLiveAck Ack { get; set; } = new(AutoDeleteLiveState.Started, "Bắt đầu tự xoá", [7]);
        public event Action<AutoDeleteLiveStatus>? AutoDeleteLiveStatusChanged;
        public void Phat(AutoDeleteLiveStatus s) => AutoDeleteLiveStatusChanged?.Invoke(s);
        public event Action<string>? NhatKyTuDong;
        public void PhatLog(string d) => NhatKyTuDong?.Invoke(d);

        public AutoDeleteLiveAck RequestAutoDeleteLive(IReadOnlyList<AutoDeleteLiveTarget> targets, bool userInitiated, bool dongCuaSoDangMo = false)
        {
            Requests.Add((targets, userInitiated));
            DongCuaSo.Add(dongCuaSoDangMo);
            return Ack;
        }

        public List<IReadOnlyCollection<(long ShopId, long RequestId)>> DaDon { get; } = [];
        public void DonTrangThaiYeuCauDaXong(IReadOnlyCollection<(long ShopId, long RequestId)> conPending) => DaDon.Add(conPending);

        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) => Task.FromResult(new MoShopResult(true, MoShopCodes.Ok, "", MoShopResult.EntryDirect, "A"));
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) => Task.FromResult(new MoShopResult(true, MoShopCodes.Ok, "", MoShopResult.EntryDirect, "A"));
        public Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default) => Task.FromResult(false);
        public IReadOnlyList<AutoAccount> ListAccounts() => [];
        public long? DefaultAccountId => null;
        public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default) => Task.FromResult(new AutoRunResult(false, ""));
        public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null) => Task.FromResult(new AutoRunResult(false, ""));
        public void CloseListShop() { }
        public bool CoCuaSoListShop => false;
        public event Action? CuaSoListShopDoi { add { } remove { } }
    }

    private static SellerShopProduct P(long id) => new(id, "SP " + id, "SKU" + id, "live", 100000, 100000, 5, null, null, Now, null);

    private (MainViewModel Vm, FakeHub Hub, FakeAuto Auto) Setup(Func<string, int, string?>? typed = null, Func<string, bool>? confirmKhong = null)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        Assert.True(store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }] }, browserChecks: false).Saved);
        var hub = new FakeHub();
        hub.Shops.Add(new SellerShopInfo(7, "Shop Bảy", null, Now, ["live"], new() { ["live"] = 3 }, 0, 0, 1));
        hub.OrdersShops.Add(new SellerShopOrdersShop(1, "Shop A kiểm đơn", "sub.a", LastVisitAt: null));
        hub.Products[7] = [P(1), P(2), P(3)];
        var auto = new FakeAuto();
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, now: () => Now, delay: (_, _) => Task.CompletedTask, moShop: auto, typedConfirm: typed, confirmMacDinhKhong: confirmKhong);
        vm.IsSyncScreen = true;
        vm.SelectedSyncRow = vm.SyncRows.Single(r => r.Account?.Label == "Shop A");
        foreach (var id in new long[] { 1, 2, 3 }) vm.ShopeeProducts.Single(r => r.ItemId == id).IsSelected = true;
        return (vm, hub, auto);
    }

    [Fact]
    public async Task TaoYeuCauCoSoXacNhan_NhoHostTuXoa_UserInitiated_VaHienCauTrangThai()
    {
        var (vm, _, auto) = Setup((_, n) => n.ToString());

        await vm.RequestDeleteAsync();

        var yc = Assert.Single(auto.Requests);
        Assert.True(yc.User);
        var t = Assert.Single(yc.Targets);
        Assert.Equal(7, t.SellerShopId);
        Assert.Contains("Bắt đầu tự xoá", vm.AutoXoaText);
        Assert.True(vm.HasAutoXoaText);
    }

    [Fact]
    public async Task NhatKyTuDong_TuHost_VaoLogProductMan_TuLuongNenGomLoMotLanDat()
    {
        // UI giả xếp hàng việc (như Dispatcher.BeginInvoke): nhiều dòng từ luồng nền ⇒ MỘT lần xả ⇒ LogText đặt đúng một lần.
        var hangUi = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        var auto = new FakeAuto();
        var vm = new MainViewModel(store, a => hangUi.Enqueue(a), _ => true, showBrowserFeatures: false, shopeeShops: new FakeHub(), now: () => Now, delay: (_, _) => Task.CompletedTask, moShop: auto);
        while (hangUi.TryDequeue(out var a0)) a0();                      // việc khởi động
        var doi = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.LogText)) doi.Add(vm.LogText); };

        await Task.Run(() =>
        {
            auto.PhatLog("[Tự động] [a@m.com] [1/2] Shop Một: Đang đọc SP");
            auto.PhatLog("[Tự động] [a@m.com] Shop Một: xong — Đồng bộ 12 SP");
            auto.PhatLog("[Tự động] [a@m.com] Đồng bộ SP xong 2/2 shop");
        });
        Assert.Empty(doi);                                               // chưa về UI thread: chưa đụng ô log
        Assert.Single(hangUi);                                           // gom lô: chỉ MỘT lượt xả được hẹn
        while (hangUi.TryDequeue(out var a1)) a1();

        Assert.Single(doi);
        var dong = doi[0].Split(Environment.NewLine);
        Assert.Equal(3, dong.Length);
        Assert.Contains("[Tự động] [a@m.com] [1/2] Shop Một: Đang đọc SP", dong[0]);
        Assert.Contains("Shop Một: xong — Đồng bộ 12 SP", dong[1]);
        Assert.Contains("Đồng bộ SP xong 2/2 shop", dong[2]);

        vm.GhiLogTuDong("[Tự động] lý do từ chối của ribbon");           // đường ribbon (thongBao) cùng vào log
        while (hangUi.TryDequeue(out var a2)) a2();
        Assert.EndsWith("lý do từ chối của ribbon", vm.LogText);
    }

    [Fact]
    public async Task HostBaoXepHang_HienDungCau_VaKetThucThiDocLaiKhoiTrangThai()
    {
        var (vm, hub, auto) = Setup((_, n) => n.ToString());
        auto.Ack = new AutoDeleteLiveAck(AutoDeleteLiveState.Queued, "Đã xếp hàng xoá SP của 1 shop", [7]);
        await vm.RequestDeleteAsync();
        Assert.Equal("Đã xếp hàng xoá SP của 1 shop", vm.AutoXoaText);

        hub.Current = hub.Current! with { Status = "done", DeletedCount = 3, NotDeletedCount = 0, FinishedAt = Now };
        auto.Phat(new AutoDeleteLiveStatus("Xong 3/3", true));
        await Task.Delay(50);
        Assert.Equal("Xong 3/3", vm.AutoXoaText);
        Assert.Contains("đã xoá 3", vm.DeleteStatusText);
    }

    [Fact]
    public async Task NhipNen_ChiLayYeuCauPendingCoSoXacNhan_VaNhoHostVoiUserInitiatedFalse()
    {
        var (vm, hub, auto) = Setup();
        SellerShopDeleteRequestInfo R(long id, long shop, string st, int? cc, bool auto = true) => new(id, shop, st, Now, 0, 3, 0, null, null, null, null, null, ConfirmedCount: cc, AutoDelete: auto);
        hub.PendingList = [R(1, 7, "pending", 3), R(2, 8, "pending", null), R(3, 9, "pending", 0), R(4, 10, "cancelled", 5), R(5, 11, "pending", 4, auto: false)];

        await vm.TuXoaTheoNhipNenAsync();

        var yc = Assert.Single(auto.Requests);
        Assert.False(yc.User);
        Assert.Equal([7L], yc.Targets.Select(t => t.SellerShopId));
        Assert.Equal((1L, 3), (yc.Targets[0].RequestId, yc.Targets[0].ConfirmedCount));   // host nhớ Dừng / lỗi theo requestId
    }

    [Fact]
    public async Task YeuCauCuKhongAutoDelete_KhongNhoHostTuXoa_CoCauGiaiThich()
    {
        var (vm, hub, auto) = Setup((_, n) => n.ToString());
        hub.SinhYeuCauCu = true;

        await vm.RequestDeleteAsync();

        Assert.Empty(auto.Requests);
        Assert.Contains("KHÔNG tự xoá", vm.DeleteRouteLine);
        Assert.Contains("24 giờ", vm.DeleteRouteLine);
    }

    [Fact]
    public async Task CuaSoListShopCuaNguoiDung_HoiXacNhan_KhongDongYThiTruyenFalse_DongYThiTruyenTrue()
    {
        foreach (var dongY in new[] { false, true })
        {
            var (vm, _, auto) = Setup((_, n) => n.ToString(), confirmKhong: _ => dongY);
            auto.CuaSoNguoiDung = true;
            await vm.RequestDeleteAsync();
            Assert.Equal(dongY, Assert.Single(auto.DongCuaSo));
        }
    }

    [Fact]
    public async Task KhongCoCuaSoNguoiDung_KhongHoi_NhipNenLuonTruyenFalse()
    {
        var (vm, hub, auto) = Setup((_, n) => n.ToString(), confirmKhong: _ => throw new InvalidOperationException("không được hỏi"));
        await vm.RequestDeleteAsync();
        Assert.False(Assert.Single(auto.DongCuaSo));
        hub.PendingList = [new(1, 7, "pending", Now, 0, 3, 0, null, null, null, null, null, ConfirmedCount: 3, AutoDelete: true)];
        auto.CuaSoNguoiDung = true;
        await vm.TuXoaTheoNhipNenAsync();
        Assert.False(auto.DongCuaSo[^1]);                              // nhịp nền không bao giờ xin đóng cửa sổ
    }

    [Fact]
    public async Task ChayLaiTuXoa_GoiHostUserInitiated_VoiRequestIdCuaYeuCauDangCho()
    {
        var (vm, hub, auto) = Setup((_, n) => n.ToString());
        await vm.RequestDeleteAsync();
        auto.Requests.Clear();
        Assert.True(vm.ShowChayLaiTuXoa);

        vm.ChayLaiTuXoaCommand.Execute(null);

        var yc = Assert.Single(auto.Requests);
        Assert.True(yc.User);
        Assert.Equal(hub.Current!.RequestId, yc.Targets[0].RequestId);
    }

    [Fact]
    public async Task NhipNen_HubCuKhongCoRoute_HoacKhongCoYeuCau_KhongGoiHost()
    {
        var (vm, hub, auto) = Setup();
        hub.PendingList = null;
        await vm.TuXoaTheoNhipNenAsync();
        hub.PendingList = [];
        await vm.TuXoaTheoNhipNenAsync();
        Assert.Empty(auto.Requests);
        Assert.Equal(2, hub.PendingListCalls);
    }

    [Fact]
    public async Task NhipNen_BaoHostDanhSachYeuCauConPending_KeCaRong_HubLoiHoacCuThiKhongBao()
    {
        var (vm, hub, auto) = Setup();
        hub.PendingList = null;                                          // Hub cũ / lỗi: không biết danh sách ⇒ không dọn gì
        await vm.TuXoaTheoNhipNenAsync();
        Assert.Empty(auto.DaDon);
        hub.PendingList = [];                                            // biết chắc rỗng (vd #7 đã done) ⇒ host dọn trạng thái cũ
        await vm.TuXoaTheoNhipNenAsync();
        Assert.Empty(Assert.Single(auto.DaDon));
        hub.PendingList = [new(9, 7, "pending", Now, 0, 3, 0, null, null, null, null, null, ConfirmedCount: 3, AutoDelete: true), new(8, 7, "done", Now, 0, 3, 0, null, null, null, null, null)];
        await vm.TuXoaTheoNhipNenAsync();
        Assert.Equal([(7L, 9L)], auto.DaDon[^1]);                        // chỉ yêu cầu còn pending
    }

    [Fact]
    public async Task NhipNen_GhepShopCheckDon_ChuyenUsernameChoHostTimTaiKhoan()
    {
        var (vm, hub, auto) = Setup();
        hub.Shops[0] = hub.Shops[0] with { OrdersShopId = 1 };
        await vm.RefreshShopeeShopsAsync();
        hub.PendingList = [new SellerShopDeleteRequestInfo(1, 7, "pending", Now, 0, 3, 0, null, null, null, null, null, ConfirmedCount: 3, AutoDelete: true)];

        await vm.TuXoaTheoNhipNenAsync();

        var t = Assert.Single(Assert.Single(auto.Requests).Targets);
        Assert.Equal("sub.a", t.OrdersUsername);
    }

    [Fact]
    public void ChuHuongDan_YeuCauAutoDeleteKhongHetHan_YeuCauCuHet24Gio()
    {
        var (vm, _, _) = Setup();
        var voiSo = new SellerShopDeleteRequestInfo(1, 7, "pending", Now, 0, 3, 0, null, null, null, null, null, ConfirmedCount: 3, AutoDelete: true);
        var khongSo = voiSo with { ConfirmedCount = null, AutoDelete = false };
        var cu = voiSo with { AutoDelete = false };
        var s = vm.DeleteRouteText(voiSo);
        Assert.DoesNotContain("24 giờ", s);
        Assert.DoesNotContain("trên app check đơn", s);
        Assert.Contains("không tự hết hạn", s);
        Assert.Contains("bấm Dừng chỉ dừng", s.Replace("Bấm Dừng", "bấm Dừng"));
        Assert.Contains("Huỷ yêu cầu", s);
        Assert.Contains("App tự xoá", s);
        Assert.Contains("KHÔNG tự xoá", vm.DeleteRouteText(khongSo));
        Assert.Contains("KHÔNG tự xoá", vm.DeleteRouteText(cu));
        Assert.Contains("24 giờ", vm.DeleteRouteText(cu));
    }

    // ─────────────── Phần B: tab Vi phạm không rỗng vì bộ lọc phụ ───────────────

    private static SellerShopProduct V(long id, string loai) => P(id) with { Status = "violation", ViolationType = loai, ViolationReason = "R", ParentSku = "SKUV" + id };

    private async Task<(MainViewModel Vm, FakeHub Hub)> ViPham()
    {
        var (vm, hub, _) = Setup();
        hub.Products[7] = [P(1), P(2), V(10, SellerShopViolationTypes.Banned), V(11, SellerShopViolationTypes.Banned)];
        await vm.RefreshShopeeProductsAsync();
        return (vm, hub);
    }

    [Fact]
    public async Task TabViPham_LocTrungSku_LuoiRongThiCoDongGiaiThich()
    {
        var (vm, _) = await ViPham();
        vm.IsShopeeTabViolation = true;
        Assert.Equal(2, vm.ShopeeProducts.Count);
        Assert.Equal("", vm.LuoiTrongText);

        vm.ShopeeDuplicatesOnly = true;                   // không SP vi phạm nào trùng SKU
        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("Tab này có 2 SP", vm.LuoiTrongText);
        Assert.Contains("Lọc SP trùng SKU", vm.LuoiTrongText);
        Assert.True(vm.HasLuoiTrongText);

        vm.ShopeeDuplicatesOnly = false;
        Assert.Equal("", vm.LuoiTrongText);
    }

    [Fact]
    public async Task TabViPham_OTimVaLocConViPham_LietKeDuBoLoc()
    {
        var (vm, _) = await ViPham();
        vm.IsShopeeTabViolation = true;
        vm.ShopeeNameFilter = "khong-co";
        vm.ShopeeViolationSub = SellerShopViolationTypes.Banned;
        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("ô tìm Tên", vm.LuoiTrongText);
        Assert.Contains("lọc loại vi phạm", vm.LuoiTrongText);
    }

    [Fact]
    public async Task TabViPham_KhongBiLocKhongBanDuocLamRong_NhungTabLiveVanBiLoc()
    {
        var (vm, _) = await ViPham();
        vm.UnsoldFilterOn = true;                         // chưa ghép / chưa có số liệu ⇒ lọc không áp được
        vm.IsShopeeTabViolation = true;
        Assert.Equal(2, vm.ShopeeProducts.Count);
        Assert.Equal("", vm.LuoiTrongText);
        Assert.All(vm.ShopeeProducts, r => Assert.False(r.CanSelect));

        vm.IsShopeeTabLive = true;                        // tab Đang hoạt động: lọc vẫn áp ⇒ rỗng + có giải thích
        Assert.Empty(vm.ShopeeProducts);
        Assert.Contains("Lọc SP không bán được", vm.LuoiTrongText);
    }

    [Fact]
    public async Task TabRongThat_KhongCoDongGiaiThich()
    {
        var (vm, hub, _) = Setup();
        hub.Products[7] = [P(1)];
        await vm.RefreshShopeeProductsAsync();
        vm.IsShopeeTabViolation = true;
        Assert.Empty(vm.ShopeeProducts);
        Assert.Equal("", vm.LuoiTrongText);
    }
}
