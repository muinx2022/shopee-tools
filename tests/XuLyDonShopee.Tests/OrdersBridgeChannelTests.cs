using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Hợp đồng MESSAGE của cầu nối Đơn hàng, chạy trên <see cref="OrdersBridgeChannel"/> THẬT (WebSocket loopback,
/// cổng trống) với <see cref="BridgeTestRig"/> đóng vai extension — trước đợt này vùng cầu nối KHÔNG có test nào.
/// <list type="bullet">
/// <item><c>captcha</c> → bật cờ + hoàn tất MỌI chặng (fan-out) để phiên thoát nhanh;</item>
/// <item><c>error</c> → CHỈ fault chặng ĐANG chờ, chặng khác để nguyên (fix 1B.3 — chống UnobservedTaskException);</item>
/// <item>hết giờ một chặng KHÔNG làm hỏng kênh: chặng sau vẫn nhận được dữ liệu;</item>
/// <item><c>pageData</c> về đúng chặng theo <c>kind</c>; gửi lệnh khi CHƯA mở cổng thì ném NGAY.</item>
/// </list>
/// </summary>
public class OrdersBridgeChannelTests
{
    // ===== 1. captcha: bật cờ + fan-out mọi chặng =====

    [Fact]
    public async Task Captcha_BatCo_VaHoanTatMoiChangDangCho()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var orders = rig.Channel.ArmOrders();
        var prepare = rig.Channel.ArmPrepare();
        var doiOrders = rig.Channel.AwaitAsync(orders, TimeSpan.FromSeconds(10), CancellationToken.None);

        await rig.GuiAsync(new { action = "captcha" });

        Assert.Null(await doiOrders);                       // chặng đang chờ: về ngay với null
        Assert.True(rig.Channel.CaptchaSeen);               // cờ để caller phân biệt "captcha" với "không có đơn"
        Assert.Null(await prepare.Task);                    // fan-out: chặng khác cũng được hoàn tất (null = hết đơn/captcha)
    }

    [Fact]
    public async Task Captcha_ResetStages_XoaCo_ChoVongSau()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var orders = rig.Channel.ArmOrders();
        await rig.GuiAsync(new { action = "captcha" });
        await rig.Channel.AwaitAsync(orders, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.True(rig.Channel.CaptchaSeen);

        rig.Channel.ResetStages();

        Assert.False(rig.Channel.CaptchaSeen);
        Assert.False(rig.Channel.Ready.Task.IsCompleted); // chặng đã được thay MỚI (không dính kết quả vòng trước)
    }

    // ===== 2. error: chỉ fault chặng đang chờ =====

    [Fact]
    public async Task Loi_ChiFaultChangDangCho_ChangKhacDeNguyen()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var orders = rig.Channel.ArmOrders();
        var returns = rig.Channel.ArmReturns(); // chặng KHÔNG ai await
        var doiOrders = rig.Channel.AwaitAsync(orders, TimeSpan.FromSeconds(10), CancellationToken.None);

        await rig.GuiAsync(new { action = "error", message = "boom" });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => doiOrders);
        Assert.Contains("boom", ex.Message);
        Assert.False(returns.Task.IsCompleted); // để NGUYÊN (pending) → không đẻ exception mồ côi
    }

    [Fact]
    public async Task Loi_KhongCoAiCho_KhongLamGiCa()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var orders = rig.Channel.ArmOrders();

        await rig.GuiAsync(new { action = "error", message = "lac-nhip" });
        Assert.True(await rig.ChoLogAsync("extension LỖI: lac-nhip"));

        // Không chặng nào bị fault → lệnh sau vẫn chạy bình thường trên chính chặng đó.
        await rig.GuiAsync(new { action = "pageData", kind = "orders", data = "[]" });
        Assert.Equal("[]", await rig.Channel.AwaitAsync(orders, TimeSpan.FromSeconds(10), CancellationToken.None));
    }

    // ===== 3. hết giờ một chặng không phá kênh =====

    [Fact]
    public async Task HetGio_ChiChangDo_KenhVanDungDuocTiep()
    {
        await using var rig = await BridgeTestRig.StartAsync();

        // Chặng 1: extension im lặng → TimeoutException đúng chặng đang chờ.
        var toShip = rig.Channel.ArmToShip();
        await Assert.ThrowsAsync<TimeoutException>(
            () => rig.Channel.AwaitAsync(toShip, TimeSpan.FromMilliseconds(150), CancellationToken.None));

        // Chặng 2 (armed lại) vẫn nhận được dữ liệu — kênh không bị "kẹt" sau lần hết giờ.
        var toShip2 = rig.Channel.ArmToShip();
        await rig.GuiAsync(new { action = "pageData", kind = "toShip", data = "12" });
        Assert.Equal("12", await rig.Channel.AwaitAsync(toShip2, TimeSpan.FromSeconds(10), CancellationToken.None));
    }

    // ===== 4. pageData về đúng chặng theo kind =====

    [Fact]
    public async Task PageData_VeDungChangTheoKind()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var orders = rig.Channel.ArmOrders();
        var finals = rig.Channel.ArmFinals();

        // data là MẢNG (không phải chuỗi) → channel trả JSON thô cho hàm parse thuần.
        await rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"finals\",\"data\":[{\"orderSn\":\"SN1\"}]}");
        await rig.GuiAsync(new { action = "pageData", kind = "orders", data = "[{\"orderSn\":\"SN2\"}]" });

        Assert.Contains("SN1", await rig.Channel.AwaitAsync(finals, TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Contains("SN2", await rig.Channel.AwaitAsync(orders, TimeSpan.FromSeconds(10), CancellationToken.None));
    }

    [Fact]
    public async Task GuiLenh_ChuaMoCong_NemNgay_KhongCho()
    {
        using var ch = new OrdersBridgeChannel();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ch.SendAsync(new { action = "readToShip" }));
        Assert.Contains("Cầu nối chưa khởi động", ex.Message);
    }

    // ===== 5. Đa token sellerApp song song trên cùng 1 OrdersBridgeChannel (đa tab/shop) =====

    [Fact]
    public async Task BaLenhSellerAppSongSong_TienDoDocLap_KetQuaNguocThuTuKhongLan_VaWorkerTabsClosed()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var td1 = new List<string>();
        var td2 = new List<string>();
        var td3 = new List<string>();
        var tdChung = new List<string>();
        rig.Channel.SellerAppTienDo = tdChung.Add;

        var tcs1 = rig.Channel.ArmSellerApp("shop1:tab1", td1.Add);
        var tcs2 = rig.Channel.ArmSellerApp("shop1:tab2", td2.Add);
        var tcs3 = rig.Channel.ArmSellerApp("shop1:tab3", td3.Add);

        var cho1 = rig.Channel.AwaitSellerAppAsync(tcs1, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), CancellationToken.None);
        var cho2 = rig.Channel.AwaitSellerAppAsync(tcs2, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), CancellationToken.None);
        var cho3 = rig.Channel.AwaitSellerAppAsync(tcs3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), CancellationToken.None);

        // Tiến độ độc lập từng token + token lạ bị bỏ
        await rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token = "shop1:tab2", data = new { text = "tab2-b1", nhan = true } });
        await rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token = "shop1:tab1", data = new { text = "tab1-b1", nhan = true } });
        await rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token = "shop1:tab3", data = new { text = "tab3-b1", nhan = true } });
        await rig.GuiAsync(new { action = "pageData", kind = "sellerAppTienDo", token = "shop1:tab-la", data = new { text = "lac" } });

        // Kết quả trả ngược thứ tự: tab 3 -> tab 1 -> tab 2
        await rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = "shop1:tab3", data = new { ok = true, tomTat = "kq-tab3" } });
        await rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = "shop1:tab1", data = new { ok = true, tomTat = "kq-tab1" } });
        await rig.GuiAsync(new { action = "pageData", kind = "sellerAppKetQua", token = "shop1:tab2", data = new { ok = true, tomTat = "kq-tab2" } });

        var kq1 = await cho1;
        var kq2 = await cho2;
        var kq3 = await cho3;

        Assert.Contains("kq-tab1", kq1);
        Assert.Contains("kq-tab2", kq2);
        Assert.Contains("kq-tab3", kq3);
        Assert.Equal(["tab1-b1"], td1);
        Assert.Equal(["tab2-b1"], td2);
        Assert.Equal(["tab3-b1"], td3);
        Assert.Empty(tdChung); // callback riêng từng token không rò sang SellerAppTienDo chung

        // Gói workerTabsClosed khớp token
        var wTcs = rig.Channel.ArmWorkerTabsClosed("close-tok-1");
        await rig.GuiAsync(new { action = "pageData", kind = "workerTabsClosed", token = "close-tok-la", data = new { ok = true, closed = 9 } });
        Assert.False(wTcs.Task.IsCompleted);
        await rig.GuiAsync(new { action = "pageData", kind = "workerTabsClosed", token = "close-tok-1", data = new { ok = true, closed = 2 } });
        var wJson = await wTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("\"closed\":2", wJson);
    }

    [Fact]
    public async Task BaLenhSellerAppSongSong_Captcha_DanhThucCaBaVaWorkerTabsClosedNgayLapTuc()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var tcs1 = rig.Channel.ArmSellerApp("tok-1", _ => { });
        var tcs2 = rig.Channel.ArmSellerApp("tok-2", _ => { });
        var tcs3 = rig.Channel.ArmSellerApp("tok-3", _ => { });
        var wTcs = rig.Channel.ArmWorkerTabsClosed("wt-1");

        var cho1 = rig.Channel.AwaitSellerAppAsync(tcs1, TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), CancellationToken.None);
        var cho2 = rig.Channel.AwaitSellerAppAsync(tcs2, TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), CancellationToken.None);
        var cho3 = rig.Channel.AwaitSellerAppAsync(tcs3, TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), CancellationToken.None);

        await rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify" });

        Assert.Null(await cho1.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(await cho2.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(await cho3.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(await wTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(rig.Channel.CaptchaSeen);
    }
}
