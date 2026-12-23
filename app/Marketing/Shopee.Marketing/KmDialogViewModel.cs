using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing;

/// <summary>Loại lượt dò DOM chẩn đoán (chỉ hiện khi <c>SHOPEE_DEV_TOOLS=1</c>).</summary>
public enum LoaiDoDomMarketing
{
    Km = 1,
    FlashSale = 2,
}

/// <summary>
/// Form "KM của Shop" của Tab Marketing — cấu hình 3 vòng Chương Trình Của Shop, Combo Khuyến Mãi và Flash Sale
/// rồi lưu theo tài khoản, kèm nút chạy tay cho từng vòng (trên làn Marketing cổng 47823, độc lập với check đơn).
/// Toàn bộ luật kiểm đầu vào / sinh tên / tổng kết là HÀM THUẦN <c>static</c> để test trực tiếp không cần cửa sổ.
/// </summary>
public partial class KmDialogViewModel : ObservableObject
{
    /// <summary>Trần độ dài tên chương trình — Shopee chặn ở 150.</summary>
    public const int TranDoDaiTen = 150;

    /// <summary>Trần độ dài tên COMBO — 25 ký tự (trần cứng của ô tên trên Shopee).</summary>
    public const int TranDoDaiTenCombo = 25;

    /// <summary>Giờ mặc định của KM.</summary>
    public const string GioBatDauMacDinh = "09:30";
    public const string GioKetThucMacDinh = "10:30";

    /// <summary>Tiền tố chung của mọi câu lỗi do <see cref="KiemTraFormFlash"/> sinh ra.</summary>
    internal const string DauCauLoiFlash = "Flash Sale: ";

    /// <summary>Bước làm tròn của giờ gợi ý (phút).</summary>
    internal const int BuocGoiYPhut = 5;

    private readonly long _accountId;
    private readonly string _login;
    private readonly int _soShop;
    private readonly string _mayNay;
    private readonly Func<string, string?>? _traTenMay;

    /// <summary>Id máy đang hiển thị trên form — đường lưu đóng dấu đúng giá trị này.</summary>
    internal string MayNay => _mayNay;

    /// <summary>Bản nạp lúc mở form — vế so của câu hỏi "người dùng có sửa gì không".</summary>
    public KmConfig BanNap { get; }

    private bool _nguoiDungTuSuaTen;
    private bool _dangTuSinhTen;

    /// <summary>Hiện các nút chẩn đoán Dò DOM (chỉ khi biến môi trường <c>SHOPEE_DEV_TOOLS=1</c>).</summary>
    public bool HienNutDev { get; }

    /// <summary>Ctor cho designer/XAML previewer.</summary>
    public KmDialogViewModel() : this(0, "(chưa chọn)", 0, KmConfigRepository.MacDinh(0))
    {
    }

