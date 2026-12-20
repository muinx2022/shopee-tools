using Shopee.Core.Coordination;
using Shopee.Core.Harvest;

namespace Shopee.Workspace.Infrastructure;

/// <summary>
/// Kho lưu cục bộ + worker đẩy Hub của app Harvest, sống suốt process (một outbox <c>harvest-outbox.db</c> / một worker —
/// chặn 2 bản exe bằng <see cref="HarvestSingleInstance"/>). <see cref="Sink"/> là thứ đưa cho engine: lưu vào outbox rồi
/// đánh thức worker + báo UI làm mới bộ đếm. Chỉ app Harvest dựng (<see cref="Start"/>); vai trò khác <see cref="Current"/> = null.
/// </summary>
public sealed class HarvestRuntime
{
    /// <summary>Thời gian tối đa đẩy nốt khi đóng app — đóng app không được treo vì Hub chậm/sập (dữ liệu còn lại vẫn nằm
    /// bền trong outbox, lần mở sau đẩy tiếp).</summary>
    public static readonly TimeSpan ShutdownFlushTimeout = TimeSpan.FromSeconds(8);

    public static HarvestRuntime? Current { get; private set; }

    /// <summary>Chỉ cho test: gắn / gỡ runtime hiện hành (app thật gắn qua <see cref="Start"/>).</summary>
    internal static void SetCurrentForTest(HarvestRuntime? runtime) => Current = runtime;

    public HarvestOutbox Outbox { get; }
    public HarvestOutboxWorker Worker { get; }

    /// <summary>Sink đưa cho engine (<c>HarvestRunOptions.Sink</c>): outbox + Nudge sau mỗi lần lưu xong.</summary>
    public IHarvestSink Sink { get; }

    /// <summary>GĐ7 — sink của luồng "extension tự đẩy Hub": chỉ ghi <c>done</c> khi extension báo Hub đã nhận; outbox không nhận
    /// mục mới (worker vẫn đẩy nốt mục cũ).</summary>
    public IHarvestSink ExtensionSink { get; }

    /// <summary>GĐ7 — URL / token / mã máy Hub app đang dùng, truyền cho extension (null = chưa nối Hub).</summary>
    public Func<HarvestHubAccess?> HubAccess { get; }

    /// <summary>GĐ8 — lưu ảnh gốc + video của SP đã cào về ổ máy cào (không đẩy Hub): hàng đợi bền, lượt ảnh trong khoảng nghỉ, worker
    /// tải video nền, cảnh báo ổ đầy. Số liệu cộng dồn ở <see cref="HarvestMediaService.Progress"/>; đổi → bắn <see cref="StatsChanged"/>.</summary>
    public HarvestMediaService Media { get; }

    /// <summary>Đẩy ảnh + video đã lưu trên ổ lên Hub (nút "Đẩy media lên Hub" + tự đẩy khi cào xong). Một lượt tại một thời điểm; sổ đẩy
    /// <c>media-push.json</c> nằm cạnh <c>media-queue.json</c>. Số liệu: <see cref="MediaHubPusher.Progress"/>; đổi → bắn <see cref="StatsChanged"/>.</summary>
    public MediaHubPusher MediaPusher { get; }

    /// <summary>Video nền còn đang tải: sau khi tự đẩy xong mà còn thì chờ chừng này rồi đẩy tiếp (tối đa <see cref="AutoPushMaxWait"/>, tính từ lúc lượt ĐẦU xong).</summary>
    public static readonly TimeSpan AutoPushRepeatEvery = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan AutoPushMaxWait = TimeSpan.FromMinutes(30);
    /// <summary>Tự đẩy gặp "mất kết nối": chờ chừng này rồi tự thử lại, tối đa <see cref="AutoPushNetRetries"/> lần (401 / 403 / 507 thì KHÔNG tự thử lại — phải người sửa).</summary>
    public static readonly TimeSpan AutoPushNetRetryEvery = TimeSpan.FromMinutes(5);
    public const int AutoPushNetRetries = 6;
    /// <summary>Đóng app: chờ lượt đẩy dừng tối đa chừng này (song song với các phần chờ khác khi đóng — không kéo dài thời gian đóng đang có).</summary>
    public static readonly TimeSpan MediaPushShutdownWait = TimeSpan.FromSeconds(2);

