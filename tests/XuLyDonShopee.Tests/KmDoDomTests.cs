using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// PHA 1 "KM của Shop" — lát cắt <b>DÒ DOM</b>. Phần kiểm được bằng test là <b>phía C#</b>: chuỗi lệnh gửi xuống
/// extension, và đường ghi file dump + tóm tắt nhật ký.
/// <para><b>Không test được phần DOM</b>: <c>BridgeTestRig</c> là một WebSocket giả đóng vai extension, nó không
/// có trang, không có Vue, không có <c>eds-date-picker</c>. Chính vì thế pha 1 mới TỒN TẠI — câu hỏi "DOM thuần
/// có điều khiển nổi form của Shopee không" chỉ trả lời được bằng cách chạy thật rồi đọc dump.</para>
/// </summary>
public class KmDoDomTests
{
    /// <summary>Bảng shop y khuôn extension gửi về (dùng lại khuôn của <c>MoListShopTests</c>).</summary>
    private const string BangShopJson =
        """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"}]""";

    /// <summary>Bản dump tối giản nhưng ĐÚNG KHUÔN <c>flow-km.js</c> gửi về (có cả kyVong/docLai).</summary>
    private const string DumpJson = """
    {
      "luc": "2026-08-18T19:00:00.000Z",
      "buoc": [
        { "ten": "1. Vào Khuyến Mãi của Shop", "ok": true,  "loi": null,
          "kyVong": "discount", "docLai": "https://banhang.shopee.vn/portal/marketing/list/discount" },
        { "ten": "4. THÍ NGHIỆM B — picker BẮT ĐẦU", "ok": false,
          "loi": "ĐỌC LẠI KHÔNG KHỚP: kỳ vọng chứa '09:30', đọc được '20:30 18-08-2026'",
          "kyVong": "09:30", "docLai": "20:30 18-08-2026" }
      ]
    }
    """;

    // ══════════ 1. Chuỗi lệnh phía C# ══════════

    /// <summary>
    /// Chuỗi lệnh của lát cắt dò DOM phải ĐÚNG BẰNG <c>[readShopList, openShopDetail, dumpKm]</c>.
    /// <para>Khoá cả hai đầu: không THIẾU (quên mở shop thì extension dò trên trang chọn shop, dump vô nghĩa) và
    /// không THỪA (pha 1 tuyệt đối không được đụng thêm lệnh nào lên shop thật).</para>
    /// <para>Chỉ chạy được khúc SAU khi đã về picker — bước đăng nhập/SSO phóng trình duyệt thật nên nằm ngoài
    /// tầm rig; đây cũng đúng khúc mà lát cắt này thêm mới.</para>
    /// </summary>
    [Fact]
    public async Task ChuoiLenhDoDom_DungBang_ReadShopList_OpenShopDetail_DumpKm()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var lenhDaGui = new List<string>();

        // Lái CHÍNH hàm production, không chép lại chuỗi lệnh: bản chép chỉ khoá được chính nó.
        var chay = OrdersBridgeSession.DoDomKmSauPickerAsync(rig.Channel, null, rig.Log, CancellationToken.None);

        using (var l = await rig.NhanLenhAsync()) { lenhDaGui.Add(l.RootElement.GetProperty("action").GetString() ?? ""); }
        await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = BangShopJson });

        using (var l = await rig.NhanLenhAsync()) { lenhDaGui.Add(l.RootElement.GetProperty("action").GetString() ?? ""); }
        await rig.GuiAsync(new { action = "shopOpened" });

        using (var l = await rig.NhanLenhAsync()) { lenhDaGui.Add(l.RootElement.GetProperty("action").GetString() ?? ""); }
        await rig.GuiAsync(new { action = "pageData", kind = "kmDump", data = DumpJson });

        var kq = await chay;

        Assert.Equal(new[] { "readShopList", "openShopDetail", "dumpKm" }, lenhDaGui);
        Assert.Equal("111", kq.ShopId);
        Assert.Null(kq.Error);
        Assert.False(kq.Captcha);
        Assert.NotNull(kq.DumpJson);
        Assert.Contains("THÍ NGHIỆM B", kq.DumpJson!);

        // Không còn lệnh nào bay tiếp — pha 1 KHÔNG được đụng gì thêm lên shop thật.
        Assert.Null(await ThuNhanThemLenhAsync(rig));
    }

    /// <summary>Chờ xem còn lệnh nào nữa không; hết giờ ⇒ null. Một lượt duy nhất — lượt hết hạn ABORT socket
    /// của rig (xem ghi chú cùng khuôn ở <c>MoListShopTests</c>).</summary>
    private static async Task<string?> ThuNhanThemLenhAsync(BridgeTestRig rig, int cho = 600)
    {
        try
        {
            using var l = await rig.NhanLenhAsync(TimeSpan.FromMilliseconds(cho));
            return l.RootElement.TryGetProperty("action", out var a) ? a.GetString() : l.RootElement.ToString();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
