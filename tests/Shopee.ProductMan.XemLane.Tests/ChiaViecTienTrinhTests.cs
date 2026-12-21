using Shopee.ProductMan.XemLane;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

public class ChiaViecTienTrinhTests
{
    private static List<SpCanGan> Sp(int n, string shop = "s1")
        => Enumerable.Range(1, n).Select(i => new SpCanGan(shop, shop, "live", i.ToString())).ToList();

    [Fact]
    public void NamTramSp_NamTienTrinh_KTrong_MoiPhanMotTram()
    {
        var phan = ChiaViecTienTrinh.ChiaDeuSp(Sp(500), 5);
        Assert.Equal(5, phan.Count);
        Assert.All(phan, p => Assert.Equal(100, p.Sp.Count));
        Assert.Equal(500, phan.Sum(p => p.Sp.Count));
    }

    [Fact]
    public void NamTramSp_BaTienTrinh_KTrong_167_167_166()
    {
        var phan = ChiaViecTienTrinh.ChiaDeuSp(Sp(500), 3);
        Assert.Equal(new[] { 167, 167, 166 }, phan.Select(p => p.Sp.Count).ToArray());
    }

    [Fact]
    public void NamTramSp_K50_MuoiLo_KhongTronHaiShop()
    {
        var ds = Sp(250, "a").Concat(Sp(250, "b")).ToList();
        var lo = ChiaViecTienTrinh.CatLoSp(ds, 50);
        Assert.Equal(10, lo.Count);
        Assert.All(lo, x => Assert.Equal(50, x.Sp.Count));
        Assert.All(lo, x => Assert.True(x.Sp.Select(s => s.KhoaShop).Distinct().Count() == 1));
    }

    [Fact]
    public void ShopCon30_K50_LoDo30()
    {
        var ds = Sp(30, "a").Concat(Sp(50, "b")).ToList();
        var lo = ChiaViecTienTrinh.CatLoSp(ds, 50);
        Assert.Equal(30, lo[0].Sp.Count);
        Assert.Equal("a", lo[0].KhoaShop);
        Assert.Equal(50, lo[1].Sp.Count);
    }

    [Fact]
    public void ChiaDeuShop_SauShop_BaTienTrinh()
    {
        var phan = ChiaViecTienTrinh.ChiaDeuShop(["a", "b", "c", "d", "e", "f"], 3);
        Assert.Equal(3, phan.Count);
        Assert.All(phan, p => Assert.Equal(2, p.KhoaShop.Count));
    }

    [Fact]
    public void LaDuongMotCuaSo_ChiKhiN1VaKTrong()
    {
        Assert.True(ChiaViecTienTrinh.LaDuongMotCuaSo(1, null));
        Assert.False(ChiaViecTienTrinh.LaDuongMotCuaSo(2, null));
        Assert.False(ChiaViecTienTrinh.LaDuongMotCuaSo(1, 50));
    }

    [Fact]
    public void CatLo_KKhongHopLe_Nem()
        => Assert.Throws<ArgumentOutOfRangeException>(() => ChiaViecTienTrinh.CatLoSp(Sp(3), 0));

    [Fact]
    public void CanNhieuTienTrinh_VideoDungCaHaiO_ViecShopChiN_MoListVaXoaLiveLuonMotCuaSo()
    {
        Assert.False(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.Video, 1, null));
        Assert.True(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.Video, 1, 50));
        Assert.True(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.Video, 3, null));

        Assert.False(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.DongBo, 1, 50));
        Assert.True(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.DongBo, 3, 50));
        Assert.False(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.XoaNhap, 1, null));
        Assert.True(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.XoaNhap, 2, 50));
        Assert.False(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.UploadSp, 1, 50));
        Assert.True(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.UploadSp, 3, null));

        Assert.False(ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.XoaSpDangBan, 5, 50));
    }

    [Theory]
    [InlineData(36, 3, 50, new[] { 12, 12, 12 })]
    [InlineData(70, 3, 50, new[] { 24, 23, 23 })]
    [InlineData(200, 3, 50, new[] { 50, 50, 50, 50 })]
    [InlineData(50, 2, 20, new[] { 20, 20, 10 })]
    [InlineData(2, 3, 50, new[] { 1, 1 })]
    [InlineData(36, 1, 10, new[] { 10, 10, 10, 6 })]
    public void TaoHangViecSpChoShop_CanBangKhiNhoHonHoacBangMxK_VaCatLoKhiVuot(int tong, int n, int k, int[] kyVong)
    {
        var hang = ChiaViecTienTrinh.TaoHangViecSpChoShop("s1", Sp(tong), n, k);
        Assert.Equal(kyVong, hang.Select(v => v.SpConLai.Count).ToArray());
        Assert.Equal(tong, hang.Sum(v => v.SpConLai.Count));
        Assert.All(hang, v => Assert.True(v.SpConLai.Count <= k));
    }
}
