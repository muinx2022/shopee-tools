using System.Security.Cryptography;

namespace Shopee.Core.Harvest;

/// <summary>Ghi file nguyên tử cho kho ảnh / video trên ổ: ghi vào file tạm cùng thư mục rồi đổi tên đè — người đọc (app Upload) chỉ
/// thấy file cũ hoặc file đủ, không bao giờ thấy file dở. UTF-8 KHÔNG BOM (app khác đọc bằng byte cũng parse được).</summary>
public static class LocalMediaIo
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static string TempNameOf(string path) => $"{path}.{Guid.NewGuid():N}.tmp";

    public static void WriteAtomicText(string path, string text) => WriteAtomic(path, Utf8NoBom.GetBytes(text));

    public static void WriteAtomic(string path, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = TempNameOf(path);
        try
        {
            File.WriteAllBytes(tmp, bytes);
            MoveOver(tmp, path);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Đổi tên <paramref name="tmp"/> đè <paramref name="path"/>; thử lại vài lần khi file đang bị khoá (diệt virus, Explorer).</summary>
    public static void MoveOver(string tmp, string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, path, overwrite: true); return; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 3)
            {
                Thread.Sleep(80);
            }
        }
    }

    public static string Md5Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();

    /// <summary>Bỏ BOM UTF-8 đầu file (nếu có) — <c>File.ReadAllText</c> (<see cref="VideoMeta.TryRead"/>) tự bỏ, còn <c>JsonSerializer</c> đọc thẳng byte thì ném <see cref="JsonException"/> trên BOM.</summary>
    public static ReadOnlySpan<byte> WithoutBom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes.AsSpan(3) : bytes;

    /// <summary>Cho file hợp đồng (manifest, json video): camelCase, thụt dòng, bỏ trường null.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Cho hàng đợi nội bộ <c>media-queue.json</c>: gọn (có thể vài nghìn việc).</summary>
    public static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>Ảnh nhận diện được theo byte đầu (không tin Content-Type): loại, đuôi file, kích thước điểm ảnh (0 nếu không đọc được).</summary>
public sealed record DetectedImage(string ContentType, string Extension, int Width, int Height);

