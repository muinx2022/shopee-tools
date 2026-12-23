using Microsoft.Data.Sqlite;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Core.Data;

/// <summary>
/// Lưu/đọc "Kết quả chuẩn bị hàng" theo shop/ngày cho màn chi tiết tài khoản (tab "Shops"):
/// <list type="bullet">
/// <item><c>account_shops</c>: DANH SÁCH shop của mỗi tài khoản (khóa <c>(account_id, shop_login)</c>) — để cột
/// Shop hiện MỌI shop kể cả shop 0 đơn trong ngày. Ghi mỗi lượt đọc <c>/portal/shop</c> (callback shop-list).</item>
/// <item><c>prepare_daily</c>: SỐ đơn ĐÃ "chuẩn bị hàng" cộng dồn theo <c>(account_id, shop_login, day)</c> —
/// mỗi đơn arrange xong +1 (đếm theo ĐƠN, KHÔNG theo phiếu). <c>day</c> = <c>yyyy-MM-dd</c> giờ ĐỊA PHƯƠNG.</item>
/// <item><c>km_program_daily</c>: SỐ SẢN PHẨM nạp vào chương trình khuyến mãi, cộng dồn theo
/// <c>(account_id, shop_login, day, loai)</c> — nguồn của ba cột KM | Combo | Flash Sale. Xem
/// <see cref="CongSoSanPhamChuongTrinh"/>.</item>
/// </list>
/// <para>
/// KHÓA shop (<c>shop_login</c>) dùng chung một quy tắc ở CẢ hai bảng: <c>LoginName</c> (fallback <c>ShopName</c>)
/// — KHỚP với nhãn shop mà <c>OrdersBridgeSession</c> truyền cho callback đếm (biến <c>shopLogin</c> =
/// <c>LoginName</c> fallback <c>ShopName</c>) nên JOIN theo ngày ăn khớp kể cả khi shop thiếu tên đăng nhập.
/// </para>
/// </summary>
/// <summary>Thông tin một shop vừa bị xoá khỏi <c>account_shops</c> khi đồng bộ danh sách đầy đủ.</summary>
public sealed record ShopDaXoaChiTiet(string ShopLogin, long? ShopeeShopId);

/// <summary>Một mục đang chờ báo Hub ẩn khỏi danh bạ <c>shops</c> (<c>shop_prune_queue</c>).</summary>
public sealed record PendingShopPruneItem(string ShopLogin, string? AccountLogin, string QueuedAt);

public partial class ResultsRepository
{
    private readonly Database _db;

    public ResultsRepository(Database db) => _db = db;

    /// <summary>
    /// UPSERT danh sách shop của một tài khoản (thêm shop mới, cập nhật <c>shop_name</c> + <c>sort_order</c> +
    /// <c>updated_at</c> cho shop đã có). <c>shop_login</c> = <see cref="ShopListItem.LoginName"/> (fallback
    /// <see cref="ShopListItem.ShopName"/> — CÙNG quy tắc với nhãn đếm ở <c>OrdersBridgeSession</c>);
    /// <c>shop_name</c> = ShopName (fallback login) để hiển thị. Shop KHÔNG có cả login lẫn tên → bỏ (không định
    /// danh được). Ghi trong một transaction; danh sách rỗng → không chạm DB.
    /// <para>
    /// <c>sort_order</c> = vị trí shop trong <paramref name="shops"/> (0, 1, 2…) — ĐÚNG thứ tự trang
    /// <c>/portal/shop</c> của subaccount trả về, để <see cref="GetShops"/> hiện y hệt thứ tự người dùng thấy trên
    /// Shopee. Ghi cả ở nhánh UPDATE: lượt đọc sau Shopee đổi thứ tự thì app đổi theo.
    /// </para>
    /// <para>
    /// <paramref name="ghiShopId"/> = true (CHỈ tài khoản "vào thẳng banhang") ⇒ ghi thêm <c>shop_id</c> =
    /// <see cref="ShopListItem.ShopId"/> khi nó không rỗng. Mặc định false: với shop subacc, <c>ShopId</c> là
    /// <c>data-row-key</c> của picker — chưa chắc là shop_id thật của Shopee nên KHÔNG ghi.
    /// <para><b>shop_id CHỈ ĐƯỢC GHI KHI ĐANG NULL</b> (<c>COALESCE(shop_id, $shopId)</c>), không bao giờ ghi đè: nó là nguồn
    /// sự thật duy nhất để biết "shop đang đăng nhập có đúng shop của tài khoản không" — phiên so shop vừa đọc với nó và
    /// DỪNG vòng nếu khác (<c>VaoThangBanHang.QuyetDinhShopVaoThang</c>). Ghi đè im lặng ở đây là xoá mất đúng bằng chứng
    /// đó. Muốn đổi sang shop khác thì phải xoá dòng (<see cref="XoaShopCuaTaiKhoan"/>, gọi khi đổi kiểu đăng nhập).</para>
    /// </para>
    /// </summary>
    public void UpsertShops(long accountId, IEnumerable<ShopListItem> shops, bool ghiShopId = false)
        => DongBoShops(accountId, shops, ghiShopId, xoaShopKhongCon: false);

    /// <summary>
    /// Đồng bộ danh sách shop của một tài khoản: UPSERT mọi shop hợp lệ trong <paramref name="shops"/> (y hệt
    /// <see cref="UpsertShops"/> — giữ nguyên mốc trả hàng, số SP, <c>shop_id</c>/<c>sp_shop_id</c> của shop còn lại)
    /// VÀ — khi <paramref name="xoaShopKhongCon"/> = <c>true</c> và danh sách có ít nhất một shop hợp lệ —
    /// <b>XOÁ khỏi <c>account_shops</c></b> mọi shop cũ của tài khoản KHÔNG còn trong <paramref name="shops"/>.
    /// <para>Trả về danh sách <c>shop_login</c> đã bị xoá (rỗng nếu không xoá dòng nào). Chốt an toàn: danh sách rỗng
    /// hoặc toàn dòng không định danh được ⇒ <b>TUYỆT ĐỐI không xoá</b> (tránh trang chưa render quét sạch shop).</para>
    /// </summary>
    public IReadOnlyList<string> DongBoShops(
        long accountId, IEnumerable<ShopListItem> shops, bool ghiShopId = false, bool xoaShopKhongCon = false)
        => DongBoShopsChiTiet(accountId, shops, ghiShopId, xoaShopKhongCon).Select(x => x.ShopLogin).ToList();

