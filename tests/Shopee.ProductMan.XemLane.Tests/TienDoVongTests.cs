using System.Threading;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

/// <summary>Bảng tiến độ từng shop: hàm thuần <see cref="BangTienDoVong"/> và host phát sự kiện. Không Brave.</summary>
public class TienDoVongTests
{
    private static ShopListItem Shop(string ten, string login) => new("1", ten, login);

    private static TienDoVongTuDong Bat() => BangTienDoVong.BatDau("Đồng bộ SP", "a@mail.com", "Đang mở list shop…");

    [Fact]
    public void BatDau_DangChay_DanhSachRong_CauLaDoiSo()
    {
        var a = BangTienDoVong.BatDau("Đồng bộ SP", "a@mail.com", "Đang mở list shop…");
        Assert.True(a.DangChay);
        Assert.Empty(a.Dong);
        Assert.Equal("Đang mở list shop…", a.Cau);
        Assert.Equal("Đồng bộ SP", a.TenViec);
        Assert.Equal("a@mail.com", a.TenTaiKhoan);

        var b = BangTienDoVong.BatDau("Upload sản phẩm", "b@mail.com", BangTienDoVong.CauDangDocExcel);
        Assert.Equal("Đang đọc file Excel nguồn…", b.Cau);
        Assert.True(b.DangChay);
    }

    [Fact]
    public void NapDanhSach_DaChay_TuChoi_ChuaToi_GiuThuTu_TuChoiKhongVaoXong()
    {
        var shops = new[]
        {
            Shop("Đã chạy", "s1"),
            Shop("Từ chối", "s2"),
            Shop("Chưa", "s3"),
        };
        var ban = BangTienDoVong.NapDanhSach(Bat(), shops, new[] { "s1", "s2" }, new[] { "s2" });

        Assert.Equal(new[] { 1, 2, 3 }, ban.Dong.Select(d => d.Stt).ToArray());
        Assert.Equal(new[] { "Đã chạy", "Từ chối", "Chưa" }, ban.Dong.Select(d => d.TenShop).ToArray());
        Assert.Equal(TrangThaiShopTienDo.DaChayTruoc, ban.Dong[0].TrangThai);
        Assert.Equal(BangTienDoVong.TomTatDaChayTruoc, ban.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, ban.Dong[1].TrangThai);
        Assert.Equal("", ban.Dong[1].TomTat);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[2].TrangThai);
        Assert.True(ban.DangChay);

