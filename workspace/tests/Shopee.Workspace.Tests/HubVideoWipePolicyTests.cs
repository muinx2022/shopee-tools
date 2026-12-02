using Shopee.Core.Scrape;
using Shopee.Workspace.Modules.Workspace;

namespace Shopee.Workspace.Tests;

public sealed class HubVideoWipePolicyTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 4)]
    public void ChuaNoiHub_KhongHoi(bool hubConnected, int leadCompletedRows) =>
        Assert.False(HubVideoWipePolicy.ShouldOfferWipe(hubConnected, leadCompletedRows));

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    public void DaCoDongXong_KhongHoi(int leadCompletedRows) =>
        Assert.False(HubVideoWipePolicy.ShouldOfferWipe(true, leadCompletedRows));

    [Fact]
    public void CaoTuDau_Hoi() =>
        Assert.True(HubVideoWipePolicy.ShouldOfferWipe(true, 0));

    [Fact]
    public void CountCompletedRows_NullHoacRong_LaKhong()
    {
        Assert.Equal(0, HubVideoWipePolicy.CountCompletedRows((ScrapeProgress?)null));
        Assert.Equal(0, HubVideoWipePolicy.CountCompletedRows(new ScrapeProgress()));
    }

    [Fact]
    public void CountCompletedRows_CongCacKhoang()
    {
        var prog = new ScrapeProgress
        {
            Completed = [new RowRange { From = 1, To = 5 }, new RowRange { From = 10, To = 10 }]
        };
        Assert.Equal(6, HubVideoWipePolicy.CountCompletedRows(prog));
    }
}
