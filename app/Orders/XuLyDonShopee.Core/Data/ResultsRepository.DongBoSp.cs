using System.Globalization;
using Microsoft.Data.Sqlite;

namespace XuLyDonShopee.Core.Data;

/// <summary>Trạng thái "Đồng bộ SP" của MỘT shop trong <c>account_shops</c> (xem <c>Database.cs</c> về từng cột). Mọi mốc là UTC.</summary>
public sealed record TrangThaiDongBoSp(
    string ShopLogin, string? ShopName, string? ShopId,
    DateTime? SpSyncAt, DateTime? SpSyncThuAt, string? SpSyncLoi, string? SpShopId,
    string? SpYeuCau, int SpYeuCauLan, bool SpDaTuGhep, DateTime? SpGhepThuAt,
    bool SpTenKhop = false, int SpSyncLanLoi = 0, DateTime? SpYeuCauLuc = null, string? SpShopTen = null, bool SpBat = false);

// Phần "Đồng bộ SP sau check đơn" của kho kết quả theo shop. TẤT CẢ ghi bằng UPSERT chỉ đụng cột của mình (cùng khuôn SetReturnCount) nên:
//  · ghi được cả khi shop chưa có dòng;
//  · không làm mất tên shop / thứ tự / mốc trả hàng; và UpsertShops (ON CONFLICT chỉ sửa shop_name, sort_order, shop_id, updated_at)
//    không làm mất các cột này.
//
// SỔ LẦN THỬ (vòng sửa 1): `BatDauThuDongBoSp` TÍNH một lần thử (sp_sync_thu_at + sp_yeu_cau_lan). Sau nó MỌI đường kết thúc phải là một trong ba:
//   · thành công            → `GhiDongBoSpThanhCong`   (lần thử được tính, lỗi liên tiếp về 0)
//   · lỗi của SHOP          → `GhiDongBoSpLoi`         (lần thử được tính, lỗi liên tiếp +1)
//   · người dùng HUỶ        → `HoanThuDongBoSp`        (HOÀN: sp_sync_thu_at và sp_yeu_cau_lan về như trước lượt; không ghi lỗi)
// Vòng sửa 2 (T1/T3): đã đọc trọn SP từ Shopee thì KHÔNG BAO GIỜ hoàn vì lỗi đẩy Hub / App — hoàn chỉ còn cho người dùng huỷ (ct đã huỷ). Runner bỏ callback vì quá hạn /
// lỗi lạ ⇒ App đóng bằng lỗi shop. Không có đường thứ tư — `DongBoSanPhamVong` đóng lượt qua MỘT cửa duy nhất để bảo đảm điều đó (test liệt kê từng đường).
public partial class ResultsRepository
{
    private const string CotDongBoSp =
        "shop_login, shop_name, shop_id, sp_sync_at, sp_sync_thu_at, sp_sync_loi, sp_shop_id, sp_yeu_cau, sp_yeu_cau_lan, sp_da_tu_ghep, sp_ghep_thu_at, "
        + "sp_ten_khop, sp_sync_lan_loi, sp_yeu_cau_luc, sp_shop_ten, sp_bat";

    private static DateTime? DocMoc(SqliteDataReader r, int i)
        => r.IsDBNull(i) || string.IsNullOrWhiteSpace(r.GetString(i))
            ? null
            : DateTime.TryParse(r.GetString(i), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : null;

    private static string? DocChuoiHoacNull(SqliteDataReader r, int i)
        => r.IsDBNull(i) || string.IsNullOrWhiteSpace(r.GetString(i)) ? null : r.GetString(i);

    private static object MocHoacNull(DateTime? moc)
        => moc is { } m ? DbSerialization.FormatDate(m.ToUniversalTime()) : DBNull.Value;

    /// <summary>Trạng thái đồng bộ SP của MỌI shop của tài khoản (theo thứ tự trang shop, như <see cref="GetShops"/>).</summary>
    public IReadOnlyList<TrangThaiDongBoSp> GetDongBoSpTheoTaiKhoan(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"SELECT {CotDongBoSp} FROM account_shops
    WHERE account_id = $a
    ORDER BY CASE WHEN sort_order IS NULL THEN 1 ELSE 0 END, sort_order, COALESCE(shop_name, shop_login);";
        cmd.Parameters.AddWithValue("$a", accountId);
        var ds = new List<TrangThaiDongBoSp>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            ds.Add(new TrangThaiDongBoSp(
                r.GetString(0), DocChuoiHoacNull(r, 1), DocChuoiHoacNull(r, 2),
                DocMoc(r, 3), DocMoc(r, 4), DocChuoiHoacNull(r, 5), DocChuoiHoacNull(r, 6),
                DocChuoiHoacNull(r, 7), r.IsDBNull(8) ? 0 : r.GetInt32(8), !r.IsDBNull(9) && r.GetInt32(9) != 0, DocMoc(r, 10),
                !r.IsDBNull(11) && r.GetInt32(11) != 0, r.IsDBNull(12) ? 0 : r.GetInt32(12), DocMoc(r, 13), DocChuoiHoacNull(r, 14),
                !r.IsDBNull(15) && r.GetInt32(15) != 0));
        }

        return ds;
    }

