using System.Globalization;
using System.Text.Json.Nodes;
using Shopee.Core.Infrastructure;

namespace Shopee.Core.Harvest;

/// <summary>
/// GĐ8 — thư mục lưu ẢNH GỐC và VIDEO của SP đã cào, nằm trên ổ của máy cào (không đẩy lên Hub). File cấu hình CHUNG với app
/// Upload (đọc cùng một file): <c>%AppData%\ShopeeBackend\Workspace\shared\local-media.json</c> =
/// <c>{ "imagesDir": "D:\\shopee-images", "videosDir": "D:\\shopee-videos" }</c>. Thiếu file / thiếu khoá / đường dẫn không tuyệt đối
/// thì dùng mặc định của khoá đó (không tuyệt đối = không đủ ổ + thư mục, vd <c>\shopee-images</c>, <c>D:shopee-images</c>).
/// <list type="bullet">
/// <item>Ảnh: <c>&lt;imagesDir&gt;\&lt;itemId&gt;\</c> — <c>p01..p12.&lt;ext&gt;</c>, <c>v1-01..&lt;ext&gt;</c>, <c>manifest.json</c> ghi CUỐI CÙNG.</item>
/// <item>Video: <c>&lt;videosDir&gt;\&lt;itemId&gt;.mp4</c> + <c>&lt;itemId&gt;.json</c> ghi CUỐI CÙNG; SP không có video để đăng: <c>&lt;itemId&gt;.none.json</c>
/// (không bao giờ cùng tồn tại với <c>&lt;itemId&gt;.json</c>).</item>
/// </list>
/// </summary>
public sealed record LocalMediaSettings(string ImagesDir, string VideosDir)
{
    public const string DefaultImagesDir = @"D:\shopee-images";
    public const string DefaultVideosDir = @"D:\shopee-videos";

    public static LocalMediaSettings Default { get; } = new(DefaultImagesDir, DefaultVideosDir);

    /// <summary>Thư mục ảnh của một SP: <c>&lt;imagesDir&gt;\&lt;itemId&gt;</c>.</summary>
    public string ImageDirOf(long itemId) => Path.Combine(ImagesDir, itemId.ToString(CultureInfo.InvariantCulture));

    /// <summary>File video: <c>&lt;videosDir&gt;\&lt;itemId&gt;.mp4</c>.</summary>
    public string VideoFileOf(long itemId) => Path.Combine(VideosDir, itemId.ToString(CultureInfo.InvariantCulture) + ".mp4");

    /// <summary>File mô tả video: <c>&lt;videosDir&gt;\&lt;itemId&gt;.json</c> (ghi sau cùng).</summary>
    public string VideoMetaOf(long itemId) => Path.Combine(VideosDir, itemId.ToString(CultureInfo.InvariantCulture) + ".json");

    /// <summary>File đánh dấu "SP không có video để đăng": <c>&lt;videosDir&gt;\&lt;itemId&gt;.none.json</c> (không bao giờ cùng tồn tại với <see cref="VideoMetaOf"/>).</summary>
    public string VideoNoneOf(long itemId) => Path.Combine(VideosDir, itemId.ToString(CultureInfo.InvariantCulture) + ".none.json");
}

/// <summary>
/// Đọc / ghi <c>local-media.json</c>. Đọc LẠI file mỗi lần gọi <see cref="Load"/> (app Upload hay người dùng có thể vừa đổi).
/// Ghi nguyên tử (tmp → rename) và GIỮ NGUYÊN các khoá lạ trong file (phiên khác có thể thêm khoá) — chỉ đụng hai khoá của mình.
/// <para>Phân biệt "không có file" (→ mặc định, đúng ý người dùng) với "có file mà đọc / parse lỗi" (khoá chia sẻ, đang sửa dở, hỏng): lỗi thì
/// thử lại ngắn, rồi dùng cấu hình đọc được GẦN NHẤT trong tiến trình — không thì tải ảnh / video đang lưu ở thư mục người dùng chọn sẽ lặng lẽ
/// nhảy sang <c>D:shopee-*</c>. Chưa từng đọc được thì mới dùng mặc định. Mỗi lần chuyển trạng thái chỉ báo MỘT lần.</para>
/// </summary>
public sealed class LocalMediaSettingsStore
{
    private static readonly Lazy<LocalMediaSettingsStore> SharedLazy = new(() => new LocalMediaSettingsStore());
    public static LocalMediaSettingsStore Shared => SharedLazy.Value;

