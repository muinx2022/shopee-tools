using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// GĐ15 đợt 2 (R1, R2, vòng sửa 3): <see cref="SellerShopDataWarnings"/> — Hub tự tính lại cảnh báo dữ liệu đơn, HÀM THUẦN. MỌI cảnh báo đều chặn (vòng sửa 3 bỏ hẳn ngoại lệ
/// "shop bán chậm"). Mỗi ca chạy SONG SONG với bản của app (<c>LocSpKhongBanDuoc.CanhBaoDuLieuCoLoai</c>, test ở <c>LocSpKhongBanDuocTests</c>): cùng ngưỡng, cùng phân loại
/// (khoảng trống &gt; 7 ngày = <c>order-gap</c> đo bằng <c>LongestGap</c>; đơn không huỷ mới nhất giờ ≤ now cách &gt; 7 ngày = <c>stale-orders</c>; không đơn nào trong cửa sổ =
/// <c>no-orders-in-window</c>; chuyện tỉ lệ khớp = <c>low-match</c>). Năm ca probe của phản biện vòng 3 dựng bằng ĐƠN THẬT rồi tính cả đường <see cref="SellerShopSalesCalc.Tinh"/>.
/// </summary>
public sealed class SellerShopDataWarningsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 3, 0, 0, TimeSpan.Zero);
    private const int N = 30;
    private static readonly DateTimeOffset Moc = Now.AddDays(-N);

    private static SellerShopSalesResponse Tra(DateTimeOffset? from = null, DateTimeOffset? lastPush = null, SellerShopOrderGap? gap = null,
        SellerShopOrderMatch? match = null, int? window = N, List<SellerShopRef>? khac = null, bool boFrom = false, DateTimeOffset? ordersTo = null) =>
        new(1, boFrom ? null : from ?? Moc.AddDays(-10), [], ordersTo ?? Now, lastPush ?? Now.AddHours(-1), gap, match, window, null, khac);

    private static List<string> Kinds(SellerShopSalesResponse r, int n = N) => SellerShopDataWarnings.Tinh(r, n, Now).Select(w => w.Kind).ToList();

    private static readonly SellerShopOrderMatch Tot = new(100, 90, 80);

    [Fact]
    public void DuLieuTot_KhongCanhBao() => Assert.Empty(Kinds(Tra(gap: new(Now.AddDays(-12), Now.AddDays(-5)), match: Tot, khac: [])));

    // ── phủ dữ liệu ──

    [Fact]
    public void PhuDuLieu_BienDungMoc_KhongCanhBao_ChamMotTick_CanhBao()
    {
        Assert.Empty(Kinds(Tra(from: Moc.AddDays(-1), match: Tot)));
        Assert.Empty(Kinds(Tra(from: Moc, match: Tot)));
        Assert.Equal(["coverage"], Kinds(Tra(from: Moc.AddTicks(1), match: Tot)));
    }

    [Fact]
    public void ChuaCoDonNao_OrdersFromNull_LaCoverage()
    {
        var kinds = Kinds(new SellerShopSalesResponse(1, null, [], null, Now.AddHours(-1), null, new(0, 0, 0), N));
        Assert.Contains("coverage", kinds);
        Assert.DoesNotContain("no-orders-in-window", kinds);          // chưa có đơn nào là chuyện của độ phủ, không phải "không có đơn trong cửa sổ"
        Assert.DoesNotContain("stale-orders", kinds);
    }

    // ── chưa đẩy đơn ──

    [Fact]
    public void ChuaDayDon_BienDung3Ngay_KhongCanhBao_QuaMotTick_CanhBao()
    {
        Assert.Empty(Kinds(Tra(lastPush: Now.AddDays(-SellerShopDataWarnings.StalePushDays), match: Tot)));
        Assert.Equal(["stale-push"], Kinds(Tra(lastPush: Now.AddDays(-SellerShopDataWarnings.StalePushDays).AddTicks(-1), match: Tot)));
    }

    // ── khoảng trống (LongestGap > 7 ngày) ──

    [Fact]
    public void KhoangTrong_BienDung7Ngay_KhongCanhBao_QuaMotTick_OrderGap_DaiToiDauCungMotLoai()
    {
        var tu = Now.AddDays(-20);
        Assert.Empty(Kinds(Tra(gap: new(tu, tu.AddDays(SellerShopDataWarnings.OrderGapDays)), match: Tot)));
        Assert.Equal(["order-gap"], Kinds(Tra(gap: new(tu, tu.AddDays(SellerShopDataWarnings.OrderGapDays).AddTicks(1)), match: Tot)));
        Assert.Equal(["order-gap"], Kinds(Tra(gap: new(tu, tu.AddDays(14).AddTicks(1)), match: Tot)));          // > 14 ngày cũng chỉ là order-gap, KHÔNG có loại "miễn được" nào
    }

    [Fact]
    public void KhoangTrong_ChuaDayDuHubCuKhongCoTruongMoi_VanCanhBaoTuLongestGap()
    {
        // Hub cũ chỉ trả LongestGap — luật chỉ dựa vào đúng trường đó.
        var r = new SellerShopSalesResponse(1, Moc.AddDays(-10), [], Now, Now.AddHours(-1), new SellerShopOrderGap(Now.AddDays(-20), Now.AddDays(-10)), Tot, N);
        Assert.Equal(["order-gap"], Kinds(r));
    }

    [Fact]
    public void KhongCoDonNaoTrongCuaSo_LaNoOrdersInWindow_KhongKemKhoangTrongHayStale()
    {
        Assert.Equal(["no-orders-in-window"], Kinds(Tra(gap: new(Moc, Now), match: new(0, 0, 0))));
        Assert.Equal(["no-orders-in-window"], Kinds(Tra(match: new(0, 0, 0))));
        Assert.Equal(["no-orders-in-window"], Kinds(Tra(ordersTo: Now.AddDays(-50), match: new(0, 0, 0))));      // đơn mới nhất rất xa: vẫn chỉ MỘT cảnh báo
    }

    // ── stale-orders ──

    [Fact]
    public void StaleOrders_BienDung7Ngay_KhongCanhBao_QuaMotTick_CanhBao()
    {
        Assert.Empty(Kinds(Tra(ordersTo: Now.AddDays(-SellerShopDataWarnings.StaleOrdersDays), match: Tot)));
        Assert.Equal(["stale-orders"], Kinds(Tra(ordersTo: Now.AddDays(-SellerShopDataWarnings.StaleOrdersDays).AddTicks(-1), match: Tot)));
    }

    [Fact]
    public void StaleOrders_LastPushTuoiGia_VanBat_ChuaNgayVaSoNgay()
    {
        var w = Assert.Single(SellerShopDataWarnings.Tinh(Tra(ordersTo: Now.AddDays(-9), match: Tot), N, Now));
        Assert.Equal("stale-orders", w.Kind);
        Assert.Contains("9 ngày", w.Text);
    }

    [Fact]
    public void StaleOrders_HubCoDonNhungKhongDonHopLeNao_OrdersToNull_VanChan()
    {
        // OrdersFrom có (đơn tồn tại) mà OrdersTo null (không đơn nào không huỷ / giờ ≤ now): không biết máy check đơn còn chạy không.
        var r = new SellerShopSalesResponse(1, Moc.AddDays(-10), [], null, Now.AddHours(-1), null, new SellerShopOrderMatch(25, 25, 25), N);
        Assert.Equal(["stale-orders"], Kinds(r));
    }

    // ── tỉ lệ khớp ──

    [Fact]
    public void TiLeKhop_DuoiNguongVoiDuMau_LowMatch_BienDung50KhongCanhBao()
    {
        Assert.Equal(["low-match"], Kinds(Tra(match: new(40, 38, 19))));
        Assert.Empty(Kinds(Tra(match: new(40, 38, 20))));
        Assert.Equal(["low-match"], Kinds(Tra(match: new(25, 25, 12))));
    }

    [Fact]
    public void TiLeKhop_QuaItDon_LowMatch_DuHaiMuoiDonKhopHet_KhongCanhBao()
    {
        Assert.Equal(["low-match"], Kinds(Tra(match: new(10, 10, 8))));
        Assert.Equal(["low-match"], Kinds(Tra(match: new(1, 1, 0))));
        Assert.Equal(["low-match"], Kinds(Tra(match: new(2, 2, 0))));
        Assert.Empty(Kinds(Tra(match: new(SellerShopDataWarnings.MinOrdersForRatio, 20, 20))));
    }

    [Fact]
    public void TiLeKhop_KhongDonNaoKhop_TuBaDon_CanhBaoManhKemQuaIt()
    {
        Assert.Single(Kinds(Tra(match: new(SellerShopDataWarnings.MinOrdersForRatio, 20, 0))));            // ≥ 20: chỉ cảnh báo mạnh
        var ba = SellerShopDataWarnings.Tinh(Tra(match: new(3, 3, 0)), N, Now);
        Assert.Equal(2, ba.Count);                                                                              // đúng 3 đơn: mạnh + quá ít
        Assert.StartsWith("Không đơn nào khớp SP của shop này (0/3 đơn)", ba[0].Text);
        Assert.Equal(["low-match", "low-match"], ba.Select(w => w.Kind));
    }

    // ── cửa sổ lệch / ghép chung ──

    [Fact]
    public void CuaSoLech_LaCoverage_KhongTinhKhoangTrongHayTiLe() =>
        Assert.Equal(["coverage"], Kinds(Tra(window: 90, gap: new(Now.AddDays(-20), Now.AddDays(-5)), match: new(1, 1, 0))));

    [Fact]
    public void GhepChung_LaSharedOrdersShop() =>
        Assert.Equal(["shared-orders-shop"], Kinds(Tra(match: Tot, khac: [new SellerShopRef(8, "Shop B")])));

    [Fact]
    public void GhepChung_ChuaTenCaHaiShop()
    {
        var w = Assert.Single(SellerShopDataWarnings.Tinh(Tra(match: Tot, khac: [new SellerShopRef(8, "Shop B"), new SellerShopRef(9, null)]), N, Now, "Shop A"));
        Assert.Contains("Shop A", w.Text);
        Assert.Contains("Shop B", w.Text);
        Assert.Contains("shop 9", w.Text);
    }

    [Fact]
    public void GomMoiLoai_ThuTuCoDinh_VaKhongCoLoaiNaoDuocMien()
    {
        var tatCa = SellerShopDataWarnings.Tinh(Tra(from: Moc.AddDays(5), lastPush: Now.AddDays(-9), gap: new(Now.AddDays(-20), Now.AddDays(-10)), ordersTo: Now.AddDays(-9),
            match: new(40, 40, 10), khac: [new SellerShopRef(8, "B")]), N, Now);
        Assert.Equal(["coverage", "stale-push", "stale-orders", "order-gap", "low-match", "shared-orders-shop"], tatCa.Select(w => w.Kind));
        // Không còn API miễn / lọc cảnh báo: bản vòng sửa 1–2 có SellerShopDataWarnings.Chan(allow) — vòng sửa 3 bỏ hẳn.
        Assert.Null(typeof(SellerShopDataWarnings).GetMethod("Chan"));
    }

    // ═══════════════ Vòng sửa 3: năm ca probe của phản biện, dựng bằng ĐƠN THẬT (SellerShopSalesCalc.Tinh → SellerShopDataWarnings.Tinh) ═══════════════

    private static DonDeTinhBan Don(DateTimeOffset gio, bool huy = false, string sku = "B00001") =>
        new($"[{{\"name\":\"Áo thun {sku}\",\"variation\":\"M\",\"amount\":\"1\",\"image\":\"\"}}]", null, huy ? "Đã hủy" : "Hoàn thành", null, null, gio, Now.AddHours(-1));

    private static readonly SellerShopSaleCandidate[] Sp = [new(1, "Áo thun B00001", "B00001")];

    private static List<string> TuDon(int soNgay, params DonDeTinhBan[] dons) =>
        SellerShopDataWarnings.Tinh(SellerShopSalesCalc.Tinh(1, dons, Sp, Now, soNgay), soNgay, Now).Select(w => w.Kind).ToList();

    [Fact]
    public void Probe_DonGioTuongLai_KhongDuocDemVaoOrdersConsidered_VanCoLowMatchQuaIt()
    {
        // 5 đơn thật + 20 đơn giờ +0,5 ngày: nếu đếm cả đơn tương lai thì 25 đơn vượt ngưỡng "quá ít đơn" (20) và low-match biến mất.
        var dons = Enumerable.Range(0, 5).Select(i => Don(Now.AddDays(-i - 0.2)))
            .Concat(Enumerable.Range(0, 20).Select(i => Don(Now.AddDays(0.5).AddMinutes(i)))).Append(Don(Now.AddDays(-60))).ToArray();
        var r = SellerShopSalesCalc.Tinh(1, dons, Sp, Now, 30);
        Assert.Equal(new SellerShopOrderMatch(5, 5, 5), r.Match);
        Assert.Contains("low-match", SellerShopDataWarnings.Tinh(r, 30, Now).Select(w => w.Kind));
    }

    [Fact]
    public void Probe1_HaiDotDonDon_N30_28Trong30NgayTrong_Chan()
    {
        // 10 đơn ở −16, 10 đơn ở −2, 1 đơn ở −60: đoạn đầu cửa sổ → −16 và −16 → −2 đều 14 ngày (trước đây "≤ 14 → miễn được").
        var dons = Enumerable.Range(0, 10).Select(i => Don(Now.AddDays(-16).AddMinutes(i)))
            .Concat(Enumerable.Range(0, 10).Select(i => Don(Now.AddDays(-2).AddMinutes(i)))).Append(Don(Now.AddDays(-60))).ToArray();
        Assert.Equal(["order-gap"], TuDon(30, dons));
    }

    [Fact]
    public void Probe2_N180_MoiMuoiBonNgayHaiDon_Chan()
    {
        var dons = Enumerable.Range(0, 14).SelectMany(k => new[] { Don(Now.AddDays(-(14 * k + 1))), Don(Now.AddDays(-(14 * k + 1)).AddMinutes(1)) }).ToArray();
        Assert.Equal(["order-gap"], TuDon(180, dons));            // khoảng trống 14 ngày giữa các cặp đơn
    }

    [Fact]
    public void Probe3_N10_HaiMuoiDonDonTrong1Ngay_Chan()
    {
        // 20 đơn dồn trong 1 ngày cách đây 9 ngày (cửa sổ 10 ngày): đoạn cuối 9 ngày → order-gap + stale-orders. Trước đây N ≤ 14 thì long-order-gap không bao giờ bật.
        var dons = Enumerable.Range(0, 20).Select(i => Don(Now.AddDays(-9).AddMinutes(i * 10))).Append(Don(Now.AddDays(-30))).ToArray();
        var kinds = TuDon(10, dons);
        Assert.Contains("order-gap", kinds);
        Assert.Contains("stale-orders", kinds);
    }

    [Fact]
    public void Probe4_ChiConDonHuyDoVe20NgayNay_N60_Chan()
    {
        // Đơn thật dừng ở −21; từ đó chỉ còn đơn HUỶ đổ về hằng ngày. OrdersTo cũ (kể cả huỷ) = hôm nay → trước đây stale-orders im lặng.
        var dons = Enumerable.Range(21, 60).Select(d => Don(Now.AddDays(-d))).Concat(Enumerable.Range(0, 21).Select(d => Don(Now.AddDays(-d).AddHours(-1), huy: true))).ToArray();
        var r = SellerShopSalesCalc.Tinh(1, dons, Sp, Now, 60);
        Assert.Equal(Now.AddDays(-21), r.OrdersTo);                                   // đơn KHÔNG huỷ mới nhất
        Assert.Equal(["stale-orders", "order-gap"], SellerShopDataWarnings.Tinh(r, 60, Now).Select(w => w.Kind));
    }

    [Fact]
    public void Probe5_CoMotDonGioTuongLai_Chan()
    {
        // Đơn thật dừng ở −20 (2 đơn/ngày), thêm MỘT đơn giờ +30 ngày: OrdersTo không được nhảy sang +30.
        var dons = Enumerable.Range(20, 40).SelectMany(d => new[] { Don(Now.AddDays(-d)), Don(Now.AddDays(-d).AddHours(1)) }).Append(Don(Now.AddDays(30))).ToArray();
        var r = SellerShopSalesCalc.Tinh(1, dons, Sp, Now, 30);
        Assert.Equal(Now.AddDays(-20).AddHours(1), r.OrdersTo);
        var kinds = SellerShopDataWarnings.Tinh(r, 30, Now).Select(w => w.Kind).ToList();
        Assert.Contains("stale-orders", kinds);
        Assert.Contains("order-gap", kinds);
    }

    [Fact]
    public void DuLieuKhoeThat_DonDeuMoiNgay_KhongCanhBao()
    {
        // Đối chứng: 2 đơn mỗi ngày trong 40 ngày, vừa đẩy → không cảnh báo nào (các ca probe trên không phải do luật quá chặt).
        var dons = Enumerable.Range(0, 40).SelectMany(d => new[] { Don(Now.AddDays(-d - 0.2)), Don(Now.AddDays(-d - 0.6)) }).ToArray();
        Assert.Empty(TuDon(30, dons));
    }
}
