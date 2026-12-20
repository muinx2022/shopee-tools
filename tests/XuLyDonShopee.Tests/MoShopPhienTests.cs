using System.Collections.Concurrent;
using System.Text.Json;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b><c>OrdersBridgeSession.MoShopAsync</c> chạy THẬT</b> (phiên → <c>MoDenDanhSachShopAsync</c> → S3/S4) trên <see cref="BridgeTestRig"/>: <see cref="OrdersBridgeSession.DungChoTest"/> chỉ thay hàm
/// phóng trình duyệt (KHÔNG Brave — nó chỉ báo <c>ready</c>), mọi thứ khác là code thật: SSO / vào thẳng, đọc danh sách shop, nhả debugger, bấm "Chi tiết", đọc shop_info, đối chiếu.
/// Khoá <b>chuỗi lệnh TOÀN LƯỢT</b> và chỗ NỐI giữa "Mở list shop" cũ với nửa S3 mới (<c>MoShopSauPickerTests</c> đo riêng từng nhánh S3).
/// <para>Không đi nhánh "đăng nhập lại bằng Playwright" (sẽ mở trình duyệt thật): lượt SSO luôn thành công hoặc captcha.</para>
/// </summary>
public class MoShopPhienTests
{
    private const string BangShop =
        """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"},{"rowKey":"123","name":"Shop A","login":"shop.a"}]""";

    private sealed class GiaExt : IAsyncDisposable
    {
        private readonly BridgeTestRig _rig;
        private readonly CancellationTokenSource _dung = new();
        public ConcurrentQueue<JsonElement> Lenh { get; } = new();
        public Dictionary<string, Func<JsonElement, Task>> TraLoi { get; } = new();
        public string[] Actions => Lenh.Select(l => l.GetProperty("action").GetString()!).ToArray();

        public GiaExt(BridgeTestRig rig) { _rig = rig; _ = Task.Run(VongAsync); }

        private async Task VongAsync()
        {
            try
            {
                while (!_dung.IsCancellationRequested)
                {
                    using var doc = await _rig.NhanLenhAsync(TimeSpan.FromMinutes(5), boQuaPing: true);
                    var g = doc.RootElement.Clone();
                    Lenh.Enqueue(g);
                    if (TraLoi.TryGetValue(g.GetProperty("action").GetString()!, out var tra)) { await tra(g); }
                }
            }
            catch { /* rig đóng */ }
        }

        public ValueTask DisposeAsync() { try { _dung.Cancel(); } catch { } return ValueTask.CompletedTask; }
    }

    private sealed class Ban : IAsyncDisposable
    {
        public BridgeTestRig Rig = null!;
        public GiaExt Ext = null!;
        public OrdersBridgeSession Phien = null!;
        public List<string> Url { get; } = new();
        public List<IReadOnlyList<ShopListItem>> ShopListRead { get; } = new();
        public List<string> TienDo { get; } = new();
        public string ThuMuc = Path.Combine(Path.GetTempPath(), "xlds_moshop_" + Guid.NewGuid().ToString("N"));

        public static async Task<Ban> DungAsync()
        {
            var b = new Ban { Rig = await BridgeTestRig.StartAsync() };
            b.Ext = new GiaExt(b.Rig);
            b.Phien = new OrdersBridgeSession(b.ThuMuc, b.Rig.Log, onShopListRead: s => b.ShopListRead.Add(s));
            b.Phien.TuyChonXacMinh = new TuyChonXacMinhShop(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(900), TimeSpan.FromMilliseconds(250));
            b.Phien.DungChoTest(b.Rig.Channel,
                launcher: url => { b.Url.Add(url); _ = b.Rig.GuiAsync(new { action = "ready" }); return null; });
            return b;
        }

        public async ValueTask DisposeAsync()
        {
            await Ext.DisposeAsync();
            try { Phien.Dispose(); } catch { }
            await Rig.DisposeAsync();
            try { Directory.Delete(ThuMuc, true); } catch { }
        }

