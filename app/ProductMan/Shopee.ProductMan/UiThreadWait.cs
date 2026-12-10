using System.Windows.Threading;

namespace Shopee.Upload;

/// <summary>
/// Chờ một việc async xong CÓ HẠN mà KHÔNG làm UI thread đứng hình / kẹt. Cách cũ <c>Task.Run(work).Wait(cap)</c> trên UI thread kẹt đủ cả hạn khi việc đó
/// chờ một lượt đang chạy mà continuation của lượt ấy cần quay về UI thread (lượt xuất của Product Man bắt đầu trên UI, <c>await</c> không
/// <c>ConfigureAwait(false)</c>) — nên bước dọn (<c>UploadStore.DisposeAsync</c>…) không bao giờ chạy kịp. Ở đây việc chạy trên thread-pool còn UI thread
/// BƠM tin nhắn (một <see cref="DispatcherFrame"/>) tới khi xong hoặc hết hạn → continuation về UI được xử lý, không kẹt.
/// </summary>
internal static class UiThreadWait
{
    /// <returns>true nếu <paramref name="work"/> xong (kể cả ném) trong hạn.</returns>
    public static bool Run(Func<Task> work, TimeSpan cap, Dispatcher dispatcher)
    {
        var task = Task.Run(work);
        if (!dispatcher.CheckAccess())
        {
            try { return task.Wait(cap); }
            catch { return true; }   // việc ném = đã cố hết sức, không phải treo
        }

        var frame = new DispatcherFrame();
        void Stop() { try { dispatcher.BeginInvoke(() => frame.Continue = false); } catch { frame.Continue = false; } }
        _ = task.ContinueWith(_ => Stop(), TaskScheduler.Default);
        using var cts = new CancellationTokenSource();
        _ = Task.Delay(cap, cts.Token).ContinueWith(t => { if (!t.IsCanceled) Stop(); }, TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        cts.Cancel();
        return task.IsCompleted;
    }
}
