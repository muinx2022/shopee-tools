using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>Chốt chống race Shopee giữa làn Xem (Product Man) và tab Marketing theo TỪNG tài khoản.</summary>
public sealed class XemLaneMarketingGuardTests
{
    [Fact]
    public async Task MoListShop_TaiKhoanDangChayMarketing_BiTuChoi_TaiKhoanKhacVanMoDuoc()
    {
        using var rig = new XemRig();
        var idA = rig.ThemTaiKhoan("a@mail.com");
        var idB = rig.ThemTaiKhoan("b@mail.com");
        rig.Svc.DangChayMarketing.Add(idA);

        var daMoCho = new List<string>();
        rig.Host.ThanMoListShop = (phien, login, ct) =>
        {
            daMoCho.Add(login.User);
            phien.Process = rig.TaoCuaSo().TienTrinh;
            return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null));
        };

        // Tài khoản A đang chạy Marketing -> từ chối
        KetCuc? kqA = null;
        await rig.Host.MoListShopChoTaiKhoanAsync(idA, k => kqA = k);
        Assert.NotNull(kqA);
        Assert.Equal(KieuKetCuc.DangBan, kqA!.Kieu);
        Assert.Contains("Marketing", kqA.ThongDiep ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Empty(daMoCho);

        // Tài khoản B khác A -> mở bình thường
        KetCuc? kqB = null;
        await rig.Host.MoListShopChoTaiKhoanAsync(idB, k => kqB = k);
        Assert.NotNull(kqB);
        Assert.Equal(KieuKetCuc.HoanTat, kqB!.Kieu);
        Assert.Equal(new[] { "b@mail.com" }, daMoCho);
    }

    [Fact]
    public async Task RequestAutoDeleteLive_TaiKhoanDangChayMarketing_XepHang_VaTuChayKhiMarketingXong()
    {
        using var rig = new XemRig();
        var idA = rig.ThemTaiKhoan("a@mail.com");
        rig.Svc.Results.UpsertShops(idA, new[] { new ShopListItem("5", "Shop 5", "shop.nam") }, ghiShopId: true);
        rig.Svc.DangChayMarketing.Add(idA);

        var daXoa = new List<string>();
        rig.Host.ThanXoaSpDangBan = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) =>
        {
            daXoa.Add(login.User);
            phien.Process = rig.TaoCuaSo().TienTrinh;
            var mot = new KetQuaQuanLySpMotShop("shop.nam", "Shop 5", true, "✓ Đã xoá 1/1 SP");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp(new[] { mot }, 1, false, null, null));
        };

        var ack = rig.Host.RequestAutoDeleteLive(new[] { new AutoDeleteLiveTarget(5, null, null, "Shop 5") }, userInitiated: true);
        Assert.Equal(AutoDeleteLiveState.Queued, ack.State);
        Assert.Empty(daXoa);

        // Marketing xong tài khoản A -> nhả guard và đánh thức hàng xoá
        rig.Svc.DangChayMarketing.Remove(idA);
        rig.Host.KhiMarketingXongTaiKhoan(idA);
        await XemRig.ChoAsync(() => daXoa.Count == 1 && !rig.Host.DangXoaSpTuDong);

        Assert.Equal(new[] { "a@mail.com" }, daXoa);
    }
}
