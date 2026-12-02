using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;
using Xunit.Abstractions;

namespace XuLyDonShopee.Tests;

/// <summary>
/// VÒNG SỬA 4 (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md, mục 10) — luật THUẦN của E1 (total lớn nhất của MỌI trang), E3 (xác nhận: không trừ phần "danh sách dài thêm") và E5 (xác nhận gặp trang rỗng
/// khi lần đọc trước đã thấy SP). Mỗi bài khoá đúng MỘT dòng của <see cref="DocDanSp.ApDungTrang(TienDoDocDan, KetQuaTrangSp, bool, Func{int}?, Func{int}?, out string?, out bool, out bool)"/>.
/// </summary>
public class DocDanVongSuaELuatTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);

    private static TienDoDocDan Moi() => DocDanSp.LuotMoi("shop", "777", "https://hub", T0);

    private static KetQuaTrangSp Trang(int soSp, string? tiep, long? total = null, int size = 12)
        => new(true, null, null, Enumerable.Range(1, soSp).Select(i => new SanPhamAnhChup(i, "x", "s", "live", 1, 1, 1, null, null, null, null)).ToList(), tiep, total, size, soSp, 0, 0, "{}");

    private static TienDoDocDan Ap(TienDoDocDan t, KetQuaTrangSp kq, bool trangDau, Func<int>? dem = null)
    {
        var moi = DocDanSp.ApDungTrang(t, kq, trangDau, dem, null, out var loi, out var docLai, out _);
        Assert.Null(loi);
        Assert.False(docLai);
        return moi;
    }

    // ═════════════════════════ E1: total LỚN NHẤT của mọi trang ═════════════════════════

    /// <summary>
    /// Ca PbD_P1 ở tầng luật: trang ĐẦU rơi vào lượt ghé cụt (total 40), các trang GIỮA đầy đủ (total 150), trang CUỐI (0 dòng) lại rơi vào lượt ghé cụt (total 30). Total trang đầu = 40 và trang cuối = 30 đều
    /// khớp 72 SP đã thấy nếu chỉ so hai trang đó — chỉ total của các trang giữa lộ ra danh sách thật có 150 SP. Phải ĐỌC LẠI.
    /// </summary>
    [Fact]
    public void E1_TotalTrangGiuaLonHonTrangDauVaTrangCuoi_ThieuSoVoiTotalLonNhat_DocLai()
    {
        var t = Moi();
        t = Ap(t, Trang(12, "c12", total: 40), true);
        t = Ap(t, Trang(12, "c24", total: 150), false);
        t = Ap(t, Trang(12, "c36", total: 150), false);
        Assert.Equal(150, t.TotalMaxLive);                                                         // total lớn nhất của MỌI trang, không chỉ trang đầu / trang cuối
        Assert.Equal(40, t.TotalLive);                                                             // total trang đầu giữ riêng (cho phần cho phép thiếu của D4)

        var moi = DocDanSp.ApDungTrang(t, Trang(0, null, total: 30), false, () => 72, null, out var loi, out var docLai, out var loiTam);
        Assert.Null(loi);
        Assert.False(loiTam);
        Assert.True(docLai);                                                                       // 150 − 72 = 78 > ngưỡng ⇒ thiếu ⇒ đọc lại
        Assert.Equal((DocDanSp.PhaLive, 2, 1), (moi.Pha, moi.LanDoc, moi.Page));
        Assert.Equal(150, moi.TotalMaxLive);                                                       // đọc lại vẫn giữ total lớn nhất
    }

    /// <summary>
    /// Biến thể KHÔNG có dấu hiệu "trang cuối rỗng": trang đầu cụt (total 40), các trang giữa đầy đủ (total 150), trang CUỐI cũng cụt NHƯNG còn dòng (total 40, đã thấy 60) ⇒ total trang đầu
    /// và trang cuối (40) không cho thấy gì thiếu, dấu hiệu "trang cuối 0 dòng" cũng không có. Chỉ total LỚN NHẤT (150) của các trang giữa lộ ra. Gỡ việc so theo total lớn nhất (hay tính phần cho phép thiếu theo total lớn nhất) thì bài đỏ.
    /// </summary>
    [Fact]
    public void E1_TrangCuoiConDongNhungCut_ChiTotalTrangGiuaLoRa_PhaiDocLai_PhanChoPhepThieuKhongTinhTheoTotalLonNhat()
    {
        var t = Moi();
        t = Ap(t, Trang(12, "c12", total: 40), true);
        t = Ap(t, Trang(12, "c24", total: 150), false);
        var moi = DocDanSp.ApDungTrang(t, Trang(12, null, total: 40), false, () => 60, null, out var loi, out var docLai, out _);
        Assert.Null(loi);
        Assert.True(docLai);                                                                       // 150 − 60 = 90 > ngưỡng ⇒ thiếu (phần cho phép thiếu = total cuối 40 − total đầu 40 = 0)
        Assert.Equal(150, moi.TotalMaxLive);
    }

    /// <summary>Mỗi danh sách có total lớn nhất RIÊNG: total nháp không lẫn vào live và ngược lại.</summary>
    [Fact]
    public void E1_TotalLonNhat_TheoTungDanhSach_NhapKhongLanVaoLive()
    {
        var t = Moi() with { Pha = DocDanSp.PhaDraft, TotalMaxLive = 900 };
        t = Ap(t, Trang(12, "2", total: 60), true);
        Assert.Equal(60, t.TotalMaxDraft);
        Assert.Equal(900, t.TotalMaxLive);
    }

    /// <summary>
    /// Bài canh D4 (bản sửa thô "gộp total lớn nhất vào total trang đầu" làm đỏ <c>D4_PbCA_*</c>): danh sách DÀI THÊM trong lúc đọc (500 → 508 → 516 vì shop đăng SP) mà ta thấy đúng 500 SP cũ ⇒ phần dài thêm (16) là SP mới
    /// nằm ở chỗ ta đã đọc qua, KHÔNG phải thiếu. Phần cho phép thiếu = total trang CUỐI − total trang ĐẦU, không phải total lớn nhất − total trang đầu.
    /// </summary>
    [Fact]
    public void E1_DanhSachDaiThemTrongLucDoc_PhanDaiThemKhongTinhLaThieu()
    {
        var t = Moi();
        t = Ap(t, Trang(12, "c12", total: 500), true);
        t = Ap(t, Trang(12, "c24", total: 508), false);
        var moi = DocDanSp.ApDungTrang(t, Trang(12, null, total: 516), false, () => 500, null, out var loi, out var docLai, out _);
        Assert.Null(loi);
        Assert.False(docLai);                                                                      // 516 − 500 − (516 − 500) = 0 ⇒ đủ
        Assert.Equal(DocDanSp.PhaXacNhanLive, moi.Pha);
        Assert.Equal(516, moi.TotalMaxLive);
    }

    /// <summary>Trang CUỐI trả 0 dòng, total báo thấp hơn số id đã thấy quá ngưỡng ⇒ nghi cụt giữa chừng ⇒ đọc lại MỘT lần (dù total trang đầu 40 khớp); đúng ngưỡng thì thôi; lần đọc thứ hai không bỏ lượt chỉ vì dấu hiệu này.</summary>
    [Theory]
    [InlineData(72, 30, 1, true)]        // 72 − 30 = 42 > max(5, 0,15) ⇒ nghi
    [InlineData(35, 30, 1, false)]       // 35 − 30 = 5 = ngưỡng ⇒ chưa nghi
    [InlineData(36, 30, 1, true)]        // 6 > 5 ⇒ nghi
    [InlineData(72, 30, 2, false)]       // đã đọc lần hai: chỉ là nghi ngờ, không bỏ lượt
    public void E1_TrangCuoiRongMaDaThayVuotTotalCuaTrang_NghiDocThieu_DocLaiMotLan(int daThay, long totalTrangCuoi, int lanDoc, bool mongDocLai)
    {
        var t = Moi() with { Cursor = "c9999", TotalLive = 40, TotalMaxLive = 40, LanDoc = lanDoc };
        var moi = DocDanSp.ApDungTrang(t, Trang(0, null, total: totalTrangCuoi), false, () => daThay, null, out var loi, out var docLai, out _);
        Assert.Null(loi);
        Assert.Equal(mongDocLai, docLai);
        Assert.Equal(mongDocLai ? DocDanSp.PhaLive : DocDanSp.PhaXacNhanLive, moi.Pha);
    }

    // ═════════════════════════ E3: xác nhận KHÔNG trừ phần "danh sách dài thêm" ═════════════════════════

    private static TienDoDocDan XacNhanLive(long total, int lanDoc = 1) => Moi() with { Pha = DocDanSp.PhaXacNhanLive, TotalLive = total, TotalMaxLive = total, LanDoc = lanDoc };

    /// <summary>
    /// Phần cho phép thiếu của D4 ("danh sách dài thêm trong lúc đọc") KHÔNG áp ở pha xác nhận: total nhảy từ số cụt (40) lên số thật (200) mà đã thấy chỉ 40 và trang 1 không có id lạ nào — đó chính là dấu hiệu đọc cụt cần bắt
    /// (C1), không phải SP mới đăng. Bài này KHÔNG có id lạ nên nhánh "id lạ trên trang 1" không cứu được: chỉ điều kiện <c>!laXacNhan</c> của <c>tangTrongLuc</c> chặn. Gỡ điều kiện thì bài đỏ.
    /// </summary>
    [Fact]
    public void E3_XacNhan_TotalNhayTu40Len200_DaThay40_KhongIdLa_PhaiDocLai_KhongDuocTruPhanDaiThem()
    {
        var moi = DocDanSp.ApDungTrang(XacNhanLive(40), Trang(12, "c12", total: 200), true, () => 40, () => 0, out var loi, out var docLai, out _);
        Assert.Null(loi);
        Assert.True(docLai);
        Assert.Equal((DocDanSp.PhaLive, 2), (moi.Pha, moi.LanDoc));
        Assert.Equal(200, moi.TotalMaxLive);
    }

    // ═════════════════════════ E5: xác nhận gặp trang rỗng khi lần đọc trước đã thấy SP ═════════════════════════

    [Theory]
    [InlineData(0L, 40, true)]            // total 0, đã thấy 40 SP ⇒ lỗi tạm
    [InlineData(null, 40, true)]          // không báo total, đã thấy 40 SP ⇒ lỗi tạm
    [InlineData(0L, 0, false)]            // danh sách vốn rỗng (chưa từng thấy SP nào) ⇒ đạt
    [InlineData(null, 0, false)]
    public void E5_XacNhan_TrangRongTotalKhong_KhiLanDocTruocDaThaySp_LaLoiTam(long? total, int daThay, bool mongLoiTam)
    {
        var t = XacNhanLive(0) with { TotalLive = null, TotalMaxLive = null };
        var moi = DocDanSp.ApDungTrang(t, Trang(0, null, total: total), true, () => daThay, () => 0, out var loi, out var docLai, out var loiTam);
        Assert.False(docLai);
        Assert.Equal(mongLoiTam, loiTam);
        if (mongLoiTam)
        {
            Assert.NotNull(loi);
            Assert.Contains("trang 1 đọc lại", loi);
            Assert.Equal(DocDanSp.PhaXacNhanLive, moi.Pha);                                        // không chuyển pha
        }
        else if (total is not null)
        {
            Assert.Null(loi);
            Assert.Equal(DocDanSp.PhaDraft, moi.Pha);                                              // danh sách rỗng thật ⇒ đạt, sang nháp
        }
        else
        {
            Assert.DoesNotContain("trang 1 đọc lại KHÔNG có SP nào", loi ?? string.Empty);        // không total ở cả hai lần: vẫn là lỗi D5 ("không báo total") chứ không phải lỗi tạm của E5
        }
    }

    /// <summary>Pha ĐỌC thường (không xác nhận) với trang đầu rỗng total 0 vẫn như cũ (danh sách rỗng, không lỗi) — E5 chỉ áp cho pha xác nhận.</summary>
    [Fact]
    public void E5_LanDocThuong_TrangDauRongTotalKhong_KhongBiAnhHuong()
    {
        var moi = DocDanSp.ApDungTrang(Moi(), Trang(0, null, total: 0), true, () => 0, null, out var loi, out var docLai, out var loiTam);
        Assert.Null(loi);
        Assert.False(docLai);
        Assert.False(loiTam);
        Assert.Equal(DocDanSp.PhaXacNhanLive, moi.Pha);
    }

    // ═════════════════════════ E2: danh sách id mất ═════════════════════════

    [Fact]
    public void E2_GhiDocIdMat_KhuTrungSapTang_BoMauKhongPhaiSo()
    {
        Assert.Equal("1,5,9", DocDanSp.GhiIdMat([9, 1, 5, 5]));
        Assert.Equal(string.Empty, DocDanSp.GhiIdMat([]));
        Assert.Equal([1L, 5L, 9L], DocDanSp.DocIdMat("1,5, 9,x,-3,0"));
        Assert.Empty(DocDanSp.DocIdMat(null));
        Assert.Empty(DocDanSp.DocIdMat(""));
    }
}

