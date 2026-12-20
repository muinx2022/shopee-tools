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
    public MarketingAccountRow(Account account, bool isRunning, string activeSummary)
    {
        Account = account;
        _isRunning = isRunning;
        _activeSummary = activeSummary;
    }

    public Account Account { get; }
    public long Id => Account.Id;
    public string Email => Account.Email;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _activeSummary;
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
/// ViewModel chính của Tab <b>Marketing</b>: danh sách tài khoản, tóm tắt cấu hình KM/Combo/Flash, bảng theo dõi
/// 4 cột <c>Tên shop | KM | Combo | Flash Sale</c> theo ngày, và ô Nhật ký Marketing riêng biệt.
/// </summary>
public sealed partial class MarketingViewModel : ObservableObject, IDisposable
{
    private readonly IMarketingServices _svc;
    private readonly MarketingHost _host;
    private readonly Timer _timerSangNgay;
    private List<Account> _all = new();
    private bool _isRefreshing;
    private DateTime _ngayCoiLaHomNay;
    private readonly Dictionary<long, (string ShopLabel, LoaiChuongTrinh Loai, bool DangChay)> _shopDangChay = new();

    public MarketingViewModel(IMarketingServices services, MarketingHost host)
    {
        _svc = services ?? throw new ArgumentNullException(nameof(services));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _ngayCoiLaHomNay = _host.GioHienTai().Date;
        _resultDate = new DateTimeOffset(_ngayCoiLaHomNay, DateTimeOffset.Now.Offset);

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

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private MarketingAccountRow? _selectedRow;
    [ObservableProperty] private DateTimeOffset _resultDate;
    [ObservableProperty] private string _configSummaryText = "Chọn một tài khoản để xem cấu hình KM / Combo / Flash Sale.";
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _logText = string.Empty;

    public string LogPath => _host.LogStore.CurrentLogPath;
    public bool CoTaiKhoanDangChon => SelectedRow is not null;
    public bool CanStop => _host.DangChay;
    public bool CanCloseWindow => _host.NganMarketingDangDung;

    internal string ResultDayKey => ResultDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    partial void OnSearchTextChanged(string value)
    {
        if (_isRefreshing) { return; }
        RefreshAccountList(SelectedRow?.Id);
    }

    partial void OnSelectedRowChanged(MarketingAccountRow? value)
    {
        OnPropertyChanged(nameof(CoTaiKhoanDangChon));
        MoFormKmCommand.NotifyCanExecuteChanged();
        RebuildConfigSummary();
        LoadShopRows();
        RebuildLogText();
    }

    partial void OnResultDateChanged(DateTimeOffset value)
    {
        LoadShopRows();
    }

    public void Reload()
    {
        var keepId = SelectedRow?.Id;
        _all = _svc.GetAccounts().ToList();
        RefreshAccountList(keepId);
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
            var q = (SearchText ?? string.Empty).Trim();
            var filtered = q.Length == 0
                ? _all
                : _all.Where(a => a.Email.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

            Accounts.Clear();
            foreach (var acc in filtered)
            {
                var cf = _svc.KmConfig.Get(acc.Id);
                Accounts.Add(new MarketingAccountRow(
                    acc,
                    isRunning: _host.DangChay && _host.TaiKhoanDangChay == acc.Id,
                    activeSummary: TomTatVongBat(cf)));
            }

            SelectedRow = (selectId is long id ? Accounts.FirstOrDefault(r => r.Id == id) : null)
                          ?? Accounts.FirstOrDefault();
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    internal static string TomTatVongBat(KmConfig cf)
    {
        var ds = new List<string>(3);
        if (cf.TuDong) { ds.Add("KM"); }
        if (cf.ComboBat && KmLichTuDong.ComboSanSang) { ds.Add("Combo"); }
        if (cf.FlashBat && KmLichTuDong.FlashSanSang) { ds.Add("Flash"); }
        return ds.Count == 0 ? "Tự động: tắt" : "Tự động: " + string.Join(" · ", ds);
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
        var flash = cf.FlashBat
            ? $"Flash: BẬT (hàng ngày tới 22:15, -{cf.FlashPhanTramGiam}% · SL {cf.FlashSoLuongThamGia}; cuối: {FormatMoc(cf.FlashLanChayCuoi)})"
            : $"Flash: tắt (cuối: {FormatMoc(cf.FlashLanChayCuoi)})";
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

    [RelayCommand(CanExecute = nameof(CoTaiKhoanDangChon))]
    private async Task MoFormKmAsync()
    {
        if (SelectedRow is not { } row) { return; }
        await _host.MoFormKmAsync(row.Id);
        SyncAccountBadges();
        RebuildConfigSummary();
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Dung() => _host.Dung();

    [RelayCommand(CanExecute = nameof(CanCloseWindow))]
    private void DongCuaSo() => _host.Dung();

    [RelayCommand]
    private void ClearLog()
    {
        _host.LogStore.Clear(SelectedRow?.Email);
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanCloseWindow));
        MoFormKmCommand.NotifyCanExecuteChanged();
        DungCommand.NotifyCanExecuteChanged();
        DongCuaSoCommand.NotifyCanExecuteChanged();
    }

    private void SyncAccountBadges()
    {
        foreach (var r in Accounts)
        {
            r.IsRunning = _host.DangChay && _host.TaiKhoanDangChay == r.Id;
            r.ActiveSummary = TomTatVongBat(_svc.KmConfig.Get(r.Id));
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
        if (SelectedRow?.Id == accountId) { LoadShopRows(); }
    });

    private void OnKmConfigChanged(long accountId) => MarketingUi.Chay(() =>
    {
        SyncAccountBadges();
        if (SelectedRow?.Id == accountId) { RebuildConfigSummary(); }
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

            switch (loai)
            {
                case LoaiChuongTrinh.ChuongTrinhShop:
                    target.KmDangChay = dangChay;
                    if (soSp is int k) { target.KmSoSp = k; }
                    break;
                case LoaiChuongTrinh.Combo:
                    target.ComboDangChay = dangChay;
                    if (soSp is int c) { target.ComboSoSp = c; }
                    break;
                case LoaiChuongTrinh.FlashSale:
                    target.FlashDangChay = dangChay;
                    if (soSp is int f) { target.FlashSoSp = f; }
                    break;
            }
        });

    private void OnLogSourceUpdated(string source) => MarketingUi.Chay(() =>
    {
        var email = SelectedRow?.Email;
        if (email is null || string.Equals(email, source, StringComparison.OrdinalIgnoreCase))
        {
            RebuildLogText();
        }
    });

    private void RebuildLogText()
    {
        var email = SelectedRow?.Email;
        LogText = email is null
            ? string.Empty
            : string.Join("\n", _host.LogStore.Snapshot(email));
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
