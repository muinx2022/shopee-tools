namespace Shopee.Upload.Services;

/// <summary>Mã kết quả của hợp đồng "Mở shop" giữa Product Man và app check đơn (plan 2026-12-01 mục 3). Bốn mã cuối do CLIENT tự đặt khi không
/// có (hoặc không đọc được) kết quả từ server — không bao giờ nằm trên dây.</summary>
public static class MoShopCodes
{
    public const string Ok = "ok";
    public const string OpenedUnverified = "opened-unverified";
    public const string Highlighted = "highlighted";
    public const string AtPicker = "at-picker";
    public const string NotFound = "not-found";
    public const string Ambiguous = "ambiguous";
    public const string WrongShop = "wrong-shop";
    public const string Busy = "busy";
    public const string Flash = "flash";
    public const string Captcha = "captcha";
    public const string NeedLogin = "need-login";
    public const string Cancelled = "cancelled";
    public const string Error = "error";
    public const string BadRequest = "bad-request";

    /// <summary>Client: không nối được tới app check đơn (chưa mở app, hoặc pipe thuộc user khác).</summary>
    public const string NotRunning = "not-running";

    /// <summary>Client: nối được nhưng app check đơn đóng kết nối khi chưa trả kết quả.</summary>
    public const string NoReply = "no-reply";

    /// <summary>Client: dòng trả lời hỏng / quá 8 KB / khác phiên bản.</summary>
    public const string BadReply = "bad-reply";

    /// <summary>Client: quá hạn chờ (query 10 giây, open 20 phút).</summary>
    public const string Timeout = "timeout";
}

/// <summary>Yêu cầu gửi cửa sổ Xem. <paramref name="Op"/> = <see cref="MoShopRequest.QueryOp"/> hoặc <see cref="MoShopRequest.OpenOp"/>.
/// <c>PmAccountId</c> khác null = mở trực tiếp bằng tài khoản Product Man (không cần shop_id / không cần ghép Check Đơn).</summary>
public sealed record MoShopRequest(string Op, long SellerShopId, string? OrdersUsername, string? OrdersName, string? Intent = null, long? PmAccountId = null)
{
    public const string QueryOp = "query";
    public const string OpenOp = "open";

    /// <summary>Giá trị của <see cref="Intent"/>: "Mở shop để xoá" — mở đúng shop rồi chuyển cửa sổ sang danh sách SP đang bán kèm cờ cho extension (xoá SP theo yêu cầu).</summary>
    public const string IntentDeleteProducts = "xoa-sp";

    public static MoShopRequest Query(long sellerShopId, string? ordersUsername, string? ordersName, long? pmAccountId = null) =>
        new(QueryOp, sellerShopId, ordersUsername, ordersName, null, pmAccountId);

    public static MoShopRequest Open(long sellerShopId, string? ordersUsername, string? ordersName, string? intent = null, long? pmAccountId = null) =>
        new(OpenOp, sellerShopId, ordersUsername, ordersName, intent, pmAccountId);
}

/// <summary>Dòng kết quả cuối (hoặc kết quả do client tự dựng — xem <see cref="MoShopCodes"/>). <paramref name="Entry"/> = <c>truc-tiep</c> / <c>subacc</c> / null.</summary>
public sealed record MoShopResult(bool Ok, string Code, string Message, string? Entry = null, string? Account = null,
    bool StopsCheck = false, bool ClosesWindow = false, bool? WindowOpen = null, string? PendingRun = null, bool? Running = null)
{
    public const string EntryDirect = "truc-tiep";
    public const string EntrySubAccount = "subacc";

    /// <summary>Kết quả client tự dựng (không có dòng result nào từ server).</summary>
    public static MoShopResult Local(string code, string message) => new(false, code, message);
}

