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
                    return Results.BadRequest(new { error = bad.Error, index = bad.Index, reason = bad.Reason });
                var outcome = await pdb.SyncSellerShopAsync(id, r!, ct);
                if (outcome.Incomplete is { } missing)
                    return Results.Json(new { error = "sync-incomplete", missingParts = missing }, statusCode: StatusCodes.Status409Conflict);
                return Results.Json(outcome.Response);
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
            Results.Json(new SellerShopOrdersShopListResponse(
                db.ListShops().Select(x => new SellerShopOrdersShop(x.Id, x.Name, x.Username)).ToList())));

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
    }

    /// <summary>shopId trên đường dẫn: số nguyên dương thuần chữ số; khác đi → null (400).</summary>
    internal static long? ShopId(string? s) =>
        long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? v : null;
}
