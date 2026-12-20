using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// GĐ15: luật "bán gần nhất" (<see cref="SellerShopSalesCalc"/>) — HÀM THUẦN, không cần Postgres / SQLite. Ma trận ca: nhiều sản phẩm
/// trong đơn, SKU lặp trong một đơn, đơn huỷ (theo trạng thái / theo lý do / mô tả có chữ "huỷ" thì KHÔNG phải huỷ), thiếu giờ, hoa
/// thường / khoảng trắng, SP không SKU, nhiều SP cùng SKU.
/// </summary>
public sealed class SellerShopSalesCalcTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static DonDeTinhBan Don(string itemsJson, string? sku = null, string? status = "Hoàn thành", string? cancelReason = null,
        DateTimeOffset? first = null, DateTimeOffset? synced = null, string? statusDescription = null) =>
        new(itemsJson, sku, status, statusDescription, cancelReason, first, synced);

    private static string Items(params string[] names) =>
        "[" + string.Join(",", names.Select(n => $"{{\"name\":\"{n}\",\"variation\":\"M\",\"amount\":\"1\",\"image\":\"\"}}")) + "]";

    // ─────────────── SkuCuaDon ───────────────

    [Fact]
    public void SkuCuaDon_MoiSanPhamMotSku_CongCotSku()
    {
        var set = SellerShopSalesCalc.SkuCuaDon(Items("Áo thun nam B00001", "Quần short b00002 "), "B00009");
        Assert.Equal(new[] { "B00001", "B00002", "B00009" }, set.OrderBy(x => x));
    }

    [Fact]
    public void SkuCuaDon_CotSkuTrungSkuTrongItems_ChiMotLan()
    {
        var set = SellerShopSalesCalc.SkuCuaDon(Items("Áo B00001"), " b00001 ");
        Assert.Equal(new[] { "B00001" }, set);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("không phải json")]
    [InlineData("{\"name\":\"Áo B00001\"}")]   // gốc không phải mảng
    public void SkuCuaDon_ItemsRongHoacHong_ChiConCotSku(string? json)
    {
        Assert.Equal(new[] { "B00007" }, SellerShopSalesCalc.SkuCuaDon(json, "B00007"));
        Assert.Empty(SellerShopSalesCalc.SkuCuaDon(json, null));
    }

    [Fact]
    public void SkuCuaDon_TenKhongRutDuocSku_BoQua()
    {
        // Tên kết thúc bằng từ thường không có số → ExtractSku trả null, không bắt nhầm "đỏ" / "cotton".
        Assert.Empty(SellerShopSalesCalc.SkuCuaDon(Items("Áo thun màu đỏ", "Vải cotton"), null));
    }

    // ─────────────── GomTheoSku ───────────────

    [Fact]
    public void Gom_DonNhieuSanPham_MoiSkuDuocTinh_NhanDuocMocVaSoDon()
    {
        var gom = SellerShopSalesCalc.GomTheoSku([
            Don(Items("Áo B00001", "Quần B00002"), first: T0.AddDays(1)),
            Don(Items("Áo B00001"), first: T0.AddDays(5)),
            Don(Items("Quần B00002"), first: T0.AddDays(3)),
        ]);

        Assert.Equal(new SellerShopSalesCalc.BanTheoSku(T0.AddDays(5), 2), gom["B00001"]);
        Assert.Equal(new SellerShopSalesCalc.BanTheoSku(T0.AddDays(3), 2), gom["B00002"]);
    }

    [Fact]
    public void Gom_CungSkuHaiLanTrongMotDon_ChiMotDon()
    {
        var gom = SellerShopSalesCalc.GomTheoSku([Don(Items("Áo đỏ B00001", "Áo xanh B00001"), sku: "B00001", first: T0)]);
        Assert.Equal(1, gom["B00001"].SoDon);
    }

    [Theory]
    [InlineData("Đã hủy", null)]
    [InlineData("Đã huỷ", null)]          // hai biến thể dấu của "huỷ"
    [InlineData("Đơn Huỷ", null)]
    [InlineData("Đang giao", "Người mua yêu cầu hủy")]   // có lý do huỷ = đã huỷ
    public void Gom_DonHuy_KhongTinh(string status, string? cancelReason)
    {
        var gom = SellerShopSalesCalc.GomTheoSku([Don(Items("Áo B00001"), status: status, cancelReason: cancelReason, first: T0)]);
        Assert.Empty(gom);
    }

    [Fact]
    public void Gom_MoTaTrangThaiCoChuHuy_VanLaDonThuong()
    {
        // "Đơn sẽ bị hủy nếu quá hạn…" nằm ở mô tả của đơn ĐANG CHẠY — LaDonHuy cố ý không quét mô tả.
        var gom = SellerShopSalesCalc.GomTheoSku([
            Don(Items("Áo B00001"), status: "Chờ lấy hàng", statusDescription: "Đơn sẽ bị hủy nếu quá hạn giao", first: T0)]);
        Assert.Equal(1, gom["B00001"].SoDon);
    }

    [Fact]
    public void Gom_DonHuyMoiHonDonThuong_MocBanVanLaDonThuong()
    {
        var gom = SellerShopSalesCalc.GomTheoSku([
            Don(Items("Áo B00001"), first: T0.AddDays(2)),
            Don(Items("Áo B00001"), status: "Đã hủy", first: T0.AddDays(9)),
        ]);
        Assert.Equal(new SellerShopSalesCalc.BanTheoSku(T0.AddDays(2), 1), gom["B00001"]);
    }

    [Fact]
    public void Gom_ThieuFirstSeen_DungSynced_CaHaiThieu_TinhDonKhongCoMoc()
    {
        var gom = SellerShopSalesCalc.GomTheoSku([
            Don(Items("Áo B00001"), first: null, synced: T0.AddDays(4)),
            Don(Items("Áo B00002"), first: null, synced: null),
        ]);
        Assert.Equal(new SellerShopSalesCalc.BanTheoSku(T0.AddDays(4), 1), gom["B00001"]);
        Assert.Equal(new SellerShopSalesCalc.BanTheoSku(null, 1), gom["B00002"]);
    }

    [Fact]
    public void Gom_FirstSeenThangSynced_KhiCoCaHai()
    {
        var gom = SellerShopSalesCalc.GomTheoSku([Don(Items("Áo B00001"), first: T0, synced: T0.AddDays(30))]);
        Assert.Equal(T0, gom["B00001"].GanNhat);
    }

    [Fact]
    public void Gom_DonKhongCoSku_KhongTaoKhoa() =>
        Assert.Empty(SellerShopSalesCalc.GomTheoSku([Don(Items("Áo màu đỏ"), first: T0), Don("[]", first: T0)]));

    // ─────────────── KhoaSanPham ───────────────

    [Theory]
    [InlineData(" b00001 ", "Ao B00002", "B00001")]      // parent_sku thắng tên
    [InlineData(null, "Áo thun nam B00002", "B00002")]
    [InlineData("", "Áo thun nam b00002", "B00002")]
    [InlineData("   ", "Áo thun B00002 ", "B00002")]
    [InlineData(null, "Áo thun màu đỏ", null)]           // tên không có số → không có SKU
    [InlineData(null, null, null)]
    [InlineData("", "", null)]
    public void KhoaSanPham_ParentSkuThangTen(string? parent, string? name, string? mong) =>
        Assert.Equal(mong, SellerShopSalesCalc.KhoaSanPham(parent, name));

    // ─────────────── TinhChoSanPham / Tinh ───────────────

    [Fact]
    public void TinhChoSanPham_NoSku_ChuaCoDon_NhieuSpCungSku()
    {
        var gom = SellerShopSalesCalc.GomTheoSku([Don(Items("Áo B00001"), first: T0.AddDays(7))]);
        var ds = SellerShopSalesCalc.TinhChoSanPham([
            new SellerShopSaleCandidate(1, "Áo A B00001", "B00001"),
            new SellerShopSaleCandidate(2, "Áo B b00001", " b00001"),        // cùng SKU với SP 1 → cùng số liệu
            new SellerShopSaleCandidate(3, "Áo C B00009", "B00009"),         // có SKU nhưng chưa có đơn
            new SellerShopSaleCandidate(4, "Áo màu đỏ", null),        // không SKU
            new SellerShopSaleCandidate(5, "Áo thun B00001", null),   // SKU rút từ tên
        ], gom);

        Assert.Equal([1L, 2, 3, 4, 5], ds.Select(x => x.ItemId));
        Assert.Equal(new SellerShopSaleItem(1, T0.AddDays(7), 1), ds[0]);
        Assert.Equal(new SellerShopSaleItem(2, T0.AddDays(7), 1), ds[1]);
        Assert.Equal(new SellerShopSaleItem(3, null, 0), ds[2]);
        Assert.Equal(new SellerShopSaleItem(4, null, 0, NoSku: true), ds[3]);
        Assert.Equal(new SellerShopSaleItem(5, T0.AddDays(7), 1), ds[4]);
    }

    [Fact]
    public void TinhChoSanPham_ParentSkuKhacSkuTrongTen_GanCoNameSkuMismatch_KhongDoiSoLieu()
    {
        var gom = SellerShopSalesCalc.GomTheoSku([Don(Items("Áo thun B00001"), first: T0.AddDays(7))]);

        var ds = SellerShopSalesCalc.TinhChoSanPham([
            new SellerShopSaleCandidate(1, "Áo thun B00001", "B00001"),            // tên kết thúc đúng SKU → đủ tin
            new SellerShopSaleCandidate(2, "Áo thun mới", "B00001"),               // tên không rút được SKU → đơn không bao giờ khớp parent_sku
            new SellerShopSaleCandidate(3, "Áo thun B00002", "B00001"),            // tên có SKU KHÁC parent_sku
            new SellerShopSaleCandidate(4, "Áo thun b00001  ", " B00001 "),        // khác hoa thường / khoảng trắng: vẫn khớp
            new SellerShopSaleCandidate(5, "Áo thun B00003", null),                // không parent_sku: khoá = SKU trong tên → không lệch
            new SellerShopSaleCandidate(6, "Áo thun mới", ""),                     // không parent_sku, tên không SKU → NoSku (không phải lệch)
        ], gom);

        Assert.Equal([false, true, true, false, false, false], ds.Select(i => i.NameSkuMismatch));
        Assert.Equal([false, false, false, false, false, true], ds.Select(i => i.NoSku));
        Assert.Equal((T0.AddDays(7), 1), (ds[1].LastSoldAt!.Value, ds[1].OrderCount));       // số liệu vẫn tính theo parent_sku, chỉ gắn cờ
    }

    [Fact]
    public void DonSomNhat_TinhCaDonHuy_KhongCoDon_Null()
    {
        Assert.Null(SellerShopSalesCalc.DonSomNhat([]));
        Assert.Equal(T0.AddDays(1), SellerShopSalesCalc.DonSomNhat([
            Don("[]", first: T0.AddDays(5)),
            Don("[]", status: "Đã hủy", first: T0.AddDays(1)),
            Don("[]", first: null, synced: T0.AddDays(3)),
        ]));
    }

    [Fact]
    public void Tinh_GopDonSomNhatVaSoLieuTungSp()
    {
        var r = SellerShopSalesCalc.Tinh(7, [Don(Items("Áo B00001"), first: T0.AddDays(2))],
            [new SellerShopSaleCandidate(10, "Áo B00001", "B00001")], T0.AddDays(3));

        Assert.Equal(7, r.OrdersShopId);
        Assert.Equal(T0.AddDays(2), r.OrdersFrom);
        Assert.Equal(T0.AddDays(2), r.OrdersTo);
        Assert.Equal(new SellerShopSaleItem(10, T0.AddDays(2), 1), Assert.Single(r.Items));
        Assert.Null(r.LongestGap);                      // không gửi days → không tính khoảng trống / tỉ lệ khớp
        Assert.Null(r.Match);
        Assert.Null(r.WindowDays);
    }

    [Fact]
    public void Tinh_CoDays_TraKhoangTrongVaTiLeKhop_SpDaMatKhongCoDongSoLieu()
    {
        var bay = T0.AddDays(10);
        var r = SellerShopSalesCalc.Tinh(7, [Don(Items("Áo B00001"), first: T0.AddDays(8)), Don(Items("Áo B00002"), first: T0.AddDays(9))],
            [new SellerShopSaleCandidate(10, "Áo", "B00001"), new SellerShopSaleCandidate(11, "Áo", "B00002", Gone: true)], bay, 30);

        Assert.Equal(30, r.WindowDays);
        Assert.Equal([10L], r.Items.Select(i => i.ItemId));                 // SP đã mất không có dòng số liệu
        Assert.Equal(new SellerShopOrderMatch(2, 2, 2), r.Match);           // nhưng vẫn góp vào tỉ lệ khớp
        Assert.Equal(new SellerShopOrderGap(T0.AddDays(8), T0.AddDays(9)).From, r.LongestGap!.From);
    }

    // ─────────────── LanDayGanNhat / DonMoiNhat ───────────────

    [Fact]
    public void LanDayGanNhat_LaMaxSynced_ThieuThiDungFirstSeen_KhongDon_Null()
    {
        Assert.Null(SellerShopSalesCalc.LanDayGanNhat([]));
        Assert.Equal(T0.AddDays(9), SellerShopSalesCalc.LanDayGanNhat([
            Don("[]", first: T0, synced: T0.AddDays(3)),
            Don("[]", first: T0.AddDays(1), synced: T0.AddDays(9)),     // đơn cũ đẩy lại: synced_at mới
            Don("[]", first: T0.AddDays(5), synced: null),
        ]));
        Assert.Equal(T0.AddDays(5), SellerShopSalesCalc.LanDayGanNhat([Don("[]", first: T0.AddDays(5), synced: null)]));
    }

    [Fact]
    public void TiLeKhop_DonGioTuongLai_KhongTinh_KhiCoDenLuc()
    {
        var bay = T0.AddDays(10);
        var dons = new[] { Don(Items("Áo B00001"), first: T0.AddDays(8)), Don(Items("Áo B00001"), first: bay.AddDays(0.5)), Don(Items("Áo B00001"), first: bay.AddDays(5)) };
        Assert.Equal(new SellerShopOrderMatch(1, 1, 0), SellerShopSalesCalc.TiLeKhop(dons, [], T0.AddDays(5), bay));            // đơn tương lai bị bỏ
        Assert.Equal(new SellerShopOrderMatch(3, 3, 0), SellerShopSalesCalc.TiLeKhop(dons, [], T0.AddDays(5)));                // không có denLuc: như cũ
        Assert.Equal(new SellerShopOrderMatch(1, 1, 0), SellerShopSalesCalc.TiLeKhop(dons, [], null, bay));                    // tuLuc null + denLuc: vẫn bỏ đơn tương lai
    }

    [Fact]
    public void DonKhongHuyMoiNhat_BoDonHuyVaDonGioTuongLai_ThieuGioDungSynced()
    {
        var bay = T0.AddDays(10);
        Assert.Null(SellerShopSalesCalc.DonKhongHuyMoiNhat([], bay));
        Assert.Equal(T0.AddDays(2), SellerShopSalesCalc.DonKhongHuyMoiNhat([
            Don("[]", first: T0.AddDays(1)), Don("[]", status: "Đã hủy", first: T0.AddDays(7)), Don("[]", first: null, synced: T0.AddDays(2))], bay));      // đơn huỷ (T0+7) không tính
        Assert.Equal(T0.AddDays(1), SellerShopSalesCalc.DonKhongHuyMoiNhat([Don("[]", first: T0.AddDays(1)), Don("[]", first: bay.AddDays(30))], bay));         // đơn giờ TƯƠNG LAI không tính
        Assert.Equal(bay, SellerShopSalesCalc.DonKhongHuyMoiNhat([Don("[]", first: bay)], bay));                                                              // đúng bây giờ thì tính (≤)
        Assert.Null(SellerShopSalesCalc.DonKhongHuyMoiNhat([Don("[]", status: "Đã hủy", first: T0.AddDays(1)), Don("[]", first: bay.AddDays(1))], bay));        // chỉ còn đơn huỷ + đơn tương lai → null
    }

    [Fact]
    public void Tinh_OrdersToLaDonKhongHuyMoiNhat_KhongPhaiMoiDon()
    {
        var dons = new[] { Don("[]", first: T0.AddDays(1)), Don("[]", status: "Đã hủy", first: T0.AddDays(50)), Don("[]", first: T0.AddDays(90)) };
        var r = SellerShopSalesCalc.Tinh(1, dons, [], T0.AddDays(60), 30);
        Assert.Equal(T0.AddDays(1), r.OrdersTo);
        Assert.Equal(T0.AddDays(1), r.OrdersFrom);                                // OrdersFrom vẫn tính mọi đơn (kể cả huỷ)
    }

    // ─────────────── KhoangTrongDaiNhat ───────────────

    private static readonly DateTimeOffset Bay = T0.AddDays(60);

    private static SellerShopOrderGap? Gap(int soNgay, DateTimeOffset? donSom, params DonDeTinhBan[] dons) =>
        SellerShopSalesCalc.KhoangTrongDaiNhat(dons, Bay, soNgay, donSom);

    [Fact]
    public void KhoangTrong_DonDungTuNgayX_KhoangCuoiCuaSoLaKhoangDaiNhat()
    {
        // App check đơn ngừng đẩy từ ngày T0+30: cửa sổ 60 ngày vẫn phải thấy khoảng trống 30 ngày tới "bây giờ".
        var dons = new[] { Don("[]", first: T0.AddDays(1)), Don("[]", first: T0.AddDays(10)), Don("[]", first: T0.AddDays(30)) };

        var g = Gap(60, T0.AddDays(1), dons)!;

        Assert.Equal((T0.AddDays(30), Bay), (g.From, g.To));
    }

    [Fact]
    public void KhoangTrong_GiuaHaiDonLienTiep_VaBoQuaDonHuy()
    {
        var dons = new[]
        {
            Don("[]", first: T0.AddDays(40)), Don("[]", first: T0.AddDays(41)),
            Don("[]", first: T0.AddDays(48), status: "Đã hủy"),         // đơn huỷ không cắt khoảng trống
            Don("[]", first: T0.AddDays(55)),
        };

        var g = Gap(30, T0.AddDays(40), dons)!;

        Assert.Equal((T0.AddDays(41), T0.AddDays(55)), (g.From, g.To));
    }

    [Fact]
    public void KhoangTrong_ChiXetTrongCuaSo_DonTruocCuaSoKhongTinh_DauCuaSoLaMoc()
    {
        // Cửa sổ 10 ngày = [T0+50, T0+60]; đơn duy nhất trong cửa sổ ở T0+58; đơn T0+1 nằm ngoài. Đầu cửa sổ là mốc: khoảng đầu 8 ngày > khoảng cuối 2 ngày.
        var g = Gap(10, T0.AddDays(1), Don("[]", first: T0.AddDays(1)), Don("[]", first: T0.AddDays(58)))!;
        Assert.Equal((T0.AddDays(50), T0.AddDays(58)), (g.From, g.To));
    }

    [Fact]
    public void KhoangTrong_DonMoiCoTuSauDauCuaSo_DauLaDonSomNhat_KhongDemPhanChuaCoDuLieu()
    {
        // Hub chỉ có đơn từ T0+55 (đó là chuyện của cảnh báo "đơn mới có từ"): khoảng trống chỉ tính từ T0+55.
        var g = Gap(60, T0.AddDays(55), Don("[]", first: T0.AddDays(55)), Don("[]", first: T0.AddDays(57)))!;
        Assert.Equal((T0.AddDays(57), Bay), (g.From, g.To));
    }

    [Fact]
    public void KhoangTrong_KhongCoDon_Null_KhongCoDonKhongHuyTrongCuaSo_CaCuaSo()
    {
        Assert.Null(Gap(30, null));
        var g = Gap(20, T0.AddDays(1), Don("[]", first: T0.AddDays(1), status: "Đã hủy"))!;     // chỉ có đơn huỷ
        Assert.Equal((Bay.AddDays(-20), Bay), (g.From, g.To));
    }

    [Fact]
    public void KhoangTrong_BangNhau_LayKhoangDauTien()
    {
        var g = Gap(20, T0.AddDays(40), Don("[]", first: T0.AddDays(40)), Don("[]", first: T0.AddDays(50)))!;
        Assert.Equal((T0.AddDays(40), T0.AddDays(50)), (g.From, g.To));            // 10 ngày, rồi 10 ngày tới Bay: lấy khoảng đầu
    }

    // ─────────────── TiLeKhop ───────────────

    private static readonly SellerShopSaleCandidate[] Sp =
    [
        new(1, "Áo", "B00001"), new(2, "Áo", " b00002 "), new(3, "Áo thun B00003", null), new(4, "Áo", "B00004", Gone: true),
    ];

    [Fact]
    public void TiLeKhop_DemDonXet_DonCoSku_DonKhop_KeCaSpDaMat()
    {
        var m = SellerShopSalesCalc.TiLeKhop([
            Don(Items("Áo B00001"), first: T0),                        // khớp SP 1
            Don(Items("Áo B00003"), first: T0),                        // khớp SP 3 (SKU từ tên)
            Don(Items("Áo B00004"), first: T0),                        // khớp SP đã mất → vẫn khớp
            Don(Items("Áo B09999"), first: T0),                        // có SKU nhưng không SP nào
            Don(Items("Áo màu đỏ"), first: T0),                        // không rút được SKU
            Don(Items("Áo B00001"), status: "Đã hủy", first: T0),      // huỷ: không xét
        ], Sp, null);

        Assert.Equal(new SellerShopOrderMatch(5, 4, 3), m);
    }

    [Fact]
    public void TiLeKhop_ChiXetDonTrongCuaSo_DonThieuGioBiLoaiKhiCoCuaSo()
    {
        var dons = new[] { Don(Items("Áo B00001"), first: T0.AddDays(5)), Don(Items("Áo B09999"), first: T0.AddDays(20)),
            Don(Items("Áo B09999"), first: null, synced: null) };

        Assert.Equal(new SellerShopOrderMatch(1, 1, 0), SellerShopSalesCalc.TiLeKhop(dons, Sp, T0.AddDays(10)));
        Assert.Equal(new SellerShopOrderMatch(3, 3, 1), SellerShopSalesCalc.TiLeKhop(dons, Sp, null));      // không cửa sổ: mọi đơn
    }

    [Fact]
    public void TiLeKhop_ShopGhepNham_KhongDonNaoKhop()
    {
        var m = SellerShopSalesCalc.TiLeKhop([Don(Items("Áo X1"), first: T0), Don(Items("Quần Y2"), first: T0)], Sp, null);
        Assert.Equal(new SellerShopOrderMatch(2, 2, 0), m);
    }

    [Fact]
    public void TiLeKhop_KhongCoSp_KhongKhop() =>
        Assert.Equal(new SellerShopOrderMatch(1, 1, 0), SellerShopSalesCalc.TiLeKhop([Don(Items("Áo B00001"), first: T0)], [], null));
}
