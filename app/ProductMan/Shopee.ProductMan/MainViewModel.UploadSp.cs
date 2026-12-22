using System.Globalization;
using System.Linq;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Forms;
using Shopee.Upload.Services;

namespace Shopee.Upload;

public sealed partial class MainViewModel
{
    /// <summary>
    /// Chụp cấu hình xuất hiện hành (thư mục xuất + danh sách shop kèm nhãn / sheet / shop_id / tên Hub) cho việc "Upload sản phẩm" tự động.
    /// Đọc trực tiếp từ form đang mở nên sửa ô thư mục xuất / sheet chưa bấm Lưu vẫn áp dụng ngay. Gọi trên UI thread.
    /// </summary>
    public UploadCatalog GetUploadCatalog()
    {
        var dir = Settings.ExportDirectory?.Trim() ?? string.Empty;
        var shops = Accounts.Select(a =>
        {
            var sheet = !string.IsNullOrWhiteSpace(a.Sheet)
                ? a.Sheet.Trim()
                : !string.IsNullOrWhiteSpace(a.MatchedBulkSheet)
                    ? a.MatchedBulkSheet.Trim()
                    : ExtractMatchedBulkSheet(a.BulkSheetText);
            return new UploadShopDescriptor(
                a.Id,
                a.Label?.Trim() ?? string.Empty,
                sheet,
                string.IsNullOrWhiteSpace(a.ShopeeLogin) ? null : a.ShopeeLogin.Trim(),
                LinkedShopId(a),
                HubShopNameOf(a));
        }).ToList();
        return new UploadCatalog(dir, shops);
    }

    /// <summary>
    /// Tạo ViewModel cho form Auto Upload của tài khoản <paramref name="accountId"/> đang chọn trên ribbon Product Man.
    /// Đồng bộ trước danh sách shop mới nhất của tài khoản từ <c>pm-accounts.db</c>, tự bỏ tick các shop đã export xlsx,
    /// và nạp sẵn file Excel nguồn + danh mục cấp 1 đã dùng gần nhất. Gọi trên UI thread.
    /// </summary>
    public AutoUploadDialogViewModel CreateAutoUploadDialogViewModel(long accountId, string accountEmail)
    {
        var pmShops = _pmAccounts.ListShops(accountId);
        if (pmShops.Count > 0)
            SyncShopsFromPmAccount(accountId, pmShops, logAdded: false);

        var shopsInAccount = ChupShopChoFormUpload(accountId);

        var prereq = CheckAutoUploadPrerequisites();
        var savedCategory = _uiState.LoadAutoUploadCategory();

        return new AutoUploadDialogViewModel(
            accountId,
            accountEmail,
            shopsInAccount,
            Settings.SharedWorkbookPath,
            Settings.SharedSheetMode == SharedSheetMode.SingleSheet,
            Settings.SharedSheet,
            Settings.SharedFromRow,
            Settings.SharedToRow,
            DropOutOfStock,
            savedCategory,
            prereq,
            (path, ct) => _export.ListSheetsAsync(path, ct),
            current => Prompts.PickWorkbook(current),
            cat => _uiState.SaveAutoUploadCategory(cat),
            _tonKhoUploadNhieuShop);
    }

    /// <summary>Kiểm tra điều kiện cấu hình Product Man trước khi chạy Auto Upload (Hub, thư mục xuất, ảnh bảng size).</summary>
    internal string? CheckAutoUploadPrerequisites()
    {
        if (_export.HubProblem is { } hub) return hub;
        var dir = Settings.ExportDirectory?.Trim() ?? string.Empty;
        if (dir.Length == 0) return "Chưa cấu hình \"Thư mục ghi file xuất\" (tab Cấu hình của Product Man).";
        var sizeChart = Settings.SizeChartImagePath?.Trim() ?? string.Empty;
        if (sizeChart.Length == 0) return "Chưa chọn \"Ảnh bảng size\" (tab Cấu hình của Product Man).";
        return null;
    }

