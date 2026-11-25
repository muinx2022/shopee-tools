namespace Shopee.Core.Harvest;

/// <summary>Một ô ảnh cần có trong thư mục ảnh của SP. <see cref="Kind"/> = <see cref="KindProduct"/> | <see cref="KindVariation"/>;
/// <see cref="Index"/> từ 1. <see cref="Id"/> là mã ảnh Shopee (đi vào <c>cf.shopee.vn/file/&lt;id&gt;</c>); <see cref="InvalidReason"/>
/// khác null = mã sai luật, KHÔNG được tải (ghi vào <c>skipped</c>).</summary>
public sealed record ImageSlot(string Kind, int Index, string Id, string? InvalidReason = null)
{
    public const string KindProduct = "product";
    public const string KindVariation = "variation";

    /// <summary>Tên file theo hợp đồng: <c>p01</c>, <c>p12</c> / <c>v1-01</c> (chưa có đuôi).</summary>
    public string BaseName => Kind == KindProduct ? $"p{Index:00}" : $"v1-{Index:00}";
}

/// <summary>
/// Việc media của MỘT SP, rút từ JSON đã cào: ảnh gốc theo ô (12 ảnh SP đầu + ảnh từng lựa chọn của phân loại nhóm 1) và link video.
/// Quy tắc chọn ảnh giữ NGUYÊN của GĐ9 (đối chiếu <c>Fixtures/source-image-ids/cases.json</c> với <c>MassUploadExporter.ImageKeys</c>):
/// không lấy ảnh mô tả; SP không biến thể thì không có ảnh phân loại.
/// </summary>
public sealed record HarvestMediaPlan(
    long ItemId,
    IReadOnlyList<ImageSlot> Images,
    IReadOnlyList<string> VideoUrls,
    string? VideoId,
    double? DurationSec,
    bool VideoStateKnown = false)
{
    /// <summary>Số ảnh SP đầu lấy mỗi SP (9 dùng + 3 dự phòng) — khớp <c>MassUploadExportOptions.ProductImagesPerItem</c>.</summary>
    public const int ProductImagesPerItem = 12;

    /// <summary>JSON hiện tại còn nói SP có video (có link tải hoặc chỉ có mã video). false = JSON không thấy video — CHƯA có nghĩa SP không có
    /// video: chỉ khi <see cref="NoVideoConfirmed"/> mới được coi cặp video cũ trên ổ là dữ liệu thừa (xem <see cref="VideoPair.IsStale"/>).</summary>
    [JsonIgnore] public bool HasVideo => VideoUrls.Count > 0 || VideoId is not null;

    /// <summary>SP chắc chắn không có video: JSON không thấy video <b>và</b> dữ liệu đủ để tin điều đó. <see cref="VideoStateKnown"/> = khối
    /// <c>product_images</c> có ít nhất một ảnh SP VÀ khoá <c>video</c> là JSON <c>null</c> (Shopee ghi <c>"video": null</c> khi SP không có video).
    /// Lý do chọn tiêu chí này: JSON rút gọn / Shopee đổi khuôn / khối lỗi sẽ thiếu <c>product_images</c> hoặc thiếu khoá <c>video</c>, hoặc để <c>video</c> là
    /// object rỗng / không đọc được mã và link — khi đó "không thấy video" chỉ là "không biết": không được gỡ video tốt trên ổ, không được ghi <c>.none.json</c>.
    /// Chỉ có ảnh phân loại (không có ảnh SP) cũng không đủ. Hàng đợi ghi trước trường này đọc lại thành false (không chắc → không động tới).</summary>
    [JsonIgnore] public bool NoVideoConfirmed => !HasVideo && VideoStateKnown;

    /// <summary>Đọc JSON (đã hoặc chưa làm sạch). JSON hỏng / thiếu <c>data.item.item_id</c> → null; KHÔNG ném.</summary>
    public static HarvestMediaPlan? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        ShopeePdpSummary summary;
        try { summary = ShopeePdpParser.Parse(json); }
        catch { return null; }

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = HarvestPayloadCleaner.MaxDepth });
            var data = doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : doc.RootElement;

            var slots = new List<ImageSlot>();
            var productIndex = 0;
            if (Obj(data, "product_images") is { } pi && pi.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
                foreach (var x in imgs.EnumerateArray())
                {
                    if (x.ValueKind != JsonValueKind.String || x.GetString() is not { Length: > 0 } id) continue;
                    if (productIndex >= ProductImagesPerItem) break;
                    slots.Add(Slot(ImageSlot.KindProduct, ++productIndex, id));
                }

            if (Obj(data, "item") is { } item) slots.AddRange(VariationSlots(item));

            double? duration = null;   // giữ thời lượng THỰC (không làm tròn): 9,5 giây không được thành 10 để lọt giới hạn 10–60
            string? videoId = null;
            if (Obj(data, "product_images") is { } pi2 && Obj(pi2, "video") is { } video)
            {
                if (video.TryGetProperty("duration", out var du) && du.ValueKind == JsonValueKind.Number && du.TryGetDouble(out var sec) && sec > 0)
                    duration = sec;
                videoId = Str(video, "vid") ?? Str(video, "video_id");
            }

            // Đủ dữ liệu để nói "SP không có video"? (xem NoVideoConfirmed) — có ảnh SP trong product_images VÀ khoá video là JSON null (fixture thật luôn ghi
            // "video": null khi SP không có video). Khối video là object mà không đọc được mã / link nào (rỗng, đổi khuôn) thì là "không biết", không phải "không có".
            var videoIsNull = Obj(data, "product_images") is { } pi3 && pi3.TryGetProperty("video", out var vk) && vk.ValueKind == JsonValueKind.Null;
            return new HarvestMediaPlan(summary.ItemId, slots, summary.VideoUrls, videoId, duration, productIndex > 0 && videoIsNull);
        }
        catch
        {
            return null;
        }
    }

    private static ImageSlot Slot(string kind, int index, string id) =>
        LocalMediaIds.IsValidImageId(id)
            ? new ImageSlot(kind, index, id)
            : new ImageSlot(kind, index, id, "mã ảnh không hợp lệ");

    /// <summary>Ảnh các lựa chọn của nhóm phân loại 1 (<c>tier_variations[0]</c>), theo vị trí lựa chọn. SP không biến thể (không có
    /// nhóm, hoặc đúng 1 nhóm tên rỗng với ≤ 1 lựa chọn rỗng) → không có ảnh nào. Lựa chọn không có ảnh thì bỏ trống (không tính lỗi).</summary>
    private static IEnumerable<ImageSlot> VariationSlots(JsonElement item)
    {
        if (!item.TryGetProperty("tier_variations", out var tiers) || tiers.ValueKind != JsonValueKind.Array) yield break;
        var first = tiers.EnumerateArray().FirstOrDefault(t => t.ValueKind == JsonValueKind.Object);
        if (first.ValueKind != JsonValueKind.Object) yield break;

        var options = first.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array
            ? o.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? Clean(x.GetString()) : "").ToList()
            : [];
        var tierCount = tiers.EnumerateArray().Count(t => t.ValueKind == JsonValueKind.Object);
        var name = Clean(Str(first, "name"));
        if (tierCount == 1 && string.IsNullOrWhiteSpace(name) && options.Count <= 1 && options.All(string.IsNullOrWhiteSpace)) yield break;

        if (!first.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array) yield break;
        var list = images.EnumerateArray().ToList();
        for (var j = 0; j < options.Count && j < list.Count; j++)
        {
            if (list[j].ValueKind != JsonValueKind.String || list[j].GetString() is not { } id || string.IsNullOrWhiteSpace(id)) continue;
            yield return Slot(ImageSlot.KindVariation, j + 1, id);
        }
    }

    /// <summary>Bỏ ký tự điều khiển (trừ tab / xuống dòng) và surrogate lẻ như <c>MassUploadText.Clean</c> — chỉ để quyết "tên / lựa chọn có
    /// rỗng không".</summary>
    private static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c)) { if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(c).Append(s[i + 1]); i++; } continue; }
            if (char.IsLowSurrogate(c)) continue;
            if ((c < 0x20 && c != '\t' && c != '\n' && c != '\r') || c == '￾' || c == '￿') continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static JsonElement? Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    /// <summary>Cùng nội dung ảnh + video (không tính thứ tự tải) — dùng để biết SP cào lại có đổi ảnh / video không.</summary>
    public bool SameMediaAs(HarvestMediaPlan other) =>
        ItemId == other.ItemId
        && Images.SequenceEqual(other.Images)
        && VideoUrls.SequenceEqual(other.VideoUrls)
        && VideoId == other.VideoId
        && DurationSec == other.DurationSec
        && VideoStateKnown == other.VideoStateKnown;
}