/// <summary>Kho + DDL của vòng sửa 4: năm cột mới của <c>sp_doc_dan</c> phải tới được DB ĐANG DÙNG (đã đủ bốn bảng + sp_bat), ghi / đọc đúng, bản cũ chưa có cột vẫn mở được.</summary>
public class DocDanVongSuaEKhoTests
{
    private static readonly string[] CotMoi = ["total_max_live", "total_max_draft", "chot_da_gui", "chot_sync_id", "chot_id_mat"];

    private static string CS(string path) => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

    private static void Raw(string path, string sql)
    {
        using var conn = new SqliteConnection(CS(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long CoCot(string path, string cot)
    {
        using var conn = new SqliteConnection(CS(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('sp_doc_dan') WHERE name = '{cot}';";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void DbDangDungDaDuBonBang_ThieuNamCotMoi_MoLaiThiCoCot_KhongMatDongTienDo()
    {
        using var t = new TempDatabase();
        _ = new Database(t.Path);
        var r = new ResultsRepository(new Database(t.Path));
        var td = DocDanSp.LuotMoi("shop", "777", "https://hub", new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc));
        r.LuuGheSp(1, td with { SoGhe = 3, TotalMaxLive = 150 }, true, [], null, td.BatDauUtc);

        // DB "bản đang dùng của vòng sửa 3": đủ bốn bảng + sp_bat nhưng CHƯA có năm cột mới ⇒ khối DDL có cổng KHÔNG chạy; năm cột phải được EnsureColumn NGOÀI khối bù vào (luật A11).
        foreach (var c in CotMoi) { Raw(t.Path, $"ALTER TABLE sp_doc_dan DROP COLUMN {c};"); }
        foreach (var c in CotMoi) { Assert.Equal(0, CoCot(t.Path, c)); }

        var r2 = new ResultsRepository(new Database(t.Path));                                               // mở lại bản mới
        foreach (var c in CotMoi) { Assert.Equal(1, CoCot(t.Path, c)); }
        var doc = r2.GetTienDoDocDan(1, "shop")!;
        Assert.Equal(3, doc.SoGhe);                                                                         // dòng cũ còn
        Assert.Null(doc.TotalMaxLive);
        Assert.False(doc.ChotDaGui);
        Assert.Null(doc.ChotSyncId);
        Assert.Null(doc.ChotIdMat);
    }

    [Fact]
    public void LuuGheSp_GhiVaDocLaiTotalLonNhatVaKeHoachChot_GhiDeKhiCapNhat()
    {
        using var t = new TempDatabase();
        var r = new ResultsRepository(t.Open());
        var bd = new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
        var td = DocDanSp.LuotMoi("shop", "777", "https://hub", bd) with { TotalMaxLive = 150, TotalMaxDraft = 30, ChotDaGui = true, ChotSyncId = "ddabc", ChotIdMat = "4,7,9" };
        r.LuuGheSp(1, td, true, [], null, bd);
        var doc = r.GetTienDoDocDan(1, "shop")!;
        Assert.Equal((150L, 30L, true, "ddabc", "4,7,9"), (doc.TotalMaxLive, doc.TotalMaxDraft, doc.ChotDaGui, doc.ChotSyncId, doc.ChotIdMat));
        r.LuuGheSp(1, td with { TotalMaxLive = null, TotalMaxDraft = null, ChotDaGui = false, ChotSyncId = null, ChotIdMat = null }, false, [], null, bd);
        doc = r.GetTienDoDocDan(1, "shop")!;
        Assert.Equal((null, null, false, null, null), (doc.TotalMaxLive, doc.TotalMaxDraft, doc.ChotDaGui, doc.ChotSyncId, doc.ChotIdMat));
    }

    [Fact]
    public void LuuKeHoachChotDocDan_CapNhatDongDaCo_KhongTaoDongMoi_ChiDungCotKeHoachVaPha()
    {
        using var t = new TempDatabase();
        var r = new ResultsRepository(t.Open());
        var bd = new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
        r.LuuKeHoachChotDocDan(1, "shop", "dd1", "1,2");
        Assert.Null(r.GetTienDoDocDan(1, "shop"));                                                          // chưa có dòng ⇒ không tạo

        r.LuuGheSp(1, DocDanSp.LuotMoi("shop", "777", "https://hub", bd) with { Pha = DocDanSp.PhaDoiChieu, SoGhe = 5, TotalLive = 60 }, true, [], null, bd);
        r.LuuKeHoachChotDocDan(1, "shop", "dd1", "1,2");
        var doc = r.GetTienDoDocDan(1, "shop")!;
        Assert.Equal((DocDanSp.PhaChot, true, "dd1", "1,2"), (doc.Pha, doc.ChotDaGui, doc.ChotSyncId, doc.ChotIdMat));
        Assert.Equal((5, 60L), (doc.SoGhe, doc.TotalLive ?? 0));                                            // cột khác nguyên
    }

    [Fact]
    public void DbHoanToanCu_KhongCoBangDocDan_DuocDungDayDuKemNamCotMoi()
    {
        using var t = new TempDatabase();
        _ = new Database(t.Path);
        foreach (var bang in new[] { "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van", "sp_phanh" }) { Raw(t.Path, $"DROP TABLE {bang};"); }
        _ = new Database(t.Path);
        foreach (var c in CotMoi) { Assert.Equal(1, CoCot(t.Path, c)); }
    }
}

/// <summary>
/// Tầng lượt ghé (<see cref="GheKit"/>) của vòng sửa 4: hai ca của phản biện vòng 3 (<c>PbD_P1</c>, <c>PbD_P2</c>) đưa vào repo thành bài XANH, cộng các bài khoá E2 (kế hoạch chốt lưu trước khi gửi, gửi lại ĐÚNG kế hoạch)
/// và E4 (log tỷ lệ createdAt, log total gọn).
/// </summary>
public class DocDanVongSuaEGheTests : IDisposable
{
    private const string Shop = "shop-a";
    private readonly GheKit _k = new();
    private readonly ITestOutputHelper _o;

    public DocDanVongSuaEGheTests(ITestOutputHelper o) => _o = o;

    public void Dispose() => _k.Dispose();

    private ShopeeGia Sh => _k.Shopee;

    /// <summary>
    /// Ca PbD_P1: shop 150 SP; lượt ghé 1 và 3 bị cắt cụt (total 40 / 30), lượt ghé 2 đầy đủ (total 150); trước sửa, trang đầu + trang cuối + trang xác nhận rơi vào ba lượt ghé cụt khác nhau ⇒ chốt khi Hub mới có 72/150.
    /// Nay total lớn nhất của MỌI trang (150, từ lượt ghé 2) buộc đọc lại — và lượt đọc vẫn chốt được khi Shopee hết cụt.
    /// </summary>
    [Fact]
    public async Task E1_PbD_P1_TotalTrangGiuaBiBoQua_KhongChotVoiDanhSachThieu_VaVanChotDuocKhiShopeeHetCut()
    {
        Sh.Co = 12;
        for (var i = 1; i <= 150; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        _k.Sv.Settings.SetSpTrangMoiLuot(3);
        var ghe = 0;
        Sh.CatDuoiLive = (_, n) => ghe switch { 1 => 40, 3 => 30, 4 => 40, _ => (int?)null };
        for (var i = 0; i < 12 && (i == 0 || _k.TienDo(Shop) is not null); i++)
        {
            ghe = i + 1;
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 10 + i), Shop);
            _o.WriteLine($"ghe {ghe}: pha={_k.TienDo(Shop)?.Pha} lanDoc={_k.TienDo(Shop)?.LanDoc} totalLive={_k.TienDo(Shop)?.TotalLive} totalMax={_k.TienDo(Shop)?.TotalMaxLive}");
            Assert.True(_k.Hub.Chot.Count == 0 || _k.HubConLai() >= 145, $"CHỐT khi Hub chỉ có {_k.HubConLai()}/150 SP (lượt ghé {ghe})");
        }

        // Lịch cắt này còn cắt cả lần đọc lại (lượt ghé 4) nên lượt đọc bị BỎ vì thiếu — an toàn (không chốt); bài khẳng định: phải đọc lại, không chốt khi thiếu.
        Assert.True(_k.CoLog("ĐỌC LẠI danh sách"), "phải đọc lại danh sách vì total lớn nhất của các trang giữa (150) cho thấy thiếu");
        Assert.Empty(_k.Hub.Chot);

        // Shopee hết cụt ⇒ lượt đọc kế (bắt đầu lại) chốt được, Hub đủ 150 SP.
        Sh.CatDuoiLive = null;
        _k.Sv.Results.XoaMocThuDongBoSp(_k.Acc, Shop);
        for (var i = 0; i < 40 && _k.Hub.Chot.Count == 0; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 100 + i), Shop);
        }

        Assert.Single(_k.Hub.Chot);
        Assert.Equal(150, _k.HubConLai());
        Assert.Null(_k.TienDo(Shop));
        Assert.Null(_k.D(Shop).SpSyncLoi);
    }

    /// <summary>
    /// Biến thể của PbD_P1 mà trang cuối còn dòng (không có dấu hiệu "trang cuối 0 dòng"): lượt ghé 1 cụt ở 40 (trang đầu), lượt ghé 2 đầy đủ (trang giữa, total 150), lượt ghé 3 cụt ở 80 (trang cuối có 8 dòng, total 80), lượt ghé 4 (xác nhận)
    /// cũng cụt ở 80. Total trang đầu 40, trang cuối 80, trang xác nhận 80 — chỉ total lớn nhất 150 của lượt ghé 2 cho thấy danh sách thật có 150 SP. Nếu không so theo total lớn nhất của mọi trang, lượt đọc chốt với Hub có 80/150 SP.
    /// </summary>
    [Fact]
    public async Task E1_PbD_P1b_TrangCuoiConDongNhungCut_KhongChotKhiThieu()
    {
        Sh.Co = 12;
        for (var i = 1; i <= 150; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        _k.Sv.Settings.SetSpTrangMoiLuot(3);
        var ghe = 0;
        Sh.CatDuoiLive = (_, n) => ghe switch { 1 => 40, 3 => 80, 4 => 80, _ => (int?)null };
        for (var i = 0; i < 4; i++)
        {
            ghe = i + 1;
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 10 + i), Shop);
            _o.WriteLine($"ghe {ghe}: pha={_k.TienDo(Shop)?.Pha} lanDoc={_k.TienDo(Shop)?.LanDoc} totalLive={_k.TienDo(Shop)?.TotalLive} totalMax={_k.TienDo(Shop)?.TotalMaxLive}");
            Assert.True(_k.Hub.Chot.Count == 0 || _k.HubConLai() >= 145, $"CHỐT khi Hub chỉ có {_k.HubConLai()}/150 SP (lượt ghé {ghe})");
        }

        Assert.True(_k.CoLog("ĐỌC LẠI danh sách"), "total lớn nhất (150) của các trang giữa phải buộc đọc lại danh sách");
        Assert.Empty(_k.Hub.Chot);
    }

    /// <summary>
    /// Ca PbD_P2: lệnh chốt thành công trên Hub nhưng mất phản hồi. Ở lượt ghé sau, Hub giữ 1045 SP (sau lần chốt) và 55 nghi vấn → luật "quá nhiều nghi vấn" tính lại (ngưỡng 53) sẽ bỏ lượt dù Hub đã chốt, lượt đọc cả shop bị
    /// làm lại. Nay kế hoạch chốt (syncId + id mất) đã lưu vào tiến độ được gửi lại ĐÚNG như cũ, Hub trả thành công.
    /// </summary>
    [Fact]
    public async Task E2_PbD_P2_ChotThanhCongMatPhanHoi_GuiLaiDungKeHoachDaLuu_KhongTinhLaiNguongNghiVan()
    {
        for (var i = 1; i <= 1100; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        _k.Hub.ProductManChot(Sh.ShopId, Sh);
        _k.Dh.Tien(TimeSpan.FromDays(10));
        for (var i = 1; i <= 55; i++) { Sh.Xoa(i); }
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        var goc = _k.Sv.ChotDocDanLenHub!;
        var yeuCau = new List<YeuCauChotDocDan>();
        var daLuuTruocKhiGui = new List<(bool Gui, string? SyncId, string? IdMat, string? Pha)>();
        var lan = 0;
        _k.Sv.ChotDocDanLenHub = async (s, yc, ct) =>
        {
            lan++;
            yeuCau.Add(yc);
            var luu = _k.TienDo(Shop);
            daLuuTruocKhiGui.Add((luu?.ChotDaGui ?? false, luu?.ChotSyncId, luu?.ChotIdMat, luu?.Pha));
            var kq = await goc(s, yc, ct);
            return lan == 1 ? new KetQuaChotDocDan(KetCucChotTrenHub.LoiDuongTruyen, Loi: "mat phan hoi") : kq;
        };
        for (var i = 0; i < 400 && _k.D(Shop).SpSyncAt is null; i++)
        {
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 20 + i), Shop);
        }

        var d = _k.D(Shop);
        Assert.NotNull(d.SpSyncAt);                                                                         // lượt đọc kết thúc THÀNH CÔNG, không bị bỏ vì ngưỡng tính lại
        Assert.Null(d.SpSyncLoi);
        Assert.Null(_k.TienDo(Shop));
        Assert.Equal(2, lan);                                                                               // gửi lần 1 (mất phản hồi) + gửi lại đúng một lần
        Assert.Single(_k.Hub.Chot);                                                                         // Hub chốt đúng MỘT lần (gửi lại cùng syncId: idempotent)
        Assert.Equal(yeuCau[0].SyncId, yeuCau[1].SyncId);                                                   // ĐÚNG syncId
        Assert.Equal(yeuCau[0].IdMat, yeuCau[1].IdMat);                                                     // ĐÚNG danh sách id mất
        Assert.Equal(55, yeuCau[1].IdMat.Count);
        Assert.Equal(1045, _k.HubConLai());
        // Kế hoạch được LƯU ngay trước khi gửi (không đợi commit cuối lượt ghé): lúc hook chốt chạy lần đầu, DB đã có cờ + syncId + id mất + pha 'chot'.
        Assert.Equal((true, yeuCau[0].SyncId, DocDanSp.GhiIdMat(yeuCau[0].IdMat), DocDanSp.PhaChot), daLuuTruocKhiGui[0]);
        Assert.True(_k.CoLog("GỬI LẠI lệnh chốt theo ĐÚNG kế hoạch đã lưu"));
    }

