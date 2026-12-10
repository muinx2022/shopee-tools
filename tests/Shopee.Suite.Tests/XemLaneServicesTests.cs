using System.IO;
using System.Runtime.CompilerServices;
using Shopee.Suite.Infrastructure;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Tests;

/// <summary>
/// Cầu nối <see cref="XemLaneServices"/> (cửa sổ list shop của Product Man ↔ <c>AppServices</c> của check đơn): các callback đọc danh sách shop / số SP / xác minh shop phải đi ĐÚNG đường cũ
/// (lưới Shops · báo danh Hub · số SP · cấu hình Hub) và <c>sp_shop_id</c> không bao giờ bị ghi đè bằng rỗng. Cộng các khoá NGUỒN cho dây nối trong shell.
/// </summary>
public sealed class XemLaneServicesTests : IDisposable
{
    private readonly List<string> _dbs = new();
    private readonly List<AppServices> _svcs = new();

    private AppServices Dung()
    {
        var path = Path.Combine(Path.GetTempPath(), $"suite_xemlane_{Guid.NewGuid():N}.db");
        _dbs.Add(path);
        var s = new AppServices(path);
        _svcs.Add(s);
        return s;
    }

    public void Dispose()
    {
        foreach (var s in _svcs) { try { s.Log.Dispose(); } catch { } }
        foreach (var p in _dbs)
        {
            foreach (var f in new[] { p, p + "-wal", p + "-shm" }) { try { File.Delete(f); } catch { } }
        }
    }

