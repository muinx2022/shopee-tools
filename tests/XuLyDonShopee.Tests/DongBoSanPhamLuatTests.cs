using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Phần THUẦN còn lại của bộ "Đồng bộ SP" cũ: đọc gói <c>productShop</c> của lệnh <c>readSyncShop</c> (<see cref="DongBoSanPham.PhanTichShop"/>) — dùng cho "Mở shop" / xác minh shop trước khi xoá bản nháp.
/// Việc đọc dần danh sách SP + đẩy Hub đã bỏ khỏi vòng check đơn (10/12/2026).
/// </summary>
public class DongBoSanPhamLuatTests
{
    /// <summary>Danh sách mã lỗi hai phía phải là MỘT: JS sinh <c>loai</c>, C# lọc theo nó — lệch là loại lạ bị xếp "khac" mà không ai biết.</summary>
    [Fact]
    public void CacLoaiLoi_KhopBanExtension()
    {
        var js = File.ReadAllText(Path.Combine(GocRepo(), "extensions", "shopee-orders", "flow-product-sync.js"));
        var m = Regex.Match(js, @"LOAI_LOI_DONG_BO\s*=\s*Object\.freeze\(\[(?<ds>[^\]]+)\]\)", RegexOptions.Singleline);
        Assert.True(m.Success, "không thấy LOAI_LOI_DONG_BO trong flow-product-sync.js");
        var jsLoai = Regex.Matches(m.Groups["ds"].Value, "\"([^\"]+)\"").Select(x => x.Groups[1].Value).OrderBy(x => x).ToArray();
        Assert.Equal(DongBoSanPham.CacLoaiLoi.OrderBy(x => x).ToArray(), jsLoai);
    }

    [Fact]
    public void PhanTichShop_Ok_DocShopIdVaTen()
    {
        var r = DongBoSanPham.PhanTichShop("{\"ok\":true,\"shopId\":777,\"shopName\":\"Shop A\"}");
        Assert.True(r.Ok);
        Assert.Equal(777, r.ShopId);
        Assert.Equal("Shop A", r.ShopName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("rác")]
    [InlineData("[1]")]
    [InlineData("{\"ok\":true}")]
    [InlineData("{\"ok\":true,\"shopId\":0}")]
    [InlineData("{\"ok\":true,\"shopId\":\"7\"}")]
    public void PhanTichShop_RacHoacThieu_LaLoi_KhongNem(string? json)
    {
        var r = DongBoSanPham.PhanTichShop(json);
        Assert.False(r.Ok);
        Assert.Equal(DongBoSanPham.LoiKhac, r.Loai);
    }

    [Fact]
    public void PhanTichShop_GoiLoi_GiuLoai()
    {
        var r = DongBoSanPham.PhanTichShop("{\"ok\":false,\"loai\":\"chan-bot\",\"error\":\"x\"}");
        Assert.False(r.Ok);
        Assert.Equal("chan-bot", r.Loai);
        Assert.Equal("x", r.Loi);
        Assert.Equal("khac", DongBoSanPham.PhanTichShop("{\"ok\":false,\"loai\":\"la\"}").Loai);
    }

    [Fact]
    public void PhanTichShop_TenCoSurrogateLe_KhongNem_ThayFFFD()
    {
        var r = DongBoSanPham.PhanTichShop("{\"ok\":true,\"shopId\":5,\"shopName\":\"A\\ud83dB\"}");
        Assert.True(r.Ok);
        Assert.Equal("A�B", r.ShopName);
    }

    private static string GocRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeTools.sln")))
        {
            d = d.Parent;
        }

        Assert.NotNull(d);
        return d!.FullName;
    }
}
