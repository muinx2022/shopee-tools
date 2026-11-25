using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Coordination;
using Shopee.Upload.Forms;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>Hai màn của app (GĐ10b).</summary>
public enum AppScreen { ShopeeSync, Config }

/// <summary>Một shop Shopee đã đồng bộ lên Hub: dòng ở cột trái màn "Đồng bộ Shopee" và mục của ô chọn gắn shop ở màn cấu hình.</summary>
public sealed partial class HubShopRow(SellerShopInfo info, DateTimeOffset now) : ObservableObject
{
    /// <summary>Đồng bộ cuối cũ hơn chừng này thì cảnh báo.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);

    public SellerShopInfo Info { get; } = info;

    public long ShopId => Info.ShopId;

    public string Name => string.IsNullOrWhiteSpace(Info.Name) ? "(không tên)" : Info.Name!;

    /// <summary>Tên + shop_id + lần đồng bộ (ô chọn ở màn cấu hình).</summary>
    public string Display => $"{Name} · {ShopId}" + (Info.LastSyncAt is { } at ? $" · đồng bộ {BatchRow.Short(at)}" : " · chưa chốt lượt nào");

    public string LastSyncText => Info.LastSyncAt is { } at ? $"Đồng bộ {BatchRow.Short(at)}" : "Chưa chốt lượt đồng bộ nào";

    /// <summary>Chưa đồng bộ, hoặc lần cuối đã quá <see cref="StaleAfter"/>.</summary>
    public bool IsStale { get; } = info.LastSyncAt is not { } last || now - last > StaleAfter;

    public string StaleText => IsStale ? (Info.LastSyncAt is null ? "chưa đồng bộ" : "quá 24 giờ — nên đồng bộ lại") : "";

    public long ActiveCount => Info.Counts.Values.Sum();

    public string CountsText =>
        $"Đang hoạt động {Count(SellerShopStatuses.Live)} · Bản nháp {Count(SellerShopStatuses.Draft)} · Không còn {Info.GoneCount}" +
        (Info.DuplicateSkuCount > 0 ? $" · SKU trùng {Info.DuplicateSkuCount}" : "");

    public bool HasDuplicates => Info.DuplicateSkuCount > 0;

    /// <summary>Shop trong app đang gắn shop này, hoặc "chưa gắn".</summary>
    [ObservableProperty] private string _linkedText = "chưa gắn";

    private long Count(string status) => Info.Counts.TryGetValue(status, out var n) ? n : 0;
}

/// <summary>Tab trạng thái của màn "Đồng bộ Shopee". <see cref="All"/> = mọi SP CÒN trên shop.</summary>
public enum ShopeeProductTab { All, Live, Draft, Gone }

/// <summary>Một dòng của lưới SP trên Shopee.</summary>
public sealed class ShopeeProductRow(SellerShopProduct p, long? sourceItemId, bool duplicateSku)
{
    public SellerShopProduct Product { get; } = p;

    public long ItemId => Product.ItemId;

    public string Name => Product.Name ?? "";

    public string Sku => Product.ParentSku ?? "";

    /// <summary>itemId SP nguồn tra ngược từ SKU trong file Excel nguồn của shop app đang gắn; rỗng = không thấy.</summary>
    public string SourceItemId => sourceItemId?.ToString(CultureInfo.InvariantCulture) ?? "";

    public bool IsGone => Product.GoneAt is not null;

    /// <summary>Có SP CÒN khác trên cùng shop cùng SKU (trim, không phân biệt hoa thường) — đẩy trùng từ trước.</summary>
    public bool DuplicateSku { get; } = duplicateSku;

    public string DuplicateText => DuplicateSku ? "TRÙNG" : "";

    public string StatusText => IsGone ? $"không còn ({MainViewModel.ShopeeStatusName(Product.Status)})" : MainViewModel.ShopeeStatusName(Product.Status);

    public string Price => Product.PriceMin is not { } min ? ""
        : Product.PriceMax is { } max && max != min ? $"{min:N0}–{max:N0}" : $"{min:N0}";

    public string Stock => Product.Stock?.ToString("N0", CultureInfo.InvariantCulture) ?? "";

    public string Created => Product.CreatedAt is { } at ? BatchRow.Short(at) : "";

    public string Modified => Product.ModifiedAt is { } at ? BatchRow.Short(at) : "";

    public string Synced => BatchRow.Short(Product.SyncedAt);

    /// <summary>Trang sửa SP trên Seller Centre (bản nháp có đường riêng).</summary>
    public string Url => MainViewModel.SellerCentreUrl(Product);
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

    /// <summary>Shop (Id) app đã TỰ gắn shop_id trong phiên chạy này — không tự gắn lại lần nữa (user xoá trắng thì để trắng).</summary>
    private readonly HashSet<string> _autoLinked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Đang đặt ô chọn theo shop đã gắn (không phải user chọn) — không gắn lại.</summary>
    private bool _syncingPick;

