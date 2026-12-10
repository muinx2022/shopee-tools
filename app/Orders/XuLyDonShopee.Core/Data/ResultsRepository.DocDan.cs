using System.Globalization;
using Microsoft.Data.Sqlite;

namespace XuLyDonShopee.Core.Data;

/// <summary>
/// Tiến độ MỘT lượt ĐỌC DẦN danh sách SP của một shop (<c>sp_doc_dan</c>) — plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md, B2. Một lượt kéo dài nhiều ngày: mỗi lượt ghé
/// (cuối flow shop của vòng check đơn) đọc tối đa K việc rồi COMMIT. Mọi mốc là UTC.
/// <para>Vòng sửa 4: <see cref="TotalMaxLive"/> / <see cref="TotalMaxDraft"/> = total LỚN NHẤT của MỌI trang đã đọc của danh sách (E1; kể cả các trang giữa và trang xác nhận) — số dùng để so "thiếu"; <see cref="TotalLive"/> /
/// <see cref="TotalDraft"/> giữ total trang đầu cho phần cho phép thiếu của D4. <see cref="ChotDaGui"/> + <see cref="ChotSyncId"/> + <see cref="ChotIdMat"/> = KẾ HOẠCH CHỐT đã tính và (sắp) gửi cho Hub (E2): lượt ghé sau gửi lại ĐÚNG kế hoạch
/// này (id cách nhau bằng dấu phẩy), không tính lại luật chốt.</para>
/// <para><see cref="TotalLive"/> / <see cref="TotalDraft"/> = LỚN NHẤT của total trang đầu và trang cuối của danh sách (vòng sửa 1 phần B, B3). <see cref="LanDoc"/> = đây là lần đọc thứ mấy của danh sách hiện tại (1 hoặc 2):
/// hết danh sách mà số id đã thấy thiếu so với total thì đọc lại MỘT lần (giữ id đã thấy), lần 2 vẫn thiếu thì bỏ lượt. <see cref="KhongTienTrienTuUtc"/> = mốc lượt ghé ĐẦU TIÊN của chuỗi lượt ghé liền không
/// tiến triển (null = lượt ghé gần nhất có tiến triển) — quá <c>DocDanSp.HanKhongTienTrienNgay</c> ngày thì bỏ lượt (B5).</para>
/// <para><see cref="Pha"/> (cột <c>pha</c>, không có CHECK): <c>live</c> → <c>xn-live</c> → <c>draft</c> → <c>xn-draft</c> → <c>doi-chieu</c> → <c>chot</c>. <c>xn-*</c> = pha XÁC NHẬN (vòng sửa 2, C1): đọc lại TRANG 1 của danh sách vừa đọc hết ở một lượt ghé SAU.</para>
/// </summary>
public sealed record TienDoDocDan(
    string ShopLogin, string ShopId, string HubUrl, DateTime BatDauUtc, string Pha, string? Cursor, int Page, int Size, int SoTrang,
    long? TotalLive, long? TotalDraft, int ConTroHong, int LoiLienTiep, int DoiChungHong, long TongDong, long TongKhongDoc, long TongThieuSku, int SoGhe,
    DateTime CapNhatUtc, int LanDoc = 1, DateTime? KhongTienTrienTuUtc = null, long? TotalMaxLive = null, long? TotalMaxDraft = null,
    bool ChotDaGui = false, string? ChotSyncId = null, string? ChotIdMat = null);

/// <summary>Một SP Hub đang giữ mà lượt đọc không thấy (<c>sp_doc_dan_nghi_van</c>) cùng kết quả kiểm từng lần. <see cref="KetLuan"/>: null (chưa xong) | "con" | "khong-con".</summary>
public sealed record NghiVanSp(long ItemId, bool IsDraft, int SoLanKhongCon, int SoLanNull, string? GheCuoi, string? KetLuan);

/// <summary>Phanh của MỘT tài khoản (<c>sp_phanh</c>): số trang mỗi lượt ghé hiện tại, số vòng sạch liền, số vòng 429 liền, mốc chặn 24 giờ.</summary>
public sealed record PhanhSp(int TrangMoiLuot, int VongSach, int Vong429LienTiep, DateTime? ChanToiUtc, string? LyDo);

