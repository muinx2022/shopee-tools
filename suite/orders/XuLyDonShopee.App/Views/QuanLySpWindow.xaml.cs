using System.Windows;
using XuLyDonShopee.App.ViewModels;

namespace XuLyDonShopee.App.Views;

/// <summary>
/// Form "Quản lý SP" — cửa sổ KHÔNG modal (người dùng đóng / mở lại vẫn thấy tiến độ vì VM sống ở <see cref="AccountsViewModel"/>). Toàn bộ trạng thái + lệnh nằm ở
/// <see cref="QuanLySpViewModel"/>; code-behind không có logic nghiệp vụ.
/// </summary>
public partial class QuanLySpWindow : Window
{
    // Constructor không tham số cho designer/XAML previewer.
    public QuanLySpWindow()
    {
        InitializeComponent();
    }

    public QuanLySpWindow(QuanLySpViewModel vm) : this()
    {
        DataContext = vm;
    }
}