public static class LocalImageInfo
{
    /// <summary>JPEG / PNG / WebP đủ đầu và đủ đuôi (chống file cắt dở) → thông tin ảnh; còn lại → null.</summary>
    public static DetectedImage? Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            var (w, h, sof) = JpegSize(b);
            // Đủ đuôi = có EOI (FFD9) SAU điểm bắt đầu dữ liệu ảnh (SOS) — dữ liệu thừa SAU EOI (ảnh nhiều tầng MPF, ảnh Samsung / Google kèm
            // video / bản đồ độ sâu, ảnh bị CDN chèn thêm) KHÔNG phải ảnh hỏng, extension cũng nhận ảnh chỉ theo byte đầu. File cắt dở vẫn bị
            // loại vì thiếu EOI sau SOS. Không đọc được SOF (ảnh lạ) → giữ luật cũ: EOI phải nằm trong 64 byte cuối.
            var complete = sof >= 0 ? HasEoiAfterScan(b, sof) : ContainsInTail(b, [0xFF, 0xD9], 64);
            if (!complete) return null;
            return new DetectedImage("image/jpeg", ".jpg", w, h);
        }
        ReadOnlySpan<byte> pngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (b.Length >= 24 && b[..8].SequenceEqual(pngSig))
        {
            if (!ContainsInTail(b, "IEND"u8, 16)) return null;
            return new DetectedImage("image/png", ".png", (int)ReadBe32(b, 16), (int)ReadBe32(b, 20));
        }
        if (b.Length >= 16 && b[..4].SequenceEqual("RIFF"u8) && b.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            var riff = (long)ReadLe32(b, 4) + 8;
            if (riff > b.Length) return null;   // cắt dở
            var (w, h) = WebpSize(b);
            return new DetectedImage("image/webp", ".webp", w, h);
        }
        return null;
    }

    private static bool ContainsInTail(ReadOnlySpan<byte> b, ReadOnlySpan<byte> needle, int window)
    {
        var tail = b.Length > window ? b[^window..] : b;
        return tail.IndexOf(needle) >= 0;
    }

    private static uint ReadBe32(ReadOnlySpan<byte> b, int at) =>
        ((uint)b[at] << 24) | ((uint)b[at + 1] << 16) | ((uint)b[at + 2] << 8) | b[at + 3];

    private static uint ReadLe32(ReadOnlySpan<byte> b, int at) =>
        b[at] | ((uint)b[at + 1] << 8) | ((uint)b[at + 2] << 16) | ((uint)b[at + 3] << 24);

    private static bool HasEoiAfterScan(ReadOnlySpan<byte> b, int sof)
    {
        var rest = b[sof..];
        var sos = rest.IndexOf((ReadOnlySpan<byte>)[0xFF, 0xDA]);
        return sos >= 0 && rest[sos..].IndexOf((ReadOnlySpan<byte>)[0xFF, 0xD9]) >= 0;
    }

    /// <summary>(rộng, cao, vị trí marker SOF — -1 nếu không tìm thấy).</summary>
    private static (int W, int H, int Sof) JpegSize(ReadOnlySpan<byte> b)
    {
        var i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF) { i++; continue; }
            var m = b[i + 1];
            if (m == 0xFF) { i++; continue; }
            if (m == 0x00 || m == 0x01 || (m >= 0xD0 && m <= 0xD8)) { i += 2; continue; }
            if (m == 0xD9) break;
            if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6], i);
            var len = (b[i + 2] << 8) | b[i + 3];
            if (len < 2) break;
            i += 2 + len;
        }
        return (0, 0, -1);
    }

    private static (int W, int H) WebpSize(ReadOnlySpan<byte> b)
    {
        if (b.Length < 16) return (0, 0);
        var fourCc = b.Slice(12, 4);
        if (fourCc.SequenceEqual("VP8 "u8) && b.Length >= 30 && b[23] == 0x9D && b[24] == 0x01 && b[25] == 0x2A)
            return ((b[26] | (b[27] << 8)) & 0x3FFF, (b[28] | (b[29] << 8)) & 0x3FFF);
        if (fourCc.SequenceEqual("VP8L"u8) && b.Length >= 25 && b[20] == 0x2F)
        {
            var bits = ReadLe32(b, 21);
            return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }
        if (fourCc.SequenceEqual("VP8X"u8) && b.Length >= 30)
            return ((b[24] | (b[25] << 8) | (b[26] << 16)) + 1, (b[27] | (b[28] << 8) | (b[29] << 16)) + 1);
        return (0, 0);
    }
}

/// <summary>Luật mã ảnh Shopee (đi vào URL CDN nên chặt: chỉ chữ-số-gạch, không có dấu phân cách đường dẫn).</summary>
public static class LocalMediaIds
{
    public static bool IsValidImageId(string? id)
    {
        if (id is null || id.Length < 8 || id.Length > 128) return false;
        if (!char.IsAsciiLetterOrDigit(id[0])) return false;
        foreach (var c in id) if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-')) return false;
        return true;
    }

    /// <summary>KHOÁ VIDEO của một chuỗi (<c>vid</c>, <c>video_id</c> dạng đường dẫn, hoặc URL; luật chốt chung với app đăng SP): bỏ query / fragment
    /// (<c>?…</c>, <c>#…</c>), lấy đoạn sau dấu <c>/</c> cuối cùng, cắt từ dấu <c>.</c> đầu tiên, chữ thường. Vd <c>vn-11110105-6v8h1-mhh2y0micrgn8c</c>,
    /// <c>api/v4/11110105/mms/vn-11110105-6v8h1-mhh2y0micrgn8c.16000081764039404.mp4</c> và
    /// <c>https://down-zl-vn.vod.susercontent.com/api/v4/11110105/mms/vn-11110105-6v8h1-mhh2y0micrgn8c.16003091764039417.mp4</c> cùng một khoá.
    /// Rỗng / chỉ khoảng trắng / không còn gì sau khi cắt (vd <c>api/x/.mp4</c>) → null (không có mã).</summary>
    public static string? VideoKey(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var s = id.Trim();
        var cut = s.IndexOfAny(['?', '#']);
        if (cut >= 0) s = s[..cut];
        s = s[(s.LastIndexOf('/') + 1)..];
        var dot = s.IndexOf('.');
        if (dot >= 0) s = s[..dot];
        return s.Length == 0 ? null : s.ToLowerInvariant();
    }

