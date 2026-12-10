using System.Diagnostics;
using Shopee.Core.Infrastructure;
using Shopee.Core.Platform;

namespace Shopee.Core.Browser;

/// <summary>
/// DỌN BRAVE MỒ CÔI của app: <see cref="StartupSweep"/> giết brave.exe/chrome/msedge có --user-data-dir nằm
/// trong thư mục profile của app (đăng ký qua <see cref="AddManagedRoot"/>) — rác sót sau lần chạy trước bị
/// treo/crash. Chạy 1 lần lúc khởi động (module Đơn hàng gọi qua <c>OrdersModuleHost</c>).
///
/// LƯU Ý "app chết thì ai dọn": trần CỨNG khi app treo/chết do <see cref="BraveJobObject"/> (KILL_ON_JOB_CLOSE)
/// lo — OS tự ép, không cần code app.
///
/// AN TOÀN: chỉ đụng browser có user-data-dir nằm trong root của app → KHÔNG bao giờ chạm Brave cá nhân
/// (nằm ở %LocalAppData%\BraveSoftware) hay Brave của app khác.
/// </summary>
public static class BraveFleet
{
    // Thư mục gốc chứa MỌI profile Brave do app tạo (persistent-data). Brave có --user-data-dir nằm
    // trong đây = "của app"; ngoài đây = Brave cá nhân/khác → tuyệt đối không đụng.
    private static readonly string ManagedRoot = NormalizePath(SuitePaths.ModuleDir("persistent-data"));

    // Root phụ (vd %APPDATA%\XuLyDonShopee\profiles của module Đơn hàng) — đăng ký lúc boot qua
    // AddManagedRoot. Sweep chỉ đụng browser có --user-data-dir nằm dưới các root này.
    // GIÁ TRỊ = phạm vi quét: 0 = quét CẢ định kỳ lẫn lúc khởi động; 1 = CHỈ quét lúc khởi động.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ExtraManagedRoots =
        new(StringComparer.OrdinalIgnoreCase);

    private const byte QuetDinhKy = 0;
    private const byte ChiQuetLucKhoiDong = 1;

    /// <summary>Tiến trình vừa sinh dưới ngưỡng này thì CHỪA ở nhịp định kỳ — nó có thể đang trong khoảng
    /// giữa "đã phóng" và "kịp đăng ký profile sống".</summary>
    private static readonly TimeSpan TuoiToiThieuCoiLaMoCoi = TimeSpan.FromSeconds(60);

    /// <summary>Thêm thư mục gốc profile do module khác quản lý (vd Đơn hàng). Path được chuẩn hoá;
    /// gọi trước <see cref="StartupSweep"/> để lần quét đầu phủ luôn root này. An toàn gọi nhiều lần
    /// (lần gọi sau ghi đè phạm vi quét của lần trước).
    /// <para><paramref name="chiQuetLucKhoiDong"/> = true → root này CHỈ bị quét ở <see cref="StartupSweep"/>,
    /// nhịp dọn định kỳ TUYỆT ĐỐI không đụng. Dành cho module KHÔNG đăng ký hồ sơ đang chạy qua
    /// <c>RegisterActiveProfile</c> (đã gỡ) (module Đơn hàng): với nó mọi trình duyệt ĐANG LÀM VIỆC đều trông
    /// y như mồ côi, để nhịp định kỳ quét là tự giết trình duyệt của chính mình.</para></summary>
    public static void AddManagedRoot(string path, bool chiQuetLucKhoiDong = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var nd = NormalizePath(path);
        if (nd.Length == 0) return;
        ExtraManagedRoots[nd] = chiQuetLucKhoiDong ? ChiQuetLucKhoiDong : QuetDinhKy;
    }

    /// <summary>Kênh thông báo cho việc dọn nền. Best-effort, có thể null.</summary>
    public static Action<string>? Notice { get; set; }

    /// <summary>Quét 1 lần lúc khởi động: giết MỌI Brave thuộc profile của app (lúc này chưa session nào
    /// sống → tất cả là rác sót sau lần chạy trước bị treo/crash). Trả số tiến trình đã giết.</summary>
    public static int StartupSweep() => SweepOrphans(Notice, killAll: true);

