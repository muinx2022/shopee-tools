using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.Infrastructure;
using Shopee.Core.MassUpload.Export;
using Shopee.Core.MassUpload.Images;

namespace Shopee.Upload.Services;

/// <summary>Phần chạy thật của panel "Xuất xlsx" (GĐ8). App thật: <see cref="ExportService"/>; test tiêm bản giả.</summary>
public interface IExportService : IAsyncDisposable
{
    /// <summary>Lý do chưa xuất được vì Hub (chưa cấu hình kết nối…); null = sẵn sàng.</summary>
    string? HubProblem { get; }

    /// <summary>Đường dẫn file Hub mà app đọc (để chỉ user chỗ cấu hình).</summary>
    string HubConfigPath { get; }

    Task<MassUploadExportResult> ExportAsync(MassUploadExportRequest request, IProgress<ExportProgress> progress, CancellationToken ct);

    Task<IReadOnlyList<ExportBatchInfo>> ListBatchesAsync(CancellationToken ct = default);

    Task<BatchClearResult> ClearBatchAsync(string batchId, CancellationToken ct = default);

    /// <summary>Tên sheet của file Excel nguồn (đọc chia sẻ, như Harvest). Ném khi không đọc được.</summary>
    Task<IReadOnlyList<string>> ListSheetsAsync(string workbookPath, CancellationToken ct = default);

    /// <summary>Một dòng mô tả file mẫu (loại, ngành, shop) hoặc lỗi đọc.</summary>
    Task<string> DescribeTemplateAsync(string path, CancellationToken ct = default);

    /// <summary>Nút "Làm lại ảnh lỗi": đưa mọi ảnh <c>failed</c> của shop về chờ làm lại. Trả số ảnh.</summary>
    Task<int> RetryFailedImagesAsync(string shopKey, CancellationToken ct = default);

    /// <summary>(GĐ9) Dung lượng Hub: ổ đĩa, kho ảnh gốc, kho ảnh tạm. Ném khi chưa nối Hub / Hub lỗi.</summary>
    Task<SourceImageStatsResponse> GetHubStorageAsync(CancellationToken ct = default);

    /// <summary>(GĐ9) Xoá SẠCH kho ảnh gốc Harvest trên Hub — gọi viên phải hỏi người dùng trước.</summary>
    Task<SourceImageDeleteAllResponse> DeleteAllSourceImagesAsync(CancellationToken ct = default);

    /// <summary>(GĐ9) Số lượt đã xuất (máy này) có ảnh SP là link Hub, chưa bị đánh "kho gốc đã xoá".</summary>
    Task<int> CountBatchesUsingHubSourcesAsync(CancellationToken ct = default);

    /// <summary>(GĐ9) Đánh các lượt đó: kho ảnh gốc trên Hub đã xoá lúc <paramref name="at"/>. Trả số lượt.</summary>
    Task<int> MarkHubSourcesDeletedAsync(DateTimeOffset at, CancellationToken ct = default);

    /// <summary>(GĐ10) Đếm trước (không xuất) số SP của lượt sắp xuất bị coi là "đã có trên Shopee" (Hub + sổ SKU đã xuất).</summary>
    Task<ShopeeExistingPreview> CountExistingOnShopeeAsync(MassUploadExportRequest request, CancellationToken ct = default);

    /// <summary>(GĐ10) Xem trước việc gỡ sổ của một lượt: SKU đã thấy trên Shopee, SKU còn ở lượt khác, số SKU thực sự được mở chặn, shop đã
    /// đồng bộ sau lượt chưa. Không xoá gì.</summary>
    Task<UnblockPreview> PreviewUnblockBatchAsync(string batchId, long? shopeeShopId, IReadOnlyList<string> shopKeys, CancellationToken ct = default);

    /// <summary>(GĐ10) Số SKU của lượt đang nằm trong sổ SKU đã xuất.</summary>
    Task<int> CountBatchExportedSkusAsync(string batchId, CancellationToken ct = default);

    /// <summary>(GĐ10) "Lượt này không đẩy lên Shopee": xoá các SKU của lượt khỏi sổ SKU đã xuất. Trả số dòng.</summary>
    Task<int> DeleteBatchExportedSkusAsync(string batchId, CancellationToken ct = default);

    /// <summary>(v7) Đường dẫn các file Excel mà lượt đã ghi danh (rỗng = lượt cũ trước v7, hoặc đã xoá danh sách).</summary>
    Task<IReadOnlyList<string>> ListBatchFilesAsync(string batchId, CancellationToken ct = default);

