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
        if (shell.IsHarvestActive && _harvestView is null)
        {
            _harvestView = new Shopee.Workspace.HarvestTabView { DataContext = shell.Harvest.Tab };
            HarvestHost.Children.Add(_harvestView);
        }
        HarvestHost.Visibility = shell.IsHarvestActive ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Tab Product Man: dựng view đúng MỘT lần khi tab được mở lần đầu (không tốn gì lúc khởi động), rồi chỉ ẩn/hiện — chuyển tab không dừng/dựng lại gì.</summary>
    private void ShowProductMan(ShellViewModel shell)
    {
        if (shell.IsProductManActive && _productManView is null)
        {
            _productManView = new ProductManTabView { DataContext = shell.ProductMan.Tab };
            ProductManHost.Children.Add(_productManView);
        }
        ProductManHost.Visibility = shell.IsProductManActive ? Visibility.Visible : Visibility.Collapsed;
    }
}
