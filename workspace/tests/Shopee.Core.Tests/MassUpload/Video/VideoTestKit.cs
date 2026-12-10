using System.Text;
using System.Text.Json;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Images;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>Dựng MP4 giả (chỉ cần các hộp cấp đỉnh đúng khuôn, không cần giải mã được).</summary>
internal static class Mp4Builder
{
    private static byte[] Ftyp() =>
    [
        0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m',
        0, 0, 0, 0, (byte)'i', (byte)'s', (byte)'o', (byte)'m', (byte)'m', (byte)'p', (byte)'4', (byte)'1',
    ];

    private static byte[] Payload(int n, byte seed)
    {
        var b = new byte[n];
        for (var i = 0; i < n; i++) b[i] = (byte)(i * 31 + seed);
        return b;
    }

    /// <summary>ftyp + mdat (size 32 bit) với <paramref name="payload"/> byte dữ liệu.</summary>
    public static byte[] Build(int payload = 1000, byte seed = 1)
    {
        var ms = new MemoryStream();
        ms.Write(Ftyp());
        Span<byte> h = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(h, (uint)(8 + payload));
        "mdat"u8.CopyTo(h[4..]);
        ms.Write(h);
        ms.Write(Payload(payload, seed));
        return ms.ToArray();
    }

    /// <summary>ftyp + mdat dùng size 64 bit (<c>size == 1</c>).</summary>
    public static byte[] BuildLargeSizeBox(int payload = 1000)
    {
        var ms = new MemoryStream();
        ms.Write(Ftyp());
        Span<byte> h = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(h, 1);
        "mdat"u8.CopyTo(h[4..]);
        BinaryPrimitives.WriteUInt64BigEndian(h[8..], (ulong)(16 + payload));
        ms.Write(h);
        ms.Write(Payload(payload, 2));
        return ms.ToArray();
    }

    /// <summary>ftyp + mdat dùng <c>size == 0</c> (tới hết file).</summary>
    public static byte[] BuildToEndBox(int payload = 1000)
    {
        var ms = new MemoryStream();
        ms.Write(Ftyp());
        Span<byte> h = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(h, 0);
        "mdat"u8.CopyTo(h[4..]);
        ms.Write(h);
        ms.Write(Payload(payload, 3));
        return ms.ToArray();
    }

    /// <summary>File MP4 hợp lệ dài đúng <paramref name="total"/> byte (ftyp + mdat).</summary>
    public static byte[] BuildExactly(int total) => Build(total - 24 - 8);
}

/// <summary>Thế giới giả cho test GĐ11a: thư mục video trên ổ, sổ SKU đã xuất (upload.db thật trong thư mục tạm), Hub giả, <see cref="VideoService"/>.</summary>
internal sealed class VideoWorld : IDisposable
{
    public const long Shop = 777;

    public string Dir { get; } = HarvestTestData.NewTempDir();
    public LocalMediaSettings Settings { get; }
    public UploadStore Store { get; }

    /// <summary>Mã video HIỆN TẠI của SP gốc trên Hub: có khoá = SP có trên Hub (giá trị null = SP không có video); thiếu khoá = Hub chưa có SP.</summary>
    public Dictionary<long, string?> HubVideoIds { get; } = [];
    public Exception? HubError { get; set; }
    public List<IReadOnlyList<long>> HubAsked { get; } = [];
    public List<string> Logs { get; } = [];
    public VideoService Service { get; }

    public VideoWorld()
    {
        Settings = new LocalMediaSettings(Path.Combine(Dir, "images"), Path.Combine(Dir, "videos"));
        Directory.CreateDirectory(Settings.VideosDir);
        Store = new UploadStore(Path.Combine(Dir, "upload.db"));
        Service = new VideoService(Store, () => Settings, FetchAsync, Logs.Add);
    }

    public void Dispose() => HarvestTestData.TryDelete(Dir);

    /// <summary><see cref="VideoService"/> cùng thế giới này nhưng CÓ nguồn Hub + kho đệm (test B3: SP không có bản cục bộ thì lấy video từ Hub).</summary>
    public VideoService WithHub(IHubVideoSource hub, string cacheDir, Func<DateTimeOffset>? now = null, TimeSpan? planBudget = null,
        TimeSpan? fileBudget = null, long? cacheMaxBytes = null) =>
        new(Store, () => Settings, FetchAsync, Logs.Add, hub, cacheDir, now, planBudget, fileBudget, cacheMaxBytes);

