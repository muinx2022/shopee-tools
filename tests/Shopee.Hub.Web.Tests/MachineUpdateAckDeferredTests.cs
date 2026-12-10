using Shopee.Core.Coordination;
using Shopee.Hub;

namespace Shopee.Hub.Web.Tests;

/// <summary>Máy hoãn lệnh update vì còn việc dở → ack "deferred: lý do": Hub hiện lý do, GIỮ cờ lệnh (không terminal), không tính là quá hạn.</summary>
public sealed class MachineUpdateAckDeferredTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "hub-ack-deferred-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dataDir, recursive: true); } catch { }
    }

    [Fact]
    public void AckDeferred_HienLyDo_GiuCoLenh()
    {
        using var db = new HubDatabase(_dataDir);
        db.MachineHeartbeat(new MachineHeartbeatRequest("m1:orders", "PC-01", "1.7.19", 0, "Full", MachineSlots.Orders, "m1"));
        Assert.True(db.RequestUpdate("m1:orders"));

        db.AckUpdate("m1:orders", "restarting");
        db.AckUpdate("m1:orders", "deferred: Product Man còn thay đổi chưa lưu");

        var m = db.AllMachines().Single(x => x.MachineId == "m1:orders");
        Assert.StartsWith("⏸", m.UpdateStatus);
        Assert.Contains("Product Man còn thay đổi chưa lưu", m.UpdateStatus);
        Assert.NotNull(m.UpdateRequestedAt);   // cờ còn: heartbeat kế vẫn mang lệnh về cho máy
        var hb = db.MachineHeartbeat(new MachineHeartbeatRequest("m1:orders", "PC-01", "1.7.19", 0, "Full", MachineSlots.Orders, "m1"));
        Assert.NotNull(hb.UpdateRequestedAt);
    }
}