    /// <summary>
    /// Đồng bộ danh sách shop của một tài khoản và trả chi tiết các shop bị xoá (kèm <c>ShopeeShopId</c> parse được
    /// từ <c>sp_shop_id</c>, fallback <c>shop_id</c> khi <paramref name="ghiShopId"/> = <c>true</c>).
    /// <para>Bảo toàn đổi hoa/thường: nếu nhãn cũ chỉ khác hoa/thường so với nhãn mới thì migrate tại chỗ (không mất
    /// <c>sp_shop_id</c>/<c>shop_id</c>/mốc thống kê và không coi là shop bị xoá).</para>
    /// <para>Khi <paramref name="xoaShopKhongCon"/> = <c>true</c> và danh sách có ít nhất 1 shop hợp lệ: chỉ xoá khỏi
    /// <c>account_shops</c> và <c>pickup_address_alerts</c> (KHÔNG đụng <c>orders</c>, <c>return_codes</c>,
    /// <c>prepare_daily</c>, <c>km_program_daily</c>).</para>
    /// </summary>
    public IReadOnlyList<ShopDaXoaChiTiet> DongBoShopsChiTiet(
        long accountId, IEnumerable<ShopListItem> shops, bool ghiShopId = false, bool xoaShopKhongCon = false)
    {
        if (shops is null)
        {
            return Array.Empty<ShopDaXoaChiTiet>();
        }

        // Khử trùng danh sách shop hợp lệ theo OrdinalIgnoreCase (giữ bản đầu).
        var deduped = new List<(string Login, string Name, string? ShopId)>();
        var keptLogins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var shop in shops)
        {
            if (shop is null)
            {
                continue;
            }

            // Khóa shop: LoginName ưu tiên, thiếu thì ShopName (khớp biến shopLogin bên OrdersBridgeSession).
            var login = !string.IsNullOrWhiteSpace(shop.LoginName)
                ? shop.LoginName.Trim()
                : (shop.ShopName ?? string.Empty).Trim();
            if (login.Length == 0 || !keptLogins.Add(login))
            {
                continue;
            }

            var name = !string.IsNullOrWhiteSpace(shop.ShopName) ? shop.ShopName.Trim() : login;
            var shopId = ghiShopId && !string.IsNullOrWhiteSpace(shop.ShopId) ? shop.ShopId.Trim() : null;
            deduped.Add((login, name, shopId));
        }

        if (deduped.Count == 0)
        {
            return Array.Empty<ShopDaXoaChiTiet>();
        }

