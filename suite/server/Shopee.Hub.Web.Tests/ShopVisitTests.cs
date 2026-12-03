using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>Cờ "shop đang trong vòng check đơn": <c>shops.orders_visit_at</c> (migration idempotent trên DB cũ, báo cũ hơn không đè, giờ tương lai bị kẹp) và
/// <c>POST /api/orders/shop-visit</c> → <c>LastVisitAt</c> ở <c>orders-shops</c> (host thật, SQLite).</summary>
public sealed class ShopVisitTests : IClassFixture<KmRouteHttpTests.HubApp>, IDisposable
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly KmRouteHttpTests.HubApp _app;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hub-visit-" + Guid.NewGuid().ToString("N"));

    public ShopVisitTests(KmRouteHttpTests.HubApp app) => _app = app;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Migration_DbCu_ThemCot_ChayLaiKhongLoi_BaoCuHonKhongDe_TuongLaiBiKep()
    {
        Directory.CreateDirectory(_dir);
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dir, "hub.db") }.ToString()))
        {
            conn.Open();
            using var c = conn.CreateCommand();
            c.CommandText = @"CREATE TABLE shops(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL DEFAULT '', username TEXT, password TEXT, cookie TEXT,
  proxy_key TEXT, note TEXT, created_at TEXT, updated_at TEXT);
INSERT INTO shops(id,name,username) VALUES(1,'Shop cũ','cu');";
            c.ExecuteNonQuery();
        }

        for (var i = 0; i < 2; i++)                                                    // mở hai lần = migration chạy lại vô hại
        {
            using var db = new HubDatabase(_dir);
            Assert.Empty(db.ListShopVisits());                                         // dòng cũ: chưa ghé lần nào
        }

        using (var db = new HubDatabase(_dir))
        {
            var t = DateTimeOffset.UtcNow.AddHours(-3);
            Assert.True(db.SetShopVisit("CU", null, t));                               // khớp username không phân biệt hoa thường
            Assert.False(db.SetShopVisit("cu", null, t.AddHours(-1)));                 // báo cũ hơn: bỏ qua
            Assert.Equal(1, db.ListShopVisits().Count);
            Assert.True(Math.Abs((db.ListShopVisits()[1] - t).TotalSeconds) < 1);
            Assert.True(db.SetShopVisit("cu", null, DateTimeOffset.UtcNow.AddDays(30)));   // tương lai xa → kẹp về bây giờ
            Assert.True(db.ListShopVisits()[1] <= DateTimeOffset.UtcNow.AddMinutes(1));
        }
    }

    [Fact]
    public async Task Http_Ghe_RoiOrdersShopsTraLastVisitAt_ChuaGheThiNull_BaoCuHonKhongDe()
    {
        var c = _app.KhachCoToken();
        var user = "v-" + Guid.NewGuid().ToString("N");
        var luc = DateTimeOffset.UtcNow.AddHours(-1);
        _app.Services.GetRequiredService<HubDatabase>().GetOrCreateShopByUsername("chua-" + user, "Chưa ghé");

        var r1 = await c.PostAsJsonAsync(HubRoutes.OrdersShopVisit, new OrdersShopVisitRequest { ShopUsername = user, ShopName = "Shop ghé", VisitedAt = luc });
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        var cu = await c.PostAsJsonAsync(HubRoutes.OrdersShopVisit, new OrdersShopVisitRequest { ShopUsername = user, VisitedAt = luc.AddHours(-5) });
        Assert.Equal(HttpStatusCode.OK, cu.StatusCode);

        var list = (await c.GetFromJsonAsync<SellerShopOrdersShopListResponse>(HubRoutes.SellerShopOrdersShops, Web))!.Shops;
        var s = list.Single(x => x.Username == user);
        Assert.True(Math.Abs((s.LastVisitAt!.Value - luc).TotalSeconds) < 2);
        Assert.True(s.DangTrongVong(DateTimeOffset.UtcNow));
        var chua = list.Single(x => x.Username == "chua-" + user);
        Assert.Null(chua.LastVisitAt);
        Assert.False(chua.DangTrongVong(DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Http_ThieuToken_401_ThieuUsernameHoacBodyRong_400()
    {
        var anon = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync(HubRoutes.OrdersShopVisit,
            new OrdersShopVisitRequest { ShopUsername = "x", VisitedAt = DateTimeOffset.UtcNow })).StatusCode);

        var c = _app.KhachCoToken();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(HubRoutes.OrdersShopVisit,
            new OrdersShopVisitRequest { ShopUsername = " ", VisitedAt = DateTimeOffset.UtcNow })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(HubRoutes.OrdersShopVisit,
            new OrdersShopVisitRequest { ShopUsername = "x" })).StatusCode);                  // VisitedAt mặc định
    }
}
