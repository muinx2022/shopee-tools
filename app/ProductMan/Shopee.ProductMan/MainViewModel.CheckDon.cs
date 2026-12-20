using System.Globalization;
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
        if (!_enableBackgroundSync || _tickBusy || _refreshing > 0 || LoadFailed) return;
        _tickBusy = true;
        try
        {
            await RefreshShopeeShopsAsync(nen: true);        // không nạp lại SP của shop đang xem khi dữ liệu Hub của nó không đổi; đọc cả hai danh sách (shop Shopee + shop check đơn); chỉ khi cả hai thành công mới tự thêm
            await TuGhepShopBanAsync();                      // tự ghép shop bán ↔ shop check đơn trên Hub (luật cũ của vòng đồng bộ SP check đơn)
            await LamMoiTrangThaiXoaNenAsync();              // khối trạng thái yêu cầu xoá: check đơn xoá / xác nhận xong sau khi người dùng chọn shop thì khối vẫn tự cập nhật
            await TuXoaTheoNhipNenAsync();                   // yêu cầu xoá đã có số xác nhận mà chưa ai xoá ⇒ nhờ app tự xoá (xếp hàng nếu đang có việc tự động)
        }
        catch (Exception ex) { Log($"Đồng bộ nền với Hub lỗi: {ex.Message}"); }
        finally { _tickBusy = false; }
    }

    /// <summary>
    /// <b>Tự ghép shop bán (Hub) ↔ shop check đơn</b> — việc mà bước "Đồng bộ SP" của check đơn từng làm (<c>DongBoSanPhamVong.Ghep</c>, bỏ 10/12/2026 cùng đồng bộ SP; không còn ai ghi <c>seller_shops.orders_shop_id</c> tự động).
    /// Chạy ở nhịp nền SAU khi vừa đọc cả hai danh sách từ Hub thành công; luật ở <see cref="GhepShopCheckDon.KeHoachTuGhepShopBan"/> (khớp username duy nhất, KHÔNG ghi đè ghép có sẵn, không giành, không ghép lại sau khi người dùng bỏ ghép).
    /// Mỗi cặp một PUT (giống nút "Ghép"); lỗi PUT thì log, nhịp sau thử lại. Nút "Ghép" / "Dùng gợi ý" thủ công giữ nguyên. Không ném.
    /// </summary>
    internal async Task TuGhepShopBanAsync()
    {
        if (!_enableBackgroundSync || LoadFailed || !_docShopsHubOk || _ordersShopsLoadFailed || OrdersShops.Count == 0 || HubShops.Count == 0 || IsSavingOrdersShop) return;
        try
        {
            var daTuGhep = _uiState.LoadAutoLinkedSellerShopIds();
            var plan = GhepShopCheckDon.KeHoachTuGhepShopBan(HubShops.Select(h => h.Info with { OrdersShopId = h.OrdersShopId }), OrdersShops.Select(o => o.Shop), daTuGhep);
            if (plan.DanhDau.Count > 0) _uiState.AddAutoLinkedSellerShopIds(plan.DanhDau);
            foreach (var (sellerId, ordersId) in plan.Ghep)
            {
                var hang = HubShops.FirstOrDefault(h => h.ShopId == sellerId);
                var dich = OrdersShops.FirstOrDefault(o => o.Id == ordersId);
                if (hang is null || dich is null || hang.OrdersShopId is not null) continue;
                try { await _shopee.SetOrdersShopAsync(sellerId, ordersId); }
                catch (Exception ex) { Log($"Tự ghép \"{hang.Name}\" với shop check đơn \"{dich.Display}\" chưa được ({ex.Message}) — nhịp sau thử lại."); continue; }
                hang.OrdersShopId = ordersId;
                ApDungSoShopeeBao(hang);
                _uiState.AddAutoLinkedSellerShopIds([sellerId]);
                Log($"Tự ghép shop \"{hang.Name}\" với shop check đơn \"{dich.Display}\" (tên trùng username) — bỏ ghép được nếu sai.");
                if (ReferenceEquals(hang, SelectedHubShop)) SyncOrdersPick();
            }
        }
        catch (Exception ex) { Log($"Tự ghép shop bán với shop check đơn lỗi: {ex.Message}"); }
    }

    /// <summary>Đọc lại (MỘT GET <c>current</c>) khối trạng thái yêu cầu xoá của shop đang xem khi nó còn dang dở (pending / unconfirmed) — check đơn hay extension có thể đã đổi trạng thái trên Hub.
    /// Bỏ qua khi đang tạo / huỷ yêu cầu. Không ném.</summary>
    internal async Task LamMoiTrangThaiXoaNenAsync()
    {
        if (IsDeleteBusy || SelectedHubShop is not { } shop || _deleteCurrent is not { Status: SellerShopDeleteStatuses.Pending or SellerShopDeleteStatuses.Unconfirmed }) return;
        try { await LoadDeleteStatusAsync(shop); }
        catch (Exception ex) { Log($"Làm mới trạng thái xoá lỗi: {ex.Message}"); }
    }

    /// <summary>&gt; 0: ô form đang được app tự ghi (đã nằm trong file) → <see cref="OnEdited"/> không đặt <see cref="IsDirty"/>.</summary>
    private int _silentEdits;

    /// <summary>Tự gắn shop_id Shopee cho shop chưa gắn theo GHÉP SẴN TRÊN HUB (<see cref="GhepShopCheckDon.KeHoachGanShopTheoGhepHub"/>).
    /// Ghi NGAY hai trường (<c>ShopeeShopId</c>, <c>OrdersShopId</c>) vào file qua <see cref="SellerAccountStore.LinkShopeeShops"/> (đọc lại đĩa, không lưu
    /// form đang sửa), rồi cập nhật <c>_loaded</c> + ô shop_id của form KHÔNG đánh dấu chưa lưu. Form mà user đã gõ gì vào ô shop_id thì bỏ qua.
    /// Không ném.</summary>
    private void GanShopTheoGhepHub(IReadOnlyList<SellerShopInfo> sellerShops)
    {
        if (!_enableBackgroundSync || LoadFailed || OrdersShops.Count == 0) return;
        try
        {
            var ordersShops = OrdersShops.Select(o => o.Shop).ToList();
            // Form user đã gõ gì vào ô shop_id (kể cả chuỗi sai) → để yên.
            var typed = Accounts.Where(f => f.ShopeeShopId.Trim().Length > 0).Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var onForm = Accounts.Select(f => new SellerAccount
            {
                Id = f.Id,
                Label = f.Label,
                ShopeeLogin = f.ShopeeLogin,
                ShopeeShopId = LinkedShopId(f),
                OrdersShopId = _loaded.Accounts.FirstOrDefault(a => string.Equals(a.Id, f.Id, StringComparison.OrdinalIgnoreCase))?.OrdersShopId,
            }).ToList();
            var formIds = onForm.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (GhepShopCheckDon.KeHoachGanShopTheoGhepHub(onForm, ordersShops, sellerShops).Count == 0) return;

            var applied = _store.LinkShopeeShops(onDisk =>
            {
                // Dữ liệu vừa đọc từ đĩa: tài khoản chỉ còn trên đĩa (đã gỡ khỏi form, chưa lưu) giữ shop_id của nó; tài khoản trên form mà đĩa đã có shop_id thì không đụng.
                var snapshot = new List<SellerAccount>();
                foreach (var a in onForm)
                {
                    var d = onDisk.Accounts.FirstOrDefault(x => string.Equals(x.Id, a.Id, StringComparison.OrdinalIgnoreCase));
                    snapshot.Add(new SellerAccount { Id = a.Id, Label = a.Label, ShopeeLogin = a.ShopeeLogin,
                        ShopeeShopId = a.ShopeeShopId ?? d?.ShopeeShopId, OrdersShopId = a.OrdersShopId ?? d?.OrdersShopId });
                }
                snapshot.AddRange(onDisk.Accounts.Where(x => !formIds.Contains(x.Id)));
                return GhepShopCheckDon.KeHoachGanShopTheoGhepHub(snapshot, ordersShops, sellerShops)
                    .Where(p => !typed.Contains(p.AccountId) && formIds.Contains(p.AccountId)).ToList();
            });
            if (applied.Count == 0) return;

            BeginRowsBatch();
            _silentEdits++;
            try
            {
                foreach (var (id, shopId, ordersId) in applied)
                {
                    var f = Accounts.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (f is null) continue;
                    if (_loaded.Accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) is { } orig)
                    {
                        orig.ShopeeShopId = shopId;
                        orig.OrdersShopId ??= ordersId;
                    }
                    f.ShopeeShopId = shopId.ToString(CultureInfo.InvariantCulture);
                    var name = sellerShops.FirstOrDefault(s => s.ShopId == shopId)?.Name?.Trim() ?? "";
                    Log($"Tự gắn \"{f.DisplayName}\" với shop Shopee \"{name}\" ({shopId}) theo ghép trên Hub.");
                }
            }
            finally
            {
                _silentEdits--;
                EndRowsBatch();                              // dựng lại danh sách gộp: shop Hub vừa gắn rời nhóm "chưa thêm", dòng shop hiện trạng thái đồng bộ
            }
            Revalidate();
        }
        catch (Exception ex) { Log($"Không tự gắn được shop Shopee theo ghép trên Hub: {ex.Message}"); }
    }

    private static readonly System.Text.Json.JsonSerializerOptions SoSanhJson = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    /// <summary>Gợi ý xoá đã log trong phiên này (mỗi shop một dòng log, không lặp mỗi 5 phút).</summary>
    private readonly HashSet<string> _daGoiYXoa = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Form có sửa chưa lưu so với bản đã nạp / đã lưu (<c>_loaded</c>)? Shop chưa có trong <c>_loaded</c> (mới thêm, chưa lưu) coi là có sửa.</summary>
    private bool FormCoSuaChuaLuu(AccountForm f)
    {
        var orig = _loaded.Accounts.FirstOrDefault(a => string.Equals(a.Id, f.Id, StringComparison.OrdinalIgnoreCase));
        if (orig is null) return true;
        try
        {
            var now = SellerFormMapper.ToAccount(f, [], orig);
            return System.Text.Json.JsonSerializer.Serialize(now, SoSanhJson) != System.Text.Json.JsonSerializer.Serialize(orig, SoSanhJson);
        }
        catch { return true; }                               // không so được → coi là có sửa (không xoá)
    }

    /// <summary>Shop trong danh sách mà app check đơn không có (xem <see cref="GhepShopCheckDon.KeHoachDonShopKhongCoBenCheckDon"/>): không thêm tay →
    /// TỰ XOÁ (kể cả shop đã đồng bộ; KHÔNG ghi <c>deletedOrdersShopIds</c> để shop quay lại vẫn tự thêm lại; KHÔNG đụng thư mục profile); thêm tay → chỉ hiện ghi chú "nên xoá" + một dòng log.
    /// Ghi NGAY vào file qua <see cref="SellerAccountStore.RemoveAccounts"/> (đọc lại đĩa, chỉ gỡ đúng các mã đó) rồi cập nhật <c>_loaded</c> + form, KHÔNG đánh dấu
    /// chưa lưu và không lưu sửa của form khác. Bỏ qua form có sửa chưa lưu (và shop đang chọn khi form đang sửa). Không ném.</summary>
    private void DonShopKhongCoBenCheckDon(IReadOnlyList<SellerShopInfo> sellerShops)
    {
        if (!_autoThemShopCheckDon || LoadFailed || OrdersShops.Count == 0) return;
        try
        {
            var ordersShops = OrdersShops.Select(o => o.Shop).ToList();
            // Gợi ý: tính trên cái user đang thấy (nhãn / tài khoản đang gõ cũng tính).
            var onForm = Accounts.Select(f => new SellerAccount
            {
                Id = f.Id,
                Label = f.Label,
                ShopeeLogin = f.ShopeeLogin,
                ShopeeShopId = LinkedShopId(f),
                PmAccountId = f.PmAccountId,
                ThemTay = f.ThemTay ? true : null,
                OrdersShopId = _loaded.Accounts.FirstOrDefault(a => string.Equals(a.Id, f.Id, StringComparison.OrdinalIgnoreCase))?.OrdersShopId,
            }).ToList();
            var view = GhepShopCheckDon.KeHoachDonShopKhongCoBenCheckDon(onForm, ordersShops, sellerShops);
            var suggest = view.GoiY.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Accounts)
            {
                var text = suggest.Contains(f.Id) ? "Không có bên check đơn — nên xoá" : "";
                if (f.GoiYXoa != text) f.GoiYXoa = text;
                if (text.Length > 0 && _daGoiYXoa.Add(f.Id))
                    Log($"Gợi ý xoá shop \"{f.DisplayName}\": không có bên app check đơn (shop thêm tay) — bấm Xoá nếu không cần.");
            }
            if (view.CanhBao is { } warn0) Log($"Không tự xoá shop nào: {warn0}");

            // Xoá thật: tính trên dữ liệu VỪA ĐỌC từ đĩa; bỏ qua form có sửa chưa lưu và shop đã bị gỡ khỏi form (chưa lưu).
            var formIds = Accounts.Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var skip = Accounts.Where(f => FormCoSuaChuaLuu(f) || (ReferenceEquals(f, Selected) && IsDirty)).Select(f => f.Id).ToList();
            var warned = false;
            var removed = _store.RemoveAccounts(onDisk =>
            {
                var plan = GhepShopCheckDon.KeHoachDonShopKhongCoBenCheckDon(onDisk.Accounts, ordersShops, sellerShops, skip);
                if (plan.CanhBao is { } w && !warned && view.CanhBao is null) { warned = true; Log($"Không tự xoá shop nào: {w}"); }
                return plan.Xoa.Where(formIds.Contains).ToList();
            });
            if (removed.Count == 0) return;

            var candidateSids = new HashSet<long>();
            BeginRowsBatch();
            _silentEdits++;
            _removingAccount = true;
            try
            {
                foreach (var gone in removed)
                {
                    if (gone.ShopeeShopId is { } gsid && gsid > 0) candidateSids.Add(gsid);
                    var f = Accounts.FirstOrDefault(x => string.Equals(x.Id, gone.Id, StringComparison.OrdinalIgnoreCase));
                    if (LinkedShopId(f) is { } fsid && fsid > 0) candidateSids.Add(fsid);
                    _loaded.Accounts.RemoveAll(a => string.Equals(a.Id, gone.Id, StringComparison.OrdinalIgnoreCase));
                    if (!_loaded.RetiredIds.Contains(gone.Id, StringComparer.OrdinalIgnoreCase)) _loaded.RetiredIds.Add(gone.Id);
                    if (f is not null)
                    {
                        var i = Accounts.IndexOf(f);
                        f.Edited -= OnEdited;
                        f.PropertyChanged -= OnAccountPropertyChanged;
                        Accounts.Remove(f);
                        if (ReferenceEquals(Selected, f)) Selected = Accounts.Count == 0 ? null : Accounts[Math.Min(i, Accounts.Count - 1)];
                    }
                    Log($"Tự xoá shop \"{(string.IsNullOrWhiteSpace(gone.Label) ? gone.Id : gone.Label)}\": không có bên app check đơn.");
                }
            }
            finally
            {
                _removingAccount = false;
                _silentEdits--;
                EndRowsBatch();
            }
            Revalidate();
            var sidsToDelete = candidateSids.Where(sid => sid > 0 && !IsShopIdStillInUse(sid)).ToList();
            if (sidsToDelete.Count > 0)
            {
                _uiState.AddPendingDeleteSellerShopIds(sidsToDelete);
                _ = FlushPendingHubShopDeletesAsync();
            }
        }
        catch (Exception ex) { Log($"Không tự dọn được shop không có bên app check đơn: {ex.Message}"); }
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
