using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Shopee.Core.Coordination;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Infrastructure;

// Partial của OrdersModuleHost: các hook ĐẨY dữ liệu lên hub (đơn, +1 "Đã bán" theo SKU, file phiếu) + map
// DTO client → hub. Pure move từ OrdersModuleHost.cs, KHÔNG đổi thứ tự/hành vi.
public static partial class OrdersModuleHost
{
    /// <summary>
    /// RÓT hook đẩy đơn lên hub vào bộ dịch vụ module Đơn hàng (module không tham chiếu <c>Shopee.Core</c> nên
    /// KHÔNG tự biết hub — shell suite thấy cả hai làm cầu nối). Hook được phiên gọi CHẠY NỀN sau mỗi Sync:
    /// hub chưa kết nối → trả false (đơn giữ CHƯA đánh dấu, thử lại lượt sau); ngược lại NHÓM lô đơn theo SHOP
    /// (mỗi shop 1 request) rồi POST, trả true CHỈ khi MỌI nhóm OK (nhóm nào null → false, cả lô đẩy lại lượt sau).
    /// Nuốt mọi lỗi (log <c>Trace</c>) trả false — trừ hủy CHỦ ĐỘNG (ct) cho xuyên để phiên xử như dừng. Shop trên
    /// hub khóa theo <see cref="OrdersPushRequest.ShopUsername"/> = <c>shop_login</c> của đơn (đơn cũ thiếu shop_login
    /// → fallback tên đăng nhập subaccount qua <see cref="ResolveShopUsername"/>).
    /// </summary>
    private static void WireHubPush(AppServices services)
    {
        services.PushOrdersToHub = async (accountId, orders, ct) =>
        {
            try
            {
                // Hub chưa kết nối (chưa cấu hình / offline) → KHÔNG đánh dấu đơn, để lượt sync sau đẩy lại.
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null)
                {
                    return false;
                }

                var acc = services.Accounts.GetById(accountId);

                // NHÓM theo shop (mô hình subaccount → nhiều shop): mỗi shop 1 request để hub keyed đúng shop_id,
                // KHÔNG dồn mọi shop vào 1 "shop" subaccount. Đơn thiếu shop_login (đơn cũ) → fallback username subaccount.
                var allOk = true;
                foreach (var group in orders.GroupBy(o =>
                    string.IsNullOrWhiteSpace(o.ShopLogin) ? ResolveShopUsername(acc, accountId) : o.ShopLogin.Trim()))
                {
                    var shopUsername = group.Key;
                    var req = new OrdersPushRequest
                    {
                        ShopUsername = shopUsername,
                        ShopName = shopUsername,
                        Orders = group.Select(ToPushItem).ToList(),
                    };

                    var res = await CoordinationRuntime.Client.PushOrdersAsync(req, ct).ConfigureAwait(false);
                    if (res is null)
                    {
                        allOk = false; // nhóm này hub KHÔNG nhận → cả lô CHƯA đánh dấu, lượt sau đẩy lại
                    }
                }
                return allOk;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // hủy CHỦ ĐỘNG → cho xuyên để AccountSession xử như hủy
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Đẩy đơn lên hub lỗi: " + ex.Message);
                return false;
            }
        };

