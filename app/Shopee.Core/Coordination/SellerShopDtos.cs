using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Shopee.Core.Coordination;

// Hợp đồng kho "SP trên Shopee" của từng shop (GĐ10, plan workspace/plans/2026-11-17-app-dang-sp-shopee-mass-upload.md): extension
// shopee-seller-sync đọc danh sách SP của shop trên Seller Centre rồi đẩy ẢNH CHỤP ĐẦY ĐỦ lên Hub; app Upload đọc lại để xem và chống
// xuất trùng. Khoá shop = shop_id của Shopee (API /api/selleraccount/shop_info/, cũng là ô D2 của file mẫu).
// File có HAI bản: suite/suite/Shopee.Core/Coordination/SellerShopDtos.cs (Hub link bản này) và workspace/src/Shopee.Core/Coordination/SellerShopDtos.cs (app Upload) — vốn giống hệt.
// LỆCH CÓ CHỦ ĐÍCH (vòng sửa 1 phần B + vòng sửa 2 của "đọc dần", plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md, mục 7–8): bản suite có thêm `SellerShopSyncRequest.ObservedAgeMs`,
// `SellerShopSyncResponse.Skipped`, `SellerShopDocDanChotRequest/Response`, `SellerShopDocDanChotErrors` và các hằng `SellerShopLimits.MaxDocDan*`. Các thêm này đều tuỳ chọn / chỉ-thêm nên
// app Upload (bản workspace cũ) vẫn chạy với Hub mới; khi sửa workspace thì chép các phần đó sang cho khớp.
// MỐC THỜI GIAN CỦA ĐỌC DẦN LÀ "TUỔI" (mili giây, đo bằng đồng hồ của app), KHÔNG PHẢI giờ tuyệt đối (vòng sửa 2, C2): đồng hồ máy app lệch Hub vài phút (hay gặp) thì mốc tuyệt đối làm Hub bỏ
// sót / bỏ nhầm SP. Hub tự tính mốc = now() − tuổi bằng đồng hồ CỦA HUB nên lệch đồng hồ không còn ảnh hưởng.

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

    /// <summary>Số SP tối đa của MỘT yêu cầu xoá (<c>POST {shopId}/delete-requests</c>, GĐ15 đợt 2) — quá thì 400 <c>too-many-items</c>.</summary>
    public const int MaxDeleteItems = 1_000;

    /// <summary>Yêu cầu xoá chế độ <c>unsold</c> chỉ nhận <c>Days</c> ≥ chừng này (vòng sửa 3, T5; chế độ <c>manual</c> không dùng Days): luật khoảng trống cố định "&gt; 7 ngày" không co theo cửa sổ nên cửa sổ ngắn (≤ 14 ngày) không đủ để chứng minh dữ liệu đơn đủ dày.
    /// Dưới mức này: <c>POST delete-requests</c> → 400 <c>days-too-short</c>; <c>GET pending</c> của yêu cầu cũ → 409 <c>days-too-short</c>. Màn lọc của app vẫn nhận mọi số ngày 1..<see cref="MaxSalesWindowDays"/>.</summary>
    public const int MinDeleteDays = 30;

    /// <summary>Yêu cầu xoá <c>pending</c> KHÔNG bật <c>autoDelete</c> (client cũ) tạo quá chừng này giờ thì Hub tự chuyển <c>cancelled</c> (message "hết hạn sau 24 giờ"). Yêu cầu <c>autoDelete</c> (Product Man mới, app tự xoá) KHÔNG hết hạn (2026-12-11).</summary>
    public const int DeleteRequestTtlHours = 24;

    /// <summary>Thời hạn "giữ chỗ" (lease) mặc định của một lần nhận yêu cầu xoá (<c>POST delete-requests/{id}/claim</c>) — phút. Hết hạn mà chưa báo kết quả thì bên khác nhận được.</summary>
    public const int DeleteClaimMinutes = 30;

    /// <summary>Trần của <see cref="SellerShopDeleteClaimRequest.LeaseMinutes"/> (phút) — quá thì Hub kẹp về mức này.</summary>
    public const int MaxDeleteClaimMinutes = 120;

    /// <summary>Độ dài tối đa của tên bên thực thi (<c>executor</c>) khi nhận / báo kết quả xoá.</summary>
    public const int MaxExecutorLength = 80;

    /// <summary>Shop check đơn được coi là "đang trong vòng" nếu app check đơn ghé nó trong chừng này giờ gần đây (<see cref="SellerShopOrdersShop.LastVisitAt"/>) — (hằng cũ, từ lúc yêu cầu xoá còn hạn 24 giờ).</summary>
    public const int OrdersShopActiveHours = 30;

    /// <summary>Độ dài tối đa của <see cref="SellerShopSyncRequest.SyncId"/>.</summary>
    public const int MaxSyncIdLength = 64;

    /// <summary>Số id tối đa của <see cref="SellerShopDocDanChotRequest.GoneIds"/> (lệnh chốt đọc dần) — quá thì 400 <c>too-many-gone-ids</c>.</summary>
    public const int MaxDocDanGoneIds = 5_000;

    /// <summary><see cref="SellerShopDocDanChotRequest.AsOfAgeMs"/> / <see cref="SellerShopSyncRequest.ObservedAgeMs"/> (tuổi của mốc, mili giây) lớn hơn chừng này ngày thì 400 (mốc cũ hơn là sai). Lượt đọc dần dài nhất
    /// 60 ngày (pha đọc) + pha đối chiếu tới tổng 120 ngày nên trần là 150 ngày (spec C2 ghi 90 ngày nhưng C4 cho lượt sống tới 120 ngày — trần 90 làm lượt 90–120 ngày không bao giờ chốt được).</summary>
    public const int MaxDocDanTuoiNgay = 150;

    /// <summary>Tuổi tối đa của mốc đọc dần, tính bằng mili giây (<see cref="MaxDocDanTuoiNgay"/> ngày).</summary>
    public const long MaxDocDanTuoiMs = MaxDocDanTuoiNgay * 24L * 60 * 60 * 1000;

    /// <summary>Tuổi hợp lệ của mốc đọc dần: ≥ 0 và ≤ <see cref="MaxDocDanTuoiMs"/>.</summary>
    public static bool IsValidDocDanTuoiMs(long tuoiMs) => tuoiMs is >= 0 and <= MaxDocDanTuoiMs;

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

    /// <summary>Tab "Vi phạm" của Seller Centre (2026-12-11): loại con ở <see cref="SellerShopProductItem.ViolationType"/> (<see cref="SellerShopViolationTypes"/>). Là trạng thái RIÊNG — không bán được, vẫn chiếm suất của shop.</summary>
    public const string Violation = "violation";

    /// <summary>Tab "Chờ duyệt bởi Shopee".</summary>
    public const string Reviewing = "reviewing";
}

