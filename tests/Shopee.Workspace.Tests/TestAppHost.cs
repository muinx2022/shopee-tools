using Shopee.TestSupport;

namespace Shopee.Workspace.Tests;

/// <summary>
/// Máy chủ tài nguyên cho test giao diện: trong Suite, các view Harvest lấy theme + converter từ Application CỦA SUITE (App.xaml) — test dùng
/// đúng Application đó (không còn theme riêng của thư viện Harvest, thứ che mất key thiếu như 'subtle').
/// </summary>
internal static class TestAppHost
{
    public static void EnsureApplication() => SuiteTestHost.EnsureAppOnOwnThread();
}
