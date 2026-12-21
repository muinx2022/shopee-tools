using Shopee.Core.Infrastructure;

namespace Shopee.Core.MassUpload.Video;

public enum VideoServerState { Running, NoHub, PortBusy, Error }

/// <summary>Trạng thái máy chủ video (GĐ11a) cho dòng trạng thái trên UI.</summary>
public sealed record VideoServerStatus(VideoServerState State, int Port, string? Detail)
{
    public bool IsRunning => State == VideoServerState.Running;

    /// <summary>Một dòng cho người đọc: "Phục vụ video cho extension: 127.0.0.1:17890" hoặc "… lỗi — &lt;lý do&gt;".</summary>
    public string Text => IsRunning
        ? $"Phục vụ video cho extension: 127.0.0.1:{Port}"
        : $"Phục vụ video cho extension: lỗi — {Detail}";

    public static VideoServerStatus Running(int port) => new(VideoServerState.Running, port, null);
    public static VideoServerStatus NoHub(int port, string detail) => new(VideoServerState.NoHub, port, detail);
    public static VideoServerStatus PortBusy(int port, string detail) => new(VideoServerState.PortBusy, port, detail);
    public static VideoServerStatus Failed(int port, string detail) => new(VideoServerState.Error, port, detail);
}

/// <summary>
/// Cổng của máy chủ video, lưu CỤC BỘ trên máy (không đồng bộ): <c>&lt;SuitePaths.Root&gt;\upload\video-server.json</c> = <c>{ "port": 17890 }</c>.
/// Thiếu file / thiếu khoá → cổng mặc định. File hỏng hoặc cổng ngoài 1024–65535 → cổng mặc định kèm lời cảnh báo.
/// Đổi cổng thì phải đổi cả ở trang Cài đặt của extension.
/// </summary>
public static class VideoServerSettings
{
    public const string FileName = "video-server.json";

    public static string DefaultPath() => Path.Combine(SuitePaths.WorkspaceModuleDir("upload"), FileName);

    /// <summary>Không ném. <c>Warning</c> khác null = file có mà không dùng được (đã dùng cổng mặc định).</summary>
    public static (int Port, string? Warning) Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return (VideoServer.DefaultPort, null);
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (VideoServer.DefaultPort, $"{FileName} không phải đối tượng JSON — dùng cổng {VideoServer.DefaultPort}.");
            if (!doc.RootElement.TryGetProperty("port", out var p)) return (VideoServer.DefaultPort, null);
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var port) && port is >= 1024 and <= 65535) return (port, null);
            return (VideoServer.DefaultPort, $"{FileName}: cổng \"{p}\" không hợp lệ (cần số 1024–65535) — dùng cổng {VideoServer.DefaultPort}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (VideoServer.DefaultPort, $"không đọc được {FileName} ({ex.Message}) — dùng cổng {VideoServer.DefaultPort}.");
        }
    }
}

/// <summary>Quyết định có mở máy chủ video hay không rồi mở. Chưa cấu hình Hub (không có token) thì KHÔNG mở và báo lý do — nếu mở thì không ai
/// vào được (mọi request cần token Hub).</summary>
public static class VideoServerStarter
{
    /// <param name="apiToken">Token Hub của app (null / rỗng = chưa cấu hình Hub).</param>
    /// <param name="noHubDetail">Câu báo khi chưa cấu hình Hub (chỉ user chỗ cấu hình).</param>
    /// <returns>Máy chủ đang chạy (null khi không mở được) + trạng thái để hiện.</returns>
    public static (VideoServer? Server, VideoServerStatus Status) TryStart(VideoService service, Func<string?> apiToken, int port, string noHubDetail,
        Action<string>? log = null, VideoKnownStore? knownStore = null)
    {
        if (string.IsNullOrWhiteSpace(apiToken())) return (null, VideoServerStatus.NoHub(port, noHubDetail));
        var server = new VideoServer(service, apiToken, port, log, knownStore);
        var status = server.Start();
        if (status.IsRunning) return (server, status);
        server.Dispose();
        return (null, status);
    }
}
