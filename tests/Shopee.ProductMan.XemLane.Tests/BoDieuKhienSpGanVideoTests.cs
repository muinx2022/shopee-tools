using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shopee.ProductMan.XemLane;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>Kiểm thử bộ điều khiển 2 mảng (<see cref="BoDieuKhienSpGanVideo"/>) cho Gắn video.</summary>
public sealed class BoDieuKhienSpGanVideoTests
{
    private static SpCanGan TaoSp(string productId, string shop = "shop.a")
        => new(shop, "Shop A", "live", productId);

    [Fact]
    public void Mang1KhuTrungGiuThuTu_Mang2ChiGhiKhiDaUpXong_KhongGiaoTrungIdDangChayHoacDaXong()
    {
        var bdk = new BoDieuKhienSpGanVideo([
            TaoSp("101"),
            TaoSp("102"),
            TaoSp("101"), // trùng
            TaoSp("103"),
            TaoSp("102"), // trùng
        ]);

        Assert.Equal(["live:101", "live:102", "live:103"], bdk.MangSpCanUp.Select(x => x.KhoaSp).ToArray());
        Assert.Empty(bdk.MangIdDaUpXong);
        Assert.True(bdk.ConSpChuaAiLay);

        bdk.BaoTabVaoShop(1);
        bdk.BaoTabVaoShop(2);

        var l1 = bdk.ThuLaySpTiepTheo(1);
        var l2 = bdk.ThuLaySpTiepTheo(2);
        Assert.Equal(TrangThaiLaySp.CoSp, l1.TrangThai);
        Assert.Equal("live:101", l1.Sp.KhoaSp);
        Assert.Equal(1, l1.ViTri1Based);
        Assert.Equal(3, l1.TongMang1);

        Assert.Equal(TrangThaiLaySp.CoSp, l2.TrangThai);
        Assert.Equal("live:102", l2.Sp.KhoaSp);
        Assert.Equal(2, l2.ViTri1Based);

        // Tab 3 không thể bốc trùng 101 hay 102 đang in-flight
        bdk.BaoTabVaoShop(3);
        var l3 = bdk.ThuLaySpTiepTheo(3);
        Assert.Equal(TrangThaiLaySp.CoSp, l3.TrangThai);
        Assert.Equal("live:103", l3.Sp.KhoaSp);
        Assert.False(bdk.ConSpChuaAiLay);

        // Báo lỗi SP 102 -> không vào Mảng 2
        var b2Loi = bdk.BaoKetQuaMotSp(2, "live:102", daUpXong: false);
        Assert.False(b2Loi.DaThemVaoMang2);
        Assert.False(b2Loi.LaTienTrinhCuoiCung);
        Assert.False(bdk.DaCoTrongMang2("live:102"));
        Assert.Empty(bdk.MangIdDaUpXong);

        // Báo xong SP 103 trước, rồi SP 101 -> Mảng 2 giữ đúng thứ tự hoàn tất
        var b3Ok = bdk.BaoKetQuaMotSp(3, "live:103", daUpXong: true);
        Assert.True(b3Ok.DaThemVaoMang2);
        Assert.Equal(["live:103"], bdk.MangIdDaUpXong.ToArray());

        var b1Ok = bdk.BaoKetQuaMotSp(1, "live:101", daUpXong: true);
        Assert.True(b1Ok.DaThemVaoMang2);
        Assert.Equal(["live:103", "live:101"], bdk.MangIdDaUpXong.ToArray());

        // Gọi lại báo xong ID đã có trong Mảng 2 -> không thêm trùng
        var b1Lap = bdk.BaoKetQuaMotSp(1, "live:101", daUpXong: true);
        Assert.False(b1Lap.DaThemVaoMang2);
        Assert.Equal(["live:103", "live:101"], bdk.MangIdDaUpXong.ToArray());
    }

