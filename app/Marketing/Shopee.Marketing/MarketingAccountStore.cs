using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing;

/// <summary>Lựa chọn chương trình chạy tay &amp; lịch tự động của một Subaccount Marketing.</summary>
public sealed record MarketingChonChay(
    long AccountId,
    bool ChonKm,
    bool ChonCombo,
    bool ChonFlash,
    bool LichTuDong);

/// <summary>Dữ liệu đầu vào khi thêm hoặc sửa một Subaccount Marketing.</summary>
public sealed record MarketingAccountInput(
    long Id,
    string Email,
    string Password,
    string VerifyEmail,
    string VerifyEmailPassword,
    string? Note = null);

/// <summary>Kết quả lưu Subaccount Marketing.</summary>
public sealed record MarketingAccountSaveResult(bool Ok, Account? Account, string? Error);

/// <summary>Ảnh chụp CHỈ ĐỌC từ DB Check Đơn phục vụ migrate 1 lần và nút "Nhập Check Đơn".</summary>
public sealed record CheckDonMarketingSnapshot(
    IReadOnlyList<Account> Accounts,
    IReadOnlyList<AccountShopChiTiet> Shops,
    IReadOnlyDictionary<long, KmConfig> KmConfigs);

/// <summary>Một dòng xem trước khi nhập Subaccount từ Check Đơn.</summary>
public sealed record MarketingCheckDonPreviewItem(
    long CheckDonAccountId,
    string Email,
    int ShopCount,
    bool AlreadyInMarketing);

/// <summary>Kết quả nhập 1 chiều Subaccount từ Check Đơn sang Marketing.</summary>
public sealed record MarketingImportCheckDonResult(
    int AddedAccounts,
    int UpdatedAccounts,
    int AddedShops,
    string Message);

/// <summary>
/// Kho tài khoản Subaccount &amp; lựa chọn chương trình RIÊNG của tab Marketing
/// (SQLite <c>&lt;Workspace&gt;\marketing\marketing-accounts.db</c>), hoàn toàn độc lập với DB Check Đơn.
/// </summary>
public sealed class MarketingAccountStore
{
    internal const string KhoaMigrateCheckDon = "migrated_from_check_don_v1";
    internal const string KhoaSoLuongSongSong = "marketing_max_parallel_v1";
    public const int SoLuongSongSongToiThieu = 1;
    public const int SoLuongSongSongToiDa = 4;
    public const int SoLuongSongSongMacDinh = 2;

    private readonly Func<CheckDonMarketingSnapshot?>? _checkDonSource;
    private readonly Func<long, bool>? _isBusyCheck;

    public Database Database { get; }
    public AccountRepository AccountsRepo { get; }
    public ResultsRepository ResultsRepo { get; }
    public KmConfigRepository KmConfigRepo { get; }

    /// <summary>Thư mục gốc dữ liệu (<c>dirname(marketing-accounts.db)</c>) — hồ sơ Brave nằm dưới <c>profiles\marketing\&lt;id&gt;-&lt;kind&gt;</c>.</summary>
    public string BaseDir { get; }

    /// <summary>Guard kiểm tra tài khoản có đang chạy / mở cửa sổ trên <see cref="MarketingHost"/> không.</summary>
    public ICuaSoXemGuard? Guard { get; set; }

    public bool CanImportFromCheckDon => _checkDonSource is not null;

    public event Action? AccountsChanged;

    public MarketingAccountStore(
        string dbPath,
        Func<CheckDonMarketingSnapshot?>? checkDonSource = null,
        Func<long, bool>? isBusyCheck = null)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
        {
            throw new ArgumentException("Đường dẫn DB tài khoản Marketing không được rỗng.", nameof(dbPath));
        }

        Database = new Database(dbPath, walMode: true);
        AccountsRepo = new AccountRepository(Database);
        ResultsRepo = new ResultsRepository(Database);
        KmConfigRepo = new KmConfigRepository(Database);
        BaseDir = Path.GetDirectoryName(Database.Path) ?? ".";
        _checkDonSource = checkDonSource;
        _isBusyCheck = isBusyCheck;

