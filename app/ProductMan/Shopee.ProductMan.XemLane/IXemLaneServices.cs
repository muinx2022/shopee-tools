using System;
using System.Collections.Generic;
using Shopee.Upload.Services;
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

    /// <summary>Đọc xong list shop ở picker: lưu DB + báo lưới Shops + báo danh Hub (y như trước khi chuyển — <c>luotChayMoi</c> luôn false).
    /// <paramref name="danhSachDayDu"/> = <c>true</c> khi quét đủ mọi trang (xoá shop không còn trong tài khoản); <c>false</c> = giữ shop cũ.</summary>
    void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true);

    /// <summary>Đọc được số SP + giới hạn của một shop: lưu DB + báo lưới + đẩy Hub.</summary>
    void OnProductCount(long accountId, string shopLogin, int? tongSp, int? gioiHanSp, Action<string>? log);

    /// <summary>Đã XÁC MINH chắc shop của dòng picker (<paramref name="shopLogin"/>) là shop <paramref name="spShopId"/> (đọc <c>shop_info</c> khớp) ⇒ ghi <c>account_shops.sp_shop_id</c>. Không bao giờ gọi với giá trị rỗng.</summary>
    /// <param name="khopTheoTenThoi">Bằng chứng CHỈ là tên (shop_id của dòng picker khác shop_id đọc được) — khi đó tên hiển thị phải duy nhất trong tài khoản mới được ghi.</param>
    /// <returns><c>null</c> = đã ghi (hoặc không có gì để ghi); khác null = bị TỪ CHỐI theo luật an toàn của <c>ResultsRepository.QuyetDinhGhiSpShopId</c> (câu lý do để host ghi nhật ký).</returns>
    string? OnShopVerified(long accountId, string shopLogin, string spShopId, string? tenShop, bool khopTheoTenThoi = false);

    /// <summary>Thư mục nhật ký bền của làn Xem (file theo ngày <c>xem-lane-yyyy-MM-dd.log</c>); null = không ghi file. Shopee.App trả <c>&lt;Workspace&gt;\logs</c>. Mặc định null để bản giả của test KHÔNG ghi ra dữ liệu thật.</summary>
    string? ThuMucNhatKy => null;

    /// <summary>Thư mục lưu trạng thái bền của tự xoá SP đang bán (số lần lỗi / lùi nhịp / Dừng theo yêu cầu — file <c>tu-xoa-sp-trang-thai.json</c>). null (mặc định) = KHÔNG lưu file (chỉ nhớ trong phiên) — bản giả của test không được ghi vào thư mục dùng chung. Shopee.App trả thư mục dữ liệu check đơn.</summary>
    string? ThuMucTrangThai => null;

    /// <summary>Cấu hình Hub cấp cho extension Product Man (hỏi TƯƠI mỗi lần phóng); null = chưa cấu hình.</summary>
    HubExtensionConfig? LayCauHinhHub();

    /// <summary>
    /// Chốt chống race Shopee theo từng tài khoản: Tab Marketing (làn thứ 3, cổng 47823) có đang chạy cho
    /// <paramref name="accountId"/> không? True ⇒ Product Man từ chối mở / tự động cho tài khoản đó (và Tự xoá SP
    /// tự xếp hàng chờ Marketing xong), nhưng các tài khoản KHÁC vẫn chạy song song bình thường.
    /// </summary>
    bool TaiKhoanDangChayMarketing(long accountId) => false;

    /// <summary>Cấu hình xuất hiện hành của Product Man (thư mục xuất + danh sách shop kèm nhãn / sheet / shop_id) cho việc "Upload sản phẩm". Mặc định null (test không cần).</summary>
    UploadCatalog? LayCauHinhUploadSp() => null;

    /// <summary>Tạo bộ xuất / ghép Excel của Product Man cho lượt Auto Upload theo kế hoạch đã chọn trên form. Mặc định null (test không cần).</summary>
    IAutoUploadRunner? TaoBoXuatAutoUpload(AutoUploadPlan plan) => null;

    /// <summary>Cấu hình Proxy dùng chung cho lượt Gắn video (đọc tươi khi bắt đầu lượt). Mặc định null (chạy trực tiếp IP máy).</summary>
    Shopee.Core.Proxy.SharedProxyConfig? LayCauHinhProxyGanVideo() => null;
}
