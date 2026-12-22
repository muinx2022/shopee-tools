using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Gắn video 2 tầng: <b>M Profile (Shop song song) × K Tab / Shop</b>.
/// <list type="bullet">
/// <item>Tầng ngoài: hàng đợi cấp Shop với tối đa <c>M</c> profile Brave độc lập (mỗi profile rút 1 shop riêng, không chờ nhau đếm SP).</item>
/// <item>Tầng trong: trong mỗi shop đang mở sẵn, <see cref="BoDieuKhienSpGanVideo"/> quản lý 2 mảng (Mảng 1: SP cần up; Mảng 2: ID đã up xong). Tối đa <c>K</c> tab song song tự rút từng 1 SP từ <c>Mảng 1 \ Mảng 2</c> (<c>multiTab = true</c>, <c>skipSync = true</c>), tab nhanh không phải chờ tab chậm.</item>
/// <item>Chốt cuối mỗi shop: tiến trình/tab hoàn tất cuối cùng chạy đúng 1 lần <c>sync</c> lên Hub trực tiếp trên tab đang mở (nếu có SP thật sự được gắn mới), rồi đóng các tab phụ <c>2..K</c> và đóng Tab 1 về trang chọn shop <c>/portal/shop</c>.</item>
/// <item>Trường hợp <c>M = 1</c> (<c>1 Profile × K Tab</c>): mở đúng 1 phiên <see cref="MoTrenHoSoXemAsync"/>, không chép hồ sơ <c>xem-viec</c>, không đóng rồi mở lại Brave.</item>
/// </list>
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>Giãn cách ngắn khi mở các tab phụ (<c>tabSlot &gt;= 2</c>) lần đầu trong một shop trên trình duyệt thật để không dồn request cùng mili-giây.</summary>
    internal static TimeSpan GianCachMoTabGanVideo { get; set; } = TimeSpan.FromSeconds(2.0);

    /// <summary>Thời gian nghỉ tối thiểu giữa hai SP liên tiếp trên cùng một tab (chống 429).</summary>
    internal static TimeSpan GianCachNghiGiuaSpToiThieu { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Thời gian nghỉ tối đa giữa hai SP liên tiếp trên cùng một tab (chống 429).</summary>
    internal static TimeSpan GianCachNghiGiuaSpToiDa { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>CHỖ NỐI TEST: thay thế nhịp nghỉ giữa hai SP trên cùng tab <c>(profileSlot, tabSlot, shop, thoiGianNghi, ct)</c>.</summary>
    internal Func<int, int, ShopListItem, TimeSpan, CancellationToken, Task>? NghiGiuaSpTrenTabDaTabChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: quan sát bộ điều khiển 2 mảng ngay khi host khởi tạo cho một shop.</summary>
    internal Action<ShopListItem, BoDieuKhienSpGanVideo>? KhiTaoBoDieuKhienSpChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: quan sát tab hoàn tất cuối cùng được giao đồng bộ Hub cuối shop <c>(profileSlot, tabSlotDongBo, shop, canDongBoHub)</c>.</summary>
    internal Action<int, int, ShopListItem, bool>? KhiChotDongBoTrenTabCuoiChoTest { get; set; }

    /// <summary>CHỖ NỐI TEST: mở shop &amp; đếm <c>videoList</c> giữ tab cho <c>(profileSlot, shop, ct)</c>.</summary>
    internal Func<int, ShopListItem, CancellationToken, Task<KetQuaMoVaDemSpGanVideo>>? ThanDemVaGiuShopDaTab { get; set; }

    /// <summary>CHỖ NỐI TEST: gắn video 1 lô trên <c>(profileSlot, tabSlot, shop, itemIds, preplanned, baoTienDo, ct)</c>.</summary>
    internal Func<int, int, ShopListItem, IReadOnlyList<string>?, KeHoachGanVideoPreplanned?, Action<string>, CancellationToken, Task<KetQuaGanVideoMotShop>>? ThanGanVideoTrenTab { get; set; }

    /// <summary>CHỖ NỐI TEST: đóng tab phụ + đồng bộ Hub cuối shop + đóng Tab 1 về picker cho <c>(profileSlot, shop, canDongBoHub, ct)</c>.</summary>
    internal Func<int, ShopListItem, bool, CancellationToken, Task<(bool VePickerOk, bool SyncOk)>>? ThanDongBoVaDongShopDaTab { get; set; }

    /// <summary>CHỖ NỐI TEST (đầy đủ loại lỗi/captcha của bước kết thúc shop): trả <see cref="KetQuaKetThucShopDaTab"/> cho <c>(profileSlot, shop, canDongBoHub, ct)</c>.</summary>
    internal Func<int, ShopListItem, bool, CancellationToken, Task<KetQuaKetThucShopDaTab>>? ThanKetThucShopDaTab { get; set; }

    private bool CoHookDaTabChoTest =>
        ThanDemVaGiuShopDaTab is not null
        || ThanGanVideoTrenTab is not null
        || ThanDongBoVaDongShopDaTab is not null
        || ThanKetThucShopDaTab is not null;

    private static int SlotDaTab(int profileSlot, int tabSlot, int kTab)
        => ((profileSlot - 1) * kTab) + tabSlot;

    private void BatDauBangTienDoDaTab(string tenViec, string tenTaiKhoan, string cau, int m, int kTab)
    {
        try
        {
            TienDoVongTuDong ban;
            lock (_khoaBang)
            {
                _shopSeChay = new List<ShopListItem>();
                var soProfile = Math.Max(1, m);
                var soTab = Math.Max(1, kTab);
                var tongSlot = soProfile * soTab;
                _trangThaiSlot.Clear();
                for (var p = 1; p <= soProfile; p++)
                {
                    for (var t = 1; t <= soTab; t++)
                    {
                        var slot = SlotDaTab(p, t, soTab);
                        var nhan = ChiaViecTienTrinh.NhanSlotGanVideo(soProfile, soTab, p, t);
                        _trangThaiSlot[slot] = new TrangThaiMotTienTrinh(
                            slot,
                            slot == 1 ? "Đang chuẩn bị" : "Chờ khởi động",
                            "—",
                            slot == 1 ? (cau ?? "") : "Chờ đọc danh sách shop…",
                            nhan);
                    }
                }
                ban = SaoBang_NoLock(BangTienDoVong.BatDau(tenViec, tenTaiKhoan, cau, tongSlot));
                _banTienDo = ban;
            }
            GoiTienDo(ban);
        }
        catch { /* bảng tiến độ là phụ */ }
    }

    internal void DatLaiSoProfileDaTabTrenBang(int mMoi, int kTab)
    {
        var soProfile = Math.Max(1, mMoi);
        var soTab = Math.Max(1, kTab);
        var maxSlot = soProfile * soTab;
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                foreach (var key in _trangThaiSlot.Keys.Where(x => x > maxSlot).ToList())
                    _trangThaiSlot.Remove(key);
                for (var p = 1; p <= soProfile; p++)
                {
                    for (var t = 1; t <= soTab; t++)
                    {
                        var slot = SlotDaTab(p, t, soTab);
                        var nhan = ChiaViecTienTrinh.NhanSlotGanVideo(soProfile, soTab, p, t);
                        if (_trangThaiSlot.TryGetValue(slot, out var cu))
                            _trangThaiSlot[slot] = cu with { Nhan = nhan };
                    }
                }
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang_NoLock(hien with { SoTienTrinh = maxSlot });
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

    private void CapNhatSlotDaTab(int m, int kTab, int profileSlot, int tabSlot, string trangThai, string? tenShop, string? chiTiet, bool phat = true)
    {
        var slot = SlotDaTab(profileSlot, tabSlot, kTab);
        var nhan = ChiaViecTienTrinh.NhanSlotGanVideo(m, kTab, profileSlot, tabSlot);
        CapNhatSlotTienDo(slot, trangThai, tenShop, chiTiet, phat, nhan);
    }

    private static string ChuTienTrinhDemDaTab(int m, int kTab, int profileSlot)
    {
        if (kTab <= 1) return profileSlot.ToString(CultureInfo.InvariantCulture);
        return m <= 1 ? "Tab 1" : $"P{profileSlot} (1 tab)";
    }

    private static string ChuTienTrinhDongBoDaTab(int m, int kTab, int profileSlot, int tabSlotDongBo)
    {
        if (kTab <= 1) return profileSlot.ToString(CultureInfo.InvariantCulture);
        return m <= 1 ? $"Tab {tabSlotDongBo}" : $"P{profileSlot} · Tab {tabSlotDongBo}";
    }

    private async Task<string?> ChayGanVideoDaProfileDaTabAsync(
        long accountId,
        int soProfileM,
        int soTabK)
    {
        var vm = _luotTuDong;
        if (vm is null || vm.AccountId != accountId)
        {
            var cau = "Lượt Tự động Product Man này thuộc tài khoản khác với tài khoản đang chọn — bấm lại nút trên ribbon Product Man.";
            DatTrangThai(cau);
            Log(EmailCua(accountId), "[Tự động Product Man] " + cau);
            return cau;
        }
        if (vm.DangChay) return null;

        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            Log(null, "[Tự động Product Man] " + KhongConTaiKhoan);
            DatTrangThai(KhongConTaiKhoan);
            return KhongConTaiKhoan;
        }

        const ViecQuanLySp viec = ViecQuanLySp.Video;
        var email = acc.Email;
        var ten = viec.TenViec();
        var (m, kTab, _) = NhoTienTrinh.KepCauHinhGanVideo(soProfileM, soTabK, null);
        var coVong = VongTuDong.CoVong(viec);
        var coTruoc = DangChayTuDong;

        _soTienTrinhLuot = m;
        _soTabMoiShopLuot = kTab;
        _soSpMoiTienTrinhLuot = null;

        vm.BatDau(viec);
        BatDauBangTienDoDaTab(ten, email, BangTienDoVong.CauDangMoListShop, m, kTab);
        PhatTuDongDoiNeuDoi(coTruoc);

        _viecDangChay = viec;
        _dangNhieuTienTrinh = true;
        _daNapLuoiVaCoCauTienDo = false;
        _daLocTheoTickLuot = false;
        _soLanKhoiDongTienTrinhSau = 0;
        _soLanChepHoSoXem = 0;
        _phienTienTrinh1 = null;
        _khoaTienTrinh1 = null;
        _slot1DungHoSoXem = false;
        _tienTrinh1DaThuMoLai = false;
        _soLoiMoLaiTienTrinh1LienTiep = 0;
        _boDemGanVideoHienTai = null;
        _spChuanBiGia = Array.Empty<SpCanGan>();
        lock (_khoaWorker)
        {
            _khoaDieuKhienWorker.Clear();
            _workerDaVaoPicker.Clear();
            _phienDaNhanLenhSellerApp.Clear();
            _slotTamNgat.Clear();
            _soLoiChuanBiLienTiep.Clear();
            _loaiLoiLanTheoSlot.Clear();
        }
        lock (_khoaLoaiLoiShopVideo)
        {
            _loaiLoiShopVideo.Clear();
            _tomTatLoiShopVideo.Clear();
        }
        _giuCuaSoCaptcha = false;
        _loaiDungTienTrinh = null;
        _tomTatDungTienTrinh = null;
        _so429LienTiepVideo = 0;
        _soLanCho429Video = 0;
        _ten429LienTiepVideo.Clear();
        _tenShopDangGan = null;
        _khoaShopDangGan = null;
        _spShopDangGan = 0;
        _shopDangLamTheoSlot.Clear();

        var moTaMoLuot = kTab > 1 ? $"{m} profile × {kTab} tab/shop" : $"{m} tiến trình";
        Log(email, $"[Tự động Product Man] {ten}: mở lượt {moTaMoLuot} (2 mảng điều khiển, rút từng SP).");

        string? cauCuoi = null;
        using var cts = new CancellationTokenSource();
        _quanLySpCts = cts;
        _quanLySpAccountId = accountId;
        IReadOnlyList<ShopListItem>? shopHienCo = null;
        var danhSachDayDu = true;
        var daDanhDauLuot = new HashSet<string>(StringComparer.Ordinal);
        var khoa429 = new object();
        var shopDaThuLaiSauCho429 = new HashSet<string>(StringComparer.Ordinal);
        var shopCoSpMoiChuaSync = new HashSet<string>(StringComparer.Ordinal);
        var khoaChuaSync = new object();

        try
        {
            DongCuaSoHoSoXem();
            var thoat = await ChoLuotXemThoatAsync(cts.Token);
            if (cts.IsCancellationRequested)
            {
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

            var (proxyOk, proxyLoi) = await BatDauPhienProxyGanVideoAsync(email, m, cts.Token);
            if (!proxyOk)
            {
                cauCuoi = proxyLoi ?? "Không khởi tạo được proxy cho lượt Gắn video.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            ChuanBiTienTrinhKetQua chuanBi;
            if (m == 1)
            {
                // M == 1 (1 Profile × K Tab): mở ĐÚNG 1 phiên trên hồ sơ xem, giữ sống suốt lượt,
                // TUYỆT ĐỐI không chép hồ sơ sang xem-viec và không đóng rồi mở lại Brave.
                chuanBi = await MoMotPhienXemVaDocShopChoDaTabAsync(accountId, email, cts);
            }
            else
            {
                if (ThanChuanBiTienTrinh is { } gia)
                    chuanBi = await gia(accountId, viec, cts.Token);
                else
                    chuanBi = await ChuanBiThatAsync(accountId, email, viec, cts.Token);
            }

            shopHienCo = chuanBi.ShopHienCo;
            danhSachDayDu = chuanBi.DanhSachDayDu;
            var soBoQuaLuot = chuanBi.SoBoQuaLuot;

            if (cts.IsCancellationRequested)
            {
                cauCuoi = $"Đã dừng {ten}.";
                return cauCuoi;
            }
            if (chuanBi.Captcha)
            {
                cauCuoi = chuanBi.Loi ?? "Rơi vào trang verify/captcha.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }
            if (chuanBi.Loi is not null)
            {
                cauCuoi = chuanBi.Loi;
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            var shops = chuanBi.Shops;
            if (ThanChuanBiTienTrinh is not null && _chiChayKhoaShopVideoLuot is { } tapChonGia)
            {
                if (KhoVong.Doc(accountId, viec) is null)
                    KhoVong.BatDauVongMoi(accountId, viec, GioVongTuDong());
                var daXongGia = new HashSet<string>(KhoVong.Doc(accountId, viec)?.DaXong ?? Array.Empty<string>(), StringComparer.Ordinal);
                var spShopIdsGia = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
                var tenTrungGia = TimTenShopTrungTrenPicker(shopHienCo ?? shops);
                if (shopHienCo is not null)
                    _daLocTheoTickLuot = shopHienCo.Any(s => !KhopKhoaShopChon(s, tapChonGia, spShopIdsGia, tenTrungGia) && !daXongGia.Contains(OrdersBridgeSession.KhoaShop(s)));
                shops = shops.Where(s => KhopKhoaShopChon(s, tapChonGia, spShopIdsGia, tenTrungGia)).ToList();
                chuanBi = chuanBi with { Shops = shops };
            }
            if (shopHienCo is not null)
            {
                var daCoLuoi = false;
                lock (_khoaBang) { daCoLuoi = _banTienDo?.Dong is { Count: > 0 }; }
                if (!daCoLuoi)
                    NapLuoiSauDocShop(accountId, viec, shopHienCo, shops);
            }

            if (shops.Count == 0 && danhSachDayDu && DocLaiShopTienTrinh1ChoTest is null)
            {
                cauCuoi = $"{ten}: không còn shop nào để chạy.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            if (m > 1)
            {
                var boQuaPhienThat = ThanDemVaGiuShopDaTab is not null
                    && ThanGanVideoTrenTab is not null
                    && (ThanDongBoVaDongShopDaTab is not null || ThanKetThucShopDaTab is not null);
                var hoSoXemNguon = BrowserProfilePaths.ForAccountXem(_svc.BaseDir, accountId, BrowserLocator.LoaiHoSo);
                if (boQuaPhienThat && ThanChuanBiTienTrinh is not null && !Directory.Exists(hoSoXemNguon))
                {
                    _khoaTienTrinh1 ??= OrdersBridgeSession.SinhKhoaDieuKhien();
                }
                else
                {
                    string? loiMo1 = null;
                    var capMo1 = false;
                    IReadOnlyList<ShopListItem>? dsDocLai = null;
                    var dayDuDocLai = false;
                    try
                    {
                        (m, loiMo1, capMo1, dsDocLai, dayDuDocLai) = await ChepHoSoVaMoTienTrinh1Async(accountId, email, m, cts);
                        _soTienTrinhLuot = m;
                        DatLaiSoProfileDaTabTrenBang(m, kTab);
                    }
                    catch (OperationCanceledException)
                    {
                        loiMo1 = $"Đã dừng {ten}.";
                    }

                    if (cts.IsCancellationRequested)
                    {
                        if (shopHienCo is not null && coVong)
                            KetThucLuotVong(accountId, email, viec, shopHienCo, false, null, DaDanhDauThem(daDanhDauLuot, null), null, true, danhSachDayDu);
                        cauCuoi = $"Đã dừng {ten}.";
                        return cauCuoi;
                    }
                    if (capMo1 || loiMo1 is not null)
                    {
                        cauCuoi = loiMo1 ?? "Rơi vào trang verify/captcha.";
                        Log(email, "[Tự động Product Man] " + cauCuoi);
                        if (shopHienCo is not null && coVong)
                        {
                            var kqMo = new KetQuaQuanLySp(Array.Empty<KetQuaQuanLySpMotShop>(), shops.Count, capMo1, capMo1 ? cauCuoi : null, capMo1 ? null : cauCuoi);
                            KetThucLuotVong(accountId, email, viec, shopHienCo, VongTuDong.QuyetDinhSauLuot(false, kqMo), kqMo.ShopGayDung, DaDanhDauThem(daDanhDauLuot, kqMo.ShopGayDung), kqMo, false, danhSachDayDu);
                        }
                        return cauCuoi;
                    }

                    if (!danhSachDayDu && dsDocLai is { Count: > 0 })
                    {
                        var daCapNhat = false;
                        if (dayDuDocLai)
                        {
                            shopHienCo = dsDocLai;
                            danhSachDayDu = true;
                            daCapNhat = true;
                            Log(email, $"[Tự động Product Man] Profile 1 đã đọc đủ bảng chọn shop ({dsDocLai.Count} shop) — cập nhật lại danh sách và bảng tiến độ.");
                        }
                        else
                        {
                            var gop = OrdersBridgeSession.GopDanhSachShopPicker(shopHienCo ?? Array.Empty<ShopListItem>(), dsDocLai);
                            if (gop.Count > (shopHienCo?.Count ?? 0))
                            {
                                shopHienCo = gop;
                                daCapNhat = true;
                                Log(email, $"[Tự động Product Man] Profile 1 đọc thêm shop (gộp được {gop.Count} shop, vẫn chưa đủ trang) — cập nhật lại danh sách và bảng tiến độ.");
                            }
                        }
                        if (daCapNhat && shopHienCo is not null)
                        {
                            shops = LocShopSauDocPicker(accountId, email, viec, shopHienCo, danhSachDayDu, out soBoQuaLuot);
                            NapLuoiSauDocShop(accountId, viec, shopHienCo, shops);
                        }
                    }
                }
            }

            if (shops.Count == 0)
            {
                cauCuoi = !danhSachDayDu
                    ? $"{ten}: bảng chọn shop chưa đọc đủ các trang ({shopHienCo?.Count ?? 0} shop) và chưa thấy shop cần chạy ở các trang vừa đọc — thử chạy lại."
                    : $"{ten}: không còn shop nào để chạy.";
                if (shopHienCo is not null && coVong && !danhSachDayDu)
                    KetThucLuotVong(accountId, email, viec, shopHienCo, false, null, DaDanhDauThem(daDanhDauLuot, null), null, nguoiDungHuy: true, danhSachDayDu: false);
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            KhoiTaoTienDoLuot(chiaShop: false, tongSp: 0, shops, Array.Empty<SpCanGan>());
            BaoTienDoLuot();

            var ketShop = new Dictionary<string, KetQuaQuanLySpMotShop>(StringComparer.Ordinal);
            var soShopXong = 0;
            var soShopLoi = 0;
            var tongSpCanGan = 0;

            var hangShopViec = shops.Select((s, idx) =>
            {
                var khoaShop = OrdersBridgeSession.KhoaShop(s);
                return new ViecHangDoi($"shop-{idx + 1}-{khoaShop}", khoaShop);
            }).ToList();
            var shopTheoIdViec = new Dictionary<string, (ShopListItem Shop, int ThuTu)>(StringComparer.Ordinal);
            for (var idx = 0; idx < shops.Count; idx++)
                shopTheoIdViec[hangShopViec[idx].Id] = (shops[idx], idx + 1);

            var hangShop = new HangDoiTienTrinh(hangShopViec);

            // Nếu số shop ít hơn số profile M, các profile dư ngay từ đầu hiển thị chờ
            for (var pDu = shops.Count + 1; pDu <= m; pDu++)
            {
                for (var t = 1; t <= kTab; t++)
                    CapNhatSlotDaTab(m, kTab, pDu, t, "Chờ shop kế", "—", "Không còn shop chờ trong hàng", phat: false);
            }

            async Task<KetQuaLamViec> LamMotShopTrenProfileAsync(int profileSlot, ViecHangDoi vShop, CancellationToken ct)
            {
                if (profileSlot > 1)
                    Interlocked.CompareExchange(ref _soLanKhoiDongTienTrinhSau, 1, 0);

                if (!shopTheoIdViec.TryGetValue(vShop.Id, out var mucShop))
                    return KetCucViecTienTrinh.LoiGiaoLai;

                var (shop, thuTuShop) = mucShop;
                var khoaShop = OrdersBridgeSession.KhoaShop(shop);
                var boQuaPhienThat = ThanDemVaGiuShopDaTab is not null
                    && ThanGanVideoTrenTab is not null
                    && (ThanDongBoVaDongShopDaTab is not null || ThanKetThucShopDaTab is not null);
                var boQuaChuanBiThat = boQuaPhienThat || ThanChuanBiTienTrinh is not null || CoHookDaTabChoTest;

                OrdersBridgeSession? phien = null;
                string khoaSlot;

                if (!boQuaPhienThat)
                {
                    var chuanBiPhien = await DamBaoPhienProfileDaTabAsync(
                        accountId, email, profileSlot, m, kTab, shop, boQuaChuanBiThat, hangShop, ct);
                    if (!chuanBiPhien.Ok)
                        return chuanBiPhien.KetQua;
                    phien = chuanBiPhien.Phien!;
                    khoaSlot = chuanBiPhien.Khoa!;
                }
                else
                {
                    khoaSlot = LayKhoaDieuKhienSlot(profileSlot, batBuocMoi: false);
                }

                if (m == 1)
                {
                    lock (_khoaTienDoLuot)
                    {
                        _tenShopDangGan = shop.ShopName;
                        _khoaShopDangGan = khoaShop;
                        _spShopDangGan = 0;
                    }
                }

                var (chonProxyOk, loiChonProxy) = await ChonProxyChoShopGanVideoAsync(profileSlot, shop, email, ct);
                if (!chonProxyOk)
                {
                    var lyProxy = loiChonProxy ?? $"Không có proxy hoạt động cho shop {shop.ShopName}.";
                    DatDungTienTrinh("other", lyProxy);
                    var motProxyLoi = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, lyProxy, "other");
                    lock (ketShop) ketShop[khoaShop] = motProxyLoi;
                    GhiKetQuaTienDo(motProxyLoi);
                    return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyProxy, "other");
                }

                BoDemGanVideoShop? boDemShop = null;
                Action<ShopListItem, string, string?> baoXacMinhShop = (dong, spId, tenShop) =>
                {
                    var khoaDong = OrdersBridgeSession.KhoaShop(dong);
                    if (boDemShop is { } bd && string.Equals(bd.KhoaShop, khoaDong, StringComparison.Ordinal))
                        bd.CapNhatShopIdDaXacMinh(spId);
                    var lyDo = _svc.OnShopVerified(accountId, khoaDong, spId, tenShop, KhopChiTheoTen(dong, spId));
                    if (lyDo is not null)
                        Log(email, $"[Tự động Product Man] {dong.ShopName}: KHÔNG ghi sp_shop_id — {lyDo}");
                };

                // ── BƯỚC 1: Mở shop & đếm SP (videoList) giữ nguyên tab shop ──
                bool coSpMoiChuaSyncTruoc;
                lock (khoaChuaSync) coSpMoiChuaSyncTruoc = shopCoSpMoiChuaSync.Contains(khoaShop);
                bool daThuLai429Dem;
                lock (khoa429) daThuLai429Dem = shopDaThuLaiSauCho429.Contains(khoaShop);
                KetQuaMoVaDemSpGanVideo demKq;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    Log(email, $"[Tự động Product Man] [P{profileSlot}] Đếm shop {thuTuShop}/{shops.Count}: {shop.ShopName}");
                    CapNhatSlotDaTab(m, kTab, profileSlot, 1, "Đang đếm SP", shop.ShopName, $"Đang đếm SP shop {thuTuShop}/{shops.Count}…", phat: false);
                    for (var t = 2; t <= kTab; t++)
                        CapNhatSlotDaTab(m, kTab, profileSlot, t, "Chờ đếm SP", shop.ShopName, $"Chờ Tab 1 đếm xong {shop.ShopName}…", phat: false);
                    DanhDauShopDangLamDaTab(khoaShop, shop.ShopName, "đang đếm SP", ChuTienTrinhDemDaTab(m, kTab, profileSlot));

                    if (ThanDemVaGiuShopDaTab is { } demGia)
                    {
                        demKq = await demGia(profileSlot, shop, ct);
                    }
                    else
                    {
                        demKq = await phien!.MoVaDemSpGanVideoGiuTabShopAsync(
                            shop,
                            khoaSlot,
                            ct,
                            text =>
                            {
                                CapNhatSlotDaTab(m, kTab, profileSlot, 1, "Đang đếm SP", shop.ShopName, text, phat: false);
                                CapNhatTomTatShopDaTab(khoaShop, shop.ShopName, text, ChuTienTrinhDemDaTab(m, kTab, profileSlot));
                            },
                            baoXacMinhShop,
                            giuTabKhiKhongConSp: coSpMoiChuaSyncTruoc);
                    }

                    ct.ThrowIfCancellationRequested();
                    var dem = demKq.Dem;
                    if (dem.Captcha)
                    {
                        _giuCuaSoCaptcha = true;
                        var lyCap = $"captcha ở profile {profileSlot}: " + (dem.Loi ?? "Rơi vào trang verify/captcha.");
                        DatDungTienTrinh("captcha", dem.Loi ?? lyCap);
                        var motCap = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, dem.Loi ?? "captcha", "captcha");
                        lock (ketShop) ketShop[khoaShop] = motCap;
                        GhiKetQuaTienDo(motCap);
                        return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyCap, "captcha");
                    }

                    if (!dem.Ok && !boQuaPhienThat && !LaDungCaLuotTheoLoai(dem.Loai, dem.Loi))
                    {
                        var kenhChet = false;
                        try { kenhChet = !phien!.KenhConSong && !await phien.ChoKenhSongLaiAsync(ct); }
                        catch (OperationCanceledException) { throw; }
                        catch { kenhChet = true; }
                        if (kenhChet)
                        {
                            await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, profileSlot, m, kTab, hangShop, ct);
                            if (!ConSlotHoatDong())
                            {
                                var lyHet = dem.Loi ?? $"Không còn profile nào hoạt động để đếm shop {shop.ShopName}.";
                                DatDungTienTrinh("other", lyHet);
                                return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyHet, "other");
                            }
                            TraShopVeCho(khoaShop, "");
                            return KetCucViecTienTrinh.LoiGiaoLai;
                        }
                    }

                    if (!dem.Ok || dem.SoLoiDoc > 0)
                    {
                        if (!boQuaPhienThat && !dem.VePickerOk)
                            await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, profileSlot, m, kTab, hangShop, ct, ghiLoiChuanBi: false);

                        var loaiDem = dem.Loai;
                        if (dem.SoLoiDoc > 0 && string.IsNullOrEmpty(loaiDem))
                            loaiDem = OrdersBridgeSession.PhanLoaiTheoTomTat(null, dem.Loi ?? "");

                        if (LaDungCaLuotTheoLoai(loaiDem, dem.Loi))
                        {
                            var loaiDungDem = SuyLoaiDung(loaiDem, dem.Loi);
                            DatDungTienTrinh(loaiDungDem, dem.Loi);
                            var lyDung = loaiDungDem == "captcha"
                                ? $"captcha ở profile {profileSlot}: " + (dem.Loi ?? "Rơi vào trang verify/captcha.")
                                : $"{loaiDungDem} ở profile {profileSlot}: " + (dem.Loi ?? $"Không đếm được SP của shop {shop.ShopName}.");
                            var motDungDem = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, dem.Loi ?? lyDung, loaiDungDem);
                            lock (ketShop) ketShop[khoaShop] = motDungDem;
                            GhiKetQuaTienDo(motDungDem);
                            return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyDung, loaiDungDem);
                        }

                        OrdersBridgeSession.HanhDongSauLoi hanhDongDem;
                        string? lyDo429Dem = null;
                        lock (khoa429)
                        {
                            hanhDongDem = OrdersBridgeSession.QuyetDinhSauLoaiLoi(loaiDem, _so429LienTiepVideo, _soLanCho429Video, daThuLai429Dem);
                            if (hanhDongDem == OrdersBridgeSession.HanhDongSauLoi.DungCaLuot && loaiDem == "rate-limit")
                                lyDo429Dem = OrdersBridgeSession.LyDoDungRateLimitLienTiep(_ten429LienTiepVideo.Append(shop.ShopName ?? khoaShop).ToList(), _soLanCho429Video);
                            else if (hanhDongDem == OrdersBridgeSession.HanhDongSauLoi.ChoRoiThuLai)
                            {
                                _soLanCho429Video++;
                                shopDaThuLaiSauCho429.Add(khoaShop);
                            }
                        }

                        if (hanhDongDem == OrdersBridgeSession.HanhDongSauLoi.DungCaLuot)
                        {
                            var lyDung429 = lyDo429Dem ?? (dem.Loi ?? $"Không đếm được SP cần gắn video của shop {shop.ShopName}.");
                            DatDungTienTrinh(loaiDem, lyDung429);
                            var mot429Dem = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, dem.Loi ?? lyDung429, loaiDem);
                            lock (ketShop) ketShop[khoaShop] = mot429Dem;
                            GhiKetQuaTienDo(mot429Dem);
                            return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyDung429, loaiDem);
                        }

                        if (hanhDongDem == OrdersBridgeSession.HanhDongSauLoi.ChoRoiThuLai)
                        {
                            await ChoNguoiProfileDaTabAsync(m, kTab, profileSlot, OrdersBridgeSession.ChoSauRateLimit, ct);
                            daThuLai429Dem = true;
                            if (!boQuaPhienThat)
                            {
                                var moLai = await DamBaoPhienProfileDaTabAsync(accountId, email, profileSlot, m, kTab, shop, boQuaChuanBiThat, hangShop, ct);
                                if (!moLai.Ok) return moLai.KetQua;
                                phien = moLai.Phien!;
                                khoaSlot = moLai.Khoa!;
                            }
                            continue;
                        }

                        var motDemLoi = new KetQuaQuanLySpMotShop(
                            khoaShop,
                            shop.ShopName ?? "",
                            false,
                            dem.Loi ?? (dem.SoLoiDoc > 0 ? $"không đọc được thông tin {dem.SoLoiDoc} SP" : $"Không đếm được SP cần gắn video của shop {shop.ShopName}."),
                            loaiDem);
                        lock (ketShop) ketShop[khoaShop] = motDemLoi;
                        GhiVongVaBangShopVideo(accountId, email, viec, motDemLoi, coVong, daDanhDauLuot);
                        Interlocked.Increment(ref soShopLoi);
                        if (VongTuDong.TinhLaDaToiLuot(motDemLoi))
                            Interlocked.Increment(ref _soShopXongLuot);
                        lock (khoa429) CapNhatBoDem429Video(loaiDem, shop.ShopName ?? khoaShop);
                        for (var t = 1; t <= kTab; t++)
                            CapNhatSlotDaTab(m, kTab, profileSlot, t, "Chờ shop kế", "—", motDemLoi.TomTat, phat: t == kTab);
                        BaoTienDoLuot();
                        vShop.ShopConLai.Clear();
                        return KetCucViecTienTrinh.Xong;
                    }

                    break;
                }

                // Đếm thành công, không lỗi đọc
                var dsSp = demKq.Dem.Items
                    .Select(it => new SpCanGan(khoaShop, shop.ShopName ?? "", it.Kind, it.ProductId))
                    .ToList();

                var deltaTongSp = dsSp.Count;
                lock (_khoaTienDoLuot)
                {
                    _spXongLuot.TryGetValue(khoaShop, out var daXongTruoc);
                    var tongMoiCuaShop = daXongTruoc + dsSp.Count;
                    if (_spTongLuot.TryGetValue(khoaShop, out var tongCuCuaShop))
                    {
                        deltaTongSp = tongMoiCuaShop - tongCuCuaShop;
                        _tongSpLuot += deltaTongSp;
                    }
                    else
                    {
                        _tongSpLuot += tongMoiCuaShop;
                    }
                    _spTongLuot[khoaShop] = tongMoiCuaShop;
                    if (m == 1) _spShopDangGan = tongMoiCuaShop;
                }
                if (deltaTongSp != 0)
                    Interlocked.Add(ref tongSpCanGan, deltaTongSp);

                if (dsSp.Count == 0 && !coSpMoiChuaSyncTruoc)
                {
                    if (!boQuaPhienThat && !demKq.Dem.VePickerOk)
                        await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, profileSlot, m, kTab, hangShop, ct, ghiLoiChuanBi: false);

                    Log(email, demKq.Dem.TongSpDangBan is int tongLive0
                        ? $"[Tự động Product Man] [P{profileSlot}] {shop.ShopName}: bộ đệm {tongLive0} SP đang bán — không còn SP cần gắn" + (demKq.Dem.SoBoQua is int bq0 ? $" (bỏ qua {bq0})" : "")
                        : $"[Tự động Product Man] [P{profileSlot}] {shop.ShopName}: không còn SP cần gắn");

                    var mot0 = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", true, "không còn SP cần gắn");
                    lock (ketShop) ketShop[khoaShop] = mot0;
                    GhiVongVaBangShopVideo(accountId, email, viec, mot0, coVong, daDanhDauLuot);
                    Interlocked.Increment(ref soShopXong);
                    Interlocked.Increment(ref _soShopXongLuot);
                    lock (khoa429) CapNhatBoDem429Video(null, shop.ShopName ?? khoaShop);
                    for (var t = 1; t <= kTab; t++)
                        CapNhatSlotDaTab(m, kTab, profileSlot, t, "Chờ shop kế", "—", "Shop không còn SP cần gắn", phat: t == kTab);
                    BaoTienDoLuot();
                    vShop.ShopConLai.Clear();

                    if (hangShop.SoViecConLai > 0)
                        await NghiGiuaShopTrenProfileDaTabAsync(m, kTab, profileSlot, phien, ct);
                    return KetCucViecTienTrinh.Xong;
                }

                var soSpXongShop = 0;
                var soSpDaGanMoiThucTe = 0;
                var tongMang1 = dsSp.Count;
                var tabSlotCuoiShop = 1;
                var khoaLoiShop = new object();
                string? loaiLoiShop = null;
                string? tomTatLoiShop = null;
                var dungShop = false;
                string? lyDoShop = null;
                bool daCho429GiuaShop;
                lock (khoa429) daCho429GiuaShop = shopDaThuLaiSauCho429.Contains(khoaShop);

                if (dsSp.Count == 0)
                {
                    Log(email, $"[Tự động Product Man] [P{profileSlot}] {shop.ShopName}: không còn SP mới cần gắn — đồng bộ Hub bù cho các SP đã gắn từ lần trước…");
                }
                else
                {
                    // ── BƯỚC 2: Dựng bộ đệm CỤC BỘ & bộ điều khiển 2 mảng của riêng shop này (an toàn tuyệt đối khi M profile chạy M shop song song) ──
                    var verifiedFallback = demKq.ShopIdDaXacMinh;
                    if (string.IsNullOrWhiteSpace(verifiedFallback))
                        _svc.Results.DocSpShopIdTheoTaiKhoan(accountId).TryGetValue(khoaShop, out verifiedFallback);
                    boDemShop = BoDemGanVideoShop.TuKetQuaDem(shop, khoaShop, demKq.Dem, verifiedFallback);

                    var boDieuKhien = new BoDieuKhienSpGanVideo(dsSp);
                    tongMang1 = boDieuKhien.MangSpCanUp.Count;
                    if (tongMang1 != dsSp.Count)
                    {
                        var deltaKhuTrung = tongMang1 - dsSp.Count;
                        lock (_khoaTienDoLuot)
                        {
                            _spTongLuot.TryGetValue(khoaShop, out var tongCu);
                            var tongMoi = Math.Max(0, tongCu + deltaKhuTrung);
                            _spTongLuot[khoaShop] = tongMoi;
                            _tongSpLuot = Math.Max(0, _tongSpLuot + deltaKhuTrung);
                            if (m == 1) _spShopDangGan = tongMoi;
                        }
                        Interlocked.Add(ref tongSpCanGan, deltaKhuTrung);
                    }
                    KhiTaoBoDieuKhienSpChoTest?.Invoke(shop, boDieuKhien);

                    Log(email, demKq.Dem.TongSpDangBan is int tongLive
                        ? $"[Tự động Product Man] [P{profileSlot}] {shop.ShopName}: bộ đệm {tongLive} SP đang bán, cần gắn {tongMang1} SP" + (demKq.Dem.SoBoQua is int bq ? $" (bỏ qua {bq})" : "")
                        : $"[Tự động Product Man] [P{profileSlot}] {shop.ShopName}: cần gắn {tongMang1} SP");

                    // ── BƯỚC 3: Rút từng 1 SP từ Mảng 1 \ Mảng 2 trên tối đa K tab song song ──
                    var soTabChay = Math.Max(1, Math.Min(kTab, tongMang1));
                    Log(email, $"[Tự động Product Man] [P{profileSlot}] {shop.ShopName}: khởi chạy 2 mảng điều khiển ({tongMang1} SP, rút từng SP) trên {soTabChay} tab.");

                    for (var tDu = soTabChay + 1; tDu <= kTab; tDu++)
                        CapNhatSlotDaTab(m, kTab, profileSlot, tDu, "Chờ shop kế", "—", $"Shop chỉ có {tongMang1} SP — chờ shop kế…", phat: false);
                    BaoTienDoLuot();

                    void GhiLoiCucBo(string? loai, string? tomTat)
                    {
                        lock (khoaLoiShop)
                        {
                            var uuMoi = UuTienLoaiLoiVideo(loai);
                            var uuCu = UuTienLoaiLoiVideo(loaiLoiShop);
                            if (uuMoi >= uuCu)
                            {
                                if (!string.IsNullOrEmpty(loai)) loaiLoiShop = loai;
                                if (!string.IsNullOrWhiteSpace(tomTat)) tomTatLoiShop = tomTat;
                            }
                            else if (string.IsNullOrWhiteSpace(tomTatLoiShop) && !string.IsNullOrWhiteSpace(tomTat))
                            {
                                tomTatLoiShop = tomTat;
                            }
                        }
                    }

                    var canGianCachMoTab = (!boQuaPhienThat && ThanGanVideoTrenTab is null) || ChoGianCachVaoShopVideoChoTest is not null;
                    using var khoaMoTabPhu = new SemaphoreSlim(1, 1);
                    var tabPhuDaMo = new HashSet<int>();
                    var phienChetGiuaShop = 0;

                    async Task<(bool DungShop, string? LyDoShop, int TabSlotCuoi)> ChayHaiMangTrenCacTabAsync(BoDieuKhienSpGanVideo bdk, int soTab)
                    {
                        using var ctsDungShop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        using var ctsNghiSp = CancellationTokenSource.CreateLinkedTokenSource(ctsDungShop.Token);
                        var khoaDungShop = new object();
                        var dungTrongDot = false;
                        string? lyDoTrongDot = null;
                        var tabSlotCuoi = 1;

                        void DatDungDot(string lyDo)
                        {
                            lock (khoaDungShop)
                            {
                                if (!dungTrongDot)
                                {
                                    dungTrongDot = true;
                                    lyDoTrongDot = lyDo;
                                }
                            }
                        }

                        for (var t = 1; t <= soTab; t++)
                            bdk.BaoTabVaoShop(t);

                        async Task ChayMotTabAsync(int tabSlot)
                        {
                            var globalSlot = SlotDaTab(profileSlot, tabSlot, kTab);
                            try
                            {
                                // Giãn cách mở tab phụ lần đầu TRƯỚC khi rút SP để không giữ khoá SP trong lúc đợi mở tab
                                if (tabSlot >= 2 && canGianCachMoTab)
                                {
                                    var canCho = false;
                                    lock (tabPhuDaMo) canCho = tabPhuDaMo.Add(tabSlot);
                                    if (canCho)
                                    {
                                        if (!bdk.ConSpChuaAiLay || ctsDungShop.IsCancellationRequested)
                                            return;
                                        CapNhatSlotDaTab(m, kTab, profileSlot, tabSlot, "Đang mở tab", shop.ShopName, "Đợi giãn cách mở tab phụ…", phat: true);
                                        await khoaMoTabPhu.WaitAsync(ctsDungShop.Token);
                                        try
                                        {
                                            if (!bdk.ConSpChuaAiLay || ctsDungShop.IsCancellationRequested)
                                            {
                                                CapNhatSlotDaTab(m, kTab, profileSlot, tabSlot, "Chờ xong shop", shop.ShopName, "Đã hoàn tất phần việc", phat: true);
                                                return;
                                            }
                                            await ChoGianCachVaoShopAsync(GianCachMoTabGanVideo, ctsDungShop.Token);
                                        }
                                        finally
                                        {
                                            khoaMoTabPhu.Release();
                                        }
                                    }
                                }

                                while (!ctsDungShop.IsCancellationRequested)
                                {
                                    var lay = bdk.ThuLaySpTiepTheo(tabSlot);
                                    if (lay.TrangThai == TrangThaiLaySp.HetViec)
                                    {
                                        CapNhatSlotDaTab(m, kTab, profileSlot, tabSlot, "Chờ xong shop", shop.ShopName, "Đã hoàn tất phần việc", phat: false);
                                        break;
                                    }

                                    if (lay.TrangThai == TrangThaiLaySp.ChoTabKhac)
                                    {
                                        var chiTietCho = lay.DangNhuongTabKhac
                                            ? $"Nhường SP lỗi cho tab khác thử lại (đã xong {bdk.SoIdDaUpXong}/{tongMang1} SP)…"
                                            : $"Hết SP chờ (đã xong {bdk.SoIdDaUpXong}/{tongMang1} SP) — đợi tiến trình cuối hoàn tất…";
                                        CapNhatSlotDaTab(m, kTab, profileSlot, tabSlot, lay.DangNhuongTabKhac ? "Chờ đổi tab" : "Chờ xong shop", shop.ShopName, chiTietCho, phat: true);
                                        try
                                        {
                                            if (lay.TinHieuCho is not null)
                                                await lay.TinHieuCho.WaitAsync(ctsDungShop.Token);
                                            else
                                                await bdk.DoiThayDoiAsync(ctsDungShop.Token);
                                        }
                                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                                        {
                                            break;
                                        }
                                        continue;
                                    }

                                    var sp = lay.Sp;
                                    var idSp = sp.KhoaSp;
                                    var ids = new[] { idSp };
                                    KetQuaGanVideoMotShop gan;
                                    bool daNhanLenh = false;
                                    try
                                    {
                                        var preplanned = boDemShop.LayKeHoachLo(ids, demKq.ShopIdDaXacMinh);
                                        KhiChuanBiLoPreplannedChoTest?.Invoke(globalSlot, shop, preplanned);

                                        DangKyTabDangGanShop(globalSlot, khoaShop);
                                        CapNhatSlotDaTab(
                                            m, kTab, profileSlot, tabSlot,
                                            "Đang gắn video",
                                            shop.ShopName,
                                            $"SP {lay.ViTri1Based}/{tongMang1} ({idSp}) — đã xong {bdk.SoIdDaUpXong}/{tongMang1}",
                                            phat: false);
                                        CapNhatDongShopDangLam(khoaShop, chiaShop: false);

                                        bool canHan;
                                        lock (_khoaWorker) canHan = !_phienDaNhanLenhSellerApp.Contains(profileSlot);

                                        void BaoTienDoTab(string text)
                                        {
                                            daNhanLenh = true;
                                            if (!string.IsNullOrWhiteSpace(text))
                                                CapNhatSlotDaTab(m, kTab, profileSlot, tabSlot, "Đang gắn video", shop.ShopName, $"[SP {lay.ViTri1Based}/{tongMang1}] {text}");
                                            GhiNhanSpDangGanTuTienDo(khoaShop, globalSlot, text, ids.Length);
                                        }

                                        try
                                        {
                                            if (ThanGanVideoTrenTab is { } ganGia)
                                            {
                                                gan = await ganGia(profileSlot, tabSlot, shop, ids, preplanned, BaoTienDoTab, ctsDungShop.Token);
                                            }
                                            else
                                            {
                                                gan = await phien!.GanVideoTrenTabShopDangMoAsync(
                                                    shop,
                                                    khoaSlot,
                                                    tabSlot,
                                                    ids,
                                                    preplanned,
                                                    demKq.ShopIdDaXacMinh,
                                                    ctsDungShop.Token,
                                                    tienDo: BaoTienDoTab,
                                                    canHanNhanLenh: canHan,
                                                    skipSync: true);
                                            }
                                        }
                                        finally
                                        {
                                            XoaSpDangGanCuaSlot(khoaShop, globalSlot);
                                            GoDangKyTabDangGanShop(globalSlot, khoaShop);
                                        }

                                        if (gan.Ok || daNhanLenh || gan.CoDanhSach)
                                        {
                                            lock (_khoaWorker) _phienDaNhanLenhSellerApp.Add(profileSlot);
                                        }

                                        if (gan.Captcha || gan.Loai == "captcha")
                                        {
                                            _giuCuaSoCaptcha = true;
                                            var lyCap = $"captcha ở P{profileSlot} Tab {tabSlot}: {gan.TomTat}";
                                            DatDungTienTrinh("captcha", gan.TomTat);
                                            DatDungDot(lyCap);
                                            bdk.BaoKetQuaMotSp(tabSlot, idSp, daUpXong: false, khongTinhLanLoi: true, ngungRutMoi: true);
                                            ctsDungShop.Cancel();
                                            break;
                                        }

                                        if (LaDungCaLuotTheoLoai(gan.Loai, gan.TomTat))
                                        {
                                            var loaiDung = SuyLoaiDung(gan.Loai, gan.TomTat);
                                            DatDungTienTrinh(loaiDung, gan.TomTat);
                                            DatDungDot($"{loaiDung} ở P{profileSlot} Tab {tabSlot}: {gan.TomTat}");
                                            bdk.BaoKetQuaMotSp(tabSlot, idSp, daUpXong: false, khongTinhLanLoi: true, ngungRutMoi: true);
                                            ctsDungShop.Cancel();
                                            break;
                                        }

                                        if (gan.DaGan.Count > 0)
                                        {
                                            Interlocked.Add(ref soSpDaGanMoiThucTe, gan.DaGan.Count);
                                            lock (khoaChuaSync) shopCoSpMoiChuaSync.Add(khoaShop);
                                        }

                                        var daUpXong = gan.DaGan.Any(x => string.Equals(x.KhoaSp, idSp, StringComparison.Ordinal))
                                            || gan.BoQua.Any(x => x.LaDaCoVideo && string.Equals(x.KhoaSp, idSp, StringComparison.Ordinal));

                                        if (!gan.Ok && !boQuaPhienThat)
                                        {
                                            if (Volatile.Read(ref phienChetGiuaShop) != 0)
                                            {
                                                var kqBaoChetTruoc = bdk.BaoKetQuaMotSp(tabSlot, idSp, daUpXong, khongTinhLanLoi: true, ngungRutMoi: true);
                                                if (kqBaoChetTruoc.DaThemVaoMang2)
                                                {
                                                    Interlocked.Increment(ref soSpXongShop);
                                                    CongSpXongShopDaTab(khoaShop, shop.ShopName, 1);
                                                }
                                                if (kqBaoChetTruoc.LaTienTrinhCuoiCung)
                                                    Volatile.Write(ref tabSlotCuoi, tabSlot);
                                                ctsNghiSp.Cancel();
                                                break;
                                            }

                                            var kenhChetTab = false;
                                            try { kenhChetTab = !phien!.KenhConSong && !await phien.ChoKenhSongLaiAsync(ctsDungShop.Token); }
                                            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
                                            catch (OperationCanceledException) { throw; }
                                            catch { kenhChetTab = true; }
                                            if (kenhChetTab)
                                            {
                                                Volatile.Write(ref phienChetGiuaShop, 1);
                                                var kqBaoChet = bdk.BaoKetQuaMotSp(tabSlot, idSp, daUpXong, khongTinhLanLoi: true, ngungRutMoi: true);
                                                if (kqBaoChet.DaThemVaoMang2)
                                                {
                                                    Interlocked.Increment(ref soSpXongShop);
                                                    CongSpXongShopDaTab(khoaShop, shop.ShopName, 1);
                                                }
                                                if (kqBaoChet.LaTienTrinhCuoiCung)
                                                    Volatile.Write(ref tabSlotCuoi, tabSlot);
                                                ctsNghiSp.Cancel();
                                                CapNhatSlotDaTab(m, kTab, profileSlot, tabSlot, "Mất kết nối", shop.ShopName, "Trình duyệt/kênh cầu nối đã đóng — ngừng rút thêm SP", phat: true);
                                                break;
                                            }
                                        }

                                        if (!daUpXong)
                                        {
                                            if (gan.LoiSp.Count > 0)
                                            {
                                                var mau = string.Join("; ", gan.LoiSp.Take(3).Select(x =>
                                                    string.IsNullOrWhiteSpace(x.LyDo) ? x.KhoaSp : $"{x.KhoaSp}: {x.LyDo}"));
                                                Log(email, $"[Tự động Product Man] {shop.ShopName} (P{profileSlot} Tab {tabSlot}): {gan.LoiSp.Count} SP lỗi ({mau})");
                                            }

                                            GhiLoiCucBo(gan.Loai, gan.TomTat);
                                            GhiNhanLoiShopVideo(khoaShop, gan.Loai, gan.TomTat);

                                            if (gan.Loai is "rate-limit" or "forbidden")
                                            {
                                                var kqBao429 = bdk.BaoKetQuaMotSp(tabSlot, idSp, daUpXong: false, khongTinhLanLoi: true, ngungRutMoi: true);
                                                if (kqBao429.LaTienTrinhCuoiCung)
                                                    Volatile.Write(ref tabSlotCuoi, tabSlot);
                                                ctsNghiSp.Cancel();
                                                CapNhatSlotDaTab(
                                                    m, kTab, profileSlot, tabSlot,
                                                    "Shopee từ chối",
                                                    shop.ShopName,
                                                    gan.Loai == "rate-limit" ? "Gặp HTTP 429 — ngừng rút thêm SP" : "Gặp HTTP 403 — ngừng rút thêm SP",
                                                    phat: true);
                                                break;
                                            }
                                        }

                                        var kqBao = bdk.BaoKetQuaMotSp(tabSlot, idSp, daUpXong);
                                        if (kqBao.DaThemVaoMang2)
                                        {
                                            Interlocked.Increment(ref soSpXongShop);
                                            CongSpXongShopDaTab(khoaShop, shop.ShopName, 1);
                                        }
                                        if (kqBao.LaTienTrinhCuoiCung)
                                        {
                                            Volatile.Write(ref tabSlotCuoi, tabSlot);
                                            ctsNghiSp.Cancel();
                                            break;
                                        }

                                        // Nhịp nghỉ chống 429 giữa các SP trên cùng tab (chỉ khi gắn thật và Mảng 1 còn SP chưa ai lấy)
                                        var canNghiGiuaSp = (!boQuaPhienThat && ThanGanVideoTrenTab is null) || NghiGiuaSpTrenTabDaTabChoTest is not null;
                                        var laBoQuaNhanh = daUpXong && gan.DaGan.Count == 0 && gan.LoiSp.Count == 0 && gan.ChuaXacMinhSp.Count == 0;
                                        if (canNghiGiuaSp && !laBoQuaNhanh && bdk.ConSpChuaAiLay && !ctsNghiSp.IsCancellationRequested)
                                        {
                                            var minMs = (long)Math.Max(0, GianCachNghiGiuaSpToiThieu.TotalMilliseconds);
                                            var maxMs = (long)Math.Max(minMs, GianCachNghiGiuaSpToiDa.TotalMilliseconds);
                                            var delayMs = maxMs > minMs ? Random.Shared.NextInt64(minMs, maxMs + 1) : minMs;
                                            var thoiGianNghi = TimeSpan.FromMilliseconds(delayMs);
                                            try
                                            {
                                                if (NghiGiuaSpTrenTabDaTabChoTest is { } nghiSpGia)
                                                {
                                                    CapNhatSlotDaTab(m, kTab, profileSlot, tabSlot, "Đang tạm nghỉ", shop.ShopName, $"Đang tạm nghỉ giữa các SP — đã xong {bdk.SoIdDaUpXong}/{tongMang1} SP");
                                                    await nghiSpGia(profileSlot, tabSlot, shop, thoiGianNghi, ctsNghiSp.Token);
                                                }
                                                else
                                                {
                                                    var conLai = thoiGianNghi;
                                                    while (conLai > TimeSpan.Zero && !ctsNghiSp.IsCancellationRequested && bdk.ConSpChuaAiLay)
                                                    {
                                                        var conGiay = Math.Max(1, (int)Math.Ceiling(conLai.TotalSeconds));
                                                        CapNhatSlotDaTab(
                                                            m, kTab, profileSlot, tabSlot,
                                                            "Đang gắn video",
                                                            shop.ShopName,
                                                            $"Đang tạm nghỉ giữa các SP (còn {conGiay} giây) — đã xong {bdk.SoIdDaUpXong}/{tongMang1} SP");
                                                        var buoc = conLai > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : conLai;
                                                        await Task.Delay(buoc, ctsNghiSp.Token);
                                                        conLai -= buoc;
                                                    }
                                                }
                                            }
                                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                                            {
                                                // Đợt vừa hết SP hoặc cần dừng sớm — quay lại kiểm tra điều kiện vòng lặp
                                            }
                                        }
                                    }
                                    finally
                                    {
                                        bdk.DamBaoTraSpNeuConGiu(tabSlot, idSp);
                                    }
                                }
                            }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                            {
                                // Một tab khác đã kích hoạt dừng shop (captcha/lỗi chặn cả lượt)
                            }
                            catch
                            {
                                ctsDungShop.Cancel();
                                throw;
                            }
                            finally
                            {
                                bdk.BaoTabRoiShop(tabSlot);
                            }
                        }

                        var cacTask = Enumerable.Range(1, soTab)
                            .Select(t => Task.Run(() => ChayMotTabAsync(t)))
                            .ToArray();
                        await Task.WhenAll(cacTask);
                        ct.ThrowIfCancellationRequested();

                        var slotCuoi = bdk.TabSlotCuoiCung ?? Volatile.Read(ref tabSlotCuoi);
                        return (dungTrongDot, lyDoTrongDot, slotCuoi);
                    }

                    (dungShop, lyDoShop, tabSlotCuoiShop) = await ChayHaiMangTrenCacTabAsync(boDieuKhien, soTabChay);
                    ct.ThrowIfCancellationRequested();

                    if (!dungShop && Volatile.Read(ref phienChetGiuaShop) != 0)
                    {
                        await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, profileSlot, m, kTab, hangShop, ct);
                        if (!ConSlotHoatDong())
                        {
                            var lyHet = $"Không còn profile nào hoạt động sau khi mất kết nối ở shop {shop.ShopName}.";
                            DatDungTienTrinh("other", lyHet);
                            return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyHet, "other");
                        }
                        TraShopVeCho(khoaShop, "Mất kết nối trình duyệt — giao lại shop…");
                        return new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, CoTienTrien: Volatile.Read(ref soSpDaGanMoiThucTe) > 0);
                    }

                    // Nếu gặp 429 giữa lúc gắn trên shop này và được phép chờ nguội thử lại 1 lần ngay trong shop đang mở
                    if (!dungShop && Volatile.Read(ref soSpXongShop) < tongMang1)
                    {
                        string? loaiHien;
                        lock (khoaLoiShop) loaiHien = loaiLoiShop;
                        var canCho429 = false;
                        lock (khoa429)
                        {
                            if (loaiHien == "rate-limit"
                                && OrdersBridgeSession.QuyetDinhSauLoaiLoi(loaiHien, _so429LienTiepVideo, _soLanCho429Video, daCho429GiuaShop)
                                    == OrdersBridgeSession.HanhDongSauLoi.ChoRoiThuLai)
                            {
                                _soLanCho429Video++;
                                shopDaThuLaiSauCho429.Add(khoaShop);
                                canCho429 = true;
                                daCho429GiuaShop = true;
                            }
                        }

                        if (canCho429)
                        {
                            await ChoNguoiProfileDaTabAsync(m, kTab, profileSlot, OrdersBridgeSession.ChoSauRateLimit, ct);
                            lock (khoaLoiShop) { loaiLoiShop = null; tomTatLoiShop = null; }
                            lock (_khoaLoaiLoiShopVideo) { _loaiLoiShopVideo.Remove(khoaShop); _tomTatLoiShopVideo.Remove(khoaShop); }
                            boDieuKhien.MoLaiSauChoNguoi();
                            var soConLai = boDieuKhien.SoSpConChuaGiaiQuyet;
                            if (soConLai > 0)
                            {
                                var soTabLai = Math.Max(1, Math.Min(kTab, soConLai));
                                for (var tDu = soTabLai + 1; tDu <= kTab; tDu++)
                                    CapNhatSlotDaTab(m, kTab, profileSlot, tDu, "Chờ shop kế", "—", $"Shop chỉ còn {soConLai} SP — chờ shop kế…", phat: false);
                                (dungShop, lyDoShop, tabSlotCuoiShop) = await ChayHaiMangTrenCacTabAsync(boDieuKhien, soTabLai);
                                ct.ThrowIfCancellationRequested();

                                if (!dungShop && Volatile.Read(ref phienChetGiuaShop) != 0)
                                {
                                    await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, profileSlot, m, kTab, hangShop, ct);
                                    if (!ConSlotHoatDong())
                                    {
                                        var lyHet = $"Không còn profile nào hoạt động sau khi mất kết nối ở shop {shop.ShopName}.";
                                        DatDungTienTrinh("other", lyHet);
                                        return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyHet, "other");
                                    }
                                    TraShopVeCho(khoaShop, "Mất kết nối trình duyệt — giao lại shop…");
                                    return new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, CoTienTrien: Volatile.Read(ref soSpDaGanMoiThucTe) > 0);
                                }
                            }
                        }
                    }
                }

                // ── BƯỚC 4: Đồng bộ Hub chốt cuối 1 lần trên tiến trình/tab hoàn tất cuối cùng, rồi đóng tab phụ 2..K và Tab 1 về picker ──
                var vePickerOk = true;
                var capKhiKetShop = false;
                var canDongBoHub = false;
                var syncOk = true;
                string? syncTomTat = null;
                string? syncLoai = null;
                if (!ct.IsCancellationRequested && !_giuCuaSoCaptcha)
                {
                    bool coSpChuaSync;
                    lock (khoaChuaSync) coSpChuaSync = shopCoSpMoiChuaSync.Contains(khoaShop);
                    canDongBoHub = (Volatile.Read(ref soSpDaGanMoiThucTe) > 0 || coSpChuaSync) && !dungShop;
                    var slotDongBo = canDongBoHub ? Math.Clamp(tabSlotCuoiShop, 1, Math.Max(1, kTab)) : 1;
                    KhiChotDongBoTrenTabCuoiChoTest?.Invoke(profileSlot, slotDongBo, shop, canDongBoHub);
                    for (var t = 1; t <= kTab; t++)
                    {
                        if (t == slotDongBo)
                        {
                            CapNhatSlotDaTab(
                                m, kTab, profileSlot, t,
                                canDongBoHub ? "Đang đồng bộ Hub" : "Đang đóng shop",
                                shop.ShopName,
                                canDongBoHub ? "Tiến trình cuối đang đồng bộ SP lên Hub…" : "Đóng các tab shop về trang chọn shop…",
                                phat: t == kTab);
                        }
                        else
                        {
                            CapNhatSlotDaTab(
                                m, kTab, profileSlot, t,
                                "Chờ shop kế",
                                "—",
                                canDongBoHub ? $"Đã xong phần việc — chờ Tab {slotDongBo} đồng bộ Hub…" : "Đã đóng tab phụ",
                                phat: t == kTab);
                        }
                    }
                    if (canDongBoHub)
                    {
                        int xongTam, tongTam;
                        lock (_khoaTienDoLuot)
                        {
                            var xCur = Volatile.Read(ref soSpXongShop);
                            tongTam = _spTongLuot.TryGetValue(khoaShop, out var tL) && tL > 0 ? tL : tongMang1;
                            xongTam = _spXongLuot.TryGetValue(khoaShop, out var xL) && xL > xCur ? xL : xCur;
                        }
                        CapNhatTomTatShopDaTab(
                            khoaShop,
                            shop.ShopName,
                            tongTam > 0 ? $"đang đồng bộ Hub ({xongTam}/{tongTam} SP)…" : "đang đồng bộ Hub…",
                            ChuTienTrinhDongBoDaTab(m, kTab, profileSlot, slotDongBo));
                    }

                    if (ThanKetThucShopDaTab is { } ketGia)
                    {
                        var kqKet = await ketGia(profileSlot, shop, canDongBoHub, ct);
                        vePickerOk = kqKet.VePickerOk;
                        capKhiKetShop = kqKet.Captcha;
                        syncOk = !canDongBoHub || kqKet.SyncOk;
                        syncTomTat = kqKet.SyncTomTat;
                        syncLoai = kqKet.SyncLoai;
                    }
                    else if (ThanDongBoVaDongShopDaTab is { } dongGia)
                    {
                        var (veGia, syncGia) = await dongGia(profileSlot, shop, canDongBoHub, ct);
                        vePickerOk = veGia;
                        syncOk = !canDongBoHub || syncGia;
                        if (!syncOk)
                        {
                            syncTomTat = "đồng bộ Hub thất bại";
                            syncLoai = "other";
                        }
                    }
                    else
                    {
                        var kqKet = await phien!.DongTabPhuVaDongBoShopAsync(
                            shop,
                            khoaSlot,
                            demKq.ShopIdDaXacMinh,
                            canDongBoHub,
                            ct,
                            text => CapNhatSlotDaTab(m, kTab, profileSlot, slotDongBo, "Đang đồng bộ Hub", shop.ShopName, text),
                            tabSlotDongBo: slotDongBo);
                        vePickerOk = kqKet.VePickerOk;
                        capKhiKetShop = kqKet.Captcha;
                        syncOk = !canDongBoHub || kqKet.SyncOk;
                        syncTomTat = kqKet.SyncTomTat;
                        syncLoai = kqKet.SyncLoai;
                    }

                    if (canDongBoHub && syncOk && !capKhiKetShop)
                    {
                        lock (khoaChuaSync) shopCoSpMoiChuaSync.Remove(khoaShop);
                    }
                }

                if (capKhiKetShop)
                {
                    _giuCuaSoCaptcha = true;
                    var lyCapKet = $"captcha ở profile {profileSlot} khi kết thúc shop {shop.ShopName}";
                    DatDungTienTrinh("captcha", lyCapKet);
                    var motCapKet = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, "captcha", "captcha");
                    lock (ketShop) ketShop[khoaShop] = motCapKet;
                    GhiKetQuaTienDo(motCapKet);
                    return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyCapKet, "captcha");
                }

                if (!boQuaPhienThat && !_giuCuaSoCaptcha && (!vePickerOk || !phien!.KenhConSong))
                {
                    await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, profileSlot, m, kTab, hangShop, ct, ghiLoiChuanBi: false);
                }

                if (dungShop)
                {
                    return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyDoShop ?? $"{ten} dừng cả lượt.", _loaiDungTienTrinh);
                }

                var xongSpCuoi = Volatile.Read(ref soSpXongShop);
                int tongSpBaoCao;
                int xongSpBaoCao;
                lock (_khoaTienDoLuot)
                {
                    tongSpBaoCao = _spTongLuot.TryGetValue(khoaShop, out var tLuot) && tLuot > 0 ? tLuot : tongMang1;
                    xongSpBaoCao = _spXongLuot.TryGetValue(khoaShop, out var xLuot) && xLuot > xongSpCuoi ? xLuot : xongSpCuoi;
                }
                if (xongSpCuoi >= tongMang1 && tongSpBaoCao > xongSpBaoCao)
                    xongSpBaoCao = tongSpBaoCao;

                if (canDongBoHub && !syncOk)
                {
                    Log(email, $"[Tự động Product Man] [P{profileSlot}] {shop.ShopName}: đồng bộ Hub cuối shop thất bại — {syncTomTat ?? "không rõ lý do"}");
                    if (LaDungCaLuotTheoLoai(syncLoai, syncTomTat))
                    {
                        var loaiDungSync = SuyLoaiDung(syncLoai, syncTomTat);
                        DatDungTienTrinh(loaiDungSync, syncTomTat);
                        var motDungSync = new KetQuaQuanLySpMotShop(
                            khoaShop,
                            shop.ShopName ?? "",
                            false,
                            tongSpBaoCao > 0
                                ? $"đã gắn {xongSpBaoCao}/{tongSpBaoCao} SP nhưng đồng bộ Hub lỗi: {syncTomTat ?? loaiDungSync}"
                                : $"đồng bộ Hub lỗi: {syncTomTat ?? loaiDungSync}",
                            loaiDungSync);
                        lock (ketShop) ketShop[khoaShop] = motDungSync;
                        GhiKetQuaTienDo(motDungSync);
                        return new KetQuaLamViec(
                            KetCucViecTienTrinh.DungCaLuot,
                            $"{loaiDungSync} ở profile {profileSlot} khi đồng bộ Hub shop {shop.ShopName}: {syncTomTat ?? loaiDungSync}",
                            loaiDungSync);
                    }
                }

                // ── BƯỚC 5: Ghi kết quả shop vào vòng & bảng tiến độ, nghỉ trước shop kế ──
                KetQuaQuanLySpMotShop mot;
                if (xongSpCuoi >= tongMang1 && (!canDongBoHub || syncOk))
                {
                    var tomXong = tongSpBaoCao > 0
                        ? $"gắn xong {xongSpBaoCao}/{tongSpBaoCao} SP"
                        : "đã đồng bộ Hub";
                    mot = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", true, tomXong);
                    Interlocked.Increment(ref soShopXong);
                    Interlocked.Increment(ref _soShopXongLuot);
                    lock (khoa429) CapNhatBoDem429Video(null, shop.ShopName ?? khoaShop);
                    lock (_khoaLoaiLoiShopVideo) { _loaiLoiShopVideo.Remove(khoaShop); _tomTatLoiShopVideo.Remove(khoaShop); }
                }
                else
                {
                    string? loaiGan;
                    string? tomLoiGan;
                    lock (khoaLoiShop)
                    {
                        loaiGan = loaiLoiShop;
                        tomLoiGan = tomTatLoiShop;
                    }

                    string tomGanLoi;
                    if (xongSpCuoi >= tongMang1)
                    {
                        loaiGan = syncLoai ?? "other";
                        tomGanLoi = tongSpBaoCao > 0
                            ? $"đã gắn {xongSpBaoCao}/{tongSpBaoCao} SP nhưng đồng bộ Hub lỗi: {syncTomTat ?? "không rõ lý do"}"
                            : $"đồng bộ Hub lỗi: {syncTomTat ?? "không rõ lý do"}";
                    }
                    else
                    {
                        tomGanLoi = string.IsNullOrWhiteSpace(tomLoiGan)
                            ? $"gắn {xongSpBaoCao}/{tongSpBaoCao} SP"
                            : $"gắn {xongSpBaoCao}/{tongSpBaoCao} SP — {tomLoiGan}";
                        if (canDongBoHub && !syncOk)
                        {
                            tomGanLoi += $" (đồng bộ Hub cũng lỗi: {syncTomTat ?? "không rõ lý do"})";
                            if (string.IsNullOrEmpty(loaiGan))
                                loaiGan = syncLoai ?? "other";
                        }
                    }

                    OrdersBridgeSession.HanhDongSauLoi hanhDongGan;
                    string? lyDoDung429 = null;
                    var canCho429CuoiShop = false;
                    lock (khoa429)
                    {
                        hanhDongGan = OrdersBridgeSession.QuyetDinhSauLoaiLoi(loaiGan, _so429LienTiepVideo, _soLanCho429Video, daCho429GiuaShop);
                        if (hanhDongGan == OrdersBridgeSession.HanhDongSauLoi.DungCaLuot && loaiGan == "rate-limit")
                            lyDoDung429 = OrdersBridgeSession.LyDoDungRateLimitLienTiep(_ten429LienTiepVideo.Append(shop.ShopName ?? khoaShop).ToList(), _soLanCho429Video);
                        else if (hanhDongGan == OrdersBridgeSession.HanhDongSauLoi.ChoRoiThuLai)
                        {
                            _soLanCho429Video++;
                            shopDaThuLaiSauCho429.Add(khoaShop);
                            canCho429CuoiShop = true;
                        }
                    }

                    if (canCho429CuoiShop)
                    {
                        await ChoNguoiProfileDaTabAsync(m, kTab, profileSlot, OrdersBridgeSession.ChoSauRateLimit, ct);
                        lock (_khoaLoaiLoiShopVideo) { _loaiLoiShopVideo.Remove(khoaShop); _tomTatLoiShopVideo.Remove(khoaShop); }
                        TraShopVeCho(khoaShop, "Đã chờ nguội 429 — thử lại shop…");
                        return new KetQuaLamViec(KetCucViecTienTrinh.LoiGiaoLai, CoTienTrien: true);
                    }

                    if (hanhDongGan == OrdersBridgeSession.HanhDongSauLoi.DungCaLuot)
                    {
                        var lyDung = lyDoDung429 ?? $"Gắn video shop {shop.ShopName} lỗi ({loaiGan}).";
                        DatDungTienTrinh(loaiGan, lyDung);
                        mot = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, tomGanLoi, loaiGan);
                        lock (ketShop) ketShop[khoaShop] = mot;
                        GhiKetQuaTienDo(mot);
                        return new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyDung, loaiGan);
                    }

                    mot = new KetQuaQuanLySpMotShop(khoaShop, shop.ShopName ?? "", false, tomGanLoi, loaiGan);
                    Interlocked.Increment(ref soShopLoi);
                    if (VongTuDong.TinhLaDaToiLuot(mot))
                        Interlocked.Increment(ref _soShopXongLuot);
                    lock (khoa429) CapNhatBoDem429Video(loaiGan, shop.ShopName ?? khoaShop);
                }

                lock (ketShop) ketShop[khoaShop] = mot;
                if (mot.Ok)
                {
                    GhiVongVaBangShopVideo(accountId, email, viec, mot, coVong, daDanhDauLuot);
                }
                else
                {
                    Log(email, $"[Tự động Product Man] {mot.ShopName}: LỖI — {mot.TomTat}");
                    if (coVong)
                    {
                        try
                        {
                            if (VongTuDong.GhiKetQuaShop(KhoVong, accountId, viec, mot, GioVongTuDong()))
                                lock (daDanhDauLuot) daDanhDauLuot.Add(khoaShop);
                        }
                        catch { /* phụ */ }
                    }
                    GhiKetQuaTienDo(mot);
                }

                for (var t = 1; t <= kTab; t++)
                    CapNhatSlotDaTab(m, kTab, profileSlot, t, "Chờ shop kế", "—", $"Đã xong {shop.ShopName}", phat: t == kTab);
                BaoTienDoLuot();
                vShop.ShopConLai.Clear();

                if (hangShop.SoViecConLai > 0)
                    await NghiGiuaShopTrenProfileDaTabAsync(m, kTab, profileSlot, phien, ct);

                return KetCucViecTienTrinh.Xong;
            }

            _hangDoiHienTai = hangShop;
            bool dungCa;
            string? lyDoDung;
            try
            {
                (_, _, dungCa, lyDoDung) = await HangDoiTienTrinh.ChayAsync(
                    hangShop,
                    m,
                    LamMotShopTrenProfileAsync,
                    msg => Log(email, msg.StartsWith("[Tự động]", StringComparison.Ordinal) ? "[Tự động Product Man]" + msg["[Tự động]".Length..] : msg),
                    cts.Token,
                    choSlotSau: null,
                    SlotTamNgatHienTai());
            }
            finally
            {
                if (ReferenceEquals(_hangDoiHienTai, hangShop))
                    _hangDoiHienTai = null;
            }

            if (!cts.IsCancellationRequested && !dungCa)
            {
                var coShopBo = false;
                foreach (var s in shops)
                {
                    var khoaS = OrdersBridgeSession.KhoaShop(s);
                    bool daCoKet;
                    lock (ketShop) daCoKet = ketShop.ContainsKey(khoaS);
                    if (daCoKet) continue;

                    var motBo = new KetQuaQuanLySpMotShop(
                        khoaS,
                        s.ShopName ?? "",
                        false,
                        $"lỗi kết nối/giao lại quá {ChiaViecTienTrinh.TranGiaoLai} lần",
                        "other");
                    lock (ketShop) ketShop[khoaS] = motBo;
                    Interlocked.Increment(ref soShopLoi);
                    if (VongTuDong.TinhLaDaToiLuot(motBo))
                        Interlocked.Increment(ref _soShopXongLuot);
                    Log(email, $"[Tự động Product Man] {motBo.ShopName}: LỖI — {motBo.TomTat}");
                    if (coVong)
                    {
                        try
                        {
                            if (VongTuDong.GhiKetQuaShop(KhoVong, accountId, viec, motBo, GioVongTuDong()))
                                lock (daDanhDauLuot) daDanhDauLuot.Add(khoaS);
                        }
                        catch { /* phụ */ }
                    }
                    GhiKetQuaTienDo(motBo);
                    coShopBo = true;
                }
                if (coShopBo)
                    BaoTienDoLuot();
            }

            if (cts.IsCancellationRequested)
            {
                cauCuoi = $"Đã dừng {ten}.";
            }
            else if (dungCa)
            {
                cauCuoi = lyDoDung ?? $"{ten} dừng cả lượt.";
            }
            else if (tongSpCanGan == 0 && soShopLoi == 0)
            {
                cauCuoi = "không có SP nào cần gắn video";
            }
            else
            {
                var moTaKet = kTab > 1 ? $"{m} profile × {kTab} tab" : $"{m} tiến trình";
                cauCuoi = $"{ten} xong {soShopXong}/{shops.Count} shop" + (soShopLoi > 0 ? $", lỗi {soShopLoi}" : "") + $" ({moTaKet}).";
            }

            if (shopHienCo is not null && coVong)
            {
                List<KetQuaQuanLySpMotShop> dsKetShop;
                lock (ketShop) dsKetShop = ketShop.Values.ToList();
                var kqTong = new KetQuaQuanLySp(dsKetShop, shops.Count, dungCa && (lyDoDung?.Contains("captcha", StringComparison.OrdinalIgnoreCase) ?? false), dungCa ? cauCuoi : null, null);
                var ketThucVong = !_daLocTheoTickLuot && VongTuDong.QuyetDinhSauLuot(cts.IsCancellationRequested, kqTong);
                var khongTinhDungSom = cts.IsCancellationRequested || (_daLocTheoTickLuot && VongTuDong.QuyetDinhSauLuot(cts.IsCancellationRequested, kqTong));
                KetThucLuotVong(accountId, email, viec, shopHienCo, ketThucVong, kqTong.ShopGayDung, DaDanhDauThem(daDanhDauLuot, kqTong.ShopGayDung), kqTong, khongTinhDungSom, danhSachDayDu);
            }
            if (soBoQuaLuot > 0)
                cauCuoi += $" (chạy tiếp vòng dở: bỏ qua {soBoQuaLuot} shop đã chạy từ lượt trước)";
            Log(email, "[Tự động Product Man] " + cauCuoi);
            return cauCuoi;
        }
        catch (OperationCanceledException)
        {
            cauCuoi = $"Đã dừng {ten}.";
            Log(email, "[Tự động Product Man] " + cauCuoi);
            if (shopHienCo is not null && coVong)
                KetThucLuotVong(accountId, email, viec, shopHienCo, false, null, DaDanhDauThem(daDanhDauLuot, null), null, true, danhSachDayDu);
            return cauCuoi;
        }
        catch (Exception ex)
        {
            cauCuoi = $"Lỗi {ten}: {ex.Message}";
            Log(email, "[Tự động Product Man] " + cauCuoi);
            return cauCuoi;
        }
        finally
        {
            await DongKhungTienTrinh1Async();
            if (!_giuCuaSoCaptcha)
            {
                DongMoiWorkerTienTrinh();
                try { DongCuaSoHoSoXem(); } catch { /* best-effort */ }
                KetThucPhienProxyGanVideo();
            }
            _dangNhieuTienTrinh = false;
            if (!_giuCuaSoCaptcha)
            {
                try { DonTamLanXemNenSau(); } catch { /* best-effort */ }
            }
            _daNapLuoiVaCoCauTienDo = false;
            _phienTienTrinh1 = null;
            _boDemGanVideoHienTai = null;
            _slot1DungHoSoXem = false;
            if (ReferenceEquals(_quanLySpCts, cts))
            {
                _quanLySpCts = null;
                _quanLySpAccountId = null;
            }
            _viecDangChay = null;
            var biDung = cts.IsCancellationRequested;
            _luotCuoiBiDung = biDung;
            var coTruocKet = DangChayTuDong;
            vm.KetThuc(cauCuoi);
            KetThucBangTienDo(cauCuoi);
            PhatTuDongDoiNeuDoi(coTruocKet);
            TiepTucHangXoaLiveSauViec(biDung);
        }
    }

    /// <summary>
    /// Khởi tạo đúng 1 phiên <see cref="MoTrenHoSoXemAsync"/> cho chế độ <c>M = 1</c> (<c>1 Profile × K Tab</c>),
    /// đọc danh sách shop rồi giữ phiên sống tại <c>/portal/shop</c> để chạy cuốn chiếu từng shop (không đóng/mở lại Brave, không chép hồ sơ).
    /// </summary>
    private async Task<ChuanBiTienTrinhKetQua> MoMotPhienXemVaDocShopChoDaTabAsync(
        long accountId,
        string email,
        CancellationTokenSource cts)
    {
        const ViecQuanLySp viec = ViecQuanLySp.Video;
        _slot1DungHoSoXem = true;
        var phienSan = new TaskCompletionSource<ChuanBiTienTrinhKetQua>(TaskCreationOptions.RunContinuationsAsynchronously);
        var giu = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _giuPhienTienTrinh1 = giu;
        _khoaTienTrinh1 = OrdersBridgeSession.SinhKhoaDieuKhien();
        var khoa = _khoaTienTrinh1;

        _moTienTrinh1 = MoTrenHoSoXemAsync(
            tenViec: "Tự động Product Man — Gắn video",
            cauBatDau: "[Tự động Product Man] Mở một cửa sổ làn Xem để đọc danh sách shop và gắn video đa tab trên từng shop.",
            trangThaiBatDau: "Tự động Product Man: đang mở list shop để gắn video đa tab…",
            than: async (phien, login, ctKhung) =>
            {
                using var lienKet = CancellationTokenSource.CreateLinkedTokenSource(ctKhung, cts.Token);
                _phienTienTrinh1 = phien;
                try
                {
                    ChuanBiTienTrinhKetQua cb;
                    if (ThanChuanBiTienTrinh is { } gia)
                    {
                        cb = await gia(accountId, viec, lienKet.Token);
                    }
                    else
                    {
                        var (ds, err, cap) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, false, lienKet.Token);
                        if (cap)
                        {
                            _giuCuaSoCaptcha = true;
                            cb = new ChuanBiTienTrinhKetQua(
                                Array.Empty<ShopListItem>(),
                                Array.Empty<ShopListItem>(),
                                Array.Empty<SpCanGan>(),
                                err ?? "Rơi vào trang verify/captcha.",
                                Captcha: true,
                                SoBoQuaLuot: 0,
                                DanhSachDayDu: false);
                            phienSan.TrySetResult(cb);
                            return KetLuan.Chung("[Tự động Product Man] " + (cb.Loi ?? "captcha"));
                        }
                        if (err is not null)
                        {
                            cb = new ChuanBiTienTrinhKetQua(
                                Array.Empty<ShopListItem>(),
                                Array.Empty<ShopListItem>(),
                                Array.Empty<SpCanGan>(),
                                err,
                                Captcha: false,
                                SoBoQuaLuot: 0,
                                DanhSachDayDu: false);
                            phienSan.TrySetResult(cb);
                            return KetLuan.Chung("[Tự động Product Man] " + err);
                        }
                        var dayDu = phien.DanhSachShopDayDu;
                        var shopsLoc = LocShopSauDocPicker(accountId, email, viec, ds, dayDu, out var soBoQua);
                        NapLuoiSauDocShop(accountId, viec, ds, shopsLoc);
                        cb = new ChuanBiTienTrinhKetQua(shopsLoc, ds, Array.Empty<SpCanGan>(), null, false, soBoQua, dayDu);
                    }

                    phienSan.TrySetResult(cb);
                    if (cb.Captcha || cb.Loi is not null)
                        return KetLuan.Chung("[Tự động Product Man] " + (cb.Loi ?? "kết thúc sớm"));

                    try { await giu.Task.WaitAsync(lienKet.Token); }
                    catch (OperationCanceledException) { /* Dừng */ }
                    return KetLuan.Chung("[Tự động Product Man] Gắn video đa tab kết thúc.");
                }
                catch (Exception ex)
                {
                    phienSan.TrySetException(ex);
                    throw;
                }
            },
            accountIdChiDinh: accountId);

        _ = _moTienTrinh1.ContinueWith(t =>
        {
            if (!phienSan.Task.IsCompleted)
            {
                phienSan.TrySetException(t.Exception?.GetBaseException() ?? new InvalidOperationException("Không mở được cửa sổ làn Xem."));
            }
        }, TaskScheduler.Default);

        try
        {
            return await phienSan.Task.WaitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            await DonMoTienTrinh1LoiAsync();
            throw;
        }
        catch (Exception ex)
        {
            await DonMoTienTrinh1LoiAsync();
            var cau = ex.GetBaseException().Message;
            var cap = cau.Contains("captcha", StringComparison.OrdinalIgnoreCase)
                || cau.Contains("verify", StringComparison.OrdinalIgnoreCase);
            if (cap) _giuCuaSoCaptcha = true;
            return new ChuanBiTienTrinhKetQua(
                Array.Empty<ShopListItem>(),
                Array.Empty<ShopListItem>(),
                Array.Empty<SpCanGan>(),
                cau,
                cap,
                0,
                false);
        }
    }

    private async Task<(bool Ok, OrdersBridgeSession? Phien, string? Khoa, KetQuaLamViec KetQua)> DamBaoPhienProfileDaTabAsync(
        long accountId,
        string email,
        int profileSlot,
        int m,
        int kTab,
        ShopListItem shop,
        bool boQuaChuanBiThat,
        HangDoiTienTrinh hangShop,
        CancellationToken ct)
    {
        if (profileSlot == 1 && _slot1DungHoSoXem)
        {
            if (_phienTienTrinh1 is null || (!boQuaChuanBiThat && !_phienTienTrinh1.KenhConSong))
            {
                var mo1 = await DamBaoTienTrinh1MoAsync(accountId, email, ViecQuanLySp.Video, boQuaChuanBiThat, ct);
                if (!mo1.Ok)
                {
                    if (mo1.Captcha || LaDungCaLuotTheoLoai(null, mo1.Loi))
                    {
                        var loaiDung = mo1.Captcha ? "captcha" : SuyLoaiDung(null, mo1.Loi);
                        DatDungTienTrinh(loaiDung, mo1.Loi ?? "Không mở lại được cửa sổ profile 1.");
                        return (false, null, null, new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, mo1.Loi ?? "Không mở lại được cửa sổ profile 1.", loaiDung));
                    }
                    await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, 1, m, kTab, hangShop, ct);
                    if (!ConSlotHoatDong() || (!ConSlotKhacHoatDong(1) && _soLoiMoLaiTienTrinh1LienTiep >= 2))
                    {
                        var lyDung = mo1.Loi ?? "Không mở lại được cửa sổ profile 1.";
                        DatDungTienTrinh("other", lyDung);
                        return (false, null, null, new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyDung, "other"));
                    }
                    return (false, null, null, KetCucViecTienTrinh.LoiGiaoLai);
                }
            }
            var khoa1 = LayKhoaDieuKhienSlot(1, batBuocMoi: false);
            return (true, _phienTienTrinh1!, khoa1, KetCucViecTienTrinh.Xong);
        }

        OrdersBridgeSession? phienTruoc = null;
        lock (_khoaWorker) _workerPhien.TryGetValue(profileSlot, out phienTruoc);
        if (phienTruoc is not null && !boQuaChuanBiThat && !phienTruoc.KenhConSong)
        {
            try { await phienTruoc.ChoKenhSongLaiAsync(ct); }
            catch (OperationCanceledException) { throw; }
            catch { /* kiểm lại ở PhienWorker */ }
        }

        OrdersBridgeSession phien;
        try
        {
            phien = PhienWorker(accountId, profileSlot, email);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, profileSlot, m, kTab, hangShop, ct);
            if (!ConSlotHoatDong())
            {
                DatDungTienTrinh("other", ex.Message);
                return (false, null, null, new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, ex.Message, "other"));
            }
            return (false, null, null, KetCucViecTienTrinh.LoiGiaoLai);
        }

        var workerVuaMoLai = phienTruoc is not null && !ReferenceEquals(phienTruoc, phien);
        var khoa = LayKhoaDieuKhienSlot(profileSlot, batBuocMoi: workerVuaMoLai);
        bool daPicker;
        lock (_khoaWorker) daPicker = _workerDaVaoPicker.Contains(profileSlot);

        if (!daPicker || workerVuaMoLai || (!boQuaChuanBiThat && !phien.KenhConSong))
        {
            if (!boQuaChuanBiThat)
            {
                var acc = _svc.GetAccount(accountId)!;
                var login = VaoThangBanHang.DungLoginChoVong(acc, _svc.Results);
                if (_khoaKhoiDongWorker.CurrentCount == 0)
                {
                    for (var t = 1; t <= kTab; t++)
                        CapNhatSlotDaTab(m, kTab, profileSlot, t, "Đợi khởi động", shop.ShopName, "Đợi profile trước mở trình duyệt xong…", phat: false);
                }
                await _khoaKhoiDongWorker.WaitAsync(ct);
                try
                {
                    var (proxyProfileOk, loiProxyProfile) = await ChuanBiProxyChoProfileGanVideoAsync(profileSlot, ct);
                    if (!proxyProfileOk)
                    {
                        var lyProxyProfile = loiProxyProfile ?? $"Không có proxy khả dụng cho profile {profileSlot}.";
                        DatDungTienTrinh("other", lyProxyProfile);
                        return (false, null, null, new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyProxyProfile, "other"));
                    }
                    for (var t = 1; t <= kTab; t++)
                        CapNhatSlotDaTab(m, kTab, profileSlot, t, "Đang vào picker", shop.ShopName, "Khởi động cửa sổ trình duyệt…", phat: t == kTab);
                    var (_, err, cap) = await phien.ChuanBiVaDocShopQuanLySpAsync(login, khoa, false, ct);
                    if (cap)
                    {
                        _giuCuaSoCaptcha = true;
                        var lyCap = $"captcha ở profile {profileSlot}: " + (err ?? "Rơi vào trang verify/captcha.");
                        DatDungTienTrinh("captcha", err ?? lyCap);
                        return (false, null, null, new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, lyCap, "captcha"));
                    }
                    if (err is not null)
                    {
                        if (LaDungCaLuotTheoLoai(null, err))
                        {
                            var loaiDung = SuyLoaiDung(null, err);
                            DatDungTienTrinh(loaiDung, err);
                            return (false, null, null, new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, $"{loaiDung} ở profile {profileSlot}: {err}", loaiDung));
                        }
                        await GiaiPhongPhienProfileKhiLoiAsync(accountId, email, profileSlot, m, kTab, hangShop, ct);
                        if (!ConSlotHoatDong())
                        {
                            DatDungTienTrinh("other", err);
                            return (false, null, null, new KetQuaLamViec(KetCucViecTienTrinh.DungCaLuot, err, "other"));
                        }
                        return (false, null, null, KetCucViecTienTrinh.LoiGiaoLai);
                    }
                    DatLaiLoiChuanBi(profileSlot);
                }
                finally
                {
                    _khoaKhoiDongWorker.Release();
                }
            }
            lock (_khoaWorker) _workerDaVaoPicker.Add(profileSlot);
        }

        return (true, phien, khoa, KetCucViecTienTrinh.Xong);
    }

    private async Task GiaiPhongPhienProfileKhiLoiAsync(
        long accountId,
        string email,
        int profileSlot,
        int m,
        int kTab,
        HangDoiTienTrinh hangShop,
        CancellationToken ct,
        bool ghiLoiChuanBi = true)
    {
        _ = accountId;
        if (profileSlot == 1 && _slot1DungHoSoXem)
            await DongTienTrinh1KhiLoiAsync(email, ct);
        else
            await DongMotWorkerTrietDeAsync(profileSlot, ct);

        if (!ghiLoiChuanBi) return;

        var ngat = false;
        int lan;
        lock (_khoaWorker)
        {
            lan = _soLoiChuanBiLienTiep.TryGetValue(profileSlot, out var cu) ? cu + 1 : 1;
            _soLoiChuanBiLienTiep[profileSlot] = lan;
            var conKhac = false;
            for (var p = 1; p <= m; p++)
            {
                if (p != profileSlot && !_slotTamNgat.Contains(p)) { conKhac = true; break; }
            }
            if (lan >= 2 && conKhac)
            {
                _slotTamNgat.Add(profileSlot);
                ngat = true;
            }
        }
        if (ngat)
        {
            hangShop.TamNgatSlot(profileSlot);
            for (var t = 1; t <= kTab; t++)
                CapNhatSlotDaTab(m, kTab, profileSlot, t, "Tạm ngắt", "—", "Lỗi mở trình duyệt liên tiếp — dồn shop sang profile còn lại", phat: t == kTab);
            Log(email, $"[Tự động Product Man] profile {profileSlot} lỗi chuẩn bị {lan} lần liên tiếp — tạm ngắt cả lượt, việc dồn sang profile còn lại.");
        }
    }

    private void DanhDauShopDangLamDaTab(string khoaShop, string? tenShop, string tomTat, string tienTrinh)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang_NoLock(BangTienDoVong.DanhDauDangLam(hien, khoaShop, tenShop, hien.Cau, nhieuShopDangLam: true, tomTat: tomTat, tienTrinh: tienTrinh, moLaiLoi: true));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

    private void CapNhatTomTatShopDaTab(string khoaShop, string? tenShop, string? tomTat, string? tienTrinh)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang_NoLock(BangTienDoVong.CapNhatTomTat(hien, khoaShop, tenShop, tomTat, tienTrinh));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

    private void DangKyTabDangGanShop(int globalSlot, string khoaShop)
    {
        lock (_khoaTienDoLuot)
        {
            _shopDangLamTheoSlot[globalSlot] = khoaShop;
            if (!_slotTheoShop.TryGetValue(khoaShop, out var tap))
                _slotTheoShop[khoaShop] = tap = new HashSet<int>();
            tap.Add(globalSlot);
        }
    }

    private void GoDangKyTabDangGanShop(int globalSlot, string khoaShop)
    {
        lock (_khoaTienDoLuot)
        {
            if (_shopDangLamTheoSlot.TryGetValue(globalSlot, out var cur) && string.Equals(cur, khoaShop, StringComparison.Ordinal))
                _shopDangLamTheoSlot.Remove(globalSlot);
            if (_slotTheoShop.TryGetValue(khoaShop, out var tap))
            {
                tap.Remove(globalSlot);
                if (tap.Count == 0) _slotTheoShop.Remove(khoaShop);
            }
        }
    }

    private void CongSpXongShopDaTab(string khoaShop, string? tenShop, int nSp)
    {
        if (nSp <= 0) return;
        lock (_khoaTienDoLuot)
        {
            _spXongLuot.TryGetValue(khoaShop, out var cu);
            _spXongLuot[khoaShop] = cu + nSp;
            _soSpXongLuot += nSp;
        }
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                var tom = TomTatGanShop(khoaShop);
                var tien = ChuSlotShop(khoaShop);
                ban = SaoBang_NoLock(BangTienDoVong.CapNhatTomTat(
                    BangTienDoVong.DanhDauDangLam(hien, khoaShop, tenShop, hien.Cau, nhieuShopDangLam: true, tomTat: tom, tienTrinh: tien),
                    khoaShop, tenShop, tom, tien));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
        BaoTienDoLuot();
    }

    private async Task ChoNguoiProfileDaTabAsync(int m, int kTab, int profileSlot, TimeSpan thoiGian, CancellationToken ct)
    {
        var phut = Math.Max(1, (int)Math.Round(thoiGian.TotalMinutes));
        for (var t = 1; t <= kTab; t++)
        {
            CapNhatSlotDaTab(
                m, kTab, profileSlot, t,
                "Chờ nguội 429",
                "—",
                t == 1 ? $"Chờ {phut} phút sau rate-limit…" : $"Đợi hết {phut} phút chờ nguội…",
                phat: t == kTab);
        }
        if (ChoNguoiTienTrinhChoTest is { } gia)
        {
            await gia(thoiGian, ct);
            return;
        }
        await Task.Delay(thoiGian, ct);
    }

    private async Task NghiGiuaShopTrenProfileDaTabAsync(
        int m,
        int kTab,
        int profileSlot,
        OrdersBridgeSession? phien,
        CancellationToken ct)
    {
        try
        {
            for (var t = 1; t <= kTab; t++)
            {
                CapNhatSlotDaTab(
                    m, kTab, profileSlot, t,
                    "Đang nghỉ",
                    "—",
                    t == 1 ? "Nghỉ giữa hai shop…" : "Đợi hết nhịp nghỉ giữa hai shop…",
                    phat: t == kTab);
            }
            if (NghiGiuaShopTienTrinhChoTest is { } nghiGia)
            {
                await nghiGia(ct);
            }
            else if (phien is not null)
            {
                await phien.NghiGiuaShopQuanLySpChoWorkerAsync(ViecQuanLySp.Video, ct);
            }
            else
            {
                await Task.Delay(Random.Shared.Next(60_000, 120_001), ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* nghỉ giữa shop là phụ */ }
    }
}