/// <summary>Loại con của trạng thái <see cref="SellerShopStatuses.Violation"/> (extension gửi theo tab Shopee đã quét): Đã tạm khoá / Hạn chế hiển thị / Đã xoá bởi Shopee.</summary>
public static class SellerShopViolationTypes
{
    public const string Banned = "banned";
    public const string Deboosted = "deboosted";
    public const string Deleted = "deleted";

    /// <summary>Tên hiển thị tiếng Việt; loại lạ trả nguyên văn, rỗng trả rỗng.</summary>
    public static string Ten(string? type) => type switch
    {
        Banned => "Tạm khoá",
        Deboosted => "Hạn chế hiển thị",
        Deleted => "Đã xoá bởi Shopee",
        null => "",
        _ => type,
    };
}

/// <summary>
/// Giá trị <see cref="SellerShopProductItem.ViolationReason"/> có thể là "lý do ngắn" + <see cref="DetailSeparator"/> + "hướng dẫn chi tiết" (extension ghép từ <c>banned_info.reasons[].description / explanation</c>;
/// Hub không có cột riêng và giữ nguyên xuống dòng). Product Man tách ở đây: ô lưới = lý do ngắn, tooltip = hướng dẫn. Dòng cũ chỉ là mã ("4935") hoặc chữ thường ⇒ không có phần chi tiết.
/// </summary>
public static class SellerShopViolation
{
    /// <summary>Ngăn cách lý do ngắn / hướng dẫn. PHẢI bằng `VIOLATION_DETAIL_SEP` trong extensions/shopee-seller-sync/sync-core.js (mỗi bên có test ghim cùng chuỗi).</summary>
    public const string DetailSeparator = "\n";

    /// <summary>Tách giá trị đã lưu: (lý do ngắn đã Trim, hướng dẫn đã Trim hoặc null nếu không có / rỗng). null / rỗng ⇒ ("", null). Không có ngăn cách ⇒ cả giá trị là lý do ngắn.</summary>
    public static (string Short, string? Detail) Split(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) { return (string.Empty, null); }
        var i = stored.IndexOf(DetailSeparator, StringComparison.Ordinal);
        if (i < 0) { return (stored.Trim(), null); }
        var detail = stored[(i + DetailSeparator.Length)..].Trim();
        return (stored[..i].Trim(), detail.Length == 0 ? null : detail);
    }
}

/// <summary>Một SP của shop trên Seller Centre như extension đọc được. <see cref="ItemId"/> = itemId Shopee cấp trong shop (bắt buộc, &gt; 0);
/// <see cref="ParentSku"/> = SKU sản phẩm (= itemId SP nguồn khi app Upload xuất file; null = SP không có SKU); <see cref="Status"/> = tab
/// trạng thái (bắt buộc, <see cref="SellerShopLimits.IsValidStatus"/>); giá VND; <see cref="Variations"/> = mảng nhóm phân loại (lấy từ
/// <c>std_tier_variation_list</c>), lưu nguyên. <see cref="CreatedAt"/> / <see cref="ModifiedAt"/> = mốc tạo / sửa SP trên Shopee nếu extension
/// đọc được (tên trường Shopee là ĐOÁN: <c>create_time</c> / <c>modify_time</c>…), null nếu không.
/// <para><see cref="ViolationType"/> / <see cref="ViolationKind"/> / <see cref="ViolationReason"/> / <see cref="ViolationDeadline"/> (2026-12-11, chỉ có ở SP trạng thái <see cref="SellerShopStatuses.Violation"/>; null = không có / extension cũ): loại con
/// (<see cref="SellerShopViolationTypes"/>), loại vi phạm do Shopee ghi (danh mục, chữ), lý do, hạn sửa / khiếu nại. Tên trường Shopee là ĐOÁN (dò theo khoá chứa reason / deadline…) — hiển thị rỗng khi không dò được.</para></summary>
public sealed record SellerShopProductItem(long ItemId, string? Name, string? ParentSku, string? Status, long? PriceMin, long? PriceMax,
    long? Stock, string? CoverImage, JsonElement? Variations, DateTimeOffset? CreatedAt = null, DateTimeOffset? ModifiedAt = null,
    string? ViolationType = null, string? ViolationKind = null, string? ViolationReason = null, DateTimeOffset? ViolationDeadline = null);

