using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Nguồn dữ liệu CHỈ ĐỌC của module Check Đơn phục vụ nút "Nhập từ Check Đơn" trong Product Man.
/// Null khi module Check Đơn chưa dựng được (Product Man vẫn hoạt động hoàn toàn độc lập).
/// </summary>
public sealed record CheckDonImportSnapshot(
    IReadOnlyList<Account> Accounts,
    IReadOnlyList<AccountShopChiTiet> Shops);

/// <summary>
/// Kho tài khoản &amp; danh sách shop theo tài khoản RIÊNG của Product Man (SQLite <c>&lt;Workspace&gt;\upload\pm-accounts.db</c>),
/// hoàn toàn độc lập với DB của Check Đơn. Tái sử dụng schema chuẩn (<c>accounts</c> + <c>account_shops</c>) của <see cref="Database"/>
/// để <see cref="XemLaneHost"/>, <see cref="OrdersBridgeSession"/> và <see cref="XuLyDonShopee.Core.Services.MoShop.TimTaiKhoanMoShop"/>
/// chạy thẳng trên dữ liệu riêng của Product Man.
/// </summary>
public sealed class PmAccountStore : IPmAccountService
{
    private readonly Func<CheckDonImportSnapshot?>? _checkDonSource;
    private readonly Func<long, bool>? _isBusyCheck;

    public Database Database { get; }
    public AccountRepository AccountsRepo { get; }
    public ResultsRepository ResultsRepo { get; }

    /// <summary>Thư mục gốc dữ liệu của kho tài khoản Product Man (<c>dirname(pm-accounts.db)</c>) — hồ sơ Brave nằm dưới <c>profiles\xem\&lt;id&gt;-brave</c>.</summary>
    public string BaseDir { get; }

    /// <summary>Guard kiểm tra cửa sổ Xem của tài khoản có đang mở không (gắn sau khi dựng <see cref="XemLaneHost"/>).</summary>
    public ICuaSoXemGuard? Guard { get; set; }

