using Microsoft.Data.Sqlite;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Test <see cref="ResultsRepository"/> (tab "Shops"): UpsertShops lưu/đọc danh sách shop (login làm khóa, tên để
/// hiển thị, gọi lại cập nhật tên không trùng, login rỗng dùng ShopName làm khóa để khớp nhãn đếm, GIỮ ĐÚNG thứ tự
/// nguồn của trang <c>/portal/shop</c>); IncrementPrepared cộng dồn theo (tài khoản, shop, ngày); GetPreparedByDay
/// tách theo ngày; mọi thứ tách theo tài khoản.
/// </summary>
public class ResultsRepositoryTests
{
    [Fact]
    public void UpsertShops_LuuVaDoc_LoginLamKhoa_TenDeHienThi()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[]
        {
            new ShopListItem("111", "Alina Store1", "alina99.store"),
            new ShopListItem("222", "Shop 9X", "shop9x.store"),
        });

        var shops = repo.GetShops(1);
        Assert.Equal(2, shops.Count);
        // Đúng thứ tự nguồn đã truyền vào.
        Assert.Equal("alina99.store", shops[0].ShopLogin);
        Assert.Equal("Alina Store1", shops[0].ShopName);
        Assert.Equal("shop9x.store", shops[1].ShopLogin);
        Assert.Equal("Shop 9X", shops[1].ShopName);
    }

    [Fact]
    public void UpsertShops_GoiLai_CapNhatTen_KhongTaoTrung()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[] { new ShopListItem("111", "Tên cũ", "alina99.store") });
        repo.UpsertShops(1, new[] { new ShopListItem("111", "Tên mới", "alina99.store") });

        var only = Assert.Single(repo.GetShops(1));
        Assert.Equal("alina99.store", only.ShopLogin);
        Assert.Equal("Tên mới", only.ShopName); // shop_name cập nhật, KHÔNG thêm dòng trùng
    }

    [Fact]
    public void UpsertShops_LoginRong_DungShopNameLamKhoa()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        // LoginName rỗng → shop_login fallback ShopName (khớp nhãn đếm bên OrdersBridgeSession = LoginName||ShopName).
        repo.UpsertShops(1, new[] { new ShopListItem("111", "Shop A", "") });

        var only = Assert.Single(repo.GetShops(1));
        Assert.Equal("Shop A", only.ShopLogin);
        Assert.Equal("Shop A", only.ShopName);
    }

    [Fact]
    public void UpsertShops_KhongCoTenLanLogin_BiBo()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[]
        {
            new ShopListItem("111", "", ""),                 // không định danh → bỏ
            new ShopListItem("222", "Shop B", "b.store"),    // giữ
        });

        var only = Assert.Single(repo.GetShops(1));
        Assert.Equal("b.store", only.ShopLogin);
    }

    // ===================== Thứ tự shop = ĐÚNG thứ tự trang /portal/shop của subaccount =====================

    /// <summary>Ghi thẳng SQL một dòng <c>account_shops</c> KIỂU CŨ (không có <c>sort_order</c> → NULL) — mô phỏng
    /// dữ liệu lưu trước bản có cột thứ tự, chưa đọc lại shop-list lần nào.</summary>
    private static void ChenShopCu(string path, long accountId, string login, string name)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO account_shops (account_id, shop_login, shop_name, updated_at)
    VALUES ($a, $login, $name, '2020-01-01T00:00:00.0000000');";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$login", login);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void GetShops_GiuDungThuTuNguon_KhongSapTheoBangChuCai()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        // Thứ tự Shopee trả về là C, A, B — app phải hiện Y HỆT, không sắp lại theo tên.
        repo.UpsertShops(1, new[]
        {
            new ShopListItem("333", "Shop C", "c.store"),
            new ShopListItem("111", "Shop A", "a.store"),
            new ShopListItem("222", "Shop B", "b.store"),
        });

        Assert.Equal(new[] { "c.store", "a.store", "b.store" }, repo.GetShops(1).Select(s => s.ShopLogin));
    }

    [Fact]
    public void UpsertShops_LuotSauDoiThuTu_GetShopsDoiTheo()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[]
        {
            new ShopListItem("333", "Shop C", "c.store"),
            new ShopListItem("111", "Shop A", "a.store"),
            new ShopListItem("222", "Shop B", "b.store"),
        });

        // Lượt đọc sau Shopee đảo thứ tự → sort_order cập nhật ở nhánh DO UPDATE, app đổi theo.
        repo.UpsertShops(1, new[]
        {
            new ShopListItem("222", "Shop B", "b.store"),
            new ShopListItem("111", "Shop A", "a.store"),
            new ShopListItem("333", "Shop C", "c.store"),
        });

        Assert.Equal(new[] { "b.store", "a.store", "c.store" }, repo.GetShops(1).Select(s => s.ShopLogin));
    }

    [Fact]
    public void UpsertShops_ShopBiBoGiuaDanhSach_KhongLamLechThuTu()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[]
        {
            new ShopListItem("111", "Shop A", "a.store"),
            new ShopListItem("000", "", ""),              // không định danh → bỏ, KHÔNG chiếm số thứ tự
            new ShopListItem("222", "Shop B", "b.store"),
            new ShopListItem("333", "Shop C", "c.store"),
        });

        Assert.Equal(new[] { "a.store", "b.store", "c.store" }, repo.GetShops(1).Select(s => s.ShopLogin));
    }

    [Fact]
    public void GetShops_DongCuChuaCoThuTu_XuongCuoiTheoTen()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open()); // khởi tạo schema

        // Dữ liệu CŨ: sort_order NULL (ghi trước bản có cột thứ tự).
        ChenShopCu(temp.Path, 1, "yyy.store", "Shop Y cũ");
        ChenShopCu(temp.Path, 1, "xxx.store", "Shop X cũ");

        // Dòng MỚI đã biết thứ tự nguồn → đứng TRƯỚC, dù tên xếp sau theo bảng chữ cái.
        repo.UpsertShops(1, new[] { new ShopListItem("999", "Shop Zulu", "zulu.store") });

        Assert.Equal(
            new[] { "zulu.store", "xxx.store", "yyy.store" }, // NULL xuống cuối, giữa chúng sắp theo tên
            repo.GetShops(1).Select(s => s.ShopLogin));
    }

    [Fact]
    public void IncrementPrepared_CongDon_TheoShopVaNgay()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.IncrementPrepared(1, "alina99.store", "2026-07-26");
        repo.IncrementPrepared(1, "alina99.store", "2026-07-26");
        repo.IncrementPrepared(1, "shop9x.store", "2026-07-26");

        var day = repo.GetPreparedByDay(1, "2026-07-26");
        Assert.Equal(2, day["alina99.store"]); // +1 mỗi đơn arrange
        Assert.Equal(1, day["shop9x.store"]);
    }

    [Fact]
    public void GetPreparedByDay_NgayKhac_KhongCoDem()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.IncrementPrepared(1, "alina99.store", "2026-07-26");

        Assert.Equal(1, repo.GetPreparedByDay(1, "2026-07-26")["alina99.store"]);
        Assert.Empty(repo.GetPreparedByDay(1, "2026-07-25")); // ngày khác → không có dòng (đếm 0)
    }

    [Fact]
    public void IncrementPrepared_LoginRong_BoQua()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.IncrementPrepared(1, "", "2026-07-26");
        repo.IncrementPrepared(1, "   ", "2026-07-26");

        Assert.Empty(repo.GetPreparedByDay(1, "2026-07-26"));
    }

    [Fact]
    public void Shop_Va_Dem_TachTheoTaiKhoan()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[] { new ShopListItem("111", "Shop A", "a.store") });
        repo.IncrementPrepared(1, "a.store", "2026-07-26");
        repo.IncrementPrepared(2, "b.store", "2026-07-26");

        Assert.Single(repo.GetShops(1));
        Assert.Empty(repo.GetShops(2)); // account 2 chưa lưu shop nào

        Assert.True(repo.GetPreparedByDay(1, "2026-07-26").ContainsKey("a.store"));
        Assert.False(repo.GetPreparedByDay(1, "2026-07-26").ContainsKey("b.store"));
        Assert.True(repo.GetPreparedByDay(2, "2026-07-26").ContainsKey("b.store"));
    }

    [Fact]
    public void GetShops_TaiKhoanChuaCoShop_TraRong()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        Assert.Empty(repo.GetShops(99));
        Assert.Empty(repo.GetPreparedByDay(99, "2026-07-26"));
    }

    [Fact]
    public void SaveProductCount_Va_GetProductCounts_LuuVaDocDung()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[] { new ShopListItem("111", "Shop A", "a.store"), new ShopListItem("222", "Shop B", "b.store") });
        repo.SaveProductCount(1, "a.store", 1036, 3000);

        var counts = repo.GetProductCounts(1);
        Assert.True(counts.ContainsKey("a.store"));
        Assert.Equal(1036, counts["a.store"].TongSp);
        Assert.Equal(3000, counts["a.store"].GioiHanSp);

        // Shop B chưa lưu số sản phẩm
        Assert.Null(counts["b.store"].TongSp);
        Assert.Null(counts["b.store"].GioiHanSp);
    }

    [Fact]
    public void DongBoShops_XoaShopKhongCon_XoaDungShopCu_GiuNguyenDuLieuShopConLaiVaTaiKhoanKhac()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        // Tài khoản 1 có 3 shop, tài khoản 2 có 1 shop cùng tên để chắc chắn không xoá nhầm tài khoản khác.
        repo.UpsertShops(1, new[]
        {
            new ShopListItem("1", "Shop A", "a.store"),
            new ShopListItem("2", "Shop B", "b.store"),
            new ShopListItem("3", "Shop C", "c.store"),
        });
        repo.UpsertShops(2, new[] { new ShopListItem("1", "Shop A", "a.store") });

        // Gắn metadata cho shop B (sẽ còn lại) để chắc chắn đồng bộ không làm mất mốc trả hàng / số SP.
        repo.SetReturnCount(1, "b.store", 7);
        repo.SetTraHangConSot(1, "b.store", true, "tran");
        repo.SaveProductCount(1, "b.store", 250, 1000);

        // Lượt mới: tài khoản 1 chỉ còn B và shop mới D (A, C đã gỡ khỏi tài khoản).
        var daXoa = repo.DongBoShops(1, new[]
        {
            new ShopListItem("2", "Shop B Mới", "b.store"),
            new ShopListItem("4", "Shop D", "d.store"),
        }, xoaShopKhongCon: true);

        Assert.Equal(new[] { "a.store", "c.store" }, daXoa.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(new[] { "b.store", "d.store" }, repo.GetShops(1).Select(s => s.ShopLogin));
        Assert.Equal("Shop B Mới", repo.GetShops(1)[0].ShopName);

        // Metadata của shop B còn nguyên vẹn.
        Assert.Equal(7, repo.GetReturnCount(1, "b.store"));
        Assert.True(repo.GetTraHangConSot(1, "b.store"));
        Assert.Equal((250, 1000), repo.GetProductCounts(1)["b.store"]);

        // Tài khoản 2 không bị đụng.
        Assert.Equal(new[] { "a.store" }, repo.GetShops(2).Select(s => s.ShopLogin));
    }

    [Fact]
    public void DongBoShops_DanhSachRongHoacKhongHopLe_KhongXoaShopDaLuu()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[]
        {
            new ShopListItem("1", "Shop A", "a.store"),
            new ShopListItem("2", "Shop B", "b.store"),
        });

        Assert.Empty(repo.DongBoShops(1, Array.Empty<ShopListItem>(), xoaShopKhongCon: true));
        Assert.Empty(repo.DongBoShops(1, new[] { new ShopListItem("0", "", "") }, xoaShopKhongCon: true));
        Assert.Equal(new[] { "a.store", "b.store" }, repo.GetShops(1).Select(s => s.ShopLogin));
    }

    [Fact]
    public void UpsertShopsTheoKieu_SubaccountXoaShopCu_VaoThangKhongXoa()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        repo.UpsertShops(1, new[]
        {
            new ShopListItem("1", "Shop 1", "s1"),
            new ShopListItem("2", "Shop 2", "s2"),
        });
        var xoaSub = repo.UpsertShopsTheoKieu(1, new[] { new ShopListItem("2", "Shop 2", "s2") },
            XuLyDonShopee.Core.Models.KieuDangNhap.Subaccount, xoaShopKhongCon: true);
        Assert.Equal(new[] { "s1" }, xoaSub);
        Assert.Equal(new[] { "s2" }, repo.GetShops(1).Select(s => s.ShopLogin));

        // Kiểu VaoThang: không bao giờ tự xoá dòng (giữ nguyên bất biến shop_id của tài khoản vào thẳng).
        repo.UpsertShops(2, new[] { new ShopListItem("111", "Shop Cũ", "vt.cu") }, ghiShopId: true);
        var xoaVt = repo.UpsertShopsTheoKieu(2, new[] { new ShopListItem("111", "Shop Mới", "vt.moi") },
            XuLyDonShopee.Core.Models.KieuDangNhap.VaoThang, xoaShopKhongCon: true);
        Assert.Empty(xoaVt);
        Assert.Equal(2, repo.GetShops(2).Count);
    }

    [Fact]
    public void DongBoShopsChiTiet_DoiHoaThuong_BaoToanSpShopIdBangPhuVaKhongCoiLaXoa()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var repo = new ResultsRepository(db);

        repo.UpsertShops(1, new[] { new ShopListItem("r1", "Shop A", "ShopA.Store") });
        Assert.True(repo.GhiSpShopId(1, "ShopA.Store", "987654", "Shop A", khopTheoTenThoi: false, out _));
        repo.SaveProductCount(1, "ShopA.Store", 42, 1000);
        repo.IncrementPrepared(1, "ShopA.Store", "2026-12-20");
        repo.CongSoSanPhamChuongTrinh(1, "ShopA.Store", "2026-12-20", XuLyDonShopee.Core.Services.LoaiChuongTrinh.ChuongTrinhShop, 7);
        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
