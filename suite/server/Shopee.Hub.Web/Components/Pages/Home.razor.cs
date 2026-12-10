using Shopee.Core.Coordination;
using Shopee.Hub.Web.Components.Shared;
using Shopee.Hub.Web.Services;

namespace Shopee.Hub.Web.Components.Pages;

/// <summary>Code-behind trang chủ ("/"): hàng thẻ tổng quan + section cảnh báo địa chỉ lấy hàng.</summary>
public partial class Home
{
    /// <summary>Trạng thái đơn coi là "đang chờ xử lý" (chỉ để dựng tooltip) — số thật do
    /// <see cref="HomeOverview.DonChoHomNay"/> tính.</summary>
    private const string TrangThaiCho = HomeOverview.TrangThaiCho;

    private int _ovDonCho;     // đơn "Chờ lấy hàng" xuất hiện HÔM NAY (giờ VN) trên toàn hệ thống
    private List<PickupAlertActiveRow> _alerts = new();
    private DateTimeOffset _ovLoadedAt;
    private bool _alertsOpen = true;   // mặc định MỞ khi có cảnh báo
    private string _alertMsg = "";
    private ConfirmDialog? _confirm;

    private int OvMayOffline => Snap.Machines.Count(m => FleetStateService.MachineOffline(Snap, m.MachineId));

    /// <summary>Có máy offline MÀ đang ôm việc (còn giữ khoá tài khoản) → thẻ tô ĐỎ. Máy tắt mà không giữ việc gì là
    /// chuyện thường (hết ca, tắt máy) → chỉ hiện số, không kêu. Dùng CHUNG hàm đếm với cảnh báo webhook máy offline
    /// để hai chỗ không định nghĩa "đang giữ việc" theo hai kiểu.</summary>
    private bool OvMayOfflineGiuViec => Snap.Machines.Any(m =>
        FleetStateService.MachineOffline(Snap, m.MachineId)
        && MachineOfflineWatch.SoViecDangGiu(Snap, m.MachineId, DateTimeOffset.Now) > 0);

    private string OvMayTitle => OvMayOfflineGiuViec
        ? "CÓ máy offline mà vẫn đang ôm việc — bấm để sang trang Máy client (⟳ Reset việc để nhả khoá)."
        : OvMayOffline > 0
            ? "Có máy offline nhưng không máy nào đang ôm việc. Bấm để sang trang Máy client."
            : "Mọi máy đã đăng ký đều còn nhịp. Bấm để sang trang Máy client.";

    /// <summary>Rút gọn machine_id cho cột "Máy báo" (client gửi id máy, không phải hostname).</summary>
    private static string Short(string id) => id.Length <= 12 ? id : id[..12];

    protected override void OnInitialized()
    {
        base.OnInitialized();
        ReloadOverview();
    }

    protected override void OnFleetTick()
    {
        // Hai nguồn chạm DB (quét bảng đơn + bảng banner) → 10s một lượt, KHÔNG chạy mỗi nhịp 2s. Số máy offline
        // đọc thẳng snapshot nên luôn tươi.
        if ((DateTimeOffset.UtcNow - _ovLoadedAt).TotalSeconds > 10) ReloadOverview();
    }

    /// <summary>Nạp số/danh sách chạm DB của hàng thẻ tổng quan + section cảnh báo. Mỗi nguồn một try/catch:
    /// khoá DB nhất thời ở một bảng không được xoá sổ bảng kia (giữ giá trị lượt trước, y các đường đọc khác).</summary>
    private void ReloadOverview()
    {
        _ovLoadedAt = DateTimeOffset.UtcNow;
        try { _ovDonCho = HomeOverview.DonChoHomNay(Db, DateTimeOffset.UtcNow); }
        catch { /* khoá DB nhất thời → giữ số lượt trước */ }
        try { _alerts = Db.ActivePickupAlerts(); } catch { }
    }

    private void ToggleAlerts()
    {
        _alertsOpen = !_alertsOpen;
        _alertMsg = "";
    }

    /// <summary>
    /// "✓ Đã xử lý" trên web = ĐÚNG thao tác bấm X trên app: gọi thẳng <see cref="HubDatabase.DismissPickupAlert"/>
    /// — CÙNG hàm mà endpoint <c>POST /orders/pickup-alerts/dismiss</c> của client gọi. Hub tăng <c>rev</c>, máy
    /// nào cũng thấy tombstone ở lượt merge kế (client so <c>rev</c>, KHÔNG so mốc thời gian — xem xmldoc
    /// <c>HubDatabase</c> phần pickup alerts và <c>PickupAlertMerge</c>). Ở đây KHÔNG có, và không được có, bất kỳ
    /// phép so mốc giờ chéo máy nào.
    /// <para><c>machineId</c> ghi vào cột <c>updated_by_machine</c> là nhãn <see cref="NguoiGhiWeb"/> để log/bảng
    /// phân biệt "admin đóng từ web" với "một máy client đóng".</para>
    /// </summary>
    private async Task DismissAlert(PickupAlertActiveRow a)
    {
        if (_confirm is null) return;
        if (!await _confirm.AskAsync($"Đóng cảnh báo địa chỉ của {a.ShopLogin}?",
                $"Banner của shop {a.ShopLogin} (tài khoản {a.AccountLogin}) sẽ tắt trên MỌI máy đang chạy tài khoản này, "
                + "y như bấm X trên app. Nếu lỗi vẫn còn thật thì vòng chạy kế của shop đó sẽ báo lại.",
                "✓ Đã xử lý"))
            return;

        var rev = Db.DismissPickupAlert(a.AccountLogin, a.ShopLogin, NguoiGhiWeb);
        _alertMsg = rev > 0
            ? $"✓ Đã đóng cảnh báo {a.ShopLogin} (rev {rev}) — các máy nhận ở lượt đồng bộ kế (~60s)."
            : $"⚠ Không đóng được cảnh báo {a.ShopLogin} (thiếu tài khoản/shop).";
        // Để lại vết ở /logs-view y như đường client (ClientApiEndpoints ghi cùng dạng dòng) — thao tác admin
        // tắt banner cả fleet mà không có vết thì lúc truy "ai tắt lúc nào" chỉ còn cột updated_by_machine.
        Db.AppendLog(new AppendLogRequest(NguoiGhiWeb, "", "info",
            $"orders/pickup-alerts/dismiss (web) acc={a.AccountLogin} shop={a.ShopLogin} rev={rev}"));
        ReloadOverview();   // hiện ngay, khỏi chờ nhịp 10s
    }

    /// <summary>Nhãn ghi vào <c>updated_by_machine</c> khi admin thao tác từ web (không phải máy client nào cả).</summary>
    private const string NguoiGhiWeb = "hub-web";
}
