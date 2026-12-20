using System.Diagnostics;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Export;

namespace Shopee.Upload.Services;

/// <summary>Phần chạy thật của màn "Đồng bộ Shopee" (GĐ10, GĐ15): đọc từ Hub danh sách shop đã đồng bộ + SP của một shop (extension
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

    // ── GĐ15 "Shopee Product Man": ghép shop bán ↔ shop bên app check đơn, "bán gần nhất" của SP ──

    /// <summary>Các shop bên app check đơn trên Hub (để ghép).</summary>
    Task<IReadOnlyList<SellerShopOrdersShop>> ListOrdersShopsAsync(CancellationToken ct = default);

    /// <summary>Lưu ghép shop bán <paramref name="shopId"/> ↔ shop check đơn (null = bỏ ghép) lên Hub. Ném khi Hub từ chối.</summary>
    Task SetOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default);

    /// <summary>"Bán gần nhất" + số đơn từng SP, kèm dữ liệu độ tin cậy (khoảng trống đơn, tỉ lệ khớp) theo cửa sổ <paramref name="days"/> ngày;
    /// <b>null</b> = shop chưa ghép shop check đơn (Hub 409).</summary>
    Task<SellerShopSalesResponse?> GetSalesAsync(long shopId, int? days, CancellationToken ct = default);

    // ── GĐ15 đợt 2: yêu cầu xoá SP đang hoạt động ──

    /// <summary>Tạo yêu cầu xoá <paramref name="itemIds"/> (SP đã lọc "không bán được trong <paramref name="days"/> ngày"); Hub lọc lại, chỉ lưu SP còn đủ điều kiện
    /// và huỷ yêu cầu pending cũ của shop. Ném khi Hub từ chối
    /// (vd 409 <c>no-eligible-items</c> / <c>sales-data-warning</c> — message có mã lỗi và chữ các cảnh báo).</summary>
    /// <param name="mergeWithPending">true = <paramref name="itemIds"/> là phần MỚI, gộp với SP còn lại của yêu cầu pending đang chờ (không huỷ rồi tạo lại); <paramref name="confirmedCount"/> khi đó là TỔNG đã gộp.</param>
    Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, int? confirmedCount = null, bool mergeWithPending = false, CancellationToken ct = default);

    /// <summary>Yêu cầu xoá mới nhất của shop (mọi trạng thái); <b>null</b> = chưa có yêu cầu nào.</summary>
    Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default);

    /// <summary>Huỷ yêu cầu xoá đang pending. Ném khi yêu cầu không còn pending (extension đã xong / bị thay) hay không có.</summary>
    Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default);

    /// <summary>Mọi yêu cầu xoá <c>pending</c> của mọi shop (nhịp nền tự xoá). <b>null</b> = không biết (Hub cũ chưa có route / bản giả không hỗ trợ) — người gọi bỏ qua.</summary>
    Task<IReadOnlyList<SellerShopDeleteRequestInfo>?> ListPendingDeleteRequestsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SellerShopDeleteRequestInfo>?>(null);

    /// <summary>Xoá cứng kho SP của shop <paramref name="shopId"/> trên Hub (<c>DELETE /api/seller-shops/{shopId}</c>). Trả <c>true</c> khi shop đã không còn trên Hub (2xx hoặc 404); <c>false</c> khi Hub chưa hỗ trợ / từ chối.</summary>
    Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default);

    /// <summary>Mở link SP bằng trình duyệt mặc định (không biết shop nào).</summary>
    void OpenUrl(string url);

    /// <summary>Mở link SP của shop <paramref name="shopId"/> (shop Hub, cùng id với "Mở shop"): dùng cửa sổ Xem của check đơn CHỈ khi nó đang rảnh và đang ở đúng shop đó;
    /// không thì trình duyệt mặc định. Mặc định (bản giả trong test) = <see cref="OpenUrl(string)"/>.</summary>
    void OpenUrl(string url, long shopId) => OpenUrl(url);
}

