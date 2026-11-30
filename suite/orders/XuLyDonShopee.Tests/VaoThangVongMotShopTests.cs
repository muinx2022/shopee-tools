using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b><c>RunAllShopsAsync</c> của tài khoản VÀO THẲNG banhang chạy THẬT</b> trên <see cref="BridgeTestRig"/> — không Brave,
/// không nghỉ 3–5 phút: <see cref="OrdersBridgeSession.DungChoTest"/> thay đúng hai thứ (hàm phóng trình duyệt + nhịp nghỉ)
/// còn lại là code thật: đăng nhập tay, đọc shop_info, so shop_id, lặp shop, thử lại, mở lại giữa vòng, đóng tab.
/// <para>"Extension" ở đây là <see cref="GiaExtension"/> — một vòng đọc lệnh C# gửi xuống và trả lời theo kịch bản,
/// ghi lại MỌI gói để test khẳng định thứ tự + cờ <c>direct</c>.</para>
/// </summary>
public class VaoThangVongMotShopTests
{
    private const string ShopA = """[{"rowKey":"1843718137","name":"Shop A","login":""}]""";
    private const string ShopB = """[{"rowKey":"555","name":"Shop B","login":""}]""";
    private const string LoiMatTab = "mất ngữ cảnh tab shop (service worker vừa khởi động lại) — bỏ lượt";

    /// <summary>"Extension" giả: đọc từng lệnh, ghi lại, trả lời mặc định theo luồng khoẻ; <see cref="Chen"/> chen kịch bản.</summary>
    internal sealed class GiaExtension : IAsyncDisposable
    {
        private readonly BridgeTestRig _rig;
        private readonly CancellationTokenSource _dung = new();
        private readonly Task _vong;
        private readonly Dictionary<string, int> _dem = new();

        public ConcurrentQueue<string> Goi { get; } = new();

        /// <summary>Số đơn "Chờ lấy hàng" trả về cho readToShip.</summary>
        public int ToShip { get; set; }

        /// <summary>JSON trả về cho readShopList theo thứ tự lần gọi (hết thì lặp lại phần tử cuối).</summary>
        public List<string> DanhSachShop { get; } = new() { ShopA };

        /// <summary>Chen kịch bản: nhận (action, lần thứ n của action đó, gói thô); trả <c>true</c> = ĐÃ xử lý (kể cả im lặng).</summary>
        public Func<string, int, JsonElement, Task<bool>>? Chen { get; set; }

        public GiaExtension(BridgeTestRig rig)
        {
            _rig = rig;
            _vong = Task.Run(VongAsync);
        }

        public IEnumerable<string> Actions => Goi.Select(g => JsonDocument.Parse(g).RootElement.GetProperty("action").GetString()!);

        public int Dem(string action) => Actions.Count(a => a == action);

        private async Task VongAsync()
        {
            try
            {
                while (!_dung.IsCancellationRequested)
                {
                    using var doc = await _rig.NhanLenhAsync(TimeSpan.FromMinutes(10), boQuaPing: true);
                    var goc = doc.RootElement;
                    var action = goc.GetProperty("action").GetString()!;
                    Goi.Enqueue(goc.GetRawText());
                    _dem[action] = _dem.GetValueOrDefault(action) + 1;
                    var lan = _dem[action];

                    if (Chen is not null && await Chen(action, lan, goc))
                    {
                        continue;
                    }
                    await TraLoiMacDinhAsync(action, lan);
                }
            }
            catch { /* rig đóng / test xong */ }
        }

