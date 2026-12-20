using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Product Man CHỈ được nạp ở "Mở list shop"</b> (plan <c>2026-11-27-nap-ext-product-man-vao-check-don.md</c>, đợt 3) và
/// <b>"Mở list shop" nhả <c>chrome.debugger</c> ở MỌI lối ra mà cửa sổ ở lại</b> (trừ khi bị huỷ).
/// <para>Chạy trên <see cref="BridgeTestRig"/> + <see cref="VaoThangVongMotShopTests.GiaExtension"/> (không Brave): hàm phóng trình duyệt bị thay, nhưng
/// MỌI lần phóng đều đi qua <c>StartBridgeAndLaunch</c> nên <see cref="OrdersBridgeSession.LanPhongNapProductMan"/> ghi đúng cờ mà production truyền cho
/// <c>OrdersBridgeLauncher.Launch</c>. Hai chiều: lối "Mở list shop" toàn <c>true</c>; vòng nền / mọi lối khác toàn <c>false</c>.</para>
/// </summary>
public class MoListShopNapProductManTests
{
    private sealed class Ban : IAsyncDisposable
    {
        public BridgeTestRig Rig = null!;
        public VaoThangVongMotShopTests.GiaExtension Ext = null!;
        public OrdersBridgeSession Phien = null!;
        public string ThuMuc = null!;
        public int SoLanPhong;

        public static async Task<Ban> DungAsync()
        {
            var b = new Ban();
            b.Rig = await BridgeTestRig.StartAsync();
            b.Ext = new VaoThangVongMotShopTests.GiaExtension(b.Rig);
            b.ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_mlnp_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(b.ThuMuc);
            b.Phien = new OrdersBridgeSession(
                userDataDir: Path.Combine(b.ThuMuc, "profiles", "9-brave"), log: b.Rig.Log, invoiceDir: Path.Combine(b.ThuMuc, "phieu"), province: "Thanh Hóa",
                layCauHinhHub: () => throw new InvalidOperationException("hook cấu hình Hub KHÔNG được gọi qua seam test (chỉ Launch thật gọi)"));
            b.Phien.DungChoTest(b.Rig.Channel,
                launcher: url => { b.SoLanPhong++; _ = b.Rig.GuiAsync(new { action = "ready" }); return null; },
                nghi: ct => Task.CompletedTask);
            return b;
        }

        public static OrdersLoginParams Login(string? shopIdDaLuu = null)
            => new("  tk.a  ", "", null, null, KieuDangNhap.VaoThang, shopIdDaLuu);

        public IEnumerable<string> HanhDong => Ext.Actions;

        public async ValueTask DisposeAsync()
        {
            await Ext.DisposeAsync();
            try { Phien.Dispose(); } catch { }
            await Rig.DisposeAsync();
            try { Directory.Delete(ThuMuc, true); } catch { }
        }
    }

    // ═════════════ 1. Nạp Product Man: CHỈ "Mở list shop" ═════════════

    [Fact]
    public async Task MoListShop_MoiLanPhongBrave_DeuNapProductMan()
    {
        await using var b = await Ban.DungAsync();

        var kq = await b.Phien.MoDenDanhSachShopAsync(Ban.Login(), napProductMan: true);

        Assert.Null(kq.Error);
        Assert.True(b.SoLanPhong >= 1);
        Assert.Equal(b.SoLanPhong, b.Phien.LanPhongNapProductMan.Count);
        Assert.All(b.Phien.LanPhongNapProductMan, nap => Assert.True(nap));
    }

    [Fact]
    public async Task VongNen_RunAllShops_KhongNapProductMan_MoiLanPhong()
    {
        await using var b = await Ban.DungAsync();

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.NotNull(kq);
        Assert.True(b.SoLanPhong >= 1);
        Assert.Equal(b.SoLanPhong, b.Phien.LanPhongNapProductMan.Count);
        Assert.All(b.Phien.LanPhongNapProductMan, nap => Assert.False(nap));
    }

