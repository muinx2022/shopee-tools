namespace Shopee.Core.Proxy;

/// <summary>Kết quả lấy proxy từ kiotproxy.</summary>
public readonly record struct KiotResult(string? Proxy, string? Ip, long NextChangeAtMs, string? Error);

/// <summary>
/// Lấy proxy từ kiotproxy. <see cref="FetchNewAsync"/> gọi /proxies/new để xoay IP — chỉ thực
/// sự đổi IP khi đã qua mốc <c>nextRequestAt</c> của key (ProxyPool tự gate theo mốc này).
/// </summary>
public static class KiotProxyClient
{
    // Dùng chung 1 HttpClient: tạo mới mỗi lần gọi (mỗi account/mỗi lane) gây cạn socket/TIME_WAIT.
    // Gửi User-Agent để tránh bị Cloudflare của KiotProxy chặn 403 Forbidden.
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");
        return client;
    }

    public static async Task<KiotResult> FetchNewAsync(
        string key, CancellationToken ct = default, string proxyType = "http")
    {
        if (string.IsNullOrWhiteSpace(key))
            return new KiotResult(null, null, 0, "key rỗng");

        var url = $"https://api.kiotproxy.com/api/v1/proxies/new?key={Uri.EscapeDataString(key)}&region=random";
        return await TryFetchAsync(url, proxyType, ct).ConfigureAwait(false);
    }

    /// <summary>Lấy proxy đang gán với key (không xoay) — dùng khi key chưa tới giờ đổi.</summary>
    public static async Task<KiotResult> FetchCurrentAsync(
        string key, CancellationToken ct = default, string proxyType = "http")
    {
        if (string.IsNullOrWhiteSpace(key))
            return new KiotResult(null, null, 0, "key rỗng");

        var url = $"https://api.kiotproxy.com/api/v1/proxies/current?key={Uri.EscapeDataString(key)}";
        return await TryFetchAsync(url, proxyType, ct).ConfigureAwait(false);
    }

    private static async Task<KiotResult> TryFetchAsync(
        string url, string proxyType, CancellationToken ct)
    {
        string response;
        try
        {
            response = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new KiotResult(null, null, 0, ex.Message);
        }

        try
        {
            using var doc = JsonDocument.Parse(response);
            var root = doc.RootElement;
            if (root.TryGetProperty("success", out var successProp) && !successProp.GetBoolean())
            {
                var message = root.TryGetProperty("message", out var msg) ? msg.GetString() : null;
                return new KiotResult(null, null, 0, message ?? "kiotproxy success=false.");
            }

            var data = root.TryGetProperty("data", out var dataProp) ? dataProp : root;
            var nextChangeAt = data.TryGetProperty("nextRequestAt", out var nr) && nr.TryGetInt64(out var n) ? n : 0;
            var ip = data.TryGetProperty("realIpAddress", out var ipEl) ? ipEl.GetString() : null;

            var fieldName = string.Equals(proxyType, "socks5", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
            if (data.TryGetProperty(fieldName, out var proxyProp))
            {
                var proxy = proxyProp.GetString();
                if (!string.IsNullOrWhiteSpace(proxy))
                {
                    ip ??= proxy.Split(':')[0];
                    return new KiotResult($"{fieldName}://{proxy}", ip, nextChangeAt, null);
                }
            }

            if (!data.TryGetProperty("host", out var hostProp))
                return new KiotResult(null, null, nextChangeAt, "kiotproxy không trả về host/proxy.");
            var host = hostProp.GetString();
            if (string.IsNullOrWhiteSpace(host))
                return new KiotResult(null, null, nextChangeAt, "kiotproxy trả về host rỗng.");

            var portField = string.Equals(fieldName, "socks5", StringComparison.OrdinalIgnoreCase) ? "socks5Port" : "httpPort";
            if (!data.TryGetProperty(portField, out var portProp))
                return new KiotResult(null, null, nextChangeAt, $"kiotproxy không trả về {portField}.");

            ip ??= host;
            return new KiotResult($"{fieldName}://{host}:{portProp.GetInt32()}", ip, nextChangeAt, null);
        }
        catch (JsonException)
        {
            return new KiotResult(null, null, 0, response);
        }
    }

    // ──────────────────────────────────────────────────────────────────────────────
    //  API Dictionary (đầy đủ field cho fingerprint) — gộp từ KiotProxyService của MultiBrave
    // ──────────────────────────────────────────────────────────────────────────────
    //  Khác API KiotResult ở trên: trả NGUYÊN VẸN data (host/http/socks5/realIpAddress…) để BuildFingerprint
    //  dựng "vân tay" proxy, và NÉM InvalidOperationException khi lỗi (caller MultiBrave dựa vào chuỗi
    //  "PROXY_NOT_FOUND" / IP hết hạn trong message để phân loại IsProxyExpiredError → fallback /new.
    //  KEY_EXPIRED không đi nhánh đó).
    //  GIỮ NGUYÊN thông điệp lỗi để không phá hợp đồng đó.

    /// <summary>Cấp IP MỚI cho <paramref name="key"/> (gọi /new). Ném nếu key rỗng / API lỗi / success=false.</summary>
    public static async Task<Dictionary<string, object>> GetNewProxyAsync(
        string? key, string? region, Action<string>? log = null)
    {
        key = key?.Trim();
        region = string.IsNullOrWhiteSpace(region) ? "random" : region.Trim();
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Can nhap KiotProxy key.");

        var url = $"https://api.kiotproxy.com/api/v1/proxies/new?key={Uri.EscapeDataString(key)}&region={Uri.EscapeDataString(region)}";
        log?.Invoke($"Lay proxy: {region}");

        using var response = await Http.GetAsync(url).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"KiotProxy new {(int)response.StatusCode}: {ExtractError(json)}");

        var newResult = ParseProxyResponse(json);
        var now = DateTimeOffset.UtcNow;
        CurrentProxyCache[key] = new CachedCurrentProxy { Data = newResult, FetchedAt = now };
        KeyLeaseExpiresAt[key] = ComputeLeaseExpiry(newResult, now, DefaultLeaseLifetime);
        return newResult;
    }

    /// <summary>Lấy IP HIỆN HÀNH (sticky ~30') của <paramref name="key"/> (gọi /current). Ném nếu key chưa
    /// kích hoạt / IP hết hạn → caller fallback sang <see cref="GetNewProxyAsync"/>.</summary>
    private sealed class CachedCurrentProxy
    {
        public required Dictionary<string, object> Data { get; init; }
        public required DateTimeOffset FetchedAt { get; init; }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CachedCurrentProxy> CurrentProxyCache = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> KeyLeaseExpiresAt = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> KeyGates = new(StringComparer.Ordinal);
    private static readonly TimeSpan CurrentProxyCacheTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CurrentProxyGraceTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DefaultLeaseLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ConservativeCurrentLifetime = TimeSpan.FromMinutes(24);

    /// <summary>True nếu key Kiot đã có mốc hạn sống trong phiên và còn lại &lt;= <paramref name="leadTime"/>.</summary>
    public static bool ShouldProactivelyRenew(string? key, TimeSpan leadTime)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        return KeyLeaseExpiresAt.TryGetValue(key.Trim(), out var expiresAt)
               && expiresAt - DateTimeOffset.UtcNow <= leadTime;
    }

    private static DateTimeOffset ComputeLeaseExpiry(Dictionary<string, object> data, DateTimeOffset now, TimeSpan fallback)
    {
        // Chỉ đọc "ttl" (hạn sống IP tính bằng giây). KHÔNG đọc "ttc" (cooldown đổi IP 60–180s).
        if (TryGetTtlSeconds(data, out var ttlSeconds))
            return now + TimeSpan.FromSeconds(ttlSeconds);
        return now + fallback;
    }

    private static bool TryGetTtlSeconds(Dictionary<string, object> data, out double seconds)
    {
        seconds = 0;
        if (!data.TryGetValue("ttl", out var raw)) return false;
        if (raw is long l && l is > 0 and <= 3600) { seconds = l; return true; }
        if (raw is int i && i is > 0 and <= 3600) { seconds = i; return true; }
        if (raw is double d && d is > 0 and <= 3600) { seconds = d; return true; }
        return false;
    }

    /// <summary>Lấy IP HIỆN HÀNH (sticky ~30') của <paramref name="key"/> (gọi /current). Ném nếu key chưa
    /// kích hoạt / IP hết hạn → caller fallback sang <see cref="GetNewProxyAsync"/>.</summary>
    public static async Task<Dictionary<string, object>> GetCurrentProxyAsync(string? key)
    {
        key = key?.Trim();
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Can nhap KiotProxy key.");

        var now = DateTimeOffset.UtcNow;
        if (CurrentProxyCache.TryGetValue(key, out var cached) && (now - cached.FetchedAt) < CurrentProxyCacheTtl)
        {
            return cached.Data;
        }

        var gate = KeyGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            now = DateTimeOffset.UtcNow;
            if (CurrentProxyCache.TryGetValue(key, out cached) && (now - cached.FetchedAt) < CurrentProxyCacheTtl)
            {
                return cached.Data;
            }

            var url = $"https://api.kiotproxy.com/api/v1/proxies/current?key={Uri.EscapeDataString(key)}";
            using var response = await Http.GetAsync(url).ConfigureAwait(false);
            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var err = ExtractError(json);
                if ((err.Contains("RATE_LIMIT", StringComparison.OrdinalIgnoreCase) ||
                     err.Contains("giới hạn", StringComparison.OrdinalIgnoreCase)) &&
                    CurrentProxyCache.TryGetValue(key, out var graceCached) &&
                    (now - graceCached.FetchedAt) < CurrentProxyGraceTtl)
                {
                    return graceCached.Data;
                }
                throw new InvalidOperationException($"KiotProxy current {(int)response.StatusCode}: {err}");
            }

            var result = ParseProxyResponse(json);
            var fetchedAt = DateTimeOffset.UtcNow;
            CurrentProxyCache[key] = new CachedCurrentProxy { Data = result, FetchedAt = fetchedAt };
            if (TryGetTtlSeconds(result, out var ttlSeconds))
                KeyLeaseExpiresAt[key] = fetchedAt + TimeSpan.FromSeconds(ttlSeconds);
            else if (!KeyLeaseExpiresAt.ContainsKey(key))
                KeyLeaseExpiresAt[key] = fetchedAt + ConservativeCurrentLifetime;
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Thoát Proxy ra khỏi Key hiện tại (gọi /proxies/out theo tài liệu mục 4 của KiotProxy).</summary>
    public static async Task<bool> ReleaseProxyAsync(string? key, Action<string>? log = null)
    {
        key = key?.Trim();
        if (string.IsNullOrWhiteSpace(key)) return false;

        CurrentProxyCache.TryRemove(key, out _);
        KeyLeaseExpiresAt.TryRemove(key, out _);

        var url = $"https://api.kiotproxy.com/api/v1/proxies/out?key={Uri.EscapeDataString(key)}";
        log?.Invoke($"KiotProxy /out: Giải phóng proxy cho key {key[..Math.Min(8, key.Length)]}…");
        try
        {
            using var response = await Http.GetAsync(url).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Lỗi KiotProxy /out: {ex.Message}");
            return false;
        }
    }

    /// <summary>Xoá proxy khỏi cache bộ nhớ (bắt buộc lần sau phải truy vấn lại API).</summary>
    public static void InvalidateCache(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            var k = key.Trim();
            CurrentProxyCache.TryRemove(k, out _);
            KeyLeaseExpiresAt.TryRemove(k, out _);
        }
    }

    /// <summary>
    /// Kiểm tra nhanh kết nối TCP (socket probe ~2s) tới proxy endpoint trước khi đưa cho trình duyệt Brave.
    /// Giúp phát hiện sớm proxy bị sập / từ chối kết nối, tránh Brave bị mở lên với màn hình 'No internet'.
    /// </summary>
    public static async Task<bool> IsProxyAliveAsync(string? proxyServer, int timeoutMs = 2500)
    {
        if (string.IsNullOrWhiteSpace(proxyServer)) return false;
        var s = proxyServer.Trim();
        if (s.Contains("://"))
            s = s.Split(new[] { "://" }, 2, StringSplitOptions.None)[1];

        var parts = s.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[1], out var port))
            return false;
        var host = parts[0];

        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string BuildProxyServer(Dictionary<string, object> proxy, string selectedType)
    {
        var type = (selectedType ?? "http").Trim().ToLowerInvariant();
        string? value = type == "socks5"
            ? proxy.TryGetValue("socks5", out var s) ? s?.ToString() : null
            : proxy.TryGetValue("http", out var h) ? h?.ToString() : null;

        value ??= proxy.TryGetValue("http", out var hf) ? hf?.ToString() : null;
        value ??= proxy.TryGetValue("socks5", out var sf) ? sf?.ToString() : null;

        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("KiotProxy khong tra ve endpoint.");

        return value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               value.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase)
            ? value
            : $"{(type == "socks5" ? "socks5" : "http")}://{value}";
    }

    public static string BuildFingerprint(Dictionary<string, object> proxy)
    {
        static string Get(Dictionary<string, object> p, string k) =>
            p.TryGetValue(k, out var v) ? v?.ToString() ?? "" : "";
        return string.Join("|", Get(proxy, "realIpAddress"), Get(proxy, "host"),
            Get(proxy, "http"), Get(proxy, "socks5"));
    }

    private static Dictionary<string, object> ParseProxyResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("success", out var s) || !s.GetBoolean())
        {
            var msg = root.TryGetProperty("message", out var m) ? m.GetString() : null;
            var err = root.TryGetProperty("error", out var e) ? e.GetString() : null;
            throw new InvalidOperationException(msg ?? err ?? "KiotProxy tra ve loi.");
        }

        return ParseProxyData(root.GetProperty("data"));
    }

    private static Dictionary<string, object> ParseProxyData(JsonElement data)
    {
        var proxy = new Dictionary<string, object>();
        foreach (var prop in data.EnumerateObject())
        {
            proxy[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                JsonValueKind.Number => prop.Value.TryGetInt64(out var i) ? i : prop.Value.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => prop.Value.ToString() ?? string.Empty,
            };
        }
        return proxy;
    }

    private static string ExtractError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var parts = new List<string>();
            if (root.TryGetProperty("message", out var m) && !string.IsNullOrWhiteSpace(m.GetString()))
                parts.Add(m.GetString()!);
            if (root.TryGetProperty("error", out var e) && !string.IsNullOrWhiteSpace(e.GetString()))
                parts.Add(e.GetString()!);
            if (parts.Count > 0)
                return string.Join(" | ", parts);
        }
        catch { }

        return string.IsNullOrWhiteSpace(json) ? "Loi khong xac dinh." : json.Trim();
    }
}
