using System.Windows;
using Shopee.Workspace.Infrastructure;

namespace Shopee.Workspace.Tests;

/// <summary>
/// Máy chủ tài nguyên cho test giao diện: trong Suite, các view Harvest lấy theme + converter từ Application của Suite;
/// thư viện Harvest KHÔNG còn App riêng, nên test tự dựng một Application tối thiểu với đúng các key đó
/// (Theme.xaml + Icons.xaml của thư viện + converter).
/// </summary>
internal static class TestAppHost
{
    private static readonly object Gate = new();

    public static void EnsureApplication()
    {
        lock (Gate)
        {
            if (Application.Current is not null) return;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var res = new ResourceDictionary();
            res.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ShopeeWorkspace;component/Themes/Theme.xaml") });
            res.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ShopeeWorkspace;component/Themes/Icons.xaml") });
            res["BoolToVis"] = new System.Windows.Controls.BooleanToVisibilityConverter();
            res["InvBool"] = new InverseBoolConverter();
            res["InvBoolToVis"] = new InverseBoolToVisibilityConverter();
            res["CountToVis"] = new CountToVisibilityConverter();
            res["StringToVis"] = new StringToVisibilityConverter();
            res["WiderThan"] = new WiderThanConverter();
            app.Resources = res;
        }
    }
}
