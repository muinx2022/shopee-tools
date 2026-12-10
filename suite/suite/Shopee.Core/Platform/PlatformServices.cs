using Shopee.Core.Platform.Linux;
using Shopee.Core.Platform.Windows;

namespace Shopee.Core.Platform;

/// <summary>
/// Điểm phân giải impl theo HĐH cho thứ chỉ-Windows còn lại của app (Job Object, quét tiến trình trình
/// duyệt). Mọi call site đi qua đây → không có P/Invoke/WMI rải rác. Windows impl nằm sau <see cref="OperatingSystem.IsWindows()"/> (thoả CA1416); Linux impl
/// lắp ở GĐ3.
/// </summary>
public static class PlatformServices
{
    public static IProcessLifetimeScope ProcessLifetime { get; }
    public static IBrowserProcessFinder ProcessFinder { get; }

    static PlatformServices()
    {
        if (OperatingSystem.IsWindows())
        {
            ProcessLifetime = new WindowsProcessLifetimeScope();
            ProcessFinder = new WindowsBrowserProcessFinder();
        }
        else if (OperatingSystem.IsLinux())
        {
            ProcessLifetime = new LinuxProcessLifetimeScope();
            ProcessFinder = new LinuxBrowserProcessFinder();
        }
        else
        {
            // macOS/khác chưa hỗ trợ (dự án chỉ nhắm Windows + Ubuntu).
            throw new PlatformNotSupportedException("Chỉ hỗ trợ Windows và Linux.");
        }
    }
}
