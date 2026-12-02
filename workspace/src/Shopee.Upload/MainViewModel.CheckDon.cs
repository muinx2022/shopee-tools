using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Forms;
using Shopee.Upload.Import;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>
/// Tự thêm shop của app check đơn vào danh sách shop. Nguồn: danh sách shop check đơn trên Hub (<see cref="OrdersShops"/>, app check đơn
/// "báo danh" mọi shop nó thấy). Shop đã có (theo <see cref="SellerAccount.OrdersShopId"/> hoặc nhãn / tài khoản Shopee trùng username / tên) thì
/// bỏ qua; shop user đã xoá (<see cref="UploadUiState.LoadDeletedOrdersShopIds"/>) cũng bỏ qua.
/// <para>Ghi NGAY vào <c>seller-accounts.json</c> nhưng KHÔNG lưu form đang sửa: đọc lại file từ đĩa, thêm tài khoản mới, ghi lại
/// (<see cref="SellerAccountStore.AppendAccounts"/>), rồi thêm form SẠCH tương ứng + thêm vào <c>_loaded</c> (bản gốc để lần "Lưu" sau ghép đúng
/// <see cref="SellerAccount.OrdersShopId"/> / thuộc tính lạ). <see cref="IsDirty"/> và mọi ô user đang sửa giữ nguyên; "Lưu" sau đó ghi lại cả shop
/// tự thêm vì chúng đã nằm trong <see cref="Accounts"/>.</para>
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Chu kỳ chạy nền (App bật <c>DispatcherTimer</c> theo chu kỳ này).</summary>
    public static readonly TimeSpan ChuKyDongBoNen = TimeSpan.FromMinutes(5);

    /// <summary>Một nhịp chạy nền (mỗi <see cref="ChuKyDongBoNen"/>): đọc lại như "Làm mới" (cũng là cách thử lại khi lần đọc trước lỗi) rồi tự thêm shop check đơn mới. Bỏ qua khi một lượt đọc khác đang chạy.
    /// Không ném.</summary>
    public async Task TickDongBoNenAsync()
    {
        if (!_autoThemShopCheckDon || _tickBusy || _refreshing > 0 || LoadFailed) return;
        _tickBusy = true;
        try
        {
            await RefreshShopeeShopsAsync();                 // đọc cả hai danh sách (shop Shopee + shop check đơn); chỉ khi cả hai thành công mới tự thêm
        }
        catch (Exception ex) { Log($"Đồng bộ nền với Hub lỗi: {ex.Message}"); }
        finally { _tickBusy = false; }
    }

    /// <summary>Thêm các shop check đơn chưa có vào danh sách + file. Không ném (lỗi → một dòng log, lần chạy nền sau thử lại).</summary>
    private void ThemShopTuCheckDon(IReadOnlyList<SellerShopInfo> sellerShops)
    {
        if (!_autoThemShopCheckDon || LoadFailed || OrdersShops.Count == 0) return;
        try
        {
            var boQua = _uiState.LoadDeletedOrdersShopIds();
            var ordersShops = OrdersShops.Select(o => o.Shop).ToList();
            // Bản chụp các shop đang trên form (nhãn / tài khoản đang gõ, chưa lưu cũng tính) + OrdersShopId của bản gốc đã nạp.
            var onForm = Accounts.Select(f => new SellerAccount
            {
                Id = f.Id,
                Label = f.Label,
                ShopeeLogin = f.ShopeeLogin,
                ShopeeShopId = LinkedShopId(f),
                OrdersShopId = _loaded.Accounts.FirstOrDefault(a => string.Equals(a.Id, f.Id, StringComparison.OrdinalIgnoreCase))?.OrdersShopId,
            }).ToList();
            // Việc làm nhanh trước khi đụng file: không có gì để thêm thì khỏi đọc đĩa.
            if (GhepShopCheckDon.KeHoachThemShopTuCheckDon(onForm, ordersShops, boQua, sellerShops).Count == 0) return;

            var added = _store.AppendAccounts(onDisk =>
            {
                // Lên kế hoạch lại trên dữ liệu VỪA đọc từ đĩa + form: shop có trong file mà user đã gỡ khỏi form (chưa lưu) cũng không thêm lại.
                var plan = GhepShopCheckDon.KeHoachThemShopTuCheckDon([.. onForm, .. onDisk.Accounts], ordersShops, boQua, sellerShops);
                var used = new List<string>(onDisk.Accounts.Select(a => a.Id));
                used.AddRange(onDisk.RetiredIds);
                var result = new List<SellerAccount>();
                foreach (var o in plan)
                {
                    var id = NewAccountId(used);
                    used.Add(id);
                    result.Add(new SellerAccount { Id = id, Label = GhepShopCheckDon.NhanShop(o), Enabled = true,
                        ImageKey = SellerAccount.NewImageKey(), OrdersShopId = o.Id });
                }
                return result;
            });
            if (added.Count == 0) return;

            BeginRowsBatch();
            try
            {
                foreach (var a in added)
                {
                    _loaded.Accounts.Add(a);                 // bản gốc cho lần Lưu sau (giữ OrdersShopId + thuộc tính lạ)
                    AddForm(SellerFormMapper.ToForm(a));     // form sạch: KHÔNG gọi OnEdited / đặt IsDirty
                    Log($"Tự thêm shop \"{a.Label}\" từ app check đơn.");
                }
            }
            finally { EndRowsBatch(); }
            Revalidate();
        }
        catch (Exception ex) { Log($"Không tự thêm được shop từ app check đơn: {ex.Message}"); }
    }
}
