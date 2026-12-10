using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.Infrastructure;
using Shopee.Workspace.Infrastructure;

namespace Shopee.Workspace.Modules.Harvest;

/// <summary>Cổng ĐỌC Hub của app (tách để test không đụng file thật / kết nối thật). Harvest KHÔNG có cấu hình Hub riêng: dùng Hub chung của Shopee Suite
/// (<see cref="CoordinationRuntime"/> / <see cref="HubClientConfigStore.Shared"/>); đổi URL/token ở Cài đặt của app.</summary>
public interface IHarvestHubPort
{
    /// <summary>Cấu hình client→Hub đang dùng (của app).</summary>
    HubClientConfig Current { get; }
    /// <summary>Đường dẫn file cấu hình Hub của app (để chỉ cho người dùng).</summary>
    string ConfigPath { get; }
    bool Connected { get; }
    string MachineId { get; }
}

/// <summary>Cổng thật: Hub chung của app.</summary>
public sealed class HarvestHubPort : IHarvestHubPort
{
    public static readonly HarvestHubPort Instance = new();

    public string ConfigPath => HubClientConfigStore.Shared.FilePath;
    /// <summary>Cấu hình client THẬT đang dùng (máy chủ Hub → localhost + token server), không phải file client thô.</summary>
    public HubClientConfig Current => CoordinationRuntime.ResolveClientConfig();
    public bool Connected => CoordinationRuntime.Client is not null;
    public string MachineId => MachineIdentity.Shared.MachineId;

    /// <summary>File Hub CŨ của app Harvest riêng (<c>harvest\hub-client.json</c>) — chỉ ĐỌC để báo lệch, không còn dùng.</summary>
    public static string OldConfigPath => Path.Combine(SuitePaths.WorkspaceModuleDir("harvest"), "hub-client.json");
}

/// <summary>Kiểm tra kết nối Hub: <c>/health</c> (tới được Hub chưa) rồi một lệnh CÓ token (<c>stats</c>) để biết token đúng.
/// URL theo luật chung với extension (<see cref="HarvestHubUrl"/>): URL http ra ngoài máy thì CHỈ gọi <c>/health</c>, KHÔNG gửi
/// token. Không ném; KHÔNG đưa token vào câu báo.</summary>
public static class HarvestHubCheck
{
    public static async Task<(bool Ok, string Message)> CheckAsync(string baseUrl, string token, HttpMessageHandler? handler = null,
        CancellationToken ct = default)
    {
        var valid = HarvestHubUrl.TryNormalize(baseUrl, out var origin, out var error, out var httpOutside);
        if (!valid && !httpOutside) return (false, error);
        var target = valid ? origin : new Uri(baseUrl.Trim()).GetLeftPart(UriPartial.Authority);
        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.BaseAddress = new Uri(target + "/");
        http.Timeout = TimeSpan.FromSeconds(15);
        try
        {
            using var health = await http.GetAsync(HubRoutes.Health.TrimStart('/'), ct).ConfigureAwait(false);
            if (!health.IsSuccessStatusCode) return (false, $"Hub trả {(int)health.StatusCode} ở /health — kiểm tra lại URL.");
            if (httpOutside) return (false, error + " Đã KHÔNG gửi token.");
            if (string.IsNullOrWhiteSpace(token)) return (false, "Tới được Hub nhưng chưa có token cho URL này — nhập token.");
            using var req = new HttpRequestMessage(HttpMethod.Get, HubRoutes.HarvestedProductsStats.TrimStart('/'));
            req.Headers.TryAddWithoutValidation("X-Api-Token", token);
            using var stats = await http.SendAsync(req, ct).ConfigureAwait(false);
            return (int)stats.StatusCode switch
            {
                >= 200 and < 300 => (true, "Kết nối Hub tốt (token đúng)."),
                401 or 403 => (false, "Tới được Hub nhưng token sai."),
                _ => (false, $"Tới được Hub nhưng lệnh có token trả {(int)stats.StatusCode}."),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (false, "Hub không trả lời (quá giờ)."); }
        catch (HttpRequestException ex) { return (false, "Không tới được Hub: " + ex.Message); }
    }
}

/// <summary>
/// Mục "Kết nối Hub" trong tab Cài đặt của Harvest: CHỈ ĐỌC — Harvest dùng Hub chung của app (URL/token đổi ở Cài đặt của app). Hiện trạng thái nối,
/// URL, mã máy, nút Kiểm tra kết nối (gọi <c>/health</c> + một lệnh có token), và dòng báo nếu file Hub CŨ của Harvest (<c>harvest\hub-client.json</c>)
/// trỏ Hub khác. Token không bao giờ hiện ra / vào log.
/// </summary>
public sealed partial class HarvestHubViewModel : ObservableObject
{
    private readonly IHarvestHubPort _port;
    private readonly HttpMessageHandler? _checkHandler;

    public HarvestHubViewModel(IHarvestHubPort? port = null, HttpMessageHandler? checkHandler = null, string? mismatchNotice = null)
    {
        _port = port ?? HarvestHubPort.Instance;
        _checkHandler = checkHandler;
        MismatchNotice = mismatchNotice ?? "";
        Refresh();
    }

    public string MachineId => _port.MachineId;

    public string ConfigNote => $"Scrape Data dùng Hub của app (cấu hình ở Cài đặt của Shopee Suite → Kết nối; file {_port.ConfigPath}).";

    [ObservableProperty] private string _baseUrl = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _statusOk;
    [ObservableProperty] private string _checkResult = "";
    [ObservableProperty] private bool _isConnected;
    /// <summary>Báo Hub cũ của Harvest khác Hub của app (rỗng = không).</summary>
    [ObservableProperty] private string _mismatchNotice = "";
    /// <summary>Mở Cài đặt của app (shell gán).</summary>
    public Action? OpenAppSettings { get; set; }

    /// <summary>Đọc lại trạng thái (sau khi Hub của app đổi / nối lại).</summary>
    public void Refresh()
    {
        var cur = _port.Current;
        BaseUrl = cur.IsConfigured ? cur.BaseUrl : "";
        IsConnected = _port.Connected;
        StatusOk = IsConnected;
        Status = IsConnected ? $"Đã nối Hub: {cur.BaseUrl}"
            : cur.IsConfigured ? $"Chưa nối được Hub ({cur.BaseUrl}) — kiểm tra URL / token ở Cài đặt của app."
            : "Chưa nối Hub — nhập URL + token Hub ở Cài đặt của app (Shopee Suite).";
    }

    [RelayCommand]
    private async Task CheckAsync()
    {
        CheckResult = "Đang kiểm tra…";
        var cur = _port.Current;
        var (_, message) = await HarvestHubCheck.CheckAsync(cur.BaseUrl ?? "", cur.ApiToken ?? "", _checkHandler);
        CheckResult = message;
    }

    [RelayCommand]
    private void OpenSettings() => OpenAppSettings?.Invoke();
}
