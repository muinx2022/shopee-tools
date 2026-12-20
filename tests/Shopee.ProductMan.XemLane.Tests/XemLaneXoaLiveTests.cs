using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>
/// <b>Tự xoá SP đang bán theo yêu cầu</b> ở host làn Xem (plans/2026-12-11-tu-xoa-sp-theo-yeu-cau.md): trigger rảnh / xếp hàng / nhịp nền, chỉ shop tìm ra tài khoản, bảng mục tiêu đưa vào thân,
/// cửa sổ mang cờ xoá đóng sau lượt, Dừng ⇒ bỏ hàng + tạm dừng nhịp nền. Thân GIẢ, cửa sổ giả = tiến trình ping. KHÔNG Brave.
/// </summary>
public class XemLaneXoaLiveTests
{
    private sealed class Rig : IDisposable
    {
        public XemRig R { get; } = new();
        public XemLaneHost Host => R.Host;
        public List<IReadOnlyDictionary<string, string>> MucTieu { get; } = [];
        public List<string> Thu { get; } = [];
        public List<AutoDeleteLiveStatus> Bao { get; } = [];
        public DateTime Gio = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
        public List<(bool CoXoa, bool CuaSoSong)> LucThan { get; } = [];

        public Rig()
        {
            Host.GioXoaLive = () => Gio;
            Host.AutoDeleteLiveStatusChanged += s => { lock (Bao) Bao.Add(s); };
            Host.ThanXoaSpDangBan = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) =>
            {
                MucTieu.Add(mucTieu);
                Thu.Add(login.User);
                LucThan.Add((Host.CuaSoXemChoXoaNhap, true));
                phien.Process = R.TaoCuaSo().TienTrinh;
                var mot = new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", true, "✓ Đã xoá 3/3 SP");
                khiXong(mot);
                return Task.FromResult(new KetQuaQuanLySp([mot], 1, false, null, null));
            };
        }

        public long TaiKhoanCoShop(string email, string shopLogin, string shopId)
        {
            var id = R.ThemTaiKhoan(email);
            R.Svc.Results.UpsertShops(id, [new ShopListItem(shopId, "Tên " + shopLogin, shopLogin)], ghiShopId: true);
            return id;
        }

