using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Cột "Đồng bộ SP" của <c>account_shops</c>: migration DB cũ, các hàm ghi KHÔNG làm mất cột của nhau (đặc biệt <c>UpsertShops</c> chạy lại ở MỖI vòng),
/// và luật so-sánh-rồi-xoá của yêu cầu (<c>sp_yeu_cau</c>) — bấm nút giữa lúc đang đồng bộ thì yêu cầu mới KHÔNG được xoá.
/// </summary>
public class DongBoSpRepositoryTests
{
    private const long Acc = 1;
    private static readonly DateTime T0 = new(2026, 11, 30, 3, 0, 0, DateTimeKind.Utc);

    private static ShopListItem Shop(string login, string name, string id = "")
        => new(id, name, login);

    private static (ResultsRepository R, TempDatabase T) Dung(params string[] logins)
    {
        var temp = new TempDatabase();
        var r = new ResultsRepository(temp.Open());
        r.UpsertShops(Acc, logins.Select((l, i) => Shop(l, "Tên " + l, (100 + i).ToString())).ToList());
        return (r, temp);
    }

    [Fact]
    public void DbCu_ThieuCotDongBoSp_DuocThemCot_KhongMatDong_MacDinhDungHuong()
    {
        using var temp = new TempDatabase();
        var cs = new SqliteConnectionStringBuilder { DataSource = temp.Path }.ToString();
        using (var conn = new SqliteConnection(cs))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            // account_shops CŨ: không có BẤT KỲ cột sp_* nào.
            cmd.CommandText = @"CREATE TABLE account_shops (account_id INTEGER NOT NULL, shop_login TEXT NOT NULL, shop_name TEXT, updated_at TEXT, UNIQUE(account_id, shop_login));
INSERT INTO account_shops (account_id, shop_login, shop_name, updated_at) VALUES (1, 'shop.cu', 'Shop Cũ', '2020-01-01T00:00:00.0000000');";
            cmd.ExecuteNonQuery();
        }

        var r = new ResultsRepository(temp.Open());   // mở = chạy migration
        var d = r.GetDongBoSp(1, "shop.cu");
        Assert.NotNull(d);
        Assert.Equal("Shop Cũ", d!.ShopName);
        Assert.Null(d.SpSyncAt);
        Assert.Null(d.SpSyncThuAt);
        Assert.Null(d.SpSyncLoi);
        Assert.Null(d.SpShopId);
        Assert.Null(d.SpYeuCau);
        Assert.Equal(0, d.SpYeuCauLan);
        Assert.False(d.SpDaTuGhep);
        Assert.Null(d.SpGhepThuAt);

