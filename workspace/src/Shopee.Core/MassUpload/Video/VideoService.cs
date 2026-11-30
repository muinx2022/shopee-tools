using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Images;

namespace Shopee.Core.MassUpload.Video;

/// <summary>Lý do bỏ qua một SP khi gắn video (GĐ11a). Chữ hiện nguyên văn cho người đọc ở extension; extension KHÔNG so chuỗi.</summary>
public static class VideoReasons
{
    public const string NoSku = "không có SKU";
    public const string NotInLedger = "SKU không có trong sổ đã xuất của shop";
    public const string MultipleSources = "SKU ứng với nhiều SP gốc";
    public const string NotOnDisk = "chưa có video trên ổ";
    public const string OutOfLimits = "video ngoài giới hạn Shopee";
    public const string Partial = "video đang ghi dở / lệch";
    public const string DifferentVideo = "video trên ổ khác video hiện tại";
    public const string Unverifiable = "không xác minh được video";
    public const string HubUnreadable = "không đọc được Hub";
    public const string OddMp4 = "MP4 lạ, không đổi được MD5";
    public const string TooBig = "quá 30 MB";

    /// <summary>Lý do từ <c>&lt;itemId&gt;.none.json</c>: mã đã biết kèm lời giải thích tiếng Việt, mã lạ thì hiện nguyên văn mã; file ghi trước
    /// GĐ8.4 (thiếu <c>reasonCode</c>) thì dùng chữ <c>reason</c> của Harvest.</summary>
    public static string FromNone(VideoNone none)
    {
        var code = none.ReasonCode;
        if (string.IsNullOrWhiteSpace(code)) return string.IsNullOrWhiteSpace(none.Reason) ? "SP gốc không có video" : none.Reason;
        return code switch
        {
            VideoNoneReason.NoVideo => $"SP gốc không có video ({code})",
            VideoNoneReason.NoLink => $"SP gốc có mã video nhưng không có link tải ({code})",
            VideoNoneReason.HostDenied => $"link video bị chặn, host không được phép ({code})",
            VideoNoneReason.CdnGone => $"video gốc đã bị gỡ khỏi CDN ({code})",
            VideoNoneReason.TooLarge => $"video gốc quá lớn để tải ({code})",
            VideoNoneReason.Attempts => $"tải video lỗi nhiều lần ({code})",
            _ => code,
        };
    }
}

/// <summary>Một dòng của <c>POST /api/video/plan</c> (vào). <see cref="ProductId"/> được trả nguyên kiểu (số hoặc chuỗi); <see cref="Kind"/>
/// ("live" | "draft") máy chủ không dùng.</summary>
public sealed record VideoPlanInput(JsonNode? ProductId, string? Sku, string? Kind);

/// <summary>Một dòng của <c>POST /api/video/plan</c> (ra). <see cref="Status"/> = "ready" | "skip". "ready": <see cref="Bytes"/> = cỡ file SAU khi
/// đổi MD5, <see cref="DurationSec"/> = thời lượng. "skip": <see cref="Reason"/>; <see cref="ItemIdGoc"/> có khi đã tra được SKU.</summary>
public sealed record VideoPlanRow(JsonNode? ProductId, string Sku, string Status, string? Reason, long? ItemIdGoc, long? Bytes, double? DurationSec)
{
    public const string Ready = "ready";
    public const string Skip = "skip";
}

/// <summary>Kết quả <see cref="VideoService.PrepareFileAsync"/>: hoặc <see cref="Content"/> (mp4 đã đổi MD5), hoặc <see cref="Reason"/>.</summary>
public sealed record VideoFileResult(string? Reason, byte[]? Content)
{
    public bool Ready => Content is not null;
}

