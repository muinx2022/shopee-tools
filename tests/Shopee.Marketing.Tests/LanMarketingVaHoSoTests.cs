using System;
using System.IO;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing.Tests;

public sealed class LanMarketingVaHoSoTests
{
    [Fact]
    public void LanMarketing_Cong47823_TachBietHoanToanVoiChinhVaXem()
    {
        Assert.Equal(47823, LanCauNoi.Marketing.Cong);
        Assert.NotEqual(LanCauNoi.Chinh.Cong, LanCauNoi.Marketing.Cong);
        Assert.NotEqual(LanCauNoi.Xem.Cong, LanCauNoi.Marketing.Cong);

        Assert.NotEqual(LanCauNoi.Chinh.GocTamExt, LanCauNoi.Marketing.GocTamExt);
        Assert.NotEqual(LanCauNoi.Xem.GocTamExt, LanCauNoi.Marketing.GocTamExt);

        Assert.NotEqual(LanCauNoi.Chinh.DauGiet, LanCauNoi.Marketing.DauGiet);
        Assert.NotEqual(LanCauNoi.Xem.DauGiet, LanCauNoi.Marketing.DauGiet);

        Assert.DoesNotContain(LanCauNoi.Chinh.DauGiet, LanCauNoi.Marketing.DauGiet, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(LanCauNoi.Xem.DauGiet, LanCauNoi.Marketing.DauGiet, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(LanCauNoi.Marketing.DauGiet, LanCauNoi.Xem.DauGiet, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ForAccountMarketing_DatTrongThuMucMarketingRieng()
    {
        var baseDir = Path.Combine("C:", "temp-shopee");
        var pChinh = BrowserProfilePaths.ForAccount(baseDir, 42, "brave");
        var pXem = BrowserProfilePaths.ForAccountXem(baseDir, 42, "brave");
        var pMkt = BrowserProfilePaths.ForAccountMarketing(baseDir, 42, "brave");

        Assert.Equal(Path.Combine(baseDir, "profiles", "marketing", "42-brave"), pMkt);
        Assert.NotEqual(pChinh, pMkt);
        Assert.NotEqual(pXem, pMkt);
    }

    [Fact]
    public void KmLichCaNgay_KmVaComboChayCaNgay_NgayBatDauLaNgayMai()
    {
        var bayGio = new DateTime(2026, 12, 15, 14, 30, 0);
        Assert.Equal(new DateTime(2026, 12, 16), KmLichTuDong.NgayBatDau(bayGio));
        Assert.Equal(new DateTime(2026, 12, 16).AddDays(180), KmLichTuDong.NgayKetThuc(bayGio));
        Assert.Null(KmLichTuDong.HanChotLuotTuDong(bayGio, LoaiChuongTrinh.ChuongTrinhShop));
        Assert.Null(KmLichTuDong.HanChotLuotTuDong(bayGio, LoaiChuongTrinh.Combo));
        Assert.Equal(new DateTime(2026, 12, 15, 22, 15, 0), KmLichTuDong.HanChotLuotTuDong(bayGio, LoaiChuongTrinh.FlashSale));

        var cf = KmConfigRepository.MacDinh(1) with { TuDong = true, ComboBat = true, FlashBat = true };
        Assert.True(KmLichTuDong.DenGioChay(cf, bayGio, LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, bayGio, LoaiChuongTrinh.Combo));
        Assert.True(KmLichTuDong.DenGioChay(cf, bayGio, LoaiChuongTrinh.FlashSale));

        // Flash dừng sau 22:15 (không mở mới sau hạn chót Shopee)
        Assert.False(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 12, 15, 22, 15, 0), LoaiChuongTrinh.FlashSale));
        // Nhưng KM và Combo vẫn chạy được sau 22:15 vì đích là ngày mai (D+1)
        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 12, 15, 23, 10, 0), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 12, 15, 23, 10, 0), LoaiChuongTrinh.Combo));
    }

    [Fact]
    public void KmLichCaNgay_GianCach30Phut_VaTranLuotThuMoiNgay()
    {
        var lucThu = new DateTime(2026, 12, 15, 10, 0, 0);
        var cf = KmConfigRepository.MacDinh(1) with
        {
            TuDong = true,
            LanThuTuDong = lucThu,
            ComboBat = true,
            ComboLanThuTuDong = lucThu,
            FlashBat = true,
            FlashLanThuTuDong = lucThu,
        };

        Assert.False(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(29), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.False(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(29), LoaiChuongTrinh.Combo));
        Assert.False(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(29), LoaiChuongTrinh.FlashSale));

        Assert.True(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(30), LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(30), LoaiChuongTrinh.Combo));
        Assert.True(KmLichTuDong.DenGioChay(cf, lucThu.AddMinutes(30), LoaiChuongTrinh.FlashSale));

        Assert.Equal(5, KmLichTuDong.TranLuotThuMoiNgay(LoaiChuongTrinh.ChuongTrinhShop));
        Assert.Equal(5, KmLichTuDong.TranLuotThuMoiNgay(LoaiChuongTrinh.Combo));
        Assert.Equal(10, KmLichTuDong.TranLuotThuMoiNgay(LoaiChuongTrinh.FlashSale));
    }

    [Fact]
    public void LanMarketingWorker_CongVaDauGietTachBietHoanToan()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LanCauNoi.MarketingWorker(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LanCauNoi.MarketingWorker(-1));

        var workers = Enumerable.Range(1, 4).Select(LanCauNoi.MarketingWorker).ToList();
        Assert.Equal(new[] { 47841, 47842, 47843, 47844 }, workers.Select(w => w.Cong).ToArray());

        var xemWorkers = Enumerable.Range(1, 4).Select(LanCauNoi.XemWorker).ToList();
        var cacLanCoDinh = new[] { LanCauNoi.Chinh, LanCauNoi.Xem, LanCauNoi.Marketing }.Concat(xemWorkers).ToList();

        for (var i = 0; i < workers.Count; i++)
        {
            var w = workers[i];
            Assert.StartsWith(LanCauNoi.TienToTenMarketingWorker, w.Ten, StringComparison.Ordinal);
            Assert.False(LanCauNoi.LaCuaSoXem(w));

            foreach (var khac in cacLanCoDinh)
            {
                Assert.NotEqual(khac.Cong, w.Cong);
                Assert.NotEqual(khac.GocTamExt, w.GocTamExt);
                Assert.DoesNotContain(khac.DauGiet, w.DauGiet, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(w.DauGiet, khac.DauGiet, StringComparison.OrdinalIgnoreCase);
            }

            for (var j = i + 1; j < workers.Count; j++)
            {
                var w2 = workers[j];
                Assert.NotEqual(w.Cong, w2.Cong);
                Assert.NotEqual(w.GocTamExt, w2.GocTamExt);
                Assert.DoesNotContain(w.DauGiet, w2.DauGiet, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(w2.DauGiet, w.DauGiet, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
