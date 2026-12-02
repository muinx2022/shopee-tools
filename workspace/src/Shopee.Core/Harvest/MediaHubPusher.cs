using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Shopee.Core.Coordination;

namespace Shopee.Core.Harvest;

/// <summary>
/// Đẩy ẢNH + VIDEO đã lưu trên ổ máy cào lên Hub (plan <c>workspace/plans/2026-12-01-harvest-day-media-len-hub.md</c>). Chỉ ĐỌC ổ (không sửa file Harvest ghi),
/// chỉ GHI sổ đẩy (<see cref="MediaPushLedger"/>).
/// <list type="bullet">
/// <item><b>Ảnh</b>: kho ảnh gốc của Hub (mã = <c>shopeeHash</c> trong <c>manifest.json</c>). Gom lô ≤ 200 mã hỏi Hub thiếu gì, chỉ đẩy phần thiếu (song song 2); một
/// mã dùng ở nhiều SP chỉ đẩy một lần mỗi lượt. Trước khi gửi kiểm cỡ + md5 của bytes với manifest — lệch thì SP đó lỗi lượt này, không ghi sổ.</item>
/// <item><b>Video</b>: kho <c>/files</c> (<see cref="HubVideoFiles"/>): mp4 rồi meta (JSON <see cref="VideoMeta"/> nguyên văn), lần lượt từng video. TÊN GỒM MÃ NỘI DUNG và
/// bất biến (Cloudflare lưu đệm đường <c>/files/*.mp4</c>): tên đã có thì không bao giờ PUT đè. Hub KHÔNG tự chặn
/// đầy đĩa cho <c>/files</c> nên tự kiểm dung lượng trống trước khi đẩy và cứ mỗi <see cref="VideoDiskCheckEvery"/> video.
/// <b>Hai máy cùng đẩy</b>: Hub đã có cặp HỢP LỆ khác cùng itemId thì tải meta của nó, so <c>SavedAt</c> — Hub mới hơn hoặc bằng VÀ cùng video (<c>ShopeeVideoId</c>) → KHÔNG đẩy, KHÔNG xoá
/// (ghi sổ để không lặp). <c>SavedAt</c> là giờ TẢI XONG chứ không phải giờ cào: Hub có bản mới hơn hoặc bằng nhưng <c>ShopeeVideoId</c> KHÁC → vẫn đẩy bản mình và KHÔNG xoá bản kia (máy xuất chọn
/// theo mã video hiện hành). Hub cũ hơn → đẩy rồi xoá cặp cũ; không đọc được meta Hub → không đẩy video SP đó lượt này (không ghi sổ, không xoá); meta rác (sai dạng / sai itemId / sai tên) → đẩy bản mình, không xoá rác.
/// Chỉ XOÁ cặp của máy khác khi CHẮC cùng video (hai bên đều có mã video và bằng nhau); thiếu mã một bên thì không xoá, và Hub thiếu mã còn bản mình có mã thì không bỏ đẩy. Hai cặp có thể dùng chung một mp4
/// (mã video đổi mà bytes giữ nguyên): chỉ xoá mp4 khi không còn meta nào khác trỏ tới nó — xét trên manifest MỚI đọc ngay trước khi xoá mp4 (không đọc được thì chỉ xoá meta).
/// <b>Mồ côi</b>: chỉ dọn META của SP này không có mp4 cùng md5 (đẩy dở / xoá cặp cũ hỏng một nửa) và cũ hơn <see cref="OrphanMinAge"/> — theo manifest MỚI đọc ngay trước khi xoá. KHÔNG BAO GIỜ xoá mp4 mồ côi
/// (mp4 lên trước meta nên có thể là máy khác đang đẩy dở, và lệch đồng hồ giữa các máy làm "đủ cũ" không đáng tin): mp4 thừa chờ hạn 30 ngày của Hub. Bên đẩy: mp4 đã nằm sẵn trên Hub (không PUT lượt này) phải được
/// xác nhận còn đó (manifest mới) trước khi ghi sổ, mất thì PUT lại.</item>
/// <item><b>Lỗi ảnh (PUT)</b>: 507 → dừng riêng ẢNH (vẫn làm video); 401 / 403 → dừng hẳn; 413 / 415 / 400 kèm <c>corrupt-image</c>·<c>empty</c>·<c>bad-id</c> → bỏ riêng ảnh đó;
/// 404 / 405 → Hub cũ, dừng ảnh; MỌI lỗi còn lại (mạng, timeout, 5xx, 429, 4xx lạ, 400 không mã) → thử lại <see cref="MaxRetries"/> lần lùi dần, vẫn lỗi ở
/// <see cref="MaxConsecutiveNetworkFailures"/> mục LIÊN TIẾP → dừng. Chỉ một mục đẩy THÀNH CÔNG mới đưa bộ đếm "liên tiếp" về 0. Báo "mất kết nối" CHỈ khi lỗi là không nối được / hết giờ,
/// hoặc khi hỏi lại dung lượng Hub ngay sau đó cũng hỏng; Hub còn trả lời HTTP thì chỉ dừng riêng phần ẢNH của lượt (vẫn làm video) và ảnh lỗi tạm xếp SAU ảnh khác ở lượt kế.</item>
/// <item>Một lượt tại một thời điểm; huỷ được ngay giữa file; tiến độ qua <see cref="Progress"/> + <see cref="Changed"/>. Log chỉ vài dòng mỗi lượt, không URL, không token.</item>
/// <item>Sổ đẩy bị khoá / không đọc được → lượt <see cref="MediaPushOutcome.Failed"/> (không đoán, không ghi đè sổ). Thư mục ảnh / video biến mất (sổ đã có dữ liệu của chính phần đó) hoặc không đọc được →
/// chỉ phần ẢNH / VIDEO tương ứng bị bỏ qua, phần kia vẫn đẩy, kết cục <see cref="MediaPushOutcome.Failed"/> kèm tên thư mục.</item>
/// <item>File Harvest đang ghi: SP còn việc ảnh / video trong hàng đợi media, hoặc file bị khoá lúc quét → bỏ qua lượt này (đếm, báo "N SP đang bận"). Mọi lần đọc file của Harvest
/// mở với <c>FileShare.ReadWrite | FileShare.Delete</c> và đọc một mạch vào bộ nhớ rồi đóng. Bit Delete giữ cho <c>File.Delete</c> của Harvest không bị cản lúc ta đang đọc; còn <c>File.Move(overwrite)</c> đè lên file ta
/// đang mở thì Windows VẪN từ chối (đã đo) — nhưng chỉ trong lúc ta giữ tay cầm (vài mili giây, tới vài chục mili giây với mp4 vài chục MB) và Harvest tự thử lại (<c>LocalMediaIo.MoveOver</c>: 3 lần cách 80 ms);
/// cộng với việc bỏ qua SP còn việc trong hàng đợi media nên hầu như không bao giờ đụng nhau.</item>
/// </list>
/// </summary>
public sealed class MediaHubPusher
{
    public const int MissingBatch = SourceImageLimits.MaxIdsPerCall;
    public const int ImageParallelism = 2;
    public const int MaxRetries = 3;
    public const int MaxConsecutiveNetworkFailures = 3;
    /// <summary>Số lần thử đọc lại sổ đẩy (sau lần nạp đầu) trước khi từ chối chạy lượt.</summary>
    public const int LedgerLoadRetries = 3;
    /// <summary>Hub trống dưới mức này thì không đẩy video (10 GB).</summary>
    public const long MinHubFreeForVideoBytes = 10L * 1024 * 1024 * 1024;
    public const int VideoDiskCheckEvery = 20;
    private const long MaxLocalFileBytes = 64L * 1024 * 1024;
    /// <summary>META mồ côi (không mp4, không thuộc cặp hợp lệ nào) trên Hub chỉ bị xoá khi cũ hơn chừng này. Không áp cho mp4: mp4 mồ côi không bao giờ bị xoá (xem <c>DeleteOrphansAsync</c>).</summary>
    public static readonly TimeSpan OrphanMinAge = TimeSpan.FromHours(6);

    private readonly Func<LocalMediaSettings> _settings;
    private readonly Func<IMediaHubPort?> _port;
    private readonly MediaPushLedger _ledger;
    private readonly Action<string>? _log;
    private readonly Func<int, CancellationToken, Task> _retryDelay;
    private readonly Func<int, CancellationToken, Task> _ledgerDelay;
    private readonly int _imageParallelism;
    private readonly Func<MediaBusyItems>? _busy;
    private readonly Func<DateTimeOffset> _now;
    /// <summary>CHỈ cho test: gọi (cùng luồng) ngay sau khi mở file của Harvest và TRƯỚC khi đọc — lúc ta đang giữ tay cầm — để test thử <c>File.Delete</c> / <c>File.Move(overwrite)</c> như Harvest.</summary>
    internal Action<string>? WhileFileOpenForTest { get; set; }
    /// <summary>Mã ảnh bị lỗi TẠM ở lượt trước: lượt sau xếp SAU ảnh khác (vài ảnh hỏng không che ảnh tốt). Chỉ trong bộ nhớ của phiên.</summary>
    private readonly HashSet<string> _flakyImages = new(StringComparer.Ordinal);
    private const int FlakyImagesMax = 20_000;
    /// <summary>Trần số cặp video của máy khác (cùng itemId) mà bộ đẩy chịu tải meta để so. Từ khi cặp KHÁC video không bị xoá nữa (M10), số cặp của một SP trên Hub chỉ tăng (mỗi máy × mỗi video đã cào, hết hạn
    /// sau 30 ngày): trần cũ 4 (xét theo Mtime mới nhất trước) làm sót cặp CÙNG video mới hơn ở vị trí ≥ 5 → đẩy thừa. 32 là mức rộng hơn nhiều so với thực tế (vài cặp); quá trần thì phần còn lại không được so
    /// (không xoá, không chặn đẩy).</summary>
    public const int MaxOtherPairsCompared = 32;
    /// <summary>mp4 đã nằm trên Hub (tên theo nội dung, lượt này không PUT) mà cũ hơn chừng này thì PUT lại cùng bytes để làm mới <c>Mtime</c> trước khi ghi sổ — Hub xoá theo Mtime từng file ở 30 ngày, meta mới đẩy
    /// không được sống lâu hơn mp4 của chính nó.</summary>
    public static readonly TimeSpan Mp4RefreshAge = TimeSpan.FromDays(20);

    private readonly object _gate = new();
    private RunState? _state;
    private CancellationTokenSource? _runCts;
    private TaskCompletionSource _idle = Done();
    private MediaPushProgress _last = MediaPushProgress.Idle;

