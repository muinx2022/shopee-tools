namespace Shopee.Workspace.Infrastructure;

/// <summary>Vai trò (chỉ còn Harvest). Giữ enum để <see cref="RoleStores"/> và test cũ không vỡ; KHÔNG còn trạng thái toàn cục để đặt lại.</summary>
public enum WorkspaceRole
{
    /// <summary>Harvest: lấy JSON SP Shopee lưu Hub.</summary>
    Harvest
}

public static class WorkspaceAppConfig
{
    /// <summary>Luôn Harvest — hằng, không ai đặt lại được (Harvest chạy chung process với Suite).</summary>
    public static WorkspaceRole Role => WorkspaceRole.Harvest;

    public static bool IsHarvest => true;

    public static string WindowTitle => "Shopee Scrape Data";
}
