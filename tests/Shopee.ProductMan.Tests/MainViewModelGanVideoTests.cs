using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Màn «Gắn video» riêng: nhớ màn, chọn tài khoản, tự bỏ tick shop đã qua vòng, reset vòng, truyền N/K/shop đã tick, cập nhật trực tiếp các tiến trình + bảng tiến độ từng shop.</summary>
[Collection("ProductManWpf")]
public sealed class MainViewModelGanVideoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pm-gan-video-" + Guid.NewGuid().ToString("N"));

    public MainViewModelGanVideoTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* thư mục tạm */ }
    }

    [Fact]
    public void NhoMan_AttachVideo_MoLaiDungMan_KhongHienThanhXuat()
    {
        var ui = new UploadUiState(Path.Combine(_dir, "ui.json"));
        var vm = TaoVm(ui);
        Assert.NotEqual(AppScreen.AttachVideo, vm.Screen);
        vm.IsAttachVideoScreen = true;
        Assert.Equal(AppScreen.AttachVideo, vm.Screen);
        Assert.False(vm.ShowExportPanel);
        Assert.False(vm.ShowWarningsPanel);

        var lai = TaoVm(ui);
        Assert.Equal(AppScreen.AttachVideo, lai.Screen);
        Assert.True(lai.IsAttachVideoScreen);
        Assert.False(lai.ShowExportPanel);
    }

    [Fact]
    public void TaiKhoanSubaccount_TuBoTickShopDaQuaVong_VaResetVongChonLaiTatCa()
    {
        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");
        pm.AddManualShop(sub, "shop.b", "Shop B", "102");
        pm.AddManualShop(sub, "shop.c", "Shop C", "103");

        var mo = new MoVideoGia
        {
            NhoSoTienTrinh = 4,
            NhoSoSp = 30,
        };
        mo.DaXongVong.Add("shop.a");
        mo.BiTuChoiVong["shop.c"] = "Shop C";

        var vm = TaoVm(pm: pm, mo: mo);
        Assert.Equal("4", vm.GanVideoSoTienTrinhText);
        Assert.Equal("30", vm.GanVideoSoSpMoiTienTrinhText);
        Assert.Equal(sub, vm.SelectedGanVideoAccount!.Id);
        Assert.Equal(3, vm.FilteredGanVideoShops.Count);

        var shopA = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.a");
        var shopB = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b");
        var shopC = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.c");
        Assert.False(shopA.IsSelected);
        Assert.Equal("Đã qua vòng", shopA.BadgeText);
        Assert.True(shopB.IsSelected);
        Assert.False(shopB.HasBadge);
        Assert.False(shopC.IsSelected);
        Assert.Equal("429/403 vòng này", shopC.BadgeText);

        mo.KetQuaReset = 2;
        vm.ResetVongGanVideoCommand.Execute(null);
        Assert.Equal([sub], mo.ResetDaGoi);
        Assert.All(vm.FilteredGanVideoShops, s =>
        {
            Assert.True(s.IsSelected);
            Assert.False(s.HasBadge);
        });
        Assert.Contains("Đã reset vòng gắn video", vm.GanVideoTrangThai);
    }

    [Fact]
    public async Task ChayGanVideo_TruyenNVaKVaShopTick_CapNhatTienTrinhVaBangTienDo_DungHuyLuot()
    {
        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");
        pm.AddManualShop(sub, "shop.b", "Shop B", "102");

        var mo = new MoVideoGia { Cho = new TaskCompletionSource<AutoRunResult>() };
        var vm = TaoVm(pm: pm, mo: mo);
        vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.a").IsSelected = false;
        vm.GanVideoSoTienTrinhText = "2";
        vm.GanVideoSoSpMoiTienTrinhText = "25";

        var chay = vm.ChayGanVideoCommand.ExecuteAsync(null);
        Assert.True(vm.GanVideoDangChay);
        Assert.False(vm.CoTheSuaCauHinhGanVideo);
        Assert.Equal(2, vm.GanVideoCacTienTrinh.Count);
        Assert.Equal((sub, 2, (int?)25), Assert.Single(mo.LuotVideo));
        Assert.Equal(["shop.b"], Assert.Single(mo.ChiChayKhoaShops)!);
        Assert.Equal(2, mo.NhoSoTienTrinh);
        Assert.Equal(25, mo.NhoSoSp);

        // Bản tiến độ của việc khác (Đồng bộ SP) không được ghi đè màn Gắn video
        mo.PhatBan(new TienDoVongTuDong(true, "Đồng bộ SP", "sub@x.com", "Đang đồng bộ", [
            new DongTienDoShop(1, "Shop Khác", "shop.khac", TrangThaiShopTienDo.DangLam, "đang đọc"),
        ]));
        Assert.Empty(vm.GanVideoBangTienDo);

        // Bản tiến độ Gắn video cập nhật cả danh sách tiến trình, bảng tiến độ, và dòng shop bên trái
        mo.PhatBan(new TienDoVongTuDong(
            DangChay: true,
            TenViec: "Gắn video",
            TenTaiKhoan: "sub@x.com",
            Cau: "2 tiến trình · gắn xong 5/20 SP",
            Dong:
            [
                new DongTienDoShop(1, "Shop B", "shop.b", TrangThaiShopTienDo.DangLam, "gắn 5/20 SP", TienTrinh: "1, 2"),
            ],
            SoTienTrinh: 2,
            CacTienTrinh:
            [
                new TrangThaiMotTienTrinh(1, "Đang gắn video", "Shop B", "Lô 12 SP (đã gắn 3/20 SP)"),
                new TrangThaiMotTienTrinh(2, "Đang gắn video", "Shop B", "Lô 8 SP (đã gắn 2/20 SP)"),
            ]));

        Assert.Equal(2, vm.GanVideoCacTienTrinh.Count);
        Assert.Equal("Tiến trình 1", vm.GanVideoCacTienTrinh[0].TenTienTrinh);
        Assert.Equal("Đang gắn video", vm.GanVideoCacTienTrinh[0].TrangThai);
        Assert.Equal("Shop B", vm.GanVideoCacTienTrinh[0].TenShop);
        Assert.Single(vm.GanVideoBangTienDo);
        Assert.Equal("1, 2", vm.GanVideoBangTienDo[0].TienTrinh);
        Assert.True(vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b").DangLam);

        // Bấm Dừng: huỷ token và đóng list shop
        Assert.True(vm.DungGanVideoCommand.CanExecute(null));
        vm.DungGanVideoCommand.Execute(null);
        Assert.Equal(1, mo.Dong);
        Assert.True(mo.Token.IsCancellationRequested);

        mo.Cho.TrySetCanceled();
        await chay;
        Assert.False(vm.GanVideoDangChay);
        Assert.Equal("Đã dừng.", vm.GanVideoTrangThai);
    }

    [Fact]
    public void VaoThang_HoacMayChuVideoLoi_HienBannerChan_VaTatNutChay()
    {
        var pm = new FakePm();
        var vao = pm.Them("vao@x.com", PmLoginType.VaoThang);
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", null);
        var mo = new MoVideoGia();
        var vm = TaoVm(pm: pm, mo: mo);

        Assert.True(vm.ChayGanVideoCommand.CanExecute(null));
        Assert.Equal("", vm.GanVideoChan);

        vm.SelectedGanVideoAccount = vm.GanVideoAccounts.Single(a => a.Id == vao);
        Assert.Equal(MainViewModel.CauChanGanVideoVaoThang, vm.GanVideoChan);
        Assert.False(vm.ChayGanVideoCommand.CanExecute(null));

        vm.SelectedGanVideoAccount = vm.GanVideoAccounts.Single(a => a.Id == sub);
        Assert.Equal("", vm.GanVideoChan);
        Assert.True(vm.ChayGanVideoCommand.CanExecute(null));

        vm.SetVideoServerStatus(Shopee.Core.MassUpload.Video.VideoServerStatus.PortBusy(17890, "cổng 17890 bận"));
        Assert.Equal(MainViewModel.CauChanGanVideoMayChu, vm.GanVideoChan);
        Assert.False(vm.ChayGanVideoCommand.CanExecute(null));

        vm.SetVideoServerStatus(Shopee.Core.MassUpload.Video.VideoServerStatus.Running(17890));
        Assert.Equal("", vm.GanVideoChan);
        Assert.True(vm.ChayGanVideoCommand.CanExecute(null));
    }

    [Fact]
    public async Task DoiTaiKhoan_CapNhatCanExecuteResetVong_VaHoanTatVongTuTickLaiTatCa_KhongNhayTaiKhoan()
    {
        var pm = new FakePm();
        var vao = pm.Them("vao@x.com", PmLoginType.VaoThang);
        var sub1 = pm.Them("sub1@x.com", PmLoginType.Subaccount);
        var sub2 = pm.Them("sub2@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub1, "shop.a", "Shop A", "101");
        pm.AddManualShop(sub1, "shop.b", "Shop B", "102");
        pm.AddManualShop(sub2, "shop.c", "Shop C", "103");

        var mo = new MoVideoGia();
        mo.DaXongVong.Add("shop.a");
        var vm = TaoVm(pm: pm, mo: mo);

        // Chuyển qua Vào thẳng -> Reset vòng phải tắt; chuyển lại Subaccount -> Reset vòng phải bật lại ngay
        Assert.True(vm.ResetVongGanVideoCommand.CanExecute(null));
        vm.SelectedGanVideoAccount = vm.GanVideoAccounts.Single(a => a.Id == vao);
        Assert.False(vm.ResetVongGanVideoCommand.CanExecute(null));
        vm.SelectedGanVideoAccount = vm.GanVideoAccounts.Single(a => a.Id == sub1);
        Assert.True(vm.ResetVongGanVideoCommand.CanExecute(null));

        // Tạo VM mới để kiểm kịch bản người dùng giữ nguyên tài khoản mặc định (_ganVideoNguoiChon ban đầu false)
        var mo2 = new MoVideoGia { Cho = new TaskCompletionSource<AutoRunResult>() };
        mo2.DaXongVong.Add("shop.a");
        var vm2 = TaoVm(pm: pm, mo: mo2);
        Assert.Equal(sub1, vm2.SelectedGanVideoAccount!.Id);
        Assert.False(vm2.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.a").IsSelected);
        Assert.True(vm2.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b").IsSelected);

        // Chạy nốt shop.b (tập con cuối của vòng)
        var chay = vm2.ChayGanVideoCommand.ExecuteAsync(null);
        // Giữa lúc chạy: người dùng bấm sang sub2 ở tab Tài khoản + host báo cập nhật shop + vòng hoàn tất nên tự xoá trên đĩa
        vm2.SelectedPmAccount = vm2.FilteredPmAccounts.Single(a => a.Id == sub2);
        pm.PhatShopsUpdated(sub1);
        mo2.DaXongVong.Clear();
        mo2.Cho.SetResult(new AutoRunResult(true, "Gắn video xong 1/1 shop."));
        await chay;

        // Không được tự nhảy sang sub2, và cả 2 shop của sub1 đều được tự tick lại cho vòng mới!
        Assert.Equal(sub1, vm2.SelectedGanVideoAccount!.Id);
        Assert.All(vm2.FilteredGanVideoShops, s =>
        {
            Assert.True(s.IsSelected);
            Assert.False(s.HasBadge);
        });
    }

    [Fact]
    public async Task ChayGanVideo_GiuaLuotPhatShopsUpdated_HetLuotVanGiuDauHoanTatVaTomTatVaBoTickShopVuaXong()
    {
        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");
        pm.AddManualShop(sub, "shop.b", "Shop B", "102");

        var mo = new MoVideoGia { Cho = new TaskCompletionSource<AutoRunResult>() };
        var vm = TaoVm(pm: pm, mo: mo);
        // Chỉ tick chạy shop.a, bỏ tick shop.b (vòng chưa hết hoàn toàn sau lượt)
        vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b").IsSelected = false;

        var chay = vm.ChayGanVideoCommand.ExecuteAsync(null);
        // Giả lập đường chạy thật: đọc picker phát AccountShopsUpdated -> _ganVideoChoLamMoi = true
        pm.PhatShopsUpdated(sub);
        // Bản tiến độ cuối lượt báo shop.a xong ("gắn 8/8 SP"), và tệp vòng lưu theo sp_shop_id "101"
        mo.PhatBan(new TienDoVongTuDong(
            DangChay: false,
            TenViec: "Gắn video",
            TenTaiKhoan: "sub@x.com",
            Cau: "Gắn video xong 1/1 shop.",
            Dong: [new DongTienDoShop(1, "Shop A", "shop.a", TrangThaiShopTienDo.Xong, "gắn 8/8 SP")]));
        mo.DaXongVong.Add("101");
        mo.Cho.SetResult(new AutoRunResult(true, "Gắn video xong 1/1 shop."));
        await chay;

        var shopA = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.a");
        var shopB = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b");
        Assert.True(shopA.DaXongLuotNay, "dấu ✓ hoàn tất của lượt vừa chạy không được bị mất khi refresh danh sách shop");
        Assert.Equal("gắn 8/8 SP", shopA.TomTatTienDo);
        Assert.True(shopA.DaQuaVong);
        Assert.False(shopA.IsSelected);
        Assert.False(shopB.DaQuaVong);
    }

    private MainViewModel TaoVm(UploadUiState? ui = null, FakePm? pm = null, IMoShopClient? mo = null)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "seller.json"), Path.Combine(_dir, "profiles"));
        return new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false,
            export: new MainViewModelExportTests.FakeExport(),
            uiState: ui ?? new UploadUiState(null),
            moShop: mo ?? new MoVideoGia(),
            pmAccounts: pm);
    }

    private sealed class FakePm : IPmAccountService
    {
        private long _next = 1;
        private readonly List<PmAccountRecord> _accounts = [];
        private readonly List<PmAccountShopRecord> _shops = [];

        public long Them(string email, PmLoginType loai)
        {
            var id = _next++;
            _accounts.Add(new PmAccountRecord(id, email, "x", "", "", loai));
            return id;
        }

        public event Action? AccountsChanged { add { } remove { } }
        public event Action<long, IReadOnlyList<PmAccountShopRecord>>? AccountShopsUpdated;
        public event Action<long, IReadOnlyList<PmAccountShopRecord>, IReadOnlyList<PmRemovedShopInfo>>? AccountShopListSynced { add { } remove { } }
        public void PhatShopsUpdated(long id) => AccountShopsUpdated?.Invoke(id, ListShops(id));
        public IReadOnlyList<PmAccountRecord> ListAccounts() => _accounts.ToList();
        public PmAccountRecord? GetAccount(long id) => _accounts.FirstOrDefault(a => a.Id == id);
        public PmAccountSaveResult SaveAccount(PmAccountRecord account) => new(false, null, "không dùng");
        public string? DeleteAccount(long id) => null;
        public string? ForgetPinnedShop(long accountId) => null;
        public IReadOnlyList<PmAccountShopRecord> ListShops(long accountId) => _shops.Where(s => s.AccountId == accountId).ToList();
        public IReadOnlyList<PmAccountShopRecord> ListAllShops() => _shops.ToList();
        public string? AddManualShop(long accountId, string shopLogin, string? shopName, string? spShopId)
        {
            _shops.Add(new PmAccountShopRecord(accountId, shopLogin, shopName, _shops.Count, null, spShopId, null, null, null));
            return null;
        }
        public void RemoveShop(long accountId, string shopLogin) { }
        public bool CanImportFromCheckDon => false;
        public IReadOnlyList<PmCheckDonAccountSummary> PreviewImportFromCheckDon() => [];
        public PmImportCheckDonResult ImportFromCheckDon() => new(0, 0, 0, [], "");
    }

    private sealed class MoVideoGia : IMoCuaSoXem
    {
        public List<(long AccountId, int N, int? K)> LuotVideo { get; } = [];
        public List<IReadOnlyCollection<string>?> ChiChayKhoaShops { get; } = [];
        public HashSet<string> DaXongVong { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> BiTuChoiVong { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<long> ResetDaGoi { get; } = [];
        public int KetQuaReset { get; set; } = 1;
        public int NhoSoTienTrinh { get; set; } = 1;
        public int? NhoSoSp { get; set; }
        public int Dong;
        public CancellationToken Token;
        public TaskCompletionSource<AutoRunResult>? Cho;
        public AutoRunResult KetQua { get; set; } = new(true, "xong gắn video");

        public bool DangChayTuDong => false;
        public event Action? TuDongDoi { add { } remove { } }
        public event Action<TienDoVongTuDong>? TienDoVongDoi;
        public void PhatBan(TienDoVongTuDong ban) => TienDoVongDoi?.Invoke(ban);

        public (int SoTienTrinh, int? SoSpMoiTienTrinh) DocNhoTienTrinh() => (NhoSoTienTrinh, NhoSoSp);
        public void GhiNhoTienTrinh(int soTienTrinh, int? soSpMoiTienTrinh) { NhoSoTienTrinh = soTienTrinh; NhoSoSp = soSpMoiTienTrinh; }

        public (IReadOnlyCollection<string> DaXong, IReadOnlyDictionary<string, string> BiTuChoi) DocVongGanVideo(long accountId)
            => (DaXongVong.ToList(), new Dictionary<string, string>(BiTuChoiVong, StringComparer.OrdinalIgnoreCase));

        public int XoaVongGanVideo(long accountId)
        {
            ResetDaGoi.Add(accountId);
            DaXongVong.Clear();
            BiTuChoiVong.Clear();
            return KetQuaReset;
        }

        public Task<AutoRunResult> RunAutoVideoAsync(
            long accountId,
            Action<string>? onProgress,
            CancellationToken ct = default,
            int soTienTrinh = 1,
            int? soSpMoiTienTrinh = null,
            IReadOnlyCollection<string>? chiChayKhoaShop = null)
        {
            LuotVideo.Add((accountId, soTienTrinh, soSpMoiTienTrinh));
            ChiChayKhoaShops.Add(chiChayKhoaShop);
            Token = ct;
            onProgress?.Invoke("Đang mở list shop…");
            return Cho?.Task ?? Task.FromResult(KetQua);
        }

        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default) => Task.FromResult(false);
        public IReadOnlyList<AutoAccount> ListAccounts() => [];
        public long? DefaultAccountId => null;
        public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default)
            => Task.FromResult(new AutoRunResult(false, ""));
        public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null)
            => Task.FromResult(new AutoRunResult(false, ""));
        public void CloseListShop() => Dong++;
        public bool CoCuaSoListShop => false;
        public event Action? CuaSoListShopDoi { add { } remove { } }
    }
}