/// <summary>Body POST <see cref="HubRoutes.SellerShops"/>/{shopId}/sync — MỘT PHẦN của ảnh chụp đầy đủ một lượt đồng bộ.
/// <list type="bullet">
/// <item><see cref="SyncId"/>: mã lượt (client sinh, mỗi lượt một mã mới). Mọi phần của lượt cùng mã.</item>
/// <item><see cref="Part"/>: số thứ tự phần, từ 0. Gửi lại một phần là vô hại (upsert).</item>
/// <item><see cref="Final"/>: phần cuối. Hub chỉ chốt lượt khi đã nhận ĐỦ các phần 0..Part (thiếu → 409 <c>sync-incomplete</c>, không
/// đánh dấu gì). Chốt = SP thuộc <see cref="CompleteStatuses"/> không được ghi trong lượt này bị đặt <c>gone_at</c>.</item>
/// <item><see cref="CompleteStatuses"/>: các trạng thái client đã quét ĐỦ trong lượt (chỉ đọc ở phần cuối). SP ở trạng thái khác không bao
/// giờ bị đánh dấu mất.</item>
/// <item><see cref="ObservedAgeMs"/> (đọc dần, tuỳ chọn): TUỔI (mili giây, đồng hồ của client) của lúc client ĐỌC các SP của phần này từ Shopee — Hub tính <c>observedAt = now() − tuổi</c> bằng đồng hồ của Hub.
/// Có thì Hub BỎ QUA (không upsert) SP mà sau lúc đó đã bị đánh mất (<c>gone_at</c> &gt;= observedAt) hoặc đã bị gỡ cứng (mốc gỡ của TỪNG SP <c>removed_at</c>; không có thì lúc yêu cầu xoá kết thúc) sau lúc đó —
/// dữ liệu đọc trước khi người dùng xoá không được làm SP sống lại. Tuổi &lt; 0 hoặc &gt; <see cref="SellerShopLimits.MaxDocDanTuoiMs"/> → 400 <c>observed-age</c>. Không có → hành vi cũ y nguyên.</item>
/// <item><see cref="KeepDeboostedFlags"/> (tuỳ chọn, mọi phần của lượt): <c>true</c> = danh sách "Hạn chế hiển thị" KHÔNG đọc đủ lượt này ⇒ SP đang bán (live) mà lượt này không kèm cờ <c>deboosted</c> thì Hub GIỮ cờ + lý do / hạn cũ (không xoá);
/// không có / false = danh sách đã đọc đủ (hoặc extension cũ) ⇒ ghi đè như thường: thiếu cờ nghĩa là hết bị hạn chế.</item>
/// </list></summary>
public sealed record SellerShopSyncRequest(string? SyncId, int Part, bool Final, string? ShopName, long? ShopUserId,
    List<string>? CompleteStatuses, List<SellerShopProductItem?>? Items, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ObservedAgeMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? KeepDeboostedFlags = null);   // null ⇒ KHÔNG ghi khoá (body y hệt bản cũ / hub-client.js)

/// <summary>Kết quả một phần <c>sync</c>. <see cref="Upserted"/> = số SP đã ghi (sau khử trùng itemId trong phần); <see cref="Finalized"/> =
/// lượt đã chốt (chỉ phần cuối); <see cref="Gone"/> = số SP vừa bị đánh dấu mất lúc chốt; <see cref="Counts"/> = số SP còn trên shop theo
/// trạng thái sau khi chốt (null nếu chưa chốt). <see cref="Skipped"/> = số SP bị BỎ QUA vì <see cref="SellerShopSyncRequest.ObservedAgeMs"/> (0 nếu không có SP nào / không gửi tuổi);
/// <c>null</c> = Hub KHÔNG gửi trường này (Hub cũ chưa có luật chống sống lại SP vừa xoá — vòng sửa 2, C7: app ghi log để người dùng biết cần cập nhật Hub).</summary>
public sealed record SellerShopSyncResponse(string SyncId, int Part, int Upserted, bool Finalized, int Gone,
    Dictionary<string, long>? Counts, int? Skipped = null);

