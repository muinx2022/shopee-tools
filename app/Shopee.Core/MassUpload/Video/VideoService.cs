using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.Infrastructure;
using Shopee.Core.MassUpload.Images;

namespace Shopee.Core.MassUpload.Video;

/// <summary>Lý do bỏ qua một SP khi gắn video (GĐ11a). Chữ hiện nguyên văn cho người đọc ở extension; extension KHÔNG so chuỗi.</summary>
public static class VideoReasons
{
    public const string NoSku = "không có SKU";
    public const string NotInLedger = "SKU không có trong sổ đã xuất lẫn dữ liệu SP trên Hub";
    public const string NotInConfiguredSource = "SKU không có trong nguồn gắn video đã chọn";
    public const string SourceUnreadable = "không đọc được nguồn SKU gắn video";
    public const string MultipleSources = "SKU ứng với nhiều SP gốc";
    public const string NotOnDisk = "chưa có video trên ổ";
    public const string OutOfLimits = "video ngoài giới hạn Shopee";
    public const string Partial = "video đang ghi dở / lệch";
    public const string DifferentVideo = "video trên ổ khác video hiện tại";
    public const string Unverifiable = "không xác minh được video";
    public const string HubUnreadable = "không đọc được Hub";
    public const string OddMp4 = "MP4 lạ, không đổi được MD5";
    public const string TooBig = "quá 30 MB";
    /// <summary>Kế hoạch quá lâu: video này chưa kịp hỏi Hub; hỏi lại sau vài giây (phần đã lấy được nằm trong bộ nhớ, không tải lại từ đầu).</summary>
    public const string HubFetching = "đang lấy từ Hub, thử lại";
    /// <summary>Ổ đĩa của máy xuất đầy khi ghi kho đệm video — lỗi của MÁY NÀY, không phải lỗi Hub.</summary>
    public const string CacheDiskFull = "ổ đĩa đầy, không lưu được video tải từ Hub";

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

/// <summary>Kết quả bước 1 của phục vụ file (<see cref="VideoService.ResolveFileAsync"/>): file mp4 đã kiểm xong nằm ở <see cref="Path"/> (ổ của máy cào, hoặc kho đệm nếu <see cref="FromHub"/>),
/// hoặc <see cref="Reason"/>. Bước 2 (<see cref="VideoService.ReadFileAsync"/>) mới đưa vào bộ nhớ.</summary>
public sealed record VideoFileTicket(string? Reason, VideoMeta? Meta, string? Path, bool FromHub)
{
    public bool Ready => Reason is null && Meta is not null && Path is not null;
}

/// <summary>
/// GĐ11a — nghiệp vụ phục vụ video cho extension: kế hoạch gắn (SKU → itemId gốc → video trên ổ, lý do bỏ qua) và file mp4 đã đổi MD5 theo shop.
/// Chỉ ĐỌC: sổ SKU đã xuất, file video của Harvest trên ổ, dữ liệu SP gốc trên Hub. Không ghi gì (ngoài kho đệm riêng bên dưới).
/// <para>Các kiểm, theo thứ tự — gặp lý do đầu tiên thì dừng: (1) SKU → itemId gốc; (2) có <c>&lt;itemId&gt;.json</c>? (không thì <c>.none.json</c> /
/// "chưa có video"); (3) <c>withinShopeeLimits</c>; (4) mp4 khớp <c>bytes</c> + <c>md5</c>; (5) khoá video khớp video hiện tại của SP gốc trên Hub;
/// (6) MP4 đổi MD5 được và sau khi thêm hộp đệm không quá 30 MB. File: chạy lại (2)–(6) cho itemId đó.</para>
/// <para><b>Nguồn Hub (tuỳ chọn, máy xuất không có ổ video của máy cào):</b> có <c>hubVideos</c> thì hỏi Hub khi bản cục bộ KHÔNG dùng được: không có (<see cref="VideoReasons.NotOnDisk"/>), <c>.none.json</c>,
/// hỏng / dở (<see cref="VideoReasons.Partial"/>) hoặc là của video khác video hiện tại (<see cref="VideoReasons.DifferentVideo"/>). Bản cục bộ HỢP LỆ luôn thắng. Tên video trên Hub GỒM MÃ NỘI DUNG
/// (<see cref="HubVideoFiles"/>); mỗi SP xét MỌI cặp hợp lệ, LỌC các cặp đúng mã video hiện hành (JSON Hub) trước, RỒI chọn cặp có <c>SavedAt</c> LỚN NHẤT (không theo Mtime; <c>SavedAt</c> là giờ tải xong nên không so khi khác video),
/// tải meta (nhớ theo tên — bất biến, meta rác cũng nhớ; song song <see cref="MetaParallelism"/>; trần 1 MB; ngân sách chung <see cref="DefaultPlanBudget"/> cho manifest + meta + đối chiếu), KHÔNG tải mp4, rồi qua đúng các luật cũ
/// (bản Hub không qua thì giữ kết luận cục bộ);
/// file mp4 tải về kho đệm RIÊNG (<c>cacheDir</c>, trần <see cref="CacheMaxBytes"/> áp cả trong phiên, không đụng thư mục video của Harvest, KHÔNG giữ cổng bộ nhớ của máy chủ video), kiểm cỡ + md5
/// theo meta VỪA tải, rồi thêm hộp đổi MD5 như cũ. Một lần lấy file có ngân sách chung <see cref="DefaultFileBudget"/>. <c>hubVideos</c> null → hành vi y như trước.</para>
/// </summary>
public sealed class VideoService
{
    /// <summary>Manifest Hub nhớ tối đa chừng này (một lượt kế hoạch hỏi cả trăm SP, không gọi lại từng SP).</summary>
    public static readonly TimeSpan ManifestTtl = TimeSpan.FromSeconds(60);
    public const int MetaParallelism = 4;
    /// <summary>Ngân sách của MỘT lần tra SKU trên Hub khi lập kế hoạch (cộng với <see cref="DefaultPlanBudget"/> của phần video vẫn &lt; 120 giây extension chờ): quá thì các SKU đó trả <see cref="VideoReasons.HubFetching"/>.</summary>
    public static readonly TimeSpan HubSkuLookupBudget = TimeSpan.FromSeconds(15);
    /// <summary>Ngân sách CHUNG của phần dùng Hub khi lập kế hoạch / kiểm một SP (manifest + meta + đối chiếu mã video): quá thì phần chưa xong trả <see cref="VideoReasons.HubFetching"/> —
    /// extension chờ 120 giây, không được để nó hết giờ.</summary>
    public static readonly TimeSpan DefaultPlanBudget = TimeSpan.FromSeconds(100);
    /// <summary>Ngân sách CHUNG của một lần <c>/api/video/file</c> (meta + chờ khe tải + tải mp4 + chờ cổng bộ nhớ): quá thì trả lý do thử lại (&lt; 120 giây extension chờ).</summary>
    public static readonly TimeSpan DefaultFileBudget = TimeSpan.FromSeconds(105);
    /// <summary>File đệm vừa dùng trong chừng này thì coi là "đang dùng" — không bị dọn để nhường chỗ.</summary>
    public static readonly TimeSpan InUseWindow = TimeSpan.FromMinutes(3);
    /// <summary>Số meta nhớ tối đa trong bộ nhớ (mỗi meta vài trăm byte).</summary>
    public const int MetaCacheMax = 5000;
    /// <summary>Số lượt tải mp4 từ Hub cùng lúc (ngoài cổng bộ nhớ của máy chủ video).</summary>
    public const int HubDownloadParallelism = 3;
    /// <summary>Dọn kho đệm: file không dùng quá chừng này thì xoá …</summary>
    public static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(14);
    /// <summary>… file tạm / .part dở dang quá chừng này thì xoá …</summary>
    public static readonly TimeSpan TempMaxAge = TimeSpan.FromDays(1);
    /// <summary>… và tổng kho đệm vượt chừng này thì xoá file cũ nhất trước.</summary>
    public const long CacheMaxBytes = 3L * 1024 * 1024 * 1024;

