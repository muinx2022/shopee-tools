namespace Shopee.Core.Coordination;

// CHỈ CÓ Ở Shopee.Core của workspace (app Harvest / Product Man) — KHÔNG biên dịch trong Hub, KHÔNG nằm trong bản suite.
// DTO điều phối app cũ (giao việc / khoá việc / sổ hoàn thành / vai trò / search-products) mà Hub ĐÃ GỠ (47b472f).
// Mã chết chờ dọn ở GĐ2b; tách riêng để file dùng chung (Hub link) giữ đúng nội dung phía Hub.

// ── Giao việc (Hub chủ động giao việc cho client) ─────────────────────────────

/// <summary>Vai trò máy = loại việc máy nhận tự động từ Hub. Lưu chuỗi để DTO/JSON gọn.</summary>
public static class MachineRoles
{
    public const string Off = "off";
    public const string Scrape = AssignmentOps.Scrape;
    public const string Import = AssignmentOps.Import;
    public const string Update = AssignmentOps.Update;
    public const string All = "all";

    /// <summary>Op "search" KHÔNG có vai trò tự động — luôn giao TAY (ghim máy) từ bảng điều phối Search.</summary>
    public const string Search = AssignmentOps.Search;

    /// <summary>Vai trò phụ trách op này (rewrite gộp vào nhóm Update).</summary>
    public static string ForOp(string op) => op switch
    {
        AssignmentOps.Scrape => Scrape,
        AssignmentOps.Import => Import,
        AssignmentOps.Update or AssignmentOps.Rewrite => Update,
        _ => op,
    };

    /// <summary>Máy vai trò <paramref name="role"/> có nhận op <paramref name="op"/> không (All nhận hết).</summary>
    public static bool Handles(string role, string op) =>
        role == All || (role != Off && role == ForOp(op));
}

/// <summary>Vai trò đã gán cho 1 máy (Hub lưu; client đọc để biết mình nhận loại việc nào).</summary>
public sealed class MachineRoleInfo
{
    public string MachineId { get; set; } = "";
    public string Role { get; set; } = MachineRoles.Off;
}

