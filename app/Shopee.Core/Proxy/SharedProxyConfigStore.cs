using Shopee.Core.Accounts;
using Shopee.Core.Infrastructure;
using Shopee.Core.MassUpload.Seller;

namespace Shopee.Core.Proxy;

public enum SharedProxyEntryKind
{
    Kiot,
    Static,
}

/// <summary>Cấu hình proxy dùng chung giữa Gắn video (Product Man) và Scrape Data (Harvest).</summary>
public sealed class SharedProxyConfig
{
    public static readonly string[] AllowedRegions = ["random", "bac", "trung", "nam"];
    public static readonly string[] AllowedProxyTypes = ["http", "socks5"];

    public int Version { get; set; } = 1;
    public List<string> Entries { get; set; } = [];
    public string Region { get; set; } = "random";
    public string ProxyType { get; set; } = "http";

    public SharedProxyConfig Clone() => new()
    {
        Version = Version <= 0 ? 1 : Version,
        Entries = Entries is null ? [] : [.. Entries],
        Region = NormalizeRegion(Region),
        ProxyType = NormalizeProxyType(ProxyType),
    };

    public static string NormalizeRegion(string? region)
    {
        var r = (region ?? "").Trim().ToLowerInvariant();
        return Array.IndexOf(AllowedRegions, r) >= 0 ? r : "random";
    }

    public static string NormalizeProxyType(string? proxyType)
    {
        var t = (proxyType ?? "").Trim().ToLowerInvariant();
        return Array.IndexOf(AllowedProxyTypes, t) >= 0 ? t : "http";
    }

    public ProxyScheme DefaultScheme =>
        string.Equals(NormalizeProxyType(ProxyType), "socks5", StringComparison.Ordinal)
            ? ProxyScheme.Socks5
            : ProxyScheme.Http;
}

/// <summary>Một dòng proxy đã phân tích và chuẩn hoá.</summary>
public sealed record SharedProxyEntry(
    int LineNumber,
    SharedProxyEntryKind Kind,
    string NormalizedText,
    string? KiotKey,
    ProxyLease? StaticLease,
    bool IsSocks5WithAuth = false)
{
    public string DescribeMasked()
    {
        if (Kind == SharedProxyEntryKind.Kiot)
            return $"Kiot …{SellerAccountStore.Tail(KiotKey ?? "")}";
        return StaticLease?.ToString() ?? "proxy tĩnh";
    }
}

/// <summary>Kết quả phân tích danh sách dòng proxy.</summary>
public sealed record SharedProxyParseResult(
    IReadOnlyList<SharedProxyEntry> Entries,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool Ok => Errors.Count == 0;
    public int KiotCount => Entries.Count(e => e.Kind == SharedProxyEntryKind.Kiot);
    public int StaticCount => Entries.Count(e => e.Kind == SharedProxyEntryKind.Static);
}

/// <summary>
/// Phân tích và kiểm tra danh sách dòng proxy dùng chung (KiotProxy key hoặc proxy tĩnh).
/// Không bao giờ in lại nội dung dòng lỗi thô ra câu báo lỗi để tránh lộ mật khẩu.
/// </summary>
public static class SharedProxyEntryParser
{
    public const string Socks5AuthWarning =
        "SOCKS5 có user/pass: Gắn video hỗ trợ đầy đủ; Scrape Data cần HTTP hoặc SOCKS5 không mật khẩu.";

    public static SharedProxyParseResult ParseText(string? text, ProxyScheme defaultScheme = ProxyScheme.Http)
    {
        if (string.IsNullOrEmpty(text))
            return new SharedProxyParseResult([], [], []);

        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        return ParseLines(lines, defaultScheme);
    }

    public static SharedProxyParseResult ParseLines(IEnumerable<string?>? lines, ProxyScheme defaultScheme = ProxyScheme.Http)
    {
        var entries = new List<SharedProxyEntry>();
        var errors = new List<string>();
        var warnings = new List<string>();
        var seenKiot = new HashSet<string>(StringComparer.Ordinal);
        var seenStatic = new HashSet<string>(StringComparer.Ordinal);
        var hasSocks5Auth = false;

        var lineNo = 0;
        foreach (var raw in lines ?? [])
        {
            lineNo++;
            var trimmed = ProxyHostRules.TrimInvisible(raw ?? "");
            if (trimmed.Length == 0) continue;

            if (LooksLikeStatic(trimmed))
            {
                if (!TryParseStaticEntry(trimmed, defaultScheme, out var lease, out var isSocks5Auth, out var err))
                {
                    errors.Add($"Dòng {lineNo}: {err}");
                    continue;
                }

                var canonical = BuildStaticCanonicalKey(lease!);
                if (!seenStatic.Add(canonical)) continue;

                if (isSocks5Auth) hasSocks5Auth = true;
                entries.Add(new SharedProxyEntry(
                    lineNo,
                    SharedProxyEntryKind.Static,
                    trimmed,
                    KiotKey: null,
                    StaticLease: lease,
                    IsSocks5WithAuth: isSocks5Auth));
            }
            else
            {
                if (trimmed.Any(char.IsWhiteSpace) || ProxyHostRules.HasControlOrInvisible(trimmed))
                {
                    errors.Add($"Dòng {lineNo}: KiotProxy key chứa ký tự không hợp lệ.");
                    continue;
                }

                if (!seenKiot.Add(trimmed)) continue;

                entries.Add(new SharedProxyEntry(
                    lineNo,
                    SharedProxyEntryKind.Kiot,
                    trimmed,
                    KiotKey: trimmed,
                    StaticLease: null));
            }
        }

        if (hasSocks5Auth)
            warnings.Add(Socks5AuthWarning);

        return new SharedProxyParseResult(entries, errors, warnings);
    }

