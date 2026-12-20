namespace Shopee.Suite.Infrastructure;

/// <summary>
/// Icon vector ĐƠN SẮC (Material filled, viewbox 24×24) của các nút ĐIỀU HƯỚNG MÀN trên ribbon. Ở đây (C#)
/// vì ribbon bind icon qua ViewModel nên cần <c>string</c>; PathIcon tô bằng Foreground nên icon tự đổi màu
/// theo trạng thái tab mà không cần đổi icon.
/// <para>
/// ⚠ Icon <b>HÀNH ĐỘNG</b> (Lưu · Xóa · Tải lại · Chạy · Dừng …) KHÔNG còn ở file này — chúng nằm ở
/// <c>orders/XuLyDonShopee.App/Styles/Icons.axaml</c> (ResourceDictionary, key <c>IconSave</c>,
/// <c>IconDelete</c>… ) để CẢ HAI module dùng chung MỘT NGUỒN: chiều tham chiếu là
/// <c>Shopee.Suite → XuLyDonShopee.App</c> nên bộ icon phải nằm bên orders thì module Đơn hàng mới với tới.
/// <b>BẢNG ÁNH XẠ CHUẨN "mỗi hành động ĐÚNG MỘT icon" nay ở đầu file Icons.axaml đó</b> — tra ở đó, đừng
/// thêm icon hành động vào đây (nhân bản = lại lệch nhau như trước).
/// </para>
/// <para>
/// Màu icon KHÔNG đặt tại chỗ dùng — đặt qua class nút trong <c>Themes/Theme.axaml</c>
/// (<c>.primary</c> → cam · <c>.destructive</c>/<c>.danger</c> → đỏ · <c>.success</c> → xanh · mặc định → xám).
/// </para>
/// </summary>
public static class AppIcons
{
    // ══════════ ĐIỀU HƯỚNG (ribbon) ══════════

    /// <summary>Ô bảng điều khiển — Workspace (Scrape · Import · Update).</summary>
    public const string Dashboard =
        "M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z";

    /// <summary>Trụ cơ sở dữ liệu — Cấu hình (kho tài khoản · workbook · cookie · shop · proxy).</summary>
    public const string Database =
        "M12 3C7.58 3 4 4.79 4 7v10c0 2.21 3.59 4 8 4s8-1.79 8-4V7c0-2.21-3.58-4-8-4zm6 14c0 .5-2.13 " +
        "2-6 2s-6-1.5-6-2v-2.23c1.61.78 3.72 1.23 6 1.23s4.39-.45 6-1.23V17zm0-4.55c-1.3.95-3.58 1.55-6 " +
        "1.55s-4.7-.6-6-1.55V9.64c1.47.83 3.61 1.36 6 1.36s4.53-.53 6-1.36v2.81zM12 9C8.13 9 6 7.5 6 " +
        "7s2.13-2 6-2 6 1.5 6 2-2.13 2-6 2z";

    /// <summary>Kính lúp — Search.</summary>
    public const string Search =
        "M15.5 14h-.79l-.28-.27C15.41 12.59 16 11.11 16 9.5 16 5.91 13.09 3 9.5 3S3 5.91 3 9.5 5.91 16 " +
        "9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 " +
        "9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z";

    /// <summary>Nhóm người — Tài khoản &amp; Proxy.</summary>
    public const string People =
        "M16 11c1.66 0 2.99-1.34 2.99-3S17.66 5 16 5c-1.66 0-3 1.34-3 3s1.34 3 3 3zm-8 0c1.66 0 2.99-1.34 " +
        "2.99-3S9.66 5 8 5C6.34 5 5 6.34 5 8s1.34 3 3 3zm0 2c-2.33 0-7 1.17-7 3.5V19h14v-2.5c0-2.33-4.67-3.5-7-3.5zm8 " +
        "0c-.29 0-.62.02-.97.05 1.16.84 1.97 1.97 1.97 3.45V19h6v-2.5c0-2.33-4.67-3.5-7-3.5z";

    /// <summary>Dàn máy chủ — Trạng thái &amp; Giao việc (đa máy).</summary>
    public const string Servers =
        "M20 13H4c-.55 0-1 .45-1 1v6c0 .55.45 1 1 1h16c.55 0 1-.45 1-1v-6c0-.55-.45-1-1-1zM7 " +
        "19c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zM20 3H4c-.55 0-1 .45-1 1v6c0 .55.45 1 1 " +
        "1h16c.55 0 1-.45 1-1V4c0-.55-.45-1-1-1zM7 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2z";