        var (xong, tuChoi, loi, dang, chua) = ban.Dem();
        Assert.Equal(1, xong);
        Assert.Equal(1, tuChoi);
        Assert.Equal(0, loi);
        Assert.Equal(0, dang);
        Assert.Equal(1, chua);
    }

    [Fact]
    public void NapDanhSach_KhoaRongHoacTrung_KhongGanDaChayTruoc()
    {
        var dup = new[]
        {
            Shop("A", "s1"),
            Shop("B", "s2"),
            Shop("B bis", "s2"),
            Shop("Rỗng", ""),
        };
        var ban = BangTienDoVong.NapDanhSach(Bat(), dup, new[] { "s1", "s2", "" }, new[] { "s2", "" });

        Assert.Equal(TrangThaiShopTienDo.DaChayTruoc, ban.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[1].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[2].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[3].TrangThai);
        Assert.All(ban.Dong.Skip(1), d => Assert.NotEqual(BangTienDoVong.TomTatDaChayTruoc, d.TomTat));
    }

    [Fact]
    public void GhiKetQua_BaNhanh_OkThangCaKhiLoaiLaRateLimit_KhongDoiCauVaDongKhac()
    {
        var shops = new[] { Shop("Một", "s1"), Shop("Hai", "s2"), Shop("Ba", "s3") };
        var ban = BangTienDoVong.NapDanhSach(Bat(), shops, null, null);
        var cau = ban.Cau;

        ban = BangTienDoVong.GhiKetQua(ban, "s1", "Một", true, "rate-limit", "xong dù 429");
        ban = BangTienDoVong.GhiKetQua(ban, "s2", "Hai", false, "rate-limit", "429");
        ban = BangTienDoVong.GhiKetQua(ban, "s3", "Ba", false, "timeout", "lỗi mạng");

        Assert.Equal(TrangThaiShopTienDo.Xong, ban.Dong[0].TrangThai);
        Assert.Equal("xong dù 429", ban.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, ban.Dong[1].TrangThai);
        Assert.Equal("429", ban.Dong[1].TomTat);
        Assert.Equal(TrangThaiShopTienDo.Loi, ban.Dong[2].TrangThai);
        Assert.Equal("lỗi mạng", ban.Dong[2].TomTat);
        Assert.Equal(cau, ban.Cau);

        ban = BangTienDoVong.GhiKetQua(ban, "s3", "Ba", false, "forbidden", "403");
        Assert.Equal(TrangThaiShopTienDo.TuChoi, ban.Dong[2].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Xong, ban.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, ban.Dong[1].TrangThai);

        var (xong, tuChoi, _, _, _) = ban.Dem();
        Assert.Equal(1, xong);
        Assert.Equal(2, tuChoi);
    }

    [Fact]
    public void DanhDauDangLam_MotShop_QuayVeChuaToi_DongDaXongGiuNguyen()
    {
        var shops = new[] { Shop("Một", "s1"), Shop("Hai", "s2") };
        var ban = BangTienDoVong.NapDanhSach(Bat(), shops, null, null);

        ban = BangTienDoVong.DanhDauDangLam(ban, "s1", "Một", "đang 1");
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[1].TrangThai);
        Assert.Equal("đang 1", ban.Cau);

        ban = BangTienDoVong.DanhDauDangLam(ban, "s2", "Hai", "đang 2");
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[1].TrangThai);
        Assert.Equal(1, ban.Dong.Count(d => d.TrangThai == TrangThaiShopTienDo.DangLam));

        ban = BangTienDoVong.GhiKetQua(ban, "s2", "Hai", true, null, "xong 2");
        ban = BangTienDoVong.DanhDauDangLam(ban, "s1", "Một", "đang lại 1");
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Xong, ban.Dong[1].TrangThai);
        Assert.Equal("xong 2", ban.Dong[1].TomTat);
    }

    [Fact]
    public void DanhDauDangLam_NhieuShop_GiuNhieuDangLam_NghiShopAKhongKeoShopB()
    {
        var shops = new[] { Shop("Một", "s1"), Shop("Hai", "s2") };
        var ban = BangTienDoVong.NapDanhSach(Bat(), shops, null, null);
        ban = BangTienDoVong.DanhDauDangLam(ban, "s1", "Một", "đang 1", nhieuShopDangLam: true);
        ban = BangTienDoVong.DanhDauDangLam(ban, "s2", "Hai", "đang 2", nhieuShopDangLam: true);
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[1].TrangThai);

        ban = BangTienDoVong.DanhDauDangLam(ban, "s1", "Một", "Nghỉ 1p00s trước shop kế...", nhieuShopDangLam: true);
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[1].TrangThai);

        ban = BangTienDoVong.KetThuc(ban, "xong");
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[1].TrangThai);
        Assert.False(ban.DangChay);
    }

    [Fact]
    public void KetThuc_TatDangChay_GiuDong_CauRongThiGiuCauCu()
    {
        var shops = new[] { Shop("Một", "s1") };
        var ban = BangTienDoVong.GhiKetQua(BangTienDoVong.NapDanhSach(Bat(), shops, null, null), "s1", "Một", true, null, "ok");
        var xong = BangTienDoVong.KetThuc(ban, "hết lượt");
        Assert.False(xong.DangChay);
        Assert.Equal("hết lượt", xong.Cau);
        Assert.Equal(TrangThaiShopTienDo.Xong, Assert.Single(xong.Dong).TrangThai);

        var giu = BangTienDoVong.KetThuc(xong, "  ");
        Assert.False(giu.DangChay);
        Assert.Equal("hết lượt", giu.Cau);
        Assert.Equal(TrangThaiShopTienDo.Xong, Assert.Single(giu.Dong).TrangThai);
    }

    [Fact]
    public void NhipNghiVaGoiTre_KhongDeShopDaXong_ShopKeVanDangLam()
    {
        var shops = new[] { Shop("Shop Một", "s1"), Shop("Shop Hai", "s2") };
        var ban = BangTienDoVong.GhiKetQua(
            BangTienDoVong.DanhDauDangLam(BangTienDoVong.NapDanhSach(Bat(), shops, null, null), "s1", "Shop Một", "[1/2] Shop Một: Đang mở shop..."),
            "s1", "Shop Một", true, null, "xong shop 1");

        ban = BangTienDoVong.DanhDauDangLam(ban, "s1", "Shop Một", "[1/2] Shop Một: Nghỉ 1p00s trước shop kế...");
        Assert.Equal(TrangThaiShopTienDo.Xong, ban.Dong[0].TrangThai);
        Assert.Equal("xong shop 1", ban.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban.Dong[1].TrangThai);
        Assert.Equal("[1/2] Shop Một: Nghỉ 1p00s trước shop kế...", ban.Cau);

        ban = BangTienDoVong.DanhDauDangLam(ban, "s1", "Shop Một", "[1/2] Shop Một: đang đọc tiếp trang 2");
        Assert.Equal(TrangThaiShopTienDo.Xong, ban.Dong[0].TrangThai);
        Assert.Equal("xong shop 1", ban.Dong[0].TomTat);

        ban = BangTienDoVong.DanhDauDangLam(ban, "s2", "Shop Hai", "[2/2] Shop Hai: Đang mở shop...");
        Assert.Equal(TrangThaiShopTienDo.Xong, ban.Dong[0].TrangThai);
        Assert.Equal("xong shop 1", ban.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[1].TrangThai);
        Assert.Equal("[2/2] Shop Hai: Đang mở shop...", ban.Cau);
    }

    [Fact]
    public void NhipCho429_GiuTuChoi_ThuLaiThatMoiVeDangLam_RoiGhiXong()
    {
        var shops = new[] { Shop("Shop Từ chối", "stu"), Shop("Shop Lỗi", "sloi"), Shop("Đã chạy", "s0") };
        var ban = BangTienDoVong.NapDanhSach(Bat(), shops, new[] { "s0" }, null);
        ban = BangTienDoVong.GhiKetQua(ban, "stu", "Shop Từ chối", false, "rate-limit", "429 shop");
        ban = BangTienDoVong.GhiKetQua(ban, "sloi", "Shop Lỗi", false, "timeout", "lỗi thường");

        ban = BangTienDoVong.DanhDauDangLam(ban, "stu", "Shop Từ chối", "[1/3] Shop Từ chối: Shopee giới hạn tần suất — chờ đến 09:10 rồi chạy tiếp");
        Assert.Equal(TrangThaiShopTienDo.TuChoi, ban.Dong[0].TrangThai);
        Assert.Equal("429 shop", ban.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.Loi, ban.Dong[1].TrangThai);
        Assert.Equal("lỗi thường", ban.Dong[1].TomTat);
        Assert.Equal(TrangThaiShopTienDo.DaChayTruoc, ban.Dong[2].TrangThai);
        Assert.Equal(BangTienDoVong.TomTatDaChayTruoc, ban.Dong[2].TomTat);
        Assert.Contains("chờ đến 09:10 rồi chạy tiếp", ban.Cau);

        ban = BangTienDoVong.DanhDauDangLam(ban, "sloi", "Shop Lỗi", "[2/3] Shop Lỗi: chờ 3 phút rồi thử lại");
        Assert.Equal(TrangThaiShopTienDo.Loi, ban.Dong[1].TrangThai);
        Assert.Equal("lỗi thường", ban.Dong[1].TomTat);

        ban = BangTienDoVong.DanhDauDangLam(ban, "stu", "Shop Từ chối", "[1/3] Shop Từ chối: " + BangTienDoVong.CauThuLaiDangMoShop + "...");
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[0].TrangThai);
        Assert.Equal("", ban.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.Loi, ban.Dong[1].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.DaChayTruoc, ban.Dong[2].TrangThai);

        ban = BangTienDoVong.GhiKetQua(ban, "stu", "Shop Từ chối", true, null, "thử lại: xong");
        Assert.Equal(TrangThaiShopTienDo.Xong, ban.Dong[0].TrangThai);
        Assert.Equal("thử lại: xong", ban.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.Loi, ban.Dong[1].TrangThai);
    }

    [Fact]
    public void KetThuc_DongDangLamConLaiThanhChuaToi_GiuKetQua()
    {
        var shops = new[] { Shop("Một", "s1"), Shop("Hai", "s2") };
        var ban = BangTienDoVong.NapDanhSach(Bat(), shops, null, null);
        ban = BangTienDoVong.GhiKetQua(ban, "s1", "Một", true, null, "xong 1");
        ban = BangTienDoVong.DanhDauDangLam(ban, "s2", "Hai", "đang shop 2");

        var xong = BangTienDoVong.KetThuc(ban, "Đã dừng Đồng bộ SP.");
        Assert.False(xong.DangChay);
        Assert.Equal(TrangThaiShopTienDo.Xong, xong.Dong[0].TrangThai);
        Assert.Equal("xong 1", xong.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, xong.Dong[1].TrangThai);
        Assert.Equal("Đã dừng Đồng bộ SP.", xong.Cau);
    }

    [Fact]
    public void DungGiuaThuLai_TraVeTuChoi_ConTomTat429()
    {
        var shops = new[] { Shop("Shop Từ chối", "stu") };
        var ban = BangTienDoVong.GhiKetQua(
            BangTienDoVong.NapDanhSach(Bat(), shops, null, null),
            "stu", "Shop Từ chối", false, "rate-limit", "429 …");
        ban = BangTienDoVong.DanhDauDangLam(ban, "stu", "Shop Từ chối", "[1/1] Shop Từ chối: " + BangTienDoVong.CauThuLaiDangMoShop + "...");
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[0].TrangThai);
        Assert.Equal("", ban.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, ban.Dong[0].TrangThaiCu);
        Assert.Equal("429 …", ban.Dong[0].TomTatCu);

        ban = BangTienDoVong.DanhDauDangLam(ban, "stu", "Shop Từ chối", "[1/1] Shop Từ chối: đang đọc tiếp");
        Assert.Equal(TrangThaiShopTienDo.TuChoi, ban.Dong[0].TrangThaiCu);
        Assert.Equal("429 …", ban.Dong[0].TomTatCu);

        var xong = BangTienDoVong.KetThuc(ban, "Đã dừng.");
        Assert.Equal(TrangThaiShopTienDo.TuChoi, Assert.Single(xong.Dong).TrangThai);
        Assert.Equal("429 …", xong.Dong[0].TomTat);
        Assert.Null(xong.Dong[0].TrangThaiCu);
        Assert.Null(xong.Dong[0].TomTatCu);
    }

    [Fact]
    public void ThuLaiGhiKetQuaXong_KetThucGiuTomTatMoi_KhongCon429()
    {
        var shops = new[] { Shop("Shop Từ chối", "stu") };
        var ban = BangTienDoVong.GhiKetQua(
            BangTienDoVong.NapDanhSach(Bat(), shops, null, null),
            "stu", "Shop Từ chối", false, "rate-limit", "429 …");
        ban = BangTienDoVong.DanhDauDangLam(ban, "stu", "Shop Từ chối", BangTienDoVong.CauThuLaiDangMoShop + "...");
        ban = BangTienDoVong.GhiKetQua(ban, "stu", "Shop Từ chối", true, null, "thử lại: xong");
        Assert.Null(ban.Dong[0].TrangThaiCu);
        Assert.Null(ban.Dong[0].TomTatCu);

        var xong = BangTienDoVong.KetThuc(ban, "hết lượt");
        Assert.Equal(TrangThaiShopTienDo.Xong, xong.Dong[0].TrangThai);
        Assert.Equal("thử lại: xong", xong.Dong[0].TomTat);
        Assert.DoesNotContain("429", xong.Dong[0].TomTat);
        Assert.Null(xong.Dong[0].TrangThaiCu);
    }

    [Fact]
    public void KetThuc_DangLamLanDauKhongCoNho_ThanhChuaToi()
    {
        var shops = new[] { Shop("Một", "s1") };
        var ban = BangTienDoVong.DanhDauDangLam(BangTienDoVong.NapDanhSach(Bat(), shops, null, null), "s1", "Một", "Đang mở shop...");
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[0].TrangThai);
        Assert.Null(ban.Dong[0].TrangThaiCu);

        var xong = BangTienDoVong.KetThuc(ban, "Đã dừng.");
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, Assert.Single(xong.Dong).TrangThai);
        Assert.Equal("", xong.Dong[0].TomTat);
    }

    [Fact]
    public void CapNhatTomTat_KhongDeDongDaXong_GoSoTienTrinh()
    {
        var shops = new[] { Shop("Một", "s1") };
        var ban = BangTienDoVong.NapDanhSach(Bat(), shops, null, null);
        ban = BangTienDoVong.GhiKetQua(ban, "s1", "Một", true, null, "gắn 5/5 SP");
        ban = BangTienDoVong.CapNhatTomTat(ban, "s1", "Một", "tiến trình 1 · gắn 5/5 SP", "1");
        Assert.Equal(TrangThaiShopTienDo.Xong, ban.Dong[0].TrangThai);
        Assert.Equal("gắn 5/5 SP", ban.Dong[0].TomTat);
        Assert.Equal("", ban.Dong[0].TienTrinh);
    }

    [Fact]
    public void DanhDauDangLam_MoLaiLoi_VeDangLam()
    {
        var shops = new[] { Shop("Một", "s1") };
        var ban = BangTienDoVong.GhiKetQua(BangTienDoVong.NapDanhSach(Bat(), shops, null, null), "s1", "Một", false, null, "lỗi");
        Assert.Equal(TrangThaiShopTienDo.Loi, ban.Dong[0].TrangThai);
        ban = BangTienDoVong.DanhDauDangLam(ban, "s1", "Một", "làm lại", nhieuShopDangLam: true, tomTat: "gắn 1/5 SP", tienTrinh: "2", moLaiLoi: true);
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban.Dong[0].TrangThai);
        Assert.Equal("2", ban.Dong[0].TienTrinh);
    }

    [Fact]
    public async Task Host_HaiShop_OkVaLoi_PhatDungBan_NguoiNgheNemKhongHongLuot()
    {
        using var rig = new XemRig();
        var email = "hai@mail.com";
        var id = rig.ThemTaiKhoan(email);
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "s1"),
            new ShopListItem("2", "Shop Hai", "s2"),
        };
        rig.Host.ThanQuanLySpTheoVong = (_, _, _, _, tienDo, khiXong, _, chon, _) =>
        {
            var chay = chon!(shops);
            tienDo(new TienDoQuanLySp(1, chay.Count, chay[0].ShopName, "đang shop 1"));
            var mot1 = new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(chay[0]), chay[0].ShopName, true, "xong shop 1");
            khiXong(mot1);
            tienDo(new TienDoQuanLySp(2, chay.Count, chay[1].ShopName, "đang shop 2"));
            var mot2 = new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(chay[1]), chay[1].ShopName, false, "lỗi shop 2", "timeout");
            khiXong(mot2);
            return Task.FromResult(new KetQuaQuanLySp(new[] { mot1, mot2 }, chay.Count, false, null, null));
        };

        var ban = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += _ => throw new InvalidOperationException("người nghe hỏng");
        rig.Host.TienDoVongDoi += b => ban.Add(b);

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo);

        Assert.True(daChay, cau);
        Assert.Equal(7, ban.Count);

        Assert.True(ban[0].DangChay);
        Assert.Empty(ban[0].Dong);
        Assert.Equal(BangTienDoVong.CauDangMoListShop, ban[0].Cau);
        Assert.Equal("Đồng bộ SP", ban[0].TenViec);
        Assert.Equal(email, ban[0].TenTaiKhoan);

        Assert.Equal(new[] { TrangThaiShopTienDo.ChuaToi, TrangThaiShopTienDo.ChuaToi }, ban[1].Dong.Select(d => d.TrangThai).ToArray());
        Assert.Equal(new[] { "Shop Một", "Shop Hai" }, ban[1].Dong.Select(d => d.TenShop).ToArray());

        Assert.Equal(TrangThaiShopTienDo.DangLam, ban[2].Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban[2].Dong[1].TrangThai);

        Assert.Equal(TrangThaiShopTienDo.Xong, ban[3].Dong[0].TrangThai);
        Assert.Equal("xong shop 1", ban[3].Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, ban[3].Dong[1].TrangThai);
        Assert.Equal(ban[2].Cau, ban[3].Cau);

        Assert.Equal(TrangThaiShopTienDo.Xong, ban[4].Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.DangLam, ban[4].Dong[1].TrangThai);

        Assert.Equal(TrangThaiShopTienDo.Loi, ban[5].Dong[1].TrangThai);
        Assert.Equal("lỗi shop 2", ban[5].Dong[1].TomTat);
        Assert.Equal(TrangThaiShopTienDo.Xong, ban[5].Dong[0].TrangThai);

        Assert.False(ban[6].DangChay);
        Assert.Equal(cau, ban[6].Cau);
        Assert.Equal(TrangThaiShopTienDo.Xong, ban[6].Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.Loi, ban[6].Dong[1].TrangThai);
        Assert.Equal((1, 0, 1, 0, 0), ban[6].Dem());
    }

    [Fact]
    public async Task Host_NghiSauShopXong_KhongKeoVeChuaToi_ShopKeDangLam()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("nghi@mail.com");
        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "s1"),
            new ShopListItem("2", "Shop Hai", "s2"),
        };
        rig.Host.ThanQuanLySpTheoVong = (_, _, _, _, tienDo, khiXong, _, chon, _) =>
        {
            var chay = chon!(shops);
            tienDo(new TienDoQuanLySp(1, chay.Count, chay[0].ShopName, "Đang mở shop..."));
            var mot1 = new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(chay[0]), chay[0].ShopName, true, "xong shop 1");
            khiXong(mot1);
            tienDo(new TienDoQuanLySp(1, chay.Count, chay[0].ShopName, "Nghỉ 1p00s trước shop kế..."));
            tienDo(new TienDoQuanLySp(1, chay.Count, chay[0].ShopName, "đang đọc tiếp trang 2"));
            tienDo(new TienDoQuanLySp(2, chay.Count, chay[1].ShopName, "Đang mở shop..."));
            var mot2 = new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(chay[1]), chay[1].ShopName, false, "lỗi shop 2", "timeout");
            khiXong(mot2);
            return Task.FromResult(new KetQuaQuanLySp(new[] { mot1, mot2 }, chay.Count, false, null, null));
        };

        var ban = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += b => ban.Add(b);
        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        Assert.True(daChay, cau);

        var nghi = ban.First(b => b.Cau.Contains("Nghỉ 1p00s trước shop kế", StringComparison.Ordinal));
        Assert.Equal(TrangThaiShopTienDo.Xong, nghi.Dong[0].TrangThai);
        Assert.Equal("xong shop 1", nghi.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, nghi.Dong[1].TrangThai);

        var tre = ban.First(b => b.Cau.Contains("đang đọc tiếp trang 2", StringComparison.Ordinal));
        Assert.Equal(TrangThaiShopTienDo.Xong, tre.Dong[0].TrangThai);
        Assert.Equal("xong shop 1", tre.Dong[0].TomTat);

        var moShop2 = ban.Last(b => b.Dong[1].TrangThai == TrangThaiShopTienDo.DangLam);
        Assert.Equal(TrangThaiShopTienDo.Xong, moShop2.Dong[0].TrangThai);
        Assert.Equal("xong shop 1", moShop2.Dong[0].TomTat);
        Assert.Contains("Đang mở shop", moShop2.Cau, StringComparison.Ordinal);

        Assert.False(ban[^1].DangChay);
        Assert.Equal(TrangThaiShopTienDo.Xong, ban[^1].Dong[0].TrangThai);
        Assert.Equal("xong shop 1", ban[^1].Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.Loi, ban[^1].Dong[1].TrangThai);
    }

    [Fact]
    public async Task Host_VongDo_ShopDaToiVaBiTuChoi_DanhDauDung_ShopSeChayMoiNhanTienDo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("vong@mail.com");
        rig.Host.KhoVongChoTest.GhiToiLuot(id, ViecQuanLySp.DongBo, "s1", DateTime.UtcNow, "Shop Một", ok: true);
        rig.Host.KhoVongChoTest.GhiToiLuot(id, ViecQuanLySp.DongBo, "stu", DateTime.UtcNow, "Shop Từ chối", ok: false);

        var shops = new[]
        {
            new ShopListItem("1", "Shop Một", "s1"),
            new ShopListItem("2", "Shop Từ chối", "stu"),
            new ShopListItem("3", "Shop Hai", "s2"),
        };
        rig.Host.ThanQuanLySpTheoVong = (_, _, _, _, tienDo, khiXong, _, chon, _) =>
        {
            var chay = chon!(shops);
            Assert.Equal(new[] { "s2" }, chay.Select(OrdersBridgeSession.KhoaShop).ToArray());
            tienDo(new TienDoQuanLySp(1, chay.Count, chay[0].ShopName, "đang shop còn"));
            var mot = new KetQuaQuanLySpMotShop(OrdersBridgeSession.KhoaShop(chay[0]), chay[0].ShopName, true, "xong shop còn");
            khiXong(mot);
            return Task.FromResult(new KetQuaQuanLySp(new[] { mot }, shops.Length, false, null, null));
        };

        var ban = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += b => ban.Add(b);
        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.DongBo);
        Assert.True(daChay, cau);

        var nap = ban.First(b => b.Dong.Count == 3);
        Assert.Equal(TrangThaiShopTienDo.DaChayTruoc, nap.Dong[0].TrangThai);
        Assert.Equal(BangTienDoVong.TomTatDaChayTruoc, nap.Dong[0].TomTat);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, nap.Dong[1].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.ChuaToi, nap.Dong[2].TrangThai);

        var dang = ban.First(b => b.Dong.Any(d => d.TrangThai == TrangThaiShopTienDo.DangLam));
        Assert.Equal(TrangThaiShopTienDo.DaChayTruoc, dang.Dong[0].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.TuChoi, dang.Dong[1].TrangThai);
        Assert.Equal(TrangThaiShopTienDo.DangLam, dang.Dong[2].TrangThai);

        Assert.False(ban[^1].DangChay);
        Assert.Equal(TrangThaiShopTienDo.Xong, ban[^1].Dong[2].TrangThai);
        Assert.Equal((2, 1, 0, 0, 0), ban[^1].Dem());
    }

    [Fact]
    public async Task DocExcel_PhatDangChayTruocPipeline_LoiDoc_KetThucGiuCau()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("doc@mail.com");
        var runner = new RunnerTreo();
        rig.Svc.TaoBoXuat = _ => runner;
        var goi = 0;
        rig.Host.ThanAutoUploadPipeline = (_, _, _, _, _, _, _, _) =>
        {
            Interlocked.Increment(ref goi);
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };
        var ban = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += b => ban.Add(b);
        var tien = new List<string>();

        var chay = rig.Host.ChayTuDongUploadAsync(Plan(id), default, tien.Add);
        try
        {
            await XemRig.ChoAsync(() => runner.VaoPrepare.Task.IsCompleted || chay.IsCompleted);
            Assert.True(runner.VaoPrepare.Task.IsCompleted, chay.IsCompleted ? "trả về trước Prepare" : "Prepare không được gọi");
            Assert.True(ban[0].DangChay);
            Assert.Equal(BangTienDoVong.CauDangDocExcel, ban[0].Cau);
            Assert.Empty(ban[0].Dong);
            Assert.Equal("Upload sản phẩm", ban[0].TenViec);
            Assert.Equal(0, goi);
            Assert.Contains("Đang đọc file Excel nguồn cho Auto Upload…", tien);
        }
        finally
        {
            runner.KetPrepare.TrySetResult("lỗi đọc");
        }

        var xong = await chay;
        Assert.False(xong.DaChay);
        Assert.Contains("lỗi đọc", xong.Cau);
        Assert.False(ban[^1].DangChay);
        Assert.Equal("lỗi đọc", ban[^1].Cau);
        Assert.Equal(0, goi);
    }

    [Fact]
    public async Task MoListShop_VaXoaSp_KhongPhatTienDo()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("khong@mail.com");
        var ban = new List<TienDoVongTuDong>();
        rig.Host.TienDoVongDoi += b => ban.Add(b);

        rig.Host.ThanMoListShop = (_, _, _) =>
            Task.FromResult(new OrdersBridgeSliceResult([new ShopListItem("1", "Shop", "s")], null, null, false, null));
        var mo = await rig.Host.OpenListShopAsync(id);
        Assert.True(mo.Started, mo.Message);
        Assert.Empty(ban);

        rig.Host.ThanQuanLySp = (_, _, _, _, _, _, _, _) =>
            Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.XoaSpDangBan);
        Assert.True(daChay, cau);
        Assert.Empty(ban);
    }

    private static AutoUploadPlan Plan(long id) => new(
        id, "a@mail.com", "x.xlsx", true, "S", 0, 0, "Sắc Đẹp", true, 3369,
        [new AutoUploadShopTarget("f1", "Shop", "shop", null, null, null, null)]);

    private sealed class RunnerTreo : IAutoUploadRunner
    {
        public TaskCompletionSource VaoPrepare { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string?> KetPrepare { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string ExportDirectory => "";
        public async Task<string?> PrepareAsync(CancellationToken ct = default)
        {
            VaoPrepare.TrySetResult();
            return await KetPrepare.Task.WaitAsync(ct);
        }
        public Task<AutoUploadShopExportResult> ExportShopAsync(AutoUploadShopTarget shop, string templatePath, long? verifiedShopeeShopId, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(new AutoUploadShopExportResult(false, [], "không"));
        public void MarkShopUploaded(string accountFormId) { }
    }
}
