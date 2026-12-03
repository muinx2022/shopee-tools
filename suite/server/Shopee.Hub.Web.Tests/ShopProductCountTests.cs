using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// <b>Số SP đang đăng / hạn mức của shop check đơn qua Hub</b> (<c>POST /api/orders/shop-product-count</c> → <c>shops.product_count / product_limit / product_count_at</c>
/// → <c>GET /api/seller-shops/orders-shops</c>). Khoá: migration thêm cột vào DB CŨ (idempotent), báo cũ hơn mốc lưu bị bỏ qua, null không đè số có sẵn,
/// khoá shop không phân biệt hoa/thường, route đi qua host thật (401 khi thiếu token, 400 khi thiếu username/ReadAt), và client CŨ (DTO 3 trường) đọc được body mới.
/// </summary>
public sealed class ShopProductCountTests : IClassFixture<KmRouteHttpTests.HubApp>, IDisposable
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private readonly KmRouteHttpTests.HubApp _app;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hub-pcount-" + Guid.NewGuid().ToString("N"));

    public ShopProductCountTests(KmRouteHttpTests.HubApp app) => _app = app;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // ───────────── tầng DB ─────────────

    [Fact]
    public void Migration_DbCu_ThemBaCotNullable_ChayLaiKhongLoi()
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

        using (var db = new HubDatabase(_dir))                 // hub khởi động trên DB cũ → thêm cột
        {
            Assert.Equal(new ShopProductCountRow(null, null, null), db.ListShopProductCounts()[1]);   // dòng cũ: chưa ai báo (KHÁC 0)
            Assert.True(db.SetShopProductCount("cu", null, 10, 20, T0));
        }
        using (var db = new HubDatabase(_dir))                 // khởi động lần 2: idempotent, số vẫn còn
        {
            var r = db.ListShopProductCounts()[1];
            Assert.Equal((10, 20), (r.ProductCount, r.ProductLimit));
            Assert.Equal(T0, r.ReadAt);
        }
    }

    [Fact]
    public void BaoCuHonMoc_BoQua_BaoMoiHonHoacBangThiGhi()
    {
        using var db = Dung();
        Assert.True(db.SetShopProductCount("shopa", "Shop A", 100, 3000, T0));
        Assert.False(db.SetShopProductCount("shopa", "Shop A", 50, 3000, T0.AddMinutes(-1)));    // máy chậm báo muộn: không đè
        Assert.Equal(100, Doc(db, "shopa").ProductCount);
        Assert.True(db.SetShopProductCount("shopa", "Shop A", 120, 3000, T0));                   // đúng mốc: ghi (≥)
        Assert.True(db.SetShopProductCount("shopa", "Shop A", 130, 3000, T0.AddHours(1)));
        var r = Doc(db, "shopa");
        Assert.Equal((130, 3000, T0.AddHours(1)), (r.ProductCount, r.ProductLimit, r.ReadAt!.Value));
    }

    [Fact]
    public void Null_KhongDeSoCoSan_CaHaiNull_KhongLamGi_SoAm_ThanhNull()
    {
        using var db = Dung();
        db.SetShopProductCount("shopa", null, 100, 3000, T0);

        Assert.True(db.SetShopProductCount("shopa", null, null, 3500, T0.AddMinutes(1)));        // đọc hỏng nửa: giữ số SP, đổi hạn mức
        var r = Doc(db, "shopa");
        Assert.Equal((100, 3500), (r.ProductCount, r.ProductLimit));
        Assert.False(db.SetShopProductCount("shopa", null, null, null, T0.AddMinutes(2)));       // hỏng hẳn: không ghi, mốc không dịch
        Assert.False(db.SetShopProductCount("shopa", null, -1, -1, T0.AddMinutes(2)));
        Assert.Equal(T0.AddMinutes(1), Doc(db, "shopa").ReadAt);
    }

    [Fact]
    public void KhoaShop_KhongPhanBietHoaThuong_ChuaCoThiTaoDong()
    {
        using var db = Dung();
        var id = db.GetOrCreateShopByUsername("ShopB", "Shop B");
        db.SetShopProductCount("  SHOPB ", null, 7, 9, T0);
        Assert.Equal(7, db.ListShopProductCounts()[id].ProductCount);
        Assert.Single(db.ListShops());

        db.SetShopProductCount("moi", "Mới", 1, 2, T0);                                           // chưa có shop: tự đăng ký như orders/push
        Assert.Equal(2, db.ListShops().Count);
    }

    // ───────────── tầng HTTP (host thật) ─────────────

    [Fact]
    public async Task Http_Post_RoiGetOrdersShops_TraBaTruongMoi()
    {
        var c = _app.KhachCoToken();
        var user = "pc-" + Guid.NewGuid().ToString("N");
        var res = await c.PostAsJsonAsync(HubRoutes.OrdersShopProductCount,
            new OrdersShopProductCountRequest { ShopUsername = user, ShopName = "Shop PC", ProductCount = 2996, ProductLimit = 3000, ReadAt = T0 });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True((await res.Content.ReadFromJsonAsync<OrdersShopProductCountResult>(Web))!.Applied);

        var cu = await c.PostAsJsonAsync(HubRoutes.OrdersShopProductCount,                       // báo cũ hơn → 200 nhưng Applied=false
            new OrdersShopProductCountRequest { ShopUsername = user, ProductCount = 1, ProductLimit = 1, ReadAt = T0.AddDays(-1) });
        Assert.Equal(HttpStatusCode.OK, cu.StatusCode);
        Assert.False((await cu.Content.ReadFromJsonAsync<OrdersShopProductCountResult>(Web))!.Applied);

        var list = (await c.GetFromJsonAsync<SellerShopOrdersShopListResponse>(HubRoutes.SellerShopOrdersShops, Web))!.Shops;
        var s = list.Single(x => x.Username == user);
        Assert.Equal((2996, 3000, T0), (s.ProductCount, s.ProductLimit, s.ProductCountAt));
    }

    [Fact]
    public async Task Http_ShopChuaBao_BaTruongNull_VaClientCuDocDuocBodyMoi()
    {
        var c = _app.KhachCoToken();
        var user = "chua-" + Guid.NewGuid().ToString("N");
        _app.Services.GetRequiredService<HubDatabase>().GetOrCreateShopByUsername(user, "Chưa báo");

        var text = await c.GetStringAsync(HubRoutes.SellerShopOrdersShops);
        var moi = JsonSerializer.Deserialize<SellerShopOrdersShopListResponse>(text, Web)!.Shops.Single(x => x.Username == user);
        Assert.Null(moi.ProductCount);
        Assert.Null(moi.ProductCountAt);

        // Client CŨ chỉ biết 3 trường (DTO cũ): System.Text.Json bỏ qua trường thừa, không ném.
        var cu = JsonSerializer.Deserialize<DtoCu>(text, Web)!.Shops.Single(x => x.Username == user);
        Assert.Equal("Chưa báo", cu.Name);
    }

    [Fact]
    public async Task Http_ThieuToken_401_ThieuUsernameHoacReadAt_400()
    {
        var anon = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync(HubRoutes.OrdersShopProductCount,
            new OrdersShopProductCountRequest { ShopUsername = "x", ProductCount = 1, ReadAt = T0 })).StatusCode);

        var c = _app.KhachCoToken();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(HubRoutes.OrdersShopProductCount,
            new OrdersShopProductCountRequest { ShopUsername = " ", ProductCount = 1, ReadAt = T0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(HubRoutes.OrdersShopProductCount,
            new OrdersShopProductCountRequest { ShopUsername = "x", ProductCount = 1 })).StatusCode);   // ReadAt mặc định
    }

    private sealed record ShopCu(long Id, string Name, string? Username);
    private sealed record DtoCu(List<ShopCu> Shops);

    private HubDatabase Dung() { Directory.CreateDirectory(_dir); return new HubDatabase(_dir); }

    private static ShopProductCountRow Doc(HubDatabase db, string username)
    {
        var id = db.GetOrCreateShopByUsername(username, null);
        return db.ListShopProductCounts()[id];
    }
}
