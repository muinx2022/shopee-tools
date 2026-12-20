using Microsoft.Data.Sqlite;

namespace Shopee.Hub;

/// <summary>Số SP của một shop check đơn như Hub đang lưu (cột <c>shops.product_count / product_limit / product_count_at</c>).
/// Mọi trường null = chưa app check đơn nào báo.</summary>
public sealed record ShopProductCountRow(int? ProductCount, int? ProductLimit, DateTimeOffset? ReadAt);

/// <summary>Phần HubDatabase: số SP đang đăng / hạn mức do app check đơn báo lên (nguồn của dòng "Đang hoạt động: x/y" trong Product Man).</summary>
public sealed partial class HubDatabase
{
    /// <summary>
    /// Ghi số SP của shop <paramref name="username"/> (khớp KHÔNG phân biệt hoa/thường như mọi đường shop khác; chưa có thì tạo dòng shop).
    /// <list type="bullet">
    /// <item>Báo CŨ hơn mốc đang lưu (<paramref name="readAt"/> &lt; <c>product_count_at</c>) ⇒ bỏ qua, trả false — máy chậm/mạng trễ không được ghi đè số mới.</item>
    /// <item>Trường null KHÔNG ghi đè giá trị đã có (đọc hỏng một nửa ⇒ giữ nửa kia và nửa cũ). Cả hai null ⇒ không làm gì.</item>
    /// <item>Số âm ⇒ coi như null.</item>
    /// </list>
    /// </summary>
    public bool SetShopProductCount(string username, string? name, int? count, int? limit, DateTimeOffset readAt)
    {
        if (count is < 0) count = null;
        if (limit is < 0) limit = null;
        if (count is null && limit is null) return false;
        var now = DateTimeOffset.UtcNow;
        var at = readAt.ToUniversalTime();
        if (at > now.AddHours(1)) at = now;
        lock (_gate)
        {
            if (IsStaleForRemovedShopLocked(username, at)) return false;
            var shopId = GetOrCreateShopByUsername(username, name);
            using (var q = _conn.CreateCommand())
            {
                q.CommandText = "SELECT product_count_at FROM shops WHERE id=$id";
                q.Parameters.AddWithValue("$id", shopId);
                if (q.ExecuteScalar() is string stored
                    && DateTimeOffset.TryParse(stored, out var storedAt) && at < storedAt)
                    return false;
            }
            using var c = _conn.CreateCommand();
            c.CommandText = @"
UPDATE shops SET product_count=COALESCE($c, product_count), product_limit=COALESCE($l, product_limit), product_count_at=$at
WHERE id=$id";
            c.Parameters.AddWithValue("$c", (object?)count ?? DBNull.Value);
            c.Parameters.AddWithValue("$l", (object?)limit ?? DBNull.Value);
            c.Parameters.AddWithValue("$at", Iso(at));
            c.Parameters.AddWithValue("$id", shopId);
            return c.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Số SP đang lưu của MỌI shop (khoá = id shop). Connection ĐỌC riêng (WAL).</summary>
    public Dictionary<long, ShopProductCountRow> ListShopProductCounts()
    {
        var map = new Dictionary<long, ShopProductCountRow>();
        using var conn = OpenReadConnection();
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id, product_count, product_limit, product_count_at FROM shops WHERE removed_at IS NULL";
        using var rd = c.ExecuteReader();
        while (rd.Read())
        {
            DateTimeOffset? at = !rd.IsDBNull(3) && DateTimeOffset.TryParse(rd.GetString(3), out var d) ? d : null;
            map[rd.GetInt64(0)] = new ShopProductCountRow(
                rd.IsDBNull(1) ? null : (int)rd.GetInt64(1),
                rd.IsDBNull(2) ? null : (int)rd.GetInt64(2),
                at);
        }
        return map;
    }
}
