using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.Modules.Harvest;

// Partial của HarvestViewModel: đẩy ẢNH + VIDEO đã lưu trên ổ lên Hub (nút "Đẩy media lên Hub", ô "Tự đẩy khi cào xong", dòng tiến độ / kết quả /
// dung lượng Hub). Việc đẩy do HarvestRuntime.MediaPusher làm — chạy nền, không chặn giao diện, bấm được cả khi đang cào, KHÔNG bị huỷ khi bấm Chạy / Dừng cào.
public sealed partial class HarvestViewModel
{
    /// <summary>"Tự đẩy khi cào xong": lượt cào kết thúc tự nhiên thì tự đẩy ảnh + video lên Hub. Mặc định BẬT; nhớ qua lần mở sau.</summary>
    [ObservableProperty] private bool _autoPushMedia;
    partial void OnAutoPushMediaChanged(bool value) => SaveSetting(s => s.AutoPushMedia = value);

    /// <summary>Chỉ đẩy SP của các sheet đã tick (trong dải Từ dòng – Đến dòng). Không nhớ (mỗi lần mở app tắt).</summary>
    [ObservableProperty] private bool _pushOnlyChecked;

    /// <summary>"Kiểm lại cả SP đã đẩy (Hub vừa bị dọn)": bỏ qua sổ đẩy, hỏi Hub thật rồi đẩy phần Hub thiếu. Không nhớ.</summary>
    [ObservableProperty] private bool _pushRecheckAll;

    /// <summary>Bộ đẩy ĐANG chạy một lượt (tay hoặc tự động) — chỉ lúc này nút "Đẩy media lên Hub" mới khoá. Vòng tự đẩy đang CHỜ (không có lượt chạy) thì nút vẫn bấm được: lượt tay chạy ngay,
    /// vòng chờ giữ nguyên nợ.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PushMediaCommand))]
    private bool _isPushing;

    /// <summary>Có gì để dừng: lượt đang chạy HOẶC vòng tự đẩy đang chờ (giữa hai lượt / chờ mạng) — nút "Dừng đẩy" sáng.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopPushCommand))]
    private bool _isPushActive;

    /// <summary>Dòng tiến độ / kết quả lượt đẩy: "Đang đẩy (ảnh): 12/340 SP · ảnh mới …".</summary>
    [ObservableProperty] private string _pushLine = "";

    /// <summary>Cảnh báo / lỗi của lượt đẩy gần nhất (dừng vì kho đầy, sai token, mất kết nối, lỗi gần nhất…); rỗng = không.</summary>
    [ObservableProperty] private string _pushNote = "";

    /// <summary>"Hub trống X GB · kho ảnh Y / Z GB"; rỗng = chưa biết (chưa nối Hub / không đọc được).</summary>
    [ObservableProperty] private string _hubSpaceLine = "";

    private bool CanPushMedia() => !IsPushing;

    private bool CanStopPush() => IsPushActive;

    // PushNote = ghi chú do NGƯỜI DÙNG vừa bấm / lỗi quét (_actionNote, giữ cho tới lần bấm kế hoặc khi một lượt đẩy bắt đầu chạy) nếu có, không thì ghi chú của lượt đẩy (_runNote, làm mới nền).
    // Lượt làm mới nền KHÔNG được ghi đè ghi chú người dùng vừa gây ra.
    private string _actionNote = "";
    private string _runNote = "";

    private void SetActionNote(string note)
    {
        _actionNote = note;
        PushNote = _actionNote.Length > 0 ? _actionNote : _runNote;
    }

    /// <param name="autoActive">Vòng tự đẩy đang chạy HOẶC đang chờ (giữa hai lượt / chờ mạng): nút "Dừng đẩy" phải sáng cả lúc chờ (nhưng nút đẩy vẫn bấm được).</param>
    internal void ApplyPush(MediaPushProgress p, MediaPushResult? last, bool autoActive = false)
    {
        IsPushing = p.Running;
        IsPushActive = p.Running || autoActive;
        PushLine = p.Line();
        _runNote = p.Running ? (p.LastError ?? "") : PushNoteOf(last, p);
        if (p.Running) _actionNote = "";   // một lượt đẩy đang chạy: ghi chú cũ của lần bấm trước hết hiệu lực
        PushNote = _actionNote.Length > 0 ? _actionNote : _runNote;
    }

