using Shopee.Core.Infrastructure;

namespace Shopee.Upload;

/// <summary>
/// MỌI đường dẫn dữ liệu riêng của Product Man, gom một chỗ. GĐ3 (gộp vào Suite): dữ liệu KHÔNG chuyển — Product Man (tab trong ShopeeSuite)
/// vẫn đọc/ghi kho cũ <c>%AppData%\ShopeeBackend\Workspace</c> (<see cref="SuitePaths.WorkspaceRoot"/>), kể cả khi <see cref="SuitePaths.Root"/> của
/// app là <c>%AppData%\ShopeeSuite</c>. Việc chuyển dữ liệu sang gốc Suite là GĐ5. Có test chốt (<c>ProductManPathsTests</c>).
/// <list type="bullet">
/// <item><c>upload\seller-accounts.json</c> — danh sách shop + cấu hình (<see cref="Shopee.Core.MassUpload.Seller.SellerAccountStore.DefaultPath"/>)</item>
/// <item><c>upload\upload.db</c> — sổ xuất / SKU / MD5 ảnh (<see cref="Shopee.Core.MassUpload.Images.UploadStore.DefaultDbPath"/>)</item>
/// <item><c>upload\ui-state.json</c> — màn đang mở, shop check đơn đã xoá (<see cref="Services.UploadUiState.DefaultPath"/>)</item>
/// <item><c>upload\video-server.json</c>, <c>upload\video-cache\</c> — máy chủ video + kho đệm</item>
/// <item><c>shared\local-media.json</c> — thư mục video/ảnh đã cào trên máy (dùng chung với Harvest)</item>
/// <item><c>harvest\hub-client.json</c> — CHỈ ĐỌC, để cảnh báo nếu khác Hub của Suite; không bao giờ ghi.</item>
/// </list>
/// Cái dùng chung cả app (machine id, cấu hình Hub) theo gốc của Suite, không nằm ở đây.
/// </summary>
public static class ProductManPaths
{
    public static string Root => SuitePaths.WorkspaceRoot;

    /// <summary><c>&lt;Workspace&gt;\upload</c> (tự tạo).</summary>
    public static string UploadDir => SuitePaths.WorkspaceModuleDir("upload");

    public static string SellerAccountsFile => Shopee.Core.MassUpload.Seller.SellerAccountStore.DefaultPath();

    /// <summary><c>&lt;Workspace&gt;\upload\pm-accounts.db</c> — kho tài khoản &amp; danh sách shop theo tài khoản RIÊNG của Product Man (độc lập Check Đơn).</summary>
    public static string AccountsDb => Path.Combine(UploadDir, "pm-accounts.db");

    public static string UploadDb => Shopee.Core.MassUpload.Images.UploadStore.DefaultDbPath();

    public static string UiStateFile => Path.Combine(UploadDir, "ui-state.json");

    public static string VideoServerFile => Shopee.Core.MassUpload.Video.VideoServerSettings.DefaultPath();

    public static string VideoCacheDir => Shopee.Core.MassUpload.Video.VideoService.DefaultCacheDir();

    /// <summary><c>&lt;Workspace&gt;\shared\local-media.json</c> — KHÔNG tạo thư mục (chỉ đọc).</summary>
    public static string LocalMediaFile => Path.Combine(Root, "shared", "local-media.json");

    /// <summary>File cấu hình Hub CŨ của app Harvest/Product Man (<c>harvest\hub-client.json</c>) — chỉ đọc để so, KHÔNG tạo thư mục.</summary>
    public static string OldHubConfigFile => Path.Combine(Root, "harvest", "hub-client.json");
}
