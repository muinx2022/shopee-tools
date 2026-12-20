using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shopee.Core.Coordination;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// GĐ15 "Shopee Product Man" — host thật + Postgres thật (fixture của <see cref="HarvestedProductsHttpTests"/>): migration 9 (idempotent,
/// backfill), <c>first_seen_at</c> giữ qua các lượt đồng bộ, ghép shop bán ↔ shop check đơn (<c>PUT orders-shop</c>), danh sách shop
/// check đơn không lộ mật khẩu, và <c>GET sales</c> (409 khi chưa ghép, ghép đơn SQLite ↔ SP Postgres).
/// </summary>
public sealed class SellerShopSalesHttpTests : IClassFixture<HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly HarvestHubApp _app;

    public SellerShopSalesHttpTests(HarvestHubApp app) => _app = app;

    private static long ShopMoi() => Random.Shared.NextInt64(100_000_000, 900_000_000);

    private static string Url(long shop, string tail = "") => $"{HubRoutes.SellerShops}/{shop}{tail}";

    private static SellerShopProductItem Sp(long itemId, string? sku, string name = "Ao", string status = "live") =>
        new(itemId, name, sku, status, 99000, 129000, 10, "c" + itemId, null);

    private static async Task DongBo(HttpClient c, long shop, params SellerShopProductItem[] items)
    {
        var r = new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, true, "shop-ban", 1, [SellerShopStatuses.Live, SellerShopStatuses.Draft], [.. items]);
        var res = await c.PostAsJsonAsync(Url(shop, "/sync"), r);
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> Ghep(HttpClient c, long shop, long? ordersShop) =>
        c.PutAsJsonAsync(Url(shop, "/orders-shop"), new SellerShopOrdersShopRequest(ordersShop));

    private static async Task<List<SellerShopProduct>> DocHet(HttpClient c, long shop) =>
        (await c.GetFromJsonAsync<SellerShopProductsPage>(Url(shop, "/products?includeGone=true"), Web))!.Items;

    private long TaoShopCheckDon(string ten = "Shop check đơn") =>
        _app.Services.GetRequiredService<HubDatabase>().GetOrCreateShopByUsername("u-" + Guid.NewGuid().ToString("N"), ten);

    private void DayDon(long ordersShop, params OrderPushItem[] dons) =>
        _app.Services.GetRequiredService<HubDatabase>().UpsertOrders(ordersShop, dons);

    private static OrderPushItem Don(string sn, DateTimeOffset luc, string itemsJson, string status = "Hoàn thành", string? cancelReason = null,
        string? sku = null) =>
        new() { OrderSn = sn, CreatedAt = luc.ToString("o"), ItemsJson = itemsJson, Status = status, CancelReason = cancelReason, Sku = sku };

    private static string Items(params string[] names) =>
        "[" + string.Join(",", names.Select(n => $"{{\"name\":\"{n}\",\"variation\":\"M\",\"amount\":\"1\",\"image\":\"\"}}")) + "]";

    // ─────────────── migration 9 ───────────────

    /// <summary>DB đã ở bản trước GĐ15 (có SP, chưa có cột mới): migration 9 thêm cột, backfill first_seen_at = synced_at, chạy lại vô hại,
    /// không đè first_seen_at đã có.</summary>
    [PgFact]
    public async Task Migration9_ThemCot_BackfillBangSyncedAt_ChayLaiVoHai_KhongDeMocDaCo()
    {
        var db = "hub_mig9_" + Guid.NewGuid().ToString("N");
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
            // Đưa về hình trước migration 9: bỏ cột mới + bản ghi version 9, có hai SP cũ.
            await Exec(@"ALTER TABLE seller_shops DROP COLUMN orders_shop_id;
ALTER TABLE seller_shop_products DROP COLUMN first_seen_at;
DELETE FROM schema_version WHERE version = 9;
INSERT INTO seller_shops (shop_id, shop_name) VALUES (1, 'x');
INSERT INTO seller_shop_products (shop_id, item_id, parent_sku, status, synced_at) VALUES
  (1, 10, 'B1', 'live', '2026-05-01T00:00:00Z'), (1, 11, 'B2', 'live', '2026-06-01T00:00:00Z');");

            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);

            Assert.Equal(1L, await One("SELECT count(*) FROM information_schema.columns WHERE table_name = 'seller_shops' AND column_name = 'orders_shop_id'"));
            Assert.Equal(1L, await One("SELECT count(*) FROM information_schema.columns WHERE table_name = 'seller_shop_products' AND column_name = 'first_seen_at'"));
            Assert.Equal(2L, await One("SELECT count(*) FROM seller_shop_products WHERE first_seen_at = synced_at"));

            // Mốc đã có không bị migration chạy lại đè; bản ghi version 9 xoá đi để ÉP chạy lại thân migration.
            await Exec("UPDATE seller_shop_products SET first_seen_at = '2026-01-01T00:00:00Z' WHERE item_id = 10; DELETE FROM schema_version WHERE version = 9;");
            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);
            Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                ((DateTime)(await One("SELECT first_seen_at FROM seller_shop_products WHERE item_id = 10"))!).ToUniversalTime());
            Assert.Equal("B1", (string)(await One("SELECT parent_sku FROM seller_shop_products WHERE item_id = 10"))!);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            try { PgAdmin.Exec($"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE);"); } catch { }
        }
    }

    // ─────────────── first_seen_at ───────────────

    private static async Task<Dictionary<long, SellerShopProduct>> TheoId(HttpClient c, long shop) =>
        (await DocHet(c, shop)).ToDictionary(p => p.ItemId);

    /// <summary>first_seen_at = mốc bắt đầu đợt ĐANG HOẠT ĐỘNG hiện tại: giữ qua các lượt khi SP cứ ở nguyên trạng thái live, đặt lại khi SP quay lại.</summary>
    [PgFact]
    public async Task FirstSeenAt_DatLanDau_LiveLienTucThiGiu_KhiLiveSangDraftCungGiu()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1, "B1"), Sp(2, "B2"));
        var lan1 = await TheoId(c, shop);
        Assert.All(lan1.Values, p => Assert.NotNull(p.FirstSeenAt));

        await Task.Delay(30);
        await DongBo(c, shop, Sp(1, "B1"), Sp(2, "B2", status: "draft"));      // SP 1 live→live; SP 2 live→draft
        var lan2 = await TheoId(c, shop);

        Assert.True(lan2[1].SyncedAt > lan1[1].SyncedAt);                     // đã upsert lại thật
        Assert.Equal(lan1[1].FirstSeenAt, lan2[1].FirstSeenAt);               // live → live: giữ
        Assert.Equal(lan1[2].FirstSeenAt, lan2[2].FirstSeenAt);               // live → draft: giữ (chưa quay lại hoạt động)
    }

    [PgFact]
    public async Task FirstSeenAt_DraftSangLive_CungId_DatLai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1, "B1", status: "draft"), Sp(2, "B2", status: "draft"));
        var lan1 = await TheoId(c, shop);

        await Task.Delay(30);
        await DongBo(c, shop, Sp(1, "B1"), Sp(2, "B2", status: "draft"));       // SP 1 draft→live; SP 2 draft→draft
        var lan2 = await TheoId(c, shop);

        Assert.True(lan2[1].FirstSeenAt > lan1[1].FirstSeenAt);               // vừa lên live: đợt hoạt động mới
        Assert.Equal(lan1[2].FirstSeenAt, lan2[2].FirstSeenAt);               // draft → draft: giữ
        Assert.Equal(lan2[1].SyncedAt, lan2[1].FirstSeenAt);                  // đặt đúng lúc lượt đồng bộ này (cùng now() của giao dịch)
    }

    [PgFact]
    public async Task FirstSeenAt_SpMatRoiQuayLai_DatLai_KeCaKhiVeLaiDungTrangThaiCu()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(1, "B1"), Sp(2, "B2"), Sp(3, "B3", status: "draft"));
        var lan1 = await TheoId(c, shop);

        await Task.Delay(30);
        await DongBo(c, shop, Sp(1, "B1"));                                     // SP 2 (live) và SP 3 (draft) cùng mất
        Assert.NotNull((await TheoId(c, shop))[2].GoneAt);
        await Task.Delay(30);
        await DongBo(c, shop, Sp(1, "B1"), Sp(2, "B2"), Sp(3, "B3", status: "draft"));   // cả hai quay lại với đúng trạng thái cũ
        var lan3 = await TheoId(c, shop);

        Assert.Equal(lan1[1].FirstSeenAt, lan3[1].FirstSeenAt);               // SP 1 chưa hề mất: giữ
        Assert.True(lan3[2].FirstSeenAt > lan1[2].FirstSeenAt);               // gone → live: đặt lại
        Assert.True(lan3[3].FirstSeenAt > lan1[3].FirstSeenAt);               // gone → draft: cũng đặt lại (dòng cũ có gone_at)
        Assert.All([lan3[2], lan3[3]], p => Assert.Null(p.GoneAt));
    }

    // ─────────────── ghép shop ───────────────

    [PgFact]
    public async Task Ghep_ShopKhongCo404_ShopCheckDonKhongCo400_Ghep200_BoGhep_GiuQuaDongBoLai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();

        var chuaCo = await Ghep(c, shop, ordersShop);                                          // shop bán chưa từng đồng bộ
        Assert.Equal(HttpStatusCode.NotFound, chuaCo.StatusCode);
        await DongBo(c, shop, Sp(1, "B1"));

        var khongCo = await Ghep(c, shop, ordersShop + 99_999);
        Assert.Equal(HttpStatusCode.BadRequest, khongCo.StatusCode);
        Assert.Contains("orders-shop-not-found", await khongCo.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await Ghep(c, shop, 0)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsync(Url(shop, "/orders-shop"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"{HubRoutes.SellerShops}/abc/orders-shop", new SellerShopOrdersShopRequest(null))).StatusCode);

        var ok = await Ghep(c, shop, ordersShop);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(new SellerShopOrdersShopResponse(shop, ordersShop), await ok.Content.ReadFromJsonAsync<SellerShopOrdersShopResponse>(Web));
        async Task<long?> DaGhep() => (await c.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, Web))!.Shops.Single(s => s.ShopId == shop).OrdersShopId;
        Assert.Equal(ordersShop, await DaGhep());

        await DongBo(c, shop, Sp(1, "B1"), Sp(2, "B2"));                                        // đồng bộ lại không xoá ghép
        Assert.Equal(ordersShop, await DaGhep());

        Assert.Equal(HttpStatusCode.OK, (await Ghep(c, shop, null)).StatusCode);                // bỏ ghép
        Assert.Null(await DaGhep());
    }

    [PgFact]
    public async Task DanhSachShopCheckDon_ChiIdTenUsername_KhongLoMatKhau()
    {
        var c = await _app.KhachCoTokenAsync();
        var db = _app.Services.GetRequiredService<HubDatabase>();
        db.UpsertShop(new Shop { Name = "Shop bí mật", Username = "bi-mat-" + Guid.NewGuid().ToString("N"), Password = "MAT-KHAU-XYZ", Cookie = "COOKIE-XYZ", ProxyKey = "PROXY-XYZ" });

        var res = await c.GetAsync(HubRoutes.SellerShopOrdersShops);
        var text = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("Shop bí mật", text);
        Assert.DoesNotContain("MAT-KHAU-XYZ", text);
        Assert.DoesNotContain("COOKIE-XYZ", text);
        Assert.DoesNotContain("PROXY-XYZ", text);
        var list = (await res.Content.ReadFromJsonAsync<SellerShopOrdersShopListResponse>(Web))!.Shops;
        Assert.Contains(list, s => s.Name == "Shop bí mật");
    }

    // ─────────────── sales ───────────────

    [PgFact]
    public async Task Sales_ChuaGhep_409_ShopKhongCo_404()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(Url(shop, "/sales"))).StatusCode);

        await DongBo(c, shop, Sp(1, "B1"));
        var res = await c.GetAsync(Url(shop, "/sales"));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("orders-shop-not-linked", await res.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"{HubRoutes.SellerShops}/abc/sales")).StatusCode);
    }

    [PgFact]
    public async Task Sales_GhepDonSqliteVoiSpPostgres_BoDonHuy_SpMatKhongTinh_NoSku()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        var now = DateTimeOffset.UtcNow;
        var khac = TaoShopCheckDon("Shop khác");

        DayDon(ordersShop,
            Don("O1", now.AddDays(-10), Items("Áo thun nam B00001", "Quần short B00002"), sku: "B00001"),
            Don("O2", now.AddDays(-3), Items("Áo thun nam B00001")),
            Don("O3", now.AddDays(-1), Items("Áo B00003"), status: "Đã hủy"),
            Don("O4", now, Items("Áo thun nam B00001"), status: "Đang giao", cancelReason: "Người mua hủy"),
            Don("O5", now.AddDays(-20), Items("Áo màu đỏ", "Áo lạ b00004 ")));
        DayDon(khac, Don("K1", now.AddDays(-1), Items("Áo B00005")));          // đơn shop khác không lẫn vào

        await DongBo(c, shop,
            Sp(1, "B00001"),                                    // có 2 đơn thường (O1, O2); O4 huỷ không tính
            Sp(2, " b00001 "),                                  // cùng SKU → cùng số liệu
            Sp(3, "B00003"),                                    // chỉ có đơn huỷ
            Sp(4, null, name: "Áo lạ B00002"),                  // SKU rút từ tên → O1
            Sp(5, null, name: "Áo màu đỏ"),                     // không SKU
            Sp(6, "B00005"),                                    // đơn của shop KHÁC
            Sp(7, "B00099"),                                    // chưa từng có đơn
            Sp(8, "B00004", status: "draft"));                  // SP nháp vẫn được tính (mọi trạng thái, chưa mất)
        await DongBo(c, shop, Sp(1, "B00001"), Sp(2, " b00001 "), Sp(3, "B00003"), Sp(4, null, name: "Áo lạ B00002"), Sp(5, null, name: "Áo màu đỏ"),
            Sp(6, "B00005"), Sp(8, "B00004", status: "draft"));            // SP 7 mất → không có trong sales

        Assert.Equal(HttpStatusCode.OK, (await Ghep(c, shop, ordersShop)).StatusCode);
        var res = await c.GetAsync(Url(shop, "/sales"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = (await res.Content.ReadFromJsonAsync<SellerShopSalesResponse>(Web))!;

        Assert.Equal(ordersShop, body.OrdersShopId);
        Assert.Equal(now.AddDays(-20).UtcDateTime, body.OrdersFrom!.Value.UtcDateTime);       // O5, đơn sớm nhất của shop
        var byId = body.Items.ToDictionary(i => i.ItemId);
        Assert.Equal([1L, 2, 3, 4, 5, 6, 8], byId.Keys.OrderBy(x => x));                      // SP 7 (đã mất) không có

        void Khop(long id, DateTimeOffset? lastSold, int count, bool noSku = false)
        {
            Assert.Equal(lastSold?.UtcDateTime, byId[id].LastSoldAt?.UtcDateTime);
            Assert.Equal(count, byId[id].OrderCount);
            Assert.Equal(noSku, byId[id].NoSku);
        }
        Khop(1, now.AddDays(-3), 2);
        Khop(2, now.AddDays(-3), 2);
        Khop(3, null, 0);
        Khop(4, now.AddDays(-10), 1);
        Khop(5, null, 0, noSku: true);
        Khop(6, null, 0);
        Khop(8, now.AddDays(-20), 1);
    }

    [PgFact]
    public async Task Sales_ShopCheckDonChuaCoDon_OrdersFromNull_ShopCheckDonBiXoa_409()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        await DongBo(c, shop, Sp(1, "B1", name: "Áo B1"));
        await Ghep(c, shop, ordersShop);

        var body = (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales"), Web))!;
        Assert.Null(body.OrdersFrom);
        Assert.Equal(new SellerShopSaleItem(1, null, 0), Assert.Single(body.Items));

        _app.Services.GetRequiredService<HubDatabase>().DeleteShop(ordersShop);
        Assert.Equal(HttpStatusCode.Conflict, (await c.GetAsync(Url(shop, "/sales"))).StatusCode);
    }

    [PgFact]
    public async Task Sales_Days_TraCuaSoKhoangTrongTiLeKhopMocDay_DaysSai400()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        var now = DateTimeOffset.UtcNow;
        DayDon(ordersShop,
            Don("G1", now.AddDays(-40), Items("Áo B00001")),
            Don("G2", now.AddDays(-20), Items("Áo B00001")),
            Don("G3", now.AddDays(-19), Items("Áo lạ X9")),                 // không khớp SP nào
            Don("G4", now.AddDays(-18), Items("Áo màu đỏ")),                // không có SKU
            Don("G5", now.AddDays(-2), Items("Áo B00002")));                // khớp SP đã mất
        await DongBo(c, shop, Sp(1, "B00001"), Sp(2, "B00002"));
        await DongBo(c, shop, Sp(1, "B00001"));                             // SP 2 mất
        await Ghep(c, shop, ordersShop);

        var khong = (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales"), Web))!;
        Assert.Null(khong.LongestGap);                                       // không gửi days: không tính
        Assert.Null(khong.Match);
        Assert.Null(khong.WindowDays);
        Assert.NotNull(khong.OrdersTo);
        Assert.NotNull(khong.LastPushAt);

        var r = (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales?days=30"), Web))!;
        Assert.Equal(30, r.WindowDays);
        Assert.Equal(now.AddDays(-2).UtcDateTime, r.OrdersTo!.Value.UtcDateTime);
        Assert.True(now - r.LastPushAt!.Value < TimeSpan.FromMinutes(5));    // vừa đẩy xong
        // Cửa sổ 30 ngày: đơn -20, -19, -18, -2 (đơn -40 nằm ngoài). Khoảng dài nhất: từ -18 tới -2 (16 ngày), không phải cuối cửa sổ.
        Assert.Equal(now.AddDays(-18).UtcDateTime, r.LongestGap!.From.UtcDateTime);
        Assert.Equal(now.AddDays(-2).UtcDateTime, r.LongestGap.To.UtcDateTime);
        Assert.Equal(new SellerShopOrderMatch(4, 3, 2), r.Match);            // G2 khớp, G3 không, G4 không SKU, G5 khớp SP đã mất
        Assert.Equal([1L], r.Items.Select(i => i.ItemId));                   // SP đã mất không có dòng số liệu

        foreach (var sai in new[] { "0", "-1", "3651", "abc", "", "1.5" })
        {
            var res = await c.GetAsync(Url(shop, "/sales?days=" + sai));
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Contains("\"days\"", await res.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(Url(shop, "/sales?days=3650"))).StatusCode);
    }

    [PgFact]
    public async Task Sales_NhieuShopBanCungGhepMotShopCheckDon_TraUsernameVaDanhSachShopKhac()
    {
        var c = await _app.KhachCoTokenAsync();
        var ordersShop = TaoShopCheckDon("Shop dùng chung");
        var username = _app.Services.GetRequiredService<HubDatabase>().ShopUsername(ordersShop);
        var a = ShopMoi();
        var b = ShopMoi();
        var rieng = ShopMoi();
        await DongBo(c, a, Sp(1, "B1"));
        await DongBo(c, b, Sp(1, "B1"));
        await DongBo(c, rieng, Sp(1, "B1"));
        await Ghep(c, a, ordersShop);
        await Ghep(c, b, ordersShop);

        var ra = (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(a, "/sales"), Web))!;
        var rb = (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(b, "/sales"), Web))!;

        Assert.Equal(username, ra.OrdersShopUsername);
        Assert.Equal([b], ra.OtherLinkedShops!.Select(x => x.ShopId));
        Assert.Equal([a], rb.OtherLinkedShops!.Select(x => x.ShopId));
        Assert.Equal("shop-ban", ra.OtherLinkedShops![0].Name);

        await Ghep(c, rieng, TaoShopCheckDon("Shop riêng"));
        Assert.Empty((await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(rieng, "/sales"), Web))!.OtherLinkedShops!);   // chỉ mình nó
        await Ghep(c, b, null);                                                  // bỏ ghép: không còn "khác"
        Assert.Empty((await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(a, "/sales"), Web))!.OtherLinkedShops!);
    }

    [PgFact]
    public async Task Sales_MoiSpCoCoNameSkuMismatch_TheoTenSpVaParentSku()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var ordersShop = TaoShopCheckDon();
        DayDon(ordersShop, Don("M1", DateTimeOffset.UtcNow.AddDays(-3), Items("Áo thun B00001")));
        await DongBo(c, shop, Sp(1, "B00001", name: "Áo thun B00001"), Sp(2, "B00001", name: "Áo thun không SKU"));
        await Ghep(c, shop, ordersShop);

        var r = (await c.GetFromJsonAsync<SellerShopSalesResponse>(Url(shop, "/sales?days=30"), Web))!;

        Assert.Equal([false, true], r.Items.OrderBy(i => i.ItemId).Select(i => i.NameSkuMismatch));
    }

    [Fact]
    public void DocDonDeTinhBan_TokenDaHuy_NemOperationCanceled_KhongHuyThiDocDu()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hub-sales-cancel-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var db = new HubDatabase(dir);
            var shop = db.GetOrCreateShopByUsername("u-cancel", "S");
            db.UpsertOrders(shop, Enumerable.Range(1, 600).Select(i => Don("C" + i, DateTimeOffset.UtcNow.AddDays(-i % 40), Items("Áo B0000" + (i % 9)))).ToArray());

            Assert.Equal(600, db.DocDonDeTinhBan(shop).Count);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => db.DocDonDeTinhBan(shop, cts.Token));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [PgFact]
    public async Task KhongCoToken_Thi401()
    {
        await _app.KhachCoTokenAsync();
        var c = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(Url(1, "/sales"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Ghep(c, 1, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(HubRoutes.SellerShopOrdersShops)).StatusCode);
    }
}
