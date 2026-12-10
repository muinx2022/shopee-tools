using System.Reflection;
using System.Text.RegularExpressions;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using static XuLyDonShopee.App.ViewModels.AccountsViewModel;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>"Quản lý SP" ở tầng VM</b> (plan 2026-12-09-quan-ly-sp-qua-cua-so-xem): bấm việc ⇒ đóng cửa sổ xem cũ → chờ lượt xem cũ thoát → mở lại list shop trên khung xem → vòng shop. VM thật trên SQLite tạm,
/// thân GIẢ (<see cref="AccountsViewModel.ThanQuanLySp"/> / <see cref="AccountsViewModel.ThanMoListShop"/>), cửa sổ xem giả là tiến trình <c>ping</c> rẻ. KHÔNG Brave.
/// </summary>
public class QuanLySpViewModelTests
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
        public int StopCalls { get; private set; }
        public event Action? Changed;
        public Task StartAsync() { _state = SessionState.Running; Changed?.Invoke(); return Task.CompletedTask; }
        public Task StopAsync() { StopCalls++; _state = SessionState.Stopped; Changed?.Invoke(); return Task.CompletedTask; }
        public void MarkQueued() { }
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
                FileName = "cmd.exe", Arguments = "/c ping -n 60 127.0.0.1", CreateNoWindow = true, UseShellExecute = false,
            })!;
        }
        public bool Song { get { try { return !TienTrinh.HasExited; } catch { return false; } } }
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
        public List<CuaSoGia> CuaSo { get; } = new();
        public int SoLanXinKhoa;
        public List<QuanLySpViewModel> DaHien { get; } = new();
        public List<string> Khoa { get; } = new();
        public List<ViecQuanLySp> Viec { get; } = new();
        public List<LanCauNoi> Lan { get; } = new();

        public Rig()
        {
            Services = new AppServices(Temp.Path, id =>
            {
                if (!Kho.TryGetValue(id, out var p)) { Kho[id] = p = new PhienGia(id); }
                return p;
            });
            Vm = new AccountsViewModel(Services);
            Vm.DonTamLanXem = _ => { };
            Vm.HienFormQuanLySp = f => DaHien.Add(f);
            Services.AcquireAccountLease = (login, ct) => { SoLanXinKhoa++; return Task.FromResult(new OrdersLeaseResult(true, null)); };
            Services.ReleaseAccountLease = login => Task.CompletedTask;
        }

        public long ThemTaiKhoan(string email, KieuDangNhap kieu = KieuDangNhap.Subaccount)
        {
            var id = Services.Accounts.Insert(new Account { Email = email, Password = "p", KieuDangNhap = kieu });
            Vm.Reload();
            return id;
        }

        public void Chon(long id) => Vm.SelectedRow = Vm.Accounts.First(a => a.Id == id);

        public CuaSoGia TaoCuaSo() { var c = new CuaSoGia(); CuaSo.Add(c); return c; }

        /// <summary>Hủy sự kiện Exited của cửa sổ xem giả (production chạy qua RunOnUi; trong test nó nổ trên thread-pool).</summary>
        public void TatSuKienThoatXem()
        {
            var f = typeof(AccountsViewModel).GetField("_xemCuaSo", BindingFlags.Instance | BindingFlags.NonPublic)!;
            if (f.GetValue(Vm) is System.Diagnostics.Process p) { try { p.EnableRaisingEvents = false; } catch { } }
        }

        /// <summary>Thân "Mở list shop" giả để lại <paramref name="cs"/> làm cửa sổ xem.</summary>
        public void RotMoListShop(CuaSoGia cs)
            => Vm.ThanMoListShop = (phien, login, ct) =>
            {
                phien.Process = cs.TienTrinh;
                return Task.FromResult(new OrdersBridgeSliceResult([new ShopListItem("1", "Shop Một", "shop.mot")], null, null, false, null));
            };

        /// <summary>Thân Quản lý SP giả: <paramref name="chay"/> nhận (việc, khoá, tiến độ, kết quả, ct); mặc định ghi lại việc/khoá/làn rồi xong ngay.</summary>
        public void RotQuanLySp(Func<OrdersBridgeSession, ViecQuanLySp, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, CancellationToken, Task<KetQuaQuanLySp>>? chay = null)
            => Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, ct) =>
            {
                Viec.Add(viec);
                Khoa.Add(khoa);
                Lan.Add((LanCauNoi)typeof(OrdersBridgeSession).GetField("_lan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!);
                if (chay is not null) { return chay(phien, viec, khoa, tienDo, khiXong, ct); }
                var shops = new List<KetQuaQuanLySpMotShop> { new("shop.mot", "Shop Một", true, "xong") };
                khiXong(shops[0]);
                return Task.FromResult(new KetQuaQuanLySp(shops, 1, false, null, null));
            };

        /// <summary>Mở cửa sổ tiến độ cho tài khoản đang chọn (như trước khi nút chuyển sang ribbon); trả lý do không mở (null = đã hiện).</summary>
        public string? MoFormDangChon() => Vm.TaiKhoanDangChonChoTuDong is long id ? Vm.MoFormTuDong(id) : null;

        public async Task<QuanLySpViewModel> MoFormAsync(long id)
        {
            Chon(id);
            MoFormDangChon();
            await Task.Yield();
            return Assert.Single(DaHien.Distinct());
        }

        public void Dispose()
        {
            try { Vm.DongCuaSoXemCommand.Execute(null); } catch { }
            foreach (var c in CuaSo) { c.Dispose(); }
            Temp.Dispose();
        }
    }

    private static string Nhat(Rig rig, string email) => string.Join("\n", rig.Services.Log.Snapshot(email).Select(e => e.Message));

    // ═════════════ mở form ═════════════

    [Fact]
    public void MoForm_KhongModal_TaoVmMotLan_MoLaiDungLaiCungVm()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);

        rig.MoFormDangChon();
        rig.MoFormDangChon();

        Assert.Equal(2, rig.DaHien.Count);
        Assert.Same(rig.DaHien[0], rig.DaHien[1]);
        Assert.Same(rig.DaHien[0], rig.Vm.FormQuanLySp);
        Assert.Equal(id, rig.DaHien[0].AccountId);
        Assert.False(rig.DaHien[0].DangChay);
        Assert.Contains("Product Man", rig.DaHien[0].GhiChuText);
        Assert.DoesNotContain("Shopee Upload", rig.DaHien[0].GhiChuText);
        Assert.Contains("ĐĂNG", rig.DaHien[0].GhiChuText);
        Assert.Contains("Tự động Product Man", rig.DaHien[0].TieuDe);
    }

    [Fact]
    public void MoForm_ChuaChonTaiKhoan_KhongLamGi()
    {
        using var rig = new Rig();
        rig.MoFormDangChon();
        Assert.Empty(rig.DaHien);
    }

    [Fact]
    public void MoForm_TaiKhoanVaoThang_BiChan_GhiNhatKy_KhongHienForm()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("thang@mail.com", KieuDangNhap.VaoThang);
        rig.Chon(id);

        rig.MoFormDangChon();

        Assert.Empty(rig.DaHien);
        Assert.Null(rig.Vm.FormQuanLySp);
        Assert.Contains("Tự động Product Man", Nhat(rig, "thang@mail.com"));
    }

    // ═════════════ chạy việc ═════════════

    [Fact]
    public async Task BamDongBo_KhiCuaSoXemDangMo_CuaSoCuBiDongTruoc_KhongDungCheckDon_KhongXinKhoa_LanXem()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cuaSoCu = rig.TaoCuaSo();
        rig.RotMoListShop(cuaSoCu);
        await rig.Vm.MoListShopCommand.ExecuteAsync(null);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        rig.TatSuKienThoatXem();

        var cuaSoMoi = rig.TaoCuaSo();
        var cuaSoCuConSongLucThan = true;
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, ct) =>
        {
            cuaSoCuConSongLucThan = cuaSoCu.Song;                    // thân mới chạy ⇒ cửa sổ cũ PHẢI đã chết
            rig.Viec.Add(viec);
            rig.Khoa.Add(khoa);
            rig.Lan.Add((LanCauNoi)typeof(OrdersBridgeSession).GetField("_lan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!);
            phien.Process = cuaSoMoi.TienTrinh;
            var mot = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "xong");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };
        var form = await rig.MoFormAsync(id);

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);

        Assert.False(cuaSoCuConSongLucThan);
        Assert.Equal(new[] { ViecQuanLySp.DongBo }, rig.Viec);
        Assert.Equal(new[] { LanCauNoi.Xem }, rig.Lan);
        Assert.Equal(0, rig.SoLanXinKhoa);
        Assert.All(rig.Kho.Values, p => Assert.Equal(0, p.StopCalls));
        Assert.False(form.DangChay);
        Assert.StartsWith("Đồng bộ SP xong 1/1 shop", form.TrangThai);
        Assert.Single(form.KetQua);
        // Hết lượt: cửa sổ xem MỚI ở lại (như Mở list shop).
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(cuaSoMoi.Song);
        Assert.Matches("^[0-9a-f]{32}$", rig.Khoa[0]);
    }

    // ═════════════ Tự động Product Man (plan 2026-12-10): đường vào của ribbon ═════════════

    [Fact]
    public void TaiKhoanChoTuDong_LietKeTaiKhoanDaLuu_MacDinhLaTaiKhoanDangChon()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        Assert.Null(rig.Vm.TaiKhoanDangChonChoTuDong);
        rig.Chon(b);

        Assert.Equal(new[] { (a, "a@mail.com"), (b, "b@mail.com") }, rig.Vm.TaiKhoanChoTuDong().OrderBy(x => x.Id).ToArray());
        Assert.Equal(b, rig.Vm.TaiKhoanDangChonChoTuDong);
    }

    [Fact]
    public async Task MoListShopChoTaiKhoan_NhanIdChiDinh_KhongPhaiTaiKhoanDangChon()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        rig.Chon(a);                                                // màn Tài khoản đang ở A, ribbon chọn B
        rig.RotMoListShop(rig.TaoCuaSo());

        await rig.Vm.MoListShopChoTaiKhoanAsync(b);

        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Equal(b, rig.Vm.TaiKhoanCuaSoHoSoXem);
        Assert.Equal(0, rig.SoLanXinKhoa);
        Assert.All(rig.Kho.Values, p => Assert.Equal(0, p.StopCalls));
    }

    [Fact]
    public async Task ChayTuDong_XoaNhap_DongCuaSoXemCu_DoiThoatRoiMoLai_TruyenViecXoaNhap_ListShopOLai()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cuaSoCu = rig.TaoCuaSo();
        rig.RotMoListShop(cuaSoCu);
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);                 // "Mở list shop" để lại cửa sổ cũ
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        rig.TatSuKienThoatXem();
        var cuaSoMoi = rig.TaoCuaSo();
        var cuSongLucThan = true;
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, ct) =>
        {
            cuSongLucThan = cuaSoCu.Song;
            phien.Process = cuaSoMoi.TienTrinh;
            rig.Viec.Add(viec);
            var mot = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "Shop không có bản nháp nào để xoá.");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
        };

        var (daChay, cau) = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);

        Assert.True(daChay);
        Assert.False(cuSongLucThan);                                  // cửa sổ cũ ĐÃ bị đóng trước khi thân chạy
        Assert.Equal(new[] { ViecQuanLySp.XoaNhap }, rig.Viec);
        Assert.StartsWith("Xoá bản nháp xong 1/1 shop", cau);
        Assert.Equal(0, rig.SoLanXinKhoa);                            // không xin khoá xuyên máy, không dừng check đơn
        Assert.All(rig.Kho.Values, p => Assert.Equal(0, p.StopCalls));
        // M-a: XOÁ BẢN NHÁP xong ⇒ cửa sổ xem (mang cờ xoá) bị ĐÓNG, không nằm lại (khác Đồng bộ / Gắn video — cửa sổ ở lại).
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);
        Assert.True(await DoiAsync(() => !cuaSoMoi.Song));
        Assert.Equal("Xoá bản nháp", Assert.Single(rig.DaHien.Distinct()).KetQua.Single().Viec);
    }

    [Fact]
    public async Task ChayTuDong_HuyBangToken_DungLuot_DongCuaSoXem_KhongMoGiKhiHuyTruoc()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var vao = new TaskCompletionSource();
        rig.RotQuanLySp(async (phien, viec, khoa, tienDo, khiXong, ct) =>
        {
            vao.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        });
        using var cts = new CancellationTokenSource();

        var chay = rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo, cts.Token);
        await vao.Task;
        cts.Cancel();
        var kq = await chay;

        Assert.True(kq.DaChay);
        Assert.Contains("Đã dừng", kq.Cau);
        Assert.False(rig.Vm.DangChayTuDong);

        // Token đã huỷ TRƯỚC khi bấm: không chạy gì ("Đã dừng"), thân KHÔNG chạy lần nữa.
        var soLanThan = rig.Viec.Count;
        using var daHuy = new CancellationTokenSource();
        daHuy.Cancel();
        var kq2 = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo, daHuy.Token);
        Assert.False(kq2.DaChay);
        Assert.Contains("Đã dừng", kq2.Cau);
        Assert.Equal(soLanThan, rig.Viec.Count);
    }

    [Fact]
    public async Task ChayTuDong_TaiKhoanVaoThang_BiChan_KhongChayGi()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("thang@mail.com", KieuDangNhap.VaoThang);
        rig.RotQuanLySp();

        var (daChay, cau) = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);

        Assert.False(daChay);
        Assert.Contains("Tự động Product Man", cau);
        Assert.Empty(rig.Viec);
        Assert.Empty(rig.DaHien);
    }

    [Fact]
    public async Task DongListShop_DongCuaSoXem_VaHuyLuotTuDongDangChay()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cs = rig.TaoCuaSo();
        rig.RotMoListShop(cs);
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        rig.Vm.DongListShop();
        for (var i = 0; i < 100 && rig.Vm.CuaSoHoSoXemDangMo; i++) { await Task.Delay(50); }

        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
    }

    [Fact]
    public async Task BamKhiLuotXemDangMoDo_ChoLuotCuThoatRoiChay_KhongTraDangBan()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        // "Mở list shop" đang kẹt (chờ đăng nhập) — thân tôn trọng token.
        var bat = new TaskCompletionSource();
        rig.Vm.ThanMoListShop = async (phien, login, ct) =>
        {
            bat.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        };
        var luotCu = rig.Vm.MoListShopCommand.ExecuteAsync(null);
        await bat.Task;
        Assert.True(rig.Vm.DangMoHoSoXem);
        rig.RotQuanLySp();
        var form = await rig.MoFormAsync(id);

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.Video);
        await luotCu;

        Assert.Equal(new[] { ViecQuanLySp.Video }, rig.Viec);          // thân Quản lý SP ĐÃ chạy (không bị DangBan nuốt)
        Assert.StartsWith("Gắn video xong", form.TrangThai);
        Assert.False(rig.Vm.DangMoHoSoXem);
    }

    [Fact]
    public async Task Dung_HuyLuotDangChay_NutSangLai_CauDaDung()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        var batDau = new TaskCompletionSource();
        rig.RotQuanLySp(async (phien, viec, khoa, tienDo, khiXong, ct) =>
        {
            batDau.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        });
        var form = await rig.MoFormAsync(id);

        var chay = rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);
        await batDau.Task;
        Assert.True(form.DangChay);
        Assert.True(form.DungCommand.CanExecute(null));
        form.DungCommand.Execute(null);
        await chay;

        Assert.False(form.DangChay);
        Assert.Equal("Đã dừng Đồng bộ SP.", form.TrangThai);
        Assert.False(rig.Vm.DangMoHoSoXem);
        Assert.False(form.DungCommand.CanExecute(null));
    }

    [Fact]
    public async Task NutViec_MoKhiDangChay_VaMoLaiKhiXong()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        var vaoThan = new TaskCompletionSource();
        var thaThan = new TaskCompletionSource();
        rig.RotQuanLySp(async (phien, viec, khoa, tienDo, khiXong, ct) =>
        {
            vaoThan.TrySetResult();
            await thaThan.Task;
            return new KetQuaQuanLySp([], 0, false, null, null);
        });
        var form = await rig.MoFormAsync(id);
        Assert.False(form.DangChay);
        Assert.False(rig.Vm.DangChayTuDong);
        Assert.False(form.DungCommand.CanExecute(null));

        var chay = rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        await vaoThan.Task;
        Assert.True(form.DangChay);
        Assert.True(rig.Vm.DangChayTuDong);
        Assert.True(form.DungCommand.CanExecute(null));

        // Mở form lại khi đang chạy: đưa form CŨ lên trước, không dựng form mới.
        rig.MoFormDangChon();
        Assert.Same(form, rig.DaHien.Last());

        // Một lượt một lúc: bấm việc thứ hai khi đang chạy ⇒ KHÔNG chạy, trả lý do (thân giả chỉ vào MỘT lần).
        var thuHai = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.Video);
        Assert.False(thuHai.DaChay);
        Assert.Contains("một lượt một lúc", thuHai.Cau);
        Assert.Equal([ViecQuanLySp.DongBo], rig.Viec);

        thaThan.SetResult();
        var xong = await chay;
        Assert.True(xong.DaChay);
        Assert.False(form.DangChay);
        Assert.False(rig.Vm.DangChayTuDong);
        Assert.False(form.DungCommand.CanExecute(null));
    }

    [Fact]
    public async Task TienDoVaKetQuaTungShop_HienDan_CauTongKetCuoi_NhatKyTaiKhoan()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.RotQuanLySp((phien, viec, khoa, tienDo, khiXong, ct) =>
        {
            tienDo(new TienDoQuanLySp(2, 3, "Shop Hai", "Đang gắn video: SP 5/100"));
            var m1 = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "Gắn video xong: gắn 5");
            var m2 = new KetQuaQuanLySpMotShop("shop.hai", "Shop Hai", false, "Chưa mở app Shopee Upload");
            khiXong(m1);
            khiXong(m2);
            return Task.FromResult(new KetQuaQuanLySp([m1, m2], 3, false, "chưa mở app Shopee Upload", null));
        });
        var form = await rig.MoFormAsync(id);
        var doiTrangThai = new List<string>();
        form.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(QuanLySpViewModel.TrangThai)) { doiTrangThai.Add(form.TrangThai); } };

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.Video);

        Assert.Contains("Shop 2/3 · Shop Hai · Đang gắn video: SP 5/100", doiTrangThai);
        Assert.Equal(2, form.KetQua.Count);
        Assert.Equal(new DongKetQuaQuanLySp("Shop Một", "Gắn video", "Gắn video xong: gắn 5", true), form.KetQua[0]);
        Assert.False(form.KetQua[1].Ok);
        Assert.StartsWith("Gắn video xong 1/3 shop, lỗi 1: Shop Hai", form.TrangThai);
        Assert.Contains("DỪNG SỚM", form.TrangThai);
        var nhat = Nhat(rig, "a@mail.com");
        Assert.Contains("[Tự động Product Man] Shop Một: xong", nhat);
        Assert.Contains("[Tự động Product Man] Shop Hai: LỖI", nhat);
    }

    [Fact]
    public async Task MoiLuot_KhoaMoi_VaLuotSauXoaBangCu()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.RotQuanLySp();
        var form = await rig.MoFormAsync(id);

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);
        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);

        Assert.Equal(2, rig.Khoa.Count);
        Assert.NotEqual(rig.Khoa[0], rig.Khoa[1]);
        Assert.Single(form.KetQua);                                // bảng của lượt trước đã bị xoá khi lượt mới bắt đầu
    }

    [Fact]
    public async Task ThanNem_Loi_NutSangLai_CauLoi_KhongNemRaNgoai()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.RotQuanLySp((phien, viec, khoa, tienDo, khiXong, ct) => throw new InvalidOperationException("nổ"));
        var form = await rig.MoFormAsync(id);

        await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);

        Assert.False(form.DangChay);
        Assert.Contains("nổ", form.TrangThai);
        Assert.False(rig.Vm.DangMoHoSoXem);
    }

    [Fact]
    public async Task LuotXemCuKhongThoat_QuaHan_BaoLoi_KhongChayThanMoi()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var truoc = AccountsViewModel.HanChoLuotXemThoat;
        try
        {
            AccountsViewModel.HanChoLuotXemThoat = TimeSpan.FromMilliseconds(150);
            var bat = new TaskCompletionSource();
            var thaCu = new TaskCompletionSource();
            // Thân cũ phớt lờ huỷ (kẹt) — mô phỏng lượt xem không thoát.
            rig.Vm.ThanMoListShop = async (phien, login, ct) => { bat.TrySetResult(); await thaCu.Task; return new OrdersBridgeSliceResult([], null, null, false, null); };
            var luotCu = rig.Vm.MoListShopCommand.ExecuteAsync(null);
            await bat.Task;
            rig.RotQuanLySp();
            var form = await rig.MoFormAsync(id);

            await rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);

            Assert.Empty(rig.Viec);
            Assert.Contains("chưa thoát", form.TrangThai);
            Assert.False(form.DangChay);
            thaCu.SetResult();
            await luotCu;
        }
        finally { AccountsViewModel.HanChoLuotXemThoat = truoc; }
    }

    // ═════════════ vòng sửa sau phản biện: H1 (Dừng lúc CHỜ lượt xem cũ) + L3 (form cũ của tài khoản khác) ═════════════

    [Theory]
    [InlineData("form")]
    [InlineData("dung")]
    [InlineData("dungDaChon")]
    [InlineData("dungTatCa")]
    [InlineData("hub")]
    public async Task H1_DungLucDangChoLuotXemCuThoat_ThanKhongBaoGioDuocGoi_VaThoatNgay(string cach)
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var truoc = AccountsViewModel.HanChoLuotXemThoat;
        try
        {
            AccountsViewModel.HanChoLuotXemThoat = TimeSpan.FromSeconds(30);   // dài: nếu Dừng không cắt được lúc chờ thì test treo tới hạn này
            var bat = new TaskCompletionSource();
            var thaCu = new TaskCompletionSource();
            rig.Vm.ThanMoListShop = async (phien, login, ct) => { bat.TrySetResult(); await thaCu.Task; return new OrdersBridgeSliceResult([], null, null, false, null); };   // lượt cũ phớt lờ huỷ
            var luotCu = rig.Vm.MoListShopCommand.ExecuteAsync(null);
            await bat.Task;
            rig.RotQuanLySp();
            var form = await rig.MoFormAsync(id);

            var chay = rig.Vm.ChayQuanLySpAsync(id, ViecQuanLySp.DongBo);
            var dl = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < dl && !form.DangChay) { await Task.Delay(10); }
            Assert.True(form.DangChay);
            await Task.Delay(100);                                              // đang nằm trong lúc chờ lượt cũ thoát
            Assert.False(chay.IsCompleted);

            switch (cach)
            {
                case "form": form.DungCommand.Execute(null); break;
                case "dung": rig.Vm.StopCommand.Execute(null); break;
                case "dungDaChon": rig.Vm.Accounts.First(a => a.Id == id).IsSelected = true; rig.Vm.StopSelectedCommand.Execute(null); break;
                case "dungTatCa": await rig.Vm.StopAllCommand.ExecuteAsync(null); break;
                case "hub": rig.Vm.XuLyLenhTuHub(HanhDongLenhTuHub.DungTatCa, id, "a@mail.com"); break;
            }

            var xong = await Task.WhenAny(chay, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.True(xong == chay, "Dừng lúc chờ lượt xem cũ phải kết thúc lượt Quản lý SP ngay");
            Assert.Empty(rig.Viec);                                             // thân KHÔNG được gọi
            Assert.Empty(rig.Khoa);
            Assert.False(form.DangChay);
            Assert.Equal("Đã dừng Đồng bộ SP.", form.TrangThai);
            thaCu.SetResult();
            await luotCu;
            Assert.False(rig.Vm.DangMoHoSoXem);                                 // không có cửa sổ / khung nào được mở sau đó
        }
        finally { AccountsViewModel.HanChoLuotXemThoat = truoc; }
    }

    [Fact]
    public async Task H1_DungCuaTaiKhoanKhac_KhongHuyLuotQuanLySpDangCho()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var khac = rig.ThemTaiKhoan("b@mail.com");
        rig.Chon(a);
        var ct = new TaskCompletionSource();
        rig.RotQuanLySp(async (phien, viec, khoa, tienDo, khiXong, token) =>
        {
            ct.TrySetResult();
            await Task.Delay(300, CancellationToken.None);
            token.ThrowIfCancellationRequested();
            return new KetQuaQuanLySp([], 0, false, null, null);
        });
        var form = await rig.MoFormAsync(a);
        var chay = rig.Vm.ChayQuanLySpAsync(a, ViecQuanLySp.DongBo);
        await ct.Task;
        rig.Vm.XuLyLenhTuHub(HanhDongLenhTuHub.DungTatCa, khac, "b@mail.com");   // dừng tài khoản KHÁC
        await chay;
        Assert.DoesNotContain("Đã dừng", form.TrangThai);
    }

    [Fact]
    public async Task L3_FormCuCuaTaiKhoanTruoc_BamViec_BaoRoRang_KhongImLang()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        rig.RotQuanLySp();
        var formA = await rig.MoFormAsync(a);
        rig.Chon(b);
        rig.MoFormDangChon();                              // form A đang rảnh: form mới thuộc B thay VM
        var formB = rig.DaHien.Last();
        Assert.NotSame(formA, formB);
        Assert.Equal(b, formB.AccountId);

        await rig.Vm.ChayQuanLySpAsync(a, ViecQuanLySp.DongBo);                  // chạy cho tài khoản A khi VM hiện tại thuộc B (form CŨ)
        await Task.Delay(100);

        Assert.Empty(rig.Viec);                                                  // không chạy gì
        Assert.Contains("thuộc tài khoản khác", rig.Vm.BusyStatus);
        Assert.Contains("thuộc tài khoản khác", Nhat(rig, "a@mail.com"));
    }

    [StaFact]
    public void L3_DialogService_FormMoiChoTaiKhoanKhac_GanVmMoiVaoCuaSoCu_KhongDeCuaSoGiuVmCu()
    {
        var chu = new System.Windows.Window { Width = 10, Height = 10, Left = -5000, Top = -5000, ShowInTaskbar = false, WindowStyle = System.Windows.WindowStyle.None };
        chu.Show();
        var truocMain = DialogService.MainWindow;
        DialogService.MainWindow = chu;
        try
        {
            var vmA = new QuanLySpViewModel(1, "a@mail.com", 1, () => { });
            var vmB = new QuanLySpViewModel(2, "b@mail.com", 1, () => { });
            DialogService.ShowQuanLySp(vmA);
            var f = typeof(DialogService).GetField("_quanLySpWin", BindingFlags.Static | BindingFlags.NonPublic)!;
            var win = (System.Windows.Window)f.GetValue(null)!;
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(win.IsLoaded);
            Assert.Same(vmA, win.DataContext);

            DialogService.ShowQuanLySp(vmB);

            Assert.Same(win, f.GetValue(null));                                  // vẫn MỘT cửa sổ
            Assert.Same(vmB, win.DataContext);                                   // nhưng đã gắn VM mới
            win.Close();
        }
        finally { DialogService.MainWindow = truocMain; chu.Close(); }
    }

    // ═════════════ cửa sổ (WPF thật, không Show) ═════════════

    [StaFact]
    public void Cua_So_NutDungVaBang_BindDung_KhongConNutViec_DongBoKhiDangChay()
    {
        var vm = new QuanLySpViewModel(7, "a@mail.com", 12, () => { });
        var w = new XuLyDonShopee.App.Views.QuanLySpWindow(vm);

        Assert.Same(vm, w.DataContext);
        string Duong(System.Windows.DependencyObject o, System.Windows.DependencyProperty p)
            => System.Windows.Data.BindingOperations.GetBinding(o, p)!.Path.Path;
        // Các nút việc nằm ở RIBBON Product Man: cửa sổ chỉ còn nút Dừng.
        Assert.Null(typeof(XuLyDonShopee.App.Views.QuanLySpWindow).GetField("DongBoButton", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public));
        Assert.Null(typeof(XuLyDonShopee.App.Views.QuanLySpWindow).GetField("SyncVideoButton", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public));
        Assert.Equal(nameof(QuanLySpViewModel.DungCommand), Duong(w.DungButton, System.Windows.Controls.Primitives.ButtonBase.CommandProperty));
        Assert.Equal(nameof(QuanLySpViewModel.KetQua), Duong(w.KetQuaGrid, System.Windows.Controls.ItemsControl.ItemsSourceProperty));
        Assert.Equal(nameof(QuanLySpViewModel.TrangThai), Duong(w.TrangThaiText, System.Windows.Controls.TextBlock.TextProperty));
        Assert.Equal(nameof(QuanLySpViewModel.MoTa), Duong(w.MoTaText, System.Windows.Controls.TextBlock.TextProperty));
        Assert.Equal(3, w.KetQuaGrid.Columns.Count);
        Assert.Contains("ĐĂNG", vm.GhiChuText);
        // Nút Dừng mờ theo lượt (CanExecute của lệnh mà nút bind): đang chạy ⇒ Dừng bật.
        Assert.False(vm.DungCommand.CanExecute(null));
        vm.BatDau(ViecQuanLySp.Video, 12);
        Assert.True(vm.DungCommand.CanExecute(null));
        vm.CapNhatTienDo(new TienDoQuanLySp(3, 12, "Shop X", "đang gắn"));
        Assert.Equal("Shop 3/12 · Shop X · đang gắn", vm.TrangThai);
        vm.KetThuc("xong");
        Assert.False(vm.DungCommand.CanExecute(null));
    }

    // ═════════════ Vòng sửa phản biện (2026-12-10): khoá xoá, đóng cửa sổ sau Xoá bản nháp, tài khoản không còn, kết cục Mở list shop ═════════════

    private static async Task<bool> DoiAsync(Func<bool> dieuKien, int ms = 5000)
    {
        var han = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < han) { if (dieuKien()) { return true; } await Task.Delay(20); }
        return dieuKien();
    }

    private static void DatCoXoaNhap(AccountsViewModel vm, bool v)
        => typeof(AccountsViewModel).GetField("_xemChoXoaNhap", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, v);

    [Fact]
    public async Task XoaNhap_CoCuaSoXoaChiTrongLuotXoa_DongBoVaMoListShopKhongCo()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var coLucThan = new List<(ViecQuanLySp, bool)>();
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, ct) =>
        {
            coLucThan.Add((viec, rig.Vm.CuaSoXemChoXoaNhap));
            phien.Process = rig.TaoCuaSo().TienTrinh;
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };

        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.Video);
        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);

        Assert.Equal(new[] { (ViecQuanLySp.DongBo, false), (ViecQuanLySp.Video, false), (ViecQuanLySp.XoaNhap, true) }, coLucThan.ToArray());
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);
        rig.RotMoListShop(rig.TaoCuaSo());
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);                      // Mở list shop không bao giờ mang cờ xoá
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
    }

    [Fact]
    public async Task XoaNhap_LoiVaDung_CungDongCuaSoXem()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cs = rig.TaoCuaSo();
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, ct) =>
        {
            phien.Process = cs.TienTrinh;
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, "Không đọc được shop nào."));   // lỗi trước khi chạy shop nào
        };
        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(await DoiAsync(() => !cs.Song));

        var cs2 = rig.TaoCuaSo();
        var batDau = new TaskCompletionSource();
        rig.Vm.ThanQuanLySp = async (phien, login, viec, khoa, tienDo, khiXong, ct) =>
        {
            phien.Process = cs2.TienTrinh;
            batDau.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        };
        using var huy = new CancellationTokenSource();
        var chay = rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap, huy.Token);
        await batDau.Task;
        huy.Cancel();
        await chay;
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);
        Assert.True(await DoiAsync(() => !cs2.Song));
    }

    [Fact]
    public async Task XoaNhap_KhungDangBan_KhongDongCuaSoCuaLuotKhac()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        // Một lượt xem KHÁC (Mở list shop) đang kẹt và không chịu thoát ⇒ lượt xoá hết hạn chờ, không chạy: không được đóng gì của lượt kia.
        var bat = new TaskCompletionSource();
        var thoat = new TaskCompletionSource();
        rig.Vm.ThanMoListShop = async (phien, login, ct) => { bat.TrySetResult(); await thoat.Task; return null!; };
        var luotCu = rig.Vm.MoListShopCommand.ExecuteAsync(null);
        await bat.Task;
        var cu = AccountsViewModel.HanChoLuotXemThoat;
        AccountsViewModel.HanChoLuotXemThoat = TimeSpan.FromMilliseconds(150);
        try
        {
            rig.RotQuanLySp();
            var (_, cau) = await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);
            Assert.Contains("chưa thoát", cau);
            Assert.Empty(rig.Viec);
            Assert.True(rig.Vm.DangMoHoSoXem);                        // lượt cũ vẫn sống, không bị lượt xoá "đóng nhầm"
        }
        finally { AccountsViewModel.HanChoLuotXemThoat = cu; thoat.TrySetResult(); await luotCu; }
    }

    [Fact]
    public async Task MoListShop_CuaSoCoCoXoa_KhongBaoGioDungLai_DongRoiMoMoiKhongCo()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var cuaSoCu = rig.TaoCuaSo();
        rig.RotMoListShop(cuaSoCu);
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);
        rig.TatSuKienThoatXem();
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        // Đối chứng: không cờ ⇒ bấm lại chỉ đưa cửa sổ cũ lên trước (không mở lại, không giết).
        var (daMo0, cau0) = await rig.Vm.MoListShopChoTuDongAsync(id);
        Assert.True(daMo0);
        Assert.Contains("KHÔNG mở lại", cau0);
        Assert.True(cuaSoCu.Song);

        // Có cờ xoá (cửa sổ này được mở cho lượt Xoá bản nháp mà chưa kịp đóng): TỪ CHỐI dùng lại ⇒ đóng nó, mở cửa sổ MỚI không cờ.
        DatCoXoaNhap(rig.Vm, true);
        var cuaSoMoi = rig.TaoCuaSo();
        rig.RotMoListShop(cuaSoMoi);
        await rig.Vm.MoListShopChoTaiKhoanAsync(id);
        Assert.True(await DoiAsync(() => !cuaSoCu.Song));
        Assert.False(rig.Vm.CuaSoXemChoXoaNhap);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(cuaSoMoi.Song);
    }

    [Fact]
    public async Task L_d_TaiKhoanDaChonKhongConTrongDanhSach_TuChoiRoRang_KhongRoiVeEditEmail()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        rig.Chon(a);                                                // màn Tài khoản đang ở A (EditEmail = a@mail.com)
        rig.Services.Accounts.Delete(b);                            // ribbon vẫn đang chọn B (đã bị xoá)
        rig.RotQuanLySp();
        var mo = new List<long?>();
        rig.Vm.ThanMoListShop = (phien, login, ct) => { mo.Add(1); return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null)); };

        Assert.Equal(AccountsViewModel.KhongConTaiKhoan, rig.Vm.MoFormTuDong(b));
        var (daChay, cau) = await rig.Vm.ChayTuDongAsync(b, ViecQuanLySp.DongBo);
        var (daMo, cauMo) = await rig.Vm.MoListShopChoTuDongAsync(b);

        Assert.False(daChay);
        Assert.Equal(AccountsViewModel.KhongConTaiKhoan, cau);
        Assert.False(daMo);
        Assert.Contains("không còn trong danh sách", cauMo);
        Assert.Empty(rig.Viec);
        Assert.Empty(mo);                                           // không phóng gì
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Empty(rig.DaHien);
    }

    [Fact]
    public void L_c_AnhXaKetCucMoListShop_DangBanKhongPhaiDaMo_ConLaiDungNghia()
    {
        var map = (KieuKetCucLatCat k, string? t) => AccountsViewModel.AnhXaKetCucMoListShop(new AccountsViewModel.KetCucLatCat(k, t), "BUSY");
        var dangBan = map(KieuKetCucLatCat.DangBan, "Tự động Product Man — Đồng bộ SP");
        Assert.False(dangBan.DaMo);
        Assert.Contains("Cửa sổ xem đang bận (Tự động Product Man — Đồng bộ SP)", dangBan.Cau);
        Assert.DoesNotContain("BUSY", dangBan.Cau);
        Assert.False(map(KieuKetCucLatCat.KhongCoTaiKhoan, "chưa chọn tài khoản").DaMo);
        Assert.False(map(KieuKetCucLatCat.BiHuy, null).DaMo);
        Assert.False(map(KieuKetCucLatCat.KhongMuonDuocHoSo, "máy khác giữ").DaMo);
        var loi = map(KieuKetCucLatCat.Loi, "hỏng");
        Assert.False(loi.DaMo);
        Assert.Contains("hỏng", loi.Cau);
        var xong = map(KieuKetCucLatCat.HoanTat, "ok");
        Assert.True(xong.DaMo);
        Assert.Equal("BUSY", xong.Cau);
        Assert.True(AccountsViewModel.AnhXaKetCucMoListShop(null, null).DaMo);
    }

    [Fact]
    public async Task L_c_MoListShopChoTuDong_LuotXemKhacDangChay_BaoDangBan_KhongPhaiDaMo()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        var bat = new TaskCompletionSource();
        var thoat = new TaskCompletionSource();
        rig.Vm.ThanMoListShop = async (phien, login, ct) => { bat.TrySetResult(); await thoat.Task; return null!; };
        var luotCu = rig.Vm.MoListShopCommand.ExecuteAsync(null);
        await bat.Task;
        try
        {
            var (daMo, cau) = await rig.Vm.MoListShopChoTuDongAsync(id);
            Assert.False(daMo);
            Assert.Contains("Cửa sổ xem đang bận", cau);
        }
        finally { thoat.TrySetResult(); await luotCu; }
    }

    [Fact]
    public async Task TienDoThat_ChayTuDongChuyenCauTungShopChoNguoiGoi()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(id);
        rig.Vm.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, ct) =>
        {
            phien.Process = rig.TaoCuaSo().TienTrinh;
            tienDo(new TienDoQuanLySp(2, 5, "Shop Hai", "Đang đọc SP"));
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };
        var nhan = new List<string>();

        await rig.Vm.ChayTuDongAsync(id, ViecQuanLySp.DongBo, CancellationToken.None, nhan.Add);

        Assert.Equal(new[] { "[2/5] Shop Hai: Đang đọc SP" }, nhan.ToArray());
    }

    [Fact]
    public void DanhSachTaiKhoanDoi_BanKhiTaiKhoanThemHoacXoa()
    {
        using var rig = new Rig();
        var dem = 0;
        rig.Vm.DanhSachTaiKhoanDoi += () => dem++;
        rig.ThemTaiKhoan("a@mail.com");
        rig.Services.RaiseAccountsChanged();
        Assert.True(dem >= 1);
    }
}
