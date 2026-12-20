using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Báo danh shop lên Hub</b> (plan <c>plans/2026-11-27-nap-ext-product-man-vao-check-don.md</c>, phần A): shop đọc được nhưng chưa có đơn nào
/// (shop mới, shop subacc 0 đơn) phải có dòng trong bảng <c>shops</c> của Hub để Product Man ghép — Hub chỉ biết shop qua <c>orders/push</c>.
/// Khoá: mỗi nhãn MỘT lần mỗi phiên app (so không phân biệt hoa/thường), lỗi thì KHÔNG đánh dấu (vòng sau thử lại), Hub chưa nối thì im,
/// nhãn trùng ĐÚNG nhãn đường đẩy đơn dùng, shop bị chặn vì khác shop đã lưu thì KHÔNG báo.
/// </summary>
public class BaoDanhShopTests
{
    private static ShopListItem Shop(string login, string name = "Tên Shop", string id = "1") => new(id, name, login);

    private sealed class Hook
    {
        public List<(long Acc, string Nhan)> Goi { get; } = new();
        public Func<string, CancellationToken, Task<KetQuaBaoDanhShop>>? XuLy { get; set; }
        public int Dem => Goi.Count;

        public Func<long, string, CancellationToken, Task<KetQuaBaoDanhShop>> Fn => async (acc, nhan, ct) =>
        {
            lock (Goi) { Goi.Add((acc, nhan)); }
            return XuLy is null ? KetQuaBaoDanhShop.Ok : await XuLy(nhan, ct);
        };
    }

    private static BaoDanhShopHub Dung(Hook? hook, out Hook? giu)
    {
        giu = hook;
        Func<long, string, CancellationToken, Task<KetQuaBaoDanhShop>>? fn = hook?.Fn;
        return new BaoDanhShopHub(() => fn);
    }

    // ═════════════════════════════ 1. Bộ báo danh (hàm thuần theo hook) ═════════════════════════════

    [Fact]
    public async Task Shop0Don_DuocBaoDanh_VoiNhanLaLoginName_RoiMotLanMoiPhien()
    {
        var hook = new Hook();
        var hub = Dung(hook, out _);
        var log = new List<string>();

        await hub.BaoAsync(7, new[] { Shop("alina99.store", "Alina Store1") }, log.Add);
        await hub.BaoAsync(7, new[] { Shop("alina99.store", "Alina Store1") }, log.Add);   // vòng sau, cùng phiên app
        await hub.BaoAsync(9, new[] { Shop("alina99.store") }, log.Add);                   // tài khoản KHÁC thấy cùng shop

        var g = Assert.Single(hook.Goi);                                                   // đúng MỘT lần
        Assert.Equal((7L, "alina99.store"), g);
        Assert.Equal(1, hub.SoDaBao);
        Assert.Contains(log, l => l.Contains("alina99.store") && l.Contains("Đã báo danh"));
    }

    [Fact]
    public async Task NhanSoKhongPhanBietHoaThuong_KhongDeHaiShopTrenHub()
    {
        var hook = new Hook();
        var hub = Dung(hook, out _);

        await hub.BaoAsync(1, new[] { Shop("Alina.Store") }, null);
        await hub.BaoAsync(1, new[] { Shop("alina.STORE") }, null);

        Assert.Single(hook.Goi);                                                            // Hub so COLLATE NOCASE — báo lại là báo trùng
    }

    [Fact]
    public async Task NhanTrungDungNhanDuongDayDon_LoginNameUuTien_ThieuThiShopName_VaTrim()
    {
        var hook = new Hook();
        var hub = Dung(hook, out _);
        var cacShop = new[]
        {
            Shop("  login.a  ", "Tên A", "1"),   // có login → login (đã trim)
            Shop("", "Tên B", "2"),               // thiếu login → ShopName (đúng như ShopFlowRunner/UpsertShops)
            Shop("   ", "  ", "3"),               // không nhãn nào → bỏ qua
        };

        await hub.BaoAsync(1, cacShop, null);

        // Nhãn phải đúng bằng OrdersBridgeSession.KhoaShop (nhãn `shop_login` của đơn khi đẩy lên Hub), chỉ thêm Trim.
        Assert.Equal(new[] { OrdersBridgeSession.KhoaShop(cacShop[0]).Trim(), OrdersBridgeSession.KhoaShop(cacShop[1]).Trim() },
            hook.Goi.Select(g => g.Nhan).ToArray());
        Assert.Equal(new[] { "login.a", "Tên B" }, hook.Goi.Select(g => g.Nhan).ToArray());
    }