    // Test thay được: số video nền còn chờ, đồng hồ, nghỉ giữa hai lượt tự đẩy, ô "Tự đẩy khi cào xong" còn bật không (đọc lại trước MỖI lượt thêm).
    internal Func<int> PendingVideoItems { get; set; }
    internal Func<DateTimeOffset> AutoPushClock { get; set; } = () => DateTimeOffset.UtcNow;
    internal Func<TimeSpan, CancellationToken, Task> AutoPushDelay { get; set; } = (d, ct) => Task.Delay(d, ct);
    internal Func<bool> AutoPushStillEnabled { get; set; } = () => true;

    private readonly object _autoLock = new();
    private readonly CancellationTokenSource _autoCts = new();
    private Task _autoTask = Task.CompletedTask;
    private readonly Func<IMediaHubPort?> _mediaPort;
    private bool _loopActive;
    private bool _debt;
    private CancellationTokenSource? _loopCts;
    /// <summary>"Dừng đẩy" đã quyết định dừng vòng HIỆN TẠI (đặt trong CÙNG khoá với việc đọc <see cref="_loopCts"/>) nhưng token của nó có thể chưa kịp bị huỷ: lượt cào kết thúc trong khoảng hở đó phải mở vòng MỚI, không ghi nợ cho vòng sắp chết.</summary>
    private bool _loopStopping;
    /// <summary>CHỈ cho test: chạy ngay sau khi <see cref="StopPush"/> đã quyết định (nhả khoá) và TRƯỚC khi huỷ token vòng — dựng khoảng hở mà lượt cào kết thúc có thể lọt vào.</summary>
    internal Action? StopPushWindowForTest { get; set; }
    /// <summary>CHỈ cho test: chạy (cùng luồng của vòng) ngay SAU khi vòng qua kiểm huỷ ở đầu mỗi lượt và TRƯỚC khi xoá nợ — dựng khe "vòng cũ vừa qua kiểm huỷ thì vòng mới mở".</summary>
    internal Action? LoopAfterCancelCheckForTest { get; set; }

    /// <summary>Lượt cào kết thúc có được tự đẩy media không: ô "Tự đẩy khi cào xong" bật, KẾT THÚC TỰ NHIÊN (không phải bấm Dừng, không phải lỗi
    /// hạ tầng toàn cục — key proxy chết / chỗ lưu hỏng).</summary>
    public static bool ShouldAutoPush(bool enabled, bool cancelled, bool jobFatal) => enabled && !cancelled && !jobFatal;

    /// <summary>Vòng tự đẩy đang chạy / đang chờ (giữa hai lượt, hoặc chờ mạng): nút "Dừng đẩy" phải sáng cả lúc này.</summary>
    public bool AutoPushActive { get { lock (_autoLock) return _loopActive; } }

