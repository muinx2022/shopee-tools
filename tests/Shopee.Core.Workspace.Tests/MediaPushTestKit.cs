using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;

namespace Shopee.Core.Tests;

/// <summary>Cổng Hub GIẢ cho <see cref="MediaHubPusher"/> (không mạng): kho ảnh gốc + kho /files trong bộ nhớ, ghi lại mọi lời gọi, chèn lỗi theo từng lần gọi.</summary>
internal sealed class FakeMediaPort : IMediaHubPort
{
    private readonly object _l = new();

    public HashSet<string> Images { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public List<string> Puts { get; } = [];
    public Dictionary<string, byte[]> PutBytes { get; } = new(StringComparer.Ordinal);
    public List<string> Uploads { get; } = [];
    public List<int> MissingBatchSizes { get; } = [];
    public int StatsCalls, ManifestCalls;
    /// <summary>Mã ảnh từng lô hỏi "Hub thiếu gì" — đúng thứ tự bộ đẩy hỏi (xác định, không phụ thuộc song song).</summary>
    public List<string> MissingIds { get; } = [];
    public List<string> Deleted { get; } = [];
    /// <summary>Tên file xoá → kết quả thay thế (true/false) hoặc ném; null = xoá bình thường.</summary>
    public Func<string, bool?>? DeleteHook { get; set; }
    public Func<string, Exception?>? DeleteThrow { get; set; }
    private readonly Dictionary<string, int> _putAttempts = new(StringComparer.Ordinal);

    /// <summary>(mã ảnh, lần thử thứ mấy của mã đó từ 1) → kết quả thay thế; null = hành vi bình thường.</summary>
    public Func<string, int, (HttpStatusCode, SourceImagePutResponse?, string?)?>? PutHook { get; set; }
    /// <summary>(mã ảnh, lần thử) → ném (mạng rớt).</summary>
    public Func<string, int, Exception?>? PutThrow { get; set; }
    /// <summary>Chạy (await) ở ĐẦU mỗi lần PUT ảnh — để đo số lượt PUT chạy song song / dựng "chuyện xảy ra giữa lúc đang đẩy".</summary>
    public Func<string, Task>? PutGate { get; set; }
    public Func<string, int, FilePutResponse?>? UploadHook { get; set; }
    public Func<Exception?>? MissingThrow { get; set; }
    /// <summary>Tên file → bytes trả về cho <see cref="DownloadFileAsync"/> thay vì nội dung thật (dựng meta rác / lỗi). Trả null = 404.</summary>
    public Func<string, byte[]?>? DownloadOverride { get; set; }
    public Func<string, Exception?>? DownloadThrow { get; set; }
    public List<string> Downloaded { get; } = [];
    /// <summary>Mtime THẬT của từng tên (đặt lúc PUT, không đổi mỗi lần hỏi manifest).</summary>
    public Dictionary<string, DateTimeOffset> Mtimes { get; } = new(StringComparer.Ordinal);
    /// <summary>Đồng hồ giả cho Mtime của file mới PUT.</summary>
    public Func<DateTimeOffset> MtimeClock { get; set; } = () => DateTimeOffset.UtcNow;
    public Func<Task>? MissingGate { get; set; }
    public SourceImageStatsResponse Stats { get; set; } = new(500 * Gb, 100 * Gb, 100, Gb, 15 * Gb, 0, 0, 1 * Gb);
    public Exception? StatsError { get; set; }
    public Exception? ManifestError { get; set; }
    public bool EmptyManifestHash { get; set; }
    /// <summary>Chạy ở ĐẦU mỗi lần hỏi manifest (đối số = lần gọi thứ mấy, từ 1): dựng "chuyện xảy ra giữa hai lần hỏi" (máy khác đẩy nốt meta, manifest mới lỗi…). Ném được.</summary>
    public Action<int>? ManifestHook { get; set; }
    public Action<int>? OnPut { get; set; }

    public const long Gb = 1024L * 1024 * 1024;

    public async Task<IReadOnlyList<string>> MissingImagesAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        if (MissingGate is not null) await MissingGate();
        ct.ThrowIfCancellationRequested();
        lock (_l)
        {
            MissingBatchSizes.Add(ids.Count);
            MissingIds.AddRange(ids);
            if (MissingThrow?.Invoke() is { } ex) throw ex;
            return ids.Where(i => !Images.Contains(i)).ToList();
        }
    }

