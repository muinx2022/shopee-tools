using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>CÁC LUẬT CỦA PLAN 2026-11-30 PHẢI GIỮ</b> sau khi đọc trọn danh sách được thay bằng đọc dần (plan 2026-12-01): xác minh shop, tự ghép, phân loại lỗi Shopee / Hub, số live, hoàn / tính lần thử.
/// Các bài này là bản CHUYỂN của những bài hành vi trong <c>DongBoSanPhamVongTests</c> / <c>DongBoSanPhamRunnerTests</c> cũ (đã xoá cùng luật "đọc trọn") sang API lượt ghé mới (<see cref="GheKit"/>):
/// cùng kịch bản, cùng điều khẳng định, chỉ khác đường vào.
/// </summary>
public class DocDanGiuLaiTests : IDisposable
{
    private const string Shop = "shop-a";

    private readonly GheKit _k = new();

    public void Dispose() => _k.Dispose();

    private ShopeeGia Sh => _k.Shopee;

    private void Seed(int soLive = 30, string? ten = null)
    {
        for (var i = 1; i <= soLive; i++) { Sh.Them(i); }
        Sh.Ten = ten ?? Shop;
        _k.Shops(true, Shop);
    }

    // ═════════════════ phân loại lỗi Shopee: năm loại tắt bước cho hết vòng ═════════════════

    [Theory]
    [InlineData("429", true)]
    [InlineData("403", true)]
    [InlineData("captcha", true)]
    [InlineData("dang-nhap", true)]
    [InlineData("chan-bot", true)]
    [InlineData("qua-gio", false)]      // khac / qua-gio là lỗi riêng shop — chỉ tắt khi HAI shop liên tiếp gặp (xem T8_* trong DocDanGheTests)
    [InlineData("khac", false)]
    [InlineData("mat-tab", false)]
    [InlineData("ngoai-seller", false)]
    [InlineData("doc-thieu", false)]
    [InlineData("khac-shop", false)]
    public async Task LoiShopInfoDau_TatBuocNayChoHetVong_ChiVoiNamLoaiLoi(string loai, bool tat)
    {
        _k.Shops(true, "a", "b");
        _k.Sv.Results.DatYeuCauDongBoSp(_k.Acc, "MA1");      // cả hai shop đều có yêu cầu
        var v = _k.Vong();

        Assert.NotNull(await v.DuocDongBoAsync("a", GheKit.NganSachMacDinh, default));
        await v.KetThucGheAsync("a", new KetQuaCuoiGhe(null, false, new KetQuaDocShop(false, loai, "x", 0, null)), default);

        Assert.Equal(tat, v.VongDaTat);
        Assert.Equal(!tat, await v.DuocDongBoAsync("b", GheKit.NganSachMacDinh, default) is not null);
        if (tat)
        {
            // Shop bị bỏ qua vì cờ: yêu cầu GIỮ NGUYÊN, KHÔNG tính lần thử, KHÔNG ghi mốc thử.
            var b = _k.D("b");
            Assert.Equal("MA1", b.SpYeuCau);
            Assert.Equal(0, b.SpYeuCauLan);
            Assert.Null(b.SpSyncThuAt);
        }
    }

    // ═════════════════ phân loại lỗi Hub: đường truyền tắt vòng, lỗi dữ liệu riêng shop thì không ═════════════════

    [Fact]
    public async Task Hub_MangChet_LaLoiDuongTruyen_TinhLanThu_TatVong_KhongNemRaNgoai()
    {
        _k.Shops(true, "a", "b");
        Sh.Ten = "a";
        for (var i = 1; i <= 20; i++) { Sh.Them(i); }
        _k.Sv.DaySanPhamLenHub = (s, p, ct) => throw new HttpRequestException("mạng chết");
        var v = _k.Vong();

        await _k.ChayGhe(v, "a");

        Assert.True(v.VongDaTat);
        Assert.Null(_k.D("a").SpSyncAt);
        Assert.Contains("mạng chết", _k.D("a").SpSyncLoi);
        Assert.Equal(1, _k.D("a").SpSyncLanLoi);               // lượt MỚI đã đọc Shopee ⇒ TÍNH (không hoàn)
        Assert.NotNull(_k.D("a").SpSyncThuAt);
        Assert.Null(_k.TienDo("a"));                           // Hub chưa nhận ⇒ KHÔNG lưu vị trí
        Assert.Null(await v.DuocDongBoAsync("b", GheKit.NganSachMacDinh, default));
    }