    /// <summary>(v7) Xoá danh sách file của lượt (sau khi đã xử lý xoá file). Trả số dòng.</summary>
    Task<int> ForgetBatchFilesAsync(string batchId, CancellationToken ct = default);

    /// <summary>Đọc sẵn nhiều sheet từ cùng một file Excel nguồn (mở file 1 lần cho xuất hàng loạt). Mặc định trả rỗng để bản giả cũ không phải cài thêm.</summary>
    Task<IReadOnlyDictionary<string, ExportSourceReadResult>> ReadSourcesBatchAsync(
        string workbookPath, IReadOnlyList<string> sheets, int fromRow, int toRow, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, ExportSourceReadResult>>(
            new Dictionary<string, ExportSourceReadResult>(StringComparer.OrdinalIgnoreCase));

    /// <summary>Đọc sẵn nhiều sheet kèm cờ giữ dòng trùng link (<paramref name="allowDuplicateLinks"/>). Mặc định chuyển về bản 5 tham số để bản giả cũ không phải cài thêm.</summary>
    Task<IReadOnlyDictionary<string, ExportSourceReadResult>> ReadSourcesBatchAsync(
        string workbookPath, IReadOnlyList<string> sheets, int fromRow, int toRow, bool allowDuplicateLinks, CancellationToken ct = default) =>
        ReadSourcesBatchAsync(workbookPath, sheets, fromRow, toRow, ct);
}

/// <summary>
/// Bản thật (GĐ8): sổ <c>upload.db</c> (<see cref="UploadStore"/>), bước đệm ảnh (<see cref="ImagePrepWorker"/> — tải ảnh gốc từ CDN
/// Shopee bằng IP máy, đổi MD5, đưa lên kho ảnh Hub), Hub qua <see cref="CoordinationRuntime.Client"/>. Hub là Hub CHUNG của cả app (cấu hình của Suite — <see cref="CoordinationRuntime"/>; module này KHÔNG đụng
/// <c>ClientOnly</c>/<c>ClientStore</c>). Worker chỉ chạy khi có lượt xuất.
/// </summary>
public sealed class ExportService : IExportService
{
    private readonly UploadStore _store;
    private readonly HttpClient _fetch;
    private readonly ImagePrepWorker _worker;
    private readonly MassUploadExporter _exporter;
    private readonly Func<HubClient?> _hub;
    private readonly Action<string>? _log;

    /// <param name="log">Log một dòng (luồng nền).</param>
    public ExportService(Action<string>? log = null, string? dbPath = null, Func<HubClient?>? hub = null, HttpClient? fetch = null,
        ImagePrepWorkerOptions? workerOptions = null)
    {
        _log = log;
        _hub = hub ?? (() => CoordinationRuntime.Client);
        _store = new UploadStore(dbPath ?? UploadStore.DefaultDbPath(), log: log);
        _fetch = fetch ?? ImagePrepWorker.CreateFetchClient();
        _worker = new ImagePrepWorker(_store, _hub, _fetch, workerOptions, log);
        _exporter = new MassUploadExporter(_store, _worker, async (ids, ct) =>
            _hub() is { } client
                ? await client.GetHarvestedByItemsAsync(ids, ct).ConfigureAwait(false)
                : throw new InvalidOperationException("Chưa nối Hub."), log: log, hubLinks: HubLinksAsync,
            shopeeExisting: async (shopId, skus, ct) => _hub() is { } client
                ? await client.GetSellerShopBySkuAsync(shopId, skus, ct).ConfigureAwait(false)
                : throw new InvalidOperationException("Chưa nối Hub."),
            hubLinksBatch: HubLinksBatchAsync);
    }

    /// <summary>Sổ <c>upload.db</c> của app (máy chủ video đọc sổ SKU đã xuất ở đây — GĐ11a).</summary>
    public UploadStore Store => _store;

    public string? HubProblem => _hub() is null
        ? $"Chưa nối Hub — cấu hình Hub ở tab Cài đặt của app (file {HubConfigPath}), bấm lưu rồi thử lại."
        : null;

    public string HubConfigPath => HubClientConfigStore.Shared.FilePath;

    public Task<MassUploadExportResult> ExportAsync(MassUploadExportRequest request, IProgress<ExportProgress> progress,
        CancellationToken ct) => _exporter.RunAsync(request, progress, ct);

    /// <summary>Đã đánh các lượt "running" sót lại của lần chạy trước (app tắt giữa lượt) chưa.</summary>
    private bool _interruptedMarked;

