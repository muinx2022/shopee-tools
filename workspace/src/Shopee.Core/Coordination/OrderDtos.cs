namespace Shopee.Core.Coordination;

/// <summary>
/// Một đơn hàng client đẩy lên hub (POST /api/orders/push). MIRROR <c>SyncedOrder</c> của module đơn Shopee
/// (orders/XuLyDonShopee.Core/Models/SyncedOrder.cs) để client map 1-1, khỏi lệch field. Class (không record)
/// + property settable để JSON bind khoan dung (field thiếu → giá trị mặc định).
/// </summary>
public sealed class OrderPushItem
{
    /// <summary>Mã đơn hàng (vd "260716T6NPV58S"). KHÓA upsert cùng shop.</summary>
    public string OrderSn { get; set; } = string.Empty;
    public string? ShopeeOrderId { get; set; }
    public string? BuyerUsername { get; set; }
    /// <summary>Mảng JSON các sản phẩm {name, variation, amount, image}.</summary>
    public string ItemsJson { get; set; } = "[]";
    public int ItemCount { get; set; }
    public string? ItemSummary { get; set; }
    public string? Sku { get; set; }
    public long? TotalPrice { get; set; }
    public string? TotalPriceText { get; set; }
    public long? FinalAmount { get; set; }
    public string? FinalAmountText { get; set; }
    public string? PaymentMethod { get; set; }
    public string? Status { get; set; }
    public string? StatusDescription { get; set; }
    public string? CancelReason { get; set; }
    public string? Channel { get; set; }
    public string? Carrier { get; set; }
    public string? TrackingNumber { get; set; }

    /// <summary>Mã yêu cầu trả hàng khớp đơn (cột "Đơn trả hàng"), client đọc ở trang "Trả hàng/Hoàn tiền/Hủy"
    /// cuối flow shop. NULL = client chưa đọc được / đơn không có yêu cầu trả hàng — hub GIỮ giá trị đang có
    /// (COALESCE), bên rỗng KHÔNG đè bên có.</summary>
    public string? ReturnRequestCode { get; set; }

    /// <summary>Thời điểm máy client "chuẩn bị hàng" xong đơn này — ISO-8601 UTC. NULL = chưa/không biết (đơn
    /// arrange TRƯỚC bản này). Hub GIỮ giá trị đang có khi đơn đẩy lại không kèm (COALESCE) — bên rỗng không đè
    /// bên có, và máy khác đẩy lại KHÔNG ghi đè mốc của máy đã chuẩn bị.</summary>
    public string? PreparedAt { get; set; }

    /// <summary>Thời điểm máy client ghi nhận đơn LẦN ĐẦU (cột <c>orders.created_at</c>) — ISO-8601 UTC. Hub dùng làm
    /// <c>first_seen_at</c> lúc INSERT để thống kê dùng chung đếm đơn theo lúc đơn XUẤT HIỆN, không phải lúc hub NHẬN
    /// gói (đẩy bù sau khi hub offline / gói bay qua nửa đêm thì hai mốc rơi khác ngày).
    /// <para><b>TÙY CHỌN</b> — client CŨ không gửi field này vẫn hợp lệ: NULL → hub lùi về giờ nhận như trước. Vì thế
    /// deploy hub TRƯỚC, release client SAU.</para></summary>
    public string? CreatedAt { get; set; }

    /// <summary>Ngày <c>yyyy-MM-dd</c> theo GIỜ ĐỊA PHƯƠNG của máy đã chuẩn bị đơn — KHÓA NHÓM để hub đếm số đơn
    /// "chuẩn bị hàng" theo shop/ngày (GET /prepare-stats). Client tính SẴN nên hub KHÔNG cần biết múi giờ (mọi
    /// máy ở VN nhưng vẫn không hard-code offset ở hub). NULL đi cùng <see cref="PreparedAt"/> NULL.</summary>
    public string? PreparedDay { get; set; }
}

