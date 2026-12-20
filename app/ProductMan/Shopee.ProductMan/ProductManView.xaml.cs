using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace Shopee.Upload;

/// <summary>
/// Màn Product Man (từ GĐ3 là UserControl trong tab của Suite; trước đó là MainWindow của exe riêng). DataContext = <see cref="MainViewModel"/>
/// do tab (<see cref="ProductManTabView"/>) gán. Không còn xử lý đóng cửa sổ ở đây — hỏi "chưa lưu" + dọn khi thoát do <see cref="ProductManModule"/>.
/// </summary>
public partial class ProductManView : UserControl
{
    private bool _logScrollQueued;

    public ProductManView()
    {
        InitializeComponent();
        LogBox.TextChanged += (_, _) => QueueLogScrollToEnd();
        LogBox.IsVisibleChanged += (_, e) => { if (e.NewValue is true) QueueLogScrollToEnd(); };
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>Gom yêu cầu cuộn cuối ô log về một lần ở mức Background — KHÔNG gọi <c>ScrollToEnd()</c> đồng bộ trong
    /// <c>TextChanged</c> (ép WPF chạy <c>UpdateLayout</c> ngay trên mỗi dòng log, gây treo UI khi có nhiều dòng đổ vào).</summary>
    private void QueueLogScrollToEnd()
    {
        if (_logScrollQueued || !LogBox.IsVisible) return;
        _logScrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _logScrollQueued = false;
            if (LogBox.IsVisible) LogBox.ScrollToEnd();
        });
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var vm = e.NewValue as MainViewModel;
        // Danh sách gộp ở màn Đồng bộ: nhóm theo GroupName (tài khoản Product Man / chưa gán / Hub chưa thêm), nguồn là SyncRows của VM.
        if (Resources["syncRowsView"] is CollectionViewSource view)
            view.Source = vm?.SyncRows;
        // Danh sách shop ở màn Xuất Excel: nhóm theo tài khoản Product Man (AccountGroupName), nguồn là FilteredExportAccounts của VM.
        if (Resources["exportAccountsView"] is CollectionViewSource exportView)
            exportView.Source = vm?.FilteredExportAccounts;
    }
}
