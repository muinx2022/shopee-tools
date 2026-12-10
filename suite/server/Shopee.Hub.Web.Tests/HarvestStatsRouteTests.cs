using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shopee.Core.Coordination;
using Shopee.Hub.Web.Services;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// Khoá route <c>GET /api/harvested-products/stats</c> — KHÔNG cần Postgres. App Harvest (<c>workspace/</c>,
/// <c>HarvestHubCheck.CheckAsync</c>) gọi route này KHÔNG tham số ở nút "Kiểm tra kết nối" để thử token: 2xx = token đúng,
/// 401/403 = token sai. Đợt gỡ BigSeller (2026-12-10) suýt gỡ nhầm route này vì nó khoá theo acc/sheet; test này bắt lại
/// nếu route biến mất (404) hoặc mất cổng token.
/// </summary>
public sealed class HarvestStatsRouteTests
{
    private const string Token = "test-token-harvest-stats";

    private sealed class HubKhongPg : WebApplicationFactory<Program>
    {
        public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "hub-hstats-" + Guid.NewGuid().ToString("N"));

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            Directory.CreateDirectory(DataDir);
            builder.UseSetting("Hub:DataDir", DataDir);
            builder.UseSetting("Hub:PgConn", "");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { try { Directory.Delete(DataDir, true); } catch { } }
        }
    }

    [Fact]
    public async Task Stats_ConRoute_CoCongToken()
    {
        using var app = new HubKhongPg();
        var khach = app.CreateClient();
        app.Services.GetRequiredService<HubDatabase>().SetSetting(SettingKeys.ApiToken, Token);

        // Không token → bị chặn (không phải 404: route phải còn).
        var khongToken = await khach.GetAsync(HubRoutes.HarvestedProductsStats);
        Assert.Contains(khongToken.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });

        // Có token, chưa cấu hình Postgres → 503 pg-not-ready (route còn, qua được cổng token).
        using var req = new HttpRequestMessage(HttpMethod.Get, HubRoutes.HarvestedProductsStats);
        req.Headers.Add("X-Api-Token", Token);
        var coToken = await khach.SendAsync(req);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, coToken.StatusCode);
    }
}
