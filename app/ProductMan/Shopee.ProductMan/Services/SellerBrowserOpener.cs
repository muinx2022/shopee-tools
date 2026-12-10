using Shopee.Core.MassUpload.Seller;
using Shopee.Core.MassUpload.Seller.Login;

namespace Shopee.Upload.Services;

/// <summary>Chỗ mở Brave của màn chính — tách ra để test luật "mỗi lúc một Brave" / "tắt app thì đóng Brave" bằng bản giả.
/// Từ GĐ3 (gộp vào Suite) KHÔNG còn bản thật: đường mở Brave riêng đã bị bỏ — Product Man chỉ dùng cửa sổ Xem của check đơn (<see cref="IMoShopClient"/>).
/// Giao diện còn lại chỉ để test bản giả (mã phần đăng nhập/proxy trong <see cref="MainViewModel"/> là mã chết chờ dọn ở GĐ5).</summary>
public interface ISellerBrowserOpener
{
    Task<SellerGateResult> OpenAsync(SellerAccount account, SellerUploadSettings settings, string profileDir, CancellationToken ct);

    /// <summary>Như <see cref="OpenAsync"/> nhưng mở chế độ <see cref="SellerLaunchMode.Login"/> (CDP loopback, GĐ5b) — cùng gate,
    /// cùng mọi luật proxy / IP.</summary>
    Task<SellerGateResult> OpenForLoginAsync(SellerAccount account, SellerUploadSettings settings, string profileDir, CancellationToken ct);

    /// <summary>Chạy luồng đăng nhập Shopee trên Brave chế độ đăng nhập; xong thì ngắt Playwright, KHÔNG đóng Brave.
    /// <paramref name="log"/> / <paramref name="status"/> gọi từ luồng nền.</summary>
    Task<SellerLoginResult> LoginAsync(SellerBrowserSession session, SellerLoginCredentials credentials, Action<string> log,
        Action<string> status, CancellationToken ct);

    /// <summary>Còn tiến trình Brave nào chạy trên profile của phiên không (quét tiến trình — chậm, gọi ngoài luồng UI). Dùng khi
    /// không hỏi được <c>Process.HasExited</c> (Process đã bị dispose sau một lần đóng thất bại).</summary>
    bool IsBrowserRunning(SellerBrowserSession session);
}
