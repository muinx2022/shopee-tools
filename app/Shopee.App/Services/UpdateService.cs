using System;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace Shopee.Suite.Services;

/// <summary>
/// Tự cập nhật app qua Velopack + GitHub Releases (repo PUBLIC → không cần token).
///
/// Triết lý cho máy worker: kiểm tra + TẢI SẴN bản mới ở nền lúc khởi động, nhưng KHÔNG tự khởi động lại
/// (để không cắt ngang việc đang chạy). Người dùng bấm "Cập nhật &amp; khởi động lại" khi rảnh.
///
/// Chạy từ dev/bin (chưa cài qua Velopack) → <see cref="IsSupported"/> = false, mọi thứ no-op êm.
/// </summary>
/// <summary>Kết quả <see cref="UpdateService.ApplyAfterPrepareAsync"/>.</summary>
public enum UpdateApplyResult
{
    /// <summary>Không có bản chờ / không hỗ trợ (chạy dev) — không làm gì.</summary>
    NotApplicable,
    /// <summary>Đã gọi Velopack khởi động lại (bình thường app thoát tại đây).</summary>
    Applied,
    /// <summary>Lệnh tự động bị HOÃN vì module còn việc dở.</summary>
    Deferred,
    /// <summary>Người dùng chọn Huỷ ở hộp hỏi lưu.</summary>
    Cancelled,
}

public sealed class UpdateService
{
    public static UpdateService Shared { get; } = new();

    // Repo public — GithubSource đọc release không cần token. Đổi tại đây nếu chuyển repo phát hành.
    private const string RepoUrl = "https://github.com/muinx2022/shopee-suite";

    private readonly UpdateManager _mgr;
    private UpdateInfo? _pending;

    /// <summary>Bắn khi trạng thái đổi (đang kiểm tra / có bản mới / đã tải…) — UI subscribe để vẽ lại.</summary>
    public event Action? Changed;

    /// <summary>false khi app KHÔNG được cài qua Velopack (chạy dev/bin) → ẩn nút cập nhật.</summary>
    public bool IsSupported => _mgr.IsInstalled;
    public bool UpdateReady { get; private set; }
    public bool Busy { get; private set; }
    public string? AvailableVersion { get; private set; }
    public string Status { get; private set; } = "";

    private UpdateService()
    {
        // Cửa hậu STAGING/TEST: đặt env SHOPEE_UPDATE_FEED = thư mục hoặc URL chứa bản phát hành →
        // lấy bản mới từ đó thay vì GitHub. Để thử trọn vòng cập nhật trên máy dev mà KHÔNG phát hành công khai.
        // Không đặt (prod) → mặc định GitHub Releases (repo public, khỏi token).
        var feed = Environment.GetEnvironmentVariable("SHOPEE_UPDATE_FEED");
        _mgr = string.IsNullOrWhiteSpace(feed)
            ? new UpdateManager(new GithubSource(RepoUrl, accessToken: null, prerelease: false))
            : new UpdateManager(feed);
    }

    private void Set(string status) { Status = status; Changed?.Invoke(); }

    /// <summary>
    /// Kiểm tra bản mới rồi TẢI nền nếu có. An toàn gọi lúc khởi động — nuốt lỗi mạng, không ném.
    /// Trả về null = check TRỌN VẸN (kể cả "đang dùng bản mới nhất"); chuỗi = lý do lỗi (để lệnh update từ Hub
    /// ack "failed: …" thay vì treo mãi ở "checking"). Caller cũ (App khởi động, nút "Kiểm tra") bỏ qua kết quả.
    /// </summary>
    public async Task<string?> CheckAsync()
    {
        if (!IsSupported) { Set(""); return null; }
        if (Busy) return null;
        Busy = true;
        try
        {
            Set("⏳ Đang kiểm tra bản mới…");
            var info = await _mgr.CheckForUpdatesAsync();
            if (info is null)
            {
                _pending = null; UpdateReady = false; AvailableVersion = null;
                Set("🟢 Đang dùng bản mới nhất.");
                return null;
            }

            AvailableVersion = info.TargetFullRelease?.Version?.ToString() ?? "?";
            Set($"⏳ Có bản mới v{AvailableVersion} — đang tải nền…");
            await _mgr.DownloadUpdatesAsync(info);

            _pending = info;
            UpdateReady = true;
            Set($"⬆ Đã tải xong bản mới v{AvailableVersion}. Bấm \"Cập nhật & khởi động lại\" khi rảnh.");
            return null;
        }
        catch (Exception ex)
        {
            Set("Kiểm tra cập nhật lỗi: " + ex.Message);
            return ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Chuỗi DỪNG ÊM trước khi khởi động lại (ShellViewModel gán): trả việc Hub-giao về hàng chờ + dừng
    /// các job chạy tay qua đường cancel chuẩn. null (chưa gán / VM tạo lẻ không có worker) → bỏ qua, restart thẳng.
    /// static vì cả nút TAY (SettingsViewModel) lẫn lệnh HUB (RemoteUpdateService) đi CHUNG qua ApplyAfterPrepareAsync.</summary>
    public static Func<Task>? PrepareShutdownAsync { get; set; }

    /// <summary>Dừng ÊM việc đang chạy (Hub-giao → hàng chờ; chạy tay → cancel chuẩn) RỒI áp dụng bản đã tải +
    /// khởi động lại. Nút "Cập nhật & khởi động lại" TAY và lệnh update từ Hub đi CHUNG đường này. Không có bản
    /// pending / không hỗ trợ → no-op (trả về, app còn sống — caller lệnh-Hub coi là apply hỏng). Trần tổng ~45s:
    /// quá thì vẫn restart (job kẹt để hub sweep + resume-mine lo, không treo restart vĩnh viễn).</summary>
    /// <param name="userInitiated">true = người dùng bấm nút (hỏi lưu/huỷ qua <see cref="UpdateGate.UserMayProceed"/>); false = lệnh Hub/tự động (còn việc dở thì HOÃN, không khởi động lại).</param>
    public async Task<UpdateApplyResult> ApplyAfterPrepareAsync(bool userInitiated = true)
    {
        if (_pending is null || !IsSupported) return UpdateApplyResult.NotApplicable;
        if (userInitiated)
        {
            if (!UpdateGate.UserMayProceed())
            {
                Set("Đã huỷ cập nhật — bấm lại khi sẵn sàng.");
                return UpdateApplyResult.Cancelled;
            }
        }
        else if (UpdateGate.RemoteBlockReason() is { } why)
        {
            Set($"⏸ Hoãn cập nhật tự động: {why} — sẽ thử lại sau.");
            UpdateGate.ReportDeferred(why);
            return UpdateApplyResult.Deferred;
        }
        if (PrepareShutdownAsync is { } prepare)
        {
            Set("⏳ Đang dừng việc đang chạy để cập nhật… (app sẽ tự khởi động lại)");
            try { await Task.WhenAny(prepare(), Task.Delay(TimeSpan.FromSeconds(45))); } catch { }
        }
        ApplyAndRestart();
        return UpdateApplyResult.Applied;
    }

    /// <summary>
    /// Áp dụng bản đã tải + khởi động lại app NGAY. CHỈ gọi khi người dùng chủ động bấm (sẽ đóng app).
    /// </summary>
    public void ApplyAndRestart()
    {
        if (_pending is null || !IsSupported) return;
        _mgr.ApplyUpdatesAndRestart(_pending);
    }
}
