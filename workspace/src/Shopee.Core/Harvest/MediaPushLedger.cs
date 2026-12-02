using System.Globalization;

namespace Shopee.Core.Harvest;

/// <summary>
/// Sổ đẩy media (<c>harvest\media-push.json</c>, cạnh <c>media-queue.json</c>): mỗi itemId hai CHỮ KÝ riêng — ảnh (từ danh sách mã + md5 trong
/// <c>manifest.json</c>) và video (md5). Chữ ký nằm trong sổ = "đã đẩy xong" (mọi ảnh đã có trên Hub hoặc bị Hub từ chối vĩnh viễn; video + meta đã
/// lên). Cào lại ra ảnh / video khác thì chữ ký khác → đẩy lại. Nhờ sổ, SP đã đẩy rồi bị máy xuất dọn khỏi Hub KHÔNG tự bị đẩy lại ở chế độ
/// <see cref="MediaPushMode.ChuaDay"/>.
/// <para>Ghi nguyên tử, THEO NHỊP (<see cref="FlushEvery"/>) — không ghi lại cả file sau từng ảnh; <see cref="Flush"/> ép ghi (cuối lượt / huỷ). JSON hỏng THẬT
/// (không parse được / sai phiên bản) → đổi tên giữ lại <c>.bad-&lt;thời điểm&gt;</c> và coi như sổ trống (đẩy lại chỉ tốn thời gian, không hại). File có mà
/// KHÔNG ĐỌC ĐƯỢC (đang bị khoá, hết quyền) thì <see cref="IsLoaded"/> = false: bộ đẩy từ chối chạy lượt, và sổ TUYỆT ĐỐI không ghi ra đĩa (ghi lúc đó là đè mất
/// sổ thật bằng sổ trống).</para>
/// </summary>
public sealed class MediaPushLedger
{
    public const int CurrentVersion = 1;
    public static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(2);

    private sealed class Entry
    {
        public string? Img { get; set; }
        public string? Vid { get; set; }
        public string? At { get; set; }
    }

    private sealed class FileModel
    {
        public int Version { get; set; } = CurrentVersion;
        public Dictionary<string, Entry> Items { get; set; } = [];
    }

    private readonly string? _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string>? _log;
    private readonly object _lock = new();
    private Dictionary<string, Entry> _items = new(StringComparer.Ordinal);
    private bool _dirty;
    private DateTimeOffset _lastFlush = DateTimeOffset.MinValue;
    private bool _writeFailureReported;
    private bool _loaded;
    private string? _loadError;

    /// <summary>Số lần đã GHI file (cho test: nhịp ghi).</summary>
    public int WriteCount { get; private set; }

    /// <param name="path">null = chỉ giữ trong bộ nhớ.</param>
    public MediaPushLedger(string? path, Func<DateTimeOffset>? now = null, Action<string>? log = null)
    {
        _path = path;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _log = log;
        TryLoad();
    }

    /// <summary>true = sổ đã nạp xong (kể cả chưa có file, hoặc file hỏng đã đổi tên giữ lại). false = file có mà chưa đọc được — sổ KHÔNG ghi ra đĩa cho tới khi <see cref="TryLoad"/> thành công.</summary>
    public bool IsLoaded { get { lock (_lock) return _loaded; } }

    /// <summary>Lý do lần nạp gần nhất lỗi (null khi <see cref="IsLoaded"/>).</summary>
    public string? LoadError { get { lock (_lock) return _loadError; } }

    public int Count { get { lock (_lock) return _items.Count; } }

    /// <summary>Số SP đã có chữ ký ảnh trong sổ — dùng kiểm thư mục ẢNH: sổ chỉ có video mà thư mục ảnh chưa từng có là bình thường.</summary>
    public int ImageCount { get { lock (_lock) return _items.Values.Count(e => !string.IsNullOrEmpty(e.Img)); } }

    /// <summary>Số SP đã có chữ ký video trong sổ — dùng kiểm thư mục VIDEO (sổ chỉ có ảnh + thư mục video chưa có = bình thường).</summary>
    public int VideoCount { get { lock (_lock) return _items.Values.Count(e => !string.IsNullOrEmpty(e.Vid)); } }

    public bool HasImages(long itemId, string signature) => Has(itemId, signature, img: true);

    public bool HasVideo(long itemId, string signature) => Has(itemId, signature, img: false);

    private bool Has(long itemId, string signature, bool img)
    {
        lock (_lock)
        {
            if (!_items.TryGetValue(Key(itemId), out var e)) return false;
            return string.Equals(img ? e.Img : e.Vid, signature, StringComparison.Ordinal);
        }
    }