    private readonly UploadStore _store;
    private readonly Func<LocalMediaSettings> _settings;
    private readonly Func<IReadOnlyList<long>, CancellationToken, Task<IReadOnlyList<HarvestedItemData>>> _fetchHub;
    private readonly Action<string>? _log;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<ProductSkuRow>>>? _hubSkuLookup;
    private readonly Func<CancellationToken, Task<VideoSkuSourceState>>? _configuredSource;
    private readonly IHubVideoSource? _hubVideos;
    private readonly string? _cacheDir;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _planBudget;
    private readonly TimeSpan _fileBudget;
    private readonly long _cacheMaxBytes;
    private readonly SemaphoreSlim _manifestLock = new(1, 1);
    private HubIndex? _manifest;
    private DateTimeOffset _manifestAt;
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _downloadLocks = new();
    private readonly SemaphoreSlim _hubDownloads = new(HubDownloadParallelism, HubDownloadParallelism);

    /// <param name="store">Sổ SKU đã xuất (<c>exported_sku</c>).</param>
    /// <param name="settings">Thư mục video hiện hành (đọc lại mỗi lần gọi — user có thể vừa đổi).</param>
    /// <param name="fetchHub">Đọc SP gốc trên Hub theo itemId (app thật: <see cref="HubClient.GetHarvestedByItemsAsync"/>). Ném khi Hub lỗi.</param>
    /// <param name="hubVideos">Nguồn video trên Hub (null = chỉ ổ cục bộ, như trước).</param>
    /// <param name="cacheDir">Kho đệm mp4 tải từ Hub (null + có <paramref name="hubVideos"/> → <c>upload\video-cache</c> trong thư mục dữ liệu app).</param>
    /// <param name="planBudget">Ngân sách thời gian phần dùng Hub khi lập kế hoạch (mặc định <see cref="DefaultPlanBudget"/>).</param>
    /// <param name="fileBudget">Ngân sách thời gian một lần lấy file (mặc định <see cref="DefaultFileBudget"/>).</param>
    /// <param name="cacheMaxBytes">Trần kho đệm (mặc định <see cref="CacheMaxBytes"/>).</param>
    /// <param name="hubSkuLookup">Tra SKU → dòng Product Man trên Hub (app thật: <see cref="HubClient.FindProductsBySkusAsync"/>), CHỈ cho SKU không có trong sổ đã xuất cục bộ (sổ luôn thắng). Null = chỉ sổ như trước. Ném khi Hub lỗi.</param>
    /// <param name="configuredSource">Nguồn SKU cấu hình riêng trên màn Gắn video (Google Sheet / file .xlsx). Null hoặc trả <see cref="VideoSkuSourceState.Disabled"/> = giữ nguyên đường cũ 100%.</param>
    public VideoService(UploadStore store, Func<LocalMediaSettings> settings,
        Func<IReadOnlyList<long>, CancellationToken, Task<IReadOnlyList<HarvestedItemData>>> fetchHub, Action<string>? log = null,
        IHubVideoSource? hubVideos = null, string? cacheDir = null, Func<DateTimeOffset>? now = null, TimeSpan? planBudget = null,
        TimeSpan? fileBudget = null, long? cacheMaxBytes = null,
        Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<ProductSkuRow>>>? hubSkuLookup = null,
        Func<CancellationToken, Task<VideoSkuSourceState>>? configuredSource = null)
    {
        _hubSkuLookup = hubSkuLookup;
        _configuredSource = configuredSource;
        _store = store;
        _settings = settings;
        _fetchHub = fetchHub;
        _log = log;
        _hubVideos = hubVideos;
        _cacheDir = hubVideos is null ? null : cacheDir ?? DefaultCacheDir();
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _planBudget = planBudget ?? DefaultPlanBudget;
        _fileBudget = fileBudget ?? DefaultFileBudget;
        _cacheMaxBytes = cacheMaxBytes ?? CacheMaxBytes;
    }

    /// <summary>CHỈ cho test: thay việc đặt hạn cho các ngân sách (<c>CancelAfter</c>) — test tự huỷ đúng lúc (xác định) thay vì phụ thuộc đồng hồ thật / tải máy lúc chạy.</summary>
    internal Action<CancellationTokenSource, TimeSpan>? ArmBudgetForTest { get; set; }

    private void ArmBudget(CancellationTokenSource budget, TimeSpan span)
    {
        if (ArmBudgetForTest is { } hook) hook(budget, span);
        else budget.CancelAfter(span);
    }

    /// <summary>Ngân sách một lần lấy file — VideoServer dùng chung cho cả bước chờ cổng bộ nhớ. Máy KHÔNG có nguồn video Hub: không ngân sách (<see cref="Timeout.InfiniteTimeSpan"/>) — hành vi cũ, và không bao giờ
    /// trả <see cref="VideoReasons.HubFetching"/> ("đang lấy từ Hub") cho một máy không dùng Hub để lấy video.</summary>
    public TimeSpan FileBudget => _hubVideos is null ? Timeout.InfiniteTimeSpan : _fileBudget;

    /// <summary>Kho đệm mp4 của Product Man: <c>%APPDATA%\ShopeeBackend\Workspace\upload\video-cache</c>.</summary>
    public static string DefaultCacheDir() => Path.Combine(SuitePaths.WorkspaceModuleDir("upload"), "video-cache");

    private static string SkuKey(string sku) => sku.Trim().ToUpperInvariant();

    // ── POST /api/video/plan ──────────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<VideoPlanRow>> PlanAsync(long shopId, IReadOnlyList<VideoPlanInput> inputs, CancellationToken ct)
    {
        if (_configuredSource is not null)
        {
            var sourceState = await _configuredSource(ct).ConfigureAwait(false);
            if (sourceState.Kind == VideoSkuSourceKind.Failed)
                return PlanWhenSourceFailed(inputs);
            if (sourceState is { Kind: VideoSkuSourceKind.Active, Map: { } map })
                return await PlanWithConfiguredSourceAsync(shopId, inputs, map, ct).ConfigureAwait(false);
        }

        var cfg = _settings();

        // (1) SKU → itemId gốc. Sổ trước (chỉ dòng có shopee_shop_id = shopId, không ghép theo khoá shop của app); SKU trượt sổ thì tra Product Man trên Hub (mọi shop).
        var skus = inputs.Where(i => !string.IsNullOrWhiteSpace(i.Sku)).Select(i => SkuKey(i.Sku!)).Distinct(StringComparer.Ordinal).ToList();
        var ledger = skus.Count == 0
            ? []
            : await _store.FindExportedAsync([], shopId, skus, [], ct).ConfigureAwait(false);
        var itemsBySku = ledger.GroupBy(e => SkuKey(e.Sku), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ItemId).Distinct().ToList(), StringComparer.Ordinal);
        var (hubItems, hubFailure) = await ResolveViaHubAsync(skus.Where(s => !itemsBySku.ContainsKey(s)).ToList(), ct).ConfigureAwait(false);