    /// <summary>Lượt cào vừa kết thúc: đủ điều kiện (<see cref="ShouldAutoPush"/>) thì tự đẩy chế độ "chưa đẩy" CHẠY NỀN — không chặn giao diện, không chặn lượt
    /// cào sau, KHÔNG bị huỷ khi bấm Chạy / Dừng cào. Lỗi chỉ ghi log + dòng trạng thái (<see cref="MediaHubPusher.Progress"/>), không hộp thoại.
    /// <para>Đã có một vòng tự đẩy đang chạy (hoặc đang chờ) → GHI NỢ một lượt (vòng đó chạy bù khi xong, không bao giờ vứt) và trả null. Bộ đẩy đang bận lượt BẤM TAY → vòng mới chờ tay xong rồi chạy.</para>
    /// <para>Vòng: lấy số video nền còn chờ TRƯỚC khi quét; còn video → chờ <see cref="AutoPushRepeatEvery"/> rồi đẩy tiếp (tối đa <see cref="AutoPushMaxWait"/> kể từ lúc lượt đầu xong); lượt quét khi
    /// số chờ đã về 0 là lượt cuối. Mất kết nối → tự thử lại sau <see cref="AutoPushNetRetryEvery"/>, tối đa <see cref="AutoPushNetRetries"/> lần.</para>
    /// Trả Task của vòng tự đẩy; null = không đủ điều kiện hoặc đã ghi nợ.</summary>
    public Task? StartAutoPush(bool enabled, bool cancelled, bool jobFatal)
    {
        if (!ShouldAutoPush(enabled, cancelled, jobFatal)) return null;
        Task task;
        lock (_autoLock)
        {
            if (_autoCts.IsCancellationRequested) return null;   // đang đóng app
            // Vòng đang chạy và CHƯA bị bảo dừng → ghi nợ cho nó. Vòng đã bị "Dừng đẩy" nhưng chưa tắt hẳn (đang thoát) sẽ không bao giờ đọc nợ: lượt cào mới này mở vòng MỚI, không được mất.
            if (_loopActive && !_loopStopping && _loopCts is { IsCancellationRequested: false }) { _debt = true; return null; }
            _loopActive = true;
            _loopStopping = false;
            _debt = false;
            var cts = _loopCts = CancellationTokenSource.CreateLinkedTokenSource(_autoCts.Token);
            task = _autoTask = Task.Run(() => AutoPushLoopAsync(cts));
        }
        RaiseStatsChanged();
        return task;
    }

