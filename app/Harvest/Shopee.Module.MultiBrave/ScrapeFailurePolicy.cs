using Shopee.Core.Harvest;
using Shopee.Core.Proxy;

namespace Shopee.Modules.MultiBrave;

/// <summary>Cách xử lý một khối scrape vừa kết thúc (quyết định của <see cref="ScrapeRunner"/>).</summary>
public enum ScrapeFailureAction
{
    /// <summary>Không lỗi → trả tk về kho.</summary>
    None,
    /// <summary>Captcha → LOẠI tk khỏi khung (đổi tk khác, phần dở vá).</summary>
    Quarantine,
    /// <summary>Đăng nhập tk Shopee thất bại → đánh dấu Failed (Disabled), loại khỏi list acc &amp; khung, đổi tk khác.</summary>
    FailAccount,
    /// <summary>Lỗi HẠ TẦNG TOÀN CỤC (key proxy chết; Harvest: lưu dữ liệu lỗi / workbook đang bị app Update ghi) → DỪNG cả job: đổi tk vô ích, vá/bỏ dòng chỉ tổ thủng dữ liệu.</summary>
    StopJob,
    /// <summary>Lỗi tạm của một tk (proxy lẻ/đứt) → cho tk nghỉ, vá phần dở bằng tk khác.</summary>
    Cooldown,
}

/// <summary>Luật xử lý khối scrape lỗi — TÁCH khỏi <see cref="ScrapeRunner"/> (vốn cần Brave/CDP thật) để
/// test được bằng hàm thuần.</summary>
public static class ScrapeFailurePolicy
{
    /// <summary>Quyết định theo kết quả 1 khối (bản 3 tham số giữ tương thích).</summary>
    public static ScrapeFailureAction Decide(bool errored, bool isCaptcha, string? reason) =>
        Decide(errored, isCaptcha, isLoginFailed: false, reason);

    /// <summary>Quyết định theo kết quả 1 khối: lỗi hạ tầng toàn cục dừng cả job; đăng nhập Shopee thất bại →
    /// <see cref="ScrapeFailureAction.FailAccount"/> (đánh dấu Failed &amp; loại khỏi list acc); captcha khi đang
    /// scrape → <see cref="ScrapeFailureAction.Quarantine"/>; còn lại là lỗi tạm → cooldown.</summary>
    public static ScrapeFailureAction Decide(bool errored, bool isCaptcha, bool isLoginFailed, string? reason)
    {
        if (!errored) return ScrapeFailureAction.None;
        // Harvest: sink (outbox) lỗi = hạ tầng máy, không phải lỗi tk → dừng job như key proxy chết. Scrape không bao
        // giờ sinh tiền tố này nên không đổi hành vi.
        if (HarvestSinkFailure.Is(reason)) return ScrapeFailureAction.StopJob;
        // Harvest: app Update giữ khoá workbook quá hạn chờ → việc của máy, không phải tk (không cooldown / kẹt / bỏ dòng).
        if (HarvestWorkbookLockedException.Is(reason)) return ScrapeFailureAction.StopJob;
        // Harvest GĐ7: bấm nút hộp nổi trượt liên tiếp (zoom / bị che) → việc của máy, không phải tk.
        if (HarvestPanelClickFailure.Is(reason)) return ScrapeFailureAction.StopJob;
        if (ProxyFailure.IsFleetWideProxyFailure(reason)) return ScrapeFailureAction.StopJob;
        if (isLoginFailed) return ScrapeFailureAction.FailAccount;
        if (isCaptcha) return ScrapeFailureAction.Quarantine;
        return ScrapeFailureAction.Cooldown;
    }

    /// <summary>Lý do NGẮN, người-đọc-hiểu-ngay để báo 'failed' lên hub (hiện thẳng trên ô ở trang Giao việc).</summary>
    public static string FleetWideReason(string? reason)
    {
        // Lý do sink có thể là thông điệp lỗi dài nhiều dòng (exception SQLite…) → một dòng, ≤120 ký tự cho ô Hub.
        if (HarvestSinkFailure.Is(reason) || HarvestWorkbookLockedException.Is(reason) || HarvestPanelClickFailure.Is(reason))
            return HarvestSinkFailure.ShortReason(reason!);
        if (reason is not null && reason.Contains("KEY_NOT_FOUND", StringComparison.OrdinalIgnoreCase))
            return "key proxy không tồn tại (KEY_NOT_FOUND) — sửa key rồi chạy lại";
        if (reason is not null && reason.Contains("KEY_EXPIRED", StringComparison.OrdinalIgnoreCase))
            return "key proxy hết hạn (KEY_EXPIRED) — gia hạn key rồi chạy lại";
        return "key proxy KiotProxy không dùng được — kiểm tra key rồi chạy lại";
    }
}
