using Shopee.Core.Coordination;
using Shopee.Core.MassUpload;

namespace Shopee.Core.Tests.MassUpload;

/// <summary>
/// GĐ15: luật lọc "SP đang hoạt động không bán được trong N ngày" (<see cref="LocSpKhongBanDuoc"/>) và gợi ý ghép shop check đơn
/// (<see cref="GoiYShopCheckDon"/>) — hàm thuần. Ma trận ca: biên ĐÚNG N ngày (ngày về app và mốc bán), <c>lastSoldAt</c> null, ngày về app null,
/// <c>noSku</c>, SP đã mất, trạng thái khác "Đang hoạt động", không có số liệu bán, có đơn mà không rõ giờ. Tuổi SP = <c>FirstSeenAt</c> (ngày về app),
/// KHÔNG phải <c>CreatedAt</c> của Shopee (user chốt 2026-11-26).
/// </summary>
public sealed class LocSpKhongBanDuocTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 3, 0, 0, TimeSpan.Zero);
    private const int N = 30;
    private static readonly DateTimeOffset Moc = Now.AddDays(-N);

    /// <summary><paramref name="veApp"/> = <c>FirstSeenAt</c> (Hub thấy lần đầu); <paramref name="shopeeCreated"/> = <c>CreatedAt</c> (ngày tạo trên Shopee) — luật lọc KHÔNG dùng.</summary>
    private static SellerShopProduct P(long id, string status = "live", DateTimeOffset? veApp = null, DateTimeOffset? shopeeCreated = null,
        bool gone = false) =>
        new(id, "SP " + id, "B" + id, status, null, null, null, null, null, Now, gone ? Now : null, shopeeCreated, null, veApp);

    private static SellerShopSaleItem Ban(long id, DateTimeOffset? last = null, int count = 0, bool noSku = false) => new(id, last, count, noSku);

    private static bool Ra(SellerShopProduct p, SellerShopSaleItem? ban, int n = N) => LocSpKhongBanDuoc.KhongBanDuoc(p, ban, n, Now);

    private static readonly DateTimeOffset Cu = Now.AddDays(-100);

    // ─────────────── KhongBanDuoc: từng điều kiện ───────────────

    [Fact]
    public void DuDieuKien_DangHoatDong_DangDuLau_ChuaCoDon_ThiRa() => Assert.True(Ra(P(1, veApp: Cu), Ban(1)));

    [Fact]
    public void BienNgayVeApp_DungNNgay_VaoLoc_ChuaDuNNgay_KhongVao()
    {
        Assert.True(Ra(P(1, veApp: Moc), Ban(1)));                        // đúng N ngày: ≤ mốc → vào
        Assert.True(Ra(P(1, veApp: Moc.AddTicks(-1)), Ban(1)));
        Assert.False(Ra(P(1, veApp: Moc.AddTicks(1)), Ban(1)));          // chưa đủ N ngày
        Assert.False(Ra(P(1, veApp: Now), Ban(1)));
    }

    [Fact]
    public void BienMocBan_DungNNgayThiCoBan_KhongLoc_CuHonNThiLoc()
    {
        Assert.False(Ra(P(1, veApp: Cu), Ban(1, Moc, 1)));                // bán đúng N ngày trước: KHÔNG < mốc → còn tính là có bán
        Assert.False(Ra(P(1, veApp: Cu), Ban(1, Moc.AddTicks(1), 1)));
        Assert.True(Ra(P(1, veApp: Cu), Ban(1, Moc.AddTicks(-1), 1)));   // cũ hơn mốc: không bán được trong N ngày
        Assert.False(Ra(P(1, veApp: Cu), Ban(1, Now, 5)));
    }

    [Fact]
    public void LastSoldNull_LaChuaTungCoDon_ThiRa() => Assert.True(Ra(P(1, veApp: Cu), Ban(1, null, 0)));

    [Fact]
    public void TuoiSp_ChiTinhTheoFirstSeen_CreatedAtKhongDuocDung()
    {
        Assert.False(Ra(P(1, veApp: Now, shopeeCreated: Cu), Ban(1)));    // CreatedAt rất cũ nhưng mới về app → KHÔNG lọc ra
        Assert.True(Ra(P(1, veApp: Cu, shopeeCreated: Now), Ban(1)));     // CreatedAt mới nhưng về app đã lâu → lọc ra
        Assert.True(Ra(P(1, veApp: Cu, shopeeCreated: null), Ban(1)));
        Assert.False(Ra(P(1, veApp: null, shopeeCreated: Cu), Ban(1)));   // không biết ngày về app → không lọc ra dù CreatedAt cũ
        Assert.Equal(Cu, LocSpKhongBanDuoc.NgayVeApp(P(1, veApp: Cu, shopeeCreated: Now)));
        Assert.Null(LocSpKhongBanDuoc.NgayVeApp(P(1, veApp: null, shopeeCreated: Cu)));
    }

    [Fact]
    public void NgayVeAppNull_KhongBietTuoi_KhongLocRa() => Assert.False(Ra(P(1), Ban(1)));

    [Fact]
    public void CoDonNhungKhongRoGio_KhongLocRa_KhongPhaiChuaTungCoDon()
    {
        Assert.False(Ra(P(1, veApp: Cu), Ban(1, null, 3)));                  // có đơn nhưng Hub thiếu giờ → không biết bán khi nào
        Assert.True(LocSpKhongBanDuoc.CoDonKhongRoGio(Ban(1, null, 3)));
        Assert.False(LocSpKhongBanDuoc.CoDonKhongRoGio(Ban(1, null, 0)));    // chưa có đơn nào: khác
        Assert.False(LocSpKhongBanDuoc.CoDonKhongRoGio(Ban(1, Now, 3)));
        Assert.False(LocSpKhongBanDuoc.CoDonKhongRoGio(Ban(1, null, 0, noSku: true)));
        Assert.False(LocSpKhongBanDuoc.CoDonKhongRoGio(null));
    }

    [Fact]
    public void NoSku_KhongLocRa() => Assert.False(Ra(P(1, veApp: Cu), Ban(1, null, 0, noSku: true)));

    [Fact]
    public void KhongCoDongSoLieuBan_KhongLocRa() => Assert.False(Ra(P(1, veApp: Cu), null));

    [Fact]
    public void SpDaMat_KhongLocRa() => Assert.False(Ra(P(1, veApp: Cu, gone: true), Ban(1)));

    [Theory]
    [InlineData("draft")]
    [InlineData("banned")]
    [InlineData("")]
    public void TrangThaiKhacDangHoatDong_KhongLocRa(string status) => Assert.False(Ra(P(1, status, veApp: Cu), Ban(1)));

    // ─────────────── Loc: tổng hợp + đếm ───────────────

    [Fact]
    public void Loc_DemMauSo_KhongSku_VaChiTraSpThoaDu()
    {
        var sp = new[]
        {
            P(1, veApp: Cu),                       // ra
            P(2, veApp: Cu),                       // bán gần đây → không
            P(3, veApp: Cu),                       // noSku
            P(4, "draft", veApp: Cu),              // không đang hoạt động: ngoài mẫu số
            P(5, veApp: Cu, gone: true),           // đã mất: ngoài mẫu số
            P(6, veApp: Now),                      // quá mới
            P(7, veApp: Cu),                       // ra (bán cũ hơn mốc)
            P(8, veApp: Cu),                       // không có dòng số liệu → không ra
            P(9, veApp: Cu),                         // có đơn nhưng không rõ giờ → không ra, đếm riêng
        };
        var ban = new Dictionary<long, SellerShopSaleItem>
        {
            [1] = Ban(1), [2] = Ban(2, Now.AddDays(-2), 4), [3] = Ban(3, null, 0, true), [4] = Ban(4), [5] = Ban(5), [6] = Ban(6),
            [7] = Ban(7, Now.AddDays(-45), 1), [9] = Ban(9, null, 2),
        };

        var r = LocSpKhongBanDuoc.Loc(sp, ban, N, Now);

        Assert.Equal([1L, 7], r.KhongBanDuoc.Select(p => p.ItemId));
        Assert.Equal(7, r.DangHoatDong);          // 1, 2, 3, 6, 7, 8, 9
        Assert.Equal(1, r.KhongCoSku);
        Assert.Equal(1, r.CoDonKhongRoGio);
    }

    [Fact]
    public void Loc_SoNgayKhacNhau_ChoKetQuaKhacNhau()
    {
        var sp = new[] { P(1, veApp: Now.AddDays(-100)) };
        var ban = new Dictionary<long, SellerShopSaleItem> { [1] = Ban(1, Now.AddDays(-50), 2) };

        Assert.Single(LocSpKhongBanDuoc.Loc(sp, ban, 30, Now).KhongBanDuoc);     // 50 ngày trước > 30
        Assert.Empty(LocSpKhongBanDuoc.Loc(sp, ban, 60, Now).KhongBanDuoc);      // 50 ngày trước < 60
        Assert.Empty(LocSpKhongBanDuoc.Loc(sp, ban, 120, Now).KhongBanDuoc);     // SP mới hơn 120 ngày
    }

    [Fact]
    public void Loc_RongHoacChuaGhep_KhongLoiKhongRa()
    {
        var r = LocSpKhongBanDuoc.Loc([], new Dictionary<long, SellerShopSaleItem>(), N, Now);
        Assert.Empty(r.KhongBanDuoc);
        Assert.Equal((0, 0), (r.DangHoatDong, r.KhongCoSku));
        Assert.Empty(LocSpKhongBanDuoc.Loc([P(1, veApp: Cu)], new Dictionary<long, SellerShopSaleItem>(), N, Now).KhongBanDuoc);
    }

    // ─────────────── số ngày ───────────────

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 90)]
    [InlineData(6, 180)]
    public void MotThang_Bang30Ngay(int thang, int ngay) => Assert.Equal(ngay, LocSpKhongBanDuoc.NgayTuThang(thang));

    [Theory]
    [InlineData("1", 1)]
    [InlineData("3650", 3650)]
    [InlineData(" 90 ", 90)]
    [InlineData("0", null)]
    [InlineData("3651", null)]
    [InlineData("-5", null)]
    [InlineData("1,5", null)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("99999999999", null)]
    public void DocSoNgay_BienVaRac(string? text, int? mong) => Assert.Equal(mong, LocSpKhongBanDuoc.DocSoNgay(text));

    // ─────────────── cảnh báo phủ dữ liệu ───────────────

    [Fact]
    public void CanhBao_ChuaCoDon_NoiRoChuaCoDonNaoTrenHub() =>
        Assert.Contains("chưa có đơn nào trên Hub", LocSpKhongBanDuoc.CanhBaoPhuDuLieu(null, N, Now));

    [Fact]
    public void CanhBao_DonMoiCoTuSauMoc_NoiNgayBatDau()
    {
        var tu = Moc.AddDays(5);
        var text = LocSpKhongBanDuoc.CanhBaoPhuDuLieu(tu, N, Now);
        Assert.Contains("mới có từ " + tu.ToLocalTime().ToString("dd/MM/yyyy"), text);
    }

    [Fact]
    public void CanhBao_DonCoTuTruocMoc_HoacDungMoc_KhongCanhBao()
    {
        Assert.Null(LocSpKhongBanDuoc.CanhBaoPhuDuLieu(Moc.AddDays(-1), N, Now));
        Assert.Null(LocSpKhongBanDuoc.CanhBaoPhuDuLieu(Moc, N, Now));              // đúng mốc: phủ đủ
        Assert.NotNull(LocSpKhongBanDuoc.CanhBaoPhuDuLieu(Moc.AddTicks(1), N, Now));
    }

    // ─────────────── CanhBaoDuLieu: gom mọi cảnh báo ───────────────

    private static SellerShopSalesResponse Tra(DateTimeOffset? from = null, DateTimeOffset? lastPush = null, SellerShopOrderGap? gap = null,
        SellerShopOrderMatch? match = null, int? window = N, string? username = null, List<SellerShopRef>? khac = null, DateTimeOffset? ordersTo = null) =>
        new(1, from ?? Moc.AddDays(-10), [], ordersTo ?? Now, lastPush ?? Now.AddHours(-1), gap, match, window, username, khac);

    private static IReadOnlyList<string> CB(SellerShopSalesResponse r, int n = N, string? ten = null) => LocSpKhongBanDuoc.CanhBaoDuLieu(r, n, Now, ten);

    [Fact]
    public void CanhBaoDuLieu_DuLieuTot_KhongCanhBao() =>
        Assert.Empty(CB(Tra(gap: new(Now.AddDays(-12), Now.AddDays(-5)), match: new(100, 90, 80), khac: [])));

    [Fact]
    public void CanhBaoDuLieu_ChuaDayDonQua3Ngay_NoiNgayCuoi_BienDung3NgayKhong()
    {
        var cuoi = Now.AddDays(-4);
        Assert.Equal([$"Shop check đơn chưa đẩy đơn lên Hub từ {cuoi.ToLocalTime():dd/MM/yyyy} — SP lọc ra có thể đã bán sau ngày đó."], CB(Tra(lastPush: cuoi)));

        Assert.Empty(CB(Tra(lastPush: Now.AddDays(-LocSpKhongBanDuoc.NguongNgayChuaDayDon))));          // đúng 3 ngày: chưa cảnh báo
        Assert.Single(CB(Tra(lastPush: Now.AddDays(-LocSpKhongBanDuoc.NguongNgayChuaDayDon).AddTicks(-1))));
    }

    [Fact]
    public void CanhBaoDuLieu_KhoangTrongDonQua7Ngay_NoiTuDenKemNam_BienDung7NgayKhong()
    {
        var tu = Now.AddDays(-20);
        var den = Now.AddDays(-10);
        Assert.Equal([$"Từ {tu.ToLocalTime():dd/MM/yyyy} đến {den.ToLocalTime():dd/MM/yyyy} không có đơn nào trên Hub — có thể app check đơn đã ngừng chạy."],
            CB(Tra(gap: new(tu, den), match: new(30, 30, 30))));

        Assert.Empty(CB(Tra(gap: new(tu, tu.AddDays(LocSpKhongBanDuoc.NguongNgayKhoangTrongDon)), match: new(30, 30, 30))));
        Assert.Single(CB(Tra(gap: new(tu, tu.AddDays(LocSpKhongBanDuoc.NguongNgayKhoangTrongDon).AddTicks(1)), match: new(30, 30, 30))));
    }

    // ── C: tỉ lệ khớp / quá ít đơn / không đơn nào khớp ──

    [Fact]
    public void TiLeKhop_DuoiNguong_VoiDuMau_NoiPhanTramVaXY_BienDung50KhongCanhBao()
    {
        Assert.Equal(["Chỉ 47% đơn của shop check đơn khớp SP của shop này (19/40 đơn) — có thể ghép nhầm shop."], CB(Tra(match: new(40, 38, 19))));    // 47,5%
        Assert.Empty(CB(Tra(match: new(40, 38, 20))));                                                                                              // đúng 50%
        Assert.Single(CB(Tra(match: new(25, 25, 12))));                                                                                              // 48%
    }

    [Fact]
    public void TiLeKhop_QuaItDon_DuoiMauToiThieu_CanhBaoQuaIt_KhongNoiPhanTram()
    {
        Assert.Equal(["Chỉ có 10 đơn trong 30 ngày — quá ít để xác nhận đã ghép đúng shop."], CB(Tra(match: new(10, 10, 8))));
        Assert.Equal(["Chỉ có 1 đơn trong 30 ngày — quá ít để xác nhận đã ghép đúng shop."], CB(Tra(match: new(1, 1, 0))));         // dưới 3 đơn: 0 khớp chưa kết luận mạnh
        Assert.Equal(["Chỉ có 2 đơn trong 30 ngày — quá ít để xác nhận đã ghép đúng shop."], CB(Tra(match: new(2, 2, 0))));
        Assert.Empty(CB(Tra(match: new(LocSpKhongBanDuoc.ToiThieuDonDeXetTiLeKhop, 20, 20))));                                       // đủ 20 đơn, khớp hết
    }

    [Fact]
    public void TiLeKhop_KhongDonNaoKhop_TuBaDon_CanhBaoManh_KemQuaItNeuDuoi20()
    {
        var manh = "Không đơn nào khớp SP của shop này (0/";
        Assert.StartsWith(manh, Assert.Single(CB(Tra(match: new(LocSpKhongBanDuoc.ToiThieuDonDeXetTiLeKhop, 20, 0)))));                // ≥ 20: chỉ cảnh báo mạnh (thay cho cảnh báo %)
        var ba = CB(Tra(match: new(LocSpKhongBanDuoc.NguongDonKhongKhopChacChanGhepNham, 3, 0)));
        Assert.Equal(2, ba.Count);                                                                                                      // đúng 3 đơn: mạnh + quá ít
        Assert.StartsWith(manh, ba[0]);
        Assert.Equal("Không đơn nào khớp SP của shop này (0/3 đơn) — gần như chắc ghép nhầm shop.", ba[0]);
        Assert.StartsWith("Chỉ có 3 đơn", ba[1]);
        Assert.DoesNotContain(CB(Tra(match: new(19, 19, 1))), w => w.StartsWith(manh));                                                  // có 1 đơn khớp: không phải "không đơn nào"
    }

    // ── D: không có đơn nào trong cả cửa sổ ──

    [Fact]
    public void KhongCoDonNaoTrongCuaSo_HubCoDonTruocDo_CanhBao_KeCaCuaSoNho_KhongKemKhoangTrong()
    {
        var gap = new SellerShopOrderGap(Now.AddDays(-30), Now);
        var ds = CB(Tra(gap: gap, match: new(0, 0, 0)));
        Assert.Equal(["Không có đơn nào trong 30 ngày gần nhất — kiểm tra app check đơn còn chạy không."], ds);      // không lặp thêm cảnh báo khoảng trống

        // Cửa sổ 5 ngày: khoảng trống tối đa 5 ngày, không bao giờ > 7 — chỉ cảnh báo D bắt được ca này.
        var nho = CB(Tra(gap: new(Now.AddDays(-5), Now), match: new(0, 0, 0), window: 5), 5);
        Assert.Equal(["Không có đơn nào trong 5 ngày gần nhất — kiểm tra app check đơn còn chạy không."], nho);
    }

    [Fact]
    public void KhongCoDonNaoTrongCuaSo_NhungHubChuaCoDonNaoCaHai_ChiCanhBaoPhu() =>
        Assert.Equal(["Shop check đơn chưa có đơn nào trên Hub — mọi SP đều hiện là không bán được."],
            CB(new SellerShopSalesResponse(1, null, [], null, null, null, new SellerShopOrderMatch(0, 0, 0), N)));

    // ── F: cửa sổ lệch ──

    [Fact]
    public void CuaSoLech_KhongImLang_CanhBaoChuaKiemDuoc_VaKhongDungGapMatchCuaCuaSoKhac()
    {
        var gap = new SellerShopOrderGap(Now.AddDays(-20), Now);
        var match = new SellerShopOrderMatch(100, 100, 0);
        Assert.Equal(["Chưa kiểm được khoảng trống đơn / tỉ lệ khớp cho 30 ngày (số liệu Hub tính cho 60 ngày)."], CB(Tra(gap: gap, match: match, window: 60)));
        Assert.Equal(["Chưa kiểm được khoảng trống đơn / tỉ lệ khớp cho 30 ngày (số liệu Hub tính cho khoảng không rõ)."], CB(Tra(gap: gap, match: match, window: null)));
        Assert.Equal(2, CB(Tra(gap: gap, match: match, window: N)).Count);                                      // đúng cửa sổ: khoảng trống + mạnh (0 khớp)
    }

    // ── B: nhiều shop bán chung một shop check đơn ──

    [Fact]
    public void NhieuShopBanChungMotShopCheckDon_CanhBaoKemTenTatCa()
    {
        var khac = new List<SellerShopRef> { new(2, "Shop Hai"), new(3, null) };

        Assert.Equal(["Shop check đơn cd1 đang ghép với 3 shop bán (Shop Một, Shop Hai, shop 3) — có thể ghép nhầm."],
            CB(Tra(username: "cd1", khac: khac), ten: "Shop Một"));
        Assert.Equal(["Shop check đơn id 1 đang ghép với 2 shop bán (shop đang xem, Shop Hai) — có thể ghép nhầm."],
            CB(Tra(khac: [new(2, "Shop Hai")])));
        Assert.Empty(CB(Tra(khac: [])));
        Assert.Empty(CB(Tra(khac: null)));
    }

    [Fact]
    public void GomMoiCanhBao_ThuTu_PhuDayDonKhoangTrongTiLeGhepChung()
    {
        var ds = CB(Tra(from: Moc.AddDays(5), lastPush: Now.AddDays(-9), gap: new(Now.AddDays(-9), Now), match: new(50, 50, 5),
            username: "u", khac: [new(2, "B")]), ten: "A");

        Assert.Equal(5, ds.Count);
        Assert.StartsWith("Đơn của shop này mới có từ", ds[0]);
        Assert.StartsWith("Shop check đơn chưa đẩy đơn", ds[1]);
        Assert.StartsWith("Từ ", ds[2]);
        Assert.StartsWith("Chỉ 10% đơn", ds[3]);
        Assert.Contains("(5/50 đơn)", ds[3]);
        Assert.StartsWith("Shop check đơn u đang ghép với 2 shop bán", ds[4]);
    }

    [Fact]
    public void CanhBaoDuLieu_ChuaCoDon_ChiCanhBaoPhu() =>
        Assert.Equal(["Shop check đơn chưa có đơn nào trên Hub — mọi SP đều hiện là không bán được."],
            CB(new SellerShopSalesResponse(1, null, [], null, null, null, null, N)));

    // ── H ──

    [Fact]
    public void NgayToiDa_LaTranCuaHub_MotNguon() =>
        Assert.Equal(SellerShopLimits.MaxSalesWindowDays, LocSpKhongBanDuoc.NgayToiDa);

    [Fact]
    public void SpTenKhongChuaDungSku_KhongLocRa_DemRieng()
    {
        var ban = new Dictionary<long, SellerShopSaleItem>
        {
            [1] = new(1, null, 0), [2] = new(2, null, 0, NameSkuMismatch: true), [3] = new(3, null, 0, NoSku: true),
        };
        var sp = new[] { P(1, veApp: Cu), P(2, veApp: Cu), P(3, veApp: Cu) };

        var r = LocSpKhongBanDuoc.Loc(sp, ban, N, Now);

        Assert.Equal([1L], r.KhongBanDuoc.Select(p => p.ItemId));
        Assert.Equal((3, 1, 1), (r.DangHoatDong, r.KhongCoSku, r.TenKhongChuaDungSku));
        Assert.False(Ra(P(2, veApp: Cu), ban[2]));
    }

    // ─────────────── GĐ15 đợt 2: cảnh báo có loại (ngoại lệ "shop bán chậm" của yêu cầu xoá) ───────────────

    // ── Vòng sửa 3 (T1–T3): bỏ hẳn ngoại lệ "shop bán chậm"; khoảng trống quay về LongestGap > 7 ngày; stale-orders từ đơn KHÔNG huỷ mới nhất giờ ≤ now ──
    // Song song với SellerShopDataWarningsTests của Hub (ở đó dựng đơn thật rồi tính). Ở đây đầu vào là phản hồi Hub đúng như Hub tính ra cho từng ca probe.

    private static readonly SellerShopOrderMatch Tot = new(100, 90, 80);

    [Fact]
    public void T_Probe1_HaiDotDonDon_N30_28Trong30NgayTrong_ChanBangOrderGap()
    {
        // 10 đơn ở −16, 10 đơn ở −2, 1 đơn ở −60: đầu cửa sổ (−30) → −16 = 14 ngày; −16 → −2 = 14 ngày. Trước đây miễn được vì mỗi đoạn ≤ 14.
        var r = Tra(gap: new(Now.AddDays(-30), Now.AddDays(-16)), match: new(20, 20, 20), from: Now.AddDays(-60), ordersTo: Now.AddDays(-2));
        var co = Assert.Single(CL(r));
        Assert.Equal(LoaiCanhBaoDuLieu.KhoangTrongDon, co.Loai);
    }

    [Fact]
    public void T_Probe2_N180_MoiHaiMuoiBonNgayHaiDon_ChanBangOrderGap()
    {
        var r = Tra(gap: new(Now.AddDays(-30), Now.AddDays(-16)), match: Tot, from: Now.AddDays(-200), ordersTo: Now.AddDays(-2), window: 180);   // khoảng trống dài nhất 14 ngày
        Assert.Equal(LoaiCanhBaoDuLieu.KhoangTrongDon, Assert.Single(CL(r, 180)).Loai);
    }

    [Fact]
    public void T_Probe3_N10_HaiMuoiDonDonTrong1Ngay_ChanKhiKhoangTrongTren7Ngay()
    {
        // 20 đơn dồn ở −9 trong cửa sổ 10 ngày: đoạn cuối −9 → bây giờ = 9 ngày > 7 (trước đây N ≤ 14 thì long-order-gap không bao giờ bật).
        var r = Tra(gap: new(Now.AddDays(-9), Now), match: new(20, 20, 20), from: Now.AddDays(-20), ordersTo: Now.AddDays(-9), window: 10);
        var kinds = CL(r, 10).Select(c => c.Loai).ToList();
        Assert.Contains(LoaiCanhBaoDuLieu.KhoangTrongDon, kinds);
        Assert.Contains(LoaiCanhBaoDuLieu.DonMoiNhatQuaCu, kinds);
    }

    [Fact]
    public void T_Probe4_ChiConDonHuyDoVe20NgayNay_OrdersToTuDonKhongHuy_ChanVoiDonMoiNhatQuaCu()
    {
        // N = 60: đơn KHÔNG huỷ cuối cùng ở −21 (từ đó chỉ có đơn huỷ). Hub đặt OrdersTo = đơn không huỷ mới nhất = −21; LongestGap = −21 → bây giờ = 21 ngày.
        var r = Tra(gap: new(Now.AddDays(-21), Now), match: Tot, from: Now.AddDays(-90), ordersTo: Now.AddDays(-21), window: 60);
        var kinds = CL(r, 60).Select(c => c.Loai).ToList();
        Assert.Contains(LoaiCanhBaoDuLieu.DonMoiNhatQuaCu, kinds);
        Assert.Contains(LoaiCanhBaoDuLieu.KhoangTrongDon, kinds);
    }

    [Fact]
    public void T_Probe5_CoMotDonGioTuongLai_OrdersToBoQuaDonDo_ChanVoiDonMoiNhatQuaCu()
    {
        // Đơn thật cuối cùng ở −20, thêm một đơn giờ +30 ngày: Hub bỏ đơn tương lai nên OrdersTo = −20 (không phải +30).
        var r = Tra(gap: new(Now.AddDays(-20), Now), match: Tot, from: Now.AddDays(-90), ordersTo: Now.AddDays(-20));
        var kinds = CL(r).Select(c => c.Loai).ToList();
        Assert.Contains(LoaiCanhBaoDuLieu.DonMoiNhatQuaCu, kinds);
        Assert.Contains(LoaiCanhBaoDuLieu.KhoangTrongDon, kinds);
    }

    [Fact]
    public void T_KhongCoDonHopLeNaoDuDaCoDon_OrdersToNull_LaDonMoiNhatQuaCu()
    {
        // Hub có đơn (OrdersFrom) mà không đơn nào không huỷ / giờ ≤ now (OrdersTo null) → không biết máy check đơn còn chạy không → chặn.
        var r = new SellerShopSalesResponse(1, Moc.AddDays(-10), [], null, Now.AddHours(-1), null, new SellerShopOrderMatch(25, 25, 25), N);
        Assert.Equal(LoaiCanhBaoDuLieu.DonMoiNhatQuaCu, Assert.Single(CL(r)).Loai);
    }

    [Fact]
    public void T_DonMoiNhatQuaCu_BienDung7Ngay_KhongCanhBao_QuaMotTick_CanhBao()
    {
        Assert.Empty(CL(Tra(ordersTo: Now.AddDays(-LocSpKhongBanDuoc.NguongNgayDonMoiNhatQuaCu), match: Tot)));
        Assert.Equal(LoaiCanhBaoDuLieu.DonMoiNhatQuaCu,
            Assert.Single(CL(Tra(ordersTo: Now.AddDays(-LocSpKhongBanDuoc.NguongNgayDonMoiNhatQuaCu).AddTicks(-1), match: Tot))).Loai);
    }

    [Fact]
    public void T_KhoangTrong_BienDung7Ngay_KhongCanhBao_QuaMotTick_CanhBao_MocLaLongestGap()
    {
        var tu = Now.AddDays(-25);
        Assert.Empty(CL(Tra(gap: new(tu, tu.AddDays(7)), match: Tot)));
        Assert.Equal(LoaiCanhBaoDuLieu.KhoangTrongDon, Assert.Single(CL(Tra(gap: new(tu, tu.AddDays(7).AddTicks(1)), match: Tot))).Loai);
        Assert.Equal(LoaiCanhBaoDuLieu.KhoangTrongDon, Assert.Single(CL(Tra(gap: new(tu, tu.AddDays(30)), match: Tot))).Loai);        // dài tới đâu cũng chỉ là MỘT loại, đều chặn
    }

    [Fact]
    public void T_HubCuKhongCoOrdersToHopLe_VanCoCanhBaoKhoangTrongTuLongestGap()
    {
        // "App mới + Hub cũ": Hub cũ chỉ trả LongestGap (không có trường nào của vòng sửa 2) — cảnh báo khoảng trống phải còn như trước GĐ15 đợt 2.
        var hubCu = new SellerShopSalesResponse(1, Moc.AddDays(-10), [], Now, Now.AddHours(-1), new SellerShopOrderGap(Now.AddDays(-20), Now.AddDays(-10)), Tot, N);
        Assert.Equal(["Từ " + Now.AddDays(-20).ToLocalTime().ToString("dd/MM/yyyy") + " đến " + Now.AddDays(-10).ToLocalTime().ToString("dd/MM/yyyy") +
                      " không có đơn nào trên Hub — có thể app check đơn đã ngừng chạy."], CB(hubCu));
    }

    [Fact]
    public void T_KhongCoDonTrongCuaSo_KhongChongThemDonMoiNhatQuaCu() =>
        Assert.Equal(LoaiCanhBaoDuLieu.KhongCoDonTrongCuaSo, Assert.Single(CL(Tra(ordersTo: Now.AddDays(-50), match: new(0, 0, 0)))).Loai);

    private static IReadOnlyList<CanhBaoDuLieuMuc> CL(SellerShopSalesResponse r, int n = N) => LocSpKhongBanDuoc.CanhBaoDuLieuCoLoai(r, n, Now, "Shop A");

    [Fact]
    public void CanhBaoCoLoai_CungChuVaThuTuVoiCanhBaoDuLieu_MoiLoaiDungMotCho()
    {
        // Gom đủ mọi loại cùng lúc: độ phủ, chưa đẩy đơn, khoảng trống, tỉ lệ khớp thấp, ghép chung.
        var r = Tra(from: Moc.AddDays(5), lastPush: Now.AddDays(-9), gap: new(Now.AddDays(-20), Now.AddDays(-10)), match: new(40, 40, 10),
            username: "u1", khac: [new SellerShopRef(8, "Shop B")]);

        var co = CL(r);

        Assert.Equal(CB(r, ten: "Shop A"), co.Select(c => c.Chu));            // chữ y hệt (chữ hiển thị cũ không đổi)
        Assert.Equal([LoaiCanhBaoDuLieu.PhuDuLieu, LoaiCanhBaoDuLieu.ChuaDayDon, LoaiCanhBaoDuLieu.KhoangTrongDon, LoaiCanhBaoDuLieu.KhopThap,
            LoaiCanhBaoDuLieu.GhepChung], co.Select(c => c.Loai));
    }

    [Fact]
    public void CanhBaoCoLoai_CuaSoLech_LaChuaKiemDuoc_KhongPhaiKhoangTrong()
    {
        var co = Assert.Single(CL(Tra(window: 90)));
        Assert.Equal(LoaiCanhBaoDuLieu.ChuaKiemDuoc, co.Loai);
    }

    [Fact]
    public void CanhBaoCoLoai_KhongCoDonNaoTrongCuaSo_LaLoaiRieng()
    {
        var co = Assert.Single(CL(Tra(match: new(0, 0, 0))));
        Assert.Equal(LoaiCanhBaoDuLieu.KhongCoDonTrongCuaSo, co.Loai);
        Assert.StartsWith("Không có đơn nào trong 30 ngày gần nhất", co.Chu);
        // Kể cả khi Hub cũng báo khoảng trống dài (cửa sổ trống trơn): vẫn chỉ MỘT cảnh báo, loại không miễn được.
        Assert.Equal(LoaiCanhBaoDuLieu.KhongCoDonTrongCuaSo, Assert.Single(CL(Tra(gap: new(Moc, Now), match: new(0, 0, 0)))).Loai);
    }

    [Fact]
    public void CanhBaoCoLoai_MoiCanhBaoKhopThap_DeuLaKhopThap()
    {
        Assert.Equal(LoaiCanhBaoDuLieu.KhopThap, Assert.Single(CL(Tra(match: new(40, 38, 19)))).Loai);                 // tỉ lệ thấp
        Assert.Equal(LoaiCanhBaoDuLieu.KhopThap, Assert.Single(CL(Tra(match: new(10, 10, 8)))).Loai);                  // quá ít đơn
        Assert.All(CL(Tra(match: new(3, 3, 0))), c => Assert.Equal(LoaiCanhBaoDuLieu.KhopThap, c.Loai));               // không đơn nào khớp (+ quá ít)
    }

    // ─────────────── gợi ý ghép shop ───────────────

    private static readonly SellerShopOrdersShop[] Shops =
    [
        new(1, "Shop Một", "shop1"), new(2, "Cửa hàng B", "cuahangb"), new(3, "shop  một", "khac"), new(4, "x", "NgXuanMui"),
    ];

    [Theory]
    [InlineData("shop một", new[] { 1L, 3 })]               // hoa thường + khoảng trắng thừa
    [InlineData("  SHOP   MỘT ", new[] { 1L, 3 })]
    [InlineData("ngxuanmui", new[] { 4L })]                 // khớp username
    [InlineData("Cửa hàng B", new[] { 2L })]
    [InlineData("shop hai", new long[0])]
    [InlineData("", new long[0])]
    [InlineData(null, new long[0])]
    public void GoiY_TenTrung_KhongPhanBietHoaThuongBoTrangThua(string? ten, long[] mong) =>
        Assert.Equal(mong, GoiYShopCheckDon.GoiY(ten, Shops).Select(s => s.Id));

    [Fact]
    public void GoiY_TenRongCuaShopCheckDon_KhongKhopTenRong() =>
        Assert.Empty(GoiYShopCheckDon.GoiY("  ", [new SellerShopOrdersShop(9, "", null)]));
}