        public void Dispose() => R.Dispose();
    }

    private static AutoDeleteLiveTarget Muc(long id) => new(id, null, null, "Shop " + id);

    [Fact]
    public async Task Ranh_ChayNgay_BangMucTieuDungShop_CoXoaChiTrongLuot_DongCuaSoSauKhiXong()
    {
        using var rig = new Rig();
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");

        var ack = rig.Host.RequestAutoDeleteLive([Muc(5)], userInitiated: true);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);

        Assert.Equal(AutoDeleteLiveState.Started, ack.State);
        Assert.Equal([5L], ack.Accepted);
        var mt = Assert.Single(rig.MucTieu);
        Assert.Equal("5", mt["shop.mot"]);                                // nhãn shop picker → shop_id Shopee của yêu cầu
        Assert.True(rig.LucThan.Single().CoXoa);                          // cửa sổ sinh ra mang cờ xoá
        Assert.False(rig.Host.CuaSoHoSoXemDangMo);                        // xong ⇒ đóng, không nằm lại
        Assert.False(rig.Host.CuaSoXemChoXoaNhap);
        Assert.Equal(0, rig.Host.SoMucHangXoaLive);
        lock (rig.Bao) { Assert.True(rig.Bao[^1].Finished); Assert.Contains("Xoá SP đang bán xong 1/1 shop", rig.Bao[^1].Text); }
    }

    [Fact]
    public void KhongTimRaTaiKhoan_Nothing_KhongChayGi()
    {
        using var rig = new Rig();
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");

        var ack = rig.Host.RequestAutoDeleteLive([Muc(999)], userInitiated: true);

        Assert.Equal(AutoDeleteLiveState.Nothing, ack.State);
        Assert.Empty(ack.Accepted);
        Assert.Empty(rig.MucTieu);
        Assert.False(rig.Host.DangXoaSpTuDong);
    }

    [Fact]
    public async Task DangCoViecTuDong_XepHang_ChayNgaySauKhiViecDoXong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        rig.R.Chon(id);
        var giuViec = new TaskCompletionSource();
        var viecDoChay = new List<ViecQuanLySp>();
        rig.Host.ThanQuanLySp = async (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            viecDoChay.Add(viec);
            phien.Process = rig.R.TaoCuaSo().TienTrinh;
            await giuViec.Task;
            return new KetQuaQuanLySp([], 0, false, null, null);
        };
        var dongBo = rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        await XemRig.ChoAsync(() => viecDoChay.Count == 1);

        var ack = rig.Host.RequestAutoDeleteLive([Muc(5)], userInitiated: true);

        Assert.Equal(AutoDeleteLiveState.Queued, ack.State);
        Assert.Equal(1, rig.Host.SoMucHangXoaLive);
        Assert.Empty(rig.MucTieu);                                         // chưa chạy khi việc kia còn dở
        giuViec.SetResult();
        await dongBo;
        await XemRig.ChoAsync(() => rig.MucTieu.Count == 1 && !rig.Host.DangXoaSpTuDong);
        Assert.Equal("5", rig.MucTieu[0]["shop.mot"]);
        Assert.Equal(0, rig.Host.SoMucHangXoaLive);
    }

    [Fact]
    public async Task NhipNen_BoQuaShopVuaThuTrong30Phut_NguoiDungTaoYeuCauMoiThiThuLai()
    {
        using var rig = new Rig();
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        rig.Host.RequestAutoDeleteLive([Muc(5)], true);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
        Assert.Single(rig.MucTieu);

        rig.Gio += TimeSpan.FromMinutes(5);
        var nen = rig.Host.RequestAutoDeleteLive([Muc(5)], false);
        Assert.Equal(AutoDeleteLiveState.Nothing, nen.State);              // mới thử 5 phút trước
        Assert.Single(rig.MucTieu);

        rig.Gio += XemLaneHost.XoaLiveNghiThuLai;
        var nen2 = rig.Host.RequestAutoDeleteLive([Muc(5)], false);
        Assert.Equal(AutoDeleteLiveState.Started, nen2.State);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
        Assert.Equal(2, rig.MucTieu.Count);

        var nguoiDung = rig.Host.RequestAutoDeleteLive([Muc(5)], true);    // người dùng tạo yêu cầu: không bị chặn bởi quãng nghỉ
        Assert.Equal(AutoDeleteLiveState.Started, nguoiDung.State);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
        Assert.Equal(3, rig.MucTieu.Count);
    }

    [Fact]
    public async Task NguoiDungDung_BoHang_DauDungTheoYeuCau_NhipNenBoQua_YeuCauMoiXoaDau()
    {
        using var rig = new Rig();
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        var batDau = new TaskCompletionSource();
        rig.Host.ThanXoaSpDangBan = async (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) =>
        {
            phien.Process = rig.R.TaoCuaSo().TienTrinh;
            batDau.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        };
        rig.Host.RequestAutoDeleteLive([Muc(5)], true);
        await batDau.Task;

        rig.Host.DungQuanLySp();                                           // nút Dừng
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);

        Assert.Equal(0, rig.Host.SoMucHangXoaLive);
        rig.Gio += TimeSpan.FromMinutes(10);
        var nen = rig.Host.RequestAutoDeleteLive([Muc(5)], false);
        Assert.Equal(AutoDeleteLiveState.Nothing, nen.State);
        Assert.True(nen.Blocked);
        Assert.Contains("bạn đã Dừng", nen.Message);
        Assert.True(rig.Host.TrangThaiYeuCauXoa(-5)!.NguoiDungDung);
        rig.Host.ThanXoaSpDangBan = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) => { rig.MucTieu.Add(mucTieu); return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null)); };
        var moi = rig.Host.RequestAutoDeleteLive([Muc(5)], true);          // người dùng tạo/gộp/"Chạy lại" ⇒ bỏ dấu Dừng
        Assert.Equal(AutoDeleteLiveState.Started, moi.State);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
    }

    [Fact]
    public async Task NguoiDungDung_TrongQuangChoCuoiLuot_ShopHoan429_GhiDauDungKhongGhiLoi_NhipNenBoQua()
    {
        // Shop 429 đã HOÃN cuối lượt (kết quả đầu = lỗi 429 chưa thử lại) mà người dùng Dừng giữa quãng chờ cuối lượt: ghi dấu Dừng theo yêu cầu, KHÔNG ghi lỗi (lỗi ⇒ nhịp nền thử lại sau 30').
        using var rig = new Rig();
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        var batDau = new TaskCompletionSource();
        rig.Host.ThanXoaSpDangBan = async (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) =>
        {
            phien.Process = rig.R.TaoCuaSo().TienTrinh;
            khiXong(new KetQuaQuanLySpMotShop("shop.mot", "Shop Một", false, "lỗi gọi Shopee: HTTP 429", "rate-limit"));
            batDau.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);   // quãng chờ cuối lượt
            return null!;
        };
        rig.Host.RequestAutoDeleteLive([Muc(5)], true);
        await batDau.Task;

        rig.Host.DungQuanLySp();
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);

        var tt = rig.Host.TrangThaiYeuCauXoa(-5)!;
        Assert.True(tt.NguoiDungDung);
        Assert.Equal(0, tt.SoLanLoi);
        rig.Gio += TimeSpan.FromMinutes(10);
        var nen = rig.Host.RequestAutoDeleteLive([Muc(5)], false);
        Assert.True(nen.Blocked);                          // dấu Dừng chặn nhịp nền (không phải lùi nhịp vì lỗi)
        Assert.Contains("bạn đã Dừng", nen.Message);
    }

    [Fact]
    public async Task NutDungCuaRibbon_CloseListShop_DungLuotTuXoaDoHostTuChay_GhiCungDauDungTheoYeuCau()
    {
        // Ribbon không còn cửa sổ tiến độ: nút Dừng của ribbon gọi IAutoProductMan.CloseListShop() — PHẢI là đường Dừng cũ (dấu "người dùng Dừng" bền theo yêu cầu).
        using var rig = new Rig();
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        var batDau = new TaskCompletionSource();
        rig.Host.ThanXoaSpDangBan = async (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) =>
        {
            phien.Process = rig.R.TaoCuaSo().TienTrinh;
            batDau.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        };
        rig.Host.RequestAutoDeleteLive([Muc(5)], false);                    // lượt do HOST tự chạy (nhịp nền), ribbon không có lượt nào
        await batDau.Task;
        Assert.True(rig.Host.DangXoaSpTuDong);

        ((IAutoProductMan)rig.Host).CloseListShop();                        // nút Dừng của ribbon
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);

        Assert.True(rig.Host.TrangThaiYeuCauXoa(-5)!.NguoiDungDung);
        rig.Gio += TimeSpan.FromMinutes(10);
        var nen = rig.Host.RequestAutoDeleteLive([Muc(5)], false);
        Assert.Equal(AutoDeleteLiveState.Nothing, nen.State);
        Assert.True(nen.Blocked);
    }

    [Fact]
    public async Task HaiShopCungTaiKhoan_MotLuot_BangMucTieuChuaCaHai_ShopKhacTaiKhoanChayLuotSau()
    {
        using var rig = new Rig();
        var a = rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        rig.R.Svc.Results.UpsertShops(a, [new ShopListItem("5", "Một", "shop.mot"), new ShopListItem("6", "Hai", "shop.hai")], ghiShopId: true);
        rig.TaiKhoanCoShop("b@mail.com", "shop.ba", "7");

        rig.Host.RequestAutoDeleteLive([Muc(5), Muc(6), Muc(7)], true);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);

        Assert.Equal(2, rig.MucTieu.Count);
        Assert.Equal(["shop.hai", "shop.mot"], rig.MucTieu[0].Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(["shop.ba"], rig.MucTieu[1].Keys);
    }

    [Fact]
    public void HopDongMacDinh_KhongCoModuleCheckDon_LaUnsupported()
    {
        IAutoProductMan d = DisabledMoShopClient.Instance;
        var ack = d.RequestAutoDeleteLive([Muc(1)], true);
        Assert.Equal(AutoDeleteLiveState.Unsupported, ack.State);
        Assert.False(d.DangXoaSpTuDong);
    }

    [Fact]
    public void InProcessMoCuaSoXem_ChuyenTiepSangHost()
    {
        using var rig = new Rig();
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        IAutoProductMan hopDong = rig.Host;
        var ack = hopDong.RequestAutoDeleteLive([Muc(5)], true);
        Assert.Equal(AutoDeleteLiveState.Started, ack.State);
    }

    private static AutoDeleteLiveTarget MucYc(long shop, long req, int n = 3) => new(shop, null, null, "Shop " + shop, req, n);

    private static void ThanLoi(Rig rig, List<string>? log = null)
    {
        rig.Host.ThanXoaSpDangBan = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) =>
        {
            rig.MucTieu.Add(mucTieu);
            phien.Process = rig.R.TaoCuaSo().TienTrinh;
            foreach (var l in mucTieu.Keys) { khiXong(new KetQuaQuanLySpMotShop(l, "S", false, "✗ lỗi giả")); }
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };
    }

    [StaFact]
    public async Task NhipNen_KhongDongCuaSoListShopCuaNguoiDung_XepHangChayKhiCuaSoDong()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        var cs = rig.R.TaoCuaSo();
        rig.Host.ThanMoListShop = (phien, _, _) => { phien.Process = cs.TienTrinh; return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null)); };
        await rig.Host.MoListShopChoTaiKhoanAsync(id, null);
        Assert.True(rig.Host.CuaSoHoSoXemDangMo);

        var ack = rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], userInitiated: false);

        Assert.Equal(AutoDeleteLiveState.Queued, ack.State);
        Assert.True(cs.Song);                                   // cửa sổ của người dùng KHÔNG bị giết
        Assert.True(rig.Host.CuaSoHoSoXemDangMo);
        Assert.Empty(rig.MucTieu);
        Assert.Equal(1, rig.Host.SoMucHangXoaLive);

        rig.Host.DongListShop();                                // người dùng đóng cửa sổ ⇒ CuaSoDoi ⇒ chạy
        await XemRig.ChoAsync(() => rig.MucTieu.Count == 1 && !rig.Host.DangXoaSpTuDong);
        Assert.Equal("5", rig.MucTieu[0]["shop.mot"]);
    }

    [StaFact]
    public async Task NguoiDungDongYDongCuaSo_ChayNgay_KhongDongYThiXepHang()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        var cs = rig.R.TaoCuaSo();
        rig.Host.ThanMoListShop = (phien, _, _) => { phien.Process = cs.TienTrinh; return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null)); };
        await rig.Host.MoListShopChoTaiKhoanAsync(id, null);

        var khong = rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], userInitiated: true, dongCuaSoDangMo: false);
        Assert.Equal(AutoDeleteLiveState.Queued, khong.State);
        Assert.True(cs.Song);

        var co = rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], userInitiated: true, dongCuaSoDangMo: true);
        Assert.Equal(AutoDeleteLiveState.Started, co.State);
        await XemRig.ChoAsync(() => rig.MucTieu.Count == 1 && !rig.Host.DangXoaSpTuDong);
    }

    [Fact]
    public async Task LoiLienTiep_LuiNhipTheoYeuCau_DungSau5Lan_ChayLaiXoaDau_LuuBenQuaHostMoi()
    {
        using var rig = new Rig();
        rig.R.Svc.ThuMucTrangThai = rig.R.Svc.BaseDir;
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        ThanLoi(rig);
        for (var n = 1; n <= XemLaneHost.XoaLiveSoLanToiDa; n++)
        {
            var ack = rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], userInitiated: n == 1);
            Assert.Equal(AutoDeleteLiveState.Started, ack.State);
            await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
            Assert.Equal(n, rig.Host.TrangThaiYeuCauXoa(11)!.SoLanLoi);
            var giua = rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], false);   // đang lùi nhịp
            Assert.Equal(AutoDeleteLiveState.Nothing, giua.State);
            rig.Gio += XemLaneHost.LuiNhipXoaLive(n) + TimeSpan.FromSeconds(1);
        }
        Assert.Equal(TimeSpan.FromMinutes(30), XemLaneHost.LuiNhipXoaLive(1));
        Assert.Equal(TimeSpan.FromHours(6), XemLaneHost.LuiNhipXoaLive(9));
        var chan = rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], false);
        Assert.Equal(AutoDeleteLiveState.Nothing, chan.State);
        Assert.True(chan.Blocked);
        Assert.Contains("Mở shop để xoá", chan.Message);
        Assert.Contains("Huỷ yêu cầu", chan.Message);
        Assert.Equal(XemLaneHost.XoaLiveSoLanToiDa, rig.MucTieu.Count);

        using var host2 = new XemLaneHost(rig.R.Svc) { GioXoaLive = () => rig.Gio };   // khởi động lại app: trạng thái còn
        var sau = host2.RequestAutoDeleteLive([MucYc(5, 11)], false);
        Assert.True(sau.Blocked);
        var yeuCauMoi = rig.Host.RequestAutoDeleteLive([MucYc(5, 12)], false);        // yêu cầu mới (requestId mới) ⇒ làm lại
        Assert.Equal(AutoDeleteLiveState.Started, yeuCauMoi.State);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
    }

    [Fact]
    public async Task ChayLai_NguoiDungBamUserInitiated_XoaDauDungVaSoLanLoi()
    {
        using var rig = new Rig();
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        ThanLoi(rig);
        rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], true);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
        Assert.Equal(1, rig.Host.TrangThaiYeuCauXoa(11)!.SoLanLoi);
        var chayLai = rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], true);
        Assert.Equal(AutoDeleteLiveState.Started, chayLai.State);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
        Assert.Equal(1, rig.Host.TrangThaiYeuCauXoa(11)!.SoLanLoi);   // đếm lại từ 0 rồi lỗi lần 1
    }

    [Fact]
    public async Task DungViecKhac_KhongTamDungTuXoa_ChiBoLuotHangHienTai()
    {
        using var rig = new Rig();
        var id = rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        rig.R.Chon(id);
        var vao = new TaskCompletionSource();
        rig.Host.ThanQuanLySp = async (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) =>
        {
            phien.Process = rig.R.TaoCuaSo().TienTrinh;
            vao.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        };
        var dongBo = rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        await vao.Task;
        rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], true);
        Assert.Equal(1, rig.Host.SoMucHangXoaLive);

        rig.Host.DungQuanLySp();
        await dongBo;
        await XemRig.ChoAsync(() => rig.Host.SoMucHangXoaLive == 0);

        Assert.Null(rig.Host.TrangThaiYeuCauXoa(11));            // KHÔNG đánh dấu Dừng cho yêu cầu chưa chạy
        var nen = rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], false);   // nhịp nền kế tiếp nạp lại ngay
        Assert.Equal(AutoDeleteLiveState.Started, nen.State);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
    }

    [Fact]
    public async Task HaiShopCungNhanPicker_ShopSauXepLaiChoLuotSau_KhongDanhDauDaThu()
    {
        using var rig = new Rig();
        var a = rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        rig.R.Svc.Results.UpsertShops(a, [new ShopListItem("5", "Một", "shop.mot"), new ShopListItem("6", "Hai", "shop.mot")], ghiShopId: true);

        rig.Host.RequestAutoDeleteLive([MucYc(5, 11), MucYc(6, 12)], true);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);

        Assert.True(rig.MucTieu.Count >= 1);
        Assert.Null(rig.Host.TrangThaiYeuCauXoa(12)?.ThuLaiTu);   // shop bị hoãn không bị ghi "đã thử"
    }

    private static void ThanCanhBao(Rig rig, string ghiChu)
    {
        rig.Host.ThanXoaSpDangBan = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) =>
        {
            rig.MucTieu.Add(mucTieu);
            phien.Process = rig.R.TaoCuaSo().TienTrinh;
            foreach (var l in mucTieu.Keys) { khiXong(new KetQuaQuanLySpMotShop(l, "S", true, ghiChu, null, CanhBao: true)); }
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };
    }

    [Fact]
    public async Task SpBiShopeeKhoa_LuotXongKemGhiChu_KhongTinhLoi_KhongLuiNhip_GhiDongKetQua_NhipNenBo30Phut()
    {
        using var rig = new Rig();
        rig.R.Svc.ThuMucTrangThai = rig.R.Svc.BaseDir;
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        const string ghiChu = "đã xoá 1/2 — 1 SP không xoá được: SP đang trong chương trình khuyến mãi (id 56020012051)";
        ThanCanhBao(rig, ghiChu);
        var ack = rig.Host.RequestAutoDeleteLive([MucYc(5, 7, 2)], userInitiated: true);
        Assert.Equal(AutoDeleteLiveState.Started, ack.State);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
        var tt = rig.Host.TrangThaiYeuCauXoa(7)!;
        Assert.Equal(0, tt.SoLanLoi);
        Assert.Null(tt.LyDoCuoi);
        Assert.False(tt.NguoiDungDung);
        Assert.Equal(rig.Gio + XemLaneHost.XoaLiveNghiThuLai, tt.ThuLaiTu);   // nghỉ ngắn cố định, KHÔNG lùi nhịp theo bậc lỗi
        lock (rig.R.Nhat) { Assert.Contains(rig.R.Nhat, d => d.Contains("yêu cầu #7") && d.Contains(ghiChu) && !d.Contains("lỗi lần")); }
        var nhip = rig.Host.RequestAutoDeleteLive([MucYc(5, 7, 2)], false);   // chưa tới giờ ⇒ im lặng
        Assert.Equal(AutoDeleteLiveState.Nothing, nhip.State);
        Assert.False(nhip.Blocked);
        Assert.Single(rig.MucTieu);
        // Hub đã chốt done ⇒ nhịp nền kế dọn trạng thái im lặng.
        rig.Gio += TimeSpan.FromMinutes(5);
        rig.Host.DonTrangThaiYeuCauDaXong([]);
        Assert.Null(rig.Host.TrangThaiYeuCauXoa(7));
    }

    [Fact]
    public async Task EntryLoiCu_YeuCauDaDoneTrenHub_NhipNenDonImLang_KhongMoTrinhDuyet_KhongDemLoiThem()
    {
        using var rig = new Rig();
        rig.R.Svc.ThuMucTrangThai = rig.R.Svc.BaseDir;
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        ThanLoi(rig);
        for (var n = 1; n <= 4; n++)
        {
            rig.Host.RequestAutoDeleteLive([MucYc(5, 7)], userInitiated: n == 1);
            await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
            rig.Gio += XemLaneHost.LuiNhipXoaLive(n) + TimeSpan.FromSeconds(1);
        }
        Assert.Equal(4, rig.Host.TrangThaiYeuCauXoa(7)!.SoLanLoi);   // giống máy thật: "lỗi lần 4/5"
        var soLuot = rig.MucTieu.Count;
        var soCuaSo = rig.R.CuaSo.Count;
        var nhatTruoc = rig.R.Nhat.Count;

        rig.Host.DonTrangThaiYeuCauDaXong([(5L, 8L)]);                  // yêu cầu #7 không còn pending (đã done), shop có yêu cầu khác
        Assert.Null(rig.Host.TrangThaiYeuCauXoa(7));
        Assert.Equal(soLuot, rig.MucTieu.Count);                        // không chạy lượt nào
        Assert.Equal(soCuaSo, rig.R.CuaSo.Count);                       // không mở cửa sổ / trình duyệt
        Assert.Equal(nhatTruoc, rig.R.Nhat.Count);                      // không ghi dòng nhật ký nào
        Assert.False(rig.Host.DangXoaSpTuDong);
        using var host2 = new XemLaneHost(rig.R.Svc) { GioXoaLive = () => rig.Gio };   // đã lưu bền
        Assert.Null(host2.TrangThaiYeuCauXoa(7));
    }

    [Fact]
    public async Task DonTrangThai_GiuYeuCauConPending_VaYeuCauVuaCapNhat()
    {
        using var rig = new Rig();
        rig.R.Svc.ThuMucTrangThai = rig.R.Svc.BaseDir;
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        ThanLoi(rig);
        rig.Host.RequestAutoDeleteLive([MucYc(5, 7)], userInitiated: true);
        await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
        rig.Gio += TimeSpan.FromMinutes(1);
        rig.Host.DonTrangThaiYeuCauDaXong([]);                          // mới cập nhật 1 phút: chưa dọn (tránh đua với yêu cầu mới)
        Assert.NotNull(rig.Host.TrangThaiYeuCauXoa(7));
        rig.Gio += TimeSpan.FromMinutes(5);
        rig.Host.DonTrangThaiYeuCauDaXong([(5L, 7L)]);                  // vẫn pending trên Hub: giữ
        Assert.NotNull(rig.Host.TrangThaiYeuCauXoa(7));
        rig.Host.DonTrangThaiYeuCauDaXong([]);
        Assert.Null(rig.Host.TrangThaiYeuCauXoa(7));
    }

    [Fact]
    public async Task DonTrangThai_YeuCauConPending_GiuNguyenDauChanNamLanLoi_KhongMoLuotMoi()
    {
        using var rig = new Rig();
        rig.R.Svc.ThuMucTrangThai = rig.R.Svc.BaseDir;
        rig.TaiKhoanCoShop("a@mail.com", "shop.mot", "5");
        ThanLoi(rig);
        for (var n = 1; n <= XemLaneHost.XoaLiveSoLanToiDa; n++)
        {
            rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], userInitiated: n == 1);
            await XemRig.ChoAsync(() => !rig.Host.DangXoaSpTuDong);
            rig.Gio += XemLaneHost.LuiNhipXoaLive(n) + TimeSpan.FromSeconds(1);
        }
        var soLuot = rig.MucTieu.Count;
        rig.Host.DonTrangThaiYeuCauDaXong([(5L, 11L)]);                 // Hub vẫn liệt kê #11 là pending: giữ dấu chặn 5/5
        var tt = rig.Host.TrangThaiYeuCauXoa(11)!;
        Assert.Equal(XemLaneHost.XoaLiveSoLanToiDa, tt.SoLanLoi);
        Assert.True(rig.Host.RequestAutoDeleteLive([MucYc(5, 11)], false).Blocked);
        Assert.Equal(soLuot, rig.MucTieu.Count);
    }
}
