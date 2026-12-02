using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Shopee.Core.Coordination;

namespace Shopee.Core.Harvest;

/// <summary>
/// Cổng mỏng của bộ đẩy ảnh + video lên Hub (<see cref="MediaHubPusher"/>): chỉ những lời gọi nó cần, bọc <see cref="HubClient"/>. Test thay bằng bản
/// giả — không ai gọi Hub thật. Lỗi mạng / timeout ném như <see cref="HubClient"/> (HttpRequestException, OperationCanceledException khi hết giờ…);
/// bộ đẩy tự phân loại.
/// </summary>
public interface IMediaHubPort
{
    /// <summary>Các mã ảnh gốc Hub CHƯA có (≤ <see cref="SourceImageLimits.MaxIdsPerCall"/> mã mỗi lần gọi).</summary>
    Task<IReadOnlyList<string>> MissingImagesAsync(IReadOnlyList<string> ids, CancellationToken ct);

    /// <summary>PUT một ảnh gốc. Không ném theo mã HTTP (xem <see cref="HubClient.PutSourceImageAsync"/>); chỉ lỗi mạng / timeout mới ném.</summary>
    Task<(HttpStatusCode Status, SourceImagePutResponse? Body, string? ErrorCode)> PutImageAsync(string id, byte[] image, CancellationToken ct);

    /// <summary>Dung lượng Hub: ổ đĩa + kho ảnh gốc.</summary>
    Task<SourceImageStatsResponse> StatsAsync(CancellationToken ct);

    /// <summary>Manifest kho <c>/files</c> của Hub.</summary>
    Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct);

    /// <summary>PUT một file lên kho <c>/files</c> (không If-Match). <c>Ok = false</c> là lỗi (<c>Conflict</c> = <c>http-NNN</c> / mã Hub).</summary>
    Task<FilePutResponse> UploadFileAsync(string name, byte[] data, CancellationToken ct);

    /// <summary>Xoá một file trên kho <c>/files</c>. true = đã xoá hoặc đã không còn; false = không xoá được (không ném theo mã HTTP — xem <see cref="HubClient.DeleteFileAsync"/>).</summary>
    Task<bool> DeleteFileAsync(string name, CancellationToken ct);

    /// <summary>Tải một file NHỎ (meta video) từ kho <c>/files</c>, tối đa <paramref name="maxBytes"/> (cắt giữa luồng), hạn ngắn. null = Hub không có (404). Vượt trần →
    /// <see cref="InvalidDataException"/>; lỗi mạng / hết giờ ném như <see cref="HubClient"/>.</summary>
    Task<byte[]?> DownloadFileAsync(string name, int maxBytes, CancellationToken ct);
}

/// <summary>Cổng thật: gọi <see cref="HubClient"/>. <paramref name="idleTimeout"/> / <paramref name="totalTimeout"/> = hạn "không có byte mới" / hạn tổng khi tải một meta (mặc định <see cref="MetaIdleTimeout"/> /
/// <see cref="MetaTotalTimeout"/>; test đặt ngắn để dựng "Hub im giữa chừng").</summary>
public sealed class HubMediaPort(HubClient client, TimeSpan? idleTimeout = null, TimeSpan? totalTimeout = null) : IMediaHubPort
{
    public async Task<IReadOnlyList<string>> MissingImagesAsync(IReadOnlyList<string> ids, CancellationToken ct) =>
        await client.GetMissingSourceImagesAsync(ids, ct).ConfigureAwait(false);

    public Task<(HttpStatusCode Status, SourceImagePutResponse? Body, string? ErrorCode)> PutImageAsync(string id, byte[] image, CancellationToken ct) =>
        client.PutSourceImageAsync(id, image, ct);

    public Task<SourceImageStatsResponse> StatsAsync(CancellationToken ct) => client.GetSourceImageStatsAsync(ct);

    public async Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct) =>
        await client.ManifestAsync(ct).ConfigureAwait(false);

    public Task<FilePutResponse> UploadFileAsync(string name, byte[] data, CancellationToken ct) => client.UploadAsync(name, data, null, ct);

    public Task<bool> DeleteFileAsync(string name, CancellationToken ct) => client.DeleteFileAsync(name, ct);

    /// <summary>Hạn "không có byte mới" / hạn tổng khi tải một meta để so bản (file ≤ 1 MB).</summary>
    public static readonly TimeSpan MetaIdleTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MetaTotalTimeout = TimeSpan.FromSeconds(20);

    internal TimeSpan IdleTimeout => idleTimeout ?? MetaIdleTimeout;
    internal TimeSpan TotalTimeout => totalTimeout ?? MetaTotalTimeout;

    public Task<byte[]?> DownloadFileAsync(string name, int maxBytes, CancellationToken ct) =>
        client.DownloadBytesLimitedAsync(name, maxBytes, IdleTimeout, TotalTimeout, ct);
}

/// <summary>Một tên video của Harvest trên Hub, đã tách: <see cref="Md5"/> = md5 của mp4 (hex thường); <see cref="MetaSha12"/> = 12 hex đầu SHA-256 của meta (chỉ có ở tên meta).</summary>
public sealed record HarvestVideoName(long ItemId, string Md5, string? MetaSha12)
{
    public bool IsMeta => MetaSha12 is not null;
}

