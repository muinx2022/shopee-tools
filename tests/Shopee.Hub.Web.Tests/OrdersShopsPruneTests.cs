using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// Kiểm tra soft-remove shop (<c>shops.removed_at</c>) khi Check Đơn báo gỡ shop không còn trong danh sách:
/// ẩn khỏi danh bạ hoạt động / <c>ShopExists</c> / nhóm subacc / visit / product count, NHƯNG giữ nguyên
/// lịch sử đơn (<c>orders</c>), thống kê, <c>PrepareStatsByDay</c>, <c>ListShops(includeRemoved: true)</c>,
/// và hồi sinh đúng <c>id</c> cũ khi thêm lại; chống xóa nhầm khi tài khoản khác giữ, giữ mốc <c>removed_at</c> gốc,
/// chặn request visit/product-count trễ hồi sinh shop; đồng thời test endpoint HTTP prune và delete.
/// </summary>
public sealed class OrdersShopsPruneTests : IClassFixture<KmRouteHttpTests.HubApp>, IDisposable
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly KmRouteHttpTests.HubApp _app;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hub-prune-" + Guid.NewGuid().ToString("N"));

    public OrdersShopsPruneTests(KmRouteHttpTests.HubApp app) => _app = app;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string? ReadRemovedAt(long shopId)
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "hub.db") }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT removed_at FROM shops WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", shopId);
        return cmd.ExecuteScalar() as string;
    }

    [Fact]
    public void RemoveShopFromDirectory_AnKhoiDanhBa_GiuNguyenDonLichSu_GiuMocRemovedAt_VaHoiSinhDungIdCu()
    {
        using var db = new HubDatabase(_dir);
        var shopId = db.GetOrCreateShopByUsername("ShopCu", "Shop Cũ");
        var keepId = db.GetOrCreateShopByUsername("ShopCon", "Shop Còn");
        var now = DateTimeOffset.UtcNow;

        db.SetShopVisit("ShopCu", null, now);
        db.SetShopProductCount("ShopCu", null, 50, 1000, now);
        db.UpsertOrdersAccounts(new OrdersAccountsPushRequest("m1", "PC1",
        [
            new OrdersAccountItem("sub1@test", "", [new OrdersShopItem("ShopCu", "Shop Cũ"), new OrdersShopItem("ShopCon", "Shop Còn")], false, null),
        ]));
        db.UpsertOrders(shopId,
        [
            new OrderPushItem
            {
                OrderSn = "SN-LICH-SU-1",
                Status = "Đã giao",
                TotalPrice = 150_000,
                ItemCount = 2,
                PreparedAt = now.ToString("o"),
                PreparedDay = "2026-12-20",
                CreatedAt = now.ToString("o"),
            },
        ]);

        var kq1 = db.RemoveShopFromDirectoryByUsername("shopcu", "SUB1@TEST");
        Assert.Equal((shopId, true, false), kq1);
        var removedAtGoc = ReadRemovedAt(shopId);
        Assert.False(string.IsNullOrWhiteSpace(removedAtGoc));

        Assert.Equal([keepId], db.ListShops().Select(s => s.Id).ToArray());
        Assert.False(db.ShopExists(shopId));
        Assert.True(db.ShopExists(keepId));
        Assert.DoesNotContain(db.ListShopGroupsBySubAccount().SelectMany(g => g.Items),
            i => string.Equals(i.ShopLogin, "ShopCu", StringComparison.OrdinalIgnoreCase) && i.Hub is not null);
        Assert.False(db.ListShopVisits().ContainsKey(shopId));
        Assert.False(db.ListShopProductCounts().ContainsKey(shopId));

        var sub1 = db.ListShopGroupsBySubAccount().Single(g => string.Equals(g.SubLogin, "sub1@test", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["ShopCon"], sub1.Items.Select(i => i.ShopLogin).ToArray());

        Assert.Contains(db.ListShops(includeRemoved: true), s => s.Id == shopId);
        var stats = db.GetSharedOrderStatistics(now.AddHours(-1).UtcDateTime, now.AddHours(1).UtcDateTime, null);
        Assert.Equal(1, stats.TotalOrders);
        Assert.Equal(150_000, stats.Revenue);
        var prep = db.PrepareStatsByDay("2026-12-20");
        var prepRow = Assert.Single(prep);
        Assert.Equal("ShopCu", prepRow.ShopUsername);
        Assert.Equal(1, prepRow.Count);

        var kq2 = db.RemoveShopFromDirectoryByUsername("SHOPCU", null);
        Assert.Equal((shopId, false, false), kq2);
        Assert.Equal(removedAtGoc, ReadRemovedAt(shopId));

        var revivedId = db.GetOrCreateShopByUsername("shopcu", "Shop Cũ Quay Lại");
        Assert.Equal(shopId, revivedId);
        Assert.True(db.ShopExists(shopId));
        Assert.Contains(db.ListShops(), s => s.Id == shopId);
    }

    [Fact]
    public void RemoveShopFromDirectory_TaiKhoanKhacConGiu_KhongAnShopsVaKeptByOtherAccountTrue()
    {
        using var db = new HubDatabase(_dir);
        var shopId = db.GetOrCreateShopByUsername("ShopChung", "Shop Chung");
        db.UpsertOrdersAccounts(new OrdersAccountsPushRequest("m1", "PC1",
        [
            new OrdersAccountItem("sub1@test", "", [new OrdersShopItem("ShopChung", "Shop Chung")], false, null),
            new OrdersAccountItem("sub2@test", "", [new OrdersShopItem("ShopChung", "Shop Chung")], false, null),
        ]));

        var kq = db.RemoveShopFromDirectoryByUsername("shopchung", "sub1@test");
        Assert.Equal(((long?)null, false, true), kq);
        Assert.True(db.ShopExists(shopId));
        Assert.Contains(db.ListShops(), s => s.Id == shopId);

        var groups = db.ListShopGroupsBySubAccount();
        Assert.DoesNotContain(groups, g => string.Equals(g.SubLogin, "sub1@test", StringComparison.OrdinalIgnoreCase));
        var sub2 = groups.Single(g => string.Equals(g.SubLogin, "sub2@test", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("ShopChung", Assert.Single(sub2.Items).ShopLogin);
        Assert.NotNull(Assert.Single(sub2.Items).Hub);
    }

    [Fact]
    public void SetShopVisit_Va_SetShopProductCount_MocCuHonRemovedAt_KhongHoiSinhShop()
    {
        using var db = new HubDatabase(_dir);
        var shopId = db.GetOrCreateShopByUsername("ShopTre", "Shop Trễ");
        var kq = db.RemoveShopFromDirectoryByUsername("ShopTre", null);
        Assert.True(kq.NewlyRemoved);
        var removedAt = DateTimeOffset.Parse(ReadRemovedAt(shopId)!, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind);

        Assert.False(db.SetShopVisit("shoptre", null, removedAt.AddSeconds(-1)));
        Assert.False(db.SetShopVisit("shoptre", null, removedAt));
        Assert.False(db.SetShopProductCount("shoptre", null, 10, 100, removedAt.AddSeconds(-1)));
        Assert.False(db.SetShopProductCount("shoptre", null, 10, 100, removedAt));
        Assert.False(db.ShopExists(shopId));

        Assert.True(db.SetShopVisit("shoptre", null, removedAt.AddMinutes(1)));
        Assert.True(db.ShopExists(shopId));
    }

    [Fact]
    public async Task Http_PruneOrdersShops_KiemTraAuthValidateDemKhongTrungVaGiuDonLichSu()
    {
        var anon = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anon.PostAsJsonAsync(HubRoutes.SellerShopOrdersShopsPrune,
                new SellerShopPruneRequest("sub", [new SellerShopPruneItem("x")]))).StatusCode);

        var c = _app.KhachCoToken();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.PostAsJsonAsync(HubRoutes.SellerShopOrdersShopsPrune, new { accountLogin = "sub" })).StatusCode);

        var quaTran = Enumerable.Range(1, 201).Select(i => new SellerShopPruneItem("s" + i)).ToList();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await c.PostAsJsonAsync(HubRoutes.SellerShopOrdersShopsPrune,
                new SellerShopPruneRequest("sub", quaTran))).StatusCode);

        var db = _app.Services.GetRequiredService<HubDatabase>();
        var login = "prune-" + Guid.NewGuid().ToString("N");
        var shopId = db.GetOrCreateShopByUsername(login, "Shop Prune");
        var now = DateTimeOffset.UtcNow;
        db.UpsertOrders(shopId, [new OrderPushItem { OrderSn = "SN-" + login, Status = "Hoàn thành", TotalPrice = 50_000, CreatedAt = now.ToString("o") }]);

        var res = await c.PostAsJsonAsync(HubRoutes.SellerShopOrdersShopsPrune,
            new SellerShopPruneRequest("acc@test", [new SellerShopPruneItem(login.ToUpperInvariant())]));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = (await res.Content.ReadFromJsonAsync<SellerShopPruneResponse>(Web))!;
        Assert.Equal(1, body.DeletedOrdersShops);

        var res2 = await c.PostAsJsonAsync(HubRoutes.SellerShopOrdersShopsPrune,
            new SellerShopPruneRequest("acc@test", [new SellerShopPruneItem(login)]));
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        var body2 = (await res2.Content.ReadFromJsonAsync<SellerShopPruneResponse>(Web))!;
        Assert.Equal(0, body2.DeletedOrdersShops);

        var list = (await c.GetFromJsonAsync<SellerShopOrdersShopListResponse>(HubRoutes.SellerShopOrdersShops, Web))!.Shops;
        Assert.DoesNotContain(list, s => s.Id == shopId);
        Assert.False(db.ShopExists(shopId));
        Assert.Contains(db.ListShops(includeRemoved: true), s => s.Id == shopId);
        Assert.Equal(1, db.GetSharedOrderStatistics(now.AddHours(-1).UtcDateTime, now.AddHours(1).UtcDateTime, login).TotalOrders);
    }

    [Fact]
    public async Task Http_PruneOrdersShops_TaiKhoanKhacConGiu_KhongAnShops()
    {
        var c = _app.KhachCoToken();
        var db = _app.Services.GetRequiredService<HubDatabase>();
        var login = "shared-" + Guid.NewGuid().ToString("N");
        var shopId = db.GetOrCreateShopByUsername(login, "Shop Chung");
        db.UpsertOrdersAccounts(new OrdersAccountsPushRequest("m1", "PC1",
        [
            new OrdersAccountItem("sub1@test", "", [new OrdersShopItem(login, "Shop Chung")], false, null),
            new OrdersAccountItem("sub2@test", "", [new OrdersShopItem(login, "Shop Chung")], false, null),
        ]));

        var res = await c.PostAsJsonAsync(HubRoutes.SellerShopOrdersShopsPrune,
            new SellerShopPruneRequest("sub1@test", [new SellerShopPruneItem(login.ToUpperInvariant())]));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = (await res.Content.ReadFromJsonAsync<SellerShopPruneResponse>(Web))!;
        Assert.Equal(0, body.DeletedOrdersShops);
        Assert.True(db.ShopExists(shopId));
    }

    [Fact]
    public void SetShopProductCount_GioTuongLaiXa_KepVeHienTai()
    {
        using var db = new HubDatabase(_dir);
        var farFuture = DateTimeOffset.UtcNow.AddDays(30);
        Assert.True(db.SetShopProductCount("shop.future", null, 10, 100, farFuture));
        var row = db.ListShopProductCounts().Single().Value;
        Assert.NotNull(row.ReadAt);
        Assert.True(row.ReadAt!.Value <= DateTimeOffset.UtcNow.AddMinutes(5));
    }

    [Fact]
    public async Task Http_DeleteSellerShop_ThieuToken401_KhongCoPostgres503()
    {
        var anon = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anon.DeleteAsync($"{HubRoutes.SellerShops}/123")).StatusCode);

        var c = _app.KhachCoToken();
        var res = await c.DeleteAsync($"{HubRoutes.SellerShops}/abc");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
    }
}

