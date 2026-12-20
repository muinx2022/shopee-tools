using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Forms;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>Lựa chọn kiểu đăng nhập cho ComboBox ở tab Tài khoản Product Man.</summary>
public sealed record PmLoginTypeOption(PmLoginType Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Một dòng trong danh sách tài khoản Product Man (cột trái tab Tài khoản).</summary>
public sealed partial class PmAccountListItem : ObservableObject
{
    public PmAccountListItem(PmAccountRecord record, int shopCount)
    {
        Record = record;
        ShopCount = shopCount;
    }

    public PmAccountRecord Record { get; private set; }
    public long Id => Record.Id;
    public string Email => Record.Email;
    public PmLoginType LoginType => Record.LoginType;
    public bool IsVaoThang => Record.LoginType == PmLoginType.VaoThang;
    public string Note => Record.Note ?? "";
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShopCountText))]
    private int _shopCount;

    public string ShopCountText => $"{ShopCount} shop";

    public string NoteSuffix => string.IsNullOrWhiteSpace(Note) ? "" : $" · {Note.Trim()}";

    public void Update(PmAccountRecord record, int shopCount)
    {
        Record = record;
        ShopCount = shopCount;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>Một dòng trong bảng Shops của tài khoản Product Man đang chọn.</summary>
public sealed class PmAccountShopRow
{
    public PmAccountShopRow(int index, PmAccountShopRecord shop, AccountForm? linkedForm)
    {
        Index = index;
        Shop = shop;
        LinkedForm = linkedForm;
    }

    public int Index { get; }
    public PmAccountShopRecord Shop { get; }
    public AccountForm? LinkedForm { get; }

    public string ShopLogin => Shop.ShopLogin;
    public string ShopName => Shop.DisplayName;
    public string ShopIdText => Shop.ResolvedShopId ?? "—";
    public string ProductCountText => Shop.ProductCount is not { } c
        ? "—"
        : Shop.ProductLimit is { } lim
            ? $"{c:N0}/{lim:N0}"
            : $"{c:N0}";
    public string LinkedStatusText => LinkedForm is null ? "Chưa có trong danh sách shop" : $"Đã liên kết ({LinkedForm.Id})";
}

/// <summary>Mục chọn bộ lọc tài khoản ở tab Đồng bộ Shopee &amp; tab Xuất Excel.</summary>
public sealed record PmAccountFilterOption(long? AccountId, string Label, bool UnassignedOnly = false)
{
    public bool Matches(AccountForm form) =>
        UnassignedOnly ? (form.PmAccountId is null || string.IsNullOrWhiteSpace(form.PmAccountName))
        : AccountId is null || form.PmAccountId == AccountId;

    public override string ToString() => Label;
}

/// <summary>Mục chọn gán tài khoản cho một shop ở chi tiết tab Đồng bộ Shopee.</summary>
public sealed record PmAccountAssignOption(long? AccountId, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class MainViewModel
{
    private IPmAccountService _pmAccounts = DisabledPmAccountService.Instance;
    private readonly List<PmAccountListItem> _allPmAccounts = [];
    private readonly Dictionary<long, string> _pmAccountNames = [];
    private bool _syncingPmAssign;
    private bool _syncingPmFilter;

    public static IReadOnlyList<PmLoginTypeOption> PmLoginTypeOptions { get; } =
    [
        new(PmLoginType.Subaccount, "Tài khoản phụ (Subaccount — nhiều shop)"),
        new(PmLoginType.VaoThang, "Vào thẳng banhang.shopee.vn (shop riêng, 1 shop)"),
    ];

    /// <summary>Danh sách tài khoản Product Man hiển thị (đã lọc theo ô tìm kiếm).</summary>
    public ObservableCollection<PmAccountListItem> FilteredPmAccounts { get; } = [];

    /// <summary>Danh sách shop thuộc tài khoản Product Man đang chọn.</summary>
    public ObservableCollection<PmAccountShopRow> SelectedPmAccountShops { get; } = [];

    /// <summary>Tùy chọn lọc theo tài khoản (dùng chung cho ComboBox ở Đồng bộ Shopee &amp; Xuất Excel).</summary>
    public ObservableCollection<PmAccountFilterOption> PmAccountFilterOptions { get; } = [];

    /// <summary>Tùy chọn gán tài khoản cho shop đang chọn ở màn Đồng bộ Shopee.</summary>
    public ObservableCollection<PmAccountAssignOption> PmAccountAssignChoices { get; } = [];

    /// <summary>Danh sách shop hiển thị ở tab Xuất Excel (đã lọc theo <see cref="SelectedExportAccountFilter"/>).</summary>
    public ObservableCollection<AccountForm> FilteredExportAccounts { get; } = [];

    /// <summary>Có ít nhất 1 tài khoản Product Man đã tạo không (quyết định cách đặt tên nhóm "Chưa gán tài khoản").</summary>
    public bool HasPmAccounts => _allPmAccounts.Count > 0;

    public int PmAccountCount => _allPmAccounts.Count;

    public bool CanImportFromCheckDon => _pmAccounts.CanImportFromCheckDon;

    [ObservableProperty] private string _pmAccountSearchText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPmAccountPlaceholder), nameof(IsPmAccountEditing))]
    [NotifyCanExecuteChangedFor(nameof(DeletePmAccountCommand), nameof(AddPmManualShopCommand), nameof(OpenPmAccountListShopCommand), nameof(ForgetPmPinnedShopCommand))]
    private PmAccountListItem? _selectedPmAccount;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemovePmAccountShopCommand), nameof(GoToShopSyncCommand), nameof(GoToShopExportCommand))]
    private PmAccountShopRow? _selectedPmAccountShop;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPmAccountPlaceholder), nameof(IsPmAccountEditing))]
    private bool _isPmAccountNew;

    [ObservableProperty] private int _pmAccountDetailTabIndex;

    public bool IsPmAccountEditing => IsPmAccountNew || SelectedPmAccount is not null;

    public bool ShowPmAccountPlaceholder => !IsPmAccountEditing;

    // ── Form sửa tài khoản Product Man ──
    [ObservableProperty] private string _pmEditEmail = "";
    [ObservableProperty] private string _pmEditPassword = "";
    [ObservableProperty] private string _pmEditVerifyEmail = "";
    [ObservableProperty] private string _pmEditVerifyEmailPassword = "";
    [ObservableProperty] private string _pmEditNote = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PmEditIsSubaccount), nameof(PmEditIsVaoThang))]
    private PmLoginType _pmEditLoginType = PmLoginType.Subaccount;

    public bool PmEditIsSubaccount => PmEditLoginType == PmLoginType.Subaccount;
    public bool PmEditIsVaoThang => PmEditLoginType == PmLoginType.VaoThang;

    [ObservableProperty] private bool _pmShowPassword;
    [ObservableProperty] private bool _pmShowVerifyEmailPassword;
    [ObservableProperty] private string _pmPinnedShopText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForgetPmPinnedShopCommand))]
    private bool _pmCanForgetPinnedShop;

    [ObservableProperty] private string _pmAccountError = "";
    [ObservableProperty] private string _pmAccountStatus = "";

    // ── Thêm shop thủ công vào tài khoản ──
    [ObservableProperty] private string _pmNewShopLogin = "";
    [ObservableProperty] private string _pmNewShopName = "";
    [ObservableProperty] private string _pmNewShopId = "";

    // ── Bộ lọc theo tài khoản + ô tìm kiếm shop ở tab Đồng bộ Shopee & Xuất Excel ──
    [ObservableProperty] private PmAccountFilterOption? _selectedSyncAccountFilter;
    [ObservableProperty] private PmAccountFilterOption? _selectedExportAccountFilter;

    [ObservableProperty] private string _syncShopSearchText = "";
    [ObservableProperty] private string _exportShopSearchText = "";

    /// <summary>Tài khoản Product Man được chọn gán cho shop đang chọn ở màn Đồng bộ Shopee.</summary>
    [ObservableProperty] private PmAccountAssignOption? _pickedShopPmAccount;

    // ─────────────────── Khởi tạo & đồng bộ ───────────────────

    private readonly SemaphoreSlim _flushHubDeletesGate = new(1, 1);

    private void InitPmAccounts(IPmAccountService? pmAccounts)
    {
        _pmAccounts = pmAccounts ?? DisabledPmAccountService.Instance;
        _pmAccounts.AccountsChanged += OnPmAccountsChangedFromStore;
        _pmAccounts.AccountShopsUpdated += OnPmAccountShopsUpdatedFromStore;
        _pmAccounts.AccountShopListSynced += OnPmAccountShopListSyncedFromStore;

        ReloadPmAccounts(selectAccountId: null);
        // Nếu đã có tài khoản & shop trong pm-accounts.db, đảm bảo các shop trong seller-accounts.json được gán PmAccountName + đồng bộ liên kết.
        SyncAllPmShopsIntoSellerAccounts(logAdded: false);
        RebuildExportAccounts();
        RefreshBulkSelectionSummary();
        OnPropertyChanged(nameof(CanImportFromCheckDon));
        // Danh sách tab Upload nhiều shop dựng sau InitShopee (cờ đã export + ui state thật).
    }

    private void OnPmAccountsChangedFromStore() => _ui(() =>
    {
        ReloadPmAccounts(SelectedPmAccount?.Id);
        RefreshSecretSnapshot();
        YeuCauLamMoiUploadNhieuShop();
        YeuCauLamMoiGanVideo();
    });

    private void OnPmAccountShopsUpdatedFromStore(long accountId, IReadOnlyList<PmAccountShopRecord> shops) => _ui(() =>
    {
        SyncShopsFromPmAccount(accountId, shops, logAdded: true);
        ReloadPmAccounts(SelectedPmAccount?.Id);
        if (SelectedPmAccount?.Id == accountId) ReloadSelectedPmAccountShops();
        // Sau khi extension / XemLane vừa đồng bộ xong 1 shop (ghi sp_shop_id / số SP), tự làm mới danh sách Hub ở nền
        // để SP vừa đẩy lên Hub hiện ngay mà không phải đợi 5 phút hay bấm Làm mới.
        if (_refreshing == 0 && !LoadFailed && shops.Any(s => !string.IsNullOrWhiteSpace(s.SpShopId)))
            _ = RefreshShopeeShopsAsync(nen: true);
        YeuCauLamMoiUploadNhieuShop();
        YeuCauLamMoiGanVideo();
    });

    partial void OnPmAccountSearchTextChanged(string value) => ApplyPmAccountFilter();

    partial void OnSelectedPmAccountChanged(PmAccountListItem? value)
    {
        if (value is not null)
        {
            IsPmAccountNew = false;
            LoadPmAccountForm(value.Record);
            ReloadSelectedPmAccountShops();
        }
        else if (!IsPmAccountNew)
        {
            ClearPmAccountForm();
            SelectedPmAccountShops.Clear();
        }
        PmAccountError = "";
        DongBoMacDinhUploadNhieuShop();
        DongBoMacDinhGanVideo();
    }

    partial void OnPmEditPasswordChanged(string value) => RefreshSecretSnapshot();
    partial void OnPmEditVerifyEmailPasswordChanged(string value) => RefreshSecretSnapshot();

    partial void OnSelectedSyncAccountFilterChanged(PmAccountFilterOption? value)
    {
        if (_syncingPmFilter) return;
        RebuildSyncRows();
    }

    partial void OnSyncShopSearchTextChanged(string value) => RebuildSyncRows();

    partial void OnSelectedExportAccountFilterChanged(PmAccountFilterOption? value)
    {
        if (_syncingPmFilter) return;
        RebuildExportAccounts();
        RefreshBulkSelectionSummary();
    }

    partial void OnExportShopSearchTextChanged(string value)
    {
        RebuildExportAccounts();
        RefreshBulkSelectionSummary();
    }

    [RelayCommand]
    private void ClearSyncShopSearch() => SyncShopSearchText = "";

    [RelayCommand]
    private void ClearExportShopSearch() => ExportShopSearchText = "";

    partial void OnPickedShopPmAccountChanged(PmAccountAssignOption? value)
    {
        // value == null chỉ xảy ra khi WPF ComboBox tự xả SelectedItem lúc ItemsSource bị Clear()/đổi;
        // khi người dùng chủ động chọn "(Chưa gán tài khoản)" thì value là PmAccountAssignOption(null, ...).
        if (_syncingPmAssign || value is null || SelectedSyncRow?.Account is not { } f) return;
        if (!ActionTargetAllowed(f)) { SyncPickedShopPmAccount(); return; }
        var targetId = value.AccountId;
        if (f.PmAccountId == targetId) return;
        f.PmAccountId = targetId;
        f.PmAccountName = targetId is long id && _pmAccountNames.TryGetValue(id, out var n) ? n : "";
        if (targetId is long newAccId)
        {
            // Đảm bảo shop cũng xuất hiện trong danh sách Shops của tài khoản đích để "Mở shop" / "Tự xoá" tìm ra.
            var login = !string.IsNullOrWhiteSpace(f.PmShopLogin) ? f.PmShopLogin.Trim()
                : !string.IsNullOrWhiteSpace(f.ShopeeLogin) ? f.ShopeeLogin.Trim()
                : f.Label.Trim();
            if (login.Length > 0)
            {
                if (string.IsNullOrWhiteSpace(f.PmShopLogin)) f.PmShopLogin = login;
                _pmAccounts.AddManualShop(newAccId, login, f.Label.Trim(), LinkedShopId(f)?.ToString(CultureInfo.InvariantCulture));
            }
        }
        RefreshPmAccountFilterOptions();
        RebuildSyncRows();
        RebuildExportAccounts();
    }

    private void SyncPickedShopPmAccount()
    {
        var accId = SelectedSyncRow?.Account?.PmAccountId;
        var match = PmAccountAssignChoices.FirstOrDefault(x => x.AccountId == accId)
                    ?? PmAccountAssignChoices.FirstOrDefault(x => x.AccountId is null);
        if (ReferenceEquals(PickedShopPmAccount, match)) return;
        var prev = _syncingPmAssign;
        _syncingPmAssign = true;
        try { PickedShopPmAccount = match; }
        finally { _syncingPmAssign = prev; }
    }

    private void ReloadPmAccounts(long? selectAccountId)
    {
        var records = _pmAccounts.ListAccounts();
        var allShops = _pmAccounts.ListAllShops();
        var counts = allShops.GroupBy(s => s.AccountId).ToDictionary(g => g.Key, g => g.Count());

        var prevById = _allPmAccounts.ToDictionary(x => x.Id);
        _allPmAccounts.Clear();
        _pmAccountNames.Clear();

        foreach (var r in records)
        {
            _pmAccountNames[r.Id] = r.Email;
            var cnt = counts.TryGetValue(r.Id, out var c) ? c : 0;
            if (prevById.TryGetValue(r.Id, out var existing))
            {
                existing.Update(r, cnt);
                _allPmAccounts.Add(existing);
            }
            else
            {
                _allPmAccounts.Add(new PmAccountListItem(r, cnt));
            }
        }

        // Cập nhật tên tài khoản + cờ HasPmAccounts hiển thị trên mọi AccountForm (chỉ hiển thị — không đánh dấu IsDirty).
        var hasPm = _allPmAccounts.Count > 0;
        foreach (var f in Accounts)
        {
            var name = f.PmAccountId is long id && _pmAccountNames.TryGetValue(id, out var n) ? n : "";
            if (f.PmAccountName != name) f.PmAccountName = name;
            if (f.HasPmAccountsInApp != hasPm) f.HasPmAccountsInApp = hasPm;
        }

        OnPropertyChanged(nameof(HasPmAccounts));
        OnPropertyChanged(nameof(PmAccountCount));
        ApplyPmAccountFilter();

        if (!IsPmAccountNew)
        {
            var target = selectAccountId is long sid ? _allPmAccounts.FirstOrDefault(x => x.Id == sid) : null;
            target ??= FilteredPmAccounts.FirstOrDefault();
            if (!ReferenceEquals(SelectedPmAccount, target)) SelectedPmAccount = target;
            else if (target is not null)
            {
                LoadPmAccountForm(target.Record);
                ReloadSelectedPmAccountShops();
            }
        }

        RefreshPmAccountFilterOptions();
        RebuildSyncRows();
        RebuildExportAccounts();
        SyncPickedShopPmAccount();
    }

    private void ApplyPmAccountFilter()
    {
        var q = PmAccountSearchText.Trim();
        var desired = q.Length == 0
            ? _allPmAccounts.ToList()
            : _allPmAccounts.Where(a =>
                a.Email.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Note.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        FilteredPmAccounts.Clear();
        foreach (var item in desired) FilteredPmAccounts.Add(item);
    }

    private void RefreshPmAccountFilterOptions()
    {
        var prevSync = SelectedSyncAccountFilter;
        var prevExport = SelectedExportAccountFilter;

        var shopCountsByPmAcc = Accounts
            .Where(a => a.PmAccountId is not null)
            .GroupBy(a => a.PmAccountId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());
        var unassignedCount = Accounts.Count(a => a.PmAccountId is null || string.IsNullOrWhiteSpace(a.PmAccountName));

        var filters = new List<PmAccountFilterOption>
        {
            new(null, $"Tất cả tài khoản ({Accounts.Count} shop)"),
        };
        foreach (var acc in _allPmAccounts)
        {
            var c = shopCountsByPmAcc.TryGetValue(acc.Id, out var n) ? n : 0;
            filters.Add(new PmAccountFilterOption(acc.Id, $"{acc.Email} ({c} shop)"));
        }
        if (unassignedCount > 0 && _allPmAccounts.Count > 0)
        {
            filters.Add(new PmAccountFilterOption(null, $"Chưa gán tài khoản ({unassignedCount} shop)", UnassignedOnly: true));
        }

        static PmAccountFilterOption ResolveFilter(List<PmAccountFilterOption> list, PmAccountFilterOption? prev)
        {
            if (prev is null) return list[0];
            if (prev.UnassignedOnly) return list.FirstOrDefault(x => x.UnassignedOnly) ?? list[0];
            if (prev.AccountId is long id) return list.FirstOrDefault(x => x.AccountId == id) ?? list[0];
            return list[0];
        }

        var nextSync = ResolveFilter(filters, prevSync);
        var nextExport = ResolveFilter(filters, prevExport);
        var syncFilterChanged = prevSync?.AccountId != nextSync.AccountId || prevSync?.UnassignedOnly != nextSync.UnassignedOnly;
        var exportFilterChanged = prevExport?.AccountId != nextExport.AccountId || prevExport?.UnassignedOnly != nextExport.UnassignedOnly;

        // Bật cờ đồng bộ trong lúc Clear()+Add() để WPF ComboBox TwoWay xả SelectedItem = null không kích hoạt
        // OnPickedShopPmAccountChanged(null) (gỡ mất tài khoản của shop đang chọn và gọi lồng làm nhân đôi dropdown).
        var prevSyncingFilter = _syncingPmFilter;
        var prevSyncingAssign = _syncingPmAssign;
        _syncingPmFilter = true;
        _syncingPmAssign = true;
        try
        {
            PmAccountFilterOptions.Clear();
            foreach (var f in filters) PmAccountFilterOptions.Add(f);
            SelectedSyncAccountFilter = nextSync;
            SelectedExportAccountFilter = nextExport;

            // Danh sách lựa chọn gán tài khoản cho 1 shop.
            PmAccountAssignChoices.Clear();
            PmAccountAssignChoices.Add(new PmAccountAssignOption(null, "(Chưa gán tài khoản)"));
            foreach (var acc in _allPmAccounts)
                PmAccountAssignChoices.Add(new PmAccountAssignOption(acc.Id, acc.Email));
        }
        finally
        {
            _syncingPmFilter = prevSyncingFilter;
            _syncingPmAssign = prevSyncingAssign;
        }

        SyncPickedShopPmAccount();
        if (syncFilterChanged) RebuildSyncRows();
        if (exportFilterChanged)
        {
            RebuildExportAccounts();
            RefreshBulkSelectionSummary();
        }
    }

    /// <summary>
    /// Thứ tự hiển thị shop DÙNG CHUNG cho cả màn Đồng bộ Shopee và màn Xuất Excel:
    /// khi có tài khoản Product Man thì xếp theo đúng thứ tự tài khoản ở tab Tài khoản (chưa gán xuống cuối),
    /// trong từng tài khoản xếp theo tên hiển thị A–Z; khi chưa có tài khoản PM thì giữ nguyên thứ tự trong danh sách.
    /// </summary>
    internal IReadOnlyList<AccountForm> OrderAccountsForDisplay(IEnumerable<AccountForm> source)
    {
        if (!HasPmAccounts) return source.ToList();
        var accOrder = _allPmAccounts.Select((a, idx) => (a.Id, idx)).ToDictionary(x => x.Id, x => x.idx);
        return source
            .OrderBy(a => a.PmAccountId is long id && accOrder.TryGetValue(id, out var o) ? o : int.MaxValue)
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void RebuildExportAccounts()
    {
        var filter = SelectedExportAccountFilter;
        var q = ExportShopSearchText.Trim();
        var ordered = OrderAccountsForDisplay(
            Accounts.Where(a => (filter is null || filter.Matches(a)) && MatchesAccountSearch(a, q)));

        // Dùng SyncCollection (Insert/Move/Remove tại chỗ) thay vì Clear+Add: ListBox tab Xuất Excel bind TwoWay vào Selected,
        // gọi Clear() sẽ làm ListBox đẩy Selected = null và kéo SelectedSyncRow ở màn Đồng bộ mất theo.
        var prev = _applyingRows;
        _applyingRows = true;
        try { SyncCollection(FilteredExportAccounts, ordered.ToList()); }
        finally { _applyingRows = prev; }
    }

    private bool MatchesAccountSearch(AccountForm a, string q)
    {
        if (q.Length == 0) return true;
        if (a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.Label.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.PmShopLogin.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.ShopeeLogin.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.ShopeeShopId.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.Id.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (HubShopNameOf(a) is { } hubName && hubName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void LoadPmAccountForm(PmAccountRecord r)
    {
        PmEditEmail = r.Email;
        PmEditPassword = r.Password;
        PmEditVerifyEmail = r.VerifyEmail;
        PmEditVerifyEmailPassword = r.VerifyEmailPassword;
        PmEditLoginType = r.LoginType;
        PmEditNote = r.Note ?? "";
        PmShowPassword = false;
        PmShowVerifyEmailPassword = false;
        PmPinnedShopText = r.PinnedShopText ?? "";
        PmCanForgetPinnedShop = r.CanForgetPinnedShop;
    }

    private void ClearPmAccountForm()
    {
        PmEditEmail = "";
        PmEditPassword = "";
        PmEditVerifyEmail = "";
        PmEditVerifyEmailPassword = "";
        PmEditLoginType = PmLoginType.Subaccount;
        PmEditNote = "";
        PmShowPassword = false;
        PmShowVerifyEmailPassword = false;
        PmPinnedShopText = "";
        PmCanForgetPinnedShop = false;
    }

    private void ReloadSelectedPmAccountShops()
    {
        SelectedPmAccountShops.Clear();
        if (SelectedPmAccount is not { } acc) return;
        var shops = _pmAccounts.ListShops(acc.Id);
        var idx = 1;
        foreach (var sh in shops)
        {
            var linked = FindMatchingForm(acc.Id, sh);
            SelectedPmAccountShops.Add(new PmAccountShopRow(idx++, sh, linked));
        }
    }

    private AccountForm? FindMatchingForm(long pmAccountId, PmAccountShopRecord sh)
    {
        var login = sh.ShopLogin.Trim();
        var name = sh.DisplayName.Trim();
        long? parsedId = long.TryParse(sh.ResolvedShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

        return Accounts.FirstOrDefault(a => a.PmAccountId == pmAccountId && string.Equals(a.PmShopLogin.Trim(), login, StringComparison.OrdinalIgnoreCase))
            ?? (parsedId is { } sid ? Accounts.FirstOrDefault(a => LinkedShopId(a) == sid) : null)
            ?? Accounts.FirstOrDefault(a => a.PmAccountId == pmAccountId
                && (string.Equals(a.Label.Trim(), login, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.Label.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            ?? Accounts.FirstOrDefault(a => a.PmAccountId is null
                && (string.Equals(a.Label.Trim(), login, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.Label.Trim(), name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.ShopeeLogin.Trim(), login, StringComparison.OrdinalIgnoreCase)));
    }

    // ─────────────────── Đồng bộ shop của PM Account → seller-accounts.json ───────────────────

    private void SyncAllPmShopsIntoSellerAccounts(bool logAdded)
    {
        if (LoadFailed || _allPmAccounts.Count == 0) return;
        var all = _pmAccounts.ListAllShops();
        foreach (var g in all.GroupBy(s => s.AccountId))
            SyncShopsFromPmAccount(g.Key, g.ToList(), logAdded);
    }

    internal void SyncShopsFromPmAccount(long accountId, IReadOnlyList<PmAccountShopRecord> shops, bool logAdded)
    {
        if (LoadFailed || shops.Count == 0) return;
        // Shop quay lại trong list shop ⇒ huỷ lệnh xoá kho SP đang chờ trên Hub (nếu có).
        var returningSids = shops.Select(s => TryParseShopId(s.ResolvedShopId)).OfType<long>().ToList();
        if (returningSids.Count > 0) _uiState.RemovePendingDeleteSellerShopIds(returningSids);
        try
        {
            var accountName = _pmAccountNames.TryGetValue(accountId, out var n)
                ? n
                : _pmAccounts.GetAccount(accountId)?.Email ?? $"#{accountId}";

            var onForm = Accounts.Select(f => new SellerAccount
            {
                Id = f.Id,
                Label = f.Label,
                ShopeeLogin = f.ShopeeLogin,
                ShopeeShopId = LinkedShopId(f),
                PmAccountId = f.PmAccountId,
                PmShopLogin = string.IsNullOrWhiteSpace(f.PmShopLogin) ? null : f.PmShopLogin.Trim(),
            }).ToList();

            var patch = _store.SyncPmAccountShops(onDisk =>
            {
                var combined = new List<SellerAccount>(onForm);
                var formIds = onForm.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                combined.AddRange(onDisk.Accounts.Where(x => !formIds.Contains(x.Id)));

                var usedIds = new List<string>(onDisk.Accounts.Select(x => x.Id));
                usedIds.AddRange(onDisk.RetiredIds);
                usedIds.AddRange(onForm.Select(x => x.Id));

                var links = new List<(string AccountId, long PmAccountId, string? PmShopLogin, long? ShopeeShopId)>();
                var newShops = new List<SellerAccount>();

                foreach (var sh in shops)
                {
                    var login = (sh.ShopLogin ?? "").Trim();
                    if (login.Length == 0) continue;
                    var display = sh.DisplayName;
                    long? parsedId = long.TryParse(sh.ResolvedShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var sid) && sid > 0 ? sid : null;
                    // Nếu shop chưa có shop_id từ picker nhưng trên Hub đã có ĐÚNG 1 shop trùng tên/login thì tự nhận shop_id luôn.
                    if (parsedId is null && HubShops.Count > 0)
                    {
                        var hubHits = HubShops.Where(h =>
                            string.Equals(h.Name.Trim(), login, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(h.Name.Trim(), display.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                        if (hubHits.Count == 1) parsedId = hubHits[0].ShopId;
                    }

                    var hit = FindSellerAccountMatch(combined, accountId, login, display, parsedId);
                    if (hit is not null)
                    {
                        var needPm = hit.PmAccountId != accountId
                            || !string.Equals(hit.PmShopLogin?.Trim(), login, StringComparison.Ordinal);
                        var needShopId = hit.ShopeeShopId is null && parsedId is > 0;
                        if (needPm || needShopId)
                        {
                            links.Add((hit.Id, accountId, login, parsedId));
                            hit.PmAccountId = accountId;
                            hit.PmShopLogin = login;
                            if (hit.ShopeeShopId is null && parsedId is > 0) hit.ShopeeShopId = parsedId;
                        }
                    }
                    else
                    {
                        var newId = NewAccountId(usedIds);
                        usedIds.Add(newId);
                        var created = new SellerAccount
                        {
                            Id = newId,
                            Label = login,
                            Enabled = true,
                            ImageKey = SellerAccount.NewImageKey(),
                            PmAccountId = accountId,
                            PmShopLogin = login,
                            ShopeeShopId = parsedId,
                        };
                        newShops.Add(created);
                        combined.Add(created);
                    }
                }
                return (links, newShops);
            });

            if (patch.Linked.Count == 0 && patch.Added.Count == 0) return;

            BeginRowsBatch();
            _silentEdits++;
            try
            {
                foreach (var (id, pmAccId, pmLogin, shopeeId) in patch.Linked)
                {
                    if (_loaded.Accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) is { } orig)
                    {
                        orig.PmAccountId = pmAccId;
                        orig.PmShopLogin = pmLogin;
                        if (orig.ShopeeShopId is null && shopeeId is > 0) orig.ShopeeShopId = shopeeId;
                    }
                    if (Accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) is { } f)
                    {
                        f.PmAccountId = pmAccId;
                        f.PmAccountName = accountName;
                        if (!string.IsNullOrWhiteSpace(pmLogin)) f.PmShopLogin = pmLogin!;
                        if (string.IsNullOrWhiteSpace(f.ShopeeShopId) && shopeeId is > 0)
                            f.ShopeeShopId = shopeeId.Value.ToString(CultureInfo.InvariantCulture);
                    }
                }
                foreach (var a in patch.Added)
                {
                    _loaded.Accounts.Add(a);
                    var f = SellerFormMapper.ToForm(a);
                    f.PmAccountName = accountName;
                    AddForm(f);
                    if (logAdded) Log($"Tài khoản \"{accountName}\": thêm shop \"{a.Label}\" ({a.Id}).");
                }
            }
            finally
            {
                _silentEdits--;
                EndRowsBatch();
            }
            RefreshPmAccountFilterOptions();
            RebuildExportAccounts();
            Revalidate();
        }
        catch (Exception ex) { Log($"Không đồng bộ được shop của tài khoản Product Man: {ex.Message}"); }
    }

    private static long? TryParseShopId(string? raw)
        => !string.IsNullOrWhiteSpace(raw)
           && long.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var sid)
           && sid > 0
            ? sid
            : null;

    private static bool ShopMatchesPmShop(string? pmShopLogin, long? shopeeShopId, string? label, string? shopeeLogin, PmAccountShopRecord sh)
    {
        var shLogin = (sh.ShopLogin ?? "").Trim();
        var shDisplay = (sh.DisplayName ?? "").Trim();
        var shId = TryParseShopId(sh.ResolvedShopId);
        if (shopeeShopId is > 0 && shId is > 0 && shopeeShopId == shId) return true;
        var pmLogin = (pmShopLogin ?? "").Trim();
        if (pmLogin.Length > 0 && shLogin.Length > 0 && string.Equals(pmLogin, shLogin, StringComparison.OrdinalIgnoreCase)) return true;
        var lbl = (label ?? "").Trim();
        if (lbl.Length > 0 && ((shLogin.Length > 0 && string.Equals(lbl, shLogin, StringComparison.OrdinalIgnoreCase))
            || (shDisplay.Length > 0 && string.Equals(lbl, shDisplay, StringComparison.OrdinalIgnoreCase)))) return true;
        var spLogin = (shopeeLogin ?? "").Trim();
        if (spLogin.Length > 0 && ((shLogin.Length > 0 && string.Equals(spLogin, shLogin, StringComparison.OrdinalIgnoreCase))
            || (shDisplay.Length > 0 && string.Equals(spLogin, shDisplay, StringComparison.OrdinalIgnoreCase)))) return true;
        return false;
    }

    private bool IsShopIdStillInUse(long sid)
        => Accounts.Any(a => LinkedShopId(a) == sid)
           || _loaded.Accounts.Any(a => a.ShopeeShopId == sid)
           || _pmAccounts.ListAllShops().Any(s => TryParseShopId(s.ResolvedShopId) == sid);

    private void OnPmAccountShopListSyncedFromStore(
        long accountId,
        IReadOnlyList<PmAccountShopRecord> currentShops,
        IReadOnlyList<PmRemovedShopInfo> removedShops) => _ui(() =>
    {
        if (LoadFailed || currentShops.Count == 0) return;
        try
        {
            var returningSids = currentShops.Select(s => TryParseShopId(s.ResolvedShopId)).OfType<long>().ToList();
            if (returningSids.Count > 0) _uiState.RemovePendingDeleteSellerShopIds(returningSids);

            var accountName = _pmAccountNames.TryGetValue(accountId, out var n)
                ? n
                : _pmAccounts.GetAccount(accountId)?.Email ?? $"#{accountId}";
            var otherPmShops = _pmAccounts.ListAllShops().Where(s => s.AccountId != accountId).ToList();

            var candidates = new Dictionary<string, (string Id, string Label, string? ShopeeLogin, long? ShopeeShopId, string? PmShopLogin, AccountForm? Form)>(StringComparer.OrdinalIgnoreCase);
            foreach (var orig in _loaded.Accounts.Where(a => a.PmAccountId == accountId && !string.IsNullOrWhiteSpace(a.Id)))
            {
                candidates[orig.Id] = (orig.Id, orig.Label ?? "", orig.ShopeeLogin, orig.ShopeeShopId, orig.PmShopLogin, null);
            }
            foreach (var f in Accounts.Where(a => a.PmAccountId == accountId && !string.IsNullOrWhiteSpace(a.Id)))
            {
                candidates[f.Id] = (f.Id, f.Label, f.ShopeeLogin, LinkedShopId(f) ?? candidates.GetValueOrDefault(f.Id).ShopeeShopId,
                    string.IsNullOrWhiteSpace(f.PmShopLogin) ? null : f.PmShopLogin.Trim(), f);
            }

            var transferLinks = new List<(string AccountId, long PmAccountId, string? PmShopLogin, long? ShopeeShopId)>();
            var toRemoveIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var c in candidates.Values)
            {
                if (currentShops.Any(sh => ShopMatchesPmShop(c.PmShopLogin, c.ShopeeShopId, c.Label, c.ShopeeLogin, sh)))
                {
                    continue;
                }

                var movedTo = otherPmShops.FirstOrDefault(sh => ShopMatchesPmShop(c.PmShopLogin, c.ShopeeShopId, c.Label, c.ShopeeLogin, sh));
                if (movedTo is not null)
                {
                    transferLinks.Add((c.Id, movedTo.AccountId, movedTo.ShopLogin, TryParseShopId(movedTo.ResolvedShopId)));
                    continue;
                }

                if (c.Form is { } form && (FormCoSuaChuaLuu(form) || (ReferenceEquals(form, Selected) && IsDirty)))
                {
                    Log($"Tài khoản \"{accountName}\": tạm giữ shop \"{form.DisplayName}\" vì đang có sửa chưa lưu.");
                    continue;
                }

                toRemoveIds.Add(c.Id);
            }

            if (transferLinks.Count > 0)
            {
                var patch = _store.SyncPmAccountShops(_ => (transferLinks, Array.Empty<SellerAccount>()));
                if (patch.Linked.Count > 0)
                {
                    BeginRowsBatch();
                    _silentEdits++;
                    try
                    {
                        foreach (var (id, newAccId, newLogin, newSid) in patch.Linked)
                        {
                            var newAccName = _pmAccountNames.TryGetValue(newAccId, out var nm)
                                ? nm
                                : _pmAccounts.GetAccount(newAccId)?.Email ?? $"#{newAccId}";
                            if (_loaded.Accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) is { } orig)
                            {
                                orig.PmAccountId = newAccId;
                                orig.PmShopLogin = newLogin;
                                if (orig.ShopeeShopId is null && newSid is > 0) orig.ShopeeShopId = newSid;
                            }
                            if (Accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) is { } f)
                            {
                                f.PmAccountId = newAccId;
                                f.PmAccountName = newAccName;
                                if (!string.IsNullOrWhiteSpace(newLogin)) f.PmShopLogin = newLogin!;
                                if (string.IsNullOrWhiteSpace(f.ShopeeShopId) && newSid is > 0)
                                    f.ShopeeShopId = newSid.Value.ToString(CultureInfo.InvariantCulture);
                                Log($"Tài khoản \"{accountName}\": shop \"{f.DisplayName}\" chuyển sang tài khoản \"{newAccName}\" — không xoá.");
                            }
                        }
                    }
                    finally
                    {
                        _silentEdits--;
                        EndRowsBatch();
                    }
                }
            }

            var candidateSids = new HashSet<long>();
            foreach (var rem in removedShops)
            {
                if (rem.ShopeeShopId is { } rsid && rsid > 0) candidateSids.Add(rsid);
            }

            var removedAny = false;
            if (toRemoveIds.Count > 0)
            {
                var removedFromDisk = _store.RemoveAccounts(onDisk =>
                    onDisk.Accounts.Where(a => toRemoveIds.Contains(a.Id)).Select(a => a.Id).ToList());
                if (removedFromDisk.Count > 0)
                {
                    removedAny = true;
                    BeginRowsBatch();
                    _silentEdits++;
                    _removingAccount = true;
                    try
                    {
                        foreach (var gone in removedFromDisk)
                        {
                            if (gone.ShopeeShopId is { } gsid && gsid > 0) candidateSids.Add(gsid);
                            var f = Accounts.FirstOrDefault(x => string.Equals(x.Id, gone.Id, StringComparison.OrdinalIgnoreCase));
                            if (LinkedShopId(f) is { } fsid && fsid > 0) candidateSids.Add(fsid);

                            _loaded.Accounts.RemoveAll(a => string.Equals(a.Id, gone.Id, StringComparison.OrdinalIgnoreCase));
                            if (!_loaded.RetiredIds.Contains(gone.Id, StringComparer.OrdinalIgnoreCase)) _loaded.RetiredIds.Add(gone.Id);
                            if (f is not null)
                            {
                                var i = Accounts.IndexOf(f);
                                f.Edited -= OnEdited;
                                f.PropertyChanged -= OnAccountPropertyChanged;
                                Accounts.Remove(f);
                                if (ReferenceEquals(Selected, f)) Selected = Accounts.Count == 0 ? null : Accounts[Math.Min(i, Accounts.Count - 1)];
                            }
                            var display = !string.IsNullOrWhiteSpace(gone.Label) ? gone.Label : gone.Id;
                            Log($"Tài khoản \"{accountName}\": tự xoá shop \"{display}\" — không còn trong list shop.");
                        }
                    }
                    finally
                    {
                        _removingAccount = false;
                        _silentEdits--;
                        EndRowsBatch();
                    }
                }
            }

            if (removedAny || transferLinks.Count > 0)
            {
                RefreshPmAccountFilterOptions();
                RebuildExportAccounts();
                RefreshBulkSelectionSummary();
                ReloadSelectedPmAccountShops();
                YeuCauLamMoiUploadNhieuShop();
                YeuCauLamMoiGanVideo();
                Revalidate();
            }

            var currentSidSet = currentShops.Select(s => TryParseShopId(s.ResolvedShopId)).OfType<long>().ToHashSet();
            var sidsToDelete = candidateSids
                .Where(sid => sid > 0 && !currentSidSet.Contains(sid) && !IsShopIdStillInUse(sid))
                .ToList();
            if (sidsToDelete.Count > 0)
            {
                _uiState.AddPendingDeleteSellerShopIds(sidsToDelete);
                _ = FlushPendingHubShopDeletesAsync();
            }
        }
        catch (Exception ex) { Log($"Không tự dọn được shop mất khỏi tài khoản Product Man: {ex.Message}"); }
    });

    private Task<T> RunOnUiAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui(() =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    /// <summary>Xả hàng đợi <c>pendingDeleteSellerShopIds</c>: xoá kho SP trên Hub cho các shop không còn được dùng.
    /// Dùng <see cref="SemaphoreSlim"/> để caller chờ lượt flush trước hoàn tất và lặp drain nếu có ID mới vào giữa chừng;
    /// chờ kết quả qua <see cref="RunOnUiAsync{T}"/> (tương thích <c>Dispatcher.BeginInvoke</c> bất đồng bộ) để không bao giờ
    /// đọc trạng thái cũ trước khi lambda UI chạy.</summary>
    internal async Task<HashSet<long>> FlushPendingHubShopDeletesAsync()
    {
        var deleted = new HashSet<long>();
        await _flushHubDeletesGate.WaitAsync();
        try
        {
            var attemptedFailed = new HashSet<long>();
            while (true)
            {
                var pending = _uiState.LoadPendingDeleteSellerShopIds();
                if (pending.Count == 0) break;

                var inUse = await RunOnUiAsync(() => pending.Where(IsShopIdStillInUse).ToHashSet());
                if (inUse.Count > 0)
                {
                    _uiState.RemovePendingDeleteSellerShopIds(inUse);
                }

                var targets = pending.Where(sid => !inUse.Contains(sid) && !attemptedFailed.Contains(sid)).ToList();
                if (targets.Count == 0) break;

                foreach (var sid in targets)
                {
                    try
                    {
                        var ok = await _shopee.DeleteSellerShopAsync(sid);
                        if (ok)
                        {
                            var returnedWhileInFlight = await RunOnUiAsync(() => IsShopIdStillInUse(sid));
                            _uiState.RemovePendingDeleteSellerShopIds([sid]);
                            if (returnedWhileInFlight)
                            {
                                _ui(() => Log($"Shop_id {sid} vừa quay lại trong lúc xoá trên Hub — giữ lại trong danh sách."));
                            }
                            else
                            {
                                deleted.Add(sid);
                                _ui(() => Log($"Đã xoá kho SP của shop_id {sid} trên Hub."));
                            }
                        }
                        else
                        {
                            attemptedFailed.Add(sid);
                            _ui(() => Log($"Chưa xoá được kho SP của shop_id {sid} trên Hub (Hub cũ chưa hỗ trợ hoặc từ chối) — sẽ thử lại sau."));
                        }
                    }
                    catch (Exception ex)
                    {
                        attemptedFailed.Add(sid);
                        _ui(() => Log($"Chưa xoá được kho SP của shop_id {sid} trên Hub ({ex.Message}) — sẽ thử lại sau."));
                    }
                }
            }

            if (deleted.Count > 0)
            {
                var candidates = deleted;
                deleted = await RunOnUiAsync(() =>
                {
                    var finalDeleted = candidates.Where(sid => !IsShopIdStillInUse(sid)).ToHashSet();
                    if (finalDeleted.Count > 0)
                    {
                        BeginRowsBatch();
                        try
                        {
                            for (var i = HubShops.Count - 1; i >= 0; i--)
                            {
                                if (finalDeleted.Contains(HubShops[i].ShopId)) HubShops.RemoveAt(i);
                            }
                        }
                        finally { EndRowsBatch(); }
                    }
                    return finalDeleted;
                });
            }
        }
        finally { _flushHubDeletesGate.Release(); }
        return deleted;
    }

    private static SellerAccount? FindSellerAccountMatch(
        IReadOnlyList<SellerAccount> list, long pmAccountId, string login, string display, long? parsedShopId)
    {
        return list.FirstOrDefault(a => a.PmAccountId == pmAccountId
                && string.Equals(a.PmShopLogin?.Trim(), login, StringComparison.OrdinalIgnoreCase))
            ?? (parsedShopId is { } sid ? list.FirstOrDefault(a => a.ShopeeShopId == sid) : null)
            ?? list.FirstOrDefault(a => a.PmAccountId == pmAccountId
                && (string.Equals(a.Label?.Trim(), login, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.Label?.Trim(), display, StringComparison.OrdinalIgnoreCase)))
            ?? list.FirstOrDefault(a => a.PmAccountId is null
                && (string.Equals(a.Label?.Trim(), login, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.Label?.Trim(), display, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.ShopeeLogin?.Trim(), login, StringComparison.OrdinalIgnoreCase)));
    }

    // ─────────────────── Commands của tab Tài khoản ───────────────────

    [RelayCommand]
    private void AddPmAccount()
    {
        SelectedPmAccount = null;
        IsPmAccountNew = true;
        PmAccountDetailTabIndex = 0;
        ClearPmAccountForm();
        SelectedPmAccountShops.Clear();
        PmAccountError = "";
        PmAccountStatus = "Nhập thông tin tài khoản mới rồi bấm Lưu tài khoản.";
    }

    [RelayCommand]
    private void SavePmAccount()
    {
        PmAccountError = "";
        PmAccountStatus = "";
        var id = IsPmAccountNew ? 0 : (SelectedPmAccount?.Id ?? 0);
        var rec = new PmAccountRecord(
            id,
            PmEditEmail,
            PmEditPassword,
            PmEditVerifyEmail,
            PmEditVerifyEmailPassword,
            PmEditLoginType,
            PmEditNote);
        var res = _pmAccounts.SaveAccount(rec);
        if (!res.Ok || res.Account is null)
        {
            PmAccountError = res.Error ?? "Không lưu được tài khoản.";
            return;
        }
        IsPmAccountNew = false;
        ReloadPmAccounts(res.Account.Id);
        PmAccountStatus = $"Đã lưu tài khoản \"{res.Account.Email}\".";
        Log($"Product Man: đã lưu tài khoản \"{res.Account.Email}\" ({(res.Account.LoginType == PmLoginType.VaoThang ? "Vào thẳng" : "Subaccount")}).");
    }

    [RelayCommand]
    private void CancelPmAccount()
    {
        PmAccountError = "";
        PmAccountStatus = "";
        if (IsPmAccountNew)
        {
            IsPmAccountNew = false;
            SelectedPmAccount = FilteredPmAccounts.FirstOrDefault();
            if (SelectedPmAccount is null) ClearPmAccountForm();
        }
        else if (SelectedPmAccount is { } acc)
        {
            LoadPmAccountForm(acc.Record);
        }
    }

    private bool CanDeletePmAccount() => SelectedPmAccount is not null;

    [RelayCommand(CanExecute = nameof(CanDeletePmAccount))]
    private void DeletePmAccount()
    {
        if (SelectedPmAccount is not { } acc) return;
        if (!_confirm($"Xoá tài khoản \"{acc.Email}\" khỏi Product Man?\n\nHồ sơ Brave riêng của tài khoản này trong Product Man cũng sẽ bị dọn. " +
                      "Các shop đã có trong danh sách Xuất Excel vẫn được giữ lại (chuyển về nhóm \"Chưa gán tài khoản\")."))
            return;
        var err = _pmAccounts.DeleteAccount(acc.Id);
        if (err is not null)
        {
            PmAccountError = err;
            return;
        }
        // Gỡ PmAccountId trên các AccountForm đang trỏ vào tài khoản vừa xoá (giữ nguyên shop & cấu hình Excel).
        var deletedId = acc.Id;
        foreach (var f in Accounts.Where(a => a.PmAccountId == deletedId))
        {
            f.PmAccountId = null;
            f.PmAccountName = "";
            f.PmShopLogin = "";
        }
        ReloadPmAccounts(null);
        PmAccountStatus = $"Đã xoá tài khoản \"{acc.Email}\".";
        Log($"Product Man: đã xoá tài khoản \"{acc.Email}\".");
    }

    private bool CanForgetPmPinnedShop() => SelectedPmAccount is not null && PmCanForgetPinnedShop;

    [RelayCommand(CanExecute = nameof(CanForgetPmPinnedShop))]
    private void ForgetPmPinnedShop()
    {
        if (SelectedPmAccount is not { } acc) return;
        if (!_confirm($"Quên shop đã ghim của tài khoản \"{acc.Email}\"?\n\nLần mở kế tiếp sẽ coi như lần đầu và ghim lại shop đang đăng nhập."))
            return;
        var err = _pmAccounts.ForgetPinnedShop(acc.Id);
        if (err is not null) { PmAccountError = err; return; }
        ReloadPmAccounts(acc.Id);
        PmAccountStatus = $"Đã quên shop đã lưu của \"{acc.Email}\".";
    }

    [RelayCommand]
    private void TogglePmShowPassword() => PmShowPassword = !PmShowPassword;

    [RelayCommand]
    private void TogglePmShowVerifyEmailPassword() => PmShowVerifyEmailPassword = !PmShowVerifyEmailPassword;

    private bool CanAddPmManualShop() => SelectedPmAccount is not null && !IsPmAccountNew;

    [RelayCommand(CanExecute = nameof(CanAddPmManualShop))]
    private void AddPmManualShop()
    {
        if (SelectedPmAccount is not { } acc) return;
        PmAccountError = "";
        var err = _pmAccounts.AddManualShop(acc.Id, PmNewShopLogin, PmNewShopName, PmNewShopId);
        if (err is not null)
        {
            PmAccountError = err;
            return;
        }
        var addedLogin = PmNewShopLogin.Trim();
        PmNewShopLogin = "";
        PmNewShopName = "";
        PmNewShopId = "";
        // Event AccountShopsUpdated đã đồng bộ + nạp lại; gọi lại đề phòng store giả không bắn event.
        SyncShopsFromPmAccount(acc.Id, _pmAccounts.ListShops(acc.Id), logAdded: true);
        ReloadPmAccounts(acc.Id);
        ReloadSelectedPmAccountShops();
        PmAccountStatus = $"Đã thêm shop \"{addedLogin}\" vào tài khoản \"{acc.Email}\".";
    }

    private bool CanRemovePmAccountShop() => SelectedPmAccount is not null && SelectedPmAccountShop is not null;

    [RelayCommand(CanExecute = nameof(CanRemovePmAccountShop))]
    private void RemovePmAccountShop()
    {
        if (SelectedPmAccount is not { } acc || SelectedPmAccountShop is not { } row) return;
        if (!_confirm($"Gỡ shop \"{row.ShopName}\" ({row.ShopLogin}) khỏi tài khoản \"{acc.Email}\"?\n\nShop trong danh sách Xuất Excel (nếu có) vẫn được giữ nguyên."))
            return;
        _pmAccounts.RemoveShop(acc.Id, row.ShopLogin);
        if (row.LinkedForm is { } f && f.PmAccountId == acc.Id)
        {
            f.PmAccountId = null;
            f.PmAccountName = "";
            f.PmShopLogin = "";
        }
        ReloadPmAccounts(acc.Id);
        ReloadSelectedPmAccountShops();
        PmAccountStatus = $"Đã gỡ shop \"{row.ShopLogin}\" khỏi \"{acc.Email}\".";
    }

    private bool CanOpenPmAccountListShop() => SelectedPmAccount is not null && !IsPmAccountNew && _moShop is IAutoProductMan;

    [RelayCommand(CanExecute = nameof(CanOpenPmAccountListShop))]
    private async Task OpenPmAccountListShopAsync()
    {
        if (SelectedPmAccount is not { } acc || _moShop is not IAutoProductMan auto) return;
        PmAccountError = "";
        PmAccountStatus = $"Đang mở list shop của \"{acc.Email}\"…";
        try
        {
            var r = await auto.OpenListShopAsync(acc.Id);
            PmAccountStatus = r.Message;
            if (!r.Started) PmAccountError = r.Message;
        }
        catch (Exception ex)
        {
            PmAccountError = "Lỗi mở list shop: " + ex.Message;
        }
    }

    private bool CanGoToShopFromPmAccount() => SelectedPmAccountShop?.LinkedForm is not null;

    [RelayCommand(CanExecute = nameof(CanGoToShopFromPmAccount))]
    private void GoToShopSync()
    {
        if (SelectedPmAccountShop?.LinkedForm is not { } f) return;
        SelectedSyncAccountFilter = PmAccountFilterOptions.FirstOrDefault(x => x.AccountId is null && !x.UnassignedOnly);
        Selected = f;
        if (_appRows.TryGetValue(f, out var row)) SelectedSyncRow = row;
        Screen = AppScreen.ShopeeSync;
    }

    [RelayCommand(CanExecute = nameof(CanGoToShopFromPmAccount))]
    private void GoToShopExport()
    {
        if (SelectedPmAccountShop?.LinkedForm is not { } f) return;
        SelectedExportAccountFilter = PmAccountFilterOptions.FirstOrDefault(x => x.AccountId is null && !x.UnassignedOnly);
        Selected = f;
        Screen = AppScreen.Config;
    }

    [RelayCommand(CanExecute = nameof(CanImportFromCheckDon))]
    private void ImportAccountsFromCheckDon()
    {
        PmAccountError = "";
        var preview = _pmAccounts.PreviewImportFromCheckDon();
        if (preview.Count == 0)
        {
            PmAccountStatus = "Không có tài khoản nào bên Check Đơn để nhập.";
            return;
        }
        var newCount = preview.Count(x => !x.AlreadyInProductMan);
        var existCount = preview.Count - newCount;
        var totalShops = preview.Sum(x => x.ShopCount);
        var prompt = $"Tìm thấy {preview.Count} tài khoản ({totalShops} shop) bên Check Đơn:\n" +
                     $"• {newCount} tài khoản mới sẽ được sao chép sang Product Man\n" +
                     $"• {existCount} tài khoản đã có trong Product Man (chỉ bổ sung shop còn thiếu, không ghi đè mật khẩu)\n\n" +
                     "Dữ liệu sau khi nhập là BẢN RIÊNG của Product Man, không đồng bộ ngược sang Check Đơn. Tiếp tục?";
        if (!_confirm(prompt)) return;

        var res = _pmAccounts.ImportFromCheckDon();
        foreach (var g in res.ImportedShops.GroupBy(s => s.AccountId))
            SyncShopsFromPmAccount(g.Key, g.ToList(), logAdded: true);
        ReloadPmAccounts(SelectedPmAccount?.Id);
        PmAccountStatus = res.Message;
        Log("Nhập từ Check Đơn: " + res.Message);
    }

    /// <summary>Bí mật của các tài khoản Product Man (để che khỏi log và crash report).</summary>
    private IEnumerable<string?> PmAccountSecrets()
    {
        yield return PmEditPassword;
        yield return PmEditVerifyEmailPassword;
        foreach (var a in _allPmAccounts)
        {
            yield return a.Record.Password;
            yield return a.Record.VerifyEmailPassword;
        }
    }
}
