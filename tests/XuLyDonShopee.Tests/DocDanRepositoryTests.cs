using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Kho "ĐỌC DẦN" (B2): bảng <c>sp_doc_dan</c> / <c>sp_doc_dan_da_thay</c> / <c>sp_doc_dan_nghi_van</c> / <c>sp_phanh</c> + cột <c>account_shops.sp_bat</c> — migration DB cũ, bản cũ mở DB mới, MỘT lượt ghé = MỘT transaction,
/// <c>UpsertShops</c> không làm mất tick, quên shop / xoá shop / xoá tài khoản dọn các bảng này.
/// </summary>
public class DocDanRepositoryTests
{
    private const long Acc = 1;
    private static readonly DateTime T0 = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);

    private static (ResultsRepository R, TempDatabase T) Dung(params string[] logins)
    {
        var temp = new TempDatabase();
        var r = new ResultsRepository(temp.Open());
        r.UpsertShops(Acc, logins.Select((l, i) => new ShopListItem((100 + i).ToString(), "Tên " + l, l)).ToList());
        return (r, temp);
    }

    private static long Dem(TempDatabase t, string bang, string where = "1=1")
    {
        using var conn = t.Open().OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {bang} WHERE {where};";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void B2_DbCu_KhongCoBangDocDanVaCotSpBat_DuocTaoBang_KhongMatDong_TickMacDinhTat()
    {
        using var temp = new TempDatabase();
        var cs = new SqliteConnectionStringBuilder { DataSource = temp.Path }.ToString();
        using (var conn = new SqliteConnection(cs))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            // account_shops của bản đang dùng (có sp_* của plan 2026-11-30 nhưng chưa có sp_bat) + KHÔNG có bảng đọc dần nào.
            cmd.CommandText = @"CREATE TABLE account_shops (account_id INTEGER NOT NULL, shop_login TEXT NOT NULL, shop_name TEXT, updated_at TEXT, sp_sync_at TEXT, sp_yeu_cau TEXT, UNIQUE(account_id, shop_login));
INSERT INTO account_shops (account_id, shop_login, shop_name, updated_at, sp_sync_at) VALUES (1, 'shop.cu', 'Shop Cũ', '2020-01-01T00:00:00.0000000', '2026-11-01T00:00:00.0000000');";
            cmd.ExecuteNonQuery();
        }

        var r = new ResultsRepository(temp.Open());
        var d = r.GetDongBoSp(1, "shop.cu")!;
        Assert.Equal("Shop Cũ", d.ShopName);
        Assert.NotNull(d.SpSyncAt);                                      // dữ liệu cũ còn nguyên
        Assert.False(d.SpBat);                                           // MẶC ĐỊNH TẮT
        foreach (var bang in new[] { "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van", "sp_phanh" }) { Assert.Equal(0, Dem(temp, bang)); }
        _ = new ResultsRepository(temp.Open());                          // idempotent
        Assert.Null(r.GetTienDoDocDan(1, "shop.cu"));
        Assert.Null(r.GetPhanh(1));
    }

    [Fact]
    public void B2_BanCuMoDbMoi_CacCauLenhCuVanChay_CotVaBangMoiKhongCanThiet()
    {
        using var temp = new TempDatabase();
        _ = new ResultsRepository(temp.Open());   // DB MỚI (đủ cột / bảng mới)
        var cs = new SqliteConnectionStringBuilder { DataSource = temp.Path }.ToString();
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        // Một bản app CŨ không biết sp_bat / bảng đọc dần: các câu lệnh của nó (chèn bằng danh sách cột cũ, đọc cột cũ) vẫn chạy được trên DB mới — cột mới có DEFAULT, bảng mới bị bỏ qua.
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, shop_name, updated_at) VALUES (9, 'x', 'X', '2026-12-01T00:00:00.0000000');
UPDATE account_shops SET shop_name = 'Y' WHERE account_id = 9 AND shop_login = 'x';
INSERT INTO account_shops (account_id, shop_login, updated_at, sp_sync_at) VALUES (9, 'z', '2026-12-01T00:00:00.0000000', '2026-12-01T00:00:00.0000000')
    ON CONFLICT(account_id, shop_login) DO UPDATE SET sp_sync_at = '2026-12-02T00:00:00.0000000';";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT shop_name, sp_bat FROM account_shops WHERE account_id = 9 AND shop_login = 'x';";
        using var rd = cmd.ExecuteReader();
        Assert.True(rd.Read());
        Assert.Equal("Y", rd.GetString(0));
        Assert.Equal(0, rd.GetInt32(1));
    }

    [Fact]
    public void B2_UpsertShops_ChayLaiMoiVong_KhongLamMatTick_VaCacHamGhiKhacCungKhong()
    {
        var (r, t) = Dung("a", "b");
        using var _ = t;
        r.DatSpBat(Acc, "a", true);
        for (var i = 0; i < 3; i++) { r.UpsertShops(Acc, new[] { new ShopListItem("100", "Tên a", "a"), new ShopListItem("101", "Tên b", "b") }); }
        Assert.True(r.GetDongBoSp(Acc, "a")!.SpBat);
        Assert.False(r.GetDongBoSp(Acc, "b")!.SpBat);
        r.SetReturnCount(Acc, "a", 7);
        r.SetTraHangConSot(Acc, "a", true, "tran");
        r.GhiDongBoSpLoi(Acc, "a", "x");
        r.GhiDongBoSpTienTrien(Acc, "a", "777", true, "Tên");
        Assert.True(r.GetDongBoSp(Acc, "a")!.SpBat);
        Assert.Equal("777", r.GetDongBoSp(Acc, "a")!.SpShopId);
        Assert.Null(r.GetDongBoSp(Acc, "a")!.SpSyncLoi);                 // tiến triển xoá lỗi cũ
        Assert.Equal(0, r.GetDongBoSp(Acc, "a")!.SpSyncLanLoi);
        Assert.Null(r.GetDongBoSp(Acc, "a")!.SpSyncAt);                  // KHÔNG đụng sp_sync_at (chỉ chốt mới ghi)
    }

    [Fact]
    public void B2_DatSpBat_GhiDuocCaKhiShopChuaCoDong_VaTatCaChiDoiDongKhacGiaTri()
    {
        var (r, t) = Dung("a", "b", "c");
        using var _ = t;
        r.DatSpBat(Acc, "moi", true);                                    // shop chưa có dòng ⇒ UPSERT tạo dòng, không ném
        Assert.True(r.GetDongBoSp(Acc, "moi")!.SpBat);
        Assert.Equal(3, r.DatSpBatTatCa(Acc, true));                   // 3 dòng cũ đổi (dòng "moi" đã bật rồi: không đếm)
        Assert.All(r.GetDongBoSpTheoTaiKhoan(Acc), d => Assert.True(d.SpBat));
        Assert.Equal(4, r.DatSpBatTatCa(Acc, false));
        Assert.All(r.GetDongBoSpTheoTaiKhoan(Acc), d => Assert.False(d.SpBat));
        r.DatSpBat(Acc + 1, "a", true);                                  // tài khoản khác không bị đụng
        Assert.False(r.GetDongBoSp(Acc, "a")!.SpBat);
        r.DatSpBat(Acc, "  ", true);                                     // nhãn rỗng: bỏ, không ném
    }

    private static TienDoDocDan TienDo(string login = "a", string pha = "live", string? cursor = "c48", int soGhe = 1)
        => DocDanSp.LuotMoi(login, "777", "https://hub", T0) with { Pha = pha, Cursor = cursor, SoGhe = soGhe, TotalLive = 500, Size = 48, SoTrang = 1, TongDong = 48 };

    [Fact]
    public void B2_LuuGheSp_MotTransaction_RoiDocLaiDungTungTruong()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        var nv = new[] { new NghiVanSp(5, true, 1, 2, "g1", null), new NghiVanSp(6, false, 0, 0, null, "con") };
        r.LuuGheSp(Acc, TienDo(), true, new[] { (1L, "live"), (2L, "draft") }, nv, T0.AddMinutes(1));

        var td = r.GetTienDoDocDan(Acc, "a")!;
        Assert.Equal(("777", "https://hub", "live", "c48", 48, 1, 500L, 1), (td.ShopId, td.HubUrl, td.Pha, td.Cursor, td.Size, td.SoTrang, td.TotalLive, td.SoGhe));
        Assert.Equal(T0, td.BatDauUtc);
        Assert.Equal(T0.AddMinutes(1), td.CapNhatUtc);
        Assert.Equal(new Dictionary<long, string> { [1] = "live", [2] = "draft" }, r.GetDaThay(Acc, "a"));
        Assert.Equal(2, r.DemDaThay(Acc, "a"));
        var got = r.GetNghiVan(Acc, "a");
        Assert.Equal(nv.Select(n => n.ItemId), got.Select(n => n.ItemId));
        Assert.Equal(nv[0], got[0]);
        Assert.Equal(nv[1], got[1]);
        Assert.Single(r.GetTienDoDocDanTheoTaiKhoan(Acc));
        Assert.Empty(r.GetTienDoDocDanTheoTaiKhoan(Acc + 1));
    }

    [Fact]
    public void B2_LuuGheSp_LoiGiuaChung_RollbackCaGiaoDich_KhongGhiNuaChung()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        r.LuuGheSp(Acc, TienDo(cursor: "c-cu"), true, new[] { (1L, "live") }, null, T0);
        // Lượt ghé sau: tiến độ mới + một dòng "đã thấy" có status NULL (vi phạm NOT NULL) ⇒ ném ⇒ KHÔNG có gì được ghi (cursor vẫn là cũ, không dòng đã thấy mới).
        Assert.ThrowsAny<Exception>(() => r.LuuGheSp(Acc, TienDo(cursor: "c-moi", soGhe: 2), false, new[] { (2L, "live"), (3L, null!) }, null, T0.AddHours(1)));
        Assert.Equal("c-cu", r.GetTienDoDocDan(Acc, "a")!.Cursor);
        Assert.Equal(1, r.GetTienDoDocDan(Acc, "a")!.SoGhe);
        Assert.Equal(new long[] { 1 }, r.GetDaThay(Acc, "a").Keys.ToArray());
    }

    [Fact]
    public void B2_LuuGheSp_BatDauMoi_XoaDaThayVaNghiVanCuCuaLuotTruoc_KhongLuotCoThiGiu()
    {
        var (r, t) = Dung("a", "b");
        using var _ = t;
        r.LuuGheSp(Acc, TienDo(), true, new[] { (1L, "live") }, new[] { new NghiVanSp(9, false, 0, 0, null, null) }, T0);
        r.LuuGheSp(Acc, TienDo("b"), true, new[] { (7L, "live") }, null, T0);
        r.LuuGheSp(Acc, TienDo(soGhe: 2), false, new[] { (2L, "live") }, null, T0.AddHours(1));
        Assert.Equal(new long[] { 1, 2 }, r.GetDaThay(Acc, "a").Keys.OrderBy(x => x).ToArray());   // lượt dở: cộng dồn
        Assert.Single(r.GetNghiVan(Acc, "a"));
        r.LuuGheSp(Acc, TienDo(soGhe: 1), true, new[] { (50L, "live") }, null, T0.AddDays(1));     // lượt MỚI
        Assert.Equal(new long[] { 50 }, r.GetDaThay(Acc, "a").Keys.ToArray());
        Assert.Empty(r.GetNghiVan(Acc, "a"));
        Assert.Equal(new long[] { 7 }, r.GetDaThay(Acc, "b").Keys.ToArray());                      // shop khác không bị đụng
    }

    [Fact]
    public void B2_LuuGheSp_GhiDeNghiVanTheoItemId_KhongNhanDoi()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        r.LuuGheSp(Acc, TienDo(), true, [], new[] { new NghiVanSp(5, false, 0, 0, null, null) }, T0);
        r.LuuGheSp(Acc, TienDo(soGhe: 2), false, [], new[] { new NghiVanSp(5, false, 1, 0, "g1", null) }, T0);
        var n = Assert.Single(r.GetNghiVan(Acc, "a"));
        Assert.Equal((1, "g1"), (n.SoLanKhongCon, n.GheCuoi));
    }

    [Fact]
    public void B2_XoaTienDo_BaBang_ChiShopDo_Idempotent()
    {
        var (r, t) = Dung("a", "b");
        using var _ = t;
        r.LuuGheSp(Acc, TienDo(), true, new[] { (1L, "live") }, new[] { new NghiVanSp(9, false, 0, 0, null, null) }, T0);
        r.LuuGheSp(Acc, TienDo("b"), true, new[] { (7L, "live") }, null, T0);
        r.XoaTienDoDocDan(Acc, "a");
        r.XoaTienDoDocDan(Acc, "a");
        r.XoaTienDoDocDan(Acc, "  ");
        Assert.Null(r.GetTienDoDocDan(Acc, "a"));
        Assert.Empty(r.GetDaThay(Acc, "a"));
        Assert.Empty(r.GetNghiVan(Acc, "a"));
        Assert.NotNull(r.GetTienDoDocDan(Acc, "b"));
        Assert.Equal(1, r.DemDaThay(Acc, "b"));
    }

    [Fact]
    public void B2_Phanh_GhiRoiDoc_MocUtc_VaGhiDe()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        Assert.Null(r.GetPhanh(Acc));
        r.GhiPhanh(Acc, new PhanhSp(2, 1, 1, T0.AddHours(24), "429 ở 2 vòng liên tiếp"));
        var p = r.GetPhanh(Acc)!;
        Assert.Equal((2, 1, 1, "429 ở 2 vòng liên tiếp"), (p.TrangMoiLuot, p.VongSach, p.Vong429LienTiep, p.LyDo));
        Assert.Equal(T0.AddHours(24), p.ChanToiUtc);
        Assert.Equal(DateTimeKind.Utc, p.ChanToiUtc!.Value.Kind);
        r.GhiPhanh(Acc, new PhanhSp(3, 0, 0, null, null));
        Assert.Null(r.GetPhanh(Acc)!.ChanToiUtc);
        Assert.Null(r.GetPhanh(Acc + 1));                                // phanh theo TÀI KHOẢN
    }

    [Fact]
    public void B2_QuenShop_XoaTienDoNhungGiuPhanhVaTick()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        r.DatSpBat(Acc, "a", true);
        r.LuuGheSp(Acc, TienDo(), true, new[] { (1L, "live") }, null, T0);
        r.GhiPhanh(Acc, new PhanhSp(1, 0, 1, null, null));
        r.XoaShopIdCuaTaiKhoan(Acc);
        Assert.Null(r.GetTienDoDocDan(Acc, "a"));
        Assert.Equal(0, Dem(t, "sp_doc_dan_da_thay"));
        Assert.NotNull(r.GetPhanh(Acc));                                  // phanh theo tài khoản/IP — không phải bằng chứng "shop cũ"
        Assert.True(r.GetDongBoSp(Acc, "a")!.SpBat);
    }

    /// <summary>
    /// A5 (vòng sửa 1): ĐỔI KIỂU ĐĂNG NHẬP (<c>XoaShopCuaTaiKhoan</c>) xoá tiến độ đọc dần của shop cũ nhưng GIỮ phanh — chặn 24 giờ là của TÀI KHOẢN (một trình duyệt, một IP), không phải của shop;
    /// nếu xoá thì đổi kiểu đăng nhập thành cách "rửa" lệnh chặn. Chỉ xoá TÀI KHOẢN mới xoá phanh (xem <c>B2_XoaTaiKhoan_DonBangDocDan_KeCaPhanh</c>).
    /// </summary>
    [Fact]
    public void B2_XoaShopCuaTaiKhoan_DoiKieuDangNhap_XoaTienDoNhungGiuNguyenPhanh_KhongDungTaiKhoanKhac()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        r.UpsertShops(Acc + 1, new[] { new ShopListItem("1", "T", "z") });
        r.LuuGheSp(Acc, TienDo(), true, new[] { (1L, "live") }, new[] { new NghiVanSp(9, false, 0, 0, null, null) }, T0);
        r.LuuGheSp(Acc + 1, TienDo("z"), true, new[] { (2L, "live") }, null, T0);
        var chan = new DateTime(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc);
        r.GhiPhanh(Acc, new PhanhSp(1, 0, 2, chan, "429 hai vòng"));
        r.GhiPhanh(Acc + 1, new PhanhSp(2, 0, 0, null, null));
        r.XoaShopCuaTaiKhoan(Acc);
        Assert.Null(r.GetTienDoDocDan(Acc, "a"));                         // tiến độ của shop cũ: xoá
        Assert.Equal(0, r.DemDaThay(Acc, "a"));
        Assert.Empty(r.GetNghiVan(Acc, "a"));
        var phanh = r.GetPhanh(Acc);
        Assert.NotNull(phanh);                                            // phanh: GIỮ
        Assert.Equal(chan, phanh!.ChanToiUtc);
        Assert.Equal("429 hai vòng", phanh.LyDo);
        Assert.Equal(2, phanh.Vong429LienTiep);
        Assert.NotNull(r.GetTienDoDocDan(Acc + 1, "z"));
        Assert.NotNull(r.GetPhanh(Acc + 1));
    }

    [Fact]
    public void B2_XoaTaiKhoan_DonBangDocDan_KeCaPhanh()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        r.LuuGheSp(Acc, TienDo(), true, new[] { (1L, "live") }, new[] { new NghiVanSp(9, false, 0, 0, null, null) }, T0);
        r.GhiPhanh(Acc, new PhanhSp(1, 0, 1, null, null));
        r.XoaTienDoDocDanCuaTaiKhoan(Acc);
        Assert.Equal(0, Dem(t, "sp_doc_dan"));
        Assert.Equal(0, Dem(t, "sp_doc_dan_da_thay"));
        Assert.Equal(0, Dem(t, "sp_doc_dan_nghi_van"));
        Assert.Equal(0, Dem(t, "sp_phanh"));
    }

    [Fact]
    public void B2_DoiNhanShop_MangTienDoTheoNhanMoi()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        r.LuuGheSp(Acc, TienDo(), true, new[] { (1L, "live") }, new[] { new NghiVanSp(9, false, 0, 0, null, null) }, T0);
        r.DoiNhanShop(Acc, "a", "a2");
        Assert.Null(r.GetTienDoDocDan(Acc, "a"));
        Assert.NotNull(r.GetTienDoDocDan(Acc, "a2"));
        Assert.Equal(1, r.DemDaThay(Acc, "a2"));
        Assert.Single(r.GetNghiVan(Acc, "a2"));
    }

    [Fact]
    public void B2_XoaMocThu_BoLanThuVaLoiLienTiep_ChoLuotMoiBatDauNgay()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        r.BatDauThuDongBoSp(Acc, "a", T0);
        r.GhiDongBoSpLoi(Acc, "a", "x");
        r.XoaMocThuDongBoSp(Acc, "a");
        var d = r.GetDongBoSp(Acc, "a")!;
        Assert.Null(d.SpSyncThuAt);
        Assert.Equal(0, d.SpSyncLanLoi);
        Assert.Equal("x", d.SpSyncLoi);                                  // chỉ bỏ mốc + đếm; lý do lỗi vẫn cho người dùng đọc
    }

    [Fact]
    public void B2_GhiLoi_SoLanLoiThem_CongDungSoLan_ChoLoiNangConTro()
    {
        var (r, t) = Dung("a");
        using var _ = t;
        r.GhiDongBoSpLoi(Acc, "a", "x", tinhLanLoi: true, soLanLoiThem: 20);
        Assert.Equal(20, r.GetDongBoSp(Acc, "a")!.SpSyncLanLoi);
        Assert.Equal(TimeSpan.FromDays(14), LichDongBoSp.KhoangChoThuLai(20, 14));   // 20 lỗi ⇒ khoảng chờ chạm TRẦN N ngày (tự động chờ hết N ngày)
        r.GhiDongBoSpLoi(Acc, "a", "y", tinhLanLoi: false, soLanLoiThem: 50);
        Assert.Equal(20, r.GetDongBoSp(Acc, "a")!.SpSyncLanLoi);         // ghi chú không tính
    }
}