    public async Task<IReadOnlyList<ExportBatchInfo>> ListBatchesAsync(CancellationToken ct = default)
    {
        if (!_interruptedMarked)
        {
            // Lần đọc đầu (lúc mở app, chưa có lượt nào của phiên này): app chặn chạy 2 bản nên "running" = lượt cũ bị tắt ngang.
            await _store.MarkInterruptedBatchesAsync(ct).ConfigureAwait(false);
            _interruptedMarked = true;
            // Thư mục tạm .dang-xuat-<lượt> còn sót của lượt huỷ / lỗi (app tắt / dọn hụt) → dọn, không được thì báo.
            var all = await _store.ListBatchesAsync(int.MaxValue, ct).ConfigureAwait(false);
            foreach (var m in MassUploadExporter.CleanupStaleStaging(all)) _log?.Invoke("[xuất] " + m);
        }
        return await _store.ListBatchesAsync(ct: ct).ConfigureAwait(false);
    }

    public Task<BatchClearResult> ClearBatchAsync(string batchId, CancellationToken ct = default) =>
        _hub() is { } client
            ? _store.ClearBatchAsync(batchId, client, ct)
            : throw new InvalidOperationException(HubProblem);

    public Task<IReadOnlyList<string>> ListSheetsAsync(string workbookPath, CancellationToken ct = default) =>
        Task.Run(() => HarvestWorkbookReader.ListSheetNames(workbookPath), ct);

    public Task<string> DescribeTemplateAsync(string path, CancellationToken ct = default) => Task.Run(() =>
    {
        var (templates, errors) = ExportTemplates.Load([path]);
        return templates.Count == 1 ? templates[0].Describe() : "lỗi: " + string.Join(" ", errors);
    }, ct);

    public Task<int> RetryFailedImagesAsync(string shopKey, CancellationToken ct = default) => _store.RetryFailedAsync(shopKey, ct);

    /// <summary>(GĐ9) Link ảnh gốc trên Hub cho lượt xuất (HubClient tự chia lô 200 id). Hub trả lỗi → ném để lượt đi đường cũ
    /// kèm cảnh báo.</summary>
    private async Task<HubImageLinks> HubLinksAsync(string shopKey, IReadOnlyList<string> ids, CancellationToken ct)
    {
        var client = _hub() ?? throw new InvalidOperationException("Chưa nối Hub.");
        var (status, body, error) = await client.GetSourceImageLinksAsync(shopKey, ids, ct).ConfigureAwait(false);
        if (body is null)
            throw new HttpRequestException($"Hub trả {(int)status}{(error is null ? "" : " " + error)} khi lấy link ảnh gốc");
        var urls = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in body.Items) urls[item.Id] = item.Url;
        return new HubImageLinks(urls, body.Missing);
    }