    public void MarkImages(long itemId, string signature) => Mark(itemId, signature, img: true);

    public void MarkVideo(long itemId, string signature) => Mark(itemId, signature, img: false);

    private void Mark(long itemId, string signature, bool img)
    {
        lock (_lock)
        {
            if (!_items.TryGetValue(Key(itemId), out var e)) _items[Key(itemId)] = e = new Entry();
            if (img) e.Img = signature; else e.Vid = signature;
            e.At = _now().UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
            _dirty = true;
        }
        FlushIfDue();
    }

    private static string Key(long itemId) => itemId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Ghi nếu có thay đổi VÀ đã quá <see cref="FlushEvery"/> kể từ lần ghi trước.</summary>
    public void FlushIfDue()
    {
        lock (_lock)
        {
            if (!_dirty || _now() - _lastFlush < FlushEvery) return;
            WriteLocked();
        }
    }

    /// <summary>Ghi ngay nếu có thay đổi (cuối lượt, huỷ, đóng app).</summary>
    public void Flush()
    {
        lock (_lock)
        {
            if (_dirty) WriteLocked();
        }
    }

    private void WriteLocked()
    {
        if (_path is null) { _dirty = false; return; }
        if (!_loaded) return;   // chưa đọc được sổ cũ: ghi lúc này là đè mất sổ thật bằng sổ trống
        try
        {
            var json = JsonSerializer.Serialize(new FileModel { Items = _items }, LocalMediaIo.CompactJsonOptions);
            LocalMediaIo.WriteAtomicText(_path, json);
            WriteCount++;
            _dirty = false;
            _lastFlush = _now();
            _writeFailureReported = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _lastFlush = _now();   // đừng thử ghi lại sau từng ảnh: đợi tới nhịp sau (hoặc Flush cuối lượt)
            if (!_writeFailureReported)
            {
                _writeFailureReported = true;
                _log?.Invoke($"Media: không ghi được sổ đẩy ({ex.Message}) — SP đã đẩy có thể bị đẩy lại lần sau.");
            }
        }
    }


    /// <summary>Nạp sổ từ đĩa MỘT lần. true = nạp xong (không có file / đọc được / file hỏng đã đổi tên giữ lại). false = file có mà không đọc được (khoá / hết quyền) hoặc
    /// file hỏng mà không đổi tên giữ lại được: sổ giữ nguyên trạng thái chưa nạp và KHÔNG được ghi. Gọi lại được (bộ đẩy thử vài lần trước khi từ chối chạy).</summary>
    public bool TryLoad()
    {
        lock (_lock)
        {
            if (_loaded) return true;
            if (_path is null) { _loaded = true; return true; }
            try
            {
                if (!File.Exists(_path)) { _loaded = true; _loadError = null; return true; }
                var m = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(_path, Encoding.UTF8), LocalMediaIo.CompactJsonOptions);
                if (m is null || m.Version != CurrentVersion || m.Items is null) throw new JsonException("không phải sổ đẩy media");
                _items = new Dictionary<string, Entry>(m.Items.Where(kv => kv.Value is not null), StringComparer.Ordinal);
                _loaded = true;
                _loadError = null;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                // JSON hỏng THẬT: giữ lại bản hỏng rồi bắt đầu sổ trống. Không đổi tên được thì coi như CHƯA nạp (đừng ghi đè bản hỏng mà chưa giữ).
                _loaded = Quarantine(ex.Message);
                _loadError = _loaded ? null : $"sổ đẩy hỏng và không đổi tên giữ lại được ({Path.GetFileName(_path)})";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _loaded = false;
                _loadError = $"không đọc được sổ đẩy {Path.GetFileName(_path)} ({ex.GetType().Name})";
            }
            return _loaded;
        }
    }

    private bool Quarantine(string why)
    {
        try
        {
            var stamp = _now().ToLocalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            var target = $"{_path}.bad-{stamp}";
            for (var i = 1; File.Exists(target); i++) target = $"{_path}.bad-{stamp}-{i}";
            File.Move(_path!, target);
            _log?.Invoke($"Media: sổ đẩy hỏng ({why}) — đã giữ lại thành {Path.GetFileName(target)}, bắt đầu sổ trống (SP có thể bị đẩy lại, chỉ tốn thời gian).");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"Media: sổ đẩy hỏng ({why}) và không đổi tên giữ lại được ({ex.GetType().Name}) — chưa dùng sổ, sẽ thử lại.");
            return false;
        }
    }
}
