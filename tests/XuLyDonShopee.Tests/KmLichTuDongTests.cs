using System;
using System.Collections.Generic;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Luật thuần <see cref="KmLichTuDong"/> sau khi tách tab Marketing:
/// KM &amp; Combo chạy CẢ NGÀY <c>[0,24)</c> với ngày bắt đầu mặc định <b>D+1</b> (<c>D+1 → D+1+180</c>),
/// Flash Sale chạy CẢ NGÀY <c>[0,23)</c> với hạn shop mới <b>22:15</b>, giãn cách thử lại 30 phút,
/// không còn khái niệm nhường khung hay hoãn check đơn.
/// </summary>
public class KmLichTuDongTests
{
    private static KmConfig Cf(bool tuDong, int soNgay, DateTime? lanCuoi, DateTime? lanThu = null)
        => new(1, tuDong, soNgay, 5, "09:30", "10:30", lanCuoi, lanThu);

    [Fact]
    public void HaiMocKhoang_LaNgayMai_VaNgayMaiCong180_VaBoPhanGio()
    {
        Assert.Equal(180, KmLichTuDong.SoNgayDatTruoc);

        var bamTay = new DateTime(2026, 8, 26, 13, 28, 0);
        Assert.Equal(new DateTime(2026, 8, 27), KmLichTuDong.NgayBatDau(bamTay));
        Assert.Equal(new DateTime(2026, 8, 27).AddDays(180), KmLichTuDong.NgayKetThuc(bamTay));

        var cuoiNgay = new DateTime(2026, 8, 19, 23, 59, 59);
        Assert.Equal(TimeSpan.Zero, KmLichTuDong.NgayBatDau(cuoiNgay).TimeOfDay);
        Assert.Equal(TimeSpan.Zero, KmLichTuDong.NgayKetThuc(cuoiNgay).TimeOfDay);
    }

    [Theory]
    [InlineData(2027, 1, 1, 2027, 6, 30)]
    [InlineData(2027, 10, 1, 2028, 3, 29)]
    [InlineData(2028, 1, 1, 2028, 6, 29)]
    public void KhoangLuonDaiDung180NgayLich(int nBd, int tBd, int dBd, int nKt, int tKt, int dKt)
    {
        var bd = new DateTime(nBd, tBd, dBd);
        Assert.Equal(new DateTime(nKt, tKt, dKt), KmLichTuDong.NgayKetThucTuNgayBatDau(bd));
        Assert.Equal(180, (KmLichTuDong.NgayKetThucTuNgayBatDau(bd) - bd).TotalDays);
    }

    [Fact]
    public void TrongKhung_MaTranDu24Gio_CaNgay()
    {
        var mong = new Dictionary<LoaiChuongTrinh, (int Mo, int Dong)>
        {
            [LoaiChuongTrinh.ChuongTrinhShop] = (0, 24),
            [LoaiChuongTrinh.Combo] = (0, 24),
            [LoaiChuongTrinh.FlashSale] = (0, 23),
        };

        for (var gio = 0; gio < 24; gio++)
        {
            var moc = new DateTime(2026, 8, 19, gio, 30, 0);
            foreach (var (loai, khung) in mong)
            {
                var trong = gio >= khung.Mo && gio < khung.Dong;
                Assert.Equal(trong, KmLichTuDong.TrongKhung(moc, loai));
                Assert.Equal(khung, KmLichTuDong.Khung(loai));
            }
        }
    }

    [Fact]
    public void DenGioChay_TatTuDong_ThiKHONG_chay()
    {
        var bayGio = new DateTime(2026, 8, 19, 10, 0, 0);
        Assert.False(KmLichTuDong.DenGioChay(Cf(tuDong: false, 3, null), bayGio, LoaiChuongTrinh.ChuongTrinhShop));
    }

    [Fact]
    public void DenGioChay_ChuaChayLanNao_ChayDuocMoiGioTrongNgay()
    {
        var cf = Cf(true, 3, null);
        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 19, 0, 5, 0), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 19, 14, 30, 0), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 19, 23, 45, 0), LoaiChuongTrinh.ChuongTrinhShop));
    }

    [Fact]
    public void DenGioChay_ChuaDuSoNgay_ThiKHONG_chay()
    {
        var cf = Cf(true, 3, new DateTime(2026, 8, 18, 14, 30, 0));
        Assert.False(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 20, 23, 0, 0), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 21, 0, 5, 0), LoaiChuongTrinh.ChuongTrinhShop));
    }

    [Fact]
    public void DenGioChay_SoNgay0HoacAm_ThiVanCoiLa1Ngay()
    {
        var cf = Cf(true, 0, new DateTime(2026, 8, 19, 2, 30, 0));
        Assert.False(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 19, 15, 0, 0), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 20, 0, 10, 0), LoaiChuongTrinh.ChuongTrinhShop));
    }

    [Fact]
    public void DenGioChay_GianCach30PhutSauLuotThuHong()
    {
        var lucThu = new DateTime(2026, 8, 19, 10, 0, 0);
        var cf = Cf(true, 3, lanCuoi: null, lanThu: lucThu);
        Assert.False(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(1), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.False(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(29), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(30), LoaiChuongTrinh.ChuongTrinhShop));
    }

    [Fact]
    public void HanChotLuotTuDong_KmVaComboNull_Flash2215()
    {
        var bayGio = new DateTime(2026, 8, 19, 10, 5, 0);
        Assert.Null(KmLichTuDong.HanChotLuotTuDong(bayGio, LoaiChuongTrinh.ChuongTrinhShop));
        Assert.Null(KmLichTuDong.HanChotLuotTuDong(bayGio, LoaiChuongTrinh.Combo));
        Assert.Equal(new DateTime(2026, 8, 19, 22, 15, 0),
            KmLichTuDong.HanChotLuotTuDong(bayGio, LoaiChuongTrinh.FlashSale));
    }

    [Theory]
    [InlineData(22, 14, true)]
    [InlineData(22, 15, false)]
    [InlineData(22, 30, false)]
    public void ConDuocBatDauShopMoi_MaTran(int gio, int phut, bool mongDoi)
    {
        var hanChot = new DateTime(2026, 8, 19, 22, 15, 0);
        Assert.Equal(mongDoi, KmLichTuDong.ConDuocBatDauShopMoi(new DateTime(2026, 8, 19, gio, phut, 0), hanChot));
    }

    [Fact]
    public void ConDuocBatDauShopMoi_HanNull_LuonTrue()
    {
        Assert.True(KmLichTuDong.ConDuocBatDauShopMoi(new DateTime(2026, 8, 19, 23, 59, 0), null));
    }
}