/// <summary>Một việc Hub giao: (tài khoản + shop + op) → máy đích hoặc theo vai trò.</summary>
public sealed class Assignment
{
    public string Id { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string ShopId { get; set; } = "";
    public string Sheet { get; set; } = "";
    public string Op { get; set; } = "";                 // xem AssignmentOps: scrape | import | update | rewrite | search
    /// <summary>Ghim cứng vào 1 máy; null = để Hub định tuyến theo vai trò.</summary>
    public string? TargetMachineId { get; set; }
    /// <summary>Dữ liệu kèm theo việc (JSON). Hiện chỉ op "search" dùng: <see cref="SearchJobPayload"/>
    /// (danh sách link của khối + số acc khóa + lane + khu vực). Các op khác để rỗng.</summary>
    public string Payload { get; set; } = "";
    public bool Pinned { get; set; }
    public string Status { get; set; } = AssignmentStatus.Queued;   // xem AssignmentStatus
    /// <summary>Operator đã bỏ khỏi danh sách gián đoạn (hub-side; client không dùng) — ẩn khỏi ▶ Tiếp tục; status giữ nguyên.</summary>
    public bool Dismissed { get; set; }
    public string ClaimedByMachineId { get; set; } = "";
    public string ClaimedByHostname { get; set; } = "";
    public string LastError { get; set; } = "";
    /// <summary>Khoảng dòng Hub đặt cho client chạy (ghi đè cấu hình client lượt này). 0 = dùng cấu hình client.</summary>
    public int StartRow { get; set; }
    public int EndRow { get; set; }
    /// <summary>Tham số chạy Hub đặt cho lượt này (ghi đè cấu hình client). 0 = dùng cấu hình client.</summary>
    public int Processes { get; set; }
    public int FrameSize { get; set; }
    public int ReloadSeconds { get; set; }
    /// <summary>Khoảng nghỉ giữa 2 link của Scrape, tính bằng GIÂY (chỉ op scrape đọc). 0 = dùng cấu hình client
    /// (mặc định 120–240s — xem <see cref="Shopee.Core.Scrape.ScrapeRestWindow"/>). Client CŨ không biết 2 field
    /// này thì bỏ qua an toàn: JSON thừa field → deserialize bỏ qua, và cấu hình máy vẫn quyết định khoảng nghỉ.</summary>
    public int RestMinSec { get; set; }
    public int RestMaxSec { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public string CoordId => $"{AccountId}__{ShopId}__{Op}";
}

public sealed record SetRoleRequest(string MachineId, string Role);
// Processes/FrameSize/ReloadSeconds đặt SAU Payload (không phải "trước Payload") vì các call-site hiện có
// truyền StartRow/EndRow/Payload THEO VỊ TRÍ (Fleet.razor, FleetViewModel, SearchBoardService…) — chèn param
// int vào giữa sẽ nuốt nhầm đối số Payload (string) → vỡ build. Sau Payload thì mọi call-site cũ giữ nguyên.
// RestMinSec/RestMaxSec thêm ở CUỐI (cùng lý do như 3 param trên: mọi call-site cũ truyền positional).
public sealed record CreateAssignmentRequest(
    string AccountId, string ShopId, string Sheet, string Op, string? TargetMachineId, bool Pinned,
    int StartRow = 0, int EndRow = 0, string Payload = "",
    int Processes = 0, int FrameSize = 0, int ReloadSeconds = 0,
    int RestMinSec = 0, int RestMaxSec = 0);

/// <summary>Dữ liệu việc Import Hub giao (ghi vào <see cref="Assignment.Payload"/> cho op "import"):
/// cờ import từ tab "Đã nhận" (Claimed) thay vì danh sách crawl. Payload rỗng = client dùng cấu hình của nó.</summary>
public sealed class ImportJobPayload
{
    public bool FromClaimedTab { get; set; }
}

/// <summary>Dữ liệu việc Search Hub giao cho 1 client: chạy đúng khối link này, khóa tối đa
/// <see cref="AccountsPerClient"/> tài khoản Shopee (qua account-lease) để máy khác không đụng.</summary>
public sealed class SearchJobPayload
{
    public List<string> Links { get; set; } = [];
    public int AccountsPerClient { get; set; }
    public int Lanes { get; set; } = 3;
    public string? Region { get; set; }
    public string? SourceFile { get; set; }
}

// ── Gom kết quả Search về Hub (client đẩy sản phẩm cào được → Hub gộp) ─────────
/// <summary>1 sản phẩm client gửi lên Hub: <see cref="ItemId"/> để dedup (khoá chính), <see cref="Json"/>
/// là toàn bộ ProductResult serialize (Hub CHỈ lưu blob, không cần biết model engine).</summary>
public sealed record SearchProductItem(long ItemId, string Json);
public sealed record SearchProductsPushRequest(string MachineId, string SourceFile, List<SearchProductItem> Products);

// ── Client báo acc Shopee dính captcha/lỗi về Hub (Hub xem + quyết giữ/xóa) ────
/// <summary>Client báo 1 acc Shopee bị captcha/lỗi. Status: "captcha" (vừa dính, đang tự sửa) | "failed"
/// (client không sửa được → Hub quyết). Sửa được thì client gọi clear (gỡ báo).</summary>
public sealed record AccountErrorRequest(
    string AccountId, string MachineId, string Hostname, string Reason, string? CaptchaUrl, string Status);
public sealed class AccountError
{
    public string AccountId { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? CaptchaUrl { get; set; }
    public string Status { get; set; } = "captcha";
    public DateTimeOffset ReportedAt { get; set; }
}
public sealed record ClearAccountErrorRequest(string AccountId);
public sealed record ClaimAssignmentsRequest(string MachineId, string Role, int Max);
public sealed record AssignmentStatusRequest(string Id, string MachineId, string Status, string? Error);
public sealed record CancelAssignmentRequest(string Id);
/// <summary>Operator bấm ▶ Tiếp tục 1 việc đã dừng/huỷ → Hub đưa về 'queued' (giữ nguyên tham số).</summary>
public sealed record ResumeAssignmentRequest(string Id);
/// <summary>Client khởi động lại → xin nhận lại việc đang dở của CHÍNH máy mình (nhả lease chết + việc về 'queued').</summary>
public sealed record ResumeMineRequest(string MachineId);
/// <summary>Kết quả POST /assignments/resume: Error null = tiếp tục OK; ngược lại là lý do từ chối (tiếng Việt).</summary>
public sealed record ResumeAssignmentResponse(string? Error);
/// <summary>Kết quả POST /assignments/resume-mine: số việc máy này được đưa lại về 'queued'.</summary>
public sealed record ResumeMineResponse(int Requeued);
/// <summary>Hub đặt TAY trạng thái sổ hoàn thành cho 1 (shop+op): completed = ✓ xong; stopped = ■ dừng;
/// idle = chưa chạy (XOÁ bản ghi + tiến độ dòng → scrape giao lại + chạy lại từ đầu).</summary>
public sealed record SetLedgerStatusRequest(
    string Key, string AccountId, string ShopId, string Sheet, string Op, string Status);

/// <summary>Client bấm "Cào lại dòng đã bỏ" → Hub bỏ các dòng trong sổ bỏ-qua khỏi vùng phủ + xoá sổ + đưa
/// status về stopped. Mang đủ (AccountId, ShopId, Sheet, Op) như <see cref="SetLedgerStatusRequest"/> dù hub
/// chỉ tra theo <paramref name="Key"/>: giữ 2 request cùng hình dạng để đọc log Hub còn biết là việc nào.
/// <para><paramref name="Rows"/> = sổ dòng bỏ-qua ĐANG CÓ Ở CLIENT: hub union với sổ của mình rồi mới khoét.
/// Thiếu nó thì mọi dòng bỏ TRƯỚC khi hub có cột skipped (không backfill) làm nút thành no-op im lặng —
/// hub trả OK mà không khoét gì, client xoá sổ local, lượt fold sau phủ lại → mất dấu vĩnh viễn.</para></summary>
public sealed record ReopenSkippedRequest(
    string Key, string AccountId, string ShopId, string Sheet, string Op, List<int>? Rows = null);

// ── Request / Response ────────────────────────────────────────────────────────

public sealed record LeaseAcquireRequest(
    string Key, string AccountId, string ShopId, string Sheet, string Op,
    string MachineId, string Hostname, bool Force);

public sealed record LeaseAcquireResponse(bool Granted, string? BlockedByHostname);

public sealed record LeaseHeartbeatRequest(string Key, string MachineId);

public sealed record LeaseReleaseRequest(string Key, string MachineId);

/// <summary>Client ghi "nhà" (home machine) = máy này cho các tk đã được lease cấp (affinity tk↔máy, Scrape).</summary>
public sealed record SetAccountHomeRequest(List<string> AccountIds, string MachineId, string Hostname);
/// <summary>Một dòng "nhà" tk: tk <see cref="AccountId"/> thuộc máy <see cref="MachineId"/>. <see cref="Binding"/>
/// = máy nhà CÒN online (last_seen trong ngưỡng HomeTakeoverAfter) ⇒ máy khác phải tránh; false = tk tự do.</summary>
public sealed record AccountHomeItem(string AccountId, string MachineId, string Hostname, bool Binding);
