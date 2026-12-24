using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Data;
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
    private DateOnly _ngayDemLuot;
    private readonly Dictionary<(long AccountId, LoaiChuongTrinh Loai), int> _soLuotDaMoTrongNgay = new();
    private readonly Dictionary<long, DateTime> _mocLogChoPm = new();

    private sealed record MucLichDenHan(
        Account Account,
        KmConfig Config,
        LoaiChuongTrinh Loai,
        ThamSoFlashSale? ThamSoFlash = null,
        ThamSoKm? ThamSoKm = null,
        ThamSoCombo? ThamSoCombo = null,
        DateTime? HanChot = null,
        IReadOnlySet<string>? BoQuaFlash = null);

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

    /// <summary>CHỖ NỐI TEST: chờ mọi tác vụ lịch tự động đang chạy nền kết thúc sạch.</summary>
    internal async Task ChoTacVuTuDongNenAsync()
    {
        while (true)
        {
            Task[] snapshot;
            lock (_stateLock)
            {
                if (_tacVuTuDongNen.Count == 0) { return; }
                snapshot = _tacVuTuDongNen.ToArray();
            }
            try { await Task.WhenAll(snapshot); }
            catch { /* từng tác vụ đã tự log */ }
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

    private int SoLuongBanChoLichLocked()
    {
        if (_luongTheoTaiKhoan.Count == 0) { return _taiKhoanDangChayTuDong.Count; }
        if (_taiKhoanDangChayTuDong.Count == 0) { return _luongTheoTaiKhoan.Count; }
        var count = _luongTheoTaiKhoan.Count;
        foreach (var id in _taiKhoanDangChayTuDong)
        {
            if (!_luongTheoTaiKhoan.ContainsKey(id)) { count++; }
        }
        return count;
    }

    private bool DangBanChoLich()
    {
        lock (_stateLock)
        {
            return _dangChayChuoiTay || _taiKhoanDangChayTuDong.Count > 0 || _luongTheoTaiKhoan.Count > 0;
        }
    }

    private bool ThuGiuLuotTuDong(long accountId)
    {
        lock (_stateLock)
        {
            if (_dangChayChuoiTay || _taiKhoanDangChayTuDong.Count > 0 || _luongTheoTaiKhoan.Count > 0)
            {
                return false;
            }
            _taiKhoanDangChayTuDong.Add(accountId);
            return true;
        }
    }

    private void NhaLuotTuDong(long accountId)
    {
        lock (_stateLock) { _taiKhoanDangChayTuDong.Remove(accountId); }
    }

    private int? CapSlotTrongLocked(int toiDa)
    {
        for (var s = 1; s <= toiDa; s++)
        {
            if (_slotDangDung.Add(s)) { return s; }
        }
        return null;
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

    private List<(Account Account, KmConfig Config)> SapXepCongBangChoLich(
        IReadOnlyList<Account> accounts, LoaiChuongTrinh loai)
    {
        var ds = new List<(Account Account, KmConfig Config, int SoLuot, DateTime MocThu, int ThuTuGoc)>(accounts.Count);
        for (var i = 0; i < accounts.Count; i++)
        {
            var acc = accounts[i];
            if (acc.KieuDangNhap == KieuDangNhap.VaoThang) { continue; }
            var cf = _svc.KmConfig.Get(acc.Id);
            ds.Add((
                acc,
                cf,
                SoLuotDaMoTrongNgay(acc.Id, loai),
                KmLichTuDong.MocThuCua(cf, loai) ?? DateTime.MinValue,
                i));
        }

        return ds
            .OrderBy(x => x.SoLuot)
            .ThenBy(x => x.MocThu)
            .ThenBy(x => x.ThuTuGoc)
            .Select(x => (x.Account, x.Config))
            .ToList();
    }

    private void CapNhatMocThuKhiKetThuc(
        long accountId, LoaiChuongTrinh loai, DateTime mocBatDau, DateTime dongHoBatDau)
    {
        var thoiLuong = GioHienTai() - dongHoBatDau;
        if (thoiLuong < TimeSpan.FromSeconds(1)) { return; }

        var ketThuc = mocBatDau + thoiLuong;
        if (_svc.KmConfig.CapNhatMocThuTuDong(accountId, loai, ketThuc))
        {
            _svc.OnKmConfigChanged();
        }
    }

    /// <summary>Chạy một nhịp đủ 3 vòng theo thứ tự ưu tiên <b>Flash Sale → KM → Combo</b>.</summary>
    internal async Task ChayNhipLichKmAsync(DateTime bayGio)
    {
        try
        {
            if (_disposed) { return; }
            var soLuong = SoLuongSongSong;
            if (soLuong <= 1)
            {
                if (DangBanChoLich()) { return; }
                DoiNgayThiDemLai(bayGio);

                if (await NhipLichFlashAsync(bayGio)) { return; }
                if (await NhipLichKmAsync(GioHienTai())) { return; }
                await NhipLichComboAsync(GioHienTai());
                return;
            }

            // ── Nhánh lịch tự động song song (soLuong >= 2) ──
            int soChoTrong;
            lock (_stateLock)
            {
                if (_dangChayChuoiTay || _disposed) { return; }
                soChoTrong = soLuong - SoLuongBanChoLichLocked();
            }
            if (soChoTrong <= 0) { return; }
            DoiNgayThiDemLai(bayGio);

            var dsChon = new List<MucLichDenHan>(soChoTrong);
            var daChonTaiKhoan = new HashSet<long>();
            var accounts = _svc.GetAccounts();

            ThuThapMucFlashDenHan(accounts, bayGio, soChoTrong, dsChon, daChonTaiKhoan);
            if (dsChon.Count < soChoTrong)
            {
                ThuThapMucKmDenHan(accounts, GioHienTai(), soChoTrong, dsChon, daChonTaiKhoan);
            }
            if (dsChon.Count < soChoTrong)
            {
                ThuThapMucComboDenHan(accounts, GioHienTai(), soChoTrong, dsChon, daChonTaiKhoan);
            }

            for (var i = 0; i < dsChon.Count; i++)
            {
                var muc = dsChon[i];
                var idx = i;
                int slot;
                CancellationToken ctLich;
                lock (_stateLock)
                {
                    if (_dangChayChuoiTay || _disposed) { return; }
                    if (_luongTheoTaiKhoan.ContainsKey(muc.Account.Id) || _taiKhoanDangChayTuDong.Contains(muc.Account.Id))
                    {
                        continue;
                    }
                    var slotMoi = CapSlotTrongLocked(soLuong);
                    if (slotMoi is null) { return; }
                    slot = slotMoi.Value;
                    _taiKhoanDangChayTuDong.Add(muc.Account.Id);
                    if (_ctsLichNen is null || _ctsLichNen.IsCancellationRequested)
                    {
                        _ctsLichNen = new CancellationTokenSource();
                    }
                    ctLich = _ctsLichNen.Token;
                }

                Task? tacVu = null;
                var daXong = false;
                var daKhoiChay = false;
                try
                {
                    var lanCauNoi = LanCauNoi.MarketingWorker(slot);
                    tacVu = Task.Run(async () =>
                    {
                        var daBatDauChay = false;
                        var dongHoBatDau = DateTime.MinValue;
                        try
                        {
                            if (idx > 0 && GianKhoiDongSongSong > TimeSpan.Zero)
                            {
                                try { await Task.Delay(GianKhoiDongSongSong * idx, ctLich); }
                                catch (OperationCanceledException) { return; }
                            }

                            if (ctLich.IsCancellationRequested || _disposed) { return; }

                            var soLuongToiDa = SoLuongSongSong;
                            lock (_stateLock)
                            {
                                if (_dangChayChuoiTay || _disposed || ctLich.IsCancellationRequested
                                    || _luongTheoTaiKhoan.Count >= soLuongToiDa)
                                {
                                    return;
                                }
                            }

                            var tran = KmLichTuDong.TranLuotThuMoiNgay(muc.Loai);
                            var lanThu = TangLuotDaMoTrongNgay(muc.Account.Id, muc.Loai);
                            var cfTuoi = _svc.KmConfig.Get(muc.Account.Id);
                            dongHoBatDau = GioHienTai();

                            if (muc.Loai == LoaiChuongTrinh.FlashSale)
                            {
                                if (_svc.KmConfig.CapNhatMocThuTuDong(muc.Account.Id, LoaiChuongTrinh.FlashSale, bayGio))
                                {
                                    _svc.OnKmConfigChanged();
                                }
                                daBatDauChay = true;
                                var ts = muc.ThamSoFlash!;
                                var hc = muc.HanChot!.Value;
                                var boQua = muc.BoQuaFlash!;
                                GhiLog(muc.Account.Email,
                                    $"Lịch Flash Sale tự động [Luồng {slot}]: BẮT ĐẦU LƯỢT {lanThu}/{tran} của ngày "
                                    + $"(ngày đích {ts.NgayDich:dd-MM-yyyy}, đã xong {boQua.Count} shop). "
                                    + $"Chương trình: {ts.MoTa()}. Không bắt đầu shop mới sau {hc:HH:mm}.");
                            }
                            else if (muc.Loai == LoaiChuongTrinh.ChuongTrinhShop)
                            {
                                if (_svc.KmConfig.CapNhatMocThuTuDong(muc.Account.Id, LoaiChuongTrinh.ChuongTrinhShop, bayGio))
                                {
                                    _svc.OnKmConfigChanged();
                                }
                                daBatDauChay = true;
                                var ts = muc.ThamSoKm!;
                                GhiLog(muc.Account.Email,
                                    $"Lịch KM tự động [Luồng {slot}]: tới hạn (mỗi {cfTuoi.SoNgay} ngày, lần cuối "
                                    + (cfTuoi.LanChayCuoi is DateTime c ? c.ToString("dd-MM-yyyy HH:mm") : "chưa chạy")
                                    + $") — lượt {lanThu}/{tran}, chạy cả ngày tới hết shop. "
                                    + $"Chương trình từ {ts.NgayBatDau:dd-MM-yyyy} {ts.Gio} tới "
                                    + $"{ts.NgayKetThuc:dd-MM-yyyy} {ts.Gio} (180 ngày).");
                            }
                            else
                            {
                                if (_svc.KmConfig.CapNhatMocThuTuDong(muc.Account.Id, LoaiChuongTrinh.Combo, bayGio))
                                {
                                    _svc.OnKmConfigChanged();
                                }
                                daBatDauChay = true;
                                var ts = muc.ThamSoCombo!;
                                GhiLog(muc.Account.Email,
                                    $"Lịch Combo tự động [Luồng {slot}]: tới hạn (mỗi {cfTuoi.SoNgay} ngày, lần cuối "
                                    + (cfTuoi.ComboLanChayCuoi is DateTime c ? c.ToString("dd-MM-yyyy HH:mm") : "chưa chạy")
                                    + $") — lượt {lanThu}/{tran}, chạy cả ngày tới hết shop. "
                                    + $"Chương trình: {ts.MoTa()} (180 ngày).");
                            }

                            if (ChayVongTuDongChoTest is { } testRun)
                            {
                                await testRun(muc.Account.Id, muc.Loai);
                            }
                            else if (muc.Loai == LoaiChuongTrinh.FlashSale)
                            {
                                await ChayFlashSaleAsync(
                                    muc.Account.Id, muc.Account.Email, muc.ThamSoFlash!, muc.HanChot, muc.BoQuaFlash,
                                    tuChuoiTay: false, lan: lanCauNoi, slot: slot);
                            }
                            else if (muc.Loai == LoaiChuongTrinh.ChuongTrinhShop)
                            {
                                await ChayKmAsync(
                                    muc.Account.Id, muc.Account.Email, muc.ThamSoKm!, hanChot: null,
                                    tuChuoiTay: false, lan: lanCauNoi, slot: slot);
                            }
                            else
                            {
                                await ChayComboAsync(
                                    muc.Account.Id, muc.Account.Email, muc.ThamSoCombo!, hanChot: null,
                                    tuChuoiTay: false, lan: lanCauNoi, slot: slot);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            // Người dùng bấm Dừng / thoát app
                        }
                        catch (Exception ex)
                        {
                            GhiLog(muc.Account.Email, $"Lịch Marketing tự động [Luồng {slot}] LỖI: " + ex);
                        }
                        finally
                        {
                            try
                            {
                                if (daBatDauChay)
                                {
                                    CapNhatMocThuKhiKetThuc(muc.Account.Id, muc.Loai, bayGio, dongHoBatDau);
                                }
                            }
                            catch (Exception ex)
                            {
                                GhiLog(muc.Account.Email,
                                    $"Lịch Marketing tự động [Luồng {slot}] lỗi cập nhật mốc thử khi kết thúc: " + ex.Message);
                            }
                            finally
                            {
                                lock (_stateLock)
                                {
                                    daXong = true;
                                    _taiKhoanDangChayTuDong.Remove(muc.Account.Id);
                                    _slotDangDung.Remove(slot);
                                    if (tacVu is not null) { _tacVuTuDongNen.Remove(tacVu); }
                                }
                                BaoCuaSoDoi();
                            }
                        }
                    });

                    lock (_stateLock)
                    {
                        if (!daXong) { _tacVuTuDongNen.Add(tacVu); }
                    }
                    daKhoiChay = true;
                    BaoCuaSoDoi();
                }
                finally
                {
                    if (!daKhoiChay)
                    {
                        lock (_stateLock)
                        {
                            _taiKhoanDangChayTuDong.Remove(muc.Account.Id);
                            _slotDangDung.Remove(slot);
                        }
                    }
                }
            }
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

    private bool TaiKhoanDangBanTrongLichLocked(long accountId)
        => _luongTheoTaiKhoan.ContainsKey(accountId) || _taiKhoanDangChayTuDong.Contains(accountId);

    private void ThuThapMucFlashDenHan(
        IReadOnlyList<Account> accounts, DateTime bayGio, int toiDa,
        List<MucLichDenHan> dsChon, HashSet<long> daChonTaiKhoan)
    {
        MocNhipDaNhanChoTest?.Invoke("Flash", bayGio);
        foreach (var (acc, cf) in SapXepCongBangChoLich(accounts, LoaiChuongTrinh.FlashSale))
        {
            if (dsChon.Count >= toiDa) { return; }
            if (daChonTaiKhoan.Contains(acc.Id)) { continue; }
            lock (_stateLock)
            {
                if (TaiKhoanDangBanTrongLichLocked(acc.Id)) { continue; }
            }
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

            var ngayDich = KmLichTuDong.NgayDichFlash(bayGio);
            var thamSo = new ThamSoFlashSale(ngayDich, cf.FlashPhanTramGiam, cf.FlashSoLuongThamGia, cf.FlashCheDo);
            var hanChot = KmLichTuDong.HanChotLuotTuDong(bayGio, LoaiChuongTrinh.FlashSale);
            var boQuaShop = _tienDo.LayTapXongFlash(acc.Id, DateOnly.FromDateTime(ngayDich));
            daChonTaiKhoan.Add(acc.Id);
            dsChon.Add(new MucLichDenHan(acc, cf, LoaiChuongTrinh.FlashSale,
                ThamSoFlash: thamSo, HanChot: hanChot, BoQuaFlash: boQuaShop));
        }
    }

    private void ThuThapMucKmDenHan(
        IReadOnlyList<Account> accounts, DateTime bayGio, int toiDa,
        List<MucLichDenHan> dsChon, HashSet<long> daChonTaiKhoan)
    {
        MocNhipDaNhanChoTest?.Invoke("KM", bayGio);
        foreach (var (acc, cf) in SapXepCongBangChoLich(accounts, LoaiChuongTrinh.ChuongTrinhShop))
        {
            if (dsChon.Count >= toiDa) { return; }
            if (daChonTaiKhoan.Contains(acc.Id)) { continue; }
            lock (_stateLock)
            {
                if (TaiKhoanDangBanTrongLichLocked(acc.Id)) { continue; }
            }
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

            daChonTaiKhoan.Add(acc.Id);
            dsChon.Add(new MucLichDenHan(acc, cf, LoaiChuongTrinh.ChuongTrinhShop, ThamSoKm: thamSo));
        }
    }

    private void ThuThapMucComboDenHan(
        IReadOnlyList<Account> accounts, DateTime bayGio, int toiDa,
        List<MucLichDenHan> dsChon, HashSet<long> daChonTaiKhoan)
    {
        MocNhipDaNhanChoTest?.Invoke("Combo", bayGio);
        foreach (var (acc, cf) in SapXepCongBangChoLich(accounts, LoaiChuongTrinh.Combo))
        {
            if (dsChon.Count >= toiDa) { return; }
            if (daChonTaiKhoan.Contains(acc.Id)) { continue; }
            lock (_stateLock)
            {
                if (TaiKhoanDangBanTrongLichLocked(acc.Id)) { continue; }
            }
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

            daChonTaiKhoan.Add(acc.Id);
            dsChon.Add(new MucLichDenHan(acc, cf, LoaiChuongTrinh.Combo, ThamSoCombo: thamSo));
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

        foreach (var (acc, cf) in SapXepCongBangChoLich(_svc.GetAccounts(), LoaiChuongTrinh.FlashSale))
        {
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

            if (!ThuGiuLuotTuDong(acc.Id)) { return false; }
            var daBatDauChay = false;
            var dongHoBatDau = DateTime.MinValue;
            try
            {
                dongHoBatDau = GioHienTai();
                if (_svc.KmConfig.CapNhatMocThuTuDong(acc.Id, LoaiChuongTrinh.FlashSale, bayGio))
                {
                    _svc.OnKmConfigChanged();
                }
                daBatDauChay = true;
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
                try
                {
                    if (daBatDauChay)
                    {
                        CapNhatMocThuKhiKetThuc(acc.Id, LoaiChuongTrinh.FlashSale, bayGio, dongHoBatDau);
                    }
                }
                catch (Exception ex)
                {
                    GhiLog(acc.Email, "Lịch Flash Sale tự động: lỗi cập nhật mốc thử khi kết thúc: " + ex.Message);
                }
                finally
                {
                    NhaLuotTuDong(acc.Id);
                }
            }
        }
        return false;
    }

    internal async Task<bool> NhipLichKmAsync(DateTime bayGio)
    {
        MocNhipDaNhanChoTest?.Invoke("KM", bayGio);
        if (DangBanChoLich()) { return false; }
        DoiNgayThiDemLai(bayGio);

        foreach (var (acc, cf) in SapXepCongBangChoLich(_svc.GetAccounts(), LoaiChuongTrinh.ChuongTrinhShop))
        {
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

            if (!ThuGiuLuotTuDong(acc.Id)) { return false; }
            var daBatDauChay = false;
            var dongHoBatDau = DateTime.MinValue;
            try
            {
                dongHoBatDau = GioHienTai();
                if (_svc.KmConfig.CapNhatMocThuTuDong(acc.Id, LoaiChuongTrinh.ChuongTrinhShop, bayGio))
                {
                    _svc.OnKmConfigChanged();
                }
                daBatDauChay = true;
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
                try
                {
                    if (daBatDauChay)
                    {
                        CapNhatMocThuKhiKetThuc(acc.Id, LoaiChuongTrinh.ChuongTrinhShop, bayGio, dongHoBatDau);
                    }
                }
                catch (Exception ex)
                {
                    GhiLog(acc.Email, "Lịch KM tự động: lỗi cập nhật mốc thử khi kết thúc: " + ex.Message);
                }
                finally
                {
                    NhaLuotTuDong(acc.Id);
                }
            }
        }
        return false;
    }

    internal async Task<bool> NhipLichComboAsync(DateTime bayGio)
    {
        MocNhipDaNhanChoTest?.Invoke("Combo", bayGio);
        if (DangBanChoLich()) { return false; }
        DoiNgayThiDemLai(bayGio);

        foreach (var (acc, cf) in SapXepCongBangChoLich(_svc.GetAccounts(), LoaiChuongTrinh.Combo))
        {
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

            if (!ThuGiuLuotTuDong(acc.Id)) { return false; }
            var daBatDauChay = false;
            var dongHoBatDau = DateTime.MinValue;
            try
            {
                dongHoBatDau = GioHienTai();
                if (_svc.KmConfig.CapNhatMocThuTuDong(acc.Id, LoaiChuongTrinh.Combo, bayGio))
                {
                    _svc.OnKmConfigChanged();
                }
                daBatDauChay = true;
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
                try
                {
                    if (daBatDauChay)
                    {
                        CapNhatMocThuKhiKetThuc(acc.Id, LoaiChuongTrinh.Combo, bayGio, dongHoBatDau);
                    }
                }
                catch (Exception ex)
                {
                    GhiLog(acc.Email, "Lịch Combo tự động: lỗi cập nhật mốc thử khi kết thúc: " + ex.Message);
                }
                finally
                {
                    NhaLuotTuDong(acc.Id);
                }
            }
        }
        return false;
    }
}