/// <summary>Bản thật: Hub qua <see cref="CoordinationRuntime.Client"/> (Hub chung của cả app, như <see cref="ExportService"/>).</summary>
public sealed class ShopeeShopsService(Func<HubClient?>? hub = null, IMoCuaSoXem? xem = null, Action<string>? log = null,
    Action<string>? openDefaultBrowser = null) : IShopeeShopsService
{
    private readonly Func<HubClient?> _hub = hub ?? (() => CoordinationRuntime.Client);

    public string? HubProblem => _hub() is null
        ? $"Chưa nối Hub — cấu hình Hub ở tab Cài đặt của app (file {HubClientConfigStore.Shared.FilePath}), bấm lưu rồi thử lại."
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

    public async Task<IReadOnlyList<SellerShopOrdersShop>> ListOrdersShopsAsync(CancellationToken ct = default) =>
        await Client.GetSellerShopOrdersShopsAsync(ct).ConfigureAwait(false);

    public async Task SetOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default) =>
        await Client.SetSellerShopOrdersShopAsync(shopId, ordersShopId, ct).ConfigureAwait(false);

    public async Task<SellerShopSalesResponse?> GetSalesAsync(long shopId, int? days, CancellationToken ct = default) =>
        await Client.GetSellerShopSalesAsync(shopId, days, ct).ConfigureAwait(false);

    public async Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, int? confirmedCount = null, bool mergeWithPending = false, CancellationToken ct = default) =>
        await Client.CreateSellerShopDeleteRequestAsync(shopId, itemIds, days, mode, ct, confirmedCount, mergeWithPending, autoDelete: confirmedCount is > 0).ConfigureAwait(false);

    public async Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default) =>
        await Client.GetSellerShopDeleteCurrentAsync(shopId, ct).ConfigureAwait(false);

    public async Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default) =>
        await Client.CancelSellerShopDeleteRequestAsync(shopId, requestId, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<SellerShopDeleteRequestInfo>?> ListPendingDeleteRequestsAsync(CancellationToken ct = default) =>
        await Client.GetSellerShopPendingDeleteRequestsAsync(ct).ConfigureAwait(false);

    public async Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default) =>
        await Client.DeleteSellerShopAsync(shopId, ct).ConfigureAwait(false);

    /// <summary>Mở link SP: ưu tiên tab mới trong cửa sổ Xem của check đơn (<see cref="IMoCuaSoXem.MoTrangAsync"/>); không có cửa sổ Xem / lỗi thì
    /// ghi log rồi dự phòng bằng trình duyệt mặc định của hệ thống. Không chờ (gọi từ luồng UI).</summary>
    public void OpenUrl(string url) => OpenInDefaultBrowser(url);

    public void OpenUrl(string url, long shopId)
    {
        if (xem is null) { OpenInDefaultBrowser(url); return; }
        _ = OpenInXemAsync(url, shopId);
    }

    /// <summary>Thân của <see cref="OpenUrl"/> (tách để test chờ được). Không ném.</summary>
    internal async Task OpenInXemAsync(string url, long shopId)
    {
        var opened = false;
        try { opened = await xem!.MoTrangAsync(url, shopId).ConfigureAwait(false); }
        catch (Exception ex) { log?.Invoke($"Không mở được link trong cửa sổ Xem ({ex.Message})."); }
        if (opened) return;
        log?.Invoke("Cửa sổ Xem không dùng được cho shop này (chưa mở, đang bận hoặc đang ở shop khác — bấm \"Mở shop\" của shop này trước) — mở link bằng trình duyệt mặc định.");
        OpenInDefaultBrowser(url);
    }

    private void OpenInDefaultBrowser(string url)
    {
        if (openDefaultBrowser is not null) { openDefaultBrowser(url); return; }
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

    public Task<IReadOnlyList<SellerShopOrdersShop>> ListOrdersShopsAsync(CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task SetOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<SellerShopSalesResponse?> GetSalesAsync(long shopId, int? days, CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, int? confirmedCount = null, bool mergeWithPending = false, CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default) =>
        throw new InvalidOperationException(HubProblem);

    public void OpenUrl(string url) { }
}
