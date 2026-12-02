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
/// <b>VÒNG SỬA 1 — PHẦN B</b> của "đọc dần SP" (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md, mục 7): chốt bằng LỆNH CHỐT RIÊNG của Hub (B1), <c>observedAt</c> của phần tạm (B2), kiểm ĐỦ danh sách (B3), kiểm
/// "không còn" hai câu <c>is_draft</c> + đối chứng trước / sau (B4), hạn theo tiến triển (B5), lỗi đường truyền ở pha chốt không cộng lỗi liên tiếp (B6) và các ca A/B/C/D/E/E2/G/I/J/K/L của phản biện đợt đầu dựng lại thành test XANH.
/// Chạy trên DB thật + Hub giả mô phỏng ĐÚNG SQL của <c>ProductDb.SellerShops.cs</c> (kể cả lệnh chốt và <c>observedAt</c>) + Seller Centre giả có phân trang và xét <c>is_draft</c>.
/// </summary>
public class DocDanVongSuaBAppTests : IDisposable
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

    private Task<int> ChayDenKhiXong(int toiDa = 60, int moiVong = 1, Action<int>? sauMoiGhe = null) => _k.ChayToiKhiXong(Shop, toiDa, moiVong, sauMoiGhe);

    /// <summary>C1: mỗi danh sách đọc hết còn cần MỘT lượt ghé XÁC NHẬN (đọc lại trang 1) — chạy từng lượt ghé (cách nhau 3 giờ) tới khi lượt đọc DỪNG ở pha chốt (Hub đang lỗi / chưa hỗ trợ lệnh chốt) hoặc đã xong.</summary>
    private async Task ChayDenPhaChot(int toiDa = 8)
    {
        for (var i = 0; i < toiDa; i++)
        {
            await _k.ChayGhe(_k.Vong(seed: 1 + i), Shop);
            if (_k.TienDo(Shop) is null or { Pha: DocDanSp.PhaChot }) { return; }
            _k.Dh.Tien(TimeSpan.FromHours(3));
        }
    }

    // ═════════════════════════ B1 — lệnh chốt riêng ═════════════════════════

    [Fact]
    public async Task B1_ChotGuiDungIdKhongConDaKiemHaiLuot_AsOfLaBatDauLuot_KhongPhanCuoi_KhongChamLaiBanGhiNao()
    {
        Seed(150, 0, hubCoSan: true);
        foreach (var id in new long[] { 7, 8, 9 }) { Sh.Xoa(id); }                                        // xoá THẬT
        foreach (var id in new long[] { 20, 21 }) { Sh.Xoa(id); Sh.An.Add(ShopeeGia.Moi(id, "hidden")); }   // vẫn tồn tại (ẩn) ⇒ nghi vấn nhưng kết luận 'còn'
        DateTime? batDau = null;
        var upsertTruocChot = -1;
        _k.Hub.TruocKhiChotCoHieuLuc = (_, _, _) => upsertTruocChot = _k.Hub.Upsert.Count;
        await ChayDenKhiXong(sauMoiGhe: _ => batDau ??= _k.TienDo(Shop)?.BatDauUtc);

        var chot = Assert.Single(_k.Hub.Chot);
        Assert.Equal(new long[] { 7, 8, 9 }, chot.IdYeuCau.OrderBy(x => x).ToArray());                    // CHỈ id đã kiểm không còn — 20, 21 ('còn') và mọi SP khác không có mặt
        Assert.Equal(new long[] { 7, 8, 9 }, chot.IdMat.OrderBy(x => x).ToArray());
        Assert.NotNull(batDau);
        Assert.InRange((chot.AsOf - batDau!.Value).TotalMilliseconds, 0, 500);                              // asOf Hub tự tính (now − tuổi) = lúc lượt đọc BẮT ĐẦU + độ trễ mạng của lệnh chốt (D2: Hub giả trễ 20–420 ms)
        Assert.Equal(chot.AsOf, _k.Hub.LastSyncAt[Sh.ShopId]);                                              // last_sync_at = asOf, KHÔNG phải lúc chốt
        Assert.True(chot.AsOf < chot.Luc);
        Assert.Equal(upsertTruocChot, _k.Hub.Upsert.Count);                                                // lệnh chốt KHÔNG gửi lại bản ghi nào (không "chạm")
        Assert.DoesNotContain(_k.Hub.Upsert, u => u.Final && !u.SyncId.StartsWith("pm", StringComparison.Ordinal));   // không còn phần cuối final:true của ta
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(147, _k.HubConLai());
    }

    [Fact]
    public async Task B1_ShopKhongCoSpNaoTrenHub_PhanTamRongTaoDongShop_RoiChotLaiMotLan()
    {
        Seed(0);                                                                                           // shop 0 SP: không phần tạm nào ⇒ Hub chưa có dòng seller_shops
        var sync = new List<PhanDaySanPham>();
        var goc = _k.Sv.DaySanPhamLenHub!;
        _k.Sv.DaySanPhamLenHub = (s, p, ct) => { lock (sync) { sync.Add(p); } return goc(s, p, ct); };
        var chotGoi = 0;
        var gocChot = _k.Sv.ChotDocDanLenHub!;
        _k.Sv.ChotDocDanLenHub = (s, yc, ct) => { chotGoi++; return gocChot(s, yc, ct); };

        await ChayDenKhiXong(10);

        Assert.NotNull(_k.D(Shop).SpSyncAt);                                                               // chốt được dù shop rỗng
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(2, chotGoi);                                                                          // shop-unknown rồi chốt lại ĐÚNG một lần
        var rong = Assert.Single(sync);
        Assert.Empty(rong.Items);                                                                          // phần tạm RỖNG tạo dòng shop
        Assert.False(rong.Final);
        Assert.Single(_k.Hub.Chot);
        Assert.Empty(_k.Hub.Gone);
    }

    // ═════════════════════════ H5 — Hub chưa hỗ trợ lệnh chốt ═════════════════════════

    [Theory]
    [InlineData(true)]     // Hub CŨ: lệnh chốt 404 không kèm mã lỗi
    [InlineData(false)]    // máy chưa rót hook chốt
    public async Task H5_HubChuaHoTroChot_KhongChot_KhongTinhLoiLuot_GiuTienDo_LogRo_HubCoRoiThiXong(bool hubCu)
    {
        Seed(60, 0, hubCoSan: true);
        var hook = _k.Sv.ChotDocDanLenHub;
        if (hubCu) { _k.Hub.ChotChuaHoTro = true; } else { _k.Sv.ChotDocDanLenHub = null; }

        await _k.ChayGhe(_k.Vong(), Shop);
        for (var i = 0; i < 5; i++) { _k.Dh.Tien(TimeSpan.FromHours(4)); await _k.ChayGhe(_k.Vong(seed: 3 + i), Shop); }

        var td = _k.TienDo(Shop)!;
        Assert.Equal(DocDanSp.PhaChot, td.Pha);                                                            // GIỮ tiến độ (đã đọc xong + đối chiếu xong)
        Assert.Equal(0, td.LoiLienTiep);                                                                   // KHÔNG tính lỗi lượt (T4 / H5)
        Assert.Equal(0, _k.D(Shop).SpSyncLanLoi);                                                          // không giãn lịch
        Assert.Null(_k.D(Shop).SpSyncAt);                                                                  // KHÔNG chốt
        Assert.Empty(_k.Hub.Chot);
        Assert.Empty(_k.Hub.Gone);
        Assert.Contains("chưa hỗ trợ", _k.D(Shop).SpSyncLoi, StringComparison.OrdinalIgnoreCase);          // người dùng thấy lý do
        Assert.True(_k.CoLog("chưa hỗ trợ"));

        // Hub được cập nhật ⇒ lượt ghé kế chốt xong, không đọc lại Shopee.
        _k.Hub.ChotChuaHoTro = false;
        _k.Sv.ChotDocDanLenHub = hook;
        var trang = Sh.SoTrang;
        _k.Dh.Tien(TimeSpan.FromHours(4));
        await _k.ChayGhe(_k.Vong(seed: 50), Shop);
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Equal(trang, Sh.SoTrang);
        Assert.Single(_k.Hub.Chot);
    }

    // ═════════════════════════ B2 — observedAt ═════════════════════════

    [Fact]
    public async Task B2_PhanTamMangTuoiQuanSat_LaLucChonViecDocTrangDauTien_KhongMuonHonRequestDauTien_KhongDoiTheoTrangSau()
    {
        Seed(500);
        var phan = new List<PhanDaySanPham>();
        var guiLuc = new List<DateTime>();
        var goc = _k.Sv.DaySanPhamLenHub!;
        _k.Sv.DaySanPhamLenHub = (s, p, ct) => { lock (phan) { phan.Add(p); guiLuc.Add(_k.Dh.Now); } return goc(s, p, ct); };
        var t0 = _k.Dh.Now;
        await _k.ChayGhe(_k.Vong(), Shop);

        var p0 = Assert.Single(phan);
        Assert.NotNull(p0.TuoiQuanSatMs);
        var obs = guiLuc[0] - TimeSpan.FromMilliseconds(p0.TuoiQuanSatMs!.Value);                          // observedAt Hub tự tính = lúc gửi − tuổi
        var trang = Sh.MocYeuCau.Skip(1).First();                                                          // [0] = shop_info đầu; [1] = request trang ĐẦU TIÊN
        Assert.True(obs <= trang, $"observedAt {obs:HH:mm:ss.fff} phải ≤ lúc request trang đầu {trang:HH:mm:ss.fff}");
        Assert.True(obs >= t0);
        Assert.True(trang - obs <= TimeSpan.FromSeconds(30), "observedAt không được sớm hơn quá nhiều so với lúc đọc thật");
        Assert.True(Sh.MocYeuCau[^2] > obs);                                                               // trang thứ 3 đọc SAU observedAt — mốc không bị đẩy theo trang sau (lấy trang SỚM NHẤT)
    }

    /// <summary>Ca D / I của phản biện: người dùng xoá SP qua Product Man GIỮA lúc ta đọc và lúc ta đẩy phần tạm — Hub (nhờ observedAt) bỏ qua, SP KHÔNG sống lại.</summary>
    [Theory]
    [InlineData(true)]     // Hub gỡ CỨNG dòng (yêu cầu xoá đã kết thúc)
    [InlineData(false)]    // Hub đánh gone
    public async Task B2_D_XoaGiuaLucDocVaLucDay_HubBoQua_SpKhongSongLai(bool goCung)
    {
        Seed(100, 0, hubCoSan: true);
        var daXoa = false;
        var dem0 = _k.Hub.Dem("sync");                                                                      // PM chốt lúc dựng dữ liệu nền cũng đếm vào "sync"
        _k.Hub.NguoiDungDaXoaLuc = id => id == 7 && daXoa ? _k.Dh.Now : null;
        _k.Hub.TruocThaoTac = op =>
        {
            if (!daXoa && op == "sync" && _k.Hub.Dem("sync") == dem0 + 1)
            {
                daXoa = true;                                                                              // đã đọc (SP 7 nằm trong trang 1), CHƯA đẩy
                Sh.Xoa(7);
                _k.Hub.NguoiDungXoa(Sh.ShopId, 7, goCung);
            }
        };
        _k.Dh.Tien(TimeSpan.FromSeconds(1));
        await ChayDenKhiXong(20);

        Assert.True(daXoa);
        var d = _k.Hub.Dong(Sh.ShopId, 7);
        Assert.True(d is null || d.GoneAt is not null, "SP đã xoá SỐNG LẠI");
        Assert.Empty(_k.Hub.ViPhamSongLaiChat);
        Assert.Empty(_k.Hub.CuaSoHo);                                                                      // cửa sổ hở cũ đã đóng
        Assert.True(_k.Hub.DaBoQuaTong >= 1);
        Assert.True(_k.CoLog("BỎ QUA"));
        Assert.NotNull(_k.D(Shop).SpSyncAt);                                                               // lượt vẫn kết thúc bình thường
    }

    [Fact]
    public async Task B2_I_XoaGiuaDocVaDayTam_SpMotKhongSongLai_LuotKhongChotThanhCongGiaTao()
    {
        Seed(400, 0, hubCoSan: true);
        var xong = false;
        _k.Hub.NguoiDungDaXoaLuc = id => id == 5 && xong ? _k.Dh.Now : null;
        Sh.TruocYeuCau = op =>
        {
            if (!xong && op == "trang" && Sh.SoTrang == 2)
            {
                xong = true;
                Sh.Xoa(5);
                _k.Hub.NguoiDungXoa(Sh.ShopId, 5, true);
            }
        };
        _k.Dh.Tien(TimeSpan.FromDays(15));
        await ChayDenKhiXong(30);
        var d = _k.Hub.Dong(Sh.ShopId, 5);
        Assert.True(xong);
        Assert.True(d is null || d.GoneAt is not null, "SP đã xoá sống lại");
        Assert.Empty(_k.Hub.ViPhamSongLaiChat);
    }

    // ═════════════════════════ B3 — kiểm ĐỦ danh sách ═════════════════════════

    /// <summary>Ca A của phản biện: Shopee trả danh sách CỤT ở trang 4 (chỉ còn 144 SP rồi hết) — trước sửa: tưởng đã đọc hết và chốt; nay: so với total ⇒ đọc lại, lần hai đủ thì chốt, không SP nào bị mất.</summary>
    [Fact]
    public async Task B3_A_TrangCut_DocLaiDanhSach_LanHaiDu_ChotBinhThuong_KhongSpNaoBiMat()
    {
        Seed(1000, 0, hubCoSan: true);
        List<SpGia>? giu = null;
        Sh.TruocYeuCau = op =>
        {
            if (op == "trang" && Sh.SoTrang == 4 && giu is null) { giu = Sh.Live.ToList(); Sh.Live.RemoveRange(144, Sh.Live.Count - 144); }   // đúng MỘT lần: trang 4 thấy danh sách cụt
            else if (giu is not null && (op != "trang" || Sh.SoTrang > 4)) { Sh.Live.Clear(); Sh.Live.AddRange(giu); giu = null; }
        };

        await ChayDenKhiXong(80);

        Assert.True(_k.CoLog("ĐỌC LẠI danh sách"), _k.TatCaLog());
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(1000, _k.HubConLai());
        Assert.Empty(_k.Hub.Gone);
    }

    [Fact]
    public async Task B3_A2_DanhSachCutHaiLan_KhongChot_BoLuot_LoiNoiDocDuocXTrenY()
    {
        Seed(1000, 0, hubCoSan: true);
        Sh.TruocYeuCau = op =>
        {
            // Cứ tới trang thứ 4 của MỖI lần đọc là danh sách cụt còn 144 SP (Shopee xáo / lỗi dai dẳng): hai lần đọc đều thiếu.
            if (op == "trang" && Sh.Live.Count == 1000 && (Sh.SoTrang % 7 == 4)) { Sh.Live.RemoveRange(144, Sh.Live.Count - 144); }
        };
        for (var i = 0; i < 80 && _k.D(Shop).SpSyncLoi?.Contains("chỉ thấy") != true; i++) { _k.Dh.Tien(TimeSpan.FromMinutes(20)); await _k.ChayGhe(_k.Vong(seed: 100 + i), Shop); }

        Assert.Null(_k.TienDo(Shop));                                                                       // bỏ lượt
        Assert.Null(_k.D(Shop).SpSyncAt);                                                                   // KHÔNG chốt
        Assert.Contains("chỉ thấy", _k.D(Shop).SpSyncLoi);
        Assert.Contains("/", _k.D(Shop).SpSyncLoi);
        Assert.Empty(_k.Hub.Chot);
        Assert.Empty(_k.Hub.Gone);
    }

    [Fact]
    public async Task B3_DocLaiGiuIdDaThay_TienDoLanDocHai_CursorVeDau()
    {
        Seed(1000, 0, hubCoSan: true);
        var cut = false;
        Sh.TruocYeuCau = op =>
        {
            if (!cut && op == "trang" && Sh.SoTrang == 4) { cut = true; Sh.Live.RemoveRange(144, Sh.Live.Count - 144); }
            else if (cut && op == "trang" && Sh.SoTrang > 4 && Sh.Live.Count < 1000) { for (var i = Sh.Live.Count + 1; i <= 1000; i++) { Sh.Live.Add(ShopeeGia.Moi(i)); } }
        };
        // lượt ghé 1: trang 1–3; lượt ghé 2: trang 4 (cụt) ⇒ hết danh sách ⇒ đọc lại ngay trong lượt ghé 2 (K = 3: trang 4, rồi trang 1 và 2 của lần hai)
        await _k.ChayGhe(_k.Vong(), Shop);
        _k.Dh.Tien(TimeSpan.FromHours(4));
        var truocDaThay = _k.Sv.Results.DemDaThay(_k.Acc, Shop);
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var td = _k.TienDo(Shop)!;
        Assert.Equal(2, td.LanDoc);
        Assert.Equal(DocDanSp.PhaLive, td.Pha);
        Assert.True(_k.Sv.Results.DemDaThay(_k.Acc, Shop) >= truocDaThay);                                  // id đã thấy được GIỮ
        Assert.Equal(1000, td.TotalLive);                                                                   // total lớn nhất
    }

    /// <summary>Ca K của phản biện: người dùng đăng 20 SP mới (lên ĐẦU danh sách) sau trang 1 — trước sửa: chốt báo "đã đồng bộ" mà SP mới không có trên Hub; nay: thiếu so với total ⇒ đọc lại ⇒ có đủ.</summary>
    [Fact]
    public async Task B3_K_SpMoiSauTrang1_DocLai_TatCaSpMoiCoTrenHub()
    {
        for (var i = 1; i <= 1000; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        _k.Hub.ProductManChot(Sh.ShopId, Sh);
        _k.Dh.Tien(TimeSpan.FromDays(15));
        var them = false;
        await _k.ChayToiKhiXong(Shop, 80, sauMoiGhe: _ =>
        {
            _k.Dh.Tien(TimeSpan.FromHours(4));
            if (!them) { them = true; for (var j = 0; j < 20; j++) { Sh.Them(5000 + j, "live", true); } }
        });
        var thieu = Enumerable.Range(5000, 20).Count(id => _k.Hub.Dong(Sh.ShopId, id) is null);
        Assert.Equal(0, thieu);
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.True(_k.CoLog("ĐỌC LẠI danh sách"));
    }

    /// <summary>Ca B của phản biện: Shopee xáo thứ tự (recommend_v2) giữa MỖI lượt ghé — danh sách phủ không đủ ⇒ không được chốt.</summary>
    [Fact]
    public async Task B3_B_XaoThuTuMoiLuotGhe_PhuKhongDu_KhongChot_KhongGone()
    {
        Seed(1000, 0, hubCoSan: true);
        var r = new Random(1);
        await ChayDenKhiXong(60, sauMoiGhe: _ => { var l = Sh.Live.OrderBy(_ => r.Next()).ToList(); Sh.Live.Clear(); Sh.Live.AddRange(l); });
        Assert.False(_k.D(Shop).SpSyncAt is not null && _k.HubConLai() < 1000, $"CHỐT với {_k.HubConLai()}/1000");
        Assert.Empty(_k.Hub.Gone);
        Assert.Empty(_k.Hub.Chot);                                                                          // bị xáo hoàn toàn thì không bao giờ phủ đủ ⇒ không chốt
    }

    // ═════════════════════════ B4 — kiểm "không còn" ═════════════════════════

    private static (long Id, bool IsDraft)[] LayKiem(ShopeeGia sh, int tu) => sh.KiemDaHoi.Skip(tu).ToArray();

    [Fact]
    public async Task B4_MoiLanKiemHoiCaHaiCauIsDraft_CungMaMoiKetLuanKhongCon_HaiLuotGheKhacNhau()
    {
        Seed(150, 0, hubCoSan: true);
        Sh.Xoa(7);                                                                                          // SP 7 xoá THẬT (Hub vẫn giữ ở trạng thái live)
        var dau = new List<(long Id, bool IsDraft)>();
        await ChayDenKhiXong(60);
        var cau7 = Sh.KiemDaHoi.Where(k => k.Id == 7).ToList();
        Assert.Equal(new[] { (7L, false), (7L, true), (7L, false), (7L, true) }, cau7);                     // hai lần kiểm × hai câu (is_draft theo trạng thái Hub trước, rồi ngược lại)
        Assert.NotNull(_k.Hub.Dong(Sh.ShopId, 7)!.GoneAt);
        Assert.Single(_k.Hub.Gone);
        Assert.NotNull(dau);
    }

    [Fact]
    public async Task B4_SpDaDangThanhLive_HoiCauNhapKhongRa_CauLiveRaCon_KhongGone()
    {
        // Ca E của phản biện: nháp 100003 được ĐĂNG thành live giữa lượt. Hub vẫn giữ nó là nháp; kiểm chỉ hỏi is_draft=true thì "không có" ⇒ đánh gone oan.
        Seed(400, 5, hubCoSan: true);
        const long x = 100_003;
        var dang = false;
        await _k.ChayToiKhiXong(Shop, 60, sauMoiGhe: i =>
        {
            if (!dang && _k.TienDo(Shop) is { SoTrang: >= 3 })
            {
                dang = true;
                var sp = Sh.Draft.First(s => s.Id == x); Sh.Draft.Remove(sp); sp.Tab = "live"; Sh.Live.Insert(0, sp);
            }
        });
        var d = _k.Hub.Dong(Sh.ShopId, x)!;
        Assert.True(dang);
        Assert.Null(d.GoneAt);
        Assert.Empty(_k.Hub.ViPhamGone);
    }

    [Fact]
    public async Task B4_E2_SpDraftChuyenSangAn_CauNhapKhongRa_CauDaDangRaCon_KhongGone()
    {
        Seed(400, 60, hubCoSan: true);
        var an = Sh.Draft.Take(20).ToList();
        foreach (var s in an) { Sh.Draft.Remove(s); Sh.An.Add(s); }                                         // đã đăng nhưng đang ẩn: is_draft=true "không có", is_draft=false "có"
        _k.Hub.DangBanThat = id => an.Any(a => a.Id == id);
        await ChayDenKhiXong(200);
        Assert.Empty(_k.Hub.ViPhamGone);
        Assert.All(an, s => Assert.Null(_k.Hub.Dong(Sh.ShopId, s.Id)!.GoneAt));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
    }

    [Fact]
    public async Task B4_HaiMaKhacNhau_KhongBaoGioKhongCon_KhongGone()
    {
        Seed(100, 0, hubCoSan: true);
        Sh.Xoa(5);
        Sh.MaKhongTonTai = (_, isDraft) => isDraft ? 5 : 4;                                                 // hai câu trả hai mã KHÁC nhau
        for (var i = 0; i < 40 && _k.TienDo(Shop) is not null || i == 0; i++) { _k.Dh.Tien(TimeSpan.FromHours(3)); await _k.ChayGhe(_k.Vong(seed: 40 + i), Shop); }
        Assert.Empty(_k.Hub.Gone);                                                                          // không kết luận 'không còn' từ hai mã khác nhau (rồi quá 4 lần null thì coi là còn)
        Assert.Null(_k.Hub.Dong(Sh.ShopId, 5)!.GoneAt);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(403)]
    [InlineData(90309999)]
    public async Task B4_MaThuocNhomChanGioiHan_LaNull_KhongBaoGioKhongCon(int ma)
    {
        Seed(100, 0, hubCoSan: true);
        Sh.Xoa(5);
        Sh.MaKhongTonTai = (_, _) => ma;
        for (var i = 0; i < 40 && _k.TienDo(Shop) is not null || i == 0; i++) { _k.Dh.Tien(TimeSpan.FromHours(3)); await _k.ChayGhe(_k.Vong(seed: 80 + i), Shop); }
        Assert.Empty(_k.Hub.Gone);
        Assert.Null(_k.Hub.Dong(Sh.ShopId, 5)!.GoneAt);
        Assert.True(_k.CoLog($"code={ma}"));                                                               // MỌI mã gặp đều được ghi log
    }

    [Fact]
    public async Task B4_DoiChungBaoQuanhLoatKiem_CungSpTruocVaSau_DungIsDraftCuaNo()
    {
        Seed(150, 30, hubCoSan: true);
        foreach (var id in new long[] { 7, 8, 9 }) { Sh.Xoa(id); }                                         // NHIỀU nghi vấn: lượt ghé phải biết dừng loạt để chừa chỗ cho đối chứng SAU
        var daThay = new Dictionary<long, bool>();
        foreach (var s in Sh.Live) { daThay[s.Id] = false; }
        foreach (var s in Sh.Draft) { daThay[s.Id] = true; }
        var soLuotKiem = 0;
        for (var i = 0; i < 80 && _k.D(Shop).SpSyncAt is null; i++)
        {
            _k.Dh.Tien(TimeSpan.FromMinutes(20));
            var truoc = Sh.KiemDaHoi.Count;
            await _k.ChayGhe(_k.Vong(seed: 100 + i), Shop);
            var lat = LayKiem(Sh, truoc);
            if (lat.Length == 0) { continue; }
            soLuotKiem++;
            // Mỗi lượt ghé kiểm bắt đầu và kết thúc bằng CÙNG một SP đối chứng (hỏi đúng is_draft của SP đó); phần giữa là loạt.
            Assert.True(lat.Length >= 4, "lượt ghé kiểm có ít hơn 4 request");
            Assert.True(lat.Length <= DocDanSp.SoViecKiemToiDa(3), $"lượt ghé kiểm gửi {lat.Length} request, vượt trần {DocDanSp.SoViecKiemToiDa(3)} (K = 3 ⇒ tối thiểu 4)");   // đối chứng SAU luôn có chỗ, không đẩy lượt ghé vượt K
            Assert.Equal(lat[0], lat[^1]);
            Assert.Equal(daThay[lat[0].Id], lat[0].IsDraft);
            Assert.DoesNotContain(lat[1..^1], k => k.Id == lat[0].Id);                                      // loạt không phải SP đối chứng
        }

        Assert.True(soLuotKiem >= 2);
    }

    [Fact]
    public async Task B4_DoiChungSauHong_CaLoatThanhKhongBiet_KhongSpNaoBiGone_BaLuotLienTiepDungLuot()
    {
        // Ca L của phản biện: get_product_info "hỏng tạm" ngay SAU câu đối chứng đầu — trước sửa chỉ có đối chứng TRƯỚC nên kết quả sai vẫn được tin.
        Seed(400, 0, hubCoSan: true);
        var an = Sh.Live.Take(6).ToList();
        foreach (var s in an) { Sh.Live.Remove(s); Sh.An.Add(s); }                                         // 6 SP ẩn — vẫn tồn tại
        _k.Hub.DangBanThat = id => an.Any(a => a.Id == id);
        var trongGhe = 0;
        Sh.TruocYeuCau = op => { if (op == "shop") { trongGhe = 0; } if (op == "kiem") { trongGhe++; } };
        Sh.GhiDeKiem = id => trongGhe >= 2 ? false : null;                                                  // từ câu kiểm thứ 2 trở đi: "không có"
        await ChayDenKhiXong(60);
        Assert.Empty(_k.Hub.ViPhamGone);
        Assert.Empty(_k.Hub.Gone);
        Assert.All(an, s => Assert.Null(_k.Hub.Dong(Sh.ShopId, s.Id)!.GoneAt));
        Assert.True(_k.D(Shop).SpSyncLoi is null || _k.D(Shop).SpSyncLoi!.Contains("đối chứng"));
        Assert.True(_k.CoLog("SAU loạt kiểm") || _k.CoLog("TRƯỚC loạt kiểm"));
    }

    [Fact]
    public async Task B4_NganSachDuoiBonViec_KhongMoLuotGheKiem_DuBonViecThiMo()
    {
        Seed(100, 0, hubCoSan: true);
        Sh.Xoa(5);
        for (var i = 0; i < 10 && _k.TienDo(Shop) is not { Pha: DocDanSp.PhaDoiChieu }; i++) { _k.Dh.Tien(TimeSpan.FromHours(3)); await _k.ChayGhe(_k.Vong(seed: 20 + i), Shop); }   // tới pha đối chiếu (đọc xong, có nghi vấn)
        Assert.Equal(DocDanSp.PhaDoiChieu, _k.TienDo(Shop)!.Pha);
        var kiemTruoc = Sh.SoKiem;
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var thieu = await _k.ChayGhe(_k.Vong(seed: 5), Shop, nganSach: DocDanSp.NganSachToiThieuPhaKiem - TimeSpan.FromSeconds(1));
        Assert.False(thieu.Mo);
        Assert.Equal(kiemTruoc, Sh.SoKiem);
        Assert.True(_k.CoLog("pha ĐỐI CHIẾU cần ít nhất"));
        _k.Dh.Tien(TimeSpan.FromHours(3));
        var du = await _k.ChayGhe(_k.Vong(seed: 6), Shop, nganSach: DocDanSp.NganSachToiThieuPhaKiem);
        Assert.True(du.Mo);
        Assert.True(Sh.SoKiem >= kiemTruoc + 4);
    }

    // ═════════════════════════ B5 — hạn theo tiến triển ═════════════════════════

    [Fact]
    public async Task B5_BaySauNgayKhongTrienTrien_BoLuot_GhiLoiRo_KhongXoaMocThu_KhongChayLaiNgay()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);                                                                  // tiến triển (3 trang)
        var thuTruoc = _k.D(Shop).SpSyncThuAt;
        Assert.NotNull(thuTruoc);
        Assert.Null(_k.TienDo(Shop)!.KhongTienTrienTuUtc);
        _k.Hub.Loi = (op, _) => op == "sync";                                                               // Hub không nhận: mỗi lượt ghé thất bại, KHÔNG đọc thêm được gì
        _k.Dh.Tien(TimeSpan.FromDays(1));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        var mocKtt = _k.TienDo(Shop)!.KhongTienTrienTuUtc;
        Assert.NotNull(mocKtt);                                                                             // mở đầu chuỗi "không tiến triển"
        for (var ngay = 0; ngay < 6; ngay++) { _k.Dh.Tien(TimeSpan.FromDays(1)); await _k.ChayGhe(_k.Vong(seed: 10 + ngay), Shop); }
        Assert.NotNull(_k.TienDo(Shop));                                                                    // 6 ngày sau mốc: CHƯA bỏ
        Assert.Equal(mocKtt, _k.TienDo(Shop)!.KhongTienTrienTuUtc);                                         // mốc chuỗi giữ ở lượt ghé ĐẦU của chuỗi

        _k.Dh.Tien(TimeSpan.FromDays(2));                                                                   // đã quá 7 ngày kể từ mốc
        var trangTruoc = Sh.SoTrang;
        var r = await _k.ChayGhe(_k.Vong(seed: 99), Shop);
        Assert.False(r.Mo);                                                                                 // KHÔNG chạy lại ngay trong lượt ghé này
        Assert.Equal(trangTruoc, Sh.SoTrang);
        Assert.Null(_k.TienDo(Shop));                                                                       // bỏ lượt
        Assert.Contains("không đọc thêm được gì", _k.D(Shop).SpSyncLoi);                                    // SpSyncLoi rõ
        Assert.Equal(thuTruoc, _k.D(Shop).SpSyncThuAt);                                                     // KHÔNG xoá mốc thử
        Assert.True(_k.D(Shop).SpSyncLanLoi >= 1);
        Assert.Equal(0, _k.Sv.Results.DemDaThay(_k.Acc, Shop));
    }

    [Fact]
    public async Task B5_CoTienTrienThiXoaMocKhongTienTrien()
    {
        Seed(500);
        await _k.ChayGhe(_k.Vong(), Shop);
        _k.Hub.Loi = (op, _) => op == "sync";
        _k.Dh.Tien(TimeSpan.FromDays(2));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.NotNull(_k.TienDo(Shop)!.KhongTienTrienTuUtc);
        _k.Hub.Loi = null;
        _k.Dh.Tien(TimeSpan.FromDays(2));
        await _k.ChayGhe(_k.Vong(seed: 3), Shop);                                                           // đọc thêm được 3 trang
        Assert.Null(_k.TienDo(Shop)!.KhongTienTrienTuUtc);
        Assert.Equal(2, _k.TienDo(Shop)!.SoGhe);
    }

    [Fact]
    public async Task B5_TongQuaSauMuoiNgay_BoLuot_DuLuonCoTienTrien()
    {
        Seed(20_000);
        _k.Sv.Settings.SetSpTrangMoiLuot(1);
        await _k.ChayGhe(_k.Vong(), Shop);
        var bd = _k.TienDo(Shop)!.BatDauUtc;
        for (var i = 0; i < 11; i++) { _k.Dh.Tien(TimeSpan.FromDays(5)); await _k.ChayGhe(_k.Vong(seed: 2 + i), Shop); Assert.Equal(bd, _k.TienDo(Shop)!.BatDauUtc); }   // tới ngày 55: vẫn còn
        _k.Dh.Tien(TimeSpan.FromDays(6));                                                                   // ngày 61
        var r = await _k.ChayGhe(_k.Vong(seed: 50), Shop);
        Assert.False(r.Mo);
        Assert.Null(_k.TienDo(Shop));
        Assert.Contains($"{DocDanSp.HanTongLuotDocDanNgay} ngày", _k.D(Shop).SpSyncLoi);
    }

    [Fact]
    public async Task B5_HubChuaHoTroKhiChot_KhongLamBoLuotSauBayNgay_VanGiuToiKhiCoHub()
    {
        Seed(60, 0, hubCoSan: true);
        _k.Hub.ChotChuaHoTro = true;
        await ChayDenPhaChot();
        Assert.Equal(DocDanSp.PhaChot, _k.TienDo(Shop)!.Pha);
        for (var i = 0; i < 12; i++) { _k.Dh.Tien(TimeSpan.FromDays(1)); await _k.ChayGhe(_k.Vong(seed: 2 + i), Shop); }   // 12 ngày chờ Hub
        Assert.NotNull(_k.TienDo(Shop));                                                                    // lượt chỉ-phía-Hub không bị tính là "không tiến triển"
        Assert.Null(_k.TienDo(Shop)!.KhongTienTrienTuUtc);
        _k.Hub.ChotChuaHoTro = false;
        _k.Dh.Tien(TimeSpan.FromDays(1));
        await _k.ChayGhe(_k.Vong(seed: 90), Shop);
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
    }

    /// <summary>
    /// Ca G của phản biện: hạn cứng 21 ngày khiến shop lớn KHÔNG BAO GIỜ chốt được — nay xong ở các cấu hình thật. Vòng sửa 2 (C4): hạn 60 ngày chỉ áp cho pha ĐỌC, pha đối chiếu tới 120 ngày, và một lượt ghé kiểm NHIỀU SP trong cùng một cặp đối chứng —
    /// nên shop 5.000 SP xoá hàng trăm SP (số nghi vấn gần ngưỡng max(50, 5%) = 250) vẫn chốt được ở mọi cấu hình K (1..5), chạy 6 vòng/ngày với ngân sách lượt ghé 150 giây (nghỉ giữa shop 3 phút).
    /// </summary>
    /// <summary>
    /// Vòng sửa 3, D8: hạn của từng ca THU HẸP lại — các ca cũ (ít nghi vấn) phải chốt trong hạn tổng của pha ĐỌC (<see cref="DocDanSp.HanTongLuotDocDanNgay"/> = 60 ngày) như trước C4; chỉ các ca NẶNG (nghi vấn gần ngưỡng
    /// max(50, 5%), K nhỏ) mới được dùng hạn đối chiếu 120 ngày. Trước đó cả sáu ca cùng chấp nhận tới 120 ngày nên một thoái lui làm các ca cũ chậm gấp đôi không bị bắt.
    /// </summary>
    [Theory]
    [InlineData(3, 5000, 30, DocDanSp.HanTongLuotDocDanNgay)]
    [InlineData(1, 5000, 0, DocDanSp.HanTongLuotDocDanNgay)]
    [InlineData(3, 5000, 100, DocDanSp.HanTongDoiChieuNgay)]
    [InlineData(3, 5000, 200, DocDanSp.HanTongDoiChieuNgay)]
    [InlineData(1, 5000, 40, DocDanSp.HanTongDoiChieuNgay)]
    [InlineData(5, 5000, 240, DocDanSp.HanTongDoiChieuNgay)]
    public async Task B5_G_ShopLon_NamNgayLienTuc_ChotDuoc_DocTrongSauMuoiNgay_DoiChieuTrongMotTramHaiMuoi(int kTrang, int tong, int xoa, int hanNgay)
    {
        Seed(tong, 0, hubCoSan: true);
        _k.Sv.Settings.SetSpTrangMoiLuot(kTrang);
        _k.Dh.Tien(TimeSpan.FromDays(15));
        for (var i = 1; i <= xoa; i++) { Sh.Xoa(i * 7); }
        var ngayXong = -1;
        var t0 = _k.Dh.Now;
        for (var i = 0; i < (DocDanSp.HanTongDoiChieuNgay + 2) * 6 && ngayXong < 0; i++)
        {
            _k.Dh.Now = t0.AddHours(4 * i);
            var v = _k.Vong(seed: i);
            var truoc = _k.D(Shop).SpSyncAt;
            await _k.ChayGhe(v, Shop);
            v.KetThucVong();
            if (_k.D(Shop).SpSyncAt != truoc) { ngayXong = i / 6; }
        }

        Assert.True(ngayXong is >= 0 && ngayXong < hanNgay, $"K={kTrang} tong={tong} xoa={xoa}: ngayXong={ngayXong} (hạn {hanNgay}); lỗi={_k.D(Shop).SpSyncLoi}");
        Assert.Equal(tong - xoa, _k.HubConLai());
        Assert.Equal(xoa, _k.Hub.Gone.Count(g => !g.SyncId.StartsWith("pm", StringComparison.Ordinal)));
    }

    // ═════════════════════════ B6 — lỗi đường truyền ở pha chốt ═════════════════════════

    /// <summary>Ca J của phản biện: Hub lỗi ĐƯỜNG TRUYỀN ở pha chốt 3 lượt ghé liền xoá trọn tiến độ nhiều ngày — nay không cộng lỗi liên tiếp, giữ lượt.</summary>
    [Fact]
    public async Task B6_J_HubDuongTruyenPhaChot_KhongCongLoiLienTiep_NamLuotGheVanGiuLuot_HubOnThiXong()
    {
        Seed(60, 0, hubCoSan: true);
        _k.Hub.Loi = (op, _) => op == "chot";
        await _k.ChayGhe(_k.Vong(), Shop);
        for (var i = 0; i < 6; i++) { _k.Dh.Tien(TimeSpan.FromHours(4)); await _k.ChayGhe(_k.Vong(seed: 2 + i), Shop); }
        var td = _k.TienDo(Shop)!;
        Assert.Equal(DocDanSp.PhaChot, td.Pha);
        Assert.Equal(0, td.LoiLienTiep);                                                                    // KHÔNG cộng lỗi liên tiếp
        Assert.Equal(0, _k.D(Shop).SpSyncLanLoi);
        Assert.NotNull(_k.D(Shop).SpSyncLoi);                                                               // nhưng người dùng thấy lỗi
        Assert.Empty(_k.Hub.Chot);

        _k.Hub.Loi = null;
        _k.Dh.Tien(TimeSpan.FromHours(4));
        await _k.ChayGhe(_k.Vong(seed: 60), Shop);
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
    }

    // ═════════════════════════ B7 — ca dựng lại từ bài cũ ═════════════════════════

    /// <summary>L3 (bài cũ): tự ghép gặp Hub hỏng ⇒ TẮT bước này cho hết vòng, shop sau không đụng Shopee / Hub.</summary>
    [Fact]
    public async Task L3_GhepGapHubHong_TatVong_ShopSauKhongDocShopee()
    {
        Seed(500);
        _k.Shops(true, "shop-b");
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Tên", Shop));
        Sh.Ten = Shop;                                                                                      // tên khớp ⇒ thử tự ghép sau lượt ghé đầu
        var s2 = new ShopeeGia { Dh = _k.Dh, ShopId = 888, Ten = "shop-b" };
        s2.Them(1);
        _k.Hub.Loi = (op, n) => op == "sellers" && n >= 2;                                                  // lần hỏi đầu lượt ổn; lần hỏi để GHÉP thì Hub chết
        var v = _k.Vong();
        await _k.ChayGhe(v, Shop);
        Assert.True(v.VongDaTat);
        Assert.Empty(_k.Hub.DaGhep);
        Assert.False((await _k.ChayGhe(v, "shop-b", s2)).Mo);
        Assert.Equal(0, s2.SoTrang + s2.SoShop);
    }

    /// <summary>B4l (bài cũ): Hub lỗi ở lệnh chốt ⇒ KHÔNG ghi sp_sync_at, giữ pha chốt; lượt ghé sau làm lại chốt (không chốt "ảo").</summary>
    [Fact]
    public async Task B4l_ChotLoi_KhongGhiMocDongBo_GiuPhaChot_LuotSauChotLai()
    {
        Seed(60, 0, hubCoSan: true);
        _k.Hub.Loi = (op, _) => op == "chot";
        await ChayDenPhaChot();
        Assert.Equal(DocDanSp.PhaChot, _k.TienDo(Shop)!.Pha);
        Assert.Null(_k.D(Shop).SpSyncAt);
        Assert.Empty(_k.Hub.Chot);
        _k.Hub.Loi = null;
        _k.Dh.Tien(TimeSpan.FromHours(3));
        await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Single(_k.Hub.Chot);
    }

    /// <summary>HubMoiHon (bài cũ): Hub có lượt đồng bộ MỚI HƠN lúc lượt đọc dở bắt đầu ⇒ ghi nhận mốc, bỏ lượt dở, không đụng Shopee (kiểm ở đầu mỗi lượt ghé).</summary>
    [Fact]
    public async Task HubMoiHon_LuotDoBiBo_GhiNhanMocHub_KhongDungShopee()
    {
        Seed(500, 0, hubCoSan: true);
        await _k.ChayGhe(_k.Vong(), Shop);
        _k.Dh.Tien(TimeSpan.FromHours(2));
        _k.Hub.ProductManChot(Sh.ShopId, Sh);
        var moc = _k.Hub.LastSyncAt[Sh.ShopId];
        var trang = Sh.SoTrang;
        _k.Dh.Tien(TimeSpan.FromHours(2));
        var r = await _k.ChayGhe(_k.Vong(seed: 2), Shop);
        Assert.False(r.Mo);
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(moc, _k.D(Shop).SpSyncAt);
        Assert.Equal(trang, Sh.SoTrang);
    }

    /// <summary>Ca C của phản biện (mô phỏng lại cho lệnh chốt): Product Man đẩy một SP MỚI sau khi ta dựng danh sách nghi vấn — SP đó KHÔNG được bị đánh mất dù Shopee ta đọc không có nó.</summary>
    [Theory]
    [InlineData(false)]    // PM thêm SP SAU khi dựng nghi vấn ⇒ không nằm trong danh sách nghi vấn ⇒ không có trong lệnh chốt
    [InlineData(true)]     // PM thêm SP TRƯỚC khi dựng nghi vấn ⇒ nằm trong nghi vấn, kiểm hai lượt ghé 'không còn' ⇒ vào lệnh chốt, nhưng Hub CHẶN vì synced_at ≥ asOf
    public async Task C_SpMoiPmDayXen_KhongBiMat(bool truocNghiVan)
    {
        Seed(100, 0, hubCoSan: true);
        const long moi = 999_999;
        var daXen = false;
        _k.Hub.TruocThaoTac = op =>
        {
            if (daXen) { return; }
            var gio = truocNghiVan ? op == "products" : op == "sellers" && _k.Hub.Dem("sellers") >= 2;
            if (!gio) { return; }
            daXen = true;
            _k.Hub.Sync(Sh.ShopId, new PhanDaySanPham("pm-phan-tam", 0, false, "pm", null, null, [new SanPhamAnhChup(moi, "moi", "S", "live", 1, 1, 1, null, null, null, null)]));
        };
        await ChayDenKhiXong(30);
        var d = _k.Hub.Dong(Sh.ShopId, moi);
        Assert.True(daXen);
        Assert.NotNull(d);
        Assert.Null(d!.GoneAt);
        Assert.Empty(_k.Hub.ViPhamGone);
        if (truocNghiVan)
        {
            var chot = Assert.Single(_k.Hub.Chot);
            Assert.Contains(moi, chot.IdYeuCau);                                                            // app đã đưa vào danh sách (kiểm hai lượt ghé không thấy)
            Assert.DoesNotContain(moi, chot.IdMat);                                                         // nhưng Hub bỏ qua vì SP được đồng bộ SAU asOf
        }
    }
}