    /// <summary>
    /// Nhận diện nhanh dòng proxy tĩnh: có <c>://</c>, mở đầu <c>[</c>, có khoảng trắng/tab (<c>host port [user pass]</c>),
    /// có dấu <c>:</c> kèm cổng số ở đầu/cuối (hoặc sau <c>@</c> cuối), hoặc có từ 2 dấu <c>:</c> trở lên
    /// (bắt cả dạng gõ ngược <c>user:pass:host:port</c> để tránh coi nhầm là Kiot key).
    /// </summary>
    public static bool LooksLikeStatic(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        if (s.Contains("://", StringComparison.Ordinal)) return true;
        if (s.StartsWith('[')) return true;
        if (s.Any(char.IsWhiteSpace)) return true;

        if (!s.Contains(':')) return false;

        var at = s.LastIndexOf('@');
        if (at >= 0 && HasNumericPortAfterColon(s[(at + 1)..]))
            return true;

        if (HasNumericPortAfterColon(s))
            return true;

        var lastColon = s.LastIndexOf(':');
        if (lastColon > 0 && lastColon < s.Length - 1 && s[(lastColon + 1)..].All(char.IsAsciiDigit))
            return true;

        return s.Count(c => c == ':') >= 2;
    }

    private static bool HasNumericPortAfterColon(string s)
    {
        var colon = s.IndexOf(':');
        if (colon <= 0 || colon >= s.Length - 1) return false;
        var rest = s[(colon + 1)..];
        var nextColon = rest.IndexOf(':');
        var portPart = nextColon >= 0 ? rest[..nextColon] : rest;
        return portPart.Length > 0 && portPart.All(char.IsAsciiDigit);
    }

    private static bool TryParseStaticEntry(
        string trimmed,
        ProxyScheme defaultScheme,
        out ProxyLease? lease,
        out bool isSocks5WithAuth,
        out string? error)
    {
        isSocks5WithAuth = false;
        if (StaticProxyParser.TryParse(trimmed, defaultScheme, out lease, out error))
            return true;

        if (!string.Equals(error, StaticProxyParser.Socks5WithCredentialsError, StringComparison.Ordinal))
            return false;

        // LocalProxyRelay hỗ trợ đầy đủ RFC 1929 (SOCKS5 có user/pass). Đổi tạm scheme sang Http
        // để tái sử dụng toàn bộ kiểm tra host/port/invisible/reversed-order của StaticProxyParser.
        var sep = trimmed.IndexOf("://", StringComparison.Ordinal);
        var rewritten = sep >= 0 ? "http" + trimmed[sep..] : trimmed;
        if (!StaticProxyParser.TryParse(rewritten, ProxyScheme.Http, out var httpLease, out error) || httpLease is null)
            return false;

        lease = new ProxyLease(ProxyScheme.Socks5, httpLease.Host, httpLease.Port, httpLease.User, httpLease.Pass)
        {
            Source = ProxyLeaseSource.Static,
        };
        isSocks5WithAuth = true;
        error = null;
        return true;
    }

    internal static string BuildStaticCanonicalKey(ProxyLease lease)
    {
        var hostLower = lease.HostForUri.ToLowerInvariant();
        return lease.HasCredentials
            ? $"{lease.SchemeText}://{lease.User}:{lease.Pass}@{hostLower}:{lease.Port}"
            : $"{lease.SchemeText}://{hostLower}:{lease.Port}";
    }
}

