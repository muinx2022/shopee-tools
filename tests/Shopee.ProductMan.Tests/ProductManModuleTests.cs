using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>GĐ3: vòng đời module (mutex chung với exe cũ, Hub chung, máy chủ video không sập khi cổng bị chiếm), luật hỏi lúc thoát, link SP mở ở cửa sổ Xem.</summary>
public sealed class ProductManModuleTests
{
    private static string UniqueMutex() => "ShopeeUpload-test-" + Guid.NewGuid().ToString("N");

    private static ProductManModuleOptions Opts(string mutex, bool video = false, string? videoSettings = null, Func<string?>? token = null) => new()
    {
        MutexName = () => mutex,
        Hub = () => null,
        StartVideoServer = video,
        StartBackgroundSync = false,
        VideoServerSettingsPath = videoSettings,
        ApiToken = token,
        OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
        CurrentHubConfig = () => new HubClientConfig { Enabled = false },
    };

    // ─────────────── mutex ───────────────

    [Fact]
    public void Init_MutexBiGiu_TabBaoAppCu_KhongDungViewModel_ThuLaiKhiNhaMutex()
    {
        var name = UniqueMutex();
        var held = UploadSingleInstance.TryAcquire(name);   // "app cũ" đang giữ
        Assert.NotNull(held);
        var module = new ProductManModule(Opts(name));
        try
        {
            module.Init();

            Assert.Null(module.Tab.Main);                    // không chạm file dữ liệu khi người khác đang giữ
            Assert.True(module.Tab.IsBlocked);
            Assert.Contains("Product Man đang mở ở app cũ", module.Tab.BlockedMessage);
            Assert.Contains("Thử lại", module.Tab.BlockedMessage);
            Assert.False(module.IsRunning);

            held!.Dispose();                                 // app cũ tắt
            module.Tab.RetryCommand.Execute(null);

            Assert.False(module.Tab.IsBlocked);
            Assert.NotNull(module.Tab.Main);
            Assert.True(module.IsRunning);
        }
        finally { module.Shutdown(TimeSpan.FromSeconds(2)); held?.Dispose(); }
    }

    [Fact]
    public void Init_ChayDuoc_GiuMutex_ShutdownNhaMutex_VaKhongChamCoordinationRuntime()
    {
        var name = UniqueMutex();
        var storeBefore = CoordinationRuntime.ClientStore;
        var module = new ProductManModule(Opts(name));
        module.Init();

        Assert.NotNull(module.Tab.Main);
        Assert.Null(module.Tab.BlockedMessage);
        Assert.Null(UploadSingleInstance.TryAcquire(name));   // đang giữ → bản khác (exe cũ) không vào được
        Assert.False(CoordinationRuntime.ClientOnly);          // Hub CHUNG: module không đặt ClientOnly / ClientStore riêng
        Assert.Same(storeBefore, CoordinationRuntime.ClientStore);

        module.Shutdown(TimeSpan.FromSeconds(2));
        module.Shutdown(TimeSpan.FromSeconds(2));              // idempotent
        using var again = UploadSingleInstance.TryAcquire(name);
        Assert.NotNull(again);                                  // đã nhả
    }

    [Fact]
    public void Init_GoiHaiLan_KhongDungHaiViewModel()
    {
        var module = new ProductManModule(Opts(UniqueMutex()));
        try
        {
            module.Init();
            var first = module.Tab.Main;
            module.Init();
            Assert.Same(first, module.Tab.Main);
        }
        finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
    }

    // ─────────────── Hub cũ khác Hub của app ───────────────

