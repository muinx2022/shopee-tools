using System.Net;
using System.Net.Http;
using System.Reflection;
using Shopee.Core.Harvest;
using Shopee.Core.Scrape;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Modules.Harvest;
using Shopee.Workspace.Modules.Scrape;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.Tests;

// Vòng sửa 2 (plan 2026-12-01-harvest-day-media-len-hub.md, mục 8), phần màn Harvest + vòng tự đẩy + nối dây lượt cào: V6 (a)–(e) và V8 (W14, W15, W17, W20–W24, nợ lúc ConnectionLost / Failed,
// netRetries về 0). Dùng chung đồ giả của HarvestMediaPushTests (cổng Hub giả, thư mục tạm; cấu hình app nằm trong test-data của data-dir.txt, không đụng %APPDATA% thật).
public sealed partial class HarvestMediaPushTests
{
    private static ScrapeViewModel.HarvestSheetEnd Next => ScrapeViewModel.HarvestSheetEnd.Next;

    private static readonly HarvestSheetJob OneSheet = new("khong-co.xlsx", "Sheet1");

    private static readonly HarvestRunSettings RunSettings = new(1, 1, 1, ScrapeRestWindow.Resolve(0, 0), 7);

    /// <summary>Chạy đúng hàm thân lượt Chạy (<c>RunHarvestCoreAsync</c>) với vòng sheet GIẢ — không mở Brave, không đụng tài khoản thật.</summary>
    private static async Task RunCoreAsync(ScrapeViewModel vm, HarvestRuntime rt, Func<ScrapeViewModel.RunSession, Task<ScrapeViewModel.HarvestSheetEnd>> body)
    {
        var session = new ScrapeViewModel.RunSession { SourceUserData = "" };
        await vm.RunHarvestCoreAsync(session, rt, [OneSheet], 1, RunSettings, null, (_, _) => body(session));
    }

    private static async Task Settle(Func<bool> done, int ms = 400)
    {
        await Task.Delay(ms);
        Assert.True(done());
    }

