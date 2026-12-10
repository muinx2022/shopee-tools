using System.IO;
using Shopee.Core.Browser;
using Shopee.Core.Infrastructure;
using Shopee.Modules.MultiBrave;

namespace Shopee.Workspace.Modules.Scrape;

// Partial của ScrapeViewModel: đấu event của ScrapeRunner ra lưới/log + dọn profile tk dính captcha — pure move.
public sealed partial class ScrapeViewModel
{
    /// <summary>Đấu event chung của runner ra lưới/log theo (id log, nhãn) — job Harvest: sheet.</summary>
    private void WireRunner(ScrapeRunner runner, int seq, string logId, string jobLabel)
    {
        var jobName = jobLabel;
        var account = (Id: logId, DisplayName: jobLabel);
        string K(string key) => $"{seq}:{key}";   // namespace key theo job để nhiều job chạy đồng thời không đụng lưới
        // Đang Ở UI thread (trong OnUi) + cần tra Instances → ghi THẲNG cả 2 buffer, khỏi lồng OnUi thừa (LogAcc).
        runner.InstanceLog += (key, line) => OnUi(() =>
        {
            var inst = Instances.FirstOrDefault(x => x.Key == K(key));
            var text = $"[{jobName}][{inst?.Label ?? key}] {line}";
            LogAcc(account.Id, jobName, text);
        });
        runner.InstanceStatus += (key, st) => OnUi(() =>
        {
            var inst = Instances.FirstOrDefault(x => x.Key == K(key));
            if (inst is not null) inst.Status = st;
        });
        runner.SlotAssigned += (key, account, range) => OnUi(() =>
        {
            var inst = Instances.FirstOrDefault(x => x.Key == K(key));
            if (inst is not null) { inst.AccountName = account; inst.RangeText = range; }
        });
        runner.AccountCaptchaDropped += (id, label) =>
        {
            // Captcha khi scrape: tk đã bị LOẠI khỏi khung (đổi tk khác). KHÔNG đánh dấu tk lỗi (không
            // AccountErrorReporter/Disabled/lưới lỗi/MarkCaptcha/báo Hub) — tk vẫn ở pool, dùng lại với profile
            // mới. XÓA cả profile Brave scrape lẫn nguồn cookie → lần chạy sau ép login mới hoàn toàn.
            OnUi(() =>
            {
                var text = $"🚫 [{jobName}] Tk Shopee \"{label}\" dính captcha → loại khỏi khung, xóa profile (login mới lần sau), đổi tk khác chạy tiếp.";
                LogAcc(account.Id, jobName, text);
            });
            // Xóa profile trên luồng nền (best-effort, không chặn UI, tự nuốt lỗi) — Brave của chunk đã StopAsync.
            _ = Task.Run(() => DeleteAccountProfilesBestEffort(id, label, account.Id, jobName));
        };
        runner.JobFatal += reason =>
        {
            // LỖI HẠ TẦNG TOÀN CỤC (key proxy chết) → runner đã DỪNG job (không vá, KHÔNG bỏ dòng nào). Ghi lý do
            // gọn để AssignmentWorker báo 'failed' lên Hub; việc chạy TAY thì chỉ có dòng log này.
            _jobFatal[account.Id] = ScrapeFailurePolicy.FleetWideReason(reason);
            OnUi(() =>
            {
                // Harvest: lỗi chỗ lưu (outbox) cũng dừng job như key proxy chết — lời khuyên khác hẳn.
                var text = Shopee.Core.Harvest.HarvestSinkFailure.Is(reason) || Shopee.Core.Harvest.HarvestPanelClickFailure.Is(reason)
                    ? $"⛔ [{jobName}] DỪNG job: {reason}"
                    : $"⛔ [{jobName}] DỪNG job: {reason} — mọi tk Shopee dùng CHUNG key proxy này nên đổi tk vô ích. Gia hạn key rồi Tiếp tục.";
                LogAcc(account.Id, jobName, text);
            });
        };
    }  // WireRunner






    /// <summary>Xóa CẢ 2 profile của tk Shopee vừa dính captcha → lần chạy sau ép login MỚI hoàn toàn:
    ///  • <c>persistent-data/profiles/{Id}</c> — profile Brave scrape (đã import phiên login sang);
    ///  • <c>shared/profiles/{Id}</c> — nguồn cookie đã lưu (bỏ để buộc nhập lại tk, không nạp phiên cũ).
    /// Best-effort qua <see cref="BraveCachePolicy.DeleteDirBestEffort"/> (gỡ read-only + retry, KHÔNG ném) →
    /// còn khóa thì StartupJanitor dọn nốt lần mở sau, không chặn vòng scrape. Chạy trên luồng nền; log về UI
    /// qua <see cref="LogAcc"/> (tự marshal). accountId = tk Shopee cần xóa; bsId/bsName = job app cũ để ghi log.</summary>
    private void DeleteAccountProfilesBestEffort(string accountId, string label, string bsId, string bsName)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return;
        try
        {
            // Thư mục profile theo chế độ process (Scrape: profiles; Harvest: harvest-profiles — không xoá profile của app Scrape).
            var braveProfile = Path.Combine(SuitePaths.WorkspaceModuleDir("persistent-data"), MultiBraveRuntime.ProfileSubRoot(MultiBraveRuntime.Mode), accountId);
            var cookieProfile = Path.Combine(SuitePaths.WorkspaceModuleDir("shared"), "profiles", accountId);
            var freed = BraveCachePolicy.DeleteDirBestEffort(braveProfile)
                      + BraveCachePolicy.DeleteDirBestEffort(cookieProfile);
            var leftover = Directory.Exists(braveProfile) || Directory.Exists(cookieProfile);
            LogAcc(bsId, bsName, leftover
                ? $"⚠ [{bsName}] Xóa profile tk \"{label}\" chưa sạch (còn khóa?) — giải phóng ~{freed / 1024 / 1024} MB; StartupJanitor dọn nốt lần mở sau."
                : $"🗑 [{bsName}] Đã xóa profile tk \"{label}\" (Brave scrape + nguồn cookie), ~{freed / 1024 / 1024} MB — lần chạy sau login mới.");
        }
        catch (Exception ex)
        {
            LogAcc(bsId, bsName, $"⚠ [{bsName}] Lỗi xóa profile tk \"{label}\": {ex.Message}");
        }
    }
}
