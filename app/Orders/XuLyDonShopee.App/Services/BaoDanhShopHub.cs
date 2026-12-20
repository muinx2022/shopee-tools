using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.Services;

/// <summary>Kết quả MỘT lần báo danh shop lên Hub (do hook <see cref="AppServices.BaoDanhShopLenHub"/> trả).</summary>
public enum KetQuaBaoDanhShop
{
    /// <summary>Máy chưa nối / chưa cấu hình Hub — KHÔNG phải lỗi: im lặng, không đánh dấu, không log (cấu hình xong thì vòng sau báo).</summary>
    ChuaCauHinh,

    /// <summary>Hub nhận OK.</summary>
    Ok,

    /// <summary>Hub từ chối RIÊNG nhãn shop này (vd HTTP 400/409 cho nhãn đó) — đường truyền vẫn sống: không đánh dấu, <b>đi tiếp shop sau</b>.</summary>
    LoiShop,

    /// <summary>Đường truyền / xác thực / Hub sập (mất mạng, hết giờ, 401/403/404, 408/429, 5xx) — mọi shop sau cũng sẽ hỏng: <b>dừng cả danh sách</b>, vòng sau thử lại.</summary>
    LoiDuongTruyen,
}

/// <summary>
/// <b>Báo danh shop lên Hub</b> — để shop đọc được nhưng CHƯA có đơn nào (shop mới, shop subacc 0 đơn) cũng có dòng
/// trong bảng <c>shops</c> của Hub, và màn "Đồng bộ Shopee" của Product Man (danh sách "shop check đơn" lấy từ Hub)
/// ghép được. Hub chỉ tạo dòng shop khi client đẩy đơn (<c>POST orders/push</c>); app không có đơn thì không đẩy gì ⇒
/// Hub không biết shop. Báo danh = đẩy gói <c>OrdersPushRequest</c> với <c>Orders</c> RỖNG (Hub chỉ từ chối <c>null</c>).
/// <list type="bullet">
/// <item><b>Mỗi nhãn shop MỘT LẦN mỗi phiên app VÀ mỗi Hub</b> (nhớ trong bộ nhớ, khoá theo URL Hub đang dùng — đổi Hub thì báo lại cho Hub mới; nhãn so
/// KHÔNG phân biệt hoa/thường như Hub <c>COLLATE NOCASE</c> — đừng đẻ hai shop). Mỗi lần báo Hub ghi một dòng nhật ký nên báo lại mỗi vòng là spam.</item>
/// <item><b>Hub chưa cấu hình ⇒ im</b> (<see cref="KetQuaBaoDanhShop.ChuaCauHinh"/>): không gọi tiếp, không đánh dấu, không log. Lỗi thật ⇒ KHÔNG đánh dấu, vòng sau thử lại.</item>
/// <item><b>Lỗi riêng một shop</b> (<see cref="KetQuaBaoDanhShop.LoiShop"/>) ⇒ ghi log rồi đi tiếp; chỉ <b>lỗi đường truyền</b> mới dừng cả danh sách
/// (Hub offline thì N lần chờ hết giờ là phí).</item>
/// <item><b>Best-effort, chạy nền</b> (<see cref="BaoNen"/>): không chặn vòng check đơn, nuốt mọi lỗi nhưng có nhật ký.</item>
/// </list>
/// <para><b>Nhãn</b> = <see cref="OrdersBridgeSession.KhoaShop"/> (LoginName, rỗng thì ShopName) — đúng nhãn mà đường đẩy
/// đơn dùng (<c>shop_login</c> của đơn), nên báo danh và đẩy đơn rơi vào CÙNG một dòng shop trên Hub.</para>
/// <para>Không gọi cho shop bị chặn vì khác shop đã lưu: <c>DocDanhSachShopAsync</c> ném <b>trước</b> <c>onShopListRead</c>
/// nên callback (nơi gọi hàm này) không bao giờ chạy cho shop đó.</para>
/// </summary>
public sealed class BaoDanhShopHub
{
    /// <summary>Trần chờ cho MỘT lần báo (HubClient đẩy đơn có hạn 5 phút — quá dài cho một gói rỗng chạy nền).</summary>
    internal static readonly TimeSpan TranChoMotLanBao = TimeSpan.FromSeconds(30);

