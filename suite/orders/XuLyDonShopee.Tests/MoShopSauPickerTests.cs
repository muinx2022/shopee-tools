using System.Collections.Concurrent;
using System.Text.Json;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>S3 + S4 của "Mở shop"</b> trên CẦU NỐI THẬT (<see cref="BridgeTestRig"/>: kênh WS loopback cổng trống + một "extension" giả — không Brave, không cổng 47821, không Shopee):
/// mọi nhánh của <see cref="OrdersBridgeSession.MoShopSauPickerAsync"/> (ok · wrong-shop đóng tab · opened-unverified · captcha · highlighted · at-picker · không thấy dòng · huỷ)
/// và <b>chuỗi lệnh gửi xuống extension</b> ở từng nhánh, đặc biệt: <c>detachDebugger</c> LUÔN là lệnh cuối ở mọi lối ra để cửa sổ ở lại (trừ huỷ — khung đóng cửa sổ).
/// </summary>
public class MoShopSauPickerTests
{
    private const long IdShop = 123;

    private static readonly IReadOnlyList<ShopListItem> Picker =
    [
        new ShopListItem("111", "Shop Một", "shop.mot"),
        new ShopListItem("123", "Shop A", "shop.a"),
        new ShopListItem("333", "Shop Ba", "shop.ba"),
    ];

    /// <summary>"Extension" giả: ghi lại MỌI lệnh nhận được theo thứ tự, trả lời theo kịch bản của từng test.</summary>
    private sealed class GiaExt : IAsyncDisposable
    {
        private readonly BridgeTestRig _rig;
        private readonly CancellationTokenSource _dung = new();
        private readonly Task _vong;
        public ConcurrentQueue<JsonElement> Lenh { get; } = new();

        public Func<JsonElement, Task>? OpenShopDetail { get; set; }
        public Func<JsonElement, Task>? ReadSyncShop { get; set; }
        public Func<JsonElement, Task>? CloseShopTab { get; set; }
        public Func<JsonElement, Task>? HighlightShopRow { get; set; }

        public GiaExt(BridgeTestRig rig)
        {
            _rig = rig;
            _vong = Task.Run(VongAsync);
        }

        public string[] Actions => Lenh.Select(l => l.GetProperty("action").GetString()!).ToArray();

        public JsonElement LenhDau(string action) => Lenh.First(l => l.GetProperty("action").GetString() == action);

        private async Task VongAsync()
        {
            try
            {
                while (!_dung.IsCancellationRequested)
                {
                    using var doc = await _rig.NhanLenhAsync(TimeSpan.FromMinutes(5), boQuaPing: true);
                    var g = doc.RootElement.Clone();
                    Lenh.Enqueue(g);
                    var tra = g.GetProperty("action").GetString() switch
                    {
                        "openShopDetail" => OpenShopDetail,
                        "readSyncShop" => ReadSyncShop,
                        "closeShopTab" => CloseShopTab,
                        "highlightShopRow" => HighlightShopRow,
                        _ => null,   // detachDebugger: extension cố ý không trả lời
                    };
                    if (tra is not null) { await tra(g); }
                }
            }
            catch { /* rig đóng */ }
        }

        public ValueTask DisposeAsync()
        {
            try { _dung.Cancel(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    private static Task ShopOpened(BridgeTestRig rig) => rig.GuiAsync(new { action = "shopOpened" });

    private static Task ShopInfo(BridgeTestRig rig, JsonElement lenh, long id, string ten)
        => rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"productShop\",\"token\":\"" + lenh.GetProperty("token").GetString()
                            + "\",\"data\":{\"ok\":true,\"shopId\":" + id + ",\"shopName\":\"" + ten + "\"}}");

    private static Task ShopInfoLoi(BridgeTestRig rig, JsonElement lenh, string loai)
        => rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"productShop\",\"token\":\"" + lenh.GetProperty("token").GetString()
                            + "\",\"data\":{\"ok\":false,\"loai\":\"" + loai + "\",\"error\":\"lỗi " + loai + "\"}}");

    private static Task ToSang(BridgeTestRig rig, bool ok)
        => rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"shopHighlighted\",\"data\":{\"ok\":" + (ok ? "true" : "false") + ",\"reason\":" + (ok ? "null" : "\"không thấy dòng\"") + "}}");

    /// <summary>Nhịp xác minh X6 rút ngắn cho test (production 1,5s / 12s / 5s — khoá riêng ở <c>TuyChonXacMinhShop_MacDinh_DungSoLieuPlan</c>).</summary>
    private static readonly TuyChonXacMinhShop XmNgan = new(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(900), TimeSpan.FromMilliseconds(250));

