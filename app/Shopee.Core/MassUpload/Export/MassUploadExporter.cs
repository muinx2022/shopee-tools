using System.Globalization;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Images;
using Shopee.Core.MassUpload.Seller;

namespace Shopee.Core.MassUpload.Export;

/// <summary>Một lượt xuất của một shop (plan GĐ8).</summary>
/// <param name="BatchId">Mã lượt — ảnh của lượt ghi theo mã này trong <c>upload.db</c> để xoá sau.</param>
/// <param name="ShopKey">Mã tài khoản seller (khoá shop của bước đệm ảnh: mỗi shop một MD5).</param>
/// <param name="ShopLabel">Tên shop (vào tên file xuất).</param>
/// <param name="FromRow">Số dòng Excel; ≤ dòng dữ liệu đầu = từ đầu.</param>
/// <param name="ToRow">Số dòng Excel; 0 = tới hết sheet.</param>
/// <param name="AllowTemplateShopChange">true = user đã xác nhận dùng mẫu có shop_id khác lần trước
/// (<see cref="TemplateShopChangedException"/>).</param>
/// <param name="ShopeeShopId">(GĐ10) shop_id Shopee gắn với shop này — chống trùng hỏi Hub các SP đã có trên đúng shop đó. null = chưa gắn
/// (không chống trùng được, báo rõ).</param>
/// <param name="ExportExistingOnShopee">(GĐ10) true = vẫn xuất cả SP đã có trên Shopee (chỉ ghi chú). Mặc định false = bỏ SP đó.</param>
/// <param name="SkipShopeeCheckOnHubError">(GĐ10) true = user đã xác nhận xuất tiếp dù Hub lỗi khi chống trùng
/// (<see cref="ShopeeDuplicateCheckException"/>) — lượt KHÔNG chống trùng với Hub (sổ SKU đã xuất vẫn chặn), ghi rõ vào báo cáo.</param>
/// <param name="AllowUnsyncedShopee">(GĐ10) true = user đã xác nhận xuất dù chưa chống trùng được với SP trên shop (shop chưa gắn shop_id / chưa
/// đồng bộ lần nào / lần đồng bộ cuối quá <see cref="MassUploadExporter.StaleSyncAfter"/>) — <see cref="ShopeeShopNotReadyException"/>. Sổ SKU đã
/// xuất vẫn chặn như cũ.</param>
/// <param name="ShopKeysOfShopeeShop">(GĐ10) <c>ShopKey</c> (ImageKey) của MỌI tài khoản app đang gắn cùng shop_id Shopee — tra sổ SKU đã xuất
/// của cả các tài khoản đó. null = chỉ <see cref="ShopKey"/>.</param>
/// <param name="AllowTemplateShopeeShopMismatch">(GĐ10) true = user đã xác nhận xuất dù ô D2 của file mẫu khác shop_id Shopee đang gắn
/// (<see cref="TemplateShopeeShopMismatchException"/>).</param>
/// <param name="ReplaceLedgerBatches">true = user đã trả lời hộp "Xuất lại SP của lượt cũ?" (<see cref="LedgerBlockedException"/>): lượt này KHÔNG dừng hỏi nữa;
/// SP còn nằm trong sổ SKU đã xuất thì bỏ như thường (nếu user chọn Có, app đã gỡ sổ của các lượt cũ trước khi chạy lại nên không còn SP nào bị chặn). Mặc định
/// false = SP chỉ bị chặn bởi sổ (không phải bởi Hub) làm lượt dừng để hỏi.</param>
/// <param name="DropOutOfStock">true = bỏ SP / phân loại hết hàng theo <c>has_stock</c> lúc cào (luật ở <see cref="MassUploadMapper.Map(ShopeeListing, MassUploadDefaults, TemplateSchema, Func{string, ImageResolution}, AttributeDictionary?, MassUploadLimits?, VariationStandard?, string?, bool)"/>);
/// SP bỏ vì hết hàng nằm trong <see cref="MassUploadExportResult.Skipped"/>. Mặc định false = như cũ.</param>
/// <param name="IgnoreTemplateShopId">true = đang dùng file mẫu mass upload DÙNG CHUNG cho nhiều shop: bỏ qua kiểm tra ô D2 (không báo đổi shop / lệch shop_id, không ghi D2 vào <c>last_template_shop_id</c>, và TUYỆT ĐỐI không lấy ô D2 làm shop_id chống trùng khi shop chưa gắn <see cref="ShopeeShopId"/>).</param>
/// <param name="PreloadedSource">Nguồn Excel đã đọc sẵn (xuất hàng loạt đọc 1 lần cho nhiều shop). null = đọc từ đĩa như cũ.</param>
/// <param name="AllowDuplicateLinks">true (mặc định) = giữ mọi dòng trùng link trong nguồn (tự gắn chữ cái SKU nếu trùng) và đổi MD5 ảnh riêng từng dòng/SKU; chống trùng sổ SKU theo SKU (kèm SKU số kiểu cũ) chứ không chặn nhầm SKU khác cùng itemId gốc. false = hành vi cũ (khử trùng theo itemId).</param>
public sealed record MassUploadExportRequest(
    string BatchId,
    string ShopKey,
    string ShopLabel,
    string WorkbookPath,
    string Sheet,
    int FromRow,
    int ToRow,
    IReadOnlyList<string> TemplatePaths,
    string SizeChartImagePath,
    SellerDefaults Defaults,
    string OutputDirectory,
    bool AllowTemplateShopChange = false,
    MissingHubImagePolicy MissingHubImages = MissingHubImagePolicy.DownloadFromCdn,
    long? ShopeeShopId = null,
    bool ExportExistingOnShopee = false,
    bool SkipShopeeCheckOnHubError = false,
    IReadOnlyList<string>? ShopKeysOfShopeeShop = null,
    bool AllowTemplateShopeeShopMismatch = false,
    bool AllowUnsyncedShopee = false,
    bool DropOutOfStock = false,
    bool ReplaceLedgerBatches = false,
    bool IgnoreTemplateShopId = false,
    ExportSource? PreloadedSource = null,
    bool AllowDuplicateLinks = true);

/// <summary>(GĐ9) Ảnh SP chưa có trong kho ảnh gốc Hub: tải từ CDN Shopee như cũ (mặc định), hay bỏ hẳn SP đó.</summary>
public enum MissingHubImagePolicy { DownloadFromCdn, SkipProduct }

/// <summary>(GĐ9) Kết quả hỏi link ảnh gốc trên Hub: id → URL công khai (đã đổi MD5 theo shop, không hạn) + id Hub chưa có.</summary>
public sealed record HubImageLinks(IReadOnlyDictionary<string, string> Urls, IReadOnlyCollection<string> Missing);

/// <summary>Bước của lượt xuất (thanh tiến trình).</summary>
public enum ExportStep { Prepare, ReadSource, FetchHub, Images, Write, Done }

/// <summary>Tiến độ: bước, đã xong / tổng của bước (0/0 = không đếm được), một dòng mô tả.</summary>
public sealed record ExportProgress(ExportStep Step, int Done, int Total, string Message);

/// <summary>Một ghi chú gắn với một SP của nguồn (dòng Excel + itemId + link).</summary>
public sealed record ExportItemNote(int ExcelRow, long ItemId, string Link, string Text);

/// <summary>SP thiếu mẫu của một ngành cấp 1.</summary>
public sealed record ExportMissingTemplate(long TopCategoryId, IReadOnlyList<ExportSourceRow> Items);

/// <summary>Kết quả lượt xuất.</summary>
/// <param name="Files">Đường dẫn các file đã xuất (đã chuyển vào thư mục ra).</param>
/// <param name="ExportedItems">Số SP đã ghi vào file.</param>
/// <param name="NotHarvested">Dòng có link SP mà Hub chưa có dữ liệu ("chưa cào") — không xuất.</param>
/// <param name="NoItemId">Dòng có link không tách được itemId — không xuất.</param>
/// <param name="MissingTemplates">SP không có mẫu đúng ngành — không xuất.</param>
/// <param name="ImageSkipped">SP bỏ vì ảnh (không còn ảnh dùng được, ảnh bảng size lỗi…).</param>
/// <param name="Skipped">SP bỏ vì lý do khác (tên / mô tả quá ngắn, không còn model, dữ liệu Hub hỏng…).</param>
/// <param name="Warnings">Cảnh báo cắt (tên, mô tả, giá, phân loại, ảnh…) của SP đã xuất.</param>
/// <param name="NeedsFix">SP đã xuất nhưng thiếu thuộc tính bắt buộc (Shopee để Bản nháp).</param>
/// <param name="FailedImages">Số ảnh lỗi vĩnh viễn trong lượt (ảnh gốc hỏng / không còn…).</param>
/// <param name="Notices">Ghi chú chung (vd SP vào bản basic).</param>
/// <param name="ImagesExpireAt">Hạn THẬT của lượt: ảnh SP đi đường cũ (kho tạm) sớm hết hạn nhất mà file trỏ tới, tính cả ảnh bảng
/// size — phải đẩy file lên Shopee trước mốc này. null = mọi ảnh SP là link kho ảnh gốc Hub (không hạn); khi đó chỉ còn hạn của
/// ảnh bảng size (<c>SizeChartExpiresAt</c>).</param>
/// <param name="ImagesDroppedPending">Số ảnh chưa xong khi hết thời gian chờ, đã bỏ.</param>
/// <param name="ItemNotes">Ghi chú theo SP đã xuất, không phải cảnh báo (vd "phân loại chuẩn: x/y giá trị đổi sang mã").</param>
/// <param name="HubImages">(GĐ9) Số ảnh SP / phân loại lấy link kho ảnh gốc Hub (không hạn).</param>
/// <param name="CdnImages">(GĐ9) Số ảnh SP / phân loại phải tải CDN (đường cũ: đổi MD5, kho tạm có hạn).</param>
/// <param name="CdnItems">(GĐ9) SP có ảnh phải tải CDN, kèm số ảnh.</param>
/// <param name="SizeChartExpiresAt">Hạn của ảnh bảng size trên kho tạm (luôn đi đường cũ).</param>
/// <param name="AlreadyOnShopee">(GĐ10) SP nguồn có SKU trùng SP còn trên shop Shopee: đã bỏ (mặc định), hoặc vẫn xuất nếu
/// <see cref="MassUploadExportRequest.ExportExistingOnShopee"/>.</param>
/// <param name="MissingSku">(GĐ10) Dòng có link SP mà thiếu SKU — không xuất.</param>
/// <param name="SkuConflicts">(GĐ10) Dòng có SKU trùng dòng của SP khác — không xuất.</param>
/// <param name="SkuWarnings">(GĐ10) Cùng SP mà dòng sau khác SKU dòng đầu — dùng dòng đầu.</param>
/// <param name="EditReport">(GĐ8d) Số SP đã xuất dùng tên / mô tả / giá từ Excel nguồn, phần còn lại rơi về dữ liệu cào. null = nguồn không đọc cột sửa.</param>
/// <param name="EditNotes">(GĐ8d) Cảnh báo theo SP về dữ liệu sửa từ Excel (giá sai / dưới sàn / bị kẹp trần, tên hoặc mô tả rỗng sau khi làm sạch) — SP đã xuất, phần đó dùng dữ liệu cào (hoặc giá kẹp).</param>
public sealed record MassUploadExportResult(
    string BatchId,
    IReadOnlyList<string> Files,
    int ExportedItems,
    int SourceItems,
    int DuplicateRows,
    IReadOnlyList<ExportSourceLink> NotHarvested,
    IReadOnlyList<ExportSourceLink> NoItemId,
    IReadOnlyList<ExportMissingTemplate> MissingTemplates,
    IReadOnlyList<ExportItemNote> ImageSkipped,
    IReadOnlyList<ExportItemNote> Skipped,
    IReadOnlyList<ExportItemNote> Warnings,
    IReadOnlyList<ExportItemNote> NeedsFix,
    int FailedImages,
    IReadOnlyList<string> Notices,
    bool BatchCreated,
    DateTimeOffset? ImagesExpireAt = null,
    int ImagesDroppedPending = 0,
    IReadOnlyList<ExportItemNote>? ItemNotes = null,
    int HubImages = 0,
    int CdnImages = 0,
    IReadOnlyList<ExportItemNote>? CdnItems = null,
    DateTimeOffset? SizeChartExpiresAt = null,
    IReadOnlyList<ExportItemNote>? AlreadyOnShopee = null,
    IReadOnlyList<ExportSourceSkuNote>? MissingSku = null,
    IReadOnlyList<ExportSourceSkuNote>? SkuConflicts = null,
    IReadOnlyList<ExportSourceSkuNote>? SkuWarnings = null,
    ExportEditReport? EditReport = null,
    IReadOnlyList<ExportItemNote>? EditNotes = null);

