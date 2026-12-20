using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Coordination;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>
/// <b>Tự xoá SP đang bán theo yêu cầu</b> (plans/2026-12-11-tu-xoa-sp-theo-yeu-cau.md): yêu cầu xoá đã có số xác nhận (<c>ConfirmedCount</c> &gt; 0) được app tự thực hiện — người dùng không phải mở list shop rồi bấm trên extension.
/// Hai chỗ kích: (1) ngay sau khi tạo / gộp yêu cầu thành công; (2) nhịp nền 5 phút (<see cref="TickDongBoNenAsync"/>) gom mọi yêu cầu <c>pending</c> có số xác nhận trên Hub (cứu trường hợp app đóng giữa chừng / việc bị Dừng / lỗi).
/// Việc chạy là của host làn Xem (<see cref="IAutoProductMan.RequestAutoDeleteLive"/>): rảnh ⇒ chạy ngay, đang có việc tự động ⇒ xếp hàng chạy ngay sau đó. Yêu cầu cũ chưa có số xác nhận KHÔNG được tự xoá (xoá tay như trước).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Câu trạng thái việc tự xoá (xếp hàng / đang xoá shop n/N / kết quả) — hiện dưới khối trạng thái yêu cầu xoá; rỗng = ẩn.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAutoXoaText))]
    private string _autoXoaText = "";

    public bool HasAutoXoaText => AutoXoaText.Length > 0;

    /// <summary>Làm mới nút "Chạy lại tự xoá" khi khối trạng thái yêu cầu đổi.</summary>
    private void DoiNutChayLaiTuXoa()
    {
        OnPropertyChanged(nameof(ShowChayLaiTuXoa));
        ChayLaiTuXoaCommand.NotifyCanExecuteChanged();
    }

    private void NoiTuXoaLive()
    {
        if (_moShop is not IAutoProductMan auto) return;
        auto.AutoDeleteLiveStatusChanged += s => _ui(() => KhiTuXoaLiveDoi(s));
    }

    private void KhiTuXoaLiveDoi(AutoDeleteLiveStatus s)
    {
        AutoXoaText = s.Text;
        OnPropertyChanged(nameof(ShowChayLaiTuXoa));
        if (!s.Finished) return;
        // Lượt kết thúc: đọc lại khối trạng thái yêu cầu xoá của shop đang xem (đã xoá xong / lỗi / còn dở).
        if (SelectedHubShop is { } shop) _ = LoadDeleteStatusAsync(shop);
    }

    private AutoDeleteLiveTarget MucTieuTuXoa(long sellerShopId, string? tenShop, SellerShopDeleteRequestInfo? yeuCau = null)
    {
        var hang = HubShops.FirstOrDefault(h => h.ShopId == sellerShopId);
        string? username = null, ordersName = null;
        if (Accounts.FirstOrDefault(a => a.PmAccountId is not null && LinkedShopId(a) == sellerShopId) is { } pmForm)
        {
            username = !string.IsNullOrWhiteSpace(pmForm.PmShopLogin) ? pmForm.PmShopLogin.Trim()
                : !string.IsNullOrWhiteSpace(pmForm.Label) ? pmForm.Label.Trim() : null;
            ordersName = string.IsNullOrWhiteSpace(pmForm.Label) ? username : pmForm.Label.Trim();
        }
        if (username is null && hang?.OrdersShopId is { } oid && OrdersShops.FirstOrDefault(o => o.Id == oid)?.Shop is { } s)
        {
            username = string.IsNullOrWhiteSpace(s.Username) ? null : s.Username.Trim();
            ordersName = string.IsNullOrWhiteSpace(s.Name) ? null : s.Name.Trim();
        }
        return new AutoDeleteLiveTarget(sellerShopId, username, ordersName, tenShop ?? hang?.Name, yeuCau?.RequestId ?? 0, yeuCau?.ConfirmedCount ?? 0);
    }

    /// <summary>Hỏi người dùng (mặc định Không) có đóng cửa sổ list shop DO HỌ MỞ để tự xoá chạy ngay không. Không có cửa sổ của người dùng ⇒ false (không cần hỏi, host tự lo).</summary>
    private bool HoiDongCuaSoDeTuXoa(IAutoProductMan auto)
    {
        if (!auto.CuaSoListShopCuaNguoiDung) return false;
        return _confirmMacDinhKhong("Tự xoá SP đang bán cần mở cửa sổ list shop riêng cho việc xoá.\nĐang có cửa sổ list shop do bạn mở — đóng nó để tự xoá chạy ngay?\n\nChọn Không: giữ nguyên cửa sổ của bạn, tự xoá sẽ chạy khi bạn đóng nó.");
    }

    /// <summary>Yêu cầu của shop đang xem có được app tự xoá (autoDelete + số xác nhận) và đang chờ không.</summary>
    private bool YeuCauDangChoTuXoa => _deleteCurrent is { Status: SellerShopDeleteStatuses.Pending, AutoDelete: true, ConfirmedCount: > 0 };

    /// <summary>Nút "Chạy lại tự xoá": bỏ dấu Dừng / số lần lỗi của yêu cầu đang chờ rồi nhờ host chạy lại (hỏi trước nếu phải đóng cửa sổ list shop của bạn).</summary>
    public bool ShowChayLaiTuXoa => YeuCauDangChoTuXoa && _moShop is IAutoProductMan && SelectedHubShop is not null;

    [RelayCommand(CanExecute = nameof(ShowChayLaiTuXoa))]
    internal void ChayLaiTuXoa()
    {
        try
        {
            if (!ShowChayLaiTuXoa || _moShop is not IAutoProductMan auto || SelectedHubShop is not { } shop || _deleteCurrent is not { } yc) return;
            var dong = HoiDongCuaSoDeTuXoa(auto);
            var ack = auto.RequestAutoDeleteLive([MucTieuTuXoa(shop.ShopId, shop.Name, yc)], true, dong);
            AutoXoaText = ack.Message;
            Log($"{shop.Name}: chạy lại tự xoá SP — {ack.Message}");
        }
        catch (Exception ex) { Log($"Chạy lại tự xoá SP lỗi — {ex.Message}"); }
    }

    /// <summary>Sau khi tạo / gộp yêu cầu: có số xác nhận ⇒ nhờ host tự xoá ngay (hoặc xếp hàng). Không ném.</summary>
    private void TuXoaSauKhiTaoYeuCau(HubShopRow shop, SellerShopDeleteRequestInfo tao)
    {
        try
        {
            // CHỈ yêu cầu autoDelete (Hub mới + Product Man mới gửi opt-in): Hub cũ / yêu cầu cũ ⇒ không tự xoá, người dùng xoá tay bằng extension.
            if (tao.Status != SellerShopDeleteStatuses.Pending || tao.ConfirmedCount is not > 0 || !tao.AutoDelete) return;
            if (_moShop is not IAutoProductMan auto) return;
            var dong = HoiDongCuaSoDeTuXoa(auto);
            var ack = auto.RequestAutoDeleteLive([MucTieuTuXoa(shop.ShopId, shop.Name, tao)], true, dong);
            AutoXoaText = ack.Message;
            Log($"{shop.Name}: tự xoá SP — {ack.Message}");
        }
        catch (Exception ex) { Log($"{shop.Name}: tự xoá SP lỗi — {ex.Message}"); }
    }

    /// <summary>Nhịp nền: mọi yêu cầu pending có số xác nhận trên Hub ⇒ nhờ host tự xoá (host tự bỏ shop vừa thử / đang tạm dừng sau Dừng). Hub cũ (không có route) ⇒ im lặng. Không ném.</summary>
    internal async Task TuXoaTheoNhipNenAsync()
    {
        try
        {
            if (_moShop is not IAutoProductMan auto) return;
            var ds = await _shopee.ListPendingDeleteRequestsAsync();
            if (ds is null) return;   // Hub lỗi / cũ (404): không biết danh sách ⇒ không dọn gì
            // Biết chắc danh sách yêu cầu còn pending (kể cả rỗng): trạng thái bền của yêu cầu đã done / huỷ / thay thì bỏ im lặng.
            auto.DonTrangThaiYeuCauDaXong(ds.Where(r => r.Status == SellerShopDeleteStatuses.Pending).Select(r => (r.ShopId, r.RequestId)).ToList());
            if (ds.Count == 0) return;
            // Chỉ yêu cầu autoDelete (Hub cũ không có cờ ⇒ false ⇒ bỏ). Mỗi shop lấy yêu cầu MỚI nhất.
            var muc = ds.Where(r => r.Status == SellerShopDeleteStatuses.Pending && r.ConfirmedCount is > 0 && r.AutoDelete)
                .GroupBy(r => r.ShopId).Select(g => g.OrderByDescending(r => r.RequestId).First()).Select(r => MucTieuTuXoa(r.ShopId, null, r)).ToList();
            if (muc.Count == 0) return;
            var ack = auto.RequestAutoDeleteLive(muc, false);   // nhịp nền: KHÔNG BAO GIỜ đóng cửa sổ list shop của người dùng (host xếp hàng chờ nó đóng)
            if (ack.State is AutoDeleteLiveState.Started or AutoDeleteLiveState.Queued || ack.Blocked)
            {
                AutoXoaText = ack.Message;
                Log("Nhịp nền: " + ack.Message);
            }
        }
        catch (Exception ex) { Log($"Nhịp nền tự xoá SP lỗi: {ex.Message}"); }
    }
}
