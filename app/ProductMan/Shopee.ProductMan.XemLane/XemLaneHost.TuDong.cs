using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>"Tự động Product Man"</b> của host làn Xem (ribbon Product Man → nhóm "Tự động") — Đồng bộ SP / Gắn video / Xoá bản nháp lần lượt từng shop của tài khoản được chọn qua CỬA SỔ XEM
/// (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md, plans/2026-12-10-auto-product-man-ribbon.md): đóng cửa sổ xem cũ → chờ lượt xem cũ thoát hẳn → mở lại list shop trên hồ sơ xem → vòng shop
/// (<see cref="OrdersBridgeSession.ChayQuanLySpMoiShopAsync"/>). Không dừng check đơn, không mượn hồ sơ chính, không xin khoá xuyên máy.
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>Cửa sổ tiến độ "Tự động Product Man" (VM sống suốt app: đóng/mở lại form vẫn thấy tiến độ lượt đang chạy); null = chưa mở lần nào.</summary>
    private QuanLySpViewModel? _quanLySpVm;

    /// <summary>VM của cửa sổ tiến độ hiện có (chỉ để test soi).</summary>
    internal QuanLySpViewModel? FormQuanLySp => _quanLySpVm;

    /// <summary>CHỖ NỐI TEST: hiện cửa sổ tiến độ (KHÔNG modal; đã có cửa sổ thì đưa lên trước). Mặc định = <see cref="QuanLySpDialog.Hien"/>.</summary>
    internal Action<QuanLySpViewModel> HienFormQuanLySp { get; set; } = QuanLySpDialog.Hien;

    /// <summary>
    /// CHỖ NỐI TEST: thân việc Quản lý SP trên phiên cầu nối làn Xem. Mặc định = đường THẬT (phóng Brave, chạy extension). Test PHẢI thay bằng bản giả.
    /// Tham số: phiên, login, việc, khoá điều khiển, callback tiến độ, callback kết quả từng shop, token huỷ.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ViecQuanLySp, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, CancellationToken, Task<KetQuaQuanLySp>> ThanQuanLySp { get; set; }
        = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, ct) => phien.ChayQuanLySpMoiShopAsync(login, viec, khoa, tienDo, ct, khiXong, khiXacMinh);

    /// <summary>
    /// CHỖ NỐI TEST: thân việc "Xoá SP đang bán" (có thêm bảng mục tiêu: nhãn shop picker → shop_id Shopee của yêu cầu xoá). Tách riêng khỏi <see cref="ThanQuanLySp"/> để không đổi chữ ký cũ.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, IReadOnlyDictionary<string, string>, CancellationToken, Task<KetQuaQuanLySp>> ThanXoaSpDangBan { get; set; }
        = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) => phien.ChayQuanLySpMoiShopAsync(login, ViecQuanLySp.XoaSpDangBan, khoa, tienDo, ct, khiXong, khiXacMinh, mucTieu);

    /// <summary>
    /// Mở cửa sổ tiến độ KHÔNG modal cho tài khoản <paramref name="accountId"/> (ribbon Product Man chọn tài khoản trong ô chọn). Đang có lượt chạy (của tài khoản nào cũng được) ⇒ đưa cửa sổ của lượt đó
    /// lên trước; không chạy mà cùng tài khoản ⇒ dùng lại (giữ bảng kết quả cũ). Trả <c>null</c> = đã hiện cửa sổ; khác null = lý do KHÔNG mở (tài khoản "vào thẳng banhang" chỉ có MỘT shop, chưa hỗ trợ — như KM / Combo / Flash;
    /// hoặc lượt đang chạy của tài khoản khác).
    /// </summary>
    internal string? MoFormTuDong(long accountId)
    {
        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            // Tài khoản đã chọn ở ô chọn không còn (bị xoá sau khi chọn): TỪ CHỐI rõ ràng.
            Log(null, "[Tự động Product Man] " + KhongConTaiKhoan);
            DatTrangThai(KhongConTaiKhoan);
            return KhongConTaiKhoan;
        }
        var email = acc.Email;

        if (_quanLySpVm is { DangChay: true } dangChay)
        {
            HienFormQuanLySp(dangChay);
            if (dangChay.AccountId != accountId)
            {
                var cau = $"Tự động Product Man đang chạy cho tài khoản {dangChay.TenTaiKhoan} — cửa sổ đó được đưa lên trước; đợi xong hoặc bấm Dừng.";
                Log(null, "[Tự động Product Man] " + cau);
                DatTrangThai(cau);
                return cau;
            }
            return null;
        }

        if (VaoThangBanHang.CauChanTinhNang(acc.KieuDangNhap, "Tự động Product Man") is { } cauChan)
        {
            Log(email, cauChan);
            DatTrangThai(cauChan);
            return cauChan;
        }

        var soShop = _svc.Results.GetShops(accountId).Count;
        if (_quanLySpVm is null || _quanLySpVm.AccountId != accountId)
        {
            _quanLySpVm = new QuanLySpViewModel(accountId, email, soShop, DungQuanLySp);
        }
        HienFormQuanLySp(_quanLySpVm);
        return null;
    }

    /// <summary>Có lượt tự động nào đang chạy (kể cả lúc còn chờ lượt xem cũ thoát)?</summary>
    public bool DangChayTuDong => _quanLySpVm is { DangChay: true };

    /// <summary>
    /// Đường vào của ribbon Product Man: mở cửa sổ tiến độ + chạy MỘT việc tự động cho tài khoản. Một lượt một lúc: đang có lượt ⇒ không chạy, trả câu lý do. <paramref name="ct"/> huỷ ⇒ đường Dừng sẵn có.
    /// Trả (đã chạy?, câu tổng kết / lý do).
    /// </summary>
    public async Task<(bool DaChay, string Cau)> ChayTuDongAsync(long accountId, ViecQuanLySp viec, CancellationToken ct = default, Action<string>? tienDo = null)
    {
        if (_quanLySpVm is { DangChay: true } dang)
        {
            HienFormQuanLySp(dang);
            var cau = $"Đang chạy {(dang.ViecHienTai?.TenViec() ?? "một việc tự động")} cho tài khoản {dang.TenTaiKhoan} — chỉ chạy một lượt một lúc; đợi xong hoặc bấm Dừng.";
            Log(null, "[Tự động Product Man] " + cau);
            DatTrangThai(cau);
            return (false, cau);
        }
        if (ct.IsCancellationRequested) { return (false, "Đã dừng — chưa chạy gì."); }
        var loi = MoFormTuDong(accountId);
        if (loi is not null) { return (false, loi); }

        using var dangKy = ct.Register(DungQuanLySp);
        _tienDoTuDong = tienDo;
        string? tongKet;
        try { tongKet = await ChayQuanLySpAsync(accountId, viec); }
        finally { _tienDoTuDong = null; }
        return (true, tongKet ?? string.Empty);
    }

    /// <summary>"Đóng list shop" của ribbon: đóng cửa sổ xem (Brave của list shop) và huỷ lượt tự động đang chạy nếu có (nó chạy NGAY trên cửa sổ đó nên không thể ở lại).</summary>
    public void DongListShop()
    {
        DungCoChoXoaLive();   // đang giữa lượt xoá SP đang bán thì chờ extension báo kết thúc rồi mới đóng; còn lại đóng ngay
        Log(EmailCua(null), CauDaDongCuaSoXem);
    }

    /// <summary>Câu báo đã đóng cửa sổ list shop.</summary>
    internal const string CauDaDongCuaSoXem = "Đã đóng cửa sổ list shop.";

    /// <summary>Nút "Dừng" của form: huỷ lượt qua đường đóng cửa sổ xem sẵn có (huỷ token + giết Brave của hồ sơ xem). Không đụng ngăn chính.</summary>
    internal void DungQuanLySp() => DungCoChoXoaLive();

    /// <summary>Nơi nhận câu tiến độ THẬT của lượt đang chạy (ribbon Product Man); null = không ai nghe.</summary>
    private Action<string>? _tienDoTuDong;

    /// <summary>PURE — dòng picker được xác minh CHỈ theo tên (shop_id của dòng khác shop_id đọc từ shop_info) ⇒ ghi sp_shop_id phải kiểm tên duy nhất.</summary>
    internal static bool KhopChiTheoTen(ShopListItem dong, string spShopId)
        => !string.Equals(dong.ShopId?.Trim(), spShopId?.Trim(), StringComparison.Ordinal);

    /// <summary>PURE — một câu tiến độ ngắn cho ribbon từ <see cref="TienDoQuanLySp"/>.</summary>
    internal static string ChuTienDoTuDong(TienDoQuanLySp p) => $"[{p.ShopSo}/{p.TongShop}] {p.ShopName}: {p.Text}";

    /// <summary>Token riêng của lượt Quản lý SP đang chạy (kể cả lúc còn CHỜ lượt xem cũ thoát — chưa có khung xem nào mang token). Null = không có lượt.</summary>
    private CancellationTokenSource? _quanLySpCts;
    private long? _quanLySpAccountId;

    /// <summary>
    /// Huỷ lượt Quản lý SP (nếu có; <paramref name="accountId"/> khác null ⇒ chỉ khi nó là của tài khoản đó). Mọi đường Dừng của Product Man (nút Dừng của form, "Đóng list shop", thoát app, guard hồ sơ) gọi vào đây (check đơn KHÔNG còn gọi):
    /// riêng <see cref="DongCuaSoHoSoXem"/> không đủ vì lượt còn đang CHỜ lượt xem cũ thoát thì chưa có token / cửa sổ nào để huỷ.
    /// </summary>
    internal void HuyQuanLySp(long? accountId = null)
    {
        var cts = _quanLySpCts;
        if (cts is null) { return; }
        if (accountId is long id && _quanLySpAccountId != id) { return; }
        try { cts.Cancel(); } catch { /* bỏ qua */ }
        // Khung xem đang mang lượt của ta (Brave có thể đang phóng): huỷ token khung để nó giết Brave thay vì giữ làm cửa sổ để lại.
        try { _xemCts?.Cancel(); } catch { /* bỏ qua */ }
    }

    /// <summary>
    /// Chạy MỘT việc Quản lý SP cho tài khoản <paramref name="accountId"/> (form phải đã mở: <see cref="FormQuanLySp"/>). Không ném.
    /// </summary>
    internal async Task<string?> ChayQuanLySpAsync(long accountId, ViecQuanLySp viec, IReadOnlyDictionary<string, string>? mucTieuXoaLive = null)
    {
        var vm = _quanLySpVm;
        if (vm is null || vm.AccountId != accountId)
        {
            // Form cũ (của tài khoản trước) còn bấm được: nói rõ thay vì im lặng không làm gì.
            var cau = "Cửa sổ Tự động Product Man này thuộc tài khoản khác với cửa sổ đang mở — đóng cửa sổ rồi bấm lại nút trên ribbon Product Man cho đúng tài khoản.";
            DatTrangThai(cau);
            Log(EmailCua(accountId), "[Tự động Product Man] " + cau);
            return cau;
        }
        if (vm.DangChay)
        {
            return null;
        }

        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            Log(null, "[Tự động Product Man] " + KhongConTaiKhoan);
            DatTrangThai(KhongConTaiKhoan);
            return KhongConTaiKhoan;
        }
        var email = acc.Email;
        var ten = viec.TenViec();
        vm.BatDau(viec, _svc.Results.GetShops(accountId).Count);
        _viecDangChay = viec;
        Log(email, $"[Tự động Product Man] {ten}: đóng cửa sổ xem cũ (nếu có), mở lại list shop rồi chạy lần lượt từng shop.");

        string? cauCuoi = null;
        var moChoXoaNhap = false;       // đã gọi khung xem cho lượt Xoá bản nháp / Xoá SP đang bán (cửa sổ sinh ra mang cờ xoá ⇒ phải đóng khi xong)
        var khungDangBan = false;       // khung từ chối vì lượt xem KHÁC đang chạy / không có tài khoản (cửa sổ đó không phải của ta ⇒ không đóng)
        using var cts = new CancellationTokenSource();
        _quanLySpCts = cts;
        _quanLySpAccountId = accountId;
        try
        {
            // Đóng cửa sổ xem cũ (kể cả của "Mở list shop") và CHỜ lượt xem cũ thoát hẳn: mở lượt mới khi lượt cũ còn trong `finally` sẽ bị trả DangBan.
            DongCuaSoHoSoXem();
            var thoat = await ChoLuotXemThoatAsync(cts.Token);
            if (cts.IsCancellationRequested)
            {
                // Người dùng bấm Dừng trong lúc chờ: KHÔNG mở gì nữa.
                cauCuoi = $"Đã dừng {ten}.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }
            if (!thoat)
            {
                cauCuoi = "Lượt xem cũ chưa thoát được — đợi vài giây rồi bấm lại.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            var khoa = OrdersBridgeSession.SinhKhoaDieuKhien();
            KetCuc? ketCuc = null;
            moChoXoaNhap = viec is ViecQuanLySp.XoaNhap or ViecQuanLySp.XoaSpDangBan;
            await MoTrenHoSoXemAsync(
                tenViec: $"Tự động Product Man — {ten}",
                cauBatDau: $"[Tự động Product Man] {ten}: mở list shop trên hồ sơ riêng cho xem (song song với check đơn, không dừng gì) rồi chạy từng shop.",
                trangThaiBatDau: $"Tự động Product Man — {ten}: đang mở list shop trên hồ sơ riêng...",
                than: async (phien, login, ctKhung) =>
                {
                    // Cửa sổ xem này được mở RIÊNG cho lượt Xoá bản nháp (launcher ghi cờ deleteDrafts): đánh dấu để không dùng lại cho việc khác + để đóng khi xong.
                    _xemChoXoaNhap = viec is ViecQuanLySp.XoaNhap or ViecQuanLySp.XoaSpDangBan;
                    // Token của khung xem (đóng cửa sổ / Dừng của khung) VÀ token riêng của lượt Quản lý SP (mọi nút Dừng).
                    using var lienKet = CancellationTokenSource.CreateLinkedTokenSource(ctKhung, cts.Token);
                    var ct = lienKet.Token;
                    ct.ThrowIfCancellationRequested();   // Dừng đúng lúc khung đang dựng: không phóng Brave
                    Action<TienDoQuanLySp> baoTienDo =
                        p =>
                        {
                            vm.CapNhatTienDo(p);
                            try { _tienDoTuDong?.Invoke(ChuTienDoTuDong(p)); } catch { /* tiến độ là phụ */ }
                            if (viec == ViecQuanLySp.XoaSpDangBan) { _xoaLiveDaCoTienDo = true; BaoTrangThaiXoaLive(ChuTienDoTuDong(p), false); }
                        };
                    Action<KetQuaQuanLySpMotShop> baoShop =
                        mot =>
                        {
                            vm.GhiKetQuaShop(viec, mot);
                            Log(email, $"[Tự động Product Man] {mot.ShopName}: " + (mot.Ok ? "xong — " : "LỖI — ") + mot.TomTat);
                            if (viec == ViecQuanLySp.XoaSpDangBan) { try { _khiXongShopXoaLive?.Invoke(mot); } catch { /* ghi nhận kết quả là phụ */ } }
                        };
                    // Đã đọc chắc shop_info của shop vừa mở ⇒ ghi account_shops.sp_shop_id (cho đúng dòng picker; không bao giờ rỗng).
                    Action<ShopListItem, string, string?> baoXacMinh =
                        (dong, spShopId, tenShop) =>
                        {
                            var lyDo = _svc.OnShopVerified(accountId, OrdersBridgeSession.KhoaShop(dong), spShopId, tenShop, KhopChiTheoTen(dong, spShopId));
                            if (lyDo is not null) { Log(email, $"[Tự động Product Man] {dong.ShopName}: KHÔNG ghi sp_shop_id — {lyDo}"); }
                        };
                    var kq = viec == ViecQuanLySp.XoaSpDangBan && mucTieuXoaLive is { Count: > 0 }
                        ? await ThanXoaSpDangBan(phien, login, khoa, baoTienDo, baoShop, baoXacMinh, mucTieuXoaLive, ct)
                        : await ThanQuanLySp(phien, login, viec, khoa, baoTienDo, baoShop, baoXacMinh, ct);
                    cauCuoi = kq.CauTongKet(viec);
                    return KetLuan.Chung("[Tự động Product Man] " + cauCuoi + (kq.Captcha ? " Xác minh xong thì chạy lại." : string.Empty));
                },
                accountIdChiDinh: accountId,
                baoKetCuc: k => ketCuc = k);

            khungDangBan = ketCuc?.Kieu is KieuKetCuc.DangBan or KieuKetCuc.KhongCoTaiKhoan or KieuKetCuc.BiChanTinhNang;
            cauCuoi ??= ketCuc?.Kieu switch
            {
                KieuKetCuc.BiHuy => $"Đã dừng {ten}.",
                KieuKetCuc.Loi => $"Lỗi {ten}: {ketCuc.ThongDiep}",
                KieuKetCuc.DangBan => $"Cửa sổ xem đang bận ({ketCuc.ThongDiep}) — đợi xong rồi bấm lại.",
                _ => $"{ten} kết thúc.",
            };
        }
        catch (Exception ex)
        {
            cauCuoi = $"Lỗi {ten}: {ex.Message}";
            Log(email, "[Tự động Product Man] " + cauCuoi);
        }
        finally
        {
            // XOÁ BẢN NHÁP xong (thành công / lỗi / dừng): ĐÓNG cửa sổ xem — cửa sổ mang quyền xoá không được nằm lại cho người dùng duyệt tay hay cho "Mở list shop" dùng lại. Lượt kế mở cửa sổ mới (không cờ).
            if (moChoXoaNhap && !khungDangBan)   // Xoá bản nháp / Xoá SP đang bán
            {
                try { DongCuaSoHoSoXem(); } catch { /* đóng là best-effort */ }
            }
            if (ReferenceEquals(_quanLySpCts, cts)) { _quanLySpCts = null; _quanLySpAccountId = null; }
            _viecDangChay = null;
            var biDung = cts.IsCancellationRequested;
            _luotCuoiBiDung = biDung;
            vm.KetThuc(cauCuoi);
            if (viec != ViecQuanLySp.XoaSpDangBan) { TiepTucHangXoaLiveSauViec(biDung); }
        }
        return cauCuoi;
    }
}
