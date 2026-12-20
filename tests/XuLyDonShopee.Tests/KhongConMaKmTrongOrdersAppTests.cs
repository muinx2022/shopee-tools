using System;
using System.IO;
using System.Linq;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Rào chắn nguồn: sau khi tách KM / Combo / Flash Sale sang tab Marketing (<c>Shopee.Marketing</c>),
/// <c>XuLyDonShopee.App</c> (Check đơn) KHÔNG còn chạy KM/Combo/Flash, KHÔNG còn nhường khung hay hoãn lượt
/// check đơn, và KHÔNG còn 3 cột KM | Combo | Flash Sale trên <c>AccountsView</c>.
/// </summary>
public sealed class KhongConMaKmTrongOrdersAppTests
{
    private static string ThuMucOrdersApp()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShopeeTools.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "app", "Orders", "XuLyDonShopee.App");
    }

    [Fact]
    public void OrdersApp_KhongConMaChayKmComboFlashHoacNhuongKhung()
    {
        var root = ThuMucOrdersApp();
        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();

        var cam = new[]
        {
            "ChayKmMoiShopAsync",
            "ChayComboMoiShopAsync",
            "ChayFlashSaleMoiShopAsync",
            "NhipLichKmAsync",
            "NhipLichComboAsync",
            "NhipLichFlashAsync",
            "NenNhuongKhung",
            "HoanVongCheckDon",
            "XinKhungKm",
            "TraKhungKm",
            "DoDomKmButton",
            "DoDomFlashButton",
            "ChayFlashSaleButton",
            "KmDialog",
        };

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var tu in cam)
            {
                Assert.DoesNotContain(tu, text, StringComparison.Ordinal);
            }
        }
    }
}
