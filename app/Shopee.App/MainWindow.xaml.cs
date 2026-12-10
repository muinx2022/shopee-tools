using System.ComponentModel;
using System.Windows;
using Shopee.Suite.Infrastructure;
using Shopee.Suite.ViewModels;
using Shopee.Upload;

namespace Shopee.Suite;

public partial class MainWindow : Window
{
    private ProductManTabView? _productManView;
    private Shopee.Workspace.HarvestTabView? _harvestView;

    /// <summary>Tab đã được thay bằng bảng báo lỗi (view ném lỗi lúc layout) — không dựng lại view hỏng.</summary>
    private bool _harvestFailed, _productManFailed;

    public MainWindow()
    {
        InitializeComponent();
        // Máy màn to mở y như cũ (1500×940). Máy màn nhỏ hơn (1440×900 @100% → WorkingArea ~1440×860) thì
        // kẹp lại cho gọn trong vùng làm việc + canh giữa, RỒI maximize để dùng hết chỗ — kẹp trước nên bấm
        // nút khôi phục vẫn ra cửa sổ vừa màn, không bật lại 1500×940.
        this.FitOnOpen(maximizeIfTooSmall: true);
        DataContextChanged += OnShellChanged;
    }

    private void OnShellChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ShellViewModel old) old.PropertyChanged -= OnShellPropertyChanged;
        if (e.NewValue is ShellViewModel shell)
        {
            shell.PropertyChanged += OnShellPropertyChanged;
            ShowProductMan(shell);
            ShowHarvest(shell);
        }
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.IsProductManActive) && sender is ShellViewModel shell) ShowProductMan(shell);
        if (e.PropertyName == nameof(ShellViewModel.IsHarvestActive) && sender is ShellViewModel shell2) ShowHarvest(shell2);
    }

    /// <summary>Tab Harvest: dựng view đúng MỘT lần khi mở tab lần đầu, rồi chỉ ẩn/hiện.</summary>
    private void ShowHarvest(ShellViewModel shell)
    {
        if (shell.IsHarvestActive && _harvestView is null && !_harvestFailed)
        {
            _harvestView = new Shopee.Workspace.HarvestTabView { DataContext = shell.Harvest.Tab };
            HarvestHost.Children.Add(_harvestView);
        }
        HarvestHost.Visibility = shell.IsHarvestActive ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Tab Product Man: dựng view đúng MỘT lần khi tab được mở lần đầu (không tốn gì lúc khởi động), rồi chỉ ẩn/hiện — chuyển tab không dừng/dựng lại gì.</summary>
    private void ShowProductMan(ShellViewModel shell)
    {
        if (shell.IsProductManActive && _productManView is null && !_productManFailed)
        {
            _productManView = new ProductManTabView { DataContext = shell.ProductMan.Tab };
            ProductManHost.Children.Add(_productManView);
        }
        ProductManHost.Visibility = shell.IsProductManActive ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// View của tab đang hiện ném lỗi lúc layout (vd XamlParseException do thiếu resource): thay view bằng bảng báo lỗi thuần để lượt layout hết ném —
    /// nếu không, mỗi lượt đo lại ném lại và cả app treo. Chỉ tác động tab Scrape Data / Product Man đang hiện; check đơn và tab khác giữ nguyên.
    /// Trả về true nếu đã thay một tab.
    /// </summary>
    internal bool RecoverFromLayoutFailure(Exception ex)
    {
        if (HarvestHost.Visibility == Visibility.Visible && _harvestView is not null && !_harvestFailed)
        {
            _harvestFailed = true;
            ReplaceWithErrorPanel(HarvestHost, "Scrape Data", ex);
            _harvestView = null;
            return true;
        }
        if (ProductManHost.Visibility == Visibility.Visible && _productManView is not null && !_productManFailed)
        {
            _productManFailed = true;
            ReplaceWithErrorPanel(ProductManHost, "Product Man", ex);
            _productManView = null;
            return true;
        }
        return false;
    }

    /// <summary>Nội dung bảng báo lỗi của một tab hỏng (tách để test): tên tab + lý do ngắn gọn (đã che key / mật khẩu) + "đã ghi log".</summary>
    internal static string ErrorPanelText(string tabName, Exception ex)
    {
        var root = ex;
        while (root.InnerException is not null) root = root.InnerException;
        var reason = Shopee.Core.Infrastructure.ErrorRedaction.Apply(root.Message) ?? "";
        if (reason.Length > 300) reason = reason[..300] + "…";
        return $"Tab {tabName} lỗi giao diện: {reason} — đã ghi log";
    }

    private static void ReplaceWithErrorPanel(System.Windows.Controls.Grid host, string tabName, Exception ex)
    {
        host.Children.Clear();
        host.Children.Add(new System.Windows.Controls.Border
        {
            Padding = new Thickness(32),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new System.Windows.Controls.TextBlock
            {
                Text = ErrorPanelText(tabName, ex),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 720,
                HorizontalAlignment = HorizontalAlignment.Left,
                FontSize = 14,
                Foreground = (System.Windows.Media.Brush?)Application.Current?.TryFindResource("DangerBrush") ?? System.Windows.Media.Brushes.Firebrick,
            },
        });
    }
}
