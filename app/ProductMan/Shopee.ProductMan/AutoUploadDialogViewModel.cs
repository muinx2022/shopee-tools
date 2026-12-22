using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>Một dòng shop trong form Auto Upload.</summary>
public sealed partial class AutoUploadShopItem : ObservableObject
{
    private readonly Action _onChanged;

    public AutoUploadShopItem(
        string accountFormId,
        string displayName,
        string label,
        string? pmShopLogin,
        string? shopeeLogin,
        long? shopeeShopId,
        string? hubShopName,
        string? savedSheet,
        bool isExcelExported,
        Action onChanged)
    {
        AccountFormId = accountFormId;
        DisplayName = displayName;
        Label = label;
        PmShopLogin = pmShopLogin;
        ShopeeLogin = shopeeLogin;
        ShopeeShopId = shopeeShopId;
        HubShopName = hubShopName;
        SavedSheet = savedSheet;
        IsExcelExported = isExcelExported;
        _onChanged = onChanged;
        // Mặc định chọn hết, tự bỏ tick các shop đã export xlsx.
        _isSelected = !isExcelExported;
    }

    internal void GanDaExport(bool exported)
    {
        if (IsExcelExported == exported) return;
        IsExcelExported = exported;
        OnPropertyChanged(nameof(IsExcelExported));
        OnPropertyChanged(nameof(ExportedBadgeText));
    }

    public string AccountFormId { get; }
    public string DisplayName { get; }
    public string Label { get; }
    public string? PmShopLogin { get; }
    public string? ShopeeLogin { get; }
    public long? ShopeeShopId { get; }
    public string? HubShopName { get; }
    public string? SavedSheet { get; }
    public bool IsExcelExported { get; private set; }

    public string ExportedBadgeText => IsExcelExported ? "Đã export xlsx" : "";

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _matchedSheet = "";
    [ObservableProperty] private string _sheetStatusText = "";
    [ObservableProperty] private bool _isSheetMissing;

    /// <summary>Shop này đang trong lượt upload (cột icon quay).</summary>
    [ObservableProperty] private bool _dangUpload;

    /// <summary>Shop này đã upload xong trong lượt hiện tại (cột dấu v). Lỗi thì không bật.</summary>
    [ObservableProperty] private bool _daUploadXong;

    /// <summary>Shop này bị lỗi trong lượt hiện tại (dấu X đỏ + dòng tóm tắt lỗi).</summary>
    [ObservableProperty] private bool _uploadBiLoi;

    /// <summary>Tóm tắt lỗi upload gần nhất của shop.</summary>
    [ObservableProperty] private string _tomTatUpload = "";

    partial void OnIsSelectedChanged(bool value) => _onChanged();
}

