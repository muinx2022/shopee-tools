namespace Shopee.Upload.Services;

/// <summary>Kiểu đăng nhập của tài khoản Product Man (khớp Check Đơn: Subaccount nhiều shop hoặc Vào thẳng 1 shop).</summary>
public enum PmLoginType
{
    Subaccount = 0,
    VaoThang = 1,
}

/// <summary>Một tài khoản đăng nhập riêng của Product Man (mỗi tài khoản có thể quản lý nhiều shop).</summary>
public sealed record PmAccountRecord(
    long Id,
    string Email,
    string Password,
    string VerifyEmail,
    string VerifyEmailPassword,
    PmLoginType LoginType,
    string? Note = null,
    bool HasCookie = false,
    string? PinnedShopText = null,
    bool CanForgetPinnedShop = false);

/// <summary>Một shop thuộc một tài khoản Product Man (đọc từ picker / thêm tay / nhập từ Check Đơn).</summary>
public sealed record PmAccountShopRecord(
    long AccountId,
    string ShopLogin,
    string? ShopName,
    int? SortOrder,
    string? ShopId,
    string? SpShopId,
    int? ProductCount,
    int? ProductLimit,
    string? UpdatedAt)
{
    /// <summary>Tên hiển thị của shop (ưu tiên tên shop, fallback login).</summary>
    public string DisplayName => !string.IsNullOrWhiteSpace(ShopName) ? ShopName.Trim() : ShopLogin;

    /// <summary>shop_id Shopee đã biết (ưu tiên sp_shop_id đã xác minh, fallback shop_id của vào thẳng).</summary>
    public string? ResolvedShopId =>
        !string.IsNullOrWhiteSpace(SpShopId) ? SpShopId.Trim()
        : !string.IsNullOrWhiteSpace(ShopId) ? ShopId.Trim()
        : null;
}

/// <summary>Thông tin một shop vừa bị mất khi đọc đầy đủ danh sách shop của một tài khoản Product Man.</summary>
public sealed record PmRemovedShopInfo(long AccountId, string ShopLogin, long? ShopeeShopId);

/// <summary>Kết quả lưu tài khoản Product Man.</summary>
public sealed record PmAccountSaveResult(bool Ok, PmAccountRecord? Account, string? Error);

/// <summary>Một tài khoản bên Check Đơn có thể nhập sang Product Man.</summary>
public sealed record PmCheckDonAccountSummary(
    long CheckDonAccountId,
    string Email,
    PmLoginType LoginType,
    int ShopCount,
    bool AlreadyInProductMan);

/// <summary>Kết quả nhập tài khoản &amp; shop từ Check Đơn sang Product Man.</summary>
public sealed record PmImportCheckDonResult(
    int AddedAccounts,
    int UpdatedAccounts,
    int AddedShops,
    IReadOnlyList<PmAccountShopRecord> ImportedShops,
    string Message);

/// <summary>
/// Kho quản lý tài khoản + danh sách shop theo tài khoản RIÊNG của Product Man (không phụ thuộc DB Check Đơn).
/// Cài thật bởi <c>PmAccountStore</c> trong <c>Shopee.ProductMan.XemLane</c> trên SQLite riêng (<c>pm-accounts.db</c>).
/// </summary>
public interface IPmAccountService
{
    IReadOnlyList<PmAccountRecord> ListAccounts();

    PmAccountRecord? GetAccount(long id);

    PmAccountSaveResult SaveAccount(PmAccountRecord account);

    /// <summary>Xoá tài khoản + shop + dọn profile Brave riêng của nó. Trả null nếu xoá thành công; khác null = câu lý do từ chối.</summary>
    string? DeleteAccount(long id);

    /// <summary>Quên shop đã ghim của tài khoản "Vào thẳng". Trả null nếu thành công; khác null = câu lỗi / từ chối.</summary>
    string? ForgetPinnedShop(long accountId);

    IReadOnlyList<PmAccountShopRecord> ListShops(long accountId);

