using System;
using System.Linq;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Luật thuần cho lịch Flash Sale (<see cref="KmLichTuDong"/> + mặc định cột <c>flash_bat</c> trong DB).
/// Các bài test vòng chạy và giao diện tab Marketing nằm ở <c>Shopee.Marketing.Tests</c>.
/// </summary>
public class FlashLichTuDongTests
{
    private static KmConfig Cf(long id = 1, bool flashBat = false, DateTime? flashChayCuoi = null,
                               DateTime? flashLanThu = null, string owner = "")
        => new(id, TuDong: false, SoNgay: 3, PhanTram: 5, GioBatDau: "09:30", GioKetThuc: "10:30",
               LanChayCuoi: null)
        {
            FlashBat = flashBat,
            FlashLanChayCuoi = flashChayCuoi,
            FlashLanThuTuDong = flashLanThu,
            OwnerMachine = owner,
        };

    [Fact]
    public void FlashBat_MacDinhTAT_OMoiCua()
    {
        Assert.False(KmConfigRepository.MacDinh(7).FlashBat);

        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        services.Accounts.Insert(new Account { Email = "f@mail.com", Password = "p" });
        var id = services.Accounts.GetAll().First().Id;

        Assert.False(services.KmConfig.Get(id).FlashBat);

        using (var conn = services.Database.OpenConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO km_config
                                    (account_id, tu_dong, so_ngay, phan_tram, gio_bat_dau, gio_ket_thuc)
                                VALUES ($id, 1, 3, 5, '09:30', '10:30');";
            cmd.Parameters.AddWithValue("$id", id + 100);
            cmd.ExecuteNonQuery();
        }
        Assert.False(services.KmConfig.Get(id + 100).FlashBat);

        services.KmConfig.Save(Cf(id, flashBat: true));
        Assert.True(services.KmConfig.Get(id).FlashBat);
        services.KmConfig.Save(Cf(id, flashBat: false));
        Assert.False(services.KmConfig.Get(id).FlashBat);
    }

    [Fact]
    public void VongBatFlash_TheoDungCongTac()
    {
        Assert.False(KmLichTuDong.VongBat(Cf(flashBat: false), LoaiChuongTrinh.FlashSale));
        Assert.Equal(KmLichTuDong.FlashSanSang,
            KmLichTuDong.VongBat(Cf(flashBat: true), LoaiChuongTrinh.FlashSale));

        var chiFlash = Cf(flashBat: true);
        Assert.False(KmLichTuDong.VongBat(chiFlash, LoaiChuongTrinh.ChuongTrinhShop));
        Assert.False(KmLichTuDong.VongBat(chiFlash, LoaiChuongTrinh.Combo));
    }

    [Theory]
    [InlineData(0, 30, true, true)]
    [InlineData(11, 0, true, true)]
    [InlineData(22, 14, true, true)]
    [InlineData(22, 20, false, false)]
    [InlineData(22, 20, true, false)]
    [InlineData(23, 30, true, false)]
    [InlineData(11, 0, false, false)]
    public void DenGioGoiFlash_MaTranGioVaCongTac(int gio, int phut, bool bat, bool mongDoi)
    {
        var bayGio = new DateTime(2026, 8, 29).AddHours(gio).AddMinutes(phut);
        Assert.Equal(mongDoi, KmLichTuDong.DenGioGoiFlash(Cf(flashBat: bat), bayGio));
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(30, true)]
    [InlineData(31, true)]
    [InlineData(0, false)]
    public void GianCachGoi_ChanGoiMoiTrong30Phut(int phutTruoc, bool mongDoi)
    {
        var bayGio = new DateTime(2026, 8, 29, 14, 0, 0);
        var cf = Cf(flashBat: true) with { FlashLanThuTuDong = bayGio.AddMinutes(-phutTruoc) };
        Assert.Equal(mongDoi, KmLichTuDong.DenGioGoiFlash(cf, bayGio));
    }

