using XuLyDonShopee.Core.Models;

namespace XuLyDonShopee.Core.Services;

/// <summary>
/// Hàm THUẦN của kiểu tài khoản <see cref="KieuDangNhap.VaoThang"/> ("vào thẳng banhang"): dựng gói lệnh gửi extension,
/// chuẩn hoá danh sách shop, câu chặn tính năng chưa hỗ trợ. Tách khỏi <see cref="OrdersBridgeSession"/> để test không
/// cần trình duyệt.
/// <para><b>Gói lệnh của subaccount KHÔNG ĐỔI MỘT BYTE</b>: mỗi hàm <c>Lenh*</c> trả đúng object ẩn danh cũ khi
/// <c>vaoThang = false</c>, và chỉ thêm <c>direct = true</c> khi <c>vaoThang = true</c>. Đây là chỗ DUY NHẤT dựng ba
/// lệnh cấp shop (<c>readShopList</c>, <c>openShopDetail</c>, <c>closeShopTab</c>) cho đường check đơn — quên đi qua
/// đây ở một chỗ gửi là lệnh đó chạy theo lối picker trên một tài khoản không có picker.</para>
/// </summary>
public static class VaoThangBanHang
{
    /// <summary>Gói <c>readShopList</c>: subaccount <c>{action}</c>; vào thẳng <c>{action, direct:true}</c> (extension đọc
    /// API <c>shop_info</c> thay vì quét bảng <c>/portal/shop</c>).</summary>
    public static object LenhDocDanhSachShop(bool vaoThang)
        => vaoThang ? new { action = "readShopList", direct = true } : new { action = "readShopList" };

    /// <summary>Gói <c>openShopDetail</c>: subaccount <c>{action, shopId}</c>; vào thẳng thêm <c>direct:true</c> (extension
    /// KHÔNG bấm gì — dùng tab đang đứng, chỉ kiểm shop_id khớp).</summary>
    public static object LenhMoChiTietShop(string shopId, bool vaoThang)
        => vaoThang
            ? new { action = "openShopDetail", shopId, direct = true }
            : new { action = "openShopDetail", shopId };

    /// <summary>Gói <c>closeShopTab</c>: subaccount <c>{action}</c> (KHÔNG đổi, bỏ qua <paramref name="shopId"/>); vào thẳng thêm
    /// <c>direct:true</c> (extension KHÔNG đóng tab — điều hướng về <see cref="ShopeeLoginService.SellerHomeUrl"/>) và, khi biết,
    /// <c>shopId</c> của shop đang chạy: về tới trang chủ extension đọc lại shop_info và BÁO LỖI nếu khác — kiểm lại shop
    /// ở đúng chỗ trình duyệt vừa điều hướng (đăng nhập nhầm tài khoản giữa hai lệnh).</summary>
    public static object LenhDongTabShop(bool vaoThang, string? shopId = null)
        => !vaoThang
            ? new { action = "closeShopTab" }
            : string.IsNullOrWhiteSpace(shopId)
                ? new { action = "closeShopTab", direct = true }
                : new { action = "closeShopTab", direct = true, shopId = shopId.Trim() };

    /// <summary>Gói <c>gotoSellerHome</c> (chỉ vào thẳng): nhờ extension tìm tab banhang/đăng nhập và dò
    /// <c>shop_info</c> tới <paramref name="waitMs"/> ms — người dùng đang tự đăng nhập trong lúc đó.</summary>
    public static object LenhVeTrangChuSeller(int waitMs) => new { action = "gotoSellerHome", waitMs };

