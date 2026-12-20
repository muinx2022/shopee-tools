using System.Text.Json;
using Shopee.Core.Harvest;

namespace OpenMultiBraveLauncherV3;

/// <summary>
/// GĐ8 — RPC tải MỘT ảnh gốc qua extension <c>shopee-harvest</c> (<c>fetchSourceImage</c>): extension gọi CDN Shopee từ chính trình
/// duyệt (cùng proxy / IP lúc cào), trả bytes dạng base64 cho app ghi ra ổ. MỘT ảnh mỗi lần gọi (ảnh gốc ≲ 1 MB, trần 5 MB ⇒ tin nhắn
/// CDP ≲ 7 MB) — không gom nhiều ảnh vào một tin nhắn. Video KHÔNG đi đường này (app tải thẳng, <see cref="HarvestVideoSaver"/>).
/// Extension cũ không có lệnh → <c>{ unsupported: true }</c> → lỗi tạm, không ném.
/// </summary>
internal static partial class RunnerExtensionRpc
{
    /// <summary>Trần chờ phản hồi CDP của một ảnh: extension tự giới hạn 20 s mỗi ảnh, cộng dư cho base64 + truyền tin nhắn.</summary>
    internal static readonly TimeSpan FetchSourceImageReceiveTimeout = TimeSpan.FromSeconds(35);

    internal static string BuildFetchSourceImagePayload(string imageId) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["id"] = imageId });

    /// <summary>Đọc kết quả <c>__launcherFetchSourceImage</c>: <c>{ ok:true, base64, contentType, size }</c> hoặc
    /// <c>{ ok:false, kind: "gone" | "tooLarge" | "temp", reason }</c>. Thiếu / lạ → lỗi tạm.</summary>
    internal static ImageFetchResult ParseFetchSourceImage(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } v) return ImageFetchResult.Temp("extension không trả lời lệnh tải ảnh");
        if (v.TryGetProperty("unsupported", out var u) && u.ValueKind == JsonValueKind.True)
            return ImageFetchResult.Temp("extension chưa hỗ trợ tải ảnh (cần nạp lại extension mới)");
        static string? Str(JsonElement o, string name) =>
            o.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;

        if (v.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            if (Str(v, "base64") is not { Length: > 0 } b64) return ImageFetchResult.Temp("extension trả ảnh rỗng");
            try { return ImageFetchResult.Ok(Convert.FromBase64String(b64)); }
            catch (FormatException) { return ImageFetchResult.Temp("extension trả ảnh hỏng (base64)"); }
        }
        var reason = Str(v, "reason");
        return Str(v, "kind") switch
        {
            "gone" => new ImageFetchResult(ImageFetchKind.Gone, null, reason ?? "CDN không còn ảnh"),
            "tooLarge" => new ImageFetchResult(ImageFetchKind.TooLarge, null, reason ?? "ảnh quá lớn"),
            _ => ImageFetchResult.Temp(reason ?? "extension không tải được ảnh"),
        };
    }

    /// <summary>Tải một ảnh qua extension. Lỗi RPC thật (mất SW, CDP đứt, quá giờ) → lỗi tạm; huỷ của job → ném.</summary>
    public static async Task<ImageFetchResult> FetchSourceImageAsync(int cdpPort, DirectoryInfo profileRoot, string imageId,
        CancellationToken cancellationToken)
    {
        try
        {
            var extensionId = await RunnerSwLifecycle.ResolveExtensionIdAsync(cdpPort, profileRoot, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"không tìm thấy extension {RunnerExtensionPaths.ExtensionDisplayName}");
            var value = await EvaluateExtensionMethodAsync(cdpPort, extensionId, "fetchSourceImage", BuildFetchSourceImagePayload(imageId),
                cancellationToken, maxAttempts: 2, receiveTimeoutOverride: FetchSourceImageReceiveTimeout).ConfigureAwait(false);
            return ParseFetchSourceImage(value);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return ImageFetchResult.Temp($"không gọi được extension: {HarvestStepPolicy.SafeForClassify(ex.Message)}");
        }
    }

    /// <summary>Extension cũ (đường popup) trả "Extension chưa hỗ trợ …" cho lệnh nó không có.</summary>
    internal static bool IsUnsupportedMethodError(string? message) =>
        message is not null && message.Contains("chưa hỗ trợ", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Cửa tải ảnh của MỘT cửa sổ Brave (extension trong profile đó).</summary>
internal sealed class ExtensionImageFetcher(int cdpPort, DirectoryInfo profileRoot) : IImageFetcher
{
    public Task<ImageFetchResult> FetchAsync(string imageId, CancellationToken cancellationToken) =>
        RunnerExtensionRpc.FetchSourceImageAsync(cdpPort, profileRoot, imageId, cancellationToken);
}
