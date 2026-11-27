using System.Globalization;
using Shopee.Core.Coordination;

namespace Shopee.Hub;

/// <summary>
/// GĐ15 đợt 2 (vòng sửa 1, R1) — Hub TỰ tính lại cảnh báo độ tin cậy của dữ liệu đơn trước khi cho tạo / giao yêu cầu xoá, HÀM THUẦN. Cùng ngưỡng và cùng phân loại
/// với <c>LocSpKhongBanDuoc.CanhBaoDuLieuCoLoai</c> của app (hai bản Core riêng nên ngưỡng chép sang đây; test song song từng ca ở <c>SellerShopDataWarningsTests</c>).
/// <b>MỌI cảnh báo đều chặn</b> (vòng sửa 3 bỏ hẳn ngoại lệ "shop bán chậm"):
/// <list type="bullet">
/// <item><c>coverage</c>: <c>OrdersFrom</c> null (chưa có đơn nào) hoặc &gt; now − Days;</item>
/// <item><c>stale-push</c>: <c>LastPushAt</c> cũ hơn 3 ngày;</item>
/// <item><c>no-orders-in-window</c>: Hub có đơn từ trước mà KHÔNG có đơn không huỷ nào trong N ngày; nếu không thì:
/// <c>stale-orders</c> (vòng 3, T3): đơn KHÔNG huỷ MỚI nhất có giờ ≤ now (<c>OrdersTo</c>) cách bây giờ &gt; 7 ngày, hoặc không có đơn nào như vậy; và
/// <c>order-gap</c> (T2): khoảng trống dài nhất <c>LongestGap</c> (đầu cửa sổ → đơn → … → bây giờ) &gt; 7 ngày;</item>
/// <item><c>low-match</c>: 0 đơn khớp (từ 3 đơn), tỉ lệ khớp &lt; 50% (từ 20 đơn), hoặc dưới 20 đơn để xác nhận;</item>
/// <item><c>shared-orders-shop</c>: shop check đơn ghép với từ 2 shop bán.</item>
/// </list>
/// Dữ liệu vào là <see cref="SellerShopSalesCalc.Tinh"/> với <c>soNgay = Days</c> (có <c>LongestGap</c> / <c>Match</c>).
/// </summary>
public static class SellerShopDataWarnings
{
    public const int StalePushDays = 3;

    /// <summary>Khoảng trống dài nhất (<c>LongestGap</c>, gồm đoạn cuối tới bây giờ) &gt; chừng này ngày → <c>order-gap</c>.</summary>
    public const int OrderGapDays = 7;

    /// <summary>Đơn không huỷ mới nhất (giờ ≤ now) cách bây giờ quá chừng này ngày → <c>stale-orders</c>.</summary>
    public const int StaleOrdersDays = 7;
    public const double MatchRatio = 0.5;
    public const int MinOrdersForRatio = 20;
    public const int MinOrdersForNoMatch = 3;