    [Fact]
    public async Task OnShopListRead_LuuShop_BaoLuoiShops_VaBaoDanhLenHub()
    {
        var svc = Dung();
        var id = svc.Accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        var bao = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        svc.BaoDanhShopLenHub = (acc, nhan, ct) => { bao.TrySetResult(nhan); return Task.FromResult(KetQuaBaoDanhShop.Ok); };
        svc.UrlHubHienTai = () => "http://hub.test";
        var su = new List<(long Id, bool Moi)>();
        svc.ShopListChanged += (a, moi) => su.Add((a, moi));
        var xl = new XemLaneServices(svc, () => id);

        xl.OnShopListRead(id, [new ShopListItem("1", "Shop Một", "shop.mot")]);

        Assert.Contains(svc.Results.GetShops(id), s => s.ShopLogin == "shop.mot");
        Assert.Equal((id, false), Assert.Single(su));          // "chỉ xem": không phải lượt chạy mới
        Assert.Equal("shop.mot", await bao.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void OnProductCount_LuuSoSp_VaBaoDoi()
    {
        var svc = Dung();
        var id = svc.Accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        svc.Results.UpsertShops(id, [new ShopListItem("1", "Shop Một", "shop.mot")], ghiShopId: false);
        var su = new List<(long, string, int?, int?)>();
        svc.ProductCountChanged += (a, l, t, g) => su.Add((a, l, t, g));
        var xl = new XemLaneServices(svc, () => id);

        xl.OnProductCount(id, "shop.mot", 12, 1000, null);

        Assert.Equal((id, "shop.mot", (int?)12, (int?)1000), Assert.Single(su));
    }

    [Fact]
    public void OnShopVerified_GhiSpShopId_RongKhongGhiDe()
    {
        var svc = Dung();
        var id = svc.Accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        svc.Results.UpsertShops(id, [new ShopListItem("", "Shop Một", "shop.mot")], ghiShopId: false);
        var xl = new XemLaneServices(svc, () => id);

        xl.OnShopVerified(id, "shop.mot", "5551", "Shop Một");
        xl.OnShopVerified(id, "shop.mot", "", null);
        xl.OnShopVerified(id, "shop.mot", "  ", null);

        Assert.Equal("5551", svc.Results.LayShopChoMoShop().Single(s => s.AccountId == id).SpShopId);
    }

    [Fact]
    public void LayCauHinhHub_VaTaiKhoanMacDinh_LayTuDichVuVaNguoiChon()
    {
        var svc = Dung();
        svc.LayCauHinhHubChoExtension = () => new HubExtensionConfig("http://hub.test", "tok");
        long? chon = 7;
        var xl = new XemLaneServices(svc, () => chon);

        Assert.Equal("tok", xl.LayCauHinhHub()?.Token);
        Assert.Equal(7, xl.DefaultAccountId);
        chon = null;
        Assert.Null(xl.DefaultAccountId);
    }

    // ═════════════ khoá NGUỒN cho dây nối trong shell ═════════════

    private static string Doc(params string[] duong)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "ShopeeTools.sln"))) { continue; }
            return File.ReadAllText(Path.Combine(new[] { dir.FullName }.Concat(duong).ToArray()));
        }

        throw new FileNotFoundException(string.Join("/", duong));
    }

    [Fact]
    public void Shell_DungXemLaneHost_GanGuardChoCheckDon_VaDongKhiThoatApp()
    {
        var shell = Doc("app", "Shopee.App", "ViewModels", "ShellViewModel.cs");
        Assert.Contains("new XemLaneHost(new XemLaneServices(", shell);
        Assert.Contains("ordersServices.CuaSoXemGuard = XemLane;", shell);
        Assert.Contains("DongCuaSoXemKhiThoat", shell);

        var app = Doc("app", "Shopee.App", "App.xaml.cs");
        var i = app.IndexOf("RunShutdownHooks", StringComparison.Ordinal);
        Assert.True(i >= 0 && app.IndexOf("DongCuaSoXemKhiThoat", i, StringComparison.Ordinal) > i, "RunShutdownHooks phải đóng làn Xem của Product Man");
    }

    [Fact]
    public void OrdersModuleHost_KhongConPipeMoShop()
    {
        var src = Doc("app", "Shopee.App", "Infrastructure", "OrdersModuleHost.cs");
        Assert.DoesNotContain("KhoiDongMoShop", src);
        Assert.DoesNotContain("DungMoShopAsync", src);
    }

    [Fact]
    public void Shell_CapNhat_DongCuaSoXemTruocKhiChoStopAsync()
    {
        var shell = Doc("app", "Shopee.App", "ViewModels", "ShellViewModel.cs");
        var khoi = shell.IndexOf("UpdateService.PrepareShutdownAsync = async () =>", StringComparison.Ordinal);
        Assert.True(khoi >= 0);
        var dong = shell.IndexOf("DongCuaSoXemKhiThoat();", khoi, StringComparison.Ordinal);
        var cho = shell.IndexOf("await OrdersModuleHost.StopAsync();", khoi, StringComparison.Ordinal);
        Assert.True(dong > khoi && cho > khoi, "thiếu một trong hai bước");
        Assert.True(dong < cho, "phải huỷ lượt Tự động / đóng cửa sổ xem TRƯỚC khi chờ StopAsync của check đơn");
    }

    [Fact]
    public void Shell_TrangThaiCuaLanXem_DuocNoiVaoODongTrangThaiRibbon()
    {
        var shell = Doc("app", "Shopee.App", "ViewModels", "ShellViewModel.cs");
        Assert.Contains("xemLane.TrangThaiDoi +=", shell);
        Assert.Contains("NhanTrangThaiLanXem", shell);
    }

    [Fact]
    public void OnShopVerified_TuChoiGhiDeIdKhac_TraLyDo_KhongGhi()
    {
        var svc = Dung();
        var id = svc.Accounts.Insert(new Account { Email = "a@mail.com", Password = "p" });
        svc.Results.UpsertShops(id, [new ShopListItem("", "Shop Một", "shop.mot")], ghiShopId: false);
        var xl = new XemLaneServices(svc, () => id);

        Assert.Null(xl.OnShopVerified(id, "shop.mot", "5551", "Shop Một"));
        var ly = xl.OnShopVerified(id, "shop.mot", "6662", "Shop Một");

        Assert.NotNull(ly);
        Assert.Equal("5551", svc.Results.LayShopChoMoShop().Single(s => s.AccountId == id).SpShopId);
    }

    [Fact]
    public void ThuMucNhatKy_TruyenVao_ThiDungDung_KhongThiLaWorkspaceLogs()
    {
        var svc = Dung();
        var dir = Path.Combine(Path.GetTempPath(), "xl-nk-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(dir, new XemLaneServices(svc, () => null, dir).ThuMucNhatKy);
        var src = Doc("app", "Shopee.App", "Infrastructure", "XemLaneServices.cs");
        Assert.Contains("WorkspaceModuleDir(\"logs\")", src);
    }
}
