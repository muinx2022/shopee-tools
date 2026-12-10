namespace XuLyDonShopee.Tests;

/// <summary>
/// Quét mã nguồn Orders.App: làn Xem (cửa sổ list shop, Mở shop, Tự động Product Man) thuộc <c>Shopee.ProductMan.XemLane</c>; Orders.App không được chứa lại ký hiệu của nó
/// (plan 2026-12-10-cua-so-list-shop-ve-product-man). Ngoại lệ DUY NHẤT được phép: đổi kiểu đăng nhập xoá cả hai hồ sơ (<c>ForAccountXem</c> ở <c>AccountsViewModel.Form.cs</c>).
/// </summary>
public class KhongConMaXemLaneTrongOrdersTests
{
    private static readonly string[] CamKyHieu =
    [
        "MoTrenHoSoXem", "QuanLySpViewModel", "QuanLySpWindow", "LanCauNoi.Xem", "od-ho-so-xem", "CuaSoHoSoXem", "DangMoHoSoXem", "TaiKhoanCuaSoHoSoXem",
        "MoListShopCommand", "ThanMoListShop", "ThanQuanLySp", "ChayTuDongAsync", "MoMoShopAsync", "HoiMoShop", "IMoShopXuLy", "MoShopPipeServer",
        "ChayQuanLySpMoiShopAsync", "_xemThoatTcs", "_xemTungChay", "_xemDangMo", "_xemCuaSo", "DonTamLanXem", "ShowQuanLySp",
    ];

    private static string GocRepo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShopeeTools.sln"))) { return dir.FullName; }
        }

        throw new FileNotFoundException("Không thấy ShopeeTools.sln");
    }

    private static IEnumerable<string> FileNguon()
    {
        var goc = Path.Combine(GocRepo(), "app", "Orders", "XuLyDonShopee.App");
        return Directory.EnumerateFiles(goc, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml"))
                        && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void OrdersApp_KhongChuaKyHieuCuaLanXem()
    {
        var viPham = new List<string>();
        foreach (var f in FileNguon())
        {
            var noiDung = File.ReadAllText(f);
            foreach (var k in CamKyHieu)
            {
                if (noiDung.Contains(k, StringComparison.Ordinal)) { viPham.Add($"{Path.GetFileName(f)}: {k}"); }
            }
        }

        Assert.True(viPham.Count == 0, "Orders.App còn ký hiệu của làn Xem: " + string.Join("; ", viPham));
    }

    [Fact]
    public void ForAccountXem_ChiConODoiKieuDangNhap_AccountsViewModelForm()
    {
        var dung = FileNguon().Where(f => File.ReadAllText(f).Contains("ForAccountXem", StringComparison.Ordinal)).Select(Path.GetFileName).ToArray();

        Assert.Equal(new[] { "AccountsViewModel.Form.cs" }, dung);
    }

    [Fact]
    public void OrdersApp_KhongThamChieuProjectXemLane()
    {
        var csproj = File.ReadAllText(Path.Combine(GocRepo(), "app", "Orders", "XuLyDonShopee.App", "XuLyDonShopee.App.csproj"));

        Assert.DoesNotContain("XemLane", csproj);
    }
}
