using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Api;

/// <summary>
/// API "SP trên Shopee" của từng shop (GĐ10, <see cref="HubRoutes.SellerShops"/>) — extension shopee-seller-sync ghi, app Upload đọc.
/// Policy "Client" (X-Api-Token). Postgres chưa sẵn sàng → 503 <c>pg-not-ready</c>, lỗi phía Postgres → 503 <c>pg-unavailable</c>
/// (<see cref="ProductApiEndpoints.WithPgHarvest"/>). Ghi / đọc ở <see cref="ProductDb"/> (ProductDb.SellerShops.cs).
/// </summary>
public static class SellerShopEndpoints
{
    public static void MapSellerShopApi(this WebApplication app)
    {
        var api = app.MapGroup(HubRoutes.SellerShops).RequireAuthorization("Client");

        // ── Đọc: các shop đã đồng bộ ──
        api.MapGet("", (IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb => Results.Json(new SellerShopListResponse(await pdb.GetSellerShopsAsync(ct)))));

        // ── Ghi: một phần ảnh chụp của lượt đồng bộ. Lỗi body → 400 cả phần (không ghi gì); phần cuối thiếu phần trước → 409. ──
        // Body tối đa 10.000 SP × ~2 KB ≈ 20 MB — nằm trong trần Kestrel 256 MB (Program.cs).
        api.MapPost("{shopId}/sync", (string shopId, SellerShopSyncRequest? r, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (ProductDb.ValidateSellerShopSync(r) is { } bad)
                    return Results.BadRequest(new { error = bad.Error, index = bad.Index, reason = bad.Reason });   // gồm observed-age (đọc dần: tuổi mốc đọc sai)
                var outcome = await pdb.SyncSellerShopAsync(id, r!, ct);
                if (outcome.Incomplete is { } missing)
                    return Results.Json(new { error = "sync-incomplete", missingParts = missing }, statusCode: StatusCodes.Status409Conflict);
                return Results.Json(outcome.Response);
            }));