    [Fact]
    public void LoiTamNhuongSangTabKhac_VaChiBoQuaKhiChamTranGiaoLai3Lan()
    {
        var bdk = new BoDieuKhienSpGanVideo([TaoSp("201")]);
        bdk.BaoTabVaoShop(1);
        bdk.BaoTabVaoShop(2);

        // Lần 1 trên Tab 1 -> lỗi
        var lay1 = bdk.ThuLaySpTiepTheo(1);
        Assert.Equal("live:201", lay1.Sp.KhoaSp);
        var bao1 = bdk.BaoKetQuaMotSp(1, "live:201", daUpXong: false);
        Assert.False(bao1.DaBoQuaQuaHanLoi);
        Assert.False(bao1.LaTienTrinhCuoiCung);

        // Tab 1 hỏi ngay trong khi Tab 2 vẫn đang tham gia -> nhường Tab 2
        var tab1Nhuong = bdk.ThuLaySpTiepTheo(1);
        Assert.Equal(TrangThaiLaySp.ChoTabKhac, tab1Nhuong.TrangThai);
        Assert.True(tab1Nhuong.DangNhuongTabKhac);

        // Lần 2 trên Tab 2 -> nhận ngay, rồi lỗi
        var lay2 = bdk.ThuLaySpTiepTheo(2);
        Assert.Equal(TrangThaiLaySp.CoSp, lay2.TrangThai);
        Assert.Equal("live:201", lay2.Sp.KhoaSp);
        var bao2 = bdk.BaoKetQuaMotSp(2, "live:201", daUpXong: false);
        Assert.False(bao2.DaBoQuaQuaHanLoi);
        Assert.False(bao2.LaTienTrinhCuoiCung);

        // Tab 2 nhường Tab 1
        var tab2Nhuong = bdk.ThuLaySpTiepTheo(2);
        Assert.Equal(TrangThaiLaySp.ChoTabKhac, tab2Nhuong.TrangThai);
        Assert.True(tab2Nhuong.DangNhuongTabKhac);

        // Lần 3 trên Tab 1 -> lỗi -> chạm TranGiaoLai (3) -> bỏ qua và bầu Tab 1 là cuối cùng
        var lay3 = bdk.ThuLaySpTiepTheo(1);
        Assert.Equal(TrangThaiLaySp.CoSp, lay3.TrangThai);
        Assert.Equal("live:201", lay3.Sp.KhoaSp);
        var bao3 = bdk.BaoKetQuaMotSp(1, "live:201", daUpXong: false);
        Assert.True(bao3.DaBoQuaQuaHanLoi);
        Assert.True(bao3.LaTienTrinhCuoiCung);
        Assert.Equal(1, bdk.TabSlotCuoiCung);
        Assert.True(bdk.DaGiaiQuyetHet);
        Assert.Equal(0, bdk.SoSpConChuaGiaiQuyet);
        Assert.Equal(TrangThaiLaySp.HetViec, bdk.ThuLaySpTiepTheo(2).TrangThai);
    }

    [Fact]
    public void MotTabDuyNhat_VanTuThuLaiDu3LanKhongDeadlock()
    {
        var bdk = new BoDieuKhienSpGanVideo([TaoSp("301")]);
        bdk.BaoTabVaoShop(1);

        for (var lan = 1; lan <= ChiaViecTienTrinh.TranGiaoLai; lan++)
        {
            var lay = bdk.ThuLaySpTiepTheo(1);
            Assert.Equal(TrangThaiLaySp.CoSp, lay.TrangThai);
            Assert.Equal("live:301", lay.Sp.KhoaSp);
            var bao = bdk.BaoKetQuaMotSp(1, "live:301", daUpXong: false);
            Assert.Equal(lan == ChiaViecTienTrinh.TranGiaoLai, bao.DaBoQuaQuaHanLoi);
            Assert.Equal(lan == ChiaViecTienTrinh.TranGiaoLai, bao.LaTienTrinhCuoiCung);
        }

        Assert.True(bdk.DaGiaiQuyetHet);
        Assert.Equal(1, bdk.TabSlotCuoiCung);
    }

    [Fact]
    public void TabAnhEmRoiShop_DanhThucVaChoPhepTabConLaiTuNhanLaiSpLoi()
    {
        var bdk = new BoDieuKhienSpGanVideo([TaoSp("351")]);
        bdk.BaoTabVaoShop(1);
        bdk.BaoTabVaoShop(2);

        _ = bdk.ThuLaySpTiepTheo(1);
        _ = bdk.BaoKetQuaMotSp(1, "live:351", daUpXong: false);

        var nhuong = bdk.ThuLaySpTiepTheo(1);
        Assert.Equal(TrangThaiLaySp.ChoTabKhac, nhuong.TrangThai);
        Assert.NotNull(nhuong.TinHieuCho);
        Assert.False(nhuong.TinHieuCho!.IsCompleted);

        // Tab 2 rời shop -> tín hiệu bật ngay và Tab 1 tự lấy lại SP mà không kẹt
        bdk.BaoTabRoiShop(2);
        Assert.True(nhuong.TinHieuCho.IsCompleted);

        var thuLai = bdk.ThuLaySpTiepTheo(1);
        Assert.Equal(TrangThaiLaySp.CoSp, thuLai.TrangThai);
        Assert.Equal("live:351", thuLai.Sp.KhoaSp);
    }