    /// <summary>Trạng thái của MỘT shop (so khoá theo từng byte như SQL); chưa có dòng ⇒ null.</summary>
    public TrangThaiDongBoSp? GetDongBoSp(long accountId, string shopLogin)
        => string.IsNullOrWhiteSpace(shopLogin)
            ? null
            : GetDongBoSpTheoTaiKhoan(accountId).FirstOrDefault(s => string.Equals(s.ShopLogin, shopLogin.Trim(), StringComparison.Ordinal));

    /// <summary>
    /// Nhãn các shop của <b>lần đọc danh sách shop GẦN NHẤT</b> (các dòng mang <c>updated_at</c> lớn nhất — <see cref="UpsertShops"/> ghi cùng một mốc cho cả lượt đọc;
    /// các ghi khác của bảng không đụng <c>updated_at</c> của dòng đã có). <c>null</c> = KHÔNG xác định được (không có dòng nào / mốc hỏng) — người gọi tự quyết.
    /// <para>CHỈ xét dòng có <c>sort_order</c> khác null (vòng sửa 2, T7): chỉ <see cref="UpsertShops"/> đặt thứ tự trang shop; dòng do <c>SetReturnCount</c> /
    /// <c>BatDauThuDongBoSp</c> chèn (shop lạ, <c>sort_order</c> null, <c>updated_at</c> = lúc chèn, MỚI hơn mọi lượt đọc danh sách) mà tính vào thì lấn mốc
    /// lớn nhất và nút chỉ đặt được cho đúng dòng lạ ấy.</para>
    /// Shop đã rời danh sách của Shopee vẫn còn dòng cũ trong bảng; nút "Đồng bộ SP ngay" không được đặt yêu cầu cho chúng (vòng sau không bao giờ tới shop đó,
    /// yêu cầu treo mãi).
    /// </summary>
    public IReadOnlyList<string>? LayShopLanDocGanNhat(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT shop_login, updated_at FROM account_shops WHERE account_id = $a AND sort_order IS NOT NULL;";
        cmd.Parameters.AddWithValue("$a", accountId);
        var dong = new List<(string Login, DateTime? Moc)>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                dong.Add((r.GetString(0), DocMoc(r, 1)));
            }
        }

        if (dong.Count == 0 || dong.Any(d => d.Moc is null))
        {
            return null;
        }

        var max = dong.Max(d => d.Moc!.Value);
        return dong.Where(d => d.Moc == max).Select(d => d.Login).ToList();
    }

    /// <summary>Đặt yêu cầu cho MỌI shop của tài khoản, mốc đặt = bây giờ (tiện cho test / công cụ). Nút dùng bản đủ tham số.</summary>
    public int DatYeuCauDongBoSp(long accountId, string maYeuCau) => DatYeuCauDongBoSp(accountId, maYeuCau, DateTime.UtcNow, null);

    /// <summary>
    /// Nút "Đồng bộ SP ngay": đặt <c>sp_yeu_cau</c> = <paramref name="maYeuCau"/>, <c>sp_yeu_cau_lan</c> = 0, <c>sp_yeu_cau_luc</c> = <paramref name="nowUtc"/> cho các shop
    /// trong <paramref name="chiShop"/> (so từng byte) — <c>null</c> = MỌI shop của tài khoản. Bấm lần hai chỉ ĐỔI MÃ (không nhân đôi gì). Trả số shop đã đặt.
    /// </summary>
    public int DatYeuCauDongBoSp(long accountId, string maYeuCau, DateTime nowUtc, IReadOnlyCollection<string>? chiShop = null)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        var so = 0;
        var luc = DbSerialization.FormatDate(nowUtc.ToUniversalTime());
        if (chiShop is null)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE account_shops SET sp_yeu_cau = $ma, sp_yeu_cau_lan = 0, sp_yeu_cau_luc = $luc WHERE account_id = $a;";
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.Parameters.AddWithValue("$ma", maYeuCau);
            cmd.Parameters.AddWithValue("$luc", luc);
            so = cmd.ExecuteNonQuery();
        }
        else
        {
            foreach (var login in chiShop.Distinct(StringComparer.Ordinal))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE account_shops SET sp_yeu_cau = $ma, sp_yeu_cau_lan = 0, sp_yeu_cau_luc = $luc WHERE account_id = $a AND shop_login = $login;";
                cmd.Parameters.AddWithValue("$a", accountId);
                cmd.Parameters.AddWithValue("$ma", maYeuCau);
                cmd.Parameters.AddWithValue("$luc", luc);
                cmd.Parameters.AddWithValue("$login", login);
                so += cmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return so;
    }

    /// <summary>
    /// Bắt đầu MỘT lần thử: <c>sp_sync_thu_at</c> = <paramref name="nowUtc"/>; nếu shop đang có yêu cầu thì <c>sp_yeu_cau_lan</c> + 1. Gọi TRƯỚC khi
    /// động tới Shopee. Sau đó phải kết thúc đúng một trong ba đường — xem ghi chú đầu file.
    /// </summary>
    public void BatDauThuDongBoSp(long accountId, string shopLogin, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, sp_sync_thu_at, updated_at)
    VALUES ($a, $login, $now, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_sync_thu_at = $now,
        sp_yeu_cau_lan = CASE WHEN sp_yeu_cau IS NOT NULL THEN sp_yeu_cau_lan + 1 ELSE sp_yeu_cau_lan END;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(nowUtc.ToUniversalTime()));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// HOÀN một lần thử (CHỈ khi người dùng / khung ngoài HUỶ lượt — vòng sửa 2, T1/T3; mọi lỗi sau khi đã đọc trọn SP là lỗi của shop, không hoàn): <c>sp_sync_thu_at</c> về
    /// <paramref name="thuAtTruoc"/> (null = chưa thử lần nào) và <c>sp_yeu_cau_lan</c> − 1 nếu yêu cầu VẪN là <paramref name="yeuCauDaDoc"/> (mã đọc lúc bắt đầu;
    /// người dùng bấm lại giữa lượt thì lần của yêu cầu mới vốn đã là 0). KHÔNG ghi lỗi, KHÔNG đụng <c>sp_sync_lan_loi</c>.
    /// </summary>
    public void HoanThuDongBoSp(long accountId, string shopLogin, DateTime? thuAtTruoc, string? yeuCauDaDoc)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"UPDATE account_shops SET sp_sync_thu_at = $truoc,
        sp_yeu_cau_lan = CASE WHEN sp_yeu_cau IS NOT NULL AND sp_yeu_cau IS $ma AND sp_yeu_cau_lan > 0 THEN sp_yeu_cau_lan - 1 ELSE sp_yeu_cau_lan END
    WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$truoc", MocHoacNull(thuAtTruoc));
        cmd.Parameters.AddWithValue("$ma", (object?)yeuCauDaDoc ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// ĐỒNG BỘ ĐƯỢC: <c>sp_sync_at</c> = <paramref name="nowUtc"/>, <c>sp_shop_id</c> = <paramref name="spShopId"/>, <c>sp_ten_khop</c> = <paramref name="tenKhop"/>,
    /// <c>sp_shop_ten</c> = <paramref name="tenShopInfo"/> (<c>shop_info.name</c> đọc được — cột "Đồng bộ SP" dùng nó khi shop chưa ghép được vì tên không khớp), xoá
    /// <c>sp_sync_loi</c>, <c>sp_sync_lan_loi</c> về 0.
    /// Yêu cầu của nút chỉ được xoá khi nó VẪN BẰNG <paramref name="yeuCauDaDoc"/> (mã đọc lúc bắt đầu lượt): người dùng bấm lại giữa lúc đang
    /// đồng bộ thì mã mới khác mã đã đọc ⇒ yêu cầu mới còn nguyên, lần sau vẫn đồng bộ. Một UPDATE duy nhất nên không có khe hở giữa đọc và xoá.
    /// </summary>
    public void GhiDongBoSpThanhCong(long accountId, string shopLogin, string spShopId, DateTime nowUtc, string? yeuCauDaDoc, bool tenKhop = false, string? tenShopInfo = null)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, sp_sync_at, sp_shop_id, sp_ten_khop, sp_shop_ten, updated_at)
    VALUES ($a, $login, $now, $spId, $khop, $ten, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_sync_at = $now, sp_shop_id = $spId, sp_ten_khop = $khop, sp_shop_ten = $ten, sp_sync_loi = NULL, sp_sync_lan_loi = 0,
        sp_yeu_cau_lan = CASE WHEN sp_yeu_cau IS $ma THEN 0 ELSE sp_yeu_cau_lan END,
        sp_yeu_cau_luc = CASE WHEN sp_yeu_cau IS $ma THEN NULL ELSE sp_yeu_cau_luc END,
        sp_yeu_cau = CASE WHEN sp_yeu_cau IS $ma THEN NULL ELSE sp_yeu_cau END;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(nowUtc.ToUniversalTime()));
        cmd.Parameters.AddWithValue("$spId", spShopId);
        cmd.Parameters.AddWithValue("$khop", tenKhop ? 1 : 0);
        cmd.Parameters.AddWithValue("$ten", string.IsNullOrWhiteSpace(tenShopInfo) ? DBNull.Value : tenShopInfo.Trim());
        cmd.Parameters.AddWithValue("$ma", (object?)yeuCauDaDoc ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Lần thử gần nhất THẤT BẠI (lỗi của shop, HOẶC lỗi đẩy Hub sau khi đã đọc trọn SP — vòng sửa 2, T1): ghi <c>sp_sync_loi</c> và (khi <paramref name="tinhLanLoi"/>)
    /// <c>sp_sync_lan_loi</c> + 1 — khoảng chờ tự động giãn dần theo số này. KHÔNG đụng <c>sp_sync_at</c> (lần đồng bộ được gần nhất vẫn là mốc cũ).
    /// <paramref name="tinhLanLoi"/> = false chỉ để GHI CHÚ không giãn lịch. <paramref name="soLanLoiThem"/> &gt; 1 = lỗi NẶNG (vd con trỏ hỏng hai lượt ghé liên tiếp: tự động chờ hết N ngày — khoảng chờ chạm trần).
    /// </summary>
    public void GhiDongBoSpLoi(long accountId, string shopLogin, string loi, bool tinhLanLoi = true, int soLanLoiThem = 1)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, sp_sync_loi, sp_sync_lan_loi, updated_at)
    VALUES ($a, $login, $loi, $them, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_sync_loi = $loi, sp_sync_lan_loi = sp_sync_lan_loi + $them;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$loi", loi.Length > 500 ? loi[..500] : loi);
        cmd.Parameters.AddWithValue("$them", tinhLanLoi ? Math.Max(1, soLanLoiThem) : 0);
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(DateTime.UtcNow));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Bỏ yêu cầu của nút (thử quá trần / quá 30 ngày) — CHỈ khi nó vẫn bằng <paramref name="yeuCauDaDoc"/>. KHÔNG đụng <c>sp_sync_loi</c>.</summary>
    public void BoYeuCauDongBoSp(long accountId, string shopLogin, string? yeuCauDaDoc)
    {
        if (string.IsNullOrWhiteSpace(shopLogin) || yeuCauDaDoc is null)
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE account_shops SET sp_yeu_cau = NULL, sp_yeu_cau_lan = 0, sp_yeu_cau_luc = NULL WHERE account_id = $a AND shop_login = $login AND sp_yeu_cau IS $ma;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$ma", yeuCauDaDoc);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Hub báo máy khác / bấm tay đã đồng bộ shop này lúc <paramref name="mocUtc"/> ⇒ nhớ mốc đó làm <c>sp_sync_at</c> (khỏi đọc lại Shopee) và coi như
    /// "ổn": xoá <c>sp_sync_loi</c>, đưa <c>sp_sync_lan_loi</c> về 0 (vòng sửa 1, H1 — lỗi cũ không được treo cạnh một mốc mới).
    /// </summary>
    public void GhiSpSyncAtTuHub(long accountId, string shopLogin, DateTime mocUtc)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, sp_sync_at, updated_at)
    VALUES ($a, $login, $moc, $moc)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_sync_at = $moc, sp_sync_loi = NULL, sp_sync_lan_loi = 0;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$moc", DbSerialization.FormatDate(mocUtc.ToUniversalTime()));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Đã TỰ GHÉP (hoặc thấy shop ĐÃ có ghép — của người dùng) ⇒ không bao giờ tự ghép lại, kể cả khi người dùng bỏ ghép sau đó.</summary>
    public void DatDaTuGhep(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, sp_da_tu_ghep, updated_at)
    VALUES ($a, $login, 1, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_da_tu_ghep = 1;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(DateTime.UtcNow));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Ghi mốc THỬ ghép (chặn thử ghép lại quá một lần mỗi 24 giờ).</summary>
    public void GhiMocThuGhep(long accountId, string shopLogin, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, sp_ghep_thu_at, updated_at)
    VALUES ($a, $login, $now, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_ghep_thu_at = $now;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(nowUtc.ToUniversalTime()));
        cmd.ExecuteNonQuery();
    }
}