    [Fact]
    public async Task MoListShopTat_ThamSoFalse_KhongNap_VaLatCatKhacDungMacDinhTat()
    {
        // Tham số tường minh: false ⇒ không nạp (kể cả khi đi đúng hàm "Mở list shop").
        await using var b = await Ban.DungAsync();
        await b.Phien.MoDenDanhSachShopAsync(Ban.Login(), napProductMan: false);
        Assert.All(b.Phien.LanPhongNapProductMan, nap => Assert.False(nap));
        Assert.NotEmpty(b.Phien.LanPhongNapProductMan);
    }

    [Fact]
    public void ChuanBiExtension_TatNap_ChiShopeeOrders_KhongChepKhongGhiKhongCanhBao()
    {
        var goc = Path.Combine(Path.GetTempPath(), "xlds_cbe_" + Guid.NewGuid().ToString("N"));
        try
        {
            var orders = Path.Combine(goc, "o");
            var pm = Path.Combine(goc, "p");
            foreach (var d in new[] { orders, pm }) { Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "manifest.json"), "{}"); }
            var log = new List<string>();
            ProductManExtension.DatLaiCanhBaoThieuChoTest();

            var tat = OrdersBridgeLauncher.ChuanBiExtension(orders, napProductMan: false, new HubExtensionConfig("https://api.schedra.net", "T"), log.Add, pm, goc);
            var bat = OrdersBridgeLauncher.ChuanBiExtension(orders, napProductMan: true, new HubExtensionConfig("https://api.schedra.net", "T"), log.Add, pm, goc);

            var mot = Assert.Single(tat);
            Assert.Contains("shopee-orders", mot);
            Assert.Equal(2, bat.Count);
            Assert.Contains("shopee-seller-sync-bridge", bat[1]);
            // tắt: Product Man không để lại dấu vết nào (bản chép của lượt "bật" mới là cái duy nhất trong thư mục).
            Assert.Single(Directory.GetDirectories(Path.Combine(goc, "shopee-seller-sync-bridge")));

