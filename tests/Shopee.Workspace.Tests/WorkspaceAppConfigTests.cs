using Shopee.Workspace.Infrastructure;

namespace Shopee.Workspace.Tests;

[Collection("Sequential")]
public sealed class WorkspaceAppConfigTests
{
    [Fact]
    public void Initialize_RoleHarvest_ConfiguresCorrectly()
    {

        Assert.Equal(WorkspaceRole.Harvest, WorkspaceAppConfig.Role);
        Assert.True(WorkspaceAppConfig.IsHarvest);
        Assert.Equal("Shopee Scrape Data", WorkspaceAppConfig.WindowTitle);
    }

    [Fact]
    public void Role_MacDinh_LaHarvest()
    {
        Assert.Equal(WorkspaceRole.Harvest, WorkspaceAppConfig.Role);
    }
}
