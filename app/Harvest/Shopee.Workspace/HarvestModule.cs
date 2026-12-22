using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Shopee.Core.Accounts;
using Shopee.Core.Browser;
using Shopee.Core.Coordination;
using Shopee.Core.Infrastructure;
using Shopee.Modules.MultiBrave;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Modules.Harvest;
using Shopee.Workspace.Services;
using Shopee.Workspace.ViewModels;

namespace Shopee.Workspace;

/// <summary>Tuỳ chọn dựng <see cref="HarvestModule"/>. Mặc định = chạy thật trong Suite; test ghi đè từng phần.</summary>
public sealed class HarvestModuleOptions
{
    /// <summary>Tên mutex dữ liệu. Mặc định <see cref="HarvestSingleInstance.DefaultMutexName"/> = cùng mutex exe ShopeeHarvest.exe cũ trên cùng kho dữ liệu.</summary>
    public Func<string>? MutexName { get; init; }

    /// <summary>File Hub CŨ của Harvest để so với Hub của app. Mặc định <see cref="HarvestHubPort.OldConfigPath"/>.</summary>
    public string? OldHubConfigPath { get; init; }

    /// <summary>Cấu hình Hub hiện hành của app. Mặc định <see cref="CoordinationRuntime.ResolveClientConfig"/> (cái client thật dùng).</summary>
    public Func<HubClientConfig>? CurrentHubConfig { get; init; }

    /// <summary>Mở Cài đặt của app (đổi URL / token Hub). Shell gán.</summary>
    public Action? OpenAppSettings { get; init; }

    /// <summary>Mở thẳng tab Cài đặt → Proxy dùng chung. Shell gán.</summary>
    public Action? OpenProxySettings { get; init; }

    /// <summary>false = KHÔNG đụng Brave / outbox / session (test dựng module chỉ để thử mutex + ViewModel).</summary>
    public bool StartEngine { get; init; } = true;

    /// <summary>Cửa sổ chủ cho hộp thoại (mặc định cửa sổ chính của app).</summary>
    public Func<Window?>? Owner { get; init; }

    /// <summary>Hỏi "Harvest đang chạy — dừng và thoát?" (test thay). Mặc định MessageBox Có/Không.</summary>
    public Func<Window?, bool>? AskStopAndExit { get; init; }
}

/// <summary>
/// Harvest chạy như một module của Suite (thay <c>App.xaml.cs</c> của exe ShopeeHarvest cũ). Shell gọi <see cref="Init"/> sau khi cửa sổ chính hiện,
/// <see cref="ConfirmClose"/> lúc đóng cửa sổ, <see cref="Shutdown"/> lúc thoát. Mọi lỗi nuốt lại thành thông báo ở tab — KHÔNG bao giờ ném ra làm sập Suite.
/// <list type="bullet">
/// <item>Mutex <c>Global\ShopeeHarvest-{hash kho dữ liệu}</c> = mutex của exe cũ → app cũ và tab này không chạy cùng lúc trên cùng dữ liệu; bị giữ thì tab báo + "Thử lại".</item>
/// <item>Hub = Hub chung của app (<see cref="CoordinationRuntime"/>); module KHÔNG đặt <c>ClientOnly</c>/<c>ClientStore</c>, không ghi file Hub nào.</item>
/// <item>Brave: <see cref="BraveFleet"/> CHỈ quản profile dưới <c>WorkspaceRoot\persistent-data\harvest-profiles</c> (quét mồ côi/dọn nền theo phạm vi riêng); Brave của check đơn / Product Man không bao giờ bị chạm.</item>
/// <item>Dữ liệu ở <see cref="SuitePaths.WorkspaceRoot"/> (<c>%AppData%\ShopeeBackend\Workspace</c>), không phụ thuộc gốc dữ liệu của exe chủ.</item>
/// </list>
/// </summary>
public sealed class HarvestModule
{
    /// <summary>Thời gian chờ tối đa lúc thoát (dừng runner + đẩy nốt outbox 8s + dọn).</summary>
    public static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(14);

