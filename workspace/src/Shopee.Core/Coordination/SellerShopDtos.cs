using System.Text.RegularExpressions;

namespace Shopee.Core.Coordination;

// Hợp đồng kho "SP trên Shopee" của từng shop (GĐ10, plan workspace/plans/2026-11-17-app-dang-sp-shopee-mass-upload.md): extension
// shopee-seller-sync đọc danh sách SP của shop trên Seller Centre rồi đẩy ẢNH CHỤP ĐẦY ĐỦ lên Hub; app Upload đọc lại để xem và chống
// xuất trùng. Khoá shop = shop_id của Shopee (API /api/selleraccount/shop_info/, cũng là ô D2 của file mẫu).
// File có HAI bản GIỐNG HỆT: suite/suite/Shopee.Core/Coordination/SellerShopDtos.cs (Hub link bản này) và
// workspace/src/Shopee.Core/Coordination/SellerShopDtos.cs (app Upload) — sửa thì sửa cả hai.

/// <summary>Giới hạn + luật của kho SP trên Shopee (<see cref="HubRoutes.SellerShops"/>).</summary>
public static class SellerShopLimits
{
    /// <summary>Số SP tối đa mỗi lần gửi <c>sync</c> (một phần) — quá thì 400 <c>too-many-items</c>; client chia phần.</summary>
    public const int MaxItemsPerPart = 10_000;

    /// <summary>Số phần tối đa của một lượt đồng bộ (<c>part</c> 0..MaxParts-1).</summary>
    public const int MaxParts = 50;

    /// <summary>Số SKU tối đa mỗi lần hỏi <c>by-sku</c> (đếm cả trùng) — quá thì 400 <c>too-many-skus</c>; client chia lô.</summary>
    public const int MaxSkusPerCall = 2_000;

    /// <summary>Số SP tối đa mỗi trang <c>products</c> (tham số <c>limit</c> kẹp về [1..MaxProductsPage]).</summary>
    public const int MaxProductsPage = 2_000;

    /// <summary>Độ dài tối đa của SKU sản phẩm (<c>parent_sku</c>) — dài hơn thì 400 (cắt ngắn là hỏng so khớp chống trùng).</summary>
    public const int MaxSkuLength = 200;

    /// <summary>Tên SP / tên shop / ảnh bìa dài hơn thì Hub CẮT (chỉ để xem).</summary>
    public const int MaxTextLength = 500;

    /// <summary>Cỡ tối đa (ký tự JSON) của <see cref="SellerShopProductItem.Variations"/> mỗi SP — quá thì 400.</summary>
    public const int MaxVariationsJson = 64 * 1024;

    /// <summary>Số ngày tối đa của tham số <c>days</c> ở <c>GET {shopId}/sales</c> (GĐ15) — khớp trần ô "Tự nhập" của app; quá thì 400 <c>days</c>.</summary>
    public const int MaxSalesWindowDays = 3650;

    /// <summary>Độ dài tối đa của <see cref="SellerShopSyncRequest.SyncId"/>.</summary>
    public const int MaxSyncIdLength = 64;

