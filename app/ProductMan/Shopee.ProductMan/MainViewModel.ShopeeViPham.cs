using CommunityToolkit.Mvvm.ComponentModel;
using Shopee.Core.Coordination;

namespace Shopee.Upload;

/// <summary>
/// Cột nào của lưới SP hiện ra theo bộ lọc trạng thái (2026-12-11, đồng bộ thêm SP Vi phạm / Chờ duyệt). PURE — <see cref="Cho"/> là hàm thuần để test.
/// <list type="bullet">
/// <item>Tất cả: các cột như trước + cột "Vi phạm" gọn (loại + lý do; rỗng với SP không vi phạm).</item>
/// <item>Đang hoạt động / Bản nháp / Không còn: như trước.</item>
/// <item>Vi phạm: Loại / Loại vi phạm / Lý do / Hạn sửa-khiếu nại / Cập nhật; ẩn Trạng thái, cột bán hàng (Về app, Bán gần nhất, Số đơn), Tạo, Sửa; Giá / Tồn chỉ hiện khi danh sách có số liệu đó.</item>
/// <item>Chờ duyệt: ẩn Trạng thái + cột bán hàng + Tạo + Sửa; hiện Giá / Tồn (nếu có số liệu) + Cập nhật.</item>
/// </list>
/// Các cột luôn hiện: itemId mới, Tên, SKU, itemId gốc, SKU trùng, Đồng bộ, nút Mở (và ô tick).
/// </summary>
public sealed record ShopeeCot(bool Status, bool Price, bool Stock, bool Sales, bool Created, bool Modified, bool Updated, bool ViolationDetail, bool ViolationCompact)
{
    /// <summary><paramref name="coGia"/> / <paramref name="coTon"/> = trong các dòng đang hiện có dòng nào có giá / tồn (chỉ dùng cho tab Vi phạm / Chờ duyệt, nơi Shopee có thể không trả hai trường đó).</summary>
    public static ShopeeCot Cho(ShopeeProductTab tab, bool coGia, bool coTon) => tab switch
    {
        ShopeeProductTab.Violation => new(Status: false, Price: coGia, Stock: coTon, Sales: false, Created: false, Modified: false, Updated: true, ViolationDetail: true, ViolationCompact: false),
        ShopeeProductTab.Reviewing => new(Status: false, Price: coGia, Stock: coTon, Sales: false, Created: false, Modified: false, Updated: true, ViolationDetail: false, ViolationCompact: false),
        ShopeeProductTab.All => new(Status: true, Price: true, Stock: true, Sales: true, Created: true, Modified: true, Updated: false, ViolationDetail: false, ViolationCompact: true),
        _ => new(Status: true, Price: true, Stock: true, Sales: true, Created: true, Modified: true, Updated: false, ViolationDetail: false, ViolationCompact: false),
    };
}

public sealed partial class MainViewModel
{
    /// <summary>SP "vi phạm" theo nghĩa màn hình: trạng thái <see cref="SellerShopStatuses.Violation"/>, HOẶC SP đang bán (live) bị cờ <see cref="SellerShopViolationTypes.Deboosted"/> ("Hạn chế hiển thị" — vẫn bán được nên vẫn là live,
    /// vẫn nằm ở tab Đang hoạt động, vẫn tick xoá / lọc không bán được được).</summary>
    internal static bool LaViPham(SellerShopProduct p) =>
        p.Status == SellerShopStatuses.Violation || (p.Status == SellerShopStatuses.Live && p.ViolationType == SellerShopViolationTypes.Deboosted);

    /// <summary>SP còn chiếm SKU trên shop: mọi SP trừ "Đã xoá bởi Shopee" (đã khỏi shop). Dùng cho lọc SKU trùng (cùng luật với đếm SKU trùng ở Hub).</summary>
    internal static bool ChiemSku(SellerShopProduct p) => !(p.Status == SellerShopStatuses.Violation && p.ViolationType == SellerShopViolationTypes.Deleted);