/// <summary>Client của hợp đồng "Mở shop". Từ GĐ3 bản thật là <see cref="IMoCuaSoXem"/> do shell (Shopee.App) cài, gọi THẲNG trong tiến trình sang module
/// check đơn (không còn named pipe); test tiêm bản giả. Mọi lỗi trả về <see cref="MoShopResult"/> mã client (không ném); chỉ ném
/// <see cref="OperationCanceledException"/> khi người gọi huỷ.</summary>
public interface IMoShopClient
{
    /// <summary>Hỏi app check đơn mở shop này được không (không đổi gì trên máy). Hạn 10 giây.</summary>
    Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default);

    /// <summary>Nhờ app check đơn mở shop. <paramref name="onProgress"/> nhận các dòng tiến độ (gọi từ luồng nền). Hạn 20 phút.
    /// Huỷ / đứt kết nối không dừng việc bên server — cửa sổ là của user.</summary>
    Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default);
}

/// <summary>Bản rỗng (test cũ / module check đơn không dựng được): luôn báo check đơn chưa chạy.</summary>
public sealed class DisabledMoShopClient : IMoCuaSoXem
{
    public static readonly DisabledMoShopClient Instance = new();

    public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) =>
        Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));

    public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) =>
        Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));

    public Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default) => Task.FromResult(false);

    public IReadOnlyList<AutoAccount> ListAccounts() => Array.Empty<AutoAccount>();

    public long? DefaultAccountId => null;

    public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null) =>
        Task.FromResult(new AutoRunResult(false, AutoRunResult.NoCheckOrders));

    public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default) =>
        Task.FromResult(new AutoRunResult(false, AutoRunResult.NoCheckOrders));

    public void CloseListShop() { }

    public bool CoCuaSoListShop => false;

    public event Action? CuaSoListShopDoi { add { } remove { } }
}

/// <summary>Việc tự động Product Man chạy lần lượt từng shop của một tài khoản check đơn (ribbon Product Man → nhóm "Tự động").</summary>
public enum AutoJob
{
    /// <summary>Đồng bộ SP (đọc SP đang bán của shop rồi đẩy lên Hub).</summary>
    Sync,

    /// <summary>Upload file Excel sản phẩm từ thư mục xuất của Product Man lên trang Đăng Hàng Loạt của từng shop.</summary>
    UploadProducts,

    /// <summary>Gắn video vào SP (bản nháp gắn xong được ĐĂNG). Cần máy chủ video của Product Man đang chạy.</summary>
    Video,

    /// <summary>Xoá TOÀN BỘ bản nháp của shop — KHÔNG hoàn tác. Người gọi phải hỏi xác nhận trước.</summary>
    DeleteDrafts,
}

/// <summary>Một shop có yêu cầu xoá SP đang bán đã xác nhận số. <paramref name="OrdersUsername"/> / <paramref name="OrdersName"/> = shop check đơn đã ghép trên Hub (để host tìm tài khoản giữ shop như "Mở shop"); null = không ghép.</summary>
/// <paramref name="RequestId"/> / <paramref name="ConfirmedCount"/> = yêu cầu xoá <c>pending</c> mà việc này nhắm tới (0 = không biết): host nhớ Dừng / số lần lỗi / lùi nhịp THEO yêu cầu (yêu cầu mới hoặc gộp ⇒ requestId mới ⇒ làm lại từ đầu).
public sealed record AutoDeleteLiveTarget(long SellerShopId, string? OrdersUsername, string? OrdersName, string? ShopName, long RequestId = 0, int ConfirmedCount = 0);

/// <summary>Trạng thái trả lời của <see cref="IAutoProductMan.RequestAutoDeleteLive"/>.</summary>
public enum AutoDeleteLiveState
{
    /// <summary>Không có việc tự động nào đang chạy ⇒ đã bắt đầu tự xoá ngay.</summary>
    Started,

    /// <summary>Đang có việc tự động (hoặc cửa sổ xem đang bận) ⇒ đã xếp hàng, tự chạy ngay sau khi nó xong.</summary>
    Queued,

    /// <summary>Không shop nào nhận được (không tìm ra tài khoản check đơn giữ shop / tạm dừng / vừa thử) — không làm gì.</summary>
    Nothing,