    [Theory]
    [InlineData("json")]
    [InlineData("notsupported")]
    [InlineData("invalidop")]
    [InlineData("argument")]
    public async Task Hub_HookNemNgoaiLeDuLieu_LaLoiRiengShop_TinhLoi_KhongTatVong(string loai)
    {
        _k.Shops(true, "a", "b");
        Sh.Ten = "a";
        for (var i = 1; i <= 20; i++) { Sh.Them(i); }
        _k.Sv.DaySanPhamLenHub = (s, p, ct) => throw (loai switch
        {
            "json" => new System.Text.Json.JsonException("serialize hỏng"),
            "notsupported" => new NotSupportedException("kiểu không hỗ trợ"),
            "invalidop" => new InvalidOperationException("surrogate lẻ"),
            _ => (Exception)new ArgumentException("tham số"),
        });
        var v = _k.Vong();

        await _k.ChayGhe(v, "a");

        Assert.False(v.VongDaTat);                             // một SP lỗi serialize KHÔNG được cướp lượt của các shop sau
        Assert.Equal(1, _k.D("a").SpSyncLanLoi);
        Assert.NotNull(_k.D("a").SpSyncThuAt);
        Assert.NotNull(_k.D("a").SpSyncLoi);
        Assert.NotNull(await v.DuocDongBoAsync("b", GheKit.NganSachMacDinh, default));
    }

    [Fact]
    public async Task Hub_Treo_BiCatDungHan_KhongGiuTabLau_TinhLoi_KhongHoan()
    {
        _k.Shops(true, "a");
        Sh.Ten = "a";
        for (var i = 1; i <= 20; i++) { Sh.Them(i); }
        // KHÔNG đo thời gian thật quanh hạn: luật được khoá bằng ba điều (như bản cũ) —
        //  (1) hook KHÔNG BAO GIỜ trả lời (và bỏ qua token) mà lượt vẫn tự kết thúc (quá TRẦN 60s của test ⇒ đỏ);
        //  (2) token hook nhận được ĐÃ bị huỷ — test không hề huỷ token nào, chỉ hạn đẩy Hub mới huỷ được;
        //  (3) kết cục đúng luật: lỗi shop TÍNH (không hoàn), tắt vòng, không lưu vị trí.
        var hookDaGoi = 0;
        CancellationToken tokenCuaHook = default;
        _k.Sv.DaySanPhamLenHub = (s, p, ct) => { hookDaGoi++; tokenCuaHook = ct; return new TaskCompletionSource<KetQuaDayPhanSp>().Task; };
        var v = _k.Vong(hanDay: TimeSpan.FromMilliseconds(250));

        await _k.ChayGhe(v, "a").WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(1, hookDaGoi);
        Assert.True(tokenCuaHook.CanBeCanceled && tokenCuaHook.IsCancellationRequested, "token của hook phải bị HẠN ĐẨY huỷ (test không huỷ gì)");
        Assert.Null(_k.D("a").SpSyncAt);
        Assert.NotNull(_k.D("a").SpSyncLoi);
        Assert.Equal(1, _k.D("a").SpSyncLanLoi);
        Assert.NotNull(_k.D("a").SpSyncThuAt);
        Assert.True(v.VongDaTat);
        Assert.Null(_k.TienDo("a"));
    }

    [Fact]
    public async Task Hub_TuChoiRiengPhanTam4xx_KhongLuuViTri_TinhLoi_KhongTatVong()
    {
        _k.Shops(true, "a", "b");
        Sh.Ten = "a";
        for (var i = 1; i <= 20; i++) { Sh.Them(i); }
        _k.Hub.Loi = (op, n) => op == "sync";
        _k.Hub.LoiLaTuChoiRieng = true;
        var v = _k.Vong();

        await _k.ChayGhe(v, "a");

        Assert.False(v.VongDaTat);                             // Hub từ chối RIÊNG dữ liệu của shop này (4xx) ≠ đường truyền
        Assert.Null(_k.D("a").SpSyncAt);
        Assert.Equal(1, _k.D("a").SpSyncLanLoi);
        Assert.Null(_k.TienDo("a"));
        Assert.Empty(_k.Hub.Sp);                               // Hub không giữ gì (phần tạm bị từ chối)
    }

    // ═════════════════ xác minh shop (tên shop_info ↔ nhãn / sp_shop_id / shop khác cùng tài khoản) ═════════════════