    /// <summary>So hai mã video theo <see cref="VideoKey"/>: <c>true</c> = cùng video; <c>false</c> = KHÁC video (khoá khác nhau); <c>null</c> = không so được
    /// (một bên không có mã / không rút được khoá). "Không so được" thì người gọi KHÔNG được kết luận video đã đổi (không gỡ cặp cũ).</summary>
    public static bool? SameVideoId(string? a, string? b)
    {
        var ka = VideoKey(a);
        var kb = VideoKey(b);
        if (ka is null || kb is null) return null;
        return ka == kb;
    }

    /// <summary>Dấu nhận dạng một LINK video để so "link này đã thử chưa": đường dẫn của URL (bỏ query / fragment, bỏ host, chữ thường). Bỏ host vì
    /// <c>down-*-vn.vod.susercontent.com</c> luân phiên giữa các lần cào — cùng đường dẫn khác host vẫn là cùng link.</summary>
    public static string VideoLinkSignature(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        var s = url.Trim();
        var cut = s.IndexOfAny(['?', '#']);
        if (cut >= 0) s = s[..cut];
        return (Uri.TryCreate(s, UriKind.Absolute, out var u) ? u.AbsolutePath : s).ToLowerInvariant();
    }
}

// ── Hợp đồng file với app Upload (xem plan GĐ8) ────────────────────────────────────────────────────────────────────────

/// <summary>Một ảnh đã lưu. <see cref="Kind"/> = "product" | "variation"; <see cref="Index"/> bắt đầu từ 1 (ảnh SP: thứ tự trên Shopee;
/// ảnh phân loại: vị trí lựa chọn trong <c>tier_variations[0].options</c>).</summary>
public sealed record ImageManifestEntry(string Kind, int Index, string File, string ShopeeHash, string Md5, long Bytes,
    string ContentType, int Width, int Height);

/// <summary>Một ảnh KHÔNG lưu được (lý do cụ thể) — app Upload coi như SP thiếu ảnh đó.</summary>
public sealed record ImageManifestSkip(string Kind, int Index, string ShopeeHash, string Reason);

