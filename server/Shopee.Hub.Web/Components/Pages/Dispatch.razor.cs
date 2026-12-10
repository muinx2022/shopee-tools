using Shopee.Core.Coordination;
using Shopee.Hub.Web.Services;

namespace Shopee.Hub.Web.Components.Pages;

/// <summary>Code-behind trang Giao việc ("/dispatch"). Markup ở Dispatch.razor; bảng + nút hành động ở
/// <c>DispatchOrdersTab</c>. Ở đây chỉ còn view-state nằm trong URL (máy đang chọn + tài khoản đang bung shop).</summary>
public partial class Dispatch
{
    /// <summary>Máy đang chọn (nằm trong URL <c>?omach=</c>).</summary>
    private string _oMach = "";
    /// <summary>Login tài khoản đang bung danh sách shop ("" = thu gọn hết, nằm trong URL <c>?oacc=</c>).</summary>
    private string _oOpen = "";

    protected override void OnInitialized()
    {
        base.OnInitialized();
        // F5/deep-link: khôi phục view-state SAU khi Snap đã có. KHÔNG navigate ở đây (còn prerender →
        // NavigateTo ném redirect); URL chỉ được ghi lại khi user thao tác sau đó.
        RestoreFromUrl();
    }

    /// <summary>Con báo máy / tài khoản đang bung vừa đổi (người dùng bấm). Trang giữ hai giá trị này vì chúng
    /// nằm trong URL — ghi lại rồi đưa vào query.</summary>
    private void OnOrdersMachineChanged(string machineId) { _oMach = machineId; UpdateUrl(); }

    private void OnOrdersAccountChanged(string login) { _oOpen = login; UpdateUrl(); }

    // ── View-state ↔ URL query (?omach=&oacc=) ──
    private bool _suppressUrl;   // chặn ghi URL trong lúc restore

    private void UpdateUrl()
    {
        if (_suppressUrl) return;
        UrlState.Update(Nav, replace: true, ("omach", _oMach), ("oacc", _oOpen));
    }

    private void RestoreFromUrl()
    {
        var q = UrlState.Read(Nav);
        _suppressUrl = true;
        try
        {
            // Máy trong URL đã biến mất / đang offline / không phải suất đơn hàng → BỎ QUA (không chọn, không báo).
            var omach = q["omach"];
            if (omach.Length > 0 && Snap.Machines.Any(m => m.MachineId == omach && m.Kind == MachineSlots.Orders)
                && !FleetStateService.MachineOffline(Snap, omach))
            {
                _oMach = omach;
                // Tài khoản đang bung shop chỉ có nghĩa khi đã chọn được máy; DispatchOrdersTab tự thu gọn
                // nếu login trong URL không còn trong danh bạ của máy đó.
                _oOpen = q["oacc"];
            }
        }
        finally { _suppressUrl = false; }
    }
}
