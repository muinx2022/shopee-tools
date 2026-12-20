using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Modules.MultiBrave;
using Shopee.Workspace.Infrastructure;

namespace Shopee.Workspace.Modules.Scrape;

/// <summary>
/// Phiên chạy của app Shopee Harvest: giữ state phiên (kho tk Shopee dùng chung, sổ job, lưới tiến trình, nút Dừng) cho
/// <c>RunHarvestAsync</c>. Chia làm các file cùng class (partial): file này = state + nút Dừng + bấm dòng tiến trình;
/// <c>.AccountPool.cs</c> = kho đóng khung tk Shopee; <c>.Session.cs</c> = RunSession/JobHandle; <c>.RunnerEvents.cs</c> = đấu event
/// runner ra lưới/log; <c>.Harvest.cs</c> = lượt chạy Harvest.
/// </summary>
public sealed partial class ScrapeViewModel : ModuleViewModelBase
{
    public ObservableCollection<ScrapeInstanceViewModel> Instances { get; } = [];
    public ObservableCollection<ErroredAccountRow> ErroredAccounts { get; } = [];

    public event Action<ScrapeRunner>? RunnerCreated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    // Phiên chạy hiện tại (sống khi IsBusy) — chứa pool tk Shopee dùng chung + registry job để
    // dừng RIÊNG từng job giữa chừng. null = đang rảnh.
    private RunSession? _session;

    // Lý do job bị DỪNG vì lỗi hạ tầng TOÀN CỤC (key proxy chết / chỗ lưu hỏng), theo id job — xem EndHarvestSheet.
    // ConcurrentDictionary: ghi từ event runner (luồng nền), đọc từ luồng chạy job.
    private readonly ConcurrentDictionary<string, string> _jobFatal = new(StringComparer.Ordinal);

    // Bảng màu nền NHẠT phân biệt process theo job (mỗi job 1 màu, xoay vòng).
    private static readonly Brush[] JobPalette = BuildPalette();
    private static Brush[] BuildPalette()
    {
        string[] hex = { "#FFF6DA", "#E3F2FD", "#E8F5E9", "#FCE4EC", "#F3E5F5", "#FFF3E0", "#E0F7FA", "#F1F8E9" };
        var arr = new Brush[hex.Length];
        for (var i = 0; i < hex.Length; i++)
            arr[i] = AppBrushes.From(hex[i]);   // đã Freeze — dòng lưới dựng cả từ luồng nền
        return arr;
    }

    // Harvest: file log RIÊNG.
    public ScrapeViewModel() : base("workspace-harvest.log", "Shopee Harvest")
    {
        if (HarvestRuntime.Current is { } harvest) harvest.Log = m => Log($"[Hub] {m}");
    }

    /// <summary>Click 1 dòng tiến trình → đưa cửa sổ Brave của process đó lên trước toàn bộ.
    /// Key lưới = "{seq}:P{slot}" → tìm job theo seq → runner.BringInstanceToFront("P{slot}").</summary>
    public void BringInstanceToFront(ScrapeInstanceViewModel inst)
    {
        var s = _session;
        if (s is null) return;
        var key = inst.Key;
        var idx = key.IndexOf(':');
        if (idx <= 0 || !int.TryParse(key[..idx], out var seq)) return;
        var slotKey = key[(idx + 1)..];   // "P{slot}"
        var h = s.Jobs.SnapshotSelect(j => j).FirstOrDefault(j => j.Seq == seq);
        h?.Runner?.BringInstanceToFront(slotKey);
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private async Task Stop()
    {
        var s = _session;
        if (s is null) return;
        s.MasterCts.Cancel();   // mọi token job (linked) huỷ theo
        Status = "Đang dừng…";
        // Đọc .Runner DƯỚI lock (qua select của SnapshotSelect) rồi lọc null + StopAll ngoài lock.
        var snapshot = s.Jobs.SnapshotSelect(h => h.Runner).Where(r => r is not null).Select(r => r!).ToList();
        foreach (var r in snapshot)
        {
            try { await r.StopAllAsync(); } catch { }
        }
        // KHÔNG null _session ở đây — luồng chạy lượt lo (sau khi job drain xong).
    }

    /// <summary>App đang đóng: mọi lệnh BẮT ĐẦU việc (Chạy…) bị từ chối — nếu không, bấm Chạy giữa lúc đóng mở Brave mới ngay khi ta đang dọn Brave.</summary>
    public volatile bool ShuttingDown;

    /// <summary>Thoát app: huỷ lượt đang chạy + dừng mọi runner (đóng Brave của Harvest) rồi chờ lượt dọn xong (có hạn). Gọi trên UI thread.</summary>
    public async Task StopForShutdownAsync(TimeSpan wait)
    {
        ShuttingDown = true;
        if (!IsBusy) return;
        try { await Stop(); } catch { }
        var until = DateTime.UtcNow + wait;
        while (IsBusy && DateTime.UtcNow < until) await Task.Delay(100);
    }
}
