using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Shopee.Modules.MultiBrave;
using Shopee.Suite.Infrastructure;
using Shopee.Suite.Services;
using Shopee.Suite.ViewModels;

namespace Shopee.Suite;

public partial class App : Application
{
    private static readonly string CrashLog =
        Path.Combine(Path.GetTempPath(), "shopeesuite-crash.log");

    /// <summary>Chế độ hiện tại có nhóm Workspace không (quyết định có cleanup MultiBrave lúc đóng).</summary>
    private bool _showWorkspace;

    /// <summary>Hook đóng app chạy ĐÚNG MỘT LẦN (Closing của cửa sổ chính, Exit và SessionEnding đều gọi).</summary>
    private int _shutdownHooksRan;

    /// <summary>Đang trong <see cref="HandleUiCallbackException"/> phía Notify. Lỗi của chính hộp thoại không mở hộp thoại thứ hai.</summary>
    private static int _uiErrorDepth;

    /// <summary>Shutdown do luồng vẽ chết — đúng một lần. Lần sau bỏ qua, không popup.</summary>
    private static int _uiShutdownOnce;

    /// <summary>
    /// <b>Bọc lời gọi khởi tạo module Workspace — LÝ DO TỒN TẠI DUY NHẤT là dời lượt NẠP ASSEMBLY.</b>
    /// <para>.NET nạp assembly ở mức JIT của cả method. Gọi thẳng <c>UpdateProductRuntime.Initialize()</c>
    /// trong <c>OnStartup</c> làm <c>UpdateProduct.dll</c> bị nạp lúc <c>OnStartup</c> biên dịch — trước khi
    /// vào <c>try</c>, nên <c>catch</c> đứng ngoài cuộc và một DLL hỏng giết cả app (ca Smart App Control
    /// 26/08/2026). Tách ra hàm riêng thì lượt nạp rơi vào JIT của hàm này, tức BÊN TRONG <c>try</c>.</para>
    /// <para><b><c>NoInlining</c> là bắt buộc, đừng bỏ:</b> để JIT nội tuyến hàm này vào <c>OnStartup</c> thì
    /// tham chiếu assembly quay về chỗ cũ và lỗi tái diễn y hệt — mà test sẽ không thấy gì.</para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void KhoiTaoUpdateProduct() => Shopee.Modules.UpdateProduct.UpdateProductRuntime.Initialize();