        var sources = new long?[inputs.Count];
        var rows = new VideoPlanRow?[inputs.Count];
        for (var i = 0; i < inputs.Count; i++)
        {
            var sku = inputs[i].Sku?.Trim() ?? "";
            if (sku.Length == 0) { rows[i] = Skip(inputs[i], sku, null, VideoReasons.NoSku); continue; }
            if (!itemsBySku.TryGetValue(SkuKey(sku), out var items))
            {
                if (hubItems.TryGetValue(SkuKey(sku), out var viaHub)) items = viaHub;
                else { rows[i] = Skip(inputs[i], sku, null, hubFailure ?? VideoReasons.NotInLedger); continue; }
            }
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
            var (meta, reason, _) = verdicts[itemId];
            rows[i] = reason is null && meta is not null
                ? new VideoPlanRow(inputs[i].ProductId?.DeepClone(), sku, VideoPlanRow.Ready, null, itemId, meta.Bytes + Mp4Md5Changer.TrailerBytes, meta.DurationSec)
                : Skip(inputs[i], sku, itemId, reason ?? VideoReasons.Partial);
        }
        return rows!;
    }

    private static IReadOnlyList<VideoPlanRow> PlanWhenSourceFailed(IReadOnlyList<VideoPlanInput> inputs)
    {
        var rows = new VideoPlanRow[inputs.Count];
        for (var i = 0; i < inputs.Count; i++)
        {
            var sku = inputs[i].Sku?.Trim() ?? "";
            rows[i] = sku.Length == 0
                ? Skip(inputs[i], sku, null, VideoReasons.NoSku)
                : Skip(inputs[i], sku, null, VideoReasons.SourceUnreadable);
        }
        return rows;
    }

    private async Task<IReadOnlyList<VideoPlanRow>> PlanWithConfiguredSourceAsync(
        long shopId, IReadOnlyList<VideoPlanInput> inputs, VideoSourceMap map, CancellationToken ct)
    {
        var cfg = _settings();
        var rows = new VideoPlanRow?[inputs.Count];
        var groups = new Dictionary<string, (IReadOnlyList<long> Candidates, List<int> Indices)>(StringComparer.Ordinal);
        var allItemIds = new List<long>();
        var seenItemIds = new HashSet<long>();

        for (var i = 0; i < inputs.Count; i++)
        {
            var sku = inputs[i].Sku?.Trim() ?? "";
            if (sku.Length == 0)
            {
                rows[i] = Skip(inputs[i], sku, null, VideoReasons.NoSku);
                continue;
            }
            if (map.Resolve(sku) is not var (groupKey, candidateIds) || candidateIds.Count == 0)
            {
                rows[i] = Skip(inputs[i], sku, null, VideoReasons.NotInConfiguredSource);
                continue;
            }
            if (!groups.TryGetValue(groupKey, out var grp))
                groups[groupKey] = grp = (candidateIds, []);
            foreach (var id in candidateIds)
            {
                if (seenItemIds.Add(id))
                    allItemIds.Add(id);
            }
            grp.Indices.Add(i);
        }

        var verdicts = await EvaluateAsync(cfg, allItemIds, ct).ConfigureAwait(false);

        foreach (var (groupKey, (candidates, indices)) in groups)
        {
            var validIds = candidates.Where(id => verdicts[id] is { Reason: null, Meta: not null }).ToList();
            if (validIds.Count == 0)
            {
                long? chosenFailId;
                string failReason;
                if (candidates.Any(id => verdicts[id].Reason == VideoReasons.HubFetching))
                    (chosenFailId, failReason) = (null, VideoReasons.HubFetching);
                else if (candidates.Any(id => verdicts[id].Reason == VideoReasons.HubUnreadable))
                    (chosenFailId, failReason) = (null, VideoReasons.HubUnreadable);
                else
                {
                    var firstId = candidates[0];
                    (chosenFailId, failReason) = (firstId, verdicts[firstId].Reason ?? VideoReasons.Partial);
                }

                foreach (var idx in indices)
                    rows[idx] = Skip(inputs[idx], inputs[idx].Sku!.Trim(), chosenFailId, failReason);
                continue;
            }

            var orderedIndices = indices
                .OrderBy(idx => SkuKey(inputs[idx].Sku!), StringComparer.Ordinal)
                .ThenBy(idx => ProductIdSortKey(inputs[idx].ProductId), StringComparer.Ordinal)
                .ThenBy(idx => idx)
                .ToList();

            if (orderedIndices.Count == 1)
            {
                var idx = orderedIndices[0];
                var sku = inputs[idx].Sku!.Trim();
                var hashKey = string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"{shopId}:{groupKey}:{SkuKey(sku)}:{ProductIdSortKey(inputs[idx].ProductId)}");
                var pickIdx = (int)(StableHash32(hashKey) % (uint)validIds.Count);
                var chosenId = validIds[pickIdx];
                var meta = verdicts[chosenId].Meta!;
                rows[idx] = new VideoPlanRow(
                    inputs[idx].ProductId?.DeepClone(), sku, VideoPlanRow.Ready, null, chosenId,
                    meta.Bytes + Mp4Md5Changer.TrailerBytes, meta.DurationSec);
            }
            else
            {
                var offsetKey = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{shopId}:{groupKey}");
                var offset = (int)(StableHash32(offsetKey) % (uint)validIds.Count);
                for (var rank = 0; rank < orderedIndices.Count; rank++)
                {
                    var idx = orderedIndices[rank];
                    var sku = inputs[idx].Sku!.Trim();
                    var chosenId = validIds[(offset + rank) % validIds.Count];
                    var meta = verdicts[chosenId].Meta!;
                    rows[idx] = new VideoPlanRow(
                        inputs[idx].ProductId?.DeepClone(), sku, VideoPlanRow.Ready, null, chosenId,
                        meta.Bytes + Mp4Md5Changer.TrailerBytes, meta.DurationSec);
                }
            }
        }