    /// <summary>Gộp các lệnh LIÊN TIẾP trùng nhau (X6 đọc shop_info nhiều lần) để so chuỗi lệnh theo hình dạng.</summary>
    private static string[] Gon(string[] actions)
    {
        var ds = new List<string>();
        foreach (var a in actions) { if (ds.Count == 0 || ds[^1] != a) { ds.Add(a); } }
        return ds.ToArray();
    }

    private sealed class Ket
    {
        public readonly List<string> TienDo = new();
        public int SoLanDongTab;
        public KetQuaVePicker DongTabTra = KetQuaVePicker.VeDuoc;
    }

    private static Task<KetQuaMoShop> Chay(BridgeTestRig rig, Ket k, long id = IdShop, string? nhan = "shop.a",
        IReadOnlyList<ShopListItem>? shops = null, CancellationToken ct = default, TimeSpan? hanDocShop = null, TimeSpan? hanTo = null)
        => OrdersBridgeSession.MoShopSauPickerAsync(
            rig.Channel, c => { k.SoLanDongTab++; return Task.FromResult(k.DongTabTra); }, shops ?? Picker, id, nhan, rig.Log, m => k.TienDo.Add(m), ct,
            hanDocShop ?? TimeSpan.FromSeconds(10), hanTo ?? TimeSpan.FromSeconds(10), tuyChonXacMinh: XmNgan);

    /// <summary>Chờ tới khi extension giả đã nhận đủ <paramref name="n"/> lệnh (lệnh detach bay SAU khi hàm trả kết quả nên phải chờ).</summary>
    private static async Task ChoLenhAsync(GiaExt ext, int n)
    {
        var han = DateTime.UtcNow.AddSeconds(60);
        // X6: số lần readSyncShop thay đổi theo nhịp ⇒ khi đã có readSyncShop thì chờ tới lệnh detach CUỐI (lệnh cuối của mọi lối ra) thay vì đếm lệnh.
        while (DateTime.UtcNow < han && (ext.Lenh.Count < n || (ext.Actions.Contains("readSyncShop") && ext.Actions[^1] != "detachDebugger"))) { await Task.Delay(15); }
        Assert.True(ext.Lenh.Count >= n, "extension giả chưa nhận đủ lệnh: " + string.Join(",", ext.Actions));
        await Task.Delay(120);   // dư một nhịp để bắt lệnh THỪA (nếu code gửi thêm)
    }

    // ═════════════ ok ═════════════

