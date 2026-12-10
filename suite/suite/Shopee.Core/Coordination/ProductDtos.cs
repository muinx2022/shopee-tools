namespace Shopee.Core.Coordination;

// ── DTO kho SẢN PHẨM trên Hub (Postgres) — dùng chung client + server ──────────

/// <summary>+1 "Đã bán" theo SKU khớp TUYỆT ĐỐI (mọi shop). Mỗi phần tử = 1 đơn "đã giao" (+1 cho mọi dòng khớp);
/// đơn TRÙNG SKU → SKU lặp trong danh sách → +N tổng. Đơn không có SKU (null/blank) đã bị loại phía client.</summary>
public sealed record ProductMarkSoldBySkuRequest(IReadOnlyList<string> Skus);

/// <summary>Số dòng đã xử lý (đánh dấu bán theo SKU).</summary>
public sealed record ProductCountResponse(int Count);
