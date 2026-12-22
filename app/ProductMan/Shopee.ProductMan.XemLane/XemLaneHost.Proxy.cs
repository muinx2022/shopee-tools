using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.Proxy;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

public sealed partial class XemLaneHost
{
    private sealed class PhienProxyGanVideo : IDisposable
    {
        private readonly Action<string>? _log;
        private readonly Action<int> _onRelaysDisposed;
        private readonly ConcurrentDictionary<int, LocalProxyRelay> _relays = new();
        private int _disposed;

        public SharedProxyLeaseManager Manager { get; }
        public int RelayCount => _relays.Count;

        public PhienProxyGanVideo(
            SharedProxyLeaseManager manager,
            Action<string>? log,
            Action<int> onRelaysDisposed)
        {
            Manager = manager;
            _log = log;
            _onRelaysDisposed = onRelaysDisposed;
        }

        public LocalProxyRelay GetOrCreateRelay(int relayKey, int initialSlotIndex = 0)
        {
            return _relays.GetOrAdd(relayKey, _ => new LocalProxyRelay(Manager, initialSlotIndex, _log));
        }

        public string? LayUrlChoRelay(int relayKey)
        {
            if (Volatile.Read(ref _disposed) != 0) return null;
            var defaultSlot = Manager.SlotCount > 0
                ? (Math.Max(1, relayKey) - 1) % Manager.SlotCount
                : 0;
            return GetOrCreateRelay(relayKey, defaultSlot).ListenUrl;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            var closed = 0;
            foreach (var kv in _relays)
            {
                if (_relays.TryRemove(kv.Key, out var relay))
                {
                    try { relay.Dispose(); } catch { /* best-effort */ }
                    closed++;
                }
            }

            try { Manager.Dispose(); } catch { /* best-effort */ }
            if (closed > 0)
            {
                try { _onRelaysDisposed(closed); } catch { /* phụ */ }
            }
        }
    }

    private PhienProxyGanVideo? _proxyGanVideo;
    private int _soRelayDaDisposeGanVideo;
    private bool _xemMoVoiProxy;

    /// <summary>CHỖ NỐI TEST: thay thế Kiot API thật cho lượt Gắn video.</summary>
    internal SellerKiotApi? KiotApiGanVideoChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: tuỳ chọn vòng đời lease/renew cho lượt Gắn video.</summary>
    internal SharedProxyLeaseOptions? TuyChonLeaseProxyGanVideoChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: đồng hồ giả cho quản lý hạn 30 phút proxy.</summary>
    internal Func<DateTimeOffset>? DongHoProxyGanVideoChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: quan sát proxy lease vừa gắn cho từng shop <c>(profileSlot, khoaShop, lease)</c>.</summary>
    internal Action<int, string, ProxyLease?>? KhiGanProxyChoShopChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: số relay đang mở của lượt Gắn video hiện tại.</summary>
    internal int SoRelayGanVideoDangMoChoTest => Volatile.Read(ref _proxyGanVideo)?.RelayCount ?? 0;

    /// <summary>CHỖ NỐI TEST: tổng số relay đã được đóng sạch qua các lượt Gắn video.</summary>
    internal int SoRelayGanVideoDaDisposeChoTest => Volatile.Read(ref _soRelayDaDisposeGanVideo);

    /// <summary>CHỖ NỐI TEST: cửa sổ xem hiện tại có đang chạy qua proxy hay không.</summary>
    internal bool CuaSoXemMoVoiProxyChoTest => _xemMoVoiProxy;

    private string? LayProxyUrlChoPhienXem()
    {
        if (_viecDangChay != ViecQuanLySp.Video) return null;
        var scope = Volatile.Read(ref _proxyGanVideo);
        if (scope is null) return null;
        var url = scope.LayUrlChoRelay(1);
        if (!string.IsNullOrWhiteSpace(url))
            _xemMoVoiProxy = true;
        return url;
    }

    private string? LayProxyUrlChoWorker(int slot)
    {
        if (_viecDangChay != ViecQuanLySp.Video) return null;
        var scope = Volatile.Read(ref _proxyGanVideo);
        if (scope is null) return null;
        return scope.LayUrlChoRelay(Math.Max(1, slot));
    }

