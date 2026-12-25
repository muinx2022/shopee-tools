using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing;

/// <summary>
/// Phần thực thi KM của Shop, Combo Khuyến Mãi, Flash Sale và Dò DOM chẩn đoán trên <see cref="MarketingHost"/>.
/// </summary>
public sealed partial class MarketingHost
{
    public const string TenViecKm = "KM của Shop";
    public const string TenViecCombo = "Combo Khuyến Mãi";
    public const string TenViecFlash = "Flash Sale";

    /// <summary>CHỖ NỐI TEST: mở form KM modal (production là <see cref="MarketingDialogService.ShowKm"/>).</summary>
    internal Func<KmDialogViewModel, bool> MoHopThoaiKm { get; set; } = MarketingDialogService.ShowKm;

    /// <summary>CHỖ NỐI TEST: thân chạy KM trên phiên cầu nối.</summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ThamSoKm, DateTime?, IReadOnlySet<string>?, CancellationToken, Task<KetQuaKm>> ThanChayKm { get; set; }
        = (phien, login, thamSo, hanChot, boQuaShop, ct)
            => phien.ChayKmMoiShopAsync(login, thamSo, hanChot, ct, phaiNhuongSauShop: null, boQuaShop: boQuaShop);

    /// <summary>CHỖ NỐI TEST: thân chạy Combo trên phiên cầu nối.</summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ThamSoCombo, DateTime?, IReadOnlySet<string>?, CancellationToken, Task<KetQuaKm>> ThanChayCombo { get; set; }
        = (phien, login, thamSo, hanChot, boQuaShop, ct)
            => phien.ChayComboMoiShopAsync(login, thamSo, hanChot, ct, phaiNhuongSauShop: null, boQuaShop: boQuaShop);

    /// <summary>CHỖ NỐI TEST: thân chạy Flash Sale trên phiên cầu nối (null = gọi đường mặc định có tiến độ Theo SKU).</summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ThamSoFlashSale, DateTime?, IReadOnlySet<string>?, CancellationToken, Task<KetQuaKm>>? ThanChayFlash { get; set; }

    /// <summary>CHỖ NỐI TEST: thân Dò DOM KM.</summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, int, CancellationToken, Task<KetQuaDoDomKm>> ThanDoDomKm { get; set; }
        = (phien, login, viTri, ct) => phien.DoDomKmAsync(login, ct, viTri);

    /// <summary>CHỖ NỐI TEST: thân Dò DOM Flash Sale.</summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, int, CancellationToken, Task<KetQuaDoDomFlash>> ThanDoDomFlash { get; set; }
        = (phien, login, viTri, ct) => phien.DoDomFlashSaleAsync(login, ct, viTri);

    /// <summary>Gói Combo lượt bấm tay vừa gửi đi (chỉ để test đo bằng tham chiếu).</summary>
    internal ThamSoCombo? GoiComboBamTayVuaGui { get; private set; }

    /// <summary>Gói Flash lượt bấm tay vừa gửi đi (chỉ để test đo bằng tham chiếu).</summary>
    internal ThamSoFlashSale? GoiFlashBamTayVuaGui { get; private set; }

    private int _viTriShopKm;
    private int _viTriShopFlash;

    /// <summary>Dựng ViewModel form "KM của Shop" cho tài khoản chỉ định.</summary>
    public KmDialogViewModel DungFormKm(long accountId, string email, int soShop)
    {
        var cauHinh = _svc.KmConfig.Get(accountId);
        var mayNay = _svc.MayNay() ?? "";
        return new KmDialogViewModel(accountId, email, soShop, cauHinh, mayNay, _svc.TraTenMay);
    }

