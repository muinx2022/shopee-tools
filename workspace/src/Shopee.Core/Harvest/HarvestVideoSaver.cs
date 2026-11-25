using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Shopee.Core.Harvest;

public enum VideoResult
{
    /// <summary>Đã tải + ghi mp4 và json.</summary>
    Saved,
    /// <summary>Đã có đủ cặp mp4 + json hợp lệ.</summary>
    AlreadyHave,
    /// <summary>Lỗi tạm (mạng / 5xx / 429 / file cắt dở) — thử lại lượt sau.</summary>
    Retry,
    /// <summary>Không lấy được vĩnh viễn (mọi link 404, quá lớn, host lạ, không có link) — bỏ việc video.</summary>
    Gone,
    /// <summary>Ổ dưới ngưỡng — dừng, không tính là lần thử.</summary>
    LowDisk,
    /// <summary>JSON hiện tại nói SP không có video nào (đã gỡ) — không có gì để tải; dịch vụ chỉ cần gỡ cặp video cũ trên ổ (nếu còn).</summary>
    NoVideo,
    /// <summary>Không động được tới file trên ổ trước khi tải (<c>.none.json</c> cũ đang bị khoá) — lỗi tạm của ổ đĩa, KHÔNG phải lỗi CDN: không tải, không tính lần thử.</summary>
    IoBusy,
}

/// <param name="CdnAnswered">Chỉ có nghĩa với <see cref="VideoResult.Gone"/>: true = CDN THẬT SỰ đã trả lời (404 / 410, hoặc kích thước quá trần đọc từ phản hồi);
/// false = <c>Gone</c> không đụng mạng (SP không có link, host lạ) — không nói gì về sức khoẻ CDN.</param>
/// <param name="ReasonCode">Mã lý do máy đọc (<see cref="VideoNoneReason"/>) cho <see cref="VideoResult.Gone"/> / <see cref="VideoResult.NoVideo"/> — vào <c>.none.json</c>.</param>
public sealed record VideoOutcome(VideoResult Result, string? Reason = null, VideoMeta? Meta = null, bool CdnAnswered = false, string? ReasonCode = null);

