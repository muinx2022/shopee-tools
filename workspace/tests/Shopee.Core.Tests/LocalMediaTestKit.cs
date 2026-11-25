using System.Text.Json.Nodes;
using Shopee.Core.Harvest;

namespace Shopee.Core.Tests;

/// <summary>Đồ dùng chung cho test GĐ8 (lưu ảnh / video về ổ): ổ giả, bộ tải ảnh giả, ảnh / video byte giả, JSON SP dựng nhanh.</summary>
internal static class LocalMediaTestKit
{
    public static readonly DateTimeOffset Clock = new(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);
    public const long OneGb = 1024L * 1024 * 1024;

    public sealed class FakeDisk : IDiskSpace
    {
        public long? Free = 100 * OneGb;
        public List<string> Asked { get; } = [];
        // Worker video nền và lượt ảnh gọi cùng lúc từ hai luồng: List không an toàn đa luồng.
        public long? FreeBytes(string path) { lock (Asked) Asked.Add(path); return Free; }
    }

    /// <summary>Bộ tải ảnh giả: kết quả theo mã (mặc định lỗi tạm); ghi lại thứ tự gọi; <see cref="OnFetch"/> chạy TRƯỚC khi trả.</summary>
    public sealed class FakeFetcher : IImageFetcher
    {
        public Dictionary<string, ImageFetchResult> Results { get; } = [];
        public ImageFetchResult Default { get; set; } = ImageFetchResult.Temp("CDN chặn");
        public List<string> Calls { get; } = [];
        public Action<string>? OnFetch { get; set; }
        public Func<string, CancellationToken, Task>? Gate { get; set; }

        public async Task<ImageFetchResult> FetchAsync(string imageId, CancellationToken cancellationToken)
        {
            Calls.Add(imageId);
            OnFetch?.Invoke(imageId);
            if (Gate is not null) await Gate(imageId, cancellationToken);
            return Results.TryGetValue(imageId, out var r) ? r : Default;
        }
    }

    public static string Id(int n) => $"vn-11134207-img{n:0000}";

    /// <summary>JPEG tối giản: SOI + APP0 + SOF0(h, w) + EOI (đủ cho bộ nhận diện: đầu, kích thước, đuôi FFD9). <paramref name="seed"/> khác nhau → bytes khác nhau.</summary>
    public static byte[] Jpeg(int width = 640, int height = 480, byte seed = 0)
    {
        var b = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0 };
        b.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1]);
        b.AddRange([0xFF, 0xDA, 0x00, 0x08, 1, 1, 0, 0, 0x3F, 0, seed, seed, seed]);
        b.AddRange([0xFF, 0xD9]);
        return [.. b];
    }

    public static byte[] Png(int width = 100, int height = 50)
    {
        var b = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
        foreach (var v in new[] { width, height }) b.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        b.AddRange([8, 6, 0, 0, 0, 0, 0, 0, 0]);
        b.AddRange([0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82]);
        return [.. b];
    }

    /// <summary>WebP lossless (VP8L) tối giản đủ đầu RIFF + kích thước.</summary>
    public static byte[] Webp(int width = 320, int height = 200)
    {
        var bits = (uint)((width - 1) | ((height - 1) << 14));
        var payload = new List<byte> { 0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24), 0, 0, 0 };
        var b = new List<byte>();
        b.AddRange("RIFF"u8.ToArray());
        var riffSize = 4 + 8 + payload.Count;
        b.AddRange([(byte)riffSize, (byte)(riffSize >> 8), (byte)(riffSize >> 16), (byte)(riffSize >> 24)]);
        b.AddRange("WEBPVP8L"u8.ToArray());
        b.AddRange([(byte)payload.Count, (byte)(payload.Count >> 8), 0, 0]);
        b.AddRange(payload);
        return [.. b];
    }

    /// <summary>MP4 giả: hộp ftyp ở đầu rồi <paramref name="size"/> byte đệm.</summary>
    public static byte[] Mp4(int size = 4096)
    {
        var b = new byte[size];
        new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2' }.CopyTo(b, 0);
        for (var i = 12; i < size; i++) b[i] = (byte)(i * 7);
        return b;
    }

    /// <summary>JSON PDP tối giản: ảnh SP, (tuỳ chọn) nhóm phân loại 1, (tuỳ chọn) video.</summary>
    public static string SpJson(long itemId, string[] productImages, (string Name, string[] Options, string?[] Images)? tier = null,
        string[]? videoUrls = null, double? duration = null, string? vid = "vn-11110105-vid0001")
    {
        var item = new JsonObject { ["item_id"] = itemId, ["shop_id"] = 77, ["title"] = "SP " + itemId };
        if (tier is { } t)
            item["tier_variations"] = new JsonArray(new JsonObject
            {
                ["name"] = t.Name,
                ["options"] = new JsonArray([.. t.Options.Select(o => (JsonNode?)JsonValue.Create(o))]),
                ["images"] = new JsonArray([.. t.Images.Select(i => (JsonNode?)(i is null ? null : JsonValue.Create(i)))]),
            });
        else
            item["tier_variations"] = new JsonArray(new JsonObject { ["name"] = "", ["options"] = new JsonArray(""), ["images"] = null });
        var pi = new JsonObject { ["images"] = new JsonArray([.. productImages.Select(i => (JsonNode?)JsonValue.Create(i))]) };
        if (videoUrls is not null)
        {
            var video = new JsonObject { ["vid"] = vid, ["video_id"] = "api/v4/x/mms/" + vid + ".mp4" };
            if (duration is { } d) video["duration"] = d;
            if (videoUrls.Length > 0) video["default_format"] = new JsonObject { ["url"] = videoUrls[0] };
            if (videoUrls.Length > 1)
                video["formats"] = new JsonArray([.. videoUrls.Skip(1).Select(u => (JsonNode?)new JsonObject { ["url"] = u })]);
            pi["video"] = video;
        }
        else pi["video"] = null;
        return new JsonObject { ["error"] = null, ["data"] = new JsonObject { ["item"] = item, ["product_images"] = pi } }.ToJsonString();
    }

    public static string NewDir() => HarvestTestData.NewTempDir();
}