    /// <summary>Bọc khởi tạo <c>MultiBrave</c> — cùng lý do với <see cref="KhoiTaoUpdateProduct"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void KhoiTaoMultiBrave() => MultiBraveRuntime.Initialize();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ── CỔNG BRAVE (11/08/2026): không có Brave thì BÁO LỖI RỒI DỪNG, không mở giao diện ──
        // App chỉ chạy được bằng Brave — xem Shopee.Toolkit.Browser.BraveRequirement cho lý do đầy đủ. Đặt ở
        // đây, TRƯỚC mọi khởi tạo engine/cửa sổ: để lọt xuống dưới thì người dùng thấy một app mở lên bình
        // thường rồi mọi thao tác đều hỏng theo những kiểu khó đoán (cầu nối treo 45 giây rồi chết, không nói
        // vì sao). Chặn cả app chứ không riêng module Đơn hàng: các module Workspace cũng chạy trên Brave.
        if (Shopee.Toolkit.Browser.BraveRequirement.LyDoChanKhoiDong(
                Shopee.Toolkit.Browser.BrowserLocator.FindBraveExecutable()) is { } lyDoChan)
        {
            MessageBox.Show(lyDoChan, "Thiếu trình duyệt Brave", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // Công tắc CHẨN ĐOÁN (mặc định TẮT, cùng họ với SHOPEESUITE_BINDING_LOG): ép WPF vẽ bằng đường PHẦN MỀM.
        // Cần khi máy đang ở trạng thái mà đường tăng tốc D3D không "present" được — cửa sổ WPF mới hiện ra
        // TRẮNG/ĐEN dù cây giao diện vẫn dựng đúng (đã gặp thật lúc nghiệm thu đợt 4: ảnh chụp trắng trơn trong
        // khi UIAutomation vẫn đọc đủ phần tử). Đặt SHOPEESUITE_SOFTWARE_RENDER=1 để chụp/soi lại giao diện.
        if (Environment.GetEnvironmentVariable("SHOPEESUITE_SOFTWARE_RENDER") == "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        HookBindingTrace();

        // Thu phóng giao diện (Ctrl + / Ctrl − / Ctrl 0) — cài TRƯỚC khi dựng cửa sổ nào để cửa sổ chính cũng
        // dính class handler và mở ra đúng mức đã lưu lần trước.
        try { UiZoom.Install(); } catch (Exception ex) { TryLog("UiZoom.Install", ex); }

        // Lưới đỡ lỗi UI: DispatcherUnhandledException (WPF) + callback UiThread + AppDomain + Task.
        UiThread.OnError = HandleUiCallbackException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            TryLog("AppDomain", ex);
            if (UiErrorPolicy.Decide(ex, inHandler: true) == UiErrorAction.Shutdown)
            {
                try { (Current as App)?.RunShutdownHooks(); } catch { }
                Environment.Exit(0);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { TryLog("UnobservedTask", args.Exception); args.SetObserved(); };

        // Chế độ ứng dụng: chỉ init engine WORKSPACE (Brave/scrape/update) khi chế độ có Workspace. Đọc 1 lần
        // (đổi chế độ = restart nên không đổi giữa vòng đời). Auto-update + điều phối vẫn chạy MỌI chế độ (dưới).
        var appMode = Shopee.Core.Infrastructure.AppModeStore.Shared.Current;
        bool showWorkspace = Shopee.Core.Infrastructure.AppModeStore.ShowsWorkspace(appMode);
        _showWorkspace = showWorkspace;

        // ── Khởi tạo engine workspace (CHỈ chế độ có Workspace; mỗi hook đã try/catch nên boot được cả khi 1 phần lỗi) ──
        if (showWorkspace)
        {
            // ⚠ GỌI QUA HAI HÀM BỌC `NoInlining` — ĐỪNG gọi thẳng `Runtime.Initialize()` ở đây nữa.
            //
            // Bản trước gọi thẳng, và `try/catch` quanh nó KHÔNG BẮT ĐƯỢC GÌ: .NET nạp assembly ở mức JIT của
            // CẢ METHOD, không phải ở từng dòng. `OnStartup` có tham chiếu tới kiểu trong `UpdateProduct.dll`
            // nên assembly bị nạp lúc `OnStartup` được biên dịch — tức TRƯỚC khi luồng chạy vào `try`. Ngoại lệ
            // ném ra TỪ `OnStartup`, không phải TRONG nó, nên `catch` đứng ngoài cuộc.
            //
            // Ca thật 26/08/2026: Smart App Control của Windows 11 chặn `Shopee.Module.UpdateProduct.dll` vừa
            // build (chưa ký, chưa có uy tín) ⇒ `FileLoadException 0x800711C7` ⇒ **cả app chết ngay lúc khởi
            // động**, không cửa sổ, không nhật ký — trong khi comment ngay trên lại hứa "boot được cả khi 1
            // phần lỗi".
            //
            // Bọc lời gọi vào một hàm riêng thì lượt nạp assembly dời sang JIT của HÀM ĐÓ, xảy ra BÊN TRONG
            // `try` ⇒ bắt được thật. `NoInlining` là phần bắt buộc: để JIT nội tuyến hàm bọc vào đây thì tham
            // chiếu quay lại `OnStartup` và lỗi tái diễn y như cũ.
            try { KhoiTaoMultiBrave(); } catch (Exception ex) { TryLog("MultiBraveRuntime.Init", ex); }
            try { KhoiTaoUpdateProduct(); } catch (Exception ex) { TryLog("UpdateProductRuntime.Init", ex); }

            try
            {
                var perf = Shopee.Core.Infrastructure.PerformanceSettingsStore.Shared.Current;
                Shopee.Core.Browser.BraveFleet.MaxConcurrentWindows =
                    Shopee.Core.Browser.BraveFleet.WindowsForBudget(perf.UsableCpuCores, perf.UsableRamGb);
                Shopee.Core.Browser.BraveFleet.ConfigureJobLimits();
                var swept = Shopee.Core.Browser.BraveFleet.StartupSweep();
                if (swept > 0) TryLog("BraveFleet.StartupSweep", new Exception($"Đã dọn {swept} Brave mồ côi lúc khởi động."));
                // Cầu nối WebSocket của Đơn hàng đứt đều đúng 240s, cùng giây trên đồng hồ treo tường ⇒ nghi
                // nhịp bảo trì này (4 phút). Đổi tạm sang 7 phút: nếu chu kỳ đứt chuyển sang 420s thì thủ phạm
                // là nhịp bảo trì; nếu vẫn 240s thì nhịp này vô can.
                Shopee.Core.Browser.BraveFleet.StartMaintenance();
            }
            catch (Exception ex) { TryLog("BraveFleet.Init", ex); }

            // Cho TryPublish (đẩy ledger nền) HẾT CÂM: lỗi POST ledger giờ báo lên tab Log Hub (throttle 1 dòng/60s
            // ở HttpCoordinationHub) → nếu Thống kê thiếu dòng vì mạng/hub, ta THẤY thay vì đoán mò. Gán 1 lần lúc
            // boot. Chỉ phục vụ coordination + đẩy BigSeller (workspace) nên gate cùng engine workspace.
            try { Shopee.Core.Coordination.HttpCoordinationHub.DiagLog = Shopee.Core.Coordination.HubLog.Warn; }
            catch (Exception ex) { TryLog("Coordination.DiagLog", ex); }
        }

        // Điều phối phía CLIENT theo SUẤT LÀM VIỆC (xem MachineSlots): chế độ có Workspace → suất workspace (khoá
        // việc, account-lease, nhận việc Hub giao) mang ĐÚNG machine_id cũ; chế độ có Shopee → thêm suất
        // "<id-máy>:orders" chỉ heartbeat (đăng ký máy + nhận lệnh update app), KHÔNG claim việc/lease BigSeller
        // nên hai bản chạy song song trên một PC không tranh nhau. Chưa cấu hình Hub → NoOp (app chạy như cũ).
        // ĐẶT SAU khối trên: heartbeat mang MaxBrave nên phải đợi BraveFleet cấu hình xong.
        try { Shopee.Core.Coordination.CoordinationRuntime.InitForCurrentMode(); }
        catch (Exception ex) { TryLog("Coordination.Init", ex); }

        try
        {
            Shopee.Core.Infrastructure.StartupJanitor.Notice = msg => TryLog("StartupJanitor", new Exception(msg));
            Shopee.Core.Infrastructure.StartupJanitor.RunInBackground();
        }
        catch (Exception ex) { TryLog("StartupJanitor.Init", ex); }

        // Tự cập nhật (Velopack): kiểm tra + TẢI nền bản mới. KHÔNG tự khởi động lại — chỉ báo sẵn để
        // người dùng bấm cập nhật khi rảnh (khỏi cắt job). No-op nếu chạy từ dev/bin (chưa cài qua Velopack).
        try { _ = Services.UpdateService.Shared.CheckAsync(); }
        catch (Exception ex) { TryLog("UpdateService.Check", ex); }

        var window = new MainWindow { DataContext = new ShellViewModel() };
        MainWindow = window;
        // Module đơn hàng dùng cửa sổ shell làm owner cho hộp thoại/chọn thư mục (ConfirmDialog…).
        XuLyDonShopee.App.Services.DialogService.MainWindow = window;

        // Hook đóng app: WPF không có một event "sắp thoát" duy nhất → gắn cả 3 đường (đóng cửa sổ chính,
        // Application.Shutdown() từ AppRestart/Velopack, và Windows log-off/shutdown). RunShutdownHooks tự
        // chống chạy lặp. Closing (không phải Closed) để còn kịp block trước khi cửa sổ biến mất.
        window.Closing += (_, _) => RunShutdownHooks();
        Exit += (_, _) => RunShutdownHooks();
        SessionEnding += (_, _) => RunShutdownHooks();

        window.Show();
    }

    /// <summary>
    /// Dừng êm: flush ghi đĩa hoãn + dừng module đơn hàng + cleanup engine Brave. Chạy đúng một lần dù
    /// được gọi từ nhiều đường (Closing / Exit / SessionEnding).
    /// </summary>
    private void RunShutdownHooks()
    {
        if (Interlocked.Exchange(ref _shutdownHooksRan, 1) != 0) return;

        // Flush ghi đĩa hoãn (PersistDebounce) để không mất sửa BigSeller cuối nếu đóng nhanh.
        try { Shopee.Core.BigSeller.BigSellerStore.Shared.Save(); } catch { }
        // Module đơn hàng: dừng vòng "Chạy tự động" + kill hết phiên Brave (block như app gốc, tránh Brave mồ côi).
        // KHÔNG chặn UI thread vô hạn: chạy trên thread-pool + chờ có hạn (bản cũ GetResult() thẳng trên UI thread
        // kẹt vĩnh viễn khi continuation của DungMoShopAsync/StopAllAsync bị đẩy về dispatcher đang bị chặn).
        try
        {
            if (!OrdersModuleHost.DungDongBoCoHan(OrdersModuleHost.HanDungKhiThoat))
                TryLog("RunShutdownHooks", new TimeoutException(
                    $"Dừng module đơn hàng quá {OrdersModuleHost.HanDungKhiThoat.TotalSeconds:0} giây — bỏ qua và thoát tiếp (Brave sót chết theo Job Object)."));
        }
        catch { }
        // Chỉ cleanup MultiBrave khi đã init (chế độ có Workspace) — chế độ Shopee không đụng engine này.
        if (_showWorkspace) { try { MultiBraveRuntime.Cleanup(); } catch { } }
    }

    /// <summary>
    /// Ghi LỖI BINDING ("System.Windows.Data Error…") ra file khi biến môi trường
    /// <c>SHOPEESUITE_BINDING_LOG</c> trỏ tới đường dẫn file. Mặc định TẮT (không có biến → không tốn gì).
    /// Cần vì WPF chỉ đẩy các lỗi này vào cửa sổ Output của debugger — chạy thường thì không thấy gì, mà
    /// binding sai lại là kiểu lỗi IM LẶNG hay gặp nhất khi dựng lại view (mỗi đợt port đều phải soát).
    /// </summary>
    private static void HookBindingTrace()
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("SHOPEESUITE_BINDING_LOG");
            if (string.IsNullOrWhiteSpace(path)) return;

            System.Diagnostics.PresentationTraceSources.Refresh();
            var source = System.Diagnostics.PresentationTraceSources.DataBindingSource;
            source.Listeners.Add(new TextWriterTraceListener(path) { TraceOutputOptions = TraceOptions.None });
            source.Switch.Level = SourceLevels.Warning;
            Trace.AutoFlush = true;
        }
        catch (Exception ex) { TryLog("BindingTrace.Hook", ex); }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Handled trước khi quyết định: WPF không tự bật hộp thoại mặc định trong lúc ta đóng.
        e.Handled = true;
        HandleUiCallbackException(e.Exception);
    }

    private static void HandleUiCallbackException(Exception ex)
    {
        var inHandler = System.Threading.Volatile.Read(ref _uiErrorDepth) != 0
            || System.Threading.Volatile.Read(ref _uiShutdownOnce) != 0;
        switch (UiErrorPolicy.Decide(ex, inHandler))
        {
            case UiErrorAction.Shutdown:
                // Đúng một lần. Lần 0x88980406 sau (đang đóng) rơi vào đây rồi bỏ qua: không log thêm, không Shutdown, không popup.
                if (System.Threading.Interlocked.Exchange(ref _uiShutdownOnce, 1) != 0) return;
                TryLog("UiThread", ex);
                try { (Current as App)?.RunShutdownHooks(); } catch { }
                Environment.Exit(0);
                return;
            case UiErrorAction.Ignore:
                TryLog("UiThread", ex);
                return;
            default:
                TryLog("UiThread", ex);
                // Bật TRƯỚC Notify, tắt trong finally — ShowDialog ném Win32 thì không mở hộp thoại thứ hai.
                System.Threading.Interlocked.Increment(ref _uiErrorDepth);
                try { Dialogs.Notify(ex.Message, "Lỗi", DialogIcon.Error); }
                finally { System.Threading.Interlocked.Decrement(ref _uiErrorDepth); }
                return;
        }
    }

    private static void TryLog(string source, Exception? ex)
    {
        try { File.AppendAllText(CrashLog, $"=== {source} @ {DateTimeOffset.Now:o} ===\n{ex}\n\n"); } catch { }
    }
}
