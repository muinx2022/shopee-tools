using Shopee.Core.Coordination;

namespace Shopee.Core.MassUpload.Video;

/// <summary>
/// Nguồn video trên Hub cho <see cref="VideoService"/> (máy xuất Excel / gắn video KHÔNG có ổ video của máy cào): kho <c>/files</c> với tên
/// <see cref="Shopee.Core.Harvest.HubVideoFiles"/>. Lỗi mạng ném như <see cref="HubClient"/>; Hub chưa nối → <see cref="InvalidOperationException"/>.
/// Test thay bằng bản giả.
/// </summary>
public interface IHubVideoSource
{
    Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct);

    /// <summary>Tải một file nhỏ (meta) vào bộ nhớ, TỐI ĐA <paramref name="maxBytes"/> (cắt giữa luồng; vượt → <see cref="InvalidDataException"/>), hạn ngắn (xem <see cref="HubClient.DownloadBytesLimitedAsync"/>).
    /// null = Hub không có (404).</summary>
    Task<byte[]?> DownloadAsync(string name, int maxBytes, CancellationToken ct);

    /// <summary>Tải file thẳng xuống <paramref name="destPath"/> (stream, không giữ cả file trong RAM) CÓ TRẦN <paramref name="maxBytes"/> cắt giữa luồng + hạn không có byte mới + hạn tổng
    /// (xem <see cref="HubClient.DownloadToFileLimitedAsync"/>). false = Hub không có (404). Vượt trần → <see cref="InvalidDataException"/>; hết hạn → <see cref="TimeoutException"/>.</summary>
    Task<bool> DownloadToFileAsync(string name, string destPath, long maxBytes, CancellationToken ct);
}

/// <summary>Nguồn thật: <see cref="HubClient"/> hiện hành (đọc mỗi lần dùng — Hub nối sau vẫn được).</summary>
public sealed class HubVideoSource(Func<HubClient?> client, TimeSpan? idleTimeout = null, TimeSpan? totalTimeout = null, TimeSpan? metaIdleTimeout = null, TimeSpan? metaTotalTimeout = null) : IHubVideoSource
{
    private HubClient Client => client() ?? throw new InvalidOperationException("Chưa nối Hub.");

    /// <summary>Hạn "không có byte mới" / hạn tổng thực sự dùng khi tải mp4 (mặc định: hằng của <see cref="HubClient"/> — 20 / 100 giây, dưới 120 giây extension chờ).</summary>
    internal TimeSpan IdleTimeout => idleTimeout ?? HubClient.LimitedDownloadIdleTimeout;
    internal TimeSpan TotalTimeout => totalTimeout ?? HubClient.LimitedDownloadTotalTimeout;

    public async Task<IReadOnlyList<FileManifestEntry>> ManifestAsync(CancellationToken ct) =>
        await Client.ManifestAsync(ct).ConfigureAwait(false);

    /// <summary>Hạn "không có byte mới" / hạn tổng khi tải một meta (mặc định: hằng của <see cref="Shopee.Core.Harvest.HubMediaPort"/> — 10 / 20 giây).</summary>
    internal TimeSpan MetaIdleTimeout => metaIdleTimeout ?? Shopee.Core.Harvest.HubMediaPort.MetaIdleTimeout;
    internal TimeSpan MetaTotalTimeout => metaTotalTimeout ?? Shopee.Core.Harvest.HubMediaPort.MetaTotalTimeout;

    public Task<byte[]?> DownloadAsync(string name, int maxBytes, CancellationToken ct) =>
        Client.DownloadBytesLimitedAsync(name, maxBytes, MetaIdleTimeout, MetaTotalTimeout, ct);

    public Task<bool> DownloadToFileAsync(string name, string destPath, long maxBytes, CancellationToken ct) =>
        Client.DownloadToFileLimitedAsync(name, destPath, maxBytes, IdleTimeout, TotalTimeout, ct);
}