    /// <summary>Module check đơn không có (bản giả).</summary>
    Unsupported,
}

/// <summary>Kết quả <see cref="IAutoProductMan.RequestAutoDeleteLive"/>. <paramref name="Message"/> = câu cho người dùng; <paramref name="Accepted"/> = id shop (Product Man) đã nhận vào việc tự xoá.</summary>
/// <paramref name="Blocked"/> = có yêu cầu bị chặn chờ NGƯỜI DÙNG (đã Dừng / quá số lần lỗi) — <paramref name="Message"/> nói rõ cách làm tiếp (Mở shop để xoá tay · Huỷ yêu cầu · Chạy lại tự xoá).
public sealed record AutoDeleteLiveAck(AutoDeleteLiveState State, string Message, IReadOnlyList<long> Accepted, bool Blocked = false)
{
    public static readonly AutoDeleteLiveAck Unsupported = new(AutoDeleteLiveState.Unsupported, AutoRunResult.NoCheckOrders, Array.Empty<long>());
}

/// <summary>Câu trạng thái của việc tự xoá; <paramref name="Finished"/> = lượt tự xoá vừa kết thúc (Product Man đọc lại khối trạng thái yêu cầu xoá).</summary>
public sealed record AutoDeleteLiveStatus(string Text, bool Finished);

/// <summary>Trạng thái một shop trên bảng tiến độ của lượt tự động.</summary>
public enum TrangThaiShopTienDo
{
    /// <summary>Chưa tới lượt trong lần chạy này.</summary>
    ChuaToi,

    /// <summary>Đang làm shop này.</summary>
    DangLam,

    /// <summary>Xong trong lần chạy này.</summary>
    Xong,

    /// <summary>Lỗi thường (không phải Shopee từ chối).</summary>
    Loi,

    /// <summary>Shopee từ chối (429/403). Không tính vào số Xong.</summary>
    TuChoi,

    /// <summary>Đã tới lượt ở một lần chạy trước của vòng đang dở — lần này không chạy lại.</summary>
    DaChayTruoc,
}

/// <summary>
/// Một dòng shop trên bảng tiến độ. <paramref name="Stt"/> tính từ 1. <paramref name="KhoaShop"/> = <c>OrdersBridgeSession.KhoaShop</c>.
/// <paramref name="TrangThaiCu"/> và <paramref name="TomTatCu"/> chỉ nhớ kết quả trước nhịp thử lại (UI không hiện). Null = không có gì để trả lại khi dừng giữa lần thử.
/// <paramref name="TienTrinh"/> = số slot đang làm shop (N &gt; 1); rỗng khi N = 1 hoặc shop không đang làm.
/// </summary>
public sealed record DongTienDoShop(
    int Stt,
    string TenShop,
    string KhoaShop,
    TrangThaiShopTienDo TrangThai,
    string TomTat,
    TrangThaiShopTienDo? TrangThaiCu = null,
    string? TomTatCu = null,
    string TienTrinh = "");

/// <summary>Trạng thái trực tiếp của một tiến trình / tab trên màn Gắn video.</summary>
public sealed record TrangThaiMotTienTrinh(
    int Slot,
    string TrangThai,
    string TenShop,
    string ChiTiet,
    string? Nhan = null);