    // ─────────────── chọn màn ───────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSyncScreen), nameof(IsConfigScreen), nameof(ShowExportPanel))]
    private AppScreen _screen = AppScreen.Config;

    /// <summary>Thanh "Xuất xlsx" chỉ hiện ở màn cấu hình (app GĐ8).</summary>
    public bool ShowExportPanel => ShowExportFeatures && IsConfigScreen;

    public bool IsSyncScreen { get => Screen == AppScreen.ShopeeSync; set { if (value) Screen = AppScreen.ShopeeSync; } }

    public bool IsConfigScreen { get => Screen == AppScreen.Config; set { if (value) Screen = AppScreen.Config; } }

    private bool _loadingScreen;

    partial void OnScreenChanged(AppScreen value)
    {
        if (!_loadingScreen) _uiState.SaveScreen(value.ToString());
    }

    // ─────────────── dữ liệu ───────────────

    /// <summary>Các shop đã đồng bộ trên Hub (cột trái màn 1, ô chọn gắn shop ở màn 2).</summary>
    public ObservableCollection<HubShopRow> HubShops { get; } = [];

    public ObservableCollection<ShopeeProductRow> ShopeeProducts { get; } = [];

    /// <summary>Shop đang xem ở màn "Đồng bộ Shopee".</summary>
    [ObservableProperty] private HubShopRow? _selectedHubShop;

    /// <summary>Chọn trong ô "shop đã đồng bộ" ở màn cấu hình → gắn shop_id đó cho shop đang chọn.</summary>
    [ObservableProperty] private HubShopRow? _pickedShopeeShop;

    [ObservableProperty] private string _shopeeShopsStatus = "";
    [ObservableProperty] private string _shopeeProductsStatus = "";
    [ObservableProperty] private string _shopeeLinkedText = "";