    public KmDialogViewModel(
        long accountId, string login, int soShop, KmConfig cauHinh, string mayNay = "",
        Func<string, string?>? traTenMay = null, bool? hienNutDev = null)
    {
        _accountId = accountId;
        _login = login;
        _soShop = soShop;
        _mayNay = mayNay ?? "";
        _traTenMay = traTenMay;
        BanNap = cauHinh;
        HienNutDev = hienNutDev ?? string.Equals(
            Environment.GetEnvironmentVariable("SHOPEE_DEV_TOOLS"), "1", StringComparison.Ordinal);

        // Mặc định NGÀY MAI (D+1) — khớp luật chạy cả ngày của lượt tự động; người dùng vẫn sửa tay được trên DatePicker.
        _ngay = KmLichTuDong.NgayBatDau(DateTime.Now);
        _gioBatDau = cauHinh.GioBatDau;
        _gioKetThuc = cauHinh.GioKetThuc;
        _phanTram = cauHinh.PhanTram;
        _tuDong = cauHinh.TuDong;
        _soNgay = cauHinh.SoNgay;
        _lanChayCuoi = cauHinh.LanChayCuoi;
        _lanThuTuDong = cauHinh.LanThuTuDong;

        _comboBat = cauHinh.ComboBat;
        _comboGioBatDau = cauHinh.ComboGioBatDau;
        _comboGioKetThuc = cauHinh.ComboGioKetThuc;
        _comboLoai = cauHinh.ComboLoai;
        _comboMuaSl = cauHinh.ComboMuaSl;
        _comboGiam = cauHinh.ComboGiam;
        _comboGioiHan = cauHinh.ComboGioiHan;
        _comboLanChayCuoi = cauHinh.ComboLanChayCuoi;
        _comboLanThuTuDong = cauHinh.ComboLanThuTuDong;

        _flashBat = cauHinh.FlashBat;
        _flashLanChayCuoi = cauHinh.FlashLanChayCuoi;
        _flashLanThuTuDong = cauHinh.FlashLanThuTuDong;
        _flashPhanTramGiam = cauHinh.FlashPhanTramGiam;
        _flashSoLuongThamGia = cauHinh.FlashSoLuongThamGia;
        _flashCheDo = KmConfigRepository.ChuanHoaFlashCheDo(cauHinh.FlashCheDo);

        _tenChuongTrinh = SinhTenMacDinh(_ngay, _gioBatDau);
    }

    [ObservableProperty] private string _tenChuongTrinh;
    [ObservableProperty] private DateTime _ngay;
    [ObservableProperty] private string _gioBatDau;
    [ObservableProperty] private string _gioKetThuc;
    [ObservableProperty] private int _phanTram;
    [ObservableProperty] private bool _tuDong;
    [ObservableProperty] private int _soNgay;

    private readonly DateTime? _lanChayCuoi;
    private readonly DateTime? _lanThuTuDong;

    // ══════════════════════════ COMBO KHUYẾN MÃI ══════════════════════════

    [ObservableProperty] private bool _comboBat;
    [ObservableProperty] private string _comboGioBatDau;
    [ObservableProperty] private string _comboGioKetThuc;
    [ObservableProperty] private int _comboLoai;
    [ObservableProperty] private int _comboMuaSl;
    [ObservableProperty] private int _comboGiam;
    [ObservableProperty] private int _comboGioiHan;

    private readonly DateTime? _comboLanChayCuoi;
    private readonly DateTime? _comboLanThuTuDong;

    public bool ComboSanSang => KmLichTuDong.ComboSanSang;
    public bool ChoNhapCombo => ComboBat;

    // ══════════════════════════ FLASH SALE CỦA SHOP ══════════════════════════

    [ObservableProperty] private bool _flashBat;
    [ObservableProperty] private int _flashPhanTramGiam;
    [ObservableProperty] private int _flashSoLuongThamGia;
    [ObservableProperty] private int _flashCheDo;

    private readonly DateTime? _flashLanChayCuoi;
    private readonly DateTime? _flashLanThuTuDong;

    public bool FlashSanSang => KmLichTuDong.FlashSanSang;

    public bool FlashCheDoDoanhSo
    {
        get => FlashCheDo == KmConfig.FlashCheDoDoanhSo;
        set { if (value) FlashCheDo = KmConfig.FlashCheDoDoanhSo; }
    }

    public bool FlashCheDoSku
    {
        get => FlashCheDo == KmConfig.FlashCheDoSku;
        set { if (value) FlashCheDo = KmConfig.FlashCheDoSku; }
    }

    public string MoTaCheDoFlash => FlashCheDo == KmConfig.FlashCheDoSku
        ? "Theo SKU: đọc SKU gốc qua API nội bộ, mỗi khung tối đa 10 SP không trùng SKU; ghi nhớ SP đã chạy để lần lượt phủ hết SP trong shop trước khi quay vòng mới."
        : "Theo doanh số: chạy như hiện tại, chọn theo trang trong modal sản phẩm của Shopee.";