    private readonly HarvestModuleOptions _o;
    private readonly Dispatcher _dispatcher;
    private Mutex? _mutex;
    private volatile bool _engineStarted;
    private bool _shutdown;
    private Action? _hubHook;
    private Task? _startTask;     // việc khởi động engine chạy NỀN (quét Brave mồ côi, dò cổng, mở kho lưu, nạp kho tài khoản) — Init không chặn UI thread
    private int _startGen;        // mỗi lần Init/Abort tăng: kết quả của lượt khởi động CŨ về muộn bị bỏ

    /// <summary>CHỈ cho test: chạy sau khi engine khởi động xong và TRƯỚC khi dựng màn — ném để giả lập "dựng dở" (kiểm Hủy khởi động hoàn tác đủ + Thử lại khởi động sạch).</summary>
    internal Action? AfterEngineStartedForTest { get; set; }

    public HarvestModule(HarvestModuleOptions? options = null)
    {
        _o = options ?? new HarvestModuleOptions();
        _dispatcher = Dispatcher.CurrentDispatcher;
        Tab = new HarvestTabViewModel(Retry);
    }

    /// <summary>ViewModel của tab (dựng ngay, <see cref="HarvestTabViewModel.Main"/> điền sau <see cref="Init"/>).</summary>
    public HarvestTabViewModel Tab { get; }

    /// <summary>Đã giữ mutex dữ liệu và dựng xong màn (đang chạy thật).</summary>
    public bool IsRunning => _mutex is not null && Tab.Main is not null;

    /// <summary>Khởi động (gọi trên luồng UI, idempotent). Không ném.</summary>
    public void Init()
    {
        if (_shutdown || _mutex is not null) return;
        try
        {
            var name = (_o.MutexName ?? HarvestSingleInstance.DefaultMutexName)();
            _mutex = HarvestSingleInstance.TryAcquire(name);
            if (_mutex is null)
            {
                Tab.BlockedMessage = "Scrape Data đang mở ở app cũ — tắt app cũ rồi bấm Thử lại.";
                return;
            }
            Tab.BlockedMessage = null;
            StartCore();
        }
        catch (Exception ex)
        {
            AbortStart();   // dựng dở: nhả hết để "Thử lại" bắt đầu sạch
            Tab.BlockedMessage = $"Không khởi động được Scrape Data: {ex.Message}";
        }
    }

    private void Retry()
    {
        if (_shutdown) return;
        Init();
    }

    /// <summary>Khởi động ném giữa chừng: bỏ lượt khởi động nền còn bay, gỡ móc Hub, HOÀN TÁC engine đã dựng (worker outbox, phiên cổng/thư mục MultiBrave, quét Brave Harvest — phạm vi Harvest), nhả mutex.
    /// Để "Thử lại" bắt đầu SẠCH: đúng một worker, phiên mới, block cổng giữ lại. Không ném.</summary>
    private void AbortStart()
    {
        _startGen++;
        Tab.IsStarting = false;
        UnhookHub();
        WaitStartTask();
        StopEngine(flush: false);
        Tab.Main = null;
        try { _mutex?.Dispose(); } catch { /* bỏ qua */ }
        _mutex = null;
    }

    /// <summary>Đợi (bơm UI, có hạn) lượt khởi động nền còn chạy xong — dọn/dừng chỉ đúng khi engine đã dựng xong, không giẫm lên lượt đang dựng.</summary>
    private void WaitStartTask()
    {
        if (_startTask is { IsCompleted: false } t)
        {
            try { UiThreadWait.Run(() => t, TimeSpan.FromSeconds(20), _dispatcher); } catch { /* đang thoát */ }
        }
        _startTask = null;
    }

    private void StartCore()
    {
        if (!_o.StartEngine)
        {
            BuildScreen([]);   // test: không đụng Brave / outbox
            return;
        }
        // Việc nặng (WMI quét Brave mồ côi, dò cổng + dọn phiên cũ của MultiBrave, mở SQLite outbox, nhập một lần tài khoản từ SQLite cũ) chạy NỀN: UI không đứng.
        // Màn Harvest CHƯA dựng cho tới khi xong → không ai bấm Chạy (mở Brave) trước khi quét mồ côi xong. Tab hiện "Đang khởi động…".
        var gen = ++_startGen;
        Tab.IsStarting = true;
        var task = Task.Run(StartEngine);
        _startTask = task;
        _ = task.ContinueWith(t =>
        {
            try { _dispatcher.BeginInvoke(new Action(() => FinishStart(gen, t))); } catch { /* đang thoát */ }
        }, TaskScheduler.Default);
    }

