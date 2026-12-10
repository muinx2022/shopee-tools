namespace Shopee.Core.Coordination;

/// <summary>
/// Hằng nhịp + hook LỆNH UPDATE app dùng chung cho nhịp sống của suất đơn hàng
/// (<see cref="OrdersSlotHeartbeat"/>). Trước đây hai thứ này nằm trong lớp điều phối workspace (đã gỡ cùng
/// BigSeller); giữ lại đúng phần suất đơn hàng còn cần.
/// </summary>
public static class HubUpdateHook
{
    /// <summary>Chu kỳ nhịp sống của máy trên Hub. Con số CHUẨN — đừng đặt số riêng ở nơi khác.</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(12);

    /// <summary>Hook lệnh UPDATE app do operator ra từ Hub. Suite gán lúc khởi động (về RemoteUpdateService);
    /// bắn từ <see cref="OrdersSlotHeartbeat"/> khi heartbeat mang lệnh — tham số 2 = chuỗi ISO lúc ra lệnh,
    /// handler dùng làm ID dedup (mỗi lệnh xử 1 lần). static vì nhịp chạy NỀN (không có context để bám);
    /// handler TỰ dedup + TỰ lo luồng, KHÔNG được block nhịp.</summary>
    public static Action<IUpdateAckSink, string>? UpdateRequested { get; set; }
}