    /// <summary>
    /// Tạo bộ chạy xuất / ghép Excel cho lượt Auto Upload theo kế hoạch <paramref name="plan"/>.
    /// Chụp toàn bộ cấu hình shop &amp; cài đặt ngay trên UI thread nên chạy an toàn ở luồng nền của XemLane.
    /// </summary>
    public IAutoUploadRunner CreateAutoUploadRunner(AutoUploadPlan plan)
    {
        var settings = SellerFormMapper.ToSettings(Settings, _loaded.Settings, []);
        var skipMissingHub = Settings.SkipMissingHubImages;

        var snapshots = new Dictionary<string, (SellerAccount Account, string? ParseError)>(StringComparer.OrdinalIgnoreCase);
        var shopKeysByShopeeId = new Dictionary<long, List<string>>();

        foreach (var form in Accounts)
        {
            var errs = new List<string>();
            var acc = SellerFormMapper.ToAccount(form, errs);
            // Bản ToAccount không gắn original: gán tồn kho của lượt lên snapshot, không đụng form shop hay seller.json.
            acc.Defaults.StockPerVariation = plan.StockPerVariation;
            errs.RemoveAll(static e => e.Contains("tồn kho mỗi phân loại", StringComparison.OrdinalIgnoreCase));
            foreach (var e in acc.Defaults.Validate())
            {
                if (e.Contains("tồn kho mỗi phân loại", StringComparison.OrdinalIgnoreCase)) continue;
                errs.Add($"{form.DisplayName}: {e}");
            }
            snapshots[form.Id] = (acc, errs.Count > 0 ? errs[0] : null);
            if (acc.ShopeeShopId is { } sid)
            {
                if (!shopKeysByShopeeId.TryGetValue(sid, out var list))
                {
                    list = [];
                    shopKeysByShopeeId[sid] = list;
                }
                list.Add(ShopKeyOf(acc.ImageKey, acc.Id));
            }
        }

        // Chống trùng tiền tố tên file nếu 2 shop trong kế hoạch cùng tên hiển thị.
        var safeCounts = plan.Shops
            .GroupBy(s =>
            {
                var key = snapshots.TryGetValue(s.AccountFormId, out var snap)
                    ? ShopKeyOf(snap.Account.ImageKey, snap.Account.Id)
                    : s.AccountFormId;
                return MassUploadExporter.SafeFileName(s.Label, key);
            }, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        return new ProductManAutoUploadRunner(
            plan,
            _export,
            settings.ExportDirectory?.Trim() ?? string.Empty,
            settings.SizeChartImagePath?.Trim() ?? string.Empty,
            skipMissingHub,
            snapshots,
            shopKeysByShopeeId,
            safeCounts,
            logLine => _ui(() => Log(logLine)),
            accountFormId => _ui(() =>
            {
                if (Accounts.FirstOrDefault(a => string.Equals(a.Id, accountFormId, StringComparison.OrdinalIgnoreCase)) is { } f)
                    MarkShopExcelExported(f, true);
                _ = LoadBatchesAsync();
            }),
            GiaiSoChoUploadNhieuShopAsync);
    }

    /// <summary>
    /// Upload nhiều shop gặp SP chỉ bị sổ chặn: không mở hộp «Xuất lại SP của lượt cũ?». Tự chọn Có — gỡ sổ
    /// (và xoá file xlsx cũ đã ghi danh) rồi lượt xuất chạy lại. Token của lượt huỷ (kể cả giữa xem trước hoặc
    /// giữa các lượt gỡ) thì không gỡ / không xoá thêm và ném hủy để không xuất lại shop đó. Chỉ app đang đóng
    /// (token chưa huỷ) thì không gỡ / không xoá thêm và trở về — lần chạy lại bỏ SP còn trong sổ. Cả hai cùng
    /// lúc thì coi như huỷ token. Tab Xuất Excel vẫn hỏi hộp đó, mặc định Không.
    /// </summary>
    private Task GiaiSoChoUploadNhieuShopAsync(LedgerBlockedException ledger, MassUploadExportRequest attempt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _ui(() =>
            {
                _ = Run();
                async Task Run()
                {
                    try
                    {
                        var warnings = new List<string>();
                        await ResolveLedgerBlockedAsync(ledger, attempt, warnings, attempt.BatchId, tuChonCo: true, ct: ct).ConfigureAwait(true);
                        foreach (var w in warnings) Log("CẢNH BÁO: " + w);
                        done.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        done.TrySetException(ex);
                    }
                }
            });
        }
        catch (Exception ex)
        {
            done.TrySetException(ex);
        }
        return done.Task;
    }