    [Fact]
    public async Task HubLoi_KhongDanhDau_VongSauThuLai_VaDungSauLoiDauTien()
    {
        var hook = new Hook { XuLy = (_, _) => Task.FromResult(KetQuaBaoDanhShop.LoiDuongTruyen) };                         // Hub offline
        var hub = Dung(hook, out _);
        var log = new List<string>();
        var ds = new[] { Shop("a"), Shop("b"), Shop("c") };

        await hub.BaoAsync(1, ds, log.Add);

        Assert.Equal(new[] { "a" }, hook.Goi.Select(g => g.Nhan).ToArray());               // gặp lỗi ở shop đầu thì DỪNG (đừng chờ hết giờ N lần)
        Assert.Equal(0, hub.SoDaBao);                                                       // KHÔNG đánh dấu
        Assert.Contains(log, l => l.Contains("Chưa báo danh được") && l.Contains("vòng sau thử lại"));

        // Hub sống lại: vòng sau báo đủ cả ba.
        hook.XuLy = null;
        await hub.BaoAsync(1, ds, log.Add);
        Assert.Equal(new[] { "a", "a", "b", "c" }, hook.Goi.Select(g => g.Nhan).ToArray());
        Assert.Equal(3, hub.SoDaBao);
    }

    [Fact]
    public async Task HookNemLoi_NuotCoNhatKy_KhongDanhDau_ThuLaiDuoc()
    {
        var hook = new Hook { XuLy = (_, _) => throw new InvalidOperationException("tunnel đứt") };
        var hub = Dung(hook, out _);
        var log = new List<string>();

        await hub.BaoAsync(1, new[] { Shop("a") }, log.Add);                                // không ném

        Assert.Equal(0, hub.SoDaBao);
        Assert.Contains(log, l => l.Contains("tunnel đứt"));
        hook.XuLy = null;
        await hub.BaoAsync(1, new[] { Shop("a") }, log.Add);
        Assert.Equal(1, hub.SoDaBao);
    }

    [Fact]
    public async Task HubChuaNoi_HookNull_KhongGoiKhongDanhDau_CauHinhXongThiVongSauBao()
    {
        Func<long, string, CancellationToken, Task<KetQuaBaoDanhShop>>? fn = null;
        var hub = new BaoDanhShopHub(() => fn);

        await hub.BaoAsync(1, new[] { Shop("a") }, null);
        Assert.Equal(0, hub.SoDaBao);

        var hook = new Hook();
        fn = hook.Fn;                                                                       // người dùng cấu hình Hub giữa chừng — hook đọc TƯƠI
        await hub.BaoAsync(1, new[] { Shop("a") }, null);
        Assert.Single(hook.Goi);
        Assert.Equal(1, hub.SoDaBao);
    }

    [Fact]
    public async Task HaiLuongCungBaoMotNhan_ChiMotLanGoi()
    {
        var cong = new TaskCompletionSource<KetQuaBaoDanhShop>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hook = new Hook { XuLy = (_, _) => cong.Task };
        var hub = Dung(hook, out _);

        var t1 = hub.BaoAsync(1, new[] { Shop("a") }, null);
        var t2 = hub.BaoAsync(2, new[] { Shop("a") }, null);                                // luồng thứ hai thấy nhãn đang được báo
        try
        {
            // Hạn 3s: nếu luồng hai cũng đi gọi hook (không chặn đồng thời) thì nó treo theo hook ⇒ ĐỎ thay vì treo cả bộ test.
            Assert.Same(t2, await Task.WhenAny(t2, Task.Delay(3000)));
            Assert.Equal(1, hook.Dem);
        }
        finally { cong.TrySetResult(KetQuaBaoDanhShop.Ok); }
        await t1;

        Assert.Equal(1, hook.Dem);
        Assert.Equal(1, hub.SoDaBao);
    }