    /// <summary>
    /// Danh sách shop của tài khoản vào thẳng = ĐÚNG MỘT shop. Lấy phần tử ĐẦU có <c>ShopId</c> (extension chỉ trả một
    /// dòng, <c>rowKey</c> = shop_id từ <c>shop_info</c>); <b>nhãn shop</b> (<see cref="ShopListItem.LoginName"/>) =
    /// <paramref name="tenDangNhap"/> của tài khoản; tên hiển thị = tên từ <c>shop_info</c>, rỗng thì lấy chính
    /// <paramref name="tenDangNhap"/>. Không có dòng nào dùng được → danh sách RỖNG (caller báo "không đọc được
    /// shop_info").
    /// <para>Vì sao nhãn = tên đăng nhập: <c>account_shops</c>, <c>last_checked_shop_login</c>, <c>prepare_daily</c>,
    /// cột Tên Shop trên GSheet và Hub đều khoá theo nhãn này — shop vào thẳng không có "login của shop" nào khác, và
    /// tên shop trên Shopee có thể đổi bất cứ lúc nào. <b>Đánh đổi đã biết:</b> tên đăng nhập là ô người dùng tự sửa được
    /// trên form, nên sửa nó thì nhãn shop đổi theo (đếm theo ngày, mốc check cuối, dòng GSheet tách làm hai nhãn).</para>
    /// </summary>
    public static IReadOnlyList<ShopListItem> ChuanHoaShop(IReadOnlyList<ShopListItem> docDuoc, string tenDangNhap)
    {
        var nhan = (tenDangNhap ?? string.Empty).Trim();
        var shop = docDuoc.FirstOrDefault(s => s is not null && !string.IsNullOrWhiteSpace(s.ShopId));
        if (shop is null)
        {
            return Array.Empty<ShopListItem>();
        }

        var ten = string.IsNullOrWhiteSpace(shop.ShopName) ? nhan : shop.ShopName.Trim();
        return new[] { new ShopListItem(shop.ShopId.Trim(), ten, nhan) };
    }

    /// <summary>Kết luận khi đối chiếu shop VỪA ĐỌC từ <c>shop_info</c> với shop_id ĐÃ LƯU của tài khoản.</summary>
    public enum KetLuanShopVaoThang
    {
        /// <summary>Tài khoản chưa có shop_id (lần đầu) — chấp nhận shop vừa đọc, ghi log + trạng thái rõ tên và id.</summary>
        LanDau,

        /// <summary>Trùng shop_id đã lưu — đúng shop, chạy tiếp.</summary>
        DungShopDaLuu,

        /// <summary>KHÁC shop_id đã lưu — người dùng đăng nhập nhầm tài khoản (hoặc hồ sơ còn cookie shop khác): DỪNG vòng
        /// trước mọi lệnh cấp shop, không ghi gì xuống DB.</summary>
        KhacShopDaLuu,
    }

    /// <summary>
    /// PURE — <b>shop đang đăng nhập có đúng shop của tài khoản này không.</b> Kẽ hở nếu thiếu hàm này: extension chỉ so
    /// <c>shop_info</c> với chính nó (shopId C# gửi xuống lấy từ cùng lần đọc), nên đăng nhập nhầm tài khoản B trong
    /// hồ sơ của tài khoản A là app chuẩn bị hàng + in phiếu trên shop B mà ghi dưới nhãn A. Nguồn sự thật DUY NHẤT là
    /// shop_id đã lưu ở lần đầu (<c>account_shops.shop_id</c>).
    /// <para>So theo chuỗi sau khi Trim; shop_id đã lưu rỗng/null = chưa có (lần đầu).</para>
    /// </summary>
    public static KetLuanShopVaoThang QuyetDinhShopVaoThang(string? shopIdDaLuu, string? shopIdVuaDoc)
    {
        var cu = (shopIdDaLuu ?? string.Empty).Trim();
        if (cu.Length == 0)
        {
            return KetLuanShopVaoThang.LanDau;
        }
        return string.Equals(cu, (shopIdVuaDoc ?? string.Empty).Trim(), StringComparison.Ordinal)
            ? KetLuanShopVaoThang.DungShopDaLuu
            : KetLuanShopVaoThang.KhacShopDaLuu;
    }

    /// <summary>Câu báo khi <see cref="KetLuanShopVaoThang.KhacShopDaLuu"/> — dùng làm lý do dừng vòng (hiện ra UI).</summary>
    public static string CauShopKhacDaLuu(ShopListItem vuaDoc, string? shopIdDaLuu)
        => $"Đang đăng nhập shop {vuaDoc.ShopName} (id {vuaDoc.ShopId}), tài khoản này đã lưu shop id {shopIdDaLuu?.Trim()}. " + HuongDanGoKhacShop;

    /// <summary>Đoạn hướng dẫn gỡ khi shop đang đăng nhập khác shop đã lưu — dùng chung cho đường đọc shop và đường
    /// kiểm khi đóng tab. <b>THỨ TỰ có chủ đích:</b> "Mở list shop" để đăng xuất/đăng nhập đúng; còn nếu shop ĐÃ LƯU mới là
    /// sai thì phải ĐÓNG cửa sổ "Mở list shop" TRƯỚC rồi mới bấm "Quên shop đã lưu" (nút đó từ chối khi cửa sổ còn mở).</summary>
    public const string HuongDanGoKhacShop =
        "Bấm 'Mở list shop' để mở trình duyệt rồi đăng xuất, đăng nhập đúng shop; "
        + "nếu shop đã lưu là sai thì đóng cửa sổ Mở list shop trước rồi bấm 'Quên shop đã lưu'.";