        return rows!;
    }

    internal static string ProductIdSortKey(JsonNode? node)
    {
        if (node is null) return "";
        if (node is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return s.Trim();
            if (v.TryGetValue<long>(out var l)) return l.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (v.TryGetValue<int>(out var i)) return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (v.TryGetValue<ulong>(out var ul)) return ul.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (v.TryGetValue<uint>(out var ui)) return ui.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (v.TryGetValue<decimal>(out var dec)) return dec.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (v.TryGetValue<double>(out var d)) return d.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return node.ToJsonString().Trim('"').Trim();
    }

    /// <summary>Băm FNV-1a 32-bit trên UTF-8 (tất định xuyên tiến trình — không phụ thuộc seed ngẫu nhiên của <see cref="string.GetHashCode()"/>).</summary>
    internal static uint StableHash32(string text)
    {
        const uint offsetBasis = 2166136261u;
        const uint prime = 16777619u;
        var hash = offsetBasis;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= prime;
        }
        return hash;
    }

    /// <summary>SKU trượt sổ → tra Product Man trên Hub MỘT lần (mọi shop, mọi sheet: cùng catalog nên cùng SKU = cùng SP gốc). Trả theo khoá SKU: các itemId gốc khác nhau của SKU
    /// (link → <see cref="HarvestSource.ItemIdOfKey"/> như exporter; link không ra id thì cột item_id; không ra gì thì bỏ dòng). SKU không có dòng nào KHÔNG có mặt trong kết quả (→ <see cref="VideoReasons.NotInLedger"/>).
    /// Hub lỗi / quá <see cref="HubSkuLookupBudget"/>: <c>Failure</c> = lý do chung cho mọi SKU trượt sổ (<see cref="VideoReasons.HubUnreadable"/> / <see cref="VideoReasons.HubFetching"/>); KHÔNG ném (trừ khi bị huỷ).</summary>
    private async Task<(Dictionary<string, List<long>> Items, string? Failure)> ResolveViaHubAsync(IReadOnlyList<string> missing, CancellationToken ct)
    {
        var result = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        if (_hubSkuLookup is null || missing.Count == 0) return (result, null);
        string? failure = null;
        IReadOnlyList<ProductSkuRow> found = [];
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ArmBudget(budget, HubSkuLookupBudget);
        try { found = await _hubSkuLookup(missing, budget.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log?.Invoke($"[video] tra {missing.Count} SKU trên Hub quá {HubSkuLookupBudget.TotalSeconds:0} giây — trả lý do thử lại.");
            failure = VideoReasons.HubFetching;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.Invoke($"[video] không tra được {missing.Count} SKU trên Hub: {ex.Message}");
            failure = VideoReasons.HubUnreadable;
        }
        if (failure is not null) return (result, failure);
        foreach (var row in found ?? [])
        {
            var id = HarvestSource.ItemIdOfKey(HarvestItemKey.FromLink(row.Link))
                     ?? (long.TryParse((row.ItemId ?? "").Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : (long?)null);
            if (id is not { } itemId) continue;
            var key = SkuKey(row.Sku ?? "");
            if (key.Length == 0) continue;
            if (!result.TryGetValue(key, out var ids)) result[key] = ids = [];
            if (!ids.Contains(itemId)) ids.Add(itemId);
        }
        return (result, null);
    }

    private static VideoPlanRow Skip(VideoPlanInput input, string sku, long? itemId, string reason) =>
        new(input.ProductId?.DeepClone(), sku, VideoPlanRow.Skip, reason, itemId, null, null);

    // ── GET /api/video/file ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Chạy lại các kiểm (2)–(6) cho <paramref name="itemId"/>; đạt thì đọc mp4 vào bộ nhớ (≤ 30 MB), kiểm lại cỡ + MD5 của CHÍNH bộ đệm đó
    /// (file có thể bị thay giữa hai lần đọc) rồi thêm hộp <c>free</c> của (<paramref name="shopId"/>, <paramref name="itemId"/>). Không giữ file tạm.
    /// Gộp <see cref="ResolveFileAsync"/> + <see cref="ReadFileAsync"/> (VideoServer gọi riêng hai bước để chỉ giữ cổng bộ nhớ ở bước đọc).</summary>
    public async Task<VideoFileResult> PrepareFileAsync(long shopId, long itemId, CancellationToken ct, string? productId = null)
    {
        var ticket = await ResolveFileAsync(itemId, ct).ConfigureAwait(false);
        return await ReadFileAsync(ticket, shopId, itemId, ct, productId).ConfigureAwait(false);
    }

    /// <summary>Bước 1 (KHÔNG giữ cổng bộ nhớ của máy chủ): các kiểm (2)–(6); SP lấy từ Hub thì tải mp4 về kho đệm (có trần + hạn không byte mới + hạn tổng — một lượt tải Hub treo
    /// không được chặn việc phục vụ SP có file cục bộ). Không đưa cả file vào bộ nhớ. TOÀN BỘ bước này (meta + chờ khe tải + tải mp4) có ngân sách chung <see cref="DefaultFileBudget"/>
    /// (&lt; 120 giây extension chờ): quá thì trả <see cref="VideoReasons.HubFetching"/> (lý do thử lại), không để extension hết giờ.</summary>
    public async Task<VideoFileTicket> ResolveFileAsync(long itemId, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_hubVideos is not null) ArmBudget(budget, _fileBudget);
        var token = budget.Token;
        try
        {
            var cfg = _settings();
            var verdicts = await EvaluateAsync(cfg, [itemId], token).ConfigureAwait(false);
            var (meta, reason, fromHub) = verdicts[itemId];
            if (reason is not null || meta is null) return new VideoFileTicket(reason ?? VideoReasons.Partial, null, null, false);
            if (!fromHub) return new VideoFileTicket(null, meta, cfg.VideoFileOf(itemId), false);
            var (cachePath, failure) = await EnsureCachedAsync(itemId, meta, token).ConfigureAwait(false);
            return failure is not null ? new VideoFileTicket(failure, null, null, true) : new VideoFileTicket(null, meta, cachePath, true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log?.Invoke($"[video] lấy video SP {itemId} quá {_fileBudget.TotalSeconds:0} giây — trả lý do thử lại.");
            return new VideoFileTicket(VideoReasons.HubFetching, null, null, true);
        }
    }

    /// <summary>Bước 2 (VideoServer giữ cổng bộ nhớ): đọc mp4 của <paramref name="ticket"/> vào bộ nhớ, kiểm lại cỡ + MD5 của CHÍNH bộ đệm đó rồi thêm hộp đổi MD5 theo shop (+ <paramref name="productId"/> nếu có).</summary>
    public async Task<VideoFileResult> ReadFileAsync(VideoFileTicket ticket, long shopId, long itemId, CancellationToken ct, string? productId = null)
    {
        if (!ticket.Ready) return new VideoFileResult(ticket.Reason ?? VideoReasons.Partial, null);
        var meta = ticket.Meta!;
        byte[] bytes;
        try { bytes = await File.ReadAllBytesAsync(ticket.Path!, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new VideoFileResult(VideoReasons.Partial, null); }
        if (bytes.Length != meta.Bytes || !Md5Matches(MD5.HashData(bytes), meta.Md5))
        {
            if (ticket.FromHub) TryDeleteFile(ticket.Path!);   // bản đệm hỏng: lần sau tải lại
            return new VideoFileResult(VideoReasons.Partial, null);
        }
        if (ticket.FromHub) TryTouch(ticket.Path!);

        var content = Mp4Md5Changer.TryAppend(bytes, shopId, itemId, productId);
        return content is null ? new VideoFileResult(VideoReasons.OddMp4, null) : new VideoFileResult(null, content);
    }

    // ── (2)–(6) ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Kết luận cho từng itemId: (meta, null) = đạt; (_, lý do) = bỏ qua. Mỗi id đều có mặt trong kết quả. <c>FromHub</c> = meta lấy từ Hub (file mp4 chưa ở máy).
    /// <para>Bản cục bộ HỢP LỆ luôn thắng (đường cũ nguyên vẹn, không hỏi Hub). Hỏi Hub chỉ khi kết luận cục bộ là "không có" (<see cref="VideoReasons.NotOnDisk"/>), <c>.none.json</c>, bản cục bộ hỏng /
    /// dở (<see cref="VideoReasons.Partial"/>) hoặc bản cục bộ là của video KHÁC video hiện tại (<see cref="VideoReasons.DifferentVideo"/>). Với mỗi SP: LỌC các cặp hợp lệ trên Hub theo mã video hiện hành của SP gốc
    /// (JSON Hub) TRƯỚC, RỒI mới chọn bản có <c>SavedAt</c> lớn nhất trong số còn lại (<c>SavedAt</c> là giờ TẢI XONG — hai máy cào hai video khác nhau thì bản video cũ có thể tải xong muộn hơn), rồi qua
    /// các kiểm còn lại (giới hạn Shopee, mp4 đủ cỡ). Không cặp nào đúng video hiện hành / không qua kiểm thì: SP chưa từng có bản cục bộ ("không có") nhận lý do của phía Hub; SP có kết luận cục bộ
    /// (<c>.none.json</c> / <see cref="VideoReasons.Partial"/> / <see cref="VideoReasons.DifferentVideo"/>) GIỮ NGUYÊN kết luận cục bộ. Không ghi / xoá gì trong thư mục video của Harvest.</para>
    /// <para>Phần dùng Hub (manifest + meta + đối chiếu mã video) có ngân sách chung <see cref="_planBudget"/> (CHỈ khi có nguồn video Hub — máy không có nguồn Hub không bao giờ nhận
    /// <see cref="VideoReasons.HubFetching"/>): quá hạn thì phần chưa kịp xác minh trả <see cref="VideoReasons.HubFetching"/>.</para></summary>
    private async Task<Dictionary<long, (VideoMeta? Meta, string? Reason, bool FromHub)>> EvaluateAsync(LocalMediaSettings cfg, IReadOnlyList<long> itemIds,
        CancellationToken ct)
    {
        var result = new Dictionary<long, (VideoMeta?, string?, bool)>();
        if (itemIds.Count == 0) return result;

        // (2)–(4): đọc file trên ổ — ngoài luồng gọi (tính MD5 vài chục MB × nhiều SP).
        var askHub = new List<long>();
        var local = new Dictionary<long, string?>();   // kết luận CỤC BỘ gốc (lý do; null = bản cục bộ hợp lệ)
        await Task.Run(() =>
        {
            foreach (var id in itemIds)
            {
                ct.ThrowIfCancellationRequested();
                var (meta, reason, ask) = CheckDisk(cfg, id);
                result[id] = (meta, reason, false);
                local[id] = reason;
                if (ask) askHub.Add(id);
            }
        }, ct).ConfigureAwait(false);

        var settled = new HashSet<long>();    // SP đã có kết luận cuối từ phần Hub
        var verified = new HashSet<long>();   // SP đã qua (5) với bản đang giữ
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_hubVideos is not null) ArmBudget(budget, _planBudget);   // không có nguồn Hub = hành vi cũ, không ngân sách "đang lấy từ Hub"
        try
        {
            // Nguồn Hub: SP không có bản cục bộ dùng được (không có / .none.json / hỏng-dở) — các cặp hợp lệ trên Hub.
            var plan = new Dictionary<long, HubPick>();
            if (_hubVideos is not null && askHub.Count > 0) plan = await HubPlanAsync(askHub, budget.Token, ct).ConfigureAwait(false);

            // (5): MỘT lần hỏi Hub mã video hiện hành cho mọi SP cần đối chiếu: bản cục bộ hợp lệ + SP có cặp trên Hub để xét. Hub lỗi → các SP đó bỏ qua (không gắn video chưa xác minh).
            var toCheck = itemIds.Where(id => result[id].Item2 is null || (plan.TryGetValue(id, out var p) && p.Candidates.Count > 0)).ToList();
            Dictionary<long, string?>? current = toCheck.Count == 0 ? [] : await CurrentVideoIdsAsync(toCheck, budget.Token).ConfigureAwait(false);

            foreach (var id in askHub)
            {
                if (!plan.TryGetValue(id, out var pick)) continue;   // không có nguồn Hub
                settled.Add(id);
                if (pick.Candidates.Count == 0)
                {
                    // Hub không có / chưa đủ / không đọc được: SP chưa từng có bản cục bộ nhận lý do của Hub; .none.json / hỏng-dở giữ kết luận cục bộ.
                    if (local[id] == VideoReasons.NotOnDisk) result[id] = (null, pick.Reason, false);
                    continue;
                }
                if (current is null)
                {
                    // Không đọc được JSON Hub (mã video hiện hành): như nhánh lỗi manifest — SP chưa từng có bản cục bộ nhận lý do "không đọc được Hub"; .none.json / hỏng-dở giữ kết luận cục bộ.
                    if (local[id] == VideoReasons.NotOnDisk) result[id] = (null, VideoReasons.HubUnreadable, false);
                    continue;
                }
                var (chosen, why) = ChooseHub(pick, current.GetValueOrDefault(id));
                if (chosen is { Reason: null } ok) { result[id] = (ok.Meta, null, true); verified.Add(id); }
                else if (local[id] == VideoReasons.NotOnDisk) result[id] = (null, chosen?.Reason ?? why, false);
                // còn lại (.none.json / hỏng-dở): bản Hub trượt kiểm → giữ nguyên kết luận cục bộ
            }

            var localValid = itemIds.Where(id => result[id].Item2 is null && !result[id].Item3).ToList();
            var retry = new List<long>();
            foreach (var id in localValid)
            {
                if (current is null) { result[id] = (null, VideoReasons.HubUnreadable, false); continue; }
                switch (LocalMediaIds.SameVideoId(result[id].Item1!.ShopeeVideoId, current.GetValueOrDefault(id)))
                {
                    case true: verified.Add(id); break;
                    case false:
                        // Bản cục bộ là của video KHÁC video hiện tại: thử các cặp trên Hub (nếu có cặp đúng video hiện tại thì dùng).
                        if (_hubVideos is not null) retry.Add(id); else result[id] = (null, VideoReasons.DifferentVideo, false);
                        break;
                    default: result[id] = (null, VideoReasons.Unverifiable, false); break;
                }
            }
            if (retry.Count > 0)
            {
                var plan2 = await HubPlanAsync(retry, budget.Token, ct).ConfigureAwait(false);
                foreach (var id in retry)
                {
                    if (plan2.TryGetValue(id, out var pick) && pick.Candidates.Count > 0 && ChooseHub(pick, current!.GetValueOrDefault(id)).Pick is { Reason: null } ok)
                    {
                        result[id] = (ok.Meta, null, true);
                        verified.Add(id);
                    }
                    else result[id] = (null, VideoReasons.DifferentVideo, false);   // Hub cũng không có bản đúng video hiện tại: giữ kết luận cục bộ
                }
            }
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            _log?.Invoke($"[video] đối chiếu với Hub quá {_planBudget.TotalSeconds:0} giây — phần chưa xác minh trả lại \"{VideoReasons.HubFetching}\".");
            foreach (var id in itemIds)
            {
                var (meta, reason, _) = result[id];
                if (reason is null && meta is not null && !verified.Contains(id)) result[id] = (null, VideoReasons.HubFetching, false);
                else if (reason == VideoReasons.NotOnDisk && askHub.Contains(id) && !settled.Contains(id)) result[id] = (null, VideoReasons.HubFetching, false);
            }
        }

        // (6): hộp MP4 + cỡ sau khi thêm hộp đệm. SP lấy từ Hub: chưa có file để đọc hộp — chỉ kiểm cỡ ở đây, hộp MP4 kiểm lúc tải file (EnsureCachedAsync).
        var rest = itemIds.Where(id => result[id].Item2 is null).ToList();
        if (rest.Count > 0)
            await Task.Run(() =>
            {
                foreach (var id in rest)
                {
                    ct.ThrowIfCancellationRequested();
                    var (meta, _, fromHub) = result[id];
                    var reason = fromHub ? CheckSize(meta!) : CheckBoxes(cfg, id, meta!);
                    if (reason is not null) result[id] = (null, reason, false);
                }
            }, ct).ConfigureAwait(false);
        return result;
    }

    // ── Nguồn Hub (B3) ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Manifest Hub đã đánh chỉ mục: theo tên + các meta của Harvest theo itemId.</summary>
    private sealed class HubIndex(Dictionary<string, FileManifestEntry> byName, Dictionary<long, List<(FileManifestEntry Entry, HarvestVideoName Name)>> metasByItem)
    {
        public Dictionary<string, FileManifestEntry> ByName { get; } = byName;
        public Dictionary<long, List<(FileManifestEntry Entry, HarvestVideoName Name)>> MetasByItem { get; } = metasByItem;
    }

    /// <summary>Meta đã kiểm khớp tên (SHA meta, itemId, md5) — tên bất biến nên nhớ theo tên được mãi (trần <see cref="MetaCacheMax"/>).</summary>
    private readonly ConcurrentDictionary<string, VideoMeta> _metaCache = new(StringComparer.Ordinal);

    /// <summary>Meta RÁC đã gặp trong phiên (sai tên / sai itemId / sai cỡ / quá lớn): nhớ theo (tên, cỡ, hash, mtime) để mỗi lần lập kế hoạch không tải lại một file rác. Meta đổi nội dung (hash / mtime khác)
    /// thì khoá khác → được kiểm lại. Meta không đọc được vì mạng KHÔNG nhớ (lần sau thử lại).</summary>
    private readonly ConcurrentDictionary<string, byte> _badMetas = new(StringComparer.Ordinal);

    private static string BadKey(FileManifestEntry e) => $"{e.Name}|{e.Size}|{e.Hash}|{e.Mtime.UtcTicks}";

    /// <summary>Trần số meta nhớ (mặc định <see cref="MetaCacheMax"/>); test hạ thấp để kiểm.</summary>
    internal int MetaCacheLimit { get; set; } = MetaCacheMax;

    internal int MetaCacheCount => _metaCache.Count;

    /// <summary>Kết quả tải một meta từ Hub: dùng được / Hub không có (vừa bị dọn) / rác (sai dạng, sai tên, sai itemId, quá lớn) / không đọc được (mạng, Hub lỗi).</summary>
    private readonly record struct MetaFetch(VideoMeta? Meta, bool Gone, bool Bad, bool Unreadable);

    /// <summary>Một cặp hợp lệ của một SP trên Hub: meta + <see cref="Reason"/> (null = qua các kiểm không cần tải mp4: giới hạn Shopee, mp4 có đủ cỡ).</summary>
    private readonly record struct HubCandidate(VideoMeta Meta, string? Reason);

    /// <summary>Các cặp hợp lệ của một SP, xếp theo <c>SavedAt</c> GIẢM dần (hoà thì Mtime, rồi tên). Không có cặp nào thì <see cref="Reason"/> là lý do (không có / đẩy dở / đang lấy / không đọc được).</summary>
    private sealed record HubPick(IReadOnlyList<HubCandidate> Candidates, string? Reason);

    /// <summary>Chọn trong các cặp của Hub bản ĐÚNG video hiện hành (<paramref name="currentVideoId"/>) có <c>SavedAt</c> lớn nhất — lọc theo mã video TRƯỚC, xếp theo SavedAt sau. Không cặp nào đúng:
    /// <see cref="VideoReasons.DifferentVideo"/> nếu có cặp chứng minh được là video khác, không thì <see cref="VideoReasons.Unverifiable"/>.</summary>
    private static (HubCandidate? Pick, string? Reason) ChooseHub(HubPick pick, string? currentVideoId)
    {
        var anyDifferent = false;
        foreach (var c in pick.Candidates)
        {
            switch (LocalMediaIds.SameVideoId(c.Meta.ShopeeVideoId, currentVideoId))
            {
                case true: return (c, c.Reason);
                case false: anyDifferent = true; break;
            }
        }
        return (null, anyDifferent ? VideoReasons.DifferentVideo : VideoReasons.Unverifiable);
    }

    /// <summary>Kế hoạch cho các SP chưa có bản cục bộ dùng được: mỗi SP xét MỌI cặp hợp lệ trên Hub (meta + mp4 cùng md5 có mặt trong manifest — không giới hạn số cặp: bản đúng video hiện hành có thể là bản cũ nhất theo Mtime),
    /// tải meta (nhớ theo tên — bất biến; meta rác cũng nhớ; song song <see cref="MetaParallelism"/>; trần <see cref="HubVideoFiles.MetaMaxBytes"/>) rồi trả các cặp xếp theo <c>SavedAt</c> giảm dần
    /// (<see cref="ChooseHub"/> lọc theo mã video hiện hành rồi lấy bản đầu). KHÔNG tải mp4. Không có trên Hub → <see cref="VideoReasons.NotOnDisk"/>; Hub lỗi / không đọc được một meta → <see cref="VideoReasons.HubUnreadable"/>
    /// (không báo nhầm là "chưa có video", và không đưa bản cũ khi bản có thể mới nhất chưa đọc được); quá ngân sách (<paramref name="budgetCt"/>) thì trả phần đã có, phần còn lại <see cref="VideoReasons.HubFetching"/>
    /// (lần sau không tải lại từ đầu — meta đã tải nằm trong bộ nhớ). <paramref name="ct"/> = token của người gọi (huỷ thật thì ném).</summary>
    private async Task<Dictionary<long, HubPick>> HubPlanAsync(IReadOnlyList<long> itemIds, CancellationToken budgetCt, CancellationToken ct)
    {
        var res = new Dictionary<long, HubPick>();
        static HubPick Fail(string reason) => new([], reason);
        HubIndex index;
        try { index = await GetManifestAsync(budgetCt).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            _log?.Invoke($"[video] lấy danh sách video trên Hub quá {_planBudget.TotalSeconds:0} giây — thử lại sau.");
            return itemIds.ToDictionary(id => id, _ => Fail(VideoReasons.HubFetching));
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[video] không đọc được danh sách video trên Hub ({ex.GetType().Name}).");
            return itemIds.ToDictionary(id => id, _ => Fail(VideoReasons.HubUnreadable));
        }

        var cands = new Dictionary<long, List<(FileManifestEntry Entry, HarvestVideoName Name)>>();
        var todo = new List<(long Id, FileManifestEntry Entry, HarvestVideoName Name)>();
        foreach (var id in itemIds)
        {
            if (!index.MetasByItem.TryGetValue(id, out var metas) || metas.Count == 0) { res[id] = Fail(VideoReasons.NotOnDisk); continue; }   // Hub không có video của SP này
            // Cặp hợp lệ = meta mà mp4 cùng md5 đã có đủ trên Hub; có meta mà không meta nào đủ mp4 = máy cào đang đẩy dở.
            var pairs = metas.Where(m => index.ByName.ContainsKey(HubVideoFiles.Mp4Name(id, m.Name.Md5))).ToList();
            if (pairs.Count == 0) { res[id] = Fail(VideoReasons.Partial); continue; }
            cands[id] = pairs;
            foreach (var p in pairs)
                if (!_metaCache.ContainsKey(p.Entry.Name) && !_badMetas.ContainsKey(BadKey(p.Entry))) todo.Add((id, p.Entry, p.Name));
        }

        var fetched = new ConcurrentDictionary<string, MetaFetch>(StringComparer.Ordinal);
        try
        {
            await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = MetaParallelism, CancellationToken = budgetCt }, async (t, token) =>
            {
                fetched[t.Entry.Name] = await HubMetaOfAsync(t.Id, t.Entry, t.Name, token).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log?.Invoke($"[video] lấy meta video từ Hub quá {_planBudget.TotalSeconds:0} giây — trả phần đã có, phần còn lại lấy tiếp ở lần sau.");
        }

        foreach (var (id, pairs) in cands)
        {
            var valid = new List<(FileManifestEntry Entry, VideoMeta Meta)>();
            bool missing = false, unreadable = false, allGone = true;
            foreach (var p in pairs)
            {
                if (_metaCache.TryGetValue(p.Entry.Name, out var cached)) { valid.Add((p.Entry, cached)); allGone = false; continue; }
                if (_badMetas.ContainsKey(BadKey(p.Entry))) { allGone = false; continue; }   // rác đã biết
                if (!fetched.TryGetValue(p.Entry.Name, out var f)) { missing = true; continue; }
                if (f.Meta is not null) { valid.Add((p.Entry, f.Meta)); allGone = false; }
                else if (f.Unreadable) { unreadable = true; allGone = false; }
                else if (f.Bad) allGone = false;
            }
            if (missing) { res[id] = Fail(VideoReasons.HubFetching); continue; }   // chưa kịp tải hết meta của SP này: một bản chưa đọc có thể là bản đúng / mới nhất
            if (unreadable || valid.Count == 0) { res[id] = Fail(allGone ? VideoReasons.NotOnDisk : VideoReasons.HubUnreadable); continue; }
            // Xếp theo SavedAt GIẢM dần (hoà thì Mtime, rồi tên); việc LỌC theo mã video hiện hành làm ở ChooseHub, TRƯỚC khi lấy bản đầu.
            var ordered = valid.OrderByDescending(v => HubVideoFiles.ParseSavedAt(v.Meta.SavedAt) ?? DateTimeOffset.MinValue)
                .ThenByDescending(v => v.Entry.Mtime).ThenByDescending(v => v.Entry.Name, StringComparer.Ordinal)
                .Select(v => new HubCandidate(v.Meta, JudgeHubMeta(id, v.Meta, index))).ToList();
            res[id] = new HubPick(ordered, null);
        }
        foreach (var id in itemIds)
            if (!res.ContainsKey(id)) res[id] = Fail(VideoReasons.HubFetching);
        return res;
    }

    private void MarkBad(FileManifestEntry entry)
    {
        if (_badMetas.Count >= MetaCacheLimit) _badMetas.Clear();
        _badMetas[BadKey(entry)] = 0;
    }

    private async Task<MetaFetch> HubMetaOfAsync(long itemId, FileManifestEntry entry, HarvestVideoName name, CancellationToken ct)
    {
        byte[]? bytes;
        try { bytes = await _hubVideos!.DownloadAsync(entry.Name, HubVideoFiles.MetaMaxBytes, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (InvalidDataException)
        {
            _log?.Invoke($"[video] meta video SP {itemId} trên Hub quá lớn — bỏ qua.");
            MarkBad(entry);
            return new MetaFetch(null, false, true, false);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[video] không tải được meta video SP {itemId} từ Hub ({ex.GetType().Name}).");
            return new MetaFetch(null, false, false, true);
        }
        if (bytes is null) return new MetaFetch(null, true, false, false);   // manifest có mà tải 404: vừa bị dọn

        // Meta từ Hub là dữ liệu NGOÀI: tên phải khớp nội dung (SHA meta), rồi đúng itemId + md5 trùng tên + cỡ trong 1..30 MB trước khi dùng (cùng luật với máy cào so bản).
        var meta = HubVideoFiles.ParseHubMeta(itemId, name, bytes);
        if (meta is null)
        {
            _log?.Invoke($"[video] meta video SP {itemId} trên Hub sai (tên không khớp nội dung / itemId / cỡ / md5) — bỏ qua.");
            MarkBad(entry);
            return new MetaFetch(null, false, true, false);
        }
        if (_metaCache.Count >= MetaCacheLimit) _metaCache.Clear();
        _metaCache[entry.Name] = meta;
        return new MetaFetch(meta, false, false, false);
    }

    /// <summary>(3) + phần (4) kiểm được mà không tải mp4: Hub phải có mp4 đúng cỡ như meta (thiếu / lệch = máy cào đang đẩy dở hoặc đã bị dọn). null = đạt, không thì lý do.</summary>
    private static string? JudgeHubMeta(long itemId, VideoMeta meta, HubIndex index)
    {
        if (!meta.WithinShopeeLimits) return string.IsNullOrWhiteSpace(meta.Reason) ? VideoReasons.OutOfLimits : meta.Reason;
        if (!index.ByName.TryGetValue(HubVideoFiles.Mp4Name(itemId, meta.Md5), out var mp4) || mp4.Size != meta.Bytes) return VideoReasons.Partial;
        return null;
    }

    private async Task<HubIndex> GetManifestAsync(CancellationToken ct)
    {
        await _manifestLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_manifest is not null && _now() - _manifestAt < ManifestTtl) return _manifest;
            var list = await _hubVideos!.ManifestAsync(ct).ConfigureAwait(false);
            var byName = new Dictionary<string, FileManifestEntry>(StringComparer.Ordinal);
            var metas = new Dictionary<long, List<(FileManifestEntry, HarvestVideoName)>>();
            foreach (var e in list)
            {
                byName[e.Name] = e;
                if (HubVideoFiles.TryParse(e.Name, out var parsed) && parsed.IsMeta)
                {
                    if (!metas.TryGetValue(parsed.ItemId, out var l)) metas[parsed.ItemId] = l = [];
                    l.Add((e, parsed));
                }
            }
            _manifest = new HubIndex(byName, metas);
            _manifestAt = _now();
            return _manifest;
        }
        finally { _manifestLock.Release(); }
    }

    /// <summary>Đảm bảo mp4 của SP (theo meta VỪA kiểm) có trong kho đệm đúng cỡ + md5 + hộp MP4: đã có bản đúng thì không tải lại; không thì tải qua file tạm riêng (trần 30 MB cắt giữa luồng,
    /// hạn không byte mới, hạn tổng — <see cref="IHubVideoSource.DownloadToFileAsync"/>). Lệch → <see cref="VideoReasons.Partial"/> + xoá bản tạm. Hai yêu cầu cùng itemId không tải chồng (đợi nhau,
    /// yêu cầu sau dùng bản đệm); tối đa <see cref="HubDownloadParallelism"/> lượt tải Hub cùng lúc. Trước khi tải: dọn bản cũ nhất KHÔNG đang dùng để tổng kho không vượt trần (<see cref="CacheMaxBytes"/>).
    /// Ổ đầy khi ghi → <see cref="VideoReasons.CacheDiskFull"/> (không báo nhầm "không đọc được Hub"). KHÔNG giữ cổng bộ nhớ của máy chủ video.</summary>
    private async Task<(string? Path, string? Failure)> EnsureCachedAsync(long itemId, VideoMeta meta, CancellationToken ct)
    {
        var path = CachePath(itemId, meta.Md5);
        var gate = _downloadLocks.GetOrAdd(itemId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await CachedFileIsGoodAsync(path, meta, ct).ConfigureAwait(false)) return (path, null);
            Directory.CreateDirectory(_cacheDir!);
            MakeRoomInCache(meta.Bytes, path);
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await _hubDownloads.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    bool got;
                    try { got = await _hubVideos!.DownloadToFileAsync(HubVideoFiles.Mp4Name(itemId, meta.Md5), tmp, ShopeeVideoLimits.MaxBytes, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (InvalidDataException)
                    {
                        _log?.Invoke($"[video] video SP {itemId} trên Hub lớn hơn khai báo — bỏ.");
                        return (null, VideoReasons.Partial);
                    }
                    catch (Exception ex) when (IsDiskFull(ex))
                    {
                        _log?.Invoke($"[video] ổ đĩa đầy, không lưu được video SP {itemId} vào kho đệm.");
                        return (null, VideoReasons.CacheDiskFull);
                    }
                    catch (Exception ex)
                    {
                        _log?.Invoke($"[video] không tải được video SP {itemId} từ Hub ({ex.GetType().Name}).");
                        return (null, VideoReasons.HubUnreadable);
                    }
                    if (!got) return (null, VideoReasons.Partial);   // manifest có mà tải 404: vừa bị dọn
                }
                finally { _hubDownloads.Release(); }

                if (!await FileMatchesAsync(tmp, meta, ct).ConfigureAwait(false)) return (null, VideoReasons.Partial);
                using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read))
                    if (Mp4Md5Changer.ReadTopBoxes(fs) is null) return (null, VideoReasons.OddMp4);
                LocalMediaIo.MoveOver(tmp, path);
                return (path, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log?.Invoke($"[video] lỗi ghi kho đệm video SP {itemId}: {ex.GetType().Name}.");
                return (null, VideoReasons.Partial);
            }
            finally { TryDeleteFile(tmp); }
        }
        finally { gate.Release(); }
    }

    /// <summary>ERROR_DISK_FULL (0x70) / ERROR_HANDLE_DISK_FULL (0x27), kể cả khi bọc trong ngoại lệ khác.</summary>
    private static bool IsDiskFull(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is IOException io && (io.HResult & 0xFFFF) is 0x70 or 0x27) return true;
        return false;
    }

    /// <summary>Trần kho đệm áp cả TRONG phiên: trước khi tải thêm <paramref name="incoming"/> byte mà tổng kho (kể cả file tạm đang tải) sẽ vượt trần thì xoá bản cũ nhất (giờ sửa) cho tới khi đủ chỗ.
    /// KHÔNG xoá file tạm, bản của chính itemId đang tải (<paramref name="keepPath"/>), hay bản vừa dùng trong <see cref="InUseWindow"/> (có thể đang được gửi cho extension). Không ném.</summary>
    private void MakeRoomInCache(long incoming, string keepPath)
    {
        try
        {
            var now = _now();
            var files = Directory.EnumerateFiles(_cacheDir!).Where(f => CacheFileName.IsMatch(Path.GetFileName(f))).Select(f => new FileInfo(f)).ToList();
            var total = files.Sum(f => f.Length);
            foreach (var f in files.Where(f => !IsTempName(f.Name) && !string.Equals(f.FullName, keepPath, StringComparison.OrdinalIgnoreCase)
                         && now - new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero) > InUseWindow).OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total + incoming <= _cacheMaxBytes) break;
                var len = f.Length;
                try { f.Delete(); total -= len; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsTempName(string name) => name.EndsWith(".tmp", StringComparison.Ordinal) || name.EndsWith(".part", StringComparison.Ordinal);

    private string CachePath(long itemId, string md5) =>
        Path.Combine(_cacheDir!, $"hv-{itemId.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{md5.Trim().ToLowerInvariant()}.mp4");

    /// <summary>Bản đệm đúng cỡ + md5 (băm theo luồng, không đưa vào bộ nhớ) → true; sai → xoá, false.</summary>
    private async Task<bool> CachedFileIsGoodAsync(string path, VideoMeta meta, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(path)) return false;
            if (await FileMatchesAsync(path, meta, ct).ConfigureAwait(false) && IsMp4(path))
            {
                TryTouch(path);   // làm mới giờ sửa để dọn kho không xoá file đang dùng
                return true;
            }
            TryDeleteFile(path);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsMp4(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Mp4Md5Changer.ReadTopBoxes(fs) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<bool> FileMatchesAsync(string path, VideoMeta meta, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        if (fs.Length != meta.Bytes) return false;
        return Md5Matches(await MD5.HashDataAsync(fs, ct).ConfigureAwait(false), meta.Md5);
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void TryTouch(string path)
    {
        try { File.SetLastWriteTimeUtc(path, _now().UtcDateTime); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Tên file của MÌNH trong kho đệm: hv-{itemId}-{md5}.mp4 (+ file tạm .{guid}.tmp / .{guid}.part đang tải dở).</summary>
    private static readonly System.Text.RegularExpressions.Regex CacheFileName = new(
        @"^hv-\d+-[0-9a-f]{32}\.mp4(\.[0-9a-f]{32}\.(tmp|part))*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Dọn kho đệm (gọi lúc mở app): file quá <see cref="CacheMaxAge"/> thì xoá; file tạm / .part dở dang quá <see cref="TempMaxAge"/> thì xoá; tổng còn vượt <paramref name="maxBytes"/>
    /// (mặc định <see cref="CacheMaxBytes"/>) thì xoá cũ nhất trước. CHỈ xoá đúng tên dạng của mình, trong đúng thư mục kho đệm (không đệ quy). Không ném. Trả số file đã xoá.</summary>
    public int CleanCache(long maxBytes = CacheMaxBytes)
    {
        if (_cacheDir is null || !Directory.Exists(_cacheDir)) return 0;
        var deleted = 0;
        try
        {
            var now = _now();
            var files = new List<FileInfo>();
            foreach (var path in Directory.EnumerateFiles(_cacheDir))
            {
                if (!CacheFileName.IsMatch(Path.GetFileName(path))) continue;
                files.Add(new FileInfo(path));
            }
            var keep = new List<FileInfo>();
            foreach (var f in files)
            {
                var age = now - new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero);
                // File tạm / .part: dở dang từ phiên trước; chỉ xoá khi đã cũ hơn 1 ngày (không đụng lượt tải đang chạy).
                var isTemp = f.Name.EndsWith(".tmp", StringComparison.Ordinal) || f.Name.EndsWith(".part", StringComparison.Ordinal);
                if (age > CacheMaxAge || (isTemp && age > TempMaxAge)) { if (TryDelete(f)) deleted++; }
                else if (!isTemp) keep.Add(f);
            }
            var total = keep.Sum(f => f.Length);
            foreach (var f in keep.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= maxBytes) break;
                var len = f.Length;
                if (TryDelete(f)) { deleted++; total -= len; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return deleted;

        static bool TryDelete(FileInfo f)
        {
            try { f.Delete(); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>(meta, lý do, hỏi Hub?) — "hỏi Hub" khi bản cục bộ KHÔNG dùng được vì thiếu / chưa có / hỏng-dở (không có, <c>.none.json</c>, <see cref="VideoReasons.Partial"/>); kết luận cứng khác
    /// (ngoài giới hạn Shopee…) và bản cục bộ hợp lệ thì không hỏi.</summary>
    private static (VideoMeta?, string?, bool AskHub) CheckDisk(LocalMediaSettings cfg, long itemId)
    {
        // (2) Có .json thì dùng (kể cả khi còn .none.json — Harvest không để hai file cùng tồn tại, nhưng nếu có thì tin .json).
        var meta = VideoMeta.TryRead(cfg.VideoMetaOf(itemId), itemId);
        if (meta is null)
            return (null, VideoNone.TryRead(cfg, itemId) is { } none ? VideoReasons.FromNone(none) : VideoReasons.NotOnDisk, true);

        // (3)
        if (!meta.WithinShopeeLimits)
            return (null, string.IsNullOrWhiteSpace(meta.Reason) ? VideoReasons.OutOfLimits : meta.Reason, false);

        // (4) mp4 phải đúng cỡ + MD5 của json (thiếu / lệch = Harvest đang ghi dở hoặc cào lại).
        try
        {
            var path = cfg.VideoFileOf(itemId);
            if (!File.Exists(path) || new FileInfo(path).Length != meta.Bytes) return (null, VideoReasons.Partial, true);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length != meta.Bytes || !Md5Matches(MD5.HashData(fs), meta.Md5)) return (null, VideoReasons.Partial, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, VideoReasons.Partial, true);   // file đang bị khoá = đang ghi
        }
        return (meta, null, false);
    }

    private static bool Md5Matches(byte[] hash, string? expectedHex) =>
        string.Equals(Convert.ToHexString(hash), expectedHex?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Mã video HIỆN TẠI của từng SP gốc trên Hub (lấy như Harvest dựng <see cref="HarvestMediaPlan"/>: <c>vid</c>, không có thì <c>video_id</c>); SP chưa có trên Hub / JSON không dùng được → null.
    /// null cả từ điển = Hub không đọc được (đã ghi log) — người gọi coi SP chưa xác minh được. Huỷ thật thì ném.</summary>
    private async Task<Dictionary<long, string?>?> CurrentVideoIdsAsync(IReadOnlyList<long> itemIds, CancellationToken ct)
    {
        IReadOnlyList<HarvestedItemData> data;
        try
        {
            data = await _fetchHub([.. itemIds], ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[video] không đọc được Hub: {ex.Message}");
            return null;
        }
        var map = new Dictionary<long, string?>();
        foreach (var d in data) map.TryAdd(d.ItemId, CurrentVideoId(d));
        return map;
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
        return CheckSize(meta);
    }

    private static string? CheckSize(VideoMeta meta) =>
        meta.Bytes + Mp4Md5Changer.TrailerBytes > ShopeeVideoLimits.MaxBytes ? VideoReasons.TooBig : null;
}
