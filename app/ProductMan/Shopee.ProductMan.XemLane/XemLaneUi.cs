using System;
using System.Windows;
using System.Windows.Threading;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Marshal về UI thread cho host làn Xem — Dispatcher RIÊNG của project (không dựa <c>UiDispatch</c> của check đơn). Chưa có <see cref="Application"/> (unit test / boot rất sớm)
/// ⇒ chạy THẲNG trên luồng gọi, để host test được headless.
/// </summary>
internal static class XemLaneUi
{
    private static Dispatcher? Ui => Application.Current?.Dispatcher;

    public static bool CoQuyen() => Ui?.CheckAccess() ?? true;

    public static void XepHang(Action action)
    {
        var ui = Ui;
        if (ui is null) action();
        else ui.BeginInvoke(action);
    }

    /// <summary>Chạy NGAY nếu đang ở UI thread, ngược lại xếp hàng.</summary>
    public static void Chay(Action action)
    {
        if (CoQuyen()) action();
        else XepHang(action);
    }
}
