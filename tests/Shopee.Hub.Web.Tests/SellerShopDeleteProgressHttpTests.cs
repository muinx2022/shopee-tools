using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Shopee.Core.Coordination;
using Shopee.Hub;
using static Shopee.Hub.Web.Tests.HarvestedProductsHttpTests;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// Xoá NHIỀU SP theo phần (plans/2026-12-03-xoa-nhieu-sp-qua-check-don.md, Bước 1): <c>POST delete-requests/{id}/progress</c> ghi kết quả từng lô mà yêu cầu vẫn <c>pending</c>; tự chốt khi mọi SP đã có kết quả;
/// <c>pending</c> chỉ trả SP chưa có kết quả; hạn 24 giờ gia hạn theo <c>progress_at</c>; GỘP với yêu cầu đang chờ (<c>mergeWithPending</c>). Test Postgres (<see cref="PgFactAttribute"/>) — không có Postgres thì SKIP.
/// </summary>
public sealed class SellerShopDeleteProgressHttpTests : IClassFixture<HarvestHubApp>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly HarvestHubApp _app;

    public SellerShopDeleteProgressHttpTests(HarvestHubApp app) => _app = app;

    private static long ShopMoi() => Random.Shared.NextInt64(100_000_000, 900_000_000);
    private static string Url(long shop, string tail = "") => $"{HubRoutes.SellerShops}/{shop}{tail}";
    private static SellerShopProductItem Sp(long id) => new(id, $"Áo B{id:D5}", $"B{id:D5}", "live", 99000, 99000, 5, "c" + id, null);

    /// <summary>Shop có SP 1..<paramref name="soSp"/> đang bán; yêu cầu xoá THỦ CÔNG (không cần dữ liệu đơn) cho <paramref name="ids"/> (mặc định 1..5), số gõ = số id.</summary>
    private async Task<(HttpClient C, long Shop, SellerShopDeleteRequestInfo Req)> TaoYeuCau(int soSp = 10, params long[] ids)
    {
        var c = await _app.KhachCoTokenAsync();
        var shop = ShopMoi();
        var sync = new SellerShopSyncRequest(Guid.NewGuid().ToString("N"), 0, true, "shop-ban", 1, [SellerShopStatuses.Live, SellerShopStatuses.Draft],
            Enumerable.Range(1, soSp).Select(i => (SellerShopProductItem?)Sp(i)).ToList());
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync(Url(shop, "/sync"), sync)).StatusCode);
        var dsId = ids.Length > 0 ? ids : [1, 2, 3, 4, 5];
        var res = await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest(dsId, 0, SellerShopDeleteModes.Manual, dsId.Length));
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (c, shop, (await res.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!);
    }

    private static Task<HttpResponseMessage> Tien(HttpClient c, long shop, long req, string? executor, long[]? deleted = null, long[]? notDeleted = null, long[]? attempted = null) =>
        c.PostAsJsonAsync(Url(shop, $"/delete-requests/{req}/progress"), new SellerShopDeleteProgressRequest(deleted ?? [], notDeleted ?? [], attempted ?? [], executor));

    private static Task<HttpResponseMessage> Claim(HttpClient c, long shop, long req, string executor) =>
        c.PostAsJsonAsync(Url(shop, $"/delete-requests/{req}/claim"), new SellerShopDeleteClaimRequest(executor, 15));

    private static async Task<string> Loi(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString()!;

    private static async Task<SellerShopDeleteProgressResponse> TienOk(HttpResponseMessage res)
    {
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SellerShopDeleteProgressResponse>(Web))!;
    }

    private static Task<SellerShopDeleteRequestInfo?> Cur(HttpClient c, long shop) =>
        c.GetFromJsonAsync<SellerShopDeleteRequestInfo>(Url(shop, "/delete-requests/current"), Web);

    private async Task Sql(string sql, params object[] ps)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var p in ps) cmd.Parameters.AddWithValue(p);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<SellerShopProduct>> DocHet(HttpClient c, long shop) =>
        (await c.GetFromJsonAsync<SellerShopProductsPage>(Url(shop, "/products?includeGone=true"), Web))!.Items;

    // ─────────────── progress ───────────────

    [PgFact]
    public async Task Progress_GhiOutcome_GiuPending_GoDongSp_PendingChiTraSpChuaCoKetQua_CurrentCoTienDo()
    {
        var (c, shop, req) = await TaoYeuCau();
        Assert.Equal(HttpStatusCode.OK, (await Claim(c, shop, req.RequestId, "orders:M1")).StatusCode);

        var kq = await TienOk(await Tien(c, shop, req.RequestId, "orders:M1", deleted: [1, 2], notDeleted: [3]));

        Assert.Equal("pending", kq.Status);
        Assert.Equal(2, kq.RemainingCount);
        Assert.Equal(2, kq.Removed);
        var cur = (await Cur(c, shop))!;
        Assert.Equal("pending", cur.Status);
        Assert.Equal(2, cur.DoneCount);
        Assert.Equal(2, cur.RemainingCount);
        Assert.NotNull(cur.ProgressAt);
        var pend = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal(new long[] { 4, 5 }, pend.Items.Select(i => i.ItemId).ToArray());          // 1, 2 (đã xoá) và 3 (chưa xoá) không trả lại
        Assert.Equal(5, pend.ConfirmedCount);                                                    // số đã gõ vẫn của cả yêu cầu
        var sp = await DocHet(c, shop);
        Assert.DoesNotContain(sp, p => p.ItemId is 1 or 2);                                       // dòng SP đã xoá bị gỡ ngay
        Assert.Contains(sp, p => p.ItemId == 3);
    }

    [PgFact]
    public async Task Progress_TuChotDone_KhiMoiSpCoKetQua_KhongConAttempted()
    {
        var (c, shop, req) = await TaoYeuCau();
        await Tien(c, shop, req.RequestId, null, deleted: [1, 2, 3]);

        var kq = await TienOk(await Tien(c, shop, req.RequestId, null, deleted: [4], notDeleted: [5]));

        Assert.Equal("done", kq.Status);
        Assert.Equal(0, kq.RemainingCount);
        var cur = (await Cur(c, shop))!;
        Assert.Equal("done", cur.Status);
        Assert.Equal(4, cur.DeletedCount);
        Assert.Equal(1, cur.NotDeletedCount);
        Assert.NotNull(cur.FinishedAt);
        Assert.Null(cur.ClaimedBy);
    }

    [PgFact]
    public async Task Progress_TuChotUnconfirmed_KhiConAttempted()
    {
        var (c, shop, req) = await TaoYeuCau();
        await Tien(c, shop, req.RequestId, null, deleted: [1, 2, 3]);

        var kq = await TienOk(await Tien(c, shop, req.RequestId, null, deleted: [4], attempted: [5]));

        Assert.Equal("unconfirmed", kq.Status);
        var u = (await c.GetFromJsonAsync<SellerShopDeleteUnconfirmed>(Url(shop, "/delete-requests/unconfirmed"), Web))!;
        Assert.Equal(new long[] { 5 }, u.AttemptedItemIds.ToArray());                             // đường xác nhận lại nhận đúng id attempted
    }

    [PgFact]
    public async Task Progress_KhongDeKetQuaCuoi_VaGuiLaiVoHai()
    {
        var (c, shop, req) = await TaoYeuCau();
        await Tien(c, shop, req.RequestId, null, deleted: [1], notDeleted: [2], attempted: [3]);

        var lai = await TienOk(await Tien(c, shop, req.RequestId, null, deleted: [2], notDeleted: [1], attempted: [4]));   // 1 / 2 đã có kết quả cuối ⇒ KHÔNG đổi; 3 vẫn attempted; 4 mới attempted

        Assert.Equal(1, lai.RemainingCount);                                                      // chỉ còn 5
        await Tien(c, shop, req.RequestId, null, deleted: [3]);                                   // attempted → kết quả cuối được
        var cur = (await Cur(c, shop))!;
        Assert.Equal(2, cur.DoneCount);                                                           // 1 và 3
        Assert.Equal(1, cur.RemainingCount);
    }

    [PgFact]
    public async Task Progress_BenKhongGiuCho_409_KhongGhiGi()
    {
        var (c, shop, req) = await TaoYeuCau();
        Assert.Equal(HttpStatusCode.OK, (await Claim(c, shop, req.RequestId, "seller-sync:abc")).StatusCode);

        var res = await Tien(c, shop, req.RequestId, "orders:M1", deleted: [1]);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal(SellerShopDeleteErrors.Claimed, await Loi(res));
        var cur = (await Cur(c, shop))!;
        Assert.Equal(0, cur.DoneCount);
        Assert.Contains(await DocHet(c, shop), p => p.ItemId == 1);
        Assert.Equal(HttpStatusCode.OK, (await Tien(c, shop, req.RequestId, "seller-sync:abc", deleted: [1])).StatusCode);   // chính bên giữ chỗ thì được
    }

    [PgFact]
    public async Task Progress_KhongPending_409_KhongTonTai_404_BodyXau_400()
    {
        var (c, shop, req) = await TaoYeuCau();
        Assert.Equal(HttpStatusCode.NotFound, (await Tien(c, shop, req.RequestId + 777, null, deleted: [1])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Tien(c, shop, req.RequestId, null, deleted: [1], notDeleted: [1])).StatusCode);   // ids-overlap
        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync(Url(shop, $"/delete-requests/{req.RequestId}"))).StatusCode);   // huỷ ⇒ không còn pending
        var sau = await Tien(c, shop, req.RequestId, null, deleted: [1]);
        Assert.Equal(HttpStatusCode.Conflict, sau.StatusCode);
        Assert.Equal("delete-request-not-pending", await Loi(sau));
    }

    [PgFact]
    public async Task Progress_IdNgoaiYeuCau_BiBoQua_DemLai()
    {
        var (c, shop, req) = await TaoYeuCau(10, 1, 2);
        var kq = await TienOk(await Tien(c, shop, req.RequestId, null, deleted: [1, 9]));
        Assert.Equal(1, kq.IgnoredNotInRequest);
        Assert.Equal(1, kq.RemainingCount);
        Assert.Contains(await DocHet(c, shop), p => p.ItemId == 9);                                // SP ngoài yêu cầu không bị gỡ
    }

    // ─────────────── hạn 24 giờ theo progress_at ───────────────

    [PgFact]
    public async Task Han_TinhTuLanTienDoCuoi_KhongTienDoThiTuLucTao()
    {
        var (c, shop, req) = await TaoYeuCau();
        await Tien(c, shop, req.RequestId, null, deleted: [1]);
        await Sql("UPDATE seller_shop_delete_requests SET created_at = now() - interval '30 hours', progress_at = now() - interval '2 hours' WHERE id = $1;", req.RequestId);

        var cur = (await Cur(c, shop))!;
        Assert.Equal("pending", cur.Status);                                                       // tạo 30 giờ trước nhưng tiến độ mới 2 giờ trước ⇒ còn hạn

        await Sql("UPDATE seller_shop_delete_requests SET progress_at = now() - interval '25 hours' WHERE id = $1;", req.RequestId);
        cur = (await Cur(c, shop))!;
        Assert.Equal("cancelled", cur.Status);
        Assert.Equal("hết hạn sau 24 giờ", cur.Message);
        Assert.Equal(1, cur.DoneCount);                                                            // số đã xoá vẫn hiện

        var (c2, shop2, req2) = await TaoYeuCau();
        await Sql("UPDATE seller_shop_delete_requests SET created_at = now() - interval '25 hours' WHERE id = $1;", req2.RequestId);
        Assert.Equal("cancelled", (await Cur(c2, shop2))!.Status);                                 // không tiến độ ⇒ vẫn hết hạn từ lúc tạo
    }

    // ─────────────── gộp ───────────────

    private static Task<HttpResponseMessage> Gop(HttpClient c, long shop, long[] moi, int? gado, bool merge = true) =>
        c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest(moi, 0, SellerShopDeleteModes.Manual, gado, merge));

    [PgFact]
    public async Task Gop_CuHuyDaGopVaoN_MoiCoSpMoiCongConLai_ConfirmedLaTong()
    {
        var (c, shop, req) = await TaoYeuCau(20, 1, 2, 3, 4, 5, 6);
        await Tien(c, shop, req.RequestId, null, deleted: [1, 2], notDeleted: [3]);                // còn 4, 5, 6

        var res = await Gop(c, shop, [10, 11], 5);                                                 // 2 mới + 3 còn lại = 5

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var moi = (await res.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!;
        Assert.NotEqual(req.RequestId, moi.RequestId);
        Assert.Equal(5, moi.RequestedCount);
        Assert.Equal(5, moi.ConfirmedCount);
        Assert.Equal("pending", moi.Status);
        var pend = (await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web))!;
        Assert.Equal(new long[] { 4, 5, 6, 10, 11 }, pend.Items.Select(i => i.ItemId).OrderBy(i => i).ToArray());
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand("SELECT status, message FROM seller_shop_delete_requests WHERE id = $1;", conn);
        cmd.Parameters.AddWithValue(req.RequestId);
        await using var rd = await cmd.ExecuteReaderAsync();
        Assert.True(await rd.ReadAsync());
        Assert.Equal("cancelled", rd.GetString(0));
        Assert.Equal("đã gộp vào #" + moi.RequestId, rd.GetString(1));
    }

    [PgFact]
    public async Task Gop_GoSaiTong_400_KemSoMong_YeuCauCuVanPending()
    {
        var (c, shop, req) = await TaoYeuCau(20, 1, 2, 3, 4);
        await Tien(c, shop, req.RequestId, null, deleted: [1]);                                    // còn 3

        var res = await Gop(c, shop, [10, 11], 2);                                                 // gõ 2 nhưng tổng phải là 5

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("confirmed-count", await Loi(res));
        Assert.Equal(5, JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("expected").GetInt32());
        Assert.Equal(req.RequestId, (await Cur(c, shop))!.RequestId);
        Assert.Equal("pending", (await Cur(c, shop))!.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Gop(c, shop, [10, 11], null)).StatusCode);   // gộp mà không gõ số cũng 400
    }

    [PgFact]
    public async Task Gop_TrungIdChiTinhMotLan_TranMot1000_KhongPendingThiTaoBinhThuong()
    {
        var (c, shop, _) = await TaoYeuCau(20, 1, 2, 3);
        var res = await Gop(c, shop, [3, 4], 4);                                                   // 3 trùng: tập gộp = {3, 4, 1, 2}
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(4, (await res.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!.RequestedCount);
        Assert.Equal(4, (await Cur(c, shop))!.RemainingCount);

        // Trần 1.000: 1.000 id mới + 4 còn lại > 1.000 ⇒ 400.
        var nhieu = Enumerable.Range(100, 1000).Select(i => (long)i).ToArray();
        var vuot = await Gop(c, shop, nhieu, 1004);
        Assert.Equal(HttpStatusCode.BadRequest, vuot.StatusCode);
        Assert.Equal("too-many-items", await Loi(vuot));

        // Shop chưa có pending: mergeWithPending=true vẫn tạo bình thường (tổng = số id mới).
        var (c2, shop2, _) = await TaoYeuCau(20, 1);
        await c2.DeleteAsync(Url(shop2, $"/delete-requests/{(await Cur(c2, shop2))!.RequestId}"));
        var ok = await Gop(c2, shop2, [5, 6], 2);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [PgFact]
    public async Task Gop_BenKhacDangGiuCho_409_KhongGopKhiVuaBaoTienDoThiTuDongDungTapMoi()
    {
        var (c, shop, req) = await TaoYeuCau(20, 1, 2, 3);
        Assert.Equal(HttpStatusCode.OK, (await Claim(c, shop, req.RequestId, "orders:M1")).StatusCode);

        var res = await Gop(c, shop, [10], 4);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal(SellerShopDeleteErrors.Claimed, await Loi(res));
        Assert.Equal(req.RequestId, (await Cur(c, shop))!.RequestId);
    }

    [PgFact]
    public async Task Gop_SpAttemptedCuDuocCheoSang_VanAttempted()
    {
        var (c, shop, req) = await TaoYeuCau(20, 1, 2, 3);
        await Tien(c, shop, req.RequestId, null, attempted: [1], deleted: [2]);                    // còn 3; 1 attempted

        var res = await Gop(c, shop, [10], 2);                                                     // mới 10 + còn lại 3

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var moi = (await res.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!;
        Assert.Equal(1, moi.AttemptedCount);
        Assert.Equal(2, moi.RemainingCount);
        await Tien(c, shop, moi.RequestId, null, deleted: [3, 10]);                                // hết SP chưa có kết quả ⇒ tự chốt unconfirmed (còn id 1)
        Assert.Equal("unconfirmed", (await Cur(c, shop))!.Status);
    }

    // ─────────────── thuần (không cần Postgres) ───────────────

    [Fact]
    public void Gop_Thuan_MoiTruocConLaiSau_BoTrung()
        => Assert.Equal(new long[] { 3, 4, 1, 2 }, SellerShopDeleteMerge.Gop([3, 4], [1, 2, 3]).ToArray());

    // ─────────────── opt-in autoDelete (migration 18) ───────────────

    private async Task<(HttpClient C, long Shop, SellerShopDeleteRequestInfo Req)> TaoYeuCauAuto(bool? autoDelete, params long[] ids)
    {
        var (c, shop, _) = await TaoYeuCau(10, 9);                                                  // dựng shop + SP
        await c.DeleteAsync(Url(shop, $"/delete-requests/{(await Cur(c, shop))!.RequestId}"));
        var res = await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest(ids, 0, SellerShopDeleteModes.Manual, ids.Length, false, autoDelete));
        Assert.True(res.StatusCode == HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (c, shop, (await res.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!);
    }

    [PgFact]
    public async Task AutoDelete_KhongGui_LaFalse_HetHan24Gio_ConAutoDeleteTrueThiKhongHetHan()
    {
        var (c, shop, cu) = await TaoYeuCauAuto(null, 1, 2);
        Assert.False(cu.AutoDelete);
        await Sql("UPDATE seller_shop_delete_requests SET created_at = now() - interval '48 hours' WHERE id = $1;", cu.RequestId);
        Assert.Equal("cancelled", (await Cur(c, shop))!.Status);

        var (c2, shop2, moi) = await TaoYeuCauAuto(true, 1, 2);
        Assert.True(moi.AutoDelete);
        await Sql("UPDATE seller_shop_delete_requests SET created_at = now() - interval '48 hours' WHERE id = $1;", moi.RequestId);
        var cur = (await Cur(c2, shop2))!;
        Assert.Equal("pending", cur.Status);
        Assert.True(cur.AutoDelete);
    }

    [PgFact]
    public async Task AutoDelete_ChiTrueKhiCoSoXacNhan_BodyPendingMangCo()
    {
        var (c, shop, req) = await TaoYeuCau(10, 1, 2);                                              // không autoDelete
        var pen = await c.GetFromJsonAsync<SellerShopDeletePending>(Url(shop, "/delete-requests/pending"), Web);
        Assert.False(pen!.AutoDelete);
        var (c2, shop2, auto) = await TaoYeuCauAuto(true, 3, 4);
        var pen2 = await c2.GetFromJsonAsync<SellerShopDeletePending>(Url(shop2, "/delete-requests/pending"), Web);
        Assert.True(pen2!.AutoDelete);
        Assert.Equal(auto.RequestId, pen2.RequestId);
        Assert.NotEqual(0, req.RequestId);
    }

    [PgFact]
    public async Task AutoDelete_Gop_GiuTrueChiKhiClientMoiGui()
    {
        var (c, shop, req) = await TaoYeuCauAuto(true, 1, 2, 3);
        var gopMoi = await c.PostAsJsonAsync(Url(shop, "/delete-requests"), new SellerShopDeleteCreateRequest([4], 0, SellerShopDeleteModes.Manual, 4, true, true));
        Assert.True((await gopMoi.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!.AutoDelete);

        var (c2, shop2, _) = await TaoYeuCauAuto(true, 1, 2, 3);
        var gopCu = await c2.PostAsJsonAsync(Url(shop2, "/delete-requests"), new SellerShopDeleteCreateRequest([4], 0, SellerShopDeleteModes.Manual, 4, true));   // client cũ: không gửi cờ
        Assert.False((await gopCu.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(Web))!.AutoDelete);
        Assert.NotEqual(0, req.RequestId);
    }

    [PgFact]
    public async Task PendingDeleteRequests_ChiLietKeYeuCauAutoDeleteCoSoXacNhan_BoCuVaDaHuy()
    {
        var (_, _, auto) = await TaoYeuCauAuto(true, 1, 2);
        var (_, _, cu) = await TaoYeuCau(10, 1, 2);
        var (c3, shop3, huy) = await TaoYeuCauAuto(true, 1);
        await c3.DeleteAsync(Url(shop3, $"/delete-requests/{huy.RequestId}"));

        var c = await _app.KhachCoTokenAsync();
        var ds = (await c.GetFromJsonAsync<SellerShopPendingDeleteListResponse>(HubRoutes.SellerShopPendingDeleteRequests, Web))!.Requests;

        Assert.Contains(ds, r => r.RequestId == auto.RequestId && r.AutoDelete);
        Assert.DoesNotContain(ds, r => r.RequestId == cu.RequestId);
        Assert.DoesNotContain(ds, r => r.RequestId == huy.RequestId);
        Assert.All(ds, r => Assert.True(r.AutoDelete && r.ConfirmedCount is > 0));
    }

    [PgFact]
    public async Task Migration18_ThemCotAutoDelete_MacDinhFalse_ChayLaiVoHai()
    {
        var (_, _, req) = await TaoYeuCau(10, 1);
        Assert.False(req.AutoDelete);
        Assert.Equal(1L, await Dem("SELECT count(*) FROM information_schema.columns WHERE table_name = 'seller_shop_delete_requests' AND column_name = 'auto_delete' AND is_nullable = 'NO';"));
        Assert.True(ProductDb.LatestMigrationVersion >= 18);
    }

    private async Task<long> Dem(string sql)
    {
        await using var conn = await _app.MoDbAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public void MigrationMoiNhat_ToiThieuMuoiLam()
        => Assert.True(ProductDb.LatestMigrationVersion >= 18);
}
