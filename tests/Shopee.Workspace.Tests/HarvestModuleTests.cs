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

    private static void PumpUntil(Func<bool> done, int ms = 60000)
    {
        var d = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && sw.ElapsedMilliseconds < ms)
        {
            d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Thread.Sleep(20);
        }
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
            Assert.Equal("Scrape Data đang lấy dữ liệu", module.UpdateBlockReason);   // cập nhật tự động bị hoãn
            Assert.True(module.Tab.IsRunning);
            Assert.Contains("Scrape Data", module.Tab.FooterText);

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

    /// <summary>B2: khởi động dở sau khi engine đã dựng → Thử lại phải bắt đầu SẠCH: đúng một worker outbox, phiên MultiBrave mới (thư mục mới), block cổng giữ lại.</summary>
    [Fact]
    public void KhoiDongDoSauEngine_ThuLai_MotWorkerDuyNhat_PhienMoi_BlockCongKhoaLai()
    {
        OnSta(() =>
        {
            var module = new HarvestModule(new HarvestModuleOptions
            {
                MutexName = UniqueMutex,
                StartEngine = true,
                OldHubConfigPath = Path.Combine(Path.GetTempPath(), "khong-co-" + Guid.NewGuid().ToString("N") + ".json"),
                CurrentHubConfig = () => new HubClientConfig(),
            });
            HarvestRuntime? first = null;
            string firstDir = "";
            var attempts = 0;
            module.AfterEngineStartedForTest = () =>
            {
                if (attempts++ > 0) return;
                first = HarvestRuntime.Current;
                firstDir = Shopee.Modules.MultiBrave.MultiBraveRuntime.SessionRootDirectory;
                Assert.NotNull(first);
                Assert.True(first!.Worker.IsRunning);
                Assert.True(Directory.Exists(firstDir));
                throw new InvalidOperationException("dựng dở");
            };
            try
            {
                module.Init();
                Assert.True(module.Tab.IsStarting);               // khởi động nền: màn chưa dựng
                Assert.Null(module.Tab.Main);
                PumpUntil(() => module.Tab.IsBlocked);

                Assert.Contains("dựng dở", module.Tab.BlockedMessage);
                Assert.False(module.Tab.IsStarting);
                Assert.False(first!.Worker.IsRunning);             // worker của lượt dở đã dừng
                Assert.Null(HarvestRuntime.Current);
                Assert.Equal("", Shopee.Modules.MultiBrave.MultiBraveRuntime.SessionRootDirectory);   // phiên đã hoàn tác (Initialize chạy lại được)
                Assert.False(Directory.Exists(firstDir));

                module.Tab.RetryCommand.Execute(null);
                PumpUntil(() => module.Tab.Main is not null);

                Assert.NotNull(module.Tab.Main);
                Assert.False(module.Tab.IsStarting);
                var second = HarvestRuntime.Current;
                Assert.NotNull(second);
                Assert.NotSame(first, second);
                Assert.True(second!.Worker.IsRunning);
                Assert.False(first.Worker.IsRunning);              // đúng MỘT worker đang chạy
                var secondDir = Shopee.Modules.MultiBrave.MultiBraveRuntime.SessionRootDirectory;
                Assert.NotEqual("", secondDir);
                Assert.NotEqual(firstDir, secondDir);               // phiên mới
                Assert.True(Directory.Exists(secondDir));
                var lockPath = Path.Combine(Shopee.Core.Infrastructure.SuitePaths.WorkspaceModuleDir("runtime-sessions"), "_port-locks",
                    $"block-{Shopee.Modules.MultiBrave.MultiBraveRuntime.SessionPortOffset / Shopee.Core.Infrastructure.AppSession.PortBlockSize}.lock");
                Assert.True(File.Exists(lockPath));
                Assert.Throws<IOException>(() => new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None));   // block cổng đang bị GIỮ
            }
            finally { module.Shutdown(); }
            Assert.False(HarvestRuntime.Current?.Worker.IsRunning ?? false);
        });
    }

    /// <summary>B4: đang đóng thì lệnh Chạy bị từ chối (không mở Brave mới giữa lúc dọn Brave), không hộp thoại.</summary>
    [Fact]
    public void SauShutdown_LenhChayBiTuChoi_KhongHopThoai()
    {
        OnSta(() =>
        {
            var module = NewModule(UniqueMutex());
            module.Init();
            var scrape = module.Tab.Main!.Scrape;
            Assert.False(scrape.ShuttingDown);
            module.Shutdown();
            Assert.True(scrape.ShuttingDown);
            var settings = new Shopee.Workspace.Modules.Scrape.HarvestRunSettings(1, 1, 1, Shopee.Core.Scrape.ScrapeRestWindow.Resolve(1, 2), 7);
            var run = scrape.RunHarvestAsync([], settings);
            PumpUntil(() => run.IsCompleted, 5000);
            Assert.True(run.IsCompletedSuccessfully);
            Assert.Contains("đang đóng", scrape.Status);
            Assert.False(scrape.IsBusy);
        });
    }

    /// <summary>B6: máy chứa Hub — dòng báo lệch + cổng đọc Hub dùng cấu hình client THẬT (localhost + token server), không phải file client thô.</summary>
    [Fact]
    public void HubPortCurrent_LaCauHinhClientThat_TrenMayChuHubLaLocalhost()
    {
        // Cấu hình singleton của máy chủ Hub không đổi được trong test → chốt DÂY NỐI: cổng đọc Hub của tab phải đi đúng đường client thật dùng.
        var thatSu = CoordinationRuntime.ResolveClientConfig();
        var cur = Shopee.Workspace.Modules.Harvest.HarvestHubPort.Instance.Current;
        Assert.Equal(thatSu.BaseUrl, cur.BaseUrl);
        Assert.Equal(thatSu.ApiToken, cur.ApiToken);
        Assert.Equal(thatSu.IsConfigured, cur.IsConfigured);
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
