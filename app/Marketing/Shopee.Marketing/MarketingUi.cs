using System;
using System.Windows;
using System.Windows.Threading;

namespace Shopee.Marketing;

/// <summary>
/// Marshal về UI thread cho tab Marketing — Dispatcher riêng của project (chưa có <see cref="Application"/>
/// trong unit test ⇒ chạy thẳng trên luồng gọi để test được headless).
/// </summary>
internal static class MarketingUi
{
    private static Dispatcher? Ui => Application.Current?.Dispatcher;

    public static bool CoQuyen() => Ui?.CheckAccess() ?? true;

    public static void XepHang(Action action)
    {
        var ui = Ui;
        if (ui is null) { action(); }
        else { ui.BeginInvoke(action); }
    }

    public static void Chay(Action action)
    {
        if (CoQuyen()) { action(); }
        else { XepHang(action); }
    }
}