    private ShopeeCot _cot = ShopeeCot.Cho(ShopeeProductTab.Live, true, true);

    /// <summary>Cột đang hiện (xem <see cref="ShopeeCot"/>) — cập nhật mỗi lần dựng lại lưới.</summary>
    internal ShopeeCot CotHienThi => _cot;

    // Độ rộng cột (0 = ẩn) — XAML bind qua BindingProxy, Mode=TwoWay: user kéo đầu cột thì WPF ghi ngược vào đây (setter) thay vì THAY mất binding (OneWay bị ghi đè khi ghi tay vào Column.Width, lần đổi bộ lọc sau cột
    // không còn ẩn / hiện đúng). Chiều rộng user chọn (> 0) được nhớ theo cột và dùng lại mỗi lần cột hiện; cột ẩn luôn 0.
    private readonly Dictionary<string, double> _cotUser = [];

    private double CotW(string key, bool hien, double macDinh) => !hien ? 0 : _cotUser.TryGetValue(key, out var w) ? w : macDinh;

    private void CotDat(string key, double v) { if (v > 0 && double.IsFinite(v)) _cotUser[key] = v; }

    public double CotStatusWidth { get => CotW(nameof(CotStatusWidth), _cot.Status, 110); set => CotDat(nameof(CotStatusWidth), value); }
    public double CotPriceWidth { get => CotW(nameof(CotPriceWidth), _cot.Price, 110); set => CotDat(nameof(CotPriceWidth), value); }
    public double CotStockWidth { get => CotW(nameof(CotStockWidth), _cot.Stock, 60); set => CotDat(nameof(CotStockWidth), value); }
    public double CotVeAppWidth { get => CotW(nameof(CotVeAppWidth), _cot.Sales, 85); set => CotDat(nameof(CotVeAppWidth), value); }
    public double CotLastSoldWidth { get => CotW(nameof(CotLastSoldWidth), _cot.Sales, 100); set => CotDat(nameof(CotLastSoldWidth), value); }
    public double CotOrderCountWidth { get => CotW(nameof(CotOrderCountWidth), _cot.Sales, 60); set => CotDat(nameof(CotOrderCountWidth), value); }
    public double CotCreatedWidth { get => CotW(nameof(CotCreatedWidth), _cot.Created, 85); set => CotDat(nameof(CotCreatedWidth), value); }
    public double CotModifiedWidth { get => CotW(nameof(CotModifiedWidth), _cot.Modified, 85); set => CotDat(nameof(CotModifiedWidth), value); }
    public double CotUpdatedWidth { get => CotW(nameof(CotUpdatedWidth), _cot.Updated, 100); set => CotDat(nameof(CotUpdatedWidth), value); }
    public double CotViolTypeWidth { get => CotW(nameof(CotViolTypeWidth), _cot.ViolationDetail, 120); set => CotDat(nameof(CotViolTypeWidth), value); }
    public double CotViolKindWidth { get => CotW(nameof(CotViolKindWidth), _cot.ViolationDetail, 130); set => CotDat(nameof(CotViolKindWidth), value); }
    public double CotViolReasonWidth { get => CotW(nameof(CotViolReasonWidth), _cot.ViolationDetail, 260); set => CotDat(nameof(CotViolReasonWidth), value); }
    public double CotViolDeadlineWidth { get => CotW(nameof(CotViolDeadlineWidth), _cot.ViolationDetail, 110); set => CotDat(nameof(CotViolDeadlineWidth), value); }
    public double CotViolCompactWidth { get => CotW(nameof(CotViolCompactWidth), _cot.ViolationCompact, 220); set => CotDat(nameof(CotViolCompactWidth), value); }

