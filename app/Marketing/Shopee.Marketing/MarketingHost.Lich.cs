using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing;

/// <summary>
/// <b>Lịch chạy tự động CẢ NGÀY</b> của Tab Marketing (nhịp 60 giây).
/// <para>Thứ tự ưu tiên: <b>Flash Sale → KM của Shop → Combo Khuyến Mãi</b> (Flash có hạn cứng 22:15 của Shopee;
/// KM và Combo đặt bắt đầu <c>D+1</c> nên chạy bất kỳ giờ nào trong ngày/đêm cũng hợp lệ). Mỗi nhịp chạy tối đa
/// 1 tài khoản. Tài khoản nào đang bận bên Product Man thì lùi êm (bỏ qua sang tài khoản kế tiếp, ghi log tiết
/// chế 60 phút/lần).</para>
/// </summary>
public sealed partial class MarketingHost
{
    private const int PhutTietCheLogChoProductMan = 60;

    private int _dangTickLich;
    private bool _dangChayTuDong;
    private DateOnly _ngayDemLuot;
    private readonly Dictionary<(long AccountId, LoaiChuongTrinh Loai), int> _soLuotDaMoTrongNgay = new();
    private readonly Dictionary<long, DateTime> _mocLogChoPm = new();

    /// <summary>CHỖ NỐI TEST: ghi lại mốc từng nhịp nhận được ("Flash" / "KM" / "Combo", bayGio).</summary>
    internal Action<string, DateTime>? MocNhipDaNhanChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: chặn lời gọi phóng Brave trong nhịp tự động và ghi nhận (accountId, loai).</summary>
    internal Func<long, LoaiChuongTrinh, Task>? ChayVongTuDongChoTest { get; set; }

    internal int SoLuotDaMoTrongNgay(long accountId, LoaiChuongTrinh loai)
    {
        lock (_stateLock)
        {
            return _soLuotDaMoTrongNgay.TryGetValue((accountId, loai), out var n) ? n : 0;
        }
    }

    internal void DatSoLuotDaMoChoTest(long accountId, LoaiChuongTrinh loai, DateTime ngay, int soLuot)
    {
        lock (_stateLock)
        {
            _ngayDemLuot = DateOnly.FromDateTime(ngay);
            _soLuotDaMoTrongNgay[(accountId, loai)] = soLuot;
        }
    }

    private void DoiNgayThiDemLai(DateTime bayGio)
    {
        var homNay = DateOnly.FromDateTime(bayGio);
        lock (_stateLock)
        {
            if (_ngayDemLuot == homNay) { return; }
            _ngayDemLuot = homNay;
            _soLuotDaMoTrongNgay.Clear();
        }
        _tienDo.DonFlashTruocNgay(DateOnly.FromDateTime(KmLichTuDong.NgayDichFlash(bayGio)));
    }

    private async Task NhipTimerLichAsync()
    {
        if (_disposed) { return; }
        if (Interlocked.Exchange(ref _dangTickLich, 1) == 1) { return; }
        try
        {
            await ChayNhipLichKmAsync(GioHienTai());
        }
        finally
        {
            Interlocked.Exchange(ref _dangTickLich, 0);
        }
    }

    private bool DangBanChoLich()
    {
        lock (_stateLock) { return _dangChayTuDong || _dangChay || _dangChayChuoiTay; }
    }

    private bool ThuGiuLuotTuDong()
    {
        lock (_stateLock)
        {
            if (_dangChayTuDong || _dangChay || _dangChayChuoiTay) { return false; }
            _dangChayTuDong = true;
            return true;
        }
    }

    private void NhaLuotTuDong()
    {
        lock (_stateLock) { _dangChayTuDong = false; }
    }

    private int TangLuotDaMoTrongNgay(long accountId, LoaiChuongTrinh loai)
    {
        lock (_stateLock)
        {
            var lan = (_soLuotDaMoTrongNgay.TryGetValue((accountId, loai), out var n) ? n : 0) + 1;
            _soLuotDaMoTrongNgay[(accountId, loai)] = lan;
            return lan;
        }
    }

