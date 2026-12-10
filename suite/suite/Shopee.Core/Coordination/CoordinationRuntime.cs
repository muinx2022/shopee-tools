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

    /// <summary>Nhịp sống của SUẤT ĐƠN HÀNG. null = chưa cấu hình Hub.</summary>
    public static OrdersSlotHeartbeat? OrdersSlot { get; private set; }

    /// <summary>true nếu máy này đã kết nối tới một Hub (hub-mode tại chỗ hoặc client).</summary>
    public static bool Active => Client is not null;

    /// <summary>
    /// Khởi tạo điều phối client: <see cref="Client"/> (nếu Hub đã cấu hình) rồi <see cref="InitOrdersSlot"/>.
    /// Dùng cả lúc khởi động lẫn lúc <see cref="Reconnect"/>.
    /// </summary>
    public static void Init()
    {
        InitClientOnlyFromConfig();
        InitOrdersSlot();
    }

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

    /// <summary>Cấu hình client→Hub đang dùng: máy này là Hub → trỏ thẳng localhost (nhanh, khỏi vòng qua
    /// tunnel); ngược lại dùng cấu hình client đã lưu.</summary>
    private static HubClientConfig ResolveClientConfig()
    {
        var srv = HubServerConfigStore.Shared.Current;
        return srv.Enabled && !string.IsNullOrWhiteSpace(srv.ApiToken)
            ? new HubClientConfig { Enabled = true, BaseUrl = $"http://localhost:{srv.Port}", ApiToken = srv.ApiToken }
            : HubClientConfigStore.Shared.Current;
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
        return Active;
    }
}
