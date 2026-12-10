using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Shopee.Core.Coordination;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// <b>Tra SKU → dòng Product Man của mọi shop</b> (<c>POST /products/by-skus</c>, migration 16 + index <c>ix_pr_sku_upper</c>) — host thật +
/// Postgres thật (cùng fixture với <see cref="HarvestedProductsHttpTests"/>; không có Postgres thì Skip). Khoá: khớp TUYỆT ĐỐI (B8718 ≠ B87187),
/// không phân biệt hoa/thường + khoảng trắng, trả dòng của MỌI account/sheet, trần 2000 → 400 <c>too-many-skus</c>, null/rỗng → rỗng, thiếu token → 401.
/// </summary>
public sealed class ProductBySkusHttpTests : IClassFixture<HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly HarvestHubApp _app;

    public ProductBySkusHttpTests(HarvestHubApp app) => _app = app;

    // Tiền tố ngẫu nhiên: các test dùng chung 1 database, không được giẫm lên nhau.
    private static string Pre() => "T" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private async Task ChenAsync(string acct, string sheet, int rowNo, string? sku, string itemId, string link)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO product_rows (account_id, sheet, row_no, sku, item_id, link) VALUES ($1,$2,$3,$4,$5,$6);", conn);
        cmd.Parameters.AddWithValue(acct);
        cmd.Parameters.AddWithValue(sheet);
        cmd.Parameters.AddWithValue(rowNo);
        cmd.Parameters.AddWithValue((object?)sku ?? DBNull.Value);
        cmd.Parameters.AddWithValue(itemId);
        cmd.Parameters.AddWithValue(link);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<ProductSkuRow>> Tra(HttpClient c, params string[] skus)
    {
        var res = await c.PostAsJsonAsync(HubRoutes.ProductsBySkus, new ProductBySkusRequest([.. skus]));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<ProductBySkusResponse>(Web))!.Items;
    }

    [PgFact]
    public async Task KhopTuyetDoi_B8718KhongKhopB87187()
    {
        var c = await _app.KhachCoTokenAsync();
        var p = Pre();
        await ChenAsync("a1", "s", 1, p + "8718", "111", "");
        await ChenAsync("a1", "s", 2, p + "87187", "222", "");

        var r = Tra(c, p + "8718");
        var items = await r;
        var one = Assert.Single(items);
        Assert.Equal((p + "8718", "111"), (one.Sku, one.ItemId));
    }

    [PgFact]
    public async Task KhongPhanBietHoaThuongVaKhoangTrang_CaHaiPhia()
    {
        var c = await _app.KhachCoTokenAsync();
        var p = Pre();
        await ChenAsync("a1", "s", 1, "  " + p.ToLowerInvariant() + "x1 ", "333", "https://shopee.vn/product/1/333");

        var items = await Tra(c, "  " + p + "X1  ");
        var one = Assert.Single(items);
        Assert.Equal(p.ToLowerInvariant() + "x1", one.Sku);   // Sku trả đã trim
        Assert.Equal(("a1", "s", 1, "333", "https://shopee.vn/product/1/333"), (one.AccountId, one.Sheet, one.RowNo, one.ItemId, one.Link));
    }

    [PgFact]
    public async Task TraDongCuaMoiShop_MoiSheet()
    {
        var c = await _app.KhachCoTokenAsync();
        var p = Pre();
        await ChenAsync("acc-b", "s2", 5, p + "Z", "999", "");
        await ChenAsync("acc-a", "s1", 3, p + "Z", "999", "");
        await ChenAsync("acc-a", "s1", 4, p + "Y", "888", "");

        var items = await Tra(c, p + "Z", p + "Y", p + "Z", "", "   ");   // trùng + rỗng bị bỏ
        Assert.Equal([("acc-a", "s1", 3), ("acc-a", "s1", 4), ("acc-b", "s2", 5)],
            items.Select(i => (i.AccountId, i.Sheet, i.RowNo)));
    }

    [PgFact]
    public async Task NullHoacRong_TraDanhSachRong()
    {
        var c = await _app.KhachCoTokenAsync();
        var r1 = await c.PostAsJsonAsync(HubRoutes.ProductsBySkus, new ProductBySkusRequest(null));
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        Assert.Empty((await r1.Content.ReadFromJsonAsync<ProductBySkusResponse>(Web))!.Items);
        Assert.Empty(await Tra(c));
        Assert.Empty(await Tra(c, "KHONG-CO-" + Pre()));
    }

    [PgFact]
    public async Task Tran2000_Du_400QuaTran()
    {
        var c = await _app.KhachCoTokenAsync();
        var du = Enumerable.Range(0, 2000).Select(i => "X" + i).ToArray();
        Assert.Empty(await Tra(c, du));

        var qua = await c.PostAsJsonAsync(HubRoutes.ProductsBySkus, new ProductBySkusRequest(Enumerable.Range(0, 2001).Select(i => "X" + i).ToList()));
        Assert.Equal(HttpStatusCode.BadRequest, qua.StatusCode);
        Assert.Contains("too-many-skus", await qua.Content.ReadAsStringAsync());
    }

    [PgFact]
    public async Task ThieuToken_401()
    {
        await _app.KhachCoTokenAsync();
        var res = await _app.CreateClient().PostAsJsonAsync(HubRoutes.ProductsBySkus, new ProductBySkusRequest(["A"]));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}