    public PmAccountStore(
        string dbPath,
        Func<CheckDonImportSnapshot?>? checkDonSource = null,
        Func<long, bool>? isBusyCheck = null)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
        {
            throw new ArgumentException("Đường dẫn DB tài khoản Product Man không được rỗng.", nameof(dbPath));
        }
        Database = new Database(dbPath);
        AccountsRepo = new AccountRepository(Database);
        ResultsRepo = new ResultsRepository(Database);
        BaseDir = Path.GetDirectoryName(Database.Path) ?? ".";
        _checkDonSource = checkDonSource;
        _isBusyCheck = isBusyCheck;
    }

    public event Action? AccountsChanged;
    public event Action<long, IReadOnlyList<PmAccountShopRecord>>? AccountShopsUpdated;
    public event Action<long, IReadOnlyList<PmAccountShopRecord>, IReadOnlyList<PmRemovedShopInfo>>? AccountShopListSynced;

    private bool IsAccountBusy(long accountId)
    {
        try
        {
            if (Guard?.ThuocTaiKhoan(accountId) == true) { return true; }
            return _isBusyCheck?.Invoke(accountId) == true;
        }
        catch { return false; }
    }

    public IReadOnlyList<PmAccountRecord> ListAccounts()
        => AccountsRepo.GetAll().Select(ToRecord).ToList();

    public PmAccountRecord? GetAccount(long id)
        => AccountsRepo.GetById(id) is { } a ? ToRecord(a) : null;

    public PmAccountSaveResult SaveAccount(PmAccountRecord record)
    {
        if (record is null)
        {
            return new PmAccountSaveResult(false, null, "Thiếu thông tin tài khoản.");
        }

        var email = (record.Email ?? string.Empty).Trim();
        if (email.Length == 0)
        {
            return new PmAccountSaveResult(false, null, "Tên đăng nhập không được để trống.");
        }

        var existingAll = AccountsRepo.GetAll();
        if (existingAll.Any(a => a.Id != record.Id && string.Equals(a.Email.Trim(), email, StringComparison.OrdinalIgnoreCase)))
        {
            return new PmAccountSaveResult(false, null, $"Tên đăng nhập \"{email}\" đã tồn tại trong Product Man.");
        }

        var kieu = ToCoreLoginType(record.LoginType);
        if (kieu == KieuDangNhap.Subaccount && string.IsNullOrEmpty(record.Password))
        {
            return new PmAccountSaveResult(false, null, "Tài khoản phụ (Subaccount) cần nhập mật khẩu đăng nhập.");
        }

        if (record.Id <= 0)
        {
            var created = new Account
            {
                Email = email,
                Password = record.Password ?? string.Empty,
                VerifyEmail = (record.VerifyEmail ?? string.Empty).Trim(),
                VerifyEmailPassword = record.VerifyEmailPassword ?? string.Empty,
                KieuDangNhap = kieu,
                Note = string.IsNullOrWhiteSpace(record.Note) ? null : record.Note.Trim(),
            };
            AccountsRepo.Insert(created);
            RaiseAccountsChanged();
            return new PmAccountSaveResult(true, ToRecord(created), null);
        }

        var cur = AccountsRepo.GetById(record.Id);
        if (cur is null)
        {
            return new PmAccountSaveResult(false, null, "Tài khoản không còn tồn tại (có thể đã bị xoá).");
        }

        var loginTypeChanged = cur.KieuDangNhap != kieu;
        var emailChanged = !string.Equals(cur.Email.Trim(), email, StringComparison.OrdinalIgnoreCase);

        if ((loginTypeChanged || emailChanged) && IsAccountBusy(cur.Id))
        {
            return new PmAccountSaveResult(false, null,
                "Cửa sổ xem của tài khoản này đang mở — bấm \"Đóng list shop\" hoặc đợi chạy xong trước khi đổi tên đăng nhập / kiểu đăng nhập.");
        }

        var oldEmail = cur.Email;
        cur.Email = email;
        cur.Password = record.Password ?? string.Empty;
        cur.VerifyEmail = (record.VerifyEmail ?? string.Empty).Trim();
        cur.VerifyEmailPassword = record.VerifyEmailPassword ?? string.Empty;
        cur.KieuDangNhap = kieu;
        cur.Note = string.IsNullOrWhiteSpace(record.Note) ? null : record.Note.Trim();
        AccountsRepo.Update(cur);

        if (loginTypeChanged)
        {
            ResultsRepo.XoaShopCuaTaiKhoan(cur.Id);
            CleanXemProfiles(cur.Id);
            RaiseAccountShopsUpdated(cur.Id);
        }
        else if (emailChanged && cur.KieuDangNhap == KieuDangNhap.VaoThang)
        {
            ResultsRepo.DoiNhanShop(cur.Id, oldEmail, email);
            RaiseAccountShopsUpdated(cur.Id);
        }

        RaiseAccountsChanged();
        return new PmAccountSaveResult(true, ToRecord(cur), null);
    }

    public string? DeleteAccount(long id)
    {
        if (IsAccountBusy(id))
        {
            return "Cửa sổ xem của tài khoản này đang mở — bấm \"Đóng list shop\" hoặc \"Dừng\" rồi mới xoá.";
        }

        var cur = AccountsRepo.GetById(id);
        if (cur is null)
        {
            return null;
        }

        ResultsRepo.XoaShopCuaTaiKhoan(id);
        AccountsRepo.Delete(id);
        CleanXemProfiles(id);
        RaiseAccountsChanged();
        return null;
    }

    public string? ForgetPinnedShop(long accountId)
    {
        if (IsAccountBusy(accountId))
        {
            return "Cửa sổ xem của tài khoản này đang mở — đóng cửa sổ trước khi quên shop đã lưu.";
        }

        var acc = AccountsRepo.GetById(accountId);
        if (acc is null)
        {
            return "Không tìm thấy tài khoản.";
        }

        ResultsRepo.XoaShopIdCuaTaiKhoan(accountId);
        RaiseAccountShopsUpdated(accountId);
        RaiseAccountsChanged();
        return null;
    }

    public IReadOnlyList<PmAccountShopRecord> ListShops(long accountId)
        => ResultsRepo.GetShopsChiTiet(accountId).Select(ToShopRecord).ToList();

    public IReadOnlyList<PmAccountShopRecord> ListAllShops()
        => ResultsRepo.GetShopsChiTiet(null).Select(ToShopRecord).ToList();

    public string? AddManualShop(long accountId, string shopLogin, string? shopName, string? spShopId)
    {
        var acc = AccountsRepo.GetById(accountId);
        if (acc is null)
        {
            return "Không tìm thấy tài khoản.";
        }

        var login = (shopLogin ?? string.Empty).Trim();
        if (login.Length == 0)
        {
            return "Chưa nhập tên đăng nhập / mã shop.";
        }

        var cleanId = string.IsNullOrWhiteSpace(spShopId) ? null : spShopId.Trim();
        if (cleanId is not null && (!long.TryParse(cleanId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0))
        {
            return $"shop_id \"{cleanId}\" không hợp lệ (phải là số nguyên dương).";
        }

        var display = string.IsNullOrWhiteSpace(shopName) ? login : shopName.Trim();
        var item = new ShopListItem(cleanId ?? string.Empty, display, login);
        ResultsRepo.UpsertShops(accountId, new[] { item }, ghiShopId: acc.KieuDangNhap == KieuDangNhap.VaoThang);
        if (cleanId is not null && acc.KieuDangNhap == KieuDangNhap.Subaccount)
        {
            ResultsRepo.GhiSpShopId(accountId, login, cleanId, display, khopTheoTenThoi: false, out _);
        }

        RaiseAccountShopsUpdated(accountId);
        return null;
    }

    public void RemoveShop(long accountId, string shopLogin)
    {
        if (ResultsRepo.XoaMotShop(accountId, shopLogin) > 0)
        {
            RaiseAccountShopsUpdated(accountId);
        }
    }

    // ────────── Callbacks từ XemLaneHost (đọc picker / số SP / xác minh shop) ──────────

    public void NotifyShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
    {
        var acc = AccountsRepo.GetById(accountId);
        if (acc is null)
        {
            return;
        }
        var daXoa = ResultsRepo.UpsertShopsTheoKieuChiTiet(accountId, shops, acc.KieuDangNhap, xoaShopKhongCon: danhSachDayDu);
        var current = ListShops(accountId);
        RaiseAccountShopsUpdated(accountId, current);
        if (danhSachDayDu && daXoa.Count > 0)
        {
            var removed = daXoa.Select(x => new PmRemovedShopInfo(accountId, x.ShopLogin, x.ShopeeShopId)).ToList();
            try { AccountShopListSynced?.Invoke(accountId, current, removed); } catch { /* bỏ qua */ }
        }
    }

    public void NotifyProductCount(long accountId, string shopLogin, int? tongSp, int? gioiHanSp)
    {
        ResultsRepo.SaveProductCount(accountId, shopLogin, tongSp, gioiHanSp);
        RaiseAccountShopsUpdated(accountId);
    }

    public string? NotifyShopVerified(long accountId, string shopLogin, string spShopId, string? tenShop, bool khopTheoTenThoi = false)
    {
        if (string.IsNullOrWhiteSpace(spShopId))
        {
            return null;
        }
        ResultsRepo.GhiSpShopId(accountId, shopLogin, spShopId, tenShop, khopTheoTenThoi, out var lyDo);
        if (lyDo is null)
        {
            RaiseAccountShopsUpdated(accountId);
        }
        return lyDo;
    }

    // ────────── Nhập từ Check Đơn (1 chiều, thủ công theo yêu cầu người dùng) ──────────

    public bool CanImportFromCheckDon => _checkDonSource is not null;

    public IReadOnlyList<PmCheckDonAccountSummary> PreviewImportFromCheckDon()
    {
        var snap = _checkDonSource?.Invoke();
        if (snap is null || snap.Accounts.Count == 0)
        {
            return Array.Empty<PmCheckDonAccountSummary>();
        }

        var existingEmails = AccountsRepo.GetAll()
            .Select(a => a.Email.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shopCounts = snap.Shops
            .GroupBy(s => s.AccountId)
            .ToDictionary(g => g.Key, g => g.Count());

        return snap.Accounts.Select(a => new PmCheckDonAccountSummary(
            a.Id,
            a.Email,
            ToPmLoginType(a.KieuDangNhap),
            shopCounts.TryGetValue(a.Id, out var c) ? c : 0,
            existingEmails.Contains(a.Email.Trim()))).ToList();
    }

    public PmImportCheckDonResult ImportFromCheckDon()
    {
        var snap = _checkDonSource?.Invoke();
        if (snap is null || snap.Accounts.Count == 0)
        {
            return new PmImportCheckDonResult(0, 0, 0, Array.Empty<PmAccountShopRecord>(),
                "Không có tài khoản nào bên Check Đơn để nhập.");
        }

        var byEmail = AccountsRepo.GetAll()
            .GroupBy(a => a.Email.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var shopsBySourceAcc = snap.Shops
            .GroupBy(s => s.AccountId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var addedAccounts = 0;
        var updatedAccounts = 0;
        var addedShops = 0;
        var touchedAccountIds = new HashSet<long>();
        var importedShops = new List<PmAccountShopRecord>();

        foreach (var src in snap.Accounts)
        {
            var email = (src.Email ?? string.Empty).Trim();
            if (email.Length == 0)
            {
                continue;
            }

            long targetId;
            KieuDangNhap targetKieu;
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
                    KieuDangNhap = src.KieuDangNhap,
                };
                targetId = AccountsRepo.Insert(copy);
                targetKieu = copy.KieuDangNhap;
                byEmail[email] = copy;
                addedAccounts++;
                touchedAccountIds.Add(targetId);
            }
            else
            {
                targetId = existing!.Id;
                targetKieu = existing.KieuDangNhap;
            }

            if (!shopsBySourceAcc.TryGetValue(src.Id, out var srcShops) || srcShops.Count == 0)
            {
                continue;
            }

            var existingLogins = ResultsRepo.GetShops(targetId)
                .Select(s => s.ShopLogin.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missingItems = new List<ShopListItem>();
            var newSourceRows = new List<AccountShopChiTiet>();
            foreach (var sh in srcShops)
            {
                var login = (sh.ShopLogin ?? string.Empty).Trim();
                if (login.Length == 0 || existingLogins.Contains(login))
                {
                    continue;
                }
                existingLogins.Add(login);
                missingItems.Add(new ShopListItem(sh.ShopId ?? string.Empty, sh.ShopName ?? login, login));
                newSourceRows.Add(sh);
            }

            if (missingItems.Count > 0)
            {
                ResultsRepo.UpsertShops(targetId, missingItems, ghiShopId: targetKieu == KieuDangNhap.VaoThang);
                foreach (var sh in newSourceRows)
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
                addedShops += missingItems.Count;
                if (!isNewAcc)
                {
                    updatedAccounts++;
                }
                touchedAccountIds.Add(targetId);
            }
        }

        foreach (var id in touchedAccountIds)
        {
            var shops = ListShops(id);
            importedShops.AddRange(shops);
            RaiseAccountShopsUpdated(id, shops);
        }
        if (addedAccounts > 0 || updatedAccounts > 0)
        {
            RaiseAccountsChanged();
        }

        var msg = addedAccounts == 0 && addedShops == 0
            ? "Mọi tài khoản và shop bên Check Đơn đã có sẵn trong Product Man."
            : $"Đã nhập từ Check Đơn: +{addedAccounts} tài khoản mới" +
              (updatedAccounts > 0 ? $", bổ sung shop cho {updatedAccounts} tài khoản đã có" : "") +
              $", +{addedShops} shop.";
        return new PmImportCheckDonResult(addedAccounts, updatedAccounts, addedShops, importedShops, msg);
    }

    // ────────── Helpers ──────────

    private PmAccountRecord ToRecord(Account a)
    {
        var pinned = ResultsRepo.LayShopDaLuu(a.Id);
        string? pinnedText = null;
        if (pinned.Count > 0)
        {
            pinnedText = string.Join(", ", pinned.Select(p =>
                string.IsNullOrWhiteSpace(p.ShopName) ? p.ShopId : $"{p.ShopName.Trim()} ({p.ShopId})"));
        }
        var canForget = a.KieuDangNhap == KieuDangNhap.VaoThang && ResultsRepo.CoDauVetCanQuenShop(a.Id);
        return new PmAccountRecord(
            a.Id,
            a.Email,
            a.Password,
            a.VerifyEmail,
            a.VerifyEmailPassword,
            ToPmLoginType(a.KieuDangNhap),
            a.Note,
            HasCookie: !string.IsNullOrWhiteSpace(a.Cookie),
            PinnedShopText: pinnedText,
            CanForgetPinnedShop: canForget);
    }

    private static PmAccountShopRecord ToShopRecord(AccountShopChiTiet s)
        => new(s.AccountId, s.ShopLogin, s.ShopName, s.SortOrder, s.ShopId, s.SpShopId, s.ProductCount, s.ProductLimit, s.UpdatedAt);

    private static PmLoginType ToPmLoginType(KieuDangNhap k)
        => k == KieuDangNhap.VaoThang ? PmLoginType.VaoThang : PmLoginType.Subaccount;

    private static KieuDangNhap ToCoreLoginType(PmLoginType k)
        => k == PmLoginType.VaoThang ? KieuDangNhap.VaoThang : KieuDangNhap.Subaccount;

    private void CleanXemProfiles(long accountId)
    {
        var prefix = accountId.ToString(CultureInfo.InvariantCulture) + "-";
        try
        {
            var xemDir = Path.Combine(BaseDir, "profiles", "xem");
            if (Directory.Exists(xemDir))
            {
                foreach (var dir in Directory.GetDirectories(xemDir, prefix + "*"))
                {
                    try { Directory.Delete(dir, recursive: true); } catch { /* best-effort */ }
                }
            }
        }
        catch { /* best-effort */ }

        try
        {
            var workerRoot = Path.Combine(BaseDir, "profiles", "xem-viec");
            if (Directory.Exists(workerRoot))
            {
                foreach (var slotDir in Directory.GetDirectories(workerRoot))
                {
                    foreach (var dir in Directory.GetDirectories(slotDir, prefix + "*"))
                    {
                        try { Directory.Delete(dir, recursive: true); } catch { /* best-effort */ }
                    }
                }
            }
        }
        catch { /* best-effort */ }
    }

    private void RaiseAccountsChanged()
    {
        try { AccountsChanged?.Invoke(); } catch { /* bỏ qua */ }
    }

    private void RaiseAccountShopsUpdated(long accountId, IReadOnlyList<PmAccountShopRecord>? shops = null)
    {
        try { AccountShopsUpdated?.Invoke(accountId, shops ?? ListShops(accountId)); } catch { /* bỏ qua */ }
    }
}
