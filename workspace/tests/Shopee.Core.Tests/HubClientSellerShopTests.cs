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

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content is null ? null : await req.Content.ReadAsStringAsync(ct);
            Calls.Add((req.RequestUri!.PathAndQuery, body));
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
}
