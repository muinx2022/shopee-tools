using System.IO;
using System.Windows;
using System.Windows.Threading;
using Shopee.Suite.Infrastructure;
using Shopee.Suite.Services;
using Shopee.Suite.ViewModels;

namespace Shopee.Suite;

public partial class App : Application
{
    private static readonly string CrashLog =
        Path.Combine(Path.GetTempPath(), "shopeesuite-crash.log");

    /// <summary>Hook đóng app chạy ĐÚNG MỘT LẦN (Closing của cửa sổ chính, Exit và SessionEnding đều gọi).</summary>
    private int _shutdownHooksRan;

    /// <summary>Đang chạy đường Closing (hỏi + dọn). Đóng lần hai trong lúc đó bị huỷ, không chạy lại.</summary>
    private int _closeInProgress;

    private ShellViewModel? _shell;

    /// <summary>Đang trong <see cref="HandleUiCallbackException"/> phía Notify. Lỗi của chính hộp thoại không mở hộp thoại thứ hai.</summary>
    private static int _uiErrorDepth;

    /// <summary>Shutdown do luồng vẽ chết — đúng một lần. Lần sau bỏ qua, không popup.</summary>
    private static int _uiShutdownOnce;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ── CỔNG BRAVE (11/08/2026): không có Brave thì BÁO LỖI RỒI DỪNG, không mở giao diện ──
        // App chỉ chạy được bằng Brave — xem Shopee.Toolkit.Browser.BraveRequirement cho lý do đầy đủ. Đặt ở
        // đây, TRƯỚC mọi khởi tạo engine/cửa sổ: để lọt xuống dưới thì người dùng thấy một app mở lên bình
        // thường rồi mọi thao tác đều hỏng theo những kiểu khó đoán (cầu nối treo 45 giây rồi chết, không nói
        // vì sao). Chặn cả app (module Đơn hàng chạy trên Brave).
        if (Shopee.Toolkit.Browser.BraveRequirement.LyDoChanKhoiDong(
                Shopee.Toolkit.Browser.BrowserLocator.FindBraveExecutable()) is { } lyDoChan)
        {
            MessageBox.Show(lyDoChan, "Thiếu trình duyệt Brave", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // VẼ PHẦN MỀM MẶC ĐỊNH (như exe Harvest cũ): nhiều cửa sổ Brave chạy cùng lúc làm GPU/DWM bị reset (0x88980406) — vẽ bằng GPU thì WPF mất bề mặt render,
        // và UiErrorPolicy coi đó là lỗi cuối cùng → đóng cả app (kéo theo check đơn + Product Man). SoftwareOnly sống sót qua các lần reset đó.
        // Tắt (về vẽ bằng GPU): SHOPEESUITE_HARDWARE_RENDER=1. Biến cũ SHOPEESUITE_SOFTWARE_RENDER=1 vẫn ép phần mềm (kể cả khi đặt cả HARDWARE).
        if (UseSoftwareRendering(Environment.GetEnvironmentVariable("SHOPEESUITE_SOFTWARE_RENDER"), Environment.GetEnvironmentVariable("SHOPEESUITE_HARDWARE_RENDER")))
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        HookBindingTrace();

        // Thu phóng giao diện (Ctrl + / Ctrl − / Ctrl 0) — cài TRƯỚC khi dựng cửa sổ nào để cửa sổ chính cũng
        // dính class handler và mở ra đúng mức đã lưu lần trước.
        try { UiZoom.Install(); } catch (Exception ex) { TryLog("UiZoom.Install", ex); }

        // Lưới đỡ lỗi UI: DispatcherUnhandledException (WPF) + callback UiThread + AppDomain + Task.
        UiThread.OnError = HandleUiCallbackException;
        // Harvest có UiThread riêng (callback ViewModel của nó) — cùng chính sách lỗi của Suite: lỗi Harvest KHÔNG làm sập Suite.
        Shopee.Workspace.Services.UiThread.OnError = HandleUiCallbackException;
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

        // Điều phối phía CLIENT: đăng ký máy "<id-máy>:orders" trên Hub (heartbeat + nhận lệnh update app) và đẩy
        // đơn/phiếu. Chưa cấu hình Hub → NoOp (app chạy như cũ).
        try { Shopee.Core.Coordination.CoordinationRuntime.Init(); }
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

        var shell = new ShellViewModel();
        _shell = shell;
        var window = new MainWindow { DataContext = shell };
        MainWindow = window;
        // Module đơn hàng dùng cửa sổ shell làm owner cho hộp thoại/chọn thư mục (ConfirmDialog…).
        XuLyDonShopee.App.Services.DialogService.MainWindow = window;

        // Hook đóng app: WPF không có một event "sắp thoát" duy nhất → gắn cả 3 đường (đóng cửa sổ chính,
        // Application.Shutdown() từ AppRestart/Velopack, và Windows log-off/shutdown). RunShutdownHooks tự
        // chống chạy lặp. Closing (không phải Closed) để còn kịp block trước khi cửa sổ biến mất.
        // Product Man còn thay đổi chưa lưu → hỏi như exe cũ; Huỷ = KHÔNG đóng Suite (chưa chạy hook nào).
        window.Closing += (_, e) =>
        {
            // Đã dọn xong từ đường khác (SessionEnding / Exit): đóng thẳng, KHÔNG hỏi gì nữa (hộp thoại sau khi module đã tắt là vô nghĩa).
            if (Volatile.Read(ref _shutdownHooksRan) != 0 && Volatile.Read(ref _closeInProgress) == 0) return;
            // Re-entrancy: lúc đóng, UiThreadWait bơm UI thread → một lệnh đóng thứ hai (Alt+F4, SessionEnding…) vào lại Closing. Không hỏi / không dọn lần hai.
            if (Interlocked.Exchange(ref _closeInProgress, 1) != 0) { e.Cancel = true; return; }
            var closing = false;
            try
            {
                try { if (!shell.ProductMan.ConfirmClose(window)) { e.Cancel = true; return; } }
                catch (Exception ex) { TryLog("ProductMan.ConfirmClose", ex); }
                // Harvest đang lấy dữ liệu → hỏi "dừng và thoát?"; Không = KHÔNG đóng Suite.
                try { if (!shell.Harvest.ConfirmClose(window)) { e.Cancel = true; return; } }
                catch (Exception ex) { TryLog("Harvest.ConfirmClose", ex); }
                closing = true;
                RunShutdownHooks();
            }
            finally { if (!closing) Interlocked.Exchange(ref _closeInProgress, 0); }   // huỷ đóng → cho phép đóng lại sau
        };
        Exit += (_, _) => RunShutdownHooks();
        SessionEnding += (_, _) => RunShutdownHooks();

        window.Show();

        // Product Man (mutex dữ liệu + ViewModel + máy chủ video 17890): chạy SAU khi cửa sổ đã hiện, lúc UI rảnh — khởi động Suite không chậm thêm.
        // Máy chủ video phải chạy dù chưa mở tab (extension seller-sync trong cửa sổ Xem gọi) nên Init không đợi tới lúc mở tab.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try { shell.ProductMan.Init(); }
            catch (Exception ex) { TryLog("ProductMan.Init", ex); }
        }));
        // Harvest (mutex dữ liệu + Brave quản lý riêng + outbox đẩy Hub): cũng SAU khi cửa sổ hiện, lúc UI rảnh. KHÔNG tự chạy lấy dữ liệu (như exe cũ).
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try { shell.Harvest.Init(); }
            catch (Exception ex) { TryLog("Harvest.Init", ex); }
        }));
    }

    /// <summary>Có vẽ bằng PHẦN MỀM không: mặc định CÓ; chỉ <c>HARDWARE_RENDER=1</c> (không kèm <c>SOFTWARE_RENDER=1</c>) mới tắt.</summary>
    internal static bool UseSoftwareRendering(string? softwareEnv, string? hardwareEnv) => softwareEnv == "1" || hardwareEnv != "1";

    /// <summary>
    /// Dừng êm: dừng module đơn hàng (kill hết phiên Brave). Chạy đúng một lần dù
    /// được gọi từ nhiều đường (Closing / Exit / SessionEnding).
    /// </summary>
    private void RunShutdownHooks()
    {
        if (Interlocked.Exchange(ref _shutdownHooksRan, 1) != 0) return;

        // Khoá cửa sổ chính + ngừng nhận việc mới NGAY: các bước dưới bơm UI thread (UiThreadWait) nên người dùng bấm được / lệnh Hub chạy được giữa chừng.
        // Cửa sổ vô hiệu hoá = không bấm thêm (kể cả "đóng" lần hai); cờ đơn hàng = lệnh từ Hub không mở Brave mới.
        OrdersModuleHost.DanhDauDangThoat();
        try
        {
            if (MainWindow is { } w)
            {
                void Lock() { w.IsEnabled = false; w.Title = (w.Title ?? "").Replace(" — Đang đóng…", "") + " — Đang đóng…"; }
                if (w.Dispatcher.CheckAccess()) Lock(); else w.Dispatcher.BeginInvoke(new Action(Lock));
            }
        }
        catch (Exception ex) { TryLog("RunShutdownHooks.LockWindow", ex); }

        // Module đơn hàng đi ĐẦU và chạy SONG SONG với hai module kia (nền thread-pool, hạn riêng 20 giây): Harvest có thể tốn ~20 giây lúc đóng,
        // đặt đơn hàng sau nó là ăn hết thời gian ân hạn của Windows log-off trước khi check đơn kịp dừng êm (Brave sót chỉ chết theo Job Object).
        // Không GetResult() trên UI thread (continuation về dispatcher bị chặn sẽ kẹt vĩnh viễn) — chạy thread-pool + chờ có hạn.
        var ordersStop = Task.Run(OrdersModuleHost.StopAsync);
        var ordersDeadline = DateTime.UtcNow + OrdersModuleHost.HanDungKhiThoat;

        // Product Man: dừng máy chủ video + việc nền, nhả mutex dữ liệu (đợi tối đa vài giây, không treo thoát).
        try { _shell?.ProductMan.Shutdown(); }
        catch (Exception ex) { TryLog("ProductMan.Shutdown", ex); }

        // Harvest: dừng runner (đóng Brave CỦA HARVEST), đẩy nốt outbox có hạn, nhả mutex dữ liệu.
        try { _shell?.Harvest.Shutdown(); }
        catch (Exception ex) { TryLog("Harvest.Shutdown", ex); }

        try
        {
            var left = ordersDeadline - DateTime.UtcNow;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            if (!ordersStop.Wait(left))
                TryLog("RunShutdownHooks", new TimeoutException(
                    $"Dừng module đơn hàng quá {OrdersModuleHost.HanDungKhiThoat.TotalSeconds:0} giây — bỏ qua và thoát tiếp (Brave sót chết theo Job Object)."));
        }
        catch { /* StopAsync lỗi = đã cố hết sức, không phải treo */ }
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
                try { Dialogs.Notify(Shopee.Core.Infrastructure.ErrorRedaction.Apply(ex.Message), "Lỗi", DialogIcon.Error); }   // Apply: che key/mật khẩu của module (Product Man) như exe cũ
                finally { System.Threading.Interlocked.Decrement(ref _uiErrorDepth); }
                return;
        }
    }

    private static void TryLog(string source, Exception? ex)
    {
        try { File.AppendAllText(CrashLog, $"=== {source} @ {DateTimeOffset.Now:o} ===\n{Shopee.Core.Infrastructure.ErrorRedaction.Apply(ex?.ToString())}\n\n"); } catch { }
    }
}
