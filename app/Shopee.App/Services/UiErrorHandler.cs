namespace Shopee.Suite.Services;

/// <summary>
/// Xử lý lỗi UI của Suite (DispatcherUnhandledException + callback <see cref="UiThread"/>), tách khỏi App để test. Luật:
/// <list type="bullet">
/// <item>Lỗi NÉM TRONG LƯỢT LAYOUT/RENDER (<see cref="UiErrorAction.LayoutFailure"/>) KHÔNG BAO GIỜ mở hộp thoại: hộp thoại modal bơm lại layout của cửa sổ chính
/// → view hỏng ném lại → hộp thoại nữa… (đệ quy vô hạn → hết bộ nhớ). Chỉ log (có chặn lặp) + gọi <c>onLayoutFailure</c> để shell thay tab hỏng bằng bảng báo lỗi.</item>
/// <item>Không mở hộp thoại thứ hai khi một hộp đang mở (cờ độ sâu), và cùng chữ ký lỗi lặp trong <see cref="NotifyRepeatWindow"/> chỉ đếm, không mở lại.</item>
/// <item>0x88980406 (luồng vẽ chết): đóng app đúng một lần.</item>
/// </list>
/// </summary>
internal sealed class UiErrorHandler
{
    public static readonly TimeSpan NotifyRepeatWindow = TimeSpan.FromSeconds(30);

    private readonly CrashLog _log;
    private readonly Action<string, string> _notify;
    private readonly Action<Exception> _onLayoutFailure;
    private readonly Action<Exception> _shutdown;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, DateTimeOffset> _lastNotified = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private int _depth;
    private int _shutdownOnce;

    public UiErrorHandler(CrashLog log, Action<string, string> notify, Action<Exception> onLayoutFailure, Action<Exception> shutdown, Func<DateTimeOffset>? clock = null)
    {
        _log = log;
        _notify = notify;
        _onLayoutFailure = onLayoutFailure;
        _shutdown = shutdown;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>Số lần hộp thoại lỗi bị bỏ qua vì đang có hộp mở hoặc lỗi lặp (để test / chẩn đoán).</summary>
    public int SuppressedNotifications { get; private set; }

    public void Handle(Exception ex)
    {
        var inHandler = Volatile.Read(ref _depth) != 0 || Volatile.Read(ref _shutdownOnce) != 0;
        switch (UiErrorPolicy.Decide(ex, inHandler))
        {
            case UiErrorAction.Shutdown:
                // Đúng một lần. Lần 0x88980406 sau (đang đóng) rơi vào đây rồi bỏ qua.
                if (Interlocked.Exchange(ref _shutdownOnce, 1) != 0) return;
                _log.Write("UiThread", ex);
                try { _shutdown(ex); } catch { }
                return;

            case UiErrorAction.LayoutFailure:
                _log.Write("UiLayout", ex);
                try { _onLayoutFailure(ex); }
                catch (Exception recoverEx) { _log.Write("UiLayout.Recover", recoverEx); }
                return;

            case UiErrorAction.Ignore:
                _log.Write("UiThread", ex);
                return;

            default:
                _log.Write("UiThread", ex);
                if (!ShouldNotify(ex)) { SuppressedNotifications++; return; }
                // Bật TRƯỚC Notify, tắt trong finally — hộp thoại nằm trong nested pump, lỗi sinh ra lúc đó không mở hộp thứ hai.
                Interlocked.Increment(ref _depth);
                try { _notify(Shopee.Core.Infrastructure.ErrorRedaction.Apply(ex.Message) ?? "", "Lỗi"); }
                finally { Interlocked.Decrement(ref _depth); }
                return;
        }
    }

    private bool ShouldNotify(Exception ex)
    {
        lock (_gate)
        {
            var now = _clock();
            var sig = CrashLog.Signature(ex);
            if (_lastNotified.TryGetValue(sig, out var last) && now - last < NotifyRepeatWindow) return false;
            if (_lastNotified.Count > 128) _lastNotified.Clear();
            _lastNotified[sig] = now;
            return true;
        }
    }
}
