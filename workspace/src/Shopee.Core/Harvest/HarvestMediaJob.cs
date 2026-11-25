namespace Shopee.Core.Harvest;

/// <summary>Trạng thái một ô ảnh trong việc: "pending" (chưa có / lỗi tạm, sẽ thử lại), "saved" (file đã nằm trên ổ), "skipped" (bỏ vĩnh
/// viễn kèm lý do — vào <c>skipped</c> của manifest).</summary>
public sealed class MediaSlotState
{
    public const string Pending = "pending";
    public const string Saved = "saved";
    public const string Skipped = "skipped";

    public string Kind { get; set; } = "";
    public int Index { get; set; }
    public string Id { get; set; } = "";
    public string Status { get; set; } = Pending;
    public string? File { get; set; }
    public string? Md5 { get; set; }
    public long Bytes { get; set; }
    public string? ContentType { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? Reason { get; set; }
    /// <summary>Số lần tải hỏng TẠM (CDN / mạng / extension). Đủ <see cref="HarvestImageSaver.MaxSlotAttempts"/> thì bỏ ô này.</summary>
    public int Attempts { get; set; }
}

/// <summary>
/// Việc media của MỘT SP (một việc / itemId) trong hàng đợi bền <c>media-queue.json</c>. Ảnh và video chạy ĐỘC LẬP (ảnh qua extension
/// trong khoảng nghỉ, video qua worker nền) nên mỗi phần có cờ xong riêng; việc rời hàng khi cả hai xong. Các cờ <c>Claimed</c> /
/// <c>NotBefore</c> chỉ sống trong RAM.
/// </summary>
public sealed class MediaJob
{
    public HarvestMediaPlan Plan { get; set; } = new(0, [], [], null, null);
    public DateTimeOffset AddedAt { get; set; }

    public List<MediaSlotState> Slots { get; set; } = [];
    /// <summary>Đã dọn thư mục ảnh cũ (manifest / ảnh dở của lần trước) và bắt đầu tải — chỉ làm MỘT lần mỗi việc.</summary>
    public bool ImagesStarted { get; set; }
    /// <summary>Thư mục ảnh của SP (<c>&lt;imagesDir&gt;\&lt;itemId&gt;</c>) lúc bắt đầu tải — các ô "saved" nằm TRONG thư mục này. Người dùng
    /// đổi <c>imagesDir</c> giữa chừng thì ô cũ không có ở thư mục mới: <see cref="HarvestImageSaver.RunAsync"/> làm lại từ đầu. Thiếu (hàng
    /// đợi ghi trước khi có trường này, mà <see cref="ImagesStarted"/> = true) → không biết ô nằm đâu nên cũng làm lại — chỉ tốn tải lại.</summary>
    public string? ImagesDir { get; set; }
    public bool ImagesDone { get; set; }
    /// <summary>Số lần thư mục ảnh bị khoá (không dọn được manifest / ảnh cũ) liên tiếp — dùng nghỉ lùi và chỉ báo lúc đầu / lúc chạm ngưỡng.
    /// Về 0 khi thư mục dọn được. Việc KHÔNG bị bỏ vì khoá (manifest cũ đã mất, hết khoá thì làm tiếp).</summary>
    public int ImageBusyCount { get; set; }

    public bool VideoDone { get; set; }
    /// <summary>Đã quyết BỎ video mới của SP (link hết / quá lớn / hết lượt thử) nhưng chưa gỡ được cặp video CŨ còn trên ổ (json bị khoá):
    /// lần sau chỉ gỡ tiếp, KHÔNG tải lại.</summary>
    public bool VideoGaveUp { get; set; }
    /// <summary>Mã lý do bỏ video (<see cref="VideoNoneReason"/>) của lần bỏ đang chờ gỡ cặp cũ / ghi <c>.none.json</c>; thiếu (hàng đợi ghi trước GĐ8.4) → ghi
    /// không kèm mã (lần cào sau xếp việc lại).</summary>
    public string? VideoGiveUpCode { get; set; }
    /// <summary>Lần thử TÍNH vào giới hạn bỏ video (chỉ khi CDN đang trả lời bình thường cho video khác).</summary>
    public int VideoAttempts { get; set; }
    /// <summary>Mọi lần hỏng tạm (dùng tính nghỉ lùi).</summary>
    public int VideoFailures { get; set; }
    public string? VideoLastError { get; set; }

    [JsonIgnore] public bool ImageClaimed { get; set; }
    [JsonIgnore] public bool VideoClaimed { get; set; }
    [JsonIgnore] public DateTimeOffset VideoNotBefore { get; set; }
    [JsonIgnore] public DateTimeOffset ImageNotBefore { get; set; }

    public static MediaJob From(HarvestMediaPlan plan, DateTimeOffset now, bool imagesDone, bool videoDone) => new()
    {
        Plan = plan,
        AddedAt = now,
        ImagesDone = imagesDone,
        VideoDone = videoDone,
        Slots = BuildSlots(plan),
    };

    /// <summary>Ô ảnh ban đầu của <paramref name="plan"/>: mã hợp lệ → pending, mã sai luật → bỏ ngay kèm lý do.</summary>
    public static List<MediaSlotState> BuildSlots(HarvestMediaPlan plan) =>
        [.. plan.Images.Select(s => s.InvalidReason is null
            ? new MediaSlotState { Kind = s.Kind, Index = s.Index, Id = s.Id }
            : new MediaSlotState { Kind = s.Kind, Index = s.Index, Id = s.Id, Status = MediaSlotState.Skipped, Reason = s.InvalidReason })];

    public bool Finished => ImagesDone && VideoDone;
}

/// <summary>Khung file <c>media-queue.json</c>.</summary>
public sealed class MediaQueueFile
{
    public int Version { get; set; } = 1;
    public List<MediaJob> Jobs { get; set; } = [];
}
