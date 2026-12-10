namespace Shopee.Core.Harvest;

/// <summary>Cấu hình Hub app truyền cho extension ở chế độ tự động (URL gốc, token <c>X-Api-Token</c>, mã máy
/// <c>X-Machine-Id</c>) — cùng bộ app đang dùng (<c>CoordinationRuntime.HarvestHubAccess</c>). KHÔNG ghi ra log / file.</summary>
public sealed record HarvestHubAccess(string BaseUrl, string ApiToken, string MachineId)
{
    /// <summary>Không in token khi bị ghi log nhầm.</summary>
    public override string ToString() => $"HarvestHubAccess {{ BaseUrl = {BaseUrl}, MachineId = {MachineId} }}";
}