/// <summary><c>manifest.json</c> trong thư mục ảnh của SP — ghi CUỐI CÙNG. Không có manifest = chưa tải xong.</summary>
public sealed record ImageManifest(int Version, long ItemId, string SavedAt, IReadOnlyList<ImageManifestEntry> Images,
    IReadOnlyList<ImageManifestSkip> Skipped)
{
    public const int CurrentVersion = 1;
    public const string FileName = "manifest.json";

    /// <summary>Đọc manifest; thiếu / hỏng / sai phiên bản / sai itemId → null. KHÔNG kiểm file ảnh (xem <see cref="IsComplete"/>).</summary>
    public static ImageManifest? TryRead(string dir, long itemId)
    {
        try
        {
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path)) return null;
            var m = JsonSerializer.Deserialize<ImageManifest>(File.ReadAllText(path, Encoding.UTF8), LocalMediaIo.JsonOptions);
            return m is { Version: CurrentVersion } && m.ItemId == itemId && m.Images is not null && m.Skipped is not null ? m : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Mọi file ghi trong manifest còn trên ổ với đúng dung lượng (người dùng xoá / cắt file thì manifest hết hợp lệ).</summary>
    public bool IsComplete(string dir)
    {
        try
        {
            foreach (var e in Images)
            {
                if (string.IsNullOrEmpty(e.File) || e.File != Path.GetFileName(e.File)) return false;
                var fi = new FileInfo(Path.Combine(dir, e.File));
                if (!fi.Exists || fi.Length != e.Bytes) return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Write(string dir) =>
        LocalMediaIo.WriteAtomicText(Path.Combine(dir, FileName), JsonSerializer.Serialize(this, LocalMediaIo.JsonOptions));
}

/// <summary><c>&lt;itemId&gt;.json</c> cạnh <c>&lt;itemId&gt;.mp4</c> — ghi CUỐI CÙNG. <see cref="WithinShopeeLimits"/> = MP4, 10–60 giây,
/// ≤ 30 MB; video ngoài giới hạn VẪN được lưu (cờ false + <see cref="Reason"/>), không cắt.</summary>
public sealed record VideoMeta(int Version, long ItemId, string SavedAt, string SourceUrl, string? ShopeeVideoId, double? DurationSec,
    long Bytes, string Md5, string ContentType, bool WithinShopeeLimits, string? Reason)
{
    public const int CurrentVersion = 1;

    /// <summary>Đọc; thiếu / hỏng / sai phiên bản / sai itemId → null.</summary>
    public static VideoMeta? TryRead(string path, long itemId)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var m = JsonSerializer.Deserialize<VideoMeta>(File.ReadAllText(path, Encoding.UTF8), LocalMediaIo.JsonOptions);
            return m is { Version: CurrentVersion } && m.ItemId == itemId ? m : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Có đủ cặp mp4 + json hợp lệ chưa (mp4 còn trên ổ, đúng dung lượng). <paramref name="expectedVideoId"/> có khoá video (mã video Shopee
    /// của bản JSON hiện tại, xem <see cref="LocalMediaIds.VideoKey"/>) thì cặp phải CHỨNG MINH được là đúng video đó — SP cào lại có video mới mà ổ còn
    /// video cũ, hoặc json cũ thiếu mã (không chứng minh được), thì KHÔNG tính là đã có. So khoá video, KHÔNG so <see cref="SourceUrl"/> (host CDN
    /// <c>down-*-vn</c> luân phiên giữa các lần cào). Không có mã (null / không rút được khoá) → chỉ kiểm cặp file.</summary>
    public static VideoMeta? TryReadComplete(LocalMediaSettings settings, long itemId, string? expectedVideoId = null)
    {
        var meta = TryRead(settings.VideoMetaOf(itemId), itemId);
        if (meta is null) return null;
        if (LocalMediaIds.VideoKey(expectedVideoId) is not null && LocalMediaIds.SameVideoId(meta.ShopeeVideoId, expectedVideoId) != true) return null;
        try
        {
            var fi = new FileInfo(settings.VideoFileOf(itemId));
            return fi.Exists && fi.Length == meta.Bytes ? meta : null;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary><c>&lt;itemId&gt;.none.json</c> — đánh dấu "SP này KHÔNG có video để đăng" (SP không có / không còn video, hoặc video mới lỗi vĩnh viễn), để app
/// đăng SP phân biệt với "video chưa tải xong". KHÔNG BAO GIỜ cùng tồn tại với <c>&lt;itemId&gt;.json</c> của cặp mp4: gỡ <c>.none.json</c> TRƯỚC khi ghi
/// <c>&lt;itemId&gt;.json</c> mới, ghi <c>.none.json</c> SAU khi đã gỡ cặp cũ. Ghi nguyên tử như các file khác.
/// <para>GĐ8.4 thêm hai trường (app đăng SP bỏ qua trường lạ): <see cref="ReasonCode"/> (mã máy đọc của lý do, xem <see cref="VideoNoneReason"/>) và
/// <see cref="TriedLinks"/> (các link video của plan lúc bỏ — để lần cào sau biết có link MỚI hay không).</para></summary>
public sealed record VideoNone(int Version, long ItemId, string Reason, string? ShopeeVideoId, string At,
    string? ReasonCode = null, IReadOnlyList<string>? TriedLinks = null)
{
    public const int CurrentVersion = 1;

    /// <summary>Đọc; thiếu / hỏng / sai phiên bản / sai itemId → null.</summary>
    public static VideoNone? TryRead(LocalMediaSettings settings, long itemId)
    {
        try
        {
            var path = settings.VideoNoneOf(itemId);
            if (!File.Exists(path)) return null;
            var m = JsonSerializer.Deserialize<VideoNone>(File.ReadAllText(path, Encoding.UTF8), LocalMediaIo.JsonOptions);
            return m is { Version: CurrentVersion } && m.ItemId == itemId ? m : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Ghi <c>&lt;itemId&gt;.none.json</c>. Ném IOException / UnauthorizedAccessException khi không ghi được (người gọi coi là lỗi tạm).</summary>
    public static void Write(LocalMediaSettings settings, long itemId, string reason, string? shopeeVideoId, DateTimeOffset now,
        string? reasonCode = null, IReadOnlyList<string>? triedLinks = null) =>
        LocalMediaIo.WriteAtomicText(settings.VideoNoneOf(itemId), JsonSerializer.Serialize(
            new VideoNone(CurrentVersion, itemId, reason, shopeeVideoId, now.UtcDateTime.ToString("o"), reasonCode, triedLinks), LocalMediaIo.JsonOptions));

    /// <summary>Gỡ <c>.none.json</c> (không có thì thôi). Không gỡ được → ném IOException / UnauthorizedAccessException.</summary>
    public static void Remove(LocalMediaSettings settings, long itemId)
    {
        try { File.Delete(settings.VideoNoneOf(itemId)); } catch (DirectoryNotFoundException) { }
    }

    /// <summary>Đã có <c>.none.json</c> KHỚP tình trạng <paramref name="plan"/> → khỏi xếp lại việc video: SP vẫn không video (<see cref="HarvestMediaPlan.NoVideoConfirmed"/>),
    /// hoặc plan có CÙNG khoá video đã bỏ (<see cref="LocalMediaIds.SameVideoId"/> = true; thiếu mã / khoá khác → không khớp, xếp việc như thường) VÀ lý do bỏ
    /// là loại CHẮC CHẮN (<see cref="VideoNoneReason.IsDefinitive"/>; thiếu <see cref="ReasonCode"/> — file ghi trước GĐ8.4 — coi là không chắc) VÀ plan không có
    /// link nào ngoài các link đã thử (<see cref="TriedLinks"/>, so theo <see cref="LocalMediaIds.VideoLinkSignature"/>): link mới là cơ hội mới.</summary>
    public static bool Matches(LocalMediaSettings settings, HarvestMediaPlan plan)
    {
        if (!File.Exists(settings.VideoNoneOf(plan.ItemId))) return false;
        if (plan.NoVideoConfirmed) return true;
        if (!plan.HasVideo || TryRead(settings, plan.ItemId) is not { } none) return false;
        if (LocalMediaIds.SameVideoId(none.ShopeeVideoId, plan.VideoId) != true) return false;
        if (!VideoNoneReason.IsDefinitive(none.ReasonCode)) return false;
        var tried = (none.TriedLinks ?? []).Select(LocalMediaIds.VideoLinkSignature).ToHashSet();
        return plan.VideoUrls.All(u => tried.Contains(LocalMediaIds.VideoLinkSignature(u)));
    }
}

/// <summary>Mã lý do (máy đọc) trong <c>.none.json</c> — vì sao SP không có video để đăng. Loại "chắc chắn" thì cào lại với cùng khoá video + không link mới
/// không cần thử lại; <see cref="HostDenied"/> và <see cref="Attempts"/> thì cào lại là xếp việc lại.</summary>
public static class VideoNoneReason
{
    /// <summary>SP không có video (không có / đã gỡ).</summary>
    public const string NoVideo = "noVideo";
    /// <summary>Có mã video mà không có link nào để tải.</summary>
    public const string NoLink = "noLink";
    /// <summary>Mọi link đều host / giao thức không được phép (không gọi mạng).</summary>
    public const string HostDenied = "hostDenied";
    /// <summary>CDN trả 404 / 410 cho mọi link thử được.</summary>
    public const string CdnGone = "cdnGone";
    /// <summary>Video quá trần dung lượng nhận về.</summary>
    public const string TooLarge = "tooLarge";
    /// <summary>Hết số lần thử lỗi tạm (<see cref="HarvestMediaService.MaxVideoAttempts"/>).</summary>
    public const string Attempts = "attempts";

    public static bool IsDefinitive(string? code) => code is NoVideo or NoLink or CdnGone or TooLarge;
}

/// <summary>Gỡ cặp video CŨ còn trên ổ khi SP đã đổi / gỡ video mà video mới không về được (app đăng SP chỉ cần thấy <c>&lt;itemId&gt;.json</c>
/// là coi như có video — để cặp cũ lại thì SP đăng lên với video đã lỗi thời).</summary>
public static class VideoPair
{
    /// <summary>Cặp cũ trên ổ có LỖI THỜI so với <paramref name="plan"/> không: có <c>&lt;itemId&gt;.json</c> mà (a) SP CHẮC CHẮN không còn video
    /// (<see cref="HarvestMediaPlan.NoVideoConfirmed"/> — JSON không thấy video mà dữ liệu SP đủ để tin; JSON thiếu khối ảnh / video thì KHÔNG tính), hoặc
    /// (b) plan có KHOÁ video KHÁC khoá trong json (<see cref="LocalMediaIds.SameVideoId"/> = false); một bên không có mã (json cũ thiếu
    /// <c>shopeeVideoId</c>, hoặc plan không có mã / chỉ có link) thì không so được → KHÔNG động tới. json HỎNG / không đọc được thì lỗi thời (app đăng SP
    /// cũng không dùng được). Cùng khoá video → không bao giờ lỗi thời (dù mp4 thiếu: đó là việc tải lại, không phải gỡ).</summary>
    public static bool IsStale(LocalMediaSettings settings, HarvestMediaPlan plan)
    {
        var path = settings.VideoMetaOf(plan.ItemId);
        if (!File.Exists(path)) return false;
        if (!plan.HasVideo) return plan.NoVideoConfirmed;
        if (plan.VideoId is null) return false;
        var meta = VideoMeta.TryRead(path, plan.ItemId);
        if (meta is null) return true;
        return LocalMediaIds.SameVideoId(meta.ShopeeVideoId, plan.VideoId) == false;
    }

    /// <summary>Gỡ <c>&lt;itemId&gt;.json</c> TRƯỚC (đó là thứ app đăng SP nhìn), rồi mp4 cho sạch. json không gỡ được → ném (IOException /
    /// UnauthorizedAccessException): cặp còn nguyên, người gọi coi là lỗi tạm và thử lại. mp4 không xoá được thì bỏ qua — không có json thì mp4
    /// chỉ là "chưa có", lần tải sau ghi đè.</summary>
    public static void Remove(LocalMediaSettings settings, long itemId)
    {
        try { File.Delete(settings.VideoMetaOf(itemId)); } catch (DirectoryNotFoundException) { return; }   // thư mục video không còn → không còn cặp nào
        try { File.Delete(settings.VideoFileOf(itemId)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Giới hạn video của Shopee seller (MP4, 10–60 giây, ≤ 30 MB).</summary>
public static class ShopeeVideoLimits
{
    public const int MinSeconds = 10;
    public const int MaxSeconds = 60;
    public const long MaxBytes = 30L * 1024 * 1024;

    /// <summary>MP4 thật: có hộp <c>ftyp</c> ở byte 4..8.</summary>
    public static bool LooksLikeMp4(ReadOnlySpan<byte> head) => head.Length >= 12 && head.Slice(4, 4).SequenceEqual("ftyp"u8);

    private static string Seconds(double s) => s.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>(đạt?, lý do không đạt — gộp mọi điều kiện hỏng; null khi đạt). Thời lượng so NGUYÊN (9,5 giây &lt; 10 → không đạt).</summary>
    public static (bool Within, string? Reason) Evaluate(bool isMp4, double? durationSec, long bytes)
    {
        var why = new List<string>();
        if (!isMp4) why.Add("không phải MP4");
        if (durationSec is null) why.Add("không rõ thời lượng");
        else if (durationSec < MinSeconds) why.Add($"thời lượng {Seconds(durationSec.Value)} giây < {MinSeconds} giây");
        else if (durationSec > MaxSeconds) why.Add($"thời lượng {Seconds(durationSec.Value)} giây > {MaxSeconds} giây");
        if (bytes > MaxBytes) why.Add($"dung lượng {bytes / 1024d / 1024:0.0} MB > {MaxBytes / 1024 / 1024} MB".Replace('.', ','));
        return why.Count == 0 ? (true, null) : (false, string.Join("; ", why));
    }
}
