using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Shopee.Core.Coordination;
using Shopee.Hub;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// <b>ĐỌC DẦN — Hub, vòng sửa 2</b> (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md mục 8) trên host thật + Postgres thật:
/// <list type="bullet">
/// <item><b>C2</b> mốc là TUỔI (ms) tính bằng đồng hồ của Hub — đồng hồ máy app lệch ±10 phút vẫn đúng (ca <c>PB2_DongHoAppNhanh2Phut…</c> của phản biện).</item>
/// <item><b>C3</b> mốc gỡ cứng theo TỪNG SP (<c>removed_at</c>, migration 13): yêu cầu xoá đã HUỶ mà extension vẫn xoá xong rồi báo verified (ca <c>PB1_YeuCauHuyRoiVanBaoVerified…</c>); biên chính xác.</item>
/// <item><b>C8</b> lệnh chốt dọn <c>seller_shop_sync_runs</c> cũ của shop; biên <c>gone_at &gt;= observedAt</c> và <c>last_sync_at &gt; asOf</c>.</item>
/// </list>
/// </summary>
public sealed class SellerShopDocDanVongSua2HttpTests : IClassFixture<HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly List<string> CaHai = [SellerShopStatuses.Live, SellerShopStatuses.Draft];
    private readonly HarvestHubApp _app;

    public SellerShopDocDanVongSua2HttpTests(HarvestHubApp app) => _app = app;

    private static long ShopMoi() => Random.Shared.NextInt64(100_000_000, 900_000_000);

    private static string Url(long shop, string tail = "") => $"{HubRoutes.SellerShops}/{shop}{tail}";

    private static SellerShopProductItem Sp(long itemId, string name = "Ao") => new(itemId, name, "S" + itemId, "live", 99000, 129000, 10, "cover-" + itemId, null);

    private static async Task<SellerShopSyncResponse> Gui(HttpClient c, long shop, SellerShopSyncRequest r)
    {
        var res = await c.PostAsJsonAsync(Url(shop, "/sync"), r);
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SellerShopSyncResponse>(Web))!;
    }

    private static Task<SellerShopSyncResponse> DongBoDay(HttpClient c, long shop, params SellerShopProductItem[] items) =>
        Gui(c, shop, new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, true, "shop-vs2", 1, CaHai, [.. items]));

    private static Task<SellerShopSyncResponse> PhanTam(HttpClient c, long shop, long? tuoiMs, params SellerShopProductItem[] items) =>
        Gui(c, shop, new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, false, "shop-vs2", 1, null, [.. items], tuoiMs));

    private static async Task<List<SellerShopProduct>> DocHet(HttpClient c, long shop) =>
        (await c.GetFromJsonAsync<SellerShopProductsPage>(Url(shop, "/products?includeGone=true"), Web))!.Items;

    /// <summary>Đồng hồ của "máy app": thật + một độ lệch (nhanh / chậm so với Hub). App chỉ TRỪ hai giờ của chính nó nên độ lệch triệt tiêu — đúng cách <c>DongBoSanPhamVong</c> đo tuổi.</summary>
    private sealed class DongHoApp(TimeSpan lech)
    {
        public DateTimeOffset Now() => DateTimeOffset.UtcNow + lech;
    }

    private static long Tuoi(DongHoApp dh, DateTimeOffset lucDoc) => (long)(dh.Now() - lucDoc).TotalMilliseconds;

    // ═════════════════════════ C2 — lệch đồng hồ app ↔ Hub ═════════════════════════

    /// <summary>Ca <c>PB2_DongHoAppNhanh2Phut…</c> của phản biện + chậm 10 phút + nhanh 10 phút: SP bị đánh mất SAU lúc đọc thật thì phần tạm đọc trước đó KHÔNG được làm nó sống lại, bất kể đồng hồ app lệch bao nhiêu.</summary>
    [PgTheory]
    [InlineData(2)]
    [InlineData(-2)]
    [InlineData(10)]
    [InlineData(-10)]
    [InlineData(0)]
    public async Task C2_DongHoAppLech_SpMatSauLucDocThat_VanBiBoQua_KhongSongLai(int lechPhut)
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var app = new DongHoApp(TimeSpan.FromMinutes(lechPhut));
        await DongBoDay(c, shop, Sp(1), Sp(2));
        var lucDoc = app.Now();                                                    // app đọc SP từ Shopee (giờ CỦA APP)
        await Task.Delay(400);
        await DongBoDay(c, shop, Sp(1));                                           // SP 2 bị đánh mất SAU lúc đọc thật (giờ Hub)
        Assert.NotNull((await DocHet(c, shop)).Single(p => p.ItemId == 2).GoneAt);

        var r = await PhanTam(c, shop, Tuoi(app, lucDoc), Sp(1), Sp(2, "du-lieu-cu"));   // app đẩy phần tạm: gửi TUỔI, không gửi giờ

        Assert.Equal(1, r.Skipped);                                                // SP 2 bị bỏ qua dù đồng hồ app nhanh / chậm
        Assert.Equal(1, r.Upserted);
        var p2 = (await DocHet(c, shop)).Single(p => p.ItemId == 2);
        Assert.NotNull(p2.GoneAt);
        Assert.Equal("Ao", p2.Name);
    }

    /// <summary>Đối chứng: SP mất TRƯỚC lúc đọc (đọc sau, Shopee vẫn trả nó ⇒ thật sự quay lại) thì vẫn upsert — cũng bất kể lệch đồng hồ.</summary>
    [PgTheory]
    [InlineData(10)]
    [InlineData(-10)]
    public async Task C2_DongHoAppLech_SpMatTruocLucDoc_VanUpsertSongLai(int lechPhut)
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var app = new DongHoApp(TimeSpan.FromMinutes(lechPhut));
        await DongBoDay(c, shop, Sp(1), Sp(2));
        await DongBoDay(c, shop, Sp(1));                                           // SP 2 mất
        await Task.Delay(400);
        var lucDoc = app.Now();                                                    // đọc SAU khi mất

        var r = await PhanTam(c, shop, Tuoi(app, lucDoc), Sp(2, "da-quay-lai"));

        Assert.Equal((0, 1), (r.Skipped, r.Upserted));
        Assert.Null((await DocHet(c, shop)).Single(p => p.ItemId == 2).GoneAt);
    }

    /// <summary>Lệnh chốt: asOf do HUB tính (now − tuổi) nên lệch đồng hồ app không làm lệch <c>last_sync_at</c> / ranh giới "SP vừa đồng bộ sau asOf thì không đánh".</summary>
    [PgTheory]
    [InlineData(10)]
    [InlineData(-10)]
    public async Task C2_ChotDocDan_DongHoAppLech_AsOfTheoDongHoHub_SpDongBoSauAsOfKhongBiMat(int lechPhut)
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var app = new DongHoApp(TimeSpan.FromMinutes(lechPhut));
        await DongBoDay(c, shop, Sp(1), Sp(2));
        var batDau = app.Now();                                                    // lượt đọc bắt đầu (giờ CỦA APP)
        await Task.Delay(400);
        await PhanTam(c, shop, null, Sp(2));                                       // SP 2 được ai đó đồng bộ SAU lúc lượt bắt đầu

        var res = await c.PostAsJsonAsync(Url(shop, "/doc-dan-chot"), new SellerShopDocDanChotRequest("c2-chot", Tuoi(app, batDau), [1, 2], CaHai));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var ph = (await res.Content.ReadFromJsonAsync<SellerShopDocDanChotResponse>(Web))!;
        Assert.Equal(1, ph.Gone);                                                  // chỉ SP 1; SP 2 đồng bộ sau asOf ⇒ không mất
        var all = await DocHet(c, shop);
        Assert.NotNull(all.Single(p => p.ItemId == 1).GoneAt);
        Assert.Null(all.Single(p => p.ItemId == 2).GoneAt);
        var info = (await c.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, Web))!.Shops.Single(s => s.ShopId == shop);
        var gio = DateTimeOffset.UtcNow;
        Assert.True(info.LastSyncAt!.Value < gio && gio - info.LastSyncAt.Value < TimeSpan.FromMinutes(1), $"last_sync_at ({info.LastSyncAt:O}) phải là giờ HUB cách đây chừng nửa giây, không phải giờ app lệch {lechPhut} phút");
    }

    // ═════════════════════════ C3 — mốc gỡ cứng theo từng SP ═════════════════════════

    private static async Task<long> TaoYeuCauXoa(HttpClient c, long shop, params long[] ids)
    {
        var tao = await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest(ids, 0, SellerShopDeleteModes.Manual));
        Assert.True(tao.IsSuccessStatusCode, await tao.Content.ReadAsStringAsync());
        return JsonDocument.Parse(await tao.Content.ReadAsStringAsync()).RootElement.GetProperty("requestId").GetInt64();
    }

    private async Task<DateTimeOffset?> RemovedAt(long shop, long itemId)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT i.removed_at FROM seller_shop_delete_request_items i JOIN seller_shop_delete_requests q ON q.id = i.request_id WHERE q.shop_id = $1 AND i.item_id = $2;", conn);
        cmd.Parameters.AddWithValue(shop);
        cmd.Parameters.AddWithValue(itemId);
        var v = await cmd.ExecuteScalarAsync();
        return v is DateTime dt ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)) : null;
    }

    /// <summary>Ca <c>PB1_YeuCauHuyRoiVanBaoVerified…</c>: yêu cầu xoá bị HUỶ (finished_at = lúc huỷ) nhưng extension đang chạy vẫn xoá xong rồi báo verified SAU lúc app đọc — phần tạm đọc trước đó không được làm SP sống lại.</summary>
    [PgFact]
    public async Task C3_PB1_YeuCauHuyRoiVanBaoVerified_SauLucDoc_SpKhongSongLai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2));
        var rid = await TaoYeuCauXoa(c, shop, 2);
        var huy = await c.DeleteAsync(Url(shop, $"/delete-requests/{rid}"));                       // người dùng huỷ (extension đang xoá dở lô)
        Assert.True(huy.IsSuccessStatusCode, await huy.Content.ReadAsStringAsync());
        await Task.Delay(300);
        var app = new DongHoApp(TimeSpan.FromMinutes(-7));
        var lucDoc = app.Now();                                                                    // app đọc dần thấy SP 2 trên Shopee lúc này
        await Task.Delay(300);
        var kq = await c.PostAsJsonAsync(Url(shop, $"/delete-requests/{rid}/result"), new SellerShopDeleteResultRequest([2], [], false, null, null, true));   // extension xoá xong, báo verified
        Assert.True(kq.IsSuccessStatusCode, await kq.Content.ReadAsStringAsync());
        Assert.DoesNotContain(await DocHet(c, shop), p => p.ItemId == 2);                          // Hub đã gỡ cứng SP 2
        var rm = await RemovedAt(shop, 2);
        Assert.NotNull(rm);                                                                        // removed_at = lúc Hub nhận kết quả (SAU lúc huỷ và SAU lúc đọc)

        var r = await PhanTam(c, shop, Tuoi(app, lucDoc), Sp(1), Sp(2, "du-lieu-cu"));

        Assert.Equal(1, r.Skipped);
        Assert.Equal(1, r.Upserted);
        Assert.DoesNotContain(await DocHet(c, shop), p => p.ItemId == 2);                          // KHÔNG sống lại
    }

    [PgFact]
    public async Task C3_RemovedAt_ChiGhiKhiDeleted_GiuMocDauKhiBaoLai_NotDeletedKhongCo()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2), Sp(3));
        var rid = await TaoYeuCauXoa(c, shop, 1, 2, 3);
        Assert.Null(await RemovedAt(shop, 2));                                                     // chưa báo ⇒ NULL

        var kq = await c.PostAsJsonAsync(Url(shop, $"/delete-requests/{rid}/result"), new SellerShopDeleteResultRequest([1, 2], [3], false, null, null, true));
        Assert.True(kq.IsSuccessStatusCode, await kq.Content.ReadAsStringAsync());
        var m1 = await RemovedAt(shop, 1);
        Assert.NotNull(m1);
        Assert.NotNull(await RemovedAt(shop, 2));
        Assert.Null(await RemovedAt(shop, 3));                                                     // not-deleted ⇒ không có mốc gỡ

        await Task.Delay(200);
        var lai = await c.PostAsJsonAsync(Url(shop, $"/delete-requests/{rid}/result"), new SellerShopDeleteResultRequest([1, 2], [3], false, null, null, true));   // báo lại (mất phản hồi)
        Assert.True(lai.IsSuccessStatusCode);
        Assert.Equal(m1, await RemovedAt(shop, 1));                                                // mốc ĐẦU giữ nguyên (COALESCE)
    }

    [PgFact]
    public async Task C3_Migration13_CotRemovedAtCoVaDaGhiPhienBan()
    {
        await using var conn = await _app.MoDbAsync();
        await using (var cmd = new NpgsqlCommand("SELECT data_type FROM information_schema.columns WHERE table_name = 'seller_shop_delete_request_items' AND column_name = 'removed_at';", conn))
        {
            Assert.Equal("timestamp with time zone", await cmd.ExecuteScalarAsync() as string);
        }

        await using (var cmd = new NpgsqlCommand("SELECT count(*) FROM schema_version WHERE version = 13;", conn))
        {
            Assert.Equal(1L, await cmd.ExecuteScalarAsync());
        }
    }

    // ═════════════════════════ C3 / C8 — biên chính xác của mốc (hàm tuyệt đối) ═════════════════════════

    private async Task ChenDongSp(NpgsqlConnection conn, long shop, long itemId, DateTimeOffset? goneAt)
    {
        await using (var shopCmd = new NpgsqlCommand("INSERT INTO seller_shops (shop_id, shop_name) VALUES ($1, 'x') ON CONFLICT (shop_id) DO NOTHING;", conn))
        {
            shopCmd.Parameters.AddWithValue(shop);
            await shopCmd.ExecuteNonQueryAsync();
        }

        await using var cmd = new NpgsqlCommand("INSERT INTO seller_shop_products (shop_id, item_id, status, synced_at, gone_at, first_seen_at) VALUES ($1, $2, 'live', now(), $3, now());", conn);
        cmd.Parameters.AddWithValue(shop);
        cmd.Parameters.AddWithValue(itemId);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz, Value = goneAt is { } g ? g : DBNull.Value });
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>C8, biên "gone_at &gt;= observedAt": BẰNG ĐÚNG mốc ⇒ coi là mất SAU lúc đọc (bỏ qua, an toàn phía không sống lại); sớm hơn 1 µs ⇒ không bỏ qua. Đột biến <c>&gt;=</c> → <c>&gt;</c> đỏ.</summary>
    [PgFact]
    public async Task C8_BienGoneAt_BangDungObservedAt_BiBoQua_SomHonMotMicroGiayKhong()
    {
        var shop = ShopMoi();
        var obs = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        await using var conn = await _app.MoDbAsync();
        await ChenDongSp(conn, shop, 1, obs);                               // gone_at == observedAt
        await ChenDongSp(conn, shop, 2, obs.AddTicks(-10));                 // sớm hơn 1 µs
        await ChenDongSp(conn, shop, 3, obs.AddTicks(10));                  // muộn hơn 1 µs
        await ChenDongSp(conn, shop, 4, null);                              // chưa mất

        var mat = await ProductDb.SellerShopsDaMatSauMocTaiMoc(conn, null, shop, [1, 2, 3, 4], obs, default);

        Assert.Equal([1L, 3], mat.Order().ToArray());
    }

    /// <summary>C3 + C8, biên "COALESCE(removed_at, finished_at) &gt;= observedAt": removed_at ưu tiên finished_at; không có removed_at (dòng cũ) thì rơi về finished_at; bằng đúng mốc ⇒ bỏ qua.</summary>
    [PgFact]
    public async Task C3_BienMocGoCung_RemovedAtUuTienHonFinishedAt_ThieuThiRoiVeFinishedAt_BangDungMocBoQua()
    {
        var shop = ShopMoi();
        var obs = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        await using var conn = await _app.MoDbAsync();
        await using (var cmd = new NpgsqlCommand("INSERT INTO seller_shops (shop_id, shop_name) VALUES ($1, 'x');", conn))
        {
            cmd.Parameters.AddWithValue(shop);
            await cmd.ExecuteNonQueryAsync();
        }

        // (itemId, finished_at, removed_at)
        var ca = new (long Id, DateTimeOffset Finished, DateTimeOffset? Removed)[]
        {
            (11, obs.AddHours(-5), obs.AddTicks(10)),     // yêu cầu HUỶ sớm (finished_at cũ) nhưng removed_at SAU observedAt ⇒ bỏ qua (ca PB1)
            (12, obs.AddHours(5), obs.AddTicks(-10)),     // finished_at sau nhưng removed_at TRƯỚC observedAt ⇒ removed_at thắng ⇒ KHÔNG bỏ qua
            (13, obs.AddTicks(10), null),                 // dòng cũ không có removed_at ⇒ finished_at SAU ⇒ bỏ qua
            (14, obs.AddTicks(-10), null),                // finished_at TRƯỚC ⇒ không
            (15, obs, null),                              // finished_at BẰNG ⇒ bỏ qua
            (16, obs.AddHours(-1), obs),                  // removed_at BẰNG đúng mốc ⇒ bỏ qua
        };
        foreach (var (id, fin, rem) in ca)
        {
            await using var cmd = new NpgsqlCommand(@"
WITH q AS (INSERT INTO seller_shop_delete_requests (shop_id, status, days, finished_at, mode) VALUES ($1, 'cancelled', 0, $3, 'manual') RETURNING id)
INSERT INTO seller_shop_delete_request_items (request_id, item_id, sku, outcome, removed_at) SELECT id, $2, 'S', 'deleted', $4 FROM q;", conn);
            cmd.Parameters.AddWithValue(shop);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz, Value = fin });
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz, Value = rem is { } r ? r : DBNull.Value });
            await cmd.ExecuteNonQueryAsync();
        }

        var mat = await ProductDb.SellerShopsDaMatSauMocTaiMoc(conn, null, shop, [.. ca.Select(x => x.Id)], obs, default);

        Assert.Equal([11L, 13, 15, 16], mat.Order().ToArray());
    }

    // ═════════════════════════ C8 — chốt dọn seller_shop_sync_runs cũ ═════════════════════════

    private async Task<List<string>> CacLuotSync(long shop)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand("SELECT sync_id FROM seller_shop_sync_runs WHERE shop_id = $1 ORDER BY sync_id;", conn);
        cmd.Parameters.AddWithValue(shop);
        var ds = new List<string>();
        await using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync()) ds.Add(rd.GetString(0));
        return ds;
    }

    [PgFact]
    public async Task C8_LenhChotDonLuotSyncBoDoQuaHaiNgay_GiuLuotMoi_VaLuotCuaShopKhac()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var shopKhac = ShopMoi();
        await DongBoDay(c, shop, Sp(1));                                                           // tạo dòng shop (và một lượt sync ĐÃ chốt, mới)
        await DongBoDay(c, shopKhac, Sp(1));
        // lượt bỏ dở: một cũ (3 ngày), một mới (1 ngày) — tạo bằng phần tạm rồi lùi started_at
        var cu = "run-cu-" + Guid.NewGuid().ToString("N")[..8];
        var moi = "run-moi-" + Guid.NewGuid().ToString("N")[..8];
        foreach (var id in new[] { cu, moi }) { await Gui(c, shop, new SellerShopSyncRequest(id, 0, false, "x", 1, null, [Sp(2)])); }
        await Gui(c, shopKhac, new SellerShopSyncRequest(cu, 0, false, "x", 1, null, [Sp(2)]));    // cùng sync_id nhưng shop KHÁC — không được đụng
        await using (var conn = await _app.MoDbAsync())
        {
            foreach (var (s, id, ngay) in new[] { (shop, cu, 3), (shop, moi, 1), (shopKhac, cu, 3) })
            {
                await using var cmd = new NpgsqlCommand($"UPDATE seller_shop_sync_runs SET started_at = now() - interval '{ngay} days' WHERE shop_id = $1 AND sync_id = $2;", conn);
                cmd.Parameters.AddWithValue(s);
                cmd.Parameters.AddWithValue(id);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        Assert.Contains(cu, await CacLuotSync(shop));

        var res = await c.PostAsJsonAsync(Url(shop, "/doc-dan-chot"), new SellerShopDocDanChotRequest("c8-chot", 0, [], CaHai));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var con = await CacLuotSync(shop);
        Assert.DoesNotContain(cu, con);                                                            // cũ quá 2 ngày ⇒ dọn
        Assert.Contains(moi, con);                                                                 // 1 ngày ⇒ giữ
        Assert.Contains(cu, await CacLuotSync(shopKhac));                                          // shop khác không bị đụng
    }

    [PgFact]
    public async Task C8_GuiLaiCungSyncId_ThanhCongNhuLanDau_KhongDonGi()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1));
        var cu = "run-cu-" + Guid.NewGuid().ToString("N")[..8];
        await Gui(c, shop, new SellerShopSyncRequest(cu, 0, false, "x", 1, null, [Sp(2)]));
        var r1 = await c.PostAsJsonAsync(Url(shop, "/doc-dan-chot"), new SellerShopDocDanChotRequest("c8-lai", 0, [], CaHai));
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        await using (var conn = await _app.MoDbAsync())
        {
            await using var cmd = new NpgsqlCommand("UPDATE seller_shop_sync_runs SET started_at = now() - interval '5 days' WHERE shop_id = $1 AND sync_id = $2;", conn);
            cmd.Parameters.AddWithValue(shop);
            cmd.Parameters.AddWithValue(cu);
            await cmd.ExecuteNonQueryAsync();
        }

        var r2 = await c.PostAsJsonAsync(Url(shop, "/doc-dan-chot"), new SellerShopDocDanChotRequest("c8-lai", 0, [], CaHai));   // gửi lại vì mất phản hồi
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        Assert.Contains(cu, await CacLuotSync(shop));                                              // đường idempotent KHÔNG ghi gì ⇒ không dọn
    }
}