    [Fact]
    public async Task HuyChuDong_NemTiep_KhongDanhDau()
    {
        var hook = new Hook { XuLy = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return KetQuaBaoDanhShop.Ok; } };
        var hub = Dung(hook, out _);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hub.BaoAsync(1, new[] { Shop("a") }, null, cts.Token));
        Assert.Equal(0, hub.SoDaBao);
    }

    [Fact]
    public async Task BaoNen_TraNgayKhongChanLuongGoi_RoiHookChayNen()
    {
        var cong = new TaskCompletionSource<KetQuaBaoDanhShop>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hook = new Hook { XuLy = (_, _) => cong.Task };
        var hub = Dung(hook, out _);

        try
        {
            // Gọi trên luồng riêng + hạn 3s: nếu BaoNen chặn (chờ hook xong) thì test ĐỎ thay vì treo cả bộ.
            var goi = Task.Run(() => hub.BaoNen(1, new[] { Shop("nen") }, null));
            Assert.Same(goi, await Task.WhenAny(goi, Task.Delay(3000)));                    // hook đang treo mà vẫn trả ngay
            await ChoAsync(() => hook.Dem == 1);
            Assert.Equal(0, hub.SoDaBao);
        }
        finally { cong.TrySetResult(KetQuaBaoDanhShop.Ok); }
        await ChoAsync(() => hub.SoDaBao == 1);
        Assert.Equal(1, hub.SoDaBao);
    }

    // ═════════════════ N1 · N2 · N3 (đợt 3) ═════════════════

    [Fact]
    public async Task N1_HubChuaCauHinh_ImHoanToan_KhongLogHubOffline_KhongDanhDau_VaDungNgayShopDau()
    {
        var hook = new Hook { XuLy = (_, _) => Task.FromResult(KetQuaBaoDanhShop.ChuaCauHinh) };
        var hub = Dung(hook, out _);
        var log = new List<string>();

        await hub.BaoAsync(1, new[] { Shop("a"), Shop("b"), Shop("c") }, log.Add);

        Assert.Empty(log);                                                              // KHÔNG "Chưa báo danh được … (Hub offline?)" trên máy vốn không có Hub
        Assert.Equal(new[] { "a" }, hook.Goi.Select(g => g.Nhan).ToArray());            // không gọi tiếp 2 shop sau
        Assert.Equal(0, hub.SoDaBao);                                                   // không đánh dấu: cấu hình Hub xong thì vòng sau báo

        hook.XuLy = null;                                                               // người dùng cấu hình Hub
        await hub.BaoAsync(1, new[] { Shop("a"), Shop("b") }, log.Add);
        Assert.Equal(2, hub.SoDaBao);
        Assert.Equal(2, log.Count(l => l.Contains("Đã báo danh")));
    }

    [Fact]
    public async Task N1_LoiThat_VanLogRo_PhanBietVoiChuaCauHinh()
    {
        var hook = new Hook { XuLy = (_, _) => Task.FromResult(KetQuaBaoDanhShop.LoiDuongTruyen) };
        var hub = Dung(hook, out _);
        var log = new List<string>();

        await hub.BaoAsync(1, new[] { Shop("a") }, log.Add);

        Assert.Contains(log, l => l.Contains("Chưa báo danh được") && l.Contains("vòng sau thử lại"));
    }

    [Fact]
    public async Task N2_LoiRiengMotShop_DiTiepShopSau_KhongDanhDauShopLoi_ChiDungKhiLoiDuongTruyen()
    {
        var hook = new Hook
        {
            XuLy = (nhan, _) => Task.FromResult(nhan == "b" ? KetQuaBaoDanhShop.LoiShop : nhan == "d" ? KetQuaBaoDanhShop.LoiDuongTruyen : KetQuaBaoDanhShop.Ok),
        };
        var hub = Dung(hook, out _);
        var log = new List<string>();

        await hub.BaoAsync(1, new[] { Shop("a"), Shop("b"), Shop("c"), Shop("d"), Shop("e") }, log.Add);

        // a ok · b bị Hub từ chối riêng ⇒ đi tiếp · c ok · d lỗi đường truyền ⇒ DỪNG (e chưa được gọi).
        Assert.Equal(new[] { "a", "b", "c", "d" }, hook.Goi.Select(g => g.Nhan).ToArray());
        Assert.Equal(2, hub.SoDaBao);                                                   // chỉ a, c được đánh dấu
        Assert.Contains(log, l => l.Contains("Hub từ chối báo danh shop \"b\""));

        // Vòng sau: b và d được thử lại, a/c không.
        hook.XuLy = null;
        await hub.BaoAsync(1, new[] { Shop("a"), Shop("b"), Shop("c"), Shop("d"), Shop("e") }, log.Add);
        Assert.Equal(new[] { "a", "b", "c", "d", "b", "d", "e" }, hook.Goi.Select(g => g.Nhan).ToArray());
        Assert.Equal(5, hub.SoDaBao);
    }

    [Theory]
    [InlineData(null, KetQuaBaoDanhShop.LoiDuongTruyen)]                 // mất mạng / hết giờ
    [InlineData(HttpStatusCode.Unauthorized, KetQuaBaoDanhShop.LoiDuongTruyen)]
    [InlineData(HttpStatusCode.Forbidden, KetQuaBaoDanhShop.LoiDuongTruyen)]
    [InlineData(HttpStatusCode.NotFound, KetQuaBaoDanhShop.LoiDuongTruyen)]   // Hub cũ chưa có route: mọi shop đều hỏng
    [InlineData(HttpStatusCode.RequestTimeout, KetQuaBaoDanhShop.LoiDuongTruyen)]
    [InlineData((HttpStatusCode)429, KetQuaBaoDanhShop.LoiDuongTruyen)]
    [InlineData(HttpStatusCode.InternalServerError, KetQuaBaoDanhShop.LoiDuongTruyen)]
    [InlineData(HttpStatusCode.BadGateway, KetQuaBaoDanhShop.LoiDuongTruyen)]
    [InlineData(HttpStatusCode.BadRequest, KetQuaBaoDanhShop.LoiShop)]        // Hub từ chối riêng nhãn này
    [InlineData(HttpStatusCode.Conflict, KetQuaBaoDanhShop.LoiShop)]
    [InlineData(HttpStatusCode.UnprocessableEntity, KetQuaBaoDanhShop.LoiShop)]
    public void N2_PhanLoaiLoiHttp(HttpStatusCode? ma, KetQuaBaoDanhShop mong)
        => Assert.Equal(mong, BaoDanhShopHub.PhanLoaiLoiHttp(ma));

    [Fact]
    public async Task N3_DoiHub_Reconnect_BaoLaiChoHubMoi_QuayVeHubCuThiKhongBaoLai()
    {
        var hook = new Hook();
        string? urlHub = "https://hub-a.example.com";
        Func<long, string, CancellationToken, Task<KetQuaBaoDanhShop>>? fn = hook.Fn;
        var hub = new BaoDanhShopHub(() => fn, () => urlHub);
        var ds = new[] { Shop("a"), Shop("b") };

        await hub.BaoAsync(1, ds, null);
        await hub.BaoAsync(1, ds, null);
        Assert.Equal(2, hook.Dem);                                                      // cùng Hub: một lần

        urlHub = "https://hub-b.example.com/";                                          // người dùng đổi Hub (Reconnect)
        await hub.BaoAsync(1, ds, null);
        Assert.Equal(4, hook.Dem);                                                      // Hub mới chưa biết shop nào ⇒ báo lại
        Assert.Equal(2, hub.SoDaBao);

        urlHub = "https://HUB-A.example.com";                                           // quay về Hub A (so URL không phân biệt hoa/thường)
        await hub.BaoAsync(1, ds, null);
        Assert.Equal(4, hook.Dem);                                                      // Hub A đã biết rồi
        urlHub = "https://hub-b.example.com";                                           // dấu "/" cuối không tạo Hub mới
        await hub.BaoAsync(1, ds, null);
        Assert.Equal(4, hook.Dem);
    }

    [Fact]
    public async Task N3_DoiHubGiuaLuot_HookTraOk_KhongDanhDauVaoHubCu_NiBaoLaiLanSau()
    {
        var cong = new TaskCompletionSource<KetQuaBaoDanhShop>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hook = new Hook { XuLy = (_, _) => cong.Task };
        string? urlHub = "https://hub-a.example.com";
        Func<long, string, CancellationToken, Task<KetQuaBaoDanhShop>>? fn = hook.Fn;
        var hub = new BaoDanhShopHub(() => fn, () => urlHub);

        var log = new List<string>();
        var chay = hub.BaoAsync(1, new[] { Shop("a") }, log.Add);
        await ChoAsync(() => hook.Dem == 1);
        urlHub = "https://hub-b.example.com";                                           // Reconnect sang Hub B khi lần báo còn đang bay: hook gửi bằng Client HIỆN TẠI
        cong.SetResult(KetQuaBaoDanhShop.Ok);
        await chay;

        // Hook trả Ok nhưng nó có thể đã gửi tới Hub MỚI (B): đọc lại khoá sau khi trả — khác khoá đã chụp ⇒ KHÔNG đánh dấu ở đâu cả.
        Assert.Equal(0, hub.SoDaBao);                                                   // B chưa có dấu
        urlHub = "https://hub-a.example.com";
        Assert.Equal(0, hub.SoDaBao);                                                   // A cũng KHÔNG bị đánh dấu nhầm
        Assert.Contains(log, l => l.Contains("Hub đổi giữa lúc báo"));
        Assert.DoesNotContain(log, l => l.Contains("Đã báo danh shop"));

        // Lượt sau (Hub ổn định) báo lại bình thường.
        hook.XuLy = null;
        await hub.BaoAsync(1, new[] { Shop("a") }, log.Add);
        Assert.Equal(2, hook.Dem);
        Assert.Equal(1, hub.SoDaBao);
    }

    [Fact]
    public async Task N3_HubKhongDoiTrongLuot_VanDanhDauBinhThuong_KhoaDocLaiMoiLanOk()
    {
        var hook = new Hook();
        var doc = 0;
        Func<long, string, CancellationToken, Task<KetQuaBaoDanhShop>>? fn = hook.Fn;
        var hub = new BaoDanhShopHub(() => fn, () => { doc++; return "https://hub-a.example.com"; });

        await hub.BaoAsync(1, new[] { Shop("a"), Shop("b") }, null);

        Assert.Equal(2, hub.SoDaBao);
        Assert.True(doc >= 3, "phải đọc lại khoá sau mỗi lần Ok (chụp đầu lượt + 2 lần sau hook), đọc " + doc);
    }

    private static async Task ChoAsync(Func<bool> dieuKien, int giay = 15)
    {
        var han = DateTime.UtcNow.AddSeconds(giay);
        while (DateTime.UtcNow < han && !dieuKien()) { await Task.Delay(20); }
        Assert.True(dieuKien(), "quá hạn chờ điều kiện");
    }

    // ═════════════════════════════ 2. Nối dây: VM (Mở list shop / lát cắt) ═════════════════════════════

    [StaFact]
    public async Task MoListShop_DoDanhSachShopVaoLuoi_BaoDanhCaShop0Don_ChoMoiTaiKhoan()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var hook = new Hook();
        services.BaoDanhShopLenHub = hook.Fn;
        services.Accounts.Insert(new Account { Email = "sub@mail.com", Password = "p", KieuDangNhap = KieuDangNhap.Subaccount });
        var id = services.Accounts.GetAll().Single().Id;
        var vm = new AccountsViewModel(services);

        // Subaccount: nhiều shop từ picker, KHÔNG có đơn nào trong DB.
        vm.DoDanhSachShopVaoLuoi(id, new[] { Shop("shop.a", "A", "11"), Shop("shop.b", "B", "22") });

        await ChoAsync(() => hook.Dem == 2);
        Assert.Equal(new[] { "shop.a", "shop.b" }, hook.Goi.Select(g => g.Nhan).OrderBy(x => x).ToArray());
        Assert.All(hook.Goi, g => Assert.Equal(id, g.Acc));
        Assert.Equal(0, services.Orders.CountByAccount(id));                                   // đúng ca cần chữa: shop có mặt mà 0 đơn

        // Vào thẳng: nhãn = tên đăng nhập (ChuanHoaShop đã đặt LoginName = tên đăng nhập).
        services.Accounts.Insert(new Account { Email = "vt@mail.com", Password = "", KieuDangNhap = KieuDangNhap.VaoThang });
        var idVt = services.Accounts.GetAll().Single(a => a.Email == "vt@mail.com").Id;
        vm.DoDanhSachShopVaoLuoi(idVt, VaoThangBanHang.ChuanHoaShop(new[] { new ShopListItem("214522044", "ngxuanmui", "") }, "vt@mail.com"));
        await ChoAsync(() => hook.Dem == 3);
        Assert.Contains(hook.Goi, g => g.Acc == idVt && g.Nhan == "vt@mail.com");
    }

    // ═════════════════════════════ 3. Nối dây: vòng nền AccountSession (vào thẳng) ═════════════════════════════

    private sealed class Ban : IAsyncDisposable
    {
        public string ThuMuc = null!;
        public AppServices Services = null!;
        public long Id;
        public BridgeTestRig Rig = null!;
        public VaoThangVongMotShopTests.GiaExtension Ext = null!;
        public AccountSession Phien = null!;
        public Hook Hook = new();

        public static async Task<Ban> DungAsync(string email, Action<ResultsRepository, long>? gieo = null)
        {
            var b = new Ban();
            b.ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_bd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(b.ThuMuc);
            b.Services = new AppServices(Path.Combine(b.ThuMuc, "test.db"));
            b.Services.BaoDanhShopLenHub = b.Hook.Fn;
            b.Services.Accounts.Insert(new Account { Email = email, Password = "", KieuDangNhap = KieuDangNhap.VaoThang });
            b.Id = b.Services.Accounts.GetAll().Single().Id;
            gieo?.Invoke(b.Services.Results, b.Id);

            b.Rig = await BridgeTestRig.StartAsync();
            b.Ext = new VaoThangVongMotShopTests.GiaExtension(b.Rig);
            b.Phien = new AccountSession(b.Id, b.Services)
            {
                DungPhienChoTest = bridge => bridge.DungChoTest(b.Rig.Channel,
                    launcher: url => { _ = b.Rig.GuiAsync(new { action = "ready" }); return null; },
                    nghi: ct => Task.CompletedTask),
            };
            return b;
        }

        public async ValueTask DisposeAsync()
        {
            try { await Phien.StopAsync(); } catch { }
            await Ext.DisposeAsync();
            await Rig.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); // nhả khoá file .db để xoá được thư mục tạm
            try { Directory.Delete(ThuMuc, true); } catch { }
        }
    }

    [Fact]
    public async Task VongNen_VaoThang_ShopKhongCoDon_DuocBaoDanh_VoiTenDangNhap_MotLan()
    {
        await using var b = await Ban.DungAsync("TK.Moi");
        b.Ext.ToShip = 0;                                                                   // shop 0 đơn Chờ lấy hàng

        await b.Phien.StartAsync();
        await ChoAsync(() => b.Hook.Dem >= 1);
        await ChoAsync(() => b.Ext.Dem("closeShopTab") >= 1);

        var g = Assert.Single(b.Hook.Goi);
        Assert.Equal((b.Id, "TK.Moi"), g);                                                  // nhãn = tên đăng nhập, như đường đẩy đơn
        Assert.Equal(0, b.Services.Orders.CountByAccount(b.Id));
    }

    [Fact]
    public async Task VongNen_KhacShopDaLuu_KhongBaoDanh()
    {
        // shop_id đã lưu (999) khác shop đang đăng nhập (1843718137) ⇒ phiên bị chặn TRƯỚC onShopListRead ⇒ không được báo Hub shop lạ.
        await using var b = await Ban.DungAsync("TK.A", (results, id) =>
            results.UpsertShops(id, new[] { new ShopListItem("999", "Shop Đã Ghim", "TK.A") }, ghiShopId: true));

        await b.Phien.StartAsync();
        await ChoAsync(() => b.Phien.State == SessionState.Error);
        await Task.Delay(500);                                                              // báo danh (nếu có) chạy nền — cho nó cơ hội

        Assert.Equal(0, b.Hook.Dem);
    }

    [Fact]
    public async Task QuenDaBao_TrongLucDangBao_KhongDanhDauLaiShopVuaXoa()
    {
        var cong = new TaskCompletionSource<KetQuaBaoDanhShop>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hook = new Hook { XuLy = (_, _) => cong.Task };
        var hub = Dung(hook, out _);

        var dangBay = hub.BaoAsync(1, new[] { Shop("shop.x") }, null);
        await ChoAsync(() => hook.Dem == 1);

        // Shop vừa bị xoá khỏi tài khoản trong lúc request báo danh còn đang bay.
        hub.QuenDaBao(new[] { "SHOP.X" });
        cong.SetResult(KetQuaBaoDanhShop.Ok);
        await dangBay;

        Assert.Equal(0, hub.SoDaBao);

        // Khi shop quay lại, lượt sau phải báo danh lại.
        hook.XuLy = null;
        await hub.BaoAsync(1, new[] { Shop("shop.x") }, null);
        Assert.Equal(2, hook.Dem);
        Assert.Equal(1, hub.SoDaBao);
    }
}
