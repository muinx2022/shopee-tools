using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload;

namespace Shopee.Upload;

/// <summary>
/// GĐ15 đợt 2 — màn "Đồng bộ Shopee": chọn SP trong kết quả lọc "không bán được" → tạo YÊU CẦU XOÁ trên Hub (extension trên Seller Centre của đúng
/// shop sẽ xoá thật) + khối trạng thái yêu cầu của shop. App KHÔNG xoá gì trên Shopee.
/// <list type="bullet">
/// <item>Lựa chọn giữ trong <see cref="_selectedUnsold"/> (theo itemId) vì lưới dựng lại hoàn toàn mỗi lần lọc; chỉ SP đang hiện trên lưới mới được chọn
/// (<c>ApplyShopeeFilter</c> tự bỏ phần còn lại); đổi shop / bật-tắt lọc / đổi số ngày thì xoá hết.</item>
/// <item>Nút "Yêu cầu xoá" mờ khi: chưa chọn, đang xử lý, hoặc <see cref="CoCanhBaoDuLieu"/> — MỌI cảnh báo dữ liệu đều chặn, không có ngoại lệ (vòng sửa 3 bỏ ô "shop bán chậm").</item>
/// <item>Bấm nút: đọc lại số liệu bán NGAY LÚC NÀY, áp lại luật lọc + cảnh báo (cảnh báo bật → dừng; SP không còn đạt → bỏ chọn kèm thông báo), hỏi xác
/// nhận, rồi mới <c>POST delete-requests</c> (Hub còn lọc lại một lần nữa).</item>
/// </list>
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Số SP chọn xoá (itemId). Chỉ có nghĩa khi bộ lọc "không bán được" đang áp được.</summary>
    private readonly HashSet<long> _selectedUnsold = [];

    /// <summary>Yêu cầu xoá mới nhất của shop đang xem (đọc từ Hub); null = chưa có / chưa đọc.</summary>
    private SellerShopDeleteRequestInfo? _deleteCurrent;

    private int _deleteStatusLoad;

    /// <summary>Đang tạo / huỷ yêu cầu xoá (các nút mờ — mỗi lúc một việc).</summary>
    [ObservableProperty] private bool _isDeleteBusy;

    /// <summary>Kết quả lần bấm gần nhất ("Đã tạo yêu cầu…", "X SP vừa có đơn — đã bỏ chọn", lỗi).</summary>
    [ObservableProperty] private string _deleteMessage = "";

    /// <summary>Khối trạng thái yêu cầu xoá của shop (rỗng = ẩn khối).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeleteStatus))]
    private string _deleteStatusText = "";

    /// <summary>Lỗi đọc yêu cầu xoá từ Hub (khác "chưa có yêu cầu nào").</summary>
    [ObservableProperty] private string _deleteStatusError = "";

    public bool HasDeleteStatus => DeleteStatusText.Length > 0;

    partial void OnIsDeleteBusyChanged(bool value) => OnDeleteSelectionChanged();

    // ─────────────── các thuộc tính hiện / mờ ───────────────

    /// <summary>Cột ô tick + khối chọn / yêu cầu xoá chỉ hiện khi bộ lọc "Không bán được trong" đang bật VÀ áp được.</summary>
    public bool ShowSelectColumn => UnsoldFilterOn && CanUseUnsoldFilter;

    /// <summary>Độ rộng cột ô tick: 0 khi ẩn (<see cref="ShowSelectColumn"/>).</summary>
    public double SelectColumnWidth => ShowSelectColumn ? 40 : 0;

    public int SelectedCount => _selectedUnsold.Count;

    public string SelectedCountText => $"Đã chọn {_selectedUnsold.Count:N0} SP";

    public string SelectAllText => $"Chọn tất cả ({ShopeeProducts.Count:N0})";

    public string DeleteButtonText => $"Yêu cầu xoá {_selectedUnsold.Count:N0} SP khỏi Shopee";

    /// <summary>Lý do nút "Yêu cầu xoá" đang mờ; null = bấm được.</summary>
    public string? DeleteBlockReason
    {
        get
        {
            if (!ShowSelectColumn) return "Bật lọc \"Không bán được trong\" (và có số liệu bán) để chọn SP.";
            if (IsDeleteBusy) return "Đang xử lý…";
            // T5: Hub chỉ nhận yêu cầu xoá với Days >= MinDeleteDays; màn lọc vẫn nhận mọi số ngày 1–3650.
            if (UnsoldDays is { } soNgay && soNgay < SellerShopLimits.MinDeleteDays) return $"Chỉ xoá được khi lọc từ {SellerShopLimits.MinDeleteDays} ngày trở lên.";
            if (_selectedUnsold.Count == 0) return "Chưa chọn SP nào — tick ô ở đầu dòng.";
            if (CoCanhBaoDuLieu) return "Dữ liệu đơn đang có cảnh báo (xem phía trên) — không cho tạo yêu cầu xoá.";
            return null;
        }
    }

    public bool CanRequestDelete => DeleteBlockReason is null;

    /// <summary>Dòng lý do dưới nút: chỉ hiện khi nút mờ và lọc đang áp được.</summary>
    public string DeleteDisabledReason => ShowSelectColumn && DeleteBlockReason is { } r ? r : "";

    public bool CanCancelDeleteRequest => !IsDeleteBusy && _deleteCurrent is { Status: SellerShopDeleteStatuses.Pending };

    private bool CanSelectAll() => ShowSelectColumn && !IsDeleteBusy && ShopeeProducts.Count > 0;

    private bool CanClearSelection() => !IsDeleteBusy && _selectedUnsold.Count > 0;

    /// <summary>Báo giao diện + nút: tập chọn / lọc / cảnh báo / trạng thái bận đổi.</summary>
    private void OnDeleteSelectionChanged()
    {
        OnPropertyChanged(nameof(ShowSelectColumn));
        OnPropertyChanged(nameof(SelectColumnWidth));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SelectAllText));
        OnPropertyChanged(nameof(DeleteButtonText));
        OnPropertyChanged(nameof(DeleteBlockReason));
        OnPropertyChanged(nameof(CanRequestDelete));
        OnPropertyChanged(nameof(DeleteDisabledReason));
        OnPropertyChanged(nameof(CanCancelDeleteRequest));
        RequestDeleteCommand.NotifyCanExecuteChanged();
        SelectAllUnsoldCommand.NotifyCanExecuteChanged();
        ClearUnsoldSelectionCommand.NotifyCanExecuteChanged();
        CancelDeleteRequestCommand.NotifyCanExecuteChanged();
    }

    // ─────────────── chọn SP ───────────────

    /// <summary>User tick / bỏ tick một dòng.</summary>
    private void OnRowSelectChanged(long itemId, bool selected)
    {
        if (selected) _selectedUnsold.Add(itemId);
        else _selectedUnsold.Remove(itemId);
        OnDeleteSelectionChanged();
    }

    /// <summary>Đổi shop / bật-tắt lọc / đổi số ngày: bỏ hết lựa chọn (lưới sẽ dựng lại ngay sau đó).</summary>
    private void ResetDeleteSelection()
    {
        _selectedUnsold.Clear();
        foreach (var row in ShopeeProducts) row.SetSelectedSilently(false);
        OnDeleteSelectionChanged();
    }

    /// <summary>Đổi shop: bỏ chọn + bỏ tick + bỏ thông báo + bỏ khối trạng thái yêu cầu của shop trước (và huỷ lượt đọc trạng thái đang bay).</summary>
    private void ResetDeleteState()
    {
        ResetDeleteSelection();
        _deleteStatusLoad++;
        DeleteMessage = "";
        DeleteStatusError = "";
        SetDeleteStatus(null);
    }

    /// <summary>Nút "Chọn tất cả (N)": chọn mọi SP đang hiện trên lưới (đã là kết quả lọc).</summary>
    [RelayCommand(CanExecute = nameof(CanSelectAll))]
    private void SelectAllUnsold()
    {
        foreach (var row in ShopeeProducts)
        {
            _selectedUnsold.Add(row.ItemId);
            row.SetSelectedSilently(true);
        }
        OnDeleteSelectionChanged();
    }

    /// <summary>Nút "Bỏ chọn".</summary>
    [RelayCommand(CanExecute = nameof(CanClearSelection))]
    private void ClearUnsoldSelection()
    {
        _selectedUnsold.Clear();
        foreach (var row in ShopeeProducts) row.SetSelectedSilently(false);
        OnDeleteSelectionChanged();
    }

    // ─────────────── tạo yêu cầu xoá ───────────────

    /// <summary>Nút "Yêu cầu xoá X SP khỏi Shopee". Xem mô tả lớp.</summary>
    [RelayCommand(CanExecute = nameof(CanRequestDelete))]
    internal async Task RequestDeleteAsync()
    {
        if (SelectedHubShop is not { } shop || UnsoldDays is not { } days || !CanRequestDelete) return;
        IsDeleteBusy = true;
        try { await RequestDeleteCoreAsync(shop, days); }
        finally { IsDeleteBusy = false; }
    }

    private async Task RequestDeleteCoreAsync(HubShopRow shop, int days)
    {
        DeleteMessage = "";
        var truoc = _selectedUnsold.ToHashSet();

        // 1) Số liệu bán PHẢI mới: đọc lại ngay trước khi tạo yêu cầu (không dùng số liệu đã đọc từ lúc mở màn).
        SellerShopSalesResponse? info;
        try { info = await _shopee.GetSalesAsync(shop.ShopId, days); }
        catch (Exception ex)
        {
            DeleteMessage = "Không đọc lại được số liệu bán từ Hub — chưa tạo yêu cầu: " + ex.Message;
            return;
        }
        if (!ReferenceEquals(shop, SelectedHubShop) || !ShowSelectColumn || UnsoldDays != days)
        {
            DeleteMessage = "Shop hoặc bộ lọc đã đổi trong lúc đọc số liệu — chưa tạo yêu cầu. Chọn lại rồi bấm lại.";
            return;
        }
        if (info is null)
        {
            DeleteMessage = "Hub báo shop chưa ghép shop check đơn (hoặc shop đó đã bị xoá) — chưa tạo yêu cầu.";
            return;
        }
        if (info.OrdersShopId != shop.OrdersShopId)
        {
            DeleteMessage = $"Hub trả số liệu của shop check đơn {info.OrdersShopId} nhưng app đang ghép {shop.OrdersShopId} — chưa tạo yêu cầu. Bấm \"Làm mới\".";
            return;
        }

        // 2) Áp số liệu mới như một lượt đọc bình thường: lưới + cảnh báo + tập chọn (SP không còn đạt tự rơi khỏi tập).
        SetSales(info, "");
        ApplyShopeeFilter();
        var rot = truoc.Count(id => !_selectedUnsold.Contains(id));
        var ghiChu = rot > 0 ? $"{rot:N0} SP vừa có đơn / không còn đạt — đã bỏ chọn. " : "";
        if (!CanUseUnsoldFilter)
        {
            DeleteMessage = ghiChu + $"Số liệu bán vừa đọc không dùng được ({UnsoldBlockReason}) — chưa tạo yêu cầu.";
            return;
        }
        if (CoCanhBaoDuLieu)
        {
            DeleteMessage = ghiChu + "Dữ liệu đơn có cảnh báo sau khi đọc lại — dừng, chưa tạo yêu cầu:\n" + UnsoldWarning;
            return;
        }
        if (_selectedUnsold.Count == 0)
        {
            DeleteMessage = ghiChu + "Không còn SP nào đạt điều kiện — chưa tạo yêu cầu.";
            return;
        }

        // 3) Hộp xác nhận.
        var chon = ShopeeProducts.Where(r => _selectedUnsold.Contains(r.ItemId)).ToList();
        var ids = chon.Select(r => r.ItemId).ToList();
        var skus = string.Join(", ", chon.Take(5).Select(r => r.Sku.Length > 0 ? r.Sku : "(không SKU)"));
        var cauHoi = $"Tạo yêu cầu xoá {ids.Count:N0} SP khỏi Shopee?\n\n" +
                     $"Shop: {shop.Name} (shop_id {shop.ShopId})\n" +
                     $"SP: {ids.Count:N0} SP đang hoạt động, không bán được trong {days} ngày.\n" +
                     $"{Math.Min(5, ids.Count)} SKU đầu: {skus}" + (ids.Count > 5 ? $" … (+{ids.Count - 5:N0} SP nữa)" : "") + "\n\n" +
                     "Xoá trên Shopee không hoàn tác được." +
                     "\n\nSau khi bấm Có, mở Seller Centre của ĐÚNG shop này → extension → \"Xoá SP theo yêu cầu app\" để xoá thật. " +
                     "Yêu cầu hết hạn sau 24 giờ. Trước khi xoá, Hub tự kiểm lại dữ liệu đơn và từng SP: nếu dữ liệu đơn có cảnh báo hoặc ghép shop đã đổi thì extension không được xoá; SP vừa có đơn bị bỏ ra.";
        if (!_confirm(cauHoi))
        {
            DeleteMessage = ghiChu + "Đã huỷ — chưa tạo yêu cầu nào.";
            return;
        }

        // 4) Tạo yêu cầu trên Hub.
        SellerShopDeleteRequestInfo tao;
        try { tao = await _shopee.CreateDeleteRequestAsync(shop.ShopId, ids, days); }
        catch (Exception ex)
        {
            DeleteMessage = ghiChu + "Hub không tạo được yêu cầu xoá: " + LoiYeuCauXoa(ex);
            await LoadDeleteStatusAsync(shop);
            return;
        }
        Log($"{shop.Name}: tạo yêu cầu xoá {tao.RequestedCount} SP" + (tao.ExcludedCount > 0 ? $" (Hub loại {tao.ExcludedCount})." : "."));
        DeleteMessage = ghiChu + $"Đã tạo yêu cầu xoá {tao.RequestedCount:N0} SP" +
                        (tao.ExcludedCount > 0 ? $"; Hub loại {tao.ExcludedCount:N0} SP vì không còn đủ điều kiện." : ".") +
                        " Mở Seller Centre của đúng shop → extension → \"Xoá SP theo yêu cầu app\".";
        if (ReferenceEquals(shop, SelectedHubShop))
        {
            ResetDeleteSelection();
            SetDeleteStatus(tao);
            await LoadDeleteStatusAsync(shop);
        }
    }

    private static string LoiYeuCauXoa(Exception ex) =>
        ex.Message.Contains("no-eligible-items", StringComparison.Ordinal)
            ? "Hub lọc lại và loại hết SP (vừa có đơn / không còn đủ điều kiện) — không tạo yêu cầu. " + ex.Message
            : ex.Message.Contains("sales-data-warning", StringComparison.Ordinal)
                ? "Hub tự kiểm lại dữ liệu đơn và thấy cảnh báo — không tạo yêu cầu. " + ex.Message
                : ex.Message;

    // ─────────────── khối trạng thái yêu cầu ───────────────

    /// <summary>Đọc yêu cầu mới nhất của shop từ Hub và dựng khối trạng thái. Không ném. Kết quả của lượt cũ / shop khác bị bỏ.</summary>
    private async Task LoadDeleteStatusAsync(HubShopRow shop)
    {
        var mine = ++_deleteStatusLoad;
        SellerShopDeleteRequestInfo? info;
        try { info = await _shopee.GetDeleteCurrentAsync(shop.ShopId); }
        catch (Exception ex)
        {
            if (mine == _deleteStatusLoad && ReferenceEquals(shop, SelectedHubShop))
                DeleteStatusError = "Không đọc được yêu cầu xoá từ Hub: " + ex.Message;
            return;
        }
        if (mine != _deleteStatusLoad || !ReferenceEquals(shop, SelectedHubShop)) return;
        DeleteStatusError = "";
        SetDeleteStatus(info);
    }

    private void SetDeleteStatus(SellerShopDeleteRequestInfo? info)
    {
        _deleteCurrent = info;
        DeleteStatusText = info is null ? "" : FormatDeleteStatus(info);
        OnPropertyChanged(nameof(CanCancelDeleteRequest));
        CancelDeleteRequestCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Chữ của khối trạng thái: pending / done / cancelled (chưa có yêu cầu nào thì khối ẩn).</summary>
    internal static string FormatDeleteStatus(SellerShopDeleteRequestInfo r)
    {
        static string Gio(DateTimeOffset t) => t.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
        return r.Status switch
        {
            SellerShopDeleteStatuses.Pending => $"Đang chờ extension xoá {r.RequestedCount:N0} SP (tạo {Gio(r.CreatedAt)})",
            SellerShopDeleteStatuses.Done =>
                $"Lần xoá gần nhất {Gio(r.FinishedAt ?? r.CreatedAt)}: đã xoá {r.DeletedCount ?? 0:N0}, không xoá {r.NotDeletedCount ?? 0:N0}" +
                (r.Stopped == true ? ", đã dừng giữa chừng" : "") +
                (string.IsNullOrWhiteSpace(r.Message) ? "" : $" — {r.Message.Trim()}"),
            SellerShopDeleteStatuses.Cancelled => $"Yêu cầu {r.CreatedAt.ToLocalTime().ToString("dd/MM", CultureInfo.InvariantCulture)} đã huỷ" +
                (r.DeletedCount is > 0 ? $" (đã xoá {r.DeletedCount:N0} SP trước khi dừng)" : "") +
                (string.IsNullOrWhiteSpace(r.Message) ? "" : $" — {r.Message.Trim()}"),
            SellerShopDeleteStatuses.Unconfirmed =>
                $"Đã gửi xoá {r.AttemptedCount ?? r.RequestedCount:N0} SP nhưng chưa xác nhận được — mở extension để xác nhận lại",
            _ => $"Yêu cầu xoá {r.CreatedAt.ToLocalTime().ToString("dd/MM", CultureInfo.InvariantCulture)}: {r.Status}",
        };
    }

    /// <summary>Nút "Huỷ yêu cầu" (chỉ khi yêu cầu đang pending): hỏi xác nhận rồi <c>DELETE</c> trên Hub; extension sẽ không xoá gì nữa.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelDeleteRequest))]
    internal async Task CancelDeleteRequestAsync()
    {
        if (SelectedHubShop is not { } shop || _deleteCurrent is not { Status: SellerShopDeleteStatuses.Pending } cur) return;
        if (!_confirm($"Huỷ yêu cầu xoá {cur.RequestedCount:N0} SP của shop \"{shop.Name}\"?\nNếu extension đang xoá, lượt xoá dừng từ lô kế tiếp; SP đã xoá trước đó không lấy lại được."))
            return;
        IsDeleteBusy = true;
        try
        {
            var sau = await _shopee.CancelDeleteRequestAsync(shop.ShopId, cur.RequestId);
            DeleteMessage = "Đã huỷ yêu cầu xoá.";
            Log($"{shop.Name}: huỷ yêu cầu xoá #{cur.RequestId}.");
            if (ReferenceEquals(shop, SelectedHubShop)) SetDeleteStatus(sau);
        }
        catch (Exception ex)
        {
            // Yêu cầu có thể đã xong / bị thay giữa chừng (409 / 404): báo rõ rồi đọc lại trạng thái thật.
            DeleteMessage = "Không huỷ được yêu cầu xoá: " + ex.Message;
            if (ReferenceEquals(shop, SelectedHubShop)) await LoadDeleteStatusAsync(shop);
        }
        finally { IsDeleteBusy = false; }
    }
}