    public async Task<(HttpStatusCode Status, SourceImagePutResponse? Body, string? ErrorCode)> PutImageAsync(string id, byte[] image, CancellationToken ct)
    {
        if (PutGate is not null) await PutGate(id);
        ct.ThrowIfCancellationRequested();
        int attempt;
        int total;
        lock (_l)
        {
            attempt = _putAttempts[id] = _putAttempts.GetValueOrDefault(id) + 1;
            Puts.Add(id);
            total = Puts.Count;
            PutBytes[id] = image;
        }
        OnPut?.Invoke(total);
        if (PutThrow?.Invoke(id, attempt) is { } ex) throw ex;
        if (PutHook?.Invoke(id, attempt) is { } over) return (over.Item1, over.Item2, over.Item3);
        lock (_l)
        {
            var existed = !Images.Add(id);
            return (HttpStatusCode.OK, new SourceImagePutResponse(id, existed, false, image.Length, "image/jpeg"), null);
        }
    }

    public Task<SourceImageStatsResponse> StatsAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref StatsCalls);
        if (StatsError is not null) throw StatsError;
        return Task.FromResult(Stats);
    }

    public Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct)
    {
        var call = Interlocked.Increment(ref ManifestCalls);
        ManifestHook?.Invoke(call);
        if (ManifestError is not null) throw ManifestError;
        lock (_l)
            return Task.FromResult<IReadOnlyList<FileManifestEntry>>([.. Files.Select(kv => new FileManifestEntry
            {
                Name = kv.Key,
                Version = 1,
                Size = kv.Value.Length,
                Hash = EmptyManifestHash ? "" : Convert.ToHexString(SHA256.HashData(kv.Value)),
                Mtime = Mtimes.TryGetValue(kv.Key, out var mt) ? mt : DateTimeOffset.UtcNow,
            })]);
    }

    public Task<FilePutResponse> UploadFileAsync(string name, byte[] data, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int attempt;
        lock (_l)
        {
            Uploads.Add(name);
            attempt = Uploads.Count(n => n == name);
        }
        if (UploadHook?.Invoke(name, attempt) is { } over) return Task.FromResult(over);
        lock (_l) { Files[name] = data; Mtimes[name] = MtimeClock(); }
        return Task.FromResult(new FilePutResponse(true, 1, null));
    }

    public Task<byte[]?> DownloadFileAsync(string name, int maxBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_l) Downloaded.Add(name);
        if (DownloadThrow?.Invoke(name) is { } ex) throw ex;
        byte[]? data;
        lock (_l)
        {
            if (DownloadOverride is not null) data = DownloadOverride(name);
            else data = Files.TryGetValue(name, out var b) ? b : null;
        }
        if (data is not null && data.Length > maxBytes) throw new InvalidDataException("vượt trần meta");
        return Task.FromResult(data);
    }

    public Task<bool> DeleteFileAsync(string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (DeleteThrow?.Invoke(name) is { } ex) throw ex;
        lock (_l)
        {
            Deleted.Add(name);
            if (DeleteHook?.Invoke(name) is { } over) return Task.FromResult(over);
            Files.Remove(name);
            Mtimes.Remove(name);
            return Task.FromResult(true);
        }
    }
}

/// <summary>Thế giới thử cho bộ đẩy media: thư mục tạm (TUYỆT ĐỐI không đụng ổ thật), ổ ảnh + video như Harvest ghi, sổ đẩy, cổng giả.</summary>
internal sealed class PushWorld : IDisposable
{
    public string Dir { get; } = HarvestTestData.NewTempDir();
    public LocalMediaSettings Settings { get; }
    public FakeMediaPort Port { get; } = new();
    public List<string> Logs { get; } = [];
    public string LedgerPath { get; }
    public MediaHubPusher Pusher { get; private set; }
    public Func<DateTimeOffset>? Clock { get; }
    public IMediaHubPort? ActivePort { get; set; }
    private readonly object _logLock = new();

    public PushWorld(Func<DateTimeOffset>? clock = null)
    {
        Clock = clock;
        Settings = new LocalMediaSettings(Path.Combine(Dir, "images"), Path.Combine(Dir, "videos"));
        Directory.CreateDirectory(Settings.ImagesDir);
        Directory.CreateDirectory(Settings.VideosDir);
        LedgerPath = Path.Combine(Dir, "harvest", "media-push.json");
        ActivePort = Port;
        Pusher = NewPusher();
    }

    public MediaHubPusher NewPusher(int imageParallelism = MediaHubPusher.ImageParallelism, Func<MediaBusyItems>? busy = null) => Pusher = new MediaHubPusher(() => Settings, () => ActivePort, LedgerPath,
        m => { lock (_logLock) Logs.Add(m); }, now: Clock, retryDelay: (_, _) => Task.CompletedTask, imageParallelism: imageParallelism, busy: busy);

    public void Dispose() => HarvestTestData.TryDelete(Dir);

    public static string Id(int n) => $"vn-11134207-img{n:0000}";

    /// <summary>Mã video Shopee mặc định của <see cref="AddVideo"/> — cũng là mặc định của bản "máy khác" (hai máy cào CÙNG một video).</summary>
    public const string DefaultVideoId = "vn-11110105-vid0001";

