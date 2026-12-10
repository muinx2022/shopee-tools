namespace XuLyDonShopee.Core.Services;

/// <summary>
/// Chốt an toàn HỒ SƠ giữa check đơn và cửa sổ list shop (làn Xem) — cửa sổ đó nay thuộc Product Man (<c>Shopee.ProductMan.XemLane</c>) nhưng dùng hồ sơ Brave của tài khoản check đơn
/// (<c>profiles/xem/&lt;id&gt;-&lt;kind&gt;</c>). Check đơn KHÔNG còn dừng / đóng cửa sổ đó khi bấm Dừng; chỉ còn hỏi qua giao diện này ở ba chỗ đụng tới hồ sơ:
/// đổi kiểu đăng nhập (xoá hồ sơ), "Quên shop đã lưu", đổi tên đăng nhập — những việc phải TỪ CHỐI khi cửa sổ của tài khoản đó đang giữ hồ sơ.
/// Host (XemLaneHost) cài; Shopee.App gắn vào <c>AppServices.CuaSoXemGuard</c>. Chưa gắn (app chạy độc lập / test) ⇒ coi như không có cửa sổ xem.
/// </summary>
public interface ICuaSoXemGuard
{
    /// <summary>Cửa sổ list shop hiện thuộc về <paramref name="accountId"/> và còn sống / đang mở dở (đang giữ hồ sơ Brave của tài khoản đó).</summary>
    bool ThuocTaiKhoan(long accountId);

    /// <summary>Đóng cửa sổ list shop nếu nó thuộc <paramref name="accountId"/> (huỷ lượt đang chạy trên đó). Không ném; không thuộc tài khoản đó thì không làm gì.</summary>
    void DongCuaTaiKhoan(long accountId);
}
