using Shopee.Core.Infrastructure;

namespace Shopee.Core.Harvest;

/// <summary>
/// GĐ8 — lưu ẢNH GỐC + VIDEO của SP đã cào về ổ của máy cào (thay GĐ9 đẩy ảnh lên Hub). Một bản duy nhất trong process
/// (<c>HarvestRuntime.Media</c>), dùng chung cho mọi cửa sổ Brave.
/// <list type="bullet">
/// <item><b>Hàng đợi bền</b> <c>harvest\media-queue.json</c>: mỗi SP vừa lưu xong (<see cref="Enqueue"/>) thành một <see cref="MediaJob"/>.
/// SP đã có manifest / cặp video hợp lệ khớp JSON hiện tại thì không vào hàng.</item>
/// <item><b>Ảnh</b> (<see cref="RunImagesAsync"/>): chạy trong khoảng nghỉ giữa 2 SP qua <see cref="IImageFetcher"/> (extension trong Brave —
/// cùng IP lúc cào); hạn chót cứng, không bao giờ làm chậm việc cào.</item>
/// <item><b>Video</b> (worker nền): C# tải thẳng từ CDN công khai (<see cref="HarvestVideoSaver"/>), mỗi lúc một video.</item>
/// <item><b>Ổ đầy</b>: ổ chứa thư mục dưới <see cref="LocalMediaDisk.MinFreeBytes"/> → dừng tải ảnh / video, cảnh báo MỘT lần mỗi lần đổi
/// trạng thái; việc cào JSON không bị ảnh hưởng. Có chỗ lại thì tự tải tiếp.</item>
/// </list>
/// Mọi lỗi media chỉ ghi log / bộ đếm, KHÔNG ném ra vòng cào (trừ huỷ của job).
/// </summary>
public sealed class HarvestMediaService : IDisposable
{
    public const int MaxJobs = 5000;
    /// <summary>Số lần tải video hỏng tạm (qua các lượt) thì bỏ video của SP — CHỈ tính khi CDN video vừa trả lời bình thường cho video khác
    /// (trong <see cref="VideoHealthyWindow"/>); CDN chặn cả loạt / mất mạng thì không video nào mất lần thử.</summary>
    public const int MaxVideoAttempts = 5;
    public static readonly TimeSpan VideoHealthyWindow = TimeSpan.FromMinutes(30);
    /// <summary>Nghỉ lùi giữa hai lượt tải lại một video: 2 phút × số lần hỏng, tối đa 30 phút.</summary>
    public static TimeSpan VideoBackoff(int failures) => TimeSpan.FromMinutes(Math.Min(30, 2 * Math.Max(1, failures)));
    /// <summary>Thư mục ảnh của một SP bị khoá liên tiếp chừng này lần thì báo lần nữa (lần đầu luôn báo; giữa hai mốc im lặng, đừng lặp mỗi khoảng nghỉ).</summary>
    public const int ImageBusyWarnAt = 5;
    /// <summary>Nghỉ lùi giữa hai lượt thử lại một thư mục ảnh đang bị khoá: 2 phút × số lần khoá, tối đa 30 phút.</summary>
    public static TimeSpan ImageBusyBackoff(int busyCount) => TimeSpan.FromMinutes(Math.Min(30, 2 * Math.Max(1, busyCount)));
    /// <summary>Còn ít hơn chừng này tới hạn chót thì không bắt đầu ảnh mới.</summary>
    public const int MinStepMs = 1_000;
    /// <summary>Quá hạn chót chừng này mà RPC còn treo thì huỷ cứng.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(5);

    private readonly Func<LocalMediaSettings> _settings;
    private readonly IDiskSpace _disk;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string>? _log;
    private readonly string? _queuePath;
    private readonly HarvestImageSaver _images;
    private readonly HarvestVideoSaver _video;
    private readonly long _minFree;
    private readonly bool _ownsHttp;
    private readonly HttpClient? _http;
    private readonly TimeSpan _grace;

    private readonly object _gate = new();
    private readonly List<MediaJob> _jobs = [];
    /// <summary>SP đã đi qua <see cref="Enqueue"/> trong lúc hàng đợi trên ổ chưa nạp được (<see cref="_loadPending"/>); dùng ở lần nạp muộn để việc CŨ trên ổ
    /// của các SP này không sống lại đè bản mới (kể cả bản mới đã xong và bị <see cref="Prune"/>). Truy cập trong <see cref="_gate"/>.</summary>
    private readonly HashSet<long> _enqueuedWhilePending = [];
    /// <summary>Một khoá ghi file hàng đợi: chụp + ghi cùng trong khoá này, để hai <see cref="Save"/> đồng thời không bao giờ để bản chụp cũ ghi sau bản mới.
    /// Thứ tự khoá: <c>_saveLock</c> → <c>_gate</c> (chỉ để chụp, ngắn); KHÔNG giữ <c>_gate</c> trong lúc ghi file.</summary>
    private readonly object _saveLock = new();
    private bool _videoRunning;
    private CancellationTokenSource? _videoCts;
    private Task _videoTask = Task.CompletedTask;
    private bool _disposed;
    private DateTimeOffset _lastVideoOkAt = DateTimeOffset.MinValue;

    public HarvestMediaProgress Progress { get; } = new();

