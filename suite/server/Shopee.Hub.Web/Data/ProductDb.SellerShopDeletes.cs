using Npgsql;
using NpgsqlTypes;
using Shopee.Core.Coordination;

namespace Shopee.Hub;

/// <summary>Kết quả huỷ một yêu cầu xoá (<see cref="ProductDb.CancelSellerShopDeleteRequestAsync"/>).</summary>
public enum SellerShopDeleteCancelOutcome { Cancelled, NotFound, NotPending }

/// <summary>
/// Phần ProductDb: yêu cầu xoá SP đang hoạt động (GĐ15 đợt 2, migration 10). App tạo yêu cầu (các SP đã lọc "không bán được"), extension trên Seller
/// Centre lấy yêu cầu, xoá, rồi báo kết quả; Hub gỡ hẳn dòng SP đã xoá thật. Luật "còn đủ điều kiện xoá" ở <see cref="SellerShopDeleteRules"/>
/// (hàm thuần) — file này chỉ lưu / đọc. Mỗi shop tối đa MỘT yêu cầu <c>pending</c> (unique index một phần): tạo mới thì <c>pending</c> cũ thành
/// <c>cancelled</c>, cùng transaction. SQL viết TAY như các phần khác.
/// </summary>
public sealed partial class ProductDb
{
    /// <summary>Yêu cầu <c>pending</c> của shop tạo quá <see cref="SellerShopLimits.DeleteRequestTtlHours"/> giờ → <c>cancelled</c> kèm message "hết hạn sau 24 giờ" (R1c).
    /// Gọi đầu mọi đường đọc / tạo / huỷ để trạng thái luôn nhất quán; một UPDATE rẻ, dùng index <c>(shop_id, created_at)</c>.</summary>
    public async Task ExpireSellerShopDeleteRequestsAsync(long shopId, CancellationToken ct)
    {
        const string sql = @"
UPDATE seller_shop_delete_requests SET status = 'cancelled', finished_at = now(), message = 'hết hạn sau 24 giờ'
WHERE shop_id = $1 AND status = 'pending' AND created_at < now() - make_interval(hours => $2);";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(shopId);
        cmd.Parameters.AddWithValue(SellerShopLimits.DeleteRequestTtlHours);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private const string DeleteRequestCols =
        "r.id, r.shop_id, r.status, r.created_at, r.days, (SELECT count(*) FROM seller_shop_delete_request_items i WHERE i.request_id = r.id), " +
        "r.excluded_count, r.finished_at, r.deleted_count, r.not_deleted_count, r.stopped, r.message, " +
        "(SELECT count(*) FROM seller_shop_delete_request_items a WHERE a.request_id = r.id AND a.outcome = 'attempted'), r.mode, " +
        "r.confirmed_count, r.claimed_by, r.claim_until";

    private static SellerShopDeleteRequestInfo ReadDeleteRequest(NpgsqlDataReader rd) =>
        new(rd.GetInt64(0), rd.GetInt64(1), rd.GetString(2), rd.GetFieldValue<DateTimeOffset>(3), rd.GetInt32(4), (int)rd.GetInt64(5), rd.GetInt32(6),
            rd.IsDBNull(7) ? null : rd.GetFieldValue<DateTimeOffset>(7), rd.IsDBNull(8) ? null : rd.GetInt32(8), rd.IsDBNull(9) ? null : rd.GetInt32(9),
            rd.IsDBNull(10) ? null : rd.GetBoolean(10), rd.IsDBNull(11) ? null : rd.GetString(11), (int)rd.GetInt64(12), rd.GetString(13),
            rd.IsDBNull(14) ? null : rd.GetInt32(14), rd.IsDBNull(15) ? null : rd.GetString(15), rd.IsDBNull(16) ? null : rd.GetFieldValue<DateTimeOffset>(16));

    /// <summary>Các dòng SP của shop (kể cả đã mất) có itemId trong <paramref name="itemIds"/> — chỉ phần luật xoá cần. Id không có dòng thì vắng mặt.</summary>
    public async Task<Dictionary<long, SellerShopDeleteProduct>> GetSellerShopDeleteProductsAsync(long shopId, IReadOnlyCollection<long> itemIds,
        CancellationToken ct)
    {
        const string sql = @"
SELECT item_id, name, parent_sku, status, gone_at, first_seen_at FROM seller_shop_products WHERE shop_id = $1 AND item_id = ANY($2);";
        var map = new Dictionary<long, SellerShopDeleteProduct>();
        if (itemIds.Count == 0) return map;
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(shopId);
        cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, itemIds.ToArray()));
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
            map[rd.GetInt64(0)] = new SellerShopDeleteProduct(rd.GetInt64(0), rd.IsDBNull(1) ? null : rd.GetString(1), rd.IsDBNull(2) ? null : rd.GetString(2),
                rd.GetString(3), rd.IsDBNull(4) ? null : rd.GetFieldValue<DateTimeOffset>(4), rd.IsDBNull(5) ? null : rd.GetFieldValue<DateTimeOffset>(5));
        return map;
    }

    /// <summary>Tạo yêu cầu xoá: huỷ yêu cầu <c>pending</c> cũ của shop rồi thêm yêu cầu mới (cùng transaction). Hai lần tạo đồng thời cho một shop: lần
    /// thua đụng unique index (23505) → thử lại tối đa 3 lần; vẫn đụng → null (caller trả 409 <c>delete-request-conflict</c>).</summary>
    public async Task<SellerShopDeleteRequestInfo?> CreateSellerShopDeleteRequestAsync(long shopId, int days,
        IReadOnlyList<SellerShopDeleteItem> items, int excludedCount, long? ordersShopId, string mode, CancellationToken ct, int? confirmedCount = null)
    {
        await ExpireSellerShopDeleteRequestsAsync(shopId, ct);
        const string sqlCancel = @"
UPDATE seller_shop_delete_requests SET status = 'cancelled', finished_at = now() WHERE shop_id = $1 AND status = 'pending';";
        const string sqlInsert = @"
INSERT INTO seller_shop_delete_requests (shop_id, status, days, excluded_count, orders_shop_id, mode, confirmed_count) VALUES ($1, 'pending', $2, $3, $4, $5, $6) RETURNING id;";
        const string sqlItems = @"
INSERT INTO seller_shop_delete_request_items (request_id, item_id, sku, name)
SELECT $1, u.item_id, u.sku, u.name FROM unnest($2::bigint[], $3::text[], $4::text[]) AS u(item_id, sku, name);";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await using var conn = await _dataSource.OpenConnectionAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(ct);
                await using (var cmd = new NpgsqlCommand(sqlCancel, conn, tx))
                {
                    cmd.Parameters.AddWithValue(shopId);
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                long id;
                await using (var cmd = new NpgsqlCommand(sqlInsert, conn, tx))
                {
                    cmd.Parameters.AddWithValue(shopId);
                    cmd.Parameters.AddWithValue(days);
                    cmd.Parameters.AddWithValue(excludedCount);
                    cmd.Parameters.Add(Param(ordersShopId));
                    cmd.Parameters.AddWithValue(mode);
                    cmd.Parameters.Add(Param(confirmedCount));
                    id = (long)(await cmd.ExecuteScalarAsync(ct))!;
                }
                await using (var cmd = new NpgsqlCommand(sqlItems, conn, tx))
                {
                    cmd.Parameters.AddWithValue(id);
                    cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, items.Select(i => i.ItemId).ToArray()));
                    cmd.Parameters.Add(Arr(NpgsqlDbType.Text, items.Select(i => Cut(i.Sku)).ToArray()));
                    cmd.Parameters.Add(Arr(NpgsqlDbType.Text, items.Select(i => Cut(i.Name)).ToArray()));
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return await GetSellerShopDeleteRequestAsync(shopId, id, ct);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && attempt < 2) { }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation) { return null; }
        }
        return null;
    }

    /// <summary>Một yêu cầu theo id của shop; null = không có / không thuộc shop.</summary>
    public async Task<SellerShopDeleteRequestInfo?> GetSellerShopDeleteRequestAsync(long shopId, long requestId, CancellationToken ct)
    {
        const string sql = "SELECT " + DeleteRequestCols + " FROM seller_shop_delete_requests r WHERE r.shop_id = $1 AND r.id = $2;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(shopId);
        cmd.Parameters.AddWithValue(requestId);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        return await rd.ReadAsync(ct) ? ReadDeleteRequest(rd) : null;
    }

    /// <summary>Yêu cầu MỚI NHẤT của shop (mọi trạng thái); null = chưa có.</summary>
    public async Task<SellerShopDeleteRequestInfo?> GetSellerShopDeleteCurrentAsync(long shopId, CancellationToken ct)
    {
        await ExpireSellerShopDeleteRequestsAsync(shopId, ct);
        const string sql = "SELECT " + DeleteRequestCols + " FROM seller_shop_delete_requests r WHERE r.shop_id = $1 ORDER BY r.created_at DESC, r.id DESC LIMIT 1;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(shopId);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        return await rd.ReadAsync(ct) ? ReadDeleteRequest(rd) : null;
    }

    /// <summary>Yêu cầu <c>pending</c> của shop + các SP đã lưu (itemId tăng) + cờ / ghép lúc tạo — CHƯA lọc lại. <c>OrdersShopId</c> null = không rõ (yêu cầu cũ).</summary>
    public sealed record SellerShopDeletePendingRow(SellerShopDeleteRequestInfo Info, List<SellerShopDeleteItem> Items, long? OrdersShopId);

    /// <summary>Yêu cầu <c>pending</c> còn hạn của shop (quá hạn thì đã tự <c>cancelled</c> — <see cref="ExpireSellerShopDeleteRequestsAsync"/>); null = không có.</summary>
    public async Task<SellerShopDeletePendingRow?> GetSellerShopDeletePendingAsync(long shopId, CancellationToken ct)
    {
        await ExpireSellerShopDeleteRequestsAsync(shopId, ct);
        const string sqlReq = "SELECT " + DeleteRequestCols + ", r.orders_shop_id FROM seller_shop_delete_requests r WHERE r.shop_id = $1 AND r.status = 'pending';";
        const string sqlItems = "SELECT item_id, sku, name FROM seller_shop_delete_request_items WHERE request_id = $1 ORDER BY item_id;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        SellerShopDeleteRequestInfo info;
        long? ordersShop;
        await using (var cmd = new NpgsqlCommand(sqlReq, conn))
        {
            cmd.Parameters.AddWithValue(shopId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) return null;
            info = ReadDeleteRequest(rd);
            ordersShop = rd.IsDBNull(17) ? null : rd.GetInt64(17);
        }
        var items = new List<SellerShopDeleteItem>();
        await using (var cmd = new NpgsqlCommand(sqlItems, conn))
        {
            cmd.Parameters.AddWithValue(info.RequestId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
                items.Add(new SellerShopDeleteItem(rd.GetInt64(0), rd.IsDBNull(1) ? null : rd.GetString(1), rd.IsDBNull(2) ? null : rd.GetString(2)));
        }
        return new SellerShopDeletePendingRow(info, items, ordersShop);
    }

    /// <summary>Yêu cầu <c>unconfirmed</c> GẦN NHẤT của shop + các id đã gửi lệnh xoá (outcome <c>attempted</c>); null = không có.</summary>
    public async Task<SellerShopDeleteUnconfirmed?> GetSellerShopDeleteUnconfirmedAsync(long shopId, CancellationToken ct)
    {
        const string sqlReq = "SELECT id, created_at FROM seller_shop_delete_requests WHERE shop_id = $1 AND status = 'unconfirmed' ORDER BY created_at DESC, id DESC LIMIT 1;";
        const string sqlItems = "SELECT item_id FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'attempted' ORDER BY item_id;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        long id;
        DateTimeOffset created;
        await using (var cmd = new NpgsqlCommand(sqlReq, conn))
        {
            cmd.Parameters.AddWithValue(shopId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) return null;
            id = rd.GetInt64(0);
            created = rd.GetFieldValue<DateTimeOffset>(1);
        }
        var ids = new List<long>();
        await using (var cmd = new NpgsqlCommand(sqlItems, conn))
        {
            cmd.Parameters.AddWithValue(id);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) ids.Add(rd.GetInt64(0));
        }
        return new SellerShopDeleteUnconfirmed(id, shopId, created, ids);
    }

    /// <summary>Huỷ yêu cầu <c>pending</c> của shop. Yêu cầu không có / không thuộc shop → <see cref="SellerShopDeleteCancelOutcome.NotFound"/>; đã
    /// done / cancelled → <see cref="SellerShopDeleteCancelOutcome.NotPending"/>. Thành công → trả cả bản yêu cầu sau khi huỷ.</summary>
    public async Task<(SellerShopDeleteCancelOutcome Outcome, SellerShopDeleteRequestInfo? Info)> CancelSellerShopDeleteRequestAsync(long shopId,
        long requestId, CancellationToken ct)
    {
        await ExpireSellerShopDeleteRequestsAsync(shopId, ct);
        const string sql = @"
UPDATE seller_shop_delete_requests SET status = 'cancelled', finished_at = now() WHERE shop_id = $1 AND id = $2 AND status = 'pending';";
        int n;
        await using (var conn = await _dataSource.OpenConnectionAsync(ct))
        await using (var cmd = new NpgsqlCommand(sql, conn))
        {
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.AddWithValue(requestId);
            n = await cmd.ExecuteNonQueryAsync(ct);
        }
        var info = await GetSellerShopDeleteRequestAsync(shopId, requestId, ct);
        if (info is null) return (SellerShopDeleteCancelOutcome.NotFound, null);
        return (n > 0 ? SellerShopDeleteCancelOutcome.Cancelled : SellerShopDeleteCancelOutcome.NotPending, info);
    }


    /// <summary>Kết cục <see cref="ClaimSellerShopDeleteRequestAsync"/>.</summary>
    public enum SellerShopDeleteClaimOutcome { Claimed, NotFound, NotPending, HeldByOther }

    /// <summary>
    /// NHẬN (giữ chỗ / lease) yêu cầu xoá <c>pending</c> cho <paramref name="executor"/> trong <paramref name="leaseMinutes"/> phút (kẹp [1..<see cref="SellerShopLimits.MaxDeleteClaimMinutes"/>]).
    /// Status KHÔNG đổi (vẫn <c>pending</c>). Một UPDATE nguyên tử: chỉ ghi khi chưa ai giữ, lease đã hết hạn, hoặc chính <paramref name="executor"/> giữ (gia hạn) — hai bên gọi cùng lúc chỉ MỘT bên thắng.
    /// Trả kèm bản yêu cầu (có <c>ClaimedBy</c> / <c>ClaimUntil</c> hiện hành).
    /// </summary>
    public async Task<(SellerShopDeleteClaimOutcome Outcome, SellerShopDeleteRequestInfo? Info)> ClaimSellerShopDeleteRequestAsync(long shopId, long requestId,
        string executor, int? leaseMinutes, CancellationToken ct)
    {
        await ExpireSellerShopDeleteRequestsAsync(shopId, ct);
        var phut = Math.Clamp(leaseMinutes ?? SellerShopLimits.DeleteClaimMinutes, 1, SellerShopLimits.MaxDeleteClaimMinutes);
        const string sql = @"
UPDATE seller_shop_delete_requests SET claimed_by = $3, claim_until = now() + make_interval(mins => $4)
WHERE shop_id = $1 AND id = $2 AND status = 'pending'
  AND (claimed_by IS NULL OR claim_until IS NULL OR claim_until <= now() OR claimed_by = $3);";
        int n;
        await using (var conn = await _dataSource.OpenConnectionAsync(ct))
        await using (var cmd = new NpgsqlCommand(sql, conn))
        {
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.AddWithValue(requestId);
            cmd.Parameters.AddWithValue(executor);
            cmd.Parameters.AddWithValue(phut);
            n = await cmd.ExecuteNonQueryAsync(ct);
        }
        var info = await GetSellerShopDeleteRequestAsync(shopId, requestId, ct);
        if (info is null) return (SellerShopDeleteClaimOutcome.NotFound, null);
        if (n > 0) return (SellerShopDeleteClaimOutcome.Claimed, info);
        return (info.Status != SellerShopDeleteStatuses.Pending ? SellerShopDeleteClaimOutcome.NotPending : SellerShopDeleteClaimOutcome.HeldByOther, info);
    }

    /// <summary>
    /// NHẢ giữ chỗ (<c>claimed_by</c> / <c>claim_until</c> về NULL) của yêu cầu <c>pending</c> — chỉ khi CHÍNH <paramref name="executor"/> đang giữ (không nhả được chỗ của bên khác). Check đơn dùng khi bỏ giữa chừng
    /// TRƯỚC khi gửi lệnh xoá nào, để extension seller-sync claim được ngay thay vì chờ hết lease. true = đã nhả.
    /// </summary>
    public async Task<bool> ReleaseSellerShopDeleteClaimAsync(long shopId, long requestId, string executor, CancellationToken ct)
    {
        const string sql = @"
UPDATE seller_shop_delete_requests SET claimed_by = NULL, claim_until = NULL
WHERE shop_id = $1 AND id = $2 AND status = 'pending' AND claimed_by = $3;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(shopId);
        cmd.Parameters.AddWithValue(requestId);
        cmd.Parameters.AddWithValue(executor);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <summary>Báo kết quả bị từ chối vì một bên KHÁC đang giữ chỗ (lease còn hạn) yêu cầu — xem <see cref="ApplySellerShopDeleteResultAsync"/>.</summary>
    public sealed class SellerShopDeleteClaimedException(string? claimedBy, DateTimeOffset? until) : Exception("delete-request-claimed")
    {
        public string? ClaimedBy { get; } = claimedBy;
        public DateTimeOffset? Until { get; } = until;
    }

    /// <summary>Ghi kết quả extension báo (một transaction, khoá dòng yêu cầu). Nhận khi yêu cầu đang pending / unconfirmed / cancelled.
    /// <para><b>Giữ chỗ:</b> yêu cầu đang bị bên KHÁC giữ chỗ (<c>claimed_by</c> ≠ <paramref name="executor"/> và lease còn hạn) ⇒ ném <see cref="SellerShopDeleteClaimedException"/> (endpoint trả 409
    /// <c>delete-request-claimed</c>), không ghi gì. Không ai giữ / lease hết hạn / chính bên giữ báo ⇒ nhận như thường; ghi xong xoá giữ chỗ.</para>
    /// <para><paramref name="verified"/>=false: extension ĐÃ GỬI lệnh xoá nhưng không đọc lại được — chỉ ghi outcome <c>attempted</c> cho <paramref name="attempted"/> ∩ yêu cầu
    /// (không đè kết quả đã biết), yêu cầu → <c>unconfirmed</c>, KHÔNG gỡ dòng nào, hai danh sách <paramref name="deleted"/> / <paramref name="notDeleted"/> bị bỏ qua. Yêu cầu
    /// đã <c>done</c> thì báo chưa xác nhận bị bỏ qua (không lùi trạng thái).</para>
    /// <para><paramref name="verified"/>=true: ghi kết quả từng SP, xoá CỨNG các dòng <c>seller_shop_products</c> có itemId thuộc yêu cầu và nằm trong <paramref name="deleted"/>,
    /// <c>pending</c> / <c>unconfirmed</c> → <c>done</c> (yêu cầu <c>cancelled</c> giữ nguyên trạng thái nhưng vẫn ghi kết quả + gỡ dòng: SP đã mất thật trên Shopee). Gửi lại lần
    /// hai: không xoá thêm gì, không lỗi. Số xoá / không xoá TÍNH LẠI từ kết quả từng SP.</para>
    /// null = yêu cầu không có / không thuộc shop.</summary>
    public async Task<SellerShopDeleteResultResponse?> ApplySellerShopDeleteResultAsync(long shopId, long requestId,
        IReadOnlyCollection<long> deleted, IReadOnlyCollection<long> notDeleted, IReadOnlyCollection<long> attempted, bool verified, bool stopped,
        string? message, CancellationToken ct, string? executor = null)
    {
        const string sqlLock = "SELECT status, claimed_by, claim_until FROM seller_shop_delete_requests WHERE id = $1 AND shop_id = $2 FOR UPDATE;";
        const string sqlInReq = "SELECT item_id FROM seller_shop_delete_request_items WHERE request_id = $1;";
        // removed_at (migration 13) = lúc Hub NHẬN kết quả xoá thành công của TỪNG SP (giữ mốc đầu nếu báo lại): đọc dần (observedAt) cần biết SP bị gỡ cứng lúc nào — finished_at của yêu cầu đã HUỶ là lúc huỷ,
        // không phải lúc extension xoá xong rồi báo verified về sau (vòng sửa 2, C3).
        const string sqlOutcome = "UPDATE seller_shop_delete_request_items SET outcome = $3, removed_at = CASE WHEN $3 = 'deleted' THEN COALESCE(removed_at, now()) ELSE removed_at END WHERE request_id = $1 AND item_id = ANY($2);";
        // Báo chưa xác nhận không được đè kết quả đã biết (deleted / not-deleted) của lần báo trước.
        const string sqlAttempted = "UPDATE seller_shop_delete_request_items SET outcome = 'attempted' WHERE request_id = $1 AND item_id = ANY($2) AND outcome IS NULL;";
        const string sqlRemove = "DELETE FROM seller_shop_products WHERE shop_id = $1 AND item_id = ANY($2);";
        const string sqlFinish = @"
UPDATE seller_shop_delete_requests SET
  status = CASE WHEN status IN ('pending', 'unconfirmed') THEN 'done' ELSE status END,
  finished_at = COALESCE(finished_at, now()),
  deleted_count = (SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'deleted'),
  not_deleted_count = (SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'not-deleted'),
  stopped = $2, message = $3, claimed_by = NULL, claim_until = NULL
WHERE id = $1;";
        const string sqlUnconfirmed = @"
UPDATE seller_shop_delete_requests SET status = 'unconfirmed', finished_at = COALESCE(finished_at, now()), stopped = $2, message = $3, claimed_by = NULL, claim_until = NULL WHERE id = $1;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        string status;
        await using (var cmd = new NpgsqlCommand(sqlLock, conn, tx))
        {
            cmd.Parameters.AddWithValue(requestId);
            cmd.Parameters.AddWithValue(shopId);
            await using var rdLock = await cmd.ExecuteReaderAsync(ct);
            if (!await rdLock.ReadAsync(ct)) return null;
            status = rdLock.GetString(0);
            var heldBy = rdLock.IsDBNull(1) ? null : rdLock.GetString(1);
            DateTimeOffset? heldUntil = rdLock.IsDBNull(2) ? null : rdLock.GetFieldValue<DateTimeOffset>(2);
            if (SellerShopDeleteConfirm.BiBenKhacGiu(heldBy, heldUntil, executor, DateTimeOffset.UtcNow))
                throw new SellerShopDeleteClaimedException(heldBy, heldUntil);
        }
        var inRequest = new HashSet<long>();
        await using (var cmd = new NpgsqlCommand(sqlInReq, conn, tx))
        {
            cmd.Parameters.AddWithValue(requestId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) inRequest.Add(rd.GetInt64(0));
        }
        var ignored = deleted.Concat(notDeleted).Concat(attempted).Distinct().Count(i => !inRequest.Contains(i));

        if (!verified)
        {
            if (status != SellerShopDeleteStatuses.Done)
            {
                var ids = attempted.Where(inRequest.Contains).Distinct().ToArray();
                if (ids.Length > 0)
                {
                    await using var cmd = new NpgsqlCommand(sqlAttempted, conn, tx);
                    cmd.Parameters.AddWithValue(requestId);
                    cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, ids));
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await using var fin = new NpgsqlCommand(sqlUnconfirmed, conn, tx);
                fin.Parameters.AddWithValue(requestId);
                fin.Parameters.AddWithValue(stopped);
                fin.Parameters.Add(Param(Cut(message)));
                await fin.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            return new SellerShopDeleteResultResponse(0, ignored);
        }

        var okDeleted = deleted.Where(inRequest.Contains).Distinct().ToArray();
        var okNot = notDeleted.Where(inRequest.Contains).Distinct().ToArray();
        foreach (var (ids, outcome) in new[] { (okDeleted, "deleted"), (okNot, "not-deleted") })
        {
            if (ids.Length == 0) continue;
            await using var cmd = new NpgsqlCommand(sqlOutcome, conn, tx);
            cmd.Parameters.AddWithValue(requestId);
            cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, ids));
            cmd.Parameters.AddWithValue(outcome);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        var removed = 0;
        if (okDeleted.Length > 0)
        {
            await using var cmd = new NpgsqlCommand(sqlRemove, conn, tx);
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, okDeleted));
            removed = await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var cmd = new NpgsqlCommand(sqlFinish, conn, tx))
        {
            cmd.Parameters.AddWithValue(requestId);
            cmd.Parameters.AddWithValue(stopped);
            cmd.Parameters.Add(Param(Cut(message)));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return new SellerShopDeleteResultResponse(removed, ignored);
    }
}