// Phần "đọc dần" của kho kết quả theo shop. Quy ước ghi (khuôn ResultsRepository.DongBoSp): UPSERT chỉ đụng cột của mình; MỘT lượt ghé = MỘT transaction (`LuuGheSp`), chỉ gọi SAU khi Hub đã
// nhận phần tạm — nên mất điện / tắt app giữa chừng chỉ làm lượt sau đọc lại đúng các trang đó (upsert Hub idempotent), không bao giờ để DB "đã đọc" mà Hub chưa có.
public partial class ResultsRepository
{
    private const string CotTienDo =
        "shop_login, shop_id, hub_url, bat_dau_utc, pha, cursor, page, size, so_trang, total_live, total_draft, con_tro_hong, loi_lien_tiep, doi_chung_hong, "
        + "tong_dong, tong_khong_doc, tong_thieu_sku, so_ghe, cap_nhat_utc, lan_doc, khong_tien_trien_tu_utc, total_max_live, total_max_draft, chot_da_gui, chot_sync_id, chot_id_mat";

    private static DateTime DocMocBatBuoc(SqliteDataReader r, int i)
        => DateTime.TryParse(r.GetString(i), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : DateTime.UtcNow;

    private static TienDoDocDan DocTienDo(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), DocMocBatBuoc(r, 3), r.GetString(4), DocChuoiHoacNull(r, 5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(8),
        r.IsDBNull(9) ? null : r.GetInt64(9), r.IsDBNull(10) ? null : r.GetInt64(10), r.GetInt32(11), r.GetInt32(12), r.GetInt32(13),
        r.GetInt64(14), r.GetInt64(15), r.GetInt64(16), r.GetInt32(17), DocMocBatBuoc(r, 18), r.IsDBNull(19) ? 1 : Math.Max(1, r.GetInt32(19)), DocMoc(r, 20),
        r.IsDBNull(21) ? null : r.GetInt64(21), r.IsDBNull(22) ? null : r.GetInt64(22), !r.IsDBNull(23) && r.GetInt32(23) != 0, DocChuoiHoacNull(r, 24), DocChuoiHoacNull(r, 25));

    /// <summary>Tiến độ lượt đọc dần của shop; chưa có lượt dở ⇒ null.</summary>
    public TienDoDocDan? GetTienDoDocDan(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return null;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {CotTienDo} FROM sp_doc_dan WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        using var r = cmd.ExecuteReader();
        return r.Read() ? DocTienDo(r) : null;
    }

    /// <summary>Tiến độ lượt đọc dần của MỌI shop của tài khoản (cho cột "Đồng bộ SP" — một lần đọc cho cả lưới).</summary>
    public IReadOnlyList<TienDoDocDan> GetTienDoDocDanTheoTaiKhoan(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {CotTienDo} FROM sp_doc_dan WHERE account_id = $a;";
        cmd.Parameters.AddWithValue("$a", accountId);
        var ds = new List<TienDoDocDan>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            ds.Add(DocTienDo(r));
        }

        return ds;
    }

    /// <summary>MỌI SP đã thấy trong lượt (item_id → status).</summary>
    public Dictionary<long, string> GetDaThay(long accountId, string shopLogin)
    {
        var kq = new Dictionary<long, string>();
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return kq;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT item_id, status FROM sp_doc_dan_da_thay WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            kq[r.GetInt64(0)] = r.GetString(1);
        }

