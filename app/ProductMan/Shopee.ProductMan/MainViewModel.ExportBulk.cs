using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Forms;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>
/// Xuất hàng loạt từ 1 file Excel gốc + 1 (bộ) file mẫu mass upload dùng chung cho nhiều shop.
/// Mỗi shop vẫn giữ riêng: <c>ImageKey</c> (đổi MD5 / link ảnh Hub riêng), <c>ShopeeShopId</c> (chống trùng Hub + sổ SKU riêng),
/// giá trị mặc định riêng và tên file đầu ra mang tên shop.
/// </summary>
public sealed partial class MainViewModel
{
    private SettingsForm? _watchedSettings;
    private int _sharedSheetLoad;
    private bool _refreshingBulkSheet;
    private readonly HashSet<string> _manualBulkSheetShopIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _autoFilledBulkSheets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _exportedExcelShopIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Danh sách sheet của file Excel gốc.</summary>
    public ObservableCollection<string> SharedSheetNames { get; } = [];

    /// <summary>Danh sách file mẫu mass upload kèm mô tả.</summary>
    public ObservableCollection<TemplateRow> SharedTemplates { get; } = [];

    [ObservableProperty] private TemplateRow? _selectedSharedTemplate;

    [ObservableProperty] private string _sharedSheetStatus = "";

    [ObservableProperty] private string _sharedMatchSummary = "";

    [ObservableProperty] private string _sharedMatchedPreview = "";

    [ObservableProperty] private string _selectedBulkSheetHint = "";

    [ObservableProperty] private bool _isSelectedBulkSheetMissing;

    /// <summary>Nhãn ô sheet tự khớp cho shop đang chọn ở khối nguồn Excel.</summary>
    public string SelectedBulkSheetLabel =>
        Selected is { } s ? $"Sheet tự khớp — {s.DisplayName}" : "Sheet tự khớp (chọn shop bên trái)";

