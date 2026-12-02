using System.Text.RegularExpressions;
using Shopee.Core.Coordination;

namespace Shopee.Core.Scrape;

/// <summary>
/// Video trên hub sống 30 ngày theo <see cref="FileManifestEntry.Mtime"/> (UTC lúc PUT). Cào lại cùng SKU
/// thì PUT đè và mtime tính lại từ đầu — không có một lịch "xóa sạch vào ngày X".
/// Luật tên chép y hệt <c>HubVideoNames</c> trên hub (hub không reference project này): lệch một bên là
/// client xin xóa video mà hub trả 403, hoặc hub nhận một key không phải video.
/// </summary>
public static class HubVideoRetention
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    /// <summary>Một đoạn tên file dưới <c>videos/</c>, đuôi <c>.mp4</c> đúng hoa-thường. Không <c>.</c>/<c>..</c>, không <c>..</c> lồng trong tên.</summary>
    private static readonly Regex VideoKey = new(
        @"^videos/[^/\\:]+\.mp4$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsVideoName(string? name)
    {
        if (string.IsNullOrEmpty(name) || !VideoKey.IsMatch(name)) return false;
        var file = name["videos/".Length..];
        if (file is "." or "..") return false;
        return !file.Contains("..", StringComparison.Ordinal);
    }

    /// <summary><c>default</c> = hub không có ngày → không xóa (xóa mò dễ mất file vừa đẩy mà mtime chưa đọc được).</summary>
    public static bool IsExpired(DateTimeOffset mtime, DateTimeOffset now)
        => mtime != default && now - mtime >= MaxAge;

    public static IReadOnlyList<string> ExpiredNames(IReadOnlyList<FileManifestEntry> entries, DateTimeOffset now)
    {
        var names = new List<string>();
        foreach (var entry in entries)
        {
            if (!IsVideoName(entry.Name) || !IsExpired(entry.Mtime, now)) continue;
            names.Add(entry.Name);
        }
        return names;
    }

    /// <summary>Mọi video MÀ NÚT "xoá toàn bộ video trên Hub" được xoá: tên video hợp lệ TRỪ video của Harvest (<see cref="Shopee.Core.Harvest.HubVideoFiles.IsHarvestName"/> — đúng dạng
    /// <c>videos/hv-{itemId}-{md5}.mp4</c> / <c>…-{md5}-{12 hex}.meta.mp4</c>, cùng MỘT hàm nhận diện với bộ đẩy media của máy cào). Đó là video của luồng Harvest → Product Man, không phải
    /// video scrape tạm của lượt cào sắp chạy: xoá sẽ làm máy xuất mất video. Tên "hv-" KHÔNG đúng dạng thì vẫn xoá như mọi video khác. Hạn 30 ngày (<see cref="ExpiredNames"/>)
    /// vẫn áp cho cả video Harvest.</summary>
    public static IReadOnlyList<string> AllVideoNames(IReadOnlyList<FileManifestEntry> entries)
    {
        var names = new List<string>();
        foreach (var entry in entries)
        {
            if (IsVideoName(entry.Name) && !Shopee.Core.Harvest.HubVideoFiles.IsHarvestName(entry.Name)) names.Add(entry.Name);
        }
        return names;
    }
}