/// <summary>Kiểm thử end-to-end HTTP <c>DELETE /api/seller-shops/{shopId}</c> trên Postgres thật.</summary>
public sealed class OrdersShopsPrunePgTests : IClassFixture<HarvestedProductsHttpTests.HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly HarvestedProductsHttpTests.HarvestHubApp _app;

    public OrdersShopsPrunePgTests(HarvestedProductsHttpTests.HarvestHubApp app) => _app = app;

    private async Task<long> CountRowsAsync(string table, long shopId)
    {
        await using var conn = new Npgsql.NpgsqlConnection(_app.TestConn);
        await conn.OpenAsync();
        await using var cmd = new Npgsql.NpgsqlCommand($"SELECT COUNT(*) FROM {table} WHERE shop_id = $1;", conn);
        cmd.Parameters.AddWithValue(shopId);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private async Task<long> CountDeleteItemsAsync(long shopId)
    {
        await using var conn = new Npgsql.NpgsqlConnection(_app.TestConn);
        await conn.OpenAsync();
        await using var cmd = new Npgsql.NpgsqlCommand(@"
SELECT COUNT(*) FROM seller_shop_delete_request_items i
JOIN seller_shop_delete_requests r ON r.id = i.request_id
WHERE r.shop_id = $1;", conn);
        cmd.Parameters.AddWithValue(shopId);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    [HarvestedProductsHttpTests.PgFact]
    public async Task Http_DeleteSellerShop_ValidateId_XoaDu5BangCuaShopA_GiuNguyenShopB_VaGoiLaiFalse()
    {
        var c = await _app.KhachCoTokenAsync();

        var bad1 = await c.DeleteAsync($"{HubRoutes.SellerShops}/abc");
        Assert.Equal(HttpStatusCode.BadRequest, bad1.StatusCode);
        Assert.Contains("shop-id", await bad1.Content.ReadAsStringAsync());

        var bad2 = await c.DeleteAsync($"{HubRoutes.SellerShops}/0");
        Assert.Equal(HttpStatusCode.BadRequest, bad2.StatusCode);
        Assert.Contains("shop-id", await bad2.Content.ReadAsStringAsync());

        var shopA = Random.Shared.NextInt64(200_000_000, 800_000_000);
        var shopB = shopA + 1;

        foreach (var shop in new[] { shopA, shopB })
        {
            var sync = await c.PostAsJsonAsync($"{HubRoutes.SellerShops}/{shop}/sync",
                new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, true, "Shop " + shop, 1,
                    [SellerShopStatuses.Live],
                    [new SellerShopProductItem(101, "SP", "SKU1", "live", 1000, 1000, 5, null, null)]));
            Assert.True(sync.StatusCode == HttpStatusCode.OK, await sync.Content.ReadAsStringAsync());

            var delReq = await c.PostAsJsonAsync($"{HubRoutes.SellerShops}/{shop}/delete-requests",
                new SellerShopDeleteCreateRequest([101], 0, SellerShopDeleteModes.Manual, 1, false, true));
            Assert.True(delReq.StatusCode == HttpStatusCode.OK, await delReq.Content.ReadAsStringAsync());
        }

        Assert.Equal(1L, await CountRowsAsync("seller_shops", shopA));
        Assert.Equal(1L, await CountRowsAsync("seller_shop_products", shopA));
        Assert.Equal(1L, await CountRowsAsync("seller_shop_sync_runs", shopA));
        Assert.Equal(1L, await CountRowsAsync("seller_shop_delete_requests", shopA));
        Assert.Equal(1L, await CountDeleteItemsAsync(shopA));

        var res1 = await c.DeleteAsync($"{HubRoutes.SellerShops}/{shopA}");
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        var body1 = (await res1.Content.ReadFromJsonAsync<SellerShopDeleteShopResponse>(Web))!;
        Assert.Equal(shopA, body1.ShopId);
        Assert.True(body1.Deleted);

        Assert.Equal(0L, await CountRowsAsync("seller_shops", shopA));
        Assert.Equal(0L, await CountRowsAsync("seller_shop_products", shopA));
        Assert.Equal(0L, await CountRowsAsync("seller_shop_sync_runs", shopA));
        Assert.Equal(0L, await CountRowsAsync("seller_shop_delete_requests", shopA));
        Assert.Equal(0L, await CountDeleteItemsAsync(shopA));

        // shopB không bị đụng tới.
        Assert.Equal(1L, await CountRowsAsync("seller_shops", shopB));
        Assert.Equal(1L, await CountRowsAsync("seller_shop_products", shopB));
        Assert.Equal(1L, await CountRowsAsync("seller_shop_sync_runs", shopB));
        Assert.Equal(1L, await CountRowsAsync("seller_shop_delete_requests", shopB));
        Assert.Equal(1L, await CountDeleteItemsAsync(shopB));

        // Gọi lại lần 2 → 200 { shopId, deleted: false }.
        var res2 = await c.DeleteAsync($"{HubRoutes.SellerShops}/{shopA}");
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        var body2 = (await res2.Content.ReadFromJsonAsync<SellerShopDeleteShopResponse>(Web))!;
        Assert.Equal(shopA, body2.ShopId);
        Assert.False(body2.Deleted);
    }
}