/// <summary>
/// Tên video của Harvest trong kho <c>/files</c> của Hub (hợp đồng GIỮA máy cào và máy xuất — hai bên, và nút "xoá toàn bộ video trên Hub" của app Scrape, dùng chung
/// MỘT bộ hàm này). Tên GỒM MÃ NỘI DUNG và BẤT BIẾN — Cloudflare lưu đệm đường <c>/files/*.mp4</c> (khoá đệm không gồm token), nên một tên đã có thì KHÔNG BAO GIỜ
/// được PUT đè nội dung khác:
/// <list type="bullet">
/// <item><c>videos/hv-{itemId}-{md5 mp4}.mp4</c> = file video.</item>
/// <item><c>videos/hv-{itemId}-{md5 mp4}-{12 hex đầu SHA-256 của meta}.meta.mp4</c> = NỘI DUNG là JSON <see cref="VideoMeta"/> (đuôi <c>.mp4</c> vì Hub chỉ cho client
/// xoá, và chỉ áp hạn 30 ngày, cho tên khớp <see cref="Shopee.Core.Scrape.HubVideoRetention.IsVideoName"/>). Meta đẩy SAU mp4: có meta = đủ cặp.</item>
/// </list>
/// </summary>
public static class HubVideoFiles
{
    private static readonly Regex Mp4Pattern = new(
        @"^videos/hv-(?<id>[0-9]{1,18})-(?<md5>[0-9a-f]{32})\.mp4$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex MetaPattern = new(
        @"^videos/hv-(?<id>[0-9]{1,18})-(?<md5>[0-9a-f]{32})-(?<sha>[0-9a-f]{12})\.meta\.mp4$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static string Id(long itemId) => itemId.ToString(CultureInfo.InvariantCulture);

    private static string Hex(string md5) => md5.Trim().ToLowerInvariant();

    public static string Mp4Name(long itemId, string md5) => $"videos/hv-{Id(itemId)}-{Hex(md5)}.mp4";

    public static string MetaName(long itemId, string md5, string metaSha12) => $"videos/hv-{Id(itemId)}-{Hex(md5)}-{metaSha12.Trim().ToLowerInvariant()}.meta.mp4";

    /// <summary>Tên meta theo NỘI DUNG meta (12 hex đầu SHA-256 của chính các byte sẽ đẩy).</summary>
    public static string MetaName(long itemId, string md5, byte[] metaBytes) => MetaName(itemId, md5, MetaSha12(metaBytes));

    public static string MetaSha12(byte[] metaBytes) => Convert.ToHexString(SHA256.HashData(metaBytes))[..12].ToLowerInvariant();

    /// <summary>Tên đúng dạng Harvest (mp4 hoặc meta) → đã tách; không đúng dạng (kể cả dạng cũ <c>hv-{id}.mp4</c>, hex hoa, thiếu mã) → false.</summary>
    public static bool TryParse(string? name, out HarvestVideoName parsed)
    {
        parsed = null!;
        if (string.IsNullOrEmpty(name)) return false;
        var m = MetaPattern.Match(name);
        var isMeta = m.Success;
        if (!isMeta) m = Mp4Pattern.Match(name);
        if (!m.Success) return false;
        if (!long.TryParse(m.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) return false;
        parsed = new HarvestVideoName(id, m.Groups["md5"].Value, isMeta ? m.Groups["sha"].Value : null);
        return true;
    }

    /// <summary>Tên này là video của Harvest (đúng một trong hai dạng trên). Nút "xoá toàn bộ video trên Hub" bỏ qua các tên này.</summary>
    public static bool IsHarvestName(string? name) => TryParse(name, out _);

    /// <summary>Trần cỡ một meta tải về từ Hub (meta thật chỉ vài trăm byte).</summary>
    public const int MetaMaxBytes = 1024 * 1024;

    /// <summary>Meta tải từ Hub là dữ liệu NGOÀI — cả máy cào (so bản) lẫn máy xuất (dùng bản) kiểm CÙNG một luật: tên phải khớp nội dung (SHA meta), đúng phiên bản + itemId, cỡ mp4 trong
    /// 1..30 MB, md5 là hex 32 và trùng md5 trong tên. null = rác (sai dạng / sai itemId / sai tên).</summary>
    public static VideoMeta? ParseHubMeta(long itemId, HarvestVideoName name, byte[] bytes)
    {
        VideoMeta? meta;
        try { meta = JsonSerializer.Deserialize<VideoMeta>(LocalMediaIo.WithoutBom(bytes), LocalMediaIo.JsonOptions); }   // BOM như VideoMeta.TryRead
        catch (JsonException) { return null; }
        if (!string.Equals(MetaSha12(bytes), name.MetaSha12, StringComparison.Ordinal)
            || meta is not { Version: VideoMeta.CurrentVersion } || meta.ItemId != itemId || meta.Bytes is < 1 or > ShopeeVideoLimits.MaxBytes
            || !IsMd5Hex(meta.Md5) || !string.Equals(meta.Md5, name.Md5, StringComparison.OrdinalIgnoreCase))
            return null;
        return meta;
    }

    public static bool IsMd5Hex(string? s) => s is { Length: 32 } && s.All(Uri.IsHexDigit);

    /// <summary><c>SavedAt</c> trong meta (thời điểm Harvest lưu video) — mốc so "bản nào mới hơn" giữa hai máy cào. null = không đọc được.</summary>
    public static DateTimeOffset? ParseSavedAt(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
}
