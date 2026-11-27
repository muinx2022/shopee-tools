using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// GĐ15 đợt 2: luật "còn đủ điều kiện xoá" (<see cref="SellerShopDeleteRules"/>) — HÀM THUẦN, không cần Postgres. Ma trận ca: mỗi lý do loại,
/// thứ tự ưu tiên giữa các lý do, biên đúng N ngày của "bán gần nhất" và của "về app", SP không có dòng số liệu bán.
/// </summary>
public sealed class SellerShopDeleteRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 3, 0, 0, TimeSpan.Zero);
    private const int N = 30;
    private static readonly DateTimeOffset Cu = Now.AddDays(-100);

    private static SellerShopDeleteProduct Sp(long id = 1, string status = "live", DateTimeOffset? goneAt = null, DateTimeOffset? veApp = null,
        bool veAppNull = false) =>
        new(id, "SP " + id, "B" + id, status, goneAt, veAppNull ? null : veApp ?? Cu);

    private static string? Ly(SellerShopDeleteProduct? sp, SellerShopSaleItem? ban, int n = N) => SellerShopDeleteRules.LyDoLoai(sp, ban, n, Now);

    private static SellerShopSaleItem Ban(DateTimeOffset? luc, int dem = 1, bool noSku = false, bool lech = false) => new(1, luc, dem, noSku, lech);

    // ─────────────── đủ điều kiện ───────────────

    [Fact]
    public void ChuaTungCoDon_VeAppLauHon_Duoc() => Assert.Null(Ly(Sp(), Ban(null, 0)));

    [Fact]
    public void BanTruocCuaSoNgay_Duoc() => Assert.Null(Ly(Sp(), Ban(Now.AddDays(-N).AddSeconds(-1))));

    // ─────────────── từng lý do loại ───────────────

    [Fact]
    public void KhongCoDong_NotFound() => Assert.Equal("not-found", Ly(null, Ban(null, 0)));

    [Fact]
    public void DaMat_Gone() => Assert.Equal("gone", Ly(Sp(goneAt: Now.AddDays(-1)), Ban(null, 0)));

    [Theory]
    [InlineData("draft")]
    [InlineData("violation")]
    public void KhongPhaiLive_NotLive(string status) => Assert.Equal("not-live", Ly(Sp(status: status), Ban(null, 0)));

    [Fact]
    public void KhongSku_NoSku() => Assert.Equal("no-sku", Ly(Sp(), Ban(null, 0, noSku: true)));

    [Fact]
    public void TenKhongChuaSku_SkuMismatch() => Assert.Equal("sku-mismatch", Ly(Sp(), Ban(null, 0, lech: true)));

    [Fact]
    public void CoDonMaKhongRoGio_SoldUnknownTime() => Assert.Equal("sold-unknown-time", Ly(Sp(), Ban(null, 2)));

    [Fact]
    public void BanTrongCuaSo_SoldRecently() => Assert.Equal("sold-recently", Ly(Sp(), Ban(Now.AddDays(-2))));

    [Fact]
    public void BanDungBienNNgay_CoiLaCoBan_SoldRecently() => Assert.Equal("sold-recently", Ly(Sp(), Ban(Now.AddDays(-N))));

    [Fact]
    public void VeAppDungBienNNgay_DuTuoi_Duoc() => Assert.Null(Ly(Sp(veApp: Now.AddDays(-N)), Ban(null, 0)));

    [Fact]
    public void VeAppMoiHonBienMotGiay_TooNew() => Assert.Equal("too-new", Ly(Sp(veApp: Now.AddDays(-N).AddSeconds(1)), Ban(null, 0)));

    [Fact]
    public void VeAppNull_TooNew() => Assert.Equal("too-new", Ly(Sp(veAppNull: true), Ban(null, 0)));

    [Fact]
    public void KhongCoDongSoLieuBan_NotFound() => Assert.Equal("not-found", Ly(Sp(), null));

    // ─────────────── thứ tự ưu tiên ───────────────

    [Fact]
    public void DaMatVaLaNhap_ChiNoiGone() => Assert.Equal("gone", Ly(Sp(status: "draft", goneAt: Now), Ban(null, 0)));

    [Fact]
    public void NhapVaKhongSku_ChiNoiNotLive() => Assert.Equal("not-live", Ly(Sp(status: "draft"), Ban(null, 0, noSku: true)));

    [Fact]
    public void KhongSkuVaMoiVaCoBan_ChiNoiNoSku() =>
        Assert.Equal("no-sku", Ly(Sp(veApp: Now), Ban(Now.AddDays(-1), 3, noSku: true)));

    [Fact]
    public void BanGanVaMoi_NoiSoldRecentlyTruoc() => Assert.Equal("sold-recently", Ly(Sp(veApp: Now.AddDays(-1)), Ban(Now.AddDays(-1))));

    [Fact]
    public void DonKhongRoGioVaMoi_NoiSoldUnknownTimeTruoc() => Assert.Equal("sold-unknown-time", Ly(Sp(veApp: Now), Ban(null, 1)));

    // ─────────────── Days khác nhau ───────────────

    [Fact]
    public void CungSoLieu_DoiDays_DoiKetQua()
    {
        var sp = Sp(veApp: Now.AddDays(-60));
        var ban = Ban(Now.AddDays(-45));
        Assert.Null(Ly(sp, ban, 30));                         // 45 ngày trước không nằm trong 30 ngày, SP về app 60 ngày trước → đủ
        Assert.Equal("sold-recently", Ly(sp, ban, 60));       // cửa sổ 60 ngày chứa đơn 45 ngày trước
        Assert.Equal("too-new", Ly(sp, Ban(null, 0), 90));    // chưa đủ 90 ngày về app
    }

    // ─────────────── Loc: cả danh sách ───────────────

    [Fact]
    public void Loc_GiuThuTuDauVao_TachDuocVaBiLoaiKemLyDo()
    {
        var sanPham = new Dictionary<long, SellerShopDeleteProduct>
        {
            [10] = Sp(10), [20] = Sp(20), [30] = Sp(30, status: "draft"), [40] = Sp(40, goneAt: Now), [50] = Sp(50),
        };
        var ban = new Dictionary<long, SellerShopSaleItem>
        {
            [10] = new(10, null, 0), [20] = new(20, Now.AddDays(-1), 1), [30] = new(30, null, 0), [50] = new(50, Now.AddDays(-90), 5),
        };

        var v = SellerShopDeleteRules.Loc([50, 10, 20, 30, 40, 99], sanPham, ban, N, Now);

        Assert.Equal([50L, 10], v.Eligible);
        Assert.Equal([(20L, "sold-recently"), (30L, "not-live"), (40L, "gone"), (99L, "not-found")], v.Excluded.Select(e => (e.ItemId, e.Reason)));
    }

    [Fact]
    public void Loc_DanhSachRong_RongCaHai()
    {
        var v = SellerShopDeleteRules.Loc([], new Dictionary<long, SellerShopDeleteProduct>(), new Dictionary<long, SellerShopSaleItem>(), N, Now);
        Assert.Empty(v.Eligible);
        Assert.Empty(v.Excluded);
    }

    // ─────────────── chế độ manual (đợt 2b): chỉ not-found / gone / not-live ───────────────

    [Fact]
    public void ThuCong_ChiLocNotFoundGoneNotLive_KhongHoiDonTuoiSku()
    {
        Assert.Equal("not-found", SellerShopDeleteRules.LyDoLoaiThuCong(null));
        Assert.Equal("gone", SellerShopDeleteRules.LyDoLoaiThuCong(Sp(goneAt: Now)));
        Assert.Equal("not-live", SellerShopDeleteRules.LyDoLoaiThuCong(Sp(status: "draft")));
        Assert.Equal("gone", SellerShopDeleteRules.LyDoLoaiThuCong(Sp(status: "draft", goneAt: Now)));       // ưu tiên gone trước not-live (như luật unsold)
        Assert.Null(SellerShopDeleteRules.LyDoLoaiThuCong(Sp()));
        Assert.Null(SellerShopDeleteRules.LyDoLoaiThuCong(Sp(veApp: Now, veAppNull: true)));                   // mới về app / không rõ ngày: thủ công vẫn cho
    }

    [Fact]
    public void ThuCong_Loc_GiuThuTu_VaTachLyDo()
    {
        var sp = new Dictionary<long, SellerShopDeleteProduct> { [1] = Sp(1), [2] = Sp(2, status: "draft"), [3] = Sp(3, goneAt: Now), [4] = Sp(4) };
        var v = SellerShopDeleteRules.LocThuCong([4, 1, 2, 3, 99], sp);
        Assert.Equal([4L, 1], v.Eligible);
        Assert.Equal([(2L, "not-live"), (3L, "gone"), (99L, "not-found")], v.Excluded.Select(e => (e.ItemId, e.Reason)));
    }

    [Fact]
    public void MoiLyDoDeuLaHangSoCuaHopDong()
    {
        // Mọi lý do luật có thể trả nằm trong SellerShopDeleteReasons (extension / app so chuỗi theo đúng các hằng này).
        var hopLe = new[] { "not-found", "gone", "not-live", "no-sku", "sku-mismatch", "sold-unknown-time", "sold-recently", "too-new" };
        Assert.Equal(hopLe.Order(), new[]
        {
            SellerShopDeleteReasons.NotFound, SellerShopDeleteReasons.Gone, SellerShopDeleteReasons.NotLive, SellerShopDeleteReasons.NoSku,
            SellerShopDeleteReasons.SkuMismatch, SellerShopDeleteReasons.SoldUnknownTime, SellerShopDeleteReasons.SoldRecently, SellerShopDeleteReasons.TooNew,
        }.Order());
    }
}