    /// <summary>Ghi chú dưới dòng tiến độ khi KHÔNG đang chạy: lý do dừng / sai token / mất kết nối + lỗi gần nhất.</summary>
    internal static string PushNoteOf(MediaPushResult? last, MediaPushProgress p)
    {
        var notes = new List<string>();
        if (last is not null)
        {
            if (last.Outcome is MediaPushOutcome.AuthRejected or MediaPushOutcome.ConnectionLost or MediaPushOutcome.NotConnected or MediaPushOutcome.Failed
                && !string.IsNullOrWhiteSpace(last.Message)) notes.Add(last.Message!);
            if (last.ImagesStopped is not null) notes.Add(last.ImagesStopped);
            if (last.VideosStopped is not null) notes.Add(last.VideosStopped);
        }
        if (!string.IsNullOrWhiteSpace(p.LastError)) notes.Add("Lỗi gần nhất: " + p.LastError);
        return string.Join(" ", notes);
    }

    /// <summary>Lọc + chế độ của lượt đẩy tay theo hai ô tick. null = chọn "chỉ sheet đã tick" mà không có SP nào trong dải của các sheet đó.</summary>
    internal MediaPushOptions? BuildPushOptions()
    {
        var mode = PushRecheckAll ? MediaPushMode.KiemLaiTatCa : MediaPushMode.ChuaDay;
        if (!PushOnlyChecked) return new MediaPushOptions(mode);
        var ids = HarvestPlanning.ItemIdsToAsk(Sheets.Where(s => s.IsChecked).SelectMany(s => s.Items)).ToHashSet();
        return ids.Count == 0 ? null : new MediaPushOptions(mode, ids);
    }

    /// <summary>Bấm "Đẩy media lên Hub": quét ổ (ngoài luồng UI) → hộp xác nhận (số SP chưa đẩy, dung lượng ước tính, chỗ trống của Hub, cảnh báo) → đẩy nền.
    /// Chưa nối Hub → báo rõ, không ném.</summary>
    [RelayCommand(CanExecute = nameof(CanPushMedia))]
    private async Task PushMediaAsync()
    {
        SetActionNote("");
        if (HarvestRuntime.Current is not { } rt) { SetActionNote("Chưa mở được kho lưu dữ liệu (harvest-outbox.db) — xem log khởi động."); return; }
        if (!IsHubConnected)
        {
            SetActionNote("Chưa nối Hub — vào Cài đặt → Kết nối Hub rồi bấm lại.");
            Status = PushNote;
            return;
        }
        var options = BuildPushOptions();
        if (options is null) { SetActionNote("Các sheet đã tick không có SP nào trong dải dòng (hoặc chưa đọc file) — bấm Đọc lại."); return; }

        try
        {
            PushLine = "Đang quét ổ…";
            var preview = await rt.MediaPusher.PreviewAsync(options);
            if (preview.Error is { } scanError && preview.Items == 0)
            {
                // Lỗi quét (thư mục ảnh / video không đọc được, sổ đẩy bị khoá…) mà KHÔNG còn gì đẩy được: báo rõ, không có gì để xác nhận.
                // Còn phần đẩy được (thư mục kia vẫn quét được) thì đi tiếp: hộp xác nhận nêu rõ phần lỗi (như vòng tự đẩy, vẫn đẩy phần còn lại).
                PushLine = "";
                SetActionNote(scanError);
                Status = scanError;
                return;
            }
            var space = await rt.GetHubSpaceAsync();
            ApplyHubSpace(space);
            if (preview.Items == 0)
            {
                PushLine = "";
                SetActionNote(options.Mode == MediaPushMode.ChuaDay
                    ? "Không có SP nào chưa đẩy lên Hub. (Hub vừa bị dọn, hoặc video đã quá 30 ngày trên Hub thì tick \"Kiểm lại cả SP đã đẩy\".)"
                    : "Không có SP nào có ảnh / video đủ trên ổ để đẩy.");
                return;
            }
            if (!await Dialogs.ConfirmAsync(BuildConfirmText(preview, space, options), "Đẩy media lên Hub")) { PushLine = ""; return; }

            var result = await Task.Run(() => rt.MediaPusher.RunAsync(options));
            Status = result.Summary();
            ApplyPush(rt.MediaPusher.Progress, result, rt.AutoPushActive);
        }
        catch (Exception ex)
        {
            SetActionNote("Không đẩy được: " + ex.GetType().Name + ".");
        }
        _ = RefreshHubSpaceAsync();
    }

    [RelayCommand(CanExecute = nameof(CanStopPush))]
    private void StopPush()
    {
        if (HarvestRuntime.Current is { } rt) rt.StopPush();   // lượt đang chạy + cả vòng tự đẩy đang chờ + lượt nợ
    }