    /// <summary>Câu lỗi khi extension báo (lúc đóng tab) trình duyệt đang ở shop KHÁC shop vừa chạy — <paramref name="loiExtension"/>
    /// là nguyên văn gói <c>error</c> (chứa <see cref="OrdersBridgeChannel.MocLoiKhacShopKhiDongTab"/>).</summary>
    public static string CauKhacShopKhiDongTab(string? loiExtension)
        => "Giữa lúc chạy, trình duyệt đã chuyển sang shop khác (" + (loiExtension ?? "không rõ").Replace("Extension báo lỗi: ", "") + "). " + HuongDanGoKhacShop;

    /// <summary>
    /// <b>DỰNG <see cref="OrdersLoginParams"/> cho MỘT vòng / MỘT lát cắt</b> từ tài khoản + kho — MỘT cửa chung cho vòng nền
    /// (<c>AccountSession</c>) và lát cắt (<c>AccountsViewModel.ChayLatCatAsync</c>). Hai nơi tự dựng là hai nơi có thể quên
    /// nạp <see cref="OrdersLoginParams.ShopIdDaLuu"/> — mà quên là đăng nhập NHẦM shop được chấp nhận câm lặng (đã bị đo:
    /// đột biến bỏ nạp ở một chỗ mà 115/115 test vẫn xanh).
    /// <para><b>Phải gọi LẠI mỗi vòng/lát</b>, không giữ kết quả từ lần dựng đầu: lần đầu ghi shop_id xong thì vòng sau mới có gì để so.</para>
    /// <para>shop_id tra theo TÀI KHOẢN (<see cref="Data.ResultsRepository.GetShopIdCuaTaiKhoan"/>), KHÔNG theo nhãn shop: nhãn =
    /// tên đăng nhập, sửa tên đăng nhập (kể cả đổi hoa/thường) mà tra theo nhãn là rơi về "lần đầu" và chấp nhận mọi shop.
    /// Kiểu subaccount: <see cref="OrdersLoginParams.ShopIdDaLuu"/> luôn null.</para>
    /// </summary>
    public static OrdersLoginParams DungLoginChoVong(Account acc, Data.ResultsRepository results)
        => new(acc.Email, acc.Password, acc.VerifyEmail, acc.VerifyEmailPassword, acc.KieuDangNhap,
            acc.KieuDangNhap == KieuDangNhap.VaoThang ? results.GetShopIdCuaTaiKhoan(acc.Id) : null);

    /// <summary>
    /// Câu chặn của tính năng CHƯA hỗ trợ cho tài khoản vào thẳng (KM / Combo / Flash Sale / các nút dò DOM — chúng
    /// bấm "Chi tiết" trên picker và lặp nhiều shop). <c>null</c> = tài khoản này được chạy (kiểu subaccount).
    /// Chặn ở cửa vào để KHÔNG chạy rồi gãy giữa chừng trên shop thật.
    /// </summary>
    public static string? CauChanTinhNang(KieuDangNhap kieu, string tenTinhNang)
        => kieu == KieuDangNhap.VaoThang
            ? $"Tài khoản vào thẳng banhang chưa hỗ trợ {tenTinhNang} — chỉ chạy check đơn (đổi kiểu đăng nhập về subaccount nếu cần tính năng này)."
            : null;
}

/// <summary>Shop đang đăng nhập (đọc từ <c>shop_info</c>) KHÁC shop_id đã lưu của tài khoản vào thẳng — ném từ
/// <see cref="OrdersBridgeSession.DocDanhSachShopAsync"/> TRƯỚC khi bắn <c>onShopListRead</c> (không ghi DB) để mọi
/// đường đọc shop (vòng chạy, mở lại giữa vòng, lát cắt) dừng đúng một kiểu. <see cref="Exception.Message"/> là câu hiện ra UI.</summary>
internal sealed class ShopVaoThangKhacException : Exception
{
    public ShopVaoThangKhacException(string message) : base(message) { }
}