/// <summary>
/// Body POST /api/orders/push: client đẩy đơn đã sync của MỘT shop lên hub. Hub tự đăng ký shop theo
/// <see cref="ShopUsername"/> (client không cần biết id trên hub) — <see cref="ShopName"/> chỉ để hiển thị/
/// đặt tên shop khi tạo mới.
/// </summary>
public sealed class OrdersPushRequest
{
    /// <summary>Tài khoản đăng nhập shop (username/email/SĐT) — KHÓA đăng ký shop trên hub.</summary>
    public string ShopUsername { get; set; } = string.Empty;
    /// <summary>Tên hiển thị shop (tùy chọn). Trống → hub lấy tạm <see cref="ShopUsername"/> làm tên.</summary>
    public string? ShopName { get; set; }
    public List<OrderPushItem> Orders { get; set; } = [];
}

/// <summary>Body POST <see cref="HubRoutes.OrdersShopProductCount"/>: số SP đang đăng + hạn mức của một shop check đơn, như app ĐỌC được từ Shopee.
/// <see cref="ShopUsername"/> = CÙNG nhãn shop_login mà <see cref="OrdersPushRequest.ShopUsername"/> dùng. Trường null = lần đọc đó không có số ấy (Hub không ghi đè số đã có bằng null).
/// <see cref="ReadAt"/> = giờ app đọc (UTC); Hub bỏ qua báo CŨ hơn mốc đang lưu.</summary>
public sealed class OrdersShopProductCountRequest
{
    public string ShopUsername { get; set; } = string.Empty;
    public string? ShopName { get; set; }
    public int? ProductCount { get; set; }
    public int? ProductLimit { get; set; }
    public DateTimeOffset ReadAt { get; set; }
}

/// <summary>Body POST <see cref="HubRoutes.OrdersShopVisit"/>: app check đơn báo "vừa ghé (chạy xong thân flow) shop này" — Product Man dựa vào đó biết shop có đang trong vòng check đơn không
/// (<see cref="SellerShopOrdersShop.DangTrongVong"/>). <see cref="ShopUsername"/> = cùng nhãn shop_login của orders/push; <see cref="VisitedAt"/> = giờ ghé (UTC).</summary>
public sealed class OrdersShopVisitRequest
{
    public string ShopUsername { get; set; } = string.Empty;
    public string? ShopName { get; set; }
    public DateTimeOffset VisitedAt { get; set; }
}

/// <summary>Kết quả POST shop-product-count:<see cref="Applied"/> = false khi Hub bỏ qua (báo cũ hơn mốc lưu, hoặc cả hai số null).</summary>
public sealed record OrdersShopProductCountResult(bool Applied);

/// <summary>Kết quả upsert đơn: số đơn vừa thêm mới + số đơn cập nhật.</summary>
public sealed record OrdersPushResult(int Added, int Updated);

/// <summary>Một file phiếu PDF của một đơn client đẩy lên hub (POST /api/orders/slip). Class + property settable
/// để JSON bind khoan dung.</summary>
public sealed class SlipPushItem
{
    /// <summary>Mã đơn hàng — phải KHỚP đơn đã tồn tại trên hub (shop_id+order_sn).</summary>
    public string OrderSn { get; set; } = string.Empty;
    /// <summary>Nội dung file phiếu PDF mã hoá base64 (hub kiểm magic %PDF- + trần 5MB trước khi lưu).</summary>
    public string FileBase64 { get; set; } = string.Empty;
}

/// <summary>
/// Body POST /api/orders/slip: client đẩy MỘT LÔ (≤5) file phiếu của MỘT shop lên hub. Hub tự đăng ký/khớp
/// shop theo <see cref="ShopUsername"/> (như /api/orders/push). Mỗi phiếu: đơn phải đã có trên hub, nếu chưa →
/// hub báo per-item <c>missing</c>; base64/PDF/kích thước sai → per-item <c>errors</c>.
/// </summary>
public sealed class OrdersSlipPushRequest
{
    /// <summary>Tài khoản đăng nhập shop (username/email/SĐT) — KHÓA khớp shop trên hub (như /api/orders/push).</summary>
    public string ShopUsername { get; set; } = string.Empty;
    /// <summary>Tên hiển thị shop (tùy chọn).</summary>
    public string? ShopName { get; set; }
    public List<SlipPushItem> Slips { get; set; } = [];
}

/// <summary>Một phiếu bị lỗi khi lưu (base64 hỏng / không phải PDF / quá lớn / tên đơn không hợp lệ).</summary>
public sealed record SlipPushError(string OrderSn, string Error);