            ProductManExtension.DatLaiCanhBaoThieuChoTest();
            log.Clear();
            OrdersBridgeLauncher.ChuanBiExtension(orders, napProductMan: false, null, log.Add, srcProductMan: null, gocTam: goc);
            Assert.DoesNotContain(log, l => l.Contains("Product Man"));              // tắt thì không cảnh báo "thiếu extension" nữa
        }
        finally { try { Directory.Delete(goc, true); } catch { } }
    }

    [Fact]
    public void ChuanBiExtension_TatNap_VanDonBanChepCuCuaProductMan_BoQuaBanDangKhoa_KhongNem()
    {
        var goc = Path.Combine(Path.GetTempPath(), "xlds_don_" + Guid.NewGuid().ToString("N"));
        try
        {
            var orders = Path.Combine(goc, "o");
            Directory.CreateDirectory(orders);
            File.WriteAllText(Path.Combine(orders, "manifest.json"), "{}");
            var baseDir = Path.Combine(goc, "shopee-seller-sync-bridge");
            var cu = Path.Combine(baseDir, "sync-cu");                                    // bản chép của lần "Mở list shop" trước: chứa TOKEN
            var khoa = Path.Combine(baseDir, "sync-dang-khoa");                           // Brave còn giữ file
            Directory.CreateDirectory(cu);
            Directory.CreateDirectory(khoa);
            File.WriteAllText(Path.Combine(cu, "app-config.json"), "{\"token\":\"BI-MAT\"}");
            using var giu = new FileStream(Path.Combine(khoa, "app-config.json"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);

            var ds = OrdersBridgeLauncher.ChuanBiExtension(orders, napProductMan: false, null, null, srcProductMan: null, gocTam: goc);

            Assert.Single(ds);                                                            // vẫn chỉ shopee-orders
            Assert.False(Directory.Exists(cu));                                           // token cũ không ở lại %TEMP%
            Assert.True(Directory.Exists(khoa));                                          // bản đang bị khoá: bỏ qua, không ném
        }
        finally { try { Directory.Delete(goc, true); } catch { } }
    }

    // ═════════════ 2. Nhả debugger ở mọi lối ra của "Mở list shop" ═════════════

    private static int SoLanNha(Ban b) => b.Ext.Dem("detachDebugger");

    private static async Task ChoNhaAsync(Ban b, int mong)
    {
        var han = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < han && SoLanNha(b) < mong) { await Task.Delay(20); }
        await Task.Delay(100);
    }

    [Fact]
    public async Task LoiRa_ThanhCong_NhaDungMotLan_KhongNhaHaiLan()
    {
        await using var b = await Ban.DungAsync();

        var kq = await b.Phien.MoDenDanhSachShopAsync(Ban.Login(), napProductMan: true);
        await ChoNhaAsync(b, 1);

        Assert.Null(kq.Error);
        Assert.Equal(new[] { "gotoSellerHome", "readShopList", "detachDebugger" }, b.HanhDong.ToArray());   // khuôn cũ GIỮ NGUYÊN: [..., readShopList, detachDebugger]
    }

    [Fact]
    public async Task LoiRa_KhacShopDaLuu_NhaDungMotLan()
    {
        await using var b = await Ban.DungAsync();

        var kq = await b.Phien.MoDenDanhSachShopAsync(Ban.Login(shopIdDaLuu: "999"), napProductMan: true);
        await ChoNhaAsync(b, 1);

        Assert.NotNull(kq.Error);
        Assert.Equal(1, SoLanNha(b));                                                  // DocXongThiDungAsync đã nhả — finally KHÔNG nhả thêm
    }

    [Fact]
    public async Task LoiRa_Captcha_NhaDebugger()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "gotoSellerHome") { return false; }
            await b.Rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify" });
            return true;
        };

        var kq = await b.Phien.MoDenDanhSachShopAsync(Ban.Login(), napProductMan: true);
        await ChoNhaAsync(b, 1);

        Assert.True(kq.Captcha);
        Assert.Equal(1, SoLanNha(b));
        Assert.Equal(0, b.Ext.Dem("readShopList"));
    }

    [Fact]
    public async Task LoiRa_ExtensionBaoLoi_NhaDebugger()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "gotoSellerHome") { return false; }
            await b.Rig.GuiAsync(new { action = "error", message = "không đọc được shop_info" });
            return true;
        };

        var kq = await b.Phien.MoDenDanhSachShopAsync(Ban.Login(), napProductMan: true);
        await ChoNhaAsync(b, 1);

        Assert.NotNull(kq.Error);
        Assert.Equal(1, SoLanNha(b));
    }

    [Fact]
    public async Task LoiRa_LoiDocDanhSachShop_NhaDebugger()
    {
        // Đã vào được banhang nhưng readShopList báo lỗi ⇒ ngoại lệ trong DocDanhSachShopAsync (KHÔNG phải khác shop) ⇒ trước đây KHÔNG nhả.
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "readShopList") { return false; }
            await b.Rig.GuiAsync(new { action = "error", message = "trang chưa sẵn" });
            return true;
        };

        var kq = await b.Phien.MoDenDanhSachShopAsync(Ban.Login(), napProductMan: true);
        await ChoNhaAsync(b, 1);

        Assert.NotNull(kq.Error);
        Assert.Equal(1, SoLanNha(b));
    }

    // ── Cầu nối ĐÃ ĐỨT ở lối ra: không được treo (SendAsync mặc định chờ nối lại 90s, không huỷ được) ──

    [Fact]
    public async Task NhaDebugger_CauNoiDaDut_TraVeNgay_MotDongGon_KhongStack_KhongChoNoiLai()
    {
        await using var rig = await BridgeTestRig.StartAsync();                          // choNoiLai mặc định = 90s như production
        await rig.NgatKetNoiAsync();
        Assert.False(rig.Channel.DaNoi);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var chay = OrdersBridgeSession.ThuNhaDebuggerAsync(rig.Channel, rig.Log, CancellationToken.None, chiKhiDaNoi: true);
        Assert.Same(chay, await Task.WhenAny(chay, Task.Delay(5000)));                   // không có bản vá ⇒ chờ tới 90s ⇒ đỏ ở đây
        await chay;
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), "mất " + sw.Elapsed);
        var dong = rig.Logs.Where(l => l.Contains("chrome.debugger")).ToList();
        var mot = Assert.Single(dong);
        Assert.Contains("cầu nối đã đứt", mot);
        Assert.DoesNotContain("Exception", mot);
        Assert.DoesNotContain(rig.Logs, l => l.Contains("   at "));                        // không stack ở bất kỳ dòng nào
        Assert.DoesNotContain(rig.Logs, l => l.Contains("chờ extension nối lại"));         // không đi vào vòng chờ nối lại
    }

    [Fact]
    public async Task NhaDebugger_DutDungLucGui_KhongChoNoiLai_DongGonKhongStack()
    {
        // Đua: lúc kiểm DaNoi còn true, ngay sau đó cầu nối đứt ⇒ SendAsync mặc định sẽ CHỜ nối lại 90s. Hạn chờ nối lại = 0 phải cắt nó ngay.
        await using var rig = await BridgeTestRig.StartAsync();
        await rig.NgatKetNoiAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var chay = OrdersBridgeSession.ThuNhaDebuggerAsync(rig.Channel, rig.Log, CancellationToken.None, chiKhiDaNoi: true, daNoiChoTest: () => true);
        Assert.Same(chay, await Task.WhenAny(chay, Task.Delay(5000)));
        await chay;
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), "mất " + sw.Elapsed);
        var mot = Assert.Single(rig.Logs.Where(l => l.Contains("Không nhả được chrome.debugger")));
        Assert.Contains("cầu nối vừa đứt", mot);
        Assert.DoesNotContain("   at ", mot);                                           // chỉ Message, không stack
        Assert.DoesNotContain("Exception", mot);
    }

    [Fact]
    public void NhaDebugger_FinallyCuaMoListShop_GoiVoiChiKhiDaNoi_VaDuongThanhCongGiuNguyen()
    {
        // Lối ra `finally` của "Mở list shop" PHẢI dùng chế độ chỉ-khi-đã-nối (không treo 90s khi cầu nối đã chết); đường thành công của
        // DocXongThiDungAsync giữ nguyên hành vi cũ (chờ nối lại — Brave còn sống, cầu nối chỉ đứt thoáng).
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var f = Path.Combine(d.FullName, "app", "Orders", "XuLyDonShopee.Core", "Services", "OrdersBridgeSession.cs");
            if (!File.Exists(f)) { continue; }
            var src = File.ReadAllText(f);
            Assert.Contains("ThuNhaDebuggerAsync(_channel, _log, CancellationToken.None, chiKhiDaNoi: true)", src);
            Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(src, @"await ThuNhaDebuggerAsync\(").Count);   // finally + hai lối của DocXongThiDungAsync (khác shop / thành công)
            return;
        }
        Assert.Fail("không thấy OrdersBridgeSession.cs");
    }

    [Fact]
    public async Task NhaDebugger_CauNoiChuaKhoiDong_KhongNem_TraVeNgay()
    {
        var log = new List<string>();
        using var kenh = new OrdersBridgeChannel(log.Add);                                // chưa Start: không cổng, không socket

        var chay = OrdersBridgeSession.ThuNhaDebuggerAsync(kenh, log.Add, CancellationToken.None, chiKhiDaNoi: true);

        Assert.Same(chay, await Task.WhenAny(chay, Task.Delay(2000)));
        await chay;
        Assert.Single(log);
        Assert.DoesNotContain(log, l => l.Contains("   at "));
    }

    [Fact]
    public async Task NhaDebugger_CauNoiDangNoi_VanGuiDetach_NhuCu()
    {
        await using var rig = await BridgeTestRig.StartAsync();

        await OrdersBridgeSession.ThuNhaDebuggerAsync(rig.Channel, rig.Log, CancellationToken.None, chiKhiDaNoi: true);

        using var goi = await rig.NhanLenhAsync(TimeSpan.FromSeconds(3), boQuaPing: true);
        Assert.Equal("detachDebugger", goi.RootElement.GetProperty("action").GetString());
    }

    [Fact]
    public async Task LoiRa_Huy_KhongNha()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = (a, lan, g) => Task.FromResult(a == "gotoSellerHome");              // người dùng chưa đăng nhập: không trả lời
        using var cts = new CancellationTokenSource();

        var chay = b.Phien.MoDenDanhSachShopAsync(Ban.Login(), napProductMan: true, cts.Token);
        await Task.Delay(700);
        Assert.False(chay.IsCompleted);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chay);
        await Task.Delay(500);
        Assert.Equal(0, SoLanNha(b));                                                  // huỷ = người dùng bấm Dừng: tầng App đóng cửa sổ, không nhả
    }
}