    /// <summary>Nút "Dừng đẩy": dừng lượt đang chạy VÀ cả vòng tự đẩy (kể cả lúc nó đang chờ giữa hai lượt / chờ mạng), xoá luôn lượt nợ.</summary>
    public void StopPush()
    {
        // Huỷ lượt đang chạy (bấm tay hoặc của vòng) TRƯỚC; rồi QUYẾT ĐỊNH dừng vòng trong một khoá (xoá nợ + đánh dấu "đang dừng" + lấy token). Lượt cào kết thúc SAU khoá này thấy cờ và mở vòng
        // mới (không ghi nợ cho vòng sắp chết); lượt cào xong TRƯỚC khoá thì nợ bị xoá cùng lệnh dừng. Huỷ token ngoài khoá (callback huỷ không được chạy dưới khoá).
        MediaPusher.Cancel();
        CancellationTokenSource? cts;
        lock (_autoLock)
        {
            _debt = false;
            cts = _loopCts;
            if (cts is not null) _loopStopping = true;
        }
        StopPushWindowForTest?.Invoke();
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task AutoPushLoopAsync(CancellationTokenSource loopCts)
    {
        var ct = loopCts.Token;
        try
        {
            DateTimeOffset? firstDone = null;
            var netRetries = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                LoopAfterCancelCheckForTest?.Invoke();
                lock (_autoLock)
                {
                    // Nợ GẮN VỚI VÒNG SỞ HỮU: "Dừng đẩy" + lượt cào kết thúc trong khe có thể đã mở vòng MỚI (nợ, cờ của nó) trong khi vòng này vừa qua kiểm huỷ nhưng chưa bị huỷ — vòng bị thay phải thoát,
                    // không được xoá nợ của vòng mới.
                    if (!ReferenceEquals(_loopCts, loopCts)) return;
                    _debt = false;                           // nợ tính từ đây: lượt cào nào kết thúc SAU lúc này thì lượt quét kế tiếp phải thấy
                }
                var pending = PendingVideoItems();           // lấy TRƯỚC khi quét: video xong trong lúc quét / đẩy thì lượt kế còn bắt được
                var result = await MediaPusher.RunAsync(new MediaPushOptions(MediaPushMode.ChuaDay), ct).ConfigureAwait(false);

                if (result.Outcome == MediaPushOutcome.AlreadyRunning)
                {
                    // Đang có lượt BẤM TAY (có thể lọc theo sheet): đợi nó xong rồi quét lại phần chưa đẩy — không vứt lượt tự đẩy.
                    while (!await MediaPusher.WaitIdleAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false)) { }
                    continue;
                }
                if (result.Outcome == MediaPushOutcome.NotConnected) Log?.Invoke("Media → Hub: tự đẩy bị bỏ qua — chưa nối Hub.");

                bool again;
                if (result.Outcome == MediaPushOutcome.ConnectionLost)
                {
                    if (netRetries >= AutoPushNetRetries)
                    {
                        Log?.Invoke($"Media → Hub: mất kết nối, đã tự thử lại {AutoPushNetRetries} lần — dừng; bấm \"Đẩy media lên Hub\" khi mạng ổn.");
                        again = false;
                    }
                    else
                    {
                        netRetries++;
                        Log?.Invoke($"Media → Hub: mất kết nối — tự thử lại sau {AutoPushNetRetryEvery.TotalMinutes:0} phút (lần {netRetries}/{AutoPushNetRetries}).");
                        await AutoPushDelay(AutoPushNetRetryEvery, ct).ConfigureAwait(false);
                        again = AutoPushStillEnabled();
                    }
                }
                else if (result.Outcome != MediaPushOutcome.Completed)
                {
                    again = false;   // huỷ / sai token / chưa nối Hub / lỗi quét: người phải làm gì đó — không tự thử lại
                }
                else
                {
                    netRetries = 0;
                    firstDone ??= AutoPushClock();
                    bool debt;
                    lock (_autoLock) debt = _debt;
                    if (debt) again = AutoPushStillEnabled();   // có lượt cào kết thúc trong lúc đẩy: chạy bù ngay
                    else if (pending <= 0 || AutoPushClock() - firstDone.Value >= AutoPushMaxWait) again = false;   // pending == 0 lúc quét: lượt này đã là lượt cuối
                    else
                    {
                        await AutoPushDelay(AutoPushRepeatEvery, ct).ConfigureAwait(false);
                        again = AutoPushClock() - firstDone.Value < AutoPushMaxWait && AutoPushStillEnabled();   // bỏ tick giữa chừng → không chạy thêm lượt nào
                    }
                }
                if (again) continue;
                if (TryFinishLoop(loopCts)) return;           // còn nợ (cào xong ngay lúc này) thì quay lại
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            try { Log?.Invoke($"Media → Hub: tự đẩy lỗi ({ex.GetType().Name})."); } catch { }
        }
        finally
        {
            lock (_autoLock)
            {
                if (ReferenceEquals(_loopCts, loopCts)) { _loopActive = false; _loopCts = null; _loopStopping = false; }
            }
            try { loopCts.Dispose(); } catch { }
            RaiseStatsChanged();
        }
    }

    /// <summary>Kết thúc vòng nếu không còn nợ (kiểm + đặt cờ trong CÙNG một khoá: lượt cào kết thúc ngay lúc này hoặc ghi nợ trước khoá, hoặc thấy vòng đã tắt và tự khởi động vòng mới).</summary>
    private bool TryFinishLoop(CancellationTokenSource loopCts)
    {
        var enabled = AutoPushStillEnabled();
        lock (_autoLock)
        {
            // Vòng đang bị "Dừng đẩy" không còn nợ để đọc: StopPush xoá nợ + đặt cờ dừng trong CÙNG một khoá, và lượt cào sau đó mở vòng mới thay vì ghi nợ (xem StartAutoPush).
            if (_debt && enabled && !loopCts.IsCancellationRequested) return false;
            // Vòng đã bị thay bằng vòng mới (sau "Dừng đẩy") thì nợ + cờ là của vòng mới — không đụng.
            if (ReferenceEquals(_loopCts, loopCts)) { _debt = false; _loopActive = false; _loopCts = null; _loopStopping = false; }
            return true;
        }
    }