    /// <summary>
    /// E2: pha 'chot' mà CHƯA gửi lệnh chốt (Hub không trả lời danh sách seller shop ngay trước chốt) KHÔNG phải "đã gửi": nếu Product Man chốt xen sau đó thì lượt ghé sau PHẢI thoát sớm ở đầu lượt ghé (Hub mới hơn ⇒ bỏ lượt,
    /// ghi nhận mốc, không gửi lệnh chốt nào). Trước sửa, <c>daTungGuiChot</c> suy từ <c>Pha == chot</c> nên đầu lượt ghé bỏ qua so mốc oan; nay theo cờ <c>ChotDaGui</c> của tiến độ.
    /// </summary>
    [Fact]
    public async Task E2_PhaChotMaChuaGui_ProductManChotXen_ThoatSomDauLuotGhe_KhongGuiLenhChot()
    {
        for (var i = 1; i <= 60; i++) { Sh.Them(i); }
        _k.Shops(true, Shop);
        _k.Hub.ProductManChot(Sh.ShopId, Sh);
        _k.Dh.Tien(TimeSpan.FromHours(1));
        for (var i = 7; i <= 9; i++) { Sh.Xoa(i); }                                                         // 3 SP xoá thật ⇒ nghi vấn ⇒ có việc đánh mất
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        var hoiSeller = 0;
        var chanSellerLanHai = true;
        var goc = _k.Sv.LaySellerShopsTuHub!;
        _k.Sv.LaySellerShopsTuHub = ct => ++hoiSeller == 2 && chanSellerLanHai ? Task.FromResult<IReadOnlyList<SellerShopTrenHub>?>(null) : goc(ct);   // lần hỏi thứ HAI của mỗi lượt ghé (ngay trước chốt) Hub không trả lời
        for (var i = 0; i < 14 && _k.TienDo(Shop) is not { Pha: DocDanSp.PhaChot }; i++)
        {
            hoiSeller = 0;
            _k.Dh.Tien(TimeSpan.FromHours(3));
            await _k.ChayGhe(_k.Vong(seed: 1 + i), Shop);
            if (_k.TienDo(Shop) is null) { break; }
        }

        var td = _k.TienDo(Shop);
        Assert.Equal(DocDanSp.PhaChot, td?.Pha);
        Assert.False(td!.ChotDaGui);                                                                        // chưa gửi lệnh chốt nào
        Assert.Equal(0, _k.Hub.Dem("chot"));

        chanSellerLanHai = false;
        _k.Dh.Tien(TimeSpan.FromHours(2));
        _k.Hub.ProductManChot(Sh.ShopId, Sh);                                                               // Product Man chốt xen SAU khi lượt đọc bắt đầu
        _k.Dh.Tien(TimeSpan.FromHours(2));
        hoiSeller = 0;
        await _k.ChayGhe(_k.Vong(seed: 90), Shop);

        Assert.True(_k.CoLog("SAU khi lượt đọc dở này bắt đầu"));                                           // thoát sớm Ở ĐẦU lượt ghé
        Assert.Equal(0, _k.Hub.Dem("chot"));                                                                // không gửi lệnh chốt nào
        Assert.Null(_k.TienDo(Shop));
        Assert.NotNull(_k.D(Shop).SpSyncAt);
    }