    public HarvestMediaService(Func<LocalMediaSettings>? settings = null, string? queuePath = null, IDiskSpace? disk = null,
        HttpClient? http = null, Func<DateTimeOffset>? now = null, Action<string>? log = null, long minFreeBytes = LocalMediaDisk.MinFreeBytes,
        Func<TimeSpan, CancellationToken, Task>? videoDelay = null, TimeSpan? grace = null)
    {
        _grace = grace ?? Grace;
        _settings = settings ?? (() => LocalMediaSettingsStore.Shared.Load(_log));
        _queuePath = queuePath;
        _disk = disk ?? SystemDiskSpace.Instance;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _log = log;
        _minFree = minFreeBytes;
        _ownsHttp = http is null;
        _http = http ?? HarvestVideoSaver.CreateDefaultClient();
        _images = new HarvestImageSaver(_disk, _now, minFreeBytes);
        _video = new HarvestVideoSaver(_http, _disk, _now, minFreeBytes, videoDelay);
        Load(LoadRetries);
    }

    /// <summary>Đường dẫn hàng đợi bền mặc định (<c>harvest\media-queue.json</c>).</summary>
    public static string DefaultQueuePath() => Path.Combine(SuitePaths.WorkspaceModuleDir("harvest"), "media-queue.json");

    // ── Hàng đợi ────────────────────────────────────────────────────────────────────────────────────────────────────────

    public int PendingImageItems { get { lock (_gate) return _jobs.Count(j => !j.ImagesDone); } }
    /// <summary>Số SP còn việc video CÓ video (đang chờ tải / thử lại). Việc không có video (chỉ ghi <c>.none.json</c> / gỡ cặp cũ, không gọi mạng) không đếm — nó xong
    /// trong chớp mắt và không phải "video chờ tải" cho người đọc UI.</summary>
    public int PendingVideoItems { get { lock (_gate) return _jobs.Count(CountsAsPendingVideo); } }

    private static bool CountsAsPendingVideo(MediaJob j) => !j.VideoDone && j.Plan.HasVideo;

    /// <summary>Chỉ ĐỌC: SP còn việc ảnh / việc video chưa xong trong hàng đợi (file của SP đó đang hoặc sắp bị ghi đè). Bộ đẩy lên Hub bỏ qua phần tương ứng của các SP này ở lượt hiện tại.</summary>
    public MediaBusyItems BusyItems()
    {
        lock (_gate)
        {
            var images = new HashSet<long>();
            var videos = new HashSet<long>();
            foreach (var j in _jobs)
            {
                if (!j.ImagesDone) images.Add(j.Plan.ItemId);
                if (!j.VideoDone) videos.Add(j.Plan.ItemId);
            }
            return new MediaBusyItems(images, videos);
        }
    }

    /// <summary>SP vừa lưu xong: dựng việc ảnh + video từ JSON. true = đã xếp việc mới (hoặc thay việc cũ đổi nội dung); false = JSON không
    /// dùng được, hàng đầy, hoặc đã có đủ trên ổ / đã có việc y hệt. KHÔNG ném.</summary>
    public bool Enqueue(string? json)
    {
        try
        {
            var plan = HarvestMediaPlan.FromJson(json);
            if (plan is null) return false;
            var cfg = _settings();
            // Hàng đợi trên ổ đang chưa nạp được: ghi nhớ SP này đã đi qua Enqueue (dù việc có xong / bị Prune / gỡ vì đủ trên ổ ngay sau đó) — lúc nạp muộn,
            // việc CŨ của SP này trên ổ không được sống lại đè bản mới. Ghi nhớ TRƯỚC EnsureLoaded: lần nạp ngay dưới đây đã phải biết SP này.
            lock (_gate) { if (_loadPending) _enqueuedWhilePending.Add(plan.ItemId); }
            EnsureLoaded();   // hàng đợi trên ổ từng bị khoá lúc mở app: nạp lại TRƯỚC khi tra việc cũ / ghi file

            string? dropped = null;
            lock (_gate)
            {
                var existing = _jobs.FirstOrDefault(j => j.Plan.ItemId == plan.ItemId);
                if (existing is not null)
                {
                    if (existing.Plan.SameMediaAs(plan)) return false;   // y hệt việc đang có: bình thường
                    if (existing.ImageClaimed || existing.VideoClaimed) dropped = SupersedeBlockedMessage(plan.ItemId);
                }
            }
            if (dropped is not null) { _log?.Invoke($"Media: {dropped}"); return false; }

            // Kiểm ổ NGOÀI khoá (đọc vài file nhỏ): SP đã đủ ảnh / video khớp bản JSON này (cùng mã video) thì khỏi xếp việc.
            var imagesDone = plan.Images.Count == 0 || HarvestImageSaver.IsAlreadyComplete(cfg.ImageDirOf(plan.ItemId), plan);
            var videoDone = VideoSettled(cfg, plan);
            if (imagesDone && videoDone)
            {
                lock (_gate) _jobs.RemoveAll(j => j.Plan.ItemId == plan.ItemId && !j.ImageClaimed && !j.VideoClaimed);
                RefreshPending();
                return false;
            }

            string? refused = null;
            lock (_gate)
            {
                var existing = _jobs.FirstOrDefault(j => j.Plan.ItemId == plan.ItemId);
                if (existing is not null)
                {
                    if (existing.ImageClaimed || existing.VideoClaimed) refused = SupersedeBlockedMessage(plan.ItemId);
                    else _jobs.Remove(existing);
                }
                else if (_jobs.Count >= MaxJobs)
                {
                    refused = $"Hàng đợi ảnh / video trên máy đầy ({MaxJobs} SP) — SP {plan.ItemId} chưa được xếp lượt tải.";
                    Progress.NoteError(refused);
                }
                if (refused is null) _jobs.Add(MediaJob.From(plan, _now(), imagesDone, videoDone));
            }
            if (refused is not null) { _log?.Invoke($"Media: {refused}"); return false; }
            Save();
            RefreshPending();
            if (!videoDone) EnsureVideoWorker();
            return true;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Media: không xếp được việc ảnh / video ({ex.Message}).");
            return false;
        }
    }

