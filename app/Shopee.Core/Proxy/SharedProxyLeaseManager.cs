using Shopee.Core.MassUpload.Seller;

namespace Shopee.Core.Proxy;

public sealed class SharedProxyLeaseOptions
{
    public TimeSpan LeaseLifetime { get; init; } = TimeSpan.FromMinutes(30);
    public TimeSpan ConservativeCurrentLifetime { get; init; } = TimeSpan.FromMinutes(24);
    public TimeSpan RenewLeadTime { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan MonitorInterval { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan WaitBuffer { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxWait { get; init; } = TimeSpan.FromMinutes(10);
    public int MaxNewAttempts { get; init; } = 3;
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);
}

public sealed record SharedProxyAcquireResult(
    bool Ok,
    int SlotIndex,
    ProxyLease? Lease,
    string? Summary,
    string? Error);

/// <summary>
/// Quản lý vòng đời 30 phút của các slot proxy dùng chung (static + KiotProxy),
/// xoay vòng lần lượt cho từng shop, tự động renew ngầm trước khi hết hạn (~phút 27)
/// và renew phản ứng khi tunnel bị rớt sớm (khử trùng lặp theo từng key).
/// </summary>
public sealed class SharedProxyLeaseManager : IDisposable
{
    private sealed class SlotState
    {
        public required int Index { get; init; }
        public required SharedProxyEntryKind Kind { get; init; }
        public string? KiotKey { get; init; }
        public string? KiotTail { get; init; }
        public readonly SemaphoreSlim Gate = new(1, 1);
        public ProxyLease? CurrentLease;
        public DateTimeOffset ExpiresAt;
        public DateTimeOffset? NextChangeAtServer;
        public TimeSpan ServerClockOffset;
        public bool IsDead;
        public string? LastError;
    }

    private readonly List<SlotState> _slots = [];
    private readonly string _region;
    private readonly ProxyScheme _scheme;
    private readonly SellerKiotApi _kiotApi;
    private readonly bool _ownsHttp;
    private readonly HttpClient? _ownedHttp;
    private readonly SharedProxyLeaseOptions _opt;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<string>? _log;

    private readonly object _lifecycleLock = new();
    private int _shopCursor;
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private bool _disposed;

    /// <summary>Phát sau khi một slot Kiot được cập nhật sang endpoint mới (gọi NGOÀI khoá slot).</summary>
    public event Action<int, ProxyLease>? SlotLeaseUpdated;

    public int SlotCount => _slots.Count;

    /// <summary>Danh sách lỗi cú pháp bị bỏ qua khi nạp danh sách slot (nếu có).</summary>
    public IReadOnlyList<string> ParseErrors { get; }

    public SharedProxyLeaseManager(
        SharedProxyConfig config,
        SellerKiotApi? kiotApi = null,
        SharedProxyLeaseOptions? options = null,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _region = SharedProxyConfig.NormalizeRegion(config.Region);
        _scheme = config.DefaultScheme;
        _opt = options ?? new SharedProxyLeaseOptions();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
        _log = log;

        if (kiotApi is not null)
        {
            _kiotApi = kiotApi;
            _ownsHttp = false;
        }
        else
        {
            _ownedHttp = SellerKiotApi.CreateHttpClient();
            _kiotApi = new SellerKiotApi(_ownedHttp);
            _ownsHttp = true;
        }

        var parsed = SharedProxyEntryParser.ParseLines(config.Entries, _scheme);
        ParseErrors = parsed.Errors;

        for (var i = 0; i < parsed.Entries.Count; i++)
        {
            var entry = parsed.Entries[i];
            if (entry.Kind == SharedProxyEntryKind.Static && entry.StaticLease is not null)
            {
                _slots.Add(new SlotState
                {
                    Index = i,
                    Kind = SharedProxyEntryKind.Static,
                    CurrentLease = entry.StaticLease,
                    ExpiresAt = DateTimeOffset.MaxValue,
                });
            }
            else if (entry.Kind == SharedProxyEntryKind.Kiot && !string.IsNullOrEmpty(entry.KiotKey))
            {
                _slots.Add(new SlotState
                {
                    Index = i,
                    Kind = SharedProxyEntryKind.Kiot,
                    KiotKey = entry.KiotKey,
                    KiotTail = SellerAccountStore.Tail(entry.KiotKey),
                });
            }
        }
    }

    private DateTimeOffset Now() => _clock();
    private DateTimeOffset ServerNow(SlotState slot) => _clock() + slot.ServerClockOffset;

    /// <summary>Xoay vòng lần lượt cho từng shop: shop 1 → 0, shop 2 → 1, … Bỏ qua slot chết.</summary>
    public Task<SharedProxyAcquireResult> AcquireNextShopSlotAsync(CancellationToken ct = default)
    {
        if (_slots.Count == 0)
            return Task.FromResult(new SharedProxyAcquireResult(false, -1, null, null, BuildNoSlotsError()));

        var start = Interlocked.Increment(ref _shopCursor) - 1;
        return AcquireFromIndexAsync(start, ct);
    }

    /// <summary>Cấp theo vị trí ưu tiên ban đầu cho profile (1-based), không làm lệch con trỏ xoay vòng shop.</summary>
    public Task<SharedProxyAcquireResult> AcquireInitialProfileSlotAsync(int profileSlot1Based, CancellationToken ct = default)
    {
        if (_slots.Count == 0)
            return Task.FromResult(new SharedProxyAcquireResult(false, -1, null, null, BuildNoSlotsError()));

        var start = Math.Max(1, profileSlot1Based) - 1;
        return AcquireFromIndexAsync(start, ct);
    }

    /// <summary>Tìm proxy dự phòng thuộc slot KHÁC <paramref name="excludedSlotIndex"/> (không thử lại slot vừa lỗi).</summary>
    public async Task<SharedProxyAcquireResult> AcquireFallbackSlotAsync(int excludedSlotIndex, CancellationToken ct = default)
    {
        var count = _slots.Count;
        if (count <= 1)
            return new SharedProxyAcquireResult(false, -1, null, null, "Không có proxy dự phòng khác trong cấu hình.");

        string? lastError = null;
        for (var offset = 1; offset < count; offset++)
        {
            ct.ThrowIfCancellationRequested();
            var idx = ((excludedSlotIndex + offset) % count + count) % count;
            var (ok, lease, err) = await EnsureSlotLeaseCoreAsync(idx, ct).ConfigureAwait(false);
            if (ok && lease is not null)
                return new SharedProxyAcquireResult(true, idx, lease, DescribeSlot(idx, lease), null);

            lastError = err;
        }

        return new SharedProxyAcquireResult(
            false,
            -1,
            null,
            null,
            lastError ?? "Không còn proxy dự phòng nào hoạt động.");
    }

    private async Task<SharedProxyAcquireResult> AcquireFromIndexAsync(int start, CancellationToken ct)
    {
        string? lastError = null;
        var count = _slots.Count;
        for (var offset = 0; offset < count; offset++)
        {
            ct.ThrowIfCancellationRequested();
            var idx = ((start + offset) % count + count) % count;
            var (ok, lease, err) = await EnsureSlotLeaseCoreAsync(idx, ct).ConfigureAwait(false);
            if (ok && lease is not null)
            {
                return new SharedProxyAcquireResult(true, idx, lease, DescribeSlot(idx, lease), null);
            }

            lastError = err;
            if (count > 1)
                _log?.Invoke($"Proxy slot #{idx + 1} lỗi ({err}) — thử proxy kế tiếp.");
        }

        return new SharedProxyAcquireResult(
            false,
            -1,
            null,
            null,
            lastError ?? "Tất cả proxy trong cấu hình đều không hoạt động.");
    }

    /// <summary>Đảm bảo slot <paramref name="slotIndex"/> có lease còn hạn (&gt; RenewLeadTime).</summary>
    public async Task<(bool Ok, ProxyLease? Lease, string? Error)> EnsureSlotLeaseAsync(int slotIndex, CancellationToken ct = default)
        => await EnsureSlotLeaseCoreAsync(slotIndex, ct).ConfigureAwait(false);

    private async Task<(bool Ok, ProxyLease? Lease, string? Error)> EnsureSlotLeaseCoreAsync(int slotIndex, CancellationToken ct)
    {
        if (slotIndex < 0 || slotIndex >= _slots.Count)
            return (false, null, "Chỉ số proxy không hợp lệ.");

        var slot = _slots[slotIndex];
        if (slot.Kind == SharedProxyEntryKind.Static)
            return slot.CurrentLease is not null ? (true, slot.CurrentLease, null) : (false, null, "Proxy tĩnh rỗng.");

        ProxyLease? updatedToNotify = null;
        (bool Ok, ProxyLease? Lease, string? Error) result;

        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (slot.IsDead)
                return (false, null, slot.LastError ?? $"Key Kiot …{slot.KiotTail} đã chết.");

            var now = Now();
            if (slot.CurrentLease is not null)
            {
                if (slot.ExpiresAt - now > _opt.RenewLeadTime)
                    return (true, slot.CurrentLease, null);

                // IP vẫn đang sống (chỉ mới vào vùng proactive <= RenewLeadTime) mà còn vướng cooldown đổi IP:
                // KHÔNG ôm slot.Gate ngủ chờ — trả ngay IP hiện tại để tránh chặn Brave và nhả slot cho lượt quét sau.
                if (now < slot.ExpiresAt && GetCooldownRemaining(slot) > TimeSpan.Zero)
                    return (true, slot.CurrentLease, null);

                var prev = slot.CurrentLease;
                var renew = now < slot.ExpiresAt
                    ? await RenewKiotSlotWithoutSleepLockedAsync(slot, ct).ConfigureAwait(false)
                    : await RenewKiotSlotLockedAsync(slot, ct).ConfigureAwait(false);
                if (renew.Ok && renew.Lease is not null)
                {
                    if (!SameEndpoint(prev, renew.Lease))
                        updatedToNotify = renew.Lease;
                    result = (true, renew.Lease, null);
                }
                else if (!slot.IsDead && Now() < slot.ExpiresAt && slot.CurrentLease is not null)
                {
                    _log?.Invoke($"Kiot …{slot.KiotTail}: renew tạm lỗi ({renew.Error}), tạm giữ IP cũ còn hạn {(slot.ExpiresAt - Now()).TotalSeconds:0}s.");
                    result = (true, slot.CurrentLease, null);
                }
                else
                {
                    result = (false, null, renew.Error);
                }
            }
            else
            {
                var init = await ActivateKiotSlotLockedAsync(slot, ct).ConfigureAwait(false);
                if (init.Ok && init.Lease is not null)
                {
                    updatedToNotify = init.Lease;
                    result = (true, init.Lease, null);
                }
                else
                {
                    result = (false, null, init.Error);
                }
            }
        }
        finally
        {
            slot.Gate.Release();
        }

        if (updatedToNotify is not null)
            RaiseSlotLeaseUpdated(slotIndex, updatedToNotify);

        return result;
    }

    private async Task<(bool Ok, ProxyLease? Lease, string? Error)> ActivateKiotSlotLockedAsync(SlotState slot, CancellationToken ct)
    {
        var cur = await _kiotApi.CurrentAsync(slot.KiotKey!, ct).ConfigureAwait(false);
        TrackServerTime(slot, cur);

        if (cur.IsKeyDead)
        {
            MarkDead(slot, $"Key Kiot …{slot.KiotTail} chết: {cur.Describe()}");
            return (false, null, slot.LastError);
        }

        if (cur.Ok && cur.Data is not null)
        {
            RememberNextChange(slot, cur.Data);
            var (lease, leaseErr) = TryBuildLease(slot, cur.Data);
            if (lease is not null)
            {
                var now = Now();
                if (cur.Data.TtlSeconds is int ttl and > 0)
                {
                    var expiresAt = now + TimeSpan.FromSeconds(ttl);
                    if (expiresAt - now > _opt.RenewLeadTime)
                    {
                        slot.CurrentLease = lease;
                        slot.ExpiresAt = expiresAt;
                        slot.LastError = null;
                        return (true, lease, null);
                    }
                    _log?.Invoke($"Kiot …{slot.KiotTail}: IP /current sắp hết hạn (ttl={ttl}s) — gọi /new gia hạn.");
                }
                else if (slot.NextChangeAtServer is { } next && ServerNow(slot) < next)
                {
                    slot.CurrentLease = lease;
                    slot.ExpiresAt = now + _opt.ConservativeCurrentLifetime;
                    slot.LastError = null;
                    return (true, lease, null);
                }
                else
                {
                    _log?.Invoke($"Kiot …{slot.KiotTail}: IP /current đã qua cooldown hoặc không rõ hạn — gọi /new lấy phiên 30 phút.");
                }
            }
            else
            {
                _log?.Invoke($"Kiot …{slot.KiotTail}: /current không hợp lệ ({leaseErr}) — gọi /new.");
            }
        }

        return await RenewKiotSlotLockedAsync(slot, ct).ConfigureAwait(false);
    }

    private TimeSpan GetCooldownRemaining(SlotState slot)
    {
        if (slot.NextChangeAtServer is not { } until) return TimeSpan.Zero;
        var wait = until + _opt.WaitBuffer - ServerNow(slot);
        return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
    }

    /// <summary>Gọi /new đúng 1 lần mà KHÔNG ngủ chờ cooldown khi IP cũ vẫn còn hạn.</summary>
    private async Task<(bool Ok, ProxyLease? Lease, string? Error)> RenewKiotSlotWithoutSleepLockedAsync(SlotState slot, CancellationToken ct)
    {
        if (slot.IsDead)
            return (false, null, slot.LastError ?? $"Key Kiot …{slot.KiotTail} đã chết.");

        var cooldown = GetCooldownRemaining(slot);
        if (cooldown > TimeSpan.Zero)
            return (false, null, $"Key Kiot …{slot.KiotTail} đang chờ cooldown {cooldown.TotalSeconds:0}s.");

        var r = await _kiotApi.NewAsync(slot.KiotKey!, _region, ct).ConfigureAwait(false);
        TrackServerTime(slot, r);

        if (r.IsKeyDead)
        {
            MarkDead(slot, $"Key Kiot …{slot.KiotTail} chết: {r.Describe()}");
            return (false, null, slot.LastError);
        }

        if (r.Ok && r.Data is not null)
        {
            RememberNextChange(slot, r.Data);
            var (newLease, err) = TryBuildLease(slot, r.Data);
            if (newLease is not null)
            {
                var life = r.Data.TtlSeconds is int ttl and > 0
                    ? TimeSpan.FromSeconds(ttl)
                    : _opt.LeaseLifetime;
                slot.CurrentLease = newLease;
                slot.ExpiresAt = Now() + life;
                slot.LastError = null;
                _log?.Invoke($"Kiot …{slot.KiotTail}: đã gia hạn IP mới {newLease.ExpectedIp ?? newLease.ServerArg} (hạn ~{life.TotalMinutes:0} phút).");
                return (true, newLease, null);
            }
            slot.LastError = err;
            return (false, null, err);
        }

        var lastError = r.Describe();
        if (r.WaitSeconds is > 0)
            slot.NextChangeAtServer = ServerNow(slot) + TimeSpan.FromSeconds(r.WaitSeconds.Value);
        slot.LastError = lastError;
        return (false, null, lastError);
    }

    private async Task<(bool Ok, ProxyLease? Lease, string? Error)> RenewKiotSlotLockedAsync(SlotState slot, CancellationToken ct)
    {
        if (slot.IsDead)
            return (false, null, slot.LastError ?? $"Key Kiot …{slot.KiotTail} đã chết.");

        string? lastError = null;
        var attempts = Math.Max(1, _opt.MaxNewAttempts);

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            if (slot.NextChangeAtServer is { } until)
            {
                var wait = until + _opt.WaitBuffer - ServerNow(slot);
                if (wait > _opt.MaxWait)
                {
                    lastError = $"Kiot …{slot.KiotTail} bắt chờ {wait.TotalMinutes:0} phút mới được đổi IP — quá lâu.";
                    slot.LastError = lastError;
                    return (false, null, lastError);
                }
                if (wait > TimeSpan.Zero)
                {
                    _log?.Invoke($"Kiot …{slot.KiotTail}: chờ {wait.TotalSeconds:0}s để đổi IP mới…");
                    await _delay(wait, ct).ConfigureAwait(false);
                }
            }

            var r = await _kiotApi.NewAsync(slot.KiotKey!, _region, ct).ConfigureAwait(false);
            TrackServerTime(slot, r);

            if (r.IsKeyDead)
            {
                MarkDead(slot, $"Key Kiot …{slot.KiotTail} chết: {r.Describe()}");
                return (false, null, slot.LastError);
            }

            if (r.Ok && r.Data is not null)
            {
                RememberNextChange(slot, r.Data);
                var (newLease, err) = TryBuildLease(slot, r.Data);
                if (newLease is not null)
                {
                    var life = r.Data.TtlSeconds is int ttl and > 0
                        ? TimeSpan.FromSeconds(ttl)
                        : _opt.LeaseLifetime;
                    slot.CurrentLease = newLease;
                    slot.ExpiresAt = Now() + life;
                    slot.LastError = null;
                    _log?.Invoke($"Kiot …{slot.KiotTail}: đã gia hạn IP mới {newLease.ExpectedIp ?? newLease.ServerArg} (hạn ~{life.TotalMinutes:0} phút).");
                    return (true, newLease, null);
                }
                lastError = err;
            }
            else
            {
                lastError = r.Describe();
                if (r.WaitSeconds is > 0)
                {
                    slot.NextChangeAtServer = ServerNow(slot) + TimeSpan.FromSeconds(r.WaitSeconds.Value);
                    _log?.Invoke($"Kiot …{slot.KiotTail}: bắt chờ {r.WaitSeconds}s mới được đổi IP.");
                    continue;
                }
            }

            _log?.Invoke($"Kiot …{slot.KiotTail} lỗi renew lần {attempt}/{attempts}: {lastError}");
            if (attempt < attempts)
                await _delay(_opt.RetryDelay, ct).ConfigureAwait(false);
        }

        slot.LastError = $"Không lấy được IP mới từ Kiot …{slot.KiotTail}: {lastError}";
        return (false, null, slot.LastError);
    }

