using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>"Mở shop"</b> của host làn Xem — Product Man nhờ mở một shop Shopee cụ thể bằng cửa sổ Brave của HỒ SƠ XEM riêng của tài khoản check đơn
/// (plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md §3–§4; chạy trên hồ sơ xem từ 2026-12-09; chuyển sang Product Man 2026-12-10).
/// <para><c>query</c> (<see cref="HoiMoShop"/>): CHỈ ĐỌC — tìm tài khoản (S1) + xem ngăn xem có rảnh không + cờ <c>closesWindow</c>. <c>open</c> (<see cref="MoMoShopAsync"/>): đi
/// <see cref="MoTrenHoSoXemAsync"/> (tenViec "Mở shop"), KHÔNG đóng cửa sổ khi xong. Cờ: <c>stopsCheck</c> LUÔN false; <c>closesWindow</c> = đang có cửa sổ xem sẽ bị thay; chỉ mã <c>busy</c> còn từ chối.</para>
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>Tên việc của lát cắt "Mở shop" — hiện trong nhật ký và trong câu "đang giữ cầu nối" của lệnh khác.</summary>
    internal const string TenViecMoShop = "Mở shop";

    /// <summary>
    /// CHỖ NỐI TEST: thân việc "mở shop" trên phiên cầu nối. Mặc định = <see cref="OrdersBridgeSession.MoShopAsync"/> — đường THẬT, phóng Brave. Test PHẢI thay bằng bản giả:
    /// khung xem (<see cref="MoTrenHoSoXemAsync"/>) dựng phiên cầu nối nhưng chỉ <c>MoShopAsync</c> mới phóng trình duyệt, nên thay đúng chỗ này là test được toàn bộ phần còn lại
    /// (S1, bận, ngăn xem, kết cục) mà không mở Brave.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, long, string?, Action<string>?, CancellationToken, Task<KetQuaMoShop>> ThanMoShop { get; set; }
        = (phien, login, idShop, nhan, tienDo, ct) => phien.MoShopAsync(login, idShop, nhan, tienDo, ct);

    // ── IMoShopXuLy (giao thức "Mở shop"): marshal về UI thread rồi gọi HoiMoShop / MoMoShopAsync ──

    Task<MoShopTraLoi> IMoShopXuLy.HoiAsync(MoShopYeuCau yeuCau, CancellationToken ct)
        => TrenUiAsync(() => Task.FromResult(HoiMoShop(yeuCau)));

    Task<MoShopTraLoi> IMoShopXuLy.MoAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
        => TrenUiAsync(() => MoMoShopAsync(yeuCau, tienDo, ct));

    /// <summary>
    /// Chạy <paramref name="viec"/> trên UI thread (ngay nếu đã ở đó). Mọi ngoại lệ thành code <c>error</c> — hàm này KHÔNG ném (server pipe không được chết vì lỗi
    /// của VM). <paramref name="viec"/> trả khi nào thì TRẢ KHI ĐÓ: với <c>open</c> nó trả sau khi lượt đã xong (kết quả chờ ở callback kết cục).
    /// </summary>
    private Task<MoShopTraLoi> TrenUiAsync(Func<Task<MoShopTraLoi>> viec)
    {
        var tcs = new TaskCompletionSource<MoShopTraLoi>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Chay()
        {
            try
            {
                viec().ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully) { tcs.TrySetResult(t.Result); }
                    else { tcs.TrySetResult(LoiNoiBo(t.Exception?.GetBaseException())); }
                }, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(LoiNoiBo(ex));
            }
        }

        if (XemLaneUi.CoQuyen()) { Chay(); }
        else { XemLaneUi.XepHang(Chay); }
        return tcs.Task;
    }

    // ══════════ Product Man: mở một TRANG (link SP) trong cửa sổ Xem đang mở (GĐ3 gộp Product Man vào Suite) ══════════

    /// <summary>CHỖ NỐI TEST: phóng <c>brave.exe --user-data-dir=&lt;hồ sơ xem&gt; &lt;url&gt;</c>. Chromium thấy hồ sơ đang bị tiến trình khác giữ → chuyển URL cho tiến trình đó
    /// (mở thành TAB MỚI trong cửa sổ Xem) rồi tự thoát. Mặc định = phóng thật; trả true = đã phóng được.</summary>
    internal Func<IReadOnlyList<string>, string, bool> PhongLenhMoTrang { get; set; } = (args, exe) =>
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) { psi.ArgumentList.Add(a); }
        using var p = System.Diagnostics.Process.Start(psi);
        return p is not null;
    };

    /// <summary>PURE — chỉ nhận http/https tuyệt đối (link SP của Shopee); mọi thứ khác (file:, javascript:, chuỗi rỗng…) từ chối.</summary>
    internal static bool LaUrlMoDuoc(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    /// <summary>PURE — đối số phóng để chuyển <paramref name="url"/> cho Brave đang giữ hồ sơ <paramref name="userDataDir"/>.</summary>
    internal static IReadOnlyList<string> DoiSoMoTrang(string userDataDir, string url) => new[] { "--user-data-dir=" + userDataDir, url };

    /// <summary>
    /// Mở <paramref name="url"/> thành tab mới trong cửa sổ XEM đang mở (Product Man "mở link SP"). <c>true</c> = đã chuyển URL cho cửa sổ (và đưa nó lên trước);
    /// <c>false</c> = không có cửa sổ xem còn sống / URL không hợp lệ / không phóng được (người gọi dự phòng bằng trình duyệt mặc định). Không ném, KHÔNG mở cửa sổ mới
    /// (không tự khởi động hồ sơ xem — việc đó của "Mở shop" / "Mở list shop"). Marshal về UI thread.
    /// </summary>
    public Task<bool> MoTrangTrenCuaSoXemAsync(string url, long sellerShopId)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Chay()
        {
            try { tcs.TrySetResult(MoTrangTrenCuaSoXem(url, sellerShopId)); }
            catch { tcs.TrySetResult(false); }
        }

        if (XemLaneUi.CoQuyen()) { Chay(); }
        else { XemLaneUi.XepHang(Chay); }
        return tcs.Task;
    }

    /// <summary>PURE (đọc trạng thái) — vì sao KHÔNG được mở link SP của shop <paramref name="sellerShopId"/> lên cửa sổ xem; null = được. Cửa sổ xem phải còn sống,
    /// RẢNH (không có lượt Mở shop / Mở list shop đang chạy dở) và đang ở đúng shop đó (do "Mở shop" của chính shop đó mở).</summary>
    internal string? LyDoKhongMoTrang(string? url, long sellerShopId)
    {
        if (!LaUrlMoDuoc(url)) { return "link không hợp lệ"; }
        if (!CuaSoHoSoXemDangMo || _xemTaiKhoan is null) { return "cửa sổ Xem chưa mở"; }
        if (DangMoHoSoXem) { return "cửa sổ Xem đang bận (Mở shop / Mở list shop chưa xong)"; }
        if (sellerShopId <= 0 || _xemSellerShopId != sellerShopId) { return "cửa sổ Xem đang ở shop khác (hoặc không do Mở shop mở)"; }
        return null;
    }

    internal bool MoTrangTrenCuaSoXem(string url, long sellerShopId)
    {
        if (LyDoKhongMoTrang(url, sellerShopId) is not null || _xemTaiKhoan is not long accountId) { return false; }
        var dir = BrowserProfilePaths.ForAccountXem(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);
        string? exe = null;
        try { exe = _xemCuaSo?.MainModule?.FileName; } catch { /* không đọc được module → tìm Brave */ }
        exe ??= BrowserLocator.FindBraveExecutable();
        if (string.IsNullOrWhiteSpace(exe)) { return false; }
        if (!PhongLenhMoTrang(DoiSoMoTrang(dir, url), exe)) { return false; }
        try { DuaCuaSoXemLenTruoc(_xemCuaSo); } catch { /* phụ */ }
        return true;
    }

    private static MoShopTraLoi LoiNoiBo(Exception? ex)
        => MoShopTraLoi.Tao(MoShopMa.Error, "Lỗi nội bộ app check đơn: " + (ex?.Message ?? "không rõ"));

    /// <summary>
    /// PURE (đọc trạng thái) — ngăn xem đang bận gì? <c>null</c> = rảnh. CHỈ <c>busy</c> khi một lượt xem (Mở list shop / Mở shop) đang MỞ DỞ; lát cắt hồ sơ chính / gói Flash / check đơn
    /// KHÔNG chặn (hồ sơ + cổng riêng). Không còn mã <c>flash</c>.
    /// </summary>
    private (string Code, string Message)? CauNoiDangBan()
    {
        if (!DangMoHoSoXem) { return null; }
        return (MoShopMa.Busy, $"Đang mở cửa sổ xem '{_xemTenViec}' — đợi xong rồi thử lại.");
    }

    private KetQuaTimTaiKhoan TimTaiKhoanChoYeuCau(MoShopYeuCau yeuCau)
    {
        if (yeuCau.PmAccountId is long pmId && pmId > 0)
        {
            var acc = _svc.GetAccount(pmId);
            if (acc is null)
            {
                return new KetQuaTimTaiKhoan(MoShopMa.NotFound,
                    "Tài khoản Product Man gắn với shop này không còn tồn tại — kiểm tra lại ở tab Tài khoản.",
                    null, null, null, null);
            }
            var entry = acc.KieuDangNhap == KieuDangNhap.VaoThang ? MoShopLoiVao.TrucTiep : MoShopLoiVao.Subacc;
            var login = !string.IsNullOrWhiteSpace(yeuCau.OrdersUsername) ? yeuCau.OrdersUsername.Trim()
                : !string.IsNullOrWhiteSpace(yeuCau.OrdersName) ? yeuCau.OrdersName.Trim()
                : acc.Email;
            return new KetQuaTimTaiKhoan(MoShopMa.Ok, $"Tài khoản Product Man {acc.Email}.", acc.Id, acc.Email, entry, login);
        }
        return TimTaiKhoanMoShop.Tim(yeuCau.SellerShopId, yeuCau.OrdersUsername, _svc.Results.LayShopChoMoShop());
    }

    /// <summary><c>query</c>: S1 → rảnh/bận → cờ. KHÔNG đổi gì trên máy. Gọi trên UI thread. <c>stopsCheck</c> luôn false; <c>pendingRun</c>/<c>running</c> null.</summary>
    internal MoShopTraLoi HoiMoShop(MoShopYeuCau yeuCau)
    {
        var tim = TimTaiKhoanChoYeuCau(yeuCau);
        if (tim.Code != MoShopMa.Ok)
        {
            return MoShopTraLoi.Tao(tim.Code, tim.Message);
        }

        var closes = CuaSoHoSoXemDangMo || DangMoHoSoXem;
        if (CauNoiDangBan() is { } ban)
        {
            return MoShopTraLoi.Tao(ban.Code, ban.Message, tim.Entry, tim.Account, stopsCheck: false, closes);
        }

        return MoShopTraLoi.Tao(MoShopMa.Ok, tim.Message, tim.Entry, tim.Account, stopsCheck: false, closes);
    }

    /// <summary>
    /// <c>open</c>: S1 → rảnh/bận → <see cref="MoTrenHoSoXemAsync"/>. Trả khi lượt đã KẾT THÚC (kết cục của khung + thân lệnh gộp thành ĐÚNG MỘT kết quả). Gọi trên UI thread.
    /// <para><c>closesWindow</c> của kết quả = lượt này đã thay một cửa sổ xem cũ (đo ngay trước khi mở); <c>stopsCheck</c> luôn false.</para>
    /// </summary>
    /// <param name="ct">Token của server pipe (= app đang đóng). <b>Cố ý chưa nối vào khung</b>: client đứt KHÔNG được huỷ lượt (cửa sổ là của người dùng), còn app đóng thì Job Object
    /// <c>KILL_ON_JOB_CLOSE</c> giết Brave và khung tự dọn qua đường huỷ sẵn có (<see cref="DongCuaSoHoSoXem"/> / Dừng).</param>
    internal Task<MoShopTraLoi> MoMoShopAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
    {
        var tim = TimTaiKhoanChoYeuCau(yeuCau);
        if (tim.Code != MoShopMa.Ok || tim.AccountId is not long accountId)
        {
            return Task.FromResult(MoShopTraLoi.Tao(tim.Code == MoShopMa.Ok ? MoShopMa.Error : tim.Code, tim.Message));
        }

        var closes = CuaSoHoSoXemDangMo || DangMoHoSoXem;
        if (CauNoiDangBan() is { } ban)
        {
            // Không làm gì: cửa sổ (nếu có) vẫn y nguyên ⇒ windowOpen = cửa sổ xem còn sống (Z3).
            return Task.FromResult(ChotCuaSoSauLuot(MoShopTraLoi.Tao(ban.Code, ban.Message, tim.Entry, tim.Account, stopsCheck: false, closes), CuaSoHoSoXemDangMo));
        }

        var tcs = new TaskCompletionSource<MoShopTraLoi>(TaskCreationOptions.RunContinuationsAsynchronously);
        MoShopTraLoi? ketQuaThan = null;
        var idShop = yeuCau.SellerShopId;
        var nhanHienThi = idShop > 0
            ? idShop.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : (tim.ShopLogin ?? "shop");

        var chay = MoTrenHoSoXemAsync(
            tenViec: TenViecMoShop,
            cauBatDau: $"Mở shop {nhanHienThi}: mở Brave bằng hồ sơ riêng của tài khoản {tim.Account} → vào shop → để cửa sổ cho bạn thao tác.",
            trangThaiBatDau: $"Đang mở shop {nhanHienThi} trên hồ sơ riêng — lần đầu phải đăng nhập, có thể vài phút...",
            than: async (phien, login, c) =>
            {
                // Tài khoản vào thẳng CHƯA lưu shop_id nhưng có idShop > 0: ép "shop đã lưu" = shop được yêu cầu để tránh ghim nhầm shop khác.
                var loginMo = idShop > 0 && login.KieuDangNhap == KieuDangNhap.VaoThang && string.IsNullOrWhiteSpace(login.ShopIdDaLuu)
                    ? login with { ShopIdDaLuu = idShop.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                    : login;

                phien.MoTrangXoaSp = yeuCau.YDinh == MoShopYeuCau.YDinhXoaSp;   // "Mở shop để xoá": sau khi mở đúng shop, phiên chuyển cửa sổ sang danh sách SP + cờ cho extension
                // Tiến độ "Mở shop" (đăng nhập / chuyển shop...) vừa về Product Man vừa vào nhật ký + trạng thái của làn Xem.
                Action<string> tienDoGhi = m =>
                {
                    Log(tim.Account, $"[Mở shop {nhanHienThi}] {m}");
                    DatTrangThai($"Mở shop {nhanHienThi}: {m}");
                    try { tienDo?.Invoke(m); } catch { /* tiến độ là phụ */ }
                };
                var kq = await ThanMoShop(phien, loginMo, idShop, tim.ShopLogin, tienDoGhi, c);
                ketQuaThan = MoShopTraLoi.Tao(kq.Code, kq.Message, tim.Entry, tim.Account, stopsCheck: false, closes);
                var resolvedShopId = kq.DiscoveredShopId is > 0 ? kq.DiscoveredShopId.Value : idShop;
                if (MoShopMa.LaThanhCong(kq.Code) && resolvedShopId > 0)
                {
                    _xemSellerShopId = resolvedShopId;   // cửa sổ xem đang ở đúng shop này (Product Man mở link SP dựa vào đây)
                    if (kq.DiscoveredShopId is > 0 && !string.IsNullOrWhiteSpace(tim.ShopLogin))
                    {
                        try
                        {
                            _svc.OnShopVerified(accountId, tim.ShopLogin!, resolvedShopId.ToString(System.Globalization.CultureInfo.InvariantCulture), kq.DiscoveredShopName);
                        }
                        catch { /* phụ */ }
                    }
                }
                return KetLuan.Chung($"Mở shop {nhanHienThi}: [{kq.Code}] {kq.Message}");
            },
            accountIdChiDinh: accountId,
            // Z3: đo cửa sổ SAU khi khung đã dọn xong (callback này chạy CUỐI CÙNG): còn cửa sổ xem để lại ⇒ windowOpen=true.
            baoKetCuc: ketCuc => tcs.TrySetResult(ChotCuaSoSauLuot(GhepKetQuaMoShop(ketCuc, ketQuaThan, tim.Entry, tim.Account, stops: false, closes), CuaSoHoSoXemDangMo)));

        // Khung ném ra ngoài (không nên: nó tự bắt) ⇒ vẫn phải có MỘT kết quả, không để client chờ 20 phút.
        chay.ContinueWith(t =>
        {
            if (t.IsFaulted) { tcs.TrySetResult(LoiNoiBo(t.Exception?.GetBaseException())); }
        }, TaskScheduler.Default);

        return tcs.Task;
    }

    /// <summary>
    /// <b>Z3</b> — chốt hai cờ của kết quả <c>open</c> THEO CỬA SỔ CÒN LẠI SAU LƯỢT: <c>windowOpen</c> = có cửa sổ xem để lại không; <c>stopsCheck</c> = <c>kq.StopsCheck AND còn cửa sổ</c>
    /// (từ 2026-12 đầu vào luôn false nên kết quả luôn false; giữ phép AND để hợp đồng cũ vẫn đúng). PURE.
    /// </summary>
    internal static MoShopTraLoi ChotCuaSoSauLuot(MoShopTraLoi kq, bool conCuaSo)
        => kq with { WindowOpen = conCuaSo, StopsCheck = kq.StopsCheck && conCuaSo };

    /// <summary>
    /// PURE — gộp kết cục của KHUNG với kết quả của THÂN lệnh thành đúng một kết quả. Khung chạy xong (<see cref="KieuKetCuc.HoanTat"/>) và thân có kết quả ⇒ dùng kết quả
    /// của thân. Mọi lối ra khác (từ chối im lặng / không mượn được hồ sơ / huỷ / lỗi) thành code của hợp đồng, kèm câu giải thích.
    /// </summary>
    internal static MoShopTraLoi GhepKetQuaMoShop(
        KetCuc ketCuc, MoShopTraLoi? ketQuaThan, string? entry, string? account, bool stops, bool closes)
    {
        if (ketCuc.Kieu == KieuKetCuc.HoanTat && ketQuaThan is not null)
        {
            return ketQuaThan;
        }

        return ketCuc.Kieu switch
        {
            KieuKetCuc.DangBan => MoShopTraLoi.Tao(MoShopMa.Busy,
                $"Đang mở cửa sổ xem '{ketCuc.ThongDiep}' — đợi nó xong rồi thử lại.", entry, account),
            KieuKetCuc.BiHuy => MoShopTraLoi.Tao(MoShopMa.Cancelled,
                "Lượt mở shop bị huỷ (đóng cửa sổ / dừng) — cửa sổ đã đóng.", entry, account, stops, closes),
            KieuKetCuc.BiChanTinhNang => MoShopTraLoi.Tao(MoShopMa.Error,
                ketCuc.ThongDiep ?? "Tính năng này chưa hỗ trợ cho tài khoản đó.", entry, account),
            _ => MoShopTraLoi.Tao(MoShopMa.Error,
                "Lỗi khi mở shop: " + (string.IsNullOrWhiteSpace(ketCuc.ThongDiep) ? "không rõ" : ketCuc.ThongDiep), entry, account, stops, closes),
        };
    }
}