    /// <summary>Phần video của <paramref name="plan"/> đã yên trên ổ chưa (không cần việc video):
    /// <list type="bullet">
    /// <item>cặp cũ LỖI THỜI (<see cref="VideoPair.IsStale"/>) → chưa: worker gỡ cặp cũ (và tải video mới nếu có link);</item>
    /// <item>SP chắc chắn không có video (<see cref="HarvestMediaPlan.NoVideoConfirmed"/>) → xong khi ĐÃ có <c>.none.json</c>; chưa có thì xếp việc để ghi nó
    /// (app đăng SP cần phân biệt "không có video" với "chưa xử lý");</item>
    /// <item>JSON không thấy video nhưng dữ liệu không đủ chắc → xong (không động tới ổ: không gỡ cặp, không ghi <c>.none.json</c>);</item>
    /// <item>SP có video: cặp đủ khớp mã → xong, trừ khi còn <c>.none.json</c> lạc (worker gỡ nó); không thì xong khi <c>.none.json</c> khớp (cùng khoá video đã bỏ,
    /// lý do chắc chắn, không có link mới — <see cref="VideoNone.Matches"/>); cặp đủ mà không so được mã (một bên không có mã) và plan không có link nào để thử thì
    /// cũng xong (không có gì làm được, không gỡ); còn lại → chưa (tải, hoặc — không link — bỏ video và ghi <c>.none.json</c>).</item>
    /// </list></summary>
    private static bool VideoSettled(LocalMediaSettings cfg, HarvestMediaPlan plan)
    {
        if (VideoPair.IsStale(cfg, plan)) return false;
        if (plan.NoVideoConfirmed) return File.Exists(cfg.VideoNoneOf(plan.ItemId));
        if (!plan.HasVideo) return true;
        var hasNone = File.Exists(cfg.VideoNoneOf(plan.ItemId));
        if (VideoMeta.TryReadComplete(cfg, plan.ItemId, plan.VideoId) is not null) return !hasNone;
        if (VideoNone.Matches(cfg, plan)) return true;
        // Đến đây cặp (nếu có) không chứng minh được là cùng video mà cũng không chứng minh được là lỗi thời; không còn link nào để thử tải → để nguyên.
        return !hasNone && !plan.VideoUrls.Any(u => HarvestVideoSaver.IsAllowedUrl(u, out _)) && VideoMeta.TryReadComplete(cfg, plan.ItemId) is not null;
    }

    private static string SupersedeBlockedMessage(long itemId) =>
        $"SP {itemId} cào lại có ảnh / video khác nhưng việc cũ đang chạy — bỏ lần này, chưa xếp việc mới (lượt cào sau của SP sẽ xếp lại).";

    private void RefreshPending()
    {
        int img, vid;
        lock (_gate) { img = _jobs.Count(j => !j.ImagesDone); vid = _jobs.Count(CountsAsPendingVideo); }
        Progress.SetPending(img, vid);
    }

    private MediaJob? Claim(Func<MediaJob, bool> eligible, Action<MediaJob> mark)
    {
        lock (_gate)
        {
            var job = _jobs.Where(eligible).OrderBy(j => j.AddedAt).FirstOrDefault();
            if (job is not null) mark(job);
            return job;
        }
    }

    /// <summary>Gỡ việc đã xong cả ảnh lẫn video.</summary>
    private void Prune()
    {
        lock (_gate) _jobs.RemoveAll(j => j.Finished && !j.ImageClaimed && !j.VideoClaimed);
    }

