using Shopee.Core.Coordination;
using Shopee.Hub;
using Shopee.Hub.Web.Services;

namespace Shopee.Hub.Web.Api;

/// <summary>
/// API kho SẢN PHẨM (Postgres): chỉ còn kho dữ liệu SP Harvest cào + "đã bán theo SKU". TẤT CẢ dùng policy "Client"
/// (X-Api-Token). Guard đầu handler nằm gọn trong <see cref="WithPg"/>: <see cref="ProductDb"/> chưa đăng ký DI
/// (không cấu hình Postgres) HOẶC chưa <see cref="ProductDb.IsReady"/> → 503 {error:"pg-not-ready"} (KHÔNG crash —
/// Postgres có thể lên sau); guard chạy TRƯỚC mọi kiểm tra body, nên body rỗng lúc Pg chưa lên vẫn ra 503 chứ
/// không phải 400. <c>updated_by</c> lấy từ header X-Machine-Id (như PUT /files). Đọc DTO ở Shopee.Core → client
/// dùng lại.
/// </summary>
public static class ProductApiEndpoints
{
    private static IResult PgNotReady() =>
        Results.Json(new { error = "pg-not-ready" }, statusCode: StatusCodes.Status503ServiceUnavailable);

    /// <summary>Bọc thân handler bằng guard "Postgres đã sẵn sàng chưa" — chưa thì 503, rồi mới chạy
    /// <paramref name="body"/> với <see cref="ProductDb"/> đã chắc chắn khác null + ready.</summary>
    private static async Task<IResult> WithPg(IServiceProvider sp, Func<ProductDb, Task<IResult>> body)
    {
        var pdb = sp.GetService<ProductDb>();
        if (pdb is null || !pdb.IsReady) return PgNotReady();
        return await body(pdb);
    }