/// <summary>Body POST <see cref="HubRoutes.SellerShops"/>/{shopId}/doc-dan-chot — lệnh CHỐT riêng của "đọc dần" (KHÔNG dùng <c>final</c> của <c>sync</c>): đánh mất theo DANH SÁCH id đích danh
/// và ghi <c>last_sync_at = asOf</c> với <c>asOf = now() − AsOfAgeMs</c> (TUỔI của lúc lượt đọc BẮT ĐẦU, đo bằng đồng hồ của app; Hub tính bằng đồng hồ của Hub nên lệch đồng hồ không ảnh hưởng; sai tuổi → 400 <c>as-of</c>).
/// <see cref="SyncId"/>: mã lệnh chốt (gửi lại vì mất phản hồi cùng mã = thành công như lần đầu, không ghi gì thêm);
/// <see cref="GoneIds"/>: SP đã kiểm "không còn" đủ luật — Hub chỉ đánh mất SP còn (chưa mất), thuộc <see cref="CompleteStatuses"/> và <c>synced_at</c> trước asOf
/// (SP ai đó vừa đồng bộ sau asOf thì không đánh); <see cref="CompleteStatuses"/>: các trạng thái đã quét đủ (ghi vào <c>last_complete_statuses</c>).</summary>
public sealed record SellerShopDocDanChotRequest(string? SyncId, long? AsOfAgeMs, List<long>? GoneIds, List<string>? CompleteStatuses);

/// <summary>Kết quả lệnh chốt đọc dần: <see cref="Finalized"/> luôn true khi thành công; <see cref="Gone"/> = số SP vừa bị đánh mất (0 khi gửi lại cùng <c>syncId</c>);
/// <see cref="Counts"/> = số SP còn theo trạng thái sau khi chốt.</summary>
public sealed record SellerShopDocDanChotResponse(string SyncId, bool Finalized, int Gone, Dictionary<string, long>? Counts);

/// <summary>Kết cục lệnh chốt đọc dần phía CLIENT (<c>HubClient.ChotDocDanSellerShopAsync</c>): <see cref="ThanhCong"/> (finalized); <see cref="HubMoiHon"/> (409 hub-newer); <see cref="ShopChuaCo"/> (404 shop-unknown);
/// <see cref="HubChuaHoTro"/> = Hub CHƯA deploy lệnh này (404 / 405 / 501 không kèm mã lỗi của lệnh, hoặc body 2xx không phải JSON của lệnh).</summary>
public enum SellerShopDocDanChotKetCuc { ThanhCong, HubMoiHon, ShopChuaCo, HubChuaHoTro }

/// <summary><see cref="PhanHoi"/> khi <see cref="SellerShopDocDanChotKetCuc.ThanhCong"/>; <see cref="MocHub"/> = <c>lastSyncAt</c> của Hub khi <see cref="SellerShopDocDanChotKetCuc.HubMoiHon"/>.</summary>
public sealed record SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc KetCuc, SellerShopDocDanChotResponse? PhanHoi = null, DateTimeOffset? MocHub = null);

/// <summary>Mã lỗi (<c>error</c> trong body) của lệnh chốt đọc dần: 404 <see cref="ShopUnknown"/> (shop chưa có dòng nào trên Hub — chưa đẩy gì), 409 <see cref="HubNewer"/>
/// (kèm <c>lastSyncAt</c>: Hub đã có lượt đồng bộ MỚI HƠN <c>asOf</c> — Product Man / máy khác; không ghi gì), 400 <c>sync-id</c> / <c>as-of</c> (tuổi âm / quá <see cref="SellerShopLimits.MaxDocDanTuoiMs"/>) / <c>gone-ids</c> /
/// <c>too-many-gone-ids</c> / <c>complete-statuses</c>.</summary>
public static class SellerShopDocDanChotErrors
{
    public const string ShopUnknown = "shop-unknown";
    public const string HubNewer = "hub-newer";
}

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
    DateTimeOffset? CreatedAt = null, DateTimeOffset? ModifiedAt = null, DateTimeOffset? FirstSeenAt = null,
    string? ViolationType = null, string? ViolationKind = null, string? ViolationReason = null, DateTimeOffset? ViolationDeadline = null);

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

/// <summary>Một shop bên app check đơn (bảng <c>shops</c> của Hub) — ứng viên cho ô ghép. Id / tên / username; không có mật khẩu, cookie, proxy.
/// <see cref="ProductCount"/> / <see cref="ProductLimit"/> / <see cref="ProductCountAt"/> = số SP đang đăng + hạn mức mà app check đơn đọc từ Shopee (get_product_count_limit)
/// rồi báo lên Hub, và giờ (UTC) app ĐỌC; null = chưa shop nào báo (Hub cũ / app check đơn cũ). Mặc định null để client cũ + test dựng bản ghi 3 tham số vẫn chạy.</summary>
public sealed record SellerShopOrdersShop(long Id, string Name, string? Username,
    int? ProductCount = null, int? ProductLimit = null, DateTimeOffset? ProductCountAt = null, DateTimeOffset? LastVisitAt = null)
{
    /// <summary>App check đơn có ghé shop này gần đây (<see cref="SellerShopLimits.OrdersShopActiveHours"/>) không — tức shop đang nằm trong vòng và sẽ tự xoá SP theo yêu cầu. null = chưa báo lần nào.</summary>
    public bool DangTrongVong(DateTimeOffset now) => SellerShopOrdersShopRules.DangTrongVong(LastVisitAt, now);
}