/// <summary>
/// ViewModel cho form <b>Auto Upload sản phẩm</b> trên tab «Upload nhiều shop»:
/// danh sách shop trong tài khoản đang chọn (mặc định chọn hết, auto uncheck đã export xlsx),
/// chọn file Excel nguồn (như màn Xuất Excel), chọn danh mục cấp 1 Shopee, và nút "Auto Upload".
/// </summary>
public sealed partial class AutoUploadDialogViewModel : ObservableObject
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<string>>> _listSheets;
    private readonly Func<string?, string?> _pickWorkbook;
    private readonly Action<string>? _onSaveCategory;
    private string? _prerequisiteError;
    private readonly List<AutoUploadShopItem> _allShops = [];
    private readonly Dictionary<string, string> _manualSheet = new(StringComparer.OrdinalIgnoreCase);
    private bool _refreshingSheet;
    private int _sheetLoadSeq;
    private bool _dangDocSheet;
    private string? _loiDocSheet;

    public bool IsLoadingSheets => _dangDocSheet;

    public AutoUploadDialogViewModel(
        long accountId,
        string accountEmail,
        IEnumerable<(string AccountFormId, string DisplayName, string Label, string? PmShopLogin, string? ShopeeLogin, long? ShopeeShopId, string? HubShopName, string? SavedSheet, bool IsExcelExported)> shops,
        string initialWorkbookPath,
        bool initialSingleSheetMode,
        string initialSharedSheet,
        string initialFromRow,
        string initialToRow,
        bool initialDropOutOfStock,
        string? initialCategory,
        string? prerequisiteError,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> listSheets,
        Func<string?, string?> pickWorkbook,
        Action<string>? onSaveCategory = null,
        string initialStockPerVariationText = "3369")
    {
        AccountId = accountId;
        AccountEmail = accountEmail;
        _prerequisiteError = string.IsNullOrWhiteSpace(prerequisiteError) ? null : prerequisiteError.Trim();
        _listSheets = listSheets;
        _pickWorkbook = pickWorkbook;
        _onSaveCategory = onSaveCategory;

        foreach (var s in shops)
        {
            _allShops.Add(new AutoUploadShopItem(
                s.AccountFormId, s.DisplayName, s.Label, s.PmShopLogin, s.ShopeeLogin,
                s.ShopeeShopId, s.HubShopName, s.SavedSheet, s.IsExcelExported,
                RefreshSummary));
        }

        _workbookPath = (initialWorkbookPath ?? "").Trim();
        _isSingleSheetMode = initialSingleSheetMode;
        _sharedSheet = (initialSharedSheet ?? "").Trim();
        _fromRowText = (initialFromRow ?? "").Trim();
        _toRowText = (initialToRow ?? "").Trim();
        _stockPerVariationText = (initialStockPerVariationText ?? "").Trim();
        _dropOutOfStock = initialDropOutOfStock;
        _selectedCategory = !string.IsNullOrWhiteSpace(initialCategory) && ShopeeUploadCategories.All.Contains(initialCategory.Trim(), StringComparer.Ordinal)
            ? initialCategory.Trim()
            : ShopeeUploadCategories.All[0];

        ApplyShopFilter();
        _selectedShop = FilteredShops.FirstOrDefault() ?? _allShops.FirstOrDefault();
        RefreshSummary();
        if (_workbookPath.Length > 0)
            _ = LoadSheetsAsync();
    }

    public long AccountId { get; }
    public string AccountEmail { get; }
    public string HeaderSubtitle => $"Tài khoản: {AccountEmail} · {_allShops.Count} shop";

    public IReadOnlyList<string> Categories => ShopeeUploadCategories.All;

    public ObservableCollection<AutoUploadShopItem> FilteredShops { get; } = [];
    public ObservableCollection<string> SheetNames { get; } = [];

    [ObservableProperty] private AutoUploadShopItem? _selectedShop;
    [ObservableProperty] private string _shopSearchText = "";
    [ObservableProperty] private string _workbookPath = "";
    [ObservableProperty] private bool _isSingleSheetMode;
    [ObservableProperty] private string _sharedSheet = "";
    [ObservableProperty] private string _fromRowText = "";
    [ObservableProperty] private string _toRowText = "";
    [ObservableProperty] private string _stockPerVariationText = "";
    [ObservableProperty] private bool _dropOutOfStock;
    [ObservableProperty] private string _selectedCategory = "";
    [ObservableProperty] private string _sheetStatus = "";
    [ObservableProperty] private string _matchSummary = "";
    [ObservableProperty] private string _validationMessage = "";
    [ObservableProperty] private int _selectedCount;
    [ObservableProperty] private int _exportedCount;

    public bool IsMatchByShopName
    {
        get => !IsSingleSheetMode;
        set
        {
            if (IsSingleSheetMode == !value) return;
            IsSingleSheetMode = !value;
        }
    }

    public int TotalShopCount => _allShops.Count;

    public string SelectionSummaryText =>
        ExportedCount > 0
            ? $"Đã chọn {SelectedCount}/{TotalShopCount} shop ({ExportedCount} shop đã export xlsx tự bỏ tick)"
            : $"Đã chọn {SelectedCount}/{TotalShopCount} shop";

    public string StartButtonText => SelectedCount > 0 ? $"Auto Upload ({SelectedCount} shop)" : "Auto Upload";

    public bool CanStart => string.IsNullOrEmpty(ValidationMessage) && SelectedCount > 0;

    public bool HasSelectedShop => SelectedShop is not null;

    /// <summary>Nhãn ô sheet của shop đang chọn ở khối Excel (chế độ tự khớp).</summary>
    public string SelectedShopSheetLabel =>
        SelectedShop is { } s ? $"Sheet — {s.DisplayName}" : "Sheet (chọn shop bên trái)";

    /// <summary>
    /// Sheet của shop đang chọn: tự điền khi tên sheet khớp shop, để trống khi không thấy.
    /// Gõ hoặc chọn trong ô thì giữ lựa chọn tay của riêng shop đó.
    /// </summary>
    public string SelectedShopSheet
    {
        get
        {
            if (SelectedShop is not { } s) return "";
            if (_manualSheet.TryGetValue(s.AccountFormId, out var manual)) return manual;
            return s.MatchedSheet;
        }
        set
        {
            if (_refreshingSheet || IsSingleSheetMode || SelectedShop is not { } s) return;
            var next = (value ?? "").Trim();
            if (_manualSheet.TryGetValue(s.AccountFormId, out var cur)
                && string.Equals(cur, next, StringComparison.Ordinal))
                return;
            if (!_manualSheet.ContainsKey(s.AccountFormId)
                && string.Equals(s.MatchedSheet, next, StringComparison.Ordinal))
                return;
            _manualSheet[s.AccountFormId] = next;
            RefreshSummary();
        }
    }

    public bool IsSelectedShopSheetMissing =>
        !IsSingleSheetMode && SelectedShop is { IsSheetMissing: true } && SheetNames.Count > 0;

    public string SelectedShopSheetHint =>
        IsSelectedShopSheetMissing && SelectedShop is { } s
            ? $"Không thấy sheet khớp cho {s.DisplayName} — cần chọn sheet."
            : "";

    partial void OnSelectedShopChanged(AutoUploadShopItem? value) => BaoSheetShopDangChon();

    partial void OnShopSearchTextChanged(string value) => ApplyShopFilter();

    partial void OnWorkbookPathChanged(string value) => _ = LoadSheetsAsync();

    partial void OnIsSingleSheetModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsMatchByShopName));
        RefreshSummary();
    }

    partial void OnSharedSheetChanged(string value) => RefreshSummary();
    partial void OnFromRowTextChanged(string value) => RefreshSummary();
    partial void OnToRowTextChanged(string value) => RefreshSummary();
    partial void OnStockPerVariationTextChanged(string value) => RefreshSummary();
    partial void OnSelectedCategoryChanged(string value) => RefreshSummary();

    private void ApplyShopFilter()
    {
        var q = ShopSearchText.Trim();
        FilteredShops.Clear();
        foreach (var s in _allShops)
        {
            if (q.Length == 0
                || s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (s.PmShopLogin?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || (s.ShopeeLogin?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                FilteredShops.Add(s);
            }
        }
    }

    [RelayCommand]
    private void PickWorkbook()
    {
        if (_pickWorkbook(WorkbookPath) is { } path)
            WorkbookPath = path;
    }

    [RelayCommand]
    private void SelectAllShops()
    {
        foreach (var s in FilteredShops) s.IsSelected = true;
        RefreshSummary();
    }

    [RelayCommand]
    private void UncheckExportedShops()
    {
        foreach (var s in _allShops)
            if (s.IsExcelExported) s.IsSelected = false;
        RefreshSummary();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var s in FilteredShops) s.IsSelected = false;
        RefreshSummary();
    }

    public async Task LoadSheetsAsync()
    {
        var mine = ++_sheetLoadSeq;
        _loiDocSheet = null;
        var path = WorkbookPath.Trim();
        ThayDanhSachSheet([]);
        if (path.Length == 0)
        {
            _dangDocSheet = false;
            SheetStatus = "";
            RefreshSummary();
            return;
        }
        if (!File.Exists(path))
        {
            _dangDocSheet = false;
            SheetStatus = "Không thấy file Excel nguồn.";
            RefreshSummary();
            return;
        }
        IReadOnlyList<string> names;
        try
        {
            var task = _listSheets(path, CancellationToken.None);
            _dangDocSheet = true;
            SheetStatus = "Đang đọc danh sách sheet…";
            if (!task.IsCompleted) RefreshSummary();
            names = await task;
        }
        catch (Exception ex)
        {
            if (mine == _sheetLoadSeq)
            {
                _dangDocSheet = false;
                _loiDocSheet = $"Không đọc được sheet: {ex.Message}";
                SheetStatus = _loiDocSheet;
                RefreshSummary();
            }
            return;
        }
        if (mine != _sheetLoadSeq) return;
        _dangDocSheet = false;
        _loiDocSheet = names.Count == 0 ? "File Excel nguồn không có sheet nào." : null;
        ThayDanhSachSheet(names);
        if (IsSingleSheetMode)
        {
            var cur = SharedSheet.Trim();
            if (cur.Length > 0)
            {
                var hit = names.FirstOrDefault(x => string.Equals(x.Trim(), cur, StringComparison.OrdinalIgnoreCase));
                if (hit is null)
                {
                    SharedSheet = "";
                    SheetStatus = "Không thấy sheet đã lưu — cần chọn sheet.";
                }
                else
                {
                    if (!string.Equals(SharedSheet, hit, StringComparison.Ordinal))
                        SharedSheet = hit;
                    SheetStatus = names.Count == 0 ? "File không có sheet nào." : $"{names.Count} sheet.";
                }
            }
            else
            {
                SheetStatus = names.Count == 0 ? "File không có sheet nào." : $"{names.Count} sheet.";
            }
        }
        else
        {
            SheetStatus = names.Count == 0 ? "File không có sheet nào." : $"{names.Count} sheet.";
        }
        RefreshSummary();
    }

    /// <summary>Đổi danh sách sheet mà không ghi nhận thành lựa chọn tay (ComboBox gõ lại Text khi Items đổi).</summary>
    private void ThayDanhSachSheet(IReadOnlyList<string> names)
    {
        _refreshingSheet = true;
        try
        {
            SheetNames.Clear();
            foreach (var n in names) SheetNames.Add(n);
        }
        finally { _refreshingSheet = false; }
    }

    internal string? ResolveSheetForShop(IReadOnlyList<string> sheets, AutoUploadShopItem s)
    {
        if (IsSingleSheetMode)
        {
            var sh = SharedSheet.Trim();
            if (sh.Length == 0) return null;
            return sheets.FirstOrDefault(x => string.Equals(x.Trim(), sh, StringComparison.OrdinalIgnoreCase)) ?? sh;
        }

        if (_manualSheet.TryGetValue(s.AccountFormId, out var manual))
        {
            if (string.IsNullOrWhiteSpace(manual)) return null;
            return sheets.FirstOrDefault(x => string.Equals(x.Trim(), manual.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        var hit = BulkExportSheetMatcher.MatchSheet(sheets, s.Label, s.HubShopName, s.ShopeeLogin, s.PmShopLogin);
        if (hit is not null) return hit;

        if (!string.IsNullOrWhiteSpace(s.SavedSheet))
        {
            var saved = sheets.FirstOrDefault(x => string.Equals(x.Trim(), s.SavedSheet.Trim(), StringComparison.OrdinalIgnoreCase));
            if (saved is not null) return saved;
        }
        return null;
    }

    public void RefreshSummary()
    {
        var path = WorkbookPath.Trim();
        var sheets = SheetNames.ToList();
        var selected = _allShops.Where(s => s.IsSelected).ToList();
        SelectedCount = selected.Count;
        ExportedCount = _allShops.Count(s => s.IsExcelExported);

        var matched = 0;
        var missingNames = new List<string>();

        foreach (var s in _allShops)
        {
            if (path.Length == 0)
            {
                s.MatchedSheet = "";
                s.SheetStatusText = "";
                s.IsSheetMissing = false;
                continue;
            }
            if (IsSingleSheetMode)
            {
                var sh = SharedSheet.Trim();
                s.MatchedSheet = sh;
                s.SheetStatusText = sh.Length > 0 ? $"sheet chung: {sh}" : "chưa chọn sheet chung";
                s.IsSheetMissing = sh.Length == 0;
                if (s.IsSelected && sh.Length > 0) matched++;
            }
            else if (sheets.Count == 0)
            {
                s.MatchedSheet = "";
                s.SheetStatusText = "";
                s.IsSheetMissing = false;
            }
            else
            {
                var hit = ResolveSheetForShop(sheets, s);
                if (hit is not null)
                {
                    s.MatchedSheet = hit;
                    var chonTay = _manualSheet.ContainsKey(s.AccountFormId);
                    s.SheetStatusText = chonTay ? $"sheet: {hit} (chọn tay)" : $"sheet: {hit}";
                    s.IsSheetMissing = false;
                    if (s.IsSelected) matched++;
                }
                else
                {
                    s.MatchedSheet = "";
                    s.SheetStatusText = "Cần chọn sheet";
                    s.IsSheetMissing = true;
                    if (s.IsSelected) missingNames.Add(s.DisplayName);
                }
            }
        }

        if (path.Length == 0 || selected.Count == 0)
        {
            MatchSummary = "";
        }
        else if (IsSingleSheetMode)
        {
            MatchSummary = string.IsNullOrWhiteSpace(SharedSheet)
                ? "Cần chọn sheet."
                : $"Dùng chung sheet \"{SharedSheet.Trim()}\" cho {selected.Count} shop đã chọn.";
        }
        else if (sheets.Count > 0)
        {
            MatchSummary = missingNames.Count == 0
                ? $"Khớp sheet cho đủ {matched}/{selected.Count} shop đã chọn."
                : $"Khớp {matched}/{selected.Count} shop · thiếu sheet ({missingNames.Count}): "
                  + string.Join(", ", missingNames.Take(4)) + (missingNames.Count > 4 ? "…" : "") + ".";
        }
        else
        {
            MatchSummary = "";
        }

        ValidationMessage = ComputeValidationError(selected, sheets);
        OnPropertyChanged(nameof(SelectionSummaryText));
        OnPropertyChanged(nameof(StartButtonText));
        OnPropertyChanged(nameof(CanStart));
        BaoSheetShopDangChon();
    }

    private void BaoSheetShopDangChon()
    {
        OnPropertyChanged(nameof(HasSelectedShop));
        OnPropertyChanged(nameof(SelectedShopSheetLabel));
        OnPropertyChanged(nameof(SelectedShopSheet));
        OnPropertyChanged(nameof(SelectedShopSheetHint));
        OnPropertyChanged(nameof(IsSelectedShopSheetMissing));
    }

    private string ComputeValidationError(List<AutoUploadShopItem> selected, List<string> sheets)
    {
        if (_prerequisiteError is not null) return _prerequisiteError;
        if (_allShops.Count == 0) return $"Tài khoản \"{AccountEmail}\" chưa có shop nào — hãy bấm \"Mở list shop\" để đọc danh sách shop trước.";
        if (selected.Count == 0) return "Chọn ít nhất 1 shop để chạy Auto Upload.";
        var path = WorkbookPath.Trim();
        if (path.Length == 0) return "Chọn file Excel nguồn.";
        if (!File.Exists(path)) return $"Không thấy file Excel nguồn: {path}";
        if (_dangDocSheet) return "Đang đọc danh sách sheet của file Excel nguồn…";
        if (_loiDocSheet is not null) return _loiDocSheet;
        if (sheets.Count == 0) return "File Excel nguồn không có sheet nào.";
        if (string.IsNullOrWhiteSpace(SelectedCategory)) return "Chọn danh mục cấp 1 Shopee để tải bản mẫu nâng cao.";
        if (IsSingleSheetMode)
        {
            if (string.IsNullOrWhiteSpace(SharedSheet)) return "Cần chọn sheet.";
        }
        else if (sheets.Count > 0 && selected.All(s => string.IsNullOrWhiteSpace(s.MatchedSheet)))
        {
            return "Không có shop nào trong danh sách đã chọn khớp tên sheet trong file Excel nguồn.";
        }
        if (!TryParseOptionalRow(FromRowText, "Từ dòng", out var fromRow, out var rowErr)
            || !TryParseOptionalRow(ToRowText, "Đến dòng", out var toRow, out rowErr))
        {
            return rowErr;
        }
        if (toRow > 0 && fromRow > 0 && toRow < fromRow)
            return $"Dải dòng sai: đến dòng {toRow} < từ dòng {fromRow}.";
        if (!TryParseStockPerVariation(StockPerVariationText, out _, out var stockErr))
            return stockErr;
        return "";
    }

    /// <summary>Chốt kế hoạch <see cref="AutoUploadPlan"/> khi người dùng bấm nút "Auto Upload". Trả null nếu còn lỗi đầu vào.</summary>
    public AutoUploadPlan? BuildPlan()
    {
        RefreshSummary();
        if (!CanStart) return null;

        TryParseOptionalRow(FromRowText, "Từ dòng", out var fromRow, out _);
        TryParseOptionalRow(ToRowText, "Đến dòng", out var toRow, out _);
        if (!TryParseStockPerVariation(StockPerVariationText, out var stock, out _)) return null;

        var targets = _allShops
            .Where(s => s.IsSelected)
            .Select(s => new AutoUploadShopTarget(
                s.AccountFormId,
                s.Label,
                s.PmShopLogin,
                s.ShopeeLogin,
                s.ShopeeShopId,
                s.HubShopName,
                string.IsNullOrWhiteSpace(s.MatchedSheet) ? null : s.MatchedSheet,
                SheetClearedByUser: !IsSingleSheetMode
                    && _manualSheet.TryGetValue(s.AccountFormId, out var manual)
                    && string.IsNullOrWhiteSpace(manual)))
            .ToList();

        var cat = SelectedCategory.Trim();
        _onSaveCategory?.Invoke(cat);

        return new AutoUploadPlan(
            AccountId,
            AccountEmail,
            WorkbookPath.Trim(),
            IsSingleSheetMode,
            IsSingleSheetMode ? SharedSheet.Trim() : null,
            fromRow,
            toRow,
            cat,
            DropOutOfStock,
            stock,
            targets);
    }

    /// <summary>
    /// Cập nhật cờ đã export theo <c>AccountFormId</c> và câu điều kiện tiên quyết mới.
    /// Shop mới chuyển sang đã export thì bỏ tick và hiện badge. Shop chưa export giữ đúng tick đang chọn.
    /// Không đụng file Excel, chế độ sheet, sheet, từ/đến dòng, danh mục, bỏ SP hết hàng, tồn kho mỗi phân loại.
    /// </summary>
    public void CapNhatCoExportVaDieuKien(IReadOnlyDictionary<string, bool> daExportTheoFormId, string? prerequisiteError)
    {
        _prerequisiteError = string.IsNullOrWhiteSpace(prerequisiteError) ? null : prerequisiteError.Trim();
        foreach (var s in _allShops)
        {
            if (!daExportTheoFormId.TryGetValue(s.AccountFormId, out var exported)) continue;
            var moiExport = exported && !s.IsExcelExported;
            s.GanDaExport(exported);
            if (moiExport) s.IsSelected = false;
        }
        RefreshSummary();
    }

    /// <summary>
    /// Form được dựng lại (số shop đổi, hoặc cùng số nhưng tập shop / nhãn / login / sheet đã lưu đổi):
    /// chép ô người dùng đã chọn và tick của shop còn id.
    /// Shop mới chưa export thì tick, shop mới đã export thì bỏ tick.
    /// </summary>
    internal void ChepODaChonTu(AutoUploadDialogViewModel cu)
    {
        var tick = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in cu._allShops) tick[s.AccountFormId] = s.IsSelected;

        WorkbookPath = cu.WorkbookPath;
        IsSingleSheetMode = cu.IsSingleSheetMode;
        SharedSheet = cu.SharedSheet;
        foreach (var kv in cu._manualSheet)
            _manualSheet[kv.Key] = kv.Value;
        if (cu.SelectedShop is { } sel)
            SelectedShop = _allShops.FirstOrDefault(s => string.Equals(s.AccountFormId, sel.AccountFormId, StringComparison.OrdinalIgnoreCase))
                ?? SelectedShop;
        FromRowText = cu.FromRowText;
        ToRowText = cu.ToRowText;
        StockPerVariationText = cu.StockPerVariationText;
        DropOutOfStock = cu.DropOutOfStock;
        var cat = (cu.SelectedCategory ?? "").Trim();
        if (cat.Length > 0 && Categories.Contains(cat, StringComparer.Ordinal))
            SelectedCategory = cat;

        foreach (var s in _allShops)
            s.IsSelected = tick.TryGetValue(s.AccountFormId, out var chon) ? chon : !s.IsExcelExported;
        foreach (var s in _allShops)
        {
            if (!cu._allShops.Any(c => string.Equals(c.AccountFormId, s.AccountFormId, StringComparison.OrdinalIgnoreCase)))
                continue;
            var goc = cu._allShops.First(c => string.Equals(c.AccountFormId, s.AccountFormId, StringComparison.OrdinalIgnoreCase));
            s.DangUpload = goc.DangUpload;
            s.DaUploadXong = goc.DaUploadXong;
            s.UploadBiLoi = goc.UploadBiLoi;
            s.TomTatUpload = goc.TomTatUpload;
        }
        RefreshSummary();
    }

    /// <summary>Xoá dấu quay, dấu v và dấu lỗi của mọi shop — gọi khi bắt đầu một lượt mới.</summary>
    public void XoaTienDoUpload()
    {
        foreach (var s in _allShops)
        {
            s.DangUpload = false;
            s.DaUploadXong = false;
            s.UploadBiLoi = false;
            s.TomTatUpload = "";
        }
    }

    /// <summary>Tắt icon quay còn sót (lượt dừng giữa shop). Dấu v của shop đã xong giữ nguyên.</summary>
    public void DungQuayUpload()
    {
        foreach (var s in _allShops) s.DangUpload = false;
    }

    /// <summary>
    /// Nhận tin tiến độ. Tin riêng (<see cref="AutoUploadTienDoTin"/>) cập nhật cột icon và trả true
    /// để người gọi không ghi đè ô trạng thái. Câu tiến độ thường trả false.
    /// </summary>
    public bool NhanTinTienDo(string? text)
    {
        if (!AutoUploadTienDoTin.Doc(text, out var dang, out var ok, out var ten, out var login, out var accountFormId, out var tomTat)) return false;
        if (dang) BatDauUploadShop(ten, login, accountFormId);
        else XongUploadShop(ten, login, ok, accountFormId, tomTat);
        return true;
    }

    private void BatDauUploadShop(string ten, string? login = null, string? accountFormId = null)
    {
        var shop = TimShopUpload(ten, login, accountFormId);
        if (shop is null) return;
        shop.DaUploadXong = false;
        shop.UploadBiLoi = false;
        shop.TomTatUpload = "";
        shop.DangUpload = true;
    }

    private void XongUploadShop(string ten, string login, bool ok, string? accountFormId = null, string? tomTat = null)
    {
        var shop = TimShopUpload(ten, login, accountFormId);
        if (shop is null
            && string.IsNullOrWhiteSpace(accountFormId)
            && _allShops.Count(s => s.IsSelected) <= 1
            && _allShops.Count(s => s.DangUpload) == 1)
        {
            shop = _allShops.First(s => s.DangUpload);
        }
        if (shop is null) return;
        shop.DangUpload = false;
        if (ok)
        {
            shop.DaUploadXong = true;
            shop.UploadBiLoi = false;
            shop.TomTatUpload = "";
        }
        else
        {
            shop.DaUploadXong = false;
            shop.UploadBiLoi = true;
            shop.TomTatUpload = string.IsNullOrWhiteSpace(tomTat) ? "Upload lỗi" : tomTat.Trim();
        }
    }

    private AutoUploadShopItem? TimShopUpload(string? ten, string? login, string? accountFormId = null)
    {
        if (!string.IsNullOrWhiteSpace(accountFormId))
        {
            var theoIdForm = _allShops.FirstOrDefault(s => string.Equals(s.AccountFormId, accountFormId.Trim(), StringComparison.Ordinal));
            if (theoIdForm is not null) return theoIdForm;
        }
        foreach (var mau in new[] { login, ten })
        {
            var raw = (mau ?? "").Trim();
            if (raw.Length == 0) continue;
            if (long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var sid) && sid > 0)
            {
                var theoShopId = _allShops.FirstOrDefault(s => s.ShopeeShopId == sid);
                if (theoShopId is not null) return theoShopId;
            }
        }
        foreach (var mau in new[] { ten, login })
        {
            var raw = (mau ?? "").Trim();
            if (raw.Length == 0) continue;
            var norm = BulkExportSheetMatcher.Normalize(raw);
            foreach (var s in _allShops)
            {
                if (KhopTenShop(s, raw, norm)) return s;
            }
        }
        return null;
    }

    private static bool KhopTenShop(AutoUploadShopItem s, string raw, string norm)
    {
        foreach (var c in new[] { s.DisplayName, s.Label, s.HubShopName, s.PmShopLogin, s.ShopeeLogin })
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            if (string.Equals(c.Trim(), raw, StringComparison.OrdinalIgnoreCase)) return true;
            if (norm.Length > 0 && string.Equals(BulkExportSheetMatcher.Normalize(c), norm, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// true khi danh sách shop trên form trùng tập <c>AccountFormId</c> và nhãn, login Product Man, login Shopee,
    /// <c>ShopeeShopId</c>, tên shop Hub, sheet đã lưu. Không so cờ đã export.
    /// </summary>
    internal bool TrungKhopDanhSachShop(
        IReadOnlyList<(string AccountFormId, string DisplayName, string Label, string? PmShopLogin, string? ShopeeLogin, long? ShopeeShopId, string? HubShopName, string? SavedSheet, bool IsExcelExported)> hienTai)
    {
        if (hienTai.Count != _allShops.Count) return false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in hienTai)
        {
            if (!seen.Add(h.AccountFormId)) return false;
            var s = _allShops.FirstOrDefault(x => string.Equals(x.AccountFormId, h.AccountFormId, StringComparison.OrdinalIgnoreCase));
            if (s is null) return false;
            if (!string.Equals(s.Label, h.Label, StringComparison.Ordinal)) return false;
            if (!string.Equals(s.PmShopLogin, h.PmShopLogin, StringComparison.Ordinal)) return false;
            if (!string.Equals(s.ShopeeLogin, h.ShopeeLogin, StringComparison.Ordinal)) return false;
            if (s.ShopeeShopId != h.ShopeeShopId) return false;
            if (!string.Equals(s.HubShopName, h.HubShopName, StringComparison.Ordinal)) return false;
            if (!string.Equals(s.SavedSheet, h.SavedSheet, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static bool TryParseOptionalRow(string? raw, string label, out int value, out string error)
    {
        var t = (raw ?? "").Trim();
        if (t.Length == 0) { value = 0; error = ""; return true; }
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0)
        {
            error = "";
            return true;
        }
        error = $"{label} phải là số nguyên >= 0.";
        return false;
    }

    /// <summary>Ô «Tồn kho mỗi phân loại» của cả lượt. Số nguyên invariant, không dấu phẩy nghìn, trong 0–<see cref="SellerDefaults.MaxStock"/>.</summary>
    private static bool TryParseStockPerVariation(string? raw, out int value, out string error)
    {
        var t = (raw ?? "").Trim();
        if (t.Length == 0)
        {
            value = 0;
            error = "Tồn kho mỗi phân loại: chưa nhập.";
            return false;
        }
        if (!int.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
        {
            error = $"Tồn kho mỗi phân loại: '{t}' không phải số nguyên.";
            return false;
        }
        if (value < 0 || value > SellerDefaults.MaxStock)
        {
            var max = SellerDefaults.MaxStock.ToString("#,0", CultureInfo.InvariantCulture).Replace(",", ".", StringComparison.Ordinal);
            error = $"Tồn kho mỗi phân loại phải trong 0–{max}.";
            return false;
        }
        error = "";
        return true;
    }
}
