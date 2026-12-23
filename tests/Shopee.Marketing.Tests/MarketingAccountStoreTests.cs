using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing.Tests;

public sealed class MarketingAccountStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public MarketingAccountStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "mkt-store-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "marketing-accounts.db");
    }

    public void Dispose()
    {
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString()))
        {
            SqliteConnection.ClearPool(conn);
        }
        try
        {
            if (Directory.Exists(_tempDir)) { Directory.Delete(_tempDir, recursive: true); }
        }
        catch { /* best-effort */ }
    }

    private sealed class FakeGuard : ICuaSoXemGuard
    {
        public HashSet<long> BusyIds { get; } = new();
        public bool ThuocTaiKhoan(long accountId) => BusyIds.Contains(accountId);
        public void DongCuaTaiKhoan(long accountId) { }
    }

    [Fact]
    public void SaveAccount_ValidateVaMacDinhSoNgay3()
    {
        var store = new MarketingAccountStore(_dbPath);

        Assert.False(store.SaveAccount(new MarketingAccountInput(0, "", "pw", "", "")).Ok);
        Assert.False(store.SaveAccount(new MarketingAccountInput(0, "a@shop.vn", "", "", "")).Ok);

        var r1 = store.SaveAccount(new MarketingAccountInput(0, "a@shop.vn", "secret1", "v@hotmail.com", "vpw", "ghi chú A"));
        Assert.True(r1.Ok);
        Assert.NotNull(r1.Account);
        Assert.Equal(KieuDangNhap.Subaccount, r1.Account!.KieuDangNhap);
        Assert.Equal(3, store.KmConfigRepo.Get(r1.Account.Id).SoNgay);
        Assert.Equal("ghi chú A", r1.Account.Note);

        // Trùng email không phân biệt hoa/thường
        var dup = store.SaveAccount(new MarketingAccountInput(0, "A@SHOP.VN", "secret2", "", ""));
        Assert.False(dup.Ok);
        Assert.Contains("tồn tại", dup.Error ?? "", StringComparison.OrdinalIgnoreCase);

        // Sửa thành công
        var edit = store.SaveAccount(new MarketingAccountInput(r1.Account.Id, "a@shop.vn", "newpw", "", "", "ghi chú mới"));
        Assert.True(edit.Ok);
        Assert.Equal("newpw", store.AccountsRepo.GetById(r1.Account.Id)!.Password);
        Assert.Equal("ghi chú mới", store.AccountsRepo.GetById(r1.Account.Id)!.Note);
    }

    [Fact]
    public void DeleteAccount_XoaSachBangLienQuanVaThuMucProfile()
    {
        var store = new MarketingAccountStore(_dbPath);
        var acc = store.SaveAccount(new MarketingAccountInput(0, "del@shop.vn", "pw", "", "")).Account!;
        store.ResultsRepo.UpsertShops(acc.Id, new[] { new ShopListItem("1", "Shop 1", "shop1") });
        store.ResultsRepo.CongSoSanPhamChuongTrinh(acc.Id, "shop1", "2026-12-22", LoaiChuongTrinh.ChuongTrinhShop, 12);
        store.SaveSelection(new MarketingChonChay(acc.Id, true, true, false, true));

        var profileDir = Path.Combine(store.BaseDir, "profiles", "marketing", $"{acc.Id}-brave");
        var otherProfileDir = Path.Combine(store.BaseDir, "profiles", "marketing", "999-brave");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(otherProfileDir);

        long? cleanedProgressId = null;
        var err = store.DeleteAccount(acc.Id, id => cleanedProgressId = id);
        Assert.Null(err);
        Assert.Equal(acc.Id, cleanedProgressId);

        Assert.Null(store.AccountsRepo.GetById(acc.Id));
        Assert.Empty(store.ResultsRepo.GetShops(acc.Id));
        Assert.Empty(store.ResultsRepo.GetChuongTrinhByDay(acc.Id, "2026-12-22"));
        Assert.DoesNotContain(acc.Id, store.KmConfigRepo.GetAll().Keys);
        Assert.False(Directory.Exists(profileDir));
        Assert.True(Directory.Exists(otherProfileDir));

        using var conn = store.Database.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM marketing_selection WHERE account_id = $id;";
        cmd.Parameters.AddWithValue("$id", acc.Id);
        Assert.Equal(0L, cmd.ExecuteScalar());
    }

    [Fact]
    public void GuardBan_ChanXoaVaDoiEmail_NhungVanChoSuaMatKhauVaTaiKhoanKhac()
    {
        var store = new MarketingAccountStore(_dbPath);
        var guard = new FakeGuard();
        store.Guard = guard;

        var a1 = store.SaveAccount(new MarketingAccountInput(0, "a1@shop.vn", "pw1", "", "")).Account!;
        var a2 = store.SaveAccount(new MarketingAccountInput(0, "a2@shop.vn", "pw2", "", "")).Account!;
        store.ResultsRepo.UpsertShops(a1.Id, new[] { new ShopListItem("1", "Shop A1", "shopa1") });
        var p1 = Path.Combine(store.BaseDir, "profiles", "marketing", $"{a1.Id}-brave");
        Directory.CreateDirectory(p1);

        guard.BusyIds.Add(a1.Id);

        // Chặn xóa a1
        Assert.NotNull(store.DeleteAccount(a1.Id));
        Assert.NotNull(store.AccountsRepo.GetById(a1.Id));

        // Chặn đổi email a1
        Assert.False(store.SaveAccount(new MarketingAccountInput(a1.Id, "a1-new@shop.vn", "pw1", "", "")).Ok);

        // Vẫn cho sửa mật khẩu / ghi chú của a1
        Assert.True(store.SaveAccount(new MarketingAccountInput(a1.Id, "a1@shop.vn", "pw1-moi", "", "", "note")).Ok);

        // Vẫn cho xóa a2
        Assert.Null(store.DeleteAccount(a2.Id));
        Assert.Null(store.AccountsRepo.GetById(a2.Id));

        // Khi rảnh, đổi email a1 sẽ dọn profile và xóa shop cũ
        guard.BusyIds.Clear();
        Assert.True(store.SaveAccount(new MarketingAccountInput(a1.Id, "a1-new@shop.vn", "pw1-moi", "", "")).Ok);
        Assert.Empty(store.ResultsRepo.GetShops(a1.Id));
        Assert.False(Directory.Exists(p1));
    }

    [Fact]
    public void MigrateFromCheckDonOnce_ChiSubaccount_KhongTuMigrateLaiSauKhiXoa()
    {
        var sub = new Account { Id = 10, Email = "sub@shop.vn", Password = "subpw", KieuDangNhap = KieuDangNhap.Subaccount };
        var direct = new Account { Id = 11, Email = "direct@shop.vn", Password = "dpw", KieuDangNhap = KieuDangNhap.VaoThang };
        var shops = new List<AccountShopChiTiet>
        {
            new(10, "shop_sub_1", "Shop Sub 1", 0, null, "12345", 50, 1000, null),
            new(11, "shop_direct", "Shop Direct", 0, "999", null, 10, 500, null),
        };
        var cfgs = new Dictionary<long, KmConfig>
        {
            [10] = KmConfigRepository.MacDinh(10) with { TuDong = true, ComboBat = true, FlashBat = false, SoNgay = 5, PhanTram = 12 },
        };
        var snap = new CheckDonMarketingSnapshot(new[] { sub, direct }, shops, cfgs);

        var store1 = new MarketingAccountStore(_dbPath, () => snap);
        var list1 = store1.AccountsRepo.GetAll();
        Assert.Single(list1);
        var migrated = list1[0];
        Assert.Equal("sub@shop.vn", migrated.Email);
        Assert.Single(store1.ResultsRepo.GetShops(migrated.Id));

        var cfg = store1.KmConfigRepo.Get(migrated.Id);
        Assert.True(cfg.TuDong);
        Assert.True(cfg.ComboBat);
        Assert.False(cfg.FlashBat);
        Assert.Equal(5, cfg.SoNgay);
        Assert.Equal(12, cfg.PhanTram);

        var sel = store1.GetSelection(migrated.Id);
        Assert.True(sel.ChonKm);
        Assert.True(sel.ChonCombo);
        Assert.False(sel.ChonFlash);
        Assert.True(sel.LichTuDong);

        // Xóa sạch rồi mở lại store lần 2 -> KHÔNG được migrate lại
        Assert.Null(store1.DeleteAccount(migrated.Id));
        var store2 = new MarketingAccountStore(_dbPath, () => snap);
        Assert.Empty(store2.AccountsRepo.GetAll());
    }

    [Fact]
    public void ImportFromCheckDon_ChiThemAccMoiVaShopThieu_KhongGhiDeAccDaCo()
    {
        var store = new MarketingAccountStore(_dbPath);
        var existing = store.SaveAccount(new MarketingAccountInput(0, "exist@shop.vn", "my-pw", "", "", "my-note")).Account!;
        store.ResultsRepo.UpsertShops(existing.Id, new[] { new ShopListItem("", "Shop Cũ", "shop_cu") });
        store.KmConfigRepo.Save(KmConfigRepository.MacDinh(existing.Id) with { PhanTram = 20 });

        var snap = new CheckDonMarketingSnapshot(
            new[]
            {
                new Account { Id = 1, Email = "EXIST@shop.vn", Password = "checkdon-pw", Note = "other", KieuDangNhap = KieuDangNhap.Subaccount },
                new Account { Id = 2, Email = "new@shop.vn", Password = "newpw", KieuDangNhap = KieuDangNhap.Subaccount },
                new Account { Id = 3, Email = "direct@shop.vn", Password = "dpw", KieuDangNhap = KieuDangNhap.VaoThang },
            },
            new[]
            {
                new AccountShopChiTiet(1, "shop_cu", "Shop Cũ CheckDon", 0, null, null, null, null, null),
                new AccountShopChiTiet(1, "shop_moi_bs", "Shop Mới BS", 1, null, null, null, null, null),
                new AccountShopChiTiet(2, "shop_n1", "Shop N1", 0, null, null, null, null, null),
            },
            new Dictionary<long, KmConfig>
            {
                [1] = KmConfigRepository.MacDinh(1) with { PhanTram = 99 },
                [2] = KmConfigRepository.MacDinh(2) with { FlashBat = true, FlashPhanTramGiam = 8 },
            });

        var storeWithSource = new MarketingAccountStore(_dbPath, () => snap);
        var preview = storeWithSource.PreviewImportFromCheckDon();
        Assert.Equal(2, preview.Count); // bỏ qua VaoThang
        Assert.True(preview.Single(p => p.Email.Equals("EXIST@shop.vn", StringComparison.OrdinalIgnoreCase)).AlreadyInMarketing);
        Assert.False(preview.Single(p => p.Email == "new@shop.vn").AlreadyInMarketing);

        var res = storeWithSource.ImportFromCheckDon();
        Assert.Equal(1, res.AddedAccounts);
        Assert.Equal(1, res.UpdatedAccounts);
        Assert.Equal(2, res.AddedShops);

        // Không ghi đè mật khẩu, ghi chú, KmConfig của acc đã có
        var afterExist = storeWithSource.AccountsRepo.GetById(existing.Id)!;
        Assert.Equal("my-pw", afterExist.Password);
        Assert.Equal("my-note", afterExist.Note);
        Assert.Equal(20, storeWithSource.KmConfigRepo.Get(existing.Id).PhanTram);
        Assert.Equal(2, storeWithSource.ResultsRepo.GetShops(existing.Id).Count);

        // Acc mới nhận đủ shop + KmConfig + selection
        var accNew = storeWithSource.AccountsRepo.GetAll().Single(a => a.Email == "new@shop.vn");
        Assert.Single(storeWithSource.ResultsRepo.GetShops(accNew.Id));
        Assert.Equal(8, storeWithSource.KmConfigRepo.Get(accNew.Id).FlashPhanTramGiam);
        Assert.True(storeWithSource.GetSelection(accNew.Id).ChonFlash);
    }

    [Fact]
    public void SaveAccount_DoiEmail_ResetMocChayVaGoiCleanProgress()
    {
        var store = new MarketingAccountStore(_dbPath);
        var acc = store.SaveAccount(new MarketingAccountInput(0, "old@shop.vn", "pw", "", "")).Account!;
        store.ResultsRepo.UpsertShops(acc.Id, new[] { new ShopListItem("1", "Shop Old", "shop_old") });
        var moc = new DateTime(2026, 12, 20, 10, 0, 0);
        store.KmConfigRepo.Save(KmConfigRepository.MacDinh(acc.Id) with
        {
            SoNgay = 5,
            PhanTram = 15,
            LanChayCuoi = moc,
            LanThuTuDong = moc,
            ComboLanChayCuoi = moc,
            ComboLanThuTuDong = moc,
            FlashLanChayCuoi = moc,
            FlashLanThuTuDong = moc,
        });
        var profileDir = Path.Combine(store.BaseDir, "profiles", "marketing", $"{acc.Id}-brave");
        Directory.CreateDirectory(profileDir);

        long? cleanedId = null;
        var res = store.SaveAccount(
            new MarketingAccountInput(acc.Id, "new-email@shop.vn", "pw", "", ""),
            onCleanProgress: id => cleanedId = id);
        Assert.True(res.Ok);
        Assert.Equal(acc.Id, cleanedId);
        Assert.Empty(store.ResultsRepo.GetShops(acc.Id));
        Assert.False(Directory.Exists(profileDir));

        var after = store.KmConfigRepo.Get(acc.Id);
        Assert.Equal(5, after.SoNgay);
        Assert.Equal(15, after.PhanTram);
        Assert.Null(after.LanChayCuoi);
        Assert.Null(after.LanThuTuDong);
        Assert.Null(after.ComboLanChayCuoi);
        Assert.Null(after.ComboLanThuTuDong);
        Assert.Null(after.FlashLanChayCuoi);
        Assert.Null(after.FlashLanThuTuDong);
    }

    [Fact]
    public void SoLuongSongSong_MacDinh2_LuuDocVaKepBien()
    {
        var store = new MarketingAccountStore(_dbPath);
        Assert.Equal(MarketingAccountStore.SoLuongSongSongMacDinh, store.GetSoLuongSongSong());
        Assert.Equal(2, store.GetSoLuongSongSong());

        store.SaveSoLuongSongSong(3);
        Assert.Equal(3, store.GetSoLuongSongSong());

        // Đọc lại từ instance mới trên cùng SQLite DB
        var store2 = new MarketingAccountStore(_dbPath);
        Assert.Equal(3, store2.GetSoLuongSongSong());

        // Kẹp biên trên / dưới khi lưu
        store2.SaveSoLuongSongSong(0);
        Assert.Equal(1, store2.GetSoLuongSongSong());
        store2.SaveSoLuongSongSong(-5);
        Assert.Equal(1, store2.GetSoLuongSongSong());
        store2.SaveSoLuongSongSong(99);
        Assert.Equal(4, store2.GetSoLuongSongSong());

        // Giá trị hỏng hoặc ngoài biên trực tiếp trong bảng settings
        using (var conn = store2.Database.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v;";
            cmd.Parameters.AddWithValue("$k", MarketingAccountStore.KhoaSoLuongSongSong);
            cmd.Parameters.AddWithValue("$v", "khong-phai-so");
            cmd.ExecuteNonQuery();
        }
        Assert.Equal(2, store2.GetSoLuongSongSong());

        using (var conn = store2.Database.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE settings SET value = '10' WHERE key = $k;";
            cmd.Parameters.AddWithValue("$k", MarketingAccountStore.KhoaSoLuongSongSong);
            cmd.ExecuteNonQuery();
        }
        Assert.Equal(4, store2.GetSoLuongSongSong());
    }

    [Fact]
    public async Task DatabaseWalVaBusyTimeout_GhiDongThoiKhongBiSqliteBusy()
    {
        var store = new MarketingAccountStore(_dbPath);
        var acc1 = store.SaveAccount(new MarketingAccountInput(0, "wal1@shop.vn", "pw1", "", "")).Account!;
        var acc2 = store.SaveAccount(new MarketingAccountInput(0, "wal2@shop.vn", "pw2", "", "")).Account!;

        using (var conn = store.Database.OpenConnection())
        {
            using var cmdMode = conn.CreateCommand();
            cmdMode.CommandText = "PRAGMA journal_mode;";
            var mode = Convert.ToString(cmdMode.ExecuteScalar());
            Assert.Equal("wal", mode, ignoreCase: true);

            using var cmdTimeout = conn.CreateCommand();
            cmdTimeout.CommandText = "PRAGMA busy_timeout;";
            var timeout = Convert.ToInt64(cmdTimeout.ExecuteScalar());
            Assert.True(timeout >= 5000, $"busy_timeout phải >= 5000ms, thực tế={timeout}");
        }

        var t1 = Task.Run(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                store.ResultsRepo.UpsertShopsTheoKieu(
                    acc1.Id,
                    new[] { new ShopListItem((100 + i).ToString(), $"Shop1-{i}", $"shop1_{i % 5}") },
                    KieuDangNhap.Subaccount,
                    xoaShopKhongCon: false);
            }
        });
        var t2 = Task.Run(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                store.SaveSoLuongSongSong((i % 4) + 1);
                store.ResultsRepo.UpsertShopsTheoKieu(
                    acc2.Id,
                    new[] { new ShopListItem((200 + i).ToString(), $"Shop2-{i}", $"shop2_{i % 5}") },
                    KieuDangNhap.Subaccount,
                    xoaShopKhongCon: false);
            }
        });

        await Task.WhenAll(t1, t2);
        Assert.InRange(store.GetSoLuongSongSong(), 1, 4);
        Assert.Equal(5, store.ResultsRepo.GetShops(acc1.Id).Count);
        Assert.Equal(5, store.ResultsRepo.GetShops(acc2.Id).Count);
    }
}
