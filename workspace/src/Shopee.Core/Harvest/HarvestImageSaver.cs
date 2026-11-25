using System.Text.RegularExpressions;

namespace Shopee.Core.Harvest;

public enum ImageFetchKind
{
    /// <summary>Có bytes.</summary>
    Ok,
    /// <summary>CDN báo ảnh không còn (404 / 410) — lỗi RIÊNG ảnh, không thử lại.</summary>
    Gone,
    /// <summary>Ảnh vượt trần dung lượng — lỗi riêng ảnh.</summary>
    TooLarge,
    /// <summary>Lỗi tạm: CDN chặn / 5xx / mất mạng / quá giờ / extension không trả lời — thử lại ở lượt sau.</summary>
    Temp,
}

public sealed record ImageFetchResult(ImageFetchKind Kind, byte[]? Bytes = null, string? Reason = null)
{
    public static ImageFetchResult Ok(byte[] bytes) => new(ImageFetchKind.Ok, bytes);
    public static ImageFetchResult Temp(string reason) => new(ImageFetchKind.Temp, null, reason);
}

/// <summary>Cửa tải một ảnh từ CDN Shopee theo mã. Bản thật gọi extension trong Brave (cùng proxy / IP lúc cào); test dùng bản giả.</summary>
public interface IImageFetcher
{
    Task<ImageFetchResult> FetchAsync(string imageId, CancellationToken cancellationToken);
}

/// <summary>Số liệu của MỘT lần chạy ảnh cho một việc.</summary>
public sealed class ImageRunStats
{
    public int FilesSaved { get; set; }
    public int Skipped { get; set; }
    public int Fetches { get; set; }
    /// <summary>Số lỗi TẠM liên tiếp (cầu dao: CDN đang chặn / mạng hỏng thì không đốt cả hàng đợi).</summary>
    public int TempStreak { get; set; }
    public string? LastError { get; set; }
    /// <summary>Số ảnh CDN trả lời BÌNH THƯỜNG trong lượt (ảnh về, hoặc 404 / quá lớn) — bằng chứng CDN / mạng / extension đang sống.</summary>
    public int Successes { get; set; }
    /// <summary>Ô vừa hỏng TẠM trong lượt. Chỉ được tính vào số lần thử của ô khi cả lượt có <see cref="Successes"/> &gt; 0
    /// (<see cref="HarvestImageSaver.SettleAttempts"/>): CDN chặn / mất mạng / extension chết thì KHÔNG bỏ ảnh của ai.</summary>
    public List<(MediaSlotState Slot, string Reason)> Suspects { get; } = [];
}

/// <summary>Kết quả của <see cref="HarvestImageSaver.RunAsync"/>: <see cref="Done"/> = manifest đã ghi (việc ảnh xong).
/// <see cref="StoppedBy"/> khác null = dừng giữa chừng (<see cref="MediaRound.StopLowDisk"/> / <see cref="MediaRound.StopCdn"/> /
/// <see cref="MediaRound.StopCap"/> / <see cref="MediaRound.StopDeadline"/>).</summary>
public sealed record ImageJobOutcome(bool Done, string? StoppedBy);

/// <summary>
/// Lưu ảnh của MỘT SP ra ổ theo hợp đồng GĐ8: <c>&lt;imagesDir&gt;\&lt;itemId&gt;\p01..p12.&lt;ext&gt;</c>, <c>v1-01..&lt;ext&gt;</c>, rồi
/// <c>manifest.json</c> GHI CUỐI CÙNG (nguyên tử). Đuôi file theo loại ảnh thật (byte đầu). Mỗi ảnh ghi ra file tạm rồi đổi tên.
/// <para>Lỗi RIÊNG ảnh (CDN 404 / 410, quá lớn, không phải ảnh, mã sai luật) → ô đó vào <c>skipped</c> ngay. Lỗi TẠM → ô giữ
/// "pending", thử lại ở lượt sau; quá <see cref="MaxSlotAttempts"/> lần thì bỏ ô kèm lý do. Hết ô pending mới ghi manifest — nên
/// không có manifest nghĩa là chưa xong.</para>
/// </summary>
public sealed partial class HarvestImageSaver(IDiskSpace disk, Func<DateTimeOffset> now, long minFreeBytes = LocalMediaDisk.MinFreeBytes)
{
    public const int MaxSlotAttempts = 4;
    /// <summary>Trần dung lượng một ảnh (ảnh gốc Shopee thường &lt; 1 MB; trần để không nhận file bậy).</summary>
    public const int MaxImageBytes = 5 * 1024 * 1024;
    /// <summary>Số lỗi tạm liên tiếp thì dừng lượt.</summary>
    public const int TempBreaker = 5;
    /// <summary>Trần số lần gọi CDN mỗi lượt.</summary>
    public const int MaxFetchesPerRound = 150;

