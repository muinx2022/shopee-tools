using Shopee.Core.Coordination;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Hub GIẢ cho test danh sách gộp + "Mở shop" (plan 2026-12-01): không gọi Hub thật. Mỗi lần <c>ListShopsAsync</c> chụp danh sách TẠI LÚC GỌI
/// rồi mới đợi <see cref="ListShopsGate"/> (dựng "làm mới trả chậm, kết quả cũ về sau").</summary>
internal sealed class FakeHub : IShopeeShopsService
{
    public string? HubProblem => null;

    public List<SellerShopInfo> Shops { get; } = [];
    public Dictionary<long, List<SellerShopProduct>> Products { get; } = [];
    public List<SellerShopOrdersShop> OrdersShops { get; } = [];

    /// <summary>Đợi trước khi trả danh sách shop; tham số = số thứ tự lần gọi (từ 1). null = trả ngay.</summary>
    public Func<int, Task>? ListShopsGate { get; set; }

    public int ListShopsCalls { get; private set; }

    /// <summary>Mỗi lần đọc SP của một shop (theo thứ tự).</summary>
    public List<long> ProductCalls { get; } = [];

    /// <summary>Chặn việc đọc SP (dựng "lượt đọc của shop cũ về muộn").</summary>
    public Func<long, Task>? ProductsGate { get; set; }

    public List<(long Shop, List<long> Ids, int Days, string? Mode)> CreateCalls { get; } = [];
    public List<int?> ConfirmedCounts { get; } = [];

    public Task<IReadOnlyList<SellerShopInfo>> ListShopsAsync(CancellationToken ct = default)
    {
        var call = ++ListShopsCalls;
        var snapshot = Shops.ToList();
        var gate = ListShopsGate;
        if (gate is null) return Task.FromResult<IReadOnlyList<SellerShopInfo>>(snapshot);
        return Wait();

        async Task<IReadOnlyList<SellerShopInfo>> Wait()
        {
            await gate(call);
            return snapshot;
        }
    }

    public async Task<IReadOnlyList<SellerShopProduct>> ListProductsAsync(long shopId, CancellationToken ct = default)
    {
        ProductCalls.Add(shopId);
        if (ProductsGate is not null) await ProductsGate(shopId);
        return Products.TryGetValue(shopId, out var l) ? l.ToList() : [];
    }

    public Task<IReadOnlyDictionary<string, long>> ReadSourceSkusAsync(string workbookPath, string sheet, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());

    /// <summary>Đặt thì ListOrdersShopsAsync ném (danh sách shop check đơn "chưa tải").</summary>
    public Exception? OrdersShopsError { get; set; }

    public Task<IReadOnlyList<SellerShopOrdersShop>> ListOrdersShopsAsync(CancellationToken ct = default) =>
        OrdersShopsError is not null ? throw OrdersShopsError : Task.FromResult<IReadOnlyList<SellerShopOrdersShop>>(OrdersShops.ToList());

    /// <summary>Mỗi lần PUT ghép (theo thứ tự). Hub thật lưu ⇒ lần đọc sau trả đúng giá trị: bản giả cập nhật <see cref="Shops"/>.</summary>
    public List<(long Shop, long? OrdersShop)> SetCalls { get; } = [];

    /// <summary>Đặt thì PUT ghép ném lỗi này.</summary>
    public Exception? SetError { get; set; }

