using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Images;
using Shopee.Upload.Forms;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>Một file mẫu của shop đang chọn, kèm mô tả đọc từ file (loại / ngành / shop) hoặc lỗi.</summary>
public sealed partial class TemplateRow(string path) : ObservableObject
{
    public string Path { get; } = path;

    public string FileName => System.IO.Path.GetFileName(Path);

    [ObservableProperty] private string _info = "đang đọc…";
}

/// <summary>Một lượt xuất trong danh sách "Ảnh tạm theo lượt".</summary>
public sealed class BatchRow(ExportBatchInfo info)
{
    public ExportBatchInfo Info { get; } = info;

    public string BatchId => Info.BatchId;

    public string When => Info.CreatedAt.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);

    public string Shop => string.IsNullOrWhiteSpace(Info.ShopLabel) ? Info.ShopKey : Info.ShopLabel;

    public int Images => Info.Images;

    public string State => Info.State switch
    {
        ExportBatchState.Done => $"xong · {Info.Products} SP · {Info.Files} file",
        ExportBatchState.Cancelled => "đã huỷ",
        ExportBatchState.Failed => "lỗi",
        ExportBatchState.Running => "đang chạy",
        _ => Info.State,
    };

    public bool Cleared => Info.ClearedAt is not null;

    public string ClearedText => Cleared ? "rồi" : "chưa";

    /// <summary>Hạn THẬT của lượt (ảnh sớm hết hạn nhất trên Hub mà file trỏ tới) — <see cref="ExportBatchInfo.ExpiresAt"/>.</summary>
    public string Expiry => ExpiryText(Info, DateTimeOffset.Now);

    internal static string ExpiryText(ExportBatchInfo info, DateTimeOffset now)
    {
        if (info.HubSourcesDeletedAt is { } gone)
            return $"ảnh gốc trên Hub đã xoá lúc {Short(gone)} — file của lượt này sẽ hỏng ảnh nếu chưa đẩy";
        if (info.ClearedAt is not null) return "";
        if (info.ExpiresAt is null && info.HubImages > 0)
        {
            // GĐ9: mọi ảnh SP là link kho ảnh gốc Hub (không hạn); chỉ ảnh bảng size nằm kho tạm có hạn.
            var size = info.SizeChartExpiresAt is not { } se ? ""
                : se <= now ? " · ảnh bảng size trên Hub đã hết hạn — xuất lại"
                : $" · ảnh bảng size: đẩy lên Shopee trước {Short(se)}";
            return "không hạn (ảnh SP nằm trên Hub)" + size;
        }
        if (info.ExpiresAt is not { } at) return info.State == ExportBatchState.Done ? "chưa rõ hạn ảnh" : "";
        return at <= now
            ? "ảnh trên Hub đã hết hạn — đừng đẩy file này nữa, xuất lại"
            : $"đẩy lên Shopee trước {Short(at)}";
    }

    internal static string Short(DateTimeOffset at) => at.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>
