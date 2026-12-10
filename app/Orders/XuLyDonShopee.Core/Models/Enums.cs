namespace XuLyDonShopee.Core.Models;

/// <summary>Trạng thái của một tài khoản Shopee.</summary>
public enum AccountStatus
{
    /// <summary>Chưa kiểm tra.</summary>
    ChuaKiemTra = 0,

    /// <summary>Đang hoạt động bình thường.</summary>
    HoatDong = 1,

    /// <summary>Bị khóa.</summary>
    BiKhoa = 2
}

/// <summary>
/// KIỂU ĐĂNG NHẬP của một tài khoản — quyết định app đi lối nào để vào Seller Centre.
/// <para>Lưu DB ở <c>accounts.login_type</c> dạng chuỗi (xem <see cref="Data.KieuDangNhapDb"/>): giá trị đọc ra
/// không nhận diện được thì về <see cref="Subaccount"/> — tài khoản cũ chạy y như trước khi có cột này.</para>
/// </summary>
public enum KieuDangNhap
{
    /// <summary>Lối cũ (mặc định): <c>subaccount.shopee.com/account</c> → "Kênh Người bán" → trang chọn shop
    /// <c>/portal/shop</c> → lặp từng shop bằng "Chi tiết". Có Playwright + Hotmail đọc mã làm đường lui.</summary>
    Subaccount = 0,

    /// <summary>Shop riêng (tài khoản chính): app mở Brave thẳng <c>banhang.shopee.vn</c> rồi ĐỨNG CHỜ người dùng
    /// TỰ đăng nhập — không điền gì, không Playwright, không Hotmail. Đăng nhập xong trang đó ĐÃ là trang của shop
    /// (không có trang chọn shop), nên tài khoản chỉ có đúng MỘT shop, đọc từ API <c>shop_info</c>.</summary>
    VaoThang = 1,
}
