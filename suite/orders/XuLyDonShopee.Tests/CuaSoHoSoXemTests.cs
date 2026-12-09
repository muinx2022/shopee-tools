using System.Reflection;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Cửa sổ XEM trên hồ sơ riêng</b> (plan 2026-12-09): "Mở list shop" / "Mở shop" chạy ở khung <c>MoTrenHoSoXemAsync</c> — ngăn trạng thái RIÊNG, không mượn hồ sơ chính,
/// không xin khoá xuyên máy, không dừng phiên nào. VM thật trên SQLite tạm, phiên check đơn GIẢ, thân việc GIẢ (<see cref="AccountsViewModel.ThanMoListShop"/>), cửa sổ giả là tiến
/// trình <c>ping</c> rẻ. KHÔNG Brave.
/// </summary>
public class CuaSoHoSoXemTests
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
        public int SoLanLatCatDoi;
        public int SoLanDonTam;
        public List<string> TaiKhoanDuocThan { get; } = new();
        public List<string> HoSoDuocThan { get; } = new();
        public List<LanCauNoi> LanDuocThan { get; } = new();

        public Rig()
        {
            Services = new AppServices(Temp.Path, id =>
            {
                if (!Kho.TryGetValue(id, out var p)) { Kho[id] = p = new PhienGia(id); }
                return p;
            });
            Vm = new AccountsViewModel(Services);
            Vm.DonTamLanXem = _ => { SoLanDonTam++; };
            Services.AcquireAccountLease = (login, ct) => { SoLanXinKhoa++; return Task.FromResult(new OrdersLeaseResult(true, null)); };
            Services.ReleaseAccountLease = login => Task.CompletedTask;
            Services.LatCatDoi = () => SoLanLatCatDoi++;
        }

        public long ThemTaiKhoan(string email)
        {
            var id = Services.Accounts.Insert(new Account { Email = email, Password = "p" });
            Vm.Reload();
            return id;
        }

        public void Chon(long id) => Vm.SelectedRow = Vm.Accounts.First(a => a.Id == id);

        public CuaSoGia TaoCuaSo() { var c = new CuaSoGia(); CuaSo.Add(c); return c; }

        /// <summary>Thân "Mở list shop" giả: để lại <paramref name="cs"/> làm cửa sổ (nếu có), đổ 1 shop.</summary>
        public void RotThan(CuaSoGia? cs)
            => Vm.ThanMoListShop = (phien, login, ct) =>
            {
                TaiKhoanDuocThan.Add(login.User);
                // Dây nối giữ cửa sổ xem TÁCH khỏi check đơn: hồ sơ riêng + làn Xem (cổng 47822), đọc từ chính phiên khung dựng.
                HoSoDuocThan.Add((string)typeof(OrdersBridgeSession).GetField("_userDataDir", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!);
                LanDuocThan.Add((LanCauNoi)typeof(OrdersBridgeSession).GetField("_lan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(phien)!);
                if (cs is not null) { phien.Process = cs.TienTrinh; }
                // Đúng như bước đọc picker thật: phiên bắn callback "tab Shops" (khung truyền nó khi doVaoLuoiShops).
                var cb = typeof(OrdersBridgeSession).GetField("_onShopListRead", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(phien) as Action<IReadOnlyList<ShopListItem>>;
                cb?.Invoke([new ShopListItem("1", "Shop Một", "shop.mot")]);
                return Task.FromResult(new OrdersBridgeSliceResult([new ShopListItem("1", "Shop Một", "shop.mot")], null, null, false, null));
            };

        /// <summary>Mở list shop cho <paramref name="id"/> bằng khung thật, thân giả để lại một cửa sổ.</summary>
        public async Task<CuaSoGia> MoXemAsync(long id, bool giuSuKienThoat = false)
        {
            var cs = TaoCuaSo();
            RotThan(cs);
            Chon(id);
            await Vm.MoListShopCommand.ExecuteAsync(null);
            Assert.True(Vm.CuaSoHoSoXemDangMo, "cửa sổ xem giả phải còn sống — test sẽ rỗng nếu không");
            if (!giuSuKienThoat) { TatSuKienThoatXem(); }
            return cs;
        }

        /// <summary>Production chạy handler <c>Exited</c> qua <c>RunOnUi</c>; trong test nó chạy thẳng trên thread-pool nên chỉ test kiểm sự kiện thoát mới giữ lại.</summary>
        public void TatSuKienThoatXem()
        {
            var f = typeof(AccountsViewModel).GetField("_xemCuaSo", BindingFlags.Instance | BindingFlags.NonPublic)!;
            if (f.GetValue(Vm) is System.Diagnostics.Process p) { try { p.EnableRaisingEvents = false; } catch { } }
        }

        public void Dispose()
        {
            try { Vm.DatTenLatCatChoTest(null, null, giuCauNoi: false); } catch { }
            try { Vm.DongCuaSoXemCommand.Execute(null); } catch { }
            try { Vm.DongCuaSoXemCommand.Execute(null); } catch { }
            foreach (var c in CuaSo) { c.Dispose(); }
            Temp.Dispose();
        }
    }

    /// <summary>Chờ tới khi <paramref name="dieuKien"/> đúng (tối đa 10 giây).</summary>
    private static async Task ChoAsync(Func<bool> dieuKien)
    {
        var han = DateTime.UtcNow.AddSeconds(10);
        while (!dieuKien())
        {
            if (DateTime.UtcNow > han) { throw new TimeoutException("điều kiện chưa đúng sau 10s"); }
            await Task.Delay(20);
        }
    }

    // ═════════════ (a)(b) song song với check đơn và ngăn chính ═════════════

    [StaFact]
    public async Task A_DangCheckDon_MoListShop_KhongDungGi_KhongKhoa_KhongGuongHub_KhongChiemNganChinh()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Services.Sessions.Start(id);        // phiên check đơn đang chạy
        Assert.Equal(1, rig.Kho[id].StartCalls);
        var latCatDoi = rig.SoLanLatCatDoi;

        await rig.MoXemAsync(id);

        Assert.Equal(0, rig.Kho[id].StopCalls);
        Assert.Equal(1, rig.Kho[id].StartCalls);
        Assert.Equal(0, rig.SoLanXinKhoa);
        Assert.Equal(latCatDoi, rig.SoLanLatCatDoi);    // LatCatDoi (gương Hub) không bắn
        Assert.Null(rig.Vm.TenLatCatDangChay);
        Assert.False(rig.Vm.DangChayFlashHoacCauNoi());
        Assert.Null(rig.Services.LatCatDangChayCua!(id));
        Assert.Contains(rig.Services.Results.GetShops(id), s => s.ShopLogin == "shop.mot");   // lưới Shops được đổ
        Assert.False(rig.Vm.CuaSoXemDangMo);              // ngăn chính không dính
    }

    [StaFact]
    public async Task B_NganChinhDangChay_MoListShop_VanChay()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        rig.Vm.DatTenLatCatChoTest("KM của Shop", id, giuCauNoi: true);

        await rig.MoXemAsync(id);

        Assert.Equal(new[] { "a@mail.com" }, rig.TaiKhoanDuocThan);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Equal("KM của Shop", rig.Vm.TenLatCatDangChay);   // ngăn chính nguyên vẹn
    }

    [StaFact]
    public async Task A2_PhienCuaKhung_DungHoSoXemVaLanXem_KhongDungHoSoChinh()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");

        await rig.MoXemAsync(id);

        var hoSo = Assert.Single(rig.HoSoDuocThan);
        Assert.EndsWith(Path.Combine("profiles", "xem", $"{id}-brave"), hoSo);
        Assert.NotEqual(BrowserProfilePaths.ForAccount(Path.GetDirectoryName(rig.Services.Database.Path) ?? ".", id, BrowserLocator.LoaiHoSo), hoSo);
        Assert.Same(LanCauNoi.Xem, Assert.Single(rig.LanDuocThan));
    }

    [StaFact]
    public async Task Dong_GiuaLucPhong_BraveVuaPhongXongBiGiet_KhongNhanLamCuaSoXem()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cs = rig.TaoCuaSo();
        var vaoThan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var choDong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Vm.ThanMoListShop = async (phien, _, _) =>
        {
            vaoThan.SetResult();
            await choDong.Task;
            // Brave phóng xong SAU khi người dùng đã bấm Đóng (lúc bấm phiên chưa có Process nên nút không giết được gì).
            phien.Process = cs.TienTrinh;
            throw new OperationCanceledException();
        };
        rig.Chon(a);

        var luot = rig.Vm.MoListShopCommand.ExecuteAsync(null);
        await vaoThan.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(cs.Song);
        rig.Vm.DongCuaSoXemCommand.Execute(null);     // huỷ token của lượt đang phóng
        choDong.SetResult();
        await luot;

        await ChoAsync(() => !cs.Song);                // cửa sổ đã bị giết, không để lại
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Null(rig.Vm.TaiKhoanCuaSoHoSoXem);
        Assert.False(rig.Vm.DangMoHoSoXem);
    }

    [StaFact]
    public void Dispose_VmChuaTungMoCuaSoXem_KhongDonGocTam()
    {
        using var rig = new Rig();
        rig.ThemTaiKhoan("a@mail.com");

        rig.Vm.Dispose();
        Thread.Sleep(200);   // dọn là việc nền: cho nó cơ hội chạy nếu (sai) được lên lịch

        Assert.Equal(0, rig.SoLanDonTam);
    }

    // ═════════════ (c) ngăn chính không giết cửa sổ xem ═════════════

    [StaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C_ChayLatCatChinh_KhongGietCuaSoXem(bool dongCuaSoKhiXong)
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        var xem = await rig.MoXemAsync(id);
        var chinh = rig.TaoCuaSo();

        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (phien, _, _) =>
        {
            phien.Process = chinh.TienTrinh;
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
        }, dongCuaSoKhiXong: dongCuaSoKhiXong, accountIdChiDinh: id);

        Assert.True(xem.Song, "cửa sổ xem phải còn sống dù lát cắt chính mở/đóng cửa sổ của nó");
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Equal(!dongCuaSoKhiXong, chinh.Song);
    }

    // ═════════════ (e) chỉ có cửa sổ xem: lượt hẹn tới mốc chạy lại check đơn ═════════════

    [StaFact]
    public async Task E_ChiCoCuaSoXem_LuotHenToiMoc_ChayLaiPhienDungMotLan_KhongChuyenGiao()
    {
        using var b = new BanThuCuaSo();
        var a = b.ThemTaiKhoan("a@mail.com");
        b.Vm.DonTamLanXem = _ => { };
        var cs = b.TaoCuaSo();
        b.Vm.ThanMoListShop = (phien, _, _) =>
        {
            phien.Process = cs.TienTrinh;
            return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null));
        };
        b.Chon(a);
        await b.Vm.MoListShopCommand.ExecuteAsync(null);
        Assert.True(b.Vm.CuaSoHoSoXemDangMo);
        var f = typeof(AccountsViewModel).GetField("_xemCuaSo", BindingFlags.Instance | BindingFlags.NonPublic)!;
        if (f.GetValue(b.Vm) is System.Diagnostics.Process p) { p.EnableRaisingEvents = false; }

        var luot = b.HenGio(a);
        b.MoCong();
        await luot.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(new[] { a }, b.DaChayLai);       // cửa sổ xem KHÔNG làm lượt hẹn chuyển giao / chờ
        Assert.Empty(b.DsDaDung);
        Assert.True(b.Vm.CuaSoHoSoXemDangMo);
        b.Vm.DongCuaSoXemCommand.Execute(null);
    }

    // ═════════════ (f) "Đóng cửa sổ" ═════════════

    [StaFact]
    public async Task F_DongCuaSo_CoCuaSoXemVaKmDangChay_ChiDongCuaSoXem_TokenKmKhongHuy()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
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
        var xem = await rig.MoXemAsync(id);

        rig.Vm.DongCuaSoXemCommand.Execute(null);

        await ChoAsync(() => !xem.Song);
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.False(ctKm.IsCancellationRequested, "token của lượt KM không được huỷ");
        Assert.NotNull(rig.Vm.TenLatCatDangChay);
        Assert.True(chinh.Song);

        // Ngăn xem trống ⇒ hành vi cũ: huỷ ngăn chính.
        rig.Vm.DongCuaSoXemCommand.Execute(null);
        Assert.True(ctKm.IsCancellationRequested);
        cho.TrySetResult(true);
        try { await luotKm; } catch (OperationCanceledException) { }
    }

    // ═════════════ (g) các nút Dừng ═════════════

    [StaFact]
    public async Task G_DungTatCa_DongCuaSoXem()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("a@mail.com");
        var xem = await rig.MoXemAsync(id);

        await rig.Vm.StopAllCommand.ExecuteAsync(null);

        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        await ChoAsync(() => !xem.Song);
    }

    [StaFact]
    public async Task G_DungDaChon_ChiDongKhiChuCuaSoDuocTick()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        var xem = await rig.MoXemAsync(a);

        rig.Vm.Accounts.First(r => r.Id == b).IsSelected = true;
        rig.Vm.StopSelectedCommand.Execute(null);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo, "tick tài khoản khác không đóng cửa sổ xem của A");
        Assert.True(xem.Song);

        rig.Vm.Accounts.First(r => r.Id == a).IsSelected = true;
        rig.Vm.StopSelectedCommand.Execute(null);
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        await ChoAsync(() => !xem.Song);
    }

    [StaFact]
    public async Task G_HubStopAll_DongCuaSoCuaChu_KeCaKhiNganChinhTaiKhoanKhacDangChay_TaiKhoanKhacKhongDong()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        var xem = await rig.MoXemAsync(a);

        // ngăn chính của B đang chạy: hub stop-all của B KHÔNG đóng cửa sổ xem của A
        rig.Vm.DatTenLatCatChoTest("KM của Shop", b, giuCauNoi: true);
        rig.Vm.XuLyLenhTuHub(HanhDongLenhTuHub.DungTatCa, b, "b@mail.com");
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(xem.Song);

        // hub stop-all của A đóng cửa sổ xem của A dù ngăn chính (của B) vẫn chạy và không bị cắt
        rig.Vm.XuLyLenhTuHub(HanhDongLenhTuHub.DungTatCa, a, "a@mail.com");
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        await ChoAsync(() => !xem.Song);
        Assert.Equal("KM của Shop", rig.Vm.TenLatCatDangChay);
    }

    [StaFact]
    public async Task G_NutDung_CuaChuDangXem_DongCuaSoXem()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var xem = await rig.MoXemAsync(a);

        rig.Vm.StopCommand.Execute(null);

        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        await ChoAsync(() => !xem.Song);
    }

    // ═════════════ (h) Chạy không đụng cửa sổ xem ═════════════

    [StaFact]
    public async Task H_Run_RunSelected_TruyCapTk_KhongDongCuaSoXem()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var xem = await rig.MoXemAsync(a);

        rig.Vm.RunCommand.Execute(null);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Equal(1, rig.Kho[a].StartCalls);            // phiên check đơn vẫn mở được song song

        rig.Services.Sessions.Stop(a);
        rig.Vm.Accounts.First(r => r.Id == a).IsSelected = true;
        rig.Vm.RunSelectedCommand.Execute(null);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        rig.Services.Sessions.Stop(a);
        rig.Vm.TruyCapTk(rig.Vm.Accounts.First(r => r.Id == a));
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(xem.Song);
    }

    // ═════════════ (i) cửa sổ xem tự thoát ═════════════

    [StaFact]
    public async Task I_CuaSoXemTuThoat_NganXemTrong_KhongChayLaiPhien_NutBaoDoi()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Services.Sessions.Start(a);
        var xem = await rig.MoXemAsync(a, giuSuKienThoat: true);
        var batDau = rig.Kho[a].StartCalls;
        var baoDoi = new List<string>();
        rig.Vm.PropertyChanged += (_, e) => { lock (baoDoi) { baoDoi.Add(e.PropertyName ?? ""); } };

        xem.TienTrinh.Kill(entireProcessTree: true);        // người dùng bấm X

        await ChoAsync(() => !rig.Vm.CuaSoHoSoXemDangMo && rig.Vm.TaiKhoanCuaSoHoSoXem is null && rig.SoLanDonTam > 0);
        Assert.False(rig.Vm.DangMoHoSoXem);
        Assert.Equal(batDau, rig.Kho[a].StartCalls);        // KHÔNG TraHoSo ⇒ không có phiên nào bị mở
        Assert.Equal(0, rig.Kho[a].StopCalls);
        lock (baoDoi)
        {
            Assert.Contains(nameof(AccountsViewModel.CoTheDongCuaSo), baoDoi);
            Assert.Contains(nameof(AccountsViewModel.CuaSoHoSoXemDangMo), baoDoi);
        }
    }

    // ═════════════ (j) mở đúp / đổi tài khoản ═════════════

    [StaFact]
    public async Task J_MoLanHai_KhiLanMotConChay_DangBan_ThanKhongChayLanHai()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cho = new TaskCompletionSource<OrdersBridgeSliceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var soLanThan = 0;
        rig.Vm.ThanMoListShop = (_, _, _) => { soLanThan++; return cho.Task; };
        rig.Chon(a);

        var luotMot = rig.Vm.MoListShopCommand.ExecuteAsync(null);
        Assert.True(rig.Vm.DangMoHoSoXem);
        await rig.Vm.MoListShopCommand.ExecuteAsync(null);     // lượt hai: từ chối

        Assert.Equal(1, soLanThan);
        Assert.Contains(rig.Services.Log.Snapshot("a@mail.com"), e => e.Message.Contains("rồi — đợi xong hoặc bấm 'Đóng cửa sổ'"));

        cho.SetResult(new OrdersBridgeSliceResult([], null, null, false, null));
        await luotMot;
        Assert.False(rig.Vm.DangMoHoSoXem);
    }

    [StaFact]
    public async Task J_MoChoTaiKhoanB_KhiCuaSoACon_CuaSoABiKill()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        var csA = await rig.MoXemAsync(a);
        Assert.Equal(a, rig.Vm.TaiKhoanCuaSoHoSoXem);

        var csB = await rig.MoXemAsync(b);

        await ChoAsync(() => !csA.Song);
        Assert.True(csB.Song);
        Assert.Equal(b, rig.Vm.TaiKhoanCuaSoHoSoXem);
    }

    // ═════════════ (j2) bấm lại "Mở list shop" khi cửa sổ xem của chính tài khoản còn sống ═════════════

    private const string DongDuaLenTruoc = "đưa lên trước, KHÔNG mở lại";

    [StaFact]
    public async Task J_MoListShopLai_CuaSoCuaChinhTaiKhoanCon_KhongPhongLai_DuaLenTruoc()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cs = await rig.MoXemAsync(a);
        var daFocus = new List<System.Diagnostics.Process?>();
        rig.Vm.DuaCuaSoXemLenTruoc = daFocus.Add;

        await rig.Vm.MoListShopCommand.ExecuteAsync(null);

        Assert.Single(rig.TaiKhoanDuocThan);                 // thân KHÔNG chạy lần hai
        Assert.True(cs.Song, "cửa sổ đang dùng không được bị giết");
        Assert.Same(cs.TienTrinh, Assert.Single(daFocus));
        Assert.Contains(rig.Services.Log.Snapshot("a@mail.com"), e => e.Message.Contains(DongDuaLenTruoc));
        Assert.Contains(DongDuaLenTruoc, rig.Vm.BusyStatus);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.Equal(a, rig.Vm.TaiKhoanCuaSoHoSoXem);
        Assert.False(rig.Vm.DangMoHoSoXem);
    }

    [StaFact]
    public async Task J_MoListShopChoB_KhiCuaSoACon_ThayCuaSo_KhongDuaLenTruoc()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");
        var csA = await rig.MoXemAsync(a);
        var soFocus = 0;
        rig.Vm.DuaCuaSoXemLenTruoc = _ => soFocus++;

        var csB = await rig.MoXemAsync(b);

        await ChoAsync(() => !csA.Song);
        Assert.True(csB.Song);
        Assert.Equal(new[] { "a@mail.com", "b@mail.com" }, rig.TaiKhoanDuocThan);
        Assert.Equal(0, soFocus);
    }

    [StaFact]
    public async Task J_MoListShopLai_CuaSoCuaDaThoat_PhongBinhThuong()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var csCu = await rig.MoXemAsync(a);
        var soFocus = 0;
        rig.Vm.DuaCuaSoXemLenTruoc = _ => soFocus++;
        csCu.TienTrinh.Kill(entireProcessTree: true);
        await ChoAsync(() => !csCu.Song);
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);

        var csMoi = await rig.MoXemAsync(a);

        Assert.Equal(2, rig.TaiKhoanDuocThan.Count);
        Assert.True(csMoi.Song);
        Assert.Equal(0, soFocus);
    }

    [StaFact]
    public async Task J_MoShop_KhiCuaSoCuaChinhTaiKhoanCon_VanThayCuaSo_KhongDuaLenTruoc()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var csCu = await rig.MoXemAsync(a);
        var soFocus = 0;
        rig.Vm.DuaCuaSoXemLenTruoc = _ => soFocus++;
        var csMoi = rig.TaoCuaSo();
        var soLanThan = 0;

        // Đúng đường của "Mở shop" (Product Man): khung KHÔNG bật dungLaiCuaSoCungTaiKhoan ⇒ phải phóng mới để điều hướng tới đúng shop.
        await rig.Vm.MoTrenHoSoXemAsync("Mở shop", "bd", "đang", (phien, _, _) =>
        {
            soLanThan++;
            phien.Process = csMoi.TienTrinh;
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
        }, accountIdChiDinh: a);

        Assert.Equal(1, soLanThan);
        await ChoAsync(() => !csCu.Song);
        Assert.True(csMoi.Song);
        Assert.Equal(0, soFocus);
    }

    // ═════════════ (k) đổi kiểu đăng nhập ═════════════

    [StaFact]
    public async Task K_DoiKieuDangNhap_DonCaHaiHoSo_VaBiTuChoiKhiCuaSoXemCuaTaiKhoanDangMo()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var daDon = new List<string>();
        rig.Vm.DonHoSoTrinhDuyet = (dir, log) => { daDon.Add(dir); return true; };
        var xem = await rig.MoXemAsync(a);

        rig.Vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        rig.Vm.SaveCommand.Execute(null);
        Assert.Contains("Dừng phiên", rig.Vm.ErrorMessage);   // cửa sổ xem của tài khoản đang mở ⇒ từ chối
        Assert.Empty(daDon);
        Assert.Equal(KieuDangNhap.Subaccount, rig.Services.Accounts.GetById(a)!.KieuDangNhap);

        rig.Vm.DongCuaSoXemCommand.Execute(null);
        await ChoAsync(() => !xem.Song);
        rig.Vm.SaveCommand.Execute(null);

        Assert.Null(rig.Vm.ErrorMessage);
        var baseDir = Path.GetDirectoryName(rig.Services.Database.Path) ?? ".";
        Assert.Equal(new[]
        {
            BrowserProfilePaths.ForAccount(baseDir, a, BrowserLocator.LoaiHoSo),
            BrowserProfilePaths.ForAccountXem(baseDir, a, BrowserLocator.LoaiHoSo),
        }, daDon);
    }

    // ═════════════ (l) cờ báo đổi ═════════════

    [StaFact]
    public async Task L_CoTheDongCuaSo_VaCanStop_BaoDoiTrongMotLuotKhungMoi()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var cho = new TaskCompletionSource<OrdersBridgeSliceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Vm.ThanMoListShop = async (_, _, ct) => await cho.Task.WaitAsync(ct);   // như thân thật: tôn trọng token
        rig.Chon(a);
        var ten = new List<string>();
        rig.Vm.PropertyChanged += (_, e) => ten.Add(e.PropertyName ?? "");
        Assert.False(rig.Vm.CoTheDongCuaSo);
        Assert.False(rig.Vm.CanStop);

        var luot = rig.Vm.MoListShopCommand.ExecuteAsync(null);

        // vừa vào khung (chưa có cửa sổ): nút đóng + CanStop phải sáng NGAY và đã được báo đổi
        Assert.True(rig.Vm.CoTheDongCuaSo);
        Assert.True(rig.Vm.CanStop);
        Assert.Contains(nameof(AccountsViewModel.CoTheDongCuaSo), ten);
        Assert.Contains(nameof(AccountsViewModel.CanStop), ten);

        ten.Clear();
        rig.Vm.DongCuaSoXemCommand.Execute(null);           // đóng giữa chừng ⇒ huỷ lượt xem
        try { await luot; } catch { }
        Assert.False(rig.Vm.DangMoHoSoXem);
        Assert.False(rig.Vm.CoTheDongCuaSo);
        Assert.False(rig.Vm.CanStop);
        Assert.Contains(nameof(AccountsViewModel.CoTheDongCuaSo), ten);
    }

    // ═════════════ khung: không đụng thứ của ngăn chính ═════════════

    [StaFact]
    public async Task Khung_ThanHuyHoacNem_KhongXinKhoa_KhongLatCatDoi_LuotSauChayDuoc()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        rig.Chon(a);
        rig.Vm.ThanMoListShop = (_, _, _) => throw new InvalidOperationException("nổ");
        await rig.Vm.MoListShopCommand.ExecuteAsync(null);
        Assert.Contains(rig.Services.Log.Snapshot("a@mail.com"), e => e.Message.Contains("Lỗi mở list shop: nổ"));
        Assert.False(rig.Vm.DangMoHoSoXem);

        rig.Vm.ThanMoListShop = (_, _, _) => throw new OperationCanceledException();
        await rig.Vm.MoListShopCommand.ExecuteAsync(null);
        Assert.Contains(rig.Services.Log.Snapshot("a@mail.com"), e => e.Message.Contains("Đã hủy mở list shop"));

        rig.RotThan(null);
        await rig.Vm.MoListShopCommand.ExecuteAsync(null);
        Assert.Single(rig.TaiKhoanDuocThan);
        Assert.Equal(0, rig.SoLanXinKhoa);
        Assert.Equal(0, rig.SoLanLatCatDoi);
        // Có lượt xem chạy (lỗi + huỷ) ⇒ dọn bản chép tạm đã được lên lịch ít nhất một lần (việc nền ⇒ chờ).
        await ChoAsync(() => rig.SoLanDonTam > 0);
    }
}