    private readonly Func<Func<long, string, CancellationToken, Task<KetQuaBaoDanhShop>>?> _layHook;
    private readonly Func<string?> _layKhoaHub;
    // Tập "đã báo" theo KHOÁ HUB (URL đang dùng): đổi Hub (Reconnect sang URL khác) thì Hub mới chưa biết shop nào ⇒ báo lại từ đầu.
    private readonly Dictionary<string, HashSet<string>> _daBao = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dangBao = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _theHeQuen = new(StringComparer.OrdinalIgnoreCase);
    private long _theHe;
    private readonly object _khoa = new();

    /// <param name="layHook">Đọc TƯƠI hook <see cref="AppServices.BaoDanhShopLenHub"/> mỗi lần (shell rót sau khi dựng).</param>
    /// <param name="layKhoaHub">Đọc TƯƠI định danh Hub đang dùng (URL gốc) — null/rỗng = không xác định (coi như một Hub chung).</param>
    public BaoDanhShopHub(Func<Func<long, string, CancellationToken, Task<KetQuaBaoDanhShop>>?> layHook, Func<string?>? layKhoaHub = null)
    {
        _layHook = layHook;
        _layKhoaHub = layKhoaHub ?? (() => null);
    }

    private static string Chuan(string? khoaHub) => (khoaHub ?? string.Empty).Trim().TrimEnd('/');

    /// <summary>Số nhãn đã báo thành công cho Hub HIỆN TẠI (chỉ để test).</summary>
    internal int SoDaBao
    {
        get { lock (_khoa) { return _daBao.TryGetValue(Chuan(_layKhoaHub()), out var t) ? t.Count : 0; } }
    }

    /// <summary>Quên dấu "đã báo" của các shop vừa bị gỡ khỏi tài khoản (trên mọi Hub) và tăng thế hệ <c>_theHe</c>
    /// để lượt báo đang bay trước đó không đánh dấu lại shop vừa xoá — lần sau shop quay lại sẽ báo danh lại lên Hub.</summary>
    public void QuenDaBao(IEnumerable<string> shopLogins)
    {
        if (shopLogins is null)
        {
            return;
        }

        lock (_khoa)
        {
            foreach (var raw in shopLogins)
            {
                var nhan = (raw ?? string.Empty).Trim();
                if (nhan.Length == 0)
                {
                    continue;
                }

                _theHe++;
                _theHeQuen[nhan] = _theHe;
                foreach (var set in _daBao.Values)
                {
                    set.Remove(nhan);
                }
            }
        }
    }

    /// <summary>
    /// PURE — phân loại lỗi HTTP của lần báo: 401/403 (token), 404 (Hub cũ chưa có route), 408/429, 5xx ⇒ <see cref="KetQuaBaoDanhShop.LoiDuongTruyen"/>
    /// (mọi shop sau cũng hỏng); 4xx còn lại (400/409/422…) ⇒ <see cref="KetQuaBaoDanhShop.LoiShop"/> (Hub từ chối riêng nhãn này). <c>null</c> (không có mã
    /// HTTP: mất mạng, hết giờ, DNS…) ⇒ đường truyền.
    /// </summary>
    public static KetQuaBaoDanhShop PhanLoaiLoiHttp(HttpStatusCode? ma)
    {
        if (ma is null) { return KetQuaBaoDanhShop.LoiDuongTruyen; }
        var n = (int)ma.Value;
        if (n is 401 or 403 or 404 or 408 or 429 || n >= 500) { return KetQuaBaoDanhShop.LoiDuongTruyen; }
        return n >= 400 ? KetQuaBaoDanhShop.LoiShop : KetQuaBaoDanhShop.LoiDuongTruyen;
    }

    /// <summary>Báo danh CHẠY NỀN — trả ngay, không chặn luồng gọi (vòng check đơn / UI).</summary>
    public void BaoNen(long accountId, IEnumerable<ShopListItem> shops, Action<string>? log)
    {
        // Chụp danh sách NGAY (callback có thể tái dùng collection) rồi mới đẩy sang luồng nền.
        var dsach = shops.ToList();
        _ = Task.Run(async () =>
        {
            try { await BaoAsync(accountId, dsach, log).ConfigureAwait(false); }
            catch (Exception ex) { log?.Invoke("Báo danh shop lên Hub lỗi (bỏ qua, vòng sau thử lại): " + ex); }
        });
    }