    [Fact]
    public async Task XacMinh_TenBangShopLogin_KhongPhanBietHoaThuong_DuocDay_GhiSpShopId_VaTenKhop()
    {
        _k.Shops(true, "Shop-A");
        Sh.Ten = "  sHOP-a  ";
        for (var i = 1; i <= 20; i++) { Sh.Them(i); }

        await _k.ChayGhe(_k.Vong(), "Shop-A");

        Assert.Equal(Sh.ShopId.ToString(), _k.D("Shop-A").SpShopId);
        Assert.True(_k.D("Shop-A").SpTenKhop);
        Assert.NotEmpty(_k.Hub.Sp);
    }

    [Fact]
    public async Task XacMinh_TenKhongKhop_ChuaCoSpShopId_TuChoi_KhongDayGiCa_TinhLanThu()
    {
        Seed(20, ten: "Tên Shopee Khác");
        var v = _k.Vong();

        var r = await _k.ChayGhe(v, Shop);

        Assert.True(r.Mo);
        Assert.Empty(_k.Hub.Sp);
        Assert.Equal(0, _k.Hub.Dem("sync"));                   // từ chối TRƯỚC khi đọc trang / đẩy Hub
        Assert.Equal(0, Sh.SoTrang);
        Assert.Null(_k.D(Shop).SpSyncAt);
        Assert.NotNull(_k.D(Shop).SpSyncLoi);
        Assert.Equal(1, _k.D(Shop).SpSyncLanLoi);
        Assert.Null(_k.TienDo(Shop));
    }

    [Fact]
    public async Task XacMinh_XacMinhShopKhongCoLuotMo_LaFalse_KhongGhiGi()
    {
        Seed(20);
        var v = _k.Vong();

        Assert.False(await v.XacMinhShopAsync(Shop, Sh.ShopId, Sh.Ten, default));

        Assert.Null(_k.D(Shop).SpSyncLoi);
        Assert.Null(_k.D(Shop).SpSyncThuAt);
    }

    [Fact]
    public async Task XacMinh_SpShopIdDaLuuKhacSnapshot_TuChoi_DaoShopTrenCungTab()
    {
        Seed(20);
        _k.Sv.Results.GhiDongBoSpTienTrien(_k.Acc, Shop, "999", true, null);   // lần trước shop này là shop_id 999
        var v = _k.Vong();

        await _k.ChayGhe(v, Shop);

        Assert.Empty(_k.Hub.Sp);
        Assert.Contains("999", _k.D(Shop).SpSyncLoi);
        Assert.Equal("999", _k.D(Shop).SpShopId);              // sp_shop_id KHÔNG bị ghi đè bằng shop lạ
    }

    [Fact]
    public async Task XacMinh_SnapshotShopIdDaLaCuaShopKhacCungTaiKhoan_TuChoi_DuTenKhop()
    {
        _k.Shops(true, "a", "b");
        Sh.Ten = "b";                                          // tên KHỚP "b"
        for (var i = 1; i <= 20; i++) { Sh.Them(i); }
        _k.Sv.Results.GhiDongBoSpTienTrien(_k.Acc, "a", Sh.ShopId.ToString(), true, null);   // shop_id này đã là của dòng "a"
        var v = _k.Vong();

        await _k.ChayGhe(v, "b");

        Assert.Empty(_k.Hub.Sp);
        Assert.Contains("shop khác", _k.D("b").SpSyncLoi, StringComparison.OrdinalIgnoreCase);
    }

    // ═════════════════ số live: shop rỗng, shop mới chưa có trên Hub ═════════════════

