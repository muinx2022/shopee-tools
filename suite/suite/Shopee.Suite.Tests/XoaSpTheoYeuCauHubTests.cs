using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Suite.Infrastructure;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Tests;

/// <summary>
/// Cầu nối <see cref="XoaSpTheoYeuCauHub"/> (shell Suite ↔ HubClient) trên Hub GIẢ loopback (token giả): chỉ nhận yêu cầu pending có số đã gõ, chưa bị bên khác giữ, chưa quá 24 giờ, khớp shop DUY NHẤT;
/// giữ chỗ 409 ⇒ false; báo kết quả mang executor và chỉ liệt kê id khi đã xác nhận; Hub chưa nối ⇒ không làm gì, không ném.
/// </summary>
public class XoaSpTheoYeuCauHubTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 5, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private sealed record Yeu(string Method, string Path, string Body, string Query = "");

    private sealed class HubGia : IAsyncDisposable
    {
        private readonly HttpListener _l = new();
        private readonly CancellationTokenSource _dung = new();
        public string Url { get; }
        public List<Yeu> Goi { get; } = [];
        public Func<Yeu, (int Status, string Body)> TraLoi { get; set; } = _ => (404, "{}");

        public HubGia()
        {
            var t = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            t.Start();
            var port = ((IPEndPoint)t.LocalEndpoint).Port;
            t.Stop();
            Url = $"http://localhost:{port}";
            _l.Prefixes.Add(Url + "/");
            _l.Start();
            _ = Task.Run(VongAsync);
        }

        private async Task VongAsync()
        {
            while (!_dung.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _l.GetContextAsync(); } catch { return; }
                using var rd = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var yeu = new Yeu(ctx.Request.HttpMethod, ctx.Request.Url!.AbsolutePath, await rd.ReadToEndAsync(), ctx.Request.Url.Query);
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

    private static string J(object o) => JsonSerializer.Serialize(o, Web);

    private static (int, string) Cur(string status = "pending", int? confirmed = 3, string? claimedBy = null, DateTimeOffset? claimUntil = null, DateTimeOffset? created = null, string mode = "manual", DateTimeOffset? progress = null) =>
        (200, J(new SellerShopDeleteRequestInfo(5, 7, status, created ?? Now.AddHours(-1), 0, 3, 0, null, null, null, null, null, Mode: mode, ConfirmedCount: confirmed, ClaimedBy: claimedBy, ClaimUntil: claimUntil, ProgressAt: progress)));

    /// <summary>Hub giả chuẩn: shop check đơn "sub.a" (id 1) ↔ shop bán 7; <paramref name="cur"/> là phản hồi của delete-requests/current.</summary>
    private static Func<Yeu, (int, string)> HubChuan(Func<(int, string)> cur, string orders = null!) => y => y.Path switch
    {
        "/api/seller-shops/orders-shops" => (200, orders ?? J(new SellerShopOrdersShopListResponse([new SellerShopOrdersShop(1, "Shop A", "sub.a")]))),
        "/api/seller-shops" => (200, J(new SellerShopListResponse([new SellerShopInfo(7, "Shop Bảy", null, Now, null, new(), 0, 0, 1)]))),
        "/api/seller-shops/7/delete-requests/current" => cur(),
        _ => (404, "{}"),
    };

    private static XoaSpTheoYeuCauHub Dung(HubGia hub, out HubClient client)
    {
        client = new HubClient(new HubClientConfig { Enabled = true, BaseUrl = hub.Url, ApiToken = "token-gia" }, "may-test");
        var c = client;
        return new XoaSpTheoYeuCauHub(() => c, "MAY1", () => Now);
    }

    [Fact]
    public async Task TimYeuCau_Pending_CoSoDaGo_KhopShopDuyNhat_TraYeuCau_LabelKhongPhanBietHoaThuong()
    {
        await using var hub = new HubGia();
        hub.TraLoi = HubChuan(() => Cur());
        var h = Dung(hub, out var c);
        using var _ = c;

        var yc = await h.TimYeuCauAsync(" SUB.A ", default);

        Assert.Equal(new YeuCauXoaSp(5, 7, "manual", 3), yc);
        Assert.Equal("orders:MAY1", h.Executor);
    }

    // ───────── yêu cầu unconfirmed (xác nhận lại ở lần ghé sau) ─────────

    private static Func<Yeu, (int, string)> HubUnconf(Func<(int, string)> cur, Func<(int, string)> unconf)
    {
        var chuan = HubChuan(cur);
        return y => y.Path == "/api/seller-shops/7/delete-requests/unconfirmed" ? unconf() : chuan(y);
    }

    private static (int, string) Unc(long requestId = 5, params long[] ids) => (200, J(new SellerShopDeleteUnconfirmed(requestId, 7, Now.AddHours(-1), ids.Length == 0 ? [11, 12] : ids)));

    [Fact]
    public async Task TimYeuCauChuaXacNhan_Unconfirmed_CoSoDaGo_TraYeuCauVaIdDaGui()
    {
        await using var hub = new HubGia();
        hub.TraLoi = HubUnconf(() => Cur("unconfirmed", confirmed: 2), () => Unc());
        var h = Dung(hub, out var c);
        using var _ = c;

        var kq = await h.TimYeuCauChuaXacNhanAsync(" SUB.A ", default);

        Assert.NotNull(kq);
        Assert.Equal(new YeuCauXoaSp(5, 7, "manual", 2), kq!.YeuCau);
        Assert.Equal(new long[] { 11, 12 }, kq.IdDaGui.ToArray());
    }

    public static IEnumerable<object[]> KhongXacNhanLai()
    {
        yield return [(Func<(int, string)>)(() => Cur("pending")), (Func<(int, string)>)(() => Unc()), "đang pending"];
        yield return [(Func<(int, string)>)(() => Cur("done")), (Func<(int, string)>)(() => Unc()), "đã xong"];
        yield return [(Func<(int, string)>)(() => Cur("unconfirmed", confirmed: null)), (Func<(int, string)>)(() => Unc()), "không có số đã gõ (của extension)"];
        yield return [(Func<(int, string)>)(() => Cur("unconfirmed", created: Now.AddDays(-4))), (Func<(int, string)>)(() => Unc()), "quá cũ"];
        yield return [(Func<(int, string)>)(() => Cur("unconfirmed")), (Func<(int, string)>)(() => (404, """{"error":"no-unconfirmed-delete-request"}""")), "không có unconfirmed"];
        yield return [(Func<(int, string)>)(() => Cur("unconfirmed")), (Func<(int, string)>)(() => Unc(requestId: 99)), "unconfirmed không phải yêu cầu mới nhất"];
        yield return [(Func<(int, string)>)(() => Cur("unconfirmed", confirmed: 1)), (Func<(int, string)>)(() => Unc(5, 1, 2, 3)), "nhiều id hơn số đã gõ"];
        yield return [(Func<(int, string)>)(() => (404, """{"error":"no-delete-request"}""")), (Func<(int, string)>)(() => Unc()), "chưa có yêu cầu"];
    }

    [Theory]
    [MemberData(nameof(KhongXacNhanLai))]
    public async Task TimYeuCauChuaXacNhan_KhongDuDieuKien_Null(Func<(int, string)> cur, Func<(int, string)> unconf, string lyDo)
    {
        await using var hub = new HubGia();
        hub.TraLoi = HubUnconf(cur, unconf);
        var h = Dung(hub, out var c);
        using var _ = c;

        Assert.True(await h.TimYeuCauChuaXacNhanAsync("sub.a", default) is null, lyDo);
    }

    [Fact]
    public async Task TimYeuCauChuaXacNhan_HubChuaNoiHoacMoHoShop_NullKhongNem()
    {
        var h = new XoaSpTheoYeuCauHub(() => null, "MAY1", () => Now);
        Assert.Null(await h.TimYeuCauChuaXacNhanAsync("sub.a", default));

        await using var hub = new HubGia();
        hub.TraLoi = HubUnconf(() => Cur("unconfirmed"), () => Unc());
        var h2 = Dung(hub, out var c);
        using var _ = c;
        Assert.Null(await h2.TimYeuCauChuaXacNhanAsync("khong-co", default));
    }

    public static IEnumerable<object[]> KhongNhan()
    {
        yield return [(Func<(int, string)>)(() => Cur("done")), "đã xong"];
        yield return [(Func<(int, string)>)(() => Cur("cancelled")), "đã huỷ"];
        yield return [(Func<(int, string)>)(() => Cur("unconfirmed")), "chưa xác nhận"];
        yield return [(Func<(int, string)>)(() => Cur(confirmed: null)), "không có số đã gõ (app cũ)"];
        yield return [(Func<(int, string)>)(() => Cur(confirmed: 0)), "số gõ 0"];
        yield return [(Func<(int, string)>)(() => Cur(claimedBy: "seller-sync:abc", claimUntil: Now.AddMinutes(5))), "extension đang giữ"];
        yield return [(Func<(int, string)>)(() => Cur(created: Now.AddHours(-25))), "quá 24 giờ"];
        yield return [(Func<(int, string)>)(() => (404, """{"error":"no-delete-request"}""")), "chưa có yêu cầu"];
    }

    [Theory]
    [MemberData(nameof(KhongNhan))]
    public async Task TimYeuCau_KhongDuDieuKien_Null(Func<(int, string)> cur, string lyDo)
    {
        await using var hub = new HubGia();
        hub.TraLoi = HubChuan(cur);
        var h = Dung(hub, out var c);
        using var _ = c;

        Assert.True(await h.TimYeuCauAsync("sub.a", default) is null, lyDo);
    }

    [Fact]
    public async Task TimYeuCau_LeaseCuaChinhMinhHoacDaHet_VanNhan()
    {
        await using var hub = new HubGia();
        var cur = Cur(claimedBy: "orders:MAY1", claimUntil: Now.AddMinutes(5));
        hub.TraLoi = HubChuan(() => cur);
        var h = Dung(hub, out var c);
        using var _ = c;
        Assert.NotNull(await h.TimYeuCauAsync("sub.a", default));

        cur = Cur(claimedBy: "seller-sync:abc", claimUntil: Now.AddMinutes(-1));              // lease bên khác đã hết
        Assert.NotNull(await h.TimYeuCauAsync("sub.a", default));
    }

    [Fact]
    public async Task TimYeuCau_Han24GioGiaHanTheoLanBaoTienDoCuoi()
    {
        await using var hub = new HubGia();
        var cur = Cur(created: Now.AddHours(-30), progress: Now.AddHours(-2));                // tạo 30 giờ trước nhưng mới có tiến độ 2 giờ trước ⇒ còn hạn
        hub.TraLoi = HubChuan(() => cur);
        var h = Dung(hub, out var c);
        using var _ = c;
        Assert.NotNull(await h.TimYeuCauAsync("sub.a", default));

        cur = Cur(created: Now.AddHours(-30), progress: Now.AddHours(-25));                   // tiến độ cuối cũng quá 24 giờ ⇒ hết hạn
        Assert.Null(await h.TimYeuCauAsync("sub.a", default));
    }

    [Fact]
    public async Task BaoTienDo_GuiDungDuongDanVaThan_409Hoac5xxLaFalse_HubChuaNoiLaFalse()
    {
        await using var hub = new HubGia();
        hub.TraLoi = y => y.Path.EndsWith("/progress") ? (200, J(new SellerShopDeleteProgressResponse(2, 0, "pending", 5))) : (404, "{}");
        var h = Dung(hub, out var c);
        using var _ = c;
        var yc = new YeuCauXoaSp(5, 7, "manual", 3);

        Assert.True(await h.BaoTienDoAsync(yc, new TienDoXoaSp([1, 2], [3], [4]), default));
        var y = Assert.Single(hub.Goi);
        Assert.Equal("POST", y.Method);
        Assert.Equal("/api/seller-shops/7/delete-requests/5/progress", y.Path);
        var body = JsonDocument.Parse(y.Body).RootElement;
        Assert.Equal("orders:MAY1", body.GetProperty("executor").GetString());
        Assert.Equal([1L, 2], body.GetProperty("deletedItemIds").EnumerateArray().Select(e => e.GetInt64()));
        Assert.Equal([3L], body.GetProperty("notDeletedItemIds").EnumerateArray().Select(e => e.GetInt64()));
        Assert.Equal([4L], body.GetProperty("attemptedItemIds").EnumerateArray().Select(e => e.GetInt64()));

        hub.TraLoi = _ => (409, """{"error":"delete-request-claimed"}""");
        Assert.False(await h.BaoTienDoAsync(yc, new TienDoXoaSp([1], [], []), default));
        hub.TraLoi = _ => (500, "{}");
        Assert.False(await h.BaoTienDoAsync(yc, new TienDoXoaSp([1], [], []), default));
        Assert.False(await new XoaSpTheoYeuCauHub(() => null, "MAY1", () => Now).BaoTienDoAsync(yc, new TienDoXoaSp([1], [], []), default));
    }

    [Fact]
    public async Task TimYeuCau_ShopCheckDonMoHoHoacKhongKhop_Null()
    {
        await using var hub = new HubGia();
        var trung = J(new SellerShopOrdersShopListResponse([new SellerShopOrdersShop(1, "A", "sub.a"), new SellerShopOrdersShop(2, "A2", "SUB.A")]));
        hub.TraLoi = HubChuan(() => Cur(), trung);
        var h = Dung(hub, out var c);
        using var _ = c;
        Assert.Null(await h.TimYeuCauAsync("sub.a", default));                                // hai shop cùng username → mơ hồ
        Assert.Null(await h.TimYeuCauAsync("khong.co", default));
        Assert.Null(await h.TimYeuCauAsync("  ", default));
    }


    [Fact]
    public async Task NhaCho_GuiDeleteVoiExecutorCuaMinh_TrueKhiReleased_FalseKhiLoi()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"released":true}""");
        var h = Dung(hub, out var c);
        using var _ = c;
        var yc = new YeuCauXoaSp(5, 7, "manual", 3);

        Assert.True(await h.NhaChoAsync(yc, default));
        var y = Assert.Single(hub.Goi);
        Assert.Equal("DELETE", y.Method);
        Assert.Equal("/api/seller-shops/7/delete-requests/5/claim", y.Path);
        Assert.Equal("?executor=orders%3AMAY1", y.Query);

        hub.TraLoi = _ => (200, """{"released":false}""");
        Assert.False(await h.NhaChoAsync(yc, default));
        hub.TraLoi = _ => (500, "{}");
        Assert.False(await h.NhaChoAsync(yc, default));                                      // lỗi nuốt
    }
    [Fact]
    public async Task GiuCho_200LaTrue_409LaFalse_GuiExecutorVaLease()
    {
        await using var hub = new HubGia();
        hub.TraLoi = y => y.Path.EndsWith("/claim") ? (200, J(new SellerShopDeleteClaimResponse("orders:MAY1", Now.AddMinutes(15)))) : (404, "{}");
        var h = Dung(hub, out var c);
        using var _ = c;
        var yc = new YeuCauXoaSp(5, 7, "manual", 3);

        Assert.True(await h.GiuChoAsync(yc, default));
        var body = JsonDocument.Parse(hub.Goi.Single().Body).RootElement;
        Assert.Equal("orders:MAY1", body.GetProperty("executor").GetString());
        Assert.Equal(15, body.GetProperty("leaseMinutes").GetInt32());
        Assert.Equal("/api/seller-shops/7/delete-requests/5/claim", hub.Goi.Single().Path);

        hub.TraLoi = _ => (409, """{"error":"delete-request-claimed"}""");
        Assert.False(await h.GiuChoAsync(yc, default));
    }

    [Fact]
    public async Task VanDuocXoa_DungYeuCau_ChuaBiBenKhacGiu_ConPending()
    {
        await using var hub = new HubGia();
        var cur = Cur();
        hub.TraLoi = y => y.Path.EndsWith("/current") ? cur : (404, "{}");
        var h = Dung(hub, out var c);
        using var _ = c;
        var yc = new YeuCauXoaSp(5, 7, "manual", 3);

        Assert.True(await h.VanDuocXoaAsync(yc, default));
        cur = Cur(claimedBy: "seller-sync:abc", claimUntil: Now.AddMinutes(3));
        Assert.False(await h.VanDuocXoaAsync(yc, default));                                   // bị bên khác chiếm giữa chừng
        cur = Cur("cancelled");
        Assert.False(await h.VanDuocXoaAsync(yc, default));                                   // user huỷ giữa chừng
        cur = Cur(mode: "unsold");
        Assert.False(await h.VanDuocXoaAsync(yc, default));                                   // đổi chế độ
        Assert.False(await h.VanDuocXoaAsync(yc with { RequestId = 6 }, default));            // yêu cầu khác thay thế
    }

    [Fact]
    public async Task BaoKetQua_MangExecutor_ChiLietKeIdKhiDaXacNhan()
    {
        await using var hub = new HubGia();
        hub.TraLoi = y => y.Path.EndsWith("/result") ? (200, J(new SellerShopDeleteResultResponse(2, 0))) : (404, "{}");
        var h = Dung(hub, out var c);
        using var _ = c;
        var yc = new YeuCauXoaSp(5, 7, "manual", 3);

        Assert.True(await h.BaoKetQuaAsync(yc, new KetQuaBaoXoaSp([1, 2], [3], [1, 2, 3], true, false, "ok"), default));
        var xn = JsonDocument.Parse(hub.Goi[0].Body).RootElement;
        Assert.Equal("orders:MAY1", xn.GetProperty("executor").GetString());
        Assert.True(xn.GetProperty("verified").GetBoolean());
        Assert.Equal([1L, 2], xn.GetProperty("deletedItemIds").EnumerateArray().Select(e => e.GetInt64()));

        Assert.True(await h.BaoKetQuaAsync(yc, new KetQuaBaoXoaSp([1, 2], [3], [1, 2, 3], false, false, "chưa rõ"), default));
        var khong = JsonDocument.Parse(hub.Goi[1].Body).RootElement;
        Assert.False(khong.GetProperty("verified").GetBoolean());
        Assert.Empty(khong.GetProperty("deletedItemIds").EnumerateArray());                   // chưa xác nhận: KHÔNG khẳng định id nào đã xoá
        Assert.Equal(3, khong.GetProperty("attemptedItemIds").GetArrayLength());

        hub.TraLoi = _ => (409, """{"error":"delete-request-claimed"}""");
        Assert.False(await h.BaoKetQuaAsync(yc, new KetQuaBaoXoaSp([1], [], [1], true, false, null), default));
    }

    [Fact]
    public async Task HubChuaNoiHoacLoiMang_KhongNem_TraGiaTriAnToan()
    {
        var h = new XoaSpTheoYeuCauHub(() => null, "MAY1", () => Now);
        var yc = new YeuCauXoaSp(5, 7, "manual", 3);
        h.BaoGheShop("sub.a");
        Assert.Null(await h.TimYeuCauAsync("sub.a", default));
        Assert.Null(await h.LayDanhSachXoaAsync(yc, default));
        Assert.False(await h.GiuChoAsync(yc, default));
        Assert.False(await h.VanDuocXoaAsync(yc, default));
        Assert.False(await h.BaoKetQuaAsync(yc, new KetQuaBaoXoaSp([], [], [], false, false, null), default));

        await using var hub = new HubGia();
        hub.TraLoi = _ => (500, "{}");                                                       // Hub lỗi 5xx
        var h2 = Dung(hub, out var c);
        using var _ = c;
        Assert.Null(await h2.TimYeuCauAsync("sub.a", default));
        Assert.False(await h2.GiuChoAsync(yc, default));
        Assert.False(await h2.VanDuocXoaAsync(yc, default));
    }

    [Fact]
    public async Task BaoGheShop_DayDungUsernameLenHub_LoiKhongNem()
    {
        await using var hub = new HubGia();
        hub.TraLoi = _ => (200, """{"applied":true}""");
        var h = Dung(hub, out var c);
        using var _ = c;

        await h.BaoGheShopAsync(" sub.a ", default);

        var y = Assert.Single(hub.Goi);
        Assert.Equal(("POST", "/api/orders/shop-visit"), (y.Method, y.Path));
        var b = JsonDocument.Parse(y.Body).RootElement;
        Assert.Equal("sub.a", b.GetProperty("shopUsername").GetString());

        hub.TraLoi = _ => (500, "{}");
        await h.BaoGheShopAsync("sub.a", default);                                           // lỗi nuốt
    }

    [Fact]
    public async Task LayDanhSachXoa_DungYeuCau_TraId_SaiIdHoacChanGiao_Null()
    {
        await using var hub = new HubGia();
        SellerShopDeletePending P(long req, string mode = "manual") =>
            new(req, 7, Now, 0, [new SellerShopDeleteItem(11, "S1", "A"), new SellerShopDeleteItem(22, null, null)], [], mode, 2);
        hub.TraLoi = y => y.Path.EndsWith("/pending") ? (200, J(P(5))) : (404, "{}");
        var h = Dung(hub, out var c);
        using var _ = c;
        var yc = new YeuCauXoaSp(5, 7, "manual", 2);

        Assert.Equal([11L, 22], await h.LayDanhSachXoaAsync(yc, default));
        Assert.Null(await h.LayDanhSachXoaAsync(yc with { RequestId = 9 }, default));        // Hub đã thay yêu cầu khác
        hub.TraLoi = _ => (409, """{"error":"sales-data-warning"}""");
        Assert.Null(await h.LayDanhSachXoaAsync(yc, default));                               // Hub chặn giao → không xoá
    }
}
