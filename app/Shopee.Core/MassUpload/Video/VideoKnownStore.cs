using System.Globalization;
using System.Text.Json.Nodes;
using Shopee.Core.Infrastructure;

namespace Shopee.Core.MassUpload.Video;

/// <summary>
/// Kho nhớ bền liên tiến trình các <c>productId</c> đã biết có video theo <c>shopId</c>, lưu cục bộ tại
/// <c>&lt;SuitePaths.Root&gt;\upload\video-known.json</c> (không đồng bộ) để sống sót khi đổi profile / thư mục extension.
/// </summary>
public sealed class VideoKnownStore
{
    public const string FileName = "video-known.json";
    public const int MaxIdsPerShop = 50_000;

    private readonly string? _filePath;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private readonly Dictionary<long, List<long>> _shops = [];
    private bool _unloadedDueToIo;

    public static string DefaultPath() => Path.Combine(SuitePaths.WorkspaceModuleDir("upload"), FileName);

    /// <param name="filePath">null = chỉ lưu trong bộ nhớ (mặc định cho test, không ghi ra %APPDATA%).</param>
    public VideoKnownStore(string? filePath = null, Action<string>? log = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        _log = log;
        if (_filePath is not null) LoadNoThrow(_filePath);
    }

    public IReadOnlyList<long> Get(long shopId)
    {
        if (shopId <= 0) return Array.Empty<long>();
        lock (_gate)
        {
            return _shops.TryGetValue(shopId, out var list) && list.Count > 0
                ? list.ToArray()
                : Array.Empty<long>();
        }
    }

    /// <summary>
    /// Thêm các ID dương cho <paramref name="shopId"/> (bỏ ID &lt;= 0); ID mới hoặc thêm lại được đưa xuống cuối (mới nhất),
    /// cắt giữ tối đa <see cref="MaxIdsPerShop"/> ID cuối. Trả tổng số ID đang nhớ của shop.
    /// </summary>
    public int Add(long shopId, IEnumerable<long> productIds)
    {
        if (shopId <= 0) return 0;
        var incoming = new List<long>();
        if (productIds is not null)
        {
            foreach (var id in productIds)
            {
                if (id > 0) incoming.Add(id);
            }
        }

        lock (_gate)
        {
            var recoveredFromDisk = false;
            if (_unloadedDueToIo && _filePath is not null)
                recoveredFromDisk = TryRecoverAndMergeFromDiskUnderLock(_filePath);

            if (!_shops.TryGetValue(shopId, out var list))
                list = [];

            if (incoming.Count == 0)
            {
                if (recoveredFromDisk && !_unloadedDueToIo && _filePath is not null)
                    SaveAtomicNoThrow(_filePath);
                return list.Count;
            }

            // Giữ lần xuất hiện sau cùng của mỗi ID trong đợt thêm mới (giống makeVideoKnown ở extension).
            var next = MergeOrdered(list, incoming);

            var changed = next.Count != list.Count || !next.SequenceEqual(list);
            if (changed)
            {
                _shops[shopId] = next;
                list = next;
            }
            if ((changed || recoveredFromDisk) && _filePath is not null && !_unloadedDueToIo)
                SaveAtomicNoThrow(_filePath);
            return list.Count;
        }
    }

    private static List<long> MergeOrdered(List<long> older, IReadOnlyList<long> newer)
    {
        var newerLatest = new List<long>(newer.Count);
        var newerSet = new HashSet<long>();
        for (var i = newer.Count - 1; i >= 0; i--)
        {
            var id = newer[i];
            if (id > 0 && newerSet.Add(id))
                newerLatest.Add(id);
        }
        newerLatest.Reverse();

        var next = new List<long>(older.Count + newerLatest.Count);
        foreach (var existing in older)
        {
            if (existing > 0 && !newerSet.Contains(existing))
                next.Add(existing);
        }
        next.AddRange(newerLatest);
        if (next.Count > MaxIdsPerShop)
            next.RemoveRange(0, next.Count - MaxIdsPerShop);
        return next;
    }