INSERT INTO pickup_address_alerts (account_id, shop_login, province, created_at) VALUES (1, 'ShopA.Store', 'HN', '2026-12-20T00:00:00Z');
INSERT INTO sp_doc_dan (account_id, shop_login, shop_id, bat_dau_utc, cap_nhat_utc) VALUES (1, 'ShopA.Store', '987654', '2026-12-20T00:00:00Z', '2026-12-20T00:00:00Z');
INSERT INTO sp_doc_dan_da_thay (account_id, shop_login, item_id, status, lan_thay_utc) VALUES (1, 'ShopA.Store', 11, 'live', '2026-12-20T00:00:00Z');
INSERT INTO sp_doc_dan_nghi_van (account_id, shop_login, item_id) VALUES (1, 'ShopA.Store', 22);";
            cmd.ExecuteNonQuery();
        }

        var daXoa = repo.DongBoShopsChiTiet(1, new[]
        {
            new ShopListItem("r1", "Shop A Mới", "shopa.store"),
            new ShopListItem("r1-dup", "Shop A Dup", "SHOPA.STORE"),
        }, xoaShopKhongCon: true);

        Assert.Empty(daXoa);
        var row = Assert.Single(repo.GetShopsChiTiet(1));
        Assert.Equal("shopa.store", row.ShopLogin);
        Assert.Equal("987654", row.SpShopId);
        Assert.Equal(42, row.ProductCount);
        Assert.Equal(1000, row.ProductLimit);

        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            foreach (var tbl in new[] { "pickup_address_alerts", "prepare_daily", "km_program_daily", "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van" })
            {
                cmd.CommandText = $"SELECT COUNT(*) FROM {tbl} WHERE account_id = 1 AND shop_login = 'shopa.store';";
                Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
                cmd.CommandText = $"SELECT COUNT(*) FROM {tbl} WHERE account_id = 1 AND shop_login = 'ShopA.Store';";
                Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
            }
        }
    }

    [Fact]
    public void DongBoShopsChiTiet_TrungHaiDongKhacHoaThuong_GopDuMetadataCongDonVaDonBangPhu()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var repo = new ResultsRepository(db);

        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
