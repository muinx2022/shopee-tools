using System.Net;
using System.Text;
using Shopee.Core.Coordination;

namespace Shopee.Core.Tests;

/// <summary>
/// Phần <c>HubClient</c> mà "Đồng bộ SP sau check đơn" dùng (đẩy phần ảnh chụp, đọc seller shop, đọc shop check đơn, ghép shop) — chạy trên một
/// <see cref="HttpListener"/> loopback cổng TRỐNG giả làm Hub: KHÔNG gọi Hub thật, token giả. Khoá URL/phương thức/body/đọc phản hồi/lỗi.
/// </summary>
public class HubClientSellerShopTests
{
    private sealed record Yeu(string Method, string Path, string Body, string? Token, string Query = "");

    /// <summary>Hub giả: ghi mọi yêu cầu, trả lời theo <paramref name="traLoi"/> (status, body JSON).</summary>
    private sealed class HubGia : IAsyncDisposable
    {
        private readonly HttpListener _l = new();
        private readonly CancellationTokenSource _dung = new();
        private readonly Task _vong;
        public string Url { get; }
        public List<Yeu> Goi { get; } = [];
        public Func<Yeu, (int Status, string Body)> TraLoi { get; set; } = _ => (200, "{}");

        public HubGia()
        {
            var port = CongTrong();
            Url = $"http://localhost:{port}";
            _l.Prefixes.Add(Url + "/");
            _l.Start();
            _vong = Task.Run(VongAsync);
        }

        private static int CongTrong()
        {
            var t = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            t.Start();
            var p = ((IPEndPoint)t.LocalEndpoint).Port;
            t.Stop();
            return p;
        }

        private async Task VongAsync()
        {
            while (!_dung.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _l.GetContextAsync(); } catch { return; }
                using var rd = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var yeu = new Yeu(ctx.Request.HttpMethod, ctx.Request.Url!.AbsolutePath, await rd.ReadToEndAsync(), ctx.Request.Headers["X-Api-Token"], ctx.Request.Url.Query);
                lock (Goi) { Goi.Add(yeu); }
                var (status, body) = TraLoi(yeu);
                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        }

