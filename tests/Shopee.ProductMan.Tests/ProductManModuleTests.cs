using System.Net;
using System.Net.Sockets;
using Shopee.Core.Coordination;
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
        Assert.Null(ProductManModule.HubMismatchNotice(old, new HubClientConfig { Enabled = false }));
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

    // ─────────────── mở link SP ở cửa sổ Xem ───────────────

    private sealed class FakeXem(bool opens, bool throws = false) : IMoCuaSoXem
    {
        public List<string> Urls { get; } = [];
        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> MoTrangAsync(string url, CancellationToken ct = default)
        {
            Urls.Add(url);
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

        await svc.OpenInXemAsync("https://shopee.vn/product/1/2");

        Assert.Equal(["https://shopee.vn/product/1/2"], xem.Urls);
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

        await svc.OpenInXemAsync("https://shopee.vn/product/1/2");

        Assert.Equal(["https://shopee.vn/product/1/2"], def);
        Assert.Contains(logs, l => l.Contains("trình duyệt mặc định"));
    }

    [Fact]
    public void OpenUrl_KhongCoCuaSoXemNaoDuocCai_MoTrinhDuyetMacDinhThang()
    {
        var def = new List<string>();
        new ShopeeShopsService(() => null, null, null, def.Add).OpenUrl("https://shopee.vn/x");
        Assert.Equal(["https://shopee.vn/x"], def);
    }

    [Fact]
    public async Task DisabledMoShopClient_LuonNotRunning_VaKhongMoTrang()
    {
        var c = DisabledMoShopClient.Instance;
        Assert.Equal(MoShopCodes.NotRunning, (await c.QueryAsync(MoShopRequest.Query(1, null, null))).Code);
        Assert.Equal(MoShopCodes.NotRunning, (await c.OpenAsync(MoShopRequest.Open(1, null, null), null)).Code);
        Assert.False(await c.MoTrangAsync("https://shopee.vn/x"));
    }
}