    partial void OnFlashBatChanged(bool value) => OnPropertyChanged(nameof(ChoNhapChuKyChung));
    partial void OnFlashPhanTramGiamChanged(int value) => NhacLoiFlash();
    partial void OnFlashSoLuongThamGiaChanged(int value) => NhacLoiFlash();

    partial void OnFlashCheDoChanged(int value)
    {
        OnPropertyChanged(nameof(FlashCheDoDoanhSo));
        OnPropertyChanged(nameof(FlashCheDoSku));
        OnPropertyChanged(nameof(MoTaCheDoFlash));
        NhacLoiFlash();
    }

    private void NhacLoiFlash()
    {
        var moi = KiemTraFormFlash(FlashPhanTramGiam, FlashSoLuongThamGia, FlashCheDo);
        if (moi is not null) { Loi = moi; return; }
        if (Loi is not null && Loi.StartsWith(DauCauLoiFlash, StringComparison.Ordinal)) { Loi = null; }
    }

    partial void OnComboBatChanged(bool value)
    {
        OnPropertyChanged(nameof(ChoNhapCombo));
        OnPropertyChanged(nameof(ChoNhapChuKyChung));
    }

    [ObservableProperty] private string? _loi;
    [ObservableProperty] private string? _tongKet;

    public bool ChoNhapSoNgay => TuDong;
    public bool ChoNhapChuKyChung => TuDong || ComboBat;

    // ══════════════════════════ MÁY CHỦ TRÌ ══════════════════════════

    public bool DaBamNhanChuTri { get; private set; }

    public bool CoTheNhanChuTri
        => _mayNay.Length > 0 && !DaBamNhanChuTri
           && !string.Equals(BanNap.OwnerMachine?.Trim() ?? "", _mayNay, StringComparison.OrdinalIgnoreCase);

    public string MoTaChuTri
    {
        get
        {
            if (DaBamNhanChuTri)
            {
                return $"Máy chủ trì: {Nhan(_mayNay)} (máy này) — sẽ ghi khi đóng form.";
            }
            var chuTri = BanNap.OwnerMachine?.Trim() ?? "";
            if (chuTri.Length == 0)
            {
                return "Máy chủ trì: chưa có — mọi máy đều được chạy lượt KM tự động.";
            }
            return string.Equals(chuTri, _mayNay, StringComparison.OrdinalIgnoreCase)
                ? $"Máy chủ trì: {Nhan(chuTri)} (máy này)."
                : $"Máy chủ trì: {Nhan(chuTri)} — máy này vẫn có thể nhận chủ trì khi cần.";
        }
    }

    private string Nhan(string machineId)
        => KmLichTuDong.NhanMay(machineId, _traTenMay?.Invoke(machineId));

    [RelayCommand]
    private void NhanChuTri()
    {
        if (!CoTheNhanChuTri) { return; }
        DaBamNhanChuTri = true;
        OnPropertyChanged(nameof(DaBamNhanChuTri));
        OnPropertyChanged(nameof(CoTheNhanChuTri));
        OnPropertyChanged(nameof(MoTaChuTri));
    }

    partial void OnTuDongChanged(bool value)
    {
        OnPropertyChanged(nameof(ChoNhapSoNgay));
        OnPropertyChanged(nameof(ChoNhapChuKyChung));
    }

    partial void OnTenChuongTrinhChanged(string value)
    {
        if (!_dangTuSinhTen) { _nguoiDungTuSuaTen = true; }
    }

    partial void OnNgayChanged(DateTime value) => SinhLaiTenNeuChuaSuaTay();
    partial void OnGioBatDauChanged(string value) => SinhLaiTenNeuChuaSuaTay();