/// <summary>
/// Cả bảng tiến độ của một lượt (Đồng bộ / Gắn video / Xoá bản nháp / Auto Upload).
/// <see cref="Dem"/>: Xong gồm <see cref="TrangThaiShopTienDo.Xong"/> và <see cref="TrangThaiShopTienDo.DaChayTruoc"/>; <see cref="TrangThaiShopTienDo.TuChoi"/> không tính vào Xong.
/// <see cref="SoTienTrinh"/> mặc định 1 để chỗ dựng cũ còn biên dịch; lượt nhiều tiến trình ghi N.
/// <see cref="CacTienTrinh"/> = trạng thái từng tiến trình (1..N) để màn Gắn video hiển thị trực tiếp.
/// </summary>
public sealed record TienDoVongTuDong(
    bool DangChay,
    string TenViec,
    string TenTaiKhoan,
    string Cau,
    IReadOnlyList<DongTienDoShop> Dong,
    int SoTienTrinh = 1,
    IReadOnlyList<TrangThaiMotTienTrinh>? CacTienTrinh = null)
{
    /// <summary>Đếm Xong (gồm đã chạy từ lượt trước), từ chối, lỗi, đang làm, chưa tới.</summary>
    public (int Xong, int TuChoi, int Loi, int DangLam, int ChuaToi) Dem()
    {
        var xong = 0;
        var tuChoi = 0;
        var loi = 0;
        var dang = 0;
        var chua = 0;
        if (Dong is null) return (0, 0, 0, 0, 0);
        foreach (var d in Dong)
        {
            switch (d.TrangThai)
            {
                case TrangThaiShopTienDo.Xong:
                case TrangThaiShopTienDo.DaChayTruoc:
                    xong++;
                    break;
                case TrangThaiShopTienDo.TuChoi:
                    tuChoi++;
                    break;
                case TrangThaiShopTienDo.Loi:
                    loi++;
                    break;
                case TrangThaiShopTienDo.DangLam:
                    dang++;
                    break;
                default:
                    chua++;
                    break;
            }
        }
        return (xong, tuChoi, loi, dang, chua);
    }
}

/// <summary>Tài khoản check đơn đã lưu (ô chọn ở ribbon). <paramref name="Name"/> = tên đăng nhập.</summary>
public sealed record AutoAccount(long Id, string Name);

/// <summary>Kết quả một lần bấm việc tự động: <paramref name="Started"/> = lượt đã thật sự chạy (false = bị từ chối: đang bận, tài khoản không hỗ trợ, check đơn chưa chạy…); <paramref name="Message"/> = câu tổng kết / lý do.</summary>
public sealed record AutoRunResult(bool Started, string Message)
{
    /// <summary>Câu khi module check đơn không dựng được (bản <see cref="DisabledMoShopClient"/>).</summary>
    public const string NoCheckOrders = "Module check đơn chưa chạy — không mở được list shop.";
}

/// <summary>
/// Phần "Tự động" của Product Man nhìn từ module check đơn: danh sách tài khoản, mở / đóng list shop trên cửa sổ XEM, chạy một việc lần lượt từng shop.
/// Shopee.ProductMan KHÔNG tham chiếu module check đơn — module đó cài qua adapter trong Shopee.App (<c>InProcessMoCuaSoXem</c>).
/// Luật: một lượt tự động một lúc; chạy việc = đóng cửa sổ xem cũ → ĐỢI nó thoát hẳn → mở list shop → vòng từng shop → để list shop mở; KHÔNG dừng check đơn.
/// </summary>
public interface IAutoProductMan
{
    /// <summary>Các tài khoản check đơn đã lưu (theo thứ tự lưu).</summary>
    IReadOnlyList<AutoAccount> ListAccounts();

    /// <summary>Tài khoản đang chọn bên check đơn (mặc định của ô chọn); null = chưa chọn.</summary>
    long? DefaultAccountId { get; }