    [Fact]
    public async Task Ok_ShopIdKhop_ChuoiLenh_Open_ReadSyncShop_DetachCuoi()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 123, "Shop A");
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Contains("Shop A", kq.Message);
        Assert.Equal(new[] { "openShopDetail", "readSyncShop", "readSyncShop", "detachDebugger" }, ext.Actions);   // X6: HAI lần đọc shop_info liên tiếp mới ok; đúng thứ tự, không đóng tab, detach CUỐI
        Assert.Equal("123", ext.LenhDau("openShopDetail").GetProperty("shopId").GetString());
        Assert.False(ext.LenhDau("openShopDetail").TryGetProperty("direct", out _));   // lối subaccount: bấm thật, không cờ direct
        Assert.Equal(0, k.SoLanDongTab);
        Assert.NotEmpty(k.TienDo);
    }

    [Fact]
    public async Task Ok_DongTimTheoRowKey_KhongTheoNhan_KhiRowKeyKhop()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 111, "Shop Một");
        // nhãn trỏ tới shop BA nhưng rowKey 111 khớp shop yêu cầu → mở rowKey 111
        var kq = await Chay(rig, new Ket(), id: 111, nhan: "shop.ba");
        await ChoLenhAsync(ext, 3);
        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Equal("111", ext.LenhDau("openShopDetail").GetProperty("shopId").GetString());
    }

    [Fact]
    public async Task DuongLuiTheoNhan_RowKeyKhongKhop_NhanDuyNhat_MoDongDo_DoiChieuVoiShopYeuCau()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 777, "Shop Bảy");   // dòng "shop.a" (rowKey 123) thật ra là shop 777
        var k = new Ket();
        var shops = new[] { new ShopListItem("123", "Shop A", "shop.a"), new ShopListItem("222", "Hai", "shop.hai") };

        // yêu cầu shop 777; picker không có rowKey 777 → theo NHÃN "SHOP.A" (bỏ hoa thường) → mở rowKey 123 → shop_info nói 777 → khớp yêu cầu → ok
        var kq = await Chay(rig, k, id: 777, nhan: "SHOP.A", shops: shops);
        await ChoLenhAsync(ext, 3);
        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Equal("123", ext.LenhDau("openShopDetail").GetProperty("shopId").GetString());
    }

    // ═════════════ wrong-shop ═════════════

    [Fact]
    public async Task WrongShop_ShopInfoKhac_DongTabShop_RoiDetach_KhongDeNguoiDungDungTrongShopSai()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 999, "Shop Lạ");
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);
        Assert.Contains("999", kq.Message);
        Assert.Contains("Đã đóng tab shop", kq.Message);
        Assert.Equal(1, k.SoLanDongTab);                                                         // ĐÃ đóng tab shop sai — đột biến 'bỏ đóng tab' đỏ ở đây
        Assert.Equal(new[] { "openShopDetail", "readSyncShop", "detachDebugger" }, Gon(ext.Actions)); // (đóng tab đi qua DongTabShopAsync tiêm vào, không phải lệnh giả)
    }

    [Fact]
    public async Task WrongShop_DongTabBangDongTabShopAsyncThat_CoLenhCloseShopTab_TruocDetach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 999, "Shop Lạ");
        ext.CloseShopTab = _ => rig.GuiAsync(new { action = "shopTabClosed", ok = true });
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, "Thanh Hóa", null, null, null, null, null, null);

        var kq = await OrdersBridgeSession.MoShopSauPickerAsync(rig.Channel, c => flow.DongTabShopAsync(c), Picker, IdShop, "shop.a",
            rig.Log, null, default, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), tuyChonXacMinh: XmNgan);
        await ChoLenhAsync(ext, 4);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);
        Assert.Contains("Đã đóng tab shop", kq.Message);
        Assert.Equal(new[] { "openShopDetail", "readSyncShop", "closeShopTab", "detachDebugger" }, Gon(ext.Actions));
    }

    [Fact]
    public async Task WrongShop_DongTabKhongDuoc_NoiThangDungThaoTac()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 999, "Shop Lạ");
        var k = new Ket { DongTabTra = KetQuaVePicker.PickerHong };

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);          // vẫn wrong-shop, không phải ok
        Assert.Contains("KHÔNG đóng được tab shop", kq.Message);
        Assert.Equal("detachDebugger", ext.Actions[^1]);
    }

    [Fact]
    public async Task WrongShop_DongTabNemLoi_VanTraWrongShop_VanDetach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 999, "Shop Lạ");

        var kq = await OrdersBridgeSession.MoShopSauPickerAsync(rig.Channel,
            _ => throw new InvalidOperationException("cầu nối chết"), Picker, IdShop, "shop.a", rig.Log, null, default,
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), tuyChonXacMinh: XmNgan);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);
        Assert.Equal("detachDebugger", ext.Actions[^1]);
    }

    // ═════════════ opened-unverified ═════════════

    [Theory]
    [InlineData("khac")]
    [InlineData("doc-thieu")]
    [InlineData("dang-nhap")]
    [InlineData("mat-tab")]
    public async Task OpenedUnverified_KhongDocDuocShopInfo_KhongDongTab(string loai)
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfoLoi(rig, l, loai);
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.OpenedUnverified, kq.Code);
        Assert.True(MoShopMa.LaThanhCong(kq.Code));
        Assert.Equal(0, k.SoLanDongTab);   // không chắc nó sai thì không đóng: người dùng tự kiểm
        Assert.Equal("detachDebugger", ext.Actions[^1]);
    }

    [Fact]
    public async Task OpenedUnverified_ExtensionImLang_HetHanDocShop()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);   // readSyncShop: im lặng
        var k = new Ket();

        var kq = await Chay(rig, k, hanDocShop: TimeSpan.FromMilliseconds(300));
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.OpenedUnverified, kq.Code);
        Assert.Equal("detachDebugger", ext.Actions[^1]);
    }

    // ═════════════ captcha ═════════════

    [Fact]
    public async Task Captcha_KhiBamChiTiet_KhongThuTiep_VanDetach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify/x" });
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 2);

        Assert.Equal(MoShopMa.Captcha, kq.Code);
        Assert.False(kq.Code == MoShopMa.Ok);
        Assert.Equal(new[] { "openShopDetail", "detachDebugger" }, Gon(ext.Actions));   // KHÔNG highlight, KHÔNG readSyncShop sau captcha
    }

    [Fact]
    public async Task Captcha_KhiDocShopInfo_LoaiCaptcha()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfoLoi(rig, l, "captcha");

        var kq = await Chay(rig, new Ket());
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Captcha, kq.Code);
        Assert.Equal("detachDebugger", ext.Actions[^1]);
    }

    [Fact]
    public async Task Captcha_KhiToSang_KhongBaoHighlighted()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => rig.GuiAsync(new { action = "error", message = "chờ 30s chưa thấy tab shop mở" });
        ext.HighlightShopRow = _ => rig.GuiAsync(new { action = "captcha", message = "verify" });

        var kq = await Chay(rig, new Ket());
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Captcha, kq.Code);
        Assert.Equal("detachDebugger", ext.Actions[^1]);
    }

    // ═════════════ highlighted / at-picker ═════════════

    [Fact]
    public async Task Highlighted_BamKhongDuoc_ToSangDuoc_ChuoiLenhDung_VaDetach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => rig.GuiAsync(new { action = "error", message = "không thấy nút Chi tiết của shop 123" });
        ext.HighlightShopRow = _ => ToSang(rig, true);
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Highlighted, kq.Code);
        Assert.True(MoShopMa.LaThanhCong(kq.Code));
        Assert.Equal(new[] { "openShopDetail", "highlightShopRow", "detachDebugger" }, Gon(ext.Actions));
        Assert.Equal("123", ext.LenhDau("highlightShopRow").GetProperty("rowKey").GetString());
        Assert.Contains("không thấy nút Chi tiết", kq.Message);   // nói lý do không bấm được
        Assert.Equal(0, k.SoLanDongTab);
    }

    [Fact]
    public async Task AtPicker_ToSangKhongDuoc_OkFalse()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => rig.GuiAsync(new { action = "error", message = "chờ 30s chưa thấy tab shop mở" });
        ext.HighlightShopRow = _ => ToSang(rig, false);

        var kq = await Chay(rig, new Ket());
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.AtPicker, kq.Code);
        Assert.False(MoShopMa.LaThanhCong(kq.Code));
        Assert.Equal(new[] { "openShopDetail", "highlightShopRow", "detachDebugger" }, Gon(ext.Actions));
    }

    [Fact]
    public async Task AtPicker_ToSangImLang_HetHan_VanDetach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => rig.GuiAsync(new { action = "error", message = "không đọc được toạ độ nút Chi tiết" });

        var kq = await Chay(rig, new Ket(), hanTo: TimeSpan.FromMilliseconds(300));
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.AtPicker, kq.Code);
        Assert.Equal("detachDebugger", ext.Actions[^1]);
    }

    [Fact]
    public async Task AtPicker_ToSangNhanGoiError_KhongNemRaNgoai()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => rig.GuiAsync(new { action = "error", message = "không thấy nút Chi tiết" });
        ext.HighlightShopRow = _ => rig.GuiAsync(new { action = "error", message = "bản extension cũ" });   // phòng extension cũ gửi error

        var kq = await Chay(rig, new Ket());
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.AtPicker, kq.Code);
        Assert.Equal("detachDebugger", ext.Actions[^1]);
    }

    // ═════════════ không có dòng để mở ═════════════

    [Fact]
    public async Task KhongThayDong_AtPicker_KhongGuiLenhNao()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        var k = new Ket();

        var kq = await Chay(rig, k, id: 555, nhan: "khong.co");
        await Task.Delay(300);

        Assert.Equal(MoShopMa.AtPicker, kq.Code);
        Assert.Empty(ext.Lenh);                 // không bấm, không tô sáng, không nhả (MoDenDanhSachShopAsync đã nhả lúc đọc picker)
        Assert.Contains("3 shop", kq.Message);
    }

    [Fact]
    public async Task NhanTrungNhieuDong_KhongDoan_AtPicker()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        var shops = new[] { new ShopListItem("1", "A", "trung"), new ShopListItem("2", "B", "TRUNG") };

        var kq = await Chay(rig, new Ket(), id: 9, nhan: "trung", shops: shops);
        await Task.Delay(200);

        Assert.Equal(MoShopMa.AtPicker, kq.Code);
        Assert.Empty(ext.Lenh);
    }

    // ═════════════ huỷ ═════════════

    [Fact]
    public async Task Huy_GiuaChungChoShopOpened_NemHuy_KhongGuiDetach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);   // openShopDetail: im lặng → hàm đang chờ shopOpened
        using var cts = new CancellationTokenSource();

        var chay = Chay(rig, new Ket(), ct: cts.Token);
        await ChoLenhAsync(ext, 1);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chay);
        await Task.Delay(500);
        Assert.Equal(new[] { "openShopDetail" }, Gon(ext.Actions));   // huỷ = người dùng Dừng: khung đóng cả cửa sổ, không cần nhả debugger
    }

    // ═════════════ pure ═════════════

    [Fact]
    public void TimDongPicker_MaTran()
    {
        // rowKey thắng nhãn
        Assert.Equal("123", OrdersBridgeSession.TimDongPicker(Picker, 123, "shop.ba")!.ShopId);
        // không rowKey → nhãn duy nhất (bỏ hoa thường, cắt trắng)
        Assert.Equal("333", OrdersBridgeSession.TimDongPicker(Picker, 999, "  SHOP.BA ")!.ShopId);
        // nhãn không có / null / trắng
        Assert.Null(OrdersBridgeSession.TimDongPicker(Picker, 999, "khong.co"));
        Assert.Null(OrdersBridgeSession.TimDongPicker(Picker, 999, null));
        Assert.Null(OrdersBridgeSession.TimDongPicker(Picker, 999, "   "));
        // hai dòng cùng rowKey / cùng nhãn: không đoán
        Assert.Null(OrdersBridgeSession.TimDongPicker([new("1", "a", "x"), new("1", "b", "y")], 1, null));
        Assert.Null(OrdersBridgeSession.TimDongPicker([new("1", "a", "x"), new("2", "b", "X")], 9, "x"));
        // dòng không có login: nhãn lùi về ShopId (đúng NhanShop)
        Assert.Equal("5", OrdersBridgeSession.TimDongPicker([new("5", "Tên", "")], 9, "5")!.ShopId);
    }

    [Fact]
    public void DoiChieuShopVaoThang_S4()
    {
        var shop = new[] { new ShopListItem("123", "Shop A", "tk") };
        var ok = OrdersBridgeSession.DoiChieuShopVaoThang(shop, 123);
        Assert.Equal(MoShopMa.Ok, ok.Code);

        var sai = OrdersBridgeSession.DoiChieuShopVaoThang(shop, 124);
        Assert.Equal(MoShopMa.WrongShop, sai.Code);
        Assert.Contains("123", sai.Message); Assert.Contains("124", sai.Message);

        // không đọc được shop_info (danh sách rỗng / dòng không có id) → opened-unverified, KHÔNG ok
        Assert.Equal(MoShopMa.OpenedUnverified, OrdersBridgeSession.DoiChieuShopVaoThang([], 123).Code);
        Assert.Equal(MoShopMa.OpenedUnverified, OrdersBridgeSession.DoiChieuShopVaoThang([new("", "x", "y")], 123).Code);

        // shop_id lưu có khoảng trắng vẫn so đúng
        Assert.Equal(MoShopMa.Ok, OrdersBridgeSession.DoiChieuShopVaoThang([new(" 123 ", "Shop A", "tk")], 123).Code);
    }

    [Fact]
    public void PhanLoaiLoiMoDanhSach_MaTran()
    {
        Assert.Equal(MoShopMa.NeedLogin, OrdersBridgeSession.PhanLoaiLoiMoDanhSach(OrdersBridgeSession.TienToLoiSubChuaDangNhap + " (nhập mã?). Bấm lại để thử tiếp."));
        Assert.Equal(MoShopMa.NeedLogin, OrdersBridgeSession.PhanLoaiLoiMoDanhSach(OrdersBridgeSession.TienToLoiVaoThangChuaDangNhap + " trong 15 phút — bấm Chạy lại khi sẵn sàng."));
        Assert.Equal(MoShopMa.WrongShop,
            OrdersBridgeSession.PhanLoaiLoiMoDanhSach(VaoThangBanHang.CauShopKhacDaLuu(new ShopListItem("9", "X", "x"), "8")));
        Assert.Equal(MoShopMa.Error, OrdersBridgeSession.PhanLoaiLoiMoDanhSach("Hết thời gian chờ phản hồi từ extension."));
        Assert.Equal(MoShopMa.Error, OrdersBridgeSession.PhanLoaiLoiMoDanhSach(null));
        Assert.Equal(MoShopMa.Error, OrdersBridgeSession.PhanLoaiLoiMoDanhSach(""));
    }

    [Fact]
    public void DocKetQuaToSang_MaTran()
    {
        Assert.Equal((true, (string?)null), OrdersBridgeSession.DocKetQuaToSang("{\"ok\":true,\"reason\":null}"));
        Assert.Equal((false, "không thấy dòng"), OrdersBridgeSession.DocKetQuaToSang("{\"ok\":false,\"reason\":\"không thấy dòng\"}"));
        Assert.False(OrdersBridgeSession.DocKetQuaToSang("{\"ok\":\"true\"}").Ok);     // chỉ true THẬT
        Assert.False(OrdersBridgeSession.DocKetQuaToSang(null).Ok);
        Assert.False(OrdersBridgeSession.DocKetQuaToSang("rác").Ok);
        Assert.False(OrdersBridgeSession.DocKetQuaToSang("[1]").Ok);
    }

    // ═════════════ X6 — xác minh shop LẶP ═════════════

    /// <summary>Extension giả trả shop_info theo KỊCH BẢN: mỗi lần đọc lấy phần tử kế (hết thì lặp lại phần tử cuối); <c>null</c> = lỗi đọc (loai khac).</summary>
    private static Func<JsonElement, Task> KichBanShopInfo(BridgeTestRig rig, List<long?> cacLan, Action<int>? khiDoc = null)
    {
        var dem = 0;
        return l =>
        {
            var i = Math.Min(dem++, cacLan.Count - 1);
            khiDoc?.Invoke(dem);
            return cacLan[i] is long id ? ShopInfo(rig, l, id, "Shop " + id) : ShopInfoLoi(rig, l, "khac");
        };
    }

    [Fact]
    public async Task X6_Ok_ChiKhiHaiLanLienTiepKhop_PhienChuaChuyen_DocTiep()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        // 999 (phiên cũ, sticky) → 123 → 123: chỉ HAI lần 123 liên tiếp mới ok
        ext.ReadSyncShop = KichBanShopInfo(rig, new() { 999, 123, 123 });
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Equal(3, ext.Actions.Count(a => a == "readSyncShop"));
        Assert.Equal(0, k.SoLanDongTab);
        var tokens = ext.Lenh.Where(l => l.GetProperty("action").GetString() == "readSyncShop").Select(l => l.GetProperty("token").GetString()).ToList();
        Assert.Equal(tokens.Count, tokens.Distinct().Count());   // mỗi lần đọc MỘT token riêng
    }

    [Fact]
    public async Task X6_MotLanKhopRoiLoi_KhongOk_DocTiepToiKhiHaiLanLienTiep()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = KichBanShopInfo(rig, new() { 123, null, 123, 123 });

        var kq = await Chay(rig, new Ket());
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Equal(4, ext.Actions.Count(a => a == "readSyncShop"));   // lần lỗi cắt chuỗi "liên tiếp"
    }

    [Fact]
    public async Task X6_SaiShop_CanHaiLanCungMotIdKhac_VaDaChoDu_RoiMoiDongTab()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = KichBanShopInfo(rig, new() { 999 });
        var k = new Ket();
        var dongHo = System.Diagnostics.Stopwatch.StartNew();

        var kq = await Chay(rig, k);
        dongHo.Stop();
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);
        Assert.Equal(1, k.SoLanDongTab);
        Assert.True(ext.Actions.Count(a => a == "readSyncShop") >= 3, "phải đọc nhiều lần trong lúc CHỜ đủ thời gian — không kết luận sai ở hai lần đầu");
        Assert.True(dongHo.ElapsedMilliseconds >= 250, "chưa đủ ChoKetLuanSai đã kết luận sai — đột biến 'bỏ chờ' đỏ ở đây");
    }

    [Fact]
    public async Task X6_HaiLanSaiNhanhRoiPhienChuyenDung_KhongDongOan()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = KichBanShopInfo(rig, new() { 999, 999, 123, 123 });   // hai lần sai SỚM (< 250ms) rồi phiên chuyển
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Equal(0, k.SoLanDongTab);
    }

    [Fact]
    public async Task X6_HaiIdKhacNhauLuanPhien_KhongChac_OpenedUnverified_KhongDongTab()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = KichBanShopInfo(rig, Enumerable.Range(0, 200).Select(i => (long?)(i % 2 == 0 ? 999 : 888)).ToList());   // luân phiên suốt hạn (danh sách hết thì lặp phần tử cuối nên phải đủ dài)
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.OpenedUnverified, kq.Code);
        Assert.Equal(0, k.SoLanDongTab);
        Assert.Contains("chưa ổn định", kq.Message);
    }

    [Fact]
    public async Task X6_ChiCoMotLanDocDuoc_HetHan_KhongChac_KhongOk()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = KichBanShopInfo(rig, new() { 123, null });   // một lần khớp rồi toàn lỗi

        var kq = await Chay(rig, new Ket());
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.OpenedUnverified, kq.Code);   // MỘT lần khớp không đủ để nói ok
        Assert.False(MoShopMa.Ok == kq.Code);
    }

    [Fact]
    public async Task X6_CaptchaGiuaChung_Captcha_KhongDongTab_VanDetach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        var dem = 0;
        ext.ReadSyncShop = l => ++dem == 1 ? ShopInfo(rig, l, 123, "Shop A") : ShopInfoLoi(rig, l, "captcha");
        var k = new Ket();

        var kq = await Chay(rig, k);
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Captcha, kq.Code);
        Assert.Equal(0, k.SoLanDongTab);
        Assert.Equal("detachDebugger", ext.Actions[^1]);
        Assert.Equal(2, ext.Actions.Count(a => a == "readSyncShop"));
    }

    [Fact]
    public async Task X6_HuyGiuaVongXacMinh_NemHuyNgay_KhongGuiDetach()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        using var cts = new CancellationTokenSource();
        ext.ReadSyncShop = KichBanShopInfo(rig, new() { 999 }, khiDoc: n => { if (n == 2) { cts.Cancel(); } });

        var chay = Chay(rig, new Ket(), ct: cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chay);
        await Task.Delay(300);
        Assert.DoesNotContain("detachDebugger", ext.Actions);          // huỷ = người dùng Dừng: khung đóng cửa sổ
        Assert.DoesNotContain("closeShopTab", ext.Actions);
    }

    [Fact]
    public void X6_Quyet_MaTran()
    {
        static (TimeSpan, KetQuaDocShop) L(int ms, long? id) => (TimeSpan.FromMilliseconds(ms),
            id is long i ? new KetQuaDocShop(true, null, null, i, "n") : new KetQuaDocShop(false, "khac", "lỗi", 0, null));
        var xm = new TuyChonXacMinhShop(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(500));
        KetLuanXacMinhShop Q(params (TimeSpan, KetQuaDocShop)[] lan) => XacMinhShopMoShop.Quyet(lan.Select(x => (x.Item1, x.Item2)).ToList(), 123, xm);

        Assert.Equal(KetLuanXacMinhShop.DocTiep, Q());                                       // chưa có lần nào
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Q(L(0, 123)));                              // một lần khớp: chưa đủ
        Assert.Equal(KetLuanXacMinhShop.DungShop, Q(L(0, 123), L(100, 123)));
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Q(L(0, 123), L(100, null)));                // lần cuối lỗi
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Q(L(0, 123), L(100, 999)));                 // hai id khác nhau
        Assert.Equal(KetLuanXacMinhShop.DungShop, Q(L(0, 999), L(100, 123), L(200, 123)));   // phiên chuyển: chỉ nhìn HAI lần CUỐI
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Q(L(0, 999), L(100, 999)));                 // sai nhưng chưa đủ 500ms kể từ lần ĐẦU
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Q(L(0, 999), L(499, 999)));                 // sát mốc, chưa đủ
        Assert.Equal(KetLuanXacMinhShop.SaiShop, Q(L(0, 999), L(500, 999)));                 // đủ mốc
        Assert.Equal(KetLuanXacMinhShop.SaiShop, Q(L(0, null), L(300, 999), L(600, 999)));   // mốc tính từ lần đọc ĐẦU TIÊN (kể cả lần lỗi)
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Q(L(0, 999), L(600, 888)));                 // hai id sai KHÁC nhau không phải "cùng một shop khác"
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Q(L(0, 999), L(600, 999), L(700, null)));   // lỗi sau cặp sai: phải đọc lại
    }

    // ═════════════ Z5 — dòng chọn theo NHÃN: kết luận ĐÚNG cũng phải qua mốc chờ ═════════════

    [Fact]
    public void Z5_Quyet_ChonTheoNhan_KetLuanDungCungPhaiQuaMocVaHaiLanLienTiep()
    {
        static (TimeSpan, KetQuaDocShop) L(int ms, long? id) => (TimeSpan.FromMilliseconds(ms),
            id is long i ? new KetQuaDocShop(true, null, null, i, "n") : new KetQuaDocShop(false, "khac", "lỗi", 0, null));
        var xm = new TuyChonXacMinhShop(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(500));
        KetLuanXacMinhShop Nhan(params (TimeSpan, KetQuaDocShop)[] lan) => XacMinhShopMoShop.Quyet(lan.Select(x => (x.Item1, x.Item2)).ToList(), 123, xm, chonTheoNhan: true);
        KetLuanXacMinhShop RowKey(params (TimeSpan, KetQuaDocShop)[] lan) => XacMinhShopMoShop.Quyet(lan.Select(x => (x.Item1, x.Item2)).ToList(), 123, xm, chonTheoNhan: false);

        // theo NHÃN: hai lần khớp NGAY chưa đủ — shop_id của phiên trước (sticky) có thể chính là shop yêu cầu
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Nhan(L(0, 123), L(100, 123)));
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Nhan(L(0, 123), L(499, 123)));                 // sát mốc, chưa đủ
        Assert.Equal(KetLuanXacMinhShop.DungShop, Nhan(L(0, 123), L(500, 123)));                // đủ mốc + hai lần liên tiếp
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Nhan(L(0, 123), L(600, null)));                // đủ mốc nhưng lần cuối lỗi: vẫn cần HAI lần liên tiếp
        Assert.Equal(KetLuanXacMinhShop.DocTiep, Nhan(L(0, 123), L(600, 999)));                 // hai id khác nhau
        Assert.Equal(KetLuanXacMinhShop.DungShop, Nhan(L(0, 999), L(100, 123), L(600, 123)));   // mốc tính từ lần ĐẦU TIÊN
        // theo rowKey: như cũ (hai lần khớp là đủ)
        Assert.Equal(KetLuanXacMinhShop.DungShop, RowKey(L(0, 123), L(100, 123)));
        // mặc định (không truyền) = như cũ
        Assert.Equal(KetLuanXacMinhShop.DungShop,
            XacMinhShopMoShop.Quyet(new[] { L(0, 123), L(100, 123) }.Select(x => (x.Item1, x.Item2)).ToList(), 123, xm));
    }

    /// <summary>
    /// Ca nguy hiểm của việc chọn theo NHÃN: dòng bấm nhầm mở shop KHÁC (888) trong khi `shop_info` ngay sau đó còn là của phiên trước — chính shop yêu cầu (777). Hai lần đọc đầu khớp 777 ⇒ bản cũ báo `ok`
    /// (người dùng đứng trong shop sai mà được báo đúng); nay phải đọc tiếp, thấy 888 và báo `wrong-shop`.
    /// </summary>
    [Fact]
    public async Task Z5_TheoNhan_HaiLanDauKhopShopCu_RoiThanhShopKhac_WrongShop_KhongOk()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = KichBanShopInfo(rig, new() { 777, 777, 888 });          // 888 lặp lại mãi sau đó
        var k = new Ket();
        var shops = new[] { new ShopListItem("123", "Shop A", "shop.a"), new ShopListItem("222", "Hai", "shop.hai") };

        var kq = await Chay(rig, k, id: 777, nhan: "shop.a", shops: shops);          // rowKey 777 không có ⇒ chọn theo NHÃN
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.WrongShop, kq.Code);
        Assert.Equal(1, k.SoLanDongTab);
        Assert.True(ext.Actions.Count(a => a == "readSyncShop") >= 3);
    }

    /// <summary>Theo NHÃN mà shop_info ổn định đúng shop yêu cầu: vẫn `ok`, nhưng chỉ sau mốc chờ (không phải sau hai lần đọc đầu).</summary>
    [Fact]
    public async Task Z5_TheoNhan_KhopOnDinh_Ok_NhungChiSauMocCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 777, "Shop Bảy");
        var shops = new[] { new ShopListItem("123", "Shop A", "shop.a") };
        var dongHo = System.Diagnostics.Stopwatch.StartNew();

        var kq = await Chay(rig, new Ket(), id: 777, nhan: "shop.a", shops: shops);
        dongHo.Stop();
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.True(dongHo.ElapsedMilliseconds >= 230, "theo NHÃN mà kết luận ok trước mốc chờ — đột biến 'bỏ chờ khi chọn theo nhãn' đỏ ở đây");
        Assert.True(ext.Actions.Count(a => a == "readSyncShop") >= 3);
    }

    /// <summary>Theo rowKey (cách chính): hai lần khớp là đủ, KHÔNG phải chờ mốc.</summary>
    [Fact]
    public async Task Z5_TheoRowKey_VanOkSauHaiLanDoc_KhongChoMoc()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new GiaExt(rig);
        ext.OpenShopDetail = _ => ShopOpened(rig);
        ext.ReadSyncShop = l => ShopInfo(rig, l, 123, "Shop A");

        var kq = await Chay(rig, new Ket());
        await ChoLenhAsync(ext, 3);

        Assert.Equal(MoShopMa.Ok, kq.Code);
        Assert.Equal(2, ext.Actions.Count(a => a == "readSyncShop"));
    }

    /// <summary>
    /// Z2 — phía C# của hạn: extension (`flow-shop.js`) cho `highlightShopRow` chờ lệnh `openShopDetail` cũ thôi hẳn tối đa 10s + chờ picker 30s + chờ dòng 10s = 50s; hạn chặng tô sáng của C# PHẢI ≥ 60s
    /// (test node `flow-mo-shop-z2.test.mjs` khoá phía extension với đúng con số 60s này). Hạ hạn này xuống là C# bỏ cuộc trước khi extension kịp trả kết quả tô sáng.
    /// </summary>
    [Fact]
    public void Z2_HanChangToSang_DuChoQuangChoLenhCuCuaExtension()
        => Assert.True(OrdersBridgeChannel.ChoChang.HighlightShop >= TimeSpan.FromSeconds(60));

    [Fact]
    public void X6_TuyChonMacDinh_DungSoLieuPlan()
    {
        Assert.Equal(TimeSpan.FromSeconds(1.5), TuyChonXacMinhShop.MacDinh.Nhip);
        Assert.Equal(TimeSpan.FromSeconds(12), TuyChonXacMinhShop.MacDinh.Tran);
        Assert.Equal(TimeSpan.FromSeconds(5), TuyChonXacMinhShop.MacDinh.ChoKetLuanSai);
    }

    // ═════════════ X7 — hai thử phá chưa đỏ ═════════════

    [Fact]
    public void X7_TimDongPicker_TrungRowKey_KhongRoiXuongNhan_DuNhanDuyNhat()
    {
        // hai dòng cùng rowKey 123 + một nhãn DUY NHẤT trỏ tới dòng thứ ba: nhánh "trùng rowKey → null" mà bị bỏ thì rơi xuống nhãn và mở dòng thứ ba (shop khác)
        var shops = new[] { new ShopListItem("123", "A", "x"), new ShopListItem("123", "B", "y"), new ShopListItem("555", "C", "nhan.duy.nhat") };
        Assert.Null(OrdersBridgeSession.TimDongPicker(shops, 123, "nhan.duy.nhat"));
    }
}