    /// <summary>Sheet khớp của shop đang chọn ở chế độ "Tự khớp sheet theo tên shop" (tự điền khi khớp, vẫn cho chọn tay khi thiếu/đổi).</summary>
    public string SelectedBulkSheet
    {
        get => Selected?.Sheet ?? "";
        set
        {
            if (_refreshingBulkSheet || Selected is not { } s || !Settings.IsSharedMatchByShopName) return;
            var next = value ?? "";
            if (string.Equals(s.Sheet, next, StringComparison.Ordinal)) return;
            _manualBulkSheetShopIds.Add(s.Id);
            _autoFilledBulkSheets.Remove(s.Id);
            s.Sheet = next;
            RefreshBulkSelectionSummary();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExportBulkButtonText), nameof(HasBulkSelection), nameof(BulkSelectionCaption))]
    [NotifyCanExecuteChangedFor(nameof(ExportBulkCommand))]
    private int _bulkSelectedCount;

    public bool HasBulkSelection => BulkSelectedCount > 0;

    public string BulkSelectionCaption =>
        BulkSelectedCount > 0
            ? $"Đã tick: {BulkSelectedCount} shop"
            : SelectedInExportScope() is not null
                ? "Chưa tick (xuất shop đang chọn)"
                : "Chưa chọn shop";

    public string ExportBulkButtonText
    {
        get
        {
            if (BulkSelectedCount > 0) return $"Xuất xlsx ({BulkSelectedCount} shop)";
            if (SelectedInExportScope() is { } s)
            {
                var name = s.DisplayName;
                if (name.Length > 22) name = name[..21] + "…";
                return $"Xuất xlsx ({name})";
            }
            return "Xuất xlsx";
        }
    }

    private bool HasActiveExportFilter =>
        SelectedExportAccountFilter?.AccountId is not null
        || SelectedExportAccountFilter?.UnassignedOnly == true
        || !string.IsNullOrWhiteSpace(ExportShopSearchText);

    /// <summary>Danh sách shop đang hiển thị ở cột trái màn Xuất Excel (đã áp lọc tài khoản + ô tìm kiếm).</summary>
    private IReadOnlyList<AccountForm> CurrentExportScope() =>
        FilteredExportAccounts.Count > 0 || HasActiveExportFilter
            ? FilteredExportAccounts
            : Accounts;

    /// <summary>Shop đang chọn (<see cref="Selected"/>) nếu đang nằm trong danh sách hiển thị hiện tại.</summary>
    private AccountForm? SelectedInExportScope()
    {
        if (Selected is not { } s) return null;
        return CurrentExportScope().Contains(s) ? s : null;
    }

    /// <summary>Danh sách shop sẽ được xuất khi bấm nút Xuất xlsx:
    /// có tick ≥ 1 shop trong danh sách đang hiển thị → xuất đúng các shop đã tick đó;
    /// chưa tick shop nào → xuất 1 shop đang chọn trong danh sách đang hiển thị.</summary>
    private IReadOnlyList<AccountForm> ResolveBulkExportTargets()
    {
        var scope = CurrentExportScope();
        var ticked = scope.Where(a => a.IsBulkSelected).ToList();
        if (ticked.Count > 0) return ticked;
        return SelectedInExportScope() is { } s ? [s] : [];
    }

    /// <summary>Gắn theo dõi <see cref="Settings"/> sau khi <see cref="Load"/> dựng form mới.</summary>
    private void OnSettingsLoadedForBulkExport()
    {
        if (_watchedSettings is not null)
        {
            _watchedSettings.PropertyChanged -= OnSettingsBulkPropertyChanged;
            _watchedSettings.SharedTemplatePaths.CollectionChanged -= OnSharedTemplatesChanged;
        }
        _watchedSettings = Settings;
        _manualBulkSheetShopIds.Clear();
        _autoFilledBulkSheets.Clear();
        Settings.PropertyChanged += OnSettingsBulkPropertyChanged;
        Settings.SharedTemplatePaths.CollectionChanged += OnSharedTemplatesChanged;
        RebuildSharedTemplates();
        _ = LoadSharedSheetsAsync();
        RefreshBulkSelectionSummary();
    }

    private void OnSettingsBulkPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsForm.SharedWorkbookPath))
        {
            _manualBulkSheetShopIds.Clear();
            _ = LoadSharedSheetsAsync();
        }
        else if (e.PropertyName == nameof(SettingsForm.SharedSheetMode))
        {
            if (Settings.IsSharedMatchByShopName)
                _manualBulkSheetShopIds.Clear();
            RefreshBulkSelectionSummary();
        }
        else if (e.PropertyName == nameof(SettingsForm.SharedSheet))
        {
            RefreshBulkSelectionSummary();
        }
    }

    private void OnSharedTemplatesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        RebuildSharedTemplates();

    private void RebuildSharedTemplates()
    {
        SharedTemplates.Clear();
        foreach (var path in Settings.SharedTemplatePaths)
        {
            var row = new TemplateRow(path);
            SharedTemplates.Add(row);
            _ = DescribeAsync(row);
        }
    }

    /// <summary>Đọc danh sách sheet của file Excel gốc dùng chung và cập nhật gợi ý khớp sheet cho từng shop.</summary>
    internal async Task LoadSharedSheetsAsync()
    {
        var mine = ++_sharedSheetLoad;
        var path = Settings.SharedWorkbookPath.Trim();
        ReplaceSharedSheetNames([]);
        if (path.Length == 0)
        {
            SharedSheetStatus = "";
            RefreshBulkSelectionSummary();
            return;
        }
        if (!File.Exists(path))
        {
            SharedSheetStatus = "Không thấy file.";
            RefreshBulkSelectionSummary();
            return;
        }
        SharedSheetStatus = "Đang đọc sheet…";
        IReadOnlyList<string> names;
        try { names = await _export.ListSheetsAsync(path); }
        catch (Exception ex)
        {
            if (mine == _sharedSheetLoad)
            {
                SharedSheetStatus = $"Không đọc được sheet: {ex.Message}";
                RefreshBulkSelectionSummary();
            }
            return;
        }
        if (mine != _sharedSheetLoad) return;
        ReplaceSharedSheetNames(names);
        SharedSheetStatus = names.Count == 0 ? "File không có sheet nào." : $"{names.Count} sheet.";
        RefreshBulkSelectionSummary();
    }

    private void ReplaceSharedSheetNames(IReadOnlyList<string> names)
    {
        var prev = _refreshingBulkSheet;
        _refreshingBulkSheet = true;
        try
        {
            SharedSheetNames.Clear();
            foreach (var n in names) SharedSheetNames.Add(n);
        }
        finally
        {
            _refreshingBulkSheet = prev;
        }
    }

    private (string? Sheet, bool IsManual, string? MissingInput) ResolveBulkSheetForShop(
        IReadOnlyList<string> sheets, AccountForm a)
    {
        var autoHit = BulkExportSheetMatcher.MatchSheet(sheets, a.Label, HubShopNameOf(a), a.ShopeeLogin, a.PmShopLogin);

        if (_manualBulkSheetShopIds.Contains(a.Id))
        {
            var raw = a.Sheet.Trim();
            if (raw.Length == 0) return (null, true, null);
            var exact = sheets.FirstOrDefault(s => string.Equals(s.Trim(), raw, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                var isManual = autoHit is null || !string.Equals(exact, autoHit, StringComparison.OrdinalIgnoreCase);
                return (exact, isManual, null);
            }
            return (null, true, raw);
        }

        if (autoHit is not null) return (autoHit, false, null);

        // Không tự khớp theo tên nhưng shop đã lưu sẵn 1 sheet có thật trong file Excel (từ lần chọn tay trước) → giữ lại.
        if (!string.IsNullOrWhiteSpace(a.Sheet))
        {
            var current = a.Sheet.Trim();
            if (!_autoFilledBulkSheets.TryGetValue(a.Id, out var prevAuto)
                || !string.Equals(prevAuto, current, StringComparison.OrdinalIgnoreCase))
            {
                var saved = sheets.FirstOrDefault(s => string.Equals(s.Trim(), current, StringComparison.OrdinalIgnoreCase));
                if (saved is not null) return (saved, true, null);
            }
        }

        return (null, false, null);
    }

    private void OnAccountSheetManuallyEdited(AccountForm a)
    {
        if (_refreshingBulkSheet || !Settings.IsSharedMatchByShopName) return;
        _manualBulkSheetShopIds.Add(a.Id);
        _autoFilledBulkSheets.Remove(a.Id);
        RefreshBulkSelectionSummary();
    }

    private void OnAccountIdentityChangedForBulkMatch(AccountForm a)
    {
        _manualBulkSheetShopIds.Remove(a.Id);
        RefreshBulkSelectionSummary();
    }

    private void NotifySelectedBulkSheetChanged()
    {
        var path = Settings.SharedWorkbookPath.Trim();
        var single = Settings.SharedSheetMode == SharedSheetMode.SingleSheet;
        if (single || path.Length == 0 || SharedSheetNames.Count == 0 || Selected is not { } s)
        {
            SelectedBulkSheetHint = "";
            IsSelectedBulkSheetMissing = false;
        }
        else if (!s.IsBulkSheetMissing && !string.IsNullOrWhiteSpace(s.MatchedBulkSheet))
        {
            IsSelectedBulkSheetMissing = false;
            SelectedBulkSheetHint = s.BulkSheetText.Contains("(chọn tay)", StringComparison.OrdinalIgnoreCase)
                ? $"Đang dùng sheet chọn tay \"{s.MatchedBulkSheet}\"."
                : $"Tự khớp với sheet \"{s.MatchedBulkSheet}\" (đã tự điền).";
        }
        else
        {
            IsSelectedBulkSheetMissing = true;
            SelectedBulkSheetHint = $"Không tìm thấy sheet trùng tên cho {s.DisplayName} — chọn tay trong ô trên hoặc đổi tên sheet.";
        }

        OnPropertyChanged(nameof(SelectedBulkSheetLabel));
        OnPropertyChanged(nameof(SelectedBulkSheet));
    }

    /// <summary>Cập nhật số shop đang tick (trong danh sách hiển thị), nhãn sheet khớp trên từng dòng shop và tự điền sheet khi chọn "Tự khớp sheet theo tên shop" (không đánh dấu bẩn form khi nạp).</summary>
    internal void RefreshBulkSelectionSummary()
    {
        var path = Settings.SharedWorkbookPath.Trim();
        var single = Settings.SharedSheetMode == SharedSheetMode.SingleSheet;
        var singleSheet = Settings.SharedSheet.Trim();
        var sheets = SharedSheetNames.ToList();

        var scope = CurrentExportScope();
        var tickedInScope = scope.Count(a => a.IsBulkSelected);
        var targets = ResolveBulkExportTargets();
        var targetSet = new HashSet<AccountForm>(targets);
        var usingSingleSelected = tickedInScope == 0 && targets.Count == 1;

        var matched = 0;
        var missing = new List<string>();
        var matchedPreview = new List<string>();

        var prevRefresh = _refreshingBulkSheet;
        _refreshingBulkSheet = true;
        try
        {
            foreach (var a in Accounts)
            {
                var isTarget = targetSet.Contains(a);
                if (path.Length == 0)
                {
                    a.MatchedBulkSheet = "";
                    a.BulkSheetText = "";
                    a.IsBulkSheetMissing = false;
                    continue;
                }
                if (single)
                {
                    a.MatchedBulkSheet = "";
                    a.BulkSheetText = singleSheet.Length > 0 ? $"sheet chung: {singleSheet}" : "chưa chọn sheet chung";
                    a.IsBulkSheetMissing = singleSheet.Length == 0;
                    if (isTarget && singleSheet.Length > 0) matched++;
                }
                else if (sheets.Count == 0)
                {
                    a.MatchedBulkSheet = "";
                    a.BulkSheetText = "";
                    a.IsBulkSheetMissing = false;
                }
                else
                {
                    var (hit, isManual, missingInput) = ResolveBulkSheetForShop(sheets, a);
                    if (hit is not null)
                    {
                        a.MatchedBulkSheet = hit;
                        a.BulkSheetText = isManual ? $"sheet: {hit} (chọn tay)" : $"sheet: {hit}";
                        a.IsBulkSheetMissing = false;
                        if (!isManual)
                        {
                            if (!string.Equals(a.Sheet, hit, StringComparison.Ordinal))
                            {
                                _silentEdits++;
                                try { a.Sheet = hit; }
                                finally { _silentEdits--; }
                            }
                            _autoFilledBulkSheets[a.Id] = hit;
                        }
                        if (isTarget)
                        {
                            matched++;
                            matchedPreview.Add(string.Equals(a.DisplayName, hit, StringComparison.OrdinalIgnoreCase)
                                ? hit
                                : $"{a.DisplayName} → {hit}");
                        }
                    }
                    else
                    {
                        a.MatchedBulkSheet = "";
                        if (!_manualBulkSheetShopIds.Contains(a.Id)
                            && _autoFilledBulkSheets.Remove(a.Id, out var staleAuto)
                            && string.Equals(a.Sheet.Trim(), staleAuto, StringComparison.OrdinalIgnoreCase))
                        {
                            _silentEdits++;
                            try { a.Sheet = ""; }
                            finally { _silentEdits--; }
                        }
                        a.BulkSheetText = !string.IsNullOrWhiteSpace(missingInput)
                            ? $"không thấy sheet \"{missingInput}\""
                            : "không thấy sheet khớp";
                        a.IsBulkSheetMissing = true;
                        if (isTarget) missing.Add(a.DisplayName);
                    }
                }
            }
        }
        finally
        {
            _refreshingBulkSheet = prevRefresh;
        }

        BulkSelectedCount = tickedInScope;

        if (path.Length == 0)
        {
            SharedMatchSummary = "";
            SharedMatchedPreview = "";
        }
        else if (single)
        {
            SharedMatchSummary = singleSheet.Length == 0
                ? "Chọn 1 sheet dùng chung để xuất."
                : targets.Count == 0
                    ? $"Dùng chung sheet \"{singleSheet}\" — chưa chọn shop nào."
                    : usingSingleSelected
                        ? $"Dùng sheet \"{singleSheet}\" cho shop đang chọn ({targets[0].DisplayName})."
                        : $"Dùng chung sheet \"{singleSheet}\" cho {targets.Count} shop đã tick.";
            SharedMatchedPreview = "";
        }
        else if (sheets.Count == 0)
        {
            SharedMatchSummary = "";
            SharedMatchedPreview = "";
        }
        else if (targets.Count == 0)
        {
            SharedMatchSummary = "Chưa chọn shop nào ở cột bên trái.";
            SharedMatchedPreview = "";
        }
        else if (usingSingleSelected)
        {
            SharedMatchSummary = missing.Count == 0
                ? $"Sẽ xuất shop đang chọn ({targets[0].DisplayName}) · sheet \"{targets[0].MatchedBulkSheet}\"."
                : $"Thiếu sheet khớp cho shop đang chọn ({targets[0].DisplayName}).";
            SharedMatchedPreview = "";
        }
        else
        {
            SharedMatchSummary = missing.Count == 0
                ? $"Khớp sheet cho cả {matched}/{targets.Count} shop đã tick."
                : $"Khớp {matched}/{targets.Count} shop · thiếu sheet ({missing.Count}): " +
                  string.Join(", ", missing.Take(5)) + (missing.Count > 5 ? "…" : "") + ".";
            SharedMatchedPreview = matchedPreview.Count == 0
                ? ""
                : "Sheet đã khớp: " + string.Join(", ", matchedPreview.Take(6))
                  + (matchedPreview.Count > 6 ? $"… (+{matchedPreview.Count - 6})" : "");
        }

        NotifySelectedBulkSheetChanged();
        OnPropertyChanged(nameof(ExportBulkButtonText));
        OnPropertyChanged(nameof(BulkSelectionCaption));
        ExportBulkCommand.NotifyCanExecuteChanged();
    }

    private string? HubShopNameOf(AccountForm a) =>
        LinkedShopId(a) is { } sid ? HubShops.FirstOrDefault(h => h.ShopId == sid)?.Info.Name : null;

    [RelayCommand]
    private void PickSharedWorkbook()
    {
        if (Prompts.PickWorkbook(Settings.SharedWorkbookPath) is { } path) Settings.SharedWorkbookPath = path;
    }

    [RelayCommand]
    private void AddSharedTemplates()
    {
        foreach (var path in Prompts.PickTemplates())
            if (!Settings.SharedTemplatePaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                Settings.SharedTemplatePaths.Add(path);
    }

    [RelayCommand]
    private void RemoveSharedTemplate(TemplateRow? row)
    {
        row ??= SelectedSharedTemplate;
        if (row is null) return;
        var i = Settings.SharedTemplatePaths.ToList().FindIndex(p => string.Equals(p, row.Path, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) Settings.SharedTemplatePaths.RemoveAt(i);
    }

    [RelayCommand]
    private void SelectAllBulkShops()
    {
        var scope = CurrentExportScope();
        var anyEnabled = scope.Any(a => a.Enabled);
        foreach (var a in scope) a.IsBulkSelected = !anyEnabled || a.Enabled;
        RefreshBulkSelectionSummary();
    }

    [RelayCommand]
    private void ClearBulkShops()
    {
        foreach (var a in CurrentExportScope()) a.IsBulkSelected = false;
        RefreshBulkSelectionSummary();
    }

    internal void ApplyExportedExcelStateToAccounts()
    {
        _exportedExcelShopIds.Clear();
        foreach (var id in _uiState.LoadExportedExcelShopIds())
            _exportedExcelShopIds.Add(id);
        foreach (var a in Accounts)
            a.IsExcelExported = _exportedExcelShopIds.Contains(a.Id);
    }

    internal void MarkShopExcelExported(AccountForm f, bool exported)
    {
        if (exported) _exportedExcelShopIds.Add(f.Id);
        else _exportedExcelShopIds.Remove(f.Id);
        f.IsExcelExported = exported;
        _uiState.SetExportedExcelShopId(f.Id, exported);
    }

    [RelayCommand]
    private void ToggleShopExcelExported(AccountForm? shop)
    {
        if (shop is null) return;
        MarkShopExcelExported(shop, !shop.IsExcelExported);
    }

    [RelayCommand]
    private void ResetExcelExported()
    {
        _exportedExcelShopIds.Clear();
        foreach (var a in Accounts) a.IsExcelExported = false;
        _uiState.ClearExportedExcelShopIds();
    }

    private bool CanExportBulk() =>
        (BulkSelectedCount > 0 || SelectedInExportScope() is not null) && !IsExporting && !IsClearing && !IsDeletingSources;

    /// <summary>Xuất file xlsx cho các shop đang chọn (1 shop đang mở nếu chưa tick, hoặc tất cả shop đang tick trong danh sách hiển thị).</summary>
    [RelayCommand(CanExecute = nameof(CanExportBulk))]
    private Task ExportBulkAsync()
    {
        if (!CanExportBulk()) return Task.CompletedTask;
        _exportTask = RunBulkExportAsync();
        return _exportTask;
    }

    private async Task RunBulkExportAsync()
    {
        if (_shuttingDown) return;
        var targets = ResolveBulkExportTargets();
        if (targets.Count == 0)
        {
            ExportStatus = "Chưa chọn shop nào để xuất.";
            return;
        }
        var workbookPath = Settings.SharedWorkbookPath.Trim();
        if (workbookPath.Length == 0)
        {
            ExportStatus = "Không xuất — chưa chọn file Excel gốc.";
            return;
        }
        var sharedTemplates = Settings.SharedTemplatePaths
            .Select(p => p?.Trim() ?? "").Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (sharedTemplates.Count == 0)
        {
            ExportStatus = "Không xuất — chưa chọn file mẫu mass upload.";
            return;
        }
        var singleMode = Settings.SharedSheetMode == SharedSheetMode.SingleSheet;
        var singleSheet = Settings.SharedSheet.Trim();
        if (singleMode && singleSheet.Length == 0)
        {
            ExportStatus = "Không xuất — chưa chọn sheet dùng chung.";
            return;
        }
        if (!TryParseOptionalRow(Settings.SharedFromRow, "từ dòng", out var fromRow, out var rowErr)
            || !TryParseOptionalRow(Settings.SharedToRow, "đến dòng", out var toRow, out rowErr))
        {
            ExportStatus = "Không xuất — " + rowErr;
            Log(ExportStatus);
            return;
        }
        if (toRow > 0 && fromRow > 0 && toRow < fromRow)
        {
            ExportStatus = $"Không xuất — dải dòng sai: đến dòng {toRow} < từ dòng {fromRow}.";
            Log(ExportStatus);
            return;
        }
        if (_export.HubProblem is { } hub)
        {
            Log(hub);
            ExportStatus = hub;
            return;
        }

        var settings = SellerFormMapper.ToSettings(Settings, _loaded.Settings, []);
        if (string.IsNullOrWhiteSpace(settings.ExportDirectory))
        {
            ExportStatus = "Không xuất — chưa chọn thư mục xuất file (tab Cấu hình).";
            return;
        }
        if (string.IsNullOrWhiteSpace(settings.SizeChartImagePath))
        {
            ExportStatus = "Không xuất — chưa chọn ảnh bảng size (tab Cấu hình).";
            return;
        }
        var exportExisting = ExportExistingOnShopee;
        if (exportExisting)
        {
            ExportExistingOnShopee = false;
            if (!ConfirmUnlessShutdown(yesDefault: false, "Xuất cả SP đã có trên Shopee?",
                    $"Đang tick \"Xuất cả SP đã có trên Shopee\" cho {targets.Count} shop đã chọn.\n\n" +
                    "Xuất cả thì các SP đã có trên Shopee sẽ bị ĐĂNG TRÙNG. Vẫn xuất?"))
            {
                ExportStatus = "Không xuất — bỏ tick \"Xuất cả SP đã có trên Shopee\".";
                Log(ExportStatus);
                return;
            }
            Log($"Xác nhận xuất hàng loạt cả SP đã có trên Shopee ({targets.Count} shop).");
        }

        if (_shuttingDown)
        {
            ExportStatus = "Không xuất — app đang đóng.";
            return;
        }

        IsExporting = true;
        ExportResultText = "";
        ExportPercent = 0;
        ExportStepText = "Chuẩn bị";
        ExportStatus = $"Chuẩn bị xuất hàng loạt cho {targets.Count} shop…";
        Log($"══ Xuất hàng loạt ({targets.Count} shop) · nguồn: {Path.GetFileName(workbookPath)} · {sharedTemplates.Count} file mẫu chung ══");
        _exportCts = new CancellationTokenSource();
        var ct = _exportCts.Token;
        var run = new object();
        _exportRun = run;

        var reportLines = new List<string>();
        var totalExported = 0;
        var totalFiles = 0;
        var okShops = 0;
        var skippedShops = 0;
        var failedShops = 0;
        bool? allowStale = null;
        bool? allowUnsynced = null;
        var cancelled = false;
        var finishedLoop = false;
        var processed = 0;

        try
        {
            // 1. Xác định sheet cho từng shop
            IReadOnlyList<string> workbookSheets = [];
            if (!singleMode)
            {
                ExportStatus = $"Đang đọc danh sách sheet của {Path.GetFileName(workbookPath)}…";
                try { workbookSheets = await _export.ListSheetsAsync(workbookPath, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _exportRun = null;
                    ExportStatus = $"Không xuất — không đọc được danh sách sheet của file nguồn: {ex.Message}";
                    Log(ExportStatus);
                    return;
                }
                if (ReferenceEquals(_exportRun, run))
                {
                    ReplaceSharedSheetNames(workbookSheets);
                    SharedSheetStatus = workbookSheets.Count == 0 ? "File không có sheet nào." : $"{workbookSheets.Count} sheet.";
                    RefreshBulkSelectionSummary();
                }
            }

            var plan = new List<(AccountForm Form, string Sheet)>();
            foreach (var f in targets)
            {
                var sheet = singleMode
                    ? singleSheet
                    : ResolveBulkSheetForShop(workbookSheets, f).Sheet;
                if (sheet is null)
                {
                    skippedShops++;
                    var line = $"[Bỏ qua] {f.DisplayName}: không tìm thấy sheet trùng tên trong {Path.GetFileName(workbookPath)}.";
                    reportLines.Add(line);
                    Log(line);
                    continue;
                }
                plan.Add((f, sheet));
            }

            if (plan.Count == 0)
            {
                _exportRun = null;
                ExportPercent = 100;
                ExportStepText = "Xong";
                ExportStatus = $"Không có shop nào khớp sheet trong {Path.GetFileName(workbookPath)} (bỏ qua {skippedShops}/{targets.Count} shop).";
                ExportResultText = string.Join(Environment.NewLine, reportLines);
                return;
            }

            // 2. Mở file Excel gốc ĐÚNG 1 LẦN để đọc sẵn tất cả các sheet cần thiết (tránh mở lại file vài chục MB cho từng shop).
            var distinctSheets = plan.Select(p => p.Sheet).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            ExportStatus = $"Đang đọc {distinctSheets.Count} sheet từ {Path.GetFileName(workbookPath)}…";
            ExportStepText = "Đọc nguồn";
            ExportPercent = 2;
            IReadOnlyDictionary<string, ExportSourceReadResult> preloaded;
            try { preloaded = await _export.ReadSourcesBatchAsync(workbookPath, distinctSheets, fromRow, toRow, AllowDuplicateLinks, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _exportRun = null;
                ExportStatus = $"Không xuất — không đọc được file nguồn: {ex.Message}";
                Log(ExportStatus);
                return;
            }

            // Chống trùng tiền tố tên file nếu 2 shop cùng tên hiển thị.
            var safeCounts = plan.GroupBy(p => MassUploadExporter.SafeFileName(p.Form.Label, ShopKeyOf(p.Form.ImageKey, p.Form.Id)), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            // 3. Chạy lần lượt từng shop (mỗi shop 1 batchId, 1 ImageKey MD5 riêng, 1 chống trùng riêng).
            for (var i = 0; i < plan.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (f, sheet) = plan[i];
                var shopIndex = i;
                processed = i;

                var parseErrors = new List<string>();
                var account = SellerFormMapper.ToAccount(f, parseErrors);
                foreach (var e in account.Defaults.Validate()) parseErrors.Add($"{f.DisplayName}: {e}");
                if (parseErrors.Count > 0)
                {
                    failedShops++;
                    var line = $"[Lỗi] {f.DisplayName}: {parseErrors[0]}";
                    reportLines.Add(line);
                    Log(line);
                    continue;
                }

                ExportSource? preloadedSource = null;
                if (preloaded.TryGetValue(sheet, out var readRes))
                {
                    if (readRes.Error is { } sheetErr)
                    {
                        failedShops++;
                        var line = $"[Lỗi] {f.DisplayName} (sheet {sheet}): {sheetErr}";
                        reportLines.Add(line);
                        Log(line);
                        continue;
                    }
                    preloadedSource = readRes.Source;
                }

                var shopKey = ShopKeyOf(account.ImageKey, account.Id);
                var safeName = MassUploadExporter.SafeFileName(account.Label, shopKey);
                var effectiveLabel = safeCounts.TryGetValue(safeName, out var cnt) && cnt > 1
                    ? $"{(string.IsNullOrWhiteSpace(account.Label) ? account.Id : account.Label.Trim())}-{account.Id}"
                    : account.Label;

                var batchId = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
                var request = new MassUploadExportRequest(
                    batchId, shopKey, effectiveLabel, workbookPath, sheet, fromRow, toRow,
                    sharedTemplates, settings.SizeChartImagePath ?? "", account.Defaults, settings.ExportDirectory ?? "",
                    AllowTemplateShopChange: true,
                    MissingHubImages: Settings.SkipMissingHubImages ? MissingHubImagePolicy.SkipProduct : MissingHubImagePolicy.DownloadFromCdn,
                    ShopeeShopId: account.ShopeeShopId,
                    ExportExistingOnShopee: exportExisting,
                    ShopKeysOfShopeeShop: account.ShopeeShopId is { } linked
                        ? Accounts.Where(a => LinkedShopId(a) == linked).Select(a => ShopKeyOf(a.ImageKey, a.Id)).ToList()
                        : null,
                    AllowTemplateShopeeShopMismatch: true,
                    DropOutOfStock: DropOutOfStock,
                    ReplaceLedgerBatches: true,
                    IgnoreTemplateShopId: true,
                    PreloadedSource: preloadedSource,
                    AllowDuplicateLinks: AllowDuplicateLinks);

                Log($"── [{i + 1}/{plan.Count}] {f.DisplayName} ({f.Id}) · sheet \"{sheet}\" ──");
                ExportStatus = $"[{i + 1}/{plan.Count}] Đang xuất cho {f.DisplayName} (sheet {sheet})…";
                ExportStepText = $"Shop {i + 1}/{plan.Count}";
                ExportPercent = Math.Max(ExportPercent, 5d + 95d * i / plan.Count);

                var shopProgress = new Progress<ExportProgress>(p =>
                {
                    if (!ReferenceEquals(_exportRun, run)) return;
                    var shopPct = ProgressPercentOf(p);
                    ExportPercent = 5d + 95d * (shopIndex + shopPct / 100d) / plan.Count;
                    ExportStepText = $"Shop {shopIndex + 1}/{plan.Count} · {StepName(p.Step)}" + (p.Total > 0 ? $" {p.Done}/{p.Total}" : "");
                    ExportStatus = $"[{shopIndex + 1}/{plan.Count}] {f.DisplayName}: {p.Message}";
                });

                try
                {
                    MassUploadExportResult? result = null;
                    var attempt = request;
                    while (true)
                    {
                        try
                        {
                            result = await _export.ExportAsync(attempt, shopProgress, ct);
                            break;
                        }
                        catch (ShopeeShopNotReadyException notReady) when (!attempt.AllowUnsyncedShopee)
                        {
                            ct.ThrowIfCancellationRequested();
                            bool proceed;
                            if (notReady.Kind == ShopeeShopNotReadyKind.Stale)
                            {
                                allowStale ??= ConfirmUnlessShutdown(yesDefault: true, "Đồng bộ shop hơi cũ",
                                    $"{f.DisplayName}: {notReady.Message}\n\nÁp dụng \"Xuất tiếp\" cho TẤT CẢ shop đồng bộ cũ trong đợt này?");
                                proceed = allowStale.Value;
                            }
                            else
                            {
                                allowUnsynced ??= ConfirmUnlessShutdown(yesDefault: false, "Shop chưa gắn / chưa đồng bộ",
                                    $"{f.DisplayName}: {notReady.Message}\n\n" +
                                    "Có = xuất tiếp (KHÔNG chống trùng với SP trên Shopee) cho các shop chưa sẵn sàng trong đợt này.\n" +
                                    "Không = bỏ qua các shop chưa sẵn sàng, tiếp tục xuất các shop còn lại.");
                                proceed = allowUnsynced.Value;
                            }
                            if (!proceed)
                            {
                                skippedShops++;
                                var line = $"[Bỏ qua] {f.DisplayName}: {notReady.Message}";
                                reportLines.Add(line);
                                Log(line);
                                break;
                            }
                            attempt = attempt with { AllowUnsyncedShopee = true };
                        }
                    }

                    if (result is null) continue;
                    okShops++;
                    totalExported += result.ExportedItems;
                    totalFiles += result.Files.Count;
                    if (result.Files.Count > 0) MarkShopExcelExported(f, true);

                    var shopSummary = FormatBulkShopLine(f.DisplayName, sheet, result);
                    reportLines.Add(shopSummary);
                    foreach (var file in result.Files) reportLines.Add("   File: " + file);
                    Log(shopSummary);
                    foreach (var file in result.Files) Log("  File: " + file);
                    if (result.MissingTemplates.Count > 0)
                    {
                        var miss = "   Thiếu mẫu ngành: " + string.Join(", ", result.MissingTemplates.Select(m => $"{m.TopCategoryId} ({m.Items.Count} SP)"));
                        reportLines.Add(miss);
                        Log(miss);
                    }
                    ExportResultText = string.Join(Environment.NewLine, reportLines);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (ShopeeDuplicateCheckException dup)
                {
                    failedShops++;
                    var line = $"[Lỗi] {f.DisplayName}: {dup.Message}";
                    reportLines.Add(line);
                    Log(line);
                    ExportResultText = string.Join(Environment.NewLine, reportLines);
                }
                catch (MassUploadExportException ex)
                {
                    failedShops++;
                    var line = $"[Lỗi] {f.DisplayName}: {ex.Message}";
                    reportLines.Add(line);
                    Log(line);
                    ExportResultText = string.Join(Environment.NewLine, reportLines);
                }
                catch (Exception ex)
                {
                    failedShops++;
                    var line = $"[Lỗi] {f.DisplayName}: {ex.Message}";
                    reportLines.Add(line);
                    Log($"Lỗi khi xuất {f.DisplayName} ({batchId}): {ex}");
                    ExportResultText = string.Join(Environment.NewLine, reportLines);
                }
            }
            processed = plan.Count;
            finishedLoop = true;
        }
        catch (OperationCanceledException) when (_exportCts.IsCancellationRequested)
        {
            cancelled = true;
            _exportRun = null;
            ExportStepText = "Đã huỷ";
            ExportStatus = $"Đã huỷ xuất hàng loạt (xong {okShops}/{targets.Count} shop · {totalExported} SP · {totalFiles} file).";
            reportLines.Add($"[Đã huỷ] Dừng sau {processed} shop.");
            ExportResultText = string.Join(Environment.NewLine, reportLines);
            Log(ExportStatus);
        }
        finally
        {
            _exportRun = null;
            if (finishedLoop && !cancelled)
            {
                ExportPercent = 100;
                ExportStepText = "Xong";
                ExportStatus = $"Xuất hàng loạt xong: {okShops}/{targets.Count} shop · {totalExported} SP · {totalFiles} file" +
                               (skippedShops > 0 ? $" · bỏ qua {skippedShops}" : "") +
                               (failedShops > 0 ? $" · lỗi {failedShops}" : "") + ".";
                ExportResultText = string.Join(Environment.NewLine, reportLines);
                Log($"══ {ExportStatus} ══");
            }
            if (totalFiles > 0 && !string.IsNullOrWhiteSpace(settings.ExportDirectory))
            {
                LastExportFolder = settings.ExportDirectory;
                if (!cancelled && !_shuttingDown) Prompts.OpenFolder(settings.ExportDirectory);
            }
            _exportCts.Dispose();
            _exportCts = null;
            IsExporting = false;
            await LoadBatchesAsync();
        }
    }

    internal static string FormatBulkShopLine(string shopName, string sheet, MassUploadExportResult r) =>
        $"[OK] {shopName} (sheet {sheet}): {r.ExportedItems} SP · {r.Files.Count} file" +
        (r.AlreadyOnShopee is { Count: > 0 } dup ? $" · đã có {dup.Count}" : "") +
        (r.NotHarvested.Count > 0 ? $" · chưa cào {r.NotHarvested.Count}" : "") +
        (r.MissingTemplates.Count > 0 ? $" · thiếu mẫu {r.MissingTemplates.Sum(m => m.Items.Count)}" : "") +
        (r.ImageSkipped.Count > 0 ? $" · lỗi ảnh {r.ImageSkipped.Count}" : "") +
        (r.Skipped.Count > 0 ? $" · bỏ khác {r.Skipped.Count}" : "") +
        (r.NeedsFix.Count > 0 ? $" · thiếu thuộc tính {r.NeedsFix.Count}" : "");

    private static bool TryParseOptionalRow(string? text, string label, out int value, out string error)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) { value = 0; error = ""; return true; }
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0)
        {
            error = "";
            return true;
        }
        value = 0;
        error = $"{label} '{t}' phải là số nguyên ≥ 0.";
        return false;
    }

    private static double ProgressPercentOf(ExportProgress p)
    {
        var (lo, hi) = p.Step switch
        {
            ExportStep.Prepare => (0d, 5d),
            ExportStep.ReadSource => (5d, 10d),
            ExportStep.FetchHub => (10d, 20d),
            ExportStep.Images => (20d, 85d),
            ExportStep.Write => (85d, 100d),
            _ => (100d, 100d),
        };
        return p.Total > 0 ? lo + (hi - lo) * Math.Clamp((double)p.Done / p.Total, 0, 1) : lo;
    }
}