    [Fact]
    public void NgungRutMoi_VaMoLaiSauChoNguoi_GiuNguyenMang2_ChiGiaoTiepMang1TruMang2()
    {
        var bdk = new BoDieuKhienSpGanVideo([TaoSp("401"), TaoSp("402"), TaoSp("403"), TaoSp("404")]);
        bdk.BaoTabVaoShop(1);
        bdk.BaoTabVaoShop(2);

        // Hoàn tất 401
        _ = bdk.ThuLaySpTiepTheo(1);
        _ = bdk.BaoKetQuaMotSp(1, "live:401", daUpXong: true);

        // Tab 2 lấy 402 gặp 429 -> ngưng rút mới
        _ = bdk.ThuLaySpTiepTheo(2);
        var bao429 = bdk.BaoKetQuaMotSp(2, "live:402", daUpXong: false, khongTinhLanLoi: true, ngungRutMoi: true);
        Assert.True(bdk.DangNgungRutMoi);
        Assert.True(bao429.LaTienTrinhCuoiCung);
        Assert.Equal(TrangThaiLaySp.HetViec, bdk.ThuLaySpTiepTheo(1).TrangThai);

        // Mở lại sau chờ nguội: giữ nguyên Mảng 2 ([401]), giao tiếp 402, 403, 404 (402 vẫn không bị tính lỗi!)
        bdk.MoLaiSauChoNguoi();
        Assert.False(bdk.DangNgungRutMoi);
        Assert.Null(bdk.TabSlotCuoiCung);
        Assert.Equal(["live:401"], bdk.MangIdDaUpXong.ToArray());
        Assert.Equal(3, bdk.SoSpConChuaGiaiQuyet);

        var nhanDuoc = new List<string>();
        while (true)
        {
            var lay = bdk.ThuLaySpTiepTheo(1);
            if (lay.TrangThai != TrangThaiLaySp.CoSp) break;
            nhanDuoc.Add(lay.Sp.KhoaSp);
            bdk.BaoKetQuaMotSp(1, lay.Sp.KhoaSp, daUpXong: true);
        }

        Assert.Equal(["live:402", "live:403", "live:404"], nhanDuoc);
        Assert.Equal(["live:401", "live:402", "live:403", "live:404"], bdk.MangIdDaUpXong.ToArray());
    }

    [Fact]
    public async Task BaTabChayCacSpCuoi_ChiDuyNhatTabHoanTatSauCungDuocBauLaTienTrinhCuoiCung()
    {
        var bdk = new BoDieuKhienSpGanVideo([TaoSp("501"), TaoSp("502"), TaoSp("503")]);
        bdk.BaoTabVaoShop(1);
        bdk.BaoTabVaoShop(2);
        bdk.BaoTabVaoShop(3);

        var l1 = bdk.ThuLaySpTiepTheo(1);
        var l2 = bdk.ThuLaySpTiepTheo(2);
        var l3 = bdk.ThuLaySpTiepTheo(3);

        // Tab 1 xong trước, Tab 2 xong thứ 2, Tab 3 xong sau cùng
        var k1 = bdk.BaoKetQuaMotSp(1, l1.Sp.KhoaSp, daUpXong: true);
        Assert.False(k1.LaTienTrinhCuoiCung);
        Assert.Null(bdk.TabSlotCuoiCung);

        var k2 = bdk.BaoKetQuaMotSp(2, l2.Sp.KhoaSp, daUpXong: true);
        Assert.False(k2.LaTienTrinhCuoiCung);
        Assert.Null(bdk.TabSlotCuoiCung);

        // Tab 1 gọi DoiThayDoiAsync chờ Tab 3 hoàn tất
        var doi = bdk.DoiThayDoiAsync(CancellationToken.None);
        Assert.False(doi.IsCompleted);

        var k3 = bdk.BaoKetQuaMotSp(3, l3.Sp.KhoaSp, daUpXong: true);
        Assert.True(k3.LaTienTrinhCuoiCung);
        Assert.Equal(3, bdk.TabSlotCuoiCung);

        await doi.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(bdk.DaGiaiQuyetHet);
        Assert.Equal(3, bdk.SoIdDaUpXong);
    }

    [Fact]
    public void DamBaoTraSpNeuConGiu_TraLaiSpKhiChuaBaoKetQua_VaNoOpKhiDaBao()
    {
        var bdk = new BoDieuKhienSpGanVideo([TaoSp("601"), TaoSp("602")]);
        bdk.BaoTabVaoShop(1);
        bdk.BaoTabVaoShop(2);

        var l1 = bdk.ThuLaySpTiepTheo(1);
        Assert.Equal("live:601", l1.Sp.KhoaSp);

        // Ngoại lệ xảy ra trước khi gọi BaoKetQuaMotSp -> trả lại SP 601 không tính lỗi
        bdk.DamBaoTraSpNeuConGiu(1, "live:601");
        var l2 = bdk.ThuLaySpTiepTheo(2);
        Assert.Equal("live:601", l2.Sp.KhoaSp);

        // Tab 1 gọi trễ DamBaoTraSpNeuConGiu cho SP đang do Tab 2 giữ -> tuyệt đối không gỡ nhầm của Tab 2
        bdk.DamBaoTraSpNeuConGiu(1, "live:601");
        var l1Tiep = bdk.ThuLaySpTiepTheo(1);
        Assert.Equal("live:602", l1Tiep.Sp.KhoaSp);

        // Tab 2 báo xong 601 -> DamBaoTraSpNeuConGiu sau đó là no-op
        bdk.BaoKetQuaMotSp(2, "live:601", daUpXong: true);
        bdk.DamBaoTraSpNeuConGiu(2, "live:601");
        Assert.True(bdk.DaCoTrongMang2("live:601"));
    }
}