    /// <summary><see cref="VideoService"/> cùng thế giới này nhưng KHÔNG có nguồn video Hub (máy không dùng Hub để lấy video) với các ngân sách khai trước — để kiểm máy đó không bao giờ bị cắt bởi "đang lấy từ Hub".</summary>
    public VideoService WithoutHub(TimeSpan? planBudget = null, TimeSpan? fileBudget = null) =>
        new(Store, () => Settings, FetchAsync, Logs.Add, null, null, null, planBudget, fileBudget, null);

    /// <summary><see cref="VideoService"/> cùng thế giới này (chỉ ổ cục bộ) nhưng CÓ tra SKU → Product Man trên Hub bằng <paramref name="lookup"/>.</summary>
    public VideoService WithSkuLookup(Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<ProductSkuRow>>> lookup) =>
        new(Store, () => Settings, FetchAsync, Logs.Add, null, null, null, null, null, null, lookup);

    /// <summary>Chờ (theo token) trước khi trả dữ liệu SP của Hub — dựng "Hub JSON treo" để kiểm ngân sách.</summary>
    public Func<CancellationToken, Task>? HubGate { get; set; }

    private async Task<IReadOnlyList<HarvestedItemData>> FetchAsync(IReadOnlyList<long> ids, CancellationToken ct)
    {
        if (HubGate is not null) await HubGate(ct);
        HubAsked.Add(ids);
        if (HubError is not null) throw HubError;
        var list = new List<HarvestedItemData>();
        foreach (var id in ids)
        {
            if (!HubVideoIds.TryGetValue(id, out var vid)) continue;
            var json = LocalMediaTestKit.SpJson(id, [LocalMediaTestKit.Id(1)], videoUrls: vid is null ? null : ["https://down-zl-vn.vod.susercontent.com/api/v4/x/mms/" + vid + ".16000.mp4"],
                duration: vid is null ? null : 15.0, vid: vid);
            using var doc = JsonDocument.Parse(json);
            list.Add(new HarvestedItemData(id, 99, DateTimeOffset.UtcNow, doc.RootElement.Clone(), vid is not null));
        }
        return list;
    }

    /// <summary>Ghi vào sổ SKU đã xuất. <paramref name="shopId"/> null = dòng sổ thiếu shopee_shop_id.</summary>
    public Task Ledger(string sku, long itemId, long? shopId = Shop, string batch = "b1") =>
        Store.RecordExportedSkusAsync("shop-key", shopId, batch, [(sku, itemId)], DateTimeOffset.UtcNow);

    /// <summary>Ghi cặp <c>&lt;itemId&gt;.mp4</c> + <c>.json</c> như Harvest, và đặt Hub trả đúng mã video <paramref name="hubVideoId"/> (mặc định = khoá của json).
    /// Trả byte mp4 đã ghi.</summary>
    public byte[] AddVideo(long itemId, byte[]? mp4 = null, string? shopeeVideoId = "vn-11110105-vid0001", string? hubVideoId = "same", bool within = true,
        double? duration = 15, string? reason = null, string? md5 = null, long? bytes = null, bool writeMp4 = true, bool writeJson = true)
    {
        mp4 ??= Mp4Builder.Build(2000, (byte)itemId);
        if (writeMp4) File.WriteAllBytes(Settings.VideoFileOf(itemId), mp4);
        if (writeJson)
        {
            var meta = new VideoMeta(VideoMeta.CurrentVersion, itemId, "2026-11-27T00:00:00Z", "https://example.com/v.mp4", shopeeVideoId, duration,
                bytes ?? mp4.Length, md5 ?? Convert.ToHexString(MD5.HashData(mp4)).ToLowerInvariant(), "video/mp4", within, reason);
            File.WriteAllText(Settings.VideoMetaOf(itemId), JsonSerializer.Serialize(meta, LocalMediaIo.JsonOptions));
        }
        HubVideoIds[itemId] = hubVideoId == "same" ? shopeeVideoId : hubVideoId;
        return mp4;
    }

    public void AddNone(long itemId, string? code, string reason = "SP không có video") =>
        VideoNone.Write(Settings, itemId, reason, null, DateTimeOffset.UtcNow, code);

    public Task<IReadOnlyList<VideoPlanRow>> Plan(params string[] skus) =>
        Service.PlanAsync(Shop, [.. skus.Select((s, i) => new VideoPlanInput(System.Text.Json.Nodes.JsonValue.Create(1000 + i), s, "live"))], CancellationToken.None);

    /// <summary>Một SKU → một dòng kế hoạch (SKU đã nằm trong sổ ứng với <paramref name="itemId"/>).</summary>
    public async Task<VideoPlanRow> PlanOne(string sku, long itemId)
    {
        await Ledger(sku, itemId);
        return (await Plan(sku))[0];
    }
}
