using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Chặng <c>productShop</c> (lệnh <c>readSyncShop</c>, giữ lại cho "Mở shop" + xác minh shop trước khi xoá nháp) sau khi bỏ đồng bộ SP khỏi check đơn: lọc gói theo token, captcha đánh thức chặng,
/// hạn C# > hạn extension và khớp hằng JS. (Khôi phục các test cũ của DocDanRigTests / DongBoSanPhamLuatTests cho phần mã còn giữ.)
/// </summary>
public class ProductShopChangTests
{
    private const string GoiOk = "{\"ok\":true,\"shopId\":777,\"shopName\":\"s\"}";

    private static async Task<bool> HoanTatTrongAsync(Task t, int ms = 400) => await Task.WhenAny(t, Task.Delay(ms)) == t;

    private static string Goi(string? token)
        => "{\"action\":\"pageData\",\"kind\":\"productShop\"" + (token is null ? "" : ",\"token\":\"" + token + "\"") + ",\"data\":" + GoiOk + "}";

    [Fact]
    public async Task GoiKhongToken_VaSaiToken_BiBo_GoiDungTokenHoanTatChang()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var tcs = rig.Channel.ArmProductShop("dung");

        await rig.GuiJsonAsync(Goi(null));
        await rig.GuiJsonAsync(Goi("sai"));
        Assert.False(await HoanTatTrongAsync(tcs.Task), "gói không token / sai token KHÔNG được hoàn tất chặng");
        Assert.True(rig.CoLog("KHÔNG có token"));
        Assert.True(rig.CoLog("lạc lượt"));

        await rig.GuiJsonAsync(Goi("dung"));
        Assert.True(await HoanTatTrongAsync(tcs.Task, 5000));
        Assert.Contains("777", await tcs.Task);
    }

    [Fact]
    public async Task KhongCoViecDangCho_SauDongProductSync_GoiBiBo()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var tcs = rig.Channel.ArmProductShop("t1");
        rig.Channel.DongProductSync();

        await rig.GuiJsonAsync(Goi("t1"));

        Assert.False(await HoanTatTrongAsync(tcs.Task));
        Assert.True(rig.CoLog("không có lượt"));
    }

    [Fact]
    public async Task Captcha_DanhThucChangProductShop_VoiKetQuaNull()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var tcs = rig.Channel.ArmProductShop("t");

        await rig.GuiAsync(new { action = "captcha" });

        Assert.True(await HoanTatTrongAsync(tcs.Task, 5000));
        Assert.Null(await tcs.Task);
        Assert.True(rig.Channel.CaptchaSeen);
    }

    [Fact]
    public void HanChang_ProductShopLonHonHanExtension_VaKhopHangJs()
    {
        Assert.True(OrdersBridgeChannel.ChoChang.ProductShop > OrdersBridgeChannel.ChoChang.ProductShopExtensionMax);
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeTools.sln"))) { d = d.Parent; }
        Assert.NotNull(d);
        var js = File.ReadAllText(Path.Combine(d!.FullName, "extensions", "shopee-orders", "flow-product-sync.js"));
        Assert.Contains($"docShopMs: {(int)OrdersBridgeChannel.ChoChang.ProductShopExtensionMax.TotalMilliseconds:N0}".Replace(",", "_"), js);
        // biên chờ trang của SW (15s) cộng hạn extension phải còn dưới hạn C# + dư
        Assert.True(OrdersBridgeChannel.ChoChang.ProductShopExtensionMax + TimeSpan.FromSeconds(15) <= OrdersBridgeChannel.ChoChang.ProductShop);
    }
}
