using System.Net;
using System.Text;
using Shopee.Core.Coordination;

namespace Shopee.Core.Tests;

/// <summary>GET pending-delete-requests: chỉ MẢNG "requests" thật (kể cả rỗng) là danh sách; 404, thân null, thân {} ⇒ null = KHÔNG biết (người gọi không được dọn trạng thái dựa trên đó).</summary>
public sealed class HubClientPendingDeleteTests
{
    private sealed class Stub(HttpStatusCode code, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private static Task<IReadOnlyList<SellerShopDeleteRequestInfo>?> Goi(HttpStatusCode code, string body)
    {
        var client = new HubClient(new HubClientConfig { Enabled = true, BaseUrl = "http://hub.test", ApiToken = "t" }, "may-1", new Stub(code, body));
        return client.GetSellerShopPendingDeleteRequestsAsync();
    }

    [Fact]
    public async Task MangRong_LaDanhSachRong_KhongPhaiNull() => Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<SellerShopDeleteRequestInfo>>(await Goi(HttpStatusCode.OK, """{"requests":[]}""")));

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"requests":null}""")]
    public async Task ThanKhongCoMang_LaKhongBiet_Null(string body) => Assert.Null(await Goi(HttpStatusCode.OK, body));

    [Fact]
    public async Task Hub404_LaNull() => Assert.Null(await Goi(HttpStatusCode.NotFound, "{}"));
}