    /// <summary>Thân của <see cref="BaoNen"/> — tách ra để test chờ được. Không ném (trừ hủy chủ động qua
    /// <paramref name="ct"/>); trả khi đã xử xong danh sách hoặc gặp lỗi đường truyền / Hub chưa cấu hình.</summary>
    internal async Task BaoAsync(long accountId, IReadOnlyList<ShopListItem> shops, Action<string>? log,
        CancellationToken ct = default)
    {
        var hook = _layHook();
        if (hook is null)
        {
            return; // Hub chưa nối — không báo, không đánh dấu
        }

        // Chụp khoá Hub MỘT lần cho cả lượt: đánh dấu phải rơi đúng Hub vừa báo dù giữa chừng người dùng Reconnect sang Hub khác.
        var khoaHub = Chuan(_layKhoaHub());

        foreach (var shop in shops)
        {
            var nhan = (OrdersBridgeSession.KhoaShop(shop) ?? string.Empty).Trim();
            if (nhan.Length == 0)
            {
                continue;
            }

            long theHeBatDau;
            lock (_khoa)
            {
                if (!_daBao.TryGetValue(khoaHub, out var daBaoHubNay))
                {
                    _daBao[khoaHub] = daBaoHubNay = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                // Đã báo cho Hub này, hoặc luồng khác đang báo đúng nhãn này (hai tài khoản cùng thấy một shop) ⇒ bỏ qua.
                if (daBaoHubNay.Contains(nhan) || !_dangBao.Add(khoaHub + "|" + nhan))
                {
                    continue;
                }

                theHeBatDau = _theHe;
            }

            var kq = KetQuaBaoDanhShop.LoiDuongTruyen;
            var doiHubGiuaChung = false;
            try
            {
                using var het = CancellationTokenSource.CreateLinkedTokenSource(ct);
                het.CancelAfter(TranChoMotLanBao);
                kq = await hook(accountId, nhan, het.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // hủy CHỦ ĐỘNG — cho xuyên
            }
            catch (Exception ex)
            {
                log?.Invoke($"Báo danh shop \"{nhan}\" lên Hub lỗi: {ex.Message}");
            }
            finally
            {
                // Hook gửi bằng Client HIỆN TẠI của lúc nó chạy (không phải Hub đã chụp ở đầu lượt): người dùng Reconnect sang Hub khác giữa lượt thì lần Ok này có thể
                // đã rơi vào Hub MỚI. Đọc lại khoá sau khi hook trả — khác khoá đã chụp thì KHÔNG đánh dấu vào Hub cũ (lần sau báo lại; báo thừa còn hơn báo thiếu).
                if (kq == KetQuaBaoDanhShop.Ok)
                {
                    doiHubGiuaChung = Chuan(_layKhoaHub()) != khoaHub;
                }

                lock (_khoa)
                {
                    _dangBao.Remove(khoaHub + "|" + nhan);
                    var biQuen = _theHeQuen.TryGetValue(nhan, out var theHeQuen) && theHeQuen > theHeBatDau;
                    if (kq == KetQuaBaoDanhShop.Ok && !doiHubGiuaChung && !biQuen)
                    {
                        _daBao[khoaHub].Add(nhan);
                    }
                }
            }

            if (doiHubGiuaChung)
            {
                log?.Invoke($"Báo danh shop \"{nhan}\": Hub đổi giữa lúc báo — chưa đánh dấu, lần sau báo lại cho đúng Hub.");
                return; // phần còn lại của lượt thuộc về Hub cũ mà hook đã chuyển sang Hub mới — để lượt sau chụp khoá mới
            }

            switch (kq)
            {
                case KetQuaBaoDanhShop.Ok:
                    log?.Invoke($"Đã báo danh shop \"{nhan}\" lên Hub (Product Man ghép được shop này dù chưa có đơn).");
                    continue;

                case KetQuaBaoDanhShop.ChuaCauHinh:
                    return; // máy chưa nối Hub: im lặng hoàn toàn — không log "Hub offline?", không đánh dấu

                case KetQuaBaoDanhShop.LoiShop:
                    log?.Invoke($"Hub từ chối báo danh shop \"{nhan}\" — bỏ qua shop này, vòng sau thử lại; đi tiếp shop kế.");
                    continue;

                default: // LoiDuongTruyen (cả khi hook ném)
                    log?.Invoke($"Chưa báo danh được shop \"{nhan}\" lên Hub (Hub offline / lỗi đường truyền?) — vòng sau thử lại.");
                    return; // Hub đang lỗi: đừng gọi tiếp N lần cho tới hết giờ — để vòng sau
            }
        }
    }
}
