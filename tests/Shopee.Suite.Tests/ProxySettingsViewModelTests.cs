using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.Proxy;
using Shopee.Suite.Modules.Settings;

namespace Shopee.Suite.Tests;

public sealed class ProxySettingsViewModelTests : IDisposable
{
    private sealed class RateLimitKiotHandler : HttpMessageHandler
    {
        public int NewCalls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/new", StringComparison.OrdinalIgnoreCase))
                NewCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { success = false, error = "RATE_LIMIT", message = "Quá giới hạn gọi API" }),
                    Encoding.UTF8, "application/json"),
            });
        }
    }
    private readonly string _dir;

    public ProxySettingsViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "proxy-vm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Save_Validate_KhongLoMatKhau_VaNapLai()
    {
        var file = Path.Combine(_dir, "proxy-config.json");
        var store = new SharedProxyConfigStore(file);
        using var vm = new ProxySettingsViewModel(store);

        Assert.Contains("Đang để trống", vm.SummaryText);

        // Nhap sai thu tu -> chan luu va KHONG lo mat khau
        vm.ProxyText = "user:MyTopSecretPwd:1.2.3.4:8080";
        Assert.NotEmpty(vm.ValidationError);
        Assert.DoesNotContain("MyTopSecretPwd", vm.ValidationError);
        vm.SaveCommand.Execute(null);
        Assert.True(vm.IsSavedError);
        Assert.Empty(store.Entries);

        // Nhap hop le (Kiot + HTTP tinh + SOCKS5 auth)
        vm.SelectedRegion = "bac";
        vm.SelectedProxyType = "http";
        vm.ProxyText = "kiot_key_1234\r\n1.2.3.4:8080:u:p\r\nsocks5://su:sp@2.3.4.5:1080";
        Assert.Empty(vm.ValidationError);
        Assert.Contains("SOCKS5 có user/pass", vm.WarningText);
        Assert.Contains("3 dòng (1 KiotProxy key, 2 proxy tĩnh)", vm.SummaryText);

        vm.SaveCommand.Execute(null);
        Assert.False(vm.IsSavedError);
        Assert.Equal(3, store.Count);
        Assert.Equal("bac", store.Current.Region);

        // Tao VM moi nap lai tu file
        using var vm2 = new ProxySettingsViewModel(new SharedProxyConfigStore(file));
        Assert.Equal("bac", vm2.SelectedRegion);
        Assert.Contains("kiot_key_1234", vm2.ProxyText);
    }

    [Fact]
    public void ChonTabProxy_BatCoDuocQuaCallback()
    {
        var file = Path.Combine(_dir, "proxy-config.json");
        using var proxyVm = new ProxySettingsViewModel(new SharedProxyConfigStore(file));

        Action openProxySettings = () => proxyVm.ChonTabProxy = true;
        Assert.False(proxyVm.ChonTabProxy);

        openProxySettings();
        Assert.True(proxyVm.ChonTabProxy);

        // Xac nhan UnifiedSettingsView.xaml bind TwoWay vao Proxy.ChonTabProxy va ShellViewModel noi OpenProxySettings.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShopeeTools.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Shopee.App", "Modules", "Settings", "UnifiedSettingsView.xaml"));
        var shell = File.ReadAllText(Path.Combine(dir.FullName, "app", "Shopee.App", "ViewModels", "ShellViewModel.cs"));
        Assert.Contains("IsSelected=\"{Binding Proxy.ChonTabProxy, Mode=TwoWay}\"", xaml);
        Assert.Contains("unifiedSettings.Proxy.ChonTabProxy = true;", shell);
        Assert.Contains("OpenProxySettings =", shell);
        var savedIdx = xaml.IndexOf("Text=\"{Binding Proxy.SavedMessage}\"", StringComparison.Ordinal);
        Assert.True(savedIdx >= 0);
        var savedEnd = xaml.IndexOf("</TextBlock>", savedIdx, StringComparison.Ordinal);
        var savedTagOpenEnd = xaml.IndexOf('>', savedIdx);
        var savedOpenTag = xaml[savedIdx..savedTagOpenEnd];
        Assert.DoesNotContain("Foreground=", savedOpenTag);
        Assert.Contains("IsSavedError", xaml[savedIdx..savedEnd]);
    }

    [Fact]
    public void WarningHttpAuth_VaDongBoStoreKhiChuaDirty_GiuBanNhapKhiDirty()
    {
        var file = Path.Combine(_dir, "proxy-config.json");
        var store = new SharedProxyConfigStore(file);
        using var vm = new ProxySettingsViewModel(store, dispatch: a => a());

        vm.ProxyText = "1.2.3.4:8080:u:p";
        Assert.True(vm.IsDirty);
        Assert.Contains("Scrape Data truyền trực tiếp", vm.WarningText);

        // Khi đang dirty, cập nhật store từ ngoài không ghi đè bản nháp của user.
        store.Save(new SharedProxyConfig { Entries = ["kiot_external"], Region = "trung" });
        Assert.Equal("1.2.3.4:8080:u:p", vm.ProxyText);

        // Sau khi Reload (không dirty), cập nhật store từ ngoài phải tự đồng bộ vào VM.
        vm.ReloadCommand.Execute(null);
        Assert.False(vm.IsDirty);
        Assert.Equal("kiot_external", vm.ProxyText);

        store.Save(new SharedProxyConfig { Entries = ["kiot_updated"], Region = "nam" });
        Assert.Equal("kiot_updated", vm.ProxyText);
        Assert.Equal("nam", vm.SelectedRegion);
    }

    [Fact]
    public async Task TestProxies_RateLimit_KhongGoiNew()
    {
        var file = Path.Combine(_dir, "proxy-config.json");
        var store = new SharedProxyConfigStore(file);
        var handler = new RateLimitKiotHandler();
        using var http = new HttpClient(handler);
        using var vm = new ProxySettingsViewModel(store, new SellerKiotApi(http), dispatch: a => a())
        {
            ProxyText = "KIOT_RATE_1234",
        };

        await vm.TestProxiesCommand.ExecuteAsync(null);

        Assert.Equal(0, handler.NewCalls);
        Assert.Contains("RATE_LIMIT", vm.TestResultText);
    }
}