/// <summary>Kho + DDL của phần B: hai cột mới của <c>sp_doc_dan</c> (<c>lan_doc</c>, <c>khong_tien_trien_tu_utc</c>) phải tới được DB ĐANG DÙNG (đã đủ bốn bảng + sp_bat), ghi / đọc đúng, bản cũ chưa có cột vẫn mở được.</summary>
public class DocDanVongSuaBKhoTests
{
    private static string CS(string path) => new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

    private static void Raw(string path, string sql)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection(CS(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long CoCot(string path, string cot)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection(CS(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('sp_doc_dan') WHERE name = '{cot}';";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void DbDangDungDaDuBonBang_ThieuHaiCotMoi_MoLaiThiCoCot_KhongMatDongTienDo()
    {
        using var t = new TempDatabase();
        _ = new Database(t.Path);
        var r = new ResultsRepository(new Database(t.Path));
        var td = DocDanSp.LuotMoi("shop", "777", "https://hub", new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc));
        r.LuuGheSp(1, td with { SoGhe = 3, LanDoc = 2, KhongTienTrienTuUtc = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc) }, true, [], null, td.BatDauUtc);

        // DB "bản đang dùng của phần A": đủ bốn bảng + sp_bat nhưng CHƯA có hai cột mới ⇒ khối DDL có cổng KHÔNG chạy; hai cột phải được EnsureColumn ngoài khối bù vào.
        Raw(t.Path, "ALTER TABLE sp_doc_dan DROP COLUMN lan_doc;");
        Raw(t.Path, "ALTER TABLE sp_doc_dan DROP COLUMN khong_tien_trien_tu_utc;");
        Assert.Equal(0, CoCot(t.Path, "lan_doc"));
        Assert.Equal(0, CoCot(t.Path, "khong_tien_trien_tu_utc"));

        var r2 = new ResultsRepository(new Database(t.Path));                                               // mở lại bản mới
        Assert.Equal(1, CoCot(t.Path, "lan_doc"));
        Assert.Equal(1, CoCot(t.Path, "khong_tien_trien_tu_utc"));
        var doc = r2.GetTienDoDocDan(1, "shop")!;
        Assert.Equal(3, doc.SoGhe);                                                                         // dòng cũ còn
        Assert.Equal(1, doc.LanDoc);                                                                        // mặc định lần đọc 1
        Assert.Null(doc.KhongTienTrienTuUtc);
    }

    [Fact]
    public void LuuGheSp_GhiVaDocLaiLanDocVaMocKhongTienTrien_GhiDeKhiCapNhat()
    {
        using var t = new TempDatabase();
        var r = new ResultsRepository(t.Open());
        var bd = new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
        var td = DocDanSp.LuotMoi("shop", "777", "https://hub", bd) with { LanDoc = 2, KhongTienTrienTuUtc = bd.AddDays(1) };
        r.LuuGheSp(1, td, true, [], null, bd);
        var doc = r.GetTienDoDocDan(1, "shop")!;
        Assert.Equal(2, doc.LanDoc);
        Assert.Equal(bd.AddDays(1), doc.KhongTienTrienTuUtc);
        r.LuuGheSp(1, td with { LanDoc = 1, KhongTienTrienTuUtc = null }, false, [], null, bd);
        doc = r.GetTienDoDocDan(1, "shop")!;
        Assert.Equal(1, doc.LanDoc);
        Assert.Null(doc.KhongTienTrienTuUtc);
    }

    [Fact]
    public void DbHoanToanCu_KhongCoBangDocDan_DuocDungDayDuKemHaiCotMoi()
    {
        using var t = new TempDatabase();
        _ = new Database(t.Path);
        foreach (var bang in new[] { "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van", "sp_phanh" }) { Raw(t.Path, $"DROP TABLE {bang};"); }
        _ = new Database(t.Path);
        Assert.Equal(1, CoCot(t.Path, "lan_doc"));
        Assert.Equal(1, CoCot(t.Path, "khong_tien_trien_tu_utc"));
    }
}
