using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// Đồng bộ thêm SP "Vi phạm" + "Chờ duyệt" (2026-12-11) — phần KHÔNG cần Postgres: luật ghi trường vi phạm (<see cref="ProductDb.NormalizeViolation"/>), kiểm body, JSON tương thích
/// extension cũ / mới (trường lạ bị bỏ qua, thiếu trường = null), tên hiển thị loại con. Phần ghi / đếm / "gone" nằm ở <c>SellerShopsHttpTests</c> (PgFact).
/// </summary>
public sealed class SellerShopViolationTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static SellerShopProductItem It(long id, string status, string? type = null, string? kind = null, string? reason = null, DateTimeOffset? deadline = null) =>
        new(id, "Ao", "B" + id, status, null, null, null, null, null, ViolationType: type, ViolationKind: kind, ViolationReason: reason, ViolationDeadline: deadline);

    [Fact]
    public void NormalizeViolation_ChiGiuTruongChoSpViPham()
    {
        var hanh = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        var v = ProductDb.NormalizeViolation(It(1, SellerShopStatuses.Violation, "banned", "Hàng cấm", "Lý do", hanh));
        Assert.Equal(("banned", "Hàng cấm", "Lý do", (DateTimeOffset?)hanh), v);

        // Trạng thái khác (live / nháp / chờ duyệt): bỏ hết dù extension lạ gửi kèm. Ngoại lệ DUY NHẤT: live + deboosted (cờ "Hạn chế hiển thị" trên SP đang bán) — xem test riêng.
        Assert.Equal((null, null, null, null), ProductDb.NormalizeViolation(It(2, SellerShopStatuses.Live, "banned", "k", "r", hanh)));
        Assert.Equal((null, null, null, null), ProductDb.NormalizeViolation(It(2, SellerShopStatuses.Draft, "deboosted", "k", "r", hanh)));
        Assert.Equal((null, null, null, null), ProductDb.NormalizeViolation(It(3, SellerShopStatuses.Reviewing, "banned", "k", "r", hanh)));
    }

    [Fact]
    public void NormalizeViolation_SpLiveGiuCoDeboosted_CacLoaiKhacBiBo()
    {
        var hanh = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(("deboosted", "k", "Giá bất thường", (DateTimeOffset?)hanh), ProductDb.NormalizeViolation(It(1, SellerShopStatuses.Live, "deboosted", "k", "Giá bất thường", hanh)));
        Assert.Equal((null, null, null, null), ProductDb.NormalizeViolation(It(1, SellerShopStatuses.Live, "deleted", "k", "r", hanh)));
        Assert.Equal((null, null, null, null), ProductDb.NormalizeViolation(It(1, SellerShopStatuses.Live, null, "k", "r", hanh)));
    }

    [Fact]
    public void SqlUpsert_RutGonChiChoTrangThaiViPhamVaChoDuyet_GiuCoChiKhiKeepDeboostedFlags()
    {
        var rut = ProductDb.Rut("stock");
        Assert.Contains("COALESCE(EXCLUDED.stock, seller_shop_products.stock)", rut);
        Assert.Contains("'violation','reviewing'", rut);                      // live / nháp không nằm trong nhánh COALESCE: ghi đè như cũ
        Assert.DoesNotContain("'live'", rut);
        var giu = ProductDb.GiuCo("violation_reason");
        Assert.Contains("$20::boolean", giu);
        Assert.Contains("seller_shop_products.violation_type = 'deboosted'", giu);
        Assert.Contains("THEN seller_shop_products.violation_reason ELSE EXCLUDED.violation_reason", giu);
    }

    [Fact]
    public void Json_KeepDeboostedFlags_ThieuLaNull_CoThiDoc_VaKhongGhiKhiNull()
    {
        var cu = JsonSerializer.Deserialize<SellerShopSyncRequest>("""{"syncId":"s","part":0,"final":true,"items":[]}""", Web)!;
        Assert.Null(cu.KeepDeboostedFlags);
        Assert.True(JsonSerializer.Deserialize<SellerShopSyncRequest>("""{"syncId":"s","part":0,"final":true,"items":[],"keepDeboostedFlags":true}""", Web)!.KeepDeboostedFlags);
        Assert.DoesNotContain("keepDeboostedFlags", JsonSerializer.Serialize(cu, Web));   // body bản cũ y nguyên
    }

    [Fact]
    public void NormalizeViolation_LoaiConSaiDang_ThanhNull_ChuDaiBiCat()
    {
        Assert.Null(ProductDb.NormalizeViolation(It(1, "violation", "Bị khoá!")).Type);
        Assert.Null(ProductDb.NormalizeViolation(It(1, "violation", "")).Type);
        Assert.Equal("deboosted", ProductDb.NormalizeViolation(It(1, "violation", "deboosted")).Type);
        var dai = new string('x', SellerShopLimits.MaxTextLength + 50);
        Assert.Equal(SellerShopLimits.MaxTextLength, ProductDb.NormalizeViolation(It(1, "violation", "banned", reason: dai)).Reason!.Length);
        Assert.Null(ProductDb.NormalizeViolation(It(1, "violation", "banned", reason: "   ")).Reason);
    }

    [Fact]
    public void Validate_NhanTrangThaiViolationVaReviewing_VaCompleteStatusesCuaChung()
    {
        var r = new SellerShopSyncRequest("s1", 0, true, "shop", 1, ["live", "draft", "violation", "reviewing"],
            [It(1, "violation", "banned", reason: "r"), It(2, "reviewing"), It(3, "live")]);
        Assert.Null(ProductDb.ValidateSellerShopSync(r));
        // Loại con lạ KHÔNG làm cả phần bị từ chối (tương thích): chỉ bị ghi thành null.
        Assert.Null(ProductDb.ValidateSellerShopSync(r with { Items = [It(1, "violation", "Loại Lạ!")] }));
    }

    [Fact]
    public void Json_ExtensionCuKhongGuiTruongViPham_ExtensionMoiGuiDuoc()
    {
        var cu = JsonSerializer.Deserialize<SellerShopProductItem>("""{"itemId":5,"name":"a","parentSku":"B","status":"live"}""", Web)!;
        Assert.Null(cu.ViolationType);
        Assert.Null(cu.ViolationDeadline);

        var moi = JsonSerializer.Deserialize<SellerShopProductItem>(
            """{"itemId":6,"status":"violation","violationType":"banned","violationKind":"Nội dung","violationReason":"Hàng cấm","violationDeadline":"2026-12-20T00:00:00.000Z","trườngLạ":1}""", Web)!;
        Assert.Equal(("banned", "Nội dung", "Hàng cấm"), (moi.ViolationType, moi.ViolationKind, moi.ViolationReason));
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), moi.ViolationDeadline);

        // Phía đọc (Product Man): SP Hub cũ không có trường → null; Hub mới có → đủ.
        var sp = JsonSerializer.Deserialize<SellerShopProduct>("""{"itemId":6,"status":"violation","syncedAt":"2026-12-11T00:00:00Z","violationType":"deleted"}""", Web)!;
        Assert.Equal("deleted", sp.ViolationType);
        Assert.Null(sp.ViolationReason);
    }

    [Fact]
    public void TenLoaiCon_VaHangSoTrangThai()
    {
        Assert.Equal("Tạm khoá", SellerShopViolationTypes.Ten("banned"));
        Assert.Equal("Hạn chế hiển thị", SellerShopViolationTypes.Ten("deboosted"));
        Assert.Equal("Đã xoá bởi Shopee", SellerShopViolationTypes.Ten("deleted"));
        Assert.Equal("", SellerShopViolationTypes.Ten(null));
        Assert.Equal("khac", SellerShopViolationTypes.Ten("khac"));
        Assert.True(SellerShopLimits.IsValidStatus(SellerShopStatuses.Violation) && SellerShopLimits.IsValidStatus(SellerShopStatuses.Reviewing));
    }

    [Fact]
    public void Migration17_ThemBonCotViPham_SoTiepTheo()
    {
        Assert.True(ProductDb.LatestMigrationVersion >= 17);
    }
}