    /// <param name="imageParallelism">Số ảnh gửi song song (mặc định <see cref="ImageParallelism"/>; test đặt 1 để thứ tự gửi xác định).</param>
    /// <param name="busy">SP còn việc ảnh / video trong hàng đợi media của Harvest (null = không biết, coi như không SP nào bận). Đọc lại mỗi lượt quét.</param>
    public MediaHubPusher(Func<LocalMediaSettings> settings, Func<IMediaHubPort?> port, string? ledgerPath, Action<string>? log = null,
        Func<DateTimeOffset>? now = null, Func<int, CancellationToken, Task>? retryDelay = null, int imageParallelism = ImageParallelism,
        Func<MediaBusyItems>? busy = null)
    {
        _settings = settings;
        _busy = busy;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _port = port;
        _log = log;
        _ledger = new MediaPushLedger(ledgerPath, now, log);
        _retryDelay = retryDelay ?? DefaultRetryDelay;
        _ledgerDelay = retryDelay ?? ((attempt, ct) => Task.Delay(TimeSpan.FromMilliseconds(300 * attempt), ct));
        _imageParallelism = Math.Max(1, imageParallelism);
    }

    /// <summary>Lùi dần: 2 s, 5 s, 10 s.</summary>
    private static Task DefaultRetryDelay(int attempt, CancellationToken ct) =>
        Task.Delay(TimeSpan.FromSeconds(attempt switch { 1 => 2, 2 => 5, _ => 10 }), ct);

    public MediaPushLedger Ledger => _ledger;

    /// <summary>Bắn (có thể từ luồng nền) mỗi khi <see cref="Progress"/> đổi.</summary>
    public event Action? Changed;

    public bool IsRunning { get { lock (_gate) return _state is not null; } }

    /// <summary>Kết quả lượt đẩy xong gần nhất (null = chưa có lượt nào trong phiên này). Lượt bị từ chối vì đang có lượt khác chạy không ghi đè.</summary>
    public MediaPushResult? LastResult { get; private set; }

    public MediaPushProgress Progress
    {
        get
        {
            RunState? st;
            lock (_gate) st = _state;
            return st is null ? _last : st.Snapshot(running: true);
        }
    }

    /// <summary>Huỷ lượt đang chạy (không có thì thôi). Phần đã xong giữ trong sổ.</summary>
    public void Cancel()
    {
        CancellationTokenSource? cts;
        lock (_gate) cts = _runCts;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Chờ lượt đang chạy xong (huỷ xong) tối đa <paramref name="timeout"/>. true = rảnh. <paramref name="ct"/> huỷ → ném.</summary>
    public async Task<bool> WaitIdleAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        Task idle;
        lock (_gate) idle = _idle.Task;
        if (idle.IsCompleted) return true;
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(timeout, delayCts.Token);
        var done = await Task.WhenAny(idle, delay).ConfigureAwait(false);
        if (done == idle) delayCts.Cancel();
        ct.ThrowIfCancellationRequested();
        return done == idle;
    }

