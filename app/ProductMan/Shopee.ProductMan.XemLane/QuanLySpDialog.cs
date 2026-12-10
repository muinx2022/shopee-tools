using System.Windows;

namespace Shopee.ProductMan.XemLane;

/// <summary>Hiện cửa sổ tiến độ "Tự động Product Man" (KHÔNG modal). Owner = cửa sổ chính của app (<see cref="Application.MainWindow"/>).</summary>
internal static class QuanLySpDialog
{
    private static QuanLySpWindow? _win;

    /// <summary>CHỖ NỐI TEST: cửa sổ chủ thay cho <c>Application.Current.MainWindow</c> (unit test không có Application).</summary>
    internal static Window? ChuCuaSoChoTest { get; set; }

    /// <summary>
    /// Hiện form — <c>Show</c>, không <c>ShowDialog</c>: lượt chạy kéo dài hàng giờ, người dùng vẫn làm việc khác. Đã có cửa sổ ⇒ chỉ khôi phục + đưa lên trước (gắn VM mới nếu khác). Chưa có cửa sổ chính ⇒ không làm gì.
    /// </summary>
    public static void Hien(QuanLySpViewModel vm)
    {
        var main = ChuCuaSoChoTest ?? Application.Current?.MainWindow;
        if (main is null) { return; }

        if (_win is { IsLoaded: true } cu)
        {
            if (!ReferenceEquals(cu.DataContext, vm)) { cu.DataContext = vm; }
            if (cu.WindowState == WindowState.Minimized) { cu.WindowState = WindowState.Normal; }
            cu.Activate();
            return;
        }

        var win = new QuanLySpWindow(vm) { Owner = main };
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_win, win)) { _win = null; }
        };
        _win = win;
        win.Show();
    }
}
