using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload;
using Shopee.Upload.Forms;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>Các màn (tab) của app: tài khoản Product Man, đồng bộ Shopee, xuất Excel (tên <c>Config</c>), cấu hình chung (<c>Settings</c>), Upload nhiều shop (<c>MultiUpload</c>), Gắn video (<c>AttachVideo</c>).</summary>
public enum AppScreen { Accounts, ShopeeSync, Config, Settings, MultiUpload, AttachVideo }

/// <summary>Một shop Shopee đã đồng bộ lên Hub: dòng ở cột trái màn "Đồng bộ Shopee" và mục của ô chọn gắn shop ở màn Xuất Excel.</summary>
public sealed partial class HubShopRow(SellerShopInfo info, DateTimeOffset now) : ObservableObject
{
    /// <summary>Đồng bộ cuối cũ hơn chừng này thì cảnh báo.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);

    public SellerShopInfo Info { get; } = info;

    public long ShopId => Info.ShopId;

    public string Name => string.IsNullOrWhiteSpace(Info.Name) ? "(không tên)" : Info.Name!;

    /// <summary>Tên + shop_id + lần đồng bộ (ô chọn ở màn Xuất Excel).</summary>
    public string Display => $"{Name} · {ShopId}" + (Info.LastSyncAt is { } at ? $" · đồng bộ {BatchRow.Short(at)}" : " · chưa chốt lượt nào");

    public string LastSyncText => Info.LastSyncAt is { } at ? $"Đồng bộ {BatchRow.Short(at)}" : "Chưa chốt lượt đồng bộ nào";

    /// <summary>Chưa đồng bộ, hoặc lần cuối đã quá <see cref="StaleAfter"/>.</summary>
    public bool IsStale { get; } = info.LastSyncAt is not { } last || now - last > StaleAfter;

    public string StaleText => IsStale ? (Info.LastSyncAt is null ? "chưa đồng bộ" : "quá 24 giờ — nên đồng bộ lại") : "";

    public long ActiveCount => Info.Counts.Values.Sum();

    /// <summary>Dòng tóm tắt SP của shop. "Đang hoạt động" lấy số Shopee BÁO (đang đăng / hạn mức, app check đơn đọc rồi qua Hub) khi đã có — xem <see cref="DinhDangHoatDong"/>;
    /// chưa có thì đếm theo SP Hub đang giữ như trước.</summary>
    public string CountsText =>
        DinhDangHoatDong(ShopeeCount, ShopeeLimit, Count(SellerShopStatuses.Live)) +
        $" · Bản nháp {Count(SellerShopStatuses.Draft)}" +
        (Count(SellerShopStatuses.Violation) > 0 ? $" · Vi phạm {Count(SellerShopStatuses.Violation)}" : "") +
        (Count(SellerShopStatuses.Reviewing) > 0 ? $" · Chờ duyệt {Count(SellerShopStatuses.Reviewing)}" : "") +
        $" · Không còn {Info.GoneCount}" +
        (Info.DuplicateSkuCount > 0 ? $" · SKU trùng {Info.DuplicateSkuCount}" : "");

    /// <summary>Số SP đang đăng trên Shopee do app check đơn báo (null = chưa có).</summary>
    public int? ShopeeCount { get; private set; }

    /// <summary>Hạn mức đăng SP của shop do app check đơn báo (null = chưa có).</summary>
    public int? ShopeeLimit { get; private set; }

    /// <summary>Lúc app check đơn ĐỌC số trên (UTC); null = chưa có.</summary>
    public DateTimeOffset? ShopeeCountAt { get; private set; }

    /// <summary>Tooltip của dòng tóm tắt: nguồn + giờ của số Shopee báo; rỗng khi dòng đang dùng số đếm của Hub.</summary>
    public string CountsTooltip => ShopeeCount is null || ShopeeCountAt is not { } at ? ""
        : $"Số Shopee báo lúc {at.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)} (app check đơn)";

    /// <summary>Đặt số Shopee báo (từ shop check đơn đã ghép) rồi báo UI vẽ lại dòng tóm tắt. Truyền null khi chưa ghép / chưa có số.</summary>
    public void DatSoShopeeBao(int? count, int? limit, DateTimeOffset? at)
    {
        ShopeeCount = count;
        ShopeeLimit = limit;
        ShopeeCountAt = at;
        OnPropertyChanged(nameof(CountsText));
        OnPropertyChanged(nameof(CountsTooltip));
    }

    /// <summary>PURE — vế "Đang hoạt động" của dòng tóm tắt. Có số Shopee báo: "Đang hoạt động: 2.996/3.000" (thiếu hạn mức thì chỉ "…: 2.996"); không có: "Đang hoạt động {số Hub đếm}".</summary>
    internal static string DinhDangHoatDong(int? shopeeCount, int? shopeeLimit, long hubLiveCount)
    {
        if (shopeeCount is not { } c) return $"Đang hoạt động {hubLiveCount}";
        var vi = CultureInfo.GetCultureInfo("vi-VN");
        return shopeeLimit is { } l
            ? $"Đang hoạt động: {c.ToString("N0", vi)}/{l.ToString("N0", vi)}"
            : $"Đang hoạt động: {c.ToString("N0", vi)}";
    }

    public bool HasDuplicates => Info.DuplicateSkuCount > 0;

    /// <summary>Shop trong app đang gắn shop này, hoặc "chưa gắn".</summary>
    [ObservableProperty] private string _linkedText = "chưa gắn";

    /// <summary>GĐ15: id shop bên app check đơn (bảng <c>shops</c> của Hub) đã ghép với shop này; null = chưa ghép. Đổi khi user ghép / bỏ ghép.</summary>
    [ObservableProperty] private long? _ordersShopId = info.OrdersShopId;

    private long Count(string status) => Info.Counts.TryGetValue(status, out var n) ? n : 0;
}

/// <summary>Trạng thái đọc SP của shop đang xem (một nguồn duy nhất cho lớp phủ trên lưới): <see cref="ChuaChon"/> = chưa chọn shop Hub; <see cref="DangTai"/> = đang đọc từ Hub;
/// <see cref="Loi"/> = lượt MỚI NHẤT lỗi; <see cref="Rong"/> = đọc xong mà shop thật sự chưa có SP nào; <see cref="CoDuLieu"/> = có SP.</summary>
public enum TrangThaiTaiSp { ChuaChon, DangTai, Loi, Rong, CoDuLieu }

/// <summary>Tab trạng thái của màn "Đồng bộ Shopee". <see cref="All"/> = mọi SP CÒN trên shop.</summary>
public enum ShopeeProductTab { All, Live, Draft, Gone, Violation, Reviewing }

