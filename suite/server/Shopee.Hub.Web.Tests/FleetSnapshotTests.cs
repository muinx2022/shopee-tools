using System.Text.Json;
using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// <c>GET /fleet</c> sau khi gỡ BigSeller: chỉ còn khoá tài khoản + máy có dữ liệu; các danh sách đã bỏ vẫn có
/// mặt trong JSON (rỗng) để client cũ parse không đổi hình dạng.
/// </summary>
public sealed class FleetSnapshotTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "hub-fleet-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Fleet_TraKhoaTaiKhoanVaMay_CacDanhSachDaBoVanRong()
    {
        using var db = new HubDatabase(_dataDir);
        db.MachineHeartbeat(new MachineHeartbeatRequest("m1:orders", "PC-01", "1.7.19", 0,
            "Full", MachineSlots.Orders, "m1"));
        db.ReserveAccounts(new AccountReserveRequest(["orders:a@mail.com"], "m1:orders", "PC-01"));

        var f = db.Fleet();

        Assert.Equal("m1:orders", Assert.Single(f.Machines).MachineId);
        var khoa = Assert.Single(f.AccountLeases);
        Assert.Equal("orders:a@mail.com", khoa.AccountId);
        Assert.Equal("m1:orders", khoa.MachineId);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(f, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        foreach (var ten in new[] { "leases", "ledger", "roles", "assignments", "interrupted" })
        {
            var p = doc.RootElement.GetProperty(ten);
            Assert.Equal(JsonValueKind.Array, p.ValueKind);
            Assert.Equal(0, p.GetArrayLength());
        }
        Assert.Equal(1, doc.RootElement.GetProperty("accountLeases").GetArrayLength());
        Assert.Equal(1, doc.RootElement.GetProperty("machines").GetArrayLength());
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, true); } catch { }
    }
}
