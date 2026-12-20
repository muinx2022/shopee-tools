using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Upload.Forms;

namespace Shopee.Upload;

/// <summary>
/// Một dòng của danh sách GỘP ở màn "Đồng bộ Shopee" (plan 2026-12-01 W1). Nhóm 1 (<see cref="IsApp"/>): shop trong danh sách của app
/// (<see cref="Account"/>, kể cả shop tắt), <see cref="Hub"/> là shop Hub nó gắn (null = chưa gắn / chưa đồng bộ). Nhóm 2 (<see cref="IsHubOnly"/>):
/// shop Hub không shop nào trong danh sách gắn. Dòng bền theo shop (không dựng lại mỗi lần làm mới) để giữ lựa chọn.
/// </summary>
public sealed class ShopListRow : ObservableObject
{
    public const string GroupAppName = "Shop trong danh sách";
    public const string GroupUnassignedName = "Chưa gán tài khoản";
    public const string GroupHubOnlyName = "Đã đồng bộ, chưa thêm vào danh sách";

    private bool _hasPmAccounts;

    internal ShopListRow(AccountForm? account, HubShopRow? hub, bool hasPmAccounts = false)
    {
        Account = account;
        Hub = hub;
        _hasPmAccounts = hasPmAccounts;
        if (account is not null)
        {
            account.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(AccountForm.Label) or nameof(AccountForm.DisplayName) or nameof(AccountForm.Enabled) or nameof(AccountForm.ShopeeShopId) or nameof(AccountForm.GoiYXoa) or nameof(AccountForm.PmAccountId) or nameof(AccountForm.PmAccountName))
                    OnPropertyChanged(string.Empty);
            };
        }
    }

    internal void SetHasPmAccounts(bool value)
    {
        if (_hasPmAccounts == value) return;
        _hasPmAccounts = value;
        OnPropertyChanged(nameof(GroupName));
    }

    /// <summary>Shop trong danh sách của app; null = dòng nhóm 2 (chỉ có trên Hub).</summary>
    public AccountForm? Account { get; }

    /// <summary>Shop Hub dòng này đại diện / đang gắn (có thể null với dòng nhóm 1).</summary>
    public HubShopRow? Hub { get; private set; }

    internal void SetHub(HubShopRow? hub)
    {
        if (ReferenceEquals(Hub, hub)) return;
        Hub = hub;
        OnPropertyChanged(string.Empty);
    }

    public bool IsApp => Account is not null;

    public bool IsHubOnly => Account is null;

    /// <summary>shop_id của dòng: nhóm 1 theo ô shop_id (null = chưa gắn / ô sai), nhóm 2 theo shop Hub.</summary>
    public long? ShopId => Account is not null ? MainViewModel.LinkedShopId(Account) : Hub?.ShopId;

    public string GroupName => !IsApp ? GroupHubOnlyName
        : Account!.PmAccountId is not null && !string.IsNullOrWhiteSpace(Account.PmAccountName) ? $"Tài khoản: {Account.PmAccountName.Trim()}"
        : _hasPmAccounts ? GroupUnassignedName : GroupAppName;

    public string Title => Account?.DisplayName ?? Hub?.Name ?? "(không tên)";

    /// <summary>Tên shop trên Shopee (từ Hub) khi khác tên đăng nhập/nhãn — giúp nhận ra ngay vd <c>h17qtbuuhc</c> là <c>Baby.Sneakers</c>.</summary>
    public string HubAliasText =>
        Account is not null && Hub is not null && !string.Equals(Title.Trim(), Hub.Name.Trim(), StringComparison.OrdinalIgnoreCase)
            ? $"({Hub.Name.Trim()})"
            : "";

    public string ShopIdText => ShopId?.ToString(CultureInfo.InvariantCulture) ?? "";

    /// <summary>Dòng trạng thái đồng bộ: shop thuộc tài khoản PM chưa có shop_id → "chưa đồng bộ SP"; shop chưa gán acc &amp; chưa có shop_id → "chưa gắn shop Shopee"; còn lại theo Hub.</summary>
    public string SyncText => Account is not null && ShopId is null
        ? (Account.PmAccountId is > 0 ? "chưa đồng bộ SP" : "chưa gắn shop Shopee")
        : Hub is null ? "chưa đồng bộ"
        : Hub.LastSyncText;

    public string StaleText => Hub?.StaleText ?? "";

    /// <summary>Ghi chú thêm: nhóm 2 ghi rõ chưa có trong danh sách; shop tắt ghi "đang tắt".</summary>
    public string NoteText => IsHubOnly ? "chưa thêm vào danh sách"
        : Account is { GoiYXoa.Length: > 0 } g ? g.GoiYXoa
        : Account is { Enabled: false } ? "đang tắt" : "";

    /// <summary>Shop bị tắt hiện mờ.</summary>
    public bool IsDimmed => Account is { Enabled: false };
}

