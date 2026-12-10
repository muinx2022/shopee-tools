using Npgsql;
using Shopee.Core.Coordination;

namespace Shopee.Hub;

/// <summary>
/// Phần ProductDb: ĐỌC SP đã harvest theo danh sách itemId (bước đăng SP lên Shopee dùng đường này). Chỉ đọc,
/// không đụng đường ghi của <see cref="UpsertHarvestedAsync"/>.
/// </summary>
public sealed partial class ProductDb
{
    // ── Đọc SP theo danh sách itemId ────────────────────────────────────────────────
    // Bước đăng SP tự đọc nguồn hiện tại (workbook / product_rows) rồi tách item_id, nên không phụ thuộc row_no trên Hub.
    // Trả theo thứ tự id gửi lên; id không có dữ liệu thì vắng mặt. Caller đã khử trùng + kẹp số lượng.
    public async Task<List<HarvestedItemData>> GetHarvestedByItemsAsync(IReadOnlyList<long> itemIds, CancellationToken ct)
    {
        if (itemIds.Count == 0) return [];
        const string sql = @"
SELECT item_id, shop_id, harvested_at, raw::text, has_video FROM harvested_products WHERE item_id = ANY($1);";
        var found = new Dictionary<long, HarvestedItemData>(itemIds.Count);
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(itemIds.ToArray());
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            using var doc = JsonDocument.Parse(rd.GetString(3));
            var id = rd.GetInt64(0);
            found[id] = new HarvestedItemData(id, rd.GetInt64(1), Utc(rd.GetDateTime(2)), doc.RootElement.Clone(), rd.GetBoolean(4));
        }
        return itemIds.Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    private static DateTimeOffset Utc(DateTime v) => new(DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