    // ── Ảnh: một lượt trong khoảng nghỉ ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Một lượt ảnh trong khoảng nghỉ giữa 2 SP: làm các việc ảnh chờ (cũ → mới) tới hạn chót <paramref name="budgetMs"/>. Cứng: dừng ở
    /// hạn chót + <see cref="Grace"/> kể cả khi extension treo. KHÔNG ném trừ huỷ của job. Cũng đánh thức worker video nếu còn video chờ.
    /// </summary>
    public async Task<MediaRound> RunImagesAsync(IImageFetcher fetcher, int budgetMs, CancellationToken cancellationToken)
    {
        EnsureVideoWorker();
        var deadline = _now() + TimeSpan.FromMilliseconds(Math.Max(0, budgetMs));
        var cfg = _settings();
        var stats = new ImageRunStats();
        var itemsDone = 0;
        int filesSaved = 0, filesSkipped = 0;
        var tried = new HashSet<MediaJob>();   // mỗi việc chỉ làm MỘT lần mỗi lượt (việc chưa xong không được nhặt lại ngay)
        string? stoppedBy = null;
        bool lowChanged = false;
        string? lowMessage = null;

        // Ổ đầy → không tải; cảnh báo MỘT lần mỗi lần đổi trạng thái.
        var free = _disk.FreeBytes(cfg.ImagesDir);
        lowMessage = LocalMediaDisk.LowMessage(cfg.ImagesDir, free, _minFree);
        lowChanged = Progress.SetLowDisk(video: false, lowMessage) && lowMessage is not null;
        if (lowMessage is not null) return new MediaRound(0, 0, 0, PendingImageItems, MediaRound.StopLowDisk, null, lowChanged, lowMessage);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(0, budgetMs)) + _grace);
        try
        {
            while (stoppedBy is null)
            {
                if ((deadline - _now()).TotalMilliseconds < MinStepMs) { stoppedBy = MediaRound.StopDeadline; break; }
                var job = Claim(j => !j.ImagesDone && !j.ImageClaimed && !tried.Contains(j) && j.ImageNotBefore <= _now(), j => j.ImageClaimed = true);
                if (job is null) break;
                tried.Add(job);
                try
                {
                    var outcome = await _images.RunAsync(job, cfg.ImagesDir, fetcher, stats,
                        () => (deadline - _now()).TotalMilliseconds < MinStepMs, limit.Token).ConfigureAwait(false);
                    job.ImageBusyCount = 0;   // dọn được thư mục: hết khoá
                    if (outcome.Done)
                    {
                        itemsDone++;
                        var saved = job.Slots.Count(s => s.Status == MediaSlotState.Saved);
                        var skipped = job.Slots.Count(s => s.Status == MediaSlotState.Skipped);
                        filesSaved += saved;
                        filesSkipped += skipped;
                        Progress.ImageItemSaved(saved, skipped);
                    }
                    stoppedBy = outcome.StoppedBy;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    stoppedBy = MediaRound.StopDeadline;   // hạn chót cứng: extension treo
                }
                catch (MediaDirBusyException ex)
                {
                    // Thư mục ảnh của SP này đang bị khoá (không dọn được): lỗi của riêng SP — việc nằm lại hàng (KHÔNG bỏ: manifest cũ đã mất, hết khoá
                    // thì làm tiếp), việc khác vẫn chạy tiếp. Nghỉ lùi theo số lần khoá; chỉ báo lần đầu và khi chạm ngưỡng, không mỗi khoảng nghỉ.
                    job.ImageBusyCount++;
                    var wait = ImageBusyBackoff(job.ImageBusyCount);
                    job.ImageNotBefore = _now() + wait;
                    if (job.ImageBusyCount == 1 || job.ImageBusyCount == ImageBusyWarnAt)
                    {
                        stats.LastError = $"SP {job.Plan.ItemId}: {ex.Message}"
                            + (job.ImageBusyCount == 1 ? "" : $" — đã bị khoá {job.ImageBusyCount} lần liên tiếp, kiểm tra chương trình đang giữ thư mục (diệt virus, Explorer, cửa sổ đang mở); vẫn thử lại sau mỗi {wait.TotalMinutes:0} phút");
                        Progress.NoteError(stats.LastError);
                        _log?.Invoke($"Media: {stats.LastError}");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    stats.LastError = $"SP {job.Plan.ItemId}: {ex.Message}";
                    Progress.NoteError(stats.LastError);
                    stoppedBy = MediaRound.StopError;   // lỗi ghi file / ổ: đừng lặp cả hàng đợi trong lượt này
                }
                finally
                {
                    lock (_gate) job.ImageClaimed = false;
                    Save();
                    Prune();
                    RefreshPending();
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            stoppedBy = MediaRound.StopDeadline;
        }

        // Cuối lượt: ô hỏng tạm chỉ mất lần thử khi CDN có trả lời bình thường cho ảnh khác (không thì là CDN chặn / mất mạng / extension chết).
        HarvestImageSaver.SettleAttempts(stats);
        Save();

        if (stoppedBy == MediaRound.StopLowDisk)
        {
            lowMessage = LocalMediaDisk.LowMessage(cfg.ImagesDir, _disk.FreeBytes(cfg.ImagesDir), _minFree) ?? "Ổ lưu ảnh gần đầy";
            lowChanged = Progress.SetLowDisk(video: false, lowMessage);
        }
        return new MediaRound(itemsDone, filesSaved, filesSkipped, PendingImageItems, stoppedBy, stats.LastError,
            stoppedBy == MediaRound.StopLowDisk && lowChanged, stoppedBy == MediaRound.StopLowDisk ? lowMessage : null);
    }

    // ── Video: worker nền ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Bật worker tải video nếu chưa chạy (idempotent). Gọi khi có video chờ / đầu mỗi lượt ảnh / đầu mỗi lần bấm Chạy.</summary>
    public void EnsureVideoWorker()
    {
        EnsureLoaded();
        lock (_gate)
        {
            if (_disposed || _videoRunning) return;
            if (!_jobs.Any(RunnableVideo)) return;
            _videoRunning = true;
            _videoCts = new CancellationTokenSource();
            var ct = _videoCts.Token;
            _videoTask = Task.Run(() => VideoLoopAsync(ct));
        }
    }

    /// <summary>Việc video chưa xong, chưa ai nhận, hết nghỉ lùi. Không điều kiện "có link": việc không link mà chưa xong chính là việc DỌN cặp
    /// video cũ lỗi thời (<see cref="Enqueue"/> chỉ để lại việc như vậy khi có cặp cũ cần gỡ).</summary>
    private bool RunnableVideo(MediaJob j) =>
        !j.VideoDone && !j.VideoClaimed && j.VideoNotBefore <= _now();

    private async Task VideoLoopAsync(CancellationToken ct)
    {
        var exitedCleanly = false;   // đã tự hạ cờ _videoRunning trong khoá (hết việc / ổ đầy)
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var cfg = _settings();
                var low = LocalMediaDisk.LowMessage(cfg.VideosDir, _disk.FreeBytes(cfg.VideosDir), _minFree);

                // Phân loại việc "cần gọi mạng" / "chỉ việc trên ổ" (ghi `.none.json`, gỡ cặp cũ, gỡ none lạc) NGOÀI khoá — có đọc ổ. Việc mới xếp sau bản chụp này
                // chưa có trong bảng thì phân loại lại bằng plan (không đọc ổ) ngay trong khoá.
                List<MediaJob> snapshot;
                lock (_gate) snapshot = [.. _jobs.Where(j => !j.VideoDone)];
                var needsNet = new Dictionary<MediaJob, bool>(ReferenceEqualityComparer.Instance);
                foreach (var j in snapshot) needsNet[j] = HarvestVideoSaver.NeedsNetwork(j, cfg);

                MediaJob? job;
                bool blocked;
                lock (_gate)
                {
                    bool Net(MediaJob j) => needsNet.TryGetValue(j, out var n) ? n : HarvestVideoSaver.NeedsNetwork(j);
                    // Chọn việc và hạ cờ chạy trong CÙNG một khoá: việc mới xếp ngay sau đó thấy cờ false và bật worker mới.
                    // Ổ gần đầy chỉ chặn việc cần TẢI; việc chỉ-ghi-file (vài trăm byte) vẫn chạy. Việc chỉ-ghi-file đi TRƯỚC (không chờ các lượt tải dài), rồi việc chưa hỏng lần
                    // nào (một video lỗi dai không chặn đầu hàng), rồi việc cũ nhất.
                    blocked = low is not null && _jobs.Any(j => !j.VideoDone && Net(j));
                    job = _jobs.Where(j => RunnableVideo(j) && (low is null || !Net(j)))
                        .OrderBy(j => Net(j) ? 1 : 0).ThenBy(j => j.VideoFailures).ThenBy(j => j.AddedAt).FirstOrDefault();
                    if (job is null) { _videoRunning = false; exitedCleanly = true; }
                    else job.VideoClaimed = true;
                }
                if (Progress.SetLowDisk(video: true, blocked ? low : null) && blocked) _log?.Invoke($"⚠ {low}");
                if (job is null) return;
                try
                {
                    if (job.VideoGaveUp) GiveUpVideo(job, job.VideoLastError ?? "không tải được", job.VideoGiveUpCode);   // đã bỏ video mới, chỉ còn gỡ cặp cũ
                    else ApplyVideo(job, await _video.RunAsync(job, cfg, ct).ConfigureAwait(false));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Progress.NoteError($"Video SP {job.Plan.ItemId}: {ex.Message}");
                    RegisterVideoFailure(job, ex.Message);
                }
                finally
                {
                    lock (_gate) job.VideoClaimed = false;
                    Save();
                    Prune();
                    RefreshPending();
                }
            }
        }
        catch (OperationCanceledException) { /* Dừng / đóng app */ }
        catch (Exception ex) { _log?.Invoke($"Media: worker video dừng vì lỗi ({ex.Message})."); }
        finally
        {
            if (!exitedCleanly) lock (_gate) _videoRunning = false;
        }
    }

    private void ApplyVideo(MediaJob job, VideoOutcome o)
    {
        switch (o.Result)
        {
            case VideoResult.Saved:
                job.VideoDone = true;
                _lastVideoOkAt = _now();
                Progress.VideoSaved(o.Meta?.WithinShopeeLimits ?? false);
                if (o.Meta is { WithinShopeeLimits: false } m) _log?.Invoke($"Video SP {job.Plan.ItemId}: đã lưu nhưng ngoài giới hạn Shopee ({m.Reason}).");
                break;
            case VideoResult.AlreadyHave:
                // Cặp đủ khớp mã: nếu còn `.none.json` lạc (không bao giờ cùng tồn tại với json của cặp) thì gỡ; không gỡ được → lỗi tạm, thử lại.
                if (RemoveNone(job)) job.VideoDone = true;
                break;
            case VideoResult.IoBusy:
                // `.none.json` cũ không gỡ được trước lúc tải (bị khoá): lỗi tạm của ổ đĩa — nghỉ lùi, không tải, KHÔNG tính lần thử CDN.
                NoteVideoIoFailure(job, $"Video SP {job.Plan.ItemId}: {o.Reason} — thử lại sau.");
                break;
            case VideoResult.NoVideo:
                // SP không còn video: cặp video cũ trên ổ là dữ liệu thừa, gỡ đi (chỉ khi dữ liệu đủ chắc — DropStalePair dùng VideoPair.IsStale); không phải lỗi.
                if (!DropStalePair(job, "SP không còn video")) break;
                // Chắc chắn không có video → ghi `.none.json` SAU khi đã gỡ cặp cũ. Dữ liệu không đủ chắc → không ghi gì, chỉ coi như xong.
                if (job.Plan.NoVideoConfirmed && !WriteNone(job, "SP không có video", VideoNoneReason.NoVideo)) break;
                job.VideoDone = true;
                break;
            case VideoResult.LowDisk:
                job.VideoNotBefore = _now().AddMinutes(1);   // ổ đầy: vòng ngoài đã báo; không tính lần thử
                break;
            case VideoResult.Gone:
                // 404 / 410 / quá lớn: CDN vẫn trả lời bình thường. Gone KHÔNG gọi mạng (không link, host lạ) thì không nói gì về CDN → không đụng mốc này.
                if (o.CdnAnswered) _lastVideoOkAt = _now();
                GiveUpVideo(job, o.Reason ?? "không tải được", o.ReasonCode);
                break;
            default:
                RegisterVideoFailure(job, o.Reason ?? "lỗi tạm");
                break;
        }
    }

    /// <summary>Video hỏng tạm: nghỉ lùi; chỉ tính lần thử (tới <see cref="MaxVideoAttempts"/> thì bỏ) khi CDN video vừa trả lời bình thường cho
    /// video khác — còn không (CDN chặn cả loạt / mất mạng) thì giữ nguyên việc, thử lại chậm.</summary>
    private void RegisterVideoFailure(MediaJob job, string reason)
    {
        job.VideoFailures++;
        job.VideoLastError = reason;
        job.VideoNotBefore = _now() + VideoBackoff(job.VideoFailures);
        if (_now() - _lastVideoOkAt <= VideoHealthyWindow) job.VideoAttempts++;
        if (job.VideoAttempts >= MaxVideoAttempts) GiveUpVideo(job, reason, VideoNoneReason.Attempts);
    }

    /// <summary>Bỏ video MỚI của SP (hết link / quá lớn / hết lượt thử). Cặp video CŨ lỗi thời còn trên ổ phải gỡ luôn — không thì app đăng SP
    /// vẫn thấy json cũ và đăng video đã lỗi thời. Gỡ không được (json bị khoá) → chưa bỏ xong: <see cref="MediaJob.VideoGaveUp"/> + nghỉ lùi,
    /// lần sau chỉ gỡ tiếp, không tải lại.</summary>
    private void GiveUpVideo(MediaJob job, string reason, string? reasonCode)
    {
        job.VideoLastError = reason;
        job.VideoGiveUpCode = reasonCode;
        // Gỡ cặp cũ TRƯỚC, rồi mới ghi `.none.json` (không bao giờ cùng tồn tại với json của cặp). Một trong hai chưa xong (file bị khoá) → chưa bỏ xong.
        if (!DropStalePair(job, reason) || !WriteNone(job, $"Không tải được video: {reason}", reasonCode)) { job.VideoGaveUp = true; return; }
        job.VideoGaveUp = false;
        job.VideoDone = true;
        Progress.VideoFailed($"Video SP {job.Plan.ItemId}: {reason}");
        _log?.Invoke($"⚠ Video SP {job.Plan.ItemId}: bỏ — {reason}");
    }

    /// <summary>Gỡ cặp video cũ lỗi thời của <paramref name="job"/> nếu có (<see cref="VideoPair.IsStale"/>). true = không còn gì để gỡ;
    /// false = json cũ không gỡ được (lỗi tạm): ghi lỗi + log, nghỉ lùi, việc nằm lại để thử lại.</summary>
    private bool DropStalePair(MediaJob job, string why)
    {
        var cfg = _settings();
        try
        {
            if (!VideoPair.IsStale(cfg, job.Plan)) return true;
            VideoPair.Remove(cfg, job.Plan.ItemId);
            _log?.Invoke($"Video SP {job.Plan.ItemId}: đã gỡ video cũ trên ổ ({why}).");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NoteVideoIoFailure(job, $"Video SP {job.Plan.ItemId}: chưa gỡ được video cũ trên ổ ({ex.Message}) — thử lại sau.");
        }
    }

    /// <summary>Ghi <c>&lt;itemId&gt;.none.json</c> ("SP không có video để đăng", kèm <paramref name="reasonCode"/> + các link của plan đã thử) — gọi SAU <see cref="DropStalePair"/>.
    /// Còn <c>&lt;itemId&gt;.json</c> trên ổ: cặp ĐỦ (mp4 còn, đúng dung lượng; được giữ vì không so được mã / cùng mã) thì KHÔNG ghi — hai file không bao giờ cùng tồn tại;
    /// cặp KHÔNG đủ (mp4 mất / sai dung lượng, json hỏng) thì json là mồ côi (app đăng SP thấy json sẽ tin là có video) → gỡ json (rồi mp4) TRƯỚC, ghi none SAU.
    /// true = đã ghi hoặc không cần ghi; false = không gỡ / ghi được (lỗi IO tạm): ghi lỗi + log, nghỉ lùi, việc nằm lại để thử lại.</summary>
    private bool WriteNone(MediaJob job, string reason, string? reasonCode)
    {
        var cfg = _settings();
        try
        {
            if (File.Exists(cfg.VideoMetaOf(job.Plan.ItemId)))
            {
                if (VideoMeta.TryReadComplete(cfg, job.Plan.ItemId) is not null)
                {
                    _log?.Invoke($"Video SP {job.Plan.ItemId}: còn video cũ trên ổ (không chứng minh được là lỗi thời) — không ghi file đánh dấu không-có-video.");
                    return true;
                }
                VideoPair.Remove(cfg, job.Plan.ItemId);
                _log?.Invoke($"Video SP {job.Plan.ItemId}: đã gỡ json video mồ côi (mp4 thiếu / sai dung lượng) trước khi đánh dấu không-có-video.");
            }
            VideoNone.Write(cfg, job.Plan.ItemId, reason, job.Plan.VideoId, _now(), reasonCode, [.. job.Plan.VideoUrls]);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NoteVideoIoFailure(job, $"Video SP {job.Plan.ItemId}: chưa ghi được file đánh dấu không-có-video ({ex.Message}) — thử lại sau.");
        }
    }

    /// <summary>Gỡ <c>.none.json</c> lạc cạnh cặp video đủ. true = không còn; false = không gỡ được (lỗi tạm, nghỉ lùi).</summary>
    private bool RemoveNone(MediaJob job)
    {
        var cfg = _settings();
        try
        {
            if (!File.Exists(cfg.VideoNoneOf(job.Plan.ItemId))) return true;
            VideoNone.Remove(cfg, job.Plan.ItemId);
            _log?.Invoke($"Video SP {job.Plan.ItemId}: đã gỡ file đánh dấu không-có-video (SP có video hợp lệ trên ổ).");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NoteVideoIoFailure(job, $"Video SP {job.Plan.ItemId}: chưa gỡ được file đánh dấu không-có-video ({ex.Message}) — thử lại sau.");
        }
    }

    /// <summary>Lỗi IO tạm khi động tới file video: ghi lỗi + log, nghỉ lùi; luôn trả false (việc chưa xong).</summary>
    private bool NoteVideoIoFailure(MediaJob job, string msg)
    {
        job.VideoFailures++;
        job.VideoNotBefore = _now() + VideoBackoff(job.VideoFailures);
        Progress.NoteError(msg);
        _log?.Invoke($"⚠ {msg}");
        return false;
    }

    /// <summary>Task của worker video hiện tại (đã xong nếu không chạy) — để test / đóng app chờ.</summary>
    internal Task VideoWorkerTask { get { lock (_gate) return _videoTask; } }

    /// <summary>Dừng worker video (nút Dừng / đóng app). Việc dở giữ nguyên trong hàng đợi, lần Chạy sau tải tiếp.</summary>
    public async Task StopVideoWorkerAsync(TimeSpan? wait = null)
    {
        Task task;
        lock (_gate)
        {
            try { _videoCts?.Cancel(); } catch { }
            task = _videoTask;
        }
        try { await task.WaitAsync(wait ?? TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch { }
        FlushPendingQueue();   // đóng app thường đi qua đây (HarvestRuntime.ShutdownAsync): cơ hội cuối nạp + ghi hàng đợi còn kẹt
    }

    // ── Bền ──────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Số lần đọc lại + nghỉ giữa các lần khi file hàng đợi đang bị khoá chia sẻ (diệt virus, bản sao khác của app).</summary>
    private const int LoadRetries = 3;
    private const int LoadRetryDelayMs = 150;

    /// <summary>true = file hàng đợi CÓ trên ổ nhưng chưa đọc được và cũng không đổi tên giữ lại được (đang bị khoá lâu): hàng trong RAM chưa
    /// gộp với hàng trên ổ, nên <see cref="Save"/> KHÔNG được ghi đè file. Mỗi lần <see cref="Enqueue"/> / <see cref="Save"/> / bật worker thử nạp lại.</summary>
    private volatile bool _loadPending;
    private readonly object _loadLock = new();

    private void Load(int retries) { lock (_loadLock) LoadLocked(retries); }

    /// <summary>Hết chờ nạp (không còn hàng trên ổ cần gộp): hạ cờ và quên tập SP đã đi qua <see cref="Enqueue"/> lúc chờ — cùng khoá <c>_gate</c> với việc ghi
    /// nhận tập đó, nên không SP nào lọt giữa hai việc.</summary>
    private void ResolvePending()
    {
        lock (_gate) { _enqueuedWhilePending.Clear(); _loadPending = false; }
    }

    /// <summary>Thử nạp lại khi lần nạp trước bị khoá (một lần đọc, không ngủ chờ — gọi nhiều lần trong lượt). Không có gì chờ nạp thì không làm gì.</summary>
    private void EnsureLoaded()
    {
        if (!_loadPending) return;
        lock (_loadLock) { if (_loadPending) LoadLocked(0); }
    }

    /// <summary>
    /// Đọc hàng đợi bền và GỘP vào hàng đang có trong RAM (việc cùng SP: bản trong RAM thắng — mới hơn). Lỗi IO tạm (khoá chia sẻ) thử lại
    /// <paramref name="retries"/> lần ngắn. File đọc được mà hỏng / không phải hàng đợi → ĐỔI TÊN thành <c>media-queue.json.bad-&lt;yyyyMMddHHmmss&gt;</c>
    /// (giữ lại, không xoá) rồi chạy tiếp. Vẫn không đọc được, và đổi tên cũng không được (khoá lâu) → <see cref="_loadPending"/>: không ghi đè
    /// file, lần sau thử lại — đừng bắt đầu hàng trống rồi để <see cref="Save"/> ghi đè mất cả hàng đang dở.
    /// </summary>
    private void LoadLocked(int retries)
    {
        if (_queuePath is null) return;
        var wasPending = _loadPending;
        if (!File.Exists(_queuePath)) { ResolvePending(); return; }
        string? failure = null;
        MediaQueueFile? f = null;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                f = JsonSerializer.Deserialize<MediaQueueFile>(File.ReadAllText(_queuePath, Encoding.UTF8), LocalMediaIo.CompactJsonOptions);
                if (f?.Jobs is null) failure = "nội dung không phải hàng đợi";
                break;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                ResolvePending();
                return;   // file vừa biến mất: coi như chưa có hàng đợi
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < retries) { Thread.Sleep(LoadRetryDelayMs); continue; }
                failure = $"không đọc được file: {ex.Message}";
                break;
            }
            catch (Exception ex)
            {
                failure = ex.Message;   // JSON hỏng: đọc lại cũng vậy
                break;
            }
        }

        if (failure is not null)
        {
            if (QuarantineQueue(failure, announceFailure: !wasPending)) ResolvePending();   // file hỏng đã giữ lại: không còn gì trên ổ để gộp
            else lock (_gate) _loadPending = true;
        }
        else
        {
            var live = f!.Jobs.Where(j => j?.Plan is { ItemId: > 0 } && !j.Finished).ToList();
            var dropped = 0;
            lock (_gate)
            {
                var have = _jobs.Select(j => j.Plan.ItemId).ToHashSet();
                foreach (var j in live)
                {
                    if (have.Contains(j.Plan.ItemId)) continue;   // cùng SP đã có việc trong RAM (mới hơn): giữ bản đó
                    // SP đã đi qua Enqueue lúc chưa nạp được: việc trong RAM của nó có thể đã xong + bị Prune (hoặc bị gỡ vì ổ đã đủ) nên không còn trong _jobs —
                    // nhưng bản trên ổ vẫn CŨ hơn, không được sống lại (tải ảnh / video bản cũ đè bản mới, hoặc gỡ video mới tốt).
                    if (_enqueuedWhilePending.Contains(j.Plan.ItemId)) continue;
                    if (_jobs.Count >= MaxJobs) { dropped++; continue; }
                    have.Add(j.Plan.ItemId);
                    _jobs.Add(j);
                }
                // Hạ cờ SAU khối gộp (cùng khoá _gate): một Save chạy giữa lúc đang gộp phải thấy "chưa nạp xong" và không ghi file, chứ không chụp hàng RAM
                // chưa có việc trên ổ rồi ghi đè mất chúng.
                _enqueuedWhilePending.Clear();
                _loadPending = false;
            }
            if (dropped > 0) _log?.Invoke($"Media: hàng đợi có {live.Count} việc, chỉ nhận {MaxJobs} đầu — {dropped} SP cuối bị bỏ.");
            if (wasPending) _log?.Invoke($"Media: đã đọc lại được hàng đợi ảnh / video (trước đó bị khoá) — gộp {live.Count} việc cũ vào hàng hiện có.");
        }
        RefreshPending();
    }

    /// <summary>Đổi tên file hàng đợi hỏng sang <c>.bad-&lt;thời điểm&gt;</c> (không đè bản .bad cũ). true = đã giữ lại, đường trống để chạy tiếp.
    /// false = không đổi tên được (file còn nguyên, đang bị khoá) — người gọi giữ <see cref="_loadPending"/>; chỉ báo ở lần đầu
    /// (<paramref name="announceFailure"/>), các lần thử lại sau không lặp log.</summary>
    private bool QuarantineQueue(string failure, bool announceFailure)
    {
        var stamp = _now().ToLocalTime().ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            var target = $"{_queuePath}.bad-{stamp}";
            for (var i = 1; File.Exists(target); i++) target = $"{_queuePath}.bad-{stamp}-{i}";
            File.Move(_queuePath!, target);
            _log?.Invoke($"Media: hàng đợi ảnh / video hỏng ({failure}) — đã giữ lại thành {Path.GetFileName(target)}, bắt đầu hàng trống.");
            return true;
        }
        catch (Exception ex)
        {
            if (announceFailure)
            {
                var msg = $"hàng đợi ảnh / video hỏng ({failure}) và không đổi tên giữ lại được ({ex.Message}) — chưa ghi file hàng đợi để khỏi mất việc cũ, sẽ đọc lại sau; việc xếp mới giữ trong bộ nhớ.";
                _log?.Invoke($"Media: {msg}");
                Progress.NoteError(msg);
            }
            return false;
        }
    }

    private void Save()
    {
        if (_queuePath is null) return;
        EnsureLoaded();
        // Chụp + ghi file TRONG cùng một khoá ghi: hai Save đồng thời nối đuôi nhau, bản chụp sau luôn ghi sau — bản chụp cũ không bao giờ đè bản mới.
        // _gate chỉ giữ lúc chụp (ngắn), không giữ lúc ghi file.
        lock (_saveLock)
        {
            if (_loadPending) return;   // file trên ổ chưa đọc được: ghi bây giờ là đè mất hàng cũ
            try
            {
                string json;
                lock (_gate)
                    json = JsonSerializer.Serialize(new MediaQueueFile { Jobs = [.. _jobs.Where(j => !j.Finished)] }, LocalMediaIo.CompactJsonOptions);
                LocalMediaIo.WriteAtomicText(_queuePath, json);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Media: không ghi được hàng đợi ảnh / video ({ex.Message}).");
            }
        }
    }

    /// <summary>Đóng app / dừng worker mà hàng đợi trên ổ vẫn đang chờ nạp (file bị khoá từ lúc mở): thử nạp lần cuối — được thì gộp và ghi xuống ổ luôn; vẫn
    /// không được thì việc đang giữ trong bộ nhớ sẽ MẤT khi đóng app → ghi log + lỗi hiện cho người dùng biết số việc. Hàng đợi bình thường thì không làm gì
    /// (mọi thay đổi đã được ghi ngay).</summary>
    private void FlushPendingQueue()
    {
        if (_queuePath is null || !_loadPending) return;
        try
        {
            EnsureLoaded();
            if (!_loadPending) { Save(); return; }
            int lost;
            lock (_gate) lost = _jobs.Count(j => !j.Finished);
            if (lost == 0) return;
            var msg = $"hàng đợi ảnh / video trên ổ vẫn bị khoá — {lost} việc đang giữ trong bộ nhớ chưa ghi được xuống ổ, sẽ MẤT nếu đóng app (cào lại SP sẽ xếp lại việc).";
            _log?.Invoke($"Media: {msg}");
            Progress.NoteError(msg);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Media: không ghi được hàng đợi ảnh / video lần cuối ({ex.Message}).");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _videoCts?.Cancel(); } catch { }
        }
        FlushPendingQueue();
        if (_ownsHttp) _http?.Dispose();
    }
}
