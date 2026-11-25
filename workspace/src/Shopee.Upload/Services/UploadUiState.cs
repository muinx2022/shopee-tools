using System.Text.Json;

namespace Shopee.Upload.Services;

/// <summary>Trạng thái giao diện lưu CỤC BỘ trên máy (GĐ10b): màn đang mở. File riêng (<c>upload\ui-state.json</c>), không lẫn vào
/// <c>seller-accounts.json</c>. <c>null</c> đường dẫn = chỉ nhớ trong bộ nhớ (test). Đọc / ghi lỗi thì bỏ qua — chỉ là tiện ích.</summary>
public sealed class UploadUiState(string? path)
{
    private string? _screen;

    /// <summary>File mặc định: <c>&lt;SuitePaths.Root&gt;\upload\ui-state.json</c>.</summary>
    public static string DefaultPath() =>
        Path.Combine(Shopee.Core.Infrastructure.SuitePaths.ModuleDir("upload"), "ui-state.json");

    /// <summary>Màn đã lưu (tên enum <see cref="AppScreen"/>); null = chưa có.</summary>
    public string? LoadScreen()
    {
        if (path is null) return _screen;
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            // File sửa tay / hỏng: gốc không phải object thì coi như chưa lưu (TryGetProperty trên mảng / số sẽ ném).
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("screen", out var s)
                   && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public void SaveScreen(string screen)
    {
        _screen = screen;
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new { screen }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* không lưu được thì lần sau mở màn mặc định */ }
    }
}