/// <summary>
/// GĐ11a — nghiệp vụ phục vụ video cho extension: kế hoạch gắn (SKU → itemId gốc → video trên ổ, lý do bỏ qua) và file mp4 đã đổi MD5 theo shop.
/// Chỉ ĐỌC: sổ SKU đã xuất, file video của Harvest trên ổ, dữ liệu SP gốc trên Hub. Không ghi gì.
/// <para>Các kiểm, theo thứ tự — gặp lý do đầu tiên thì dừng: (1) SKU → itemId gốc; (2) có <c>&lt;itemId&gt;.json</c>? (không thì <c>.none.json</c> /
/// "chưa có video"); (3) <c>withinShopeeLimits</c>; (4) mp4 khớp <c>bytes</c> + <c>md5</c>; (5) khoá video khớp video hiện tại của SP gốc trên Hub;
/// (6) MP4 đổi MD5 được và sau khi thêm hộp đệm không quá 30 MB. File: chạy lại (2)–(6) cho itemId đó.</para>
/// </summary>
public sealed class VideoService
{
    private readonly UploadStore _store;
    private readonly Func<LocalMediaSettings> _settings;
    private readonly Func<IReadOnlyList<long>, CancellationToken, Task<IReadOnlyList<HarvestedItemData>>> _fetchHub;
    private readonly Action<string>? _log;

    /// <param name="store">Sổ SKU đã xuất (<c>exported_sku</c>).</param>
    /// <param name="settings">Thư mục video hiện hành (đọc lại mỗi lần gọi — user có thể vừa đổi).</param>
    /// <param name="fetchHub">Đọc SP gốc trên Hub theo itemId (app thật: <see cref="HubClient.GetHarvestedByItemsAsync"/>). Ném khi Hub lỗi.</param>
    public VideoService(UploadStore store, Func<LocalMediaSettings> settings,
        Func<IReadOnlyList<long>, CancellationToken, Task<IReadOnlyList<HarvestedItemData>>> fetchHub, Action<string>? log = null)
    {
        _store = store;
        _settings = settings;
        _fetchHub = fetchHub;
        _log = log;
    }

    private static string SkuKey(string sku) => sku.Trim().ToUpperInvariant();

    // ── POST /api/video/plan ──────────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<VideoPlanRow>> PlanAsync(long shopId, IReadOnlyList<VideoPlanInput> inputs, CancellationToken ct)
    {
        var cfg = _settings();

        // (1) SKU → itemId gốc. Chỉ khớp dòng sổ có shopee_shop_id = shopId (không ghép theo khoá shop của app).
        var skus = inputs.Where(i => !string.IsNullOrWhiteSpace(i.Sku)).Select(i => SkuKey(i.Sku!)).Distinct(StringComparer.Ordinal).ToList();
        var ledger = skus.Count == 0
            ? []
            : await _store.FindExportedAsync([], shopId, skus, [], ct).ConfigureAwait(false);
        var itemsBySku = ledger.GroupBy(e => SkuKey(e.Sku), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ItemId).Distinct().ToList(), StringComparer.Ordinal);

        var sources = new long?[inputs.Count];
        var rows = new VideoPlanRow?[inputs.Count];
        for (var i = 0; i < inputs.Count; i++)
        {
            var sku = inputs[i].Sku?.Trim() ?? "";
            if (sku.Length == 0) { rows[i] = Skip(inputs[i], sku, null, VideoReasons.NoSku); continue; }
            if (!itemsBySku.TryGetValue(SkuKey(sku), out var items)) { rows[i] = Skip(inputs[i], sku, null, VideoReasons.NotInLedger); continue; }
            if (items.Count > 1) { rows[i] = Skip(inputs[i], sku, null, VideoReasons.MultipleSources); continue; }
            sources[i] = items[0];
        }

        // (2)–(6) theo từng itemId gốc (nhiều SKU có thể cùng một itemId — kiểm một lần).
        var itemIds = sources.Where(s => s is not null).Select(s => s!.Value).Distinct().ToList();
        var verdicts = await EvaluateAsync(cfg, itemIds, ct).ConfigureAwait(false);

