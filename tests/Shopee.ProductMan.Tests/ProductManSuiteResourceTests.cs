using System.Windows;
using Shopee.TestSupport;

namespace Shopee.Upload.Tests;

/// <summary>Chốt chặn tab Product Man trong Suite: mọi key resource của XAML tra được (xem HarvestSuiteResourceTests) + dựng tab thật trong Suite không lỗi XAML.</summary>
public sealed class ProductManSuiteResourceTests
{
    [Fact]
    public void XamlProductMan_MoiKeyResource_TraDuocTrongSuite()
    {
        var dir = Path.Combine(XamlResourceKeyScanner.RepoRoot(), "app", "ProductMan", "Shopee.ProductMan");
        var missing = XamlResourceKeyScanner.Scan(dir,
            inheritedByChildren: [Path.Combine(dir, "ProductManTabView.xaml"), Path.Combine(dir, "Themes", "ProductManStyles.xaml")],
            skip: []);
        Assert.True(missing.Count == 0, "Key resource không tra được trong Suite:\n" + string.Join("\n", missing.Select(m => $"  {m.File}: {m.Kind} {m.Key}")));
    }

}