        public async Task ChoLenhAsync(int n)
        {
            var han = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < han && (Ext.Lenh.Count < n || (Ext.Actions.Contains("readSyncShop") && Ext.Actions[^1] != "detachDebugger"))) { await Task.Delay(15); }
            await Task.Delay(150);   // dư một nhịp để bắt lệnh THỪA
        }
    }

    private static string[] Gon(string[] actions)
    {
        var ds = new List<string>();
        foreach (var a in actions) { if (ds.Count == 0 || ds[^1] != a) { ds.Add(a); } }
        return ds.ToArray();
    }

    private static Task ProductShop(BridgeTestRig rig, JsonElement lenh, long id, string ten)
        => rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"productShop\",\"token\":\"" + lenh.GetProperty("token").GetString()
                            + "\",\"data\":{\"ok\":true,\"shopId\":" + id + ",\"shopName\":\"" + ten + "\"}}");

    private static void KichBanSubacc(Ban b, long shopIdThat = 123)
    {
        b.Ext.TraLoi["gotoSellerCentre"] = _ => b.Rig.GuiAsync(new { action = "atSellerCentre" });
        b.Ext.TraLoi["readShopList"] = _ => b.Rig.GuiAsync(new { action = "pageData", kind = "shopList", data = BangShop });
        b.Ext.TraLoi["openShopDetail"] = _ => b.Rig.GuiAsync(new { action = "shopOpened" });
        b.Ext.TraLoi["readSyncShop"] = l => ProductShop(b.Rig, l, shopIdThat, "Shop A");
        b.Ext.TraLoi["closeShopTab"] = _ => b.Rig.GuiAsync(new { action = "shopTabClosed", ok = true });
    }

    private static readonly OrdersLoginParams LoginSub = new("sub.a", "p", null, null);

    // ═════════════ qua tài khoản phụ ═════════════

    [Fact]
    public async Task Subacc_Ok_ChuoiLenhToanLuot_NhaDebuggerHaiLan_NapProductMan_BanDanhSachShopMotLan()
    {
        await using var b = await Ban.DungAsync();
        KichBanSubacc(b);

        var kq = await b.Phien.MoShopAsync(LoginSub, 123, "shop.a", b.TienDo.Add);
        await b.ChoLenhAsync(6);

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Equal(2, b.Ext.Actions.Count(a => a == "readSyncShop"));        // X6: hai lần đọc liên tiếp
        // sạch trước (SSO, không Playwright) → đọc picker → NHẢ → bấm Chi tiết → đọc shop_info → NHẢ lần hai (tab shop cũng bị gắn debugger)
        Assert.Equal(new[] { "gotoSellerCentre", "readShopList", "detachDebugger", "openShopDetail", "readSyncShop", "detachDebugger" }, Gon(b.Ext.Actions));
        Assert.Single(b.Url);                                                       // một lượt phóng, tại /account của subaccount
        Assert.StartsWith(ShopeeLoginService.SubaccountAccountUrl, b.Url[0]);
        Assert.Equal(new[] { true }, b.Phien.LanPhongNapProductMan);                // Brave của lượt "Mở shop" có nạp Product Man
        var danhSach = Assert.Single(b.ShopListRead);                               // danh sách đã đổ vào lưới Shops ĐÚNG MỘT lần (như "Mở list shop")
        Assert.Equal(2, danhSach.Count);
        Assert.Equal("123", b.Ext.Lenh.First(l => l.GetProperty("action").GetString() == "openShopDetail").GetProperty("shopId").GetString());
        Assert.NotEmpty(b.TienDo);
    }

    [Fact]
    public async Task Subacc_WrongShop_DongTabShopThat_ChuoiLenhCoCloseShopTab_TruocDetachCuoi()
    {
        await using var b = await Ban.DungAsync();
        KichBanSubacc(b, shopIdThat: 999);

        var kq = await b.Phien.MoShopAsync(LoginSub, 123, "shop.a", null);
        await b.ChoLenhAsync(7);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);
        Assert.Equal(new[] { "gotoSellerCentre", "readShopList", "detachDebugger", "openShopDetail", "readSyncShop", "closeShopTab", "detachDebugger" }, Gon(b.Ext.Actions));
    }

    [Fact]
    public async Task Subacc_ChiTietKhongBamDuoc_ToSang_Highlighted_RoiDetach()
    {
        await using var b = await Ban.DungAsync();
        KichBanSubacc(b);
        b.Ext.TraLoi["openShopDetail"] = _ => b.Rig.GuiAsync(new { action = "error", message = "chờ 30s chưa thấy tab shop mở" });
        b.Ext.TraLoi["highlightShopRow"] = _ => b.Rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"shopHighlighted\",\"data\":{\"ok\":true,\"reason\":null}}");

        var kq = await b.Phien.MoShopAsync(LoginSub, 123, "shop.a", null);
        await b.ChoLenhAsync(6);

        Assert.Equal(MoShopMa.Highlighted, kq.Code);
        Assert.Equal(new[] { "gotoSellerCentre", "readShopList", "detachDebugger", "openShopDetail", "highlightShopRow", "detachDebugger" }, Gon(b.Ext.Actions));
    }

    [Fact]
    public async Task Subacc_KhongThayDongTrenPicker_AtPicker_KhongBamGi()
    {
        await using var b = await Ban.DungAsync();
        KichBanSubacc(b);

        var kq = await b.Phien.MoShopAsync(LoginSub, 555, "khong.co", null);
        await b.ChoLenhAsync(4);

        Assert.Equal(MoShopMa.AtPicker, kq.Code);
        Assert.Equal(new[] { "gotoSellerCentre", "readShopList", "detachDebugger" }, Gon(b.Ext.Actions));   // y hệt "Mở list shop": dừng ở picker
    }

    [Fact]
    public async Task Subacc_CaptchaLucSso_Captcha_VanNhaDebugger_KhongDocPicker()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.TraLoi["gotoSellerCentre"] = _ => b.Rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify/x" });

        var kq = await b.Phien.MoShopAsync(LoginSub, 123, "shop.a", null);
        await b.ChoLenhAsync(2);

        Assert.Equal(MoShopMa.Captcha, kq.Code);
        Assert.Equal(new[] { "gotoSellerCentre", "detachDebugger" }, Gon(b.Ext.Actions));   // cửa sổ ở lại cho người dùng ⇒ nhả debugger
    }

    [Fact]
    public async Task Huy_GiuaChungChoSso_NemHuy_KhongGuiDetach()
    {
        await using var b = await Ban.DungAsync();    // gotoSellerCentre: im lặng → đang chờ AtSeller
        using var cts = new CancellationTokenSource();

        var chay = b.Phien.MoShopAsync(LoginSub, 123, "shop.a", null, cts.Token);
        await b.ChoLenhAsync(1);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chay);
        await Task.Delay(400);
        Assert.Equal(new[] { "gotoSellerCentre" }, Gon(b.Ext.Actions));   // huỷ = người dùng bấm Dừng: khung đóng cửa sổ
    }

    // ═════════════ vào thẳng ═════════════

    private static readonly OrdersLoginParams LoginThang = new("tk.rieng", "", null, null, KieuDangNhap.VaoThang, null);

    private static void KichBanThang(Ban b, long shopIdThat)
    {
        b.Ext.TraLoi["gotoSellerHome"] = _ => b.Rig.GuiAsync(new { action = "atSellerCentre" });
        b.Ext.TraLoi["readShopList"] = _ => b.Rig.GuiAsync(new
        {
            action = "pageData", kind = "shopList",
            data = "[{\"rowKey\":\"" + shopIdThat + "\",\"name\":\"Shop Riêng\",\"login\":\"\"}]",
        });
    }

    [Fact]
    public async Task VaoThang_DungShop_Ok_ChuoiLenhNhuMoListShop_CoDirect_TienDoChoDangNhap()
    {
        await using var b = await Ban.DungAsync();
        KichBanThang(b, 123);

        var kq = await b.Phien.MoShopAsync(LoginThang, 123, null, b.TienDo.Add);
        await b.ChoLenhAsync(3);

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Equal(new[] { "gotoSellerHome", "readShopList", "detachDebugger" }, Gon(b.Ext.Actions));   // KHÔNG bấm Chi tiết (không có picker)
        Assert.True(b.Ext.Lenh.First(l => l.GetProperty("action").GetString() == "readShopList").GetProperty("direct").GetBoolean());
        Assert.Single(b.Url);
        Assert.StartsWith(ShopeeLoginService.SellerHomeUrl, b.Url[0]);   // mở thẳng banhang, không qua subaccount
        Assert.Contains(b.TienDo, t => t.Contains("ĐANG CHỜ BẠN tự đăng nhập"));   // progress "chờ đăng nhập" tới client Product Man
        Assert.Equal(new[] { true }, b.Phien.LanPhongNapProductMan);
    }

    [Fact]
    public async Task VaoThang_ShopKhac_WrongShop_KhongDongGi_Detach()
    {
        await using var b = await Ban.DungAsync();
        KichBanThang(b, 999);

        var kq = await b.Phien.MoShopAsync(LoginThang, 123, null, null);
        await b.ChoLenhAsync(3);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);
        Assert.Contains("999", kq.Message);
        Assert.Equal(new[] { "gotoSellerHome", "readShopList", "detachDebugger" }, Gon(b.Ext.Actions));
    }

    [Fact]
    public async Task VaoThang_DaLuuShopIdKhac_WrongShop_KhongGhiDb()
    {
        await using var b = await Ban.DungAsync();
        KichBanThang(b, 999);

        // shop_id đã lưu = 123 (hoặc VM ép = shop yêu cầu): shop đăng nhập 999 bị phiên TỪ CHỐI trước khi bắn onShopListRead ⇒ không ghim shop sai
        var kq = await b.Phien.MoShopAsync(LoginThang with { ShopIdDaLuu = "123" }, 123, null, null);
        await b.ChoLenhAsync(3);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);
        Assert.Empty(b.ShopListRead);
        Assert.Equal("detachDebugger", b.Ext.Actions[^1]);
    }

    [Fact]
    public async Task VaoThang_KhongDocDuocShopInfo_OpenedUnverified()
    {
        await using var b = await Ban.DungAsync();
        b.Ext.TraLoi["gotoSellerHome"] = _ => b.Rig.GuiAsync(new { action = "atSellerCentre" });
        b.Ext.TraLoi["readShopList"] = _ => b.Rig.GuiAsync(new { action = "pageData", kind = "shopList", data = "[]" });

        var kq = await b.Phien.MoShopAsync(LoginThang, 123, null, null);
        await b.ChoLenhAsync(3);

        Assert.Equal(MoShopMa.OpenedUnverified, kq.Code);
        Assert.Equal("detachDebugger", b.Ext.Actions[^1]);
    }

    // ═════════════ lỗi bất ngờ ═════════════

    [Fact]
    public async Task LoiBatNgo_ThanhKetQuaError_KhongNemRaNgoai()
    {
        await using var b = await Ban.DungAsync();
        // launcher ném: phiên bắt trong SsoVePickerAsync → đường "bản sạch lỗi" → Playwright?? KHÔNG — dùng tài khoản vào thẳng, nơi lỗi mở trình duyệt trả thẳng lỗi (không Playwright).
        b.Phien.DungChoTest(b.Rig.Channel, launcher: _ => throw new InvalidOperationException("không phóng nổi"));

        var kq = await b.Phien.MoShopAsync(LoginThang, 123, null, null);

        Assert.Equal(MoShopMa.Error, kq.Code);
        Assert.Contains("không phóng nổi", kq.Message);
    }

    // ═════════════ X7 — câu nói về cửa sổ chỉ đúng khi còn Process SỐNG ═════════════

    [Fact]
    public async Task X7_KhongConProcess_CaptchaKhongNoiCuaSoDeNguyen_CuaSoConMoFalse()
    {
        await using var b = await Ban.DungAsync();      // launcher giả trả Process = null
        b.Ext.TraLoi["gotoSellerCentre"] = _ => b.Rig.GuiAsync(new { action = "captcha", message = "x" });

        var kq = await b.Phien.MoShopAsync(LoginSub, 123, "shop.a", null);

        Assert.Equal(MoShopMa.Captcha, kq.Code);
        Assert.False(kq.CuaSoConMo);
        Assert.DoesNotContain("cửa sổ Brave để nguyên", kq.Message);
        Assert.DoesNotContain("trong đó", kq.Message);
    }

    [Fact]
    public async Task X7_ConProcessSong_CaptchaNoiCuaSoDeNguyen_CuaSoConMoTrue()
    {
        var tienTrinh = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe", Arguments = "/c ping -n 60 127.0.0.1", CreateNoWindow = true, UseShellExecute = false,
        })!;
        try
        {
            await using var b = await Ban.DungAsync();
            b.Phien.DungChoTest(b.Rig.Channel, launcher: url => { _ = b.Rig.GuiAsync(new { action = "ready" }); return tienTrinh; });
            b.Ext.TraLoi["gotoSellerCentre"] = _ => b.Rig.GuiAsync(new { action = "captcha", message = "x" });

            var kq = await b.Phien.MoShopAsync(LoginSub, 123, "shop.a", null);

            Assert.Equal(MoShopMa.Captcha, kq.Code);
            Assert.True(kq.CuaSoConMo);
            Assert.Contains("cửa sổ Brave để nguyên", kq.Message);
        }
        finally
        {
            try { if (!tienTrinh.HasExited) { tienTrinh.Kill(entireProcessTree: true); } } catch { }
            tienTrinh.Dispose();
        }
    }

    [Fact]
    public async Task X7_AtPickerKhongThayDong_KhongConProcess_KhongNoiCuaSoDeOPicker()
    {
        await using var b = await Ban.DungAsync();
        KichBanSubacc(b);

        var kq = await b.Phien.MoShopAsync(LoginSub, 555, "khong.co", null);

        Assert.Equal(MoShopMa.AtPicker, kq.Code);
        Assert.DoesNotContain("cửa sổ để ở", kq.Message);
    }
}
