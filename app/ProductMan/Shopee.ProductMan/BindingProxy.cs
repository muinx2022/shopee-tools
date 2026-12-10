using System.Windows;

namespace Shopee.Upload;

/// <summary>Cầu nối DataContext cho phần tử KHÔNG nằm trong cây hiển thị (cột <c>GridViewColumn</c>): khai ở <c>Resources</c> với
/// <c>Data="{Binding}"</c>, rồi dùng <c>{Binding Data.Xxx, Source={StaticResource proxy}}</c>. Dùng để ẩn / hiện cột ô tick chọn SP (độ rộng 0).</summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy), new UIPropertyMetadata(null));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}