    /// <summary>
    /// E4: mỗi lượt ghé có đọc trang thì log MỘT dòng cho mỗi danh sách về tỷ lệ SP không có createdAt (để biết luật SP-mới-đăng D4 có tác dụng ngoài thật không), và dòng log của trang nói gọn khi total KHÁC các trang trước.
    /// </summary>
    [Fact]
    public async Task E4_LogTyLeSpKhongCoCreatedAtMoiDanhSach_VaTotalDoiGiuaCacTrang()
    {
        Sh.Co = 12;
        for (var i = 1; i <= 30; i++) { Sh.Them(i); }
        for (var i = 1; i <= 5; i++) { Sh.Them(900 + i, "draft", moiDang: i % 2 == 0); }
        _k.Shops(true, Shop);
        _k.Sv.Settings.SetSpTrangMoiLuot(5);
        var n = 0;
        Sh.TruocYeuCau = loai => { if (loai == "trang" && ++n == 2) { Sh.Them(5000, "live", moiDang: true); } };   // total live đổi giữa hai trang (request trang thứ hai)
        await _k.ChayGhe(_k.Vong(seed: 1), Shop);
        var log = _k.TatCaLog();
        Assert.Matches(@"danh sách SP đang bán: \d+/\d+ SP đọc ở lượt ghé này KHÔNG có createdAt", log);
        Assert.Contains("lớn nhất các trang trước", log);                                                  // total trang 2 (31) khác total trang 1 (30)
    }
}