/// <summary>Lượt xuất dừng vì cấu hình / dữ liệu vào sai (chưa ghi file nào). Câu lỗi để hiện thẳng cho user.</summary>
public sealed class MassUploadExportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>File mẫu của lượt có shop_id (ô D2) khác shop_id mẫu của lượt xong gần nhất của shop này — có thể chọn nhầm mẫu của shop
/// khác. Chưa làm gì; user xác nhận thì chạy lại với <see cref="MassUploadExportRequest.AllowTemplateShopChange"/> = true.</summary>
public sealed class TemplateShopChangedException(string templateShopId, string previousShopId)
    : Exception($"Mẫu này của shop_id {templateShopId}, khác lần trước {previousShopId}.")
{
    public string TemplateShopId { get; } = templateShopId;
    public string PreviousShopId { get; } = previousShopId;
}

/// <summary>(v7) Một lượt cũ đang chặn SP của lượt xuất mới qua sổ SKU đã xuất.</summary>
/// <param name="BatchId">Mã lượt cũ.</param>
/// <param name="CreatedAt">Lúc tạo lượt (null = không còn dòng <c>export_batch</c>).</param>
/// <param name="ShopLabel">Tên shop của lượt (rỗng = không còn dòng <c>export_batch</c>).</param>
/// <param name="BlockedItems">Số SP nguồn của lượt xuất mới bị lượt này chặn (chỉ tính SP KHÔNG thấy trên Shopee qua Hub).</param>
/// <param name="LedgerSkus">Tổng số SKU của lượt cũ trong sổ.</param>
/// <param name="Files">Số file ghi nhận của lượt cũ (<c>export_batch.files</c>).</param>
/// <param name="OutputDir">Thư mục ra của lượt cũ (null = không biết).</param>
public sealed record LedgerBlockedBatch(string BatchId, DateTimeOffset? CreatedAt, string ShopLabel, int BlockedItems, int LedgerSkus,
    int Files, string? OutputDir);

/// <summary>(v7) Có SP nguồn bị chặn CHỈ bởi sổ SKU đã xuất (không thấy trên Shopee qua Hub). Chưa làm gì (chưa tạo lượt, chưa ghi file). App hỏi
/// user có "xuất lại" không; trả lời xong chạy lại với <see cref="MassUploadExportRequest.ReplaceLedgerBatches"/> = true.</summary>
public sealed class LedgerBlockedException(IReadOnlyList<LedgerBlockedBatch> batches)
    : Exception($"{batches.Sum(b => b.BlockedItems)} SP nguồn đã xuất ở {batches.Count} lượt cũ (chưa thấy trên Shopee).")
{
    /// <summary>MỌI lượt cũ có SKU khớp một SP nguồn bị sổ chặn (một SKU có thể nằm ở nhiều lượt), mới nhất trước.</summary>
    public IReadOnlyList<LedgerBlockedBatch> Batches { get; } = batches;
}

/// <summary>(GĐ10) Hub lỗi khi hỏi SP đã có trên shop Shopee (chống trùng). Chưa làm gì (chưa tạo lượt, chưa ghi file). Mặc định DỪNG; user
/// xác nhận thì chạy lại với <see cref="MassUploadExportRequest.SkipShopeeCheckOnHubError"/> = true (lượt đó KHÔNG chống trùng).</summary>
public sealed class ShopeeDuplicateCheckException(string reason, Exception? inner = null)
    : Exception($"Hub lỗi khi kiểm SP đã có trên Shopee ({reason}) — chưa chống trùng được.", inner)
{
    public string Reason { get; } = reason;
}

/// <summary>(GĐ10) Vì sao chưa chống trùng được / chống trùng theo dữ liệu cũ.</summary>
public enum ShopeeShopNotReadyKind
{
    /// <summary>Shop chưa gắn shop_id Shopee (và mẫu không có D2).</summary>
    NotLinked,
    /// <summary>Shop đã gắn nhưng Hub chưa chốt lượt đồng bộ nào.</summary>
    NeverSynced,
    /// <summary>Lần đồng bộ cuối quá <see cref="MassUploadExporter.StaleSyncAfter"/>.</summary>
    Stale,
}

/// <summary>(GĐ10) Shop chưa gắn / chưa đồng bộ / đồng bộ cũ: chống trùng với SP ĐÃ CÓ trên shop (vd SP đăng bằng công cụ khác) không đáng tin. Chưa làm
/// gì (chưa tạo lượt, chưa ghi file). VM hỏi: <see cref="ShopeeShopNotReadyKind.NotLinked"/> / <see cref="ShopeeShopNotReadyKind.NeverSynced"/> mặc
/// định KHÔNG; <see cref="ShopeeShopNotReadyKind.Stale"/> mặc định CÓ. Đồng ý thì chạy lại với
/// <see cref="MassUploadExportRequest.AllowUnsyncedShopee"/> = true.</summary>
public sealed class ShopeeShopNotReadyException(ShopeeShopNotReadyKind kind, string message, TimeSpan? age = null) : Exception(message)
{
    public ShopeeShopNotReadyKind Kind { get; } = kind;

    /// <summary>Tuổi của lần đồng bộ cuối (chỉ <see cref="ShopeeShopNotReadyKind.Stale"/>).</summary>
    public TimeSpan? Age { get; } = age;
}

/// <summary>(GĐ10) Ô D2 (shop_id) của file mẫu khác shop_id Shopee đang gắn với shop — có thể chọn nhầm mẫu / gắn nhầm shop. Chưa làm gì;
/// mặc định DỪNG, user xác nhận thì chạy lại với <see cref="MassUploadExportRequest.AllowTemplateShopeeShopMismatch"/> = true.</summary>
public sealed class TemplateShopeeShopMismatchException(string templateShopId, long linkedShopId)
    : Exception($"File mẫu của shop_id {templateShopId} (ô D2), khác shop Shopee đang gắn ({linkedShopId}).")
{
    public string TemplateShopId { get; } = templateShopId;
    public long LinkedShopId { get; } = linkedShopId;
}

/// <summary>(GĐ10) Đếm trước (không xuất) số SP nguồn sẽ bị coi là "đã có trên Shopee" (theo Hub + sổ SKU đã xuất) — để hỏi lại khi user
/// tick "Xuất cả SP đã có trên Shopee". <see cref="HubError"/> khác null = Hub lỗi, con số chỉ tính theo sổ.</summary>
public sealed record ShopeeExistingPreview(int Count, int SourceItems, string? HubError);

/// <summary>(GĐ10) Xem trước việc gỡ sổ SKU đã xuất của một lượt ("Lượt này không đẩy lên Shopee"): <see cref="Total"/> SKU trong sổ của lượt;
/// <see cref="SeenOnShopee"/> trong số đó Hub đã thấy trên shop (vẫn bị chặn theo Hub); <see cref="InOtherBatches"/> còn nằm ở lượt KHÁC trong sổ
/// (vẫn bị chặn theo lượt đó); <see cref="Unblocked"/> = số SKU thực sự được mở chặn. <see cref="NotSyncedSinceExport"/> = shop chưa đồng bộ, hoặc
/// lần đồng bộ cuối SỚM hơn giờ tạo lượt (Hub chưa thể thấy phần file đã đẩy). <see cref="HubError"/> khác null = không hỏi được Hub.</summary>
public sealed record UnblockPreview(int Total, int SeenOnShopee, int InOtherBatches, int Unblocked, DateTimeOffset? LastSyncAt,
    bool NotSyncedSinceExport, string? HubError, long? ShopId, DateTimeOffset? BatchCreatedAt);

/// <summary>Tham số của <see cref="MassUploadExporter"/> (test thu nhỏ).</summary>
public sealed class MassUploadExportOptions
{
    /// <summary>Nhịp hỏi sổ ảnh trong lúc chờ bước đệm.</summary>
    public TimeSpan ImagePollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Số ảnh SP đầu đưa vào bước đệm mỗi SP (hợp đồng GĐ5: 9 ảnh dùng + 3 dự phòng thay ảnh lỗi).</summary>
    public int ProductImagesPerItem { get; init; } = 12;

    /// <summary>Ảnh dùng lại từ lượt trước mà còn hạn trên Hub ít hơn chừng này thì đưa lên lại (Hub giữ 7 ngày → 6 ngày: file vừa
    /// xuất luôn còn gần đủ một tuần). Chỉ áp ở lần hỏi sổ ĐẦU của lượt — ảnh vừa đưa lên trong lượt được nhận bất kể hạn (Hub cấu
    /// hình hạn ngắn hơn cũng không làm lượt lặp mãi).</summary>
    public TimeSpan ImageMinRemaining { get; init; } = TimeSpan.FromDays(6);

    /// <summary>Không thêm ảnh nào xong (sẵn sàng / lỗi) trong chừng này thì thôi chờ: xuất với ảnh đã sẵn sàng, ảnh chưa xong bị bỏ.</summary>
    public TimeSpan ImageWaitIdleLimit { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>(GĐ9) Số id mỗi lần hỏi link ảnh gốc Hub (Hub nhận tối đa 200).</summary>
    public int HubLinksBatchSize { get; init; } = SourceImageLimits.MaxIdsPerCall;

    /// <summary>(GĐ9) Giãn cách giữa các lần thử lại một lô link Hub lỗi (số phần tử + 1 = số lần gọi).</summary>
    public IReadOnlyList<TimeSpan> HubLinksRetryDelays { get; init; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];
}

/// <summary>
/// Lượt "Xuất xlsx" của một shop (plan GĐ8): nguồn Excel → Hub (<c>by-items</c>) → chia theo mẫu → bước đệm ảnh (đổi MD5, đưa lên kho
/// ảnh Hub, theo <c>batchId</c>) → map → ghi file. App không truy cập Shopee.
/// <list type="number">
/// <item>Kiểm cấu hình TRƯỚC mọi việc: file mẫu (<see cref="ExportTemplates.Load"/>), ảnh bảng size, giá trị mặc định, thư mục ra.
/// Sai → <see cref="MassUploadExportException"/>, chưa tạo lượt, chưa ghi gì.</item>
/// <item>Đọc nguồn (<see cref="ExportSourceReader"/>), lấy dữ liệu Hub. SP Hub chưa có = "chưa cào", không xuất.</item>
/// <item>Chia SP theo mẫu (<see cref="ExportTemplates.Route"/>); ngành không có mẫu → "thiếu mẫu ngành X", không xuất, không đưa ảnh
/// vào bước đệm.</item>
/// <item>Tạo lượt (<see cref="UploadStore.CreateBatchAsync"/>), đưa ảnh vào hàng chờ THEO LƯỢT (<see cref="UploadStore.EnqueueForBatchAsync"/>):
/// ảnh lựa chọn nhóm 1 + tối đa <see cref="MassUploadExportOptions.ProductImagesPerItem"/> ảnh SP đầu, + ảnh bảng size. Chờ
/// <see cref="ImagePrepWorker"/> làm xong (mọi ảnh cần đều sẵn sàng hoặc lỗi); worker dừng vì cấu hình hỏng → lượt dừng.</item>
/// <item>Map (<see cref="MassUploadMapper"/>), ghi (<see cref="MassUploadTemplateWriter.WriteFiles"/>) vào thư mục TẠM trong thư mục
/// ra; đủ mọi file mới chuyển sang tên thật <c>&lt;shop&gt;_&lt;ngành&gt;_&lt;ngày giờ&gt;_&lt;n&gt;.xlsx</c> (không ghi đè).</item>
/// </list>
/// Huỷ / lỗi ở bất kỳ bước nào: xoá thư mục tạm và mọi file đã chuyển của lượt — KHÔNG để lại file dở (xoá không được thì log đường
/// dẫn, ghi vào ghi chú lượt); lượt (nếu đã tạo) chốt <see cref="ExportBatchState.Cancelled"/> / <see cref="ExportBatchState.Failed"/>,
/// ảnh đã đưa lên Hub vẫn ghi theo lượt để xoá được. Hết giờ chờ HTTP (không phải user huỷ) → <see cref="MassUploadExportException"/>,
/// không bao giờ báo "đã huỷ".
/// </summary>
public sealed class MassUploadExporter
{
    /// <summary>Lần đồng bộ cuối cũ hơn chừng này thì hỏi trước khi xuất (<see cref="ShopeeShopNotReadyKind.Stale"/>).</summary>
    public static readonly TimeSpan StaleSyncAfter = TimeSpan.FromHours(24);