    public static string DefaultPath() => Path.Combine(SuitePaths.WorkspaceModuleDir("shared"), "local-media.json");

    private readonly object _lock = new();

    private readonly string _path;

    /// <summary>Lần <see cref="Load"/> đọc lỗi đầu tiên thì thử lại chừng này lần, nghỉ chừng này ms giữa các lần (file đang bị khoá / ghi dở).</summary>
    private const int ReadRetries = 2;
    private const int ReadRetryDelayMs = 60;

    /// <summary>Cấu hình đọc được gần nhất (null = chưa từng đọc được file, hoặc file đã bị xoá).</summary>
    private LocalMediaSettings? _lastGood;
    /// <summary>Lần <see cref="Load"/> gần nhất gặp file CÓ mà đọc / parse lỗi. <see cref="_unreadableReported"/>: đã báo trạng thái này chưa (báo qua
    /// <c>log</c> của lần gọi — gọi không kèm log thì để lần có log báo).</summary>
    private bool _unreadable, _unreadableReported;

    public LocalMediaSettingsStore(string? path = null) => _path = path ?? DefaultPath();

    /// <summary>Đường dẫn file cấu hình (hiện cho người dùng).</summary>
    public string FilePath => _path;

    /// <summary>Đọc cấu hình; không ném. Không có file → mặc định; khoá thiếu / rỗng / không tuyệt đối → mặc định của khoá đó. File có mà đọc /
    /// parse lỗi → thử lại ngắn, rồi cấu hình đọc được gần nhất (chưa từng có → mặc định); <paramref name="log"/> nhận một dòng mỗi lần chuyển
    /// sang lỗi và một dòng khi đọc lại được.</summary>
    public LocalMediaSettings Load(Action<string>? log = null)
    {
        lock (_lock)
        {
            // Đã báo lỗi rồi thì mỗi lần gọi chỉ đọc một lần (đừng ngủ chờ ở mọi lần gọi khi file hỏng dài hạn).
            var attempts = _unreadable ? 1 : ReadRetries + 1;
            var state = FileState.Failed;
            LocalMediaSettings? read = null;
            string? error = null;
            for (var i = 0; i < attempts; i++)
            {
                state = ReadFile(out read, out _, out error);
                if (state != FileState.Failed) break;
                if (i + 1 < attempts) Thread.Sleep(ReadRetryDelayMs);
            }

            if (state == FileState.Failed)
            {
                var use = _lastGood ?? LocalMediaSettings.Default;
                _unreadable = true;
                if (!_unreadableReported && log is not null)
                {
                    _unreadableReported = true;
                    log($"local-media.json không đọc được ({error}) — " + (_lastGood is null
                        ? $"chưa từng đọc được nên dùng mặc định ({use.ImagesDir}, {use.VideosDir})."
                        : $"dùng cấu hình đọc được gần nhất ({use.ImagesDir}, {use.VideosDir})."));
                }
                return use;
            }

            if (_unreadableReported) log?.Invoke("local-media.json đọc lại được.");
            _unreadable = _unreadableReported = false;
            _lastGood = state == FileState.Absent ? null : read;   // file bị xoá = người dùng muốn mặc định; không giữ cấu hình cũ
            return read ?? LocalMediaSettings.Default;
        }
    }