    /// <summary>Giết browser của app mà lượt quét này coi là mồ côi — luật ở <see cref="LaMoCoiCanGiet"/>.
    /// <paramref name="killAll"/>=true → lượt quét KHỞI ĐỘNG (giết hết mọi root).</summary>
    private static int SweepOrphans(Action<string>? log, bool killAll = false)
    {
        // AN TOÀN ĐA-INSTANCE: registry profile-sống là TRONG-tiến-trình → nếu có ShopeeSuite KHÁC đang
        // chạy, Brave của nó (cùng persistent-data) sẽ bị coi nhầm là mồ côi. Khi không phải instance duy
        // nhất → KHÔNG quét (để Job Object + governor lo). Trường hợp thường (1 app) vẫn được bảo vệ đủ.
        if (!IsSoleAppInstance())
            return 0;

        var rootDinhKy = RootQuetDinhKy();
        var rootKhoiDong = RootChiQuetLucKhoiDong();
        // Không còn registry "profile đang sống": lượt quét duy nhất là lúc khởi động (killAll) nên chưa session nào sống.
        var dangHoatDong = Array.Empty<string>();

        var killed = 0;
        var bayGio = DateTime.Now;
        foreach (var (pid, dir, started) in EnumerateOurBrave(log))
        {
            var tuoi = started is { } t ? bayGio - t : (TimeSpan?)null;
            if (!LaMoCoiCanGiet(dir, tuoi, killAll, rootDinhKy, rootKhoiDong, dangHoatDong)) continue;
            if (BraveProcessReaper.TryKillTree(pid)) killed++;
        }
        if (killed > 0)
            log?.Invoke($"🧹 Đã dọn {killed} tiến trình Brave mồ côi (sót sau treo/đóng bẩn).");
        return killed;
    }

    private static readonly string[] ManagedBrowsers = ["brave.exe", "chrome.exe", "msedge.exe"];

    private static List<(int pid, string dir, DateTime? started)> EnumerateOurBrave(Action<string>? log)
    {
        var list = new List<(int, string, DateTime?)>();
        foreach (var p in PlatformServices.ProcessFinder.Enumerate(ManagedBrowsers, log))
        {
            var dir = BraveProcessReaper.ExtractUserDataDir(p.CommandLine);
            if (dir is null) continue;
            var nd = NormalizePath(dir);
            if (!IsUnderManagedRoot(nd)) continue;   // KHÔNG phải browser của app → bỏ qua
            if (p.Pid <= 0) continue;
            DateTime? started = null;
            try { started = Process.GetProcessById(p.Pid).StartTime; } catch { }
            list.Add((p.Pid, nd, started));
        }
        return list;
    }

