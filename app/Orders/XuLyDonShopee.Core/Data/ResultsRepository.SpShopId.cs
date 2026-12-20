using System.Globalization;
using System.Text;

namespace XuLyDonShopee.Core.Data;

/// <summary>Một dòng <c>account_shops</c> nhìn từ luật ghi <c>sp_shop_id</c> (<see cref="ResultsRepository.QuyetDinhGhiSpShopId"/>).</summary>
public sealed record DongShopTaiKhoan(string ShopLogin, string? ShopName, string? ShopId, string? SpShopId);

public partial class ResultsRepository
{
    /// <summary>Đọc bảng <c>shop_login → sp_shop_id</c> đã xác minh của một tài khoản (bỏ qua dòng trống). Dùng cho Upload SP khớp shop Product Man theo <c>ShopeeShopId</c>.</summary>
    public Dictionary<string, string> DocSpShopIdTheoTaiKhoan(long accountId)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT shop_login, sp_shop_id FROM account_shops WHERE account_id = $a AND sp_shop_id IS NOT NULL AND TRIM(sp_shop_id) <> '';";
        cmd.Parameters.AddWithValue("$a", accountId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var login = r.IsDBNull(0) ? string.Empty : r.GetString(0).Trim();
            var spId = r.IsDBNull(1) ? string.Empty : r.GetString(1).Trim();
            if (login.Length > 0 && spId.Length > 0) map[login] = spId;
        }
        return map;
    }

    /// <summary>
    /// Ghi <c>account_shops.sp_shop_id</c> (shop_id Shopee ĐÃ XÁC MINH qua <c>shop_info</c>) cho đúng (tài khoản, shop của picker). Chỗ ghi DUY NHẤT từ 10/12/2026:
    /// bước "Đồng bộ SP" của check đơn đã bỏ (commit f79845b) nên vòng "Tự động Product Man" của cửa sổ list shop (Shopee.ProductMan.XemLane) ghi thay — <c>TimTaiKhoanMoShop</c> bậc (b) đọc nó để
    /// map shop Product Man → tài khoản check đơn. <b>Không bao giờ ghi đè bằng giá trị rỗng</b> (rỗng / khoảng trắng ⇒ không làm gì); chỉ UPDATE dòng đã có (dòng do bước đọc picker tạo), không tạo dòng ma.
    /// <para>Trước khi ghi áp lại các luật an toàn của <c>XacMinhShop</c> cũ (<see cref="QuyetDinhGhiSpShopId"/>): KHÔNG ghi đè sp_shop_id / shop_id KHÁC đã lưu, KHÔNG ghi một shop_id đã là của dòng KHÁC cùng tài khoản,
    /// và khi bằng chứng chỉ là TÊN (<paramref name="khopTheoTenThoi"/>) thì tên hiển thị phải DUY NHẤT trong tài khoản. Bị từ chối ⇒ trả <c>false</c> + <paramref name="lyDoTuChoi"/>.</para>
    /// <paramref name="tenShopInfo"/> (<c>shop_info.name</c>) ghi vào <c>sp_shop_ten</c> khi không rỗng. Trả <c>true</c> = có dòng được cập nhật.
    /// </summary>
    public bool GhiSpShopId(long accountId, string shopLogin, string spShopId, string? tenShopInfo = null, bool khopTheoTenThoi = false)
        => GhiSpShopId(accountId, shopLogin, spShopId, tenShopInfo, khopTheoTenThoi, out _);

    /// <inheritdoc cref="GhiSpShopId(long, string, string, string?, bool)"/>
    public bool GhiSpShopId(long accountId, string shopLogin, string spShopId, string? tenShopInfo, bool khopTheoTenThoi, out string? lyDoTuChoi)
    {
        lyDoTuChoi = null;
        if (string.IsNullOrWhiteSpace(shopLogin) || string.IsNullOrWhiteSpace(spShopId))
        {
            return false;
        }

        var login = shopLogin.Trim();
        var spId = spShopId.Trim();
        using var conn = _db.OpenConnection();

        // Đọc các dòng của tài khoản để áp luật (cùng connection ⇒ không có khe giữa đọc và ghi trong tiến trình này).
        var cac = new List<DongShopTaiKhoan>();
        using (var doc = conn.CreateCommand())
        {
            doc.CommandText = "SELECT shop_login, shop_name, shop_id, sp_shop_id FROM account_shops WHERE account_id = $a;";
            doc.Parameters.AddWithValue("$a", accountId);
            using var r = doc.ExecuteReader();
            while (r.Read())
            {
                cac.Add(new DongShopTaiKhoan(
                    r.IsDBNull(0) ? string.Empty : r.GetString(0),
                    r.IsDBNull(1) ? null : r.GetString(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3)));
            }
        }

        var (ghi, ly) = QuyetDinhGhiSpShopId(cac, login, spId, khopTheoTenThoi);
        if (!ghi)
        {
            lyDoTuChoi = ly;
            return false;
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"UPDATE account_shops SET sp_shop_id = $spId, sp_shop_ten = COALESCE($ten, sp_shop_ten), updated_at = $now
    WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", login);
        cmd.Parameters.AddWithValue("$spId", spId);
        cmd.Parameters.AddWithValue("$ten", string.IsNullOrWhiteSpace(tenShopInfo) ? DBNull.Value : tenShopInfo.Trim());
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(DateTime.UtcNow));
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// PURE — có được ghi <c>sp_shop_id = spShopId</c> cho dòng <paramref name="shopLogin"/> không? (luật của <c>DongBoSanPham.XacMinhShop</c> cũ, khôi phục sau khi bỏ đồng bộ SP khỏi check đơn).
    /// Từ chối khi: (a) dòng đã có <c>sp_shop_id</c> (hoặc <c>shop_id</c> của kiểu vào thẳng) KHÁC; (b) shop_id này đã là shop_id / sp_shop_id của dòng KHÁC cùng tài khoản;
    /// (c) <paramref name="khopTheoTenThoi"/> (chỉ có tên làm bằng chứng — shop_id của dòng picker khác shop_id đọc được) mà tên hiển thị của dòng KHÔNG duy nhất trong tài khoản
    /// (hoặc rỗng), trừ khi tên đó bằng tên đăng nhập shop. Dòng không tồn tại ⇒ không ghi. Mọi lý do nói rõ cả hai bên.
    /// </summary>
    public static (bool Ghi, string? LyDo) QuyetDinhGhiSpShopId(
        IReadOnlyList<DongShopTaiKhoan> cacShopCuaTaiKhoan, string shopLogin, string spShopId, bool khopTheoTenThoi)
    {
        var id = (spShopId ?? string.Empty).Trim();
        var dong = cacShopCuaTaiKhoan.FirstOrDefault(s => string.Equals(s.ShopLogin?.Trim(), shopLogin?.Trim(), StringComparison.Ordinal));
        if (dong is null || id.Length == 0) { return (false, "không có dòng shop để ghi"); }
        var cuaMinh = $"shop \"{dong.ShopLogin}\"" + (string.IsNullOrWhiteSpace(dong.ShopName) ? "" : $" (tên hiển thị \"{dong.ShopName}\")");

        var shopIdVaoThang = ChuanIdSp(dong.ShopId);
        if (shopIdVaoThang is not null && shopIdVaoThang != id)
        {
            return (false, $"shop_id đọc được {id} KHÁC shop_id {shopIdVaoThang} đã lưu của {cuaMinh} — không ghi sp_shop_id.");
        }

        var daCo = ChuanIdSp(dong.SpShopId);
        if (daCo is not null && daCo != id)
        {
            return (false, $"shop_id đọc được {id} KHÁC sp_shop_id {daCo} đã xác minh trước đó cho {cuaMinh} — không ghi đè.");
        }

        foreach (var khac in cacShopCuaTaiKhoan)
        {
            if (ReferenceEquals(khac, dong) || string.Equals(khac.ShopLogin?.Trim(), dong.ShopLogin?.Trim(), StringComparison.Ordinal)) { continue; }
            if (ChuanIdSp(khac.SpShopId) == id || ChuanIdSp(khac.ShopId) == id)
            {
                return (false, $"shop_id {id} đã là shop_id của shop KHÁC trong tài khoản (\"{khac.ShopLogin}\") — không ghi cho {cuaMinh}.");
            }
        }

        if (khopTheoTenThoi && shopIdVaoThang is null && daCo is null)
        {
            // Bằng chứng chỉ là TÊN: chỉ đủ chắc khi tên hiển thị DUY NHẤT trong tài khoản (hai shop trùng tên thì khớp tên không phân biệt được shop nào) — hoặc tên bằng tên đăng nhập shop.
            var ten = ChuanTenSp(dong.ShopName);
            var bangLogin = ten.Length > 0 && ten == ChuanTenSp(dong.ShopLogin);
            if (!bangLogin)
            {
                if (ten.Length == 0)
                {
                    return (false, $"chỉ khớp theo tên mà {cuaMinh} không có tên hiển thị — không ghi sp_shop_id.");
                }
                if (cacShopCuaTaiKhoan.Count(s => ChuanTenSp(s.ShopName) == ten) != 1)
                {
                    return (false, $"chỉ khớp theo tên nhưng tên hiển thị của {cuaMinh} KHÔNG duy nhất trong tài khoản — không ghi sp_shop_id.");
                }
            }
        }

        return (true, null);
    }

    private static string? ChuanIdSp(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Chuẩn so tên: bỏ hoa thường, cắt đầu/cuối, gộp khoảng trắng lặp, chuẩn Unicode (dấu tiếng Việt). (Bản của <c>DongBoSanPham.ChuanTen</c> cũ.)</summary>
    internal static string ChuanTenSp(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) { return string.Empty; }
        var sb = new StringBuilder();
        var truocLaCach = false;
        foreach (var ch in s.Normalize(NormalizationForm.FormC).Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!truocLaCach) { sb.Append(' '); }
                truocLaCach = true;
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
                truocLaCach = false;
            }
        }
        return sb.ToString();
    }
}
