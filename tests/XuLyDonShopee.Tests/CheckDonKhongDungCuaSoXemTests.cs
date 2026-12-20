using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Check đơn KHÔNG còn đụng cửa sổ Xem</b> (plan 2026-12-10-cua-so-list-shop-ve-product-man, gỡ H1): làn Xem thuộc <c>XemLaneHost</c> của Product Man (test ở <c>Shopee.ProductMan.XemLane.Tests</c>).
/// Ở đây chỉ kiểm phía check đơn: Dừng / Dừng đã chọn / Dừng tất cả / lệnh Hub stop-all / Dispose KHÔNG gọi guard đóng cửa sổ Xem; nút "Đóng cửa sổ" chỉ của ngăn chính;
/// guard <see cref="ICuaSoXemGuard"/> vẫn chặn đổi kiểu đăng nhập / quên shop khi cửa sổ Xem của tài khoản đang giữ hồ sơ.
/// (Các test A/B/C/E/I/J cũ về hành vi cửa sổ Xem đã chuyển sang <c>XemLaneHostTests</c>; G_*/H1_* viết lại theo luật mới ở đây.)
/// </summary>
public class CheckDonKhongDungCuaSoXemTests
{
    private sealed class PhienGia(long id) : IAccountSession
    {
        private SessionState _state = SessionState.Stopped;
        public long AccountId { get; } = id;
        public SessionState State => _state;
        public string? StatusText => null;
        public int? ToShipCount => null;
        public bool ReadyForActions => false;
        public bool IsShopLoopRunning => false;
        public DateTime? ThoiDiemVongKe { get; set; }
        public string? LastError => null;
        public System.Diagnostics.Process? BraveProcess => null;
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public event Action? Changed;

        public Task StartAsync() { StartCalls++; _state = SessionState.Running; Changed?.Invoke(); return Task.CompletedTask; }
        public Task StopAsync() { StopCalls++; _state = SessionState.Stopped; Changed?.Invoke(); return Task.CompletedTask; }
        public void MarkQueued() { if (_state == SessionState.Stopped) { _state = SessionState.Queued; Changed?.Invoke(); } }
        public Task<bool> ProcessOrdersAsync() => Task.FromResult(false);
        public Task<bool> CheckOrdersAsync() => Task.FromResult(false);
        public Task<bool> SyncOrdersAsync() => Task.FromResult(false);
        public Task<bool> RedownloadSlipAsync(string orderSn) => Task.FromResult(false);
    }

    private sealed class CuaSoGia : IDisposable
    {
        public System.Diagnostics.Process TienTrinh { get; }