    /// <summary>Engine nền xong → dựng màn (UI thread). Lượt cũ (đã huỷ / đã Shutdown) bỏ.</summary>
    private void FinishStart(int gen, Task<List<string>> started)
    {
        if (_shutdown || gen != _startGen || _mutex is null) return;
        _startTask = null;
        try
        {
            var failures = started.IsCompletedSuccessfully ? started.Result : [$"khởi động nền: {started.Exception?.GetBaseException().Message}"];
            AfterEngineStartedForTest?.Invoke();
            BuildScreen(failures);
            Tab.IsStarting = false;
        }
        catch (Exception ex)
        {
            AbortStart();   // dựng dở: hoàn tác engine + nhả mutex để "Thử lại" bắt đầu sạch
            Tab.BlockedMessage = $"Không khởi động được Scrape Data: {ex.Message}";
        }
    }

    /// <summary>Dựng màn Harvest + gắn móc Hub (UI thread, sau khi engine đã sẵn).</summary>
    private void BuildScreen(List<string> failures)
    {
        if (failures.Count > 0) Tab.StartupNotice = "Khởi động Scrape Data chưa đủ — " + string.Join("; ", failures);

        var notice = HubMismatchNotice(
            File.Exists(_o.OldHubConfigPath ?? HarvestHubPort.OldConfigPath)
                ? new HubClientConfigStore(_o.OldHubConfigPath ?? HarvestHubPort.OldConfigPath).Current : null,
            (_o.CurrentHubConfig ?? CoordinationRuntime.ResolveClientConfig)());
        Tab.HubNotice = notice;

        var main = new HarvestMainViewModel(notice, _o.OpenAppSettings, _o.OpenProxySettings);
        main.Scrape.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Modules.Scrape.ScrapeViewModel.IsBusy)) { _busyFlag = main.Scrape.IsBusy; Tab.IsRunning = _busyFlag; }
        };
        _busyFlag = Tab.IsRunning = main.Scrape.IsBusy;
        if (notice is not null) main.Scrape.LogLines.Add(notice);
        Tab.Main = main;

        // Hub của app đổi cấu hình / nối lại (Cài đặt → Kết nối): bỏ lùi dần "chưa kết nối" của worker, cập nhật dòng trạng thái, quét lại nếu rảnh.
        _hubHook = () => { try { _dispatcher.BeginInvoke(new Action(OnHubChanged)); } catch { /* đang thoát */ } };
        CoordinationRuntime.Reconnected += _hubHook;
    }

    /// <summary>Cấu hình Hub chung của app vừa đổi / kết nối lại. Gọi trên luồng UI.</summary>
    public void OnHubChanged()
    {
        if (_shutdown) return;
        try { if (HarvestRuntime.Current is { } rt) _ = rt.OnHubReconnectedAsync(); } catch { /* bỏ qua */ }
        try { Tab.Main?.Harvest.OnHubChanged(); Tab.Main?.Settings.Hub.Refresh(); } catch { /* bỏ qua */ }
    }

    private void UnhookHub()
    {
        if (_hubHook is { } h) { try { CoordinationRuntime.Reconnected -= h; } catch { } }
        _hubHook = null;
    }

    // ───────────────────────── engine (Brave + outbox) ─────────────────────────

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InitMultiBrave() => MultiBraveRuntime.Initialize();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ShutdownMultiBrave() => MultiBraveRuntime.Shutdown();

    /// <summary>Việc exe cũ làm lúc khởi động, nhưng KHÔNG đụng phần còn lại của Suite: không <c>ConfigureJobLimits</c> (Job Object chung của cả app),
    /// không <c>StartMaintenance</c>/<c>StartupSweep</c> toàn cục (sẽ quét root của check đơn) — chỉ quét/dọn nền trong root profile CỦA HARVEST.</summary>
    private List<string> StartEngine()
    {
        var failures = new List<string>();
        try { InitMultiBrave(); }
        catch (Exception ex) { failures.Add($"MultiBraveRuntime: {ex.Message}"); }

        try
        {
            var perf = PerformanceSettingsStore.Shared.Current;
            BraveFleet.MaxConcurrentWindows = BraveFleet.WindowsForBudget(perf.UsableCpuCores, perf.UsableRamGb);
            BraveFleet.SetHarvestRoot(HarvestProfilesRoot());
            BraveFleet.HarvestStartupSweep();
            BraveFleet.StartHarvestMaintenance();
        }
        catch (Exception ex) { failures.Add($"BraveFleet: {ex.Message}"); }

        // Outbox + worker đẩy Hub. Lỗi ở đây không chặn tab: bấm chạy sẽ báo "chưa có chỗ lưu".
        try { HarvestRuntime.Start(); }
        catch (Exception ex) { failures.Add($"kho lưu harvest-outbox.db: {ex.Message}"); }

        // Kho tài khoản + proxy: đọc accounts.json / nhập MỘT LẦN từ shopee_data.db (SQLite, có thể chờ khoá vài giây) ở NỀN — màn dựng sau đó chỉ chạm bản đã nạp.
        try { AccountStore.WarmUpAsync().Wait(); }
        catch { /* lỗi hiện lúc dùng (LoadError / ImportNotice) */ }

        _engineStarted = true;
        return failures;
    }

    /// <summary>Root profile Brave của Harvest: <c>WorkspaceRoot\persistent-data\harvest-profiles</c>.</summary>
    internal static string HarvestProfilesRoot() =>
        Path.Combine(SuitePaths.WorkspaceModuleDir("persistent-data"), MultiBraveRuntime.HarvestProfileSubRoot);

    private void StopEngine(bool flush)
    {
        if (!_engineStarted) return;
        _engineStarted = false;
        try { BraveFleet.StopHarvestMaintenance(); } catch { /* đang thoát */ }

        // Dừng runner (đóng Brave của Harvest) — trên UI thread vì đụng ViewModel; bơm tin nhắn có hạn.
        if (Tab.Main is { } main)
        {
            try { UiThreadWait.RunOnCaller(() => main.Scrape.StopForShutdownAsync(TimeSpan.FromSeconds(6)), TimeSpan.FromSeconds(8), _dispatcher); }
            catch { /* đang thoát */ }
        }
        // Dọn phiên MultiBrave + quét Brave của Harvest (WMI, xoá thư mục) ở NỀN — UI thread chỉ bơm tin nhắn chờ, không đứng.
        try
        {
            UiThreadWait.Run(() =>
            {
                try { ShutdownMultiBrave(); } catch { /* đang thoát */ }
                try { BraveFleet.HarvestShutdownSweep(); } catch { /* chỉ quét root Harvest */ }
                return Task.CompletedTask;
            }, TimeSpan.FromSeconds(8), _dispatcher);
        }
        catch { /* đang thoát */ }

        if (flush && HarvestRuntime.Current is { } rt)
        {
            // Dừng worker + đẩy nốt CÓ GIỚI HẠN (Hub chậm/sập không được treo đóng app; phần còn lại nằm bền trong outbox).
            try { UiThreadWait.Run(() => rt.ShutdownAsync(HarvestRuntime.ShutdownFlushTimeout), HarvestRuntime.ShutdownFlushTimeout + TimeSpan.FromSeconds(4), _dispatcher); }
            catch { /* đang thoát */ }
        }
        else if (!flush)
        {
            HarvestRuntime.StopAndClearCurrent(TimeSpan.FromSeconds(3));   // khởi động dở bị huỷ: dừng worker, gỡ runtime — "Thử lại" dựng bản mới (một worker)
        }
    }

    // ───────────────────────── Hub cũ ─────────────────────────

    /// <summary>Một dòng báo khi <c>harvest\hub-client.json</c> CŨ (Hub của app Harvest riêng) trỏ URL khác Hub của app; null = giống nhau / không có file / một bên chưa bật.
    /// Chỉ báo — không file nào bị ghi đè.</summary>
    public static string? HubMismatchNotice(HubClientConfig? old, HubClientConfig current)
    {
        if (old is null || !old.IsConfigured) return null;
        if (!current.IsConfigured)
            return $"Hub của app chưa cấu hình, nhưng Hub cũ của Scrape Data có sẵn ({old.BaseUrl.Trim()}) — mở Cài đặt của app, chép URL + token Hub vào rồi lưu (app không tự đọc và không ghi đè file nào).";
        static string Norm(string u) => u.Trim().TrimEnd('/').ToLowerInvariant();
        if (Norm(old.BaseUrl) == Norm(current.BaseUrl)) return null;
        return $"Hub cũ của Scrape Data ({old.BaseUrl.Trim()}) khác Hub của app ({current.BaseUrl.Trim()}) — Scrape Data dùng Hub của app; không sửa file nào.";
    }

    // ───────────────────────── thoát / cập nhật ─────────────────────────

    private Window? Owner()
    {
        try { return _o.Owner is { } f ? f() : Application.Current?.MainWindow; }
        catch (InvalidOperationException) { return null; }   // Application của luồng khác (test / đóng muộn): không có cửa sổ chủ
    }

    /// <summary>Harvest đang chạy lượt lấy dữ liệu? (đọc từ UI thread)</summary>
    public bool IsBusy => Tab.Main?.Scrape.IsBusy == true;

    /// <summary>Gọi lúc đóng cửa sổ chính Suite: Harvest đang chạy thì hỏi "dừng và thoát?". false = huỷ đóng.</summary>
    public bool ConfirmClose(Window? owner = null)
    {
        if (!IsBusy) return true;
        var parent = owner ?? Owner();
        if (_o.AskStopAndExit is { } ask) return ask(parent);
        var answer = MessageBox.Show(parent ?? Application.Current?.MainWindow,
            "Scrape Data đang lấy dữ liệu — dừng và thoát?\n(Tiến độ được giữ, lần sau bấm Chạy để chạy nốt.)", "Shopee Scrape Data",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        return answer == MessageBoxResult.Yes;
    }

    /// <summary>Lý do KHÔNG được tự khởi động lại app (cập nhật do Hub đẩy) lúc này: Harvest đang lấy dữ liệu; null = được. Đọc được từ luồng nền.</summary>
    public string? UpdateBlockReason => _busyFlag ? "Scrape Data đang lấy dữ liệu" : null;

    private volatile bool _busyFlag;

    /// <summary>Người dùng chủ động bấm "Cập nhật &amp; khởi động lại": Harvest đang chạy thì hỏi dừng + thoát. false = huỷ cập nhật.</summary>
    public bool ConfirmUpdate(Window? owner = null) => ConfirmClose(owner);

    /// <summary>Thoát: gỡ móc Hub, dừng runner (đóng Brave của Harvest), dừng worker + đẩy nốt outbox (≤ 8 giây), dọn phiên MultiBrave, nhả mutex.
    /// Chạy trên UI thread (bơm tin nhắn có hạn — UI không kẹt). Idempotent, không ném.</summary>
    public void Shutdown()
    {
        if (_shutdown) return;
        _shutdown = true;
        _startGen++;
        try { if (Tab.Main is { } m) m.Scrape.ShuttingDown = true; } catch { /* đang thoát */ }   // từ giờ không bắt đầu lượt mới
        UnhookHub();
        WaitStartTask();
        try { StopEngine(flush: true); } catch { /* đang thoát */ }
        try { _mutex?.Dispose(); } catch { /* đang thoát */ }
        _mutex = null;
    }

    /// <summary>Bản awaitable của <see cref="Shutdown"/> cho đường cập nhật (<c>UpdateService.PrepareShutdownAsync</c>): tự chuyển về UI thread.</summary>
    public Task ShutdownAsync()
    {
        if (_dispatcher.CheckAccess()) { Shutdown(); return Task.CompletedTask; }
        return _dispatcher.InvokeAsync(Shutdown).Task;
    }
}