    [GeneratedRegex(@"^(p\d{2}|v1-\d{2})\.(jpg|png|webp)(\.[0-9a-f]{32}\.tmp)?$|^manifest\.json(\.[0-9a-f]{32}\.tmp)?$")]
    private static partial Regex OwnFileRegex();

    /// <summary>Cuối lượt: các ô hỏng tạm được tính một lần thử NẾU CDN có trả lời bình thường cho ảnh khác trong lượt (<see cref="ImageRunStats.Successes"/>
    /// &gt; 0) — khi đó lỗi là của riêng ảnh đó; không thì (CDN chặn cả lượt / mất mạng / extension chết) không ô nào mất lần thử. Ô đủ
    /// <see cref="MaxSlotAttempts"/> lần thì bị bỏ kèm lý do (manifest ghi ở lượt sau, khi việc được nhặt lại).</summary>
    public static void SettleAttempts(ImageRunStats stats)
    {
        if (stats.Successes > 0)
            foreach (var (slot, reason) in stats.Suspects)
            {
                slot.Attempts++;
                if (slot.Attempts >= MaxSlotAttempts) Skip(slot, $"{reason} (đã thử {slot.Attempts} lần)", stats);
            }
        stats.Suspects.Clear();
    }

    /// <summary>Thư mục đã có manifest hợp lệ KHỚP đúng việc này (mọi ô có ảnh / bị bỏ với cùng mã) → khỏi tải lại.</summary>
    public static bool IsAlreadyComplete(string dir, HarvestMediaPlan plan)
    {
        var manifest = ImageManifest.TryRead(dir, plan.ItemId);
        if (manifest is null || !manifest.IsComplete(dir)) return false;
        if (manifest.Images.Count + manifest.Skipped.Count != plan.Images.Count) return false;
        foreach (var s in plan.Images)
        {
            var saved = manifest.Images.Any(e => e.Kind == s.Kind && e.Index == s.Index && e.ShopeeHash == s.Id);
            var skipped = manifest.Skipped.Any(e => e.Kind == s.Kind && e.Index == s.Index && e.ShopeeHash == s.Id);
            if (!saved && !skipped) return false;
        }
        return true;
    }