    // ── V6a ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task V6a_DungDayRoiLuotCaoKetThucTruocKhiVongTatHan_LuotMoiKhongMat()
    {
        var port = new FakePort { Gate = new TaskCompletionSource() };
        var rt = NewRuntime(port);
        AddImages(1, 1);
        var entered = new TaskCompletionSource();
        var proceed = new ManualResetEventSlim();
        rt.AutoPushStillEnabled = () => { entered.TrySetResult(); proceed.Wait(TimeSpan.FromSeconds(20)); return true; };   // vòng bị giữ ở bước thoát
        rt.PendingVideoItems = () => 0;
        var first = rt.StartAutoPush(true, false, false)!;
        while (!rt.MediaPusher.IsRunning) await Task.Delay(5);

        rt.StopPush();                                                                   // "Dừng đẩy": vòng đang thoát nhưng CHƯA tắt hẳn
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(rt.AutoPushActive);
        port.Gate = null;
        AddImages(2, 2);                                                                 // lượt cào mới kết thúc đúng lúc này
        var second = rt.StartAutoPush(true, false, false);
        proceed.Set();

        Assert.NotNull(second);                                                          // vòng cũ sẽ không đọc nợ → phải mở vòng MỚI, không vứt
        await second!.WaitAsync(TimeSpan.FromSeconds(30));
        await first.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains(Id(2), port.Puts);                                               // SP của lượt cào mới được đẩy
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    // ── V6b ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task V6b_VongTuDayDangCho_NutDayMediaVanBamDuoc_LuotTayChayNgay_VongChoGiuNo()
    {
        Dialogs.Service = new FakeDialogs();
        var port = new FakePort();
        var rt = NewRuntime(port);
        var vm = NewVm(rt);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 3;
        var waiting = new TaskCompletionSource();
        rt.AutoPushDelay = (_, ct) => { waiting.TrySetResult(); return Task.Delay(Timeout.Infinite, ct); };
        var auto = rt.StartAutoPush(true, false, false)!;
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(rt.MediaPusher.IsRunning);

        vm.ApplyPush(rt.MediaPusher.Progress, rt.MediaPusher.LastResult, rt.AutoPushActive);
        Assert.False(vm.IsPushing);
        Assert.True(vm.IsPushActive);
        Assert.True(vm.PushMediaCommand.CanExecute(null));                                // bấm được lúc vòng chờ
        Assert.True(vm.StopPushCommand.CanExecute(null));                                 // và vẫn dừng được

        AddImages(2, 2);
        await vm.PushMediaCommand.ExecuteAsync(null);                                     // lượt tay chạy NGAY, không đợi 60 giây
        Assert.Contains(Id(2), port.Puts);
        Assert.False(auto.IsCompleted);                                                   // vòng chờ không bị huỷ
        Assert.True(rt.AutoPushActive);
        Assert.Null(rt.StartAutoPush(true, false, false));                                // và còn nhận nợ tiếp

        rt.StopPush();
        await auto.WaitAsync(TimeSpan.FromSeconds(20));
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public void V6b_DangCoLuotChay_NutDayKhoa_NutDungSang()
    {
        var rt = NewRuntime(new FakePort());
        var vm = NewVm(rt);
        var running = MediaPushProgress.Idle with { Running = true, Phase = "ảnh" };

        vm.ApplyPush(running, null, autoActive: false);

        Assert.True(vm.IsPushing);
        Assert.False(vm.PushMediaCommand.CanExecute(null));
        Assert.True(vm.StopPushCommand.CanExecute(null));

        vm.ApplyPush(MediaPushProgress.Idle, null, autoActive: false);
        Assert.False(vm.StopPushCommand.CanExecute(null));
        Assert.True(vm.PushMediaCommand.CanExecute(null));
    }

    // ── V3 nối dây: hàng đợi media của runtime Harvest ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task V3_HarvestRuntime_NoiHangDoiMediaVaoBoDay_SPConViecAnhTrongHangDoiBiBoQua()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1001, 1);
        AddImages(1002, 2);
        var jobs = (List<MediaJob>)typeof(HarvestMediaService).GetField("_jobs", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(rt.Media)!;
        jobs.Add(new MediaJob { Plan = new HarvestMediaPlan(1001, [], [], null, null), ImagesDone = false, VideoDone = true });   // SP 1001 còn việc ảnh trong hàng đợi
        Assert.Contains(1001L, rt.Media.BusyItems().Images);
        Assert.DoesNotContain(1001L, rt.Media.BusyItems().Videos);

        var r = await rt.MediaPusher.RunAsync();

        Assert.Equal(1, r.Progress.ItemsBusy);
        Assert.Equal([Id(2)], port.Puts);                                            // chỉ SP 1002; SP 1001 đợi Harvest tải xong
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    // ── V6c ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task V6c_GhiChuNguoiDungVuaBam_KhongBiLuotLamMoiNenGhiDe_LapNhieuLan()
    {
        Dialogs.Service = new FakeDialogs();
        var port = new FakePort();
        var rt = NewRuntime(port);
        var vm = NewVm(rt);

        await vm.PushMediaCommand.ExecuteAsync(null);      // không SP nào
        for (var i = 0; i < 200; i++)
        {
            vm.ApplyPush(rt.MediaPusher.Progress, rt.MediaPusher.LastResult, rt.AutoPushActive);   // lượt làm mới nền chen vào liên tục
            Assert.Contains("Không có SP nào chưa đẩy", vm.PushNote);
        }

        // Một lượt đẩy thật bắt đầu chạy → ghi chú của lần bấm trước hết hiệu lực; lượt đẩy hiện ghi chú của nó.
        vm.ApplyPush(MediaPushProgress.Idle with { Running = true, LastError = "lỗi của lượt" }, null);
        Assert.Equal("lỗi của lượt", vm.PushNote);
        vm.ApplyPush(MediaPushProgress.Idle, null);
        Assert.DoesNotContain("Không có SP nào chưa đẩy", vm.PushNote);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task V6c_LoiQuetThuMuc_VaChuaNoiHub_GhiChuKhongBiLamMoiNenGhiDe()
    {
        var dialogs = new FakeDialogs();
        Dialogs.Service = dialogs;
        var port = new FakePort();
        var rt = NewRuntime(port);
        var vm = NewVm(rt);
        AddImages(1001, 1);
        await rt.MediaPusher.RunAsync();
        Directory.Delete(_cfg.ImagesDir, recursive: true);

        await vm.PushMediaCommand.ExecuteAsync(null);
        for (var i = 0; i < 100; i++)
        {
            vm.ApplyPush(rt.MediaPusher.Progress, rt.MediaPusher.LastResult, rt.AutoPushActive);
            Assert.Contains(_cfg.ImagesDir, vm.PushNote);
        }

        var offline = NewVm(NewRuntime(port), connected: false);
        await offline.PushMediaCommand.ExecuteAsync(null);
        for (var i = 0; i < 100; i++)
        {
            offline.ApplyPush(MediaPushProgress.Idle, null);
            Assert.Contains("Chưa nối Hub", offline.PushNote);
        }
    }

    // ── V6d (W14) ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task V6d_BoTickTrongLucChoThuLaiMang_KhongChayThemLuotNao()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1, 2, 3, 4, 5, 6);
        var enabled = true;
        var delays = 0;
        var puts = 0;
        var putsAtDelay = -1;
        rt.AutoPushStillEnabled = () => enabled;
        rt.PendingVideoItems = () => 0;
        port.PutThrow = (_, _) => { Interlocked.Increment(ref puts); return new HttpRequestException("rớt"); };
        rt.AutoPushDelay = (_, _) => { if (++delays > 5) throw new OperationCanceledException(); putsAtDelay = puts; enabled = false; return Task.CompletedTask; };   // bỏ tick NGAY trong lúc chờ thử lại mạng

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(1, delays);                                      // chỉ một lần chờ
        Assert.True(putsAtDelay > 0);
        Assert.Equal(MediaPushOutcome.ConnectionLost, rt.MediaPusher.LastResult!.Outcome);
        Assert.Equal(putsAtDelay, puts);                              // sau lần chờ KHÔNG có thêm lượt PUT nào (không có lượt thứ hai)
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    // ── V6e ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void V6e_OKiemLai_NoiRoVideoTrenHubHetHan30Ngay_ODayMediaVaHopXacNhan()
    {
        var xaml = File.ReadAllText(SourceFile("app", "Harvest", "Shopee.Workspace", "Modules", "Harvest", "HarvestView.xaml"));
        Assert.Contains("Kiểm lại cả SP đã đẩy (Hub vừa bị dọn / video quá 30 ngày)", xaml);
        Assert.Contains("hết hạn sau 30 ngày", xaml);
        var text = HarvestViewModel.BuildConfirmText(new MediaPushPreview(1, 1, 0, 1, 0), null, new MediaPushOptions(MediaPushMode.KiemLaiTatCa));
        Assert.Contains("hết hạn sau 30 ngày", text);
        Assert.Contains("tick ô này để đẩy lại", text);
        var busy = HarvestViewModel.BuildConfirmText(new MediaPushPreview(1, 1, 0, 1, 0, null, Busy: 3), null, new MediaPushOptions());
        Assert.Contains("3 SP đang bận", busy);
    }

    // ── V8: nợ lúc ConnectionLost / Failed, netRetries về 0 ──────────────────────────────────────────────────────────

    [Fact]
    public async Task V8_LuotCaoKetThucLucDangMatKetNoi_GhiNo_ChayBuSauKhiThuLai()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1, 2, 3, 4);
        var sawDebt = false;
        var healed = false;
        var delays = 0;
        rt.PendingVideoItems = () => 0;
        rt.AutoPushDelay = (_, _) => ++delays > 50 ? throw new OperationCanceledException() : Task.CompletedTask;   // (lưới an toàn: vòng không dừng thì cắt ở đây, assert bên dưới sẽ đỏ thay vì treo)
        // Mạng rớt liên tục qua cả 6 lần tự thử lại; ở lượt thứ 7 (lần "dừng hẳn") một lượt cào khác kết thúc NGAY lúc đang rớt mạng → ghi nợ; mạng về ngay sau lượt đó.
        port.PutThrow = (_, _) =>
        {
            if (healed) return null;
            if (delays >= HarvestRuntime.AutoPushNetRetries && !sawDebt) { sawDebt = true; AddImages(9, 9); Assert.Null(rt.StartAutoPush(true, false, false)); }
            return new HttpRequestException("rớt");
        };
        rt.AutoPushStillEnabled = () => { healed = sawDebt; return true; };

        await rt.StartAutoPush(true, false, false)!;

        Assert.True(sawDebt);
        Assert.Equal(HarvestRuntime.AutoPushNetRetries, delays);                      // đã dùng hết 6 lần tự thử lại
        Assert.Contains(Id(9), port.Puts);                                            // nợ không mất dù lượt trước kết thúc bằng ConnectionLost và hết lần thử lại
        Assert.Equal([Id(1), Id(2), Id(3), Id(4), Id(9)], port.Puts.Distinct().OrderBy(x => x));
        Assert.Equal(MediaPushOutcome.Completed, rt.MediaPusher.LastResult!.Outcome);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task V8_LuotCaoKetThucLucLuotDayThatBaiVoiSoBiKhoa_GhiNo_ChayBu()
    {
        var port = new FakePort();
        var rt0 = NewRuntime(port);
        AddImages(1, 1);
        await rt0.MediaPusher.RunAsync();                                             // tạo sổ đẩy trên đĩa
        port.Puts.Clear();
        AddImages(2, 2);
        var ledgerPath = Path.Combine(_dir, "harvest", "media-push.json");
        var held = new FileStream(ledgerPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var rt = NewRuntime(port, "outbox2.db");                                      // runtime mới: sổ không nạp được → lượt đẩy đầu Failed
        rt.PendingVideoItems = () => 0;
        var calls = 0;
        rt.AutoPushStillEnabled = () =>
        {
            if (++calls == 1)
            {
                held.Dispose();                                                        // sổ hết khoá
                AddImages(3, 3);
                Assert.Null(rt.StartAutoPush(true, false, false));                     // lượt cào khác kết thúc NGAY lúc lượt "Failed" vừa xong → ghi nợ
            }
            return true;
        };

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(MediaPushOutcome.Completed, rt.MediaPusher.LastResult!.Outcome);   // lượt bù chạy được
        Assert.Contains(Id(3), port.Puts);                                              // SP của lượt cào mới được đẩy (nợ không mất)
        Assert.Contains(Id(2), port.Puts);
        Assert.DoesNotContain(Id(1), port.Puts);                                        // sổ nhớ SP đã đẩy
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
        await rt0.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task V8_NetRetriesVe0SauKhiThanhCong_KhongCongDonQuaCacLuot()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1, 2, 3, 4);
        rt.PendingVideoItems = () => 1;                                               // video nền còn → sau mỗi lượt Completed vẫn đợi 60 giây rồi chạy tiếp
        var t = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        rt.AutoPushClock = () => t;                                                    // đồng hồ đứng yên: không bao giờ chạm 30 phút
        var down = true;
        var netDelays = 0;
        var otherDelays = 0;
        port.PutThrow = (_, _) => down ? new HttpRequestException("rớt") : null;
        // Xen kẽ: rớt mạng → (chờ 5 phút, mạng về) → lượt trơn tru → (chờ 60 giây, mạng rớt lại, có SP mới) → rớt mạng… Nếu bộ đếm thử lại không về 0 sau lượt thành công thì dừng ở lần thứ 6.
        rt.AutoPushDelay = (d, _) =>
        {
            if (d == HarvestRuntime.AutoPushNetRetryEvery)
            {
                if (++netDelays >= 8) throw new OperationCanceledException();
                down = false;
            }
            else
            {
                if (++otherDelays > 30) throw new OperationCanceledException();
                down = true;
                AddImages(10 + otherDelays, 1000 + otherDelays * 10, 1001 + otherDelays * 10, 1002 + otherDelays * 10, 1003 + otherDelays * 10);
            }
            return Task.CompletedTask;
        };

        await rt.StartAutoPush(true, false, false)!;

        Assert.Equal(8, netDelays);                                                    // không bị chặn ở AutoPushNetRetries (6) vì mỗi lượt thành công đưa bộ đếm về 0
        Assert.True(netDelays > HarvestRuntime.AutoPushNetRetries);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    // ── V8: đóng app (W15, W17) ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task W15_DongApp_HuyVongTuDayDangCho_VongKetThucNgay_KhongDoiHetHai2Giay()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 3;
        var waiting = new TaskCompletionSource();
        rt.AutoPushDelay = (_, ct) => { waiting.TrySetResult(); return Task.Delay(Timeout.Infinite, ct); };
        var auto = rt.StartAutoPush(true, false, false)!;
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(20));                        // vòng đang CHỜ giữa hai lượt (bộ đẩy rảnh)
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
        sw.Stop();

        Assert.True(auto.IsCompleted, "đóng app phải huỷ cả vòng tự đẩy đang chờ");
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(1500), $"đóng mất {sw.Elapsed}: không được đợi hết 2 giây chờ bộ đẩy");
        Assert.False(rt.AutoPushActive);
    }

    [Fact]
    public async Task W17_DongApp_BaViecChaySongSong_NhanhNhatKhongPhaiTong()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan videoStartedAt = default, outboxStartedAt = default;
        var callerThread = Environment.CurrentManagedThreadId;
        var outboxThread = -1;

        var ok = await HarvestRuntime.RunShutdownStepsAsync(
            async () => await Task.Delay(600),                                         // chờ bộ đẩy: lâu nhất
            () => { videoStartedAt = sw.Elapsed; return Task.Delay(100); },
            async () => { outboxThread = Environment.CurrentManagedThreadId; outboxStartedAt = sw.Elapsed; await Task.Delay(100); return true; });

        Assert.True(ok);
        Assert.True(videoStartedAt < TimeSpan.FromMilliseconds(300), $"dừng video bắt đầu sau {videoStartedAt}: phải chạy cùng lúc với phần chờ bộ đẩy");
        Assert.True(outboxStartedAt < TimeSpan.FromMilliseconds(300), $"đẩy nốt outbox bắt đầu sau {outboxStartedAt}");
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(1000), $"tổng {sw.Elapsed}");
        Assert.NotEqual(callerThread, outboxThread);                                  // đẩy nốt outbox chạy trên luồng nền (phần đồng bộ của nó không chặn luồng đóng app)
        Assert.False(await HarvestRuntime.RunShutdownStepsAsync(() => Task.CompletedTask, () => Task.CompletedTask, () => Task.FromResult(false)));   // kết quả = của outbox
    }

    // ── V8: nối dây lượt cào (W20–W24) ───────────────────────────────────────────────────────────────────────────────

    private async Task<(int Puts, ScrapeViewModel Vm, HarvestRuntime Rt, FakePort Port)> RunHarvestAndWaitAsync(Func<ScrapeViewModel, ScrapeViewModel.RunSession, Task<ScrapeViewModel.HarvestSheetEnd>> body,
        bool? vmFatalBefore = null, bool autoPushSetting = true, bool expectPush = true)
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        rt.PendingVideoItems = () => 0;
        AddImages(1, 1);
        var vm = new ScrapeViewModel();
        if (vmFatalBefore is { } f) vm.HarvestRunFatal = f;
        var old = HarvestSettingsStore.Shared.Current.AutoPushMedia;
        HarvestSettingsStore.Shared.Current.AutoPushMedia = autoPushSetting;
        try
        {
            await RunCoreAsync(vm, rt, s => body(vm, s));
            if (expectPush) await Eventually(() => port.Puts.Count == 1);
            else await Task.Delay(400);
        }
        finally { HarvestSettingsStore.Shared.Current.AutoPushMedia = old; }
        return (port.Puts.Count, vm, rt, port);
    }

    [Fact]
    public async Task W_KetThucTuNhien_OTuDayBat_TuDay()
    {
        var (puts, vm, rt, _) = await RunHarvestAndWaitAsync((_, _) => Task.FromResult(Next));
        Assert.Equal(1, puts);
        Assert.False(vm.IsBusy);                                                     // IsBusy về false TRƯỚC khi tự đẩy (không chặn lượt cào sau)
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task W20_BamDungGiuaLuot_KhongTuDay()
    {
        var (puts, _, rt, _) = await RunHarvestAndWaitAsync((_, s) => { s.MasterCts.Cancel(); return Task.FromResult(Next); }, expectPush: false);
        Assert.Equal(0, puts);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task W21_LoiHaTangToanCucTrongSheet_KhongTuDay_QuaHamKetThucSheetThat()
    {
        var jobFatal = (System.Collections.Concurrent.ConcurrentDictionary<string, string>)typeof(ScrapeViewModel)
            .GetField("_jobFatal", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(new ScrapeViewModel())!;
        Assert.NotNull(jobFatal);
        var (puts, vm, rt, _) = await RunHarvestAndWaitAsync((v, _) =>
        {
            var dict = (System.Collections.Concurrent.ConcurrentDictionary<string, string>)typeof(ScrapeViewModel).GetField("_jobFatal", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(v)!;
            dict[HarvestSource.AccountId] = "key proxy chết";
            return Task.FromResult(v.EndHarvestSheet(HarvestSource.AccountId, cancelled: false));   // đúng hàm thân sheet gọi lúc kết thúc
        }, expectPush: false);
        Assert.Equal(0, puts);
        Assert.True(vm.HarvestRunFatal);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public void W21_EndHarvestSheet_QuyetDiTiepHayDungVaDanhDauLuot()
    {
        var vm = new ScrapeViewModel();
        var dict = (System.Collections.Concurrent.ConcurrentDictionary<string, string>)typeof(ScrapeViewModel).GetField("_jobFatal", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;

        Assert.Equal(ScrapeViewModel.HarvestSheetEnd.Next, vm.EndHarvestSheet("a", cancelled: false));
        Assert.False(vm.HarvestRunFatal);
        Assert.Equal(ScrapeViewModel.HarvestSheetEnd.StopRun, vm.EndHarvestSheet("a", cancelled: true));
        Assert.False(vm.HarvestRunFatal);                                            // huỷ KHÔNG phải lỗi hạ tầng

        dict["a"] = "chết";
        Assert.Equal(ScrapeViewModel.HarvestSheetEnd.StopRun, vm.EndHarvestSheet("a", cancelled: false));
        Assert.True(vm.HarvestRunFatal);
        Assert.False(dict.ContainsKey("a"));                                          // cờ job được lấy + xoá
    }

    [Fact]
    public async Task W22_OTuDayTat_KhongTuDay()
    {
        var (puts, _, rt, _) = await RunHarvestAndWaitAsync((_, _) => Task.FromResult(Next), autoPushSetting: false, expectPush: false);
        Assert.Equal(0, puts);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task W23_CoLoiHaTangCuaLuotTruoc_LuotMoiXoaCo_NenVanTuDay()
    {
        var (puts, vm, rt, _) = await RunHarvestAndWaitAsync((_, _) => Task.FromResult(Next), vmFatalBefore: true);
        Assert.Equal(1, puts);
        Assert.False(vm.HarvestRunFatal);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task W24_BoTickSauKhiLuotCaoKetThuc_VongTuDayDocLaiODungCauHinhHienHanh()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 1;                                              // còn video nền → vòng sẽ chờ rồi chạy lượt kế
        var guard = 0;
        var old = HarvestSettingsStore.Shared.Current.AutoPushMedia;
        HarvestSettingsStore.Shared.Current.AutoPushMedia = true;
        var vm = new ScrapeViewModel();
        var delayed = new TaskCompletionSource();
        rt.AutoPushDelay = (_, _) =>
        {
            if (++guard > 5) throw new OperationCanceledException();                 // lưới an toàn: không bỏ tick được tôn trọng thì cắt ở đây
            HarvestSettingsStore.Shared.Current.AutoPushMedia = false;               // người dùng bỏ tick trong lúc chờ
            AddImages(9, 9);                                                         // lượt kế mà chạy thì sẽ đẩy SP này
            delayed.TrySetResult();
            return Task.CompletedTask;
        };
        try
        {
            await RunCoreAsync(vm, rt, _ => Task.FromResult(Next));
            await delayed.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await Task.Delay(500);
        }
        finally { HarvestSettingsStore.Shared.Current.AutoPushMedia = old; }

        Assert.Contains(Id(1), port.Puts);
        Assert.DoesNotContain(Id(9), port.Puts);                                     // cấu hình HIỆN HÀNH được đọc lại: không chạy thêm lượt nào
        Assert.Equal(1, guard);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }
}