    private static string Ngay(DateTimeOffset t) =>
        Shopee.Hub.Web.Services.GioVietNam.Doi(t).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>MỌI cảnh báo của <paramref name="r"/> (số liệu bán đã tính với <paramref name="days"/>), theo thứ tự cố định. Tất cả đều chặn xoá.</summary>
    public static List<SellerShopDeleteWarning> Tinh(SellerShopSalesResponse r, int days, DateTimeOffset now, string? tenShopBan = null)
    {
        var ds = new List<SellerShopDeleteWarning>();
        void Them(string kind, string text) => ds.Add(new SellerShopDeleteWarning(kind, text));

        if (r.OrdersFrom is not { } tu) Them(SellerShopDeleteWarningKinds.Coverage, "Shop check đơn chưa có đơn nào trên Hub.");
        else if (tu > now.AddDays(-days))
            Them(SellerShopDeleteWarningKinds.Coverage, $"Đơn của shop này mới có từ {Ngay(tu)} — chưa phủ hết {days} ngày.");

        if (r.LastPushAt is { } day && now - day > TimeSpan.FromDays(StalePushDays))
            Them(SellerShopDeleteWarningKinds.StalePush, $"Shop check đơn chưa đẩy đơn lên Hub từ {Ngay(day)}.");

        if (r.WindowDays != days)
            Them(SellerShopDeleteWarningKinds.Coverage, $"Chưa kiểm được khoảng trống đơn / tỉ lệ khớp cho {days} ngày.");
        else
        {
            if (r.OrdersFrom is not null && r.Match is { OrdersConsidered: 0 })
                Them(SellerShopDeleteWarningKinds.NoOrdersInWindow, $"Không có đơn nào trong {days} ngày gần nhất.");
            else
            {
                // Đoạn cuối "đơn mới nhất → bây giờ": LastPushAt có thể tươi giả (đơn cũ đẩy lại) nên xét thẳng đơn KHÔNG huỷ mới nhất có giờ ≤ now (OrdersTo).
                if (r.OrdersFrom is not null && r.OrdersTo is null)
                    Them(SellerShopDeleteWarningKinds.StaleOrders, "Hub không có đơn nào hợp lệ (không huỷ, giờ không ở tương lai) — không biết máy check đơn có còn chạy không.");
                else if (r.OrdersTo is { } to && now - to > TimeSpan.FromDays(StaleOrdersDays))
                    Them(SellerShopDeleteWarningKinds.StaleOrders,
                        $"Đơn (không huỷ) mới nhất trên Hub là ngày {Ngay(to)}, cách đây {(int)Math.Floor((now - to).TotalDays)} ngày (> {StaleOrdersDays} ngày) — có thể máy check đơn đã ngừng chạy, SP có thể đã bán sau ngày đó.");
                // Khoảng trống dài nhất (đoạn đầu cửa sổ, giữa các đơn, và đoạn cuối tới bây giờ) > 7 ngày.
                if (r.LongestGap is { } g && g.To - g.From > TimeSpan.FromDays(OrderGapDays))
                    Them(SellerShopDeleteWarningKinds.OrderGap,
                        $"Từ {Ngay(g.From)} đến {Ngay(g.To)} không có đơn nào trên Hub ({(int)Math.Floor((g.To - g.From).TotalDays)} ngày, > {OrderGapDays} ngày).");
            }
            if (r.Match is { OrdersConsidered: > 0 } m)
            {
                if (m.OrdersMatched == 0 && m.OrdersConsidered >= MinOrdersForNoMatch)
                    Them(SellerShopDeleteWarningKinds.LowMatch, $"Không đơn nào khớp SP của shop này (0/{m.OrdersConsidered} đơn) — gần như chắc ghép nhầm shop.");
                else if (m.OrdersConsidered >= MinOrdersForRatio && m.OrdersMatched < MatchRatio * m.OrdersConsidered)
                    Them(SellerShopDeleteWarningKinds.LowMatch,
                        $"Chỉ {(int)Math.Floor(100.0 * m.OrdersMatched / m.OrdersConsidered)}% đơn khớp SP của shop này ({m.OrdersMatched}/{m.OrdersConsidered} đơn).");
                if (m.OrdersConsidered < MinOrdersForRatio)
                    Them(SellerShopDeleteWarningKinds.LowMatch, $"Chỉ có {m.OrdersConsidered} đơn trong {days} ngày — quá ít để xác nhận đã ghép đúng shop.");
            }
        }

        if (r.OtherLinkedShops is { Count: > 0 } khac)
        {
            var ten = new List<string> { string.IsNullOrWhiteSpace(tenShopBan) ? "shop này" : tenShopBan.Trim() };
            ten.AddRange(khac.Select(k => string.IsNullOrWhiteSpace(k.Name) ? "shop " + k.ShopId : k.Name!.Trim()));
            Them(SellerShopDeleteWarningKinds.SharedOrdersShop, $"Shop check đơn đang ghép với {ten.Count} shop bán ({string.Join(", ", ten)}) — có thể ghép nhầm.");
        }
        return ds;
    }
}