/// <summary>
/// Tải video của SP về <c>&lt;videosDir&gt;\&lt;itemId&gt;.mp4</c> + <c>&lt;itemId&gt;.json</c> (ghi sau cùng). Dùng <see cref="HttpClient"/> của
/// app, đi THẲNG (không qua proxy tài khoản): CDN video (<c>*.vod.susercontent.com</c>) công khai, không cần cookie / Referer (đã thử
/// <c>Range</c> trên link thật: 206 <c>video/mp4</c>). Video lớn nên không đi qua extension / CDP.
/// <para>Tải vào <c>&lt;itemId&gt;.mp4.part</c> rồi mới đổi tên → không bao giờ có file mp4 dở. Mọi video đều được lưu kể cả ngoài giới hạn
/// Shopee (json ghi cờ <c>withinShopeeLimits</c> + lý do), chỉ chặn ở <see cref="MaxDownloadBytes"/> để không nhận file khổng lồ. Mỗi
/// link thử tối đa <see cref="TriesPerUrl"/> lần (nghỉ lùi dần); link lỗi vĩnh viễn thì sang link kế của SP.</para>
/// </summary>
public sealed class HarvestVideoSaver(HttpClient http, IDiskSpace disk, Func<DateTimeOffset> now,
    long minFreeBytes = LocalMediaDisk.MinFreeBytes, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public const int TriesPerUrl = 3;
    /// <summary>Trần dung lượng nhận về (video Shopee ≤ 60 giây thường vài – vài chục MB).</summary>
    public const long MaxDownloadBytes = 300L * 1024 * 1024;
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(10);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((t, ct) => Task.Delay(t, ct));

    /// <summary>HttpClient dùng chung cho app: không proxy hệ thống (đi thẳng), không nén, header giống trình duyệt.</summary>
    public static HttpClient CreateDefaultClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
        };
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        client.DefaultRequestHeaders.Referrer = new Uri("https://shopee.vn/");
        return client;
    }

    /// <summary>Host được phép tải: https + <c>*.susercontent.com</c> / <c>*.shopee.vn</c> (link lấy từ JSON đã cào, vẫn không tin tuyệt đối).</summary>
    public static bool IsAllowedUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return false;
        var h = u.Host.ToLowerInvariant();
        if (!(h == "susercontent.com" || h.EndsWith(".susercontent.com") || h == "shopee.vn" || h.EndsWith(".shopee.vn"))) return false;
        uri = u;
        return true;
    }

    /// <summary>Việc video của <paramref name="job"/> có cần GỌI MẠNG không (tải thật)? false = chỉ là việc trên ổ (ghi <c>.none.json</c>, gỡ cặp cũ, gỡ none lạc), chạy được
    /// kể cả khi ổ gần đầy: SP không có video, đã quyết bỏ (<see cref="MediaJob.VideoGaveUp"/>), không có link nào được phép gọi, hoặc — khi có
    /// <paramref name="settings"/> — cặp đủ khớp mã rồi. Khớp từng nhánh trước-khi-gọi-mạng của <see cref="RunAsync"/>.</summary>
    public static bool NeedsNetwork(MediaJob job, LocalMediaSettings? settings = null)
    {
        var plan = job.Plan;
        if (job.VideoGaveUp || !plan.HasVideo) return false;
        if (!plan.VideoUrls.Any(u => IsAllowedUrl(u, out _))) return false;
        return settings is null || VideoMeta.TryReadComplete(settings, plan.ItemId, plan.VideoId) is null;
    }

    public async Task<VideoOutcome> RunAsync(MediaJob job, LocalMediaSettings settings, CancellationToken cancellationToken)
    {
        var plan = job.Plan;
        // SP không còn video: KHÔNG được coi cặp cũ là "đã có" (AlreadyHave) — dịch vụ gỡ nó.
        if (!plan.HasVideo) return new VideoOutcome(VideoResult.NoVideo, "SP không có video", ReasonCode: VideoNoneReason.NoVideo);
        if (VideoMeta.TryReadComplete(settings, plan.ItemId, plan.VideoId) is { } have) return new VideoOutcome(VideoResult.AlreadyHave, null, have);
        if (plan.VideoUrls.Count == 0) return new VideoOutcome(VideoResult.Gone, "SP không có link video", ReasonCode: VideoNoneReason.NoLink);

        var reasons = new List<string>();
        var allowed = new List<Uri>();
        foreach (var url in plan.VideoUrls)
        {
            if (IsAllowedUrl(url, out var uri)) allowed.Add(uri!);
            else reasons.Add($"link không được phép ({Brief(url)})");
        }
        // Mọi link đều host lạ: không gọi mạng, không cần chỗ trên ổ.
        if (allowed.Count == 0) return new VideoOutcome(VideoResult.Gone, string.Join(" | ", reasons.Distinct()), ReasonCode: VideoNoneReason.HostDenied);
        if (LocalMediaDisk.IsLow(disk.FreeBytes(settings.VideosDir), minFreeBytes)) return new VideoOutcome(VideoResult.LowDisk, "ổ gần đầy");

        // `.none.json` cũ (lần trước đã bỏ video này) gỡ NGAY BÂY GIỜ, trước khi tải: tải được thì nó phải đi rồi; gỡ không được (bị khoá) thì tải xong cũng không
        // ghi được json → bỏ phí cả lượt tải. Lỗi của ổ đĩa, không phải CDN: không tải, không tính lần thử.
        try { VideoNone.Remove(settings, plan.ItemId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new VideoOutcome(VideoResult.IoBusy, $"chưa gỡ được file đánh dấu không-có-video ({ex.Message})");
        }

        var retry = false;
        var answered = false;   // có ít nhất một phản hồi HTTP thật nói "video không còn / quá lớn" (không tính link bị chặn trước khi gọi mạng)
        var goneCodes = new List<string?>();
        foreach (var uri in allowed)
        {
            for (var attempt = 1; attempt <= TriesPerUrl; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var r = await TryOnceAsync(plan, settings, uri, cancellationToken).ConfigureAwait(false);
                switch (r.Result)
                {
                    case VideoResult.Saved:
                    case VideoResult.LowDisk:
                        return r;
                    case VideoResult.Gone:
                        reasons.Add(r.Reason ?? "không tải được");
                        goneCodes.Add(r.ReasonCode);
                        answered = true;
                        attempt = TriesPerUrl;   // link này hết hy vọng → link kế
                        break;
                    default:
                        reasons.Add(r.Reason ?? "lỗi tạm");
                        if (attempt < TriesPerUrl) await _delay(TimeSpan.FromSeconds(attempt * attempt * 2), cancellationToken).ConfigureAwait(false);
                        else retry = true;
                        break;
                }
            }
        }
        var why = string.Join(" | ", reasons.Distinct());
        if (retry) return new VideoOutcome(VideoResult.Retry, why);
        // Mọi link thử được đều Gone: "quá lớn" chỉ khi MỌI link đều quá lớn, còn lại là CDN không còn video.
        var code = goneCodes.Count > 0 && goneCodes.All(c => c == VideoNoneReason.TooLarge) ? VideoNoneReason.TooLarge : VideoNoneReason.CdnGone;
        return new VideoOutcome(VideoResult.Gone, why, CdnAnswered: answered, ReasonCode: code);
    }

    private async Task<VideoOutcome> TryOnceAsync(HarvestMediaPlan plan, LocalMediaSettings settings, Uri url, CancellationToken cancellationToken)
    {
        var mp4 = settings.VideoFileOf(plan.ItemId);
        var part = mp4 + ".part";
        try
        {
            Directory.CreateDirectory(settings.VideosDir);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(AttemptTimeout);

            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            // CHỈ 404 / 410 là "video không còn". 401 / 403 / 429 / 5xx là CDN đang chặn / lỗi → giữ việc, lượt sau thử lại.
            if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                return new VideoOutcome(VideoResult.Gone, $"CDN trả HTTP {(int)resp.StatusCode}", ReasonCode: VideoNoneReason.CdnGone);
            if (!resp.IsSuccessStatusCode)
                return new VideoOutcome(VideoResult.Retry, $"CDN trả HTTP {(int)resp.StatusCode}");

            var declared = resp.Content.Headers.ContentLength;
            if (declared is > MaxDownloadBytes)
                return new VideoOutcome(VideoResult.Gone, $"video quá lớn ({declared / 1024 / 1024} MB > {MaxDownloadBytes / 1024 / 1024} MB), không tải", ReasonCode: VideoNoneReason.TooLarge);
            var type = resp.Content.Headers.ContentType?.MediaType ?? "";

            if (LocalMediaDisk.IsLow(disk.FreeBytes(settings.VideosDir) - (declared ?? 0), minFreeBytes))
                return new VideoOutcome(VideoResult.LowDisk, "ổ gần đầy");

            long total = 0;
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var head = new byte[16];
            var headLen = 0;
            await using (var net = await resp.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false))
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buf = new byte[81920];
                int n;
                while ((n = await net.ReadAsync(buf, limit.Token).ConfigureAwait(false)) > 0)
                {
                    if (headLen < head.Length)
                    {
                        var take = Math.Min(n, head.Length - headLen);
                        Array.Copy(buf, 0, head, headLen, take);
                        headLen += take;
                    }
                    total += n;
                    if (total > MaxDownloadBytes)
                    {
                        file.Close();
                        DeleteQuiet(part);
                        return new VideoOutcome(VideoResult.Gone, $"video quá lớn (> {MaxDownloadBytes / 1024 / 1024} MB), không tải", ReasonCode: VideoNoneReason.TooLarge);
                    }
                    md5.AppendData(buf, 0, n);
                    await file.WriteAsync(buf.AsMemory(0, n), limit.Token).ConfigureAwait(false);
                }
            }

            if (total == 0 || (declared is { } d && d != total))
            {
                DeleteQuiet(part);
                return new VideoOutcome(VideoResult.Retry, declared is { } dd ? $"tải dở ({total}/{dd} byte)" : "CDN trả file rỗng");
            }
            var isMp4 = ShopeeVideoLimits.LooksLikeMp4(head.AsSpan(0, headLen));
            if (!isMp4 && !type.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            {
                DeleteQuiet(part);
                return new VideoOutcome(VideoResult.Retry, $"CDN trả dữ liệu không phải video ({(type.Length > 0 ? type : "không rõ loại")}, {total} byte)");
            }

            // Ghi đè cặp của video CŨ (SP cào lại có video mới): xoá json cũ TRƯỚC khi mp4 mới thay vào — app Upload không bao giờ thấy json cũ
            // cạnh mp4 mới. Không xoá được (bị khoá) → IOException → lỗi tạm, mp4 + json cũ còn nguyên cùng nhau.
            // `.none.json` (SP từng bị đánh dấu không có video) gỡ TRƯỚC cả json cũ: không bao giờ cùng tồn tại với json mới; gỡ không được → không ghi json.
            VideoNone.Remove(settings, plan.ItemId);
            File.Delete(settings.VideoMetaOf(plan.ItemId));
            LocalMediaIo.MoveOver(part, mp4);
            var (within, reason) = ShopeeVideoLimits.Evaluate(isMp4, plan.DurationSec, total);
            var meta = new VideoMeta(VideoMeta.CurrentVersion, plan.ItemId, now().UtcDateTime.ToString("o"), url.ToString(), plan.VideoId,
                plan.DurationSec, total, Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant(),
                isMp4 ? "video/mp4" : type, within, reason);
            LocalMediaIo.WriteAtomicText(settings.VideoMetaOf(plan.ItemId), JsonSerializer.Serialize(meta, LocalMediaIo.JsonOptions));   // CUỐI CÙNG
            return new VideoOutcome(VideoResult.Saved, null, meta);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            DeleteQuiet(part);
            return new VideoOutcome(VideoResult.Retry, $"quá {AttemptTimeout.TotalMinutes:0} phút");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            DeleteQuiet(part);
            return new VideoOutcome(VideoResult.Retry, ex.Message);
        }
        catch (OperationCanceledException)
        {
            DeleteQuiet(part);
            throw;
        }
    }

    private static void DeleteQuiet(string path)
    {
        try { File.Delete(path); } catch { }
    }

    private static string Brief(string? url) => url is null ? "" : url.Length <= 60 ? url : url[..60] + "…";
}