    /// <summary>Ghi hai thư mục (đã cắt khoảng trắng; rỗng / không tuyệt đối → mặc định). false = không ghi được. File CÓ mà đọc / parse lỗi (kể cả sau
    /// khi thử lại ngắn) → KHÔNG ghi và trả false kèm lý do qua <paramref name="log"/> (UI hiện): ghi bản sạch lên file đang khoá tạm / sửa dở sẽ làm
    /// mất khoá lạ của phiên khác. Không có file thì ghi mới.</summary>
    public bool Save(LocalMediaSettings settings, Action<string>? log = null)
    {
        lock (_lock)
        {
            try
            {
                var clean = Normalize(settings.ImagesDir, settings.VideosDir);
                var state = FileState.Failed;
                JsonObject? root = null;
                string? error = null;
                for (var i = 0; i <= ReadRetries; i++)
                {
                    state = ReadFile(out _, out root, out error);
                    if (state != FileState.Failed) break;
                    if (i < ReadRetries) Thread.Sleep(ReadRetryDelayMs);
                }
                if (state == FileState.Failed)
                {
                    log?.Invoke($"Chưa lưu: local-media.json đang không đọc được ({error}) — ghi đè bây giờ có thể làm mất cấu hình khác trong file. Thử lại sau, hoặc sửa / xoá file {_path} rồi lưu lại.");
                    return false;
                }
                root ??= new JsonObject();   // không có file: ghi mới
                root["imagesDir"] = clean.ImagesDir;
                root["videosDir"] = clean.VideosDir;
                LocalMediaIo.WriteAtomicText(_path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                _lastGood = clean;
                _unreadable = _unreadableReported = false;
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Không ghi được local-media.json: {ex.Message}");
                return false;
            }
        }
    }

    private enum FileState { Absent, Ok, Failed }

    /// <summary>Một lần đọc file. Absent = không có file; Failed = có mà đọc / parse lỗi / không phải đối tượng JSON (<paramref name="error"/> nói lý do);
    /// Ok = đọc được (<paramref name="settings"/> đã chuẩn hoá từng khoá).</summary>
    private FileState ReadFile(out LocalMediaSettings? settings, out JsonObject? root, out string? error)
    {
        settings = null;
        root = null;
        error = null;
        try
        {
            if (!File.Exists(_path)) return FileState.Absent;
            root = JsonNode.Parse(File.ReadAllText(_path, Encoding.UTF8)) as JsonObject;
            if (root is null) { error = "nội dung không phải đối tượng JSON"; return FileState.Failed; }
            settings = Normalize(Str(root, "imagesDir"), Str(root, "videosDir"));
            return FileState.Ok;
        }
        catch (Exception ex)
        {
            root = null;
            error = ex.Message;
            return FileState.Failed;
        }
    }

    private static string? Str(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static LocalMediaSettings Normalize(string? images, string? videos) => new(
        UsableDir(images) ?? LocalMediaSettings.DefaultImagesDir,
        UsableDir(videos) ?? LocalMediaSettings.DefaultVideosDir);

    private static string? UsableDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        var t = dir.Trim();
        // Đủ ổ + thư mục (hoặc UNC): "\shopee-images" (theo ổ hiện hành) và "D:shopee-images" (theo thư mục hiện hành của ổ D) KHÔNG đủ —
        // chúng trỏ vào chỗ tuỳ thư mục làm việc của app, nên dùng mặc định.
        try { return Path.IsPathFullyQualified(t) ? t : null; }
        catch { return null; }
    }
}

/// <summary>Dung lượng ổ chứa một thư mục (để cảnh báo / dừng tải khi gần đầy). Test thay bằng bản giả.</summary>
public interface IDiskSpace
{
    /// <summary>Số byte còn trống trên ổ chứa <paramref name="path"/> (thư mục chưa tồn tại cũng được). null = không biết (đường dẫn
    /// mạng UNC, lỗi đọc) — coi như không chặn. 0 = ổ không sẵn sàng.</summary>
    long? FreeBytes(string path);
}

public sealed class SystemDiskSpace : IDiskSpace
{
    public static SystemDiskSpace Instance { get; } = new();

    public long? FreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : 0;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Ngưỡng ổ đĩa: dưới ngưỡng thì ngừng tải ảnh / video (vẫn cào JSON) và cảnh báo.</summary>
public static class LocalMediaDisk
{
    /// <summary>5 GB.</summary>
    public const long MinFreeBytes = 5L * 1024 * 1024 * 1024;

    public static bool IsLow(long? freeBytes, long minFreeBytes = MinFreeBytes) => freeBytes is { } f && f < minFreeBytes;

    /// <summary>"12,3 GB" / "850 MB" — số dung lượng cho người đọc.</summary>
    public static string Format(long bytes)
    {
        const double GB = 1024d * 1024 * 1024;
        return bytes >= GB
            ? $"{bytes / GB:0.0} GB".Replace('.', ',')
            : $"{bytes / (1024d * 1024):0} MB";
    }

    /// <summary>Câu cảnh báo khi ổ dưới ngưỡng; null = đủ chỗ / không biết.</summary>
    public static string? LowMessage(string dir, long? freeBytes, long minFreeBytes = MinFreeBytes) =>
        IsLow(freeBytes, minFreeBytes)
            ? $"Ổ chứa {dir} còn {Format(freeBytes!.Value)} (dưới {Format(minFreeBytes)}) — dừng tải ảnh / video, vẫn cào JSON."
            : null;
}