INSERT INTO account_shops (account_id, shop_login, shop_name, sort_order, shop_id, sp_shop_id, product_count, product_limit, return_count_last_tra_hang, tra_hang_con_sot, tra_hang_sot_ly_do, updated_at)
VALUES (1, 'ShopA', 'Shop A', 0, '  ', '555111', 88, 1000, 9, 1, 'tran', '2026-01-01T00:00:00Z'),
       (1, 'shopa', 'shop a', 1, '999', '', NULL, NULL, NULL, 0, '', '2026-01-01T00:00:00Z');
INSERT INTO prepare_daily (account_id, shop_login, day, count) VALUES (1, 'ShopA', '2026-12-20', 3), (1, 'shopa', '2026-12-20', 4);
INSERT INTO km_program_daily (account_id, shop_login, day, loai, so_san_pham) VALUES (1, 'ShopA', '2026-12-20', 0, 5), (1, 'shopa', '2026-12-20', 0, 6);
INSERT INTO pickup_address_alerts (account_id, shop_login, province, created_at) VALUES (1, 'ShopA', 'HN', '2026-12-20T00:00:00Z'), (1, 'shopa', 'SG', '2026-12-20T00:00:00Z');
INSERT INTO sp_doc_dan (account_id, shop_login, shop_id, bat_dau_utc, cap_nhat_utc) VALUES (1, 'ShopA', '555111', '2026-12-20T00:00:00Z', '2026-12-20T00:00:00Z');
INSERT INTO sp_doc_dan_da_thay (account_id, shop_login, item_id, status, lan_thay_utc) VALUES (1, 'ShopA', 1, 'live', '2026-12-20T00:00:00Z');
INSERT INTO sp_doc_dan_nghi_van (account_id, shop_login, item_id) VALUES (1, 'ShopA', 2);";
            cmd.ExecuteNonQuery();
        }

        var daXoa = repo.DongBoShopsChiTiet(1, new[] { new ShopListItem("1", "shop a", "shopa") }, xoaShopKhongCon: true);

        Assert.Empty(daXoa);
        var row = Assert.Single(repo.GetShopsChiTiet(1));
        Assert.Equal("shopa", row.ShopLogin);
        Assert.Equal("999", row.ShopId);
        Assert.Equal("555111", row.SpShopId);
        Assert.Equal(88, row.ProductCount);
        Assert.Equal(1000, row.ProductLimit);
        Assert.Equal(9, repo.GetReturnCount(1, "shopa"));
        Assert.True(repo.GetTraHangConSot(1, "shopa"));

        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT tra_hang_sot_ly_do FROM account_shops WHERE account_id = 1 AND shop_login = 'shopa';";
            Assert.Equal("tran", cmd.ExecuteScalar());
            cmd.CommandText = "SELECT count FROM prepare_daily WHERE account_id = 1 AND shop_login = 'shopa' AND day = '2026-12-20';";
            Assert.Equal(7L, Convert.ToInt64(cmd.ExecuteScalar()));
            cmd.CommandText = "SELECT so_san_pham FROM km_program_daily WHERE account_id = 1 AND shop_login = 'shopa' AND day = '2026-12-20' AND loai = 0;";
            Assert.Equal(11L, Convert.ToInt64(cmd.ExecuteScalar()));
            foreach (var tbl in new[] { "pickup_address_alerts", "prepare_daily", "km_program_daily", "sp_doc_dan", "sp_doc_dan_da_thay", "sp_doc_dan_nghi_van" })
            {
                cmd.CommandText = $"SELECT COUNT(*) FROM {tbl} WHERE account_id = 1 AND shop_login = 'ShopA';";
                Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
            }
            cmd.CommandText = "SELECT COUNT(*) FROM sp_doc_dan WHERE account_id = 1 AND shop_login = 'shopa';";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
            cmd.CommandText = "SELECT COUNT(*) FROM sp_doc_dan_da_thay WHERE account_id = 1 AND shop_login = 'shopa';";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
            cmd.CommandText = "SELECT COUNT(*) FROM sp_doc_dan_nghi_van WHERE account_id = 1 AND shop_login = 'shopa';";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
        }
    }

    [Fact]
    public void DongBoShopsChiTiet_ChupShopeeShopId_XoaAlerts_GiuNguyenOrdersReturnPrepareKm()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var repo = new ResultsRepository(db);

        repo.UpsertShops(1, new[]
        {
            new ShopListItem("100", "Shop Cu", "cu.store"),
            new ShopListItem("200", "Shop Con", "con.store"),
        });
        repo.GhiSpShopId(1, "cu.store", "123456", "Shop Cu", khopTheoTenThoi: false, out _);
        repo.IncrementPrepared(1, "cu.store", "2026-12-20");
        repo.CongSoSanPhamChuongTrinh(1, "cu.store", "2026-12-20", XuLyDonShopee.Core.Services.LoaiChuongTrinh.ChuongTrinhShop, 5);
        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"