    private static TaskCompletionSource Done()
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        t.SetResult();
        return t;
    }

    // ── Sổ + ước tính (hộp xác nhận) ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>null = sổ đã nạp. Sổ có mà đọc không được (đang bị khoá…) thì thử lại <see cref="LedgerLoadRetries"/> lần rồi trả lý do — KHÔNG đoán là "sổ trống" (đẩy lại hết, rồi ghi đè sổ thật).</summary>
    private async Task<string?> EnsureLedgerAsync(CancellationToken ct)
    {
        if (_ledger.IsLoaded || _ledger.TryLoad()) return null;
        for (var attempt = 1; attempt <= LedgerLoadRetries; attempt++)
        {
            await _ledgerDelay(attempt, ct).ConfigureAwait(false);
            if (_ledger.TryLoad()) return null;
        }
        return $"Không đọc được sổ đẩy media ({_ledger.LoadError ?? "lỗi đọc file"}) — file đang bị chương trình khác khoá? Sổ giữ nguyên, không ghi đè; đóng chương trình đó rồi bấm đẩy lại.";
    }

    /// <summary>Số SP chưa đẩy + dung lượng ước tính theo <paramref name="options"/>. Quét ổ — chạy trên thread pool (không chặn luồng UI). Không ném: lỗi quét (thư mục
    /// không đọc được, sổ bị khoá) nằm ở <see cref="MediaPushPreview.Error"/> (số liệu còn lại là của phần quét được).</summary>
    public async Task<MediaPushPreview> PreviewAsync(MediaPushOptions? options = null, CancellationToken ct = default)
    {
        var o = options ?? new MediaPushOptions();
        if (await EnsureLedgerAsync(ct).ConfigureAwait(false) is { } ledgerError) return new MediaPushPreview(0, 0, 0, 0, 0, ledgerError);
        return await Task.Run(() =>
        {
            var scan = Scan(_settings(), o, ct);
            var items = scan.Items;
            var imgItems = items.Where(c => c.NeedImages).ToList();
            var imgBytes = imgItems.SelectMany(c => c.Images!.Entries).GroupBy(e => e.Id, StringComparer.Ordinal).Sum(g => g.First().Bytes);
            var vidItems = items.Where(c => c.NeedVideo).ToList();
            return new MediaPushPreview(items.Count, imgItems.Count, vidItems.Count, imgBytes, vidItems.Sum(c => c.Video!.Meta.Bytes),
                scan.Errors.Count > 0 ? string.Join(" ", scan.Errors) : null, scan.Busy);
        }, ct).ConfigureAwait(false);
    }

    // ── Một lượt đẩy ──────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<MediaPushResult> RunAsync(MediaPushOptions? options = null, CancellationToken ct = default)
    {
        var o = options ?? new MediaPushOptions();
        RunState st;
        CancellationTokenSource userCts;
        lock (_gate)
        {
            if (_state is not null)
                return new MediaPushResult(MediaPushOutcome.AlreadyRunning, _state.Snapshot(running: true), null, null, "Đang có lượt đẩy chạy — chờ xong hoặc bấm Dừng đẩy.");
            userCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _runCts = userCts;
            _state = st = new RunState(userCts.Token);
            _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            var result = await RunCoreAsync(o, st).ConfigureAwait(false);
            LastResult = result;
            return result;
        }
        finally
        {
            try { _ledger.Flush(); } catch { }
            TaskCompletionSource idle;
            lock (_gate)
            {
                _last = st.Snapshot(running: false);
                _state = null;
                _runCts = null;
                idle = _idle;
            }
            st.Dispose();
            userCts.Dispose();
            Raise();
            idle.TrySetResult();
        }
    }

    private async Task<MediaPushResult> RunCoreAsync(MediaPushOptions o, RunState st)
    {
        var userCt = st.UserCt;
        var port = _port();
        if (port is null)
        {
            st.Phase = "";
            return Finish(st, MediaPushOutcome.NotConnected, "Chưa nối Hub — vào Cài đặt → Kết nối Hub.");
        }
        try
        {
            if (await EnsureLedgerAsync(userCt).ConfigureAwait(false) is { } ledgerError)
            {
                st.Phase = "";
                return Finish(st, MediaPushOutcome.Failed, ledgerError);
            }
            var cfg = _settings();
            st.Phase = "quét ổ";
            Raise();
            var scan = await Task.Run(() => Scan(cfg, o, userCt), userCt).ConfigureAwait(false);
            st.Items = scan.Items;
            st.ItemsTotal = st.Items.Count;
            st.ItemsBusy = scan.Busy;
            st.FolderErrors = scan.Errors;
            _log?.Invoke($"Media → Hub: {(o.Mode == MediaPushMode.KiemLaiTatCa ? "kiểm lại cả SP đã đẩy" : "SP chưa đẩy")} — {st.Items.Count} SP "
                + $"(ảnh {st.Items.Count(c => c.NeedImages)}, video {st.Items.Count(c => c.NeedVideo)}).");
            if (scan.Busy > 0) _log?.Invoke($"Media → Hub: {scan.Busy} SP đang bận (Harvest đang ghi file của SP đó) — bỏ qua lượt này, lượt sau đẩy.");
            foreach (var e in scan.Errors) _log?.Invoke("Media → Hub: " + e);
            Raise();
            if (st.Items.Count > 0)
            {
                await PushImagesAsync(port, st).ConfigureAwait(false);
                await PushVideosAsync(port, st, cfg).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (userCt.IsCancellationRequested)
        {
            return Finish(st, MediaPushOutcome.Cancelled, null);
        }
        catch (OperationCanceledException) when (st.Fatal is not null)
        {
            // dừng hẳn do lỗi (token Hub / mất kết nối): rơi xuống Finish bên dưới
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Lỗi không lường trước: không ném ra (lượt tự đẩy chạy nền) — ghi tên kiểu, KHÔNG ghi Message (có thể chứa địa chỉ Hub).
            return Finish(st, MediaPushOutcome.Failed, $"Lỗi không lường trước khi đẩy media ({ex.GetType().Name}) — xem log, bấm đẩy lại.");
        }
        if (userCt.IsCancellationRequested) return Finish(st, MediaPushOutcome.Cancelled, null);
        if (st.Fatal is { } fatal) return Finish(st, fatal, st.FatalMessage);
        // Thư mục ảnh / video lỗi: phần kia đã đẩy xong, nhưng kết cục vẫn báo lỗi rõ thư mục nào (không giả vờ "Completed").
        return st.FolderErrors.Count > 0 ? Finish(st, MediaPushOutcome.Failed, string.Join(" ", st.FolderErrors)) : Finish(st, MediaPushOutcome.Completed, null);
    }

    private MediaPushResult Finish(RunState st, MediaPushOutcome outcome, string? message)
    {
        st.Phase = outcome == MediaPushOutcome.Completed ? "xong" : "";
        try { _ledger.Flush(); } catch { }
        var result = new MediaPushResult(outcome, st.Snapshot(running: false), st.ImagesStopped, st.VideosStopped, message);
        if (outcome != MediaPushOutcome.AlreadyRunning && outcome != MediaPushOutcome.NotConnected)
        {
            if (st.RejectCodes.Count > 0)
                _log?.Invoke("Media → Hub: Hub từ chối ảnh vĩnh viễn: " + string.Join(", ", st.RejectCodes.OrderBy(k => k.Key).Select(k => $"{k.Key} ×{k.Value}")) + " (không thử lại).");
            if (st.Mismatch > 0) _log?.Invoke($"Media → Hub: {st.Mismatch} ảnh / video trên ổ lệch với manifest (đang ghi dở hoặc bị sửa) — để lượt sau.");
            if (st.OldVideoFilesDeleted > 0) _log?.Invoke($"Media → Hub: đã xoá {st.OldVideoFilesDeleted} file video cũ (cặp cũ của SP cào lại).");
            if (st.OrphanFilesDeleted > 0) _log?.Invoke($"Media → Hub: đã xoá {st.OrphanFilesDeleted} file video mồ côi (meta không mp4, cũ hơn {OrphanMinAge.TotalHours:0} giờ).");
            _log?.Invoke("Media → Hub: " + result.Summary());
        }
        return result;
    }

    // ── Quét ổ ────────────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record ImageRef(string Id, string Path, string Md5, long Bytes);

    private sealed class ImageSet(string signature, List<ImageRef> entries)
    {
        public string Signature { get; } = signature;
        public List<ImageRef> Entries { get; } = entries;
    }

    private sealed class VideoSet(string signature, VideoMeta meta)
    {
        /// <summary>md5 mp4 + ":" + 12 hex SHA-256 của meta — đổi một trong hai (kể cả <c>shopeeVideoId</c> đổi mà bytes giữ nguyên) là đẩy lại.</summary>
        public string Signature { get; } = signature;
        public VideoMeta Meta { get; } = meta;
    }

    private sealed class Candidate(long itemId, DateTimeOffset savedAt, ImageSet? images, VideoSet? video, bool needImages, bool needVideo)
    {
        public long ItemId { get; } = itemId;
        public DateTimeOffset SavedAt { get; } = savedAt;
        public ImageSet? Images { get; } = images;
        public VideoSet? Video { get; } = video;
        public bool NeedImages { get; } = needImages;
        public bool NeedVideo { get; } = needVideo;
        /// <summary>Số mã ảnh còn chưa xử lý xong (ảnh của SP xong khi về 0).</summary>
        public int PendingIds;
        /// <summary>Số phần (ảnh / video) còn phải xong; về 0 = SP xong.</summary>
        public int RemainingParts = (needImages ? 1 : 0) + (needVideo ? 1 : 0);
        public volatile string? Error;
    }

    /// <summary>Kết quả quét: SP cần đẩy (mới cào nhất trước), số SP bỏ qua vì Harvest đang ghi file của nó, và lỗi từng thư mục (thư mục lỗi chỉ mất phần của nó).</summary>
    private sealed class ScanResult(List<Candidate> items, int busy, List<string> errors)
    {
        public List<Candidate> Items { get; } = items;
        public int Busy { get; } = busy;
        public List<string> Errors { get; } = errors;
    }

    private ScanResult Scan(LocalMediaSettings cfg, MediaPushOptions o, CancellationToken ct)
    {
        var errors = new List<string>();
        var ids = new HashSet<long>();
        var listAll = o.ItemIds is null;
        var imagesOk = CheckFolder(cfg.ImagesDir, "ảnh", _ledger.ImageCount, errors, listAll ? ids : null, dirs: true);
        var videosOk = CheckFolder(cfg.VideosDir, "video", _ledger.VideoCount, errors, listAll ? ids : null, dirs: false);
        if (!listAll) ids = [.. o.ItemIds!];
        var busyNow = _busy?.Invoke() ?? MediaBusyItems.None;
        var list = new List<Candidate>();
        var busyItems = 0;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            if (id <= 0) continue;
            var savedAt = DateTimeOffset.MinValue;
            var busy = false;
            ImageSet? images = null;
            if (imagesOk)
            {
                try
                {
                    var dir = cfg.ImageDirOf(id);
                    // Manifest đọc MỘT mạch vào bộ nhớ (FileShare.ReadWrite | Delete, đóng ngay): Harvest vẫn File.Delete được lúc ta đang đọc; File.Move(overwrite) của Harvest chỉ bị cản trong lúc đọc và tự thử lại. Bị khoá = Harvest đang ghi → SP bận.
                    var manifestBytes = ReadSmallFileOrNull(Path.Combine(dir, ImageManifest.FileName), out var locked);
                    if (locked) busy = true;
                    else if (manifestBytes is not null && ParseManifest(manifestBytes, id) is { } m && m.IsComplete(dir))
                    {
                        var entries = m.Images.Where(e => !string.IsNullOrWhiteSpace(e.ShopeeHash) && !string.IsNullOrEmpty(e.File))
                            .Select(e => new ImageRef(e.ShopeeHash, Path.Combine(dir, e.File), e.Md5 ?? "", e.Bytes)).ToList();
                        var unique = entries.GroupBy(e => e.Id, StringComparer.Ordinal).Select(g => g.First()).ToList();
                        if (unique.Count > 0)
                        {
                            images = new ImageSet(ImageSignature(entries), unique);
                            savedAt = Max(savedAt, ParseTime(m.SavedAt));
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add(ScanFailure(cfg.ImagesDir, "ảnh", ex));   // phần ẢNH dừng; video vẫn quét tiếp
                    imagesOk = false;
                    images = null;
                }
            }

            VideoSet? video = null;
            if (videosOk)
            {
                try
                {
                    // Đọc json MỘT lần: chữ ký (SHA meta) và meta parse từ CÙNG các byte đó.
                    var jsonBytes = ReadSmallFileOrNull(cfg.VideoMetaOf(id), out var locked);
                    if (locked) busy = true;
                    else if (jsonBytes is not null
                        && ParseMeta(jsonBytes, id) is { } meta && meta.WithinShopeeLimits && meta.Bytes is > 0 and <= ShopeeVideoLimits.MaxBytes
                        && new FileInfo(cfg.VideoFileOf(id)) is { Exists: true } mp4 && mp4.Length == meta.Bytes)
                    {
                        video = new VideoSet(VideoSignature(meta, jsonBytes), meta);
                        savedAt = Max(savedAt, ParseTime(meta.SavedAt));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add(ScanFailure(cfg.VideosDir, "video", ex));   // phần VIDEO dừng; ảnh vẫn quét tiếp
                    videosOk = false;
                    video = null;
                }
            }

            var all = o.Mode == MediaPushMode.KiemLaiTatCa;
            var needImages = images is not null && (all || !_ledger.HasImages(id, images.Signature));
            var needVideo = video is not null && (all || !_ledger.HasVideo(id, video.Signature));
            // Hàng đợi media của Harvest còn việc ảnh / video của SP này: file đang hoặc sắp bị ghi đè → bỏ qua phần đó lượt này.
            if (needImages && busyNow.Images.Contains(id)) { needImages = false; busy = true; }
            if (needVideo && busyNow.Videos.Contains(id)) { needVideo = false; busy = true; }
            if (busy) busyItems++;
            if (needImages || needVideo) list.Add(new Candidate(id, savedAt, images, video, needImages, needVideo));
        }
        // SP mới cào nhất trước.
        list.Sort((a, b) => b.SavedAt != a.SavedAt ? b.SavedAt.CompareTo(a.SavedAt) : b.ItemId.CompareTo(a.ItemId));
        return new ScanResult(list, busyItems, errors);
    }

    private static string ScanFailure(string folder, string label, Exception ex) =>
        $"Không đọc được thư mục {label} \"{folder}\" ({ex.GetType().Name}) — ổ chưa gắn hoặc hết quyền? Không đẩy phần {label} lượt này, sửa rồi bấm đẩy lại.";

    /// <summary>Kiểm một thư mục (và liệt kê itemId trong đó khi <paramref name="ids"/> khác null). true = quét được. Thư mục không tồn tại: sổ đẩy đã có dữ liệu CỦA PHẦN NÀY
    /// (<paramref name="ledgerCount"/> = số SP có chữ ký ảnh / video) = từng có ở đây mà nay biến mất (ổ D chưa gắn…) → lỗi; sổ chưa có gì của phần này = chưa cào gì → "chưa có gì"
    /// (không phải lỗi). Tồn tại mà không liệt kê được → lỗi. Lỗi chỉ ghi vào <paramref name="errors"/>: phần kia vẫn đẩy.</summary>
    private static bool CheckFolder(string folder, string label, int ledgerCount, List<string> errors, HashSet<long>? ids, bool dirs)
    {
        if (!Directory.Exists(folder))
        {
            if (ledgerCount > 0)
                errors.Add($"Thư mục {label} \"{folder}\" không tồn tại hoặc không đọc được trong khi sổ đẩy đã có {ledgerCount} SP {label} — ổ chưa gắn hoặc đã đổi đường dẫn? "
                    + $"Không đẩy phần {label} lượt này (tránh coi là hết dữ liệu); gắn lại ổ / sửa đường dẫn rồi bấm đẩy lại.");
            return false;
        }
        try
        {
            if (ids is null)
            {
                using var e = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
                e.MoveNext();
            }
            else if (dirs)
            {
                foreach (var d in Directory.EnumerateDirectories(folder))
                    if (long.TryParse(Path.GetFileName(d), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) ids.Add(id);
            }
            else
            {
                foreach (var f in Directory.EnumerateFiles(folder, "*.json"))
                    if (long.TryParse(Path.GetFileNameWithoutExtension(f), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) ids.Add(id);   // "123.none.json" → "123.none": không phải số
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add(ScanFailure(folder, label, ex));
            return false;
        }
    }

    /// <summary>Đọc cả file nhỏ (≤ 1 MB) vào bộ nhớ rồi ĐÓNG ngay, mở với <c>FileShare.ReadWrite | Delete</c>: trong lúc ta giữ tay cầm Harvest vẫn ghi / <c>File.Delete</c> được file (không có bit Delete thì Windows
    /// từ chối xoá); <c>File.Move(overwrite)</c> đè lên file đang mở thì Windows từ chối dù có bit Delete — nhưng chỉ cho tới khi ta đóng (một lần đọc ngắn) và Harvest tự thử lại (<c>LocalMediaIo.MoveOver</c>). Không có file → null.
    /// File đang bị khoá không cho đọc (sharing / lock violation — Harvest đang ghi) → null + <paramref name="locked"/>; lỗi IO khác (ổ hỏng, hết quyền) ném tiếp.</summary>
    private byte[]? ReadSmallFileOrNull(string path, out bool locked)
    {
        locked = false;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            WhileFileOpenForTest?.Invoke(path);
            if (fs.Length > 1024 * 1024) return null;
            var bytes = new byte[fs.Length];
            fs.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (IOException ex) when (IsLockViolation(ex)) { locked = true; return null; }
    }

    /// <summary>ERROR_SHARING_VIOLATION (32) / ERROR_LOCK_VIOLATION (33): file đang được chương trình khác giữ.</summary>
    private static bool IsLockViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    private static ImageManifest? ParseManifest(byte[] bytes, long itemId)
    {
        try
        {
            var m = JsonSerializer.Deserialize<ImageManifest>(LocalMediaIo.WithoutBom(bytes), LocalMediaIo.JsonOptions);
            return m is { Version: ImageManifest.CurrentVersion } && m.ItemId == itemId && m.Images is not null && m.Skipped is not null ? m : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Chữ ký ảnh của SP: md5 của danh sách (mã:md5) đã sắp — không phụ thuộc thứ tự ảnh, đổi mã hoặc nội dung một ảnh là đổi chữ ký.</summary>
    private static string ImageSignature(IEnumerable<ImageRef> entries) =>
        LocalMediaIo.Md5Hex(Encoding.UTF8.GetBytes(string.Join("|", entries.Select(e => e.Id + ":" + e.Md5.Trim().ToLowerInvariant()).OrderBy(s => s, StringComparer.Ordinal))));

    private static string VideoSignature(VideoMeta meta, byte[] jsonBytes) =>
        meta.Md5.Trim().ToLowerInvariant() + ":" + HubVideoFiles.MetaSha12(jsonBytes);

    private static DateTimeOffset ParseTime(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : DateTimeOffset.MinValue;

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;

    // ── Ảnh ───────────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task PushImagesAsync(IMediaHubPort port, RunState st)
    {
        var imgItems = st.Items.Where(c => c.NeedImages).ToList();
        if (imgItems.Count == 0) return;
        var userCt = st.UserCt;
        st.Phase = "ảnh";

        // mã → các SP dùng nó (theo thứ tự SP mới nhất trước); SP → số mã còn phải xong.
        var sources = new Dictionary<string, List<(Candidate C, ImageRef E)>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var c in imgItems)
        {
            foreach (var e in c.Images!.Entries)
            {
                if (!SourceImageLimits.IsValidId(e.Id))
                {
                    st.NoteReject("mã sai luật");
                    Interlocked.Increment(ref st.ImagesRejected);
                    continue;
                }
                if (!sources.TryGetValue(e.Id, out var list)) { sources[e.Id] = list = []; order.Add(e.Id); }
                list.Add((c, e));
                c.PendingIds++;
            }
            if (c.PendingIds == 0) CompleteImages(st, c);   // mọi mã đều sai luật: không còn gì để đẩy
        }
        Raise();

        // Ảnh lỗi tạm ở lượt trước xếp SAU ảnh khác (OrderBy ổn định): vài ảnh hỏng không che ảnh tốt.
        lock (_flakyImages) order = [.. order.OrderBy(id => _flakyImages.Contains(id) ? 1 : 0)];

        try
        {
            foreach (var batch in order.Chunk(MissingBatch))
            {
                userCt.ThrowIfCancellationRequested();
                if (st.ImagesStopRequested || st.Fatal is not null) break;

                var asked = await WithRetryAsync(async () =>
                    new Attempt<IReadOnlyList<string>>(Verdict.Ok, await port.MissingImagesAsync(batch, st.StopImages.Token).ConfigureAwait(false), null), st.StopImages.Token, userCt)
                    .ConfigureAwait(false);
                if (asked.Verdict != Verdict.Ok)
                {
                    if (st.Fatal is null && !st.ImagesStopRequested) await StopOnVerdictAsync(port, st, asked, forImages: true).ConfigureAwait(false);
                    break;
                }
                var missing = new HashSet<string>(asked.Value ?? [], StringComparer.Ordinal);
                var toPush = new List<string>();
                foreach (var id in batch)
                {
                    if (missing.Contains(id)) toPush.Add(id);
                    else
                    {
                        Interlocked.Increment(ref st.ImagesOnHub);
                        ResolveId(st, sources[id]);
                    }
                }
                Raise();

                try
                {
                    await Parallel.ForEachAsync(toPush,
                        new ParallelOptions { MaxDegreeOfParallelism = _imageParallelism, CancellationToken = st.StopImages.Token },
                        async (id, tk) =>
                        {
                            if (st.ImagesStopRequested || st.Fatal is not null) return;
                            await PushOneImageAsync(port, st, id, sources[id], tk).ConfigureAwait(false);
                        }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!userCt.IsCancellationRequested) { /* dừng ảnh / dừng hẳn do lỗi — không phải người dùng huỷ */ }
                _ledger.FlushIfDue();
            }
        }
        catch (OperationCanceledException) when (!userCt.IsCancellationRequested) { /* dừng ảnh / dừng hẳn do lỗi — không phải người dùng huỷ */ }
    }

    private async Task PushOneImageAsync(IMediaHubPort port, RunState st, string id, List<(Candidate C, ImageRef E)> srcs, CancellationToken stopCt)
    {
        var userCt = st.UserCt;
        foreach (var (c, e) in srcs)
        {
            byte[] bytes;
            try { bytes = await ReadFileAsync(e.Path, stopCt).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                c.Error ??= "không đọc được ảnh trên ổ";
                st.NoteError($"không đọc được một ảnh trên ổ (SP {c.ItemId}) — để lượt sau.");
                Interlocked.Increment(ref st.Mismatch);
                continue;
            }
            // Manifest nói gì thì bytes phải đúng như vậy: ảnh bị thay / cắt giữa chừng thì KHÔNG đẩy, SP không ghi sổ.
            if (bytes.Length != e.Bytes || !Md5Equals(bytes, e.Md5))
            {
                c.Error ??= "ảnh trên ổ lệch manifest";
                st.NoteError($"ảnh của SP {c.ItemId} lệch manifest (cỡ / md5) — không đẩy, để lượt sau.");
                Interlocked.Increment(ref st.Mismatch);
                continue;
            }
            if (bytes.Length > SourceImageLimits.MaxBytes)
            {
                st.NoteReject("413 (quá cỡ, không gửi)");
                Interlocked.Increment(ref st.ImagesRejected);
                ResolveId(st, srcs);
                return;
            }

            var a = await WithRetryAsync(async () =>
            {
                var (status, body, code) = await port.PutImageAsync(id, bytes, stopCt).ConfigureAwait(false);
                return ClassifyPut(status, body, code);
            }, stopCt, userCt).ConfigureAwait(false);

            switch (a.Verdict)
            {
                case Verdict.Ok:
                    Interlocked.Exchange(ref st.ConsecutiveNetworkFailures, 0);   // CHỈ ảnh đẩy thành công mới đưa bộ đếm về 0
                    ForgetFlaky(id);
                    if (a.Value is { Existed: true }) Interlocked.Increment(ref st.ImagesOnHub);
                    else Interlocked.Increment(ref st.ImagesPushed);
                    Interlocked.Add(ref st.BytesSent, bytes.Length);
                    ResolveId(st, srcs);
                    break;
                case Verdict.Reject:
                    // Từ chối vĩnh viễn KHÔNG phải tin tốt về mạng: không đụng bộ đếm liên tiếp.
                    Interlocked.Increment(ref st.ImagesRejected);
                    st.NoteReject(a.Detail ?? "từ chối");
                    ResolveId(st, srcs);
                    break;
                case Verdict.Transient:
                    st.NoteError("mạng chậm / Hub lỗi tạm: " + (a.Detail ?? "không rõ"));
                    MarkFlaky(id);
                    if (Interlocked.Increment(ref st.ConsecutiveNetworkFailures) >= MaxConsecutiveNetworkFailures)
                        await OnRepeatedImageFailureAsync(port, st, a).ConfigureAwait(false);
                    break;
                default:
                    await StopOnVerdictAsync(port, st, a, forImages: true).ConfigureAwait(false);
                    break;
            }
            Raise();
            _ledger.FlushIfDue();
            return;
        }
    }

    private void MarkFlaky(string id)
    {
        lock (_flakyImages)
        {
            if (_flakyImages.Count >= FlakyImagesMax) _flakyImages.Clear();
            _flakyImages.Add(id);
        }
    }

    private void ForgetFlaky(string id)
    {
        lock (_flakyImages) _flakyImages.Remove(id);
    }

    /// <summary>Ảnh lỗi tạm ở <see cref="MaxConsecutiveNetworkFailures"/> mục LIÊN TIẾP. Không nối được / hết giờ → mất kết nối (dừng hẳn). Hub còn TRẢ LỜI HTTP (5xx, 429, 4xx lạ) → hỏi lại dung lượng
    /// ngay: hỏng nốt → mất kết nối; còn trả lời → chỉ dừng riêng phần ẢNH của lượt (vẫn làm video, kết cục không phải mất kết nối) và đưa bộ đếm về 0 cho phần video.</summary>
    private async Task OnRepeatedImageFailureAsync(IMediaHubPort port, RunState st, Attempt<SourceImagePutResponse> last)
    {
        if (st.Fatal is not null || st.ImagesStopRequested) return;
        const string lost = "Mất kết nối Hub (lỗi mạng ở 3 ảnh liên tiếp) — bấm Đẩy media lên Hub để đẩy tiếp.";
        if (!last.Answered)
        {
            st.SetFatal(MediaPushOutcome.ConnectionLost, lost);
            return;
        }
        try { await port.StatsAsync(st.StopAll.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (st.StopAll.IsCancellationRequested) { return; }   // người dùng huỷ / dừng hẳn do lỗi khác: người gọi xử lý
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            st.SetFatal(MediaPushOutcome.AuthRejected, AuthMessage);
            return;
        }
        catch
        {
            st.SetFatal(MediaPushOutcome.ConnectionLost, $"Mất kết nối Hub (lỗi {last.Detail ?? "tạm"} ở 3 ảnh liên tiếp, hỏi lại dung lượng cũng hỏng) — bấm Đẩy media lên Hub để đẩy tiếp.");
            return;
        }
        Interlocked.Exchange(ref st.ConsecutiveNetworkFailures, 0);
        StopImages(st, $"Hub liên tục từ chối một số ảnh ({last.Detail ?? "lỗi tạm"}) — dừng đẩy ảnh lượt này (video vẫn đẩy); ảnh lỗi để lượt sau, xếp sau ảnh khác.");
    }

    /// <summary>Mọi SP dùng mã này bớt một mã chờ; SP về 0 mã (và không lỗi) thì ghi sổ ảnh.</summary>
    private void ResolveId(RunState st, List<(Candidate C, ImageRef E)> srcs)
    {
        foreach (var (c, _) in srcs)
            if (Interlocked.Decrement(ref c.PendingIds) == 0) CompleteImages(st, c);
    }

    private void CompleteImages(RunState st, Candidate c)
    {
        if (c.Error is not null) return;
        _ledger.MarkImages(c.ItemId, c.Images!.Signature);
        FinishPart(st, c);
    }

    private static void FinishPart(RunState st, Candidate c)
    {
        if (Interlocked.Decrement(ref c.RemainingParts) == 0) Interlocked.Increment(ref st.ItemsDone);
    }

    // ── Video ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    private enum HubState { Absent, Same, Different }

    private async Task PushVideosAsync(IMediaHubPort port, RunState st, LocalMediaSettings cfg)
    {
        var vids = st.Items.Where(c => c.NeedVideo).ToList();
        if (vids.Count == 0 || st.Fatal is not null) return;
        var userCt = st.UserCt;
        var ct = st.StopAll.Token;
        st.Phase = "video";
        Raise();

        // Manifest Hub MỘT lần đầu lượt: biết video nào đã có.
        var man = await WithRetryAsync(async () =>
            new Attempt<IReadOnlyList<FileManifestEntry>>(Verdict.Ok, await port.ManifestAsync(ct).ConfigureAwait(false), null), ct, userCt).ConfigureAwait(false);
        if (man.Verdict != Verdict.Ok)
        {
            if (st.Fatal is null) await StopOnVerdictAsync(port, st, man, forImages: false).ConfigureAwait(false);
            return;
        }
        var onHub = new Dictionary<string, FileManifestEntry>(StringComparer.Ordinal);
        foreach (var f in man.Value ?? []) onHub[f.Name] = f;

        var diskChecked = false;
        var uploadsSinceCheck = 0;
        foreach (var c in vids)
        {
            userCt.ThrowIfCancellationRequested();
            if (st.Fatal is not null) return;
            Raise();

            // Đọc LẠI trạng thái hiện tại (Harvest có thể vừa cào lại): json rồi mp4, kiểm cỡ + md5 trước khi gửi.
            byte[] jsonBytes, mp4;
            VideoMeta? meta;
            try
            {
                jsonBytes = await ReadFileAsync(cfg.VideoMetaOf(c.ItemId), ct).ConfigureAwait(false);
                meta = ParseMeta(jsonBytes, c.ItemId);
                mp4 = await ReadFileAsync(cfg.VideoFileOf(c.ItemId), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                FailVideo(st, c, "video đang ghi dở / không đọc được");
                continue;
            }
            if (meta is null || !meta.WithinShopeeLimits || mp4.Length != meta.Bytes || mp4.Length > ShopeeVideoLimits.MaxBytes || !Md5Equals(mp4, meta.Md5))
            {
                FailVideo(st, c, "video trên ổ lệch json (đang ghi dở hoặc cào lại)");
                Interlocked.Increment(ref st.Mismatch);
                continue;
            }
            var signature = VideoSignature(meta, jsonBytes);
            // Tên GỒM MÃ NỘI DUNG (md5 mp4 + SHA meta): bất biến, không bao giờ PUT đè một tên đã có.
            var mp4Name = HubVideoFiles.Mp4Name(c.ItemId, meta.Md5);
            var metaName = HubVideoFiles.MetaName(c.ItemId, meta.Md5, jsonBytes);

            var mp4State = StateOnHub(onHub.GetValueOrDefault(mp4Name), mp4);
            var metaState = StateOnHub(onHub.GetValueOrDefault(metaName), jsonBytes);
            if (mp4State == HubState.Different || metaState == HubState.Different)
            {
                // Tên trùng mà nội dung khác (hỏng giữa đường / bị sửa): KHÔNG ghi đè — Cloudflare có thể đã lưu đệm bản cũ.
                FailVideo(st, c, "Hub đã có file trùng tên nhưng nội dung khác — không ghi đè, báo người quản trị Hub");
                continue;
            }

            // Hai máy cùng đẩy: Hub đã có cặp HỢP LỆ khác cùng itemId → so SavedAt (giờ TẢI XONG, không phải giờ cào). Hub mới hơn hoặc bằng VÀ cùng video thì KHÔNG đẩy, KHÔNG xoá (ghi sổ để không lặp);
            // Hub mới hơn hoặc bằng nhưng KHÁC video (ShopeeVideoId khác) thì có thể chỉ là video CŨ tải xong muộn: vẫn đẩy bản mình và KHÔNG xoá bản kia — máy xuất chọn theo mã video hiện hành.
            // Hub cũ hơn thì đẩy rồi xoá bản cũ.
            var olderPairs = new List<OtherPair>();
            var others = OtherValidPairs(onHub, c.ItemId, mp4Name, metaName);
            // Meta mồ côi (không mp4, không thuộc cặp hợp lệ nào, đủ cũ) của SP này: dọn trước (mp4 mồ côi không bao giờ bị xoá), độc lập với việc đẩy bản mình.
            await DeleteOrphansAsync(port, st, onHub, c.ItemId, mp4Name, metaName, others).ConfigureAwait(false);
            if (others.Count > 0)
            {
                var judged = await ReadOtherPairsAsync(port, st, c, others).ConfigureAwait(false);
                if (judged is null) { if (st.Fatal is not null) return; continue; }   // không đọc được meta Hub: không đẩy, không xoá, không ghi sổ
                var ours = HubVideoFiles.ParseSavedAt(meta.SavedAt) ?? DateTimeOffset.MinValue;
                if (judged.Any(j => j.SavedAt >= ours && HubCoversOurs(meta, j.VideoId)))
                {
                    Interlocked.Increment(ref st.VideosHubNewer);
                    _ledger.MarkVideo(c.ItemId, signature);
                    FinishPart(st, c);
                    _ledger.FlushIfDue();
                    continue;
                }
                // Chỉ xoá bản CŨ HƠN bản mình VÀ CHẮC CHẮN cùng video (hai bên đều có mã và bằng nhau). SavedAt là giờ tải xong, không phải giờ cào: bản cũ hơn mà KHÁC video — hoặc thiếu mã nên không chứng minh được
                // là cùng — có thể là video ĐÚNG của máy kia: để nguyên, máy xuất chọn theo mã video hiện hành, cặp thừa hết hạn 30 ngày của Hub. Bản mới hơn / bằng mà khác video cũng để nguyên.
                olderPairs = [.. judged.Where(j => j.SavedAt < ours && SameVideoForSure(meta, j.VideoId)).Select(j => j.Pair)];
            }

            if (mp4State == HubState.Same && metaState == HubState.Same)
            {
                Interlocked.Increment(ref st.VideosOnHub);
                await DeleteOldPairAsync(port, st, olderPairs, mp4Name, metaName, onHub).ConfigureAwait(false);
                _ledger.MarkVideo(c.ItemId, signature);
                FinishPart(st, c);
                _ledger.FlushIfDue();
                continue;
            }

            // Hub không tự chặn đầy đĩa cho /files: tự kiểm trước khi đẩy và cứ mỗi 20 video.
            if (!diskChecked || uploadsSinceCheck >= VideoDiskCheckEvery)
            {
                var stop = await CheckHubDiskForVideoAsync(port, st).ConfigureAwait(false);
                if (st.Fatal is not null) return;
                if (stop is not null) { st.VideosStopped = stop; _log?.Invoke("Media → Hub: " + stop); return; }
                diskChecked = true;
                uploadsSinceCheck = 0;
            }

            // mp4 rồi mới meta: có meta = đủ cặp; mp4 lỗi thì KHÔNG đẩy meta. Tên đã có (Same) thì bỏ qua, không PUT lại.
            if (mp4State == HubState.Absent)
            {
                var up = await UploadAsync(port, mp4Name, mp4, ct, userCt).ConfigureAwait(false);
                if (!await AfterVideoUploadAsync(port, st, c, up, mp4.Length).ConfigureAwait(false)) { if (st.Fatal is not null) return; continue; }
                onHub[mp4Name] = new FileManifestEntry { Name = mp4Name, Size = mp4.Length, Hash = Convert.ToHexString(SHA256.HashData(mp4)), Mtime = DateTimeOffset.UtcNow };
                uploadsSinceCheck++;
            }
            if (metaState == HubState.Absent)
            {
                var up = await UploadAsync(port, metaName, jsonBytes, ct, userCt).ConfigureAwait(false);
                if (!await AfterVideoUploadAsync(port, st, c, up, jsonBytes.Length).ConfigureAwait(false)) { if (st.Fatal is not null) return; continue; }
                onHub[metaName] = new FileManifestEntry { Name = metaName, Size = jsonBytes.Length, Hash = Convert.ToHexString(SHA256.HashData(jsonBytes)), Mtime = DateTimeOffset.UtcNow };
                // mp4 là "Same" theo ảnh chụp manifest đầu lượt và lượt này KHÔNG PUT nó (lần đẩy trước chết giữa mp4 và meta): trong lúc ta đẩy meta, mp4 có thể đã mất (máy khác xoá cặp cũ dùng chung, Hub hết hạn). Trước khi ghi sổ
                // phải xác nhận mp4 còn trên Hub (và chưa gần hạn 30 ngày); mất / cũ thì PUT lại cùng bytes (tên theo nội dung nên đè an toàn).
                if (mp4State == HubState.Same && !await EnsureMp4OnHubAsync(port, st, c, mp4Name, mp4, onHub, ct, userCt).ConfigureAwait(false)) { if (st.Fatal is not null) return; continue; }
            }
            Interlocked.Increment(ref st.VideosPushed);
            // Cặp mới đã đủ → xoá cặp cũ HỢP LỆ (đã so SavedAt: cũ hơn bản này) cùng itemId. Hỏng thì thôi. Meta rác / mp4 mồ côi không đụng tới.
            await DeleteOldPairAsync(port, st, olderPairs, mp4Name, metaName, onHub).ConfigureAwait(false);
            _ledger.MarkVideo(c.ItemId, signature);
            FinishPart(st, c);
            _ledger.FlushIfDue();
        }
    }

    /// <summary>Xác nhận mp4 của cặp hiện hành (<paramref name="mp4Name"/>, lượt này không PUT) còn trên Hub bằng một manifest MỚI: còn và chưa tới <see cref="Mp4RefreshAge"/> → true; mất hoặc đã cũ → PUT lại cùng bytes
    /// (làm mới <c>Mtime</c>). Không xác nhận được (manifest lỗi, Hub có file trùng tên khác nội dung, PUT hỏng) → false: SP lỗi ở lượt này, KHÔNG ghi sổ. <c>st.Fatal</c> khác null = dừng hẳn.</summary>
    private async Task<bool> EnsureMp4OnHubAsync(IMediaHubPort port, RunState st, Candidate c, string mp4Name, byte[] mp4, Dictionary<string, FileManifestEntry> onHub, CancellationToken ct, CancellationToken userCt)
    {
        var man = await WithRetryAsync(async () =>
            new Attempt<IReadOnlyList<FileManifestEntry>>(Verdict.Ok, await port.ManifestAsync(ct).ConfigureAwait(false), null), ct, userCt).ConfigureAwait(false);
        if (man.Verdict != Verdict.Ok)
        {
            if (man.Verdict == Verdict.Auth) await StopOnVerdictAsync(port, st, man, forImages: false).ConfigureAwait(false);
            FailVideo(st, c, "không xác nhận được mp4 còn trên Hub (" + (man.Detail ?? "lỗi") + ") — để lượt sau");
            return false;
        }
        var entry = man.Value?.FirstOrDefault(e => e.Name == mp4Name);
        var state = StateOnHub(entry, mp4);
        if (state == HubState.Different)
        {
            FailVideo(st, c, "Hub đã có file trùng tên nhưng nội dung khác — không ghi đè, báo người quản trị Hub");
            return false;
        }
        var stale = entry is not null && entry.Mtime.Year > 2000 && _now() - entry.Mtime >= Mp4RefreshAge;
        if (state == HubState.Same && !stale) return true;
        var up = await UploadAsync(port, mp4Name, mp4, ct, userCt).ConfigureAwait(false);
        if (!await AfterVideoUploadAsync(port, st, c, up, mp4.Length).ConfigureAwait(false)) return false;
        onHub[mp4Name] = new FileManifestEntry { Name = mp4Name, Size = mp4.Length, Hash = Convert.ToHexString(SHA256.HashData(mp4)), Mtime = DateTimeOffset.UtcNow };
        return true;
    }

    /// <summary>Một cặp video HỢP LỆ khác của cùng itemId đang nằm trên Hub: meta (tên đúng dạng) + mp4 cùng md5 cũng có mặt trong manifest.</summary>
    private sealed record OtherPair(string MetaName, string Mp4Name, FileManifestEntry MetaEntry, HarvestVideoName Parsed);

    /// <summary>Các cặp hợp lệ KHÁC cặp hiện hành (<paramref name="keepMeta"/>) của itemId, mới nhất (Mtime) trước. Meta không có mp4 cùng md5 (mồ côi) không tính.</summary>
    private static List<OtherPair> OtherValidPairs(Dictionary<string, FileManifestEntry> onHub, long itemId, string keepMp4, string keepMeta)
    {
        var res = new List<OtherPair>();
        foreach (var (name, entry) in onHub)
        {
            if (name == keepMeta || !HubVideoFiles.TryParse(name, out var parsed) || !parsed.IsMeta || parsed.ItemId != itemId) continue;
            var mp4 = HubVideoFiles.Mp4Name(itemId, parsed.Md5);
            if (!onHub.ContainsKey(mp4)) continue;
            res.Add(new OtherPair(name, mp4, entry, parsed));
        }
        return [.. res.OrderByDescending(x => x.MetaEntry.Mtime).ThenBy(x => x.MetaName, StringComparer.Ordinal)];
    }

    /// <summary>CHẮC cùng video: hai bên đều có mã video và hai mã trùng (<see cref="LocalMediaIds.SameVideoId"/> = true). Thiếu mã một bên hoặc hai bên thì KHÔNG chứng minh được → false.
    /// Điều kiện duy nhất để XOÁ cặp của máy khác.</summary>
    private static bool SameVideoForSure(VideoMeta ours, string? hubVideoId) => LocalMediaIds.SameVideoId(ours.ShopeeVideoId, hubVideoId) == true;

    /// <summary>Luật BỎ ĐẨY (khi bản Hub mới hơn hoặc bằng): cùng video → bỏ; khác video → không bỏ; không so được vì thiếu mã → bản MÌNH thiếu mã thì giữ luật SavedAt cũ (bỏ), nhưng bản Hub thiếu mã còn bản
    /// mình có mã thì KHÔNG bỏ — Hub có thể đang giữ một video khác, và đẩy bản mình có mã chỉ tốn một cặp, còn bỏ đẩy có thể làm máy xuất không bao giờ thấy video hiện hành.</summary>
    private static bool HubCoversOurs(VideoMeta ours, string? hubVideoId) => LocalMediaIds.SameVideoId(ours.ShopeeVideoId, hubVideoId) switch
    {
        true => true,
        false => false,
        _ => LocalMediaIds.VideoKey(ours.ShopeeVideoId) is null,
    };

    /// <summary>Tải + kiểm meta của các cặp khác để biết <c>SavedAt</c> + <c>ShopeeVideoId</c>. Trả danh sách cặp ĐỌC ĐƯỢC và hợp lệ (meta rác — sai dạng / sai itemId / sai tên / SavedAt hỏng — và meta vừa bị xoá bị bỏ
    /// ra ngoài: không so, không xoá). null = KHÔNG đọc được (mạng / Hub lỗi / token): SP này lỗi riêng ở lượt này; chỉ lỗi không-nối-được mới tính vào bộ đếm mất kết nối.</summary>
    private async Task<List<(OtherPair Pair, DateTimeOffset SavedAt, string? VideoId)>?> ReadOtherPairsAsync(IMediaHubPort port, RunState st, Candidate c, List<OtherPair> others)
    {
        var valid = new List<(OtherPair, DateTimeOffset, string?)>();
        foreach (var other in others.Take(MaxOtherPairsCompared))
        {
            st.UserCt.ThrowIfCancellationRequested();
            var got = await WithRetryAsync(async () =>
            {
                try { return new Attempt<byte[]?>(Verdict.Ok, await port.DownloadFileAsync(other.MetaName, HubVideoFiles.MetaMaxBytes, st.StopAll.Token).ConfigureAwait(false), null, true); }
                catch (InvalidDataException) { return new Attempt<byte[]?>(Verdict.Reject, null, "meta quá lớn", true); }
            }, st.StopAll.Token, st.UserCt).ConfigureAwait(false);
            switch (got.Verdict)
            {
                case Verdict.Ok:
                    if (got.Value is null) continue;   // vừa bị xoá
                    if (HubVideoFiles.ParseHubMeta(c.ItemId, other.Parsed, got.Value) is { } m && HubVideoFiles.ParseSavedAt(m.SavedAt) is { } at) valid.Add((other, at, m.ShopeeVideoId));
                    continue;
                case Verdict.Reject:
                    continue;   // meta rác (quá lớn)
                default:
                    if (got.Verdict == Verdict.Auth) await StopOnVerdictAsync(port, st, got, forImages: false).ConfigureAwait(false);
                    FailVideo(st, c, "không đọc được meta video đang có trên Hub để so bản (" + (got.Detail ?? "lỗi") + ") — không đẩy video này lượt này");
                    if (got.Verdict == Verdict.Transient && !got.Answered
                        && Interlocked.Increment(ref st.ConsecutiveNetworkFailures) >= MaxConsecutiveNetworkFailures)
                        st.SetFatal(MediaPushOutcome.ConnectionLost, "Mất kết nối Hub (lỗi mạng ở 3 video liên tiếp) — bấm Đẩy media lên Hub để đẩy tiếp.");
                    return null;
            }
        }
        return valid;
    }

    /// <summary>Xoá các file của các cặp cũ <paramref name="older"/> (đã so SavedAt: cũ hơn cặp hiện hành, CHẮC cùng video): meta trước, mp4 sau — người đọc không bao giờ thấy meta mồ côi mp4; không đụng tên của cặp
    /// hiện hành. Tên mp4 chứa md5 nội dung nên hai cặp (mã video đổi mà bytes giữ nguyên) có thể DÙNG CHUNG một mp4: chỉ xoá mp4 khi không còn meta nào NGOÀI danh sách xoá trỏ tới cùng md5 — xét trên manifest
    /// MỚI đọc sau khi xoá meta (ảnh chụp <paramref name="onHub"/> đầu lượt đã cũ: máy thứ ba có thể vừa đẩy một meta mới trỏ vào mp4 này; meta của cặp khác video được giữ theo M10, meta rác…). Không đọc được manifest
    /// mới thì chỉ xoá meta, mp4 để hạn 30 ngày của Hub dọn. Không coi lỗi là lỗi.</summary>
    private async Task DeleteOldPairAsync(IMediaHubPort port, RunState st, List<OtherPair> older, string keepMp4, string keepMeta, Dictionary<string, FileManifestEntry> onHub)
    {
        var metas = older.Select(p => p.MetaName).Where(n => n != keepMeta).Distinct(StringComparer.Ordinal).ToList();
        var deleting = new HashSet<string>(metas, StringComparer.Ordinal);
        var mp4Pairs = older.Where(p => p.Mp4Name != keepMp4).ToList();
        await DeleteNamesAsync(port, st, metas, onHub, countOrphans: false).ConfigureAwait(false);
        if (mp4Pairs.Count == 0) return;

        IReadOnlyList<FileManifestEntry> fresh;
        try { fresh = await port.ManifestAsync(st.StopAll.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (st.StopAll.IsCancellationRequested) { throw; }
        catch { return; }   // không xác nhận được mp4 còn ai dùng thì không xoá mp4
        var now = new Dictionary<string, FileManifestEntry>(StringComparer.Ordinal);
        foreach (var f in fresh) now[f.Name] = f;
        var mp4s = mp4Pairs.Where(p => !StillReferenced(now, p.Parsed, deleting)).Select(p => p.Mp4Name).Distinct(StringComparer.Ordinal).ToList();
        await DeleteNamesAsync(port, st, mp4s, onHub, countOrphans: false).ConfigureAwait(false);
    }

    /// <summary>Còn meta nào (tên đúng dạng, cùng itemId + md5 mp4) nằm trong <paramref name="manifest"/> mà KHÔNG nằm trong <paramref name="deleting"/> không — tức mp4 đó còn người dùng.</summary>
    private static bool StillReferenced(Dictionary<string, FileManifestEntry> manifest, HarvestVideoName mp4Of, HashSet<string> deleting) =>
        manifest.Keys.Any(k => !deleting.Contains(k) && HubVideoFiles.TryParse(k, out var p) && p.IsMeta && p.ItemId == mp4Of.ItemId && string.Equals(p.Md5, mp4Of.Md5, StringComparison.Ordinal));

    /// <summary>Xoá lần lượt từng tên trên Hub; xoá hỏng thì thôi (lượt sau, hoặc hạn 30 ngày của Hub, dọn). Huỷ thì ném.</summary>
    private static async Task DeleteNamesAsync(IMediaHubPort port, RunState st, List<string> names, Dictionary<string, FileManifestEntry> onHub, bool countOrphans)
    {
        foreach (var name in names)
        {
            try
            {
                if (await port.DeleteFileAsync(name, st.StopAll.Token).ConfigureAwait(false))
                {
                    onHub.Remove(name);
                    if (countOrphans) Interlocked.Increment(ref st.OrphanFilesDeleted);
                    else Interlocked.Increment(ref st.OldVideoFilesDeleted);
                }
            }
            catch (OperationCanceledException) when (st.StopAll.IsCancellationRequested) { throw; }
            catch { /* xoá hỏng thì thôi */ }
        }
    }

    /// <summary>META mồ côi của SP: meta video của Harvest cùng itemId mà KHÔNG thuộc cặp hiện hành (<paramref name="keepMp4"/> / <paramref name="keepMeta"/>) cũng không thuộc cặp hợp lệ nào của máy khác
    /// (<paramref name="others"/>) và KHÔNG có mp4 cùng md5 trên Hub (đẩy dở, hoặc xoá cặp cũ hỏng một nửa). Chỉ xoá khi cũ hơn <see cref="OrphanMinAge"/> theo Mtime của manifest Hub; Mtime không đọc được
    /// (mặc định) thì KHÔNG xoá. Xoá hỏng thì thôi.
    /// <para>KHÔNG BAO GIỜ xoá mp4 mồ côi: mp4 lên Hub trước meta nên "mp4 không meta" có thể là máy khác đang đẩy dở, và đồng hồ máy này có thể lệch so với Hub (máy lệch +7 giờ coi mp4 vừa PUT là đã cũ) — xoá mp4
    /// làm máy kia ghi sổ "đã đẩy" mà Hub không còn mp4. mp4 thừa chỉ tốn chỗ và hết hạn 30 ngày của Hub tự dọn.</para>
    /// <para>Quyết định xoá dựa trên manifest MỚI đọc ngay trước khi xoá (không phải ảnh chụp đầu lượt đã cũ hàng phút): mp4 vừa được PUT lại cho meta đó thì KHÔNG còn mồ côi. Không đọc được manifest mới thì không xoá gì.
    /// Ngưỡng tuổi so Mtime của Hub với đồng hồ MÁY NÀY (cổng Hub không cho biết "bây giờ" của Hub).</para></summary>
    private async Task DeleteOrphansAsync(IMediaHubPort port, RunState st, Dictionary<string, FileManifestEntry> onHub, long itemId, string keepMp4, string keepMeta, List<OtherPair> others)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal) { keepMp4, keepMeta };
        foreach (var o in others) { keep.Add(o.MetaName); keep.Add(o.Mp4Name); }
        bool Old(FileManifestEntry e) => e.Mtime.Year > 2000 && _now() - e.Mtime >= OrphanMinAge;
        // Lọc thô theo ảnh chụp đầu lượt (rẻ, thường là rỗng) — chỉ khi có ứng viên (meta cũ) mới đọc manifest mới.
        if (!onHub.Any(kv => !keep.Contains(kv.Key) && HubVideoFiles.TryParse(kv.Key, out var parsed) && parsed.IsMeta && parsed.ItemId == itemId && Old(kv.Value))) return;

        IReadOnlyList<FileManifestEntry> fresh;
        try { fresh = await port.ManifestAsync(st.StopAll.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (st.StopAll.IsCancellationRequested) { throw; }
        catch { return; }   // không xác nhận được thì không xoá
        var now = new Dictionary<string, FileManifestEntry>(StringComparer.Ordinal);
        foreach (var f in fresh) now[f.Name] = f;
        var orphans = now.Where(kv => !keep.Contains(kv.Key) && HubVideoFiles.TryParse(kv.Key, out var parsed) && parsed.IsMeta && parsed.ItemId == itemId && Old(kv.Value)
                && !now.ContainsKey(HubVideoFiles.Mp4Name(itemId, parsed.Md5)))
            .Select(kv => kv.Key).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (orphans.Count == 0) return;
        await DeleteNamesAsync(port, st, orphans, onHub, countOrphans: true).ConfigureAwait(false);
    }

    /// <summary>Xử lý kết quả một lần PUT video. true = OK, đi tiếp. false = video này không xong (đã đếm lỗi); <c>st.Fatal</c> khác null = dừng hẳn.</summary>
    private async Task<bool> AfterVideoUploadAsync(IMediaHubPort port, RunState st, Candidate c, Attempt<bool> up, int sentBytes)
    {
        switch (up.Verdict)
        {
            case Verdict.Ok:
                Interlocked.Exchange(ref st.ConsecutiveNetworkFailures, 0);
                Interlocked.Add(ref st.BytesSent, sentBytes);
                return true;
            case Verdict.Transient:
                FailVideo(st, c, "mạng / Hub lỗi tạm: " + (up.Detail ?? "không rõ"));
                if (Interlocked.Increment(ref st.ConsecutiveNetworkFailures) >= MaxConsecutiveNetworkFailures)
                    st.SetFatal(MediaPushOutcome.ConnectionLost, "Mất kết nối Hub (lỗi mạng ở 3 video liên tiếp) — bấm Đẩy media lên Hub để đẩy tiếp.");
                return false;
            case Verdict.Reject:
                FailVideo(st, c, "Hub từ chối: " + (up.Detail ?? "không rõ"));   // không đụng bộ đếm liên tiếp
                return false;
            default:
                await StopOnVerdictAsync(port, st, up, forImages: false).ConfigureAwait(false);
                FailVideo(st, c, up.Detail ?? "dừng");
                return false;
        }
    }

    private static void FailVideo(RunState st, Candidate c, string why)
    {
        c.Error ??= why;
        Interlocked.Increment(ref st.VideosFailed);
        st.NoteError($"video SP {c.ItemId}: {why}");
    }

    private static VideoMeta? ParseMeta(byte[] json, long itemId)
    {
        try
        {
            // Bỏ BOM như VideoMeta.TryRead (File.ReadAllText): file json do tay / công cụ khác ghi có BOM vẫn đọc được.
            var m = JsonSerializer.Deserialize<VideoMeta>(LocalMediaIo.WithoutBom(json), LocalMediaIo.JsonOptions);
            return m is { Version: VideoMeta.CurrentVersion } && m.ItemId == itemId && !string.IsNullOrWhiteSpace(m.Md5) ? m : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Tên video đã có trên Hub: so CỠ + SHA-256 (manifest có thì so; không có thì tên đã mang md5 / SHA meta nên cỡ khớp là đủ).</summary>
    private static HubState StateOnHub(FileManifestEntry? e, byte[] data)
    {
        if (e is null) return HubState.Absent;
        if (e.Size != data.Length) return HubState.Different;
        if (!string.IsNullOrWhiteSpace(e.Hash) && !HashEquals(e.Hash, SHA256.HashData(data))) return HubState.Different;
        return HubState.Same;
    }

    /// <summary>null = đủ chỗ, đẩy được. Chuỗi = lý do dừng video. Lỗi xác thực → đặt <c>st.Fatal</c>.</summary>
    private async Task<string?> CheckHubDiskForVideoAsync(IMediaHubPort port, RunState st)
    {
        var s = await WithRetryAsync(async () =>
            new Attempt<SourceImageStatsResponse>(Verdict.Ok, await port.StatsAsync(st.StopAll.Token).ConfigureAwait(false), null), st.StopAll.Token, st.UserCt).ConfigureAwait(false);
        if (s.Verdict == Verdict.Auth)
        {
            st.SetFatal(MediaPushOutcome.AuthRejected, AuthMessage);
            return null;
        }
        if (s.Verdict != Verdict.Ok || s.Value is null)
            return $"Không đọc được dung lượng Hub ({s.Detail ?? "lỗi"}) — không đẩy video, bấm đẩy lại sau.";
        var free = s.Value.DiskFreeBytes;
        if (free < 0) return "Hub không đo được dung lượng ổ đĩa (-1) — không đẩy video, vì /files của Hub không tự chặn đầy đĩa.";
        if (free < MinHubFreeForVideoBytes)
            return $"Hub chỉ còn {LocalMediaDisk.Format(free)} trống (dưới {LocalMediaDisk.Format(MinHubFreeForVideoBytes)}) — dừng đẩy video. Dọn đĩa Hub rồi bấm đẩy lại.";
        return null;
    }

    private Task<Attempt<bool>> UploadAsync(IMediaHubPort port, string name, byte[] data, CancellationToken ct, CancellationToken userCt) =>
        WithRetryAsync(async () =>
        {
            var r = await port.UploadFileAsync(name, data, ct).ConfigureAwait(false);
            if (r.Ok) return new Attempt<bool>(Verdict.Ok, true, null);
            var code = r.Conflict ?? "không rõ";
            var verdict = code switch
            {
                "http-401" or "http-403" => Verdict.Auth,
                "http-408" or "http-429" or "no-response" => Verdict.Transient,
                _ when code.StartsWith("http-5", StringComparison.Ordinal) => Verdict.Transient,
                _ => Verdict.Reject,
            };
            return new Attempt<bool>(verdict, false, code, code.StartsWith("http-", StringComparison.Ordinal));
        }, ct, userCt);

    // ── Phân loại lỗi + thử lại ───────────────────────────────────────────────────────────────────────────────────────

    private const string AuthMessage = "Hub từ chối token (401 / 403) — vào Cài đặt → Kết nối Hub kiểm lại token, rồi bấm đẩy lại.";

    private enum Verdict
    {
        Ok,
        /// <summary>Hub trả lời nhưng từ chối mục này vĩnh viễn (413 / 415 / 400 mã rõ ràng): bỏ riêng mục đó.</summary>
        Reject,
        /// <summary>Mạng / timeout / 5xx / 429 / 4xx không rõ: thử lại.</summary>
        Transient,
        /// <summary>401 / 403: dừng hẳn.</summary>
        Auth,
        /// <summary>507: kho ảnh / đĩa Hub đầy — dừng riêng ảnh.</summary>
        StopQuota,
        /// <summary>404 / 405: Hub không có API này (bản cũ).</summary>
        Unsupported,
    }

    /// <param name="Answered">Hub đã TRẢ LỜI bằng một mã HTTP (kể cả lỗi) — khác với không nối được / hết giờ (phân biệt "Hub từ chối" với "mất kết nối").</param>
    private readonly record struct Attempt<T>(Verdict Verdict, T? Value, string? Detail, bool Answered = false);

    /// <summary>Mã lỗi 400 của <c>SourceImageEndpoints</c> là lỗi CỦA ẢNH (không thử lại cũng vô ích): ảnh hỏng, rỗng, mã sai luật.</summary>
    private static readonly HashSet<string> ImageRejectCodes400 = new(StringComparer.Ordinal) { "corrupt-image", "empty", "bad-id" };

    /// <summary>Chỉ từ chối VĨNH VIỄN khi Hub nói rõ lỗi nằm ở ảnh: 413, 415, 400 kèm mã trên. 404 / 405 = Hub chưa có API. Mọi 4xx khác (kể cả 400 không mã — proxy / Cloudflare
    /// chen vào) là Transient: thử lại rồi tính vào bộ đếm mất kết nối, KHÔNG ghi sổ "xong" cho ảnh chưa lên.</summary>
    private static Attempt<SourceImagePutResponse> ClassifyPut(HttpStatusCode status, SourceImagePutResponse? body, string? code)
    {
        var n = (int)status;
        if (n is >= 200 and < 300 && body is not null) return new(Verdict.Ok, body, null, true);
        var detail = code is null ? $"HTTP {n}" : $"HTTP {n} {code}";
        return n switch
        {
            401 or 403 => new(Verdict.Auth, null, detail, true),
            507 => new(Verdict.StopQuota, null, code ?? "507", true),
            413 or 415 => new(Verdict.Reject, null, detail, true),
            400 when code is not null && ImageRejectCodes400.Contains(code) => new(Verdict.Reject, null, detail, true),
            404 or 405 => new(Verdict.Unsupported, null, detail, true),
            _ => new(Verdict.Transient, null, detail, true),
        };
    }

    /// <summary>Lỗi ném ra (không phải mã HTTP của Put): 401 / 403 → Auth; 404 / 405 → Unsupported; còn lại (mạng, timeout, body hỏng…) → Transient.</summary>
    private static (Verdict, string, bool Answered) ClassifyException(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } h => (Verdict.Auth, $"HTTP {(int)h.StatusCode}", true),
        HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed } h => (Verdict.Unsupported, $"HTTP {(int)h.StatusCode}", true),
        HttpRequestException { StatusCode: { } code } => (Verdict.Transient, $"HTTP {(int)code}", true),
        HttpRequestException => (Verdict.Transient, "lỗi kết nối", false),
        OperationCanceledException or TimeoutException => (Verdict.Transient, "quá thời gian chờ", false),
        IOException => (Verdict.Transient, "lỗi đọc / ghi mạng", false),
        _ => (Verdict.Transient, ex.GetType().Name, false),   // chỉ tên kiểu: Message của HttpRequestException có thể chứa địa chỉ Hub
    };

    /// <summary>Chạy <paramref name="op"/>; lỗi tạm thì thử lại tối đa <see cref="MaxRetries"/> lần (lùi dần). Trả kết quả cuối. Huỷ của người dùng → ném.</summary>
    private async Task<Attempt<T>> WithRetryAsync<T>(Func<Task<Attempt<T>>> op, CancellationToken ct, CancellationToken userCt)
    {
        Attempt<T> last = default;
        for (var attempt = 0; attempt <= MaxRetries; attempt++)
        {
            if (attempt > 0) await _retryDelay(attempt, ct).ConfigureAwait(false);
            try { last = await op().ConfigureAwait(false); }
            catch (OperationCanceledException) when (userCt.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var (v, d, answered) = ClassifyException(ex);
                last = new Attempt<T>(v, default, d, answered);
            }
            if (last.Verdict != Verdict.Transient) return last;
        }
        return last;
    }

    /// <summary>Lỗi không phải "từ chối vĩnh viễn một mục": quota / xác thực / Hub cũ / mất kết nối → dừng ảnh hoặc dừng hẳn.</summary>
    private async Task StopOnVerdictAsync<T>(IMediaHubPort port, RunState st, Attempt<T> a, bool forImages)
    {
        switch (a.Verdict)
        {
            case Verdict.Auth:
                st.SetFatal(MediaPushOutcome.AuthRejected, AuthMessage);
                break;
            case Verdict.StopQuota:
                await StopImagesForQuotaAsync(port, st, a.Detail).ConfigureAwait(false);
                break;
            case Verdict.Unsupported:
                if (forImages) StopImages(st, "Hub chưa có kho ảnh gốc (bản Hub cũ?) — không đẩy được ảnh.");
                else st.VideosStopped ??= "Hub chưa có kho file (bản Hub cũ?) — không đẩy được video.";
                break;
            case Verdict.Transient:
                st.SetFatal(MediaPushOutcome.ConnectionLost, $"Mất kết nối Hub ({a.Detail ?? "lỗi mạng"}) — bấm Đẩy media lên Hub để đẩy tiếp.");
                break;
        }
    }

    private async Task StopImagesForQuotaAsync(IMediaHubPort port, RunState st, string? code)
    {
        if (st.ImagesStopRequested) return;
        string message;
        try
        {
            var s = await port.StatsAsync(st.UserCt).ConfigureAwait(false);
            message = code == "disk-low"
                ? $"Hub sắp hết đĩa (còn {LocalMediaDisk.Format(Math.Max(0, s.DiskFreeBytes))} trống) — dừng đẩy ảnh. Dọn đĩa Hub rồi bấm đẩy lại."
                : $"Kho ảnh gốc của Hub đã đầy ({LocalMediaDisk.Format(s.SourceBytes)} / {LocalMediaDisk.Format(s.SourceMaxBytes)}) — dừng đẩy ảnh. Xoá bớt ảnh cũ trên Hub (hoặc nâng trần kho) rồi bấm đẩy lại.";
        }
        catch (OperationCanceledException) when (st.UserCt.IsCancellationRequested) { throw; }
        catch
        {
            message = code == "disk-low"
                ? "Hub sắp hết đĩa — dừng đẩy ảnh. Dọn đĩa Hub rồi bấm đẩy lại."
                : "Kho ảnh gốc của Hub đã đầy — dừng đẩy ảnh. Xoá bớt ảnh cũ trên Hub rồi bấm đẩy lại.";
        }
        StopImages(st, message);
    }

    private void StopImages(RunState st, string message)
    {
        if (!st.RequestImagesStop(message)) return;
        _log?.Invoke("Media → Hub: " + message);
    }

    // ── Tiện ích ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Đọc cả file vào bộ nhớ rồi ĐÓNG ngay (không giữ tay cầm suốt lúc PUT qua mạng). Mở với chia sẻ ghi + xoá: trong lúc ta đọc Harvest vẫn <c>File.Delete</c> được file này (thiếu bit Delete thì Windows từ chối xoá);
    /// <c>File.Move(overwrite)</c> đè lên file đang mở thì Windows từ chối dù có bit Delete, nhưng chỉ cho tới khi ta đóng — ta chỉ giữ tay cầm trong lúc đọc và Harvest vấp thì tự thử lại (<c>LocalMediaIo.MoveOver</c>).</summary>
    private async Task<byte[]> ReadFileAsync(string path, CancellationToken ct)
    {
        byte[] bytes;
        await using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true))
        {
            WhileFileOpenForTest?.Invoke(path);
            if (fs.Length > MaxLocalFileBytes) throw new IOException("file quá lớn");
            bytes = new byte[fs.Length];
            await fs.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        }
        return bytes;
    }

    private static bool Md5Equals(byte[] bytes, string? expectedHex) =>
        string.Equals(Convert.ToHexString(MD5.HashData(bytes)), expectedHex?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool HashEquals(string hexFromHub, byte[] hash) =>
        string.Equals(hexFromHub.Trim(), Convert.ToHexString(hash), StringComparison.OrdinalIgnoreCase);

    private void Raise()
    {
        try { Changed?.Invoke(); } catch { }
    }

    private sealed class RunState : IDisposable
    {
        public readonly CancellationToken UserCt;
        /// <summary>Huỷ khi dừng HẲN (token Hub sai / mất kết nối) hoặc người dùng huỷ.</summary>
        public readonly CancellationTokenSource StopAll;
        /// <summary>Huỷ khi dừng riêng ẢNH (507 / Hub cũ) hoặc dừng hẳn.</summary>
        public readonly CancellationTokenSource StopImages;

        public List<Candidate> Items = [];
        public volatile string Phase = "";
        public int ItemsTotal;
        public int ItemsDone;
        public long ImagesPushed, ImagesOnHub, ImagesRejected;
        public int VideosPushed, VideosOnHub, VideosFailed;
        public int OldVideoFilesDeleted;
        public int OrphanFilesDeleted;
        public long BytesSent;
        public int Mismatch;
        public int VideosHubNewer;
        public int ItemsBusy;
        public List<string> FolderErrors = [];
        public int ConsecutiveNetworkFailures;
        public MediaPushOutcome? Fatal { get; private set; }
        public string? FatalMessage { get; private set; }
        public string? ImagesStopped { get; private set; }
        public string? VideosStopped { get; set; }
        public bool ImagesStopRequested => Volatile.Read(ref _imagesStop) != 0;
        public readonly Dictionary<string, int> RejectCodes = [];
        private int _imagesStop;
        private string? _lastError;
        private readonly object _lock = new();

        public RunState(CancellationToken userCt)
        {
            UserCt = userCt;
            StopAll = CancellationTokenSource.CreateLinkedTokenSource(userCt);
            StopImages = CancellationTokenSource.CreateLinkedTokenSource(StopAll.Token);
        }

        public void SetFatal(MediaPushOutcome outcome, string message)
        {
            lock (_lock)
            {
                if (Fatal is not null) return;
                Fatal = outcome;
                FatalMessage = message;
            }
            try { StopAll.Cancel(); } catch (ObjectDisposedException) { }
        }

        /// <summary>true = lần đầu (người gọi ghi log).</summary>
        public bool RequestImagesStop(string message)
        {
            if (Interlocked.CompareExchange(ref _imagesStop, 1, 0) != 0) return false;
            ImagesStopped = message;
            try { StopImages.Cancel(); } catch (ObjectDisposedException) { }
            return true;
        }

        public void NoteReject(string code)
        {
            lock (_lock) RejectCodes[code] = RejectCodes.GetValueOrDefault(code) + 1;
        }

        public void NoteError(string message) => Volatile.Write(ref _lastError, message);

        public MediaPushProgress Snapshot(bool running) => new(running, Phase, ItemsTotal, Volatile.Read(ref ItemsDone),
            Interlocked.Read(ref ImagesPushed), Interlocked.Read(ref ImagesOnHub), Interlocked.Read(ref ImagesRejected),
            Volatile.Read(ref VideosPushed), Volatile.Read(ref VideosOnHub), Volatile.Read(ref VideosFailed),
            Interlocked.Read(ref BytesSent), Volatile.Read(ref _lastError), Volatile.Read(ref VideosHubNewer), Volatile.Read(ref ItemsBusy));

        public void Dispose()
        {
            StopImages.Dispose();
            StopAll.Dispose();
        }
    }
}