    private readonly UploadStore _store;
    private readonly ImagePrepWorker _worker;
    private readonly Func<IReadOnlyList<long>, CancellationToken, Task<IReadOnlyList<HarvestedItemData>>> _fetch;
    private readonly Func<string, string, int, int, CancellationToken, Task<ExportSource>>? _readSource;
    private readonly Func<DateTimeOffset> _clock;
    private readonly MassUploadExportOptions _opt;
    private readonly Action<string>? _log;
    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<HubImageLinks>>? _hubLinks;
    private readonly Func<IReadOnlyList<(string ShopKey, IReadOnlyList<string> Ids)>, CancellationToken, Task<IReadOnlyDictionary<string, HubImageLinks>>>? _hubLinksBatch;
    private readonly Func<long, IReadOnlyList<string>, CancellationToken, Task<SellerShopBySkuResponse>>? _shopeeExisting;

    /// <param name="hubLinks">(GĐ9) Hỏi link ảnh gốc trên Hub cho (shopKey, các id ảnh) — app thật:
    /// <c>HubClient.GetSourceImageLinksAsync</c>. null = không dùng kho ảnh gốc (mọi ảnh đi đường cũ). Lỗi (mạng, 5xx, Hub trả
    /// sai) → cả lượt đi đường cũ kèm cảnh báo, không bỏ ảnh âm thầm.</param>
    /// <param name="fetch">Lấy dữ liệu Hub theo itemId (app thật: <see cref="HubClient.GetHarvestedByItemsAsync"/>).</param>
    /// <param name="readSource">Đọc nguồn; null = <see cref="ExportSourceReader.ReadAsync"/> (truyền kèm <see cref="MassUploadExportRequest.AllowDuplicateLinks"/>).</param>
    /// <param name="shopeeExisting">(GĐ10) Hỏi Hub các SP của shop Shopee (shop_id, kể cả SP đã mất) có SKU khớp — app thật:
    /// <c>HubClient.GetSellerShopBySkuAsync</c>. null = không chống trùng (chỗ gọi cũ / test). Lỗi → <see cref="ShopeeDuplicateCheckException"/>
    /// (trừ khi user đã chọn xuất tiếp), không bao giờ âm thầm bỏ bước này.</param>
    /// <param name="hubLinksBatch">Gom nhiều <c>(shopKey, ids)</c> trong một lời gọi Hub (<c>POST /api/source-images/links-batch</c>)
    /// khi cùng 1 shop có nhiều biến thể MD5 theo SKU; null = gọi <paramref name="hubLinks"/> theo từng nhóm.</param>
    public MassUploadExporter(UploadStore store, ImagePrepWorker worker,
        Func<IReadOnlyList<long>, CancellationToken, Task<IReadOnlyList<HarvestedItemData>>> fetch,
        Func<string, string, int, int, CancellationToken, Task<ExportSource>>? readSource = null,
        Func<DateTimeOffset>? clock = null, MassUploadExportOptions? options = null, Action<string>? log = null,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<HubImageLinks>>? hubLinks = null,
        Func<long, IReadOnlyList<string>, CancellationToken, Task<SellerShopBySkuResponse>>? shopeeExisting = null,
        Func<IReadOnlyList<(string ShopKey, IReadOnlyList<string> Ids)>, CancellationToken, Task<IReadOnlyDictionary<string, HubImageLinks>>>? hubLinksBatch = null)
    {
        _shopeeExisting = shopeeExisting;
        _hubLinks = hubLinks;
        _hubLinksBatch = hubLinksBatch;
        _log = log;
        _store = store;
        _worker = worker;
        _fetch = fetch;
        _readSource = readSource;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _opt = options ?? new MassUploadExportOptions();
    }

    /// <summary>Thư mục tạm của lượt trong thư mục ra (ẩn khỏi tên file xuất: bắt đầu bằng dấu chấm).</summary>
    public static string StagingDirectory(string outputDirectory, string batchId) =>
        Path.Combine(outputDirectory, ".dang-xuat-" + batchId);

    /// <summary>Câu báo khi hết thời gian chờ HTTP (Hub / mạng) — khác với user bấm Huỷ.</summary>
    public const string TimeoutMessage = "Hub không trả lời (quá thời gian chờ) — kiểm mạng / Hub rồi xuất lại.";

    /// <summary>Câu báo khi Hub hết chỗ lưu ảnh (507 / media-quota-exceeded / disk-low).</summary>
    public const string HubFullMessage = "Hub hết chỗ — xoá ảnh tạm các lượt cũ rồi xuất lại.";

    public async Task<MassUploadExportResult> RunAsync(MassUploadExportRequest req, IProgress<ExportProgress>? progress,
        CancellationToken ct)
    {
        try { return await RunCoreAsync(req, progress, ct).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // HttpClient hết giờ ném TaskCanceledException — KHÔNG phải user huỷ.
            throw new MassUploadExportException(TimeoutMessage, ex);
        }
    }