    /// <summary>"Mở list shop" cho tài khoản chỉ định (cửa sổ xem, dừng ở trang chọn shop). Không ném (trừ huỷ).</summary>
    Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default);

    /// <summary>Chạy một việc tự động cho tài khoản; xong khi hết shop / bị dừng / lỗi. <paramref name="onProgress"/> nhận câu tiến độ (luồng bất kỳ). <paramref name="ct"/> huỷ ⇒ dừng lượt (đóng cửa sổ xem). Không ném (trừ huỷ).
    /// <paramref name="soTienTrinh"/> / <paramref name="soSpMoiTienTrinh"/>: số tiến trình và hạn mức SP mỗi lô (null = chia đều). Mặc định 1 / null = đường một cửa sổ xem cũ.</summary>
    Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null);

    /// <summary>Chạy Gắn video tự động (từ màn Gắn video riêng): hỗ trợ lọc danh sách shop được tick (<paramref name="chiChayKhoaShop"/> = null ⇒ chạy toàn bộ theo vòng).</summary>
    Task<AutoRunResult> RunAutoVideoAsync(
        long accountId,
        Action<string>? onProgress,
        CancellationToken ct = default,
        int soTienTrinh = 1,
        int? soSpMoiTienTrinh = null,
        IReadOnlyCollection<string>? chiChayKhoaShop = null)
        => RunAutoAsync(accountId, AutoJob.Video, onProgress, ct, soTienTrinh, soSpMoiTienTrinh);

    /// <summary>Chạy Gắn video tự động 2 tầng (Đa Profile/Shop × Đa Tab/Shop): mặc định chuyển tiếp về bản 6 tham số để fake test cũ không vỡ.</summary>
    Task<AutoRunResult> RunAutoVideoAsync(
        long accountId,
        Action<string>? onProgress,
        CancellationToken ct,
        int soTienTrinh,
        int soTabMoiShop,
        int? soSpMoiTienTrinh,
        IReadOnlyCollection<string>? chiChayKhoaShop = null)
        => RunAutoVideoAsync(accountId, onProgress, ct, soTienTrinh, soSpMoiTienTrinh, chiChayKhoaShop);

    /// <summary>Đọc trạng thái vòng Gắn video đang dở của tài khoản (danh sách khoá shop đã tới lượt và shop bị Shopee từ chối 429/403).</summary>
    (IReadOnlyCollection<string> DaXong, IReadOnlyDictionary<string, string> BiTuChoi) DocVongGanVideo(long accountId)
        => (Array.Empty<string>(), new Dictionary<string, string>());

    /// <summary>Xoá riêng vòng Gắn video đang dở của tài khoản. Trả số vòng đã xoá (0 hoặc 1), hoặc -1 nếu đang chạy lượt tự động.</summary>
    int XoaVongGanVideo(long accountId) => XoaVongTuDong(accountId);

    /// <summary>Nhớ hai ô số tiến trình vào thư mục trạng thái. Mặc định không ghi — bản giả không phải cài.</summary>
    void GhiNhoTienTrinh(int soTienTrinh, int? soSpMoiTienTrinh) { }

    /// <summary>Đọc hai ô đã nhớ; hỏng / thiếu ⇒ (1, null).</summary>
    (int SoTienTrinh, int? SoSpMoiTienTrinh) DocNhoTienTrinh() => (1, null);

    /// <summary>Nhớ ba ô cấu hình Gắn video (Số profile, Số tab/shop, SP/tab) vào thư mục trạng thái.</summary>
    void GhiNhoCauHinhGanVideo(int soTienTrinh, int soTabMoiShop, int? soSpMoiTienTrinh)
        => GhiNhoTienTrinh(soTienTrinh, soSpMoiTienTrinh);

    /// <summary>Đọc ba ô cấu hình Gắn video đã nhớ; hỏng / thiếu ⇒ (1, 1, null).</summary>
    (int SoTienTrinh, int SoTabMoiShop, int? SoSpMoiTienTrinh) DocNhoCauHinhGanVideo()
    {
        var (n, k) = DocNhoTienTrinh();
        return (n, 1, k);
    }

    /// <summary>Chạy Auto Upload theo cấu hình đã chọn trên form (danh sách shop, file Excel nguồn, danh mục cấp 1). Mặc định gọi về <see cref="RunAutoAsync"/> để bản giả test cũ không vỡ.
    /// <paramref name="soTienTrinh"/>: số shop chạy cùng lúc (ô ribbon). Mặc định 1 = đường một cửa sổ.</summary>
    Task<AutoRunResult> RunAutoUploadAsync(AutoUploadPlan plan, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1)
        => RunAutoAsync(plan.AccountId, AutoJob.UploadProducts, onProgress, ct, soTienTrinh);

    /// <summary>"Đóng list shop": đóng cửa sổ xem (đang chạy việc tự động thì dừng luôn lượt đó). Không ném.</summary>
    void CloseListShop();

    /// <summary>Có cửa sổ list shop (cửa sổ Xem) đang mở HOẶC đang mở dở (Mở list shop / Mở shop / việc tự động đang chạy) — nút "Đóng list shop" chỉ bật khi true. Đọc từ luồng bất kỳ, không ném.</summary>
    bool CoCuaSoListShop { get; }

    /// <summary>Có lượt tự động đang chạy hoặc đang giữ chỗ (đọc Excel / mở list shop, trước khi lượt bật cờ chạy). Mặc định false — bản giả / <see cref="DisabledMoShopClient"/> không phải cài.</summary>
    bool DangChayTuDong => false;

    /// <summary>
    /// Xoá vòng tự động đang dở của tài khoản (mọi việc có vòng) để lần chạy kế bắt đầu lại từ đầu.
    /// Trả số vòng đã xoá; <c>0</c> = chưa có vòng dở; <c>-1</c> = đang chạy lượt tự động (không sửa tệp vòng).
    /// Mặc định <c>0</c> — bản giả / <see cref="DisabledMoShopClient"/> không phải cài.
    /// </summary>
    int XoaVongTuDong(long accountId) => 0;

    /// <summary>Phát khi giá trị gộp <see cref="DangChayTuDong"/> đổi (giữ chỗ hoặc lượt thật bắt đầu / kết thúc). Giữ chỗ rồi mới bật cờ chạy không phát lần hai. Từ chối không đổi cờ nên không phát. Luồng bất kỳ — người nghe tự về UI thread. Mặc định không phát.</summary>
    event Action? TuDongDoi { add { } remove { } }

    /// <summary>
    /// <b>Tự xoá SP đang bán theo yêu cầu</b> (plans/2026-12-11-tu-xoa-sp-theo-yeu-cau.md): Product Man báo "các shop này có yêu cầu xoá ĐÃ xác nhận số (<c>confirmedCount</c> &gt; 0)". Host tìm tài khoản check đơn giữ từng shop (không tìm ra ⇒ bỏ qua shop đó, người dùng xoá tay),
    /// rồi: không có việc tự động nào đang chạy ⇒ tự chạy ngay (đóng list shop đang mở → mở lại → vào từng shop có yêu cầu → xoá); đang có ⇒ XẾP HÀNG, chạy ngay sau khi việc đó xong. Gọi trên UI thread; không ném; không chặn.
    /// Mặc định (bản giả / module check đơn không dựng được) = <see cref="AutoDeleteLiveAck.Unsupported"/>.
    /// </summary>
    /// <param name="targets">Shop có yêu cầu đã xác nhận (id shop Product Man + username / tên shop check đơn đã ghép nếu có — để tìm tài khoản).</param>
    /// <param name="dongCuaSoDangMo">CHỈ có nghĩa khi <paramref name="userInitiated"/> = true: người dùng ĐÃ ĐỒNG Ý (hộp xác nhận, mặc định Không) đóng cửa sổ list shop do HỌ mở để tự xoá chạy ngay. false ⇒ cửa sổ người dùng đang mở KHÔNG bị đóng — việc xếp hàng và chạy khi cửa sổ đó đóng. Nhịp nền (<paramref name="userInitiated"/> = false) KHÔNG BAO GIỜ đóng cửa sổ đang mở.</param>
    /// <param name="userInitiated">true = người dùng vừa tạo yêu cầu (bỏ dấu "đã Dừng" + số lần lỗi của đúng các yêu cầu được gửi); false = nhịp nền 5 phút (bỏ qua yêu cầu đã Dừng / quá số lần lỗi / đang lùi nhịp).</param>
    AutoDeleteLiveAck RequestAutoDeleteLive(IReadOnlyList<AutoDeleteLiveTarget> targets, bool userInitiated, bool dongCuaSoDangMo = false) => AutoDeleteLiveAck.Unsupported;

    /// <summary>
    /// Nhịp nền vừa hỏi Hub được danh sách yêu cầu xoá CÒN pending (kể cả rỗng): host bỏ im lặng trạng thái bền (lùi nhịp / số lần lỗi) của yêu cầu không còn trong danh sách (đã <c>done</c> / huỷ / thay) —
    /// không mở trình duyệt, không ghi log. Hub lỗi / 404 (không biết danh sách) ⇒ KHÔNG gọi. Mặc định: không làm gì.
    /// </summary>
    void DonTrangThaiYeuCauDaXong(IReadOnlyCollection<(long ShopId, long RequestId)> conPending) { }

    /// <summary>Có cửa sổ list shop đang SỐNG mà là của NGƯỜI DÙNG (không phải lượt tự động / mở dở nào) — Product Man hỏi xác nhận trước khi cho tự xoá đóng nó. Mặc định false.</summary>
    bool CuaSoListShopCuaNguoiDung => false;

    /// <summary>Việc tự xoá SP đang bán đang chạy (kể cả lúc còn đợi cửa sổ xem) — Shell dùng để HOÃN cập nhật tự động. Mặc định false.</summary>
    bool DangXoaSpTuDong => false;

    /// <summary>Câu trạng thái của việc tự xoá (xếp hàng / đang xoá shop X n/N / kết quả). Phát từ luồng BẤT KỲ — người nghe tự chuyển về UI thread. Mặc định: không phát gì.</summary>
    event Action<AutoDeleteLiveStatus>? AutoDeleteLiveStatusChanged { add { } remove { } }

    /// <summary>
    /// Mỗi dòng log của việc tự động (đóng / mở list shop, tiến độ từng shop, KẾT QUẢ từng shop, tổng kết lượt, lỗi, tự xoá SP), đã mang tiền tố <c>[Tự động]</c> — Product Man ghi thẳng vào ô log của mình
    /// (log vẫn là nhật ký; bảng shop ở cửa sổ nút Tiến độ, không hộp thoại chặn). Phát từ luồng BẤT KỲ — người nghe tự chuyển về UI thread và gom lô. Mặc định: không phát gì.
    /// </summary>
    event Action<string>? NhatKyTuDong { add { } remove { } }

    /// <summary>
    /// Bản tiến độ từng shop của lượt Đồng bộ / Gắn video / Xoá bản nháp / Auto Upload. Phát mỗi lần bảng đổi (bản sao), từ luồng BẤT KỲ — người nghe tự về UI thread.
    /// "Mở list shop" và tự xoá SP đang bán không phát. Mặc định không phát — <see cref="DisabledMoShopClient"/> và bản giả không phải cài.
    /// </summary>
    event Action<TienDoVongTuDong>? TienDoVongDoi { add { } remove { } }

    /// <summary>Phát mỗi khi <see cref="CoCuaSoListShop"/> có thể đã đổi (mở / đóng / người dùng tự đóng Brave). Phát từ luồng BẤT KỲ — người nghe tự chuyển về UI thread.</summary>
    event Action? CuaSoListShopDoi;
}

/// <summary>
/// Cửa sổ XEM của check đơn (làn Xem, cổng 47822) nhìn từ Product Man: "Mở shop" (<see cref="IMoShopClient"/>) + mở một trang SP trong chính cửa sổ đó.
/// Module check đơn cài (qua adapter trong Shopee.App); không cài (module không dựng được) thì dùng <see cref="DisabledMoShopClient"/>.
/// </summary>
public interface IMoCuaSoXem : IMoShopClient, IAutoProductMan
{
    /// <summary>Mở <paramref name="url"/> thành tab mới trong cửa sổ Xem ĐANG MỞ. true = đã mở; false = không có cửa sổ Xem / không mở được
    /// (người gọi dự phòng bằng trình duyệt mặc định). Không ném (trừ huỷ).</summary>
    Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default);
}
