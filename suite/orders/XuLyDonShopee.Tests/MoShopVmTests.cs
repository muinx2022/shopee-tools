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
/// <item><b><c>query</c> / <c>open</c></b> — S1/S2/S6: tìm tài khoản, bận → <c>busy</c> (tên việc), Flash → <c>flash</c>, query KHÔNG đổi gì trên máy, open đi đúng khung mượn hồ sơ và
/// KHÔNG đóng cửa sổ khi xong, open thứ hai → busy, mọi lối ra ra ĐÚNG MỘT kết quả.</item>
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
            Services.Results.GhiDongBoSpThanhCong(accountId, shopLogin, spShopId, DateTime.UtcNow, null);
        }

        public void Dispose()
        {
            // Test nào để cửa sổ lại (tiến trình giả còn sống) phải ĐÓNG nó khi DB còn sống: tiến trình chết SAU khi DB đã xoá thì sự kiện Exited
            // chạy TraHoSo trên DB không còn → ném trên thread pool → sập cả testhost (đã gặp).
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
    public void Query_StopsCheck_KhiCoPhienCheckDonDangChay()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("sub.a@mail.com");
        rig.GanSpShopId(id, "shop1", "123");
        rig.Services.Sessions.Start(id);   // phiên check đơn (giả) đang chạy

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("ok", kq.Code);
        Assert.Equal("subacc", kq.Entry);
        Assert.True(kq.StopsCheck);
    }

    [StaFact]
    public async Task Query_ClosesWindow_KhiConCuaSoDeLai()
    {
        using var cuaSo = new CuaSoGia();
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("sub.a@mail.com");
        rig.GanSpShopId(id, "shop1", "123");
        rig.Chon(id);
        await rig.Vm.ChayLatCatAsync("Việc thử", "bd", "đang", (phien, _, _) => { phien.Process = cuaSo.TienTrinh; return ThanXong(null!, null!, default); });
        Assert.True(rig.Vm.CuaSoXemDangMo);

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("ok", kq.Code);
        Assert.True(kq.ClosesWindow);
    }

    [StaFact]
    public void Query_LatCatKhacDangChay_Busy_KemTenViec_VaFlash_ThiFlash()
    {
        using var rig = new Rig();
        var id = rig.ThemTaiKhoan("sub.a@mail.com");
        rig.GanSpShopId(id, "shop1", "123");

        GiaVoDangChay(rig.Vm, "KM của Shop", id);
        var busy = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("busy", busy.Code); Assert.False(busy.Ok);
        Assert.Contains("KM của Shop", busy.Message);
        Assert.Equal("subacc", busy.Entry);       // vẫn nói được lối vào / tài khoản
        Assert.Equal("sub.a@mail.com", busy.Account);

        GiaVoDangChay(rig.Vm, AccountsViewModel.TenViecFlash, id);
        Assert.Equal("flash", rig.Vm.HoiMoShop(Hoi()).Code);

        // gói flash tự động (không qua lát cắt): TenLatCat null ⇒ vẫn là flash
        GiaVoDangChay(rig.Vm, null, null);
        rig.Vm.DatTenLatCatChoTest(null, null, giuCauNoi: false);
        DatCo(rig.Vm, "_dangChayFlashTuDong", true);
        Assert.Equal("flash", rig.Vm.HoiMoShop(Hoi()).Code);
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
    public async Task Open_KhongThayTaiKhoan_VaBanFlash_TraNgay_KhongXinKhoa_KhongGoiThan()
    {
        using var rig = new Rig();
        var than = new ThanGia(); than.Gan(rig.Vm);

        var nf = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.Equal("not-found", nf.Code);

        var id = TaiKhoanSubacc(rig);
        GiaVoDangChay(rig.Vm, "KM của Shop", id);
        var busy = await rig.Vm.MoMoShopAsync(Yc with { OrdersUsername = null }, _ => { }, default);
        Assert.Equal("busy", busy.Code); Assert.Contains("KM của Shop", busy.Message);

        GiaVoDangChay(rig.Vm, AccountsViewModel.TenViecFlash, id);
        Assert.Equal("flash", (await rig.Vm.MoMoShopAsync(Yc, _ => { }, default)).Code);

        Assert.Equal(0, rig.SoLanXinKhoa);
        Assert.Equal(0, than.SoLan);
    }

    [StaFact]
    public async Task Open_KhongMuonDuocHoSo_Busy_ChuaMoGi_PhienCheckDonDuocChayLai()
    {
        using var rig = new Rig { KhoaDuoc = false, MayGiu = "MAY-X" };
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        var than = new ThanGia(); than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.Equal("busy", kq.Code);
        Assert.False(kq.Ok);
        Assert.Contains("MAY-X", kq.Message);
        Assert.Equal("subacc", kq.Entry);
        Assert.Equal(0, than.SoLan);
        Assert.Equal(2, rig.Kho[id].StartCalls);    // phiên bị tạm dừng rồi ĐƯỢC TRẢ LẠI (khung trả hồ sơ trên lối ra này)
    }

    [StaFact]
    public async Task Open_ThanhCong_DungKhungMuonHoSo_KhongDongCuaSo_KhoaGiuToiKhiDongCuaSo()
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

        Assert.Equal(new MoShopTraLoi(true, "ok", "Đã mở đúng shop", "subacc", "sub.a@mail.com", true, false, WindowOpen: true), kq);   // Z3: lượt để lại cửa sổ ⇒ windowOpen=true
        Assert.Equal(1, than.SoLan);
        Assert.Equal(123, than.IdShop);
        Assert.Equal("shop1", than.Nhan);                                   // nhãn khớp ở S1 cho đường lui theo login
        Assert.Equal(1, rig.Kho[id].StopCalls);                             // đã dừng check đơn để mượn hồ sơ
        Assert.Equal(1, rig.SoLanXinKhoa);
        Assert.True(rig.Vm.CuaSoXemDangMo, "mở shop xong phải ĐỂ cửa sổ lại cho người dùng");
        Assert.Equal(0, rig.SoLanNhaKhoa);                                  // còn cửa sổ ⇒ giữ khoá tới lúc trả hồ sơ
        Assert.Equal(1, rig.Kho[id].StartCalls);                            // check đơn CHƯA chạy lại (đóng cửa sổ xong mới chạy)
        than.TienDo!("tiến độ thử");                                        // đúng callback client truyền vào
        Assert.Equal(new[] { "tiến độ thử" }, tienDo);

        rig.Vm.DongCuaSoXemCommand.Execute(null);
        Assert.False(rig.Vm.CuaSoXemDangMo);
        Assert.Equal(1, rig.SoLanNhaKhoa);
        Assert.Equal(2, rig.Kho[id].StartCalls);                            // đóng cửa sổ ⇒ check đơn chạy lại
    }

    [StaFact]
    public async Task Open_DongCuaSoCuTruoc_CuaSoCuBiDong_Khi_ClosesWindowLaTrue()
    {
        using var cuaSoCu = new CuaSoGia();
        using var cuaSoMoi = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Chon(id);
        await rig.Vm.ChayLatCatAsync("Mở list shop thử", "bd", "đang", (phien, _, _) => { phien.Process = cuaSoCu.TienTrinh; return ThanXong(null!, null!, default); });
        Assert.True(rig.Vm.CuaSoXemDangMo);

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

        Assert.True(kq.ClosesWindow);
        Assert.True(cuHetSongTrongThan, "cửa sổ cũ phải bị đóng TRƯỚC khi thân lệnh chạy (không hai Chromium một hồ sơ)");
        Assert.True(rig.Vm.CuaSoXemDangMo);     // và cửa sổ MỚI ở lại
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
        Assert.Equal(3, rig.SoLanNhaKhoa);   // ba lượt, ba lần nhả khoá (không cửa sổ nào ở lại)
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
        Assert.Equal("Mở shop", rig.Vm.TenLatCatDangChay);

        var luotHai = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);   // KHÔNG chờ lượt một
        Assert.Equal("busy", luotHai.Code);
        Assert.Contains("Mở shop", luotHai.Message);     // nói ĐÚNG việc đang giữ cầu nối (chính lượt mở shop)
        Assert.Equal(1, than.SoLan);                      // thân lệnh KHÔNG chạy lần hai
        Assert.Equal(1, rig.SoLanXinKhoa);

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

    // ═════════════ X1 — stopsCheck gồm cả lượt HOÃN chạy lại check đơn ═════════════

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
    public void X1_Query_StopsCheck_KhiCoLuotHoanDangSong_CuaTaiKhoanBatKy_KemGioHen()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);                                    // KHÔNG có phiên nào chạy
        var khac = rig.ThemTaiKhoan("khac@mail.com");

        var khong = rig.Vm.HoiMoShop(Hoi());
        Assert.False(khong.StopsCheck);
        Assert.DoesNotContain("hẹn", khong.Message);

        GiaVoDangHoan(rig.Vm, khac, new DateTime(2026, 12, 1, 21, 30, 0));   // lượt hoãn của tài khoản KHÁC tài khoản định mở
        var co = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("ok", co.Code);
        Assert.True(co.StopsCheck, "lượt hoãn đang sống = check đơn sắp mở lại; mở shop sẽ giữ cầu nối — phải khai stopsCheck");
        Assert.Contains("21:30", co.Message);
        Assert.Contains("hẹn chạy lại", co.Message);
    }

    [StaFact]
    public void X1_Query_LuotHoanChuaBietMoc_VanStopsCheck_NoiCoLuotHen()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        GiaVoDangHoan(rig.Vm, id, null);

        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.True(kq.StopsCheck);
        Assert.Contains("lượt hẹn chạy lại", kq.Message);
    }

    [StaFact]
    public async Task X1_Open_ChiCoLuotHen_StopsCheckFalse_N5_NhungVanDuocNhacGioHen()
    {
        // N5 (vòng sửa 3): stopsCheck của `open` CHỈ tính phiên THẬT SỰ bị dừng. Chỉ có lượt HẸN (chưa dừng gì) thì stopsCheck=false dù còn cửa sổ; vẫn nhắc giờ hẹn trong message. (Z3 từng đòi true ở đây.)
        using var cuaSo = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        GiaVoDangHoan(rig.Vm, id, DateTime.Now.AddMinutes(20));
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSo.TienTrinh; return Task.FromResult(new KetQuaMoShop("ok", "đã mở", CuaSoConMo: true)); } }.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.False(kq.StopsCheck, "lượt hẹn chưa dừng phiên nào — stopsCheck của open không được khai true (N5)");
        Assert.True(kq.WindowOpen);
    }

    // ═════════════ Z1 — câu hẹn giờ khớp hành vi Y1 ═════════════

    [StaFact]
    public void Z1_Query_CauHen_NoiDungKhopY1_KhongNoiDungTamDung_KhiLuotHenChuaDungPhienNao()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var khac = rig.ThemTaiKhoan("khac@mail.com");
        GiaVoDangHoan(rig.Vm, khac, new DateTime(2026, 12, 1, 21, 30, 0));

        var co = rig.Vm.HoiMoShop(Hoi());

        Assert.Contains("Check đơn đang hẹn chạy lại lúc 21:30. Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy lúc 21:30.", co.Message);
        Assert.DoesNotContain("dừng tới khi bạn đóng", co.Message);   // câu cũ: lượt hẹn CHƯA dừng phiên nào
        Assert.DoesNotContain("tạm dừng", co.Message);
    }

    [StaFact]
    public void Z1_Query_CauHen_ChuaBietMoc()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        GiaVoDangHoan(rig.Vm, id, null);

        var kq = rig.Vm.HoiMoShop(Hoi());

        Assert.Contains("Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy đúng giờ hẹn.", kq.Message);
        Assert.DoesNotContain("dừng tới khi bạn đóng", kq.Message);
    }

    /// <summary>Lượt này CHƯA dừng phiên nào (chỉ có lượt hẹn) ⇒ câu nhắc sau open là câu hẹn, KHÔNG phải "đang tạm dừng"; có phiên bị dừng thật ⇒ giữ câu "đang tạm dừng".</summary>
    [StaFact]
    public async Task Z1_Open_ChiCoLuotHen_ConCuaSo_NoiCauHen_KhongNoiDangTamDung()
    {
        using var cuaSo = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        GiaVoDangHoan(rig.Vm, id, new DateTime(2026, 12, 1, 21, 30, 0));      // KHÔNG có phiên nào đang chạy
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSo.TienTrinh; return Task.FromResult(new KetQuaMoShop("captcha", "Shopee hiện captcha", CuaSoConMo: true)); } }.Gan(rig.Vm);

        var co = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.Equal("captcha", co.Code);
        Assert.Contains("Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy lúc 21:30.", co.Message);
        Assert.DoesNotContain("Check đơn đang tạm dừng", co.Message);
    }

    // ═════════════ N5 / N11 — query: pendingRun + running ═════════════

    [StaFact]
    public void N5_Query_KhongCoGi_PendingRunNull_RunningFalse_StopsCheckFalse()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var kq = rig.Vm.HoiMoShop(Hoi());
        Assert.Equal("ok", kq.Code);
        Assert.Null(kq.PendingRun);
        Assert.False(kq.Running);
        Assert.False(kq.StopsCheck);
    }

    [StaFact]
    public void N5_Query_ChiCoLuotHen_PendingRunGio_RunningFalse_StopsCheckVanTrue()
    {
        using var rig = new Rig();
        TaiKhoanSubacc(rig);
        var khac = rig.ThemTaiKhoan("khac@mail.com");
        GiaVoDangHoan(rig.Vm, khac, new DateTime(2026, 12, 1, 21, 30, 0));

        var kq = rig.Vm.HoiMoShop(Hoi());

        Assert.Equal("21:30", kq.PendingRun);
        Assert.False(kq.Running);                                // chỉ có lượt hẹn: chưa có phiên nào chạy thật
        Assert.True(kq.StopsCheck);                              // query GIỮ như cũ (X1): mở shop sẽ giữ cầu nối
    }

    [StaFact]
    public void N5_Query_LuotHenChuaBietMoc_PendingRunNull()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        GiaVoDangHoan(rig.Vm, id, null);

        var kq = rig.Vm.HoiMoShop(Hoi());

        Assert.Null(kq.PendingRun);                              // người nhận không đoán giờ
        Assert.False(kq.Running);
        Assert.True(kq.StopsCheck);
    }

    [StaFact]
    public void N5_Query_CoPhienThatDangChay_RunningTrue()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);

        var kq = rig.Vm.HoiMoShop(Hoi());

        Assert.True(kq.Running);
        Assert.Null(kq.PendingRun);
        Assert.True(kq.StopsCheck);
    }

    [StaFact]
    public void N5_Query_PhienDaBiLuotMuonTamDung_VanLaRunningTrue()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        var f = typeof(AccountsViewModel).GetField("_dsTkDaDung", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((HashSet<long>)f.GetValue(rig.Vm)!).Add(id);            // phiên đã bị tạm dừng chờ cửa sổ đóng (không còn trong Sessions.Active)

        var kq = rig.Vm.HoiMoShop(Hoi());

        Assert.True(kq.Running);
    }

    [StaFact]
    public void N5_Query_KhiBusy_VanCoPendingRunVaRunning()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        GiaVoDangHoan(rig.Vm, id, new DateTime(2026, 12, 1, 6, 0, 0));
        GiaVoDangChay(rig.Vm, "KM của Shop", id);

        var kq = rig.Vm.HoiMoShop(Hoi());

        Assert.Equal("busy", kq.Code);
        Assert.Equal("06:00", kq.PendingRun);
        Assert.False(kq.Running);
    }

    [StaFact]
    public void N5_Query_Busy_ConPhienThatChay_RunningTrue()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        GiaVoDangChay(rig.Vm, "KM của Shop", id);

        var kq = rig.Vm.HoiMoShop(Hoi());

        Assert.Equal("busy", kq.Code);
        Assert.True(kq.Running);                                 // lỗi sớm vẫn khai running thật, không mặc định false
        Assert.Null(kq.PendingRun);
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

    [Fact]
    public void Z1_NhacCheckDonConDung_CoCauHen_ThayCauTamDung()
    {
        var kq = new KetQuaMoShop("captcha", "msg", true);
        Assert.Contains("Check đơn đang tạm dừng", AccountsViewModel.NhacCheckDonConDung(kq, true, "subacc"));
        Assert.Equal(" CÂU HẸN", AccountsViewModel.NhacCheckDonConDung(kq, true, "subacc", " CÂU HẸN"));
        Assert.Equal(string.Empty, AccountsViewModel.NhacCheckDonConDung(kq, false, "subacc", " CÂU HẸN"));   // lượt không dừng gì ⇒ không nhắc gì
        Assert.Equal(string.Empty, AccountsViewModel.NhacCheckDonConDung(new KetQuaMoShop("ok", "m", true), true, "subacc", " CÂU HẸN"));
    }

    [StaFact]
    public async Task Z3_Open_KhongConCuaSoSauLuot_WindowOpenFalse_StopsCheckFalse_DuCoPhienBiDung()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);                       // lượt này DỪNG phiên check đơn…
        new ThanGia().Gan(rig.Vm);                              // …nhưng thân không để lại cửa sổ ⇒ khung trả hồ sơ, check đơn chạy lại

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.False(rig.Vm.CuaSoXemDangMo);
        Assert.False(kq.WindowOpen);
        Assert.False(kq.StopsCheck, "không còn cửa sổ ⇒ check đơn đã chạy lại, nói 'còn dừng' là nói sai");
    }

    [StaFact]
    public async Task Z3_Open_ConCuaSoSauLuot_WindowOpenTrue_StopsCheckGiuTheoLuotDaDungPhien()
    {
        using var cuaSo = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        new ThanGia { Chay = (phien, _) => { phien.Process = cuaSo.TienTrinh; return Task.FromResult(new KetQuaMoShop("highlighted", "đã tô sáng", CuaSoConMo: true)); } }.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);

        Assert.True(rig.Vm.CuaSoXemDangMo);
        Assert.True(kq.WindowOpen);
        Assert.True(kq.StopsCheck);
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
        var f = typeof(AccountsViewModel).GetField("_pocProcess", BindingFlags.Instance | BindingFlags.NonPublic)!;
        if (f.GetValue(vm) is System.Diagnostics.Process p) { try { p.EnableRaisingEvents = false; } catch { } }
    }

    // ═════════════ X2 — busy khi không mượn được hồ sơ mà còn cửa sổ để lại ═════════════

    [StaFact]
    public async Task X2_KhongMuonDuocHoSo_ConCuaSoCu_NoiRoCuaSoTaiKhoanTruocVanMo_KhongNoiChuaMoGiTron()
    {
        using var cuaSoCu = new CuaSoGia();
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Chon(id);
        await rig.Vm.ChayLatCatAsync("Mở list shop thử", "bd", "đang", (phien, _, _) => { phien.Process = cuaSoCu.TienTrinh; return ThanXong(null!, null!, default); });
        Assert.True(rig.Vm.CuaSoXemDangMo);
        rig.KhoaDuoc = false; rig.MayGiu = "MAY-KIA";
        var than = new ThanGia(); than.Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.Equal("busy", kq.Code);
        Assert.True(kq.ClosesWindow);
        Assert.Contains("MAY-KIA", kq.Message);
        Assert.Contains("Cửa sổ Brave của tài khoản trước vẫn còn mở", kq.Message);
        Assert.Contains("vẫn giữ khoá chạy của nó", kq.Message);   // Y2: cửa sổ cũ vẫn còn khoá — không còn câu "có thể máy khác đang chạy tài khoản đó"
        Assert.DoesNotContain("chưa mở gì", kq.Message);
        Assert.Equal(0, than.SoLan);
        Assert.True(rig.Vm.CuaSoXemDangMo, "khung từ chối TRƯỚC khi đóng cửa sổ cũ — nó phải còn nguyên");
    }

    [StaFact]
    public async Task X2_KhongMuonDuocHoSo_KhongCoCuaSo_VanNoiChuaMoGi()
    {
        using var rig = new Rig { KhoaDuoc = false, MayGiu = "MAY-X" };
        TaiKhoanSubacc(rig);
        new ThanGia().Gan(rig.Vm);

        var kq = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);

        Assert.Equal("busy", kq.Code);
        Assert.Contains("chưa mở gì", kq.Message);
        Assert.DoesNotContain("Cửa sổ Brave của tài khoản trước", kq.Message);
    }

    // ═════════════ X7 — nhắc check đơn còn dừng ═════════════

    [Theory]
    [InlineData("at-picker", "subacc", "", true, true, true)]
    [InlineData("captcha", "subacc", "", true, true, true)]
    [InlineData("need-login", "truc-tiep", "", true, true, true)]
    [InlineData("wrong-shop", "truc-tiep", "", true, true, true)]                                  // vào thẳng: cửa sổ đứng trong shop sai
    [InlineData("wrong-shop", "subacc", "KHÔNG đóng được tab shop — đừng", true, true, true)]      // phụ nhưng KHÔNG đóng được tab sai
    [InlineData("wrong-shop", "subacc", "Đã đóng tab shop, cửa sổ ở lại", true, true, false)]      // phụ đã đóng tab sai: cửa sổ ở picker, không phải ca nguy hiểm
    [InlineData("captcha", "subacc", "", false, true, false)]                                      // lượt này KHÔNG dừng check đơn ⇒ không có gì để nhắc
    [InlineData("captcha", "subacc", "", true, false, false)]                                      // không còn cửa sổ ⇒ check đơn đã chạy lại, nói "còn dừng" là nói sai
    [InlineData("ok", "subacc", "", true, true, false)]
    [InlineData("opened-unverified", "subacc", "", true, true, false)]
    [InlineData("highlighted", "subacc", "", true, true, false)]
    public void X7_NhacCheckDonConDung_MaTran(string code, string entry, string thongDiep, bool stops, bool conCuaSo, bool kyVong)
    {
        var kq = new KetQuaMoShop(code, "msg " + thongDiep, conCuaSo);
        var nhac = AccountsViewModel.NhacCheckDonConDung(kq, stops, entry);
        Assert.Equal(kyVong, nhac.Length > 0);
        if (kyVong) { Assert.Contains("Check đơn đang tạm dừng", nhac); Assert.Contains("đóng cửa sổ", nhac); }
    }

    [StaFact]
    public async Task X7_Open_KetQuaCoCauNhacCheckDon_KhiStopsVaConCuaSo_KhongKhiMatCuaSo()
    {
        using var rig = new Rig();
        var id = TaiKhoanSubacc(rig);
        rig.Services.Sessions.Start(id);
        using var cuaSoThat = new CuaSoGia();                  // Z3: stopsCheck chốt theo cửa sổ THẬT còn lại sau lượt ⇒ thân phải để lại một cửa sổ sống
        var than = new ThanGia { Chay = (phien, _) => { phien.Process = cuaSoThat.TienTrinh; return Task.FromResult(new KetQuaMoShop("captcha", "Shopee hiện captcha", CuaSoConMo: true)); } };
        than.Gan(rig.Vm);
        var co = await rig.Vm.MoMoShopAsync(Yc, _ => { }, default);
        TatSuKienThoat(rig.Vm);
        Assert.Equal("captcha", co.Code);
        Assert.True(co.StopsCheck);
        Assert.Contains("Check đơn đang tạm dừng", co.Message);

        using var rig2 = new Rig();
        var id2 = TaiKhoanSubacc(rig2);
        rig2.Services.Sessions.Start(id2);
        var than2 = new ThanGia { Chay = (_, _) => Task.FromResult(new KetQuaMoShop("captcha", "Shopee hiện captcha", CuaSoConMo: false)) };
        than2.Gan(rig2.Vm);
        var khong = await rig2.Vm.MoMoShopAsync(Yc, _ => { }, default);
        Assert.DoesNotContain("Check đơn đang tạm dừng", khong.Message);
    }
}