    private void SinhLaiTenNeuChuaSuaTay()
    {
        if (_nguoiDungTuSuaTen) { return; }
        _dangTuSinhTen = true;
        try { TenChuongTrinh = SinhTenMacDinh(Ngay, GioBatDau); }
        finally { _dangTuSinhTen = false; }
    }

    // ══════════════════════════ HÀM THUẦN ══════════════════════════

    public static string SinhTenMacDinh(DateTime ngayBatDau, string gio)
        => CatTen($"KM ngày {ngayBatDau.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)} từ {gio}");

    public static string CatTen(string? s)
    {
        var t = s ?? string.Empty;
        return t.Length <= TranDoDaiTen ? t : t[..TranDoDaiTen];
    }

    public static string SinhTenComboMacDinh(DateTime ngayBatDau, string? gio)
        => CatTenCombo(
            $"Combo {ngayBatDau.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)} {(gio ?? "").Trim()}".Trim());

    public static string CatTenCombo(string? s)
    {
        var t = s ?? string.Empty;
        return t.Length <= TranDoDaiTenCombo ? t : t[..TranDoDaiTenCombo];
    }

    public static TimeSpan? DocGio(string? s) => KmLichTuDong.DocGio(s);

    public static string? KiemTraForm(string? ten, string? gio, int phanTram, bool tuDong, int soNgay)
    {
        if (string.IsNullOrWhiteSpace(ten)) { return "Tên chương trình không được để trống."; }
        if (ten.Length > TranDoDaiTen) { return $"Tên chương trình tối đa {TranDoDaiTen} ký tự (đang {ten.Length})."; }
        if (DocGio(gio) is null) { return "Giờ không hợp lệ — định dạng HH:mm (ví dụ 09:30)."; }
        if (phanTram < 1 || phanTram > 99) { return "% giảm phải là số nguyên từ 1 đến 99."; }
        if (tuDong && soNgay < 1) { return "Số ngày của chu kỳ tự động phải ≥ 1."; }
        return null;
    }

    public static string? KiemTraFormCombo(
        string? ten, string? gio, int loai, int muaSl, int giam, int gioiHan)
    {
        if (string.IsNullOrWhiteSpace(ten)) { return "Tên combo không được để trống."; }
        if (ten.Length > TranDoDaiTenCombo) { return $"Tên combo tối đa {TranDoDaiTenCombo} ký tự (đang {ten.Length})."; }
        if (DocGio(gio) is null) { return "Giờ của combo không hợp lệ — định dạng HH:mm (ví dụ 11:00)."; }
        if (loai is not (1 or 2 or 3)) { return "Loại combo phải là 1 (giá đặc biệt), 2 (giảm %) hoặc 3 (giảm số tiền)."; }
        if (muaSl < 2) { return "Combo phải mua tối thiểu 2 sản phẩm (mua 1 sản phẩm thì không còn là combo)."; }
        if (giam < 1) { return "Mức giảm của combo phải ≥ 1."; }
        if (loai == 2 && giam > 99) { return "Combo giảm theo % thì mức giảm phải là số nguyên từ 1 đến 99."; }
        if (gioiHan < 1) { return "Giới hạn đặt hàng của combo phải ≥ 1."; }
        return null;
    }

    public static string? KiemTraFormFlash(int phanTram, int soLuong, int cheDo = KmConfig.FlashCheDoDoanhSo)
    {
        if (phanTram < 1 || phanTram > 99)
        {
            return DauCauLoiFlash + "% giảm phải là số nguyên từ 1 đến 99 "
                   + "(Shopee hiện đòi tối thiểu 5% cho Flash Sale của shop).";
        }
        if (soLuong < 1 || soLuong > 9999)
        {
            return DauCauLoiFlash + "Số lượng sản phẩm tham gia phải là số nguyên từ 1 đến 9999.";
        }
        if (cheDo is not (KmConfig.FlashCheDoDoanhSo or KmConfig.FlashCheDoSku))
        {
            return DauCauLoiFlash + "Chế độ chọn sản phẩm không hợp lệ (chỉ nhận 0=Theo doanh số hoặc 1=Theo SKU).";
        }
        return null;
    }

