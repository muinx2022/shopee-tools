namespace Shopee.Core.Harvest;

/// <summary>Số đọc một lần của <see cref="HarvestMediaProgress"/> (UI hiển thị). Số "đã lưu" CỘNG DỒN từ lúc mở app; "chờ" là số SP còn
/// trong hàng đợi lúc đọc.</summary>
public sealed record HarvestMediaSnapshot(
    long ImageItems, long ImageFiles, long ImageSkipped, int ImagePending,
    long Videos, long VideosOutOfLimits, long VideosFailed, int VideoPending,
    string? LowDiskMessage, string? LastError)
{
    /// <summary>Một dòng cho màn Lấy dữ liệu / bảng tổng kết: "Ảnh: đã lưu 12 SP (108 ảnh) · chờ 3 · Video: đã lưu 5 · chờ 1".</summary>
    public string Line()
    {
        var img = $"Ảnh trên máy: đã lưu {ImageItems} SP ({ImageFiles} ảnh)";
        if (ImagePending > 0) img += $" · chờ {ImagePending} SP";
        if (ImageSkipped > 0) img += $" · bỏ {ImageSkipped} ảnh";
        var vid = $"video: đã lưu {Videos}";
        if (VideosOutOfLimits > 0) vid += $" ({VideosOutOfLimits} ngoài giới hạn Shopee)";
        if (VideoPending > 0) vid += $" · chờ {VideoPending}";
        if (VideosFailed > 0) vid += $" · lỗi {VideosFailed}";
        return $"{img} · {vid}";
    }
}

/// <summary>
/// Số liệu ảnh / video lưu trên ổ máy cào, CỘNG DỒN từ lúc mở app (mọi cửa sổ Brave + worker tải video chung một bộ đếm). Thread-safe;
/// <see cref="Changed"/> bắn NGOÀI khoá, có thể từ luồng nền.
/// </summary>
public sealed class HarvestMediaProgress
{
    private readonly object _lock = new();
    private long _imageItems, _imageFiles, _imageSkipped, _videos, _videosOut, _videosFailed;
    private int _imagePending, _videoPending;
    private string? _lowImages, _lowVideos, _lastError;

    public event Action? Changed;

    public HarvestMediaSnapshot Snapshot()
    {
        lock (_lock)
            return new HarvestMediaSnapshot(_imageItems, _imageFiles, _imageSkipped, _imagePending,
                _videos, _videosOut, _videosFailed, _videoPending, _lowImages ?? _lowVideos, _lastError);
    }

    /// <summary>Đã ghi manifest của một SP: <paramref name="files"/> ảnh lưu được, <paramref name="skipped"/> ảnh bỏ.</summary>
    public void ImageItemSaved(int files, int skipped)
    {
        lock (_lock) { _imageItems++; _imageFiles += files; _imageSkipped += skipped; }
        Raise();
    }

    public void VideoSaved(bool withinLimits)
    {
        lock (_lock) { _videos++; if (!withinLimits) _videosOut++; }
        Raise();
    }

    public void VideoFailed(string reason)
    {
        lock (_lock) { _videosFailed++; _lastError = reason; }
        Raise();
    }

    public void SetPending(int imageItems, int videoItems)
    {
        bool changed;
        lock (_lock)
        {
            changed = _imagePending != imageItems || _videoPending != videoItems;
            _imagePending = imageItems;
            _videoPending = videoItems;
        }
        if (changed) Raise();
    }

    public void NoteError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        lock (_lock) _lastError = message;
        Raise();
    }

    /// <summary>Đặt / bỏ cảnh báo ổ đầy của ảnh (<paramref name="video"/> = false) hoặc video. Trả true khi trạng thái vừa ĐỔI
    /// (người gọi chỉ ghi log lúc đổi, không lặp mỗi khoảng nghỉ).</summary>
    public bool SetLowDisk(bool video, string? message)
    {
        bool changed;
        lock (_lock)
        {
            ref var slot = ref (video ? ref _lowVideos : ref _lowImages);
            changed = (slot is null) != (message is null);
            slot = message;
        }
        if (changed) Raise();
        return changed;
    }

    private void Raise()
    {
        try { Changed?.Invoke(); } catch { }
    }
}

/// <summary>Kết quả MỘT lượt ảnh trong khoảng nghỉ giữa 2 SP (cộng từ các SP đã làm trong lượt).</summary>
public sealed record MediaRound(int ItemsDone, int FilesSaved, int FilesSkipped, int PendingItems, string? StoppedBy, string? LastError,
    bool LowDiskChanged = false, string? LowDiskMessage = null)
{
    public const string StopLowDisk = "lowDisk";
    public const string StopDeadline = "deadline";
    public const string StopCdn = "cdn";
    public const string StopCap = "cap";
    public const string StopError = "error";

    public static MediaRound Empty(int pending) => new(0, 0, 0, pending, null, null);

    public const string WhyShortRest = "nghỉ giữa link quá ngắn";
    public const string WhyBlockEnd = "hết khối";

    /// <summary>Một dòng log sau lượt; không có gì đáng nói → null (không làm rối log).</summary>
    public string? LogLine()
    {
        if (LowDiskChanged && LowDiskMessage is not null) return $"⚠ {LowDiskMessage}";
        if (StoppedBy == StopLowDisk) return null;   // đã cảnh báo ở lần đổi trạng thái
        if (ItemsDone + FilesSkipped == 0 && StoppedBy is not (StopCdn or StopError)) return null;
        var line = $"Ảnh trên máy: xong {ItemsDone} SP ({FilesSaved} ảnh" + (FilesSkipped > 0 ? $", bỏ {FilesSkipped}" : "") + $") · còn chờ {PendingItems} SP";
        if (StoppedBy == StopCdn) line += $" · ⚠ CDN lỗi liên tiếp, dừng lượt{(LastError is null ? "" : $" ({LastError})")}";
        if (StoppedBy == StopError) line += $" · ⚠ lỗi ghi ảnh, dừng lượt{(LastError is null ? "" : $" ({LastError})")}";
        return line;
    }

    /// <summary>Cảnh báo còn SP chưa lưu ảnh: "⚠ Ảnh trên máy: còn N SP chờ (lý do) — sẽ tải ở khoảng nghỉ sau."</summary>
    public static string PendingWarning(int pending, string why) =>
        $"⚠ Ảnh trên máy: còn {pending} SP chờ tải ({why}) — sẽ tải ở khoảng nghỉ sau.";
}

/// <summary>Ngân sách lượt ảnh trong một khoảng nghỉ: chừa 15 s trước link kế, trần 100 s; còn dưới 10 s thì không chạy (0).</summary>
public static class HarvestImageBudget
{
    public const int ReserveMs = 15_000;
    public const int MaxMs = 100_000;
    public const int MinMs = 10_000;

    public static int For(int restMs)
    {
        var b = Math.Min((long)restMs - ReserveMs, MaxMs);
        return b < MinMs ? 0 : (int)b;
    }
}