        public CuaSoGia()
        {
            TienTrinh = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c ping -n 60 127.0.0.1",
                CreateNoWindow = true,
                UseShellExecute = false,
            })!;
        }

        public bool Song { get { try { return !TienTrinh.HasExited; } catch { return false; } } }

        public void Dispose()
        {
            try { if (!TienTrinh.HasExited) { TienTrinh.Kill(entireProcessTree: true); } } catch { }
            try { TienTrinh.Dispose(); } catch { }
        }
    }

    /// <summary>Guard giả: nói cửa sổ Xem của <see cref="Chu"/> đang giữ hồ sơ; đếm lệnh đóng.</summary>
    private sealed class GuardGia : ICuaSoXemGuard
    {
        public long? Chu { get; set; }
        public List<long> DaDong { get; } = new();
        public int SoLanHoi;
        public bool ThuocTaiKhoan(long accountId) { SoLanHoi++; return Chu == accountId; }
        public void DongCuaTaiKhoan(long accountId) { DaDong.Add(accountId); if (Chu == accountId) { Chu = null; } }
    }

    private sealed class Rig : IDisposable
    {
        public TempDatabase Temp { get; } = new();
        public AppServices Services { get; }
        public AccountsViewModel Vm { get; }
        public Dictionary<long, PhienGia> Kho { get; } = new();
        public GuardGia Guard { get; } = new();
        public List<CuaSoGia> CuaSo { get; } = new();

        public Rig()
        {
            Services = new AppServices(Temp.Path, id =>
            {
                if (!Kho.TryGetValue(id, out var p)) { Kho[id] = p = new PhienGia(id); }
                return p;
            });
            Services.CuaSoXemGuard = Guard;
            Vm = new AccountsViewModel(Services);
            Services.AcquireAccountLease = (login, ct) => Task.FromResult(new OrdersLeaseResult(true, null));
            Services.ReleaseAccountLease = login => Task.CompletedTask;
        }

        public long ThemTaiKhoan(string email)
        {
            var id = Services.Accounts.Insert(new Account { Email = email, Password = "p" });
            Vm.Reload();
            return id;
        }

        public void Chon(long id) => Vm.SelectedRow = Vm.Accounts.First(a => a.Id == id);

        public CuaSoGia TaoCuaSo() { var c = new CuaSoGia(); CuaSo.Add(c); return c; }

        public void Dispose()
        {
            try { Vm.DatTenLatCatChoTest(null, null, giuCauNoi: false); } catch { }
            foreach (var c in CuaSo) { c.Dispose(); }
            Temp.Dispose();
        }
    }

    private static async Task ChoAsync(Func<bool> dieuKien)
    {
        var han = DateTime.UtcNow.AddSeconds(10);
        while (!dieuKien())
        {
            if (DateTime.UtcNow > han) { throw new TimeoutException("điều kiện chưa đúng sau 10s"); }
            await Task.Delay(20);
        }
    }

    // ═════════════ lát cắt chính độc lập với làn Xem ═════════════

    [StaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C_ChayLatCatChinh_KhongHoiKhongDongGuardXem(bool dongCuaSoKhiXong)
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Guard.Chu = id;
        var chinh = rig.TaoCuaSo();

        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (phien, _, _) =>
        {
            phien.Process = chinh.TienTrinh;
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
        }, dongCuaSoKhiXong: dongCuaSoKhiXong, accountIdChiDinh: id);

        Assert.Empty(rig.Guard.DaDong);
        Assert.Equal(id, rig.Guard.Chu);
        Assert.Equal(!dongCuaSoKhiXong, chinh.Song);
    }

    // ═════════════ "Đóng cửa sổ" chỉ của ngăn chính ═════════════

    [StaFact]
    public async Task F_DongCuaSo_ChiCuaNganChinh_HuyTokenKm_KhongChamGuardXem()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Guard.Chu = id;
        var chinh = rig.TaoCuaSo();
        var daVao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cho = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken ctKm = default;
        var luotKm = rig.Vm.ChayLatCatAsync("KM của Shop", "bd", "đang", async (phien, _, ct) =>
        {
            ctKm = ct;
            phien.Process = chinh.TienTrinh;
            daVao.TrySetResult(true);
            await cho.Task.WaitAsync(TimeSpan.FromSeconds(30));
            return AccountsViewModel.KetLuanLatCat.Chung("xong");
        }, accountIdChiDinh: id);
        await daVao.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(rig.Vm.CoTheDongCuaSo);
        rig.Vm.DongCuaSoXemCommand.Execute(null);

        Assert.True(ctKm.IsCancellationRequested, "ngăn chính là thứ duy nhất 'Đóng cửa sổ' đóng");
        Assert.Empty(rig.Guard.DaDong);
        Assert.Equal(id, rig.Guard.Chu);
        cho.TrySetResult(true);
        try { await luotKm; } catch (OperationCanceledException) { }
    }

    // ═════════════ G: các nút Dừng không đụng Xem (luật mới, thay H1) ═════════════

    [StaFact]
    public async Task G_DungTatCa_KhongDongCuaSoXem()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Guard.Chu = a;

        await rig.Vm.StopAllCommand.ExecuteAsync(null);

        Assert.Empty(rig.Guard.DaDong);
        Assert.Equal(a, rig.Guard.Chu);
    }

    [StaFact]
    public void G_DungDaChon_KhongDongCuaSoXem()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Guard.Chu = a;
        rig.Vm.Accounts.First(r => r.Id == a).IsSelected = true;

        rig.Vm.StopSelectedCommand.Execute(null);

        Assert.Empty(rig.Guard.DaDong);
        Assert.Equal(a, rig.Guard.Chu);
    }

    [StaFact]
    public void G_NutDung_KhongDongCuaSoXem()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(a);
        rig.Guard.Chu = a;

        rig.Vm.StopCommand.Execute(null);

        Assert.Empty(rig.Guard.DaDong);
        Assert.Equal(a, rig.Guard.Chu);
    }

    [StaFact]
    public async Task G_HubStopAll_KhongDongCuaSoXem_NganChinhCuaChuVanDungDuoc()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Guard.Chu = a;
        var chinh = rig.TaoCuaSo();
        rig.Vm.DatTenLatCatChoTest("KM của Shop", a, giuCauNoi: true);

        rig.Vm.XuLyLenhTuHub(HanhDongLenhTuHub.DungTatCa, a, "a@mail.com");

        Assert.Empty(rig.Guard.DaDong);
        Assert.Equal(a, rig.Guard.Chu);
        await Task.Yield();
        Assert.True(chinh.Song);
    }

    [StaFact]
    public void H1_Dispose_VmCheckDon_KhongDongCuaSoXem()
    {
        var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Guard.Chu = a;

        rig.Vm.Dispose();

        Assert.Empty(rig.Guard.DaDong);
        rig.Dispose();
    }

    // ═════════════ H: Chạy không đụng cửa sổ xem ═════════════

    [StaFact]
    public void H_Run_RunSelected_TruyCapTk_KhongDongCuaSoXem()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Guard.Chu = a;

        rig.Vm.RunCommand.Execute(null);

        rig.Services.Sessions.Stop(a);
        rig.Vm.Accounts.First(r => r.Id == a).IsSelected = true;
        rig.Vm.RunSelectedCommand.Execute(null);
        rig.Services.Sessions.Stop(a);
        rig.Vm.TruyCapTk(rig.Vm.Accounts.First(r => r.Id == a));

        Assert.Empty(rig.Guard.DaDong);
        Assert.Equal(a, rig.Guard.Chu);
    }

    // ═════════════ K: đổi kiểu đăng nhập / quên shop hỏi guard ═════════════

    [StaFact]
    public void K_DoiKieuDangNhap_BiTuChoiKhiGuardBaoCuaSoXemDangGiuHoSo_RoiDonCaHaiHoSoKhiNha()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var daDon = new List<string>();
        rig.Vm.DonHoSoTrinhDuyet = (dir, log) => { daDon.Add(dir); return true; };
        rig.Chon(a);
        rig.Guard.Chu = a;     // cửa sổ Xem của A đang mở

        rig.Vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        rig.Vm.SaveCommand.Execute(null);
        Assert.Contains("Cửa sổ list shop của tài khoản này đang mở bên Product Man", rig.Vm.ErrorMessage);   // chỉ cửa sổ Xem giữ ⇒ chỉ đường sang Product Man
        Assert.Contains("Đóng list shop", rig.Vm.ErrorMessage);
        Assert.Empty(daDon);
        Assert.Equal(KieuDangNhap.Subaccount, rig.Services.Accounts.GetById(a)!.KieuDangNhap);
        Assert.Empty(rig.Guard.DaDong);                       // check đơn chỉ HỎI, không tự đóng cửa sổ Xem

        rig.Guard.Chu = null;                                 // người dùng đã đóng cửa sổ Xem (ở Product Man)
        rig.Vm.SaveCommand.Execute(null);

        Assert.Null(rig.Vm.ErrorMessage);
        var baseDir = Path.GetDirectoryName(rig.Services.Database.Path) ?? ".";
        Assert.Equal(new[]
        {
            BrowserProfilePaths.ForAccount(baseDir, a, BrowserLocator.LoaiHoSo),
            BrowserProfilePaths.ForAccountXem(baseDir, a, BrowserLocator.LoaiHoSo),
            BrowserProfilePaths.ForAccountMarketing(baseDir, a, BrowserLocator.LoaiHoSo),
        }, daDon);
    }

    [StaFact]
    public void K_GuardCuaTaiKhoanKhac_KhongChanDoiKieuDangNhap()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        rig.Vm.DonHoSoTrinhDuyet = (dir, log) => true;
        rig.Chon(a);
        rig.Guard.Chu = b;

        rig.Vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        rig.Vm.SaveCommand.Execute(null);

        Assert.Null(rig.Vm.ErrorMessage);
        Assert.Equal(KieuDangNhap.VaoThang, rig.Services.Accounts.GetById(a)!.KieuDangNhap);
    }

    [StaFact]
    public void K_KhongCoGuard_KhongNem_DoiKieuBinhThuong()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Services.CuaSoXemGuard = null;
        rig.Vm.DonHoSoTrinhDuyet = (dir, log) => true;
        rig.Chon(a);

        rig.Vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        rig.Vm.SaveCommand.Execute(null);

        Assert.Null(rig.Vm.ErrorMessage);
    }

    // ═════════════ L: cờ nút không tính Xem ═════════════

    [StaFact]
    public void L_CoTheDongCuaSo_VaCanStop_KhongTinhCuaSoXem()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(a);
        rig.Guard.Chu = a;     // cửa sổ Xem đang mở bên Product Man

        Assert.False(rig.Vm.CoTheDongCuaSo);
        Assert.False(rig.Vm.CanStop);
    }
}