    /// <summary>
    /// Gia hạn phản ứng khi một kết nối qua <paramref name="failedLease"/> bị rớt sớm.
    /// Khử trùng lặp theo từng slot: nếu tab khác vừa renew xong thì trả ngay lease mới.
    /// </summary>
    public async Task<ProxyLease?> TryRenewOnFailureAsync(int slotIndex, ProxyLease failedLease, CancellationToken ct = default)
    {
        if (slotIndex < 0 || slotIndex >= _slots.Count || failedLease is null) return null;
        var slot = _slots[slotIndex];
        if (slot.Kind == SharedProxyEntryKind.Static) return null;

        ProxyLease? renewedToNotify = null;
        ProxyLease? result = null;

        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (slot.IsDead) return null;

            if (slot.CurrentLease is not null && !SameEndpoint(slot.CurrentLease, failedLease))
                return slot.CurrentLease;

            var cur = await _kiotApi.CurrentAsync(slot.KiotKey!, ct).ConfigureAwait(false);
            TrackServerTime(slot, cur);
            if (cur.IsKeyDead)
            {
                MarkDead(slot, $"Key Kiot …{slot.KiotTail} chết: {cur.Describe()}");
                return null;
            }

            if (cur.Ok && cur.Data is not null)
            {
                RememberNextChange(slot, cur.Data);
                var (curLease, _) = TryBuildLease(slot, cur.Data);
                if (curLease is not null && !SameEndpoint(curLease, failedLease))
                {
                    var life = cur.Data.TtlSeconds is int ttl and > 0
                        ? TimeSpan.FromSeconds(ttl)
                        : _opt.ConservativeCurrentLifetime;
                    slot.CurrentLease = curLease;
                    slot.ExpiresAt = Now() + life;
                    slot.LastError = null;
                    renewedToNotify = curLease;
                    result = curLease;
                }
            }
            else if (cur.ErrorCode?.Contains("PROXY_NOT_FOUND", StringComparison.OrdinalIgnoreCase) == true
                     || cur.ErrorMessage?.Contains("PROXY_NOT_FOUND", StringComparison.OrdinalIgnoreCase) == true)
            {
                // IP cũ đã hết hạn hẳn ở server — xoá mốc cooldown để gọi /new ngay.
                slot.NextChangeAtServer = null;
            }

            if (result is null)
            {
                if (slot.NextChangeAtServer is { } next)
                {
                    var wait = next + _opt.WaitBuffer - ServerNow(slot);
                    if (wait > TimeSpan.FromSeconds(15))
                        return null;
                }

                var renew = await RenewKiotSlotLockedAsync(slot, ct).ConfigureAwait(false);
                if (renew.Ok && renew.Lease is not null)
                {
                    renewedToNotify = renew.Lease;
                    result = renew.Lease;
                }
            }
        }
        finally
        {
            slot.Gate.Release();
        }

