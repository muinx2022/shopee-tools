using System.Net;
using System.Net.Http.Json;
using Shopee.Core.Coordination;
using Shopee.Core.Scrape;

namespace Shopee.Core.Tests;

/// <summary>
/// Đẩy video bằng stream (không nạp cả file vào RAM) và luật "chỉ 404 thật mới nhớ không-có-video 24 giờ".
/// Handler giả — không mở cổng, thư mục tạm riêng.
/// </summary>
public sealed class HubUploadFileAndNotFoundTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "shopee-core-tests", "hub-upload-" + Guid.NewGuid().ToString("N"));

    public HubUploadFileAndNotFoundTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request);
    }

    private static HubClient NewClient(HttpMessageHandler h) =>
        new(new HubClientConfig { Enabled = true, BaseUrl = "http://hub.test", ApiToken = "t" }, "may-1", h);

    [Fact]
    public async Task UploadFileAsync_StreamDungByteDungRouteVaHeader()
    {
        var payload = Enumerable.Range(0, 300_000).Select(i => (byte)(i % 251)).ToArray();
        var path = Path.Combine(_dir, "a.mp4");
        await File.WriteAllBytesAsync(path, payload);

        byte[]? got = null;
        long? length = null;
        HttpMethod? method = null;
        string? uri = null;
        string? token = null;
        var handler = new FakeHandler(async req =>
        {
            method = req.Method;
            uri = req.RequestUri!.AbsolutePath;
            token = req.Headers.GetValues("X-Api-Token").Single();
            length = req.Content!.Headers.ContentLength;
            got = await req.Content.ReadAsByteArrayAsync();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new FilePutResponse(true, 1, null)) };
        });
        using var client = NewClient(handler);

        var resp = await client.UploadFileAsync("videos/ABC.mp4", path);

        Assert.True(resp.Ok);
        Assert.Equal(HttpMethod.Put, method);
        Assert.EndsWith("videos/ABC.mp4", uri);
        Assert.Equal("t", token);
        Assert.Equal(payload.Length, length);
        Assert.Equal(payload, got);
    }

    [Fact]
    public async Task UploadFileAsync_MaLoi_TraHttpXxxKhongNem()
    {
        var path = Path.Combine(_dir, "b.mp4");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        using var client = NewClient(new FakeHandler(async req =>
        {
            await req.Content!.ReadAsByteArrayAsync();
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        }));

        var resp = await client.UploadFileAsync("videos/B.mp4", path);

        Assert.False(resp.Ok);
        Assert.Equal("http-502", resp.Conflict);
    }

    [Fact]
    public async Task UploadFileAsync_NhaFileSauKhiXong()
    {
        var path = Path.Combine(_dir, "c.mp4");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        using var client = NewClient(new FakeHandler(async req =>
        {
            await req.Content!.ReadAsByteArrayAsync();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new FilePutResponse(true, 1, null)) };
        }));

        await client.UploadFileAsync("videos/C.mp4", path);

        File.Delete(path);   // ném nếu stream còn giữ file
        Assert.False(File.Exists(path));
    }

    private static string UniqueSku() => "TEST-NF-" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task TryEnsureLocalFileAsync_Hub404_GhiNhoKhongCo()
    {
        var sku = UniqueSku();
        var remote = SkuVideoSync.RemoteName(sku);
        try
        {
            var got = await SkuVideoSync.TryEnsureLocalFileAsync(_dir, sku, (_, _, _) => Task.FromResult(false), CancellationToken.None);

            Assert.Null(got);
            Assert.True(VideoNotFoundStore.Shared.Contains(remote));
        }
        finally { VideoNotFoundStore.Shared.Remove(remote); }
    }

    [Fact]
    public async Task TryEnsureLocalFileAsync_LoiMang_KhongGhiNhoKhongCo()
    {
        var sku = UniqueSku();
        var remote = SkuVideoSync.RemoteName(sku);
        try
        {
            var got = await SkuVideoSync.TryEnsureLocalFileAsync(
                _dir, sku, (_, _, _) => throw new HttpRequestException("tunnel down"), CancellationToken.None);

            Assert.Null(got);
            Assert.False(VideoNotFoundStore.Shared.Contains(remote));
        }
        finally { VideoNotFoundStore.Shared.Remove(remote); }
    }

    [Fact]
    public async Task DownloadToFileAsync_404ThiFalse_Http500ThiNem_KhoiGhiNhoQuaDelegate()
    {
        var sku = UniqueSku();
        var remote = SkuVideoSync.RemoteName(sku);
        var status = HttpStatusCode.NotFound;
        using var client = NewClient(new FakeHandler(_ => Task.FromResult(new HttpResponseMessage(status))));
        try
        {
            // Cùng dạng delegate với runner: 404 → false, lỗi khác → ném tiếp.
            Task<bool> Pull(string n, string d, CancellationToken t) => client.DownloadToFileAsync(n, d, t);

            Assert.Null(await SkuVideoSync.TryEnsureLocalFileAsync(_dir, sku, Pull, CancellationToken.None));
            Assert.True(VideoNotFoundStore.Shared.Contains(remote));

            VideoNotFoundStore.Shared.Remove(remote);
            status = HttpStatusCode.InternalServerError;
            Assert.Null(await SkuVideoSync.TryEnsureLocalFileAsync(_dir, sku, Pull, CancellationToken.None));
            Assert.False(VideoNotFoundStore.Shared.Contains(remote));
        }
        finally { VideoNotFoundStore.Shared.Remove(remote); }
    }
}
