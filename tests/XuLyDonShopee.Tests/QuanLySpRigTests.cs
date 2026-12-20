using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using Shopee.ProductMan.XemLane;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>"Quản lý SP" — vòng lần lượt từng shop trên CẦU NỐI THẬT</b> (<see cref="BridgeTestRig"/> + <see cref="VaoThangVongMotShopTests.GiaExtension"/> đóng vai extension; KHÔNG phóng Brave):
/// khoá thứ tự lệnh mỗi shop (<c>openShopDetail</c> → <c>sellerApp</c> → về picker), hạn im lặng được tiến độ làm mới, <c>no-app</c> / captcha / <c>login</c> dừng cả lượt,
/// lỗi thường sang shop kế, huỷ gửi <c>sellerAppStop</c>, khoá điều khiển đi xuống launcher, <c>app-config.json</c> làn Xem có <c>appDriveKey</c> còn làn Chính thì không.
/// </summary>
public class QuanLySpRigTests
{
    private const string BaShop =
        """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"},""" +
        """{"rowKey":"222","name":"Shop Hai","login":"shop.hai"},""" +
        """{"rowKey":"333","name":"Shop Ba","login":"shop.ba"}]""";

    private const string Khoa = "0123456789abcdef0123456789abcdef";

    private sealed class Ban : IAsyncDisposable
    {
        public BridgeTestRig Rig = null!;
        public VaoThangVongMotShopTests.GiaExtension Ext = null!;
        public OrdersBridgeSession Phien = null!;
        public string ThuMuc = null!;
        public int SoLanNghi;

        /// <summary>Các quãng CHỜ NGUỘI (429 / 403) mà phiên đã xin — test không ngồi chờ thật.</summary>
        public List<TimeSpan> LanCho { get; } = new();
        public List<string> GoiSellerApp { get; } = new();
        public List<string> GoiSellerAppStop { get; } = new();

        /// <summary>rowKey của dòng picker mà <c>openShopDetail</c> gần nhất bấm (để <c>readSyncShop</c> trả đúng "shop vừa mở").</summary>
        public string? RowKeyDangMo;

        /// <summary>Kịch bản <c>shop_info</c> của tab vừa mở theo rowKey đã bấm → (shop_id, tên) hoặc null = lỗi đọc. Mặc định: shop_id = rowKey, tên = tên dòng picker (shop đúng).</summary>
        public Func<string, (long Id, string Name)?> DocShop { get; set; } = null!;

        public int SoLanDocShop;

        /// <summary>Kịch bản trả lời lệnh <c>sellerApp</c> của shop thứ n (1..): (n, token, rig) → gửi gói. Mặc định: thành công ngay.</summary>
        public Func<int, string, BridgeTestRig, Task> TraLoi { get; set; } = null!;