/// <summary>Luật thuần "shop check đơn đang trong vòng" (Product Man chọn đường xoá tự động hay mở shop xoá bằng extension).</summary>
public static class SellerShopOrdersShopRules
{
    public static bool DangTrongVong(DateTimeOffset? lastVisitAt, DateTimeOffset now)
        => lastVisitAt is { } v && now - v <= TimeSpan.FromHours(SellerShopLimits.OrdersShopActiveHours) && v - now <= TimeSpan.FromHours(1);
}

/// <summary>Kết quả GET <see cref="HubRoutes.SellerShopOrdersShops"/>.</summary>
public sealed record SellerShopOrdersShopListResponse(List<SellerShopOrdersShop> Shops);

/// <summary>Một shop Check Đơn cần báo Hub ẩn khỏi danh bạ <c>shops</c> (giữ nguyên lịch sử đơn).</summary>
public sealed record SellerShopPruneItem(string ShopLogin);

/// <summary>Body POST <see cref="HubRoutes.SellerShopOrdersShopsPrune"/>.</summary>
public sealed record SellerShopPruneRequest(string? AccountLogin, List<SellerShopPruneItem> Shops);

/// <summary>Kết quả POST <see cref="HubRoutes.SellerShopOrdersShopsPrune"/>.</summary>
public sealed record SellerShopPruneResponse(int DeletedOrdersShops);

/// <summary>Kết quả DELETE <see cref="HubRoutes.SellerShops"/>/{shopId}.</summary>
public sealed record SellerShopDeleteShopResponse(long ShopId, bool Deleted);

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

/// <summary>Kết quả GET sales. <see cref="OrdersShopId"/> = shop check đơn đã ghép; <see cref="OrdersFrom"/> = giờ đơn
/// SỚM nhất Hub có của shop đó (mọi đơn kể cả huỷ; null = chưa có đơn nào) — để app cảnh báo "dữ liệu đơn mới có từ …". <see cref="OrdersTo"/> (vòng sửa 3) = giờ đơn KHÔNG huỷ MỚI nhất mà giờ &lt;= giờ Hub
/// (đơn huỷ và đơn mang giờ tương lai bị bỏ qua; null = không có đơn nào như vậy) — để cảnh báo "đơn dừng từ …" (<c>stale-orders</c>). <see cref="LastPushAt"/> = lần gần nhất Hub NHẬN đơn của shop check đơn: Hub không có mốc đẩy riêng theo shop nên dùng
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

// ── GĐ15 đợt 2 "Shopee Product Man": yêu cầu xoá SP đang hoạt động trên Shopee (app tạo → extension xoá trên Seller Centre → báo kết quả) ──

/// <summary>Trạng thái của một yêu cầu xoá. Mỗi shop chỉ có MỘT yêu cầu <see cref="Pending"/>; tạo yêu cầu mới thì yêu cầu <see cref="Pending"/> cũ
/// thành <see cref="Cancelled"/>.</summary>
public static class SellerShopDeleteStatuses
{
    public const string Pending = "pending";
    public const string Done = "done";
    public const string Cancelled = "cancelled";

    /// <summary>Extension đã GỬI lệnh xoá nhưng không đọc lại được danh sách để xác nhận (<c>verified=false</c> ở <c>result</c>): chưa biết SP nào đã mất, Hub KHÔNG
    /// gỡ dòng nào. Không tính là <see cref="Pending"/> (tạo yêu cầu mới vẫn được). Extension xác nhận lại bằng <c>GET delete-requests/unconfirmed</c> rồi báo <c>verified=true</c>.</summary>
    public const string Unconfirmed = "unconfirmed";
}

/// <summary>Loại cảnh báo dữ liệu đơn mà Hub tự tính lại (<see cref="SellerShopDeleteWarning.Kind"/>) — cùng ngưỡng với <c>LocSpKhongBanDuoc.CanhBaoDuLieuCoLoai</c> của app.
/// MỌI cảnh báo đều chặn tạo / giao yêu cầu xoá (không có ngoại lệ).</summary>
public static class SellerShopDeleteWarningKinds
{
    /// <summary>Đơn của shop check đơn chưa phủ hết N ngày (hoặc chưa có đơn nào).</summary>
    public const string Coverage = "coverage";

    /// <summary>Shop check đơn lâu (&gt; 3 ngày) không đẩy đơn lên Hub.</summary>
    public const string StalePush = "stale-push";

    /// <summary>Khoảng trống dài nhất (<see cref="SellerShopSalesResponse.LongestGap"/>: đầu cửa sổ → đơn → … → bây giờ) &gt; 7 ngày.</summary>
    public const string OrderGap = "order-gap";

    /// <summary>Đơn KHÔNG huỷ MỚI nhất có giờ &lt;= bây giờ (<see cref="SellerShopSalesResponse.OrdersTo"/>) cách bây giờ &gt; 7 ngày — kể cả khi <c>LastPushAt</c> tươi vì đơn cũ được đẩy lại.</summary>
    public const string StaleOrders = "stale-orders";

    /// <summary>KHÔNG có đơn không huỷ nào trong cả N ngày.</summary>
    public const string NoOrdersInWindow = "no-orders-in-window";

    /// <summary>Tỉ lệ đơn khớp SP thấp / không đơn nào khớp / quá ít đơn để xác nhận ghép đúng shop.</summary>
    public const string LowMatch = "low-match";