    private static string ReadTextWithRetry(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex) when (attempt < 2 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(25);
            }
        }
    }

    private Dictionary<long, List<long>> ParseShops(string json, out bool invalidFormat)
    {
        invalidFormat = false;
        var parsed = new Dictionary<long, List<long>>();
        var root = JsonNode.Parse(json) as JsonObject;
        if (root?["shops"] is not JsonObject shopsObj)
        {
            invalidFormat = true;
            return parsed;
        }
        foreach (var kv in shopsObj)
        {
            if (!long.TryParse(kv.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var shopId) || shopId <= 0)
                continue;
            if (kv.Value is not JsonArray arr) continue;

            var raw = new List<long>(arr.Count);
            foreach (var node in arr)
            {
                if (node is not JsonValue v) continue;
                long id;
                if (v.TryGetValue<long>(out id) && id > 0) raw.Add(id);
                else if (v.TryGetValue<string>(out var s)
                    && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out id)
                    && id > 0)
                {
                    raw.Add(id);
                }
            }
            if (raw.Count == 0) continue;
            parsed[shopId] = MergeOrdered([], raw);
        }
        return parsed;
    }

    private bool TryRecoverAndMergeFromDiskUnderLock(string path)
    {
        if (!File.Exists(path))
        {
            _unloadedDueToIo = false;
            return _shops.Count > 0;
        }
        string text;
        try
        {
            text = ReadTextWithRetry(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        try
        {
            var diskShops = ParseShops(text, out var invalidFormat);
            if (invalidFormat)
            {
                _log?.Invoke($"[video] {FileName} sai dạng (thiếu đối tượng shops) — ghi lại bằng dữ liệu trong RAM.");
                _unloadedDueToIo = false;
                return _shops.Count > 0;
            }
            foreach (var kv in diskShops)
            {
                if (_shops.TryGetValue(kv.Key, out var ramList))
                    _shops[kv.Key] = MergeOrdered(kv.Value, ramList);
                else
                    _shops[kv.Key] = kv.Value;
            }
            _unloadedDueToIo = false;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            _log?.Invoke($"[video] không đọc được {FileName} ({ex.Message}) — ghi lại bằng dữ liệu trong RAM.");
            _unloadedDueToIo = false;
            return _shops.Count > 0;
        }
    }

    private void LoadNoThrow(string path)
    {
        if (!File.Exists(path))
        {
            _unloadedDueToIo = false;
            return;
        }
        string text;
        try
        {
            text = ReadTextWithRetry(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _unloadedDueToIo = true;
            _log?.Invoke($"[video] {FileName} tạm khoá IO — hoãn ghi đè cho tới khi đọc gộp được ({ex.Message}).");
            return;
        }
        try
        {
            var loaded = ParseShops(text, out var invalidFormat);
            _shops.Clear();
            _unloadedDueToIo = false;
            if (invalidFormat)
            {
                _log?.Invoke($"[video] {FileName} sai dạng (thiếu đối tượng shops) — khởi tạo rỗng.");
                return;
            }
            foreach (var kv in loaded) _shops[kv.Key] = kv.Value;
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            _shops.Clear();
            _unloadedDueToIo = false;
            _log?.Invoke($"[video] không đọc được {FileName} ({ex.Message}) — khởi tạo rỗng.");
        }
    }

    private void SaveAtomicNoThrow(string path)
    {
        string? tmp = null;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var tempFile = $"{path}.{Guid.NewGuid():N}.tmp";
            tmp = tempFile;
            using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new Utf8JsonWriter(fs))
            {
                writer.WriteStartObject();
                writer.WritePropertyName("shops");
                writer.WriteStartObject();
                foreach (var kv in _shops)
                {
                    if (kv.Value.Count == 0) continue;
                    writer.WritePropertyName(kv.Key.ToString(CultureInfo.InvariantCulture));
                    writer.WriteStartArray();
                    foreach (var id in kv.Value) writer.WriteNumberValue(id);
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.Flush();
            }
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tempFile, path, overwrite: true);
                    tmp = null;
                    break;
                }
                catch (Exception ex) when (attempt < 2 && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(25);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"[video] không lưu được {FileName} ({ex.Message}).");
        }
        finally
        {
            if (tmp is not null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* bỏ qua */ }
            }
        }
    }
}
