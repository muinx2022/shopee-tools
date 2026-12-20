using System;
using System.Text.RegularExpressions;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>Log của "Tự động Product Man"</b>: từ 11/12/2026 không còn cửa sổ tiến độ — các SỰ KIỆN của việc tự động được phát qua <see cref="NhatKyTuDong"/> để ô log của Product Man (<c>MainViewModel.LogText</c>) hiện.
/// Chỉ phát: bắt đầu lượt, bắt đầu từng shop ("mở Chi tiết"), KẾT QUẢ từng shop, các lần nghỉ / chờ 429 / thử lại, lỗi / từ chối, tổng kết lượt, dòng trạng thái của lượt tự xoá SP đang bán.
/// KHÔNG phát: nhịp tiến độ (câu tiến độ sống chỉ ở dòng trạng thái ribbon), nhật ký thô của phiên cầu nối (đăng nhập, từng bước extension…) — những thứ đó vẫn vào tệp nhật ký xem-lane (<c>XemLaneFileLog</c>) như cũ.
/// Mỗi sự kiện CHỈ MỘT dòng: dòng giống hệt dòng vừa phát (sau khi bỏ tiền tố / tài khoản) bị bỏ.
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>Tiền tố mọi dòng của việc tự động trong log Product Man.</summary>
    internal const string TienToLogTuDong = "[Tự động]";

    private const string TienToCu = "[Tự động Product Man]";
    private const string TienToTuXoa = "[Tự xoá SP đang bán]";

    /// <summary>Một dòng log đã định dạng cho log Product Man (luồng bất kỳ — người nghe tự chuyển về UI thread, nên gom lô).</summary>
    public event Action<string>? NhatKyTuDong;

    private readonly object _khoaLogPm = new();
    private string _thanLogPmCuoi = string.Empty;

    /// <summary>PURE — dòng log Product Man: <c>[Tự động] [tài khoản] nội dung</c> (tiền tố cũ <c>[Tự động Product Man]</c> được thay bằng MỘT tiền tố <c>[Tự động]</c>).</summary>
    internal static string DinhDangLogTuDong(string? taiKhoan, string cau)
    {
        var than = cau.StartsWith(TienToCu, StringComparison.Ordinal) ? cau[TienToCu.Length..].TrimStart() : cau;
        var tk = string.IsNullOrWhiteSpace(taiKhoan) ? string.Empty : $"[{taiKhoan}] ";
        return $"{TienToLogTuDong} {tk}{than}";
    }

    /// <summary>PURE — dòng nhật ký xem-lane do HOST viết cho việc tự động / tự xoá (mang tiền tố riêng) ⇒ là sự kiện đã chọn lọc, được phát.</summary>
    internal static bool LaDongSuKienTuDong(string cau)
        => cau.StartsWith(TienToCu, StringComparison.Ordinal) || cau.StartsWith(TienToTuXoa, StringComparison.Ordinal);

    private static readonly Regex MauDongPhienDangGhi = new(
        @": mở Chi tiết\.\.\.$|^Nghỉ ~|\(lần chờ \d+/\d+\)|chờ \d+ phút rồi thử lại|^Quản lý SP lỗi:|^Quản lý SP: hết thời gian|đã dừng — chờ extension|extension báo lượt xoá đã kết thúc|hết hạn chờ — đóng cửa sổ|không gửi được lệnh huỷ|không xác minh chắc được shop",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// PURE — dòng của PHIÊN cầu nối (Quản lý SP) nào đáng vào log Product Man: bắt đầu shop, nghỉ / chờ nguội / thử lại, lỗi cả lượt, chờ extension báo xoá xong, cảnh báo xác minh.
    /// Loại: "XONG — / HỎNG —" của từng shop (kết quả đã phát từ <c>baoShop</c>), "bắt đầu" (host đã phát dòng mở lượt), "xác minh shop trước khi xoá…", chatter đăng nhập / extension.
    /// </summary>
    internal static bool LaDongPhienDangGhi(string m) => MauDongPhienDangGhi.IsMatch(m);

    /// <summary>Phát một dòng vào log Product Man (đã lọc, chống trùng liên tiếp). Không ném.</summary>
    private void PhatNhatKyTuDong(string? taiKhoan, string cau)
    {
        var h = NhatKyTuDong;
        if (h is null) { return; }
        var than = cau.StartsWith(TienToCu, StringComparison.Ordinal) ? cau[TienToCu.Length..].Trim() : cau.Trim();
        lock (_khoaLogPm)
        {
            if (than == _thanLogPmCuoi) { return; }
            _thanLogPmCuoi = than;
        }
        try { h(DinhDangLogTuDong(taiKhoan, cau)); } catch { /* người nghe hỏng không được làm vỡ khung */ }
    }

    /// <summary>Dòng từ phiên cầu nối: chỉ phát khi <see cref="LaDongPhienDangGhi"/>.</summary>
    private void PhatDongPhien(string? taiKhoan, string m)
    {
        if (LaDongPhienDangGhi(m)) { PhatNhatKyTuDong(taiKhoan, m); }
    }
}
