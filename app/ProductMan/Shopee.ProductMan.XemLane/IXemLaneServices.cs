using System;
using System.Collections.Generic;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Cổng phụ thuộc của <see cref="XemLaneHost"/> vào dữ liệu / dịch vụ của check đơn (tài khoản, hồ sơ, DB shop, lưới Shops, Hub). Shopee.App cài trên <c>AppServices</c> của check đơn
/// (<c>XemLaneServices</c>); test cài bản giả trên SQLite tạm. Host KHÔNG biết gì về <c>XuLyDonShopee.App</c>.
/// <para>Mất một callback là lưới Shops / Hub lệch âm thầm ⇒ mỗi callback có test (XemLaneServicesTests / XemLaneHostTests).</para>
/// </summary>
public interface IXemLaneServices
{
    /// <summary>Thư mục gốc dữ liệu check đơn = <c>dirname(Database.Path)</c>. GIỮ NGUYÊN công thức hồ sơ Xem cũ (<c>BrowserProfilePaths.ForAccountXem(BaseDir, id, kind)</c>) kẻo mất cookie.</summary>
    string BaseDir { get; }

    /// <summary>Thư mục lưu phiếu (Cài đặt check đơn) — phiên cầu nối nhận làm <c>invoiceDir</c>.</summary>
    string InvoiceDir { get; }

    /// <summary>Tài khoản check đơn theo id; null = không có.</summary>
    Account? GetAccount(long id);

    /// <summary>Mọi tài khoản đã lưu (theo thứ tự lưu).</summary>
    IReadOnlyList<Account> GetAccounts();

    /// <summary>Tài khoản đang chọn bên check đơn — CHỈ gợi ý mặc định cho ô chọn; null = chưa chọn.</summary>
    long? DefaultAccountId { get; }

    /// <summary>Kho kết quả shop (đọc số shop, tìm tài khoản cho "Mở shop", dựng login cho vòng).</summary>
    ResultsRepository Results { get; }

    /// <summary>Đọc xong list shop ở picker: lưu DB + báo lưới Shops + báo danh Hub (y như trước khi chuyển — <c>luotChayMoi</c> luôn false).</summary>
    void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops);

    /// <summary>Đọc được số SP + giới hạn của một shop: lưu DB + báo lưới + đẩy Hub.</summary>
    void OnProductCount(long accountId, string shopLogin, int? tongSp, int? gioiHanSp, Action<string>? log);

    /// <summary>Đã XÁC MINH chắc shop của dòng picker (<paramref name="shopLogin"/>) là shop <paramref name="spShopId"/> (đọc <c>shop_info</c> khớp) ⇒ ghi <c>account_shops.sp_shop_id</c>. Không bao giờ gọi với giá trị rỗng.</summary>
    void OnShopVerified(long accountId, string shopLogin, string spShopId, string? tenShop);

    /// <summary>Cấu hình Hub cấp cho extension Product Man (hỏi TƯƠI mỗi lần phóng); null = chưa cấu hình.</summary>
    HubExtensionConfig? LayCauHinhHub();
}
