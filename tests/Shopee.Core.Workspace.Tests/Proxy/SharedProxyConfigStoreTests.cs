using Shopee.Core.Accounts;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.Proxy;

namespace Shopee.Core.Workspace.Tests.Proxy;

public sealed class SharedProxyConfigStoreTests : IDisposable
{
    private readonly string _dir;

    public SharedProxyConfigStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "shared-proxy-cfg-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void ParseText_PhanLoaiKiotVaTinh_KhuTrungVaCanhBaoSocks5Auth()
    {
        const string input =
            "\u200B  KiotKeyAbc123  \r\n" +
            "\n" +
            "KiotKeyAbc123\n" +
            "kiotkeyabc123\n" + // Kiot key phan biet hoa thuong -> giu rieng
            "1.2.3.4:8080\n" +
            "http://1.2.3.4:8080\n" + // trung proxy tinh -> bo
            "5.6.7.8:9090:user1:pass:1\n" +
            "10.0.0.1\t3128\tusr\tpwd\n" +
            "socks5://suser:spass@9.8.7.6:1080\n";

        var result = SharedProxyEntryParser.ParseText(input, ProxyScheme.Http);

        Assert.True(result.Ok, string.Join(" | ", result.Errors));
        Assert.Equal(2, result.KiotCount);
        Assert.Equal(4, result.StaticCount);
        Assert.Single(result.Warnings);
        Assert.Contains("SOCKS5 có user/pass", result.Warnings[0]);

        var socks = result.Entries.Single(e => e.IsSocks5WithAuth);
        Assert.NotNull(socks.StaticLease);
        Assert.Equal(ProxyScheme.Socks5, socks.StaticLease!.Scheme);
        Assert.Equal("9.8.7.6", socks.StaticLease.Host);
        Assert.Equal(1080, socks.StaticLease.Port);
        Assert.Equal("suser", socks.StaticLease.User);
        Assert.Equal("spass", socks.StaticLease.Pass);
        Assert.DoesNotContain("spass", socks.DescribeMasked());
    }

    [Fact]
    public void ParseText_DongSaiKhongLoMatKhau_VaBaoKyTuDieuKhienKiot()
    {
        var result = SharedProxyEntryParser.ParseText(
            "myuser:SuperSecretPass99:1.2.3.4:8080\n" +
            "bad\u200Bkey\n" +
            "1.2.3.4:99999\n");

        Assert.False(result.Ok);
        Assert.Equal(3, result.Errors.Count);
        foreach (var err in result.Errors)
        {
            Assert.DoesNotContain("SuperSecretPass99", err);
            Assert.DoesNotContain("myuser", err);
        }
        Assert.Contains("Dòng 2: KiotProxy key chứa ký tự không hợp lệ.", result.Errors[1]);
    }

    [Fact]
    public void Store_MigrateMotLanTuLegacy_SauKhiXoaHetKhongBiMigrateDeLai()
    {
        var file = Path.Combine(_dir, "proxy-config.json");
        var legacy = new List<string> { "kiot_legacy_1", "1.2.3.4:8080", "kiot_legacy_1" };

        var store1 = new SharedProxyConfigStore(file, () => legacy);
        Assert.True(File.Exists(file));
        Assert.Equal(["kiot_legacy_1", "1.2.3.4:8080"], store1.Entries);

        // User xoa het va luu rong
        Assert.True(store1.Save(new SharedProxyConfig { Entries = [], Region = "bac", ProxyType = "socks5" }));
        Assert.Empty(store1.Entries);

        // Mo lai store moi voi legacy van con -> KHONG duoc migrate de lai
        var store2 = new SharedProxyConfigStore(file, () => legacy);
        Assert.Empty(store2.Entries);
        Assert.Equal("bac", store2.Current.Region);
        Assert.Equal("socks5", store2.Current.ProxyType);
    }

    [Fact]
    public void Store_FileHong_KhoaGhiKhongLamMatDuLieuCu()
    {
        var file = Path.Combine(_dir, "proxy-config.json");
        File.WriteAllText(file, "{not-valid-json");

        var store = new SharedProxyConfigStore(file);
        Assert.NotNull(store.LoadError);
        Assert.False(store.Save(new SharedProxyConfig { Entries = ["k1"] }));
        Assert.Equal("{not-valid-json", File.ReadAllText(file));
    }

    [Fact]
    public void ProxyForHarvestAccount_XoayVongTheoAccActive_TraRegionVaProxyType()
    {
        var file = Path.Combine(_dir, "proxy-config.json");
        var store = new SharedProxyConfigStore(file);
        store.Save(new SharedProxyConfig
        {
            Entries = ["kiot_a", "10.0.0.1:8080:u:p"],
            Region = "nam",
            ProxyType = "socks5",
        });

        var accounts = new List<ShopeeAccount>
        {
            new() { Id = "a1" },
            new() { Id = "a_off", Disabled = true },
            new() { Id = "a2" },
            new() { Id = "a3" },
        };

        var p1 = store.ProxyForHarvestAccount("a1", accounts);
        var pOff = store.ProxyForHarvestAccount("a_off", accounts);
        var p2 = store.ProxyForHarvestAccount("a2", accounts);
        var p3 = store.ProxyForHarvestAccount("a3", accounts);

        Assert.Equal(("kiot_a", "", "nam", "socks5"), p1);
        Assert.Null(pOff);
        Assert.Equal(("", "10.0.0.1:8080:u:p", "nam", "socks5"), p2);
        Assert.Equal(("kiot_a", "", "nam", "socks5"), p3);
    }
}
