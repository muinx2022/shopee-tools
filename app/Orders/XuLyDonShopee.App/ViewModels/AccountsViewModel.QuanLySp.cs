using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// <b>"Tự động Product Man"</b> (ribbon Product Man → nhóm "Tự động"; trước đây form "Quản lý SP" ở ribbon Shopee) — app tự chạy <b>Đồng bộ SP</b> / <b>Gắn video</b> / <b>Xoá bản nháp</b>
/// lần lượt từng shop của tài khoản được chọn qua CỬA SỔ XEM (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md, plans/2026-12-10-auto-product-man-ribbon.md): bấm việc ⇒ đóng cửa sổ xem cũ (kể cả của "Mở list shop") → chờ lượt xem cũ thoát hẳn → mở lại list shop trên hồ sơ xem →
/// vòng shop (<see cref="OrdersBridgeSession.ChayQuanLySpMoiShopAsync"/>). Chạy trên khung xem nên KHÔNG dừng check đơn, không mượn hồ sơ chính, không xin khoá xuyên máy.
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Cửa sổ tiến độ "Tự động Product Man" (VM sống suốt app: đóng/mở lại form vẫn thấy tiến độ lượt đang chạy); null = chưa mở lần nào.</summary>
    private QuanLySpViewModel? _quanLySpVm;

    /// <summary>VM của cửa sổ tiến độ hiện có (chỉ để test soi).</summary>
    internal QuanLySpViewModel? FormQuanLySp => _quanLySpVm;

    /// <summary>CHỖ NỐI TEST: hiện cửa sổ tiến độ (KHÔNG modal; đã có cửa sổ thì đưa lên trước). Mặc định = <see cref="DialogService.ShowQuanLySp"/>.</summary>
    internal Action<QuanLySpViewModel> HienFormQuanLySp { get; set; } = DialogService.ShowQuanLySp;

    /// <summary>
    /// CHỖ NỐI TEST: thân việc Quản lý SP trên phiên cầu nối làn Xem. Mặc định = đường THẬT (phóng Brave, chạy extension). Test PHẢI thay bằng bản giả.
    /// Tham số: phiên, login, việc, khoá điều khiển, callback tiến độ, callback kết quả từng shop, token huỷ.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ViecQuanLySp, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, CancellationToken, Task<KetQuaQuanLySp>> ThanQuanLySp { get; set; }
        = (phien, login, viec, khoa, tienDo, khiXong, ct) => phien.ChayQuanLySpMoiShopAsync(login, viec, khoa, tienDo, ct, khiXong);

    /// <summary>
    /// Mở cửa sổ tiến độ KHÔNG modal cho tài khoản <paramref name="accountId"/> (ribbon Product Man chọn tài khoản trong ô chọn — KHÔNG dựa vào <c>_editingId</c>). Đang có lượt chạy (của tài khoản nào cũng được) ⇒ đưa cửa sổ của lượt đó
    /// lên trước; không chạy mà cùng tài khoản ⇒ dùng lại (giữ bảng kết quả cũ). Trả <c>null</c> = đã hiện cửa sổ; khác null = lý do KHÔNG mở (tài khoản "vào thẳng banhang" chỉ có MỘT shop, chưa hỗ trợ — như KM / Combo / Flash;
    /// hoặc lượt đang chạy của tài khoản khác).
    /// </summary>
    internal string? MoFormTuDong(long accountId)
    {
        var acc = _services.Accounts.GetById(accountId);
        var email = acc?.Email ?? EditEmail;

        if (_quanLySpVm is { DangChay: true } dangChay)
        {
            HienFormQuanLySp(dangChay);
            if (dangChay.AccountId != accountId)
            {
                var cau = $"Tự động Product Man đang chạy cho tài khoản {dangChay.TenTaiKhoan} — cửa sổ đó được đưa lên trước; đợi xong hoặc bấm Dừng.";
                BusyStatus = cau;
                return cau;
            }
            return null;
        }

        if (VaoThangBanHang.CauChanTinhNang(acc?.KieuDangNhap ?? KieuDangNhap.Subaccount, "Tự động Product Man") is { } cauChan)
        {
            _services.Log.Append(email, cauChan);
            BusyStatus = cauChan;
            return cauChan;
        }

        var soShop = _services.Results.GetShops(accountId).Count;
        if (_quanLySpVm is null || _quanLySpVm.AccountId != accountId)
        {
            _quanLySpVm = new QuanLySpViewModel(accountId, email, soShop, DungQuanLySp);
        }
        HienFormQuanLySp(_quanLySpVm);
        return null;
    }

    /// <summary>Danh sách tài khoản đã lưu cho ô chọn của ribbon Product Man: (id, tên đăng nhập), theo thứ tự lưu.</summary>
    public IReadOnlyList<(long Id, string Name)> TaiKhoanChoTuDong()
        => _services.Accounts.GetAll().Select(a => (a.Id, a.Email)).ToList();

    /// <summary>Tài khoản đang chọn ở màn Tài khoản của check đơn (mặc định của ô chọn ở ribbon Product Man); null = chưa chọn / đang thêm mới.</summary>
    public long? TaiKhoanDangChonChoTuDong => _editingId;

    /// <summary>Có lượt tự động nào đang chạy (kể cả lúc còn chờ lượt xem cũ thoát)?</summary>
    public bool DangChayTuDong => _quanLySpVm is { DangChay: true };

    /// <summary>
    /// Đường vào của ribbon Product Man: mở cửa sổ tiến độ + chạy MỘT việc tự động cho tài khoản. Một lượt một lúc: đang có lượt ⇒ không chạy, trả câu lý do. <paramref name="ct"/> huỷ ⇒ đường Dừng sẵn có.
    /// Trả (đã chạy?, câu tổng kết / lý do).
    /// </summary>
    public async Task<(bool DaChay, string Cau)> ChayTuDongAsync(long accountId, ViecQuanLySp viec, CancellationToken ct = default)
    {
        if (_quanLySpVm is { DangChay: true } dang)
        {
            HienFormQuanLySp(dang);
            var cau = $"Đang chạy {(dang.ViecHienTai?.TenViec() ?? "một việc tự động")} cho tài khoản {dang.TenTaiKhoan} — chỉ chạy một lượt một lúc; đợi xong hoặc bấm Dừng.";
            BusyStatus = cau;
            return (false, cau);
        }
        if (ct.IsCancellationRequested) { return (false, "Đã dừng — chưa chạy gì."); }
        var loi = MoFormTuDong(accountId);
        if (loi is not null) { return (false, loi); }

        using var dangKy = ct.Register(DungQuanLySp);
        var tongKet = await ChayQuanLySpAsync(accountId, viec);
        return (true, tongKet ?? string.Empty);
    }

    /// <summary>"Đóng list shop" của ribbon: đóng cửa sổ xem (Brave của list shop) và huỷ lượt tự động đang chạy nếu có (nó chạy NGAY trên cửa sổ đó nên không thể ở lại).</summary>
    public void DongListShop()
    {
        HuyQuanLySp();
        DongCuaSoHoSoXem();
    }

    /// <summary>Nút "Dừng" của form: huỷ lượt qua đường đóng cửa sổ xem sẵn có (huỷ token + giết Brave của hồ sơ xem). Không đụng ngăn chính.</summary>
    internal void DungQuanLySp()
    {
        HuyQuanLySp();
        DongCuaSoHoSoXem();
    }

    /// <summary>Token riêng của lượt Quản lý SP đang chạy (kể cả lúc còn CHỜ lượt xem cũ thoát — chưa có khung xem nào mang token). Null = không có lượt.</summary>
    private CancellationTokenSource? _quanLySpCts;
    private long? _quanLySpAccountId;

    /// <summary>
    /// Huỷ lượt Quản lý SP (nếu có; <paramref name="accountId"/> khác null ⇒ chỉ khi nó là của tài khoản đó). Mọi đường Dừng (nút Dừng của form, Dừng / Dừng đã chọn / Dừng tất cả, lệnh Dừng từ Hub) gọi vào đây:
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
    internal async Task<string?> ChayQuanLySpAsync(long accountId, ViecQuanLySp viec)
    {
        var vm = _quanLySpVm;
        if (vm is null || vm.AccountId != accountId)
        {
            // Form cũ (của tài khoản trước) còn bấm được: nói rõ thay vì im lặng không làm gì.
            var cau = "Cửa sổ Tự động Product Man này thuộc tài khoản khác với cửa sổ đang mở — đóng cửa sổ rồi bấm lại nút trên ribbon Product Man cho đúng tài khoản.";
            BusyStatus = cau;
            _services.Log.Append(NhatKyCuaTaiKhoan(accountId), "[Tự động Product Man] " + cau);
            return cau;
        }
        if (vm.DangChay)
        {
            return null;
        }

        var acc = _services.Accounts.GetById(accountId);
        var email = acc?.Email ?? EditEmail;
        var ten = viec.TenViec();
        vm.BatDau(viec, _services.Results.GetShops(accountId).Count);
        _services.Log.Append(email, $"[Tự động Product Man] {ten}: đóng cửa sổ xem cũ (nếu có), mở lại list shop rồi chạy lần lượt từng shop.");

        string? cauCuoi = null;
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
                _services.Log.Append(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }
            if (!thoat)
            {
                cauCuoi = "Lượt xem cũ chưa thoát được — đợi vài giây rồi bấm lại.";
                _services.Log.Append(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            var khoa = OrdersBridgeSession.SinhKhoaDieuKhien();
            KetCucLatCat? ketCuc = null;
            await MoTrenHoSoXemAsync(
                tenViec: $"Tự động Product Man — {ten}",
                cauBatDau: $"[Tự động Product Man] {ten}: mở list shop trên hồ sơ riêng cho xem (song song với check đơn, không dừng gì) rồi chạy từng shop.",
                trangThaiBatDau: $"Tự động Product Man — {ten}: đang mở list shop trên hồ sơ riêng...",
                than: async (phien, login, ctKhung) =>
                {
                    // Token của khung xem (đóng cửa sổ / Dừng của khung) VÀ token riêng của lượt Quản lý SP (mọi nút Dừng).
                    using var lienKet = CancellationTokenSource.CreateLinkedTokenSource(ctKhung, cts.Token);
                    var ct = lienKet.Token;
                    ct.ThrowIfCancellationRequested();   // Dừng đúng lúc khung đang dựng: không phóng Brave
                    var kq = await ThanQuanLySp(phien, login, viec, khoa,
                        vm.CapNhatTienDo,
                        mot =>
                        {
                            vm.GhiKetQuaShop(viec, mot);
                            _services.Log.Append(email, $"[Tự động Product Man] {mot.ShopName}: " + (mot.Ok ? "xong — " : "LỖI — ") + mot.TomTat);
                        },
                        ct);
                    cauCuoi = kq.CauTongKet(viec);
                    return KetLuanLatCat.Chung("[Tự động Product Man] " + cauCuoi + (kq.Captcha ? " Xác minh xong thì chạy lại." : string.Empty));
                },
                doVaoLuoiShops: true,
                accountIdChiDinh: accountId,
                baoKetCuc: k => ketCuc = k);

            cauCuoi ??= ketCuc?.Kieu switch
            {
                KieuKetCucLatCat.BiHuy => $"Đã dừng {ten}.",
                KieuKetCucLatCat.Loi => $"Lỗi {ten}: {ketCuc.ThongDiep}",
                KieuKetCucLatCat.DangBan => $"Cửa sổ xem đang bận ({ketCuc.ThongDiep}) — đợi xong rồi bấm lại.",
                _ => $"{ten} kết thúc.",
            };
        }
        catch (Exception ex)
        {
            cauCuoi = $"Lỗi {ten}: {ex.Message}";
            _services.Log.Append(email, "[Tự động Product Man] " + cauCuoi);
        }
        finally
        {
            if (ReferenceEquals(_quanLySpCts, cts)) { _quanLySpCts = null; _quanLySpAccountId = null; }
            vm.KetThuc(cauCuoi);
        }
        return cauCuoi;
    }
}
