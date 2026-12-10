using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Shopee.Upload;

/// <summary>
/// Màn Product Man (từ GĐ3 là UserControl trong tab của Suite; trước đó là MainWindow của exe riêng). DataContext = <see cref="MainViewModel"/>
/// do tab (<see cref="ProductManTabView"/>) gán. Không còn xử lý đóng cửa sổ ở đây — hỏi "chưa lưu" + dọn khi thoát do <see cref="ProductManModule"/>.
/// </summary>
public partial class ProductManView : UserControl
{
    public ProductManView()
    {
        InitializeComponent();
        LogBox.TextChanged += (_, _) => LogBox.ScrollToEnd();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Danh sách gộp ở màn Đồng bộ: nhóm theo GroupName (khai ở UserControl.Resources), nguồn là SyncRows của VM.
        if (Resources["syncRowsView"] is CollectionViewSource view)
            view.Source = (e.NewValue as MainViewModel)?.SyncRows;
    }
}
