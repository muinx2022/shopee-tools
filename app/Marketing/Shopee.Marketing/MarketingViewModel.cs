using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing;

/// <summary>Một dòng tài khoản ở cột trái màn Marketing.</summary>
public partial class MarketingAccountRow : ObservableObject
{
    private readonly Action<MarketingAccountRow, bool>? _onTickChanged;

    public MarketingAccountRow(
        Account account,
        bool isRunning,
        string activeSummary,
        int shopCount = 0,
        bool isSelected = false,
        Action<MarketingAccountRow, bool>? onTickChanged = null)
    {
        Account = account;
        _isRunning = isRunning;
        _activeSummary = activeSummary;
        _shopCount = shopCount;
        _isSelected = isSelected;
        _onTickChanged = onTickChanged;
    }

    public Account Account { get; }
    public long Id => Account.Id;
    public string Email => Account.Email;
    public string? Note => Account.Note;
    public bool HasNote => !string.IsNullOrWhiteSpace(Account.Note);

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _activeSummary;
    [ObservableProperty] private int _shopCount;
    [ObservableProperty] private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _onTickChanged?.Invoke(this, value);
}

/// <summary>Một dòng trong bảng theo dõi 4 cột: <c>Tên shop | KM | Combo | Flash Sale</c>.</summary>
public partial class MarketingShopRow : ObservableObject
{
    public MarketingShopRow(
        string shopName, string shopLogin,
        int? kmSoSp = null, int? comboSoSp = null, int? flashSoSp = null,
        bool kmDangChay = false, bool comboDangChay = false, bool flashDangChay = false)
    {
        ShopName = shopName;
        ShopLogin = shopLogin;
        _kmSoSp = kmSoSp;
        _comboSoSp = comboSoSp;
        _flashSoSp = flashSoSp;
        _kmDangChay = kmDangChay;
        _comboDangChay = comboDangChay;
        _flashDangChay = flashDangChay;
    }

    public string ShopName { get; }
    public string ShopLogin { get; }

    [ObservableProperty] private int? _kmSoSp;
    [ObservableProperty] private int? _comboSoSp;
    [ObservableProperty] private int? _flashSoSp;
    [ObservableProperty] private bool _kmDangChay;
    [ObservableProperty] private bool _comboDangChay;
    [ObservableProperty] private bool _flashDangChay;

    public string KmHienThi => KmSoSp is int n ? n.ToString(CultureInfo.InvariantCulture) : "—";
    public bool ShowTickKm => KmSoSp is not null && !KmDangChay;

    public string ComboHienThi => ComboSoSp is int n ? n.ToString(CultureInfo.InvariantCulture) : "—";
    public bool ShowTickCombo => ComboSoSp is not null && !ComboDangChay;

    public string FlashHienThi => FlashSoSp is int n ? n.ToString(CultureInfo.InvariantCulture) : "—";
    public bool ShowTickFlash => FlashSoSp is not null && !FlashDangChay;

    partial void OnKmSoSpChanged(int? value)
    {
        OnPropertyChanged(nameof(KmHienThi));
        OnPropertyChanged(nameof(ShowTickKm));
    }
    partial void OnKmDangChayChanged(bool value) => OnPropertyChanged(nameof(ShowTickKm));

    partial void OnComboSoSpChanged(int? value)
    {
        OnPropertyChanged(nameof(ComboHienThi));
        OnPropertyChanged(nameof(ShowTickCombo));
    }
    partial void OnComboDangChayChanged(bool value) => OnPropertyChanged(nameof(ShowTickCombo));

    partial void OnFlashSoSpChanged(int? value)
    {
        OnPropertyChanged(nameof(FlashHienThi));
        OnPropertyChanged(nameof(ShowTickFlash));
    }
    partial void OnFlashDangChayChanged(bool value) => OnPropertyChanged(nameof(ShowTickFlash));
}

/// <summary>
/// ViewModel chính của Tab <b>Marketing</b>: quản lý Subaccount riêng, chọn KM/Combo/Flash + lịch tự động,
/// bảng theo dõi 4 cột <c>Tên shop | KM | Combo | Flash Sale</c> theo ngày, và ô Nhật ký Marketing riêng biệt.
/// </summary>
public sealed partial class MarketingViewModel : ObservableObject, IDisposable
{
    private readonly IMarketingServices _svc;
    private readonly MarketingHost _host;
    private readonly Timer _timerSangNgay;
    private List<Account> _all = new();
    private bool _isRefreshing;
    private bool _dangNapCauHinhChon;
    private bool _dangCapNhatTickHangLoat;
    private DateTime _ngayCoiLaHomNay;
    private readonly HashSet<long> _tickedAccountIds = new();
    private readonly Dictionary<long, (string ShopLabel, LoaiChuongTrinh Loai, bool DangChay)> _shopDangChay = new();

