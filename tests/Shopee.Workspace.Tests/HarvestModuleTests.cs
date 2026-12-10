using System.Windows;
using Shopee.Core.Coordination;
using Shopee.Workspace.Infrastructure;

namespace Shopee.Workspace.Tests;

/// <summary>
/// GĐ4 — <see cref="HarvestModule"/> (Harvest thành tab trong Suite): mutex dữ liệu dùng chung với exe cũ (bị giữ → câu báo + Thử lại, phần còn lại
/// của Suite không ảnh hưởng), thoát có hỏi khi đang chạy, lý do chặn cập nhật, nhả mutex khi thoát. Engine KHÔNG chạy (StartEngine=false):
/// không đụng Brave / outbox / Hub thật.
/// </summary>
[Collection("Sequential")]
public sealed class HarvestModuleTests
{
    private static void OnSta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new AggregateException(error);
    }

    private static string UniqueMutex() => @"Local\ShopeeHarvest-test-" + Guid.NewGuid().ToString("N");

    private static HarvestModule NewModule(string mutex, Func<Window?, bool>? ask = null) => new(new HarvestModuleOptions
    {
        MutexName = () => mutex,
        StartEngine = false,
        OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
        CurrentHubConfig = () => new HubClientConfig(),
        AskStopAndExit = ask,
    });

    [Fact]
    public void MutexMacDinh_LaMutexCuaExeHarvestCu_TheoWorkspaceRoot()
    {
        // Cùng tên mutex với ShopeeHarvest.exe cũ (theo kho dữ liệu) → hai bên không thể cùng chạy trên một kho.
        Assert.Equal(HarvestSingleInstance.MutexName(Shopee.Core.Infrastructure.SuitePaths.WorkspaceRoot), HarvestSingleInstance.DefaultMutexName());
    }

    [Fact]
    public void AppCuDangMo_TabBaoChan_ThuLaiKhiNha_ThoatNhaMutex()
    {
        OnSta(() =>
        {
            var name = UniqueMutex();
            var holder = HarvestSingleInstance.TryAcquire(name);   // giả lập app cũ đang giữ mutex
            Assert.NotNull(holder);
            var module = NewModule(name);

            module.Init();
            Assert.True(module.Tab.IsBlocked);
            Assert.Contains("app cũ", module.Tab.BlockedMessage);
            Assert.Null(module.Tab.Main);
            Assert.False(module.IsRunning);
            Assert.True(module.ConfirmClose());          // không chạy gì → đóng thẳng
            Assert.Null(module.UpdateBlockReason);

            holder!.Dispose();                            // app cũ tắt
            module.Tab.RetryCommand.Execute(null);
            Assert.False(module.Tab.IsBlocked);
            Assert.NotNull(module.Tab.Main);
            Assert.True(module.IsRunning);

            module.Shutdown();
            Assert.False(module.IsRunning);
            var again = HarvestSingleInstance.TryAcquire(name);   // mutex đã nhả
            Assert.NotNull(again);
            again!.Dispose();
        });
    }

    [Fact]
    public void DangChay_ThoatPhaiHoi_TraLoiKhongThiGiuLai_ChapNhanThiThoat_VaChanCapNhat()
    {
        OnSta(() =>
        {
            var name = UniqueMutex();
            var answers = new Queue<bool>([false, true]);
            var asked = 0;
            var module = NewModule(name, _ => { asked++; return answers.Dequeue(); });
            module.Init();
            Assert.True(module.IsRunning);

            Assert.True(module.ConfirmClose());          // rảnh → không hỏi
            Assert.Equal(0, asked);
            Assert.Null(module.UpdateBlockReason);

            module.Tab.Main!.Scrape.IsBusy = true;
            Assert.True(module.IsBusy);
            Assert.Equal("Harvest đang lấy dữ liệu", module.UpdateBlockReason);   // cập nhật tự động bị hoãn
            Assert.True(module.Tab.IsRunning);
            Assert.Contains("Harvest", module.Tab.FooterText);

            Assert.False(module.ConfirmClose());         // "Không" → KHÔNG đóng Suite
            Assert.True(module.ConfirmClose());          // "Có" → đóng
            Assert.Equal(2, asked);

            module.Tab.Main.Scrape.IsBusy = false;
            Assert.Null(module.UpdateBlockReason);
            module.Shutdown();
        });
    }

    [Fact]
    public void Init_KhongTuChayLayDuLieu_VaShutdownLaIdempotent()
    {
        OnSta(() =>
        {
            var name = UniqueMutex();
            var module = NewModule(name);
            module.Init();
            module.Init();                                // lần hai không làm gì
            Assert.False(module.Tab.Main!.Scrape.IsBusy);  // mở tab KHÔNG tự chạy
            module.Shutdown();
            module.Shutdown();                            // lần hai không ném
            module.Init();                                // sau Shutdown không khởi động lại
            Assert.False(module.IsRunning);
        });
    }

    [Fact]
    public void ThongBaoHubCu_KhacHubCuaApp_ChiBao_KhongGhiFile()
    {
        var old = new HubClientConfig { Enabled = true, BaseUrl = "https://hub-cu.test", ApiToken = "t" };
        var cur = new HubClientConfig { Enabled = true, BaseUrl = "https://hub-moi.test", ApiToken = "t" };
        Assert.Null(HarvestModule.HubMismatchNotice(null, cur));
        Assert.Null(HarvestModule.HubMismatchNotice(old, new HubClientConfig { Enabled = true, BaseUrl = "https://hub-cu.test/", ApiToken = "x" }));
        Assert.Contains("hub-cu.test", HarvestModule.HubMismatchNotice(old, cur));
        Assert.Contains("chưa cấu hình", HarvestModule.HubMismatchNotice(old, new HubClientConfig()));
    }

    [Fact]
    public void RootProfileBrave_NamDuoiHarvestProfiles_CuaWorkspaceRoot()
    {
        var root = HarvestModule.HarvestProfilesRoot();
        Assert.StartsWith(Shopee.Core.Infrastructure.SuitePaths.WorkspaceRoot, root, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("persistent-data", "harvest-profiles"), root, StringComparison.OrdinalIgnoreCase);
    }
}