    /// <summary>Shop check đơn này đang ghép với từ 2 shop bán trở lên.</summary>
    public const string SharedOrdersShop = "shared-orders-shop";
}

/// <summary>Một cảnh báo dữ liệu trong 409 <c>sales-data-warning</c> (<c>{error, warnings:[{kind, text}]}</c>): <see cref="Kind"/> = <see cref="SellerShopDeleteWarningKinds"/>,
/// <see cref="Text"/> = chữ cho người đọc.</summary>
public sealed record SellerShopDeleteWarning(string Kind, string Text);

/// <summary>Lý do một SP bị loại khỏi yêu cầu xoá (<see cref="SellerShopDeleteExcluded.Reason"/>) — luật "còn đủ điều kiện xoá" của Hub.</summary>
public static class SellerShopDeleteReasons
{
    /// <summary>Không còn dòng nào của SP trong shop.</summary>
    public const string NotFound = "not-found";

    /// <summary>SP đã mất (<c>gone_at</c> khác null).</summary>
    public const string Gone = "gone";

    /// <summary>Trạng thái khác <see cref="SellerShopStatuses.Live"/>.</summary>
    public const string NotLive = "not-live";

    /// <summary>SP không có SKU định danh được (<see cref="SellerShopSaleItem.NoSku"/>) — không biết bán hay chưa.</summary>
    public const string NoSku = "no-sku";

    /// <summary>Tên SP không chứa đúng <c>parent_sku</c> (<see cref="SellerShopSaleItem.NameSkuMismatch"/>) — đơn không khớp được.</summary>
    public const string SkuMismatch = "sku-mismatch";

    /// <summary>Có đơn nhưng Hub không có giờ của đơn nào.</summary>
    public const string SoldUnknownTime = "sold-unknown-time";

    /// <summary>Có đơn (không huỷ) trong <c>Days</c> ngày gần nhất.</summary>
    public const string SoldRecently = "sold-recently";

    /// <summary>"Về app" (<c>first_seen_at</c>) không rõ hoặc chưa đủ <c>Days</c> ngày.</summary>
    public const string TooNew = "too-new";
}

/// <summary>Chế độ của một yêu cầu xoá (đợt 2b, cột <c>mode</c>). <see cref="Unsold"/> = đường lọc "không bán được" của đợt 2 (cần ghép shop check đơn, Hub đọc sales, mọi chốt dữ liệu,
/// <see cref="SellerShopLimits.MinDeleteDays"/>…). <see cref="Manual"/> = xoá thủ công, KHÔNG qua lọc: không cần ghép shop, Hub không đọc sales / không kiểm cảnh báo dữ liệu / không kiểm Days
/// (Days = 0); vẫn kiểm id thuộc shop, SP còn đang hoạt động và chưa mất, ≤ <see cref="SellerShopLimits.MaxDeleteItems"/>, không trùng, hạn 24 giờ (trừ yêu cầu autoDelete), một pending mỗi shop.</summary>
public static class SellerShopDeleteModes
{
    public const string Unsold = "unsold";
    public const string Manual = "manual";
}

/// <summary>Body POST <see cref="HubRoutes.SellerShops"/>/{shopId}/delete-requests: <see cref="ItemIds"/> (1..<see cref="SellerShopLimits.MaxDeleteItems"/>,
/// không trùng, đều thuộc shop) + <see cref="Days"/> (1..<see cref="SellerShopLimits.MaxSalesWindowDays"/>) = số ngày "không bán được" mà app đang lọc.
/// <see cref="Mode"/> = <see cref="SellerShopDeleteModes"/>: null / thiếu = <see cref="SellerShopDeleteModes.Unsold"/> (app cũ); mode lạ → 400 <c>mode</c>. Với <see cref="SellerShopDeleteModes.Manual"/> Hub bỏ qua <see cref="Days"/> (lưu 0).</summary>
public sealed record SellerShopDeleteCreateRequest(IReadOnlyList<long> ItemIds, int Days, string? Mode = null, int? ConfirmedCount = null, bool MergeWithPending = false, bool? AutoDelete = null);

/// <summary>Luật thuần của GỘP yêu cầu xoá (<see cref="SellerShopDeleteCreateRequest.MergeWithPending"/>): <c>ItemIds</c> của body là phần MỚI; Hub gộp với các SP CÒN LẠI (chưa có kết quả) của yêu cầu <c>pending</c> đang chờ
/// (trùng id chỉ tính một lần). <c>ConfirmedCount</c> PHẢI bằng đúng số SP của tập đã gộp (người dùng gõ TỔNG); sai ⇒ 400 <c>confirmed-count</c> kèm <c>expected</c>.</summary>
public static class SellerShopDeleteMerge
{
    /// <summary>Tập id gộp: phần mới rồi tới phần còn lại, bỏ trùng, giữ thứ tự.</summary>
    public static List<long> Gop(IEnumerable<long> moi, IEnumerable<long> conLai) => moi.Concat(conLai).Distinct().ToList();
}

