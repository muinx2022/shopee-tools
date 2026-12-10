using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shopee.Core.Coordination;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// GĐ15 đợt 2 — yêu cầu xoá SP đang hoạt động trên host thật + Postgres thật (fixture của <see cref="HarvestedProductsHttpTests"/>): migration 10
/// (idempotent), tạo yêu cầu (Hub lọc lại, chỉ lưu SP đủ điều kiện, huỷ pending cũ, lỗi body), đọc <c>current</c> / <c>pending</c> (lọc lại lúc gọi),
/// báo kết quả (gỡ hẳn dòng SP, gửi lại vô hại, id ngoài yêu cầu) và huỷ yêu cầu.
/// </summary>
public sealed class SellerShopDeleteHttpTests : IClassFixture<HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly HarvestHubApp _app;

    public SellerShopDeleteHttpTests(HarvestHubApp app) => _app = app;

    private static long ShopMoi() => Random.Shared.NextInt64(100_000_000, 900_000_000);

    private static string Url(long shop, string tail = "") => $"{HubRoutes.SellerShops}/{shop}{tail}";

    private static SellerShopProductItem Sp(long id, string status = "live") =>
        new(id, $"Áo thun B{id:D5}", $"B{id:D5}", status, 99000, 99000, 5, "c" + id, null);

    private static async Task DongBo(HttpClient c, long shop, params SellerShopProductItem[] items)
    {
        var r = new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, true, "shop-ban", 1, [SellerShopStatuses.Live, SellerShopStatuses.Draft], [.. items]);
        var res = await c.PostAsJsonAsync(Url(shop, "/sync"), r);
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
    }

    private long TaoShopCheckDon() =>
        _app.Services.GetRequiredService<HubDatabase>().GetOrCreateShopByUsername("u-" + Guid.NewGuid().ToString("N"), "Shop check đơn");

    private void DayDon(long ordersShop, params OrderPushItem[] dons) =>
        _app.Services.GetRequiredService<HubDatabase>().UpsertOrders(ordersShop, dons);

    private static OrderPushItem Don(string sn, DateTimeOffset luc, string tenSp, string status = "Hoàn thành") =>
        new()
        {
            OrderSn = sn, CreatedAt = luc.ToString("o"), Status = status,
            ItemsJson = $"[{{\"name\":\"{tenSp}\",\"variation\":\"M\",\"amount\":\"1\",\"image\":\"\"}}]",
        };

    /// <summary>Dữ liệu đơn TIN ĐƯỢC cho cửa sổ 30 ngày: 25 đơn SP 2 rải đều (cách nhau 1,1 ngày, mới nhất 0,3 ngày trước → không khoảng trống, khớp 100%, vừa đẩy), cộng một đơn SP 3 từ 90 ngày trước (phủ dữ liệu đủ xa).</summary>
    private static OrderPushItem[] DonTinCay(DateTimeOffset now, string sku = "B00002", string tien = "S", int soDon = 25) =>
        [.. Enumerable.Range(0, soDon).Select(i => Don($"{tien}{i}", now.AddDays(-(i * 1.1 + 0.3)), $"Áo thun {sku}")), Don($"{tien}OLD", now.AddDays(-90), "Áo thun B00003")];

    private static Task<HttpResponseMessage> Ghep(HttpClient c, long shop, long? ordersShop) =>
        c.PutAsJsonAsync(Url(shop, "/orders-shop"), new SellerShopOrdersShopRequest(ordersShop));

    private static Task<HttpResponseMessage> Tao(HttpClient c, long shop, int days, params long[] ids) =>
        c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest(ids, days));

    private static Task<HttpResponseMessage> BaoKetQua(HttpClient c, long shop, long requestId, long[] deleted, long[] notDeleted, bool stopped = false,
        string? message = null, long[]? attempted = null, bool verified = true) =>
        c.PostAsJsonAsync(Url(shop, $"/delete-requests/{requestId}/result"), new SellerShopDeleteResultRequest(deleted, notDeleted, stopped, message, attempted, verified));

    private static async Task<SellerShopDeleteRequestInfo> Info(HttpResponseMessage res)
    {
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!;
    }

    private static async Task<List<SellerShopProduct>> DocHet(HttpClient c, long shop) =>
        (await c.GetFromJsonAsync<SellerShopProductsPage>(Url(shop, "/products?includeGone=true"), Web))!.Items;

    /// <summary>first_seen_at của Hub = lúc đồng bộ; luật xoá đòi "về app" đủ N ngày nên lùi mốc này về 100 ngày trước cho các SP chỉ định.</summary>
    private async Task LamCu(long shop, params long[] ids)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand("UPDATE seller_shop_products SET first_seen_at = now() - interval '100 days' WHERE shop_id = $1 AND item_id = ANY($2);", conn);
        cmd.Parameters.AddWithValue(shop);
        cmd.Parameters.AddWithValue(ids);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<long> Dem(string sql, params object[] args)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task<string> Loi(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString()!;

    /// <summary>Shop có 6 SP: 1 và 3 đủ điều kiện (cũ, 3 chỉ có đơn 90 ngày trước), 2 vừa bán 2 ngày trước, 4 là nháp, 5 mới về app, 6 không SKU.</summary>
    private async Task<(HttpClient C, long Shop, long OrdersShop)> ShopMau()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        var now = DateTimeOffset.UtcNow;
        DayDon(ordersShop, DonTinCay(now));
        await DongBo(c, shop, Sp(1), Sp(2), Sp(3), Sp(4, "draft"), Sp(5),
            new SellerShopProductItem(6, "Áo lạ không mã", null, "live", 1, 1, 1, null, null));
        await LamCu(shop, 1, 2, 3, 4, 6);
        Assert.Equal(HttpStatusCode.OK, (await Ghep(c, shop, ordersShop)).StatusCode);
        return (c, shop, ordersShop);
    }

    // ─────────────── migration 10 ───────────────

    [PgFact]
    public async Task Migration10_TaoBang_ChayLaiVoHai_KhongMatYeuCauDaCo()
    {
        var db = "hub_mig10_" + Guid.NewGuid().ToString("N");
        PgAdmin.Exec($"CREATE DATABASE \"{db}\";");
        var conn = new NpgsqlConnectionStringBuilder(PgAdmin.ConnString) { Database = db, Pooling = false }.ConnectionString;
        try
        {
            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);
            async Task Exec(string sql)
            {
                await using var c = new NpgsqlConnection(conn);
                await c.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, c);
                await cmd.ExecuteNonQueryAsync();
            }
            async Task<object?> One(string sql)
            {
                await using var c = new NpgsqlConnection(conn);
                await c.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, c);
                return await cmd.ExecuteScalarAsync();
            }
            Assert.Equal(2L, await One("SELECT count(*) FROM information_schema.tables WHERE table_name IN ('seller_shop_delete_requests', 'seller_shop_delete_request_items')"));
            Assert.Equal(ProductDb.LatestMigrationVersion, (int)(await One("SELECT max(version) FROM schema_version"))!);   // 13 = migration của đọc dần vòng sửa 2 (removed_at); 10 / 12 vẫn được kiểm riêng bên dưới
            Assert.Equal(1L, await One("SELECT count(*) FROM information_schema.columns WHERE table_name = 'seller_shop_delete_requests' AND column_name = 'mode'"));
            Assert.Equal(1L, await One("SELECT count(*) FROM information_schema.columns WHERE table_name = 'seller_shop_delete_requests' AND column_name IN ('allow_order_gap', 'orders_shop_id')"));   // chỉ còn orders_shop_id: allow_order_gap đã bị bỏ

            await Exec(@"INSERT INTO seller_shop_delete_requests (shop_id, status, days) VALUES (1, 'pending', 30);
INSERT INTO seller_shop_delete_request_items (request_id, item_id, sku) SELECT id, 5, 'B5' FROM seller_shop_delete_requests;");

            // Ép chạy lại thân migration 10 và 11 (xoá bản ghi version): IF NOT EXISTS nên không lỗi, không mất dữ liệu.
            await Exec("DELETE FROM schema_version WHERE version IN (10, 11, 12);");
            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);
            Assert.Equal(1L, await One("SELECT count(*) FROM seller_shop_delete_requests WHERE status = 'pending'"));
            Assert.Equal(1L, await One("SELECT count(*) FROM seller_shop_delete_request_items WHERE item_id = 5"));
            Assert.Equal(3L, await One("SELECT count(*) FROM schema_version WHERE version IN (10, 11, 12)"));

            // Unique index một phần: shop 1 không thêm được pending thứ hai; shop khác thì được; đã cancelled thì không tính.
            await Assert.ThrowsAsync<PostgresException>(() => Exec("INSERT INTO seller_shop_delete_requests (shop_id, status, days) VALUES (1, 'pending', 30)"));
            await Exec("INSERT INTO seller_shop_delete_requests (shop_id, status, days) VALUES (2, 'pending', 30), (1, 'cancelled', 30)");
            // Xoá yêu cầu kéo theo các SP của nó (ON DELETE CASCADE).
            await Exec("DELETE FROM seller_shop_delete_requests WHERE shop_id = 1 AND status = 'pending'");
            Assert.Equal(0L, await One("SELECT count(*) FROM seller_shop_delete_request_items"));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            try { PgAdmin.Exec($"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE);"); } catch { }
        }
    }

    // ─────────────── tạo yêu cầu ───────────────

    [PgFact]
    public async Task Tao_HubLocLai_ChiLuuSpDuDieuKien_ExcludedCountDung_CurrentVaPendingKhop()
    {
        var (c, shop, _) = await ShopMau();

        var info = await Info(await Tao(c, shop, 30, 1, 2, 3, 4, 5, 6));

        Assert.Equal(SellerShopDeleteStatuses.Pending, info.Status);
        Assert.Equal(shop, info.ShopId);
        Assert.Equal(30, info.Days);
        Assert.Equal(2, info.RequestedCount);                 // SP 1 và 3
        Assert.Equal(4, info.ExcludedCount);                  // 2 bán gần, 4 nháp, 5 mới, 6 không SKU
        Assert.Null(info.FinishedAt);
        Assert.Null(info.DeletedCount);
        Assert.True(DateTimeOffset.UtcNow - info.CreatedAt < TimeSpan.FromMinutes(5));

        var current = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal(info, current);

        var pending = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal(info.RequestId, pending.RequestId);
        Assert.Equal(shop, pending.ShopId);
        Assert.Equal(30, pending.Days);
        Assert.Equal([1L, 3], pending.Items.Select(i => i.ItemId));
        Assert.Equal(["B00001", "B00003"], pending.Items.Select(i => i.Sku));
        Assert.Equal("Áo thun B00001", pending.Items[0].Name);
        Assert.Empty(pending.Excluded);
    }

    [PgFact]
    public async Task Pending_SpMatDoiTrangThaiBiGo_KemMaLyDo_GoneNotLiveNotFound()
    {
        var (c, shop, _) = await ShopMau();
        // Tạo yêu cầu 3 SP rồi đổi dữ liệu SAU đó: SP 1 mất (gone), SP 3 thành nháp (not-live), SP 7 bị gỡ dòng (not-found) — pending phải lọc lại đúng từng lý do.
        await DongBo(c, shop, Sp(1), Sp(2), Sp(3), Sp(4, "draft"), Sp(5), new SellerShopProductItem(6, "Áo lạ không mã", null, "live", 1, 1, 1, null, null), Sp(7));
        await LamCu(shop, 7);
        var info = await Info(await Tao(c, shop, 30, 1, 3, 7));
        Assert.Equal(3, info.RequestedCount);

        await using (var conn = await _app.MoDbAsync())
        {
            foreach (var sql in new[]
            {
                "UPDATE seller_shop_products SET gone_at = now() WHERE shop_id = $1 AND item_id = 1;",
                "UPDATE seller_shop_products SET status = 'draft' WHERE shop_id = $1 AND item_id = 3;",
                "DELETE FROM seller_shop_products WHERE shop_id = $1 AND item_id = 7;",
            })
            {
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue(shop);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        var pending = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;

        Assert.Empty(pending.Items);
        Assert.Equal([(1L, "gone"), (3L, "not-live"), (7L, "not-found")], pending.Excluded.Select(e => (e.ItemId, e.Reason)));
    }

    [PgFact]
    public async Task Tao_BodyHong_400_DungMaLoi()
    {
        var (c, shop, _) = await ShopMau();

        async Task Kiem(HttpResponseMessage res, string ma)
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal(ma, await Loi(res));
        }

        await Kiem(await c.PostAsync(Url(shop, "/delete-requests"), null), "body-required");
        await Kiem(await Tao(c, shop, 30), "items-required");
        await Kiem(await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new { days = 30 }), "items-required");
        await Kiem(await Tao(c, shop, 30, Enumerable.Range(1, SellerShopLimits.MaxDeleteItems + 1).Select(i => (long)i).ToArray()), "too-many-items");
        await Kiem(await Tao(c, shop, 0, 1), "days");
        await Kiem(await Tao(c, shop, SellerShopLimits.MaxSalesWindowDays + 1, 1), "days");
        await Kiem(await Tao(c, shop, 30, 1, 0), "item-id");
        await Kiem(await Tao(c, shop, 30, 1, -5), "item-id");
        await Kiem(await Tao(c, shop, 30, 1, 3, 1), "duplicate-items");
        await Kiem(await Tao(c, shop, 30, 1, 999_999), "items-not-in-shop");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"{HubRoutes.SellerShops}/abc/delete-requests", new SellerShopDeleteCreateRequest([1], 30))).StatusCode);
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));   // lỗi thì không lưu gì
        Assert.Equal(HttpStatusCode.Conflict, (await Tao(c, shop, SellerShopLimits.MaxSalesWindowDays, 1, 3)).StatusCode);   // Days = 3650 là hợp lệ (không 400) nhưng SP chưa đủ 3650 ngày → không SP nào đủ điều kiện
    }

    [PgFact]
    public async Task Tao_IdCuaShopKhac_400_ShopKhongCo_404_ChuaGhep_409_KhongSpNaoDuDieuKien_409()
    {
        var (c, shop, _) = await ShopMau();
        var khac = ShopMoi();
        await DongBo(c, khac, Sp(100));
        Assert.Equal(HttpStatusCode.BadRequest, (await Tao(c, shop, 30, 1, 100)).StatusCode);       // 100 thuộc shop khác
        Assert.Equal(HttpStatusCode.NotFound, (await Tao(c, ShopMoi(), 30, 1)).StatusCode);

        var chuaGhep = await Tao(c, khac, 30, 100);
        Assert.Equal(HttpStatusCode.Conflict, chuaGhep.StatusCode);
        Assert.Equal("orders-shop-not-linked", await Loi(chuaGhep));

        var khongDuoc = await Tao(c, shop, 30, 2, 4, 5, 6);
        Assert.Equal(HttpStatusCode.Conflict, khongDuoc.StatusCode);
        Assert.Equal("no-eligible-items", await Loi(khongDuoc));
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));    // không lưu yêu cầu rỗng
    }

    [PgFact]
    public async Task Tao_ShopCheckDonBiXoa_409ChuaGhep()
    {
        var (c, shop, ordersShop) = await ShopMau();
        _app.Services.GetRequiredService<HubDatabase>().DeleteShop(ordersShop);

        var res = await Tao(c, shop, 30, 1);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("orders-shop-not-linked", await Loi(res));
    }

    [PgFact]
    public async Task Tao_LanHai_HuyPendingCu_MotPendingDuyNhat_CurrentLaYeuCauMoi()
    {
        var (c, shop, _) = await ShopMau();
        var a = await Info(await Tao(c, shop, 30, 1, 3));
        var b = await Info(await Tao(c, shop, 30, 3));

        Assert.NotEqual(a.RequestId, b.RequestId);
        Assert.Equal(b, await Info(await c.GetAsync(Url(shop, "/delete-requests/current"))));
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1 AND status = 'pending'", shop));
        Assert.Equal("cancelled", (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", a.RequestId))!);
        var pending = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal(b.RequestId, pending.RequestId);
        Assert.Equal([3L], pending.Items.Select(i => i.ItemId));
    }

    private async Task<object?> Dem2(string sql, params object[] args)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.AddWithValue(a);
        return await cmd.ExecuteScalarAsync();
    }

    [PgFact]
    public async Task Tao_NamLanDongThoi_KhongLoi5xx_ConDungMotPending()
    {
        var (c, shop, _) = await ShopMau();

        var res = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Tao(c, shop, 30, 1, 3)));

        Assert.All(res, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, r.StatusCode.ToString()));
        Assert.Contains(res, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1 AND status = 'pending'", shop));
    }

    // ─────────────── current / pending ───────────────

    [PgFact]
    public async Task CurrentVaPending_ChuaCoYeuCau_404_ShopSaiId_400()
    {
        var (c, shop, _) = await ShopMau();

        var cur = await c.GetAsync(Url(shop, "/delete-requests/current"));
        var pen = await c.GetAsync(Url(shop, "/delete-requests/pending"));

        Assert.Equal(HttpStatusCode.NotFound, cur.StatusCode);
        Assert.Equal("no-delete-request", await Loi(cur));
        Assert.Equal(HttpStatusCode.NotFound, pen.StatusCode);
        Assert.Equal("no-pending-delete-request", await Loi(pen));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"{HubRoutes.SellerShops}/abc/delete-requests/current")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"{HubRoutes.SellerShops}/abc/delete-requests/pending")).StatusCode);
    }

    [PgFact]
    public async Task Pending_DonMoiSauKhiTao_SpBiLoaiLucExtensionLay_KemLyDoSoldRecently()
    {
        var (c, shop, ordersShop) = await ShopMau();
        await Tao(c, shop, 30, 1, 3);

        DayDon(ordersShop, Don("MOI", DateTimeOffset.UtcNow, "Áo thun B00001"));       // đơn mới của SP 1 sau lúc tạo yêu cầu

        var pending = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal([3L], pending.Items.Select(i => i.ItemId));
        Assert.Equal([(1L, "sold-recently")], pending.Excluded.Select(e => (e.ItemId, e.Reason)));
    }

    [PgFact]
    public async Task Pending_ShopCheckDonBoGhepSauKhiTao_409_KhongTraDanhSachChua_LocLai()
    {
        var (c, shop, _) = await ShopMau();
        await Tao(c, shop, 30, 1, 3);
        Assert.Equal(HttpStatusCode.OK, (await Ghep(c, shop, null)).StatusCode);

        var res = await c.GetAsync(Url(shop, "/delete-requests/pending"));

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("orders-shop-not-linked", await Loi(res));
    }

    // ─────────────── báo kết quả ───────────────

    [PgFact]
    public async Task Result_GoHanDongDaXoa_GiuDongChuaXoa_PendingThanhDone_GuiLaiVoHai()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));

        var res = await BaoKetQua(c, shop, info.RequestId, deleted: [1], notDeleted: [3], message: "xong 1/2");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(new SellerShopDeleteResultResponse(1, 0), await res.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(Web));
        var con = (await DocHet(c, shop)).Select(p => p.ItemId).Order().ToList();
        Assert.DoesNotContain(1L, con);                                  // dòng SP 1 bị gỡ HẲN (không phải gone_at)
        Assert.Contains(3L, con);                                        // SP 3 chưa xoá được: còn
        Assert.Equal([2L, 3, 4, 5, 6], con);

        var done = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal(SellerShopDeleteStatuses.Done, done.Status);
        Assert.Equal((1, 1, false, "xong 1/2"), (done.DeletedCount!.Value, done.NotDeletedCount!.Value, done.Stopped!.Value, done.Message));
        Assert.NotNull(done.FinishedAt);
        Assert.Equal(2, done.RequestedCount);                            // yêu cầu vẫn giữ nguyên số SP đã lưu
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(Url(shop, "/delete-requests/pending"))).StatusCode);   // không còn pending

        // Gửi lại y hệt: không xoá thêm, không lỗi, trạng thái giữ done, số liệu giữ nguyên.
        var lai = await BaoKetQua(c, shop, info.RequestId, deleted: [1], notDeleted: [3], message: "xong 1/2");
        Assert.Equal(HttpStatusCode.OK, lai.StatusCode);
        Assert.Equal(new SellerShopDeleteResultResponse(0, 0), await lai.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(Web));
        Assert.Equal(done, await Info(await c.GetAsync(Url(shop, "/delete-requests/current"))));
    }

    [PgFact]
    public async Task Result_IdNgoaiYeuCau_BiBoQua_KhongXoaDongCuaSpKhac()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1));

        // SP 2 (đang có đơn, không thuộc yêu cầu) và id lạ 777: extension báo bậy cũng KHÔNG xoá được dòng của chúng.
        var res = await BaoKetQua(c, shop, info.RequestId, deleted: [1, 2], notDeleted: [777]);

        Assert.Equal(new SellerShopDeleteResultResponse(1, 2), await res.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(Web));
        var con = (await DocHet(c, shop)).Select(p => p.ItemId).ToList();
        Assert.Contains(2L, con);
        Assert.DoesNotContain(1L, con);
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'deleted'", info.RequestId));
    }

    [PgFact]
    public async Task Result_DungGiuaChung_StoppedVaTinNhan_SpChuaBaoVanOutcomeNull()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));

        await BaoKetQua(c, shop, info.RequestId, deleted: [1], notDeleted: [], stopped: true, message: "người dùng bấm Dừng");

        var done = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal(SellerShopDeleteStatuses.Done, done.Status);
        Assert.Equal((1, 0, true), (done.DeletedCount!.Value, done.NotDeletedCount!.Value, done.Stopped!.Value));
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome IS NULL", info.RequestId));   // SP 3: chưa gửi → chưa biết
        Assert.Contains(3L, (await DocHet(c, shop)).Select(p => p.ItemId));
    }

    [PgFact]
    public async Task Result_GuiThemPhanSau_SoDemTinhLaiTuKetQuaTungSp()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));

        await BaoKetQua(c, shop, info.RequestId, deleted: [1], notDeleted: [], stopped: true);
        await BaoKetQua(c, shop, info.RequestId, deleted: [3], notDeleted: []);

        var done = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal((2, 0, false), (done.DeletedCount!.Value, done.NotDeletedCount!.Value, done.Stopped!.Value));
        Assert.Equal([2L, 4, 5, 6], (await DocHet(c, shop)).Select(p => p.ItemId).Order());
    }

    [PgFact]
    public async Task Result_YeuCauDaBiHuy_VanGhiKetQuaVaGoDong_GiuTrangThaiCancelled()
    {
        var (c, shop, _) = await ShopMau();
        var cu = await Info(await Tao(c, shop, 30, 1, 3));
        await Info(await Tao(c, shop, 30, 3));                          // yêu cầu cũ → cancelled

        var res = await BaoKetQua(c, shop, cu.RequestId, deleted: [1], notDeleted: []);   // extension đã xoá xong SP 1 theo yêu cầu cũ

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(1, (await res.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(Web))!.Removed);
        Assert.DoesNotContain(1L, (await DocHet(c, shop)).Select(p => p.ItemId));
        var truyVan = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal(SellerShopDeleteStatuses.Pending, truyVan.Status);   // current vẫn là yêu cầu mới (còn pending)
        Assert.Equal("cancelled", (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", cu.RequestId))!);
        Assert.Equal(1L, await Dem("SELECT deleted_count FROM seller_shop_delete_requests WHERE id = $1", cu.RequestId));
    }

    [PgFact]
    public async Task Result_LoiBodyVaId_400_404()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));
        var khac = ShopMoi();
        await DongBo(c, khac, Sp(1));

        var chong = await BaoKetQua(c, shop, info.RequestId, deleted: [1, 3], notDeleted: [3]);
        Assert.Equal(HttpStatusCode.BadRequest, chong.StatusCode);
        Assert.Equal("ids-overlap", await Loi(chong));
        Assert.Contains(1L, (await DocHet(c, shop)).Select(p => p.ItemId));                        // lỗi thì không gỡ gì

        Assert.Equal(HttpStatusCode.NotFound, (await BaoKetQua(c, shop, info.RequestId + 12345, [1], [])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await BaoKetQua(c, khac, info.RequestId, [1], [])).StatusCode);   // yêu cầu của shop KHÁC
        Assert.Contains(1L, (await DocHet(c, khac)).Select(p => p.ItemId));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync(Url(shop, $"/delete-requests/{info.RequestId}/result"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync(Url(shop, "/delete-requests/abc/result"), new SellerShopDeleteResultRequest([], [], false, null))).StatusCode);
        var nhieu = await BaoKetQua(c, shop, info.RequestId, Enumerable.Range(1, SellerShopLimits.MaxDeleteItems + 1).Select(i => (long)i).ToArray(), []);
        Assert.Equal(HttpStatusCode.BadRequest, nhieu.StatusCode);
    }

    // ─────────────── huỷ ───────────────

    [PgFact]
    public async Task Huy_Pending_ThanhCancelled_LanHai409_IdLaHoacShopKhac404()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));

        var huy = await Info(await c.DeleteAsync(Url(shop, $"/delete-requests/{info.RequestId}")));
        Assert.Equal(SellerShopDeleteStatuses.Cancelled, huy.Status);
        Assert.NotNull(huy.FinishedAt);
        Assert.Equal(huy, await Info(await c.GetAsync(Url(shop, "/delete-requests/current"))));
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(Url(shop, "/delete-requests/pending"))).StatusCode);

        var lai = await c.DeleteAsync(Url(shop, $"/delete-requests/{info.RequestId}"));
        Assert.Equal(HttpStatusCode.Conflict, lai.StatusCode);
        Assert.Equal("delete-request-not-pending", await Loi(lai));

        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync(Url(shop, $"/delete-requests/{info.RequestId + 12345}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync(Url(ShopMoi(), $"/delete-requests/{info.RequestId}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync(Url(shop, "/delete-requests/abc"))).StatusCode);
        Assert.Contains(1L, (await DocHet(c, shop)).Select(p => p.ItemId));                        // huỷ không gỡ SP nào
    }

    [PgFact]
    public async Task Huy_YeuCauDaDone_409()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1));
        await BaoKetQua(c, shop, info.RequestId, [1], []);

        var res = await c.DeleteAsync(Url(shop, $"/delete-requests/{info.RequestId}"));

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal(SellerShopDeleteStatuses.Done, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Status);
    }

    // ─────────────── auth ───────────────

    [PgFact]
    public async Task KhongCoToken_Thi401_MoiRoute()
    {
        await _app.KhachCoTokenAsync();
        var c = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Tao(c, 1, 30, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(Url(1, "/delete-requests/current"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(Url(1, "/delete-requests/pending"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await BaoKetQua(c, 1, 1, [], [])).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.DeleteAsync(Url(1, "/delete-requests/1"))).StatusCode);
    }

    // ═══════════════ Vòng sửa 1 (phản biện 2026-11-27) ═══════════════

    private static async Task<(string Error, List<string> Kinds)> LoiCanhBao(HttpResponseMessage res)
    {
        var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        var kinds = doc.TryGetProperty("warnings", out var w) ? w.EnumerateArray().Select(x => x.GetProperty("kind").GetString()!).ToList() : [];
        return (doc.GetProperty("error").GetString()!, kinds);
    }

    /// <summary>Shop (như ShopMau) nhưng dữ liệu đơn do caller đưa vào — để dựng từng ca cảnh báo.</summary>
    private async Task<(HttpClient C, long Shop, long OrdersShop)> ShopVoiDon(Func<DateTimeOffset, OrderPushItem[]> don)
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        DayDon(ordersShop, don(DateTimeOffset.UtcNow));
        await DongBo(c, shop, Sp(1), Sp(2), Sp(3), Sp(4, "draft"), Sp(5));
        await LamCu(shop, 1, 2, 3, 4);
        Assert.Equal(HttpStatusCode.OK, (await Ghep(c, shop, ordersShop)).StatusCode);
        return (c, shop, ordersShop);
    }

    // ── R1: Hub tự chặn khi dữ liệu xấu ──

    [PgFact]
    public async Task R1_Tao_DuLieuDonXau_409SalesDataWarning_KemKindVaText_KhongLuuYeuCau()
    {
        // Chỉ 2 đơn trong 90 ngày: quá ít đơn để xác nhận ghép đúng + khoảng trống.
        var (c, shop, _) = await ShopVoiDon(now => [Don("A", now.AddDays(-2), "Áo thun B00002"), Don("B", now.AddDays(-90), "Áo thun B00003")]);

        var res = await Tao(c, shop, 30, 1, 3);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var (ma, kinds) = await LoiCanhBao(res);
        Assert.Equal("sales-data-warning", ma);
        Assert.Contains("low-match", kinds);
        Assert.Contains("order-gap", kinds);                      // 28 ngày im lặng từ đầu cửa sổ tới đơn đầu tiên
        var text = JsonDocument.Parse(await (await Tao(c, shop, 30, 1, 3)).Content.ReadAsStringAsync()).RootElement.GetProperty("warnings")[0].GetProperty("text").GetString();
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));
    }

    [PgFact]
    public async Task R1_Tao_KhoangTrong12NgayGiuaHaiDon_Chan_KhongConNgoaiLeShopBanCham()
    {
        // 12 đơn từ -29 đến -23 ngày, im lặng 12 ngày (-23 → -11), rồi 12 đơn từ -11 đến -5,5 ngày: khoảng trống 12 ngày (> 7). Trước vòng sửa 3 ca này "miễn được" bằng AllowOrderGap.
        var (c, shop, _) = await ShopVoiDon(now => [.. Enumerable.Range(0, 12).Select(i => Don("G" + i, now.AddDays(-(29 - i * 0.5)), "Áo thun B00002")),
            .. Enumerable.Range(0, 12).Select(i => Don("H" + i, now.AddDays(-(11 - i * 0.5)), "Áo thun B00002")),
            Don("OLD", now.AddDays(-90), "Áo thun B00003")]);

        var chan = await Tao(c, shop, 30, 1, 3);

        Assert.Equal(HttpStatusCode.Conflict, chan.StatusCode);
        var (ma, kinds) = await LoiCanhBao(chan);
        Assert.Equal("sales-data-warning", ma);
        Assert.Equal(["order-gap"], kinds);
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));
        // DTO không còn trường allowOrderGap: body có gửi thừa trường đó cũng bị bỏ qua, vẫn chặn.
        var thua = await c.PostAsync(Url(shop, "/delete-requests"), new StringContent("{\"itemIds\":[1,3],\"days\":30,\"allowOrderGap\":true}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Conflict, thua.StatusCode);
        Assert.Equal("sales-data-warning", (await LoiCanhBao(thua)).Error);
    }

    // ── Vòng sửa 3: ca probe của phản biện chạy qua HTTP thật (Hub tính từ đơn SQLite + SP Postgres) ──

    [PgFact]
    public async Task T_Probe1_HaiDotDonDon_N30_28Trong30NgayTrong_409OrderGap()
    {
        var (c, shop, _) = await ShopVoiDon(now => [.. Enumerable.Range(0, 10).Select(i => Don("A" + i, now.AddDays(-16).AddMinutes(i), "Áo thun B00002")),
            .. Enumerable.Range(0, 10).Select(i => Don("B" + i, now.AddDays(-2).AddMinutes(i), "Áo thun B00002")), Don("OLD", now.AddDays(-60), "Áo thun B00002")]);

        var res = await Tao(c, shop, 30, 1, 3);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var (ma, kinds) = await LoiCanhBao(res);
        Assert.Equal("sales-data-warning", ma);
        Assert.Equal(["order-gap"], kinds);
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));
    }

    [PgFact]
    public async Task T_Probe4_ChiConDonHuyDoVe_N60_409StaleOrders()
    {
        var (c, shop, _) = await ShopVoiDon(now => [.. Enumerable.Range(21, 60).Select(d => Don("N" + d, now.AddDays(-d), "Áo thun B00002")),
            .. Enumerable.Range(0, 21).Select(d => Don("H" + d, now.AddDays(-d).AddHours(-1), "Áo thun B00002", "Đã hủy"))]);

        var res = await Tao(c, shop, 60, 1, 3);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var (ma, kinds) = await LoiCanhBao(res);
        Assert.Equal("sales-data-warning", ma);
        Assert.Contains("stale-orders", kinds);                                   // OrdersTo cũ (kể cả huỷ) = hôm nay sẽ không bắt được
        Assert.Contains("order-gap", kinds);
    }

    [PgFact]
    public async Task T_Probe5_CoMotDonGioTuongLai_409StaleOrders()
    {
        var (c, shop, _) = await ShopVoiDon(now => [.. Enumerable.Range(20, 40).SelectMany(d => new[] { Don("P" + d, now.AddDays(-d), "Áo thun B00002"), Don("Q" + d, now.AddDays(-d).AddHours(1), "Áo thun B00002") }),
            Don("FUTURE", now.AddDays(30), "Áo thun B00002")]);

        var res = await Tao(c, shop, 30, 1, 3);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var (ma, kinds) = await LoiCanhBao(res);
        Assert.Equal("sales-data-warning", ma);
        Assert.Contains("stale-orders", kinds);
        Assert.Contains("order-gap", kinds);
    }

    [PgFact]
    public async Task T_DonMoiNhatCach9Ngay_LastPushTuoi_409StaleOrders()
    {
        // 26 đơn rải đều từ -9 đến -29,5 ngày (cách 0,82 ngày); ShopVoiDon đẩy đơn NGAY BÂY GIỜ nên lastPushAt tươi giả.
        var (c, shop, _) = await ShopVoiDon(now => [.. Enumerable.Range(0, 26).Select(i => Don("Q" + i, now.AddDays(-(9 + i * 0.82)), "Áo thun B00002")), Don("OLD", now.AddDays(-90), "Áo thun B00003")]);

        var res = await Tao(c, shop, 30, 1, 3);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var kinds = (await LoiCanhBao(res)).Kinds;
        Assert.Equal(["stale-orders", "order-gap"], kinds);          // đoạn cuối 9 ngày vừa là đơn mới nhất quá cũ vừa là khoảng trống > 7 ngày
    }

    [PgFact]
    public async Task PendingDeleteRequests_LietKeMoiYeuCauPending_BoYeuCauDaHuy_VaKhongHetHan()
    {
        var (c, shop, _) = await ShopMau();
        var a = await Info(await Tao(c, shop, 30, 1, 3));
        await using (var conn = await _app.MoDbAsync())
        {
            await using var cmd = new NpgsqlCommand("UPDATE seller_shop_delete_requests SET created_at = now() - interval '48 hours' WHERE id = $1", conn);
            cmd.Parameters.AddWithValue(a.RequestId);
            await cmd.ExecuteNonQueryAsync();
        }

        var res = await c.GetAsync(HubRoutes.SellerShopPendingDeleteRequests);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var ds = (await res.Content.ReadFromJsonAsync<SellerShopPendingDeleteListResponse>())!.Requests;
        Assert.Contains(ds, r => r.RequestId == a.RequestId && r.ShopId == shop && r.Status == SellerShopDeleteStatuses.Pending);

        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync(Url(shop, $"/delete-requests/{a.RequestId}"))).StatusCode);
        var sau = (await (await c.GetAsync(HubRoutes.SellerShopPendingDeleteRequests)).Content.ReadFromJsonAsync<SellerShopPendingDeleteListResponse>())!.Requests;
        Assert.DoesNotContain(sau, r => r.RequestId == a.RequestId);
    }

    [PgFact]
    public async Task S5_GetCurrent_YeuCauCu_KhongTuHetHan_VanPending()
    {
        var (c, shop, _) = await ShopMau();
        var a = await Info(await Tao(c, shop, 30, 1, 3));
        await using (var conn = await _app.MoDbAsync())
        {
            await using var cmd = new NpgsqlCommand("UPDATE seller_shop_delete_requests SET created_at = now() - interval '24 hours 1 minute' WHERE id = $1", conn);
            cmd.Parameters.AddWithValue(a.RequestId);
            await cmd.ExecuteNonQueryAsync();
        }

        // 2026-12-11: yêu cầu xoá KHÔNG còn tự hết hạn sau 24 giờ — chỉ huỷ / xoá xong mới đổi trạng thái.
        var cur = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));

        Assert.Equal(a.RequestId, cur.RequestId);
        Assert.Equal(SellerShopDeleteStatuses.Pending, cur.Status);
        Assert.Null(cur.FinishedAt);
        Assert.Equal("pending", (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", a.RequestId))!);
    }

    [PgFact]
    public async Task R2_KhongCoDonNaoTrongCuaSo_409NoOrdersInWindow()
    {
        // Hub có đơn từ 90 ngày trước nhưng KHÔNG đơn nào trong 30 ngày gần nhất, vừa đẩy (LastPushAt mới).
        var (c, shop, _) = await ShopVoiDon(now => [.. Enumerable.Range(0, 25).Select(i => Don("O" + i, now.AddDays(-(40 + i)), "Áo thun B00002"))]);

        var res = await Tao(c, shop, 30, 1, 3);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var (ma, kinds) = await LoiCanhBao(res);
        Assert.Equal("sales-data-warning", ma);
        Assert.Contains("no-orders-in-window", kinds);
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));
    }

    [PgFact]
    public async Task R1_Pending_DuLieuXauSauKhiTao_409KhongTraItems()
    {
        var (c, shop, ordersShop) = await ShopMau();
        await Info(await Tao(c, shop, 30, 1, 3));

        // Sau khi tạo: shop check đơn bị ghép chung → dữ liệu xấu. Extension lấy pending KHÔNG được nhận danh sách xoá.
        var khac = ShopMoi();
        await DongBo(c, khac, Sp(1));
        await Ghep(c, khac, ordersShop);
        var res = await c.GetAsync(Url(shop, "/delete-requests/pending"));

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("sales-data-warning", (await LoiCanhBao(res)).Error);
        Assert.DoesNotContain("\"items\"", await res.Content.ReadAsStringAsync());
        // current vẫn rẻ và vẫn trả pending (extension kiểm requestId + status trước mỗi lô).
        Assert.Equal("pending", (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Status);
    }

    [PgFact]
    public async Task R1b_Pending_GhepShopDoiSauKhiTao_409OrdersShopChanged()
    {
        var (c, shop, _) = await ShopMau();
        await Info(await Tao(c, shop, 30, 1, 3));
        var moi = TaoShopCheckDon();
        DayDon(moi, DonTinCay(DateTimeOffset.UtcNow, tien: "M"));                 // shop check đơn khác, dữ liệu tốt: chỉ riêng việc ĐỔI ghép đã đủ chặn
        await Ghep(c, shop, moi);

        var res = await c.GetAsync(Url(shop, "/delete-requests/pending"));

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("orders-shop-changed", await Loi(res));
    }

    [PgFact]
    public async Task R1c_YeuCauPendingQua24Gio_TuHuy_PendingLa404_CurrentGhiLyDo_CoTheTaoMoi()
    {
        var (c, shop, _) = await ShopMau();
        var a = await Info(await Tao(c, shop, 30, 1, 3));

        await using (var conn = await _app.MoDbAsync())
        {
            await using var cmd = new NpgsqlCommand("UPDATE seller_shop_delete_requests SET created_at = now() - interval '23 hours 50 minutes' WHERE id = $1", conn);
            cmd.Parameters.AddWithValue(a.RequestId);
            await cmd.ExecuteNonQueryAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(Url(shop, "/delete-requests/pending"))).StatusCode);       // 23h50: còn hạn

        await using (var conn = await _app.MoDbAsync())
        {
            await using var cmd = new NpgsqlCommand("UPDATE seller_shop_delete_requests SET created_at = now() - interval '24 hours 1 minute' WHERE id = $1", conn);
            cmd.Parameters.AddWithValue(a.RequestId);
            await cmd.ExecuteNonQueryAsync();
        }
        var pen = await c.GetAsync(Url(shop, "/delete-requests/pending"));
        Assert.Equal(HttpStatusCode.OK, pen.StatusCode);                                                        // không hết hạn: extension vẫn lấy được yêu cầu
        var cur = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal(SellerShopDeleteStatuses.Pending, cur.Status);
        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync(Url(shop, $"/delete-requests/{a.RequestId}"))).StatusCode);   // vẫn huỷ tay được
        Assert.Equal(HttpStatusCode.OK, (await Tao(c, shop, 30, 1, 3)).StatusCode);                                             // tạo mới bình thường
    }

    // ── R4: verified / unconfirmed ──

    [PgFact]
    public async Task R4_Result_VerifiedFalse_GhiAttempted_UnconfirmedKhongGoDong_BoQuaDanhSachDeleted()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));

        // Đọc lại lỗi: gửi attempted [1, 3] + (bậy) deleted [1] nhưng verified=false → KHÔNG được gỡ dòng nào.
        var res = await BaoKetQua(c, shop, info.RequestId, deleted: [1], notDeleted: [], stopped: true, message: "không xác nhận được", attempted: [1, 3], verified: false);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(new SellerShopDeleteResultResponse(0, 0), await res.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(Web));
        Assert.Equal([1L, 2, 3, 4, 5, 6], (await DocHet(c, shop)).Select(p => p.ItemId).Order());               // không dòng nào bị gỡ
        var cur = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal((SellerShopDeleteStatuses.Unconfirmed, true, "không xác nhận được"), (cur.Status, cur.Stopped!.Value, cur.Message));
        Assert.Null(cur.DeletedCount);
        Assert.Equal(2L, await Dem("SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'attempted'", info.RequestId));
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'deleted'", info.RequestId));
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(Url(shop, "/delete-requests/pending"))).StatusCode);   // unconfirmed không phải pending
    }

    [PgFact]
    public async Task R4_Result_ThieuCoVerified_CoiLaFalse_KhongGoDong()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));

        // Body kiểu CŨ (không có verified / attemptedItemIds) — phải coi là chưa xác nhận.
        var res = await c.PostAsync(Url(shop, $"/delete-requests/{info.RequestId}/result"),
            new StringContent("{\"deletedItemIds\":[1],\"notDeletedItemIds\":[],\"stopped\":false}", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(1L, (await DocHet(c, shop)).Select(p => p.ItemId));
        Assert.Equal(SellerShopDeleteStatuses.Unconfirmed, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Status);
    }

    [PgFact]
    public async Task R4_Unconfirmed_Route_TraIdAttempted_TaoYeuCauMoiVanDuoc_XacNhanLaiThanhDone()
    {
        var (c, shop, _) = await ShopMau();
        var a = await Info(await Tao(c, shop, 30, 1, 3));
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(Url(shop, "/delete-requests/unconfirmed"))).StatusCode);   // chưa có
        await BaoKetQua(c, shop, a.RequestId, [], [], attempted: [1, 3], verified: false);

        var u = (await c.GetFromJsonAsync<SellerShopDeleteUnconfirmed>(Url(shop, "/delete-requests/unconfirmed"), Web))!;
        Assert.Equal((a.RequestId, shop), (u.RequestId, u.ShopId));
        Assert.Equal([1L, 3], u.AttemptedItemIds);

        // Yêu cầu unconfirmed không chặn tạo yêu cầu mới; route unconfirmed vẫn trả yêu cầu cũ dù current đã là yêu cầu mới.
        var b = await Info(await Tao(c, shop, 30, 3));
        Assert.Equal(SellerShopDeleteStatuses.Pending, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Status);
        Assert.Equal(a.RequestId, (await c.GetFromJsonAsync<SellerShopDeleteUnconfirmed>(Url(shop, "/delete-requests/unconfirmed"), Web))!.RequestId);
        Assert.Equal(SellerShopDeleteStatuses.Unconfirmed, (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", a.RequestId))!);

        // Xác nhận lại: SP 1 đã mất, SP 3 còn → verified=true: gỡ dòng 1, done, không còn unconfirmed.
        var res = await BaoKetQua(c, shop, a.RequestId, deleted: [1], notDeleted: [3], attempted: [1, 3], verified: true);
        Assert.Equal(1, (await res.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(Web))!.Removed);
        Assert.Equal(new[] { 2L, 3, 4, 5, 6 }, (await DocHet(c, shop)).Select(p => p.ItemId).Order());
        Assert.Equal(SellerShopDeleteStatuses.Done, (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", a.RequestId))!);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(Url(shop, "/delete-requests/unconfirmed"))).StatusCode);
        Assert.Equal(SellerShopDeleteStatuses.Pending, (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", b.RequestId))!);
    }

    [PgFact]
    public async Task R4_Result_YeuCauCancelledVaDone_VerifiedFalse_CancelledThanhUnconfirmed_DoneGiuNguyen()
    {
        var (c, shop, _) = await ShopMau();
        var cu = await Info(await Tao(c, shop, 30, 1, 3));
        var moi = await Info(await Tao(c, shop, 30, 3));                          // cu → cancelled

        await BaoKetQua(c, shop, cu.RequestId, [], [], attempted: [1], verified: false);       // extension đã gửi lệnh xoá trước khi bị thay
        Assert.Equal(SellerShopDeleteStatuses.Unconfirmed, (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", cu.RequestId))!);

        await BaoKetQua(c, shop, moi.RequestId, [3], [], attempted: [3], verified: true);       // done
        var lai = await BaoKetQua(c, shop, moi.RequestId, [], [], attempted: [3], verified: false);   // báo trễ: không được lùi trạng thái
        Assert.Equal(HttpStatusCode.OK, lai.StatusCode);
        Assert.Equal(SellerShopDeleteStatuses.Done, (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", moi.RequestId))!);
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'deleted'", moi.RequestId));
    }

    [PgFact]
    public async Task R4_Result_AttemptedKhongDeKetQuaDaBiet_VaIdNgoaiYeuCauDuocDem()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));
        await BaoKetQua(c, shop, info.RequestId, [1], [3], attempted: [1, 3], verified: true);            // đã biết: 1 deleted, 3 not-deleted → done

        var res = await BaoKetQua(c, shop, info.RequestId, [], [], attempted: [1, 3, 999], verified: false);

        Assert.Equal(1, (await res.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(Web))!.IgnoredNotInRequest);
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'deleted'", info.RequestId));
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_request_items WHERE request_id = $1 AND outcome = 'not-deleted'", info.RequestId));
    }

    // ── R7: SP đã gỡ cứng vẫn tính vào tỉ lệ khớp ──

    [PgFact]
    public async Task R7_XoaThatQuaResult_SpDaGoCungVanTinhVaoTiLeKhop()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        var now = DateTimeOffset.UtcNow;
        // 120 đơn SKU B00001 (dày suốt 30 ngày gần nhất) + 40 đơn SKU B00004 (cách đây 35–55 ngày). Yêu cầu xoá Days = 30 (tối thiểu): SP 4 không bán trong 30 ngày → đủ điều kiện; dữ liệu đơn tốt.
        DayDon(ordersShop, [.. Enumerable.Range(0, 120).Select(i => Don("N" + i, now.AddDays(-(0.1 + i * 0.25)), "Áo thun B00001")),
            .. Enumerable.Range(0, 40).Select(i => Don("F" + i, now.AddDays(-(35 + i * 0.5)), "Áo thun B00004"))]);
        await DongBo(c, shop, Sp(1), Sp(4));
        await LamCu(shop, 1, 4);
        await Ghep(c, shop, ordersShop);
        Assert.Equal(new SellerShopOrderMatch(160, 160, 160), (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales?days=60"), Web))!.Match);

        var info = await Info(await Tao(c, shop, 30, 4));
        Assert.Equal(1, info.RequestedCount);
        await BaoKetQua(c, shop, info.RequestId, deleted: [4], notDeleted: [], attempted: [4], verified: true);

        Assert.DoesNotContain(4L, (await DocHet(c, shop)).Select(p => p.ItemId));                       // dòng SP 4 đã gỡ hẳn
        // Không có R7 thì 40 đơn SKU B00004 thành "không khớp" → 120/160 và dần chặn các lần xoá sau. Có R7: vẫn 160/160.
        Assert.Equal(new SellerShopOrderMatch(160, 160, 160), (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales?days=60"), Web))!.Match);
    }

    [PgFact]
    public async Task R7_DongBiGoCungVoiOutcomeDeleted_DongGopSkuVaoMatch()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        var now = DateTimeOffset.UtcNow;
        DayDon(ordersShop, [.. Enumerable.Range(0, 40).Select(i => Don("T" + i, now.AddDays(-(0.5 + i * 0.7)), i < 10 ? "Áo thun B00001" : "Áo thun B00004"))]);
        await DongBo(c, shop, Sp(1), Sp(4));
        await Ghep(c, shop, ordersShop);
        // Dựng thẳng trạng thái "SP 4 đã xoá thật": yêu cầu done + item outcome deleted + dòng SP bị gỡ.
        await using (var conn = await _app.MoDbAsync())
        {
            foreach (var sql in new[]
            {
                "INSERT INTO seller_shop_delete_requests (id, shop_id, status, days) VALUES (777000, $1, 'done', 30)",
                "INSERT INTO seller_shop_delete_request_items (request_id, item_id, sku, name, outcome) VALUES (777000, 4, 'B00004', 'Áo thun B00004', 'deleted')",
                "DELETE FROM seller_shop_products WHERE shop_id = $1 AND item_id = 4",
            })
            {
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue(shop);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        var r = (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales?days=30"), Web))!;

        Assert.Equal(new SellerShopOrderMatch(40, 40, 40), r.Match);               // SKU B00004 vẫn tính dù dòng SP đã gỡ
        Assert.Equal([1L], r.Items.Select(i => i.ItemId));                         // nhưng KHÔNG hiện lại thành một SP có số liệu bán
    }

    [PgFact]
    public async Task R7_OutcomeNotDeletedHoacAttempted_KhongTinhLaSpDaMat()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        var now = DateTimeOffset.UtcNow;
        DayDon(ordersShop, [.. Enumerable.Range(0, 40).Select(i => Don("T" + i, now.AddDays(-(0.5 + i * 0.7)), i < 10 ? "Áo thun B00001" : "Áo thun B00004"))]);
        await DongBo(c, shop, Sp(1));
        await Ghep(c, shop, ordersShop);
        await using (var conn = await _app.MoDbAsync())
        {
            foreach (var sql in new[]
            {
                "INSERT INTO seller_shop_delete_requests (id, shop_id, status, days) VALUES (777001, $1, 'unconfirmed', 30)",
                "INSERT INTO seller_shop_delete_request_items (request_id, item_id, sku, name, outcome) VALUES (777001, 4, 'B00004', 'Áo thun B00004', 'attempted'), (777001, 5, 'B00004', 'x', 'not-deleted')",
            })
            {
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue(shop);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        var r = (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales?days=30"), Web))!;

        Assert.Equal(new SellerShopOrderMatch(40, 40, 10), r.Match);
    }

    [PgFact]
    public async Task R4_KhongCoToken_Thi401_RouteUnconfirmed()
    {
        await _app.KhachCoTokenAsync();
        var c = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(Url(1, "/delete-requests/unconfirmed"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await (await _app.KhachCoTokenAsync()).GetAsync($"{HubRoutes.SellerShops}/abc/delete-requests/unconfirmed")).StatusCode);
    }

    // ── T5: yêu cầu xoá cần Days >= MinDeleteDays (30) ──

    [PgFact]
    public async Task T5_Tao_DaysDuoi30_400DaysTooShort_Days30VaoDuoc_TruocKhiDocSales()
    {
        var (c, shop, _) = await ShopMau();

        foreach (var days in new[] { 1, 7, 14, 29 })
        {
            var res = await Tao(c, shop, days, 1, 3);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("days-too-short", await Loi(res));
        }
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));
        Assert.Equal(HttpStatusCode.OK, (await Tao(c, shop, SellerShopLimits.MinDeleteDays, 1, 3)).StatusCode);        // đúng 30: vào được
        Assert.Equal(30, SellerShopLimits.MinDeleteDays);
        // Lỗi khoảng khác vẫn giữ mã cũ: ngoài 1..3650 là "days", không phải "days-too-short".
        Assert.Equal("days", await Loi(await Tao(c, shop, 0, 1)));
    }

    [PgFact]
    public async Task T5_Tao_DaysNgan_ChanTruocKhiDocSales_KhongPhaiLoi404Hay409Khac()
    {
        // Shop chưa ghép shop check đơn (đường tạo sẽ trả 409 orders-shop-not-linked) và id không tồn tại: Days ngắn vẫn là 400 days-too-short — kiểm trước mọi thứ cần đọc dữ liệu.
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1));

        var chuaGhep = await Tao(c, shop, 10, 1);
        var khongCoShop = await Tao(c, ShopMoi(), 10, 1);

        Assert.Equal(HttpStatusCode.BadRequest, chuaGhep.StatusCode);
        Assert.Equal("days-too-short", await Loi(chuaGhep));
        Assert.Equal(HttpStatusCode.BadRequest, khongCoShop.StatusCode);
        Assert.Equal("days-too-short", await Loi(khongCoShop));
        Assert.Equal("orders-shop-not-linked", await Loi(await Tao(c, shop, 30, 1)));                                   // Days đủ thì mới tới đường cũ
    }

    [PgFact]
    public async Task T5_Pending_YeuCauCuDaysDuoi30_409DaysTooShort_KhongTraItems_CurrentVanThay()
    {
        var (c, shop, _) = await ShopMau();
        var info = await Info(await Tao(c, shop, 30, 1, 3));
        await using (var conn = await _app.MoDbAsync())                                                                  // giả lập yêu cầu tạo từ trước khi có luật
        {
            await using var cmd = new NpgsqlCommand("UPDATE seller_shop_delete_requests SET days = 10 WHERE id = $1", conn);
            cmd.Parameters.AddWithValue(info.RequestId);
            await cmd.ExecuteNonQueryAsync();
        }

        var res = await c.GetAsync(Url(shop, "/delete-requests/pending"));

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal("days-too-short", JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain("\"items\"", body);
        Assert.Equal(SellerShopDeleteStatuses.Pending, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Status);       // current rẻ, không lọc lại: vẫn thấy pending
        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync(Url(shop, $"/delete-requests/{info.RequestId}"))).StatusCode);                  // và app vẫn huỷ được
    }

    [PgFact]
    public async Task T5_Pending_Days30_VanGiaoBinhThuong()
    {
        var (c, shop, _) = await ShopMau();
        await Info(await Tao(c, shop, 30, 1, 3));

        var pending = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;

        Assert.Equal([1L, 3], pending.Items.Select(i => i.ItemId));
    }

    // ═══════════════ Đợt 2b: chế độ xoá thủ công (mode = manual) ═══════════════

    private static Task<HttpResponseMessage> TaoThuCong(HttpClient c, long shop, params long[] ids) =>
        c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest(ids, 0, SellerShopDeleteModes.Manual));

    private async Task<string> ModeTrongDb(long requestId) => (string)(await Dem2("SELECT mode FROM seller_shop_delete_requests WHERE id = $1", requestId))!;

    [PgFact]
    public async Task Manual_KhongCanGhepShop_KhongDocSales_Days0HopLe_LuuDays0VaOrdersShopNull()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1), Sp(2), Sp(3));                       // KHÔNG ghép shop check đơn, SP "mới về app" (unsold sẽ loại too-new)

        var info = await Info(await TaoThuCong(c, shop, 1, 2));

        Assert.Equal((SellerShopDeleteModes.Manual, 0, SellerShopDeleteStatuses.Pending, 2, 0), (info.Mode, info.Days, info.Status, info.RequestedCount, info.ExcludedCount));
        Assert.Equal(SellerShopDeleteModes.Manual, await ModeTrongDb(info.RequestId));
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE id = $1 AND orders_shop_id IS NULL AND days = 0", info.RequestId));
        Assert.Equal(SellerShopDeleteModes.Manual, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Mode);

        var pending = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal((SellerShopDeleteModes.Manual, 0), (pending.Mode, pending.Days));
        Assert.Equal([1L, 2], pending.Items.Select(i => i.ItemId));
        Assert.Empty(pending.Excluded);
    }

    [PgFact]
    public async Task Manual_BoQuaDays_AnyValue_DuLuuDays0()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1));
        foreach (var days in new[] { 0, 5, 29, -3, 99999 })
        {
            var info = await Info(await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest([1], days, "manual")));
            Assert.Equal(0, info.Days);
        }
    }

    [PgFact]
    public async Task Manual_KhongBiCanhBaoDuLieuChan_UnsoldCungShopThiBiChan()
    {
        // Dữ liệu đơn rất xấu (2 đơn): unsold bị 409 sales-data-warning, manual không đọc sales nên qua.
        var (c, shop, _) = await ShopVoiDon(now => [Don("A", now.AddDays(-2), "Áo thun B00002"), Don("B", now.AddDays(-90), "Áo thun B00003")]);

        Assert.Equal("sales-data-warning", await Loi(await Tao(c, shop, 30, 1, 3)));
        var info = await Info(await TaoThuCong(c, shop, 1, 2, 3));                 // gồm SP 2 vừa bán 2 ngày trước: thủ công vẫn cho (user tự chịu — app đã cảnh báo)

        Assert.Equal(3, info.RequestedCount);
        var pending = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal([1L, 2, 3], pending.Items.Select(i => i.ItemId));
    }

    [PgFact]
    public async Task Manual_VanLocLai_NotFoundGoneNotLive_KhongLotSpKhongDuDieuKien()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1), Sp(2, "draft"), Sp(3), Sp(4));
        await DongBo(c, shop, Sp(1), Sp(2, "draft"), Sp(4));                       // SP 3 mất (gone_at)

        var info = await Info(await TaoThuCong(c, shop, 1, 2, 3, 4));

        Assert.Equal((2, 2), (info.RequestedCount, info.ExcludedCount));             // chỉ 1 và 4 (live, chưa mất)
        var pending = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal([1L, 4], pending.Items.Select(i => i.ItemId));

        // Sau khi tạo: SP 4 thành nháp, SP 1 bị gỡ dòng → pending loại đúng lý do.
        await using (var conn = await _app.MoDbAsync())
        {
            foreach (var sql in new[] { "UPDATE seller_shop_products SET status = 'draft' WHERE shop_id = $1 AND item_id = 4;", "DELETE FROM seller_shop_products WHERE shop_id = $1 AND item_id = 1;" })
            {
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue(shop);
                await cmd.ExecuteNonQueryAsync();
            }
        }
        var sau = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Empty(sau.Items);
        Assert.Equal([(1L, "not-found"), (4L, "not-live")], sau.Excluded.Select(e => (e.ItemId, e.Reason)));
    }

    [PgFact]
    public async Task Manual_KhongSpNaoDuDieuKien_409NoEligible_IdNgoaiShop_400_GiuChotCoBan()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var khac = ShopMoi();
        await DongBo(c, shop, Sp(1, "draft"));
        await DongBo(c, khac, Sp(100));

        var none = await TaoThuCong(c, shop, 1);
        Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);
        Assert.Equal("no-eligible-items", await Loi(none));
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));

        Assert.Equal("items-not-in-shop", await Loi(await TaoThuCong(c, shop, 1, 100)));          // 100 thuộc shop khác
        Assert.Equal("items-not-in-shop", await Loi(await TaoThuCong(c, shop, 999_999)));
        Assert.Equal("items-required", await Loi(await TaoThuCong(c, shop)));
        Assert.Equal("duplicate-items", await Loi(await TaoThuCong(c, shop, 1, 1)));
        Assert.Equal("item-id", await Loi(await TaoThuCong(c, shop, 0)));
        Assert.Equal("too-many-items", await Loi(await TaoThuCong(c, shop, Enumerable.Range(1, SellerShopLimits.MaxDeleteItems + 1).Select(i => (long)i).ToArray())));
        Assert.Equal(HttpStatusCode.NotFound, (await TaoThuCong(c, ShopMoi(), 1)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"{HubRoutes.SellerShops}/abc/delete-requests", new SellerShopDeleteCreateRequest([1], 0, "manual"))).StatusCode);
    }

    [PgFact]
    public async Task Mode_La_400Mode_KhongLuuGi_ThieuModeVaUnsoldTuongDuong()
    {
        var (c, shop, _) = await ShopMau();

        foreach (var la in new[] { "Manual", "MANUAL", "delete-all", "", " ", "unsold " })
        {
            var res = await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest([1, 3], 30, la));
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("mode", await Loi(res));
        }
        Assert.Equal(0L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1", shop));

        // Body KHÔNG có trường mode (app cũ) = unsold: pending hồi quy mọi chốt cũ.
        var thieu = await c.PostAsync(Url(shop, "/delete-requests"), new StringContent("{\"itemIds\":[1,3],\"days\":30}", System.Text.Encoding.UTF8, "application/json"));
        var info = await Info(thieu);
        Assert.Equal((SellerShopDeleteModes.Unsold, 30, 2), (info.Mode, info.Days, info.RequestedCount));
        Assert.Equal(SellerShopDeleteModes.Unsold, await ModeTrongDb(info.RequestId));
        // Mode "unsold" tường minh cũng y hệt.
        var rieng = await Info(await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest([1, 3], 30, "unsold")));
        Assert.Equal(SellerShopDeleteModes.Unsold, rieng.Mode);
    }

    [PgFact]
    public async Task ThieuMode_GiuMoiChotUnsold_DaysNgan_ChuaGhep_CanhBao_SpMoi()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1));
        string Body(int days) => $"{{\"itemIds\":[1],\"days\":{days}}}";
        async Task<HttpResponseMessage> Gui(int days) =>
            await c.PostAsync(Url(shop, "/delete-requests"), new StringContent(Body(days), System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal("days-too-short", await Loi(await Gui(10)));                    // thiếu mode: Days ngắn vẫn bị chặn
        Assert.Equal("days", await Loi(await Gui(0)));                               // Days 0 CHỈ hợp lệ ở manual
        Assert.Equal("orders-shop-not-linked", await Loi(await Gui(30)));            // và vẫn đòi ghép shop check đơn

        var (c2, shop2, _) = await ShopVoiDon(now => [Don("A", now.AddDays(-2), "Áo thun B00002"), Don("B", now.AddDays(-90), "Áo thun B00003")]);
        var xau = await c2.PostAsync(Url(shop2, "/delete-requests"), new StringContent(Body(30).Replace("[1]", "[1,3]"), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal("sales-data-warning", await Loi(xau));                          // và vẫn bị cảnh báo dữ liệu chặn

        var (c3, shop3, _) = await ShopMau();
        var moi = await c3.PostAsync(Url(shop3, "/delete-requests"), new StringContent("{\"itemIds\":[5],\"days\":30}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal("no-eligible-items", await Loi(moi));                           // SP 5 mới về app: too-new, vẫn lọc
    }

    [PgFact]
    public async Task MotPendingMoiShop_XuyenCheDo_ManualHuyUnsoldVaNguocLai()
    {
        var (c, shop, _) = await ShopMau();
        var a = await Info(await Tao(c, shop, 30, 1, 3));                              // unsold
        var b = await Info(await TaoThuCong(c, shop, 1, 2));                            // manual huỷ unsold
        Assert.Equal("cancelled", (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", a.RequestId))!);
        Assert.Equal(b.RequestId, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).RequestId);

        var d = await Info(await Tao(c, shop, 30, 1, 3));                              // unsold huỷ manual
        Assert.Equal("cancelled", (string)(await Dem2("SELECT status FROM seller_shop_delete_requests WHERE id = $1", b.RequestId))!);
        Assert.Equal(1L, await Dem("SELECT count(*) FROM seller_shop_delete_requests WHERE shop_id = $1 AND status = 'pending'", shop));
        Assert.Equal(SellerShopDeleteModes.Unsold, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Mode);
        Assert.Equal(d.RequestId, (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!.RequestId);
    }

    [PgFact]
    public async Task Manual_Pending_KhongBiAnhHuongBoiGhepShopDoi_HayBoGhep_VaVanHetHan24Gio()
    {
        var (c, shop, ordersShop) = await ShopMau();
        var info = await Info(await TaoThuCong(c, shop, 1, 3));

        Assert.Equal(HttpStatusCode.OK, (await Ghep(c, shop, null)).StatusCode);                              // bỏ ghép: unsold sẽ 409 orders-shop-not-linked
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(Url(shop, "/delete-requests/pending"))).StatusCode);
        var moi = TaoShopCheckDon();
        Assert.Equal(HttpStatusCode.OK, (await Ghep(c, shop, moi)).StatusCode);                               // ghép sang shop khác: unsold sẽ 409 orders-shop-changed
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(Url(shop, "/delete-requests/pending"))).StatusCode);
        Assert.Equal(SellerShopDeleteStatuses.Pending, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Status);

        await using (var conn = await _app.MoDbAsync())                                                         // không còn hạn 24 giờ cho manual
        {
            await using var cmd = new NpgsqlCommand("UPDATE seller_shop_delete_requests SET created_at = now() - interval '24 hours 1 minute' WHERE id = $1", conn);
            cmd.Parameters.AddWithValue(info.RequestId);
            await cmd.ExecuteNonQueryAsync();
        }
        var het = await c.GetAsync(Url(shop, "/delete-requests/pending"));
        Assert.Equal(HttpStatusCode.OK, het.StatusCode);
        var cur = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal((SellerShopDeleteStatuses.Pending, SellerShopDeleteModes.Manual), (cur.Status, cur.Mode));
    }

    [PgFact]
    public async Task Manual_Result_VerifiedGoDong_UnverifiedKhongGo_UnconfirmedRoute()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1), Sp(2), Sp(3));
        var a = await Info(await TaoThuCong(c, shop, 1, 2));

        await BaoKetQua(c, shop, a.RequestId, [], [], attempted: [1, 2], verified: false);
        Assert.Equal([1L, 2, 3], (await DocHet(c, shop)).Select(p => p.ItemId).Order());                 // chưa xác nhận: không gỡ
        var u = (await c.GetFromJsonAsync<SellerShopDeleteUnconfirmed>(Url(shop, "/delete-requests/unconfirmed"), Web))!;
        Assert.Equal([1L, 2], u.AttemptedItemIds);
        Assert.Equal(SellerShopDeleteModes.Manual, (await Info(await c.GetAsync(Url(shop, "/delete-requests/current")))).Mode);

        await BaoKetQua(c, shop, a.RequestId, deleted: [1], notDeleted: [2], attempted: [1, 2], verified: true);
        Assert.Equal([2L, 3], (await DocHet(c, shop)).Select(p => p.ItemId).Order());
        var done = await Info(await c.GetAsync(Url(shop, "/delete-requests/current")));
        Assert.Equal((SellerShopDeleteStatuses.Done, 1, 1, SellerShopDeleteModes.Manual), (done.Status, done.DeletedCount!.Value, done.NotDeletedCount!.Value, done.Mode));
    }

    [PgFact]
    public async Task Manual_R7_SpDaGoCung_VanTinhVaoTiLeKhop()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        var now = DateTimeOffset.UtcNow;
        DayDon(ordersShop, [.. Enumerable.Range(0, 40).Select(i => Don("T" + i, now.AddDays(-(0.5 + i * 0.7)), i < 10 ? "Áo thun B00001" : "Áo thun B00004"))]);
        await DongBo(c, shop, Sp(1), Sp(4));
        await Ghep(c, shop, ordersShop);
        var info = await Info(await TaoThuCong(c, shop, 4));                                              // SP 4 đang bán chạy: thủ công vẫn xoá được
        await BaoKetQua(c, shop, info.RequestId, deleted: [4], notDeleted: [], attempted: [4], verified: true);

        Assert.DoesNotContain(4L, (await DocHet(c, shop)).Select(p => p.ItemId));
        Assert.Equal(new SellerShopOrderMatch(40, 40, 40), (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales?days=30"), Web))!.Match);
    }

    [PgFact]
    public async Task Migration12_ThemCotMode_MacDinhUnsold_ChayLaiVoHai_HangCuGiuUnsold()
    {
        var db = "hub_mig12_" + Guid.NewGuid().ToString("N");
        PgAdmin.Exec($"CREATE DATABASE \"{db}\";");
        var conn = new NpgsqlConnectionStringBuilder(PgAdmin.ConnString) { Database = db, Pooling = false }.ConnectionString;
        try
        {
            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);
            async Task Exec(string sql)
            {
                await using var c = new NpgsqlConnection(conn);
                await c.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, c);
                await cmd.ExecuteNonQueryAsync();
            }
            async Task<object?> One(string sql)
            {
                await using var c = new NpgsqlConnection(conn);
                await c.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, c);
                return await cmd.ExecuteScalarAsync();
            }
            Assert.Equal(ProductDb.LatestMigrationVersion, (int)(await One("SELECT max(version) FROM schema_version"))!);   // 13 = migration của đọc dần vòng sửa 2 (removed_at); 10 / 12 vẫn được kiểm riêng bên dưới
            // Đưa về hình trước migration 12 (DB đã deploy bản 11): bỏ cột + bản ghi version 12, có một yêu cầu cũ.
            await Exec("ALTER TABLE seller_shop_delete_requests DROP COLUMN mode; DELETE FROM schema_version WHERE version = 12; INSERT INTO seller_shop_delete_requests (shop_id, status, days) VALUES (1, 'pending', 30);");
            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);
            Assert.Equal("unsold", (string)(await One("SELECT mode FROM seller_shop_delete_requests"))!);
            Assert.Equal(1L, await One("SELECT count(*) FROM schema_version WHERE version = 12"));

            // Ép chạy lại thân migration 12: IF NOT EXISTS → không lỗi, không đè mode đã có.
            await Exec("UPDATE seller_shop_delete_requests SET mode = 'manual'; DELETE FROM schema_version WHERE version = 12;");
            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);
            Assert.Equal("manual", (string)(await One("SELECT mode FROM seller_shop_delete_requests"))!);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            try { PgAdmin.Exec($"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE);"); } catch { }
        }
    }
}