    /// <summary>Dung lượng Hub (ổ đĩa + kho ảnh gốc) cho dòng "Hub trống X GB · kho ảnh Y/Z GB" và hộp xác nhận. null = chưa nối Hub / không đọc được. Không ném.</summary>
    public async Task<SourceImageStatsResponse?> GetHubSpaceAsync(CancellationToken ct = default)
    {
        try
        {
            if (_mediaPort() is not { } port) return null;
            return await port.StatsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>Số liệu có thể đã đổi (lưu mới / đẩy xong / lỗi / requeue) — UI gọi lại <see cref="GetStatsAsync"/>. Bắn từ
    /// luồng nền.</summary>
    public event Action? StatsChanged;

    /// <summary>Kênh log của worker/outbox (UI gán vào log tab). null → bỏ.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Hỏi Hub SP nào đã có dữ liệu còn hạn (<see cref="HubClient.GetHarvestedKnownAsync"/>). Chưa nối Hub → ném (caller
    /// coi là "không hỏi được", chỉ dựa vào tập đã xong cục bộ). Test thay được.</summary>
    public HarvestKnownQuery KnownQuery { get; internal set; }

    internal HarvestRuntime(string dbPath, Func<HubClient?> client, Func<HarvestHubAccess?>? hubAccess = null,
        Func<LocalMediaSettings>? mediaSettings = null, Func<IMediaHubPort?>? mediaPort = null, Func<int, CancellationToken, Task>? mediaRetryDelay = null)
    {
        HubAccess = hubAccess ?? CoordinationRuntime.HarvestHubAccess;
        KnownQuery = async (ids, maxAgeDays, ct) =>
            await (client() ?? throw new InvalidOperationException("chưa nối Hub")).GetHarvestedKnownAsync(ids, maxAgeDays, ct)
                .ConfigureAwait(false);
        Outbox = new HarvestOutbox(dbPath, log: m => Log?.Invoke(m));
        Worker = new HarvestOutboxWorker(Outbox, client, log: m => Log?.Invoke(m));
        Worker.Changed += RaiseStatsChanged;
        Sink = new NudgingHarvestSink(Outbox, () =>
        {
            Worker.Nudge();
            RaiseStatsChanged();
        });
        ExtensionSink = new ExtensionPushedHarvestSink(Outbox, HubAccess, RaiseStatsChanged);
        // Hàng đợi ảnh / video nằm cạnh outbox (cùng thư mục "harvest") nên test dựng runtime ở thư mục tạm không đụng dữ liệu thật.
        var harvestDir = Path.GetDirectoryName(Path.GetFullPath(dbPath)) ?? ".";
        Media = new HarvestMediaService(mediaSettings, queuePath: Path.Combine(harvestDir, "media-queue.json"),
            log: m => Log?.Invoke(m));
        Media.Progress.Changed += RaiseStatsChanged;
        PendingVideoItems = () => Media.PendingVideoItems;
        // Cổng đẩy media: client Hub đọc mỗi lần dùng (Hub nối sau vẫn được). Sổ đẩy nằm cạnh hàng đợi media.
        _mediaPort = mediaPort ?? (() => client() is { } c ? new HubMediaPort(c) : null);
        MediaPusher = new MediaHubPusher(mediaSettings ?? (() => LocalMediaSettingsStore.Shared.Load()), _mediaPort,
            Path.Combine(harvestDir, "media-push.json"), m => Log?.Invoke(m), retryDelay: mediaRetryDelay, busy: () => Media.BusyItems());
        MediaPusher.Changed += RaiseStatsChanged;
    }

    /// <summary>Dựng outbox tại đường dẫn mặc định + chạy worker nền. Gọi MỘT lần lúc khởi động app Harvest, sau khi
    /// điều phối Hub đã init (worker đọc <see cref="CoordinationRuntime.Client"/> mỗi lần gửi nên Hub nối sau vẫn được).</summary>
    public static HarvestRuntime Start()
    {
        var rt = new HarvestRuntime(HarvestOutbox.DefaultDbPath(), () => CoordinationRuntime.Client);
        rt.Worker.Start();
        Current = rt;
        return rt;
    }

    /// <summary>Gỡ runtime hiện hành và DỪNG worker + vòng nền của nó (khởi động dở bị huỷ — "Thử lại" dựng bản mới, không để hai worker cùng đẩy một outbox). Không ném; chờ tối đa <paramref name="cap"/>.</summary>
    internal static void StopAndClearCurrent(TimeSpan cap)
    {
        var rt = Current;
        Current = null;
        if (rt is null) return;
        try { Task.Run(() => rt.ShutdownAsync(TimeSpan.FromMilliseconds(500))).Wait(cap); } catch { /* đang huỷ khởi động */ }
    }

    public Task<HarvestOutboxStats> GetStatsAsync() => Worker.GetStatsAsync();

    public Task<int> RequeueFailedAsync() => Worker.RequeueFailedAsync();

    /// <summary>Vừa nối lại Hub (lưu cấu hình Hub): worker bỏ mốc lùi dần "chưa kết nối" và đẩy ngay.</summary>
    public Task OnHubReconnectedAsync() => Worker.ResetBackoffAsync();

    /// <summary>Dòng "Hub: đã nhận P · chờ đẩy Q · lỗi R" + dòng ảnh / video trên máy cho bảng tổng kết cuối khối (engine tự giới hạn
    /// thời gian chờ).</summary>
    public async Task<string?> HubStatusLineAsync(CancellationToken cancellationToken)
    {
        var st = await GetStatsAsync().ConfigureAwait(false);
        // GĐ7: gồm cả SP extension tự đẩy. GĐ8: thêm dòng ảnh / video đã lưu trên máy.
        return HarvestOverlayText.HubLine(st.HubReceivedTotal, st.Pending, st.Failed) + "\n" + Media.Progress.Snapshot().Line();
    }

    /// <summary>Đóng app: dừng vòng nền rồi đẩy nốt trong <paramref name="flushTimeout"/>. Trả true nếu hàng chờ đã rỗng.</summary>
    public async Task<bool> ShutdownAsync(TimeSpan flushTimeout)
    {
        // Lượt đẩy media (tự đẩy + bấm tay): huỷ rồi chờ tối đa 2 giây — phần đã xong nằm trong sổ đẩy. Chờ SONG SONG với dừng worker / video nền / đẩy nốt outbox
        // (không cộng dồn vào 12 giây chung của App.xaml.cs): đóng app không bị kéo dài thêm.
        try { _autoCts.Cancel(); } catch { }
        MediaPusher.Cancel();
        return await RunShutdownStepsAsync(
            () => Task.WhenAny(Task.WhenAll(MediaPusher.WaitIdleAsync(MediaPushShutdownWait), _autoTask), Task.Delay(MediaPushShutdownWait)),
            () => Media.StopVideoWorkerAsync(TimeSpan.FromSeconds(2)),   // việc dở nằm bền trong media-queue.json
            async () =>
            {
                await Worker.StopAsync().ConfigureAwait(false);
                return await Worker.FlushAsync(flushTimeout).ConfigureAwait(false);
            }).ConfigureAwait(false);
    }

    /// <summary>Ba việc khi đóng app chạy SONG SONG (bắt đầu cùng lúc, chờ cả ba): chờ bộ đẩy media, dừng video nền, đẩy nốt outbox — thời gian đóng là việc LÂU NHẤT chứ không phải tổng. Trả kết quả của
    /// <paramref name="outboxStep"/> (true = hàng chờ rỗng). Tách ra để test kiểm đúng tính song song.</summary>
    internal static async Task<bool> RunShutdownStepsAsync(Func<Task> pushStep, Func<Task> videoStep, Func<Task<bool>> outboxStep)
    {
        var push = pushStep();
        var video = videoStep();
        var outbox = Task.Run(outboxStep);
        await Task.WhenAll(push, video, outbox).ConfigureAwait(false);
        return await outbox.ConfigureAwait(false);
    }

    private void RaiseStatsChanged()
    {
        try { StatsChanged?.Invoke(); } catch { }
    }
}
