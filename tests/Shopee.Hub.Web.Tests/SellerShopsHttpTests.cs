using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Shopee.Core.Coordination;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// <b>"SP trên Shopee" của từng shop (<c>/api/seller-shops/*</c>, GĐ10)</b> — host thật + Postgres thật, dùng lại fixture của
/// <see cref="HarvestedProductsHttpTests"/>. Khoá các luật của ảnh chụp đầy đủ: SP biến mất ở trạng thái đã quét đủ → <c>gone</c>;
/// trạng thái chưa quét → không đụng; nhiều phần thiếu phần → không chốt; lượt chạy chen giữa không đánh mất nhầm; SP quay lại → bỏ
/// <c>gone</c>; <c>by-sku</c> trả cả SP đã mất (kèm <c>goneAt</c>), không phân biệt hoa thường, báo shop chưa đồng bộ.
/// </summary>
public sealed class SellerShopsHttpTests : IClassFixture<HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly HarvestHubApp _app;

    public SellerShopsHttpTests(HarvestHubApp app) => _app = app;

    // shop_id ngẫu nhiên: các test dùng chung 1 database, không được giẫm lên nhau.
    private static long ShopMoi() => Random.Shared.NextInt64(100_000_000, 900_000_000);

    private static SellerShopProductItem Sp(long itemId, string status, string? sku = null, string name = "Ao") =>
        new(itemId, name, sku ?? ("9" + itemId), status, 99000, 129000, 10, "vn-cover-" + itemId,
            JsonDocument.Parse("[{\"id\":101054,\"custom_value\":\"Màu sắc\",\"value_list\":[{\"id\":6258,\"custom_value\":\"Đen\"}]}]").RootElement);

    private static string Url(long shop, string tail = "") => $"{HubRoutes.SellerShops}/{shop}{tail}";

    private static SellerShopSyncRequest Lo(string syncId, int part, bool final, params SellerShopProductItem[] items) =>
        new(syncId, part, final, "ngxuanmui", 214525799, final ? [SellerShopStatuses.Live, SellerShopStatuses.Draft] : null, [.. items]);

    private static async Task<SellerShopSyncResponse> Gui(HttpClient c, long shop, SellerShopSyncRequest r)
    {
        var res = await c.PostAsJsonAsync(Url(shop, "/sync"), r);
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SellerShopSyncResponse>(Web))!;
    }

    /// <summary>Một lượt một phần, chốt với live + draft.</summary>
    private static Task<SellerShopSyncResponse> DongBo(HttpClient c, long shop, params SellerShopProductItem[] items) =>
        Gui(c, shop, Lo(Guid.NewGuid().ToString("N"), 0, true, items));

    private static async Task<List<SellerShopProduct>> DocHet(HttpClient c, long shop, bool includeGone = true, string status = "")
    {
        var page = await c.GetFromJsonAsync<SellerShopProductsPage>(Url(shop, $"/products?includeGone={includeGone}&status={status}"), Web);
        return page!.Items;
    }

    private static async Task<SellerShopBySkuResponse> BySku(HttpClient c, long shop, params string[] skus)
    {
        var res = await c.PostAsJsonAsync(Url(shop, "/by-sku"), new SellerShopBySkuRequest([.. skus]));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<SellerShopBySkuResponse>(Web))!;
    }

    [PgFact]
    public async Task DongBoLanDau_GhiDuCot_DanhSachShop_DemTheoTrangThai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();

        var r = await DongBo(c, shop, Sp(11, "live", "111"), Sp(12, "live"), Sp(13, "draft"), Sp(11, "draft"));

        Assert.True(r.Finalized);
        Assert.Equal(3, r.Upserted);                       // id 11 trùng trong phần: bản đầu (live) giữ
        Assert.Equal(new Dictionary<string, long> { ["draft"] = 1, ["live"] = 2 }, r.Counts);
        var all = await DocHet(c, shop);
        Assert.Equal([11L, 12, 13], all.Select(p => p.ItemId));
        var p11 = all[0];
        Assert.Equal(("Ao", "111", "live", 99000L, 129000L, 10L, "vn-cover-11"),
            (p11.Name, p11.ParentSku, p11.Status, p11.PriceMin!.Value, p11.PriceMax!.Value, p11.Stock!.Value, p11.CoverImage));
        Assert.Equal(101054, p11.Variations!.Value[0].GetProperty("id").GetInt32());
        Assert.Null(p11.GoneAt);

        var shops = (await c.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, Web))!.Shops;
        var info = Assert.Single(shops, s => s.ShopId == shop);
        Assert.Equal(("ngxuanmui", 214525799L, 0L), (info.Name, info.ShopUserId!.Value, info.GoneCount));
        Assert.NotNull(info.LastSyncAt);
        Assert.Equal(["live", "draft"], info.LastCompleteStatuses);
        Assert.Equal(2, info.Counts["live"]);
        Assert.Equal(1, info.Counts["draft"]);
    }

    [PgFact]
    public async Task SpBienMat_ODungTrangThaiDaQuetDu_BiDanhGone_BySkuVanTraKemCoGone()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(21, "live", "A"), Sp(22, "draft", "B"), Sp(23, "live", "C"));

        var r = await DongBo(c, shop, Sp(21, "live", "A"));

        Assert.Equal(2, r.Gone);
        var all = await DocHet(c, shop);
        Assert.Null(all.Single(p => p.ItemId == 21).GoneAt);
        Assert.NotNull(all.Single(p => p.ItemId == 22).GoneAt);
        Assert.NotNull(all.Single(p => p.ItemId == 23).GoneAt);
        Assert.Equal([21L], (await DocHet(c, shop, includeGone: false)).Select(p => p.ItemId));
        // by-sku trả CẢ SP đã mất (có thể chỉ đang ở tab chưa quét như Vi phạm / Đã ẩn) — app coi là "đã có".
        var dup = await BySku(c, shop, "A", "B", "C");
        Assert.True(dup.Synced);
        Assert.Equal([(21L, false), (22L, true), (23L, true)], dup.Items.Select(p => (p.ItemId, p.GoneAt is not null)));
    }

    [PgFact]
    public async Task TrangThaiChuaQuet_KhongBiDanhGone()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(31, "live"), Sp(32, "draft"), Sp(33, "banned"));

        // Lượt sau chỉ quét đủ tab live, không gửi gì cả: chỉ SP live mất; draft / banned giữ nguyên.
        var r = await Gui(c, shop, new SellerShopSyncRequest("s2", 0, true, null, null, ["live"], []));

        Assert.Equal(1, r.Gone);
        var all = await DocHet(c, shop);
        Assert.NotNull(all.Single(p => p.ItemId == 31).GoneAt);
        Assert.Null(all.Single(p => p.ItemId == 32).GoneAt);
        Assert.Null(all.Single(p => p.ItemId == 33).GoneAt);
    }

    [PgFact]
    public async Task SpQuayLai_BoGone()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(41, "live"), Sp(42, "live"));
        await DongBo(c, shop, Sp(41, "live"));
        Assert.NotNull((await DocHet(c, shop)).Single(p => p.ItemId == 42).GoneAt);

        await DongBo(c, shop, Sp(41, "live"), Sp(42, "draft", name: "Ao moi"));

        var p42 = (await DocHet(c, shop)).Single(p => p.ItemId == 42);
        Assert.Null(p42.GoneAt);
        Assert.Equal(("draft", "Ao moi"), (p42.Status, p42.Name));
    }

    [PgFact]
    public async Task NhieuPhan_PhanCuoiTruocKhiDuPhan_409KhongChot_DuPhanThiChot()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(51, "live"), Sp(52, "live"), Sp(53, "live"));

        // Lượt mới 3 phần: phần 0 và phần cuối (2) tới, phần 1 (chứa SP 52) chưa tới → phần cuối bị 409, không đánh mất gì.
        Assert.False((await Gui(c, shop, Lo("m1", 0, false, Sp(51, "live")))).Finalized);
        var res = await c.PostAsJsonAsync(Url(shop, "/sync"), Lo("m1", 2, true, Sp(53, "live")));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("sync-incomplete", await res.Content.ReadAsStringAsync());
        Assert.All(await DocHet(c, shop), p => Assert.Null(p.GoneAt));

        // Phần 1 tới (gửi lại phần cuối sau đó) → chốt, không SP nào mất.
        await Gui(c, shop, Lo("m1", 1, false, Sp(52, "live")));
        var r = await Gui(c, shop, Lo("m1", 2, true, Sp(53, "live")));
        Assert.True(r.Finalized);
        Assert.Equal(0, r.Gone);

        // Gửi lại phần cuối lần nữa (mất phản hồi): không chốt lại.
        var again = await Gui(c, shop, Lo("m1", 2, true, Sp(53, "live")));
        Assert.Equal((true, 0), (again.Finalized, again.Gone));
    }

    [PgFact]
    public async Task NhieuPhan_SpKhongCoTrongPhanNao_BiGone()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(61, "live"), Sp(62, "live"), Sp(63, "draft"));

        await Gui(c, shop, Lo("m2", 0, false, Sp(61, "live")));
        var r = await Gui(c, shop, Lo("m2", 1, true, Sp(63, "draft")));

        Assert.Equal(1, r.Gone);
        Assert.NotNull((await DocHet(c, shop)).Single(p => p.ItemId == 62).GoneAt);
    }

    [PgFact]
    public async Task LuotChenGiua_GhiSauMocBatDau_KhongBiDanhMatNham()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(71, "live"));

        await Gui(c, shop, Lo("cham", 0, false));                      // lượt "chậm" bắt đầu, chưa thấy SP 72
        await DongBo(c, shop, Sp(71, "live"), Sp(72, "live"));          // lượt khác chen giữa, thấy SP 72 mới
        var r = await Gui(c, shop, Lo("cham", 1, true, Sp(71, "live")));

        Assert.Equal(0, r.Gone);
        Assert.Null((await DocHet(c, shop)).Single(p => p.ItemId == 72).GoneAt);
    }

    [PgFact]
    public async Task BySku_ShopChuaDongBo_SyncedFalse_TrimSku_KhopDung()
    {
        var c = await _app.KhachCoTokenAsync();
        var chua = await BySku(c, ShopMoi(), "1");
        Assert.False(chua.Synced);
        Assert.Null(chua.LastSyncAt);
        Assert.Empty(chua.Items);

        var shop = ShopMoi();
        await DongBo(c, shop, Sp(81, "live", " 555 "), Sp(82, "draft", "5555"), Sp(83, "live", "777"));
        var r = await BySku(c, shop, "555", " 777", "", "555");
        Assert.True(r.Synced);
        Assert.Equal([81L, 83], r.Items.Select(p => p.ItemId));
        Assert.Equal("555", r.Items[0].ParentSku);

        // Shop KHÁC cùng SKU không lẫn sang.
        Assert.Empty((await BySku(c, ShopMoi(), "555")).Items);

        var nhieu = await c.PostAsJsonAsync(Url(shop, "/by-sku"),
            new SellerShopBySkuRequest(Enumerable.Range(0, SellerShopLimits.MaxSkusPerCall + 1).Select(i => i.ToString()).ToList()));
        Assert.Equal(HttpStatusCode.BadRequest, nhieu.StatusCode);
        Assert.Contains("too-many-skus", await nhieu.Content.ReadAsStringAsync());
    }

    /// <summary>Dữ liệu thật (shop 1831528746): SKU trùng trong shop (N0027 ×3), SKU chữ thường — by-sku so không phân biệt hoa thường /
    /// khoảng trắng, trả đủ, Hub giữ SKU nguyên văn.</summary>
    [PgFact]
    public async Task BySku_KhongPhanBietHoaThuong_N0027Ba_SkuChuThuong()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(201, "live", "N0027"), Sp(202, "live", "N0027"), Sp(203, "draft", " n0027 "), Sp(204, "live", "b24527"),
            Sp(205, "live", "B24528"));

        var r = await BySku(c, shop, "n0027", "B24527 ", "x");
        Assert.Equal([201L, 202, 203, 204], r.Items.Select(p => p.ItemId));
        Assert.Equal(["N0027", "N0027", "n0027", "b24527"], r.Items.Select(p => p.ParentSku));
        // Danh sách shop đếm SKU trùng (SP còn) không phân biệt hoa thường: N0027 ×3 → 1 SKU trùng.
        var info = (await c.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, Web))!.Shops.Single(x => x.ShopId == shop);
        Assert.Equal(1, info.DuplicateSkuCount);
    }

    [PgFact]
    public async Task MocTaoSuaTrenShopee_LuuVaDocLai_ThieuThiNull()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var tao = new DateTimeOffset(2026, 11, 1, 2, 3, 4, TimeSpan.FromHours(7));
        await DongBo(c, shop, Sp(301, "live") with { CreatedAt = tao, ModifiedAt = tao.AddDays(2) }, Sp(302, "live"));

        var all = await DocHet(c, shop);
        Assert.Equal((tao, tao.AddDays(2)), (all[0].CreatedAt!.Value, all[0].ModifiedAt!.Value));
        Assert.Equal((null, null), (all[1].CreatedAt, all[1].ModifiedAt));
    }

    /// <summary>Khoá nghiệp vụ là (shop, SKU) nhưng shop có thể đã có 2 SP cùng SKU (đẩy trùng từ trước): Hub giữ đủ, không gộp.</summary>
    [PgFact]
    public async Task HaiSpCungSkuTrongShop_LuuDu_ProductsVaBySkuTraDu()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(101, "live", "B00001"), Sp(102, "draft", "B00001"), Sp(103, "live", "B00002"));

        Assert.Equal([101L, 102], (await DocHet(c, shop)).Where(p => p.ParentSku == "B00001").Select(p => p.ItemId));
        Assert.Equal([101L, 102], (await BySku(c, shop, "B00001")).Items.Select(p => p.ItemId));
    }

    /// <summary>Lượt đọc thiếu (SKU rỗng / null) không được xoá SKU đã biết của SP; SKU mới khác thì cập nhật.</summary>
    [PgFact]
    public async Task LuotDocThieuSku_KhongXoaSkuDaBiet_SkuMoiThiCapNhat()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(401, "live", "B00401"), Sp(402, "live", "B00402"), Sp(403, "live", "B00403"));

        await DongBo(c, shop, Sp(401, "live", "B00401") with { ParentSku = "" }, Sp(402, "live", "B00402") with { ParentSku = "   " },
            Sp(403, "live", "B00403") with { ParentSku = "B09999" });

        var all = await DocHet(c, shop);
        Assert.Equal(["B00401", "B00402", "B09999"], all.Select(p => p.ParentSku));
        Assert.Equal([401L, 402, 403], (await BySku(c, shop, "b00401", "B00402", "B09999")).Items.Select(p => p.ItemId));
    }

    /// <summary>Máy dev đã áp bản CŨ của migration 6 (thiếu cột, chỉ mục từng chỉ phủ SP còn): khởi tạo lại phải bù cột + dựng lại chỉ mục.</summary>
    [PgFact]
    public async Task BanDevCuCuaMigration6_ThemCotThieu_DungLaiChiMuc_GiuDuLieu()
    {
        var db = "hub_old_" + Guid.NewGuid().ToString("N");
        PgAdmin.Exec($"CREATE DATABASE \"{db}\";");
        var conn = new NpgsqlConnectionStringBuilder(PgAdmin.ConnString) { Database = db }.ConnectionString;
        try
        {
            await using (var c = new NpgsqlConnection(conn))
            {
                await c.OpenAsync();
                await using var cmd = new NpgsqlCommand(@"
CREATE TABLE schema_version(version int PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());
-- 8 = GĐ7.3 (cột has_video của harvested_products): bảng này không có trong DB giả, coi như đã áp để chỉ còn migration 7 chạy.
INSERT INTO schema_version(version) VALUES (1),(2),(3),(4),(5),(6),(8);
CREATE TABLE seller_shops (shop_id bigint PRIMARY KEY, shop_name text, shop_user_id bigint, last_sync_at timestamptz, last_sync_id text,
  last_complete_statuses jsonb, updated_at timestamptz NOT NULL DEFAULT now());
CREATE TABLE seller_shop_products (shop_id bigint NOT NULL, item_id bigint NOT NULL, shop_name text, shop_user_id bigint, name text,
  parent_sku text, status text NOT NULL, price_min bigint, price_max bigint, stock bigint, cover_image text, variations jsonb,
  synced_at timestamptz NOT NULL, gone_at timestamptz, last_sync_id text, PRIMARY KEY (shop_id, item_id));
CREATE INDEX ix_ssp_shop_sku ON seller_shop_products(shop_id, btrim(parent_sku)) WHERE gone_at IS NULL;
CREATE TABLE seller_shop_sync_runs (shop_id bigint NOT NULL, sync_id text NOT NULL, started_at timestamptz NOT NULL,
  parts int[] NOT NULL DEFAULT '{}', finalized_at timestamptz, PRIMARY KEY (shop_id, sync_id));
INSERT INTO seller_shop_products (shop_id, item_id, parent_sku, status, synced_at) VALUES (1, 10, 'B1', 'live', now());", c);
                await cmd.ExecuteNonQueryAsync();
            }

            await using var pdb = new ProductDb(conn);
            await pdb.InitAsync(CancellationToken.None);
            await pdb.InitAsync(CancellationToken.None);                 // chạy lại: idempotent

            await using var c2 = new NpgsqlConnection(conn);
            await c2.OpenAsync();
            async Task<object?> One(string sql) { await using var q = new NpgsqlCommand(sql, c2); return await q.ExecuteScalarAsync(); }
            Assert.Equal(2L, await One("SELECT count(*) FROM information_schema.columns WHERE table_name = 'seller_shop_products' AND column_name IN ('shopee_created_at','shopee_modified_at')"));
            Assert.Contains("upper", (string)(await One("SELECT indexdef FROM pg_indexes WHERE indexname = 'ix_ssp_shop_sku'"))!);
            Assert.DoesNotContain("WHERE", (string)(await One("SELECT indexdef FROM pg_indexes WHERE indexname = 'ix_ssp_shop_sku'"))!);
            Assert.Equal("B1", (string)(await One("SELECT parent_sku FROM seller_shop_products WHERE item_id = 10"))!);   // dữ liệu giữ nguyên
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            try { PgAdmin.Exec($"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE);"); } catch { }
        }
    }

    [PgFact]
    public async Task Products_PhanTrang_LocTrangThai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBo(c, shop, Sp(91, "live"), Sp(92, "draft"), Sp(93, "live"), Sp(94, "live"), Sp(95, "live"));

        var ids = new List<long>();
        long after = 0;
        for (var i = 0; i < 10; i++)
        {
            var page = (await c.GetFromJsonAsync<SellerShopProductsPage>(Url(shop, $"/products?status=live&limit=2&afterItemId={after}"), Web))!;
            ids.AddRange(page.Items.Select(p => p.ItemId));
            if (page.NextAfterItemId is not { } next) break;
            after = next;
        }
        Assert.Equal([91L, 93, 94, 95], ids);
        Assert.Equal([92L], (await DocHet(c, shop, status: "draft")).Select(p => p.ItemId));
    }

    [PgFact]
    public async Task BodyHong_400_CaPhanKhongGhiGi()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();

        async Task<string> Loi(string url, object body)
        {
            var res = await c.PostAsJsonAsync(url, body);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            return await res.Content.ReadAsStringAsync();
        }

        Assert.Contains("bad-item", await Loi(Url(shop, "/sync"), Lo("x1", 0, true, Sp(1, "live"), Sp(0, "live"))));
        Assert.Contains("\"index\":1", await Loi(Url(shop, "/sync"), Lo("x1", 0, true, Sp(1, "live"), Sp(0, "live"))));
        Assert.Contains("status", await Loi(Url(shop, "/sync"), Lo("x1", 0, true, Sp(1, "Live"))));
        Assert.Contains("sku-too-long", await Loi(Url(shop, "/sync"), Lo("x1", 0, true, Sp(1, "live", new string('1', 201)))));
        Assert.Contains("complete-statuses", await Loi(Url(shop, "/sync"),
            new SellerShopSyncRequest("x1", 0, true, null, null, null, [Sp(1, "live")])));
        Assert.Contains("sync-id", await Loi(Url(shop, "/sync"), Lo("có dấu", 0, true, Sp(1, "live"))));
        Assert.Contains("items-required", await Loi(Url(shop, "/sync"), new SellerShopSyncRequest("x1", 0, false, null, null, null, null)));
        Assert.Contains("too-many-items", await Loi(Url(shop, "/sync"), Lo("x1", 0, false,
            Enumerable.Range(1, SellerShopLimits.MaxItemsPerPart + 1).Select(i => Sp(i, "live")).ToArray())));
        Assert.Contains("shop-id", await Loi($"{HubRoutes.SellerShops}/abc/sync", Lo("x1", 0, true, Sp(1, "live"))));
        Assert.Contains("shop-id", await Loi($"{HubRoutes.SellerShops}/0/by-sku", new SellerShopBySkuRequest(["1"])));

        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM seller_shop_products WHERE shop_id = $1;", conn);
        cmd.Parameters.AddWithValue(shop);
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
    }

    [PgFact]
    public async Task KhongCoToken_Thi401()
    {
        await _app.KhachCoTokenAsync();
        var c = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(HubRoutes.SellerShops)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync(Url(1, "/sync"), Lo("a", 0, true))).StatusCode);
    }

    // ── 2026-12-11: SP Vi phạm + Chờ duyệt ──

    private static SellerShopProductItem Vp(long itemId, string type, string? reason = null, string? kind = null, DateTimeOffset? deadline = null) =>
        Sp(itemId, "violation") with { ViolationType = type, ViolationReason = reason, ViolationKind = kind, ViolationDeadline = deadline };

    private static SellerShopSyncRequest LoViPham(string syncId, bool full, params SellerShopProductItem[] items) =>
        new(syncId, 0, true, "ngxuanmui", 214525799, full ? ["live", "draft", "violation", "reviewing"] : ["live", "draft"], [.. items]);

    [PgFact]
    public async Task ViPham_ChoDuyet_LuuCotViPham_DemTheoTrangThai_ThongKeShop_DocLai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var hanh = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

        var r = await Gui(c, shop, LoViPham(Guid.NewGuid().ToString("N"), true, Sp(1, "live"), Vp(2, "banned", "Hàng cấm", "Nội dung", hanh), Vp(3, "deleted"), Sp(4, "reviewing")));

        Assert.Equal(new Dictionary<string, long> { ["live"] = 1, ["reviewing"] = 1, ["violation"] = 2 }, r.Counts);
        var vi = await DocHet(c, shop, status: "violation");
        Assert.Equal([2L, 3], vi.Select(p => p.ItemId));
        var p2 = vi[0];
        Assert.Equal(("banned", "Nội dung", "Hàng cấm", (DateTimeOffset?)hanh), (p2.ViolationType, p2.ViolationKind, p2.ViolationReason, p2.ViolationDeadline));
        Assert.Equal("deleted", vi[1].ViolationType);
        Assert.Null((await DocHet(c, shop, status: "live")).Single().ViolationType);
        var info = Assert.Single((await c.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, Web))!.Shops, s => s.ShopId == shop);
        Assert.Equal(2, info.Counts["violation"]);
        Assert.Equal(1, info.Counts["reviewing"]);
        Assert.Equal(["live", "draft", "violation", "reviewing"], info.LastCompleteStatuses);
        // by-sku (chống xuất trùng) thấy cả SP vi phạm.
        Assert.Equal("violation", (await BySku(c, shop, "92")).Items.Single().Status);
    }

    [PgFact]
    public async Task ViPham_DanhSachDocHong_KhongNamTrongComplete_NenKhongBiDanhGone()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await Gui(c, shop, LoViPham(Guid.NewGuid().ToString("N"), true, Sp(1, "live"), Vp(2, "banned"), Sp(3, "reviewing")));

        // Lượt sau: extension không đọc được tab vi phạm / chờ duyệt → chỉ báo đủ live + draft: SP vi phạm / chờ duyệt KHÔNG bị đánh "không còn".
        var r = await Gui(c, shop, LoViPham(Guid.NewGuid().ToString("N"), false, Sp(1, "live")));

        Assert.Equal(0, r.Gone);
        Assert.All(await DocHet(c, shop), p => Assert.Null(p.GoneAt));
        // Lượt sau nữa đọc đủ vi phạm mà SP 2 không còn trong đó → bị đánh gone.
        var r2 = await Gui(c, shop, LoViPham(Guid.NewGuid().ToString("N"), true, Sp(1, "live"), Sp(3, "reviewing")));
        Assert.Equal(1, r2.Gone);
        Assert.NotNull((await DocHet(c, shop)).Single(p => p.ItemId == 2).GoneAt);
    }

    [PgFact]
    public async Task ViPham_SpChuyenTuLiveSangViPham_DoiTrangThai_VaTroLaiLiveThiXoaTruongViPham()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await Gui(c, shop, LoViPham(Guid.NewGuid().ToString("N"), true, Sp(1, "live")));

        await Gui(c, shop, LoViPham(Guid.NewGuid().ToString("N"), true, Vp(1, "deboosted", "Ảnh kém")));
        var p = (await DocHet(c, shop)).Single();
        Assert.Equal(("violation", "deboosted", "Ảnh kém"), (p.Status, p.ViolationType, p.ViolationReason));

        await Gui(c, shop, LoViPham(Guid.NewGuid().ToString("N"), true, Sp(1, "live")));
        p = (await DocHet(c, shop)).Single();
        Assert.Equal(("live", null, null), (p.Status, p.ViolationType, p.ViolationReason));
    }

    // ── Vòng sửa phản biện 2026-12-11: Hạn chế hiển thị = CỜ trên SP đang bán; danh sách rút gọn không xoá trường đã biết; first_seen_at ──

    private static SellerShopProductItem Co(long itemId, string? reason = null) =>
        Sp(itemId, "live") with { ViolationType = "deboosted", ViolationReason = reason };

    private static SellerShopSyncRequest LoCo(bool keep, params SellerShopProductItem[] items) =>
        new(Guid.NewGuid().ToString("N"), 0, true, "ngxuanmui", 214525799, ["live", "draft", "violation", "reviewing"], [.. items], KeepDeboostedFlags: keep ? true : null);

    [PgFact]
    public async Task Co_Deboosted_SpVanLive_CoLyDo_DemLaLive_GiuCoKhiDanhSachKhongDocDu_XoaKhiDocDu()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();

        var r = await Gui(c, shop, LoCo(false, Co(1, "Giá bất thường"), Sp(2, "live")));
        Assert.Equal(new Dictionary<string, long> { ["live"] = 2 }, r.Counts);                      // vẫn là live
        var p = (await DocHet(c, shop)).Single(x => x.ItemId == 1);
        Assert.Equal(("live", "deboosted", "Giá bất thường"), (p.Status, p.ViolationType, p.ViolationReason));

        // Lượt sau KHÔNG đọc đủ danh sách deboosted (keep = true), SP 1 không kèm cờ → GIỮ cờ + lý do cũ.
        await Gui(c, shop, LoCo(true, Sp(1, "live"), Sp(2, "live")));
        p = (await DocHet(c, shop)).Single(x => x.ItemId == 1);
        Assert.Equal(("live", "deboosted", "Giá bất thường"), (p.Status, p.ViolationType, p.ViolationReason));

        // keep = true nhưng lượt này có cờ mới: ghi đè lý do.
        await Gui(c, shop, LoCo(true, Co(1, "Lý do mới"), Sp(2, "live")));
        Assert.Equal("Lý do mới", (await DocHet(c, shop)).Single(x => x.ItemId == 1).ViolationReason);

        // Đọc đủ (keep không có) mà SP 1 hết cờ → xoá.
        await Gui(c, shop, LoCo(false, Sp(1, "live"), Sp(2, "live")));
        p = (await DocHet(c, shop)).Single(x => x.ItemId == 1);
        Assert.Equal(("live", null, null), (p.Status, p.ViolationType, p.ViolationReason));
    }

    [PgFact]
    public async Task Co_Deboosted_KeepKhongGiuTruongViPhamCuaLoaiKhac()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await Gui(c, shop, LoCo(false, Vp(1, "banned", "Hàng cấm")));
        // SP 1 về live; keep = true chỉ giữ cờ deboosted — trường 'banned' cũ KHÔNG được giữ.
        await Gui(c, shop, LoCo(true, Sp(1, "live")));
        var p = (await DocHet(c, shop)).Single();
        Assert.Equal(("live", null, null), (p.Status, p.ViolationType, p.ViolationReason));
    }

    [PgFact]
    public async Task DanhSachRutGon_ViPhamChoDuyet_KhongXoaTenAnhGiaTonPhanLoai_LiveNhapGhiDeNhuCu()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await Gui(c, shop, LoCo(false, Sp(1, "live", name: "Áo thun")));
        var rut = new SellerShopProductItem(1, null, null, "violation", null, null, null, null, null, ViolationType: "banned", ViolationReason: "Hàng cấm");
        await Gui(c, shop, LoCo(false, rut));
        var p = (await DocHet(c, shop)).Single();
        Assert.Equal(("violation", "Áo thun", "91", 99000L, 10L, "vn-cover-1"), (p.Status, p.Name, p.ParentSku, p.PriceMin!.Value, p.Stock!.Value, p.CoverImage));
        Assert.NotNull(p.Variations);
        // Về live với danh sách đầy đủ mà thiếu tên / giá: live LÀ danh sách đầy đủ → ghi đè (xoá) như cũ.
        await Gui(c, shop, LoCo(false, new SellerShopProductItem(1, null, "91", "live", null, null, null, null, null)));
        p = (await DocHet(c, shop)).Single();
        Assert.Equal(("live", null, null), (p.Status, p.Name, p.PriceMin));
    }

    [PgFact]
    public async Task FirstSeenAt_LiveQuaLaiViPhamChoDuyet_KhongDatLai_RoiNhapThiDatLai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await Gui(c, shop, LoCo(false, Sp(1, "live"), Sp(2, "draft")));
        var f0 = (await DocHet(c, shop)).ToDictionary(x => x.ItemId, x => x.FirstSeenAt);
        await Task.Delay(30);
        await Gui(c, shop, LoCo(false, Vp(1, "banned"), Sp(2, "live")));                  // 1: live → vi phạm (giữ); 2: nháp → live (đặt lại)
        var f1 = (await DocHet(c, shop)).ToDictionary(x => x.ItemId, x => x.FirstSeenAt);
        Assert.Equal(f0[1], f1[1]);
        Assert.True(f1[2] > f0[2]);
        await Task.Delay(30);
        await Gui(c, shop, LoCo(false, Sp(1, "live"), Sp(2, "reviewing")));                // 1: vi phạm → live (giữ); 2: live → chờ duyệt (giữ)
        var f2 = (await DocHet(c, shop)).ToDictionary(x => x.ItemId, x => x.FirstSeenAt);
        Assert.Equal(f0[1], f2[1]);
        Assert.Equal(f1[2], f2[2]);
    }

    [PgFact]
    public async Task SkuTrung_KhongTinhSpViPhamDaXoaBoiShopee_VanTinhBanned()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await Gui(c, shop, LoCo(false, Sp(1, "live", "DUP"), Vp(2, "deleted") with { ParentSku = "DUP" }, Sp(3, "live", "X"), Vp(4, "banned") with { ParentSku = "X" }));
        var info = Assert.Single((await c.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, Web))!.Shops, s => s.ShopId == shop);
        Assert.Equal(1, info.DuplicateSkuCount);                                              // chỉ "X" (live + banned); "DUP" (live + deleted) không trùng
    }

    [PgFact]
    public async Task ViPham_ExtensionCu_KhongTruongViPham_VanChay_VaGuiViolationKhongTruong()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        // Extension cũ không biết loại con (hoặc Hub mới + extension lạ gửi violation trơn): vẫn lưu, loại con null.
        var r = await Gui(c, shop, LoViPham(Guid.NewGuid().ToString("N"), true, Sp(1, "violation")));
        Assert.Equal(1, r.Counts!["violation"]);
        Assert.Null((await DocHet(c, shop)).Single().ViolationType);
    }
}