    /// <summary>
    /// Bản chụp shop của tài khoản trên form đang mở — cùng trường form Auto Upload dùng khi dựng
    /// (<c>AccountFormId</c>, nhãn, login, shop_id, tên Hub, sheet đã lưu).
    /// </summary>
    private List<(string AccountFormId, string DisplayName, string Label, string? PmShopLogin, string? ShopeeLogin, long? ShopeeShopId, string? HubShopName, string? SavedSheet, bool IsExcelExported)> ChupShopChoFormUpload(long accountId)
        => OrderAccountsForDisplay(Accounts.Where(a => a.PmAccountId == accountId))
            .Select(a => (
                AccountFormId: a.Id,
                DisplayName: a.DisplayName,
                Label: a.Label?.Trim() ?? string.Empty,
                PmShopLogin: ChuoiHoacNull(a.PmShopLogin),
                ShopeeLogin: ChuoiHoacNull(a.ShopeeLogin),
                ShopeeShopId: LinkedShopId(a),
                HubShopName: HubShopNameOf(a),
                SavedSheet: SheetDaLuuChoUpload(a),
                IsExcelExported: a.IsExcelExported))
            .ToList();

    private static string? SheetDaLuuChoUpload(AccountForm a)
    {
        if (!string.IsNullOrWhiteSpace(a.Sheet)) return a.Sheet.Trim();
        if (!string.IsNullOrWhiteSpace(a.MatchedBulkSheet)) return a.MatchedBulkSheet.Trim();
        return ExtractMatchedBulkSheet(a.BulkSheetText);
    }

    private static string? ChuoiHoacNull(string? s)
    {
        var t = (s ?? "").Trim();
        return t.Length == 0 ? null : t;
    }

    private static string? ExtractMatchedBulkSheet(string? bulkSheetText)
    {
        if (string.IsNullOrWhiteSpace(bulkSheetText)) return null;
        const string prefix = "sheet: ";
        return bulkSheetText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? bulkSheetText[prefix.Length..].Trim()
            : null;
    }

