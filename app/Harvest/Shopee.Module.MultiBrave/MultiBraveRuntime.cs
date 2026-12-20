using OpenMultiBraveLauncherV3;

namespace Shopee.Modules.MultiBrave;

/// <summary>Khởi tạo/dọn dẹp runtime của engine v31 (cấp port block, thư mục session). Gọi 1 lần
/// lúc app khởi động và lúc thoát.</summary>
public static class MultiBraveRuntime
{
    public static void Initialize() => ScrapeSession.Current.Initialize();
    public static void Cleanup() => ScrapeSession.Current.Cleanup();
    public static void Shutdown() => Cleanup();

    /// <summary>Thư mục phiên hiện hành ("" = chưa <see cref="Initialize"/> hoặc đã <see cref="Cleanup"/>). Cho test / chẩn đoán.</summary>
    public static string SessionRootDirectory => ScrapeSession.Current.RootDirectory;

    /// <summary>Offset block cổng đang giữ của phiên (0 cũng là block 0 hợp lệ — dùng cùng <see cref="SessionRootDirectory"/>).</summary>
    public static int SessionPortOffset => ScrapeSession.Current.PortOffset;

    /// <summary>Chế độ của CẢ process (extension nạp vào Brave, probe, đọc tiến độ extension). Chỉ còn
    /// <see cref="RunnerMode.Harvest"/>. Các tra cứu extension tĩnh của engine (tìm thư mục/ID extension,
    /// biểu thức probe) đọc giá trị này vì không có cấu hình phiên đi kèm.</summary>
    public static RunnerMode Mode { get; private set; } = RunnerMode.Harvest;

    /// <summary>Đặt chế độ process — gọi MỘT lần lúc khởi động (exe Harvest), trước khi dựng <see cref="ScrapeRunner"/>
    /// và mở Brave.</summary>
    public static void SetMode(RunnerMode mode) => Mode = mode;

    /// <summary>Profile Brave RIÊNG của app Harvest (dưới persistent-data).</summary>
    public const string HarvestProfileSubRoot = "harvest-profiles";

    public static string ProfileSubRoot(RunnerMode mode) => HarvestProfileSubRoot;
}
