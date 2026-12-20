using ClosedXML.Excel;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Đường đọc SKU của màn "Đồng bộ Shopee" không được phụ thuộc vào các cột "dữ liệu đã sửa" của luồng xuất (GĐ8d).</summary>
public sealed class ShopeeShopsServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shops-svc-" + Guid.NewGuid().ToString("N"));

    public ShopeeShopsServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* file tạm */ }
    }

    [Fact]
    public async Task DocSku_SheetCoHaiCotGiaBan_VanDocDuocSku()
    {
        var path = Path.Combine(_dir, "nguon.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Shop A");
            string[] headers = ["link sp", "giá bán", "SKU", "Giá bán (giá gốc +150k)", "Tên sp đã sửa", "tên sp đã sửa"];
            for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
            ws.Cell(2, 1).Value = "https://shopee.vn/a-i.1.100";
            ws.Cell(2, 3).Value = "B00100";
            ws.Cell(3, 1).Value = "https://shopee.vn/b-i.1.200";
            ws.Cell(3, 3).Value = "b00200";
            wb.SaveAs(path);
        }

        var skus = await new ShopeeShopsService(() => null).ReadSourceSkusAsync(path, "Shop A");

        Assert.Equal(100L, skus["B00100"]);
        Assert.Equal(200L, skus["B00200"]);          // so SKU không phân biệt hoa thường
    }
}
