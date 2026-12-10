using Shopee.Core.Coordination;
using Shopee.Core.Scrape;

namespace Shopee.Workspace.Infrastructure;

/// <summary>
/// Kho tiến độ / cấu hình đích của luồng lấy dữ liệu: file RIÊNG của Harvest (<c>harvest-progress.json</c> /
/// <c>harvest-targets.json</c>).
/// </summary>
public static class RoleStores
{
    public static ScrapeProgressStore ScrapeProgress => For(WorkspaceAppConfig.Role).Progress;

    public static ScrapeTargetConfigStore ScrapeTargets => For(WorkspaceAppConfig.Role).Targets;

    /// <summary>Op điều phối của luồng lấy dữ liệu (khoá <see cref="CoordKey"/>).</summary>
    public static CoordOp ScrapeOp => For(WorkspaceAppConfig.Role).Op;

    /// <summary>Luật thuần (test được): Harvest → kho Harvest + <see cref="CoordOp.Harvest"/>.</summary>
    internal static (ScrapeProgressStore Progress, ScrapeTargetConfigStore Targets, CoordOp Op) For(WorkspaceRole role) =>
        (ScrapeProgressStore.Harvest, ScrapeTargetConfigStore.Harvest, CoordOp.Harvest);
}
