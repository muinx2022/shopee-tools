using System.Text.Json;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

public class TimFileBanMauTests
{
    [Fact]
    public async Task Base64_GhiFileVaoThuMucShop_KhongCanDuongDanDia()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tpl-ban-mau-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bytes = new byte[] { 0x50, 0x4B, 3, 4, 9 };
            var b64 = Convert.ToBase64String(bytes);
            var json = $$"""{"ok":true,"fileName":"..\\Shopee_mass_upload.xlsx","fileBase64":"{{b64}}"}""";
            var path = await OrdersBridgeSession.TimFileBanMauVuaTaiAsync(json, dir, CancellationToken.None);
            Assert.NotNull(path);
            Assert.Equal(dir, Path.GetDirectoryName(path));
            Assert.Equal("Shopee_mass_upload.xlsx", Path.GetFileName(path));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path!));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* dọn */ }
        }
    }

    [Fact]
    public void Base64Sai_TraNull()
    {
        using var doc = JsonDocument.Parse("""{"fileName":"a.xlsx"}""");
        Assert.Null(OrdersBridgeSession.GhiBanMauTuBase64(Path.GetTempPath(), doc.RootElement, "không phải base64 !!!"));
    }
}