    [Fact]
    public void HubMismatchNotice_KhacUrl_BaoMotDong_GiongHoacThieuThiNull()
    {
        var old = new HubClientConfig { Enabled = true, BaseUrl = "https://cu.example.com/", ApiToken = "a" };
        var cur = new HubClientConfig { Enabled = true, BaseUrl = "https://moi.example.com", ApiToken = "b" };

        var notice = ProductManModule.HubMismatchNotice(old, cur);
        Assert.NotNull(notice);
        Assert.Contains("cu.example.com", notice);
        Assert.Contains("moi.example.com", notice);
        Assert.DoesNotContain("\n", notice);
        Assert.DoesNotContain("token", notice, StringComparison.OrdinalIgnoreCase);

        Assert.Null(ProductManModule.HubMismatchNotice(old, new HubClientConfig { Enabled = true, BaseUrl = "HTTPS://CU.example.com", ApiToken = "z" }));
        Assert.Null(ProductManModule.HubMismatchNotice(null, cur));
        Assert.Null(ProductManModule.HubMismatchNotice(new HubClientConfig { Enabled = false, BaseUrl = "https://cu.example.com" }, cur));
        
        // Hub của app CHƯA cấu hình nhưng Hub cũ có sẵn → bảo người dùng chép URL/token vào Cài đặt của app (không tự đọc, không ghi đè).
        var chuaCauHinh = ProductManModule.HubMismatchNotice(old, new HubClientConfig { Enabled = false });
        Assert.NotNull(chuaCauHinh);
        Assert.Contains("chưa cấu hình", chuaCauHinh);
        Assert.Contains("cu.example.com", chuaCauHinh);
        Assert.Contains("Cài đặt", chuaCauHinh);
        Assert.DoesNotContain("token=", chuaCauHinh, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ProductManModule.HubMismatchNotice(new HubClientConfig { Enabled = false }, new HubClientConfig { Enabled = false }));
    }

    [Fact]
    public void Init_HubCuKhacHubApp_HienThongBaoTrenTab_KhongGhiDeFileNao()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-hub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var oldFile = Path.Combine(dir, "hub-client.json");
            File.WriteAllText(oldFile, "{\"Enabled\":true,\"BaseUrl\":\"https://cu.example.com\",\"ApiToken\":\"x\"}");
            var before = File.ReadAllBytes(oldFile);
            var o = new ProductManModuleOptions
            {
                MutexName = UniqueMutex, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
                OldHubConfigPath = oldFile,
                CurrentHubConfig = () => new HubClientConfig { Enabled = true, BaseUrl = "https://moi.example.com", ApiToken = "y" },
            };
            var module = new ProductManModule(o);
            try
            {
                module.Init();
                Assert.True(module.Tab.HasNotice);
                Assert.Contains("cu.example.com", module.Tab.HubNotice);
                Assert.Equal(before, File.ReadAllBytes(oldFile));
            }
            finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ─────────────── máy chủ video ───────────────

