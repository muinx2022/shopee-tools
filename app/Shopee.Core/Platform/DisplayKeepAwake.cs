using System.Runtime.InteropServices;

namespace Shopee.Core.Platform;

/// <summary>
/// Giữ máy THỨC + MÀN HÌNH BẬT trong lúc có job chạy (GĐ7.2). Windows tắt màn hình / khoá máy sau vài phút không đụng chuột phím
/// (log thật 20/11: màn hình tắt sau 5 phút → app bấm nút hộp nổi qua CDP không tới trang, 2 cửa sổ hỏng cùng phút). Đếm số bên
/// đang giữ: giữ khi có ≥ 1, nhả khi hết. <c>SetThreadExecutionState</c> gắn với MỘT thread nên có một thread riêng sống suốt
/// thời gian giữ; process chết thì Windows tự nhả. Ngoài Windows: không làm gì. Không ném.
/// </summary>
public sealed class DisplayKeepAwake
{
    public const uint EsContinuous = 0x80000000;
    public const uint EsSystemRequired = 0x00000001;
    public const uint EsDisplayRequired = 0x00000002;

    /// <summary>Bản dùng thật (SetThreadExecutionState của Windows; ngoài Windows = no-op).</summary>
    public static DisplayKeepAwake Shared { get; } = new(OperatingSystem.IsWindows() ? NativeSet : null);

    private readonly Func<uint, uint>? _setState;
    private readonly object _gate = new();
    private int _holders;
    private ManualResetEventSlim? _release;

    /// <param name="setState">Hàm đặt trạng thái thực thi của thread hiện tại (test truyền giả). null = no-op.</param>
    public DisplayKeepAwake(Func<uint, uint>? setState) => _setState = setState;

    /// <summary>Số bên đang giữ (cho test / log).</summary>
    public int Holders { get { lock (_gate) return _holders; } }

    /// <summary>Bắt đầu giữ; Dispose để nhả (gọi nhiều lần an toàn).</summary>
    public IDisposable Acquire()
    {
        if (_setState is null) return Lease.None;
        lock (_gate)
        {
            if (_holders++ == 0)
            {
                var release = new ManualResetEventSlim(false);
                _release = release;
                var set = _setState;
                new Thread(() =>
                {
                    try { set(EsContinuous | EsSystemRequired | EsDisplayRequired); } catch { }
                    release.Wait();
                    try { set(EsContinuous); } catch { }   // nhả: bỏ yêu cầu, giữ cờ liên tục rỗng
                    release.Dispose();
                })
                { IsBackground = true, Name = "DisplayKeepAwake" }.Start();
            }
        }
        return new Lease(this);
    }

    private void Release()
    {
        lock (_gate)
        {
            if (_holders == 0 || --_holders > 0) return;
            _release?.Set();
            _release = null;
        }
    }

    private sealed class Lease(DisplayKeepAwake? owner) : IDisposable
    {
        public static readonly Lease None = new(null);
        private DisplayKeepAwake? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }

    private static uint NativeSet(uint flags) => SetThreadExecutionState(flags);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