    /// <summary>Chạy một nhịp đủ 3 vòng theo thứ tự ưu tiên <b>Flash Sale → KM → Combo</b>.</summary>
    internal async Task ChayNhipLichKmAsync(DateTime bayGio)
    {
        try
        {
            if (DangBanChoLich()) { return; }
            DoiNgayThiDemLai(bayGio);

            if (await NhipLichFlashAsync(bayGio)) { return; }
            if (await NhipLichKmAsync(GioHienTai())) { return; }
            await NhipLichComboAsync(GioHienTai());
        }
        catch (OperationCanceledException)
        {
            // Người dùng bấm Dừng / thoát app
        }
        catch (Exception ex)
        {
            GhiLog(null, "Lịch Marketing tự động LỖI: " + ex);
        }
    }

    private void BaoChoProductManTietChe(long accountId, string email, string tenViec, DateTime bayGio)
    {
        lock (_stateLock)
        {
            if (_mocLogChoPm.TryGetValue(accountId, out var truoc)
                && (bayGio - truoc).TotalMinutes < PhutTietCheLogChoProductMan)
            {
                return;
            }
            _mocLogChoPm[accountId] = bayGio;
        }
        GhiLog(email,
            $"Lịch {tenViec} tự động: tới hạn nhưng tài khoản đang mở/chạy bên Product Man — tạm lùi để tránh "
            + $"xung đột trên Shopee (thử lại mỗi phút; thông báo này ghi tối đa {PhutTietCheLogChoProductMan} phút/lần).");
    }

    internal async Task<bool> NhipLichFlashAsync(DateTime bayGio)
    {
        MocNhipDaNhanChoTest?.Invoke("Flash", bayGio);
        if (DangBanChoLich()) { return false; }
        DoiNgayThiDemLai(bayGio);

        foreach (var acc in _svc.GetAccounts())
        {
            if (acc.KieuDangNhap == KieuDangNhap.VaoThang) { continue; }
            var cf = _svc.KmConfig.Get(acc.Id);
            if (!KmLichTuDong.DenGioGoiFlash(cf, bayGio)) { continue; }

            var tran = KmLichTuDong.TranLuotThuMoiNgay(LoaiChuongTrinh.FlashSale);
            if (SoLuotDaMoTrongNgay(acc.Id, LoaiChuongTrinh.FlashSale) >= tran) { continue; }

            if (_svc.TaiKhoanDangBanBenProductMan(acc.Id))
            {
                BaoChoProductManTietChe(acc.Id, acc.Email, TenViecFlash, bayGio);
                continue;
            }

            var loiCauHinh = KmDialogViewModel.KiemTraFormFlash(cf.FlashPhanTramGiam, cf.FlashSoLuongThamGia, cf.FlashCheDo);
            if (loiCauHinh is not null)
            {
                _svc.KmConfig.Save(cf with { FlashLanThuTuDong = bayGio });
                _svc.OnKmConfigChanged();
                GhiLog(acc.Email,
                    "Lịch Flash Sale tự động: tới hạn nhưng CẤU HÌNH KHÔNG DÙNG ĐƯỢC — " + loiCauHinh
                    + " Mở form 'KM của Shop' ở tab Marketing để sửa.");
                continue;
            }

            if (!ThuGiuLuotTuDong()) { return false; }
            try
            {
                _svc.KmConfig.Save(cf with { FlashLanThuTuDong = bayGio });
                _svc.OnKmConfigChanged();
                var lan = TangLuotDaMoTrongNgay(acc.Id, LoaiChuongTrinh.FlashSale);

                var ngayDich = KmLichTuDong.NgayDichFlash(bayGio);
                var thamSo = new ThamSoFlashSale(ngayDich, cf.FlashPhanTramGiam, cf.FlashSoLuongThamGia, cf.FlashCheDo);
                var hanChot = KmLichTuDong.HanChotLuotTuDong(bayGio, LoaiChuongTrinh.FlashSale);
                var boQuaShop = _tienDo.LayTapXongFlash(acc.Id, DateOnly.FromDateTime(ngayDich));

                GhiLog(acc.Email,
                    $"Lịch Flash Sale tự động: BẮT ĐẦU LƯỢT {lan}/{tran} của ngày "
                    + $"(ngày đích {ngayDich:dd-MM-yyyy}, đã xong {boQuaShop.Count} shop). "
                    + $"Chương trình: {thamSo.MoTa()}. Không bắt đầu shop mới sau {hanChot:HH:mm}.");

                if (ChayVongTuDongChoTest is { } testRun) { await testRun(acc.Id, LoaiChuongTrinh.FlashSale); }
                else { await ChayFlashSaleAsync(acc.Id, acc.Email, thamSo, hanChot, boQuaShop); }
                return true;
            }
            finally
            {
                NhaLuotTuDong();
            }
        }
        return false;
    }

