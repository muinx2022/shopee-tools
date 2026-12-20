using System;
using System.Linq;
using System.Windows.Input;
using Shopee.Suite.ViewModels;

namespace Shopee.Suite.Tests;

/// <summary>
/// Nhóm ribbon "Khuyến mãi" của tab Marketing (sau khi tách khỏi tab Shopee).
/// </summary>
public class RibbonKmTests
{
    private sealed class LenhGia : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { }
    }

    [Fact]
    public void TaoNhomMarketing_DungTen_DungBaNut_VaTrangThai()
    {
        var moForm = new LenhGia();
        var dung = new LenhGia();
        var dong = new LenhGia();
        var status = new RibbonTextItem("Trạng thái") { Text = "Sẵn sàng" };

        var nhom = ShellViewModel.TaoNhomMarketing(moForm, dung, dong, status);

        Assert.Equal("Khuyến mãi", nhom.Title);
        var actions = nhom.Items.OfType<RibbonActionItem>().ToList();
        Assert.Equal(3, actions.Count);
        Assert.Equal("KM của Shop", actions[0].Title);
        Assert.Same(moForm, actions[0].Command);
        Assert.Equal("Dừng", actions[1].Title);
        Assert.Same(dung, actions[1].Command);
        Assert.Equal("Đóng cửa sổ", actions[2].Title);
        Assert.Same(dong, actions[2].Command);

        var txt = Assert.Single(nhom.Items.OfType<RibbonTextItem>());
        Assert.Same(status, txt);
    }

    [StaFact]
    public void TaoNhomMarketing_MoiIconTraRaHinhThat()
    {
        NapTuDienIcon();

        var nhom = ShellViewModel.TaoNhomMarketing(new LenhGia(), new LenhGia(), new LenhGia());
        foreach (var item in nhom.Items.OfType<RibbonActionItem>())
        {
            Assert.NotNull(item.Icon);
        }
    }

    private static void NapTuDienIcon()
    {
        var app = System.Windows.Application.Current ?? new System.Windows.Application();
        var uri = new Uri("pack://application:,,,/ShopeeSuite;component/Themes/Icons.xaml", UriKind.Absolute);
        if (!app.Resources.MergedDictionaries.Any(d => d.Source == uri))
        {
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = uri });
        }
    }
}