    [Fact]
    public async Task SoLive_ShopRong_HubKhongGiuGi_ChotDuoc_KhongLoi()
    {
        Seed(0);
        await _k.ChayToiKhiXong(Shop);

        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.D(Shop).SpSyncLoi);
        Assert.Null(_k.TienDo(Shop));
    }

    [Fact]
    public async Task SoLive_ShopMoiChuaCoTrenHub_DocXongThiChot_KhongBiXetTyLe()
    {
        Seed(25);
        await _k.ChayToiKhiXong(Shop);

        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.D(Shop).SpSyncLoi);
        Assert.Equal(25, _k.Hub.ConSong(Sh.ShopId).Count(p => p.Status == "live"));
    }

    // ═════════════════ tự ghép ═════════════════

    [Fact]
    public async Task TuGhep_MotUngVienDungUsername_Ghep_BatCoDaTuGhep_LogDungCau()
    {
        Seed(20);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Shop A", Shop));
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(56, "Shop B", "sub.b"));

        await _k.ChayToiKhiXong(Shop);

        Assert.Equal(new[] { (Sh.ShopId, 55L) }, _k.Hub.DaGhep.ToArray());
        Assert.True(_k.D(Shop).SpDaTuGhep);
        Assert.True(_k.CoLog("Đã tự ghép \"" + Shop + "\" với shop check đơn trên Hub"));
    }

    [Fact]
    public async Task TuGhep_SellerShopDaCoGhep_KhongGhiDe_BatCoDaTuGhep_NguoiDungBoGhepSauDoKhongGhepLai()
    {
        Seed(20);
        _k.Hub.ProductManChot(Sh.ShopId, Sh);                  // Hub đã có dòng seller shop
        _k.Dh.Tien(TimeSpan.FromHours(1));
        _k.Hub.OrdersShopId[Sh.ShopId] = 99;                   // người dùng đã ghép tay với #99
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Shop A", Shop));

        await _k.ChayToiKhiXong(Shop);

        Assert.Empty(_k.Hub.DaGhep);                           // đột biến "bỏ kiểm đã ghép" đỏ ở đây
        Assert.True(_k.D(Shop).SpDaTuGhep);                    // S2: bật cờ
        Assert.NotNull(_k.D(Shop).SpSyncAt);

        // Người dùng BỎ ghép trên Hub, lượt sau tới hạn đồng bộ lại ⇒ KHÔNG ghép lại.
        _k.Hub.OrdersShopId[Sh.ShopId] = null;
        _k.Dh.Tien(TimeSpan.FromDays(15));
        await _k.ChayToiKhiXong(Shop);
        Assert.Empty(_k.Hub.DaGhep);
    }

    [Fact]
    public async Task TuGhep_DaTuGhepMotLan_KhongGhepLai()
    {
        Seed(20);
        _k.Sv.Results.DatDaTuGhep(_k.Acc, Shop);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Shop A", Shop));

        await _k.ChayToiKhiXong(Shop);

        Assert.Empty(_k.Hub.DaGhep);
    }

    [Fact]
    public async Task TuGhep_PutLoi_KhongLamLuotDongBoThanhLoi_ChiLog_ThuLaiSau()
    {
        Seed(20);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Shop A", Shop));
        _k.Hub.Loi = (op, n) => op == "ghep";

        await _k.ChayToiKhiXong(Shop);

        Assert.Empty(_k.Hub.DaGhep);
        Assert.False(_k.D(Shop).SpDaTuGhep);
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.D(Shop).SpSyncLoi);
        Assert.NotNull(_k.D(Shop).SpGhepThuAt);
    }

    [Fact]
    public async Task TuGhep_PutBaoLoiNhungHubDaLuu_DocLaiMotLanThayDaGhep_BatCo()
    {
        Seed(20);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Shop A", Shop));
        var daGoi = 0;
        // Hub lưu ghép rồi mới "lỗi" (hết giờ khi trả lời): hook ném, nhưng danh sách đọc lại đã có ordersShopId.
        _k.Sv.TuGhepShopCheckDon = (s, o, ct) =>
        {
            daGoi++;
            _k.Hub.Ghep(s, o);
            throw new TimeoutException("hết giờ chờ trả lời");
        };

        await _k.ChayToiKhiXong(Shop);

        Assert.True(daGoi >= 1);
        Assert.Single(_k.Hub.DaGhep);
        Assert.True(_k.D(Shop).SpDaTuGhep);
        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.D(Shop).SpSyncLoi);
    }

    [Fact]
    public async Task TuGhep_PutNemVaHubChuaLuu_KhongBatCo()
    {
        Seed(20);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Shop A", Shop));
        _k.Sv.TuGhepShopCheckDon = (s, o, ct) => throw new InvalidOperationException("hub chết");

        await _k.ChayToiKhiXong(Shop);

        Assert.NotNull(_k.D(Shop).SpSyncAt);
        Assert.Null(_k.D(Shop).SpSyncLoi);
        Assert.False(_k.D(Shop).SpDaTuGhep);
    }

    [Fact]
    public async Task TuGhep_ChuaCoDongTrenHub_ThuLaiOVongSauSauItNhat24Gio_KhongDungShopee()
    {
        Seed(20);
        await _k.ChayToiKhiXong(Shop);                         // báo danh chạy nền chưa xong: Hub chưa có shop check đơn nào
        Assert.Empty(_k.Hub.DaGhep);
        Assert.NotNull(_k.D(Shop).SpGhepThuAt);
        var hoiTruoc = _k.Hub.Dem("orders");

        // Vòng sau, 2 giờ sau: shop chưa tới hạn đồng bộ và vừa thử ghép < 24 giờ ⇒ KHÔNG hỏi lại.
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Shop A", Shop));
        _k.Dh.Tien(TimeSpan.FromHours(2));
        var truocSoTrang = Sh.SoTrang;
        Assert.Null(await _k.Vong(seed: 31).DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
        Assert.Equal(hoiTruoc, _k.Hub.Dem("orders"));
        Assert.Empty(_k.Hub.DaGhep);

        // Sau > 24 giờ: được thử lại, KHÔNG đụng Shopee (DuocDongBo vẫn null) và ghép được.
        _k.Dh.Tien(TimeSpan.FromHours(23));
        Assert.Null(await _k.Vong(seed: 32).DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
        Assert.Equal(new[] { (Sh.ShopId, 55L) }, _k.Hub.DaGhep.ToArray());
        Assert.True(_k.D(Shop).SpDaTuGhep);
        Assert.Equal(truocSoTrang, Sh.SoTrang);

        // Ghép xong rồi thì các vòng sau không hỏi Hub nữa.
        var hoi = _k.Hub.Dem("orders");
        _k.Dh.Tien(TimeSpan.FromHours(36));
        Assert.Null(await _k.Vong(seed: 33).DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default));
        Assert.Equal(hoi, _k.Hub.Dem("orders"));
    }

    [Fact]
    public async Task TuGhep_HubChuaNoi_KhongThuGhepLai()
    {
        Seed(20);
        await _k.ChayToiKhiXong(Shop);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(55, "Shop A", Shop));
        _k.HubNoi = false;
        _k.Dh.Tien(TimeSpan.FromHours(30));

        await _k.Vong(seed: 41).DuocDongBoAsync(Shop, GheKit.NganSachMacDinh, default);

        Assert.Empty(_k.Hub.DaGhep);
    }

    [Fact]
    public async Task TuGhep_VaoThangTenKhongKhop_VanDuocDay_NhungKhongBaoGioTuGhep_KeCaNhanhThuLai()
    {
        // Kiểu vào thẳng: shop_id đã lưu = shop đang đăng nhập (đủ để ĐẨY) nhưng shop_info.name ≠ tên đăng nhập (email) ⇒ KHÔNG ghép.
        const string Login = "tk@mail.com";
        for (var i = 1; i <= 20; i++) { Sh.Them(i); }
        Sh.Ten = "Shop NHẦM";
        _k.Sv.Results.UpsertShopsTheoKieu(_k.Acc, new[] { new ShopListItem(Sh.ShopId.ToString(), "Shop NHẦM", Login) }, KieuDangNhap.VaoThang);
        _k.Sv.Results.DatSpBat(_k.Acc, Login, true);
        _k.Hub.ShopCheckDon.Add(new ShopCheckDonTrenHub(5, "tk", Login));    // ứng viên "đúng username" — nhưng sai SHOP

        await _k.ChayToiKhiXong(Login);

        Assert.NotEmpty(_k.Hub.Sp);                            // vẫn ĐẨY (shop_id trùng là đủ)
        Assert.NotNull(_k.D(Login).SpSyncAt);
        Assert.False(_k.D(Login).SpTenKhop);
        Assert.Empty(_k.Hub.DaGhep);                           // đột biến "bỏ chốt tên khớp" đỏ ở đây
        Assert.True(_k.CoLog("ghép tay trong Product Man"));

        // Nhánh "thử ghép lại" (sau 25 giờ) cũng KHÔNG ghép; nhánh tới hạn đồng bộ tự động cũng không.
        _k.Dh.Tien(TimeSpan.FromHours(25));
        await _k.Vong(seed: 51).DuocDongBoAsync(Login, GheKit.NganSachMacDinh, default);
        Assert.Empty(_k.Hub.DaGhep);
        _k.Dh.Tien(TimeSpan.FromDays(15));
        await _k.ChayToiKhiXong(Login);
        Assert.Empty(_k.Hub.DaGhep);
    }
}
