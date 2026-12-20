using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

public sealed class XemLaneUploadSpTests
{
    [Fact]
    public async Task UploadSp_ChuaCauHinhThuMucXuat_TuChoiTruocKhiMoCuaSo()
    {
        using var rig = new XemRig();
        var accId = rig.ThemTaiKhoan("u1@mail.com");
        var daGoiThan = false;
        rig.Host.ThanUploadSp = (_, _, _, _, _, _, _, _, _) =>
        {
            daGoiThan = true;
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(accId, ViecQuanLySp.UploadSp);

        Assert.True(daChay);
        Assert.False(daGoiThan);
        Assert.Contains("Thư mục ghi file xuất", cau);
    }

    [Fact]
    public async Task UploadSp_CoThuMucXuat_TruyenTimFileTheoShopVaChonShopTheoVongXuongThan()
    {
        var exportDir = Path.Combine(Path.GetTempPath(), "shopee-xem-upload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            var f1 = Path.Combine(exportDir, "SheetAo_1.xlsx");
            var f2 = Path.Combine(exportDir, "SheetAo_2.xlsx");
            var f10 = Path.Combine(exportDir, "SheetAo_10.xlsx");
            File.WriteAllText(f1, "x");
            File.WriteAllText(f2, "x");
            File.WriteAllText(f10, "x");

            using var rig = new XemRig();
            var accId = rig.ThemTaiKhoan("u2@mail.com");
            var shop1 = new ShopListItem("row-1", "Shop Một", "login_mot");
            var shop2 = new ShopListItem("row-2", "Shop Hai", "login_hai");
            rig.Svc.OnShopListRead(accId, [shop1, shop2]);
            rig.Svc.OnShopVerified(accId, OrdersBridgeSession.KhoaShop(shop1), "555111", "Shop Một");

            rig.Svc.CauHinhUploadSp = new UploadCatalog(exportDir, [
                new UploadShopDescriptor("seller-1", "Nhãn 1", "SheetAo", "login_mot", 555111),
            ]);

            IReadOnlyList<string>? filesShop1 = null;
            IReadOnlyList<string>? filesShop2 = null;
            bool coChonShop = false;
            rig.Host.ThanUploadSp = (_, _, _, _, khiXong, _, chonShop, timFile, _) =>
            {
                coChonShop = chonShop is not null;
                filesShop1 = timFile(shop1);
                filesShop2 = timFile(shop2);
                var chay = chonShop is not null ? chonShop([shop1]) : [shop1];
                var kqMot = new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(chay[0]), chay[0].ShopName, true, "Upload xong 3/3 file (3 thành công).");
                khiXong(kqMot);
                return Task.FromResult(new KetQuaQuanLySp([kqMot], chay.Count, false, null, null));
            };

            var (daChay, cau) = await rig.Host.ChayTuDongAsync(accId, ViecQuanLySp.UploadSp);

            Assert.True(daChay);
            Assert.True(coChonShop);
            Assert.Equal([f1, f2, f10], filesShop1);
            Assert.Empty(filesShop2!);
            Assert.Contains("Upload sản phẩm xong 1/1 shop", cau);
        }
        finally
        {
            try { Directory.Delete(exportDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MacDinhTruyenTimFileVaChonShopXuongCore_KhoaNguonThanUploadSp()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeTools.sln"))) { d = d.Parent; }
        var nguon = File.ReadAllText(Path.Combine(d!.FullName, "app", "ProductMan", "Shopee.ProductMan.XemLane", "XemLaneHost.TuDong.cs"));

        Assert.Contains("timFileUpload: timFileUpload", nguon);
        Assert.Contains("chonShop: chonShop", nguon);
        Assert.Contains("await ThanUploadSp(phien, login, khoa, baoTienDo, baoShop, baoXacMinh, chonShop, timFile, ct)", nguon);
    }
}
