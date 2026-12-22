using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Shopee.Marketing;

/// <summary>Loại kết cục của một lượt chạy trên làn Marketing.</summary>
public enum KieuKetCucMarketing
{
    HoanTat,
    DangBan,
    BiHuy,
    Loi,
    KhongCoTaiKhoan,
    BiChanTinhNang,
    BanBenProductMan,
}

/// <summary>Kết cục một lượt chạy trên làn Marketing.</summary>
public sealed record KetCucMarketing(KieuKetCucMarketing Kieu, string? ThongDiep, bool DungChuoi = false);

/// <summary>Kết luận thân lượt Marketing (câu log + câu trạng thái).</summary>
internal sealed record KetLuanMarketing(string Nhat, string TrangThai, bool DungChuoi = false)
{
    public static KetLuanMarketing Chung(string cau, bool dungChuoi = false) => new(cau, cau, dungChuoi);
}

/// <summary>Dịch vụ mở hộp thoại modal của tab Marketing (Shell gán <see cref="MainWindow"/> lúc khởi động).</summary>
public static class MarketingDialogService
{
    public static Window? MainWindow { get; set; }

    public static bool ShowKm(KmDialogViewModel vm)
    {
        var dlg = new KmDialog(vm);
        if (MainWindow is { IsVisible: true } owner)
        {
            dlg.Owner = owner;
        }
        dlg.ShowDialog();
        return dlg.DaBamChay;
    }

    public static MarketingAccountInput? ShowAccountDialog(MarketingAccountDialogViewModel vm)
    {
        var dlg = new MarketingAccountDialog(vm);
        if (MainWindow is { IsVisible: true } owner)
        {
            dlg.Owner = owner;
        }
        return dlg.ShowDialog() == true ? dlg.KetQua : null;
    }

    public static bool Confirm(string message, string title)
    {
        var res = MainWindow is { IsVisible: true } owner
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        return res == MessageBoxResult.Yes;
    }

    public static void Notify(string message, string title, bool isError = false)
    {
        var icon = isError ? MessageBoxImage.Warning : MessageBoxImage.Information;
        if (MainWindow is { IsVisible: true } owner)
        {
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, icon);
        }
        else
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, icon);
        }
    }
}

/// <summary>Converter cục bộ dùng trong XAML của <c>Shopee.Marketing</c> (tự chứa để test/designer dựng được độc lập).</summary>
public sealed class BoolToVisConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var b = value is bool v && v;
        if (Invert) { b = !b; }
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class NullToVisConverter : IValueConverter
{
    public bool VisibleWhenNull { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isNull = value is null || (value is string s && string.IsNullOrWhiteSpace(s));
        var show = VisibleWhenNull ? isNull : !isNull;
        return show ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class DateOffsetConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DateTimeOffset dto ? dto.Date : (DateTime?)null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DateTime dt ? new DateTimeOffset(dt.Date, DateTimeOffset.Now.Offset) : Binding.DoNothing;
}