        // BÁO DANH shop lên Hub: đẩy gói đơn RỖNG để Hub tạo dòng `shops` cho shop CHƯA có đơn (Hub chỉ biết shop qua
        // orders/push) — Product Man lấy danh sách "shop check đơn" từ đó để ghép. Nhãn do module truyền (cùng nhãn đường
        // đẩy đơn dùng). Trả 3 trạng thái: Hub chưa kết nối → ChuaCauHinh (module IM LẶNG, không đánh dấu); HTTP lỗi → phân loại bằng
        // BaoDanhShopHub.PhanLoaiLoiHttp (lỗi riêng nhãn → LoiShop đi tiếp; 401/5xx/mất mạng → LoiDuongTruyen dừng cả danh sách). Nuốt lỗi trừ hủy chủ động.
        services.BaoDanhShopLenHub = async (accountId, shopLogin, ct) =>
        {
            try
            {
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null)
                {
                    return KetQuaBaoDanhShop.ChuaCauHinh;
                }

                var res = await CoordinationRuntime.Client.PushOrdersAsync(
                    new OrdersPushRequest { ShopUsername = shopLogin, ShopName = shopLogin, Orders = [] }, ct).ConfigureAwait(false);
                return res is not null ? KetQuaBaoDanhShop.Ok : KetQuaBaoDanhShop.LoiShop;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Báo danh shop lên hub lỗi HTTP: " + ex.Message);
                return BaoDanhShopHub.PhanLoaiLoiHttp(ex.StatusCode);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Báo danh shop lên hub lỗi: " + ex.Message);
                return KetQuaBaoDanhShop.LoiDuongTruyen;
            }
        };

        // ĐẨY SỐ SP đang đăng / hạn mức của shop (bước cuối flow shop đọc từ Shopee) lên Hub: Product Man (có thể ở máy khác) hiện "Đang hoạt động: x/y".
        // Hub chưa kết nối → ChuaCauHinh (im). Mọi lỗi (mạng, 404 Hub cũ, 5xx) → Loi (module ghi một dòng log); chỉ huỷ chủ động mới xuyên ra. Chạy NỀN do DaySoSpShopHub lo.
        services.DaySoSpLenHub = async (shopLogin, tongSp, gioiHanSp, docLuc, ct) =>
        {
            try
            {
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null)
                {
                    return KetQuaDaySoSp.ChuaCauHinh;
                }

                var res = await CoordinationRuntime.Client.PushShopProductCountAsync(
                    new OrdersShopProductCountRequest
                    {
                        ShopUsername = shopLogin, ShopName = shopLogin, ProductCount = tongSp, ProductLimit = gioiHanSp, ReadAt = docLuc,
                    }, ct).ConfigureAwait(false);
                return res is not null ? KetQuaDaySoSp.Ok : KetQuaDaySoSp.Loi;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Đẩy số SP shop lên hub lỗi: " + ex.Message);
                return KetQuaDaySoSp.Loi;
            }
        };

        // "ĐỒNG BỘ SP" sau check đơn: năm hook ở WireDongBoSp (tách riêng để test dựng được trên một HubClient trỏ vào Hub giả loopback).
        WireDongBoSp(services, () => CoordinationRuntime.Client);
        // Check đơn TỰ XOÁ SP đang bán theo yêu cầu đã gõ xác nhận ở Product Man + báo "đã ghé shop" cho Hub (cờ trong vòng check đơn).
        services.XoaSpTheoYeuCau = new XoaSpTheoYeuCauHub(() => CoordinationRuntime.Client);

        // Định danh Hub đang dùng (URL gốc của client đang hoạt động): module nhớ "đã báo" THEO Hub — Reconnect sang Hub khác thì báo lại.
        services.UrlHubHienTai = () => CoordinationRuntime.Client?.BaseUrl;

        // CẤU HÌNH HUB cấp cho extension Product Man nạp trong Brave của cầu nối (khỏi nhập URL + token). Đọc TƯƠI mỗi
        // lần phóng Brave. Luật chọn cặp (URL, token) ở HubExtensionConfig.ChonTuCauHinhDangDung — URL lấy từ client
        // đang hoạt động, token đi đúng cặp với nó; không khớp thì null (không cấp).
        services.LayCauHinhHubChoExtension = () =>
        {
            var client = CoordinationRuntime.Client;
            if (client is null)
            {
                return null;
            }

            var srv = HubServerConfigStore.Shared.Current;
            var saved = HubClientConfigStore.Shared.Current;
            return HubExtensionConfig.ChonTuCauHinhDangDung(
                client.BaseUrl, srv.Enabled, srv.Port, srv.ApiToken, saved.BaseUrl, saved.ApiToken);
        };

        // Báo lỗi app lên Hub — Hub quyết định gửi webhook (không để client tự Slack khi đã nối Hub).
        services.ReportAppAlertToHub = async (kind, account, shop, detail, machine, ct) =>
        {
            try
            {
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null)
                {
                    return false;
                }
                await CoordinationRuntime.Client.ReportOrdersAppAlertAsync(
                    new OrdersAppAlertRequest
                    {
                        Kind = kind,
                        AccountLabel = account,
                        ShopName = shop,
                        Detail = detail,
                        MachineName = machine,
                    }, ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Báo lỗi app lên hub lỗi: " + ex.Message);
                return false;
            }
        };

        // Trả rev Hub vừa cấp; null = CHƯA đẩy được → client giữ cờ cho_day và thử lại ở lượt sync sau.
        services.UpsertPickupAlertToHub = async (accountLogin, shopLogin, province, ct) =>
        {
            try
            {
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null) return null;
                return await CoordinationRuntime.Client.UpsertPickupAlertAsync(
                    new OrdersPickupAlertRequest
                    {
                        AccountLogin = accountLogin,
                        ShopLogin = shopLogin,
                        Province = province,
                    }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Upsert pickup-alert hub lỗi: " + ex.Message);
                return null;
            }
        };

        services.DismissPickupAlertToHub = async (accountLogin, shopLogin, ct) =>
        {
            try
            {
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null) return null;
                return await CoordinationRuntime.Client.DismissPickupAlertAsync(
                    new OrdersPickupAlertRequest
                    {
                        AccountLogin = accountLogin,
                        ShopLogin = shopLogin,
                    }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Dismiss pickup-alert hub lỗi: " + ex.Message);
                return null;
            }
        };

        services.FetchPickupAlertsFromHub = async (accountLogin, ct) =>
        {
            try
            {
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null) return null;
                var list = await CoordinationRuntime.Client.GetPickupAlertsAsync(accountLogin, ct).ConfigureAwait(false);
                if (list is null) return null;
                return list
                    .Where(x => !string.IsNullOrWhiteSpace(x.ShopLogin))
                    .Select(x => new PickupAlertHubDong(
                        x.ShopLogin.Trim(),
                        x.Province ?? "",
                        x.Dismissed,
                        x.Rev))
                    .ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Fetch pickup-alerts hub lỗi: " + ex.Message);
                return null;
            }
        };
    }

    /// <summary>
    /// "ĐỒNG BỘ SP" sau check đơn (plans/2026-11-30-dong-bo-sp-sau-check-don.md + 2026-12-01-doc-dan-sp-theo-luot-check-don.md): sáu hook dịch record riêng của module Đơn hàng sang DTO + <see cref="HubClient"/>.
    /// <paramref name="layClient"/> trả client ĐANG HOẠT ĐỘNG (null = Hub chưa nối) — production là <c>() =&gt; CoordinationRuntime.Client</c>, test rót một client trỏ vào Hub giả.
    /// Quy ước chung: Hub chưa kết nối ⇒ KHÔNG gọi gì (kết quả "không"); lỗi HTTP/mạng ⇒ nuốt (log Trace) trả "không" — module quyết định thử lại sau; CHỈ huỷ chủ động
    /// (ct của người dùng) mới được ném. TOKEN Hub không bao giờ rời process này (extension chỉ đọc Shopee, C# mới nói chuyện với Hub).
    /// </summary>
    internal static void WireDongBoSp(AppServices services, Func<HubClient?> layClient)
    {
        services.DaySanPhamLenHub = async (shopId, phan, ct) =>
        {
            try
            {
                var client = layClient();
                if (client is null)
                {
                    return new KetQuaDayPhanSp(false, false, "máy chưa nối Hub", LoiDuongTruyen: true);
                }

                var req = new SellerShopSyncRequest(
                    phan.SyncId, phan.Part, phan.Final, phan.ShopName, phan.ShopUserId,
                    phan.CompleteStatuses?.ToList(),
                    phan.Items.Select(i => (SellerShopProductItem?)ToSellerShopItem(i)).ToList(),
                    phan.TuoiQuanSatMs);   // TUỔI (ms) của lúc đọc — Hub tự tính mốc bằng đồng hồ của Hub (C2); null ⇒ không ghi khoá
                var res = await client.SyncSellerShopAsync(shopId, req, ct).ConfigureAwait(false);
                return new KetQuaDayPhanSp(true, res.Finalized, null, DaBoQua: res.Skipped);   // Skipped null ⇒ Hub cũ không có luật chống sống lại (C7)
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                // Phân loại như báo danh shop: 401/403/404/408/429/5xx / không có mã (mất mạng) = ĐƯỜNG TRUYỀN (mọi shop sau cũng hỏng); 4xx khác = Hub từ chối RIÊNG dữ liệu shop này.
                Trace.WriteLine("[OrdersModuleHost] Đẩy SP lên hub lỗi HTTP: " + ex.Message);
                var duongTruyen = BaoDanhShopHub.PhanLoaiLoiHttp(ex.StatusCode) == KetQuaBaoDanhShop.LoiDuongTruyen;
                return new KetQuaDayPhanSp(false, false, $"Hub từ chối/lỗi HTTP {(ex.StatusCode is { } c ? (int)c : 0)}: {ex.Message}", duongTruyen);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
            {
                // Vòng sửa 2, T1: lỗi DỮ LIỆU (serialize / dựng yêu cầu) của riêng shop này — KHÔNG phải đường truyền: không tắt cả vòng, các shop sau vẫn được đồng bộ.
                Trace.WriteLine("[OrdersModuleHost] Đẩy SP lên hub: dữ liệu shop không đẩy được: " + ex.Message);
                return new KetQuaDayPhanSp(false, false, "dữ liệu SP của shop không đẩy được: " + ex.Message);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Đẩy SP lên hub lỗi: " + ex.Message);
                return new KetQuaDayPhanSp(false, false, "lỗi đường truyền tới Hub: " + ex.Message, LoiDuongTruyen: true);
            }
        };

        // Chốt đọc dần: lệnh riêng của Hub (không dùng `final` của sync). HubChuaHoTro / HubMoiHon / ShopChuaCo là kết cục BÌNH THƯỜNG (không phải lỗi); 400 = Hub từ chối RIÊNG dữ liệu shop;
        // mạng / 5xx / 401 / 403 / 408 / 429 / 404 lạ = đường truyền (cùng cách phân loại với hook đẩy phần).
        services.ChotDocDanLenHub = async (shopId, yc, ct) =>
        {
            try
            {
                var client = layClient();
                if (client is null)
                {
                    return new KetQuaChotDocDan(KetCucChotTrenHub.LoiDuongTruyen, Loi: "máy chưa nối Hub");
                }

                var req = new SellerShopDocDanChotRequest(yc.SyncId, yc.TuoiBatDauMs, yc.IdMat.ToList(), yc.TrangThaiDaQuet.ToList());
                var kq = await client.ChotDocDanSellerShopAsync(shopId, req, ct).ConfigureAwait(false);
                return kq.KetCuc switch
                {
                    SellerShopDocDanChotKetCuc.ThanhCong => kq.PhanHoi is { Finalized: true } ph
                        ? new KetQuaChotDocDan(KetCucChotTrenHub.ThanhCong, ph.Gone)
                        : new KetQuaChotDocDan(KetCucChotTrenHub.LoiRieng, Loi: "Hub trả lời lệnh chốt nhưng KHÔNG báo finalized"),
                    SellerShopDocDanChotKetCuc.HubMoiHon => new KetQuaChotDocDan(KetCucChotTrenHub.HubMoiHon, MocHubUtc: kq.MocHub?.UtcDateTime),
                    SellerShopDocDanChotKetCuc.ShopChuaCo => new KetQuaChotDocDan(KetCucChotTrenHub.ShopChuaCo),
                    _ => new KetQuaChotDocDan(KetCucChotTrenHub.HubChuaHoTro),
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Chốt đọc dần lên hub lỗi HTTP: " + ex.Message);
                var duongTruyen = BaoDanhShopHub.PhanLoaiLoiHttp(ex.StatusCode) == KetQuaBaoDanhShop.LoiDuongTruyen;
                return new KetQuaChotDocDan(duongTruyen ? KetCucChotTrenHub.LoiDuongTruyen : KetCucChotTrenHub.LoiRieng,
                    Loi: $"Hub từ chối/lỗi HTTP {(ex.StatusCode is { } c ? (int)c : 0)}: {ex.Message}");
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
            {
                Trace.WriteLine("[OrdersModuleHost] Chốt đọc dần: dữ liệu không gửi được: " + ex.Message);
                return new KetQuaChotDocDan(KetCucChotTrenHub.LoiRieng, Loi: "dữ liệu chốt không gửi được: " + ex.Message);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Chốt đọc dần lên hub lỗi: " + ex.Message);
                return new KetQuaChotDocDan(KetCucChotTrenHub.LoiDuongTruyen, Loi: "lỗi đường truyền tới Hub: " + ex.Message);
            }
        };

        services.LaySellerShopsTuHub = async ct =>
        {
            try
            {
                var client = layClient();
                if (client is null) { return null; }
                var ds = await client.GetSellerShopsAsync(ct).ConfigureAwait(false);
                return (IReadOnlyList<SellerShopTrenHub>)ds
                    .Select(s => new SellerShopTrenHub(
                        s.ShopId, s.Name, s.LastSyncAt, s.OrdersShopId, s.Counts?.Values.Sum() ?? 0,
                        s.Counts is null ? null : new Dictionary<string, long>(s.Counts)))
                    .ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Đọc seller-shops từ hub lỗi: " + ex.Message);
                return null;
            }
        };

        services.LaySanPhamShopTuHub = async (shopId, ct) =>
        {
            try
            {
                var client = layClient();
                if (client is null) { return null; }
                var ds = await client.GetSellerShopProductsAsync(shopId, includeGone: true, ct: ct).ConfigureAwait(false);
                return (IReadOnlyList<SanPhamTrenHub>)ds
                    .Select(p => new SanPhamTrenHub(
                        p.ItemId, p.Name, p.ParentSku, p.Status, p.PriceMin, p.PriceMax, p.Stock, p.CoverImage,
                        p.Variations is { ValueKind: JsonValueKind.Array } v ? v.GetRawText() : null,
                        p.SyncedAt, p.GoneAt, p.CreatedAt, p.ModifiedAt, p.FirstSeenAt))
                    .ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Đọc SP của shop từ hub lỗi: " + ex.Message);
                return null;
            }
        };

        services.LayShopCheckDonTuHub = async ct =>
        {
            try
            {
                var client = layClient();
                if (client is null) { return null; }
                var ds = await client.GetSellerShopOrdersShopsAsync(ct).ConfigureAwait(false);
                return (IReadOnlyList<ShopCheckDonTrenHub>)ds.Select(s => new ShopCheckDonTrenHub(s.Id, s.Name, s.Username)).ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Đọc shop check đơn (orders-shops) từ hub lỗi: " + ex.Message);
                return null;
            }
        };

        services.TuGhepShopCheckDon = async (sellerShopId, ordersShopId, ct) =>
        {
            try
            {
                var client = layClient();
                if (client is null) { return false; }
                var res = await client.SetSellerShopOrdersShopAsync(sellerShopId, ordersShopId, ct).ConfigureAwait(false);
                return res.OrdersShopId == ordersShopId;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Trace.WriteLine("[OrdersModuleHost] Tự ghép shop trên hub lỗi: " + ex.Message);
                return false;
            }
        };
    }

    /// <summary>
    /// RÓT hook +1 "Đã bán" theo SKU vào bộ dịch vụ module Đơn hàng (mẫu <see cref="WireHubPush"/>). Hook được phiên
    /// gọi CHẠY NỀN sau mỗi Sync với danh sách SKU các đơn VỪA chuyển sang đã-giao: hub chưa kết nối → trả false
    /// (đơn giữ CHƯA đánh cờ, thử lại lượt sau); ngược lại gọi <c>MarkProductsSoldBySkuAsync</c> (+1 mọi dòng khớp
    /// SKU tuyệt đối, mọi shop), 2xx = true. Nuốt mọi lỗi (log <c>Trace</c>) trả false — trừ hủy CHỦ ĐỘNG (ct) cho
    /// xuyên để phiên xử như dừng.
    /// </summary>
    private static void WireIncrementSoldBySku(AppServices services)
    {
        services.IncrementSoldBySku = async (skus, ct) =>
        {
            try
            {
                // Hub chưa kết nối (chưa cấu hình / offline) → KHÔNG đánh cờ đơn, để lượt sync sau +1 lại.
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null)
                {
                    return false;
                }
                return await CoordinationRuntime.Client.MarkProductsSoldBySkuAsync(skus, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // hủy CHỦ ĐỘNG (dừng phiên) → cho xuyên để AccountSession xử như hủy
            }
            catch (Exception ex)
            {
                // Gồm cả timeout tunnel (TaskCanceledException khi ct CHƯA hủy) → coi như hub lỗi, thử lại lượt sau.
                Trace.WriteLine("[OrdersModuleHost] +1 Đã bán theo SKU lên hub lỗi: " + ex.Message);
                return false;
            }
        };
    }

    /// <summary>
    /// RÓT hook đẩy FILE PHIẾU lên hub vào bộ dịch vụ module Đơn hàng (mẫu <see cref="WireHubPush"/>). Hook được
    /// phiên gọi CHẠY NỀN sau <c>StartHubPushInBackground</c>: hub chưa kết nối → trả null (không mark, thử lại lượt
    /// sau); ngược lại NHÓM lô <c>(OrderSn, FileBase64)</c> theo SHOP (tra <c>shop_login</c> từng đơn, mỗi shop 1
    /// request) rồi POST. TRẢ VỀ danh sách <c>order_sn</c> hub ĐÃ LƯU = HỢP các nhóm (mỗi nhóm: lô gửi − <c>missing</c>
    /// − <c>errors</c>); nhóm nào null (hub lỗi nhóm đó) → đơn nhóm ấy KHÔNG mark, lượt sau đẩy lại. Toàn bộ lỗi/hub
    /// chưa kết nối → null (hub cũ 404 / offline / timeout) → phiên KHÔNG mark. Nuốt mọi lỗi (log <c>Trace</c>) trả
    /// null — trừ hủy CHỦ ĐỘNG (ct) cho xuyên để phiên xử như dừng.
    /// </summary>
    private static void WireHubSlipPush(AppServices services)
    {
        services.PushOrderSlipsToHub = async (accountId, slips, ct) =>
        {
            try
            {
                // Hub chưa kết nối (chưa cấu hình / offline) → KHÔNG mark, để lượt sync sau đẩy lại.
                if (!CoordinationRuntime.Active || CoordinationRuntime.Client is null)
                {
                    return null;
                }

                var acc = services.Accounts.GetById(accountId);

                // Phiếu chỉ mang OrderSn → tra shop_login từng đơn để NHÓM theo SHOP (mỗi shop 1 request), khớp shop
                // trên hub như /orders/push. Đơn thiếu shop_login (đơn cũ) → fallback username subaccount.
                var map = services.Orders.GetShopLoginsByOrderSns(accountId, slips.Select(s => s.OrderSn));

                // ĐÃ LƯU = HỢP các nhóm (mỗi nhóm: lô gửi − missing − errors). Nhóm trả null (hub lỗi nhóm đó) → không
                // mark nhóm đó, lượt sau đẩy lại. Đơn missing (chưa lên hub) / lỗi (base64/PDF) KHÔNG mark.
                var saved = new List<string>();
                var groups = slips.GroupBy(s =>
                {
                    var shopLogin = map.TryGetValue(s.OrderSn, out var sl) ? sl : null;
                    return string.IsNullOrWhiteSpace(shopLogin) ? ResolveShopUsername(acc, accountId) : shopLogin.Trim();
                });

                foreach (var group in groups)
                {
                    var shopUsername = group.Key;
                    var batch = group.ToList();
                    var req = new OrdersSlipPushRequest
                    {
                        ShopUsername = shopUsername,
                        ShopName = shopUsername,
                        Slips = batch.Select(s => new SlipPushItem { OrderSn = s.OrderSn, FileBase64 = s.FileBase64 }).ToList(),
                    };

                    var res = await CoordinationRuntime.Client.PushOrderSlipsAsync(req, ct).ConfigureAwait(false);
                    if (res is null)
                    {
                        continue; // hub lỗi NHÓM này → không mark, lượt sau thử lại
                    }

                    var notSaved = new HashSet<string>(StringComparer.Ordinal);
                    if (res.Missing is not null)
                    {
                        foreach (var m in res.Missing) notSaved.Add(m);
                    }
                    if (res.Errors is not null)
                    {
                        foreach (var e in res.Errors) notSaved.Add(e.OrderSn);
                    }
                    saved.AddRange(batch.Where(s => !notSaved.Contains(s.OrderSn)).Select(s => s.OrderSn));
                }
                return saved;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // hủy CHỦ ĐỘNG (dừng phiên) → cho xuyên để AccountSession xử như hủy
            }
            catch (Exception ex)
            {
                // Gồm cả hub cũ 404 (EnsureSuccessStatusCode ném) + timeout tunnel → coi như hub lỗi, thử lại lượt sau.
                Trace.WriteLine("[OrdersModuleHost] Đẩy phiếu lên hub lỗi: " + ex.Message);
                return null;
            }
        };
    }

    /// <summary>
    /// <see cref="OrdersPushRequest.ShopUsername"/> (KHÓA đăng ký shop trên hub) = <see cref="Account.Email"/>
    /// (tên đăng nhập người dùng nhập, đã trim); trống → <see cref="Account.Phone"/>; vẫn trống → <c>"account-{id}"</c>.
    /// </summary>
    private static string ResolveShopUsername(Account? acc, long accountId)
    {
        var email = acc?.Email?.Trim();
        if (!string.IsNullOrWhiteSpace(email))
        {
            return email;
        }
        var phone = acc?.Phone?.Trim();
        if (!string.IsNullOrWhiteSpace(phone))
        {
            return phone;
        }
        return $"account-{accountId}";
    }

    /// <summary>Map một SP của ảnh chụp (module Đơn hàng) sang <see cref="SellerShopProductItem"/> (DTO hub). <c>VariationsJson</c> hỏng ⇒ null (Hub chỉ lưu để xem).</summary>
    private static SellerShopProductItem ToSellerShopItem(SanPhamAnhChup s)
    {
        JsonElement? bienThe = null;
        if (!string.IsNullOrWhiteSpace(s.VariationsJson))
        {
            try { bienThe = JsonDocument.Parse(s.VariationsJson).RootElement.Clone(); }
            catch (JsonException) { bienThe = null; }
        }

        return new SellerShopProductItem(
            s.ItemId, s.Name, s.ParentSku, s.Status, s.PriceMin, s.PriceMax, s.Stock, s.CoverImage, bienThe, s.CreatedAt, s.ModifiedAt);
    }

    /// <summary>Map một <see cref="SyncedOrder"/> (module Đơn hàng) sang <see cref="OrderPushItem"/> (DTO hub) —
    /// mirror field-by-field để client đẩy 1-1, khỏi lệch field.
    /// <para><see cref="OrderPushItem.PreparedDay"/> tính TẠI ĐÂY (giờ ĐỊA PHƯƠNG của máy đã chuẩn bị đơn) chứ
    /// không để hub suy từ <see cref="OrderPushItem.PreparedAt"/> — hub không biết múi giờ của máy nào.
    /// <c>PreparedAt</c> NULL → cả hai NULL (đơn arrange trước bản này; hub giữ nguyên giá trị đang có).</para></summary>
    private static OrderPushItem ToPushItem(SyncedOrder o) => new()
    {
        OrderSn = o.OrderSn,
        ShopeeOrderId = o.ShopeeOrderId,
        BuyerUsername = o.BuyerUsername,
        ItemsJson = o.ItemsJson,
        ItemCount = o.ItemCount,
        ItemSummary = o.ItemSummary,
        Sku = o.Sku,
        TotalPrice = o.TotalPrice,
        TotalPriceText = o.TotalPriceText,
        FinalAmount = o.FinalAmount,
        FinalAmountText = o.FinalAmountText,
        PaymentMethod = o.PaymentMethod,
        Status = o.Status,
        StatusDescription = o.StatusDescription,
        CancelReason = o.CancelReason,
        Channel = o.Channel,
        Carrier = o.Carrier,
        TrackingNumber = o.TrackingNumber,
        ReturnRequestCode = o.ReturnRequestCode,
        PreparedAt = o.PreparedAt?.ToString("o", CultureInfo.InvariantCulture),
        PreparedDay = o.PreparedAt?.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        // Mốc đơn xuất hiện LẦN ĐẦU trên máy này → hub đặt first_seen_at theo mốc này thay vì giờ hub nhận gói.
        CreatedAt = o.CreatedAt?.ToString("o", CultureInfo.InvariantCulture),
    };
}