    /// <summary>Cài <see cref="IAutoUploadRunner"/> dùng đúng <see cref="IExportService"/> / <see cref="MassUploadExporter"/> của màn Xuất Excel.</summary>
    private sealed class ProductManAutoUploadRunner(
        AutoUploadPlan plan,
        IExportService export,
        string exportDirectory,
        string sizeChartImagePath,
        bool skipMissingHubImages,
        Dictionary<string, (SellerAccount Account, string? ParseError)> snapshots,
        Dictionary<long, List<string>> shopKeysByShopeeId,
        Dictionary<string, int> safeCounts,
        Action<string> log,
        Action<string> markUploaded,
        Func<LedgerBlockedException, MassUploadExportRequest, CancellationToken, Task> giaiSo) : IAutoUploadRunner
    {
        private readonly Dictionary<string, string> _resolvedSheetByShopId = new(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyDictionary<string, ExportSourceReadResult> _preloaded =
            new Dictionary<string, ExportSourceReadResult>(StringComparer.OrdinalIgnoreCase);

        public string ExportDirectory => exportDirectory;

        public async Task<string?> PrepareAsync(CancellationToken ct = default)
        {
            if (export.HubProblem is { } hub) return hub;
            if (string.IsNullOrWhiteSpace(exportDirectory)) return "Chưa cấu hình \"Thư mục ghi file xuất\" (tab Cấu hình).";
            if (string.IsNullOrWhiteSpace(sizeChartImagePath)) return "Chưa chọn \"Ảnh bảng size\" (tab Cấu hình).";
            if (string.IsNullOrWhiteSpace(plan.WorkbookPath) || !File.Exists(plan.WorkbookPath))
                return $"Không thấy file Excel nguồn: {plan.WorkbookPath}";

            _resolvedSheetByShopId.Clear();
            var distinctSheets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (plan.SingleSheetMode)
            {
                var sh = (plan.SharedSheet ?? string.Empty).Trim();
                if (sh.Length == 0) return "Chưa chọn sheet dùng chung.";
                foreach (var s in plan.Shops)
                    _resolvedSheetByShopId[s.AccountFormId] = sh;
                distinctSheets.Add(sh);
            }
            else
            {
                IReadOnlyList<string> workbookSheets;
                try { workbookSheets = await export.ListSheetsAsync(plan.WorkbookPath, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { return $"Không đọc được danh sách sheet của file nguồn: {ex.Message}"; }

                foreach (var s in plan.Shops)
                {
                    string? hit;
                    if (s.SheetClearedByUser)
                    {
                        hit = null;
                    }
                    else
                    {
                        hit = !string.IsNullOrWhiteSpace(s.Sheet)
                            ? workbookSheets.FirstOrDefault(x => string.Equals(x.Trim(), s.Sheet.Trim(), StringComparison.OrdinalIgnoreCase))
                            : null;
                        hit ??= BulkExportSheetMatcher.MatchSheet(workbookSheets, s.Label, s.HubShopName, s.ShopeeLogin, s.PmShopLogin);
                    }
                    if (hit is not null)
                    {
                        _resolvedSheetByShopId[s.AccountFormId] = hit;
                        distinctSheets.Add(hit);
                    }
                }
                if (distinctSheets.Count == 0)
                    return $"Không có shop nào trong danh sách đã chọn khớp tên sheet trong {Path.GetFileName(plan.WorkbookPath)}.";
            }

            try
            {
                _preloaded = await export.ReadSourcesBatchAsync(plan.WorkbookPath, distinctSheets.ToList(), plan.FromRow, plan.ToRow, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                return $"Không đọc được file Excel nguồn: {ex.Message}";
            }

            log($"[Auto Upload] Đã đọc sẵn {distinctSheets.Count} sheet từ {Path.GetFileName(plan.WorkbookPath)} cho {plan.Shops.Count} shop (ngành: {plan.CategoryName}).");
            return null;
        }

        public async Task<AutoUploadShopExportResult> ExportShopAsync(
            AutoUploadShopTarget shop,
            string templatePath,
            long? verifiedShopeeShopId,
            Action<string>? onProgress,
            CancellationToken ct = default)
        {
            if (!_resolvedSheetByShopId.TryGetValue(shop.AccountFormId, out var sheet) || string.IsNullOrWhiteSpace(sheet))
                return new AutoUploadShopExportResult(false, [], $"Không tìm thấy sheet trùng tên cho {shop.Label} trong {Path.GetFileName(plan.WorkbookPath)}.");

            if (!snapshots.TryGetValue(shop.AccountFormId, out var snap))
                return new AutoUploadShopExportResult(false, [], $"Không thấy cấu hình shop {shop.Label} ({shop.AccountFormId}).");

            if (snap.ParseError is not null)
                return new AutoUploadShopExportResult(false, [], snap.ParseError);

            ExportSource? preloadedSource = null;
            if (_preloaded.TryGetValue(sheet, out var readRes))
            {
                if (readRes.Error is { } sheetErr)
                    return new AutoUploadShopExportResult(false, [], $"Đọc sheet \"{sheet}\" lỗi: {sheetErr}");
                preloadedSource = readRes.Source;
            }

            var account = snap.Account;
            var shopKey = ShopKeyOf(account.ImageKey, account.Id);
            var safeName = MassUploadExporter.SafeFileName(account.Label, shopKey);
            var effectiveLabel = safeCounts.TryGetValue(safeName, out var cnt) && cnt > 1
                ? $"{(string.IsNullOrWhiteSpace(account.Label) ? account.Id : account.Label.Trim())}-{account.Id}"
                : account.Label;

            var effectiveShopId = verifiedShopeeShopId ?? account.ShopeeShopId;
            IReadOnlyList<string>? shopKeysOfShopee = null;
            if (effectiveShopId is { } sid)
            {
                lock (shopKeysByShopeeId)
                {
                    if (!shopKeysByShopeeId.TryGetValue(sid, out var keys))
                    {
                        keys = [shopKey];
                        shopKeysByShopeeId[sid] = keys;
                    }
                    else if (!keys.Contains(shopKey, StringComparer.OrdinalIgnoreCase))
                    {
                        keys.Add(shopKey);
                    }
                    shopKeysOfShopee = keys.ToArray();
                }
            }

            var batchId = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
            var request = new MassUploadExportRequest(
                batchId,
                shopKey,
                effectiveLabel,
                plan.WorkbookPath,
                sheet,
                plan.FromRow,
                plan.ToRow,
                [templatePath],
                sizeChartImagePath,
                account.Defaults,
                exportDirectory,
                AllowTemplateShopChange: true,
                MissingHubImages: skipMissingHubImages ? MissingHubImagePolicy.SkipProduct : MissingHubImagePolicy.DownloadFromCdn,
                ShopeeShopId: effectiveShopId,
                ExportExistingOnShopee: false,
                SkipShopeeCheckOnHubError: false,
                ShopKeysOfShopeeShop: shopKeysOfShopee,
                AllowTemplateShopeeShopMismatch: true,
                AllowUnsyncedShopee: true,
                DropOutOfStock: plan.DropOutOfStock,
                ReplaceLedgerBatches: false,
                IgnoreTemplateShopId: false,
                PreloadedSource: preloadedSource);

            var progress = new Progress<ExportProgress>(p =>
            {
                try
                {
                    var text = p.Total > 0 ? $"Ghép Excel ({StepName(p.Step)} {p.Done}/{p.Total}): {p.Message}" : $"Ghép Excel: {p.Message}";
                    onProgress?.Invoke(text);
                }
                catch { /* tiến độ là phụ */ }
            });

            try
            {
                var attempt = request;
                MassUploadExportResult result;
                while (true)
                {
                    try
                    {
                        result = await export.ExportAsync(attempt, progress, ct).ConfigureAwait(false);
                        break;
                    }
                    catch (LedgerBlockedException ledger) when (!attempt.ReplaceLedgerBatches)
                    {
                        ct.ThrowIfCancellationRequested();
                        await giaiSo(ledger, attempt, ct).ConfigureAwait(false);
                        attempt = attempt with { ReplaceLedgerBatches = true };
                    }
                }
                var summary = $"sheet \"{sheet}\": xuất {result.ExportedItems} SP / {result.Files.Count} file"
                    + (result.AlreadyOnShopee is { Count: > 0 } dup ? $" · đã có {dup.Count}" : "")
                    + (result.MissingTemplates.Count > 0 ? $" · khác ngành {result.MissingTemplates.Sum(m => m.Items.Count)}" : "")
                    + (result.NotHarvested.Count > 0 ? $" · chưa cào {result.NotHarvested.Count}" : "");
                log($"[Auto Upload] {shop.Label}: {summary}");
                return new AutoUploadShopExportResult(
                    Ok: true,
                    Files: result.Files,
                    Summary: result.Files.Count > 0 ? summary : $"Không có SP mới cần upload ({summary}).",
                    NothingToUpload: result.Files.Count == 0);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                log($"[Auto Upload] {shop.Label}: lỗi ghép Excel — {ex.Message}");
                return new AutoUploadShopExportResult(false, [], $"Ghép Excel lỗi: {ex.Message}");
            }
        }

        public void MarkShopUploaded(string accountFormId)
        {
            try { markUploaded(accountFormId); }
            catch { /* đánh dấu là phụ */ }
        }
    }
}
