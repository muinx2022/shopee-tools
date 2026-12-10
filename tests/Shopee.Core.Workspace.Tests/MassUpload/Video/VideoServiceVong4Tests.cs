using System.Security.Cryptography;
using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Core.Tests.MassUpload.Video;

/// <summary>
/// Vòng sửa 4 (plan 2026-12-01-harvest-day-media-len-hub.md, mục 10) phía máy xuất: M14 — không đọc được JSON Hub (mã video hiện hành) thì SP cục bộ <c>.none.json</c> / hỏng-dở GIỮ lý do cục bộ,
/// như nhánh lỗi manifest; chỉ SP chưa từng có bản cục bộ nhận "không đọc được Hub". Hub GIẢ, thư mục TẠM.
/// </summary>
public sealed class VideoServiceVong4Tests : IDisposable
{
    private const string NewVideo = "vn-11110105-moi";

    private readonly VideoWorld _w = new();
    private readonly FakeHubVideos _hub = new();

    public void Dispose() => _w.Dispose();

    private VideoService Svc() => _w.WithHub(_hub, Path.Combine(_w.Dir, "cache"), () => new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));

    private void PutPair(long itemId, byte seed)
    {
        var mp4 = Mp4Builder.Build(2000, seed);
        var md5 = Convert.ToHexString(MD5.HashData(mp4)).ToLowerInvariant();
        var meta = JsonSerializer.SerializeToUtf8Bytes(new VideoMeta(VideoMeta.CurrentVersion, itemId, "2026-12-01T00:00:00Z", "https://example.invalid/v.mp4", NewVideo, 15, mp4.Length, md5, "video/mp4", true, null),
            LocalMediaIo.JsonOptions);
        _hub.Files[HubVideoFiles.Mp4Name(itemId, md5)] = mp4;
        _hub.Files[HubVideoFiles.MetaName(itemId, md5, meta)] = meta;
    }

    private async Task<VideoPlanRow> PlanAsync(string sku, long itemId)
    {
        await _w.Ledger(sku, itemId);
        return (await Svc().PlanAsync(VideoWorld.Shop, [new VideoPlanInput(JsonValueOf(1), sku, "live")], CancellationToken.None))[0];
    }

    private static System.Text.Json.Nodes.JsonNode JsonValueOf(int n) => System.Text.Json.Nodes.JsonValue.Create(n)!;

    [Fact]
    public async Task M14_NoneJson_HubCoCapNhungJsonHubKhongDocDuoc_GiuLyDoCucBo_KhongBaoKhongDocDuocHub()
    {
        _w.AddNone(10, VideoNoneReason.NoVideo);
        PutPair(10, 5);
        _w.HubError = new HttpRequestException("JSON Hub lỗi giả");

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoPlanRow.Skip, row.Status);
        Assert.Contains("SP gốc không có video", row.Reason);             // lý do của .none.json, không phải HubUnreadable
        Assert.NotEqual(VideoReasons.HubUnreadable, row.Reason);
    }

    [Fact]
    public async Task M14_BanCucBoDangGhiDo_HubCoCapNhungJsonHubKhongDocDuoc_GiuPartial()
    {
        var local = _w.AddVideo(10, shopeeVideoId: NewVideo, hubVideoId: NewVideo);
        File.WriteAllBytes(_w.Settings.VideoFileOf(10), [.. local, 0, 0]);                            // đang ghi dở
        PutPair(10, 5);
        _w.HubError = new HttpRequestException("JSON Hub lỗi giả");

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.Partial, row.Reason);
    }

    [Fact]
    public async Task M14_SPChuaTungCoBanCucBo_HubCoCapNhungJsonHubKhongDocDuoc_VanBaoKhongDocDuocHub()
    {
        PutPair(10, 5);
        _w.HubError = new HttpRequestException("JSON Hub lỗi giả");

        var row = await PlanAsync("SKU-1", 10);

        Assert.Equal(VideoReasons.HubUnreadable, row.Reason);
    }
}
