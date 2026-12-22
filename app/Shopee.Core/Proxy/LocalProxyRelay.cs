using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Shopee.Core.MassUpload.Seller;

namespace Shopee.Core.Proxy;

public sealed class LocalProxyRelayOptions
{
    public TimeSpan HalfCloseTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan TunnelIdleTimeout { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan StaleTunnelGracePeriod { get; init; } = TimeSpan.FromSeconds(45);
}

/// <summary>
/// Proxy HTTP/HTTPS loopback (<c>http://127.0.0.1:&lt;port&gt;</c>) đứng trước một cửa sổ Brave:
/// cho phép hoán đổi nóng proxy giữa các shop và tự renew KiotProxy 30 phút mà không phải đóng Brave.
/// Hỗ trợ upstream HTTP proxy (có/không Basic auth) và SOCKS5 proxy (có/không RFC 1929 auth).
/// </summary>
public sealed class LocalProxyRelay : IDisposable
{
    private const int MaxHeaderBytes = 32 * 1024;
    private static readonly TimeSpan HeaderReadTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan UpstreamConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly Regex ConnectStatusRegex = new(@"^HTTP/1\.[01]\s+(\d{3})(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private sealed class UpstreamProxyFailureException(string message, bool allowRenew) : IOException(message)
    {
        public bool AllowRenew { get; } = allowRenew;
    }

    private sealed class ActiveTunnel : IDisposable
    {
        public readonly CancellationTokenSource Cts = new();
        private readonly object _lock = new();
        private TcpClient? _client;
        private TcpClient? _upstream;
        private int _slotIndex = -1;
        private string? _endpointKey;
        private int _drainScheduled;
        private bool _closed;

        public int SlotIndex { get { lock (_lock) return _slotIndex; } }
        public string? EndpointKey { get { lock (_lock) return _endpointKey; } }

        public bool TryScheduleDrain() => Interlocked.CompareExchange(ref _drainScheduled, 1, 0) == 0;

        public void Attach(TcpClient client)
        {
            lock (_lock)
            {
                if (_closed) { SafeClose(client); return; }
                _client = client;
            }
        }

        public void SetUpstream(TcpClient? upstream, int slotIndex, ProxyLease lease)
        {
            TcpClient? old;
            lock (_lock)
            {
                if (_closed) { SafeClose(upstream); return; }
                old = _upstream;
                _upstream = upstream;
                _slotIndex = slotIndex;
                _endpointKey = BuildEndpointKey(lease);
            }
            SafeClose(old);
        }

        public void CancelAndClose()
        {
            TcpClient? c;
            TcpClient? u;
            lock (_lock)
            {
                if (_closed) return;
                _closed = true;
                c = _client;
                u = _upstream;
                _client = null;
                _upstream = null;
            }
            try { Cts.Cancel(); } catch { }
            SafeClose(c);
            SafeClose(u);
        }

        public void Dispose()
        {
            CancelAndClose();
            try { Cts.Dispose(); } catch { }
        }
    }

    private readonly SharedProxyLeaseManager _leaseManager;
    private readonly Action<string>? _log;
    private readonly LocalProxyRelayOptions _opt;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<long, ActiveTunnel> _activeTunnels = new();
    private readonly Task _acceptTask;

    private int _currentSlotIndex;
    private long _tunnelIdSeq;
    private int _disposed;

    public int Port { get; }
    public string ListenUrl { get; }
    public int CurrentSlotIndex => Volatile.Read(ref _currentSlotIndex);
    public int ActiveTunnelCount => _activeTunnels.Count;

    public LocalProxyRelay(
        SharedProxyLeaseManager leaseManager,
        int initialSlotIndex = 0,
        Action<string>? log = null,
        LocalProxyRelayOptions? options = null)
    {
        _leaseManager = leaseManager ?? throw new ArgumentNullException(nameof(leaseManager));
        _log = log;
        _opt = options ?? new LocalProxyRelayOptions();
        _currentSlotIndex = Math.Max(0, initialSlotIndex);

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        ListenUrl = $"http://127.0.0.1:{Port}";

        _leaseManager.SlotLeaseUpdated += OnSlotLeaseUpdated;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>Gắn relay sang proxy slot mới. Khi <paramref name="resetActiveTunnels"/> = true sẽ đóng tunnel cũ để trình duyệt chuyển IP ngay.</summary>
    public void BindSlot(int slotIndex, bool resetActiveTunnels = true)
    {
        Volatile.Write(ref _currentSlotIndex, Math.Max(0, slotIndex));
        if (!resetActiveTunnels) return;

        foreach (var kv in _activeTunnels)
        {
            if (_activeTunnels.TryRemove(kv.Key, out var tunnel))
                tunnel.Dispose();
        }
    }

    private void OnSlotLeaseUpdated(int slotIndex, ProxyLease newLease)
    {
        if (Volatile.Read(ref _disposed) != 0 || slotIndex != CurrentSlotIndex)
            return;

        CancellationToken relayCt;
        try { relayCt = _cts.Token; }
        catch (ObjectDisposedException) { return; }

        var newEndpointKey = BuildEndpointKey(newLease);
        var grace = _opt.StaleTunnelGracePeriod;

        foreach (var kv in _activeTunnels)
        {
            var tunnel = kv.Value;
            if (tunnel.SlotIndex != slotIndex) continue;
            var oldEndpointKey = tunnel.EndpointKey;
            if (string.IsNullOrEmpty(oldEndpointKey) || string.Equals(oldEndpointKey, newEndpointKey, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!tunnel.TryScheduleDrain()) continue;

            var id = kv.Key;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (grace > TimeSpan.Zero)
                        await Task.Delay(grace, relayCt).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }

                if (_activeTunnels.TryRemove(id, out var t))
                    t.Dispose();
            });
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && Volatile.Read(ref _disposed) == 0)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) when (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0) { return; }
            catch (Exception ex)
            {
                _log?.Invoke($"LocalProxyRelay accept lỗi: {ex.Message}");
                continue;
            }