    internal async Task<bool> NhipLichKmAsync(DateTime bayGio)
    {
        MocNhipDaNhanChoTest?.Invoke("KM", bayGio);
        if (DangBanChoLich()) { return false; }
        DoiNgayThiDemLai(bayGio);

        foreach (var acc in _svc.GetAccounts())
        {
            if (acc.KieuDangNhap == KieuDangNhap.VaoThang) { continue; }
            var cf = _svc.KmConfig.Get(acc.Id);
            if (!KmLichTuDong.DenGioChay(cf, bayGio, LoaiChuongTrinh.ChuongTrinhShop)) { continue; }

            var tran = KmLichTuDong.TranLuotThuMoiNgay(LoaiChuongTrinh.ChuongTrinhShop);
            if (SoLuotDaMoTrongNgay(acc.Id, LoaiChuongTrinh.ChuongTrinhShop) >= tran) { continue; }

            if (_svc.TaiKhoanDangBanBenProductMan(acc.Id))
            {
                BaoChoProductManTietChe(acc.Id, acc.Email, TenViecKm, bayGio);
                continue;
            }

            var thamSo = DungThamSoKm(cf, bayGio);
            var soShop = _svc.Results.GetShops(acc.Id).Count;
            var loiCauHinh =
                KmDialogViewModel.KiemTraForm(thamSo.Ten, thamSo.Gio, thamSo.PhanTram, cf.TuDong, cf.SoNgay)
                ?? KmDialogViewModel.KiemTraMocTuongLai(thamSo.NgayBatDau, thamSo.Gio, bayGio, soShop);
            if (loiCauHinh is not null)
            {
                _svc.KmConfig.Save(cf with { LanThuTuDong = bayGio });
                _svc.OnKmConfigChanged();
                GhiLog(acc.Email,
                    "Lịch KM tự động: tới hạn nhưng CẤU HÌNH KHÔNG DÙNG ĐƯỢC — " + loiCauHinh
                    + " Mở form 'KM của Shop' ở tab Marketing để sửa.");
                continue;
            }

            if (!ThuGiuLuotTuDong()) { return false; }
            try
            {
                _svc.KmConfig.Save(cf with { LanThuTuDong = bayGio });
                _svc.OnKmConfigChanged();
                var lan = TangLuotDaMoTrongNgay(acc.Id, LoaiChuongTrinh.ChuongTrinhShop);

                GhiLog(acc.Email,
                    $"Lịch KM tự động: tới hạn (mỗi {cf.SoNgay} ngày, lần cuối "
                    + (cf.LanChayCuoi is DateTime c ? c.ToString("dd-MM-yyyy HH:mm") : "chưa chạy")
                    + $") — lượt {lan}/{tran}, chạy cả ngày tới hết shop. "
                    + $"Chương trình từ {thamSo.NgayBatDau:dd-MM-yyyy} {thamSo.Gio} tới "
                    + $"{thamSo.NgayKetThuc:dd-MM-yyyy} {thamSo.Gio} (180 ngày).");

                if (ChayVongTuDongChoTest is { } testRun) { await testRun(acc.Id, LoaiChuongTrinh.ChuongTrinhShop); }
                else { await ChayKmAsync(acc.Id, acc.Email, thamSo, hanChot: null); }
                return true;
            }
            finally
            {
                NhaLuotTuDong();
            }
        }
        return false;
    }

