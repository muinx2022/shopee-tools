using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shopee.Core.Coordination;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Infrastructure;

/// <summary>
/// Cầu nối shell Suite giữa module Đơn hàng (<see cref="IXoaSpTheoYeuCauHub"/>, không biết Hub) và <see cref="HubClient"/>: check đơn TỰ XOÁ SP đang bán theo yêu cầu đã được người dùng gõ xác nhận số lượng
/// ở Product Man. TOKEN Hub không bao giờ rời process này. Quy ước: Hub chưa nối / lỗi mạng ⇒ "không làm gì" (null / false), KHÔNG ném — trừ huỷ chủ động (ct).
/// <para>Khớp shop: nhãn <c>shopLogin</c> (so không phân biệt hoa/thường với <c>orders-shops.username</c>) → id shop check đơn → seller shop có <c>OrdersShopId</c> = id đó (PHẢI duy nhất, mơ hồ ⇒ không làm).
/// Yêu cầu chỉ được nhận khi <c>current</c> đang <c>pending</c> VÀ có <c>ConfirmedCount &gt; 0</c> (yêu cầu cũ không có số đã gõ thì check đơn bỏ qua — extension vẫn xử được).</para>
/// </summary>
public sealed class XoaSpTheoYeuCauHub : IXoaSpTheoYeuCauHub
{
    private readonly Func<HubClient?> _layClient;
    private readonly Func<DateTimeOffset> _now;

    /// <summary>Tên bên thực thi gửi Hub (claim / result): <c>orders:&lt;máy&gt;</c>.</summary>
    public string Executor { get; }

    public XoaSpTheoYeuCauHub(Func<HubClient?> layClient, string? tenMay = null, Func<DateTimeOffset>? now = null)
    {
        _layClient = layClient;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        var ten = string.IsNullOrWhiteSpace(tenMay) ? Environment.MachineName : tenMay.Trim();
        var e = "orders:" + ten;
        Executor = e.Length > SellerShopLimits.MaxExecutorLength ? e[..SellerShopLimits.MaxExecutorLength] : e;
    }

    /// <summary>Số phút giữ chỗ mỗi lần claim / gia hạn (gia hạn lại trước mỗi lô).</summary>
    internal const int PhutGiuCho = 15;

    public void BaoGheShop(string shopLogin)
    {
        if (string.IsNullOrWhiteSpace(shopLogin)) { return; }
        _ = Task.Run(() => BaoGheShopAsync(shopLogin, CancellationToken.None));
    }

