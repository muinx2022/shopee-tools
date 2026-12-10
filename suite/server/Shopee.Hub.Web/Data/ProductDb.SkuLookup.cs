using Npgsql;
using Shopee.Core.Coordination;

namespace Shopee.Hub;

/// <summary>Phần ProductDb: tra SKU → dòng Product Man của mọi shop (app Product Man gắn video theo SKU).</summary>
public sealed partial class ProductDb
{
    /// <summary>Tra SKU → các dòng Product Man của MỌI shop (mọi account_id / sheet) theo <c>upper(btrim(sku))</c> khớp
    /// TUYỆT ĐỐI (B8718 không khớp B87187). Đầu vào được chuẩn hoá giống phía DB (trim + hoa invariant), bỏ rỗng, distinct;
    /// tối đa <see cref="SkuLookupMax"/> SKU/lần. Dùng index <c>ix_pr_sku_upper</c> (migration 16).</summary>
    public async Task<List<ProductSkuRow>> FindRowsBySkusAsync(IEnumerable<string?> skus, CancellationToken ct)
    {
        var norm = (skus ?? Enumerable.Empty<string?>())
            .Select(s => (s ?? "").Trim().ToUpperInvariant())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (norm.Length == 0) return new();
        if (norm.Length > SkuLookupMax)
            throw new ArgumentException($"Tối đa {SkuLookupMax} SKU mỗi lần tra.", nameof(skus));
        const string sql =
            "SELECT account_id, sheet, row_no, btrim(sku), COALESCE(item_id,''), COALESCE(link,'') FROM product_rows " +
            "WHERE upper(btrim(sku)) = ANY($1) ORDER BY account_id, sheet, row_no;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(norm);
        var list = new List<ProductSkuRow>();
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
            list.Add(new ProductSkuRow(Str(rd, 0), Str(rd, 1), rd.GetInt32(2), Str(rd, 3), Str(rd, 4), Str(rd, 5)));
        return list;
    }

    private static string Str(NpgsqlDataReader rd, int i) => rd.IsDBNull(i) ? "" : rd.GetString(i);

    /// <summary>Trần số SKU mỗi lần tra (khớp /seller-shops/{id}/by-sku).</summary>
    public const int SkuLookupMax = 2_000;

}