        EnsureMarketingTables();
        MigrateFromCheckDonOnce();
    }

    public void EnsureMarketingTables()
    {
        using var conn = Database.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS marketing_selection (
    account_id   INTEGER PRIMARY KEY,
    chon_km      INTEGER NOT NULL DEFAULT 0,
    chon_combo   INTEGER NOT NULL DEFAULT 0,
    chon_flash   INTEGER NOT NULL DEFAULT 0,
    lich_tu_dong INTEGER NOT NULL DEFAULT 0
);";
        cmd.ExecuteNonQuery();
    }

    public void MigrateFromCheckDonOnce()
    {
        if (HasSetting(KhoaMigrateCheckDon))
        {
            return;
        }

        if (_checkDonSource is null)
        {
            return;
        }

        if (AccountsRepo.GetAll().Count > 0)
        {
            SetSetting(KhoaMigrateCheckDon, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            return;
        }

        var snap = _checkDonSource();
        if (snap is null)
        {
            return;
        }

        CopySubaccountsFromSnapshot(snap, onlyAddMissingShops: false);
        SetSetting(KhoaMigrateCheckDon, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
    }

    public MarketingAccountSaveResult SaveAccount(MarketingAccountInput input, Action<long>? onCleanProgress = null)
    {
        if (input is null)
        {
            return new MarketingAccountSaveResult(false, null, "Thiếu thông tin tài khoản.");
        }

        var email = (input.Email ?? string.Empty).Trim();
        if (email.Length == 0)
        {
            return new MarketingAccountSaveResult(false, null, "Tên đăng nhập không được để trống.");
        }

        if (string.IsNullOrEmpty(input.Password))
        {
            return new MarketingAccountSaveResult(false, null, "Vui lòng nhập mật khẩu Shopee.");
        }

        var existingAll = AccountsRepo.GetAll();
        if (existingAll.Any(a => a.Id != input.Id && string.Equals(a.Email.Trim(), email, StringComparison.OrdinalIgnoreCase)))
        {
            return new MarketingAccountSaveResult(false, null, $"Tên đăng nhập \"{email}\" đã tồn tại trong Marketing.");
        }

        if (input.Id <= 0)
        {
            var created = new Account
            {
                Email = email,
                Password = input.Password,
                VerifyEmail = (input.VerifyEmail ?? string.Empty).Trim(),
                VerifyEmailPassword = input.VerifyEmailPassword ?? string.Empty,
                KieuDangNhap = KieuDangNhap.Subaccount,
                Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim(),
            };
            var newId = AccountsRepo.Insert(created);
            KmConfigRepo.Save(KmConfigRepository.MacDinh(newId));
            RaiseAccountsChanged();
            return new MarketingAccountSaveResult(true, created, null);
        }

        var cur = AccountsRepo.GetById(input.Id);
        if (cur is null)
        {
            return new MarketingAccountSaveResult(false, null, "Tài khoản không còn tồn tại (có thể đã bị xóa).");
        }

        var emailChanged = !string.Equals(cur.Email.Trim(), email, StringComparison.OrdinalIgnoreCase);
        if (emailChanged && IsAccountBusy(cur.Id))
        {
            return new MarketingAccountSaveResult(false, null,
                "Tài khoản này đang chạy hoặc đang mở cửa sổ Marketing — bấm \"Dừng\" hoặc đợi chạy xong trước khi đổi tên đăng nhập.");
        }

        cur.Email = email;
        cur.Password = input.Password;
        cur.VerifyEmail = (input.VerifyEmail ?? string.Empty).Trim();
        cur.VerifyEmailPassword = input.VerifyEmailPassword ?? string.Empty;
        cur.KieuDangNhap = KieuDangNhap.Subaccount;
        cur.Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        AccountsRepo.Update(cur);

        if (emailChanged)
        {
            CleanMarketingProfiles(cur.Id);
            ResultsRepo.XoaShopCuaTaiKhoan(cur.Id);
            var cu = KmConfigRepo.Get(cur.Id);
            KmConfigRepo.Save(cu with
            {
                LanChayCuoi = null,
                LanThuTuDong = null,
                ComboLanChayCuoi = null,
                ComboLanThuTuDong = null,
                FlashLanChayCuoi = null,
                FlashLanThuTuDong = null,
            });
            try { onCleanProgress?.Invoke(cur.Id); } catch { /* best-effort */ }
        }

        RaiseAccountsChanged();
        return new MarketingAccountSaveResult(true, cur, null);
    }

    public string? DeleteAccount(long id, Action<long>? onCleanProgress = null)
    {
        if (IsAccountBusy(id))
        {
            return "Tài khoản này đang chạy hoặc đang mở cửa sổ Marketing — bấm \"Dừng\" hoặc đợi chạy xong trước khi xóa.";
        }

        var cur = AccountsRepo.GetById(id);
        if (cur is null)
        {
            return null;
        }

        using (var conn = Database.OpenConnection())
        using (var tx = conn.BeginTransaction())
        {
            foreach (var sql in new[]
                     {
                         "DELETE FROM account_shops WHERE account_id = $id;",
                         "DELETE FROM km_config WHERE account_id = $id;",
                         "DELETE FROM km_program_daily WHERE account_id = $id;",
                         "DELETE FROM marketing_selection WHERE account_id = $id;",
                         "DELETE FROM accounts WHERE Id = $id;",
                     })
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        try { onCleanProgress?.Invoke(id); } catch { /* best-effort */ }
        CleanMarketingProfiles(id);
        RaiseAccountsChanged();
        return null;
    }

    public MarketingChonChay GetSelection(long accountId)
    {
        using var conn = Database.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT chon_km, chon_combo, chon_flash, lich_tu_dong
                            FROM marketing_selection WHERE account_id = $id;";
        cmd.Parameters.AddWithValue("$id", accountId);
        using var r = cmd.ExecuteReader();
        if (r.Read())
        {
            return new MarketingChonChay(
                accountId,
                r.GetInt32(0) != 0,
                r.GetInt32(1) != 0,
                r.GetInt32(2) != 0,
                r.GetInt32(3) != 0);
        }

        var cf = KmConfigRepo.Get(accountId);
        return new MarketingChonChay(
            accountId,
            cf.TuDong,
            cf.ComboBat,
            cf.FlashBat,
            cf.TuDong || cf.ComboBat || cf.FlashBat);
    }

    public void SaveSelection(MarketingChonChay sel)
    {
        using var conn = Database.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO marketing_selection (account_id, chon_km, chon_combo, chon_flash, lich_tu_dong)
                            VALUES ($id, $km, $combo, $flash, $lich)
                            ON CONFLICT(account_id) DO UPDATE SET
                                chon_km = $km,
                                chon_combo = $combo,
                                chon_flash = $flash,
                                lich_tu_dong = $lich;";
        cmd.Parameters.AddWithValue("$id", sel.AccountId);
        cmd.Parameters.AddWithValue("$km", sel.ChonKm ? 1 : 0);
        cmd.Parameters.AddWithValue("$combo", sel.ChonCombo ? 1 : 0);
        cmd.Parameters.AddWithValue("$flash", sel.ChonFlash ? 1 : 0);
        cmd.Parameters.AddWithValue("$lich", sel.LichTuDong ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public int GetSoLuongSongSong()
    {
        var raw = GetSetting(KhoaSoLuongSongSong);
        if (string.IsNullOrWhiteSpace(raw)
            || !int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var soLuong))
        {
            return SoLuongSongSongMacDinh;
        }
        return Math.Clamp(soLuong, SoLuongSongSongToiThieu, SoLuongSongSongToiDa);
    }

    public void SaveSoLuongSongSong(int soLuong)
    {
        var chuan = Math.Clamp(soLuong, SoLuongSongSongToiThieu, SoLuongSongSongToiDa);
        SetSetting(KhoaSoLuongSongSong, chuan.ToString(CultureInfo.InvariantCulture));
    }

    public void NotifyShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
    {
        ResultsRepo.UpsertShopsTheoKieu(accountId, shops, KieuDangNhap.Subaccount, xoaShopKhongCon: danhSachDayDu);
    }

    public IReadOnlyList<MarketingCheckDonPreviewItem> PreviewImportFromCheckDon()
    {
        var snap = _checkDonSource?.Invoke();
        if (snap is null || snap.Accounts.Count == 0)
        {
            return Array.Empty<MarketingCheckDonPreviewItem>();
        }

        var existingEmails = AccountsRepo.GetAll()
            .Select(a => a.Email.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shopCounts = snap.Shops
            .GroupBy(s => s.AccountId)
            .ToDictionary(g => g.Key, g => g.Count());

        return snap.Accounts
            .Where(a => a.KieuDangNhap == KieuDangNhap.Subaccount && !string.IsNullOrWhiteSpace(a.Email))
            .Select(a => new MarketingCheckDonPreviewItem(
                a.Id,
                a.Email.Trim(),
                shopCounts.TryGetValue(a.Id, out var c) ? c : 0,
                existingEmails.Contains(a.Email.Trim())))
            .ToList();
    }

    public MarketingImportCheckDonResult ImportFromCheckDon()
    {
        var snap = _checkDonSource?.Invoke();
        if (snap is null || snap.Accounts.Count == 0)
        {
            return new MarketingImportCheckDonResult(0, 0, 0, "Không có Subaccount nào bên Check Đơn để nhập.");
        }

        var (addedAccounts, updatedAccounts, addedShops) = CopySubaccountsFromSnapshot(snap, onlyAddMissingShops: true);
        if (addedAccounts > 0 || updatedAccounts > 0)
        {
            RaiseAccountsChanged();
        }

        var msg = addedAccounts == 0 && addedShops == 0
            ? "Mọi Subaccount và shop bên Check Đơn đã có sẵn trong Marketing."
            : $"Đã nhập từ Check Đơn: +{addedAccounts} tài khoản mới" +
              (updatedAccounts > 0 ? $", bổ sung shop cho {updatedAccounts} tài khoản đã có" : "") +
              $", +{addedShops} shop.";
        return new MarketingImportCheckDonResult(addedAccounts, updatedAccounts, addedShops, msg);
    }

    public void CleanMarketingProfiles(long accountId)
    {
        var prefix = accountId.ToString(CultureInfo.InvariantCulture) + "-";
        try
        {
            var mktDir = Path.Combine(BaseDir, "profiles", "marketing");
            if (!Directory.Exists(mktDir))
            {
                return;
            }
            foreach (var dir in Directory.GetDirectories(mktDir, prefix + "*"))
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best-effort */ }
            }
        }
        catch { /* best-effort */ }
    }

    private (int AddedAccounts, int UpdatedAccounts, int AddedShops) CopySubaccountsFromSnapshot(
        CheckDonMarketingSnapshot snap, bool onlyAddMissingShops)
    {
        var byEmail = AccountsRepo.GetAll()
            .GroupBy(a => a.Email.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var shopsBySourceAcc = snap.Shops
            .GroupBy(s => s.AccountId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var addedAccounts = 0;
        var updatedAccounts = 0;
        var addedShops = 0;

        foreach (var src in snap.Accounts)
        {
            if (src.KieuDangNhap != KieuDangNhap.Subaccount)
            {
                continue;
            }
            var email = (src.Email ?? string.Empty).Trim();
            if (email.Length == 0)
            {
                continue;
            }

            long targetId;
            var isNewAcc = !byEmail.TryGetValue(email, out var existing);
            if (isNewAcc)
            {
                var copy = new Account
                {
                    Email = email,
                    Password = src.Password ?? string.Empty,
                    Phone = src.Phone,
                    Note = src.Note,
                    VerifyEmail = src.VerifyEmail ?? string.Empty,
                    VerifyEmailPassword = src.VerifyEmailPassword ?? string.Empty,
                    KieuDangNhap = KieuDangNhap.Subaccount,
                };
                targetId = AccountsRepo.Insert(copy);
                byEmail[email] = copy;

                if (snap.KmConfigs.TryGetValue(src.Id, out var srcCfg))
                {
                    var copiedCfg = srcCfg with { AccountId = targetId };
                    KmConfigRepo.Save(copiedCfg);
                    SaveSelection(new MarketingChonChay(
                        targetId,
                        srcCfg.TuDong,
                        srcCfg.ComboBat,
                        srcCfg.FlashBat,
                        srcCfg.TuDong || srcCfg.ComboBat || srcCfg.FlashBat));
                }
                else
                {
                    KmConfigRepo.Save(KmConfigRepository.MacDinh(targetId));
                }

                addedAccounts++;
            }
            else
            {
                targetId = existing!.Id;
            }

            if (!shopsBySourceAcc.TryGetValue(src.Id, out var srcShops) || srcShops.Count == 0)
            {
                continue;
            }

            var existingLogins = onlyAddMissingShops
                ? ResultsRepo.GetShops(targetId).Select(s => s.ShopLogin.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var itemsToAdd = new List<ShopListItem>();
            var metaToAdd = new List<AccountShopChiTiet>();
            foreach (var sh in srcShops)
            {
                var login = (sh.ShopLogin ?? string.Empty).Trim();
                if (login.Length == 0 || existingLogins.Contains(login))
                {
                    continue;
                }
                existingLogins.Add(login);
                itemsToAdd.Add(new ShopListItem(sh.ShopId ?? string.Empty, sh.ShopName ?? login, login));
                metaToAdd.Add(sh);
            }

            if (itemsToAdd.Count > 0)
            {
                ResultsRepo.UpsertShops(targetId, itemsToAdd, ghiShopId: false);
                foreach (var sh in metaToAdd)
                {
                    var login = sh.ShopLogin.Trim();
                    if (!string.IsNullOrWhiteSpace(sh.SpShopId))
                    {
                        ResultsRepo.GhiSpShopId(targetId, login, sh.SpShopId!, sh.ShopName, khopTheoTenThoi: false, out _);
                    }
                    if (sh.ProductCount is not null || sh.ProductLimit is not null)
                    {
                        ResultsRepo.SaveProductCount(targetId, login, sh.ProductCount, sh.ProductLimit);
                    }
                }
                addedShops += itemsToAdd.Count;
                if (!isNewAcc)
                {
                    updatedAccounts++;
                }
            }
        }

        return (addedAccounts, updatedAccounts, addedShops);
    }

    private bool IsAccountBusy(long accountId)
    {
        try
        {
            if (Guard?.ThuocTaiKhoan(accountId) == true) { return true; }
            return _isBusyCheck?.Invoke(accountId) == true;
        }
        catch { return false; }
    }

    private string? GetSetting(string key)
    {
        using var conn = Database.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    private bool HasSetting(string key)
    {
        using var conn = Database.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM settings WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() is not null;
    }

    private void SetSetting(string key, string value)
    {
        using var conn = Database.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    private void RaiseAccountsChanged()
    {
        try { AccountsChanged?.Invoke(); } catch { /* bỏ qua */ }
    }
}
