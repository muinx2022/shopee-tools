using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>VÒNG SỬA 2 (vòng cuối) của "đọc dần SP theo lượt check đơn"</b> — plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md, mục 8 — phần App (DB thật + Hub giả + Seller Centre giả): mỗi mục C1–C8 có bài đỏ khi gỡ phần sửa.
/// C1 xác nhận trang 1 ở lượt ghé sau · C2 tuổi thay giờ tuyệt đối (lệch đồng hồ ±10 phút) · C4 nhiều SP một cặp đối chứng + hạn đối chiếu 120 ngày · C5 cổng ngân sách pha kiểm theo nghỉ tối đa + cột trạng thái báo lý do ·
/// C6 log page_info trang cuối · C7 Hub cũ không có <c>skipped</c> · C8 biên <c>moc &gt;= asOf</c> / thoát sớm <c>hub-newer</c> phía App. (C3 và phần Hub của C2 / C8 ở <c>SellerShopDocDanVongSua2HttpTests</c>; C6 phía extension ở node test.)
/// </summary>
public class DocDanVongSua2Tests : IDisposable
{
    private const string Shop = "shop-a";

    private readonly GheKit _k = new();

    public void Dispose() => _k.Dispose();

    private ShopeeGia Sh => _k.Shopee;

    private void Seed(int soLive, int soDraft = 0, bool hubCoSan = false)
    {
        for (var i = 1; i <= soLive; i++) { Sh.Them(i); }
        for (var i = 1; i <= soDraft; i++) { Sh.Them(100_000 + i, "draft"); }
        _k.Shops(true, Shop);
        if (hubCoSan) { _k.Hub.ProductManChot(Sh.ShopId, Sh); _k.Dh.Tien(TimeSpan.FromHours(1)); }
    }

    private Task<int> ChayDenKhiXong(int toiDa = 80) => _k.ChayToiKhiXong(Shop, toiDa);