    /// <summary><see cref="WithPg"/> cho nhóm harvested-products: lỗi PHÍA HUB/POSTGRES → 503 <c>pg-unavailable</c> thay vì
    /// 500, vì client outbox coi 500 lặp ở riêng một SP là dấu hiệu MỤC hỏng (đủ lần thì đánh lỗi mục), còn 503 chỉ là lùi
    /// dần. Gồm: NpgsqlException không phải PostgresException (mở kết nối hỏng, socket đứt, timeout, cạn pool) và
    /// PostgresException lớp 53 (hết tài nguyên: đầy kết nối 53300, đầy đĩa, hết RAM), 57 (operator: tắt máy, huỷ lệnh),
    /// 08 (kết nối), 40 (deadlock / serialization). Lớp 22/23/54 đã được <see cref="ProductDb.UpsertHarvestedAsync"/> xử
    /// lý THEO MỤC (ok=false) nên không tới đây. Còn lại (lớp khác, <c>NpgsqlOperationInProgressException</c> = dùng một
    /// kết nối cho hai lệnh cùng lúc — lỗi CODE Hub) giữ đường cũ → 500. Chỉ dùng cho route harvest.</summary>
    internal static async Task<IResult> WithPgHarvest(IServiceProvider sp, Func<ProductDb, Task<IResult>> body)
    {
        try
        {
            return await WithPg(sp, body);
        }
        catch (Npgsql.NpgsqlException ex) when (IsHubSidePgFault(ex))
        {
            return Results.Json(new { error = "pg-unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>Lỗi Postgres/Npgsql là chuyện của Hub (503), không phải của dữ liệu gửi lên. Xem <see cref="WithPgHarvest"/>.</summary>
    internal static bool IsHubSidePgFault(Npgsql.NpgsqlException ex) => ex switch
    {
        Npgsql.NpgsqlOperationInProgressException => false,
        Npgsql.PostgresException pg => pg.SqlState.Length >= 2 && pg.SqlState[..2] is "53" or "57" or "08" or "40",
        _ => true,
    };

    public static void MapProductApi(this WebApplication app)
    {
        var api = app.MapGroup("").RequireAuthorization("Client");

        // ── Ghi: +1 "đã bán" theo SKU khớp tuyệt đối (mọi shop) — module Đơn hàng gọi khi đơn chuyển sang đã-giao ──
        api.MapPost(HubRoutes.ProductsMarkSoldBySku, (ProductMarkSoldBySkuRequest? r, IServiceProvider sp, CancellationToken ct) =>
            WithPg(sp, async pdb =>
            {
                if (r is null) return Results.BadRequest();
                return Results.Json(new ProductCountResponse(await pdb.MarkSoldBySkuAsync(r.Skus ?? [], ct)));
            }));

        // ── Đọc: tra SKU → dòng Product Man của MỌI shop (app Upload gắn video: tìm item gốc khi sổ cục bộ thiếu). Khớp tuyệt đối, không phân biệt hoa/thường + khoảng trắng.
        //    null/rỗng → 200 danh sách rỗng; > ProductDb.SkuLookupMax → 400 too-many-skus. ──
        api.MapPost(HubRoutes.ProductsBySkus, (ProductBySkusRequest? r, IServiceProvider sp, CancellationToken ct) =>
            WithPg(sp, async pdb =>
            {
                if (r?.Skus is null || r.Skus.Count == 0) return Results.Json(new ProductBySkusResponse(new()));
                if (r.Skus.Count > ProductDb.SkuLookupMax)
                    return Results.BadRequest(new { error = "too-many-skus", max = ProductDb.SkuLookupMax });
                return Results.Json(new ProductBySkusResponse(await pdb.FindRowsBySkusAsync(r.Skus, ct)));
            }));

        // ══ Kho dữ liệu SP Shopee do app Harvest cào (JSON PDP get_pc) ══

        // ── Ghi: upsert lô SP (≤ MaxBatch, quá → 400 cả lô; mỗi mục 1 kết quả theo chỉ số, mục hỏng không làm hỏng mục khác) ──
        // Body tối đa ~50 × 300 KB ≈ 15 MB — nằm gọn trong trần Kestrel 256 MB (Program.cs), không cần nâng riêng.
        // machine_id: MachineId trong body, rỗng thì lấy header X-Machine-Id (như các endpoint client khác).
        api.MapPost(HubRoutes.HarvestedProductsBatch, (HarvestedProductBatchRequest? r, HttpRequest req,
            IServiceProvider sp, CancellationToken ct) =>
            WithPgHarvest(sp, async pdb =>
            {
                if (r?.Items is null) return Results.BadRequest();
                if (r.Items.Count > HarvestedProductLimits.MaxBatch)
                    return Results.BadRequest(new { error = "batch-too-large", max = HarvestedProductLimits.MaxBatch });
                // ClientNow bắt buộc: thiếu thì không quy được HarvestedAt về đồng hồ Hub → không so trước-sau được.
                if (r.ClientNow is not { } clientNow || clientNow == default) return Results.BadRequest(new { error = "client-now" });
                var by = string.IsNullOrWhiteSpace(r.MachineId) ? req.Headers["X-Machine-Id"].ToString() : r.MachineId;
                return Results.Json(await pdb.UpsertHarvestedAsync(r.Items, by, clientNow, ct));
            }));

        // ── Đọc: itemId nào ĐÃ có dữ liệu còn hạn (≤ MaxItems, đếm cả id trùng; không trả raw) — app Harvest bỏ qua SP đã có ──
        api.MapPost(HubRoutes.HarvestedProductsKnown, (HarvestedKnownRequest? r, IServiceProvider sp, CancellationToken ct) =>
            WithPgHarvest(sp, async pdb =>
            {
                if (r?.ItemIds is null) return Results.BadRequest(new { error = "item-ids-required" });
                if (r.ItemIds.Count > HarvestedKnownLimits.MaxItems)
                    return Results.BadRequest(new { error = "too-many-ids", max = HarvestedKnownLimits.MaxItems });
                if (r.MaxAgeDays is not (>= 1 and <= HarvestedKnownLimits.MaxAgeDays))
                    return Results.BadRequest(new { error = "max-age-days", max = HarvestedKnownLimits.MaxAgeDays });
                var ids = r.ItemIds.Where(i => i > 0).Distinct().ToList();
                return Results.Json(new HarvestedKnownResponse(await pdb.GetHarvestedKnownAsync(ids, r.MaxAgeDays.Value, ct)));
            }));

        // ── Đọc: đếm dòng nguồn đã có dữ liệu + số SP khác nhau (thiếu tham số = không lọc chiều đó). App Harvest gọi
        //    không tham số để KIỂM TRA TOKEN ở nút "Kiểm tra kết nối" — giữ route này. ──
        api.MapGet(HubRoutes.HarvestedProductsStats, (string? account, string? sheet, IServiceProvider sp, CancellationToken ct) =>
            WithPgHarvest(sp, async pdb => Results.Json(await pdb.GetHarvestedStatsAsync(account ?? "", sheet ?? "", ct))));

        // ── Đọc: SP theo danh sách itemId (≤ MaxByItems, đếm cả id trùng) — đường bước đăng SP dùng. ──
        //    Thiếu itemIds → 400; mảng rỗng → 200 rỗng (vô hại, khỏi bắt client xử lý thêm một mã lỗi).
        api.MapPost(HubRoutes.HarvestedProductsByItems, (HarvestedByItemsRequest? r, IServiceProvider sp, CancellationToken ct) =>
            WithPgHarvest(sp, async pdb =>
            {
                if (r?.ItemIds is null) return Results.BadRequest(new { error = "item-ids-required" });
                if (r.ItemIds.Count > HarvestedProductLimits.MaxByItems)
                    return Results.BadRequest(new { error = "too-many-ids", max = HarvestedProductLimits.MaxByItems });
                var ids = r.ItemIds.Distinct().ToList();
                return Results.Json(new HarvestedByItemsResponse(await pdb.GetHarvestedByItemsAsync(ids, ct)));
            }));
    }
}
