using XuLyDonShopee.Core.Models;

namespace XuLyDonShopee.Core.Data;

/// <summary>
/// Chuyển <see cref="KieuDangNhap"/> ↔ chuỗi lưu ở cột <c>accounts.login_type</c>. Hàm THUẦN, tách khỏi repo để test
/// được hai chiều + ca giá trị lạ mà không cần DB.
/// <para><b>Chuỗi cố định, KHÔNG dùng tên enum</b> (<c>ToString()</c>): đổi tên một thành viên enum sau này không
/// được làm đổi giá trị đã ghi xuống đĩa của người dùng.</para>
/// </summary>
public static class KieuDangNhapDb
{
    /// <summary>Giá trị cột của <see cref="KieuDangNhap.Subaccount"/> — cũng là DEFAULT của cột.</summary>
    public const string MaSubaccount = "subaccount";

    /// <summary>Giá trị cột của <see cref="KieuDangNhap.VaoThang"/>.</summary>
    public const string MaVaoThang = "vao_thang";

    /// <summary>Kiểu → chuỗi lưu DB.</summary>
    public static string ToDb(KieuDangNhap kieu) => kieu == KieuDangNhap.VaoThang ? MaVaoThang : MaSubaccount;

    /// <summary>
    /// Chuỗi DB → kiểu. <b>Giá trị lạ / rỗng / null → <see cref="KieuDangNhap.Subaccount"/></b>: một giá trị không
    /// đọc được mà đoán thành "vào thẳng" thì tài khoản cũ sẽ bị phóng Brave ra trang đăng nhập và ĐỨNG CHỜ người
    /// dùng — hỏng lặng; đoán thành subaccount là lối đã chạy hàng tháng.
    /// </summary>
    public static KieuDangNhap TuDb(string? ma)
        => string.Equals(ma?.Trim(), MaVaoThang, StringComparison.OrdinalIgnoreCase)
            ? KieuDangNhap.VaoThang
            : KieuDangNhap.Subaccount;
}
