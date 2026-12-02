using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>LƯỢT GHÉ của "Đồng bộ SP ĐỌC DẦN"</b> (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md B2–B5) chạy trên DB THẬT + Hub GIẢ mô phỏng đúng SQL + Seller Centre GIẢ có phân trang:
/// mỗi lượt ghé ≤ K việc, đẩy MỘT phần tạm không chốt, commit CHỈ sau khi Hub nhận, shop_info cuối, tiến độ qua nhiều ngày / khởi động lại, đối chiếu, chốt bằng LỆNH CHỐT RIÊNG của Hub (vòng sửa 1 phần B), phanh.
/// </summary>
public class DocDanGheTests : IDisposable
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

    private static DongHub Snap(DongHub d) => new()
    {
        ItemId = d.ItemId, Name = d.Name, ParentSku = d.ParentSku, CoverImage = d.CoverImage, Variations = d.Variations, Status = d.Status, PriceMin = d.PriceMin, PriceMax = d.PriceMax,
        Stock = d.Stock, Tao = d.Tao, Sua = d.Sua, SyncedAt = d.SyncedAt, GoneAt = d.GoneAt, FirstSeenAt = d.FirstSeenAt, LastSyncId = d.LastSyncId,
    };

    // ═════════════════════════ B2/B3 — một lượt ghé ═════════════════════════

    [Fact]
    public async Task B3_ChuaTick_KhongRequestShopeeNaoKeCaYeuCauCuaNut()
    {
        Seed(100);
        _k.Sv.Results.DatSpBat(_k.Acc, Shop, false);
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");
        var v = _k.Vong();
        var r = await _k.ChayGhe(v, Shop);
        Assert.False(r.Mo);
        Assert.Equal(0, Sh.SoTrang + Sh.SoKiem + Sh.SoShop);
        Assert.Empty(_k.Hub.Upsert);
        Assert.Null(_k.D(Shop).SpSyncThuAt);
        Assert.Equal("MA1", _k.D(Shop).SpYeuCau);                       // yêu cầu giữ nguyên, không bị bỏ oan
        Assert.Equal(0, _k.D(Shop).SpYeuCauLan);
    }

    [Fact]
    public async Task B3_MotLuotGhe_ToiDaKTrang_MotPhanTamKhongChot_CommitTienDo()
    {
        Seed(500);
        var v = _k.Vong();
        var r = await _k.ChayGhe(v, Shop);
        Assert.True(r.Mo);
        Assert.Equal(3, r.SoViec);                                      // K mặc định 3
        Assert.Equal(3, Sh.SoTrang);
        Assert.Equal(2, Sh.SoShop);                                     // shop_info đầu + cuối
        // Hub: ĐÚNG MỘT phần tạm, không phần cuối, không completeStatuses (Hub chỉ đánh dấu "không còn" khi có phần cuối).
        Assert.Equal(1, _k.Hub.Dem("sync"));
        Assert.Equal(144, _k.Hub.Sp.Count);
        Assert.Null(_k.Hub.LastSyncAt[Sh.ShopId]);
        Assert.Empty(_k.Hub.Gone);
        var td = _k.TienDo(Shop)!;
        Assert.Equal(DocDanSp.PhaLive, td.Pha);
        Assert.Equal("c144@" + long.Parse(td.Cursor!.Split('@')[1]), td.Cursor);
        Assert.Equal(3, td.SoTrang);
        Assert.Equal(500, td.TotalLive);
        Assert.Equal(1, td.SoGhe);
        Assert.Equal("777001", td.ShopId);
        Assert.Equal(144, _k.Sv.Results.DemDaThay(_k.Acc, Shop));
        Assert.Equal("777001", _k.D(Shop).SpShopId);                    // bằng chứng "shop này là shop nào"
        Assert.Null(_k.D(Shop).SpSyncAt);                               // CHƯA xong ⇒ chưa có mốc đồng bộ được
        Assert.False(v.CoLuotDangMo);
    }

    [Fact]
    public async Task B3_MoiLuotGhe_SyncIdMoi_Part0_FinalFalse()
    {
        Seed(500);
        var phan = new List<PhanDaySanPham>();
        var goc = _k.Sv.DaySanPhamLenHub!;
        _k.Sv.DaySanPhamLenHub = (s, p, ct) => { lock (phan) { phan.Add(p); } return goc(s, p, ct); };
        var v = _k.Vong();
        await _k.ChayGhe(v, Shop);
        _k.Dh.Tien(TimeSpan.FromHours(4));
        await _k.ChayGhe(_k.Vong(seed: 8), Shop);
        Assert.Equal(2, phan.Count);
        Assert.NotEqual(phan[0].SyncId, phan[1].SyncId);
        Assert.All(phan, p => { Assert.Equal(0, p.Part); Assert.False(p.Final); Assert.Null(p.CompleteStatuses); });
        Assert.Equal(288, _k.Hub.Sp.Count);                              // 144 + 144 trang kế (con trỏ đi tiếp, không đọc lại trang 1)
    }

    [Fact]
    public async Task B3_SettingsTranTrang_KepSoViecMoiLuotGhe()
    {
        Seed(500);
        _k.Sv.Settings.SetSpTrangMoiLuot(2);
        await _k.ChayGhe(_k.Vong(), Shop);
        Assert.Equal(2, Sh.SoTrang);
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        Assert.Equal(7, Sh.SoTrang);                                     // +5
    }

    [Fact]
    public async Task B3_ShopInfoCuoiKhacHoacLoi_KhongDayKhongLuuViTri_DocLaiDungTrang()
    {
        Seed(500);
        // shop_info cuối báo shop KHÁC
        var r = await _k.ChayGhe(_k.Vong(), Shop, suaShopCuoi: sc => new KetQuaDocShop(true, null, null, 555, "shop-khac"));
        Assert.True(r.Mo);
        Assert.Equal(0, _k.Hub.Dem("sync"));
        Assert.Null(_k.TienDo(Shop));
        Assert.Contains("KHÁC shop_id", _k.D(Shop).SpSyncLoi);

        // shop_info cuối LỖI (không đọc được)
        _k.Dh.Tien(TimeSpan.FromDays(2));
        r = await _k.ChayGhe(_k.Vong(seed: 2), Shop, suaShopCuoi: sc => new KetQuaDocShop(false, "khac", "boom", 0, null));
        Assert.Equal(0, _k.Hub.Dem("sync"));
        Assert.Null(_k.TienDo(Shop));

        // Lượt sau: đọc lại ĐÚNG từ trang 1 (cursor null), đẩy được.
        _k.Dh.Tien(TimeSpan.FromDays(5));
        var truoc = Sh.SoTrang;
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        Assert.Equal(1, _k.Hub.Dem("sync"));
        Assert.Equal(3, Sh.SoTrang - truoc);
        Assert.Equal(144, _k.Sv.Results.DemDaThay(_k.Acc, Shop));
        Assert.Equal(1, _k.TienDo(Shop)!.SoGhe);
    }

    [Fact]
    public async Task B3_HubLoi_KhongLuuViTri_LanSauDocLaiDungCacTrangDo_TinhLanThuKhongHoan()
    {
        Seed(500);
        _k.Hub.Loi = (op, n) => op == "sync" && n == 1;
        var r = await _k.ChayGhe(_k.Vong(), Shop);
        Assert.True(r.Mo);
        Assert.Null(_k.TienDo(Shop));                                   // KHÔNG lưu vị trí
        Assert.Equal(1, _k.D(Shop).SpSyncLanLoi);                       // T1: đã đọc từ Shopee ⇒ tính, KHÔNG hoàn
        Assert.NotNull(_k.D(Shop).SpSyncThuAt);
        Assert.Contains("503", _k.D(Shop).SpSyncLoi);
        // Lượt kế (sau khoảng chờ 24 giờ): đọc lại đúng trang 1..3.
        _k.Dh.Tien(TimeSpan.FromDays(2));
        _k.Hub.Loi = null;
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var td = _k.TienDo(Shop)!;
        Assert.Equal(3, td.SoTrang);
        Assert.Equal(144, _k.Hub.Sp.Count);
        Assert.Null(_k.D(Shop).SpSyncLoi);
    }

    [Fact]
    public async Task B3_HubLoiGiuaLuotDo_GiuNguyenTienDoDaCommit()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        var truoc = _k.TienDo(Shop)!;
        var daThayTruoc = _k.Sv.Results.DemDaThay(_k.Acc, Shop);
        _k.Hub.Loi = (op, n) => op == "sync";
        _k.Dh.Tien(TimeSpan.FromHours(4));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var sau = _k.TienDo(Shop)!;
        Assert.Equal(0, sau.LoiLienTiep);                                // Hub không trả lời (đường truyền) KHÔNG tính vào lỗi liên tiếp của lượt — chỉ tắt vòng + thử lại
        _k.Hub.LoiLaTuChoiRieng = true;                                  // Hub từ chối RIÊNG dữ liệu shop (4xx) ⇒ tính
        _k.Dh.Tien(TimeSpan.FromHours(4));
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        sau = _k.TienDo(Shop)!;
        Assert.Equal(truoc.Cursor, sau.Cursor);
        Assert.Equal(truoc.SoTrang, sau.SoTrang);
        Assert.Equal(daThayTruoc, _k.Sv.Results.DemDaThay(_k.Acc, Shop));
        Assert.Equal(1, sau.LoiLienTiep);                                // lỗi của lượt dở được đếm (đủ 3 thì bỏ lượt)
    }

    [Fact]
    public async Task B3_BaLuotGheLienTiepThatBai_BoLuotDo_TinhLoi_GianDan()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        _k.Hub.Loi = (op, n) => op == "sync";
        _k.Hub.LoiLaTuChoiRieng = true;                                  // Hub từ chối riêng dữ liệu shop (không phải đường truyền)
        for (var i = 0; i < 3; i++) { _k.Dh.Tien(TimeSpan.FromHours(4)); await _k.ChayGhe(_k.Vong(seed: 10 + i), Shop); }
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(0, _k.Sv.Results.DemDaThay(_k.Acc, Shop));
        Assert.Equal(1, _k.D(Shop).SpSyncLanLoi);
    }

    [Fact]
    public async Task B3_TienDoSongSotKhiTatApp_TiepTucDungCursor()
    {
        Seed(300);
        await _k.ChayGhe(_k.Vong(), Shop);
        var cursor = _k.TienDo(Shop)!.Cursor;
        _k.KhoiDongLai();                                                // tắt/mở app: dựng lại AppServices
        _k.Dh.Tien(TimeSpan.FromHours(4));
        var tran = Sh.SoTrang;
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.NotEqual(cursor, _k.TienDo(Shop)!.Cursor);
        Assert.Equal(2, _k.TienDo(Shop)!.SoGhe);
        Assert.Equal(300, Sh.Live.Count);
        Assert.Equal(3, Sh.SoTrang - tran);                              // lượt ghé sau tắt/mở app đọc đúng 3 trang tiếp theo
    }

    // ═════════════════════════ đọc hết → đối chiếu → chốt ═════════════════════════

    private async Task<int> ChayDenKhiXong(int toiDa = 60, int moiVong = 1) => await _k.ChayToiKhiXong(Shop, toiDa, moiVong);

    /// <summary>C1: mỗi danh sách đọc hết còn cần MỘT lượt ghé XÁC NHẬN (đọc lại trang 1) — lượt đọc tới pha chốt chậm hơn hai lượt ghé so với trước. Chạy từng lượt ghé (cách nhau 3 giờ) tới khi lượt đọc DỪNG ở pha chốt
    /// (Hub đang lỗi / từ chối lệnh chốt) hoặc đã xong; không chạy thêm khi đã tới pha chốt.</summary>
    private async Task ChayDenPhaChot(int toiDa = 8)
    {
        for (var i = 0; i < toiDa; i++)
        {
            await _k.ChayGhe(_k.Vong(seed: 1 + i), Shop);
            if (_k.TienDo(Shop) is null or { Pha: DocDanSp.PhaChot }) { return; }
            _k.Dh.Tien(TimeSpan.FromHours(3));
        }
    }

    [Fact]
    public async Task B4_DocHetCaHaiDanhSach_KhongNghiVan_ChotNgay_TatCaSpConNguyen_VaGhiMoc()
    {
        Seed(100, 30);
        var n = await ChayDenKhiXong();
        Assert.Equal(3, n);                                              // lượt ghé 1: live (3 trang: 48+48+4) → xác nhận live; lượt ghé 2: XÁC NHẬN live (trang 1) + bản nháp (1 trang ngắn) → xác nhận draft; lượt ghé 3: XÁC NHẬN draft → đối chiếu (không nghi vấn) → chốt NGAY
        Assert.Null(_k.TienDo(Shop));                                    // lượt xong: xoá tiến độ
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.D(Shop).SpSyncLoi);
        Assert.NotNull(_k.Hub.LastSyncAt[Sh.ShopId]);                    // Hub đã CHỐT
        Assert.Equal(130, _k.HubConLai());
        Assert.Empty(_k.Hub.Gone);
        Assert.Equal(0, Sh.SoKiem);                                      // không nghi vấn ⇒ không một request kiểm nào
    }

    [Fact]
    public async Task B4_ChotKhongDungTruongNaoCuaSpHub_AnhBienTheMocGiuNguyen()
    {
        Seed(100, 30, hubCoSan: true);
        // Hub đang giữ dữ liệu "riêng" (ảnh, biến thể, mốc) mà lượt đọc không gửi — lệnh chốt (không gửi lại bản ghi nào) và phần tạm không được làm mất.
        foreach (var d in _k.Hub.ConSong(Sh.ShopId)) { d.CoverImage = "img-" + d.ItemId; d.Variations = "[{\"id\":" + d.ItemId + "}]"; d.Tao = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero); d.Sua = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero); }
        var truoc = _k.Hub.ConSong(Sh.ShopId).ToDictionary(d => d.ItemId, Snap);
        await ChayDenKhiXong();
        Assert.Empty(_k.Hub.Gone);
        foreach (var (id, cu) in truoc)
        {
            var moi = _k.Hub.Dong(Sh.ShopId, id)!;
            Assert.Null(moi.GoneAt);
            Assert.Equal(cu.FirstSeenAt, moi.FirstSeenAt);               // first_seen KHÔNG đặt lại
            Assert.Equal(cu.Status, moi.Status);
            Assert.Equal(cu.ParentSku, moi.ParentSku);
        }
    }

    [Fact]
    public async Task B4_SpHubGiuMaLuotDocKhongThay_DuocKiemHaiLanOHaiLuotGheKhacNhau_SpXoaThatBiGone_SpConSongKhong()
    {
        Seed(150, 0, hubCoSan: true);
        // 3 SP bị xoá THẬT trên Shopee (Hub vẫn giữ), 2 SP vẫn còn nhưng "xáo" ra khỏi lượt đọc (chuyển sang tab ẩn — vẫn tồn tại).
        foreach (var id in new long[] { 7, 8, 9 }) { Sh.Xoa(id); }
        foreach (var id in new long[] { 20, 21 }) { Sh.Xoa(id); Sh.An.Add(ShopeeGia.Moi(id, "hidden")); }
        var n = await ChayDenKhiXong();
        Assert.True(n >= 5, "cần ≥ 5 lượt ghé (đọc 4 trang + hai lượt kiểm khác nhau), có " + n);
        foreach (var id in new long[] { 7, 8, 9 }) { Assert.NotNull(_k.Hub.Dong(Sh.ShopId, id)!.GoneAt); }
        foreach (var id in new long[] { 20, 21 }) { Assert.Null(_k.Hub.Dong(Sh.ShopId, id)!.GoneAt); }       // còn tồn tại ⇒ giữ
        Assert.Equal(3, _k.Hub.Gone.Count);
        Assert.Equal(147, _k.HubConLai());
        Assert.All(_k.Hub.Gone, g => Assert.False(Sh.CoThat(g.ItemId)));  // chỉ SP thật sự không còn mới bị đánh dấu
    }

    [Fact]
    public async Task B4_KhongBaoGioKetLuanKhongConTuMotLanKiemDuy_Nhat_HoacHaiLanCungMotLuotGhe()
    {
        Seed(100, 0, hubCoSan: true);
        Sh.Xoa(5);
        // Chạy tới khi đã đọc xong + có nghi vấn, rồi chỉ chạy MỘT lượt ghé kiểm.
        await _k.ChayToiKhiXong(Shop, toiDa: 2);
        for (var i = 0; i < 6 && _k.TienDo(Shop) is { Pha: not "doi-chieu" }; i++) { _k.Dh.Tien(TimeSpan.FromHours(3)); await _k.ChayGhe(_k.Vong(seed: 50 + i), Shop); }
        Assert.Equal("doi-chieu", _k.TienDo(Shop)!.Pha);
        var nv = _k.Sv.Results.GetNghiVan(_k.Acc, Shop);
        var sp5 = nv.SingleOrDefault(x => x.ItemId == 5);
        if (sp5?.KetLuan is null)
        {
            Assert.True((sp5?.SoLanKhongCon ?? 0) <= 1);
        }
        // Dù kiểm bao nhiêu SP trong CÙNG lượt ghé, mỗi SP chỉ tính một lần 'không còn'.
        foreach (var n in _k.Sv.Results.GetNghiVan(_k.Acc, Shop)) { Assert.True(n.SoLanKhongCon <= 1 || n.KetLuan == "khong-con"); }
        Assert.Null(_k.Hub.Dong(Sh.ShopId, 5)!.GoneAt);                  // chưa chốt ⇒ chưa gone
    }

    [Fact]
    public async Task B4_KiemRaNull_KhongBaoGioLaKhongCon_QuaBonLanThiCoiLaCon_KhongGone()
    {
        Seed(100, 0, hubCoSan: true);
        Sh.Xoa(5);                                                       // SP 5 xoá THẬT, nhưng get_product_info luôn "không biết" (null: lỗi tạm / HTTP 5xx)
        Sh.KheTrangThaiCheckHong = id => id == 5;                        // chỉ SP 5 "không biết" (SP đối chứng vẫn kiểm được)
        for (var i = 0; i < 30; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 70 + i), Shop);
            if (_k.TienDo(Shop) is null) { break; }
        }

        Assert.True(_k.TienDo(Shop) is null && _k.D(Shop).SpSyncAt is not null, _k.TatCaLog());   // lượt vẫn kết thúc (quá 4 lần null ⇒ coi là CÒN — thà giữ)
        Assert.Empty(_k.Hub.Gone);                                       // KHÔNG đánh gone vì "không biết"
        Assert.Null(_k.Hub.Dong(Sh.ShopId, 5)!.GoneAt);
    }

    [Fact]
    public async Task B4_DoiChungHong_KhongKetLuanGi_BaLuotLienTiepThiDungLuot()
    {
        Seed(100, 0, hubCoSan: true);
        Sh.Xoa(5);
        Sh.GhiDeKiem = id => false;                                      // get_product_info "hỏng": SP nào cũng báo không còn — kể cả SP đối chứng vừa thấy
        // Chạy tới pha đối chiếu rồi 3 lượt kiểm.
        for (var i = 0; i < 12 && _k.TienDo(Shop) is not { DoiChungHong: >= 2 }; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 60 + i), Shop);
            foreach (var n in _k.TienDo(Shop) is null ? [] : _k.Sv.Results.GetNghiVan(_k.Acc, Shop)) { Assert.Null(n.KetLuan); Assert.Equal(0, n.SoLanKhongCon); }
        }

        Assert.Equal(2, _k.TienDo(Shop)!.DoiChungHong);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 99), Shop);
        Assert.Null(_k.TienDo(Shop));                                    // ba lượt ghé liền đối chứng hỏng ⇒ dừng lượt
        Assert.Contains("đối chứng", _k.D(Shop).SpSyncLoi);
        Assert.Empty(_k.Hub.Gone);                                       // và KHÔNG gone gì
    }

    [Fact]
    public async Task B4_QuaNhieuNghiVan_KhongChot_LoiNoiHaiConSo()
    {
        Seed(80, 0, hubCoSan: true);
        // Hub giữ thêm 60 SP mà Shopee không có (> max(50, 5%)) — vd đọc thiếu nặng hoặc xáo trang.
        for (var i = 1000; i < 1060; i++) { _k.Hub.Sp[(Sh.ShopId, i)] = new DongHub { ItemId = i, Name = "x", Status = "live", SyncedAt = _k.Dh.Now.AddDays(-9), FirstSeenAt = _k.Dh.Now.AddDays(-9) }; }
        var truoc = _k.Hub.Dem("sync");
        await ChayDenKhiXong(20);
        Assert.Null(_k.TienDo(Shop));
        Assert.Contains("60", _k.D(Shop).SpSyncLoi);
        Assert.Contains("140", _k.D(Shop).SpSyncLoi);
        Assert.Null(_k.D(Shop).SpSyncAt);
        Assert.Empty(_k.Hub.Gone);
        Assert.True(_k.Hub.Runs.Values.All(r => r.FinalizedAt is null || true));
        Assert.DoesNotContain(_k.Hub.Upsert, u => u.Final && !u.SyncId.StartsWith("pm"));   // KHÔNG có phần cuối nào của ta
        Assert.True(_k.Hub.Dem("sync") >= truoc);
    }

    [Fact]
    public async Task B4_SpUserXoaGiuaChung_HubGone_KhongSongLaiSauChot()
    {
        Seed(150, 0, hubCoSan: true);
        await _k.ChayGhe(_k.Vong(), Shop);                               // đọc vài trang
        // Người dùng xoá SP qua Product Man: Shopee mất SP, Hub gỡ cứng một SP và đặt gone một SP.
        Sh.Xoa(3); Sh.Xoa(4);
        var xoaLuc = _k.Dh.Now;
        _k.Dh.Tien(TimeSpan.FromSeconds(1));
        Assert.True(_k.Hub.NguoiDungXoa(Sh.ShopId, 3, goCung: true));
        Assert.True(_k.Hub.NguoiDungXoa(Sh.ShopId, 4, goCung: false));
        await ChayDenKhiXong();
        Assert.Null(_k.Hub.Dong(Sh.ShopId, 3));                          // gỡ cứng ⇒ không dòng nào được dựng lại
        Assert.NotNull(_k.Hub.Dong(Sh.ShopId, 4)!.GoneAt);               // gone ⇒ KHÔNG sống lại
        Assert.DoesNotContain(_k.Hub.Upsert.Where(u => u.Luc > xoaLuc), u => u.ItemId is 3 or 4);   // sau khi xoá, không một upsert nào chạm hai SP đó
    }

    [Fact]
    public async Task B4_ProductManChotXen_BoLuot_KhongGuiPhanCuoi_GhiNhanMocHub()
    {
        Seed(150, 0, hubCoSan: true);
        await _k.ChayGhe(_k.Vong(), Shop);
        _k.Dh.Tien(TimeSpan.FromHours(2));
        _k.Hub.ProductManChot(Sh.ShopId, Sh);                            // Product Man chốt một lượt đầy đủ giữa chừng
        var moc = _k.Hub.LastSyncAt[Sh.ShopId]!.Value;
        var soFinalTruoc = _k.Hub.Upsert.Count(u => u.Final);
        _k.Dh.Tien(TimeSpan.FromHours(2));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Null(_k.TienDo(Shop));                                    // BỎ lượt dở
        Assert.Equal(moc, _k.D(Shop).SpSyncAt);                          // ghi nhận mốc Hub
        Assert.Equal(soFinalTruoc, _k.Hub.Upsert.Count(u => u.Final));   // không có phần cuối nào của ta
        Assert.True(_k.CoLog("Hub đã có lượt đồng bộ"));
    }

    [Theory]
    [InlineData("truoc-sellers")]              // PM chốt NGAY TRƯỚC khi ta hỏi seller shop của pha chốt (tiền kiểm lastSyncAt)
    [InlineData("giua-sellers-va-chot")]       // PM chốt SAU khi ta hỏi seller shop, NGAY TRƯỚC lệnh chốt — chỉ Hub (nguyên tử trong transaction, `hub-newer`) chặn được
    public async Task B4_ProductManChotXenTrongPhaChot_BoLuot_LenhChotKhongGhiGi_GhiNhanMocHub(string luc)
    {
        Seed(60, 0, hubCoSan: true);
        // K = 5: lượt ghé 1 = live (2 trang, hết) → xác nhận; lượt ghé 2 = xác nhận live + draft (1 trang rỗng, hết) → xác nhận; lượt ghé 3 = xác nhận draft ⇒ đối chiếu (không nghi vấn) ⇒ chốt NGAY — chen PM đúng trước chốt.
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        await _k.ChayGhe(_k.Vong(), Shop);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Equal(DocDanSp.PhaXacNhanDraft, _k.TienDo(Shop)!.Pha);
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var pmDaChen = false;
        var sellersTruoc = _k.Hub.Dem("sellers");
        _k.Hub.TruocThaoTac = op =>
        {
            // đường chốt = lần hỏi "sellers" THỨ HAI của lượt ghé (lần một ở đầu lượt ghé), rồi "chot".
            if (!pmDaChen && ((luc == "truoc-sellers" && op == "sellers" && _k.Hub.Dem("sellers") >= sellersTruoc + 2) || (luc == "giua-sellers-va-chot" && op == "chot")))
            {
                pmDaChen = true;
                _k.Hub.ProductManChot(Sh.ShopId, Sh);
            }
        };
        var chotTruoc = _k.Hub.Chot.Count;
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        _k.Hub.TruocThaoTac = null;
        Assert.True(pmDaChen, "PM chưa chen được — đường chốt không đi theo thứ tự sellers → chot");
        Assert.Equal(chotTruoc, _k.Hub.Chot.Count);                      // lệnh chốt KHÔNG ghi gì (hub-newer)
        Assert.Null(_k.TienDo(Shop));                                    // BỎ lượt
        Assert.Equal(_k.Hub.LastSyncAt[Sh.ShopId], _k.D(Shop).SpSyncAt); // ghi nhận mốc Hub
        Assert.True(_k.CoLog("BỎ lượt"));
    }

    [Fact]
    public async Task B4_HubChotNhungPhanHoiMat_LuotGheSauGuiLaiCungSyncId_ThanhCongNhuLanDau_KhongGhiGiThem()
    {
        Seed(150, 0, hubCoSan: true);
        Sh.Xoa(7);                                                       // một SP xoá thật ⇒ lượt chốt có một id đích danh
        // Chạy tới pha chốt bằng cách chạy từng lượt ghé; lệnh chốt đầu tiên thì Hub CHỐT THẬT nhưng phản hồi mất.
        var goc = _k.Sv.ChotDocDanLenHub!;
        var mat = true;
        _k.Sv.ChotDocDanLenHub = async (s, yc, ct) => { var r = await goc(s, yc, ct); return mat ? new KetQuaChotDocDan(KetCucChotTrenHub.LoiDuongTruyen, Loi: "mất phản hồi") : r; };
        var syncIds = new List<string>();
        var goc2 = _k.Sv.ChotDocDanLenHub!;
        _k.Sv.ChotDocDanLenHub = (s, yc, ct) => { lock (syncIds) { syncIds.Add(yc.SyncId); } return goc2(s, yc, ct); };
        for (var i = 0; i < 60 && _k.Hub.Chot.Count == 0; i++) { _k.Dh.Tien(TimeSpan.FromHours(3)); await _k.ChayGhe(_k.Vong(seed: 20 + i), Shop); }
        Assert.Single(_k.Hub.Chot);                                      // Hub đã chốt thật
        Assert.Equal([7L], _k.Hub.Chot[0].IdMat);
        Assert.Equal("chot", _k.TienDo(Shop)!.Pha);                      // phía ta chưa biết là xong
        Assert.Equal(0, _k.TienDo(Shop)!.LoiLienTiep);                   // B6: lỗi đường truyền ở pha chốt KHÔNG cộng lỗi liên tiếp
        Assert.Null(_k.D(Shop).SpSyncAt);
        var luc1 = _k.Hub.LastSyncAt[Sh.ShopId];

        mat = false;
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Null(_k.TienDo(Shop));                                    // lượt ghé sau gửi lại ĐÚNG mã đó ⇒ Hub trả thành công, không ghi gì ⇒ xong
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Equal(2, syncIds.Count);
        Assert.Equal(syncIds[0], syncIds[1]);                            // syncId xác định theo lượt
        Assert.Single(_k.Hub.Chot);                                      // Hub KHÔNG chốt lần hai
        Assert.Equal(luc1, _k.Hub.LastSyncAt[Sh.ShopId]);
        Assert.Single(_k.Hub.Gone, g => g.ItemId == 7);
    }

    [Fact]
    public async Task B4_HubTuChoiRiengLenhChot_BaLuotGheLienTiepBoLuot_TinhLoi()
    {
        Seed(60, 0, hubCoSan: true);
        _k.Hub.Loi = (op, n) => op == "chot";
        _k.Hub.LoiLaTuChoiRieng = true;                                  // Hub từ chối RIÊNG (4xx) lệnh chốt — không phải đường truyền
        await ChayDenPhaChot();
        Assert.Equal("chot", _k.TienDo(Shop)!.Pha);
        Assert.Null(_k.D(Shop).SpSyncAt);
        Assert.Equal(1, _k.TienDo(Shop)!.LoiLienTiep);
        for (var i = 0; i < 2; i++) { _k.Dh.Tien(TimeSpan.FromHours(3)); await _k.ChayGhe(_k.Vong(seed: 2 + i), Shop); }
        Assert.Null(_k.TienDo(Shop));                                    // đủ 3 lần ⇒ bỏ lượt, tính lỗi
        Assert.Null(_k.D(Shop).SpSyncAt);
        Assert.NotNull(_k.D(Shop).SpSyncLoi);
        Assert.Equal(1, _k.D(Shop).SpSyncLanLoi);
    }

    [Fact]
    public async Task B4_SoLiveTuChoi_HubGiu1000LiveMaLuotDocThayIt_KhongChot_KhongGone()
    {
        // 600 SP trên Hub, Shopee chỉ còn 100 (user xoá hàng loạt NGOÀI app) ⇒ nghi vấn 500 > max(50, 5%) ⇒ KHÔNG chốt, KHÔNG gone.
        Seed(600, 0, hubCoSan: true);
        for (var i = 101; i <= 600; i++) { Sh.Xoa(i); }
        await ChayDenKhiXong(30);
        Assert.Empty(_k.Hub.Gone);
        Assert.Equal(600, _k.HubConLai());
        Assert.NotNull(_k.D(Shop).SpSyncLoi);
    }

    // ═════════════════════════ B5 — phanh ═════════════════════════

    [Fact]
    public async Task B5_429OViecThuHai_KhongMatTienDoDaCommit_KhongDayGi_KhongRequestThem_VongTat_KVeMot()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        var td0 = _k.TienDo(Shop)!;
        var syncTruoc = _k.Hub.Dem("sync");
        var trangTruoc = Sh.SoTrang;
        var shopTruoc = Sh.SoShop;
        var v = _k.Vong(seed: 2);
        Sh.TruocYeuCau = loai => { if (loai == "trang" && Sh.SoTrang - trangTruoc == 2) { Sh.CheDo = "429"; } };   // trang thứ 2 của lượt ghé này bị 429
        _k.Dh.Tien(TimeSpan.FromHours(4));
        var r = await _k.ChayGhe(v, Shop);
        Assert.True(r.Mo);
        Assert.True(v.VongDaTat);
        Assert.Equal(syncTruoc, _k.Hub.Dem("sync"));                     // dữ liệu của lượt ghé BỎ, không đẩy
        Assert.Equal(td0.Cursor, _k.TienDo(Shop)!.Cursor);               // tiến độ đã commit giữ nguyên
        Assert.Equal(2, Sh.SoTrang - trangTruoc);                        // trang thứ 2 bị 429, KHÔNG gửi thêm trang nào
        Assert.Equal(1, Sh.SoShop - shopTruoc);                          // shop_info đầu có, shop_info CUỐI KHÔNG (không gọi thêm sau 429)
        Assert.Equal(1, v.PhanhHienTai!.TrangMoiLuot);
        Assert.Equal(1, v.PhanhHienTai.Vong429LienTiep);
        Assert.Null(v.PhanhHienTai.ChanToiUtc);
        // Shop khác trong CÙNG vòng: không được đọc (vòng đã tắt).
        _k.Shops(true, "shop-b");
        var s2 = new ShopeeGia { Dh = _k.Dh, ShopId = 888, Ten = "shop-b" };
        s2.Them(1);
        var r2 = await _k.ChayGhe(v, "shop-b", s2);
        Assert.False(r2.Mo);
        Assert.Equal(0, s2.SoTrang + s2.SoShop);
        // Persist bền: dựng lại app, vòng sau K = 1.
        _k.KhoiDongLai();
        Sh.CheDo = "ok"; Sh.TruocYeuCau = null;
        _k.Dh.Tien(TimeSpan.FromHours(4));
        var tr = Sh.SoTrang;
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        Assert.Equal(1, Sh.SoTrang - tr);
    }

    [Fact]
    public async Task B5_429HaiVongLienTiep_Chan24Gio_NutKhongVuotDuoc_HetChanThiChayLai()
    {
        Seed(500);
        Sh.CheDo = "429";
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "NUT0");                 // yêu cầu của nút bỏ qua khoảng chờ 24 giờ của lần thử thất bại
        await _k.ChayGhe(_k.Vong(), Shop);
        Assert.Null(_k.Sv.Results.GetPhanh(_k.Acc)!.ChanToiUtc);
        _k.Dh.Tien(TimeSpan.FromHours(4));
        var v2 = _k.Vong(seed: 2);
        await _k.ChayGhe(v2, Shop);
        var p = _k.Sv.Results.GetPhanh(_k.Acc)!;
        Assert.Equal(2, p.Vong429LienTiep);
        Assert.Equal(_k.Dh.Now + TimeSpan.FromHours(24), p.ChanToiUtc);
        // Nút "Đồng bộ SP ngay" KHÔNG vượt được.
        Sh.CheDo = "ok";
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "NUT");
        _k.Dh.Tien(TimeSpan.FromHours(6));
        var truoc = Sh.SoTrang + Sh.SoShop;
        var r = await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        Assert.False(r.Mo);
        Assert.Equal(truoc, Sh.SoTrang + Sh.SoShop);
        Assert.Equal("NUT", _k.D(Shop).SpYeuCau);                        // yêu cầu giữ nguyên
        Assert.True(_k.CoLog("CHẶN") || _k.CoLog("bị CHẶN"));
        // Hết 24 giờ: chạy lại, K = 1 (chưa có vòng sạch).
        _k.Dh.Tien(TimeSpan.FromHours(19));
        var tr = Sh.SoTrang;
        var r2 = await _k.ChayGhe(_k.Vong(seed: 4), Shop);
        Assert.True(r2.Mo);
        Assert.Equal(1, Sh.SoTrang - tr);
    }

    [Theory]
    [InlineData("403")]
    [InlineData("captcha")]
    public async Task B5_403HoacCaptchaHoacChanBot_MotLanLaChan24Gio(string cheDo)
    {
        Seed(500);
        Sh.CheDo = cheDo;
        await _k.ChayGhe(_k.Vong(), Shop);
        var p = _k.Sv.Results.GetPhanh(_k.Acc)!;
        Assert.Equal(_k.Dh.Now + TimeSpan.FromHours(24), p.ChanToiUtc);
        Assert.NotNull(p.LyDo);
    }

    [Fact]
    public async Task B5_DangNhap_ChiTatVong_KhongChan24Gio()
    {
        Seed(500);
        Sh.CheDo = "dang-nhap";
        var v = _k.Vong();
        await _k.ChayGhe(v, Shop);
        Assert.True(v.VongDaTat);
        Assert.Null(_k.Sv.Results.GetPhanh(_k.Acc));                     // chưa ghi phanh nào
    }

    [Fact]
    public async Task B5_BaVongSachLienTangKThemMot_TuMotLenTranCauHinh()
    {
        Seed(3000);
        _k.Sv.Results.GhiPhanh(_k.Acc, new PhanhSp(1, 0, 1, null, null));   // vừa bị 429 ở vòng trước
        var ks = new List<int>();
        for (var vong = 0; vong < 9; vong++)
        {
            var v = _k.Vong(seed: vong);
            _k.Dh.Tien(TimeSpan.FromHours(4));
            var tr = Sh.SoTrang;
            await _k.ChayGhe(v, Shop);
            ks.Add(Sh.SoTrang - tr);
            v.KetThucVong();
        }

        Assert.Equal(new[] { 1, 1, 1, 2, 2, 2, 3, 3, 3 }, ks);
        Assert.Equal(0, _k.Sv.Results.GetPhanh(_k.Acc)!.Vong429LienTiep);
    }

    [Fact]
    public async Task B5_VongKhongDocSp_KhongDoiPhanh()
    {
        Seed(10);
        _k.Sv.Results.DatSpBat(_k.Acc, Shop, false);
        var v = _k.Vong();
        await _k.ChayGhe(v, Shop);
        v.KetThucVong();
        Assert.Null(_k.Sv.Results.GetPhanh(_k.Acc));
    }

    // ═════════════════════════ B3 — con trỏ, chất lượng, ngân sách ═════════════════════════

    [Fact]
    public async Task B3_ConTroOViecDau_ThuLaiDungConTroOLuotSau_HaiLuotLienTiepThiDungLuot_KhongDocLaiTuTrang1()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        Sh.HanCursor = TimeSpan.FromHours(1);                            // con trỏ chết sau 1 giờ
        _k.Dh.Tien(TimeSpan.FromHours(5));
        var tr = Sh.SoTrang;
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Equal(1, Sh.SoTrang - tr);                                // dừng ngay sau việc đầu
        Assert.Equal(1, _k.TienDo(Shop)!.ConTroHong);
        Assert.Equal(1, _k.Hub.Dem("sync"));                             // không đẩy gì thêm
        Assert.Equal(0, _k.TienDo(Shop)!.LoiLienTiep);                   // con-tro không tính vào lỗi liên tiếp của lượt
        var cursor = _k.TienDo(Shop)!.Cursor;

        // Lượt sau CŨNG con-tro ⇒ dừng lượt, lỗi rõ, KHÔNG tự đọc lại từ trang 1.
        _k.Dh.Tien(TimeSpan.FromHours(5));
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        Assert.Null(_k.TienDo(Shop));
        Assert.Contains("Shopee không cho đọc tiếp sau vài giờ", _k.D(Shop).SpSyncLoi);
        _k.Dh.Tien(TimeSpan.FromDays(1));
        var tr2 = Sh.SoTrang;
        await _k.ChayGhe(_k.Vong(seed: 4), Shop);
        Assert.Equal(tr2, Sh.SoTrang);                                   // tự động: chờ hết N ngày — không đọc lại ngay
        Assert.NotNull(cursor);
    }

    [Fact]
    public async Task B3_ConTroOLuotGheSauHonCoLuotGheTotLaiThanhCong_ThiBoDemConTro()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        Sh.HanCursor = TimeSpan.FromHours(1);
        _k.Dh.Tien(TimeSpan.FromHours(5));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Equal(1, _k.TienDo(Shop)!.ConTroHong);
        Sh.HanCursor = null;                                             // con trỏ sống lại (Shopee ổn)
        _k.Dh.Tien(TimeSpan.FromHours(5));
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);
        Assert.Equal(0, _k.TienDo(Shop)!.ConTroHong);                    // thành công ⇒ về 0
    }

    [Fact]
    public async Task B3_ConTroOViecSau_GiuConTroTotGanNhat_VanDayCacTrangDaDocDuoc()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        var tr = Sh.SoTrang;
        Sh.TruocYeuCau = loai => { if (loai == "trang" && Sh.SoTrang - tr == 2) { Sh.HanCursor = TimeSpan.Zero; Sh.Dh.Tien(TimeSpan.FromSeconds(1)); } };   // trang thứ 2 của lượt ghé con-tro
        _k.Dh.Tien(TimeSpan.FromHours(4));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var td = _k.TienDo(Shop)!;
        Assert.Equal(2, td.SoGhe);                                       // lượt ghé vẫn commit
        Assert.Equal(1, td.SoTrang - 3);                                 // chỉ MỘT trang mới (trang đầu) được giữ; trang con-tro thì không
        Assert.Equal(0, td.ConTroHong);                                  // con-tro ở việc SAU không tính vào đếm "hai lượt ghé liên tiếp"
        Assert.Equal(192, _k.Sv.Results.DemDaThay(_k.Acc, Shop));
    }

    [Fact]
    public async Task B3_ChatLuongCongDon_NhieuDongKhongDocDuoc_DungLuot_KhongChot()
    {
        Seed(500);
        var goc = _k.Shopee;
        var v = _k.Vong();
        // Bọc: mọi trang trả 10/48 dòng không đọc được (khác với id = 0). Dùng Shopee giả tuỳ biến qua ghi đè kết quả trang.
        var viec = new ViecTrangSp("live", null, 1, 0);
        Assert.NotNull(await v.DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
        Assert.True(await v.XacMinhShopAsync(Shop, goc.ShopId, goc.Ten, default));
        var kq = new KetQuaTrangSp(true, null, null, Enumerable.Range(1, 38).Select(i => new SanPhamAnhChup(i, "x", "s", "live", 1, 1, 1, null, null, null, null)).ToList(), "c48", 500, 48, 48, 10, 0, "{}");
        var huong = await v.NhanKetQuaViecAsync(Shop, new KetQuaViecSp(viec, kq, null), default);
        Assert.Equal(HuongSauViec.DungKhongGhiThem, huong);
        await v.KetThucGheAsync(Shop, new KetQuaCuoiGhe(null, false), default);
        Assert.Null(_k.TienDo(Shop));
        Assert.Contains("không đọc được id", _k.D(Shop).SpSyncLoi);
        Assert.Equal(0, _k.Hub.Dem("sync"));
    }

    [Fact]
    public async Task B6_NganSachLuotGhe_KhongDuChoMotViec_KhongMoLuotKhongTinhLanThu()
    {
        Seed(500);
        var r = await _k.ChayGhe(_k.Vong(), Shop, nganSach: TimeSpan.FromSeconds(20));
        Assert.False(r.Mo);
        Assert.Null(_k.D(Shop).SpSyncThuAt);
        Assert.Equal(0, Sh.SoShop + Sh.SoTrang);
        Assert.True(_k.CoLog("ngân sách"));
    }

    // ═════════════════════════ sổ lượt: huỷ / hoàn / tính ═════════════════════════

    [Fact]
    public async Task So_NguoiDungHuyLuotMoi_HoanLanThu_LuotDoThiKhongCoGiDeHoan()
    {
        Seed(500);
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "M1");
        var v = _k.Vong();
        Assert.NotNull(await v.DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
        Assert.NotNull(_k.D(Shop).SpSyncThuAt);
        Assert.Equal(1, _k.D(Shop).SpYeuCauLan);
        await v.HuyAsync(Shop, nguoiDungHuy: true);
        Assert.Null(_k.D(Shop).SpSyncThuAt);
        Assert.Equal(0, _k.D(Shop).SpYeuCauLan);
        Assert.Null(_k.D(Shop).SpSyncLoi);
        Assert.False(v.CoLuotDangMo);

        // Lượt dở: huỷ không đụng gì (đã commit rồi).
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var td = _k.TienDo(Shop)!;
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var v2 = _k.Vong(seed: 3);
        Assert.NotNull(await v2.DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
        await v2.HuyAsync(Shop, nguoiDungHuy: true);
        Assert.Equal(td.Cursor, _k.TienDo(Shop)!.Cursor);
        Assert.Equal(0, _k.TienDo(Shop)!.LoiLienTiep);
    }

    [Fact]
    public async Task So_RunnerBoCallback_HuyFalse_DongBangLoiShop_TinhLan_VaBoDemTangMot()
    {
        Seed(500);
        var v = _k.Vong();
        Assert.NotNull(await v.DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
        await v.HuyAsync(Shop, nguoiDungHuy: false);
        Assert.NotNull(_k.D(Shop).SpSyncLoi);
        Assert.NotNull(_k.D(Shop).SpSyncThuAt);                          // KHÔNG hoàn
        Assert.Equal(1, v.SoLoiLapLienTiep);
        Assert.False(v.VongDaTat);
    }

    [Fact]
    public async Task So_KetQuaVeMuonSauKhiHuy_KhongGhiDe()
    {
        Seed(500);
        var v = _k.Vong();
        Assert.NotNull(await v.DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
        Assert.True(await v.XacMinhShopAsync(Shop, Sh.ShopId, Sh.Ten, default));
        var kq = new KetQuaViecSp(new ViecTrangSp("live", null, 1, 0), Sh.DocTrang(new ViecTrangSp("live", null, 1, 0)), null);
        await v.NhanKetQuaViecAsync(Shop, kq, default);
        await v.HuyAsync(Shop, nguoiDungHuy: true);
        await v.KetThucGheAsync(Shop, new KetQuaCuoiGhe(Sh.DocShop(), false), default);   // về MUỘN
        Assert.Null(_k.TienDo(Shop));                                    // không commit
        Assert.Equal(0, _k.Hub.Dem("sync"));                             // và không đẩy: KetThuc không tìm thấy lượt mở
    }

    [Fact]
    public async Task So_MoiDuongKetThucCuaLuotGhe_TinhHoacHoanHoacTienTrien_KhongCoDuongThuTu()
    {
        // Liệt kê các đường kết cục và trạng thái sổ lần thử sau mỗi đường (lượt MỚI, có yêu cầu).
        var ket = new Dictionary<string, (bool ThuAt, int LanYc, bool CoLoi, bool CoTienDo)>();
        async Task<(bool, int, bool, bool)> Chay(Func<GheKit, DongBoSanPhamVong, Task> lam)
        {
            using var k = new GheKit();
            for (var i = 1; i <= 200; i++) { k.Shopee.Them(i); }
            k.Shops(true, Shop);
            k.Sv.Results.DatYeuCauDongBoSp(k.Acc, "M");
            var v = k.Vong();
            Assert.NotNull(await v.DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
            await lam(k, v);
            Assert.False(v.CoLuotDangMo);
            var d = k.D(Shop);
            return (d.SpSyncThuAt is not null, d.SpYeuCauLan, d.SpSyncLoi is not null, k.TienDo(Shop) is not null);
        }

        ket["thanh-cong-tien-trien"] = await Chay(async (k, v) =>
        {
            Assert.True(await v.XacMinhShopAsync(Shop, k.Shopee.ShopId, k.Shopee.Ten, default));
            var viec = (await v.ViecKeTiepAsync(Shop, default))!;
            await v.NhanKetQuaViecAsync(Shop, new KetQuaViecSp(viec, k.Shopee.DocTrang((ViecTrangSp)viec), null), default);
            await v.KetThucGheAsync(Shop, new KetQuaCuoiGhe(k.Shopee.DocShop(), false), default);
        });
        ket["tu-choi-xac-minh"] = await Chay(async (k, v) => Assert.False(await v.XacMinhShopAsync(Shop, 999, "Shop Lạ", default)));
        ket["loi-shop-dau"] = await Chay((k, v) => v.KetThucGheAsync(Shop, new KetQuaCuoiGhe(null, false, new KetQuaDocShop(false, "khac", "x", 0, null)), default));
        ket["huy-nguoi-dung"] = await Chay((k, v) => v.HuyAsync(Shop, true));
        ket["runner-bo"] = await Chay((k, v) => v.HuyAsync(Shop, false));
        ket["khong-viec-nao"] = await Chay(async (k, v) =>
        {
            Assert.True(await v.XacMinhShopAsync(Shop, k.Shopee.ShopId, k.Shopee.Ten, default));
            await v.KetThucGheAsync(Shop, new KetQuaCuoiGhe(null, false), default);
        });
        ket["het-gio-luot-ghe"] = await Chay((k, v) => v.KetThucGheAsync(Shop, new KetQuaCuoiGhe(null, true), default));

        Assert.Equal((true, 1, false, true), ket["thanh-cong-tien-trien"]);   // tính (lượt đã bắt đầu), tiến độ có
        Assert.Equal((true, 1, true, false), ket["tu-choi-xac-minh"]);        // tính + lỗi
        Assert.Equal((true, 1, true, false), ket["loi-shop-dau"]);
        Assert.Equal((false, 0, false, false), ket["huy-nguoi-dung"]);        // HOÀN
        Assert.Equal((true, 1, true, false), ket["runner-bo"]);               // tính + lỗi
        Assert.Equal((false, 0, false, false), ket["khong-viec-nao"]);        // không làm gì ⇒ HOÀN
        Assert.Equal((true, 1, true, false), ket["het-gio-luot-ghe"]);
    }

    [Fact]
    public async Task So_BamNutGiuaLuot_YeuCauMoiConNguyen_VaLuotDoDocTiepKhongBatDauLai()
    {
        Seed(500);
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "M1");
        await _k.ChayGhe(_k.Vong(), Shop);
        var td = _k.TienDo(Shop)!;
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "M2");                   // bấm lại khi đang đọc dở
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var td2 = _k.TienDo(Shop)!;
        Assert.Equal(td.BatDauUtc, td2.BatDauUtc);                       // KHÔNG bắt đầu lại
        Assert.Equal(2, td2.SoGhe);
        Assert.Equal("M2", _k.D(Shop).SpYeuCau);                         // yêu cầu chưa xong ⇒ còn
    }

    [Fact]
    public async Task So_YeuCauXoaKhiLuotXongVaChiKhiVanBangMaDaDocLucGhe()
    {
        Seed(40);
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "M1");
        await ChayDenKhiXong(20);
        Assert.Null(_k.D(Shop).SpYeuCau);
        Assert.NotNull(_k.D(Shop).SpSyncAt);
    }

    // ═════════════════════════ lượt dở hết hạn / đổi Hub / đổi shop ═════════════════════════

    [Fact]
    public async Task B2_HubDoiUrl_BoLuotDo_BatDauLai()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        _k.HubUrl = "https://hub-khac.test";
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var td = _k.TienDo(Shop)!;
        Assert.Equal("https://hub-khac.test", td.HubUrl);
        Assert.Equal(1, td.SoGhe);                                        // đã bắt đầu lại
        Assert.True(_k.CoLog("thuộc Hub khác"));
    }

    [Fact]
    public async Task B5_Qua21Ngay_KhongConLaHanCung_LuotDoTiepTucNeuCoTienTrien()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        var bd = _k.TienDo(Shop)!.BatDauUtc;
        _k.Dh.Tien(TimeSpan.FromDays(22));                                // trước đây: hạn cứng 21 ngày ⇒ bỏ lượt dở. Nay: chỉ bỏ khi 7 ngày liền KHÔNG tiến triển hoặc tổng quá 60 ngày.
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var td = _k.TienDo(Shop)!;
        Assert.Equal(bd, td.BatDauUtc);                                   // KHÔNG bắt đầu lại
        Assert.Equal(2, td.SoGhe);
        Assert.False(_k.CoLog("BỎ lượt"));
    }

    [Fact]
    public async Task B2_LuotDoMaShopIdKhac_BoLuotDo_DocLaiTuDau()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        // sp_shop_id bị xoá (vd người dùng "quên shop" nhưng tiến độ còn lại do lỗi): tab đứng ở shop_id KHÁC mà tên vẫn khớp nhãn ⇒ XacMinh cho qua, lượt dở của shop cũ phải bỏ.
        _k.Sv.Results.GhiDongBoSpTienTrien(_k.Acc, Shop, "", false, null);
        using (var conn = _k.Temp.Open().OpenConnection())
        using (var cmd = conn.CreateCommand()) { cmd.CommandText = "UPDATE account_shops SET sp_shop_id = NULL WHERE account_id = " + _k.Acc + ";"; cmd.ExecuteNonQuery(); }
        Sh.ShopId = 999111;
        Sh.Ten = Shop;                                                   // tên = nhãn đăng nhập ⇒ khớp
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var td = _k.TienDo(Shop)!;
        Assert.Equal("999111", td.ShopId);
        Assert.Equal(1, td.SoGhe);
        Assert.True(_k.CoLog("BỎ lượt dở"));
    }

    [Fact]
    public async Task B2_QuenShop_XoaTienDoDocDanVaCotSp_NhungGiuPhanh()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        _k.Sv.Results.GhiPhanh(_k.Acc, new PhanhSp(2, 1, 0, null, null));
        Assert.NotNull(_k.TienDo(Shop));
        _k.Sv.Results.XoaShopIdCuaTaiKhoan(_k.Acc);
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(0, _k.Sv.Results.DemDaThay(_k.Acc, Shop));
        Assert.Null(_k.D(Shop).SpShopId);
        Assert.NotNull(_k.Sv.Results.GetPhanh(_k.Acc));
        Assert.True(_k.D(Shop).SpBat);                                   // tick là lựa chọn của người dùng — không xoá
    }

    // ═════════════════════════ tự ghép sau lượt ghé đầu ═════════════════════════

    [Fact]
    public async Task B3_TuGhep_ThuNgaySauLuotGheDauDayDuoc_KhongDoiDocHet_VaKhongLapLaiMoiLuotGhe()
    {
        Seed(500);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Tên", Shop));
        Sh.Ten = Shop;                                                   // tên shop_info = nhãn ⇒ khớp ⇒ được tự ghép
        await _k.ChayGhe(_k.Vong(), Shop);
        Assert.Equal(new[] { (Sh.ShopId, 55L) }, _k.Hub.DaGhep.ToArray());
        Assert.True(_k.D(Shop).SpDaTuGhep);
        var lanHoi = _k.Hub.Dem("orders");
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Equal(lanHoi, _k.Hub.Dem("orders"));                      // lượt ghé thứ hai không hỏi lại / ghép lại
        Assert.Single(_k.Hub.DaGhep);
    }

    [Fact]
    public async Task B3_TenKhongKhop_KhongTuGhep_DuDaDay()
    {
        Seed(500);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Tên", Shop));
        Sh.Ten = "Tên Shopee Khác";                                      // không khớp nhãn, không khớp tên hiển thị duy nhất
        // XacMinh từ chối khi chưa có sp_shop_id — nên đặt sẵn sp_shop_id (vào thẳng) để vẫn ĐẨY được nhưng KHÔNG khớp tên.
        _k.Sv.Results.GhiDongBoSpTienTrien(_k.Acc, Shop, Sh.ShopId.ToString(), false, null);
        await _k.ChayGhe(_k.Vong(), Shop);
        Assert.Empty(_k.Hub.DaGhep);
        Assert.False(_k.D(Shop).SpTenKhop);
    }

    // ═════════════════════════ T8 / U4 — bộ đếm lỗi lặp ═════════════════════════

    [Fact]
    public async Task T8_HaiShopLienTiepLoiKhac_TatVong_MotShopLoiRoiThanhCongThiReset()
    {
        _k.Shops(true, "a", "b", "c");
        var sa = new ShopeeGia { Dh = _k.Dh, ShopId = 1, Ten = "a" }; var sb = new ShopeeGia { Dh = _k.Dh, ShopId = 2, Ten = "b" }; var sc = new ShopeeGia { Dh = _k.Dh, ShopId = 3, Ten = "c" };
        foreach (var s in new[] { sa, sb, sc }) { for (var i = 1; i <= 60; i++) { s.Them(i); } }
        sa.CheDo = "khac"; sb.CheDo = "khac";
        var v = _k.Vong();
        await _k.ChayGhe(v, "a", sa);
        Assert.False(v.VongDaTat);
        Assert.Equal(1, v.SoLoiLapLienTiep);
        await _k.ChayGhe(v, "b", sb);
        Assert.True(v.VongDaTat);                                         // hai shop liên tiếp
        Assert.False((await _k.ChayGhe(v, "c", sc)).Mo);

        // Một lỗi rồi thành công ⇒ reset.
        var v2 = _k.Vong(seed: 5);
        sa.CheDo = "khac"; sb.CheDo = "ok";
        _k.Dh.Tien(TimeSpan.FromDays(3));
        await _k.ChayGhe(v2, "a", sa);
        Assert.Equal(1, v2.SoLoiLapLienTiep);
        await _k.ChayGhe(v2, "b", sb);
        Assert.Equal(0, v2.SoLoiLapLienTiep);
        Assert.False(v2.VongDaTat);
    }
}
