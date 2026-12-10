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
    private ShopeeCot _cot = ShopeeCot.Cho(ShopeeProductTab.Live, true, true);

    /// <summary>Cột đang hiện (xem <see cref="ShopeeCot"/>) — cập nhật mỗi lần dựng lại lưới.</summary>
    internal ShopeeCot CotHienThi => _cot;

    // Độ rộng cột (0 = ẩn) — XAML bind qua BindingProxy, cùng kiểu cột ô tick (SelectColumnWidth).
    public double CotStatusWidth => _cot.Status ? 110 : 0;
    public double CotPriceWidth => _cot.Price ? 110 : 0;
    public double CotStockWidth => _cot.Stock ? 60 : 0;
    public double CotVeAppWidth => _cot.Sales ? 85 : 0;
    public double CotLastSoldWidth => _cot.Sales ? 100 : 0;
    public double CotOrderCountWidth => _cot.Sales ? 60 : 0;
    public double CotCreatedWidth => _cot.Created ? 85 : 0;
    public double CotModifiedWidth => _cot.Modified ? 85 : 0;
    public double CotUpdatedWidth => _cot.Updated ? 100 : 0;
    public double CotViolTypeWidth => _cot.ViolationDetail ? 120 : 0;
    public double CotViolKindWidth => _cot.ViolationDetail ? 130 : 0;
    public double CotViolReasonWidth => _cot.ViolationDetail ? 260 : 0;
    public double CotViolDeadlineWidth => _cot.ViolationDetail ? 110 : 0;
    public double CotViolCompactWidth => _cot.ViolationCompact ? 220 : 0;

    private static readonly string[] CotProps =
    [
        nameof(CotStatusWidth), nameof(CotPriceWidth), nameof(CotStockWidth), nameof(CotVeAppWidth), nameof(CotLastSoldWidth), nameof(CotOrderCountWidth),
        nameof(CotCreatedWidth), nameof(CotModifiedWidth), nameof(CotUpdatedWidth), nameof(CotViolTypeWidth), nameof(CotViolKindWidth), nameof(CotViolReasonWidth),
        nameof(CotViolDeadlineWidth), nameof(CotViolCompactWidth),
    ];

    /// <summary>Tính lại cột hiện theo tab + các dòng đang hiện (<paramref name="shown"/>) rồi báo UI.</summary>
    private void CapNhatCotHienThi(IReadOnlyCollection<SellerShopProduct> shown)
    {
        var next = ShopeeCot.Cho(ShopeeTab, shown.Any(p => p.PriceMin is not null || p.PriceMax is not null), shown.Any(p => p.Stock is not null));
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
        string N(string? type) => dang ? "…" : active.Count(p => p.Status == SellerShopStatuses.Violation && (type is null || p.ViolationType == type)).ToString();
        ViolSubAllText = $"Tất cả loại ({N(null)})";
        ViolSubBannedText = $"Tạm khoá ({N(SellerShopViolationTypes.Banned)})";
        ViolSubDeboostedText = $"Hạn chế hiển thị ({N(SellerShopViolationTypes.Deboosted)})";
        ViolSubDeletedText = $"Đã xoá bởi Shopee ({N(SellerShopViolationTypes.Deleted)})";
    }
}