    /// <summary>Đám mây tải xuống — Harvest (lấy dữ liệu SP Shopee).</summary>
    public const string CloudDownload =
        "M19.35 10.04C18.67 6.59 15.64 4 12 4 9.11 4 6.6 5.64 5.35 8.04 2.34 8.36 0 10.91 0 14c0 3.31 2.69 6 6 6h13c2.76 0 5-2.24 5-5 0-2.64-2.05-4.78-4.65-4.96zM17 13l-5 5-5-5h3V9h4v4h3z";

    /// <summary>Thùng hàng — Dữ liệu sản phẩm (kho Hub).</summary>
    public const string Inventory =
        "M20 2H4c-1 0-2 .9-2 2v3.01c0 .72.43 1.34 1 1.69V20c0 1.1 1.1 2 2 2h14c.9 0 2-.9 2-2V8.7c.57-.35 " +
        "1-.97 1-1.69V4c0-1.1-1-2-2-2zm-5 12H9v-2h6v2zm5-7H4V4h16v3z";

    /// <summary>Hóa đơn dài (receipt_long) — Xử lý đơn Shopee (theo dõi &amp; xử lý đơn · in phiếu).</summary>
    public const string Receipt =
        "M19.5 3.5L18 2l-1.5 1.5L15 2l-1.5 1.5L12 2l-1.5 1.5L9 2 7.5 3.5 6 2v14H3v3c0 1.66 1.34 3 3 " +
        "3h12c1.66 0 3-1.34 3-3V2l-1.5 1.5zM19 19c0 .55-.45 1-1 1s-1-.45-1-1v-3H8V5h11v14zM9 7h6v2H9V7zm7 " +
        "0h2v2h-2V7zm-7 3h6v2H9v-2zm7 0h2v2h-2v-2z";

    /// <summary>Biểu đồ cột — thống kê vận hành đơn hàng.</summary>
    public const string Analytics =
        "M3 3v18h18v-2H5V3H3zm4 12h3v2H7v-2zm0-4h3v3H7v-3zm5-4h3v10h-3V7zm5 3h3v7h-3v-7z";

    /// <summary>Nút play trong vòng tròn — màn "Chạy tự động" (module đơn hàng).</summary>
    public const string PlayCircle =
        "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 14.5v-9l6 4.5-6 4.5z";

    /// <summary>Hai mũi tên đổi chiều — màn "Proxy" (module đơn hàng).</summary>
    public const string SwapHoriz =
        "M6.99 11L3 15l3.99 4v-3H14v-2H6.99v-3zM21 9l-3.99-4v3H10v2h7.01v3L21 9z";

    /// <summary>Loa thông báo (campaign) — tab Marketing (KM của Shop · Combo · Flash Sale).</summary>
    public const string Campaign =
        "M18 11v2h4v-2h-4zm-2 6.61c.96.71 2.21 1.65 3.2 2.39.4-.53.8-1.07 1.2-1.6-.99-.74-2.24-1.68-3.2-2.4-.4.54-.8 1.08-1.2 1.61zM20.4 5.6c-.4-.53-.8-1.07-1.2-1.6-.99.74-2.24 1.68-3.2 2.4.4.53.8 1.07 1.2 1.6.96-.72 2.21-1.65 3.2-2.4zM4 9c-1.1 0-2 .9-2 2v2c0 1.1.9 2 2 2h1v4h2v-4h1l5 3V6L8 9H4zm11.5 3c0-1.33-.58-2.53-1.5-3.35v6.69c.92-.81 1.5-2.01 1.5-3.34z";

    /// <summary>Bánh răng — Cài đặt.</summary>
    public const string Settings =
        "M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58c.18-.14.23-.41.12-.61l-1.92-3.32c-.12-.22-.37-.29-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54c-.04-.24-.24-.41-.48-.41h-3.84c-.24 " +
        "0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96c-.22-.08-.47 0-.59.22L2.74 " +
        "8.87c-.12.21-.08.47.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 " +
        "1.58c-.18.14-.23.41-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 " +
        "2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 " +
        "0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 " +
        "3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z";
}
