using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// <b>"Quản lý SP"</b> (ribbon Shopee → Sản phẩm) — app tự chạy <b>Đồng bộ SP</b> / <b>Sync video</b> (gắn video) lần lượt từng shop của tài khoản qua CỬA SỔ XEM
/// (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md): bấm việc ⇒ đóng cửa sổ xem cũ (kể cả của "Mở list shop") → chờ lượt xem cũ thoát hẳn → mở lại list shop trên hồ sơ xem →
/// vòng shop (<see cref="OrdersBridgeSession.ChayQuanLySpMoiShopAsync"/>). Chạy trên khung xem nên KHÔNG dừng check đơn, không mượn hồ sơ chính, không xin khoá xuyên máy.
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Form Quản lý SP (VM sống suốt app: đóng/mở lại form vẫn thấy tiến độ lượt đang chạy); null = chưa mở lần nào.</summary>
    private QuanLySpViewModel? _quanLySpVm;

    /// <summary>VM của form Quản lý SP hiện có (chỉ để test soi).</summary>
    internal QuanLySpViewModel? FormQuanLySp => _quanLySpVm;

    /// <summary>CHỖ NỐI TEST: hiện form Quản lý SP (KHÔNG modal; đã có cửa sổ thì đưa lên trước). Mặc định = <see cref="DialogService.ShowQuanLySp"/>.</summary>
    internal Action<QuanLySpViewModel> HienFormQuanLySp { get; set; } = DialogService.ShowQuanLySp;

    /// <summary>
    /// CHỖ NỐI TEST: thân việc Quản lý SP trên phiên cầu nối làn Xem. Mặc định = đường THẬT (phóng Brave, chạy extension). Test PHẢI thay bằng bản giả.
    /// Tham số: phiên, login, việc, khoá điều khiển, callback tiến độ, callback kết quả từng shop, token huỷ.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ViecQuanLySp, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, CancellationToken, Task<KetQuaQuanLySp>> ThanQuanLySp { get; set; }
        = (phien, login, viec, khoa, tienDo, khiXong, ct) => phien.ChayQuanLySpMoiShopAsync(login, viec, khoa, tienDo, ct, khiXong);

    /// <summary>
    /// Nút ribbon "Quản lý SP": mở form KHÔNG modal. Đang có form (của tài khoản nào cũng được): lượt còn chạy ⇒ đưa form cũ lên trước; không chạy mà cùng tài khoản ⇒ dùng lại (giữ bảng kết quả cũ).
    /// Tài khoản "vào thẳng banhang" chỉ có MỘT shop, chưa hỗ trợ ⇒ chặn (như KM / Combo / Flash).
    /// </summary>
    [RelayCommand]
    private void MoFormQuanLySp()
    {
        if (_editingId is not long accountId)
        {
            return;
        }

        var acc = _services.Accounts.GetById(accountId);
        var email = acc?.Email ?? EditEmail;

        if (_quanLySpVm is { DangChay: true } dangChay)
        {
            if (dangChay.AccountId != accountId)
            {
                BusyStatus = $"Quản lý SP đang chạy cho tài khoản {dangChay.TenTaiKhoan} — form đó được đưa lên trước; đợi xong hoặc bấm Dừng.";
            }
            HienFormQuanLySp(dangChay);
            return;
        }

        if (VaoThangBanHang.CauChanTinhNang(acc?.KieuDangNhap ?? KieuDangNhap.Subaccount, "Quản lý SP") is { } cauChan)
        {
            _services.Log.Append(email, cauChan);
            BusyStatus = cauChan;
            return;
        }

        var soShop = _services.Results.GetShops(accountId).Count;
        if (_quanLySpVm is null || _quanLySpVm.AccountId != accountId)
        {
            _quanLySpVm = new QuanLySpViewModel(accountId, email, soShop,
                viec => ChayQuanLySpAsync(accountId, viec), DungQuanLySp);
        }
        HienFormQuanLySp(_quanLySpVm);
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
    internal async Task ChayQuanLySpAsync(long accountId, ViecQuanLySp viec)
    {
        var vm = _quanLySpVm;
        if (vm is null || vm.AccountId != accountId)
        {
            // Form cũ (của tài khoản trước) còn bấm được: nói rõ thay vì im lặng không làm gì.
            var cau = "Form Quản lý SP này thuộc tài khoản khác với form đang mở — đóng form rồi bấm \"Quản lý SP\" lại cho đúng tài khoản.";
            BusyStatus = cau;
            _services.Log.Append(NhatKyCuaTaiKhoan(accountId), "[Quản lý SP] " + cau);
            return;
        }
        if (vm.DangChay)
        {
            return;
        }

        var acc = _services.Accounts.GetById(accountId);
        var email = acc?.Email ?? EditEmail;
        var ten = QuanLySpViewModel.TenViec(viec);
        vm.BatDau(viec, _services.Results.GetShops(accountId).Count);
        _services.Log.Append(email, $"[Quản lý SP] {ten}: đóng cửa sổ xem cũ (nếu có), mở lại list shop rồi chạy lần lượt từng shop.");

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
                _services.Log.Append(email, "[Quản lý SP] " + cauCuoi);
                return;
            }
            if (!thoat)
            {
                cauCuoi = "Lượt xem cũ chưa thoát được — đợi vài giây rồi bấm lại.";
                _services.Log.Append(email, "[Quản lý SP] " + cauCuoi);
                return;
            }

            var khoa = OrdersBridgeSession.SinhKhoaDieuKhien();
            KetCucLatCat? ketCuc = null;
            await MoTrenHoSoXemAsync(
                tenViec: $"Quản lý SP — {ten}",
                cauBatDau: $"[Quản lý SP] {ten}: mở list shop trên hồ sơ riêng cho xem (song song với check đơn, không dừng gì) rồi chạy từng shop.",
                trangThaiBatDau: $"Quản lý SP — {ten}: đang mở list shop trên hồ sơ riêng...",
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
                            _services.Log.Append(email, $"[Quản lý SP] {mot.ShopName}: " + (mot.Ok ? "xong — " : "LỖI — ") + mot.TomTat);
                        },
                        ct);
                    cauCuoi = kq.CauTongKet(viec);
                    return KetLuanLatCat.Chung("[Quản lý SP] " + cauCuoi + (kq.Captcha ? " Xác minh xong thì chạy lại." : string.Empty));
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
            _services.Log.Append(email, "[Quản lý SP] " + cauCuoi);
        }
        finally
        {
            if (ReferenceEquals(_quanLySpCts, cts)) { _quanLySpCts = null; _quanLySpAccountId = null; }
            vm.KetThuc(cauCuoi);
        }
    }
}
