using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shopee.Core.Coordination;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// Xoá SP tiện hơn — phía Hub: số gõ xác nhận (<c>confirmedCount</c>) lưu + trả lại + 400 khi sai; giữ chỗ (claim / gia hạn / bên khác 409 / hết lease thì chiếm lại / không pending 409);
/// báo kết quả bị 409 khi bên khác đang giữ; luật thuần (số gõ, trong vòng). Cờ ghé shop thật nằm ở <c>ShopVisitTests</c> (SQLite, không cần Postgres).
/// </summary>
public sealed class SellerShopDeleteClaimHttpTests : IClassFixture<HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly HarvestHubApp _app;

    public SellerShopDeleteClaimHttpTests(HarvestHubApp app) => _app = app;

    private static long ShopMoi() => Random.Shared.NextInt64(100_000_000, 900_000_000);
    private static string Url(long shop, string tail = "") => $"{HubRoutes.SellerShops}/{shop}{tail}";

    private static SellerShopProductItem Sp(long id) => new(id, $"Áo B{id:D5}", $"B{id:D5}", "live", 99000, 99000, 5, "c" + id, null);

    /// <summary>Shop có SP 1..3 đang bán; yêu cầu xoá THỦ CÔNG (không cần dữ liệu đơn) với số gõ <paramref name="confirmed"/>.</summary>
    private async Task<(HttpClient C, long Shop, SellerShopDeleteRequestInfo Req)> TaoYeuCau(int? confirmed = 3, params long[] ids)
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var sync = new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, true, "shop-ban", 1, [SellerShopStatuses.Live, SellerShopStatuses.Draft], [Sp(1), Sp(2), Sp(3)]);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync(Url(shop, "/sync"), sync)).StatusCode);
        var res = await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest(ids.Length > 0 ? ids : [1, 2, 3], 0, SellerShopDeleteModes.Manual, confirmed));
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (c, shop, (await res.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!);
    }

    private static Task<HttpResponseMessage> Claim(HttpClient c, long shop, long req, string? executor, int? lease = null) =>
        c.PostAsJsonAsync(Url(shop, $"/delete-requests/{req}/claim"), new SellerShopDeleteClaimRequest(executor, lease));

    private static Task<HttpResponseMessage> Ket(HttpClient c, long shop, long req, string? executor, long[]? deleted = null) =>
        c.PostAsJsonAsync(Url(shop, $"/delete-requests/{req}/result"),
            new SellerShopDeleteResultRequest(deleted ?? [1, 2, 3], [], false, null, deleted ?? [1, 2, 3], true, executor));

    private static async Task<string> Loi(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString()!;

    private async Task HetLease(long shop)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand("UPDATE seller_shop_delete_requests SET claim_until = now() - interval '1 minute' WHERE shop_id = $1;", conn);
        cmd.Parameters.AddWithValue(shop);
        await cmd.ExecuteNonQueryAsync();
    }

    // ─────────────── confirmedCount ───────────────

    [PgFact]
    public async Task ConfirmedCount_DungSoSp_LuuVaTraLaiOCurrentVaPending()
    {
        var (c, shop, req) = await TaoYeuCau(3);

        Assert.Equal(3, req.ConfirmedCount);
        Assert.Null(req.ClaimedBy);
        var cur = (await c.GetFromJsonAsync<SellerShopDeleteRequestInfo>(Url(shop, "/delete-requests/current"), Web))!;
        Assert.Equal(3, cur.ConfirmedCount);
        var pend = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal(3, pend.ConfirmedCount);
    }

    [PgFact]
    public async Task ConfirmedCount_Thieu_VanTaoDuoc_KhongCoSo()
    {
        var (_, _, req) = await TaoYeuCau(null);

        Assert.Null(req.ConfirmedCount);
    }

    [PgTheory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task ConfirmedCount_SaiSo_400(int sai)
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        await c.PostAsJsonAsync(Url(shop, "/sync"), new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, true, "shop-ban", 1, [SellerShopStatuses.Live], [Sp(1), Sp(2), Sp(3)]));

        var res = await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest([1, 2, 3], 0, SellerShopDeleteModes.Manual, sai));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("confirmed-count", await Loi(res));
    }

    // ─────────────── claim ───────────────

    [PgFact]
    public async Task Claim_BenNaoDenTruocGiuCho_GiaHanDuocBangCungTen_BenKhac409_CurrentThayNguoiGiu()
    {
        var (c, shop, req) = await TaoYeuCau();

        var a = await Claim(c, shop, req.RequestId, "orders:M1", 15);
        Assert.Equal(HttpStatusCode.OK, a.StatusCode);
        var ra = (await a.Content.ReadFromJsonAsync<SellerShopDeleteClaimResponse>(Web))!;
        Assert.Equal("orders:M1", ra.Executor);
        Assert.True(ra.ClaimUntil > DateTimeOffset.UtcNow.AddMinutes(10));

        Assert.Equal(HttpStatusCode.OK, (await Claim(c, shop, req.RequestId, "orders:M1", 15)).StatusCode);   // gia hạn

        var b = await Claim(c, shop, req.RequestId, "seller-sync:abc");
        Assert.Equal(HttpStatusCode.Conflict, b.StatusCode);
        Assert.Equal(SellerShopDeleteErrors.Claimed, await Loi(b));

        var cur = (await c.GetFromJsonAsync<SellerShopDeleteRequestInfo>(Url(shop, "/delete-requests/current"), Web))!;
        Assert.Equal("pending", cur.Status);                                                   // giữ chỗ KHÔNG đổi trạng thái
        Assert.Equal("orders:M1", cur.ClaimedBy);
    }

    [PgFact]
    public async Task Claim_HetLease_BenKhacChiemLai()
    {
        var (c, shop, req) = await TaoYeuCau();
        Assert.Equal(HttpStatusCode.OK, (await Claim(c, shop, req.RequestId, "orders:M1")).StatusCode);
        await HetLease(shop);

        var b = await Claim(c, shop, req.RequestId, "seller-sync:abc");

        Assert.Equal(HttpStatusCode.OK, b.StatusCode);
        Assert.Equal("seller-sync:abc", (await b.Content.ReadFromJsonAsync<SellerShopDeleteClaimResponse>(Web))!.Executor);
    }

    [PgFact]
    public async Task Claim_KhongPending_Hoac_ThieuTen_Hoac_YeuCauLa_Loi()
    {
        var (c, shop, req) = await TaoYeuCau();
        Assert.Equal(HttpStatusCode.BadRequest, (await Claim(c, shop, req.RequestId, " ")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Claim(c, shop, req.RequestId + 12345, "orders:M1")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync(Url(shop, $"/delete-requests/{req.RequestId}"))).StatusCode);   // huỷ → không còn pending
        var res = await Claim(c, shop, req.RequestId, "orders:M1");
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("delete-request-not-pending", await Loi(res));
    }

    [PgFact]
    public async Task NhaGiuCho_ChiNhaChoCuaChinhMinh_RoiBenKhacClaimNgay()
    {
        var (c, shop, req) = await TaoYeuCau();
        await Claim(c, shop, req.RequestId, "orders:M1");
        var url = Url(shop, $"/delete-requests/{req.RequestId}/claim");

        var khac = await c.DeleteAsync(url + "?executor=seller-sync%3Aabc");               // không nhả được chỗ của bên khác
        Assert.False(JsonDocument.Parse(await khac.Content.ReadAsStringAsync()).RootElement.GetProperty("released").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await Claim(c, shop, req.RequestId, "seller-sync:abc")).StatusCode);

        var minh = await c.DeleteAsync(url + "?executor=orders%3AM1");
        Assert.True(JsonDocument.Parse(await minh.Content.ReadAsStringAsync()).RootElement.GetProperty("released").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await Claim(c, shop, req.RequestId, "seller-sync:abc")).StatusCode);   // extension claim được NGAY
        Assert.Equal(HttpStatusCode.BadRequest, (await c.DeleteAsync(url)).StatusCode);                          // thiếu executor
    }

    // ─────────────── báo kết quả có claim ───────────────

    [PgFact]
    public async Task KetQua_BenKhacDangGiu_409_VaChuaGoSp_BenGiuBaoThiNhan()
    {
        var (c, shop, req) = await TaoYeuCau();
        await Claim(c, shop, req.RequestId, "orders:M1");

        var sai = await Ket(c, shop, req.RequestId, "seller-sync:abc");
        Assert.Equal(HttpStatusCode.Conflict, sai.StatusCode);
        Assert.Equal(SellerShopDeleteErrors.Claimed, await Loi(sai));
        var thieu = await Ket(c, shop, req.RequestId, null);                                   // không khai executor khi đang bị giữ cũng không được
        Assert.Equal(HttpStatusCode.Conflict, thieu.StatusCode);
        var cur = (await c.GetFromJsonAsync<SellerShopDeleteRequestInfo>(Url(shop, "/delete-requests/current"), Web))!;
        Assert.Equal("pending", cur.Status);

        var dung = await Ket(c, shop, req.RequestId, "orders:M1");
        Assert.Equal(HttpStatusCode.OK, dung.StatusCode);
        Assert.Equal(3, (await dung.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(Web))!.Removed);
        var xong = (await c.GetFromJsonAsync<SellerShopDeleteRequestInfo>(Url(shop, "/delete-requests/current"), Web))!;
        Assert.Equal(("done", 3), (xong.Status, xong.DeletedCount ?? 0));
        Assert.Null(xong.ClaimedBy);                                                           // xong thì giải phóng giữ chỗ
    }

    [PgFact]
    public async Task KetQua_HetLease_BenKhacBaoDuoc_VaKhongClaim_ThiNhuCu()
    {
        var (c, shop, req) = await TaoYeuCau();
        await Claim(c, shop, req.RequestId, "orders:M1");
        await HetLease(shop);
        Assert.Equal(HttpStatusCode.OK, (await Ket(c, shop, req.RequestId, "seller-sync:abc")).StatusCode);

        var (c2, shop2, req2) = await TaoYeuCau();                                             // chưa ai claim → tương thích ngược (extension cũ không khai executor)
        Assert.Equal(HttpStatusCode.OK, (await Ket(c2, shop2, req2.RequestId, null)).StatusCode);
    }

    // ─────────────── luật thuần ───────────────

    [Fact]
    public void SellerShopDeleteConfirm_GoDung_VaDuocXoaTuDong()
    {
        Assert.True(SellerShopDeleteConfirm.GoDung(3, 3));
        Assert.False(SellerShopDeleteConfirm.GoDung(2, 3));
        Assert.False(SellerShopDeleteConfirm.GoDung(null, 3));
        Assert.False(SellerShopDeleteConfirm.GoDung(0, 0));
        Assert.True(SellerShopDeleteConfirm.DuocXoaTuDong(5, 5));
        Assert.True(SellerShopDeleteConfirm.DuocXoaTuDong(5, 2));                              // Hub loại bớt (còn ít hơn số gõ) vẫn được
        Assert.False(SellerShopDeleteConfirm.DuocXoaTuDong(5, 6));                             // nhiều hơn số gõ → không bao giờ xoá
        Assert.False(SellerShopDeleteConfirm.DuocXoaTuDong(null, 2));
        Assert.False(SellerShopDeleteConfirm.DuocXoaTuDong(5, 0));
    }

    [Fact]
    public void SellerShopOrdersShopRules_DangTrongVong_Mốc30Gio()
    {
        var now = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        Assert.True(SellerShopOrdersShopRules.DangTrongVong(now.AddHours(-29), now));
        Assert.False(SellerShopOrdersShopRules.DangTrongVong(now.AddHours(-31), now));
        Assert.False(SellerShopOrdersShopRules.DangTrongVong(null, now));
        Assert.False(SellerShopOrdersShopRules.DangTrongVong(now.AddHours(5), now));          // mốc tương lai xa (máy lệch giờ) không tính
    }
}
