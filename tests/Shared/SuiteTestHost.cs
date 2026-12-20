using System.Windows;

namespace Shopee.TestSupport;

/// <summary>
/// Dựng <see cref="Application"/> THẬT của Shopee Suite (App.xaml: Theme + Icons + converter + DataTemplate) cho test giao diện,
/// để view của module được thử đúng môi trường tab trong Suite — KHÔNG phải theme riêng của thư viện module
/// (theme riêng che mất key thiếu: bản lỗi 'subtle' lọt vì test dùng Theme của Harvest).
/// Hai cách dựng (mỗi project test dùng MỘT cách cho cả tiến trình):
/// <list type="bullet">
/// <item><see cref="EnsureApp"/> — dựng trên luồng STA của test gọi đầu tiên (cách cũ của test Product Man).</item>
/// <item><see cref="EnsureAppOnOwnThread"/> + <see cref="RunOnUi"/> — dựng trên MỘT luồng STA riêng chạy Dispatcher suốt tiến trình: Application.Current.Dispatcher
/// luôn sống (dựng trên luồng test thì luồng chết ngay sau test, mọi <c>UiThread.InvokeAsync</c> của test sau treo vĩnh viễn).</item>
/// </list>
/// </summary>
internal static class SuiteTestHost
{
    private static readonly object Gate = new();
    private static bool _ownThreadStarted;
    private static int _velopack;

    /// <summary>Program.Main gọi <c>VelopackApp.Build().Run()</c> trước App. Test dựng App trực tiếp — thiếu locator thì
    /// <c>UpdateService</c> ném lúc <c>OnStartup</c> và hộp «Lỗi» chặn luồng STA.</summary>
    private static void DamBaoVelopack()
    {
        if (System.Threading.Interlocked.Exchange(ref _velopack, 1) != 0) return;
        try
        {
            var asm = System.Reflection.Assembly.Load("Velopack");
            var app = asm.GetType("Velopack.VelopackApp");
            var built = app?.GetMethod("Build", Type.EmptyTypes)?.Invoke(null, null);
            built?.GetType().GetMethod("Run", Type.EmptyTypes)?.Invoke(built, null);
        }
        catch
        {
            /* test vẫn dựng App; lỗi locator sẽ hiện lại nếu Run không gọi được */
        }
    }

    private static void PointPackAtSuite() =>
        // Test chạy trong testhost: pack://application:,,, phải trỏ về assembly của Suite (nơi có Themes/Theme.xaml).
        typeof(Application).GetField("_resourceAssembly", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .SetValue(null, typeof(Shopee.Suite.ViewModels.ShellViewModel).Assembly);

    /// <summary>Dựng trên luồng gọi (phải là STA).</summary>
    public static void EnsureApp()
    {
        lock (Gate)
        {
            DamBaoVelopack();
            PointPackAtSuite();
            if (Application.Current is Shopee.Suite.App) return;
            if (Application.Current is not null)
                throw new InvalidOperationException("Đã có Application khác trong tiến trình test — dùng SuiteTestHost cho MỌI test giao diện.");
            var app = new Shopee.Suite.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
        }
    }

    /// <summary>Dựng trên luồng STA riêng chạy Dispatcher (chỉ một lần).</summary>
    public static void EnsureAppOnOwnThread()
    {
        lock (Gate)
        {
            if (_ownThreadStarted) return;
            DamBaoVelopack();
            PointPackAtSuite();
            if (Application.Current is not null)
                throw new InvalidOperationException("Đã có Application khác trong tiến trình test — dùng SuiteTestHost cho MỌI test giao diện.");

            Exception? error = null;
            using var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                try
                {
                    var app = new Shopee.Suite.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.InitializeComponent();
                }
                catch (Exception ex) { error = ex; }
                finally { ready.Set(); }
                if (error is null) System.Windows.Threading.Dispatcher.Run();
            }) { IsBackground = true, Name = "SuiteTestHost" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            if (error is not null) throw new InvalidOperationException("Không dựng được Application của Suite", error);
            _ownThreadStarted = true;
        }
    }

    /// <summary>Chạy thân test trên luồng của Application (dùng với <see cref="EnsureAppOnOwnThread"/>): cửa sổ và tài nguyên Suite cùng một luồng.</summary>
    public static void RunOnUi(Action body)
    {
        EnsureAppOnOwnThread();
        Application.Current.Dispatcher.Invoke(body);
    }
}