    /// <summary>Đọc lại dung lượng Hub (không ném; chưa nối Hub → xoá dòng).</summary>
    internal async Task RefreshHubSpaceAsync()
    {
        if (HarvestRuntime.Current is not { } rt) return;
        var space = await rt.GetHubSpaceAsync().ConfigureAwait(false);
        UiThread.Post(() => ApplyHubSpace(space));
    }

    internal void ApplyHubSpace(SourceImageStatsResponse? s) => HubSpaceLine = HubSpaceText(s);

    internal static string HubSpaceText(SourceImageStatsResponse? s)
    {
        if (s is null) return "";
        var free = s.DiskFreeBytes < 0 ? "không đo được" : LocalMediaDisk.Format(s.DiskFreeBytes);
        return $"Hub trống {free} · kho ảnh {LocalMediaDisk.Format(s.SourceBytes)} / {LocalMediaDisk.Format(s.SourceMaxBytes)}";
    }

    /// <summary>Nội dung hộp xác nhận: số SP chưa đẩy, dung lượng ước tính (CHƯA trừ phần Hub đã có), chỗ trống của Hub, cảnh báo khi ước tính vượt chỗ trống, lựa chọn.</summary>
    internal static string BuildConfirmText(MediaPushPreview p, SourceImageStatsResponse? hub, MediaPushOptions options)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Đẩy ảnh + video của SP đã cào lên Hub?");
        sb.AppendLine();
        sb.AppendLine(options.Mode == MediaPushMode.KiemLaiTatCa ? $"• SP kiểm lại (kể cả đã đẩy): {p.Items} — ảnh {p.ImageItems}, video {p.VideoItems}" : $"• SP chưa đẩy: {p.Items} — ảnh {p.ImageItems}, video {p.VideoItems}");
        sb.AppendLine($"• Dung lượng ước tính: {LocalMediaDisk.Format(p.TotalBytes)} (chưa trừ phần Hub đã có — chỉ đẩy phần Hub còn thiếu)");
        if (p.Busy > 0) sb.AppendLine($"• {p.Busy} SP đang bận (Scrape Data đang ghi file của SP đó) — bỏ qua lượt này, lượt sau đẩy.");
        if (p.Error is { } scanError) sb.AppendLine($"⚠ Có phần KHÔNG quét được — phần đó bị bỏ qua lượt này, phần còn lại vẫn đẩy: {scanError}");
        if (hub is null) sb.AppendLine("• Hub: không đọc được dung lượng trống.");
        else
        {
            sb.AppendLine($"• Hub còn trống: {(hub.DiskFreeBytes < 0 ? "không đo được" : LocalMediaDisk.Format(hub.DiskFreeBytes))} · kho ảnh gốc {LocalMediaDisk.Format(hub.SourceBytes)} / {LocalMediaDisk.Format(hub.SourceMaxBytes)}");
            if (hub.DiskFreeBytes >= 0 && p.TotalBytes > hub.DiskFreeBytes)
                sb.AppendLine($"⚠ Ước tính ({LocalMediaDisk.Format(p.TotalBytes)}) vượt chỗ trống của Hub ({LocalMediaDisk.Format(hub.DiskFreeBytes)}) — có thể không đẩy hết.");
            var imageRoom = Math.Max(0, hub.SourceMaxBytes - hub.SourceBytes);
            if (hub.SourceMaxBytes > 0 && p.ImageBytes > imageRoom)
                sb.AppendLine($"⚠ Ảnh ước tính ({LocalMediaDisk.Format(p.ImageBytes)}) vượt chỗ còn lại của kho ảnh gốc ({LocalMediaDisk.Format(imageRoom)}) — Hub sẽ từ chối khi đầy.");
            if (p.VideoItems > 0 && hub.DiskFreeBytes < MediaHubPusher.MinHubFreeForVideoBytes)
                sb.AppendLine($"⚠ Hub trống dưới {LocalMediaDisk.Format(MediaHubPusher.MinHubFreeForVideoBytes)} (hoặc không đo được) — video sẽ KHÔNG được đẩy.");
        }
        sb.AppendLine();
        if (options.ItemIds is not null) sb.AppendLine("• Chỉ SP của các sheet đã tick (trong dải dòng).");
        if (options.Mode == MediaPushMode.KiemLaiTatCa) sb.AppendLine("• Kiểm lại cả SP đã đẩy: bỏ qua sổ đẩy, hỏi Hub thật rồi đẩy phần Hub thiếu (video trên Hub tự hết hạn sau 30 ngày — khi đó tick ô này để đẩy lại).");
        sb.Append("Việc đẩy chạy nền, bấm \"Dừng đẩy\" để dừng (phần đã xong được giữ).");
        return sb.ToString();
    }
}