        var nowStr = DbSerialization.FormatDate(DateTime.UtcNow);
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        // Đọc trước các dòng đang có của accountId để bảo toàn khi đổi hoa/thường.
        var existingRows = new List<(string Login, string? ShopId, string? SpShopId, int? ProductCount, int? ProductLimit, int? ReturnCount, int ConSot, string SotLyDo)>();
        var exactExisting = new HashSet<string>(StringComparer.Ordinal);
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = @"SELECT shop_login, shop_id, sp_shop_id, product_count, product_limit,
    return_count_last_tra_hang, tra_hang_con_sot, tra_hang_sot_ly_do
FROM account_shops WHERE account_id = $a;";
            q.Parameters.AddWithValue("$a", accountId);
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                if (r.IsDBNull(0)) continue;
                var loginCu = r.GetString(0);
                existingRows.Add((
                    loginCu,
                    r.IsDBNull(1) ? null : r.GetString(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetInt32(3),
                    r.IsDBNull(4) ? null : r.GetInt32(4),
                    r.IsDBNull(5) ? null : r.GetInt32(5),
                    r.IsDBNull(6) ? 0 : r.GetInt32(6),
                    r.IsDBNull(7) ? string.Empty : r.GetString(7)));
                exactExisting.Add(loginCu);
            }
        }

        // Bảo toàn đổi hoa/thường trước khi upsert để không đẻ 2 dòng và không làm mất sp_shop_id / shop_id / mốc cũ / tiến độ đọc dần.
        var auxIgnoreTables = new[] { "pickup_address_alerts", "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van" };
        foreach (var item in deduped)
        {
            var caseVariants = existingRows
                .Where(e => string.Equals(e.Login, item.Login, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(e.Login, item.Login, StringComparison.Ordinal))
                .ToList();
            foreach (var oldRow in caseVariants)
            {
                if (!exactExisting.Contains(item.Login))
                {
                    using (var updAccShop = conn.CreateCommand())
                    {
                        updAccShop.Transaction = tx;
                        updAccShop.CommandText = "UPDATE OR IGNORE account_shops SET shop_login = $moi WHERE account_id = $a AND shop_login = $cu;";
                        updAccShop.Parameters.AddWithValue("$a", accountId);
                        updAccShop.Parameters.AddWithValue("$cu", oldRow.Login);
                        updAccShop.Parameters.AddWithValue("$moi", item.Login);
                        updAccShop.ExecuteNonQuery();
                    }
                    exactExisting.Remove(oldRow.Login);
                    exactExisting.Add(item.Login);
                }
                else
                {
                    // Dữ liệu cũ bất thường đã có sẵn cả 2 dòng khác hoa/thường: gộp đủ metadata sang dòng đích rồi xoá dòng cũ thừa.
                    using (var merge = conn.CreateCommand())
                    {
                        merge.Transaction = tx;
                        merge.CommandText = @"UPDATE account_shops
    SET shop_id = COALESCE(NULLIF(TRIM(shop_id), ''), $oldShopId),
        sp_shop_id = COALESCE(NULLIF(TRIM(sp_shop_id), ''), $oldSpShopId),
        product_count = COALESCE(product_count, $oldProductCount),
        product_limit = COALESCE(product_limit, $oldProductLimit),
        return_count_last_tra_hang = COALESCE(return_count_last_tra_hang, $oldReturnCount),
        tra_hang_con_sot = CASE WHEN tra_hang_con_sot = 0 THEN $oldConSot ELSE tra_hang_con_sot END,
        tra_hang_sot_ly_do = CASE WHEN COALESCE(TRIM(tra_hang_sot_ly_do), '') = '' THEN $oldSotLyDo ELSE tra_hang_sot_ly_do END
    WHERE account_id = $a AND shop_login = $moi;";
                        merge.Parameters.AddWithValue("$a", accountId);
                        merge.Parameters.AddWithValue("$moi", item.Login);
                        merge.Parameters.AddWithValue("$oldShopId", string.IsNullOrWhiteSpace(oldRow.ShopId) ? DBNull.Value : oldRow.ShopId.Trim());
                        merge.Parameters.AddWithValue("$oldSpShopId", string.IsNullOrWhiteSpace(oldRow.SpShopId) ? DBNull.Value : oldRow.SpShopId.Trim());
                        merge.Parameters.AddWithValue("$oldProductCount", (object?)oldRow.ProductCount ?? DBNull.Value);
                        merge.Parameters.AddWithValue("$oldProductLimit", (object?)oldRow.ProductLimit ?? DBNull.Value);
                        merge.Parameters.AddWithValue("$oldReturnCount", (object?)oldRow.ReturnCount ?? DBNull.Value);
                        merge.Parameters.AddWithValue("$oldConSot", oldRow.ConSot);
                        merge.Parameters.AddWithValue("$oldSotLyDo", oldRow.SotLyDo);
                        merge.ExecuteNonQuery();
                    }
                    using (var delDup = conn.CreateCommand())
                    {
                        delDup.Transaction = tx;
                        delDup.CommandText = "DELETE FROM account_shops WHERE account_id = $a AND shop_login = $cu;";
                        delDup.Parameters.AddWithValue("$a", accountId);
                        delDup.Parameters.AddWithValue("$cu", oldRow.Login);
                        delDup.ExecuteNonQuery();
                    }
                    exactExisting.Remove(oldRow.Login);
                }

                // Cộng dồn prepare_daily & km_program_daily rồi dọn dòng cũ để không tách đôi hoặc mất số khi đã có dòng $moi.
                using (var mergePrep = conn.CreateCommand())
                {
                    mergePrep.Transaction = tx;
                    mergePrep.CommandText = @"INSERT INTO prepare_daily (account_id, shop_login, day, count)
    SELECT account_id, $moi, day, count FROM prepare_daily WHERE account_id = $a AND shop_login = $cu
    ON CONFLICT(account_id, shop_login, day) DO UPDATE SET count = prepare_daily.count + excluded.count;
DELETE FROM prepare_daily WHERE account_id = $a AND shop_login = $cu;";
                    mergePrep.Parameters.AddWithValue("$a", accountId);
                    mergePrep.Parameters.AddWithValue("$cu", oldRow.Login);
                    mergePrep.Parameters.AddWithValue("$moi", item.Login);
                    mergePrep.ExecuteNonQuery();
                }
                using (var mergeKm = conn.CreateCommand())
                {
                    mergeKm.Transaction = tx;
                    mergeKm.CommandText = @"INSERT INTO km_program_daily (account_id, shop_login, day, loai, so_san_pham)
    SELECT account_id, $moi, day, loai, so_san_pham FROM km_program_daily WHERE account_id = $a AND shop_login = $cu
    ON CONFLICT(account_id, shop_login, day, loai) DO UPDATE SET so_san_pham = km_program_daily.so_san_pham + excluded.so_san_pham;
DELETE FROM km_program_daily WHERE account_id = $a AND shop_login = $cu;";
                    mergeKm.Parameters.AddWithValue("$a", accountId);
                    mergeKm.Parameters.AddWithValue("$cu", oldRow.Login);
                    mergeKm.Parameters.AddWithValue("$moi", item.Login);
                    mergeKm.ExecuteNonQuery();
                }

                foreach (var bang in auxIgnoreTables)
                {
                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = $"UPDATE OR IGNORE {bang} SET shop_login = $moi WHERE account_id = $a AND shop_login = $cu;"
                        + $" DELETE FROM {bang} WHERE account_id = $a AND shop_login = $cu;";
                    upd.Parameters.AddWithValue("$a", accountId);
                    upd.Parameters.AddWithValue("$cu", oldRow.Login);
                    upd.Parameters.AddWithValue("$moi", item.Login);
                    upd.ExecuteNonQuery();
                }
            }
        }

        // Vị trí shop trong danh sách nguồn — chỉ tăng cho shop hợp lệ đã khử trùng.
        var sortOrder = 0;
        foreach (var (login, name, shopId) in deduped)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, shop_name, sort_order, shop_id, updated_at)
    VALUES ($a, $login, $name, $sort, $shopId, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET shop_name = $name, sort_order = $sort,
        shop_id = COALESCE(shop_id, $shopId), updated_at = $now;";
            cmd.Parameters.AddWithValue("$shopId", (object?)shopId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.Parameters.AddWithValue("$login", login);
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$sort", sortOrder);
            cmd.Parameters.AddWithValue("$now", nowStr);
            cmd.ExecuteNonQuery();
            sortOrder++;
        }

        var daXoa = new List<ShopDaXoaChiTiet>();
        // Chỉ xoá shop cũ khi bên gọi XÁC NHẬN danh sách đã đọc ĐẦY ĐỦ và có ít nhất 1 shop hợp lệ
        // (tránh lỗi render rỗng hoặc lật trang trượt làm xoá oan toàn bộ shop đang lưu).
        if (xoaShopKhongCon && keptLogins.Count > 0)
        {
            using (var q = conn.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT shop_login, shop_id, sp_shop_id FROM account_shops WHERE account_id = $a;";
                q.Parameters.AddWithValue("$a", accountId);
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0)) continue;
                    var existing = r.GetString(0);
                    if (!keptLogins.Contains(existing))
                    {
                        var rawShopId = r.IsDBNull(1) ? null : r.GetString(1);
                        var rawSpShopId = r.IsDBNull(2) ? null : r.GetString(2);
                        var parsed = ParsePositiveLong(rawSpShopId) ?? (ghiShopId ? ParsePositiveLong(rawShopId) : null);
                        daXoa.Add(new ShopDaXoaChiTiet(existing, parsed));
                    }
                }
            }

            foreach (var item in daXoa)
            {
                using (var del = conn.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM account_shops WHERE account_id = $a AND shop_login = $login;";
                    del.Parameters.AddWithValue("$a", accountId);
                    del.Parameters.AddWithValue("$login", item.ShopLogin);
                    del.ExecuteNonQuery();
                }
                using (var delAlert = conn.CreateCommand())
                {
                    delAlert.Transaction = tx;
                    delAlert.CommandText = "DELETE FROM pickup_address_alerts WHERE account_id = $a AND shop_login = $login;";
                    delAlert.Parameters.AddWithValue("$a", accountId);
                    delAlert.Parameters.AddWithValue("$login", item.ShopLogin);
                    delAlert.ExecuteNonQuery();
                }
            }
        }

        tx.Commit();
        return daXoa;
    }

    private static long? ParsePositiveLong(string? raw)
        => !string.IsNullOrWhiteSpace(raw)
           && long.TryParse(raw.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)
           && v > 0
            ? v
            : null;

    /// <summary>
    /// MỌI shop đã lưu của một tài khoản (<c>shop_login</c> + <c>shop_name</c>), sắp theo ĐÚNG thứ tự trang
    /// <c>/portal/shop</c> của subaccount (<c>sort_order</c> do <see cref="UpsertShops"/> ghi). Dùng cho cột
    /// Shop tab "Shops" (hiện cả shop 0 đơn trong ngày). Tài khoản chưa có shop nào → list rỗng.
    /// </summary>
    public IReadOnlyList<(string ShopLogin, string? ShopName)> GetShops(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        // Shop ĐÃ biết thứ tự nguồn đứng trước theo đúng thứ tự đó; shop dữ liệu CŨ (sort_order NULL — chưa đọc lại
        // shop-list lần nào) xuống cuối, xếp theo tên hiển thị như trước.
        cmd.CommandText = @"SELECT shop_login, shop_name FROM account_shops
    WHERE account_id = $a
    ORDER BY CASE WHEN sort_order IS NULL THEN 1 ELSE 0 END, sort_order, COALESCE(shop_name, shop_login);";
        cmd.Parameters.AddWithValue("$a", accountId);

        var list = new List<(string, string?)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0))
            {
                continue;
            }
            list.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }
        return list;
    }

    /// <summary>
    /// <b>shop_id đã lưu của TÀI KHOẢN</b> (không phải của một nhãn shop): <c>null</c> = chưa có (lần đầu); một id = bình
    /// thường; <b>nhiều id KHÁC NHAU</b> = bất thường (dữ liệu hỏng/trộn) ⇒ trả chuỗi ghép <c>"id1, id2"</c> — không bao giờ
    /// khớp một shop_id đọc được nên phiên CHẶN (<see cref="Services.VaoThangBanHang.QuyetDinhShopVaoThang"/>) thay vì chọn bừa một cái.
    /// <para>Vì sao tra theo tài khoản: nhãn shop = tên đăng nhập, mà tên đăng nhập sửa được trên form — tra theo
    /// <c>(account_id, shop_login)</c> thì đổi tên (kể cả chỉ đổi hoa/thường) là <see cref="GetShopId"/> trả null, rơi vào
    /// "lần đầu" và chấp nhận mọi shop.</para>
    /// </summary>
    public string? GetShopIdCuaTaiKhoan(long accountId)
    {
        var ids = LayShopDaLuu(accountId).Select(s => s.ShopId).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        return ids.Count == 0 ? null : string.Join(", ", ids);
    }

    /// <summary>Các shop ĐÃ CÓ shop_id của tài khoản (id + tên hiển thị) — cho form ("tên (id)") và <see cref="GetShopIdCuaTaiKhoan"/>.</summary>
    public IReadOnlyList<(string ShopId, string? ShopName)> LayShopDaLuu(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT shop_id, shop_name FROM account_shops
    WHERE account_id = $a AND shop_id IS NOT NULL AND TRIM(shop_id) <> ''
    ORDER BY shop_id, shop_login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        var list = new List<(string, string?)>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add((r.GetString(0).Trim(), r.IsDBNull(1) ? null : r.GetString(1)));
        }
        return list;
    }

    /// <summary>
    /// "QUÊN SHOP ĐÃ LƯU": đặt <c>shop_id = NULL</c> ở MỌI dòng <c>account_shops</c> của tài khoản (giữ nguyên dòng shop + mốc
    /// trả hàng) — lần chạy kế coi là LẦN ĐẦU và ghim shop đang đăng nhập. Trả số dòng đã đổi.
    /// <para><b>Xoá luôn MỌI cột <c>sp_*</c> (đồng bộ SP) của tài khoản</b> — kể cả dòng có <c>shop_id</c> null mà <c>sp_*</c> khác null (vòng sửa 1, S1):
    /// <c>sp_shop_id</c> / <c>sp_da_tu_ghep</c> / <c>sp_ten_khop</c> là bằng chứng "shop này là shop nào" của shop CŨ; để lại thì shop MỚI (đăng nhập đúng sau
    /// khi quên) bị so với shop cũ — hoặc bị từ chối mãi, hoặc thừa hưởng cờ đã-tự-ghép của shop sai. KHÔNG tự gỡ ghép trên Hub (người dùng vào Product Man
    /// bấm "Bỏ ghép" — câu báo sau khi quên có nhắc).</para>
    /// </summary>
    public int XoaShopIdCuaTaiKhoan(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"UPDATE account_shops SET shop_id = NULL, {XoaMoiCotSp}
    WHERE account_id = $a AND (shop_id IS NOT NULL OR {CoCotSpKhacRong});";
        cmd.Parameters.AddWithValue("$a", accountId);
        var soDong = cmd.ExecuteNonQuery();
        return soDong;
    }

    /// <summary>
    /// Tài khoản này còn DẤU VẾT gì để "Quên shop" dọn không: có dòng mang <c>shop_id</c> HOẶC có cột <c>sp_*</c> khác mặc định (vòng sửa 2, T9: tài khoản không có
    /// <c>shop_id</c> mà vẫn còn <c>sp_shop_id</c> / cờ đã-tự-ghép của shop cũ thì "Quên shop" vẫn phải dọn).
    /// </summary>
    public bool CoDauVetCanQuenShop(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM account_shops WHERE account_id = $a AND (shop_id IS NOT NULL OR {CoCotSpKhacRong});";
        cmd.Parameters.AddWithValue("$a", accountId);
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>Phần <c>SET</c> đưa MỌI cột <c>sp_*</c> về mặc định (dùng chung với <see cref="XoaShopIdCuaTaiKhoan"/>).</summary>
    private const string XoaMoiCotSp =
        "sp_sync_at = NULL, sp_sync_thu_at = NULL, sp_sync_loi = NULL, sp_shop_id = NULL, sp_yeu_cau = NULL, sp_yeu_cau_lan = 0, "
        + "sp_da_tu_ghep = 0, sp_ghep_thu_at = NULL, sp_ten_khop = 0, sp_sync_lan_loi = 0, sp_yeu_cau_luc = NULL, sp_shop_ten = NULL";

    /// <summary>Điều kiện "có ít nhất một cột <c>sp_*</c> khác mặc định" — để UPDATE không đụng dòng đã sạch.</summary>
    private const string CoCotSpKhacRong =
        "(sp_sync_at IS NOT NULL OR sp_sync_thu_at IS NOT NULL OR sp_sync_loi IS NOT NULL OR sp_shop_id IS NOT NULL OR sp_yeu_cau IS NOT NULL "
        + "OR sp_yeu_cau_lan <> 0 OR sp_da_tu_ghep <> 0 OR sp_ghep_thu_at IS NOT NULL OR sp_ten_khop <> 0 OR sp_sync_lan_loi <> 0 OR sp_yeu_cau_luc IS NOT NULL OR sp_shop_ten IS NOT NULL)";

    /// <summary>
    /// ĐỔI NHÃN shop (tên đăng nhập của tài khoản vào thẳng đổi) ở mọi bảng khoá theo <c>(account_id, shop_login)</c>:
    /// <c>account_shops</c> (kèm mốc trả hàng + shop_id), <c>pickup_address_alerts</c> (banner), <c>prepare_daily</c>,
    /// <c>km_program_daily</c> — để mốc và banner không tách đôi theo nhãn cũ/mới. <c>UPDATE OR IGNORE</c>: dòng đã có sẵn
    /// dưới nhãn MỚI thì dòng cũ ở lại nguyên (không ghi đè, không ném). So nhãn theo từng byte (đổi hoa/thường cũng là đổi nhãn).
    /// </summary>
    public void DoiNhanShop(long accountId, string nhanCu, string nhanMoi)
    {
        if (string.IsNullOrWhiteSpace(nhanCu) || string.IsNullOrWhiteSpace(nhanMoi) || string.Equals(nhanCu, nhanMoi, StringComparison.Ordinal))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var bang in new[] { "account_shops", "pickup_address_alerts", "prepare_daily", "km_program_daily" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"UPDATE OR IGNORE {bang} SET shop_login = $moi WHERE account_id = $a AND shop_login = $cu;";
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.Parameters.AddWithValue("$cu", nhanCu);
            cmd.Parameters.AddWithValue("$moi", nhanMoi);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>
    /// Xoá MỌI dòng <c>account_shops</c> của tài khoản (danh sách shop + shop_id + mốc trả hàng của chúng). Gọi khi ĐỔI KIỂU
    /// đăng nhập: shop của kiểu cũ không còn ý nghĩa với kiểu mới (vào thẳng = đúng một shop đọc từ shop_info; shop_id
    /// của lối cũ mà còn nằm đó thì lần chạy đầu sẽ bị so với một shop không phải của tài khoản). Trả số dòng đã xoá.
    /// </summary>
    public int XoaShopCuaTaiKhoan(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM account_shops WHERE account_id = $a;";
        cmd.Parameters.AddWithValue("$a", accountId);
        var soDong = cmd.ExecuteNonQuery();
        return soDong;
    }

    /// <summary>
    /// <see cref="DongBoShops"/> theo KIỂU ĐĂNG NHẬP của tài khoản: chỉ <see cref="Models.KieuDangNhap.VaoThang"/> ghi
    /// <c>shop_id</c> (ShopId của nó đọc từ API shop_info nên là thật); chỉ <see cref="Models.KieuDangNhap.Subaccount"/>
    /// áp dụng <paramref name="xoaShopKhongCon"/> (kiểu vào thẳng chỉ có 1 shop, quản lý bằng <c>shop_id</c> +
    /// <see cref="DoiNhanShop"/>/<see cref="XoaShopCuaTaiKhoan"/>). MỘT cửa chung cho vòng chạy
    /// (<c>AccountSession</c>) và các lát cắt (<c>AccountsViewModel</c>) — hai nơi tự quyết cờ là hai nơi có thể lệch.
    /// </summary>
    public IReadOnlyList<string> UpsertShopsTheoKieu(
        long accountId, IEnumerable<ShopListItem> shops, Models.KieuDangNhap kieu, bool xoaShopKhongCon = false)
        => UpsertShopsTheoKieuChiTiet(accountId, shops, kieu, xoaShopKhongCon).Select(x => x.ShopLogin).ToList();

    /// <summary>Bản chi tiết của <see cref="UpsertShopsTheoKieu"/> — trả thêm <c>ShopeeShopId</c> của từng shop bị xoá.</summary>
    public IReadOnlyList<ShopDaXoaChiTiet> UpsertShopsTheoKieuChiTiet(
        long accountId, IEnumerable<ShopListItem> shops, Models.KieuDangNhap kieu, bool xoaShopKhongCon = false)
        => DongBoShopsChiTiet(
            accountId,
            shops,
            ghiShopId: kieu == Models.KieuDangNhap.VaoThang,
            xoaShopKhongCon: xoaShopKhongCon && kieu == Models.KieuDangNhap.Subaccount);

    /// <summary>
    /// Cập nhật hàng đợi bền <c>shop_prune_queue</c>: gỡ mọi shop đang hoạt động (<paramref name="activeLogins"/>),
    /// và với mỗi shop đã bị gỡ khỏi tài khoản hiện tại (<paramref name="removedLogins"/>) mà KHÔNG còn tài khoản
    /// khác trên cùng DB giữ thì đưa vào hàng đợi báo Hub ẩn khỏi danh bạ <c>shops</c>.
    /// </summary>
    public void CapNhatHangDoiPruneShop(
        string? accountLogin, IEnumerable<string> activeLogins, IEnumerable<string> removedLogins)
    {
        var active = (activeLogins ?? Array.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var activeSet = new HashSet<string>(active, StringComparer.OrdinalIgnoreCase);
        var removed = (removedLogins ?? Array.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Where(s => !activeSet.Contains(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (active.Count == 0 && removed.Count == 0)
        {
            return;
        }

        var nowStr = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var accClean = string.IsNullOrWhiteSpace(accountLogin) ? null : accountLogin.Trim();
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        foreach (var login in active)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM shop_prune_queue WHERE shop_login = $l COLLATE NOCASE;";
            del.Parameters.AddWithValue("$l", login);
            del.ExecuteNonQuery();
        }

        foreach (var login in removed)
        {
            using (var chk = conn.CreateCommand())
            {
                chk.Transaction = tx;
                chk.CommandText = "SELECT 1 FROM account_shops WHERE shop_login = $l COLLATE NOCASE LIMIT 1;";
                chk.Parameters.AddWithValue("$l", login);
                if (chk.ExecuteScalar() is not null)
                {
                    continue; // tài khoản khác trên cùng máy vẫn còn giữ shop này
                }
            }

            using var up = conn.CreateCommand();
            up.Transaction = tx;
            up.CommandText = @"INSERT INTO shop_prune_queue (shop_login, account_login, queued_at)
    VALUES ($l, $acc, $now)
    ON CONFLICT(shop_login) DO UPDATE SET account_login = excluded.account_login, queued_at = excluded.queued_at;";
            up.Parameters.AddWithValue("$l", login);
            up.Parameters.AddWithValue("$acc", (object?)accClean ?? DBNull.Value);
            up.Parameters.AddWithValue("$now", nowStr);
            up.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>Đọc mọi mục đang chờ báo Hub trong <c>shop_prune_queue</c>.</summary>
    public IReadOnlyList<PendingShopPruneItem> GetPendingPruneShops()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT shop_login, account_login, queued_at FROM shop_prune_queue ORDER BY queued_at, shop_login;";
        var list = new List<PendingShopPruneItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0) || r.IsDBNull(2)) continue;
            list.Add(new PendingShopPruneItem(
                r.GetString(0),
                r.IsDBNull(1) ? null : r.GetString(1),
                r.GetString(2)));
        }
        return list;
    }

    /// <summary>Xoá khỏi <c>shop_prune_queue</c> những mục khớp CẢ <c>shop_login</c> (không phân biệt hoa/thường) lẫn <c>queued_at</c> (tránh xoá nhầm mục mới vào sau).</summary>
    public void ClearPendingPruneShops(IEnumerable<(string ShopLogin, string QueuedAt)> items)
    {
        if (items is null) return;
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var (shopLogin, queuedAt) in items)
        {
            if (string.IsNullOrWhiteSpace(shopLogin) || string.IsNullOrWhiteSpace(queuedAt)) continue;
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM shop_prune_queue WHERE shop_login = $l COLLATE NOCASE AND queued_at = $q;";
            del.Parameters.AddWithValue("$l", shopLogin.Trim());
            del.Parameters.AddWithValue("$q", queuedAt);
            del.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Kiểm tra còn tài khoản nào trên máy giữ <paramref name="shopLogin"/> (không phân biệt hoa/thường) trong <c>account_shops</c> không.</summary>
    public bool ShopConTonTaiTrenMay(string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin)) return false;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM account_shops WHERE shop_login = $l COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$l", shopLogin.Trim());
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>
    /// <c>shop_id</c> thật của Shopee đã lưu cho shop này (<c>account_shops.shop_id</c>) — CHỈ có với tài khoản "vào
    /// thẳng banhang" (xem <see cref="UpsertShops"/>). <c>null</c> = chưa lưu / shop subacc / <paramref name="shopLogin"/> rỗng.
    /// </summary>
    public string? GetShopId(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return null;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT shop_id FROM account_shops WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        return cmd.ExecuteScalar() is string s && !string.IsNullOrWhiteSpace(s) ? s : null;
    }

    /// <summary>
    /// MỐC "số yêu cầu trả hàng" của lần check GẦN NHẤT ở shop này
    /// (<c>account_shops.return_count_last_tra_hang</c>). <c>null</c> = shop CHƯA từng check (kể cả khi shop chưa
    /// có dòng nào) → lượt này quét trang đầu một lượt rồi mới chốt mốc (xem <c>TraHangParser.QuyetDinhCheck</c>).
    /// Khóa shop dùng CHUNG quy tắc với <see cref="UpsertShops"/>: <c>LoginName</c> fallback <c>ShopName</c>.
    /// <paramref name="shopLogin"/> rỗng → null.
    /// <para><b>CỐ Ý không đọc cột cũ <c>return_count_last</c></b>: nó đếm trên tab "Tất cả" (gộp cả đơn hủy) nên
    /// so với số của tab "Đơn Trả hàng Hoàn tiền" là so hai đại lượng khác nhau. Cột mới bắt đầu NULL để mọi shop
    /// tự quét lại một lượt — xem chú thích ở <c>Database.Initialize</c>.</para>
    /// </summary>
    public int? GetReturnCount(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return null;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT return_count_last_tra_hang FROM account_shops WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());

        var res = cmd.ExecuteScalar();
        return res is null || res == DBNull.Value ? null : Convert.ToInt32(res);
    }

    /// <summary>
    /// Ghi MỐC "số yêu cầu trả hàng" vừa đọc được cho shop này. UPSERT (mẫu <see cref="UpsertShops"/>) để mốc vẫn
    /// lưu được cả khi shop chưa có dòng trong bảng — nhưng KHÔNG đụng <c>shop_name</c>/<c>sort_order</c> của dòng
    /// đã có (danh sách shop do <see cref="UpsertShops"/> làm chủ). <paramref name="shopLogin"/> rỗng → bỏ qua;
    /// số âm được kẹp về 0. Ghi vào <c>return_count_last_tra_hang</c> — xem <see cref="GetReturnCount"/> về việc
    /// cột cũ <c>return_count_last</c> KHÔNG còn được đụng tới.
    /// </summary>
    public void SetReturnCount(long accountId, string shopLogin, int count)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"INSERT INTO account_shops (account_id, shop_login, return_count_last_tra_hang, updated_at)
    VALUES ($a, $login, $c, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET return_count_last_tra_hang = $c;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$c", Math.Max(0, count));
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(DateTime.UtcNow));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Lượt check trả hàng gần nhất của shop này có BIẾT là còn sót không
    /// (<c>account_shops.tra_hang_con_sot</c>). <c>true</c> ⇒ lượt tới chạy "chế độ rút tồn đọng": vẫn lật trang
    /// dù trang đầu không còn mã mới (xem <c>ShopFlowRunner.CheckDonTraHangAsync</c>).
    /// <para>Shop chưa có dòng / cột NULL (DB đời cũ) → <c>false</c> = hành vi y hệt trước 11/08/2026.</para>
    /// </summary>
    public bool GetTraHangConSot(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return false;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT tra_hang_con_sot FROM account_shops WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());

        var res = cmd.ExecuteScalar();
        return res is not null && res != DBNull.Value && Convert.ToInt64(res) != 0;
    }

    /// <summary>
    /// Ghi cờ "còn sót" của bước check trả hàng cho shop này, kèm LÝ DO (<c>tra_hang_sot_ly_do</c>: xem chú thích
    /// cột trong <see cref="Database"/> — <c>tran</c>/<c>sap_xep</c>/<c>lat_truot</c>/<c>doc_hong</c>; không sót
    /// thì ghi chuỗi rỗng). UPSERT theo đúng mẫu <see cref="SetReturnCount"/> (ghi được cả khi shop chưa có dòng)
    /// và <b>KHÔNG đụng cột nào khác</b> — mốc số yêu cầu, tên shop, thứ tự đều do đường khác làm chủ.
    /// <paramref name="shopLogin"/> rỗng → bỏ qua. <paramref name="lyDo"/> luôn được chuẩn về rỗng khi
    /// <paramref name="conSot"/> tắt — không để lý do cũ dính lại sau khi shop đã đọc đủ sâu.
    /// </summary>
    public void SetTraHangConSot(long accountId, string shopLogin, bool conSot, string lyDo)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            @"INSERT INTO account_shops (account_id, shop_login, tra_hang_con_sot, tra_hang_sot_ly_do, updated_at)
    VALUES ($a, $login, $c, $ly, $now)
    ON CONFLICT(account_id, shop_login) DO UPDATE SET tra_hang_con_sot = $c, tra_hang_sot_ly_do = $ly;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$c", conSot ? 1 : 0);
        cmd.Parameters.AddWithValue("$ly", conSot ? (lyDo ?? string.Empty) : string.Empty);
        cmd.Parameters.AddWithValue("$now", DbSerialization.FormatDate(DateTime.UtcNow));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// LÝ DO còn sót của lượt check gần nhất (<c>tra_hang_sot_ly_do</c>) — chuỗi rỗng khi không sót / shop chưa
    /// có dòng / DB đời cũ (cột NULL). Chỉ phục vụ chẩn đoán + test; quyết định chế độ rút tồn đọng vẫn đi qua
    /// <see cref="GetTraHangConSot"/>.
    /// </summary>
    public string GetTraHangSotLyDo(long accountId, string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return string.Empty;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT tra_hang_sot_ly_do FROM account_shops WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());

        var res = cmd.ExecuteScalar();
        return res is string s ? s : string.Empty;
    }

    /// <summary>
    /// Lưu số lượng sản phẩm hiện có và hạn mức của shop vào <c>account_shops</c>.
    /// </summary>
    public void SaveProductCount(long accountId, string shopLogin, int? productCount, int? productLimit)
    {
        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"UPDATE account_shops 
            SET product_count = $cnt, product_limit = $lim, updated_at = $u
            WHERE account_id = $a AND shop_login = $login;";
        cmd.Parameters.AddWithValue("$cnt", (object?)productCount ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lim", (object?)productLimit ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Đọc số lượng sản phẩm và hạn mức của toàn bộ shop thuộc tài khoản.
    /// </summary>
    public Dictionary<string, (int? TongSp, int? GioiHanSp)> GetProductCounts(long accountId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT shop_login, product_count, product_limit FROM account_shops WHERE account_id = $a;";
        cmd.Parameters.AddWithValue("$a", accountId);

        var dict = new Dictionary<string, (int?, int?)>(StringComparer.OrdinalIgnoreCase);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            var login = reader.GetString(0);
            int? cnt = reader.IsDBNull(1) ? null : reader.GetInt32(1);
            int? lim = reader.IsDBNull(2) ? null : reader.GetInt32(2);
            dict[login] = (cnt, lim);
        }
        return dict;
    }

    /// <summary>
    /// +1 số đơn ĐÃ "chuẩn bị hàng" cho <c>(accountId, shopLogin, day)</c> — mỗi đơn arrange xong gọi một lần
    /// (đếm theo ĐƠN, không theo phiếu). Chưa có dòng ngày đó → tạo mới count=1; đã có → count+1. <paramref name="day"/>
    /// là chuỗi <c>yyyy-MM-dd</c> giờ địa phương. <paramref name="shopLogin"/>/<paramref name="day"/> rỗng → bỏ qua.
    /// </summary>
    public void IncrementPrepared(long accountId, string shopLogin, string day)
    {
        if (string.IsNullOrWhiteSpace(shopLogin) || string.IsNullOrWhiteSpace(day))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO prepare_daily (account_id, shop_login, day, count)
    VALUES ($a, $login, $day, 1)
    ON CONFLICT(account_id, shop_login, day) DO UPDATE SET count = count + 1;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$day", day);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Map <c>shop_login → count</c> số đơn chuẩn bị hàng của một tài khoản trong ĐÚNG một ngày (<paramref name="day"/> =
    /// <c>yyyy-MM-dd</c>). Ngày không có đơn nào → map rỗng. So khớp shop_login theo <see cref="StringComparer.Ordinal"/>
    /// (khớp cách lưu ở <see cref="UpsertShops"/>/<see cref="IncrementPrepared"/>).
    /// </summary>
    public Dictionary<string, int> GetPreparedByDay(long accountId, string day)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(day))
        {
            return map;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT shop_login, count FROM prepare_daily WHERE account_id = $a AND day = $day;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$day", day);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0))
            {
                continue;
            }
            map[reader.GetString(0)] = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
        }
        return map;
    }

    /// <summary>
    /// CỘNG DỒN số sản phẩm vừa nạp vào một chương trình khuyến mãi cho <c>(accountId, shopLogin, day, loai)</c> —
    /// gọi MỘT lần mỗi shop, ngay khi vòng KM/Combo xử xong shop đó (kể cả shop bỏ qua / shop hỏng, lúc đó
    /// <paramref name="soSanPham"/> = 0).
    /// <para><b>Cộng dồn chứ KHÔNG ghi đè</b> (cùng luật <see cref="IncrementPrepared"/>): chạy Combo hai lượt
    /// trong một ngày là tạo HAI chương trình, tổng sp của ngày phải là tổng của cả hai — ghi đè nuốt mất lượt
    /// trước.</para>
    /// <para><b>Vẫn phải ghi dòng khi <paramref name="soSanPham"/> = 0</b>: "không có dòng" mang nghĩa <i>hôm đó
    /// KHÔNG chạy loại này</i> (lưới hiện <c>—</c>), còn dòng số 0 nghĩa là <i>đã chạy mà không tạo được sp
    /// nào</i>. Bỏ ghi ca 0 là hai chuyện đó lẫn vào nhau — xem <see cref="GetChuongTrinhByDay"/>.</para>
    /// Khóa shop dùng CHUNG quy tắc với <see cref="UpsertShops"/>: <c>LoginName</c> ưu tiên, thiếu thì
    /// <c>ShopName</c>. <paramref name="shopLogin"/>/<paramref name="day"/> rỗng → bỏ qua; số âm kẹp về 0.
    /// </summary>
    public void CongSoSanPhamChuongTrinh(
        long accountId, string shopLogin, string day, LoaiChuongTrinh loai, int soSanPham)
    {
        if (string.IsNullOrWhiteSpace(shopLogin) || string.IsNullOrWhiteSpace(day))
        {
            return;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO km_program_daily (account_id, shop_login, day, loai, so_san_pham)
    VALUES ($a, $login, $day, $loai, $so)
    ON CONFLICT(account_id, shop_login, day, loai) DO UPDATE SET so_san_pham = so_san_pham + excluded.so_san_pham;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", shopLogin.Trim());
        cmd.Parameters.AddWithValue("$day", day);
        cmd.Parameters.AddWithValue("$loai", (int)loai);
        cmd.Parameters.AddWithValue("$so", Math.Max(0, soSanPham));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Map <c>(shop_login, loai) → số sản phẩm</c> của một tài khoản trong ĐÚNG một ngày (<paramref name="day"/> =
    /// <c>yyyy-MM-dd</c>) — đọc MỘT lượt cho cả tài khoản (y khuôn <see cref="GetPreparedByDay"/>), tuyệt đối
    /// không truy vấn theo từng dòng lưới.
    /// <para><b>KHÔNG có khóa trong map = hôm đó KHÔNG chạy loại này</b> ⇒ ô lưới hiện <c>—</c>. Có khóa với giá
    /// trị 0 = đã chạy shop đó nhưng không tạo được sp nào ⇒ ô hiện <c>0</c>. Đó là lý do bên gọi phải dùng
    /// <c>int?</c>, không phải <c>int</c>.</para>
    /// <para><b>Khóa BỎ HOA/THƯỜNG</b> (phản biện 27/08/2026) — xem <see cref="KhoaShopLoaiComparer"/>. Bản đầu
    /// dùng comparer mặc định của <c>ValueTuple</c>, tức so chuỗi PHÂN BIỆT hoa/thường, trong khi cả
    /// <c>AccountsViewModel.ChuanHoaKhoaShop</c> lẫn <c>MatchesShopLabel</c> đều CỐ Ý bỏ hoa/thường sau một sự cố
    /// "ra 0 một cách LẶNG" đã ghi thành xmldoc. Nhãn shop giữa <c>account_shops</c> và nhãn phiên gửi về có thể
    /// lệch HOA/thường, và lệch ở đây thì ô lưới hiện <c>—</c> cho một shop ĐÃ chạy: không lỗi, không log.</para>
    /// </summary>
    public Dictionary<(string ShopLogin, LoaiChuongTrinh Loai), int> GetChuongTrinhByDay(long accountId, string day)
    {
        var map = new Dictionary<(string ShopLogin, LoaiChuongTrinh Loai), int>(KhoaShopLoaiComparer.Instance);
        if (string.IsNullOrWhiteSpace(day))
        {
            return map;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT shop_login, loai, so_san_pham FROM km_program_daily WHERE account_id = $a AND day = $day;";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$day", day);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
            {
                continue;
            }
            var khoa = (reader.GetString(0).Trim(), (LoaiChuongTrinh)reader.GetInt32(1));
            // CỘNG DỒN khi hai dòng chỉ khác nhau ở HOA/thường: `UNIQUE(...)` của SQLite phân biệt hoa/thường nên
            // đó là CÙNG một shop vật lý bị tách làm hai dòng — lấy "bản sau thắng" là mất số của bản kia. Cùng
            // luật với `AccountsViewModel.ChuanHoaKhoaShop`.
            map.TryGetValue(khoa, out var dangCo);
            map[khoa] = dangCo + (reader.IsDBNull(2) ? 0 : reader.GetInt32(2));
        }
        return map;
    }

    /// <summary>
    /// So khớp khóa <c>(shop_login, loại chương trình)</c> — phần chuỗi BỎ HOA/THƯỜNG, phần enum so bằng.
    /// <para>Phải viết tay vì <c>ValueTuple</c> không nhận comparer cho riêng một thành phần: comparer mặc định
    /// của nó gọi <c>string.Equals</c> ORDINAL. Xem <see cref="GetChuongTrinhByDay"/> để biết vì sao ordinal ở
    /// đây là một đường mất số ÂM THẦM.</para>
    /// </summary>
    private sealed class KhoaShopLoaiComparer : IEqualityComparer<(string ShopLogin, LoaiChuongTrinh Loai)>
    {
        internal static readonly KhoaShopLoaiComparer Instance = new();

        public bool Equals(
            (string ShopLogin, LoaiChuongTrinh Loai) x, (string ShopLogin, LoaiChuongTrinh Loai) y)
            => x.Loai == y.Loai
               && string.Equals(x.ShopLogin, y.ShopLogin, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string ShopLogin, LoaiChuongTrinh Loai) obj)
            => HashCode.Combine(
                obj.ShopLogin is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ShopLogin),
                obj.Loai);
    }
}