        private Task TraLoiMacDinhAsync(string action, int lan) => action switch
        {
            "gotoSellerHome" => _rig.GuiAsync(new { action = "atSellerCentre" }),
            "readShopList" => _rig.GuiAsync(new { action = "pageData", kind = "shopList", data = DanhSachShop[Math.Min(lan, DanhSachShop.Count) - 1] }),
            "openShopDetail" => _rig.GuiAsync(new { action = "shopOpened" }),
            "readToShip" => _rig.GuiAsync(new { action = "pageData", kind = "toShip", data = ToShip.ToString() }),
            "syncOrders" => _rig.GuiAsync(new { action = "pageData", kind = "orders", data = "[]" }),
            "setPickupAddress" => _rig.GuiAsync(new { action = "pickupDone", ok = true }),
            "prepareNextOrder" => _rig.GuiAsync(new { action = "noOrder" }),
            "setPickupAddressToOther" => _rig.GuiAsync(new { action = "pickupOtherDone", ok = true }),
            // Vòng nền của AccountSession bật cả bước check đơn trả hàng (RunAllShopsAsync test thì không): trả trang rỗng, kẻo mỗi
            // shop ngồi chờ hết ChoChang.Returns (90s).
            "readReturnRequests" => _rig.GuiAsync(new { action = "pageData", kind = "returns", data = """{"soYeuCauText":"0","sortApplied":true,"tabTraHang":true,"list":[]}""" }),
            // Bước CUỐI mọi shop (đọc số sp / hạn mức): trả số ngay, kẻo mỗi shop ngồi chờ hết ChoChang.ProductCount (60s).
            "readProductCount" => _rig.GuiAsync(new { action = "pageData", kind = "productCount", data = """{"tongSp": 5, "gioiHanSp": 1000}""" }),
            "closeShopTab" => _rig.GuiAsync(new { action = "shopTabClosed", ok = true }),
            _ => Task.CompletedTask,
        };

