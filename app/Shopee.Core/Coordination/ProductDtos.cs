namespace Shopee.Core.Coordination;

// ── DTO kho SẢN PHẨM trên Hub (Postgres) — dùng chung client + server ──────────

/// <summary>+1 "Đã bán" theo SKU khớp TUYỆT ĐỐI (mọi shop). Mỗi phần tử = 1 đơn "đã giao" (+1 cho mọi dòng khớp);
/// đơn TRÙNG SKU → SKU lặp trong danh sách → +N tổng. Đơn không có SKU (null/blank) đã bị loại phía client.</summary>
public sealed record ProductMarkSoldBySkuRequest(IReadOnlyList<string> Skus);

/// <summary>Tra SKU → dòng Product Man của MỌI shop (tối đa 2000 SKU/lần; null/rỗng → kết quả rỗng).</summary>
public sealed record ProductBySkusRequest(List<string>? Skus);
/// <summary>1 dòng Product Man khớp SKU (Sku đã trim; ItemId / Link có thể rỗng).</summary>
public sealed record ProductSkuRow(string AccountId, string Sheet, int RowNo, string Sku, string ItemId, string Link);
/// <summary>Các dòng khớp (mọi account_id / sheet), sắp theo account_id, sheet, row_no.</summary>
public sealed record ProductBySkusResponse(List<ProductSkuRow> Items);

/// <summary>Số dòng đã xử lý (đánh dấu bán theo SKU).</summary>
public sealed record ProductCountResponse(int Count);
