using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.Proxy;

namespace Shopee.Suite.Modules.Settings;

/// <summary>
/// ViewModel cho tab <c>Cài đặt → Proxy</c>: cấu hình kho Proxy dùng chung cho Gắn video (Product Man)
/// và Scrape Data (Harvest). Hỗ trợ kiểm tra cú pháp tức thì (không lộ mật khẩu), tự đồng bộ khi không
/// có thay đổi chưa lưu, và test từng proxy an toàn (không xoay nhầm IP khi gặp rate-limit/timeout).
/// </summary>
public sealed partial class ProxySettingsViewModel : ObservableObject, IDisposable
{
    public const string StaticAuthWarning =
        "Proxy tĩnh có user/pass: Gắn video hỗ trợ đầy đủ qua relay nội bộ; Scrape Data truyền trực tiếp cho Brave nên không tự điền user/pass.";

    private readonly SharedProxyConfigStore _store;
    private readonly SellerKiotApi? _injectedKiotApi;
    private readonly Func<string, int, int, Task<bool>>? _tcpProbe;
    private readonly Action<Action> _dispatch;
    private bool _loading;
    private bool _isDirty;
    private bool _disposed;

    [ObservableProperty] private string _proxyText = "";
    [ObservableProperty] private string _selectedRegion = "random";
    [ObservableProperty] private string _selectedProxyType = "http";
    [ObservableProperty] private bool _chonTabProxy;
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private string _validationError = "";
    [ObservableProperty] private string _warningText = "";
    [ObservableProperty] private string _savedMessage = "";
    [ObservableProperty] private bool _isSavedError;
    [ObservableProperty] private string _testResultText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestProxiesCommand))]
    private bool _isTesting;

    public string[] RegionOptions { get; } = ["random", "bac", "trung", "nam"];
    public string[] ProxyTypeOptions { get; } = ["http", "socks5"];
    public string ConfigPath => _store.FilePath;
    public bool IsDirty => _isDirty;
    private bool CanTestProxies => !IsTesting;

    public ProxySettingsViewModel(
        SharedProxyConfigStore? store = null,
        SellerKiotApi? kiotApi = null,
        Func<string, int, int, Task<bool>>? tcpProbe = null,
        Action<Action>? dispatch = null)
    {
        _store = store ?? SharedProxyConfigStore.Shared;
        _injectedKiotApi = kiotApi;
        _tcpProbe = tcpProbe;
        _dispatch = dispatch ?? Shopee.Suite.Services.UiThread.Post;

        LoadFromStore();
        _store.Changed += OnStoreChanged;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _store.Changed -= OnStoreChanged;
    }

    private void OnStoreChanged()
    {
        if (_disposed || _loading || _isDirty) return;

        _dispatch(() =>
        {
            if (!_disposed && !_loading && !_isDirty) LoadFromStore();
        });
    }

    partial void OnProxyTextChanged(string value)
    {
        if (!_loading) _isDirty = true;
        RefreshValidation();
    }

    partial void OnSelectedRegionChanged(string value)
    {
        if (!_loading) _isDirty = true;
    }

    partial void OnSelectedProxyTypeChanged(string value)
    {
        if (!_loading) _isDirty = true;
        RefreshValidation();
    }

    private ProxyScheme CurrentScheme =>
        string.Equals(SharedProxyConfig.NormalizeProxyType(SelectedProxyType), "socks5", StringComparison.Ordinal)
            ? ProxyScheme.Socks5
            : ProxyScheme.Http;

    private void LoadFromStore()
    {
        _loading = true;
        try
        {
            var cfg = _store.Current;
            SelectedRegion = SharedProxyConfig.NormalizeRegion(cfg.Region);
            SelectedProxyType = SharedProxyConfig.NormalizeProxyType(cfg.ProxyType);
            ProxyText = string.Join(Environment.NewLine, cfg.Entries);
            _isDirty = false;
            RefreshValidation();

            if (_store.LoadError is not null)
            {
                IsSavedError = true;
                SavedMessage = _store.LoadError;
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshValidation()
    {
        var parsed = SharedProxyEntryParser.ParseText(ProxyText, CurrentScheme);
        if (!parsed.Ok)
        {
            SummaryText = parsed.Entries.Count > 0
                ? $"Có {parsed.Errors.Count} dòng lỗi cú pháp · {parsed.Entries.Count} dòng hợp lệ."
                : $"Có {parsed.Errors.Count} dòng lỗi cú pháp — chưa thể lưu.";
            ValidationError = string.Join(Environment.NewLine, parsed.Errors);
        }
        else if (parsed.Entries.Count == 0)
        {
            SummaryText = "Đang để trống — Gắn video chạy trực tiếp qua IP của máy.";
            ValidationError = "";
        }
        else
        {
            SummaryText = $"Hợp lệ: {parsed.Entries.Count} dòng ({parsed.KiotCount} KiotProxy key, {parsed.StaticCount} proxy tĩnh)";
            ValidationError = "";
        }

        var warnings = new List<string>();
        var hasSocks5Auth = parsed.Entries.Any(e => e.IsSocks5WithAuth);
        var hasAnyStaticAuth = parsed.Entries.Any(e => e.StaticLease?.HasCredentials == true);
        if (hasSocks5Auth)
            warnings.Add(SharedProxyEntryParser.Socks5AuthWarning);
        if (hasAnyStaticAuth)
            warnings.Add(StaticAuthWarning);

        WarningText = warnings.Count > 0
            ? string.Join(Environment.NewLine, warnings)
            : "";
    }

    [RelayCommand]
    private void Save()
    {
        var parsed = SharedProxyEntryParser.ParseText(ProxyText, CurrentScheme);
        if (!parsed.Ok)
        {
            IsSavedError = true;
            SavedMessage = $"Chưa lưu: có {parsed.Errors.Count} dòng lỗi cú pháp — sửa rồi lưu lại.";
            return;
        }

        var next = new SharedProxyConfig
        {
            Version = 1,
            Entries = parsed.Entries.Select(e => e.NormalizedText).ToList(),
            Region = SharedProxyConfig.NormalizeRegion(SelectedRegion),
            ProxyType = SharedProxyConfig.NormalizeProxyType(SelectedProxyType),
        };

        _loading = true;
        try
        {
            if (_store.Save(next))
            {
                ProxyText = string.Join(Environment.NewLine, next.Entries);
                SelectedRegion = next.Region;
                SelectedProxyType = next.ProxyType;
                _isDirty = false;
                RefreshValidation();
                IsSavedError = false;
                SavedMessage = next.Entries.Count == 0
                    ? "Đã lưu cấu hình rỗng — chạy qua IP máy."
                    : $"Đã lưu cấu hình Proxy ({next.Entries.Count} proxy) — áp dụng cho lượt chạy tiếp theo.";
            }
            else
            {
                IsSavedError = true;
                SavedMessage = _store.LoadError ?? "Lưu cấu hình Proxy thất bại.";
            }
        }
        finally
        {
            _loading = false;
        }
    }

    [RelayCommand]
    private void Reload()
    {
        _store.Reload();
        LoadFromStore();
        TestResultText = "";
        if (_store.LoadError is null)
        {
            IsSavedError = false;
            SavedMessage = $"Đã nạp lại cấu hình Proxy ({_store.Count} proxy).";
        }
    }

    private static bool IsProxyNotFound(KiotCallResult r) =>
        r.ErrorCode?.Contains("PROXY_NOT_FOUND", StringComparison.OrdinalIgnoreCase) == true
        || r.ErrorMessage?.Contains("PROXY_NOT_FOUND", StringComparison.OrdinalIgnoreCase) == true;

    [RelayCommand(CanExecute = nameof(CanTestProxies))]
    private async Task TestProxiesAsync(CancellationToken ct = default)
    {
        if (IsTesting) return;

        var parsed = SharedProxyEntryParser.ParseText(ProxyText, CurrentScheme);
        if (!parsed.Ok)
        {
            TestResultText = "Sửa các dòng lỗi cú pháp trước khi kiểm tra.";
            return;
        }

        if (parsed.Entries.Count == 0)
        {
            TestResultText = "Danh sách trống — Gắn video chạy trực tiếp qua IP của máy.";
            return;
        }

        IsTesting = true;
        TestResultText = $"Đang kiểm tra {parsed.Entries.Count} proxy…";

        HttpClient? ownedHttp = null;
        try
        {
            var kiotApi = _injectedKiotApi;
            if (kiotApi is null && parsed.KiotCount > 0)
            {
                ownedHttp = SellerKiotApi.CreateHttpClient();
                kiotApi = new SellerKiotApi(ownedHttp);
            }

            var lines = new List<string>(parsed.Entries.Count);
            foreach (var entry in parsed.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Kind == SharedProxyEntryKind.Kiot && !string.IsNullOrEmpty(entry.KiotKey))
                {
                    var cur = await kiotApi!.CurrentAsync(entry.KiotKey, ct).ConfigureAwait(true);
                    // Chỉ gọi /new khi /current báo rõ key chưa có proxy (PROXY_NOT_FOUND).
                    // RATE_LIMIT / TIME_TO_CHANGE / lỗi mạng giữ nguyên lỗi, KHÔNG xoay nhầm IP của job đang chạy.
                    if (!cur.Ok && !cur.IsKeyDead && IsProxyNotFound(cur))
                    {
                        cur = await kiotApi.NewAsync(entry.KiotKey, SharedProxyConfig.NormalizeRegion(SelectedRegion), ct).ConfigureAwait(true);
                    }

                    if (cur.Ok && cur.Data is not null)
                    {
                        var ip = cur.Data.RealIp ?? cur.Data.Http ?? cur.Data.Socks5 ?? "OK";
                        var ttlNote = cur.Data.TtlSeconds is int ttl and > 0
                            ? $" (còn ~{Math.Max(1, (int)Math.Round(ttl / 60.0))} phút)"
                            : "";
                        lines.Add($"Dòng #{entry.LineNumber} ({entry.DescribeMasked()}): OK — IP {ip}{ttlNote}");
                    }
                    else
                    {
                        lines.Add($"Dòng #{entry.LineNumber} ({entry.DescribeMasked()}): LỖI — {cur.Describe()}");
                    }
                }
                else if (entry.StaticLease is { } lease)
                {
                    var alive = await ProbeStaticAsync(lease, 2500).ConfigureAwait(true);
                    lines.Add(alive
                        ? $"Dòng #{entry.LineNumber} ({entry.DescribeMasked()}): OK — kết nối TCP tới cổng proxy thành công."
                        : $"Dòng #{entry.LineNumber} ({entry.DescribeMasked()}): LỖI — không kết nối được TCP tới proxy.");
                }
            }

            TestResultText = string.Join(Environment.NewLine, lines);
        }
        catch (OperationCanceledException)
        {
            TestResultText = "Đã huỷ kiểm tra proxy.";
        }
        catch (Exception ex)
        {
            TestResultText = $"Lỗi kiểm tra proxy: {ex.Message}";
        }
        finally
        {
            ownedHttp?.Dispose();
            IsTesting = false;
        }
    }

    private async Task<bool> ProbeStaticAsync(ProxyLease lease, int timeoutMs)
    {
        if (_tcpProbe is not null)
            return await _tcpProbe(lease.Host, lease.Port, timeoutMs).ConfigureAwait(true);

        if (!lease.Host.Contains(':'))
            return await KiotProxyClient.IsProxyAliveAsync(lease.ServerArg, timeoutMs).ConfigureAwait(true);

        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await tcp.ConnectAsync(lease.Host, lease.Port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
