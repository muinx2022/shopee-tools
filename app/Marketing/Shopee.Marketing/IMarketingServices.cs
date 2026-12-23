using System;
using System.Collections.Generic;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing;

/// <summary>
/// Cổng phụ thuộc của <see cref="MarketingHost"/> và <see cref="MarketingViewModel"/> vào dữ liệu chung của
/// module Đơn hàng (tài khoản, hồ sơ, kết quả shop, cấu hình KM, đồng bộ Hub) và guard làn Xem (Product Man).
/// Shopee.App cài trên <c>AppServices</c> + <c>XemLaneHost</c>; test cài bản giả trên SQLite tạm.
/// Project này KHÔNG tham chiếu <c>XuLyDonShopee.App</c> hay <c>Shopee.ProductMan</c>.
/// </summary>
public interface IMarketingServices
{
    /// <summary>Thư mục gốc dữ liệu = <c>dirname(Database.Path)</c> để đặt <c>profiles/marketing/&lt;id&gt;-&lt;kind&gt;</c> cùng cây <c>profiles/</c>.</summary>
    string BaseDir { get; }

    /// <summary>Thư mục lưu phiếu (phiên cầu nối nhận làm <c>invoiceDir</c>).</summary>
    string InvoiceDir { get; }

    /// <summary>Tài khoản theo id; null = không có.</summary>
    Account? GetAccount(long id);

    /// <summary>Toàn bộ tài khoản đã lưu.</summary>
    IReadOnlyList<Account> GetAccounts();

    /// <summary>Kho kết quả shop (đọc danh sách shop, số SP chương trình theo ngày, ghi <c>program_daily</c>).</summary>
    ResultsRepository Results { get; }

    /// <summary>Kho cấu hình KM / Combo / Flash Sale (<c>km_config</c>).</summary>
    KmConfigRepository KmConfig { get; }

    /// <summary>Đọc xong list shop ở picker: lưu DB + báo danh Hub (<c>luotChayMoi = false</c>, không xóa tick check đơn).
    /// <paramref name="danhSachDayDu"/> = <c>true</c> khi quét đủ mọi trang (xoá shop không còn trong tài khoản); <c>false</c> = giữ shop cũ.</summary>
    void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true);

    /// <summary>Ghi số SP chương trình vừa tạo cho shop (khi <paramref name="soSp"/> khác null) và phát sự kiện cập nhật UI.</summary>
    void OnShopProgram(long accountId, LoaiChuongTrinh loai, string shopLabel, bool dangChay, int? soSp);

    /// <summary>Báo worker đồng bộ hồ sơ KM (<c>OrdersModuleHost.KmSync</c>) đẩy thay đổi lên Hub ngay.</summary>
    void OnKmConfigChanged();

    /// <summary>Id máy hiện tại (rỗng khi chưa cấu hình Hub) — đọc TƯƠI mỗi lần gọi.</summary>
    string MayNay();

    /// <summary>Tra tên máy hiển thị từ id máy; null = chưa biết.</summary>
    string? TraTenMay(string machineId);

    /// <summary>
    /// Chốt chống race Shopee theo từng tài khoản: Product Man (làn Xem) có đang mở / chạy cho
    /// <paramref name="accountId"/> không? True ⇒ Marketing KHÔNG chạy song song tài khoản này (bảo đảm tối đa
    /// 2 phiên/tài khoản: Check đơn + 1 trong 2). Tài khoản khác vẫn chạy bình thường.
    /// </summary>
    bool TaiKhoanDangBanBenProductMan(long accountId) => false;

    /// <summary>Thư mục nhật ký bền (<c>marketing-yyyy-MM-dd.log</c>); null = không ghi đĩa (test).</summary>
    string? ThuMucNhatKy => null;

    /// <summary>Thư mục lưu trạng thái bền tiến độ vòng (<c>km-tien-do.json</c>); null = chỉ giữ trong bộ nhớ (test).</summary>
    string? ThuMucTrangThai => null;

    /// <summary>Đọc lựa chọn KM/Combo/Flash và cờ lịch tự động của một tài khoản.</summary>
    MarketingChonChay GetSelection(long accountId)
    {
        var cf = KmConfig.Get(accountId);
        return new MarketingChonChay(accountId, cf.TuDong, cf.ComboBat, cf.FlashBat, cf.TuDong || cf.ComboBat || cf.FlashBat);
    }

    /// <summary>Lưu lựa chọn KM/Combo/Flash và cờ lịch tự động của một tài khoản.</summary>
    void SaveSelection(MarketingChonChay selection) { }

    /// <summary>Số Subaccount Marketing được phép chạy song song (1..4).</summary>
    int GetSoLuongSongSong() => 1;

    /// <summary>Lưu số Subaccount Marketing được phép chạy song song (kẹp 1..4).</summary>
    void SaveSoLuongSongSong(int soLuong) { }

    /// <summary>Kho tài khoản có hỗ trợ thêm/sửa/xóa Subaccount trực tiếp trong Marketing không.</summary>
    bool CanManageAccounts => false;

    /// <summary>Thêm hoặc cập nhật Subaccount Marketing.</summary>
    MarketingAccountSaveResult SaveAccount(MarketingAccountInput input)
        => new(false, null, "Kho tài khoản chưa hỗ trợ chỉnh sửa.");

    /// <summary>Xóa Subaccount Marketing; trả null nếu thành công hoặc câu lý do nếu bị chặn.</summary>
    string? DeleteAccount(long accountId) => "Kho tài khoản chưa hỗ trợ xóa.";

    /// <summary>Có nguồn Check Đơn để nhập Subaccount 1 chiều không.</summary>
    bool CanImportFromCheckDon => false;

    /// <summary>Xem trước danh sách Subaccount có thể nhập từ Check Đơn.</summary>
    IReadOnlyList<MarketingCheckDonPreviewItem> PreviewImportFromCheckDon()
        => Array.Empty<MarketingCheckDonPreviewItem>();

    /// <summary>Thực hiện nhập 1 chiều Subaccount từ Check Đơn (không ghi đè tài khoản đã có).</summary>
    MarketingImportCheckDonResult ImportFromCheckDon()
        => new(0, 0, 0, "Không có nguồn Check Đơn.");
}