    // Trạng thái: chữ thường / số / '_' / '-', 1..40 ký tự (vd "live", "draft"). Client tự đặt theo tab Shopee đã quét.
    private static readonly Regex StatusRule = new(@"^[a-z0-9_-]{1,40}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // syncId: chữ / số / '-' / '_' (client dùng UUID).
    private static readonly Regex SyncIdRule = new(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsValidStatus(string? s) => s is not null && StatusRule.IsMatch(s);

    public static bool IsValidSyncId(string? s) => s is not null && SyncIdRule.IsMatch(s);
}

/// <summary>Trạng thái SP bản đầu đồng bộ: tab "Đang hoạt động" (<c>list_type=live_all</c>) và "Bản nháp" (<c>get_draft_product_list</c>).
/// Các tab khác (Vi phạm / Chờ duyệt / Đã ẩn) làm sau khi có URL.</summary>
public static class SellerShopStatuses
{
    public const string Live = "live";
    public const string Draft = "draft";
}

/// <summary>Một SP của shop trên Seller Centre như extension đọc được. <see cref="ItemId"/> = itemId Shopee cấp trong shop (bắt buộc, &gt; 0);
/// <see cref="ParentSku"/> = SKU sản phẩm (= itemId SP nguồn khi app Upload xuất file; null = SP không có SKU); <see cref="Status"/> = tab
/// trạng thái (bắt buộc, <see cref="SellerShopLimits.IsValidStatus"/>); giá VND; <see cref="Variations"/> = mảng nhóm phân loại (lấy từ
/// <c>std_tier_variation_list</c>), lưu nguyên. <see cref="CreatedAt"/> / <see cref="ModifiedAt"/> = mốc tạo / sửa SP trên Shopee nếu extension
/// đọc được (tên trường Shopee là ĐOÁN: <c>create_time</c> / <c>modify_time</c>…), null nếu không.</summary>
public sealed record SellerShopProductItem(long ItemId, string? Name, string? ParentSku, string? Status, long? PriceMin, long? PriceMax,
    long? Stock, string? CoverImage, JsonElement? Variations, DateTimeOffset? CreatedAt = null, DateTimeOffset? ModifiedAt = null);

/// <summary>Body POST <see cref="HubRoutes.SellerShops"/>/{shopId}/sync — MỘT PHẦN của ảnh chụp đầy đủ một lượt đồng bộ.
/// <list type="bullet">
/// <item><see cref="SyncId"/>: mã lượt (client sinh, mỗi lượt một mã mới). Mọi phần của lượt cùng mã.</item>
/// <item><see cref="Part"/>: số thứ tự phần, từ 0. Gửi lại một phần là vô hại (upsert).</item>
/// <item><see cref="Final"/>: phần cuối. Hub chỉ chốt lượt khi đã nhận ĐỦ các phần 0..Part (thiếu → 409 <c>sync-incomplete</c>, không
/// đánh dấu gì). Chốt = SP thuộc <see cref="CompleteStatuses"/> không được ghi trong lượt này bị đặt <c>gone_at</c>.</item>
/// <item><see cref="CompleteStatuses"/>: các trạng thái client đã quét ĐỦ trong lượt (chỉ đọc ở phần cuối). SP ở trạng thái khác không bao
/// giờ bị đánh dấu mất.</item>
/// </list></summary>
public sealed record SellerShopSyncRequest(string? SyncId, int Part, bool Final, string? ShopName, long? ShopUserId,
    List<string>? CompleteStatuses, List<SellerShopProductItem?>? Items);

/// <summary>Kết quả một phần <c>sync</c>. <see cref="Upserted"/> = số SP đã ghi (sau khử trùng itemId trong phần); <see cref="Finalized"/> =
/// lượt đã chốt (chỉ phần cuối); <see cref="Gone"/> = số SP vừa bị đánh dấu mất lúc chốt; <see cref="Counts"/> = số SP còn trên shop theo
/// trạng thái sau khi chốt (null nếu chưa chốt).</summary>
public sealed record SellerShopSyncResponse(string SyncId, int Part, int Upserted, bool Finalized, int Gone,
    Dictionary<string, long>? Counts);

/// <summary>Một shop đã đồng bộ (GET <see cref="HubRoutes.SellerShops"/>). <see cref="LastSyncAt"/> = lần CHỐT gần nhất (null = chưa chốt
/// lượt nào); <see cref="Counts"/> = số SP còn (chưa mất) theo trạng thái; <see cref="GoneCount"/> = số SP đã mất;
/// <see cref="DuplicateSkuCount"/> = số SKU có từ 2 SP còn trở lên trong shop (trim, không phân biệt hoa thường);
/// <see cref="OrdersShopId"/> = id shop bên app check đơn (bảng <c>shops</c> của Hub) đã ghép với shop này (GĐ15), null = chưa ghép.</summary>
public sealed record SellerShopInfo(long ShopId, string? Name, long? ShopUserId, DateTimeOffset? LastSyncAt,
    List<string>? LastCompleteStatuses, Dictionary<string, long> Counts, long GoneCount, long DuplicateSkuCount = 0,
    long? OrdersShopId = null);

/// <summary>Kết quả GET <see cref="HubRoutes.SellerShops"/>.</summary>
public sealed record SellerShopListResponse(List<SellerShopInfo> Shops);

/// <summary>Một SP của shop như Hub đang giữ. <see cref="GoneAt"/> khác null = SP không còn ở các tab đã quét (lượt chốt gần đây không
/// thấy — có thể đã xoá, hoặc đang ở tab chưa quét như Vi phạm / Đã ẩn). <see cref="CreatedAt"/> / <see cref="ModifiedAt"/>: xem
/// <see cref="SellerShopProductItem"/>. <see cref="FirstSeenAt"/> (GĐ15) = mốc BẮT ĐẦU ĐỢT ĐANG HOẠT ĐỘNG HIỆN TẠI của SP trên app: Hub đặt lúc thấy SP lần đầu, giữ nguyên
/// qua các lượt đồng bộ, và ĐẶT LẠI khi SP quay lại hoạt động (đã mất — <see cref="GoneAt"/> — rồi hiện lại, hoặc chuyển từ trạng thái khác sang
/// "live"). SP có từ trước GĐ15 được backfill bằng <see cref="SyncedAt"/> lúc nâng cấp. Là tuổi SP của bộ lọc GĐ15 (user chốt: tuổi = thời gian SP
/// đang hoạt động liên tục trên app; KHÔNG dùng <see cref="CreatedAt"/>).</summary>
public sealed record SellerShopProduct(long ItemId, string? Name, string? ParentSku, string Status, long? PriceMin, long? PriceMax,
    long? Stock, string? CoverImage, JsonElement? Variations, DateTimeOffset SyncedAt, DateTimeOffset? GoneAt,
    DateTimeOffset? CreatedAt = null, DateTimeOffset? ModifiedAt = null, DateTimeOffset? FirstSeenAt = null);

/// <summary>Một trang GET <see cref="HubRoutes.SellerShops"/>/{shopId}/products (xếp theo itemId tăng). <see cref="NextAfterItemId"/> khác
/// null = còn trang sau: gọi lại với <c>afterItemId</c> = giá trị này.</summary>
public sealed record SellerShopProductsPage(List<SellerShopProduct> Items, long? NextAfterItemId);

/// <summary>Body POST <see cref="HubRoutes.SellerShops"/>/{shopId}/by-sku: ≤ <see cref="SellerShopLimits.MaxSkusPerCall"/> SKU.</summary>
public sealed record SellerShopBySkuRequest(List<string>? Skus);

/// <summary>Kết quả <c>by-sku</c>: MỌI SP của shop (mọi trạng thái, KỂ CẢ SP đã mất — <see cref="SellerShopProduct.GoneAt"/>) có
/// <c>parent_sku</c> khớp một SKU gửi lên (trim, không phân biệt hoa thường; SKU trùng trong shop thì trả đủ). <see cref="Synced"/>
/// = shop đã chốt ít nhất một lượt đồng bộ (false = không chống trùng được); <see cref="LastSyncAt"/> = lần chốt gần nhất.</summary>
public sealed record SellerShopBySkuResponse(bool Synced, DateTimeOffset? LastSyncAt, List<SellerShopProduct> Items);

// ── GĐ15 "Shopee Product Man": ghép shop bán (seller shop) ↔ shop bên app check đơn, và "bán gần nhất" của từng SP ──

/// <summary>Body PUT <see cref="HubRoutes.SellerShops"/>/{shopId}/orders-shop. <see cref="OrdersShopId"/> = id bảng <c>shops</c> của Hub
/// (shop bên app check đơn; KHÔNG phải shop_id Shopee). null = bỏ ghép.</summary>
public sealed record SellerShopOrdersShopRequest(long? OrdersShopId);

/// <summary>Kết quả PUT orders-shop: giá trị đã lưu.</summary>
public sealed record SellerShopOrdersShopResponse(long ShopId, long? OrdersShopId);

/// <summary>Một shop bên app check đơn (bảng <c>shops</c> của Hub) — ứng viên cho ô ghép. Chỉ id / tên / username; không có mật khẩu, cookie, proxy.</summary>
public sealed record SellerShopOrdersShop(long Id, string Name, string? Username);

/// <summary>Kết quả GET <see cref="HubRoutes.SellerShopOrdersShops"/>.</summary>
public sealed record SellerShopOrdersShopListResponse(List<SellerShopOrdersShop> Shops);

/// <summary>"Bán gần nhất" của một SP (GET <see cref="HubRoutes.SellerShops"/>/{shopId}/sales). <see cref="LastSoldAt"/> = giờ đơn mới nhất
/// (không tính đơn huỷ) có SKU của SP; null = chưa có đơn. <see cref="OrderCount"/> = số đơn (không huỷ) có SKU đó, mọi thời gian Hub có.
/// <see cref="NoSku"/> = SP không có SKU định danh được (<c>parent_sku</c> rỗng và tên không rút được SKU) — không biết bán hay chưa:
/// <see cref="LastSoldAt"/> null, <see cref="OrderCount"/> 0, app KHÔNG coi là "không bán được".
/// <see cref="NameSkuMismatch"/> = SP có <c>parent_sku</c> nhưng SKU rút từ TÊN SP khác khoá đó (hoặc tên không rút được SKU): đơn chỉ có SKU rút
/// từ tên sản phẩm nên đơn của SP này không bao giờ khớp <c>parent_sku</c> — số liệu bán không đáng tin, app KHÔNG lọc SP này ra.</summary>
public sealed record SellerShopSaleItem(long ItemId, DateTimeOffset? LastSoldAt, int OrderCount, bool NoSku = false, bool NameSkuMismatch = false);

/// <summary>Khoảng trống giữa hai mốc đơn liên tiếp (<see cref="SellerShopSalesResponse.LongestGap"/>).</summary>
public sealed record SellerShopOrderGap(DateTimeOffset From, DateTimeOffset To);

/// <summary>Tỉ lệ khớp đơn ↔ SP để bắt ghép nhầm shop (<see cref="SellerShopSalesResponse.Match"/>), tính trên đơn KHÔNG huỷ trong cửa sổ
/// <c>days</c>: <see cref="OrdersConsidered"/> = số đơn đã xét; <see cref="OrdersWithSku"/> = số đơn rút được ít nhất một SKU;
/// <see cref="OrdersMatched"/> = số đơn có SKU khớp ít nhất một SP của shop bán — xét CẢ SP đã mất (<c>gone_at</c>), để SP đã xoá không
/// làm tụt tỉ lệ.</summary>
public sealed record SellerShopOrderMatch(int OrdersConsidered, int OrdersWithSku, int OrdersMatched);

/// <summary>Kết quả GET sales. <see cref="OrdersShopId"/> = shop check đơn đã ghép; <see cref="OrdersFrom"/> / <see cref="OrdersTo"/> = giờ đơn
/// SỚM nhất / MỚI nhất Hub có của shop đó (mọi đơn kể cả huỷ; null = chưa có đơn nào) — để app cảnh báo "dữ liệu đơn mới có từ …" /
/// "đơn dừng từ …". <see cref="LastPushAt"/> = lần gần nhất Hub NHẬN đơn của shop check đơn: Hub không có mốc đẩy riêng theo shop nên dùng
/// <c>max(synced_at)</c> của các đơn của shop đó (null = chưa có đơn). <see cref="WindowDays"/> = cửa sổ N ngày của request (<c>?days=</c>;
/// null nếu không gửi) mà <see cref="LongestGap"/> và <see cref="Match"/> tính theo. <see cref="LongestGap"/> = khoảng trống dài nhất giữa hai
/// mốc liên tiếp trong cửa sổ, mốc gồm: đầu cửa sổ (hoặc <see cref="OrdersFrom"/> nếu muộn hơn), mọi đơn KHÔNG huỷ trong cửa sổ, và
/// "bây giờ" (giờ Hub) — nên đơn dừng từ lâu cũng hiện ra là khoảng trống cuối cửa sổ. null nếu không gửi <c>days</c> hoặc chưa có đơn.
/// <see cref="Items"/> = SP CHƯA MẤT của shop (mọi trạng thái).
/// <see cref="OrdersShopUsername"/> = username của shop check đơn đã ghép; <see cref="OtherLinkedShops"/> = các shop bán KHÁC cũng đang ghép
/// với đúng shop check đơn này (rỗng = chỉ mình shop này) — nhiều shop bán chung một shop check đơn thường là ghép nhầm.</summary>
public sealed record SellerShopSalesResponse(long OrdersShopId, DateTimeOffset? OrdersFrom, List<SellerShopSaleItem> Items,
    DateTimeOffset? OrdersTo = null, DateTimeOffset? LastPushAt = null, SellerShopOrderGap? LongestGap = null,
    SellerShopOrderMatch? Match = null, int? WindowDays = null, string? OrdersShopUsername = null,
    List<SellerShopRef>? OtherLinkedShops = null);

/// <summary>Một shop bán (shop_id Shopee + tên) — dùng cho <see cref="SellerShopSalesResponse.OtherLinkedShops"/>.</summary>
public sealed record SellerShopRef(long ShopId, string? Name);
