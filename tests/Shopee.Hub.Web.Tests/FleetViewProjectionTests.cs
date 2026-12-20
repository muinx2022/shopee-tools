using Shopee.Core.Coordination;
using Shopee.Hub.Web.Components;

namespace Shopee.Hub.Web.Tests;

public sealed class FleetViewProjectionTests
{
    [Fact]
    public void HostName_TraHostnameKhiCo_ConKhongThiTraMachineId()
    {
        var f = new FleetSnapshot
        {
            Machines =
            [
                new MachinePresence { MachineId = "m1", Hostname = "PC-01" },
                new MachinePresence { MachineId = "m2", Hostname = "" },
            ],
        };
        Assert.Equal("PC-01", FleetViewProjection.HostName(f, "m1"));
        Assert.Equal("m2", FleetViewProjection.HostName(f, "m2"));
    }
}