/// <summary>
/// Plan 2026-12-01 W1 + W3: danh sách gộp ở màn "Đồng bộ Shopee" và chọn dòng.
/// <para>BẤT BIẾN AN TOÀN (yêu cầu xoá SP trên Shopee xuất phát từ <see cref="SelectedHubShop"/>): (I1) dòng nhóm 1 đang chọn ⇒ <see cref="Selected"/> là
/// shop đó; (I2) <see cref="SelectedHubShop"/> luôn là shop Hub của dòng đang chọn (null khi chưa chọn / dòng chưa gắn / chưa đồng bộ). Mọi đường đổi
/// dòng (user chọn, đổi <c>Selected</c> ở tab Xuất Excel, sửa shop_id, xoá dòng, làm mới Hub, thêm từ nhóm 2) đều đi qua các hàm dưới đây để giữ hai điều
/// đó; shop Hub đổi thì <c>OnSelectedHubShopChanged</c> bỏ tick, huỷ mọi lượt đọc đang bay của shop cũ.</para>
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Danh sách gộp: nhóm 1 (theo thứ tự <see cref="Accounts"/>) rồi nhóm 2 (theo thứ tự <see cref="HubShops"/>).</summary>
    public ObservableCollection<ShopListRow> SyncRows { get; } = [];

    private readonly Dictionary<AccountForm, ShopListRow> _appRows = [];
    private Dictionary<long, ShopListRow> _hubRows = [];

    /// <summary>Đang tự đồng bộ ba thứ (dòng chọn, <see cref="Selected"/>, <see cref="SelectedHubShop"/>) — các hàm "theo" không chạy lại.</summary>
    private bool _applyingRows;

    private int _rowsBatch;

    /// <summary>Đang xoá một shop khỏi danh sách (<c>Delete</c>): <c>Selected</c> đổi lúc này (ListBox tab Xuất Excel tự bỏ chọn, rồi chọn shop kế) KHÔNG kéo dòng đồng bộ theo.</summary>
    private bool _removingAccount;

    private ShopListRow? _selectedSyncRow;

    /// <summary>Dòng đang chọn ở danh sách gộp.</summary>
    public ShopListRow? SelectedSyncRow
    {
        get => _selectedSyncRow;
        set
        {
            if (ReferenceEquals(_selectedSyncRow, value)) return;
            _selectedSyncRow = value;
            OnPropertyChanged();
            OnSelectedSyncRowChanged(value);
        }
    }

    private ShopListRow? _titleWatched;

    public bool IsAppRowSelected => SelectedSyncRow?.IsApp == true;

    public bool IsHubOnlyRowSelected => SelectedSyncRow?.IsHubOnly == true;

    public bool HasSelectedHubShop => SelectedHubShop is not null;

    /// <summary>Tên + shop_id của shop đang xem, cho tiêu đề chi tiết khi dòng chưa gắn shop Hub.</summary>
    public string SyncDetailTitle => SelectedSyncRow?.Title ?? "Chọn shop bên trái";

    // ─────────────── dựng danh sách ───────────────

    private void RebuildSyncRows()
    {
        if (_rowsBatch > 0) return;
        var hasPm = HasPmAccounts;
        var filter = SelectedSyncAccountFilter;
        var q = SyncShopSearchText.Trim();
        var showAllAccounts = filter is null || (filter.AccountId is null && !filter.UnassignedOnly);
        var desired = new List<ShopListRow>();
        var linked = new HashSet<long>();

        // Tập hợp mọi shop_id đã gắn trên TOÀN BỘ Accounts (kể cả shop đang bị ẩn bởi bộ lọc tài khoản) để không bị đẩy sang nhóm "chưa thêm".
        foreach (var a in Accounts)
        {
            if (LinkedShopId(a) is { } v) linked.Add(v);
        }

        var visibleAccounts = OrderAccountsForDisplay(
            Accounts.Where(a => (filter is null || filter.Matches(a)) && MatchesAccountSearch(a, q)));

        foreach (var a in visibleAccounts)
        {
            if (a.HasPmAccountsInApp != hasPm) a.HasPmAccountsInApp = hasPm;
            if (!_appRows.TryGetValue(a, out var row)) _appRows[a] = row = new ShopListRow(a, null, hasPm);
            else row.SetHasPmAccounts(hasPm);
            var id = LinkedShopId(a);
            row.SetHub(id is { } want ? HubShops.FirstOrDefault(h => h.ShopId == want) : null);
            desired.Add(row);
        }
        foreach (var gone in _appRows.Keys.Where(k => !Accounts.Contains(k)).ToList()) _appRows.Remove(gone);

        var hubRows = new Dictionary<long, ShopListRow>();
        if (showAllAccounts)
        {
            foreach (var h in HubShops)
            {
                if (linked.Contains(h.ShopId) || hubRows.ContainsKey(h.ShopId)) continue;
                if (q.Length > 0 && !h.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !h.ShopId.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (_hubRows.TryGetValue(h.ShopId, out var row)) row.SetHub(h);
                else row = new ShopListRow(null, h, hasPm);
                hubRows[h.ShopId] = row;
                desired.Add(row);
            }
        }
        _hubRows = hubRows;

        SyncCollection(SyncRows, desired, () => ReconcileSelection(desired));
        ReapplySelectionHub();
        if (SelectedHubShop is null) UpdateNoHubStatus();
        OnPropertyChanged(nameof(SyncDetailTitle));
        NotifyRowActions();                                  // shop_id đổi → nút "Mở shop" bật / tắt
    }

    /// <summary>Đưa <paramref name="target"/> về đúng <paramref name="desired"/> bằng Insert / Move / Remove. Hai pha: (1) đặt đủ các dòng cần có lên đầu — dòng thừa dồn xuống cuối, CHƯA gỡ;
    /// (2) gọi <paramref name="beforeRemove"/> (chuyển lựa chọn sang dòng thay thế) rồi mới gỡ dòng thừa — nên ListBox không bao giờ thấy dòng đang chọn bị gỡ và tự bỏ chọn.</summary>
    private static void SyncCollection<T>(ObservableCollection<T> target, IList<T> desired, Action? beforeRemove = null)
    {
        for (var i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            var at = target.IndexOf(desired[i]);
            if (at > i) target.Move(at, i);
            else target.Insert(i, desired[i]);
        }
        beforeRemove?.Invoke();
        while (target.Count > desired.Count) target.RemoveAt(target.Count - 1);
    }

    /// <summary>Dòng đang chọn sắp biến mất (không còn trong <paramref name="desired"/>): chuyển sang dòng thay thế. Nhóm 2 vừa được gắn → dòng nhóm 1 gắn đúng shop Hub đó (không mất chọn).
    /// Nhóm 1 bị xoá → dòng nhóm 2 vừa rơi của đúng shop Hub đó nếu có (KHÔNG nhảy sang shop kế). Không có thì bỏ chọn.</summary>
    private void ReconcileSelection(IList<ShopListRow> desired)
    {
        if (SelectedSyncRow is not { } r || desired.Contains(r)) return;
        ShopListRow? repl = null;
        if (r.IsHubOnly && r.Hub?.ShopId is { } hubShopId) repl = desired.FirstOrDefault(x => x.IsApp && x.ShopId == hubShopId);
        else if (r.IsApp && r.ShopId is { } oldShopId) repl = desired.FirstOrDefault(x => x.IsHubOnly && x.ShopId == oldShopId);
        SelectedSyncRow = repl;                              // đi qua OnSelectedSyncRowChanged → đồng bộ Selected + shop Hub
    }

    /// <summary>Tính lại shop Hub của dòng đang chọn (sửa shop_id, làm mới Hub…) và áp NGAY: shop đổi ⇒ <c>OnSelectedHubShopChanged</c> bỏ tick.</summary>
    private void ReapplySelectionHub()
    {
        var hub = HubOfRow(SelectedSyncRow);
        if (ReferenceEquals(hub, SelectedHubShop)) return;
        var before = _applyingRows;
        _applyingRows = true;
        try { SelectedHubShop = hub; }
        finally { _applyingRows = before; }
    }

    private HubShopRow? HubOfAccount(AccountForm a) =>
        LinkedShopId(a) is { } id ? HubShops.FirstOrDefault(s => s.ShopId == id) : null;

    /// <summary>Shop Hub THẬT (đang có trong <see cref="HubShops"/>) của một dòng.</summary>
    private HubShopRow? HubOfRow(ShopListRow? row) =>
        row is null ? null
        : row.Account is { } a ? HubOfAccount(a)
        : row.Hub is { } h ? HubShops.FirstOrDefault(s => s.ShopId == h.ShopId) : null;

    // ─────────────── chọn dòng ───────────────

    private void OnSelectedSyncRowChanged(ShopListRow? value)
    {
        if (_titleWatched is not null) _titleWatched.PropertyChanged -= OnSelectedRowPropertyChanged;
        _titleWatched = value;
        if (value is not null) value.PropertyChanged += OnSelectedRowPropertyChanged;
        OnPropertyChanged(nameof(IsAppRowSelected));
        OnPropertyChanged(nameof(IsHubOnlyRowSelected));
        OnPropertyChanged(nameof(SyncDetailTitle));
        SyncPickedShopPmAccount();
        NotifyRowActions();
        if (_applyingRows) return;
        _applyingRows = true;
        try
        {
            // Nhóm 1: Selected = shop đó. Nhóm 2: Selected KHÔNG đổi.
            if (value?.Account is { } acc && !ReferenceEquals(Selected, acc)) Selected = acc;
            var hub = HubOfRow(value);
            if (!ReferenceEquals(SelectedHubShop, hub)) SelectedHubShop = hub;
            else ResetDeleteSelection();                     // đổi sang dòng khác cùng shop Hub: chi tiết đã khác → bỏ tick cho chắc
        }
        finally { _applyingRows = false; }
        if (SelectedHubShop is null) UpdateNoHubStatus();
    }

    /// <summary>Sửa nhãn (hay shop_id, bật / tắt) của dòng đang chọn → tiêu đề chi tiết đổi theo.</summary>
    private void OnSelectedRowPropertyChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(SyncDetailTitle));

    /// <summary><c>Selected</c> đổi (tab Xuất Excel, thêm, xoá) → dòng tương ứng ở màn Đồng bộ đổi theo.</summary>
    private void FollowSelected(AccountForm? value)
    {
        if (_applyingRows || _removingAccount || !ShowExportFeatures) return;       // app còn phần trình duyệt không có màn Đồng bộ: không kéo thêm lượt đọc Hub nào theo `Selected`
        ShopListRow? row = null;
        if (value is not null) _appRows.TryGetValue(value, out row);
        if (!ReferenceEquals(row, SelectedSyncRow)) SelectedSyncRow = row;
    }

    /// <summary><see cref="SelectedHubShop"/> bị gán thẳng (không qua dòng): kéo dòng chọn theo cho khớp bất biến.</summary>
    private void AlignRowToHub(HubShopRow? hub)
    {
        ShopListRow? row;
        if (hub is null)
            row = HubOfRow(SelectedSyncRow) is null ? SelectedSyncRow : null;       // dòng chưa gắn giữ nguyên; dòng đang có shop Hub thì bỏ chọn
        else if (SelectedSyncRow is { } cur && HubOfRow(cur)?.ShopId == hub.ShopId)
            row = cur;
        else
            row = SyncRows.FirstOrDefault(r => r.IsApp && ReferenceEquals(r.Account, Selected) && HubOfRow(r)?.ShopId == hub.ShopId)
                  ?? SyncRows.FirstOrDefault(r => r.IsApp && HubOfRow(r)?.ShopId == hub.ShopId)
                  ?? SyncRows.FirstOrDefault(r => r.IsHubOnly && r.Hub?.ShopId == hub.ShopId);
        if (ReferenceEquals(row, SelectedSyncRow)) return;
        var before = _applyingRows;
        _applyingRows = true;
        try
        {
            SelectedSyncRow = row;
            if (row?.Account is { } a && !ReferenceEquals(Selected, a)) Selected = a;
        }
        finally { _applyingRows = before; }
    }

    /// <summary>Sửa shop_id của MỘT shop trong danh sách (user gõ, chọn trong ô, tự gắn theo tên, nhập…): dựng lại danh sách + áp shop Hub mới NGAY.</summary>
    private void OnAccountPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AccountForm.Label) or nameof(AccountForm.ShopeeLogin) or nameof(AccountForm.PmShopLogin))
        {
            if (sender is AccountForm changed) OnAccountIdentityChangedForBulkMatch(changed);
            else RefreshBulkSelectionSummary();
            if (ReferenceEquals(sender, Selected) || ReferenceEquals(sender, SelectedSyncRow?.Account))
            {
                OpenShopCommand.NotifyCanExecuteChanged();
                OpenExportShopCommand.NotifyCanExecuteChanged();
            }
        }
        else if (e.PropertyName is nameof(AccountForm.IsBulkSelected) or nameof(AccountForm.Enabled) or nameof(AccountForm.WorkbookPath))
        {
            RefreshBulkSelectionSummary();
        }
        else if (e.PropertyName == nameof(AccountForm.Sheet) && sender is AccountForm edited)
        {
            OnAccountSheetManuallyEdited(edited);
        }
        if (e.PropertyName is nameof(AccountForm.PmAccountId) or nameof(AccountForm.PmAccountName) && _rowsBatch == 0)
        {
            RebuildSyncRows();
            RebuildExportAccounts();
            SyncPickedShopPmAccount();
        }
        if (e.PropertyName != nameof(AccountForm.ShopeeShopId) || _rowsBatch > 0) return;
        UpdateLinkedText();
        RebuildSyncRows();
        if (sender is AccountForm linkedChanged) OnAccountIdentityChangedForBulkMatch(linkedChanged);
        else RefreshBulkSelectionSummary();
    }

    private void BeginRowsBatch() => _rowsBatch++;

    private void EndRowsBatch()
    {
        if (--_rowsBatch > 0) return;
        UpdateLinkedText();
        RebuildSyncRows();
        RebuildExportAccounts();
        RefreshBulkSelectionSummary();
    }

    /// <summary>Lưới SP trống kèm câu hướng dẫn khi dòng đang chọn chưa có shop Hub.</summary>
    private void UpdateNoHubStatus()
    {
        ShopeeProductsStatus = SelectedSyncRow switch
        {
            null => HubShops.Count == 0 ? "Chưa có shop nào đồng bộ trên Hub." : "Chọn một shop ở danh sách bên trái.",
            { IsApp: true, ShopId: null, Account.PmAccountId: > 0 } => "Shop này chưa đồng bộ SP lần nào — bấm \"Mở shop\" hoặc chạy \"Đồng bộ\" trên thanh trên để tự nhận shop_id và tải SP lên Hub.",
            { IsApp: true, ShopId: null } => "Shop này chưa gắn shop Shopee — chọn shop đã đồng bộ (hoặc nhập shop_id) ở phần chi tiết bên cạnh để xem SP.",
            { IsApp: true, ShopId: { } id } => $"shop_id {id} chưa thấy trên Hub — shop này chưa đồng bộ lần nào (xem hướng dẫn đồng bộ ở cột bên trái), hoặc bấm \"Làm mới\".",
            _ => "Shop này không còn trên Hub.",
        };
    }

    // ─────────────── nút Thêm / Bật-Tắt / Xoá chỉ tác động lên dòng nhóm 1 đang chọn ───────────────

    /// <summary>Trên màn Đồng bộ, nút sửa / xoá chỉ chạy khi dòng đang chọn là shop trong danh sách VÀ chính là <see cref="Selected"/> — không bao giờ
    /// tác động lên <c>Selected</c> ẩn (đang chọn dòng nhóm 2 hoặc chưa chọn gì). Ở màn khác: theo <see cref="Selected"/> như cũ.</summary>
    private bool ActionTargetAllowed(AccountForm? f) =>
        f is not null && (Screen != AppScreen.ShopeeSync || (SelectedSyncRow?.Account is { } a && ReferenceEquals(a, f)));

    private void NotifyRowActions()
    {
        DeleteCommand.NotifyCanExecuteChanged();
        ToggleCommand.NotifyCanExecuteChanged();
        AddHubShopToListCommand.NotifyCanExecuteChanged();
        OpenShopCommand.NotifyCanExecuteChanged();
        OpenExportShopCommand.NotifyCanExecuteChanged();
        OpenShopForDeleteCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(OpenShopEntryText));
        OnPropertyChanged(nameof(ExportOpenShopEntryText));
    }

    private bool CanAddHubShopToList() => SelectedSyncRow is { IsHubOnly: true, Hub: not null };

    /// <summary>Dòng nhóm 2: "Thêm vào danh sách" — tạo shop mới (nhãn = tên shop Hub, gắn sẵn shop_id), chọn luôn dòng mới. Chưa lưu (như nút Thêm).</summary>
    [RelayCommand(CanExecute = nameof(CanAddHubShopToList))]
    private void AddHubShopToList()
    {
        if (SelectedSyncRow is not { IsHubOnly: true, Hub: { } hub }) return;
        var f = SellerFormMapper.NewAccountForm(NewAccountId());
        f.Label = hub.Info.Name?.Trim() ?? "";
        f.ShopeeShopId = hub.ShopId.ToString(CultureInfo.InvariantCulture);
        AddForm(f);                                          // gắn đúng shop Hub đang xem ⇒ dòng nhóm 2 biến mất, dòng mới nhận lựa chọn (shop Hub không đổi nên tick giữ nguyên)
        Selected = f;
        OnEdited();
        Log($"Thêm shop \"{f.DisplayName}\" ({f.Id}) từ shop đã đồng bộ {hub.Display}. Chưa lưu.");
    }

    private bool CanGoToSyncScreen() => ShowExportFeatures && Selected is not null;

    /// <summary>Tab Xuất Excel: "Sửa shop ở tab Đồng bộ Shopee" — sang màn Đồng bộ với đúng dòng của shop đang chọn.</summary>
    [RelayCommand(CanExecute = nameof(CanGoToSyncScreen))]
    private void GoToSyncScreen()
    {
        if (Selected is not { } f) return;
        if (_appRows.TryGetValue(f, out var row)) SelectedSyncRow = row;
        Screen = AppScreen.ShopeeSync;
    }
}