/// <summary>Kết quả lưu lô phiếu trên hub: <see cref="Saved"/> = số phiếu đã lưu; <see cref="Missing"/> = mã đơn
/// CHƯA có trên hub (client thử lại lượt sau); <see cref="Errors"/> = phiếu lỗi. Client suy ra tập ĐÃ LƯU =
/// (lô gửi) − Missing − Errors để đánh dấu đúng đơn.</summary>
public sealed record OrdersSlipPushResult(int Saved, List<string> Missing, List<SlipPushError> Errors);

/// <summary>Client báo sự kiện lên Hub (POST /api/orders/app-alert). Hub quyết định KÊNH webhook theo
/// <see cref="Kind"/> (chuỗi ASCII ổn định):
/// <list type="bullet">
/// <item><c>khong_dat_duoc_dia_chi</c> — kênh LỖI APP; <see cref="Detail"/> = tỉnh của địa chỉ định đặt.</item>
/// <item><c>don_tra</c> — kênh ĐƠN TRẢ (không phải lỗi app): mã yêu cầu trả hàng của các đơn ĐÃ bị dọn khỏi app
/// nên hub không thấy qua <c>orders/push</c>. <see cref="ShopName"/> = shop_login, <see cref="Detail"/> = các cặp
/// <c>SN=CODE</c> ngăn nhau bằng <c>;</c>.</item>
/// <item>Kind lạ (client mới hơn hub) — kênh LỖI APP, in nguyên Kind + Detail.</item>
/// </list></summary>
public sealed class OrdersAppAlertRequest
{
    public string Kind { get; set; } = "";
    public string? MachineName { get; set; }
    public string? AccountLabel { get; set; }
    public string? ShopName { get; set; }
    /// <summary>Chi tiết ngắn — ý nghĩa tuỳ <see cref="Kind"/> (xem bảng ở trên).</summary>
    public string? Detail { get; set; }
}

/// <summary>Body POST upsert/dismiss banner lỗi địa chỉ (khóa account_login + shop_login).</summary>
public sealed class OrdersPickupAlertRequest
{
    public string AccountLogin { get; set; } = "";
    public string ShopLogin { get; set; } = "";
    public string? Province { get; set; }
    /// <summary>KHÔNG DÙNG NỮA (client ≤ v1.7.18 còn gửi). Hub chốt trạng thái bằng <c>rev</c>, không so mốc
    /// thời gian — mốc do các máy có đồng hồ độc lập sinh ra nên đem so là đẻ ca banner kẹt / dismiss bị từ chối.</summary>
    public string? OccurredAt { get; set; }
}

/// <summary>Body trả về của POST upsert/dismiss — <see cref="Rev"/> là số hiệu bản ghi MỚI trên Hub.</summary>
public sealed class OrdersPickupAlertAck
{
    public long Rev { get; set; }
}

/// <summary>Một dòng GET /api/orders/pickup-alerts — <see cref="Dismissed"/> true = máy khác (hoặc máy này) đã bấm X.</summary>
public sealed class OrdersPickupAlertItem
{
    public string ShopLogin { get; set; } = "";
    public string Province { get; set; } = "";
    public bool Dismissed { get; set; }
    /// <summary>Số hiệu bản ghi trên Hub, tăng sau mỗi lần ghi. Client chỉ nghe Hub khi số này LỚN HƠN
    /// <c>hub_rev</c> nó đang giữ — thay cho việc so mốc thời gian giữa các máy.</summary>
    public long Rev { get; set; }

    /// <summary>
    /// ISO <c>created_at</c> / <c>dismissed_at</c> trên Hub. Client TỪ v1.7.19 KHÔNG dùng (merge theo
    /// <see cref="Rev"/>), nhưng Hub PHẢI tiếp tục trả về: client ≤ v1.7.18 merge bằng hai mốc này, thiếu là
    /// chúng rơi vào nhánh "Hub thiếu mốc → đẩy lại dismiss cũ" và dập chết banner của lỗi vừa phát hiện.
    /// Đừng bỏ khi trên fleet còn máy đời cũ.
    /// </summary>
    public string? CreatedAt { get; set; }

    /// <inheritdoc cref="CreatedAt"/>
    public string? DismissedAt { get; set; }
}
