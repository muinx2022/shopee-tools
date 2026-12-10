namespace XuLyDonShopee.Core.Data;

public partial class ResultsRepository
{
    /// <summary>
    /// Ghi <c>account_shops.sp_shop_id</c> (shop_id Shopee ĐÃ XÁC MINH qua <c>shop_info</c>) cho đúng (tài khoản, shop của picker). Chỗ ghi DUY NHẤT từ 10/12/2026:
    /// bước "Đồng bộ SP" của check đơn đã bỏ (commit f79845b) nên vòng "Tự động Product Man" của cửa sổ list shop (Shopee.ProductMan.XemLane) ghi thay — <c>TimTaiKhoanMoShop</c> bậc (b) đọc nó để
    /// map shop Product Man → tài khoản check đơn. <b>Không bao giờ ghi đè bằng giá trị rỗng</b> (rỗng / khoảng trắng ⇒ không làm gì); chỉ UPDATE dòng đã có (dòng do bước đọc picker tạo), không tạo dòng ma.
    /// <paramref name="tenShopInfo"/> (<c>shop_info.name</c>) ghi vào <c>sp_shop_ten</c> khi không rỗng. Trả <c>true</c> = có dòng được cập nhật.
    /// </summary>
    public bool GhiSpShopId(long accountId, string shopLogin, string spShopId, string? tenShopInfo = null)
    {
        if (string.IsNullOrWhiteSpace(shopLogin) || string.IsNullOrWhiteSpace(spShopId))
        {
            return false;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"UPDATE account_shops SET sp_shop_id = $spId, sp_shop_ten = COALESCE($ten, sp_shop_ten), updated_at = $now
    WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$spId", spShopId.Trim());
        cmd.Parameters.AddWithValue("$ten", string.IsNullOrWhiteSpace(tenShopInfo) ? DBNull.Value : tenShopInfo.Trim());
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(DateTime.UtcNow));
        return cmd.ExecuteNonQuery() > 0;
    }
}