/// <summary>Một yêu cầu xoá. <see cref="RequestedCount"/> = số SP ĐÃ LƯU trong yêu cầu (đã qua luật lọc lại của Hub); <see cref="ExcludedCount"/> = số SP
/// app gửi lên mà Hub loại lúc tạo (tổng app đã gửi = hai số cộng lại). <see cref="FinishedAt"/> / <see cref="DeletedCount"/> /
/// <see cref="NotDeletedCount"/> / <see cref="Stopped"/> / <see cref="Message"/> có khi yêu cầu đã huỷ hoặc extension đã báo kết quả; null khi chưa.
/// <see cref="AttemptedCount"/> = số SP extension đã GỬI lệnh xoá mà chưa xác nhận được (outcome <c>attempted</c>; chỉ có nghĩa với trạng thái <c>unconfirmed</c>).
/// <see cref="Mode"/> = <see cref="SellerShopDeleteModes"/> của yêu cầu (hàng cũ = <c>unsold</c>). Xoá theo phần (check đơn báo <c>/progress</c> từng lô): <see cref="DoneCount"/> = số SP đã có kết quả <c>deleted</c>,
/// <see cref="RemainingCount"/> = số SP CHƯA có kết quả nào (còn phải xoá), <see cref="ProgressAt"/> = lần báo tiến độ gần nhất (không còn hạn 24 giờ).</summary>
public sealed record SellerShopDeleteRequestInfo(long RequestId, long ShopId, string Status, DateTimeOffset CreatedAt, int Days,
    int RequestedCount, int ExcludedCount, DateTimeOffset? FinishedAt, int? DeletedCount, int? NotDeletedCount, bool? Stopped, string? Message,
    int? AttemptedCount = null, string Mode = SellerShopDeleteModes.Unsold, int? ConfirmedCount = null, string? ClaimedBy = null, DateTimeOffset? ClaimUntil = null,
    int? DoneCount = null, int? RemainingCount = null, DateTimeOffset? ProgressAt = null, bool AutoDelete = false);

/// <summary>Body <c>GET pending-delete-requests</c> (<see cref="HubRoutes.SellerShopPendingDeleteRequests"/>, 2026-12-11): mọi yêu cầu xoá <c>pending</c> của mọi shop, cũ nhất trước. Product Man tự xoá chỉ lấy yêu cầu có <see cref="SellerShopDeleteRequestInfo.ConfirmedCount"/> &gt; 0.</summary>
public sealed record SellerShopPendingDeleteListResponse(List<SellerShopDeleteRequestInfo> Requests);

/// <summary>Luật thuần quanh số người dùng ĐÃ GÕ xác nhận (<c>ConfirmedCount</c>) và lease (claim) của yêu cầu xoá.</summary>
public static class SellerShopDeleteConfirm
{
    /// <summary>Số gõ hợp lệ khi tạo yêu cầu: dương và bằng đúng số SP gửi lên.</summary>
    public static bool GoDung(int? confirmedCount, int soSp) => confirmedCount is { } n && n > 0 && n == soSp;

    /// <summary>Bên tự động chỉ được xoá khi có số đã gõ và số SP còn đủ điều kiện KHÔNG vượt số đó (không bao giờ xoá nhiều hơn người dùng đã gõ).</summary>
    public static bool DuocXoaTuDong(int? confirmedCount, int soSpConDuDieuKien) => confirmedCount is { } n && n > 0 && soSpConDuDieuKien > 0 && soSpConDuDieuKien <= n;

    /// <summary>Yêu cầu đang bị một bên KHÁC giữ chỗ (lease còn hạn)?</summary>
    public static bool BiBenKhacGiu(string? claimedBy, DateTimeOffset? claimUntil, string? executor, DateTimeOffset now)
        => !string.IsNullOrEmpty(claimedBy) && claimUntil is { } u && u > now && !string.Equals(claimedBy, executor, StringComparison.Ordinal);
}

/// <summary>Mã lỗi (<c>error</c>) của đường nhận / báo kết quả xoá khi bị bên khác giữ chỗ.</summary>
public static class SellerShopDeleteErrors
{
    public const string Claimed = "delete-request-claimed";
}

/// <summary>Body POST <c>delete-requests/{id}/claim</c>: <see cref="Executor"/> = tên bên thực thi (vd <c>orders:MAY1</c>, <c>seller-sync:abc</c>), <see cref="LeaseMinutes"/> = hạn giữ chỗ (null = mặc định, kẹp [1..<see cref="SellerShopLimits.MaxDeleteClaimMinutes"/>]).
/// Cùng executor gọi lại = gia hạn.</summary>
public sealed record SellerShopDeleteClaimRequest(string? Executor, int? LeaseMinutes = null);

/// <summary>Kết quả claim thành công: bên thực thi + lúc hết hạn giữ chỗ.</summary>
public sealed record SellerShopDeleteClaimResponse(string Executor, DateTimeOffset ClaimUntil);

/// <summary>Một SP của yêu cầu xoá (cho extension hiển thị): itemId + SKU + tên.</summary>
public sealed record SellerShopDeleteItem(long ItemId, string? Sku, string? Name);

/// <summary>SP bị loại kèm lý do (<see cref="SellerShopDeleteReasons"/>).</summary>
public sealed record SellerShopDeleteExcluded(long ItemId, string Reason);

