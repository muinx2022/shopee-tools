using Shopee.Core.Coordination;

namespace Shopee.Hub.Web.Components;

/// <summary>Projection thuần dùng chung cho trang Giao việc; không đọc DB, không giữ state UI.</summary>
public static class FleetViewProjection
{
    /// <summary>Tên máy để hiển thị: hostname máy đang có trong fleet, cạn thì chính id (KHÔNG rút gọn — trang
    /// Giao việc cố ý phô đủ id để còn đối chiếu). Id rỗng → chuỗi rỗng.</summary>
    public static string HostName(FleetSnapshot snap, string machineId)
    {
        if (string.IsNullOrEmpty(machineId)) return "";
        var m = snap.Machines.FirstOrDefault(x => x.MachineId == machineId);
        return m is not null && !string.IsNullOrWhiteSpace(m.Hostname) ? m.Hostname : machineId;
    }
}
