using System.Diagnostics.CodeAnalysis;

namespace Shopee.Core.Coordination;

/// <summary>
/// Khởi tạo + giữ các thành phần điều phối phía CLIENT cho cả app dùng chung. Gọi <see cref="Init"/> lúc App
/// khởi động: dựng <see cref="Client"/> (đẩy đơn/phiếu/KM... lên Hub) + <see cref="OrdersSlot"/> (nhịp sống của
/// suất đơn hàng, xem <see cref="MachineSlots"/>). Nếu máy này là Hub → client tự trỏ về localhost; nếu là
/// client thường → dùng URL/token đã cấu hình. Chưa cấu hình → để NoOp (app chạy như cũ).
/// </summary>
public static class CoordinationRuntime
{
    public static HubClient? Client { get; private set; }

    /// <summary>Nhịp sống của SUẤT ĐƠN HÀNG. null = chưa cấu hình Hub (hoặc <see cref="ClientOnly"/>).</summary>
    public static OrdersSlotHeartbeat? OrdersSlot { get; private set; }

    /// <summary>true nếu máy này đã kết nối tới một Hub (hub-mode tại chỗ hoặc client).</summary>
    public static bool Active => Client is not null;

    /// <summary>true → <see cref="Init"/> (và <see cref="Reconnect"/>) chỉ dựng <see cref="Client"/> (không suất đơn hàng,
    /// không heartbeat máy). Đặt MỘT lần lúc khởi động, trước lần init đầu (app Harvest / Product Man). Mặc định false.</summary>
    public static bool ClientOnly { get; set; }

    private static HubClientConfigStore? _clientStore;

    /// <summary>Kho cấu hình client→Hub mà init / <see cref="Reconnect"/> đọc. Mặc định <see cref="HubClientConfigStore.Shared"/>;
    /// app Harvest / Product Man đặt kho RIÊNG (<c>harvest\hub-client.json</c>) MỘT lần lúc khởi động, trước init.
    /// Gán null = về mặc định.</summary>
    [AllowNull]
    public static HubClientConfigStore ClientStore
    {
        get => _clientStore ?? HubClientConfigStore.Shared;
        set => _clientStore = value;
    }

    /// <summary>
    /// Khởi tạo điều phối client: <see cref="Client"/> (nếu Hub đã cấu hình) rồi <see cref="InitOrdersSlot"/> (bỏ qua khi
    /// <see cref="ClientOnly"/>). Dùng cả lúc khởi động lẫn lúc <see cref="Reconnect"/>.
    /// </summary>
    public static void Init()
    {
        InitClientOnlyFromConfig();
        if (!ClientOnly) InitOrdersSlot();
    }

    /// <summary>Tên cũ của <see cref="Init"/> (app Harvest / Product Man gọi bằng tên này).</summary>
    public static void InitForCurrentMode() => Init();

    /// <summary>
    /// Khởi tạo CHỈ <see cref="Client"/> (đẩy đơn/phiếu/+1-đã-bán lên Hub). Việc ĐĂNG KÝ MÁY đi qua
    /// <see cref="InitOrdersSlot"/> bằng id SUẤT ĐƠN HÀNG. Chưa cấu hình → để NoOp.
    /// </summary>
    public static void InitClientOnlyFromConfig()
    {
        var clientCfg = ResolveClientConfig();
        if (!clientCfg.IsConfigured) return;

        var machine = MachineIdentity.Shared;
        Client = new HubClient(clientCfg, machine.MachineId);
    }

    /// <summary>
    /// Bật nhịp sống của SUẤT ĐƠN HÀNG (<c>&lt;id-máy&gt;:orders</c>): đăng ký máy trên Hub + nhận lệnh update app.
    /// Cần <see cref="Client"/> đã dựng — chưa cấu hình Hub → NoOp. Gọi lại khi đang chạy thì dọn bản cũ trước
    /// (chống rò timer, y <see cref="Reconnect"/>).
    /// </summary>
    public static void InitOrdersSlot()
    {
        OrdersSlot?.Dispose();
        OrdersSlot = null;
        if (Client is not { } client) return;
        OrdersSlot = new OrdersSlotHeartbeat(client, MachineIdentity.Shared.MachineId);
    }