    [Fact]
    public void VideoServer_CongBiChiem_ThongBaoTrenTab_KhongSap_ModuleVanChay()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-video-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var settings = Path.Combine(dir, "video-server.json");
            File.WriteAllText(settings, $"{{\"port\":{port}}}");
            var module = new ProductManModule(Opts(UniqueMutex(), video: true, videoSettings: settings, token: () => "tok"));
            try
            {
                module.Init();   // không ném

                Assert.NotNull(module.Tab.Main);              // phần còn lại của Product Man vẫn chạy
                Assert.False(module.VideoServerRunning);
                Assert.True(module.Tab.HasVideoNotice);
                Assert.False(string.IsNullOrWhiteSpace(module.Tab.VideoNotice));
                Assert.Equal(module.Tab.VideoNotice, module.Tab.Main!.VideoServerText);
            }
            finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
        }
        finally { listener.Stop(); Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void VideoServer_ChuaCoToken_KhongMo_BaoLyDo_RoiThuLaiKhiCoToken()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-video-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();   // cổng trống để máy chủ thật dùng
        try
        {
            var settings = Path.Combine(dir, "video-server.json");
            File.WriteAllText(settings, $"{{\"port\":{port}}}");
            string? token = null;
            var module = new ProductManModule(Opts(UniqueMutex(), video: true, videoSettings: settings, token: () => token));
            try
            {
                module.Init();
                Assert.False(module.VideoServerRunning);
                Assert.True(module.Tab.HasVideoNotice);

                token = "tok";                                         // người dùng cấu hình Hub rồi bấm "Thử lại máy chủ video"
                module.Tab.RetryVideoCommand.Execute(null);
                Assert.True(module.VideoServerRunning);
                Assert.False(module.Tab.HasVideoNotice);
            }
            finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
            Assert.False(module.VideoServerRunning);                   // Shutdown dừng máy chủ
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void OnHubChanged_HubVuaCoToken_DungLaiMayChuVideo_DangChayThiKhongDung()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-video-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        try
        {
            var settings = Path.Combine(dir, "video-server.json");
            File.WriteAllText(settings, $"{{\"port\":{port}}}");
            string? token = null;
            var module = new ProductManModule(Opts(UniqueMutex(), video: true, videoSettings: settings, token: () => token));
            try
            {
                module.Init();
                Assert.False(module.VideoServerRunning);
                Assert.Contains("máy chủ video chưa chạy", module.Tab.FooterText);   // đoạn trên thanh trạng thái của Suite
                Assert.True(module.Tab.HasFooter);

                module.OnHubChanged();                                  // Hub chưa có token → vẫn chưa chạy
                Assert.False(module.VideoServerRunning);

                token = "tok";                                          // Cài đặt → Kết nối Hub xong (Reconnect)
                module.OnHubChanged();
                Assert.True(module.VideoServerRunning);
                Assert.False(module.Tab.HasFooter);

                module.OnHubChanged();                                  // đang chạy: không dựng lại
                Assert.True(module.VideoServerRunning);
            }
            finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task OnHubChanged_VaRestartVideoServer_GiuNguyenCauHinhNguonSkuTrenTabMain_PhucVuDungPlanHttp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-video-src-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var uiFile = UploadUiState.DefaultPath();
        var mediaFile = ProductManPaths.LocalMediaFile;
        var uiBackup = File.Exists(uiFile) ? File.ReadAllBytes(uiFile) : null;
        var mediaBackup = File.Exists(mediaFile) ? File.ReadAllBytes(mediaFile) : null;
        try
        {
            var videosDir = Path.Combine(dir, "videos");
            Directory.CreateDirectory(videosDir);
            Directory.CreateDirectory(Path.GetDirectoryName(mediaFile)!);
            new LocalMediaSettingsStore(mediaFile).Save(new LocalMediaSettings(Path.Combine(dir, "images"), videosDir));

            // Ghi 2 meta cục bộ (withinShopeeLimits=false để CheckDisk trả ngay kết luận mà không cần nối Hub thật)
            static void WriteMarkerMeta(string vDir, long itemId, string markerReason)
            {
                var meta = new VideoMeta(
                    VideoMeta.CurrentVersion, itemId, "2026-12-20T00:00:00Z", "https://example.com/v.mp4",
                    "vn-vid-" + itemId, 15, 1000, new string('a', 32), "video/mp4", false, markerReason);
                File.WriteAllText(Path.Combine(vDir, $"{itemId}.json"), JsonSerializer.Serialize(meta, LocalMediaIo.JsonOptions));
            }
            WriteMarkerMeta(videosDir, 5001, "da-khop-5001");
            WriteMarkerMeta(videosDir, 5002, "da-khop-5002");

            static string MakeSheet(string folder, string fileName, string sku, long itemId)
            {
                var p = Path.Combine(folder, fileName);
                using var wb = new XLWorkbook();
                var ws = wb.Worksheets.Add("Tổng");
                ws.Cell(1, 1).Value = "Link";
                ws.Cell(1, 2).Value = "SKU";
                ws.Cell(2, 1).Value = $"https://shopee.vn/sp-i.1.{itemId}";
                ws.Cell(2, 2).Value = sku;
                wb.SaveAs(p);
                return p;
            }
            var wb1 = MakeSheet(dir, "nguon1.xlsx", "N0038", 5001);
            var wb2 = MakeSheet(dir, "nguon2.xlsx", "N0099", 5002);

            if (File.Exists(uiFile)) File.Delete(uiFile);
            var settings = Path.Combine(dir, "video-server.json");
            File.WriteAllText(settings, $"{{\"port\":{port}}}");

            string? token = null;
            var module = new ProductManModule(Opts(UniqueMutex(), video: true, videoSettings: settings, token: () => token));
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            try
            {
                // 1. Mở module khi chưa có token Hub → máy chủ video chưa chạy
                module.Init();
                Assert.False(module.VideoServerRunning);

                // 2. Người dùng cấu hình nguồn SKU trên Tab.Main trước khi kết nối Hub
                module.Tab.Main!.GanVideoNguonPath = wb1;
                module.Tab.Main.GanVideoNguonSheet = "Tổng";

                // 3. Cấp token Hub rồi gọi OnHubChanged() → máy chủ video mở và PHẢI đọc đúng nguồn wb1 trên Tab.Main
                token = "tok-video-test";
                module.OnHubChanged();
                Assert.True(module.VideoServerRunning);

                async Task<JsonArray> PostPlanAsync(params string[] skus)
                {
                    var payload = new JsonObject
                    {
                        ["shopId"] = 777,
                        ["items"] = new JsonArray([.. skus.Select((s, i) => (JsonNode?)new JsonObject
                        {
                            ["productId"] = 1000 + i,
                            ["sku"] = s,
                            ["kind"] = "live",
                        })]),
                    }.ToJsonString();
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/api/video/plan")
                    {
                        Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                    };
                    req.Headers.TryAddWithoutValidation("X-Api-Token", token);
                    using var res = await http.SendAsync(req);
                    Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                    return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["items"]!.AsArray();
                }

                var items1 = await PostPlanAsync("N0038-MELXB", "KHONG-CO");
                Assert.Equal(5001L, (long)items1[0]!["itemIdGoc"]!);
                Assert.Equal("da-khop-5001", (string)items1[0]!["reason"]!);
                Assert.Null(items1[1]!["itemIdGoc"]);
                Assert.Equal(VideoReasons.NotInConfiguredSource, (string)items1[1]!["reason"]!);

                // 4. Bấm RestartVideoServer() rồi đổi nguồn trên Tab.Main sang wb2 → cầu nối _videoSource vẫn nguyên vẹn!
                module.RestartVideoServer();
                Assert.True(module.VideoServerRunning);
                module.Tab.Main.GanVideoNguonPath = wb2;

                var items2 = await PostPlanAsync("N0099-ABCDE", "N0038-MELXB");
                Assert.Equal(5002L, (long)items2[0]!["itemIdGoc"]!);
                Assert.Equal("da-khop-5002", (string)items2[0]!["reason"]!);
                Assert.Equal(VideoReasons.NotInConfiguredSource, (string)items2[1]!["reason"]!);
            }
            finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
        }
        finally
        {
            try { if (uiBackup is not null) File.WriteAllBytes(uiFile, uiBackup); else if (File.Exists(uiFile)) File.Delete(uiFile); } catch { }
            try { if (mediaBackup is not null) File.WriteAllBytes(mediaFile, mediaBackup); else if (File.Exists(mediaFile)) File.Delete(mediaFile); } catch { }
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void FooterText_CapNhatBiHoan_HienLyDo()
    {
        var module = new ProductManModule(Opts(UniqueMutex()));
        Assert.False(module.Tab.HasFooter);
        module.Tab.UpdateNotice = "Product Man còn thay đổi chưa lưu";
        Assert.True(module.Tab.HasFooter);
        Assert.Contains("Cập nhật chờ: Product Man còn thay đổi chưa lưu", module.Tab.FooterText);
        module.Tab.UpdateNotice = null;
        Assert.False(module.Tab.HasFooter);
    }

    // ─────────────── thoát ───────────────

    [Theory]
    [InlineData(false, ExitAnswer.Cancel, true, true, 0, 0)]     // không có thay đổi → đóng, không hỏi
    [InlineData(true, ExitAnswer.Cancel, true, false, 1, 0)]     // Huỷ → chặn đóng
    [InlineData(true, ExitAnswer.Yes, true, true, 1, 0)]         // Có + lưu được → đóng
    [InlineData(true, ExitAnswer.Yes, false, false, 1, 1)]       // Có + lưu hỏng → báo + chặn đóng
    [InlineData(true, ExitAnswer.No, false, true, 1, 0)]         // Không → bỏ thay đổi, đóng, không lưu
    public void ExitGuard_LuatHoiKhiThoat(bool dirty, ExitAnswer answer, bool saveOk, bool expectClose, int asks, int warns)
    {
        int asked = 0, warned = 0, saved = 0;
        var close = ExitGuard.MayClose(dirty, () => { asked++; return answer; }, () => { saved++; return saveOk; }, () => warned++);

        Assert.Equal(expectClose, close);
        Assert.Equal(asks, asked);
        Assert.Equal(warns, warned);
        Assert.Equal(answer == ExitAnswer.Yes && dirty ? 1 : 0, saved);
    }

    [Fact]
    public void ConfirmClose_ChuaCoViewModel_ChoDong()
    {
        var module = new ProductManModule(Opts(UniqueMutex()));
        Assert.True(module.ConfirmClose());   // chưa Init: không có gì để hỏi
    }

    // ─────────────── dựng dở rồi hỏng ───────────────

    [Fact]
    public void Init_HongGiuaChung_DongExportNuaVoi_ThuLaiDungBanMoi()
    {
        var name = UniqueMutex();
        var exports = new List<MainViewModelExportTests.FakeExport>();
        var hong = true;
        var o = new ProductManModuleOptions
        {
            MutexName = () => name, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
            ExportFactory = _ => { var f = new MainViewModelExportTests.FakeExport(); exports.Add(f); return f; },
            OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
            CurrentHubConfig = () => hong ? throw new InvalidOperationException("hong giua chung") : new HubClientConfig { Enabled = false },
        };
        var module = new ProductManModule(o);
        try
        {
            module.Init();

            Assert.Null(module.Tab.Main);
            Assert.True(module.Tab.IsBlocked);
            Assert.Contains("hong giua chung", module.Tab.BlockedMessage);
            Assert.Equal(1, Assert.Single(exports).Disposed);        // export (UploadStore) nửa vời đã được đóng
            using (var free = UploadSingleInstance.TryAcquire(name)) Assert.NotNull(free);   // mutex đã nhả

            hong = false;
            module.Tab.RetryCommand.Execute(null);

            Assert.NotNull(module.Tab.Main);
            Assert.Equal(2, exports.Count);                          // lần thử lại dựng bản MỚI
            Assert.Equal(0, exports[1].Disposed);
        }
        finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
        Assert.Equal(1, exports[1].Disposed);
    }

    // ─────────────── dòng báo Hub theo cấu hình hiện hành ───────────────

    [Fact]
    public void OnHubChanged_TinhLaiDongBaoHub_HetLechThiGoDong()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-hub2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var oldFile = Path.Combine(dir, "hub-client.json");
            File.WriteAllText(oldFile, "{\"Enabled\":true,\"BaseUrl\":\"https://cu.example.com\",\"ApiToken\":\"x\"}");
            var current = new HubClientConfig { Enabled = true, BaseUrl = "https://moi.example.com", ApiToken = "y" };
            var module = new ProductManModule(new ProductManModuleOptions
            {
                MutexName = UniqueMutex, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
                ExportFactory = _ => new MainViewModelExportTests.FakeExport(),
                OldHubConfigPath = oldFile, CurrentHubConfig = () => current,
            });
            try
            {
                module.Init();
                Assert.Contains("moi.example.com", module.Tab.HubNotice);

                current = new HubClientConfig { Enabled = true, BaseUrl = "https://cu.example.com/", ApiToken = "y" };   // người dùng sửa Hub của app cho khớp
                module.OnHubChanged();
                Assert.Null(module.Tab.HubNotice);
                Assert.False(module.Tab.HasNotice);

                current = new HubClientConfig { Enabled = true, BaseUrl = "https://khac.example.com", ApiToken = "y" };
                module.OnHubChanged();
                Assert.Contains("khac.example.com", module.Tab.HubNotice);
            }
            finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ─────────────── bộ che lỗi của app ───────────────

    [Fact]
    public void BoChe_ConHoatDongTrongLucShutdown_GoSauKhiDonXong()
    {
        var module = new ProductManModule(new ProductManModuleOptions
        {
            MutexName = UniqueMutex, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
            ExportFactory = _ => new MainViewModelExportTests.FakeExport(),
            OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
            CurrentHubConfig = () => new HubClientConfig { Enabled = false },
        });
        module.Init();
        module.Tab.Main!.Settings.KiotKey = "KIOT-KEY-RAT-BI-MAT-1234";
        Assert.DoesNotContain("KIOT-KEY-RAT-BI-MAT-1234", Shopee.Core.Infrastructure.ErrorRedaction.Apply("lỗi KIOT-KEY-RAT-BI-MAT-1234"));
        module.Shutdown(TimeSpan.FromSeconds(2));
        Assert.Contains("KIOT-KEY-RAT-BI-MAT-1234", Shopee.Core.Infrastructure.ErrorRedaction.Apply("lỗi KIOT-KEY-RAT-BI-MAT-1234"));   // gỡ SAU khi dọn xong
    }

    // ─────────────── cập nhật tự động ───────────────

    [Fact]
    public void UpdateBlockReason_ChuaLuuHoacDangXuat_CoLyDo_SachThiNull()
    {
        var module = new ProductManModule(new ProductManModuleOptions
        {
            MutexName = UniqueMutex, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
            ExportFactory = _ => new MainViewModelExportTests.FakeExport(),
            OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
            CurrentHubConfig = () => new HubClientConfig { Enabled = false },
        });
        try
        {
            Assert.Null(module.UpdateBlockReason);                  // chưa Init: không có gì để mất
            module.Init();
            Assert.Null(module.UpdateBlockReason);

            module.Tab.Main!.IsDirty = true;                       // dirty do app tự gắn shop theo tên (không phải người dùng sửa) → KHÔNG chặn cập nhật
            Assert.Null(module.UpdateBlockReason);

            // người dùng sửa thật → chặn. Giá trị duy nhất mỗi lượt: TrySave() bên dưới ghi vào test-data, giá trị cố định
            // thì lượt chạy sau gán TRÙNG giá trị đã lưu ⇒ không có thay đổi ⇒ test đỏ khi chạy lại.
            module.Tab.Main.Settings.KiotKey = "người dùng gõ " + Guid.NewGuid().ToString("N");
            Assert.Contains("chưa lưu", module.UpdateBlockReason);

            module.Tab.Main.IsDirty = false;
            Assert.Contains("chưa lưu", module.UpdateBlockReason);   // IsDirty không phải thước đo: cờ "người dùng sửa" mới là
            Assert.True(module.Tab.Main.TrySave());
            Assert.Null(module.UpdateBlockReason);
        }
        finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
    }

    [Fact]
    public void UpdateBlockReason_UploadNhieuShopHoacHostDangChay_RaCauHoan()
    {
        var xem = new FakeXem(opens: true);
        var module = new ProductManModule(new ProductManModuleOptions
        {
            MutexName = UniqueMutex, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
            ExportFactory = _ => new MainViewModelExportTests.FakeExport(),
            MoCuaSoXem = xem,
            OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
            CurrentHubConfig = () => new HubClientConfig { Enabled = false },
        });
        try
        {
            module.Init();
            Assert.Null(module.UpdateBlockReason);

            xem.Dang = true;
            Assert.Equal(MainViewModel.CauHoanCapNhatTuDong, module.UpdateBlockReason);

            xem.Dang = false;
            Assert.Null(module.UpdateBlockReason);

            var field = typeof(MainViewModel).GetField("_uploadNhieuShopDangChay", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(field);
            field!.SetValue(module.Tab.Main, true);
            Assert.True(module.Tab.Main!.UploadNhieuShopDangChay);
            Assert.Equal(MainViewModel.CauHoanCapNhatTuDong, module.UpdateBlockReason);

            field.SetValue(module.Tab.Main, false);
            Assert.Null(module.UpdateBlockReason);
        }
        finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
    }

    [Fact]
    public void ConfirmClose_VaConfirmUpdate_DangChayGanVideoHoacUploadNhieuShop_HoiXacNhanMotLan()
    {
        var xem = new FakeXem(opens: true);
        var cauDaHoi = new List<string>();
        var traLoi = false;
        var module = new ProductManModule(new ProductManModuleOptions
        {
            MutexName = UniqueMutex, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
            ExportFactory = _ => new MainViewModelExportTests.FakeExport(),
            MoCuaSoXem = xem,
            AskStopAuto = (_, cau) => { cauDaHoi.Add(cau); return traLoi; },
            OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
            CurrentHubConfig = () => new HubClientConfig { Enabled = false },
        });
        try
        {
            module.Init();
            Assert.True(module.ConfirmClose());
            Assert.True(module.ConfirmUpdate());
            Assert.Empty(cauDaHoi);

            var ganField = typeof(MainViewModel).GetField("_ganVideoDangChay", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            ganField.SetValue(module.Tab.Main, true);

            traLoi = false;
            Assert.False(module.ConfirmClose());
            Assert.Contains("thoát", Assert.Single(cauDaHoi));

            cauDaHoi.Clear();
            Assert.False(module.ConfirmUpdate());
            Assert.Contains("cập nhật", Assert.Single(cauDaHoi));

            cauDaHoi.Clear();
            traLoi = true;
            Assert.True(module.ConfirmUpdate());
            Assert.Single(cauDaHoi);   // chỉ hỏi MỘT lần, không hỏi đúp ở ConfirmClose bên trong

            ganField.SetValue(module.Tab.Main, false);
            Assert.True(module.ConfirmClose());
        }
        finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
    }

    // ─────────────── thoát khi đang xuất ───────────────

    private static void RunSta(Action body)
    {
        Exception? err = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { err = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (err is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(err).Throw();
    }

    [Fact]
    public void Shutdown_DangXuat_HuyDonDepNhanh_KhongKetDuHanTamGiay()
    {
        var path = ProductManPaths.SellerAccountsFile;   // dưới test-data (data-dir.txt) — không phải %AppData% thật
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var hadFile = File.Exists(path);
        var backup = hadFile ? File.ReadAllBytes(path) : null;
        try
        {
            Assert.True(new Shopee.Core.MassUpload.Seller.SellerAccountStore(path, Path.Combine(Path.GetDirectoryName(path)!, "profiles-test")).Save(
                new Shopee.Core.MassUpload.Seller.SellerAccountsData
                {
                    Accounts = [new Shopee.Core.MassUpload.Seller.SellerAccount
                    {
                        Id = "shop-1", Label = "Shop Một",
                        Source = new Shopee.Core.MassUpload.Seller.SellerSource { WorkbookPath = @"D:\nguon.xlsx", Sheet = "Áo", FromRow = 3, ToRow = 40 },
                        TemplatePaths = [@"D:\mau\100009.xlsx"],
                    }],
                }, browserChecks: false).Saved);

            RunSta(() =>
            {
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                // Như luồng UI thật của Suite: continuation của await trong ViewModel quay về dispatcher (không có dòng này thì không tái hiện được lỗi kẹt).
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
                var started = false;
                var export = new MainViewModelExportTests.FakeExport
                {
                    OnExport = async (_, _, ct) =>
                    {
                        started = true;
                        await Task.Delay(Timeout.Infinite, ct);
                        throw new InvalidOperationException("không tới");
                    },
                };
                var module = new ProductManModule(new ProductManModuleOptions
                {
                    MutexName = UniqueMutex, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
                    ExportFactory = _ => export,
                    OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
                    CurrentHubConfig = () => new HubClientConfig { Enabled = false },
                });
                module.Init();
                var vm = module.Tab.Main!;
                vm.ExportCommand.Execute(null);
                for (var i = 0; i < 100 && !started; i++) dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Assert.True(started, "lượt xuất giả phải đang chạy");
                Assert.True(vm.IsExporting);
                Assert.Equal("Product Man đang xuất Excel", module.UpdateBlockReason);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                module.Shutdown(TimeSpan.FromSeconds(8));
                sw.Stop();

                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Shutdown mất {sw.Elapsed.TotalSeconds:0.0}s — phải dọn nhanh, không chờ hết hạn 8s");
                Assert.Equal(1, export.Disposed);          // kho (UploadStore) đã được đóng
                Assert.False(vm.IsExporting);
            });
        }
        finally
        {
            try { if (backup is not null) File.WriteAllBytes(path, backup); else File.Delete(path); } catch { }
        }
    }

    // ─────────────── bộ che bí mật ───────────────

    [Fact]
    public void Init_DangKyBoChe_LoiHienRaDaChe_ShutdownGoBoChe()
    {
        var module = new ProductManModule(new ProductManModuleOptions
        {
            MutexName = UniqueMutex, Hub = () => null, StartVideoServer = false, StartBackgroundSync = false,
            ExportFactory = _ => new MainViewModelExportTests.FakeExport(),
            OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
            CurrentHubConfig = () => new HubClientConfig { Enabled = false },
        });
        try
        {
            module.Init();
            var vm = module.Tab.Main!;
            vm.AddCommand.Execute(null);
            vm.Selected!.ShopeePassword = "MatKhauBiMat#123";
            Assert.DoesNotContain("MatKhauBiMat#123", Shopee.Core.Infrastructure.ErrorRedaction.Apply("lỗi: MatKhauBiMat#123 sai"));
        }
        finally { module.Shutdown(TimeSpan.FromSeconds(2)); }
        Assert.Equal("lỗi: MatKhauBiMat#123 sai", Shopee.Core.Infrastructure.ErrorRedaction.Apply("lỗi: MatKhauBiMat#123 sai"));   // gỡ rồi thì không che nữa
    }

    // ─────────────── mở link SP ở cửa sổ Xem ───────────────

    private sealed class FakeXem(bool opens, bool throws = false) : IMoCuaSoXem
    {
        public List<string> Urls { get; } = [];
        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) => throw new NotSupportedException();
        public List<long> Shops { get; } = [];

        // Phần "Tự động" (IAutoProductMan) — test này không dùng.
        public IReadOnlyList<AutoAccount> ListAccounts() => [];
        public long? DefaultAccountId => null;
        public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null) => throw new NotSupportedException();
        public void CloseListShop() { }
        public bool CoCuaSoListShop => false;
        public event Action? CuaSoListShopDoi { add { } remove { } }
        public bool Dang { get; set; }
        public bool DangChayTuDong => Dang;

        public Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default)
        {
            Urls.Add(url);
            Shops.Add(sellerShopId);
            return throws ? throw new InvalidOperationException("boom") : Task.FromResult(opens);
        }
    }

    [Fact]
    public async Task OpenUrl_CuaSoXemMoDuoc_KhongMoTrinhDuyetMacDinh()
    {
        var xem = new FakeXem(opens: true);
        var def = new List<string>();
        var logs = new List<string>();
        var svc = new ShopeeShopsService(() => null, xem, logs.Add, def.Add);

        await svc.OpenInXemAsync("https://shopee.vn/product/1/2", 7);

        Assert.Equal(["https://shopee.vn/product/1/2"], xem.Urls);
        Assert.Equal([7L], xem.Shops);   // shop của SP đi cùng yêu cầu: bên check đơn kiểm cửa sổ Xem có đang ở shop này không
        Assert.Empty(def);
        Assert.Empty(logs);
    }

    [Theory]
    [InlineData(false, false)]   // không có cửa sổ Xem
    [InlineData(false, true)]    // ném
    public async Task OpenUrl_CuaSoXemKhongMo_DuPhongTrinhDuyetMacDinh_CoLog(bool opens, bool throws)
    {
        var xem = new FakeXem(opens, throws);
        var def = new List<string>();
        var logs = new List<string>();
        var svc = new ShopeeShopsService(() => null, xem, logs.Add, def.Add);

        await svc.OpenInXemAsync("https://shopee.vn/product/1/2", 7);

        Assert.Equal(["https://shopee.vn/product/1/2"], def);
        Assert.Contains(logs, l => l.Contains("trình duyệt mặc định"));
    }

    [Fact]
    public void OpenUrl_KhongCoCuaSoXemNaoDuocCai_MoTrinhDuyetMacDinhThang()
    {
        var def = new List<string>();
        new ShopeeShopsService(() => null, null, null, def.Add).OpenUrl("https://shopee.vn/x", 7);
        Assert.Equal(["https://shopee.vn/x"], def);
    }

    [Fact]
    public async Task DisabledMoShopClient_LuonNotRunning_VaKhongMoTrang()
    {
        var c = DisabledMoShopClient.Instance;
        Assert.Equal(MoShopCodes.NotRunning, (await c.QueryAsync(MoShopRequest.Query(1, null, null))).Code);
        Assert.Equal(MoShopCodes.NotRunning, (await c.OpenAsync(MoShopRequest.Open(1, null, null), null)).Code);
        Assert.False(await c.MoTrangAsync("https://shopee.vn/x", 7));
    }

    [Fact]
    public async Task DisabledMoShopClient_PhanTuDong_DanhSachRong_ViecBiTuChoi_DongListShopKhongNem()
    {
        IAutoProductMan c = DisabledMoShopClient.Instance;
        Assert.Empty(c.ListAccounts());
        Assert.Null(c.DefaultAccountId);
        foreach (var job in Enum.GetValues<AutoJob>())
        {
            var r = await c.RunAutoAsync(1, job, null);
            Assert.False(r.Started);
            Assert.Equal(AutoRunResult.NoCheckOrders, r.Message);
        }
        Assert.False((await c.OpenListShopAsync(1)).Started);
        c.CloseListShop();   // không ném
    }

    [Fact]
    public void HopDongTuDong_DoiTuongProductManKhongThamChieuOrders()
    {
        // Shopee.ProductMan KHÔNG được tham chiếu module check đơn (cầu nối chỉ qua IAutoProductMan / IMoCuaSoXem).
        var refs = typeof(IAutoProductMan).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "");
        Assert.DoesNotContain(refs, n => n.StartsWith("XuLyDonShopee", StringComparison.OrdinalIgnoreCase));
        Assert.True(typeof(IAutoProductMan).IsAssignableFrom(typeof(IMoCuaSoXem)));
    }
}
