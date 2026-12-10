using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.App.Views;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Kiểu tài khoản "VÀO THẲNG banhang"</b> (<see cref="KieuDangNhap.VaoThang"/>) — plan
/// <c>plans/2026-11-27-vao-thang-banhang-check-don.md</c>. App mở Brave tại <c>banhang.shopee.vn</c>, ĐỨNG CHỜ người
/// dùng tự đăng nhập, rồi chạy check đơn trên đúng MỘT shop đọc từ API <c>shop_info</c>.
/// <para>Năm nhóm mệnh đề, theo thứ tự dễ hỏng:</para>
/// <list type="number">
/// <item><b>DB</b>: cột <c>login_type</c> (migration DB cũ, hai chiều, giá trị lạ → subaccount) + <c>account_shops.shop_id</c>.</item>
/// <item><b>Hàm thuần</b>: gói lệnh, chuẩn hoá 1 shop, bảng quyết định, câu chặn tính năng.</item>
/// <item><b>Cầu nối thật</b> (<see cref="BridgeTestRig"/>): vào thẳng gửi <c>gotoSellerHome</c> (không phải
/// <c>gotoSellerCentre</c>), chờ theo LÁT, không đăng nhập lại; ba lệnh cấp shop mang <c>direct:true</c>; <b>gói tin
/// của subaccount KHÔNG đổi một byte</b>.</item>
/// <item><b>Form/ViewModel</b>: lưu không mật khẩu, đổi kiểu → từ chối khi phiên giữ hồ sơ / dọn hồ sơ khi rảnh, chặn
/// KM·Combo·Flash ở cửa vào.</item>
/// <item><b>Khoá khớp với extension</b>: URL trang chủ, tên lệnh, đường dẫn API.</item>
/// </list>
/// </summary>
public class VaoThangBanHangTests
{
    // ══════════════════════════════════════ 1. DB ══════════════════════════════════════

    [Fact]
    public void KieuDangNhapDb_HaiChieu_VaGiaTriLaVeSubaccount()
    {
        Assert.Equal("subaccount", KieuDangNhapDb.ToDb(KieuDangNhap.Subaccount));
        Assert.Equal("vao_thang", KieuDangNhapDb.ToDb(KieuDangNhap.VaoThang));

        Assert.Equal(KieuDangNhap.Subaccount, KieuDangNhapDb.TuDb("subaccount"));
        Assert.Equal(KieuDangNhap.VaoThang, KieuDangNhapDb.TuDb("vao_thang"));
        Assert.Equal(KieuDangNhap.VaoThang, KieuDangNhapDb.TuDb("  VAO_THANG "));

        // GIÁ TRỊ LẠ → Subaccount (KHÔNG đoán thành "vào thẳng": đoán sai là tài khoản cũ bị phóng ra trang đăng nhập
        // rồi đứng chờ người dùng, hỏng lặng).
        Assert.Equal(KieuDangNhap.Subaccount, KieuDangNhapDb.TuDb(null));
        Assert.Equal(KieuDangNhap.Subaccount, KieuDangNhapDb.TuDb(""));
        Assert.Equal(KieuDangNhap.Subaccount, KieuDangNhapDb.TuDb("   "));
        Assert.Equal(KieuDangNhap.Subaccount, KieuDangNhapDb.TuDb("1"));
        Assert.Equal(KieuDangNhap.Subaccount, KieuDangNhapDb.TuDb("VaoThang")); // tên enum KHÔNG phải giá trị lưu
        Assert.Equal(KieuDangNhap.Subaccount, KieuDangNhapDb.TuDb("linh-tinh"));
    }

    [Fact]
    public void Account_MacDinhLaSubaccount()
        => Assert.Equal(KieuDangNhap.Subaccount, new Account().KieuDangNhap);

    [Fact]
    public void AccountRepository_LuuVaDocKieuDangNhap_HaiChieu()
    {
        using var temp = new TempDatabase();
        var repo = new AccountRepository(temp.Open());

        var a = new Account { Email = "tk-thuong", Password = "p" };
        var b = new Account { Email = "tk-vao-thang", Password = "", KieuDangNhap = KieuDangNhap.VaoThang };
        repo.Insert(a);
        repo.Insert(b);

        Assert.Equal(KieuDangNhap.Subaccount, repo.GetById(a.Id)!.KieuDangNhap);
        Assert.Equal(KieuDangNhap.VaoThang, repo.GetById(b.Id)!.KieuDangNhap);
        var tatCa = repo.GetAll().ToDictionary(x => x.Email, x => x.KieuDangNhap);
        Assert.Equal(KieuDangNhap.Subaccount, tatCa["tk-thuong"]);
        Assert.Equal(KieuDangNhap.VaoThang, tatCa["tk-vao-thang"]);

        // Update đổi được cả hai chiều.
        b.KieuDangNhap = KieuDangNhap.Subaccount;
        a.KieuDangNhap = KieuDangNhap.VaoThang;
        repo.Update(a);
        repo.Update(b);
        Assert.Equal(KieuDangNhap.VaoThang, repo.GetById(a.Id)!.KieuDangNhap);
        Assert.Equal(KieuDangNhap.Subaccount, repo.GetById(b.Id)!.KieuDangNhap);
    }

    [Fact]
    public void Database_DbCuKhongCoCotLoginType_ThemCotVaMoiDongCuLaSubaccount()
    {
        using var temp = new TempDatabase();
        var cs = new SqliteConnectionStringBuilder { DataSource = temp.Path }.ToString();
        using (var conn = new SqliteConnection(cs))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            // Schema accounts CŨ: KHÔNG có login_type (cũng không có account_shops.shop_id).
            cmd.CommandText = @"
CREATE TABLE accounts (
    Id INTEGER PRIMARY KEY AUTOINCREMENT, Email TEXT NOT NULL, Password TEXT NOT NULL, Phone TEXT, Cookie TEXT,
    Note TEXT, Status TEXT NOT NULL, CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
INSERT INTO accounts (Email, Password, Status, CreatedAt, UpdatedAt)
VALUES ('cu@mail.com', 'mk', 'HoatDong', '2020-01-01T00:00:00.0000000', '2020-01-01T00:00:00.0000000');";
            cmd.ExecuteNonQuery();
        }

        var db = temp.Open(); // chạy migration
        var repo = new AccountRepository(db);
        var cu = Assert.Single(repo.GetAll());
        Assert.Equal("cu@mail.com", cu.Email);
        Assert.Equal(KieuDangNhap.Subaccount, cu.KieuDangNhap); // dòng cũ nhận DEFAULT 'subaccount'

        // Mở lần hai (idempotent) + đổi kiểu rồi đọc lại được.
        var db2 = temp.Open();
        var repo2 = new AccountRepository(db2);
        cu.KieuDangNhap = KieuDangNhap.VaoThang;
        repo2.Update(cu);
        Assert.Equal(KieuDangNhap.VaoThang, repo2.GetById(cu.Id)!.KieuDangNhap);

        // account_shops.shop_id cũng được thêm (bảng account_shops tạo mới ở Initialize).
        using var conn2 = db2.OpenConnection();
        using var pragma = conn2.CreateCommand();
        pragma.CommandText = "PRAGMA table_info(account_shops);";
        var cot = new List<string>();
        using (var r = pragma.ExecuteReader())
        {
            while (r.Read()) { cot.Add(r.GetString(1)); }
        }
        Assert.Contains("shop_id", cot);
    }

