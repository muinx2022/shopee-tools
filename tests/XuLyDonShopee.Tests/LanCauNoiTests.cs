using System;
using System.IO;
using System.Linq;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Làn cầu nối thứ hai "Xem" (plan <c>plans/2026-12-09-ho-so-xem-rieng-cho-mo-shop.md</c>, Bước 1): hồ sơ riêng, bộ lọc giết,
/// thư mục tạm theo làn, vá cổng vào bản chép extension. Mọi test chạm đĩa dùng gốc tạm riêng (<c>gocTam</c>), không đụng <c>%TEMP%</c> thật.
/// </summary>
public class LanCauNoiTests : IDisposable
{
    private readonly string _goc = Path.Combine(Path.GetTempPath(), "xlds_lan_" + Guid.NewGuid().ToString("N"));

    public LanCauNoiTests() => Directory.CreateDirectory(_goc);

    public void Dispose()
    {
        try { Directory.Delete(_goc, true); } catch { /* bỏ qua */ }
    }

    private const string DongCong = "const DEFAULT_PORT = 47821;";

    /// <summary>Extension giả: manifest + content.js + core.js (mỗi file đúng 1 dòng cổng) + shared/.</summary>
    private string DungNguon(string ten = "src", string? content = null, string? core = null)
    {
        var src = Path.Combine(_goc, ten);
        Directory.CreateDirectory(Path.Combine(src, "shared"));
        File.WriteAllText(Path.Combine(src, "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(src, "content.js"), content ?? "(function(){\n  " + DongCong + " // x\n})();\n");
        File.WriteAllText(Path.Combine(src, "core.js"), core ?? "export " + DongCong + " // y\n");
        File.WriteAllText(Path.Combine(src, "shared", "u.js"), "export const u = 1;");
        return src;
    }

    // ══════════════════════════════════════ LanCauNoi ══════════════════════════════════════

    [Fact]
    public void Chinh_TrungHangSoCu_VaXemKhongChuaShopeeOrders()
    {
        Assert.Equal(OrdersBridgeChannel.BridgePort, LanCauNoi.Chinh.Cong);
        Assert.Equal(47821, LanCauNoi.Chinh.Cong);
        Assert.Equal("shopee-orders-bridge", LanCauNoi.Chinh.GocTamExt);
        Assert.Equal("shopee-orders-", LanCauNoi.Chinh.TienToBanChep);
        Assert.Equal("shopee-seller-sync-bridge", LanCauNoi.Chinh.GocTamProductMan);
        Assert.Equal("shopee-orders", LanCauNoi.Chinh.DauGiet);

        Assert.Equal(47822, LanCauNoi.Xem.Cong);
        Assert.Equal("od-ho-so-xem", LanCauNoi.Xem.DauGiet);
        foreach (var s in new[] { LanCauNoi.Xem.GocTamExt, LanCauNoi.Xem.TienToBanChep, LanCauNoi.Xem.GocTamProductMan, LanCauNoi.Xem.DauGiet })
        {
            Assert.DoesNotContain("shopee-orders", s);
        }
    }

    // ══════════════════════════════════════ BrowserProfilePaths ══════════════════════════════════════

    [Fact]
    public void ForAccountXem_RaProfilesXemIdKind()
    {
        var sep = Path.DirectorySeparatorChar;
        var p = BrowserProfilePaths.ForAccountXem(@"C:\data", 12, " Brave ");
        Assert.EndsWith($"profiles{sep}xem{sep}12-brave", p);
        Assert.Contains($"{sep}profiles{sep}", p);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(123)]
    public void ForAccountXem_KhongLaChuoiConCuaDuongChinhVaNguocLai(long id)
    {
        // Bộ lọc giết so CHỨA CHUỖI: hai đường không được lồng nhau, bất kể id (1 vs 12 vs 123).
        var chinh = BrowserProfilePaths.ForAccount(@"C:\data", id, "brave");
        foreach (var idKhac in new long[] { 1, 12, 123 })
        {
            var xem = BrowserProfilePaths.ForAccountXem(@"C:\data", idKhac, "brave");
            Assert.DoesNotContain(chinh, xem, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(xem, chinh, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    public void ForAccountXemWorker_KhongLongChuoiVoiXemChinhMarketing(long id)
    {
        var worker = BrowserProfilePaths.ForAccountXemWorker(@"C:\data", id, "brave", 1);
        Assert.Contains($"xem-viec", worker);
        foreach (var idKhac in new long[] { 1, 12, 123 })
        {
            var xem = BrowserProfilePaths.ForAccountXem(@"C:\data", idKhac, "brave");
            var chinh = BrowserProfilePaths.ForAccount(@"C:\data", idKhac, "brave");
            var mkt = BrowserProfilePaths.ForAccountMarketing(@"C:\data", idKhac, "brave");
            foreach (var kia in new[] { xem, chinh, mkt })
            {
                Assert.DoesNotContain(kia, worker, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(worker, kia, StringComparison.OrdinalIgnoreCase);
            }
        }
        var w2 = BrowserProfilePaths.ForAccountXemWorker(@"C:\data", id, "brave", 2);
        Assert.DoesNotContain(worker, w2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(w2, worker, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void XemWorker_CongVaGocTam_KhongChuaShopeeOrders()
    {
        var w = LanCauNoi.XemWorker(1);
        Assert.Equal(47831, w.Cong);
        Assert.Equal("xem-viec-1", w.Ten);
        Assert.True(LanCauNoi.LaCuaSoXem(w));
        Assert.True(LanCauNoi.LaCuaSoXem(LanCauNoi.Xem));
        Assert.False(LanCauNoi.LaCuaSoXem(LanCauNoi.Chinh));
        foreach (var s in new[] { w.GocTamExt, w.TienToBanChep, w.GocTamProductMan, w.DauGiet })
            Assert.DoesNotContain("shopee-orders", s);
        Assert.NotEqual(LanCauNoi.Xem.GocTamExt, w.GocTamExt);
        Assert.NotEqual(LanCauNoi.Xem.DauGiet, w.DauGiet);
    }

    [Fact]
    public void ChuanBiExtension_LanWorker_GhiKhoa_KhongXoaGocXem()
    {
        var src = DungNguon("orders-w");
        var pm = Path.Combine(_goc, "pm-w");
        Directory.CreateDirectory(pm);
        File.WriteAllText(Path.Combine(pm, "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(pm, "content.js"), "const DEFAULT_PORT = 47821;");
        var tam = Path.Combine(_goc, "tam-w");
        const string khoa = "0123456789abcdef0123456789abcdef";
        var xem = OrdersBridgeLauncher.ChuanBiExtension(src, true, null, null, pm, tam, LanCauNoi.Xem, khoa);
        var worker = OrdersBridgeLauncher.ChuanBiExtension(src, true, null, null, pm, tam, LanCauNoi.XemWorker(1), khoa);
        Assert.True(Directory.Exists(xem[0]));
        Assert.True(Directory.Exists(xem[1]));
        var fileW = File.ReadAllText(Path.Combine(worker[1], ProductManExtension.TenFileCauHinh));
        Assert.Contains($"\"appDriveKey\":\"{khoa}\"", fileW);
        var chinh = OrdersBridgeLauncher.ChuanBiExtension(src, true, null, null, pm, tam, LanCauNoi.Chinh, khoa);
        Assert.DoesNotContain("appDriveKey", File.ReadAllText(Path.Combine(chinh[1], ProductManExtension.TenFileCauHinh)));
        Assert.StartsWith(Path.Combine(tam, "od-xv-w1-ext"), worker[0]);
        Assert.DoesNotContain("od-ho-so-xem", worker[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildProcessFilter_DauGietXem_KhongKhopDongLenhWorker()
    {
        var hoSo = BrowserProfilePaths.ForAccountXem(@"C:\data", 12, "brave");
        var f = BrowserProfileGuard.BuildProcessFilter(hoSo, LanCauNoi.Xem.DauGiet);
        var w2 = LanCauNoi.XemWorker(2);
        foreach (var s in new[] { w2.GocTamExt, w2.GocTamProductMan, w2.DauGiet, w2.TienToBanChep })
            Assert.DoesNotContain("od-ho-so-xem", s, StringComparison.OrdinalIgnoreCase);
        var dongWorker = $@"C:\Brave\brave.exe --user-data-dir=C:\data\xem-viec\2 --load-extension=C:\Temp\{w2.GocTamExt}\abc";
        Assert.DoesNotContain(LanCauNoi.Xem.DauGiet, dongWorker, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("od-ho-so-xem", f);
        Assert.DoesNotContain(w2.DauGiet, f);
        var dongCu = @"C:\Brave\brave.exe --load-extension=C:\Temp\od-ho-so-xem-w2-ext\abc";
        Assert.Contains("od-ho-so-xem", dongCu, StringComparison.OrdinalIgnoreCase);
    }

    // ══════════════════════════════════════ BrowserProfileGuard ══════════════════════════════════════

    [Fact]
    public void BuildProcessFilter_DauGietXem_ChuaDauXemKhongChuaShopeeOrders()
    {
        var hoSo = BrowserProfilePaths.ForAccountXem(@"C:\data", 12, "brave");
        var f = BrowserProfileGuard.BuildProcessFilter(hoSo, LanCauNoi.Xem.DauGiet);
        Assert.Contains("$_.CommandLine -like '*od-ho-so-xem*'", f);
        Assert.Contains("$_.CommandLine -like '*" + hoSo + "*'", f);
        Assert.DoesNotContain("shopee-orders", f);

        Assert.Equal(BrowserProfileGuard.BuildProcessFilter(hoSo, (string?)null),
            BrowserProfileGuard.BuildProcessFilter(hoSo, alsoMatchBridgeExtension: false));
    }

    [Fact]
    public void BuildProcessFilter_BanBool_GiongTungByteBanMoiVoiDauCu()
    {
        const string hoSo = @"C:\Users\Ng Xuan Mui\AppData\Roaming\XuLyDonShopee\profiles\30-brave";
        Assert.Equal(BrowserProfileGuard.BuildProcessFilter(hoSo, alsoMatchBridgeExtension: true),
            BrowserProfileGuard.BuildProcessFilter(hoSo, LanCauNoi.Chinh.DauGiet));
        // Y nguyên chuỗi cũ viết tay.
        Assert.Equal("$_.Name -in 'brave.exe','chrome.exe','msedge.exe' -and ($_.CommandLine -like '*" + hoSo
            + "*' -or $_.CommandLine -like '*shopee-orders*')",
            BrowserProfileGuard.BuildProcessFilter(hoSo, alsoMatchBridgeExtension: true));
        Assert.Equal("$_.Name -in 'brave.exe','chrome.exe','msedge.exe' -and ($_.CommandLine -like '*" + hoSo + "*')",
            BrowserProfileGuard.BuildProcessFilter(hoSo, alsoMatchBridgeExtension: false));
    }

    [Fact]
    public void DongLenhCuaSoXem_KhongChuaShopeeOrders_VaKhongChuaDuongHoSoChinh()
    {
        var hoSoXem = BrowserProfilePaths.ForAccountXem(@"C:\data", 12, "brave");
        var hoSoChinh = BrowserProfilePaths.ForAccount(@"C:\data", 12, "brave");
        var ext = Path.Combine(Path.GetTempPath(), LanCauNoi.Xem.GocTamExt, LanCauNoi.Xem.TienToBanChep + "abc");
        var sync = Path.Combine(Path.GetTempPath(), LanCauNoi.Xem.GocTamProductMan, "sync-def");
        var dong = string.Join(" ", BraveLaunchArgs.BuildCleanPocArgs(hoSoXem, new[] { ext, sync }, "https://banhang.shopee.vn/#_od_ws=47822"));

        Assert.DoesNotContain("shopee-orders", dong);
        Assert.DoesNotContain(hoSoChinh, dong, StringComparison.OrdinalIgnoreCase);
        // Bộ lọc của làn Chính (hồ sơ chính + shopee-orders) không khớp dòng lệnh này.
        Assert.DoesNotContain(hoSoChinh, dong);
        Assert.Contains("od-ho-so-xem", dong);
    }

    // ══════════════════════════════════════ OrdersBridgeLauncher ══════════════════════════════════════

    [Fact]
    public void ChuanBiExtension_LanXem_ChepVaoGocXem_VaCongDaVa()
    {
        var src = DungNguon();
        var tam = Path.Combine(_goc, "tam");
        var ds = OrdersBridgeLauncher.ChuanBiExtension(src, napProductMan: false, null, null, null, tam, LanCauNoi.Xem);

        var dest = Assert.Single(ds);
        Assert.Equal(Path.Combine(tam, "od-ho-so-xem-ext"), Path.GetDirectoryName(dest));
        Assert.StartsWith("ext-", Path.GetFileName(dest));
        Assert.DoesNotContain("shopee-orders", dest);
        foreach (var f in new[] { "content.js", "core.js" })
        {
            var s = File.ReadAllText(Path.Combine(dest, f));
            Assert.Contains("const DEFAULT_PORT = 47822;", s);
            Assert.DoesNotContain("47821", s);
        }
        Assert.True(File.Exists(Path.Combine(dest, "shared", "u.js")));
        // Nguồn không bị đụng.
        Assert.Contains("47821", File.ReadAllText(Path.Combine(src, "content.js")));
    }

    [Fact]
    public void ChuanBiExtension_LanChinh_BanChepGiongNguonTungByte_GocCu()
    {
        var src = DungNguon();
        var tam = Path.Combine(_goc, "tam");
        foreach (var lan in new LanCauNoi?[] { null, LanCauNoi.Chinh })
        {
            var dest = Assert.Single(OrdersBridgeLauncher.ChuanBiExtension(src, false, null, null, null, tam, lan));
            Assert.Equal(Path.Combine(tam, "shopee-orders-bridge"), Path.GetDirectoryName(dest));
            Assert.StartsWith("shopee-orders-", Path.GetFileName(dest));
            foreach (var f in new[] { "content.js", "core.js", "manifest.json", Path.Combine("shared", "u.js") })
            {
                Assert.Equal(File.ReadAllBytes(Path.Combine(src, f)), File.ReadAllBytes(Path.Combine(dest, f)));
            }
        }
    }

    [Fact]
    public void ChuanBiExtension_MoiLanChiXoaBanChepCuaLanMinh()
    {
        var src = DungNguon();
        var tam = Path.Combine(_goc, "tam");
        string[] gia =
        {
            Path.Combine(tam, "od-ho-so-xem-ext", "ext-gia"), Path.Combine(tam, "od-ho-so-xem-sync", "sync-gia"),
            Path.Combine(tam, "shopee-orders-bridge", "shopee-orders-gia"), Path.Combine(tam, "shopee-seller-sync-bridge", "sync-gia"),
        };
        foreach (var g in gia) { Directory.CreateDirectory(g); }

        OrdersBridgeLauncher.ChuanBiExtension(src, false, null, null, null, tam, LanCauNoi.Chinh);
        Assert.False(Directory.Exists(gia[2]));
        Assert.False(Directory.Exists(gia[3]));
        Assert.True(Directory.Exists(gia[0]));
        Assert.True(Directory.Exists(gia[1]));

        OrdersBridgeLauncher.ChuanBiExtension(src, false, null, null, null, tam, LanCauNoi.Xem);
        Assert.False(Directory.Exists(gia[0]));
        Assert.False(Directory.Exists(gia[1]));
        // Làn Chính vừa chép bản mới ở lượt trước — làn Xem không được xoá nó.
        Assert.Single(Directory.GetDirectories(Path.Combine(tam, "shopee-orders-bridge")));
    }

    [Fact]
    public void DonBanChepCuaLan_DonCaHaiGocCuaLan_KhongDungLanKia()
    {
        var tam = Path.Combine(_goc, "tam");
        string[] gia =
        {
            Path.Combine(tam, "od-ho-so-xem-ext", "ext-gia"), Path.Combine(tam, "od-ho-so-xem-sync", "sync-gia"),
            Path.Combine(tam, "shopee-orders-bridge", "shopee-orders-gia"), Path.Combine(tam, "shopee-seller-sync-bridge", "sync-gia"),
        };
        foreach (var g in gia) { Directory.CreateDirectory(g); }

        OrdersBridgeLauncher.DonBanChepCuaLan(LanCauNoi.Xem, tam);
        Assert.False(Directory.Exists(gia[0]));
        Assert.False(Directory.Exists(gia[1]));
        Assert.True(Directory.Exists(gia[2]));
        Assert.True(Directory.Exists(gia[3]));
    }

    [Fact]
    public void DonBanChepCuaLan_CoMoc_ThuMucTaoSauMocSongSot()
    {
        var tam = Path.Combine(_goc, "tam");
        var cu = Path.Combine(tam, "od-ho-so-xem-ext", "ext-cu");
        var cuPm = Path.Combine(tam, "od-ho-so-xem-sync", "sync-cu");
        Directory.CreateDirectory(cu);
        Directory.CreateDirectory(cuPm);
        // Mốc = "bây giờ" + khoảng đệm: hai thư mục trên (vừa tạo) đều TRƯỚC mốc ⇒ bị xoá; hai thư mục tạo sau mốc phải sống sót.
        var moc = DateTime.UtcNow.AddMinutes(1);
        var moi = Path.Combine(tam, "od-ho-so-xem-ext", "ext-moi");
        var moiPm = Path.Combine(tam, "od-ho-so-xem-sync", "sync-moi");
        Directory.CreateDirectory(moi);
        Directory.CreateDirectory(moiPm);
        Directory.SetCreationTimeUtc(moi, moc.AddSeconds(5));
        Directory.SetCreationTimeUtc(moiPm, moc.AddSeconds(5));

        OrdersBridgeLauncher.DonBanChepCuaLan(LanCauNoi.Xem, tam, moc);

        Assert.False(Directory.Exists(cu));
        Assert.False(Directory.Exists(cuPm));
        Assert.True(Directory.Exists(moi));
        Assert.True(Directory.Exists(moiPm));
    }

    [Fact]
    public void ChuanBiExtension_LanXem_NapProductMan_ChepVaoGocSyncXem()
    {
        var src = DungNguon();
        var pm = Path.Combine(_goc, "pm");
        Directory.CreateDirectory(pm);
        File.WriteAllText(Path.Combine(pm, "manifest.json"), "{\"host_permissions\":[]}");
        var tam = Path.Combine(_goc, "tam");

        var ds = OrdersBridgeLauncher.ChuanBiExtension(src, napProductMan: true, null, null, pm, tam, LanCauNoi.Xem);

        Assert.Equal(2, ds.Count);
        Assert.Equal(Path.Combine(tam, "od-ho-so-xem-sync"), Path.GetDirectoryName(ds[1]));
        Assert.All(ds, d => Assert.DoesNotContain("shopee-orders", d));
        var dongLenh = string.Join(" ", BraveLaunchArgs.BuildCleanPocArgs(@"C:\p", ds, "https://x/"));
        Assert.DoesNotContain("shopee-orders", dongLenh);
    }

    [Fact]
    public void ChuanBiExtension_NapProductMan_CoDeleteCheckChiOLanXem_LanChinhVanImLangHoanToan()
    {
        var src = DungNguon();
        var pm = Path.Combine(_goc, "pm");
        Directory.CreateDirectory(pm);
        File.WriteAllText(Path.Combine(pm, "manifest.json"), "{\"host_permissions\":[]}");
        var tam = Path.Combine(_goc, "tam");

        string DocCauHinh(LanCauNoi lan)
        {
            var ds = OrdersBridgeLauncher.ChuanBiExtension(src, napProductMan: true, null, null, pm, tam, lan);
            return File.ReadAllText(Path.Combine(ds[1], ProductManExtension.TenFileCauHinh));
        }

        var xem = DocCauHinh(LanCauNoi.Xem);
        Assert.Contains("\"quietAuto\":true", xem);
        Assert.Contains("\"deleteCheck\":true", xem);                                   // cửa sổ xem: được tự hỏi Hub yêu cầu xoá khi vào shop
        var chinh = DocCauHinh(LanCauNoi.Chinh);
        Assert.Contains("\"quietAuto\":true", chinh);
        Assert.DoesNotContain("deleteCheck", chinh);                                      // làn check đơn: im lặng hoàn toàn
    }

    [Theory]
    [InlineData("khong-co")]
    [InlineData("hai-cho")]
    public void VaCongMacDinh_KhongKhopDung1ChoThiNem(string kieu)
    {
        var sai = kieu == "khong-co" ? "const DEFAULT_PORT = 1;" : DongCong + "\n" + DongCong;
        var src = DungNguon(content: sai);
        var tam = Path.Combine(_goc, "tam");

        Assert.Throws<InvalidOperationException>(() =>
            OrdersBridgeLauncher.ChuanBiExtension(src, false, null, null, null, tam, LanCauNoi.Xem));
        // Ném thì không để lại bản chép cổng sai (không ai nạp được nó).
        var goc = Path.Combine(tam, "od-ho-so-xem-ext");
        Assert.True(!Directory.Exists(goc) || Directory.GetDirectories(goc).Length == 0);

        // Sai ở core.js cũng ném.
        var src2 = DungNguon("src2", core: "export const DEFAULT_PORT = 5;");
        Assert.Throws<InvalidOperationException>(() => OrdersBridgeLauncher.VaCongMacDinh(src2, 47822));
    }

    [Fact]
    public void VaCongMacDinh_ThieuFile_Nem()
    {
        var d = Path.Combine(_goc, "trong");
        Directory.CreateDirectory(d);
        Assert.Throws<InvalidOperationException>(() => OrdersBridgeLauncher.VaCongMacDinh(d, 47822));
    }

    [Fact]
    public void NguonThat_ContentJsVaCoreJs_MoiFileDung1ChuoiVa()
    {
        var src = BraveLaunchArgs.ResolveOrdersBridgeExtension();
        Assert.NotNull(src);
        foreach (var f in new[] { "content.js", "core.js" })
        {
            var s = File.ReadAllText(Path.Combine(src!, f));
            var dem = s.Split(OrdersBridgeLauncher.DongCongGoc).Length - 1;
            Assert.Equal(1, dem);
        }
    }

    [Fact]
    public void ChuanBiExtension_LanXem_VoiNguonThat_VaDuoc()
    {
        var src = BraveLaunchArgs.ResolveOrdersBridgeExtension();
        Assert.NotNull(src);
        var dest = Assert.Single(OrdersBridgeLauncher.ChuanBiExtension(src!, false, null, null, null, Path.Combine(_goc, "tam"), LanCauNoi.Xem));
        Assert.Contains("const DEFAULT_PORT = 47822;", File.ReadAllText(Path.Combine(dest, "content.js")));
        Assert.Contains("export const DEFAULT_PORT = 47822;", File.ReadAllText(Path.Combine(dest, "core.js")));
    }

    // ══════════════════════════════════════ ProductManExtension + Session ══════════════════════════════════════

    [Fact]
    public void ProductMan_ThuMucGocTuyChon_MacDinhLaGocCu()
    {
        var pm = Path.Combine(_goc, "pm");
        Directory.CreateDirectory(pm);
        File.WriteAllText(Path.Combine(pm, "manifest.json"), "{}");
        var tam = Path.Combine(_goc, "tam");

        var macDinh = ProductManExtension.ChepBanMoi(pm, null, null, tam);
        Assert.Equal(Path.Combine(tam, "shopee-seller-sync-bridge"), Path.GetDirectoryName(macDinh));
        var rieng = ProductManExtension.ChepBanMoi(pm, null, null, tam, "goc-rieng");
        Assert.Equal(Path.Combine(tam, "goc-rieng"), Path.GetDirectoryName(rieng));
        Assert.True(Directory.Exists(macDinh));                                          // gốc riêng không dọn gốc mặc định

        ProductManExtension.DonBanChepCuTrongTam(tam, "goc-rieng");
        Assert.False(Directory.Exists(rieng));
        Assert.True(Directory.Exists(macDinh));
    }

    [Fact]
    public void DungStartUrl_GhepHashCong()
    {
        Assert.Equal("https://banhang.shopee.vn/#_od_ws=47822", OrdersBridgeSession.DungStartUrl("https://banhang.shopee.vn/", 47822));
        Assert.Equal("https://banhang.shopee.vn/#_od_ws=47821", OrdersBridgeSession.DungStartUrl("https://banhang.shopee.vn/", 47821));
    }

    [Fact]
    public void KhopTienTrinhCanDon_VaBuildThoroughProcessFilter_BienDuongDanChat_BatCrashpad()
    {
        const string hoSo1 = @"C:\data\O'Brien\[abc]\xem-viec\1";
        const string dau1 = "od-xv-w1";

        Assert.True(BrowserProfileGuard.KhopTienTrinhCanDon("brave.exe", $"\"C:\\Brave\\brave.exe\" --user-data-dir=\"{hoSo1}\"", hoSo1, dau1));
        Assert.True(BrowserProfileGuard.KhopTienTrinhCanDon("crashpad_handler.exe", $"crashpad_handler.exe --database={hoSo1}\\Crashpad", hoSo1, dau1));
        Assert.True(BrowserProfileGuard.KhopTienTrinhCanDon("brave.exe", @"brave.exe --load-extension=C:\Temp\od-xv-w1-ext\abc", hoSo1, dau1));
        Assert.True(BrowserProfileGuard.KhopTienTrinhCanDon("brave.exe", @"brave.exe --load-extension=C:\Temp\od-xv-w1-sync\abc", hoSo1, dau1));

        // Biên đường dẫn & biên dấu làn: 1 KHÔNG được khớp 10; crashpad chỉ khớp userDataDir.
        Assert.False(BrowserProfileGuard.KhopTienTrinhCanDon("brave.exe", $"\"C:\\Brave\\brave.exe\" --user-data-dir=\"{hoSo1}0\"", hoSo1, dau1));
        Assert.False(BrowserProfileGuard.KhopTienTrinhCanDon("brave.exe", @"brave.exe --load-extension=C:\Temp\od-xv-w10-ext\abc", hoSo1, dau1));
        Assert.False(BrowserProfileGuard.KhopTienTrinhCanDon("crashpad_handler.exe", @"crashpad_handler.exe --database=C:\Temp\od-xv-w1-ext\Crashpad", hoSo1, dau1));
        Assert.False(BrowserProfileGuard.KhopTienTrinhCanDon("explorer.exe", $"explorer.exe {hoSo1}", hoSo1, dau1));

        var fKhongDau = BrowserProfileGuard.BuildThoroughProcessFilter(hoSo1, null);
        Assert.DoesNotContain("\"", fKhongDau);
        Assert.DoesNotContain("shopee-orders", fKhongDau, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("crashpad_handler.exe", fKhongDau);
        Assert.Contains(@"O''Brien", fKhongDau);
        Assert.Contains(@"\[abc]", fKhongDau);

        var fCoDau = BrowserProfileGuard.BuildThoroughProcessFilter(hoSo1, dau1);
        Assert.DoesNotContain("\"", fCoDau);
        Assert.DoesNotContain("shopee-orders", fCoDau, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("crashpad_handler.exe", fCoDau);
        Assert.Contains("od-xv-w1", fCoDau);
        Assert.Contains(@"\x27", fCoDau);

        // Cân bằng dấu nháy đơn (sau khi loại '' escaped) — không được đứt chuỗi PowerShell.
        Assert.Equal(0, fKhongDau.Replace("''", "").Count(c => c == '\'') % 2);
        Assert.Equal(0, fCoDau.Replace("''", "").Count(c => c == '\'') % 2);

        // Input rỗng / chỉ dấu ngoặc kép / dấu gạch chéo / chèn nháy kép ở giữa → "$false" và Khop = false.
        foreach (var bad in new[] { "", "\"\"", "\\", "///", "C:\\a\"b\\1", "C:\\a\nb\\1" })
        {
            Assert.Equal("$false", BrowserProfileGuard.BuildThoroughProcessFilter(bad, null));
            Assert.False(BrowserProfileGuard.KhopTienTrinhCanDon("brave.exe", "brave.exe --user-data-dir=C:\\x", bad, null));
        }

        // Dấu làn chứa ký tự cấm bị loại bỏ (vẫn chỉ lọc theo hồ sơ).
        var fDauCam = BrowserProfileGuard.BuildThoroughProcessFilter(hoSo1, "bad\"marker");
        Assert.DoesNotContain("bad", fDauCam);
        Assert.DoesNotContain("\"", fDauCam);
    }
}