        public static async Task<Ban> DungAsync()
        {
            var b = new Ban();
            b.Rig = await BridgeTestRig.StartAsync();
            b.Ext = new VaoThangVongMotShopTests.GiaExtension(b.Rig);
            b.Ext.DanhSachShop.Clear();
            b.Ext.DanhSachShop.Add(BaShop);
            b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "sync", tomTat = $"Đã đồng bộ {n * 10} SP" } });
            var tenTheoRow = new Dictionary<string, string> { ["111"] = "Shop Một", ["222"] = "Shop Hai", ["333"] = "Shop Ba" };
            b.DocShop = rk => (long.Parse(rk), tenTheoRow[rk]);
            b.Ext.Chen = async (a, lan, g) =>
            {
                if (a == "openShopDetail") { b.RowKeyDangMo = g.GetProperty("shopId").GetString(); return false; }
                if (a == "readSyncShop")
                {
                    b.SoLanDocShop++;
                    var r = b.DocShop(b.RowKeyDangMo!);
                    var data = r is { } v
                        ? JsonSerializer.Serialize(new { ok = true, shopId = v.Id, shopName = v.Name })
                        : JsonSerializer.Serialize(new { ok = false, loai = "other", error = "không đọc được shop_info" });
                    await b.Rig.GuiAsync(new { action = "pageData", kind = "productShop", token = g.GetProperty("token").GetString(), data });
                    return true;
                }
                if (a == "gotoSellerCentre") { await b.Rig.GuiAsync(new { action = "atSellerCentre" }); return true; }
                if (a == "sellerAppStop") { b.GoiSellerAppStop.Add(g.GetRawText()); return false; }
                if (a == "sellerApp")
                {
                    b.GoiSellerApp.Add(g.GetRawText());
                    await b.TraLoi(lan, g.GetProperty("token").GetString()!, b.Rig);
                    return true;
                }
                return false;
            };
            b.ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_qlsp_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(b.ThuMuc);
            b.Phien = new OrdersBridgeSession(
                userDataDir: Path.Combine(b.ThuMuc, "profiles", "9-brave"), log: b.Rig.Log, invoiceDir: Path.Combine(b.ThuMuc, "phieu"), province: "Thanh Hóa",
                layCauHinhHub: () => throw new InvalidOperationException("hook cấu hình Hub KHÔNG được gọi qua seam test"));
            b.Phien.TuyChonXacMinh = new XuLyDonShopee.Core.Services.MoShop.TuyChonXacMinhShop(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(60));
            b.Phien.ChoNguoiQuanLySpChoTest = (d, ct) => { b.LanCho.Add(d); return Task.CompletedTask; };
            b.Phien.GioHienTaiQuanLySp = () => new DateTime(2026, 12, 10, 9, 0, 0);
            b.Phien.DungChoTest(b.Rig.Channel,
                launcher: url => { _ = b.Rig.GuiAsync(new { action = "ready" }); return null; },
                nghi: ct => { b.SoLanNghi++; return Task.CompletedTask; });
            return b;
        }

        public static OrdersLoginParams Login() => new("tk.a", "", null, null, KieuDangNhap.Subaccount, null);

        public IReadOnlyList<string> HanhDong => b_actions();
        private IReadOnlyList<string> b_actions() => Ext.Actions.ToList();

        public async ValueTask DisposeAsync()
        {
            await Ext.DisposeAsync();
            try { Phien.Dispose(); } catch { }
            await Rig.DisposeAsync();
            try { Directory.Delete(ThuMuc, true); } catch { }
        }
    }

    private static async Task<T> ChoAsync<T>(Task<T> t, int giay = 20)
    {
        var xong = await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(giay)));
        Assert.True(xong == t, "lượt Quản lý SP không kết thúc trong hạn test");
        return await t;
    }

    // ═════════════ 1. Chuỗi lệnh + kết quả ═════════════

    [Fact]
    public async Task BaShop_DongBo_ChuoiLenhMoiShop_DungThuTu_VaKhoaDiXuongLauncher()
    {
        await using var b = await Ban.DungAsync();
        var tienDo = new List<TienDoQuanLySp>();

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, tienDo.Add));

        Assert.Null(kq.Loi);
        Assert.Null(kq.LyDoDung);
        Assert.Equal(3, kq.TongShop);
        Assert.Equal(new[] { "Đã đồng bộ 10 SP", "Đã đồng bộ 20 SP", "Đã đồng bộ 30 SP" }, kq.Shops.Select(s => s.TomTat).ToArray());
        Assert.All(kq.Shops, s => Assert.True(s.Ok));
        Assert.Equal(new[] { "shop.mot", "shop.hai", "shop.ba" }, kq.Shops.Select(s => s.ShopLogin).ToArray());

        var h = b.HanhDong;
        Assert.Equal(new[] { "gotoSellerCentre", "readShopList" }, h.Take(2).ToArray());
        var thanShop = h.Skip(2).ToList();
        // Mỗi shop: openShopDetail → sellerApp → (về picker: closeShopTab). Không lệnh nào khác tác động lên shop.
        Assert.Equal(new[] { "openShopDetail", "sellerApp", "closeShopTab" }, thanShop.Take(3).ToArray());
        Assert.Equal(3, thanShop.Count(a => a == "sellerApp"));
        Assert.Equal(3, thanShop.Count(a => a == "openShopDetail"));
        Assert.Equal("detachDebugger", thanShop.Last());
        Assert.DoesNotContain(thanShop, a => a is "readToShip" or "syncOrders" or "prepareNextOrder" or "chayKm");

        // Gói sellerApp: token = shopId, đúng việc, đúng khoá, KHÔNG shopId riêng (tránh lệch rowKey ↔ cnsc_shop_id).
        var goi = b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement).ToList();
        Assert.Equal(new[] { "111", "222", "333" }, goi.Select(g => g.GetProperty("token").GetString()).ToArray());
        Assert.All(goi, g => { Assert.Equal("sync", g.GetProperty("viec").GetString()); Assert.Equal(Khoa, g.GetProperty("khoa").GetString()); Assert.False(g.TryGetProperty("shopId", out _)); });

        // Khoá đi xuống launcher (chỉ lần phóng của Quản lý SP) + Product Man được nạp.
        Assert.All(b.Phien.LanPhongAppDriveKey, k => Assert.Equal(Khoa, k));
        Assert.NotEmpty(b.Phien.LanPhongAppDriveKey);
        Assert.All(b.Phien.LanPhongNapProductMan, n => Assert.True(n));
        // M-a: Đồng bộ KHÔNG bao giờ xin cờ xoá bản nháp; cũng không đọc shop_info xác minh (chỉ việc xoá cần).
        Assert.NotEmpty(b.Phien.LanPhongXoaNhap);
        Assert.All(b.Phien.LanPhongXoaNhap, x => Assert.False(x));
        Assert.Equal(0, b.SoLanDocShop);
        Assert.Equal(2, b.SoLanNghi);                       // nghỉ giữa 3 shop = 2 lần, không nghỉ sau shop cuối
        Assert.Contains(tienDo, t => t.ShopSo == 2 && t.TongShop == 3 && t.ShopName == "Shop Hai");
    }

    [Fact]
    public async Task Video_GuiViecVideo_VaCauTongKet()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "video", tomTat = "Gắn video xong: gắn 5, lỗi 0, bỏ qua 1." } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.Video, Khoa, null));

        Assert.All(b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement), g => Assert.Equal("video", g.GetProperty("viec").GetString()));
        Assert.Equal("Gắn video xong 3/3 shop", kq.CauTongKet(ViecQuanLySp.Video));
    }

    [Fact]
    public async Task Video_KhiDaGuiLenh_SauDangMoShop_VaSauSendAsync()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "video", tomTat = "Gắn video xong: gắn 1, lỗi 0, bỏ qua 0." } });
        var thuTu = new List<string>();

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(
            Ban.Login(), ViecQuanLySp.Video, Khoa, p => thuTu.Add("td:" + p.Text),
            khiDaGuiLenhGanVideo: () => thuTu.Add("gui")));

        Assert.Null(kq.Loi);
        var iMo = thuTu.FindIndex(t => t == "td:Đang mở shop...");
        var iGui = thuTu.FindIndex(t => t == "gui");
        Assert.True(iMo >= 0, "Core phải phát nhịp Đang mở shop...");
        Assert.True(iGui > iMo, "callback gửi lệnh gắn phải SAU nhịp Đang mở shop...");
        Assert.Equal(3, thuTu.Count(t => t == "gui"));
        Assert.Equal(3, b.GoiSellerApp.Count);
    }

    // ═════════════ 1b. Xoá bản nháp (plan 2026-12-10) ═════════════

    [Fact]
    public async Task XoaNhap_BaShop_GuiViecDeleteDrafts_MoiShopMotLan_ShopRongBaoKhongCoBanNhap_CauTongKet()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new
        {
            action = "pageData", kind = "sellerAppKetQua", token,
            data = new { ok = true, viec = "deleteDrafts", tomTat = n == 2 ? "Shop không có bản nháp nào để xoá." : $"✓ Đã xoá {n * 7}/{n * 7} bản nháp" },
        });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));

        Assert.Null(kq.Loi);
        Assert.Null(kq.LyDoDung);
        Assert.Equal(3, kq.Shops.Count);
        Assert.Equal("Shop không có bản nháp nào để xoá.", kq.Shops[1].TomTat);
        Assert.All(kq.Shops, s => Assert.True(s.Ok));
        var goi = b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement).ToList();
        Assert.Equal(3, goi.Count);
        Assert.All(goi, g => { Assert.Equal("deleteDrafts", g.GetProperty("viec").GetString()); Assert.Equal(Khoa, g.GetProperty("khoa").GetString()); });
        // M-b: lệnh xoá mang shopId ĐÃ XÁC MINH (= shop_id đọc từ shop_info, khớp rowKey picker).
        Assert.Equal(new[] { "111", "222", "333" }, goi.Select(g => g.GetProperty("shopId").GetString()).ToArray());
        // Mỗi shop: openShopDetail → (đọc shop_info ≥ 2 lần để xác minh) → sellerApp → về picker; cửa sổ ở lại (detach, không đóng).
        var thanShop = b.HanhDong.Skip(2).ToList();
        Assert.Equal(new[] { "openShopDetail", "readSyncShop", "readSyncShop" }, thanShop.Take(3).ToArray());
        Assert.Equal(new[] { "sellerApp", "closeShopTab" }, thanShop.SkipWhile(a => a != "sellerApp").Take(2).ToArray());
        Assert.True(thanShop.IndexOf("readSyncShop") < thanShop.IndexOf("sellerApp"), "xác minh shop phải TRƯỚC lệnh xoá");
        Assert.Equal("detachDebugger", thanShop.Last());
        Assert.Equal("Xoá bản nháp xong 3/3 shop", kq.CauTongKet(ViecQuanLySp.XoaNhap));
        Assert.Equal("deleteDrafts", ViecQuanLySp.XoaNhap.TenLenh());
    }

    [Fact]
    public async Task XoaNhap_LoiThuongOMotShop_SangShopKe_CaptchaThiDungCaLuot()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new
        {
            action = "pageData", kind = "sellerAppKetQua", token,
            data = n == 1 ? new { ok = false, viec = "deleteDrafts", tomTat = "số gõ vào không khớp", loai = "other" }
                          : new { ok = false, viec = "deleteDrafts", tomTat = "Shopee hiện captcha", loai = "captcha" },
        });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));

        Assert.Equal(2, kq.Shops.Count);                    // shop 1 lỗi thường ⇒ sang shop 2; shop 2 captcha ⇒ dừng, không mở shop 3
        Assert.False(kq.Shops[0].Ok);
        Assert.StartsWith("captcha", kq.LyDoDung);
        Assert.Equal(2, b.GoiSellerApp.Count);
    }

    [Fact]
    public async Task XoaNhap_Huy_GuiSellerAppStopMangViecDeleteDrafts()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => Task.CompletedTask;
        using var cts = new CancellationTokenSource();

        var chay = b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null, cts.Token);
        var dl = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < dl && b.GoiSellerApp.Count == 0) { await Task.Delay(20); }
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChoAsync(chay));
        dl = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < dl && b.GoiSellerAppStop.Count == 0) { await Task.Delay(20); }
        var stop = Assert.Single(b.GoiSellerAppStop);
        Assert.Equal("deleteDrafts", JsonDocument.Parse(stop).RootElement.GetProperty("viec").GetString());
    }

    [Fact]
    public async Task XoaNhap_CoCuaSoXoa_ChiKhiXoaNhap_VideoVaDongBoKhongXinCo()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteDrafts", tomTat = "ok" } });
        await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));
        Assert.NotEmpty(b.Phien.LanPhongXoaNhap);
        Assert.All(b.Phien.LanPhongXoaNhap, x => Assert.True(x));
        Assert.All(b.Phien.LanPhongAppDriveKey, k => Assert.Equal(Khoa, k));

        await using var v = await Ban.DungAsync();
        v.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "video", tomTat = "ok" } });
        await ChoAsync(v.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.Video, Khoa, null));
        Assert.All(v.Phien.LanPhongXoaNhap, x => Assert.False(x));
    }

    [Fact]
    public async Task XoaNhap_SaiShop_KhongXoa_GhiShopLoi_SangShopKe_DongTabShopSai()
    {
        await using var b = await Ban.DungAsync();
        // Dòng "222" mở ra shop 999 (tên khác) ⇒ SAI SHOP.
        b.DocShop = rk => rk == "222" ? (999L, "Shop Lạ") : (long.Parse(rk), rk == "111" ? "Shop Một" : "Shop Ba");
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteDrafts", tomTat = "ok" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));

        Assert.Null(kq.LyDoDung);
        Assert.Equal(3, kq.Shops.Count);
        Assert.Equal(new[] { true, false, true }, kq.Shops.Select(s => s.Ok).ToArray());
        Assert.Contains("sai shop", kq.Shops[1].TomTat);
        Assert.Contains("không xoá", kq.Shops[1].TomTat);
        // KHÔNG có lệnh xoá nào cho shop 222; shop 1 và 3 vẫn chạy.
        var token = b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement.GetProperty("token").GetString()).ToArray();
        Assert.Equal(new[] { "111", "333" }, token);
        Assert.Equal(3, b.HanhDong.Count(a => a == "closeShopTab"));   // shop sai vẫn được đóng tab về picker
    }

    [Fact]
    public async Task XoaNhap_RowKeyKhacShopId_NhungTenKhop_ChayVoiShopIdThat_TenLechThiTuChoi()
    {
        await using var b = await Ban.DungAsync();
        // rowKey picker KHÔNG phải shop_id (mốc chưa đo thật): shop_info trả id khác. Tên khớp dòng ⇒ xoá được, lệnh mang shop_id thật; tên lệch ⇒ từ chối.
        b.DocShop = rk => rk switch { "111" => (5551L, "shop một"), "222" => (5552L, "Shop Khác"), _ => (5553L, "Shop Ba") };
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteDrafts", tomTat = "ok" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));

        Assert.Equal(new[] { true, false, true }, kq.Shops.Select(s => s.Ok).ToArray());
        var goi = b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement).ToList();
        Assert.Equal(new[] { "5551", "5553" }, goi.Select(g => g.GetProperty("shopId").GetString()).ToArray());
        Assert.Equal(new[] { "111", "333" }, goi.Select(g => g.GetProperty("token").GetString()).ToArray());
    }

    [Fact]
    public async Task XoaNhap_KhongDocDuocShopInfo_KhongXoa_GhiLoi()
    {
        await using var b = await Ban.DungAsync();
        b.DocShop = rk => null;                                   // extension báo lỗi đọc shop_info ở mọi shop
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteDrafts", tomTat = "ok" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));

        Assert.Equal(3, kq.Shops.Count);
        Assert.All(kq.Shops, s => { Assert.False(s.Ok); Assert.Contains("không xoá", s.TomTat); });
        Assert.Empty(b.GoiSellerApp);
    }

    // ═════════════ 1c. Xoá SP đang bán theo yêu cầu (plan 2026-12-11) ═════════════

    private static IReadOnlyDictionary<string, string> MucTieu(params (string Login, string Id)[] d) => d.ToDictionary(x => x.Login, x => x.Id);

    [Fact]
    public async Task XoaSpDangBan_ChiChayShopCoYeuCau_GuiViecDeleteLive_MangShopIdDaXacMinh_CoCuaSoXoa()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteLive", tomTat = "✓ Đã xoá 5/5 SP" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaSpDangBan, Khoa, null, mucTieuXoaLive: MucTieu(("shop.hai", "222"), ("shop.ba", "333"))));

        Assert.Null(kq.Loi);
        Assert.Equal(new[] { "shop.hai", "shop.ba" }, kq.Shops.Select(s => s.ShopLogin).ToArray());   // shop.mot không có yêu cầu ⇒ không ghé
        var goi = b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement).ToList();
        Assert.All(goi, g => Assert.Equal("deleteLive", g.GetProperty("viec").GetString()));
        Assert.Equal(new[] { "222", "333" }, goi.Select(g => g.GetProperty("shopId").GetString()).ToArray());
        Assert.Equal("deleteLive", ViecQuanLySp.XoaSpDangBan.TenLenh());
        Assert.Equal("Xoá SP đang bán", ViecQuanLySp.XoaSpDangBan.TenViec());
        Assert.NotEmpty(b.Phien.LanPhongXoaLive);
        Assert.All(b.Phien.LanPhongXoaLive, x => Assert.True(x));
        Assert.All(b.Phien.LanPhongXoaNhap, x => Assert.False(x));        // cờ xoá bản nháp KHÔNG bật theo
        var thanShop = b.HanhDong.Skip(2).ToList();
        Assert.True(thanShop.IndexOf("readSyncShop") < thanShop.IndexOf("sellerApp"), "xác minh shop phải TRƯỚC lệnh xoá");
    }

    [Fact]
    public async Task XoaSpDangBan_ShopMoRaKhacShopCuaYeuCau_KhongXoa_GhiLoi()
    {
        await using var b = await Ban.DungAsync();
        // Dòng picker "shop.hai" mở ra đúng shop 222 nhưng yêu cầu xoá nhắm tới shop 777 ⇒ KHÔNG xoá.
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteLive", tomTat = "ok" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaSpDangBan, Khoa, null, mucTieuXoaLive: MucTieu(("shop.hai", "777"), ("shop.ba", "333"))));

        Assert.Equal(new[] { false, true }, kq.Shops.Select(s => s.Ok).ToArray());
        Assert.Contains("KHÁC shop của yêu cầu xoá", kq.Shops[0].TomTat);
        Assert.Equal(new[] { "333" }, b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement.GetProperty("shopId").GetString()).ToArray());
    }

    [Fact]
    public async Task XoaSpDangBan_ThieuBangMucTieu_KhongChayGi_KhongPhongBrave()
    {
        await using var b = await Ban.DungAsync();
        foreach (var mt in new IReadOnlyDictionary<string, string>?[] { null, MucTieu(), MucTieu(("khong.co", "1")) })
        {
            var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaSpDangBan, Khoa, null, mucTieuXoaLive: mt));
            Assert.NotNull(kq.Loi);
            Assert.Empty(kq.Shops);
        }
        Assert.Empty(b.GoiSellerApp);
    }

    [Fact]
    public async Task XoaSpDangBan_Huy_GuiSellerAppStopMangViecDeleteLive()
    {
        var hanCu = OrdersBridgeSession.HanChoDungXoaLive;
        OrdersBridgeSession.HanChoDungXoaLive = TimeSpan.FromMilliseconds(300);   // không ngồi chờ 70 giây thật
        try { await XoaSpDangBanHuyCore(); }
        finally { OrdersBridgeSession.HanChoDungXoaLive = hanCu; }
    }

    [Fact]
    public async Task XoaSpDangBan_Huy_ChoExtensionBaoLuotXoaKetThucRoiMoiThoat_ChoToiDaHanChoDung()
    {
        var hanCu = OrdersBridgeSession.HanChoDungXoaLive;
        OrdersBridgeSession.HanChoDungXoaLive = TimeSpan.FromSeconds(30);
        try
        {
            await using var b = await Ban.DungAsync();
            var batDau = new TaskCompletionSource();
            string? tokenLuot = null;
            b.TraLoi = (n, token, rig) => { tokenLuot = token; batDau.TrySetResult(); return Task.CompletedTask; };   // lượt xoá "đang chạy" (không trả lời)
            using var cts = new CancellationTokenSource();
            var chay = b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaSpDangBan, Khoa, null, cts.Token, mucTieuXoaLive: MucTieu(("shop.mot", "111")));
            await batDau.Task.WaitAsync(TimeSpan.FromSeconds(15));
            cts.Cancel();
            var dl = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < dl && b.GoiSellerAppStop.Count == 0) { await Task.Delay(20); }
            Assert.NotEmpty(b.GoiSellerAppStop);
            await Task.Delay(500);
            Assert.False(chay.IsCompleted, "phải CHỜ extension báo lượt xoá kết thúc, chưa được thoát (kẻo app giết Brave giữa lô)");

            // extension báo gói "đã dừng" sau khi lô dở xong + báo Hub
            await b.Rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = tokenLuot, data = new { ok = false, viec = "deleteLive", tomTat = "đã dừng theo yêu cầu", loai = "other" } });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChoAsync(chay));
        }
        finally { OrdersBridgeSession.HanChoDungXoaLive = hanCu; }
    }

    private static async Task XoaSpDangBanHuyCore()
    {
        await using var b = await Ban.DungAsync();
        var batDau = new TaskCompletionSource();
        b.TraLoi = (n, token, rig) => { batDau.TrySetResult(); return Task.CompletedTask; };   // không trả lời ⇒ chờ
        using var cts = new CancellationTokenSource();

        var chay = b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaSpDangBan, Khoa, null, cts.Token, mucTieuXoaLive: MucTieu(("shop.mot", "111")));
        await batDau.Task.WaitAsync(TimeSpan.FromSeconds(15));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChoAsync(chay));
        var dl = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < dl && b.GoiSellerAppStop.Count == 0) { await Task.Delay(20); }

        Assert.Contains(b.GoiSellerAppStop, g => JsonDocument.Parse(g).RootElement.GetProperty("viec").GetString() == "deleteLive");
    }

    [Fact]
    public async Task CacViecKhac_KhongXinCoXoaLive()
    {
        await using var b = await Ban.DungAsync();
        await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));
        Assert.All(b.Phien.LanPhongXoaLive, x => Assert.False(x));
        await using var v = await Ban.DungAsync();
        await ChoAsync(v.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));
        Assert.All(v.Phien.LanPhongXoaLive, x => Assert.False(x));
    }

    [Fact]
    public void KhopMucTieuXoaLive_CacCa()
    {
        var mt = MucTieu(("shop.mot", "111"));
        Assert.True(OrdersBridgeSession.KhopMucTieuXoaLive(mt, "shop.mot", "111"));
        Assert.True(OrdersBridgeSession.KhopMucTieuXoaLive(mt, "shop.mot", " 111 "));
        Assert.False(OrdersBridgeSession.KhopMucTieuXoaLive(mt, "shop.mot", "112"));
        Assert.False(OrdersBridgeSession.KhopMucTieuXoaLive(mt, "shop.hai", "111"));
        Assert.False(OrdersBridgeSession.KhopMucTieuXoaLive(mt, "shop.mot", null));
        Assert.False(OrdersBridgeSession.KhopMucTieuXoaLive(mt, "shop.mot", ""));
        Assert.False(OrdersBridgeSession.KhopMucTieuXoaLive(null, "shop.mot", "111"));
    }

    [Fact]
    public void DoiChieuShopTruocXoa_CacCa()
    {
        var xm = new XuLyDonShopee.Core.Services.MoShop.TuyChonXacMinhShop(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(5));
        var dong = new ShopListItem("111", "Shop Một", "shop.mot");
        static (TimeSpan, KetQuaDocShop) Doc(double giay, long id, string? ten = "x") => (TimeSpan.FromSeconds(giay), new KetQuaDocShop(true, null, null, id, ten));
        var loi = (TimeSpan.FromSeconds(1), new KetQuaDocShop(false, "other", "lỗi", 0, null));

        // một lần đọc / lần cuối lỗi / hai id khác nhau ⇒ đọc tiếp
        Assert.Equal(OrdersBridgeSession.KetLuanTruocXoa.DocTiep, OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 111) }, dong, xm).KetLuan);
        Assert.Equal(OrdersBridgeSession.KetLuanTruocXoa.DocTiep, OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 111), loi }, dong, xm).KetLuan);
        Assert.Equal(OrdersBridgeSession.KetLuanTruocXoa.DocTiep, OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 111), Doc(1, 222) }, dong, xm).KetLuan);
        // hai lần cùng id = rowKey ⇒ đúng ngay
        Assert.Equal((OrdersBridgeSession.KetLuanTruocXoa.Dung, "111"), OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 111), Doc(1, 111) }, dong, xm));
        // id khác, tên lệch: chưa quá mốc ⇒ đọc tiếp (shop_info có thể còn cũ); quá mốc ⇒ SAI
        Assert.Equal(OrdersBridgeSession.KetLuanTruocXoa.DocTiep, OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 999, "Lạ"), Doc(1, 999, "Lạ") }, dong, xm).KetLuan);
        Assert.Equal(OrdersBridgeSession.KetLuanTruocXoa.Sai, OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 999, "Lạ"), Doc(6, 999, "Lạ") }, dong, xm).KetLuan);
        // id khác nhưng tên khớp (không phân biệt hoa thường): chỉ ĐÚNG sau mốc chờ, và trả shop_id thật
        Assert.Equal(OrdersBridgeSession.KetLuanTruocXoa.DocTiep, OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 999, "SHOP MỘT"), Doc(1, 999, "SHOP MỘT") }, dong, xm).KetLuan);
        Assert.Equal((OrdersBridgeSession.KetLuanTruocXoa.Dung, "999"), OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 999, "SHOP MỘT"), Doc(6, 999, "SHOP MỘT") }, dong, xm));
        // tên rỗng ⇒ không tính là khớp
        Assert.Equal(OrdersBridgeSession.KetLuanTruocXoa.Sai, OrdersBridgeSession.DoiChieuShopTruocXoa(new[] { Doc(0, 999, null), Doc(6, 999, null) }, dong, xm).KetLuan);
    }

    [Fact]
    public void XoaNhap_TenViec_VaHanRiengCuaViec()
    {
        Assert.Equal("Xoá bản nháp", ViecQuanLySp.XoaNhap.TenViec());
        Assert.Equal("Đồng bộ SP", ViecQuanLySp.DongBo.TenViec());
        Assert.Equal("Gắn video", ViecQuanLySp.Video.TenViec());
        Assert.Equal(new[] { "sync", "video", "deleteDrafts" }, new[] { ViecQuanLySp.DongBo, ViecQuanLySp.Video, ViecQuanLySp.XoaNhap }.Select(v => v.TenLenh()).ToArray());
    }

    // ═════════════ 2. Dừng cả lượt / sang shop kế ═════════════

    [Fact]
    public async Task NoApp_DungCaLuotNgayOShopDau_KhongMoShopSau()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = false, viec = "video", tomTat = "Chưa mở app Shopee Upload / sai cổng", loai = "no-app" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.Video, Khoa, null));

        Assert.Single(kq.Shops);
        Assert.False(kq.Shops[0].Ok);
        Assert.Contains("Product Man chưa sẵn sàng", kq.LyDoDung);
        Assert.Equal(1, b.HanhDong.Count(a => a == "openShopDetail"));
        Assert.Equal(0, b.SoLanNghi);
        Assert.Contains("DỪNG SỚM", kq.CauTongKet(ViecQuanLySp.Video));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("hub")]
    [InlineData("no-ext")]
    public async Task LoaiLoiNang_DungCaLuot(string loai)
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = false, viec = "sync", tomTat = "lỗi nặng", loai } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.Single(kq.Shops);
        Assert.NotNull(kq.LyDoDung);
        Assert.Equal(1, b.HanhDong.Count(a => a == "sellerApp"));
    }

    // ═════════════ 2b. Shopee 429 / 403: chờ nguội + thử lại; nghỉ giữa shop ═════════════

    private static Task GuiLoi(BridgeTestRig rig, string token, string tomTat, string loai)
        => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = false, viec = "sync", tomTat, loai } });

    private static Task GuiOk(BridgeTestRig rig, string token, int n)
        => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "sync", tomTat = $"Đã đồng bộ {n * 10} SP" } });

    private static string[] TokenCacLenh(Ban b) => b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement.GetProperty("token").GetString()!).ToArray();

    /// <summary>Dựng danh sách <paramref name="n"/> shop (rowKey 1001..; login s1..; tên "Shop i") cho test vòng dài.</summary>
    private static void DatNShop(Ban b, int n)
    {
        b.Ext.DanhSachShop.Clear();
        b.Ext.DanhSachShop.Add("[" + string.Join(",", Enumerable.Range(1, n).Select(i => $"{{\"rowKey\":\"{1000 + i}\",\"name\":\"Shop {i}\",\"login\":\"s{i}\"}}")) + "]");
        b.DocShop = rk => (long.Parse(rk), "Shop " + (long.Parse(rk) - 1000));
    }

    [Fact]
    public async Task RateLimit429_LeMotShop_KhongChoMuoiPhut_HoanCuoiLuot_ThuLaiMotLan_ChayTiepKhongDung()
    {
        await using var b = await Ban.DungAsync();
        // shop 2 bị 429 ở lần đầu (n == 2), lần thử lại cuối lượt thì ok.
        b.TraLoi = (n, token, rig) => n == 2 ? GuiLoi(rig, token, "Shopee trả HTTP 429 quá nhiều yêu cầu", "rate-limit") : GuiOk(rig, token, n);
        var tienDo = new List<TienDoQuanLySp>();
        var bao = new List<KetQuaQuanLySpMotShop>();

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, tienDo.Add, khiXongShop: bao.Add));

        Assert.Null(kq.LyDoDung);
        Assert.Null(kq.Loi);
        Assert.Equal(3, kq.Shops.Count);
        Assert.All(kq.Shops, s => Assert.True(s.Ok));
        Assert.StartsWith("thử lại:", kq.Shops[1].TomTat);
        Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);   // KHÔNG có quãng chờ 10 phút; chỉ nguội cuối lượt
        Assert.DoesNotContain(OrdersBridgeSession.ChoSauRateLimit, b.LanCho);
        Assert.Equal(new[] { "111", "222", "333", "222" }, TokenCacLenh(b));  // shop 3 chạy TRƯỚC khi shop 2 được thử lại
        Assert.Contains(tienDo, t => t.Text.Contains("429") && t.Text.Contains("3 phút"));
        Assert.Equal(4, bao.Count);                       // bảng kết quả nhận cả dòng lỗi lẫn dòng thử lại
        Assert.False(bao[1].Ok);
        Assert.Equal("rate-limit", bao[1].Loai);
        Assert.True(bao[3].Ok);
        Assert.Equal(2, b.SoLanNghi);                     // chỉ nghỉ giữa các shop (1–2'), không nghỉ thêm vì 429
        Assert.Equal("Đồng bộ SP xong 3/3 shop", kq.CauTongKet(ViecQuanLySp.DongBo));
    }

    [Fact]
    public async Task RateLimit429_ShopDauTienBi429_CungHoanCuoiLuot()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => n == 1 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);
        Assert.Equal(new[] { "111", "222", "333", "111" }, TokenCacLenh(b));
        Assert.All(kq.Shops, s => Assert.True(s.Ok));
    }

    [Fact]
    public async Task RateLimit429_Vtinho_MuoiSauShop_ShopBonLuon429_LuotChayHetMuoiSau_ThuLaiMotLanCuoiLuot_KhongChoMuoiPhut()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 16);
        // Đúng cảnh log thật: shop 4 (Vtinho Store) 429 ở mọi lần; các shop khác xong.
        b.TraLoi = (n, token, rig) => token == "1004" ? GuiLoi(rig, token, "lỗi gọi Shopee: Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút rồi chạy lại phần còn lại [lệnh: /api/v3/mpsku/list/v2/get_draft_product_list] (chưa gửi gì lên Hub)", "rate-limit") : GuiOk(rig, token, n);
        var bao = new List<KetQuaQuanLySpMotShop>();

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, khiXongShop: bao.Add), 60);

        Assert.Null(kq.LyDoDung);                         // KHÔNG dừng sớm
        Assert.Equal(16, kq.Shops.Count);
        Assert.Equal(15, kq.Shops.Count(s => s.Ok));
        Assert.False(kq.Shops[3].Ok);
        Assert.StartsWith("thử lại:", kq.Shops[3].TomTat);
        Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);   // không một quãng 10 phút nào
        var tokens = TokenCacLenh(b);
        Assert.Equal(17, tokens.Length);
        Assert.Equal(2, tokens.Count(t => t == "1004"));  // shop 4 đúng hai lần: lần đầu + MỘT lần cuối lượt
        Assert.Equal("1004", tokens[^1]);
        var cau = kq.CauTongKet(ViecQuanLySp.DongBo);
        Assert.Contains("xong 15/16 shop", cau);
        Assert.Contains("Shopee từ chối riêng 1 shop (429", cau);
        Assert.Contains("Shop 4", cau);
        Assert.DoesNotContain("DỪNG SỚM", cau);
    }

    [Fact]
    public async Task RateLimit429_HaiShopLienTiep_ChoNguoiMuoiPhut_ThuLaiDungShopThu2_ThanhCong_RoiShopDauThuLaiCuoiLuot()
    {
        await using var b = await Ban.DungAsync();
        var tienDo = new List<TienDoQuanLySp>();
        // n: 1 = shop1 (429, hoãn), 2 = shop2 (429, shop trước cũng 429 ⇒ chờ 10'), 3 = thử lại shop2 (ok), 4 = shop3 ok, 5 = thử lại shop1 cuối lượt (ok).
        b.TraLoi = (n, token, rig) => n is 1 or 2 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, tienDo.Add));

        Assert.Null(kq.LyDoDung);
        Assert.All(kq.Shops, s => Assert.True(s.Ok));
        Assert.Equal(new[] { OrdersBridgeSession.ChoSauRateLimit, OrdersBridgeSession.ChoThuLai403 }, b.LanCho);
        Assert.Equal(new[] { "111", "222", "222", "333", "111" }, TokenCacLenh(b));
        Assert.Contains(tienDo, t => t.ShopSo == 2 && t.Text == "Shopee giới hạn tần suất — chờ đến 09:10 rồi chạy tiếp");
        Assert.Equal("Đồng bộ SP xong 3/3 shop", kq.CauTongKet(ViecQuanLySp.DongBo));
    }

    [Fact]
    public async Task RateLimit429_HaiShopKeNhauMaiBi429_ShopThuHaiSauChoVan429_HoanCuoiLuot_KhongDungLuot()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 4);
        // Hai shop mạn tính KỀ NHAU (s2, s3): s2 429 hoãn · s3 429 ⇒ chờ 10' · thử lại s3 vẫn 429 ⇒ HOÃN (không dừng) · s4 ok · cuối lượt thử lại s2, s3.
        b.TraLoi = (n, token, rig) => token is "1002" or "1003" ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Null(kq.LyDoDung);                         // lượt CHẠY HẾT
        Assert.Equal(4, kq.Shops.Count);
        Assert.Equal(new[] { OrdersBridgeSession.ChoSauRateLimit, OrdersBridgeSession.ChoThuLai403 }, b.LanCho);
        Assert.Equal(new[] { "1001", "1002", "1003", "1003", "1004", "1002", "1003" }, TokenCacLenh(b));
        Assert.Equal(2, kq.Shops.Count(x => !x.Ok));
        Assert.Contains("Shopee từ chối riêng 2 shop (429", kq.CauTongKet(ViecQuanLySp.DongBo));
    }

    [Fact]
    public async Task RateLimit429_BaShopLienTiep_DungCaLuotVoiCauBaShopLienTiep_KhongThuLaiCuoiLuot()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 5);
        // s1 429 hoãn · s2 429 ⇒ chờ 10', thử lại 429 ⇒ hoãn · s3 429 = shop thứ BA liên tiếp ⇒ dừng.
        b.TraLoi = (n, token, rig) => token is "1001" or "1002" or "1003" ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.NotNull(kq.LyDoDung);
        Assert.StartsWith(OrdersBridgeSession.TienToLyDoRateLimitLienTiep, kq.LyDoDung);
        Assert.Contains("ba shop liên tiếp (Shop 1, Shop 2, Shop 3)", kq.LyDoDung);
        Assert.Equal(3, kq.Shops.Count);                  // shop 4, 5 không được chạy
        Assert.Equal(new[] { OrdersBridgeSession.ChoSauRateLimit }, b.LanCho);   // một lần chờ 10'; dừng ⇒ không có chờ 3' / thử lại cuối lượt
        Assert.Equal(new[] { "1001", "1002", "1002", "1003" }, TokenCacLenh(b));
        var cau = kq.CauTongKet(ViecQuanLySp.DongBo);
        Assert.Contains("DỪNG SỚM", cau);
        Assert.DoesNotContain("Shopee từ chối riêng", cau);
    }

    [Fact]
    public async Task RateLimit429_Xen403_429_403_429_TrungTinh_429ThuHaiVanChoNguoi()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 3);
        // s1 429 (hoãn) · s2 403 (trung tính, KHÔNG đặt lại bộ đếm) · s3 429 ⇒ shop 429 liền trước (s1) còn tính ⇒ chờ 10' rồi thử lại s3 (ok).
        b.TraLoi = (n, token, rig) => token == "1001" && n == 1 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit")
            : token == "1002" && n == 2 ? GuiLoi(rig, token, "lỗi gọi Shopee: HTTP 403", "other")
            : token == "1003" && n == 3 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit")
            : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Null(kq.LyDoDung);
        Assert.Equal(OrdersBridgeSession.ChoSauRateLimit, b.LanCho[0]);   // chờ nguội trước khi thử lại s3
        Assert.Equal(new[] { OrdersBridgeSession.ChoSauRateLimit, OrdersBridgeSession.ChoThuLai403 }, b.LanCho);
        Assert.Equal(new[] { "1001", "1002", "1003", "1003", "1001", "1002" }, TokenCacLenh(b));
        Assert.All(kq.Shops, x => Assert.True(x.Ok));
    }

    [Fact]
    public async Task Forbidden403_BaShopLienTiep_KhongChoNguoi_KhongDung_CuoiLuotThuLaiTungShop()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 6);
        b.TraLoi = (n, token, rig) => token is "1002" or "1003" or "1004" && b.GoiSellerApp.Count(g => g.Contains($"\"token\":\"{token}\"")) == 1
            ? GuiLoi(rig, token, "lỗi gọi Shopee: HTTP 403 (chưa gửi gì lên Hub)", "other") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);   // 403 KHÔNG phải 429: không chờ 10', không dừng
        Assert.Equal(new[] { "1001", "1002", "1003", "1004", "1005", "1006", "1002", "1003", "1004" }, TokenCacLenh(b));
        Assert.All(kq.Shops, x => Assert.True(x.Ok));
    }

    [Fact]
    public async Task RateLimit429_CuoiLuot_403XenGiua_TrungTinh_HaiLan429CachNhauBoi403VanLaLien()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 6);
        // Hoãn s2 (429), s4 (403), s6 (429). Thử lại: s2 429 · s4 403 (trung tính) · s6 429 ⇒ hai lần 429 LIỀN (403 không chen) ⇒ đủ ba shop đã thử (s6 là lần cuối nên không còn gì để bỏ).
        b.TraLoi = (n, token, rig) => token is "1002" or "1006" ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit")
            : token == "1004" ? GuiLoi(rig, token, "HTTP 403", "other") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { "1001", "1002", "1003", "1004", "1005", "1006", "1002", "1004", "1006" }, TokenCacLenh(b));
    }

    [Fact]
    public async Task RateLimit429_CuoiLuot_Hai429LienDuoi403KhongChen_NgungThuShopConLai_403TrungTinhGiuBoDem()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 8);
        // Hoãn s2 (429), s4 (403), s6 (429), s8 (429). Thử lại: s2 429 (1) · s4 403 (trung tính, vẫn 1) · s6 429 (2) ⇒ ngừng, s8 không thử lại.
        b.TraLoi = (n, token, rig) => token is "1002" or "1006" or "1008" ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit")
            : token == "1004" ? GuiLoi(rig, token, "HTTP 403", "other") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { "1001", "1002", "1003", "1004", "1005", "1006", "1007", "1008", "1002", "1004", "1006" }, TokenCacLenh(b));
        Assert.Contains("không thử lại cuối lượt", kq.Shops[7].TomTat);
    }

    [Fact]
    public async Task Dung_TrongQuangChoCuoiLuot_LuotKetThucNgay_ShopHoanGiuLoiDau_KhongGuiLenhThuLai()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => n == 2 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);
        using var cts = new CancellationTokenSource();
        var bao = new List<KetQuaQuanLySpMotShop>();
        b.Phien.ChoNguoiQuanLySpChoTest = (d, ct) => { b.LanCho.Add(d); cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, cts.Token, khiXongShop: bao.Add)));

        Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);        // dừng đúng ở quãng chờ 3' cuối lượt
        Assert.Equal(new[] { "111", "222", "333" }, TokenCacLenh(b));              // KHÔNG có lệnh thử lại nào
        Assert.Equal(3, bao.Count);
        Assert.False(bao[1].Ok);
        Assert.DoesNotContain("thử lại:", bao[1].TomTat);                          // shop hoãn giữ nguyên lỗi lần đầu
        Assert.True(bao[1].LaHoanChuaThuLai);
    }

    [Fact]
    public async Task XoaSpDangBan_429LeMotShop_HoanCuoiLuot_ThuLaiXacMinhLaiVaMangShopId_ShopMoRaSaiThiKhongGuiLenh()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => token == "222" && b.GoiSellerApp.Count(g => g.Contains("\"token\":\"222\"")) == 1
            ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit")
            : rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteLive", tomTat = "✓ Đã xoá" } });
        var muc = new Dictionary<string, string> { ["shop.mot"] = "111", ["shop.hai"] = "222", ["shop.ba"] = "333" };

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaSpDangBan, Khoa, null, mucTieuXoaLive: muc));

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { "111", "222", "333", "222" }, TokenCacLenh(b));
        foreach (var g in b.GoiSellerApp)
        {
            var r = JsonDocument.Parse(g).RootElement;
            Assert.Equal("deleteLive", r.GetProperty("viec").GetString());
            Assert.Equal(r.GetProperty("token").GetString(), r.GetProperty("shopId").GetString());   // shopId ĐÃ XÁC MINH (= shop_id của yêu cầu)
        }
        Assert.True(b.SoLanDocShop >= 8);                 // xác minh chạy lại cả ở lần thử lại
        Assert.StartsWith("thử lại:", kq.Shops[1].TomTat);

        // Lần thử lại: bảng yêu cầu nhắm shop_id KHÁC shop mà tab mở ra ⇒ KHÔNG gửi lệnh xoá nào cho shop 222 ở lần thử lại.
        await using var b2 = await Ban.DungAsync();
        var lan = 0;
        b2.DocShop = rk => rk == "222" && lan++ >= 2 ? (999L, "Shop Lạ") : (long.Parse(rk), rk == "111" ? "Shop Một" : rk == "222" ? "Shop Hai" : "Shop Ba");
        b2.TraLoi = (n, token, rig) => token == "222" ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit")
            : rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteLive", tomTat = "✓ Đã xoá" } });
        var kq2 = await ChoAsync(b2.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaSpDangBan, Khoa, null, mucTieuXoaLive: muc));
        Assert.Equal(new[] { "111", "222", "333" }, TokenCacLenh(b2));
        Assert.Contains("sai shop", kq2.Shops[1].TomTat);
    }

    [Fact]
    public async Task RateLimit429_HetSoLanChoNguoi_MaVanLienTiep_DungCaLuot()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 6);
        // s1 429 (hoãn) · s2 429 → chờ #1, thử lại ok · s3 429 (hoãn; shop trước đã ok) · s4 429 → chờ #2, thử lại ok · s5 429 (hoãn) · s6 429 → hết lần chờ ⇒ dừng.
        b.TraLoi = (n, token, rig) => n is 1 or 2 or 4 or 5 or 7 or 8 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Equal(OrdersBridgeSession.SoLanChoRateLimitToiDa, b.LanCho.Count);
        Assert.All(b.LanCho, d => Assert.Equal(OrdersBridgeSession.ChoSauRateLimit, d));
        Assert.Equal(6, kq.Shops.Count);
        Assert.StartsWith(OrdersBridgeSession.TienToLyDoRateLimitLienTiep, kq.LyDoDung);
        Assert.Contains("đã chờ 2 lần", kq.LyDoDung);
        Assert.Equal(8, b.HanhDong.Count(a => a == "sellerApp"));
    }

    [Fact]
    public async Task RateLimit429_ShopThanhCongSauMotShop429_DatLaiBoDem_429KeTiepLaLeLai()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 5);
        // s1 429 · s2 ok (đặt lại) · s3 429 · s4 ok · s5 429: ba lần 429 cách nhau bởi shop xong ⇒ không lần nào chờ 10'; cuối lượt thử lại cả ba (thành công).
        b.TraLoi = (n, token, rig) => token is "1001" or "1003" or "1005" && b.GoiSellerApp.Count(g => g.Contains($"\"token\":\"{token}\"")) == 1 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);
        Assert.Equal(new[] { "1001", "1002", "1003", "1004", "1005", "1001", "1003", "1005" }, TokenCacLenh(b));
        Assert.All(kq.Shops, s => Assert.True(s.Ok));
    }

    [Fact]
    public async Task RateLimit429_CuoiLuot_HaiLanThuLaiLienTiepDeu429_NgungThuCacShopConLai_GhiLoiKhongDung()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 6);
        // s2, s4, s6 bị 429 riêng (shop trước xong) rồi hoãn; cuối lượt thử lại s2 (429), s4 (429) ⇒ ngừng, s6 không được thử lại.
        b.TraLoi = (n, token, rig) => token is "1002" or "1004" or "1006" ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Null(kq.LyDoDung);                         // lượt KHÔNG dừng sớm: chỉ thử lại cuối lượt bị cắt
        Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);   // không chờ nguội thêm giữa các lần thử lại
        Assert.Equal(new[] { "1001", "1002", "1003", "1004", "1005", "1006", "1002", "1004" }, TokenCacLenh(b));
        Assert.Equal(6, kq.Shops.Count);
        Assert.Equal(3, kq.Shops.Count(s => !s.Ok));
        Assert.StartsWith("thử lại:", kq.Shops[1].TomTat);
        Assert.StartsWith("thử lại:", kq.Shops[3].TomTat);
        Assert.DoesNotContain("thử lại:", kq.Shops[5].TomTat);
        Assert.Contains("không thử lại cuối lượt", kq.Shops[5].TomTat);
        Assert.Contains("Shopee từ chối riêng 3 shop (429", kq.CauTongKet(ViecQuanLySp.DongBo));
    }

    [Fact]
    public async Task RateLimit429_CuoiLuot_ThuLaiVan429NhungKhongLienTiep_ThuHetCacShop()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 6);
        // s2, s4, s6 hoãn. Thử lại: s2 429, s4 ok (đặt lại), s6 429 ⇒ chưa đủ hai lần LIỀN ⇒ thử đủ ba shop.
        var lanS2 = 0; var lanS6 = 0;
        b.TraLoi = (n, token, rig) => token switch
        {
            "1002" => GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit"),
            "1004" => ++lanS2 == 1 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n),
            "1006" => ++lanS6 >= 1 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n),
            _ => GuiOk(rig, token, n),
        };

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { "1001", "1002", "1003", "1004", "1005", "1006", "1002", "1004", "1006" }, TokenCacLenh(b));
        Assert.Equal(2, kq.Shops.Count(s => !s.Ok));
        Assert.True(kq.Shops[3].Ok);
    }

    [Fact]
    public async Task RateLimit429_HuyKhiDangChoNguoi_NemHuy_KhongThuLai()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit");
        using var cts = new CancellationTokenSource();
        b.Phien.ChoNguoiQuanLySpChoTest = (d, ct) => { b.LanCho.Add(d); cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, cts.Token)));

        Assert.Single(b.LanCho);                          // shop 1 hoãn, shop 2 (429 liên tiếp) mới chờ nguội — và bị huỷ ở đó
        Assert.Equal(2, b.HanhDong.Count(a => a == "sellerApp"));
    }

    [Fact]
    public async Task XoaNhap_429LeMotShop_HoanCuoiLuot_ThuLaiDiLaiDungRoutineXacMinhVaShopId()
    {
        await using var b = await Ban.DungAsync();
        // Xoá bản nháp (không hoàn tác): shop 222 bị 429 lần đầu ⇒ hoãn; lần thử lại cuối lượt PHẢI xác minh shop lại và gửi lệnh mang shopId như lần đầu.
        b.TraLoi = (n, token, rig) => token == "222" && b.GoiSellerApp.Count(g => g.Contains("\"token\":\"222\"")) == 1
            ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit")
            : rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "deleteDrafts", tomTat = "đã xoá" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { "111", "222", "333", "222" }, TokenCacLenh(b));
        // Mọi lệnh (kể cả lần thử lại) mang shopId ĐÃ XÁC MINH của đúng shop (= rowKey ở bàn test).
        foreach (var g in b.GoiSellerApp)
        {
            var r = JsonDocument.Parse(g).RootElement;
            Assert.Equal(r.GetProperty("token").GetString(), r.GetProperty("shopId").GetString());
            Assert.Equal("deleteDrafts", r.GetProperty("viec").GetString());
        }
        // Xác minh shop_info chạy cho CẢ bốn lượt mở (mỗi lượt ≥ 2 lần đọc để chắc).
        Assert.True(b.SoLanDocShop >= 8, $"readSyncShop chỉ chạy {b.SoLanDocShop} lần");
        Assert.True(kq.Shops[1].Ok);
        Assert.StartsWith("thử lại:", kq.Shops[1].TomTat);
    }

    [Fact]
    public async Task XoaNhap_429LeMotShop_ThuLaiCuoiLuot_ShopMoRaSai_KhongGuiLenhXoa()
    {
        await using var b = await Ban.DungAsync();
        var soLanMo222 = 0;
        // Lần thử lại cuối lượt, tab shop 222 lại mở ra shop KHÁC (shop_info lệch) ⇒ KHÔNG được gửi lệnh xoá.
        b.DocShop = rk => rk == "222" && soLanMo222 >= 2 ? (999L, "Shop Lạ") : (long.Parse(rk), rk == "111" ? "Shop Một" : rk == "222" ? "Shop Hai" : "Shop Ba");
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a == "openShopDetail") { b.RowKeyDangMo = g.GetProperty("shopId").GetString(); if (b.RowKeyDangMo == "222") { soLanMo222++; } return false; }
            if (a == "readSyncShop")
            {
                b.SoLanDocShop++;
                var r = b.DocShop(b.RowKeyDangMo!)!.Value;
                await b.Rig.GuiAsync(new { action = "pageData", kind = "productShop", token = g.GetProperty("token").GetString(), data = JsonSerializer.Serialize(new { ok = true, shopId = r.Id, shopName = r.Name }) });
                return true;
            }
            if (a == "gotoSellerCentre") { await b.Rig.GuiAsync(new { action = "atSellerCentre" }); return true; }
            if (a == "sellerAppStop") { return false; }
            if (a == "sellerApp")
            {
                b.GoiSellerApp.Add(g.GetRawText());
                var token = g.GetProperty("token").GetString()!;
                if (token == "222") { await GuiLoi(b.Rig, token, "Shopee trả HTTP 429", "rate-limit"); } else { await GuiOk(b.Rig, token, lan); }
                return true;
            }
            return false;
        };

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.XoaNhap, Khoa, null));

        Assert.Equal(new[] { "111", "222", "333" }, TokenCacLenh(b));   // lần thử lại KHÔNG gửi lệnh vì xác minh shop thất bại
        Assert.False(kq.Shops[1].Ok);
        Assert.Contains("sai shop", kq.Shops[1].TomTat);
    }

    [Fact]
    public async Task Forbidden403_KhongDungLuot_ThuLaiCuoiLuotSauBaPhut_KetQuaThuLaiThayKetQuaCu()
    {
        await using var b = await Ban.DungAsync();
        // n: 1 = shop1 (403), 2 = shop2 ok, 3 = shop3 ok, 4 = thử lại shop1 ok.
        b.TraLoi = (n, token, rig) => n == 1 ? GuiLoi(rig, token, "lỗi gọi Shopee: HTTP 403 (chưa gửi gì lên Hub)", "other") : GuiOk(rig, token, n);
        var tienDo = new List<TienDoQuanLySp>();

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, tienDo.Add));

        Assert.Null(kq.LyDoDung);
        Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);
        Assert.Equal(TimeSpan.FromMinutes(3), b.LanCho[0]);
        var tokens = b.GoiSellerApp.Select(g => JsonDocument.Parse(g).RootElement.GetProperty("token").GetString()).ToArray();
        Assert.Equal(new[] { "111", "222", "333", "111" }, tokens);   // shop 1 chạy lại Ở CUỐI, không chặn shop 2 / 3
        Assert.Equal(3, kq.Shops.Count);
        Assert.All(kq.Shops, s => Assert.True(s.Ok));
        Assert.Equal("shop.mot", kq.Shops[0].ShopLogin);
        Assert.StartsWith("thử lại:", kq.Shops[0].TomTat);
        Assert.Contains(tienDo, t => t.Text.Contains("403") && t.Text.Contains("3 phút"));
        Assert.Equal("Đồng bộ SP xong 3/3 shop", kq.CauTongKet(ViecQuanLySp.DongBo));
    }

    [Fact]
    public async Task Forbidden403_VanLoiSauThuLai_BaoLoiVaLietKeShopCanChayLai()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => n is 1 or 4 ? GuiLoi(rig, token, "Shopee chặn lệnh (403) — thử F5 tab Seller Centre rồi chạy lại", "other") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.Null(kq.LyDoDung);
        Assert.Equal(3, kq.Shops.Count);
        Assert.False(kq.Shops[0].Ok);
        Assert.Equal(4, b.HanhDong.Count(a => a == "sellerApp"));   // đúng MỘT lần thử lại
        Assert.Single(b.LanCho);
        var cau = kq.CauTongKet(ViecQuanLySp.DongBo);
        Assert.Contains("xong 2/3 shop", cau);
        Assert.Contains("lỗi 1: Shop Một (", cau);
    }

    [Fact]
    public async Task Forbidden403_ThuLaiCuoiLuotGap429_GhiLoiKhongDungLuot_KhongChoNguoiThem()
    {
        await using var b = await Ban.DungAsync();
        // shop1 403 ; shop2, shop3 ok ; thử lại shop1 gặp 429 ⇒ chỉ ghi lỗi (không chờ 10 phút, không dừng lượt).
        b.TraLoi = (n, token, rig) => n == 1 ? GuiLoi(rig, token, "HTTP 403", "other") : n == 4 ? GuiLoi(rig, token, "HTTP 429", "rate-limit") : GuiOk(rig, token, n);

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.Null(kq.LyDoDung);
        Assert.Single(b.LanCho);
        Assert.False(kq.Shops[0].Ok);
        Assert.StartsWith("thử lại:", kq.Shops[0].TomTat);
        Assert.Contains("429", kq.Shops[0].TomTat);
    }

    [Fact]
    public async Task NghiGiuaShop_MoiViec_DungChungHangSo60Den120Giay()
    {
        foreach (var viec in new[] { ViecQuanLySp.DongBo, ViecQuanLySp.Video, ViecQuanLySp.XoaNhap })
        {
            await using var b = await Ban.DungAsync();
            b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = viec.TenLenh(), tomTat = "xong" } });
            await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), viec, Khoa, null));
            Assert.Equal(2, b.Phien.LanNghiGiuaShopQuanLySp.Count);
            Assert.All(b.Phien.LanNghiGiuaShopQuanLySp, d => Assert.InRange(d, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120)));
            Assert.Equal((TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120)), OrdersBridgeSession.KhoangNghiGiuaShop(viec));
        }
        Assert.Equal(TimeSpan.FromMinutes(1), OrdersBridgeSession.NghiQuanLySpToiThieu);
        Assert.Equal(TimeSpan.FromMinutes(2), OrdersBridgeSession.NghiQuanLySpToiDa);
    }

    [Theory]
    // loai, số shop 429 liền trước, số lần đã chờ nguội, đã thử lại sau chờ → hành động
    [InlineData("rate-limit", 0, 0, false, "ThuLaiCuoiLuot")]      // 429 ở shop đầu / sau shop xong: Shopee từ chối RIÊNG shop này ⇒ hoãn
    [InlineData("rate-limit", 0, 2, false, "ThuLaiCuoiLuot")]      // đã hết lần chờ nhưng 429 lẻ vẫn chỉ hoãn
    [InlineData("rate-limit", 1, 0, false, "ChoRoiThuLai")]        // shop trước cũng 429 ⇒ giới hạn thật ⇒ chờ nguội
    [InlineData("rate-limit", 1, 1, false, "ChoRoiThuLai")]
    [InlineData("rate-limit", 1, 2, false, "DungCaLuot")]          // hết lần chờ mà vẫn hai shop liên tiếp ⇒ dừng
    [InlineData("rate-limit", 1, 0, true, "ThuLaiCuoiLuot")]       // thử lại sau chờ vẫn 429 ⇒ HOÃN (không dừng)
    [InlineData("rate-limit", 0, 0, true, "ThuLaiCuoiLuot")]
    [InlineData("rate-limit", 2, 0, false, "DungCaLuot")]          // shop thứ BA liên tiếp ⇒ dừng (không chờ nguội thêm)
    [InlineData("rate-limit", 3, 1, false, "DungCaLuot")]
    [InlineData("forbidden", 0, 0, false, "ThuLaiCuoiLuot")]
    [InlineData("forbidden", 2, 0, false, "ThuLaiCuoiLuot")]
    [InlineData("login", 0, 0, false, "DungCaLuot")]
    [InlineData("other", 0, 0, false, "DiTiep")]
    [InlineData("other", 1, 0, false, "DiTiep")]
    [InlineData(null, 0, 0, false, "DiTiep")]
    public void QuyetDinhSauLoaiLoi_MaTran(string? loai, int truoc, int daCho, bool daThuLai, string mong)
        => Assert.Equal(mong, OrdersBridgeSession.QuyetDinhSauLoaiLoi(loai, truoc, daCho, daThuLai).ToString());

    [Theory]
    // loai, bộ đếm trước → bộ đếm sau (429 +1; 403 trung tính; còn lại 0)
    [InlineData("rate-limit", 0, 1)]
    [InlineData("rate-limit", 2, 3)]
    [InlineData("forbidden", 0, 0)]
    [InlineData("forbidden", 1, 1)]
    [InlineData("forbidden", 2, 2)]
    [InlineData("other", 2, 0)]
    [InlineData(null, 1, 0)]
    public void CapNhatBoDem429_403TrungTinh(string? loai, int truoc, int sau)
        => Assert.Equal(sau, OrdersBridgeSession.CapNhatBoDem429(loai, truoc));

    [Theory]
    // loai, số lần 429 liền (kể cả lần vừa xong) → hành động sau MỘT lần thử lại cuối lượt
    [InlineData("rate-limit", 1, "DiTiep")]
    [InlineData("rate-limit", 2, "DungThuLaiCacShopConLai")]
    [InlineData("rate-limit", 3, "DungThuLaiCacShopConLai")]
    [InlineData("forbidden", 0, "DiTiep")]
    [InlineData("other", 0, "DiTiep")]
    [InlineData(null, 0, "DiTiep")]
    [InlineData("login", 0, "DungCaLuot")]
    [InlineData("hub", 1, "DungCaLuot")]
    public void QuyetDinhSauThuLaiCuoiLuot_MaTran(string? loai, int lien, string mong)
        => Assert.Equal(mong, OrdersBridgeSession.QuyetDinhSauThuLaiCuoiLuot(loai, lien).ToString());

    /// <summary>Bộ đếm "429 liên tiếp" mô phỏng đúng vòng: 429 ⇒ +1, mọi kết cục khác ⇒ 0; hành động theo <see cref="OrdersBridgeSession.QuyetDinhSauLoaiLoi"/>.</summary>
    [Fact]
    public void QuyetDinhSauLoaiLoi_ChuoiShop_BoDemDatLaiKhiShopKhong429()
    {
        // 429, other (đặt lại), 429, 403 (trung tính), 429 ⇒ chờ nguội, rồi 429 liền ⇒ ba shop ⇒ dừng.
        var chuoi = new[] { "rate-limit", "other", "rate-limit", "forbidden", "rate-limit", "rate-limit" };
        var mong = new[] { "ThuLaiCuoiLuot", "DiTiep", "ThuLaiCuoiLuot", "ThuLaiCuoiLuot", "ChoRoiThuLai", "DungCaLuot" };
        var dem = 0;
        for (var i = 0; i < chuoi.Length; i++)
        {
            Assert.Equal(mong[i], OrdersBridgeSession.QuyetDinhSauLoaiLoi(chuoi[i], dem, 0, false).ToString());
            dem = OrdersBridgeSession.CapNhatBoDem429(chuoi[i], dem);
        }
    }

    [Fact]
    public void CauTongKet_429LeShop_NoiRoShopeeTuChoiRieng_Con429LienTiepThiLyDoDungNoi()
    {
        var shops = new List<KetQuaQuanLySpMotShop> { new("a", "Shop A", true, "xong"), new("v", "Vtinho Store", false, "thử lại: HTTP 429", "rate-limit") };
        var le = new KetQuaQuanLySp(shops, 2, false, null, null).CauTongKet(ViecQuanLySp.DongBo);
        Assert.Contains("Shopee từ chối riêng 1 shop (429, không phải giới hạn chung): Vtinho Store", le);
        var dung = new KetQuaQuanLySp(shops, 3, false, OrdersBridgeSession.LyDoDungRateLimitLienTiep(new[] { "A", "B" }, 0), null).CauTongKet(ViecQuanLySp.DongBo);
        Assert.DoesNotContain("Shopee từ chối riêng", dung);
        Assert.Contains("DỪNG SỚM: Shopee giới hạn tần suất (429) ở hai shop liên tiếp (A, B)", dung);
    }

    [Theory]
    [InlineData("other", "lỗi gọi Shopee: HTTP 403 (chưa gửi gì lên Hub)", "forbidden")]
    [InlineData(null, "Shopee chặn lệnh (403) — thử F5 tab Seller Centre rồi chạy lại", "forbidden")]
    [InlineData("other", "Hub trả HTTP 403", "other")]
    [InlineData("other", "app Shopee Upload từ chối (HTTP 403)", "other")]
    [InlineData("rate-limit", "HTTP 403 và 429", "rate-limit")]
    [InlineData("other", "lỗi lạ 14030", "other")]
    [InlineData("other", "lỗi gọi Shopee: HTTP 403 [lệnh: /api/v3/mpsku/list/v2/get_draft_product_list] (chưa gửi gì lên Hub)", "forbidden")]
    [InlineData("rate-limit", "lỗi gọi Shopee: Shopee đang giới hạn tần suất (HTTP 429) — chờ vài phút [lệnh: /api/v3/mpsku/list/v2/get_draft_product_list] (chưa gửi gì lên Hub)", "rate-limit")]
    [InlineData("other", "Hub trả HTTP 403 [lệnh: /api/x]", "other")]
    public void PhanLoaiTheoTomTat_403_LaForbidden_ChiKhiLoiCuaShopee(string? loai, string tomTat, string mong)
        => Assert.Equal(mong, OrdersBridgeSession.PhanLoaiTheoTomTat(loai, tomTat));

    [Fact]
    public void CauTongKet_NhieuHonBaShopLoi_LietKeDuTenDeChayLai()
    {
        var shops = Enumerable.Range(1, 5).Select(i => new KetQuaQuanLySpMotShop($"s{i}", $"Shop {i}", false, "HTTP 403")).ToList();
        var cau = new KetQuaQuanLySp(shops, 6, false, null, null).CauTongKet(ViecQuanLySp.DongBo);
        Assert.Contains("Cần chạy lại: Shop 1, Shop 2, Shop 3, Shop 4, Shop 5", cau);
    }

    [Fact]
    public void DocKetQua_Http403_ThanhLoaiForbidden_VaCauChoRateLimitCoGio()
    {
        OrdersBridgeSession.DocKetQuaQuanLySpMotShop("""{"ok":false,"tomTat":"lỗi gọi Shopee: HTTP 403 (chưa gửi gì lên Hub)","loai":"other"}""", "a", "A", out var loai);
        Assert.Equal("forbidden", loai);
        Assert.Null(OrdersBridgeSession.LyDoDungTheoLoai("forbidden", "S", "x"));
        Assert.Equal("Shopee giới hạn tần suất — chờ đến 09:10 rồi chạy tiếp", OrdersBridgeSession.CauChoRateLimit(new DateTime(2026, 12, 10, 9, 10, 0)));
        Assert.Equal(TimeSpan.FromMinutes(10), OrdersBridgeSession.ChoSauRateLimit);
        Assert.Equal(2, OrdersBridgeSession.SoLanChoRateLimitToiDa);
    }

    [Fact]
    public async Task ExtensionKhongNhanLenh_OShopDau_DungCaLuotVoiCauPublishLaiSuite()
    {
        // Bản extension cũ không biết lệnh sellerApp ⇒ im lặng (không gói NHẬN, không kết quả): shop đầu hết hạn nhận lệnh ⇒ dừng CẢ lượt, không chờ 10–15 phút mỗi shop.
        var cu = OrdersBridgeSession.HanNhanLenhQuanLySp;
        OrdersBridgeSession.HanNhanLenhQuanLySp = TimeSpan.FromMilliseconds(400);
        try
        {
            await using var b = await Ban.DungAsync();
            b.TraLoi = (n, token, rig) => Task.CompletedTask;
            var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));
            Assert.Single(kq.Shops);
            Assert.False(kq.Shops[0].Ok);
            Assert.Equal(OrdersBridgeSession.LyDoDungNoExt, kq.LyDoDung);
            Assert.Contains("publish-suite.cmd", kq.CauTongKet(ViecQuanLySp.DongBo));
            Assert.Equal(1, b.HanhDong.Count(a => a == "openShopDetail"));
            Assert.Equal(0, b.SoLanNghi);
        }
        finally { OrdersBridgeSession.HanNhanLenhQuanLySp = cu; }
    }

    [Fact]
    public async Task ExtensionCoBaoNhan_ThiKhongBiCoiLaKhongNhanLenh()
    {
        var cu = OrdersBridgeSession.HanNhanLenhQuanLySp;
        OrdersBridgeSession.HanNhanLenhQuanLySp = TimeSpan.FromMilliseconds(300);
        try
        {
            await using var b = await Ban.DungAsync();
            b.TraLoi = async (n, token, rig) =>
            {
                await rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token, data = new { text = "Extension đã nhận lệnh", nhan = true } });
                await Task.Delay(700);   // lâu hơn hạn nhận lệnh: đã NHẬN rồi thì chỉ hạn im lặng mới tính
                await rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "sync", tomTat = "xong" } });
            };
            var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));
            Assert.Null(kq.LyDoDung);
            Assert.Equal(3, kq.Shops.Count);
            Assert.All(kq.Shops, x => Assert.True(x.Ok));
        }
        finally { OrdersBridgeSession.HanNhanLenhQuanLySp = cu; }
    }

    [Fact]
    public async Task GoiKetQuaLacLuot_KhongLamMoiMocHoatDong_ShopHienTaiVanHetHanIm()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var tcs = rig.Channel.ArmSellerApp("111");
        var chay = rig.Channel.AwaitSellerAppAsync(tcs, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(10), CancellationToken.None);
        var dungBan = false;
        _ = Task.Run(async () =>
        {
            // Gói KẾT QUẢ của token lạ dồn dập: trước đây mỗi gói làm mới mốc ⇒ shop hiện tại không bao giờ hết hạn im lặng.
            for (var i = 0; i < 40 && !dungBan; i++) { await Task.Delay(80); try { await rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = "999", data = new { ok = true, viec = "sync", tomTat = "lạc" } }); } catch { return; } }
        });
        var bd = DateTime.UtcNow;
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => ChoAsync(chay));
        dungBan = true;
        Assert.Contains("im lặng", ex.Message);
        Assert.True(DateTime.UtcNow - bd < TimeSpan.FromSeconds(3), "hết hạn im lặng phải xảy ra sớm dù có gói lạc dồn dập");
        Assert.False(rig.Channel.SellerAppDaNhanLenh);
    }

    [Fact]
    public async Task LoiThuong_GhiShopLoi_SangShopKe()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => n == 2
            ? rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = false, viec = "sync", tomTat = "Product Man không phản hồi", loai = "other" } })
            : rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "sync", tomTat = "xong" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.Equal(3, kq.Shops.Count);
        Assert.Equal(new[] { true, false, true }, kq.Shops.Select(s => s.Ok).ToArray());
        Assert.Null(kq.LyDoDung);
        Assert.Equal(3, b.HanhDong.Count(a => a == "sellerApp"));
        Assert.Equal("Đồng bộ SP xong 2/3 shop, lỗi 1: Shop Hai (Product Man không phản hồi)", kq.CauTongKet(ViecQuanLySp.DongBo));
    }

    [Fact]
    public async Task Captcha_GiuaChang_DungCaLuot()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "captcha" });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.True(kq.Captcha);
        Assert.Single(kq.Shops);
        Assert.Contains("captcha", kq.LyDoDung, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, b.HanhDong.Count(a => a == "openShopDetail"));
    }

    [Fact]
    public async Task LoaiCaptchaTrongGoiKetQua_DungCaLuot()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = false, viec = "sync", tomTat = "trang xác minh", loai = "captcha" } });

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.Single(kq.Shops);
        Assert.Contains("captcha", kq.LyDoDung, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GoiLacLuot_TokenShopTruoc_BiBo_KhongGanKetQuaChoShopDangChay()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = async (n, token, rig) =>
        {
            // Gói muộn của một shop KHÁC (token lạ) tới trước gói thật: phải bị bỏ.
            await rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = "999", data = new { ok = false, viec = "sync", tomTat = "GÓI LẠC", loai = "no-app" } });
            await rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = "sync", tomTat = "thật" } });
        };

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.All(kq.Shops, s => { Assert.True(s.Ok); Assert.Equal("thật", s.TomTat); });
        Assert.Equal(3, kq.Shops.Count);
        Assert.Null(kq.LyDoDung);
    }

    // ═════════════ 3. Huỷ ═════════════

    [Fact]
    public async Task Huy_GiuaChungCho_GuiSellerAppStop_VaNemOperationCanceled()
    {
        await using var b = await Ban.DungAsync();
        b.TraLoi = (n, token, rig) => Task.CompletedTask;                    // extension "đang chạy", không bao giờ trả
        using var cts = new CancellationTokenSource();

        var chay = b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.Video, Khoa, null, cts.Token);
        var dl = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < dl && b.GoiSellerApp.Count == 0) { await Task.Delay(20); }
        Assert.Single(b.GoiSellerApp);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChoAsync(chay));
        dl = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < dl && !b.HanhDong.Contains("sellerAppStop")) { await Task.Delay(20); }
        Assert.Contains("sellerAppStop", b.HanhDong);
        // Huỷ: KHÔNG nhả debugger / không đi tiếp shop sau (cửa sổ do tầng App đóng).
        Assert.DoesNotContain("detachDebugger", b.HanhDong);
        Assert.Equal(1, b.HanhDong.Count(a => a == "openShopDetail"));
    }

    // ═════════ 4. Hạn IM LẶNG làm mới bởi tiến độ (chặng chờ của kênh) ═════════

    [Fact]
    public async Task HanIm_TienDoLamMoi_KhongHetHan_ConImLangThiNemTimeout()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var nhan = new List<string>();
        rig.Channel.SellerAppTienDo = nhan.Add;
        var tcs = rig.Channel.ArmSellerApp("111");

        // Tiến độ đều 150ms trong ~900ms, hạn im lặng 400ms, trần 5s ⇒ KHÔNG hết hạn; rồi gói kết quả.
        var chay = rig.Channel.AwaitSellerAppAsync(tcs, TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(5), CancellationToken.None);
        for (var i = 0; i < 6; i++)
        {
            await Task.Delay(150);
            await rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token = "111", data = new { text = "bước " + i } });
        }
        await rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = "111", data = new { ok = true, viec = "sync", tomTat = "xong" } });
        var json = await ChoAsync(chay);
        Assert.Contains("\"xong\"", json);
        Assert.Equal(6, nhan.Count);
        Assert.Equal("bước 0", nhan[0]);

        // Gói tiến độ của token LẠ không làm mới hạn và không tới người nhận.
        var tcs2 = rig.Channel.ArmSellerApp("222");
        var truoc = nhan.Count;
        var chay2 = rig.Channel.AwaitSellerAppAsync(tcs2, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5), CancellationToken.None);
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 8; i++) { await Task.Delay(100); await rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token = "999", data = new { text = "lạc" } }); }
        });
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => ChoAsync(chay2));
        Assert.Contains("im lặng", ex.Message);
        Assert.Equal(truoc, nhan.Count);
    }

    [Fact]
    public async Task TranTong_NemTimeout_DuTienDoVanNhay()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var tcs = rig.Channel.ArmSellerApp("111");
        var chay = rig.Channel.AwaitSellerAppAsync(tcs, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(700), CancellationToken.None);
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 20; i++) { await Task.Delay(80); try { await rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token = "111", data = new { text = "x" } }); } catch { return; } }
        });
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => ChoAsync(chay));
        Assert.Contains("trần", ex.Message);
    }

    [Fact]
    public void ChoChang_HanQuanLySp_DungSoDaChot()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), OrdersBridgeChannel.ChoChang.SellerAppImDongBo);
        Assert.Equal(TimeSpan.FromMinutes(15), OrdersBridgeChannel.ChoChang.SellerAppImVideo);
        Assert.Equal(TimeSpan.FromMinutes(45), OrdersBridgeChannel.ChoChang.SellerAppTranDongBo);
        Assert.Equal(TimeSpan.FromHours(24), OrdersBridgeChannel.ChoChang.SellerAppTranVideo);
    }

    // ═════════════ 5. Hàm thuần ═════════════

    [Fact]
    public void DocKetQuaMotShop_CacCa()
    {
        var ok = OrdersBridgeSession.DocKetQuaQuanLySpMotShop("""{"ok":true,"viec":"sync","tomTat":"xong 12 SP"}""", "a", "A", out var loai);
        Assert.True(ok.Ok); Assert.Equal("xong 12 SP", ok.TomTat); Assert.Null(loai);

        var hong = OrdersBridgeSession.DocKetQuaQuanLySpMotShop("""{"ok":false,"tomTat":"429","loai":"rate-limit"}""", "a", "A", out loai);
        Assert.False(hong.Ok); Assert.Equal("rate-limit", loai);

        foreach (var j in new string?[] { null, "", "  ", "{ hỏng" })
        {
            var r = OrdersBridgeSession.DocKetQuaQuanLySpMotShop(j, "a", "A", out loai);
            Assert.False(r.Ok);
            Assert.Null(loai);
            Assert.False(string.IsNullOrWhiteSpace(r.TomTat));
        }
    }

    [Fact]
    public void DocKetQua_CanhBao_OkKemGhiChu_LaLuotXongCoCanhBao_KhongPhaiLoi_CuThiNhuTruoc()
    {
        var kh = OrdersBridgeSession.DocKetQuaQuanLySpMotShop("""{"ok":true,"viec":"deleteLive","tomTat":"đã xoá 1/2 — 1 SP không xoá được","canhBao":"sp-bi-khoa"}""", "a", "A", out var loai);
        Assert.True(kh.Ok); Assert.True(kh.CanhBao); Assert.Null(loai); Assert.Equal("đã xoá 1/2 — 1 SP không xoá được", kh.TomTat);
        // extension cũ (không có canhBao) và canhBao rỗng / sai kiểu ⇒ như trước
        foreach (var j in new[] { """{"ok":true,"tomTat":"x"}""", """{"ok":true,"tomTat":"x","canhBao":""}""", """{"ok":true,"tomTat":"x","canhBao":true}""" })
        {
            Assert.False(OrdersBridgeSession.DocKetQuaQuanLySpMotShop(j, "a", "A", out _).CanhBao);
        }
        // canhBao chỉ đi kèm ok:true — lượt lỗi vẫn là lỗi
        var loi = OrdersBridgeSession.DocKetQuaQuanLySpMotShop("""{"ok":false,"tomTat":"HTTP 500","canhBao":"sp-bi-khoa"}""", "a", "A", out _);
        Assert.False(loi.Ok); Assert.False(loi.CanhBao);
    }

    [Fact]
    public void LyDoDungTheoLoai_NamLoaiDungCaLuot_CauNoiDungNguyenNhan()
    {
        var hub = OrdersBridgeSession.LyDoDungTheoLoai("hub", "S", "Hub từ chối token (HTTP 401)");
        Assert.Contains("Hub", hub);
        Assert.Contains("token", hub);
        Assert.DoesNotContain("app Shopee Upload", hub);
        Assert.DoesNotContain("429", hub);
        Assert.Equal("extension Product Man không phản hồi — publish lại Suite (publish-suite.cmd) rồi thử lại", OrdersBridgeSession.LyDoDungTheoLoai("no-ext", "S", "x"));
        Assert.DoesNotContain("Hub", OrdersBridgeSession.LyDoDungTheoLoai("rate-limit", "S", "x"));
    }

    [Fact]
    public void LyDoDungTheoLoai_ChiBaLoaiDungCaLuot()
    {
        Assert.NotNull(OrdersBridgeSession.LyDoDungTheoLoai("login", "S", "x"));
        Assert.Contains("Product Man chưa sẵn sàng", OrdersBridgeSession.LyDoDungTheoLoai("no-app", "S", "x"));
        Assert.NotNull(OrdersBridgeSession.LyDoDungTheoLoai("rate-limit", "S", "x"));
        Assert.Null(OrdersBridgeSession.LyDoDungTheoLoai("other", "S", "x"));
        Assert.Null(OrdersBridgeSession.LyDoDungTheoLoai(null, "S", "x"));
    }

    [Fact]
    public void CauTongKet_KhongChayDuocShopNao_NoiLoi()
    {
        var kq = new KetQuaQuanLySp(Array.Empty<KetQuaQuanLySpMotShop>(), 0, false, null, "Không đọc được shop nào.");
        Assert.Equal("Đồng bộ SP: không chạy được — Không đọc được shop nào.", kq.CauTongKet(ViecQuanLySp.DongBo));
    }

    [Fact]
    public async Task TaiKhoanVaoThang_ChanSom_KhongPhongTrinhDuyet()
    {
        await using var b = await Ban.DungAsync();
        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(
            new OrdersLoginParams("tk.a", "", null, null, KieuDangNhap.VaoThang, null), ViecQuanLySp.DongBo, Khoa, null));
        Assert.NotNull(kq.Loi);
        Assert.Empty(b.HanhDong);
    }

    // ═════════════ 6. app-config.json: khoá chỉ ở làn Xem ═════════════

    private static string DungNguon(string goc)
    {
        var d = Path.Combine(goc, "pm");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "manifest.json"), """{"host_permissions":["https://api.example.com/*"]}""");
        return d;
    }

    [Fact]
    public void DungNoiDungCauHinh_CoKhoa_ChiKhiDeleteCheck_VaKhoaHopLe_ConLaiByteYHeCu()
    {
        Assert.Equal("""{"source":"orders-app","quietAuto":true,"deleteCheck":true,"appDriveKey":"0123456789abcdef0123456789abcdef","url":"https://api.example.com","token":"tok-app"}""",
            ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "tok-app", true, Khoa));
        Assert.Equal("""{"source":"orders-app","quietAuto":true,"deleteCheck":true,"appDriveKey":"0123456789abcdef0123456789abcdef"}""",
            ProductManExtension.DungNoiDungCauHinh(null, null, true, Khoa));
        // Không deleteCheck (làn Chính) hoặc khoá sai dạng ⇒ KHÔNG ghi khoá (byte y hệt bản cũ).
        Assert.Equal(ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "t", false), ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "t", false, Khoa));
        foreach (var xau in new string?[] { null, "", "abc", "ZZZZZZZZZZZZZZZZZZZZ", "0123456789ABCDEF0123456789ABCDEF", new string('a', 129) })
        {
            Assert.Equal(ProductManExtension.DungNoiDungCauHinh(null, null, true), ProductManExtension.DungNoiDungCauHinh(null, null, true, xau));
        }
        // M-a: cờ deleteDrafts CHỈ khi deleteCheck + khoá hợp lệ + được xin; mặc định / mọi việc khác ⇒ byte y hệt bản không cờ.
        Assert.Equal("""{"source":"orders-app","quietAuto":true,"deleteCheck":true,"appDriveKey":"0123456789abcdef0123456789abcdef","deleteDrafts":true,"url":"https://api.example.com","token":"tok-app"}""",
            ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "tok-app", true, Khoa, deleteDrafts: true));
        Assert.Equal("""{"source":"orders-app","quietAuto":true,"deleteCheck":true,"appDriveKey":"0123456789abcdef0123456789abcdef","deleteDrafts":true}""",
            ProductManExtension.DungNoiDungCauHinh(null, null, true, Khoa, deleteDrafts: true));
        Assert.Equal(ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "t", true, Khoa), ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "t", true, Khoa, deleteDrafts: false));
        Assert.DoesNotContain("deleteDrafts", ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "t", false, Khoa, deleteDrafts: true));   // không deleteCheck (làn Chính)
        Assert.DoesNotContain("deleteDrafts", ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "t", true, null, deleteDrafts: true));     // không khoá
        Assert.True(ProductManExtension.KhoaDieuKhienHopLe(ProductManExtension.SinhKhoaDieuKhien()));
        Assert.NotEqual(ProductManExtension.SinhKhoaDieuKhien(), ProductManExtension.SinhKhoaDieuKhien());
    }

    [Fact]
    public void ChuanBiExtension_LanXem_GhiKhoa_LanChinh_KhongBaoGio()
    {
        var goc = Path.Combine(Path.GetTempPath(), "xlds_qlsp_cfg_" + Guid.NewGuid().ToString("N"));
        try
        {
            var orders = Path.Combine(goc, "o");
            Directory.CreateDirectory(orders);
            File.WriteAllText(Path.Combine(orders, "manifest.json"), "{}");
            File.WriteAllText(Path.Combine(orders, "content.js"), "const DEFAULT_PORT = 47821;");
            File.WriteAllText(Path.Combine(orders, "core.js"), "const DEFAULT_PORT = 47821;");
            var pm = DungNguon(goc);
            var hub = new HubExtensionConfig("https://api.example.com", "tok-app");

            var xem = OrdersBridgeLauncher.ChuanBiExtension(orders, true, hub, null, pm, goc, LanCauNoi.Xem, Khoa);
            var chinh = OrdersBridgeLauncher.ChuanBiExtension(orders, true, hub, null, pm, goc, LanCauNoi.Chinh, Khoa);   // dù ai truyền khoá, làn Chính không ghi

            var fileXem = File.ReadAllText(Path.Combine(xem[1], ProductManExtension.TenFileCauHinh));
            var fileChinh = File.ReadAllText(Path.Combine(chinh[1], ProductManExtension.TenFileCauHinh));
            Assert.Contains($"\"appDriveKey\":\"{Khoa}\"", fileXem);
            Assert.DoesNotContain("appDriveKey", fileChinh);

            // M-a: cờ xoá CHỈ khi launcher được xin (lượt Xoá bản nháp) VÀ làn Xem; Mở list shop / việc khác (không xin) ⇒ không cờ; làn Chính ⇒ không bao giờ.
            var xemXoa = OrdersBridgeLauncher.ChuanBiExtension(orders, true, hub, null, pm, goc, LanCauNoi.Xem, Khoa, deleteDrafts: true);
            Assert.Contains("\"deleteDrafts\":true", File.ReadAllText(Path.Combine(xemXoa[1], ProductManExtension.TenFileCauHinh)));
            Assert.DoesNotContain("deleteDrafts", fileXem);
            var chinhXoa = OrdersBridgeLauncher.ChuanBiExtension(orders, true, hub, null, pm, goc, LanCauNoi.Chinh, Khoa, deleteDrafts: true);
            Assert.DoesNotContain("deleteDrafts", File.ReadAllText(Path.Combine(chinhXoa[1], ProductManExtension.TenFileCauHinh)));

            var khongKhoa = OrdersBridgeLauncher.ChuanBiExtension(orders, true, hub, null, pm, goc, LanCauNoi.Xem, null);
            Assert.DoesNotContain("appDriveKey", File.ReadAllText(Path.Combine(khongKhoa[1], ProductManExtension.TenFileCauHinh)));
        }
        finally { try { Directory.Delete(goc, true); } catch { } }
    }

    // ═════════════ sp_shop_id: chỉ ghi khi shop_info đọc CHẮC (callback khiXacMinhShop) ═════════════

    [Theory]
    [InlineData(ViecQuanLySp.DongBo)]
    [InlineData(ViecQuanLySp.Video)]
    [InlineData(ViecQuanLySp.XoaNhap)]
    public async Task SpShopId_MoiViec_CallbackNhanShopIdDocTuShopInfo_ChiKhiXacMinhChac(ViecQuanLySp viec)
    {
        await using var b = await Ban.DungAsync();
        // rowKey picker KHÔNG phải shop_id; "222" mở ra shop có TÊN LỆCH ⇒ không chắc ⇒ không được ghi.
        b.DocShop = rk => rk switch { "111" => (5551L, "Shop Một"), "222" => (5552L, "Shop Khác Hẳn"), _ => (5553L, "Shop Ba") };
        b.TraLoi = (n, token, rig) => rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token, data = new { ok = true, viec = viec.TenLenh(), tomTat = "ok" } });
        var ghi = new List<(string Login, string Id, string? Ten)>();

        await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), viec, Khoa, null, default, null, (dong, id, ten) => ghi.Add((dong.LoginName, id, ten))));

        Assert.Equal(new[] { ("shop.mot", "5551", (string?)"Shop Một"), ("shop.ba", "5553", "Shop Ba") }, ghi.ToArray());
    }

    [Fact]
    public async Task SpShopId_KhongDocDuocShopInfo_KhongGhi_NhungDongBoVanChayMoiShop()
    {
        await using var b = await Ban.DungAsync();
        b.DocShop = rk => null;
        var ghi = 0;

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, default, null, (_, _, _) => ghi++));

        Assert.Equal(0, ghi);
        Assert.Equal(3, b.GoiSellerApp.Count);       // việc vẫn chạy đủ 3 shop
        Assert.Equal(3, kq.Shops.Count);
    }

    [Fact]
    public async Task SpShopId_KhongTruyenCallback_KhongDocShopInfoThem_HanhViCu()
    {
        await using var b = await Ban.DungAsync();

        await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));

        Assert.Equal(0, b.SoLanDocShop);
    }

    [Fact]
    public async Task SpShopId_CallbackNem_KhongPhaVong()
    {
        await using var b = await Ban.DungAsync();

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, default, null, (_, _, _) => throw new InvalidOperationException("hỏng")));

        Assert.Equal(3, kq.Shops.Count);
        Assert.All(kq.Shops, x => Assert.True(x.Ok));
    }

    // ═════════════ 7. Chạy tiếp theo vòng: tham số chonShop (plans/2026-12-11-tu-dong-chay-tiep-theo-vong.md) ═════════════

    [Fact]
    public async Task ChonShop_LocDung_GiuThuTu_TongShopVaTienDoTheoDanhSachDaChon()
    {
        await using var b = await Ban.DungAsync();
        var tienDo = new List<TienDoQuanLySp>();
        var bao = new List<KetQuaQuanLySpMotShop>();
        IReadOnlyList<ShopListItem>? nhanDuoc = null;

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, tienDo.Add, default, bao.Add, chonShop: shops =>
        {
            nhanDuoc = shops;
            return shops.Skip(1).ToList();                 // bỏ shop.mot (đã xong ở lượt trước)
        }));

        Assert.Equal(new[] { "shop.mot", "shop.hai", "shop.ba" }, nhanDuoc!.Select(s => s.LoginName).ToArray());   // callback nhận ĐỦ danh sách đọc được, đúng thứ tự picker
        Assert.Null(kq.Loi);
        Assert.Null(kq.LyDoDung);
        Assert.Equal(2, kq.TongShop);
        Assert.Equal(new[] { "shop.hai", "shop.ba" }, kq.Shops.Select(s => s.ShopLogin).ToArray());
        Assert.Equal(new[] { "222", "333" }, TokenCacLenh(b));                     // shop.mot KHÔNG được mở
        Assert.Equal(2, b.HanhDong.Count(a => a == "openShopDetail"));
        Assert.Equal(1, b.SoLanNghi);                                               // nghỉ giữa HAI shop, không nghỉ cho shop đã bỏ
        Assert.Contains(tienDo, t => t.ShopSo == 1 && t.TongShop == 2 && t.ShopName == "Shop Hai");
        Assert.Contains(tienDo, t => t.ShopSo == 2 && t.TongShop == 2 && t.ShopName == "Shop Ba");
        Assert.DoesNotContain(tienDo, t => t.TongShop == 3);
        Assert.Equal(new[] { "shop.hai", "shop.ba" }, bao.Select(s => s.ShopLogin).ToArray());
        Assert.Equal("Đồng bộ SP xong 2/2 shop", kq.CauTongKet(ViecQuanLySp.DongBo));
    }

    [Fact]
    public async Task ChonShop_TraRong_LoiRoRang_KhongMoShopNao()
    {
        await using var b = await Ban.DungAsync();

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, chonShop: _ => new List<ShopListItem>()));

        Assert.NotNull(kq.Loi);
        Assert.Contains("rỗng", kq.Loi);
        Assert.Empty(kq.Shops);
        Assert.Equal(0, kq.TongShop);
        Assert.Equal(0, b.HanhDong.Count(a => a == "openShopDetail"));
        Assert.Empty(b.GoiSellerApp);
    }

    [Fact]
    public async Task ChonShop_NemLoi_ChayCaDanhSach()
    {
        await using var b = await Ban.DungAsync();

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, chonShop: _ => throw new InvalidOperationException("hỏng chọn")));

        Assert.Null(kq.Loi);
        Assert.Equal(3, kq.TongShop);
        Assert.Equal(new[] { "111", "222", "333" }, TokenCacLenh(b));
    }

    [Fact]
    public async Task ChonShop_Null_ChayCaBaShop_VaGiongHetKhiChonTraNguyenDanhSach()
    {
        await using var b1 = await Ban.DungAsync();
        var kq1 = await ChoAsync(b1.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, chonShop: null));
        await using var b2 = await Ban.DungAsync();
        var kq2 = await ChoAsync(b2.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, chonShop: shops => shops));

        // null ⇒ hành vi cũ, nêu cụ thể (không chỉ so null với null):
        Assert.Equal(3, kq1.TongShop);
        Assert.Equal(new[] { "shop.mot", "shop.hai", "shop.ba" }, kq1.Shops.Select(s => s.ShopLogin).ToArray());
        Assert.Equal(new[] { "111", "222", "333" }, TokenCacLenh(b1));
        Assert.Equal(2, b1.SoLanNghi);
        Assert.Null(kq1.ShopGayDung);
        // chọn nguyên danh sách ⇒ y hệt (cùng chuỗi lệnh gửi extension, cùng nghỉ).
        Assert.Equal(kq1.TongShop, kq2.TongShop);
        Assert.Equal(kq1.Shops.Select(s => s.ShopLogin).ToArray(), kq2.Shops.Select(s => s.ShopLogin).ToArray());
        Assert.Equal(TokenCacLenh(b1), TokenCacLenh(b2));
        Assert.Equal(b1.HanhDong.ToArray(), b2.HanhDong.ToArray());
        Assert.Equal(b1.SoLanNghi, b2.SoLanNghi);
    }

    [Fact]
    public async Task ChonShop_HanNhanLenh_AmVaoShopDauCuaDanhSachDaChon()
    {
        var cu = OrdersBridgeSession.HanNhanLenhQuanLySp;
        OrdersBridgeSession.HanNhanLenhQuanLySp = TimeSpan.FromMilliseconds(400);
        try
        {
            await using var b = await Ban.DungAsync();
            b.TraLoi = (n, token, rig) => Task.CompletedTask;           // extension cũ: im lặng
            var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, chonShop: shops => shops.Skip(1).ToList()));

            Assert.Single(kq.Shops);
            Assert.Equal("shop.hai", kq.Shops[0].ShopLogin);             // shop ĐẦU của danh sách đã chọn (không phải shop.mot) mang hạn nhận lệnh
            Assert.Equal(OrdersBridgeSession.LyDoDungNoExt, kq.LyDoDung);
            Assert.Equal(1, b.HanhDong.Count(a => a == "openShopDetail"));
        }
        finally { OrdersBridgeSession.HanNhanLenhQuanLySp = cu; }
    }

    // ═════════════ 8. Vòng chạy tiếp qua VÒNG SHOP THẬT (luật 429 + chonShop) với LUẬT VÒNG THẬT của host ═════════════

    /// <summary>
    /// Bộ chọn vòng dựng trên CHÍNH mã của host: <c>VongTuDong.cs</c> được LINK vào project test này (xem csproj) nên <see cref="VongTuDong.ChonVaGhiVong"/> / <see cref="VongTuDong.GhiKetQuaShop"/> /
    /// <see cref="VongTuDong.KetThucLuot"/> / <see cref="KhoVongTuDong"/> ở đây là bản host dùng — host đổi luật thì các test Vong_* ở đây đỏ theo. Phần còn lại của host (nối các hàm đó vào <c>XemLaneHost</c>) có test ở Shopee.ProductMan.XemLane.Tests.
    /// </summary>
    private sealed class VongGia
    {
        private const long Acc = 9;
        private const ViecQuanLySp Viec = ViecQuanLySp.DongBo;
        private static readonly DateTime Gio = new(2026, 12, 11, 1, 30, 0, DateTimeKind.Utc);
        private IReadOnlyList<ShopListItem> _shops = Array.Empty<ShopListItem>();
        private readonly HashSet<string> _moi = new(StringComparer.Ordinal);

        public KhoVongTuDong Kho { get; } = new(() => null, _ => { });
        public List<string> Log { get; } = new();

        public VongDo? Vong => Kho.Doc(Acc, Viec);

        public void DatDaToiLuot(params string[] khoa) { foreach (var k in khoa) { Kho.GhiToiLuot(Acc, Viec, k, Gio); } }

        public IReadOnlyList<ShopListItem> Chon(IReadOnlyList<ShopListItem> shops)
        {
            _shops = shops;
            lock (_moi) { _moi.Clear(); }
            var c = VongTuDong.ChonVaGhiVong(Kho, Acc, Viec, shops, Gio, out var dong);
            Log.Add(dong);
            return c.Chay;
        }

        public void Bao(KetQuaQuanLySpMotShop m)
        {
            if (VongTuDong.GhiKetQuaShop(Kho, Acc, Viec, m, Gio)) { lock (_moi) { _moi.Add(m.ShopLogin); } }
        }

        /// <summary>Cuối lượt như host: <paramref name="kq"/> null = lượt bị huỷ (shop gây dừng lấy từ phiên).</summary>
        public void Sau(KetQuaQuanLySp? kq, string? shopGayDung)
        {
            if (_shops.Count == 0) { return; }
            bool tien; lock (_moi) { tien = _moi.Any(k => !string.Equals(k, shopGayDung, StringComparison.Ordinal)); }
            Log.Add(VongTuDong.KetThucLuot(Kho, Acc, Viec, _shops, kq is not null && VongTuDong.QuyetDinhSauLuot(false, kq), shopGayDung, tien, kq));
        }

        public string[] DaToiLuot => (Vong?.DaXong ?? Array.Empty<string>()).OrderBy(x => int.Parse(x[1..])).ToArray();
    }

    private static async Task<KetQuaQuanLySp> ChayVong(Ban b, VongGia v, CancellationToken ct = default)
    {
        KetQuaQuanLySp kq;
        try { kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null, ct, v.Bao, chonShop: v.Chon), 60); }
        catch (OperationCanceledException) { v.Sau(null, b.Phien.ShopGayDungLuotNay); throw; }   // như cánh huỷ của host
        v.Sau(kq, kq.ShopGayDung);
        return kq;
    }

    private static string[] TenShopDaMo(Ban b) => TokenCacLenh(b).Select(t => "s" + (int.Parse(t) - 1000)).ToArray();

    private static string[] TenS(params int[] so) => so.Select(i => "s" + i).ToArray();

    [Fact]
    public async Task Vong_a_MuoiHaiShop_BaShop429Le_HuyOS11_LuotHaiChiMoS11S12VaKetThucVong_LuotBaChayLaiCaMuoiHai()
    {
        var v = new VongGia();
        bool Le429(int i) => i is 3 or 7 or 10;

        // Lượt 1: s3 / s7 / s10 luôn 429 (lẻ, hoãn cuối lượt); huỷ khi đang ở s11.
        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 12);
            using var cts = new CancellationTokenSource();
            b.TraLoi = (n, token, rig) =>
            {
                var i = int.Parse(token) - 1000;
                if (i == 11) { cts.Cancel(); return Task.CompletedTask; }
                return Le429(i) ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, i);
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChayVong(b, v, cts.Token));
            Assert.Equal(TenS(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11), TenShopDaMo(b));
            Assert.Empty(b.LanCho);                                       // 429 lẻ: không chờ nguội
        }
        Assert.Equal(TenS(1, 2, 3, 4, 5, 6, 7, 8, 9, 10), v.DaToiLuot);   // gồm CẢ ba shop 429 (có kết quả), không gồm s11 (huỷ giữa chừng, chưa có kết quả)

        // Lượt 2: CHỈ s11, s12 — và hết danh sách ⇒ kết thúc vòng.
        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 12);
            b.TraLoi = (n, token, rig) => GuiOk(rig, token, int.Parse(token) - 1000);
            var kq = await ChayVong(b, v);
            Assert.Equal(TenS(11, 12), TenShopDaMo(b));
            Assert.Null(kq.LyDoDung);
            Assert.Equal(2, kq.TongShop);
        }
        Assert.Null(v.Vong);

        // Lượt 3: vòng mới, mở cả 12 (s3 / s7 / s10 vẫn 429 lẻ ⇒ KHÔNG dừng; cuối lượt thử lại).
        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 12);
            b.TraLoi = (n, token, rig) => Le429(int.Parse(token) - 1000) ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, int.Parse(token) - 1000);
            var kq = await ChayVong(b, v);
            Assert.Equal(TenS(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12), TenShopDaMo(b).Take(12).ToArray());
            Assert.Null(kq.LyDoDung);
            Assert.Null(kq.ShopGayDung);
        }
        Assert.Null(v.Vong);
    }

    [Fact]
    public async Task Vong_b_ChayTiep_BaShopDauDeu429_AHoan_BChoNguoiThuLaiVanHoan_CDungLuot_LuotSauBatDauODungC_KhongDungVi429Le()
    {
        var v = new VongGia();
        v.DatDaToiLuot("s1", "s2");                                // vòng dở: s1, s2 đã tới lượt; còn s3 (A), s4 (B), s5 (C), s6 (D)

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 6);
            b.TraLoi = (n, token, rig) => int.Parse(token) - 1000 is 3 or 4 or 5 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, 6);
            var kq = await ChayVong(b, v);

            Assert.Equal(TenS(3, 4, 4, 5), TenShopDaMo(b));                // A hoãn; B → chờ nguội → thử lại → hoãn; C dừng lượt (D không mở)
            Assert.StartsWith(OrdersBridgeSession.TienToLyDoRateLimitLienTiep, kq.LyDoDung);
            Assert.Equal("s5", kq.ShopGayDung);
            Assert.Equal(new[] { OrdersBridgeSession.ChoSauRateLimit }, b.LanCho);
        }
        Assert.Equal(TenS(1, 2, 3, 4), v.DaToiLuot);                       // A, B tính đã tới lượt; C (gây dừng) KHÔNG

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 6);
            b.TraLoi = (n, token, rig) => int.Parse(token) - 1000 == 5 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, 6);
            var kq = await ChayVong(b, v);

            Assert.Equal(TenS(5, 6, 5), TenShopDaMo(b));                   // bắt đầu ĐÚNG ở C (không phải A, không phải D); C một mình 429 lẻ ⇒ hoãn rồi thử lại, KHÔNG dừng
            Assert.Null(kq.LyDoDung);
            Assert.Null(kq.ShopGayDung);
        }
        Assert.Null(v.Vong);                                              // chạy hết ⇒ vòng kết thúc
    }

    [Theory]
    [InlineData("login")]
    [InlineData("no-app")]
    [InlineData("hub")]
    [InlineData("no-ext")]
    [InlineData("captcha")]
    public async Task Vong_c_ShopGayDungCaLuot_KhongDuocTinh_LuotSauBatDauLaiODoDo(string kieu)
    {
        var cu = OrdersBridgeSession.HanNhanLenhQuanLySp;
        OrdersBridgeSession.HanNhanLenhQuanLySp = TimeSpan.FromMilliseconds(400);
        try
        {
            var v = new VongGia();
            v.DatDaToiLuot("s1", "s2");                            // s3 là shop ĐẦU của danh sách đã chọn (cũng là shop mang hạn nhận lệnh của no-ext)

            await using (var b = await Ban.DungAsync())
            {
                DatNShop(b, 5);
                b.TraLoi = (n, token, rig) => kieu switch
                {
                    "login" => GuiLoi(rig, token, "phiên hỏng", "login"),
                    "no-app" => GuiLoi(rig, token, "Product Man chưa chạy", "no-app"),
                    "hub" => GuiLoi(rig, token, "Hub từ chối", "hub"),
                    "captcha" => rig.GuiAsync(new { action = "captcha" }),
                    _ => Task.CompletedTask,                               // no-ext: im lặng
                };
                var kq = await ChayVong(b, v);

                Assert.NotNull(kq.LyDoDung);
                Assert.Equal("s3", kq.ShopGayDung);
                Assert.Equal(kieu == "captcha", kq.Captcha);
                if (kieu == "no-ext") { Assert.Equal(OrdersBridgeSession.LyDoDungNoExt, kq.LyDoDung); }
                Assert.Equal(TenS(3), TenShopDaMo(b));
            }
            Assert.Equal(TenS(1, 2), v.DaToiLuot);                         // s3 KHÔNG được tính

            await using (var b = await Ban.DungAsync())
            {
                DatNShop(b, 5);
                b.TraLoi = (n, token, rig) => GuiOk(rig, token, 1);
                var kq = await ChayVong(b, v);
                Assert.Equal(TenS(3, 4, 5), TenShopDaMo(b));               // lượt sau bắt đầu lại ở s3
                Assert.Null(kq.LyDoDung);
            }
            Assert.Null(v.Vong);
        }
        finally { OrdersBridgeSession.HanNhanLenhQuanLySp = cu; }
    }

    [Fact]
    public async Task Vong_d_KhongVeDuocPickerSauShopX_XVanDuocTinh_LuotSauBatDauOXCongMot()
    {
        var v = new VongGia();

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 5);
            var chenCu = b.Ext.Chen;
            b.Ext.Chen = async (a, lan, g) =>
            {
                if (a == "closeShopTab" && b.RowKeyDangMo == "1003")
                {
                    await b.Rig.GuiAsync(new { action = "shopTabClosed", ok = false });   // picker không về được sau s3
                    return true;
                }
                return await chenCu!(a, lan, g);
            };
            b.TraLoi = (n, token, rig) => GuiOk(rig, token, 1);
            var kq = await ChayVong(b, v);

            Assert.Contains("không về được trang chọn shop sau shop Shop 3", kq.LyDoDung);
            Assert.Null(kq.ShopGayDung);                                   // không do KẾT QUẢ của shop nào
            Assert.Equal(TenS(1, 2, 3), TenShopDaMo(b));
        }
        Assert.Equal(TenS(1, 2, 3), v.DaToiLuot);                          // s3 vẫn có kết quả Ok ⇒ tính

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 5);
            b.TraLoi = (n, token, rig) => GuiOk(rig, token, 1);
            await ChayVong(b, v);
            Assert.Equal(TenS(4, 5), TenShopDaMo(b));
        }
    }

    [Fact]
    public async Task Vong_e_HuyTrongQuangChoBaPhutTruocKhiThuLaiCuoiLuot_ShopHoanVanDuocTinh_MoiShopDaToiLuotNenLuotSauLaVongMoi()
    {
        var v = new VongGia();

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 5);
            using var cts = new CancellationTokenSource();
            b.TraLoi = (n, token, rig) => int.Parse(token) - 1000 is 2 or 4 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, 1);
            b.Phien.ChoNguoiQuanLySpChoTest = (d, ct) =>
            {
                b.LanCho.Add(d);
                if (d == OrdersBridgeSession.ChoThuLai403) { cts.Cancel(); }   // người dùng Dừng giữa quãng chờ 3 phút
                ct.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChayVong(b, v, cts.Token));
            Assert.Equal(TenS(1, 2, 3, 4, 5), TenShopDaMo(b));            // chưa kịp thử lại shop nào
            Assert.Equal(new[] { OrdersBridgeSession.ChoThuLai403 }, b.LanCho);
        }
        // s2, s4 (hoãn, chưa thử lại) VẪN được tính ⇒ cả năm shop đã tới lượt:

        // Mọi shop hiện có đã tới lượt (kể cả s2, s4 bị Shopee từ chối) ⇒ KHÔNG còn shop nào chưa chạy: vòng kết thúc, log nói rõ + nêu tên shop bị từ chối; lượt sau là vòng mới.
        Assert.Null(v.Vong);
        Assert.Contains("không còn shop nào chưa tới lượt trong vòng", v.Log[^1]);
        Assert.Contains("Shopee từ chối 2 shop trong vòng này (429/403): Shop 2; Shop 4 — sẽ chạy lại ở vòng sau.", v.Log[^1]);
        Assert.DoesNotContain("mọi shop", v.Log[^1]);

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 6);
            b.TraLoi = (n, token, rig) => GuiOk(rig, token, 1);
            var kq = await ChayVong(b, v);
            Assert.Equal(TenS(1, 2, 3, 4, 5, 6), TenShopDaMo(b));
            Assert.Null(kq.LyDoDung);
        }
        Assert.Null(v.Vong);
    }
    // ═════════════ 8b. Vòng 2 phản biện: luật đánh dấu cuối, shop gây dừng ở nhiều lối ra ═════════════

    [Fact]
    public async Task Vong_f_LoiThuongOS2_HuyOS5_LuotSauMoS2S5S6TheoThuTuPicker_RoiVongKetThuc()
    {
        var v = new VongGia();

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 6);
            using var cts = new CancellationTokenSource();
            b.TraLoi = (n, token, rig) =>
            {
                var i = int.Parse(token) - 1000;
                if (i == 5) { cts.Cancel(); return Task.CompletedTask; }
                return i == 2 ? GuiLoi(rig, token, "lỗi thường của shop 2", "other") : GuiOk(rig, token, i);
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChayVong(b, v, cts.Token));
            Assert.Equal(TenS(1, 2, 3, 4, 5), TenShopDaMo(b));
        }
        Assert.Equal(TenS(1, 3, 4), v.DaToiLuot);                          // s2 lỗi thường ⇒ KHÔNG đánh dấu
        Assert.Contains("vòng còn dở 3 shop — lần chạy sau chạy tiếp", v.Log[^1]);

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 6);
            b.TraLoi = (n, token, rig) => GuiOk(rig, token, 1);
            var kq = await ChayVong(b, v);
            Assert.Equal(TenS(2, 5, 6), TenShopDaMo(b));                   // thứ tự picker
            Assert.Null(kq.LyDoDung);
        }
        Assert.Null(v.Vong);                                               // hết danh sách ⇒ vòng kết thúc
    }

    [Fact]
    public async Task Vong_g_ShopGayDungODuongThuLaiCuoiLuot_KhongDuocTinh_LuotSauChiMoLaiShopDo()
    {
        var v = new VongGia();

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 5);
            b.TraLoi = (n, token, rig) =>
            {
                if (token != "1002") { return GuiOk(rig, token, 1); }
                var lanNay = b.GoiSellerApp.Count(g => g.Contains("\"token\":\"1002\""));
                return lanNay == 1 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiLoi(rig, token, "phiên hỏng", "login");   // lần thử lại cuối lượt: login ⇒ dừng
            };
            var kq = await ChayVong(b, v);
            Assert.NotNull(kq.LyDoDung);
            Assert.Equal("s2", kq.ShopGayDung);                            // từ vòng THỬ LẠI cuối lượt
            Assert.Equal(TenS(1, 2, 3, 4, 5, 2), TenShopDaMo(b));
        }
        Assert.Equal(TenS(1, 3, 4, 5), v.DaToiLuot);                       // s2 đã bị đánh dấu vì 429 nhưng là shop gây dừng ⇒ bỏ dấu

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 5);
            b.TraLoi = (n, token, rig) => GuiOk(rig, token, 1);
            await ChayVong(b, v);
            Assert.Equal(TenS(2), TenShopDaMo(b));
        }
        Assert.Null(v.Vong);
    }

    [Fact]
    public async Task Vong_h_Dung429HaiShopLienTiepKhiHetLanChoNguoi_ShopThuHaiLaShopGayDung_CacShop429TruocDoVanTinh()
    {
        var v = new VongGia();

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 6);
            // s1 429 (hoãn) · s2 429 → chờ #1, thử lại ok · s3 429 (hoãn) · s4 429 → chờ #2, thử lại ok · s5 429 (hoãn) · s6 429 → hết lần chờ ⇒ dừng.
            b.TraLoi = (n, token, rig) => n is 1 or 2 or 4 or 5 or 7 or 8 ? GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit") : GuiOk(rig, token, n);
            var kq = await ChayVong(b, v);
            Assert.Equal(OrdersBridgeSession.SoLanChoRateLimitToiDa, b.LanCho.Count);
            Assert.Contains("đã chờ 2 lần", kq.LyDoDung);
            Assert.Equal("s6", kq.ShopGayDung);
        }
        Assert.Equal(TenS(1, 2, 3, 4, 5), v.DaToiLuot);
        Assert.Equal(new[] { "Shop 1", "Shop 3", "Shop 5" }, v.Vong!.BiTuChoi.Values.OrderBy(x => x).ToArray());   // s2, s4 thử lại Ok ⇒ không bị từ chối
        Assert.Contains("vòng còn dở 1 shop", v.Log[^1]);
        Assert.Contains("Shopee từ chối 3 shop trong vòng này (429/403): ", v.Log[^1]);                              // lý do dừng nói "chạy lại phần còn lại": log vòng nói rõ 3 shop 429 chờ vòng sau
        Assert.Contains("sẽ chạy lại ở vòng sau", v.Log[^1]);
    }

    [Fact]
    public async Task Vong_i_HuyKhiDangDongTabSauKetQuaGayDung_ShopGayDungVanBiBoDau()
    {
        var v = new VongGia();
        v.DatDaToiLuot("s1", "s2");                                        // vòng dở: còn s3 (A), s4 (B), s5 (C)

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 5);
            using var cts = new CancellationTokenSource();
            var chenCu = b.Ext.Chen;
            b.Ext.Chen = async (a, lan, g) =>
            {
                if (a == "closeShopTab" && b.RowKeyDangMo == "1005") { cts.Cancel(); return true; }   // người dùng Dừng đúng lúc đóng tab sau shop gây dừng
                return await chenCu!(a, lan, g);
            };
            b.TraLoi = (n, token, rig) => GuiLoi(rig, token, "Shopee trả HTTP 429", "rate-limit");   // s3, s4, s5 đều 429 ⇒ s5 là shop thứ ba liên tiếp ⇒ dừng
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChayVong(b, v, cts.Token));
            Assert.Equal("s5", b.Phien.ShopGayDungLuotNay);                // Core báo ngay lúc quyết định dừng
        }
        Assert.Equal(TenS(1, 2, 3, 4), v.DaToiLuot);                       // s5 (429 ⇒ thường được đánh dấu) bị bỏ vì là shop gây dừng

        await using (var b = await Ban.DungAsync())
        {
            DatNShop(b, 5);
            b.TraLoi = (n, token, rig) => GuiOk(rig, token, 1);
            await ChayVong(b, v);
            Assert.Equal(TenS(5), TenShopDaMo(b));                         // bắt đầu ĐÚNG ở s5, không phải s6
        }
    }

    [Fact]
    public async Task ShopGayDungLuotNay_DatLaiOMoiLuot()
    {
        await using var b = await Ban.DungAsync();
        DatNShop(b, 3);
        b.TraLoi = (n, token, rig) => GuiLoi(rig, token, "phiên hỏng", "login");
        var kq1 = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null));
        Assert.Equal("s1", kq1.ShopGayDung);
        Assert.Equal("s1", b.Phien.ShopGayDungLuotNay);

        b.TraLoi = (n, token, rig) => GuiOk(rig, token, n);
        var kq2 = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 60);
        Assert.Null(kq2.ShopGayDung);
        Assert.Null(b.Phien.ShopGayDungLuotNay);
    }

    [Fact]
    public async Task ReadShopList_GapCaptchaKhiLatTrang_TraCaptchaNgay_KhongMoShopNao()
    {
        await using var b = await Ban.DungAsync();
        var chenCu = b.Ext.Chen;
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a == "readShopList")
            {
                await b.Rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify/traffic" });
                return true;
            }
            return await chenCu!(a, lan, g);
        };

        var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.DongBo, Khoa, null), 10);

        Assert.True(kq.Captcha);
        Assert.Empty(kq.Shops);
        Assert.Equal(0, b.Ext.Dem("openShopDetail"));
    }

    [Fact]
    public async Task AutoUploadPipeline_ChayDu4BuocChoDungShopDaChon_VaNghi3Den5PhutGiuaShop()
    {
        Assert.Equal((TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(5)), OrdersBridgeSession.KhoangNghiGiuaShop(ViecQuanLySp.UploadSp));

        var tmpRoot = Path.Combine(Path.GetTempPath(), "shopee-auto-up-rig-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpRoot);
        try
        {
            await using var b = await Ban.DungAsync();
            DatNShop(b, 3); // s1, s2, s3

            var actions = new List<string>();
            var uploadedShops = new List<string>();
            var chenCu = b.Ext.Chen;
            b.Ext.Chen = async (a, lan, g) =>
            {
                if (a == "downloadMassTemplate")
                {
                    var tok = g.GetProperty("token").GetString()!;
                    var cat = g.GetProperty("categoryName").GetString()!;
                    var dlDir = g.GetProperty("downloadDir").GetString()!;
                    actions.Add($"dl:{cat}");
                    var tplFile = Path.Combine(dlDir, "tpl.xlsx");
                    File.WriteAllText(tplFile, "dummy");
                    await b.Rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token = tok, data = new { text = "nhan", nhan = true } });
                    await b.Rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = tok, data = new { ok = true, viec = "downloadMassTemplate", tomTat = "da tai", filePath = tplFile } });
                    return true;
                }
                if (a == "uploadProducts")
                {
                    var tok = g.GetProperty("token").GetString()!;
                    var cnt = g.GetProperty("files").GetArrayLength();
                    actions.Add($"up:{cnt}");
                    await b.Rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = tok, data = new { ok = true, viec = "uploadProducts", tomTat = $"Upload xong {cnt}/{cnt} file." } });
                    return true;
                }
                if (a == "sellerApp" && g.GetProperty("viec").GetString() == "publishDrafts")
                {
                    var tok = g.GetProperty("token").GetString()!;
                    actions.Add("pub");
                    await b.Rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = tok, data = new { ok = true, viec = "publishDrafts", tomTat = "Đã hiển thị 10 bản nháp." } });
                    return true;
                }
                return await chenCu!(a, lan, g);
            };

            var pipeline = new AutoUploadShopPipeline(
                CategoryName: "Thời Trang Nữ",
                TempTemplateRootDir: tmpRoot,
                MatchSelectedShop: s => s.LoginName is "s1" or "s3",
                ExportForShopAsync: (shop, tplPath, _, _, _) =>
                {
                    Assert.True(File.Exists(tplPath));
                    actions.Add($"exp:{shop.LoginName}");
                    return Task.FromResult(new AutoUploadExportOutcome(true, [Path.Combine(tmpRoot, $"{shop.LoginName}_1.xlsx")], "xuất 1 file"));
                },
                OnShopUploaded: s => uploadedShops.Add(s.LoginName!));

            var kq = await ChoAsync(b.Phien.ChayQuanLySpMoiShopAsync(Ban.Login(), ViecQuanLySp.UploadSp, Khoa, null, uploadPipeline: pipeline), 30);

            Assert.Null(kq.Loi);
            Assert.Null(kq.LyDoDung);
            Assert.Equal(2, kq.Shops.Count);
            Assert.All(kq.Shops, s => Assert.True(s.Ok));
            Assert.Equal(["s1", "s3"], uploadedShops);
            Assert.Equal(
                ["dl:Thời Trang Nữ", "exp:s1", "up:1", "pub", "dl:Thời Trang Nữ", "exp:s3", "up:1", "pub"],
                actions);
            // Nghỉ giữa s1 và s3 nằm trong 3–5 phút.
            var nghi = Assert.Single(b.Phien.LanNghiGiuaShopQuanLySp);
            Assert.InRange(nghi, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(5));
        }
        finally
        {
            try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true); } catch { }
        }
    }
}