    [Fact]
    public void AccountRepository_GiaTriLaTrongCot_DocRaSubaccount()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var repo = new AccountRepository(db);
        var a = new Account { Email = "la@mail.com", Password = "p", KieuDangNhap = KieuDangNhap.VaoThang };
        repo.Insert(a);

        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE accounts SET login_type = 'gia-tri-la' WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", a.Id);
            cmd.ExecuteNonQuery();
        }

        Assert.Equal(KieuDangNhap.Subaccount, repo.GetById(a.Id)!.KieuDangNhap);
    }

    [Fact]
    public void UpsertShops_ShopId_ChiGhiKhiDuocYeuCau_VaKhongBiXoaBoiLuotKhongGhi()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var results = new ResultsRepository(db);
        var shop = new ShopListItem("1843718137", "Shop Của Tôi", "tai.khoan.a");

        // Mặc định (subaccount): ShopId là rowKey của picker — KHÔNG ghi.
        results.UpsertShops(1, new[] { shop });
        Assert.Null(results.GetShopId(1, "tai.khoan.a"));

        // Vào thẳng: ghi shop_id thật.
        results.UpsertShops(1, new[] { shop }, ghiShopId: true);
        Assert.Equal("1843718137", results.GetShopId(1, "tai.khoan.a"));

        // Lượt KHÔNG ghi sau đó không xoá nó (COALESCE).
        results.UpsertShops(1, new[] { shop });
        Assert.Equal("1843718137", results.GetShopId(1, "tai.khoan.a"));

        // KHÔNG BAO GIỜ ghi đè: shop_id đã lưu là bằng chứng duy nhất để biết đăng nhập nhầm tài khoản. Một shop KHÁC ghi
        // sau (đường chặn ở phiên đã hỏng/bị bỏ qua) vẫn không được xoá nó.
        results.UpsertShops(1, new[] { shop with { ShopId = "999" } }, ghiShopId: true);
        Assert.Equal("1843718137", results.GetShopId(1, "tai.khoan.a"));

        // ShopId rỗng thì không ghi gì.
        results.UpsertShops(1, new[] { shop with { ShopId = "" } }, ghiShopId: true);
        Assert.Equal("1843718137", results.GetShopId(1, "tai.khoan.a"));

        // Dòng CHƯA có shop_id (NULL) thì ghi được: ghi lần đầu của shop vừa chuyển từ subaccount sang vào thẳng.
        results.UpsertShops(1, new[] { new ShopListItem("55", "Shop B", "tai.khoan.b") });
        Assert.Null(results.GetShopId(1, "tai.khoan.b"));
        results.UpsertShops(1, new[] { new ShopListItem("55", "Shop B", "tai.khoan.b") }, ghiShopId: true);
        Assert.Equal("55", results.GetShopId(1, "tai.khoan.b"));

        Assert.Null(results.GetShopId(1, "khong.co"));
        Assert.Null(results.GetShopId(1, ""));
    }

    [Fact]
    public void UpsertShopsTheoKieu_ChiVaoThangGhiShopId()
    {
        using var temp = new TempDatabase();
        var results = new ResultsRepository(temp.Open());
        var shop = new ShopListItem("321", "Shop", "tk.x");

        results.UpsertShopsTheoKieu(1, new[] { shop }, KieuDangNhap.Subaccount);
        Assert.Null(results.GetShopId(1, "tk.x"));

        results.UpsertShopsTheoKieu(1, new[] { shop }, KieuDangNhap.VaoThang);
        Assert.Equal("321", results.GetShopId(1, "tk.x"));
    }

    [StaFact]
    public void DoDanhSachShopVaoLuoi_TheoKieuCuaTaiKhoan_GhiShopIdChoVaoThang()
    {
        var (temp, services, vm, id) = DungVmCoTk("luoi-vt@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        vm.DoDanhSachShopVaoLuoi(id, new[] { new ShopListItem("777", "Shop VT", "luoi-vt@mail.com") });
        Assert.Equal("777", services.Results.GetShopId(id, "luoi-vt@mail.com"));

        var (temp2, services2, vm2, id2) = DungVmCoTk("luoi-sub@mail.com", KieuDangNhap.Subaccount);
        using var __ = temp2;
        vm2.DoDanhSachShopVaoLuoi(id2, new[] { new ShopListItem("888", "Shop Sub", "shop.sub") });
        Assert.Null(services2.Results.GetShopId(id2, "shop.sub"));
        Assert.Single(services2.Results.GetShops(id2)); // vẫn lưu shop, chỉ không ghi shop_id
    }

    // ══════════════════════════════════════ 2. Hàm thuần ══════════════════════════════════════

    private static string Json(object o) => JsonSerializer.Serialize(o);

    [Fact]
    public void GoiLenh_Subaccount_KhongDoiMotByte_VaVaoThangChiThemDirect()
    {
        // Subaccount: ĐÚNG khuôn cũ, KHÔNG có `direct`.
        Assert.Equal("{\"action\":\"readShopList\"}", Json(VaoThangBanHang.LenhDocDanhSachShop(false)));
        Assert.Equal("{\"action\":\"openShopDetail\",\"shopId\":\"111\"}", Json(VaoThangBanHang.LenhMoChiTietShop("111", false)));
        Assert.Equal("{\"action\":\"closeShopTab\"}", Json(VaoThangBanHang.LenhDongTabShop(false)));

        // Vào thẳng: cùng gói + direct:true.
        Assert.Equal("{\"action\":\"readShopList\",\"direct\":true}", Json(VaoThangBanHang.LenhDocDanhSachShop(true)));
        Assert.Equal("{\"action\":\"openShopDetail\",\"shopId\":\"111\",\"direct\":true}", Json(VaoThangBanHang.LenhMoChiTietShop("111", true)));
        Assert.Equal("{\"action\":\"closeShopTab\",\"direct\":true}", Json(VaoThangBanHang.LenhDongTabShop(true)));
        // Đợt 3: vào thẳng kèm shopId của shop đang chạy (extension kiểm lại shop khi về trang chủ); subaccount BỎ QUA shopId.
        Assert.Equal("{\"action\":\"closeShopTab\",\"direct\":true,\"shopId\":\"123\"}", Json(VaoThangBanHang.LenhDongTabShop(true, " 123 ")));
        Assert.Equal("{\"action\":\"closeShopTab\",\"direct\":true}", Json(VaoThangBanHang.LenhDongTabShop(true, "  ")));
        Assert.Equal("{\"action\":\"closeShopTab\"}", Json(VaoThangBanHang.LenhDongTabShop(false, "123")));

        Assert.Equal("{\"action\":\"gotoSellerHome\",\"waitMs\":60000}", Json(VaoThangBanHang.LenhVeTrangChuSeller(60000)));
    }

    [Fact]
    public void ChuanHoaShop_ChiMotShop_NhanLaTenDangNhap_TenLaTenShopInfo()
    {
        var doc = new[] { new ShopListItem("1843718137", "  Shop Của Tôi ", "") };
        var kq = VaoThangBanHang.ChuanHoaShop(doc, "  tai.khoan.a ");

        var shop = Assert.Single(kq);
        Assert.Equal("1843718137", shop.ShopId);
        Assert.Equal("Shop Của Tôi", shop.ShopName);
        Assert.Equal("tai.khoan.a", shop.LoginName); // NHÃN shop = tên đăng nhập (khoá prepare_daily / account_shops / GSheet)
    }

    [Fact]
    public void ChuanHoaShop_TenRongThiLayTenDangNhap_VaKhongDocDuocThiRong()
    {
        var thieuTen = VaoThangBanHang.ChuanHoaShop(new[] { new ShopListItem("5", "", "") }, "tk.a");
        Assert.Equal("tk.a", Assert.Single(thieuTen).ShopName);

        Assert.Empty(VaoThangBanHang.ChuanHoaShop(Array.Empty<ShopListItem>(), "tk.a"));
        // Dòng không có shop_id thì không dùng được.
        Assert.Empty(VaoThangBanHang.ChuanHoaShop(new[] { new ShopListItem("", "X", "") }, "tk.a"));
        // Nhiều dòng (không xảy ra, nhưng đừng nổ): chỉ lấy MỘT.
        Assert.Single(VaoThangBanHang.ChuanHoaShop(
            new[] { new ShopListItem("1", "A", ""), new ShopListItem("2", "B", "") }, "tk.a"));
    }

    [Fact]
    public void QuyetDinhSauThuVaoThang_MaTran_KhongBaoGioDangNhapLai()
    {
        Assert.Equal(HanhDongSauThuSach.ChayTiep, OrdersBridgeSession.QuyetDinhSauThuVaoThang(KetQuaSso.Ok));
        Assert.Equal(HanhDongSauThuSach.DungVongCaptcha, OrdersBridgeSession.QuyetDinhSauThuVaoThang(KetQuaSso.Captcha));
        // Loi / Treo → báo lỗi chờ người dùng bấm Chạy lại — KHÔNG phải DangNhapLai (không Playwright/Hotmail).
        Assert.Equal(HanhDongSauThuSach.BaoLoi, OrdersBridgeSession.QuyetDinhSauThuVaoThang(KetQuaSso.Loi));
        Assert.Equal(HanhDongSauThuSach.BaoLoi, OrdersBridgeSession.QuyetDinhSauThuVaoThang(KetQuaSso.Treo));

        foreach (var ket in Enum.GetValues<KetQuaSso>())
        {
            Assert.NotEqual(HanhDongSauThuSach.DangNhapLai, OrdersBridgeSession.QuyetDinhSauThuVaoThang(ket));
        }

        // Bảng subaccount KHÔNG đổi: Loi ở lượt đầu vẫn là DangNhapLai.
        Assert.Equal(HanhDongSauThuSach.DangNhapLai, OrdersBridgeSession.QuyetDinhSauThuBanSach(KetQuaSso.Loi, daFallback: false));
    }

    [Fact]
    public void CauChanTinhNang_ChiChanVaoThang()
    {
        Assert.Null(VaoThangBanHang.CauChanTinhNang(KieuDangNhap.Subaccount, "KM của Shop"));
        var cau = VaoThangBanHang.CauChanTinhNang(KieuDangNhap.VaoThang, "KM của Shop");
        Assert.NotNull(cau);
        Assert.Contains("chưa hỗ trợ KM của Shop", cau);
    }

    [Fact]
    public void HangSoThoiGian_DangNhapTayLaMuoiLamPhut_LatNganHonHanRutNgan()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), OrdersBridgeChannel.ChoChang.DangNhapTay);
        // Lát + biên PHẢI nhỏ hơn hạn rút ngắn khi cầu nối đứt (90s) — nếu không, lần đứt đầu tiên vẫn giết lát đang chờ
        // trước khi lát tự hết, và lý do cắt lát mất tác dụng.
        Assert.True(OrdersBridgeChannel.ChoChang.LatChoDangNhapTay + OrdersBridgeChannel.ChoChang.BienLatChoDangNhapTay
                    <= OrdersBridgeChannel.ChoNoiLai);
        Assert.True(OrdersBridgeChannel.ChoChang.LatChoDangNhapTay < OrdersBridgeChannel.ChoChang.DangNhapTay);
    }

    [Fact]
    public void ShopMotShop_TimViTriVaGhepConLai_KhongLapLaiShopDaChay()
    {
        var shops = VaoThangBanHang.ChuanHoaShop(new[] { new ShopListItem("7", "Shop", "") }, "tk.a");

        // Mốc "shop đã check cuối" = nhãn (tên đăng nhập) → khớp vị trí 0 = shop CUỐI ⇒ vòng sau bắt đầu lại từ shop 1.
        Assert.Equal(0, OrdersBridgeSession.TimViTriShop(shops, "tk.a"));
        Assert.Equal(-1, OrdersBridgeSession.TimViTriShop(shops, "tk.khac"));

        // Mở lại trình duyệt giữa vòng: shop đã đụng tới thì KHÔNG chạy lại, cũng không mất tích.
        var ghep = OrdersBridgeSession.GhepShopConLai(shops, shops, new HashSet<string> { "7" });
        Assert.Empty(ghep.ConLai);
        Assert.Empty(ghep.BienMat);

        // Shop cuối + closeShopTab hỏng ⇒ vòng kết thúc êm (KHÔNG mở lại trình duyệt).
        Assert.Equal(KhiMatPicker.KetThucBinhThuong,
            OrdersBridgeSession.QuyetDinhKhiMatPicker(conShopChuaChay: false, soLanDaMoLai: 0, captcha: false));
    }

    // ══════════════════════════════════════ 3. Cầu nối thật ══════════════════════════════════════

    private static async Task<JsonDocument> NhanAsync(BridgeTestRig rig, TimeSpan? timeout = null)
        => await rig.NhanLenhAsync(timeout ?? TimeSpan.FromSeconds(10), boQuaPing: true);

    [Fact]
    public async Task VaoThangQuaCauNoi_GuiGotoSellerHome_KhongPhaiGotoSellerCentre_RoiVaoDuocThiOk()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.VaoThangQuaCauNoiAsync(rig.Channel, rig.Log, CancellationToken.None);

        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("gotoSellerHome", lenh.RootElement.GetProperty("action").GetString());
            // Lát đầu = LatChoDangNhapTay (60s), KHÔNG phải cả 15 phút (xem xmldoc hằng).
            Assert.Equal((int)OrdersBridgeChannel.ChoChang.LatChoDangNhapTay.TotalMilliseconds,
                lenh.RootElement.GetProperty("waitMs").GetInt32());
        }
        await rig.GuiAsync(new { action = "atSellerCentre" });

        var kq = await chay;
        Assert.Equal(KetQuaSso.Ok, kq.Ket);
        Assert.Null(kq.LyDo);
        Assert.False(rig.Channel.CaptchaSeen);
        Assert.True(rig.CoLog("ĐANG CHỜ BẠN tự đăng nhập banhang.shopee.vn"));
    }

    [Fact]
    public async Task VaoThangQuaCauNoi_NguoiDungChuaDangNhapXong_GuiLaiLatKe_RoiVaoDuoc()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.VaoThangQuaCauNoiAsync(rig.Channel, rig.Log, CancellationToken.None,
            hanDangNhap: TimeSpan.FromSeconds(20),
            latCho: TimeSpan.FromMilliseconds(300), bienLat: TimeSpan.FromMilliseconds(200));

        using (var lat1 = await NhanAsync(rig))
        {
            Assert.Equal("gotoSellerHome", lat1.RootElement.GetProperty("action").GetString());
            Assert.Equal(300, lat1.RootElement.GetProperty("waitMs").GetInt32());
        }
        // Người dùng còn đang gõ mã: extension im lặng hết lát (không error, không captcha) → C# GỬI LẠI lát kế.
        using (var lat2 = await NhanAsync(rig))
        {
            Assert.Equal("gotoSellerHome", lat2.RootElement.GetProperty("action").GetString());
        }
        await rig.GuiAsync(new { action = "atSellerCentre" });

        var kq = await chay;
        Assert.Equal(KetQuaSso.Ok, kq.Ket);
        Assert.True(rig.CoLog("Vẫn đang chờ bạn đăng nhập"));
    }

    [Fact]
    public async Task VaoThangQuaCauNoi_HetTongHan_TraLoiRoRang_KhongDangNhapLai()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var kq = await OrdersBridgeSession.VaoThangQuaCauNoiAsync(rig.Channel, rig.Log, CancellationToken.None,
            hanDangNhap: TimeSpan.FromMilliseconds(900),
            latCho: TimeSpan.FromMilliseconds(300), bienLat: TimeSpan.FromMilliseconds(100));

        Assert.Equal(KetQuaSso.Loi, kq.Ket);
        Assert.Contains("Chưa đăng nhập banhang.shopee.vn xong", kq.LyDo);
        Assert.Contains("bấm Chạy lại", kq.LyDo);
        Assert.Equal(HanhDongSauThuSach.BaoLoi, OrdersBridgeSession.QuyetDinhSauThuVaoThang(kq.Ket));

        // Mọi lệnh đã gửi đều là gotoSellerHome — KHÔNG có lệnh nào khác (không gotoSellerCentre).
        var soLenh = 0;
        while (true)
        {
            JsonDocument lenh;
            try { lenh = await NhanAsync(rig, TimeSpan.FromMilliseconds(300)); }
            catch (OperationCanceledException) { break; }
            using (lenh)
            {
                Assert.Equal("gotoSellerHome", lenh.RootElement.GetProperty("action").GetString());
                soLenh++;
            }
        }
        // ≥1 chứ KHÔNG ≥2: số lát phụ thuộc đồng hồ (máy đang tải thì lát đầu hết hạn muộn, tổng hạn cạn trước khi kịp
        // gửi lát hai — bản đầu đòi ≥2 và đỏ lác đác khi chạy song song cả bộ). Việc GỬI LẠI lát kế đã có test riêng,
        // tất định: VaoThangQuaCauNoi_NguoiDungChuaDangNhapXong_GuiLaiLatKe_RoiVaoDuoc.
        Assert.True(soLenh >= 1, $"Phải gửi ít nhất một lát, thực tế {soLenh}.");
    }

    [Fact]
    public async Task VaoThangQuaCauNoi_Captcha_TraCaptcha_KhongPhaiLoi()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.VaoThangQuaCauNoiAsync(rig.Channel, rig.Log, CancellationToken.None);

        using (await NhanAsync(rig)) { }
        await rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify/traffic" });

        var kq = await chay;
        Assert.Equal(KetQuaSso.Captcha, kq.Ket);
        Assert.True(rig.Channel.CaptchaSeen);
        Assert.Equal(HanhDongSauThuSach.DungVongCaptcha, OrdersBridgeSession.QuyetDinhSauThuVaoThang(kq.Ket));
    }

    [Fact]
    public async Task VaoThangQuaCauNoi_ExtensionBaoLoi_TraLoiKemLyDo()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.VaoThangQuaCauNoiAsync(rig.Channel, rig.Log, CancellationToken.None);

        using (await NhanAsync(rig)) { }
        await rig.GuiAsync(new { action = "error", message = "không thấy tab banhang" });

        var kq = await chay;
        Assert.Equal(KetQuaSso.Loi, kq.Ket);
        Assert.Contains("không thấy tab banhang", kq.LyDo);
        Assert.Equal(HanhDongSauThuSach.BaoLoi, OrdersBridgeSession.QuyetDinhSauThuVaoThang(kq.Ket));
    }

    [Fact]
    public async Task VaoThangQuaCauNoi_CauNoiDutGiuaLat_NoiLaiRoiGuiLai_KhongChetOan()
    {
        // Đúng ca thật khiến phải cắt lát: cầu nối đứt giữa lúc người dùng đang đăng nhập. Một chặng 15 phút sẽ bị rút
        // xuống 90s rồi chết; theo lát thì lát hỏng chỉ là một lần gửi lại.
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.VaoThangQuaCauNoiAsync(rig.Channel, rig.Log, CancellationToken.None,
            hanDangNhap: TimeSpan.FromSeconds(30),
            latCho: TimeSpan.FromMilliseconds(800), bienLat: TimeSpan.FromMilliseconds(200));

        using (await NhanAsync(rig)) { }
        await rig.NgatKetNoiAsync();
        await rig.NoiLaiAsync();

        using (var lat2 = await NhanAsync(rig, TimeSpan.FromSeconds(15)))
        {
            Assert.Equal("gotoSellerHome", lat2.RootElement.GetProperty("action").GetString());
        }
        await rig.GuiAsync(new { action = "atSellerCentre" });

        Assert.Equal(KetQuaSso.Ok, (await chay).Ket);
    }

    private const string ShopInfoJson = """[{"rowKey":"1843718137","name":"Shop Của Tôi","login":""}]""";

    [Fact]
    public async Task DocDanhSachShop_VaoThang_GuiDirect_ChuanHoaMotShop_BanCallbackMotLan()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var lanBan = 0;
        IReadOnlyList<ShopListItem>? nhan = null;
        var chay = OrdersBridgeSession.DocDanhSachShopAsync(rig.Channel, s => { lanBan++; nhan = s; },
            CancellationToken.None, vaoThang: true, tenDangNhap: "tai.khoan.a");

        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("""{"action":"readShopList","direct":true}""", lenh.RootElement.GetRawText());
        }
        await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = ShopInfoJson });

        var shops = await chay;
        var shop = Assert.Single(shops);
        Assert.Equal("1843718137", shop.ShopId);
        Assert.Equal("Shop Của Tôi", shop.ShopName);
        Assert.Equal("tai.khoan.a", shop.LoginName);
        Assert.Equal(1, lanBan);
        Assert.Same(shops, nhan);
    }

    [Fact]
    public async Task DocDanhSachShop_VaoThang_KhongDocDuocShopInfo_TraRong()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.DocDanhSachShopAsync(rig.Channel, null, CancellationToken.None,
            vaoThang: true, tenDangNhap: "tai.khoan.a");
        using (await NhanAsync(rig)) { }
        await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = "[]" });

        Assert.Empty(await chay);
    }

    [Fact]
    public async Task DocDanhSachShop_Subaccount_GoiTinKhongDoi_VaKhongChuanHoa()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.DocDanhSachShopAsync(rig.Channel, null, CancellationToken.None);

        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("""{"action":"readShopList"}""", lenh.RootElement.GetRawText()); // KHÔNG có direct
        }
        await rig.GuiAsync(new
        {
            action = "pageData",
            kind = "shopList",
            data = """[{"rowKey":"111","name":"Shop Một","login":"shop.mot"},{"rowKey":"222","name":"Shop Hai","login":"shop.hai"}]""",
        });

        var shops = await chay;
        Assert.Equal(2, shops.Count); // KHÔNG bị cắt còn 1 shop
        Assert.Equal("shop.mot", shops[0].LoginName);
    }

    [Fact]
    public async Task MoChiTietShop_GoiTin_VaoThangCoDirect_SubaccountKhong()
    {
        await using var rig = await BridgeTestRig.StartAsync();

        var thuong = OrdersBridgeSession.MoChiTietShopAsync(rig.Channel, "111", vaoThang: false, CancellationToken.None);
        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("""{"action":"openShopDetail","shopId":"111"}""", lenh.RootElement.GetRawText());
        }
        await rig.GuiAsync(new { action = "shopOpened" });
        Assert.Equal("ok", await thuong);

        var thang = OrdersBridgeSession.MoChiTietShopAsync(rig.Channel, "111", vaoThang: true, CancellationToken.None);
        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("""{"action":"openShopDetail","shopId":"111","direct":true}""", lenh.RootElement.GetRawText());
        }
        await rig.GuiAsync(new { action = "shopOpened" });
        Assert.Equal("ok", await thang);
    }

    [Fact]
    public async Task MoChiTietShop_VaoThang_RoiVerify_TraCaptcha()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.MoChiTietShopAsync(rig.Channel, "111", vaoThang: true, CancellationToken.None);
        using (await NhanAsync(rig)) { }
        await rig.GuiAsync(new { action = "captcha", message = "https://banhang.shopee.vn/verify" });

        Assert.Equal("captcha", await chay);
        Assert.True(rig.Channel.CaptchaSeen);
    }

    private static ShopFlowRunner TaoFlow(BridgeTestRig rig)
        => new(rig.Channel, rig.Log, invoiceDir: null, province: "Thanh Hóa",
            syncCallback: null, finalDoneSns: null, onOrderPrepared: null,
            returnCountLast: null, saveReturnCount: null, saveReturnCodes: null);

    [Fact]
    public async Task DongTabShop_GoiTin_VaoThangCoDirect_SubaccountKhong()
    {
        await using var rig = await BridgeTestRig.StartAsync();

        var flow = TaoFlow(rig);
        Assert.False(flow.VaoThang); // mặc định = subaccount
        var thuong = flow.DongTabShopAsync(CancellationToken.None, TimeSpan.FromSeconds(5));
        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("""{"action":"closeShopTab"}""", lenh.RootElement.GetRawText());
        }
        await rig.GuiAsync(new { action = "shopTabClosed", ok = true });
        Assert.Equal(KetQuaVePicker.VeDuoc, await thuong);

        flow.VaoThang = true;
        var thang = flow.DongTabShopAsync(CancellationToken.None, TimeSpan.FromSeconds(5));
        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("""{"action":"closeShopTab","direct":true}""", lenh.RootElement.GetRawText());
        }
        await rig.GuiAsync(new { action = "shopTabClosed", ok = true });
        Assert.Equal(KetQuaVePicker.VeDuoc, await thang);
    }

    [Fact]
    public async Task DongTabShop_VaoThang_KemShopIdCuaShopDangChay()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var flow = TaoFlow(rig);
        flow.VaoThang = true;
        flow.ShopIdVaoThang = "1843718137";

        var chay = flow.DongTabShopAsync(CancellationToken.None, TimeSpan.FromSeconds(5));
        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("""{"action":"closeShopTab","direct":true,"shopId":"1843718137"}""", lenh.RootElement.GetRawText());
        }
        await rig.GuiAsync(new { action = "shopTabClosed", ok = true });
        Assert.Equal(KetQuaVePicker.VeDuoc, await chay);

        // Subaccount: shopId (nếu ai đó lỡ đặt) KHÔNG được lọt vào gói.
        flow.VaoThang = false;
        var chay2 = flow.DongTabShopAsync(CancellationToken.None, TimeSpan.FromSeconds(5));
        using (var lenh = await NhanAsync(rig))
        {
            Assert.Equal("""{"action":"closeShopTab"}""", lenh.RootElement.GetRawText());
        }
        await rig.GuiAsync(new { action = "shopTabClosed", ok = true });
        Assert.Equal(KetQuaVePicker.VeDuoc, await chay2);
    }

    [Fact]
    public async Task DongTabShop_VaoThang_ExtensionBaoOkFalse_KhongMoLaiVoHan_TraPickerHong()
    {
        // closeShopTab ok:false ở chế độ vào thẳng = "mất picker" như nhánh thường: thử đủ SoLanThuDongTabShop lượt rồi
        // trả PickerHong (vòng một shop xử êm — xem QuyetDinhKhiMatPicker), KHÔNG quay vòng vô hạn.
        await using var rig = await BridgeTestRig.StartAsync();
        var flow = TaoFlow(rig);
        flow.VaoThang = true;

        var chay = flow.DongTabShopAsync(CancellationToken.None, TimeSpan.FromSeconds(5));
        for (var lan = 0; lan < ShopFlowRunner.SoLanThuDongTabShop; lan++)
        {
            using var lenh = await NhanAsync(rig);
            Assert.Equal("""{"action":"closeShopTab","direct":true}""", lenh.RootElement.GetRawText());
            await rig.GuiAsync(new { action = "shopTabClosed", ok = false });
        }

        Assert.Equal(KetQuaVePicker.PickerHong, await chay);
    }

    // ══════════════════════════════════════ 4. Form / ViewModel ══════════════════════════════════════

    [Fact]
    public void Save_VaoThang_KhongMatKhau_VanLuu_VaDocLaiDuocKieu()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var vm = new AccountsViewModel(services);

        vm.AddCommand.Execute(null);
        vm.EditEmail = "shop.rieng.a";
        vm.EditPassword = "";
        vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        Assert.True(vm.EditLaVaoThang);
        Assert.False(vm.EditLaSubaccount);
        vm.SaveCommand.Execute(null);

        Assert.Null(vm.ErrorMessage);
        var luu = Assert.Single(services.Accounts.GetAll());
        Assert.Equal(KieuDangNhap.VaoThang, luu.KieuDangNhap);
        Assert.Equal(KieuDangNhap.VaoThang, vm.EditKieuDangNhap); // form nạp lại đúng kiểu
    }

    [Fact]
    public void Save_Subaccount_KhongMatKhau_VanBaoLoi_KhongGhiDb()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        var vm = new AccountsViewModel(services);

        vm.AddCommand.Execute(null);
        vm.EditEmail = "sub.a";
        vm.EditPassword = "";
        Assert.Equal(KieuDangNhap.Subaccount, vm.EditKieuDangNhap); // mặc định
        vm.SaveCommand.Execute(null);

        Assert.Equal("Mật khẩu không được để trống.", vm.ErrorMessage);
        Assert.Empty(services.Accounts.GetAll());
    }

    [Fact]
    public void Save_VaoThang_TenDangNhapVanBatBuocVaKhongTrung()
    {
        using var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        services.Accounts.Insert(new Account { Email = "da.co", Password = "p" });
        var vm = new AccountsViewModel(services);

        vm.AddCommand.Execute(null);
        vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        vm.EditEmail = "";
        vm.SaveCommand.Execute(null);
        Assert.NotNull(vm.ErrorMessage);

        vm.EditEmail = "DA.CO"; // trùng (không phân biệt hoa/thường)
        vm.SaveCommand.Execute(null);
        Assert.Contains("đã tồn tại", vm.ErrorMessage);
        Assert.Single(services.Accounts.GetAll());
    }

    [Fact]
    public void CauTuChoiDoiKieuDangNhap_MaTran()
    {
        var S = KieuDangNhap.Subaccount;
        var V = KieuDangNhap.VaoThang;

        Assert.Null(AccountsViewModel.CauTuChoiDoiKieuDangNhap(S, S, phienDangChay: true, dangGiuHoSo: true)); // không đổi
        Assert.Null(AccountsViewModel.CauTuChoiDoiKieuDangNhap(S, V, phienDangChay: false, dangGiuHoSo: false)); // rảnh
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiDoiKieuDangNhap(S, V, phienDangChay: true, dangGiuHoSo: false));
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiDoiKieuDangNhap(V, S, phienDangChay: false, dangGiuHoSo: true));
    }

    private static (TempDatabase Temp, AppServices Services, AccountsViewModel Vm, long Id) DungVmCoTk(
        string email, KieuDangNhap kieu)
    {
        var temp = new TempDatabase();
        var services = new AppServices(temp.Path);
        services.Accounts.Insert(new Account { Email = email, Password = "p", KieuDangNhap = kieu });
        var id = services.Accounts.GetAll().First(a => a.Email == email).Id;
        var vm = new AccountsViewModel(services);
        vm.SelectedRow = vm.Accounts.First(a => a.Email == email);
        return (temp, services, vm, id);
    }

    [StaFact]
    public void Save_DoiKieu_KhiLatCatCuaTaiKhoanDangChay_TuChoi_KhongGhiGiKhongDonHoSo()
    {
        var (temp, services, vm, id) = DungVmCoTk("doi-kieu-ban@mail.com", KieuDangNhap.Subaccount);
        using var _ = temp;
        var daDon = 0;
        vm.DonHoSoTrinhDuyet = (dir, log) => { daDon++; return true; };
        vm.DatTenLatCatChoTest("Mở list shop", id, giuCauNoi: true); // lát cắt của CHÍNH tài khoản này đang giữ hồ sơ

        vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        vm.SaveCommand.Execute(null);

        Assert.Contains("Dừng phiên", vm.ErrorMessage);
        Assert.Equal(KieuDangNhap.Subaccount, services.Accounts.GetById(id)!.KieuDangNhap); // chưa ghi gì
        Assert.Equal(0, daDon);
    }

    [StaFact]
    public void Save_DoiKieu_LatCatCuaTaiKhoanKhac_KhongChan()
    {
        var (temp, services, vm, id) = DungVmCoTk("doi-kieu-khac@mail.com", KieuDangNhap.Subaccount);
        using var _ = temp;
        vm.DonHoSoTrinhDuyet = (dir, log) => true;
        vm.DatTenLatCatChoTest("Mở list shop", id + 999, giuCauNoi: true); // lát cắt của tài khoản KHÁC

        vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        vm.SaveCommand.Execute(null);

        Assert.Null(vm.ErrorMessage);
        Assert.Equal(KieuDangNhap.VaoThang, services.Accounts.GetById(id)!.KieuDangNhap);
    }

    [StaFact]
    public void Save_DoiKieu_KhiRanh_LuuRoiDonDungHoSoCuaTaiKhoan()
    {
        var (temp, services, vm, id) = DungVmCoTk("doi-kieu-ranh@mail.com", KieuDangNhap.Subaccount);
        using var _ = temp;
        var daDon = new List<string>();
        vm.DonHoSoTrinhDuyet = (dir, log) => { daDon.Add(dir); return true; };
        services.Results.UpsertShops(id, new[] { new ShopListItem("1", "Shop Cũ", "shop.cu") }, ghiShopId: true);
        services.Accounts.SetLastCheckedShop(id, "shop.cu");

        vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        vm.SaveCommand.Execute(null);

        // Đổi kiểu THÀNH CÔNG ⇒ xoá dòng shop của kiểu cũ (+ shop_id của chúng) và mốc "shop check cuối".
        Assert.Empty(services.Results.GetShops(id));
        Assert.Null(services.Results.GetShopId(id, "shop.cu"));
        Assert.Null(services.Accounts.GetLastCheckedShop(id));

        Assert.Null(vm.ErrorMessage);
        Assert.Equal(KieuDangNhap.VaoThang, services.Accounts.GetById(id)!.KieuDangNhap);
        // Dọn CẢ hồ sơ chính lẫn hồ sơ xem (cửa sổ "Mở list shop"/"Mở shop" chạy trên hồ sơ riêng).
        var baseDir = Path.GetDirectoryName(services.Database.Path) ?? ".";
        Assert.Equal(new[]
        {
            BrowserProfilePaths.ForAccount(baseDir, id, BrowserLocator.LoaiHoSo),
            BrowserProfilePaths.ForAccountXem(baseDir, id, BrowserLocator.LoaiHoSo),
        }, daDon);
        Assert.Contains(services.Log.Snapshot("doi-kieu-ranh@mail.com"), e => e.Message.Contains("đã dọn hồ sơ trình duyệt"));

        // Đổi NGƯỢC lại cũng dọn.
        vm.EditKieuDangNhap = KieuDangNhap.Subaccount;
        vm.SaveCommand.Execute(null);
        Assert.Equal(4, daDon.Count);
        Assert.Equal(KieuDangNhap.Subaccount, services.Accounts.GetById(id)!.KieuDangNhap);
    }

    [StaFact]
    public void Save_DoiKieu_DonHoSoHong_BaoRaUi_KhongNuotIm()
    {
        var (temp, services, vm, id) = DungVmCoTk("doi-kieu-hong@mail.com", KieuDangNhap.Subaccount);
        using var _ = temp;
        services.Results.UpsertShops(id, new[] { new ShopListItem("1", "Shop Cũ", "shop.cu") });
        vm.DonHoSoTrinhDuyet = (dir, log) => false;

        vm.EditKieuDangNhap = KieuDangNhap.VaoThang;
        vm.SaveCommand.Execute(null);

        // Dọn HỎNG ⇒ KHÔNG lưu đổi kiểu (giữ kiểu cũ): kiểu mới mà hồ sơ còn cookie cũ là chấp nhận shop "sticky" sai.
        Assert.Equal(KieuDangNhap.Subaccount, services.Accounts.GetById(id)!.KieuDangNhap);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Contains("KHÔNG dọn được hồ sơ trình duyệt", vm.ErrorMessage);
        Assert.Contains("CHƯA đổi kiểu", vm.ErrorMessage);
        // Mọi thứ khác cũng không đổi: dòng shop của kiểu cũ còn nguyên.
        Assert.Single(services.Results.GetShops(id));
    }

    [StaFact]
    public void Save_KhongDoiKieu_KhongDonHoSo()
    {
        var (temp, services, vm, id) = DungVmCoTk("khong-doi@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        var daDon = 0;
        vm.DonHoSoTrinhDuyet = (dir, log) => { daDon++; return true; };

        vm.EditPassword = "mat-khau-moi"; // sửa ô khác, kiểu giữ nguyên
        vm.SaveCommand.Execute(null);

        Assert.Equal(0, daDon);
        Assert.Equal(KieuDangNhap.VaoThang, services.Accounts.GetById(id)!.KieuDangNhap);
    }

    [StaFact]
    public async Task ChayLatCat_TaiKhoanVaoThang_ChanKmComboFlash_TruocKhiDungDenKhoa()
    {
        var (temp, services, vm, id) = DungVmCoTk("chan-km@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        var soLanXinKhoa = 0;
        services.AcquireAccountLease = (login, ct) => { soLanXinKhoa++; return Task.FromResult(new OrdersLeaseResult(false, "MAY-KHAC")); };
        services.ReleaseAccountLease = login => Task.CompletedTask;
        var thanChay = 0;

        await vm.ChayLatCatAsync("KM của Shop", "bắt đầu", "đang chạy",
            (phien, login, ct) => { thanChay++; return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("x")); },
            accountIdChiDinh: id);

        Assert.Equal(0, thanChay);
        Assert.Equal(0, soLanXinKhoa); // chặn TRƯỚC khi đụng khoá xuyên máy / mượn hồ sơ
        Assert.Contains(services.Log.Snapshot("chan-km@mail.com"), e => e.Message.Contains("chưa hỗ trợ KM của Shop"));
        Assert.Contains("chưa hỗ trợ", vm.BusyStatus);
    }

    [StaFact]
    public async Task ChayLatCat_Subaccount_VaChoPhepVaoThang_VanDiQuaCuaVao()
    {
        // Đối chứng của test chặn: cùng lát cắt, tài khoản subaccount (hoặc lát cắt xin phép) PHẢI chạm tới cửa khoá
        // xuyên máy — nếu cổng chặn bị nới/siết nhầm thì một trong hai vế này đổi.
        var (temp, services, vm, id) = DungVmCoTk("cho-qua-sub@mail.com", KieuDangNhap.Subaccount);
        using var _ = temp;
        var soLanXinKhoa = 0;
        services.AcquireAccountLease = (login, ct) => { soLanXinKhoa++; return Task.FromResult(new OrdersLeaseResult(false, "MAY-KHAC")); };
        services.ReleaseAccountLease = login => Task.CompletedTask;

        await vm.ChayLatCatAsync("KM của Shop", "bắt đầu", "đang chạy",
            (phien, login, ct) => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("x")), accountIdChiDinh: id);
        Assert.Equal(1, soLanXinKhoa);

        var (temp2, services2, vm2, id2) = DungVmCoTk("cho-qua-vt@mail.com", KieuDangNhap.VaoThang);
        using var __ = temp2;
        var soLan2 = 0;
        services2.AcquireAccountLease = (login, ct) => { soLan2++; return Task.FromResult(new OrdersLeaseResult(false, "MAY-KHAC")); };
        services2.ReleaseAccountLease = login => Task.CompletedTask;
        await vm2.ChayLatCatAsync("Mở list shop", "bắt đầu", "đang chạy",
            (phien, login, ct) => Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("x")),
            accountIdChiDinh: id2, choPhepVaoThang: true);
        Assert.Equal(1, soLan2);
    }

    [StaFact]
    public async Task MoFormKm_TaiKhoanVaoThang_KhongMoHopThoai()
    {
        var (temp, services, vm, id) = DungVmCoTk("form-km-vt@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        var daMo = 0;
        vm.MoHopThoaiKm = k => { daMo++; return false; };

        await vm.MoFormKmCommand.ExecuteAsync(null);

        Assert.Equal(0, daMo);
        Assert.Contains(services.Log.Snapshot("form-km-vt@mail.com"), e => e.Message.Contains("chưa hỗ trợ KM / Combo / Flash Sale"));
    }

    [StaFact]
    public async Task NhipLichKm_BoQuaTaiKhoanVaoThang_NhungVanChayChoSubaccount()
    {
        var (temp, services, vm, id) = DungVmCoTk("nhip-vt@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        services.AcquireAccountLease = (login, ct) => Task.FromResult(new OrdersLeaseResult(false, "MAY-KHAC"));
        services.ReleaseAccountLease = login => Task.CompletedTask;
        services.KmConfig.Save(new KmConfig(id, TuDong: true, SoNgay: 1, PhanTram: 5, GioBatDau: "09:30", GioKetThuc: "10:30",
            LanChayCuoi: null, LanThuTuDong: null));

        var bayGio = new DateTime(2026, 8, 19, 2, 5, 0);
        await vm.NhipLichKmAsync(bayGio);

        // Tài khoản vào thẳng: không log, không đánh dấu đã thử.
        Assert.Empty(services.Log.Snapshot("nhip-vt@mail.com"));
        Assert.Null(services.KmConfig.Get(id).LanThuTuDong);

        // Đối chứng: cùng cấu hình trên tài khoản subaccount THÌ chạy (có log mở lượt, ghi mốc thử).
        var (temp2, services2, vm2, id2) = DungVmCoTk("nhip-sub@mail.com", KieuDangNhap.Subaccount);
        using var __ = temp2;
        services2.AcquireAccountLease = (login, ct) => Task.FromResult(new OrdersLeaseResult(false, "MAY-KHAC"));
        services2.ReleaseAccountLease = login => Task.CompletedTask;
        services2.KmConfig.Save(new KmConfig(id2, TuDong: true, SoNgay: 1, PhanTram: 5, GioBatDau: "09:30", GioKetThuc: "10:30",
            LanChayCuoi: null, LanThuTuDong: null));
        await vm2.NhipLichKmAsync(bayGio);
        Assert.NotEmpty(services2.Log.Snapshot("nhip-sub@mail.com"));
        Assert.NotNull(services2.KmConfig.Get(id2).LanThuTuDong);
    }

    [Fact]
    public void AccountRowViewModel_LaVaoThang_TheoKieu()
    {
        Assert.True(new AccountRowViewModel(new Account { KieuDangNhap = KieuDangNhap.VaoThang }).LaVaoThang);
        Assert.False(new AccountRowViewModel(new Account()).LaVaoThang);
    }

    [Fact]
    public void QuyetDinhShopVaoThang_MaTran()
    {
        var K = VaoThangBanHang.KetLuanShopVaoThang.KhacShopDaLuu;
        var D = VaoThangBanHang.KetLuanShopVaoThang.DungShopDaLuu;
        var L = VaoThangBanHang.KetLuanShopVaoThang.LanDau;

        // Chưa có shop_id (null / rỗng / khoảng trắng) = lần đầu: chấp nhận bất kỳ shop nào đọc được.
        Assert.Equal(L, VaoThangBanHang.QuyetDinhShopVaoThang(null, "111"));
        Assert.Equal(L, VaoThangBanHang.QuyetDinhShopVaoThang("", "111"));
        Assert.Equal(L, VaoThangBanHang.QuyetDinhShopVaoThang("   ", "111"));
        // Có rồi: trùng (sau Trim) = đúng shop; khác = ĐĂNG NHẬP NHẦM.
        Assert.Equal(D, VaoThangBanHang.QuyetDinhShopVaoThang("111", "111"));
        Assert.Equal(D, VaoThangBanHang.QuyetDinhShopVaoThang(" 111 ", "111 "));
        Assert.Equal(K, VaoThangBanHang.QuyetDinhShopVaoThang("111", "222"));
        // Đọc ra rỗng khi đã có shop_id ⇒ cũng KHÁC (không được coi là khớp).
        Assert.Equal(K, VaoThangBanHang.QuyetDinhShopVaoThang("111", ""));
        Assert.Equal(K, VaoThangBanHang.QuyetDinhShopVaoThang("111", null));
    }

    [Fact]
    public void CauShopKhacDaLuu_NoiRoTenVaHaiShopId()
    {
        var cau = VaoThangBanHang.CauShopKhacDaLuu(new ShopListItem("222", "Shop B", "tk"), " 111 ");
        Assert.Contains("Shop B", cau);
        Assert.Contains("222", cau);
        Assert.Contains("111", cau);
        Assert.Contains("Bấm 'Mở list shop' để mở trình duyệt rồi đăng xuất, đăng nhập đúng shop", cau);
        Assert.Contains("bấm 'Quên shop đã lưu'", cau);
        // Thứ tự có chủ đích: ĐÓNG cửa sổ Mở list shop TRƯỚC rồi mới bấm Quên (nút Quên từ chối khi cửa sổ còn mở).
        Assert.Contains("đóng cửa sổ Mở list shop trước", cau);
        Assert.True(cau.IndexOf("đóng cửa sổ Mở list shop trước", StringComparison.Ordinal)
                    < cau.IndexOf("bấm 'Quên shop đã lưu'", StringComparison.Ordinal), cau);
    }

    [Fact]
    public async Task DocDanhSachShop_VaoThang_ShopKhacShopIdDaLuu_Nem_VaKhongBanCallback()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var lanBan = 0;
        var chay = OrdersBridgeSession.DocDanhSachShopAsync(rig.Channel, s => lanBan++, CancellationToken.None,
            vaoThang: true, tenDangNhap: "tk.a", shopIdDaLuu: "999");
        using (await NhanAsync(rig)) { }
        await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = ShopInfoJson }); // shop 1843718137

        var ex = await Assert.ThrowsAsync<ShopVaoThangKhacException>(() => chay);
        Assert.Contains("1843718137", ex.Message);
        Assert.Contains("999", ex.Message);
        Assert.Equal(0, lanBan); // KHÔNG ghi DB
    }

    [Fact]
    public async Task DocDanhSachShop_VaoThang_DungShopIdDaLuu_HoacLanDau_BanCallback()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        foreach (var daLuu in new string?[] { "1843718137", null })
        {
            var lanBan = 0;
            var chay = OrdersBridgeSession.DocDanhSachShopAsync(rig.Channel, s => lanBan++, CancellationToken.None,
                vaoThang: true, tenDangNhap: "tk.a", shopIdDaLuu: daLuu);
            using (await NhanAsync(rig)) { }
            await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = ShopInfoJson });
            Assert.Single(await chay);
            Assert.Equal(1, lanBan);
        }
    }

    [Fact]
    public void NenNhuongKhungChoTaiKhoan_VaoThangKhongBaoGioNhuong_SubaccountDiDungLuatCu()
    {
        // Cấu hình KM tự động BẬT, chưa chạy lần nào, mốc vòng kế rơi giữa khung 01–04h ⇒ subaccount PHẢI nhường.
        var cf = new KmConfig(1, TuDong: true, SoNgay: 1, PhanTram: 5, GioBatDau: "09:30", GioKetThuc: "10:30",
            LanChayCuoi: null, LanThuTuDong: null);
        var bayGio = new DateTime(2026, 9, 1, 0, 30, 0);
        var moc = new DateTime(2026, 9, 1, 2, 0, 0);

        Assert.True(KmLichTuDong.NenNhuongKhung(cf, null, moc, bayGio)); // đối chứng: luật cũ có nhường
        Assert.True(KmLichTuDong.NenNhuongKhungTheoKieu(KieuDangNhap.Subaccount, cf, null, moc, bayGio));
        Assert.False(KmLichTuDong.NenNhuongKhungTheoKieu(KieuDangNhap.VaoThang, cf, null, moc, bayGio));
    }

    [StaFact]
    public void LenhHub_KmComboFlash_ChoTaiKhoanVaoThang_Failed_KemLyDo_KhongGhiLogTamDung()
    {
        var (temp, services, vm, id) = DungVmCoTk("hub-vt@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        foreach (var action in new[] { HanhDongLenhTuHub.ChayKm, HanhDongLenhTuHub.ChayCombo, HanhDongLenhTuHub.ChayFlash })
        {
            var (status, loi) = vm.XuLyLenhTuHub(action, id, "hub-vt@mail.com");
            Assert.Equal(KetQuaLenhTuHub.Failed, status);
            Assert.Contains("chưa hỗ trợ", loi);
        }
        var log = services.Log.Snapshot("hub-vt@mail.com");
        Assert.Contains(log, e => e.Message.Contains("TỪ CHỐI"));
        Assert.DoesNotContain(log, e => e.Message.Contains("Check đơn tạm dừng"));
        Assert.Null(services.Sessions.Get(id));
    }

    [Fact]
    public async Task VaoThangQuaCauNoi_HetTongHan_CauLoiKemLyDoShopInfoGanNhat()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        var chay = OrdersBridgeSession.VaoThangQuaCauNoiAsync(rig.Channel, rig.Log, CancellationToken.None,
            hanDangNhap: TimeSpan.FromSeconds(2), latCho: TimeSpan.FromMilliseconds(500), bienLat: TimeSpan.FromMilliseconds(100));

        using (await NhanAsync(rig)) { }
        await rig.GuiAsync(new { action = "loginWait", reason = "code=190000001 (tài khoản bị khoá)", url = "https://banhang.shopee.vn/account/signin" });

        var kq = await chay;
        Assert.Equal(KetQuaSso.Loi, kq.Ket);
        Assert.Contains("code=190000001 (tài khoản bị khoá)", kq.LyDo);
        Assert.Contains("signin", kq.LyDo);
        Assert.Contains("bấm Chạy lại", kq.LyDo);
    }

    // ══════════════ ĐỢT 3 ══════════════

    [Fact]
    public void GetShopIdCuaTaiKhoan_TraTheoTaiKhoan_KhongTheoNhan_VaBatThuongKhiNhieuShopId()
    {
        using var temp = new TempDatabase();
        var results = new ResultsRepository(temp.Open());
        Assert.Null(results.GetShopIdCuaTaiKhoan(1));

        results.UpsertShops(1, new[] { new ShopListItem("111", "Shop A", "tk.a") }, ghiShopId: true);
        Assert.Equal("111", results.GetShopIdCuaTaiKhoan(1));
        // KHÔNG phụ thuộc nhãn: tra bằng nhãn mới/hoa-thường khác (GetShopId) là rơi về null, theo tài khoản thì vẫn thấy.
        Assert.Null(results.GetShopId(1, "TK.A"));
        Assert.Equal("111", results.GetShopIdCuaTaiKhoan(1));

        // Cùng id ở hai nhãn = một shop (không bất thường).
        results.UpsertShops(1, new[] { new ShopListItem("111", "Shop A", "tk.a2") }, ghiShopId: true);
        Assert.Equal("111", results.GetShopIdCuaTaiKhoan(1));

        // Hai id KHÁC nhau = bất thường → chuỗi ghép (không bao giờ bằng một shop_id đọc được ⇒ phiên chặn).
        results.UpsertShops(1, new[] { new ShopListItem("222", "Shop B", "tk.b") }, ghiShopId: true);
        Assert.Equal("111, 222", results.GetShopIdCuaTaiKhoan(1));
        Assert.Equal(VaoThangBanHang.KetLuanShopVaoThang.KhacShopDaLuu,
            VaoThangBanHang.QuyetDinhShopVaoThang(results.GetShopIdCuaTaiKhoan(1), "111"));

        // Tài khoản khác không bị lẫn.
        Assert.Null(results.GetShopIdCuaTaiKhoan(2));
    }

    [Fact]
    public void DungLoginChoVong_NapKieuVaShopIdTheoTaiKhoan()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var results = new ResultsRepository(db);
        var acc = new Account { Id = 7, Email = "  TK.A ", Password = "mk", VerifyEmail = "v@x", VerifyEmailPassword = "vp", KieuDangNhap = KieuDangNhap.VaoThang };

        // Chưa lưu gì = lần đầu.
        var lanDau = VaoThangBanHang.DungLoginChoVong(acc, results);
        Assert.Equal(KieuDangNhap.VaoThang, lanDau.KieuDangNhap);
        Assert.Null(lanDau.ShopIdDaLuu);
        Assert.Equal(("  TK.A ", "mk", "v@x", "vp"), (lanDau.User, lanDau.Pass, lanDau.VerifyEmail, lanDau.VerifyEmailPassword));

        // Đã lưu dưới nhãn CŨ ("tk.a") còn tên đăng nhập nay là "TK.A": vẫn phải nạp (đây chính là đường lách đã bị chỉ ra).
        results.UpsertShops(7, new[] { new ShopListItem("999", "Shop A", "tk.a") }, ghiShopId: true);
        Assert.Equal("999", VaoThangBanHang.DungLoginChoVong(acc, results).ShopIdDaLuu);

        // Subaccount: không bao giờ nạp, kể cả khi DB có shop_id.
        acc.KieuDangNhap = KieuDangNhap.Subaccount;
        var sub = VaoThangBanHang.DungLoginChoVong(acc, results);
        Assert.Equal(KieuDangNhap.Subaccount, sub.KieuDangNhap);
        Assert.Null(sub.ShopIdDaLuu);
    }

    [Fact]
    public void DoiNhanShop_ChuyenMoiBangKhoaTheoNhan_VaKhongGhiDeDongDaCoODuoiNhanMoi()
    {
        using var temp = new TempDatabase();
        var db = temp.Open();
        var results = new ResultsRepository(db);
        results.UpsertShops(1, new[] { new ShopListItem("111", "Shop A", "tk.a") }, ghiShopId: true);
        results.IncrementPrepared(1, "tk.a", "2026-09-01");
        results.IncrementPrepared(1, "tk.a", "2026-09-01");

        results.DoiNhanShop(1, "tk.a", "TK.A");

        Assert.Equal(new[] { "TK.A" }, results.GetShops(1).Select(s => s.ShopLogin));
        Assert.Equal("111", results.GetShopId(1, "TK.A"));
        Assert.Null(results.GetShopId(1, "tk.a"));
        Assert.Equal(2, results.GetPreparedByDay(1, "2026-09-01").GetValueOrDefault("TK.A"));
        Assert.Equal(0, results.GetPreparedByDay(1, "2026-09-01").GetValueOrDefault("tk.a"));

        // Nhãn trùng / rỗng = no-op.
        results.DoiNhanShop(1, "TK.A", "TK.A");
        results.DoiNhanShop(1, "", "x");
        Assert.Equal(new[] { "TK.A" }, results.GetShops(1).Select(s => s.ShopLogin));
    }

    [StaFact]
    public void Save_DoiTenDangNhapTaiKhoanVaoThang_ChuyenNhanShopVaMocCheckCuoi_KhongLachDuocKiemShop()
    {
        var (temp, services, vm, id) = DungVmCoTk("tk.a", KieuDangNhap.VaoThang);
        using var _ = temp;
        services.Results.UpsertShops(id, new[] { new ShopListItem("111", "Shop A", "tk.a") }, ghiShopId: true);
        services.Accounts.SetLastCheckedShop(id, "tk.a");
        services.Results.IncrementPrepared(id, "tk.a", "2026-09-01");

        vm.EditEmail = "TK.A"; // CHỈ đổi hoa/thường
        vm.SaveCommand.Execute(null);

        Assert.Null(vm.ErrorMessage);
        Assert.Equal("TK.A", services.Accounts.GetById(id)!.Email);
        Assert.Equal(new[] { "TK.A" }, services.Results.GetShops(id).Select(s => s.ShopLogin));
        Assert.Equal("TK.A", services.Accounts.GetLastCheckedShop(id));
        Assert.Equal(1, services.Results.GetPreparedByDay(id, "2026-09-01").GetValueOrDefault("TK.A"));
        // Và bằng chứng quan trọng nhất: vòng sau VẪN nạp được shop_id đã ghim (không rơi về "lần đầu").
        Assert.Equal("111", VaoThangBanHang.DungLoginChoVong(services.Accounts.GetById(id)!, services.Results).ShopIdDaLuu);
    }

    [StaFact]
    public void Save_DoiTenDangNhapTaiKhoanSubaccount_KhongDungVaoNhanShop()
    {
        var (temp, services, vm, id) = DungVmCoTk("sub.a", KieuDangNhap.Subaccount);
        using var _ = temp;
        services.Results.UpsertShops(id, new[] { new ShopListItem("5", "Shop X", "shop.x") });

        vm.EditEmail = "sub.b";
        vm.SaveCommand.Execute(null);

        Assert.Equal(new[] { "shop.x" }, services.Results.GetShops(id).Select(s => s.ShopLogin)); // nhãn của subaccount là login SHOP, không phải tên đăng nhập
    }

    [Fact]
    public void DungShopDaLuuText_ChuaCo_MotShop_BatThuong()
    {
        Assert.Equal("(chưa có)", AccountsViewModel.DungShopDaLuuText(Array.Empty<(string, string?)>()));
        Assert.Equal("Shop A (id 111)", AccountsViewModel.DungShopDaLuuText(new[] { ("111", (string?)"Shop A") }));
        Assert.Equal("id 111", AccountsViewModel.DungShopDaLuuText(new[] { ("111", (string?)null) }));
        Assert.Equal("Shop A (id 111)", AccountsViewModel.DungShopDaLuuText(new[] { ("111", (string?)"Shop A"), ("111", (string?)"Shop A cũ") }));
        Assert.StartsWith("BẤT THƯỜNG", AccountsViewModel.DungShopDaLuuText(new[] { ("111", (string?)"A"), ("222", (string?)"B") }));
    }

    [StaFact]
    public async Task QuenShopDaLuu_HienDungVaXoaShopId_KhiDongY_VaTuChoiKhiPhienDangChay()
    {
        var (temp, services, vm, id) = DungVmCoTk("quen@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        services.Results.UpsertShops(id, new[] { new ShopListItem("111", "Shop A", "quen@mail.com") }, ghiShopId: true);
        vm.SelectedRow = null;   // chọn lại để form nạp lại shop vừa ghim
        vm.Reload();
        vm.SelectedRow = vm.Accounts.First(a => a.Email == "quen@mail.com");
        Assert.Equal("Shop A (id 111)", vm.ShopDaLuuText);
        Assert.True(vm.CoTheQuenShop);

        // 1) Phiên/lát cắt của tài khoản đang giữ hồ sơ ⇒ TỪ CHỐI, không hỏi, không xoá.
        var daHoi = 0;
        vm.XacNhanQuenShop = msg => { daHoi++; return Task.FromResult(false); };
        vm.DatTenLatCatChoTest("Mở list shop", id, giuCauNoi: true);
        await vm.QuenShopDaLuuCommand.ExecuteAsync(null);
        Assert.Contains("Lát cắt", vm.ErrorMessage);
        Assert.Equal(0, daHoi);
        Assert.Equal("111", services.Results.GetShopIdCuaTaiKhoan(id));
        vm.DatTenLatCatChoTest(null, null, giuCauNoi: false);

        // 2) Rảnh nhưng người dùng KHÔNG đồng ý ⇒ không xoá.
        await vm.QuenShopDaLuuCommand.ExecuteAsync(null);
        Assert.Equal(1, daHoi);
        Assert.Equal("111", services.Results.GetShopIdCuaTaiKhoan(id));

        // 3) Đồng ý ⇒ xoá shop_id (giữ dòng shop), form hiện "(chưa có)", lần chạy kế coi là lần đầu.
        string? cauHoi = null;
        vm.XacNhanQuenShop = msg => { cauHoi = msg; return Task.FromResult(true); };
        await vm.QuenShopDaLuuCommand.ExecuteAsync(null);
        Assert.Contains("Shop A (id 111)", cauHoi);
        Assert.Null(services.Results.GetShopIdCuaTaiKhoan(id));
        Assert.Single(services.Results.GetShops(id));
        Assert.Equal("(chưa có)", vm.ShopDaLuuText);
        Assert.Null(VaoThangBanHang.DungLoginChoVong(services.Accounts.GetById(id)!, services.Results).ShopIdDaLuu);
    }

    [StaFact]
    public async Task QuenShopDaLuu_TaiKhoanSubaccount_KhongLamGi()
    {
        var (temp, services, vm, id) = DungVmCoTk("quen-sub@mail.com", KieuDangNhap.Subaccount);
        using var _ = temp;
        Assert.False(vm.CoTheQuenShop);
        var daHoi = 0;
        vm.XacNhanQuenShop = msg => { daHoi++; return Task.FromResult(true); };
        await vm.QuenShopDaLuuCommand.ExecuteAsync(null);
        Assert.Equal(0, daHoi);
    }

    [StaFact]
    public void ChayLatCat_LoginMangShopIdDaLuuTheoTaiKhoan_KhongTheoNhan()
    {
        // Nối dây VM: login đưa vào lát cắt dựng bằng DungLoginChoVong (đột biến "bỏ nạp ShopIdDaLuu" ở đây là đỏ).
        var (temp, services, vm, id) = DungVmCoTk("lat@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        services.Results.UpsertShops(id, new[] { new ShopListItem("999", "Shop A", "nhan.cu") }, ghiShopId: true);
        services.AcquireAccountLease = (login, ct) => Task.FromResult(new OrdersLeaseResult(true, null));
        services.ReleaseAccountLease = login => Task.CompletedTask;
        OrdersLoginParams? nhan = null;

        vm.ChayLatCatAsync("Mở list shop", "bắt đầu", "đang chạy", (phien, login, ct) =>
        {
            nhan = login;
            return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("x"));
        }, accountIdChiDinh: id, choPhepVaoThang: true).GetAwaiter().GetResult();

        Assert.NotNull(nhan);
        Assert.Equal(KieuDangNhap.VaoThang, nhan!.KieuDangNhap);
        Assert.Equal("999", nhan.ShopIdDaLuu);
    }

    [Fact]
    public void CauTuChoiQuenShop_MaTran_NoiDungViecCanLam()
    {
        Assert.Null(AccountsViewModel.CauTuChoiQuenShop(false, false, false));
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiQuenShop(true, false, false));
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiQuenShop(true, true, true)); // phiên chạy thì dừng phiên trước
        Assert.Contains("'Đóng cửa sổ'", AccountsViewModel.CauTuChoiQuenShop(false, false, true));   // cửa sổ lát cắt chính
        // Cửa sổ list shop (Product Man) giữ hồ sơ: nút 'Đóng cửa sổ' của check đơn KHÔNG đóng được ⇒ chỉ sang Product Man.
        var xem = AccountsViewModel.CauTuChoiQuenShop(false, false, false, cuaSoListShopDangMo: true);
        Assert.Contains("Product Man", xem);
        Assert.Contains("Đóng list shop", xem);
        Assert.DoesNotContain("'Đóng cửa sổ'", xem);
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiQuenShop(true, false, false, cuaSoListShopDangMo: true));
        Assert.Contains("Lát cắt", AccountsViewModel.CauTuChoiQuenShop(false, true, false, cuaSoListShopDangMo: true));
        Assert.Contains("Lát cắt", AccountsViewModel.CauTuChoiQuenShop(false, true, false));
        Assert.Contains("Lát cắt", AccountsViewModel.CauTuChoiQuenShop(false, true, true)); // lát cắt còn chạy ⇒ chưa phải lúc "đóng cửa sổ"
    }

    [Fact]
    public void CauTuChoiDoiKieuVaTen_ChiCuaSoListShopGiu_ChiSangProductMan()
    {
        var S = KieuDangNhap.Subaccount; var V = KieuDangNhap.VaoThang;
        var kieu = AccountsViewModel.CauTuChoiDoiKieuDangNhap(S, V, phienDangChay: false, dangGiuHoSo: true, chiCuaSoListShopGiu: true);
        var ten = AccountsViewModel.CauTuChoiDoiTenDangNhap(false, true, chiCuaSoListShopGiu: true);
        foreach (var c in new[] { kieu, ten })
        {
            Assert.Contains("Cửa sổ list shop của tài khoản này đang mở bên Product Man", c);
            Assert.Contains("'Đóng list shop' ở ribbon Product Man", c);
            Assert.DoesNotContain("Dừng phiên", c);
        }
        // Phiên đang chạy ⇒ vẫn bảo dừng phiên (dù có cả cửa sổ list shop); không đổi kiểu ⇒ không từ chối.
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiDoiKieuDangNhap(S, V, true, true, chiCuaSoListShopGiu: true));
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiDoiTenDangNhap(true, true, chiCuaSoListShopGiu: true));
        Assert.Null(AccountsViewModel.CauTuChoiDoiKieuDangNhap(S, S, false, true, chiCuaSoListShopGiu: true));
        // Hồ sơ chính / lát cắt cũng giữ (cờ chiCuaSoListShopGiu=false) ⇒ câu cũ.
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiDoiKieuDangNhap(S, V, false, true));
    }

    [Fact]
    public void CauTuChoiDoiTenDangNhap_ChanKhiPhienHoacLatCatGiuHoSo()
    {
        Assert.Null(AccountsViewModel.CauTuChoiDoiTenDangNhap(false, false));
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiDoiTenDangNhap(true, false));
        Assert.Contains("Dừng phiên", AccountsViewModel.CauTuChoiDoiTenDangNhap(false, true));
    }

    [StaFact]
    public void Save_DoiTenDangNhapVaoThang_KhiPhienDangChay_TuChoi_KhongGhiGi()
    {
        var (temp, services, vm, kho, id) = DungVmPhienGia("ten-ban@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        services.Results.UpsertShops(id, new[] { new ShopListItem("111", "Shop A", "ten-ban@mail.com") }, ghiShopId: true);
        services.Accounts.SetLastCheckedShop(id, "ten-ban@mail.com");
        vm.SelectedRow = vm.Accounts.First(a => a.Email == "ten-ban@mail.com");
        services.Sessions.Start(id); // phiên đang chạy (giả) — giữ `acc` tên cũ

        vm.EditEmail = "ten-moi@mail.com";
        vm.SaveCommand.Execute(null);

        Assert.Contains("Dừng phiên của tài khoản này trước khi đổi tên đăng nhập", vm.ErrorMessage);
        Assert.Equal("ten-ban@mail.com", services.Accounts.GetById(id)!.Email);                       // chưa đổi tên
        Assert.Equal(new[] { "ten-ban@mail.com" }, services.Results.GetShops(id).Select(s => s.ShopLogin)); // nhãn không tách đôi
        Assert.Equal("ten-ban@mail.com", services.Accounts.GetLastCheckedShop(id));

        // Dừng phiên rồi thì ĐỔI ĐƯỢC.
        services.Sessions.Stop(id);
        vm.SaveCommand.Execute(null);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("ten-moi@mail.com", services.Accounts.GetById(id)!.Email);
        Assert.Equal(new[] { "ten-moi@mail.com" }, services.Results.GetShops(id).Select(s => s.ShopLogin));
    }

    [StaFact]
    public void Save_DoiTenDangNhapVaoThang_KhiLatCatGiuHoSo_TuChoi_NhungSubaccountKhongBiChan()
    {
        var (temp, services, vm, id) = DungVmCoTk("ten-lat@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        vm.DatTenLatCatChoTest("Mở list shop", id, giuCauNoi: true);
        vm.EditEmail = "ten-lat-moi@mail.com";
        vm.SaveCommand.Execute(null);
        Assert.Contains("đổi tên đăng nhập", vm.ErrorMessage);
        Assert.Equal("ten-lat@mail.com", services.Accounts.GetById(id)!.Email);

        // Subaccount: nhãn shop là login SHOP chứ không phải tên đăng nhập — đổi tên KHÔNG bị chặn (hành vi cũ).
        var (t2, s2, vm2, id2) = DungVmCoTk("ten-sub@mail.com", KieuDangNhap.Subaccount);
        using var __ = t2;
        vm2.DatTenLatCatChoTest("Mở list shop", id2, giuCauNoi: true);
        vm2.EditEmail = "ten-sub-moi@mail.com";
        vm2.SaveCommand.Execute(null);
        Assert.Null(vm2.ErrorMessage);
        Assert.Equal("ten-sub-moi@mail.com", s2.Accounts.GetById(id2)!.Email);
    }

    [StaFact]
    public void CoTheQuenShop_BamKieuDaLuu_KhongBamComboChuaLuu()
    {
        var (temp, services, vm, id) = DungVmCoTk("quen-kieu@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        Assert.True(vm.CoTheQuenShop);
        vm.EditKieuDangNhap = KieuDangNhap.Subaccount; // sửa dở combo, CHƯA lưu — tài khoản vẫn là vào thẳng trong DB
        Assert.True(vm.CoTheQuenShop);

        var (t2, s2, vm2, id2) = DungVmCoTk("quen-kieu-sub@mail.com", KieuDangNhap.Subaccount);
        using var __ = t2;
        Assert.False(vm2.CoTheQuenShop);
        vm2.EditKieuDangNhap = KieuDangNhap.VaoThang; // chưa lưu ⇒ nút KHÔNG được hiện (shop_id chưa có nghĩa)
        Assert.False(vm2.CoTheQuenShop);
        vm2.SaveCommand.Execute(null); // lưu rồi thì mới hiện (form nạp lại từ DB)
        Assert.True(vm2.CoTheQuenShop);
    }

    [StaFact]
    public void ShopDaLuuText_TuLamMoiKhiPhienGhimShop_KhongCanChonLaiTaiKhoan()
    {
        var (temp, services, vm, id) = DungVmCoTk("lam-moi@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        Assert.Equal("(chưa có)", vm.ShopDaLuuText);

        // Phiên vừa ghim shop lần đầu: callback onShopListRead lưu rồi bắn ShopListChanged.
        services.Results.UpsertShops(id, new[] { new ShopListItem("111", "Shop A", "lam-moi@mail.com") }, ghiShopId: true);
        services.RaiseShopListChanged(id, luotChayMoi: false);

        Assert.Equal("Shop A (id 111)", vm.ShopDaLuuText);
    }

    [StaFact]
    public async Task QuenShopDaLuu_CuaSoMoListShopDangMo_BaoDungViec_VaKiemLaiSauHopXacNhan()
    {
        var (temp, services, vm, id) = DungVmCoTk("quen-cua-so@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        services.Results.UpsertShops(id, new[] { new ShopListItem("111", "Shop A", "quen-cua-so@mail.com") }, ghiShopId: true);
        services.AcquireAccountLease = (login, ct) => Task.FromResult(new OrdersLeaseResult(true, null));
        services.ReleaseAccountLease = login => Task.CompletedTask;

        // Dựng "cửa sổ Mở list shop để lại" thật: lát cắt xong mà Process còn sống.
        using var cuaSo = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe", Arguments = "/c ping -n 60 127.0.0.1", CreateNoWindow = true, UseShellExecute = false,
        })!;
        try
        {
            await vm.ChayLatCatAsync("Mở list shop", "bắt đầu", "đang chạy", (phien, _, _) =>
            {
                phien.Process = cuaSo;
                return Task.FromResult(AccountsViewModel.KetLuanLatCat.Chung("xong"));
            }, accountIdChiDinh: id, choPhepVaoThang: true);
            Assert.True(vm.CuaSoXemDangMo);

            var daHoi = 0;
            vm.XacNhanQuenShop = msg => { daHoi++; return Task.FromResult(true); };
            await vm.QuenShopDaLuuCommand.ExecuteAsync(null);
            Assert.Contains("'Đóng cửa sổ'", vm.ErrorMessage);   // nói ĐÚNG việc, không phải "Dừng phiên"
            Assert.DoesNotContain("Dừng phiên", vm.ErrorMessage);
            Assert.Equal(0, daHoi);
            Assert.Equal("111", services.Results.GetShopIdCuaTaiKhoan(id));
        }
        finally
        {
            try { if (!cuaSo.HasExited) { cuaSo.Kill(entireProcessTree: true); } } catch { }
        }
    }

    [StaFact]
    public async Task QuenShopDaLuu_PhienChayLaiTrongLucHoiXacNhan_ThiKhongXoa()
    {
        var (temp, services, vm, id) = DungVmCoTk("quen-race@mail.com", KieuDangNhap.VaoThang);
        using var _ = temp;
        services.Results.UpsertShops(id, new[] { new ShopListItem("111", "Shop A", "quen-race@mail.com") }, ghiShopId: true);
        // Trong lúc hộp xác nhận còn mở, một lát cắt của chính tài khoản này bắt đầu giữ hồ sơ.
        vm.XacNhanQuenShop = msg =>
        {
            vm.DatTenLatCatChoTest("Mở list shop", id, giuCauNoi: true);
            return Task.FromResult(true);
        };

        await vm.QuenShopDaLuuCommand.ExecuteAsync(null);

        Assert.NotNull(vm.ErrorMessage);
        Assert.Equal("111", services.Results.GetShopIdCuaTaiKhoan(id)); // KHÔNG xoá dù người dùng đã bấm Đồng ý
    }

    private sealed class PhienDem : IAccountSession
    {
        public PhienDem(long id) => AccountId = id;
        public long AccountId { get; }
        public int SoLanStart { get; private set; }
        public SessionState State { get; private set; } = SessionState.Stopped;
        public string? StatusText => null;
        public int? ToShipCount => null;
        public bool ReadyForActions => false;
        public bool IsShopLoopRunning => false;
        public DateTime? ThoiDiemVongKe => null;
        public string? LastError => null;
        public System.Diagnostics.Process? BraveProcess => null;
        public event Action? Changed;
        public Task StartAsync() { SoLanStart++; State = SessionState.Running; Changed?.Invoke(); return Task.CompletedTask; }
        public Task StopAsync() { State = SessionState.Stopped; Changed?.Invoke(); return Task.CompletedTask; }
        public void MarkQueued() { }
        public Task<bool> ProcessOrdersAsync() => Task.FromResult(false);
        public Task<bool> CheckOrdersAsync() => Task.FromResult(false);
        public Task<bool> SyncOrdersAsync() => Task.FromResult(false);
        public Task<bool> RedownloadSlipAsync(string orderSn) => Task.FromResult(false);
    }

    private static (TempDatabase Temp, AppServices Services, AccountsViewModel Vm, Dictionary<long, PhienDem> Kho, long Id)
        DungVmPhienGia(string email, KieuDangNhap kieu)
    {
        var kho = new Dictionary<long, PhienDem>();
        var temp = new TempDatabase();
        var services = new AppServices(temp.Path, id => kho.TryGetValue(id, out var p) ? p : kho[id] = new PhienDem(id));
        services.Accounts.Insert(new Account { Email = email, Password = "p", KieuDangNhap = kieu });
        var id = services.Accounts.GetAll().First(a => a.Email == email).Id;
        // Cấu hình KM TỰ ĐỘNG đang bật, chưa chạy lần nào ⇒ lúc 02:00 subaccount PHẢI nhường khung cho KM.
        services.KmConfig.Save(new KmConfig(id, TuDong: true, SoNgay: 1, PhanTram: 5, GioBatDau: "09:30", GioKetThuc: "10:30",
            LanChayCuoi: null, LanThuTuDong: null));
        return (temp, services, new AccountsViewModel(services), kho, id);
    }

    [StaFact]
    public async Task KhoiChayTuDongSauKhoiDong_NhuongKhungChoSubaccount_NhungKhongChoVaoThang()
    {
        var luc = new DateTime(2026, 9, 1, 2, 0, 0);

        var (t1, s1, vm1, kho1, id1) = DungVmPhienGia("kc-sub@mail.com", KieuDangNhap.Subaccount);
        using var _1 = t1;
        await vm1.KhoiChayTuDongCheckDonSauKhoiDongAsync(TimeSpan.Zero, luc);
        Assert.Equal(0, kho1.Values.Sum(p => p.SoLanStart)); // nhường: không mở phiên giữa khung 01–04h

        var (t2, s2, vm2, kho2, id2) = DungVmPhienGia("kc-vt@mail.com", KieuDangNhap.VaoThang);
        using var _2 = t2;
        await vm2.KhoiChayTuDongCheckDonSauKhoiDongAsync(TimeSpan.Zero, luc);
        Assert.Equal(1, kho2[id2].SoLanStart); // vào thẳng KHÔNG BAO GIỜ nhường: chạy ngay
    }

    [StaFact]
    public void SauKhiDongMoListShop_NhuongKhungChoSubaccount_NhungKhongChoVaoThang()
    {
        var luc = new DateTime(2026, 9, 1, 2, 0, 0);

        var (t1, s1, vm1, kho1, id1) = DungVmPhienGia("dong-sub@mail.com", KieuDangNhap.Subaccount);
        using var _1 = t1;
        vm1.DongHoHoanChayLai = () => luc;
        vm1.TraHoSoChoTest(id1);
        Assert.Equal(0, kho1.Values.Sum(p => p.SoLanStart));
        Assert.Contains(s1.Log.Snapshot("dong-sub@mail.com"), e => e.Message.Contains("HOÃN chạy lại check đơn"));
        vm1.Dispose(); // huỷ lượt hoãn đang chờ (không để task chờ hàng giờ sống tiếp sau test)

        var (t2, s2, vm2, kho2, id2) = DungVmPhienGia("dong-vt@mail.com", KieuDangNhap.VaoThang);
        using var _2 = t2;
        vm2.DongHoHoanChayLai = () => luc;
        vm2.TraHoSoChoTest(id2);
        Assert.Equal(1, kho2[id2].SoLanStart);
        Assert.DoesNotContain(s2.Log.Snapshot("dong-vt@mail.com"), e => e.Message.Contains("HOÃN chạy lại check đơn"));
    }

    // ══════════════════════════════════════ 4b. XAML ══════════════════════════════════════

    private static IEnumerable<T> TimTatCa<T>(DependencyObject goc) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(goc); i++)
        {
            var con = VisualTreeHelper.GetChild(goc, i);
            if (con is T t) { yield return t; }
            foreach (var chau in TimTatCa<T>(con)) { yield return chau; }
        }
    }

    /// <summary>Có tổ tiên (hoặc chính nó) đang Collapsed không — <c>IsVisible</c> vô dụng khi view chưa nằm trong cửa sổ.</summary>
    private static bool BiAn(DependencyObject e)
    {
        for (var c = e; c is not null; c = VisualTreeHelper.GetParent(c))
        {
            if (c is UIElement u && u.Visibility != Visibility.Visible) { return true; }
        }
        return false;
    }

    [StaFact]
    public void Xaml_ComboKieuDangNhap_BindHaiChieu_VaAnMatKhauVaEmailXacMinhKhiVaoThang()
    {
        using var temp = new TempDatabase();
        var vm = new AccountsViewModel(new AppServices(temp.Path));
        var view = new AccountsView { DataContext = vm };
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        vm.AddCommand.Execute(null); // mở form (IsEditing)
        view.Measure(new Size(1400, 1000));
        view.Arrange(new Rect(0, 0, 1400, 1000));
        view.UpdateLayout();

        var combo = TimTatCa<ComboBox>(view).Single(c => ReferenceEquals(c.ItemsSource, AccountsViewModel.KieuDangNhapOptions));
        Assert.Equal(2, combo.Items.Count);
        Assert.Equal(KieuDangNhap.Subaccount, combo.SelectedValue); // mặc định

        var matKhau = TimTatCa<PasswordBox>(view).ToList(); // ô mật khẩu tài khoản + ô mật khẩu email xác minh
        Assert.Equal(2, matKhau.Count);
        Assert.All(matKhau, p => Assert.False(BiAn(p), "Subaccount: hai ô mật khẩu phải hiện."));

        // Chọn "vào thẳng" trên UI → VM đổi → mật khẩu + card email xác minh ẩn.
        combo.SelectedValue = KieuDangNhap.VaoThang;
        view.UpdateLayout();
        Assert.Equal(KieuDangNhap.VaoThang, vm.EditKieuDangNhap);
        Assert.All(matKhau, p => Assert.True(BiAn(p), "Vào thẳng: ô mật khẩu phải ẩn."));

        // Nút "Quên shop đã lưu" chỉ hiện cho tài khoản vào thẳng ĐÃ LƯU (form tạo mới thì không).
        var nut = TimTatCa<Button>(view).Single(n => (n.Content as string) == "Quên shop đã lưu");
        Assert.True(BiAn(nut)); // đang là form TẠO MỚI

        // Và chiều ngược: VM đổi → combo đổi theo.
        vm.EditKieuDangNhap = KieuDangNhap.Subaccount;
        view.UpdateLayout();
        Assert.Equal(KieuDangNhap.Subaccount, combo.SelectedValue);
        Assert.All(matKhau, p => Assert.False(BiAn(p)));
    }

    // ══════════════════════════════════════ 5. Khoá khớp với extension ══════════════════════════════════════

    private static string DocExt(string tep)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "ShopeeTools.sln")))
        {
            d = d.Parent;
        }
        Assert.NotNull(d);
        return File.ReadAllText(Path.Combine(d!.FullName, "extensions", "shopee-orders", tep));
    }

    [Fact]
    public void Extension_UrlTrangChu_KhopHangSoCSharp()
    {
        var js = DocExt("constants.js");
        var m = Regex.Match(js, "SELLER_HOME_URL\\s*=\\s*\"([^\"]+)\"");
        Assert.True(m.Success, "Không thấy SELLER_HOME_URL trong constants.js — đổi tên hằng thì sửa cả test này.");
        Assert.Equal(ShopeeLoginService.SellerHomeUrl, m.Groups[1].Value);
    }

    [Fact]
    public void Extension_NoiLenhGotoSellerHomeVaCoDirect_VaGiuLenhCu()
    {
        var bg = DocExt("background.js");
        Assert.Contains("case \"gotoSellerHome\"", bg, StringComparison.Ordinal);
        // Ba lệnh cấp shop nhận cờ direct từ gói tin; lệnh cũ vẫn còn nguyên.
        Assert.Matches(new Regex("case \"readShopList\":\\s*await doReadShopList\\(cmd\\.direct === true\\)"), bg);
        Assert.Matches(new Regex("case \"openShopDetail\":.*cmd\\.direct === true"), bg);
        Assert.Matches(new Regex("case \"closeShopTab\":\\s*await doCloseShopTab\\(cmd\\.direct === true, String\\(cmd\\.shopId \\|\\| \"\"\\)\\)"), bg);
        Assert.Contains("case \"gotoSellerCentre\"", bg, StringComparison.Ordinal);

        // Tên lệnh C# gửi phải đúng bằng tên extension nhận.
        Assert.Contains("\"gotoSellerHome\"", Json(VaoThangBanHang.LenhVeTrangChuSeller(1)), StringComparison.Ordinal);
    }

    [Fact]
    public void Extension_PageReadShopInfo_GoiDungApiShopInfo_VaKhongPhaiGoiGhi()
    {
        var js = DocExt("page-funcs.js");
        Assert.Contains("/api/selleraccount/shop_info/", js, StringComparison.Ordinal);
        Assert.Contains("SPC_CDS_VER=2", js, StringComparison.Ordinal);
        Assert.Contains("export async function pageReadShopInfo", js, StringComparison.Ordinal);

        // Phép thử "đã vào chưa" chỉ ĐỌC: không có method ghi nào trong hàm này.
        var batDau = js.IndexOf("export async function pageReadShopInfo", StringComparison.Ordinal);
        var ketThuc = js.IndexOf("export function pageShopRowCount", StringComparison.Ordinal);
        Assert.True(batDau >= 0 && ketThuc > batDau);
        var than = js[batDau..ketThuc];
        Assert.DoesNotContain("POST", than, StringComparison.Ordinal);
        Assert.DoesNotContain("DELETE", than, StringComparison.Ordinal);
    }

    [Fact]
    public void Extension_NhanhKhongDirect_GiuNguyenCauLoiDaCoTest()
    {
        // Mốc lỗi "chưa thấy tab shop mở" (phân loại thử-lại) vẫn nằm trong nhánh THƯỜNG của openShopDetail.
        Assert.Contains(OrdersBridgeChannel.MocLoiKhongMoDuocTabShop, DocExt("flow-shop.js"), StringComparison.Ordinal);
    }
}
