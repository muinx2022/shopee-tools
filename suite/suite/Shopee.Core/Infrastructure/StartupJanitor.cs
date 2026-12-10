using Shopee.Core.Browser;

namespace Shopee.Core.Infrastructure;

/// <summary>
/// Dọn dẹp ĐĨA lúc khởi động app — chạy TỰ ĐỘNG trên mọi máy client (không cần dọn tay). BEST-EFFORT (mọi lỗi
/// bị nuốt, không chặn khởi động):
///  1) XOÁ RÁC DI SẢN: %AppData%\ShopeeStatApp\profiles (app cũ, không còn dùng).
///  2) XOÁ file tạm ssck_*.db / mbr-*.ldb rò ở %TEMP% (di sản các module cũ).
/// Profile trình duyệt của module Đơn hàng do <c>BraveFleet.StartupSweep</c> + lưới riêng của module lo.
///
/// AN TOÀN ĐA-INSTANCE: chỉ chạy khi đây là ShopeeSuite DUY NHẤT trên máy. Chạy trên luồng nền nên KHÔNG
/// chặn UI khởi động.
/// </summary>
public static class StartupJanitor
{
    /// <summary>Kênh log tuỳ chọn (best-effort).</summary>
    public static Action<string>? Notice { get; set; }

    // Rác di sản ShopeeStatApp\profiles: app hiện KHÔNG ghi vào đó → quá 7 ngày coi như bỏ hẳn.
    private static readonly TimeSpan LegacyStaleAge = TimeSpan.FromDays(7);
    // File tạm ssck_*.db / mbr-*.ldb ở %TEMP%: quá 1 ngày là rò từ phiên trước.
    private static readonly TimeSpan TempJunkAge = TimeSpan.FromDays(1);

    private static int _started;
    private static int _runBusy;
    private static Timer? _periodicTimer;

    /// <summary>Chạy NGAY 1 lần trên luồng nền, RỒI LẶP LẠI mỗi <paramref name="periodicHours"/> giờ. Idempotent
    /// (gọi nhiều lần chỉ có tác dụng lần đầu), không ném.</summary>
    public static void RunInBackground(double periodicHours = 8)
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
            return;
        ThreadPool.QueueUserWorkItem(_ => RunGuarded());
        var period = TimeSpan.FromHours(Math.Clamp(periodicHours, 1, 48));
        _periodicTimer = new Timer(_ => RunGuarded(), null, period, period);
    }

    // Bọc Run() với chốt chống CHỒNG NHỊP: một lần dọn có thể lâu hơn chu kỳ timer → bỏ
    // nhịp nếu nhịp trước chưa xong. Nuốt lỗi, không chặn.
    private static void RunGuarded()
    {
        if (Interlocked.CompareExchange(ref _runBusy, 1, 0) != 0) return;
        try { Run(); }
        catch (Exception ex) { Notice?.Invoke("Dọn dẹp lỗi: " + ex.Message); }
        finally { Interlocked.Exchange(ref _runBusy, 0); }
    }

    /// <summary>Thực thi dọn dẹp (đồng bộ). Public để test/gọi tay được.</summary>
    public static void Run()
    {
        // Đa-instance: nhường việc dọn cho instance duy nhất để không xoá thứ mà instance khác đang dùng.
        if (!BraveFleet.IsSoleAppInstance())
        {
            Notice?.Invoke("Bỏ qua dọn dẹp khởi động: có ShopeeSuite khác đang chạy.");
            return;
        }

        long freed = 0;

        // 1) Rác di sản app cũ ShopeeStatApp\profiles (KHÔNG đụng tasks.db/settings.json).
        freed += SweepLegacyStatProfiles();
        // 2) File tạm rò ở %TEMP%.
        freed += SweepTempJunk();

        if (freed > 0)
            Notice?.Invoke($"🧹 Dọn dẹp khởi động: giải phóng ~{freed / (1024 * 1024)} MB trên đĩa.");
    }

    // ── Rác di sản %AppData%\ShopeeStatApp\profiles (app cũ standalone; suite hiện KHÔNG ghi vào đây) ──
    private static long SweepLegacyStatProfiles()
    {
        var root = Path.Combine(SuitePaths.ShopeeStatDataDir, "profiles");
        if (!Directory.Exists(root)) return 0;
        long freed = 0;
        foreach (var dir in SafeEnumerateDirectories(root))
        {
            if (Age(dir) > LegacyStaleAge)
                freed += BraveCachePolicy.DeleteDirBestEffort(dir);
        }
        return freed;
    }

    // ── File tạm rò: ssck_*.db (copy cookie DB) + mbr-*.ldb ở %TEMP% ──
    private static long SweepTempJunk()
    {
        long freed = 0;
        string tmp;
        try { tmp = Path.GetTempPath(); } catch { return 0; }
        foreach (var pattern in new[] { "ssck_*.db", "mbr-*.ldb" })
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(tmp, pattern); } catch { continue; }
            foreach (var f in files)
            {
                try
                {
                    if (DateTime.Now - File.GetLastWriteTime(f) < TempJunkAge) continue;
                    var len = new FileInfo(f).Length;
                    File.Delete(f);
                    freed += len;
                }
                catch { }
            }
        }
        return freed;
    }

    // ── Tiện ích ──

    /// <summary>"Tuổi" của 1 profile = thời gian kể từ lần ghi GẦN NHẤT trong {thư mục, Local State, Default}.
    /// Dùng LastWriteTime của các mốc thay vì quét đệ quy (rẻ hơn, đủ tin cậy để phán "đang dùng hay bỏ").</summary>
    private static TimeSpan Age(string dir)
    {
        var newest = SafeLastWrite(dir);
        foreach (var probe in new[] { Path.Combine(dir, "Local State"), Path.Combine(dir, "Default") })
        {
            var t = SafeLastWrite(probe);
            if (t > newest) newest = t;
        }
        return DateTime.Now - newest;
    }

    private static DateTime SafeLastWrite(string path)
    {
        try
        {
            if (File.Exists(path)) return File.GetLastWriteTime(path);
            if (Directory.Exists(path)) return Directory.GetLastWriteTime(path);
        }
        catch { }
        return DateTime.MinValue;
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root)
    {
        try { return Directory.EnumerateDirectories(root).ToList(); }
        catch { return Array.Empty<string>(); }
    }
}
