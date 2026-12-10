namespace Shopee.Core.Tests;

/// <summary>
/// Chốt chặn đối ngược: ShopeeSuite (và test của nó) KHÔNG được mang knob <c>Shopee.DataRoot</c> — gốc dữ liệu phải là
/// <c>%AppData%\ShopeeSuite</c>. Knob lọt vào qua props chung sẽ làm Suite đọc nhầm kho Workspace.
/// </summary>
public class DataRootKnobTests
{
    [Fact]
    public void GocDuLieu_LaSuite_KhongCoKnobWorkspace()
    {
        Assert.False(Shopee.Core.Infrastructure.SuitePaths.IsWorkspaceRoot);
        Assert.EndsWith("ShopeeSuite", Shopee.Core.Infrastructure.SuitePaths.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }
}
