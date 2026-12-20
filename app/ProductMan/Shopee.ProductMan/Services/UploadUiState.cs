using System.Text;
using System.Text.Json;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Upload.Services;

/// <summary>Trạng thái giao diện lưu CỤC BỘ trên máy: màn đang mở (GĐ10b) và danh sách id shop check đơn mà user đã xoá khỏi danh sách (để
/// không tự thêm lại). File riêng (<c>upload\ui-state.json</c>), không lẫn vào <c>seller-accounts.json</c>. <c>null</c> đường dẫn = chỉ nhớ
/// trong bộ nhớ (test). Đọc / ghi lỗi thì bỏ qua — chỉ là tiện ích. Ghi luôn ghi CẢ HAI phần để phần này không xoá mất phần kia.</summary>
public sealed class UploadUiState(string? path)
{
    private readonly object _lock = new();
    private string? _screen;
    private readonly HashSet<long> _deletedOrdersShopIds = [];
    private readonly HashSet<long> _autoLinkedSellerShopIds = [];
    private readonly HashSet<long> _pendingDeleteSellerShopIds = [];
    private readonly HashSet<string> _exportedExcelShopIds = new(StringComparer.OrdinalIgnoreCase);
    private string? _autoUploadCategory;
    private string? _ganVideoSourcePath;
    private string? _ganVideoSourceSheet;
    private bool _loaded;
    private int? _pageSize;

    /// <summary>File mặc định: <c>&lt;SuitePaths.WorkspaceRoot&gt;\upload\ui-state.json</c> (kho cũ của Product Man, xem <see cref="ProductManPaths"/>).</summary>
    public static string DefaultPath() => ProductManPaths.UiStateFile;