            client.NoDelay = true;
            _ = Task.Run(() => HandleClientAsync(client, ct));
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken relayCt)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            SafeClose(client);
            return;
        }

        var id = Interlocked.Increment(ref _tunnelIdSeq);
        using var tunnel = new ActiveTunnel();
        tunnel.Attach(client);
        _activeTunnels[id] = tunnel;

        CancellationTokenSource? linked = null;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(relayCt, tunnel.Cts.Token);
            var ct = linked.Token;

            var clientStream = client.GetStream();
            var req = await ReadHttpHeaderAsync(clientStream, ct).ConfigureAwait(false);
            if (req is null) return;

            var (method, target, version, headers) = ParseRequestLineAndHeaders(req.HeaderText);
            if (string.IsNullOrEmpty(method) || string.IsNullOrEmpty(target))
            {
                await SendSimpleErrorAsync(clientStream, "400 Bad Request", ct).ConfigureAwait(false);
                return;
            }

            var requestedSlot = CurrentSlotIndex;
            var (slotIndex, lease, err) = await ResolveActiveLeaseAsync(requestedSlot, ct).ConfigureAwait(false);
            if (lease is null)
            {
                _log?.Invoke($"LocalProxyRelay: không có proxy khả dụng ({err}).");
                await SendSimpleErrorAsync(clientStream, "502 Bad Gateway", ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase))
            {
                await HandleConnectAsync(tunnel, client, clientStream, target, req.Leftover, slotIndex, lease, ct).ConfigureAwait(false);
            }
            else
            {
                await HandlePlainHttpAsync(tunnel, client, clientStream, method, target, version, headers, req.Leftover, slotIndex, lease, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            _log?.Invoke($"LocalProxyRelay lỗi phiên: {ex.Message}");
        }
        finally
        {
            try { linked?.Dispose(); } catch { }
            _activeTunnels.TryRemove(id, out _);
            tunnel.Dispose();
        }
    }

    private async Task<(int SlotIndex, ProxyLease? Lease, string? Error)> ResolveActiveLeaseAsync(int slotIndex, CancellationToken ct)
    {
        var primary = await _leaseManager.EnsureSlotLeaseAsync(slotIndex, ct).ConfigureAwait(false);
        if (primary.Ok && primary.Lease is not null)
            return (slotIndex, primary.Lease, null);

        var fallback = await _leaseManager.AcquireFallbackSlotAsync(slotIndex, ct).ConfigureAwait(false);
        if (fallback.Ok && fallback.Lease is not null)
        {
            Interlocked.CompareExchange(ref _currentSlotIndex, fallback.SlotIndex, slotIndex);
            return (fallback.SlotIndex, fallback.Lease, null);
        }

        return (slotIndex, null, fallback.Error ?? primary.Error);
    }

    private async Task<(bool Ok, int SlotIndex, ProxyLease? Lease, TcpClient? Upstream, string? StatusError)> OpenUpstreamWithRecoveryAsync(
        int slotIndex,
        ProxyLease lease,
        Func<ProxyLease, Task<TcpClient>> connector,
        CancellationToken ct)
    {
        try
        {
            var tcp = await connector(lease).ConfigureAwait(false);
            return (true, slotIndex, lease, tcp, null);
        }
        catch (UpstreamProxyFailureException ex) when (!ex.AllowRenew)
        {
            return (false, slotIndex, lease, null, ex.Message);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && lease.Source == ProxyLeaseSource.Kiot)
        {
            _log?.Invoke($"LocalProxyRelay: upstream Kiot lỗi ({ex.Message}) — thử renew…");
            var renewed = await _leaseManager.TryRenewOnFailureAsync(slotIndex, lease, ct).ConfigureAwait(false);
            if (renewed is not null)
            {
                try
                {
                    var tcp2 = await connector(renewed).ConfigureAwait(false);
                    return (true, slotIndex, renewed, tcp2, null);
                }
                catch (UpstreamProxyFailureException uex) when (!uex.AllowRenew)
                {
                    return (false, slotIndex, renewed, null, uex.Message);
                }
                catch (Exception retryEx)
                {
                    _log?.Invoke($"LocalProxyRelay: retry sau renew lỗi ({retryEx.Message}).");
                }
            }

            var fallback = await _leaseManager.AcquireFallbackSlotAsync(slotIndex, ct).ConfigureAwait(false);
            if (fallback.Ok && fallback.Lease is not null)
            {
                try
                {
                    var tcpFb = await connector(fallback.Lease).ConfigureAwait(false);
                    Interlocked.CompareExchange(ref _currentSlotIndex, fallback.SlotIndex, slotIndex);
                    return (true, fallback.SlotIndex, fallback.Lease, tcpFb, null);
                }
                catch (UpstreamProxyFailureException uex) when (!uex.AllowRenew)
                {
                    return (false, fallback.SlotIndex, fallback.Lease, null, uex.Message);
                }
                catch (Exception fbEx)
                {
                    _log?.Invoke($"LocalProxyRelay: fallback slot #{fallback.SlotIndex + 1} lỗi ({fbEx.Message}).");
                }
            }

            return (false, slotIndex, lease, null, null);
        }
        catch
        {
            return (false, slotIndex, lease, null, null);
        }
    }

    private async Task HandleConnectAsync(
        ActiveTunnel tunnel,
        TcpClient client,
        NetworkStream clientStream,
        string target,
        ReadOnlyMemory<byte> leftover,
        int slotIndex,
        ProxyLease lease,
        CancellationToken ct)
    {
        var (targetHost, targetPort) = ParseHostPort(target, defaultPort: 443);
        if (string.IsNullOrEmpty(targetHost) || targetPort is < 1 or > 65535)
        {
            await SendSimpleErrorAsync(clientStream, "400 Bad Request", ct).ConfigureAwait(false);
            return;
        }

        var open = await OpenUpstreamWithRecoveryAsync(
            slotIndex,
            lease,
            l => ConnectTunnelUpstreamAsync(l, targetHost, targetPort, ct),
            ct).ConfigureAwait(false);

        if (!open.Ok || open.Upstream is null || open.Lease is null)
        {
            await SendSimpleErrorAsync(clientStream, open.StatusError ?? "502 Bad Gateway", ct).ConfigureAwait(false);
            return;
        }

        tunnel.SetUpstream(open.Upstream, open.SlotIndex, open.Lease);
        var established = "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray();
        await clientStream.WriteAsync(established, ct).ConfigureAwait(false);
        await clientStream.FlushAsync(ct).ConfigureAwait(false);

        var upstreamStream = open.Upstream.GetStream();
        if (!leftover.IsEmpty)
        {
            await upstreamStream.WriteAsync(leftover, ct).ConfigureAwait(false);
            await upstreamStream.FlushAsync(ct).ConfigureAwait(false);
        }

        await PumpBidirectionalAsync(tunnel, client, clientStream, open.Upstream, upstreamStream, ct).ConfigureAwait(false);
    }

    private async Task HandlePlainHttpAsync(
        ActiveTunnel tunnel,
        TcpClient client,
        NetworkStream clientStream,
        string method,
        string target,
        string version,
        List<(string Name, string Value)> headers,
        ReadOnlyMemory<byte> leftover,
        int slotIndex,
        ProxyLease lease,
        CancellationToken ct)
    {
        var open = await OpenUpstreamWithRecoveryAsync(
            slotIndex,
            lease,
            l => ConnectPlainUpstreamAsync(l, target, headers, ct),
            ct).ConfigureAwait(false);

        if (!open.Ok || open.Upstream is null || open.Lease is null)
        {
            await SendSimpleErrorAsync(clientStream, open.StatusError ?? "502 Bad Gateway", ct).ConfigureAwait(false);
            return;
        }

        var activeLease = open.Lease;
        tunnel.SetUpstream(open.Upstream, open.SlotIndex, activeLease);
        var upstreamStream = open.Upstream.GetStream();

        byte[] headerBytes = activeLease.Scheme == ProxyScheme.Http
            ? BuildHttpProxyForwardHeader(method, target, version, headers, activeLease)
            : BuildSocksForwardHeader(method, target, version, headers);

        await upstreamStream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (!leftover.IsEmpty)
            await upstreamStream.WriteAsync(leftover, ct).ConfigureAwait(false);
        await upstreamStream.FlushAsync(ct).ConfigureAwait(false);

        await PumpBidirectionalAsync(tunnel, client, clientStream, open.Upstream, upstreamStream, ct).ConfigureAwait(false);
    }

    private static async Task<TcpClient> ConnectPlainUpstreamAsync(
        ProxyLease lease,
        string target,
        List<(string Name, string Value)> headers,
        CancellationToken ct)
    {
        if (lease.Scheme == ProxyScheme.Http)
            return await ConnectTcpAsync(lease.Host, lease.Port, ct).ConfigureAwait(false);

        var (targetHost, targetPort) = ExtractPlainHttpTarget(target, headers);
        return await ConnectTunnelUpstreamAsync(lease, targetHost, targetPort, ct).ConfigureAwait(false);
    }

    private static async Task<TcpClient> ConnectTunnelUpstreamAsync(
        ProxyLease lease,
        string targetHost,
        int targetPort,
        CancellationToken ct)
    {
        var tcp = await ConnectTcpAsync(lease.Host, lease.Port, ct).ConfigureAwait(false);
        try
        {
            var stream = tcp.GetStream();
            if (lease.Scheme == ProxyScheme.Http)
            {
                await PerformHttpConnectHandshakeAsync(stream, lease, targetHost, targetPort, ct).ConfigureAwait(false);
            }
            else
            {
                await PerformSocks5ConnectHandshakeAsync(stream, lease, targetHost, targetPort, ct).ConfigureAwait(false);
            }
            return tcp;
        }
        catch
        {
            SafeClose(tcp);
            throw;
        }
    }

    private static async Task<TcpClient> ConnectTcpAsync(string host, int port, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(UpstreamConnectTimeout);

        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            return tcp;
        }
        catch
        {
            SafeClose(tcp);
            throw;
        }
    }

    private static async Task PerformHttpConnectHandshakeAsync(
        NetworkStream stream,
        ProxyLease lease,
        string targetHost,
        int targetPort,
        CancellationToken ct)
    {
        var hostHeader = targetHost.Contains(':') && !targetHost.StartsWith('[')
            ? $"[{targetHost}]:{targetPort}"
            : $"{targetHost}:{targetPort}";

        var sb = new StringBuilder();
        sb.Append("CONNECT ").Append(hostHeader).Append(" HTTP/1.1\r\n");
        sb.Append("Host: ").Append(hostHeader).Append("\r\n");
        if (lease.HasCredentials)
        {
            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{lease.User}:{lease.Pass}"));
            sb.Append("Proxy-Authorization: Basic ").Append(auth).Append("\r\n");
        }
        sb.Append("\r\n");

        var reqBytes = Encoding.Latin1.GetBytes(sb.ToString());
        await stream.WriteAsync(reqBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var resp = await ReadHttpHeaderAsync(stream, ct).ConfigureAwait(false)
            ?? throw new UpstreamProxyFailureException("Upstream HTTP proxy đóng kết nối trước khi trả phản hồi CONNECT.", allowRenew: true);

        var firstLineEnd = resp.HeaderText.IndexOf("\r\n", StringComparison.Ordinal);
        var statusLine = firstLineEnd >= 0 ? resp.HeaderText[..firstLineEnd] : resp.HeaderText;
        var match = ConnectStatusRegex.Match(statusLine);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var code))
            throw new UpstreamProxyFailureException("Upstream HTTP proxy trả dòng trạng thái CONNECT không hợp lệ.", allowRenew: true);

        if (code == 200) return;

        // Chỉ renew với lỗi hạ tầng/xác thực proxy (407, 502, 503, 504). Lỗi đích/chính sách (400, 403, 404, 429) giữ nguyên IP.
        var allowRenew = code is 407 or 502 or 503 or 504;
        var statusText = allowRenew ? $"Upstream HTTP proxy từ chối CONNECT ({code})." : statusLine;
        throw new UpstreamProxyFailureException(statusText, allowRenew);
    }

    private static async Task PerformSocks5ConnectHandshakeAsync(
        NetworkStream stream,
        ProxyLease lease,
        string targetHost,
        int targetPort,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(UpstreamConnectTimeout);
        var hct = timeoutCts.Token;

        byte[] greeting = lease.HasCredentials
            ? [0x05, 0x02, 0x00, 0x02]
            : [0x05, 0x01, 0x00];
        await stream.WriteAsync(greeting, hct).ConfigureAwait(false);
        await stream.FlushAsync(hct).ConfigureAwait(false);

        var choice = new byte[2];
        await stream.ReadExactlyAsync(choice, hct).ConfigureAwait(false);
        if (choice[0] != 0x05)
            throw new IOException("SOCKS5 version phản hồi không hợp lệ.");

        if (choice[1] == 0x02)
        {
            if (!lease.HasCredentials)
                throw new IOException("SOCKS5 yêu cầu user/pass nhưng không có thông tin đăng nhập.");

            var uBytes = Encoding.UTF8.GetBytes(lease.User!);
            var pBytes = Encoding.UTF8.GetBytes(lease.Pass ?? "");
            if (uBytes.Length > 255 || pBytes.Length > 255)
                throw new IOException("SOCKS5 user/pass quá 255 byte.");

            var authReq = new byte[3 + uBytes.Length + pBytes.Length];
            authReq[0] = 0x01;
            authReq[1] = (byte)uBytes.Length;
            uBytes.CopyTo(authReq, 2);
            authReq[2 + uBytes.Length] = (byte)pBytes.Length;
            pBytes.CopyTo(authReq, 3 + uBytes.Length);

            await stream.WriteAsync(authReq, hct).ConfigureAwait(false);
            await stream.FlushAsync(hct).ConfigureAwait(false);

            var authResp = new byte[2];
            await stream.ReadExactlyAsync(authResp, hct).ConfigureAwait(false);
            if (authResp[0] != 0x01 || authResp[1] != 0x00)
                throw new IOException("SOCKS5 xác thực user/pass thất bại.");
        }
        else if (choice[1] != 0x00)
        {
            throw new IOException($"SOCKS5 từ chối phương thức xác thực (0x{choice[1]:X2}).");
        }

        var cleanHost = targetHost.Trim('[', ']');
        byte[] addrPayload;
        if (IPAddress.TryParse(cleanHost, out var ip))
        {
            var ipBytes = ip.GetAddressBytes();
            addrPayload = new byte[1 + ipBytes.Length];
            addrPayload[0] = ip.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01;
            ipBytes.CopyTo(addrPayload, 1);
        }
        else
        {
            var domainBytes = Encoding.ASCII.GetBytes(cleanHost);
            if (domainBytes.Length is 0 or > 255)
                throw new IOException("Tên miền đích không hợp lệ cho SOCKS5.");
            addrPayload = new byte[2 + domainBytes.Length];
            addrPayload[0] = 0x03;
            addrPayload[1] = (byte)domainBytes.Length;
            domainBytes.CopyTo(addrPayload, 2);
        }

        var req = new byte[3 + addrPayload.Length + 2];
        req[0] = 0x05;
        req[1] = 0x01; // CONNECT
        req[2] = 0x00; // RSV
        addrPayload.CopyTo(req, 3);
        req[^2] = (byte)((targetPort >> 8) & 0xFF);
        req[^1] = (byte)(targetPort & 0xFF);

        await stream.WriteAsync(req, hct).ConfigureAwait(false);
        await stream.FlushAsync(hct).ConfigureAwait(false);

        var replyHead = new byte[4];
        await stream.ReadExactlyAsync(replyHead, hct).ConfigureAwait(false);
        if (replyHead[0] != 0x05 || replyHead[1] != 0x00)
            throw new IOException($"SOCKS5 CONNECT thất bại (REP=0x{replyHead[1]:X2}).");

        switch (replyHead[3])
        {
            case 0x01:
                await stream.ReadExactlyAsync(new byte[6], hct).ConfigureAwait(false);
                break;
            case 0x04:
                await stream.ReadExactlyAsync(new byte[18], hct).ConfigureAwait(false);
                break;
            case 0x03:
                var lenBuf = new byte[1];
                await stream.ReadExactlyAsync(lenBuf, hct).ConfigureAwait(false);
                await stream.ReadExactlyAsync(new byte[lenBuf[0] + 2], hct).ConfigureAwait(false);
                break;
            default:
                throw new IOException($"SOCKS5 ATYP phản hồi không hợp lệ (0x{replyHead[3]:X2}).");
        }
    }

    private sealed record HttpHeaderReadResult(string HeaderText, ReadOnlyMemory<byte> Leftover);

    private static async Task<HttpHeaderReadResult?> ReadHttpHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(HeaderReadTimeout);

        var buf = new byte[4096];
        var total = 0;

        while (true)
        {
            if (total == buf.Length)
            {
                if (buf.Length >= MaxHeaderBytes)
                    throw new IOException("HTTP header vượt quá 32 KB.");
                Array.Resize(ref buf, Math.Min(MaxHeaderBytes, buf.Length * 2));
            }

            var read = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), timeoutCts.Token).ConfigureAwait(false);
            if (read == 0)
                return null;

            total += read;
            var headerEnd = FindHeaderEnd(buf.AsSpan(0, total));
            if (headerEnd >= 0)
            {
                var headerText = Encoding.Latin1.GetString(buf, 0, headerEnd);
                var bodyStart = headerEnd + 4;
                var leftoverLen = total - bodyStart;
                var leftover = leftoverLen > 0 ? buf.AsMemory(bodyStart, leftoverLen).ToArray() : Array.Empty<byte>();
                return new HttpHeaderReadResult(headerText, leftover);
            }
        }
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> span)
    {
        for (var i = 0; i <= span.Length - 4; i++)
        {
            if (span[i] == '\r' && span[i + 1] == '\n' && span[i + 2] == '\r' && span[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static (string Method, string Target, string Version, List<(string Name, string Value)> Headers) ParseRequestLineAndHeaders(string headerText)
    {
        var lines = headerText.Split("\r\n");
        var headers = new List<(string, string)>();
        if (lines.Length == 0) return ("", "", "", headers);

        var reqParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (reqParts.Length < 3) return ("", "", "", headers);

        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            headers.Add((line[..colon].Trim(), line[(colon + 1)..].Trim()));
        }

        return (reqParts[0], reqParts[1], reqParts[2], headers);
    }

    private static (string Host, int Port) ParseHostPort(string target, int defaultPort)
    {
        var s = target.Trim();
        if (s.StartsWith('['))
        {
            var close = s.IndexOf(']');
            if (close < 0) return ("", 0);
            var host = s[1..close];
            var rest = s[(close + 1)..];
            if (rest.StartsWith(':') && int.TryParse(rest[1..], out var p6))
                return (host, p6);
            return (host, defaultPort);
        }

        var colon = s.LastIndexOf(':');
        if (colon > 0 && int.TryParse(s[(colon + 1)..], out var p))
            return (s[..colon], p);
        return (s, defaultPort);
    }

    private static (string Host, int Port) ExtractPlainHttpTarget(string target, List<(string Name, string Value)> headers)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            return (uri.Host, uri.Port > 0 ? uri.Port : 80);

        var hostHeader = headers.FirstOrDefault(h => string.Equals(h.Name, "Host", StringComparison.OrdinalIgnoreCase)).Value;
        return string.IsNullOrWhiteSpace(hostHeader) ? ("", 0) : ParseHostPort(hostHeader, 80);
    }

    private static byte[] BuildHttpProxyForwardHeader(
        string method,
        string target,
        string version,
        List<(string Name, string Value)> headers,
        ProxyLease lease)
    {
        var sb = new StringBuilder();
        sb.Append(method).Append(' ').Append(target).Append(' ').Append(version).Append("\r\n");
        foreach (var (name, value) in headers)
        {
            if (string.Equals(name, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase)) continue;
            sb.Append(name).Append(": ").Append(value).Append("\r\n");
        }
        if (lease.HasCredentials)
        {
            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{lease.User}:{lease.Pass}"));
            sb.Append("Proxy-Authorization: Basic ").Append(auth).Append("\r\n");
        }
        sb.Append("\r\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static byte[] BuildSocksForwardHeader(
        string method,
        string target,
        string version,
        List<(string Name, string Value)> headers)
    {
        var relativeTarget = Uri.TryCreate(target, UriKind.Absolute, out var uri)
            ? uri.PathAndQuery
            : target;
        var sb = new StringBuilder();
        sb.Append(method).Append(' ').Append(relativeTarget).Append(' ').Append(version).Append("\r\n");
        foreach (var (name, value) in headers)
        {
            if (string.Equals(name, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(name, "Proxy-Connection", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(name, "Connection", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(name, "Keep-Alive", StringComparison.OrdinalIgnoreCase)) continue;
            sb.Append(name).Append(": ").Append(value).Append("\r\n");
        }
        // Không cho Brave tái sử dụng socket SOCKS5 đã nối cứng tới host A sang host B.
        sb.Append("Connection: close\r\n");
        sb.Append("\r\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private sealed class SharedActivity
    {
        public long LastTicks = Environment.TickCount64;
        public void Touch() => Volatile.Write(ref LastTicks, Environment.TickCount64);
        public long ElapsedMs() => Math.Max(0, Environment.TickCount64 - Volatile.Read(ref LastTicks));
    }

    private async Task PumpBidirectionalAsync(
        ActiveTunnel tunnel,
        TcpClient client,
        NetworkStream clientStream,
        TcpClient upstream,
        NetworkStream upstreamStream,
        CancellationToken ct)
    {
        using var halfCloseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var halfCloseFlag = 0;
        var activity = new SharedActivity();

        void ArmHalfCloseTimeout()
        {
            if (Interlocked.CompareExchange(ref halfCloseFlag, 1, 0) == 0 && _opt.HalfCloseTimeout > TimeSpan.Zero)
            {
                try { halfCloseCts.CancelAfter(_opt.HalfCloseTimeout); }
                catch (ObjectDisposedException) { }
            }
        }

        var c2u = CopyOneWayAsync(tunnel, clientStream, upstreamStream, upstream, activity, ArmHalfCloseTimeout, halfCloseCts.Token);
        var u2c = CopyOneWayAsync(tunnel, upstreamStream, clientStream, client, activity, ArmHalfCloseTimeout, halfCloseCts.Token);
        await Task.WhenAll(c2u, u2c).ConfigureAwait(false);
    }

    private async Task CopyOneWayAsync(
        ActiveTunnel tunnel,
        NetworkStream src,
        NetworkStream dst,
        TcpClient dstTcp,
        SharedActivity activity,
        Action onCleanEof,
        CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(32 * 1024);
        var idleTimeout = _opt.TunnelIdleTimeout;
        var idleTimeoutMs = idleTimeout > TimeSpan.Zero ? (long)idleTimeout.TotalMilliseconds : 0;
        try
        {
            while (true)
            {
                int read;
                if (idleTimeoutMs > 0)
                {
                    var remainingMs = idleTimeoutMs - activity.ElapsedMs();
                    if (remainingMs <= 0)
                    {
                        tunnel.CancelAndClose();
                        return;
                    }

                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(TimeSpan.FromMilliseconds(remainingMs));
                    try
                    {
                        read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // Chiều ngược lại vẫn còn truyền dữ liệu (vd đang upload .mp4 lớn > 5 phút) → tiếp tục đợi.
                        if (activity.ElapsedMs() < idleTimeoutMs)
                            continue;
                        tunnel.CancelAndClose();
                        return;
                    }
                }
                else
                {
                    read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                }

                if (read == 0)
                {
                    try { dstTcp.Client.Shutdown(SocketShutdown.Send); } catch { }
                    onCleanEof();
                    return;
                }

                activity.Touch();
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                activity.Touch();
            }
        }
        catch (OperationCanceledException)
        {
            tunnel.CancelAndClose();
        }
        catch (IOException)
        {
            tunnel.CancelAndClose();
        }
        catch (SocketException)
        {
            tunnel.CancelAndClose();
        }
        catch (ObjectDisposedException)
        {
            tunnel.CancelAndClose();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string BuildEndpointKey(ProxyLease lease) =>
        $"{lease.SchemeText}://{lease.HostForUri.ToLowerInvariant()}:{lease.Port}";

    private static async Task SendSimpleErrorAsync(NetworkStream stream, string status, CancellationToken ct)
    {
        try
        {
            var statusLine = status.StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase) ? status : $"HTTP/1.1 {status}";
            var bytes = Encoding.Latin1.GetBytes($"{statusLine}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch { }
    }

    private static void SafeClose(TcpClient? tcp)
    {
        if (tcp is null) return;
        try { tcp.Close(); } catch { }
        try { tcp.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _leaseManager.SlotLeaseUpdated -= OnSlotLeaseUpdated; } catch { }
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        foreach (var kv in _activeTunnels)
        {
            if (_activeTunnels.TryRemove(kv.Key, out var tunnel))
                tunnel.Dispose();
        }
        try { _cts.Dispose(); } catch { }
    }
}
