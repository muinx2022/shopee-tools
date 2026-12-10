using Shopee.Core.MassUpload;
using Shopee.Core.MassUpload.Export;
using static Shopee.Core.Tests.MassUpload.MassUploadTestData;

namespace Shopee.Core.Tests.MassUpload;

/// <summary>Đầu vào của luật bỏ hết hàng: bộ đọc get_pc đọc <c>has_stock</c> của model; bước áp giá sửa từ Excel nguồn giữ cờ đó.</summary>
public class MassUploadHasStockInputTests
{
    private static ShopeeListing Read(string hasStockFragment) => ShopeeListingReader.Read(
        "{\"data\":{\"item\":{\"item_id\":5,\"title\":\"x\",\"models\":[{\"model_id\":1,\"price\":2.0E10" + hasStockFragment
        + ",\"extinfo\":{\"tier_index\":[0]}}]}}}");

    [Theory]
    [InlineData(",\"has_stock\":true", true)]
    [InlineData(",\"has_stock\":false", false)]
    [InlineData("", null)]                        // thiếu → null (coi là còn hàng)
    [InlineData(",\"has_stock\":null", null)]
    [InlineData(",\"has_stock\":\"false\"", null)] // chuỗi, không phải bool
    [InlineData(",\"has_stock\":0", null)]         // số, không phải bool
    public void Doc_HasStock_TrueFalseThieuHoacKhongPhaiBool(string fragment, bool? expected) =>
        Assert.Equal(expected, Read(fragment).Models[0].HasStock);

    [Fact]
    public void Doc_FixtureThat_MoiModelHasStockTrue()
    {
        var l = Fixture("pdp-1tang-4model-1anh.json");
        Assert.Equal(4, l.Models.Count);
        Assert.All(l.Models, m => Assert.True(m.HasStock));
    }

    [Fact]
    public void SuaGiaTuExcel_GiuHasStockCuaTungModel()
    {
        var l = OneTier([100_000, 120_000, 180_000]);
        l = l with { Models = l.Models.Select((m, i) => m with { HasStock = i switch { 0 => true, 1 => false, _ => null } }).ToList() };
        var edit = ExportEdits.BuildRowEdit(new Dictionary<string, string> { ["giá bán"] = "350.000", ["giá gốc"] = "200.000" },
            new ExportEditColumns(null, null, "giá bán", "giá gốc"));

        var after = ExportEdits.Apply(l, edit, MassUploadLimits.Default, [], out var use);

        Assert.True(use.Price);
        Assert.Equal([250_000L, 270_000, 330_000], after.Models.Select(m => m.Price));  // giá đã đổi thật
        Assert.Equal<bool?>([true, false, null], after.Models.Select(m => m.HasStock)); // cờ còn nguyên
    }
}