    private async Task<(bool Ok, string? Loi)> BatDauPhienProxyGanVideoAsync(
        string email,
        int soProfileDuKien,
        CancellationToken ct)
    {
        KetThucPhienProxyGanVideo();

        SharedProxyConfig? cfg;
        try
        {
            cfg = _svc.LayCauHinhProxyGanVideo();
        }
        catch (Exception ex)
        {
            // Fail-closed: file cấu hình lỗi/hỏng thì tuyệt đối không âm thầm mở Brave bằng IP máy.
            return (false, $"Không đọc được cấu hình Proxy dùng chung — dừng Gắn video để không lộ IP máy: {ex.Message}");
        }

        if (cfg is null || cfg.Entries is null || cfg.Entries.Count == 0)
        {
            Log(email, "[Tự động Product Man] Gắn video: chưa cấu hình proxy — chạy trực tiếp qua IP của máy.");
            return (true, null);
        }

        var mgr = new SharedProxyLeaseManager(
            cfg,
            KiotApiGanVideoChoTest,
            TuyChonLeaseProxyGanVideoChoTest,
            DongHoProxyGanVideoChoTest,
            log: m => Log(email, "[Proxy] " + m));

        if (mgr.SlotCount == 0)
        {
            var err = mgr.ParseErrors.Count > 0
                ? $"Cấu hình Proxy có lỗi cú pháp: {mgr.ParseErrors[0]}"
                : "Cấu hình Proxy không có dòng hợp lệ nào.";
            mgr.Dispose();
            return (false, err);
        }

        SharedProxyAcquireResult init;
        try
        {
            init = await mgr.AcquireInitialProfileSlotAsync(1, ct).ConfigureAwait(false);
        }
        catch
        {
            mgr.Dispose();
            throw;
        }

        if (!init.Ok)
        {
            mgr.Dispose();
            return (false, $"Tất cả proxy trong cấu hình đều không hoạt động — dừng Gắn video để không lộ IP máy: {init.Error}");
        }

        mgr.StartBackgroundMonitor();
        var scope = new PhienProxyGanVideo(
            mgr,
            m => Log(email, "[Proxy] " + m),
            count => Interlocked.Add(ref _soRelayDaDisposeGanVideo, count));
        scope.GetOrCreateRelay(1, init.SlotIndex);
        Volatile.Write(ref _proxyGanVideo, scope);

        Log(email, $"[Tự động Product Man] Gắn video: bật kho proxy dùng chung ({mgr.SlotCount} proxy, {Math.Max(1, soProfileDuKien)} profile) qua relay nội bộ — xoay vòng theo shop và tự renew trước 30 phút.");
        return (true, null);
    }

    private async Task<(bool Ok, string? Loi)> ChuanBiProxyChoProfileGanVideoAsync(int profileSlot, CancellationToken ct)
    {
        var scope = Volatile.Read(ref _proxyGanVideo);
        if (scope is null) return (true, null);

        var kq = await scope.Manager.AcquireInitialProfileSlotAsync(profileSlot, ct).ConfigureAwait(false);
        if (!kq.Ok)
            return (false, $"Không có proxy khả dụng cho profile {profileSlot}: {kq.Error}");

        var relay = scope.GetOrCreateRelay(Math.Max(1, profileSlot), kq.SlotIndex);
        relay.BindSlot(kq.SlotIndex, resetActiveTunnels: false);
        return (true, null);
    }

    private async Task<(bool Ok, string? Loi)> ChonProxyChoShopGanVideoAsync(
        int profileSlot,
        ShopListItem shop,
        string email,
        CancellationToken ct,
        int soRelayCungShop = 1)
    {
        var khoaShop = OrdersBridgeSession.KhoaShop(shop);
        var scope = Volatile.Read(ref _proxyGanVideo);
        if (scope is null)
        {
            KhiGanProxyChoShopChoTest?.Invoke(profileSlot, khoaShop, null);
            return (true, null);
        }

        var kq = await scope.Manager.AcquireNextShopSlotAsync(ct).ConfigureAwait(false);
        if (!kq.Ok || kq.Lease is null)
            return (false, $"Không có proxy hoạt động cho shop {shop.ShopName}: {kq.Error}");

        if (soRelayCungShop > 1)
        {
            for (var s = 1; s <= soRelayCungShop; s++)
                scope.GetOrCreateRelay(s, kq.SlotIndex).BindSlot(kq.SlotIndex, resetActiveTunnels: true);
        }
        else
        {
            var relay = scope.GetOrCreateRelay(Math.Max(1, profileSlot), kq.SlotIndex);
            relay.BindSlot(kq.SlotIndex, resetActiveTunnels: true);
        }

        Log(email, $"[Tự động Product Man] [P{profileSlot}] {shop.ShopName}: dùng proxy #{kq.SlotIndex + 1}/{scope.Manager.SlotCount} ({kq.Summary})");
        KhiGanProxyChoShopChoTest?.Invoke(profileSlot, khoaShop, kq.Lease);
        return (true, null);
    }

    private void KetThucPhienProxyGanVideoNeuKhongConCuaSo()
    {
        if (_viecDangChay == ViecQuanLySp.Video) return;
        if (CuaSoHoSoXemDangMo || ConWorkerSong()) return;
        KetThucPhienProxyGanVideo();
    }

    private void KetThucPhienProxyGanVideo()
    {
        var scope = Interlocked.Exchange(ref _proxyGanVideo, null);
        try { scope?.Dispose(); } catch { /* best-effort */ }
    }
}