/// <summary>Một dòng của lưới SP trên Shopee. <paramref name="selected"/> / <paramref name="onSelect"/> (GĐ15 đợt 2): ô tick chọn SP để yêu cầu xoá —
/// lựa chọn thật nằm trong <c>HashSet</c> của <see cref="MainViewModel"/> (lưới dựng lại liên tục), dòng chỉ phản chiếu + báo ngược khi user tick.</summary>
public sealed class ShopeeProductRow(SellerShopProduct p, long? sourceItemId, bool duplicateSku, SellerShopSaleItem? sale = null,
    bool selected = false, Action<long, bool>? onSelect = null, bool locked = false) : ObservableObject
{
    private bool _isSelected = selected;
    private bool _locked = locked;

    public SellerShopProduct Product { get; } = p;

    /// <summary>Số liệu bán của dòng (null = chưa có) — file xuất Excel lấy ngày / số thật từ đây.</summary>
    internal SellerShopSaleItem? Sale => sale;

    public long ItemId => Product.ItemId;

    /// <summary>Đợt 2b — dòng này tick được không: SP đang hoạt động và chưa mất (<see cref="MainViewModel.LaSpXoaDuoc"/>). Bản nháp, đã mất, trạng thái khác: không tick được (ô mờ).</summary>
    public bool CanSelect => MainViewModel.LaSpXoaDuoc(Product) && !NgoaiKetQuaLoc;

    /// <summary>Lọc "không bán được" đang áp được nhưng dòng này KHÔNG nằm trong kết quả lọc (xảy ra ở tab khác Đang hoạt động / Tất cả, nơi lọc không ẩn dòng): không tick được — chế độ xoá "không bán được" chỉ nhận SP trong kết quả lọc.</summary>
    internal bool NgoaiKetQuaLoc { get; init; }

    /// <summary>Ô tick bấm được: <see cref="CanSelect"/> VÀ không đang tạo / huỷ yêu cầu xoá (khoá lúc <c>IsDeleteBusy</c> để lựa chọn không đổi giữa lúc app đọc lại số liệu / chờ xác nhận).</summary>
    public bool CanTick => CanSelect && !_locked;

    /// <summary>VM khoá / mở ô tick khi bắt đầu / kết thúc một lượt tạo yêu cầu.</summary>
    internal void SetLocked(bool locked)
    {
        if (_locked == locked) return;
        _locked = locked;
        OnPropertyChanged(nameof(CanTick));
    }

    /// <summary>Ô tick chọn SP (hiện ở chế độ xoá thủ công, hoặc khi bộ lọc "không bán được" đang áp được). User tick → báo VM; VM đổi hàng loạt thì dùng <see cref="SetSelectedSilently"/>.
    /// Dòng không tick được (<see cref="CanSelect"/> = false) thì từ chối.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            if (value && !CanSelect)
            {
                OnPropertyChanged();                       // báo lại để ô tick giao diện quay về trạng thái cũ
                return;
            }
            _isSelected = value;
            OnPropertyChanged();
            onSelect?.Invoke(ItemId, value);
        }
    }

    /// <summary>Đổi trạng thái ô tick (hiện ra giao diện) mà KHÔNG báo ngược VM — VM tự cập nhật tập chọn của nó.</summary>
    internal void SetSelectedSilently(bool value)
    {
        if (_isSelected == value) return;
        _isSelected = value;
        OnPropertyChanged(nameof(IsSelected));
    }

    public string Name => Product.Name ?? "";

    public string Sku => Product.ParentSku ?? "";

    /// <summary>itemId SP nguồn tra ngược từ SKU trong file Excel nguồn của shop app đang gắn; rỗng = không thấy.</summary>
    public string SourceItemId => sourceItemId?.ToString(CultureInfo.InvariantCulture) ?? "";

    public bool IsGone => Product.GoneAt is not null;

    /// <summary>Có SP CÒN khác trên cùng shop cùng SKU (trim, không phân biệt hoa thường) — đẩy trùng từ trước.</summary>
    public bool DuplicateSku { get; } = duplicateSku;

    public string DuplicateText => DuplicateSku ? "TRÙNG" : "";

    /// <summary>"Loại" của SP vi phạm: Tạm khoá / Hạn chế hiển thị / Đã xoá bởi Shopee (rỗng nếu không phải SP vi phạm hoặc extension cũ chưa gửi loại con).</summary>
    public string ViolationTypeText => MainViewModel.LaViPham(Product) ? SellerShopViolationTypes.Ten(Product.ViolationType) : "";

    /// <summary>"Loại vi phạm" Shopee ghi (danh mục); rỗng khi không có.</summary>
    public string ViolationKindText => MainViewModel.LaViPham(Product) ? Product.ViolationKind ?? "" : "";

    /// <summary>"Lý do vi phạm" NGẮN (ô lưới); rỗng khi không có. Giá trị lưu có thể là "lý do ngắn\nhướng dẫn" (<see cref="SellerShopViolation"/>) — chỉ lấy phần ngắn; dòng cũ (mã / chữ thường) hiện nguyên.</summary>
    public string ViolationReasonText => MainViewModel.LaViPham(Product) ? SellerShopViolation.Split(Product.ViolationReason).Short : "";

    /// <summary>Hướng dẫn chi tiết của lý do vi phạm (tooltip ô "Lý do vi phạm"); rỗng khi không có.</summary>
    public string ViolationReasonDetail => MainViewModel.LaViPham(Product) ? SellerShopViolation.Split(Product.ViolationReason).Detail ?? "" : "";

    /// <summary>Có hướng dẫn chi tiết để hiện ở tooltip riêng không.</summary>
    public bool CoViolationReasonDetail => ViolationReasonDetail.Length > 0;

    /// <summary>"Hạn sửa / khiếu nại" (dd/MM/yyyy); rỗng khi không có.</summary>
    public string ViolationDeadlineText => MainViewModel.LaViPham(Product) && Product.ViolationDeadline is { } at ? MainViewModel.DayText(at) : "";

    /// <summary>Cột "Vi phạm" gọn ở tab Tất cả: "Loại — lý do" (rỗng với SP không vi phạm).</summary>
    public string ViolationCompact => !MainViewModel.LaViPham(Product) ? ""
        : string.Join(" — ", new[] { ViolationTypeText, ViolationReasonText }.Where(x => x.Length > 0));

    /// <summary>Tooltip đầy đủ của cột vi phạm: loại, loại vi phạm, lý do, hạn (mỗi mục một dòng, bỏ mục rỗng).</summary>
    public string ViolationTooltip => !MainViewModel.LaViPham(Product) ? ""
        : string.Join("\n", new[]
        {
            ViolationTypeText.Length > 0 ? $"Loại: {ViolationTypeText}" : "",
            ViolationKindText.Length > 0 ? $"Loại vi phạm: {ViolationKindText}" : "",
            ViolationReasonText.Length > 0 ? $"Lý do: {ViolationReasonText}" : "",
            ViolationDeadlineText.Length > 0 ? $"Hạn sửa / khiếu nại: {ViolationDeadlineText}" : "",
        }.Where(x => x.Length > 0));

    /// <summary>Các dòng còn lại của tooltip ô "Lý do vi phạm" (loại, loại vi phạm, hạn) — KHÔNG gồm lý do và hướng dẫn (hai thứ đó có khối riêng trong tooltip).</summary>
    public string ViolationTooltipKhac => !MainViewModel.LaViPham(Product) ? ""
        : string.Join("\n", new[]
        {
            ViolationTypeText.Length > 0 ? $"Loại: {ViolationTypeText}" : "",
            ViolationKindText.Length > 0 ? $"Loại vi phạm: {ViolationKindText}" : "",
            ViolationDeadlineText.Length > 0 ? $"Hạn sửa / khiếu nại: {ViolationDeadlineText}" : "",
        }.Where(x => x.Length > 0));

    public bool CoViolationTooltipKhac => ViolationTooltipKhac.Length > 0;

    public string StatusText => IsGone ? $"không còn ({MainViewModel.ShopeeStatusName(Product.Status)})" : MainViewModel.ShopeeStatusName(Product.Status);

    public string Price => Product.PriceMin is not { } min ? ""
        : Product.PriceMax is { } max && max != min ? $"{min:N0}–{max:N0}" : $"{min:N0}";

    public string Stock => Product.Stock?.ToString("N0", CultureInfo.InvariantCulture) ?? "";

    public string Created => Product.CreatedAt is { } at ? BatchRow.Short(at) : "";

    public string Modified => Product.ModifiedAt is { } at ? BatchRow.Short(at) : "";

    public string Synced => BatchRow.Short(Product.SyncedAt);

    /// <summary>GĐ15 — "Về app" (dd/MM/yyyy): mốc bắt đầu đợt ĐANG HOẠT ĐỘNG hiện tại của SP trên app (Hub thấy lần đầu; đặt lại khi SP mất rồi hiện lại
    /// hoặc từ trạng thái khác lên "Đang hoạt động"). Không dùng ngày tạo trên Shopee.</summary>
    public string VeApp => LocSpKhongBanDuoc.NgayVeApp(Product) is { } at ? MainViewModel.DayText(at) : "";

    /// <summary>GĐ15 — "Bán gần nhất": ngày đơn mới nhất (không huỷ); "chưa có đơn"; "không rõ giờ" (có đơn nhưng Hub thiếu giờ đơn);
    /// "không có SKU"; "tên không chứa SKU" (tên SP không kết thúc bằng đúng <c>parent_sku</c> nên đơn không khớp được); rỗng = chưa có số liệu bán
    /// (shop chưa ghép / SP đã mất).</summary>
    public string LastSold => sale is null ? ""
        : sale.NoSku ? "không có SKU"
        : sale.NameSkuMismatch ? "tên không chứa SKU"
        : sale.LastSoldAt is { } at ? MainViewModel.DayText(at)
        : LocSpKhongBanDuoc.CoDonKhongRoGio(sale) ? "không rõ giờ" : "chưa có đơn";

    /// <summary>GĐ15 — "Số đơn" (không huỷ, mọi thời gian Hub có); rỗng khi không có số liệu / không SKU.</summary>
    public string OrderCount => sale is null || sale.NoSku ? "" : sale.OrderCount.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Trang sửa SP trên Seller Centre (bản nháp có đường riêng).</summary>
    public string Url => MainViewModel.SellerCentreUrl(Product);
}

/// <summary>Một shop bên app check đơn (bảng <c>shops</c> của Hub) trong ô ghép của màn "Đồng bộ Shopee" (GĐ15).</summary>
public sealed class OrdersShopRow(SellerShopOrdersShop shop)
{
    public SellerShopOrdersShop Shop { get; } = shop;

    public long Id => Shop.Id;

    /// <summary>Tên + username (khi khác tên).</summary>
    public string Display => string.IsNullOrWhiteSpace(Shop.Username) || string.Equals(Shop.Username, Shop.Name, StringComparison.OrdinalIgnoreCase)
        ? Shop.Name : $"{Shop.Name} ({Shop.Username})";
}

/// <summary>Một mốc của ô "Không bán được trong": <see cref="Days"/> null = "Tự nhập" số ngày.</summary>
public sealed record UnsoldPeriodOption(string Label, int? Days)
{
    public override string ToString() => Label;
}

/// <summary>
/// GĐ10 / GĐ10b — màn "Đồng bộ Shopee" (chỉ xem: shop đã đồng bộ trên Hub + SP của shop đang chọn) và phần gắn shop_id ở màn "Cấu hình &amp;
/// xuất Excel". So SKU luôn trim + không phân biệt hoa thường.
/// </summary>
public sealed partial class MainViewModel
{
    internal const string SyncHint =
        "Cách đồng bộ: mở Seller Centre của shop trong Brave / Chrome có extension \"Shopee Seller Sync\" → bấm \"Đồng bộ SP\" (popup hoặc nút " +
        "nổi góc dưới trái trang) → chờ báo xong → quay lại đây bấm \"Làm mới\".";

    private IShopeeShopsService _shopee = DisabledShopeeShopsService.Instance;
    private UploadUiState _uiState = new(null);
    private List<SellerShopProduct> _shopeeAll = [];
    private IReadOnlyDictionary<string, long> _sourceSkus = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    private int _shopeeLoad;
    private Func<DateTimeOffset> _now = () => DateTimeOffset.Now;

    /// <summary>Bộ đếm lượt làm mới danh sách shop Hub: lượt cũ về muộn bị bỏ.</summary>
    private int _hubListLoad;

    /// <summary>Lần đọc danh sách shop bán (Hub) GẦN NHẤT thành công? (<see cref="TuGhepShopBanAsync"/> chỉ ghép trên dữ liệu vừa đọc được.)</summary>
    private bool _docShopsHubOk;

    /// <summary>Shop (Id) app đã TỰ gắn shop_id trong phiên chạy này — không tự gắn lại lần nữa (user xoá trắng thì để trắng).</summary>
    private readonly HashSet<string> _autoLinked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Đang đặt ô chọn theo shop đã gắn (không phải user chọn) — không gắn lại.</summary>
    private bool _syncingPick;

    // GĐ15: số liệu bán (Hub tính từ đơn của shop check đơn đã ghép) của shop đang xem. null = chưa ghép / chưa đọc được / đang đọc lại.
    private SellerShopSalesResponse? _salesInfo;
    private IReadOnlyDictionary<long, SellerShopSaleItem> _sales = new Dictionary<long, SellerShopSaleItem>();
    private string _salesError = "";

    /// <summary>MỘT bộ đếm chung cho MỌI lượt đọc số liệu bán (mở shop, đổi mốc ngày, vừa ghép xong…): kết quả của lượt cũ bị bỏ.</summary>
    private int _salesLoad;

    /// <summary>Độ trễ trước khi đọc sales sau khi sửa ô "Tự nhập" (gõ liền nhiều chữ số chỉ đọc một lần). Mili giây.</summary>
    internal const int DebounceDocSoLieuBanMs = 400;

    private Func<TimeSpan, CancellationToken, Task> _delay = Task.Delay;

    /// <summary>Huỷ lượt đọc sales đang chạy (và đang đợi debounce) khi bắt đầu lượt mới / đổi shop / ghép lại — lượt cũ dừng thật, không chỉ bị bỏ kết quả.</summary>
    private CancellationTokenSource? _salesCts;

    /// <summary>Đang có lượt đọc số liệu bán chạy (lọc chưa dùng được) và mốc ngày lượt đó đang đọc cho.</summary>
    private bool _salesLoading;
    private int? _salesLoadingDays;

    /// <summary>Lần tải danh sách shop check đơn gần nhất thất bại (không phải "shop không còn trong danh sách").</summary>
    private bool _ordersShopsLoadFailed;

    /// <summary>Đã từng tải danh sách shop check đơn THÀNH CÔNG ít nhất một lần (cùng <see cref="_ordersShopsLoadFailed"/> = lần gần nhất có lỗi → quyết định "đã tải" hay "chưa tải / tải lỗi").</summary>
    private bool _ordersShopsLoadedOnce;

    private readonly bool _autoThemShopCheckDon;
    private readonly bool _enableBackgroundSync;

