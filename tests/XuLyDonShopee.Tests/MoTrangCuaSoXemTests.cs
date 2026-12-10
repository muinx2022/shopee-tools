using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;

namespace XuLyDonShopee.Tests;

/// <summary>GĐ3: Product Man mở link SP trên cửa sổ Xem (hồ sơ Xem) qua <see cref="AccountsViewModel.MoTrangTrenCuaSoXemAsync"/>. Không chạy Brave thật.</summary>
public class MoTrangCuaSoXemTests
{
    [Theory]
    [InlineData("https://shopee.vn/product/1/2", true)]
    [InlineData("http://shopee.vn/x", true)]
    [InlineData("file:///C:/windows/system32/calc.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("calc.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void LaUrlMoDuoc_ChiHttpHttps(string? url, bool mong)
        => Assert.Equal(mong, AccountsViewModel.LaUrlMoDuoc(url));

    [Fact]
    public void DoiSoMoTrang_HoSoXemVaUrl_MoiThuMotDoiSo_KhongNoiChuoi()
    {
        var args = AccountsViewModel.DoiSoMoTrang(@"C:\h o so\xem", "https://shopee.vn/p?a=1&b=2");
        Assert.Equal(["--user-data-dir=" + @"C:\h o so\xem", "https://shopee.vn/p?a=1&b=2"], args);
    }

    [Fact]
    public async Task KhongCoCuaSoXem_KhongMoGi_TraFalse()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path, id => throw new InvalidOperationException());
        var vm = new AccountsViewModel(services);
        var goi = 0;
        vm.PhongLenhMoTrang = (_, _) => { goi++; return true; };

        Assert.False(vm.CuaSoHoSoXemDangMo);
        Assert.False(await vm.MoTrangTrenCuaSoXemAsync("https://shopee.vn/product/1/2", 123));
        Assert.Equal(0, goi);
    }
}
