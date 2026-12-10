using System.Windows;
using System.Windows.Controls;

namespace Shopee.Upload;

/// <summary>Kết quả hộp gộp: <see cref="Gop"/> = thêm vào yêu cầu đang chờ (false = tạo mới, huỷ phần còn lại); <see cref="DaGo"/> = chữ người dùng gõ (so với số SP do
/// <c>MainViewModel.GoDungSoSp</c>: gộp → TỔNG mới + còn lại, tạo mới → số SP mới).</summary>
public sealed record KetQuaGopXoa(bool Gop, string? DaGo);

/// <summary>Hộp xác nhận khi shop đang có yêu cầu xoá dở (dựng bằng code): hai nút "Thêm vào yêu cầu đang chờ" (gõ TỔNG) / "Tạo mới (huỷ phần còn lại)" (gõ số SP mới) / "Huỷ".
/// Đóng / Huỷ → null. KHÔNG tự kiểm số gõ.</summary>
internal static class MergeDeleteDialog
{
    public static KetQuaGopXoa? Ask(string question, int moi, int conLai, Window? owner)
    {
        KetQuaGopXoa? result = null;
        var input = new TextBox { Margin = new Thickness(0, 8, 0, 0), MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left, MaxLength = 12 };
        System.Windows.Automation.AutomationProperties.SetName(input, "Gõ số SP để xác nhận xoá");
        var gop = new Button { Content = $"Thêm vào yêu cầu đang chờ (gõ {moi + conLai:N0})", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var taoMoi = new Button { Content = $"Tạo mới, huỷ phần còn lại (gõ {moi:N0})", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Huỷ", MinWidth = 80, IsCancel = true };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(gop);
        buttons.Children.Add(taoMoi);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Gõ chính xác số SP của lựa chọn bạn bấm (chỉ chữ số) rồi bấm nút tương ứng:", Margin = new Thickness(0, 10, 0, 0), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
        panel.Children.Add(buttons);
        var win = new Window
        {
            Title = "Shopee Product Man — xác nhận xoá",
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            SizeToContent = SizeToContent.Height,
            Width = 560,
            MaxHeight = 700,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner,
            ShowInTaskbar = false,
        };
        gop.Click += (_, _) => { result = new KetQuaGopXoa(true, input.Text); win.DialogResult = true; };
        taoMoi.Click += (_, _) => { result = new KetQuaGopXoa(false, input.Text); win.DialogResult = true; };
        win.Loaded += (_, _) => input.Focus();
        win.ShowDialog();
        return result;
    }
}
