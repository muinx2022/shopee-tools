using Shopee.Core.Harvest;
using Shopee.Workspace.Infrastructure;

namespace Shopee.Workspace.Tests;

// Vòng sửa 4 (plan 2026-12-01-harvest-day-media-len-hub.md, mục 10), phần vòng tự đẩy: M16 (khe kép "Dừng đẩy" + vòng mới + lượt cào kết thúc làm vòng CŨ ăn nợ của vòng MỚI).
// Dùng chung đồ giả của HarvestMediaPushTests (cổng Hub giả, thư mục tạm; không đụng %APPDATA% thật).
public sealed partial class HarvestMediaPushTests
{
    [Fact]
    public async Task M16_VongCuVuaQuaKiemHuyThiVongMoiMo_VongCuThoat_KhongXoaHayAnNoCuaVongMoi()
    {
        var port = new FakePort();
        var rt = NewRuntime(port);
        AddImages(1, 1);
        rt.PendingVideoItems = () => 0;
        var atHook = new TaskCompletionSource();
        using var release = new ManualResetEventSlim();
        var hookCalls = 0;
        rt.LoopAfterCancelCheckForTest = () =>
        {
            if (Interlocked.Increment(ref hookCalls) == 1) { atHook.TrySetResult(); release.Wait(TimeSpan.FromSeconds(30)); }   // chỉ vòng ĐẦU bị giữ
        };
        var first = rt.StartAutoPush(true, false, false)!;
        await atHook.Task.WaitAsync(TimeSpan.FromSeconds(20));                           // vòng cũ ĐÃ qua kiểm huỷ (token chưa bị huỷ), chưa kịp xoá nợ

        port.Gate = new TaskCompletionSource();                                          // lượt của vòng MỚI đứng ở bước hỏi Hub thiếu gì
        AddImages(2, 2);
        Task? second = null;
        rt.StopPushWindowForTest = () =>                                                 // KHE: "Dừng đẩy" đã quyết định, token vòng cũ CHƯA bị huỷ
        {
            second = rt.StartAutoPush(true, false, false);                               // lượt cào kết thúc → mở vòng MỚI
            for (var spin = 0; spin < 2000 && rt.MediaPusher.Progress.Phase != "ảnh"; spin++) Thread.Sleep(5);   // lượt của vòng mới đã quét xong, đứng ở bước hỏi Hub
            AddImages(3, 3);                                                             // lượt cào NỮA kết thúc → ghi NỢ cho vòng mới (chỉ lượt chạy bù mới đẩy SP này)
            Assert.Null(rt.StartAutoPush(true, false, false));
            release.Set();                                                               // BÂY GIỜ vòng cũ chạy tiếp: nó không được xoá nợ của vòng mới
            for (var spin = 0; spin < 400 && !first.IsCompleted; spin++) Thread.Sleep(5);
        };

        rt.StopPush();
        Assert.NotNull(second);
        port.Gate.SetResult();
        await second!.WaitAsync(TimeSpan.FromSeconds(30));
        await first.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Contains(Id(2), port.Puts);                                               // SP của lượt cào mở vòng mới được đẩy
        Assert.Contains(Id(3), port.Puts);                                               // nợ của vòng mới còn nguyên → vòng mới chạy bù và đẩy SP của lượt cào thứ ba
        Assert.False(rt.AutoPushActive);
        await rt.ShutdownAsync(TimeSpan.FromMilliseconds(100));
    }
}
