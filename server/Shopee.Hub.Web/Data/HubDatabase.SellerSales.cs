using Microsoft.Data.Sqlite;

namespace Shopee.Hub;

/// <summary>Phần HubDatabase cho GĐ15 "Shopee Product Man": đọc đơn của một shop check đơn để tính "bán gần nhất" của SP shop bán
/// (<see cref="SellerShopSalesCalc"/>) và danh sách shop check đơn để ghép. Chỉ ĐỌC.</summary>
public sealed partial class HubDatabase
{
    /// <summary>Shop có trong bảng <c>shops</c> (id nội bộ của Hub) không.</summary>
    public bool ShopExists(long shopId)
    {
        using var conn = OpenReadConnection();
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT 1 FROM shops WHERE id = $id AND removed_at IS NULL";
        c.Parameters.AddWithValue("$id", shopId);
        return c.ExecuteScalar() is not null;
    }

    /// <summary>Username của shop trong bảng <c>shops</c>; không có shop / không có username → null.</summary>
    public string? ShopUsername(long shopId)
    {
        using var conn = OpenReadConnection();
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT username FROM shops WHERE id = $id";
        c.Parameters.AddWithValue("$id", shopId);
        return c.ExecuteScalar() is string s && s.Length > 0 ? s : null;
    }

    /// <summary>MỌI đơn của shop (kể cả đơn huỷ) ở dạng rút gọn cho <see cref="SellerShopSalesCalc"/>. Connection ĐỌC riêng (WAL) —
    /// không giữ khoá toàn cục. Shop nhiều chục nghìn đơn vẫn chỉ là một lượt quét theo <c>ix_orders_shop</c>.</summary>
    public List<DonDeTinhBan> DocDonDeTinhBan(long shopId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var list = new List<DonDeTinhBan>();
        using var conn = OpenReadConnection();
        using var c = conn.CreateCommand();
        c.CommandText = "SELECT items_json, sku, status, status_description, cancel_reason, first_seen_at, synced_at FROM orders WHERE shop_id = $s";
        c.Parameters.AddWithValue("$s", shopId);
        using var rd = c.ExecuteReader();
        while (rd.Read())
        {
            // Client bỏ cuộc (huỷ request) thì dừng quét: cứ 256 dòng kiểm một lần.
            if ((list.Count & 255) == 0) ct.ThrowIfCancellationRequested();
            list.Add(new DonDeTinhBan(Str(rd, 0), Str(rd, 1), Str(rd, 2), Str(rd, 3), Str(rd, 4), Gio(rd, 5), Gio(rd, 6)));
        }
        return list;

        static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
        static DateTimeOffset? Gio(SqliteDataReader r, int i) =>
            !r.IsDBNull(i) && DateTimeOffset.TryParse(r.GetString(i), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    }
}