        if (renewedToNotify is not null)
            RaiseSlotLeaseUpdated(slotIndex, renewedToNotify);

        return result;
    }

    public void StartBackgroundMonitor()
    {
        if (_slots.All(s => s.Kind != SharedProxyEntryKind.Kiot))
            return;

        lock (_lifecycleLock)
        {
            if (_disposed || _monitorTask is not null) return;
            var cts = new CancellationTokenSource();
            _monitorCts = cts;
            _monitorTask = Task.Run(() => MonitorLoopAsync(cts.Token));
        }
    }

    /// <summary>Chạy 1 lượt kiểm tra gia hạn song song trên mọi slot Kiot đang hoạt động (tách ra để test đơn vị trực tiếp).</summary>
    internal async Task RunMonitorTickAsync(CancellationToken ct = default)
    {
        var tasks = new List<Task>();
        foreach (var slot in _slots)
        {
            if (slot.Kind != SharedProxyEntryKind.Kiot || slot.IsDead || slot.CurrentLease is null)
                continue;
            if (slot.ExpiresAt - Now() > _opt.RenewLeadTime)
                continue;
            tasks.Add(TryProactiveRenewSlotAsync(slot, ct));
        }
        if (tasks.Count > 0)
            await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task TryProactiveRenewSlotAsync(SlotState slot, CancellationToken ct)
    {
        if (!await slot.Gate.WaitAsync(0, ct).ConfigureAwait(false))
            return;

        ProxyLease? updatedToNotify = null;
        try
        {
            if (slot.IsDead || slot.CurrentLease is null) return;
            var now = Now();
            if (slot.ExpiresAt - now > _opt.RenewLeadTime) return;

            var prev = slot.CurrentLease;
            // Monitor nền không bao giờ ngủ chờ cooldown (kể cả khi now >= ExpiresAt): nhả gate để tick 15s kế tiếp thử lại
            // và không làm trễ các slot khác chạm mốc gia hạn.
            if (GetCooldownRemaining(slot) > TimeSpan.Zero)
                return;
            var renew = await RenewKiotSlotWithoutSleepLockedAsync(slot, ct).ConfigureAwait(false);

            if (renew.Ok && renew.Lease is not null && !SameEndpoint(prev, renew.Lease))
                updatedToNotify = renew.Lease;
            else if (!renew.Ok && !slot.IsDead && Now() < slot.ExpiresAt)
                _log?.Invoke($"Kiot …{slot.KiotTail}: monitor chưa gia hạn được ({renew.Error}), thử lại vòng sau.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log?.Invoke($"Kiot …{slot.KiotTail}: lỗi monitor renew nền: {ex.Message}");
        }
        finally
        {
            slot.Gate.Release();
        }

        if (updatedToNotify is not null)
            RaiseSlotLeaseUpdated(slot.Index, updatedToNotify);
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _delay(_opt.MonitorInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (ct.IsCancellationRequested) return;
            await RunMonitorTickAsync(ct).ConfigureAwait(false);
        }
    }

    private (ProxyLease? Lease, string? Error) TryBuildLease(SlotState slot, KiotProxyData data)
    {
        var ep = data.Endpoint(_scheme);
        if (ep is null)
            return (null, $"Kiot …{slot.KiotTail} không trả địa chỉ proxy {(_scheme == ProxyScheme.Socks5 ? "socks5" : "http")}.");
        if (!ProxyHostRules.IsValidHost(ep.Value.Host) || !ProxyHostRules.IsValidPort(ep.Value.Port))
            return (null, $"Kiot …{slot.KiotTail} trả địa chỉ proxy không hợp lệ.");

        return (new ProxyLease(_scheme, ep.Value.Host, ep.Value.Port, ExpectedIp: data.RealIp)
        {
            Source = ProxyLeaseSource.Kiot,
            KiotKeyTail = slot.KiotTail,
        }, null);
    }

    private void TrackServerTime(SlotState slot, KiotCallResult r)
    {
        if (r.ServerTime is { } serverTime)
            slot.ServerClockOffset = serverTime - Now();
    }

    private static void RememberNextChange(SlotState slot, KiotProxyData d)
    {
        if (d.NextRequestAtMs > 0)
            slot.NextChangeAtServer = DateTimeOffset.FromUnixTimeMilliseconds(d.NextRequestAtMs);
    }

    private static void MarkDead(SlotState slot, string reason)
    {
        slot.IsDead = true;
        slot.CurrentLease = null;
        slot.LastError = reason;
    }

    private static bool SameEndpoint(ProxyLease a, ProxyLease b) =>
        a.Scheme == b.Scheme
        && a.Port == b.Port
        && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase);

    private string DescribeSlot(int idx, ProxyLease lease)
    {
        var slot = _slots[idx];
        return slot.Kind == SharedProxyEntryKind.Kiot
            ? $"Kiot …{slot.KiotTail} ({lease.ExpectedIp ?? lease.ServerArg})"
            : lease.ToString();
    }

    private string BuildNoSlotsError() =>
        ParseErrors.Count > 0
            ? $"Cấu hình Proxy có lỗi cú pháp: {ParseErrors[0]}"
            : "Không có proxy hợp lệ nào trong cấu hình.";

    private void RaiseSlotLeaseUpdated(int slotIndex, ProxyLease lease)
    {
        try { SlotLeaseUpdated?.Invoke(slotIndex, lease); }
        catch { /* người nghe hỏng không được làm vỡ manager */ }
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
            cts = _monitorCts;
            _monitorCts = null;
        }
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
        if (_ownsHttp)
        {
            try { _ownedHttp?.Dispose(); } catch { }
        }
    }
}