    /// <summary>Bytes ảnh xác định theo số thứ tự mã — cùng mã luôn cùng bytes, mã khác thì khác bytes.</summary>
    public static byte[] ImageBytes(int n, byte variant = 0) => LocalMediaTestKit.Jpeg(100 + n % 900, 80 + variant, (byte)(n % 251));

    /// <summary>Ghi ảnh của một SP như Harvest: p01.jpg… + manifest.json CUỐI CÙNG. <paramref name="ids"/> là số thứ tự mã ảnh.</summary>
    public void AddImages(long itemId, int[] ids, string savedAt = "2026-12-01T10:00:00.0000000Z", byte variant = 0)
    {
        var dir = Settings.ImageDirOf(itemId);
        Directory.CreateDirectory(dir);
        var entries = new List<ImageManifestEntry>();
        for (var i = 0; i < ids.Length; i++)
        {
            var bytes = ImageBytes(ids[i], variant);
            var file = $"p{i + 1:00}.jpg";
            File.WriteAllBytes(Path.Combine(dir, file), bytes);
            entries.Add(new ImageManifestEntry("product", i + 1, file, Id(ids[i]), LocalMediaIo.Md5Hex(bytes), bytes.Length, "image/jpeg", 100, 80));
        }
        new ImageManifest(ImageManifest.CurrentVersion, itemId, savedAt, entries, []).Write(dir);
    }

    /// <summary>Ghi cặp mp4 + json như Harvest (json CUỐI CÙNG). Trả bytes mp4.</summary>
    public byte[] AddVideo(long itemId, int size = 4096, bool within = true, string savedAt = "2026-12-01T10:00:00Z", byte seed = 0, string videoId = DefaultVideoId)
    {
        var mp4 = LocalMediaTestKit.Mp4(size + (int)(itemId % 50));
        mp4[20] = seed;
        File.WriteAllBytes(Settings.VideoFileOf(itemId), mp4);
        var meta = new VideoMeta(VideoMeta.CurrentVersion, itemId, savedAt, "https://example.invalid/v.mp4", videoId, 15,
            mp4.Length, LocalMediaIo.Md5Hex(mp4), "video/mp4", within, within ? null : "quá dài");
        File.WriteAllText(Settings.VideoMetaOf(itemId), JsonSerializer.Serialize(meta, LocalMediaIo.JsonOptions));
        return mp4;
    }

    public byte[] MetaBytes(long itemId) => File.ReadAllBytes(Settings.VideoMetaOf(itemId));

    /// <summary>Tên mp4 / meta trên Hub của video HIỆN CÓ trên ổ (tên gồm mã nội dung — đổi video là đổi tên).</summary>
    public string Mp4Name(long itemId) => HubVideoFiles.Mp4Name(itemId, LocalMediaIo.Md5Hex(File.ReadAllBytes(Settings.VideoFileOf(itemId))));

    public string MetaName(long itemId) =>
        HubVideoFiles.MetaName(itemId, LocalMediaIo.Md5Hex(File.ReadAllBytes(Settings.VideoFileOf(itemId))), MetaBytes(itemId));

    /// <summary>Cho Hub có sẵn video của SP (đúng nội dung như máy cào sẽ đẩy).</summary>
    public void HubHasVideo(long itemId, bool mp4 = true, bool meta = true)
    {
        if (mp4) Port.Files[Mp4Name(itemId)] = File.ReadAllBytes(Settings.VideoFileOf(itemId));
        if (meta) Port.Files[MetaName(itemId)] = MetaBytes(itemId);
    }

    /// <summary>Sổ (đọc LẠI từ đĩa) đã ghi video hiện có của SP chưa.</summary>
    public bool LedgerHasVideo(long itemId) =>
        new MediaPushLedger(LedgerPath).HasVideo(itemId, LocalMediaIo.Md5Hex(File.ReadAllBytes(Settings.VideoFileOf(itemId))) + ":" + HubVideoFiles.MetaSha12(MetaBytes(itemId)));

    public bool LedgerHasImages(long itemId, int[] ids, byte variant = 0)
    {
        // đọc sổ trên đĩa bằng một sổ mới: chứng minh phần đã ghi ra đĩa, không chỉ trong bộ nhớ
        var fresh = new MediaPushLedger(LedgerPath);
        var sig = LocalMediaIo.Md5Hex(System.Text.Encoding.UTF8.GetBytes(string.Join("|", ids.Select(i => Id(i) + ":" + LocalMediaIo.Md5Hex(ImageBytes(i, variant))).OrderBy(s => s, StringComparer.Ordinal))));
        return fresh.HasImages(itemId, sig);
    }
}
