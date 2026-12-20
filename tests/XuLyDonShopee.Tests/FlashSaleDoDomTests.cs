using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Lượt <b>DÒ DOM "Flash Sale Của Shop"</b> — phần kiểm được bằng test ở phía <b>C#</b>: chuỗi lệnh gửi xuống
/// extension, đường ghi file dump, và nút chẩn đoán trên XAML.
/// <para>Phần JS (luật ô ngày ĐỎ, luật chọn ngày, ràng buộc "KHÔNG TẠO GÌ") nằm ở
/// <c>Shopee.Core.Tests/FlashSaleDoDomTests</c> — ở đó có Jint chạy thật thân hàm production.</para>
/// </summary>
[Collection(TenCollection.BienMoiTruongDev)]
public class FlashSaleDoDomTests
{
    /// <summary>Bảng shop y khuôn extension gửi về (dùng lại khuôn của <c>KmDoDomTests</c>).</summary>
    private const string BangShopJson =
        """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"}]""";

    /// <summary>Bản dump tối giản nhưng ĐÚNG KHUÔN <c>flow-flashsale.js</c> gửi về.</summary>
    private const string DumpJson = """
    {
      "luc": "2026-08-27T21:00:00.000Z",
      "luong": "flashsale",
      "anSo": { "lichThangNay": { "soNgayDo": 5, "ngayDo": [27, 28, 29, 30, 31] } },
      "buoc": [
        { "ten": "1. Vào Flash Sale Của Shop", "ok": true, "loi": null,
          "kyVong": "/shop-flash-sale", "docLai": "https://banhang.shopee.vn/portal/marketing/shop-flash-sale/list" },
        { "ten": "10. HỦY modal sản phẩm (KHÔNG tạo gì)", "ok": false,
          "loi": "không thấy nút Hủy hay nút đóng trong modal", "kyVong": "dong", "docLai": "con-mo" }
      ]
    }
    """;

    // ══════════ 1. Chuỗi lệnh phía C# ══════════

    /// <summary>
    /// Chuỗi lệnh của lát cắt dò Flash Sale phải ĐÚNG BẰNG <c>[readShopList, openShopDetail, dumpFlashSale]</c>.
    /// <para>Khoá cả hai đầu: không THIẾU (quên mở shop thì extension dò trên trang chọn shop, dump vô nghĩa) và
    /// không THỪA — <b>lệnh thứ tư là chỗ một thao tác tác động lên shop thật có thể lặng lẽ mọc ra</b>, đúng
    /// cách nút "Dò DOM KM" đã biến thành nút tạo chương trình thật.</para>
    /// </summary>
    [Fact]
    public async Task ChuoiLenhDoDomFlash_DungBang_ReadShopList_OpenShopDetail_DumpFlashSale()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var lenhDaGui = new List<string>();

        // Lái CHÍNH hàm production, không chép lại chuỗi lệnh: bản chép chỉ khoá được chính nó.
        var chay = OrdersBridgeSession.DoDomFlashSaleSauPickerAsync(rig.Channel, null, rig.Log, CancellationToken.None);

