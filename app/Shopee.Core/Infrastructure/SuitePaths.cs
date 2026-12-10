namespace Shopee.Core.Infrastructure;

/// <summary>
/// Vị trí dữ liệu dùng chung của các app Shopee. Mọi dữ liệu người dùng (settings, profile, file
/// kết quả) nằm dưới <see cref="Root"/> để không bị xoá khi build lại, và để các module chia sẻ một gốc thống nhất.
/// Gốc phụ thuộc EXE CHỦ (tạm thời, trong lúc gộp app — xem <see cref="IsWorkspaceRoot"/>): app Suite =
/// <c>%AppData%\ShopeeSuite</c>; app Harvest / Product Man cũ = <c>%AppData%\ShopeeBackend\Workspace</c>.
/// </summary>
public static class SuitePaths
{
    /// <summary>Tên knob trong <c>runtimeconfig.json</c> (csproj: <c>&lt;RuntimeHostConfigurationOption Include="Shopee.DataRoot" Value="Workspace" /&gt;</c>).</summary>
    public const string DataRootKnob = "Shopee.DataRoot";

    /// <summary>
    /// true = exe chủ chọn gốc dữ liệu kiểu Workspace (<c>%AppData%\ShopeeBackend\Workspace</c>: app Harvest / Product Man cũ và
    /// các test của chúng — csproj khai knob <see cref="DataRootKnob"/> = <c>Workspace</c>). false (mặc định) = gốc Suite
    /// (<c>%AppData%\ShopeeSuite</c>). Đọc MỘT lần; phải đứng TRƯỚC <see cref="Root"/> trong file (thứ tự khởi tạo static).
    /// </summary>
    public static bool IsWorkspaceRoot { get; } =
        string.Equals(AppContext.GetData(DataRootKnob) as string, "Workspace", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gốc kho dữ liệu của app này: <c>%AppData%\ShopeeSuite</c> (Suite) hoặc <c>%AppData%\ShopeeBackend\Workspace</c>
    /// (<see cref="IsWorkspaceRoot"/>). Nếu có file <c>data-dir.txt</c> đặt CẠNH .exe và chứa một đường dẫn, dùng
    /// <c>&lt;đường dẫn đó&gt;\ShopeeSuite</c> (hoặc <c>\ShopeeBackend\Workspace</c>) làm gốc — cho phép một bản app
    /// khác (vd bản "sync") giữ kho dữ liệu RIÊNG, KHÔNG đụng dữ liệu của bản gốc. Đường dẫn tương đối
    /// được tính theo thư mục .exe; marker lỗi/trống → quay về %AppData%.
    /// </summary>
    public static string Root { get; } = IsWorkspaceRoot
        ? Path.Combine(ResolveAppDataBase(), "ShopeeBackend", "Workspace")
        : Path.Combine(ResolveAppDataBase(), "ShopeeSuite");

    /// <summary>
    /// <c>%AppData%\ShopeeBackend\Workspace</c> — kho dữ liệu CŨ của Product Man (<c>upload\</c>, <c>shared\local-media.json</c>…) và Harvest, LUÔN trỏ đúng đó
    /// bất kể knob <see cref="DataRootKnob"/> (trong ShopeeSuite <see cref="Root"/> là <c>%AppData%\ShopeeSuite</c> nhưng Product Man chạy như tab trong app
    /// đó vẫn đọc/ghi kho cũ — KHÔNG chuyển dữ liệu ở GĐ3, xem plans/2026-12-10-gop-harvest-product-man-vao-suite.md). Cùng cơ chế <c>data-dir.txt</c>
    /// như <see cref="Root"/> (test cách ly). Khi <see cref="IsWorkspaceRoot"/> thì bằng <see cref="Root"/>.
    /// </summary>
    public static string WorkspaceRoot { get; } = Path.Combine(ResolveAppDataBase(), "ShopeeBackend", "Workspace");

    /// <summary>Thư mục con của <see cref="WorkspaceRoot"/> (tự tạo). Product Man dùng cho <c>upload</c>.</summary>
    public static string WorkspaceModuleDir(string module)
    {
        var dir = Path.Combine(WorkspaceRoot, module);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// %AppData%\ShopeeBackend\Data\shopee_data.db — DB của app ShopeeBackend cũ. Harvest CHỈ ĐỌC file này MỘT LẦN để nhập tài khoản + proxy
    /// vào kho riêng (<c>harvest\accounts.json</c>, xem <c>HarvestAccountRepo</c>); không bao giờ ghi. Theo <c>data-dir.txt</c> khi có (test cách ly →
    /// trỏ vào thư mục test, không đụng DB thật của máy); bình thường cố định ở %AppData%.
    /// </summary>
    public static string ShopeeBackendDbPath { get; } = Path.Combine(
        ResolveAppDataBase(), "ShopeeBackend", "Data", "shopee_data.db");

    /// <summary>
    /// true khi <see cref="Root"/> đã bị <c>data-dir.txt</c> chuyển sang thư mục khác (test, bản chạy cách ly).
    /// Khi đó <see cref="RootFile"/> KHÔNG đọc dự phòng %AppData%\ShopeeSuite để khỏi lẫn cấu hình thật của máy.
    /// KHÔNG gán giá trị khởi tạo: <see cref="ResolveAppDataBase"/> đặt cờ này lúc khởi tạo <see cref="Root"/>.
    /// </summary>
    public static bool IsDataDirOverridden { get; private set; }

    /// <summary>Đọc gốc dữ liệu từ <c>data-dir.txt</c> cạnh .exe; không có/hỏng → %AppData%.</summary>
    private static string ResolveAppDataBase()
    {
        try
        {
            var marker = Path.Combine(AppContext.BaseDirectory, "data-dir.txt");
            if (File.Exists(marker))
            {
                var custom = File.ReadAllText(marker).Trim();
                if (!string.IsNullOrWhiteSpace(custom))
                {
                    if (!Path.IsPathRooted(custom))
                        custom = Path.Combine(AppContext.BaseDirectory, custom);
                    var full = Path.GetFullPath(custom);
                    IsDataDirOverridden = true;
                    return full;
                }
            }
        }
        catch { /* marker hỏng → dùng mặc định */ }
        return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    }

    /// <summary>Thư mục dữ liệu riêng của một module (tự tạo nếu chưa có).</summary>
    public static string ModuleDir(string module)
    {
        var dir = Path.Combine(Root, module);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Đường dẫn một file cục bộ-theo-máy NGAY DƯỚI Root (KHÔNG đồng bộ): machine.json, hub-client.json.
    /// Khác ModuleDir ở chỗ không tạo thư mục con; người gọi tự bảo đảm Root tồn tại khi ghi.
    /// </summary>
    public static string RootFile(string name) => ResolveRootFile(
        Root, name, IsDataDirOverridden,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShopeeSuite"));

    /// <summary>
    /// Luật chọn đường dẫn của <see cref="RootFile"/>, tách riêng để test: file dưới <paramref name="root"/> có thì
    /// dùng; chưa có và gốc KHÔNG bị data-dir.txt ghi đè thì dự phòng <paramref name="suiteDir"/>\name nếu file đó có.
    /// Bị ghi đè → luôn trả root\name, không bao giờ đọc kho ShopeeSuite thật của máy.
    /// </summary>
    internal static string ResolveRootFile(string root, string name, bool dataDirOverridden, string suiteDir)
    {
        var primary = Path.Combine(root, name);
        if (dataDirOverridden || File.Exists(primary)) return primary;
        var suitePath = Path.Combine(suiteDir, name);
        if (File.Exists(suitePath)) return suitePath;
        return primary;
    }

    /// <summary>Thư mục cache các file dùng chung tải từ Hub về máy này (workbook, cookie…).</summary>
    public static string HubCacheDir => ModuleDir("hub-cache");

    /// <summary>%AppData%\ShopeeStatApp — dữ liệu của app shopee-stat cũ (dùng để copy account).</summary>
    public static string ShopeeStatDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShopeeStatApp");
}
