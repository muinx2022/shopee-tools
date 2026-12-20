using System.IO;
using Shopee.Upload.Services;

namespace Shopee.ProductMan.Tests;

public sealed class UploadFileResolverTests : IDisposable
{
    private readonly string _dir;

    public UploadFileResolverTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "shopee-pm-upload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* dọn tạm */ }
    }

    private string Touch(params string[] parts)
    {
        var p = Path.Combine(new[] { _dir }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, "x");
        return p;
    }

    [Fact]
    public void CheckReady_BaoLoiKhiChuaCauHinh_KhongTonTai_HoacKhongCoXlsx()
    {
        Assert.NotNull(UploadFileResolver.CheckReady(null));
        Assert.NotNull(UploadFileResolver.CheckReady("   "));
        Assert.NotNull(UploadFileResolver.CheckReady(Path.Combine(_dir, "khong-ton-tai")));

        // Thư mục rỗng hoặc chỉ có file tạm Excel ~$*.xlsx → chưa sẵn sàng
        Touch("~$shop-a_1.xlsx");
        Touch(".dang-xuat-1", "shop-a_1.xlsx");
        Touch("da-upload", "shop-a_1.xlsx");
        Assert.NotNull(UploadFileResolver.CheckReady(_dir));

        // Có file .xlsx thật → sẵn sàng
        Touch("shop-a_1.xlsx");
        Assert.Null(UploadFileResolver.CheckReady(_dir));
    }

    [Fact]
    public void FindShopFiles_KhopFileProductManXuat_SapXepTuNhien1Den12_KhongKhopNhamTienTo()
    {
        var f1 = Touch("Shop-A_AoNu_20261215-160000_1.xlsx");
        var f2 = Touch("Shop-A_AoNu_20261215-160000_2.xlsx");
        var f10 = Touch("Shop-A_AoNu_20261215-160000_10.xlsx");
        var f11 = Touch("Shop-A_AoNu_20261215-160000_11.xlsx");
        Touch("~$Shop-A_AoNu_20261215-160000_1.xlsx");          // file lock Excel phải bỏ
        Touch("Shop-A-VIP_AoNu_20261215-160000_1.xlsx");        // shop khác có cùng tiền tố: KHÔNG được khớp nhầm
        Touch("da-upload", "Shop-A_AoNu_20261215-160000_99.xlsx");

        var catalog = new UploadCatalog(_dir, [new UploadShopDescriptor("seller-1", "Shop A", "SheetA", "shopa_login", 1001)]);
        var found = UploadFileResolver.FindShopFiles(catalog, "1001", "Shop A", "shopa_login");

        Assert.Equal([f1, f2, f10, f11], found);
    }

    [Fact]
    public void FindShopFiles_MapTenShopVsSheet_VaTheoShopeeShopId()
    {
        // File đặt theo tên Sheet của shop trong Product Man, còn picker có tên hiển thị khác; khớp qua verifiedSpShopId
        var s1 = Touch("Sheet_ThoiTrang_1.xlsx");
        var s2 = Touch("Sheet_ThoiTrang_2.xlsx");
        Touch("Sheet_Khac_1.xlsx");

        var catalog = new UploadCatalog(_dir, [
            new UploadShopDescriptor("seller-2", "Nhãn nội bộ", "Sheet_ThoiTrang", "acc2", 888999),
        ]);

        var found = UploadFileResolver.FindShopFiles(catalog, "row-key-khac", "Tên hiển thị trên picker", "login_picker", verifiedSpShopId: "888999");
        Assert.Equal([s1, s2], found);
    }

    [Fact]
    public void FindShopFiles_HoTroTenFileDon_HauToGachSo_VaThuMucConTheoShop()
    {
        var single = Touch("shop-x.xlsx");
        var dash1 = Touch("shop-x-1.xlsx");
        var dash2 = Touch("shop-x-2.xlsx");
        var sub3 = Touch("shop-x", "shop-x_3.xlsx");

        var catalog = new UploadCatalog(_dir, []);
        var found = UploadFileResolver.FindShopFiles(catalog, "99", "shop-x", "shop-x");

        Assert.Equal(4, found.Count);
        Assert.Contains(single, found);
        Assert.Contains(dash1, found);
        Assert.Contains(dash2, found);
        Assert.Contains(sub3, found);
    }
}