    /// <summary>Làm tiếp việc ảnh của <paramref name="job"/>: tải các ô còn pending (mỗi mã ảnh một lần dù nhiều ô dùng chung), cập nhật
    /// trạng thái ô NGAY trên <paramref name="job"/>, ghi manifest khi hết ô pending. <paramref name="timeUp"/> true → dừng trước ảnh kế.
    /// Huỷ (<paramref name="cancellationToken"/>) → ném; trạng thái ô đã làm vẫn nằm trên job.</summary>
    public async Task<ImageJobOutcome> RunAsync(MediaJob job, string imagesDir, IImageFetcher fetcher, ImageRunStats stats,
        Func<bool> timeUp, CancellationToken cancellationToken)
    {
        var dir = Path.Combine(imagesDir, job.Plan.ItemId.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // Bắt đầu (hoặc làm lại vì người dùng đổi thư mục ảnh giữa chừng: ô "saved" nằm ở thư mục CŨ, không có ở đây).
        if (!job.ImagesStarted || !SameDir(job.ImagesDir, dir))
        {
            if (IsAlreadyComplete(dir, job.Plan)) { job.ImagesDone = true; return new ImageJobOutcome(true, null); }
            PurgeOwnFiles(dir);   // manifest cũ / ảnh dở của lần trước: không tin (không biết chúng thuộc bản JSON nào); ném nếu không dọn sạch được
            if (job.ImagesStarted) job.Slots = MediaJob.BuildSlots(job.Plan);   // làm lại từ đầu: mọi ô về pending (ô mã sai luật vẫn bỏ)
            job.ImagesDir = dir;
            job.ImagesStarted = true;
        }

        // Ô "saved" mà file không còn đúng trên ổ (người dùng xoá / sửa giữa hai lượt) → tải lại, không tin trạng thái trong hàng đợi.
        RevertMissingSaved(dir, job);

        var pendingIds = job.Slots.Where(s => s.Status == MediaSlotState.Pending).Select(s => s.Id).Distinct().ToList();
        foreach (var id in pendingIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (timeUp()) return new ImageJobOutcome(false, MediaRound.StopDeadline);
            if (stats.Fetches >= MaxFetchesPerRound) return new ImageJobOutcome(false, MediaRound.StopCap);
            if (LocalMediaDisk.IsLow(disk.FreeBytes(imagesDir), minFreeBytes)) return new ImageJobOutcome(false, MediaRound.StopLowDisk);

            stats.Fetches++;
            ImageFetchResult r;
            // WaitAsync: bộ tải ngoài (RPC tới extension) có thể bỏ qua token — hạn chót cứng vẫn phải cắt được.
            try { r = await fetcher.FetchAsync(id, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { r = ImageFetchResult.Temp($"lỗi tải ảnh: {ex.Message}"); }

            var slots = job.Slots.Where(s => s.Status == MediaSlotState.Pending && s.Id == id).ToList();
            switch (r.Kind)
            {
                case ImageFetchKind.Ok:
                    SaveBytes(dir, slots, r.Bytes ?? [], stats);
                    if (stats.TempStreak >= TempBreaker) return new ImageJobOutcome(false, MediaRound.StopCdn);
                    break;
                case ImageFetchKind.Gone:
                    stats.TempStreak = 0;
                    stats.Successes++;
                    foreach (var s in slots) Skip(s, r.Reason ?? "CDN không còn ảnh", stats);
                    break;
                case ImageFetchKind.TooLarge:
                    stats.TempStreak = 0;
                    stats.Successes++;
                    foreach (var s in slots) Skip(s, r.Reason ?? "ảnh quá lớn", stats);
                    break;
                default:
                    stats.TempStreak++;
                    stats.LastError = r.Reason;
                    foreach (var s in slots) Retry(s, r.Reason ?? "lỗi tạm", stats);
                    if (stats.TempStreak >= TempBreaker) return new ImageJobOutcome(false, MediaRound.StopCdn);
                    break;
            }
        }

        // Kiểm lần cuối NGAY trước manifest: manifest không bao giờ liệt kê ảnh không có / sai dung lượng trong thư mục. Có ô bị trả về
        // pending thì lượt này không ghi manifest (lượt sau tải lại ô đó).
        RevertMissingSaved(dir, job);
        if (job.Slots.Any(s => s.Status == MediaSlotState.Pending)) return new ImageJobOutcome(false, null);

        WriteManifest(dir, job);
        job.ImagesDone = true;
        return new ImageJobOutcome(true, null);
    }

    private void SaveBytes(string dir, List<MediaSlotState> slots, byte[] bytes, ImageRunStats stats)
    {
        if (bytes.Length > MaxImageBytes)
        {
            stats.TempStreak = 0;
            stats.Successes++;
            foreach (var s in slots) Skip(s, $"ảnh quá lớn ({bytes.Length} byte > {MaxImageBytes})", stats);
            return;
        }
        var img = LocalImageInfo.Detect(bytes);
        if (img is null)
        {
            // 200 mà không phải ảnh JPEG / PNG / WebP đủ đuôi (trang chặn / file cắt dở): lỗi TẠM — CDN đang chặn hơn là ảnh hỏng.
            stats.TempStreak++;
            var why = $"dữ liệu không phải ảnh JPEG / PNG / WebP đủ ({bytes.Length} byte)";
            stats.LastError = why;
            foreach (var s in slots) Retry(s, why, stats);
            return;
        }

        stats.TempStreak = 0;
        stats.Successes++;
        Directory.CreateDirectory(dir);
        var md5 = LocalMediaIo.Md5Hex(bytes);
        foreach (var s in slots)
        {
            try
            {
                var name = s.Kind == ImageSlot.KindProduct ? $"p{s.Index:00}" : $"v1-{s.Index:00}";
                foreach (var ext in new[] { ".jpg", ".png", ".webp" })
                    if (ext != img.Extension) { try { File.Delete(Path.Combine(dir, name + ext)); } catch { } }
                var path = Path.Combine(dir, name + img.Extension);
                LocalMediaIo.WriteAtomic(path, bytes);
                s.Status = MediaSlotState.Saved;
                s.File = name + img.Extension;
                s.Md5 = md5;
                s.Bytes = bytes.Length;
                s.ContentType = img.ContentType;
                s.Width = img.Width;
                s.Height = img.Height;
                s.Reason = null;
                stats.FilesSaved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                stats.LastError = $"không ghi được file ảnh: {ex.Message}";
                Retry(s, stats.LastError, stats);
            }
        }
    }

    private static void Skip(MediaSlotState s, string reason, ImageRunStats stats)
    {
        s.Status = MediaSlotState.Skipped;
        s.Reason = reason;
        stats.Skipped++;
    }

    private static void Retry(MediaSlotState s, string reason, ImageRunStats stats)
    {
        s.Reason = reason;
        stats.Suspects.Add((s, reason));   // tính lần thử ở SettleAttempts (cuối lượt)
    }

    private void WriteManifest(string dir, MediaJob job)
    {
        Directory.CreateDirectory(dir);
        static int Order(string kind) => kind == ImageSlot.KindProduct ? 0 : 1;
        var images = job.Slots.Where(s => s.Status == MediaSlotState.Saved).OrderBy(s => Order(s.Kind)).ThenBy(s => s.Index)
            .Select(s => new ImageManifestEntry(s.Kind, s.Index, s.File!, s.Id, s.Md5!, s.Bytes, s.ContentType!, s.Width, s.Height)).ToList();
        var skipped = job.Slots.Where(s => s.Status == MediaSlotState.Skipped).OrderBy(s => Order(s.Kind)).ThenBy(s => s.Index)
            .Select(s => new ImageManifestSkip(s.Kind, s.Index, s.Id, s.Reason ?? "không rõ")).ToList();
        new ImageManifest(ImageManifest.CurrentVersion, job.Plan.ItemId, now().UtcDateTime.ToString("o"), images, skipped).Write(dir);
    }

    private static bool SameDir(string? a, string b)
    {
        if (string.IsNullOrEmpty(a)) return false;
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Ô "saved" có file đủ trên ổ (đúng tên, đúng dung lượng) không.</summary>
    private static bool IsIntact(string dir, MediaSlotState s)
    {
        try
        {
            if (string.IsNullOrEmpty(s.File) || s.File != Path.GetFileName(s.File)) return false;
            var fi = new FileInfo(Path.Combine(dir, s.File));
            return fi.Exists && fi.Length == s.Bytes;
        }
        catch { return false; }
    }

    /// <summary>Ô "saved" thiếu file / sai dung lượng → về "pending" (tải lại). Trả số ô bị trả về.</summary>
    private static int RevertMissingSaved(string dir, MediaJob job)
    {
        var n = 0;
        foreach (var s in job.Slots.Where(s => s.Status == MediaSlotState.Saved))
        {
            if (IsIntact(dir, s)) continue;
            s.Status = MediaSlotState.Pending;
            s.File = null; s.Md5 = null; s.Bytes = 0; s.ContentType = null; s.Width = 0; s.Height = 0;
            s.Reason = "file ảnh không còn đúng trên ổ — tải lại";
            n++;
        }
        return n;
    }

    /// <summary>
    /// Xoá manifest + ảnh <c>pNN</c> / <c>v1-NN</c> (và file tạm) của lần tải trước; KHÔNG đụng file lạ người dùng bỏ vào thư mục.
    /// <para><c>manifest.json</c> xoá RIÊNG và ĐẦU TIÊN: không có manifest = app Upload không tin file nào, nên dù dọn dở thì thư mục vẫn an toàn.
    /// Xoá manifest hoặc bất kỳ file nào hỏng (bị khoá) thì NÉM <see cref="MediaDirBusyException"/> — không bắt đầu tải: ghi manifest mới lên trên
    /// ảnh cũ lẫn lộn còn tệ hơn chờ lượt sau (việc vẫn nằm trong hàng, chưa "started").</para>
    /// </summary>
    private static void PurgeOwnFiles(string dir)
    {
        if (!Directory.Exists(dir)) return;
        try { File.Delete(Path.Combine(dir, ImageManifest.FileName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MediaDirBusyException($"không xoá được manifest cũ trong {dir}: {ex.Message}");
        }
        var stuck = new List<string>();
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(f);
            if (!OwnFileRegex().IsMatch(name)) continue;
            try { File.Delete(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stuck.Add($"{name} ({ex.Message})"); }
        }
        if (stuck.Count > 0)
            throw new MediaDirBusyException($"không xoá được ảnh cũ trong {dir}: {string.Join("; ", stuck)}");
    }
}

/// <summary>Không dọn được thư mục ảnh của SP (file đang bị khoá…): lỗi TẠM của riêng việc đó — việc nằm lại hàng, lượt sau thử lại.</summary>
public sealed class MediaDirBusyException(string message) : IOException(message);
