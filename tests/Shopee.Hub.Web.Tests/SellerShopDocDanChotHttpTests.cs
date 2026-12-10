using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Shopee.Core.Coordination;
using Shopee.Hub;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// <b>ĐỌC DẦN — phần Hub</b> (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md, mục 7, H1–H4 + mục 8, C2 / C3 / C8) trên host thật + Postgres thật (fixture của <see cref="HarvestedProductsHttpTests"/>):
/// lệnh chốt RIÊNG <c>POST {shopId}/doc-dan-chot</c> (shop-unknown / hub-newer / chỉ id đích danh / không đánh SP vừa đồng bộ sau asOf / gửi lại cùng syncId / hai lệnh đua nhau / kiểm body / dọn lượt sync cũ)
/// và tuổi đọc <c>observedAgeMs</c> của phần tạm (bỏ qua SP mất / gỡ cứng SAU lúc đọc; mốc gỡ cứng theo TỪNG SP; không có tuổi thì hành vi cũ y nguyên). Mốc là TUỔI (ms) — Hub tự tính bằng đồng hồ của Hub (C2).
/// </summary>
public sealed class SellerShopDocDanChotHttpTests : IClassFixture<HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly HarvestHubApp _app;

    public SellerShopDocDanChotHttpTests(HarvestHubApp app) => _app = app;

    private static long ShopMoi() => Random.Shared.NextInt64(100_000_000, 900_000_000);

    private static string Url(long shop, string tail = "") => $"{HubRoutes.SellerShops}/{shop}{tail}";

    private static SellerShopProductItem Sp(long itemId, string status = "live", string name = "Ao") =>
        new(itemId, name, "S" + itemId, status, 99000, 129000, 10, "cover-" + itemId, null);

    private static readonly List<string> CaHai = [SellerShopStatuses.Live, SellerShopStatuses.Draft];

    /// <summary>Một lượt đầy đủ một phần có phần cuối (như Product Man): dựng dữ liệu nền + đặt last_sync_at = now.</summary>
    private static async Task<SellerShopSyncResponse> DongBoDay(HttpClient c, long shop, params SellerShopProductItem[] items) =>
        await Gui(c, shop, new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, true, "shop-doc-dan", 1, CaHai, [.. items]));

    /// <summary>TUỔI (ms) của một mốc theo đồng hồ "của app" TẠI LÚC GỌI — đúng cách app đo: lúc gửi trừ lúc đọc (không phụ thuộc đồng hồ máy app lệch Hub bao nhiêu, vì app chỉ trừ hai giờ của chính nó).</summary>
    private static long Tuoi(DateTimeOffset moc) => (long)(DateTimeOffset.UtcNow - moc).TotalMilliseconds;

    /// <summary>Phần TẠM (không chốt) như đọc dần đẩy; <paramref name="daDocLuc"/> = lúc app đọc (null ⇒ không gửi tuổi).</summary>
    private static Task<SellerShopSyncResponse> PhanTam(HttpClient c, long shop, DateTimeOffset? daDocLuc, params SellerShopProductItem[] items) =>
        Gui(c, shop, new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, false, "shop-doc-dan", 1, null, [.. items], daDocLuc is { } l ? Tuoi(l) : null));

    private static async Task<SellerShopSyncResponse> Gui(HttpClient c, long shop, SellerShopSyncRequest r)
    {
        var res = await c.PostAsJsonAsync(Url(shop, "/sync"), r);
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SellerShopSyncResponse>(Web))!;
    }

    private static Task<HttpResponseMessage> Chot(HttpClient c, long shop, string syncId, DateTimeOffset? asOf, long[] goneIds, List<string>? trangThai = null) =>
        c.PostAsJsonAsync(Url(shop, "/doc-dan-chot"), new SellerShopDocDanChotRequest(syncId, asOf is { } a ? Tuoi(a) : null, [.. goneIds], trangThai ?? CaHai));

    /// <summary>Hub tính asOf bằng đồng hồ của Hub từ tuổi gửi lên nên khác asOf test chọn đúng bằng độ trễ HTTP trong tiến trình (vài mili giây, luôn DƯƠNG): so với dung sai rộng cho máy chậm.</summary>
    private static void GanBang(DateTimeOffset mong, DateTimeOffset thuc, string ten)
        => Assert.True(thuc >= mong - TimeSpan.FromMilliseconds(1) && thuc - mong < TimeSpan.FromSeconds(3), $"{ten}: mong ≈ {mong:O} (+ độ trễ HTTP), thực {thuc:O}");

    private static async Task<SellerShopDocDanChotResponse> ChotOk(HttpClient c, long shop, string syncId, DateTimeOffset asOf, params long[] goneIds)
    {
        var res = await Chot(c, shop, syncId, asOf, goneIds);
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SellerShopDocDanChotResponse>(Web))!;
    }

    private static async Task<List<SellerShopProduct>> DocHet(HttpClient c, long shop) =>
        (await c.GetFromJsonAsync<SellerShopProductsPage>(Url(shop, "/products?includeGone=true"), Web))!.Items;

    private static async Task<SellerShopInfo> ThongTinShop(HttpClient c, long shop) =>
        (await c.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, Web))!.Shops.Single(s => s.ShopId == shop);

    private static async Task<string> MaLoi(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString()!;

    private async Task<string?> LastSyncId(long shop)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand("SELECT last_sync_id FROM seller_shops WHERE shop_id = $1;", conn);
        cmd.Parameters.AddWithValue(shop);
        return await cmd.ExecuteScalarAsync() as string;
    }

    /// <summary>Làm tròn xuống micro giây (Postgres lưu µs) để so mốc.</summary>
    private static DateTimeOffset Us(DateTimeOffset t) => new(t.UtcTicks / 10 * 10, TimeSpan.Zero);

    // ═════════════════════════ H1 — lệnh chốt ═════════════════════════

    [PgFact]
    public async Task H1_ShopChuaCoDong_404ShopUnknown_KhongGhiGi()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();

        var res = await Chot(c, shop, "s1", DateTimeOffset.UtcNow, [1, 2]);

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("shop-unknown", await MaLoi(res));
        Assert.DoesNotContain((await c.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, Web))!.Shops, s => s.ShopId == shop);   // không tạo dòng shop
    }

    [PgFact]
    public async Task H1_HubCoLuotMoiHonAsOf_409HubNewerKemMoc_KhongGhiGi()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2));
        var truoc = await ThongTinShop(c, shop);
        var asOf = DateTimeOffset.UtcNow.AddHours(-1);   // lượt đọc bắt đầu 1 giờ trước, Product Man vừa chốt SAU đó

        var res = await Chot(c, shop, "s-newer", asOf, [1]);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("hub-newer", body.GetProperty("error").GetString());
        Assert.Equal(truoc.LastSyncAt!.Value.UtcTicks / 10, body.GetProperty("lastSyncAt").GetDateTimeOffset().UtcTicks / 10);
        Assert.All(await DocHet(c, shop), p => Assert.Null(p.GoneAt));   // không đánh mất gì
        var sau = await ThongTinShop(c, shop);
        Assert.Equal(truoc.LastSyncAt, sau.LastSyncAt);                  // mốc không đổi
        Assert.NotEqual("s-newer", await LastSyncId(shop));
    }

    [PgFact]
    public async Task H1_ChiIdTrongDanhSachBiMat_LastSyncAtBangAsOf_LastSyncIdVaTrangThai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2), Sp(3), Sp(4, "draft"), new SellerShopProductItem(5, "An", "S5", "banned", 1, 1, 1, null, null));
        var asOf = DateTimeOffset.UtcNow;

        var r = await ChotOk(c, shop, "chot-1", asOf, 2, 4, 5, 999);   // 5: trạng thái banned KHÔNG thuộc completeStatuses; 999: không có dòng

        Assert.True(r.Finalized);
        Assert.Equal(2, r.Gone);                                       // chỉ 2 (live) và 4 (draft)
        var all = await DocHet(c, shop);
        Assert.Equal([2L, 4], all.Where(p => p.GoneAt is not null).Select(p => p.ItemId));
        Assert.Null(all.Single(p => p.ItemId == 1).GoneAt);            // 1 và 3 KHÔNG nằm trong danh sách ⇒ không mất dù Hub chưa thấy lượt này đụng tới
        Assert.Null(all.Single(p => p.ItemId == 3).GoneAt);
        Assert.Null(all.Single(p => p.ItemId == 5).GoneAt);
        var info = await ThongTinShop(c, shop);
        GanBang(asOf, info.LastSyncAt!.Value, "last_sync_at");        // last_sync_at = asOf = now − tuổi (không phải now)
        Assert.True(DateTimeOffset.UtcNow - info.LastSyncAt!.Value >= TimeSpan.Zero);
        Assert.Equal(["live", "draft"], info.LastCompleteStatuses);
        Assert.Equal("chot-1", await LastSyncId(shop));
        Assert.Equal(2, r.Counts!["live"]);                            // 1, 3
    }

    /// <summary>
    /// Vòng sửa 3, D3: khoá luật <c>last_sync_at = asOf = now() − tuổi</c> với tuổi LỚN. Bài cũ chỉ gửi tuổi ≈ 0 nên đột biến <c>GREATEST(asOf, now())</c> (mốc không bao giờ cũ hơn bây giờ) không bị bắt.
    /// Lượt đọc dần kéo dài nhiều ngày: mốc phải là lúc lượt BẮT ĐẦU (2 ngày trước), không phải lúc chốt — nếu không, SP ai đó đồng bộ trong 2 ngày đó không còn được tính "mới hơn" và Product Man chốt xen không bị phát hiện.
    /// </summary>
    [PgFact]
    public async Task D3_TuoiLon_LastSyncAtBangNowTruTuoi_KhongBaoGioBangNow()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await PhanTam(c, shop, null, Sp(1), Sp(2));     // shop mới chỉ có phần tạm (đọc dần): chưa có last_sync_at nên không bị hub-newer
        var asOf = DateTimeOffset.UtcNow.AddDays(-2);   // lượt đọc bắt đầu 2 ngày trước
        var truocChot = DateTimeOffset.UtcNow;
        var r = await ChotOk(c, shop, "chot-tuoi-lon", asOf, 1);

        Assert.True(r.Finalized);
        var info = await ThongTinShop(c, shop);
        var sauChot = DateTimeOffset.UtcNow;
        // last_sync_at ≈ now − 2 ngày (cộng độ trễ HTTP), và CÁCH now ít nhất ~2 ngày: bị đột biến GREATEST(asOf, now()) thì sẽ ≈ now.
        GanBang(asOf, info.LastSyncAt!.Value, "last_sync_at");
        Assert.True(truocChot - info.LastSyncAt!.Value > TimeSpan.FromDays(2) - TimeSpan.FromMinutes(1), $"last_sync_at {info.LastSyncAt:O} phải cũ hơn now ≈ 2 ngày (now ≈ {truocChot:O})");
        Assert.True(sauChot - info.LastSyncAt!.Value > TimeSpan.FromDays(2) - TimeSpan.FromMinutes(1));
        Assert.Equal("chot-tuoi-lon", await LastSyncId(shop));
    }

    [PgFact]
    public async Task H1_SpDuocDongBoSauAsOf_KhongBiMat()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2));
        var asOf = DateTimeOffset.UtcNow;
        await Task.Delay(400);
        await PhanTam(c, shop, null, Sp(2));                           // Product Man / lượt khác vừa thấy SP 2 SAU asOf

        var r = await ChotOk(c, shop, "chot-sau", asOf, 1, 2);

        Assert.Equal(1, r.Gone);
        var all = await DocHet(c, shop);
        Assert.NotNull(all.Single(p => p.ItemId == 1).GoneAt);
        Assert.Null(all.Single(p => p.ItemId == 2).GoneAt);
    }

    [PgFact]
    public async Task H1_GuiLaiCungSyncId_ThanhCongNhuLanDau_KhongGhiGiThem()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2), Sp(3));
        var asOf = DateTimeOffset.UtcNow;
        var lan1 = await ChotOk(c, shop, "chot-lai", asOf, 1);
        Assert.Equal(1, lan1.Gone);
        var luc1 = (await ThongTinShop(c, shop)).LastSyncAt;

        // Mất phản hồi, client gửi lại — lần này kèm danh sách KHÁC (không được áp) và asOf khác.
        var lan2 = await ChotOk(c, shop, "chot-lai", asOf.AddSeconds(-1), 2, 3);

        Assert.True(lan2.Finalized);
        Assert.Equal(0, lan2.Gone);
        var all = await DocHet(c, shop);
        Assert.Equal([1L], all.Where(p => p.GoneAt is not null).Select(p => p.ItemId));
        Assert.Equal(luc1, (await ThongTinShop(c, shop)).LastSyncAt);
    }

    [PgFact]
    public async Task H1_HaiLenhChotDuaNhau_KhongBaoGioLuiMoc_LenhAsOfMoiLuonThanhCong()
    {
        var c = await _app.KhachCoTokenAsync();
        for (var lan = 0; lan < 6; lan++)
        {
            var shop = ShopMoi();
            await DongBoDay(c, shop, Sp(1), Sp(2), Sp(3), Sp(4));
            var asOfCu = DateTimeOffset.UtcNow;
            await Task.Delay(600);                                         // khoảng cách ≫ độ trễ HTTP: thứ tự asOf Hub tính ra không đảo
            var asOfMoi = DateTimeOffset.UtcNow;

            var a = Chot(c, shop, "dua-cu", asOfCu, [1]);
            var b = Chot(c, shop, "dua-moi", asOfMoi, [2]);
            var rs = await Task.WhenAll(a, b);

            Assert.Equal(HttpStatusCode.OK, rs[1].StatusCode);                                                  // lệnh asOf mới luôn được
            Assert.True(rs[0].StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, rs[0].StatusCode.ToString());
            var info = await ThongTinShop(c, shop);
            GanBang(asOfMoi, info.LastSyncAt!.Value, "last_sync_at");                                            // mốc KHÔNG lùi về asOf cũ
            Assert.Equal("dua-moi", await LastSyncId(shop));
            var mat = (await DocHet(c, shop)).Where(p => p.GoneAt is not null).Select(p => p.ItemId).Order().ToList();
            Assert.Equal(rs[0].StatusCode == HttpStatusCode.OK ? [1L, 2] : [2L], mat);                          // 409 ⇒ lệnh cũ không ghi gì
        }
    }

    [PgFact]
    public async Task H1_KiemBody_400()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1));
        var ok = DateTimeOffset.UtcNow;

        async Task Bad(string loi, Task<HttpResponseMessage> req)
        {
            var res = await req;
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal(loi, await MaLoi(res));
        }

        await Bad("sync-id", Chot(c, shop, "co dau cach", ok, [1]));
        await Bad("sync-id", Chot(c, shop, "", ok, [1]));
        await Bad("as-of", Chot(c, shop, "x1", null, [1]));
        await Bad("as-of", Chot(c, shop, "x2", ok.AddMinutes(6), [1]));                   // tuổi ÂM (mốc ở tương lai)
        await Bad("as-of", Chot(c, shop, "x3", ok.AddDays(-(SellerShopLimits.MaxDocDanTuoiNgay + 1)), [1]));   // tuổi quá trần
        await Bad("gone-ids", Chot(c, shop, "x4", ok, [0]));
        await Bad("gone-ids", Chot(c, shop, "x5", ok, [-3]));
        await Bad("too-many-gone-ids", Chot(c, shop, "x6", ok, [.. Enumerable.Range(1, SellerShopLimits.MaxDocDanGoneIds + 1).Select(i => (long)i)]));
        await Bad("complete-statuses", Chot(c, shop, "x7", ok, [1], []));
        await Bad("complete-statuses", Chot(c, shop, "x8", ok, [1], ["Live!"]));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(Url(shop, "/doc-dan-chot"), new { syncId = "x9", asOfAgeMs = 1000 })).StatusCode);   // thiếu goneIds
        var sai = await c.PostAsJsonAsync($"{HubRoutes.SellerShops}/abc/doc-dan-chot", new SellerShopDocDanChotRequest("x11", 1000, [1], CaHai));
        Assert.Equal(HttpStatusCode.BadRequest, sai.StatusCode);
        Assert.Equal("shop-id", await MaLoi(sai));
        // Trần đúng 5.000 id thì hợp lệ.
        var r = await Chot(c, shop, "x10", ok, [.. Enumerable.Range(1_000_000, SellerShopLimits.MaxDocDanGoneIds).Select(i => (long)i)]);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.All(await DocHet(c, shop), p => Assert.Null(p.GoneAt));
    }

    [Fact]
    public void H1_ValidateThuan_CacCa()
    {
        SellerShopDocDanChotRequest Rq(string? id = "ok", long? tuoi = 0, List<long>? gone = null, List<string>? cs = null) =>
            new(id, tuoi, gone ?? [1], cs ?? ["live"]);

        Assert.Null(ProductDb.ValidateSellerShopDocDanChot(Rq()));
        Assert.Null(ProductDb.ValidateSellerShopDocDanChot(Rq(tuoi: 1)));
        Assert.Equal("as-of", ProductDb.ValidateSellerShopDocDanChot(Rq(tuoi: -1))!.Error);                  // tuổi ÂM
        Assert.Null(ProductDb.ValidateSellerShopDocDanChot(Rq(tuoi: SellerShopLimits.MaxDocDanTuoiMs)));      // đúng biên 150 ngày
        Assert.Equal("as-of", ProductDb.ValidateSellerShopDocDanChot(Rq(tuoi: SellerShopLimits.MaxDocDanTuoiMs + 1))!.Error);
        Assert.Equal("as-of", ProductDb.ValidateSellerShopDocDanChot(Rq(tuoi: null))!.Error);
        Assert.True(SellerShopLimits.MaxDocDanTuoiNgay >= 120, "lượt đọc dần sống tới 120 ngày (pha đối chiếu) — trần tuổi phải cho phép chốt");
        Assert.Equal("body-required", ProductDb.ValidateSellerShopDocDanChot(null)!.Error);
        Assert.Equal("sync-id", ProductDb.ValidateSellerShopDocDanChot(Rq(id: null))!.Error);
        Assert.Equal("gone-ids", ProductDb.ValidateSellerShopDocDanChot(new("ok", 0, null, ["live"]))!.Error);
        Assert.Null(ProductDb.ValidateSellerShopDocDanChot(Rq(gone: [])));                                    // danh sách rỗng hợp lệ (chốt mà không mất gì)
        Assert.Equal("complete-statuses", ProductDb.ValidateSellerShopDocDanChot(new("ok", 0, [1], null))!.Error);
    }

    /// <summary>C8 (biên còn sống): <c>last_sync_at</c> BẰNG ĐÚNG asOf không phải "Hub mới hơn" — đó là chính lệnh chốt trước của lượt này; chỉ nghiêm ngặt LỚN HƠN mới là. Đột biến <c>&gt;</c> → <c>&gt;=</c> làm lượt gửi lại sau khi
    /// chốt thành công mà mất phản hồi bị coi nhầm là máy khác đã chốt.</summary>
    [Fact]
    public void C8_LaHubMoiHon_BangDungAsOfKhongPhaiMoiHon_ChiNghiemNgatLonHon()
    {
        var asOf = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        Assert.False(ProductDb.LaHubMoiHon(asOf, asOf));                                                  // bằng đúng ⇒ KHÔNG
        Assert.True(ProductDb.LaHubMoiHon(asOf.AddTicks(10), asOf));                                      // hơn 1 µs ⇒ có
        Assert.False(ProductDb.LaHubMoiHon(asOf.AddTicks(-10), asOf));
        Assert.False(ProductDb.LaHubMoiHon(null, asOf));                                                  // chưa chốt lượt nào
    }

    // ═════════════════════════ H2 — observedAt của phần tạm ═════════════════════════

    [PgFact]
    public async Task H2_SpMatSauObservedAt_BiBoQua_KhongSongLai_TraSoBoQua()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2), Sp(3));
        var daDoc = DateTimeOffset.UtcNow;                              // app ĐỌC các SP từ Shopee lúc này
        await Task.Delay(400);
        await DongBoDay(c, shop, Sp(1), Sp(3));                         // SAU đó SP 2 bị đánh mất (người dùng xoá qua Product Man / lượt chốt khác)
        Assert.NotNull((await DocHet(c, shop)).Single(p => p.ItemId == 2).GoneAt);

        var r = await PhanTam(c, shop, daDoc, Sp(1), Sp(2, name: "du-lieu-cu"), Sp(3));

        Assert.Equal(1, r.Skipped);
        Assert.Equal(2, r.Upserted);
        var p2 = (await DocHet(c, shop)).Single(p => p.ItemId == 2);
        Assert.NotNull(p2.GoneAt);                                       // KHÔNG sống lại
        Assert.Equal("Ao", p2.Name);                                     // dữ liệu cũ không ghi đè
    }

    [PgFact]
    public async Task H2_SpMatTruocObservedAt_VanUpsert_SongLaiNhuCu()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2));
        await DongBoDay(c, shop, Sp(1));                                 // SP 2 mất
        await Task.Delay(400);
        var daDoc = DateTimeOffset.UtcNow;                              // đọc SAU khi 2 mất: Shopee vẫn trả SP 2 ⇒ nó thật sự quay lại

        var r = await PhanTam(c, shop, daDoc, Sp(2, name: "da-quay-lai"));

        Assert.Equal((0, 1), (r.Skipped, r.Upserted));
        var p2 = (await DocHet(c, shop)).Single(p => p.ItemId == 2);
        Assert.Null(p2.GoneAt);
        Assert.Equal("da-quay-lai", p2.Name);
    }

    [PgFact]
    public async Task H2_KhongCoObservedAt_HanhViCuYNguyen_SongLai()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2));
        await DongBoDay(c, shop, Sp(1));                                 // 2 mất
        Assert.NotNull((await DocHet(c, shop)).Single(p => p.ItemId == 2).GoneAt);

        var r = await PhanTam(c, shop, null, Sp(2));

        Assert.Equal((0, 1), (r.Skipped, r.Upserted));
        Assert.Null((await DocHet(c, shop)).Single(p => p.ItemId == 2).GoneAt);
    }

    /// <summary>Yêu cầu xoá đã kết thúc (verified) gỡ CỨNG dòng SP: tạo trực tiếp bằng SQL (đúng hình dạng dữ liệu của <c>ApplySellerShopDeleteResultAsync</c>) để kiểm cả hai phía của mốc.</summary>
    private async Task GoCungBangYeuCauXoa(long shop, long itemId, string finishedAtSql)
    {
        await using var conn = await _app.MoDbAsync();
        await using (var cmd = new NpgsqlCommand("DELETE FROM seller_shop_products WHERE shop_id = $1 AND item_id = $2;", conn))
        {
            cmd.Parameters.AddWithValue(shop);
            cmd.Parameters.AddWithValue(itemId);
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = new NpgsqlCommand($@"
WITH q AS (INSERT INTO seller_shop_delete_requests (shop_id, status, days, finished_at, deleted_count, mode) VALUES ($1, 'done', 30, {finishedAtSql}, 1, 'manual') RETURNING id)
INSERT INTO seller_shop_delete_request_items (request_id, item_id, sku, outcome) SELECT id, $2, 'S', 'deleted' FROM q;", conn))
        {
            cmd.Parameters.AddWithValue(shop);
            cmd.Parameters.AddWithValue(itemId);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    [PgFact]
    public async Task H2_SpGoCungSauObservedAt_BiBoQua_KhongTaoLaiDong()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2));
        var daDoc = DateTimeOffset.UtcNow;
        await Task.Delay(400);
        await GoCungBangYeuCauXoa(shop, 2, "now()");                      // người dùng xoá thật qua Product Man SAU lúc app đọc

        var r = await PhanTam(c, shop, daDoc, Sp(1), Sp(2, name: "du-lieu-cu"));

        Assert.Equal((1, 1), (r.Skipped, r.Upserted));
        Assert.DoesNotContain(await DocHet(c, shop), p => p.ItemId == 2);   // dòng KHÔNG xuất hiện lại
    }

    [PgFact]
    public async Task H2_SpGoCungTruocObservedAt_VanUpsert()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1), Sp(2));
        await GoCungBangYeuCauXoa(shop, 2, "now()");
        await Task.Delay(400);
        var daDoc = DateTimeOffset.UtcNow;                              // đọc SAU khi xoá cứng: Shopee còn trả SP 2 ⇒ người dùng đăng lại, đúng là có thật

        var r = await PhanTam(c, shop, daDoc, Sp(2, name: "dang-lai"));

        Assert.Equal((0, 1), (r.Skipped, r.Upserted));
        Assert.Equal("dang-lai", (await DocHet(c, shop)).Single(p => p.ItemId == 2).Name);
    }

    [PgFact]
    public async Task H2_TuoiDocSai_400_ObservedAge()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        foreach (var tuoi in new long[] { -1, SellerShopLimits.MaxDocDanTuoiMs + 1 })
        {
            var res = await c.PostAsJsonAsync(Url(shop, "/sync"), new SellerShopSyncRequest("ob1", 0, false, "x", 1, null, [Sp(1)], tuoi));
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("observed-age", await MaLoi(res));
        }

        // đúng biên: 0 và trần đều hợp lệ
        foreach (var tuoi in new long[] { 0, SellerShopLimits.MaxDocDanTuoiMs })
        {
            var res = await c.PostAsJsonAsync(Url(shop, "/sync"), new SellerShopSyncRequest("ob2" + tuoi, 0, false, "x", 1, null, [Sp(1)], tuoi));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
    }

    [PgFact]
    public async Task H2_SpTonTai_ObservedAtKhongDoiGi_UpsertBinhThuong()
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await DongBoDay(c, shop, Sp(1));
        var daDoc = DateTimeOffset.UtcNow.AddMinutes(-3);

        var r = await PhanTam(c, shop, daDoc, Sp(1, name: "cap-nhat"), Sp(7, "draft"));

        Assert.Equal((0, 2), (r.Skipped, r.Upserted));
        var all = await DocHet(c, shop);
        Assert.Equal("cap-nhat", all.Single(p => p.ItemId == 1).Name);
        Assert.Equal("draft", all.Single(p => p.ItemId == 7).Status);
    }
}