    /// <summary>CHỖ NỐI TEST: mở hộp thoại thêm/sửa Subaccount Marketing.</summary>
    internal Func<MarketingAccountDialogViewModel, MarketingAccountInput?> MoHopThoaiTaiKhoan { get; set; }
        = MarketingDialogService.ShowAccountDialog;

    /// <summary>CHỖ NỐI TEST: hộp thoại xác nhận (message, title) => đồng ý?</summary>
    internal Func<string, string, bool> XacNhan { get; set; } = MarketingDialogService.Confirm;

    /// <summary>CHỖ NỐI TEST: hộp thoại thông báo (message, title, isError).</summary>
    internal Action<string, string, bool> ThongBao { get; set; } = MarketingDialogService.Notify;

    public MarketingViewModel(IMarketingServices services, MarketingHost host)
    {
        _svc = services ?? throw new ArgumentNullException(nameof(services));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _ngayCoiLaHomNay = _host.GioHienTai().Date;
        _resultDate = new DateTimeOffset(_ngayCoiLaHomNay, DateTimeOffset.Now.Offset);
        _soLuongSongSong = Math.Clamp(
            _svc.GetSoLuongSongSong(),
            MarketingAccountStore.SoLuongSongSongToiThieu,
            MarketingAccountStore.SoLuongSongSongToiDa);

        _host.CuaSoDoi += OnHostStateChanged;
        _host.TrangThaiDoi += OnHostStatusChanged;
        _host.ShopProgramChanged += OnShopProgramChanged;
        _host.ShopListChanged += OnShopListChanged;
        _host.KmConfigChanged += OnKmConfigChanged;
        _host.LogStore.SourceUpdated += OnLogSourceUpdated;

        _timerSangNgay = new Timer(_ => MarketingUi.Chay(() => KiemTraSangNgay(_host.GioHienTai())),
            null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));

