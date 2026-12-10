namespace Shopee.Workspace.Tests;

/// <summary>
/// Chốt chặn: exe/test thuộc nhóm Workspace (Harvest, Product Man) PHẢI mang knob <c>Shopee.DataRoot=Workspace</c> trong
/// runtimeconfig (khai ở csproj của từng project, KHÔNG ở props chung). Mất knob âm thầm = gốc dữ liệu đổi sang
/// <c>%AppData%\ShopeeSuite</c> và dữ liệu Harvest/Product Man "biến mất".
/// </summary>
public class DataRootKnobTests
{
    [Fact]
    public void GocDuLieu_LaWorkspace_KhiCoKnobTrongRuntimeConfig()
    {
        Assert.True(Shopee.Core.Infrastructure.SuitePaths.IsWorkspaceRoot,
            "thiếu RuntimeHostConfigurationOption Shopee.DataRoot=Workspace trong csproj của project này");
        Assert.EndsWith(Path.Combine("ShopeeBackend", "Workspace"),
            Shopee.Core.Infrastructure.SuitePaths.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }
}