        public ValueTask DisposeAsync()
        {
            try { _dung.Cancel(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Mọi thứ một ca cần: rig, extension giả, phiên, callback ghi lại, DB thật.</summary>
    private sealed class Ban : IAsyncDisposable
    {
        public BridgeTestRig Rig = null!;
        public GiaExtension Ext = null!;
        public OrdersBridgeSession Phien = null!;
        public TempDatabase Temp = null!;
        public Database Db = null!;
        public ResultsRepository Results = null!;
        public string ThuMuc = null!;

        public List<string> UrlPhongTrinhDuyet { get; } = new();
        public int SoLanNghi;
        public List<IReadOnlyList<ShopListItem>> ShopListRead { get; } = new();
        public List<(string ShopId, string ShopLogin)> SyncGoi { get; } = new();
        public List<string> BatDau { get; } = new();
        public List<string> Xong { get; } = new();
        public List<string?> LuuMoc { get; } = new();
        public List<(string ShopLogin, int? Tong, int? GioiHan)> SoSpDoc { get; } = new();

        public static async Task<Ban> DungAsync(string? mocDaCheckCuoi = null, KieuDangNhap kieu = KieuDangNhap.VaoThang)
        {
            var b = new Ban();
            b.Rig = await BridgeTestRig.StartAsync();
            b.Ext = new GiaExtension(b.Rig);
            b.Temp = new TempDatabase();
            b.Db = b.Temp.Open();
            b.Results = new ResultsRepository(b.Db);
            b.ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_vt_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(b.ThuMuc);

            b.Phien = new OrdersBridgeSession(
                userDataDir: Path.Combine(b.ThuMuc, "profiles", "9-brave"),
                log: b.Rig.Log,
                invoiceDir: Path.Combine(b.ThuMuc, "phieu"),
                province: "Thanh Hóa",
                syncCallback: (shopId, shopLogin, orders, ct) => { b.SyncGoi.Add((shopId, shopLogin)); return Task.CompletedTask; },
                onShopListRead: shops =>
                {
                    b.ShopListRead.Add(shops);
                    b.Results.UpsertShopsTheoKieu(9, shops, kieu); // DB THẬT: đo "không ghi DB" bằng chính nó
                },
                onShopCheckStarted: l => b.BatDau.Add(l),
                onShopCheckFinished: l => b.Xong.Add(l),
                layShopDaCheckCuoi: () => mocDaCheckCuoi,
                luuShopDaCheckCuoi: m => b.LuuMoc.Add(m),
                onProductCountRead: (shop, tong, gioiHan) => b.SoSpDoc.Add((shop, tong, gioiHan)));
            b.Phien.DungChoTest(b.Rig.Channel,
                launcher: url => { b.UrlPhongTrinhDuyet.Add(url); _ = b.Rig.GuiAsync(new { action = "ready" }); return null; },
                nghi: ct => { b.SoLanNghi++; return Task.CompletedTask; });
            return b;
        }

        public Action<IReadOnlyList<ShopListItem>> Phien_OnShopListRead() => shops => ShopListRead.Add(shops);

        public static OrdersLoginParams Login(string? shopIdDaLuu = null)
            => new("  tk.a  ", "", null, null, KieuDangNhap.VaoThang, shopIdDaLuu);

        public async ValueTask DisposeAsync()
        {
            await Ext.DisposeAsync();
            try { Phien.Dispose(); } catch { }
            await Rig.DisposeAsync();
            Temp.Dispose();
            try { Directory.Delete(ThuMuc, true); } catch { }
        }
    }

    private static bool CoDirect(string goi) => JsonDocument.Parse(goi).RootElement.TryGetProperty("direct", out var d) && d.ValueKind == JsonValueKind.True;

    // ═════════════ 1. Luồng chuẩn ═════════════

    /// <summary>
    /// ĐƯỜNG ĐẦY ĐỦ <c>OrdersBridgeSession</c> → <c>_taoFlow</c> (dựng lại sau <c>DungChoTest</c>) → <c>ShopFlowRunner</c>:
    /// callback <c>onProductCountRead</c> rót ở ctor phiên phải tới được bước đọc số sp / hạn mức, kể cả ở chế độ vào thẳng.
    /// </summary>
    [Fact]
    public async Task OrdersBridgeSession_DocSoSp_GoiOnProductCountRead_SauDungChoTest()
    {
        await using var b = await Ban.DungAsync();

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.Null(kq.Error);
        Assert.Equal(1, kq.ShopsDone);
        var doc = Assert.Single(b.SoSpDoc);
        Assert.Equal(("tk.a", (int?)5, (int?)1000), doc); // vào thẳng: login shop = login tài khoản (shop không có login riêng)
    }

    [Fact]
    public async Task LuongChuan_ThuTuGoi_DirectODungCho_MotShop_KhongNghi()
    {
        await using var b = await Ban.DungAsync();

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.Null(kq.Error);
        Assert.Equal(1, kq.ShopCount);
        Assert.Equal(1, kq.ShopsDone);
        Assert.False(kq.Captcha);
        // Thứ tự gói: vào thẳng → đọc shop → mở shop → số Chờ lấy hàng → đọc đơn → đọc số sp/hạn mức → đóng tab. KHÔNG gotoSellerCentre.
        Assert.Equal(
            new[] { "gotoSellerHome", "readShopList", "openShopDetail", "readToShip", "syncOrders", "readProductCount", "closeShopTab" },
            b.Ext.Actions.ToArray());
        // Ba lệnh cấp shop MANG direct; openShopDetail kèm đúng shop_id đọc được.
        foreach (var goi in b.Ext.Goi.Where(g => g.Contains("\"readShopList\"") || g.Contains("\"openShopDetail\"") || g.Contains("\"closeShopTab\"")))
        {
            Assert.True(CoDirect(goi), "Thiếu direct: " + goi);
        }
        Assert.Contains(b.Ext.Goi, g => g.Contains("\"openShopDetail\"") && g.Contains("\"shopId\":\"1843718137\""));
        // Đợt 3: closeShopTab kèm shopId của shop đang chạy để extension kiểm lại shop khi về trang chủ.
        Assert.Contains(b.Ext.Goi, g => g.Contains("\"closeShopTab\"") && g.Contains("\"shopId\":\"1843718137\""));
        Assert.Equal(0, b.SoLanNghi); // một shop ⇒ không nghỉ kiểu người giữa shop
        // Một lần phóng, tại trang chủ banhang (KHÔNG subaccount).
        var url = Assert.Single(b.UrlPhongTrinhDuyet);
        Assert.StartsWith(ShopeeLoginService.SellerHomeUrl, url);
        // shop_id ghi vào DB (lần đầu).
        Assert.Equal("1843718137", b.Results.GetShopId(9, "tk.a"));
    }

    // ═════════════ 2. Nhãn shop ═════════════

    [Fact]
    public async Task NhanShop_LaTenDangNhapDaTrim_OMoiCallback_VaOnShopListReadDungMotLan()
    {
        await using var b = await Ban.DungAsync();

        await b.Phien.RunAllShopsAsync(Ban.Login());

        var shops = Assert.Single(b.ShopListRead);
        var shop = Assert.Single(shops);
        Assert.Equal("tk.a", shop.LoginName);
        Assert.Equal("1843718137", shop.ShopId);
        Assert.Equal("Shop A", shop.ShopName);
        Assert.Equal(new[] { "tk.a" }, b.BatDau);
        Assert.Equal(new[] { "tk.a" }, b.Xong);
        var sync = Assert.Single(b.SyncGoi);
        Assert.Equal(("1843718137", "tk.a"), sync); // syncCallback.shopId = shop_id THẬT, nhãn = tên đăng nhập đã trim
        Assert.Equal(new string?[] { "tk.a", null }, b.LuuMoc); // mốc shop check cuối = nhãn; hết vòng thì xoá
    }

    // ═════════════ 3. Mốc "đã check cuối" ═════════════

    [Fact]
    public async Task MocDaCheckCuoi_BangNhan_HoacMocLa_ThiChayShopMot_VaMocBiXoaTruoc()
    {
        foreach (var moc in new[] { "tk.a", "khong.phai.shop.nay" })
        {
            await using var b = await Ban.DungAsync(mocDaCheckCuoi: moc);

            var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

            Assert.Equal(1, kq.ShopsDone);
            Assert.Null(kq.Error);
            Assert.Equal(1, b.Ext.Dem("openShopDetail")); // chạy shop 1, không bỏ qua, không lặp
            // null (xoá mốc cũ) → "tk.a" (xong shop) → null (hết vòng)
            Assert.Equal(new string?[] { null, "tk.a", null }, b.LuuMoc);
        }
    }

    // ═════════════ 4–5. Đóng tab ═════════════

    [Fact]
    public async Task DongTabOkFalse_SauShopDuyNhat_VongKetThucEm_KhongPhongLanHai()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "closeShopTab") { return false; }
            await b.Rig.GuiAsync(new { action = "shopTabClosed", ok = false });
            return true;
        };

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.Equal(1, kq.ShopsDone);
        Assert.Null(kq.Error); // shop đã xong, chỉ không về được trang chủ — vòng êm
        Assert.False(kq.Captcha);
        Assert.Equal(ShopFlowRunner.SoLanThuDongTabShop, b.Ext.Dem("closeShopTab"));
        Assert.Single(b.UrlPhongTrinhDuyet); // KHÔNG mở lại trình duyệt
        Assert.True(b.Rig.CoLog("vòng đã xong, bỏ qua"));
    }

