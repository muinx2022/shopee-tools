namespace Shopee.Core.Harvest;

/// <summary><see cref="ChuaDay"/>: chỉ SP mà chữ ký chưa có trong sổ đẩy (mặc định + tự động) — SP đã đẩy rồi bị máy xuất dọn khỏi Hub KHÔNG tự bị
/// đẩy lại. <see cref="KiemLaiTatCa"/>: bỏ qua sổ, hỏi Hub thật rồi đẩy phần Hub thiếu (dùng khi Hub vừa bị dọn).</summary>
public enum MediaPushMode { ChuaDay, KiemLaiTatCa }

/// <param name="ItemIds">Lọc theo tập itemId (null = mọi SP trên ổ).</param>
public sealed record MediaPushOptions(MediaPushMode Mode = MediaPushMode.ChuaDay, IReadOnlySet<long>? ItemIds = null);

public enum MediaPushOutcome
{
    /// <summary>Chạy hết (có thể kèm cảnh báo dừng riêng ảnh / video — xem <see cref="MediaPushResult.ImagesStopped"/> / <see cref="MediaPushResult.VideosStopped"/>).</summary>
    Completed,
    Cancelled,
    /// <summary>Hub từ chối token (401 / 403): dừng hẳn.</summary>
    AuthRejected,
    /// <summary>Lỗi mạng liên tiếp: dừng, bấm đẩy lại để đẩy tiếp.</summary>
    ConnectionLost,
    NotConnected,
    /// <summary>Đang có một lượt đẩy chạy — lượt này KHÔNG làm gì.</summary>
    AlreadyRunning,
    /// <summary>Lỗi không lường trước (bug) — đã chặn, không ném ra.</summary>
    Failed,
}

/// <summary>SP còn việc ảnh / video trong hàng đợi media của Harvest (đang tải hoặc sắp tải — file của SP đó có thể bị ghi đè): bộ đẩy bỏ qua phần tương ứng lượt này.
/// <see cref="HarvestMediaService.BusyItems"/> trả về.</summary>
public sealed record MediaBusyItems(IReadOnlySet<long> Images, IReadOnlySet<long> Videos)
{
    public static readonly MediaBusyItems None = new(new HashSet<long>(), new HashSet<long>());
}

/// <summary>Số đọc một lần của lượt đẩy (UI hiển thị). Ảnh đếm theo MÃ ảnh (một mã dùng ở nhiều SP chỉ đẩy / đếm một lần).
/// <see cref="VideosHubNewer"/> = video không đẩy vì Hub đã có bản MỚI HƠN của máy khác; <see cref="ItemsBusy"/> = SP bỏ qua lượt này vì Harvest đang ghi file của nó.</summary>
public sealed record MediaPushProgress(
    bool Running, string Phase, int ItemsTotal, int ItemsDone,
    long ImagesPushed, long ImagesOnHub, long ImagesRejected,
    int VideosPushed, int VideosOnHub, int VideosFailed,
    long BytesSent, string? LastError, int VideosHubNewer = 0, int ItemsBusy = 0)
{
    public static readonly MediaPushProgress Idle = new(false, "", 0, 0, 0, 0, 0, 0, 0, 0, 0, null);

    /// <summary>Một dòng cho màn Harvest. Không có gì để nói → rỗng.</summary>
    public string Line()
    {
        if (!Running && ItemsTotal == 0 && string.IsNullOrEmpty(Phase)) return "";
        var s = Running ? $"Đang đẩy ({Phase}): {ItemsDone}/{ItemsTotal} SP" : $"Lượt đẩy gần nhất: {ItemsDone}/{ItemsTotal} SP xong";
        s += $" · ảnh mới {ImagesPushed}, Hub đã có {ImagesOnHub}";
        if (ImagesRejected > 0) s += $", Hub từ chối {ImagesRejected}";
        s += $" · video mới {VideosPushed}, Hub đã có {VideosOnHub}";
        if (VideosHubNewer > 0) s += $", Hub có bản mới hơn {VideosHubNewer}";
        if (VideosFailed > 0) s += $", lỗi {VideosFailed}";
        if (BytesSent > 0) s += $" · đã gửi {LocalMediaDisk.Format(BytesSent)}";
        if (ItemsBusy > 0) s += $" · {ItemsBusy} SP đang bận, lượt sau đẩy";
        return s;
    }
}

public sealed record MediaPushResult(MediaPushOutcome Outcome, MediaPushProgress Progress, string? ImagesStopped, string? VideosStopped, string? Message)
{
    /// <summary>Tóm tắt một dòng (log + dòng trạng thái). Không URL, không token.</summary>
    public string Summary()
    {
        var p = Progress;
        var head = Outcome switch
        {
            MediaPushOutcome.Completed => p.ItemsTotal == 0 ? "Không có SP nào cần đẩy." : "Xong lượt đẩy media.",
            MediaPushOutcome.Cancelled => "Đã dừng đẩy media (phần đã xong được giữ trong sổ).",
            MediaPushOutcome.AuthRejected => Message ?? "Hub từ chối token — vào Cài đặt → Kết nối Hub.",
            MediaPushOutcome.ConnectionLost => Message ?? "Mất kết nối Hub — bấm Đẩy media lên Hub để đẩy tiếp.",
            MediaPushOutcome.NotConnected => Message ?? "Chưa nối Hub — vào Cài đặt → Kết nối Hub.",
            MediaPushOutcome.Failed => Message ?? "Lỗi không lường trước khi đẩy media.",
            _ => Message ?? "Đang có lượt đẩy chạy — chờ xong hoặc bấm Dừng đẩy.",
        };
        if (Outcome is MediaPushOutcome.NotConnected or MediaPushOutcome.AlreadyRunning) return head;
        var s = $"{head} {p.ItemsDone}/{p.ItemsTotal} SP · ảnh mới {p.ImagesPushed}, Hub đã có {p.ImagesOnHub}";
        if (p.ImagesRejected > 0) s += $", Hub từ chối {p.ImagesRejected}";
        s += $" · video mới {p.VideosPushed}, Hub đã có {p.VideosOnHub}";
        if (p.VideosHubNewer > 0) s += $", Hub có bản mới hơn {p.VideosHubNewer}";
        if (p.VideosFailed > 0) s += $", lỗi {p.VideosFailed}";
        if (p.BytesSent > 0) s += $" · gửi {LocalMediaDisk.Format(p.BytesSent)}";
        if (p.ItemsBusy > 0) s += $" · {p.ItemsBusy} SP đang bận, lượt sau đẩy";
        if (ImagesStopped is not null) s += $" · ⚠ {ImagesStopped}";
        if (VideosStopped is not null) s += $" · ⚠ {VideosStopped}";
        return s;
    }
}

/// <summary>Ước tính cho hộp xác nhận: số SP chưa đẩy + dung lượng (CHƯA trừ phần Hub đã có — chỉ biết sau khi hỏi Hub lúc đẩy). <see cref="Error"/> khác null = không quét được
/// (thư mục ảnh / video không đọc được, sổ đẩy bị khoá…): hộp xác nhận hiện lỗi này thay cho số liệu, không cho đẩy. Số liệu còn lại là của PHẦN quét được (thư mục lỗi chỉ mất phần của nó).
/// <see cref="Busy"/> = SP bỏ qua lượt này vì Harvest đang ghi file của nó.</summary>
public sealed record MediaPushPreview(int Items, int ImageItems, int VideoItems, long ImageBytes, long VideoBytes, string? Error = null, int Busy = 0)
{
    public long TotalBytes => ImageBytes + VideoBytes;
}
