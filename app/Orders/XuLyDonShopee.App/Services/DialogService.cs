using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.App.Views;

namespace XuLyDonShopee.App.Services;

/// <summary>
/// Hiển thị các hộp thoại modal (xác nhận, thông báo, chi tiết đơn, chọn thư mục, lưu CSV). Cửa sổ chính
/// được shell gán khi app khởi động (<c>DialogService.MainWindow = …</c>).
/// <para>
/// WPF <c>ShowDialog()</c> chặn luồng và trả <c>bool?</c>; chữ ký async ở đây giữ nguyên như bản Avalonia
/// (QĐ 13 của plan tổng) nên nơi gọi không phải sửa. Kết quả tuỳ biến (trạng thái đơn đã chọn) lấy qua
/// property <c>OrderDetailDialog.Result</c> thay cho <c>Close(string?)</c> của Avalonia.
/// </para>
/// </summary>
public static class DialogService
{
    public static Window? MainWindow { get; set; }

    /// <summary>Hộp thoại xác nhận (Đồng ý/Hủy). Trả true nếu người dùng đồng ý.</summary>
    public static Task<bool> ConfirmAsync(string title, string message)
    {
        if (MainWindow is null)
        {
            return Task.FromResult(false);
        }

        var dlg = new ConfirmDialog(title, message) { Owner = MainWindow };
        return Task.FromResult(dlg.ShowDialog() == true);
    }

    /// <summary>Hộp thoại thông báo (chỉ nút Đóng).</summary>
    public static Task InfoAsync(string title, string message)
    {
        if (MainWindow is null)
        {
            return Task.CompletedTask;
        }

        var dlg = new ConfirmDialog(title, message, infoOnly: true) { Owner = MainWindow };
        dlg.ShowDialog();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Mở hộp thoại chọn THƯ MỤC cho người dùng chọn nơi lưu hóa đơn. Trả về đường dẫn thư mục đã chọn,
    /// hoặc null nếu chưa gán cửa sổ chính / người dùng bấm Hủy.
    /// <paramref name="startFolder"/> (nếu có &amp; tồn tại) dùng làm thư mục mở đầu; không có → mở mặc định.
    /// </summary>
    public static Task<string?> PickInvoiceFolderAsync(string? startFolder = null)
    {
        if (MainWindow is null)
        {
            return Task.FromResult<string?>(null);
        }

        var dlg = new OpenFolderDialog { Title = "Chọn thư mục lưu hóa đơn" };
        try
        {
            if (!string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder))
                dlg.InitialDirectory = startFolder;
        }
        catch
        {
            // đường dẫn lỗi → mở mặc định
        }

        return Task.FromResult(dlg.ShowDialog(MainWindow) == true ? dlg.FolderName : null);
    }

    /// <summary>
    /// Hộp thoại thông tin đơn + đổi trạng thái. <paramref name="statuses"/> = các trạng thái đã sync về
    /// (chuỗi tự do). Trả về trạng thái người dùng chọn khi bấm "Lưu", hoặc null nếu Hủy / chưa gán cửa sổ.
    /// </summary>
    public static Task<string?> EditOrderAsync(OrderRowViewModel row, IReadOnlyList<string> statuses)
    {
        if (MainWindow is null)
        {
            return Task.FromResult<string?>(null);
        }

        var dlg = new OrderDetailDialog(row, statuses) { Owner = MainWindow };
        return Task.FromResult(dlg.ShowDialog() == true ? dlg.Result : null);
    }

    /// <summary>
    /// Mở màn CHẨN ĐOÁN "đơn kết thúc chưa dọn được" (H2.5) — modal trên cửa sổ chính. Chưa gán cửa sổ chính →
    /// không làm gì (giữ nếp mọi hàm ở đây).
    /// </summary>
    public static void ShowChanDoanDon(ChanDoanDonViewModel vm)
    {
        if (MainWindow is null)
        {
            return;
        }

        var dlg = new ChanDoanDonDialog(vm) { Owner = MainWindow };
        dlg.ShowDialog();
    }

    /// <summary>
    /// Mở SaveFileDialog cho người dùng chọn nơi lưu, rồi GHI <paramref name="content"/> (đã gồm BOM) ra
    /// file đó. Trả về đường dẫn đã lưu, hoặc null nếu chưa gán cửa sổ chính / người dùng bấm Hủy.
    /// </summary>
    public static async Task<string?> SaveCsvAsync(string suggestedFileName, byte[] content)
    {
        if (MainWindow is null)
        {
            return null;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Xuất đơn hàng ra CSV",
            FileName = suggestedFileName,
            DefaultExt = "csv",
            Filter = "CSV (mở bằng Excel)|*.csv",
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(MainWindow) != true)
        {
            return null;
        }

        // Ghi đè file cũ thì cắt phần đuôi dư → dùng Create (truncate) thay vì mở ghi chèn.
        await using (var stream = new FileStream(dlg.FileName, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await stream.WriteAsync(content);
        }

        return dlg.FileName;
    }

    /// <summary>
    /// Mở form "KM của Shop" (modal trên cửa sổ chính). Trả <c>true</c> nếu người dùng bấm "Chạy chương trình"
    /// VÀ dữ liệu hợp lệ; <c>false</c> nếu bấm "Đóng", dữ liệu sai, hoặc chưa gán cửa sổ chính.
    /// <para>Cấu hình LUÔN được nơi gọi lưu (cả khi đóng) — dialog chỉ cho biết có chạy hay không.</para>
    /// </summary>
    public static bool ShowKm(KmDialogViewModel vm)
    {
        if (MainWindow is null)
        {
            return false;
        }

        var dlg = new KmDialog(vm) { Owner = MainWindow };
        dlg.ShowDialog();
        return dlg.DaBamChay;
    }

    private static QuanLySpWindow? _quanLySpWin;

    /// <summary>
    /// Hiện form "Quản lý SP" — cửa sổ KHÔNG modal (<c>Show</c>, không <c>ShowDialog</c>): lượt chạy kéo dài hàng giờ, người dùng vẫn làm việc khác trên app. Đã có cửa sổ của CHÍNH VM này ⇒ chỉ khôi phục + đưa lên trước.
    /// Chưa gán cửa sổ chính ⇒ không làm gì.
    /// </summary>
    public static void ShowQuanLySp(QuanLySpViewModel vm)
    {
        if (MainWindow is null)
        {
            return;
        }

        if (_quanLySpWin is { IsLoaded: true } cu)
        {
            // Cửa sổ cũ của một VM KHÁC (mở form cho tài khoản khác khi form cũ đang rảnh): gắn VM mới vào CHÍNH cửa sổ đó — nếu để nguyên, nút của nó gọi VM cũ và không làm gì.
            if (!ReferenceEquals(cu.DataContext, vm)) { cu.DataContext = vm; }
            if (cu.WindowState == WindowState.Minimized) { cu.WindowState = WindowState.Normal; }
            cu.Activate();
            return;
        }

        var win = new QuanLySpWindow(vm) { Owner = MainWindow };
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_quanLySpWin, win)) { _quanLySpWin = null; }
        };
        _quanLySpWin = win;
        win.Show();
    }
}