    [Fact]
    public async Task DongTabCaptcha_ThiCaptchaTrue_VaShopsDoneVanLaMot()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "closeShopTab") { return false; }
            await b.Rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify" });
            return true;
        };

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.True(kq.Captcha);
        Assert.Equal(1, kq.ShopsDone); // shop đã chạy trọn TRƯỚC khi captcha ở bước đóng tab
        Assert.Single(b.UrlPhongTrinhDuyet);
    }

    // ═════════════ 6–7. Thử lại shop rơi vì cầu nối ═════════════

    [Fact]
    public async Task LoiCauNoi_TruocPrepareNextOrder_ThuLaiDungMotLan_KhongDemDoi()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "syncOrders" || lan != 1) { return false; }
            await b.Rig.GuiAsync(new { action = "error", message = LoiMatTab });
            return true;
        };

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.Null(kq.Error);
        Assert.Equal(1, kq.ShopCount);
        Assert.Equal(1, kq.ShopsDone); // KHÔNG đếm đôi
        Assert.Equal(2, b.Ext.Dem("openShopDetail")); // lượt đầu + ĐÚNG MỘT lượt thử lại
        Assert.Equal(1, b.SoLanNghi); // nghỉ một lần trước lượt thử lại
        Assert.Single(b.SyncGoi);     // lượt đầu rơi TRƯỚC khi lưu đơn; chỉ lượt thử lại lưu
        Assert.True(b.Rig.CoLog("xếp vào hàng đợi"));
    }

    [Fact]
    public async Task LoiSauPrepareNextOrder_KhongThuLai_VaVongBaoLoi()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.ToShip = 1;
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "prepareNextOrder") { return false; }
            await b.Rig.GuiAsync(new { action = "error", message = LoiMatTab });
            return true;
        };

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.Equal(1, b.Ext.Dem("prepareNextOrder"));
        Assert.Equal(1, b.Ext.Dem("openShopDetail")); // RÀNG BUỘC SỐNG CÒN: đã gửi chuẩn bị hàng ⇒ không chạy lại shop
        Assert.Equal(0, b.SoLanNghi);
        Assert.Equal(0, kq.ShopsDone);
        Assert.NotNull(kq.Error); // V1: shop duy nhất hỏng ⇒ vòng báo LỖI, không "xong êm"
        Assert.Contains("tk.a", kq.Error);
    }

    // ═════════════ 8–9. Mở lại trình duyệt giữa vòng ═════════════

    /// <summary>Kịch bản mở-lại: lượt 1 rơi vì cầu nối (xếp hàng thử lại) rồi closeShopTab hỏng ⇒ vòng phải MỞ LẠI trình duyệt.</summary>
    private static void KichBanMoLai(Ban b)
    {
        var dongHong = 0;
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a == "syncOrders" && lan == 1)
            {
                await b.Rig.GuiAsync(new { action = "error", message = LoiMatTab });
                return true;
            }
            if (a == "closeShopTab" && dongHong < ShopFlowRunner.SoLanThuDongTabShop)
            {
                dongHong++;
                await b.Rig.GuiAsync(new { action = "shopTabClosed", ok = false });
                return true;
            }
            return false;
        };
    }

    [Fact]
    public async Task MoLaiGiuaVong_LanPhong2DungSellerHome_KhongPlaywright_VaTrongTranMoLai()
    {
        await using var b = await Ban.DungAsync();
        KichBanMoLai(b);
        b.Ext.DanhSachShop.Add(ShopA); // lần đọc thứ 2 (sau mở lại) vẫn là shop cũ

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.Equal(1, kq.ShopsDone);
        Assert.Null(kq.Error);
        Assert.Equal(2, b.UrlPhongTrinhDuyet.Count);
        Assert.All(b.UrlPhongTrinhDuyet, u => Assert.StartsWith(ShopeeLoginService.SellerHomeUrl, u));
        Assert.True(b.UrlPhongTrinhDuyet.Count <= 1 + OrdersBridgeSession.TranMoLaiTrinhDuyet);
        // Lần phóng thứ hai cũng đi gotoSellerHome — không gotoSellerCentre (subaccount), tức không Playwright/SSO.
        Assert.Equal(2, b.Ext.Dem("gotoSellerHome"));
        Assert.Equal(0, b.Ext.Dem("gotoSellerCentre"));
        Assert.Equal(2, b.Ext.Dem("readShopList")); // đọc lại sau khi mở lại
        Assert.All(b.Ext.Goi.Where(g => g.Contains("\"readShopList\"")), g => Assert.True(CoDirect(g)));
    }

    [Fact]
    public async Task MoLaiGiuaVong_ShopInfoRaShopKhac_DungVong_KhongChayGi_KhongGhiDb()
    {
        await using var b = await Ban.DungAsync();
        KichBanMoLai(b);
        b.Ext.DanhSachShop.Add(ShopB); // sau khi mở lại, trình duyệt đang đăng nhập SHOP KHÁC

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.NotNull(kq.Error);
        Assert.Contains("Shop B", kq.Error);
        Assert.Contains("555", kq.Error);
        Assert.Contains("1843718137", kq.Error);
        Assert.Contains("Bấm 'Mở list shop'", kq.Error);
        Assert.Contains("'Quên shop đã lưu'", kq.Error);
        Assert.True(kq.KhacShopDaLuu); // cờ để AccountSession DỪNG HẲN phiên (không lặp mở/đóng Brave)
        Assert.False(kq.Captcha);
        Assert.Equal(1, b.Ext.Dem("openShopDetail")); // KHÔNG mở shop nào sau lượt đọc sai
        Assert.Single(b.ShopListRead);                // callback ghi DB KHÔNG bắn cho shop sai
        Assert.Equal("1843718137", b.Results.GetShopId(9, "tk.a")); // shop_id vẫn là của shop đúng
        Assert.Single(b.Results.GetShops(9));
    }

    [Fact]
    public async Task LanDauVaoDungShopKhacShopIdDaLuu_DungNgay_TruocMoiOpenShopDetail()
    {
        await using var b = await Ban.DungAsync();

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login(shopIdDaLuu: "999")); // tài khoản này là shop 999, trình duyệt đang ở 1843718137

        Assert.NotNull(kq.Error);
        Assert.Contains("999", kq.Error);
        Assert.True(kq.KhacShopDaLuu);
        Assert.Equal(0, kq.ShopsDone);
        Assert.Equal(0, b.Ext.Dem("openShopDetail"));
        Assert.Equal(0, b.Ext.Dem("readToShip"));
        Assert.Empty(b.ShopListRead); // KHÔNG ghi DB
        Assert.Null(b.Results.GetShopId(9, "tk.a"));
    }

    // ═════════════ Đợt 4 — closeShopTab báo khác shop ═════════════

    [Fact]
    public async Task DongTabBaoKhacShop_DungHanNgay_KhongGuiLai_CoKhacShopDaLuu()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "closeShopTab") { return false; }
            await b.Rig.GuiAsync(new
            {
                action = "error",
                message = $"về trang chủ nhưng shop đang đăng nhập (555) {OrdersBridgeChannel.MocLoiKhacShopKhiDongTab} (1843718137)",
            });
            return true;
        };

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.True(kq.KhacShopDaLuu);             // phiên dừng HẲN ngay (không đợi vòng sau)
        Assert.NotNull(kq.Error);
        Assert.Contains("555", kq.Error);
        Assert.Contains("1843718137", kq.Error);
        Assert.Contains("Quên shop đã lưu", kq.Error);
        Assert.Contains("đóng cửa sổ Mở list shop trước", kq.Error);
        Assert.Equal(1, b.Ext.Dem("closeShopTab")); // KHÔNG gửi lại 3 lần
        Assert.Single(b.UrlPhongTrinhDuyet);        // và không mở lại trình duyệt
        Assert.False(b.Rig.CoLog("không gửi đi được")); // log cũ SAI ("không gửi đi được") không còn
    }

    [Fact]
    public async Task DongTabLoiKhac_VanLaDuongCu_PickerHong_KhongPhaiKhacShop()
    {
        // Mốc phải HẸP: một lỗi `error` khác của closeShopTab vẫn đi đường cũ (thử lại, vòng êm), không bị gộp thành khác-shop.
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "closeShopTab") { return false; }
            await b.Rig.GuiAsync(new { action = "error", message = "lỗi khác không liên quan" });
            return true;
        };

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.False(kq.KhacShopDaLuu);
        Assert.Equal(ShopFlowRunner.SoLanThuDongTabShop, b.Ext.Dem("closeShopTab"));
    }

    [Fact]
    public void Extension_CauLoiKhacShopKhiDongTab_ChuaMocCSharp()
    {
        // Mốc C# nhận diện PHẢI nằm trong câu lỗi thật của extension (đổi một bên là gãy câm — closeShopTab quay lại bị nuốt thành PickerHong).
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeSuite.sln"))) { d = d.Parent; }
        var js = File.ReadAllText(Path.Combine(d!.FullName, "extensions", "shopee-orders", "flow-shop.js"));
        Assert.Contains(OrdersBridgeChannel.MocLoiKhacShopKhiDongTab, js, StringComparison.Ordinal);
    }

    // ═════════════ Đợt 3 — "Mở list shop" gặp khác shop ═════════════

    [Fact]
    public async Task MoListShop_KhacShopDaLuu_NhaDebugger_TraLoiNghiepVuGon_KhongLogStack()
    {
        await using var b = await Ban.DungAsync();
        var chay = OrdersBridgeSession.DocXongThiDungAsync(b.Rig.Channel, b.Phien_OnShopListRead(), b.Rig.Log, CancellationToken.None,
            vaoThang: true, tenDangNhap: "tk.a", shopIdDaLuu: "999");
        // "extension" đã được GiaExtension lo đọc lệnh: nó trả shop 1843718137 cho readShopList; detachDebugger không trả lời.
        var kq = await chay;

        Assert.NotNull(kq.Error);
        Assert.Contains("tài khoản này đã lưu shop id 999", kq.Error);
        Assert.Empty(kq.Shops);
        // Thứ tự gói: đọc shop rồi NHẢ debugger (cửa sổ để lại cho người dùng đăng xuất, không được còn banner gỡ lỗi).
        Assert.Equal(new[] { "readShopList", "detachDebugger" }, b.Ext.Actions.ToArray());
        Assert.Empty(b.ShopListRead); // không ghi DB
        Assert.False(b.Rig.CoLog("Cầu nối lỗi"));
        Assert.True(b.Rig.CoLog("⛔ Đang đăng nhập shop"));
    }

    // ═════════════ 10–12. Lỗi ở cửa vào ═════════════

    [Fact]
    public async Task ReadShopListRong_LoiRieng_KhongOpenShopDetail_KhongGhiDb()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.DanhSachShop.Clear();
        b.Ext.DanhSachShop.Add("[]");

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.NotNull(kq.Error);
        Assert.Contains("shop_info", kq.Error);
        Assert.DoesNotContain("/portal/shop", kq.Error); // câu riêng của kiểu này, không phải câu của picker
        Assert.Equal(0, kq.ShopCount);
        Assert.Equal(0, b.Ext.Dem("openShopDetail"));
        Assert.Empty(b.Results.GetShops(9));
    }

    [Fact]
    public async Task OpenShopDetailBaoLoi_ShopsDoneBangKhong_KemError()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "openShopDetail") { return false; }
            await b.Rig.GuiAsync(new { action = "error", message = "không đọc được shop_info ở tab banhang (code=190000001) — có thể chưa đăng nhập" });
            return true;
        };

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.Equal(0, kq.ShopsDone);
        Assert.NotNull(kq.Error);
        Assert.False(kq.KhacShopDaLuu); // lỗi shop thường: vòng sau còn có thể khỏi — KHÔNG dừng hẳn phiên
        Assert.Contains("tk.a", kq.Error);
        Assert.Contains("code=190000001", kq.Error);
        Assert.Equal(1, b.Ext.Dem("openShopDetail")); // lỗi không phải cầu nối ⇒ không thử lại
    }

    [Fact]
    public async Task GotoSellerHomeCaptcha_TraCaptcha_KhongReadShopList()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "gotoSellerHome") { return false; }
            await b.Rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify" });
            return true;
        };

        var kq = await b.Phien.RunAllShopsAsync(Ban.Login());

        Assert.True(kq.Captcha);
        Assert.Equal(0, kq.ShopsDone);
        Assert.Equal(0, b.Ext.Dem("readShopList"));
        Assert.Equal(0, b.Ext.Dem("openShopDetail"));
    }

    // ═════════════ 13. Huỷ giữa lúc chờ đăng nhập ═════════════

    [Fact]
    public async Task HuyGiuaLucChoDangNhap_OperationCanceledThoatRa()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.Chen = (a, lan, g) => Task.FromResult(a == "gotoSellerHome"); // extension KHÔNG bao giờ trả lời: người dùng chưa đăng nhập
        using var cts = new CancellationTokenSource();

        var chay = b.Phien.RunAllShopsAsync(Ban.Login(), cts.Token);
        await Task.Delay(700);
        Assert.False(chay.IsCompleted); // đang đứng chờ
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chay);
        Assert.Equal(0, b.Ext.Dem("readShopList"));
    }

    // ═════════════ Subaccount không bị đụng ═════════════

    [Fact]
    public async Task Subaccount_MotShopHong_VongVanKhongBaoLoi_NhanhCuGiuNguyen()
    {
        // V1 CHỈ áp cho kiểu vào thẳng (một shop duy nhất). Subaccount nhiều shop: shop hỏng lẻ tẻ là chuyện thường, vòng vẫn Error = null.
        await using var b = await Ban.DungAsync(kieu: KieuDangNhap.Subaccount);
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a == "gotoSellerCentre") { await b.Rig.GuiAsync(new { action = "atSellerCentre" }); return true; }
            if (a == "openShopDetail") { await b.Rig.GuiAsync(new { action = "error", message = "không thấy nút Chi tiết của shop 111" }); return true; }
            return false;
        };
        b.Ext.DanhSachShop.Clear();
        b.Ext.DanhSachShop.Add("""[{"rowKey":"111","name":"Shop Một","login":"shop.mot"}]""");

        var kq = await b.Phien.RunAllShopsAsync(new OrdersLoginParams("sub.a", "mk", null, null));

        Assert.Equal(0, kq.ShopsDone);
        Assert.Null(kq.Error);
    }

    [Fact]
    public async Task Subaccount_VanDiGotoSellerCentre_KhongDirect_KhongGotoSellerHome()
    {
        // Đối chứng của bộ test này: cùng giàn, kiểu subaccount phải đi lối CŨ (phóng tại /account, gotoSellerCentre, lệnh không direct).
        await using var b = await Ban.DungAsync(kieu: KieuDangNhap.Subaccount);
        b.Ext.Chen = async (a, lan, g) =>
        {
            if (a != "gotoSellerCentre") { return false; }
            await b.Rig.GuiAsync(new { action = "atSellerCentre" });
            return true;
        };
        b.Ext.DanhSachShop.Clear();
        b.Ext.DanhSachShop.Add("""[{"rowKey":"111","name":"Shop Một","login":"shop.mot"}]""");

        var kq = await b.Phien.RunAllShopsAsync(new OrdersLoginParams("sub.a", "mk", null, null));

        Assert.Equal(1, kq.ShopsDone);
        Assert.Equal(new[] { "gotoSellerCentre", "readShopList", "openShopDetail", "readToShip", "syncOrders", "readProductCount", "closeShopTab" },
            b.Ext.Actions.ToArray());
        Assert.DoesNotContain(b.Ext.Goi, g => g.Contains("direct"));
        Assert.Contains("""{"action":"closeShopTab"}""", b.Ext.Goi); // gói closeShopTab của subaccount KHÔNG đổi một byte (không shopId)
        Assert.StartsWith(ShopeeLoginService.SubaccountAccountUrl, Assert.Single(b.UrlPhongTrinhDuyet));
        Assert.Equal("shop.mot", Assert.Single(b.SyncGoi).ShopLogin);
    }
}
