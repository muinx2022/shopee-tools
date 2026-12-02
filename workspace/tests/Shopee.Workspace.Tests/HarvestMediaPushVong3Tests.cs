using System.Reflection;
using Shopee.Core.Harvest;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.Tests;

// Vòng sửa 3 (plan 2026-12-01-harvest-day-media-len-hub.md, mục 9), phần màn Harvest + vòng tự đẩy: M4 (nối dây hàng đợi media — phần VIDEO), M6 (nút đẩy tay khi một thư mục lỗi), M9 (khe StopPush) + chốt V6a2.
// Dùng chung đồ giả của HarvestMediaPushTests (cổng Hub giả, thư mục tạm; cấu hình app nằm trong test-data của data-dir.txt, không đụng %APPDATA% thật).
public sealed partial class HarvestMediaPushTests
{
    // ── M4: nối dây hàng đợi media của runtime Harvest — phần VIDEO ──────────────────────────────────────────────────

    [Fact]
    public async Task V3h_HarvestRuntime_NoiHangDoiMediaVaoBoDay_SPConViecVideoTrongHangDoiBiBoQuaPhanVideo()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddVideo(1001);
        AddVideo(1002);
        var jobs = (List<MediaJob>)typeof(HarvestMediaService).GetField("_jobs", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(rt.Media)!;
        jobs.Add(new MediaJob { Plan = new HarvestMediaPlan(1001, [], [], null, null), ImagesDone = true, VideoDone = false });   // SP 1001 còn việc VIDEO trong hàng đợi
        Assert.Contains(1001L, rt.Media.BusyItems().Videos);
        Assert.DoesNotContain(1001L, rt.Media.BusyItems().Images);

        var r = await rt.MediaPusher.RunAsync();

        Assert.Equal(1, r.Progress.ItemsBusy);
        Assert.NotEmpty(port.Uploads);
        Assert.All(port.Uploads, name => Assert.True(Shopee.Core.Harvest.HubVideoFiles.TryParse(name, out var p) && p.ItemId == 1002));   // chỉ video SP 1002; SP 1001 đợi Harvest tải xong
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    // ── M6: nút đẩy tay khi MỘT thư mục lỗi — nêu rõ phần lỗi, vẫn cho đẩy phần còn lại ───────────────────────────────

    [Fact]
    public async Task M6_Nut_ThuMucAnhBienMat_ConVideoChuaDay_HoiXacNhanNeuRoPhanLoi_RoiDayPhanVideo()
    {
        var dialogs = new FakeDialogs();
        Dialogs.Service = dialogs;
        var port = new FakePort();
        var rt = NewRuntime(port);
        var vm = NewVm(rt);
        AddImages(1001, 1);
        AddVideo(2001);
        await rt.MediaPusher.RunAsync();                       // sổ đẩy đã có cả ảnh lẫn video
        AddVideo(2002);                                        // video mới cào, chưa đẩy
        Directory.Delete(_cfg.ImagesDir, recursive: true);     // ổ chứa thư mục ảnh chưa gắn
        port.Puts.Clear();
        port.Uploads.Clear();

        await vm.PushMediaCommand.ExecuteAsync(null);

        var q = Assert.Single(dialogs.Asked);                  // CÓ hỏi xác nhận (còn phần đẩy được), không chặn cả nút
        Assert.Contains(_cfg.ImagesDir, q);                    // và nêu rõ thư mục lỗi
        Assert.Contains("⚠", q);
        Assert.Contains("phần còn lại vẫn đẩy", q);
        Assert.Contains("video 1", q);                         // số liệu của phần quét được
        Assert.NotEmpty(port.Uploads);                         // đồng ý → video SP 2002 đẩy
        Assert.All(port.Uploads, name => Assert.True(Shopee.Core.Harvest.HubVideoFiles.TryParse(name, out var p) && p.ItemId == 2002));
        Assert.Empty(port.Puts);                               // phần ảnh bị bỏ qua
        // Lỗi thư mục vẫn được báo sau lượt đẩy (kết cục Failed kèm tên thư mục). Dòng ghi chú do lượt làm mới nền cập nhật (có thể có một lượt làm mới cũ đến sau) nên đợi cho tới khi ổn định, không đọc ngay.
        await Eventually(() => vm.PushNote.Contains(_cfg.ImagesDir, StringComparison.Ordinal));
    }

    [Fact]
    public async Task M6_Nut_ThuMucVideoBienMat_ConAnhChuaDay_HoiXacNhanNeuRoPhanLoi_TraLoiKhongThiKhongDay()
    {
        var dialogs = new FakeDialogs { Answer = false };
        Dialogs.Service = dialogs;
        var port = new FakePort();
        var rt = NewRuntime(port);
        var vm = NewVm(rt);
        AddVideo(2001);
        AddImages(1001, 1);
        await rt.MediaPusher.RunAsync();
        AddImages(1002, 2);
        Directory.Delete(_cfg.VideosDir, recursive: true);
        port.Puts.Clear();

        await vm.PushMediaCommand.ExecuteAsync(null);

        var q = Assert.Single(dialogs.Asked);
        Assert.Contains(_cfg.VideosDir, q);
        Assert.Contains("ảnh 1", q);
        Assert.Empty(port.Puts);                               // trả lời Không → không đẩy gì
    }

    [Fact]
    public void M6_BuildConfirmText_CoLoiQuet_NeuLoiVaBaoPhanConLaiVanDay_KhongLoiThiKhongCanhBao()
    {
        var withError = new MediaPushPreview(3, 2, 1, 1000, 2000, "Không đọc được thư mục ảnh \"X:\\anh\" (IOException).");
        var text = Modules.Harvest.HarvestViewModel.BuildConfirmText(withError, null, new MediaPushOptions());
        Assert.Contains("X:\\anh", text);
        Assert.Contains("phần còn lại vẫn đẩy", text);

        var clean = Modules.Harvest.HarvestViewModel.BuildConfirmText(new MediaPushPreview(3, 2, 1, 1000, 2000), null, new MediaPushOptions());
        Assert.DoesNotContain("KHÔNG quét được", clean);
    }

    // ── M9: khe StopPush — lượt cào kết thúc đúng lúc "Dừng đẩy" vừa quyết định ──────────────────────────────────────

    [Fact]
    public async Task M9_StopPush_LuotCaoKetThucTrongKheGiuaQuyetDinhVaHuyToken_MoVongMoi_KhongGhiNoChoVongSapChet()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 3;                                                  // còn video nền → vòng ĐẦU chờ giữa hai lượt
        var waiting = new TaskCompletionSource();
        rt.AutoPushDelay = (_, ct) => { waiting.TrySetResult(); return Task.Delay(Timeout.Infinite, ct); };
        var first = rt.StartAutoPush(true, false, false)!;
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(rt.MediaPusher.IsRunning);
        Assert.True(rt.AutoPushActive);

        Task? second = null;
        rt.PendingVideoItems = () => 0;                                                  // vòng mới chạy đúng một lượt rồi xong
        AddImages(2, 2);                                                                 // lượt cào mới vừa kết thúc, SP mới
        port.Gate = new TaskCompletionSource();                                          // lượt của vòng MỚI đứng ở bước hỏi Hub thiếu gì (đã bắt đầu chạy)
        rt.StopPushWindowForTest = () =>                                                 // đúng KHE: "Dừng đẩy" đã quyết định, token vòng cũ CHƯA bị huỷ
        {
            second = rt.StartAutoPush(true, false, false);
            for (var spin = 0; second is not null && !rt.MediaPusher.IsRunning && spin < 2000; spin++) Thread.Sleep(5);   // đợi lượt của vòng mới thực sự chạy trước khi StopPush làm nốt phần còn lại
        };

        rt.StopPush();

        Assert.NotNull(second);                                                          // không được ghi nợ cho vòng sắp chết (nợ đó bị vứt khi vòng bị huỷ)
        port.Gate.SetResult();
        await second!.WaitAsync(TimeSpan.FromSeconds(30));
        await first.WaitAsync(TimeSpan.FromSeconds(30));                                 // vòng cũ thoát nhờ huỷ token
        Assert.Contains(Id(2), port.Puts);                                               // SP của lượt cào mới ĐƯỢC đẩy — và lượt của vòng mới không bị "Dừng đẩy" huỷ nhầm
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task V6a2_VongCuThoatSauKhiVongMoiDaMo_KhongXoaNoCuaVongMoi()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        var entered = new TaskCompletionSource();
        var proceed = new ManualResetEventSlim();
        var calls = 0;
        rt.AutoPushStillEnabled = () =>
        {
            if (Interlocked.Increment(ref calls) == 1) { entered.TrySetResult(); proceed.Wait(TimeSpan.FromSeconds(30)); }   // chỉ vòng ĐẦU bị giữ ở bước thoát
            return true;
        };
        rt.PendingVideoItems = () => 0;
        var first = rt.StartAutoPush(true, false, false)!;
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));                          // vòng đầu đã đẩy xong, đang ở bước thoát (TryFinishLoop)

        rt.StopPush();                                                                   // "Dừng đẩy": vòng đầu đang thoát nhưng CHƯA tắt hẳn
        port.Gate = new TaskCompletionSource();                                          // lượt của vòng MỚI sẽ đứng ở bước hỏi Hub thiếu gì
        AddImages(2, 2);
        var second = rt.StartAutoPush(true, false, false);                               // lượt cào mới → mở vòng MỚI
        Assert.NotNull(second);
        while (!rt.MediaPusher.IsRunning) await Task.Delay(5);
        AddImages(3, 3);
        Assert.Null(rt.StartAutoPush(true, false, false));                               // lượt cào nữa trong lúc vòng mới đang chạy → ghi NỢ cho vòng mới

        proceed.Set();                                                                   // BÂY GIỜ vòng cũ mới thoát: nó không được xoá nợ của vòng mới
        await first.WaitAsync(TimeSpan.FromSeconds(30));
        port.Gate.SetResult();
        await second!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Contains(Id(3), port.Puts);                                               // nợ vẫn còn → vòng mới chạy bù, đẩy SP của lượt cào thứ ba
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task W11_StopPush_XoaNoTrongCungKhoaQuyetDinh_VongCuDangThoatKhongChayBuThemLuotNaoTrongKhe()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        var entered = new TaskCompletionSource();
        var proceed = new ManualResetEventSlim();
        var calls = 0;
        rt.AutoPushStillEnabled = () =>
        {
            if (Interlocked.Increment(ref calls) == 1) { entered.TrySetResult(); proceed.Wait(TimeSpan.FromSeconds(30)); }   // vòng ĐẦU bị giữ ở bước thoát (TryFinishLoop)
            return true;
        };
        rt.PendingVideoItems = () => 0;
        var first = rt.StartAutoPush(true, false, false)!;
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Null(rt.StartAutoPush(true, false, false));                               // lượt cào kết thúc lúc vòng còn đang thoát → ghi NỢ
        AddImages(3, 3);                                                                 // SP của lượt cào đó: chỉ một lượt chạy bù mới đẩy nó
        // Trong KHE sau khi "Dừng đẩy" đã quyết định nhưng token vòng chưa bị huỷ: cho vòng cũ thoát. Nợ đã bị xoá cùng lệnh dừng → nó phải thoát luôn, KHÔNG chạy bù.
        rt.StopPushWindowForTest = () =>
        {
            proceed.Set();
            for (var spin = 0; !first.IsCompleted && spin < 1000; spin++) Thread.Sleep(5);
        };

        rt.StopPush();
        await first.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.DoesNotContain(Id(3), port.Puts);                                         // "Dừng đẩy" xoá luôn lượt nợ
        Assert.Contains(Id(1), port.Puts);
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }
}
