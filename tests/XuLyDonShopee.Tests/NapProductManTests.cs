using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// <b>Nạp extension Product Man ("Shopee Seller Sync") vào Brave của cầu nối</b> — plan
/// <c>plans/2026-11-27-nap-ext-product-man-vao-check-don.md</c>. Mọi Brave do check đơn mở (vòng chạy, mở lại giữa vòng, lát cắt,
/// "Mở list shop"…) đi qua <c>OrdersBridgeLauncher.Launch</c> nên chỉ cần khoá MỘT chỗ: danh sách extension nạp, bản chép, file cấu hình Hub.
/// <para>Bất biến lớn nhất: <b>thiếu / hỏng Product Man không bao giờ làm hỏng check đơn</b> (chỉ mất nút "Đồng bộ SP"), và <b>token không ra nhật ký</b>.</para>
/// </summary>
public class NapProductManTests : IDisposable
{
    private const string Token = "TOKEN-BI-MAT-12345";
    private readonly string _goc = Path.Combine(Path.GetTempPath(), "xlds_pm_" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = new();

    public NapProductManTests()
    {
        Directory.CreateDirectory(_goc);
        ProductManExtension.DatLaiCanhBaoThieuChoTest();
    }

    public void Dispose()
    {
        try { Directory.Delete(_goc, true); } catch { /* bỏ qua */ }
    }

    private void Log(string m) => _log.Add(m);

    private static readonly string[] HostPermissionsThat =
        { "https://banhang.shopee.vn/*", "https://api.schedra.net/*", "http://localhost/*", "http://127.0.0.1/*" };

    /// <summary>Dựng một thư mục "extension" giả: manifest (kèm host_permissions) + file chạy + thư mục tests + README.</summary>
    private string DungNguon(string ten = "src", string[]? host = null)
    {
        var src = Path.Combine(_goc, ten);
        Directory.CreateDirectory(Path.Combine(src, "tests"));
        Directory.CreateDirectory(Path.Combine(src, "con"));
        File.WriteAllText(Path.Combine(src, "manifest.json"),
            JsonSerializer.Serialize(new { manifest_version = 3, name = "Shopee Seller Sync", host_permissions = host ?? HostPermissionsThat }));
        File.WriteAllText(Path.Combine(src, "background.js"), "// bg");
        File.WriteAllText(Path.Combine(src, "con", "x.js"), "// x");
        File.WriteAllText(Path.Combine(src, "tests", "a.test.mjs"), "// test");
        File.WriteAllText(Path.Combine(src, "README.md"), "# readme");
        return src;
    }

    private string Tam => Path.Combine(_goc, "tmp");

    // ══════════════════════════════════════ 1. Resolver ══════════════════════════════════════

    [Fact]
    public void Resolver_TimCanhApp_TruocRoiToiGocRepo_KhongThayThiNull()
    {
        var goc = Path.Combine(_goc, "repo");
        var appDir = Path.Combine(goc, "app", "Orders", "bin");
        Directory.CreateDirectory(appDir);

        // Không có gì → null.
        Assert.Null(BraveLaunchArgs.ResolveExtensionByName("shopee-seller-sync", appDir, "extensions"));

        // Chỉ có ở extensions/ của gốc repo (chạy từ repo) → thấy.
        var ws = Path.Combine(goc, "extensions", "shopee-seller-sync");
        Directory.CreateDirectory(ws);
        File.WriteAllText(Path.Combine(ws, "manifest.json"), "{}");
        Assert.Equal(ws, BraveLaunchArgs.ResolveExtensionByName("shopee-seller-sync", appDir, "extensions"));

        // Có cả bản CẠNH APP (bản Suite chép ra) → bản cạnh app thắng (gần exe hơn).
        var canhApp = Path.Combine(appDir, "extensions", "shopee-seller-sync");
        Directory.CreateDirectory(canhApp);
        File.WriteAllText(Path.Combine(canhApp, "manifest.json"), "{}");
        Assert.Equal(canhApp, BraveLaunchArgs.ResolveExtensionByName("shopee-seller-sync", appDir, "extensions"));

        // Thư mục có tên đúng nhưng KHÔNG có manifest.json thì không tính.
        File.Delete(Path.Combine(canhApp, "manifest.json"));
        Assert.Equal(ws, BraveLaunchArgs.ResolveExtensionByName("shopee-seller-sync", appDir, "extensions"));
    }

    [Fact]
    public void Resolver_ShopeeOrders_VanChiTimTrongExtensions_KhongLanSangWorkspace()
    {
        var appDir = Path.Combine(_goc, "r", "suite");
        Directory.CreateDirectory(appDir);
        var ws = Path.Combine(_goc, "r", "workspace", "extensions", "shopee-orders");
        Directory.CreateDirectory(ws);
        File.WriteAllText(Path.Combine(ws, "manifest.json"), "{}");
        // Đường shopee-orders chỉ dò "extensions" (như trước) — không được vô tình nhặt bản ở workspace/.
        Assert.Null(BraveLaunchArgs.ResolveExtensionByName("shopee-orders", appDir, "extensions"));
    }

    [Fact]
    public void Resolver_TrongRepoThat_ThayExtensionProductMan()
    {
        // Chạy từ thư mục build của Tests (nằm trong repo): đi ngược lên phải gặp extensions/shopee-seller-sync.
        var thay = BraveLaunchArgs.ResolveProductManExtension();
        Assert.NotNull(thay);
        var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(thay!, "manifest.json")));
        Assert.Equal("Shopee Seller Sync", manifest.RootElement.GetProperty("name").GetString());
    }

    // ══════════════════════════════════════ 2. Tham số --load-extension ══════════════════════════════════════

    [Fact]
    public void BuildCleanPocArgs_HaiExtension_MotCoLoadExtension_NganDauPhay_ShopeeOrdersDungDau_UrlOCuoi()
    {
        var args = BraveLaunchArgs.BuildCleanPocArgs("C:/p", new[] { "C:/t/shopee-orders-x", "C:/t/sync-y" }, "https://banhang.shopee.vn/");

        var co = Assert.Single(args, a => a.StartsWith("--load-extension="));
        Assert.Equal("--load-extension=C:/t/shopee-orders-x,C:/t/sync-y", co);          // thứ tự: cầu nối TRƯỚC, Product Man SAU
        Assert.Equal("https://banhang.shopee.vn/", args[^1]);
        Assert.Contains("--user-data-dir=C:/p", args);
        Assert.DoesNotContain(args, a => a.StartsWith("--remote-debugging-port"));       // vẫn KHÔNG CDP
        // Cờ cho phép --load-extension (Chrome/Brave 137+) vẫn còn, trong ĐÚNG MỘT --disable-features.
        var df = Assert.Single(args, a => a.StartsWith("--disable-features="));
        Assert.Contains("DisableLoadExtensionCommandLineSwitch", df);
    }

    [Fact]
    public void BuildCleanPocArgs_MotExtension_DungNhuCu_VaDanhSachRongBiTuChoi()
    {
        var mot = BraveLaunchArgs.BuildCleanPocArgs("C:/p", "C:/ext/a", "https://x/");
        var qua = BraveLaunchArgs.BuildCleanPocArgs("C:/p", new[] { "C:/ext/a" }, "https://x/");
        Assert.Equal(mot, qua);
        Assert.Contains("--load-extension=C:/ext/a", mot);
        Assert.Throws<ArgumentException>(() => BraveLaunchArgs.BuildCleanPocArgs("C:/p", Array.Empty<string>(), "https://x/"));
    }

    // ══════════════════════════════════════ 3. Bản chép + file cấu hình ══════════════════════════════════════

    [Fact]
    public void ChepBanMoi_ChepDayDuTruTests_GhiCauHinhDungShape_TenThuMucKhongChuaShopeeOrders()
    {
        var src = DungNguon();
        var dest = ProductManExtension.ChepBanMoi(src, new HubExtensionConfig("https://api.schedra.net", Token), Log, Tam);

        Assert.NotNull(dest);
        Assert.StartsWith(Path.Combine(Tam, "shopee-seller-sync-bridge"), dest!);
        // Tên thư mục KHÔNG chứa "shopee-orders": BrowserProfileGuard nhận diện Brave của cầu nối bằng chuỗi đó trong dòng lệnh.
        Assert.DoesNotContain("shopee-orders", dest, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(dest, "manifest.json")));
        Assert.True(File.Exists(Path.Combine(dest, "background.js")));
        Assert.True(File.Exists(Path.Combine(dest, "con", "x.js")));                    // thư mục con theo sang (ES module import)
        Assert.False(Directory.Exists(Path.Combine(dest, "tests")));                    // không chép test
        Assert.False(File.Exists(Path.Combine(dest, "README.md")));

        var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(dest, ProductManExtension.TenFileCauHinh))).RootElement;
        Assert.Equal("https://api.schedra.net", cfg.GetProperty("url").GetString());
        Assert.Equal(Token, cfg.GetProperty("token").GetString());
        Assert.Equal("orders-app", cfg.GetProperty("source").GetString());
        Assert.True(cfg.GetProperty("quietAuto").GetBoolean());                         // app LUÔN bật chế độ im lặng
        Assert.Equal(4, cfg.EnumerateObject().Count());                                 // đúng shape {source, quietAuto, url, token}, không thừa gì
        Assert.False(File.ReadAllBytes(Path.Combine(dest, ProductManExtension.TenFileCauHinh)).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF })); // không BOM
        Assert.Contains(_log, l => l.Contains("https://api.schedra.net") && l.Contains("cấp cấu hình Hub"));
    }

    [Fact]
    public void ChepBanMoi_TokenKhongBaoGioRaNhatKy_KeCaCacNhanhLoi()
    {
        var src = DungNguon();
        // thành công
        ProductManExtension.ChepBanMoi(src, new HubExtensionConfig("https://api.schedra.net", Token), Log, Tam);
        // URL không hợp lệ (http ra ngoài máy)
        ProductManExtension.ChepBanMoi(src, new HubExtensionConfig("http://192.168.1.9:8088", Token), Log, Tam);
        // URL ngoài host_permissions
        ProductManExtension.ChepBanMoi(src, new HubExtensionConfig("https://hub.khac.example", Token), Log, Tam);
        // nguồn hỏng
        ProductManExtension.ChepBanMoi(Path.Combine(_goc, "khong-co"), new HubExtensionConfig("https://api.schedra.net", Token), Log, Tam);
        // record bị ghi nguyên vào log
        Log(new HubExtensionConfig("https://x.example", Token).ToString());

        Assert.NotEmpty(_log);
        Assert.DoesNotContain(_log, l => l.Contains(Token));
    }

    [Fact]
    public void ChepBanMoi_HubChuaCauHinh_VanGhiFileChiCoCheDoImLang_KhongUrlKhongToken()
    {
        var dest = ProductManExtension.ChepBanMoi(DungNguon(), hub: null, Log, Tam);

        Assert.NotNull(dest);
        Assert.True(File.Exists(Path.Combine(dest!, "manifest.json")));
        // Chế độ im lặng KHÔNG phụ thuộc Hub: app chưa nối Hub thì Product Man vẫn không được tự gọi Shopee mỗi lần nạp trang.
        Assert.Equal("{\"source\":\"orders-app\",\"quietAuto\":true}", File.ReadAllText(Path.Combine(dest, ProductManExtension.TenFileCauHinh)));
    }

    private static void KhongCoUrlToken(string dest)
    {
        var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(dest, ProductManExtension.TenFileCauHinh))).RootElement;
        Assert.True(cfg.GetProperty("quietAuto").GetBoolean());
        Assert.False(cfg.TryGetProperty("url", out _));
        Assert.False(cfg.TryGetProperty("token", out _));
    }

    [Theory]
    [InlineData("http://192.168.1.9:8088")]   // http ra ngoài máy: không đẩy token qua http trơn
    [InlineData("không phải url")]
    [InlineData("")]
    [InlineData("ftp://api.schedra.net")]
    public void ChepBanMoi_UrlKhongHopLe_KhongCapUrlToken_VanImLang_VaNoiRoLyDo(string url)
    {
        var dest = ProductManExtension.ChepBanMoi(DungNguon(), new HubExtensionConfig(url, Token), Log, Tam);

        Assert.NotNull(dest);
        KhongCoUrlToken(dest!);
        Assert.Contains(_log, l => l.Contains("chưa hợp lệ"));
    }

    [Fact]
    public void ChepBanMoi_TokenRong_KhongCapUrlToken()
    {
        var dest = ProductManExtension.ChepBanMoi(DungNguon(), new HubExtensionConfig("https://api.schedra.net", "   "), Log, Tam);
        KhongCoUrlToken(dest!);
    }

    [Fact]
    public void ChepBanMoi_UrlNgoaiHostPermissions_KhongCapUrlToken_NoiRoKhongImLang()
    {
        var dest = ProductManExtension.ChepBanMoi(DungNguon(), new HubExtensionConfig("https://hub.khac.example", Token), Log, Tam);

        Assert.NotNull(dest);                                                           // extension vẫn nạp (im lặng), chỉ không có url/token
        KhongCoUrlToken(dest!);
        Assert.Contains(_log, l => l.Contains("host_permissions") && l.Contains("https://hub.khac.example"));
    }

    [Fact]
    public void ChepBanMoi_LocalhostMoiCong_DuocPhep()
    {
        var dest = ProductManExtension.ChepBanMoi(DungNguon(), new HubExtensionConfig("http://localhost:8088/", Token), Log, Tam);
        var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(dest!, ProductManExtension.TenFileCauHinh))).RootElement;
        Assert.Equal("http://localhost:8088", cfg.GetProperty("url").GetString());      // chuẩn hoá: bỏ "/" cuối, giữ cổng
    }

    [Fact]
    public void ChepBanMoi_MoiLanMotThuMucMoi_VaDonBanCu()
    {
        var src = DungNguon();
        var a = ProductManExtension.ChepBanMoi(src, null, Log, Tam);
        var b = ProductManExtension.ChepBanMoi(src, null, Log, Tam);

        Assert.NotEqual(a, b);                                                          // đường dẫn mới ⇒ extension ID mới ⇒ SW + storage mới tinh
        Assert.False(Directory.Exists(a));                                              // bản cũ đã dọn
        Assert.True(Directory.Exists(b));
    }

    [Fact]
    public void ChepBanMoi_ThieuNguon_TraNull_VaCanhBaoDungMotLan()
    {
        Assert.Null(ProductManExtension.ChepBanMoi(null, null, Log, Tam));
        Assert.Null(ProductManExtension.ChepBanMoi("", null, Log, Tam));
        Assert.Null(ProductManExtension.ChepBanMoi(null, new HubExtensionConfig("https://api.schedra.net", Token), Log, Tam));

        var canhBao = _log.Where(l => l.Contains("Product Man") && l.Contains("Không tìm thấy")).ToList();
        Assert.Single(canhBao);                                                         // mỗi vòng check đơn mở Brave lại — không spam
    }

    [Fact]
    public void ChepBanMoi_LoiIO_KhongNem_TraNull_CoNhatKy()
    {
        var kq = ProductManExtension.ChepBanMoi(Path.Combine(_goc, "khong-ton-tai"), null, Log, Tam);

        Assert.Null(kq);
        Assert.Contains(_log, l => l.Contains("Không chuẩn bị được extension Product Man"));
    }

    // ══════════════════════════════════════ 4. Danh sách extension của Launch ══════════════════════════════════════

    [Fact]
    public void ChuanBiExtension_ShopeeOrdersTruoc_ProductManSau_VaThieuProductManVanMoDuocVoiShopeeOrders()
    {
        var orders = DungNguon("orders-src");
        var pm = DungNguon("pm-src");

        var hai = OrdersBridgeLauncher.ChuanBiExtension(orders, napProductMan: true, new HubExtensionConfig("https://api.schedra.net", Token), Log, pm, Tam);
        Assert.Equal(2, hai.Count);
        Assert.Contains("shopee-orders", hai[0]);                                       // cầu nối đứng đầu — BrowserProfileGuard nhận diện qua đây
        Assert.Contains("shopee-seller-sync-bridge", hai[1]);

        var mot = OrdersBridgeLauncher.ChuanBiExtension(orders, napProductMan: true, null, Log, srcProductMan: null, gocTam: Tam);
        var duy = Assert.Single(mot);                                                   // KHÔNG làm hỏng check đơn khi thiếu Product Man
        Assert.Contains("shopee-orders", duy);
    }

    [Fact]
    public void ChuanBiExtension_DongLenhBrave_VanChuaShopeeOrders_DeKillBrowsersOnProfileNhanDien()
    {
        var hai = new[] { @"C:\t\shopee-orders-bridge\shopee-orders-abc", @"C:\t\shopee-seller-sync-bridge\sync-def" };
        var args = BraveLaunchArgs.BuildCleanPocArgs(@"C:\prof", hai, "https://banhang.shopee.vn/");
        var dongLenh = string.Join(" ", args);

        Assert.Contains("shopee-orders", dongLenh);
        // Bộ lọc tiến trình của BrowserProfileGuard vẫn bắt được Brave này theo chuỗi 'shopee-orders'.
        Assert.Contains("shopee-orders", BrowserProfileGuard.BuildProcessFilter(@"C:\prof", alsoMatchBridgeExtension: true));
        // Và thư mục Product Man KHÔNG chứa chuỗi đó — nếu chứa, một Brave chỉ-có-Product-Man (không phải của cầu nối) cũng bị giết nhầm.
        Assert.DoesNotContain("shopee-orders", hai[1]);
    }

    [Fact]
    public void ChuanBiExtension_DongLenhBrave_LanXem_KhongChuaShopeeOrders_NenCheckDonKhongGietNham()
    {
        var hai = new[] { @"C:\t\od-ho-so-xem-ext\ext-abc", @"C:\t\od-ho-so-xem-sync\sync-def" };
        var args = BraveLaunchArgs.BuildCleanPocArgs(@"C:\app\profiles\xem\12-brave", hai, "https://banhang.shopee.vn/");
        var dongLenh = string.Join(" ", args);

        Assert.DoesNotContain("shopee-orders", dongLenh);
        // Bộ lọc giết của làn Chính (theo chuỗi 'shopee-orders' hoặc theo hồ sơ chính 12-brave) KHÔNG khớp dòng lệnh cửa sổ xem.
        Assert.DoesNotContain(@"profiles\12-brave", dongLenh);
        // …còn bộ lọc của chính làn Xem thì khớp (dấu giết od-ho-so-xem).
        Assert.Contains("od-ho-so-xem", BrowserProfileGuard.BuildProcessFilter(@"C:\app\profiles\xem\12-brave", LanCauNoi.Xem.DauGiet));
    }

    [Fact]
    public void CopyDirectory_BoQua_LoaiDungThuMucVaFile_KhongTruyenThiChepHet()
    {
        var src = DungNguon();
        var hetDir = Path.Combine(_goc, "het");
        OrdersBridgeLauncher.CopyDirectory(src, hetDir);                                // gọi kiểu cũ: chép hết
        Assert.True(Directory.Exists(Path.Combine(hetDir, "tests")));
        Assert.True(File.Exists(Path.Combine(hetDir, "README.md")));

        var locDir = Path.Combine(_goc, "loc");
        OrdersBridgeLauncher.CopyDirectory(src, locDir, rel => rel == "tests" || rel == "con/x.js");
        Assert.False(Directory.Exists(Path.Combine(locDir, "tests")));
        Assert.False(File.Exists(Path.Combine(locDir, "con", "x.js")));                 // lọc được cả file ở thư mục con (đường dẫn tương đối ngăn bằng '/')
        Assert.True(File.Exists(Path.Combine(locDir, "README.md")));
    }

    // ══════════════════════════════════════ 5. Hàm thuần ══════════════════════════════════════

    [Theory]
    [InlineData("https://api.schedra.net", "https://api.schedra.net")]
    [InlineData("https://api.schedra.net/", "https://api.schedra.net")]
    [InlineData("  https://api.schedra.net/x/y?z=1 ", "https://api.schedra.net")]
    [InlineData("http://localhost:8088", "http://localhost:8088")]
    [InlineData("http://127.0.0.1:8088/", "http://127.0.0.1:8088")]
    [InlineData("https://hub.example.com:8443", "https://hub.example.com:8443")]
    [InlineData("http://api.schedra.net", null)]       // http ra ngoài máy
    [InlineData("http://192.168.1.5", null)]
    [InlineData("ftp://x", null)]
    [InlineData("api.schedra.net", null)]              // thiếu scheme
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ChuanHoaUrlHub_KhopNormalizeHubUrlCuaExtension(string? vao, string? mong)
        => Assert.Equal(mong, ProductManExtension.ChuanHoaUrlHub(vao));

    [Theory]
    [InlineData("https://api.schedra.net", true)]
    [InlineData("http://localhost:8088", true)]          // Chrome bỏ qua cổng khi so mẫu host
    [InlineData("http://127.0.0.1:9", true)]
    [InlineData("https://localhost", false)]             // khác scheme với mẫu http://localhost/*
    [InlineData("https://api.schedra.net.evil.com", false)]
    [InlineData("https://evil-api.schedra.net", false)]
    [InlineData("https://hub.khac.example", false)]
    [InlineData("ftp://api.schedra.net", false)]
    public void HostPermissionsPhuUrl_BangThatCuaManifest(string url, bool mong)
        => Assert.Equal(mong, ProductManExtension.HostPermissionsPhuUrl(url, HostPermissionsThat));

    [Fact]
    public void HostPermissionsPhuUrl_Wildcard()
    {
        Assert.True(ProductManExtension.HostPermissionsPhuUrl("https://a.b.example.com", new[] { "https://*.example.com/*" }));
        Assert.True(ProductManExtension.HostPermissionsPhuUrl("https://example.com", new[] { "https://*.example.com/*" }));
        Assert.False(ProductManExtension.HostPermissionsPhuUrl("https://badexample.com", new[] { "https://*.example.com/*" }));
        Assert.True(ProductManExtension.HostPermissionsPhuUrl("http://x.test", new[] { "*://*/*" }));
        Assert.True(ProductManExtension.HostPermissionsPhuUrl("https://x.test", new[] { "<all_urls>" }));
        Assert.False(ProductManExtension.HostPermissionsPhuUrl("https://x.test", Array.Empty<string>()));
    }

    [Fact]
    public void DungNoiDungCauHinh_NguyenVanKhop_TestNodeCuaExtension()
    {
        // Hai chuỗi này được chép NGUYÊN VĂN sang tests/quiet.test.mjs (FILE_QUIET_NOHUB / dạng đầy đủ) — đổi tên khoá bên nào thì phải đổi cả hai.
        Assert.Equal("{\"source\":\"orders-app\",\"quietAuto\":true}", ProductManExtension.DungNoiDungCauHinh(null, null));
        Assert.Equal("{\"source\":\"orders-app\",\"quietAuto\":true,\"url\":\"https://api.example.com\",\"token\":\"tok-app\"}",
            ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "tok-app"));
    }

    [Fact]
    public void DungNoiDungCauHinh_DeleteCheck_ChiGhiKhiDuocBat_VaKhopTestNodeCuaExtension()
    {
        // Chép NGUYÊN VĂN sang tests/quiet.test.mjs (FILE_VIEW) — cờ cửa sổ xem: tự hỏi Hub yêu cầu xoá SP khi vào shop. Mặc định (false) KHÔNG ghi khoá ⇒ byte y hệt bản cũ.
        Assert.Equal("{\"source\":\"orders-app\",\"quietAuto\":true,\"deleteCheck\":true}", ProductManExtension.DungNoiDungCauHinh(null, null, deleteCheck: true));
        Assert.Equal("{\"source\":\"orders-app\",\"quietAuto\":true,\"deleteCheck\":true,\"url\":\"https://api.example.com\",\"token\":\"tok-app\"}",
            ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "tok-app", deleteCheck: true));
        Assert.Equal("{\"source\":\"orders-app\",\"quietAuto\":true}", ProductManExtension.DungNoiDungCauHinh(null, null, deleteCheck: false));
        Assert.DoesNotContain("deleteCheck", ProductManExtension.DungNoiDungCauHinh("https://api.example.com", "tok-app", deleteCheck: false));
    }

    [Fact]
    public void DungNoiDungCauHinh_DeleteLive_CoCoRiengVaKhopTestNodeCuaExtension()
    {
        const string Khoa = "0123456789abcdef0123456789abcdef";
        // Chép NGUYÊN VĂN sang tests/app-drive.test.mjs — cờ deleteLive CHỈ khi có khoá + deleteCheck; deleteDrafts một mình không mở xoá SP đang bán.
        Assert.Equal("{\"source\":\"orders-app\",\"quietAuto\":true,\"deleteCheck\":true,\"appDriveKey\":\"" + Khoa + "\",\"deleteLive\":true}",
            ProductManExtension.DungNoiDungCauHinh(null, null, deleteCheck: true, appDriveKey: Khoa, deleteLive: true));
        Assert.Equal("{\"source\":\"orders-app\",\"quietAuto\":true,\"deleteCheck\":true,\"appDriveKey\":\"" + Khoa + "\",\"deleteDrafts\":true}",
            ProductManExtension.DungNoiDungCauHinh(null, null, deleteCheck: true, appDriveKey: Khoa, deleteDrafts: true));
        // thiếu khoá / thiếu deleteCheck ⇒ cờ không được ghi
        Assert.DoesNotContain("deleteLive", ProductManExtension.DungNoiDungCauHinh(null, null, deleteCheck: true, appDriveKey: null, deleteLive: true));
        Assert.DoesNotContain("deleteLive", ProductManExtension.DungNoiDungCauHinh(null, null, deleteCheck: false, appDriveKey: Khoa, deleteLive: true));
        Assert.DoesNotContain("deleteLive", ProductManExtension.DungNoiDungCauHinh(null, null, deleteCheck: true, appDriveKey: Khoa));
    }

    [Fact]
    public void ChepBanMoi_DeleteLive_GhiVaoFileCauHinhChiKhiDuocBat()
    {
        const string Khoa = "0123456789abcdef0123456789abcdef";
        var src = DungNguon();
        var co = ProductManExtension.ChepBanMoi(src, null, Log, Tam, deleteCheck: true, appDriveKey: Khoa, deleteLive: true)!;
        var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(co, ProductManExtension.TenFileCauHinh))).RootElement;
        Assert.True(cfg.GetProperty("deleteLive").GetBoolean());
        Assert.False(cfg.TryGetProperty("deleteDrafts", out _));
        var khong = ProductManExtension.ChepBanMoi(src, null, Log, Tam, deleteCheck: true, appDriveKey: Khoa)!;
        Assert.False(JsonDocument.Parse(File.ReadAllText(Path.Combine(khong, ProductManExtension.TenFileCauHinh))).RootElement.TryGetProperty("deleteLive", out _));
    }

    [Fact]
    public void ChepBanMoi_DeleteCheck_GhiVaoFileCauHinhChiKhiDuocBat()
    {
        var src = DungNguon();
        var co = ProductManExtension.ChepBanMoi(src, null, Log, Tam, deleteCheck: true)!;
        var cfgCo = JsonDocument.Parse(File.ReadAllText(Path.Combine(co, ProductManExtension.TenFileCauHinh))).RootElement;
        Assert.True(cfgCo.GetProperty("quietAuto").GetBoolean());                        // vẫn im lặng — cờ chỉ thêm quyền tự hỏi yêu cầu xoá
        Assert.True(cfgCo.GetProperty("deleteCheck").GetBoolean());

        var khong = ProductManExtension.ChepBanMoi(src, null, Log, Tam)!;                // mặc định: không cờ
        var cfgKhong = JsonDocument.Parse(File.ReadAllText(Path.Combine(khong, ProductManExtension.TenFileCauHinh))).RootElement;
        Assert.False(cfgKhong.TryGetProperty("deleteCheck", out _));
    }

    [Fact]
    public void ChepBanMoi_KhongGhiDuocFileCauHinh_KhongNapProductMan_ThaChoThieuHonLaTuGoi()
    {
        // Nguồn có sẵn MỘT THƯ MỤC tên app-config.json ⇒ ghi file cùng tên thất bại. Thiếu công tắc im lặng thì extension tự gọi Shopee/Hub mỗi lần
        // nạp trang ⇒ KHÔNG được nạp nó (trả null), kèm nhật ký nói rõ.
        var src = DungNguon();
        Directory.CreateDirectory(Path.Combine(src, ProductManExtension.TenFileCauHinh));

        var kq = ProductManExtension.ChepBanMoi(src, new HubExtensionConfig("https://api.schedra.net", Token), Log, Tam);

        Assert.Null(kq);
        Assert.Contains(_log, l => l.Contains("KHÔNG nạp Product Man"));
        Assert.DoesNotContain(_log, l => l.Contains(Token));
    }

    [Fact]
    public void DungNoiDungCauHinh_EscapeDungKyTuDacBiet_RoiDocLaiNguyenVan()
    {
        var token = "a\"b\\c/d é\n";
        var json = ProductManExtension.DungNoiDungCauHinh("https://api.schedra.net", token);

        var r = JsonDocument.Parse(json).RootElement;
        Assert.Equal(token, r.GetProperty("token").GetString());
        Assert.Equal("https://api.schedra.net", r.GetProperty("url").GetString());
        Assert.True(r.GetProperty("quietAuto").GetBoolean());
    }

    [Fact]
    public void ChonTuCauHinhDangDung_TokenDiDungCapVoiUrlDangDung()
    {
        // Máy chạy server nội bộ: client trỏ localhost:<cổng>, token = token server.
        var srv = HubExtensionConfig.ChonTuCauHinhDangDung("http://localhost:8088", true, 8088, " TS ", "https://api.schedra.net", "TC");
        Assert.Equal(new HubExtensionConfig("http://localhost:8088", "TS"), srv);

        // Client thường: URL + token đã lưu (so URL bỏ "/" cuối, không phân biệt hoa/thường).
        var cli = HubExtensionConfig.ChonTuCauHinhDangDung("https://API.schedra.net/", false, 8088, "TS", "https://api.schedra.net", " TC ");
        Assert.Equal(new HubExtensionConfig("https://API.schedra.net", "TC"), cli);

        // Client đang dùng KHÔNG khớp cấu hình đã lưu (vừa sửa mà chưa kết nối lại) → không cấp token của Hub khác.
        Assert.Null(HubExtensionConfig.ChonTuCauHinhDangDung("https://hub.cu.example", false, 8088, "TS", "https://api.schedra.net", "TC"));
        // Server bật nhưng client đang dùng KHÔNG phải localhost của nó → rơi về cấu hình client, không lấy token server.
        Assert.Null(HubExtensionConfig.ChonTuCauHinhDangDung("https://hub.cu.example", true, 8088, "TS", "https://api.schedra.net", "TC"));
        // Hub chưa kết nối.
        Assert.Null(HubExtensionConfig.ChonTuCauHinhDangDung(null, true, 8088, "TS", "https://api.schedra.net", "TC"));
        Assert.Null(HubExtensionConfig.ChonTuCauHinhDangDung("  ", false, 8088, "TS", "https://api.schedra.net", "TC"));
        // Thiếu token.
        Assert.Null(HubExtensionConfig.ChonTuCauHinhDangDung("https://api.schedra.net", false, 8088, "TS", "https://api.schedra.net", " "));
        Assert.Null(HubExtensionConfig.ChonTuCauHinhDangDung("http://localhost:8088", true, 8088, "", "http://localhost:8088", null));
    }

    [Fact]
    public void HubExtensionConfig_ToString_CheToken()
    {
        var s = new HubExtensionConfig("https://api.schedra.net", Token).ToString();
        Assert.DoesNotContain(Token, s);
        Assert.Contains("https://api.schedra.net", s);
    }

    // ══════════════════════════════════════ 6. Khớp với extension THẬT + nối dây ══════════════════════════════════════

    [Fact]
    public void KhopExtensionThat_TenFileCauHinh_Nguon_VaHostPermissionsPhuUrlHubMacDinh()
    {
        var pm = BraveLaunchArgs.ResolveProductManExtension();
        Assert.NotNull(pm);

        var appConfigJs = File.ReadAllText(Path.Combine(pm!, "app-config.js"));
        Assert.Equal(ProductManExtension.TenFileCauHinh, Regex.Match(appConfigJs, "APP_CONFIG_FILE = \"([^\"]+)\"").Groups[1].Value);
        Assert.Equal(ProductManExtension.NguonCauHinh, Regex.Match(appConfigJs, "APP_CONFIG_SOURCE = \"([^\"]+)\"").Groups[1].Value);
        Assert.Contains("raw.quietAuto === true", appConfigJs);                         // tên khoá công tắc khớp bên C# (DungNoiDungCauHinh ghi quietAuto)

        // Hub mặc định của app + localhost (máy chạy server nội bộ) PHẢI nằm trong quyền host thật của manifest — không thì app cấp
        // cấu hình mà extension không gọi được. (Đổi URL Hub mặc định mà quên manifest là đỏ ở đây.)
        var perms = ProductManExtension.DocHostPermissions(Path.Combine(pm, "manifest.json"));
        Assert.NotEmpty(perms);
        Assert.True(ProductManExtension.HostPermissionsPhuUrl("https://api.schedra.net", perms));
        Assert.True(ProductManExtension.HostPermissionsPhuUrl("http://localhost:8088", perms));
        Assert.True(ProductManExtension.HostPermissionsPhuUrl("http://127.0.0.1:8088", perms));
    }

    [Fact]
    public void NoiDay_ChiMoListShopNapProductMan_VaMoiBraveDiQuaMotCuaDuyNhat()
    {
        var goc = ThuMucOrders();
        var coreSrc = Directory.GetFiles(Path.Combine(goc, "XuLyDonShopee.Core"), "*.cs", SearchOption.AllDirectories).Where(KhongLaObjBin).ToList();
        var appSrc = Directory.GetFiles(Path.Combine(goc, "XuLyDonShopee.App"), "*.cs", SearchOption.AllDirectories).Where(KhongLaObjBin).ToList();

        // Chỉ "Mở list shop" nạp Product Man ⇒ chỉ lối ĐÓ cần hook cấu hình Hub: vòng nền (AccountSession) KHÔNG truyền; TaoPhienCauNoi (lát cắt) truyền đúng MỘT lần
        // (để "Mở list shop" dùng) — các lát cắt khác không bật cờ nạp nên không bao giờ gọi nó.
        // Từ 10/12/2026 lối đó là XemLaneHost (Product Man), Orders.App không còn truyền hook này.
        var xemSrc = Directory.GetFiles(Path.Combine(goc, "..", "ProductMan", "Shopee.ProductMan.XemLane"), "*.cs", SearchOption.AllDirectories).Where(KhongLaObjBin).ToList();
        var truyen = xemSrc.Sum(f => Regex.Matches(File.ReadAllText(f), @"layCauHinhHub:\s*\(\)\s*=>\s*_svc\.LayCauHinhHub\(\)").Count);
        Assert.Equal(1, truyen);
        // Orders.App (TaoPhienCauNoi, làn Chính) vẫn truyền hook đúng MỘT chỗ nhưng không bao giờ bật cờ nạp ⇒ không gọi tới nó.
        Assert.Equal(1, appSrc.Sum(f => Regex.Matches(File.ReadAllText(f), @"layCauHinhHub:\s*\(\)\s*=>\s*_services\.LayCauHinhHubChoExtension\?\.Invoke\(\)").Count));
        Assert.DoesNotContain("layCauHinhHub:", File.ReadAllText(Path.Combine(goc, "XuLyDonShopee.App", "Services", "AccountSession.cs")).Replace("KHÔNG truyền layCauHinhHub", ""));
        // ĐÚNG MỘT chỗ App gọi "Mở list shop" và bật cờ nạp.
        var bat = xemSrc.Sum(f => Regex.Matches(File.ReadAllText(f), @"MoDenDanhSachShopAsync\([^)]*napProductMan:\s*true").Count);
        var goiMoDen = xemSrc.Sum(f => Regex.Matches(File.ReadAllText(f), @"\.MoDenDanhSachShopAsync\(").Count);
        Assert.Equal(1, bat);
        Assert.Equal(1, goiMoDen);

        // MỘT cửa duy nhất mở Brave có extension: PocCleanLauncher.Open chỉ được gọi từ OrdersBridgeLauncher; Launch chỉ từ OrdersBridgeSession.
        var moi = coreSrc.Concat(appSrc).Where(f => Regex.IsMatch(File.ReadAllText(f), @"PocCleanLauncher\.Open\(")).Select(Path.GetFileName).ToList();
        Assert.Equal(new[] { "OrdersBridgeLauncher.cs" }, moi);
        var launch = coreSrc.Concat(appSrc).Where(f => Regex.IsMatch(File.ReadAllText(f), @"OrdersBridgeLauncher\.Launch\(")).Select(Path.GetFileName).ToList();
        Assert.Equal(new[] { "OrdersBridgeSession.cs" }, launch);

        // Phiên truyền cấu hình Hub (hook của App) xuống Launch — thiếu là Brave nạp Product Man nhưng không có cấu hình.
        var phien = File.ReadAllText(Path.Combine(goc, "XuLyDonShopee.Core", "Services", "OrdersBridgeSession.cs"));
        // (+ khoá điều khiển "Quản lý SP": chỉ truyền khi nạp Product Man; launcher chỉ ghi nó ở làn Xem — xem QuanLySpRigTests.)
        Assert.Contains("OrdersBridgeLauncher.Launch(_userDataDir, startUrl, _log, nap ? LayCauHinhHubAnToan() : null, nap, _lan, khoaDieuKhien, choXoaNhap, choXoaLive)", phien);

        // Và Launch thật sự nạp cả hai: gọi ChuanBiExtension rồi Open với danh sách đó.
        var launcher = File.ReadAllText(Path.Combine(goc, "XuLyDonShopee.Core", "Services", "OrdersBridgeLauncher.cs"));
        Assert.Matches(@"ChuanBiExtension\(srcExt,\s*napProductMan,\s*hub,\s*log,\s*napProductMan \? BraveLaunchArgs\.ResolveProductManExtension\(\) : null,\s*lan:\s*lan,\s*appDriveKey:\s*appDriveKey,\s*deleteDrafts:\s*deleteDrafts,\s*deleteLive:\s*deleteLive\)", launcher);
        Assert.Contains("PocCleanLauncher.Open(userDataDir, startUrl, duongDanExt)", launcher);
    }

    /// <summary>
    /// Khoá nối dây giữ cửa sổ xem TÁCH khỏi hồ sơ/cổng check đơn: <c>Launch</c> giải phóng hồ sơ theo LÀN (không phải overload bool — overload đó khớp
    /// theo extension làn Chính và sẽ giết nhầm/bỏ sót), và <c>StartBridgeAndLaunch</c> mở cổng của LÀN (không phải cổng 47821 cố định).
    /// </summary>
    [Fact]
    public void NoiDay_LaunchGiaiPhongHoSoTheoLan_VaCauNoiMoCongCuaLan()
    {
        var goc = ThuMucOrders();
        var launcher = File.ReadAllText(Path.Combine(goc, "XuLyDonShopee.Core", "Services", "OrdersBridgeLauncher.cs"));
        Assert.Matches(@"BrowserProfileGuard\.FreeProfile\(userDataDir,\s*lan,\s*log\)", launcher);
        Assert.DoesNotMatch(@"BrowserProfileGuard\.FreeProfile\(userDataDir,\s*(true|false)", launcher);

        var phien = File.ReadAllText(Path.Combine(goc, "XuLyDonShopee.Core", "Services", "OrdersBridgeSession.cs"));
        Assert.Matches(@"_channel\.Start\(_lan\.Cong\)", phien);
        Assert.DoesNotMatch(@"_channel\.Start\(\s*OrdersBridgeChannel\.BridgePort", phien);
    }

    private static bool KhongLaObjBin(string f)
        => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
           && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar);

    private static string ThuMucOrders()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var orders = Path.Combine(d.FullName, "app", "Orders");
            if (File.Exists(Path.Combine(orders, "XuLyDonShopee.Core", "XuLyDonShopee.Core.csproj")))
            {
                return orders;
            }
        }
        throw new InvalidOperationException("Không thấy thư mục app/Orders/ từ " + AppContext.BaseDirectory);
    }
}
