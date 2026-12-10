using System;
using System.Collections.Generic;
using System.Linq;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Luật THUẦN của "Đồng bộ SP ĐỌC DẦN" (<see cref="DocDanSp"/>, <see cref="LichDongBoSp"/> phần mới): chuyển pha theo từng trang, chốt chất lượng cộng dồn, ngân sách thời gian lượt ghé
/// (B6), luật đối chiếu (đối chứng + hai lần 'không còn' ở hai lượt ghé khác nhau; mỗi lần kiểm hỏi cả is_draft=false và true), kế hoạch CHỐT (vòng sửa 1 phần B: danh sách id đích danh cho lệnh chốt riêng của Hub, không
/// còn "chạm" bản ghi Hub), kiểm ĐỦ danh sách (B3), hạn theo tiến triển (B5) và phanh. Hai bất biến sống còn: KHÔNG đánh gone SP còn bán, KHÔNG làm sống lại SP đã xoá.
/// </summary>
public class DocDanSpLuatTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);

    private static TienDoDocDan Moi() => DocDanSp.LuotMoi("shop", "777", "https://hub", T0);

    private static KetQuaTrangSp Trang(int soSp, string? tiep, long? total = null, int size = 48, int khongDoc = 0, int thieuSku = 0, int? soDong = null)
        => new(true, null, null, Enumerable.Range(1, soSp).Select(i => new SanPhamAnhChup(i, "x", "s", "live", 1, 1, 1, null, null, null, null)).ToList(),
            tiep, total, size, soDong ?? soSp, khongDoc, thieuSku, "{}");

    // ═════════════════════════ chuyển pha theo từng trang ═════════════════════════

    [Fact]
    public void ApDungTrang_Live_GhiConTroVaTotalTrangDau_RoiSangDraftKhiHet()
    {
        var t = Moi();
        t = DocDanSp.ApDungTrang(t, Trang(48, "c48", total: 100), laTrangDauCuaDanhSach: true, out var loi);
        Assert.Null(loi);
        Assert.Equal(DocDanSp.PhaLive, t.Pha);
        Assert.Equal("c48", t.Cursor);
        Assert.Equal(100, t.TotalLive);
        Assert.Equal(48, t.Size);
        Assert.Equal(1, t.SoTrang);

        t = DocDanSp.ApDungTrang(t, Trang(48, "c96", total: 100), false, out _);
        Assert.Equal(100, t.TotalLive);                         // total CHỈ ghi ở trang đầu
        t = DocDanSp.ApDungTrang(t, Trang(4, null, total: 100), false, out _);
        Assert.Equal(DocDanSp.PhaXacNhanLive, t.Pha);           // hết live ⇒ sang pha XÁC NHẬN live (C1: chưa được coi là đủ), trang 1, cỡ chưa biết
        Assert.Null(t.Cursor);
        Assert.Equal(1, t.Page);
        Assert.Equal(0, t.Size);
        Assert.Equal(0, t.SoTrang);
        Assert.Equal(1, t.LanDoc);
        Assert.Equal(100, t.TotalLive);
    }

    [Fact]
    public void ApDungTrang_Draft_TangTrang_RoiSangDoiChieuKhiHet()
    {
        var t = Moi() with { Pha = DocDanSp.PhaDraft };
        t = DocDanSp.ApDungTrang(t, Trang(20, "2", total: 45, size: 20), true, out _);
        Assert.Equal(DocDanSp.PhaDraft, t.Pha);
        Assert.Equal(2, t.Page);
        Assert.Equal(20, t.Size);
        Assert.Equal(45, t.TotalDraft);
        t = DocDanSp.ApDungTrang(t, Trang(20, "3", total: 45, size: 20), false, out _);
        Assert.Equal(3, t.Page);
        t = DocDanSp.ApDungTrang(t, Trang(5, null, total: 45, size: 20), false, out _);
        Assert.Equal(DocDanSp.PhaXacNhanDraft, t.Pha);          // hết draft ⇒ pha XÁC NHẬN draft (C1), chưa phải đối chiếu
    }

    [Fact]
    public void ViecDocTrangKeTiep_LiveTrangDauKhongCursor_DraftTheoPage_PhaKhacNull()
    {
        var t = Moi();
        var v = DocDanSp.ViecDocTrangKeTiep(t)!;
        Assert.Equal(new ViecTrangSp("live", null, 1, 0), v);
        v = DocDanSp.ViecDocTrangKeTiep(t with { Cursor = "c48", Size = 48 })!;
        Assert.Equal(new ViecTrangSp("live", "c48", 1, 48), v);
        v = DocDanSp.ViecDocTrangKeTiep(t with { Pha = DocDanSp.PhaDraft, Page = 3, Size = 20 })!;
        Assert.Equal(new ViecTrangSp("draft", null, 3, 20), v);
        Assert.Equal(new ViecTrangSp("live", null, 1, 0), DocDanSp.ViecDocTrangKeTiep(t with { Pha = DocDanSp.PhaXacNhanLive, Cursor = "c48", Page = 5, Size = 0 }));      // xác nhận: luôn TRANG 1
        Assert.Equal(new ViecTrangSp("draft", null, 1, 0), DocDanSp.ViecDocTrangKeTiep(t with { Pha = DocDanSp.PhaXacNhanDraft, Page = 5 }));
        Assert.Null(DocDanSp.ViecDocTrangKeTiep(t with { Pha = DocDanSp.PhaDoiChieu }));
        Assert.Null(DocDanSp.ViecDocTrangKeTiep(t with { Pha = DocDanSp.PhaChot }));
    }

    // ═════════════════════════ chốt chất lượng cộng dồn trên cả lượt (B3) ═════════════════════════

    [Fact]
    public void ChatLuong_DongKhongDocDuocQuaMax5Va5Phan_Tram_DungLuot()
    {
        Assert.Null(DocDanSp.KiemChatLuongCongDon(0, 0, 0));
        Assert.Null(DocDanSp.KiemChatLuongCongDon(48, 5, 0));            // đúng ngưỡng max(5, 5%) = 5
        Assert.NotNull(DocDanSp.KiemChatLuongCongDon(48, 6, 0));
        Assert.Null(DocDanSp.KiemChatLuongCongDon(1000, 50, 0));         // 5% của 1000 = 50
        Assert.NotNull(DocDanSp.KiemChatLuongCongDon(1000, 51, 0));
        Assert.NotNull(DocDanSp.KiemChatLuongCongDon(3, 3, 0));          // có dòng hỏng mà không SP hợp lệ nào
    }

    [Fact]
    public void ChatLuong_ThieuKhoaSkuQuaNguong_DungLuot()
    {
        Assert.Null(DocDanSp.KiemChatLuongCongDon(100, 0, 5));
        Assert.NotNull(DocDanSp.KiemChatLuongCongDon(100, 0, 6));
        Assert.Null(DocDanSp.KiemChatLuongCongDon(1000, 0, 50));
        Assert.NotNull(DocDanSp.KiemChatLuongCongDon(1000, 0, 51));
    }

    [Fact]
    public void ChatLuong_CongDonQuaNhieuTrang_MoiTrangMotItNhungTongVuotThi_DungLuotKhongChot()
    {
        // 10 trang × 48 dòng, mỗi trang 1 dòng hỏng ⇒ từng trang chỉ 2% nhưng tích luỹ đến trang 7 là 7 > max(5, 5% × 336 = 16.8)? 7 < 16.8 ⇒ vẫn ổn; tới 20 trang × 48, 1 hỏng/trang = 20 < 48 vẫn ổn.
        // Dùng trang xấu hơn: mỗi trang 4 dòng hỏng (8%): trang 2 đã là 8/96 = 8,3% > max(5, 4,8) ⇒ dừng.
        var t = Moi();
        t = DocDanSp.ApDungTrang(t, Trang(44, "c1", total: 500, khongDoc: 4, soDong: 48), true, out var loi);
        Assert.Null(loi);                                                 // 4/48 ≤ 5 tuyệt đối
        t = DocDanSp.ApDungTrang(t, Trang(44, "c2", total: 500, khongDoc: 4, soDong: 48), false, out loi);
        Assert.NotNull(loi);                                              // 8/96 > max(5, 4.8) — CỘNG DỒN mới thấy
        Assert.Contains("không đọc được id", loi);
    }

    [Fact]
    public void ChatLuong_TrangDauKhongCoSpNaoDuTotalLonHon0_DungLuot_NhungTotalBang0ThiOk()
    {
        DocDanSp.ApDungTrang(Moi(), Trang(0, null, total: 120), true, out var loi);
        Assert.NotNull(loi);
        Assert.Contains("total=120", loi);
        DocDanSp.ApDungTrang(Moi(), Trang(0, null, total: 0), true, out loi);
        Assert.Null(loi);
        DocDanSp.ApDungTrang(Moi(), Trang(0, null, total: null), true, out loi);
        Assert.Null(loi);
        // 0 SP ở trang SAU (không phải trang đầu) không phải lỗi chất lượng (extension đã bắt "rỗng mà còn cursor").
        DocDanSp.ApDungTrang(Moi() with { Cursor = "c48" }, Trang(0, null, total: 100), false, out loi);
        Assert.Null(loi);
    }

    [Fact]
    public void ChatLuong_QuaTranTrangMoiDanhSach_DungLuot()
    {
        var t = Moi() with { SoTrang = DocDanSp.TranTrangMoiDanhSach };
        DocDanSp.ApDungTrang(t, Trang(48, "cx"), false, out var loi);
        Assert.NotNull(loi);
        Assert.Contains("400", loi);
        DocDanSp.ApDungTrang(t, Trang(48, null), false, out loi);           // trang thứ 401 mà là trang CUỐI thì không vượt thêm
        Assert.Null(loi);
    }

    // ═════════════════════════ ngân sách thời gian lượt ghé (B6) ═════════════════════════

    /// <summary>
    /// Vòng sửa 3, D10 ĐỔI bài này (luật cũ: có shop kế ⇒ ngân sách = nghỉ tối thiểu − 30 giây, nên nghỉ 60 giây ⇒ 30 giây, nghỉ 2 phút ⇒ 90 giây, không bao giờ mở được lượt kiểm ở shop không phải cuối vòng): nay ngân sách =
    /// LỚN NHẤT của (nghỉ tối thiểu − 30 giây) và 150 giây, có hay không có shop kế; vẫn ≤ hạn cứng 4 phút.
    /// </summary>
    [Theory]
    [InlineData(true, 300, 240)]     // nghỉ tối thiểu 5 phút − 30 = 270 ⇒ trần hạn cứng 4 phút
    [InlineData(true, 210, 180)]     // 3,5 phút − 30 giây = 180 > 150 ⇒ giữ theo nghỉ
    [InlineData(true, 180, 150)]     // nghỉ tối thiểu 3 phút − 30 giây = 150
    [InlineData(true, 120, 150)]     // nghỉ 2 phút (90) < 150 ⇒ NỚI lên 150 (D10; luật cũ 90)
    [InlineData(true, 60, 150)]      // nghỉ 60 giây (30) ⇒ 150 (luật cũ 30)
    [InlineData(true, 30, 150)]      // (luật cũ 0)
    [InlineData(true, 10, 150)]      // (luật cũ 0)
    [InlineData(false, 180, 150)]    // shop cuối: 150 giây (C5: nâng từ 120 để vừa NganSachToiThieuPhaKiem = 130)
    [InlineData(false, 60, 150)]
    [InlineData(false, 600, 150)]    // shop cuối không có quãng nghỉ phía sau để theo: luôn 150
    [InlineData(true, 600, 240)]     // luôn ≤ hạn cứng 4 phút
    public void NganSachLuotGhe_LonNhatCuaNghiToiThieuTru30Va150_TranHanCung4Phut(bool coShopKe, int quangNghiGiay, int mongGiay)
        => Assert.Equal(TimeSpan.FromSeconds(mongGiay), DocDanSp.NganSachLuotGhe(coShopKe, TimeSpan.FromSeconds(quangNghiGiay)));

    /// <summary>D10: ngân sách của MỌI quãng nghỉ cấu hình ≥ <see cref="DocDanSp.NganSachToiThieuPhaKiem"/> — pha đối chiếu luôn mở được lượt kiểm, shop nào cũng vậy.</summary>
    [Theory]
    [InlineData(true, 60)]
    [InlineData(true, 90)]
    [InlineData(true, 120)]
    [InlineData(false, 60)]
    public void NganSachLuotGhe_NghiNgan60Den120Giay_VanDuMoLuotKiem(bool coShopKe, int quangNghiGiay)
        => Assert.True(DocDanSp.NganSachLuotGhe(coShopKe, TimeSpan.FromSeconds(quangNghiGiay)) >= DocDanSp.NganSachToiThieuPhaKiem);

    /// <summary>D10: vòng check đơn dài thêm bao nhiêu = đã dùng + quãng nghỉ thật − quãng đã bốc (dương khi lượt ghé dùng quá bốc − 30 giây).</summary>
    [Theory]
    [InlineData(300, 90, 0)]        // dùng 90 ≤ 300 − 30 ⇒ nghỉ 210, tổng = 300 = quãng bốc ⇒ không dài thêm
    [InlineData(120, 90, 0)]        // dùng đúng bốc − 30 ⇒ nghỉ sàn 30, tổng = 120 ⇒ không dài thêm
    [InlineData(120, 130, 40)]      // dùng 130 > 120 ⇒ nghỉ sàn 30 ⇒ tổng 160, vượt 40
    [InlineData(60, 100, 70)]       // nghỉ 60 giây, lượt ghé 100 giây ⇒ 100 + 30 − 60 = 70
    [InlineData(60, 0, 0)]
    [InlineData(20, 10, 10)]        // quãng bốc NGẮN HƠN sàn: nghỉ giữ nguyên quãng bốc (20) ⇒ tổng 10 + 20 = 30 ⇒ dài thêm 10
    public void PhanVuotQuangNghi_DungCongThucVaDuongKhiLuotGheDungQuaBocTru30(int bocGiay, int dungGiay, int mongGiay)
        => Assert.Equal(TimeSpan.FromSeconds(mongGiay), DocDanSp.PhanVuotQuangNghi(TimeSpan.FromSeconds(bocGiay), TimeSpan.FromSeconds(dungGiay)));

    [Fact]
    public void DuNganSachChoViec_DaDungCongNghiCongDuKienKhongVuotNganSach()
    {
        var ns = TimeSpan.FromSeconds(150);
        // Quãng nghỉ tối thiểu 3 phút: 3 việc × (nghỉ 25 + dự kiến 6) = 93 giây ⇒ đủ cả 5 việc ở nghỉ cực đại? 5 × 31 = 155 > 150 ⇒ việc thứ 5 phải dừng.
        var dung = TimeSpan.Zero;
        var soViec = 0;
        while (DocDanSp.DuNganSachChoViec(dung, DocDanSp.NghiViecToiDa, ns) && soViec < 10)
        {
            dung += DocDanSp.NghiViecToiDa + DocDanSp.UocLuongMotViec;
            soViec++;
        }

        Assert.Equal(4, soViec);                                              // 4 × 31 = 124; việc 5: 124 + 25 + 6 = 155 > 150
        Assert.True(DocDanSp.DuNganSachChoViec(TimeSpan.Zero, DocDanSp.NghiViecToiDa, TimeSpan.FromSeconds(31)));
        Assert.False(DocDanSp.DuNganSachChoViec(TimeSpan.Zero, DocDanSp.NghiViecToiDa, TimeSpan.FromSeconds(30)));
        Assert.False(DocDanSp.DuNganSachChoViec(TimeSpan.Zero, DocDanSp.NghiViecToiThieu, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(300, 0, 300)]       // chưa dùng gì: giữ nguyên quãng đã bốc
    [InlineData(300, 90, 210)]      // bốc 5 phút, đã dùng 90s ⇒ nghỉ 3,5 phút
    [InlineData(180, 150, 30)]      // sàn 30 giây
    [InlineData(180, 400, 30)]      // dùng quá cả quãng ⇒ vẫn còn sàn 30 giây
    [InlineData(20, 10, 20)]        // quãng đã bốc NGẮN HƠN sàn (rig test): không bao giờ dài hơn quãng đã bốc
    [InlineData(120, -5, 120)]      // đồng hồ lùi ⇒ coi như 0
    public void NghiConLai_TruThoiGianGheNhungSan30sVaKhongDaiHonQuangDaBoc(int bocGiay, int dungGiay, int mongGiay)
        => Assert.Equal(TimeSpan.FromSeconds(mongGiay), DocDanSp.NghiConLai(TimeSpan.FromSeconds(bocGiay), TimeSpan.FromSeconds(dungGiay)));

    [Fact]
    public void KhoangNghiViec_15Den25Giay_KhongBaoGioDuoi60GiayChoMotLuotGheMotViec()
    {
        Assert.Equal(TimeSpan.FromSeconds(15), DocDanSp.NghiViecToiThieu);
        Assert.Equal(TimeSpan.FromSeconds(25), DocDanSp.NghiViecToiDa);
        Assert.True(DocDanSp.HanCungLuotGhe == TimeSpan.FromMinutes(4));
        Assert.True(DocDanSp.TranGheShopCuoi == TimeSpan.FromSeconds(150));
        Assert.True(DocDanSp.TranGheShopCuoi >= DocDanSp.NganSachToiThieuPhaKiem, "shop cuối / tài khoản một shop phải mở được lượt kiểm");
        Assert.True(DocDanSp.SanQuangNghi == TimeSpan.FromSeconds(30));
    }

    // ═════════════════════════ đối chiếu: hai lần 'không còn' ở hai lượt ghé khác nhau ═════════════════════════

    private static NghiVanSp Nv(long id = 1) => new(id, false, 0, 0, null, null);

    [Fact]
    public void ApDungKiem_True_ConNgay_False_CanHaiLuotGheKhacNhau_NullQuaBonLanThiCon()
    {
        Assert.Equal("con", DocDanSp.ApDungKiem(Nv(), true, "g1").KetLuan);

        var n = DocDanSp.ApDungKiem(Nv(), false, "g1");
        Assert.Null(n.KetLuan);
        Assert.Equal(1, n.SoLanKhongCon);
        n = DocDanSp.ApDungKiem(n, false, "g1");                              // CÙNG lượt ghé: chưa phải lần xác nhận thứ hai
        Assert.Null(n.KetLuan);
        Assert.Equal(1, n.SoLanKhongCon);
        n = DocDanSp.ApDungKiem(n, false, "g2");
        Assert.Equal("khong-con", n.KetLuan);
        Assert.Equal(2, n.SoLanKhongCon);

        // false rồi true ⇒ còn (thà giữ)
        n = DocDanSp.ApDungKiem(DocDanSp.ApDungKiem(Nv(), false, "g1"), true, "g2");
        Assert.Equal("con", n.KetLuan);

        // null: kiểm lại; quá 4 lần ⇒ CÒN
        n = Nv();
        for (var i = 1; i <= DocDanSp.SoLanNullToiDa; i++) { n = DocDanSp.ApDungKiem(n, null, "g" + i); Assert.Null(n.KetLuan); }
        n = DocDanSp.ApDungKiem(n, null, "g9");
        Assert.Equal("con", n.KetLuan);
    }

    [Fact]
    public void ApDungKiem_DaCoKetLuan_GiuNguyen()
    {
        var con = Nv() with { KetLuan = "con" };
        Assert.Equal("con", DocDanSp.ApDungKiem(con, false, "g1").KetLuan);
        var kc = Nv() with { KetLuan = "khong-con", SoLanKhongCon = 2 };
        Assert.Equal("khong-con", DocDanSp.ApDungKiem(kc, true, "g1").KetLuan);
    }

    [Fact]
    public void ChonNghiVanCanKiem_BoDaKetLuan_BoDaKiemTrongLuotGhe_TheoItemIdTang_ToiDaN()
    {
        var ds = new[] { Nv(5), Nv(3) with { KetLuan = "con" }, Nv(9), Nv(1), Nv(7) };
        var chon = DocDanSp.ChonNghiVanCanKiem(ds, new HashSet<long> { 1 }, 2);
        Assert.Equal(new long[] { 5, 7 }, chon.Select(c => c.ItemId).ToArray());
        Assert.Empty(DocDanSp.ChonNghiVanCanKiem(ds, new HashSet<long>(), 0));
    }

    [Fact]
    public void DaKiemXong_RongHoacMoiDongCoKetLuan()
    {
        Assert.True(DocDanSp.DaKiemXong(Array.Empty<NghiVanSp>()));
        Assert.True(DocDanSp.DaKiemXong(new[] { Nv(1) with { KetLuan = "con" }, Nv(2) with { KetLuan = "khong-con" } }));
        Assert.False(DocDanSp.DaKiemXong(new[] { Nv(1) with { KetLuan = "con" }, Nv(2) }));
    }

    [Theory]
    [InlineData(1, 4)]    // K = 1 (phanh sau 429) mà pha kiểm vẫn cần đối chứng TRƯỚC + một SP (hai câu hỏi is_draft) + đối chứng SAU
    [InlineData(2, 4)]
    [InlineData(3, 6)]    // C4: hai request mỗi đơn vị K — một cặp đối chứng bao NHIỀU SP
    [InlineData(4, 8)]
    [InlineData(5, 8)]    // trần riêng của pha kiểm: không quá TranViecKiemMotLuotGhe = 8 request/lượt ghé
    [InlineData(9, 8)]
    public void SoViecKiemToiDa_KhongDuoiBon_KhongQuaTam_HaiRequestMoiDonViK(int k, int mong)
    {
        Assert.Equal(mong, DocDanSp.SoViecKiemToiDa(k));
        Assert.Equal(8, DocDanSp.TranViecKiemMotLuotGhe);
    }

    [Fact]
    public void NganSachToiThieuPhaKiem_BonViecTheoNghiToiDaCongUocLuongShopInfoDau()
    {
        // C5: tính theo nghỉ TỐI ĐA (25 giây), không theo nghỉ tối thiểu (15 giây): 4 × (25 + 6) + 6 (shop_info đầu) = 130 giây.
        Assert.Equal(TimeSpan.FromSeconds(4 * (25 + 6) + 6), DocDanSp.NganSachToiThieuPhaKiem);
        Assert.Equal(TimeSpan.FromSeconds(31), DocDanSp.ChiPhiToiDaMotViec);
        Assert.Equal(4, DocDanSp.SoViecKiemToiThieu);
    }

    [Fact]
    public void DuNganSachChoSpKiem_CauHoiCuaSpCongDoiChungSau_MoiViecTinhTheoNghiToiDa_BienChinhXac()
    {
        var ns = TimeSpan.FromSeconds(150);
        // SP hai câu + đối chứng SAU = 3 việc × 31 giây = 93 giây.
        Assert.True(DocDanSp.DuNganSachChoSpKiem(TimeSpan.FromSeconds(57), 2, ns));            // 57 + 93 = 150 ⇒ vừa đủ
        Assert.False(DocDanSp.DuNganSachChoSpKiem(TimeSpan.FromSeconds(58), 2, ns));           // 58 + 93 = 151 > 150
        Assert.True(DocDanSp.DuNganSachChoSpKiem(TimeSpan.FromSeconds(88), 1, ns));            // một câu + đối chứng SAU = 62
        Assert.False(DocDanSp.DuNganSachChoSpKiem(TimeSpan.FromSeconds(89), 1, ns));
        // Tính theo nghỉ TỐI THIỂU thì 3 × (15 + 6) = 63 ⇒ vẫn "đủ" ở 87 giây — mà thực tế bốc nghỉ dài sẽ bị cắt trước đối chứng SAU.
        Assert.False(DocDanSp.DuNganSachChoSpKiem(TimeSpan.FromSeconds(87), 2, ns));
    }

    [Fact]
    public void LaLoiThieuNganSach_NhanRaTienTo()
    {
        Assert.True(DocDanSp.LaLoiThieuNganSach(DocDanSp.TienToThieuNganSach + "ngân sách 30s không đủ"));
        Assert.False(DocDanSp.LaLoiThieuNganSach("Hub từ chối"));
        Assert.False(DocDanSp.LaLoiThieuNganSach(null));
    }

    // ═════════════════════════ nghi vấn + kế hoạch chốt ═════════════════════════

    private static SanPhamTrenHub H(long id, string status = "live", DateTime? synced = null, bool gone = false, DateTime? firstSeen = null)
        => new(id, "n" + id, "sku" + id, status, 1, 2, 3, "img", "[{\"id\":1}]", new DateTimeOffset(synced ?? T0.AddDays(-5), TimeSpan.Zero),
            gone ? new DateTimeOffset(T0.AddDays(-2), TimeSpan.Zero) : null, null, null, new DateTimeOffset(firstSeen ?? T0.AddDays(-30), TimeSpan.Zero));

    [Fact]
    public void DungNghiVan_ChiSpHubConLiveHoacDraftMaLuotDocKhongThay_SpGoneKhongPhai()
    {
        var hub = new[] { H(1), H(2), H(3, "draft"), H(4, gone: true), H(5, "hidden"), H(6) };
        var thay = new Dictionary<long, string> { [1] = "live", [6] = "live" };
        var nv = DocDanSp.DungNghiVan(hub, thay);
        Assert.Equal(new long[] { 2, 3 }, nv.Select(n => n.ItemId).ToArray());
        Assert.True(nv.Single(n => n.ItemId == 3).IsDraft);
        Assert.False(nv.Single(n => n.ItemId == 2).IsDraft);
        Assert.Equal(4, DocDanSp.DemSpHubDangGiu(hub));          // 1, 2, 3, 6 (gone và hidden không tính)
    }

    [Theory]
    [InlineData(50, 1000, false)]    // tran = max(50, ceil(5% × 1000) = 50) = 50 ⇒ 50 ổn
    [InlineData(51, 1000, true)]     // 51 > 50
    [InlineData(1000, 100, true)]
    [InlineData(60, 2000, false)]    // 5% của 2000 = 100 ⇒ 60 ≤ 100
    [InlineData(101, 2000, true)]
    [InlineData(0, 0, false)]
    public void LyDoQuaNhieuNghiVan_NhieuHonMax50Va5PhanTramSpHubGiu(int nghiVan, int hubGiu, bool tuChoi)
    {
        var ly = DocDanSp.LyDoQuaNhieuNghiVan(nghiVan, hubGiu);
        Assert.Equal(tuChoi, ly is not null);
        if (ly is not null) { Assert.Contains(nghiVan.ToString(), ly); Assert.Contains(hubGiu.ToString(), ly); }   // nói rõ HAI con số
    }

    [Fact]
    public void KeHoachChot_ChiIdCoKetLuanKhongCon_DuocDuaVaoDanhSachMat_MoiSpKhacKhongBaoGioCoTrongDo()
    {
        var nv = new[]
        {
            Nv(2) with { KetLuan = "khong-con", SoLanKhongCon = 2 },
            Nv(3) with { KetLuan = "con" },
            Nv(9) with { KetLuan = "khong-con", SoLanKhongCon = 2 },
            Nv(5),                                                       // chưa kết luận (không xảy ra ở pha chốt — nhưng nếu có thì KHÔNG được đánh mất)
        };
        var kh = DocDanSp.LapKeHoachChot(nv, soLiveDaThay: 500, soSpHubGiu: 510, soLiveHub: 505);
        Assert.Equal(new long[] { 2, 9 }, kh.IdMat.ToArray());
        Assert.Null(kh.LyDoKhongChot);
    }

    [Fact]
    public void KeHoachChot_KhongCoNghiVan_DanhSachMatRong_VanChotDuoc()
    {
        var kh = DocDanSp.LapKeHoachChot(Array.Empty<NghiVanSp>(), soLiveDaThay: 100, soSpHubGiu: 100, soLiveHub: 100);
        Assert.Empty(kh.IdMat);
        Assert.Null(kh.LyDoKhongChot);
    }

    [Fact]
    public void KeHoachChot_TuChoiKhiSoLiveGiuQuaThap_LuatS3Cu_VaKhiQuaNhieuNghiVan()
    {
        // Hub giữ 20 live; đã thấy 8 + 12 nghi vấn 'không còn' ⇒ giữ 8 < 50% × 20 = 10 ⇒ từ chối (S3).
        var nv = Enumerable.Range(1, 12).Select(i => Nv(i) with { KetLuan = "khong-con", SoLanKhongCon = 2 }).ToList();
        var kh = DocDanSp.LapKeHoachChot(nv, soLiveDaThay: 8, soSpHubGiu: 20, soLiveHub: 20);
        Assert.NotNull(kh.LyDoKhongChot);
        Assert.Contains("20", kh.LyDoKhongChot);
        // cùng nghi vấn nhưng đã thấy 10 ⇒ giữ 10 = 50% ⇒ được.
        Assert.Null(DocDanSp.LapKeHoachChot(nv, soLiveDaThay: 10, soSpHubGiu: 22, soLiveHub: 20).LyDoKhongChot);

        // Hub giữ 1 live, lượt đọc không thấy gì, nghi vấn nó 'không còn' ⇒ giữ 0 khi Hub ≥ 1 ⇒ từ chối.
        kh = DocDanSp.LapKeHoachChot(new[] { Nv(1) with { KetLuan = "khong-con", SoLanKhongCon = 2 } }, soLiveDaThay: 0, soSpHubGiu: 1, soLiveHub: 1);
        Assert.NotNull(kh.LyDoKhongChot);

        // Hub không cho biết số live ⇒ không đối chiếu được ⇒ từ chối (luật S3: không biết thì không chốt).
        Assert.NotNull(DocDanSp.LapKeHoachChot(Array.Empty<NghiVanSp>(), soLiveDaThay: 100, soSpHubGiu: 100, soLiveHub: null).LyDoKhongChot);

        // Quá nhiều nghi vấn (200 / 1000 Hub giữ) ⇒ từ chối dù đã kết luận hết.
        var nv2 = Enumerable.Range(1, 200).Select(i => Nv(i) with { KetLuan = "con" }).ToList();
        Assert.NotNull(DocDanSp.LapKeHoachChot(nv2, soLiveDaThay: 800, soSpHubGiu: 1000, soLiveHub: 1000).LyDoKhongChot);

        // Bình thường: 3 nghi vấn đã 'còn' ⇒ chốt được; SP live 'còn' tính vào số live giữ, SP nháp 'còn' thì không.
        Assert.Null(DocDanSp.LapKeHoachChot(nv2.Take(3).ToList(), soLiveDaThay: 997, soSpHubGiu: 1000, soLiveHub: 1000).LyDoKhongChot);
        var nhap = Enumerable.Range(1, 12).Select(i => new NghiVanSp(i, true, 0, 0, null, "con")).ToList();
        Assert.NotNull(DocDanSp.LapKeHoachChot(nhap, soLiveDaThay: 0, soSpHubGiu: 20, soLiveHub: 20).LyDoKhongChot);   // 12 nháp 'còn' không cứu được số live
    }

    // ═════════════════════════ B4: một lần kiểm = hai câu hỏi is_draft ═════════════════════════

    private static KetQuaKiemSp Kq(bool? ton, int? code) => new(true, null, null, ton, code);

    [Theory]
    [InlineData(true, 0, null, null, true)]            // câu đầu ra "còn" ⇒ còn (khỏi hỏi câu hai)
    [InlineData(false, 4, true, 0, true)]               // câu đầu không, câu hai còn ⇒ còn (thà giữ)
    [InlineData(null, null, true, 0, true)]
    [InlineData(false, 4, false, 4, false)]             // cả hai cùng mã 4 ⇒ KHÔNG còn
    [InlineData(false, 4, false, 5, null)]              // hai mã KHÁC nhau ⇒ không biết
    [InlineData(false, 4, null, null, null)]            // câu hai không biết ⇒ không biết
    [InlineData(null, null, null, null, null)]
    [InlineData(false, 0, false, 0, null)]              // code 0 không thể là "không tồn tại"
    [InlineData(false, 429, false, 429, null)]          // mã thuộc nhóm chặn / giới hạn ⇒ không biết
    [InlineData(false, 403, false, 403, null)]
    [InlineData(false, 418, false, 418, null)]
    [InlineData(false, 401, false, 401, null)]
    [InlineData(false, 90309999, false, 90309999, null)]
    [InlineData(false, null, false, null, null)]        // thiếu mã ⇒ không biết
    public void KetLuanMotLanKiem_MaTran(bool? ton1, int? code1, bool? ton2, int? code2, bool? mong)
    {
        var b = ton2 is null && code2 is null && ton1 == true ? null : Kq(ton2, code2);
        Assert.Equal(mong, DocDanSp.KetLuanMotLanKiem(Kq(ton1, code1), b));
    }

    [Fact]
    public void KetLuanMotLanKiem_ChiMotCauHoiMaChuaRaCon_KhongBaoGioLaKhongCon()
    {
        Assert.Null(DocDanSp.KetLuanMotLanKiem(Kq(false, 4), null));
        Assert.True(DocDanSp.KetLuanMotLanKiem(Kq(true, 0), null));
    }

    // ═════════════════════════ B3: kiểm ĐỦ danh sách ═════════════════════════

    private static TienDoDocDan DenTrangCuoiLive(long total, int soDaThay, int lanDoc, out string? loi, out bool docLai)
    {
        var t = Moi() with { Cursor = "c9999", TotalLive = total, LanDoc = lanDoc };
        return DocDanSp.ApDungTrang(t, Trang(10, null, total: total), laTrangDauCuaDanhSach: false, () => soDaThay, out loi, out docLai);
    }

    [Theory]
    [InlineData(1000, 995, false)]     // thiếu 5 = max(5, 0,5% × 1000 = 5) ⇒ đúng ngưỡng, ĐỦ
    [InlineData(1000, 994, true)]      // thiếu 6 > 5 ⇒ thiếu
    [InlineData(5000, 4975, false)]    // thiếu 25 = 0,5% × 5000
    [InlineData(5000, 4974, true)]
    [InlineData(100, 95, false)]
    [InlineData(100, 94, true)]
    [InlineData(100, 100, false)]
    [InlineData(100, 140, false)]      // thấy NHIỀU hơn total (SP mới đăng giữa lượt) — không phải thiếu
    [InlineData(0, 0, false)]
    public void KiemDu_NguongMax5Va05PhanTramTotal(long total, int daThay, bool thieu)
    {
        var t = DenTrangCuoiLive(total, daThay, 1, out var loi, out var docLai);
        Assert.Null(loi);
        Assert.Equal(thieu, docLai);
        Assert.Equal(thieu ? DocDanSp.PhaLive : DocDanSp.PhaXacNhanLive, t.Pha);            // thiếu ⇒ ở lại live (đọc lại), đủ ⇒ sang pha XÁC NHẬN live (C1)
        if (thieu)
        {
            Assert.Equal((2, 1, 0), (t.LanDoc, t.Page, t.SoTrang));
            Assert.Null(t.Cursor);                                                             // đọc lại TỪ ĐẦU
        }
        else
        {
            Assert.Equal(1, t.LanDoc);
        }
    }

    [Fact]
    public void KiemDu_LanDocThuHaiVanThieu_LoiNoiHaiConSo_KhongDocLaiLanBa()
    {
        var t = DenTrangCuoiLive(1000, 900, lanDoc: 2, out var loi, out var docLai);
        Assert.False(docLai);
        Assert.NotNull(loi);
        Assert.Contains("900/1000", loi);
        Assert.Equal(2, DocDanSp.SoLanDocToiDaMoiDanhSach);
        Assert.Equal(2, t.LanDoc);                                                              // người gọi bỏ lượt — không tăng lần đọc lên ba
    }

    [Fact]
    public void KiemDu_TotalLaLonNhatCuaTrangDauVaTrangCuoi()
    {
        // total trang đầu 1000, trang cuối báo 1100 (SP mới đăng giữa lượt): ghi total LỚN NHẤT (1100).
        // Vòng sửa 3 (D4) ĐỔI bài này: trước đây "thấy 1000 ⇒ thiếu 100 so với 1100 ⇒ đọc lại"; nhưng 100 SP đó chính là phần danh sách DÀI THÊM trong lúc đọc (SP mới đăng ở đầu danh sách sau khi ta đã đọc qua — không thể thấy
        // trong lần đọc này), đọc lại cũng vậy ⇒ shop đăng SP đều đặn không bao giờ chốt (ca PbC_A). Nay phần tăng của total (trang cuối − trang đầu) được trừ khi so; thiếu THẬT (ngoài phần tăng) vẫn bị bắt.
        var t = Moi() with { Cursor = "c9999", TotalLive = 1000 };
        t = DocDanSp.ApDungTrang(t, Trang(10, null, total: 1100), false, () => 1000, out var loi, out var docLai);
        Assert.Null(loi);
        Assert.False(docLai);                                                                   // thấy 1000, total tăng 1000 → 1100: thiếu 100 − tăng 100 = 0 ⇒ ĐỦ
        Assert.Equal(1100, t.TotalLive);                                                        // ghi total LỚN NHẤT
        t = Moi() with { Cursor = "c9999", TotalLive = 1000 };
        t = DocDanSp.ApDungTrang(t, Trang(10, null, total: 1100), false, () => 900, out loi, out docLai);
        Assert.True(docLai);                                                                    // thấy 900: thiếu 200 − tăng 100 = 100 > ngưỡng ⇒ vẫn thiếu thật ⇒ đọc lại
        Assert.Equal(1100, t.TotalLive);
        t = Moi() with { Cursor = "c9999", TotalLive = 1000 };
        t = DocDanSp.ApDungTrang(t, Trang(10, null, total: 1100), false, () => 995, out loi, out docLai);
        Assert.False(docLai);                                                                   // thấy 995: thiếu 105 − 100 = 5 ≤ max(5, 0,5% × 1100) ⇒ đủ
        // ngược lại: trang cuối báo ít hơn (SP bị xoá giữa lượt) — vẫn lấy lớn nhất (1000) nên thiếu nếu chỉ thấy 900.
        t = Moi() with { Cursor = "c9999", TotalLive = 1000 };
        t = DocDanSp.ApDungTrang(t, Trang(10, null, total: 900), false, () => 900, out loi, out docLai);
        Assert.True(docLai);
        Assert.Equal(1000, t.TotalLive);
    }

    [Fact]
    public void KiemDu_TotalKhongBiet_KhongKiem_VaTrangDauMoiThayTotalHanTrangDauDanhSachTruoc()
    {
        var t = Moi() with { Cursor = "c9999", TotalLive = null };
        t = DocDanSp.ApDungTrang(t, Trang(10, null, total: null), false, () => 0, out var loi, out var docLai);
        Assert.Null(loi);
        Assert.False(docLai);
        Assert.Equal(DocDanSp.PhaXacNhanLive, t.Pha);

        // trang đầu của danh sách MỚI (draft) ghi total của nó, không giữ total của live.
        var d = Moi() with { Pha = DocDanSp.PhaDraft, TotalLive = 5000, TotalDraft = null };
        d = DocDanSp.ApDungTrang(d, Trang(20, "2", total: 45, size: 20), true, () => 0, out loi, out docLai);
        Assert.Equal(45, d.TotalDraft);
        Assert.Equal(5000, d.TotalLive);
    }

    [Fact]
    public void KiemDu_DocLaiGiuNguyenTotalLonNhat_VaTrangDauLanHaiKhongLamTotalGiam()
    {
        var t = DenTrangCuoiLive(1000, 900, 1, out _, out var docLai);
        Assert.True(docLai);
        // lần đọc 2, trang đầu báo total NHỎ hơn (SP bị xoá bớt): giữ lớn nhất.
        t = DocDanSp.ApDungTrang(t, Trang(48, "c48", total: 950), laTrangDauCuaDanhSach: true, () => 0, out _, out _);
        Assert.Equal(1000, t.TotalLive);
        Assert.Equal(2, t.LanDoc);
    }

    [Fact]
    public void KiemDu_DraftHetDanhSach_ThieuThiDocLaiDraft_DuThiSangDoiChieuVaLanDocVeMot()
    {
        var t = Moi() with { Pha = DocDanSp.PhaDraft, Page = 3, TotalDraft = 200 };
        var thieu = DocDanSp.ApDungTrang(t, Trang(5, null, total: 200), false, () => 150, out var loi, out var docLai);
        Assert.Null(loi);
        Assert.True(docLai);
        Assert.Equal((DocDanSp.PhaDraft, 1, 2), (thieu.Pha, thieu.Page, thieu.LanDoc));
        var du = DocDanSp.ApDungTrang(t with { LanDoc = 2 }, Trang(5, null, total: 200), false, () => 199, out loi, out docLai);
        Assert.False(docLai);
        Assert.Equal((DocDanSp.PhaXacNhanDraft, 2), (du.Pha, du.LanDoc));                       // đủ ⇒ pha xác nhận draft; LanDoc giữ 2 để xác nhận biết đã đọc lại một lần
    }

    // ═════════════════════════ C1: pha XÁC NHẬN trang 1 ═════════════════════════

    private static TienDoDocDan XacNhanLive(long total, int lanDoc = 1) => Moi() with { Pha = DocDanSp.PhaXacNhanLive, TotalLive = total, LanDoc = lanDoc };

    [Fact]
    public void XacNhan_TotalTrang1LonHonHanSoDaThay_Thieu_DocLaiDanhSachTuDauGiuTotalLonNhat()
    {
        // Lần đọc đầu thấy 25/25 (trang 1 cụt, total khớp). Trang 1 đọc lại báo total 200 và có 48 SP (23 chưa từng thấy) ⇒ thấy 48/200 ⇒ thiếu.
        var t = DocDanSp.ApDungTrang(XacNhanLive(25), Trang(48, "c48", total: 200), true, () => 48, () => 23, out var loi, out var docLai);
        Assert.Null(loi);
        Assert.True(docLai);
        Assert.Equal((DocDanSp.PhaLive, 2, 1), (t.Pha, t.LanDoc, t.Page));
        Assert.Null(t.Cursor);                                                                  // đọc lại TỪ ĐẦU
        Assert.Equal(200, t.TotalLive);                                                         // total = lớn nhất của các lần đọc
    }

    [Fact]
    public void XacNhan_TotalKhopVaKhongCoIdMoiVuotNguong_Dat_SangDraftVoiLanDocVeMot()
    {
        var t = DocDanSp.ApDungTrang(XacNhanLive(100), Trang(48, "c48", total: 100), true, () => 100, () => 0, out var loi, out var docLai);
        Assert.Null(loi);
        Assert.False(docLai);
        Assert.Equal((DocDanSp.PhaDraft, 1, 1, 0), (t.Pha, t.LanDoc, t.Page, t.Size));          // danh sách kế: draft từ trang 1, cỡ chưa biết
        Assert.Null(t.Cursor);
        Assert.Equal(100, t.TotalLive);
        // trang 1 còn con trỏ kế (danh sách dài) không làm xác nhận đọc tiếp: xác nhận CHỈ trang 1.
        Assert.Equal(DocDanSp.PhaDraft, t.Pha);
    }

    /// <summary>"Trang 1 lần sau có id chưa thấy": quá ngưỡng max(5, 0,5% total) ⇒ coi như thiếu dù total vẫn khớp số đã thấy (cụt hai lần liên tiếp theo cách khác nhau).</summary>
    [Theory]
    [InlineData(1000, 5, false)]      // ngưỡng = max(5, 5) = 5 ⇒ đúng ngưỡng: ĐỦ
    [InlineData(1000, 6, true)]       // 6 id chưa từng thấy > 5 ⇒ thiếu
    [InlineData(100, 5, false)]
    [InlineData(100, 6, true)]
    [InlineData(5000, 25, false)]     // 0,5% × 5000 = 25
    [InlineData(5000, 26, true)]
    [InlineData(100, 0, false)]
    public void XacNhan_IdChuaTungThayTrenTrang1_QuaMax5Va05PhanTram_CoiLaThieuDuTotalKhop(long total, int idMoi, bool thieu)
    {
        var t = DocDanSp.ApDungTrang(XacNhanLive(total), Trang(48, "c48", total: total), true, () => (int)total, () => idMoi, out var loi, out var docLai);   // đã thấy = total ⇒ nhánh "total − thấy" không kích hoạt
        Assert.Null(loi);
        Assert.Equal(thieu, docLai);
        Assert.Equal(thieu ? DocDanSp.PhaLive : DocDanSp.PhaDraft, t.Pha);
    }

    [Fact]
    public void XacNhan_LanDocThuHaiVanThieu_LoiNoiRoTrang1_KhongDocLaiLanBa_Draft_Va_ChuyenPhaDoiChieu()
    {
        var t = DocDanSp.ApDungTrang(XacNhanLive(300, lanDoc: 2), Trang(48, "c48", total: 400), true, () => 348, () => 48, out var loi, out var docLai);
        Assert.False(docLai);
        Assert.NotNull(loi);
        Assert.Contains("trang 1 đọc lại", loi);
        Assert.Contains("348/400", loi);
        Assert.Equal(DocDanSp.PhaXacNhanLive, t.Pha);                                           // người gọi bỏ lượt — không chuyển pha

        // draft: đạt ⇒ đối chiếu, và dùng TotalDraft (không đụng TotalLive)
        var d = Moi() with { Pha = DocDanSp.PhaXacNhanDraft, TotalLive = 5000, TotalDraft = 30 };
        d = DocDanSp.ApDungTrang(d, Trang(30, null, total: 30, size: 20), true, () => 30, () => 0, out loi, out docLai);
        Assert.Null(loi);
        Assert.Equal((DocDanSp.PhaDoiChieu, 1, 5000L, 30L), (d.Pha, d.LanDoc, d.TotalLive ?? 0, d.TotalDraft ?? 0));
    }

    /// <summary>
    /// Vòng sửa 3, D5 (thay bài cũ <c>XacNhan_TotalKhongBiet_KhongKiem_Dat…</c> khẳng định "total không biết ⇒ không kiểm ⇒ ĐẠT" — chính kẽ hở mà D5 đóng): khi total KHÔNG biết, pha xác nhận vẫn so số id lạ với
    /// <see cref="DocDanSp.NguongThieu"/>(số đã thấy); và nếu cả lần đọc lẫn lần xác nhận đều không có total thì KHÔNG chốt.
    /// </summary>
    [Fact]
    public void XacNhan_D5_TotalKhongBiet_VanSoIdLa_CaHaiLanKhongCoTotalThiKhongChot()
    {
        var khongTotal = XacNhanLive(0) with { TotalLive = null };

        // (a) không total ở cả hai lần, trang 1 không có id lạ ⇒ không có gì đối chiếu ⇒ LỖI, KHÔNG chuyển pha (người gọi bỏ lượt).
        var t = DocDanSp.ApDungTrang(khongTotal, Trang(10, null, total: null), true, () => 10, () => 0, out var loi, out var docLai);
        Assert.NotNull(loi);
        Assert.Contains("không báo total", loi);
        Assert.Contains("KHÔNG chốt", loi);
        Assert.False(docLai);
        Assert.Equal(DocDanSp.PhaXacNhanLive, t.Pha);

        // (b) không total NHƯNG trang 1 có id lạ vượt ngưỡng max(5, 0,5% × số đã thấy): coi là thiếu ⇒ ĐỌC LẠI danh sách (lần đọc 1); đúng ngưỡng thì không phải thiếu (vẫn lỗi vì không có total).
        t = DocDanSp.ApDungTrang(khongTotal, Trang(10, null, total: null), true, () => 100, () => 6, out loi, out docLai);
        Assert.Null(loi);
        Assert.True(docLai);
        Assert.Equal((DocDanSp.PhaLive, 2), (t.Pha, t.LanDoc));
        DocDanSp.ApDungTrang(khongTotal, Trang(10, null, total: null), true, () => 100, () => 5, out loi, out docLai);
        Assert.False(docLai);
        Assert.Contains("không báo total", loi);

        // (c) ngưỡng theo SỐ ĐÃ THẤY: 2.000 SP đã thấy ⇒ 0,5% = 10 ⇒ 10 id lạ chưa thiếu, 11 thì thiếu.
        DocDanSp.ApDungTrang(khongTotal, Trang(10, null, total: null), true, () => 2000, () => 10, out loi, out docLai);
        Assert.False(docLai);
        DocDanSp.ApDungTrang(khongTotal, Trang(10, null, total: null), true, () => 2000, () => 11, out loi, out docLai);
        Assert.True(docLai);

        // (d) lần đọc thứ hai (LanDoc = 2) vẫn thiếu mà không có total ⇒ lỗi nói rõ số id lạ, không đọc lần ba.
        t = DocDanSp.ApDungTrang(XacNhanLive(0, lanDoc: 2) with { TotalLive = null }, Trang(10, null, total: null), true, () => 100, () => 6, out loi, out docLai);
        Assert.False(docLai);
        Assert.Contains("trang 1 đọc lại", loi);
        Assert.Contains("?", loi);   // total không biết hiện là "?" chứ không phải 0

        // (e) lần ĐỌC có total, lần xác nhận không có ⇒ dùng total của lần đọc (đạt như thường).
        t = DocDanSp.ApDungTrang(XacNhanLive(100), Trang(10, null, total: null), true, () => 100, () => 0, out loi, out docLai);
        Assert.Null(loi);
        Assert.False(docLai);
        Assert.Equal(DocDanSp.PhaDraft, t.Pha);

        // (f) lần đọc thường (không xác nhận) không total: vẫn chưa kiểm (chờ xác nhận) — không lỗi.
        t = DocDanSp.ApDungTrang(Moi(), Trang(10, null, total: null), true, () => 10, () => 0, out loi, out docLai);
        Assert.Null(loi);
        Assert.Equal(DocDanSp.PhaXacNhanLive, t.Pha);

        // dòng không đọc được cộng dồn vẫn dừng lượt ở pha xác nhận
        DocDanSp.ApDungTrang(XacNhanLive(100) with { TongDong = 100, TongKhongDoc = 5 }, Trang(44, null, total: 100, khongDoc: 4, soDong: 48), true, () => 100, () => 0, out loi, out _);
        Assert.NotNull(loi);
    }

    /// <summary>
    /// Vòng sửa 3, D4: SP đăng SAU lúc lượt đọc bắt đầu (trừ biên an toàn) KHÔNG tính là "id lạ" ở pha xác nhận. SP không biết createdAt, hoặc đăng TRƯỚC (bat_dau − biên) thì vẫn tính.
    /// </summary>
    [Fact]
    public void D4_SpMoiDangSauLucBatDau_KhongTinhVaoIdLa_SpCuHoacKhongBietCreatedAtVanTinh()
    {
        var batDau = T0;
        SanPhamAnhChup Sp(long id, DateTimeOffset? tao) => new(id, "x", "s", "live", 1, 1, 1, null, null, tao, null);
        var biên = DocDanSp.BienAnToanSpMoiDang;
        var items = new[]
        {
            Sp(1, null),                                                                        // không biết createdAt ⇒ coi là cũ ⇒ tính
            Sp(2, new DateTimeOffset(batDau.AddDays(-30))),                                     // cũ ⇒ tính
            Sp(3, new DateTimeOffset(batDau - biên - TimeSpan.FromSeconds(1))),                 // ngay TRƯỚC biên ⇒ tính
            Sp(4, new DateTimeOffset(batDau - biên)),                                           // đúng biên ⇒ coi là mới (≥)
            Sp(5, new DateTimeOffset(batDau.AddHours(5))),                                      // đăng sau lúc bắt đầu ⇒ KHÔNG tính
            Sp(6, new DateTimeOffset(batDau.AddHours(5))),                                      // (và đã thấy từ trước nếu có trong daThay — dưới)
            Sp(7, new DateTimeOffset(batDau.AddDays(-30))),                                     // cũ nhưng ĐÃ THẤY ⇒ không tính
        };
        var daThay = new HashSet<long> { 7 };
        Assert.True(DocDanSp.LaSpMoiDang(items[4], batDau));
        Assert.True(DocDanSp.LaSpMoiDang(items[3], batDau));
        Assert.False(DocDanSp.LaSpMoiDang(items[2], batDau));
        Assert.False(DocDanSp.LaSpMoiDang(items[0], batDau));
        Assert.Equal(3, DocDanSp.DemSpLaKhongPhaiMoiDang(items, daThay.Contains, batDau));      // chỉ 1, 2, 3

        // Áp vào luật: 60 SP mới đăng trên trang 1 không làm xác nhận thiếu; 60 SP cũ chưa thấy thì có.
        var moi60 = Enumerable.Range(1, 60).Select(i => Sp(1000 + i, new DateTimeOffset(batDau.AddHours(1)))).ToList();
        var cu60 = Enumerable.Range(1, 60).Select(i => Sp(2000 + i, new DateTimeOffset(batDau.AddDays(-9)))).ToList();
        var t = XacNhanLive(300);
        DocDanSp.ApDungTrang(t, Trang(48, "c48", total: 300), true, () => 300, () => DocDanSp.DemSpLaKhongPhaiMoiDang(moi60, _ => false, batDau), out var loi, out var docLai);
        Assert.False(docLai);
        Assert.Null(loi);
        DocDanSp.ApDungTrang(t, Trang(48, "c48", total: 300), true, () => 300, () => DocDanSp.DemSpLaKhongPhaiMoiDang(cu60, _ => false, batDau), out loi, out docLai);
        Assert.True(docLai);
    }

    /// <summary>Vòng sửa 3, D4: câu lỗi khi vẫn thiếu sau hai lần KHÔNG khẳng định "Shopee cắt cụt" — chỉ nói chưa rõ nguyên nhân.</summary>
    [Fact]
    public void D4_CauLoiKhiThieu_KhongDoChoShopeeCatCut()
    {
        DocDanSp.ApDungTrang(XacNhanLive(300, lanDoc: 2), Trang(48, "c48", total: 400), true, () => 348, () => 48, out var loi, out _);
        Assert.NotNull(loi);
        Assert.DoesNotContain("Shopee cắt cụt / xáo danh sách; BỎ", loi);
        Assert.Contains("chưa rõ nguyên nhân", loi);
        var cuoi = Moi() with { LanDoc = 2, TotalLive = 100 };
        DocDanSp.ApDungTrang(cuoi, Trang(10, null, total: 100), false, () => 50, null, out loi, out _);   // trang CUỐI của lần đọc thứ hai vẫn thiếu
        Assert.NotNull(loi);
        Assert.Contains("hoặc shop thêm / xoá SP liên tục", loi);
    }

    /// <summary>Vòng sửa 3, D7: pha xác nhận gặp "0 dòng mà total &gt; 0" là lỗi TẠM (người gọi thử lại); ở lần đọc thường vẫn là lỗi nặng như cũ.</summary>
    [Fact]
    public void D7_XacNhanTrangRongMaTotalLonHonKhong_LaLoiTam_LanDocThuongVanLaLoiNang()
    {
        var rong = new KetQuaTrangSp(true, null, null, [], null, 120, 48, 0, 0, 0, "{}");
        DocDanSp.ApDungTrang(XacNhanLive(120), rong, true, () => 120, () => 0, out var loi, out var docLai, out var loiTam);
        Assert.NotNull(loi);
        Assert.True(loiTam);
        Assert.False(docLai);

        DocDanSp.ApDungTrang(Moi(), rong, true, () => 0, () => 0, out loi, out docLai, out loiTam);
        Assert.NotNull(loi);
        Assert.False(loiTam);                                                                    // lần đọc thường: nghi đọc hỏng ⇒ bỏ lượt

        // total = 0 mà 0 dòng: danh sách rỗng THẬT, không phải lỗi.
        var rongThat = new KetQuaTrangSp(true, null, null, [], null, 0, 48, 0, 0, 0, "{}");
        DocDanSp.ApDungTrang(XacNhanLive(0), rongThat, true, () => 0, () => 0, out loi, out _, out loiTam);
        Assert.Null(loi);
        Assert.False(loiTam);
    }

    // ═════════════════════════ B5: hạn theo tiến triển ═════════════════════════

    [Fact]
    public void LuotQuaHan_KhongCoHan21Ngay_BaySongKhongTienTrienHoacSauMuoiNgayTong()
    {
        var t = Moi();
        Assert.Null(DocDanSp.LuotQuaHan(t, T0.AddDays(21)));                                   // 21 ngày KHÔNG còn là hạn
        Assert.Null(DocDanSp.LuotQuaHan(t, T0.AddDays(59)));
        Assert.Null(DocDanSp.LuotQuaHan(t, T0.AddDays(60)));                                   // đúng 60 ngày chưa quá
        Assert.Equal(DocDanSp.LyDoQuaHan.TongQuaHan, DocDanSp.LuotQuaHan(t, T0.AddDays(60).AddSeconds(1)));

        var ktt = t with { KhongTienTrienTuUtc = T0.AddDays(10) };
        Assert.Null(DocDanSp.LuotQuaHan(ktt, T0.AddDays(17)));                                 // đúng 7 ngày chưa quá
        Assert.Equal(DocDanSp.LyDoQuaHan.KhongTienTrienQuaHan, DocDanSp.LuotQuaHan(ktt, T0.AddDays(17).AddSeconds(1)));
        Assert.Null(DocDanSp.LuotQuaHan(t with { KhongTienTrienTuUtc = T0.AddDays(10) }, T0.AddDays(5)));   // mốc ở TƯƠNG LAI (đồng hồ lùi) không phải quá hạn

        // tổng quá hạn thắng
        Assert.Equal(DocDanSp.LyDoQuaHan.TongQuaHan, DocDanSp.LuotQuaHan(ktt, T0.AddDays(70)));
        Assert.Equal(7, DocDanSp.HanKhongTienTrienNgay);
        Assert.Equal(60, DocDanSp.HanTongLuotDocDanNgay);
    }

    /// <summary>C4: hạn tổng 60 ngày CHỈ áp cho pha ĐỌC (live / draft / xác nhận); pha đối chiếu / chốt tính tới 120 ngày; 7 ngày không tiến triển áp mọi pha.</summary>
    [Theory]
    [InlineData("live", 61, true)]
    [InlineData("draft", 61, true)]
    [InlineData("xn-live", 61, true)]
    [InlineData("xn-draft", 61, true)]
    [InlineData("doi-chieu", 61, false)]
    [InlineData("doi-chieu", 119, false)]
    [InlineData("doi-chieu", 121, true)]
    [InlineData("chot", 100, false)]
    [InlineData("chot", 121, true)]
    public void LuotQuaHan_TongNgayTheoPha_DocSauMuoi_DoiChieuVaChotMotTramHaiMuoi(string pha, int ngay, bool quaHan)
    {
        var t = Moi() with { Pha = pha };
        var lyDo = DocDanSp.LuotQuaHan(t, T0.AddDays(ngay));
        Assert.Equal(quaHan, lyDo is not null);
        if (quaHan) { Assert.Equal(DocDanSp.LyDoQuaHan.TongQuaHan, lyDo); }
        Assert.Equal(pha is "doi-chieu" or "chot" ? 120 : 60, DocDanSp.HanTongNgay(pha));
        // 7 ngày liền không tiến triển bỏ lượt ở MỌI pha, kể cả đối chiếu.
        Assert.Equal(DocDanSp.LyDoQuaHan.KhongTienTrienQuaHan, DocDanSp.LuotQuaHan(t with { KhongTienTrienTuUtc = T0.AddDays(2) }, T0.AddDays(9).AddSeconds(1)));
    }

    // ═════════════════════════ phanh (B5) ═════════════════════════

    [Fact]
    public void Phanh_429_VeMotTrang_MotLanChiHaK_HaiVongLienTiepChan24Gio_QuaTranCauHinhKhongBaoGioCaoHon()
    {
        Assert.Equal(3, DocDanSp.TrangHieuLuc(null, 3));
        Assert.Equal(5, DocDanSp.TrangHieuLuc(null, 5));
        Assert.Equal(1, DocDanSp.TrangHieuLuc(new PhanhSp(1, 0, 0, null, null), 3));
        Assert.Equal(3, DocDanSp.TrangHieuLuc(new PhanhSp(5, 0, 0, null, null), 3));      // phanh nhớ 5 mà cấu hình hạ xuống 3 ⇒ 3

        var p1 = DocDanSp.Sau429(new PhanhSp(3, 2, 0, null, null), T0);
        Assert.Equal(1, p1.TrangMoiLuot);
        Assert.Equal(0, p1.VongSach);
        Assert.Equal(1, p1.Vong429LienTiep);
        Assert.Null(p1.ChanToiUtc);                                                        // MỘT vòng 429 chưa chặn

        var p2 = DocDanSp.Sau429(p1, T0.AddHours(3));
        Assert.Equal(2, p2.Vong429LienTiep);
        Assert.Equal(T0.AddHours(3) + TimeSpan.FromHours(24), p2.ChanToiUtc);
        Assert.True(DocDanSp.DangBiChan(p2, T0.AddHours(10)));
        Assert.False(DocDanSp.DangBiChan(p2, T0.AddHours(28)));
        Assert.False(DocDanSp.DangBiChan(null, T0));
    }

    [Fact]
    public void Phanh_403HoacCaptchaHoacChanBot_MotLanLaChan24Gio()
    {
        var p = DocDanSp.SauChan(new PhanhSp(3, 1, 0, null, null), T0, "403");
        Assert.Equal(T0.AddHours(24), p.ChanToiUtc);
        Assert.Equal(1, p.TrangMoiLuot);
        Assert.Equal("403", p.LyDo);
    }

    [Fact]
    public void Phanh_BaVongSachLienTangMotTrang_ToiTranCauHinh_VaVong429VeKhong()
    {
        var p = new PhanhSp(1, 0, 1, null, null);
        p = DocDanSp.SauVongSach(p, 3, T0);
        Assert.Equal((1, 1, 0), (p.TrangMoiLuot, p.VongSach, p.Vong429LienTiep));
        p = DocDanSp.SauVongSach(p, 3, T0);
        p = DocDanSp.SauVongSach(p, 3, T0);                                                // vòng sạch thứ 3
        Assert.Equal((2, 0), (p.TrangMoiLuot, p.VongSach));
        for (var i = 0; i < 3; i++) { p = DocDanSp.SauVongSach(p, 3, T0); }
        Assert.Equal(3, p.TrangMoiLuot);
        for (var i = 0; i < 9; i++) { p = DocDanSp.SauVongSach(p, 3, T0); }
        Assert.Equal(3, p.TrangMoiLuot);                                                   // không vượt trần cấu hình
    }

    [Fact]
    public void Phanh_SauVongSach_XoaMocChanDaQuaNhungGiuMocChanConHieuLuc()
    {
        var het = DocDanSp.SauVongSach(new PhanhSp(1, 0, 0, T0.AddHours(-1), "429"), 3, T0);
        Assert.Null(het.ChanToiUtc);
        var con = DocDanSp.SauVongSach(new PhanhSp(1, 0, 0, T0.AddHours(5), "429"), 3, T0);
        Assert.Equal(T0.AddHours(5), con.ChanToiUtc);
    }

    // ═════════════════════════ lịch: tick + chặn + lượt dở ═════════════════════════

    [Fact]
    public void QuyetDinh_ChuaTick_KhongChay_KeCaYeuCau_VaKhongBoYeuCau()
    {
        var q = LichDongBoSp.QuyetDinh(true, false, coYeuCau: true, soLanThuYeuCau: 0, tuDongBat: true, null, null, T0, 14, spBat: false);
        Assert.False(q.Chay);
        Assert.Equal(LyDoDongBoSp.ChuaBat, q.LyDo);
        Assert.False(q.BoYeuCau);
    }

    [Fact]
    public void QuyetDinh_BiChan24Gio_KhongChay_KeCaYeuCauCuaNut()
    {
        var q = LichDongBoSp.QuyetDinh(true, false, coYeuCau: true, soLanThuYeuCau: 0, tuDongBat: true, null, null, T0, 14, spBat: true, dangBiChan: true);
        Assert.False(q.Chay);
        Assert.Equal(LyDoDongBoSp.DangBiChan, q.LyDo);
    }

    [Theory]
    [InlineData(true, false, true, false, true, LyDoDongBoSp.TiepLuotDo)]
    [InlineData(false, false, true, false, false, LyDoDongBoSp.ChuaBat)]
    [InlineData(true, true, true, false, false, LyDoDongBoSp.DangBiChan)]
    [InlineData(true, false, false, false, false, LyDoDongBoSp.HubChuaNoi)]
    [InlineData(true, false, true, true, false, LyDoDongBoSp.VongDaTat)]
    public void QuyetDinhTiepLuotDo_MaTran(bool spBat, bool biChan, bool hub, bool vongTat, bool chay, LyDoDongBoSp lyDo)
    {
        var q = LichDongBoSp.QuyetDinhTiepLuotDo(spBat, biChan, hub, vongTat);
        Assert.Equal(chay, q.Chay);
        Assert.Equal(lyDo, q.LyDo);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(5, 5)]
    [InlineData(9, 5)]
    [InlineData(-4, 1)]
    public void ChuanHoaTrangMoiLuot_Kep1Den5(int vao, int ra) => Assert.Equal(ra, LichDongBoSp.ChuanHoaTrangMoiLuot(vao));
}