        public ValueTask DisposeAsync()
        {
            _dung.Cancel();
            try { _l.Close(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    private static HubClient Client(HubGia hub) => new(new HubClientConfig { Enabled = true, BaseUrl = hub.Url, ApiToken = "token-gia-cho-test" }, "may-test");

    [Fact]
    public async Task SyncSellerShop_PostDungDuongDan_BodyDungKhuon_DocPhanHoi()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"abc","part":2,"upserted":1,"finalized":true,"gone":4,"counts":{"live":9}}""");
        using var client = Client(hub);
        using var bien = System.Text.Json.JsonDocument.Parse("""[{"id":1,"name":"Màu","values":[]}]""");
        var req = new SellerShopSyncRequest("abc", 2, true, "Shop A", 42, ["live", "draft"],
            [new SellerShopProductItem(1001, "SP 1", "SKU1", "live", 1000, 2000, 5, null, bien.RootElement.Clone(), new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), null)]);

        var res = await client.SyncSellerShopAsync(777, req);

        Assert.True(res.Finalized);
        Assert.Equal(4, res.Gone);
        var y = Assert.Single(hub.Goi);
        Assert.Equal("POST", y.Method);
        Assert.Equal("/api/seller-shops/777/sync", y.Path);
        Assert.Equal("token-gia-cho-test", y.Token);
        using var doc = System.Text.Json.JsonDocument.Parse(y.Body);
        var g = doc.RootElement;
        Assert.Equal("abc", g.GetProperty("syncId").GetString());
        Assert.Equal(2, g.GetProperty("part").GetInt32());
        Assert.True(g.GetProperty("final").GetBoolean());
        Assert.Equal("Shop A", g.GetProperty("shopName").GetString());
        Assert.Equal(42, g.GetProperty("shopUserId").GetInt64());
        Assert.Equal(new[] { "live", "draft" }, g.GetProperty("completeStatuses").EnumerateArray().Select(x => x.GetString()).ToArray());
        var it = g.GetProperty("items")[0];
        Assert.Equal(1001, it.GetProperty("itemId").GetInt64());
        Assert.Equal("SKU1", it.GetProperty("parentSku").GetString());
        Assert.Equal("live", it.GetProperty("status").GetString());
        Assert.Equal(2000, it.GetProperty("priceMax").GetInt64());
        Assert.Equal("Màu", it.GetProperty("variations")[0].GetProperty("name").GetString());
    }

    /// <summary>H5: encoder mặc định thoát MỌI ký tự ngoài ASCII (à…) — biến thể tiếng Việt phình ~6 lần trên dây và có thể vượt trần 64KB của Hub dù extension gửi dưới trần.</summary>
    [Fact]
    public async Task SyncSellerShop_KhongThoatChuCoDau_KichThuocBienTheTrenDayBangKichThuocGoc()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"abc","part":0,"upserted":1,"finalized":true,"gone":0,"counts":null}""");
        using var client = Client(hub);
        var goc = "[{\"id\":0,\"name\":\"Màu\",\"values\":[" + string.Join(",", Enumerable.Range(0, 400).Select(_ => "{\"id\":0,\"name\":\"Màu đỏ đậm rượu vang ấm áp ạ ế ộ ữ ợ ỹ ằ\",\"imageId\":null}")) + "]}]";
        using var bien = System.Text.Json.JsonDocument.Parse(goc);
        var req = new SellerShopSyncRequest("abc", 0, true, null, null, ["live", "draft"],
            [new SellerShopProductItem(1, "Áo đỏ ạ", null, "live", null, null, null, null, bien.RootElement.Clone())]);

        await client.SyncSellerShopAsync(777, req);

        var body = hub.Goi.Single().Body;
        Assert.DoesNotContain(@"\u00", body);
        Assert.Contains("Áo đỏ ạ", body);
        using var d = System.Text.Json.JsonDocument.Parse(body);
        var tren = d.RootElement.GetProperty("items")[0].GetProperty("variations").GetRawText().Length;
        Assert.True(tren <= goc.Length + 4, $"biến thể trên dây {tren} ký tự, gốc {goc.Length}");   // bản mặc định: ~6 lần, vượt trần 65536 của Hub
        Assert.True(goc.Length < 65536);
    }