    private async Task<IReadOnlyDictionary<string, HubImageLinks>> HubLinksBatchAsync(
        IReadOnlyList<(string ShopKey, IReadOnlyList<string> Ids)> groups, CancellationToken ct)
    {
        var client = _hub() ?? throw new InvalidOperationException("Chưa nối Hub.");
        var req = groups.Select(g => (g.ShopKey, (IEnumerable<string>)g.Ids)).ToList();
        var (status, body, error) = await client.GetSourceImageLinksBatchAsync(req, ct).ConfigureAwait(false);
        if (body is null)
            throw new HttpRequestException($"Hub trả {(int)status}{(error is null ? "" : " " + error)} khi lấy link ảnh gốc theo lô");
        var map = new Dictionary<string, HubImageLinks>(body.Groups.Count, StringComparer.Ordinal);
        foreach (var g in body.Groups)
        {
            var urls = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in g.Items) urls[item.Id] = item.Url;
            map[g.ShopKey] = new HubImageLinks(urls, g.Missing);
        }
        return map;
    }

    public Task<SourceImageStatsResponse> GetHubStorageAsync(CancellationToken ct = default) =>
        (_hub() ?? throw new InvalidOperationException(HubProblem)).GetSourceImageStatsAsync(ct);

    public Task<SourceImageDeleteAllResponse> DeleteAllSourceImagesAsync(CancellationToken ct = default) =>
        (_hub() ?? throw new InvalidOperationException(HubProblem)).DeleteAllSourceImagesAsync(ct);

    public Task<int> CountBatchesUsingHubSourcesAsync(CancellationToken ct = default) => _store.CountBatchesUsingHubSourcesAsync(ct);

    public Task<int> MarkHubSourcesDeletedAsync(DateTimeOffset at, CancellationToken ct = default) =>
        _store.MarkHubSourcesDeletedAsync(at, ct);

    public Task<ShopeeExistingPreview> CountExistingOnShopeeAsync(MassUploadExportRequest request, CancellationToken ct = default) =>
        _exporter.CountExistingOnShopeeAsync(request, ct);

    public Task<UnblockPreview> PreviewUnblockBatchAsync(string batchId, long? shopeeShopId, IReadOnlyList<string> shopKeys, CancellationToken ct = default) =>
        _exporter.PreviewUnblockBatchAsync(batchId, shopeeShopId, shopKeys, ct);

    public Task<int> CountBatchExportedSkusAsync(string batchId, CancellationToken ct = default) => _store.CountExportedSkusOfBatchAsync(batchId, ct);

    public Task<int> DeleteBatchExportedSkusAsync(string batchId, CancellationToken ct = default) =>
        _store.DeleteExportedSkusOfBatchAsync(batchId, ct);

    public Task<IReadOnlyList<string>> ListBatchFilesAsync(string batchId, CancellationToken ct = default) =>
        _store.ListExportFilesOfBatchAsync(batchId, ct);

    public Task<int> ForgetBatchFilesAsync(string batchId, CancellationToken ct = default) => _store.DeleteExportFilesOfBatchAsync(batchId, ct);

    public Task<IReadOnlyDictionary<string, ExportSourceReadResult>> ReadSourcesBatchAsync(
        string workbookPath, IReadOnlyList<string> sheets, int fromRow, int toRow, CancellationToken ct = default) =>
        ExportSourceReader.ReadManyAsync(workbookPath, sheets, fromRow, toRow, ct, allowDuplicateLinks: true);

    public Task<IReadOnlyDictionary<string, ExportSourceReadResult>> ReadSourcesBatchAsync(
        string workbookPath, IReadOnlyList<string> sheets, int fromRow, int toRow, bool allowDuplicateLinks, CancellationToken ct = default) =>
        ExportSourceReader.ReadManyAsync(workbookPath, sheets, fromRow, toRow, ct, allowDuplicateLinks: allowDuplicateLinks);

    public async ValueTask DisposeAsync()
    {
        await _worker.StopAsync().ConfigureAwait(false);
        _fetch.Dispose();
    }
}

/// <summary>Bản rỗng khi app không dựng panel xuất (test cũ của GĐ5): không đọc / ghi gì.</summary>
public sealed class DisabledExportService : IExportService
{
    public static readonly DisabledExportService Instance = new();

    public string? HubProblem => "Chưa bật xuất file.";
    public string HubConfigPath => "";

    public Task<MassUploadExportResult> ExportAsync(MassUploadExportRequest request, IProgress<ExportProgress> progress,
        CancellationToken ct) => throw new InvalidOperationException(HubProblem);

    public Task<IReadOnlyList<ExportBatchInfo>> ListBatchesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ExportBatchInfo>>([]);

    public Task<BatchClearResult> ClearBatchAsync(string batchId, CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<IReadOnlyList<string>> ListSheetsAsync(string workbookPath, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<string> DescribeTemplateAsync(string path, CancellationToken ct = default) => Task.FromResult("");

    public Task<int> RetryFailedImagesAsync(string shopKey, CancellationToken ct = default) => Task.FromResult(0);

    public Task<SourceImageStatsResponse> GetHubStorageAsync(CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<SourceImageDeleteAllResponse> DeleteAllSourceImagesAsync(CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<int> CountBatchesUsingHubSourcesAsync(CancellationToken ct = default) => Task.FromResult(0);

    public Task<int> MarkHubSourcesDeletedAsync(DateTimeOffset at, CancellationToken ct = default) => Task.FromResult(0);

    public Task<ShopeeExistingPreview> CountExistingOnShopeeAsync(MassUploadExportRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ShopeeExistingPreview(0, 0, null));

    public Task<UnblockPreview> PreviewUnblockBatchAsync(string batchId, long? shopeeShopId, IReadOnlyList<string> shopKeys, CancellationToken ct = default) =>
        Task.FromResult(new UnblockPreview(0, 0, 0, 0, null, true, null, null, null));

    public Task<int> CountBatchExportedSkusAsync(string batchId, CancellationToken ct = default) => Task.FromResult(0);

    public Task<int> DeleteBatchExportedSkusAsync(string batchId, CancellationToken ct = default) => Task.FromResult(0);

    public Task<IReadOnlyList<string>> ListBatchFilesAsync(string batchId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<int> ForgetBatchFilesAsync(string batchId, CancellationToken ct = default) => Task.FromResult(0);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