/// <summary>
/// Kho cấu hình Proxy dùng chung cho Gắn video (Product Man) và Scrape Data (Harvest).
/// Lưu tại <c>&lt;WorkspaceRoot&gt;\shared\proxy-config.json</c>. Tự động migrate 1 lần từ
/// <c>harvest\accounts.json</c> (chỉ đọc, không xoá dữ liệu cũ) khi file mới chưa tồn tại.
/// </summary>
public sealed class SharedProxyConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static readonly Lazy<SharedProxyConfigStore> _shared = new(() =>
        new SharedProxyConfigStore(
            DefaultPath(),
            () => HarvestAccountRepo.Shared.LoadError is null ? HarvestAccountRepo.Shared.GetProxies() : null,
            subscribeLegacyReimport: true));

    public static SharedProxyConfigStore Shared => _shared.Value;

    public static string DefaultPath() =>
        Path.Combine(SuitePaths.WorkspaceModuleDir("shared"), "proxy-config.json");

    private readonly string _filePath;
    private readonly Func<IReadOnlyList<string>?>? _legacyProxiesProvider;
    private readonly object _lock = new();
    private SharedProxyConfig _config = new();

    /// <summary>Phát khi cấu hình proxy dùng chung đổi (lưu / nạp lại / migrate). Bắn ngoài lock.</summary>
    public event Action? Changed;

    public string FilePath => _filePath;

    /// <summary>Lỗi đọc file gần nhất (file tồn tại nhưng hỏng JSON) — null nếu ổn. Khi có lỗi, Save bị khoá để không ghi đè mất dữ liệu cũ.</summary>
    public string? LoadError { get; private set; }

    public SharedProxyConfigStore(string? filePath = null, Func<IReadOnlyList<string>?>? legacyProxiesProvider = null)
        : this(filePath ?? DefaultPath(), legacyProxiesProvider, subscribeLegacyReimport: false)
    {
    }

    private SharedProxyConfigStore(
        string filePath,
        Func<IReadOnlyList<string>?>? legacyProxiesProvider,
        bool subscribeLegacyReimport)
    {
        _filePath = filePath;
        _legacyProxiesProvider = legacyProxiesProvider;
        Load();
        if (subscribeLegacyReimport)
        {
            HarvestAccountRepo.Shared.Reimported += OnLegacyReimported;
        }
    }

    private void OnLegacyReimported()
    {
        var changed = false;
        lock (_lock)
        {
            if (File.Exists(_filePath) || _config.Entries.Count > 0) return;
            changed = TryMigrateLegacyLocked(saveToDisk: true);
        }
        if (changed) RaiseChanged();
    }

    /// <summary>Bản sao bất biến của cấu hình đang nạp trong bộ nhớ.</summary>
    public SharedProxyConfig Current
    {
        get { lock (_lock) return _config.Clone(); }
    }

    public IReadOnlyList<string> Entries
    {
        get { lock (_lock) return _config.Entries.ToList(); }
    }

    public int Count
    {
        get { lock (_lock) return _config.Entries.Count; }
    }

    public SharedProxyConfig Load()
    {
        lock (_lock)
        {
            return LoadLocked();
        }
    }

    public SharedProxyConfig Reload()
    {
        SharedProxyConfig cfg;
        lock (_lock)
        {
            cfg = LoadLocked();
        }
        RaiseChanged();
        return cfg;
    }

    private SharedProxyConfig LoadLocked()
    {
        LoadError = null;
        if (File.Exists(_filePath))
        {
            var loaded = JsonAtomicFile.TryLoad<SharedProxyConfig>(_filePath, JsonOpts);
            if (loaded is null)
            {
                LoadError = $"Không đọc được {_filePath} (file hỏng?).";
                // Giữ nguyên cấu hình cũ trong bộ nhớ nếu đã có dữ liệu để tránh âm thầm xoá trắng về IP máy.
                return _config.Clone();
            }

            _config = NormalizeConfig(loaded);
            return _config.Clone();
        }

        _config = new SharedProxyConfig();
        TryMigrateLegacyLocked(saveToDisk: true);
        return _config.Clone();
    }

    private bool TryMigrateLegacyLocked(bool saveToDisk)
    {
        if (_legacyProxiesProvider is null) return false;

        IReadOnlyList<string>? legacy;
        try { legacy = _legacyProxiesProvider(); }
        catch { return false; }

        if (legacy is null || legacy.Count == 0) return false;

        var normalized = NormalizeLegacyEntries(legacy);
        if (normalized.Count == 0) return false;

        _config = new SharedProxyConfig
        {
            Version = 1,
            Entries = normalized,
            Region = "random",
            ProxyType = "http",
        };
        if (saveToDisk)
        {
            JsonAtomicFile.Save(_filePath, _config, JsonOpts);
        }
        return true;
    }

    private static List<string> NormalizeLegacyEntries(IEnumerable<string> legacy)
    {
        var result = new List<string>();
        var seenKiot = new HashSet<string>(StringComparer.Ordinal);
        var seenStatic = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in legacy)
        {
            var trimmed = ProxyHostRules.TrimInvisible(raw ?? "");
            if (trimmed.Length == 0) continue;

            if (SharedProxyEntryParser.LooksLikeStatic(trimmed))
            {
                var parsed = SharedProxyEntryParser.ParseLines([trimmed], ProxyScheme.Http);
                if (parsed.Ok && parsed.Entries.Count == 1)
                {
                    var entry = parsed.Entries[0];
                    var key = entry.StaticLease is not null
                        ? SharedProxyEntryParser.BuildStaticCanonicalKey(entry.StaticLease)
                        : entry.NormalizedText;
                    if (seenStatic.Add(key))
                        result.Add(entry.NormalizedText);
                }
                else if (seenStatic.Add(trimmed))
                {
                    result.Add(trimmed);
                }
            }
            else if (seenKiot.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }
        return result;
    }

    private static SharedProxyConfig NormalizeConfig(SharedProxyConfig input)
    {
        var normalized = new SharedProxyConfig
        {
            Version = input.Version <= 0 ? 1 : input.Version,
            Region = SharedProxyConfig.NormalizeRegion(input.Region),
            ProxyType = SharedProxyConfig.NormalizeProxyType(input.ProxyType),
            Entries = [],
        };

        var seenKiot = new HashSet<string>(StringComparer.Ordinal);
        var seenStatic = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in input.Entries ?? [])
        {
            var trimmed = ProxyHostRules.TrimInvisible(raw ?? "");
            if (trimmed.Length == 0) continue;
            if (SharedProxyEntryParser.LooksLikeStatic(trimmed))
            {
                var parsed = SharedProxyEntryParser.ParseLines([trimmed], normalized.DefaultScheme);
                if (parsed.Ok && parsed.Entries.Count == 1)
                {
                    var p = parsed.Entries[0];
                    var key = p.StaticLease is not null
                        ? (p.StaticLease.HasCredentials
                            ? $"{p.StaticLease.SchemeText}://{p.StaticLease.User}:{p.StaticLease.Pass}@{p.StaticLease.HostForUri.ToLowerInvariant()}:{p.StaticLease.Port}"
                            : $"{p.StaticLease.SchemeText}://{p.StaticLease.HostForUri.ToLowerInvariant()}:{p.StaticLease.Port}")
                        : p.NormalizedText;
                    if (seenStatic.Add(key))
                        normalized.Entries.Add(p.NormalizedText);
                }
                else if (seenStatic.Add(trimmed))
                {
                    normalized.Entries.Add(trimmed);
                }
            }
            else if (seenKiot.Add(trimmed))
            {
                normalized.Entries.Add(trimmed);
            }
        }

        return normalized;
    }

    public bool Save(SharedProxyConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var normalized = NormalizeConfig(config);
        bool ok;
        lock (_lock)
        {
            if (LoadError is not null && File.Exists(_filePath))
                return false;

            var prev = _config;
            _config = normalized;
            ok = JsonAtomicFile.Save(_filePath, _config, JsonOpts);
            if (ok)
            {
                LoadError = null;
            }
            else
            {
                _config = prev;
            }
        }
        if (ok) RaiseChanged();
        return ok;
    }

    public bool ReplaceEntries(IEnumerable<string> entries)
    {
        SharedProxyConfig next;
        lock (_lock)
        {
            next = _config.Clone();
            next.Entries = (entries ?? []).ToList();
        }
        return Save(next);
    }

    /// <summary>
    /// Chọn proxy xoay vòng cho một tài khoản Harvest theo vị trí active trong danh sách tài khoản.
    /// Trả <c>null</c> nếu kho rỗng hoặc không tìm thấy tài khoản active.
    /// </summary>
    public (string KiotKey, string Manual, string Region, string ProxyType)? ProxyForHarvestAccount(
        string accountId,
        IReadOnlyList<ShopeeAccount>? accountsOverride = null)
    {
        if (string.IsNullOrEmpty(accountId)) return null;
        var accounts = accountsOverride ?? AccountStore.Shared.Accounts;
        var idx = -1;
        var pos = 0;
        for (var i = 0; i < accounts.Count; i++)
        {
            if (accounts[i].Disabled) continue;
            if (string.Equals(accounts[i].Id, accountId, StringComparison.Ordinal))
            {
                idx = pos;
                break;
            }
            pos++;
        }
        if (idx < 0) return null;

        string entry;
        string region;
        string proxyType;
        lock (_lock)
        {
            if (_config.Entries.Count == 0) return null;
            entry = _config.Entries[idx % _config.Entries.Count];
            region = _config.Region;
            proxyType = _config.ProxyType;
        }

        return SharedProxyEntryParser.LooksLikeStatic(entry) || ProxyPool.IsDirectProxy(entry)
            ? ("", entry, region, proxyType)
            : (entry, "", region, proxyType);
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch { /* người nghe hỏng không được làm vỡ store */ }
    }
}
