using System.Reflection;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Kết cục của khung lát cắt chính</b> <c>ChayLatCatAsync(baoKetCuc)</c> (S2): MỌI lối ra (từ chối im lặng vì bận / bị chặn / không mượn được hồ sơ / xong / huỷ / lỗi) báo ĐÚNG MỘT <c>KetCucLatCat</c>
/// SAU khi dọn dẹp xong; callback ném không phá khung. Phần "Mở shop" / cửa sổ Xem của file cũ <c>MoShopVmTests</c> đã chuyển sang <c>Shopee.ProductMan.XemLane.Tests/MoShopHostTests</c>.
/// </summary>
public class KetCucLatCatTests
{
    // ═════════════ giàn giáo ═════════════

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

        public void Dispose()
        {
            try { if (!TienTrinh.HasExited) { TienTrinh.Kill(entireProcessTree: true); } } catch { }
            try { TienTrinh.Dispose(); } catch { }
        }
    }

    private sealed class Rig : IDisposable
    {
        public TempDatabase Temp { get; } = new();
        public AppServices Services { get; }
        public AccountsViewModel Vm { get; }
        public Dictionary<long, PhienGia> Kho { get; } = new();
        public int SoLanXinKhoa;
        public int SoLanNhaKhoa;
        public bool KhoaDuoc = true;
        public string MayGiu = "MAY-KHAC";

        public Rig()
        {
            // Factory phiên giả vào từ CTOR (xem MoListShopTests.DungVm).
            Services = new AppServices(Temp.Path, id =>
            {
                if (!Kho.TryGetValue(id, out var p)) { Kho[id] = p = new PhienGia(id); }
                return p;
            });
            Vm = new AccountsViewModel(Services);
            Services.AcquireAccountLease = (login, ct) =>
            {
                SoLanXinKhoa++;
                return Task.FromResult(KhoaDuoc ? new OrdersLeaseResult(true, null) : new OrdersLeaseResult(false, MayGiu));
            };
            Services.ReleaseAccountLease = login => { SoLanNhaKhoa++; return Task.CompletedTask; };
        }

        public long ThemTaiKhoan(string email, KieuDangNhap kieu = KieuDangNhap.Subaccount)
        {
            var id = Services.Accounts.Insert(new Account { Email = email, Password = "p", KieuDangNhap = kieu });
            Vm.Reload();
            return id;
        }

        public void Chon(long id) => Vm.SelectedRow = Vm.Accounts.First(a => a.Id == id);

        public void Dispose()
        {
            // Test nào để cửa sổ lại (tiến trình giả còn sống) phải ĐÓNG nó khi DB còn sống: tiến trình chết SAU khi DB đã xoá thì sự kiện Exited
            // chạy TraHoSo trên DB không còn → ném trên thread pool → sập cả testhost (đã gặp).
            // Hai ngăn: lần một đóng cửa sổ XEM (nếu có), lần hai (ngăn xem trống) đóng cửa sổ lát cắt hồ sơ chính.
            try { Vm.DongCuaSoXemCommand.Execute(null); } catch { /* dọn dẹp best-effort */ }
            Temp.Dispose();
        }
    }


    private static void GiaVoDangChay(AccountsViewModel vm, string? ten, long? taiKhoan)
        => vm.DatTenLatCatChoTest(ten, taiKhoan, giuCauNoi: true);

    private static void DatCo(AccountsViewModel vm, string ten, bool v)
    {
        var f = typeof(AccountsViewModel).GetField(ten, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(f);
        f!.SetValue(vm, v);
    }

    // ═════════════ 1. KẾT CỤC của khung ═════════════

    private static (List<AccountsViewModel.KetCucLatCat> Ds, Action<AccountsViewModel.KetCucLatCat> Cb) Nghe()
    {
        var ds = new List<AccountsViewModel.KetCucLatCat>();
        return (ds, k => ds.Add(k));
    }

    private static Task<AccountsViewModel.KetLuanLatCat> ThanXong(OrdersBridgeSession _, OrdersLoginParams __, CancellationToken ___)
        => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));

    [StaFact]
    public async Task KetCuc_KhongCoTaiKhoan_BaoDungMotLan_KhongXinKhoa()
    {
        using var rig = new Rig();
        var (ds, cb) = Nghe();

        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", ThanXong, baoKetCuc: cb);

        var k = Assert.Single(ds);
        Assert.Equal(AccountsViewModel.KieuKetCucLatCat.KhongCoTaiKhoan, k.Kieu);
        Assert.Equal(0, rig.SoLanXinKhoa);
    }

    [StaFact]
    public async Task KetCuc_BiChanTinhNang_TaiKhoanVaoThangKhongDuocPhep()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("thang@mail.com", KieuDangNhap.VaoThang);
        rig.Chon(id);
        var (ds, cb) = Nghe();
        var thanDuocGoi = false;

        await rig.Vm.ChayLatCatAsync("Tính năng lạ", "bd", "đang", (_, _, _) => { thanDuocGoi = true; return ThanXong(null!, null!, default); },
            choPhepVaoThang: false, baoKetCuc: cb);

        Assert.Equal(AccountsViewModel.KieuKetCucLatCat.BiChanTinhNang, Assert.Single(ds).Kieu);
        Assert.False(thanDuocGoi);
        Assert.Equal(0, rig.SoLanXinKhoa);   // chặn Ở CỬA VÀO, trước cả khoá xuyên máy
    }

    [StaFact]
    public async Task KetCuc_DangBan_TuChoiImLang_KhongDungVaoCoDangChay()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("ban@mail.com");
        rig.Chon(id);
        GiaVoDangChay(rig.Vm, "KM của Shop", id);
        var (ds, cb) = Nghe();
        var thanDuocGoi = false;

        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (_, _, _) => { thanDuocGoi = true; return ThanXong(null!, null!, default); }, baoKetCuc: cb);

        var k = Assert.Single(ds);
        Assert.Equal(AccountsViewModel.KieuKetCucLatCat.DangBan, k.Kieu);
        Assert.Equal("KM của Shop", k.ThongDiep);   // nói ĐÚNG việc đang giữ cầu nối
        Assert.False(thanDuocGoi);
        Assert.Equal(0, rig.SoLanXinKhoa);
        Assert.Equal("KM của Shop", rig.Vm.TenLatCatDangChay);   // việc ĐANG chạy không bị khung từ chối đụng tới
    }

    [StaFact]
    public async Task KetCuc_KhongMuonDuocHoSo_MayKhacGiuKhoa_ChuaMoGi()
    {
        using var rig = new Rig { KhoaDuoc = false, MayGiu = "MAY-GIU-1" };
        var id = rig.ThemTaiKhoan("khoa@mail.com");
        rig.Chon(id);
        var (ds, cb) = Nghe();
        var thanDuocGoi = false;

        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (_, _, _) => { thanDuocGoi = true; return ThanXong(null!, null!, default); }, baoKetCuc: cb);

        var k = Assert.Single(ds);
        Assert.Equal(AccountsViewModel.KieuKetCucLatCat.KhongMuonDuocHoSo, k.Kieu);
        Assert.Contains("MAY-GIU-1", k.ThongDiep);
        Assert.False(thanDuocGoi);
    }

    [StaFact]
    public async Task KetCuc_HoanTat_BiHuy_Loi_MoiLoiRaMotKetCuc_ThanDuocGoiDungKhiCan()
    {
        // xong
        using (var rig = new Rig())
        {
            rig.Chon(rig.ThemTaiKhoan("a@mail.com"));
            var (ds, cb) = Nghe();
            await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", ThanXong, baoKetCuc: cb);
            var k = Assert.Single(ds);
            Assert.Equal(AccountsViewModel.KieuKetCucLatCat.HoanTat, k.Kieu);
            Assert.Equal("xong", k.ThongDiep);
        }

        // huỷ giữa chừng (người dùng bấm Dừng / Đóng cửa sổ)
        using (var rig = new Rig())
        {
            rig.Chon(rig.ThemTaiKhoan("b@mail.com"));
            var (ds, cb) = Nghe();
            await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (_, _, _) => throw new OperationCanceledException(), baoKetCuc: cb);
            Assert.Equal(AccountsViewModel.KieuKetCucLatCat.BiHuy, Assert.Single(ds).Kieu);
        }

        // lỗi
        using (var rig = new Rig())
        {
            rig.Chon(rig.ThemTaiKhoan("c@mail.com"));
            var (ds, cb) = Nghe();
            await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (_, _, _) => throw new InvalidOperationException("hỏng giữa chừng"), baoKetCuc: cb);
            var k = Assert.Single(ds);
            Assert.Equal(AccountsViewModel.KieuKetCucLatCat.Loi, k.Kieu);
            Assert.Equal("hỏng giữa chừng", k.ThongDiep);
        }
    }

    [StaFact]
    public async Task KetCuc_BaoSauKhiDonDepXong_KhoaDaNha_CoDaHa_KhongCuaSo()
    {
        using var rig = new Rig();
        rig.Chon(rig.ThemTaiKhoan("don-dep@mail.com"));
        int? nhaLucBao = null; bool? khongDangChay = null; bool? khongCuaSo = null; string? tenViec = "chua";

        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", ThanXong, baoKetCuc: _ =>
        {
            nhaLucBao = rig.SoLanNhaKhoa;
            khongDangChay = !rig.Vm.DangChayFlashHoacCauNoi();
            khongCuaSo = !rig.Vm.CoTheDongCuaSo;
            tenViec = rig.Vm.TenLatCatDangChay;
        });

        Assert.Equal(1, nhaLucBao);        // khoá xuyên máy đã NHẢ trước khi báo kết cục
        Assert.True(khongDangChay);
        Assert.True(khongCuaSo);
        Assert.Null(tenViec);
    }

    [StaFact]
    public async Task KetCuc_CallbackNem_KhongPhaKhung_LuotSauVanChayDuoc()
    {
        using var rig = new Rig();
        rig.Chon(rig.ThemTaiKhoan("nem@mail.com"));

        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", ThanXong, baoKetCuc: _ => throw new InvalidOperationException("người nghe hỏng"));

        Assert.Equal(1, rig.SoLanNhaKhoa);
        Assert.Null(rig.Vm.TenLatCatDangChay);

        var (ds, cb) = Nghe();
        await rig.Vm.ChayLatCatAsync("Việc thử 2", "bd", "đang", ThanXong, baoKetCuc: cb);
        Assert.Equal(AccountsViewModel.KieuKetCucLatCat.HoanTat, Assert.Single(ds).Kieu);
    }
}
