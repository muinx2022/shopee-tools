namespace Shopee.Core.Coordination;

/// <summary>
/// Đích gửi ACK tiến trình/kết quả tự-update app về Hub. Lệnh update đi tới SUẤT làm
/// việc (xem <see cref="MachineSlots"/>) và ack phải mang <c>machine_id</c> của ĐÚNG suất đã nhận lệnh:
/// suất đơn hàng ack qua <see cref="OrdersSlotHeartbeat"/>. Tách interface để bộ xử lý lệnh
/// update phía app (RemoteUpdateService) không phụ thuộc lớp cụ thể.
/// </summary>
public interface IUpdateAckSink
{
    /// <summary>Ack 1 trạng thái update. true = gửi được; false = offline/lỗi mạng (Hub GIỮ cờ lệnh → nhịp sau
    /// lệnh lại về, handler dedup xử tiếp).</summary>
    Task<bool> TryAckUpdateAsync(string status);
}
