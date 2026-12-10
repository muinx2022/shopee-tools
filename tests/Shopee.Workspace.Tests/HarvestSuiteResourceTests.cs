using System.Windows;
using System.Windows.Controls;
using Shopee.TestSupport;
using Shopee.Workspace.ViewModels;

namespace Shopee.Workspace.Tests;

/// <summary>
/// Chốt chặn "tab Harvest dựng được trong Suite": mọi {StaticResource}/{DynamicResource} của XAML Harvest phải tra được trong tài nguyên module nhận
/// lúc chạy (Application của Suite + dictionary file tự merge). Bản lỗi: view con dùng key 'subtle' chỉ có ở HarvestStyles.xaml của tab cha →
/// InitializeComponent của view ném XamlParseException lúc layout, mỗi lần đo lại ném lại.
/// </summary>
public sealed class HarvestSuiteResourceTests
{
    [Fact]
    public void XamlHarvest_MoiKeyResource_TraDuocTrongSuite()
    {
        var dir = Path.Combine(XamlResourceKeyScanner.RepoRoot(), "app", "Harvest", "Shopee.Workspace");
        var styles = Path.Combine(dir, "Themes", "HarvestStyles.xaml");
        var missing = XamlResourceKeyScanner.Scan(dir,
            inheritedByChildren: [Path.Combine(dir, "HarvestTabView.xaml"), styles],
            skip: [Path.Combine(dir, "Themes", "Theme.xaml"), Path.Combine(dir, "Themes", "Icons.xaml")]);   // theme cũ của exe: Suite không nạp
        Assert.True(missing.Count == 0, "Key resource không tra được trong Suite:\n" + string.Join("\n", missing.Select(m => $"  {m.File}: {m.Kind} {m.Key}")));
    }

    [Fact]
    public void HarvestTabView_DungTrongSuite_DiQuaMoiManCon_KhongLoiXaml()
    {
        SuiteTestHost.RunOnUi(() =>
        {
            {
                var main = new HarvestMainViewModel(openAppSettings: () => { });
                var tab = new HarvestTabViewModel(() => { }) { Main = main };
                var view = new HarvestTabView { DataContext = tab };
                var window = new Window { Content = view, Width = 1500, Height = 940, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000 };
                try
                {
                    window.Show();
                    foreach (var page in main.Pages.ToList())
                    {
                        main.SelectPageCommand.Execute(page);
                        Layout(window);
                        Assert.NotNull(main.CurrentScreen);
                        // Mỗi màn con phải thật sự được dựng (không rơi về nội dung rỗng).
                        Assert.Contains(AllVisual(view), d => d is UserControl u && u.DataContext == main.CurrentScreen);
                    }
                    // Trạng thái "đang khởi động" / "bị chặn" cũng dựng được.
                    tab.IsStarting = true; tab.BlockedMessage = "x"; tab.Main = null;
                    Layout(window);
                }
                finally { window.Close(); }
            }
        });
    }

    private static void Layout(Window w)
    {
        w.ApplyTemplate();
        w.Measure(new Size(1500, 940));
        w.Arrange(new Rect(0, 0, 1500, 940));
        w.UpdateLayout();
        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<DependencyObject> AllVisual(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            yield return d;
            if (d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)
                for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                    stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
        }
    }
}