    /// <summary>
    /// Mở form "KM của Shop" cho tài khoản <paramref name="accountId"/> → lưu cấu hình nếu hợp lệ → nếu người dùng
    /// bấm chạy (KM / Combo / Flash Sale / Dò DOM) thì thực thi ngay trên làn Marketing.
    /// </summary>
    public async Task<KetCucMarketing?> MoFormKmAsync(long accountId)
    {
        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            const string cau = "Tài khoản không còn trong danh sách.";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.KhongCoTaiKhoan, cau);
        }
        var email = acc.Email;

        if (VaoThangBanHang.CauChanTinhNang(acc.KieuDangNhap, "KM / Combo / Flash Sale") is { } cauChan)
        {
            GhiLog(email, cauChan);
            DatTrangThai(cauChan);
            return new KetCucMarketing(KieuKetCucMarketing.BiChanTinhNang, cauChan);
        }

        var soShop = _svc.Results.GetShops(accountId).Count;
        var vm = DungFormKm(accountId, email, soShop);
        var mayNay = vm.MayNay;
        var daBamChay = MoHopThoaiKm(vm);

        if (vm.CauHinhHopLe)
        {
            var tuoi = _svc.KmConfig.Get(accountId);
            var luuBan = KmDialogViewModel.BanLuuSauForm(
                tuoi, vm.BanNap, vm.LayCauHinh(), mayNay, GioHienTai(), vm.DaBamNhanChuTri);
            if (luuBan is not null)
            {
                _svc.KmConfig.Save(luuBan);
                var batTuDong = luuBan.TuDong || luuBan.ComboBat || luuBan.FlashBat;
                if (batTuDong)
                {
                    _svc.SaveSelection(new MarketingChonChay(
                        accountId, luuBan.TuDong, luuBan.ComboBat, luuBan.FlashBat, LichTuDong: true));
                }
                else
                {
                    var curSel = _svc.GetSelection(accountId);
                    _svc.SaveSelection(curSel with { LichTuDong = false });
                }
                _svc.OnKmConfigChanged();
                try { KmConfigChanged?.Invoke(accountId); } catch { /* bỏ qua */ }
            }

            if (KmDialogViewModel.CauCanhBaoSauForm(vm.BanNap, tuoi, luuBan is not null) is string canhBao)
            {
                GhiLog(email, canhBao);
            }
        }

        if (!daBamChay)
        {
            return null;
        }

        if (vm.YeuCauDoDom is LoaiDoDomMarketing loaiDo)
        {
            return loaiDo == LoaiDoDomMarketing.Km
                ? await DoDomKmAsync(accountId)
                : await DoDomFlashAsync(accountId);
        }

        if (vm.TongKet is null || vm.VongYeuCauChay is not LoaiChuongTrinh vong)
        {
            return null;
        }

        GhiLog(email, vm.TongKet);
        DatTrangThai(vm.TongKet);

        if (vong == LoaiChuongTrinh.Combo)
        {
            if (vm.ThamSoComboDaKiem is not ThamSoCombo thamSoCombo)
            {
                const string err = "Combo Khuyến Mãi: KHÔNG chạy — thông số của lượt vừa kiểm không còn. Mở lại form rồi bấm lại.";
                GhiLog(email, err);
                return new KetCucMarketing(KieuKetCucMarketing.Loi, err);
            }
            GoiComboBamTayVuaGui = thamSoCombo;
            return await ChayComboAsync(accountId, email, thamSoCombo, hanChot: null);
        }

        if (vong == LoaiChuongTrinh.FlashSale)
        {
            if (vm.ThamSoFlashDaKiem is not ThamSoFlashSale thamSoFlash)
            {
                const string err = "Flash Sale: KHÔNG chạy — thông số của lượt vừa kiểm không còn. Mở lại form rồi bấm lại.";
                GhiLog(email, err);
                return new KetCucMarketing(KieuKetCucMarketing.Loi, err);
            }
            GoiFlashBamTayVuaGui = thamSoFlash;
            var hanFlash = KmLichTuDong.HanChotLuotTuDong(GioHienTai(), LoaiChuongTrinh.FlashSale);
            return await ChayFlashSaleAsync(accountId, email, thamSoFlash, hanFlash, boQuaShop: null);
        }

        return await ChayKmAsync(accountId, email, vm.DungThamSoKm(), hanChot: null);
    }

    /// <summary>
    /// Chạy tuần tự các chương trình đã tick cho <paramref name="accountId"/> theo thứ tự ưu tiên
    /// <b>Flash Sale → KM của Shop → Combo Khuyến Mãi</b>. Kiểm tra toàn bộ thông số trước khi mở Brave;
    /// bấm <see cref="Dung"/> sẽ dừng ngay và không chạy mục kế tiếp.
    /// </summary>
    public async Task<KetCucMarketing> ChayDaChonAsync(
        long accountId, bool chonKm, bool chonCombo, bool chonFlash)
    {
        if (!chonKm && !chonCombo && !chonFlash)
        {
            const string cau = "Chưa tick chương trình nào (KM của Shop, Combo Khuyến Mãi, hoặc Flash Sale).";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.Loi, cau);
        }

        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            const string cau = "Tài khoản không còn trong danh sách.";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.KhongCoTaiKhoan, cau);
        }
        var email = acc.Email;

        if (VaoThangBanHang.CauChanTinhNang(acc.KieuDangNhap, "KM / Combo / Flash Sale") is { } cauChan)
        {
            GhiLog(email, cauChan);
            DatTrangThai(cauChan);
            return new KetCucMarketing(KieuKetCucMarketing.BiChanTinhNang, cauChan);
        }

        string? viecBanTruoc;
        lock (_stateLock) { viecBanTruoc = LayViecDangBanLocked(); }
        if (viecBanTruoc is not null)
        {
            var cau = $"Marketing đang chạy {viecBanTruoc} — đợi xong hoặc bấm Dừng.";
            GhiLog(email, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.DangBan, viecBanTruoc);
        }

        if (_svc.TaiKhoanDangBanBenProductMan(accountId))
        {
            var cau = $"Tài khoản {email} đang mở/chạy trên Product Man (cửa sổ list shop) — đóng bên Product Man hoặc chọn tài khoản khác để tránh xung đột trên Shopee.";
            GhiLog(email, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.BanBenProductMan, cau);
        }

        var loiThamSo = KiemTraThamSoCacMucDaChon(accountId, chonKm, chonCombo, chonFlash, GioHienTai());
        if (loiThamSo is not null)
        {
            GhiLog(email, loiThamSo);
            DatTrangThai(loiThamSo);
            return new KetCucMarketing(KieuKetCucMarketing.Loi, loiThamSo);
        }

        var thuTu = XepThuTuMucDaChon(chonKm, chonCombo, chonFlash);

        var ctsChuoi = new CancellationTokenSource();
        var tcsChuoi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? viecDangBan = null;
        var daGiu = false;
        lock (_stateLock)
        {
            viecDangBan = LayViecDangBanLocked();
            if (viecDangBan is null)
            {
                _dangChayChuoiTay = true;
                _ctsChuoiTay = ctsChuoi;
                _taiKhoanDangChayDon = accountId;
                _tacVuChuoiTay.Add(tcsChuoi.Task);
                daGiu = true;
            }
        }
        if (!daGiu)
        {
            ctsChuoi.Dispose();
            var cau = $"Marketing đang chạy {viecDangBan} — đợi xong hoặc bấm Dừng.";
            GhiLog(email, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.DangBan, viecDangBan);
        }
        BaoCuaSoDoi();

        try
        {
            return await ChayChuoiMucCuaMotTaiKhoanAsync(accountId, email, thuTu, ctsChuoi.Token);
        }
        finally
        {
            bool shouldClean;
            lock (_stateLock)
            {
                _dangChayChuoiTay = false;
                if (ReferenceEquals(_ctsChuoiTay, ctsChuoi)) { _ctsChuoiTay = null; }
                _taiKhoanDangChayDon = null;
                shouldClean = !ConLuongHoacCuaSoCuaLanMarketingLocked();
            }
            try { ctsChuoi.Dispose(); } catch { /* bỏ qua */ }
            if (shouldClean) { DonTamNenSau(); }
            BaoCuaSoDoi();
            try { TaiKhoanXong?.Invoke(accountId); } catch { /* bỏ qua */ }
            lock (_stateLock) { _tacVuChuoiTay.Remove(tcsChuoi.Task); }
            tcsChuoi.TrySetResult();
        }
    }

    /// <summary>
    /// Chạy lần lượt nhiều Subaccount theo đúng thứ tự <paramref name="accountIds"/>, dùng cấu hình KM / Combo /
    /// Flash Sale và danh sách chương trình đã tick riêng của từng tài khoản. Bỏ qua tài khoản không còn tồn tại,
    /// bị chặn tính năng, chưa tick chương trình nào, đang bận Product Man, lỗi cấu hình hoặc lỗi khi chạy để tiếp
    /// tục sang tài khoản kế tiếp; bấm <see cref="Dung"/> sẽ dừng ngay toàn bộ hàng đợi.
    /// </summary>
    public async Task<KetCucMarketing> ChayNhieuTaiKhoanAsync(IReadOnlyList<long> accountIds)
    {
        var dsId = (accountIds ?? throw new ArgumentNullException(nameof(accountIds))).Distinct().ToList();
        if (dsId.Count == 0)
        {
            const string cau = "Chưa chọn Subaccount nào để chạy.";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.Loi, cau);
        }

        string? viecBanTruoc;
        lock (_stateLock) { viecBanTruoc = LayViecDangBanLocked(); }
        if (viecBanTruoc is not null)
        {
            var cau = $"Marketing đang chạy {viecBanTruoc} — đợi xong hoặc bấm Dừng.";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.DangBan, viecBanTruoc);
        }

        var coTaiKhoanTonTai = false;
        var coMucNao = false;
        foreach (var id in dsId)
        {
            var accCheck = _svc.GetAccount(id);
            if (accCheck is null) { continue; }
            coTaiKhoanTonTai = true;
            var selCheck = _svc.GetSelection(id);
            if (selCheck.ChonKm || selCheck.ChonCombo || selCheck.ChonFlash)
            {
                coMucNao = true;
                break;
            }
        }
        if (!coTaiKhoanTonTai)
        {
            const string cau = "Các Subaccount đã chọn không còn trong danh sách.";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.Loi, cau);
        }
        if (!coMucNao)
        {
            const string cau = "Các Subaccount đã chọn đều chưa tick chương trình nào (KM của Shop, Combo Khuyến Mãi, hoặc Flash Sale).";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.Loi, cau);
        }

        var soLuong = Math.Clamp(SoLuongSongSong, 1, Math.Min(MarketingAccountStore.SoLuongSongSongToiDa, dsId.Count));

        var ctsChuoi = new CancellationTokenSource();
        var tcsChuoi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? viecDangBan = null;
        var daGiu = false;
        lock (_stateLock)
        {
            viecDangBan = LayViecDangBanLocked();
            if (viecDangBan is null)
            {
                _dangChayChuoiTay = true;
                _ctsChuoiTay = ctsChuoi;
                _taiKhoanDangChayDon = null;
                _tacVuChuoiTay.Add(tcsChuoi.Task);
                daGiu = true;
            }
        }
        if (!daGiu)
        {
            ctsChuoi.Dispose();
            var cau = $"Marketing đang chạy {viecDangBan} — đợi xong hoặc bấm Dừng.";
            GhiLog(null, cau);
            DatTrangThai(cau);
            return new KetCucMarketing(KieuKetCucMarketing.DangBan, viecDangBan);
        }
        BaoCuaSoDoi();

        var soHoanTat = 0;
        var soBoQua = 0;
        var soLoi = 0;
        var choPhatXongSauFinally = new List<long>();
        var dsEmailLo = dsId
            .Select(id => _svc.GetAccount(id)?.Email)
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        try
        {
            try
            {
                if (soLuong <= 1)
                {
                    GhiLogLo(dsEmailLo, $"Bắt đầu chạy lần lượt {dsId.Count} Subaccount.");

                    for (var i = 0; i < dsId.Count; i++)
                    {
                        var accountId = dsId[i];
                        var mocLo = $"[{i + 1}/{dsId.Count}]";
                        if (ctsChuoi.IsCancellationRequested)
                        {
                            var cauHuy = $"{mocLo} Đã dừng chuỗi chạy nhiều Subaccount (hoàn tất {soHoanTat}, bỏ qua {soBoQua}, lỗi {soLoi}).";
                            GhiLogLo(dsEmailLo, cauHuy);
                            DatTrangThai(cauHuy);
                            return new KetCucMarketing(KieuKetCucMarketing.BiHuy, cauHuy, DungChuoi: true);
                        }

                        var acc = _svc.GetAccount(accountId);
                        if (acc is null)
                        {
                            soBoQua++;
                            var cauBoQua = $"{mocLo} Bỏ qua tài khoản #{accountId}: không còn trong danh sách.";
                            GhiLog(null, cauBoQua);
                            DatTrangThai(cauBoQua);
                            continue;
                        }

                        var sel = _svc.GetSelection(accountId);
                        if (VaoThangBanHang.CauChanTinhNang(acc.KieuDangNhap, "KM / Combo / Flash Sale") is { } cauChan)
                        {
                            soBoQua++;
                            var cauBoQua = $"{mocLo} Bỏ qua: {cauChan}";
                            GhiLog(acc.Email, cauBoQua);
                            DatTrangThai(cauBoQua);
                            continue;
                        }

                        if (!sel.ChonKm && !sel.ChonCombo && !sel.ChonFlash)
                        {
                            soBoQua++;
                            var cauBoQua = $"{mocLo} Bỏ qua: chưa tick chương trình nào (KM / Combo / Flash Sale).";
                            GhiLog(acc.Email, cauBoQua);
                            DatTrangThai(cauBoQua);
                            continue;
                        }

                        if (_svc.TaiKhoanDangBanBenProductMan(accountId))
                        {
                            soBoQua++;
                            var cauBoQua = $"{mocLo} Bỏ qua: tài khoản đang mở/chạy bên Product Man.";
                            GhiLog(acc.Email, cauBoQua);
                            DatTrangThai(cauBoQua);
                            continue;
                        }

                        var loiThamSo = KiemTraThamSoCacMucDaChon(accountId, sel.ChonKm, sel.ChonCombo, sel.ChonFlash, GioHienTai());
                        if (loiThamSo is not null)
                        {
                            soLoi++;
                            var cauLoi = $"{mocLo} Bỏ qua do lỗi cấu hình: {loiThamSo}";
                            GhiLog(acc.Email, cauLoi);
                            DatTrangThai(cauLoi);
                            continue;
                        }

                        var thuTu = XepThuTuMucDaChon(sel.ChonKm, sel.ChonCombo, sel.ChonFlash);
                        KetCucMarketing? kqAcc = null;
                        try
                        {
                            kqAcc = await ChayChuoiMucCuaMotTaiKhoanAsync(accountId, acc.Email, thuTu, ctsChuoi.Token, mocLo + " ");
                        }
                        finally
                        {
                            BaoCuaSoDoi();

                            var hoanPhatSauFinally = i == dsId.Count - 1
                                || ctsChuoi.IsCancellationRequested
                                || kqAcc is null;
                            if (hoanPhatSauFinally)
                            {
                                choPhatXongSauFinally.Add(accountId);
                            }
                            else
                            {
                                try { TaiKhoanXong?.Invoke(accountId); } catch { /* bỏ qua */ }
                            }
                        }

                        if (ctsChuoi.IsCancellationRequested)
                        {
                            var cauHuy = $"{mocLo} Đã dừng chuỗi chạy nhiều Subaccount (hoàn tất {soHoanTat}, bỏ qua {soBoQua}, lỗi {soLoi}).";
                            GhiLogLo(dsEmailLo, cauHuy);
                            DatTrangThai(cauHuy);
                            return new KetCucMarketing(KieuKetCucMarketing.BiHuy, cauHuy, DungChuoi: true);
                        }

                        if (kqAcc is null || kqAcc.Kieu == KieuKetCucMarketing.BiHuy)
                        {
                            soLoi++;
                            var cauDongRieng = $"{mocLo} Tài khoản đã bị dừng/đóng riêng — chuyển sang tài khoản kế tiếp.";
                            GhiLog(acc.Email, cauDongRieng);
                            DatTrangThai(cauDongRieng);
                            continue;
                        }

                        if (kqAcc.Kieu != KieuKetCucMarketing.HoanTat || kqAcc.DungChuoi)
                        {
                            soLoi++;
                            var cauLoi = $"{mocLo} Dừng tài khoản này — chuyển sang tài khoản kế tiếp. Lý do: {kqAcc.ThongDiep}";
                            GhiLog(acc.Email, cauLoi);
                            DatTrangThai(cauLoi);
                            continue;
                        }

                        soHoanTat++;
                    }

                    var ketTuanTu = $"Chạy {dsId.Count} Subaccount kết thúc (hoàn tất {soHoanTat}, bỏ qua {soBoQua}, lỗi {soLoi}).";
                    GhiLogLo(dsEmailLo, ketTuanTu);
                    DatTrangThai(ketTuanTu);
                    return soHoanTat > 0
                        ? new KetCucMarketing(KieuKetCucMarketing.HoanTat, ketTuanTu)
                        : new KetCucMarketing(KieuKetCucMarketing.Loi, ketTuanTu);
                }

                // ── Nhánh chạy song song (soLuong >= 2) ──
                GhiLogLo(dsEmailLo, $"Bắt đầu chạy song song {dsId.Count} Subaccount (tối đa {soLuong} luồng).");
                var queue = new ConcurrentQueue<(int Index, long AccountId)>();
                for (var i = 0; i < dsId.Count; i++)
                {
                    queue.Enqueue((i, dsId[i]));
                }

                var batchLock = new object();
                var mocChoPhepMoKeTiep = DateTime.UtcNow;
                var soDangChayThuc = 0;
                var workers = new Task[soLuong];
                for (var w = 0; w < soLuong; w++)
                {
                    var workerIndex = w;
                    var slot = workerIndex + 1;
                    var lan = LanCauNoi.MarketingWorker(slot);
                    workers[workerIndex] = Task.Run(async () =>
                    {
                        lock (_stateLock) { _slotDangDung.Add(slot); }
                        try
                        {
                            while (!ctsChuoi.IsCancellationRequested && queue.TryDequeue(out var item))
                            {
                                var accountId = item.AccountId;
                                var mocLo = $"[{item.Index + 1}/{dsId.Count}] [Luồng {slot}]";
                                var acc = _svc.GetAccount(accountId);
                                if (acc is null)
                                {
                                    Interlocked.Increment(ref soBoQua);
                                    var cauBoQua = $"{mocLo} Bỏ qua tài khoản #{accountId}: không còn trong danh sách.";
                                    GhiLog(null, cauBoQua);
                                    DatTrangThai(cauBoQua);
                                    continue;
                                }

                                var sel = _svc.GetSelection(accountId);
                                if (VaoThangBanHang.CauChanTinhNang(acc.KieuDangNhap, "KM / Combo / Flash Sale") is { } cauChan)
                                {
                                    Interlocked.Increment(ref soBoQua);
                                    var cauBoQua = $"{mocLo} Bỏ qua: {cauChan}";
                                    GhiLog(acc.Email, cauBoQua);
                                    DatTrangThai(cauBoQua);
                                    continue;
                                }

                                if (!sel.ChonKm && !sel.ChonCombo && !sel.ChonFlash)
                                {
                                    Interlocked.Increment(ref soBoQua);
                                    var cauBoQua = $"{mocLo} Bỏ qua: chưa tick chương trình nào (KM / Combo / Flash Sale).";
                                    GhiLog(acc.Email, cauBoQua);
                                    DatTrangThai(cauBoQua);
                                    continue;
                                }

                                if (_svc.TaiKhoanDangBanBenProductMan(accountId))
                                {
                                    Interlocked.Increment(ref soBoQua);
                                    var cauBoQua = $"{mocLo} Bỏ qua: tài khoản đang mở/chạy bên Product Man.";
                                    GhiLog(acc.Email, cauBoQua);
                                    DatTrangThai(cauBoQua);
                                    continue;
                                }

                                var loiThamSo = KiemTraThamSoCacMucDaChon(accountId, sel.ChonKm, sel.ChonCombo, sel.ChonFlash, GioHienTai());
                                if (loiThamSo is not null)
                                {
                                    Interlocked.Increment(ref soLoi);
                                    var cauLoi = $"{mocLo} Bỏ qua do lỗi cấu hình: {loiThamSo}";
                                    GhiLog(acc.Email, cauLoi);
                                    DatTrangThai(cauLoi);
                                    continue;
                                }

                                using var ctsTaiKhoan = CancellationTokenSource.CreateLinkedTokenSource(ctsChuoi.Token);
                                lock (_stateLock) { _ctsChuoiTheoTaiKhoan[accountId] = ctsTaiKhoan; }
                                BaoCuaSoDoi();
                                KetCucMarketing? kqAcc = null;
                                var daTangDangChay = false;
                                var canPhatXongKhiChuaChay = false;
                                var daVaoChay = false;
                                try
                                {
                                    var gianKhoiDong = GianKhoiDongSongSong;
                                    if (gianKhoiDong > TimeSpan.Zero)
                                    {
                                        TimeSpan choKhoiDong;
                                        DateTime reservedEnd;
                                        lock (batchLock)
                                        {
                                            var nowUtc = DateTime.UtcNow;
                                            if (nowUtc >= mocChoPhepMoKeTiep)
                                            {
                                                choKhoiDong = TimeSpan.Zero;
                                                reservedEnd = nowUtc + gianKhoiDong;
                                                mocChoPhepMoKeTiep = reservedEnd;
                                            }
                                            else
                                            {
                                                choKhoiDong = mocChoPhepMoKeTiep - nowUtc;
                                                reservedEnd = mocChoPhepMoKeTiep + gianKhoiDong;
                                                mocChoPhepMoKeTiep = reservedEnd;
                                            }
                                        }

                                        void RollbackReservedSlotNeuConCuoi()
                                        {
                                            lock (batchLock)
                                            {
                                                if (mocChoPhepMoKeTiep == reservedEnd)
                                                {
                                                    mocChoPhepMoKeTiep -= gianKhoiDong;
                                                }
                                            }
                                        }

                                        if (choKhoiDong > TimeSpan.Zero)
                                        {
                                            try
                                            {
                                                await Task.Delay(choKhoiDong, ctsTaiKhoan.Token);
                                            }
                                            catch (OperationCanceledException)
                                            {
                                                RollbackReservedSlotNeuConCuoi();
                                                if (ctsChuoi.IsCancellationRequested)
                                                {
                                                    return;
                                                }
                                                Interlocked.Increment(ref soLoi);
                                                var cauDongRieng = $"{mocLo} Tài khoản đã bị dừng/đóng riêng — chuyển sang tài khoản kế tiếp.";
                                                GhiLog(acc.Email, cauDongRieng);
                                                DatTrangThai(cauDongRieng);
                                                canPhatXongKhiChuaChay = true;
                                                continue;
                                            }

                                            if (ctsChuoi.IsCancellationRequested)
                                            {
                                                RollbackReservedSlotNeuConCuoi();
                                                return;
                                            }

                                            if (ctsTaiKhoan.IsCancellationRequested)
                                            {
                                                RollbackReservedSlotNeuConCuoi();
                                                Interlocked.Increment(ref soLoi);
                                                var cauDongRieng = $"{mocLo} Tài khoản đã bị dừng/đóng riêng — chuyển sang tài khoản kế tiếp.";
                                                GhiLog(acc.Email, cauDongRieng);
                                                DatTrangThai(cauDongRieng);
                                                canPhatXongKhiChuaChay = true;
                                                continue;
                                            }

                                            var accSauCho = _svc.GetAccount(accountId);
                                            if (accSauCho is null)
                                            {
                                                RollbackReservedSlotNeuConCuoi();
                                                Interlocked.Increment(ref soBoQua);
                                                var cauBoQua = $"{mocLo} Bỏ qua tài khoản #{accountId}: không còn trong danh sách.";
                                                GhiLog(null, cauBoQua);
                                                DatTrangThai(cauBoQua);
                                                continue;
                                            }
                                            acc = accSauCho;
                                            if (VaoThangBanHang.CauChanTinhNang(acc.KieuDangNhap, "KM / Combo / Flash Sale") is { } cauChanSau)
                                            {
                                                RollbackReservedSlotNeuConCuoi();
                                                Interlocked.Increment(ref soBoQua);
                                                var cauBoQua = $"{mocLo} Bỏ qua: {cauChanSau}";
                                                GhiLog(acc.Email, cauBoQua);
                                                DatTrangThai(cauBoQua);
                                                continue;
                                            }
                                            sel = _svc.GetSelection(accountId);
                                            if (!sel.ChonKm && !sel.ChonCombo && !sel.ChonFlash)
                                            {
                                                RollbackReservedSlotNeuConCuoi();
                                                Interlocked.Increment(ref soBoQua);
                                                var cauBoQua = $"{mocLo} Bỏ qua: chưa tick chương trình nào (KM / Combo / Flash Sale).";
                                                GhiLog(acc.Email, cauBoQua);
                                                DatTrangThai(cauBoQua);
                                                continue;
                                            }
                                            if (_svc.TaiKhoanDangBanBenProductMan(accountId))
                                            {
                                                RollbackReservedSlotNeuConCuoi();
                                                Interlocked.Increment(ref soBoQua);
                                                var cauBoQua = $"{mocLo} Bỏ qua: tài khoản đang mở/chạy bên Product Man.";
                                                GhiLog(acc.Email, cauBoQua);
                                                DatTrangThai(cauBoQua);
                                                continue;
                                            }
                                            var loiThamSoSau = KiemTraThamSoCacMucDaChon(accountId, sel.ChonKm, sel.ChonCombo, sel.ChonFlash, GioHienTai());
                                            if (loiThamSoSau is not null)
                                            {
                                                RollbackReservedSlotNeuConCuoi();
                                                Interlocked.Increment(ref soLoi);
                                                var cauLoi = $"{mocLo} Bỏ qua do lỗi cấu hình: {loiThamSoSau}";
                                                GhiLog(acc.Email, cauLoi);
                                                DatTrangThai(cauLoi);
                                                continue;
                                            }
                                        }
                                    }

                                    if (ctsTaiKhoan.IsCancellationRequested)
                                    {
                                        if (ctsChuoi.IsCancellationRequested) { return; }
                                        Interlocked.Increment(ref soLoi);
                                        var cauDongRieng = $"{mocLo} Tài khoản đã bị dừng/đóng riêng — chuyển sang tài khoản kế tiếp.";
                                        GhiLog(acc.Email, cauDongRieng);
                                        DatTrangThai(cauDongRieng);
                                        canPhatXongKhiChuaChay = true;
                                        continue;
                                    }

                                    var thuTu = XepThuTuMucDaChon(sel.ChonKm, sel.ChonCombo, sel.ChonFlash);
                                    lock (batchLock) { soDangChayThuc++; daTangDangChay = true; }
                                    daVaoChay = true;
                                    kqAcc = await ChayChuoiMucCuaMotTaiKhoanAsync(
                                        accountId, acc.Email, thuTu, ctsChuoi.Token, mocLo + " ", lan: lan, slot: slot,
                                        ctsTaiKhoanDaGiu: ctsTaiKhoan);
                                }
                                finally
                                {
                                    lock (_stateLock)
                                    {
                                        if (_ctsChuoiTheoTaiKhoan.TryGetValue(accountId, out var cur) && ReferenceEquals(cur, ctsTaiKhoan))
                                        {
                                            _ctsChuoiTheoTaiKhoan.Remove(accountId);
                                        }
                                    }
                                    BaoCuaSoDoi();
                                    if (daTangDangChay)
                                    {
                                        var hoanPhatSauFinally = false;
                                        lock (batchLock)
                                        {
                                            soDangChayThuc--;
                                            if (ctsChuoi.IsCancellationRequested || (soDangChayThuc == 0 && queue.IsEmpty))
                                            {
                                                choPhatXongSauFinally.Add(accountId);
                                                hoanPhatSauFinally = true;
                                            }
                                        }
                                        if (!hoanPhatSauFinally)
                                        {
                                            try { TaiKhoanXong?.Invoke(accountId); } catch { /* bỏ qua */ }
                                        }
                                    }
                                    else if (canPhatXongKhiChuaChay)
                                    {
                                        var hoanPhatSauFinally = false;
                                        lock (batchLock)
                                        {
                                            if (ctsChuoi.IsCancellationRequested || (soDangChayThuc == 0 && queue.IsEmpty))
                                            {
                                                choPhatXongSauFinally.Add(accountId);
                                                hoanPhatSauFinally = true;
                                            }
                                        }
                                        if (!hoanPhatSauFinally)
                                        {
                                            try { TaiKhoanXong?.Invoke(accountId); } catch { /* bỏ qua */ }
                                        }
                                    }
                                }

                                if (!daVaoChay) { continue; }

                                if (ctsChuoi.IsCancellationRequested)
                                {
                                    var cauHuy = $"{mocLo} Đã dừng chuỗi chạy song song.";
                                    GhiLog(acc.Email, cauHuy);
                                    DatTrangThai(cauHuy);
                                    return;
                                }

                                if (kqAcc is null || kqAcc.Kieu == KieuKetCucMarketing.BiHuy)
                                {
                                    Interlocked.Increment(ref soLoi);
                                    var cauDongRieng = $"{mocLo} Tài khoản đã bị dừng/đóng riêng — chuyển sang tài khoản kế tiếp.";
                                    GhiLog(acc.Email, cauDongRieng);
                                    DatTrangThai(cauDongRieng);
                                    continue;
                                }

                                if (kqAcc.Kieu != KieuKetCucMarketing.HoanTat || kqAcc.DungChuoi)
                                {
                                    Interlocked.Increment(ref soLoi);
                                    var cauLoi = $"{mocLo} Dừng tài khoản này — chuyển sang tài khoản kế tiếp. Lý do: {kqAcc.ThongDiep}";
                                    GhiLog(acc.Email, cauLoi);
                                    DatTrangThai(cauLoi);
                                    continue;
                                }

                                Interlocked.Increment(ref soHoanTat);
                            }
                        }
                        finally
                        {
                            lock (_stateLock) { _slotDangDung.Remove(slot); }
                        }
                    });
                }

                await Task.WhenAll(workers);

                if (ctsChuoi.IsCancellationRequested)
                {
                    var cauHuy = $"Đã dừng chạy song song {dsId.Count} Subaccount (tối đa {soLuong} song song; hoàn tất {soHoanTat}, bỏ qua {soBoQua}, lỗi {soLoi}).";
                    GhiLogLo(dsEmailLo, cauHuy);
                    DatTrangThai(cauHuy);
                    return new KetCucMarketing(KieuKetCucMarketing.BiHuy, cauHuy, DungChuoi: true);
                }

                var ket = $"Chạy {dsId.Count} Subaccount kết thúc (tối đa {soLuong} song song; hoàn tất {soHoanTat}, bỏ qua {soBoQua}, lỗi {soLoi}).";
                GhiLogLo(dsEmailLo, ket);
                DatTrangThai(ket);
                return soHoanTat > 0
                    ? new KetCucMarketing(KieuKetCucMarketing.HoanTat, ket)
                    : new KetCucMarketing(KieuKetCucMarketing.Loi, ket);
            }
            finally
            {
                bool shouldClean;
                lock (_stateLock)
                {
                    _dangChayChuoiTay = false;
                    if (ReferenceEquals(_ctsChuoiTay, ctsChuoi)) { _ctsChuoiTay = null; }
                    _taiKhoanDangChayDon = null;
                    shouldClean = !ConLuongHoacCuaSoCuaLanMarketingLocked();
                }
                try { ctsChuoi.Dispose(); } catch { /* bỏ qua */ }
                if (shouldClean) { DonTamNenSau(); }
                BaoCuaSoDoi();
            }
        }
        finally
        {
            foreach (var idCuoi in choPhatXongSauFinally)
            {
                try { TaiKhoanXong?.Invoke(idCuoi); } catch { /* bỏ qua */ }
            }
            lock (_stateLock) { _tacVuChuoiTay.Remove(tcsChuoi.Task); }
            tcsChuoi.TrySetResult();
        }
    }

    private string? LayViecDangBanLocked()
        => (_luongTheoTaiKhoan.Count > 0 || _dangChayChuoiTay || _ctsTuDongTheoTaiKhoan.Count > 0 || _ctsChuoiTheoTaiKhoan.Count > 0)
            ? (LayTenViecLocked() ?? (_ctsTuDongTheoTaiKhoan.Count > 0 ? "lịch tự động" : "chuỗi chạy tay"))
            : null;

    private static List<LoaiChuongTrinh> XepThuTuMucDaChon(bool chonKm, bool chonCombo, bool chonFlash)
    {
        var thuTu = new List<LoaiChuongTrinh>(3);
        if (chonFlash) { thuTu.Add(LoaiChuongTrinh.FlashSale); }
        if (chonKm) { thuTu.Add(LoaiChuongTrinh.ChuongTrinhShop); }
        if (chonCombo) { thuTu.Add(LoaiChuongTrinh.Combo); }
        return thuTu;
    }

    private string? KiemTraThamSoCacMucDaChon(
        long accountId, bool chonKm, bool chonCombo, bool chonFlash, DateTime bayGio)
    {
        var cf = _svc.KmConfig.Get(accountId);
        var soShop = _svc.Results.GetShops(accountId).Count;

        if (chonFlash)
        {
            var loiFlash = KmDialogViewModel.KiemTraFormFlash(cf.FlashPhanTramGiam, cf.FlashSoLuongThamGia, cf.FlashCheDo);
            if (loiFlash is not null) { return loiFlash; }
        }
        if (chonKm)
        {
            var tsKm = DungThamSoKm(cf, bayGio);
            var loiKm = KmDialogViewModel.KiemTraForm(tsKm.Ten, tsKm.Gio, tsKm.PhanTram, cf.TuDong, cf.SoNgay)
                        ?? KmDialogViewModel.KiemTraMocTuongLai(tsKm.NgayBatDau, tsKm.Gio, bayGio, soShop);
            if (loiKm is not null) { return loiKm; }
        }
        if (chonCombo)
        {
            var tsCombo = DungThamSoCombo(cf, bayGio);
            var loiCombo = KmDialogViewModel.KiemTraFormCombo(
                               tsCombo.Ten, tsCombo.Gio, tsCombo.Loai, tsCombo.MuaSl, tsCombo.Giam, tsCombo.GioiHan)
                           ?? KmDialogViewModel.KiemTraMocTuongLai(
                               tsCombo.NgayBatDau, tsCombo.Gio, bayGio,
                               KmLichTuDong.SoShopSeChay(soShop, LoaiChuongTrinh.Combo));
            if (loiCombo is not null) { return loiCombo; }
        }
        return null;
    }

    private async Task<KetCucMarketing> ChayChuoiMucCuaMotTaiKhoanAsync(
        long accountId,
        string email,
        IReadOnlyList<LoaiChuongTrinh> thuTu,
        CancellationToken ctChuoi,
        string? tienToLo = null,
        LanCauNoi? lan = null,
        int slot = 0,
        CancellationTokenSource? ctsTaiKhoanDaGiu = null)
    {
        var tuQuanLyCts = ctsTaiKhoanDaGiu is null;
        var ctsTaiKhoan = ctsTaiKhoanDaGiu ?? CancellationTokenSource.CreateLinkedTokenSource(ctChuoi);
        if (tuQuanLyCts)
        {
            lock (_stateLock) { _ctsChuoiTheoTaiKhoan[accountId] = ctsTaiKhoan; }
            BaoCuaSoDoi();
        }
        try
        {
            var prefix = tienToLo ?? string.Empty;
            var tomTat = new List<string>(thuTu.Count);
            GhiLog(email, $"{prefix}Chạy đã chọn ({thuTu.Count} mục): {string.Join(" → ", thuTu.Select(TenViecVong))}.");

            foreach (var loai in thuTu)
            {
                if (ctsTaiKhoan.IsCancellationRequested)
                {
                    var cauHuy = ctChuoi.IsCancellationRequested
                        ? $"{prefix}Đã dừng chuỗi chạy đã chọn."
                        : $"{prefix}Tài khoản đã bị dừng/đóng riêng — bỏ các mục còn lại.";
                    GhiLog(email, cauHuy);
                    DatTrangThai(cauHuy);
                    return new KetCucMarketing(KieuKetCucMarketing.BiHuy, cauHuy, DungChuoi: true);
                }

                var bayGioMuc = GioHienTai();
                var cfTuoi = _svc.KmConfig.Get(accountId);
                KetCucMarketing kqMuc;

                switch (loai)
                {
                    case LoaiChuongTrinh.FlashSale:
                    {
                        var ngayDich = KmLichTuDong.NgayDichFlash(bayGioMuc);
                        var tsFlash = new ThamSoFlashSale(ngayDich, cfTuoi.FlashPhanTramGiam, cfTuoi.FlashSoLuongThamGia, cfTuoi.FlashCheDo);
                        var hanFlash = KmLichTuDong.HanChotLuotTuDong(bayGioMuc, LoaiChuongTrinh.FlashSale);
                        var boQua = _tienDo.LayTapXongFlash(accountId, DateOnly.FromDateTime(ngayDich));
                        kqMuc = await ChayFlashSaleAsync(accountId, email, tsFlash, hanFlash, boQua, tuChuoiTay: true, lan: lan, slot: slot);
                        break;
                    }
                    case LoaiChuongTrinh.ChuongTrinhShop:
                    {
                        var tsKm = DungThamSoKm(cfTuoi, bayGioMuc);
                        kqMuc = await ChayKmAsync(accountId, email, tsKm, hanChot: null, tuChuoiTay: true, lan: lan, slot: slot);
                        break;
                    }
                    case LoaiChuongTrinh.Combo:
                    {
                        var tsCombo = DungThamSoCombo(cfTuoi, bayGioMuc);
                        kqMuc = await ChayComboAsync(accountId, email, tsCombo, hanChot: null, tuChuoiTay: true, lan: lan, slot: slot);
                        break;
                    }
                    default:
                        continue;
                }

                if (kqMuc.DungChuoi
                    || kqMuc.Kieu is KieuKetCucMarketing.BiHuy
                        or KieuKetCucMarketing.BanBenProductMan
                        or KieuKetCucMarketing.KhongCoTaiKhoan
                        or KieuKetCucMarketing.BiChanTinhNang
                        or KieuKetCucMarketing.Loi
                    || ctsTaiKhoan.IsCancellationRequested)
                {
                    var cauDung = $"{prefix}Chạy đã chọn DỪNG sau {TenViecVong(loai)} — không chạy mục kế tiếp. Lý do: {kqMuc.ThongDiep}";
                    GhiLog(email, cauDung);
                    DatTrangThai(cauDung);
                    if (ctsTaiKhoan.IsCancellationRequested && kqMuc.Kieu != KieuKetCucMarketing.BiHuy)
                    {
                        return new KetCucMarketing(KieuKetCucMarketing.BiHuy, cauDung, DungChuoi: true);
                    }
                    return kqMuc.Kieu == KieuKetCucMarketing.HoanTat
                        ? new KetCucMarketing(KieuKetCucMarketing.Loi, cauDung, DungChuoi: true)
                        : kqMuc;
                }

                tomTat.Add($"{TenViecVong(loai)}: xong");
            }

            var ket = $"{prefix}Chạy đã chọn kết thúc ({string.Join(" · ", tomTat)}).";
            GhiLog(email, ket);
            DatTrangThai(ket);
            return new KetCucMarketing(KieuKetCucMarketing.HoanTat, ket);
        }
        finally
        {
            if (tuQuanLyCts)
            {
                lock (_stateLock)
                {
                    if (_ctsChuoiTheoTaiKhoan.TryGetValue(accountId, out var cur) && ReferenceEquals(cur, ctsTaiKhoan))
                    {
                        _ctsChuoiTheoTaiKhoan.Remove(accountId);
                    }
                }
                try { ctsTaiKhoan.Dispose(); } catch { /* bỏ qua */ }
                BaoCuaSoDoi();
            }
        }
    }

    internal Task<KetCucMarketing> ChayKmAsync(
        long accountId, string email, ThamSoKm thamSo, DateTime? hanChot = null,
        bool tuChuoiTay = false, LanCauNoi? lan = null, int slot = 0)
    {
        var boQuaShop = _tienDo.LayTapXongKmCombo(accountId, LoaiChuongTrinh.ChuongTrinhShop);
        return MoTrenHoSoMarketingAsync(
            accountId,
            tenViec: TenViecKm,
            cauBatDau: $"KM của Shop (làn Marketing): mở Brave riêng → SSO → lặp qua MỌI shop, mỗi shop tạo chương trình \"{thamSo.Ten}\" "
                + $"({thamSo.NgayBatDau:dd-MM-yyyy} {thamSo.Gio} → {thamSo.NgayKetThuc:dd-MM-yyyy} {thamSo.Gio}, "
                + $"giảm {thamSo.PhanTram}%), nghỉ 3-5 phút giữa hai shop"
                + (boQuaShop.Count > 0 ? $" (bỏ qua {boQuaShop.Count} shop đã xong từ lượt dở trước)" : "")
                + ". Độc lập hoàn toàn với Check đơn.",
            trangThaiBatDau: "Đang chạy KM của Shop trên làn Marketing...",
            than: async (phien, login, ct) =>
            {
                var kq = await ThanChayKm(phien, login, thamSo, hanChot, boQuaShop, ct);
                return ChotLuotKm(accountId, kq, GioHienTai());
            },
            dongCuaSoKhiXong: true,
            tuChuoiTay: tuChuoiTay,
            lan: lan,
            slot: slot);
    }

    internal Task<KetCucMarketing> ChayComboAsync(
        long accountId, string email, ThamSoCombo thamSo, DateTime? hanChot = null,
        bool tuChuoiTay = false, LanCauNoi? lan = null, int slot = 0)
    {
        var boQuaShop = _tienDo.LayTapXongKmCombo(accountId, LoaiChuongTrinh.Combo);
        return MoTrenHoSoMarketingAsync(
            accountId,
            tenViec: TenViecCombo,
            cauBatDau: "Combo Khuyến Mãi (làn Marketing): mở Brave riêng → SSO → lặp qua MỌI shop, mỗi shop tạo combo "
                + thamSo.MoTa() + ", nghỉ 3-5 phút giữa hai shop"
                + (boQuaShop.Count > 0 ? $" (bỏ qua {boQuaShop.Count} shop đã xong từ lượt dở trước)" : "")
                + ". Độc lập hoàn toàn với Check đơn.",
            trangThaiBatDau: "Đang chạy Combo Khuyến Mãi trên làn Marketing...",
            than: async (phien, login, ct) =>
            {
                var kq = await ThanChayCombo(phien, login, thamSo, hanChot, boQuaShop, ct);
                return ChotLuotCombo(accountId, kq, GioHienTai());
            },
            dongCuaSoKhiXong: true,
            tuChuoiTay: tuChuoiTay,
            lan: lan,
            slot: slot);
    }

    internal Task<KetCucMarketing> ChayFlashSaleAsync(
        long accountId, string email, ThamSoFlashSale thamSo, DateTime? hanChot = null,
        IReadOnlySet<string>? boQuaShop = null, bool tuChuoiTay = false,
        LanCauNoi? lan = null, int slot = 0)
    {
        var ngayDich = DateOnly.FromDateTime(thamSo.NgayDich);
        return MoTrenHoSoMarketingAsync(
            accountId,
            tenViec: TenViecFlash,
            cauBatDau: "Flash Sale Của Shop (làn Marketing): mở Brave riêng → SSO → lặp qua MỌI shop, mỗi shop nhặt hết khung giờ "
                + "chưa dùng của " + thamSo.MoTa() + ", nghỉ 3-5 phút giữa hai shop"
                + (hanChot is DateTime h ? $", không bắt đầu shop mới sau {h:HH:mm}" : "")
                + (boQuaShop is { Count: > 0 } ? $" (bỏ qua {boQuaShop.Count} shop đã xong hôm nay)" : "")
                + ". Độc lập hoàn toàn với Check đơn.",
            trangThaiBatDau: "Đang chạy Flash Sale Của Shop trên làn Marketing...",
            than: async (phien, login, ct) =>
            {
                KetQuaKm kq;
                if (ThanChayFlash is { } customFlash)
                {
                    kq = await customFlash(phien, login, thamSo, hanChot, boQuaShop, ct);
                }
                else
                {
                    Func<ShopListItem, object>? dungThamSoShop = null;
                    Action<KetQuaKmMotShop>? khiXongMotShop = null;
                    if (thamSo.CheDo == KmConfig.FlashCheDoSku)
                    {
                        dungThamSoShop = shop =>
                        {
                            var shopKey = OrdersBridgeSession.KhoaShop(shop);
                            var daChay = _skuProgress.LayTapDaChay(accountId, shopKey);
                            return thamSo.GoiChoShop(daChay);
                        };
                        khiXongMotShop = mot =>
                        {
                            if (!mot.SkuDaResetChuKy && mot.ItemIdsDaChay is not { Count: > 0 })
                            {
                                return;
                            }
                            var key = !string.IsNullOrWhiteSpace(mot.ShopLogin) ? mot.ShopLogin : mot.ShopName;
                            _skuProgress.CapNhatSauShop(accountId, key, mot.ItemIdsDaChay, mot.SkuDaResetChuKy);
                            var soSp = mot.ItemIdsDaChay?.Count ?? 0;
                            GhiLog(email, mot.SkuDaResetChuKy
                                ? $"Flash Sale (Theo SKU) [{key}]: reset chu kỳ mới, ghi nhớ {soSp} SP."
                                : $"Flash Sale (Theo SKU) [{key}]: ghi nhớ thêm {soSp} SP đã chạy.");
                        };
                    }
                    kq = await phien.ChayFlashSaleMoiShopAsync(
                        login, thamSo, hanChot, boQuaShop, ct, phaiNhuongSauShop: null,
                        dungThamSoShop: dungThamSoShop, khiXongMotShop: khiXongMotShop);
                }
                return ChotLuotFlash(accountId, email, thamSo.NgayDich, kq, GioHienTai());
            },
            khiDocShopList: shops => _tienDo.GhiSoShopThayFlash(accountId, ngayDich, shops.Count),
            dongCuaSoKhiXong: true,
            tuChuoiTay: tuChuoiTay,
            lan: lan,
            slot: slot);
    }

    internal Task<KetCucMarketing> DoDomKmAsync(long accountId)
    {
        var viTri = _viTriShopKm++;
        return MoTrenHoSoMarketingAsync(
            accountId,
            tenViec: "Dò DOM KM",
            cauBatDau: $"Dò DOM KM (chẩn đoán, shop vị trí #{viTri + 1}): mở Brave làn Marketing → dò từng bước.",
            trangThaiBatDau: "Đang dò DOM KM...",
            than: async (phien, login, ct) =>
            {
                var kq = await ThanDoDomKm(phien, login, viTri, ct);
                var tep = kq.DumpJson is not null ? GhiFileDump(kq.DumpJson, $"km-dom-{GioHienTai():yyyyMMdd-HHmmss}.json") : null;
                var msg = kq.Error is not null
                    ? $"Dò DOM KM lỗi: {kq.Error}"
                    : $"Dò DOM KM xong (shop {kq.ShopId ?? "?"})" + (tep is not null ? $" — lưu tại {tep}" : ".");
                return KetLuanMarketing.Chung(msg);
            },
            dongCuaSoKhiXong: false);
    }

    internal Task<KetCucMarketing> DoDomFlashAsync(long accountId)
    {
        var viTri = _viTriShopFlash++;
        return MoTrenHoSoMarketingAsync(
            accountId,
            tenViec: "Dò DOM Flash Sale",
            cauBatDau: $"Dò DOM Flash Sale (chẩn đoán CHỈ ĐỌC, shop vị trí #{viTri + 1}): mở Brave làn Marketing → dò cấu trúc.",
            trangThaiBatDau: "Đang dò DOM Flash Sale...",
            than: async (phien, login, ct) =>
            {
                var kq = await ThanDoDomFlash(phien, login, viTri, ct);
                var tep = kq.DumpJson is not null ? GhiFileDump(kq.DumpJson, $"flash-dom-{GioHienTai():yyyyMMdd-HHmmss}.json") : null;
                var msg = kq.Error is not null
                    ? $"Dò DOM Flash lỗi: {kq.Error}"
                    : $"Dò DOM Flash xong (shop {kq.ShopId ?? "?"})" + (tep is not null ? $" — lưu tại {tep}" : ".");
                return KetLuanMarketing.Chung(msg);
            },
            dongCuaSoKhiXong: false);
    }

    private string? GhiFileDump(string json, string tenFile)
    {
        var dir = _svc.ThuMucNhatKy;
        if (string.IsNullOrWhiteSpace(dir)) { return null; }
        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, tenFile);
            File.WriteAllText(path, json);
            return path;
        }
        catch { return null; }
    }

    // ═════════ Chốt lượt & tiến độ ═════════

    private static string KhoaTienDo(KetQuaKmMotShop s) => (s.ShopLogin ?? string.Empty).Trim();
    private static bool ShopDaXongKmCombo(KetQuaKmMotShop s) => s.DaTao || s.BoQua is not null;
    private static bool ShopDaXongFlash(KetQuaKmMotShop s) => s.DaTao || (s.BoQua is not null && !s.NgayMaiKhongDo);

    internal IReadOnlyCollection<string> ShopKmComboDaXong(long accountId, LoaiChuongTrinh loai)
        => _tienDo.LayTapXongKmCombo(accountId, loai);

    internal IReadOnlyCollection<string> ShopFlashDaXong(long accountId, DateTime ngayDich)
        => _tienDo.LayTapXongFlash(accountId, DateOnly.FromDateTime(ngayDich));

    internal void GhiSoShopThayFlash(long accountId, DateTime ngayDich, int soShop)
        => _tienDo.GhiSoShopThayFlash(accountId, DateOnly.FromDateTime(ngayDich), soShop);

    internal KetLuanMarketing ChotLuotKm(long accountId, KetQuaKm kq, DateTime luc)
    {
        var xongMoi = kq.Shops.Where(ShopDaXongKmCombo).Select(KhoaTienDo).Where(k => k.Length > 0);
        _tienDo.GhiThemXongKmCombo(accountId, LoaiChuongTrinh.ChuongTrinhShop, xongMoi);

        if (KmLichTuDong.NenGhiMoc(kq))
        {
            var cu = _svc.KmConfig.Get(accountId);
            _svc.KmConfig.Save(cu with { LanChayCuoi = luc });
            _svc.OnKmConfigChanged();
            _tienDo.XoaKmCombo(accountId, LoaiChuongTrinh.ChuongTrinhShop);
            try { KmConfigChanged?.Invoke(accountId); } catch { /* bỏ qua */ }
        }
        return new KetLuanMarketing(
            CauTongKetKm(kq, LoaiChuongTrinh.ChuongTrinhShop),
            CauTrangThaiKm(kq, LoaiChuongTrinh.ChuongTrinhShop),
            DungChuoi: kq.Captcha || kq.Loi is not null || kq.MocBatDauDaTroiQua is not null);
    }

    internal KetLuanMarketing ChotLuotCombo(long accountId, KetQuaKm kq, DateTime luc)
    {
        var xongMoi = kq.Shops.Where(ShopDaXongKmCombo).Select(KhoaTienDo).Where(k => k.Length > 0);
        _tienDo.GhiThemXongKmCombo(accountId, LoaiChuongTrinh.Combo, xongMoi);

        if (KmLichTuDong.NenGhiMoc(kq))
        {
            var cu = _svc.KmConfig.Get(accountId);
            _svc.KmConfig.Save(cu with { ComboLanChayCuoi = luc });
            _svc.OnKmConfigChanged();
            _tienDo.XoaKmCombo(accountId, LoaiChuongTrinh.Combo);
            try { KmConfigChanged?.Invoke(accountId); } catch { /* bỏ qua */ }
        }
        return new KetLuanMarketing(
            CauTongKetKm(kq, LoaiChuongTrinh.Combo),
            CauTrangThaiKm(kq, LoaiChuongTrinh.Combo),
            DungChuoi: kq.Captcha || kq.Loi is not null || kq.MocBatDauDaTroiQua is not null);
    }

    internal KetLuanMarketing ChotLuotFlash(
        long accountId, string email, DateTime ngayDichDt, KetQuaKm kq, DateTime luc)
    {
        var ngayDich = DateOnly.FromDateTime(ngayDichDt);
        var xongMoi = kq.Shops.Where(ShopDaXongFlash).Select(KhoaTienDo).Where(k => k.Length > 0);
        _tienDo.GhiThemXongFlash(accountId, ngayDich, xongMoi);

        var xong = _tienDo.LayTapXongFlash(accountId, ngayDich);
        var tungThay = _tienDo.LaySoShopTungThayFlash(accountId, ngayDich);
        var daTron = kq.Loi is null && !kq.Captcha && kq.SoShopChuaChay == 0
            && kq.Shops.All(ShopDaXongFlash)
            && tungThay > 0 && xong.Count >= tungThay;
        if (daTron)
        {
            var cu = _svc.KmConfig.Get(accountId);
            _svc.KmConfig.Save(cu with { FlashLanChayCuoi = luc });
            _svc.OnKmConfigChanged();
            try { KmConfigChanged?.Invoke(accountId); } catch { /* bỏ qua */ }
            GhiLog(email,
                $"Flash Sale: ngày đích {ngayDich:dd-MM-yyyy} đã ĐỦ MỌI SHOP ({xong.Count}/{tungThay} shop) — "
                + "ghi mốc ngày, thôi mở lượt mới cho tới sang ngày.");
        }

        if (kq.NgayMaiKhongDo)
        {
            GhiLog(email,
                $"Flash Sale: MỌI shop của lượt này đều báo ngày đích {ngayDich:dd-MM-yyyy} KHÔNG còn đỏ và không "
                + "shop nào tạo được gì — có thể các shop đó đã kín khung hoặc Shopee chưa mở / đã đóng đăng ký. "
                + "Lượt sau vẫn thử lại theo giãn cách 30 phút. ĐÂY KHÔNG PHẢI LỖI.");
        }

        return new KetLuanMarketing(
            CauTongKetKm(kq, LoaiChuongTrinh.FlashSale),
            CauTrangThaiKm(kq, LoaiChuongTrinh.FlashSale),
            DungChuoi: kq.Captcha || kq.Loi is not null || kq.MocBatDauDaTroiQua is not null);
    }

    // ═════════ Builder tham số & câu tổng kết thuần ═════════

    internal static ThamSoKm DungThamSoKm(KmConfig cf, DateTime bayGio)
    {
        var ngayBd = KmLichTuDong.NgayBatDau(bayGio);
        return new ThamSoKm(
            KmDialogViewModel.SinhTenMacDinh(ngayBd, cf.GioBatDau),
            ngayBd,
            KmLichTuDong.NgayKetThucTuNgayBatDau(ngayBd),
            cf.GioBatDau,
            cf.PhanTram);
    }

    internal static ThamSoCombo DungThamSoCombo(KmConfig cf, DateTime bayGio)
    {
        var ngayBd = KmLichTuDong.NgayBatDau(bayGio);
        return new ThamSoCombo(
            KmDialogViewModel.SinhTenComboMacDinh(ngayBd, cf.ComboGioBatDau),
            ngayBd,
            KmLichTuDong.NgayKetThucTuNgayBatDau(ngayBd),
            cf.ComboGioBatDau,
            cf.ComboLoai, cf.ComboMuaSl, cf.ComboGiam, cf.ComboGioiHan);
    }

    internal static string TenViecVong(LoaiChuongTrinh loai)
        => loai == LoaiChuongTrinh.ChuongTrinhShop ? TenViecKm : KmLichTuDong.TenLoai(loai);

    internal static string CauTongKetKm(KetQuaKm kq, LoaiChuongTrinh loai = LoaiChuongTrinh.ChuongTrinhShop)
    {
        var tenViec = TenViecVong(loai);
        var dau = $"{tenViec} xong: tạo {kq.SoTao}/{kq.TongShop} shop";
        if (kq.SoBoQua > 0) { dau += $", bỏ qua {kq.SoBoQua} shop không có sản phẩm"; }
        if (kq.SoHong > 0) { dau += $", HỎNG {kq.SoHong} shop"; }
        dau += ".";

        if (kq.Captcha) { dau += " DỪNG GIỮA CHỪNG vì rơi captcha/verify."; }
        else if (kq.HetKhung)
        {
            var mocDung = kq.HanChotDaCham is DateTime hc
                ? hc.ToString("HH:mm", CultureInfo.InvariantCulture)
                : $"{KmLichTuDong.Khung(loai).Dong}:00";
            dau += $" DỪNG vì chạm hạn ({mocDung}) — còn {kq.SoShopChuaChay} shop chưa chạy.";
        }
        else if (kq.TranThuDaCham > 0)
        {
            dau += $" DỪNG vì đang ở CHẾ ĐỘ THỬ (trần {kq.TranThuDaCham} shop mỗi lượt) — còn {kq.SoShopChuaChay} shop chưa chạy.";
        }
        else if (kq.MocBatDauDaTroiQua is DateTime mocBd)
        {
            dau += $" DỪNG vì MỐC BẮT ĐẦU ({mocBd:HH:mm}) đã TRÔI QUA GIỮA VÒNG — còn {kq.SoShopChuaChay} shop chưa chạy.";
        }
        else if (kq.Loi is not null) { dau += " Dừng giữa chừng: " + kq.Loi; }
        else if (kq.NgayMaiKhongDo)
        {
            dau += " Mọi shop đã chạy đều báo NGÀY ĐÍCH không còn đỏ và không tạo được gì — đã kín khung hoặc Shopee chưa mở / đã đóng đăng ký.";
        }

        var hong = kq.Shops.Where(s => s.Loi is not null).Select(s => s.ShopName).ToList();
        if (hong.Count > 0) { dau += " Shop hỏng: " + string.Join(", ", hong) + "."; }
        dau += " Cửa sổ Marketing đã đóng.";
        return dau;
    }

    internal static string CauTrangThaiKm(KetQuaKm kq, LoaiChuongTrinh loai = LoaiChuongTrinh.ChuongTrinhShop)
    {
        var ten = TenViecVong(loai);
        return kq.Captcha ? $"{ten}: dừng vì captcha."
             : kq.HetKhung ? $"{ten}: chạm hạn"
                             + (kq.HanChotDaCham is DateTime hc ? $" ({hc:HH:mm})" : "")
                             + $" — tạo {kq.SoTao}/{kq.TongShop} shop, còn {kq.SoShopChuaChay} shop chưa chạy."
             : kq.TranThuDaCham > 0 ? $"{ten}: CHẾ ĐỘ THỬ (trần {kq.TranThuDaCham} shop) — tạo {kq.SoTao}/{kq.TongShop} shop."
             : kq.MocBatDauDaTroiQua is DateTime mocBd
                             ? $"{ten}: mốc bắt đầu ({mocBd:HH:mm}) đã trôi qua — tạo {kq.SoTao}/{kq.TongShop} shop."
             : kq.Loi is not null ? $"{ten}: " + kq.Loi
             : kq.NgayMaiKhongDo ? $"{ten}: ngày đích không còn đỏ — không tạo gì."
             : $"{ten} xong: tạo {kq.SoTao}/{kq.TongShop} shop.";
    }
}