    private async Task<MassUploadExportResult> RunCoreAsync(MassUploadExportRequest req, IProgress<ExportProgress>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        void Report(ExportStep step, int done, int total, string message) =>
            progress?.Report(new ExportProgress(step, done, total, message));

        // 1. Cấu hình
        Report(ExportStep.Prepare, 0, 0, "Kiểm file mẫu, ảnh bảng size, giá trị mặc định…");
        if (string.IsNullOrWhiteSpace(req.OutputDirectory)) throw new MassUploadExportException("Chưa chọn thư mục xuất file.");
        if (req.TemplatePaths.Count == 0) throw new MassUploadExportException("Chưa chọn file mẫu nào.");
        var (templates, templateErrors) = ExportTemplates.Load(req.TemplatePaths, allowMixedShops: req.IgnoreTemplateShopId);
        if (templateErrors.Count > 0) throw new MassUploadExportException(string.Join(" ", templateErrors));
        if (string.IsNullOrWhiteSpace(req.SizeChartImagePath)) throw new MassUploadExportException("Chưa có ảnh bảng size.");
        SizeChartImage sizeChart;
        try { sizeChart = SizeChartImage.FromFile(req.SizeChartImagePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new MassUploadExportException(ex.Message, ex); }
        MassUploadDefaults defaults;
        try { defaults = req.Defaults.ToMassUploadDefaults(sizeChart.Key); }
        catch (InvalidOperationException ex) { throw new MassUploadExportException(ex.Message, ex); }
        var templateShopId = req.IgnoreTemplateShopId ? null : templates.Select(t => t.Schema.ShopId).FirstOrDefault(id => id.Length > 0);
        if (templateShopId is not null && !req.AllowTemplateShopChange
            && await _store.GetLastTemplateShopIdAsync(req.ShopKey, ct).ConfigureAwait(false) is { } previous
            && !string.Equals(previous, templateShopId, StringComparison.Ordinal))
            throw new TemplateShopChangedException(templateShopId, previous);
        var shopeeShopId = EffectiveShopeeShopId(req, templateShopId);

        // 2. Nguồn
        Report(ExportStep.ReadSource, 0, 0, $"Đọc {Path.GetFileName(req.WorkbookPath)} › {req.Sheet}…");
        ExportSource source;
        if (req.PreloadedSource is { } preloaded) source = preloaded;
        else
        {
            try
            {
                source = _readSource is not null
                    ? await _readSource(req.WorkbookPath, req.Sheet, req.FromRow, req.ToRow, ct).ConfigureAwait(false)
                    : await ExportSourceReader.ReadAsync(req.WorkbookPath, req.Sheet, req.FromRow, req.ToRow, ct,
                        allowDuplicateLinks: req.AllowDuplicateLinks).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new MassUploadExportException($"Không đọc được nguồn: {ex.Message}", ex);
            }
        }
        Report(ExportStep.ReadSource, source.Items.Count, source.Items.Count,
            $"Nguồn: {source.Items.Count} SP, {source.NoItemId.Count} link không có mã SP, {source.DuplicateRows} dòng trùng" +
            $", {source.MissingSku?.Count ?? 0} thiếu SKU, {source.SkuConflicts?.Count ?? 0} trùng SKU.");
        var notices = new List<string>();
        if (source.SkuColumn is null && source.MissingSku is { Count: > 0 })
            notices.Add("Sheet nguồn không có cột SKU (sheet không tiêu đề, không có cột D) — mọi dòng thiếu SKU.");
        if (_shopeeExisting is not null && shopeeShopId.Note is { } shopNote) notices.Add(shopNote);
        if (source.Edit is { } editSheet) notices.AddRange(EditSheetNotices(editSheet, req.Sheet));

        // 2b. Chống trùng (GĐ10): SP nguồn trùng SP trên shop Shopee (Hub, kể cả SP đã mất) hoặc đã có trong sổ SKU đã xuất → bỏ, trừ khi
        // chọn xuất cả.
        var alreadyOnShopee = new List<ExportItemNote>();
        var items = await CheckShopeeExistingAsync(req, shopeeShopId.ShopId, source.Items, alreadyOnShopee, notices, Report, ct)
            .ConfigureAwait(false);

        // 3. Hub
        ct.ThrowIfCancellationRequested();
        Report(ExportStep.FetchHub, 0, items.Count, "Lấy dữ liệu đã cào từ Hub…");
        IReadOnlyList<HarvestedItemData> harvested;
        try { harvested = await _fetch(items.Select(i => i.ItemId).Distinct().ToList(), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException)
        {
            throw new MassUploadExportException($"Không lấy được dữ liệu từ Hub: {ex.Message}", ex);
        }
        var byId = new Dictionary<long, HarvestedItemData>();
        foreach (var h in harvested) byId.TryAdd(h.ItemId, h);
        var notHarvested = items.Where(i => !byId.ContainsKey(i.ItemId))
            .Select(i => new ExportSourceLink(i.ExcelRow, i.Link)).ToList();
        var harvestedRowCount = items.Count - notHarvested.Count;
        Report(ExportStep.FetchHub, harvestedRowCount, items.Count, $"Hub có {harvestedRowCount}/{items.Count} SP, chưa cào {notHarvested.Count}.");

        // 4. Đọc listing + chia theo mẫu
        var skipped = new List<ExportItemNote>();
        var missing = new Dictionary<long, List<ExportSourceRow>>();
        var routed = new List<(ExportSourceRow Row, ShopeeListing Listing, ExportTemplate Template)>();
        foreach (var row in items)
        {
            if (!byId.TryGetValue(row.ItemId, out var data)) continue;
            ShopeeListing listing;
            try { listing = ShopeeListingReader.Read(data.Raw); }
            catch (FormatException ex)
            {
                skipped.Add(new ExportItemNote(row.ExcelRow, row.ItemId, row.Link, $"dữ liệu Hub không đọc được: {ex.Message}"));
                continue;
            }
            if (ExportTemplates.Route(templates, listing.TopCategoryId) is { } template) routed.Add((row, listing, template));
            else
            {
                if (!missing.TryGetValue(listing.TopCategoryId, out var list)) missing[listing.TopCategoryId] = list = [];
                list.Add(row);
            }
        }
        var missingTemplates = missing.OrderBy(m => m.Key).Select(m => new ExportMissingTemplate(m.Key, m.Value)).ToList();
        var basicCount = routed.Count(r => r.Template.Schema.Kind == TemplateKind.Basic);
        if (basicCount > 0)
            notices.Add($"{basicCount} SP vào bản mẫu basic — basic không có cột thuộc tính → SP vào Bản nháp, phải điền thuộc tính trên Shopee.");

        if (routed.Count == 0)
        {
            Report(ExportStep.Done, 0, 0, "Không có SP nào để xuất.");
            return new MassUploadExportResult(req.BatchId, [], 0, source.Items.Count, source.DuplicateRows, notHarvested, source.NoItemId,
                missingTemplates, [], skipped, [], [], 0, notices, false, AlreadyOnShopee: alreadyOnShopee, MissingSku: source.MissingSku,
                SkuConflicts: source.SkuConflicts, SkuWarnings: source.SkuWarnings);
        }

        // 5. Lượt + ảnh
        ct.ThrowIfCancellationRequested();
        await _store.CreateBatchAsync(req.BatchId, req.ShopKey, req.ShopLabel, req.OutputDirectory, CancellationToken.None, templateShopId)
            .ConfigureAwait(false);
        var staging = StagingDirectory(req.OutputDirectory, req.BatchId);
        var moved = new List<string>();
        var ledgerWritten = false;
        var filesRecorded = false;
        var exported = 0;
        try
        {
            var itemKeys = new Dictionary<long, List<string>>();
            foreach (var (_, listing, _) in routed)
                if (!itemKeys.ContainsKey(listing.ItemId)) itemKeys[listing.ItemId] = ImageKeys(listing);

            // Dòng đầu chưa trùng ảnh dùng khoá ảnh gốc của shop (tương thích hoàn toàn với lượt cũ); dòng trùng link
            // (DuplicateIndex > 0) hoặc chia sẻ mã ảnh với dòng trước dùng biến thể shopKey#<SKU> để ra URL và MD5 ảnh riêng.
            var claimedBaseImages = new HashSet<string>(StringComparer.Ordinal);
            var routedScoped = new List<(ExportSourceRow Row, ShopeeListing Listing, ExportTemplate Template, string ScopeKey)>(routed.Count);
            foreach (var (row, listing, template) in routed)
            {
                var keys = itemKeys[listing.ItemId];
                var useVariant = row.DuplicateIndex > 0 || keys.Any(claimedBaseImages.Contains);
                var scopeKey = useVariant ? SourceImageLimits.VariantShopKey(req.ShopKey, row.Sku) : req.ShopKey;
                if (!useVariant) claimedBaseImages.UnionWith(keys);
                routedScoped.Add((row, listing, template, scopeKey));
            }

            // GĐ9: ảnh SP / phân loại có trong kho ảnh gốc Hub → ghi thẳng link Hub (không hạn, không vào hàng chờ, không theo
            // lượt). Hub báo THIẾU: chế độ CDN → đường cũ (tải CDN, đổi MD5, kho tạm theo lượt); chế độ Bỏ SP → coi ảnh đó LỖI, để
            // mapper quyết (ảnh sau lên thay / bỏ cột ảnh phân loại; chỉ bỏ SP khi mapper Skip). Hỏi theo từng lô, mỗi lô thử lại.
            var hasHubLinks = _hubLinksBatch is not null || _hubLinks is not null;
            var hubUrls = new Dictionary<(string ScopeKey, string Id), string>();
            var hubMissing = new HashSet<string>(StringComparer.Ordinal);          // Hub trả lời: chưa có ảnh gốc (chung mọi scope)
            var hubFailed = new HashSet<(string ScopeKey, string Id)>();           // lô Hub lỗi sau mọi lần thử
            var askOrder = new List<string>();
            var askByScope = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var askSeenByScope = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var totalUniqueScopeImages = 0;
            foreach (var (_, listing, _, scopeKey) in routedScoped)
            {
                if (!askSeenByScope.TryGetValue(scopeKey, out var seen))
                {
                    askOrder.Add(scopeKey);
                    askSeenByScope[scopeKey] = seen = new HashSet<string>(StringComparer.Ordinal);
                    askByScope[scopeKey] = [];
                }
                foreach (var k in itemKeys[listing.ItemId])
                {
                    if (!seen.Add(k)) continue;
                    totalUniqueScopeImages++;
                    if (SourceImageLimits.IsValidId(k)) askByScope[scopeKey].Add(k);
                    else hubMissing.Add(k);   // không đúng luật mã ảnh: không hỏi
                }
            }
            var totalAskable = askByScope.Values.Sum(l => l.Count);
            if (hasHubLinks && totalUniqueScopeImages > 0)
            {
                Report(ExportStep.Images, 0, totalUniqueScopeImages, $"Hỏi Hub link {totalAskable} ảnh gốc…");
                string? lastError = null;
                var perCallLimit = Math.Max(1, _opt.HubLinksBatchSize);
                if (_hubLinksBatch is not null && askOrder.Count > 1)
                {
                    var subGroups = new List<(string ScopeKey, string[] Ids)>();
                    foreach (var scopeKey in askOrder)
                        foreach (var lot in askByScope[scopeKey].Chunk(perCallLimit))
                            subGroups.Add((scopeKey, lot));
                    var idx = 0;
                    while (idx < subGroups.Count)
                    {
                        var batch = new List<(string ShopKey, IReadOnlyList<string> Ids)>();
                        var count = 0;
                        while (idx < subGroups.Count
                               && batch.Count < SourceImageLimits.MaxBatchGroups
                               && count + subGroups[idx].Ids.Length <= SourceImageLimits.MaxBatchTotalIds)
                        {
                            batch.Add((subGroups[idx].ScopeKey, subGroups[idx].Ids));
                            count += subGroups[idx].Ids.Length;
                            idx++;
                        }
                        var links = await HubLinksBatchWithRetryAsync(batch, ct).ConfigureAwait(false);
                        if (links.Result is not { } got)
                        {
                            foreach (var (scope, ids) in batch)
                                foreach (var id in ids) hubFailed.Add((scope, id));
                            lastError = links.Error;
                            continue;
                        }
                        foreach (var (scope, ids) in batch)
                        {
                            if (!got.TryGetValue(scope, out var scopeLinks))
                            {
                                foreach (var id in ids) hubFailed.Add((scope, id));
                                continue;
                            }
                            foreach (var id in ids)
                                if (scopeLinks.Urls.TryGetValue(id, out var url) && !string.IsNullOrWhiteSpace(url))
                                    hubUrls[(scope, id)] = url;
                                else hubMissing.Add(id);
                        }
                    }
                }
                else
                {
                    foreach (var scopeKey in askOrder)
                    {
                        foreach (var lot in askByScope[scopeKey].Chunk(perCallLimit))
                        {
                            var links = _hubLinks is not null
                                ? await HubLinksWithRetryAsync(scopeKey, lot, ct).ConfigureAwait(false)
                                : await HubLinksSingleFromBatchWithRetryAsync(scopeKey, lot, ct).ConfigureAwait(false);
                            if (links.Result is not { } got)
                            {
                                foreach (var id in lot) hubFailed.Add((scopeKey, id));
                                lastError = links.Error;
                                continue;
                            }
                            foreach (var id in lot)
                                if (got.Urls.TryGetValue(id, out var url) && !string.IsNullOrWhiteSpace(url))
                                    hubUrls[(scopeKey, id)] = url;
                                else hubMissing.Add(id);
                        }
                    }
                }
                if (hubFailed.Count > 0)
                {
                    _log?.Invoke($"[xuất] lượt {req.BatchId}: Hub lỗi khi lấy link {hubFailed.Count} ảnh ({lastError})");
                    if (req.MissingHubImages == MissingHubImagePolicy.SkipProduct)
                        throw new MassUploadExportException(
                            $"Hub lỗi khi lấy link ảnh ({lastError}) — không tải CDN vì đang chọn Bỏ SP. Xuất lại sau.");
                    notices.Add($"Hub lỗi khi lấy link {hubFailed.Count} ảnh gốc ({lastError}) — các ảnh này tải từ CDN như cũ.");
                }
            }
            var skipMissing = hasHubLinks && req.MissingHubImages == MissingHubImagePolicy.SkipProduct;
            var needed = new HashSet<(string ScopeKey, string Key)> { (req.ShopKey, sizeChart.Key) };
            var cdnPairs = new HashSet<(string ScopeKey, string Key)>();
            await _store.EnqueueSizeChartForBatchAsync(req.BatchId, req.ShopKey, sizeChart, ct).ConfigureAwait(false);
            foreach (var (_, listing, _, scopeKey) in routedScoped)
            {
                var fromCdn = itemKeys[listing.ItemId]
                    .Where(k => !hubUrls.ContainsKey((scopeKey, k)) && !(skipMissing && hubMissing.Contains(k))).ToList();
                if (fromCdn.Count == 0) continue;
                foreach (var k in fromCdn)
                {
                    cdnPairs.Add((scopeKey, k));
                    needed.Add((scopeKey, k));
                }
                await _store.EnqueueForBatchAsync(req.BatchId, scopeKey, listing.ItemId, fromCdn, ct).ConfigureAwait(false);
            }
            _worker.Start();
            _worker.Nudge();
            var (waited, timedOut) = await WaitImagesAsync(needed, Report, ct).ConfigureAwait(false);
            var failedImages = needed.Count(p => waited(p.ScopeKey, p.Key).State == ImageReadiness.Failed);
            // Hết giờ chờ: ảnh còn chờ coi như lỗi → mapper bỏ ảnh đó (luật bỏ SP thiếu ảnh của mapper giữ nguyên).
            var dropped = timedOut
                ? needed.Where(p => waited(p.ScopeKey, p.Key).State == ImageReadiness.Pending).ToHashSet()
                : [];
            var minutes = _opt.ImageWaitIdleLimit.TotalMinutes.ToString("0.#", CultureInfo.InvariantCulture);

            // 6. Map
            var imageSkipped = new List<ExportItemNote>();
            var warnings = new List<ExportItemNote>();
            var needsFix = new List<ExportItemNote>();
            var itemNotes = new List<ExportItemNote>();
            var cdnItems = new List<ExportItemNote>();
            var groups = new Dictionary<ExportTemplate, List<MassUploadProduct>>();
            var exportedRows = new List<(string Sku, long ItemId)>();
            var notices2 = new List<string>();
            // GĐ8d: dữ liệu sửa từ Excel nguồn. Đếm trên SP ĐÃ vào file (SP bị bỏ ở mapper không tính).
            var editNotes = new List<ExportItemNote>();
            int editProducts = 0, editName = 0, editDescription = 0, editPrice = 0, editAll = 0, editEmptySell = 0;
            if (dropped.Count > 0)
            {
                notices2.Add($"{dropped.Count} ảnh chưa xong sau {minutes} phút chờ — đã bỏ (bấm \"Làm lại ảnh lỗi\" / xuất lại để thử lại).");
                _log?.Invoke($"[xuất] lượt {req.BatchId}: {dropped.Count} ảnh chưa xong sau {minutes} phút — bỏ");
            }
            // Ảnh THỰC SỰ có trong file (khử trùng theo (scopeKey, ảnh)): đếm Hub / CDN và tính hạn lượt trên đúng tập này.
            var usedCdnPairs = new HashSet<(string ScopeKey, string Key)>();
            var usedHubPairs = new HashSet<(string ScopeKey, string Key)>();
            foreach (var (row, listing, template, scopeKey) in routedScoped)
            {
                Func<string, ImageResolution> resolve = k =>
                    string.Equals(k, sizeChart.Key, StringComparison.Ordinal) ? waited(req.ShopKey, k)
                    : hubUrls.TryGetValue((scopeKey, k), out var hubUrl) ? ImageResolution.Ready(hubUrl)
                    : skipMissing && hubMissing.Contains(k) ? ImageResolution.Failed("chưa có trên Hub (đang chọn Bỏ SP — không tải CDN)")
                    : dropped.Contains((scopeKey, k)) ? ImageResolution.Failed($"chưa xong sau {minutes} phút chờ — bỏ")
                    : waited(scopeKey, k);
                if (dropped.Count > 0 && itemKeys[listing.ItemId].Count(k => dropped.Contains((scopeKey, k))) is var n && n > 0)
                    warnings.Add(new ExportItemNote(row.ExcelRow, row.ItemId, row.Link, $"{n} ảnh chưa xong, đã bỏ"));
                var editWarnings = new List<string>();
                var editUse = default(ExportEditUse);
                var mapListing = row.Edit is { } edit
                    ? ExportEdits.Apply(listing, edit, MassUploadLimits.Default, editWarnings, out editUse)
                    : listing;
                var r = MassUploadMapper.Map(mapListing, defaults, template.Schema, resolve, parentSku: row.Sku,
                    dropOutOfStock: req.DropOutOfStock);
                if (r is MassUploadSkip skip)
                {
                    // Tên / mô tả đã bị thay bằng chữ từ Excel mà quá ngắn: nói rõ sửa ở cột nào, dòng nào.
                    var reason = editUse.Name && skip.Reason.StartsWith("tên SP dưới", StringComparison.Ordinal)
                        ? $"tên lấy từ cột \"{ExportEdits.NameHeader}\" ở dòng {row.ExcelRow} của file nguồn — {skip.Reason}"
                        : editUse.Description && skip.Reason.StartsWith("mô tả dưới", StringComparison.Ordinal)
                            ? $"mô tả lấy từ cột \"{ExportEdits.DescriptionHeader}\" ở dòng {row.ExcelRow} của file nguồn — {skip.Reason}"
                            : skip.Reason;
                    var note = new ExportItemNote(row.ExcelRow, row.ItemId, row.Link, reason);
                    (reason.Contains("ảnh", StringComparison.OrdinalIgnoreCase) ? imageSkipped : skipped).Add(note);
                    continue;
                }
                var product = (MassUploadProduct)r;
                if (source.Edit is not null)
                {
                    editProducts++;
                    if (editUse.Name) editName++;
                    if (editUse.Description) editDescription++;
                    if (editUse.Price) editPrice++;
                    if (editUse is { Name: true, Description: true, Price: true }) editAll++;
                    // Ô giá bán rỗng = không sửa giá (không phải lỗi): chỉ đếm, báo MỘT dòng cho cả lượt.
                    if (source.Edit.HasSell && row.Edit is { Price: null, PriceProblem: null }) editEmptySell++;
                    foreach (var w in editWarnings) editNotes.Add(new ExportItemNote(row.ExcelRow, row.ItemId, row.Link, w));
                }
                foreach (var w in product.Warnings) warnings.Add(new ExportItemNote(row.ExcelRow, row.ItemId, row.Link, w));
                foreach (var note in product.Notes ?? []) itemNotes.Add(new ExportItemNote(row.ExcelRow, row.ItemId, row.Link, note));
                if (product.NeedsFix)
                    needsFix.Add(new ExportItemNote(row.ExcelRow, row.ItemId, row.Link, string.Join("; ", product.NeedsFixReasons)));
                if (!groups.TryGetValue(template, out var list)) groups[template] = list = [];
                list.Add(product);
                exportedRows.Add((row.Sku, row.ItemId));
                var inFile = product.Rows.SelectMany(x => x.Values).Select(c => c.Text).ToHashSet(StringComparer.Ordinal);
                var itemCdn = itemKeys[listing.ItemId]
                    .Where(k => cdnPairs.Contains((scopeKey, k)) && resolve(k).Url is { } u && inFile.Contains(u)).ToList();
                foreach (var k in itemCdn) usedCdnPairs.Add((scopeKey, k));
                foreach (var k in itemKeys[listing.ItemId])
                    if (hubUrls.TryGetValue((scopeKey, k), out var u) && inFile.Contains(u)) usedHubPairs.Add((scopeKey, k));
                if (itemCdn.Count > 0)
                    cdnItems.Add(new ExportItemNote(row.ExcelRow, row.ItemId, row.Link,
                        !hasHubLinks ? $"{itemCdn.Count} ảnh tải từ CDN"
                        : itemCdn.Any(k => hubFailed.Contains((scopeKey, k))) ? $"{itemCdn.Count} ảnh tải từ CDN (Hub lỗi / chưa có trên Hub)"
                        : $"{itemCdn.Count} ảnh tải từ CDN (chưa có trên Hub)"));
            }
            notices.AddRange(notices2);
            if (editEmptySell > 0) notices.Add($"{editEmptySell} SP để trống giá bán → dùng giá cào.");
            // Hạn thật của lượt: CHỈ ảnh đi đường cũ (kho tạm) mà file trỏ tới. Link kho ảnh gốc Hub không hạn. Ảnh bảng size luôn
            // đi kho tạm: có ảnh SP đường cũ thì gộp vào hạn lượt; lượt toàn link Hub thì hạn lượt = null, chỉ báo hạn bảng size.
            var sizeChartExpiresAt = await _store.GetEarliestExpiryAsync(req.ShopKey, [sizeChart.Key], CancellationToken.None)
                .ConfigureAwait(false);
            var productExpiresAt = usedCdnPairs.Count == 0 ? null
                : await _store.GetEarliestExpiryAsync(usedCdnPairs, CancellationToken.None).ConfigureAwait(false);
            DateTimeOffset? expiresAt = productExpiresAt is not { } pe ? null
                : sizeChartExpiresAt is { } se && se < pe ? se : pe;
            var usedCdn = usedCdnPairs.Count;
            var usedHub = usedHubPairs.Count;
            if (hasHubLinks && cdnItems.Count > 0)
                notices.Add($"{cdnItems.Count} SP có ảnh chưa có trên Hub → tải từ CDN (kho tạm, có hạn).");

            // 7. Ghi vào thư mục tạm, đủ hết mới chuyển ra
            var stamp = _clock().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var shopName = SafeFileName(req.ShopLabel, req.ShopKey);
            var written = new List<(string Staged, string Final)>();
            var total = groups.Values.Sum(g => g.Count);
            var done = 0;
            Report(ExportStep.Write, 0, total, "Ghi file…");
            foreach (var (template, products) in groups.OrderBy(g => g.Key.GroupName, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(staging);
                var prefix = $"{shopName}_{template.GroupName}_{stamp}";
                var files = await Task.Run(() => MassUploadTemplateWriter.WriteFiles(template.Path, template.Schema, products, staging,
                    prefix), CancellationToken.None).ConfigureAwait(false);
                for (var i = 0; i < files.Count; i++)
                    written.Add((files[i].Path,
                        Path.Combine(req.OutputDirectory, $"{prefix}_{(i + 1).ToString(CultureInfo.InvariantCulture)}.xlsx")));
                done += products.Count;
                Report(ExportStep.Write, done, total, $"Đã ghi {done}/{total} SP ({written.Count} file).");
            }
            ct.ThrowIfCancellationRequested();
            foreach (var (_, final) in written)
                if (File.Exists(final)) throw new MassUploadExportException($"Đã có file {final} — không ghi đè.");
            // GĐ10: sổ SKU đã xuất ghi TRƯỚC khi file ra khỏi thư mục tạm. Sổ chặn VĨNH VIỄN nên không được có file mà sổ không có dòng nào
            // (đẩy file lên Shopee rồi xuất lại = đăng trùng). Ghi sổ lỗi → cả lượt lỗi (file chưa ra, xoá thư mục tạm). Các bước sau (move,
            // chốt done, huỷ…) lỗi → nhánh catch xoá file VÀ các dòng sổ của lượt.
            if (_shopeeExisting is not null)
            {
                ledgerWritten = true;   // đặt TRƯỚC: ghi dở (giao dịch lỗi giữa chừng) cũng được dọn ở catch
                try
                {
                    await _store.RecordExportedSkusAsync(req.ShopKey, shopeeShopId.ShopId, req.BatchId, exportedRows, _clock(), CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException)
                {
                    throw new MassUploadExportException(
                        $"Không ghi được sổ SKU đã xuất (upload.db): {ex.Message} — không xuất file (sổ chặn xuất lại, không được thiếu dòng).", ex);
                }
            }
            foreach (var (staged, final) in written)
            {
                File.Move(staged, final, overwrite: false);
                moved.Add(final);
            }
            // v7: ghi đường dẫn file của lượt (để lần "xuất lại" sau xoá được file cũ). Lỗi ghi không làm hỏng lượt (chỉ mất khả năng xoá tự động).
            filesRecorded = true;   // đặt TRƯỚC: ghi dở cũng được dọn ở catch
            try { await _store.RecordExportFilesAsync(req.BatchId, moved, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException)
            {
                _log?.Invoke($"[xuất] lượt {req.BatchId}: không ghi được danh sách file vào upload.db ({ex.Message}) — xoá tay file cũ khi xuất lại");
            }
            if (!TryDeleteDirectory(staging))
                _log?.Invoke($"[xuất] không xoá được thư mục tạm (đã rỗng) {staging} — hãy xoá tay");
            exported = total;
            await _store.FinishBatchAsync(req.BatchId, ExportBatchState.Done, exported, moved.Count, null, CancellationToken.None, expiresAt,
                    sizeChartExpiresAt, usedHub, usedCdn)
                .ConfigureAwait(false);
            Report(ExportStep.Done, total, total, $"Xong: {exported} SP, {moved.Count} file.");
            return new MassUploadExportResult(req.BatchId, moved.ToList(), exported, source.Items.Count, source.DuplicateRows, notHarvested,
                source.NoItemId, missingTemplates, imageSkipped, skipped, warnings, needsFix, failedImages, notices, true, expiresAt,
                dropped.Count, itemNotes, usedHub, usedCdn, cdnItems, sizeChartExpiresAt, alreadyOnShopee, source.MissingSku, source.SkuConflicts,
                source.SkuWarnings, source.Edit is null ? null : new ExportEditReport(editProducts, editName, editDescription, editPrice, editAll),
                source.Edit is null ? null : editNotes);
        }
        catch (Exception ex)
        {
            // Không để lại file dở: bỏ thư mục tạm + mọi file của lượt đã chuyển ra.
            var leftovers = moved.Where(f => !TryDeleteFile(f)).ToList();
            if (!TryDeleteDirectory(staging)) leftovers.Add(staging);
            var leftoverNote = leftovers.Count == 0 ? ""
                : " Không xoá được: " + string.Join(", ", leftovers) + " — hãy xoá tay (file này trỏ ảnh không còn được giữ).";
            if (leftovers.Count > 0) _log?.Invoke($"[xuất] lượt {req.BatchId}:{leftoverNote}");
            // Sổ SKU đã xuất của lượt: file đã bị xoá thì sổ không được còn dòng nào (sổ chặn vĩnh viễn). Xoá không được → báo rõ.
            if (ledgerWritten)
            {
                try { await _store.DeleteExportedSkusOfBatchAsync(req.BatchId, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception delEx)
                {
                    leftoverNote += $" Không xoá được sổ SKU đã xuất của lượt ({delEx.Message}) — bấm \"Lượt này không đẩy lên Shopee\" ở lượt {req.BatchId}.";
                    _log?.Invoke($"[xuất] lượt {req.BatchId}: không xoá được sổ SKU đã xuất: {delEx.Message}");
                }
            }
            if (filesRecorded)
            {
                try { await _store.DeleteExportFilesOfBatchAsync(req.BatchId, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception delEx) { _log?.Invoke($"[xuất] lượt {req.BatchId}: không xoá được danh sách file của lượt: {delEx.Message}"); }
            }
            var cancelled = ex is OperationCanceledException && ct.IsCancellationRequested;
            try
            {
                await _store.FinishBatchAsync(req.BatchId, cancelled ? ExportBatchState.Cancelled : ExportBatchState.Failed, 0, 0,
                    (cancelled ? "đã huỷ" : ex.Message) + leftoverNote, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception) { /* sổ lỗi không được che lỗi gốc */ }
            if (ex is MassUploadExportException && leftoverNote.Length > 0) throw new MassUploadExportException(ex.Message + leftoverNote, ex);
            if (ex is IOException or UnauthorizedAccessException or InvalidOperationException && ex is not MassUploadExportException)
                throw new MassUploadExportException($"Ghi file lỗi: {ex.Message}{leftoverNote}", ex);
            throw;
        }
    }

    /// <summary>(GĐ8d) Cảnh báo MỘT lần cho cả lượt về cột sửa thiếu ở sheet nguồn (phần đó dùng dữ liệu cào).</summary>
    internal static List<string> EditSheetNotices(ExportEditSheet sheet, string sheetName)
    {
        var notices = new List<string>();
        if (!sheet.HasHeaderRow)
        {
            notices.Add($"Sheet \"{sheetName}\" không có dòng tiêu đề → không đọc được dữ liệu đã sửa; tên, mô tả, giá đều dùng dữ liệu cào.");
            return notices;
        }
        var missing = new List<string>();
        if (!sheet.HasName) missing.Add($"\"{ExportEdits.NameHeader}\" (tên)");
        if (!sheet.HasDescription) missing.Add($"\"{ExportEdits.DescriptionHeader}\" (mô tả)");
        if (!sheet.HasSell) missing.Add($"\"{ExportEdits.SellHeader}…\" (giá)");
        if (missing.Count > 0)
            notices.Add($"Sheet \"{sheetName}\" thiếu cột {string.Join(", ", missing)} → phần đó dùng dữ liệu cào.");
        if (sheet.HasSell && !sheet.HasOriginal)
            notices.Add($"Sheet \"{sheetName}\" không có cột \"{ExportEdits.OriginalHeader}\" → mọi phân loại lấy đúng giá bán (không giữ chênh lệch giữa các phân loại).");
        return notices;
    }

    /// <summary>(GĐ10) shop_id Shopee dùng để chống trùng: shop đang gắn; chưa gắn thì ô D2 của file mẫu (kèm ghi chú), TRỪ KHI
    /// <see cref="MassUploadExportRequest.IgnoreTemplateShopId"/> = true (mẫu chung: TUYỆT ĐỐI không dùng D2 của mẫu làm shop_id).
    /// D2 khác shop đang gắn → <see cref="TemplateShopeeShopMismatchException"/> (trừ khi user đã xác nhận hoặc mẫu chung).</summary>
    private static (long? ShopId, string? Note) EffectiveShopeeShopId(MassUploadExportRequest req, string? templateShopId)
    {
        if (req.IgnoreTemplateShopId)
            return req.ShopeeShopId is { } onlyLinked && onlyLinked > 0 ? (onlyLinked, null) : (null, null);
        long? d2 = long.TryParse(templateShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
        if (req.ShopeeShopId is { } linked && linked > 0)
        {
            if (d2 is { } t && t != linked && !req.AllowTemplateShopeeShopMismatch)
                throw new TemplateShopeeShopMismatchException(templateShopId!, linked);
            return (linked, d2 is { } t2 && t2 != linked
                ? $"File mẫu của shop_id {t2} (ô D2), khác shop Shopee đang gắn ({linked}) — bạn đã xác nhận xuất; chống trùng theo shop đang gắn."
                : null);
        }
        return d2 is { } id
            ? (id, $"Shop chưa gắn shop Shopee — chống trùng theo shop_id {id} ở ô D2 của file mẫu. Gắn shop_id ở phần cấu hình shop cho chắc.")
            : (null, null);
    }

    /// <summary>Một SP nguồn bị coi là "đã có" và câu giải thích.</summary>
    private sealed record ExistingHit(ExportSourceRow Row, string Text, bool Gone, bool FromLedger,
        IReadOnlyList<ExportedSkuEntry>? LedgerEntries = null);

    /// <summary>
    /// (GĐ10) Tìm các SP nguồn đã có — so SKU trim + không phân biệt hoa thường, trong phạm vi MỘT shop:
    /// <list type="number">
    /// <item>Hub (<c>by-sku</c> theo <paramref name="shopId"/>): hỏi bằng CẢ SKU nguồn LẪN itemId nguồn (bản app cũ ghi SKU sản phẩm = itemId
    /// gốc), khớp một trong hai là "đã có" — KỂ CẢ SP đã mất khỏi các tab đã quét (có thể đang Vi phạm / Đã ẩn) và kể cả khi shop chưa chốt
    /// lượt đồng bộ nào (lượt đầu đứt giữa chừng: SP Hub đã có vẫn là thật).</item>
    /// <item>Sổ SKU đã xuất của máy (<c>exported_sku</c>): SKU / itemId đã ở trong sổ của shop (theo shop_id, hoặc ShopKey của các tài khoản
    /// cùng gắn shop đó) → LUÔN "đã có", không so với lần đồng bộ cuối (file có thể được đẩy SAU lần đồng bộ). Gỡ bằng nút "Lượt này không
    /// đẩy lên Shopee".</item>
    /// </list>
    /// Hub lỗi: <paramref name="throwOnHubError"/> và chưa được phép bỏ qua → <see cref="ShopeeDuplicateCheckException"/>; còn lại trả
    /// <c>HubError</c> và chỉ chặn theo sổ.
    /// </summary>
    private async Task<(List<ExistingHit> Hits, string? HubError, bool HubSynced, DateTimeOffset? LastSync)> FindExistingAsync(
        MassUploadExportRequest req, long? shopId, IReadOnlyList<ExportSourceRow> rows, bool throwOnHubError, CancellationToken ct)
    {
        static string Key(string sku) => sku.Trim().ToUpperInvariant();
        static string Short(DateTimeOffset at) => at.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
        static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

        SellerShopBySkuResponse? existing = null;
        string? hubError = null;
        if (shopId is { } sid)
        {
            try
            {
                existing = await _shopeeExisting!(sid, rows.Select(r => r.Sku).Concat(rows.Select(r => Id(r.ItemId)))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException
                                           || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                hubError = ex is OperationCanceledException ? "quá thời gian chờ" : ex.Message;
                _log?.Invoke($"[xuất] lượt {req.BatchId}: Hub lỗi khi chống trùng shop {sid} ({hubError})");
                if (throwOnHubError && !req.ExportExistingOnShopee && !req.SkipShopeeCheckOnHubError)
                    throw new ShopeeDuplicateCheckException(hubError, ex);
            }
        }
        var onHub = new Dictionary<string, List<SellerShopProduct>>(StringComparer.Ordinal);
        foreach (var p in existing?.Items ?? [])
            if (!string.IsNullOrWhiteSpace(p.ParentSku))
            {
                if (!onHub.TryGetValue(Key(p.ParentSku), out var list)) onHub[Key(p.ParentSku)] = list = [];
                list.Add(p);
            }

        IReadOnlyList<ExportedSkuEntry> ledgerRows;
        try
        {
            var shopKeys = (req.ShopKeysOfShopeeShop ?? []).Append(req.ShopKey).Distinct(StringComparer.Ordinal).ToList();
            // Khi cho phép xuất nhiều dòng trùng link: tra sổ theo SKU (kèm SKU số kiểu cũ itemId.ToString()) chứ KHÔNG theo
            // item_id_goc của SKU khác — tránh chặn nhầm dòng trùng link thứ 2/3 khi dòng đầu đã xuất ở lượt trước.
            ledgerRows = req.AllowDuplicateLinks
                ? await _store.FindExportedAsync(shopKeys, shopId,
                    rows.Select(r => r.Sku).Concat(rows.Select(r => Id(r.ItemId))), [], ct).ConfigureAwait(false)
                : await _store.FindExportedAsync(shopKeys, shopId, rows.Select(r => r.Sku), rows.Select(r => r.ItemId), ct)
                    .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException)
        {
            throw new MassUploadExportException($"Không đọc được sổ SKU đã xuất (upload.db): {ex.Message}", ex);
        }
        var ledgerBySku = new Dictionary<string, List<ExportedSkuEntry>>(StringComparer.Ordinal);
        var ledgerById = new Dictionary<long, List<ExportedSkuEntry>>();
        foreach (var e in ledgerRows)
        {
            if (!ledgerBySku.TryGetValue(Key(e.Sku), out var bySkuList)) ledgerBySku[Key(e.Sku)] = bySkuList = [];
            bySkuList.Add(e);
            if (!ledgerById.TryGetValue(e.ItemId, out var byIdList)) ledgerById[e.ItemId] = byIdList = [];
            byIdList.Add(e);
        }

        var hits = new List<ExistingHit>();
        foreach (var row in rows)
        {
            var bySku = onHub.TryGetValue(Key(row.Sku), out var a) ? a : [];
            var byOldId = onHub.TryGetValue(Key(Id(row.ItemId)), out var b) ? b : [];
            var products = bySku.Concat(byOldId).DistinctBy(p => p.ItemId).ToList();
            if (products.Count > 0)
            {
                var active = products.Where(p => p.GoneAt is null).ToList();
                var more = products.Count > 1 ? $" ({products.Count} SP cùng SKU trên shop)" : "";
                var how = bySku.Count == 0 ? $" — khớp theo itemId gốc {row.ItemId} (SP xuất bằng bản app cũ)" : "";
                if (active.Count > 0)
                {
                    var p = active[0];
                    hits.Add(new ExistingHit(row,
                        $"đã có trên Shopee: SKU {row.Sku}, id {p.ItemId}, trạng thái {p.Status}, đồng bộ lúc {Short(p.SyncedAt)}{more}{how}", false, false));
                }
                else
                {
                    var p = products[0];
                    hits.Add(new ExistingHit(row,
                        $"đã có trên Shopee nhưng không còn ở các tab đã quét (có thể đang Vi phạm/Đã ẩn hoặc đã xoá): SKU {row.Sku}, id {p.ItemId}, " +
                        $"mất từ {Short(p.GoneAt!.Value)}{more}{how} — nếu chắc SP đã bị xoá: kiểm trên Seller Centre rồi đồng bộ lại; hoặc tick " +
                        "\"Xuất cả SP đã có trên Shopee\" (CẢNH BÁO: sẽ xuất cả mọi SP đã có khác trong dải dòng)", true, false));
                }
                continue;
            }
            // Một SKU có thể nằm ở nhiều lượt: gom MỌI dòng sổ khớp (AllowDuplicateLinks = theo SKU hoặc SKU số kiểu cũ; tắt = cả itemId nguồn), mới nhất trước.
            var extraLedger = req.AllowDuplicateLinks
                ? (ledgerBySku.TryGetValue(Key(Id(row.ItemId)), out var legacyMatches) ? legacyMatches : [])
                : (ledgerById.TryGetValue(row.ItemId, out var idMatches) ? idMatches : []);
            var matches = (ledgerBySku.TryGetValue(Key(row.Sku), out var skuMatches) ? skuMatches : [])
                .Concat(extraLedger)
                .DistinctBy(m => (m.BatchId, Key(m.Sku))).OrderByDescending(m => m.ExportedAt).ThenBy(m => m.BatchId, StringComparer.Ordinal).ToList();
            if (matches.Count > 0)
            {
                var e = matches[0];
                hits.Add(new ExistingHit(row,
                    $"đã xuất ở lượt {e.BatchId} lúc {Short(e.ExportedAt)}, chưa thấy trên Shopee (SKU {row.Sku}) — đồng bộ lại nếu đã đẩy; " +
                    "nếu lượt đó KHÔNG đẩy lên Shopee, bấm \"Lượt này không đẩy lên Shopee\" ở danh sách lượt", false, true, matches));
            }
        }
        return (hits, hubError, existing?.Synced == true, existing?.LastSyncAt);
    }

    /// <summary>(v7) Gom các lượt cũ chặn SP nguồn (mọi dòng sổ khớp, không chỉ dòng đầu của mỗi SP) thành <see cref="LedgerBlockedException"/>.</summary>
    private async Task<LedgerBlockedException> BuildLedgerBlockedAsync(IReadOnlyList<ExistingHit> ledgerHits, CancellationToken ct)
    {
        var blocked = new Dictionary<string, HashSet<ExportSourceRow>>(StringComparer.Ordinal);
        foreach (var h in ledgerHits)
            foreach (var m in h.LedgerEntries ?? [])
            {
                if (!blocked.TryGetValue(m.BatchId, out var rows)) blocked[m.BatchId] = rows = [];
                rows.Add(h.Row);
            }
        IReadOnlyList<ExportBatchInfo> known;
        try
        {
            known = await _store.ListBatchesAsync(int.MaxValue, ct).ConfigureAwait(false);
            var batches = new List<LedgerBlockedBatch>();
            foreach (var (id, rows) in blocked)
            {
                var info = known.FirstOrDefault(b => b.BatchId == id);
                var skus = await _store.CountExportedSkusOfBatchAsync(id, ct).ConfigureAwait(false);
                batches.Add(new LedgerBlockedBatch(id, info?.CreatedAt, info?.ShopLabel ?? "", rows.Count, skus, info?.Files ?? 0, info?.OutputDir));
            }
            return new LedgerBlockedException(batches.OrderByDescending(b => b.CreatedAt ?? DateTimeOffset.MinValue)
                .ThenBy(b => b.BatchId, StringComparer.Ordinal).ToList());
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException)
        {
            throw new MassUploadExportException($"Không đọc được sổ SKU đã xuất (upload.db): {ex.Message}", ex);
        }
    }

    /// <summary>(GĐ10) Chống trùng của lượt xuất (xem <see cref="FindExistingAsync"/>): bỏ SP đã có (ghi chú từng SP), trừ khi tick "Xuất cả SP
    /// đã có trên Shopee" (vẫn ghi chú). Không có hàm hỏi Hub (chỗ gọi cũ) → không chống trùng gì.</summary>
    private async Task<IReadOnlyList<ExportSourceRow>> CheckShopeeExistingAsync(MassUploadExportRequest req, long? shopId,
        IReadOnlyList<ExportSourceRow> rows, List<ExportItemNote> found, List<string> notices, Action<ExportStep, int, int, string> report,
        CancellationToken ct)
    {
        if (_shopeeExisting is null || rows.Count == 0) return rows;
        // Không dừng hỏi khi đã tick "Xuất cả SP đã có" (user đã nhận rủi ro đăng trùng) hoặc đã xác nhận lượt này.
        var ask = !req.ExportExistingOnShopee && !req.AllowUnsyncedShopee;
        if (shopId is null)
        {
            if (ask)
                throw new ShopeeShopNotReadyException(ShopeeShopNotReadyKind.NotLinked,
                    "Shop chưa gắn shop Shopee (shop_id) và file mẫu không có shop_id — không chống trùng được với SP đã có trên shop (vd SP đăng bằng " +
                    "công cụ khác). Chỉ chặn được theo sổ SKU đã xuất của máy này.");
            notices.Add("Shop chưa gắn shop Shopee (shop_id) và file mẫu không có shop_id — KHÔNG chống trùng được với SP trên Shopee (chỉ theo sổ " +
                        "SKU đã xuất của máy này); bạn đã chọn xuất tiếp.");
        }
        else report(ExportStep.FetchHub, 0, rows.Count, $"Kiểm SP đã có trên shop Shopee {shopId}…");
        var (hits, hubError, synced, lastSync) = await FindExistingAsync(req, shopId, rows, throwOnHubError: true, ct).ConfigureAwait(false);
        if (hubError is not null)
            notices.Add(req.ExportExistingOnShopee
                ? $"Hub lỗi khi kiểm SP đã có trên Shopee ({hubError}) — đang chọn xuất cả SP đã có nên vẫn xuất."
                : $"KHÔNG chống trùng với Hub: Hub lỗi khi kiểm SP đã có trên Shopee ({hubError}), bạn đã chọn xuất tiếp (vẫn bỏ SKU có trong sổ " +
                  "đã xuất của máy này).");
        else if (shopId is { } sid && !synced)
        {
            if (ask)
                throw new ShopeeShopNotReadyException(ShopeeShopNotReadyKind.NeverSynced,
                    $"Shop Shopee {sid} chưa đồng bộ lần nào (Hub chưa chốt lượt đồng bộ đủ) — không chống trùng được với SP đã có trên shop (vd SP " +
                    "đăng bằng công cụ khác). Mở Seller Centre của shop, bấm Đồng bộ trong extension rồi xuất lại.");
            notices.Add($"Shop Shopee {sid} chưa chốt lượt đồng bộ đủ nào — chống trùng chỉ theo SP Hub đang có + sổ SKU đã xuất; bạn đã chọn xuất " +
                        "tiếp. Mở Seller Centre, bấm Đồng bộ trong extension.");
        }
        else if (shopId is { } sid2 && lastSync is { } syncAt && _clock() - syncAt > StaleSyncAfter)
        {
            var age = _clock() - syncAt;
            var ageText = age.TotalHours >= 48 ? $"{(int)age.TotalDays} ngày" : $"{(int)age.TotalHours} giờ";
            if (ask)
                throw new ShopeeShopNotReadyException(ShopeeShopNotReadyKind.Stale,
                    $"Lần đồng bộ cuối của shop Shopee {sid2} cách đây {ageText} (lúc {syncAt.ToLocalTime():dd/MM HH:mm}) — SP đăng thêm sau đó " +
                    "(vd đăng bằng công cụ khác) chưa được thấy, có thể bị xuất trùng.", age);
            notices.Add($"Lần đồng bộ cuối của shop Shopee {sid2} cách đây {ageText} — chống trùng theo dữ liệu cũ; bạn đã chọn xuất tiếp.");
        }
        // (v7) SP chỉ bị sổ chặn (không thấy trên Shopee qua Hub): dừng hỏi user có "xuất lại" không — chưa tạo lượt, chưa ghi gì.
        if (!req.ExportExistingOnShopee && !req.ReplaceLedgerBatches && hits.Any(h => h.FromLedger))
            throw await BuildLedgerBlockedAsync(hits.Where(h => h.FromLedger).ToList(), ct).ConfigureAwait(false);
        var hitRows = new HashSet<ExportSourceRow>(hits.Select(h => h.Row));
        foreach (var h in hits)
            found.Add(new ExportItemNote(h.Row.ExcelRow, h.Row.ItemId, h.Row.Link,
                h.Text + (req.ExportExistingOnShopee ? " — vẫn xuất (đã chọn xuất cả)" : "")));
        var keep = req.ExportExistingOnShopee ? rows : rows.Where(r => !hitRows.Contains(r)).ToList();
        var last = lastSync is { } at ? at.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) : "chưa có";
        var hubCount = hits.Count(h => !h.FromLedger);
        var goneCount = hits.Count(h => h.Gone);
        var ledgerCount = hits.Count(h => h.FromLedger);
        notices.Add($"Chống trùng (shop Shopee {(shopId is { } x ? x.ToString(CultureInfo.InvariantCulture) : "chưa gắn")}, đồng bộ lần cuối {last}): " +
                    $"{hubCount} SP đã có trên Shopee" + (goneCount > 0 ? $" ({goneCount} không còn ở các tab đã quét)" : "") +
                    (ledgerCount > 0 ? $", {ledgerCount} SP đã xuất trước đó chưa thấy trên Shopee" : "") +
                    (req.ExportExistingOnShopee ? " — vẫn xuất (đã chọn xuất cả)." : " — đã bỏ."));
        return keep;
    }

    /// <summary>(GĐ10) Xem trước việc gỡ sổ của lượt <paramref name="batchId"/> (không xoá gì): hỏi Hub các SKU / itemId gốc của lượt xem cái nào đã có trên
    /// shop, đếm SKU còn nằm ở lượt khác, và cho biết shop đã đồng bộ SAU khi xuất lượt chưa. <paramref name="shopeeShopId"/> null → lấy shop_id ghi
    /// trong sổ của lượt (nếu có). <paramref name="shopKeys"/> = ShopKey của mọi tài khoản cùng shop (tra sổ lượt khác). Hub lỗi → <c>HubError</c>.</summary>
    public async Task<UnblockPreview> PreviewUnblockBatchAsync(string batchId, long? shopeeShopId, IReadOnlyList<string> shopKeys, CancellationToken ct)
    {
        static string Key(string sku) => sku.Trim().ToUpperInvariant();
        var rows = await _store.ListExportedSkusOfBatchAsync(batchId, ct).ConfigureAwait(false);
        var batch = (await _store.ListBatchesAsync(int.MaxValue, ct).ConfigureAwait(false)).FirstOrDefault(b => b.BatchId == batchId);
        var created = batch?.CreatedAt;
        var shopId = shopeeShopId ?? rows.Select(r => r.ShopeeShopId).FirstOrDefault(x => x is not null);
        var keys = shopKeys.Append(batch?.ShopKey ?? "").Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).ToList();

        // Còn nằm ở lượt khác? (so theo SKU + SKU số kiểu cũ; không so chéo item_id_goc giữa các SKU khác nhau)
        var others = await _store.FindExportedAsync(keys, shopId,
            rows.Select(r => r.Sku).Concat(rows.Select(r => r.ItemId.ToString(CultureInfo.InvariantCulture))), [], ct).ConfigureAwait(false);
        var otherSkus = others.Where(o => o.BatchId != batchId).Select(o => Key(o.Sku)).ToHashSet(StringComparer.Ordinal);

        // Hub đã thấy?
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? hubError = null;
        DateTimeOffset? lastSync = null;
        var synced = false;
        if (shopId is { } sid && _shopeeExisting is not null && rows.Count > 0)
        {
            try
            {
                var resp = await _shopeeExisting(sid, rows.Select(r => r.Sku).Concat(rows.Select(r => r.ItemId.ToString(CultureInfo.InvariantCulture))).ToList(), ct)
                    .ConfigureAwait(false);
                synced = resp.Synced;
                lastSync = resp.LastSyncAt;
                var onHub = (resp.Items ?? []).Where(p => !string.IsNullOrWhiteSpace(p.ParentSku)).Select(p => Key(p.ParentSku!)).ToHashSet(StringComparer.Ordinal);
                foreach (var r in rows)
                    if (onHub.Contains(Key(r.Sku)) || onHub.Contains(r.ItemId.ToString(CultureInfo.InvariantCulture))) seen.Add(Key(r.Sku));
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException
                                           || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                hubError = ex is OperationCanceledException ? "quá thời gian chờ" : ex.Message;
            }
        }
        var inOthers = rows.Count(r => otherSkus.Contains(Key(r.Sku)) || otherSkus.Contains(r.ItemId.ToString(CultureInfo.InvariantCulture)));
        var unblocked = rows.Count(r => !seen.Contains(Key(r.Sku)) && !otherSkus.Contains(Key(r.Sku)) && !otherSkus.Contains(r.ItemId.ToString(CultureInfo.InvariantCulture)));
        var notSynced = shopId is null || (hubError is null && (!synced || created is { } c && (lastSync is not { } l || l < c)));
        return new UnblockPreview(rows.Count, seen.Count, inOthers, unblocked, lastSync, notSynced, hubError, shopId, created);
    }

    /// <summary>(GĐ10) Đếm trước số SP nguồn sẽ bị coi là "đã có" (Hub + sổ) mà KHÔNG xuất gì — để hỏi lại khi user tick "Xuất cả SP đã có
    /// trên Shopee". Đọc mẫu (lấy D2), đọc nguồn; Hub lỗi → con số chỉ theo sổ, kèm lỗi. Cấu hình sai → <see cref="MassUploadExportException"/>.</summary>
    public async Task<ShopeeExistingPreview> CountExistingOnShopeeAsync(MassUploadExportRequest req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (_shopeeExisting is null) return new ShopeeExistingPreview(0, 0, null);
        string? templateShopId = null;
        if (!req.IgnoreTemplateShopId)
        {
            var (templates, _) = ExportTemplates.Load(req.TemplatePaths);
            templateShopId = templates.Select(t => t.Schema.ShopId).FirstOrDefault(id => id.Length > 0);
        }
        var shop = EffectiveShopeeShopId(req with { AllowTemplateShopeeShopMismatch = true }, templateShopId);
        ExportSource source;
        if (req.PreloadedSource is { } preloaded) source = preloaded;
        else
        {
            try
            {
                source = _readSource is not null
                    ? await _readSource(req.WorkbookPath, req.Sheet, req.FromRow, req.ToRow, ct).ConfigureAwait(false)
                    : await ExportSourceReader.ReadAsync(req.WorkbookPath, req.Sheet, req.FromRow, req.ToRow, ct,
                        allowDuplicateLinks: req.AllowDuplicateLinks).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new MassUploadExportException($"Không đọc được nguồn: {ex.Message}", ex);
            }
        }
        var (hits, hubError, _, _) = await FindExistingAsync(req, shop.ShopId, source.Items, throwOnHubError: false, ct).ConfigureAwait(false);
        return new ShopeeExistingPreview(hits.Count, source.Items.Count, hubError);
    }

    /// <summary>Hỏi link một lô, thử lại theo <see cref="MassUploadExportOptions.HubLinksRetryDelays"/>. Hết lượt thử vẫn lỗi → (null,
    /// lý do). Huỷ của user thì ném.</summary>
    private async Task<(HubImageLinks? Result, string? Error)> HubLinksWithRetryAsync(string shopKey, IReadOnlyList<string> lot,
        CancellationToken ct)
    {
        string? error = null;
        for (var attempt = 0; ; attempt++)
        {
            try { return (await _hubLinks!(shopKey, lot, ct).ConfigureAwait(false), null); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException
                                           or ArgumentException
                                       || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                error = ex is OperationCanceledException ? "quá thời gian chờ" : ex.Message;
            }
            if (attempt >= _opt.HubLinksRetryDelays.Count) return (null, error);
            await Task.Delay(_opt.HubLinksRetryDelays[attempt], ct).ConfigureAwait(false);
        }
    }

    private async Task<(HubImageLinks? Result, string? Error)> HubLinksSingleFromBatchWithRetryAsync(string shopKey, IReadOnlyList<string> lot,
        CancellationToken ct)
    {
        var (res, err) = await HubLinksBatchWithRetryAsync([(shopKey, lot)], ct).ConfigureAwait(false);
        return res is not null && res.TryGetValue(shopKey, out var got) ? (got, null) : (null, err ?? "không có nhóm trả về");
    }

    private async Task<(IReadOnlyDictionary<string, HubImageLinks>? Result, string? Error)> HubLinksBatchWithRetryAsync(
        IReadOnlyList<(string ShopKey, IReadOnlyList<string> Ids)> batch, CancellationToken ct)
    {
        string? error = null;
        for (var attempt = 0; ; attempt++)
        {
            try { return (await _hubLinksBatch!(batch, ct).ConfigureAwait(false), null); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException
                                           or ArgumentException
                                       || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                error = ex is OperationCanceledException ? "quá thời gian chờ" : ex.Message;
            }
            if (attempt >= _opt.HubLinksRetryDelays.Count) return (null, error);
            await Task.Delay(_opt.HubLinksRetryDelays[attempt], ct).ConfigureAwait(false);
        }
    }

    /// <summary>Ảnh đưa vào bước đệm cho một SP: ảnh lựa chọn nhóm 1 + tối đa N ảnh SP đầu.</summary>
    private List<string> ImageKeys(ShopeeListing listing)
    {
        var keys = new List<string>();
        if (listing.Tiers.Count > 0)
            keys.AddRange(listing.Tiers[0].Images.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i!));
        keys.AddRange(listing.Images.Take(Math.Max(1, _opt.ProductImagesPerItem)));
        return keys.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Chờ tới khi mọi ảnh cần đều sẵn sàng hoặc lỗi. Lần hỏi đầu đưa lại lên Hub mọi ảnh còn hạn dưới
    /// <see cref="MassUploadExportOptions.ImageMinRemaining"/> (kể cả bảng size). Không thêm ảnh nào xong trong
    /// <see cref="MassUploadExportOptions.ImageWaitIdleLimit"/> → thôi chờ (<c>TimedOut</c> = true). Worker dừng vì cấu hình hỏng, hay Hub
    /// hết chỗ (507 / media-quota-exceeded / disk-low) → <see cref="MassUploadExportException"/>.</summary>
    private async Task<(Func<string, string, ImageResolution> Resolve, bool TimedOut)> WaitImagesAsync(
        IReadOnlyCollection<(string ScopeKey, string Key)> needed, Action<ExportStep, int, int, string> report, CancellationToken ct)
    {
        var byScope = needed.GroupBy(p => p.ScopeKey, StringComparer.Ordinal)
            .Select(g => (ScopeKey: g.Key, Keys: g.Select(x => x.Key).Distinct(StringComparer.Ordinal).ToList())).ToList();
        var first = true;
        var lastDone = -1;
        var idle = System.Diagnostics.Stopwatch.StartNew();
        // Lỗi gần nhất của worker có thể là của lượt TRƯỚC (Hub đã được dọn từ đó): chỉ tính lỗi mới phát sinh trong lượt này
        // (worker dựng chuỗi lỗi mới mỗi lần gặp lỗi → khác tham chiếu).
        var errorAtStart = _worker.LastError;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var minRem = first ? _opt.ImageMinRemaining : TimeSpan.Zero;
            var resolvers = new Dictionary<string, Func<string, ImageResolution>>(byScope.Count, StringComparer.Ordinal);
            foreach (var (scope, keys) in byScope)
                resolvers[scope] = await _store.GetResolverAsync(scope, keys, minRem, ct).ConfigureAwait(false);
            first = false;
            Func<string, string, ImageResolution> resolve = (scope, k) =>
                resolvers.TryGetValue(scope, out var fn) ? fn(k) : ImageResolution.Pending;
            int ready = 0, failed = 0;
            foreach (var (scope, k) in needed)
                switch (resolve(scope, k).State)
                {
                    case ImageReadiness.Ready: ready++; break;
                    case ImageReadiness.Failed: failed++; break;
                }
            var waiting = needed.Count - ready - failed;
            var why = waiting > 0 && _worker.LastError is { } err ? $" — {err}" : "";
            report(ExportStep.Images, ready + failed, needed.Count, $"Ảnh: {ready} sẵn sàng, {failed} lỗi, {waiting} đang làm{why}");
            if (waiting == 0) return (resolve, false);
            if (_worker.HaltReason is { } halt) throw new MassUploadExportException($"Bước đệm ảnh dừng: {halt}");
            if (_worker.LastError is { } last && !ReferenceEquals(last, errorAtStart) && IsHubFull(last)) throw new MassUploadExportException($"{HubFullMessage} ({last})");
            if (ready + failed > lastDone) { lastDone = ready + failed; idle.Restart(); }
            else if (idle.Elapsed >= _opt.ImageWaitIdleLimit) return (resolve, true);
            _worker.Nudge();
            await Task.Delay(_opt.ImagePollInterval, ct).ConfigureAwait(false);
        }
    }

    private static bool IsHubFull(string error) =>
        error.Contains("507", StringComparison.Ordinal) || error.Contains("media-quota-exceeded", StringComparison.Ordinal)
        || error.Contains("disk-low", StringComparison.Ordinal);

    /// <summary>Lúc mở app: lượt <c>failed</c> / <c>cancelled</c> có thư mục ra → xoá thư mục tạm <c>.dang-xuat-&lt;batchId&gt;</c> còn sót
    /// (app tắt / dọn hụt giữa chừng). Trả các câu báo (đã dọn / không dọn được — hãy xoá tay).</summary>
    public static IReadOnlyList<string> CleanupStaleStaging(IEnumerable<ExportBatchInfo> batches)
    {
        var messages = new List<string>();
        foreach (var b in batches)
        {
            if (b.State is not (ExportBatchState.Failed or ExportBatchState.Cancelled) || string.IsNullOrWhiteSpace(b.OutputDir)) continue;
            var dir = StagingDirectory(b.OutputDir, b.BatchId);
            if (!Directory.Exists(dir)) continue;
            messages.Add(TryDeleteDirectory(dir)
                ? $"Đã dọn thư mục tạm còn sót của lượt {b.BatchId}: {dir}"
                : $"Không xoá được thư mục tạm {dir} — hãy xoá tay (file trong đó trỏ ảnh không còn được giữ).");
        }
        return messages;
    }

    /// <summary>Tên shop dùng được trong tên file: bỏ ký tự cấm, khoảng trắng → <c>-</c>, tối đa 40 ký tự; rỗng → mã shop.</summary>
    public static string SafeFileName(string? label, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = (label ?? "").Trim().Select(c => invalid.Contains(c) || c == '_' || char.IsWhiteSpace(c) ? '-' : c).ToArray();
        var s = new string(chars);
        while (s.Contains("--", StringComparison.Ordinal)) s = s.Replace("--", "-", StringComparison.Ordinal);
        s = s.Trim('-', '.');
        if (s.Length > 40) s = s[..40].TrimEnd('-', '.');
        return s.Length == 0 ? fallback : s;
    }

    /// <summary>Xoá file; true = không còn file (đã xoá / vốn không có).</summary>
    private static bool TryDeleteFile(string path)
    {
        try { File.Delete(path); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Xoá thư mục (cả nội dung); true = không còn thư mục.</summary>
    private static bool TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); return true; }
        catch (IOException) { return !Directory.Exists(path); }
        catch (UnauthorizedAccessException) { return !Directory.Exists(path); }
    }
}
