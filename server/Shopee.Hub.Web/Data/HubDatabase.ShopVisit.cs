namespace Shopee.Hub;

/// <summary>Phần HubDatabase: lần GHÉ gần nhất của app check đơn vào từng shop (<c>shops.orders_visit_at</c>) — nguồn của cờ "shop đang trong vòng check đơn" mà Product Man dùng để
/// chọn đường xoá SP (check đơn tự xoá khi ghé shop / mở shop xoá bằng extension).</summary>
public sealed partial class HubDatabase
{
    /// <summary>Ghi lần ghé shop <paramref name="username"/> (khớp không phân biệt hoa/thường; chưa có thì tạo dòng shop). Báo CŨ hơn mốc đang lưu ⇒ bỏ qua, trả false. Giờ tương lai xa (&gt; 1 giờ) bị kẹp về bây giờ.</summary>
    public bool SetShopVisit(string username, string? name, DateTimeOffset visitedAt)
    {
        var now = DateTimeOffset.UtcNow;
        var at = visitedAt.ToUniversalTime();
        if (at > now.AddHours(1)) at = now;
        long shopId;
        lock (_gate)
        {
            if (IsStaleForRemovedShopLocked(username, at)) return false;
            shopId = GetOrCreateShopByUsername(username, name);
            using (var q = _conn.CreateCommand())
            {
                q.CommandText = "SELECT orders_visit_at FROM shops WHERE id=$id";
                q.Parameters.AddWithValue("$id", shopId);
                if (q.ExecuteScalar() is string stored && DateTimeOffset.TryParse(stored, out var storedAt) && at < storedAt)
                    return false;
            }
            using var c = _conn.CreateCommand();
            c.CommandText = "UPDATE shops SET orders_visit_at=$at WHERE id=$id";
            c.Parameters.AddWithValue("$at", Iso(at));
            c.Parameters.AddWithValue("$id", shopId);
            return c.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Lần ghé gần nhất của MỌI shop (khoá = id shop); shop chưa có lần ghé nào thì vắng mặt. Connection ĐỌC riêng (WAL).</summary>
    public Dictionary<long, DateTimeOffset> ListShopVisits()
    {
        var map = new Dictionary<long, DateTimeOffset>();
        using var conn = OpenReadConnection();
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT id, orders_visit_at FROM shops WHERE orders_visit_at IS NOT NULL AND removed_at IS NULL";
        using var rd = c.ExecuteReader();
        while (rd.Read())
            if (DateTimeOffset.TryParse(rd.GetString(1), out var d)) map[rd.GetInt64(0)] = d;
        return map;
    }
}