    /// <summary>GĐ7: URL / token / mã máy Hub mà app đang dùng — app Harvest truyền cho extension <c>shopee-harvest</c> để
    /// extension TỰ đẩy SP lên Hub (cùng token chung). null = chưa nối Hub. Đọc tươi mỗi lần (Reconnect đổi cấu hình giữa
    /// chừng vẫn đúng). KHÔNG ghi giá trị này ra log.</summary>
    public static Harvest.HarvestHubAccess? HarvestHubAccess()
    {
        if (Client is null) return null;
        var cfg = ResolveClientConfig();
        if (!cfg.IsConfigured || string.IsNullOrWhiteSpace(cfg.ApiToken)) return null;
        return new Harvest.HarvestHubAccess(cfg.BaseUrl.TrimEnd('/'), cfg.ApiToken, MachineIdentity.Shared.MachineId);
    }

    /// <summary>Cấu hình client→Hub đang dùng: máy này là Hub → trỏ thẳng localhost (nhanh, khỏi vòng qua
    /// tunnel); ngược lại dùng cấu hình client đã lưu (<see cref="ClientStore"/>). PUBLIC: UI/kiểm tra hiển thị phải dùng ĐÚNG cấu hình này (cái client thật dùng),
    /// không đọc thẳng <see cref="HubClientConfigStore.Shared"/> — trên máy chủ Hub hai cái khác nhau.</summary>
    public static HubClientConfig ResolveClientConfig()
    {
        var srv = HubServerConfigStore.Shared.Current;
        return srv.Enabled && !string.IsNullOrWhiteSpace(srv.ApiToken)
            ? new HubClientConfig { Enabled = true, BaseUrl = $"http://localhost:{srv.Port}", ApiToken = srv.ApiToken }
            : ClientStore.Current;
    }

    /// <summary>
    /// Áp dụng lại cấu hình client→Hub NGAY (sau khi người dùng lưu ở Cài đặt) mà KHÔNG cần khởi động lại app.
    /// Gỡ kết nối cũ rồi dựng lại từ config hiện tại. Trả về true nếu đã có client (đã cấu hình hợp lệ).
    /// Các điểm dùng đều đọc <see cref="Client"/> tươi mỗi lần nên việc tráo singleton này an toàn.
    /// </summary>
    public static bool Reconnect()
    {
        // Giữ tham chiếu bản CŨ để DISPOSE sau khi tráo singleton: suất đơn hàng có Timer (chỉ gán = null thì
        // đổi URL/token → 2 nhịp song song); HubClient giữ 2 HttpClient → dispose để giải phóng. Dispose SAU khi
        // đã trỏ singleton về bản mới: lệnh đang bay trên client cũ chỉ ném ObjectDisposedException, đã bọc
        // try/catch ở nơi gọi.
        var oldClient = Client;
        var oldOrders = OrdersSlot;
        Client = null;
        OrdersSlot = null;
        oldOrders?.Dispose();
        oldClient?.Dispose();
        Init();
        try { Reconnected?.Invoke(); } catch { /* người nghe hỏng không được làm hỏng việc áp dụng cấu hình Hub */ }
        return Active;
    }

    /// <summary>Bắn SAU mỗi <see cref="Reconnect"/> (cấu hình Hub vừa đổi / vừa kết nối lại). Module phụ thuộc Hub (máy chủ video của Product Man) nghe để tự dựng lại.
    /// Gọi trên luồng đã gọi Reconnect (thường UI) — người nghe tự marshal nếu cần.</summary>
    public static event Action? Reconnected;
}