    [Fact]
    public void MocNgayHomNay_ThiThoiMoGoi_MocHomQuaThiVanMo()
    {
        var bayGio = new DateTime(2026, 8, 29, 14, 0, 0);

        var xongHomNay = Cf(flashBat: true, flashChayCuoi: new DateTime(2026, 8, 29, 9, 30, 0));
        Assert.False(KmLichTuDong.DenGioGoiFlash(xongHomNay, bayGio));

        var xongHomQua = Cf(flashBat: true, flashChayCuoi: new DateTime(2026, 8, 28, 21, 30, 0));
        Assert.True(KmLichTuDong.DenGioGoiFlash(xongHomQua, bayGio));
    }

    [Fact]
    public void MocChayKeFlash_LaDauNgay_KhongPhaiNull()
    {
        Assert.Equal(0, KmLichTuDong.GioMoKhungFlashSale);
        var cf = Cf(flashBat: true, flashChayCuoi: new DateTime(2026, 8, 29, 21, 30, 0));

        var bayGio = new DateTime(2026, 8, 30, 10, 0, 0);
        Assert.Equal(bayGio, KmLichTuDong.MocChayKe(cf, bayGio, LoaiChuongTrinh.FlashSale));

        var demTruoc = new DateTime(2026, 8, 29, 22, 0, 0);
        Assert.Equal(new DateTime(2026, 8, 30), KmLichTuDong.MocChayKe(cf, demTruoc, LoaiChuongTrinh.FlashSale));

        Assert.Equal(bayGio, KmLichTuDong.MocChayKe(Cf(flashBat: true), bayGio, LoaiChuongTrinh.FlashSale));
    }

    [Fact]
    public void ChuKyFlash_CungMotNgay_KhongDocSoNgay()
    {
        var cf = Cf(flashBat: true, flashChayCuoi: new DateTime(2026, 8, 29, 21, 30, 0));

        Assert.Equal(KmLichTuDong.SoNgayChuKyFlash,
            KmLichTuDong.SoNgayChuKy(cf, LoaiChuongTrinh.FlashSale));
        Assert.Equal(1, KmLichTuDong.SoNgayChuKyFlash);

        Assert.Equal(cf.SoNgay, KmLichTuDong.SoNgayChuKy(cf, LoaiChuongTrinh.ChuongTrinhShop));
        Assert.Equal(cf.SoNgay, KmLichTuDong.SoNgayChuKy(cf, LoaiChuongTrinh.Combo));

        Assert.True(KmLichTuDong.DenGioGoiFlash(cf, new DateTime(2026, 8, 30, 21, 5, 0)));
    }

    [Theory]
    [InlineData(22, 14, true)]
    [InlineData(22, 15, false)]
    [InlineData(22, 30, false)]
    [InlineData(22, 59, false)]
    public void SauHanChot_ThiKhongMoGoiNua_DuVanTrongKhung(int gio, int phut, bool mongDoi)
    {
        var bayGio = new DateTime(2026, 8, 29, gio, phut, 0);
        var cf = Cf(flashBat: true);

        Assert.True(KmLichTuDong.TrongKhung(bayGio, LoaiChuongTrinh.FlashSale));
        Assert.Equal(mongDoi, KmLichTuDong.DenGioGoiFlash(cf, bayGio));
    }

    [Fact]
    public void CuaHanChot_ChiApChoVongFlash()
    {
        var cf = new KmConfig(1, TuDong: true, SoNgay: 3, PhanTram: 5, GioBatDau: "09:30",
                              GioKetThuc: "10:30", LanChayCuoi: null) { ComboBat = true };

        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 29, 23, 50, 0),
            LoaiChuongTrinh.ChuongTrinhShop));
        Assert.True(KmLichTuDong.DenGioChay(cf, new DateTime(2026, 8, 29, 23, 50, 0), LoaiChuongTrinh.Combo));
    }
}