        // ── Chốt RIÊNG của "đọc dần" (app check đơn): đánh mất theo DANH SÁCH id đích danh + last_sync_at = asOf (KHÔNG dùng final của sync). Lỗi body → 400; shop chưa có dòng → 404 shop-unknown
        //    (body có mã `error` — app phân biệt với 404 "route lạ" của Hub CHƯA deploy lệnh này); Hub đã có lượt MỚI HƠN asOf → 409 hub-newer kèm lastSyncAt, không ghi gì. ──
        api.MapPost("{shopId}/doc-dan-chot", (string shopId, SellerShopDocDanChotRequest? r, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (ProductDb.ValidateSellerShopDocDanChot(r) is { } bad) return Results.BadRequest(new { error = bad.Error });
                var outcome = await pdb.ChotDocDanSellerShopAsync(id, r!, ct);
                return outcome.Kind switch
                {
                    ProductDb.SellerShopDocDanChotKind.ShopUnknown => Results.Json(new { error = SellerShopDocDanChotErrors.ShopUnknown }, statusCode: StatusCodes.Status404NotFound),
                    ProductDb.SellerShopDocDanChotKind.HubNewer => Results.Json(new { error = SellerShopDocDanChotErrors.HubNewer, lastSyncAt = outcome.LastSyncAt }, statusCode: StatusCodes.Status409Conflict),
                    _ => Results.Json(outcome.Response),
                };
            }));

        // ── Đọc: một trang SP của shop (xếp itemId tăng, limit kẹp [1..MaxProductsPage]) ──
        api.MapGet("{shopId}/products", (string shopId, string? status, bool? includeGone, long? afterItemId, int? limit,
            IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                var s = status?.Trim() ?? "";
                if (s.Length > 0 && !SellerShopLimits.IsValidStatus(s)) return Results.BadRequest(new { error = "status" });
                var n = Math.Clamp(limit ?? SellerShopLimits.MaxProductsPage, 1, SellerShopLimits.MaxProductsPage);
                return Results.Json(await pdb.GetSellerShopProductsAsync(id, s, includeGone == true, Math.Max(0, afterItemId ?? 0), n, ct));
            }));

        // ── Đọc: SP của shop có SKU khớp, kể cả SP đã mất (chống trùng). Thiếu skus → 400; rỗng → 200 rỗng. ──
        api.MapPost("{shopId}/by-sku", (string shopId, SellerShopBySkuRequest? r, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (r?.Skus is null) return Results.BadRequest(new { error = "skus-required" });
                if (r.Skus.Count > SellerShopLimits.MaxSkusPerCall)
                    return Results.BadRequest(new { error = "too-many-skus", max = SellerShopLimits.MaxSkusPerCall });
                var skus = r.Skus.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return Results.Json(await pdb.GetSellerShopBySkuAsync(id, skus, ct));
            }));

        // ── GĐ15 "Shopee Product Man" ──
        // Danh sách shop bên app check đơn (bảng shops SQLite) để user ghép. Chỉ id / tên / username — KHÔNG mật khẩu / cookie / proxy.
        // Không cần Postgres. Route riêng thay vì /api/shops (legacy, đang soak để gỡ).
        api.MapGet("orders-shops", (HubDatabase db) =>
        {
            // Số SP đang đăng / hạn mức do app check đơn báo (bảng shops, 3 cột nullable) — client cũ bỏ qua 3 trường thừa.
            var soSp = db.ListShopProductCounts();
            var ghe = db.ListShopVisits();   // lần ghé gần nhất của app check đơn → Product Man biết shop có đang trong vòng (SellerShopOrdersShop.DangTrongVong)
            return Results.Json(new SellerShopOrdersShopListResponse(
                db.ListShops().Select(x =>
                {
                    soSp.TryGetValue(x.Id, out var n);
                    DateTimeOffset? luc = ghe.TryGetValue(x.Id, out var g) ? g : null;
                    return new SellerShopOrdersShop(x.Id, x.Name, x.Username, n?.ProductCount, n?.ProductLimit, n?.ReadAt, luc);
                }).ToList()));
        });

        // Check Đơn báo các shop đã mất khỏi tài khoản → soft-remove khỏi danh bạ shops (KHÔNG xoá orders hay slips).
        api.MapPost("orders-shops/prune", (SellerShopPruneRequest? r, HubDatabase db) =>
        {
            if (r?.Shops is null) return Results.BadRequest(new { error = "shops-required" });
            if (r.Shops.Count > 200) return Results.BadRequest(new { error = "too-many-shops", max = 200 });

            var logins = r.Shops
                .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.ShopLogin))
                .Select(x => x.ShopLogin.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var deleted = 0;
            foreach (var login in logins)
            {
                var (_, newlyRemoved, _) = db.RemoveShopFromDirectoryByUsername(login, r.AccountLogin);
                if (newlyRemoved) deleted++;
            }
            return Results.Json(new SellerShopPruneResponse(deleted));
        });

        // Xoá cứng kho SP của một shop bán trên Postgres (Product Man gọi khi shop biến mất khỏi list shop).
        api.MapDelete("{shopId}", (string shopId, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                var deleted = await pdb.DeleteSellerShopByIdAsync(id, ct);
                return Results.Json(new SellerShopDeleteShopResponse(id, deleted));
            }));

        // Ghép / bỏ ghép shop bán ↔ shop check đơn. ordersShopId phải có trong shops (Hub tự kiểm: hai CSDL khác nhau, không có khoá ngoại).
        api.MapPut("{shopId}/orders-shop", (string shopId, SellerShopOrdersShopRequest? r, HubDatabase db, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (r is null) return Results.BadRequest(new { error = "body-required" });
                if (r.OrdersShopId is { } os && (os <= 0 || !db.ShopExists(os)))
                    return Results.BadRequest(new { error = "orders-shop-not-found" });
                if (!await pdb.SetSellerShopOrdersShopAsync(id, r.OrdersShopId, ct))
                    return Results.Json(new { error = "shop-not-found" }, statusCode: StatusCodes.Status404NotFound);
                return Results.Json(new SellerShopOrdersShopResponse(id, r.OrdersShopId));
            }));

        // "Bán gần nhất" + số đơn của từng SP chưa mất. Chưa ghép (hoặc shop check đơn đã bị xoá khỏi Hub) → 409 orders-shop-not-linked.
        // days (tuỳ chọn, 1..MaxSalesWindowDays): cửa sổ N ngày để tính khoảng trống đơn dài nhất + tỉ lệ khớp đơn ↔ SP; sai → 400 days.
        api.MapGet("{shopId}/sales", (string shopId, string? days, HubDatabase db, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                int? soNgay = null;
                if (days is not null)
                {
                    if (!int.TryParse(days.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
                        || n is < 1 or > SellerShopLimits.MaxSalesWindowDays)
                        return Results.BadRequest(new { error = "days", max = SellerShopLimits.MaxSalesWindowDays });
                    soNgay = n;
                }
                var (exists, ordersShop) = await pdb.GetSellerShopOrdersShopAsync(id, ct);
                if (!exists) return Results.Json(new { error = "shop-not-found" }, statusCode: StatusCodes.Status404NotFound);
                if (ordersShop is not { } os || !db.ShopExists(os))
                    return Results.Json(new { error = "orders-shop-not-linked" }, statusCode: StatusCodes.Status409Conflict);
                var candidates = await pdb.GetSellerShopSaleCandidatesAsync(id, ct);
                var khac = await pdb.GetOtherSellerShopsLinkedAsync(os, id, ct);
                return Results.Json(SellerShopSalesCalc.Tinh(os, db.DocDonDeTinhBan(os, ct), candidates, DateTimeOffset.UtcNow, soNgay)
                    with { OrdersShopUsername = db.ShopUsername(os), OtherLinkedShops = khac });
            }));

        // ── GĐ15 đợt 2: yêu cầu xoá SP đang hoạt động ──
        // Tạo: Hub LỌC LẠI bằng luật SellerShopDeleteRules (số liệu bán tính ngay lúc này với Days của yêu cầu), chỉ lưu SP còn đủ điều kiện, VÀ tự chặn khi dữ liệu đơn xấu
        // (SellerShopDataWarnings, R1: 409 sales-data-warning; mọi cảnh báo đều chặn, không có ngoại lệ). Mỗi shop một yêu cầu pending: tạo mới thì pending cũ thành cancelled.
        api.MapPost("{shopId}/delete-requests", (string shopId, SellerShopDeleteCreateRequest? r, HubDatabase db, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (r is null) return Results.BadRequest(new { error = "body-required" });
                // Đợt 2b: mode null / thiếu = unsold (app cũ, giữ MỌI chốt đợt 2); mode lạ → 400.
                var mode = r.Mode ?? SellerShopDeleteModes.Unsold;
                if (mode is not (SellerShopDeleteModes.Unsold or SellerShopDeleteModes.Manual)) return Results.BadRequest(new { error = "mode" });
                var thuCong = mode == SellerShopDeleteModes.Manual;
                // Opt-in tự xoá (migration 18): chỉ khi client MỚI gửi `autoDelete:true` VÀ có số xác nhận > 0. Gộp (merge) KHÔNG kế thừa cờ của yêu cầu cũ — chỉ giữ true nếu client gộp cũng gửi true.
                var tuXoa = r.AutoDelete == true && r.ConfirmedCount is > 0;
                if (r.ItemIds is not { Count: > 0 } ids) return Results.BadRequest(new { error = "items-required" });
                if (ids.Count > SellerShopLimits.MaxDeleteItems)
                    return Results.BadRequest(new { error = "too-many-items", max = SellerShopLimits.MaxDeleteItems });
                if (!thuCong && r.Days is < 1 or > SellerShopLimits.MaxSalesWindowDays)
                    return Results.BadRequest(new { error = "days", max = SellerShopLimits.MaxSalesWindowDays });
                if (ids.Any(i => i <= 0)) return Results.BadRequest(new { error = "item-id" });
                if (ids.Distinct().Count() != ids.Count) return Results.BadRequest(new { error = "duplicate-items" });
                // GỘP (mergeWithPending): `ids` là phần MỚI; gộp với SP CÒN LẠI (chưa có kết quả) của yêu cầu pending đang chờ. Không có yêu cầu pending thì tạo bình thường (người dùng gõ tổng sẽ lệch ⇒ 400 bên dưới).
                IReadOnlyList<long> tatCa = ids;
                ProductDb.SellerShopDeleteMergeFrom? gop = null;
                if (r.MergeWithPending && await pdb.GetSellerShopDeletePendingAsync(id, ct) is { } dangCho)
                {
                    if (dangCho.Info.Mode != mode) return Results.Json(new { error = "merge-mode-mismatch", mode = dangCho.Info.Mode }, statusCode: StatusCodes.Status409Conflict);
                    if (SellerShopDeleteConfirm.BiBenKhacGiu(dangCho.Info.ClaimedBy, dangCho.Info.ClaimUntil, null, DateTimeOffset.UtcNow))
                        return Results.Json(new { error = SellerShopDeleteErrors.Claimed, claimedBy = dangCho.Info.ClaimedBy, claimUntil = dangCho.Info.ClaimUntil }, statusCode: StatusCodes.Status409Conflict);
                    var conLai = dangCho.Items.Select(i => i.ItemId).ToList();
                    tatCa = SellerShopDeleteMerge.Gop(ids, conLai);
                    if (r.ConfirmedCount is null) return Results.BadRequest(new { error = "confirmed-count", expected = tatCa.Count });
                    gop = new ProductDb.SellerShopDeleteMergeFrom(dangCho.Info.RequestId, conLai);
                }
                if (tatCa.Count > SellerShopLimits.MaxDeleteItems)
                    return Results.BadRequest(new { error = "too-many-items", max = SellerShopLimits.MaxDeleteItems });
                // Số người dùng ĐÃ GÕ xác nhận trên Product Man (tuỳ chọn — app cũ không gửi ⇒ check đơn không tự xoá yêu cầu này): phải đúng bằng số SP của tập (gộp = tổng).
                if (r.ConfirmedCount is not null && !SellerShopDeleteConfirm.GoDung(r.ConfirmedCount, tatCa.Count))
                    return Results.BadRequest(new { error = "confirmed-count", expected = tatCa.Count });
                // T5: cửa sổ ngắn không chứng minh được dữ liệu đơn đủ dày (luật khoảng trống cố định 7 ngày) → không cho tạo yêu cầu xoá. Trước khi đụng tới sales.
                if (!thuCong && r.Days < SellerShopLimits.MinDeleteDays)
                    return Results.BadRequest(new { error = "days-too-short", min = SellerShopLimits.MinDeleteDays });
                var (exists, ordersShop) = await pdb.GetSellerShopOrdersShopAsync(id, ct);
                if (!exists) return Results.Json(new { error = "shop-not-found" }, statusCode: StatusCodes.Status404NotFound);
                var rows = await pdb.GetSellerShopDeleteProductsAsync(id, tatCa.ToList(), ct);
                if (ids.Where(i => !rows.ContainsKey(i)).Take(20).ToList() is { Count: > 0 } la)
                    return Results.BadRequest(new { error = "items-not-in-shop", itemIds = la });
                if (thuCong)
                {
                    // Đợt 2b — xoá thủ công: KHÔNG cần ghép shop, KHÔNG đọc sales, KHÔNG cảnh báo dữ liệu, KHÔNG kiểm Days (lưu 0). Vẫn lọc lại not-found / gone / not-live.
                    var duyet = SellerShopDeleteRules.LocThuCong(tatCa, rows);
                    if (duyet.Eligible.Count == 0)
                        return Results.Json(new { error = "no-eligible-items", excluded = duyet.Excluded }, statusCode: StatusCodes.Status409Conflict);
                    var spThuCong = duyet.Eligible.Select(i => new SellerShopDeleteItem(i, rows[i].ParentSku, rows[i].Name)).ToList();
                    try
                    {
                        var yc = await pdb.CreateSellerShopDeleteRequestAsync(id, 0, spThuCong, duyet.Excluded.Count, null, SellerShopDeleteModes.Manual, ct, r.ConfirmedCount, gop, tuXoa);
                        return yc is null
                            ? Results.Json(new { error = "delete-request-conflict" }, statusCode: StatusCodes.Status409Conflict)
                            : Results.Json(yc);
                    }
                    catch (ProductDb.SellerShopDeleteClaimedException ex)
                    {
                        return Results.Json(new { error = SellerShopDeleteErrors.Claimed, claimedBy = ex.ClaimedBy, claimUntil = ex.Until }, statusCode: StatusCodes.Status409Conflict);
                    }
                }
                if (ordersShop is not { } os || !db.ShopExists(os))
                    return Results.Json(new { error = "orders-shop-not-linked" }, statusCode: StatusCodes.Status409Conflict);
                var (verdict, warnings) = await LocLaiAsync(id, os, tatCa, rows, r.Days, db, pdb, ct);
                if (warnings is { Count: > 0 })
                    return Results.Json(new { error = "sales-data-warning", warnings }, statusCode: StatusCodes.Status409Conflict);
                if (verdict.Eligible.Count == 0)
                    return Results.Json(new { error = "no-eligible-items", excluded = verdict.Excluded }, statusCode: StatusCodes.Status409Conflict);
                var items = verdict.Eligible.Select(i => new SellerShopDeleteItem(i, rows[i].ParentSku, rows[i].Name)).ToList();
                try
                {
                    var info = await pdb.CreateSellerShopDeleteRequestAsync(id, r.Days, items, verdict.Excluded.Count, os, SellerShopDeleteModes.Unsold, ct, r.ConfirmedCount, gop, tuXoa);
                    return info is null
                        ? Results.Json(new { error = "delete-request-conflict" }, statusCode: StatusCodes.Status409Conflict)
                        : Results.Json(info);
                }
                catch (ProductDb.SellerShopDeleteClaimedException ex)
                {
                    return Results.Json(new { error = SellerShopDeleteErrors.Claimed, claimedBy = ex.ClaimedBy, claimUntil = ex.Until }, statusCode: StatusCodes.Status409Conflict);
                }
            }));

        // Mọi yêu cầu xoá đang chờ VÀ bật autoDelete (có số xác nhận) của MỌI shop (Product Man tự xoá ở nhịp nền 5 phút). Yêu cầu cũ (autoDelete=false) KHÔNG có trong danh sách. Route cũ KHÔNG có ⇒ client nhận 404 và coi như Hub cũ.
        api.MapGet("pending-delete-requests", (IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb => Results.Json(new SellerShopPendingDeleteListResponse(await pdb.GetSellerShopPendingDeleteRequestsAsync(ct)))));

        // Yêu cầu mới nhất của shop (mọi trạng thái, kể cả unconfirmed) — app hiện khối trạng thái; extension kiểm requestId + status trước MỖI lô. RẺ: không lọc lại.
        api.MapGet("{shopId}/delete-requests/current", (string shopId, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                return await pdb.GetSellerShopDeleteCurrentAsync(id, ct) is { } info
                    ? Results.Json(info)
                    : Results.Json(new { error = "no-delete-request" }, statusCode: StatusCodes.Status404NotFound);
            }));

        // Yêu cầu unconfirmed gần nhất + id đã gửi lệnh xoá — extension "Xác nhận lại lần xoá trước" (đọc lại live + bản nháp, báo verified=true).
        api.MapGet("{shopId}/delete-requests/unconfirmed", (string shopId, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                return await pdb.GetSellerShopDeleteUnconfirmedAsync(id, ct) is { } u
                    ? Results.Json(u)
                    : Results.Json(new { error = "no-unconfirmed-delete-request" }, statusCode: StatusCodes.Status404NotFound);
            }));

        // Extension lấy yêu cầu pending: Hub lọc lại NGAY LÚC GỌI (SP vừa có đơn mới bị loại, kèm lý do). Items = SP còn đủ điều kiện.
        // Hạn 24 giờ chỉ còn cho yêu cầu KHÔNG bật autoDelete (client cũ); yêu cầu autoDelete giữ tới khi xong / huỷ. Body trả thêm `autoDelete`. R1b: ghép shop đổi so với lúc tạo → 409 orders-shop-changed. R1: dữ liệu đơn xấu → 409 sales-data-warning.
        // Cả hai 409 sau KHÔNG trả Items.
        api.MapGet("{shopId}/delete-requests/pending", (string shopId, HubDatabase db, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (await pdb.GetSellerShopDeletePendingAsync(id, ct) is not { } pending)
                    return Results.Json(new { error = "no-pending-delete-request" }, statusCode: StatusCodes.Status404NotFound);
                if (pending.Info.Mode == SellerShopDeleteModes.Manual)
                {
                    // Đợt 2b — thủ công: không ghép shop / sales / cảnh báo / Days / orders-shop-changed; chỉ lọc lại not-found / gone / not-live.
                    var idsTc = pending.Items.Select(i => i.ItemId).ToList();
                    var rowsTc = await pdb.GetSellerShopDeleteProductsAsync(id, idsTc, ct);
                    var duyetTc = SellerShopDeleteRules.LocThuCong(idsTc, rowsTc);
                    var conTc = duyetTc.Eligible.ToHashSet();
                    var itemsTc = pending.Items.Where(i => conTc.Contains(i.ItemId))
                        .Select(i => rowsTc.TryGetValue(i.ItemId, out var p) ? new SellerShopDeleteItem(i.ItemId, p.ParentSku ?? i.Sku, p.Name ?? i.Name) : i).ToList();
                    return Results.Json(new SellerShopDeletePending(pending.Info.RequestId, id, pending.Info.CreatedAt, pending.Info.Days, itemsTc, duyetTc.Excluded, SellerShopDeleteModes.Manual, pending.Info.ConfirmedCount, pending.Info.AutoDelete));
                }
                // T5: yêu cầu cũ (tạo trước khi có luật) mà Days < MinDeleteDays: không giao. 409 (không phải 404: extension báo rõ "yêu cầu không còn hợp lệ", không im lặng như chưa có yêu cầu).
                if (pending.Info.Days < SellerShopLimits.MinDeleteDays)
                    return Results.Json(new { error = "days-too-short", min = SellerShopLimits.MinDeleteDays, days = pending.Info.Days }, statusCode: StatusCodes.Status409Conflict);
                var (_, ordersShop) = await pdb.GetSellerShopOrdersShopAsync(id, ct);
                if (ordersShop is not { } os || !db.ShopExists(os))
                    return Results.Json(new { error = "orders-shop-not-linked" }, statusCode: StatusCodes.Status409Conflict);
                if (pending.OrdersShopId != os)
                    return Results.Json(new { error = "orders-shop-changed" }, statusCode: StatusCodes.Status409Conflict);
                var ids = pending.Items.Select(i => i.ItemId).ToList();
                var rows = await pdb.GetSellerShopDeleteProductsAsync(id, ids, ct);
                var (verdict, warnings) = await LocLaiAsync(id, os, ids, rows, pending.Info.Days, db, pdb, ct);
                if (warnings is { Count: > 0 })
                    return Results.Json(new { error = "sales-data-warning", warnings }, statusCode: StatusCodes.Status409Conflict);
                var con = verdict.Eligible.ToHashSet();
                // SKU / tên lấy từ dòng SP hiện tại, thiếu thì dùng bản chụp lúc tạo yêu cầu.
                var items = pending.Items.Where(i => con.Contains(i.ItemId))
                    .Select(i => rows.TryGetValue(i.ItemId, out var p) ? new SellerShopDeleteItem(i.ItemId, p.ParentSku ?? i.Sku, p.Name ?? i.Name) : i).ToList();
                return Results.Json(new SellerShopDeletePending(pending.Info.RequestId, id, pending.Info.CreatedAt, pending.Info.Days, items, verdict.Excluded, SellerShopDeleteModes.Unsold, pending.Info.ConfirmedCount, pending.Info.AutoDelete));
            }));

        // Extension báo kết quả. verified=true: xoá cứng các dòng SP đã xoá thật → done. verified=false (hoặc thiếu cờ): chỉ ghi attempted → unconfirmed, KHÔNG gỡ dòng nào.
        // Gửi lại vô hại. Id ngoài yêu cầu bị bỏ qua (đếm lại).
        api.MapPost("{shopId}/delete-requests/{requestId}/result", (string shopId, string requestId, SellerShopDeleteResultRequest? r, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (ShopId(requestId) is not { } rid) return Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound);
                if (r is null) return Results.BadRequest(new { error = "body-required" });
                IReadOnlyCollection<long> deleted = r.DeletedItemIds ?? [], notDeleted = r.NotDeletedItemIds ?? [], attempted = r.AttemptedItemIds ?? [];
                if (deleted.Count > SellerShopLimits.MaxDeleteItems || notDeleted.Count > SellerShopLimits.MaxDeleteItems || attempted.Count > SellerShopLimits.MaxDeleteItems)
                    return Results.BadRequest(new { error = "too-many-items", max = SellerShopLimits.MaxDeleteItems });
                if (deleted.Intersect(notDeleted).Any()) return Results.BadRequest(new { error = "ids-overlap" });
                var executor = CleanExecutor(r.Executor);
                try
                {
                    return await pdb.ApplySellerShopDeleteResultAsync(id, rid, deleted, notDeleted, attempted, r.Verified, r.Stopped, r.Message, ct, executor) is { } res
                        ? Results.Json(res)
                        : Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound);
                }
                catch (ProductDb.SellerShopDeleteClaimedException ex)
                {
                    // Bên KHÁC đang giữ chỗ (check đơn / extension) và lease còn hạn: không ghi gì. Bên giữ chỗ báo xong thì yêu cầu hết pending.
                    return Results.Json(new { error = SellerShopDeleteErrors.Claimed, claimedBy = ex.ClaimedBy, claimUntil = ex.Until }, statusCode: StatusCodes.Status409Conflict);
                }
            }));

        // Check đơn báo kết quả TỪNG LÔ khi xoá dần qua nhiều lượt ghé (yêu cầu vẫn pending; Hub tự chốt done / unconfirmed khi mọi SP đã có kết quả). 409 delete-request-claimed nếu bên khác đang giữ chỗ,
        // 409 delete-request-not-pending nếu yêu cầu không còn pending (đã huỷ / hết hạn / đã chốt). Gửi lại vô hại (không đè kết quả cuối). 400 ids-overlap / too-many-items / body-required.
        api.MapPost("{shopId}/delete-requests/{requestId}/progress", (string shopId, string requestId, SellerShopDeleteProgressRequest? r, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (ShopId(requestId) is not { } rid) return Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound);
                if (r is null) return Results.BadRequest(new { error = "body-required" });
                IReadOnlyCollection<long> deleted = r.DeletedItemIds ?? [], notDeleted = r.NotDeletedItemIds ?? [], attempted = r.AttemptedItemIds ?? [];
                if (deleted.Count > SellerShopLimits.MaxDeleteItems || notDeleted.Count > SellerShopLimits.MaxDeleteItems || attempted.Count > SellerShopLimits.MaxDeleteItems)
                    return Results.BadRequest(new { error = "too-many-items", max = SellerShopLimits.MaxDeleteItems });
                if (deleted.Intersect(notDeleted).Any()) return Results.BadRequest(new { error = "ids-overlap" });
                try
                {
                    var (outcome, res) = await pdb.ApplySellerShopDeleteProgressAsync(id, rid, deleted, notDeleted, attempted, CleanExecutor(r.Executor), ct);
                    return outcome switch
                    {
                        ProductDb.SellerShopDeleteProgressOutcome.Applied => Results.Json(res),
                        ProductDb.SellerShopDeleteProgressOutcome.NotPending => Results.Json(new { error = "delete-request-not-pending" }, statusCode: StatusCodes.Status409Conflict),
                        _ => Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound),
                    };
                }
                catch (ProductDb.SellerShopDeleteClaimedException ex)
                {
                    return Results.Json(new { error = SellerShopDeleteErrors.Claimed, claimedBy = ex.ClaimedBy, claimUntil = ex.Until }, statusCode: StatusCodes.Status409Conflict);
                }
            }));

        // Nhận (giữ chỗ) yêu cầu pending trước khi xoá — check đơn và extension seller-sync CÙNG gọi để không xoá song song. Status vẫn pending; cùng executor gọi lại = gia hạn lease.
        // 400 executor / body-required; 404 delete-request-not-found; 409 delete-request-not-pending (đã xong / huỷ / quá hạn) hoặc delete-request-claimed (bên khác giữ, kèm claimedBy / claimUntil).
        api.MapPost("{shopId}/delete-requests/{requestId}/claim", (string shopId, string requestId, SellerShopDeleteClaimRequest? r, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (ShopId(requestId) is not { } rid) return Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound);
                if (r is null) return Results.BadRequest(new { error = "body-required" });
                if (CleanExecutor(r.Executor) is not { } executor) return Results.BadRequest(new { error = "executor" });
                var (outcome, info) = await pdb.ClaimSellerShopDeleteRequestAsync(id, rid, executor, r.LeaseMinutes, ct);
                return outcome switch
                {
                    ProductDb.SellerShopDeleteClaimOutcome.Claimed => Results.Json(new SellerShopDeleteClaimResponse(info!.ClaimedBy!, info.ClaimUntil!.Value)),
                    ProductDb.SellerShopDeleteClaimOutcome.NotPending => Results.Json(new { error = "delete-request-not-pending", status = info!.Status }, statusCode: StatusCodes.Status409Conflict),
                    ProductDb.SellerShopDeleteClaimOutcome.HeldByOther => Results.Json(new { error = SellerShopDeleteErrors.Claimed, claimedBy = info!.ClaimedBy, claimUntil = info.ClaimUntil }, statusCode: StatusCodes.Status409Conflict),
                    _ => Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound),
                };
            }));

        // Nhả giữ chỗ của CHÍNH executor (query ?executor=): check đơn bỏ giữa chừng trước khi gửi lệnh xoá nào. 200 {released}; 400 executor.
        api.MapDelete("{shopId}/delete-requests/{requestId}/claim", (string shopId, string requestId, string? executor, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (ShopId(requestId) is not { } rid) return Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound);
                if (CleanExecutor(executor) is not { } ex) return Results.BadRequest(new { error = "executor" });
                return Results.Json(new { released = await pdb.ReleaseSellerShopDeleteClaimAsync(id, rid, ex, ct) });
            }));

        // Huỷ yêu cầu pending (app bấm "Huỷ yêu cầu").
        api.MapDelete("{shopId}/delete-requests/{requestId}", (string shopId, string requestId, IServiceProvider sp, CancellationToken ct) =>
            ProductApiEndpoints.WithPgHarvest(sp, async pdb =>
            {
                if (ShopId(shopId) is not { } id) return Results.BadRequest(new { error = "shop-id" });
                if (ShopId(requestId) is not { } rid) return Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound);
                var (outcome, info) = await pdb.CancelSellerShopDeleteRequestAsync(id, rid, ct);
                return outcome switch
                {
                    SellerShopDeleteCancelOutcome.Cancelled => Results.Json(info),
                    SellerShopDeleteCancelOutcome.NotPending => Results.Json(new { error = "delete-request-not-pending", status = info!.Status }, statusCode: StatusCodes.Status409Conflict),
                    _ => Results.Json(new { error = "delete-request-not-found" }, statusCode: StatusCodes.Status404NotFound),
                };
            }));
    }

    /// <summary>Tính lại số liệu bán của shop (CÙNG đường với <c>GET sales</c>: đơn của shop check đơn đã ghép + SP của shop bán, bây giờ, cửa sổ <paramref name="days"/>) rồi
    /// áp luật <see cref="SellerShopDeleteRules"/> cho <paramref name="itemIds"/>, kèm MỌI cảnh báo dữ liệu (<see cref="SellerShopDataWarnings.Tinh"/>) — caller quyết chặn hay không.</summary>
    private static async Task<(SellerShopDeleteVerdict Verdict, List<SellerShopDeleteWarning> Warnings)> LocLaiAsync(long shopId, long ordersShop,
        IReadOnlyList<long> itemIds, IReadOnlyDictionary<long, SellerShopDeleteProduct> rows, int days, HubDatabase db, ProductDb pdb, CancellationToken ct)
    {
        var candidates = await pdb.GetSellerShopSaleCandidatesAsync(shopId, ct);
        var khac = await pdb.GetOtherSellerShopsLinkedAsync(ordersShop, shopId, ct);
        var now = DateTimeOffset.UtcNow;
        var sales = SellerShopSalesCalc.Tinh(ordersShop, db.DocDonDeTinhBan(ordersShop, ct), candidates, now, days)
            with { OrdersShopUsername = db.ShopUsername(ordersShop), OtherLinkedShops = khac };
        var ban = new Dictionary<long, SellerShopSaleItem>();
        foreach (var i in sales.Items) ban.TryAdd(i.ItemId, i);
        return (SellerShopDeleteRules.Loc(itemIds, rows, ban, days, now), SellerShopDataWarnings.Tinh(sales, days, now));
    }

    /// <summary>Tên bên thực thi sạch: trim, 1..<see cref="SellerShopLimits.MaxExecutorLength"/> ký tự không điều khiển; rỗng / quá dài / có ký tự lạ → null.</summary>
    internal static string? CleanExecutor(string? s)
    {
        var t = s?.Trim();
        return string.IsNullOrEmpty(t) || t.Length > SellerShopLimits.MaxExecutorLength || t.Any(char.IsControl) ? null : t;
    }

    /// <summary>shopId trên đường dẫn: số nguyên dương thuần chữ số; khác đi → null (400).</summary>
    internal static long? ShopId(string? s) =>
        long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? v : null;
}