        return kq;
    }

    /// <summary>Số SP đã thấy của lượt (rẻ hơn kéo cả danh sách) — hiện ở cột trạng thái "đang đọc 1.200/5.000".</summary>
    public int DemDaThay(long accountId, string shopLogin)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sp_doc_dan_da_thay WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Danh sách nghi vấn của lượt (mọi dòng, kể cả đã có kết luận).</summary>
    public List<NghiVanSp> GetNghiVan(long accountId, string shopLogin)
    {
        var kq = new List<NghiVanSp>();
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return kq;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT item_id, is_draft, so_lan_khong_con, so_lan_null, ghe_cuoi, ket_luan FROM sp_doc_dan_nghi_van WHERE account_id = $a AND shop_login = $login ORDER BY item_id;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            kq.Add(new NghiVanSp(r.GetInt64(0), r.GetInt32(1) != 0, r.GetInt32(2), r.GetInt32(3), DocChuoiHoacNull(r, 4), DocChuoiHoacNull(r, 5)));
        }

        return kq;
    }

    /// <summary>
    /// COMMIT MỘT LƯỢT GHÉ — MỘT transaction: ghi tiến độ (UPSERT dòng <c>sp_doc_dan</c>), các SP vừa thấy, các dòng nghi vấn (ghi đè theo item_id).
    /// <paramref name="batDauMoi"/> = lượt MỚI: xoá sạch <c>da_thay</c> + <c>nghi_van</c> cũ của shop trước (không để dư sót của lượt đã bỏ lẫn vào lượt này).
    /// Gọi SAU khi Hub đã nhận phần tạm (hoặc khi lượt ghé không có gì để đẩy).
    /// </summary>
    public void LuuGheSp(long accountId, TienDoDocDan tienDo, bool batDauMoi, IReadOnlyCollection<(long ItemId, string Status)> daThayMoi,
        IReadOnlyCollection<NghiVanSp>? nghiVan, DateTime nowUtc)
    {
        var login = tienDo.ShopLogin.Trim();
        var now = DbSerialization.FormatDate(nowUtc.ToUniversalTime());
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        if (batDauMoi)
        {
            foreach (var bang in new[] { "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van" })
            {
                using var xoa = conn.CreateCommand();
                xoa.Transaction = tx;
                xoa.CommandText = $"DELETE FROM {bang} WHERE account_id = $a AND shop_login = $login;";
                xoa.Parameters.AddWithValue("$a", accountId);
                xoa.Parameters.AddWithValue("$login", login);
                xoa.ExecuteNonQuery();
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO sp_doc_dan (account_id, shop_login, shop_id, hub_url, bat_dau_utc, pha, cursor, page, size, so_trang, total_live, total_draft,
        con_tro_hong, loi_lien_tiep, doi_chung_hong, tong_dong, tong_khong_doc, tong_thieu_sku, so_ghe, cap_nhat_utc, lan_doc, khong_tien_trien_tu_utc,
        total_max_live, total_max_draft, chot_da_gui, chot_sync_id, chot_id_mat)
    VALUES ($a, $login, $shopId, $hub, $bd, $pha, $cur, $page, $size, $st, $tl, $td, $cth, $llt, $dch, $tdong, $tkd, $tts, $sg, $now, $ld, $ktt, $tml, $tmd, $cdg, $csi, $cim)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET shop_id = $shopId, hub_url = $hub, bat_dau_utc = $bd, pha = $pha, cursor = $cur, page = $page, size = $size,
        so_trang = $st, total_live = $tl, total_draft = $td, con_tro_hong = $cth, loi_lien_tiep = $llt, doi_chung_hong = $dch, tong_dong = $tdong,
        tong_khong_doc = $tkd, tong_thieu_sku = $tts, so_ghe = $sg, cap_nhat_utc = $now, lan_doc = $ld, khong_tien_trien_tu_utc = $ktt,
        total_max_live = $tml, total_max_draft = $tmd, chot_da_gui = $cdg, chot_sync_id = $csi, chot_id_mat = $cim;";
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.Parameters.AddWithValue("$login", login);
            cmd.Parameters.AddWithValue("$shopId", tienDo.ShopId);
            cmd.Parameters.AddWithValue("$hub", tienDo.HubUrl);
            cmd.Parameters.AddWithValue("$bd", DbSerialization.FormatDate(tienDo.BatDauUtc.ToUniversalTime()));
            cmd.Parameters.AddWithValue("$pha", tienDo.Pha);
            cmd.Parameters.AddWithValue("$cur", (object?)tienDo.Cursor ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$page", tienDo.Page);
            cmd.Parameters.AddWithValue("$size", tienDo.Size);
            cmd.Parameters.AddWithValue("$st", tienDo.SoTrang);
            cmd.Parameters.AddWithValue("$tl", (object?)tienDo.TotalLive ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$td", (object?)tienDo.TotalDraft ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cth", tienDo.ConTroHong);
            cmd.Parameters.AddWithValue("$llt", tienDo.LoiLienTiep);
            cmd.Parameters.AddWithValue("$dch", tienDo.DoiChungHong);
            cmd.Parameters.AddWithValue("$tdong", tienDo.TongDong);
            cmd.Parameters.AddWithValue("$tkd", tienDo.TongKhongDoc);
            cmd.Parameters.AddWithValue("$tts", tienDo.TongThieuSku);
            cmd.Parameters.AddWithValue("$sg", tienDo.SoGhe);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$ld", Math.Max(1, tienDo.LanDoc));
            cmd.Parameters.AddWithValue("$ktt", MocHoacNull(tienDo.KhongTienTrienTuUtc));
            cmd.Parameters.AddWithValue("$tml", (object?)tienDo.TotalMaxLive ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tmd", (object?)tienDo.TotalMaxDraft ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cdg", tienDo.ChotDaGui ? 1 : 0);
            cmd.Parameters.AddWithValue("$csi", (object?)tienDo.ChotSyncId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cim", (object?)tienDo.ChotIdMat ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        foreach (var (itemId, status) in daThayMoi)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO sp_doc_dan_da_thay (account_id, shop_login, item_id, status, lan_thay_utc) VALUES ($a, $login, $id, $st, $now)
    ON CONFLICT(account_id, shop_login, item_id) DO UPDATE SET status = $st, lan_thay_utc = $now;";
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.Parameters.AddWithValue("$login", login);
            cmd.Parameters.AddWithValue("$id", itemId);
            cmd.Parameters.AddWithValue("$st", status);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.ExecuteNonQuery();
        }

        if (nghiVan is not null)
        {
            foreach (var n in nghiVan)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO sp_doc_dan_nghi_van (account_id, shop_login, item_id, is_draft, so_lan_khong_con, so_lan_null, ghe_cuoi, ket_luan)
    VALUES ($a, $login, $id, $dr, $kc, $nl, $gc, $kl)
    ON CONFLICT(account_id, shop_login, item_id) DO UPDATE SET is_draft = $dr, so_lan_khong_con = $kc, so_lan_null = $nl, ghe_cuoi = $gc, ket_luan = $kl;";
                cmd.Parameters.AddWithValue("$a", accountId);
                cmd.Parameters.AddWithValue("$login", login);
                cmd.Parameters.AddWithValue("$id", n.ItemId);
                cmd.Parameters.AddWithValue("$dr", n.IsDraft ? 1 : 0);
                cmd.Parameters.AddWithValue("$kc", n.SoLanKhongCon);
                cmd.Parameters.AddWithValue("$nl", n.SoLanNull);
                cmd.Parameters.AddWithValue("$gc", (object?)n.GheCuoi ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$kl", (object?)n.KetLuan ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    /// <summary>
    /// Lưu KẾ HOẠCH CHỐT (E2) NGAY TRƯỚC khi gửi lệnh chốt cho Hub: pha 'chot' + cờ đã gửi + syncId + danh sách id mất, vào dòng tiến độ ĐÃ CÓ của shop (không có dòng ⇒ không làm gì). Lượt ghé sau (mất phản hồi / app chết đúng
    /// lúc Hub đã nhận) đọc lại để gửi lại ĐÚNG kế hoạch, không tính lại luật chốt theo số SP Hub giữ sau lần chốt. Chỉ đụng cột của kế hoạch chốt + pha.
    /// </summary>
    public void LuuKeHoachChotDocDan(long accountId, string shopLogin, string syncId, string idMat)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE sp_doc_dan SET pha = 'chot', chot_da_gui = 1, chot_sync_id = $s, chot_id_mat = $i WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$s", syncId);
        cmd.Parameters.AddWithValue("$i", idMat);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Bỏ lượt dở của shop (tiến độ + đã thấy + nghi vấn). Idempotent.</summary>
    public void XoaTienDoDocDan(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var bang in new[] { "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {bang} WHERE account_id = $a AND shop_login = $login;";
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>
    /// Bỏ lượt dở vì LÝ DO KHÔNG PHẢI LỖI (Hub đổi / quá 21 ngày): xoá luôn mốc "lần thử gần nhất" + đếm lỗi liên tiếp để lượt MỚI được bắt đầu ngay ở lượt ghé này, không phải chờ 24 giờ
    /// của khoảng chờ thử lại (khoảng chờ đó dành cho shop hỏng, mà ở đây shop không hỏng).
    /// </summary>
    public void XoaMocThuDongBoSp(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE account_shops SET sp_sync_thu_at = NULL, sp_sync_lan_loi = 0 WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.ExecuteNonQuery();
    }

    /// <summary>Bỏ MỌI lượt dở của tài khoản + phanh — gọi khi quên shop / xoá shop / xoá tài khoản (shop đổi nghĩa thì tiến độ cũ hết ý nghĩa).</summary>
    public void XoaTienDoDocDanCuaTaiKhoan(long accountId, bool kemPhanh = true)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var bang in kemPhanh
                     ? new[] { "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van", "sp_phanh" }
                     : new[] { "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {bang} WHERE account_id = $a;";
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    // ── Phanh ──

    /// <summary>Phanh của tài khoản; chưa có dòng ⇒ null (người gọi dùng mặc định: trần cấu hình).</summary>
    public PhanhSp? GetPhanh(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT trang_moi_luot, vong_sach, vong_429_lien_tiep, chan_toi_utc, ly_do FROM sp_phanh WHERE account_id = $a;";
        cmd.Parameters.AddWithValue("$a", accountId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? new PhanhSp(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), DocMoc(r, 3), DocChuoiHoacNull(r, 4)) : null;
    }

    public void GhiPhanh(long accountId, PhanhSp phanh)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO sp_phanh (account_id, trang_moi_luot, vong_sach, vong_429_lien_tiep, chan_toi_utc, ly_do) VALUES ($a, $t, $vs, $v429, $chan, $ly)
    ON CONFLICT(account_id) DO UPDATE SET trang_moi_luot = $t, vong_sach = $vs, vong_429_lien_tiep = $v429, chan_toi_utc = $chan, ly_do = $ly;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$t", phanh.TrangMoiLuot);
        cmd.Parameters.AddWithValue("$vs", phanh.VongSach);
        cmd.Parameters.AddWithValue("$v429", phanh.Vong429LienTiep);
        cmd.Parameters.AddWithValue("$chan", MocHoacNull(phanh.ChanToiUtc));
        cmd.Parameters.AddWithValue("$ly", (object?)phanh.LyDo ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    // ── Tick "Đồng bộ SP" của từng shop ──

    /// <summary>Bật / tắt đồng bộ SP của MỘT shop (UPSERT chỉ cột <c>sp_bat</c>: ghi được cả khi shop chưa có dòng, không làm mất cột nào khác).</summary>
    public void DatSpBat(long accountId, string shopLogin, bool bat)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, sp_bat, updated_at) VALUES ($a, $login, $b, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_bat = $b;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$b", bat ? 1 : 0);
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(DateTime.UtcNow));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Bật / tắt đồng bộ SP của MỌI shop đang có dòng của tài khoản (ô tick ở tiêu đề cột). Trả số dòng đổi.</summary>
    public int DatSpBatTatCa(long accountId, bool bat)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE account_shops SET sp_bat = $b WHERE account_id = $a AND sp_bat <> $b;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$b", bat ? 1 : 0);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// LƯỢT GHÉ CÓ TIẾN TRIỂN (đã đẩy Hub + commit): ghi <c>sp_shop_id</c> / <c>sp_ten_khop</c> / <c>sp_shop_ten</c> (bằng chứng "shop này là shop nào" — dùng cho xác minh lượt sau và tự ghép),
    /// xoá <c>sp_sync_loi</c> và đưa <c>sp_sync_lan_loi</c> về 0. KHÔNG đụng <c>sp_sync_at</c> (chỉ chốt thành công mới ghi) và KHÔNG đụng yêu cầu của nút.
    /// </summary>
    public void GhiDongBoSpTienTrien(long accountId, string shopLogin, string spShopId, bool tenKhop, string? tenShopInfo)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, sp_shop_id, sp_ten_khop, sp_shop_ten, updated_at) VALUES ($a, $login, $spId, $khop, $ten, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_shop_id = $spId, sp_ten_khop = $khop, sp_shop_ten = $ten, sp_sync_loi = NULL, sp_sync_lan_loi = 0;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$spId", spShopId);
        cmd.Parameters.AddWithValue("$khop", tenKhop ? 1 : 0);
        cmd.Parameters.AddWithValue("$ten", string.IsNullOrWhiteSpace(tenShopInfo) ? DBNull.Value : tenShopInfo.Trim());
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(DateTime.UtcNow));
        cmd.ExecuteNonQuery();
    }
}
