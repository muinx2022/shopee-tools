using Microsoft.Data.Sqlite;

namespace XuLyDonShopee.Core.Data;

/// <summary>Một dòng đầy đủ của bảng <c>account_shops</c> (dùng cho màn quản lý tài khoản &amp; shop của Product Man).</summary>
public sealed record AccountShopChiTiet(
    long AccountId,
    string ShopLogin,
    string? ShopName,
    int? SortOrder,
    string? ShopId,
    string? SpShopId,
    int? ProductCount,
    int? ProductLimit,
    string? UpdatedAt);

public partial class ResultsRepository
{
    /// <summary>Đọc chi tiết mọi shop của một tài khoản (hoặc toàn bộ bảng khi <paramref name="accountId"/> = null), theo đúng thứ tự picker.</summary>
    public IReadOnlyList<AccountShopChiTiet> GetShopsChiTiet(long? accountId = null)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = accountId is long id
            ? @"SELECT account_id, shop_login, shop_name, sort_order, shop_id, sp_shop_id, product_count, product_limit, updated_at
                FROM account_shops
                WHERE account_id = $a
                ORDER BY CASE WHEN sort_order IS NULL THEN 1 ELSE 0 END, sort_order, COALESCE(shop_name, shop_login);"
            : @"SELECT account_id, shop_login, shop_name, sort_order, shop_id, sp_shop_id, product_count, product_limit, updated_at
                FROM account_shops
                ORDER BY account_id, CASE WHEN sort_order IS NULL THEN 1 ELSE 0 END, sort_order, COALESCE(shop_name, shop_login);";
        if (accountId is long a)
        {
            cmd.Parameters.AddWithValue("$a", a);
        }

        var list = new List<AccountShopChiTiet>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(1))
            {
                continue;
            }
            list.Add(new AccountShopChiTiet(
                r.GetInt64(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetInt32(3),
                r.IsDBNull(4) || string.IsNullOrWhiteSpace(r.GetString(4)) ? null : r.GetString(4).Trim(),
                r.IsDBNull(5) || string.IsNullOrWhiteSpace(r.GetString(5)) ? null : r.GetString(5).Trim(),
                r.IsDBNull(6) ? null : r.GetInt32(6),
                r.IsDBNull(7) ? null : r.GetInt32(7),
                r.IsDBNull(8) ? null : r.GetString(8)));
        }
        return list;
    }

    /// <summary>Xoá đúng một dòng shop của tài khoản trong <c>account_shops</c>. Trả số dòng đã xoá.</summary>
    public int XoaMotShop(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return 0;
        }
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM account_shops WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        return cmd.ExecuteNonQuery();
    }
}