    private static readonly string[] CotProps =
    [
        nameof(CotStatusWidth), nameof(CotPriceWidth), nameof(CotStockWidth), nameof(CotVeAppWidth), nameof(CotLastSoldWidth), nameof(CotOrderCountWidth),
        nameof(CotCreatedWidth), nameof(CotModifiedWidth), nameof(CotUpdatedWidth), nameof(CotViolTypeWidth), nameof(CotViolKindWidth), nameof(CotViolReasonWidth),
        nameof(CotViolDeadlineWidth), nameof(CotViolCompactWidth),
    ];

    /// <summary>Tính lại cột hiện theo tab + các dòng đang hiện (<paramref name="shown"/>) rồi báo UI.</summary>
    private void CapNhatCotHienThi(IReadOnlyCollection<SellerShopProduct> shown, bool xemDaChon = false)
    {
        // "Xem đã chọn" hiện SP đã tick (luôn là SP đang bán) bất kể tab: dùng bộ cột của Đang hoạt động, không phải cột riêng của tab Vi phạm / Chờ duyệt (che mất Trạng thái / số liệu bán).
        var next = ShopeeCot.Cho(xemDaChon ? ShopeeProductTab.Live : ShopeeTab, shown.Any(p => p.PriceMin is not null || p.PriceMax is not null), shown.Any(p => p.Stock is not null));
        if (next == _cot) return;
        _cot = next;
        foreach (var n in CotProps) OnPropertyChanged(n);
    }

    // ── Lọc con của tab Vi phạm: Tạm khoá / Hạn chế hiển thị / Đã xoá bởi Shopee ──

    /// <summary>"" = mọi loại; "banned" / "deboosted" / "deleted" (<see cref="SellerShopViolationTypes"/>). Chỉ có tác dụng khi đang ở tab Vi phạm.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViolSubAll), nameof(IsViolSubBanned), nameof(IsViolSubDeboosted), nameof(IsViolSubDeleted))]
    private string _shopeeViolationSub = "";

    [ObservableProperty] private string _violSubAllText = "Tất cả loại";
    [ObservableProperty] private string _violSubBannedText = "Tạm khoá";
    [ObservableProperty] private string _violSubDeboostedText = "Hạn chế hiển thị";
    [ObservableProperty] private string _violSubDeletedText = "Đã xoá bởi Shopee";

    /// <summary>Hàng lọc con chỉ hiện khi đang ở tab Vi phạm.</summary>
    public bool ShowViolationSub => ShopeeTab == ShopeeProductTab.Violation;

    public bool IsViolSubAll { get => ShopeeViolationSub.Length == 0; set { if (value) ShopeeViolationSub = ""; } }
    public bool IsViolSubBanned { get => ShopeeViolationSub == SellerShopViolationTypes.Banned; set { if (value) ShopeeViolationSub = SellerShopViolationTypes.Banned; } }
    public bool IsViolSubDeboosted { get => ShopeeViolationSub == SellerShopViolationTypes.Deboosted; set { if (value) ShopeeViolationSub = SellerShopViolationTypes.Deboosted; } }
    public bool IsViolSubDeleted { get => ShopeeViolationSub == SellerShopViolationTypes.Deleted; set { if (value) ShopeeViolationSub = SellerShopViolationTypes.Deleted; } }

    partial void OnShopeeViolationSubChanged(string value) { GoFirstPage(); ApplyShopeeFilter(); }

    private void CapNhatViolationSubTexts(IReadOnlyCollection<SellerShopProduct> active, bool dang)
    {
        string N(string? type) => dang ? "…" : active.Count(p => LaViPham(p) && (type is null || p.ViolationType == type)).ToString();
        ViolSubAllText = $"Tất cả loại ({N(null)})";
        ViolSubBannedText = $"Tạm khoá ({N(SellerShopViolationTypes.Banned)})";
        ViolSubDeboostedText = $"Hạn chế hiển thị ({N(SellerShopViolationTypes.Deboosted)})";
        ViolSubDeletedText = $"Đã xoá bởi Shopee ({N(SellerShopViolationTypes.Deleted)})";
    }
}
