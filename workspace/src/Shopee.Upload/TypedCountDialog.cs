using System.Windows;
using System.Windows.Controls;

namespace Shopee.Upload;

/// <summary>Hộp "gõ đúng số SP để xác nhận xoá" (dựng bằng code, không XAML). Trả chữ user gõ khi bấm "Xoá"; huỷ / đóng → null. Việc so với số SP do
/// <c>MainViewModel.GoDungSoSp</c> làm — hộp này KHÔNG tự kiểm (nút luôn bấm được, gõ sai thì coi như huỷ và báo ở màn).</summary>
internal static class TypedCountDialog
{
    public static string? Ask(string question, int count, Window? owner)
    {
        string? result = null;
        var input = new TextBox { Margin = new Thickness(0, 8, 0, 0), MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left, MaxLength = 12 };
        System.Windows.Automation.AutomationProperties.SetName(input, "Gõ số SP để xác nhận xoá");
        var ok = new Button { Content = "Xoá", MinWidth = 80, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "Huỷ", MinWidth = 80, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = $"Gõ chính xác số {count:N0} SP (chỉ chữ số: {count}) để xác nhận:", Margin = new Thickness(0, 10, 0, 0), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
        panel.Children.Add(buttons);
        var win = new Window
        {
            Title = "Shopee Product Man — xác nhận xoá",
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            SizeToContent = SizeToContent.Height,
            Width = 520,
            MaxHeight = 640,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner,
            ShowInTaskbar = false,
        };
        ok.Click += (_, _) => { result = input.Text; win.DialogResult = true; };
        win.Loaded += (_, _) => input.Focus();
        win.ShowDialog();
        return result;
    }
}