/// <summary>Theory chỉ chạy khi có Postgres cục bộ (như <see cref="HarvestedProductsHttpTests.PgFactAttribute"/>); không có thì Skip kèm lý do.</summary>
public sealed class PgTheoryAttribute : TheoryAttribute
{
    public PgTheoryAttribute()
    {
        if (!PgAdmin.Reachable.Value) Skip = "Không kết nối được Postgres test (" + PgAdmin.ConnString + ") — đặt HUB_TEST_PG_CONN.";
    }
}

/// <summary>Migration 13 (<c>removed_at</c>, đọc dần vòng sửa 2 — C3) chạy trên DB ĐÃ deploy bản 12 và chạy lại vô hại (mẫu của <c>Migration12_…</c>).</summary>
public sealed class Migration13Tests
{
    [PgFact]
    public async Task Migration13_ThemCotRemovedAt_TrenDbBan12_ChayLaiVoHai_KhongDeMocDaCo()
    {
        var db = "hub_mig13_" + Guid.NewGuid().ToString("N");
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
            Assert.Equal(ProductDb.LatestMigrationVersion, (int)(await One("SELECT max(version) FROM schema_version"))!);
            // Đưa về hình DB đã deploy bản 12: bỏ cột + bản ghi version 13, có một yêu cầu xoá cũ đã xoá xong (chưa có removed_at).
            await Exec("ALTER TABLE seller_shop_delete_request_items DROP COLUMN removed_at; DELETE FROM schema_version WHERE version = 13;");
            await Exec("WITH q AS (INSERT INTO seller_shop_delete_requests (shop_id, status, days, finished_at, mode) VALUES (1, 'done', 0, now(), 'manual') RETURNING id) INSERT INTO seller_shop_delete_request_items (request_id, item_id, outcome) SELECT id, 5, 'deleted' FROM q;");
            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);
            Assert.Equal(1L, await One("SELECT count(*) FROM schema_version WHERE version = 13"));
            Assert.IsType<DBNull>(await One("SELECT removed_at FROM seller_shop_delete_request_items WHERE item_id = 5"));   // hàng cũ: NULL (so bằng finished_at như trước)

            // Ép chạy lại thân migration 13: IF NOT EXISTS → không lỗi, không đè removed_at đã có.
            await Exec("UPDATE seller_shop_delete_request_items SET removed_at = '2026-12-02 10:00:00+00'; DELETE FROM schema_version WHERE version = 13;");
            await using (var pdb = new ProductDb(conn)) await pdb.InitAsync(CancellationToken.None);
            Assert.Equal(new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc), ((DateTime)(await One("SELECT removed_at FROM seller_shop_delete_request_items WHERE item_id = 5"))!).ToUniversalTime());
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            try { PgAdmin.Exec($"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE);"); } catch { }
        }
    }
}
