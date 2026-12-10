namespace Shopee.Core.Coordination;

// CHỈ CÓ Ở Shopee.Core của workspace (app Harvest / Product Man) — KHÔNG biên dịch trong Hub, KHÔNG nằm trong bản suite.
// DTO /api/harvested-products/rows mà Hub ĐÃ GỠ.
// Mã chết chờ dọn ở GĐ2b; tách riêng để file dùng chung (Hub link) giữ đúng nội dung phía Hub.

// ── Đọc SP đã harvest theo dòng nguồn (bước đăng SP lên Shopee) ──

/// <summary>1 liên kết dòng nguồn → SP đã có dữ liệu. <see cref="RowNo"/> = CHỈ SỐ DÒNG NÉN theo Harvest lúc thấy SP,
/// CÓ THỂ CŨ sau khi chèn/xoá dòng (Harvest không gửi lại SP đã xong) — KHÔNG dùng để đăng SP (bước đăng tra theo itemId
/// qua <see cref="HubRoutes.HarvestedProductsByItems"/>). <see cref="Url"/> = link GỐC của dòng
/// (<c>harvested_product_sources.url</c>); <see cref="LinkedAt"/> = lần cuối liên kết được ghi
/// (<c>harvested_product_sources.harvested_at</c>); <see cref="HarvestedAt"/> = mốc của bản <see cref="Raw"/> đang giữ
/// (<c>harvested_products.harvested_at</c>, đồng hồ Hub); <see cref="Raw"/> = JSON <c>get_pc</c> dạng LỒNG (không phải
/// chuỗi). Từ migration 5 khoá liên kết là (account, sheet, itemId) nên MỘT rowNo có thể ra nhiều dòng (SP cũ từng ở
/// dòng đó vẫn giữ liên kết). <see cref="HasVideo"/> = cờ có/không có video do Hub tự tính từ <see cref="Raw"/> (cột
/// <c>harvested_products.has_video</c>); client cũ không đọc trường này vẫn chạy (chỉ thêm).</summary>
public sealed record HarvestedSourceRow(int RowNo, string? Url, long ItemId, long ShopId, DateTimeOffset HarvestedAt,
    DateTimeOffset LinkedAt, JsonElement Raw, bool HasVideo = false);

/// <summary>Con trỏ trang: lấy các dòng có (rowNo, itemId) LỚN HƠN (<see cref="AfterRow"/>, <see cref="AfterItemId"/>).</summary>
public sealed record HarvestedRowsCursor(int AfterRow, long AfterItemId);

/// <summary>1 trang của <see cref="HubRoutes.HarvestedProductsRows"/>. <see cref="Next"/> null = hết dữ liệu.</summary>
public sealed record HarvestedRowsPage(List<HarvestedSourceRow> Rows, HarvestedRowsCursor? Next);

/// <summary>Trần của <see cref="HubRoutes.HarvestedProductsRows"/> (route Hub đã gỡ) — phần riêng của workspace.</summary>
public static partial class HarvestedProductLimits
{
    /// <summary>Số dòng tối đa mỗi trang của <see cref="HubRoutes.HarvestedProductsRows"/> — mỗi dòng kèm <c>raw</c>
    /// ~60–80 KB, 50 dòng ≈ 4 MB/trang.</summary>
    public const int MaxRowsPage = 50;
}
