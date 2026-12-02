// System.IO KHÔNG có trong danh sách implicit của SDK desktop (net8.0-windows).
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shopee.Core.Coordination;
using Shopee.Suite.Infrastructure;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Tests;

/// <summary>
/// <b>Bốn hook "Đồng bộ SP" ở <c>OrdersModuleHost.WireDongBoSp</c> + <c>ToSellerShopItem</c></b> chạy trên một <see cref="HttpListener"/> loopback cổng TRỐNG giả làm Hub (vòng sửa 1, S8c):
/// không gọi Hub thật, không đọc token thật (token giả, client dựng tại chỗ), không đụng <c>CoordinationRuntime</c>. Khoá:
/// <list type="bullet">
/// <item>đường dẫn / phương thức / body của từng hook, và body ĐÚNG DẠNG <c>hub-client.js</c> (<c>buildParts</c> + <c>normalizeProduct</c>) gửi — đối chiếu tên trường với chính nguồn JS;</item>
/// <item>chữ có dấu trong <c>variations</c> KHÔNG bị thoát thành <c>\uXXXX</c> (H5: bản đầu phình ~6 lần, có thể vượt trần 64KB của Hub);</item>
/// <item>phân loại lỗi HTTP thành "đường truyền" (401/403/408/429/5xx/mất mạng — mọi shop sau cũng hỏng) và "lỗi riêng shop" (4xx khác), đúng như <c>DongBoSanPhamVong</c> dựa vào;</item>
/// <item>MỘT lượt đồng bộ trọn vẹn (App thật → hook thật → Hub giả): chia phần, chỉ phần cuối <c>final</c>, tự ghép bằng PUT.</item>
/// </list>
/// </summary>
public class OrdersModuleHostDongBoSpTests : IDisposable
{
    private sealed record Yeu(string Method, string Path, string Body, string? Token, string Query = "");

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
            var t = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            t.Start();
            var port = ((IPEndPoint)t.LocalEndpoint).Port;
            t.Stop();
            Url = $"http://localhost:{port}";
            _l.Prefixes.Add(Url + "/");
            _l.Start();
            _vong = Task.Run(VongAsync);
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

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"suite_dongbosp_{Guid.NewGuid():N}.db");
    private readonly AppServices _sv;
    private readonly long _acc;
    private HubClient? _client;

    public OrdersModuleHostDongBoSpTests()
    {
        _sv = new AppServices(_dbPath);
        _sv.Accounts.Insert(new Account { Email = "tk@mail.com", Password = "p" });
        _acc = _sv.Accounts.GetAll().First().Id;
        OrdersModuleHost.WireDongBoSp(_sv, () => _client);
    }

    public void Dispose()
    {
        _client?.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch { }
    }

    private HubClient Noi(HubGia hub) => _client = new HubClient(new HubClientConfig { Enabled = true, BaseUrl = hub.Url, ApiToken = "token-gia" }, "may-test");

    private static SanPhamAnhChup Sp(long id, string? bienThe = null)
        => new(id, "Áo đỏ ạ", "SKU" + id, "live", 1000, 2000, 5, "img.png", bienThe, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), null);

    private static PhanDaySanPham Phan(int part, bool final, params SanPhamAnhChup[] items)
        => new("abc123", part, final, "Shop A", 42, final ? new[] { "live", "draft" } : null, items);

    // ═════════════════════════ 1. DaySanPhamLenHub ═════════════════════════

    [Fact]
    public async Task Day_DungDuongDanPhuongThucToken_VaBodyDungDangHubClientJs()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"abc123","part":1,"upserted":1,"finalized":true,"gone":0,"counts":{"live":1}}""");
        Noi(hub);
        var bienThe = """[{"id":1,"name":"Màu đỏ đậm rượu vang","values":[{"id":2,"name":"Đỏ ạ ế","imageId":null}]}]""";

        var kq = await _sv.DaySanPhamLenHub!(777, Phan(1, true, Sp(1001, bienThe), Sp(1002)), default);

        Assert.True(kq.Ok);
        Assert.True(kq.Finalized);
        Assert.False(kq.LoiDuongTruyen);
        var y = Assert.Single(hub.Goi);
        Assert.Equal("POST", y.Method);
        Assert.Equal("/api/seller-shops/777/sync", y.Path);
        Assert.Equal("token-gia", y.Token);

        using var doc = JsonDocument.Parse(y.Body);
        var g = doc.RootElement;
        // KHOÁ BODY = khoá mà buildParts của hub-client.js dựng.
        var khoaBody = new[] { "syncId", "part", "final", "shopName", "shopUserId", "completeStatuses", "items" };
        Assert.Equal(khoaBody.OrderBy(x => x), g.EnumerateObject().Select(p => p.Name).OrderBy(x => x));
        Assert.Equal("abc123", g.GetProperty("syncId").GetString());
        Assert.Equal(1, g.GetProperty("part").GetInt32());
        Assert.Equal(JsonValueKind.True, g.GetProperty("final").ValueKind);
        Assert.Equal("Shop A", g.GetProperty("shopName").GetString());
        Assert.Equal(42, g.GetProperty("shopUserId").GetInt64());
        Assert.Equal(new[] { "live", "draft" }, g.GetProperty("completeStatuses").EnumerateArray().Select(x => x.GetString()).ToArray());
        // KHOÁ SP = khoá mà normalizeProduct của sync-core.js dựng.
        var khoaSp = new[] { "itemId", "name", "parentSku", "status", "priceMin", "priceMax", "stock", "coverImage", "variations", "createdAt", "modifiedAt" };
        var sp0 = g.GetProperty("items")[0];
        Assert.Equal(khoaSp.OrderBy(x => x), sp0.EnumerateObject().Select(p => p.Name).OrderBy(x => x));
        Assert.Equal(JsonValueKind.Number, sp0.GetProperty("itemId").ValueKind);
        Assert.Equal(JsonValueKind.Number, sp0.GetProperty("priceMin").ValueKind);
        Assert.Equal(JsonValueKind.String, sp0.GetProperty("createdAt").ValueKind);
        Assert.Equal(DateTimeOffset.Parse("2026-11-01T00:00:00Z"), sp0.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, sp0.GetProperty("modifiedAt").ValueKind);
        Assert.Equal(JsonValueKind.Array, sp0.GetProperty("variations").ValueKind);
        Assert.Equal(JsonValueKind.Null, g.GetProperty("items")[1].GetProperty("variations").ValueKind);   // không có biến thể ⇒ null, không phải "{}"

        // H5: chữ có dấu KHÔNG bị thoát (à…) — kích thước biến thể trên dây = kích thước extension đo (≤ 64KB của Hub).
        Assert.Contains("Màu đỏ đậm rượu vang", y.Body);
        Assert.DoesNotContain("\\u00", y.Body);
        Assert.Equal(bienThe.Replace(" ", ""), sp0.GetProperty("variations").GetRawText().Replace(" ", ""));
    }

    [Fact]
    public async Task Day_PhanKhongPhaiCuoi_CompleteStatusesNull_FinalFalse()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"abc123","part":0,"upserted":1,"finalized":false,"gone":0,"counts":null}""");
        Noi(hub);

        var kq = await _sv.DaySanPhamLenHub!(777, Phan(0, false, Sp(1)), default);

        Assert.True(kq.Ok);
        Assert.False(kq.Finalized);
        using var doc = JsonDocument.Parse(hub.Goi.Single().Body);
        Assert.Equal(JsonValueKind.False, doc.RootElement.GetProperty("final").ValueKind);
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("completeStatuses").ValueKind);
    }

    [Fact]
    public void Day_TenTruongKhopNguonJsCuaExtension()
    {
        // Đối chiếu TÊN TRƯỜNG với chính nguồn JS (không tin bản chép tay): buildParts của hub-client.js và item của normalizeProduct trong sync-core.js.
        var goc = TimWorkspace();
        if (goc is null) { return; }   // máy chỉ có suite/: bỏ qua (test dây trên vẫn chạy)
        var hubJs = File.ReadAllText(Path.Combine(goc, "extensions", "shopee-seller-sync", "hub-client.js"));
        var a = hubJs.IndexOf("export function buildParts", StringComparison.Ordinal);
        var b = hubJs.IndexOf("export async function pushSnapshot", StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a);
        var buildParts = hubJs[a..b];
        foreach (var k in new[] { "syncId", "part:", "final", "shopName:", "shopUserId:", "completeStatuses:", "items:" })
        {
            Assert.Contains(k, buildParts);
        }

        var coreJs = File.ReadAllText(Path.Combine(goc, "extensions", "shopee-seller-sync", "sync-core.js"));
        var i = coreJs.IndexOf("const item = {", StringComparison.Ordinal);
        Assert.True(i >= 0);
        var khoiItem = coreJs[i..(i + 900)];
        foreach (var k in new[] { "itemId", "name:", "parentSku:", "status", "priceMin:", "priceMax:", "stock:", "coverImage:", "variations:", "createdAt:", "modifiedAt:" })
        {
            Assert.Contains(k, khoiItem);
        }
    }

    [Theory]
    [InlineData(500, true)]
    [InlineData(502, true)]
    [InlineData(503, true)]
    [InlineData(401, true)]
    [InlineData(403, true)]
    [InlineData(404, true)]
    [InlineData(408, true)]
    [InlineData(429, true)]
    [InlineData(400, false)]
    [InlineData(409, false)]
    [InlineData(422, false)]
    public async Task Day_LoiHttp_PhanLoaiDuongTruyenHayLoiShop(int status, bool duongTruyen)
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (status, "{\"error\":\"x\"}");
        Noi(hub);

        var kq = await _sv.DaySanPhamLenHub!(777, Phan(0, true, Sp(1)), default);

        Assert.False(kq.Ok);
        Assert.Equal(duongTruyen, kq.LoiDuongTruyen);
        Assert.Contains(status.ToString(), kq.Loi);
    }

    [Fact]
    public async Task Day_HubKhongNghe_MatMang_LaDuongTruyen_Va_ChuaNoiHub_LaDuongTruyen()
    {
        var hub = new HubGia();
        var url = hub.Url;
        await hub.DisposeAsync();                                // cổng đóng ⇒ từ chối kết nối
        _client = new HubClient(new HubClientConfig { Enabled = true, BaseUrl = url, ApiToken = "t" }, "may-test");
        var kq = await _sv.DaySanPhamLenHub!(777, Phan(0, true, Sp(1)), default);
        Assert.False(kq.Ok);
        Assert.True(kq.LoiDuongTruyen);

        _client.Dispose();
        _client = null;                                           // Hub chưa nối
        var kq2 = await _sv.DaySanPhamLenHub!(777, Phan(0, true, Sp(1)), default);
        Assert.False(kq2.Ok);
        Assert.True(kq2.LoiDuongTruyen);
        Assert.Contains("chưa nối Hub", kq2.Loi);
    }

    [Fact]
    public async Task Day_HuyChuDong_NemOperationCanceled()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => { Thread.Sleep(2000); return (200, "{}"); };
        Noi(hub);
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sv.DaySanPhamLenHub!(777, Phan(0, true, Sp(1)), cts.Token));
    }

    /// <summary>
    /// Vòng sửa 2, T1: lỗi DỮ LIỆU (<c>ArgumentException</c> / <c>JsonException</c> / <c>InvalidOperationException</c> / <c>NotSupportedException</c> khi dựng / serialize yêu cầu) là lỗi RIÊNG của shop
    /// này — KHÔNG được báo "đường truyền" (bản đầu bắt <c>Exception</c> chung ⇒ <c>LoiDuongTruyen: true</c> ⇒ tắt cả vòng và, qua đường hoàn, đọc lại Shopee mãi). Ở đây shop_id không hợp lệ
    /// (<c>HubClient</c> ném <c>ArgumentOutOfRangeException</c> TRƯỚC khi gọi Hub): hook phải trả lỗi, không phải đường truyền, và KHÔNG gọi Hub.
    /// </summary>
    [Fact]
    public async Task T1_Day_NgoaiLeDuLieuKhiDungYeuCau_LaLoiRiengShop_KhongPhaiDuongTruyen()
    {
        await using var hub = new HubGia();
        Noi(hub);

        var kq = await _sv.DaySanPhamLenHub!(0, Phan(0, true, Sp(1)), default);

        Assert.False(kq.Ok);
        Assert.False(kq.LoiDuongTruyen);
        Assert.Contains("dữ liệu", kq.Loi);
        Assert.Empty(hub.Goi);
    }

    // ═════════════════════════ 2. Ba hook đọc / ghép ═════════════════════════

    [Fact]
    public async Task LaySellerShops_DocLastSyncAtOrdersShopIdVaSoTheoTrangThai()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"shops":[{"shopId":777,"name":"A","shopUserId":1,"lastSyncAt":"2026-11-20T00:00:00+00:00","lastCompleteStatuses":["live","draft"],"counts":{"live":3,"draft":2},"goneCount":1,"duplicateSkuCount":0,"ordersShopId":5},{"shopId":888,"name":null,"shopUserId":null,"lastSyncAt":null,"lastCompleteStatuses":null,"counts":{},"goneCount":0}]}""");
        Noi(hub);

        var ds = await _sv.LaySellerShopsTuHub!(default);

        Assert.Equal("GET", hub.Goi.Single().Method);
        Assert.Equal("/api/seller-shops", hub.Goi.Single().Path);
        Assert.NotNull(ds);
        Assert.Equal(2, ds!.Count);
        Assert.Equal(777, ds[0].ShopId);
        Assert.Equal(5, ds[0].OrdersShopId);
        Assert.Equal(3, ds[0].SoLive);
        Assert.Equal(5, ds[0].SoSpConLai);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), ds[0].LastSyncAt);
        Assert.Equal(0, ds[1].SoLive);                         // có dòng, counts rỗng ⇒ 0 live (BIẾT), khác "null = không biết"
        Assert.Null(ds[1].LastSyncAt);
    }

    [Fact]
    public async Task LaySellerShops_HubLoiHoacChuaNoi_LaNull()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (502, "bad gateway");
        Noi(hub);
        Assert.Null(await _sv.LaySellerShopsTuHub!(default));
        _client!.Dispose();
        _client = null;
        Assert.Null(await _sv.LaySellerShopsTuHub!(default));
    }

    [Fact]
    public async Task LayShopCheckDon_DocIdTenUsername()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"shops":[{"id":5,"name":"Shop A","username":"sub.a"},{"id":6,"name":"Shop B","username":null}]}""");
        Noi(hub);

        var ds = await _sv.LayShopCheckDonTuHub!(default);

        Assert.Equal("/api/seller-shops/orders-shops", hub.Goi.Single().Path);
        Assert.Equal(new long[] { 5, 6 }, ds!.Select(x => x.Id).ToArray());
        Assert.Equal("sub.a", ds![0].Username);
        Assert.Null(ds[1].Username);
    }

    [Fact]
    public async Task TuGhep_PutDungDuongDanBody_TrueKhiHubLuuDungId_FalseKhiTuChoiHoacChuaNoi()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"shopId":777,"ordersShopId":5}""");
        Noi(hub);

        Assert.True(await _sv.TuGhepShopCheckDon!(777, 5, default));
        var y = Assert.Single(hub.Goi);
        Assert.Equal("PUT", y.Method);
        Assert.Equal("/api/seller-shops/777/orders-shop", y.Path);
        using (var doc = JsonDocument.Parse(y.Body)) { Assert.Equal(5, doc.RootElement.GetProperty("ordersShopId").GetInt64()); }

        Assert.False(await _sv.TuGhepShopCheckDon!(777, 9, default));       // Hub trả id khác id đã gửi ⇒ KHÔNG coi là ghép được
        hub.TraLoi = _ => (400, """{"error":"orders-shop-not-found"}""");
        Assert.False(await _sv.TuGhepShopCheckDon!(777, 5, default));
        _client!.Dispose();
        _client = null;
        Assert.False(await _sv.TuGhepShopCheckDon!(777, 5, default));
    }

    // ═════════════════════════ 2b. Hook đọc MỌI SP của shop (pha đối chiếu + chốt) ═════════════════════════

    private static string SpJson(long id, bool gone = false, bool coBienThe = true)
        => "{\"itemId\":" + id + ",\"name\":\"Áo đỏ ạ " + id + "\",\"parentSku\":\"SKU" + id + "\",\"status\":\"live\",\"priceMin\":1000,\"priceMax\":2000,\"stock\":5,\"coverImage\":\"img.png\","
           + "\"variations\":" + (coBienThe ? "[{\"id\":1,\"name\":\"Màu đỏ ạ\",\"values\":[]}]" : "null") + ",\"syncedAt\":\"2026-11-20T00:00:00+00:00\","
           + "\"goneAt\":" + (gone ? "\"2026-11-25T00:00:00+00:00\"" : "null") + ",\"createdAt\":\"2026-10-01T00:00:00+00:00\",\"modifiedAt\":\"2026-11-02T00:00:00+00:00\",\"firstSeenAt\":\"2026-10-05T00:00:00+00:00\"}";

    [Fact]
    public async Task LaySanPhamShop_LapCacTrang_IncludeGoneTrue_MapDungTungTruong_KeCaGone()
    {
        await using var hub = new HubGia();
        hub.TraLoi = y =>
        {
            if (y.Method != "GET" || !y.Path.StartsWith("/api/seller-shops/777/products", StringComparison.Ordinal)) { return (404, "{}"); }
            // Trang 1: itemId 1..2 (còn trang sau: nextAfterItemId = 2); trang 2: 3 (gone) — hết.
            return hub.Goi.Count == 1
                ? (200, "{\"items\":[" + SpJson(1) + "," + SpJson(2, coBienThe: false) + "],\"nextAfterItemId\":2}")
                : (200, "{\"items\":[" + SpJson(3, gone: true) + "],\"nextAfterItemId\":null}");
        };
        Noi(hub);

        var ds = await _sv.LaySanPhamShopTuHub!(777, default);

        Assert.NotNull(ds);
        Assert.Equal(new long[] { 1, 2, 3 }, ds!.Select(p => p.ItemId).ToArray());
        Assert.Equal(2, hub.Goi.Count);
        Assert.All(hub.Goi, g => Assert.Equal("GET", g.Method));
        Assert.All(hub.Goi, g => Assert.Equal("token-gia", g.Token));
        // Chỉ dùng includeGone=true (cần cả SP gone để KHÔNG gửi lại chúng) và duyệt theo afterItemId.
        Assert.Contains(hub.Goi, g => g.Path == "/api/seller-shops/777/products" && g.Query.Contains("includeGone=true") && g.Query.Contains("afterItemId=0"));
        Assert.Contains(hub.Goi, g => g.Query.Contains("afterItemId=2"));
        var p1 = ds[0];
        Assert.Equal(("Áo đỏ ạ 1", "SKU1", "live", 1000L, 2000L, 5L, "img.png"), (p1.Name, p1.ParentSku, p1.Status, p1.PriceMin, p1.PriceMax, p1.Stock, p1.CoverImage));
        Assert.Contains("Màu đỏ ạ", p1.VariationsJson);                      // biến thể giữ NGUYÊN chữ có dấu (không \uXXXX) để gửi lại đúng như Hub đang giữ
        Assert.Null(ds[1].VariationsJson);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), p1.CreatedAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero), p1.ModifiedAt);
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero), p1.FirstSeenAt);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), p1.SyncedAt);
        Assert.Null(p1.GoneAt);
        Assert.NotNull(ds[2].GoneAt);                                        // SP gone VẪN được trả (để chốt biết mà KHÔNG chạm)
    }

    [Fact]
    public async Task LaySanPhamShop_HubLoiHoacChuaNoi_LaNull_KhongNem_ChiHuyChuDongMoiNem()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (502, "bad gateway");
        Noi(hub);
        Assert.Null(await _sv.LaySanPhamShopTuHub!(777, default));
        _client?.Dispose();
        _client = null;
        Assert.Null(await _sv.LaySanPhamShopTuHub!(777, default));           // chưa nối Hub ⇒ null
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Noi(hub);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sv.LaySanPhamShopTuHub!(777, cts.Token));
    }

    // ═════════════════════════ 3. Lượt ĐỌC DẦN trọn vẹn: App thật → hook thật → Hub giả (HTTP loopback) ═════════════════════════

    [Fact]
    public async Task MotLuotGhe_DayMotPhanTamKhongChot_BodyDungDangHubClientJs()
    {
        await using var hub = new HubGia();
        var daNhanPhan = false;
        hub.TraLoi = y =>
        {
            if (y.Method == "POST" && y.Path == "/api/seller-shops/777/sync")
            {
                using var d = JsonDocument.Parse(y.Body);
                daNhanPhan = true;
                return (200, "{\"syncId\":\"x\",\"part\":" + d.RootElement.GetProperty("part").GetInt32() + ",\"upserted\":1,\"finalized\":false,\"gone\":0,\"counts\":null}");
            }

            // Hub chỉ liệt kê seller shop SAU khi nhận phần tạm đầu tiên (shop mới được tạo ngay ở phần đầu — chưa chốt, lastSyncAt null) ⇒ bước tự ghép đọc tươi sẽ thấy.
            if (y.Method == "GET" && y.Path == "/api/seller-shops")
            {
                return daNhanPhan
                    ? (200, """{"shops":[{"shopId":777,"name":"sub.a","shopUserId":null,"lastSyncAt":null,"lastCompleteStatuses":null,"counts":{"live":48},"goneCount":0,"duplicateSkuCount":0,"ordersShopId":null}]}""")
                    : (200, """{"shops":[]}""");
            }
            if (y.Method == "GET" && y.Path == "/api/seller-shops/orders-shops") { return (200, """{"shops":[{"id":5,"name":"Shop","username":"sub.a"}]}"""); }
            return (200, """{"shopId":777,"ordersShopId":5}""");
        };
        Noi(hub);
        _sv.Results.UpsertShops(_acc, new[] { new ShopListItem("", "Tên sub.a", "sub.a") });
        _sv.Results.DatSpBat(_acc, "sub.a", true);
        _sv.UrlHubHienTai = () => _client?.BaseUrl;
        var v = new DongBoSanPhamVong(_sv, _acc);
        var items = Enumerable.Range(1, 48).Select(i => Sp(i)).ToList();
        var trang = new KetQuaTrangSp(true, null, null, items, "c48", 5000, 48, 48, 0, 0, "{}");

        Assert.NotNull(await v.DuocDongBoAsync("sub.a", TimeSpan.FromSeconds(150), default));
        Assert.True(await v.XacMinhShopAsync("sub.a", 777, "sub.a", default));
        Assert.Equal(HuongSauViec.TiepTuc, await v.NhanKetQuaViecAsync("sub.a", new KetQuaViecSp(new ViecTrangSp("live", null, 1, 0), trang, null), default));
        await v.KetThucGheAsync("sub.a", new KetQuaCuoiGhe(new KetQuaDocShop(true, null, null, 777, "sub.a"), false), default);

        var sync = hub.Goi.Where(g => g.Method == "POST" && g.Path == "/api/seller-shops/777/sync").ToList();
        var day = Assert.Single(sync);                                       // ĐÚNG MỘT phần tạm
        using (var doc = JsonDocument.Parse(day.Body))
        {
            var r = doc.RootElement;
            Assert.Equal(0, r.GetProperty("part").GetInt32());
            Assert.False(r.GetProperty("final").GetBoolean());               // KHÔNG chốt
            Assert.Equal(JsonValueKind.Null, r.GetProperty("completeStatuses").ValueKind);
            Assert.Equal(48, r.GetProperty("items").GetArrayLength());
            Assert.Equal("live", r.GetProperty("items")[0].GetProperty("status").GetString());
        }

        var d2 = _sv.Results.GetDongBoSp(_acc, "sub.a")!;
        Assert.Null(d2.SpSyncAt);                                            // chưa chốt ⇒ chưa có mốc đồng bộ được
        Assert.Equal("777", d2.SpShopId);
        Assert.True(d2.SpDaTuGhep);                                          // tự ghép NGAY sau lượt ghé đầu đẩy được
        Assert.Contains(hub.Goi, g => g.Method == "PUT" && g.Path == "/api/seller-shops/777/orders-shop");
        Assert.Equal(1, _sv.Results.GetTienDoDocDan(_acc, "sub.a")!.SoGhe);
    }

    [Fact]
    public async Task Chot_QuaHubThat_LenhChotRieng_GoneIdsDichDanh_AsOfLaBatDau_KhongGetProducts_KhongPhanFinal()
    {
        await using var hub = new HubGia();
        hub.TraLoi = y =>
        {
            if (y.Method == "GET" && y.Path == "/api/seller-shops") { return (200, """{"shops":[{"shopId":777,"name":"A","shopUserId":42,"lastSyncAt":"2026-11-20T00:00:00+00:00","lastCompleteStatuses":["live","draft"],"counts":{"live":2500},"goneCount":1,"duplicateSkuCount":0,"ordersShopId":null}]}"""); }
            if (y.Method == "POST" && y.Path == "/api/seller-shops/777/doc-dan-chot") { return (200, """{"syncId":"x","finalized":true,"gone":2,"counts":{"live":2498}}"""); }
            return (200, """{"shops":[]}""");
        };
        Noi(hub);
        _sv.UrlHubHienTai = () => _client?.BaseUrl;
        _sv.Results.UpsertShops(_acc, new[] { new ShopListItem("", "Tên sub.a", "sub.a") });
        _sv.Results.DatSpBat(_acc, "sub.a", true);
        // Lượt đã đọc xong + đối chiếu xong (pha chốt). lastSyncAt (20/11) CŨ HƠN bat_dau (25/11) thì mới được chốt.
        var batDau = new DateTime(2026, 11, 25, 1, 2, 3, 456, DateTimeKind.Utc).AddTicks(7777);
        _sv.Results.GhiDongBoSpTienTrien(_acc, "sub.a", "777", true, "sub.a");
        var nghiVan = new[] { new NghiVanSp(5, false, 2, 0, "g2", "khong-con"), new NghiVanSp(9, false, 2, 0, "g2", "khong-con"), new NghiVanSp(6, false, 0, 0, null, "con") };
        _sv.Results.LuuGheSp(_acc, DocDanSp.LuotMoi("sub.a", "777", _client!.BaseUrl, batDau) with { Pha = DocDanSp.PhaChot, SoGhe = 3 }, true,
            Enumerable.Range(100, 2000).Select(i => ((long)i, "live")).ToList(), nghiVan, batDau);
        var v = new DongBoSanPhamVong(_sv, _acc, dongHoUtc: () => batDau.AddDays(2));

        Assert.NotNull(await v.DuocDongBoAsync("sub.a", TimeSpan.FromSeconds(150), default));
        await v.KetThucGheAsync("sub.a", new KetQuaCuoiGhe(null, false), default);

        var chot = Assert.Single(hub.Goi, g => g.Method == "POST" && g.Path == "/api/seller-shops/777/doc-dan-chot");
        using (var doc = JsonDocument.Parse(chot.Body))
        {
            var r = doc.RootElement;
            Assert.Equal(new[] { "asOfAgeMs", "completeStatuses", "goneIds", "syncId" }, r.EnumerateObject().Select(x => x.Name).OrderBy(x => x).ToArray());
            Assert.Equal(new long[] { 5, 9 }, r.GetProperty("goneIds").EnumerateArray().Select(x => x.GetInt64()).ToArray());    // CHỈ SP kết luận 'không còn' (6 'còn' không có mặt)
            Assert.Equal(new[] { "live", "draft" }, r.GetProperty("completeStatuses").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.StartsWith("dd", r.GetProperty("syncId").GetString());
            Assert.Equal(2L * 24 * 60 * 60 * 1000, r.GetProperty("asOfAgeMs").GetInt64());                                        // TUỔI của bat_dau_utc theo đồng hồ app (hai ngày) — không gửi giờ tuyệt đối (C2)
        }

        Assert.DoesNotContain(hub.Goi, g => g.Method == "GET" && g.Path == "/api/seller-shops/777/products");                      // KHÔNG đọc toàn bộ SP Hub để chạm
        Assert.DoesNotContain(hub.Goi, g => g.Method == "POST" && g.Path == "/api/seller-shops/777/sync");                         // KHÔNG phần final nào của lệnh sync cũ
        var d2 = _sv.Results.GetDongBoSp(_acc, "sub.a")!;
        Assert.NotNull(d2.SpSyncAt);
        Assert.Null(_sv.Results.GetTienDoDocDan(_acc, "sub.a"));
    }

    // ═════════════════════════ 4. ChotDocDanLenHub (hook) — phân loại kết cục ═════════════════════════

    private static YeuCauChotDocDan YcChot() => new("dd1", 5_000L, [7, 8], ["live", "draft"]);

    [Theory]
    [InlineData(200, """{"syncId":"dd1","finalized":true,"gone":2,"counts":null}""", KetCucChotTrenHub.ThanhCong, 2)]
    [InlineData(200, """{"syncId":"dd1","finalized":false,"gone":0,"counts":null}""", KetCucChotTrenHub.LoiRieng, 0)]   // Hub trả lời mà không báo finalized
    [InlineData(200, "<html>fallback</html>", KetCucChotTrenHub.HubChuaHoTro, 0)]
    [InlineData(409, """{"error":"hub-newer","lastSyncAt":"2026-12-02T05:00:00+00:00"}""", KetCucChotTrenHub.HubMoiHon, 0)]
    [InlineData(404, """{"error":"shop-unknown"}""", KetCucChotTrenHub.ShopChuaCo, 0)]
    [InlineData(404, "", KetCucChotTrenHub.HubChuaHoTro, 0)]                                                                   // Hub CHƯA deploy lệnh chốt (route lạ)
    [InlineData(405, "", KetCucChotTrenHub.HubChuaHoTro, 0)]
    [InlineData(400, """{"error":"as-of"}""", KetCucChotTrenHub.LoiRieng, 0)]                                                  // Hub từ chối RIÊNG dữ liệu
    [InlineData(401, "", KetCucChotTrenHub.LoiDuongTruyen, 0)]
    [InlineData(403, "", KetCucChotTrenHub.LoiDuongTruyen, 0)]
    [InlineData(429, "", KetCucChotTrenHub.LoiDuongTruyen, 0)]
    [InlineData(503, """{"error":"pg-unavailable"}""", KetCucChotTrenHub.LoiDuongTruyen, 0)]
    [InlineData(404, """{"error":"pg-not-ready"}""", KetCucChotTrenHub.LoiDuongTruyen, 0)]                                     // 404 CÓ mã lạ KHÔNG phải "chưa hỗ trợ"
    public async Task Chot_Hook_PhanLoaiKetCuc(int status, string body, KetCucChotTrenHub mong, int soMat)
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (status, body);
        Noi(hub);

        var kq = await _sv.ChotDocDanLenHub!(777, YcChot(), default);

        Assert.Equal(mong, kq.Loai);
        Assert.Equal(soMat, kq.SoMat);
        if (mong == KetCucChotTrenHub.HubMoiHon) { Assert.Equal(new DateTime(2026, 12, 2, 5, 0, 0, DateTimeKind.Utc), kq.MocHubUtc); }
        var y = Assert.Single(hub.Goi);
        Assert.Equal("POST", y.Method);
        Assert.Equal("/api/seller-shops/777/doc-dan-chot", y.Path);
        Assert.Equal("token-gia", y.Token);
    }

    [Fact]
    public async Task Chot_Hook_ChuaNoiHubHoacMatMang_LaDuongTruyen_HuyChuDongThiNem()
    {
        _client = null;
        Assert.Equal(KetCucChotTrenHub.LoiDuongTruyen, (await _sv.ChotDocDanLenHub!(777, YcChot(), default)).Loai);

        await using var hub = new HubGia();
        Noi(hub);
        var url = hub.Url;
        await hub.DisposeAsync();                                                                                                   // Hub đóng: mất mạng
        _client = new HubClient(new HubClientConfig { Enabled = true, BaseUrl = url, ApiToken = "token-gia" }, "may-test");
        Assert.Equal(KetCucChotTrenHub.LoiDuongTruyen, (await _sv.ChotDocDanLenHub!(777, YcChot(), default)).Loai);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sv.ChotDocDanLenHub!(777, YcChot(), cts.Token));
    }

    [Fact]
    public async Task Day_TuoiDocDiTrenDay_ChiKhiCo_VaDocSoBoQua_HubCuKhongCoSkippedThanhNull()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"syncId":"abc123","part":0,"upserted":1,"finalized":false,"gone":0,"counts":null,"skipped":4}""");
        Noi(hub);

        var kq = await _sv.DaySanPhamLenHub!(777, Phan(0, false, Sp(1)) with { TuoiQuanSatMs = 98_765 }, default);

        Assert.True(kq.Ok);
        Assert.Equal(4, kq.DaBoQua);
        using var d = JsonDocument.Parse(hub.Goi.Single().Body);
        Assert.Equal(98_765L, d.RootElement.GetProperty("observedAgeMs").GetInt64());                // TUỔI (ms), không phải giờ tuyệt đối (C2)
        Assert.False(d.RootElement.TryGetProperty("observedAt", out _));

        // không có tuổi ⇒ KHÔNG khoá observedAgeMs (body y hệt hub-client.js)
        await _sv.DaySanPhamLenHub!(777, Phan(0, false, Sp(2)), default);
        using var d2 = JsonDocument.Parse(hub.Goi[1].Body);
        Assert.False(d2.RootElement.TryGetProperty("observedAgeMs", out _));

        // C7: Hub CŨ trả lời không có "skipped" ⇒ DaBoQua null (không phải 0)
        hub.TraLoi = _ => (200, """{"syncId":"abc123","part":0,"upserted":1,"finalized":false,"gone":0,"counts":null}""");
        var cu = await _sv.DaySanPhamLenHub!(777, Phan(0, false, Sp(3)) with { TuoiQuanSatMs = 1 }, default);
        Assert.True(cu.Ok);
        Assert.Null(cu.DaBoQua);
    }

    private static string? TimWorkspace()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var ws = Path.Combine(d.FullName, "workspace");
            if (Directory.Exists(Path.Combine(ws, "extensions", "shopee-seller-sync")))
            {
                return ws;
            }

            var cha = Path.Combine(d.Parent?.FullName ?? string.Empty, "workspace");
            if (d.Parent is not null && Directory.Exists(Path.Combine(cha, "extensions", "shopee-seller-sync")))
            {
                return cha;
            }
        }

        return null;
    }
}