        // Chạy lại migration lần nữa: idempotent.
        _ = new ResultsRepository(temp.Open());
    }

    [Fact]
    public void UpsertShops_ChayLaiMoiVong_KhongLamMatCotDongBoSp()
    {
        var (r, temp) = Dung("shop.a", "shop.b");
        using (temp)
        {
            r.DatYeuCauDongBoSp(Acc, "MA1");
            r.BatDauThuDongBoSp(Acc, "shop.a", T0);
            r.GhiDongBoSpThanhCong(Acc, "shop.a", "777", T0, yeuCauDaDoc: null);
            r.GhiDongBoSpLoi(Acc, "shop.b", "lỗi cũ");
            r.DatDaTuGhep(Acc, "shop.a");
            r.GhiMocThuGhep(Acc, "shop.a", T0);

            // Vòng sau đọc lại picker: UpsertShops chạy lại (đổi tên + thứ tự) — phải chỉ sửa cột của nó.
            r.UpsertShops(Acc, new[] { Shop("shop.b", "Tên mới B", "bbb"), Shop("shop.a", "Tên mới A", "aaa") });

            var a = r.GetDongBoSp(Acc, "shop.a")!;
            Assert.Equal("Tên mới A", a.ShopName);
            Assert.Equal(T0, a.SpSyncAt);
            Assert.Equal(T0, a.SpSyncThuAt);
            Assert.Equal("777", a.SpShopId);
            Assert.Equal("MA1", a.SpYeuCau);       // yêu cầu chưa xoá (đọc "null" lúc thành công) ⇒ còn nguyên
            Assert.True(a.SpDaTuGhep);
            Assert.Equal(T0, a.SpGhepThuAt);
            var b = r.GetDongBoSp(Acc, "shop.b")!;
            Assert.Equal("lỗi cũ", b.SpSyncLoi);
            Assert.Equal("MA1", b.SpYeuCau);
        }
    }

    [Fact]
    public void CacHamGhiKhac_SetReturnCount_SetTraHangConSot_KhongLamMatCotDongBoSp()
    {
        var (r, temp) = Dung("shop.a");
        using (temp)
        {
            r.GhiDongBoSpThanhCong(Acc, "shop.a", "777", T0, null);
            r.DatYeuCauDongBoSp(Acc, "MA1");

            r.SetReturnCount(Acc, "shop.a", 12);
            r.SetTraHangConSot(Acc, "shop.a", true, "tran");

            var a = r.GetDongBoSp(Acc, "shop.a")!;
            Assert.Equal(T0, a.SpSyncAt);
            Assert.Equal("777", a.SpShopId);
            Assert.Equal("MA1", a.SpYeuCau);
        }
    }

    [Fact]
    public void DoiNhanShop_MangCotDongBoSpTheoNhanMoi()
    {
        var (r, temp) = Dung("cu");
        using (temp)
        {
            r.GhiDongBoSpThanhCong(Acc, "cu", "777", T0, null);
            r.DoiNhanShop(Acc, "cu", "moi");
            Assert.Null(r.GetDongBoSp(Acc, "cu"));
            Assert.Equal("777", r.GetDongBoSp(Acc, "moi")!.SpShopId);
        }
    }

    // ───────── Yêu cầu của nút ─────────

    [Fact]
    public void DatYeuCau_MoiShopCuaTaiKhoan_VaKhongDungTaiKhoanKhac()
    {
        var (r, temp) = Dung("a", "b", "c");
        using (temp)
        {
            r.UpsertShops(2, new[] { Shop("x", "X") });
            Assert.Equal(3, r.DatYeuCauDongBoSp(Acc, "MA1"));
            Assert.All(r.GetDongBoSpTheoTaiKhoan(Acc), d => { Assert.Equal("MA1", d.SpYeuCau); Assert.Equal(0, d.SpYeuCauLan); });
            Assert.Null(r.GetDongBoSp(2, "x")!.SpYeuCau);
            Assert.Equal(0, r.DatYeuCauDongBoSp(99, "MA1"));   // tài khoản chưa có shop ⇒ 0 (nút báo rõ, không đặt gì)
        }
    }

    [Fact]
    public void DatYeuCau_BamLanHai_KhongNhanDoi_ChiDoiMaVaResetLan()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.DatYeuCauDongBoSp(Acc, "MA1");
            r.BatDauThuDongBoSp(Acc, "a", T0);
            Assert.Equal(1, r.GetDongBoSp(Acc, "a")!.SpYeuCauLan);

            r.DatYeuCauDongBoSp(Acc, "MA2");
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal("MA2", d.SpYeuCau);
            Assert.Equal(0, d.SpYeuCauLan);
            Assert.Single(r.GetDongBoSpTheoTaiKhoan(Acc));
        }
    }

    [Fact]
    public void BatDauThu_CongLanChiKhiCoYeuCau_VaGhiMocThu()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.BatDauThuDongBoSp(Acc, "a", T0);      // không có yêu cầu: chỉ ghi mốc thử
            var d0 = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal(T0, d0.SpSyncThuAt);
            Assert.Equal(0, d0.SpYeuCauLan);

            r.DatYeuCauDongBoSp(Acc, "MA1");
            r.BatDauThuDongBoSp(Acc, "a", T0.AddHours(1));
            r.BatDauThuDongBoSp(Acc, "a", T0.AddHours(2));
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal(2, d.SpYeuCauLan);
            Assert.Equal(T0.AddHours(2), d.SpSyncThuAt);
            Assert.Null(d.SpSyncAt);                // thử KHÔNG phải thành công
        }
    }

    [Fact]
    public void GhiThanhCong_XoaYeuCau_CHIKhiVanBangMaDaDoc()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.DatYeuCauDongBoSp(Acc, "MA1");
            r.BatDauThuDongBoSp(Acc, "a", T0);
            // Lúc bắt đầu lượt đọc "MA1"; thành công với đúng mã đó ⇒ xoá yêu cầu + reset lần.
            r.GhiDongBoSpThanhCong(Acc, "a", "777", T0, "MA1");
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Null(d.SpYeuCau);
            Assert.Equal(0, d.SpYeuCauLan);
            Assert.Equal(T0, d.SpSyncAt);
            Assert.Equal("777", d.SpShopId);
        }
    }

    [Fact]
    public void GhiThanhCong_NguoiDungBamLaiGiuaLuot_YeuCauMoiConNguyen()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.DatYeuCauDongBoSp(Acc, "MA1");
            r.BatDauThuDongBoSp(Acc, "a", T0);       // lượt đọc "MA1"
            r.DatYeuCauDongBoSp(Acc, "MA2");         // GIỮA LƯỢT người dùng bấm lại
            r.GhiDongBoSpThanhCong(Acc, "a", "777", T0.AddMinutes(3), "MA1");

            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal("MA2", d.SpYeuCau);         // KHÔNG bị xoá oan
            Assert.Equal(0, d.SpYeuCauLan);          // và lần thử của yêu cầu mới vẫn là 0
            Assert.Equal(T0.AddMinutes(3), d.SpSyncAt);
        }
    }

    [Fact]
    public void GhiThanhCong_KhongCoYeuCauLucBatDau_KhongXoaYeuCauBamSau()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.BatDauThuDongBoSp(Acc, "a", T0);       // tự động, không có yêu cầu
            r.DatYeuCauDongBoSp(Acc, "MA9");         // người dùng bấm giữa lượt
            r.GhiDongBoSpThanhCong(Acc, "a", "777", T0, null);
            Assert.Equal("MA9", r.GetDongBoSp(Acc, "a")!.SpYeuCau);
        }
    }

    [Fact]
    public void GhiLoi_GhiLyDoNhungKhongDungSpSyncAt()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.GhiDongBoSpThanhCong(Acc, "a", "777", T0, null);
            r.GhiDongBoSpLoi(Acc, "a", "Hub từ chối");
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal("Hub từ chối", d.SpSyncLoi);
            Assert.Equal(T0, d.SpSyncAt);            // lần đồng bộ ĐƯỢC gần nhất vẫn là mốc cũ
            // Thành công sau đó xoá lỗi.
            r.GhiDongBoSpThanhCong(Acc, "a", "777", T0.AddDays(1), null);
            Assert.Null(r.GetDongBoSp(Acc, "a")!.SpSyncLoi);
        }
    }

    [Fact]
    public void BoYeuCau_CASTheoMa()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.DatYeuCauDongBoSp(Acc, "MA1");
            r.BoYeuCauDongBoSp(Acc, "a", "MA-KHAC");   // mã không khớp ⇒ giữ
            Assert.Equal("MA1", r.GetDongBoSp(Acc, "a")!.SpYeuCau);
            r.GhiDongBoSpLoi(Acc, "a", "lý do");
            r.BoYeuCauDongBoSp(Acc, "a", "MA1");
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Null(d.SpYeuCau);
            Assert.Equal("lý do", d.SpSyncLoi);        // giữ sp_sync_loi để người dùng thấy lý do
        }
    }

    [Fact]
    public void GhiSpSyncAtTuHub_VaDatDaTuGhep_VaMocThuGhep_KhongDungCotKhac()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.GhiDongBoSpLoi(Acc, "a", "lỗi");
            r.GhiSpSyncAtTuHub(Acc, "a", T0);
            r.DatDaTuGhep(Acc, "a");
            r.GhiMocThuGhep(Acc, "a", T0.AddHours(2));
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal(T0, d.SpSyncAt);
            Assert.True(d.SpDaTuGhep);
            Assert.Equal(T0.AddHours(2), d.SpGhepThuAt);
            Assert.Null(d.SpSyncLoi);                       // H1: mốc mới từ Hub xoá lỗi cũ
            Assert.Null(d.SpShopId);
        }
    }

    // ═════════════ Vòng sửa 1 ═════════════

    [Fact]
    public void S1_QuenShop_XoaMoiCotSp_KeCaDongCoShopIdNullMaSpKhacNull()
    {
        var (r, temp) = Dung("vao.thang", "sub.b");
        using (temp)
        {
            // Dòng 1: có shop_id (kiểu vào thẳng) + đủ dấu vết đồng bộ SP của shop CŨ.
            r.UpsertShopsTheoKieu(Acc, new[] { new ShopListItem("111", "Shop NHẦM", "vao.thang") }, KieuDangNhap.VaoThang);
            r.GhiDongBoSpThanhCong(Acc, "vao.thang", "111", T0, null, tenKhop: true);
            r.DatDaTuGhep(Acc, "vao.thang");
            r.GhiMocThuGhep(Acc, "vao.thang", T0);
            r.GhiDongBoSpLoi(Acc, "vao.thang", "x");
            r.DatYeuCauDongBoSp(Acc, "MA1");
            // Dòng 2: shop_id NULL (subaccount) mà sp_* khác null — ca mà bản đầu (chỉ xoá shop_id) bỏ sót.
            r.GhiDongBoSpThanhCong(Acc, "sub.b", "222", T0, null, tenKhop: true);
            r.DatDaTuGhep(Acc, "sub.b");
            Assert.Null(r.GetDongBoSp(Acc, "sub.b")!.ShopId);

            var so = r.XoaShopIdCuaTaiKhoan(Acc);

            Assert.Equal(2, so);
            foreach (var login in new[] { "vao.thang", "sub.b" })
            {
                var d = r.GetDongBoSp(Acc, login)!;
                Assert.Null(d.ShopId);
                Assert.Null(d.SpSyncAt); Assert.Null(d.SpSyncThuAt); Assert.Null(d.SpSyncLoi); Assert.Null(d.SpShopId);
                Assert.Null(d.SpYeuCau); Assert.Equal(0, d.SpYeuCauLan); Assert.False(d.SpDaTuGhep); Assert.Null(d.SpGhepThuAt);
                Assert.False(d.SpTenKhop); Assert.Equal(0, d.SpSyncLanLoi); Assert.Null(d.SpYeuCauLuc);
                Assert.NotNull(d.ShopName);   // dòng shop + tên vẫn còn
            }
        }
    }

    [Fact]
    public void S1_QuenShop_KhongDungTaiKhoanKhac_VaKhongDemDongDaSach()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.UpsertShops(2, new[] { Shop("x", "X") });
            r.GhiDongBoSpThanhCong(2, "x", "9", T0, null);
            Assert.Equal(0, r.XoaShopIdCuaTaiKhoan(Acc));      // dòng sạch + shop_id null ⇒ không đổi gì
            Assert.Equal("9", r.GetDongBoSp(2, "x")!.SpShopId);
        }
    }

    [Fact]
    public void Hoan_VeDungMocTruoc_VaTruLanChiKhiYeuCauConLaMaDaDoc()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.GhiDongBoSpLoi(Acc, "a", "lỗi cũ");
            r.BatDauThuDongBoSp(Acc, "a", T0.AddDays(-2));                  // lần thử cũ
            var truoc = r.GetDongBoSp(Acc, "a")!.SpSyncThuAt;
            r.DatYeuCauDongBoSp(Acc, "MA1");

            r.BatDauThuDongBoSp(Acc, "a", T0);
            Assert.Equal(1, r.GetDongBoSp(Acc, "a")!.SpYeuCauLan);
            r.HoanThuDongBoSp(Acc, "a", truoc, "MA1");

            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal(truoc, d.SpSyncThuAt);                              // về ĐÚNG mốc trước lượt
            Assert.Equal(0, d.SpYeuCauLan);
            Assert.Equal("lỗi cũ", d.SpSyncLoi);                             // hoàn KHÔNG ghi lỗi, không xoá lỗi cũ
            Assert.Equal(1, d.SpSyncLanLoi);                                 // và không đụng lỗi liên tiếp
        }
    }

    [Fact]
    public void Hoan_ChuaTungThu_VeNull_KhiNguoiDungBamLaiThiKhongTruLanCuaYeuCauMoi()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.DatYeuCauDongBoSp(Acc, "MA1");
            r.BatDauThuDongBoSp(Acc, "a", T0);
            r.DatYeuCauDongBoSp(Acc, "MA2");                                 // bấm lại giữa lượt: lần của MA2 vốn là 0
            r.BatDauThuDongBoSp(Acc, "a", T0.AddMinutes(1));                 // (lượt sau đã bắt đầu → lan 1 của MA2)
            r.HoanThuDongBoSp(Acc, "a", null, "MA1");                        // hoàn lượt CŨ (đọc MA1): MA2 ≠ MA1 ⇒ KHÔNG trừ lần của MA2
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal(1, d.SpYeuCauLan);
            Assert.Null(d.SpSyncThuAt);
            Assert.Equal("MA2", d.SpYeuCau);
        }
    }

    [Fact]
    public void GhiLoi_TinhLanLoiLienTiep_ThanhCongVeKhong_GhiChuKhongTinh()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.GhiDongBoSpLoi(Acc, "a", "l1");
            r.GhiDongBoSpLoi(Acc, "a", "l2");
            Assert.Equal(2, r.GetDongBoSp(Acc, "a")!.SpSyncLanLoi);
            r.GhiDongBoSpLoi(Acc, "a", "ghi chú Hub", tinhLanLoi: false);
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal(2, d.SpSyncLanLoi);
            Assert.Equal("ghi chú Hub", d.SpSyncLoi);
            r.GhiDongBoSpThanhCong(Acc, "a", "7", T0, null, tenKhop: true);
            d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal(0, d.SpSyncLanLoi);
            Assert.True(d.SpTenKhop);
        }
    }

    [Fact]
    public void H1_GhiSpSyncAtTuHub_XoaLoiVaLanLoi()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.GhiDongBoSpLoi(Acc, "a", "lỗi cũ");
            r.GhiDongBoSpLoi(Acc, "a", "lỗi cũ 2");
            r.GhiSpSyncAtTuHub(Acc, "a", T0);
            var d = r.GetDongBoSp(Acc, "a")!;
            Assert.Equal(T0, d.SpSyncAt);
            Assert.Null(d.SpSyncLoi);
            Assert.Equal(0, d.SpSyncLanLoi);
        }
    }

    [Fact]
    public void H3_LayShopLanDocGanNhat_ChiShopCuaLanDocSau_BoShopDaRoiDanhSach()
    {
        using var temp = new TempDatabase();
        var r = new ResultsRepository(temp.Open());
        Assert.Null(r.LayShopLanDocGanNhat(Acc));                              // chưa có dòng ⇒ không xác định
        r.UpsertShops(Acc, new[] { Shop("a", "A"), Shop("b", "B"), Shop("c", "C") });
        System.Threading.Thread.Sleep(20);
        r.UpsertShops(Acc, new[] { Shop("a", "A"), Shop("c", "C") });           // lần đọc sau: b đã rời danh sách
        r.SetReturnCount(Acc, "b", 3);                                         // ghi khác KHÔNG được làm b "trẻ" lại
        r.GhiDongBoSpLoi(Acc, "b", "x");

        var ds = r.LayShopLanDocGanNhat(Acc)!;

        Assert.Equal(new[] { "a", "c" }, ds.OrderBy(x => x).ToArray());
    }

    [Fact]
    public void H3_DatYeuCau_ChiShopDuocChon_DongMocLuc_BoShopKhac()
    {
        var (r, temp) = Dung("a", "b", "c");
        using (temp)
        {
            Assert.Equal(2, r.DatYeuCauDongBoSp(Acc, "MA1", T0, new[] { "a", "c", "khong.co" }));
            Assert.Equal("MA1", r.GetDongBoSp(Acc, "a")!.SpYeuCau);
            Assert.Equal(T0, r.GetDongBoSp(Acc, "a")!.SpYeuCauLuc);
            Assert.Null(r.GetDongBoSp(Acc, "b")!.SpYeuCau);
            Assert.Null(r.GetDongBoSp(Acc, "b")!.SpYeuCauLuc);
            // Thành công xoá cả yêu cầu lẫn mốc đặt.
            r.GhiDongBoSpThanhCong(Acc, "a", "1", T0, "MA1");
            Assert.Null(r.GetDongBoSp(Acc, "a")!.SpYeuCau);
            Assert.Null(r.GetDongBoSp(Acc, "a")!.SpYeuCauLuc);
        }
    }

    [Fact]
    public void GhiKhiShopChuaCoDong_UpsertTaoDong_KhongNem()
    {
        using var temp = new TempDatabase();
        var r = new ResultsRepository(temp.Open());
        r.GhiDongBoSpLoi(Acc, "chua.co.dong", "x");
        Assert.Equal("x", r.GetDongBoSp(Acc, "chua.co.dong")!.SpSyncLoi);
    }

    [Fact]
    public void TenShopRong_KhongGhiKhongNem()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.BatDauThuDongBoSp(Acc, " ", T0);
            r.GhiDongBoSpLoi(Acc, "", "x");
            r.GhiDongBoSpThanhCong(Acc, "", "1", T0, null);
            Assert.Null(r.GetDongBoSp(Acc, " "));
            Assert.Single(r.GetDongBoSpTheoTaiKhoan(Acc));
        }
    }

    [Fact]
    public void MocLuuLaUtc_DocLaiVeUtc()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.GhiDongBoSpThanhCong(Acc, "a", "1", new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Local), null);
            Assert.Equal(DateTimeKind.Utc, r.GetDongBoSp(Acc, "a")!.SpSyncAt!.Value.Kind);
        }
    }

    // ═════════════ Vòng sửa 2 ═════════════

    [Fact]
    public void T5_GhiThanhCong_LuuTenShopInfo_QuenShopXoaCung_CoDauVetKhiKhongCoShopId()
    {
        var (r, temp) = Dung("a");
        using (temp)
        {
            r.GhiDongBoSpThanhCong(Acc, "a", "111", T0, null, tenKhop: false, tenShopInfo: "  Tên Shopee Lạ ");
            Assert.Equal("Tên Shopee Lạ", r.GetDongBoSp(Acc, "a")!.SpShopTen);

            r.GhiDongBoSpThanhCong(Acc, "a", "111", T0.AddDays(1), null, tenKhop: false, tenShopInfo: null);
            Assert.Null(r.GetDongBoSp(Acc, "a")!.SpShopTen);               // không có tên thì không giữ tên cũ (cột phản ánh LƯỢT GẦN NHẤT)

            r.GhiDongBoSpThanhCong(Acc, "a", "111", T0.AddDays(2), null, tenKhop: false, tenShopInfo: "Shop Cũ");
            r.DatDaTuGhep(Acc, "a");
            Assert.True(r.CoDauVetCanQuenShop(Acc));                       // dòng có sp_* dù shop_id null (T9)
            r.XoaShopIdCuaTaiKhoan(Acc);
            Assert.Null(r.GetDongBoSp(Acc, "a")!.SpShopTen);               // xoá cùng các cột sp_*
            Assert.False(r.CoDauVetCanQuenShop(Acc));
        }
    }

    [Fact]
    public void T7_LayShopLanDocGanNhat_ChiXetDongCoSortOrder_DongDoSetReturnCountHoacBatDauThuChenKhongLamLech()
    {
        using var temp = new TempDatabase();
        var r = new ResultsRepository(temp.Open());
        r.UpsertShops(Acc, new[] { Shop("a", "A"), Shop("b", "B") });
        System.Threading.Thread.Sleep(20);
        r.SetReturnCount(Acc, "shop.la", 3);                                // dòng MỚI, sort_order null, updated_at lớn hơn mọi lượt đọc danh sách
        r.BatDauThuDongBoSp(Acc, "shop.la2", DateTime.UtcNow);

        var ds = r.LayShopLanDocGanNhat(Acc)!;

        Assert.Equal(new[] { "a", "b" }, ds.OrderBy(x => x).ToArray());     // bản trước: chỉ còn {shop.la2} — nút chỉ đặt được cho đúng dòng lạ ấy
    }

    [Fact]
    public void T7_LayShopLanDocGanNhat_ChiCoDongKhongSortOrder_KhongXacDinh()
    {
        using var temp = new TempDatabase();
        var r = new ResultsRepository(temp.Open());
        r.SetReturnCount(Acc, "shop.la", 3);
        Assert.Null(r.LayShopLanDocGanNhat(Acc));
    }
}
