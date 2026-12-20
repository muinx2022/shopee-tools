using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>
/// <b>Log của "Tự động Product Man"</b> (11/12/2026): không còn cửa sổ / hộp thoại tiến độ — host làn Xem phát từng dòng (<see cref="IAutoProductMan.NhatKyTuDong"/>: đóng / mở list shop, tiến độ từng shop,
/// KẾT QUẢ từng shop, tổng kết lượt, lỗi, tự xoá SP) và ribbon "Tự động" báo lý do từ chối (<see cref="GhiLogTuDong"/>); tất cả vào ô log này (<see cref="LogText"/>, tối đa <see cref="MaxLogLines"/> dòng).
/// Dòng đến từ luồng bất kỳ ⇒ xếp hàng rồi đẩy về UI thread MỘT lượt cho cả lô (mỗi lần đặt <see cref="LogText"/> là dựng lại cả ô log).
/// </summary>
public sealed partial class MainViewModel
{
    private readonly ConcurrentQueue<string> _hangLogTuDong = new();
    private int _daHenXaLogTuDong;

    private void NoiLogTuDong()
    {
        if (_moShop is not IAutoProductMan auto) return;
        auto.NhatKyTuDong += GhiLogTuDong;
    }

    /// <summary>Ghi một dòng của việc tự động vào log Product Man. Gọi từ luồng BẤT KỲ, không ném, không chặn.</summary>
    public void GhiLogTuDong(string dong)
    {
        if (string.IsNullOrWhiteSpace(dong)) return;
        _hangLogTuDong.Enqueue(dong);
        if (Interlocked.Exchange(ref _daHenXaLogTuDong, 1) == 0)
        {
            try { _ui(XaHangLogTuDong); }
            catch { Interlocked.Exchange(ref _daHenXaLogTuDong, 0); }
        }
    }

    private void XaHangLogTuDong()
    {
        var lo = new List<string>();
        while (_hangLogTuDong.TryDequeue(out var d)) lo.Add(d);
        Interlocked.Exchange(ref _daHenXaLogTuDong, 0);
        if (lo.Count > 0)
        {
            // Giữ tối đa MaxLogLines dòng cuối trước khi Redact + dựng LogText để tránh đốt CPU nếu luồng nền đẩy dồn hàng nghìn dòng.
            if (lo.Count > MaxLogLines) lo.RemoveRange(0, lo.Count - MaxLogLines);
            Log(lo);
        }
        // Dòng đến giữa lúc xả (sau khi hết hàng, trước khi hạ cờ): hẹn lượt xả tiếp.
        if (!_hangLogTuDong.IsEmpty && Interlocked.Exchange(ref _daHenXaLogTuDong, 1) == 0)
        {
            try { _ui(XaHangLogTuDong); }
            catch { Interlocked.Exchange(ref _daHenXaLogTuDong, 0); }
        }
    }
}
