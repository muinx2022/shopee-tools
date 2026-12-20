using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using Shopee.Core.Coordination;

namespace Shopee.Core.Tests;

/// <summary>GĐ10: <see cref="HubClient"/> phần "SP trên Shopee" với Hub giả — <c>by-sku</c> chia lô / khử trùng / lô lỗi thì ném (không trả
/// kết quả thiếu: chống trùng thiếu là xuất trùng âm thầm), <c>products</c> lặp trang theo con trỏ.</summary>
public sealed class HubClientSellerShopTests
{
    private sealed class FakeHub(Func<HttpRequestMessage, string?, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Url, string? Body)> Calls { get; } = [];
        public List<HttpMethod> Methods { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content is null ? null : await req.Content.ReadAsStringAsync(ct);
            Calls.Add((req.RequestUri!.PathAndQuery, body));
            Methods.Add(req.Method);
            return respond(req, body, Calls.Count);
        }
    }

    private static HttpResponseMessage Json(object o) => new(HttpStatusCode.OK) { Content = JsonContent.Create(o) };

    private static HubClient Client(FakeHub h) =>
        new(new HubClientConfig { Enabled = true, BaseUrl = "http://hub.test", ApiToken = "t" }, "may-1", h);

    private static SellerShopProduct P(long id, string sku) => new(id, "x", sku, "live", null, null, null, null, null, DateTimeOffset.UnixEpoch, null);

    [Fact]
    public async Task BySku_ChiaLo_KhuTrung_GopKetQua()
    {
        var hub = new FakeHub((_, body, n) =>
        {
            var skus = System.Text.Json.JsonDocument.Parse(body!).RootElement.GetProperty("skus").EnumerateArray().Select(e => e.GetString()!).ToList();
            return Json(new SellerShopBySkuResponse(true, DateTimeOffset.UnixEpoch, skus.Where(s => s is "B1" or "B2500").Select((s, i) => P(n * 10 + i, s)).ToList()));
        });
        using var c = Client(hub);
        var skus = Enumerable.Range(0, SellerShopLimits.MaxSkusPerCall + 600).Select(i => "B" + i).Append(" B1 ").Append("").ToList();

        var r = await c.GetSellerShopBySkuAsync(214522044, skus);

        Assert.Equal(2, hub.Calls.Count);
        Assert.All(hub.Calls, x => Assert.Equal("/api/seller-shops/214522044/by-sku", x.Url));
        Assert.True(r.Synced);
        Assert.Equal(["B1", "B2500"], r.Items.Select(p => p.ParentSku));
    }

    [Fact]
    public async Task BySku_LoSauLoi_NemCaLoiGoi()
    {
        var hub = new FakeHub((_, _, n) => n == 1
            ? Json(new SellerShopBySkuResponse(true, null, []))
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{\"error\":\"pg-unavailable\"}", Encoding.UTF8) });
        using var c = Client(hub);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            c.GetSellerShopBySkuAsync(1, Enumerable.Range(0, SellerShopLimits.MaxSkusPerCall + 1).Select(i => "B" + i)));
    }

    [Fact]
    public async Task BySku_KhongCoSku_VanHoiMotLanDeBietDaDongBoChua()
    {
        var hub = new FakeHub((_, _, _) => Json(new SellerShopBySkuResponse(false, null, [])));
        using var c = Client(hub);
        var r = await c.GetSellerShopBySkuAsync(1, []);
        Assert.False(r.Synced);
        Assert.Single(hub.Calls);
    }

    [Fact]
    public async Task Products_LapTrangTheoConTro_KemSpDaMat()
    {
        var hub = new FakeHub((req, _, n) => Json(n == 1
            ? new SellerShopProductsPage([P(1, "a"), P(2, "b")], 2)
            : new SellerShopProductsPage([P(3, "c")], null)));
        using var c = Client(hub);

        var all = await c.GetSellerShopProductsAsync(9, includeGone: true);

        Assert.Equal([1L, 2, 3], all.Select(p => p.ItemId));
        Assert.Equal(["/api/seller-shops/9/products?includeGone=true&afterItemId=0", "/api/seller-shops/9/products?includeGone=true&afterItemId=2"],
            hub.Calls.Select(x => x.Url));
    }

    // ─────────────── GĐ15: ghép shop check đơn + sales ───────────────

    private static HttpResponseMessage Err(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task OrdersShops_GetDungDuongDan_DocDanhSach()
    {
        var hub = new FakeHub((req, _, _) => Json(new SellerShopOrdersShopListResponse([new(1, "A", "a1"), new(2, "B", null)])));
        using var c = Client(hub);

        var list = await c.GetSellerShopOrdersShopsAsync();

        Assert.Equal(("/api/seller-shops/orders-shops", HttpMethod.Get), (hub.Calls.Single().Url, hub.Methods.Single()));
        Assert.Equal([(1L, "A", (string?)"a1"), (2L, "B", null)], list.Select(s => (s.Id, s.Name, s.Username)));
    }

    [Fact]
    public async Task OrdersShops_HubLoi_Nem() =>
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Client(new FakeHub((_, _, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))).GetSellerShopOrdersShopsAsync());

    [Fact]
    public async Task SetOrdersShop_PutDungDuongDanVaBody_GhepVaBoGhep()
    {
        var hub = new FakeHub((_, body, _) =>
            Json(new SellerShopOrdersShopResponse(7, System.Text.Json.JsonDocument.Parse(body!).RootElement.GetProperty("ordersShopId") is { ValueKind: System.Text.Json.JsonValueKind.Number } n ? n.GetInt64() : null)));
        using var c = Client(hub);

        var ghep = await c.SetSellerShopOrdersShopAsync(7, 5);
        var bo = await c.SetSellerShopOrdersShopAsync(7, null);

        Assert.Equal([HttpMethod.Put, HttpMethod.Put], hub.Methods);
        Assert.Equal(["/api/seller-shops/7/orders-shop", "/api/seller-shops/7/orders-shop"], hub.Calls.Select(x => x.Url));
        Assert.Equal(["{\"ordersShopId\":5}", "{\"ordersShopId\":null}"], hub.Calls.Select(x => x.Body));
        Assert.Equal((7L, 5L), (ghep.ShopId, ghep.OrdersShopId!.Value));
        Assert.Null(bo.OrdersShopId);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":\"orders-shop-not-found\"}", "orders-shop-not-found")]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":\"shop-not-found\"}", "shop-not-found")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{\"error\":\"pg-unavailable\"}", "pg-unavailable")]
    public async Task SetOrdersShop_HubTuChoi_NemKemMaLoiVaStatus(HttpStatusCode code, string body, string maLoi)
    {
        using var c = Client(new FakeHub((_, _, _) => Err(code, body)));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => c.SetSellerShopOrdersShopAsync(7, 5));

        Assert.Contains(maLoi, ex.Message);
        Assert.Equal(code, ex.StatusCode);
    }

    [Fact]
    public async Task SetOrdersShop_BodyLoiKhongPhaiJson_VanNemCoStatus()
    {
        using var c = Client(new FakeHub((_, _, _) => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>cf</html>") }));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => c.SetSellerShopOrdersShopAsync(7, 5));
        Assert.Equal(HttpStatusCode.BadGateway, ex.StatusCode);
    }

    [Fact]
    public async Task SetOrdersShop_ShopIdSai_NemTruocKhiGoi()
    {
        var hub = new FakeHub((_, _, _) => Json(new SellerShopOrdersShopResponse(1, null)));
        using var c = Client(hub);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => c.SetSellerShopOrdersShopAsync(0, 5));
        Assert.Empty(hub.Calls);
    }

    [Fact]
    public async Task Sales_200_DocDayDuCacTruong_KemDays()
    {
        var gio = new DateTimeOffset(2026, 11, 20, 3, 0, 0, TimeSpan.Zero);
        var hub = new FakeHub((_, _, _) => Json(new SellerShopSalesResponse(3, gio.AddDays(-50), [new(10, gio, 2), new(11, null, 0, true)],
            gio, gio.AddHours(-2), new SellerShopOrderGap(gio.AddDays(-9), gio), new SellerShopOrderMatch(30, 28, 10), 60)));
        using var c = Client(hub);

        var r = (await c.GetSellerShopSalesAsync(7, 60))!;

        Assert.Equal("/api/seller-shops/7/sales?days=60", hub.Calls.Single().Url);
        Assert.Equal(3, r.OrdersShopId);
        Assert.Equal([(10L, 2, false), (11L, 0, true)], r.Items.Select(i => (i.ItemId, i.OrderCount, i.NoSku)));
        Assert.Equal((gio, gio.AddHours(-2), 60), (r.OrdersTo!.Value, r.LastPushAt!.Value, r.WindowDays!.Value));
        Assert.Equal(new SellerShopOrderGap(gio.AddDays(-9), gio), r.LongestGap);
        Assert.Equal(new SellerShopOrderMatch(30, 28, 10), r.Match);
    }

    [Fact]
    public async Task Sales_KhongTruyenDays_KhongCoQuery()
    {
        var hub = new FakeHub((_, _, _) => Json(new SellerShopSalesResponse(3, null, [])));
        using var c = Client(hub);
        await c.GetSellerShopSalesAsync(7);
        Assert.Equal("/api/seller-shops/7/sales", hub.Calls.Single().Url);
    }

    [Fact]
    public async Task Sales_409ChuaGhep_TraNull()
    {
        using var c = Client(new FakeHub((_, _, _) => Err(HttpStatusCode.Conflict, "{\"error\":\"orders-shop-not-linked\"}")));
        Assert.Null(await c.GetSellerShopSalesAsync(7, 30));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "{\"error\":\"khac\"}")]            // 409 mã khác: không được nuốt thành "chưa ghép"
    [InlineData(HttpStatusCode.Conflict, "<html>proxy</html>")]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":\"shop-not-found\"}")]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":\"days\"}")]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{\"error\":\"pg-unavailable\"}")]
    public async Task Sales_LoiKhac_Nem(HttpStatusCode code, string body)
    {
        using var c = Client(new FakeHub((_, _, _) => Err(code, body)));
        await Assert.ThrowsAsync<HttpRequestException>(() => c.GetSellerShopSalesAsync(7, 30));
    }

    // ─────────────── GĐ15 đợt 2: yêu cầu xoá ───────────────

    private static readonly DateTimeOffset T0 = new(2026, 11, 27, 3, 0, 0, TimeSpan.Zero);

    private static SellerShopDeleteRequestInfo YeuCau(string status = "pending", long id = 9) =>
        new(id, 7, status, T0, 30, 2, 1, null, null, null, null, null);

    [Fact]
    public async Task TaoYeuCauXoa_PostDungDuongDanVaBody_DocThongTinYeuCau()
    {
        var hub = new FakeHub((_, _, _) => Json(YeuCau()));
        using var c = Client(hub);

        var r = await c.CreateSellerShopDeleteRequestAsync(7, [11, 22, 33], 60);

        Assert.Equal(HttpMethod.Post, hub.Methods.Single());
        Assert.Equal("/api/seller-shops/7/delete-requests", hub.Calls.Single().Url);
        Assert.Equal("{\"itemIds\":[11,22,33],\"days\":60,\"mode\":null,\"confirmedCount\":null,\"mergeWithPending\":false,\"autoDelete\":null}", hub.Calls.Single().Body);         // mode null = unsold (Hub coi thiếu / null như nhau)
        Assert.Equal((9L, "pending", 2, 1), (r.RequestId, r.Status, r.RequestedCount, r.ExcludedCount));
    }

    [Fact]
    public async Task TaoYeuCauXoa_CoConfirmedCount_GuiLenHub_VaDocLaiTuPhanHoi()
    {
        var hub = new FakeHub((_, _, _) => Json(YeuCau() with { ConfirmedCount = 2, ClaimedBy = "orders:M1" }));
        using var c = Client(hub);

        var r = await c.CreateSellerShopDeleteRequestAsync(7, [1, 2], 30, confirmedCount: 2);

        Assert.Equal("{\"itemIds\":[1,2],\"days\":30,\"mode\":null,\"confirmedCount\":2,\"mergeWithPending\":false,\"autoDelete\":null}", hub.Calls.Single().Body);
        Assert.Equal((2, "orders:M1"), (r.ConfirmedCount, r.ClaimedBy));
    }

    [Fact]
    public async Task TaoYeuCauXoa_Gop_GuiMergeWithPendingVaTong()
    {
        var hub = new FakeHub((_, _, _) => Json(YeuCau() with { RequestedCount = 90, DoneCount = 0, RemainingCount = 90, ProgressAt = T0 }));
        using var c = Client(hub);

        var r = await c.CreateSellerShopDeleteRequestAsync(7, [1, 2], 30, confirmedCount: 90, mergeWithPending: true);

        Assert.Equal("{\"itemIds\":[1,2],\"days\":30,\"mode\":null,\"confirmedCount\":90,\"mergeWithPending\":true,\"autoDelete\":null}", hub.Calls.Single().Body);
        Assert.Equal((0, 90, T0), (r.DoneCount, r.RemainingCount, r.ProgressAt));
    }

    [Fact]
    public async Task TaoYeuCauXoa_ThuCong_GuiModeManualDays0_DocModeTraVe()
    {
        var hub = new FakeHub((_, _, _) => Json(YeuCau() with { Mode = SellerShopDeleteModes.Manual, Days = 0 }));
        using var c = Client(hub);

        var r = await c.CreateSellerShopDeleteRequestAsync(7, [1, 2], 0, SellerShopDeleteModes.Manual);

        Assert.Equal("{\"itemIds\":[1,2],\"days\":0,\"mode\":\"manual\",\"confirmedCount\":null,\"mergeWithPending\":false,\"autoDelete\":null}", hub.Calls.Single().Body);
        Assert.Equal((SellerShopDeleteModes.Manual, 0), (r.Mode, r.Days));
    }

    [Fact]
    public async Task TaoYeuCauXoa_TuDong_GuiAutoDeleteTrue()
    {
        var hub = new FakeHub((_, _, _) => Json(YeuCau() with { ConfirmedCount = 2 }));
        using var c = Client(hub);

        await c.CreateSellerShopDeleteRequestAsync(7, [1, 2], 30, confirmedCount: 2, autoDelete: true);

        Assert.Equal("{\"itemIds\":[1,2],\"days\":30,\"mode\":null,\"confirmedCount\":2,\"mergeWithPending\":false,\"autoDelete\":true}", hub.Calls.Single().Body);
    }

    [Fact]
    public async Task YeuCauXoa_ThieuTruongMode_DocLaUnsold()
    {
        var hub = new FakeHub((_, _, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"requestId\":9,\"shopId\":7,\"status\":\"pending\",\"createdAt\":\"2026-11-27T03:00:00+00:00\",\"days\":30,\"requestedCount\":2,\"excludedCount\":0}", Encoding.UTF8, "application/json") });
        using var c = Client(hub);

        var r = (await c.GetSellerShopDeleteCurrentAsync(7))!;

        Assert.Equal(SellerShopDeleteModes.Unsold, r.Mode);                         // Hub cũ chưa có trường mode: mặc định unsold
    }

    [Fact]
    public async Task TaoYeuCauXoa_409SalesDataWarning_MessageCoMaVaChuTungCanhBao()
    {
        using var c = Client(new FakeHub((_, _, _) => Err(HttpStatusCode.Conflict,
            "{\"error\":\"sales-data-warning\",\"warnings\":[{\"kind\":\"stale-push\",\"text\":\"Chưa đẩy đơn từ 10/11.\"},{\"kind\":\"low-match\",\"text\":\"Chỉ 3 đơn.\"}]}")));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => c.CreateSellerShopDeleteRequestAsync(7, [1], 30));

        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Contains("sales-data-warning", ex.Message);
        Assert.Contains("Chưa đẩy đơn từ 10/11.", ex.Message);
        Assert.Contains("Chỉ 3 đơn.", ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "{\"error\":\"no-eligible-items\"}", "no-eligible-items")]
    [InlineData(HttpStatusCode.Conflict, "{\"error\":\"orders-shop-not-linked\"}", "orders-shop-not-linked")]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":\"items-not-in-shop\"}", "items-not-in-shop")]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":\"shop-not-found\"}", "shop-not-found")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{\"error\":\"pg-unavailable\"}", "pg-unavailable")]
    public async Task TaoYeuCauXoa_HubTuChoi_NemKemMaLoiVaStatus(HttpStatusCode code, string body, string maLoi)
    {
        using var c = Client(new FakeHub((_, _, _) => Err(code, body)));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => c.CreateSellerShopDeleteRequestAsync(7, [1], 30));

        Assert.Contains(maLoi, ex.Message);
        Assert.Equal(code, ex.StatusCode);
    }

    [Fact]
    public async Task TaoYeuCauXoa_ShopIdSai_NemTruocKhiGoi()
    {
        var hub = new FakeHub((_, _, _) => Json(YeuCau()));
        using var c = Client(hub);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => c.CreateSellerShopDeleteRequestAsync(0, [1], 30));
        Assert.Empty(hub.Calls);
    }

    [Fact]
    public async Task YeuCauXoaHienTai_200_DocDayDuCacTruong()
    {
        var xong = new SellerShopDeleteRequestInfo(9, 7, "done", T0, 30, 5, 0, T0.AddMinutes(8), 4, 1, true, "dừng giữa chừng");
        var hub = new FakeHub((_, _, _) => Json(xong));
        using var c = Client(hub);

        var r = await c.GetSellerShopDeleteCurrentAsync(7);

        Assert.Equal(HttpMethod.Get, hub.Methods.Single());
        Assert.Equal("/api/seller-shops/7/delete-requests/current", hub.Calls.Single().Url);
        Assert.Equal(xong, r);
    }

    [Fact]
    public async Task YeuCauXoaHienTai_404NoDeleteRequest_TraNull()
    {
        using var c = Client(new FakeHub((_, _, _) => Err(HttpStatusCode.NotFound, "{\"error\":\"no-delete-request\"}")));
        Assert.Null(await c.GetSellerShopDeleteCurrentAsync(7));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":\"shop-not-found\"}")]       // 404 mã khác: không được nuốt thành "chưa có yêu cầu"
    [InlineData(HttpStatusCode.NotFound, "<html>proxy</html>")]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":\"shop-id\"}")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{\"error\":\"pg-unavailable\"}")]
    public async Task YeuCauXoaHienTai_LoiKhac_Nem(HttpStatusCode code, string body)
    {
        using var c = Client(new FakeHub((_, _, _) => Err(code, body)));
        await Assert.ThrowsAsync<HttpRequestException>(() => c.GetSellerShopDeleteCurrentAsync(7));
    }

    [Fact]
    public async Task HuyYeuCauXoa_DeleteDungDuongDan_TraYeuCauDaHuy()
    {
        var hub = new FakeHub((_, _, _) => Json(YeuCau("cancelled")));
        using var c = Client(hub);

        var r = await c.CancelSellerShopDeleteRequestAsync(7, 9);

        Assert.Equal(HttpMethod.Delete, hub.Methods.Single());
        Assert.Equal("/api/seller-shops/7/delete-requests/9", hub.Calls.Single().Url);
        Assert.Equal("cancelled", r.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "{\"error\":\"delete-request-not-pending\"}", "delete-request-not-pending")]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":\"delete-request-not-found\"}", "delete-request-not-found")]
    public async Task HuyYeuCauXoa_HubTuChoi_NemKemMaLoiVaStatus(HttpStatusCode code, string body, string maLoi)
    {
        using var c = Client(new FakeHub((_, _, _) => Err(code, body)));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => c.CancelSellerShopDeleteRequestAsync(7, 9));

        Assert.Contains(maLoi, ex.Message);
        Assert.Equal(code, ex.StatusCode);
    }

    [Fact]
    public async Task HuyYeuCauXoa_IdSai_NemTruocKhiGoi()
    {
        var hub = new FakeHub((_, _, _) => Json(YeuCau("cancelled")));
        using var c = Client(hub);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => c.CancelSellerShopDeleteRequestAsync(7, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => c.CancelSellerShopDeleteRequestAsync(0, 9));
        Assert.Empty(hub.Calls);
    }
}