    public Task SetOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default)
    {
        if (SetError is not null) throw SetError;
        SetCalls.Add((shopId, ordersShopId));
        var i = Shops.FindIndex(s => s.ShopId == shopId);
        if (i >= 0) Shops[i] = Shops[i] with { OrdersShopId = ordersShopId };
        return Task.CompletedTask;
    }

    public Task<SellerShopSalesResponse?> GetSalesAsync(long shopId, int? days, CancellationToken ct = default) =>
        Task.FromResult<SellerShopSalesResponse?>(null);

    /// <summary>Cờ <c>mergeWithPending</c> của từng lần tạo (cùng thứ tự <see cref="CreateCalls"/>).</summary>
    public List<bool> MergeFlags { get; } = [];

    /// <summary>Chặn việc tạo yêu cầu xoá (dựng "đang gửi"). Chạy SAU khi ghi vào <see cref="CreateCalls"/>.</summary>
    public Func<Task>? CreateGate { get; set; }

    /// <summary>Đặt thì việc tạo yêu cầu xoá ném lỗi này (sau <see cref="CreateGate"/>).</summary>
    public Exception? CreateError { get; set; }

    public async Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, int? confirmedCount = null, bool mergeWithPending = false, CancellationToken ct = default)
    {
        CreateCalls.Add((shopId, itemIds.ToList(), days, mode)); ConfirmedCounts.Add(confirmedCount); MergeFlags.Add(mergeWithPending);
        if (CreateGate is not null) await CreateGate();
        if (CreateError is not null) throw CreateError;
        return Current = new SellerShopDeleteRequestInfo(900 + CreateCalls.Count, shopId, "pending", DateTimeOffset.Now, days, itemIds.Count, 0,
            null, null, null, null, null, Mode: mode ?? SellerShopDeleteModes.Unsold, ConfirmedCount: confirmedCount, AutoDelete: confirmedCount is > 0 && !SinhYeuCauCu);
    }

    /// <summary>true = giả lập Hub cũ: yêu cầu tạo ra KHÔNG có cờ autoDelete.</summary>
    public bool SinhYeuCauCu { get; set; }

    /// <summary>Yêu cầu xoá mới nhất Hub "đang giữ" (mọi shop dùng chung — test chỉ dựng một shop có yêu cầu).</summary>
    public SellerShopDeleteRequestInfo? Current { get; set; }

    public Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default) =>
        Task.FromResult(Current is { } c && c.ShopId == shopId ? c : null);

    public Func<Task>? CancelGate { get; set; }

    public Exception? CancelError { get; set; }

    public List<(long Shop, long RequestId)> CancelCalls { get; } = [];

    public async Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default)
    {
        CancelCalls.Add((shopId, requestId));
        if (CancelGate is not null) await CancelGate();
        if (CancelError is not null) throw CancelError;
        return Current = Current! with { Status = "cancelled", FinishedAt = DateTimeOffset.Now };
    }

    /// <summary>Danh sách yêu cầu pending của mọi shop (nhịp nền tự xoá). null = Hub cũ (không có route).</summary>
    public List<SellerShopDeleteRequestInfo>? PendingList { get; set; }

    public int PendingListCalls { get; private set; }

    public Task<IReadOnlyList<SellerShopDeleteRequestInfo>?> ListPendingDeleteRequestsAsync(CancellationToken ct = default)
    {
        PendingListCalls++;
        return Task.FromResult<IReadOnlyList<SellerShopDeleteRequestInfo>?>(PendingList?.ToList());
    }

    public List<long> DeletedSellerShopCalls { get; } = [];
    public Func<long, Task<bool>>? OnDeleteSellerShop { get; set; }

    public Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default)
    {
        DeletedSellerShopCalls.Add(shopId);
        if (OnDeleteSellerShop is not null) return OnDeleteSellerShop(shopId);
        Shops.RemoveAll(s => s.ShopId == shopId);
        return Task.FromResult(true);
    }

    public void OpenUrl(string url) { }
}

/// <summary>Client "Mở shop" GIẢ: ghi lại mọi yêu cầu, trả kết quả kịch bản. KHÔNG chạm named pipe thật.</summary>
internal sealed class FakeMoShop : IMoShopClient
{
    public List<MoShopRequest> Queries { get; } = [];
    public List<MoShopRequest> Opens { get; } = [];

    public Func<MoShopRequest, CancellationToken, Task<MoShopResult>> OnQuery { get; set; } =
        (_, _) => Task.FromResult(new MoShopResult(true, MoShopCodes.Ok, "", MoShopResult.EntryDirect, "Shop A"));

    public Func<MoShopRequest, Action<string>?, CancellationToken, Task<MoShopResult>> OnOpen { get; set; } =
        (_, _, _) => Task.FromResult(new MoShopResult(true, MoShopCodes.Ok, "", MoShopResult.EntryDirect, "Shop A"));

    public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default)
    {
        Queries.Add(request);
        return OnQuery(request, ct);
    }

    public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default)
    {
        Opens.Add(request);
        return OnOpen(request, onProgress, ct);
    }
}

/// <summary>Chạy một việc async GIẢ (Hub giả trả task đã xong) ngay trong callback đồng bộ như hộp xác nhận: khẳng định task ĐÃ xong (không thật sự chặn) rồi lấy kết quả / ném lỗi như
/// <c>GetResult()</c>. Nằm ngoài phương thức test nên không dính cảnh báo xUnit1031, và không yếu hơn bản gọi thẳng (còn chặt hơn: task chưa xong thì đỏ ngay).</summary>
internal static class SyncTask
{
    public static void Run(Task task)
    {
        Assert.True(task.IsCompleted, "Việc giả phải xong ngay (Hub giả không có cổng chặn ở đây).");
        task.GetAwaiter().GetResult();
    }
}