        using (var l = await rig.NhanLenhAsync()) { lenhDaGui.Add(l.RootElement.GetProperty("action").GetString() ?? ""); }
        await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = BangShopJson });

        using (var l = await rig.NhanLenhAsync()) { lenhDaGui.Add(l.RootElement.GetProperty("action").GetString() ?? ""); }
        await rig.GuiAsync(new { action = "shopOpened" });

        using (var l = await rig.NhanLenhAsync()) { lenhDaGui.Add(l.RootElement.GetProperty("action").GetString() ?? ""); }
        await rig.GuiAsync(new { action = "pageData", kind = "flashDump", data = DumpJson });

        var kq = await chay;

        Assert.Equal(new[] { "readShopList", "openShopDetail", "dumpFlashSale" }, lenhDaGui);
        Assert.Equal("111", kq.ShopId);
        Assert.Null(kq.Error);
        Assert.False(kq.Captcha);
        Assert.NotNull(kq.DumpJson);
        Assert.Contains("flashsale", kq.DumpJson!);

        // Không còn lệnh nào bay tiếp — lượt dò KHÔNG được đụng gì thêm lên shop thật.
        Assert.Null(await ThuNhanThemLenhAsync(rig));
    }

    /// <summary>
    /// Gói <c>kmDump</c> (của lượt dò KM) KHÔNG được tính là kết quả của lượt dò Flash Sale.
    /// <para>Đây là lý do hai chặng tách riêng: gói của lượt trước tới muộn — chuyện thường gặp khi lượt trước
    /// vừa hết hạn chờ — mà lọt vào đây thì app ghi một bản dump của luồng KHÁC vào file <c>flash-dom-*.json</c>,
    /// rồi người đọc dump đi kết luận về một DOM chưa từng được dò.</para>
    /// </summary>
    [Fact]
    public async Task GoiKmDumpToiNhamLuot_KhongDuocTinhChoLuotFlash()
    {
        await using var rig = await BridgeTestRig.StartAsync();

        var chay = OrdersBridgeSession.DoDomFlashSaleSauPickerAsync(rig.Channel, null, rig.Log, CancellationToken.None);

        using (await rig.NhanLenhAsync()) { }
        await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = BangShopJson });
        using (await rig.NhanLenhAsync()) { }
        await rig.GuiAsync(new { action = "shopOpened" });
        using (await rig.NhanLenhAsync()) { }

        // Gói LẠC LƯỢT: đúng khuôn, sai kind.
        await rig.GuiAsync(new { action = "pageData", kind = "kmDump", data = """{"buoc":[]}""" });
        Assert.False(chay.IsCompleted, "gói kmDump lạc lượt đã bị tính là kết quả của lượt dò Flash Sale");

        await rig.GuiAsync(new { action = "pageData", kind = "flashDump", data = DumpJson });
        var kq = await chay;
        Assert.Contains("flashsale", kq.DumpJson!);
    }

    /// <summary>
    /// <b>Lệnh <c>dumpFlashSale</c> phải mang theo SHOP ĐANG ĐO</b> (vị trí đếm từ 0, mã, tên).
    ///
    /// <para>Vì sao đáng có lưới: mọi kết luận của lượt dò đều phụ thuộc shop nào — "shop này toàn 0 doanh số"
    /// và "thứ tự sản phẩm đổi/không đổi" là câu về MỘT shop cụ thể. Không có trường này thì đọc lại một bản
    /// dump cũ là phải đoán, và đoán sai thì cả kết luận sai theo.</para>
    /// </summary>
    [Fact]
    public async Task LenhDumpFlashSale_MangTheoShopDangDo()
    {
        await using var rig = await BridgeTestRig.StartAsync();

        // viTriShop = 1 ⇒ shop THỨ HAI trong bảng (chỉ số đếm từ 0).
        var chay = OrdersBridgeSession.DoDomFlashSaleSauPickerAsync(
            rig.Channel, null, rig.Log, CancellationToken.None, 1);

        using (await rig.NhanLenhAsync()) { }
        await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = BangHaiShopJson });
        using (await rig.NhanLenhAsync()) { }
        await rig.GuiAsync(new { action = "shopOpened" });

        using (var l = await rig.NhanLenhAsync())
        {
            var g = l.RootElement;
            Assert.Equal("dumpFlashSale", g.GetProperty("action").GetString());
            var shop = g.GetProperty("shop");
            Assert.Equal(1, shop.GetProperty("viTri").GetInt32());
            Assert.Equal("222", shop.GetProperty("shopId").GetString());
            Assert.Equal("Shop Hai", shop.GetProperty("ten").GetString());
        }

        await rig.GuiAsync(new { action = "pageData", kind = "flashDump", data = DumpJson });
        var kq = await chay;
        Assert.Equal("222", kq.ShopId);
    }

    /// <summary>Bảng HAI shop — để chấm được phép chọn theo vị trí.</summary>
    private const string BangHaiShopJson =
        """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"},""" +
        """{"rowKey":"222","name":"Shop Hai","login":"shop.hai"}]""";

    /// <summary>Chờ xem còn lệnh nào nữa không; hết giờ ⇒ null. Một lượt duy nhất — lượt hết hạn ABORT socket
    /// của rig (cùng khuôn <c>KmDoDomTests</c>).</summary>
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