/// <summary>Kết quả GET <c>delete-requests/pending</c>: Hub LỌC LẠI ngay lúc gọi (cùng luật lúc tạo) — <see cref="Items"/> = SP còn đủ điều kiện xoá,
/// <see cref="Excluded"/> = SP bị loại kèm lý do (vd vừa có đơn mới). Extension chỉ được xoá SP nằm trong <see cref="Items"/>.
/// <see cref="Mode"/> = <see cref="SellerShopDeleteModes"/> của yêu cầu — extension ghi rõ "xoá THỦ CÔNG" khác "xoá SP không bán được"; mode lạ → từ chối, không xoá.</summary>
public sealed record SellerShopDeletePending(long RequestId, long ShopId, DateTimeOffset CreatedAt, int Days,
    IReadOnlyList<SellerShopDeleteItem> Items, IReadOnlyList<SellerShopDeleteExcluded> Excluded, string Mode = SellerShopDeleteModes.Unsold, int? ConfirmedCount = null, bool AutoDelete = false);

/// <summary>Body POST <c>delete-requests/{id}/result</c>. <see cref="Verified"/>=true: extension đã ĐỌC LẠI đủ danh sách và báo SP nào đã xoá thật (<see cref="DeletedItemIds"/>) /
/// chưa xoá (<see cref="NotDeletedItemIds"/>); Hub gỡ dòng của SP đã xoá, yêu cầu → <c>done</c>. <see cref="Verified"/>=false (mặc định — thiếu cờ coi như false, phía an toàn):
/// extension ĐÃ GỬI lệnh xoá cho <see cref="AttemptedItemIds"/> nhưng không xác nhận được kết quả; Hub chỉ ghi outcome <c>attempted</c>, yêu cầu → <c>unconfirmed</c>,
/// KHÔNG gỡ dòng nào (hai danh sách Deleted / NotDeleted bị bỏ qua). Id nằm ở cả Deleted và NotDeleted → 400. Id ngoài yêu cầu bị bỏ qua
/// (đếm ở <see cref="SellerShopDeleteResultResponse.IgnoredNotInRequest"/>). Nhận khi yêu cầu đang pending / unconfirmed / cancelled.</summary>
public sealed record SellerShopDeleteResultRequest(IReadOnlyList<long> DeletedItemIds, IReadOnlyList<long> NotDeletedItemIds,
    bool Stopped, string? Message, IReadOnlyList<long>? AttemptedItemIds = null, bool Verified = false, string? Executor = null);

/// <summary>Kết quả GET <c>delete-requests/unconfirmed</c>: yêu cầu <c>unconfirmed</c> gần nhất của shop + các id extension đã gửi lệnh xoá (outcome <c>attempted</c>)
/// — extension đọc lại live + bản nháp để xác nhận từng id, rồi báo <c>verified=true</c>. 404 <c>no-unconfirmed-delete-request</c> nếu không có.</summary>
public sealed record SellerShopDeleteUnconfirmed(long RequestId, long ShopId, DateTimeOffset CreatedAt, IReadOnlyList<long> AttemptedItemIds);

/// <summary>Body POST <c>delete-requests/{id}/progress</c> — check đơn báo kết quả TỪNG LÔ khi xoá dần qua nhiều lượt ghé. Chỉ nhận khi yêu cầu <c>pending</c> và bên gọi không bị bên khác giữ chỗ (cùng luật 409 như <c>result</c>).
/// <see cref="DeletedItemIds"/> = đã xoá (Hub gỡ dòng SP + ghi <c>removed_at</c>); <see cref="NotDeletedItemIds"/> = chắc chắn chưa xoá (Shopee từ chối rõ / SP không còn đang bán); <see cref="AttemptedItemIds"/> = đã gửi lệnh
/// nhưng không rõ kết quả (đường xác nhận lại xử lý). KHÔNG đổi status trừ khi mọi SP đã có kết quả: khi đó Hub tự chốt <c>done</c> (không còn <c>attempted</c>) hoặc <c>unconfirmed</c> (còn). Không đè kết quả cuối đã có
/// (chỉ <c>attempted</c> / chưa có → kết quả mới). Id ngoài yêu cầu bị bỏ qua; id ở cả Deleted và NotDeleted → 400.</summary>
public sealed record SellerShopDeleteProgressRequest(IReadOnlyList<long>? DeletedItemIds, IReadOnlyList<long>? NotDeletedItemIds, IReadOnlyList<long>? AttemptedItemIds, string? Executor = null);

/// <summary>Kết quả POST progress: <see cref="Removed"/> = số dòng SP Hub đã gỡ; <see cref="IgnoredNotInRequest"/> = id không thuộc yêu cầu; <see cref="Status"/> = trạng thái yêu cầu SAU khi ghi (<c>pending</c> / <c>done</c> / <c>unconfirmed</c>);
/// <see cref="RemainingCount"/> = số SP còn chưa có kết quả.</summary>
public sealed record SellerShopDeleteProgressResponse(int Removed, int IgnoredNotInRequest, string Status, int RemainingCount);

/// <summary>Kết quả POST result: <see cref="Removed"/> = số dòng SP Hub đã gỡ hẳn khỏi danh sách shop; <see cref="IgnoredNotInRequest"/> = số id
/// báo lên mà không thuộc yêu cầu.</summary>
public sealed record SellerShopDeleteResultResponse(int Removed, int IgnoredNotInRequest);