    /// <summary>Số lượt <see cref="RefreshShopeeShopsAsync"/> đang chạy (lượt nền bỏ qua khi &gt; 0) và cờ lượt nền đang chạy.</summary>
    private int _refreshing;
    private bool _tickBusy;

    // ─────────────── chọn màn ───────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccountsScreen), nameof(IsSyncScreen), nameof(IsConfigScreen), nameof(IsSettingsScreen), nameof(IsMultiUploadScreen), nameof(IsAttachVideoScreen), nameof(ShowExportPanel), nameof(ShowWarningsPanel))]
    private AppScreen _screen = AppScreen.Config;

    /// <summary>Thanh "Xuất xlsx" chỉ hiện ở màn Xuất Excel (app GĐ8).</summary>
    public bool ShowExportPanel => ShowExportFeatures && IsConfigScreen;

    /// <summary>Khung cảnh báo (thường về shop) hiện ở mọi tab trừ màn "Đồng bộ Shopee", "Tài khoản" và "Gắn video".</summary>
    public bool ShowWarningsPanel => HasWarnings && !IsSyncScreen && !IsAccountsScreen && !IsAttachVideoScreen;

    /// <summary>Tab "Tài khoản": quản lý tài khoản đăng nhập riêng của Product Man và danh sách shop của từng tài khoản.</summary>
    public bool IsAccountsScreen { get => Screen == AppScreen.Accounts; set { if (value) Screen = AppScreen.Accounts; } }

    public bool IsSyncScreen { get => Screen == AppScreen.ShopeeSync; set { if (value) Screen = AppScreen.ShopeeSync; } }

    /// <summary>Tab "Xuất Excel" (tên enum giữ <c>Config</c> để màn đã lưu "Config" vẫn nạp đúng).</summary>
    public bool IsConfigScreen { get => Screen == AppScreen.Config; set { if (value) Screen = AppScreen.Config; } }

    /// <summary>Tab "Cấu hình": proxy chung, nhịp chạy, cấu hình xuất, ảnh tạm, dung lượng Hub.</summary>
    public bool IsSettingsScreen { get => Screen == AppScreen.Settings; set { if (value) Screen = AppScreen.Settings; } }

    /// <summary>Tab "Upload nhiều shop": form Auto Upload (chọn shop, file Excel, danh mục) và nút chạy / Dừng trên chính tab.</summary>
    public bool IsMultiUploadScreen { get => Screen == AppScreen.MultiUpload; set { if (value) Screen = AppScreen.MultiUpload; } }

    /// <summary>Tab "Gắn video": chọn tài khoản, số tiến trình, SP/tiến trình, chọn shop, xem trực tiếp từng tiến trình và bảng tiến độ từng shop.</summary>
    public bool IsAttachVideoScreen { get => Screen == AppScreen.AttachVideo; set { if (value) Screen = AppScreen.AttachVideo; } }

    private bool _loadingScreen;

    partial void OnScreenChanged(AppScreen value)
    {
        if (!_loadingScreen) _uiState.SaveScreen(value.ToString());
        NotifyRowActions();                                  // nút Xoá / Bật-Tắt khoá theo dòng chọn chỉ trên màn Đồng bộ
        // Vào lại tab: tập shop hoặc nhãn / login / shop_id / tên Hub / sheet đã lưu đổi thì dựng form mới (kể cả cùng số shop).
        // Không đổi thì chỉ làm mới điều kiện tiên quyết và cờ đã export.
        if (value == AppScreen.MultiUpload && !_loadingScreen && !UploadNhieuShopDangChay)
            ApDungTaiKhoanUploadNhieuShop(batBuoc: false);
        if (value == AppScreen.AttachVideo && !_loadingScreen && !GanVideoDangChay)
            LamMoiVongKhiVaoManGanVideo();
    }

    // ─────────────── dữ liệu ───────────────

    /// <summary>Các shop đã đồng bộ trên Hub (cột trái màn 1, ô chọn gắn shop ở màn 2).</summary>
    public ObservableCollection<HubShopRow> HubShops { get; } = [];

    public ObservableCollection<ShopeeProductRow> ShopeeProducts { get; } = [];

    /// <summary>Shop đang xem ở màn "Đồng bộ Shopee".</summary>
    [ObservableProperty] private HubShopRow? _selectedHubShop;

    /// <summary>Chọn trong ô "shop đã đồng bộ" ở màn Xuất Excel → gắn shop_id đó cho shop đang chọn.</summary>
    [ObservableProperty] private HubShopRow? _pickedShopeeShop;

    [ObservableProperty] private string _shopeeShopsStatus = "";

    /// <summary>Trạng thái đọc SP của shop đang xem; điều khiển lớp phủ (vòng quay / lỗi + "Thử lại" / rỗng) trên lưới.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpDangTai), nameof(SpLoi), nameof(SpRong), nameof(SpHienLopPhu))]
    [NotifyCanExecuteChangedFor(nameof(XuatLuoiCommand))]
    private TrangThaiTaiSp _trangThaiTaiSp = TrangThaiTaiSp.ChuaChon;

    /// <summary>Lỗi của lượt đọc SP mới nhất (chỉ có nghĩa khi <see cref="TrangThaiTaiSp"/> = <c>Loi</c>).</summary>
    [ObservableProperty] private string _loiTaiSp = "";

    public bool SpDangTai => TrangThaiTaiSp == TrangThaiTaiSp.DangTai;
    public bool SpLoi => TrangThaiTaiSp == TrangThaiTaiSp.Loi;
    public bool SpRong => TrangThaiTaiSp == TrangThaiTaiSp.Rong;
    public bool SpHienLopPhu => TrangThaiTaiSp is TrangThaiTaiSp.DangTai or TrangThaiTaiSp.Loi or TrangThaiTaiSp.Rong;

    /// <summary>Câu hiện khi lưới SP trống: phân biệt rõ shop ĐÃ đồng bộ (0 SP trên Shopee) với shop chưa chốt đồng bộ nào.</summary>
    public string EmptyProductsText => SelectedHubShop?.Info.LastSyncAt is { } at
        ? $"Đã đồng bộ lên Hub lúc {BatchRow.Short(at)} — shop này hiện có 0 SP trên Shopee."
        : "Shop này chưa có SP nào trên Hub";

    /// <summary>Đang đọc danh sách shop đã đồng bộ từ Hub (vòng quay nhỏ cạnh dòng trạng thái ở cột trái).</summary>
    [ObservableProperty] private bool _dangTaiShops;
    [ObservableProperty] private string _shopeeProductsStatus = "";
    [ObservableProperty] private string _shopeeLinkedText = "";

