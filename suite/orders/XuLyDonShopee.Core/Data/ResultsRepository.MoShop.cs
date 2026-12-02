using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Core.Data;

// Phần "Mở shop" (Product Man nhờ app check đơn mở shop) của kho kết quả theo shop — CHỈ ĐỌC.
public partial class ResultsRepository
{
    /// <summary>
    /// MỌI dòng <c>account_shops</c> của MỌI tài khoản còn tồn tại, kèm nhãn + kiểu đăng nhập của tài khoản chủ — đầu vào của
    /// <see cref="TimTaiKhoanMoShop.Tim"/>. INNER JOIN <c>accounts</c>: dòng mồ côi (tài khoản đã xoá) không được là ứng viên mở shop.
    /// </summary>
    public IReadOnlyList<ShopTaiKhoanMoShop> LayShopChoMoShop()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT a.Id, a.Email, a.login_type, s.shop_login, s.shop_id, s.sp_shop_id
    FROM account_shops s INNER JOIN accounts a ON a.Id = s.account_id
    ORDER BY a.Id, s.sort_order, s.shop_login;";
        var ds = new List<ShopTaiKhoanMoShop>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            ds.Add(new ShopTaiKhoanMoShop(
                r.GetInt64(0),
                r.IsDBNull(1) ? string.Empty : r.GetString(1),
                KieuDangNhapDb.TuDb(r.IsDBNull(2) ? null : r.GetString(2)),
                r.IsDBNull(3) ? string.Empty : r.GetString(3),
                DocIdHoacNull(r, 4),
                DocIdHoacNull(r, 5)));
        }
        return ds;
    }

    private static string? DocIdHoacNull(Microsoft.Data.Sqlite.SqliteDataReader r, int i)
        => r.IsDBNull(i) || string.IsNullOrWhiteSpace(r.GetString(i)) ? null : r.GetString(i).Trim();
}