        Reload();
    }

    public ObservableCollection<MarketingAccountRow> Accounts { get; } = new();
    public ObservableCollection<MarketingShopRow> ShopRows { get; } = new();
    public IReadOnlyList<int> DanhSachSoLuongSongSong { get; } = new[] { 1, 2, 3, 4 };

    [ObservableProperty] private int _soLuongSongSong;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private MarketingAccountRow? _selectedRow;
    [ObservableProperty] private DateTimeOffset _resultDate;
    [ObservableProperty] private string _configSummaryText = "Chọn một tài khoản để xem cấu hình KM / Combo / Flash Sale.";
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _logText = string.Empty;

    [ObservableProperty] private bool _chonKm;
    [ObservableProperty] private bool _chonCombo;
    [ObservableProperty] private bool _chonFlash;
    [ObservableProperty] private int _flashCheDo;
    [ObservableProperty] private bool _lichTuDong;
    [ObservableProperty] private string _soNgayText = KmConfigRepository.MacDinhSoNgay.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private string? _loiChuKy;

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

    public string LogPath => _host.LogStore.CurrentLogPath;
    public int AccountCount => _all.Count;
    public bool CoTaiKhoanDangChon => SelectedRow is not null;
    public bool CanManageAccounts => _svc.CanManageAccounts;
    public bool CanImportFromCheckDon => _svc.CanImportFromCheckDon;
    public bool CanSuaTaiKhoan => CanManageAccounts && SelectedRow is not null;
    public bool CanXoaTaiKhoan => CanManageAccounts && SelectedRow is not null
        && !_host.ThuocTaiKhoan(SelectedRow.Id);
    public bool CanChayDaChon => SelectedRow is not null && !_host.DangBanChay && (ChonKm || ChonCombo || ChonFlash);
    public int SelectedTickCount => Accounts.Count(r => r.IsSelected);
    public int HiddenTickCount
    {
        get
        {
            if (_tickedAccountIds.Count == 0) { return 0; }
            var visibleIds = new HashSet<long>(Accounts.Select(r => r.Id));
            return _tickedAccountIds.Count(id => !visibleIds.Contains(id));
        }
    }
    public bool HasSelectedTicks => SelectedTickCount > 0 || HiddenTickCount > 0;
    public string SelectedTickSummary
    {
        get
        {
            var visible = SelectedTickCount;
            var hidden = HiddenTickCount;
            if (visible > 0 && hidden > 0) { return $"Đã chọn {visible}/{Accounts.Count} (+{hidden} ẩn)"; }
            if (visible > 0) { return $"Đã chọn {visible}/{Accounts.Count}"; }
            if (hidden > 0) { return $"+{hidden} đã chọn đang ẩn"; }
            return string.Empty;
        }
    }
    public bool CanChonTatCa => Accounts.Count > 0;
    public bool CanChayCacTaiKhoanDaChon => !_host.DangBanChay && Accounts.Any(r => r.IsSelected);

    public bool IsAllVisibleSelected
    {
        get => Accounts.Count > 0 && Accounts.All(r => r.IsSelected);
        set
        {
            if (_dangCapNhatTickHangLoat) { return; }
            SetAllVisibleTicks(value);
        }
    }

    public bool CanStop => _host.DangBanChay;
    public bool CanCloseWindow => _host.NganMarketingDangDung || _host.DangBanChay || _host.CoHoSoDeMoCanDon;

    internal string ResultDayKey => ResultDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    partial void OnSoLuongSongSongChanged(int value)
    {
        var chuan = Math.Clamp(
            value,
            MarketingAccountStore.SoLuongSongSongToiThieu,
            MarketingAccountStore.SoLuongSongSongToiDa);
        if (chuan != value)
        {
            SoLuongSongSong = chuan;
            return;
        }
        _svc.SaveSoLuongSongSong(chuan);
    }

    partial void OnSearchTextChanged(string value)
    {
        if (_isRefreshing) { return; }
        RefreshAccountList(SelectedRow?.Id);
    }

    partial void OnSelectedRowChanged(MarketingAccountRow? value)
    {
        OnPropertyChanged(nameof(CoTaiKhoanDangChon));
        NapLuaChonVaLichCuaSelected();
        RebuildConfigSummary();
        LoadShopRows();
        RebuildLogText();
        NotifyCommands();
    }

    partial void OnResultDateChanged(DateTimeOffset value)
    {
        LoadShopRows();
    }

    partial void OnChonKmChanged(bool value)
    {
        ChayDaChonCommand.NotifyCanExecuteChanged();
        LuuLuaChonVaLich();
    }

    partial void OnChonComboChanged(bool value)
    {
        ChayDaChonCommand.NotifyCanExecuteChanged();
        LuuLuaChonVaLich();
    }

    partial void OnChonFlashChanged(bool value)
    {
        ChayDaChonCommand.NotifyCanExecuteChanged();
        LuuLuaChonVaLich();
    }

    partial void OnFlashCheDoChanged(int value)
    {
        OnPropertyChanged(nameof(FlashCheDoDoanhSo));
        OnPropertyChanged(nameof(FlashCheDoSku));
        LuuFlashCheDo();
    }

    partial void OnLichTuDongChanged(bool value)
    {
        LuuLuaChonVaLich();
    }

    partial void OnSoNgayTextChanged(string value)
    {
        LuuChuKyTuDong();
    }

    public void Reload()
    {
        var keepId = SelectedRow?.Id;
        _all = _svc.GetAccounts().ToList();
        _tickedAccountIds.RemoveWhere(id => !_all.Any(a => a.Id == id));
        OnPropertyChanged(nameof(AccountCount));
        RefreshAccountList(keepId);
        NapLuaChonVaLichCuaSelected();
        RebuildConfigSummary();
        LoadShopRows();
        RebuildLogText();
        NotifyCommands();
    }

    private void RefreshAccountList(long? selectId)
    {
        _isRefreshing = true;
        try
        {
            var validIds = new HashSet<long>(_all.Select(a => a.Id));
            foreach (var r in Accounts)
            {
                if (!validIds.Contains(r.Id)) { continue; }
                if (r.IsSelected) { _tickedAccountIds.Add(r.Id); }
                else { _tickedAccountIds.Remove(r.Id); }
            }

            var q = (SearchText ?? string.Empty).Trim();
            var filtered = q.Length == 0
                ? _all
                : _all.Where(a => a.Email.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

            Accounts.Clear();
            foreach (var acc in filtered)
            {
                var cf = _svc.KmConfig.Get(acc.Id);
                var sel = _svc.GetSelection(acc.Id);
                var shopCount = _svc.Results.GetShops(acc.Id).Count;
                Accounts.Add(new MarketingAccountRow(
                    acc,
                    isRunning: _host.DangChayTaiKhoan(acc.Id),
                    activeSummary: TomTatVongBat(cf, sel, shopCount),
                    shopCount: shopCount,
                    isSelected: _tickedAccountIds.Contains(acc.Id),
                    onTickChanged: OnRowTickChanged));
            }

            SelectedRow = (selectId is long id ? Accounts.FirstOrDefault(r => r.Id == id) : null)
                          ?? Accounts.FirstOrDefault();
        }
        finally
        {
            _isRefreshing = false;
            ThongBaoDoiTick();
        }
    }

    private void OnRowTickChanged(MarketingAccountRow row, bool isSelected)
    {
        if (isSelected) { _tickedAccountIds.Add(row.Id); }
        else { _tickedAccountIds.Remove(row.Id); }
        if (!_dangCapNhatTickHangLoat) { ThongBaoDoiTick(); }
    }

    private void SetAllVisibleTicks(bool target)
    {
        _dangCapNhatTickHangLoat = true;
        try
        {
            foreach (var r in Accounts) { r.IsSelected = target; }
        }
        finally
        {
            _dangCapNhatTickHangLoat = false;
        }
        ThongBaoDoiTick();
    }

    private void ThongBaoDoiTick()
    {
        OnPropertyChanged(nameof(SelectedTickCount));
        OnPropertyChanged(nameof(HiddenTickCount));
        OnPropertyChanged(nameof(HasSelectedTicks));
        OnPropertyChanged(nameof(SelectedTickSummary));
        OnPropertyChanged(nameof(IsAllVisibleSelected));
        OnPropertyChanged(nameof(CanChonTatCa));
        OnPropertyChanged(nameof(CanChayCacTaiKhoanDaChon));
        ChonTatCaCommand.NotifyCanExecuteChanged();
        ChayCacTaiKhoanDaChonCommand.NotifyCanExecuteChanged();
    }

    internal static string TomTatVongBat(KmConfig cf)
    {
        var ds = new List<string>(3);
        if (cf.TuDong) { ds.Add("KM"); }
        if (cf.ComboBat && KmLichTuDong.ComboSanSang) { ds.Add("Combo"); }
        if (cf.FlashBat && KmLichTuDong.FlashSanSang) { ds.Add("Flash"); }
        return ds.Count == 0 ? "Tự động: tắt" : "Tự động: " + string.Join(" · ", ds);
    }

    internal static string TomTatVongBat(KmConfig cf, MarketingChonChay sel, int soShop)
    {
        var mucChon = new List<string>(3);
        if (sel.ChonKm) { mucChon.Add("KM"); }
        if (sel.ChonCombo) { mucChon.Add("Combo"); }
        if (sel.ChonFlash) { mucChon.Add("Flash"); }
        var chonText = mucChon.Count == 0 ? "Chưa chọn mục" : "Chọn: " + string.Join("·", mucChon);
        var auto = TomTatVongBat(cf);
        var autoFull = (cf.TuDong || cf.ComboBat) ? $"{auto} ({cf.SoNgay}n)" : auto;
        return $"{soShop} shop · {chonText} · {autoFull}";
    }

    private void NapLuaChonVaLichCuaSelected(bool giuSoNgayDangGo = false)
    {
        _dangNapCauHinhChon = true;
        try
        {
            if (SelectedRow is not { } row)
            {
                ChonKm = false;
                ChonCombo = false;
                ChonFlash = false;
                FlashCheDo = KmConfig.FlashCheDoDoanhSo;
                LichTuDong = false;
                SoNgayText = KmConfigRepository.MacDinhSoNgay.ToString(CultureInfo.InvariantCulture);
                LoiChuKy = null;
                return;
            }

            var sel = _svc.GetSelection(row.Id);
            var cf = _svc.KmConfig.Get(row.Id);
            ChonKm = sel.ChonKm;
            ChonCombo = sel.ChonCombo;
            ChonFlash = sel.ChonFlash;
            FlashCheDo = KmConfigRepository.ChuanHoaFlashCheDo(cf.FlashCheDo);
            LichTuDong = sel.LichTuDong;

            if (!giuSoNgayDangGo || LoiChuKy is null)
            {
                var soNgayMoi = cf.SoNgay.ToString(CultureInfo.InvariantCulture);
                if (!string.Equals((SoNgayText ?? string.Empty).Trim(), soNgayMoi, StringComparison.Ordinal))
                {
                    SoNgayText = soNgayMoi;
                }
                LoiChuKy = null;
            }
        }
        finally
        {
            _dangNapCauHinhChon = false;
        }
    }

    private static bool ThuParseSoNgay(string? raw, out int soNgay)
    {
        var t = (raw ?? string.Empty).Trim();
        return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out soNgay)
               && soNgay >= 1 && soNgay <= 365;
    }

    private void LuuChuKyTuDong()
    {
        if (_dangNapCauHinhChon || SelectedRow is not { } row) { return; }

        if (!ThuParseSoNgay(SoNgayText, out var soNgayHopLe))
        {
            LoiChuKy = "Số ngày phải là số nguyên từ 1 đến 365.";
            return;
        }

        LoiChuKy = null;
        var cfCu = _svc.KmConfig.Get(row.Id);
        if (cfCu.SoNgay == soNgayHopLe) { return; }

        var cfMoi = cfCu with
        {
            SoNgay = soNgayHopLe,
            CfgUpdatedAt = _host.GioHienTai(),
        };
        _svc.KmConfig.Save(cfMoi);
        _svc.OnKmConfigChanged();

        SyncAccountBadges();
        RebuildConfigSummary();
        NotifyCommands();
    }

    private void LuuFlashCheDo()
    {
        if (_dangNapCauHinhChon || SelectedRow is not { } row) { return; }

        var cfCu = _svc.KmConfig.Get(row.Id);
        var chuan = KmConfigRepository.ChuanHoaFlashCheDo(FlashCheDo);
        if (cfCu.FlashCheDo == chuan) { return; }

        var cfMoi = cfCu with
        {
            FlashCheDo = chuan,
            CfgUpdatedAt = _host.GioHienTai(),
        };
        _svc.KmConfig.Save(cfMoi);
        _svc.OnKmConfigChanged();

        SyncAccountBadges();
        RebuildConfigSummary();
        NotifyCommands();
    }

    private void LuuLuaChonVaLich()
    {
        if (_dangNapCauHinhChon || SelectedRow is not { } row) { return; }

        var cfCu = _svc.KmConfig.Get(row.Id);
        int soNgayHopLe;
        if (ThuParseSoNgay(SoNgayText, out var parsed))
        {
            soNgayHopLe = parsed;
            LoiChuKy = null;
        }
        else
        {
            soNgayHopLe = cfCu.SoNgay;
        }

        var sel = new MarketingChonChay(row.Id, ChonKm, ChonCombo, ChonFlash, LichTuDong);
        _svc.SaveSelection(sel);

        var cfMoi = cfCu with
        {
            TuDong = LichTuDong && ChonKm,
            ComboBat = LichTuDong && ChonCombo,
            FlashBat = LichTuDong && ChonFlash,
            SoNgay = soNgayHopLe,
            CfgUpdatedAt = _host.GioHienTai(),
        };
        _svc.KmConfig.Save(cfMoi);
        _svc.OnKmConfigChanged();

        SyncAccountBadges();
        RebuildConfigSummary();
        NotifyCommands();
    }

    private void RebuildConfigSummary()
    {
        if (SelectedRow is not { } row)
        {
            ConfigSummaryText = "Chọn một tài khoản để xem cấu hình KM / Combo / Flash Sale.";
            return;
        }
        var cf = _svc.KmConfig.Get(row.Id);
        var km = cf.TuDong
            ? $"KM: BẬT (mỗi {cf.SoNgay} ngày, -{cf.PhanTram}%, {cf.GioBatDau}; cuối: {FormatMoc(cf.LanChayCuoi)})"
            : $"KM: tắt (cuối: {FormatMoc(cf.LanChayCuoi)})";
        var combo = cf.ComboBat
            ? $"Combo: BẬT (mỗi {cf.SoNgay} ngày, {cf.ComboGioBatDau}; cuối: {FormatMoc(cf.ComboLanChayCuoi)})"
            : $"Combo: tắt (cuối: {FormatMoc(cf.ComboLanChayCuoi)})";
        var flashCheDoLabel = cf.FlashCheDo == KmConfig.FlashCheDoSku ? "Theo SKU" : "Theo doanh số";
        var flash = cf.FlashBat
            ? $"Flash: BẬT (hàng ngày tới 22:15, {flashCheDoLabel}, -{cf.FlashPhanTramGiam}% · SL {cf.FlashSoLuongThamGia}; cuối: {FormatMoc(cf.FlashLanChayCuoi)})"
            : $"Flash: tắt ({flashCheDoLabel}; cuối: {FormatMoc(cf.FlashLanChayCuoi)})";
        ConfigSummaryText = $"{km}  |  {combo}  |  {flash}";
    }

    private static string FormatMoc(DateTime? moc)
        => moc is DateTime d ? d.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) : "chưa chạy";

    private void LoadShopRows()
    {
        ShopRows.Clear();
        if (SelectedRow is not { } row) { return; }

        var accountId = row.Id;
        var day = ResultDayKey;
        var shops = _svc.Results.GetShops(accountId);
        var soSp = _svc.Results.GetChuongTrinhByDay(accountId, day);

        var isToday = ResultDate.Date == _host.GioHienTai().Date;
        var hasActive = false;
        var activeLabel = string.Empty;
        var activeLoai = LoaiChuongTrinh.ChuongTrinhShop;
        if (isToday && _shopDangChay.TryGetValue(accountId, out var active) && active.DangChay)
        {
            hasActive = true;
            activeLabel = active.ShopLabel;
            activeLoai = active.Loai;
        }

        foreach (var (shopLogin, shopName) in shops)
        {
            var name = string.IsNullOrWhiteSpace(shopName) ? shopLogin : shopName;
            int? km = soSp.TryGetValue((shopLogin, LoaiChuongTrinh.ChuongTrinhShop), out var k) ? k : null;
            int? combo = soSp.TryGetValue((shopLogin, LoaiChuongTrinh.Combo), out var c) ? c : null;
            int? flash = soSp.TryGetValue((shopLogin, LoaiChuongTrinh.FlashSale), out var f) ? f : null;
            var matchActive = hasActive && (
                string.Equals(shopLogin, activeLabel, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, activeLabel, StringComparison.OrdinalIgnoreCase));

            ShopRows.Add(new MarketingShopRow(
                name, shopLogin,
                kmSoSp: km, comboSoSp: combo, flashSoSp: flash,
                kmDangChay: matchActive && activeLoai == LoaiChuongTrinh.ChuongTrinhShop,
                comboDangChay: matchActive && activeLoai == LoaiChuongTrinh.Combo,
                flashDangChay: matchActive && activeLoai == LoaiChuongTrinh.FlashSale));
        }
    }

    internal bool KiemTraSangNgay(DateTime bayGio)
    {
        var nay = bayGio.Date;
        if (nay == _ngayCoiLaHomNay) { return false; }
        var dangXemHomNay = ResultDate.Date == _ngayCoiLaHomNay;
        _ngayCoiLaHomNay = nay;
        if (!dangXemHomNay) { return false; }
        ResultDate = new DateTimeOffset(nay, DateTimeOffset.Now.Offset);
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanManageAccounts))]
    private void ThemTaiKhoan()
    {
        var dlgVm = new MarketingAccountDialogViewModel(null);
        var input = MoHopThoaiTaiKhoan(dlgVm);
        if (input is null) { return; }

        var res = _svc.SaveAccount(input);
        if (!res.Ok || res.Account is null)
        {
            ThongBao(res.Error ?? "Không thêm được tài khoản.", "Thêm Subaccount Marketing", true);
            return;
        }

        Reload();
        SelectedRow = Accounts.FirstOrDefault(r => r.Id == res.Account.Id) ?? SelectedRow;
    }

    [RelayCommand(CanExecute = nameof(CanSuaTaiKhoan))]
    private void SuaTaiKhoan()
    {
        if (SelectedRow is not { } row) { return; }
        var acc = _svc.GetAccount(row.Id);
        if (acc is null) { return; }

        var oldEmail = acc.Email.Trim();
        var dlgVm = new MarketingAccountDialogViewModel(acc);
        var input = MoHopThoaiTaiKhoan(dlgVm);
        if (input is null) { return; }

        var res = _svc.SaveAccount(input);
        if (!res.Ok)
        {
            ThongBao(res.Error ?? "Không cập nhật được tài khoản.", "Sửa Subaccount Marketing", true);
            return;
        }

        if (res.Account is not null
            && !string.Equals(oldEmail, res.Account.Email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            _host.XoaTienDoTaiKhoan(res.Account.Id);
        }

        Reload();
        SelectedRow = Accounts.FirstOrDefault(r => r.Id == row.Id) ?? SelectedRow;
    }

    [RelayCommand(CanExecute = nameof(CanXoaTaiKhoan))]
    private void XoaTaiKhoan()
    {
        if (SelectedRow is not { } row) { return; }
        var ok = XacNhan(
            $"Xóa Subaccount \"{row.Email}\" khỏi Marketing?\nThao tác này sẽ xóa danh sách shop, cấu hình KM/Combo/Flash, tiến độ và hồ sơ trình duyệt riêng của Marketing (không ảnh hưởng Check Đơn).",
            "Xóa Subaccount Marketing");
        if (!ok) { return; }

        var err = _svc.DeleteAccount(row.Id);
        if (err is not null)
        {
            ThongBao(err, "Xóa Subaccount Marketing", true);
            return;
        }

        _host.XoaTienDoTaiKhoan(row.Id);
        _tickedAccountIds.Remove(row.Id);
        Reload();
    }

    [RelayCommand(CanExecute = nameof(CanImportFromCheckDon))]
    private void NhapTuCheckDon()
    {
        var preview = _svc.PreviewImportFromCheckDon();
        if (preview.Count == 0)
        {
            ThongBao("Không có Subaccount nào bên Check Đơn để nhập.", "Nhập từ Check Đơn", false);
            return;
        }

        var soMoi = preview.Count(p => !p.AlreadyInMarketing);
        var soDaCo = preview.Count - soMoi;
        var ok = XacNhan(
            $"Tìm thấy {preview.Count} Subaccount bên Check Đơn ({soMoi} mới, {soDaCo} đã có trong Marketing).\n"
            + "Hệ thống chỉ thêm tài khoản mới và bổ sung shop còn thiếu, KHÔNG ghi đè mật khẩu hay cấu hình đã có.\nBạn có muốn nhập ngay?",
            "Nhập từ Check Đơn");
        if (!ok) { return; }

        var res = _svc.ImportFromCheckDon();
        Reload();
        ThongBao(res.Message, "Nhập từ Check Đơn", false);
    }

    [RelayCommand(CanExecute = nameof(CanChonTatCa))]
    private void ChonTatCa()
    {
        var target = !(Accounts.Count > 0 && Accounts.All(r => r.IsSelected));
        SetAllVisibleTicks(target);
    }

    [RelayCommand(CanExecute = nameof(CanChayCacTaiKhoanDaChon))]
    private async Task ChayCacTaiKhoanDaChonAsync()
    {
        var ids = Accounts.Where(r => r.IsSelected).Select(r => r.Id).ToList();
        if (ids.Count == 0) { return; }

        var coMucNao = ids.Any(id =>
        {
            var sel = _svc.GetSelection(id);
            return sel.ChonKm || sel.ChonCombo || sel.ChonFlash;
        });
        if (!coMucNao)
        {
            ThongBao(
                "Các Subaccount đã chọn đều chưa tick chương trình nào (KM của Shop, Combo Khuyến Mãi, hoặc Flash Sale).\nHãy chọn từng tài khoản để tick chương trình cần chạy trước.",
                "Chạy Marketing",
                true);
            return;
        }

        await _host.ChayNhieuTaiKhoanAsync(ids);
        SyncAccountBadges();
        RebuildConfigSummary();
        LoadShopRows();
        RebuildLogText();
        NotifyCommands();
    }

    [RelayCommand(CanExecute = nameof(CanChayDaChon))]
    private async Task ChayDaChonAsync()
    {
        if (SelectedRow is not { } row) { return; }
        await _host.ChayDaChonAsync(row.Id, ChonKm, ChonCombo, ChonFlash);
        SyncAccountBadges();
        RebuildConfigSummary();
        NotifyCommands();
    }

    [RelayCommand(CanExecute = nameof(CoTaiKhoanDangChon))]
    private async Task MoFormKmAsync()
    {
        if (SelectedRow is not { } row) { return; }
        await _host.MoFormKmAsync(row.Id);
        NapLuaChonVaLichCuaSelected();
        SyncAccountBadges();
        RebuildConfigSummary();
        NotifyCommands();
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Dung() => _host.Dung();

    [RelayCommand(CanExecute = nameof(CanCloseWindow))]
    private void DongCuaSo() => _host.Dung();

    [RelayCommand]
    private void ClearLog()
    {
        _host.LogStore.Clear(SelectedRow?.Email ?? MarketingFileLog.GeneralSource);
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanManageAccounts));
        OnPropertyChanged(nameof(CanImportFromCheckDon));
        OnPropertyChanged(nameof(CanSuaTaiKhoan));
        OnPropertyChanged(nameof(CanXoaTaiKhoan));
        OnPropertyChanged(nameof(CanChayDaChon));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanCloseWindow));
        ThemTaiKhoanCommand.NotifyCanExecuteChanged();
        SuaTaiKhoanCommand.NotifyCanExecuteChanged();
        XoaTaiKhoanCommand.NotifyCanExecuteChanged();
        NhapTuCheckDonCommand.NotifyCanExecuteChanged();
        ChayDaChonCommand.NotifyCanExecuteChanged();
        MoFormKmCommand.NotifyCanExecuteChanged();
        DungCommand.NotifyCanExecuteChanged();
        DongCuaSoCommand.NotifyCanExecuteChanged();
        ThongBaoDoiTick();
    }

    private void SyncAccountBadges()
    {
        foreach (var r in Accounts)
        {
            var cf = _svc.KmConfig.Get(r.Id);
            var sel = _svc.GetSelection(r.Id);
            var shopCount = _svc.Results.GetShops(r.Id).Count;
            r.ShopCount = shopCount;
            r.IsRunning = _host.DangChayTaiKhoan(r.Id);
            r.ActiveSummary = TomTatVongBat(cf, sel, shopCount);
        }
    }

    private void OnHostStateChanged() => MarketingUi.Chay(() =>
    {
        SyncAccountBadges();
        NotifyCommands();
    });

    private void OnHostStatusChanged(string cau) => MarketingUi.Chay(() => StatusText = cau);

    private void OnShopListChanged(long accountId) => MarketingUi.Chay(() =>
    {
        var row = Accounts.FirstOrDefault(r => r.Id == accountId);
        if (row is not null)
        {
            var shopCount = _svc.Results.GetShops(accountId).Count;
            row.ShopCount = shopCount;
            row.ActiveSummary = TomTatVongBat(_svc.KmConfig.Get(accountId), _svc.GetSelection(accountId), shopCount);
        }
        if (SelectedRow?.Id == accountId) { LoadShopRows(); }
    });

    private void OnKmConfigChanged(long accountId) => MarketingUi.Chay(() =>
    {
        SyncAccountBadges();
        if (SelectedRow?.Id == accountId)
        {
            NapLuaChonVaLichCuaSelected(giuSoNgayDangGo: true);
            RebuildConfigSummary();
            NotifyCommands();
        }
    });

    private void OnShopProgramChanged(long accountId, string shopLabel, LoaiChuongTrinh loai, bool dangChay, int? soSp)
        => MarketingUi.Chay(() =>
        {
            _shopDangChay[accountId] = (shopLabel, loai, dangChay);
            if (SelectedRow?.Id != accountId || ResultDate.Date != _host.GioHienTai().Date) { return; }

            var target = ShopRows.FirstOrDefault(r =>
                string.Equals(r.ShopLogin, shopLabel, StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.ShopName, shopLabel, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                LoadShopRows();
                return;
            }

            int? tongTuDb = null;
            if (!dangChay && soSp is not null)
            {
                var byDay = _svc.Results.GetChuongTrinhByDay(accountId, ResultDayKey);
                if (byDay.TryGetValue((target.ShopLogin, loai), out var v1))
                {
                    tongTuDb = v1;
                }
                else if (!string.IsNullOrWhiteSpace(shopLabel)
                         && byDay.TryGetValue((shopLabel, loai), out var v2))
                {
                    tongTuDb = v2;
                }
            }

            switch (loai)
            {
                case LoaiChuongTrinh.ChuongTrinhShop:
                    target.KmDangChay = dangChay;
                    if (tongTuDb is int k) { target.KmSoSp = k; }
                    break;
                case LoaiChuongTrinh.Combo:
                    target.ComboDangChay = dangChay;
                    if (tongTuDb is int c) { target.ComboSoSp = c; }
                    break;
                case LoaiChuongTrinh.FlashSale:
                    target.FlashDangChay = dangChay;
                    if (tongTuDb is int f) { target.FlashSoSp = f; }
                    break;
            }
        });

    private void OnLogSourceUpdated(string source) => MarketingUi.Chay(() =>
    {
        var email = SelectedRow?.Email;
        if ((email is null && string.Equals(source, MarketingFileLog.GeneralSource, StringComparison.OrdinalIgnoreCase))
            || (email is not null && string.Equals(email, source, StringComparison.OrdinalIgnoreCase)))
        {
            RebuildLogText();
        }
    });

    private void RebuildLogText()
    {
        var email = SelectedRow?.Email;
        LogText = string.Join("\n", _host.LogStore.Snapshot(email));
        OnPropertyChanged(nameof(LogPath));
    }

    public void Dispose()
    {
        try { _timerSangNgay.Dispose(); } catch { /* bỏ qua */ }
        try { _host.CuaSoDoi -= OnHostStateChanged; } catch { /* bỏ qua */ }
        try { _host.TrangThaiDoi -= OnHostStatusChanged; } catch { /* bỏ qua */ }
        try { _host.ShopProgramChanged -= OnShopProgramChanged; } catch { /* bỏ qua */ }
        try { _host.ShopListChanged -= OnShopListChanged; } catch { /* bỏ qua */ }
        try { _host.KmConfigChanged -= OnKmConfigChanged; } catch { /* bỏ qua */ }
        try { _host.LogStore.SourceUpdated -= OnLogSourceUpdated; } catch { /* bỏ qua */ }
    }
}
