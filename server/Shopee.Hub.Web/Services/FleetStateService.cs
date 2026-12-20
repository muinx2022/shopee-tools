using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Services;

/// <summary>Chấm hiện diện của 1 máy (🟢/🟡/⚪) + nhãn "bao lâu trước".</summary>
public sealed record PresenceState(string Dot, string Label, bool Online);

/// <summary>
/// Ảnh chụp fleet dùng chung cho các trang Blazor: 1 luồng nền gọi <see cref="HubDatabase.Fleet"/> mỗi 2s và
/// bắn sự kiện <see cref="Changed"/> để trang tự vẽ lại (giống nhịp poll 2s của tab Fleet WPF). Kèm các hàm
/// tính hiện diện port nguyên từ FleetViewModel (Presence, MachineOffline).
/// </summary>
public sealed class FleetStateService : BackgroundService
{
    private readonly HubDatabase _db;
    private readonly ILogger<FleetStateService> _log;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private DateTimeOffset _lastErrorLoggedAt;

    public FleetSnapshot Snapshot { get; private set; } = new();
    public event Action? Changed;

    public FleetStateService(HubDatabase db, ILogger<FleetStateService> log)
    {
        _db = db;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Refresh();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) Refresh();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
    }

    /// <summary>Đọc lại snapshot ngay (dùng sau khi thao tác để UI phản hồi tức thì, khỏi chờ nhịp 2s).</summary>
    public void Refresh()
    {
        // Refresh tay tu UI co the trung nhip nen; bo qua nhip trung thay vi xep hang callback.
        if (!_refreshGate.Wait(0)) return;
        try
        {
            Snapshot = _db.Fleet();
            NotifyChanged();
        }
        catch (Exception ex)
        {
            var now = DateTimeOffset.UtcNow;
            if ((now - _lastErrorLoggedAt) >= TimeSpan.FromMinutes(1))
            {
                _lastErrorLoggedAt = now;
                _log.LogWarning(ex, "Không thể cập nhật snapshot fleet; tiếp tục giữ snapshot gần nhất.");
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void NotifyChanged()
    {
        if (Changed is not { } changed) return;
        foreach (Action subscriber in changed.GetInvocationList())
        {
            try { subscriber(); }
            catch (Exception ex) { _log.LogDebug(ex, "Một subscriber snapshot fleet đã đóng hoặc bị lỗi."); }
        }
    }

    /// <summary>Ngưỡng "CÒN CHẠY" để HIỂN THỊ 🟢: nhịp khoá tài khoản trong 120s (= 4 nhịp heartbeat 30s bị lỡ; &lt; 180s
    /// offline). Client đóng/crash → nhịp đóng băng → sau ~2' máy THÔI báo đang chạy (khớp chấm ⚪). KHÁC
    /// StaleAccount(5') — cái đó dùng cho KHOÁ acc chống 2 máy; ở đây CHỈ sửa vị ngữ HIỂN THỊ.</summary>
    private static readonly TimeSpan LeaseFresh = TimeSpan.FromSeconds(120);

    /// <summary>Ngưỡng "máy CÒN NỐI" cho các chỗ ĐẾM/LỌC máy online (chấm 🟢 trên header, ô đếm máy của BigSeller,
    /// danh sách máy nhận việc của Giao việc): mất nhịp dưới 45s = còn nối (heartbeat 30s → cho lỡ nửa nhịp).
    /// KHẮT KHE hơn ngưỡng 180s của <see cref="Status"/>/<see cref="MachineOffline"/> — hai cái đó trả lời "máy còn
    /// claim được việc không" nên khoan dung hơn; ở đây chỉ là con số hiện diện cho người xem.</summary>
    public static readonly TimeSpan OnlineThreshold = TimeSpan.FromSeconds(45);

    /// <summary>Máy còn nhịp trong <see cref="OnlineThreshold"/>.</summary>
    public static bool IsOnline(MachinePresence m) => (DateTimeOffset.Now - m.LastSeen) < OnlineThreshold;

    // ── Hàm tính trạng thái (port FleetViewModel) ────────────────────────────────
    /// <summary>Trạng thái máy cho bảng fleet — 3 mức có nghĩa (thay hiển thị version):
    /// ⚪ offline (mất nhịp ≥180s) · 🟢 online (đang chạy việc: còn giữ khoá tài khoản tươi) · 🟡 idle (nối nhưng rảnh).</summary>
    public static PresenceState Status(FleetSnapshot f, MachinePresence m)
    {
        if ((DateTimeOffset.Now - m.LastSeen).TotalSeconds >= 180)
            return new("⚪", "offline · " + Ago(m.LastSeen), false);
        var working = f.AccountLeases.Any(l => l.MachineId == m.MachineId && (DateTimeOffset.Now - l.HeartbeatAt) < LeaseFresh);
        return working
            ? new("🟢", "online · đang chạy", true)
            : new("🟡", "idle · " + Ago(m.LastSeen), true);
    }

    /// <summary>Máy im nhịp ≥3' hoặc đã biến mất khỏi bảng — chắc chắn KHÔNG claim việc được.</summary>
    public static bool MachineOffline(FleetSnapshot f, string? machineId)
    {
        if (string.IsNullOrEmpty(machineId)) return false;
        var m = f.Machines.FirstOrDefault(x => x.MachineId == machineId);
        return m is null || (DateTimeOffset.Now - m.LastSeen).TotalSeconds >= 180;
    }

    public static string Host(string h) => string.IsNullOrWhiteSpace(h) ? "?" : h;

    public static string Ago(DateTimeOffset at)
    {
        if (at == default || at == DateTimeOffset.MinValue) return "";
        var s = (DateTimeOffset.Now - at).TotalSeconds;
        if (s < 0) s = 0;
        return s < 60 ? $"{(int)s}s trước" : s < 3600 ? $"{(int)(s / 60)} phút trước" : $"{(int)(s / 3600)} giờ trước";
    }
}
