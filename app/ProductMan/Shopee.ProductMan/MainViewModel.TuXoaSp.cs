using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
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

    private void NoiTuXoaLive()
    {
        if (_moShop is not IAutoProductMan auto) return;
        auto.AutoDeleteLiveStatusChanged += s => _ui(() => KhiTuXoaLiveDoi(s));
    }

    private void KhiTuXoaLiveDoi(AutoDeleteLiveStatus s)
    {
        AutoXoaText = s.Text;
        if (!s.Finished) return;
        // Lượt kết thúc: đọc lại khối trạng thái yêu cầu xoá của shop đang xem (đã xoá xong / lỗi / còn dở).
        if (SelectedHubShop is { } shop) _ = LoadDeleteStatusAsync(shop);
    }

    private AutoDeleteLiveTarget MucTieuTuXoa(long sellerShopId, string? tenShop)
    {
        var hang = HubShops.FirstOrDefault(h => h.ShopId == sellerShopId);
        string? username = null, ordersName = null;
        if (hang?.OrdersShopId is { } oid && OrdersShops.FirstOrDefault(o => o.Id == oid)?.Shop is { } s)
        {
            username = string.IsNullOrWhiteSpace(s.Username) ? null : s.Username.Trim();
            ordersName = string.IsNullOrWhiteSpace(s.Name) ? null : s.Name.Trim();
        }
        return new AutoDeleteLiveTarget(sellerShopId, username, ordersName, tenShop ?? hang?.Name);
    }

    /// <summary>Sau khi tạo / gộp yêu cầu: có số xác nhận ⇒ nhờ host tự xoá ngay (hoặc xếp hàng). Không ném.</summary>
    private void TuXoaSauKhiTaoYeuCau(HubShopRow shop, SellerShopDeleteRequestInfo tao)
    {
        try
        {
            if (tao.Status != SellerShopDeleteStatuses.Pending || tao.ConfirmedCount is not > 0) return;
            if (_moShop is not IAutoProductMan auto) return;
            var ack = auto.RequestAutoDeleteLive([MucTieuTuXoa(shop.ShopId, shop.Name)], true);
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
            if (ds is null || ds.Count == 0) return;
            var muc = ds.Where(r => r.Status == SellerShopDeleteStatuses.Pending && r.ConfirmedCount is > 0)
                .GroupBy(r => r.ShopId).Select(g => MucTieuTuXoa(g.Key, null)).ToList();
            if (muc.Count == 0) return;
            var ack = auto.RequestAutoDeleteLive(muc, false);
            if (ack.State is AutoDeleteLiveState.Started or AutoDeleteLiveState.Queued)
            {
                AutoXoaText = ack.Message;
                Log("Nhịp nền: " + ack.Message);
            }
        }
        catch (Exception ex) { Log($"Nhịp nền tự xoá SP lỗi: {ex.Message}"); }
    }
}