INSERT INTO pickup_address_alerts (account_id, shop_login, province, created_at) VALUES (1, 'cu.store', 'HN', '2026-12-20T00:00:00Z');
INSERT INTO orders (account_id, order_sn, shop_login) VALUES (1, 'SN-1', 'cu.store');
INSERT INTO return_codes (account_id, order_sn, code, shop_login, created_at) VALUES (1, 'SN-1', 'RET-1', 'cu.store', '2026-12-20T00:00:00Z');";
            cmd.ExecuteNonQuery();
        }

        var daXoa = repo.DongBoShopsChiTiet(1, new[] { new ShopListItem("200", "Shop Con", "con.store") }, xoaShopKhongCon: true);

        var gone = Assert.Single(daXoa);
        Assert.Equal("cu.store", gone.ShopLogin);
        Assert.Equal(123456L, gone.ShopeeShopId);

        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pickup_address_alerts WHERE account_id = 1 AND shop_login = 'cu.store';";
            Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
            cmd.CommandText = "SELECT COUNT(*) FROM orders WHERE account_id = 1 AND order_sn = 'SN-1';";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
            cmd.CommandText = "SELECT COUNT(*) FROM return_codes WHERE account_id = 1 AND order_sn = 'SN-1';";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
            cmd.CommandText = "SELECT COUNT(*) FROM prepare_daily WHERE account_id = 1 AND shop_login = 'cu.store';";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
            cmd.CommandText = "SELECT COUNT(*) FROM km_program_daily WHERE account_id = 1 AND shop_login = 'cu.store';";
            Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
        }
    }

    [Fact]
    public void HangDoiPruneShop_KhongThemKhiTaiKhoanKhacConGiu_VaClearKhopQueuedAt()
    {
        using var temp = new TempDatabase();
        var repo = new ResultsRepository(temp.Open());

        // Shop chung vẫn còn ở account 2 → không vào queue.
        repo.UpsertShops(2, new[] { new ShopListItem("1", "Chung", "chung.store") });
        repo.CapNhatHangDoiPruneShop("sub1@test", ["con.store"], ["chung.store", "rieng.store"]);

        var pending1 = repo.GetPendingPruneShops();
        var item = Assert.Single(pending1);
        Assert.Equal("rieng.store", item.ShopLogin);
        Assert.Equal("sub1@test", item.AccountLogin);
        Assert.True(repo.ShopConTonTaiTrenMay("CHUNG.STORE"));
        Assert.False(repo.ShopConTonTaiTrenMay("rieng.store"));

        // Clear sai queued_at không được xoá.
        repo.ClearPendingPruneShops([("RIENG.STORE", "2000-01-01T00:00:00Z")]);
        Assert.Single(repo.GetPendingPruneShops());

        // Clear đúng queued_at thì xoá được.
        repo.ClearPendingPruneShops([("RIENG.STORE", item.QueuedAt)]);
        Assert.Empty(repo.GetPendingPruneShops());

        // Active login phải gỡ khỏi hàng đợi.
        repo.CapNhatHangDoiPruneShop("sub1@test", [], ["lai.store"]);
        Assert.Single(repo.GetPendingPruneShops());
        repo.CapNhatHangDoiPruneShop("sub1@test", ["LAI.STORE"], []);
        Assert.Empty(repo.GetPendingPruneShops());
    }
}
