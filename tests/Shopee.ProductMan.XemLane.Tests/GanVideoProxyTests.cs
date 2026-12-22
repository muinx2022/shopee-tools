using System.Net;
using System.Text;
using System.Text.Json;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.Proxy;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

public sealed class GanVideoProxyTests
{
    private sealed class FakeKiotHandler : HttpMessageHandler
    {
        public Func<string, HttpResponseMessage> Handler { get; set; } = _ =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { success = false, error = "KEY_EXPIRED", message = "Key đã hết hạn" }),
                    Encoding.UTF8, "application/json"),
            };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = Handler(request.RequestUri!.Query);
            resp.Headers.Date = DateTimeOffset.UtcNow;
            return Task.FromResult(resp);
        }
    }

    private static ShopListItem[] FourShops() =>
    [
        new("101", "Shop 1", "shop.1"),
        new("102", "Shop 2", "shop.2"),
        new("103", "Shop 3", "shop.3"),
        new("104", "Shop 4", "shop.4"),
    ];

    [Fact]
    public async Task CauHinhProxyRong_GanVideoChayIpMay_KhongGanRelay()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.ThuMucTrangThai = Path.Combine(rig.Svc.BaseDir, "st-empty");
        rig.Svc.CauHinhProxyGanVideo = new SharedProxyConfig { Entries = [] };

        var shops = FourShops().Take(2).ToArray();
        var proxyUrlsSeen = new List<string?>();
        var shopLeases = new List<(string Shop, ProxyLease? Lease)>();

        rig.Host.PhienCauNoiDuocDungChoTest = p => proxyUrlsSeen.Add(p.LayProxyServer?.Invoke());
        rig.Host.KhiGanProxyChoShopChoTest = (_, khoa, lease) => { lock (shopLeases) shopLeases.Add((khoa, lease)); };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false, ShopIdNumeric: 1, ShopName: shop.ShopName),
                "1", DangGiuTabShop: false));
        rig.Host.ThanGanVideoTrenTab = (_, _, _, _, _, _, _) =>
            Task.FromResult(new KetQuaGanVideoMotShop(true, "ok", null, false, [], [], []));
        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, _, _) => Task.FromResult((true, true));

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.Video, soTienTrinh: 1, soTabMoiShopVideo: 1);

        Assert.True(daChay, cau);
        Assert.All(proxyUrlsSeen, Assert.Null);
        Assert.Equal(2, shopLeases.Count);
        Assert.All(shopLeases, x => Assert.Null(x.Lease));
        Assert.Equal(0, rig.Host.SoRelayGanVideoDangMoChoTest);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    public async Task HaiProxy_BonShop_XoayVongLanLuot_VaDongRelayCuoiLuot(int m, int kTab)
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.ThuMucTrangThai = Path.Combine(rig.Svc.BaseDir, $"st-m{m}k{kTab}");
        rig.Svc.CauHinhProxyGanVideo = new SharedProxyConfig
        {
            Entries = ["1.1.1.1:8080", "2.2.2.2:9090"],
            ProxyType = "http",
        };

        var shops = FourShops();
        var assignedHosts = new List<string>();
        var proxyUrlsSeen = new List<string?>();

        rig.Host.PhienCauNoiDuocDungChoTest = p => proxyUrlsSeen.Add(p.LayProxyServer?.Invoke());
        rig.Host.KhiGanProxyChoShopChoTest = (_, _, lease) =>
        {
            Assert.NotNull(lease);
            lock (assignedHosts) assignedHosts.Add(lease!.Host);
        };
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemVaGiuShopDaTab = (_, shop, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(true, Array.Empty<SpCanGanVideo>(), null, null, false, ShopIdNumeric: 1, ShopName: shop.ShopName),
                "1", DangGiuTabShop: false));
        rig.Host.ThanGanVideoTrenTab = (_, _, _, _, _, _, _) =>
            Task.FromResult(new KetQuaGanVideoMotShop(true, "ok", null, false, [], [], []));
        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, _, _) => Task.FromResult((true, true));
        rig.Host.NghiGiuaShopTienTrinhChoTest = _ => Task.CompletedTask;

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.Video, soTienTrinh: m, soTabMoiShopVideo: kTab);

        Assert.True(daChay, cau);
        Assert.Equal(4, assignedHosts.Count);
        Assert.Equal(2, assignedHosts.Count(h => h == "1.1.1.1"));
        Assert.Equal(2, assignedHosts.Count(h => h == "2.2.2.2"));
        if (m == 1)
        {
            Assert.Equal(["1.1.1.1", "2.2.2.2", "1.1.1.1", "2.2.2.2"], assignedHosts);
            Assert.Contains(proxyUrlsSeen, u => u is not null && u.StartsWith("http://127.0.0.1:", StringComparison.Ordinal));
        }
        Assert.Equal(0, rig.Host.SoRelayGanVideoDangMoChoTest);
        Assert.True(rig.Host.SoRelayGanVideoDaDisposeChoTest >= 1);
    }

    [Fact]
    public async Task ToanBoProxyChet_TuChoiChaySom_KhongLoIpMay()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.CauHinhProxyGanVideo = new SharedProxyConfig
        {
            Entries = ["DEAD_KEY_1111"],
            Region = "random",
            ProxyType = "http",
        };

        using var http = new HttpClient(new FakeKiotHandler());
        rig.Host.KiotApiGanVideoChoTest = new SellerKiotApi(http);

        var chuanBiCalled = false;
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
        {
            chuanBiCalled = true;
            return Task.FromResult(new ChuanBiTienTrinhKetQua([], [], [], null, false, 0));
        };
        rig.Host.ThanMoListShop = (_, _, _) =>
        {
            chuanBiCalled = true;
            return Task.FromResult(new OrdersBridgeSliceResult([], null, null, false, null));
        };

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.Video, soTienTrinh: 1, soTabMoiShopVideo: 1);

        Assert.True(daChay);
        Assert.False(chuanBiCalled);
        Assert.Contains("không hoạt động", cau);
        Assert.DoesNotContain("DEAD_KEY_1111", cau);
        Assert.Equal(0, rig.Host.SoRelayGanVideoDangMoChoTest);
    }

    [Theory]
    [InlineData(ViecQuanLySp.DongBo)]
    [InlineData(ViecQuanLySp.XoaNhap)]
    [InlineData(ViecQuanLySp.UploadSp)]
    public async Task LuongKhac_VanKhongGanProxy_DuKhoProxyCoCauHinh(ViecQuanLySp viec)
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.CauHinhProxyGanVideo = new SharedProxyConfig
        {
            Entries = ["1.1.1.1:8080"],
            ProxyType = "http",
        };
        if (viec == ViecQuanLySp.UploadSp)
        {
            var expDir = Path.Combine(rig.Svc.BaseDir, "exp-upload");
            Directory.CreateDirectory(expDir);
            File.WriteAllText(Path.Combine(expDir, "mau.xlsx"), "x");
            rig.Svc.CauHinhUploadSp = new UploadCatalog(expDir, []);
        }

        var proxyUrlsSeen = new List<string?>();
        rig.Host.PhienCauNoiDuocDungChoTest = p => proxyUrlsSeen.Add(p.LayProxyServer?.Invoke());
        rig.Host.ThanQuanLySp = (phien, _, _, _, _, _, _, _) =>
        {
            proxyUrlsSeen.Add(phien.LayProxyServer?.Invoke());
            return Task.FromResult(new KetQuaQuanLySp([], 0, false, null, null));
        };

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, viec, soTienTrinh: 1);

        Assert.True(daChay, cau);
        Assert.NotEmpty(proxyUrlsSeen);
        Assert.All(proxyUrlsSeen, Assert.Null);
        Assert.Equal(0, rig.Host.SoRelayGanVideoDangMoChoTest);
    }

    [Fact]
    public async Task MoListShop_KhongGanProxy_DuKhoProxyCoCauHinh()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.CauHinhProxyGanVideo = new SharedProxyConfig
        {
            Entries = ["1.1.1.1:8080"],
            ProxyType = "http",
        };

        var proxyUrlsSeen = new List<string?>();
        rig.Host.PhienCauNoiDuocDungChoTest = p => proxyUrlsSeen.Add(p.LayProxyServer?.Invoke());
        var cs = rig.TaoCuaSo();
        rig.RotThan(cs);

        await rig.Host.MoListShopChoTaiKhoanAsync(id, null);

        Assert.NotEmpty(proxyUrlsSeen);
        Assert.All(proxyUrlsSeen, Assert.Null);
        Assert.False(rig.Host.CuaSoXemMoVoiProxyChoTest);
    }

    [Fact]
    public async Task Captcha_GiuRelaySongDeGiaiCaptcha_DongListShopMoiDongRelay()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.ThuMucTrangThai = Path.Combine(rig.Svc.BaseDir, "st-cap");
        rig.Svc.CauHinhProxyGanVideo = new SharedProxyConfig
        {
            Entries = ["1.1.1.1:8080", "2.2.2.2:9090"],
            ProxyType = "http",
        };

        var shops = FourShops().Take(2).ToArray();
        rig.Host.ThanChuanBiTienTrinh = (_, _, _) =>
            Task.FromResult(new ChuanBiTienTrinhKetQua(shops, shops, Array.Empty<SpCanGan>(), null, false, 0));
        rig.Host.ThanDemVaGiuShopDaTab = (_, _, _) =>
            Task.FromResult(new KetQuaMoVaDemSpGanVideo(
                new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "captcha verify", "captcha", true),
                null, DangGiuTabShop: true));
        rig.Host.ThanGanVideoTrenTab = (_, _, _, _, _, _, _) =>
            Task.FromResult(new KetQuaGanVideoMotShop(true, "ok", null, false, [], [], []));
        rig.Host.ThanDongBoVaDongShopDaTab = (_, _, _, _) => Task.FromResult((true, true));

        var (daChay, _) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.Video, soTienTrinh: 1, soTabMoiShopVideo: 2);

        Assert.True(daChay);
        Assert.True(rig.Host.SoRelayGanVideoDangMoChoTest > 0);

        rig.Host.DongListShop();
        Assert.Equal(0, rig.Host.SoRelayGanVideoDangMoChoTest);
    }

    [Fact]
    public async Task Nhanh1TienTrinh_XoayVongProxyQuaTruocMoiShopQuanLySpAsync()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.CauHinhProxyGanVideo = new SharedProxyConfig
        {
            Entries = ["1.1.1.1:8080", "2.2.2.2:9090"],
            ProxyType = "http",
        };

        var assignedHosts = new List<string>();
        rig.Host.KhiGanProxyChoShopChoTest = (_, _, lease) =>
        {
            Assert.NotNull(lease);
            assignedHosts.Add(lease!.Host);
        };
        rig.Host.ThanQuanLySp = async (phien, _, _, _, _, _, _, ct) =>
        {
            Assert.NotNull(phien.TruocMoiShopQuanLySpAsync);
            foreach (var s in FourShops())
            {
                var err = await phien.TruocMoiShopQuanLySpAsync!(s, ct);
                Assert.Null(err);
            }
            return new KetQuaQuanLySp([], 4, false, null, null);
        };

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.Video, soTienTrinh: 1);

        Assert.True(daChay, cau);
        Assert.Equal(["1.1.1.1", "2.2.2.2", "1.1.1.1", "2.2.2.2"], assignedHosts);
        Assert.Equal(0, rig.Host.SoRelayGanVideoDangMoChoTest);
    }

    [Fact]
    public async Task FileCauHinhProxyHong_FailClosed_KhongMoPhienQuaIpMay()
    {
        using var rig = new XemRig();
        var id = rig.ThemTaiKhoan("sub@mail.com");
        rig.Chon(id);
        rig.Svc.LayCauHinhProxyGanVideoLoi = new InvalidOperationException("Không đọc được proxy-config.json (file hỏng?).");

        var opened = false;
        rig.Host.PhienCauNoiDuocDungChoTest = _ => opened = true;

        var (daChay, cau) = await rig.Host.ChayTuDongAsync(id, ViecQuanLySp.Video, soTienTrinh: 1, soTabMoiShopVideo: 1);

        Assert.True(daChay);
        Assert.False(opened);
        Assert.Contains("Không đọc được cấu hình Proxy", cau);
        Assert.Equal(0, rig.Host.SoRelayGanVideoDangMoChoTest);
    }
}
