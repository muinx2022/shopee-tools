namespace XuLyDonShopee.Core.Models;

/// <summary>
/// Một tài khoản Shopee được lưu trong hệ thống.
/// </summary>
public class Account
{
    public long Id { get; set; }

    /// <summary>User đăng nhập (email hoặc tên đăng nhập tùy ý, bắt buộc, không trùng).</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Mật khẩu đăng nhập (bắt buộc). Bước đầu lưu dạng thường.</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>Số điện thoại (tùy chọn).</summary>
    public string? Phone { get; set; }

    /// <summary>Cookie đăng nhập Shopee (tùy chọn).</summary>
    public string? Cookie { get; set; }

    /// <summary>Ghi chú (tùy chọn).</summary>
    public string? Note { get; set; }

    /// <summary>API key KiotProxy riêng của tài khoản (tùy chọn). Có → mở trang bán hàng dùng proxy sticky theo key này.</summary>
    public string? ProxyKey { get; set; }

    /// <summary>Địa chỉ lấy hàng mặc định (tỉnh/thành, chọn từ danh sách cố định trên form). Null = chưa chọn → app coi như Thanh Hóa.</summary>
    public string? PickupAddress { get; set; }

    /// <summary>Hộp thư Hotmail/Outlook nhận mail xác minh của Shopee (tùy chọn). Có → khi Shopee bắt verify
    /// đăng nhập, phiên tự mở hộp thư này để lấy mail xác nhận.</summary>
    public string VerifyEmail { get; set; } = "";

    /// <summary>Mật khẩu hộp thư Hotmail/Outlook xác minh (tùy chọn). Lưu dạng thường (đồng mức với Password).</summary>
    public string VerifyEmailPassword { get; set; } = "";

    /// <summary>Kiểu đăng nhập (lối vào Seller Centre): <see cref="KieuDangNhap.Subaccount"/> (mặc định, lối cũ qua
    /// Nền tảng tài khoản phụ) hoặc <see cref="KieuDangNhap.VaoThang"/> (shop riêng: mở thẳng banhang.shopee.vn, người
    /// dùng tự đăng nhập). Lưu ở <c>accounts.login_type</c>.</summary>
    public KieuDangNhap KieuDangNhap { get; set; } = KieuDangNhap.Subaccount;

    /// <summary>Trạng thái tài khoản.</summary>
    public AccountStatus Status { get; set; } = AccountStatus.ChuaKiemTra;

    /// <summary>
    /// Thời điểm (UTC) lần cuối "Chạy tự động" phát hiện phiên KHÔNG tự xác minh được (còn kẹt ở trang
    /// verify/login/captcha khi kết thúc lượt). <c>null</c> = bình thường. Cờ BỀN (lưu DB) để danh sách
    /// "TK chưa xác nhận" còn đó qua restart; tự gỡ (về null) khi phiên đăng nhập được. Do
    /// <see cref="Data.AccountRepository.MarkVerifyFailed"/>/<see cref="Data.AccountRepository.ClearVerifyFailed"/>
    /// quản — form CRUD KHÔNG đụng tới (Insert/Update bỏ qua cột này).
    /// </summary>
    public DateTime? VerifyFailedAt { get; set; }

    /// <summary>Thời điểm tạo (UTC).</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Thời điểm sửa gần nhất (UTC).</summary>
    public DateTime UpdatedAt { get; set; }
}