    /// <summary>Dòng tóm tắt dưới ô shop_id (màn Xuất Excel): "Đã đồng bộ lúc …, N SP".</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ViewLinkedShopeeShopCommand))]
    private string _linkedSyncSummary = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShopeeTabAll), nameof(IsShopeeTabLive), nameof(IsShopeeTabDraft), nameof(IsShopeeTabGone), nameof(IsShopeeTabViolation), nameof(IsShopeeTabReviewing), nameof(ShowViolationSub))]
    private ShopeeProductTab _shopeeTab = ShopeeProductTab.Live;      // mặc định "Đang hoạt động" (lúc mở màn VÀ mỗi lần đổi sang shop khác)

    /// <summary>Lọc "Chỉ SKU trùng" (trong tab đang chọn).</summary>
    [ObservableProperty] private bool _shopeeDuplicatesOnly;

    /// <summary>Ô lọc "Tên" phía trên lưới SP: tên SP chứa chuỗi, không phân biệt hoa thường.</summary>
    [ObservableProperty] private string _shopeeNameFilter = "";

    /// <summary>Ô lọc "SKU": SKU hoặc itemId (mới hoặc gốc) chứa chuỗi, không phân biệt hoa thường.</summary>
    [ObservableProperty] private string _shopeeSkuFilter = "";

    /// <summary>Cỡ trang của lưới SP (50 / 100 / 200), nhớ trong <see cref="UploadUiState"/>.</summary>
    public IReadOnlyList<int> PageSizes => PhanTrangSp.CoTrang;

    [ObservableProperty] private int _shopeePageSize = PhanTrangSp.MacDinh;

    /// <summary>Trang hiện tại (từ 1). Đổi bộ lọc / shop / cỡ trang thì về trang 1; làm mới dữ liệu thì chỉ kẹp lại.</summary>
    [ObservableProperty] private int _shopeePage = 1;

    [ObservableProperty] private string _shopeePageText = "Trang 1 / 1";
    [ObservableProperty] private string _shopeeTotalText = "0 SP";

    /// <summary>Mọi dòng sau khi lọc (không chỉ trang hiện tại) — lựa chọn / "Chọn tất cả" / xoá luôn tính trên tập này.</summary>
    private List<ShopeeProductRow> _filteredRows = [];

    private int ShopeePageCount => PhanTrangSp.SoTrang(_filteredRows.Count, ShopeePageSize);

    private void GoFirstPage() => ShopeePage = 1;

    private bool _loadingPageSize;

    partial void OnShopeePageSizeChanged(int value)
    {
        var ok = PhanTrangSp.ChuanCoTrang(value);
        if (ok != value) { ShopeePageSize = ok; return; }
        if (_loadingPageSize) return;
        _uiState.SavePageSize(ok);
        GoFirstPage();
        ApplyShopeeFilter();
    }

    private bool CanPrevPage() => ShopeePage > 1;

    private bool CanNextPage() => ShopeePage < ShopeePageCount;

    [RelayCommand(CanExecute = nameof(CanPrevPage))]
    private void PrevPage() { ShopeePage--; ShowPage(); }

    [RelayCommand(CanExecute = nameof(CanNextPage))]
    private void NextPage() { ShopeePage++; ShowPage(); }

    [ObservableProperty] private string _shopeeTabAllText = "Tất cả";
    [ObservableProperty] private string _shopeeTabLiveText = "Đang hoạt động";
    [ObservableProperty] private string _shopeeTabDraftText = "Bản nháp";
    [ObservableProperty] private string _shopeeTabGoneText = "Không còn";
    [ObservableProperty] private string _shopeeTabViolationText = "Vi phạm";
    [ObservableProperty] private string _shopeeTabReviewingText = "Chờ duyệt";

    public string SyncHintText => SyncHint;

    // ─────────────── GĐ15: ghép shop check đơn + lọc "Không bán được trong" ───────────────

    /// <summary>Các shop bên app check đơn trên Hub (ứng viên của ô ghép).</summary>
    public ObservableCollection<OrdersShopRow> OrdersShops { get; } = [];

    /// <summary>Ô "Shop bên check đơn" của shop đang xem. Đổi ô chỉ là CHỌN TẠM — phải bấm "Ghép" và xác nhận mới lưu lên Hub.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkOrdersShopCommand))]
    private OrdersShopRow? _pickedOrdersShop;

    /// <summary>Shop check đơn trùng tên với shop đang xem (chỉ khi shop chưa ghép và đúng MỘT shop trùng); bấm "Dùng gợi ý" và xác nhận mới lưu.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseSuggestedOrdersShopCommand))]
    private OrdersShopRow? _suggestedOrdersShop;

    /// <summary>Đang lưu ghép lên Hub: các nút Ghép / Dùng gợi ý / Bỏ ghép mờ — mỗi lúc chỉ một PUT.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkOrdersShopCommand), nameof(UseSuggestedOrdersShopCommand), nameof(ClearOrdersShopCommand))]
    private bool _isSavingOrdersShop;

    /// <summary>Dòng trạng thái của phần ghép: đang ghép với ai / gợi ý / nhắc ghép.</summary>
    [ObservableProperty] private string _ordersLinkText = "";

    /// <summary>Lỗi đọc danh sách shop check đơn / lỗi lưu ghép.</summary>
    [ObservableProperty] private string _ordersShopError = "";

    /// <summary>Các mốc của ô "Không bán được trong": 1 / 2 / 3 / 6 tháng (1 tháng = 30 ngày) hoặc "Tự nhập" số ngày.</summary>
    public IReadOnlyList<UnsoldPeriodOption> UnsoldPeriods => UnsoldPeriodList;

    private static readonly UnsoldPeriodOption[] UnsoldPeriodList =
    [
        new("1 tháng", LocSpKhongBanDuoc.NgayTuThang(1)), new("2 tháng", LocSpKhongBanDuoc.NgayTuThang(2)),
        new("3 tháng", LocSpKhongBanDuoc.NgayTuThang(3)), new("6 tháng", LocSpKhongBanDuoc.NgayTuThang(6)),
        new("Tự nhập (ngày)", null),
    ];

    /// <summary>Bật lọc "SP đang hoạt động không bán được trong N ngày". Tắt thì màn như cũ.</summary>
    [ObservableProperty] private bool _unsoldFilterOn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnsoldCustom))]
    private UnsoldPeriodOption _unsoldPeriod = UnsoldPeriodList[0];

    /// <summary>Ô "Tự nhập": số ngày, 1–3650.</summary>
    [ObservableProperty] private string _unsoldCustomDays = "90";

    /// <summary>Dòng tổng: "X / Y SP đang hoạt động không bán được trong N ngày" (+ số SP không xét); khi lọc bật mà không áp được thì nêu lý do.</summary>
    [ObservableProperty] private string _unsoldSummary = "";

    /// <summary>MỌI cảnh báo về độ tin cậy của dữ liệu đơn (mỗi cảnh báo một dòng): độ phủ, shop check đơn lâu không đẩy đơn, khoảng trống đơn,
    /// tỉ lệ khớp đơn ↔ SP thấp (<see cref="LocSpKhongBanDuoc.CanhBaoDuLieu"/>).</summary>
    [ObservableProperty] private string _unsoldWarning = "";

    private bool _coCanhBaoDuLieu;

    /// <summary>Cờ cho đợt 2 (xoá SP) chặn xoá: lọc đang bật VÀ (có ít nhất một cảnh báo dữ liệu HOẶC lọc không áp được vì thiếu số liệu bán).
    /// Đợt 1 chỉ hiện, không chặn gì.</summary>
    public bool CoCanhBaoDuLieu => _coCanhBaoDuLieu;

    public bool IsUnsoldCustom => UnsoldPeriod?.Days is null;

    /// <summary>Gợi ý (ToolTip) của ô "Tự nhập": khoảng hợp lệ lấy từ hằng của luật lọc, không ghi cứng số.</summary>
    public string UnsoldCustomDaysHint => $"Số ngày, từ {LocSpKhongBanDuoc.NgayToiThieu} đến {LocSpKhongBanDuoc.NgayToiDa}";

    /// <summary>Số ngày đang chọn; ô "Tự nhập" sai → null.</summary>
    internal int? UnsoldDays => UnsoldPeriod.Days ?? LocSpKhongBanDuoc.DocSoNgay(UnsoldCustomDays);

    /// <summary>Lý do thiếu số liệu bán (chưa chọn / chưa ghép / đang đọc / lỗi / Hub báo chưa ghép); null = đã có số liệu.</summary>
    private string? UnsoldDataReason
    {
        get
        {
            if (SelectedHubShop is not { } shop) return "chưa chọn shop.";
            if (shop.OrdersShopId is null) return "chưa ghép shop bên check đơn.";
            if (_salesLoading) return "đang đọc số liệu bán từ Hub…";
            if (_salesError.Length > 0) return _salesError;
            if (_salesInfo is null) return "Hub báo shop chưa ghép shop check đơn (hoặc shop đó đã bị xoá) — ghép lại.";
            return null;
        }
    }

    /// <summary>Lý do lọc KHÔNG áp được lúc này; null = áp được. Bật lọc mà có lý do thì lưới RỖNG kèm lý do (không quay về hiện toàn bộ SP).</summary>
    internal string? UnsoldBlockReason
    {
        get
        {
            if (UnsoldDataReason is { } r) return r;
            if (UnsoldDays is not { } days) return $"số ngày không hợp lệ (nhập số nguyên từ {LocSpKhongBanDuoc.NgayToiThieu} đến {LocSpKhongBanDuoc.NgayToiDa}).";
            if (_salesInfo!.WindowDays == days) return null;
            return _salesInfo.WindowDays is null
                ? "Hub chưa trả khoảng trống đơn / tỉ lệ khớp cho cửa sổ ngày này (Hub cũ?) — cập nhật Hub rồi bấm \"Làm mới\"."
                : "đang đọc số liệu bán cho khoảng ngày mới…";
        }
    }

    /// <summary>Lọc dùng được ngay lúc này (shop đã ghép, đã có số liệu bán đúng khoảng ngày đang chọn).</summary>
    public bool CanUseUnsoldFilter => UnsoldBlockReason is null;

    /// <summary>Ô lọc bật được: shop đang xem đã ghép shop check đơn, hoặc lọc đang bật (để còn tắt được). Chưa ghép → mờ.</summary>
    public bool UnsoldControlsEnabled => !IsDeleteBusy && (UnsoldFilterOn || SelectedHubShop?.OrdersShopId is not null);

    /// <summary>Nhắc dưới ô lọc khi lọc đang TẮT và chưa dùng được (lọc bật thì lý do nằm ở dòng tổng).</summary>
    public string UnsoldDisabledHint => UnsoldFilterOn || SelectedHubShop is null || UnsoldDataReason is not { } r ? ""
        : SelectedHubShop.OrdersShopId is null ? "Chưa ghép shop bên check đơn (tuỳ chọn — chỉ cần ghép nếu muốn lọc SP không bán được theo lịch sử đơn)."
        : "Chưa lọc được: " + r;

    partial void OnUnsoldFilterOnChanged(bool value)
    {
        ResetDeleteSelection();                              // tắt / bật lọc: tập chọn xoá không còn nghĩa
        GoFirstPage();
        OnPropertyChanged(nameof(UnsoldControlsEnabled));
        EnsureSalesForDays();
        ApplyShopeeFilter();
    }

    partial void OnUnsoldPeriodChanged(UnsoldPeriodOption value)
    {
        ResetDeleteSelection();                              // đổi số ngày: tập chọn cũ là của khoảng ngày khác
        GoFirstPage();
        EnsureSalesForDays();
        ApplyShopeeFilter();
    }

    partial void OnUnsoldCustomDaysChanged(string value)
    {
        ResetDeleteSelection();
        GoFirstPage();
        EnsureSalesForDays(debounce: true);            // gõ ô "Tự nhập": đợi gõ xong rồi mới đọc
        ApplyShopeeFilter();
    }

    public bool IsShopeeTabAll { get => ShopeeTab == ShopeeProductTab.All; set { if (value) ShopeeTab = ShopeeProductTab.All; } }
    public bool IsShopeeTabLive { get => ShopeeTab == ShopeeProductTab.Live; set { if (value) ShopeeTab = ShopeeProductTab.Live; } }
    public bool IsShopeeTabDraft { get => ShopeeTab == ShopeeProductTab.Draft; set { if (value) ShopeeTab = ShopeeProductTab.Draft; } }
    public bool IsShopeeTabGone { get => ShopeeTab == ShopeeProductTab.Gone; set { if (value) ShopeeTab = ShopeeProductTab.Gone; } }
    public bool IsShopeeTabViolation { get => ShopeeTab == ShopeeProductTab.Violation; set { if (value) ShopeeTab = ShopeeProductTab.Violation; } }
    public bool IsShopeeTabReviewing { get => ShopeeTab == ShopeeProductTab.Reviewing; set { if (value) ShopeeTab = ShopeeProductTab.Reviewing; } }

    partial void OnShopeeTabChanged(ShopeeProductTab value) { GoFirstPage(); ApplyShopeeFilter(); }

    partial void OnShopeeDuplicatesOnlyChanged(bool value) { GoFirstPage(); ApplyShopeeFilter(); }

    partial void OnShopeeNameFilterChanged(string value) { GoFirstPage(); ApplyShopeeFilter(); }

    partial void OnShopeeSkuFilterChanged(string value) { GoFirstPage(); ApplyShopeeFilter(); }

    private long? _prevHubShopId;

    partial void OnSelectedHubShopChanging(HubShopRow? oldValue, HubShopRow? newValue) => _prevHubShopId = oldValue?.ShopId;

    partial void OnSelectedHubShopChanged(HubShopRow? value)
    {
        // Đổi shop: bỏ chọn, bỏ tick, bỏ khối trạng thái yêu cầu xoá của shop trước. "Làm mới" tạo đối tượng shop Hub mới của CÙNG shop (cùng ShopId): giữ thông báo xoá của shop đó.
        ResetDeleteState(keepMessage: value is not null && value.ShopId == _prevHubShopId);
        if (value?.ShopId != _prevHubShopId) GoFirstPage();      // đổi sang shop khác thì về trang 1 (làm mới cùng shop thì giữ trang)
        OnPropertyChanged(nameof(HasSelectedHubShop));
        OnPropertyChanged(nameof(EmptyProductsText));
        if (!_applyingRows) AlignRowToHub(value);            // gán thẳng (không qua dòng): kéo dòng chọn theo
        _shopeeAll = [];
        LoiTaiSp = "";
        TrangThaiTaiSp = value is null ? TrangThaiTaiSp.ChuaChon : TrangThaiTaiSp.DangTai;   // lớp phủ hiện NGAY, trước cả lượt đọc (đếm hiện "…" thay vì 0)
        if (value?.ShopId != _prevHubShopId) { ShopeeTab = ShopeeProductTab.Live; ShopeeViolationSub = ""; }   // đổi sang shop khác thì về tab "Đang hoạt động" (làm mới cùng shop thì giữ tab đang xem)
        _salesLoad++;                                        // hủy mọi lượt đọc số liệu bán của shop trước
        _salesCts?.Cancel();
        SetSales(null, "", loading: value?.OrdersShopId is not null, loadingDays: UnsoldDays);
        SyncOrdersPick();
        OnPropertyChanged(nameof(UnsoldControlsEnabled));
        ApplyShopeeFilter();
        _ = RefreshShopeeProductsAsync();
    }

    private void InitShopee(IShopeeShopsService? shopee, UploadUiState? uiState, Func<DateTimeOffset>? now, Func<TimeSpan, CancellationToken, Task>? delay)
    {
        if (delay is not null) _delay = delay;
        _shopee = shopee ?? DisabledShopeeShopsService.Instance;
        _uiState = uiState ?? new UploadUiState(null);
        ApplyExportedExcelStateToAccounts();
        _loadingPageSize = true;
        try { ShopeePageSize = PhanTrangSp.ChuanCoTrang(_uiState.LoadPageSize() ?? PhanTrangSp.MacDinh); }
        finally { _loadingPageSize = false; }
        if (now is not null) _now = now;
        // Nhớ màn đang mở; lần đầu (chưa lưu) mở màn Xuất Excel.
        _loadingScreen = true;
        // App còn phần trình duyệt (GĐ5) thì không có màn đồng bộ — màn đồng bộ đã lưu đổi về màn xuất; màn Cấu hình giữ nguyên.
        try
        {
            // Chỉ nhận đúng tên màn đã biết (từ chối chuỗi số "3", "-1", danh sách "Config, Settings"...) → về màn Xuất Excel.
            var saved = (_uiState.LoadScreen()?.Trim()) switch
            {
                nameof(AppScreen.Accounts) => AppScreen.Accounts,
                nameof(AppScreen.ShopeeSync) => AppScreen.ShopeeSync,
                nameof(AppScreen.Config) => AppScreen.Config,
                nameof(AppScreen.Settings) => AppScreen.Settings,
                nameof(AppScreen.MultiUpload) => AppScreen.MultiUpload,
                nameof(AppScreen.AttachVideo) => AppScreen.AttachVideo,
                _ => AppScreen.Config,
            };
            Screen = ShowExportFeatures || saved == AppScreen.Settings ? saved : AppScreen.Config;
        }
        finally { _loadingScreen = false; }
        _ = RefreshShopeeShopsAsync();
    }

    /// <summary>Tên tab của trạng thái Hub lưu.</summary>
    internal static string ShopeeStatusName(string status) => status switch
    {
        SellerShopStatuses.Live => "Đang hoạt động",
        SellerShopStatuses.Draft => "Bản nháp",
        SellerShopStatuses.Violation => "Vi phạm",
        SellerShopStatuses.Reviewing => "Chờ duyệt",
        _ => status,
    };

    internal static string SellerCentreUrl(SellerShopProduct p) =>
        p.Status == SellerShopStatuses.Draft
            ? $"https://banhang.shopee.vn/portal/product/unpublished/{p.ItemId.ToString(CultureInfo.InvariantCulture)}"
            : $"https://banhang.shopee.vn/portal/product/{p.ItemId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>shop_id đang gắn của một shop trong app (đọc từ form); null = chưa gắn / ô sai.</summary>
    internal static long? LinkedShopId(AccountForm? f) =>
        f is not null && long.TryParse(f.ShopeeShopId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static string SkuKey(string sku) => sku.Trim().ToUpperInvariant();

    // ─────────────── màn Xuất Excel: gắn shop ───────────────

    partial void OnPickedShopeeShopChanged(HubShopRow? value)
    {
        if (_syncingPick || value is null || Selected is not { } f) return;
        if (!ActionTargetAllowed(f))
        {
            UpdateLinkedText();                              // chọn dòng nhóm 2: ô ẩn, không được sửa `Selected` ẩn — trả ô về đúng shop đang gắn
            return;
        }
        var text = value.ShopId.ToString(CultureInfo.InvariantCulture);
        if (f.ShopeeShopId != text)
        {
            f.ShopeeShopId = text;
            Log($"{f.DisplayName}: gắn shop Shopee {value.Display}.");
        }
        UpdateLinkedText();
    }

    /// <summary>Đổi shop đang chọn trong app → cập nhật dòng gắn shop.</summary>
    private void OnShopeeSelectedChanged() => UpdateLinkedText();

    /// <summary>Dòng "Đang gắn …" + tóm tắt đồng bộ của shop đang chọn, ô chọn đúng shop, và cột "tài khoản đang gắn" ở màn 1.</summary>
    private void UpdateLinkedText()
    {
        var id = LinkedShopId(Selected);
        var shop = id is null ? null : HubShops.FirstOrDefault(s => s.ShopId == id);
        ShopeeLinkedText = Selected is null ? ""
            : id is null && Selected.PmAccountId is > 0 ? "Chưa có shop_id (chưa đồng bộ SP lần nào) — bấm \"Mở shop\" hoặc chạy \"Đồng bộ\" trên thanh công cụ để tự nhận shop_id, hoặc chọn thủ công nếu shop đã đồng bộ trên Hub."
            : id is null ? "Chưa gắn shop Shopee — không chống trùng được với SP trên Shopee. Chọn shop trong danh sách shop đã đồng bộ."
            : shop is null ? $"Đang gắn shop_id {id} (chưa thấy trên Hub — chưa đồng bộ lần nào)."
            : $"Đang gắn: {shop.Display}";
        LinkedSyncSummary = shop is null ? ""
            : (shop.Info.LastSyncAt is { } at ? $"Đã đồng bộ lúc {BatchRow.Short(at)}, {shop.ActiveCount:N0} SP" : "Chưa chốt lượt đồng bộ nào") +
              (shop.IsStale && shop.Info.LastSyncAt is not null ? " (quá 24 giờ)" : "");
        if (!ReferenceEquals(PickedShopeeShop, shop))
        {
            _syncingPick = true;
            try { PickedShopeeShop = shop; }
            finally { _syncingPick = false; }
        }
        foreach (var row in HubShops)
        {
            var names = Accounts.Where(a => LinkedShopId(a) == row.ShopId).Select(a => a.DisplayName).ToList();
            row.LinkedText = names.Count == 0 ? "chưa gắn" : "gắn: " + string.Join(", ", names);
        }
        // Đồng bộ tên shop trên Shopee/Hub + shop_id hiển thị sang AccountForm để danh sách tab Xuất Excel khớp 100% với tab Đồng bộ Shopee.
        foreach (var f in Accounts)
        {
            var sid = LinkedShopId(f);
            var hub = sid is { } s ? HubShops.FirstOrDefault(h => h.ShopId == s) : null;
            var alias = hub is not null && !string.Equals(f.DisplayName.Trim(), hub.Name.Trim(), StringComparison.OrdinalIgnoreCase)
                ? $"({hub.Name.Trim()})" : "";
            var sidText = sid is { } v ? v.ToString(CultureInfo.InvariantCulture) : "";
            if (f.HubAliasText != alias) f.HubAliasText = alias;
            if (f.ShopIdDisplayText != sidText) f.ShopIdDisplayText = sidText;
        }
    }

    private bool CanViewLinkedShopeeShop() => LinkedSyncSummary.Length > 0;

    /// <summary>Nút "Xem" dưới ô shop_id: sang màn "Đồng bộ Shopee" và chọn đúng shop đang gắn.</summary>
    [RelayCommand(CanExecute = nameof(CanViewLinkedShopeeShop))]
    private void ViewLinkedShopeeShop()
    {
        var id = LinkedShopId(Selected);
        if (HubShops.All(s => s.ShopId != id) || Selected is not { } f) return;
        if (_appRows.TryGetValue(f, out var row)) SelectedSyncRow = row;      // dòng của shop đang chọn → Selected + shop Hub đúng
        Screen = AppScreen.ShopeeSync;
    }

    // ─────────────── đọc Hub ───────────────

    /// <summary>Đọc lại danh sách shop đã đồng bộ (giữ NGUYÊN dòng đang chọn — không tự nhảy sang shop nào; làm mới trả chậm thì lượt cũ bị bỏ), rồi gợi ý gắn cho shop CHƯA gắn: tên shop Shopee (Hub) trùng
    /// <c>ShopeeLogin</c> hoặc nhãn (không phân biệt hoa thường) và chỉ đúng MỘT shop khớp → tự điền + báo (chưa lưu). Mỗi shop chỉ được
    /// tự điền MỘT lần trong một phiên chạy app — user xoá trắng thì không điền lại. Nhiều / không khớp → để user chọn.</summary>
    [RelayCommand]
    internal Task RefreshShopeeShopsAsync() => RefreshShopeeShopsAsync(nen: false);

    /// <summary><paramref name="nen"/> = nhịp nền 5 phút (<see cref="TickDongBoNenAsync"/>): shop Hub đang xem mà dữ liệu trên Hub KHÔNG đổi thì GIỮ NGUYÊN đối tượng dòng cũ trong danh sách mới —
    /// không có "đổi shop Hub" nên lưới SP không bị đọc lại / dựng lại (mất cuộn, trang, dòng tick, lớp phủ "Đang đọc từ Hub…"). Dữ liệu đổi (đồng bộ mới, số đếm, tên, ghép check đơn) thì dựng dòng mới như cũ → đọc lại SP (giữ trang / tab / bộ lọc của cùng shop).</summary>
    private async Task RefreshShopeeShopsAsync(bool nen)
    {
        _refreshing++;
        DangTaiShops = true;
        try { await RefreshShopeeShopsCoreAsync(nen); }
        finally { _refreshing--; DangTaiShops = _refreshing > 0; }
    }

    /// <summary>PURE — dữ liệu Hub của shop đang xem còn y như lúc dòng cũ được dựng (lần đồng bộ cuối, số đếm theo trạng thái, SP mất, SKU trùng, tên, shop check đơn đã ghép).</summary>
    internal static bool DuLieuHubKhongDoi(HubShopRow cu, SellerShopInfo moi) =>
        cu.Info.LastSyncAt == moi.LastSyncAt && cu.Info.GoneCount == moi.GoneCount && cu.Info.DuplicateSkuCount == moi.DuplicateSkuCount
        && cu.Info.Name == moi.Name && cu.OrdersShopId == moi.OrdersShopId
        && cu.Info.Counts.Count == moi.Counts.Count && cu.Info.Counts.All(kv => moi.Counts.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private async Task RefreshShopeeShopsCoreAsync(bool nen)
    {
        var ticket = ++_hubListLoad;
        var justDeleted = await FlushPendingHubShopDeletesAsync();
        IReadOnlyList<SellerShopInfo> rawShops;
        try
        {
            rawShops = await _shopee.ListShopsAsync();
            if (ticket == _hubListLoad) _docShopsHubOk = true;
        }
        catch (Exception ex)
        {
            if (ticket == _hubListLoad)
            {
                _docShopsHubOk = false;
                ShopeeShopsStatus = "Không đọc được shop đã đồng bộ trên Hub: " + ex.Message;
            }
            return;
        }
        var (ordersList, ordersErr) = await FetchOrdersShopsAsync();
        if (ticket != _hubListLoad) return;                  // có lượt làm mới mới hơn: kết quả cũ về muộn không được chạm OrdersShops hay HubShops
        ApplyOrdersShops(ordersList, ordersErr);
        var pendingDeletes = _uiState.LoadPendingDeleteSellerShopIds();
        var shops = rawShops.Where(s => !justDeleted.Contains(s.ShopId) && !pendingDeletes.Contains(s.ShopId)).ToList();
        if (!_ordersShopsLoadFailed)
        {
            ThemShopTuCheckDon(shops);                       // trước khi dựng danh sách: shop mới có mặt ngay ở lượt gắn theo tên bên dưới
            GanShopTheoGhepHub(shops);                       // SAU khi thêm: shop vừa thêm (có OrdersShopId) được gắn shop Shopee ngay lượt này
            DonShopKhongCoBenCheckDon(shops);                // cuối cùng: shop đã có cơ hội được thêm / gắn trước khi xét "không có bên check đơn"
        }
        if (ticket != _hubListLoad) return;
        pendingDeletes = _uiState.LoadPendingDeleteSellerShopIds();
        shops = shops.Where(s => !pendingDeletes.Contains(s.ShopId)).ToList();
        var now = _now();
        var matched = new List<string>();
        BeginRowsBatch();                                    // dựng danh sách gộp + áp shop Hub của dòng đang chọn MỘT lần khi xong
        try
        {
            var dangXem = nen ? SelectedHubShop : null;
            HubShops.Clear();
            foreach (var s in shops.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
                HubShops.Add(dangXem is not null && dangXem.ShopId == s.ShopId && DuLieuHubKhongDoi(dangXem, s) ? dangXem : new HubShopRow(s, now));
            foreach (var h in HubShops) ApDungSoShopeeBao(h);
            foreach (var f in Accounts.Where(a => a.ShopeeShopId.Trim().Length == 0 && !_autoLinked.Contains(a.Id)))
            {
                var keys = new[] { f.PmShopLogin, f.ShopeeLogin, f.Label }.Select(k => k.Trim()).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var hits = shops.Where(s => s.Name is { } n && keys.Any(k => string.Equals(k, n.Trim(), StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (hits.Count != 1) continue;
                _autoLinked.Add(f.Id);
                _autoEdits++;                                // tự điền: vẫn "chưa lưu" (nhắc bấm Lưu) nhưng không phải người dùng sửa → không chặn cập nhật app
                try { f.ShopeeShopId = hits[0].ShopId.ToString(CultureInfo.InvariantCulture); }
                finally { _autoEdits--; }
                matched.Add($"{f.DisplayName} → {hits[0].Name} ({hits[0].ShopId})");
            }
            ShopeeShopsStatus = $"{shops.Count} shop đã đồng bộ trên Hub (cập nhật {now.ToLocalTime():HH:mm:ss})." +
                                (matched.Count > 0 ? $" Tự gắn theo tên: {string.Join("; ", matched)} — bấm Lưu để giữ." : "");
            Log(matched.Select(m => $"Tự gắn shop Shopee theo tên: {m} (chưa lưu)."));
        }
        finally { EndRowsBatch(); }                          // UpdateLinkedText + dựng danh sách + áp shop Hub; KHÔNG tự chọn shop đầu tiên
    }

    /// <summary>Nút "Làm mới" của màn "Đồng bộ Shopee": danh sách shop rồi SP của shop đang xem.</summary>
    [RelayCommand]
    internal async Task RefreshSyncScreenAsync()
    {
        var before = SelectedHubShop;
        await RefreshShopeeShopsAsync();
        // Làm mới danh sách mà shop Hub đang xem vẫn là đúng đối tượng cũ (vd Hub trả lỗi) thì việc chọn lại không chạy → tự đọc lại SP.
        // Đã đổi sang đối tượng mới của cùng shop thì OnSelectedHubShopChanged đã đọc rồi — không đọc hai lần.
        if (SelectedHubShop is not null && ReferenceEquals(SelectedHubShop, before)) await RefreshShopeeProductsAsync();
    }

    /// <summary>SP của shop đang xem (kể cả đã mất) + bảng SKU → itemId gốc từ file Excel nguồn của shop app đang gắn shop đó.</summary>
    [RelayCommand]
    internal async Task RefreshShopeeProductsAsync()
    {
        var mine = ++_shopeeLoad;
        if (SelectedHubShop is not { } shop)
        {
            _shopeeAll = [];
            LoiTaiSp = "";
            TrangThaiTaiSp = TrangThaiTaiSp.ChuaChon;
            ApplyShopeeFilter();
            UpdateNoHubStatus();
            return;
        }
        LoiTaiSp = "";
        TrangThaiTaiSp = TrangThaiTaiSp.DangTai;             // lượt MỚI NHẤT đang chạy: lớp phủ ở lại tới khi chính lượt này xong (lượt cũ về muộn bị bỏ theo `mine`)
        ResetDeleteSelection();                              // "Làm mới": xoá tập chọn (kể cả chế độ thủ công, nơi lưới không qua trạng thái "đang đọc số liệu bán")
        ShopeeProductsStatus = "Đang đọc từ Hub…";
        await LoadDeleteStatusAsync(shop);                   // khối trạng thái yêu cầu xoá (đọc `current` mỗi khi chọn shop / Làm mới)
        IReadOnlyList<SellerShopProduct> products;
        try { products = await _shopee.ListProductsAsync(shop.ShopId); }
        catch (Exception ex)
        {
            if (mine == _shopeeLoad)
            {
                ShopeeProductsStatus = "Không đọc được SP trên Shopee từ Hub: " + ex.Message;
                LoiTaiSp = ex.Message;
                TrangThaiTaiSp = TrangThaiTaiSp.Loi;
                if (_salesLoading) SetSales(null, "chưa đọc được SP của shop nên chưa có số liệu bán.");
                ApplyShopeeFilter();                         // trả số đếm về số thật (0) thay vì "…"
            }
            return;
        }
        var skus = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var sourceNote = "";
        if (Accounts.FirstOrDefault(a => LinkedShopId(a) == shop.ShopId) is { } f)
        {
            var sharedWb = Settings.SharedWorkbookPath.Trim();
            var wbPath = sharedWb.Length > 0 ? sharedWb : f.WorkbookPath.Trim();
            var sheetName = sharedWb.Length > 0
                ? (Settings.IsSharedSingleSheet
                    ? Settings.SharedSheet.Trim()
                    : (!string.IsNullOrWhiteSpace(f.MatchedBulkSheet) ? f.MatchedBulkSheet.Trim() : f.Sheet.Trim()))
                : f.Sheet.Trim();
            if (wbPath.Length > 0 && sheetName.Length > 0)
            {
                try
                {
                    foreach (var (sku, id) in await _shopee.ReadSourceSkusAsync(wbPath, sheetName)) skus.TryAdd(SkuKey(sku), id);
                }
                catch (Exception ex) { sourceNote = $" Không đọc được file nguồn để tra itemId gốc: {ex.Message}"; }
            }
        }
        if (mine != _shopeeLoad) return;
        _shopeeAll = products.ToList();
        _sourceSkus = skus;
        TrangThaiTaiSp = _shopeeAll.Count == 0 ? TrangThaiTaiSp.Rong : TrangThaiTaiSp.CoDuLieu;   // trước ApplyShopeeFilter để số đếm hiện số thật
        ApplyShopeeFilter();
        var last = shop.Info.LastSyncAt is { } at ? BatchRow.Short(at) : "chưa có";
        ShopeeProductsStatus = $"Lần đồng bộ cuối: {last}" + (shop.IsStale ? " — quá 24 giờ hoặc chưa đồng bộ, nên đồng bộ lại" : "") + "." + sourceNote;
        // Số liệu bán đọc SAU lưới SP (lọc đang bật thì lưới rỗng kèm "đang đọc…" tới khi có số liệu).
        await LoadSalesForAsync(shop);
    }

    // ─────────────── GĐ15: ghép shop check đơn + số liệu bán ───────────────

    /// <summary>Đọc danh sách shop check đơn trên Hub (KHÔNG chạm <see cref="OrdersShops"/> để tránh race lượt cũ về muộn).</summary>
    private async Task<(IReadOnlyList<SellerShopOrdersShop>? List, string? Error)> FetchOrdersShopsAsync()
    {
        try
        {
            var list = await _shopee.ListOrdersShopsAsync();
            return (list, null);
        }
        catch (Exception ex)
        {
            return (null, "Không đọc được danh sách shop bên check đơn trên Hub: " + ex.Message);
        }
    }

    private void ApplyOrdersShops(IReadOnlyList<SellerShopOrdersShop>? list, string? error)
    {
        if (error is not null || list is null)
        {
            OrdersShopError = error ?? "Không đọc được danh sách shop bên check đơn trên Hub.";
            _ordersShopsLoadFailed = true;
            return;
        }
        OrdersShops.Clear();
        foreach (var o in list.OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)) OrdersShops.Add(new OrdersShopRow(o));
        OrdersShopError = "";
        _ordersShopsLoadFailed = false;
        _ordersShopsLoadedOnce = true;
    }

    /// <summary>Lấy số SP đang đăng / hạn mức mà app check đơn báo qua Hub, từ shop check đơn đã ghép với <paramref name="shop"/>, đặt vào dòng tóm tắt. Chưa ghép / chưa có số ⇒ xoá (dòng quay về số Hub đếm).</summary>
    private void ApDungSoShopeeBao(HubShopRow shop)
    {
        var o = shop.OrdersShopId is { } id ? OrdersShops.FirstOrDefault(x => x.Id == id)?.Shop : null;
        if (o?.ProductCount is null) shop.DatSoShopeeBao(null, null, null);
        else shop.DatSoShopeeBao(o.ProductCount, o.ProductLimit, o.ProductCountAt);
    }

    /// <summary>Đặt ô chọn + dòng gợi ý / nhắc theo shop đang xem (không lưu gì lên Hub).</summary>
    private void SyncOrdersPick()
    {
        var shop = SelectedHubShop;
        var picked = shop?.OrdersShopId is { } id ? OrdersShops.FirstOrDefault(o => o.Id == id) : null;
        PickedOrdersShop = picked;
        SuggestedOrdersShop = null;
        ClearOrdersShopCommand.NotifyCanExecuteChanged();
        if (shop is null) { OrdersLinkText = ""; return; }
        if (shop.OrdersShopId is { } linked)
        {
            OrdersLinkText = picked is not null ? $"Đang ghép với shop check đơn: {picked.Display}."
                : _ordersShopsLoadFailed ? $"Đang ghép với shop check đơn id {linked} — chưa tải được danh sách shop check đơn nên chưa hiện được tên."
                : $"Đang ghép với shop check đơn id {linked} (không còn trong danh sách của Hub).";
            return;
        }
        if (_ordersShopsLoadFailed)
        {
            OrdersLinkText = "Chưa ghép shop bên check đơn — chưa tải được danh sách shop check đơn nên chưa chọn / gợi ý được.";
            return;
        }
        var hits = GoiYShopCheckDon.GoiY(shop.Info.Name, OrdersShops.Select(o => o.Shop));
        if (hits.Count == 1)
        {
            SuggestedOrdersShop = OrdersShops.First(o => o.Id == hits[0].Id);
            OrdersLinkText = $"Chưa ghép. Gợi ý: shop check đơn \"{SuggestedOrdersShop.Display}\" trùng tên — bấm \"Dùng gợi ý\" để ghép (có hỏi xác nhận).";
        }
        else
        {
            OrdersLinkText = "Chưa ghép shop bên check đơn — chọn trong ô bên cạnh rồi bấm \"Ghép\" để biết SP nào bán được, SP nào không.";
        }
    }

    private bool CanLinkOrdersShop() =>
        !IsSavingOrdersShop && PickedOrdersShop is { } p && SelectedHubShop is { } s && p.Id != s.OrdersShopId;

    private bool CanUseSuggestedOrdersShop() => !IsSavingOrdersShop && SuggestedOrdersShop is not null;

    private bool CanClearOrdersShop() => !IsSavingOrdersShop && SelectedHubShop?.OrdersShopId is not null;

    /// <summary>Nút "Ghép": ghép shop đang xem với shop đang chọn trong ô — hỏi xác nhận (áp dụng cho mọi máy) rồi mới lưu lên Hub.</summary>
    [RelayCommand(CanExecute = nameof(CanLinkOrdersShop))]
    private Task LinkOrdersShopAsync() => RequestOrdersShopAsync(PickedOrdersShop);

    /// <summary>Nút "Dùng gợi ý": như "Ghép" nhưng với shop được gợi ý — cũng phải qua hộp xác nhận.</summary>
    [RelayCommand(CanExecute = nameof(CanUseSuggestedOrdersShop))]
    private Task UseSuggestedOrdersShopAsync() => RequestOrdersShopAsync(SuggestedOrdersShop);

    /// <summary>Nút "Bỏ ghép": cũng hỏi xác nhận (áp dụng cho mọi máy).</summary>
    [RelayCommand(CanExecute = nameof(CanClearOrdersShop))]
    private Task ClearOrdersShopAsync() => RequestOrdersShopAsync(null);

    /// <summary>Hỏi xác nhận rồi lưu ghép. Không xác nhận → không làm gì (ô chọn tạm giữ nguyên).</summary>
    private async Task RequestOrdersShopAsync(OrdersShopRow? target)
    {
        if (IsSavingOrdersShop || SelectedHubShop is not { } shop) return;
        var question = target is null
            ? $"Bỏ ghép \"{shop.Name}\" khỏi shop check đơn? Áp dụng cho mọi máy."
            : $"Ghép \"{shop.Name}\" với \"{target.Display}\"? Áp dụng cho mọi máy.";
        // Shop check đơn đã ghép với shop bán khác: báo trước (không chặn) — nhiều shop bán chung một shop check đơn thường là ghép nhầm.
        if (target is not null && HubShops.Where(h => h.OrdersShopId == target.Id && h.ShopId != shop.ShopId).Select(h => h.Name).ToList() is { Count: > 0 } khac)
            question += $"\n\nLưu ý: shop check đơn này đang ghép với {khac.Count} shop bán khác: {string.Join(", ", khac)}. " +
                        "Ghép nhiều shop bán vào một shop check đơn thường là ghép nhầm.";
        if (!_confirm(question)) return;
        await SaveOrdersShopAsync(shop, target);
    }

    /// <summary>Lưu ghép lên Hub (mỗi lúc một PUT); xong thì đọc lại số liệu bán. Hub từ chối → báo lỗi, ô chọn quay về giá trị đã lưu.</summary>
    internal async Task SaveOrdersShopAsync(HubShopRow shop, OrdersShopRow? target)
    {
        if (IsSavingOrdersShop) return;
        IsSavingOrdersShop = true;
        try
        {
            await _shopee.SetOrdersShopAsync(shop.ShopId, target?.Id);
        }
        catch (Exception ex)
        {
            OrdersShopError = $"Không lưu được ghép shop: {ex.Message}";
            if (ReferenceEquals(shop, SelectedHubShop)) SyncOrdersPick();
            return;
        }
        finally { IsSavingOrdersShop = false; }
        OrdersShopError = "";
        shop.OrdersShopId = target?.Id;
        ApDungSoShopeeBao(shop);
        Log(target is null ? $"{shop.Name}: bỏ ghép shop check đơn." : $"{shop.Name}: ghép với shop check đơn {target.Display}.");
        if (!ReferenceEquals(shop, SelectedHubShop)) return;
        _salesLoad++;                                        // số liệu của lần ghép cũ không còn dùng được
        _salesCts?.Cancel();
        SetSales(null, "", loading: target is not null, loadingDays: UnsoldDays);
        SyncOrdersPick();
        OnPropertyChanged(nameof(UnsoldControlsEnabled));
        ApplyShopeeFilter();
        await LoadSalesForAsync(shop);
    }

    /// <summary>Đọc lại số liệu bán khi mốc ngày của bộ lọc đổi (Hub tính khoảng trống đơn + tỉ lệ khớp theo cửa sổ N ngày) hoặc khi vừa bật lọc.</summary>
    private void EnsureSalesForDays(bool debounce = false)
    {
        if (!UnsoldFilterOn || SelectedHubShop is not { OrdersShopId: not null } shop || UnsoldDays is not { } days) return;
        if (_salesLoading && _salesLoadingDays == days) return;            // đang đọc (hoặc đợi debounce) ĐÚNG mốc này: để nó chạy
        if (!_salesLoading && _salesInfo?.WindowDays == days) return;      // đã có số liệu đúng mốc, không có lượt nào chạy: xong
        if (_salesLoading && _salesInfo?.WindowDays == days)
        {
            // Đang đọc (hoặc đợi debounce) cho mốc KHÁC mà user quay lại mốc của số liệu đang có: huỷ lượt đó, dùng lại số liệu có sẵn —
            // không để lượt kia về sau đè lên bằng số liệu của mốc khác (lưới rỗng mãi).
            _salesLoad++;
            _salesCts?.Cancel();
            SetSales(_salesInfo, _salesError);
            ApplyShopeeFilter();
            return;
        }
        _ = LoadSalesForAsync(shop, debounce);                             // mốc khác hẳn: lượt mới tự huỷ lượt trước (tăng bộ đếm + huỷ token)
    }

    /// <summary>Đọc số liệu bán của shop cho mốc ngày đang chọn. Kết quả chỉ được nhận khi lượt này là lượt MỚI NHẤT, shop vẫn đang xem,
    /// và <c>OrdersShopId</c> của phản hồi trùng shop check đơn đang ghép — không thì bỏ.</summary>
    private async Task LoadSalesForAsync(HubShopRow shop, bool debounce = false)
    {
        var ticket = ++_salesLoad;
        _salesCts?.Cancel();                                 // dừng thật lượt trước (Hub dừng quét đơn khi nhận huỷ)
        var cts = _salesCts = new CancellationTokenSource();
        var ct = cts.Token;
        if (shop.OrdersShopId is not { } linked)
        {
            if (ReferenceEquals(shop, SelectedHubShop)) { SetSales(null, ""); ApplyShopeeFilter(); }
            return;
        }
        var days = UnsoldDays;
        SetSales(_salesInfo, _salesError, loading: true, loadingDays: days);
        if (ReferenceEquals(shop, SelectedHubShop)) ApplyShopeeFilter();
        if (debounce)
        {
            try { await _delay(TimeSpan.FromMilliseconds(DebounceDocSoLieuBanMs), ct); }
            catch (OperationCanceledException) { return; }           // có lượt mới hơn: lượt này dừng, không đọc Hub
            if (ticket != _salesLoad) return;
        }
        SellerShopSalesResponse? info = null;
        var error = "";
        try { info = await _shopee.GetSalesAsync(shop.ShopId, days, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) { error = "không đọc được số liệu bán từ Hub: " + ex.Message; }
        if (ticket != _salesLoad || !ReferenceEquals(shop, SelectedHubShop)) return;
        if (info is not null && info.OrdersShopId != shop.OrdersShopId)
        {
            error = $"Hub trả số liệu của shop check đơn {info.OrdersShopId} nhưng app đang ghép {linked} — bấm \"Làm mới\".";
            info = null;
        }
        SetSales(info, error);
        ApplyShopeeFilter();
        // Chốt: số liệu vừa nhận không phải của mốc ngày user đang chọn (mốc đã đổi mà lượt này không bị thay) → không dùng cho lọc (khối chặn
        // đã giữ lưới rỗng vì WindowDays lệch), đọc lại theo mốc hiện tại. Chỉ khi mốc ĐÃ ĐỔI so với lúc gửi — Hub cũ không trả WindowDays không gây vòng lặp.
        if (info?.WindowDays is not null && UnsoldDays != days && info.WindowDays != UnsoldDays) EnsureSalesForDays();
    }

    private void SetSales(SellerShopSalesResponse? info, string error, bool loading = false, int? loadingDays = null)
    {
        _salesInfo = info;
        _salesError = error;
        _salesLoading = loading;
        _salesLoadingDays = loading ? loadingDays : null;
        var map = new Dictionary<long, SellerShopSaleItem>();
        if (info?.Items is { } items) foreach (var i in items) map.TryAdd(i.ItemId, i);
        _sales = map;
        OnPropertyChanged(nameof(CanUseUnsoldFilter));
        OnPropertyChanged(nameof(UnsoldDisabledHint));
        OnPropertyChanged(nameof(UnsoldControlsEnabled));
    }

    /// <summary>dd/MM/yyyy giờ địa phương.</summary>
    internal static string DayText(DateTimeOffset at) => at.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>Dựng lại lưới theo tab + ô tìm + lọc SKU trùng; cập nhật số trên các tab.</summary>
    private void ApplyShopeeFilter()
    {
        var active = _shopeeAll.Where(p => p.GoneAt is null).ToList();
        // SKU trùng: SP "Đã xoá bởi Shopee" (violation / deleted) đã không còn trên shop nên KHÔNG chiếm SKU; tạm khoá + hạn chế hiển thị vẫn tính.
        var dupSkus = active.Where(ChiemSku).Where(p => !string.IsNullOrWhiteSpace(p.ParentSku)).GroupBy(p => SkuKey(p.ParentSku!), StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        bool Dup(SellerShopProduct p) => p.GoneAt is null && ChiemSku(p) && !string.IsNullOrWhiteSpace(p.ParentSku) && dupSkus.Contains(SkuKey(p.ParentSku));
        long? Source(SellerShopProduct p) =>
            !string.IsNullOrWhiteSpace(p.ParentSku) && _sourceSkus.TryGetValue(SkuKey(p.ParentSku), out var src) ? src : null;
        IEnumerable<SellerShopProduct> tabGoc = ShopeeTab switch
        {
            ShopeeProductTab.Live => active.Where(p => p.Status == SellerShopStatuses.Live),
            ShopeeProductTab.Draft => active.Where(p => p.Status == SellerShopStatuses.Draft),
            ShopeeProductTab.Violation => active.Where(LaViPham),   // gồm SP live bị cờ Hạn chế hiển thị (vẫn nằm cả ở tab Đang hoạt động)
            ShopeeProductTab.Reviewing => active.Where(p => p.Status == SellerShopStatuses.Reviewing),
            ShopeeProductTab.Gone => _shopeeAll.Where(p => p.GoneAt is not null),
            _ => active,
        };
        var tabGocSo = tabGoc.Count();                       // số SP của tab TRƯỚC mọi bộ lọc phụ — để giải thích lưới rỗng
        var locConViPham = ShopeeTab == ShopeeProductTab.Violation && ShopeeViolationSub.Length > 0;
        IEnumerable<SellerShopProduct> rows = locConViPham ? tabGoc.Where(p => p.ViolationType == ShopeeViolationSub) : tabGoc;
        if (ShopeeDuplicatesOnly) rows = rows.Where(Dup);
        if (!string.IsNullOrWhiteSpace(ShopeeNameFilter)) rows = rows.Where(p => PhanTrangSp.KhopTen(p.Name, ShopeeNameFilter));
        if (!string.IsNullOrWhiteSpace(ShopeeSkuFilter)) rows = rows.Where(p => PhanTrangSp.KhopSku(p.ParentSku, p.ItemId, Source(p), ShopeeSkuFilter));
        // GĐ15: lọc "không bán được trong N ngày" chồng lên tab / ô tìm (kết quả luôn là SP đang hoạt động). Bật lọc mà KHÔNG áp được
        // (chưa ghép, đang đọc, lỗi, ngày sai…) thì lưới RỖNG kèm lý do — không quay về hiện toàn bộ SP.
        KetQuaLocKhongBan? unsold = null;
        var block = UnsoldFilterOn ? UnsoldBlockReason : null;
        // "Không bán được" chỉ có nghĩa với SP đang hoạt động ⇒ CHỈ ẩn dòng ở tab Đang hoạt động / Tất cả; tab khác (Vi phạm, Bản nháp, Chờ duyệt, Không còn) KHÔNG bị lọc này làm rỗng.
        var locAnDong = UnsoldFilterOn && ShopeeTab is ShopeeProductTab.Live or ShopeeProductTab.All;
        HashSet<long>? unsoldIds = null;
        if (UnsoldFilterOn)
        {
            if (block is null)
            {
                unsold = LocSpKhongBanDuoc.Loc(_shopeeAll, _sales, UnsoldDays!.Value, _now());
                unsoldIds = unsold.KhongBanDuoc.Select(p => p.ItemId).ToHashSet();
                if (locAnDong) rows = rows.Where(p => unsoldIds.Contains(p.ItemId));
            }
            else if (locAnDong) rows = [];
        }
        UpdateUnsoldTexts(unsold, block);
        // GĐ15 đợt 2: tập chọn xoá chỉ có nghĩa khi lọc đang áp được; SP không còn trong lưới (hết đạt / bị ô tìm, tab che) tự bỏ khỏi tập.
        var shown = rows.ToList();
        // Đợt 2b: chế độ thủ công (lọc tắt, đang xem một shop) cũng giữ tập chọn — chỉ SP tick được (đang hoạt động, chưa mất) và đang hiện trên lưới.
        // Xoá nhiều SP qua check đơn: lựa chọn GIỮ qua bộ lọc / tab / trang — chỉ rơi SP không còn xoá được (hết đạt "không bán được", đã mất, không còn đang hoạt động), KHÔNG rơi vì bị bộ lọc ẩn.
        var cheDoChon = UnsoldFilterOn ? block is null : SelectedHubShop is not null;
        if (cheDoChon)
        {
            IEnumerable<SellerShopProduct> hopLe = UnsoldFilterOn ? unsold!.KhongBanDuoc : _shopeeAll;
            _selectedUnsold.IntersectWith(hopLe.Where(LaSpXoaDuoc).Select(p => p.ItemId));
        }
        else _selectedUnsold.Clear();
        if (_chiXemDaChon)                                   // "Xem đã chọn": lưới chỉ hiện SP đã chọn (bất kể tab / ô tìm / lọc SKU); hết chọn thì tự thoát chế độ xem
        {
            if (!cheDoChon || _selectedUnsold.Count == 0) { _chiXemDaChon = false; OnPropertyChanged(nameof(ChiXemDaChon)); }
            else shown = _shopeeAll.Where(p => _selectedUnsold.Contains(p.ItemId)).ToList();
        }
        _filteredIds = shown.Select(p => p.ItemId).ToHashSet();
        _filteredRows = shown.Select(p => new ShopeeProductRow(p, Source(p), Dup(p), _sales.GetValueOrDefault(p.ItemId), _selectedUnsold.Contains(p.ItemId), OnRowSelectChanged, IsDeleteBusy)
            { NgoaiKetQuaLoc = unsoldIds is not null && !unsoldIds.Contains(p.ItemId) }).ToList();
        CapNhatChuLuoiTrong(shown.Count, tabGocSo, locConViPham, locAnDong, block);
        ShowPage();                                          // lưới chỉ giữ trang hiện tại; lựa chọn nằm ở _selectedUnsold nên không mất khi sang trang
        var dang = SpDangTai;                                // đang đọc: chưa biết số → "…" chứ không phải 0
        ShopeeTabAllText = $"Tất cả ({(dang ? "…" : active.Count.ToString())})";
        ShopeeTabLiveText = $"Đang hoạt động ({(dang ? "…" : active.Count(p => p.Status == SellerShopStatuses.Live).ToString())})";
        ShopeeTabDraftText = $"Bản nháp ({(dang ? "…" : active.Count(p => p.Status == SellerShopStatuses.Draft).ToString())})";
        ShopeeTabGoneText = $"Không còn ({(dang ? "…" : (_shopeeAll.Count - active.Count).ToString())})";
        ShopeeTabViolationText = $"Vi phạm ({(dang ? "…" : active.Count(LaViPham).ToString())})";
        ShopeeTabReviewingText = $"Chờ duyệt ({(dang ? "…" : active.Count(p => p.Status == SellerShopStatuses.Reviewing).ToString())})";
        CapNhatViolationSubTexts(active, dang);
        CapNhatCotHienThi(shown, _chiXemDaChon);
    }

    /// <summary>Dòng giải thích khi lưới RỖNG mà tab vẫn có SP (ví dụ tab "Vi phạm (72)" nhưng lưới trống): nói bộ lọc nào đang ẩn. Rỗng = không cần giải thích.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLuoiTrongText))]
    private string _luoiTrongText = "";

    public bool HasLuoiTrongText => LuoiTrongText.Length > 0;

    private void CapNhatChuLuoiTrong(int dangHien, int tabGocSo, bool locConViPham, bool locAnDong, string? block)
    {
        if (dangHien > 0 || tabGocSo == 0 || SpDangTai || _chiXemDaChon) { LuoiTrongText = ""; return; }
        var an = new List<string>();
        if (locConViPham) an.Add($"lọc loại vi phạm \"{SellerShopViolationTypes.Ten(ShopeeViolationSub)}\"");
        if (ShopeeDuplicatesOnly) an.Add("Lọc SP trùng SKU");
        if (!string.IsNullOrWhiteSpace(ShopeeNameFilter)) an.Add($"ô tìm Tên \"{ShopeeNameFilter.Trim()}\"");
        if (!string.IsNullOrWhiteSpace(ShopeeSkuFilter)) an.Add($"ô tìm SKU \"{ShopeeSkuFilter.Trim()}\"");
        if (locAnDong) an.Add(block is null ? "Lọc SP không bán được" : "Lọc SP không bán được (chưa áp được: " + block + ")");
        LuoiTrongText = an.Count == 0 ? "" : $"Tab này có {tabGocSo:N0} SP nhưng đang bị ẩn hết do: {string.Join("; ", an)}. Tắt bộ lọc đó để xem.";
    }

    /// <summary>Đổ trang hiện tại (đã kẹp) từ <see cref="_filteredRows"/> vào <see cref="ShopeeProducts"/> + cập nhật chữ trang / tổng / nút.</summary>
    private void ShowPage()
    {
        var page = PhanTrangSp.KepTrang(ShopeePage, _filteredRows.Count, ShopeePageSize);
        if (page != ShopeePage) ShopeePage = page;
        ShopeeProducts.Clear();
        foreach (var row in PhanTrangSp.Cat(_filteredRows, page, ShopeePageSize)) ShopeeProducts.Add(row);
        ShopeePageText = SpDangTai ? "Trang … / …" : $"Trang {page} / {ShopeePageCount}";
        ShopeeTotalText = SpDangTai ? "… SP" : $"{_filteredRows.Count:N0} SP";
        XuatLuoiCommand.NotifyCanExecuteChanged();           // nút Xuất Excel: bật khi lưới có dòng
        PrevPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        OnDeleteSelectionChanged();
    }

    /// <summary>Dòng tổng + các cảnh báo dữ liệu của bộ lọc "Không bán được trong" + cờ <see cref="CoCanhBaoDuLieu"/>.</summary>
    private void UpdateUnsoldTexts(KetQuaLocKhongBan? r, string? block)
    {
        string summary = "", warning = "";
        var co = false;
        if (UnsoldFilterOn && block is not null)
        {
            summary = "Chưa có số liệu bán — không lọc được: " + block;
            co = true;
        }
        else if (r is not null)
        {
            var n = UnsoldDays!.Value;
            summary = $"{r.KhongBanDuoc.Count:N0} / {r.DangHoatDong:N0} SP đang hoạt động không bán được trong {n} ngày" +
                      (r.KhongCoSku > 0 ? $" · {r.KhongCoSku:N0} SP không có SKU — không xét" : "") +
                      (r.CoDonKhongRoGio > 0 ? $" · {r.CoDonKhongRoGio:N0} SP có đơn nhưng không rõ giờ — không xét" : "") +
                      (r.TenKhongChuaDungSku > 0 ? $" · {r.TenKhongChuaDungSku:N0} SP tên không chứa đúng SKU — không xét" : "");
            var ds = LocSpKhongBanDuoc.CanhBaoDuLieuCoLoai(_salesInfo!, n, _now(), SelectedHubShop?.Name);
            warning = string.Join("\n", ds.Select(c => c.Chu));
            co = ds.Count > 0;
        }
        UnsoldSummary = summary;
        UnsoldWarning = warning;
        if (_coCanhBaoDuLieu != co)
        {
            _coCanhBaoDuLieu = co;
            OnPropertyChanged(nameof(CoCanhBaoDuLieu));
        }
    }

    [RelayCommand]
    private void OpenShopeeProduct(ShopeeProductRow? row)
    {
        if (row is null) return;
        _shopee.OpenUrl(row.Url, SelectedHubShop?.ShopId ?? 0);
    }
}