    IReadOnlyList<PmAccountShopRecord> ListAllShops();

    /// <summary>Thêm (hoặc cập nhật) một shop thủ công cho tài khoản. Trả null nếu thành công; khác null = lỗi.</summary>
    string? AddManualShop(long accountId, string shopLogin, string? shopName, string? spShopId);

    /// <summary>Gỡ một shop khỏi danh sách shop của tài khoản.</summary>
    void RemoveShop(long accountId, string shopLogin);

    /// <summary>Có nguồn dữ liệu Check Đơn để nhập sang không.</summary>
    bool CanImportFromCheckDon { get; }

    /// <summary>Xem trước danh sách tài khoản Check Đơn sẵn sàng nhập.</summary>
    IReadOnlyList<PmCheckDonAccountSummary> PreviewImportFromCheckDon();

    /// <summary>Nhập tài khoản &amp; shop từ Check Đơn sang Product Man (không ghi đè acc đã có; chỉ bổ sung acc mới và shop còn thiếu).</summary>
    PmImportCheckDonResult ImportFromCheckDon();

    /// <summary>Phát khi danh sách tài khoản đổi (thêm / sửa / xoá / nhập).</summary>
    event Action? AccountsChanged;

    /// <summary>Phát khi danh sách shop của một tài khoản đổi (đọc từ list shop / xác minh shop / cập nhật số SP / thêm / xoá / nhập).</summary>
    event Action<long, IReadOnlyList<PmAccountShopRecord>>? AccountShopsUpdated;

    /// <summary>Phát sau khi đọc ĐẦY ĐỦ list shop của một tài khoản và có shop bị mất (kèm <c>ShopeeShopId</c> chụp trước khi xoá khỏi <c>pm-accounts.db</c>).</summary>
    event Action<long, IReadOnlyList<PmAccountShopRecord>, IReadOnlyList<PmRemovedShopInfo>>? AccountShopListSynced;
}

/// <summary>Bản rỗng khi không có dịch vụ tài khoản Product Man (test cũ không dùng tab Tài khoản).</summary>
public sealed class DisabledPmAccountService : IPmAccountService
{
    public static readonly DisabledPmAccountService Instance = new();

    public IReadOnlyList<PmAccountRecord> ListAccounts() => Array.Empty<PmAccountRecord>();
    public PmAccountRecord? GetAccount(long id) => null;
    public PmAccountSaveResult SaveAccount(PmAccountRecord account) => new(false, null, "Kho tài khoản Product Man chưa khởi tạo.");
    public string? DeleteAccount(long id) => "Kho tài khoản Product Man chưa khởi tạo.";
    public string? ForgetPinnedShop(long accountId) => "Kho tài khoản Product Man chưa khởi tạo.";
    public IReadOnlyList<PmAccountShopRecord> ListShops(long accountId) => Array.Empty<PmAccountShopRecord>();
    public IReadOnlyList<PmAccountShopRecord> ListAllShops() => Array.Empty<PmAccountShopRecord>();
    public string? AddManualShop(long accountId, string shopLogin, string? shopName, string? spShopId) => "Kho tài khoản Product Man chưa khởi tạo.";
    public void RemoveShop(long accountId, string shopLogin) { }
    public bool CanImportFromCheckDon => false;
    public IReadOnlyList<PmCheckDonAccountSummary> PreviewImportFromCheckDon() => Array.Empty<PmCheckDonAccountSummary>();
    public PmImportCheckDonResult ImportFromCheckDon() => new(0, 0, 0, Array.Empty<PmAccountShopRecord>(), "Chưa có dữ liệu Check Đơn để nhập.");
    public event Action? AccountsChanged { add { } remove { } }
    public event Action<long, IReadOnlyList<PmAccountShopRecord>>? AccountShopsUpdated { add { } remove { } }
    public event Action<long, IReadOnlyList<PmAccountShopRecord>, IReadOnlyList<PmRemovedShopInfo>>? AccountShopListSynced { add { } remove { } }
}
