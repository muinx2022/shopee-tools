using System.Diagnostics;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Export;

namespace Shopee.Upload.Services;

/// <summary>Phần chạy thật của màn "SP trên Shopee" (GĐ10): đọc từ Hub danh sách shop đã đồng bộ + SP của một shop (extension
/// shopee-seller-sync đẩy lên), tra SKU → itemId gốc trong file Excel nguồn, mở trang SP trên Seller Centre. Chỉ xem, không sửa gì.
/// App thật: <see cref="ShopeeShopsService"/>; test tiêm bản giả.</summary>
public interface IShopeeShopsService
{
    /// <summary>Lý do chưa đọc được (chưa nối Hub…); null = sẵn sàng.</summary>
    string? HubProblem { get; }

    Task<IReadOnlyList<SellerShopInfo>> ListShopsAsync(CancellationToken ct = default);

    /// <summary>Mọi SP của shop, kể cả SP đã mất (<see cref="SellerShopProduct.GoneAt"/>).</summary>
    Task<IReadOnlyList<SellerShopProduct>> ListProductsAsync(long shopId, CancellationToken ct = default);

    /// <summary>SKU → itemId gốc của các dòng file Excel nguồn (cả sheet, luật như lượt xuất). Ném khi không đọc được.</summary>
    Task<IReadOnlyDictionary<string, long>> ReadSourceSkusAsync(string workbookPath, string sheet, CancellationToken ct = default);

    /// <summary>Mở link trong trình duyệt mặc định.</summary>
    void OpenUrl(string url);
}

/// <summary>Bản thật: Hub qua <see cref="CoordinationRuntime.Client"/> (cấu hình Hub của app Harvest, như <see cref="ExportService"/>).</summary>
public sealed class ShopeeShopsService(Func<HubClient?>? hub = null) : IShopeeShopsService
{
    private readonly Func<HubClient?> _hub = hub ?? (() => CoordinationRuntime.Client);

    public string? HubProblem => _hub() is null
        ? $"Chưa nối Hub — cấu hình Hub ở app Harvest (file {ExportService.HarvestHubConfigPath}) rồi mở lại app."
        : null;

    private HubClient Client => _hub() ?? throw new InvalidOperationException(HubProblem);

    public async Task<IReadOnlyList<SellerShopInfo>> ListShopsAsync(CancellationToken ct = default) =>
        await Client.GetSellerShopsAsync(ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<SellerShopProduct>> ListProductsAsync(long shopId, CancellationToken ct = default) =>
        await Client.GetSellerShopProductsAsync(shopId, includeGone: true, ct: ct).ConfigureAwait(false);

    public async Task<IReadOnlyDictionary<string, long>> ReadSourceSkusAsync(string workbookPath, string sheet, CancellationToken ct = default)
    {
        var source = await ExportSourceReader.ReadAsync(workbookPath, sheet, 0, 0, ct, readEdits: false).ConfigureAwait(false);
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in source.Items) map.TryAdd(row.Sku.Trim(), row.ItemId);
        return map;
    }

    public void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* không mở được trình duyệt — link vẫn có trong log */ }
    }
}

/// <summary>Bản rỗng (test cũ / app không dựng màn này): báo chưa bật, không gọi gì.</summary>
public sealed class DisabledShopeeShopsService : IShopeeShopsService
{
    public static readonly DisabledShopeeShopsService Instance = new();

    public string? HubProblem => "Chưa bật màn SP trên Shopee.";

    public Task<IReadOnlyList<SellerShopInfo>> ListShopsAsync(CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<IReadOnlyList<SellerShopProduct>> ListProductsAsync(long shopId, CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<IReadOnlyDictionary<string, long>> ReadSourceSkusAsync(string workbookPath, string sheet, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());

    public void OpenUrl(string url) { }
}
