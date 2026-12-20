using System.Windows;
using System.Windows.Controls;

namespace Shopee.Marketing;

public partial class MarketingView : UserControl
{
    public MarketingView()
    {
        InitializeComponent();
        LogBox.TextChanged += (_, _) => LogBox.ScrollToEnd();
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrEmpty(LogBox.Text))
            {
                Clipboard.SetText(LogBox.Text);
            }
        }
        catch { /* bỏ qua lỗi clipboard bận */ }
    }
}
