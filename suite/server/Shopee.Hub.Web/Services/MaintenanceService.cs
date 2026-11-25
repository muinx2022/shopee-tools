using Shopee.Hub;

namespace Shopee.Hub.Web.Services;

/// <summary>
/// Bảo trì nền: (1) mỗi 60s gọi ListAssignments() để KÍCH SweepStaleLocked chạy KỂ CẢ khi không có client
/// nào poll (trên máy Hub WPF cũ, sweep chỉ chạy khi có traffic /fleet hoặc /assignments) → việc 'running'
/// mồ côi vẫn được đánh 'failed' đúng hạn, nhả khoá tài khoản. (2) Mỗi ngày ~03:00 UTC: snapshot hub.db +
/// copy thư mục files\ (trừ videos\) vào backups\yyyyMMdd\ (giữ 7 bản) + wal_checkpoint(TRUNCATE) cho WAL khỏi phình.
/// (3) Mỗi nhịp: xoá ảnh hết hạn của kho ảnh công khai (<see cref="PublicMediaStore"/>).
/// </summary>
public sealed class MaintenanceService : BackgroundService
{
    private readonly HubDatabase _db;
    private readonly HubOptions _opts;
    private readonly ILogger<MaintenanceService> _log;
    private readonly PublicMediaStore _media;
    private int _lastBackupDay = -1;

    public MaintenanceService(HubDatabase db, HubOptions opts, ILogger<MaintenanceService> log, PublicMediaStore media)
    {
        _db = db; _opts = opts; _log = log; _media = media;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            try { _db.ListAssignments(); }             // kích sweep stale
            catch (Exception ex) { _log.LogWarning(ex, "sweep failed"); }

            var now = DateTimeOffset.UtcNow;

            // LƯỚI CUỐI của bắt tay "nhường khung" KM (xem HubDatabase.KmKhung.cs): máy chủ trì tắt/mất điện
            // giữa lượt KM thì không ai gọi TraKhung, và máy bị dừng sẽ nằm im tới khi người dùng tự bấm Chạy.
            // Đặt ở đây thay vì đẻ một hosted service thứ 12: nhịp 60s này đã có sẵn và đúng nghĩa "dọn dẹp".
            try
            {
                var traLai = _db.QuetTraKhungQuaHan(now);
                if (traLai > 0) { _log.LogInformation("KM: tự trả khung quá hạn cho {So} máy", traLai); }
            }
            catch (Exception ex) { _log.LogWarning(ex, "km tra khung sweep failed"); }

            try { CleanupImportTemp(now); }
            catch (Exception ex) { _log.LogWarning(ex, "import temp cleanup failed"); }
            try
            {
                var xoa = await _media.SweepExpiredAsync(ct).ConfigureAwait(false);
                if (xoa > 0) { _log.LogInformation("media: đã xoá {So} ảnh công khai hết hạn", xoa); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { _log.LogWarning(ex, "media sweep failed"); }
            if (now.Hour == 3 && now.DayOfYear != _lastBackupDay)
            {
                _lastBackupDay = now.DayOfYear;
                try { Backup(now); }
                catch (Exception ex) { _log.LogWarning(ex, "backup failed"); }
            }
        }
    }

    private void CleanupImportTemp(DateTimeOffset now)
    {
        var dir = Path.Combine(_opts.DataDir, "import-temp");
        if (!Directory.Exists(dir)) return;
        // 24h chứ không phải 1h: file tạm sống theo PHIÊN mở wizard của admin (chọn file → soi trước → map cột →
        // Nhập). Cắt sau 1h là xoá mất file của phiên đang mở, rồi bước Nhập nổ FileNotFoundException.
        var cutoff = now.UtcDateTime - TimeSpan.FromHours(24);
        foreach (var path in Directory.EnumerateFiles(dir, "*.xlsx", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff) File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void Backup(DateTimeOffset now)
    {
        var backupsRoot = Path.Combine(_opts.DataDir, "backups");
        var dir = Path.Combine(backupsRoot, now.ToString("yyyyMMdd"));
        Directory.CreateDirectory(dir);

        _db.VacuumInto(Path.Combine(dir, "hub.db"));    // snapshot nhất quán + checkpoint WAL
        CopyDir(_db.FilesDir, Path.Combine(dir, "files"), boQuaThuMucCap1: "videos");

        // Giữ 7 bản ngày mới nhất; chỉ đụng thư mục tên yyyyMMdd (pg, pre-*... của người/cron khác để nguyên).
        try
        {
            foreach (var d in ChonBanNgayCanXoa(Directory.GetDirectories(backupsRoot), GiuBanNgay))
                Directory.Delete(d, recursive: true);
        }
        catch { }
        _log.LogInformation("backup done → {Dir}", dir);
    }

    private const int GiuBanNgay = 7;

    /// <summary>
    /// Trong các thư mục con của backups\, chọn thư mục NGÀY (đúng 8 chữ số yyyyMMdd, ngày hợp lệ) cũ hơn
    /// <paramref name="giu"/> bản mới nhất để xoá. Thư mục tên khác (pg, pre-*, 20261399...) không bao giờ có mặt
    /// trong kết quả.
    /// </summary>
    internal static List<string> ChonBanNgayCanXoa(IEnumerable<string> thuMucCon, int giu)
    {
        return thuMucCon
            .Select(d => (Dir: d, Ten: Path.GetFileName(d)))
            .Where(x => LaTenBanNgay(x.Ten))
            .OrderByDescending(x => x.Ten, StringComparer.Ordinal)
            .Skip(giu)
            .Select(x => x.Dir)
            .ToList();
    }

    private static bool LaTenBanNgay(string ten)
        => ten.Length == 8 && ten.All(char.IsAsciiDigit)
           && DateTime.TryParseExact(ten, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
               System.Globalization.DateTimeStyles.None, out _);

    /// <summary>
    /// Chép cây thư mục. <paramref name="boQuaThuMucCap1"/> chỉ bỏ thư mục con CẤP 1 trùng tên (phân biệt hoa thường,
    /// như IsVideoName); cùng tên ở cấp sâu hơn vẫn chép. Backup đêm bỏ <c>files/videos</c>: đó là bộ đệm chuyển video
    /// giữa các máy, có hạn 30 ngày, đẩy lại được — chép mỗi đêm hàng chục GB làm đầy đĩa VPS.
    /// </summary>
    internal static void CopyDir(string src, string dst, string? boQuaThuMucCap1 = null)
    {
        if (!Directory.Exists(src)) return;
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.GetDirectories(src))
        {
            var ten = Path.GetFileName(d);
            if (boQuaThuMucCap1 is not null && string.Equals(ten, boQuaThuMucCap1, StringComparison.Ordinal))
                continue;
            CopyDir(d, Path.Combine(dst, ten));
        }
    }
}
