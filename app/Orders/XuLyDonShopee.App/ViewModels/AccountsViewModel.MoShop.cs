using System.Collections.Generic;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// <b>"Mở shop"</b> — Product Man (app Upload) nhờ app check đơn mở một shop Shopee cụ thể bằng cửa sổ Brave của HỒ SƠ XEM riêng của tài khoản check đơn
/// (plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md §3–§4, phần S; từ 2026-12-09 chạy trên hồ sơ xem — plans/2026-12-09-ho-so-xem-rieng-cho-mo-shop.md).
/// <para>Hai việc, cả hai do <see cref="MoShopPipeServer"/> gọi từ luồng pipe và <b>marshal về UI thread</b> ở đây (mọi việc chạm ViewModel nằm trên UI thread):</para>
/// <list type="bullet">
/// <item><c>query</c> (<see cref="HoiMoShop"/>): CHỈ ĐỌC — tìm tài khoản (S1) + xem ngăn xem có rảnh không + cờ <c>closesWindow</c>. Không đổi gì trên máy.</item>
/// <item><c>open</c> (<see cref="MoMoShopAsync"/>): đi <see cref="MoTrenHoSoXemAsync"/> (tenViec "Mở shop") — KHÔNG mượn hồ sơ chính, KHÔNG dừng check đơn / KM / Flash, KHÔNG xin khoá xuyên máy,
/// KHÔNG đóng cửa sổ khi xong (cửa sổ là của người dùng). Thân lệnh là <see cref="OrdersBridgeSession.MoShopAsync"/>; kết cục của khung nhận qua <c>baoKetCuc</c> nên MỌI lối ra
/// (kể cả khung từ chối) đều ra ĐÚNG MỘT kết quả.</item>
/// </list>
/// <b>Nghĩa các cờ từ 2026-12:</b> <c>stopsCheck</c> LUÔN <c>false</c> (cửa sổ xem chạy ở hồ sơ riêng, không dừng gì); <c>closesWindow</c> = đang có cửa sổ xem sẽ bị thay;
/// <c>pendingRun</c>/<c>running</c> = <c>null</c>. Chỉ mã <c>busy</c> (một lượt xem khác đang mở dở) còn từ chối; mã <c>flash</c> không còn được trả (hằng giữ để tương thích).
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Tên việc của lát cắt "Mở shop" — hiện trong nhật ký và trong câu "đang giữ cầu nối" của lệnh khác.</summary>
    internal const string TenViecMoShop = "Mở shop";

    private IMoShopXuLy? _boXuLyMoShop;

    /// <summary>
    /// CHỖ NỐI TEST: thân việc "mở shop" trên phiên cầu nối. Mặc định = <see cref="OrdersBridgeSession.MoShopAsync"/> — đường THẬT, phóng Brave. Test PHẢI thay bằng bản giả:
    /// khung xem (<see cref="MoTrenHoSoXemAsync"/>) dựng phiên cầu nối nhưng chỉ <c>MoShopAsync</c> mới phóng trình duyệt, nên thay đúng chỗ này là test được toàn bộ phần còn lại
    /// (S1, bận, ngăn xem, kết cục) mà không mở Brave.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, long, string?, Action<string>?, CancellationToken, Task<KetQuaMoShop>> ThanMoShop { get; set; }
        = (phien, login, idShop, nhan, tienDo, ct) => phien.MoShopAsync(login, idShop, nhan, tienDo, ct);

    /// <summary>Cầu nối cho server pipe (<see cref="MoShopPipeServer"/>): marshal về UI thread rồi gọi <see cref="HoiMoShop"/> / <see cref="MoMoShopAsync"/>.</summary>
    public IMoShopXuLy BoXuLyMoShop => _boXuLyMoShop ??= new BoXuLyMoShopQuaVm(this);

    private sealed class BoXuLyMoShopQuaVm(AccountsViewModel vm) : IMoShopXuLy
    {
        public Task<MoShopTraLoi> HoiAsync(MoShopYeuCau yeuCau, CancellationToken ct)
            => vm.TrenUiAsync(() => Task.FromResult(vm.HoiMoShop(yeuCau)));

        public Task<MoShopTraLoi> MoAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
            => vm.TrenUiAsync(() => vm.MoMoShopAsync(yeuCau, tienDo, ct));
    }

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

        if (UiCoQuyen()) { Chay(); }
        else { UiXepHang(Chay); }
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

        if (UiCoQuyen()) { Chay(); }
        else { UiXepHang(Chay); }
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
        var baseDir = System.IO.Path.GetDirectoryName(_services.Database.Path) ?? ".";
        var dir = BrowserProfilePaths.ForAccountXem(baseDir, accountId, BrowserLocator.LoaiHoSo);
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

    /// <summary><c>query</c>: S1 → rảnh/bận → cờ. KHÔNG đổi gì trên máy. Gọi trên UI thread. <c>stopsCheck</c> luôn false; <c>pendingRun</c>/<c>running</c> null.</summary>
    internal MoShopTraLoi HoiMoShop(MoShopYeuCau yeuCau)
    {
        var tim = TimTaiKhoanMoShop.Tim(yeuCau.SellerShopId, yeuCau.OrdersUsername, _services.Results.LayShopChoMoShop());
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
    /// <c>KILL_ON_JOB_CLOSE</c> giết Brave và khung tự dọn qua đường huỷ sẵn có (<see cref="DongCuaSoXem"/> / Dừng).</param>
    internal Task<MoShopTraLoi> MoMoShopAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
    {
        var tim = TimTaiKhoanMoShop.Tim(yeuCau.SellerShopId, yeuCau.OrdersUsername, _services.Results.LayShopChoMoShop());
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

        var chay = MoTrenHoSoXemAsync(
            tenViec: TenViecMoShop,
            cauBatDau: $"Mở shop {idShop}: mở Brave sạch + extension bằng hồ sơ RIÊNG cho xem của tài khoản {tim.Account} (Product Man nhờ; song song với check đơn, không dừng gì) → vào shop → để cửa sổ cho bạn thao tác.",
            trangThaiBatDau: $"Đang mở shop {idShop} trên hồ sơ riêng — lần đầu phải đăng nhập, có thể vài phút...",
            than: async (phien, login, c) =>
            {
                // Tài khoản vào thẳng CHƯA lưu shop_id: ép "shop đã lưu" = shop được yêu cầu để phiên từ chối shop đăng nhập khác TRƯỚC khi ghi DB. Không thì
                // một lần đăng nhập nhầm shop sẽ bị coi là "lần đầu" và GHIM shop sai làm shop của tài khoản (lần sau Mở shop sẽ tin nó).
                var loginMo = login.KieuDangNhap == KieuDangNhap.VaoThang && string.IsNullOrWhiteSpace(login.ShopIdDaLuu)
                    ? login with { ShopIdDaLuu = idShop.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                    : login;

                phien.MoTrangXoaSp = yeuCau.YDinh == MoShopYeuCau.YDinhXoaSp;   // "Mở shop để xoá": sau khi mở đúng shop, phiên chuyển cửa sổ sang danh sách SP + cờ cho extension
                var kq = await ThanMoShop(phien, loginMo, idShop, tim.ShopLogin, tienDo, c);
                ketQuaThan = MoShopTraLoi.Tao(kq.Code, kq.Message, tim.Entry, tim.Account, stopsCheck: false, closes);
                if (MoShopMa.LaThanhCong(kq.Code)) { _xemSellerShopId = idShop; }   // cửa sổ xem đang ở đúng shop này (Product Man mở link SP dựa vào đây)
                return KetLuanLatCat.Chung($"Mở shop {idShop}: [{kq.Code}] {kq.Message}");
            },
            doVaoLuoiShops: true,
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
    /// PURE — gộp kết cục của KHUNG với kết quả của THÂN lệnh thành đúng một kết quả. Khung chạy xong (<see cref="KieuKetCucLatCat.HoanTat"/>) và thân có kết quả ⇒ dùng kết quả
    /// của thân. Mọi lối ra khác (từ chối im lặng / không mượn được hồ sơ / huỷ / lỗi) thành code của hợp đồng, kèm câu giải thích.
    /// </summary>
    internal static MoShopTraLoi GhepKetQuaMoShop(
        KetCucLatCat ketCuc, MoShopTraLoi? ketQuaThan, string? entry, string? account, bool stops, bool closes)
    {
        if (ketCuc.Kieu == KieuKetCucLatCat.HoanTat && ketQuaThan is not null)
        {
            return ketQuaThan;
        }

        return ketCuc.Kieu switch
        {
            KieuKetCucLatCat.DangBan => MoShopTraLoi.Tao(MoShopMa.Busy,
                $"Đang mở cửa sổ xem '{ketCuc.ThongDiep}' — đợi nó xong rồi thử lại.", entry, account),
            // Khung xem không mượn hồ sơ nên không phát ra kết cục này; giữ nhánh cho khung chính / hợp đồng cũ.
            KieuKetCucLatCat.KhongMuonDuocHoSo => MoShopTraLoi.Tao(MoShopMa.Busy,
                (string.IsNullOrWhiteSpace(ketCuc.ThongDiep) ? "Không mượn được hồ sơ của tài khoản" : ketCuc.ThongDiep) + " — chưa mở gì, thử lại sau.",
                entry, account, stops, closes),
            KieuKetCucLatCat.BiHuy => MoShopTraLoi.Tao(MoShopMa.Cancelled,
                "Lượt mở shop bị huỷ (đóng cửa sổ / dừng) — cửa sổ đã đóng.", entry, account, stops, closes),
            KieuKetCucLatCat.BiChanTinhNang => MoShopTraLoi.Tao(MoShopMa.Error,
                ketCuc.ThongDiep ?? "Tính năng này chưa hỗ trợ cho tài khoản đó.", entry, account),
            _ => MoShopTraLoi.Tao(MoShopMa.Error,
                "Lỗi khi mở shop: " + (string.IsNullOrWhiteSpace(ketCuc.ThongDiep) ? "không rõ" : ketCuc.ThongDiep), entry, account, stops, closes),
        };
    }
}
