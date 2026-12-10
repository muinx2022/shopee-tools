namespace Shopee.Suite.Services;

/// <summary>Nhánh xử lý một lỗi UI. Hàm chọn nhánh không mở cửa sổ và không ghi log.</summary>
internal enum UiErrorAction
{
    /// <summary>Chỉ log. Không popup, không đóng app.</summary>
    Ignore,

    /// <summary>Log và một popup.</summary>
    Notify,

    /// <summary>Luồng vẽ đã chết. Log một lần rồi đóng app, không popup.</summary>
    Shutdown,

    /// <summary>Lỗi ném trong lượt layout/render (MediaContext / ContextLayoutManager / nạp template XAML). KHÔNG popup (hộp thoại modal bơm lại layout → vòng lặp vô hạn);
    /// log có chặn lặp + shell thay tab hỏng bằng bảng báo lỗi.</summary>
    LayoutFailure,
}

/// <summary>
/// Luật thuần cho lỗi UI. HRESULT <c>0x88980406</c> (UCEERR_RENDERTHREADFAILURE) thắng mọi nhánh khác,
/// kể cả khi đang ở trong handler: lần đầu phải đóng app. Cờ handler chỉ chặn popup sinh ra từ chính popup.
/// Cùng luật với Workspace; hai project không dùng chung file.
/// </summary>
internal static class UiErrorPolicy
{
    /// <summary>MIL/DWM: kênh vẽ không đồng bộ được vì luồng render đã chết.</summary>
    internal const int RenderThreadFailureHResult = unchecked((int)0x88980406);

    internal static UiErrorAction Decide(Exception? ex, bool inHandler)
    {
        if (HasRenderThreadFailure(ex)) return UiErrorAction.Shutdown;
        if (IsLayoutFailure(ex)) return UiErrorAction.LayoutFailure;   // trước cờ inHandler: lỗi layout hay sinh ra chính trong nested pump của hộp thoại
        if (inHandler) return UiErrorAction.Ignore;
        if (IsBenignTeardown(ex)) return UiErrorAction.Ignore;
        return UiErrorAction.Notify;
    }

    /// <summary>Dấu vết stack của lượt layout/render và của việc nạp template XAML.</summary>
    private static readonly string[] LayoutMarkers = ["MS.Internal.MediaContext", "System.Windows.Media.MediaContext", "ContextLayoutManager", "LoadTemplateXaml", "FrameworkTemplate.LoadContent"];

    internal static bool IsLayoutFailure(Exception? ex)
    {
        for (var cur = ex; cur is not null; cur = cur.InnerException)
        {
            var stack = cur.StackTrace;
            if (string.IsNullOrEmpty(stack)) continue;
            foreach (var m in LayoutMarkers)
                if (stack.Contains(m, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool HasRenderThreadFailure(Exception? ex)
    {
        for (var cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur.HResult == RenderThreadFailureHResult) return true;
        }
        return false;
    }

    private static bool IsBenignTeardown(Exception? ex)
    {
        for (var cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur is ObjectDisposedException or OperationCanceledException)
                return true;
            if ((cur.Message ?? "").Contains("CancellationTokenSource has been disposed", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