    internal async Task<bool> NhipLichComboAsync(DateTime bayGio)
    {
        MocNhipDaNhanChoTest?.Invoke("Combo", bayGio);
        if (DangBanChoLich()) { return false; }
        DoiNgayThiDemLai(bayGio);

        foreach (var acc in _svc.GetAccounts())
        {
            if (acc.KieuDangNhap == KieuDangNhap.VaoThang) { continue; }
            var cf = _svc.KmConfig.Get(acc.Id);
            if (!KmLichTuDong.DenGioChay(cf, bayGio, LoaiChuongTrinh.Combo)) { continue; }

            var tran = KmLichTuDong.TranLuotThuMoiNgay(LoaiChuongTrinh.Combo);
            if (SoLuotDaMoTrongNgay(acc.Id, LoaiChuongTrinh.Combo) >= tran) { continue; }

            if (_svc.TaiKhoanDangBanBenProductMan(acc.Id))
            {
                BaoChoProductManTietChe(acc.Id, acc.Email, TenViecCombo, bayGio);
                continue;
            }

            var thamSo = DungThamSoCombo(cf, bayGio);
            var loiCauHinh =
                KmDialogViewModel.KiemTraFormCombo(
                    thamSo.Ten, thamSo.Gio, thamSo.Loai, thamSo.MuaSl, thamSo.Giam, thamSo.GioiHan)
                ?? (cf.SoNgay < 1 ? "Số ngày của chu kỳ tự động phải ≥ 1." : null)
                ?? KmDialogViewModel.KiemTraMocTuongLai(
                    thamSo.NgayBatDau, thamSo.Gio, bayGio,
                    KmLichTuDong.SoShopSeChay(_svc.Results.GetShops(acc.Id).Count, LoaiChuongTrinh.Combo));
            if (loiCauHinh is not null)
            {
                _svc.KmConfig.Save(cf with { ComboLanThuTuDong = bayGio });
                _svc.OnKmConfigChanged();
                GhiLog(acc.Email,
                    "Lịch Combo tự động: tới hạn nhưng CẤU HÌNH KHÔNG DÙNG ĐƯỢC — " + loiCauHinh
                    + " Mở form 'KM của Shop' ở tab Marketing để sửa.");
                continue;
            }

            if (!ThuGiuLuotTuDong()) { return false; }
            try
            {
                _svc.KmConfig.Save(cf with { ComboLanThuTuDong = bayGio });
                _svc.OnKmConfigChanged();
                var lan = TangLuotDaMoTrongNgay(acc.Id, LoaiChuongTrinh.Combo);

                GhiLog(acc.Email,
                    $"Lịch Combo tự động: tới hạn (mỗi {cf.SoNgay} ngày, lần cuối "
                    + (cf.ComboLanChayCuoi is DateTime c ? c.ToString("dd-MM-yyyy HH:mm") : "chưa chạy")
                    + $") — lượt {lan}/{tran}, chạy cả ngày tới hết shop. "
                    + $"Chương trình: {thamSo.MoTa()} (180 ngày).");

                if (ChayVongTuDongChoTest is { } testRun) { await testRun(acc.Id, LoaiChuongTrinh.Combo); }
                else { await ChayComboAsync(acc.Id, acc.Email, thamSo, hanChot: null); }
                return true;
            }
            finally
            {
                NhaLuotTuDong();
            }
        }
        return false;
    }
}