        for (var i = 0; i < inputs.Count; i++)
        {
            if (rows[i] is not null) continue;
            var itemId = sources[i]!.Value;
            var sku = inputs[i].Sku!.Trim();
            var (meta, reason) = verdicts[itemId];
            rows[i] = reason is null && meta is not null
                ? new VideoPlanRow(inputs[i].ProductId?.DeepClone(), sku, VideoPlanRow.Ready, null, itemId, meta.Bytes + Mp4Md5Changer.TrailerBytes, meta.DurationSec)
                : Skip(inputs[i], sku, itemId, reason ?? VideoReasons.Partial);
        }
        return rows!;
    }

    private static VideoPlanRow Skip(VideoPlanInput input, string sku, long? itemId, string reason) =>
        new(input.ProductId?.DeepClone(), sku, VideoPlanRow.Skip, reason, itemId, null, null);

    // ── GET /api/video/file ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Chạy lại các kiểm (2)–(6) cho <paramref name="itemId"/>; đạt thì đọc mp4 vào bộ nhớ (≤ 30 MB), kiểm lại cỡ + MD5 của CHÍNH bộ đệm đó
    /// (file có thể bị thay giữa hai lần đọc) rồi thêm hộp <c>free</c> của (<paramref name="shopId"/>, <paramref name="itemId"/>). Không giữ file tạm.</summary>
    public async Task<VideoFileResult> PrepareFileAsync(long shopId, long itemId, CancellationToken ct)
    {
        var cfg = _settings();
        var verdicts = await EvaluateAsync(cfg, [itemId], ct).ConfigureAwait(false);
        var (meta, reason) = verdicts[itemId];
        if (reason is not null || meta is null) return new VideoFileResult(reason ?? VideoReasons.Partial, null);

        byte[] bytes;
        try { bytes = await File.ReadAllBytesAsync(cfg.VideoFileOf(itemId), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new VideoFileResult(VideoReasons.Partial, null); }
        if (bytes.Length != meta.Bytes || !Md5Matches(MD5.HashData(bytes), meta.Md5))
            return new VideoFileResult(VideoReasons.Partial, null);

        var content = Mp4Md5Changer.TryAppend(bytes, shopId, itemId);
        return content is null ? new VideoFileResult(VideoReasons.OddMp4, null) : new VideoFileResult(null, content);
    }

    // ── (2)–(6) ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Kết luận cho từng itemId: (meta, null) = đạt; (_, lý do) = bỏ qua. Mỗi id đều có mặt trong kết quả.</summary>
    private async Task<Dictionary<long, (VideoMeta? Meta, string? Reason)>> EvaluateAsync(LocalMediaSettings cfg, IReadOnlyList<long> itemIds,
        CancellationToken ct)
    {
        var result = new Dictionary<long, (VideoMeta?, string?)>();
        if (itemIds.Count == 0) return result;

        // (2)–(4): đọc file trên ổ — ngoài luồng gọi (tính MD5 vài chục MB × nhiều SP).
        await Task.Run(() =>
        {
            foreach (var id in itemIds)
            {
                ct.ThrowIfCancellationRequested();
                result[id] = CheckDisk(cfg, id);
            }
        }, ct).ConfigureAwait(false);

        // (5): một lần hỏi Hub cho mọi SP còn đạt. Hub lỗi → cả lô còn lại bỏ qua (không gắn video chưa xác minh).
        var candidates = itemIds.Where(id => result[id].Item2 is null).ToList();
        if (candidates.Count > 0)
        {
            var hub = await CheckHubAsync(candidates.Select(id => (id, result[id].Item1!)).ToList(), ct).ConfigureAwait(false);
            foreach (var (id, reason) in hub)
                if (reason is not null) result[id] = (null, reason);
        }

        // (6): hộp MP4 + cỡ sau khi thêm hộp đệm.
        var rest = itemIds.Where(id => result[id].Item2 is null).ToList();
        if (rest.Count > 0)
            await Task.Run(() =>
            {
                foreach (var id in rest)
                {
                    ct.ThrowIfCancellationRequested();
                    if (CheckBoxes(cfg, id, result[id].Item1!) is { } reason) result[id] = (null, reason);
                }
            }, ct).ConfigureAwait(false);
        return result;
    }

    private static (VideoMeta?, string?) CheckDisk(LocalMediaSettings cfg, long itemId)
    {
        // (2) Có .json thì dùng (kể cả khi còn .none.json — Harvest không để hai file cùng tồn tại, nhưng nếu có thì tin .json).
        var meta = VideoMeta.TryRead(cfg.VideoMetaOf(itemId), itemId);
        if (meta is null)
            return (null, VideoNone.TryRead(cfg, itemId) is { } none ? VideoReasons.FromNone(none) : VideoReasons.NotOnDisk);

        // (3)
        if (!meta.WithinShopeeLimits)
            return (null, string.IsNullOrWhiteSpace(meta.Reason) ? VideoReasons.OutOfLimits : meta.Reason);

        // (4) mp4 phải đúng cỡ + MD5 của json (thiếu / lệch = Harvest đang ghi dở hoặc cào lại).
        try
        {
            var path = cfg.VideoFileOf(itemId);
            if (!File.Exists(path) || new FileInfo(path).Length != meta.Bytes) return (null, VideoReasons.Partial);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length != meta.Bytes || !Md5Matches(MD5.HashData(fs), meta.Md5)) return (null, VideoReasons.Partial);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, VideoReasons.Partial);   // file đang bị khoá = đang ghi
        }
        return (meta, null);
    }

    private static bool Md5Matches(byte[] hash, string? expectedHex) =>
        string.Equals(Convert.ToHexString(hash), expectedHex?.Trim(), StringComparison.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<(long ItemId, string? Reason)>> CheckHubAsync(IReadOnlyList<(long ItemId, VideoMeta Meta)> items, CancellationToken ct)
    {
        IReadOnlyList<HarvestedItemData> data;
        try
        {
            data = await _fetchHub([.. items.Select(i => i.ItemId)], ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[video] không đọc được Hub: {ex.Message}");
            return [.. items.Select(i => (i.ItemId, (string?)VideoReasons.HubUnreadable))];
        }

        var byItem = new Dictionary<long, HarvestedItemData>();
        foreach (var d in data) byItem.TryAdd(d.ItemId, d);
        return [.. items.Select(i =>
        {
            // Mã video hiện tại của SP gốc: lấy như Harvest dựng HarvestMediaPlan (vid, không có thì video_id). SP chưa có trên Hub / JSON không dùng được → null.
            var current = byItem.TryGetValue(i.ItemId, out var d) ? CurrentVideoId(d) : null;
            var reason = LocalMediaIds.SameVideoId(i.Meta.ShopeeVideoId, current) switch
            {
                true => null,
                false => VideoReasons.DifferentVideo,
                null => VideoReasons.Unverifiable,
            };
            return (i.ItemId, reason);
        })];
    }

    private static string? CurrentVideoId(HarvestedItemData d) =>
        d.Raw.ValueKind == JsonValueKind.Object ? HarvestMediaPlan.FromJson(d.Raw.GetRawText())?.VideoId : null;

    private static string? CheckBoxes(LocalMediaSettings cfg, long itemId, VideoMeta meta)
    {
        try
        {
            using var fs = new FileStream(cfg.VideoFileOf(itemId), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Mp4Md5Changer.ReadTopBoxes(fs) is null) return VideoReasons.OddMp4;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VideoReasons.Partial;
        }
        return meta.Bytes + Mp4Md5Changer.TrailerBytes > ShopeeVideoLimits.MaxBytes ? VideoReasons.TooBig : null;
    }
}