    /// <summary>Dòng tóm tắt dưới ô shop_id (màn cấu hình): "Đã đồng bộ lúc …, N SP".</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ViewLinkedShopeeShopCommand))]
    private string _linkedSyncSummary = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShopeeTabAll), nameof(IsShopeeTabLive), nameof(IsShopeeTabDraft), nameof(IsShopeeTabGone))]
    private ShopeeProductTab _shopeeTab = ShopeeProductTab.All;

    /// <summary>Lọc "Chỉ SKU trùng" (trong tab đang chọn).</summary>
    [ObservableProperty] private bool _shopeeDuplicatesOnly;

    /// <summary>Ô tìm theo tên / SKU / itemId (mới hoặc gốc), không phân biệt hoa thường.</summary>
    [ObservableProperty] private string _shopeeSearch = "";

    [ObservableProperty] private string _shopeeTabAllText = "Tất cả";
    [ObservableProperty] private string _shopeeTabLiveText = "Đang hoạt động";
    [ObservableProperty] private string _shopeeTabDraftText = "Bản nháp";
    [ObservableProperty] private string _shopeeTabGoneText = "Không còn";

    public string SyncHintText => SyncHint;

    public bool IsShopeeTabAll { get => ShopeeTab == ShopeeProductTab.All; set { if (value) ShopeeTab = ShopeeProductTab.All; } }
    public bool IsShopeeTabLive { get => ShopeeTab == ShopeeProductTab.Live; set { if (value) ShopeeTab = ShopeeProductTab.Live; } }
    public bool IsShopeeTabDraft { get => ShopeeTab == ShopeeProductTab.Draft; set { if (value) ShopeeTab = ShopeeProductTab.Draft; } }
    public bool IsShopeeTabGone { get => ShopeeTab == ShopeeProductTab.Gone; set { if (value) ShopeeTab = ShopeeProductTab.Gone; } }

    partial void OnShopeeTabChanged(ShopeeProductTab value) => ApplyShopeeFilter();

    partial void OnShopeeDuplicatesOnlyChanged(bool value) => ApplyShopeeFilter();

    partial void OnShopeeSearchChanged(string value) => ApplyShopeeFilter();

    partial void OnSelectedHubShopChanged(HubShopRow? value)
    {
        _shopeeAll = [];
        ApplyShopeeFilter();
        _ = RefreshShopeeProductsAsync();
    }

    private void InitShopee(IShopeeShopsService? shopee, UploadUiState? uiState, Func<DateTimeOffset>? now)
    {
        _shopee = shopee ?? DisabledShopeeShopsService.Instance;
        _uiState = uiState ?? new UploadUiState(null);
        if (now is not null) _now = now;
        // Nhớ màn đang mở; lần đầu (chưa lưu) mở màn cấu hình.
        _loadingScreen = true;
        // App còn phần trình duyệt (GĐ5) thì không có màn đồng bộ — luôn màn cấu hình.
        try { Screen = ShowExportFeatures && Enum.TryParse<AppScreen>(_uiState.LoadScreen(), out var saved) ? saved : AppScreen.Config; }
        finally { _loadingScreen = false; }
        _ = RefreshShopeeShopsAsync();
    }

    /// <summary>Tên tab của trạng thái Hub lưu.</summary>
    internal static string ShopeeStatusName(string status) => status switch
    {
        SellerShopStatuses.Live => "Đang hoạt động",
        SellerShopStatuses.Draft => "Bản nháp",
        _ => status,
    };

    internal static string SellerCentreUrl(SellerShopProduct p) =>
        p.Status == SellerShopStatuses.Draft
            ? $"https://banhang.shopee.vn/portal/product/unpublished/{p.ItemId.ToString(CultureInfo.InvariantCulture)}"
            : $"https://banhang.shopee.vn/portal/product/{p.ItemId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>shop_id đang gắn của một shop trong app (đọc từ form); null = chưa gắn / ô sai.</summary>
    private static long? LinkedShopId(AccountForm? f) =>
        f is not null && long.TryParse(f.ShopeeShopId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static string SkuKey(string sku) => sku.Trim().ToUpperInvariant();

    // ─────────────── màn cấu hình: gắn shop ───────────────

    partial void OnPickedShopeeShopChanged(HubShopRow? value)
    {
        if (_syncingPick || value is null || Selected is not { } f) return;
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
    }

    private bool CanViewLinkedShopeeShop() => LinkedSyncSummary.Length > 0;

    /// <summary>Nút "Xem" dưới ô shop_id: sang màn "Đồng bộ Shopee" và chọn đúng shop đang gắn.</summary>
    [RelayCommand(CanExecute = nameof(CanViewLinkedShopeeShop))]
    private void ViewLinkedShopeeShop()
    {
        var id = LinkedShopId(Selected);
        if (HubShops.FirstOrDefault(s => s.ShopId == id) is not { } shop) return;
        SelectedHubShop = shop;
        Screen = AppScreen.ShopeeSync;
    }

    // ─────────────── đọc Hub ───────────────

    /// <summary>Đọc lại danh sách shop đã đồng bộ (giữ shop đang xem), rồi gợi ý gắn cho shop CHƯA gắn: tên shop Shopee (Hub) trùng
    /// <c>ShopeeLogin</c> hoặc nhãn (không phân biệt hoa thường) và chỉ đúng MỘT shop khớp → tự điền + báo (chưa lưu). Mỗi shop chỉ được
    /// tự điền MỘT lần trong một phiên chạy app — user xoá trắng thì không điền lại. Nhiều / không khớp → để user chọn.</summary>
    [RelayCommand]
    internal async Task RefreshShopeeShopsAsync()
    {
        IReadOnlyList<SellerShopInfo> shops;
        try { shops = await _shopee.ListShopsAsync(); }
        catch (Exception ex)
        {
            ShopeeShopsStatus = "Không đọc được shop đã đồng bộ trên Hub: " + ex.Message;
            return;
        }
        var keep = SelectedHubShop?.ShopId;
        var now = _now();
        HubShops.Clear();
        foreach (var s in shops.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)) HubShops.Add(new HubShopRow(s, now));
        var matched = new List<string>();
        foreach (var f in Accounts.Where(a => a.ShopeeShopId.Trim().Length == 0 && !_autoLinked.Contains(a.Id)))
        {
            var keys = new[] { f.ShopeeLogin, f.Label }.Select(k => k.Trim()).Where(k => k.Length > 0).ToList();
            var hits = shops.Where(s => s.Name is { } n && keys.Any(k => string.Equals(k, n.Trim(), StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (hits.Count != 1) continue;
            _autoLinked.Add(f.Id);
            f.ShopeeShopId = hits[0].ShopId.ToString(CultureInfo.InvariantCulture);
            matched.Add($"{f.DisplayName} → {hits[0].Name} ({hits[0].ShopId})");
        }
        ShopeeShopsStatus = $"{shops.Count} shop đã đồng bộ trên Hub (cập nhật {now.ToLocalTime():HH:mm:ss})." +
                            (matched.Count > 0 ? $" Tự gắn theo tên: {string.Join("; ", matched)} — bấm Lưu để giữ." : "");
        foreach (var m in matched) Log($"Tự gắn shop Shopee theo tên: {m} (chưa lưu).");
        UpdateLinkedText();
        var again = HubShops.FirstOrDefault(s => s.ShopId == keep) ?? HubShops.FirstOrDefault();
        if (!ReferenceEquals(again, SelectedHubShop)) SelectedHubShop = again;
    }

    /// <summary>Nút "Làm mới" của màn "Đồng bộ Shopee": danh sách shop rồi SP của shop đang xem.</summary>
    [RelayCommand]
    internal async Task RefreshSyncScreenAsync()
    {
        var before = SelectedHubShop;
        await RefreshShopeeShopsAsync();
        // Shop đang xem không đổi (cùng shop) thì việc chọn lại không chạy → tự đọc lại SP.
        if (SelectedHubShop is not null && before is not null && SelectedHubShop.ShopId == before.ShopId) await RefreshShopeeProductsAsync();
    }

    /// <summary>SP của shop đang xem (kể cả đã mất) + bảng SKU → itemId gốc từ file Excel nguồn của shop app đang gắn shop đó.</summary>
    [RelayCommand]
    internal async Task RefreshShopeeProductsAsync()
    {
        var mine = ++_shopeeLoad;
        if (SelectedHubShop is not { } shop)
        {
            _shopeeAll = [];
            ApplyShopeeFilter();
            ShopeeProductsStatus = HubShops.Count == 0 ? "Chưa có shop nào đồng bộ trên Hub." : "";
            return;
        }
        ShopeeProductsStatus = "Đang đọc từ Hub…";
        IReadOnlyList<SellerShopProduct> products;
        try { products = await _shopee.ListProductsAsync(shop.ShopId); }
        catch (Exception ex)
        {
            if (mine == _shopeeLoad) ShopeeProductsStatus = "Không đọc được SP trên Shopee từ Hub: " + ex.Message;
            return;
        }
        var skus = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var sourceNote = "";
        if (Accounts.FirstOrDefault(a => LinkedShopId(a) == shop.ShopId) is { } f && f.WorkbookPath.Trim().Length > 0 && f.Sheet.Trim().Length > 0)
        {
            try
            {
                foreach (var (sku, id) in await _shopee.ReadSourceSkusAsync(f.WorkbookPath.Trim(), f.Sheet.Trim())) skus.TryAdd(SkuKey(sku), id);
            }
            catch (Exception ex) { sourceNote = $" Không đọc được file nguồn để tra itemId gốc: {ex.Message}"; }
        }
        if (mine != _shopeeLoad) return;
        _shopeeAll = products.ToList();
        _sourceSkus = skus;
        ApplyShopeeFilter();
        var last = shop.Info.LastSyncAt is { } at ? BatchRow.Short(at) : "chưa có";
        ShopeeProductsStatus = $"Lần đồng bộ cuối: {last}" + (shop.IsStale ? " — quá 24 giờ hoặc chưa đồng bộ, nên đồng bộ lại" : "") + "." + sourceNote;
    }

    /// <summary>Dựng lại lưới theo tab + ô tìm + lọc SKU trùng; cập nhật số trên các tab.</summary>
    private void ApplyShopeeFilter()
    {
        var active = _shopeeAll.Where(p => p.GoneAt is null).ToList();
        var dupSkus = active.Where(p => !string.IsNullOrWhiteSpace(p.ParentSku)).GroupBy(p => SkuKey(p.ParentSku!), StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        bool Dup(SellerShopProduct p) => p.GoneAt is null && !string.IsNullOrWhiteSpace(p.ParentSku) && dupSkus.Contains(SkuKey(p.ParentSku));
        long? Source(SellerShopProduct p) =>
            !string.IsNullOrWhiteSpace(p.ParentSku) && _sourceSkus.TryGetValue(SkuKey(p.ParentSku), out var src) ? src : null;
        IEnumerable<SellerShopProduct> rows = ShopeeTab switch
        {
            ShopeeProductTab.Live => active.Where(p => p.Status == SellerShopStatuses.Live),
            ShopeeProductTab.Draft => active.Where(p => p.Status == SellerShopStatuses.Draft),
            ShopeeProductTab.Gone => _shopeeAll.Where(p => p.GoneAt is not null),
            _ => active,
        };
        if (ShopeeDuplicatesOnly) rows = rows.Where(Dup);
        var q = ShopeeSearch.Trim();
        if (q.Length > 0)
            rows = rows.Where(p => (p.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || (p.ParentSku ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || p.ItemId.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal)
                                   || (Source(p)?.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal) ?? false));
        ShopeeProducts.Clear();
        foreach (var p in rows) ShopeeProducts.Add(new ShopeeProductRow(p, Source(p), Dup(p)));
        ShopeeTabAllText = $"Tất cả ({active.Count})";
        ShopeeTabLiveText = $"Đang hoạt động ({active.Count(p => p.Status == SellerShopStatuses.Live)})";
        ShopeeTabDraftText = $"Bản nháp ({active.Count(p => p.Status == SellerShopStatuses.Draft)})";
        ShopeeTabGoneText = $"Không còn ({_shopeeAll.Count - active.Count})";
    }

    [RelayCommand]
    private void OpenShopeeProduct(ShopeeProductRow? row)
    {
        if (row is null) return;
        _shopee.OpenUrl(row.Url);
    }
}
