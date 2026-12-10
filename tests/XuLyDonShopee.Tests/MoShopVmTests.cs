using System.Reflection;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>
/// "Mở shop" ở tầng ViewModel (SQLite tạm; <b>KHÔNG Brave</b>: thân việc thật <c>OrdersBridgeSession.MoShopAsync</c> được thay bằng <see cref="AccountsViewModel.ThanMoShop"/> giả; mọi
/// hook khoá xuyên máy là giả; không pipe, không Hub). Hai nhóm:
/// <list type="number">
/// <item><b>Kết cục của khung</b> <c>ChayLatCatAsync(baoKetCuc)</c> — S2: MỌI lối ra (từ chối im lặng vì bận / bị chặn / không mượn được hồ sơ / xong / huỷ / lỗi) báo ĐÚNG MỘT kết cục,
/// SAU khi dọn dẹp xong; callback ném không phá khung; không truyền callback thì y như cũ.</item>
/// <item><b><c>query</c> / <c>open</c></b> — S1/S2/S6: tìm tài khoản, CHỈ ngăn xem đang mở dở → <c>busy</c> (tên việc; lát cắt chính / Flash KHÔNG chặn), query KHÔNG đổi gì trên máy, open đi khung XEM
/// (hồ sơ riêng: không dừng phiên, không xin khoá) và KHÔNG đóng cửa sổ khi xong, open thứ hai → busy, mọi lối ra ra ĐÚNG MỘT kết quả.</item>
/// </list>
/// </summary>
public class MoShopVmTests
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
            Vm.DonTamLanXem = _ => { };   // KHÔNG xoá %TEMP%\od-ho-so-xem-* thật từ test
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

        /// <summary>Gắn shop_id (<c>account_shops.shop_id</c>) cho một tài khoản.</summary>
        public void GanShopId(long accountId, string shopLogin, string shopId)
            => Services.Results.UpsertShops(accountId, [new ShopListItem(shopId, "Tên " + shopLogin, shopLogin)], ghiShopId: true);

        public void GanSpShopId(long accountId, string shopLogin, string spShopId)
        {
            Services.Results.UpsertShops(accountId, [new ShopListItem("", "Tên " + shopLogin, shopLogin)], ghiShopId: false);
            // Cột cũ `sp_shop_id` (không còn ai ghi sau khi bỏ "Đồng bộ SP" khỏi check đơn, 10/12/2026) — chỉ dựng dữ liệu cũ cho luật tìm tài khoản của "Mở shop".
            using var conn = Services.Database.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE account_shops SET sp_shop_id = $sp WHERE account_id = $a AND shop_login = $l;";
            cmd.Parameters.AddWithValue("$sp", spShopId);
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.Parameters.AddWithValue("$l", shopLogin);
            cmd.ExecuteNonQuery();
        }

        public void Dispose()
        {
            // Test nào để cửa sổ lại (tiến trình giả còn sống) phải ĐÓNG nó khi DB còn sống: tiến trình chết SAU khi DB đã xoá thì sự kiện Exited
            // chạy TraHoSo trên DB không còn → ném trên thread pool → sập cả testhost (đã gặp).
            // Hai ngăn: lần một đóng cửa sổ XEM (nếu có), lần hai (ngăn xem trống) đóng cửa sổ lát cắt hồ sơ chính.
            try { Vm.DongCuaSoXemCommand.Execute(null); } catch { /* dọn dẹp best-effort */ }
            try { Vm.DongCuaSoXemCommand.Execute(null); } catch { /* dọn dẹp best-effort */ }
            Temp.Dispose();
        }
    }

    private static readonly MoShopYeuCau Yc = new("open", 123, "sub.a", "Shop A");
    private static MoShopYeuCau Hoi(long id = 123, string? user = "sub.a") => new("query", id, user, null);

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

    // ═════════════ 2. query ═════════════

    [StaFact]
    public void Query_KhongThayTaiKhoan_NotFound_AmbiguousVaWrongShop_KhongKemCo()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("a@mail.com");
        var b = rig.ThemTaiKhoan("b@mail.com");

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("not-found", kq.Code); Assert.False(kq.Ok);
        Assert.Null(kq.Entry); Assert.Null(kq.Account);

        rig.GanShopId(a, "a", "123"); rig.GanShopId(b, "b", "123");
        Assert.Equal("ambiguous", rig.Vm.HoiMoShop(Hoi()).Code);

        // wrong-shop: nhãn khớp theo tên nhưng dòng đã mang shop_id khác
        rig.GanShopId(a, "sub.x", "777");
        var sai = rig.Vm.HoiMoShop(Hoi(id: 456, user: "sub.x"));
        Assert.Equal("wrong-shop", sai.Code);
    }

    [StaFact]
    public void Query_Ok_KemEntryAccount_VaHaiCoTheoTrangThaiMay()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("shop.rieng@mail.com", KieuDangNhap.VaoThang);
        rig.GanShopId(id, "shop.rieng@mail.com", "123");

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.True(kq.Ok);
        Assert.Equal("ok", kq.Code);
        Assert.Equal("truc-tiep", kq.Entry);
        Assert.Equal("shop.rieng@mail.com", kq.Account);
        Assert.False(kq.StopsCheck);
        Assert.False(kq.ClosesWindow);
    }

    [StaFact]
    public void Query_StopsCheck_LuonFalse_DuCoPhienCheckDonDangChay()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("sub.a@mail.com");
        rig.GanSpShopId(id, "shop1", "123");
        rig.Services.Sessions.Start(id);   // phiên check đơn (giả) đang chạy

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("ok", kq.Code);
        Assert.Equal("subacc", kq.Entry);
        Assert.False(kq.StopsCheck, "cửa sổ xem chạy ở hồ sơ riêng — không dừng check đơn");
        Assert.Null(kq.PendingRun);
        Assert.Null(kq.Running);
        Assert.Equal(0, rig.Kho[id].StopCalls);
    }

    [StaFact]
    public async Task Query_ClosesWindow_ChiTinhCuaSoXem_CuaSoLatCatChinhKhongTinh()
    {
        using var cuaSoChinh = new CuaSoGia();
        using var cuaSoXem = new CuaSoGia();
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("sub.a@mail.com");
        rig.GanSpShopId(id, "shop1", "123");
        rig.Chon(id);
        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (phien, _, _) => { phien.Process = cuaSoChinh.TienTrinh; return ThanXong(null!, null!, default); });
        Assert.True(rig.Vm.CuaSoXemDangMo);
        Assert.False(rig.Vm.HoiMoShop(Hoi()).ClosesWindow);   // cửa sổ hồ sơ chính KHÔNG bị mở shop đóng

        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSoXem.TienTrinh; return Task.FromResult(new KetQuaMoShop("ok", "ok")); } }.Gan(rig.Vm);
        await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("ok", kq.Code);
        Assert.True(kq.ClosesWindow);
    }

    [StaFact]
    public async Task Query_LatCatChinhVaFlash_VanOk_ChiBusyKhiCuaSoXemDangMoDo()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("sub.a@mail.com");
        rig.GanSpShopId(id, "shop1", "123");

        GiaVoDangChay(rig.Vm, "KM của Shop", id);
        Assert.Equal("ok", rig.Vm.HoiMoShop(Hoi()).Code);
        GiaVoDangChay(rig.Vm, AccountsViewModel.TenViecFlash, id);
        Assert.Equal("ok", rig.Vm.HoiMoShop(Hoi()).Code);
        GiaVoDangChay(rig.Vm, null, null);
        rig.Vm.DatTenLatCatChoTest(null, null, giuCauNoi: false);
        DatCo(rig.Vm, "_dangChayFlashTuDong", true);
        Assert.Equal("ok", rig.Vm.HoiMoShop(Hoi()).Code);
        DatCo(rig.Vm, "_dangChayFlashTuDong", false);

        // CHỈ lượt xem đang mở dở mới chặn — kèm TÊN việc, vẫn nói được lối vào / tài khoản
        var cho = new TaskCompletionSource<KetQuaMoShop>(TaskCreationOptions.RunContinuationsAsynchronously);
        new ThanGia { Chay = (_, _) => cho.Task }.Gan(rig.Vm);
        var luot = rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        var busy = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("busy", busy.Code); Assert.False(busy.Ok);
        Assert.Contains("Mở shop", busy.Message);
        Assert.Equal("subacc", busy.Entry);
        Assert.Equal("sub.a@mail.com", busy.Account);
        Assert.True(busy.ClosesWindow);

        cho.SetResult(new KetQuaMoShop("ok", "xong"));
        await luot;
    }

    [StaFact]
    public async Task Query_KhongDoiGiTrenMay_KhongXinKhoa_KhongDungPhien_KhongDongCuaSo()
    {
        using var cuaSo = new CuaSoGia();
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("sub.a@mail.com");
        rig.GanSpShopId(id, "shop1", "123");
        rig.Chon(id);
        rig.Services.Sessions.Start(id);
        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (phien, _, _) => { phien.Process = cuaSo.TienTrinh; return ThanXong(null!, null!, default); });
        var xinTruoc = rig.SoLanXinKhoa; var nhaTruoc = rig.SoLanNhaKhoa;
        var dungTruoc = rig.Kho[id].StopCalls; var batDauTruoc = rig.Kho[id].StartCalls;

        for (var i = 0; i < 3; i++) { Assert.Equal("ok", rig.Vm.HoiMoShop(Hoi()).Code); }

        Assert.Equal(xinTruoc, rig.SoLanXinKhoa);
        Assert.Equal(nhaTruoc, rig.SoLanNhaKhoa);
        Assert.Equal(dungTruoc, rig.Kho[id].StopCalls);
        Assert.Equal(batDauTruoc, rig.Kho[id].StartCalls);
        Assert.True(rig.Vm.CuaSoXemDangMo);          // cửa sổ cũ còn nguyên
        Assert.Null(rig.Vm.TenLatCatDangChay);        // không lát cắt nào được mở
    }

    // ═════════════ 3. open ═════════════

    private sealed class ThanGia
    {
        public int SoLan;
        public OrdersLoginParams? Login;
        public long IdShop;
        public string? Nhan;
        public Action<string>? TienDo;
        public Func<OrdersBridgeSession, CancellationToken, Task<KetQuaMoShop>> Chay { get; set; } =
            (_, _) => Task.FromResult(new KetQuaMoShop("ok", "đã mở"));

        public void Gan(AccountsViewModel vm) => vm.ThanMoShop = async (phien, login, id, nhan, td, ct) =>
        {
            SoLan++; Login = login; IdShop = id; Nhan = nhan; TienDo = td;
            return await Chay(phien, ct);
        };
    }

    private static long TaiKhoanSubacc(Rig rig, string email = "sub.a@mail.com", string login = "shop1")
    {
        var id = rig.ThemTaiKhoan(email);
        rig.GanSpShopId(id, login, "123");
        return id;
    }

    [StaFact]
    public async Task Open_KhongThayTaiKhoan_TraNgay_VaFlashHoacLatCatChinh_KhongChan()
    {
        using var rig = new Rig();
        var than = new ThanGia(); than.Gan(rig.Vm);

        var nf = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("not-found", nf.Code);
        Assert.Equal(0, than.SoLan);

        var id = TaiKhoanSubacc(rig);
        GiaVoDangChay(rig.Vm, "KM của Shop", id);
        var khiKm = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("ok", khiKm.Code);

        GiaVoDangChay(rig.Vm, AccountsViewModel.TenViecFlash, id);
        var khiFlash = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("ok", khiFlash.Code);

        Assert.Equal(2, than.SoLan);            // flash / lát cắt chính không chặn
        Assert.Equal(0, rig.SoLanXinKhoa);      // và không bao giờ xin khoá xuyên máy
    }

    [StaFact]
    public async Task Open_KhoaXuyenMayTuChoi_KhongCan_KhongXinKhoa()
    {
        using var rig = new Rig { KhoaDuoc = false, MayGiu = "MAY-X" };
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        var than = new ThanGia(); than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.Equal("ok", kq.Code);
        Assert.Equal(1, than.SoLan);
        Assert.Equal(0, rig.SoLanXinKhoa);
        Assert.Equal(0, rig.Kho[id].StopCalls);
    }

    [StaFact]
    public async Task Open_ThanhCong_KhongDungPhien_KhongXinKhoa_CuaSoOLai_WindowOpenTrue()
    {
        using var cuaSoMoi = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);   // check đơn đang chạy
        var than = new ThanGia
        {
            Chay = (phien, _) => { phien.Process = cuaSoMoi.TienTrinh; return Task.FromResult(new KetQuaMoShop("ok", "Đã mở đúng shop")); },
        };
        than.Gan(rig.Vm);
        var tienDo = new List<string>();

        var kq = await rig.Vm.MoMoShopAsync(Yc, tienDo.Add, default);
        TatSuKienThoat(rig.Vm);

        Assert.Equal(new MoShopTraLoi(true, "ok", "Đã mở đúng shop", "subacc", "sub.a@mail.com", false, false, WindowOpen: true), kq);
        Assert.Equal(1, than.SoLan);
        Assert.Equal(123, than.IdShop);
        Assert.Equal("shop1", than.Nhan);                                   // nhãn khớp ở S1 cho đường lui theo login
        Assert.Equal(0, rig.Kho[id].StopCalls);                             // KHÔNG dừng check đơn
        Assert.Equal(1, rig.Kho[id].StartCalls);
        Assert.Equal(0, rig.SoLanXinKhoa);                                  // KHÔNG xin khoá xuyên máy
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo, "mở shop xong phải ĐỂ cửa sổ xem lại cho người dùng");
        Assert.False(rig.Vm.CuaSoXemDangMo);                                // ngăn chính không dính
        Assert.Null(rig.Vm.TenLatCatDangChay);
        Assert.False(rig.Vm.DangMoHoSoXem);
        than.TienDo!("tiến độ thử");                                        // đúng callback client truyền vào
        Assert.Equal(new[] { "tiến độ thử" }, tienDo);

        rig.Vm.DongCuaSoXemCommand.Execute(null);
        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(cuaSoMoi.TienTrinh.WaitForExit(3000));
        Assert.Equal(0, rig.Kho[id].StopCalls);                             // đóng cửa sổ xem KHÔNG trả hồ sơ / không chạy lại check đơn
        Assert.Equal(1, rig.Kho[id].StartCalls);
        Assert.Equal(0, rig.SoLanNhaKhoa);
    }

    [StaFact]
    public async Task MoTrangSp_ChiMoLenCuaSoXem_KhiSong_Ranh_VaDungShop()
    {
        const string url = "https://banhang.shopee.vn/portal/product/1119166713";
        using var cuaSoMoi = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSoMoi.TienTrinh; return Task.FromResult(new KetQuaMoShop("ok", "Đã mở đúng shop")); } }.Gan(rig.Vm);
        var phong = new List<IReadOnlyList<string>>();
        rig.Vm.PhongLenhMoTrang = (args, _) => { phong.Add(args); return true; };

        // Chưa có cửa sổ Xem → không mở, dự phòng ở Product Man.
        Assert.Contains("chưa mở", rig.Vm.LyDoKhongMoTrang(url, 123));
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 123));

        await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);   // "Mở shop" của shop 123 xong, cửa sổ ở lại
        TatSuKienThoat(rig.Vm);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        // Khớp shop + rảnh → mở lên cửa sổ Xem.
        Assert.Null(rig.Vm.LyDoKhongMoTrang(url, 123));
        Assert.True(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 123));
        var lenh = Assert.Single(phong);
        Assert.Equal(url, lenh[1]);
        Assert.StartsWith("--user-data-dir=", lenh[0]);

        // Shop khác (Product Man đang xem SP của shop 456) → KHÔNG đẩy sang cửa sổ đang ở shop 123.
        Assert.Contains("shop khác", rig.Vm.LyDoKhongMoTrang(url, 456));
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 456));
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 0));
        Assert.Single(phong);

        // Đang bận (một lượt Mở shop / Mở list shop chưa xong) → không đụng cửa sổ.
        DatCo(rig.Vm, "_xemDangMo", true);
        Assert.Contains("bận", rig.Vm.LyDoKhongMoTrang(url, 123));
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 123));
        DatCo(rig.Vm, "_xemDangMo", false);
        Assert.Single(phong);

        // Link lạ không bao giờ đi qua.
        Assert.NotNull(rig.Vm.LyDoKhongMoTrang("file:///C:/x.exe", 123));

        // Cửa sổ đóng → quay về dự phòng.
        rig.Vm.DongCuaSoXemCommand.Execute(null);
        Assert.False(await rig.Vm.MoTrangTrenCuaSoXemAsync(url, 123));
        Assert.Single(phong);
    }

    [StaFact]
    public async Task Open_DongCuaSoXemCuTruoc_CuaSoCuBiThay_Khi_ClosesWindowLaTrue()
    {
        using var cuaSoCu = new CuaSoGia();
        using var cuaSoMoi = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        var than1 = new ThanGia { Chay = (phien, _) => { phien.Process = cuaSoCu.TienTrinh; return Task.FromResult(new KetQuaMoShop("ok", "ok")); } };
        than1.Gan(rig.Vm);
        await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);

        bool? cuHetSongTrongThan = null;
        var than = new ThanGia
        {
            Chay = (phien, _) =>
            {
                cuHetSongTrongThan = cuaSoCu.TienTrinh.WaitForExit(3000);   // true = đã thoát
                phien.Process = cuaSoMoi.TienTrinh;
                return Task.FromResult(new KetQuaMoShop("ok", "ok"));
            },
        };
        than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.True(kq.ClosesWindow);
        Assert.True(cuHetSongTrongThan, "cửa sổ xem cũ phải bị đóng TRƯỚC khi thân lệnh chạy (không hai Chromium một hồ sơ)");
        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);     // và cửa sổ MỚI ở lại
    }

    [StaFact]
    public async Task Open_YDinhXoaSp_KhiCheckDonDangChay_MoTrangXoaSpTrue_PhienKhongBiDung()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        bool? moTrangXoa = null;
        new ThanGia { Chay = (phien, _) => { moTrangXoa = phien.MoTrangXoaSp; return Task.FromResult(new KetQuaMoShop("ok", "ok")); } }.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc with { YDinh = MoShopYeuCau.YDinhXoaSp }, _ => { }, default);

        Assert.Equal("ok", kq.Code);
        Assert.True(moTrangXoa);
        Assert.Equal(0, rig.Kho[id].StopCalls);
    }

    [StaFact]
    public async Task Open_PendingRunVaRunning_Null_KhongNoiCauHenGio_DuCoLuotHoanVaPhienChay()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        GiaVoDangHoan(rig.Vm, id, new DateTime(2026, 12, 1, 21, 30, 0));
        new ThanGia().Gan(rig.Vm);

        var hoi = rig.Vm.HoiMoShop(Hoi());
        Assert.Null(hoi.PendingRun);
        Assert.Null(hoi.Running);
        Assert.False(hoi.StopsCheck);
        Assert.DoesNotContain("hẹn", hoi.Message);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Null(kq.PendingRun);
        Assert.Null(kq.Running);
        Assert.False(kq.StopsCheck);
        Assert.DoesNotContain("hẹn", kq.Message);
        Assert.DoesNotContain("tạm dừng", kq.Message);
    }

    [StaFact]
    public async Task Open_ShopIdCuaTaiKhoanVaoThangChuaLuu_EpBangShopYeuCau_DaLuuThiGiuNguyen()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("shop.rieng@mail.com", KieuDangNhap.VaoThang);
        rig.GanSpShopId(id, "shop.rieng@mail.com", "123");     // S1 bậc (b): có sp_shop_id nhưng account_shops.shop_id CHƯA lưu
        var than = new ThanGia(); than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("truc-tiep", kq.Entry);
        Assert.Equal(KieuDangNhap.VaoThang, than.Login!.KieuDangNhap);
        // chưa lưu shop_id ⇒ ép bằng shop được yêu cầu: shop đăng nhập khác sẽ bị phiên TỪ CHỐI trước khi ghi DB (không ghim nhầm shop sai làm shop của tài khoản)
        Assert.Equal("123", than.Login.ShopIdDaLuu);
        Assert.Null(rig.Services.Results.GetShopIdCuaTaiKhoan(id));   // và bản thân việc mở KHÔNG tự ghi shop_id

        // đã lưu shop_id ⇒ dùng đúng cái đã lưu (không ép)
        using var rig2 = new Rig();
        var id2 = rig2.ThemTaiKhoan("shop.rieng2@mail.com", KieuDangNhap.VaoThang);
        rig2.GanShopId(id2, "shop.rieng2@mail.com", "123");
        var than2 = new ThanGia(); than2.Gan(rig2.Vm);
        await rig2.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("123", than2.Login!.ShopIdDaLuu);

        // subaccount không bao giờ có ShopIdDaLuu
        using var rig3 = new Rig();
        TaiKhoanSubacc(rig3);
        var than3 = new ThanGia(); than3.Gan(rig3.Vm);
        await rig3.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Null(than3.Login!.ShopIdDaLuu);
    }

    [StaTheory]
    [InlineData("ok", true)]
    [InlineData("opened-unverified", true)]
    [InlineData("highlighted", true)]
    [InlineData("at-picker", false)]
    [InlineData("wrong-shop", false)]
    [InlineData("captcha", false)]
    [InlineData("need-login", false)]
    [InlineData("error", false)]
    public async Task Open_MoiCodeCuaThan_RaDungMotKetQua_OkTheoCode(string code, bool ok)
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var than = new ThanGia { Chay = (_, _) => Task.FromResult(new KetQuaMoShop(code, "msg " + code)) };
        than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.Equal(code, kq.Code);
        Assert.Equal(ok, kq.Ok);
        Assert.Equal("msg " + code, kq.Message);
        Assert.Equal("subacc", kq.Entry);
        Assert.Equal("sub.a@mail.com", kq.Account);
    }

    [StaFact]
    public async Task Open_ThanHuy_Cancelled_ThanNem_Error_MoiLoiRaMotKetQua()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var than = new ThanGia { Chay = (_, _) => throw new OperationCanceledException() };
        than.Gan(rig.Vm);
        var huy = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("cancelled", huy.Code);
        Assert.False(huy.Ok);
        Assert.Equal("subacc", huy.Entry);

        than.Chay = (_, _) => throw new InvalidOperationException("nổ giữa chừng");
        var loi = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("error", loi.Code);
        Assert.Contains("nổ giữa chừng", loi.Message);

        // sau cả hai lối ra khung đã sạch: lượt sau chạy được
        than.Chay = (_, _) => Task.FromResult(new KetQuaMoShop("ok", "ổn"));
        Assert.Equal("ok", (await rig.Vm.MoMoShopAsync(Yc, _ => { }, default)).Code);
        Assert.Equal(0, rig.SoLanNhaKhoa);   // ba lượt, không lượt nào xin / nhả khoá xuyên máy
    }

    [StaFact]
    public async Task Open_ThuHai_Busy_TrongKhiLuotMotConChay_RoiLuotMotXongBinhThuong()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var cho = new TaskCompletionSource<KetQuaMoShop>(TaskCreationOptions.RunContinuationsAsynchronously);
        var than = new ThanGia { Chay = (_, _) => cho.Task };
        than.Gan(rig.Vm);

        var luotMot = rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.False(luotMot.IsCompleted);
        Assert.True(rig.Vm.DangMoHoSoXem);
        Assert.Null(rig.Vm.TenLatCatDangChay);            // KHÔNG chiếm ngăn chính

        var luotHai = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);   // KHÔNG chờ lượt một
        Assert.Equal("busy", luotHai.Code);
        Assert.Contains("Mở shop", luotHai.Message);     // nói ĐÚNG việc đang mở dở (chính lượt mở shop)
        Assert.Equal(1, than.SoLan);                      // thân lệnh KHÔNG chạy lần hai
        Assert.Equal(0, rig.SoLanXinKhoa);

        cho.SetResult(new KetQuaMoShop("ok", "xong lượt một"));
        var kq1 = await luotMot;
        Assert.Equal("ok", kq1.Code);
        Assert.Equal("xong lượt một", kq1.Message);
    }

    [StaFact]
    public async Task BoXuLyMoShop_CongPublicChoServerPipe_DiQuaCaHoiVaMo()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        new ThanGia().Gan(rig.Vm);
        IMoShopXuLy xl = rig.Vm.BoXuLyMoShop;

        var h = await xl.HoiAsync(Hoi(), default);
        Assert.Equal("ok", h.Code);
        var m = await xl.MoAsync(Yc, _ => { }, default);
        Assert.Equal("ok", m.Code);
        Assert.Equal("đã mở", m.Message);
        Assert.Same(xl, rig.Vm.BoXuLyMoShop);
    }

    // ═════════════ 4. gộp kết cục ═════════════

    [Fact]
    public void GhepKetQua_MaTranMoiKieuKetCuc()
    {
        static MoShopTraLoi G(AccountsViewModel.KieuKetCucLatCat k, string? td = null, MoShopTraLoi? than = null)
            => AccountsViewModel.GhepKetQuaMoShop(new AccountsViewModel.KetCucLatCat(k, td), than, "subacc", "acc", true, true);

        var tuThan = MoShopTraLoi.Tao("highlighted", "tô sáng", "subacc", "acc", true, true);
        Assert.Same(tuThan, G(AccountsViewModel.KieuKetCucLatCat.HoanTat, "x", tuThan));
        Assert.Equal("error", G(AccountsViewModel.KieuKetCucLatCat.HoanTat).Code);                    // hoàn tất mà thân không có kết quả: không im, báo lỗi
        Assert.Equal("busy", G(AccountsViewModel.KieuKetCucLatCat.DangBan, "KM của Shop").Code);
        Assert.Contains("KM của Shop", G(AccountsViewModel.KieuKetCucLatCat.DangBan, "KM của Shop").Message);
        Assert.Equal("busy", G(AccountsViewModel.KieuKetCucLatCat.KhongMuonDuocHoSo, "Máy MAY-1 đang giữ").Code);
        Assert.Contains("MAY-1", G(AccountsViewModel.KieuKetCucLatCat.KhongMuonDuocHoSo, "Máy MAY-1 đang giữ").Message);
        Assert.Equal("cancelled", G(AccountsViewModel.KieuKetCucLatCat.BiHuy).Code);
        Assert.Equal("error", G(AccountsViewModel.KieuKetCucLatCat.Loi, "nổ").Code);
        Assert.Equal("error", G(AccountsViewModel.KieuKetCucLatCat.BiChanTinhNang, "chặn").Code);
        Assert.Equal("error", G(AccountsViewModel.KieuKetCucLatCat.KhongCoTaiKhoan).Code);
        // kể cả khi thân đã có kết quả, kết cục KHÔNG phải HoanTat (huỷ/lỗi) thì kết quả thân bị bỏ — huỷ thắng
        Assert.Equal("cancelled", G(AccountsViewModel.KieuKetCucLatCat.BiHuy, null, tuThan).Code);
    }

    // ═════════════ 5. kho: LayShopChoMoShop ═════════════

    [StaFact]
    public void LayShopChoMoShop_DocDuCotVaBoDongMoCoi()
    {
        using var rig = new Rig();
        var a = rig.ThemTaiKhoan("thang@mail.com", KieuDangNhap.VaoThang);
        var b = rig.ThemTaiKhoan("sub@mail.com");
        rig.GanShopId(a, "thang@mail.com", " 123 ");
        rig.GanSpShopId(b, "shop.b", "456");
        rig.Services.Results.UpsertShops(999, [new ShopListItem("5", "Mồ côi", "mo.coi")], ghiShopId: true);   // tài khoản 999 không tồn tại

        var ds = rig.Services.Results.LayShopChoMoShop();

        Assert.DoesNotContain(ds, d => d.ShopLogin == "mo.coi");
        var da = ds.Single(d => d.AccountId == a);
        Assert.Equal(new ShopTaiKhoanMoShop(a, "thang@mail.com", KieuDangNhap.VaoThang, "thang@mail.com", "123", null), da);   // id được cắt khoảng trắng
        var db = ds.Single(d => d.AccountId == b);
        Assert.Equal(KieuDangNhap.Subaccount, db.Kieu);
        Assert.Null(db.ShopId);
        Assert.Equal("456", db.SpShopId);
    }

    // ═════════════ Trợ giúp: lượt HOÃN chạy lại check đơn (từ 2026-12 không còn ảnh hưởng query/open Mở shop) ═════════════

    /// <summary>Dựng "lượt hoãn chạy lại check đơn đang sống" mà không phải chạy một gói Flash thật: ghi thẳng hai tập mà <c>TraHoSo</c> / lệnh hub ghi (danh tính lượt + mốc đang chờ).</summary>
    private static void GiaVoDangHoan(AccountsViewModel vm, long accountId, DateTime? moc)
    {
        var f = typeof(AccountsViewModel).GetField("_dsTkDangHoanChayLai", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(f);
        var dict = (Dictionary<long, Guid>)f!.GetValue(vm)!;
        dict[accountId] = Guid.NewGuid();
        vm.DatMocHoanDangChoChoTest(accountId, moc);
    }

    [StaFact]
    public async Task N5_Open_KhongDienPendingRunVaRunning_Null()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        new ThanGia().Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.Null(kq.PendingRun);
        Assert.Null(kq.Running);
    }

    [StaFact]
    public async Task Z3_Open_KhongConCuaSoSauLuot_WindowOpenFalse_StopsCheckFalse()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        new ThanGia().Gan(rig.Vm);                              // thân không để lại cửa sổ nào

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.False(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.False(kq.WindowOpen);
        Assert.False(kq.StopsCheck);
    }

    [StaFact]
    public async Task Z3_Open_ConCuaSoSauLuot_WindowOpenTrue_StopsCheckVanFalse()
    {
        using var cuaSo = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSo.TienTrinh; return Task.FromResult(new KetQuaMoShop("highlighted", "đã tô sáng", CuaSoConMo: true)); } }.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.True(rig.Vm.CuaSoHoSoXemDangMo);
        Assert.True(kq.WindowOpen);
        Assert.False(kq.StopsCheck, "stopsCheck luôn false từ 2026-12");
        Assert.False(kq.ClosesWindow, "closesWindow vẫn nghĩa cũ: lượt này có đóng một cửa sổ CŨ không");
    }

    [Fact]
    public void Z3_ChotCuaSoSauLuot_Pure()
    {
        var goc = MoShopTraLoi.Tao("ok", "m", "subacc", "a", stopsCheck: true, closesWindow: true);
        Assert.Equal(new MoShopTraLoi(true, "ok", "m", "subacc", "a", true, true, true), AccountsViewModel.ChotCuaSoSauLuot(goc, true));
        var het = AccountsViewModel.ChotCuaSoSauLuot(goc, false);
        Assert.False(het.WindowOpen);
        Assert.False(het.StopsCheck);
        Assert.True(het.ClosesWindow);                          // không đụng cờ closesWindow
        Assert.False(AccountsViewModel.ChotCuaSoSauLuot(MoShopTraLoi.Tao("busy", "m"), true).StopsCheck);   // vốn không dừng thì không tự bật
    }

    /// <summary>Tắt sự kiện thoát của tiến trình cửa sổ giả (chạy thẳng trên thread-pool trong test, đua với <c>Rig.Dispose</c>) — xem <c>BanThuCuaSo.MoCuaSoAsync</c>.</summary>
    private static void TatSuKienThoat(AccountsViewModel vm)
    {
        var f = typeof(AccountsViewModel).GetField("_xemCuaSo", BindingFlags.Instance | BindingFlags.NonPublic)!;
        if (f.GetValue(vm) is System.Diagnostics.Process p) { try { p.EnableRaisingEvents = false; } catch { } }
    }

    // ═════════════ Mở shop không còn đụng check đơn: không có câu hẹn / nhắc dừng ═════════════

    [StaFact]
    public async Task Open_KetQua_KhongCoCauNhacCheckDonTamDung_KhiCaptchaCuaSoOLai()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        using var cuaSoThat = new CuaSoGia();
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSoThat.TienTrinh; return Task.FromResult(new KetQuaMoShop("captcha", "Shopee hiện captcha", CuaSoConMo: true)); } }.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.Equal("captcha", kq.Code);
        Assert.Equal("Shopee hiện captcha", kq.Message);      // nguyên văn của thân — không nối câu nhắc nào
        Assert.False(kq.StopsCheck);
        Assert.True(kq.WindowOpen);
    }
}
