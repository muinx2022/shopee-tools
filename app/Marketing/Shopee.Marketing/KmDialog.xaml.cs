using System;
using System.Windows;

namespace Shopee.Marketing;

/// <summary>
/// Form "KM của Shop" của Tab Marketing — hỗ trợ cấu hình + chạy tay cho cả 3 vòng (KM, Combo, Flash Sale)
/// và 2 nút dò DOM chẩn đoán khi <c>SHOPEE_DEV_TOOLS=1</c>.
/// </summary>
public partial class KmDialog : Window
{
    public bool DaBamChay { get; private set; }

    public KmDialog()
    {
        InitializeComponent();
    }

    public KmDialog(KmDialogViewModel vm) : this()
    {
        DataContext = vm;
    }

    private void OnChay(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KmDialogViewModel vm) { return; }
        if (vm.ThuChay() is null) { return; }
        DaBamChay = true;
        Dong();
    }

    private void OnChayCombo(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KmDialogViewModel vm) { return; }
        if (vm.ThuChayCombo() is null) { return; }
        DaBamChay = true;
        Dong();
    }

    private void OnChayFlash(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KmDialogViewModel vm) { return; }
        if (vm.ThuChayFlash() is null) { return; }
        DaBamChay = true;
        Dong();
    }

    private void OnDoDomKm(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KmDialogViewModel vm) { return; }
        vm.ChonDoDom(LoaiDoDomMarketing.Km);
        DaBamChay = true;
        Dong();
    }

    private void OnDoDomFlash(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KmDialogViewModel vm) { return; }
        vm.ChonDoDom(LoaiDoDomMarketing.FlashSale);
        DaBamChay = true;
        Dong();
    }

    private void OnDong(object sender, RoutedEventArgs e)
    {
        DaBamChay = false;
        Dong();
    }

    private void Dong()
    {
        try { DialogResult = DaBamChay; }
        catch (InvalidOperationException) { Close(); }
    }
}
