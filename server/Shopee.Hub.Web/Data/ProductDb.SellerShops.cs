using Npgsql;
using NpgsqlTypes;
using Shopee.Core.Coordination;

namespace Shopee.Hub;

/// <summary>Lỗi body của một phần <c>sync</c> (400): <see cref="Error"/> ổn định; <see cref="Index"/> + <see cref="Reason"/> khi lỗi ở một SP.</summary>
public sealed record SellerShopSyncError(string Error, int? Index = null, string? Reason = null);

/// <summary>
/// Phần ProductDb: "SP trên Shopee" của từng shop (GĐ10, migration 6). Extension gửi ẢNH CHỤP ĐẦY ĐỦ một lượt đồng bộ, có thể chia
/// nhiều phần cùng <c>syncId</c>:
/// <list type="bullet">
/// <item>Mỗi phần (1 transaction): ghi lượt (mốc bắt đầu = lúc nhận phần đầu tiên của lượt) + thêm số phần, upsert SP của phần (đặt
/// <c>synced_at = now()</c>, bỏ <c>gone_at</c>), cập nhật tên shop.</item>
/// <item>Phần cuối: đủ các phần 0..part thì CHỐT — SP còn (chưa mất) có trạng thái thuộc <c>completeStatuses</c> mà <c>synced_at</c> trước
/// mốc bắt đầu lượt (tức lượt này không thấy) → <c>gone_at = now()</c>. So theo mốc bắt đầu chứ không theo syncId: lượt khác chạy chen giữa
/// ghi SP sau mốc đó cũng không bị đánh nhầm là mất. Thiếu phần → không chốt (trả <c>Incomplete</c>), không đánh dấu gì.</item>
/// <item>SP trạng thái không thuộc <c>completeStatuses</c> không bao giờ bị đánh dấu mất ở lượt đó.</item>
/// <item>ĐỌC DẦN (app check đơn, vòng sửa 1 phần B + vòng sửa 2): phần tạm có thể mang <c>observedAgeMs</c> (TUỔI của lúc đọc; Hub tự tính <c>observedAt = now() − tuổi</c> bằng đồng hồ của Hub, nên lệch đồng hồ app không
/// ảnh hưởng) để bỏ qua SP mất / gỡ cứng SAU lúc đọc — <see cref="SellerShopsDaMatSauMoc"/>, và lệnh chốt RIÊNG <see cref="ChotDocDanSellerShopAsync"/> (đánh mất theo danh sách id đích danh,
/// <c>last_sync_at = asOf</c>) thay cho <c>final</c> — xem các hàm đó.</item>
/// </list>
/// SQL viết TAY như các phần khác.
/// </summary>
public sealed partial class ProductDb
{
    /// <summary>Kiểm body một phần <c>sync</c> (hàm thuần, test được không cần Postgres). null = hợp lệ.</summary>
    internal static SellerShopSyncError? ValidateSellerShopSync(SellerShopSyncRequest? r)
    {
        if (r is null) return new("body-required");
        if (!SellerShopLimits.IsValidSyncId(r.SyncId)) return new("sync-id");
        if (r.Part is < 0 or >= SellerShopLimits.MaxParts) return new("part");
        if (r.Items is null) return new("items-required");
        if (r.Items.Count > SellerShopLimits.MaxItemsPerPart) return new("too-many-items");
        if (r.ObservedAgeMs is { } tuoi && !SellerShopLimits.IsValidDocDanTuoiMs(tuoi)) return new("observed-age");
        if (r.Final)
        {
            // Phần cuối bắt buộc nói rõ đã quét đủ những trạng thái nào — thiếu mà coi là "không trạng thái nào" thì vô hại nhưng che lỗi
            // client; coi là "mọi trạng thái" thì đánh mất nhầm cả shop. Bắt buộc có, đúng luật.
            if (r.CompleteStatuses is not { Count: > 0 } cs || cs.Any(s => !SellerShopLimits.IsValidStatus(s))) return new("complete-statuses");
        }
        for (var i = 0; i < r.Items.Count; i++)
        {
            var it = r.Items[i];
            string? reason = it switch
            {
                null => "item-null",
                { ItemId: <= 0 } => "item-id",
                _ when !SellerShopLimits.IsValidStatus(it.Status) => "status",
                { ParentSku.Length: > SellerShopLimits.MaxSkuLength } => "sku-too-long",
                _ when it.Variations is { } v && v.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null) => "variations",
                _ when it.Variations is { ValueKind: JsonValueKind.Array } v2 && v2.GetRawText().Length > SellerShopLimits.MaxVariationsJson
                    => "variations-too-large",
                _ => null,
            };
            if (reason is not null) return new("bad-item", i, reason);
        }
        return null;
    }

    /// <summary>Trường vi phạm của một SP trước khi ghi (hàm thuần): giữ cho SP trạng thái <see cref="SellerShopStatuses.Violation"/>, và cho SP <see cref="SellerShopStatuses.Live"/> CHỈ KHI loại con là
    /// <see cref="SellerShopViolationTypes.Deboosted"/> ("Hạn chế hiển thị" = CỜ trên SP đang bán, vẫn bán được); trạng thái khác → bỏ hết. Loại con sai dạng → null (không từ chối cả phần — tương thích extension lạ); chữ bị cắt như tên SP.</summary>
    internal static (string? Type, string? Kind, string? Reason, DateTimeOffset? Deadline) NormalizeViolation(SellerShopProductItem it)
    {
        var coCo = it.Status == SellerShopStatuses.Live && it.ViolationType == SellerShopViolationTypes.Deboosted;
        if (it.Status != SellerShopStatuses.Violation && !coCo) return (null, null, null, null);
        var type = SellerShopLimits.IsValidStatus(it.ViolationType) ? it.ViolationType : null;
        return (type, Cut(it.ViolationKind), Cut(it.ViolationReason), it.ViolationDeadline);
    }

    /// <summary>Cột của danh sách RÚT GỌN (Vi phạm / Chờ duyệt): incoming null thì GIỮ giá trị đã có; trạng thái khác (live / nháp = danh sách đầy đủ) ghi đè như cũ. Mảnh SQL cho <c>ON CONFLICT DO UPDATE</c>.</summary>
    internal static string Rut(string col) =>
        $"CASE WHEN EXCLUDED.status IN ('{SellerShopStatuses.Violation}','{SellerShopStatuses.Reviewing}') THEN COALESCE(EXCLUDED.{col}, seller_shop_products.{col}) ELSE EXCLUDED.{col} END";

    /// <summary>Cột vi phạm: ghi đè theo lượt này, TRỪ khi $20 (KeepDeboostedFlags) = true và lượt này không kèm cờ trên SP đang bán mà dòng cũ là cờ 'deboosted' đang bán — khi đó giữ cờ cũ.</summary>
    internal static string GiuCo(string col) =>
        $"CASE WHEN $20::boolean AND EXCLUDED.violation_type IS NULL AND EXCLUDED.status = '{SellerShopStatuses.Live}' AND seller_shop_products.status = '{SellerShopStatuses.Live}' AND seller_shop_products.violation_type = '{SellerShopViolationTypes.Deboosted}' THEN seller_shop_products.{col} ELSE EXCLUDED.{col} END";

    /// <summary>Kiểm body lệnh chốt đọc dần (hàm thuần). null = hợp lệ. Mã lỗi: <c>body-required</c> / <c>sync-id</c> / <c>as-of</c> / <c>gone-ids</c> / <c>too-many-gone-ids</c> / <c>complete-statuses</c>.</summary>
    internal static SellerShopSyncError? ValidateSellerShopDocDanChot(SellerShopDocDanChotRequest? r)
    {
        if (r is null) return new("body-required");
        if (!SellerShopLimits.IsValidSyncId(r.SyncId)) return new("sync-id");
        if (r.AsOfAgeMs is not { } tuoi || !SellerShopLimits.IsValidDocDanTuoiMs(tuoi)) return new("as-of");
        if (r.GoneIds is null) return new("gone-ids");
        if (r.GoneIds.Count > SellerShopLimits.MaxDocDanGoneIds) return new("too-many-gone-ids");
        if (r.GoneIds.Any(i => i <= 0)) return new("gone-ids");
        if (r.CompleteStatuses is not { Count: > 0 } cs || cs.Any(x => !SellerShopLimits.IsValidStatus(x))) return new("complete-statuses");
        return null;
    }

    /// <summary>Kết quả ghi một phần: <see cref="Incomplete"/> = phần cuối tới mà còn thiếu phần (danh sách phần thiếu) — đã ghi SP của
    /// phần, KHÔNG chốt.</summary>
    public sealed record SellerShopSyncOutcome(SellerShopSyncResponse? Response, List<int>? Incomplete);

    /// <summary>Ghi một phần đã qua <see cref="ValidateSellerShopSync"/>. Xem mô tả lớp.</summary>
    public async Task<SellerShopSyncOutcome> SyncSellerShopAsync(long shopId, SellerShopSyncRequest r, CancellationToken ct)
    {
        const string sqlRun = @"
INSERT INTO seller_shop_sync_runs (shop_id, sync_id, started_at) VALUES ($1, $2, now())
ON CONFLICT (shop_id, sync_id) DO NOTHING;";
        // UPDATE khoá dòng lượt tới hết transaction: hai phần cùng lượt tới cùng lúc thì nối số phần lần lượt, không mất phần nào.
        const string sqlPart = @"
UPDATE seller_shop_sync_runs
SET parts = CASE WHEN $3 = ANY(parts) THEN parts ELSE array_append(parts, $3) END
WHERE shop_id = $1 AND sync_id = $2
RETURNING started_at, parts, finalized_at;";
        const string sqlShop = @"
INSERT INTO seller_shops (shop_id, shop_name, shop_user_id) VALUES ($1, $2, $3)
ON CONFLICT (shop_id) DO UPDATE SET
  shop_name = COALESCE(EXCLUDED.shop_name, seller_shops.shop_name),
  shop_user_id = COALESCE(EXCLUDED.shop_user_id, seller_shops.shop_user_id),
  updated_at = now();";
        var sqlUpsert = @"
INSERT INTO seller_shop_products (shop_id, item_id, shop_name, shop_user_id, name, parent_sku, status, price_min, price_max, stock,
  cover_image, variations, shopee_created_at, shopee_modified_at, synced_at, gone_at, last_sync_id, first_seen_at,
  violation_type, violation_kind, violation_reason, violation_deadline)
SELECT $1, u.item_id, $2, $3, u.name, u.parent_sku, u.status, u.price_min, u.price_max, u.stock, u.cover_image, u.variations::jsonb,
  u.created_at, u.modified_at, now(), NULL, $4, now(),
  u.violation_type, u.violation_kind, u.violation_reason, u.violation_deadline
FROM unnest($5::bigint[], $6::text[], $7::text[], $8::text[], $9::bigint[], $10::bigint[], $11::bigint[], $12::text[], $13::text[],
  $14::timestamptz[], $15::timestamptz[], $16::text[], $17::text[], $18::text[], $19::timestamptz[])
  AS u(item_id, name, parent_sku, status, price_min, price_max, stock, cover_image, variations, created_at, modified_at,
       violation_type, violation_kind, violation_reason, violation_deadline)
ON CONFLICT (shop_id, item_id) DO UPDATE SET
  shop_name = COALESCE(EXCLUDED.shop_name, seller_shop_products.shop_name),
  shop_user_id = COALESCE(EXCLUDED.shop_user_id, seller_shop_products.shop_user_id),
  -- Danh sách Vi phạm / Chờ duyệt của Shopee là bản GHI RÚT GỌN (thường thiếu tên / ảnh / giá / tồn / phân loại / mốc tạo): thiếu thì GIỮ giá trị đã biết thay vì xoá. Live / nháp là danh sách đầy đủ → ghi đè như cũ (null = Shopee không trả = xoá).
  name = " + Rut("name") + @",
  -- Lượt đọc thiếu (SKU rỗng) không được xoá SKU đã biết của SP.
  parent_sku = COALESCE(NULLIF(btrim(EXCLUDED.parent_sku), ''), seller_shop_products.parent_sku),
  status = EXCLUDED.status, price_min = " + Rut("price_min") + @",
  price_max = " + Rut("price_max") + @", stock = " + Rut("stock") + @", cover_image = " + Rut("cover_image") + @", variations = " + Rut("variations") + @",
  shopee_created_at = " + Rut("shopee_created_at") + @", shopee_modified_at = " + Rut("shopee_modified_at") + @", synced_at = now(), gone_at = NULL, last_sync_id = EXCLUDED.last_sync_id,
  -- Trường vi phạm: ghi đè theo lượt này (SP hết vi phạm → NULL), TRỪ cờ deboosted của SP đang bán khi danh sách Hạn chế hiển thị lượt này không đọc đủ ($20 = true): giữ cờ cũ.
  violation_type = " + GiuCo("violation_type") + @", violation_kind = " + GiuCo("violation_kind") + @", violation_reason = " + GiuCo("violation_reason") + @", violation_deadline = " + GiuCo("violation_deadline") + @",
  -- GĐ15: first_seen_at = mốc BẮT ĐẦU đợt đang hoạt động hiện tại. Đặt lại now() khi SP quay lại: dòng cũ đã mất (gone_at) rồi hiện lại, hoặc SP RỜI bản nháp (nháp → live / chờ duyệt / vi phạm = được đăng).
  -- Chuyển qua lại giữa live / vi phạm / chờ duyệt KHÔNG đặt lại (vẫn là cùng đợt hoạt động). Mọi ca khác giữ mốc cũ. (Vế phải của SET đọc giá trị CŨ của dòng, nên gone_at / status ở đây là trước lượt này.)
  first_seen_at = CASE
    WHEN seller_shop_products.gone_at IS NOT NULL THEN now()
    WHEN seller_shop_products.status = '" + SellerShopStatuses.Draft + @"' AND EXCLUDED.status <> '" + SellerShopStatuses.Draft + @"' THEN now()
    ELSE COALESCE(seller_shop_products.first_seen_at, EXCLUDED.first_seen_at) END;";
        const string sqlGone = @"
UPDATE seller_shop_products SET gone_at = now()
WHERE shop_id = $1 AND gone_at IS NULL AND status = ANY($2) AND synced_at < $3;";
        // Tham số vị trí ($1…) không dùng được cho lệnh nhiều câu → mỗi câu một lệnh.
        const string sqlRunDone = "UPDATE seller_shop_sync_runs SET finalized_at = now() WHERE shop_id = $1 AND sync_id = $2;";
        const string sqlShopDone = @"
UPDATE seller_shops SET last_sync_at = now(), last_sync_id = $2, last_complete_statuses = $3, updated_at = now() WHERE shop_id = $1;";
        // Lượt cũ bỏ dở (không bao giờ tới phần cuối) chỉ là rác nhỏ — dọn khi có lượt khác chốt.
        const string sqlRunsCleanup = @"
DELETE FROM seller_shop_sync_runs WHERE shop_id = $1 AND sync_id <> $2 AND started_at < now() - interval '2 days';";

        // Khử trùng itemId trong phần (ON CONFLICT không cho một lệnh chạm cùng dòng hai lần): bản ĐẦU giữ — extension gửi live trước
        // draft, cùng id ở cả hai thì coi là đang hoạt động.
        var items = new List<SellerShopProductItem>();
        var seen = new HashSet<long>();
        foreach (var it in r.Items!)
            if (it is not null && seen.Add(it.ItemId)) items.Add(it);
        var shopName = Cut(r.ShopName);

        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var cmd = new NpgsqlCommand(sqlRun, conn, tx))
        {
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.AddWithValue(r.SyncId!);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        DateTimeOffset startedAt;
        int[] parts;
        bool alreadyFinal;
        await using (var cmd = new NpgsqlCommand(sqlPart, conn, tx))
        {
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.AddWithValue(r.SyncId!);
            cmd.Parameters.AddWithValue(r.Part);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            await rd.ReadAsync(ct);
            startedAt = rd.GetFieldValue<DateTimeOffset>(0);
            parts = rd.GetFieldValue<int[]>(1);
            alreadyFinal = !rd.IsDBNull(2);
        }
        await using (var cmd = new NpgsqlCommand(sqlShop, conn, tx))
        {
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.Add(Param(shopName));
            cmd.Parameters.Add(Param(r.ShopUserId));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        // ĐỌC DẦN: SP mất / gỡ cứng SAU lúc client đọc thì KHÔNG upsert (dữ liệu đọc trước khi người dùng xoá không được làm SP sống lại).
        var boQua = 0;
        if (r.ObservedAgeMs is { } observedAgeMs && items.Count > 0)
        {
            var mat = await SellerShopsDaMatSauMoc(conn, tx, shopId, items.Select(i => i.ItemId).ToArray(), observedAgeMs, ct);
            if (mat.Count > 0)
            {
                boQua = items.RemoveAll(i => mat.Contains(i.ItemId));
            }
        }

        if (items.Count > 0)
        {
            await using var cmd = new NpgsqlCommand(sqlUpsert, conn, tx);
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.Add(Param(shopName));
            cmd.Parameters.Add(Param(r.ShopUserId));
            cmd.Parameters.AddWithValue(r.SyncId!);
            cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, items.Select(i => (long?)i.ItemId).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, items.Select(i => Cut(i.Name)).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, items.Select(i => string.IsNullOrWhiteSpace(i.ParentSku) ? null : i.ParentSku.Trim()).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, items.Select(i => i.Status).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, items.Select(i => i.PriceMin).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, items.Select(i => i.PriceMax).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, items.Select(i => i.Stock).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, items.Select(i => Cut(i.CoverImage)).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, items.Select(i =>
                i.Variations is { ValueKind: JsonValueKind.Array } v ? v.GetRawText() : null).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.TimestampTz, items.Select(i => i.CreatedAt?.UtcDateTime).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.TimestampTz, items.Select(i => i.ModifiedAt?.UtcDateTime).ToArray()));
            var vi = items.Select(NormalizeViolation).ToArray();
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, vi.Select(v => v.Type).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, vi.Select(v => v.Kind).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, vi.Select(v => v.Reason).ToArray()));
            cmd.Parameters.Add(Arr(NpgsqlDbType.TimestampTz, vi.Select(v => v.Deadline?.UtcDateTime).ToArray()));
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = r.KeepDeboostedFlags == true });   // $20
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var finalized = false;
        var gone = 0;
        Dictionary<string, long>? counts = null;
        if (r.Final)
        {
            var missing = Enumerable.Range(0, r.Part + 1).Where(p => !parts.Contains(p)).ToList();
            if (missing.Count > 0)
            {
                await tx.CommitAsync(ct);
                return new SellerShopSyncOutcome(null, missing);
            }
            if (!alreadyFinal)
            {
                // Lượt đã chốt rồi (client gửi lại phần cuối vì mất phản hồi) thì không chốt lại.
                await using (var cmd = new NpgsqlCommand(sqlGone, conn, tx))
                {
                    cmd.Parameters.AddWithValue(shopId);
                    cmd.Parameters.Add(Arr(NpgsqlDbType.Text, r.CompleteStatuses!.Distinct(StringComparer.Ordinal).ToArray()));
                    cmd.Parameters.Add(ParamTs(startedAt));
                    gone = await cmd.ExecuteNonQueryAsync(ct);
                }
                foreach (var sql in new[] { sqlRunDone, sqlShopDone, sqlRunsCleanup })
                {
                    await using var cmd = new NpgsqlCommand(sql, conn, tx);
                    cmd.Parameters.AddWithValue(shopId);
                    cmd.Parameters.AddWithValue(r.SyncId!);
                    if (ReferenceEquals(sql, sqlShopDone))
                        cmd.Parameters.Add(JsonbOf(r.CompleteStatuses!.Distinct(StringComparer.Ordinal).ToArray()));
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }
            finalized = true;
            counts = await CountActiveAsync(conn, tx, shopId, ct);
        }
        await tx.CommitAsync(ct);
        return new SellerShopSyncOutcome(new SellerShopSyncResponse(r.SyncId!, r.Part, items.Count, finalized, gone, counts, boQua), null);   // Skipped luôn có mặt (0 nếu không bỏ qua gì) — app dùng sự VẮNG MẶT của nó để nhận ra Hub cũ
    }

    /// <summary>
    /// Các id trong <paramref name="itemIds"/> mà SAU lúc đọc (<c>observedAt = now() − <paramref name="observedAgeMs"/></c>, tính bằng đồng hồ của Postgres — cùng đồng hồ đã ghi <c>gone_at</c> / <c>removed_at</c>) đã bị mất:
    /// (a) dòng còn nhưng <c>gone_at &gt;= observedAt</c>; (b) KHÔNG còn dòng và nằm trong yêu cầu xoá (<c>outcome = 'deleted'</c>) mà MỐC GỠ <c>COALESCE(removed_at, finished_at) &gt;= observedAt</c> (Product Man gỡ cứng
    /// sau khi xoá thật). <c>removed_at</c> là mốc Hub nhận kết quả xoá của TỪNG SP (migration 13) — yêu cầu bị HUỶ (<c>finished_at</c> = lúc huỷ, rất sớm) mà extension vẫn xoá xong và báo verified về sau thì
    /// <c>finished_at</c> không phản ánh lúc xoá thật (vòng sửa 2, C3); dòng cũ chưa có <c>removed_at</c> thì rơi về <c>finished_at</c>. Upsert của phần tạm đọc dần bỏ qua các id này.
    /// </summary>
    private static async Task<HashSet<long>> SellerShopsDaMatSauMoc(NpgsqlConnection conn, NpgsqlTransaction tx, long shopId, long[] itemIds, long observedAgeMs,
        CancellationToken ct)
    {
        // observedAt = now() − tuổi, tính bằng đồng hồ Postgres (cùng đồng hồ đã ghi gone_at / removed_at) rồi so ở hàm tuyệt đối bên dưới.
        DateTimeOffset observedAt;
        await using (var cmd = new NpgsqlCommand("SELECT now() - ($1::float8 * interval '1 millisecond');", conn, tx))
        {
            cmd.Parameters.AddWithValue(observedAgeMs);
            observedAt = Utc((DateTime)(await cmd.ExecuteScalarAsync(ct))!);
        }

        return await SellerShopsDaMatSauMocTaiMoc(conn, tx, shopId, itemIds, observedAt, ct);
    }

    /// <summary>
    /// Phần so mốc của <see cref="SellerShopsDaMatSauMoc"/> với <paramref name="observedAt"/> TUYỆT ĐỐI (đồng hồ Postgres). Tách ra để test biên chính xác (bằng đúng mốc): dòng còn mà <c>gone_at &gt;= observedAt</c> (bằng ⇒ coi là mất SAU
    /// lúc đọc, an toàn phía KHÔNG sống lại), hoặc id đã gỡ cứng mà <c>COALESCE(removed_at, finished_at) &gt;= observedAt</c> (cùng biên).
    /// </summary>
    internal static async Task<HashSet<long>> SellerShopsDaMatSauMocTaiMoc(NpgsqlConnection conn, NpgsqlTransaction? tx, long shopId, long[] itemIds, DateTimeOffset observedAt,
        CancellationToken ct)
    {
        const string sql = @"
SELECT item_id FROM seller_shop_products WHERE shop_id = $1 AND item_id = ANY($2) AND gone_at >= $3
UNION
SELECT i.item_id FROM seller_shop_delete_request_items i JOIN seller_shop_delete_requests q ON q.id = i.request_id
WHERE q.shop_id = $1 AND i.item_id = ANY($2) AND i.outcome = 'deleted' AND COALESCE(i.removed_at, q.finished_at) >= $3
  AND NOT EXISTS (SELECT 1 FROM seller_shop_products p WHERE p.shop_id = $1 AND p.item_id = i.item_id);";
        var kq = new HashSet<long>();
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(shopId);
        cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, itemIds));
        cmd.Parameters.Add(ParamTs(observedAt));
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct)) kq.Add(rd.GetInt64(0));
        return kq;
    }

    /// <summary>Hub đã có lượt đồng bộ MỚI HƠN lúc lượt đọc bắt đầu? <c>last_sync_at &gt; asOf</c> NGHIÊM NGẶT: bằng đúng asOf là CHÍNH lệnh chốt trước đó của lượt này (mốc ghi bằng asOf) chứ không phải lượt khác — không được coi là mới hơn.</summary>
    internal static bool LaHubMoiHon(DateTimeOffset? lastSyncAt, DateTimeOffset asOf) => lastSyncAt is { } moc && moc > asOf;

    /// <summary>Kết cục lệnh chốt đọc dần.</summary>
    public enum SellerShopDocDanChotKind { Ok, ShopUnknown, HubNewer }

    /// <summary><see cref="Response"/> khi <see cref="Kind"/> = Ok; <see cref="LastSyncAt"/> khi <see cref="SellerShopDocDanChotKind.HubNewer"/>.</summary>
    public sealed record SellerShopDocDanChotOutcome(SellerShopDocDanChotKind Kind, SellerShopDocDanChotResponse? Response, DateTimeOffset? LastSyncAt);

    /// <summary>
    /// <b>LỆNH CHỐT RIÊNG của "đọc dần"</b> (thay cho <c>final</c> của <see cref="SyncSellerShopAsync"/>; lệnh <c>sync</c> cũ giữ nguyên hành vi cho Product Man). MỘT transaction:
    /// <list type="number">
    /// <item><c>SELECT … FROM seller_shops WHERE shop_id = $1 FOR UPDATE</c> — hai lệnh chốt đua nhau thì nối tiếp. Shop chưa có dòng ⇒ <see cref="SellerShopDocDanChotKind.ShopUnknown"/>, không ghi gì.
    /// <c>asOf = now() − AsOfAgeMs</c> được tính ở chính câu này bằng đồng hồ Postgres (vòng sửa 2, C2 — không nhận giờ tuyệt đối từ app nên lệch đồng hồ không ảnh hưởng).</item>
    /// <item><c>last_sync_id</c> = <c>syncId</c> ⇒ lệnh này đã chốt rồi (client gửi lại vì mất phản hồi): thành công như lần đầu, KHÔNG ghi gì thêm.</item>
    /// <item><c>last_sync_at</c> &gt; <c>asOf</c> ⇒ <see cref="SellerShopDocDanChotKind.HubNewer"/> (Product Man / máy khác đã chốt sau khi lượt đọc bắt đầu), không ghi gì.</item>
    /// <item>Đánh mất CHỈ các id trong <c>goneIds</c> còn sống, trạng thái thuộc <c>completeStatuses</c> và <c>synced_at &lt; asOf</c> (SP ai đó vừa đồng bộ sau <c>asOf</c> thì không đánh).</item>
    /// <item><c>last_sync_at = asOf</c>, <c>last_sync_id = syncId</c>, <c>last_complete_statuses</c>, <c>updated_at = now()</c>.</item>
    /// <item>Dọn <c>seller_shop_sync_runs</c> của shop: lượt <c>sync</c> bỏ dở quá 2 ngày (cùng luật dọn của <c>sync</c> — vòng sửa 2, C8; vòng sửa 3, D9 sửa lại câu chữ). Lệnh chốt này tự nó không đọc / ghi bảng đó, nhưng MỖI phần tạm
    /// <c>sync</c> (<c>final:false</c>) của đọc dần — mỗi lượt ghé một <c>syncId</c> mới — vẫn thêm một dòng không bao giờ được <c>finalized</c>; shop chỉ chốt bằng lệnh này (không qua <c>sync</c> có <c>final</c>) sẽ không còn
    /// chỗ nào khác dọn các dòng đó, nên dọn ở đây để chúng không tích mãi qua các lượt đọc dần.</item>
    /// </list>
    /// </summary>
    public async Task<SellerShopDocDanChotOutcome> ChotDocDanSellerShopAsync(long shopId, SellerShopDocDanChotRequest r, CancellationToken ct)
    {
        const string sqlLock = "SELECT last_sync_at, last_sync_id, now() - ($2::float8 * interval '1 millisecond') FROM seller_shops WHERE shop_id = $1 FOR UPDATE;";
        const string sqlRunsCleanup = @"
DELETE FROM seller_shop_sync_runs WHERE shop_id = $1 AND sync_id <> $2 AND started_at < now() - interval '2 days';";
        const string sqlGone = @"
UPDATE seller_shop_products SET gone_at = now()
WHERE shop_id = $1 AND item_id = ANY($2) AND gone_at IS NULL AND status = ANY($3) AND synced_at < $4;";
        const string sqlShop = @"
UPDATE seller_shops SET last_sync_at = $2, last_sync_id = $3, last_complete_statuses = $4, updated_at = now() WHERE shop_id = $1;";
        var trangThai = r.CompleteStatuses!.Distinct(StringComparer.Ordinal).ToArray();
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        DateTimeOffset? lastSyncAt;
        string? lastSyncId;
        DateTimeOffset asOf;
        await using (var cmd = new NpgsqlCommand(sqlLock, conn, tx))
        {
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.AddWithValue(r.AsOfAgeMs!.Value);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct))
            {
                return new SellerShopDocDanChotOutcome(SellerShopDocDanChotKind.ShopUnknown, null, null);
            }

            lastSyncAt = rd.IsDBNull(0) ? null : rd.GetFieldValue<DateTimeOffset>(0);
            lastSyncId = rd.IsDBNull(1) ? null : rd.GetString(1);
            asOf = rd.GetFieldValue<DateTimeOffset>(2);
        }

        if (string.Equals(lastSyncId, r.SyncId, StringComparison.Ordinal))
        {
            var daChot = await CountActiveAsync(conn, tx, shopId, ct);
            await tx.CommitAsync(ct);
            return new SellerShopDocDanChotOutcome(SellerShopDocDanChotKind.Ok, new SellerShopDocDanChotResponse(r.SyncId!, true, 0, daChot), null);
        }

        if (lastSyncAt is { } moc && LaHubMoiHon(moc, asOf))
        {
            return new SellerShopDocDanChotOutcome(SellerShopDocDanChotKind.HubNewer, null, moc);
        }

        var gone = 0;
        var ids = r.GoneIds!.Distinct().ToArray();
        if (ids.Length > 0)
        {
            await using var cmd = new NpgsqlCommand(sqlGone, conn, tx);
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.Add(Arr(NpgsqlDbType.Bigint, ids));
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, trangThai));
            cmd.Parameters.Add(ParamTs(asOf));
            gone = await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var cmd = new NpgsqlCommand(sqlShop, conn, tx))
        {
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.Add(ParamTs(asOf));
            cmd.Parameters.AddWithValue(r.SyncId!);
            cmd.Parameters.Add(JsonbOf(trangThai));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var cmd = new NpgsqlCommand(sqlRunsCleanup, conn, tx))
        {
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.AddWithValue(r.SyncId!);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var counts = await CountActiveAsync(conn, tx, shopId, ct);
        await tx.CommitAsync(ct);
        return new SellerShopDocDanChotOutcome(SellerShopDocDanChotKind.Ok, new SellerShopDocDanChotResponse(r.SyncId!, true, gone, counts), null);
    }

    private static async Task<Dictionary<string, long>> CountActiveAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, long shopId,
        CancellationToken ct)
    {
        const string sql = @"
SELECT status, count(*) FROM seller_shop_products WHERE shop_id = $1 AND gone_at IS NULL GROUP BY status ORDER BY status;";
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(shopId);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct)) counts[rd.GetString(0)] = rd.GetInt64(1);
        return counts;
    }

    // ── Đọc: các shop đã đồng bộ (kể cả shop mới gửi phần mà chưa chốt lượt nào: LastSyncAt null) ──
    public async Task<List<SellerShopInfo>> GetSellerShopsAsync(CancellationToken ct)
    {
        const string sql = @"
SELECT s.shop_id, s.shop_name, s.shop_user_id, s.last_sync_at, s.last_complete_statuses::text,
  COALESCE((SELECT jsonb_object_agg(c.status, c.n)::text FROM
     (SELECT status, count(*) AS n FROM seller_shop_products p WHERE p.shop_id = s.shop_id AND p.gone_at IS NULL GROUP BY status) c), '{}'),
  (SELECT count(*) FROM seller_shop_products p WHERE p.shop_id = s.shop_id AND p.gone_at IS NOT NULL),
  (SELECT count(*) FROM (SELECT 1 FROM seller_shop_products p
     WHERE p.shop_id = s.shop_id AND p.gone_at IS NULL AND NULLIF(btrim(p.parent_sku), '') IS NOT NULL
       AND p.violation_type IS DISTINCT FROM '" + SellerShopViolationTypes.Deleted + @"'
     GROUP BY upper(btrim(p.parent_sku)) HAVING count(*) > 1) d),
  s.orders_shop_id
FROM seller_shops s ORDER BY s.shop_id;";
        var list = new List<SellerShopInfo>();
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            var statuses = rd.IsDBNull(4) ? null : JsonSerializer.Deserialize<List<string>>(rd.GetString(4));
            var counts = JsonSerializer.Deserialize<Dictionary<string, long>>(rd.GetString(5)) ?? [];
            list.Add(new SellerShopInfo(rd.GetInt64(0), rd.IsDBNull(1) ? null : rd.GetString(1), rd.IsDBNull(2) ? null : rd.GetInt64(2),
                rd.IsDBNull(3) ? null : rd.GetFieldValue<DateTimeOffset>(3), statuses, counts, rd.GetInt64(6), rd.GetInt64(7),
                rd.IsDBNull(8) ? null : rd.GetInt64(8)));
        }
        return list;
    }

    /// <summary>Lần chốt gần nhất của shop; null = shop chưa có / chưa chốt lượt nào.</summary>
    private static async Task<DateTimeOffset?> LastSyncAtAsync(NpgsqlConnection conn, long shopId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT last_sync_at FROM seller_shops WHERE shop_id = $1;", conn);
        cmd.Parameters.AddWithValue(shopId);
        return await cmd.ExecuteScalarAsync(ct) is DateTime dt ? Utc(dt) : null;
    }

    private const string SellerShopProductCols =
        "item_id, name, parent_sku, status, price_min, price_max, stock, cover_image, variations::text, synced_at, gone_at, " +
        "shopee_created_at, shopee_modified_at, first_seen_at, violation_type, violation_kind, violation_reason, violation_deadline";

    private static SellerShopProduct ReadSellerShopProduct(NpgsqlDataReader rd)
    {
        JsonElement? variations = null;
        if (!rd.IsDBNull(8))
        {
            using var doc = JsonDocument.Parse(rd.GetString(8));
            variations = doc.RootElement.Clone();
        }
        return new SellerShopProduct(rd.GetInt64(0), rd.IsDBNull(1) ? null : rd.GetString(1), rd.IsDBNull(2) ? null : rd.GetString(2),
            rd.GetString(3), rd.IsDBNull(4) ? null : rd.GetInt64(4), rd.IsDBNull(5) ? null : rd.GetInt64(5),
            rd.IsDBNull(6) ? null : rd.GetInt64(6), rd.IsDBNull(7) ? null : rd.GetString(7), variations,
            rd.GetFieldValue<DateTimeOffset>(9), rd.IsDBNull(10) ? null : rd.GetFieldValue<DateTimeOffset>(10),
            rd.IsDBNull(11) ? null : rd.GetFieldValue<DateTimeOffset>(11), rd.IsDBNull(12) ? null : rd.GetFieldValue<DateTimeOffset>(12),
            rd.IsDBNull(13) ? null : rd.GetFieldValue<DateTimeOffset>(13),
            rd.IsDBNull(14) ? null : rd.GetString(14), rd.IsDBNull(15) ? null : rd.GetString(15), rd.IsDBNull(16) ? null : rd.GetString(16),
            rd.IsDBNull(17) ? null : rd.GetFieldValue<DateTimeOffset>(17));
    }

    // ── Đọc: một trang SP của shop, xếp itemId tăng. status rỗng = mọi trạng thái; includeGone=false = chỉ SP còn. ──
    public async Task<SellerShopProductsPage> GetSellerShopProductsAsync(long shopId, string status, bool includeGone, long afterItemId,
        int limit, CancellationToken ct)
    {
        var sql = $@"
SELECT {SellerShopProductCols} FROM seller_shop_products
WHERE shop_id = $1 AND ($2 = '' OR status = $2) AND ($3 OR gone_at IS NULL) AND item_id > $4
ORDER BY item_id LIMIT $5;";
        var items = new List<SellerShopProduct>();
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(shopId);
        cmd.Parameters.AddWithValue(status);
        cmd.Parameters.AddWithValue(includeGone);
        cmd.Parameters.AddWithValue(afterItemId);
        cmd.Parameters.AddWithValue(limit + 1);   // dư một dòng: biết còn trang sau không
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct)) items.Add(ReadSellerShopProduct(rd));
        long? next = null;
        if (items.Count > limit)
        {
            items.RemoveAt(items.Count - 1);
            next = items[^1].ItemId;
        }
        return new SellerShopProductsPage(items, next);
    }

    // ── Đọc: MỌI SP (mọi trạng thái, KỂ CẢ đã mất) có parent_sku khớp — đường chống trùng của app Upload. So upper(btrim) hai bên
    //    (không phân biệt hoa thường, dùng index ix_ssp_shop_sku); Hub lưu SKU nguyên văn. SP đã mất vẫn trả: có thể chỉ đang ở tab
    //    chưa quét (Vi phạm / Đã ẩn) — bỏ đi thì app xuất lại = đăng trùng. skus đã trim + khử trùng. ──
    public async Task<SellerShopBySkuResponse> GetSellerShopBySkuAsync(long shopId, IReadOnlyList<string> skus, CancellationToken ct)
    {
        var sql = $@"
SELECT {SellerShopProductCols} FROM seller_shop_products
WHERE shop_id = $1 AND upper(btrim(parent_sku)) = ANY($2) ORDER BY item_id;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        var last = await LastSyncAtAsync(conn, shopId, ct);
        var items = new List<SellerShopProduct>();
        if (skus.Count > 0)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue(shopId);
            cmd.Parameters.Add(Arr(NpgsqlDbType.Text, skus.Select(x => x.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray()));
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) items.Add(ReadSellerShopProduct(rd));
        }
        return new SellerShopBySkuResponse(last is not null, last, items);
    }

    // ── GĐ15: ghép shop bán ↔ shop check đơn + dữ liệu cho "bán gần nhất" ──

    /// <summary>Ghi <c>orders_shop_id</c> (null = bỏ ghép) cho shop bán. false = shop bán chưa từng đồng bộ (không có dòng). Việc kiểm
    /// <paramref name="ordersShopId"/> có trong bảng <c>shops</c> (SQLite) là của caller — hai CSDL khác nhau.</summary>
    public async Task<bool> SetSellerShopOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct)
    {
        const string sql = "UPDATE seller_shops SET orders_shop_id = $2, updated_at = now() WHERE shop_id = $1;";
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(shopId);
        cmd.Parameters.Add(Param(ordersShopId));
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <summary>Shop bán đã có chưa + shop check đơn đang ghép (null = chưa ghép).</summary>
    public async Task<(bool Exists, long? OrdersShopId)> GetSellerShopOrdersShopAsync(long shopId, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT orders_shop_id FROM seller_shops WHERE shop_id = $1;", conn);
        cmd.Parameters.AddWithValue(shopId);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        if (!await rd.ReadAsync(ct)) return (false, null);
        return (true, rd.IsDBNull(0) ? null : rd.GetInt64(0));
    }

    /// <summary>MỌI SP của shop (mọi trạng thái, kể cả đã mất — đánh dấu <see cref="SellerShopSaleCandidate.Gone"/>) — đủ để khớp SKU với đơn
    /// (<see cref="SellerShopSalesCalc"/>): SP chưa mất nhận số liệu bán, SP đã mất chỉ góp vào tỉ lệ khớp.</summary>
    public async Task<List<SellerShopSaleCandidate>> GetSellerShopSaleCandidatesAsync(long shopId, CancellationToken ct)
    {
        // R7 (GĐ15 đợt 2): SP đã GỠ CỨNG sau khi xoá (outcome 'deleted' của yêu cầu xoá) vẫn góp SKU / tên vào tỉ lệ khớp như SP đã mất — không thì mỗi lần xoá
        // làm tụt tỉ lệ khớp của shop và dần chặn luôn việc xoá tiếp. Chỉ lấy id không còn dòng thật (SP đồng bộ lại thì dòng thật thắng).
        const string sql = @"
SELECT item_id, name, parent_sku, gone_at IS NOT NULL FROM seller_shop_products WHERE shop_id = $1
UNION ALL
SELECT DISTINCT i.item_id, i.name, i.sku, true
FROM seller_shop_delete_request_items i JOIN seller_shop_delete_requests r ON r.id = i.request_id
WHERE r.shop_id = $1 AND i.outcome = 'deleted'
  AND NOT EXISTS (SELECT 1 FROM seller_shop_products p WHERE p.shop_id = r.shop_id AND p.item_id = i.item_id)
ORDER BY 1;";
        var list = new List<SellerShopSaleCandidate>();
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(shopId);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
            list.Add(new SellerShopSaleCandidate(rd.GetInt64(0), rd.IsDBNull(1) ? null : rd.GetString(1), rd.IsDBNull(2) ? null : rd.GetString(2),
                rd.GetBoolean(3)));
        return list;
    }

    /// <summary>Các shop bán KHÁC <paramref name="exceptShopId"/> cũng đang ghép với shop check đơn <paramref name="ordersShopId"/>.</summary>
    public async Task<List<SellerShopRef>> GetOtherSellerShopsLinkedAsync(long ordersShopId, long exceptShopId, CancellationToken ct)
    {
        const string sql = "SELECT shop_id, shop_name FROM seller_shops WHERE orders_shop_id = $1 AND shop_id <> $2 ORDER BY shop_id;";
        var list = new List<SellerShopRef>();
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(ordersShopId);
        cmd.Parameters.AddWithValue(exceptShopId);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct)) list.Add(new SellerShopRef(rd.GetInt64(0), rd.IsDBNull(1) ? null : rd.GetString(1)));
        return list;
    }

    /// <summary>
    /// Xoá cứng kho SP của một shop bán (<c>seller_shops</c> và toàn bộ bảng con trên Postgres) trong 1 transaction:
    /// khoá dòng shop <c>FOR UPDATE</c>, xoá <c>seller_shop_delete_requests</c> (cascade items),
    /// <c>seller_shop_sync_runs</c>, <c>seller_shop_products</c>, rồi <c>seller_shops</c>. Trả <c>false</c> nếu không có shop.
    /// </summary>
    public async Task<bool> DeleteSellerShopByIdAsync(long shopId, CancellationToken ct)
    {
        if (shopId <= 0) return false;
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var lockCmd = new NpgsqlCommand("SELECT shop_id FROM seller_shops WHERE shop_id = $1 FOR UPDATE;", conn, tx))
        {
            lockCmd.Parameters.AddWithValue(shopId);
            if (await lockCmd.ExecuteScalarAsync(ct) is null)
            {
                await tx.CommitAsync(ct);
                return false;
            }
        }

        foreach (var sql in new[]
        {
            "DELETE FROM seller_shop_delete_requests WHERE shop_id = $1;",
            "DELETE FROM seller_shop_sync_runs WHERE shop_id = $1;",
            "DELETE FROM seller_shop_products WHERE shop_id = $1;",
            "DELETE FROM seller_shops WHERE shop_id = $1;",
        })
        {
            await using var del = new NpgsqlCommand(sql, conn, tx);
            del.Parameters.AddWithValue(shopId);
            await del.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return true;
    }

    private static string? Cut(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Length > SellerShopLimits.MaxTextLength ? s[..SellerShopLimits.MaxTextLength] : s;

    private static NpgsqlParameter Arr<T>(NpgsqlDbType type, T[] values) =>
        new() { NpgsqlDbType = NpgsqlDbType.Array | type, Value = values };
}
