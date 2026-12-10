using System.Windows.Threading;

namespace Shopee.Workspace.Infrastructure;

/// <summary>
/// Chờ một việc async xong CÓ HẠN mà KHÔNG làm UI thread đứng hình / kẹt (cùng cơ chế với Product Man): UI thread BƠM tin nhắn
/// (<see cref="DispatcherFrame"/>) tới khi xong hoặc hết hạn → continuation cần quay về UI vẫn chạy được.
/// </summary>
internal static class UiThreadWait
{
    /// <summary>Chạy <paramref name="work"/> trên thread-pool (việc KHÔNG đụng ViewModel / UI). true nếu xong (kể cả ném) trong hạn.</summary>
    public static bool Run(Func<Task> work, TimeSpan cap, Dispatcher dispatcher) => Pump(Task.Run(work), cap, dispatcher);

    /// <summary>Chạy <paramref name="work"/> NGAY trên luồng gọi (UI thread — việc đụng ViewModel) rồi bơm tin nhắn chờ xong có hạn.</summary>
    public static bool RunOnCaller(Func<Task> work, TimeSpan cap, Dispatcher dispatcher)
    {
        Task task;
        try { task = work(); }
        catch { return true; }
        return Pump(task, cap, dispatcher);
    }

    private static bool Pump(Task task, TimeSpan cap, Dispatcher dispatcher)
    {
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