    /// <summary>Đây có phải ShopeeSuite DUY NHẤT đang chạy không (kể cả chính tiến trình này)? Dùng để
    /// không quét-giết nhầm Brave của instance ShopeeSuite khác (vốn dùng chung persistent-data), và để
    /// <see cref="Shopee.Core.Infrastructure.StartupJanitor"/> chỉ dọn đĩa khi không có instance khác.</summary>
    public static bool IsSoleAppInstance()
    {
        try
        {
            var procs = Process.GetProcessesByName("ShopeeSuite");
            try { return procs.Length <= 1; }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        catch { return true; }   // không đếm được → coi như duy nhất (giữ hành vi dọn ở máy thường)
    }

    private static bool IsUnderManagedRoot(string normalizedDir)
    {
        if (IsUnderRoot(normalizedDir, ManagedRoot)) return true;
        foreach (var root in ExtraManagedRoots.Keys)
        {
            if (IsUnderRoot(normalizedDir, root)) return true;
        }
        return false;
    }

    /// <summary>Các root bị quét ở CẢ nhịp định kỳ lẫn lúc khởi động (persistent-data của suite + root phụ
    /// đăng ký ở chế độ mặc định).</summary>
    private static List<string> RootQuetDinhKy()
    {
        var list = new List<string> { ManagedRoot };
        foreach (var kv in ExtraManagedRoots)
        {
            if (kv.Value == QuetDinhKy) list.Add(kv.Key);
        }
        return list;
    }

    /// <summary>Các root CHỈ bị quét lúc khởi động (xem <see cref="AddManagedRoot"/>).</summary>
    private static List<string> RootChiQuetLucKhoiDong()
    {
        var list = new List<string>();
        foreach (var kv in ExtraManagedRoots)
        {
            if (kv.Value == ChiQuetLucKhoiDong) list.Add(kv.Key);
        }
        return list;
    }

    /// <summary>
    /// LUẬT THUẦN: một trình duyệt có <c>--user-data-dir</c> = <paramref name="normalizedDir"/> có phải MỒ CÔI
    /// CẦN GIẾT trong lượt quét này không. Tách khỏi <see cref="SweepOrphans"/> (vốn phải đụng WMI + trạng thái
    /// tĩnh) để test thẳng được ma trận ca.
    /// <para>Thứ tự xét, từ chắc chắn nhất xuống:</para>
    /// <list type="number">
    /// <item>Không nằm dưới root nào của app → KHÔNG đụng (Brave cá nhân / app khác).</item>
    /// <item>Lượt quét KHỞI ĐỘNG → giết hết: lúc đó chưa session nào của app sống, tất cả là rác lần trước.</item>
    /// <item>Chỉ nằm dưới root "chỉ quét lúc khởi động" → nhịp định kỳ KHÔNG đụng. Đây là lưới chặn đúng cái
    ///       lỗ đã có: module Đơn hàng đăng ký root nhưng không đăng ký hồ sơ đang chạy, nên trình duyệt đang
    ///       làm việc của nó trông y hệt mồ côi.</item>
    /// <item>Hồ sơ ĐANG HOẠT ĐỘNG (đã <c>RegisterActiveProfile</c> (đã gỡ)) → chừa.</item>
    /// <item>Tiến trình non hơn <see cref="TuoiToiThieuCoiLaMoCoi"/> → chừa (chưa kịp đăng ký).</item>
    /// </list>
    /// </summary>
    internal static bool LaMoCoiCanGiet(
        string normalizedDir,
        TimeSpan? tuoi,
        bool quetLucKhoiDong,
        IEnumerable<string> rootQuetDinhKy,
        IEnumerable<string> rootChiQuetLucKhoiDong,
        IEnumerable<string> hoSoDangHoatDong)
    {
        if (string.IsNullOrWhiteSpace(normalizedDir)) return false;

        var duoiRootDinhKy = NamDuoiMotRoot(normalizedDir, rootQuetDinhKy);
        var duoiRootKhoiDong = NamDuoiMotRoot(normalizedDir, rootChiQuetLucKhoiDong);
        if (!duoiRootDinhKy && !duoiRootKhoiDong) return false;

        if (quetLucKhoiDong) return true;

        if (!duoiRootDinhKy) return false;

        foreach (var hoSo in hoSoDangHoatDong)
        {
            if (string.Equals(hoSo, normalizedDir, StringComparison.OrdinalIgnoreCase)) return false;
        }

        return tuoi is not { } t || t >= TuoiToiThieuCoiLaMoCoi;
    }

    private static bool NamDuoiMotRoot(string normalizedDir, IEnumerable<string> roots)
    {
        foreach (var root in roots)
        {
            if (!string.IsNullOrEmpty(root) && IsUnderRoot(normalizedDir, root)) return true;
        }
        return false;
    }

    private static bool IsUnderRoot(string normalizedDir, string root) =>
        normalizedDir.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        normalizedDir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // ─────────────────────────── TIỆN ÍCH ───────────────────────────

    // NormalizePath ở đây CỐ Ý khác BraveProcessReaper: dùng Path.GetFullPath để so khớp ManagedRoot theo
    // đường dẫn tuyệt đối (registry profile-sống + IsUnderManagedRoot). Reaper chỉ so đúng chuỗi --user-data-dir
    // nên KHÔNG chia sẻ hàm này (khác hành vi).
    private static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\', '/'); }
        catch { return path.Trim().Trim('"').TrimEnd('\\', '/'); }
    }
}
