namespace Shopee.Suite.Services;

/// <summary>
/// Cổng chặn việc tự khởi động lại app để cập nhật khi một module còn việc dở (Product Man: thay đổi chưa lưu / đang xuất Excel).
/// Hai luật khác nhau:
/// <list type="bullet">
/// <item><b>Lệnh update do Hub đẩy / tự động</b> — KHÔNG có người ngồi trả lời: <see cref="RemoteBlockReason"/> khác null → HOÃN (không ack, không persist; Hub còn đẩy lại ~12 giây một lần nên tự thử lại tới khi hết việc dở).</item>
/// <item><b>Người dùng bấm "Cập nhật &amp; khởi động lại"</b> — hỏi như lúc đóng app (<see cref="UserMayProceed"/>): Có = lưu rồi đi, Không = bỏ thay đổi rồi đi, Huỷ = không cập nhật.</item>
/// </list>
/// Module đăng ký hai hàm ở shell; không đăng ký = không chặn (VM lẻ / test).
/// </summary>
public static class UpdateGate
{
    /// <summary>Gọi từ luồng nền: lý do phải hoãn cập nhật tự động; null = được.</summary>
    public static Func<string?>? RemoteBlocker { get; set; }

    /// <summary>Gọi trên UI thread khi người dùng chủ động cập nhật: false = huỷ cập nhật.</summary>
    public static Func<bool>? UserConfirm { get; set; }

    /// <summary>Bắn khi trạng thái hoãn đổi: chuỗi = đang hoãn vì lý do này, null = hết hoãn. (Có thể bắn từ luồng nền.)</summary>
    public static event Action<string?>? DeferChanged;

    public static string? RemoteBlockReason()
    {
        try { return RemoteBlocker?.Invoke(); }
        catch { return null; }   // bộ kiểm hỏng không được chặn cập nhật vĩnh viễn
    }

    public static bool UserMayProceed()
    {
        try { return UserConfirm?.Invoke() ?? true; }
        catch { return false; }   // hỏi hỏng → thà không cập nhật còn hơn mất thay đổi chưa lưu
    }

    public static void ReportDeferred(string? reason)
    {
        try { DeferChanged?.Invoke(reason); } catch { /* người nghe hỏng */ }
    }
}