    public static string? KiemTraMocTuongLai(DateTime ngayBatDau, string? gio, DateTime bayGio, int soShop)
    {
        if (DocGio(gio) is not TimeSpan bd) { return null; }
        var moc = ngayBatDau.Date.Add(bd);
        var bienAn = KmLichTuDong.BienAnMocBatDau(soShop);
        var somNhat = bayGio + bienAn;
        if (moc >= somNhat) { return null; }

        var soPhut = (int)bienAn.TotalMinutes;
        var moTaVong = soShop > 0 ? $"một vòng {soShop} shop" : "một vòng chạy";

        var veLyDo = moc <= bayGio
            ? $"Chương trình bắt đầu lúc {moc:dd-MM-yyyy HH:mm} — mốc này ĐÃ TRÔI QUA (bây giờ là "
              + $"{bayGio:dd-MM-yyyy HH:mm}), Shopee không cho tạo chương trình lùi giờ."
            : $"Chương trình bắt đầu lúc {moc:dd-MM-yyyy HH:mm} — mốc này QUÁ SÁT bây giờ "
              + $"({bayGio:dd-MM-yyyy HH:mm}): {moTaVong} cần khoảng {soPhut} phút, nên mốc sẽ TRÔI QUA GIỮA "
              + "VÒNG và mọi shop chạy sau đó đều đỏ ở bước đặt thời gian.";

        var deXuat = LamTronLenBuocGoiY(somNhat);
        var veCachGo = deXuat.Date > ngayBatDau.Date
            ? $"Cách gỡ: ngày {ngayBatDau:dd-MM-yyyy} KHÔNG còn đủ chỗ cho {moTaVong} ({soPhut} phút) — đổi ô "
              + "Ngày sang ngày mai hoặc đặt ô Giờ muộn hơn."
            : $"Cách gỡ: đặt ô Giờ trên form MUỘN HƠN bây giờ, từ {deXuat:HH:mm} trở đi (cách bây giờ ít nhất "
              + $"{soPhut} phút — đủ cho {moTaVong} chạy xong trước mốc) rồi chạy lại.";

        return veLyDo + " " + veCachGo
               + $" Chương trình sẽ chạy từ {ngayBatDau:dd-MM-yyyy} tới "
               + $"{KmLichTuDong.NgayKetThucTuNgayBatDau(ngayBatDau):dd-MM-yyyy}, cùng giờ đó ở hai đầu.";
    }

    public string TooltipChayCombo
        => "⚠ CHẠY THẬT NGAY trên làn Marketing (hồ sơ riêng, KHÔNG dừng check đơn): mở Brave → SSO → TẠO "
           + "Combo Khuyến Mãi từ NGÀY MAI (D+1 → D+1+180) trên MỌI shop của tài khoản này (nghỉ 3-5 phút giữa "
           + "hai shop). ĐỘC LẬP với ô tick chạy tự động."
           + (KmLichTuDong.TranShopLuotCombo > 0
               ? $" Đang ở CHẾ ĐỘ THỬ nên lượt chạy dừng sau {KmLichTuDong.TranShopLuotCombo} shop đầu."
               : "");

    public string TooltipChayFlash
        => "⚠ CHẠY THẬT NGAY trên làn Marketing (hồ sơ riêng, KHÔNG dừng check đơn): mở Brave → SSO → lặp qua "
           + "MỌI shop, tạo Flash Sale cho mọi khung giờ còn trống của NGÀY MAI (D+1), không bắt đầu shop mới "
           + "sau 22:15 (Shopee đóng đăng ký D+1 quanh ~22:50).";

    internal static DateTime LamTronLenBuocGoiY(DateTime t)
    {
        var buoc = TimeSpan.FromMinutes(BuocGoiYPhut).Ticks;
        var du = t.Ticks % buoc;
        return du == 0 ? t : new DateTime(t.Ticks - du + buoc, t.Kind);
    }

