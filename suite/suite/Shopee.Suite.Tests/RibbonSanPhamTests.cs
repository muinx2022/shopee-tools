using System;
using System.Linq;
using System.Windows.Input;
using Shopee.Suite.ViewModels;

namespace Shopee.Suite.Tests;

/// <summary>
/// Nhóm ribbon "Sản phẩm" của tab Shopee (nút "Quản lý SP"). Test factory <c>TaoNhomSanPham</c> như <see cref="RibbonKmTests"/> — dựng cả <c>ShellViewModel</c> là khởi động module + database thật.
/// </summary>
public class RibbonSanPhamTests
{
    private sealed class LenhGia : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { }
    }

    [Fact]
    public void TaoNhomSanPham_DungTen_DungItem_DungCommand()
    {
        var lenh = new LenhGia();

        var nhom = ShellViewModel.TaoNhomSanPham(lenh);

        Assert.Equal("Sản phẩm", nhom.Title);
        var item = Assert.IsType<RibbonActionItem>(Assert.Single(nhom.Items));
        Assert.Equal("Quản lý SP", item.Title);
        Assert.Same(lenh, item.Command);
    }

    [Fact]
    public void TaoNhomSanPham_BatTatCaNhomDuoc_NhuNhomKhuyenMai()
    {
        var nhom = ShellViewModel.TaoNhomSanPham(new LenhGia());
        Assert.True(nhom.IsEnabled);
        nhom.IsEnabled = false;
        Assert.False(nhom.IsEnabled);
        nhom.IsEnabled = true;
        Assert.True(nhom.IsEnabled);
    }

    [StaFact]
    public void TaoNhomSanPham_IconTraRaHinhThat()
    {
        var app = System.Windows.Application.Current ?? new System.Windows.Application();
        var uri = new Uri("pack://application:,,,/ShopeeSuite;component/Themes/Icons.xaml", UriKind.Absolute);
        if (!app.Resources.MergedDictionaries.Any(d => d.Source == uri))
        {
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = uri });
        }

        var item = (RibbonActionItem)ShellViewModel.TaoNhomSanPham(new LenhGia()).Items.Single();

        Assert.NotNull(item.Icon);
    }
}
