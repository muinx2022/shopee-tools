namespace Shopee.Workspace.Infrastructure;

/// <summary>Vai trò process. Sau khi gộp app (GĐ1) chỉ còn Harvest; giữ enum để chỗ gọi cũ (và GĐ2 gộp tiếp) không vỡ.</summary>
public enum WorkspaceRole
{
    /// <summary>App Shopee Harvest (exe <c>ShopeeHarvest</c>): lấy JSON SP Shopee lưu Hub.</summary>
    Harvest
}

public static class WorkspaceAppConfig
{
    public static WorkspaceRole Role { get; private set; } = WorkspaceRole.Harvest;

    public static void Initialize(WorkspaceRole role) => Role = role;

    /// <summary>Process là app Shopee Harvest (luôn đúng — chỉ còn một vai trò).</summary>
    public static bool IsHarvest => Role == WorkspaceRole.Harvest;

    public static string WindowIcon => "pack://application:,,,/ShopeeWorkspace;component/Assets/harvest-icon.ico";

    public static string WindowTitle => "Shopee Harvest";
}