    /// <summary>Phần async của <see cref="BaoGheShop"/> (test gọi trực tiếp). Nuốt mọi lỗi.</summary>
    internal async Task BaoGheShopAsync(string shopLogin, CancellationToken ct)
    {
        try
        {
            var client = _layClient();
            if (client is null) { return; }
            await client.PushOrdersShopVisitAsync(new OrdersShopVisitRequest { ShopUsername = shopLogin.Trim(), VisitedAt = _now() }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Trace.WriteLine("[XoaSpTheoYeuCauHub] Báo ghé shop lỗi: " + ex.Message); }
    }

    public async Task<YeuCauXoaSp?> TimYeuCauAsync(string shopLogin, CancellationToken ct)
    {
        try
        {
            var client = _layClient();
            if (client is null || string.IsNullOrWhiteSpace(shopLogin)) { return null; }
            var ordersShops = await client.GetSellerShopOrdersShopsAsync(ct).ConfigureAwait(false);
            var nhan = shopLogin.Trim();
            var khop = ordersShops.Where(s => string.Equals(s.Username?.Trim(), nhan, StringComparison.OrdinalIgnoreCase)).ToList();
            if (khop.Count != 1) { return null; }
            var seller = (await client.GetSellerShopsAsync(ct).ConfigureAwait(false)).Where(s => s.OrdersShopId == khop[0].Id).ToList();
            if (seller.Count != 1) { return null; }
            var cur = await client.GetSellerShopDeleteCurrentAsync(seller[0].ShopId, ct).ConfigureAwait(false);
            if (cur is null || cur.Status != SellerShopDeleteStatuses.Pending || cur.ConfirmedCount is not > 0) { return null; }
            if (cur.ClaimedBy is not null && SellerShopDeleteConfirm.BiBenKhacGiu(cur.ClaimedBy, cur.ClaimUntil, Executor, _now())) { return null; }
            if (cur.CreatedAt.AddHours(SellerShopLimits.DeleteRequestTtlHours) <= _now()) { return null; }
            return new YeuCauXoaSp(cur.RequestId, seller[0].ShopId, cur.Mode, cur.ConfirmedCount.Value);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Trace.WriteLine("[XoaSpTheoYeuCauHub] Tìm yêu cầu xoá lỗi: " + ex.Message);
            return null;
        }
    }

    public async Task<IReadOnlyList<long>?> LayDanhSachXoaAsync(YeuCauXoaSp yeuCau, CancellationToken ct)
    {
        try
        {
            var client = _layClient();
            if (client is null) { return null; }
            var p = await client.GetSellerShopDeletePendingAsync(yeuCau.SellerShopId, ct).ConfigureAwait(false);
            if (p is null || p.RequestId != yeuCau.RequestId || p.ShopId != yeuCau.SellerShopId || !string.Equals(p.Mode, yeuCau.Mode, StringComparison.Ordinal)) { return null; }
            return p.Items.Select(i => i.ItemId).ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Trace.WriteLine("[XoaSpTheoYeuCauHub] Lấy danh sách xoá lỗi: " + ex.Message);
            return null;
        }
    }

    public async Task<bool> GiuChoAsync(YeuCauXoaSp yeuCau, CancellationToken ct)
    {
        try
        {
            var client = _layClient();
            if (client is null) { return false; }
            return await client.ClaimSellerShopDeleteAsync(yeuCau.SellerShopId, yeuCau.RequestId, Executor, PhutGiuCho, ct).ConfigureAwait(false) is not null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Trace.WriteLine("[XoaSpTheoYeuCauHub] Giữ chỗ yêu cầu xoá lỗi: " + ex.Message);
            return false;
        }
    }

    public async Task<bool> VanDuocXoaAsync(YeuCauXoaSp yeuCau, CancellationToken ct)
    {
        try
        {
            var client = _layClient();
            if (client is null) { return false; }
            var cur = await client.GetSellerShopDeleteCurrentAsync(yeuCau.SellerShopId, ct).ConfigureAwait(false);
            return cur is not null
                && cur.RequestId == yeuCau.RequestId
                && cur.Status == SellerShopDeleteStatuses.Pending
                && string.Equals(cur.Mode, yeuCau.Mode, StringComparison.Ordinal)
                && !SellerShopDeleteConfirm.BiBenKhacGiu(cur.ClaimedBy, cur.ClaimUntil, Executor, _now());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Trace.WriteLine("[XoaSpTheoYeuCauHub] Hỏi trạng thái yêu cầu xoá lỗi: " + ex.Message);
            return false;
        }
    }

    public async Task<bool> BaoKetQuaAsync(YeuCauXoaSp yeuCau, KetQuaBaoXoaSp ketQua, CancellationToken ct)
    {
        try
        {
            var client = _layClient();
            if (client is null) { return false; }
            var body = new SellerShopDeleteResultRequest(
                ketQua.DaXacNhan ? ketQua.DaXoa.ToList() : [],
                ketQua.DaXacNhan ? ketQua.ChuaXoa.ToList() : [],
                ketQua.DungGiuaChung, ketQua.ThongDiep, ketQua.DaGui.ToList(), ketQua.DaXacNhan, Executor);
            return await client.PostSellerShopDeleteResultAsync(yeuCau.SellerShopId, yeuCau.RequestId, body, ct).ConfigureAwait(false) is not null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Trace.WriteLine("[XoaSpTheoYeuCauHub] Báo kết quả xoá lỗi: " + ex.Message);
            return false;
        }
    }

    public async Task<bool> NhaChoAsync(YeuCauXoaSp yeuCau, CancellationToken ct)
    {
        try
        {
            var client = _layClient();
            if (client is null) { return false; }
            return await client.ReleaseSellerShopDeleteClaimAsync(yeuCau.SellerShopId, yeuCau.RequestId, Executor, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Trace.WriteLine("[XoaSpTheoYeuCauHub] Nhả giữ chỗ yêu cầu xoá lỗi: " + ex.Message);
            return false;
        }
    }
}