    /// <summary>Chạy từng lượt ghé (cách nhau 3 giờ) tới khi lượt đọc ở pha <paramref name="pha"/> (hoặc xong).</summary>
    private async Task ChayDenPha(string pha, int toiDa = 40)
    {
        for (var i = 0; i < toiDa && _k.TienDo(Shop)?.Pha != pha; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 500 + i), Shop);
            if (_k.TienDo(Shop) is null) { return; }
        }
    }

    // ═════════════════════════ C1 — xác nhận trang 1 ở lượt ghé SAU ═════════════════════════

    /// <summary>
    /// Ca seed 243 của phản biện: Shopee cắt cụt TRANG 1 (hết danh sách ngay ở trang 1, total KHỚP số cụt) và Hub chưa có SP nào nên không có nghi vấn nào cứu — trước sửa lượt chốt với 168/193 SP chưa từng lên Hub.
    /// Nay hết danh sách chưa được coi là đủ: lượt ghé SAU đọc lại trang 1 thấy total lớn hơn hẳn số đã thấy ⇒ đọc lại danh sách, chỉ chốt khi đã thấy đủ.
    /// </summary>
    [Fact]
    public async Task C1_TrangDauCutCun_TotalKhop_KhongChotNgay_LuotGheSauXacNhanThayThieu_DocLaiRoiChotKhiDuSp()
    {
        Seed(200);                                                                                         // Hub trống: không SP nào ở nghi vấn
        var soLanTrang1 = 0;
        Sh.CatDuoiLive = (laTrangDau, _) => laTrangDau && ++soLanTrang1 == 1 ? 25 : null;                  // CHỈ request trang 1 ĐẦU TIÊN bị cắt cụt (next null, total = 25)
        var soSpLucChot = -1;
        _k.Hub.TruocKhiChotCoHieuLuc = (shop, _, _) => soSpLucChot = _k.Hub.ConSong(shop).Count();

        var r1 = await _k.ChayGhe(_k.Vong(), Shop);
        Assert.Equal(1, r1.SoViec);                                                                        // trang 1 cụt = hết danh sách ⇒ sang pha xác nhận; KHÔNG xác nhận ngay trong lượt ghé này dù K = 3
        Assert.Equal(DocDanSp.PhaXacNhanLive, _k.TienDo(Shop)!.Pha);
        Assert.Equal(1, Sh.SoTrang);
        Assert.Empty(_k.Hub.Chot);

        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Equal(new ViecTrangSp("live", null, 1, 0), Sh.TrangDaHoi[1]);                               // request đầu của lượt ghé sau = TRANG 1 đọc lại (không con trỏ)
        Assert.True(_k.CoLog("XÁC NHẬN trang 1"));
        Assert.Equal(2, _k.TienDo(Shop)!.LanDoc);                                                          // thấy thiếu ⇒ đọc lại danh sách từ đầu (lần 2)
        Assert.Equal(DocDanSp.PhaLive, _k.TienDo(Shop)!.Pha);

        await ChayDenKhiXong();

        Assert.Single(_k.Hub.Chot);
        Assert.Equal(200, soSpLucChot);                                                                    // lúc chốt Hub đã có ĐỦ 200 SP (không còn SP nào chưa từng lên Hub)
        Assert.Equal(200, _k.HubConLai());
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.TienDo(Shop));
    }

    /// <summary>Mỗi danh sách hết là MỘT lượt ghé xác nhận riêng ở SAU: live → (lượt ghé sau) xn-live → draft → (lượt ghé sau) xn-draft → đối chiếu → chốt. Xác nhận KHÔNG chạy trong lượt ghé vừa đọc hết danh sách.</summary>
    [Fact]
    public async Task C1_MoiDanhSachHet_XacNhanTrang1_O_LuotGheSau_ThuTuRequestDung()
    {
        Seed(60, 30);                                                                                      // live 60 (2 trang 48 + 12), draft 30 (1 trang ngắn)
        _k.Sv.Settings.SetSpTrangMoiLuot(5);                                                               // K = 5 đủ rộng: nếu xác nhận chạy ngay trong lượt ghé thì request sẽ KHÁC

        await _k.ChayGhe(_k.Vong(), Shop);
        Assert.Equal(new[] { new ViecTrangSp("live", null, 1, 0), new ViecTrangSp("live", Sh.TrangDaHoi[1].Cursor, 1, 48) }, Sh.TrangDaHoi.ToArray());   // lượt ghé 1: hai trang live rồi DỪNG (không đọc lại trang 1 ngay)
        Assert.Equal(DocDanSp.PhaXacNhanLive, _k.TienDo(Shop)!.Pha);

        _k.Dh.Tien(TimeSpan.FromHours(3));
        var truoc = Sh.TrangDaHoi.Count;
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Equal(new[] { new ViecTrangSp("live", null, 1, 0), new ViecTrangSp("draft", null, 1, 0) }, Sh.TrangDaHoi.Skip(truoc).ToArray());      // lượt ghé 2: XÁC NHẬN live (trang 1) rồi bản nháp; hết nháp ⇒ dừng
        Assert.Equal(DocDanSp.PhaXacNhanDraft, _k.TienDo(Shop)!.Pha);

        _k.Dh.Tien(TimeSpan.FromHours(3));
        truoc = Sh.TrangDaHoi.Count;
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        Assert.Equal(new[] { new ViecTrangSp("draft", null, 1, 0) }, Sh.TrangDaHoi.Skip(truoc).ToArray());  // lượt ghé 3: XÁC NHẬN draft ⇒ đối chiếu (không nghi vấn) ⇒ chốt
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Single(_k.Hub.Chot);
    }

    /// <summary>Xác nhận thiếu lần hai (sau khi đã đọc lại danh sách một lần) ⇒ BỎ lượt, lỗi rõ, KHÔNG chốt — không đọc vô hạn.</summary>
    [Fact]
    public async Task C1_XacNhanThieuLanHai_BoLuot_GhiLoiRo_KhongChot()
    {
        Seed(200);
        var id = 10_000L;
        for (var i = 0; i < 40 && (i == 0 || _k.TienDo(Shop) is not null); i++)
        {
            if (_k.TienDo(Shop)?.Pha == DocDanSp.PhaXacNhanLive)
            {
                for (var j = 0; j < 60; j++) { Sh.Them(++id, "live", len_dau: true); }                     // 60 SP MỚI lên đầu danh sách trước mỗi lần xác nhận ⇒ trang 1 toàn SP chưa từng thấy
            }

            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 10 + i), Shop);
        }

        Assert.Null(_k.TienDo(Shop));                                                                      // bỏ lượt
        Assert.Contains("trang 1 đọc lại", _k.D(Shop).SpSyncLoi);
        Assert.Empty(_k.Hub.Chot);
        Assert.Null(_k.D(Shop).SpSyncAt);
        Assert.True(_k.D(Shop).SpSyncLanLoi >= 1);
        Assert.True(_k.CoLog("ĐỌC LẠI danh sách từ đầu"));                                                 // lần đầu thiếu thì đọc lại một lần rồi mới bỏ
    }

    /// <summary>Danh sách THẬT SỰ ngắn (không cụt): xác nhận đạt, không đọc lại danh sách, chốt bình thường — xác nhận không phải rào chắn làm treo shop nhỏ.</summary>
    [Fact]
    public async Task C1_DanhSachNganThat_XacNhanDat_KhongDocLai()
    {
        Seed(30, 0);
        await ChayDenKhiXong();
        Assert.Single(_k.Hub.Chot);
        Assert.Equal(30, _k.HubConLai());
        Assert.False(_k.CoLog("ĐỌC LẠI danh sách"));
        Assert.True(_k.CoLog("XÁC NHẬN danh sách SP đang bán ĐẠT"));
    }

    // ═════════════════════════ C2 — tuổi thay giờ tuyệt đối ═════════════════════════

    /// <summary>App gửi TUỔI = lúc gửi trừ lúc đọc theo đồng hồ CỦA APP: lệch đồng hồ app ±10 phút so với Hub không đổi tuổi; asOf Hub ghi = lúc lượt bắt đầu theo đồng hồ HUB.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(-10)]
    public async Task C2_AppGuiTuoi_LechDongHoKhongDoiTuoi_AsOfTheoDongHoHub(int lechPhut)
    {
        Seed(60);
        _k.LechDongHoApp = TimeSpan.FromMinutes(lechPhut);
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        var phan = new List<PhanDaySanPham>();
        var chot = new List<(YeuCauChotDocDan Yc, DateTime AppNow)>();
        var goc = _k.Sv.DaySanPhamLenHub!;
        _k.Sv.DaySanPhamLenHub = (s, p, ct) => { lock (phan) { phan.Add(p); } return goc(s, p, ct); };
        var gocChot = _k.Sv.ChotDocDanLenHub!;
        _k.Sv.ChotDocDanLenHub = (s, yc, ct) => { lock (chot) { chot.Add((yc, _k.Dh.Now + _k.LechDongHoApp)); } return gocChot(s, yc, ct); };

        await _k.ChayGhe(_k.Vong(), Shop);
        Assert.Equal(40_000L, Assert.Single(phan).TuoiQuanSatMs);                                          // hai trang live: từ lúc chọn việc đầu tới lúc gửi = 2 × 20 giây — KHÔNG phụ thuộc lệch đồng hồ
        var batDauApp = _k.TienDo(Shop)!.BatDauUtc;                                                        // theo đồng hồ app (đã lệch)

        await ChayDenKhiXong();

        var (yc, appNow) = Assert.Single(chot);
        Assert.Equal((long)(appNow - batDauApp).TotalMilliseconds, yc.TuoiBatDauMs);                       // tuổi của mốc bắt đầu lượt, theo đồng hồ app
        var ev = Assert.Single(_k.Hub.Chot);
        // Hub ghi last_sync_at = lúc lượt bắt đầu theo đồng hồ HUB (= đồng hồ app trừ độ lệch) CỘNG độ trễ mạng của lệnh chốt (vòng sửa 3, D2: Hub giả tính now() − tuổi theo lúc NHẬN, trễ 20–420 ms) — không còn bằng nhau tuyệt đối.
        var asOfMong = batDauApp - TimeSpan.FromMinutes(lechPhut);
        Assert.InRange((ev.AsOf - asOfMong).TotalMilliseconds, 0, 500);
        Assert.Equal(ev.AsOf, _k.Hub.LastSyncAt[Sh.ShopId]);
    }

    // ═════════════════════════ C4 — nhiều SP một cặp đối chứng + hạn đối chiếu ═════════════════════════

    /// <summary>Một lượt ghé (cách lượt trước 3 giờ): trả các câu hỏi kiểm của lượt ghé đó (item_id, is_draft) theo thứ tự + thời lượng lượt ghé theo đồng hồ giả.</summary>
    private async Task<((long Id, bool IsDraft)[] Kiem, TimeSpan ThoiLuong)> MotLuotKiem(int seed, TimeSpan? nganSach = null, Func<TimeSpan>? nghiRunner = null)
    {
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var truoc = Sh.KiemDaHoi.Count;
        var t0 = _k.Dh.Now;
        await _k.ChayGhe(_k.Vong(seed: seed), Shop, nganSach: nganSach, nghiRunner: nghiRunner);
        return (Sh.KiemDaHoi.Skip(truoc).ToArray(), _k.Dh.Now - t0);
    }

    [Theory]
    [InlineData(5, 8, 3)]    // K = 5: trần 8 request ⇒ đối chứng + 3 SP × 2 câu + đối chứng
    [InlineData(4, 8, 3)]
    [InlineData(3, 6, 2)]    // K = 3 (mặc định): 6 request ⇒ 2 SP
    [InlineData(2, 4, 1)]    // phanh sau 429: tối thiểu 4 request ⇒ 1 SP
    [InlineData(1, 4, 1)]
    public async Task C4_MotLuotGheKiem_KiemNhieuSpTrongCungMotCapDoiChung_TranRiengKhongQuaTam(int k, int soRequest, int soSp)
    {
        Seed(300, 0, hubCoSan: true);
        foreach (var id in new long[] { 7, 14, 21, 28, 35, 42, 49, 56 }) { Sh.Xoa(id); }                  // 8 SP xoá THẬT ⇒ mỗi SP hỏi cả hai is_draft
        _k.Sv.Settings.SetSpTrangMoiLuot(k);
        await ChayDenPha(DocDanSp.PhaDoiChieu);
        Assert.Equal(DocDanSp.PhaDoiChieu, _k.TienDo(Shop)!.Pha);

        var (lat, _) = await MotLuotKiem(77, nganSach: TimeSpan.FromSeconds(600));                         // ngân sách thời gian rộng: chỉ còn trần request giới hạn

        Assert.Equal(soRequest, lat.Length);
        Assert.Equal(lat[0], lat[^1]);                                                                     // cùng MỘT cặp đối chứng bao hết loạt
        var giua = lat[1..^1];
        Assert.Equal(soSp, giua.Select(x => x.Id).Distinct().Count());
        Assert.All(giua.GroupBy(x => x.Id), g => Assert.Equal(new[] { false, true }, g.Select(x => x.IsDraft).Order().ToArray()));   // mỗi SP xoá thật được hỏi CẢ HAI is_draft
        Assert.True(soRequest <= DocDanSp.TranViecKiemMotLuotGhe);
    }

    /// <summary>Hạn tổng 60 ngày CHỈ áp cho pha ĐỌC: lượt ở pha đối chiếu sống qua 60 ngày vẫn tiếp tục; quá 120 ngày thì bỏ với lỗi nói rõ.</summary>
    [Fact]
    public async Task C4_PhaDoiChieu_KhongBiHanSauMuoiNgay_QuaMotTramHaiMuoiNgayThiBo()
    {
        Seed(300, 0, hubCoSan: true);
        for (var i = 1; i <= 30; i++) { Sh.Xoa(i * 5); }
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        await ChayDenPha(DocDanSp.PhaDoiChieu);
        var batDau = _k.TienDo(Shop)!.BatDauUtc;

        _k.Dh.Tien(TimeSpan.FromDays(70));                                                                 // 70 ngày > hạn 60 của pha đọc
        await _k.ChayGhe(_k.Vong(seed: 7), Shop);
        var td = _k.TienDo(Shop);
        Assert.NotNull(td);                                                                                // KHÔNG bị bỏ
        Assert.Equal(batDau, td!.BatDauUtc);                                                               // vẫn là LƯỢT CŨ (không bắt đầu lại)

        _k.Dh.Now = batDau.AddDays(120).AddMinutes(1);                                                     // quá 120 ngày
        var trangTruoc = Sh.SoTrang + Sh.SoKiem;
        var r = await _k.ChayGhe(_k.Vong(seed: 8), Shop);
        Assert.False(r.Mo);
        Assert.Equal(trangTruoc, Sh.SoTrang + Sh.SoKiem);                                                  // bỏ lượt: không đụng Shopee
        Assert.Null(_k.TienDo(Shop));
        Assert.Contains($"{DocDanSp.HanTongDoiChieuNgay} ngày", _k.D(Shop).SpSyncLoi);
    }

    // ═════════════════════════ C5 — cổng ngân sách pha kiểm ═════════════════════════

    /// <summary>
    /// Runner thật không gửi việc nào vượt ngân sách (đã dùng + nghỉ + dự kiến). Nếu App bắt đầu SP mà ngân sách không đủ cho CẢ câu hỏi của nó LẪN đối chứng SAU, runner cắt ngang và mọi kết quả của loạt bị bỏ.
    /// Với nghỉ TỐI ĐA (25 giây — tệ nhất) và ngẫu nhiên 15–25, mọi lượt ghé kiểm phải kết thúc bằng ĐÚNG SP đã mở đầu (đối chứng SAU) và không vượt ngân sách.
    /// </summary>
    [Theory]
    [InlineData(130, 5, true)]
    [InlineData(130, 3, false)]
    [InlineData(150, 3, true)]
    [InlineData(150, 5, false)]
    [InlineData(180, 5, true)]
    [InlineData(240, 5, true)]
    [InlineData(150, 1, true)]
    public async Task C5_RunnerNghiToiDa_MoiLuotKiemKetThucBangDoiChungSau_KhongVuotNganSach(int nganSachGiay, int k, bool nghiToiDa)
    {
        Seed(300, 0, hubCoSan: true);
        for (var i = 1; i <= 12; i++) { Sh.Xoa(i * 9); }
        _k.Sv.Settings.SetSpTrangMoiLuot(k);
        await ChayDenPha(DocDanSp.PhaDoiChieu);
        Assert.Equal(DocDanSp.PhaDoiChieu, _k.TienDo(Shop)!.Pha);
        var ns = TimeSpan.FromSeconds(nganSachGiay);
        var rng = new Random(nganSachGiay * 31 + k);
        Func<TimeSpan> nghi = nghiToiDa ? () => DocDanSp.NghiViecToiDa : () => TimeSpan.FromMilliseconds(rng.Next(15_000, 25_001));
        var soLuotKiem = 0;
        for (var i = 0; i < 30 && _k.TienDo(Shop) is not null; i++)
        {
            var (lat, thoiLuong) = await MotLuotKiem(300 + i, ns, nghi);
            if (lat.Length == 0) { continue; }
            soLuotKiem++;
            Assert.True(lat.Length >= DocDanSp.SoViecKiemToiThieu, $"lượt ghé {i}: chỉ {lat.Length} request kiểm");
            Assert.Equal(lat[0], lat[^1]);                                                                 // LUÔN có đối chứng SAU (không bị runner cắt giữa chừng)
            Assert.True(thoiLuong <= ns + TimeSpan.FromSeconds(1), $"lượt ghé {i} kéo {thoiLuong.TotalSeconds}s, vượt ngân sách {ns.TotalSeconds}s");
        }

        Assert.True(soLuotKiem >= 2, "phải có ít nhất vài lượt kiểm để bài có nghĩa");
        Assert.False(_k.CoLog("SP đối chứng"), "đối chứng hỏng ở Shopee giả bình thường là điều không được xảy ra");
    }

    /// <summary>Lượt ghé không mở vì thiếu ngân sách thời gian: nói lý do ở CỘT TRẠNG THÁI (tooltip + chữ trong ô), không tính lần thử / lỗi, không đụng tiến độ — không chỉ log.</summary>
    [Fact]
    public async Task C5_NganSachKhongDuChoPhaKiem_KhongMo_LyDoHienOCotTrangThai_KhongTinhLanThu()
    {
        Seed(100, 0, hubCoSan: true);
        foreach (var id in new long[] { 5, 6, 7 }) { Sh.Xoa(id); }
        await ChayDenPha(DocDanSp.PhaDoiChieu);
        var td = _k.TienDo(Shop)!;
        var lanLoi = _k.D(Shop).SpSyncLanLoi;
        _k.SuKien.Clear();

        _k.Dh.Tien(TimeSpan.FromHours(3));
        var kiemTruoc = Sh.SoKiem;
        var r = await _k.ChayGhe(_k.Vong(seed: 3), Shop, nganSach: DocDanSp.NganSachToiThieuPhaKiem - TimeSpan.FromSeconds(1));

        Assert.False(r.Mo);
        Assert.Equal(kiemTruoc, Sh.SoKiem);
        var d = _k.D(Shop);
        Assert.True(DocDanSp.LaLoiThieuNganSach(d.SpSyncLoi), d.SpSyncLoi);                               // lý do ĐƯỢC LƯU (cột trạng thái đọc từ DB)
        Assert.Contains($"{DocDanSp.NganSachToiThieuPhaKiem.TotalSeconds:0}s", d.SpSyncLoi);
        Assert.Equal(lanLoi, d.SpSyncLanLoi);                                                              // không tính lần lỗi
        Assert.Equal(td.SoGhe, _k.TienDo(Shop)!.SoGhe);                                                    // không đụng tiến độ
        Assert.Contains(_k.SuKien, e => e.Nhan == Shop && !e.Dang);                                        // báo UI làm mới dòng

        var o = ShopPrepareRow.TinhSpHienThi(false, false, d.SpSyncLoi, d.SpSyncAt, spBat: true, coTienDo: true, pha: "doi-chieu", nghiVanConLai: 3);
        Assert.Equal("kiểm lại 3 SP · chờ đủ thời gian", o);                                               // chữ trong ô nói lý do
        var tip = ShopPrepareRow.TinhSpToolTip(false, d.SpSyncLoi, d.SpSyncAt, spBat: true, coTienDo: true, pha: "doi-chieu", nghiVanConLai: 3);
        Assert.Contains("Chưa đủ thời gian", tip);
        Assert.Equal("kiểm lại 3 SP", ShopPrepareRow.TinhSpHienThi(false, false, "lỗi khác", null, spBat: true, coTienDo: true, pha: "doi-chieu", nghiVanConLai: 3));   // lỗi khác không gắn nhãn

        // Lượt ghé sau đủ ngân sách mở được và có tiến triển ⇒ lỗi tự xoá.
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var du = await _k.ChayGhe(_k.Vong(seed: 4), Shop, nganSach: DocDanSp.NganSachToiThieuPhaKiem);
        Assert.True(du.Mo);
        Assert.Null(_k.D(Shop).SpSyncLoi);
    }

    [Fact]
    public async Task C5_NganSachKhongDuChoMotViecDoc_CungBaoLyDoOCot()
    {
        Seed(500);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var r = await _k.ChayGhe(_k.Vong(), Shop, nganSach: TimeSpan.FromSeconds(20));                     // nghỉ tối thiểu 15 + dự kiến 6 = 21 giây > 20
        Assert.False(r.Mo);
        Assert.Equal(0, Sh.SoTrang + Sh.SoShop);
        Assert.True(DocDanSp.LaLoiThieuNganSach(_k.D(Shop).SpSyncLoi));
        Assert.Equal(0, _k.D(Shop).SpSyncLanLoi);
        Assert.Null(_k.D(Shop).SpSyncThuAt);                                                               // chưa tính lần thử
    }

    // ═════════════════════════ C6 — log page_info của trang cuối ═════════════════════════

    [Fact]
    public async Task C6_TrangCuoiCuaMoiDanhSach_GhiLogPageInfo()
    {
        Seed(100, 20);
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        await ChayDenKhiXong();
        var cuoiLive = _k.Logs.First(l => l.Contains("live trang 3:", StringComparison.Ordinal));          // 100 SP / 48 mỗi trang ⇒ trang 3 là trang cuối của live
        Assert.Contains("page_info (TRANG CUỐI): {\"total\":100}", cuoiLive);
        var cuoiNhap = _k.Logs.First(l => l.Contains("draft trang 1:", StringComparison.Ordinal));         // 20 SP nháp: trang 1 là trang cuối
        Assert.Contains("page_info (TRANG CUỐI): {\"total\":20}", cuoiNhap);
        // trang GIỮA (không phải đầu, không phải việc đầu của lượt ghé, không phải trang cuối) thì KHÔNG ghi page_info
        Assert.DoesNotContain("page_info", _k.Logs.First(l => l.Contains("live trang 2:", StringComparison.Ordinal)));
    }

    // ═════════════════════════ C7 — Hub cũ không có `skipped` ═════════════════════════

    [Fact]
    public async Task C7_HubCuKhongCoSkipped_GhiLogMotLanMoiVong_HubMoiKhongGhi()
    {
        Seed(500);
        _k.Hub.KhongBaoSkipped = true;
        var v = _k.Vong();
        await _k.ChayGhe(v, Shop);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(v, Shop);                                                                         // cùng VÒNG: lượt ghé thứ hai cũng đẩy phần tạm
        Assert.Equal(2, _k.Hub.Dem("sync"));
        Assert.Equal(1, _k.Logs.Count(l => l.Contains("Hub chưa hỗ trợ chống sống lại SP vừa xoá", StringComparison.Ordinal)));   // MỘT lần mỗi vòng

        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 9), Shop);                                                          // vòng MỚI ⇒ ghi lại
        Assert.Equal(2, _k.Logs.Count(l => l.Contains("Hub chưa hỗ trợ chống sống lại SP vừa xoá", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task C7_HubMoiCoSkipped_KhongGhiLog()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        Assert.False(_k.CoLog("Hub chưa hỗ trợ chống sống lại"));
        Assert.True(_k.CoLog("lượt ghé thứ 1 xong"));
    }

    // ═════════════════════════ C8 — biên của mốc + thoát sớm hub-newer phía App ═════════════════════════

    /// <summary>Hub có lượt MỚI HƠN lúc lượt đọc bắt đầu: App thoát SỚM (không gọi lệnh chốt) khi PM chốt trước lần hỏi seller shop của pha chốt; còn PM chốt SAU lần hỏi đó thì chỉ Hub (409) chặn được — lệnh chốt ĐƯỢC gọi.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C8_ThoatSomHubNewerPhiaApp_KhongGoiLenhChot_ConPmChenSauThiHubChan(bool pmChenTruocLanHoiSellers)
    {
        Seed(60, 0, hubCoSan: true);
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        await ChayDenPha(DocDanSp.PhaXacNhanDraft);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var sellersTruoc = _k.Hub.Dem("sellers");
        var chotTruoc = _k.Hub.Dem("chot");
        var pmDaChen = false;
        _k.Hub.TruocThaoTac = op =>
        {
            if (pmDaChen) { return; }
            if ((pmChenTruocLanHoiSellers && op == "sellers" && _k.Hub.Dem("sellers") >= sellersTruoc + 2) || (!pmChenTruocLanHoiSellers && op == "chot"))
            {
                pmDaChen = true;
                _k.Hub.ProductManChot(Sh.ShopId, Sh);
            }
        };

        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        _k.Hub.TruocThaoTac = null;

        Assert.True(pmDaChen);
        Assert.Equal(pmChenTruocLanHoiSellers ? chotTruoc : chotTruoc + 1, _k.Hub.Dem("chot"));            // thoát SỚM: hook chốt không được gọi; PM chen sau: hook gọi rồi Hub 409
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(_k.Hub.LastSyncAt[Sh.ShopId], _k.D(Shop).SpSyncAt);
    }

    /// <summary>Biên <c>moc &gt;= bat_dau</c> ở cả hai chỗ App so mốc Hub (đầu lượt ghé và ngay trước chốt): <c>last_sync_at</c> BẰNG ĐÚNG bat_dau (chính lệnh chốt trước của lượt này, hoặc trùng mốc) KHÔNG phải "Hub mới hơn".</summary>
    [Theory]
    [InlineData(true)]     // mốc bằng bat_dau có sẵn từ đầu lượt ghé (kiểm đầu lượt ghé)
    [InlineData(false)]    // mốc bằng bat_dau xuất hiện SAU kiểm đầu lượt ghé, ngay trước lần hỏi seller shop của pha chốt
    public async Task C8_MocHubBangDungBatDau_KhongPhaiHubMoiHon_VanChot(bool coTuDauLuotGhe)
    {
        Seed(60, 0, hubCoSan: true);
        _k.Hub.DoTre = () => TimeSpan.Zero;   // bài khoá ĐÚNG biên "bằng nhau" nên cần Hub không trễ (D2: độ trễ thật làm mốc của chính lệnh chốt luôn LỚN HƠN bat_dau — bài D2_* khoá ca đó)
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        await ChayDenPha(DocDanSp.PhaXacNhanDraft);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var batDau = _k.TienDo(Shop)!.BatDauUtc;
        var sellersTruoc = _k.Hub.Dem("sellers");
        if (coTuDauLuotGhe) { _k.Hub.LastSyncAt[Sh.ShopId] = batDau; }
        else
        {
            _k.Hub.TruocThaoTac = op => { if (op == "sellers" && _k.Hub.Dem("sellers") == sellersTruoc + 2) { _k.Hub.LastSyncAt[Sh.ShopId] = batDau; } };
        }

        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        _k.Hub.TruocThaoTac = null;

        Assert.Single(_k.Hub.Chot);                                                                        // lệnh chốt ĐƯỢC gửi và thành công
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Equal(batDau, _k.Hub.LastSyncAt[Sh.ShopId]);
    }
}