/// GĐ8 — panel "Xuất xlsx" của shop đang chọn: nguồn (file Excel + sheet + dải dòng), file mẫu, ảnh bảng size, thư mục ra, nút Xuất
/// (tiến trình + Huỷ), kết quả; và danh sách lượt với nút "Xoá ảnh tạm của lượt". Lượt xuất chạy theo giá trị ĐANG TRÊN FORM (chưa cần
/// lưu), như nút mở Brave. App không truy cập Shopee.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Hạn ảnh trên kho ảnh Hub (ngày).</summary>
    internal const int HubImageDays = 7;

    internal const string ClearWarning =
        "Chỉ xoá SAU KHI đã đẩy file của lượt này lên Shopee và Shopee báo thành công (Shopee đã lưu ảnh về kho của họ). Xoá trước thì " +
        "Shopee không tải được ảnh. Phải đẩy file lên Shopee trước hạn của lượt (hiện dưới bảng) — quá hạn Hub tự xoá ảnh.";

    private IExportService _export = DisabledExportService.Instance;
    private IExportPrompts? _exportPrompts;
    private CancellationTokenSource? _exportCts;
    private Task? _exportTask;

    /// <summary>Lượt xuất đang nhận báo tiến độ; null = không lượt nào (báo tới muộn bị bỏ).</summary>
    private object? _exportRun;

    public ObservableCollection<string> SheetNames { get; } = [];

    public ObservableCollection<TemplateRow> Templates { get; } = [];

    public ObservableCollection<BatchRow> Batches { get; } = [];

    [ObservableProperty] private TemplateRow? _selectedTemplate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearBatchCommand), nameof(MarkBatchNotPushedCommand))]
    private BatchRow? _selectedBatch;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand), nameof(ExportBulkCommand), nameof(CancelExportCommand), nameof(ClearBatchCommand),
        nameof(ClearAllBatchesCommand), nameof(DeleteAllSourceImagesCommand), nameof(MarkBatchNotPushedCommand))]
    private bool _isExporting;



    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand), nameof(ExportBulkCommand), nameof(ClearBatchCommand), nameof(ClearAllBatchesCommand))]
    private bool _isClearing;

    [ObservableProperty] private string _exportStatus = "Chọn shop, file Excel nguồn, sheet và file mẫu rồi bấm Xuất xlsx.";

    /// <summary>(GĐ10) Ô "Xuất cả SP đã có trên Shopee" — mặc định tắt (bỏ SP đã có trên shop / đã xuất). Không lưu; tự bỏ tick sau mỗi lượt
    /// xuất và mỗi khi đổi shop; bấm Xuất lúc đang tick thì đếm trước số SP trùng rồi hỏi lại.</summary>
    [ObservableProperty] private bool _exportExistingOnShopee;

    /// <summary>Ô "Bỏ SP / phân loại hết hàng" — mặc định TẮT. Không lưu; KHÔNG tự đổi sau mỗi lượt
    /// xuất hay khi đổi shop (khác <see cref="ExportExistingOnShopee"/>). Bật khi cần bỏ SP / phân loại hết hàng theo <c>has_stock</c> lúc cào.</summary>
    [ObservableProperty] private bool _dropOutOfStock;

    /// <summary>Ô "Xuất dòng trùng link" — mặc định BẬT: giữ mọi dòng cùng link nguồn (nếu trùng SKU thì tự gắn thêm 1 chữ cái)
    /// và đổi MD5 ảnh riêng từng dòng/SKU. Không lưu; KHÔNG tự đổi sau mỗi lượt xuất hay khi đổi shop.</summary>
    [ObservableProperty] private bool _allowDuplicateLinks = true;
    [ObservableProperty] private string _exportStepText = "";
    [ObservableProperty] private double _exportPercent;
    [ObservableProperty] private string _exportResultText = "";
    [ObservableProperty] private string _sheetStatus = "";

    /// <summary>Thư mục của lượt xuất xong gần nhất (nút "Mở thư mục").</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenExportFolderCommand))]
    private string? _lastExportFolder;

    public string ClearWarningText => ClearWarning;

    private void InitExport(IExportService? export, IExportPrompts? prompts)
    {
        _export = export ?? DisabledExportService.Instance;
        _exportPrompts = prompts;
        _ = LoadBatchesAsync();
        _ = RefreshHubStorageAsync();
    }

    private IExportPrompts Prompts => _exportPrompts ??= new WpfExportPrompts();

    // ─────────────── shop đang chọn: sheet + mẫu ───────────────

    private AccountForm? _watched;

    partial void OnSelectedChanged(AccountForm? value)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnSelectedPropertyChanged;
            _watched.TemplatePaths.CollectionChanged -= OnSelectedTemplatesChanged;
        }
        _watched = value;
        if (value is not null)
        {
            value.PropertyChanged += OnSelectedPropertyChanged;
            value.TemplatePaths.CollectionChanged += OnSelectedTemplatesChanged;
        }
        RebuildTemplates();
        _ = LoadSheetsAsync();
        OnShopeeSelectedChanged();
        RefreshBulkSelectionSummary();
        ExportExistingOnShopee = false;
        ExportCommand.NotifyCanExecuteChanged();
        PickWorkbookCommand.NotifyCanExecuteChanged();
        AddTemplatesCommand.NotifyCanExecuteChanged();
        FollowSelected(value);                               // màn Đồng bộ: dòng tương ứng + shop Hub đổi theo
    }

    private void OnSelectedPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AccountForm.WorkbookPath)) _ = LoadSheetsAsync();
        // shop_id đổi: xử lý chung ở OnAccountPropertyChanged (mọi shop trong danh sách, không riêng shop đang chọn).
    }

    private void OnSelectedTemplatesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        RebuildTemplates();

    private void RebuildTemplates()
    {
        Templates.Clear();
        foreach (var path in Selected?.TemplatePaths ?? [])
        {
            var row = new TemplateRow(path);
            Templates.Add(row);
            _ = DescribeAsync(row);
        }
    }

    private async Task DescribeAsync(TemplateRow row)
    {
        string info;
        try { info = await _export.DescribeTemplateAsync(row.Path); }
        catch (Exception ex) { info = "lỗi: " + ex.Message; }
        _ui(() => row.Info = info);
    }

    private int _sheetLoad;

    /// <summary>Đọc danh sách sheet của file Excel nguồn (shop đang chọn). Đọc lỗi → báo dưới ô, danh sách rỗng (vẫn gõ tay được).</summary>
    internal async Task LoadSheetsAsync()
    {
        var mine = ++_sheetLoad;
        var path = Selected?.WorkbookPath?.Trim() ?? "";
        SheetNames.Clear();
        if (path.Length == 0) { SheetStatus = ""; return; }
        if (!File.Exists(path)) { SheetStatus = "Không thấy file."; return; }
        SheetStatus = "Đang đọc sheet…";
        IReadOnlyList<string> names;
        try { names = await _export.ListSheetsAsync(path); }
        catch (Exception ex)
        {
            if (mine == _sheetLoad) SheetStatus = $"Không đọc được sheet: {ex.Message}";
            return;
        }
        if (mine != _sheetLoad) return;
        foreach (var n in names) SheetNames.Add(n);
        SheetStatus = names.Count == 0 ? "File không có sheet nào." : $"{names.Count} sheet.";
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private void PickWorkbook()
    {
        if (Selected is not { } f) return;
        if (Prompts.PickWorkbook(f.WorkbookPath) is { } path) f.WorkbookPath = path;
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private void AddTemplates()
    {
        if (Selected is not { } f) return;
        foreach (var path in Prompts.PickTemplates())
            if (!f.TemplatePaths.Contains(path, StringComparer.OrdinalIgnoreCase)) f.TemplatePaths.Add(path);
    }

    [RelayCommand]
    private void RemoveTemplate(TemplateRow? row)
    {
        row ??= SelectedTemplate;
        if (Selected is not { } f || row is null) return;
        var i = f.TemplatePaths.ToList().FindIndex(p => string.Equals(p, row.Path, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) f.TemplatePaths.RemoveAt(i);
    }

    [RelayCommand]
    private void PickSizeChart()
    {
        if (Prompts.PickImage(Settings.SizeChartImagePath) is { } path) Settings.SizeChartImagePath = path;
    }

    [RelayCommand]
    private void PickExportFolder()
    {
        if (Prompts.PickFolder(Settings.ExportDirectory) is { } path) Settings.ExportDirectory = path;
    }

    // ─────────────── xuất ───────────────

    private bool CanExport() => Selected is not null && !IsExporting && !IsClearing && !IsDeletingSources;

    /// <summary>Xuất xlsx cho shop đang chọn theo giá trị ĐANG TRÊN FORM. Ô nhập sai của shop → không chạy, báo lý do.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportAsync()
    {
        if (Selected is not { } f || IsExporting || IsClearing) return Task.CompletedTask;
        _exportTask = RunExportAsync(f);
        return _exportTask;
    }

    /// <summary>Hỏi Có/Không nhưng KHÔNG mở hộp thoại khi app đang đóng (<see cref="ShutdownAsync"/> bơm UI lúc chờ lượt xuất dừng — một hộp thoại bật lên ở đó là chặn thoát / hiện sau khi cửa sổ biến mất):
    /// đang đóng thì lấy lối an toàn không tương tác = KHÔNG (dừng, không xuất, không gỡ sổ, không xoá file).</summary>
    private bool ConfirmUnlessShutdown(bool yesDefault, string title, string message)
    {
        if (_shuttingDown) return false;
        return yesDefault ? Prompts.ConfirmDefaultYes(title, message) : Prompts.Confirm(title, message);
    }

    private async Task RunExportAsync(AccountForm f)
    {
        if (_shuttingDown) return;
        var parseErrors = new List<string>();
        var account = SellerFormMapper.ToAccount(f, parseErrors);
        var settings = SellerFormMapper.ToSettings(Settings, _loaded.Settings, []);
        Log($"── {f.DisplayName} ({f.Id}): xuất xlsx ──");
        foreach (var e in account.Defaults.Validate()) parseErrors.Add($"{f.DisplayName}: {e}");
        if (parseErrors.Count > 0)
        {
            Log(parseErrors.Select(e => "Lỗi: " + e));
            ExportStatus = $"Không xuất — {parseErrors[0]}";
            return;
        }
        if (_export.HubProblem is { } hub)
        {
            Log(hub);
            ExportStatus = hub;
            return;
        }

        var batchId = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        // shopKey = khoá ảnh của shop (GĐ9, ngẫu nhiên 128-bit, không đổi) — không dùng Id seller-N (chỉ duy nhất trên một máy).
        var request = new MassUploadExportRequest(batchId, ShopKeyOf(account.ImageKey, account.Id), account.Label, account.Source.WorkbookPath ?? "",
            account.Source.Sheet, account.Source.FromRow, account.Source.ToRow, account.TemplatePaths ?? [],
            settings.SizeChartImagePath ?? "", account.Defaults, settings.ExportDirectory ?? "",
            MissingHubImages: Settings.SkipMissingHubImages ? MissingHubImagePolicy.SkipProduct : MissingHubImagePolicy.DownloadFromCdn,
            ShopeeShopId: account.ShopeeShopId, ExportExistingOnShopee: ExportExistingOnShopee, DropOutOfStock: DropOutOfStock,
            ShopKeysOfShopeeShop: account.ShopeeShopId is { } linked
                ? Accounts.Where(a => LinkedShopId(a) == linked).Select(a => ShopKeyOf(a.ImageKey, a.Id)).ToList()
                : null,
            AllowDuplicateLinks: AllowDuplicateLinks);

        // GĐ10: tick "Xuất cả SP đã có trên Shopee" → đếm trước số SP sẽ trùng (Hub + sổ) rồi hỏi lại, mặc định "Không". Ô tự bỏ tick
        // NGAY tại đây — chỉ áp cho đúng lượt này, dù xuất hay không (lượt sau phải tick lại).
        if (request.ExportExistingOnShopee)
        {
            ExportExistingOnShopee = false;
            ShopeeExistingPreview preview;
            try { preview = await _export.CountExistingOnShopeeAsync(request); }
            catch (Exception ex)
            {
                ExportStatus = "Không xuất — không đếm được SP đã có trên Shopee: " + ex.Message;
                Log(ExportStatus);
                return;
            }
            // Hub lỗi: con số chỉ theo sổ của máy này, số trùng thật CHƯA BIẾT — vẫn phải hỏi dù đếm ra 0.
            if ((preview.Count > 0 || preview.HubError is not null) && !ConfirmUnlessShutdown(yesDefault: false, "Xuất cả SP đã có trên Shopee?",
                    preview.HubError is { } he
                        ? $"Đang tick \"Xuất cả SP đã có trên Shopee\" nhưng KHÔNG kiểm được với Hub ({he}) — số SP trùng thật chưa biết " +
                          $"(sổ của máy này: {preview.Count}/{preview.SourceItems} SP đã xuất trước).\n\nXuất cả thì SP đã có trên Shopee sẽ " +
                          "ĐĂNG TRÙNG. Vẫn xuất?"
                        : $"Đang tick \"Xuất cả SP đã có trên Shopee\": {preview.Count}/{preview.SourceItems} SP trong dải dòng ĐÃ CÓ trên Shopee hoặc " +
                          $"đã xuất ở lượt trước (chưa thấy trên Shopee).\n\nXuất cả {preview.Count} SP này thì đẩy lên Shopee sẽ ĐĂNG TRÙNG. Vẫn xuất?"))
            {
                ExportStatus = $"Không xuất — bỏ tick \"Xuất cả SP đã có trên Shopee\" ({preview.Count} SP đã có).";
                Log(ExportStatus);
                return;
            }
            Log($"Xác nhận xuất cả {preview.Count} SP đã có trên Shopee ({batchId}).");
        }

        if (_shuttingDown)   // đang đóng (đã qua các câu hỏi ở trên mà shutdown chen vào) → không bắt đầu lượt xuất mới
        {
            ExportStatus = "Không xuất — app đang đóng.";
            return;
        }
        IsExporting = true;
        ExportResultText = "";
        ExportPercent = 0;
        ExportStatus = $"Đang xuất cho {f.DisplayName}…";
        _exportCts = new CancellationTokenSource();
        // Báo tiến độ tới muộn (đã xếp hàng từ luồng nền trước khi lượt kết thúc) không được đè trạng thái kết quả / "Đã huỷ".
        var run = new object();
        _exportRun = run;
        var progress = new Progress<ExportProgress>(p => { if (ReferenceEquals(_exportRun, run)) OnExportProgress(p); });
        var ledgerWarnings = new List<string>();   // file cũ không xoá được khi user chọn "Xuất lại" (hiện kèm kết quả)
        try
        {
            MassUploadExportResult result;
            var attempt = request;
            while (true)
            {
                try
                {
                    result = await _export.ExportAsync(attempt, progress, _exportCts.Token);
                    break;
                }
                catch (TemplateShopChangedException changed) when (!attempt.AllowTemplateShopChange)
                {
                    _exportCts!.Token.ThrowIfCancellationRequested();   // đã huỷ / đang đóng → không hỏi gì thêm, rơi xuống nhánh "Đã huỷ"
                    // Mẫu có shop_id khác lần trước: chưa làm gì — hỏi, đồng ý thì chạy lại (cùng mã lượt, lượt chưa được tạo).
                    if (!ConfirmUnlessShutdown(yesDefault: false, "Mẫu của shop khác?", $"{changed.Message}\n\nCó thể đã chọn nhầm file mẫu tải từ shop khác. " +
                                         "Vẫn xuất bằng mẫu này?"))
                    {
                        _exportRun = null;
                        ExportStatus = $"Không xuất — {changed.Message} Chọn lại file mẫu của đúng shop.";
                        Log($"Không xuất ({batchId}): {changed.Message}");
                        return;
                    }
                    Log($"Xác nhận dùng mẫu shop_id {changed.TemplateShopId} (lần trước {changed.PreviousShopId}).");
                    attempt = attempt with { AllowTemplateShopChange = true };
                }
                catch (TemplateShopeeShopMismatchException mismatch) when (!attempt.AllowTemplateShopeeShopMismatch)
                {
                    _exportCts!.Token.ThrowIfCancellationRequested();   // đã huỷ / đang đóng → không hỏi gì thêm, rơi xuống nhánh "Đã huỷ"
                    // GĐ10: ô D2 của mẫu khác shop_id đang gắn — chưa làm gì. Mặc định DỪNG.
                    if (!ConfirmUnlessShutdown(yesDefault: false, "Mẫu khác shop Shopee đang gắn?", $"{mismatch.Message}\n\nCó thể chọn nhầm file mẫu, hoặc gắn nhầm shop_id. " +
                                         "Vẫn xuất (chống trùng theo shop đang gắn)?"))
                    {
                        _exportRun = null;
                        ExportStatus = $"Không xuất — {mismatch.Message} Kiểm lại file mẫu / shop_id.";
                        Log($"Không xuất ({batchId}): {mismatch.Message}");
                        return;
                    }
                    Log($"Xác nhận xuất dù mẫu shop_id {mismatch.TemplateShopId} khác shop đang gắn {mismatch.LinkedShopId}.");
                    attempt = attempt with { AllowTemplateShopeeShopMismatch = true };
                }
                catch (ShopeeShopNotReadyException notReady) when (!attempt.AllowUnsyncedShopee)
                {
                    _exportCts!.Token.ThrowIfCancellationRequested();   // đã huỷ / đang đóng → không hỏi gì thêm, rơi xuống nhánh "Đã huỷ"
                    // GĐ10: shop chưa gắn / chưa đồng bộ → mặc định DỪNG (không chống trùng được với SP đã có trên shop, vd đăng bằng công cụ khác).
                    // Đồng bộ chỉ hơi cũ (quá 24 giờ) → hỏi, mặc định CÓ. Sổ SKU đã xuất vẫn chặn dù chọn Có.
                    var stale = notReady.Kind == ShopeeShopNotReadyKind.Stale;
                    var text = stale
                        ? $"{notReady.Message}\n\nXuất tiếp (chống trùng theo dữ liệu cũ)?"
                        : $"{notReady.Message}\n\nXuất tiếp KHÔNG chống trùng với SP đã có trên shop thì SP đó có thể bị xuất lại (đăng trùng). Vẫn xuất?";
                    var yes = stale ? ConfirmUnlessShutdown(yesDefault: true, "Đồng bộ shop hơi cũ", text) : ConfirmUnlessShutdown(yesDefault: false, "Chưa chống trùng được", text);
                    if (!yes)
                    {
                        _exportRun = null;
                        ExportStatus = $"Không xuất — {notReady.Message}";
                        Log($"Không xuất ({batchId}): {notReady.Message}");
                        return;
                    }
                    Log($"Xác nhận xuất ({batchId}): {notReady.Message}");
                    attempt = attempt with { AllowUnsyncedShopee = true };
                }
                catch (LedgerBlockedException ledger) when (!attempt.ReplaceLedgerBatches)
                {
                    _exportCts!.Token.ThrowIfCancellationRequested();   // đã huỷ / đang đóng → không hỏi gì thêm, rơi xuống nhánh "Đã huỷ"
                    // v7: SP chỉ bị sổ SKU đã xuất chặn — chưa làm gì. Có = gỡ sổ + xoá file cũ của các lượt đó rồi xuất lại; Không = xuất như cũ
                    // (bỏ các SP đó). Cả hai đều chạy lại với ReplaceLedgerBatches = true nên không hỏi lần nữa.
                    await ResolveLedgerBlockedAsync(ledger, attempt, ledgerWarnings, batchId);
                    attempt = attempt with { ReplaceLedgerBatches = true };
                }
                catch (ShopeeDuplicateCheckException dup) when (!attempt.SkipShopeeCheckOnHubError)
                {
                    _exportCts!.Token.ThrowIfCancellationRequested();   // đã huỷ / đang đóng → không hỏi gì thêm, rơi xuống nhánh "Đã huỷ"
                    // GĐ10: Hub lỗi khi chống trùng — chưa làm gì. Mặc định DỪNG (hộp hỏi chọn sẵn "Không"); không bao giờ âm thầm bỏ bước này.
                    if (!ConfirmUnlessShutdown(yesDefault: false, "Không chống trùng được", $"{dup.Message}\n\nXuất tiếp KHÔNG chống trùng thì SP đã có trên Shopee " +
                                         "có thể bị xuất lại (đăng trùng). Vẫn xuất?"))
                    {
                        _exportRun = null;
                        ExportStatus = $"Không xuất — {dup.Message} Kiểm Hub rồi xuất lại.";
                        Log($"Không xuất ({batchId}): {dup.Message}");
                        return;
                    }
                    Log($"Xác nhận xuất KHÔNG chống trùng ({batchId}): {dup.Message}");
                    attempt = attempt with { SkipShopeeCheckOnHubError = true };
                }
            }
            _exportRun = null;
            ExportPercent = 100;
            ShowResult(f, result);
            if (ledgerWarnings.Count > 0)
                ExportStatus += " CẢNH BÁO: " + string.Join(" ", ledgerWarnings);
            if (result.Files.Count > 0)
            {
                MarkShopExcelExported(f, true);
                LastExportFolder = request.OutputDirectory;
                if (!_shuttingDown) Prompts.OpenFolder(request.OutputDirectory);   // đang đóng: không bật Explorer
            }
        }
        catch (OperationCanceledException) when (_exportCts.IsCancellationRequested)
        {
            // CHỈ khi user bấm Huỷ. Hết giờ chờ HTTP (TaskCanceledException) rơi xuống nhánh lỗi bên dưới.
            _exportRun = null;
            ExportStatus = "Đã huỷ — không để lại file nào. Ảnh đã đưa lên Hub ghi theo lượt, xoá ở tab Cấu hình, mục \"Ảnh tạm theo lượt\".";
            ExportStepText = "";
            Log($"Đã huỷ lượt {batchId}.");
        }
        catch (MassUploadExportException ex)
        {
            _exportRun = null;
            ExportStatus = "Không xuất: " + ex.Message;
            Log($"Không xuất ({batchId}): {ex.Message}");
        }
        catch (Exception ex)
        {
            _exportRun = null;
            ExportStatus = "Lỗi: " + ex.Message;
            Log($"Lỗi khi xuất ({batchId}): {ex}");
        }
        finally
        {
            _exportCts.Dispose();
            _exportCts = null;
            IsExporting = false;
            await LoadBatchesAsync();
        }
    }

    private void OnExportProgress(ExportProgress p)
    {
        // Phần trăm theo bước: chuẩn bị 0–5, nguồn 5–10, Hub 10–20, ảnh 20–85, ghi 85–100.
        var (lo, hi) = p.Step switch
        {
            ExportStep.Prepare => (0d, 5d),
            ExportStep.ReadSource => (5d, 10d),
            ExportStep.FetchHub => (10d, 20d),
            ExportStep.Images => (20d, 85d),
            ExportStep.Write => (85d, 100d),
            _ => (100d, 100d),
        };
        ExportPercent = p.Total > 0 ? lo + (hi - lo) * Math.Clamp((double)p.Done / p.Total, 0, 1) : lo;
        ExportStepText = StepName(p.Step) + (p.Total > 0 ? $" {p.Done}/{p.Total}" : "");
        ExportStatus = p.Message;
    }

    internal static string StepName(ExportStep s) => s switch
    {
        ExportStep.Prepare => "Chuẩn bị",
        ExportStep.ReadSource => "Đọc nguồn",
        ExportStep.FetchHub => "Lấy Hub",
        ExportStep.Images => "Ảnh",
        ExportStep.Write => "Ghi file",
        _ => "Xong",
    };

    private void ShowResult(AccountForm f, MassUploadExportResult r)
    {
        var summary = $"{f.DisplayName}: xuất {r.ExportedItems} SP vào {r.Files.Count} file · chưa cào {r.NotHarvested.Count} · " +
                      $"thiếu mẫu {r.MissingTemplates.Sum(m => m.Items.Count)} · lỗi ảnh {r.ImageSkipped.Count} SP ({r.FailedImages} ảnh) · " +
                      $"bỏ khác {r.Skipped.Count} · link không có mã SP {r.NoItemId.Count}" +
                      (r.AlreadyOnShopee is { Count: > 0 } dup ? $" · đã có trên Shopee {dup.Count}" : "") +
                      (r.MissingSku is { Count: > 0 } noSku ? $" · thiếu SKU {noSku.Count}" : "") +
                      (r.SkuConflicts is { Count: > 0 } skuDup ? $" · trùng SKU {skuDup.Count} dòng" : "") +
                      (r.DuplicateRows > 0 ? $" · dòng trùng SP {r.DuplicateRows}" : "") +
                      (r.ImagesDroppedPending > 0 ? $" · ảnh chưa xong đã bỏ {r.ImagesDroppedPending}" : "") +
                      (r.EditReport is { } er ? $" · dữ liệu sửa từ Excel: tên {er.NameFromExcel}/{er.Products}, mô tả {er.DescriptionFromExcel}/{er.Products}, giá {er.PriceFromExcel}/{er.Products}" : "") +
                      $" · cảnh báo cắt {r.Warnings.Count} · thiếu thuộc tính {r.NeedsFix.Count}" +
                      $" · ảnh: {r.HubImages} từ Hub, {r.CdnImages} tải CDN." +
                      (r.Files.Count > 0 ? " " + DeadlineText(r) : "");
        ExportStatus = summary;
        ExportStepText = "Xong";
        var lines = DescribeResult(r);
        ExportResultText = string.Join(Environment.NewLine, lines);
        Log(LogLinesOfResult(summary, lines));
    }

    /// <summary>Câu hỏi "Xuất lại SP của lượt cũ?" (v7): mỗi lượt cũ một khối (thời gian, shop, số SP bị chặn, số file, cảnh báo chưa đồng bộ nếu
    /// <paramref name="previews"/> có) + lời giải thích Có / Không. <paramref name="previews"/> thiếu lượt nào (null / không có) thì bỏ phần Hub của lượt đó.</summary>
    internal static string BuildLedgerBlockedMessage(IReadOnlyList<LedgerBlockedBatch> batches, IReadOnlyDictionary<string, UnblockPreview?> previews)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"Có SP trong dải dòng đã xuất ở {batches.Count} lượt cũ (chưa thấy trên Shopee):").AppendLine().AppendLine();
        foreach (var b in batches)
        {
            var when = b.CreatedAt is { } at ? at.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) : "không rõ giờ";
            var shop = string.IsNullOrWhiteSpace(b.ShopLabel) ? "không rõ shop" : b.ShopLabel;
            sb.Append(CultureInfo.InvariantCulture,
                $"• Lượt {when} — {shop} ({b.BatchId}): chặn {b.BlockedItems} SP; lượt có {b.LedgerSkus} SKU trong sổ, {b.Files} file.").AppendLine();
            if (previews.TryGetValue(b.BatchId, out var pv) && pv is not null)
            {
                if (pv.HubError is { } he) sb.Append(CultureInfo.InvariantCulture, $"   Không hỏi được Hub ({he}) — chưa biết SKU nào đã thấy trên Shopee.").AppendLine();
                else sb.Append(CultureInfo.InvariantCulture, $"   {pv.SeenOnShopee}/{pv.Total} SKU của lượt đã thấy trên Shopee (vẫn bị chặn theo Hub).").AppendLine();
                if (pv.NotSyncedSinceExport)
                    sb.AppendLine("   !!! CHƯA ĐỒNG BỘ SAU KHI XUẤT LƯỢT NÀY (hoặc chưa gắn / chưa đồng bộ shop) — nếu đã đẩy MỘT PHẦN file thì SP đã đẩy sẽ bị xuất lại (đăng trùng).");
            }
        }
        sb.AppendLine();
        sb.AppendLine("Có = coi các lượt đó là KHÔNG đẩy lên Shopee: gỡ SKU khỏi sổ, xoá file Excel cũ của lượt (nếu app còn biết đường dẫn) rồi xuất lại. " +
                      "Nếu đã đẩy file nào của lượt đó lên Shopee thì sẽ ĐĂNG TRÙNG — chọn Không.");
        sb.Append("Không = xuất như cũ (bỏ các SP đó).");
        return sb.ToString();
    }

    /// <summary>(v7) Xử lý <see cref="LedgerBlockedException"/>. Tab Xuất Excel hỏi «Xuất lại SP của lượt cũ?», mặc định Không, không nhận token.
    /// Upload nhiều shop (<paramref name="tuChonCo"/>) không hỏi, tự chọn Có. Sau mỗi lần xem trước và trước mỗi lượt gỡ: token huỷ thì
    /// không gỡ / không xoá thêm và ném (không xuất lại); chỉ app đang đóng thì giữ sổ và return. Cả hai thì coi như huỷ token.
    /// Có → gỡ sổ SKU của từng lượt + xoá các file xlsx đã ghi danh của lượt
    /// (CHỈ đúng đường dẫn đã ghi, tồn tại, đuôi .xlsx; không quét thư mục). File không xoá được → log + <paramref name="warnings"/>, chạy tiếp.</summary>
    /// <param name="tuChonCo">true = đường upload nhiều shop: không mở hộp, tự đi nhánh Có. false = tab Xuất Excel hỏi, mặc định Không.</param>
    /// <param name="ct">Token của lượt upload. Tab Xuất Excel không truyền — vòng gỡ của tab đó không thêm chỗ dừng.</param>
    private async Task ResolveLedgerBlockedAsync(LedgerBlockedException ledger, MassUploadExportRequest attempt, List<string> warnings, string batchId, bool tuChonCo = false, CancellationToken ct = default)
    {
        var previews = new Dictionary<string, UnblockPreview?>(StringComparer.Ordinal);
        var keys = (attempt.ShopKeysOfShopeeShop ?? []).Append(attempt.ShopKey).Distinct(StringComparer.Ordinal).ToList();
        foreach (var b in ledger.Batches)
        {
            try
            {
                previews[b.BatchId] = tuChonCo
                    ? await _export.PreviewUnblockBatchAsync(b.BatchId, attempt.ShopeeShopId, keys, ct)
                    : await _export.PreviewUnblockBatchAsync(b.BatchId, attempt.ShopeeShopId, keys);
            }
            catch (OperationCanceledException) when (tuChonCo && ct.IsCancellationRequested)
            {
                NemViLuotDaDung(ct);
            }
            catch (Exception ex)
            {
                previews[b.BatchId] = null;
                Log($"Không xem trước được việc gỡ sổ của lượt {b.BatchId}: {ex.Message}");
            }
            if (DungTuChonCo(tuChonCo, ct, ledger))
                return;
        }
        if (tuChonCo)
        {
            var soLuot = ledger.Batches.Count;
            var soSp = ledger.Batches.Sum(b => b.BlockedItems);
            Log($"[Auto Upload] Tự chọn Có, không hiện hộp: {soLuot} lượt cũ, {soSp} SP bị chặn — gỡ sổ SKU và xoá file Excel cũ rồi xuất lại.");
            foreach (var b in ledger.Batches)
            {
                if (!previews.TryGetValue(b.BatchId, out var pv) || pv is null) continue;
                if (pv.HubError is { } he)
                    Log($"[Auto Upload] Lượt {b.BatchId}: không hỏi được Hub ({he}) — chưa biết SKU nào đã thấy trên Shopee.");
                if (pv.NotSyncedSinceExport)
                    Log($"[Auto Upload] Lượt {b.BatchId}: !!! CHƯA ĐỒNG BỘ SAU KHI XUẤT LƯỢT NÀY (hoặc chưa gắn / chưa đồng bộ shop) — nếu đã đẩy MỘT PHẦN file thì SP đã đẩy sẽ bị xuất lại (đăng trùng).");
            }
        }
        else if (!ConfirmUnlessShutdown(yesDefault: false, "Xuất lại SP của lượt cũ?", BuildLedgerBlockedMessage(ledger.Batches, previews)))
        {
            Log($"Xuất {batchId}: giữ sổ SKU của {ledger.Batches.Count} lượt cũ, bỏ {ledger.Batches.Sum(b => b.BlockedItems)} SP đã xuất.");
            return;
        }
        var lines = new List<string>();
        foreach (var b in ledger.Batches)
        {
            if (DungTuChonCo(tuChonCo, ct, ledger, lines))
                return;
            try
            {
                var removed = await _export.DeleteBatchExportedSkusAsync(b.BatchId);
                lines.Add($"Xuất lại: lượt {b.BatchId} không đẩy lên Shopee — gỡ {removed} SKU khỏi sổ SKU đã xuất.");
                var files = await _export.ListBatchFilesAsync(b.BatchId);
                if (files.Count == 0)
                {
                    lines.Add($"Lượt {b.BatchId} chưa ghi danh sách file — xoá tay file cũ nếu còn" + (b.OutputDir is { Length: > 0 } dir ? $" (thư mục {dir})." : "."));
                    continue;
                }
                foreach (var path in files)
                {
                    if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) { lines.Add($"Bỏ qua (không phải .xlsx): {path}"); continue; }
                    if (!File.Exists(path)) { lines.Add($"File cũ không còn: {path}"); continue; }
                    try
                    {
                        File.Delete(path);
                        lines.Add($"Đã xoá file cũ: {path}");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        lines.Add($"Không xoá được file cũ {path}: {ex.Message} — xoá tay.");
                        warnings.Add($"Không xoá được file cũ {path} ({ex.Message}) — xoá tay kẻo đẩy trùng.");
                    }
                }
                await _export.ForgetBatchFilesAsync(b.BatchId);
            }
            catch (Exception ex)
            {
                lines.Add($"Không gỡ được lượt {b.BatchId} khỏi sổ: {ex.Message}");
                warnings.Add($"Không gỡ được lượt {b.BatchId} khỏi sổ ({ex.Message}) — SP của lượt đó vẫn bị bỏ.");
            }
        }
        Log(lines);
    }

    /// <summary>Đường tự chọn Có, sau một lần xem trước hoặc trước một lượt gỡ. Token đã huỷ (kể cả khi app cũng đang đóng) thì ghi log và ném —
    /// runner không xuất lại. Chỉ <c>_shuttingDown</c> thì ghi dòng giữ sổ và trả true để caller return (runner bỏ SP còn trong sổ).</summary>
    private bool DungTuChonCo(bool tuChonCo, CancellationToken ct, LedgerBlockedException ledger, List<string>? daGo = null)
    {
        if (!tuChonCo || (!ct.IsCancellationRequested && !_shuttingDown)) return false;
        if (daGo is { Count: > 0 }) Log(daGo);
        if (ct.IsCancellationRequested) NemViLuotDaDung(ct);
        var soLuot = ledger.Batches.Count;
        var soSp = ledger.Batches.Sum(b => b.BlockedItems);
        Log($"[Auto Upload] Đang đóng app nên giữ sổ SKU của {soLuot} lượt cũ ({soSp} SP bị chặn) — không gỡ sổ, không xoá file.");
        return true;
    }

    private void NemViLuotDaDung(CancellationToken ct)
    {
        Log("[Auto Upload] Lượt đã dừng nên giữ sổ phần còn lại — không gỡ sổ, không xoá file thêm.");
        throw new OperationCanceledException(ct);
    }

    /// <summary>Số dòng chi tiết tối đa đưa vào ô log (ô kết quả xuất vẫn có đủ). Hàng nghìn dòng "Đã có trên Shopee" làm treo UI.</summary>
    internal const int MaxResultLogLines = 200;

    /// <summary>Dòng tóm tắt + tối đa <see cref="MaxResultLogLines"/> dòng chi tiết, dư thì thêm một dòng "… còn N dòng nữa".</summary>
    internal static List<string> LogLinesOfResult(string summary, IReadOnlyList<string> lines)
    {
        var res = new List<string>(Math.Min(lines.Count, MaxResultLogLines) + 2) { summary };
        for (var i = 0; i < lines.Count && i < MaxResultLogLines; i++) res.Add("  " + lines[i]);
        if (lines.Count > MaxResultLogLines)
            res.Add($"  … còn {lines.Count - MaxResultLogLines} dòng nữa — xem đầy đủ ở ô kết quả xuất.");
        return res;
    }

    /// <summary>Câu hạn của lượt: có ảnh đi kho tạm → "đẩy lên Shopee trước …"; mọi ảnh SP là link Hub → "không hạn" + hạn riêng của
    /// ảnh bảng size; không biết → rỗng.</summary>
    internal static string DeadlineText(MassUploadExportResult r)
    {
        if (r.ImagesExpireAt is { } exp) return $"Đẩy lên Shopee trước {BatchRow.Short(exp)}.";
        if (r.HubImages > 0)
            return "Ảnh SP nằm trên Hub (không hạn)" +
                   (r.SizeChartExpiresAt is { } se ? $"; ảnh bảng size: đẩy lên Shopee trước {BatchRow.Short(se)}." : ".");
        return "";
    }

    /// <summary>Báo cáo xuất, mỗi dòng một ý (hàm thuần — test được).</summary>
    internal static List<string> DescribeResult(MassUploadExportResult r)
    {
        var lines = new List<string>();
        foreach (var file in r.Files) lines.Add("File: " + file);
        if (r.Files.Count > 0 && DeadlineText(r) is { Length: > 0 } deadline) lines.Add("Hạn ảnh: " + deadline);
        if (r.HubImages > 0 || r.CdnImages > 0) lines.Add($"Ảnh SP: {r.HubImages} lấy link Hub, {r.CdnImages} tải từ CDN.");
        foreach (var n in r.CdnItems ?? []) lines.Add($"Tải CDN — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        foreach (var n in r.Notices) lines.Add("Lưu ý: " + n);
        if (r.EditReport is { } er)
        {
            lines.Add($"Dữ liệu sửa từ Excel (trên {er.Products} SP đã xuất): dùng tên {er.NameFromExcel}, mô tả {er.DescriptionFromExcel}, " +
                      $"giá {er.PriceFromExcel}; rơi về dữ liệu cào: tên {er.NameFallback}, mô tả {er.DescriptionFallback}, giá {er.PriceFallback} " +
                      $"({er.FallbackProducts} SP có ít nhất một phần dùng dữ liệu cào).");
            foreach (var n in r.EditNotes ?? []) lines.Add($"Dữ liệu sửa — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        }
        foreach (var m in r.MissingTemplates)
            lines.Add($"Thiếu mẫu ngành {m.TopCategoryId} ({m.Items.Count} SP): dòng " +
                      string.Join(", ", m.Items.Select(i => i.ExcelRow.ToString(CultureInfo.InvariantCulture))));
        foreach (var n in r.AlreadyOnShopee ?? []) lines.Add($"Đã có trên Shopee — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        foreach (var n in r.MissingSku ?? []) lines.Add($"Thiếu SKU — dòng {n.ExcelRow}: {n.Link}");
        foreach (var n in r.SkuConflicts ?? []) lines.Add($"Trùng SKU — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        foreach (var n in r.SkuWarnings ?? []) lines.Add($"SKU khác — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        foreach (var n in r.NotHarvested) lines.Add($"Chưa cào — dòng {n.ExcelRow}: {n.Link}");
        foreach (var n in r.NoItemId) lines.Add($"Không có mã SP — dòng {n.ExcelRow}: {n.Link}");
        foreach (var n in r.ImageSkipped) lines.Add($"Lỗi ảnh — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        foreach (var n in r.Skipped) lines.Add($"Bỏ — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        foreach (var n in r.NeedsFix) lines.Add($"Thiếu thuộc tính — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        foreach (var n in r.ItemNotes ?? []) lines.Add($"Phân loại — dòng {n.ExcelRow} (SP {n.ItemId}): {n.Text}");
        foreach (var g in r.Warnings.GroupBy(w => (w.ExcelRow, w.ItemId)))
            lines.Add($"Cắt — dòng {g.Key.ExcelRow} (SP {g.Key.ItemId}): {string.Join("; ", g.Select(w => w.Text))}");
        return lines;
    }

    private bool CanCancelExport() => IsExporting;

    [RelayCommand(CanExecute = nameof(CanCancelExport))]
    private void CancelExport()
    {
        // Ghi trạng thái TRƯỚC khi huỷ: lượt có thể kết thúc ngay trong Cancel() (continuation chạy liền) và ghi "Đã huỷ".
        ExportStatus = "Đang huỷ…";
        try { _exportCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private bool CanOpenExportFolder() => LastExportFolder is not null;

    [RelayCommand(CanExecute = nameof(CanOpenExportFolder))]
    private void OpenExportFolder()
    {
        if (LastExportFolder is { } dir) Prompts.OpenFolder(dir);
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RetryFailedImagesCommand))]
    private bool _isRetryingImages;

    private bool CanRetryFailedImages() => Selected is not null && !IsRetryingImages;

    /// <summary>"Làm lại ảnh lỗi": mọi ảnh <c>failed</c> của shop đang chọn về chờ làm lại (lần xuất sau tải lại).</summary>
    [RelayCommand(CanExecute = nameof(CanRetryFailedImages))]
    private async Task RetryFailedImagesAsync()
    {
        if (Selected is not { } f || IsRetryingImages) return;
        IsRetryingImages = true;
        try
        {
            var n = await _export.RetryFailedImagesAsync(ShopKeyOf(f.ImageKey, f.Id));
            ExportStatus = n == 0
                ? $"{f.DisplayName}: không có ảnh lỗi nào."
                : $"{f.DisplayName}: đưa {n} ảnh lỗi về chờ làm lại — bấm Xuất xlsx để thử lại.";
            Log(ExportStatus);
        }
        catch (Exception ex)
        {
            ExportStatus = "Không làm lại được ảnh lỗi: " + ex.Message;
            Log(ExportStatus);
        }
        finally { IsRetryingImages = false; }
    }

    // ─────────────── ảnh tạm theo lượt ───────────────

    /// <summary>Nút "Làm mới" của thẻ "Ảnh tạm theo lượt": nạp lại danh sách và báo kết quả dưới thẻ.</summary>
    [RelayCommand]
    internal async Task RefreshBatchesAsync()
    {
        var error = await LoadBatchesAsync();
        BatchStatus = error is null ? $"Cập nhật lúc {DateTime.Now:HH:mm:ss}." : "Không đọc được danh sách lượt: " + error;
    }

    /// <summary>Nạp danh sách lượt (không đụng <see cref="BatchStatus"/>, để không đè kết quả thao tác vừa làm). Trả null nếu xong, lỗi thì trả lời lỗi (đã ghi log).</summary>
    private async Task<string?> LoadBatchesAsync()
    {
        IReadOnlyList<ExportBatchInfo> list;
        try { list = await _export.ListBatchesAsync(); }
        catch (Exception ex)
        {
            Log($"Không đọc được danh sách lượt (upload.db): {ex.Message}");
            return ex.Message;
        }
        var keep = SelectedBatch?.BatchId;
        Batches.Clear();
        foreach (var b in list) Batches.Add(new BatchRow(b));
        SelectedBatch = Batches.FirstOrDefault(b => b.BatchId == keep);
        ClearAllBatchesCommand.NotifyCanExecuteChanged();
        return null;
    }

    /// <summary>Kết quả các nút của thẻ "Ảnh tạm theo lượt" (hiện ngay trong thẻ, vì tab Cấu hình không có thanh Xuất xlsx).</summary>
    [ObservableProperty] private string _batchStatus = "";

    private bool CanClearBatch() => SelectedBatch is not null && !IsExporting && !IsClearing;

    private bool CanClearAllBatches() => !IsExporting && !IsClearing && Batches.Any(b => !b.Cleared);

    /// <summary>Khoá shop của lượt xuất / sổ ảnh / sổ SKU: <see cref="Shopee.Core.MassUpload.Seller.SellerAccount.ImageKey"/> (ổn định); thiếu hoặc
    /// rỗng (chỉ khoảng trắng) thì mã tài khoản. Một hàm cho mọi chỗ — tính hai cách là sổ ghi một khoá, tra một khoá khác.</summary>
    internal static string ShopKeyOf(string? imageKey, string id) => string.IsNullOrWhiteSpace(imageKey) ? id : imageKey.Trim();

    /// <summary>(GĐ10) "Lượt này không đẩy lên Shopee": sổ SKU đã xuất chặn VĨNH VIỄN các SKU của lượt (chống đăng trùng khi đồng bộ chưa kịp
    /// thấy). Lượt không đẩy (file bỏ đi) thì gỡ: hỏi lại kèm số SKU, rồi xoá các dòng sổ của lượt — các SP đó lại xuất được.</summary>
    [RelayCommand(CanExecute = nameof(CanClearBatch))]
    private async Task MarkBatchNotPushedAsync()
    {
        if (SelectedBatch is not { } b || IsExporting || IsClearing) return;
        try
        {
            var n = await _export.CountBatchExportedSkusAsync(b.BatchId);
            if (n == 0)
            {
                BatchStatus = $"Lượt {b.When} — {b.Shop}: không có SKU nào trong sổ SKU đã xuất.";
                Log(BatchStatus);
                return;
            }
            // Xem trước: Hub đã thấy bao nhiêu SKU của lượt, bao nhiêu còn ở lượt khác (vẫn bị chặn), shop đã đồng bộ sau lượt chưa.
            var account = Accounts.FirstOrDefault(a => ShopKeyOf(a.ImageKey, a.Id) == b.Info.ShopKey);
            var linked = LinkedShopId(account);
            var keys = linked is { } l
                ? Accounts.Where(a => LinkedShopId(a) == l).Select(a => ShopKeyOf(a.ImageKey, a.Id)).Append(b.Info.ShopKey).Distinct().ToList()
                : [b.Info.ShopKey];
            UnblockPreview? pv = null;
            try { pv = await _export.PreviewUnblockBatchAsync(b.BatchId, linked, keys); }
            catch (Exception ex) { Log($"Không xem trước được việc gỡ sổ của lượt {b.BatchId}: {ex.Message}"); }
            var message = $"Lượt {b.When} — {b.Shop}: gỡ {n} SKU khỏi sổ SKU đã xuất?\n\n";
            if (pv is not null)
            {
                message += pv.HubError is { } he
                    ? $"Không hỏi được Hub ({he}) — chưa biết SKU nào đã thấy trên Shopee.\n"
                    : $"{pv.SeenOnShopee}/{pv.Total} SKU của lượt đã thấy trên Shopee (vẫn bị chặn theo Hub).\n";
                if (pv.InOtherBatches > 0) message += $"{pv.InOtherBatches} SKU còn nằm ở lượt khác trong sổ — vẫn bị chặn theo lượt đó.\n";
                message += $"Số SKU THỰC SỰ được mở chặn: {pv.Unblocked}/{pv.Total}.\n";
                if (pv.NotSyncedSinceExport)
                    message += "\n!!! CHƯA ĐỒNG BỘ SAU KHI XUẤT LƯỢT NÀY (hoặc chưa gắn / chưa đồng bộ shop) — nếu đã đẩy MỘT PHẦN file thì đồng bộ " +
                               "trước rồi mới gỡ, kẻo SP đã đẩy bị xuất lại (đăng trùng).\n";
            }
            message += "\nChỉ làm khi file của lượt này KHÔNG được đẩy lên Shopee (đã bỏ / đã xoá). Gỡ xong, các SP không còn bị chặn sẽ được xuất lại " +
                       "— nếu file đã đẩy rồi thì sẽ ĐĂNG TRÙNG.";
            if (!Prompts.Confirm("Lượt này không đẩy lên Shopee", message)) return;
            var deleted = await _export.DeleteBatchExportedSkusAsync(b.BatchId);
            BatchStatus = $"Lượt {b.When} — {b.Shop}: đã gỡ {deleted} SKU khỏi sổ — các SP đó xuất lại được.";
            Log($"Lượt {b.BatchId} không đẩy lên Shopee: gỡ {deleted} SKU khỏi sổ SKU đã xuất.");
        }
        catch (Exception ex)
        {
            BatchStatus = "Không gỡ được SKU của lượt khỏi sổ: " + ex.Message;
            Log(BatchStatus);
        }
    }

    /// <summary>"Xoá ảnh tạm của lượt": hỏi lại kèm cảnh báo (phải đẩy file lên Shopee trước, trong 7 ngày) rồi xoá trên Hub các ảnh
    /// của lượt mà không lượt nào khác (chưa xoá) còn dùng. Đang xuất thì khoá nút.</summary>
    [RelayCommand(CanExecute = nameof(CanClearBatch))]
    private async Task ClearBatchAsync()
    {
        if (SelectedBatch is not { } b || IsExporting || IsClearing) return;
        var head = $"Xoá ảnh tạm của lượt {b.When} — {b.Shop} ({b.Images} ảnh)?" +
                   (b.Expiry.Length > 0 ? $" Hạn của lượt: {b.Expiry}." : "");
        if (!Prompts.Confirm("Xoá ảnh tạm của lượt", head + Environment.NewLine + Environment.NewLine + ClearWarning)) return;
        IsClearing = true;
        try
        {
            var r = await _export.ClearBatchAsync(b.BatchId);
            var text = $"Lượt {b.When} — {b.Shop}: đã xoá {r.Deleted} ảnh" +
                       (r.SharedKept > 0 ? $", giữ {r.SharedKept} ảnh lượt khác còn dùng" : "") +
                       (r.SizeChartKept > 0 ? ", giữ ảnh bảng size dùng chung (Hub tự xoá khi hết hạn)" : "") +
                       (r.Failed > 0 ? $", HỤT {r.Failed} ảnh (Hub không trả lời) — bấm xoá lại sau" : "") + ".";
            BatchStatus = text;
            Log(text);
        }
        catch (Exception ex)
        {
            BatchStatus = "Không xoá được ảnh của lượt: " + ex.Message;
            Log($"Không xoá được ảnh của lượt {b.BatchId}: {ex.Message}");
        }
        finally
        {
            IsClearing = false;
            await LoadBatchesAsync();
        }
    }

    /// <summary>"Xoá tất cả ảnh tạm": xoá ảnh tạm của MỌI lượt chưa xoá trong danh sách (kể cả ảnh dùng chung giữa các lượt khi
    /// lượt cuối cùng được đánh đã xoá). Đang xuất hoặc không còn lượt nào chưa xoá thì khoá nút.</summary>
    [RelayCommand(CanExecute = nameof(CanClearAllBatches))]
    private async Task ClearAllBatchesAsync()
    {
        if (IsExporting || IsClearing) return;
        var targets = Batches.Where(b => !b.Cleared).ToList();
        if (targets.Count == 0)
        {
            BatchStatus = "Không có lượt nào còn ảnh tạm chưa xoá.";
            return;
        }
        var totalImages = targets.Sum(b => b.Images);
        var head = $"Xoá ảnh tạm của TẤT CẢ {targets.Count} lượt chưa xoá (tổng {totalImages:N0} ảnh ghi nhận)?";
        if (!Prompts.Confirm("Xoá tất cả ảnh tạm", head + Environment.NewLine + Environment.NewLine + ClearWarning)) return;
        IsClearing = true;
        try
        {
            int okBatches = 0, errorBatches = 0, totalDeleted = 0, totalSizeCharts = 0, totalFailed = 0;
            for (var i = 0; i < targets.Count; i++)
            {
                var b = targets[i];
                BatchStatus = $"Đang xoá ảnh tạm ({i + 1}/{targets.Count}): {b.When} — {b.Shop}…";
                try
                {
                    var r = await _export.ClearBatchAsync(b.BatchId);
                    okBatches++;
                    totalDeleted += r.Deleted;
                    totalSizeCharts += r.SizeChartKept;
                    totalFailed += r.Failed;
                }
                catch (Exception ex)
                {
                    errorBatches++;
                    Log($"Không xoá được ảnh của lượt {b.BatchId}: {ex.Message}");
                }
            }
            var text = $"Đã xoá tất cả ảnh tạm ({okBatches}/{targets.Count} lượt): xoá {totalDeleted:N0} ảnh" +
                       (totalSizeCharts > 0 ? ", giữ ảnh bảng size dùng chung (Hub tự xoá khi hết hạn)" : "") +
                       (totalFailed > 0 ? $", HỤT {totalFailed:N0} ảnh (Hub không trả lời) — bấm xoá lại sau" : "") +
                       (errorBatches > 0 ? $", lỗi {errorBatches} lượt (xem log)" : "") + ".";
            BatchStatus = text;
            Log(text);
        }
        finally
        {
            IsClearing = false;
            await LoadBatchesAsync();
            _ = RefreshHubStorageAsync();
        }
    }

    // ─────────────── dung lượng Hub (GĐ9) ───────────────

    /// <summary>Câu xác nhận phải gõ để xoá sạch kho ảnh gốc.</summary>
    internal const string DeleteAllTypedWord = "XOA";

    private SourceImageStatsResponse? _hubStats;

    [ObservableProperty] private string _hubDiskText = "—";
    [ObservableProperty] private string _hubSourceText = "—";
    [ObservableProperty] private string _hubMediaText = "—";
    [ObservableProperty] private string _hubStorageStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteAllSourceImagesCommand), nameof(ExportCommand), nameof(ExportBulkCommand))]
    private bool _isDeletingSources;

    /// <summary>Đọc dung lượng Hub (tự gọi một lần lúc mở app; nút Làm mới). Lỗi → báo dưới mục, số giữ "—".</summary>
    [RelayCommand]
    internal async Task RefreshHubStorageAsync()
    {
        try
        {
            var st = await _export.GetHubStorageAsync();
            _hubStats = st;
            HubDiskText = st.DiskTotalBytes < 0 ? "không đo được" : $"còn trống {Bytes(st.DiskFreeBytes)} / {Bytes(st.DiskTotalBytes)}";
            HubSourceText = $"{st.SourceCount:N0} ảnh · {Bytes(st.SourceBytes)} / {Bytes(st.SourceMaxBytes)}";
            HubMediaText = $"{st.MediaCount:N0} file · {Bytes(st.MediaBytes)} / {Bytes(st.MediaMaxBytes)}";
            HubStorageStatus = $"Cập nhật lúc {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            _hubStats = null;
            HubDiskText = HubSourceText = HubMediaText = "—";
            HubStorageStatus = "Không đọc được dung lượng Hub: " + ex.Message;
        }
    }

    private bool CanDeleteAllSourceImages() => !IsExporting && !IsDeletingSources;

    /// <summary>"Xoá ảnh gốc Harvest trên Hub": đọc lại số liệu, hỏi xác nhận (gõ <see cref="DeleteAllTypedWord"/>), cảnh báo file đã
    /// xuất chưa đẩy sẽ hỏng ảnh; huỷ → không gọi Hub. Xoá xong đọc lại dung lượng và báo "Hub còn N ảnh gốc".</summary>
    [RelayCommand(CanExecute = nameof(CanDeleteAllSourceImages))]
    private async Task DeleteAllSourceImagesAsync()
    {
        if (IsExporting || IsDeletingSources) return;
        // Đặt cờ NGAY (trước khi đọc số liệu / hỏi): nút Xuất bị khoá suốt lúc này, không có lượt nào chen vào.
        IsDeletingSources = true;
        try
        {
            await RefreshHubStorageAsync();
            if (_hubStats is not { } before)
            {
                HubStorageStatus = "Chưa đọc được số ảnh gốc trên Hub — bấm Làm mới rồi thử lại.";
                return;
            }
            int affected;
            try { affected = await _export.CountBatchesUsingHubSourcesAsync(); }
            catch (Exception ex) { affected = -1; Log("Không đếm được lượt dùng ảnh trên Hub: " + ex.Message); }
            var message = $"Xoá TOÀN BỘ {before.SourceCount:N0} ảnh gốc Scrape Data ({Bytes(before.SourceBytes)}) trên Hub?" +
                          Environment.NewLine + Environment.NewLine +
                          "Cảnh báo: file đã xuất mà CHƯA đẩy lên Shopee sẽ hỏng ảnh (link ảnh trỏ vào kho này)" +
                          (affected > 0 ? $" — {affected} lượt đã xuất trên máy này đang dùng ảnh trên Hub" : "") +
                          ". Sau khi xoá, SP phải cào lại ảnh, nếu không lúc xuất sẽ tải từ CDN. Không hoàn tác được.";
            if (!Prompts.ConfirmTyped("Xoá ảnh gốc Scrape Data trên Hub", message, DeleteAllTypedWord))
            {
                HubStorageStatus = "Đã huỷ — không xoá gì.";
                return;
            }
            if (IsExporting)
            {
                HubStorageStatus = "Đang có lượt xuất — không xoá. Chờ lượt xong rồi thử lại.";
                return;
            }
            var r = await _export.DeleteAllSourceImagesAsync();
            Log($"Xoá ảnh gốc Harvest trên Hub: đã xoá {r.Deleted:N0} ảnh, giải phóng {Bytes(r.FreedBytes)}, còn {r.Remaining:N0}.");
            if (r.Deleted > 0 || r.Remaining == 0)
            {
                try
                {
                    var marked = await _export.MarkHubSourcesDeletedAsync(DateTimeOffset.Now);
                    if (marked > 0) Log($"Đã đánh dấu {marked} lượt: ảnh gốc trên Hub đã xoá.");
                }
                catch (Exception ex) { Log("Không đánh dấu được các lượt dùng ảnh trên Hub: " + ex.Message); }
                await LoadBatchesAsync();
            }
            await RefreshHubStorageAsync();
            var left = _hubStats?.SourceCount ?? r.Remaining;
            HubStorageStatus = r.Remaining == 0 && left == 0
                ? $"Đã xoá {r.Deleted:N0} ảnh ({Bytes(r.FreedBytes)}). Hub còn 0 ảnh gốc."
                : $"Đã xoá {r.Deleted:N0} ảnh nhưng Hub còn {Math.Max(r.Remaining, left):N0} ảnh gốc chưa xoá được — bấm xoá lại.";
            Log(HubStorageStatus);
        }
        catch (Exception ex)
        {
            HubStorageStatus = "Không xoá được ảnh gốc trên Hub: " + ex.Message;
            Log(HubStorageStatus);
        }
        finally { IsDeletingSources = false; }
    }

    /// <summary>Số byte đọc được: GB / MB / KB.</summary>
    internal static string Bytes(long b) => b switch
    {
        < 0 => "?",
        >= 1L << 30 => (b / (double)(1L << 30)).ToString("0.##", CultureInfo.InvariantCulture) + " GB",
        >= 1L << 20 => (b / (double)(1L << 20)).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
        _ => (b / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB",
    };

    /// <summary>Tắt app: huỷ lượt xuất đang chạy, đợi nó dọn file tạm, rồi dừng bước đệm ảnh.</summary>
    private async Task ShutdownExportAsync()
    {
        try { _exportCts?.Cancel(); } catch (ObjectDisposedException) { }
        if (_exportTask is { } t)
        {
            try { await t.ConfigureAwait(false); } catch { }
        }
        try { await _export.DisposeAsync().ConfigureAwait(false); } catch { }
    }
}