    public static DateTime LanChayKe(
        DateTime bayGio, int soNgay, LoaiChuongTrinh loai = LoaiChuongTrinh.ChuongTrinhShop)
        => bayGio.Date.AddDays(Math.Max(1, soNgay)).AddHours(KmLichTuDong.Khung(loai).Mo);

    public static string CauBatDauChay(
        ThamSoKm thamSo, int soShop, string login, bool tuDong, int soNgay, DateTime bayGio)
    {
        var tuDongText = tuDong
            ? $"mỗi {soNgay} ngày, lần kế dự kiến "
              + LanChayKe(bayGio, soNgay).ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture)
            : "tắt";

        return "KM của Shop — BẮT ĐẦU CHẠY: " + thamSo.MoTa()
               + $" · phạm vi: {soShop} shop của {login} · tự động: {tuDongText}";
    }

    public static string CauBatDauChayCombo(
        ThamSoCombo thamSo, int soShop, string login, bool comboBat, int soNgay, DateTime bayGio)
    {
        var tuDongText = comboBat
            ? $"mỗi {soNgay} ngày, lần kế dự kiến "
              + LanChayKe(bayGio, soNgay, LoaiChuongTrinh.Combo)
                  .ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture)
            : "tắt (lượt này là bấm tay)";

        var tran = KmLichTuDong.TranShopLuotCombo;
        var phamVi = tran > 0
            ? $"phạm vi: {soShop} shop của {login} nhưng CHẾ ĐỘ THỬ chỉ chạy tối đa {tran} shop rồi dừng"
            : $"phạm vi: {soShop} shop của {login}";

        return "Combo Khuyến Mãi — BẮT ĐẦU CHẠY: "
               + $"{thamSo.Ten} · {thamSo.NgayBatDau.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)} "
               + $"{thamSo.Gio} → "
               + $"{thamSo.NgayKetThuc.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)} {thamSo.Gio}"
               + $" · {thamSo.MoTaUuDai()} · giới hạn đặt hàng {thamSo.GioiHan}"
               + $" · {phamVi} · tự động: {tuDongText}";
    }

    public static string CauBatDauChayFlash(
        ThamSoFlashSale thamSo, int soShop, string login, bool flashBat)
    {
        var tuDongText = flashBat ? "bật (hàng ngày, cả ngày tới 22:15)" : "tắt (lượt này là bấm tay)";
        return "Flash Sale Của Shop — BẮT ĐẦU CHẠY: " + thamSo.MoTa()
               + $" · phạm vi: {soShop} shop của {login} · tự động: {tuDongText}";
    }

    // ══════════════════════════ Kết quả cho nơi gọi ══════════════════════════

    public KmConfig LayCauHinh()
        => new(_accountId, TuDong, SoNgay, PhanTram, GioBatDau, GioKetThuc, _lanChayCuoi, _lanThuTuDong)
        {
            ComboBat = ComboBat,
            ComboGioBatDau = ComboGioBatDau,
            ComboGioKetThuc = ComboGioKetThuc,
            ComboLoai = ComboLoai,
            ComboMuaSl = ComboMuaSl,
            ComboGiam = ComboGiam,
            ComboGioiHan = ComboGioiHan,
            ComboLanChayCuoi = _comboLanChayCuoi,
            ComboLanThuTuDong = _comboLanThuTuDong,
            FlashBat = FlashBat,
            FlashLanChayCuoi = _flashLanChayCuoi,
            FlashLanThuTuDong = _flashLanThuTuDong,
            FlashPhanTramGiam = FlashPhanTramGiam,
            FlashSoLuongThamGia = FlashSoLuongThamGia,
            FlashCheDo = FlashCheDo,
        };

    public static KmConfig? BanLuuSauForm(
        KmConfig tuoi, KmConfig banNap, KmConfig tuForm, string mayNay, DateTime luc, bool nhanChuTri = false)
    {
        var nhuNguoiDungThay = banNap with
        {
            TuDong = tuForm.TuDong,
            SoNgay = tuForm.SoNgay,
            PhanTram = tuForm.PhanTram,
            GioBatDau = tuForm.GioBatDau,
            GioKetThuc = tuForm.GioKetThuc,
            ComboBat = tuForm.ComboBat,
            ComboGioBatDau = tuForm.ComboGioBatDau,
            ComboGioKetThuc = tuForm.ComboGioKetThuc,
            ComboLoai = tuForm.ComboLoai,
            ComboMuaSl = tuForm.ComboMuaSl,
            ComboGiam = tuForm.ComboGiam,
            ComboGioiHan = tuForm.ComboGioiHan,
            FlashBat = tuForm.FlashBat,
            FlashPhanTramGiam = tuForm.FlashPhanTramGiam,
            FlashSoLuongThamGia = tuForm.FlashSoLuongThamGia,
            FlashCheDo = tuForm.FlashCheDo,
        };
        if (KmConfig.CungCauHinh(banNap, nhuNguoiDungThay) && !nhanChuTri)
        {
            return null;
        }

        return tuoi with
        {
            TuDong = tuForm.TuDong,
            SoNgay = tuForm.SoNgay,
            PhanTram = tuForm.PhanTram,
            GioBatDau = tuForm.GioBatDau,
            GioKetThuc = tuForm.GioKetThuc,
            ComboBat = tuForm.ComboBat,
            ComboGioBatDau = tuForm.ComboGioBatDau,
            ComboGioKetThuc = tuForm.ComboGioKetThuc,
            ComboLoai = tuForm.ComboLoai,
            ComboMuaSl = tuForm.ComboMuaSl,
            ComboGiam = tuForm.ComboGiam,
            ComboGioiHan = tuForm.ComboGioiHan,
            FlashBat = tuForm.FlashBat,
            FlashPhanTramGiam = tuForm.FlashPhanTramGiam,
            FlashSoLuongThamGia = tuForm.FlashSoLuongThamGia,
            FlashCheDo = tuForm.FlashCheDo,
            CfgUpdatedAt = luc,
            OwnerMachine = mayNay is { Length: > 0 } m ? m : (tuoi.OwnerMachine ?? ""),
        };
    }

    public static string? CauCanhBaoSauForm(KmConfig banNap, KmConfig tuoi, bool daLuu)
    {
        if (KmConfig.CungCauHinh(banNap, tuoi)) { return null; }
        return "KM của Shop: cấu hình tài khoản này vừa ĐỔI Ở MÁY KHÁC trong lúc form đang mở (nay là "
               + (tuoi.TuDong ? $"tự động BẬT mỗi {tuoi.SoNgay} ngày" : "tự động TẮT")
               + $", giảm {tuoi.PhanTram}%, {tuoi.GioBatDau} (khoảng {KmLichTuDong.SoNgayDatTruoc} ngày, "
               + "cùng giờ hai đầu)). "
               + (daLuu
                   ? "Bản vừa lưu ở máy này ĐÈ LÊN bản đó — mở lại form để xem kết quả cuối cùng."
                   : "Form đang hiện bản CŨ nên KHÔNG lưu gì; mở lại form để thấy bản mới.");
    }

    public bool CauHinhHopLe
        => KiemTraForm(TenChuongTrinh, GioBatDau, PhanTram, TuDong, SoNgay) is null
           && (!ComboBat
               || KiemTraFormCombo(
                   SinhTenComboMacDinh(Ngay, ComboGioBatDau), ComboGioBatDau,
                   ComboLoai, ComboMuaSl, ComboGiam, ComboGioiHan) is null)
           && KiemTraFormFlash(FlashPhanTramGiam, FlashSoLuongThamGia, FlashCheDo) is null;

    /// <summary>Gói <see cref="ThamSoKm"/> của lượt bấm tay: dùng đúng ô <see cref="Ngay"/> người dùng chọn làm ngày mở đầu khoảng 180 ngày.</summary>
    public ThamSoKm DungThamSoKm()
        => new(CatTen(TenChuongTrinh),
               Ngay.Date, KmLichTuDong.NgayKetThucTuNgayBatDau(Ngay.Date),
               GioBatDau, PhanTram);

    public LoaiChuongTrinh? VongYeuCauChay { get; private set; }
    public ThamSoCombo? ThamSoComboDaKiem { get; private set; }
    public ThamSoFlashSale? ThamSoFlashDaKiem { get; private set; }
    public LoaiDoDomMarketing? YeuCauDoDom { get; private set; }

    private void XoaYeuCauChay()
    {
        VongYeuCauChay = null;
        ThamSoComboDaKiem = null;
        ThamSoFlashDaKiem = null;
        YeuCauDoDom = null;
        TongKet = null;
    }

    public string? ThuChay(DateTime? bayGio = null)
    {
        var luc = bayGio ?? DateTime.Now;
        var thamSo = DungThamSoKm();

        Loi = KiemTraForm(TenChuongTrinh, thamSo.Gio, thamSo.PhanTram, TuDong, SoNgay)
              ?? KiemTraMocTuongLai(thamSo.NgayBatDau, thamSo.Gio, luc, _soShop);
        if (Loi is not null)
        {
            XoaYeuCauChay();
            return null;
        }

        XoaYeuCauChay();
        VongYeuCauChay = LoaiChuongTrinh.ChuongTrinhShop;
        TongKet = CauBatDauChay(thamSo, _soShop, _login, TuDong, SoNgay, luc);
        return TongKet;
    }

    public string? ThuChayCombo(DateTime? bayGio = null)
    {
        var luc = bayGio ?? DateTime.Now;
        var thamSo = MarketingHost.DungThamSoCombo(LayCauHinh(), luc);

        Loi = KiemTraFormCombo(
                  thamSo.Ten, thamSo.Gio,
                  thamSo.Loai, thamSo.MuaSl, thamSo.Giam, thamSo.GioiHan)
              ?? KiemTraMocTuongLai(thamSo.NgayBatDau, thamSo.Gio, luc,
                     KmLichTuDong.SoShopSeChay(_soShop, LoaiChuongTrinh.Combo));
        if (Loi is not null)
        {
            XoaYeuCauChay();
            return null;
        }

        XoaYeuCauChay();
        VongYeuCauChay = LoaiChuongTrinh.Combo;
        ThamSoComboDaKiem = thamSo;
        TongKet = CauBatDauChayCombo(thamSo, _soShop, _login, ComboBat, SoNgay, luc);
        return TongKet;
    }

    public string? ThuChayFlash(DateTime? bayGio = null)
    {
        var luc = bayGio ?? DateTime.Now;
        Loi = KiemTraFormFlash(FlashPhanTramGiam, FlashSoLuongThamGia, FlashCheDo);
        if (Loi is not null)
        {
            XoaYeuCauChay();
            return null;
        }

        var thamSo = new ThamSoFlashSale(KmLichTuDong.NgayDichFlash(luc), FlashPhanTramGiam, FlashSoLuongThamGia, FlashCheDo);
        XoaYeuCauChay();
        VongYeuCauChay = LoaiChuongTrinh.FlashSale;
        ThamSoFlashDaKiem = thamSo;
        TongKet = CauBatDauChayFlash(thamSo, _soShop, _login, FlashBat);
        return TongKet;
    }

    internal void ChonDoDom(LoaiDoDomMarketing loai)
    {
        XoaYeuCauChay();
        Loi = null;
        YeuCauDoDom = loai;
    }
}
