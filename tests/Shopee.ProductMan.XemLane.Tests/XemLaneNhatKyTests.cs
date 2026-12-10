using Shopee.ProductMan.XemLane;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>
/// Nhật ký BỀN của làn Xem (phản biện 10/12/2026: log không còn đi đâu sau khi bỏ ActivityLog check đơn): file theo ngày, mỗi dòng giờ + email,
/// trần dung lượng, dọn ngày cũ; host ghi dòng phiên / Mở list shop / kết quả từng shop Tự động vào đó + đặt trạng thái cho ribbon.
/// </summary>
public class XemLaneNhatKyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xemlane-nhatky-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // Chỉ xoá đúng các file test đã tạo (không đệ quy / không glob xoá).
        if (!Directory.Exists(_dir)) { return; }
        foreach (var f in Directory.GetFiles(_dir)) { try { File.Delete(f); } catch { } }
        try { Directory.Delete(_dir, recursive: false); } catch { }
    }

    [Fact]
    public void DinhDang_GioVaEmail_KhongThemEmailHaiLan()
    {
        var luc = new DateTime(2026, 12, 10, 9, 5, 7);
        Assert.Equal("09:05:07 [a@x.com] đã mở", XemLaneFileLog.DinhDang(luc, "a@x.com", "đã mở"));
        Assert.Equal("09:05:07 [a@x.com] đã mở", XemLaneFileLog.DinhDang(luc, "a@x.com", "[a@x.com] đã mở"));
        Assert.Equal("09:05:07 không email", XemLaneFileLog.DinhDang(luc, "", "không email"));
    }

    [Fact]
    public void Ghi_MotFileMoiNgay_TheoGioHienTai()
    {
        var gio = new DateTime(2026, 12, 10, 23, 59, 58);
        var log = new XemLaneFileLog(_dir, () => gio);
        log.Ghi("a@x.com", "dòng 1");
        gio = new DateTime(2026, 12, 11, 0, 0, 1);
        log.Ghi("a@x.com", "dòng 2");

        Assert.Contains("dòng 1", File.ReadAllText(Path.Combine(_dir, "xem-lane-2026-12-10.log")));
        var f2 = File.ReadAllText(Path.Combine(_dir, "xem-lane-2026-12-11.log"));
        Assert.Contains("00:00:01 [a@x.com] dòng 2", f2);
        Assert.DoesNotContain("dòng 1", f2);
    }

    [Fact]
    public void Ghi_VuotTran_XoayVongSangDuoi1_VaGhiFileMoi()
    {
        var gio = new DateTime(2026, 12, 10, 8, 0, 0);
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, XemLaneFileLog.TenFile(gio));
        using (var fs = new FileStream(file, FileMode.Create)) { fs.SetLength(XemLaneFileLog.TranByte + 10); }

        new XemLaneFileLog(_dir, () => gio).Ghi("a@x.com", "sau xoay");

        Assert.True(File.Exists(file + ".1"));
        Assert.True(new FileInfo(file).Length < 1000);
        Assert.Contains("sau xoay", File.ReadAllText(file));
    }

    [Fact]
    public void DaQuaHan_ChiFileDungMauVaQua30Ngay()
    {
        var homNay = new DateTime(2026, 12, 10);
        Assert.True(XemLaneFileLog.DaQuaHan("xem-lane-2026-11-09.log", homNay));
        Assert.True(XemLaneFileLog.DaQuaHan("xem-lane-2026-01-01.log.1", homNay));
        Assert.False(XemLaneFileLog.DaQuaHan("xem-lane-2026-11-10.log", homNay));   // đúng 30 ngày: giữ
        Assert.False(XemLaneFileLog.DaQuaHan("scrape.log", homNay));
        Assert.False(XemLaneFileLog.DaQuaHan("xem-lane-abc.log", homNay));
    }

    [Fact]
    public void KhongCoThuMuc_KhongGhiGiVaKhongNem()
    {
        new XemLaneFileLog(null).Ghi("a@x.com", "x");
        new XemLaneFileLog("  ").Ghi("a@x.com", "x");
        Assert.False(Directory.Exists(_dir));
    }

    [Fact]
    public async Task Host_GhiFile_PhienMoListShop_KemEmail_VaDatTrangThaiTheoDong()
    {
        using var rig = new XemRig();
        rig.Svc.ThuMucNhatKy = _dir;
        // host dựng TRƯỚC khi đặt thư mục ⇒ dựng lại host mới với thư mục.
        using var host = new XemLaneHost(rig.Svc);
        host.DonTamLanXem = _ => { };
        var trangThai = new List<string>();
        host.TrangThaiDoi += t => { lock (trangThai) { trangThai.Add(t); } };
        var id = rig.ThemTaiKhoan("tk@x.com");
        host.ThanMoListShop = (phien, login, ct) =>
        {
            // dòng của phiên (đăng nhập / mã OTP...) đi qua đúng callback log của phiên
            var log = (Action<string>)typeof(OrdersBridgeSession).GetField("_log", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(phien)!;
            log("Chờ nhập mã OTP");
            return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, "kẹt đăng nhập"));
        };

        await host.MoListShopChoTaiKhoanAsync(id, null);

        var file = Directory.GetFiles(_dir, "xem-lane-*.log").Single();
        var noi = File.ReadAllText(file);
        Assert.Contains("[tk@x.com] [Cửa sổ xem] Chờ nhập mã OTP", noi);
        Assert.Contains("[tk@x.com] Mở list shop", noi);
        Assert.Contains("kẹt đăng nhập", noi);
        lock (trangThai) { Assert.Contains(trangThai, t => t.Contains("Chờ nhập mã OTP")); }
        Assert.All(noi.Split('\n', StringSplitOptions.RemoveEmptyEntries), d => Assert.Matches(@"^\d\d:\d\d:\d\d ", d.TrimEnd('\r')));
    }

    [Fact]
    public async Task Host_GhiFile_KetQuaTungShopCuaTuDong_KemSoLuongXoaNhap()
    {
        using var rig = new XemRig();
        rig.Svc.ThuMucNhatKy = _dir;
        using var host = new XemLaneHost(rig.Svc);
        host.DonTamLanXem = _ => { };
        host.HienFormQuanLySp = _ => { };
        var id = rig.ThemTaiKhoan("tk2@x.com");
        host.ThanMoListShop = (phien, login, ct) => Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null));
        host.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            khiXong(new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "đã xoá 7 bản nháp"));
            return Task.FromResult(new KetQuaQuanLySp([], 1, false, null, null));
        };

        await host.ChayTuDongAsync(id, ViecQuanLySp.XoaNhap);

        var noi = File.ReadAllText(Directory.GetFiles(_dir, "xem-lane-*.log").Single());
        Assert.Contains("[tk2@x.com] [Tự động Product Man] Shop Một: xong — đã xoá 7 bản nháp", noi);
    }

    [Fact]
    public void KhopChiTheoTen_SoShopIdDongPickerVoiShopIdDocDuoc()
    {
        Assert.False(XemLaneHost.KhopChiTheoTen(new ShopListItem("123", "A", "a"), "123"));
        Assert.False(XemLaneHost.KhopChiTheoTen(new ShopListItem(" 123 ", "A", "a"), "123"));
        Assert.True(XemLaneHost.KhopChiTheoTen(new ShopListItem("row-9", "A", "a"), "123"));
        Assert.True(XemLaneHost.KhopChiTheoTen(new ShopListItem("", "A", "a"), "123"));
    }

    [Fact]
    public async Task Host_SpShopIdBiTuChoi_GhiVaoNhatKy_KhongNem()
    {
        using var rig = new XemRig();
        rig.Svc.ThuMucNhatKy = _dir;
        using var host = new XemLaneHost(rig.Svc);
        host.DonTamLanXem = _ => { };
        host.HienFormQuanLySp = _ => { };
        var id = rig.ThemTaiKhoan("tk3@x.com");
        rig.Svc.Results.UpsertShops(id, [new ShopListItem("r1", "Shop Một", "shop.mot")], ghiShopId: false);
        rig.Svc.Results.GhiSpShopId(id, "shop.mot", "5551");   // đã xác minh trước đó là shop khác
        host.ThanMoListShop = (phien, login, ct) => Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null));
        host.ThanQuanLySp = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            khiXacMinh(new ShopListItem("r1", "Shop Một", "shop.mot"), "9999", "Shop Một");
            return Task.FromResult(new KetQuaQuanLySp([], 1, false, null, null));
        };

        await host.ChayTuDongAsync(id, ViecQuanLySp.DongBo);

        Assert.Equal("5551", rig.Svc.Results.LayShopChoMoShop().First(s => s.ShopLogin == "shop.mot").SpShopId);
        var noi = File.ReadAllText(Directory.GetFiles(_dir, "xem-lane-*.log").Single());
        Assert.Contains("KHÔNG ghi sp_shop_id", noi);
        Assert.Contains("5551", noi);
    }
}
