using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace Shopee.Upload.Import;

/// <summary>Hộp thoại WPF thật của hai nút nhập (GĐ5c). Dựng bằng code — chỉ là bảng + vài nút, theo theme của app.</summary>
public sealed class WpfImportPrompts : IImportPrompts
{
    private const string Title = "Shopee Product Man";

    private static Window? Owner => Application.Current?.MainWindow is { IsVisible: true } w ? w : null;

    public string? PickPasswordFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Chọn file Excel mật khẩu shop (.xlsx)",
            Filter = "Excel (*.xlsx)|*.xlsx",
            CheckFileExists = true,
        };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public OverwriteChoice AskOverwrite(int accounts, int fields)
    {
        var win = NewDialog("Ô đã có giá trị khác", 520, 230);
        var choice = OverwriteChoice.Cancel;
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = $"{accounts} tài khoản có {fields} ô (tài khoản / mật khẩu / email) đang có giá trị KHÁC giá trị trong file.\n" +
                   "Chọn một cách cho cả lượt nhập:",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14),
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        void Add(string text, OverwriteChoice c, bool isDefault = false, bool isCancel = false)
        {
            var b = new Button { Content = text, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
            b.Click += (_, _) => { choice = c; win.DialogResult = c != OverwriteChoice.Cancel; };
            buttons.Children.Add(b);
        }
        Add("Ghi đè tất cả", OverwriteChoice.OverwriteAll);
        Add("Chỉ điền ô trống", OverwriteChoice.FillEmptyOnly, isDefault: true);
        Add("Huỷ", OverwriteChoice.Cancel, isCancel: true);
        root.Children.Add(buttons);
        win.Content = root;
        win.ShowDialog();
        return choice;
    }

    public void ShowSummary(string title, string text, bool isError = false)
    {
        var icon = isError ? MessageBoxImage.Warning : MessageBoxImage.Information;
        if (Owner is { } o) MessageBox.Show(o, text, $"{Title} — {title}", MessageBoxButton.OK, icon);
        else MessageBox.Show(text, $"{Title} — {title}", MessageBoxButton.OK, icon);
    }

    private static Window NewDialog(string title, double width, double height)
    {
        var w = new Window
        {
            Title = $"{Title} — {title}",
            Width = width,
            Height = height,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.CanResize,
            WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = Owner,
        };
        w.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
        w.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        w.FontSize = 12.5;
        return w;
    }
}
