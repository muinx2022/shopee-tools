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
/// <item>Lựa chọn giữ trong <see cref="_selectedUnsold"/> (theo itemId) vì lưới dựng lại hoàn toàn mỗi lần lọc; lựa chọn GIỮ qua bộ lọc / tab / trang (xoá hàng trăm SP bằng nhiều lần lọc SKU) —
/// <c>ApplyShopeeFilter</c> chỉ bỏ SP không còn xoá được; "Xem đã chọn" lọc lưới chỉ còn SP đã chọn. Đổi shop / bật-tắt lọc / đổi số ngày thì xoá hết.</item>
/// <item>Nút "Yêu cầu xoá" mờ khi: chưa chọn, đang xử lý, hoặc <see cref="CoCanhBaoDuLieu"/> — MỌI cảnh báo dữ liệu đều chặn, không có ngoại lệ (vòng sửa 3 bỏ ô "shop bán chậm").</item>
/// <item>Bấm nút: đọc lại số liệu bán NGAY LÚC NÀY, áp lại luật lọc + cảnh báo (cảnh báo bật → dừng; SP không còn đạt → bỏ chọn kèm thông báo), hỏi xác
/// nhận, rồi mới <c>POST delete-requests</c> (Hub còn lọc lại một lần nữa).</item>
/// </list>
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Số SP chọn xoá (itemId). Chỉ có nghĩa khi bộ lọc "không bán được" đang áp được.</summary>
    private readonly HashSet<long> _selectedUnsold = [];

    /// <summary>itemId của mọi dòng đang trên lưới (mọi trang) — để đếm SP đã chọn nhưng đang bị bộ lọc ẩn.</summary>
    private HashSet<long> _filteredIds = [];

    private bool _chiXemDaChon;

    /// <summary>"Xem đã chọn": lưới chỉ hiện SP đã chọn (mọi tab / bộ lọc), bỏ tick được. Đổi giá trị là dựng lại lưới.</summary>
    public bool ChiXemDaChon
    {
        get => _chiXemDaChon;
        set { if (SetProperty(ref _chiXemDaChon, value)) ApplyShopeeFilter(); }
    }

    /// <summary>Nút "Xem đã chọn" bấm được: có SP đã chọn (hoặc đang ở chế độ xem để thoát ra) và không bận.</summary>
    public bool CoTheXemDaChon => !IsDeleteBusy && (_selectedUnsold.Count > 0 || _chiXemDaChon);

    /// <summary>Số SP đã chọn nhưng KHÔNG nằm trên lưới hiện tại (bị tab / ô tìm / lọc SKU ẩn).</summary>
    public int SoChonDangAn => _selectedUnsold.Count(id => !_filteredIds.Contains(id));

    /// <summary>Hộp chọn khi gộp (xem <see cref="_mergeConfirm"/>).</summary>
    private Func<string, int, int, KetQuaGopXoa?>? _mergeConfirm;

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

    /// <summary>Dòng "xoá bằng đường nào" dưới khối trạng thái (chỉ khi yêu cầu đang pending).</summary>
    public string DeleteRouteLine => _deleteCurrent is { Status: SellerShopDeleteStatuses.Pending } r ? DeleteRouteText(r) : "";

    partial void OnIsDeleteBusyChanged(bool value)
    {
        // Lúc đang tạo / huỷ yêu cầu: khoá ô lọc (bật-tắt, kỳ, tự nhập) và ô tick — lựa chọn / chế độ không được đổi giữa chừng.
        foreach (var row in _filteredRows) row.SetLocked(value);
        OnPropertyChanged(nameof(UnsoldControlsEnabled));
        OnDeleteSelectionChanged();
    }

    /// <summary>Thông báo của một thao tác xoá: luôn kèm tên shop + shop_id, và CHỈ hiện khi shop đó vẫn là shop đang xem (thao tác trả về muộn sau khi user đã đổi
    /// sang shop khác thì chỉ ghi log — không để câu của shop cũ nằm dưới lưới shop mới). Đổi shop thì <see cref="ResetDeleteState"/> xoá thông báo.</summary>
    private void SetDeleteMessage(HubShopRow shop, string text)
    {
        var full = $"{shop.Name} (shop_id {shop.ShopId.ToString(CultureInfo.InvariantCulture)}): {text}";
        if (IsSameShop(shop)) DeleteMessage = full;
        else Log(full);
    }

    /// <summary>Shop đang xem có CÙNG shop_id với <paramref name="shop"/>. "Làm mới" thay đối tượng <see cref="HubShopRow"/> bằng đối tượng mới của cùng shop — việc đang bay
    /// của shop đó vẫn phải hiện kết quả / cập nhật trạng thái; còn đổi sang shop KHÁC thì không. Chốt an toàn TRƯỚC khi gửi yêu cầu vẫn dùng <c>ReferenceEquals</c> (chặt hơn).</summary>
    private bool IsSameShop(HubShopRow shop) => SelectedHubShop is { } cur && cur.ShopId == shop.ShopId;

    // ─────────────── các thuộc tính hiện / mờ ───────────────

    /// <summary>Đợt 2b — chế độ THỦ CÔNG: lọc "Không bán được" TẮT và đang xem một shop → tick được mọi dòng SP đang hoạt động chưa mất, KHÔNG cần ghép shop check đơn, KHÔNG kiểm số liệu bán.</summary>
    public bool IsManualDeleteMode => !UnsoldFilterOn && SelectedHubShop is not null;

    /// <summary>Chế độ "không bán được" (đợt 2): lọc đang bật VÀ áp được — chỉ tick được SP trong kết quả lọc, mọi chốt cũ.</summary>
    public bool IsUnsoldDeleteMode => UnsoldFilterOn && CanUseUnsoldFilter;

    /// <summary>Cột ô tick + khối chọn / xoá hiện ở chế độ thủ công HOẶC chế độ "không bán được". Lọc bật mà không áp được → ẩn (như đợt 2).</summary>
    public bool ShowSelectColumn => IsManualDeleteMode || IsUnsoldDeleteMode;

    /// <summary>Dòng nói rõ đang ở chế độ nào (hiện dưới nút chọn).</summary>
    public string DeleteModeText => IsManualDeleteMode
        ? "Xoá thủ công: tick SP đang hoạt động bất kỳ — KHÔNG kiểm số liệu bán, không cần ghép shop check đơn."
        : IsUnsoldDeleteMode ? "Xoá SP không bán được: theo kết quả lọc, có kiểm số liệu bán." : "";

    /// <summary>SP xoá được (cả hai chế độ): đang hoạt động và chưa mất. Dòng khác (bản nháp, đã mất, trạng thái khác) không tick được.</summary>
    internal static bool LaSpXoaDuoc(SellerShopProduct p) => p.GoneAt is null && p.Status == SellerShopStatuses.Live;

    /// <summary>Độ rộng cột ô tick: 0 khi ẩn (<see cref="ShowSelectColumn"/>).</summary>
    public double SelectColumnWidth => ShowSelectColumn ? 40 : 0;

    public int SelectedCount => _selectedUnsold.Count;

    public string SelectedCountText => $"Đã chọn {_selectedUnsold.Count:N0} SP" + (SoChonDangAn is > 0 and var an ? $" ({an:N0} đang ẩn do bộ lọc)" : "");

    public string SelectAllText => $"Chọn tất cả ({_filteredRows.Count(r => r.CanSelect):N0})";

    public string DeleteButtonText => IsManualDeleteMode
        ? $"Xoá {_selectedUnsold.Count:N0} SP đã chọn khỏi Shopee"
        : $"Yêu cầu xoá {_selectedUnsold.Count:N0} SP khỏi Shopee";

    /// <summary>Lý do nút "Yêu cầu xoá" đang mờ; null = bấm được.</summary>
    public string? DeleteBlockReason
    {
        get
        {
            if (!ShowSelectColumn)
                return SelectedHubShop is null ? "Chọn shop để chọn SP." : "Lọc \"Không bán được\" chưa áp được (xem lý do ở trên) — tắt lọc để xoá thủ công, hoặc đợi số liệu bán.";
            if (IsDeleteBusy) return "Đang xử lý…";
            // T5: Hub chỉ nhận yêu cầu xoá với Days >= MinDeleteDays; màn lọc vẫn nhận mọi số ngày 1–3650.
            if (IsUnsoldDeleteMode && UnsoldDays is { } soNgay && soNgay < SellerShopLimits.MinDeleteDays) return $"Chỉ xoá được khi lọc từ {SellerShopLimits.MinDeleteDays} ngày trở lên.";
            if (_selectedUnsold.Count == 0) return "Chưa chọn SP nào — tick ô ở đầu dòng.";
            if (_selectedUnsold.Count > SellerShopLimits.MaxDeleteItems) return $"Tối đa {SellerShopLimits.MaxDeleteItems} SP mỗi lần — bỏ bớt chọn.";
            if (IsUnsoldDeleteMode && CoCanhBaoDuLieu) return "Dữ liệu đơn đang có cảnh báo (xem phía trên) — không cho tạo yêu cầu xoá.";
            return null;
        }
    }

    public bool CanRequestDelete => DeleteBlockReason is null;

    /// <summary>Dòng lý do dưới nút: chỉ hiện khi nút mờ và lọc đang áp được.</summary>
    public string DeleteDisabledReason => ShowSelectColumn && DeleteBlockReason is { } r ? r : "";

    public bool CanCancelDeleteRequest => !IsDeleteBusy && _deleteCurrent is { Status: SellerShopDeleteStatuses.Pending };

    private bool CanSelectAll() => ShowSelectColumn && !IsDeleteBusy && _filteredRows.Any(r => r.CanSelect);

    /// <summary>Ô <c>check_all</c> bấm được khi đang ở chế độ chọn, không bận xoá và lưới có ít nhất một dòng tick được.</summary>
    public bool CanCheckAll => CanSelectAll();

    /// <summary>Ô tick <c>check_all</c> ở tiêu đề cột chọn của lưới SP: <see langword="true"/> = đã chọn hết mọi dòng tick được trong lưới (mọi trang),
    /// <see langword="false"/> = chưa chọn dòng nào trong lưới (hoặc không có dòng tick được), <see langword="null"/> = chọn một phần.
    /// Gán <see langword="true"/> / <see langword="null"/> → chọn hết dòng tick được trong lưới; gán <see langword="false"/> → bỏ chọn các dòng trong lưới (giữ nguyên SP đã chọn đang bị bộ lọc ẩn).</summary>
    public bool? CheckAll
    {
        get
        {
            if (!ShowSelectColumn) return false;
            var total = 0;
            var selected = 0;
            foreach (var row in _filteredRows)
            {
                if (!row.CanSelect) continue;
                total++;
                if (_selectedUnsold.Contains(row.ItemId)) selected++;
                if (selected > 0 && selected < total) return null;
            }
            return total == 0 ? false : selected == total;
        }
        set => SetFilteredSelection(value ?? true);
    }

    private bool CanClearSelection() => !IsDeleteBusy && _selectedUnsold.Count > 0;

    /// <summary>Báo giao diện + nút: tập chọn / lọc / cảnh báo / trạng thái bận đổi.</summary>
    private void OnDeleteSelectionChanged()
    {
        OnPropertyChanged(nameof(IsManualDeleteMode));
        OnPropertyChanged(nameof(IsUnsoldDeleteMode));
        OnPropertyChanged(nameof(DeleteModeText));
        OnPropertyChanged(nameof(ShowSelectColumn));
        OnPropertyChanged(nameof(SelectColumnWidth));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(CoTheXemDaChon));
        OnPropertyChanged(nameof(SelectAllText));
        OnPropertyChanged(nameof(CheckAll));
        OnPropertyChanged(nameof(CanCheckAll));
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
        if (selected && (!ShowSelectColumn || IsDeleteBusy))                       // phòng thủ: chưa ở chế độ chọn / đang tạo yêu cầu thì không nhận (trả ô tick về như cũ)
        {
            _filteredRows.FirstOrDefault(r => r.ItemId == itemId)?.SetSelectedSilently(false);
            return;
        }
        if (!selected && IsDeleteBusy)
        {
            _filteredRows.FirstOrDefault(r => r.ItemId == itemId)?.SetSelectedSilently(true);
            return;
        }
        if (selected) _selectedUnsold.Add(itemId);
        else _selectedUnsold.Remove(itemId);
        OnDeleteSelectionChanged();
    }

    /// <summary>Đổi shop / bật-tắt lọc / đổi số ngày: bỏ hết lựa chọn (lưới sẽ dựng lại ngay sau đó).</summary>
    private void ResetDeleteSelection()
    {
        _selectedUnsold.Clear();
        foreach (var row in _filteredRows) row.SetSelectedSilently(false);
        if (_chiXemDaChon) { _chiXemDaChon = false; OnPropertyChanged(nameof(ChiXemDaChon)); ApplyShopeeFilter(); }     // đang xem "đã chọn" mà hết chọn: dựng lại lưới thường
        OnDeleteSelectionChanged();
    }

    /// <summary>Đổi shop: bỏ chọn + bỏ tick + bỏ thông báo + bỏ khối trạng thái yêu cầu của shop trước (và huỷ lượt đọc trạng thái đang bay).</summary>
    private void ResetDeleteState(bool keepMessage = false)
    {
        ResetDeleteSelection();
        _deleteStatusLoad++;
        if (!keepMessage) DeleteMessage = "";
        DeleteStatusError = "";
        SetDeleteStatus(null);
    }

    private void SetFilteredSelection(bool select)
    {
        if (!CanSelectAll())
        {
            OnPropertyChanged(nameof(CheckAll));
            return;
        }
        foreach (var row in _filteredRows)
        {
            if (!row.CanSelect) continue;
            if (select) _selectedUnsold.Add(row.ItemId);
            else _selectedUnsold.Remove(row.ItemId);
            row.SetSelectedSilently(select);
        }
        OnDeleteSelectionChanged();
    }

    /// <summary>Nút "Chọn tất cả (N)": chọn mọi dòng TICK ĐƯỢC đang hiện trên lưới (kết quả lọc ở chế độ "không bán được"; SP đang hoạt động chưa mất ở chế độ thủ công).</summary>
    [RelayCommand(CanExecute = nameof(CanSelectAll))]
    private void SelectAllUnsold() => SetFilteredSelection(true);

    /// <summary>Nút "Bỏ chọn".</summary>
    [RelayCommand(CanExecute = nameof(CanClearSelection))]
    private void ClearUnsoldSelection() => ResetDeleteSelection();   // bỏ cả SP đang bị bộ lọc ẩn (không chỉ dòng đang hiện)

    // ─────────────── xác nhận gõ số + chọn đường xoá ───────────────

    /// <summary>Hộp "gõ số SP để xác nhận": nhận câu hỏi + số SP, trả chữ user gõ (null = huỷ). null = dùng hộp Có/Không cũ (test cũ), coi như user đã gõ đúng số.</summary>
    private Func<string, int, string?>? _typedConfirm;

    /// <summary>Số user gõ có ĐÚNG là <paramref name="soSp"/>: chỉ chữ số (sau khi cắt khoảng trắng hai đầu), > 0 và bằng đúng số SP. Đúng → số đó; sai → null.</summary>
    internal static int? GoDungSoSp(string? typed, int soSp)
    {
        var t = typed?.Trim();
        if (string.IsNullOrEmpty(t) || soSp <= 0) return null;
        foreach (var c in t) if (c is < '0' or > '9') return null;
        return int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 && n == soSp ? n : null;
    }

    /// <summary>Hỏi xác nhận xoá: có hộp gõ số thì bắt gõ đúng <paramref name="soSp"/> (sai → null, coi như huỷ); không có thì Có/Không như cũ. Trả số đã xác nhận (gửi Hub làm <c>confirmedCount</c>) hoặc null = huỷ.</summary>
    private int? XacNhanXoa(string cauHoi, int soSp)
    {
        if (_typedConfirm is null) return _confirm(cauHoi) ? soSp : null;
        return GoDungSoSp(_typedConfirm(cauHoi, soSp), soSp);
    }

    /// <summary>Số SP CÒN LẠI của yêu cầu <c>pending</c> cùng chế độ đang chờ ở Hub (xoá dần ở cửa sổ xem, chưa xong); null = không có gì để gộp (không có yêu cầu pending, hết SP còn lại, khác chế độ, Hub cũ không báo số).</summary>
    internal int? SoConLaiCoTheGop(string? mode) =>
        _deleteCurrent is { Status: SellerShopDeleteStatuses.Pending, RemainingCount: > 0 and var conLai } cur && cur.Mode == (mode ?? SellerShopDeleteModes.Unsold) ? conLai : null;

    /// <summary>Hỏi xác nhận tạo yêu cầu xoá <paramref name="soSp"/> SP MỚI. Shop đang có yêu cầu dở thì hỏi thêm: GỘP (thêm vào yêu cầu đang chờ, gõ TỔNG = mới + còn lại) hay TẠO MỚI (huỷ phần còn lại, gõ số SP mới).
    /// Trả (số đã gõ đúng — gửi Hub làm <c>confirmedCount</c>, có gộp không) hoặc null = huỷ / gõ sai.</summary>
    private (int DaGo, bool Gop)? HoiXacNhanXoa(string cauHoi, int soSp, string? mode)
    {
        if (SoConLaiCoTheGop(mode) is not { } conLai || _deleteCurrent is not { } cur)
            return XacNhanXoa(cauHoi, soSp) is { } n ? (n, false) : null;
        var tong = soSp + conLai;
        var hoi = cauHoi +
            $"\n\nShop đang có yêu cầu xoá #{cur.RequestId} chưa xong: còn {conLai:N0}/{cur.RequestedCount:N0} SP chưa xoá.\n" +
            $"• Thêm vào yêu cầu đang chờ: tổng {tong:N0} SP (SP trùng chỉ tính một lần, extension xoá cả hai phần cùng lượt).\n" +
            $"• Tạo mới: huỷ phần còn lại của yêu cầu cũ, chỉ xoá {soSp:N0} SP vừa chọn.";
        if (_mergeConfirm is null) return XacNhanXoa(hoi, tong) is { } m ? (m, true) : null;
        if (_mergeConfirm(hoi, soSp, conLai) is not { } kq) return null;
        return GoDungSoSp(kq.DaGo, kq.Gop ? tong : soSp) is { } d ? (d, kq.Gop) : null;
    }

    /// <summary>Có yêu cầu xoá đang chờ (pending) cho shop đang xem → hiện nút "Mở shop để xoá". Từ 09/12/2026 check đơn KHÔNG còn tự xoá (kể cả shop trong vòng check đơn): việc xoá luôn làm ở cửa sổ xem, bằng nút "Xoá các SP đã chọn" của extension.
    /// Nên nút này không còn phụ thuộc shop có trong vòng check đơn hay không.</summary>
    public bool ShowOpenShopForDelete => _deleteCurrent is { Status: SellerShopDeleteStatuses.Pending } && SelectedHubShop is not null;

    private bool CanOpenShopForDelete() => ShowOpenShopForDelete && CanOpenShop() && SelectedHubShop is { } h && SelectedSyncRow?.ShopId == h.ShopId;

    /// <summary>Câu cách xoá của yêu cầu đang pending: luôn xoá ở cửa sổ xem bằng extension (check đơn không tự xoá nữa).
    /// Yêu cầu thiếu số xác nhận (ConfirmedCount không dương — client cũ) thì extension KHÔNG cho xác nhận một chạm, bắt gõ lại số SP — nói rõ để người dùng khỏi ngạc nhiên.</summary>
    internal string DeleteRouteText(SellerShopDeleteRequestInfo r) =>
        r.ConfirmedCount is not > 0 ? "Yêu cầu này chưa có số xác nhận ở Product Man nên app KHÔNG tự xoá: bấm \"Mở shop để xoá\" (hoặc ribbon Product Man → Mở list shop), vào đúng shop, bấm \"Xoá các SP đã chọn\" trên extension, gõ lại số SP rồi \"Xác nhận\" (yêu cầu hết hạn sau 24 giờ)."
        : !r.AutoDelete ? "Yêu cầu này do bản Product Man cũ tạo (không bật tự xoá) nên app KHÔNG tự xoá: bấm \"Mở shop để xoá\", vào đúng shop, bấm \"Xoá các SP đã chọn\" rồi \"Xác nhận\" trên extension (yêu cầu hết hạn sau 24 giờ)."
        : DuongXoaTrongCuaSoXem;

    /// <summary>Hướng dẫn chung: xoá chỉ làm ở cửa sổ xem (hồ sơ Brave riêng của app check đơn), người dùng bấm hai lần trên extension (không gõ lại số SP — đã gõ ở đây).</summary>
    private const string DuongXoaTrongCuaSoXem = "App tự xoá: tự mở list shop và vào đúng shop để xoá (đang có việc tự động khác thì chờ nó xong; đang mở list shop của bạn thì chờ bạn đóng); yêu cầu không tự hết hạn. Bấm Dừng chỉ dừng tự xoá yêu cầu này (bấm \"Chạy lại tự xoá\" để chạy tiếp) — bấm \"Huỷ yêu cầu\" để bỏ hẳn. Muốn xoá tay thì bấm \"Mở shop để xoá\", rồi \"Xoá các SP đã chọn\" và \"Xác nhận\" trên extension.";

    // ─────────────── tạo yêu cầu xoá ───────────────

    /// <summary>Nút "Yêu cầu xoá X SP khỏi Shopee". Xem mô tả lớp.</summary>
    [RelayCommand(CanExecute = nameof(CanRequestDelete))]
    internal async Task RequestDeleteAsync()
    {
        if (SelectedHubShop is not { } shop || !CanRequestDelete) return;
        var thuCong = IsManualDeleteMode;
        if (!thuCong && UnsoldDays is null) return;
        IsDeleteBusy = true;
        try
        {
            if (thuCong) await RequestManualDeleteCoreAsync(shop);
            else await RequestDeleteCoreAsync(shop, UnsoldDays!.Value);
        }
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
            SetDeleteMessage(shop, "Không đọc lại được số liệu bán từ Hub — chưa tạo yêu cầu: " + ex.Message);
            return;
        }
        if (!ReferenceEquals(shop, SelectedHubShop) || !IsUnsoldDeleteMode || UnsoldDays != days)       // đổi chế độ (vd tắt lọc → thủ công) cũng là "bộ lọc đã đổi"
        {
            SetDeleteMessage(shop, "Shop hoặc bộ lọc đã đổi trong lúc đọc số liệu — chưa tạo yêu cầu. Chọn lại rồi bấm lại.");
            return;
        }
        if (info is null)
        {
            SetDeleteMessage(shop, "Hub báo shop chưa ghép shop check đơn (hoặc shop đó đã bị xoá) — chưa tạo yêu cầu.");
            return;
        }
        if (info.OrdersShopId != shop.OrdersShopId)
        {
            SetDeleteMessage(shop, $"Hub trả số liệu của shop check đơn {info.OrdersShopId} nhưng app đang ghép {shop.OrdersShopId} — chưa tạo yêu cầu. Bấm \"Làm mới\".");
            return;
        }

        // 2) Áp số liệu mới như một lượt đọc bình thường: lưới + cảnh báo + tập chọn (SP không còn đạt tự rơi khỏi tập).
        SetSales(info, "");
        ApplyShopeeFilter();
        var rot = truoc.Count(id => !_selectedUnsold.Contains(id));
        var ghiChu = rot > 0 ? $"{rot:N0} SP vừa có đơn / không còn đạt — đã bỏ chọn. " : "";
        if (!CanUseUnsoldFilter)
        {
            SetDeleteMessage(shop, ghiChu + $"Số liệu bán vừa đọc không dùng được ({UnsoldBlockReason}) — chưa tạo yêu cầu.");
            return;
        }
        if (CoCanhBaoDuLieu)
        {
            SetDeleteMessage(shop, ghiChu + "Dữ liệu đơn có cảnh báo sau khi đọc lại — dừng, chưa tạo yêu cầu:\n" + UnsoldWarning);
            return;
        }
        if (_selectedUnsold.Count == 0)
        {
            SetDeleteMessage(shop, ghiChu + "Không còn SP nào đạt điều kiện — chưa tạo yêu cầu.");
            return;
        }

        // 3) Hộp xác nhận.
        var chon = _shopeeAll.Where(p => _selectedUnsold.Contains(p.ItemId)).ToList();       // gồm cả SP đang bị bộ lọc ẩn
        var ids = chon.Select(p => p.ItemId).ToList();
        var skus = string.Join(", ", chon.Take(5).Select(p => string.IsNullOrEmpty(p.ParentSku) ? "(không SKU)" : p.ParentSku));
        var cauHoi = $"Tạo yêu cầu xoá {ids.Count:N0} SP khỏi Shopee?\n\n" +
                     $"Shop: {shop.Name} (shop_id {shop.ShopId})\n" +
                     $"SP: {ids.Count:N0} SP đang hoạt động, không bán được trong {days} ngày.\n" +
                     $"{Math.Min(5, ids.Count)} SKU đầu: {skus}" + (ids.Count > 5 ? $" … (+{ids.Count - 5:N0} SP nữa)" : "") + "\n\n" +
                     "Xoá trên Shopee không hoàn tác được." +
                     "\n\nSau khi tạo: " + DuongXoaTrongCuaSoXem + " " +
                     "Trước khi xoá, Hub tự kiểm lại dữ liệu đơn và từng SP: nếu dữ liệu đơn có cảnh báo hoặc ghép shop đã đổi thì extension không được xoá; SP vừa có đơn bị bỏ ra.";
        if (HoiXacNhanXoa(cauHoi, ids.Count, null) is not { } xn)
        {
            SetDeleteMessage(shop, ghiChu + "Đã huỷ (hoặc gõ sai số SP) — chưa tạo yêu cầu nào.");
            return;
        }

        if (!ReferenceEquals(shop, SelectedHubShop))          // đổi shop / làm mới danh sách trong lúc hộp xác nhận mở: câu hỏi đã hiện không còn khớp với màn → không gửi
        {
            SetDeleteMessage(shop, ghiChu + "Danh sách vừa đổi / được làm mới trong lúc xác nhận — chưa tạo yêu cầu. Chọn lại rồi bấm lại.");
            return;
        }
        await GuiYeuCauXoaAsync(shop, ids, days, null, ghiChu, xn.DaGo, xn.Gop);
    }

    /// <summary>Đợt 2b — xoá THỦ CÔNG: không đọc lại sales, không kiểm cảnh báo dữ liệu / số ngày; chỉ hỏi xác nhận (nói rõ KHÔNG kiểm số liệu bán) rồi gửi <c>mode = manual</c>.</summary>
    private async Task RequestManualDeleteCoreAsync(HubShopRow shop)
    {
        DeleteMessage = "";
        var chon = _shopeeAll.Where(p => LaSpXoaDuoc(p) && _selectedUnsold.Contains(p.ItemId)).ToList();   // gồm cả SP đang bị bộ lọc ẩn
        if (chon.Count == 0)
        {
            SetDeleteMessage(shop, "Chưa chọn SP nào — chưa tạo yêu cầu.");
            return;
        }
        var ids = chon.Select(p => p.ItemId).ToList();
        var skus = string.Join(", ", chon.Take(5).Select(p => string.IsNullOrEmpty(p.ParentSku) ? "(không SKU)" : p.ParentSku));
        var cauHoi = $"Xoá {ids.Count:N0} SP khỏi Shopee (THỦ CÔNG)?\n\n" +
                     $"Shop: {shop.Name} (shop_id {shop.ShopId})\n" +
                     $"SP: {ids.Count:N0} SP đang hoạt động do bạn tự tick.\n" +
                     $"{Math.Min(5, ids.Count)} SKU đầu: {skus}" + (ids.Count > 5 ? $" … (+{ids.Count - 5:N0} SP nữa)" : "") + "\n\n" +
                     "Xoá thủ công — KHÔNG kiểm số liệu bán, SP đang bán chạy cũng bị xoá.\n" +
                     "Xoá trên Shopee không hoàn tác được." +
                     "\n\nSau khi tạo: " + DuongXoaTrongCuaSoXem + " " +
                     "Chưa xoá gì ngay — chỉ xoá khi bạn bấm \"Xác nhận\" trên extension.";
        if (HoiXacNhanXoa(cauHoi, ids.Count, SellerShopDeleteModes.Manual) is not { } xn)
        {
            SetDeleteMessage(shop, "Đã huỷ (hoặc gõ sai số SP) — chưa tạo yêu cầu nào.");
            return;
        }
        if (!ReferenceEquals(shop, SelectedHubShop))
        {
            SetDeleteMessage(shop, "Danh sách vừa đổi / được làm mới trong lúc xác nhận — chưa tạo yêu cầu. Chọn lại rồi bấm lại.");
            return;
        }
        await GuiYeuCauXoaAsync(shop, ids, 0, SellerShopDeleteModes.Manual, "", xn.DaGo, xn.Gop);
    }

    /// <summary>Gửi yêu cầu lên Hub (cả hai chế độ), báo kết quả, bỏ chọn và đọc lại khối trạng thái.</summary>
    private async Task GuiYeuCauXoaAsync(HubShopRow shop, List<long> ids, int days, string? mode, string ghiChu, int confirmedCount, bool gop = false)
    {
        SellerShopDeleteRequestInfo tao;
        try { tao = await _shopee.CreateDeleteRequestAsync(shop.ShopId, ids, days, mode, confirmedCount, gop); }
        catch (Exception ex)
        {
            SetDeleteMessage(shop, ghiChu + "Hub không tạo được yêu cầu xoá: " + LoiYeuCauXoa(ex, mode));
            await LoadDeleteStatusAsync(shop);
            return;
        }
        Log($"{shop.Name}: {(gop ? "gộp vào yêu cầu xoá" : "tạo yêu cầu xoá")} {tao.RequestedCount} SP" + (tao.ExcludedCount > 0 ? $" (Hub loại {tao.ExcludedCount})." : "."));
        SetDeleteMessage(shop, ghiChu + (gop ? $"Đã gộp vào yêu cầu đang chờ: tổng {tao.RequestedCount:N0} SP" : $"Đã tạo yêu cầu xoá {tao.RequestedCount:N0} SP") +
                        (tao.ExcludedCount > 0 ? $"; Hub loại {tao.ExcludedCount:N0} SP vì không còn đủ điều kiện." : ".") +
                        " " + DeleteRouteText(tao));   // một nguồn câu chữ: có số xác nhận → một chạm, không có → nhắc gõ lại số SP
        if (IsSameShop(shop))
        {
            ResetDeleteSelection();
            SetDeleteStatus(tao);
            await LoadDeleteStatusAsync(shop);
        }
        TuXoaSauKhiTaoYeuCau(shop, tao);
    }

    private static string LoiYeuCauXoa(Exception ex, string? mode = null) =>
        // Hub cũ (chưa có mode) bỏ qua trường lạ rồi kiểm Days = 0 → 400 days: báo đúng nguyên nhân thay vì lỗi thô.
        mode == SellerShopDeleteModes.Manual && ex is HttpRequestException && ex.Message.Contains("(400 days", StringComparison.Ordinal)
            ? "Hub chưa cập nhật bản hỗ trợ xoá thủ công — cần deploy Hub."
        : ex.Message.Contains("merge-mode-mismatch", StringComparison.Ordinal)
            ? "Yêu cầu đang chờ khác chế độ (thủ công / không bán được) — không gộp được. Chọn \"Tạo mới\" hoặc huỷ yêu cầu cũ trước. " + ex.Message
        : ex.Message.Contains("confirmed-count", StringComparison.Ordinal)
            ? "Số đã gõ không khớp tổng SP của yêu cầu — chưa tạo gì. " + ex.Message
        : ex.Message.Contains("no-eligible-items", StringComparison.Ordinal)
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
            if (mine == _deleteStatusLoad && IsSameShop(shop))
                DeleteStatusError = "Không đọc được yêu cầu xoá từ Hub: " + ex.Message;
            return;
        }
        if (mine != _deleteStatusLoad || !IsSameShop(shop)) return;
        DeleteStatusError = "";
        SetDeleteStatus(info);
    }

    private void SetDeleteStatus(SellerShopDeleteRequestInfo? info)
    {
        _deleteCurrent = info;
        DeleteStatusText = info is null ? "" : FormatDeleteStatus(info);
        OnPropertyChanged(nameof(DeleteRouteLine));
        OnPropertyChanged(nameof(ShowOpenShopForDelete));
        OpenShopForDeleteCommand.NotifyCanExecuteChanged();
        DoiNutChayLaiTuXoa();
        OnPropertyChanged(nameof(CanCancelDeleteRequest));
        CancelDeleteRequestCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Chữ của khối trạng thái: pending / done / cancelled (chưa có yêu cầu nào thì khối ẩn). Việc xoá luôn do extension làm ở cửa sổ xem nên mọi câu chỉ hướng người dùng tới đó.</summary>
    internal static string FormatDeleteStatus(SellerShopDeleteRequestInfo r)
    {
        static string Gio(DateTimeOffset t) => t.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
        var tc = r.Mode == SellerShopDeleteModes.Manual ? " (thủ công)" : "";
        return r.Status switch
        {
            SellerShopDeleteStatuses.Pending when r.ProgressAt is not null || r.DoneCount is > 0 =>
                $"Đang xoá dần{tc}: đã xoá {r.DoneCount ?? 0:N0}/{r.RequestedCount:N0}, còn {r.RemainingCount ?? Math.Max(0, r.RequestedCount - (r.DoneCount ?? 0)):N0} — mở shop ở cửa sổ xem, bấm \"Xoá các SP đã chọn\" để xoá tiếp" +
                (r.ProgressAt is { } pa ? $" (cập nhật {Gio(pa)})" : ""),
            SellerShopDeleteStatuses.Pending => $"Đang chờ xoá {r.RequestedCount:N0} SP{tc} (tạo {Gio(r.CreatedAt)})" + (r.ClaimedBy is { Length: > 0 } ? " — extension đang xoá" : ""),
            SellerShopDeleteStatuses.Done =>
                $"Lần xoá gần nhất{tc} {Gio(r.FinishedAt ?? r.CreatedAt)}: đã xoá {r.DeletedCount ?? 0:N0}, không xoá {r.NotDeletedCount ?? 0:N0}" +
                (r.Stopped == true ? ", đã dừng giữa chừng" : "") +
                (string.IsNullOrWhiteSpace(r.Message) ? "" : $" — {r.Message.Trim()}"),
            SellerShopDeleteStatuses.Cancelled => $"Yêu cầu{tc} {r.CreatedAt.ToLocalTime().ToString("dd/MM", CultureInfo.InvariantCulture)} đã huỷ" +
                (r.DeletedCount is > 0 ? $" (đã xoá {r.DeletedCount:N0} SP trước khi dừng)" : "") +
                (string.IsNullOrWhiteSpace(r.Message) ? "" : $" — {r.Message.Trim()}"),
            SellerShopDeleteStatuses.Unconfirmed =>
                $"Đã gửi xoá {r.AttemptedCount ?? r.RequestedCount:N0} SP{tc} nhưng chưa xác nhận được — mở shop ở cửa sổ xem và dùng extension để xác nhận lại",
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
            SetDeleteMessage(shop, "Đã huỷ yêu cầu xoá.");
            Log($"{shop.Name}: huỷ yêu cầu xoá #{cur.RequestId}.");
            if (IsSameShop(shop)) SetDeleteStatus(sau);
        }
        catch (Exception ex)
        {
            // Yêu cầu có thể đã xong / bị thay giữa chừng (409 / 404): báo rõ rồi đọc lại trạng thái thật.
            SetDeleteMessage(shop, "Không huỷ được yêu cầu xoá: " + ex.Message);
            if (IsSameShop(shop)) await LoadDeleteStatusAsync(shop);
        }
        finally { IsDeleteBusy = false; }
    }
}
