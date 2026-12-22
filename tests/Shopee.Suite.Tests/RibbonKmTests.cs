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

    [StaFact]
    public void TaoNhomTaiKhoanMarketing_DungNamNut_VaMoiIconTraRaHinhThat()
    {
        NapTuDienIcon();

        var chonTatCa = new LenhGia();
        var chay = new LenhGia();
        var them = new LenhGia();
        var sua = new LenhGia();
        var xoa = new LenhGia();
        var nhom = ShellViewModel.TaoNhomTaiKhoanMarketing(chonTatCa, chay, them, sua, xoa);

        Assert.Equal("Tài khoản", nhom.Title);
        var actions = nhom.Items.OfType<RibbonActionItem>().ToList();
        Assert.Equal(5, actions.Count);
        Assert.Equal("Chọn tất cả", actions[0].Title);
        Assert.Same(chonTatCa, actions[0].Command);
        Assert.Equal("Chạy", actions[1].Title);
        Assert.Same(chay, actions[1].Command);
        Assert.Equal("Thêm", actions[2].Title);
        Assert.Same(them, actions[2].Command);
        Assert.Equal("Sửa", actions[3].Title);
        Assert.Same(sua, actions[3].Command);
        Assert.Equal("Xóa", actions[4].Title);
        Assert.Same(xoa, actions[4].Command);
        foreach (var item in actions)
        {
            Assert.NotNull(item.Icon);
        }
    }

    [Fact]
    public void StandaloneMarketingServices_HoatDongDocLapKhongCanCheckDon()
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mkt-standalone-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        var dbPath = System.IO.Path.Combine(dir, "marketing-accounts.db");
        try
        {
            var store = new Shopee.Marketing.MarketingAccountStore(dbPath);
            var svc = new Shopee.Suite.Infrastructure.StandaloneMarketingServices(store, thuMucNhatKy: dir);
            Assert.True(svc.CanManageAccounts);
            Assert.False(svc.CanImportFromCheckDon);

            var saved = svc.SaveAccount(new Shopee.Marketing.MarketingAccountInput(0, "solo@shop.vn", "pw", "", ""));
            Assert.True(saved.Ok);
            Assert.Single(svc.GetAccounts());
            Assert.Equal(3, svc.KmConfig.Get(saved.Account!.Id).SoNgay);
            Assert.Null(svc.DeleteAccount(saved.Account.Id));
            Assert.Empty(svc.GetAccounts());
        }
        finally
        {
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(conn);
            }
            try { System.IO.Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [StaFact]
    public void ImplicitButtonStyle_KhiHover_KhongGhiDeBackgroundCuaNutMau()
    {
        var app = System.Windows.Application.Current ?? new System.Windows.Application();
        var themeUri = new Uri("pack://application:,,,/ShopeeSuite;component/Themes/Theme.xaml", UriKind.Absolute);
        var theme = new System.Windows.ResourceDictionary { Source = themeUri };
        var daThem = false;
        if (!app.Resources.MergedDictionaries.Any(d => d.Source == themeUri))
        {
            app.Resources.MergedDictionaries.Add(theme);
            daThem = true;
        }

        try
        {
            var style = theme[typeof(System.Windows.Controls.Button)] as System.Windows.Style;
            Assert.NotNull(style);

            var btn = new System.Windows.Controls.Button
            {
                Style = style,
                Content = "Nút màu",
                Background = System.Windows.Media.Brushes.OrangeRed,
                Foreground = System.Windows.Media.Brushes.White,
            };
            btn.Measure(new System.Windows.Size(200, 50));
            btn.Arrange(new System.Windows.Rect(0, 0, 200, 50));
            btn.UpdateLayout();

            var bd = btn.Template.FindName("PART_bd", btn) as System.Windows.Controls.Border;
            var hover = btn.Template.FindName("PART_hover", btn) as System.Windows.Controls.Border;
            var presenter = btn.Template.FindName("PART_ContentPresenter", btn) as System.Windows.Controls.ContentPresenter;

            Assert.NotNull(bd);
            Assert.NotNull(hover);
            Assert.NotNull(presenter);
            Assert.Same(System.Windows.Media.Brushes.OrangeRed, bd!.Background);
            Assert.False(hover!.IsHitTestVisible);

            var parentGrid = System.Windows.Media.VisualTreeHelper.GetParent(hover) as System.Windows.Controls.Grid;
            Assert.NotNull(parentGrid);
            Assert.Same(parentGrid, System.Windows.Media.VisualTreeHelper.GetParent(presenter!));
            Assert.True(parentGrid!.Children.IndexOf(hover) < parentGrid.Children.IndexOf(presenter!));

            foreach (var prop in new[] { System.Windows.UIElement.IsMouseOverProperty, System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty })
            {
                var trigger = btn.Template.Triggers.OfType<System.Windows.Trigger>()
                    .FirstOrDefault(t => t.Property == prop && Equals(t.Value, true));
                Assert.NotNull(trigger);
                Assert.DoesNotContain(trigger!.Setters.OfType<System.Windows.Setter>(),
                    s => s.TargetName == "PART_bd" && s.Property == System.Windows.Controls.Border.BackgroundProperty);
                var hoverSetter = trigger.Setters.OfType<System.Windows.Setter>()
                    .FirstOrDefault(s => s.TargetName == "PART_hover" && s.Property == System.Windows.Controls.Border.BackgroundProperty);
                Assert.NotNull(hoverSetter);
                var scb = Assert.IsType<System.Windows.Media.SolidColorBrush>(hoverSetter!.Value);
                Assert.True(scb.Color.R == 0 && scb.Color.G == 0 && scb.Color.B == 0 && scb.Color.A > 0 && scb.Color.A <= 0x7F,
                    $"Theme.xaml ({prop.Name}): PART_hover.Background phải là đen bán trong suốt, thực tế={scb.Color}.");
            }

            // Kiểm tra XML đồng bộ cho cả Shopee.App, Workspace và ProductMan.
            var repoRoot = TimThuMucGocRepo();
            foreach (var relPath in new[]
            {
                System.IO.Path.Combine("app", "Shopee.App", "Themes", "Theme.xaml"),
                System.IO.Path.Combine("app", "Harvest", "Shopee.Workspace", "Themes", "Theme.xaml"),
                System.IO.Path.Combine("app", "ProductMan", "Shopee.ProductMan", "Themes", "ProductManStyles.xaml"),
            })
            {
                var fullPath = System.IO.Path.Combine(repoRoot, relPath);
                Assert.True(System.IO.File.Exists(fullPath), $"Không tìm thấy {fullPath}");
                var doc = System.Xml.Linq.XDocument.Load(fullPath);
                System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
                System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

                var btnStyle = doc.Root!.Elements(ns + "Style")
                    .FirstOrDefault(e => e.Attribute(x + "Key") == null && e.Attribute("TargetType")?.Value == "{x:Type Button}");
                Assert.True(btnStyle != null, $"{relPath}: thiếu implicit Button Style.");

                var grid = btnStyle!.Descendants(ns + "ControlTemplate")
                    .SelectMany(e => e.Elements(ns + "Border"))
                    .FirstOrDefault(b => b.Attribute(x + "Name")?.Value == "PART_bd")?.Element(ns + "Grid");
                Assert.True(grid != null, $"{relPath}: thiếu Grid bên trong PART_bd.");

                var gridChildren = grid!.Elements().ToList();
                var hoverEl = gridChildren.FirstOrDefault(e => e.Name == ns + "Border" && e.Attribute(x + "Name")?.Value == "PART_hover");
                var presenterEl = gridChildren.FirstOrDefault(e => e.Name == ns + "ContentPresenter" && e.Attribute(x + "Name")?.Value == "PART_ContentPresenter");
                Assert.True(hoverEl != null, $"{relPath}: thiếu PART_hover.");
                Assert.True(presenterEl != null, $"{relPath}: thiếu PART_ContentPresenter.");
                Assert.Equal("False", hoverEl!.Attribute("IsHitTestVisible")?.Value);
                Assert.True(gridChildren.IndexOf(hoverEl) < gridChildren.IndexOf(presenterEl!),
                    $"{relPath}: PART_hover phải nằm trước PART_ContentPresenter.");

                var triggers = btnStyle.Descendants(ns + "ControlTemplate.Triggers")
                    .SelectMany(e => e.Elements(ns + "Trigger")).ToList();
                foreach (var propName in new[] { "IsMouseOver", "IsPressed" })
                {
                    var tr = triggers.FirstOrDefault(t =>
                        t.Attribute("Property")?.Value == propName && t.Attribute("Value")?.Value == "True");
                    Assert.True(tr != null, $"{relPath}: thiếu trigger {propName}=True.");
                    Assert.DoesNotContain(tr!.Elements(ns + "Setter"),
                        s => s.Attribute("TargetName")?.Value == "PART_bd" && s.Attribute("Property")?.Value == "Background");
                    var hoverSetter = tr.Elements(ns + "Setter")
                        .FirstOrDefault(s => s.Attribute("TargetName")?.Value == "PART_hover" && s.Attribute("Property")?.Value == "Background");
                    Assert.True(hoverSetter != null, $"{relPath}: thiếu setter PART_hover.Background ở {propName}.");
                    var hex = hoverSetter!.Attribute("Value")?.Value ?? "";
                    Assert.Matches("^#[0-9A-Fa-f]{2}000000$", hex);
                    var alpha = Convert.ToByte(hex.Substring(1, 2), 16);
                    Assert.InRange(alpha, (byte)0x01, (byte)0x7F);
                }
            }
        }
        finally
        {
            if (daThem)
            {
                app.Resources.MergedDictionaries.Remove(theme);
            }
        }
    }

    private static string TimThuMucGocRepo()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "ShopeeTools.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new System.IO.DirectoryNotFoundException("Không tìm thấy ShopeeTools.sln khi đi ngược từ BaseDirectory.");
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