    [Fact]
    public async Task SyncSellerShop_Hub409_NemHttpRequestExceptionKemStatusCode()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (409, """{"error":"sync-incomplete"}""");
        using var client = Client(hub);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SyncSellerShopAsync(777, new SellerShopSyncRequest("abc", 1, true, null, null, ["live", "draft"], [])));

        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
    }

    [Fact]
    public async Task GetSellerShops_DocDuLastSyncAtOrdersShopIdVaCounts()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"shops":[{"shopId":777,"name":"A","shopUserId":1,"lastSyncAt":"2026-11-20T00:00:00+00:00","lastCompleteStatuses":["live","draft"],"counts":{"live":3,"draft":2},"goneCount":1,"duplicateSkuCount":0,"ordersShopId":5},{"shopId":888,"name":null,"shopUserId":null,"lastSyncAt":null,"lastCompleteStatuses":null,"counts":{},"goneCount":0}]}""");
        using var client = Client(hub);

        var ds = await client.GetSellerShopsAsync();

        Assert.Equal("GET", hub.Goi.Single().Method);
        Assert.Equal("/api/seller-shops", hub.Goi.Single().Path);
        Assert.Equal(2, ds.Count);
        Assert.Equal(777, ds[0].ShopId);
        Assert.Equal(5, ds[0].OrdersShopId);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), ds[0].LastSyncAt);
        Assert.Equal(5, ds[0].Counts.Values.Sum());
        Assert.Null(ds[1].LastSyncAt);
        Assert.Null(ds[1].OrdersShopId);
    }

    private static string Sp(long id, bool gone = false)
        => "{\"itemId\":" + id + ",\"name\":\"Áo " + id + "\",\"parentSku\":\"S" + id + "\",\"status\":\"live\",\"priceMin\":1,\"priceMax\":2,\"stock\":3,\"coverImage\":null,\"variations\":[{\"id\":1}],"
           + "\"syncedAt\":\"2026-11-20T00:00:00+00:00\",\"goneAt\":" + (gone ? "\"2026-11-21T00:00:00+00:00\"" : "null") + ",\"firstSeenAt\":\"2026-10-01T00:00:00+00:00\"}";

    [Fact]
    public async Task GetSellerShopProducts_LapCacTrangTheoAfterItemId_IncludeGone_KhongTienThiNem()
    {
        await using var hub = new HubGia();
        hub.TraLoi = y => y.Query.Contains("afterItemId=0")
            ? (200, "{\"items\":[" + Sp(1) + "," + Sp(2, gone: true) + "],\"nextAfterItemId\":2}")
            : (200, "{\"items\":[" + Sp(3) + "],\"nextAfterItemId\":null}");
        using var client = Client(hub);

        var ds = await client.GetSellerShopProductsAsync(777, includeGone: true);

        Assert.Equal(new long[] { 1, 2, 3 }, ds.Select(p => p.ItemId).ToArray());
        Assert.Null(ds[0].GoneAt);
        Assert.NotNull(ds[1].GoneAt);                                  // SP gone VẪN được trả (pha chốt cần biết để không gửi lại)
        Assert.Equal(2, hub.Goi.Count);
        Assert.All(hub.Goi, g => { Assert.Equal("GET", g.Method); Assert.Equal("/api/seller-shops/777/products", g.Path); Assert.Contains("includeGone=true", g.Query); Assert.Equal("token-gia-cho-test", g.Token); });
        Assert.Contains("afterItemId=2", hub.Goi[1].Query);

        // Không includeGone ⇒ includeGone=false (chỉ SP còn).
        hub.Goi.Clear();
        hub.TraLoi = _ => (200, "{\"items\":[],\"nextAfterItemId\":null}");
        Assert.Empty(await client.GetSellerShopProductsAsync(777));
        Assert.Contains("includeGone=false", hub.Goi.Single().Query);
    }

    [Fact]
    public async Task GetSellerShopProducts_DocTruongViPham_HubCuKhongCoThiNull()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, "{\"items\":[{\"itemId\":1,\"status\":\"violation\",\"syncedAt\":\"2026-12-11T00:00:00Z\",\"violationType\":\"banned\",\"violationKind\":\"Nội dung\",\"violationReason\":\"Hàng cấm\",\"violationDeadline\":\"2026-12-20T00:00:00Z\"}," +
            "{\"itemId\":2,\"status\":\"live\",\"syncedAt\":\"2026-12-11T00:00:00Z\"}],\"nextAfterItemId\":null}");
        using var client = Client(hub);

        var ds = await client.GetSellerShopProductsAsync(777);

        Assert.Equal(("violation", "banned", "Nội dung", "Hàng cấm"), (ds[0].Status, ds[0].ViolationType, ds[0].ViolationKind, ds[0].ViolationReason));
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), ds[0].ViolationDeadline);
        Assert.Equal((null, null, null), (ds[1].ViolationType, ds[1].ViolationReason, ds[1].ViolationDeadline));
        Assert.Equal("Tạm khoá", SellerShopViolationTypes.Ten(ds[0].ViolationType));
    }

    [Fact]
    public async Task GetSellerShopProducts_ConTroKhongTien_NemInvalidOperation_Hub502_NemHttpRequestException()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, "{\"items\":[" + Sp(5) + "],\"nextAfterItemId\":5}");   // con trỏ trả về = chính nó, không tiến (afterItemId=5 lần sau)
        using var client = Client(hub);
        // Lần đầu after=0 → next=5; lần hai after=5 → next=5 (không tiến) ⇒ ném, KHÔNG lặp vô hạn.
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetSellerShopProductsAsync(777));

        hub.TraLoi = _ => (502, "bad gateway");
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetSellerShopProductsAsync(777));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetSellerShopProductsAsync(0));
    }

    [Fact]
    public async Task GetSellerShopOrdersShops_DungDuongDan_DocIdTenUsername()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"shops":[{"id":5,"name":"Shop A","username":"sub.a"},{"id":6,"name":"Shop B","username":null}]}""");
        using var client = Client(hub);

        var ds = await client.GetSellerShopOrdersShopsAsync();

        Assert.Equal("/api/seller-shops/orders-shops", hub.Goi.Single().Path);
        Assert.Equal(new long[] { 5, 6 }, ds.Select(x => x.Id).ToArray());
        Assert.Equal("sub.a", ds[0].Username);
        Assert.Null(ds[1].Username);
    }

    [Fact]
    public async Task GetSellerShopOrdersShops_DocBaTruongSoSp_BodyCuThiNull()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"shops":[{"id":5,"name":"A","username":"a","productCount":2996,"productLimit":3000,"productCountAt":"2026-12-03T08:00:00+00:00"},{"id":6,"name":"B","username":"b"}]}""");
        using var client = Client(hub);

        var ds = await client.GetSellerShopOrdersShopsAsync();

        Assert.Equal((2996, 3000), (ds[0].ProductCount, ds[0].ProductLimit));
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero), ds[0].ProductCountAt);
        Assert.Null(ds[1].ProductCount);
        Assert.Null(ds[1].ProductCountAt);
    }

    [Fact]
    public async Task PushShopProductCount_PostDungDuongDanVaBody_DocKetQua_LoiThiNem()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"applied":true}""");
        using var client = Client(hub);
        var luc = new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);

        var res = await client.PushShopProductCountAsync(new OrdersShopProductCountRequest
        { ShopUsername = "sub.a", ShopName = "sub.a", ProductCount = 2996, ProductLimit = null, ReadAt = luc });

        Assert.True(res!.Applied);
        var y = Assert.Single(hub.Goi);
        Assert.Equal("POST", y.Method);
        Assert.Equal("/api/orders/shop-product-count", y.Path);
        using var doc = System.Text.Json.JsonDocument.Parse(y.Body);
        Assert.Equal("sub.a", doc.RootElement.GetProperty("shopUsername").GetString());
        Assert.Equal(2996, doc.RootElement.GetProperty("productCount").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, doc.RootElement.GetProperty("productLimit").ValueKind);

        hub.TraLoi = _ => (404, "");                                   // Hub cũ chưa có route
        await Assert.ThrowsAsync<HttpRequestException>(() => client.PushShopProductCountAsync(new OrdersShopProductCountRequest { ShopUsername = "x", ProductCount = 1, ReadAt = luc }));
    }

    [Fact]
    public async Task SetSellerShopOrdersShop_PutDungDuongDanVaBody_DocPhanHoi()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"shopId":777,"ordersShopId":5}""");
        using var client = Client(hub);

        var res = await client.SetSellerShopOrdersShopAsync(777, 5);

        Assert.Equal(5, res.OrdersShopId);
        var y = Assert.Single(hub.Goi);
        Assert.Equal("PUT", y.Method);
        Assert.Equal("/api/seller-shops/777/orders-shop", y.Path);
        using var doc = System.Text.Json.JsonDocument.Parse(y.Body);
        Assert.Equal(5, doc.RootElement.GetProperty("ordersShopId").GetInt64());
    }

    [Fact]
    public async Task SetSellerShopOrdersShop_HubTuChoi_NemKemMaLoiHub()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (400, """{"error":"orders-shop-not-found"}""");
        using var client = Client(hub);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.SetSellerShopOrdersShopAsync(777, 99));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Contains("orders-shop-not-found", ex.Message);
    }

    // ───────── vòng sửa 1 phần B + vòng sửa 2 (đọc dần): tuổi đọc (observedAgeMs) + lệnh chốt riêng ─────────

    [Fact]
    public async Task SyncSellerShop_TuoiDocDiTrenDay_PhanHoiCoSkipped_KhongCoGioTuyetDoi()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"abc","part":0,"upserted":2,"finalized":false,"gone":0,"counts":null,"skipped":3}""");
        using var client = Client(hub);

        var res = await client.SyncSellerShopAsync(777, new SellerShopSyncRequest("abc", 0, false, null, null, null, [], 123_456L));

        Assert.Equal(3, res.Skipped);
        using var d = System.Text.Json.JsonDocument.Parse(hub.Goi.Single().Body);
        Assert.Equal(123_456L, d.RootElement.GetProperty("observedAgeMs").GetInt64());
        Assert.False(d.RootElement.TryGetProperty("observedAt", out _), "C2: không gửi giờ tuyệt đối của máy app");
    }

    [Fact]
    public async Task SyncSellerShop_KhongCoTuoiDoc_KhongGhiKhoa()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"abc","part":0,"upserted":2,"finalized":false,"gone":0,"counts":null,"skipped":0}""");
        using var client = Client(hub);
        await client.SyncSellerShopAsync(777, new SellerShopSyncRequest("abc", 0, false, null, null, null, []));
        using var d = System.Text.Json.JsonDocument.Parse(hub.Goi.Single().Body);
        Assert.False(d.RootElement.TryGetProperty("observedAgeMs", out _));      // body y hệt bản cũ / hub-client.js
    }

    /// <summary>C7: Hub CŨ không trả <c>skipped</c> ⇒ <c>null</c> (KHÔNG phải 0) — app dựa vào đó để biết Hub chưa có luật chống sống lại SP vừa xoá.</summary>
    [Fact]
    public async Task SyncSellerShop_PhanHoiCuKhongCoSkipped_LaNull_KhongPhaiKhong()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"abc","part":0,"upserted":2,"finalized":false,"gone":0,"counts":null}""");
        using var client = Client(hub);
        var res = await client.SyncSellerShopAsync(777, new SellerShopSyncRequest("abc", 0, false, null, null, null, []));
        Assert.Null(res.Skipped);

        hub.TraLoi = _ => (200, """{"syncId":"abc","part":0,"upserted":2,"finalized":false,"gone":0,"counts":null,"skipped":0}""");
        Assert.Equal(0, (await client.SyncSellerShopAsync(777, new SellerShopSyncRequest("abc", 0, false, null, null, null, []))).Skipped);   // Hub mới trả 0 ⇒ 0
    }

    private static SellerShopDocDanChotRequest YcChot() => new("dd1", 123_456L, [7, 8], ["live", "draft"]);

    [Fact]
    public async Task ChotDocDan_PostDungDuongDanVaBody_ThanhCong()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"dd1","finalized":true,"gone":2,"counts":{"live":9}}""");
        using var client = Client(hub);

        var kq = await client.ChotDocDanSellerShopAsync(777, YcChot());

        Assert.Equal(SellerShopDocDanChotKetCuc.ThanhCong, kq.KetCuc);
        Assert.Equal(2, kq.PhanHoi!.Gone);
        var y = Assert.Single(hub.Goi);
        Assert.Equal("POST", y.Method);
        Assert.Equal("/api/seller-shops/777/doc-dan-chot", y.Path);
        Assert.Equal("token-gia-cho-test", y.Token);
        using var d = System.Text.Json.JsonDocument.Parse(y.Body);
        var g = d.RootElement;
        Assert.Equal("dd1", g.GetProperty("syncId").GetString());
        Assert.Equal(123_456L, g.GetProperty("asOfAgeMs").GetInt64());                                  // C2: TUỔI của mốc bắt đầu lượt, không phải giờ tuyệt đối
        Assert.False(g.TryGetProperty("asOf", out _));
        Assert.Equal(new long[] { 7, 8 }, g.GetProperty("goneIds").EnumerateArray().Select(x => x.GetInt64()).ToArray());
        Assert.Equal(new[] { "live", "draft" }, g.GetProperty("completeStatuses").EnumerateArray().Select(x => x.GetString()).ToArray());
    }

    [Fact]
    public async Task ChotDocDan_409HubNewer_KemMoc()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (409, """{"error":"hub-newer","lastSyncAt":"2026-12-02T05:00:00+00:00"}""");
        using var client = Client(hub);
        var kq = await client.ChotDocDanSellerShopAsync(777, YcChot());
        Assert.Equal(SellerShopDocDanChotKetCuc.HubMoiHon, kq.KetCuc);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 5, 0, 0, TimeSpan.Zero), kq.MocHub);
    }

    [Fact]
    public async Task ChotDocDan_404ShopUnknown_LaShopChuaCo_KhacVoi404RouteLa()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (404, """{"error":"shop-unknown"}""");
        using var client = Client(hub);
        Assert.Equal(SellerShopDocDanChotKetCuc.ShopChuaCo, (await client.ChotDocDanSellerShopAsync(777, YcChot())).KetCuc);
    }

    [Theory]
    [InlineData(404, "")]                                                  // Hub CHƯA deploy: route lạ, không kèm mã lỗi
    [InlineData(404, "<html>Not Found</html>")]
    [InlineData(405, "")]
    [InlineData(501, "")]
    [InlineData(200, "<html>fallback</html>")]                             // 200 mà body không phải JSON của lệnh
    [InlineData(200, "null")]
    public async Task ChotDocDan_HubChuaHoTro(int status, string body)
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (status, body);
        using var client = Client(hub);
        Assert.Equal(SellerShopDocDanChotKetCuc.HubChuaHoTro, (await client.ChotDocDanSellerShopAsync(777, YcChot())).KetCuc);
    }

    [Theory]
    [InlineData(400, """{"error":"as-of"}""")]
    [InlineData(401, "")]
    [InlineData(403, "")]
    [InlineData(429, "")]
    [InlineData(500, "")]
    [InlineData(503, """{"error":"pg-unavailable"}""")]
    [InlineData(404, """{"error":"pg-not-ready"}""")]                     // 404 CÓ mã lỗi lạ KHÔNG phải "Hub chưa hỗ trợ"
    public async Task ChotDocDan_LoiKhac_NemHttpRequestExceptionKemStatus(int status, string body)
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (status, body);
        using var client = Client(hub);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.ChotDocDanSellerShopAsync(777, YcChot()));
        Assert.Equal((HttpStatusCode)status, ex.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ShopIdKhongDuong_NemNgayTruocKhiGoiHub(long shopId)
    {
        await using var hub = new HubGia();
        using var client = Client(hub);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SetSellerShopOrdersShopAsync(shopId, 5));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            client.SyncSellerShopAsync(shopId, new SellerShopSyncRequest("a", 0, true, null, null, null, [])));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ChotDocDanSellerShopAsync(shopId, YcChot()));

        Assert.Empty(hub.Goi);
    }

    [Fact]
    public async Task CreateDeleteRequest_GuiAutoDeleteChiKhiYeuCau_ClientCuKhongCoTruong()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"requestId":5,"shopId":9,"status":"pending","createdAt":"2026-12-11T00:00:00+00:00","days":0,"totalCount":1,"doneCount":0,"autoDelete":true}""");
        using var client = Client(hub);

        var info = await client.CreateSellerShopDeleteRequestAsync(9, [1], 0, "manual", confirmedCount: 1, mergeWithPending: false, autoDelete: true);
        await client.CreateSellerShopDeleteRequestAsync(9, [1], 0, "manual", confirmedCount: 1);

        Assert.True(info.AutoDelete);
        using var d1 = System.Text.Json.JsonDocument.Parse(hub.Goi[0].Body);
        Assert.True(d1.RootElement.GetProperty("autoDelete").GetBoolean());
        using var d2 = System.Text.Json.JsonDocument.Parse(hub.Goi[1].Body);
        Assert.True(!d2.RootElement.TryGetProperty("autoDelete", out var v) || v.ValueKind == System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public void SellerShopViolation_Split_TachLyDoNganVaHuongDan_GhimDungHangSoCuaExtension()
    {
        // Cùng chuỗi với VIOLATION_DETAIL_SEP trong extensions/shopee-seller-sync/sync-core.js (test node ghim phía kia).
        Assert.Equal("\n", SellerShopViolation.DetailSeparator);
        Assert.Equal(("BPPB - Hàng giả/nhái", (string?)"Chi tiết một dòng"), SellerShopViolation.Split("BPPB - Hàng giả/nhái\nChi tiết một dòng"));
        Assert.Equal(("A; B", (string?)"x | y"), SellerShopViolation.Split(" A; B \r\n x | y "));
        Assert.Equal(("Chỉ lý do", (string?)null), SellerShopViolation.Split("Chỉ lý do"));
        Assert.Equal(("4935", (string?)null), SellerShopViolation.Split("4935"));
        Assert.Equal(("Lý do", (string?)null), SellerShopViolation.Split("Lý do\n   "));
        Assert.Equal(("", (string?)null), SellerShopViolation.Split(null));
        Assert.Equal(("", (string?)null), SellerShopViolation.Split("  "));
        Assert.Equal(("a", (string?)"b\nc"), SellerShopViolation.Split("a\nb\nc"));   // chỉ tách ở ngăn cách ĐẦU TIÊN
    }

    [Fact]
    public async Task PruneOrdersShops_XuLy200_404_405_501_VaLoi500()
    {
        await using var hub = new HubGia();
        using var client = Client(hub);
        var req = new SellerShopPruneRequest("sub@test", [new SellerShopPruneItem("s1")]);

        hub.TraLoi = _ => (200, """{"deletedOrdersShops":1}""");
        var ok = await client.PruneOrdersShopsAsync(req);
        Assert.NotNull(ok);
        Assert.Equal(1, ok!.DeletedOrdersShops);
        Assert.Equal("POST", hub.Goi[0].Method);
        Assert.Equal(HubRoutes.SellerShopOrdersShopsPrune, hub.Goi[0].Path);

        foreach (var status in new[] { 404, 405, 501 })
        {
            hub.TraLoi = _ => (status, "{}");
            Assert.Null(await client.PruneOrdersShopsAsync(req));
        }

        hub.TraLoi = _ => (500, "{}");
        await Assert.ThrowsAsync<HttpRequestException>(() => client.PruneOrdersShopsAsync(req));
    }

    [Fact]
    public async Task DeleteSellerShop_XuLy200_404_405_501_409_500_VaIdKhongHopLe()
    {
        await using var hub = new HubGia();
        using var client = Client(hub);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.DeleteSellerShopAsync(0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.DeleteSellerShopAsync(-5));

        hub.TraLoi = _ => (200, """{"shopId":77,"deleted":true}""");
        Assert.True(await client.DeleteSellerShopAsync(77));
        Assert.Equal("DELETE", hub.Goi[0].Method);
        Assert.Equal("/api/seller-shops/77", hub.Goi[0].Path);

        hub.TraLoi = _ => (200, """{"shopId":77,"deleted":false}""");
        Assert.True(await client.DeleteSellerShopAsync(77));

        // 200 nhưng body HTML / JSON lạ / lệch shopId ⇒ false (giữ queue retry).
        hub.TraLoi = _ => (200, "<html>proxy login</html>");
        Assert.False(await client.DeleteSellerShopAsync(77));
        hub.TraLoi = _ => (200, """{"shopId":999,"deleted":true}""");
        Assert.False(await client.DeleteSellerShopAsync(77));
        hub.TraLoi = _ => (200, "{}");
        Assert.False(await client.DeleteSellerShopAsync(77));

        // 404 rỗng của Hub cũ chưa deploy route ⇒ false; chỉ 404 có error=shop-not-found mới coi là đã xoá.
        hub.TraLoi = _ => (404, "");
        Assert.False(await client.DeleteSellerShopAsync(77));
        hub.TraLoi = _ => (404, "{}");
        Assert.False(await client.DeleteSellerShopAsync(77));
        hub.TraLoi = _ => (404, """{"error":"shop-not-found"}""");
        Assert.True(await client.DeleteSellerShopAsync(77));

        foreach (var status in new[] { 405, 501, 409 })
        {
            hub.TraLoi = _ => (status, "{}");
            Assert.False(await client.DeleteSellerShopAsync(77));
        }

        hub.TraLoi = _ => (500, "{}");
        await Assert.ThrowsAsync<HttpRequestException>(() => client.DeleteSellerShopAsync(77));
    }
}
