using Shopee.Workspace.Infrastructure;

namespace Shopee.Workspace.Tests;

[Collection("Sequential")]
public sealed class WorkspaceAppConfigTests
{
    [Fact]
    public void Initialize_RoleHarvest_ConfiguresCorrectly()
    {
        WorkspaceAppConfig.Initialize(WorkspaceRole.Harvest);

        Assert.Equal(WorkspaceRole.Harvest, WorkspaceAppConfig.Role);
        Assert.True(WorkspaceAppConfig.IsHarvest);
        Assert.Equal("Shopee Harvest", WorkspaceAppConfig.WindowTitle);
        Assert.EndsWith("/Assets/harvest-icon.ico", WorkspaceAppConfig.WindowIcon);
    }

    [Fact]
    public void Role_MacDinh_LaHarvest()
    {
        Assert.Equal(WorkspaceRole.Harvest, WorkspaceAppConfig.Role);
    }
}