    /// <summary>Đọc file một lần (lỗi / file hỏng → coi như trống).</summary>
    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        if (path is null) return;
        try
        {
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            // File sửa tay / hỏng: gốc không phải object thì coi như chưa lưu (TryGetProperty trên mảng / số sẽ ném).
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            if (doc.RootElement.TryGetProperty("screen", out var s) && s.ValueKind == JsonValueKind.String) _screen = s.GetString();
            if (doc.RootElement.TryGetProperty("pageSize", out var ps) && ps.ValueKind == JsonValueKind.Number && ps.TryGetInt32(out var psv)) _pageSize = psv;
            if (doc.RootElement.TryGetProperty("deletedOrdersShopIds", out var d) && d.ValueKind == JsonValueKind.Array)
                foreach (var e in d.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var id)) _deletedOrdersShopIds.Add(id);
            if (doc.RootElement.TryGetProperty("autoLinkedSellerShopIds", out var al) && al.ValueKind == JsonValueKind.Array)
                foreach (var e in al.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var sid)) _autoLinkedSellerShopIds.Add(sid);
            if (doc.RootElement.TryGetProperty("pendingDeleteSellerShopIds", out var pd) && pd.ValueKind == JsonValueKind.Array)
                foreach (var e in pd.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var pid) && pid > 0) _pendingDeleteSellerShopIds.Add(pid);
            if (doc.RootElement.TryGetProperty("exportedExcelShopIds", out var ex) && ex.ValueKind == JsonValueKind.Array)
                foreach (var e in ex.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } id) _exportedExcelShopIds.Add(id);
            if (doc.RootElement.TryGetProperty("autoUploadCategory", out var cat) && cat.ValueKind == JsonValueKind.String)
                _autoUploadCategory = cat.GetString();
            if (doc.RootElement.TryGetProperty("ganVideoSourcePath", out var gvp) && gvp.ValueKind == JsonValueKind.String)
                _ganVideoSourcePath = VideoSourceReader.NormalizeSourceText(gvp.GetString()) is { Length: > 0 } np ? np : null;
            if (doc.RootElement.TryGetProperty("ganVideoSourceSheet", out var gvs) && gvs.ValueKind == JsonValueKind.String)
                _ganVideoSourceSheet = VideoSourceReader.NormalizeSheetKey(gvs.GetString()) is { Length: > 0 } ns ? ns : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* coi như trống */ }
    }

    /// <summary>Màn đã lưu (tên enum <see cref="AppScreen"/>); null = chưa có.</summary>
    public string? LoadScreen()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return _screen;
        }
    }

    public void SaveScreen(string screen)
    {
        lock (_lock)
        {
            EnsureLoaded();
            _screen = screen;
            Write();
        }
    }

    /// <summary>Cỡ trang lưới SP đã nhớ; null = chưa có.</summary>
    public int? LoadPageSize()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return _pageSize;
        }
    }

    public void SavePageSize(int size)
    {
        lock (_lock)
        {
            EnsureLoaded();
            if (_pageSize == size) return;
            _pageSize = size;
            Write();
        }
    }

    /// <summary>Id shop check đơn user đã xoá khỏi danh sách — không tự thêm lại.</summary>
    public IReadOnlyCollection<long> LoadDeletedOrdersShopIds()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return [.. _deletedOrdersShopIds];
        }
    }

    public void AddDeletedOrdersShopId(long id)
    {
        lock (_lock)
        {
            EnsureLoaded();
            if (_deletedOrdersShopIds.Add(id)) Write();
        }
    }

    /// <summary>Shop bán (Hub) đã được tự ghép / đã thấy có ghép — không tự ghép lại nếu người dùng bỏ ghép sau đó (cờ <c>sp_da_tu_ghep</c> cũ của check đơn).</summary>
    public IReadOnlyCollection<long> LoadAutoLinkedSellerShopIds()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return [.. _autoLinkedSellerShopIds];
        }
    }

    public void AddAutoLinkedSellerShopIds(IEnumerable<long> ids)
    {
        lock (_lock)
        {
            EnsureLoaded();
            var doi = false;
            foreach (var id in ids) doi |= _autoLinkedSellerShopIds.Add(id);
            if (doi) Write();
        }
    }

    /// <summary>Các <c>shop_id</c> Shopee đang chờ xoá kho SP trên Hub (bền qua restart để tự retry khi mạng / Hub lỗi).</summary>
    public IReadOnlyCollection<long> LoadPendingDeleteSellerShopIds()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return [.. _pendingDeleteSellerShopIds];
        }
    }

    public void AddPendingDeleteSellerShopIds(IEnumerable<long> ids)
    {
        lock (_lock)
        {
            EnsureLoaded();
            var doi = false;
            foreach (var id in ids)
                if (id > 0) doi |= _pendingDeleteSellerShopIds.Add(id);
            if (doi) Write();
        }
    }

    public void RemovePendingDeleteSellerShopIds(IEnumerable<long> ids)
    {
        lock (_lock)
        {
            EnsureLoaded();
            var doi = false;
            foreach (var id in ids) doi |= _pendingDeleteSellerShopIds.Remove(id);
            if (doi) Write();
        }
    }

    /// <summary>Danh sách Id shop (<c>AccountForm.Id</c>) đã đánh dấu xuất file Excel.</summary>
    public IReadOnlyCollection<string> LoadExportedExcelShopIds()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return [.. _exportedExcelShopIds];
        }
    }

    public void SetExportedExcelShopId(string shopId, bool exported)
    {
        if (string.IsNullOrWhiteSpace(shopId)) return;
        lock (_lock)
        {
            EnsureLoaded();
            var changed = exported ? _exportedExcelShopIds.Add(shopId) : _exportedExcelShopIds.Remove(shopId);
            if (changed) Write();
        }
    }

    public void ClearExportedExcelShopIds()
    {
        lock (_lock)
        {
            EnsureLoaded();
            if (_exportedExcelShopIds.Count == 0) return;
            _exportedExcelShopIds.Clear();
            Write();
        }
    }

    /// <summary>Danh mục cấp 1 gần nhất đã chọn trong form Auto Upload; null = chưa lưu.</summary>
    public string? LoadAutoUploadCategory()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return _autoUploadCategory;
        }
    }

    public void SaveAutoUploadCategory(string? category)
    {
        var next = string.IsNullOrWhiteSpace(category) ? null : category.Trim();
        lock (_lock)
        {
            EnsureLoaded();
            if (string.Equals(_autoUploadCategory, next, StringComparison.Ordinal)) return;
            _autoUploadCategory = next;
            Write();
        }
    }

    /// <summary>Nguồn SKU gắn video đã lưu (link Google Sheet hoặc đường dẫn <c>.xlsx</c> + tên sheet); chưa lưu → <c>(null, null)</c>.</summary>
    public (string? SourcePath, string? SheetName) LoadGanVideoSource()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return (_ganVideoSourcePath, _ganVideoSourceSheet);
        }
    }

    public void SaveGanVideoSource(string? sourcePath, string? sheetName)
    {
        var normPath = VideoSourceReader.NormalizeSourceText(sourcePath);
        var normSheet = VideoSourceReader.NormalizeSheetKey(sheetName);
        var nextPath = normPath.Length == 0 ? null : normPath;
        var nextSheet = normSheet.Length == 0 ? null : normSheet;
        lock (_lock)
        {
            EnsureLoaded();
            if (string.Equals(_ganVideoSourcePath, nextPath, StringComparison.Ordinal)
                && string.Equals(_ganVideoSourceSheet, nextSheet, StringComparison.Ordinal))
                return;
            _ganVideoSourcePath = nextPath;
            _ganVideoSourceSheet = nextSheet;
            Write();
        }
    }

    private void Write()
    {
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                screen = _screen,
                pageSize = _pageSize,
                deletedOrdersShopIds = _deletedOrdersShopIds.Order().ToArray(),
                autoLinkedSellerShopIds = _autoLinkedSellerShopIds.Order().ToArray(),
                pendingDeleteSellerShopIds = _pendingDeleteSellerShopIds.Order().ToArray(),
                exportedExcelShopIds = _exportedExcelShopIds.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                autoUploadCategory = _autoUploadCategory,
                ganVideoSourcePath = _ganVideoSourcePath,
                ganVideoSourceSheet = _ganVideoSourceSheet,
            }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* không lưu được thì lần sau mở màn mặc định */ }
    }
}
