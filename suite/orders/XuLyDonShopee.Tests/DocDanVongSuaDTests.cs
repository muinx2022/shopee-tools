using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>VÒNG SỬA 3</b> của "đọc dần SP theo lượt check đơn" — plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md, mục 9 (D1–D9) — phần App (DB thật + Hub giả có độ trễ mạng + Seller Centre giả):
/// D1 xác nhận không chạy trong cùng lượt ghé vừa đọc lại danh sách (ca PbC_B) · D2 lượt dở ở pha chốt không thoát sớm theo so mốc, gửi lại cùng syncId (ca PbC_C) · D4 shop đăng SP đều đặn vẫn chốt được
/// (ca PbC_A + bất biến tiến triển) · D5 total không biết · D6 đồng hồ máy chỉnh lùi (tuổi âm) · D7 trang 1 xác nhận rỗng là lỗi tạm · D8 cổng mở loạt kiểm và sàn 6 giây của <c>DaDungHienTai</c>.
/// (D3 là test Hub ở <c>SellerShopDocDanChotHttpTests</c>; mô phỏng ở <c>DocDanMoPhongTests</c>; luật thuần ở <c>DocDanSpLuatTests</c>.)
/// </summary>
public class DocDanVongSuaDTests : IDisposable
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

    // ═════════════════════════ D1 — xác nhận KHÔNG chạy trong cùng lượt ghé vừa đọc lại danh sách ═════════════════════════

    /// <summary>
    /// Ca PbC_B: lượt ghé bắt đầu ở <c>xn-live</c>, xác nhận thấy thiếu ⇒ đọc lại danh sách NGAY trong lượt ghé đó, Shopee cắt cụt y hệt ở mọi request của lượt ghé ⇒ danh sách hết ngay ⇒ pha lại về <c>xn-live</c> (cùng pha lúc bắt đầu).
    /// Trước sửa lượt ghé xác nhận LẦN NỮA ngay đó (so với chính dữ liệu cụt vừa đọc), đạt, và chốt với 40/200 SP. Nay lượt ghé dừng ở xn-live; lần xác nhận kế (lượt ghé sau, danh sách đầy đủ) thấy thiếu hai lần ⇒ bỏ lượt, không chốt thiếu.
    /// </summary>
    [Fact]
    public async Task D1_XacNhanThieuRoiDocLaiTrongCungLuotGhe_KhongTuXacNhanLanNua_KhongBaoGioChotVoiBanCut()
    {
        Seed(200);
        _k.Sv.Settings.SetSpTrangMoiLuot(3);
        var luot = 1;
        Sh.CatDuoiLive = (_, _) => luot == 1 ? 25 : luot == 2 ? 40 : null;     // lượt ghé 1 cắt 25, lượt ghé 2 cắt 40 (MỌI request trong lượt ghé như nhau), sau đó đầy đủ
        var soSpLucChot = new List<int>();
        _k.Hub.TruocKhiChotCoHieuLuc = (shop, _, _) => soSpLucChot.Add(_k.Hub.ConSong(shop).Count());

        await _k.ChayGhe(_k.Vong(seed: 1), Shop);
        Assert.Equal(DocDanSp.PhaXacNhanLive, _k.TienDo(Shop)!.Pha);

        luot = 2;
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var truoc = Sh.TrangDaHoi.Count;
        var r = await _k.ChayGhe(_k.Vong(seed: 2), Shop);

        Assert.Equal(2, r.SoViec);                                                                         // xác nhận (trang 1) + đọc lại trang 1 cụt ⇒ DỪNG; KHÔNG request thứ ba (xác nhận lại + sang nháp)
        Assert.Equal(2, Sh.TrangDaHoi.Count - truoc);
        var td = _k.TienDo(Shop)!;
        Assert.Equal(DocDanSp.PhaXacNhanLive, td.Pha);                                                     // vẫn chờ lượt ghé SAU xác nhận
        Assert.Equal(2, td.LanDoc);
        Assert.Empty(_k.Hub.Chot);
        Assert.False(_k.CoLog("XÁC NHẬN danh sách SP đang bán ĐẠT"));

        luot = 3;
        for (var i = 0; i < 14; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            if (_k.TienDo(Shop) is null && _k.D(Shop).SpSyncAt is null) { _k.Sv.Results.XoaMocThuDongBoSp(_k.Acc, Shop); }   // lượt bị bỏ vì thiếu ⇒ cho bắt đầu lượt mới
            await _k.ChayGhe(_k.Vong(seed: 10 + i), Shop);
        }

        Assert.NotEmpty(soSpLucChot);
        Assert.All(soSpLucChot, n => Assert.Equal(200, n));                                                // mọi lệnh chốt (nếu có) chỉ khi Hub đã có ĐỦ 200 SP — không bao giờ 40/200
    }

    /// <summary>Như trên cho BẢN NHÁP: nháp cắt cụt giống nhau trong cả lượt ghé xác nhận ⇒ không tự xác nhận lần nữa.</summary>
    [Fact]
    public async Task D1_BanNhap_XacNhanThieuRoiDocLaiTrongCungLuotGhe_KhongTuXacNhanLanNua()
    {
        Seed(10, 200);
        _k.Sv.Settings.SetSpTrangMoiLuot(3);
        var cat = 25;
        Sh.CatDuoiNhap = (_, _) => cat;
        await ChayDenPha(DocDanSp.PhaXacNhanDraft);
        Assert.Equal(DocDanSp.PhaXacNhanDraft, _k.TienDo(Shop)!.Pha);

        cat = 40;
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var truoc = Sh.TrangDaHoi.Count;
        var r = await _k.ChayGhe(_k.Vong(seed: 2), Shop);

        Assert.Equal(2, r.SoViec);
        Assert.Equal(2, Sh.TrangDaHoi.Count - truoc);
        Assert.All(Sh.TrangDaHoi.Skip(truoc), t => Assert.Equal("draft", t.List));
        Assert.Equal(DocDanSp.PhaXacNhanDraft, _k.TienDo(Shop)!.Pha);
        Assert.Equal(2, _k.TienDo(Shop)!.LanDoc);
        Assert.Empty(_k.Hub.Chot);
    }

    // ═════════════════════════ D2 — lệnh chốt thành công mà mất phản hồi ═════════════════════════

    /// <summary>
    /// Ca PbC_C: lệnh chốt của CHÍNH ta thành công trên Hub nhưng mất phản hồi. Hub tính asOf = now() − tuổi theo lúc NHẬN nên <c>last_sync_at</c> luôn LỚN HƠN <c>bat_dau_utc</c> của app một chút (độ trễ mạng); lượt ghé sau coi đó là
    /// "Hub mới hơn" và bỏ lượt, không xoá yêu cầu của nút, không tự ghép. Nay lượt dở ở pha chốt KHÔNG thoát sớm theo so mốc: gửi lại cùng syncId, Hub trả thành công (idempotent) ⇒ lượt kết thúc đúng như chốt xong.
    /// </summary>
    [Fact]
    public async Task D2_ChotThanhCongMatPhanHoi_LuotGheSauGuiLaiCungSyncId_KhongCoiLaHubMoiHon_XoaYeuCauVaKetThuc()
    {
        Seed(60);
        _k.Hub.ProductManChot(Sh.ShopId, Sh);
        _k.Dh.Tien(TimeSpan.FromDays(10));
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        var goc = _k.Sv.ChotDocDanLenHub!;
        var lan = 0;
        var syncIds = new List<string>();
        _k.Sv.ChotDocDanLenHub = async (s, yc, ct) =>
        {
            lan++;
            syncIds.Add(yc.SyncId);
            var kq = await goc(s, yc, ct);                                                                  // Hub ĐÃ chốt thật (có độ trễ mạng)...
            return lan == 1 ? new KetQuaChotDocDan(KetCucChotTrenHub.LoiDuongTruyen, Loi: "hết giờ (mất phản hồi)") : kq;   // ...nhưng app không nhận được phản hồi
        };

        DateTime? batDau = null;
        var daDatYeuCau = false;
        for (var i = 0; i < 14; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            if (!daDatYeuCau && _k.TienDo(Shop) is { } td) { _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "M1", _k.Dh.Now); daDatYeuCau = true; batDau = td.BatDauUtc; }   // người dùng bấm nút GIỮA lượt
            await _k.ChayGhe(_k.Vong(seed: 20 + i), Shop);
            if (lan >= 1 && _k.TienDo(Shop) is null) { break; }
        }

        var d = _k.D(Shop);
        Assert.Equal(2, lan);                                                                               // lần 1 mất phản hồi, lần 2 là lượt ghé sau gửi lại
        Assert.Single(syncIds.Distinct());                                                                  // lần gửi lại mang ĐÚNG syncId của lần đầu (Hub nhận ra đã chốt)
        var ev = Assert.Single(_k.Hub.Chot);                                                                // Hub chỉ chốt MỘT lần (lần gửi lại là idempotent, không ghi thêm)
        Assert.True(batDau is not null && ev.AsOf > batDau, "Hub tính asOf theo lúc nhận ⇒ phải lớn hơn bat_dau của app (độ trễ mạng) — điều kiện của ca này");
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(d.SpSyncAt);
        Assert.Null(d.SpYeuCau);                                                                            // yêu cầu của nút đã được xoá (không còn kẹt)
        Assert.Null(d.SpSyncLoi);
        Assert.True(_k.CoLog("XONG shop"));
        Assert.False(_k.CoLog("SAU khi lượt đọc dở này bắt đầu"));                                          // không có thoát sớm "Hub mới hơn" đầu lượt ghé
        Assert.False(_k.CoLog("SAU khi lượt đọc này bắt đầu"));                                             // ...và không có ở ngay trước chốt
    }

    /// <summary>Lượt dở ở pha chốt mà Product Man chốt XEN (syncId khác) ⇒ vẫn gửi lệnh chốt (App không tự quyết), Hub trả hub-newer ⇒ ghi nhận mốc của Hub, bỏ lượt, KHÔNG đánh mất SP nào.</summary>
    [Fact]
    public async Task D2_LuotDoOPhaChot_ProductManChotXen_GuiChotRoiHubTraHubNewer_BoLuotGhiNhanMoc()
    {
        Seed(60, 0, hubCoSan: true);
        for (var i = 7; i <= 9; i++) { Sh.Xoa(i); }                                                         // 3 SP bị xoá thật ⇒ nghi vấn ⇒ lượt có việc đánh mất
        _k.Hub.Loi = (op, _) => op == "chot";                                                               // Hub lỗi ở chốt ⇒ lượt giữ ở pha chốt
        for (var i = 0; i < 14 && _k.TienDo(Shop) is not { Pha: DocDanSp.PhaChot }; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 1 + i), Shop);
            if (_k.TienDo(Shop) is null) { break; }
        }

        Assert.Equal(DocDanSp.PhaChot, _k.TienDo(Shop)!.Pha);
        _k.Hub.Loi = null;
        _k.Dh.Tien(TimeSpan.FromHours(2));
        _k.Hub.ProductManChot(Sh.ShopId, Sh);                                                               // Product Man chốt xen SAU khi lượt đọc bắt đầu
        var moc = _k.Hub.LastSyncAt[Sh.ShopId];
        var chotTruoc = _k.Hub.Dem("chot");
        _k.Dh.Tien(TimeSpan.FromHours(2));

        await _k.ChayGhe(_k.Vong(seed: 90), Shop);

        Assert.Equal(chotTruoc + 1, _k.Hub.Dem("chot"));                                                    // lệnh chốt ĐƯỢC gửi (không thoát sớm theo so mốc)...
        Assert.Empty(_k.Hub.Chot);                                                                          // ...và Hub từ chối (hub-newer): không ghi gì
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(moc, _k.D(Shop).SpSyncAt);
        Assert.Empty(_k.Hub.Gone.Where(g => !g.SyncId.StartsWith("pm", StringComparison.Ordinal)));
    }

    // ═════════════════════════ D4 — shop đăng SP đều đặn vẫn chốt được ═════════════════════════

    /// <summary>
    /// Ca PbC_A của phản biện: shop 300 SP, mỗi 8 giờ có SP MỚI ĐĂNG (đầu hoặc cuối danh sách). Trước sửa, trang 1 đọc lại ở pha xác nhận luôn có ≥ 6 SP "chưa từng thấy" (chính là SP mới) ⇒ coi là thiếu ⇒ đọc lại ⇒ lại thiếu ⇒ bỏ lượt:
    /// shop đăng SP đều đặn KHÔNG BAO GIỜ chốt (hết lượt này tới lượt khác bị bỏ). Nay SP có createdAt ≥ lúc lượt bắt đầu không tính là id lạ.
    /// </summary>
    [Theory]
    [InlineData(2, true)]
    [InlineData(4, true)]
    [InlineData(4, false)]
    public async Task D4_PbCA_SpMoiDangDeuDan_VanChotDuoc_KhongBoLuotVoThieu(int moiMoiLuot, bool lenDau)
    {
        for (var i = 1; i <= 300; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        _k.Hub.ProductManChot(Sh.ShopId, Sh);
        _k.Dh.Tien(TimeSpan.FromDays(10));
        _k.Sv.Settings.SetSpTrangMoiLuot(3);
        var id = 100_000L;
        for (var v = 0; v < 180; v++)
        {
            for (var j = 0; j < moiMoiLuot; j++) { Sh.Them(++id, "live", len_dau: lenDau, moiDang: true); }
            _k.Dh.Tien(TimeSpan.FromHours(8));
            var vg = _k.Vong(seed: v);
            await _k.ChayGhe(vg, Shop);
            vg.KetThucVong();
        }

        Assert.True(0 == _k.Logs.Count(l => l.Contains("BỎ lượt, KHÔNG chốt", StringComparison.Ordinal)), "lượt bị bỏ vì thiếu: " + string.Join(" || ", _k.Logs.Where(l => l.Contains("ĐỌC LẠI danh sách", StringComparison.Ordinal) || l.Contains("BỎ lượt, KHÔNG chốt", StringComparison.Ordinal)).Take(4)));
        Assert.True(_k.Hub.Chot.Count >= 3, $"moi={moiMoiLuot} lenDau={lenDau}: chỉ chốt {_k.Hub.Chot.Count} lần trong 60 ngày; lỗi: {_k.D(Shop).SpSyncLoi}");
    }

    /// <summary>
    /// <b>BẤT BIẾN TIẾN TRIỂN</b> (D4): shop 300 SP, K = 3, 3 lượt ghé mỗi ngày, mỗi lượt ghé có SP mới đăng ở ĐẦU và ở CUỐI danh sách ⇒ lượt đọc PHẢI chốt được trong hạn tổng của pha đọc (60 ngày), không lượt nào bị bỏ vì "thiếu".
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    public async Task D4_BatBienTienTrien_Shop300_K3_BaLuotGheMoiNgay_SpMoiDauVaCuoi_ChotTrongHan(int moiDau, int moiCuoi)
    {
        for (var i = 1; i <= 300; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        _k.Sv.Settings.SetSpTrangMoiLuot(3);
        var id = 500_000L;
        var ngayXong = -1;
        for (var i = 0; i < DocDanSp.HanTongLuotDocDanNgay * 3 && ngayXong < 0; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(8));
            for (var j = 0; j < moiDau; j++) { Sh.Them(++id, "live", len_dau: true, moiDang: true); }
            for (var j = 0; j < moiCuoi; j++) { Sh.Them(++id, "live", moiDang: true); }
            var v = _k.Vong(seed: i);
            var truoc = _k.D(Shop).SpSyncAt;
            await _k.ChayGhe(v, Shop);
            v.KetThucVong();
            if (_k.D(Shop).SpSyncAt != truoc) { ngayXong = i / 3; }
        }

        Assert.True(ngayXong is >= 0 and < DocDanSp.HanTongLuotDocDanNgay, $"moiDau={moiDau} moiCuoi={moiCuoi}: ngayXong={ngayXong}; lỗi={_k.D(Shop).SpSyncLoi}");
        Assert.Equal(0, _k.Logs.Count(l => l.Contains("BỎ lượt, KHÔNG chốt", StringComparison.Ordinal)));
        Assert.Single(_k.Hub.Chot);
    }

    // ═════════════════════════ D5 — total không biết ═════════════════════════

    /// <summary>Shopee không báo total ở MỌI trang (lần đọc lẫn lần xác nhận): không có gì đối chiếu số SP đã đọc ⇒ KHÔNG chốt, lỗi nói rõ (trước đây "total không biết ⇒ không kiểm ⇒ đạt ⇒ chốt").</summary>
    [Fact]
    public async Task D5_ShopeeKhongBaoTotalOMoiTrang_KhongChot_GhiLoiRo()
    {
        Seed(40);
        Sh.KhongBaoTotal = true;
        for (var i = 0; i < 12 && (i == 0 || _k.TienDo(Shop) is not null); i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 3 + i), Shop);
        }

        Assert.Null(_k.TienDo(Shop));                                                                       // lượt bị bỏ
        Assert.Empty(_k.Hub.Chot);
        Assert.Null(_k.D(Shop).SpSyncAt);
        Assert.Contains("không báo total", _k.D(Shop).SpSyncLoi);
        Assert.Contains("KHÔNG chốt", _k.D(Shop).SpSyncLoi);
    }

    // ═════════════════════════ D6 — đồng hồ máy chỉnh lùi ═════════════════════════

    /// <summary>
    /// Đồng hồ máy bị chỉnh lùi GIỮA lúc đọc trang và lúc đẩy phần tạm: tuổi âm. Trước sửa tuổi bị kẹp về 0 (nói với Hub "vừa đọc xong") — nay lượt ghé đó KHÔNG đẩy gì (Hub không nhận request nào), ghi rõ lỗi.
    /// </summary>
    [Fact]
    public async Task D6_DongHoLuiGiuaLucDocVaLucDay_KhongDay_GhiLoiRo_KhongKepVeKhong()
    {
        Seed(60);
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        Sh.TruocYeuCau = loai => { if (loai == "trang" && Sh.SoTrang == 1) { _k.LechDongHoApp = TimeSpan.FromMinutes(-5); } };   // sau khi App chọn việc đọc trang đầu, đồng hồ máy lùi 5 phút

        await _k.ChayGhe(_k.Vong(seed: 1), Shop);

        Assert.Equal(0, _k.Hub.Dem("sync"));                                                                // KHÔNG gửi phần tạm nào lên Hub
        Assert.Contains("đồng hồ máy bị chỉnh lùi", _k.D(Shop).SpSyncLoi);
        Assert.Null(_k.TienDo(Shop));                                                                       // không lưu vị trí
        Assert.Empty(_k.Hub.Sp);
    }

    /// <summary>Lượt dở ở pha chốt, đồng hồ máy lùi quá mốc bắt đầu lượt: KHÔNG gửi lệnh chốt, giữ pha chốt, KHÔNG cộng lỗi liên tiếp (lỗi tạm); chỉnh lại đồng hồ thì chốt được.</summary>
    [Fact]
    public async Task D6_DongHoLuiQuaMocBatDauLuot_KhongChot_GiuPhaChot_KhongCongLoiLienTiep_ChinhLaiThiChot()
    {
        Seed(60, 0, hubCoSan: true);
        _k.Hub.Loi = (op, _) => op == "chot";
        for (var i = 0; i < 12 && _k.TienDo(Shop) is not { Pha: DocDanSp.PhaChot }; i++)
        {
            await _k.ChayGhe(_k.Vong(seed: 1 + i), Shop);
            _k.Dh.Tien(TimeSpan.FromHours(3));
        }

        var td = _k.TienDo(Shop)!;
        Assert.Equal(DocDanSp.PhaChot, td.Pha);
        _k.Hub.Loi = null;
        var chotTruoc = _k.Hub.Dem("chot");
        _k.LechDongHoApp = -(_k.Dh.Now - td.BatDauUtc + TimeSpan.FromHours(1));                              // đồng hồ app nằm TRƯỚC mốc bắt đầu lượt 1 giờ (chưa tới mức bỏ lượt vì mốc tương lai > 1 ngày)

        await _k.ChayGhe(_k.Vong(seed: 80), Shop);

        Assert.Equal(chotTruoc, _k.Hub.Dem("chot"));                                                        // không gửi lệnh chốt
        var sau = _k.TienDo(Shop)!;
        Assert.Equal(DocDanSp.PhaChot, sau.Pha);
        Assert.Equal(0, sau.LoiLienTiep);
        Assert.Contains("đồng hồ máy bị chỉnh lùi", _k.D(Shop).SpSyncLoi);

        _k.LechDongHoApp = TimeSpan.Zero;
        _k.Dh.Tien(TimeSpan.FromHours(1));
        await _k.ChayGhe(_k.Vong(seed: 81), Shop);
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Single(_k.Hub.Chot);
    }

    // ═════════════════════════ D7 — xác nhận gặp trang rỗng là lỗi tạm ═════════════════════════

    /// <summary>
    /// Pha xác nhận gặp "0 dòng mà total &gt; 0" (Shopee trả trang rỗng thoáng qua): trước sửa đặt <c>LoiNang</c> bỏ CẢ lượt đọc nhiều ngày; nay là lỗi tạm — giữ lượt, thử lại ở lượt ghé sau; quá
    /// <see cref="DocDanSp.SoGheLoiDeBoLuot"/> lượt ghé liên tiếp lỗi mới bỏ.
    /// </summary>
    [Fact]
    public async Task D7_XacNhanGapTrangRongTotalLon_LaLoiTam_GiuLuot_LuotSauThuLaiDuocThiTiepTuc_BaLanLienTiepMoiBo()
    {
        Seed(60);
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        await ChayDenPha(DocDanSp.PhaXacNhanLive, toiDa: 6);
        Assert.Equal(DocDanSp.PhaXacNhanLive, _k.TienDo(Shop)!.Pha);

        Sh.TrangDauRongMaCoTotal = true;
        for (var lan = 1; lan < DocDanSp.SoGheLoiDeBoLuot; lan++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 30 + lan), Shop);
            var td = _k.TienDo(Shop);
            Assert.NotNull(td);                                                                             // KHÔNG bỏ lượt
            Assert.Equal(DocDanSp.PhaXacNhanLive, td!.Pha);                                                 // vẫn ở pha xác nhận, thử lại
            Assert.Equal(lan, td.LoiLienTiep);
            Assert.Contains("trang rỗng", _k.D(Shop).SpSyncLoi);
        }

        Sh.TrangDauRongMaCoTotal = false;                                                                   // Shopee trả lời lại bình thường ở lượt ghé kế
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 50), Shop);
        Assert.NotEqual(DocDanSp.PhaXacNhanLive, _k.TienDo(Shop)!.Pha);                                      // xác nhận qua, lượt đọc đi tiếp
        for (var i = 0; i < 6 && _k.TienDo(Shop) is not null; i++) { _k.Dh.Tien(TimeSpan.FromHours(3)); await _k.ChayGhe(_k.Vong(seed: 60 + i), Shop); }
        Assert.Single(_k.Hub.Chot);                                                                         // xác nhận qua, lượt chốt bình thường
        Assert.Equal(60, _k.HubConLai());
    }

    [Fact]
    public async Task D7_XacNhanTrangRongLienTiepDuLan_BoLuot()
    {
        Seed(60);
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        await ChayDenPha(DocDanSp.PhaXacNhanLive, toiDa: 6);
        Sh.TrangDauRongMaCoTotal = true;
        for (var lan = 1; lan <= DocDanSp.SoGheLoiDeBoLuot; lan++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 30 + lan), Shop);
        }

        Assert.Null(_k.TienDo(Shop));                                                                       // đủ 3 lượt ghé liên tiếp lỗi ⇒ bỏ lượt (tính lỗi)
        Assert.Empty(_k.Hub.Chot);
        Assert.True(_k.D(Shop).SpSyncLanLoi >= 1);
    }

    // ═════════════════════════ D8 — cổng mở loạt kiểm và sàn 6 giây ═════════════════════════

    /// <summary>
    /// Lượt đọc đang ở <c>xn-draft</c> với K = 5, Hub giữ 60 SP mà Shopee đã xoá 3 (⇒ nghi vấn). Lượt ghé: xác nhận (1 việc) ⇒ vào pha đối chiếu NGAY trong lượt ghé ⇒ còn đúng 4 việc cho một loạt kiểm có đối chứng.
    /// <paramref name="nganSach"/> = ngân sách thời gian của lượt ghé; <paramref name="giayDaDungTruocCong"/> = thời gian đã trôi tới lúc cân nhắc mở loạt (request xác nhận tốn chừng đó). Trả số request kiểm đã gửi.
    /// </summary>
    private async Task<int> ChayLuotGheDenCongMoLoat(double nganSach, double giayDaDungTruocCong)
    {
        Seed(60, 0, hubCoSan: true);
        for (var i = 7; i <= 9; i++) { Sh.Xoa(i); }
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        await ChayDenPha(DocDanSp.PhaXacNhanDraft);
        Assert.Equal(DocDanSp.PhaXacNhanDraft, _k.TienDo(Shop)!.Pha);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        Sh.TruocYeuCau = loai => { if (loai == "trang") { _k.Dh.Tien(TimeSpan.FromSeconds(giayDaDungTruocCong)); } };
        var kiemTruoc = Sh.SoKiem;
        await _k.ChayGhe(_k.Vong(seed: 2), Shop, nganSach: TimeSpan.FromSeconds(nganSach), nghiRunner: () => TimeSpan.Zero, thoiGianRequest: () => TimeSpan.Zero);
        return Sh.SoKiem - kiemTruoc;
    }

    /// <summary>
    /// Cổng mở loạt (Ghe.cs): chỉ mở loạt kiểm khi còn đủ thời gian cho đối chứng trước + một SP hai câu + đối chứng sau (mỗi việc tính theo nghỉ TỐI ĐA = 31 giây ⇒ 4 × 31 = 124 giây sau thời gian đã dùng).
    /// Bài khoá thiếu ở vòng 2 (đột biến bỏ cổng không bài nào đỏ).
    /// </summary>
    [Theory]
    [InlineData(200, 60, true)]     // 60 + 124 = 184 ≤ 200 ⇒ mở loạt
    [InlineData(200, 80, false)]    // 80 + 124 = 204 > 200 ⇒ KHÔNG mở loạt (mở ra bị runner cắt trước đối chứng SAU là bỏ phí request)
    public async Task D8_CongMoLoatKiem_DaDungCongVoiBonViecToiDa_VuotNganSachThiKhongMo(double nganSach, double giayDaDung, bool moLoat)
    {
        var soKiem = await ChayLuotGheDenCongMoLoat(nganSach, giayDaDung);
        if (moLoat) { Assert.True(soKiem >= 3, $"phải mở loạt: đối chứng + SP + đối chứng, thực {soKiem} request kiểm"); }
        else
        {
            Assert.Equal(0, soKiem);
            Assert.True(_k.CoLog("không đủ thời gian cho một loạt kiểm có đối chứng"));
        }
    }

    /// <summary>
    /// SÀN 6 giây của <c>DaDungHienTai</c>: lượt ghé luôn tính đã tốn TỐI THIỂU một request (<see cref="DocDanSp.UocLuongMotViec"/>) kể cả khi đồng hồ chưa tiến. Ngân sách 128 giây &lt; 6 + 124: không mở loạt;
    /// ngân sách 130 giây (đúng <see cref="DocDanSp.NganSachToiThieuPhaKiem"/>): mở. Không có sàn thì 128 ≥ 0 + 124 sẽ mở loạt rồi bị cắt trước đối chứng SAU.
    /// </summary>
    [Theory]
    [InlineData(128, false)]
    [InlineData(130, true)]
    public async Task D8_SanSauGiay_DaDungHienTai_KhongBaoGioCoiLuotGheLaChuaTonGi(double nganSach, bool moLoat)
    {
        var soKiem = await ChayLuotGheDenCongMoLoat(nganSach, giayDaDungTruocCong: 0);
        Assert.Equal(moLoat, soKiem > 0);
        Assert.Equal(DocDanSp.NganSachToiThieuPhaKiem, DocDanSp.UocLuongMotViec + TimeSpan.FromTicks(DocDanSp.SoViecKiemToiThieu * DocDanSp.ChiPhiToiDaMotViec.Ticks));   // 130 = 6 + 4 × 31
    }
}
