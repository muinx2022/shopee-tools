namespace Shopee.Workspace.Tests;

/// <summary>
/// Chốt chặn (GĐ4): Harvest là tab trong ShopeeSuite nên KHÔNG mang knob <c>Shopee.DataRoot</c> — Root là ShopeeSuite, còn dữ liệu Harvest
/// vẫn ở <c>%AppData%\ShopeeBackend\Workspace</c> qua <c>SuitePaths.WorkspaceRoot</c> (xem HarvestAccountStoreTests.DuongDanHarvest_...).
/// </summary>
public class DataRootKnobTests
{
    [Fact]
    public void KhongCoKnob_RootLaSuite_WorkspaceRootVanLaKhoCu()
    {
        Assert.False(Shopee.Core.Infrastructure.SuitePaths.IsWorkspaceRoot);
        Assert.EndsWith("ShopeeSuite", Shopee.Core.Infrastructure.SuitePaths.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("ShopeeBackend", "Workspace"),
            Shopee.Core.Infrastructure.SuitePaths.WorkspaceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }
}
