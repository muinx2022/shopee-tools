using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.MassUpload.Video;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>Một dòng shop ở cột trái màn «Gắn video» (cho phép tick chọn shop chạy hoặc theo dõi trạng thái vòng).</summary>
public sealed partial class GanVideoShopItem : ObservableObject
{
    private readonly Action _onChanged;

    public GanVideoShopItem(
        string shopLogin,
        string displayName,
        string? shopIdText,
        bool daQuaVong,
        bool biTuChoiVong,
        Action onChanged)
    {
        ShopLogin = shopLogin;
        DisplayName = displayName;
        ShopIdText = shopIdText ?? "";
        _daQuaVong = daQuaVong;
        _biTuChoiVong = biTuChoiVong;
        _onChanged = onChanged;
        _isSelected = !daQuaVong && !biTuChoiVong;
    }

    public string ShopLogin { get; }
    public string DisplayName { get; }
    public string ShopIdText { get; }

    public string SubText =>
        string.IsNullOrWhiteSpace(ShopIdText)
            ? ShopLogin
            : $"{ShopLogin} · ID {ShopIdText}";

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BadgeText), nameof(HasBadge))]
    private bool _daQuaVong;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BadgeText), nameof(HasBadge))]
    private bool _biTuChoiVong;

    [ObservableProperty] private bool _dangLam;
    [ObservableProperty] private bool _daXongLuotNay;
    [ObservableProperty] private string _tomTatTienDo = "";

    public string BadgeText =>
        BiTuChoiVong ? "429/403 vòng này"
        : DaQuaVong ? "Đã qua vòng"
        : "";

    public bool HasBadge => BadgeText.Length > 0;

    partial void OnIsSelectedChanged(bool value) => _onChanged();
}

/// <summary>Một dòng hiển thị trạng thái trực tiếp của một tiến trình / tab trên màn Gắn video.</summary>
public sealed class GanVideoTienTrinhRow(int slot, string trangThai, string tenShop, string chiTiet, string? nhan = null)
{
    public int Slot { get; } = slot;
    public string TenTienTrinh => string.IsNullOrWhiteSpace(nhan) ? $"Tiến trình {Slot}" : nhan;
    public string TrangThai { get; } = trangThai;
    public string TenShop { get; } = string.IsNullOrWhiteSpace(tenShop) ? "—" : tenShop;
    public string ChiTiet { get; } = chiTiet;
    public bool DangHoatDong => TrangThai.StartsWith("Đang ", StringComparison.Ordinal);
    public bool BiLoi => TrangThai is "Tạm ngắt" or "Lỗi shop" or "Giao lại" or "Shopee từ chối" or "Chờ đổi lô";
    public bool DaHoanTat => TrangThai == "Hoàn tất";
}

/// <summary>Một dòng bảng tiến độ từng shop trên màn Gắn video (thay cửa sổ Tiến độ cũ).</summary>
public sealed class GanVideoTienDoShopRow(
    int stt,
    string tenShop,
    string khoaShop,
    TrangThaiShopTienDo loaiTrangThai,
    string trangThai,
    string tienTrinh,
    string tomTat)
{
    public int Stt { get; } = stt;
    public string TenShop { get; } = tenShop;
    public string KhoaShop { get; } = khoaShop;
    public TrangThaiShopTienDo LoaiTrangThai { get; } = loaiTrangThai;
    public string TrangThai { get; } = trangThai;
    public string TienTrinh { get; } = tienTrinh;
    public string TomTat { get; } = tomTat;
    public bool LaDangLam => LoaiTrangThai == TrangThaiShopTienDo.DangLam;
    public bool LaXong => LoaiTrangThai is TrangThaiShopTienDo.Xong or TrangThaiShopTienDo.DaChayTruoc;
    public bool LaLoi => LoaiTrangThai is TrangThaiShopTienDo.Loi or TrangThaiShopTienDo.TuChoi;
}

public sealed partial class MainViewModel
{
    public const string CauChanGanVideoVaoThang =
        "Tài khoản \"vào thẳng banhang\" chỉ có MỘT shop — chưa hỗ trợ Gắn video tự động theo list shop.";

    public const string CauChanGanVideoMayChu =
        "Máy chủ video cục bộ (127.0.0.1:17890) chưa chạy — kiểm tra cấu hình Hub hoặc bấm \"Thử lại máy chủ video\" ở thanh thông báo phía trên.";

    public ObservableCollection<UploadNhieuShopAccountOption> GanVideoAccounts { get; } = [];
    public ObservableCollection<GanVideoShopItem> FilteredGanVideoShops { get; } = [];
    public ObservableCollection<GanVideoTienTrinhRow> GanVideoCacTienTrinh { get; } = [];
    public ObservableCollection<GanVideoTienDoShopRow> GanVideoBangTienDo { get; } = [];
    public ObservableCollection<string> GanVideoNguonSheets { get; } = [];

    private readonly VideoSourceProvider _videoSource;
    private readonly List<GanVideoShopItem> _allGanVideoShops = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChayGanVideoCommand), nameof(ResetVongGanVideoCommand))]
    private UploadNhieuShopAccountOption? _selectedGanVideoAccount;

    [ObservableProperty] private string _ganVideoSoTienTrinhText = "1";

    [ObservableProperty] private string _ganVideoSoTabMoiShopText = "1";

    [ObservableProperty] private string _ganVideoSoSpMoiTienTrinhText = "";

    [ObservableProperty] private string _ganVideoShopSearchText = "";

    [ObservableProperty] private string _ganVideoChan = "";

    [ObservableProperty] private string _ganVideoTrangThai = "";

    [ObservableProperty] private string _ganVideoTomTatBang = "Chọn tài khoản và bấm Bắt đầu gắn video để xem tiến trình trực tiếp.";

    [ObservableProperty] private string _ganVideoNguonPath = "";

    [ObservableProperty] private string _ganVideoNguonSheet = "";

    [ObservableProperty] private string _ganVideoNguonTomTat = "";

    [ObservableProperty] private bool _ganVideoNguonBiLoi;

    [ObservableProperty] private bool _ganVideoNguonDaNap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoTheSuaCauHinhGanVideo))]
    [NotifyCanExecuteChangedFor(
        nameof(ChayGanVideoCommand),
        nameof(DungGanVideoCommand),
        nameof(ResetVongGanVideoCommand),
        nameof(ChonFileNguonGanVideoCommand),
        nameof(KiemTraNguonGanVideoCommand))]
    private bool _ganVideoDangTaiNguon;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoTheSuaCauHinhGanVideo))]
    [NotifyCanExecuteChangedFor(
        nameof(ChayGanVideoCommand),
        nameof(DungGanVideoCommand),
        nameof(ResetVongGanVideoCommand),
        nameof(ChonFileNguonGanVideoCommand),
        nameof(KiemTraNguonGanVideoCommand))]
    private bool _ganVideoDangChay;

    public bool CoTheSuaCauHinhGanVideo => !GanVideoDangChay && !GanVideoDangTaiNguon && !HostDangChayTuDong;

    public bool CoGanVideoCacTienTrinh => GanVideoCacTienTrinh.Count > 0;

    public bool ChuaCoGanVideoCacTienTrinh => GanVideoCacTienTrinh.Count == 0;

    public bool CoGanVideoBangTienDo => GanVideoBangTienDo.Count > 0;

    public bool ChuaCoGanVideoBangTienDo => GanVideoBangTienDo.Count == 0;

    public bool GanVideoCoShopLuu => _allGanVideoShops.Count > 0;

    public string GanVideoSelectionSummaryText
    {
        get
        {
            if (SelectedGanVideoAccount is null) return "Chưa có tài khoản Subaccount.";
            if (SelectedGanVideoAccount.LoginType == PmLoginType.VaoThang) return "Tài khoản vào thẳng (1 shop).";
            if (_allGanVideoShops.Count == 0)
                return "Chưa lưu sẵn danh sách shop — bấm chạy để tự đọc list shop từ Shopee theo vòng.";
            var chon = _allGanVideoShops.Count(s => s.IsSelected);
            var quaVong = _allGanVideoShops.Count(s => s.DaQuaVong || s.BiTuChoiVong);
            return quaVong > 0
                ? $"Đã chọn {chon}/{_allGanVideoShops.Count} shop ({quaVong} shop đã qua vòng này)"
                : $"Đã chọn {chon}/{_allGanVideoShops.Count} shop";
        }
    }

    public string GanVideoNutChay
    {
        get
        {
            if (_allGanVideoShops.Count == 0) return "Bắt đầu gắn video";
            var chon = _allGanVideoShops.Count(s => s.IsSelected);
            return chon > 0 ? $"Bắt đầu gắn video ({chon} shop)" : "Bắt đầu gắn video";
        }
    }

    private bool _dangNapGanVideo;
    private bool _dangNapNguonGanVideo;
    private bool _ganVideoNguoiChon;
    private bool _ganVideoChoLamMoi;
    private int _dangLamMoiGanVideo;
    private CancellationTokenSource? _ganVideoCts;
    private UploadNhieuShopAccountOption? _ganVideoKhoaChon;

    private void NoiGanVideo()
    {
        NapNguonGanVideoTuUiState();
        if (_moShop is not IAutoProductMan auto) return;
        try
        {
            var nho = auto.DocNhoCauHinhGanVideo();
            GanVideoSoTienTrinhText = nho.SoTienTrinh.ToString(CultureInfo.InvariantCulture);
            GanVideoSoTabMoiShopText = nho.SoTabMoiShop.ToString(CultureInfo.InvariantCulture);
            GanVideoSoSpMoiTienTrinhText = nho.SoSpMoiTienTrinh is int k ? k.ToString(CultureInfo.InvariantCulture) : "";
        }
        catch { /* đọc hỏng giữ mặc định */ }

        auto.TuDongDoi += () =>
        {
            try
            {
                _ui(() =>
                {
                    OnPropertyChanged(nameof(CoTheSuaCauHinhGanVideo));
                    ChayGanVideoCommand.NotifyCanExecuteChanged();
                    DungGanVideoCommand.NotifyCanExecuteChanged();
                    ResetVongGanVideoCommand.NotifyCanExecuteChanged();
                    ChonFileNguonGanVideoCommand.NotifyCanExecuteChanged();
                    KiemTraNguonGanVideoCommand.NotifyCanExecuteChanged();
                });
            }
            catch { /* UI đã tắt */ }
        };

        auto.AutoDeleteLiveStatusChanged += _ =>
        {
            try { _ui(() => DungGanVideoCommand.NotifyCanExecuteChanged()); }
            catch { /* UI đã tắt */ }
        };

        auto.TienDoVongDoi += ban =>
        {
            try
            {
                _ui(() => NhanBanTienDoGanVideo(ban));
            }
            catch { /* UI đã tắt */ }
        };
    }

    private void YeuCauLamMoiGanVideo()
    {
        if (GanVideoDangChay)
        {
            _ganVideoChoLamMoi = true;
            return;
        }
        LamMoiDanhSachGanVideo();
    }

    private void LamMoiDanhSachGanVideo()
    {
        if (_dangLamMoiGanVideo > 0) return;
        _dangLamMoiGanVideo++;
        try
        {
            var records = _pmAccounts.ListAccounts();
            var counts = _pmAccounts.ListAllShops()
                .GroupBy(s => s.AccountId)
                .ToDictionary(g => g.Key, g => g.Count());
            var giu = SelectedGanVideoAccount?.Id;

            _dangNapGanVideo = true;
            UploadNhieuShopAccountOption? chon;
            try
            {
                GanVideoAccounts.Clear();
                foreach (var r in records)
                {
                    var cnt = counts.TryGetValue(r.Id, out var c) ? c : 0;
                    GanVideoAccounts.Add(new UploadNhieuShopAccountOption(r.Id, r.Email, r.LoginType, cnt));
                }

                chon = null;
                if (_ganVideoNguoiChon && giu is long id)
                    chon = GanVideoAccounts.FirstOrDefault(a => a.Id == id);
                if (chon is null)
                {
                    _ganVideoNguoiChon = false;
                    chon = ChonMacDinhGanVideo();
                }
                SelectedGanVideoAccount = chon;
            }
            finally { _dangNapGanVideo = false; }

            ApDungTaiKhoanGanVideo(giuTickCu: true);
        }
        finally { _dangLamMoiGanVideo--; }
    }

    private UploadNhieuShopAccountOption? ChonMacDinhGanVideo()
    {
        if (SelectedPmAccount is { LoginType: PmLoginType.Subaccount } cur)
        {
            var same = GanVideoAccounts.FirstOrDefault(a => a.Id == cur.Id);
            if (same is not null) return same;
        }
        return GanVideoAccounts.FirstOrDefault(a => a.LoginType == PmLoginType.Subaccount);
    }

    private void DongBoMacDinhGanVideo()
    {
        if (_ganVideoNguoiChon || GanVideoDangChay || GanVideoAccounts.Count == 0) return;
        var chon = ChonMacDinhGanVideo();
        if (ReferenceEquals(chon, SelectedGanVideoAccount))
        {
            if (_allGanVideoShops.Count == 0 && chon is { LoginType: PmLoginType.Subaccount })
                ApDungTaiKhoanGanVideo(giuTickCu: false);
            return;
        }
        _dangNapGanVideo = true;
        try { SelectedGanVideoAccount = chon; }
        finally { _dangNapGanVideo = false; }
        ApDungTaiKhoanGanVideo(giuTickCu: false);
    }

    partial void OnSelectedGanVideoAccountChanged(UploadNhieuShopAccountOption? value)
    {
        if (_dangNapGanVideo) return;
        if (GanVideoDangChay)
        {
            if (!ReferenceEquals(value, _ganVideoKhoaChon))
            {
                _dangNapGanVideo = true;
                try { SelectedGanVideoAccount = _ganVideoKhoaChon; }
                finally { _dangNapGanVideo = false; }
            }
            return;
        }
        _ganVideoNguoiChon = true;
        GanVideoCacTienTrinh.Clear();
        GanVideoBangTienDo.Clear();
        GanVideoTrangThai = "";
        GanVideoTomTatBang = "Chọn tài khoản và bấm Bắt đầu gắn video để xem tiến trình trực tiếp.";
        ThongBaoBangGanVideo();
        ApDungTaiKhoanGanVideo(giuTickCu: false);
    }

    partial void OnGanVideoDangChayChanged(bool value)
    {
        if (value) return;
        if (!_ganVideoChoLamMoi) return;
        _ganVideoChoLamMoi = false;
        LamMoiDanhSachGanVideo();
    }

    partial void OnGanVideoShopSearchTextChanged(string value) => LocDanhSachShopGanVideo();

    private void NapNguonGanVideoTuUiState()
    {
        var (savedPath, savedSheet) = _uiState.LoadGanVideoSource();
        _dangNapNguonGanVideo = true;
        try
        {
            GanVideoNguonPath = savedPath ?? "";
            GanVideoNguonSheet = savedSheet ?? "";
        }
        finally { _dangNapNguonGanVideo = false; }
        _videoSource.Configure(GanVideoNguonPath, GanVideoNguonSheet);
    }

    partial void OnGanVideoNguonPathChanged(string value)
    {
        if (_dangNapNguonGanVideo) return;
        _uiState.SaveGanVideoSource(GanVideoNguonPath, GanVideoNguonSheet);
        _videoSource.Configure(GanVideoNguonPath, GanVideoNguonSheet);
        GanVideoNguonTomTat = "";
        GanVideoNguonBiLoi = false;
        GanVideoNguonDaNap = false;
        if (string.IsNullOrWhiteSpace(value))
            GanVideoNguonSheets.Clear();
    }

    partial void OnGanVideoNguonSheetChanged(string value)
    {
        if (_dangNapNguonGanVideo) return;
        _uiState.SaveGanVideoSource(GanVideoNguonPath, GanVideoNguonSheet);
        _videoSource.Configure(GanVideoNguonPath, GanVideoNguonSheet);
        GanVideoNguonTomTat = "";
        GanVideoNguonBiLoi = false;
        GanVideoNguonDaNap = false;
    }

    private bool CoTheThaoTacNguonGanVideo() => CoTheSuaCauHinhGanVideo;

    [RelayCommand(CanExecute = nameof(CoTheThaoTacNguonGanVideo))]
    private async Task ChonFileNguonGanVideoAsync()
    {
        if (!CoTheThaoTacNguonGanVideo()) return;
        if (Prompts.PickWorkbook(GanVideoNguonPath) is not { } path) return;
        GanVideoNguonPath = path;
        await KiemTraNguonGanVideoAsync();
    }

    [RelayCommand(CanExecute = nameof(CoTheThaoTacNguonGanVideo))]
    private async Task KiemTraNguonGanVideoAsync()
    {
        if (!CoTheThaoTacNguonGanVideo()) return;
        var path = VideoSourceReader.NormalizeSourceText(GanVideoNguonPath);
        if (path.Length == 0)
        {
            GanVideoNguonSheets.Clear();
            GanVideoNguonBiLoi = false;
            GanVideoNguonDaNap = false;
            GanVideoNguonTomTat = "Đang để trống — Gắn video sẽ tra theo sổ SKU đã xuất cục bộ và Hub như cũ.";
            return;
        }

        var cts = new CancellationTokenSource();
        _ganVideoCts = cts;
        GanVideoDangTaiNguon = true;
        GanVideoNguonBiLoi = false;
        GanVideoNguonDaNap = false;
        GanVideoNguonTomTat = "Đang đọc nguồn SKU…";
        try
        {
            var giuSheet = GanVideoNguonSheet;
            var (sheets, map, sheetError) = await _videoSource.InspectAndReloadAsync(path, giuSheet, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            _dangNapNguonGanVideo = true;
            try
            {
                GanVideoNguonSheets.Clear();
                foreach (var s in sheets) GanVideoNguonSheets.Add(s);

                var wanted = VideoSourceReader.NormalizeSheetKey(giuSheet);
                if (map is not null)
                    GanVideoNguonSheet = map.ActualSheetName;
                else if (wanted.Length == 0 && sheets.Count == 1)
                    GanVideoNguonSheet = sheets[0];
                else if (wanted.Length > 0
                         && (sheets.FirstOrDefault(s => VideoSourceReader.SheetNameEquals(s, wanted, StringComparison.Ordinal))
                             ?? sheets.FirstOrDefault(s => VideoSourceReader.SheetNameEquals(s, wanted, StringComparison.OrdinalIgnoreCase))) is { } matched)
                    GanVideoNguonSheet = matched;
                else
                    GanVideoNguonSheet = (giuSheet ?? "").Normalize(NormalizationForm.FormC);
            }
            finally { _dangNapNguonGanVideo = false; }

            _uiState.SaveGanVideoSource(GanVideoNguonPath, GanVideoNguonSheet);
            _videoSource.Configure(GanVideoNguonPath, GanVideoNguonSheet);

            if (sheetError is not null)
            {
                GanVideoNguonBiLoi = true;
                GanVideoNguonDaNap = false;
                GanVideoNguonTomTat = sheetError;
                return;
            }

            if (map is null)
            {
                GanVideoNguonBiLoi = false;
                GanVideoNguonDaNap = false;
                GanVideoNguonTomTat = $"Đã tải {sheets.Count} sheet — hãy chọn Tên sheet bên cạnh.";
                return;
            }

            GanVideoNguonBiLoi = false;
            GanVideoNguonDaNap = true;
            GanVideoNguonTomTat = "✓ " + map.SummaryText;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            GanVideoNguonBiLoi = false;
            GanVideoNguonDaNap = false;
            GanVideoNguonTomTat = "Đã dừng tải nguồn SKU.";
        }
        catch (Exception ex)
        {
            GanVideoNguonBiLoi = true;
            GanVideoNguonDaNap = false;
            GanVideoNguonTomTat = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_ganVideoCts, cts)) _ganVideoCts = null;
            cts.Dispose();
            GanVideoDangTaiNguon = false;
        }
    }

    private void ApDungTaiKhoanGanVideo(bool giuTickCu)
    {
        if (GanVideoDangChay) return;
        var acc = SelectedGanVideoAccount;
        if (acc is null)
        {
            _allGanVideoShops.Clear();
            FilteredGanVideoShops.Clear();
            CapNhatChanGanVideo();
            ThongBaoTomTatShopGanVideo();
            return;
        }
        if (acc.LoginType == PmLoginType.VaoThang)
        {
            _allGanVideoShops.Clear();
            FilteredGanVideoShops.Clear();
            CapNhatChanGanVideo();
            ThongBaoTomTatShopGanVideo();
            return;
        }

        var tickCu = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var tienDoCu = new Dictionary<string, (bool DaXong, string TomTat)>(StringComparer.OrdinalIgnoreCase);
        if (giuTickCu)
        {
            foreach (var s in _allGanVideoShops)
            {
                tickCu[s.ShopLogin] = s.IsSelected;
                if (s.DaXongLuotNay || !string.IsNullOrWhiteSpace(s.TomTatTienDo))
                    tienDoCu[s.ShopLogin] = (s.DaXongLuotNay, s.TomTatTienDo);
            }
            if (tienDoCu.Count == 0 && GanVideoBangTienDo.Count > 0)
            {
                foreach (var d in GanVideoBangTienDo)
                {
                    if (!string.IsNullOrWhiteSpace(d.KhoaShop) && (d.LoaiTrangThai == TrangThaiShopTienDo.Xong || !string.IsNullOrWhiteSpace(d.TomTat)))
                        tienDoCu.TryAdd(d.KhoaShop.Trim(), (d.LoaiTrangThai == TrangThaiShopTienDo.Xong, d.TomTat));
                }
            }
        }

        var pmShops = _pmAccounts.ListShops(acc.Id);
        _allGanVideoShops.Clear();
        foreach (var s in pmShops)
        {
            var login = (s.ShopLogin ?? "").Trim();
            if (login.Length == 0) continue;
            var item = new GanVideoShopItem(
                login,
                s.DisplayName,
                s.ResolvedShopId,
                daQuaVong: false,
                biTuChoiVong: false,
                ThongBaoTomTatShopGanVideo);
            _allGanVideoShops.Add(item);
        }

        CapNhatCoVongTrenDanhSachShopGanVideo(acc.Id, boTickShopMoiQuaVong: false);
        foreach (var item in _allGanVideoShops)
        {
            var quaHoacTuChoi = item.DaQuaVong || item.BiTuChoiVong;
            if (giuTickCu && tickCu.TryGetValue(item.ShopLogin, out var daTick))
                item.IsSelected = quaHoacTuChoi ? false : daTick;
            else
                item.IsSelected = !quaHoacTuChoi;

            if (giuTickCu)
            {
                if (tienDoCu.TryGetValue(item.ShopLogin, out var td)
                    || (!string.IsNullOrWhiteSpace(item.ShopIdText) && tienDoCu.TryGetValue(item.ShopIdText.Trim(), out td)))
                {
                    item.DaXongLuotNay = td.DaXong;
                    item.TomTatTienDo = td.TomTat;
                }
            }
        }

        LocDanhSachShopGanVideo();
        CapNhatChanGanVideo();
        ThongBaoTomTatShopGanVideo();
    }

    private void LamMoiVongKhiVaoManGanVideo()
    {
        if (GanVideoDangChay) return;
        CapNhatChanGanVideo();
        if (SelectedGanVideoAccount is not { LoginType: PmLoginType.Subaccount } acc) return;
        var pmShops = _pmAccounts.ListShops(acc.Id);
        if (pmShops.Count != _allGanVideoShops.Count)
        {
            ApDungTaiKhoanGanVideo(giuTickCu: true);
            return;
        }
        CapNhatCoVongTrenDanhSachShopGanVideo(acc.Id, boTickShopMoiQuaVong: true);
    }

    private void CapNhatCoVongTrenDanhSachShopGanVideo(long accountId, bool boTickShopMoiQuaVong, bool coVongTruocGhiDe = false)
    {
        var (daXong, biTuChoi) = DocVongGanVideoAnToan(accountId);
        var daXongSet = new HashSet<string>(daXong, StringComparer.OrdinalIgnoreCase);
        var biTuChoiSet = new HashSet<string>(biTuChoi.Keys, StringComparer.OrdinalIgnoreCase);
        var biTuChoiTenSet = new HashSet<string>(biTuChoi.Values.Where(v => !string.IsNullOrWhiteSpace(v)), StringComparer.OrdinalIgnoreCase);
        var tenDuyNhat = _allGanVideoShops
            .Where(s => !string.IsNullOrWhiteSpace(s.DisplayName))
            .GroupBy(s => s.DisplayName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var coVongTruocHoacVuaXong = coVongTruocGhiDe || _allGanVideoShops.Any(s => s.DaQuaVong || s.BiTuChoiVong || s.DaXongLuotNay);
        var vongMoiHoanTat = boTickShopMoiQuaVong
            && coVongTruocHoacVuaXong
            && daXongSet.Count == 0
            && biTuChoiSet.Count == 0;

        foreach (var s in _allGanVideoShops)
        {
            var truoc = s.DaQuaVong || s.BiTuChoiVong;
            var biTc = KhopTapKhoaShop(s, biTuChoiSet, tenDuyNhat)
                || (tenDuyNhat.Contains(s.DisplayName.Trim()) && biTuChoiTenSet.Contains(s.DisplayName.Trim()));
            var quaVong = !biTc && KhopTapKhoaShop(s, daXongSet, tenDuyNhat);
            s.BiTuChoiVong = biTc;
            s.DaQuaVong = quaVong;
            var sau = quaVong || biTc;
            if (vongMoiHoanTat)
                s.IsSelected = true;
            else if (boTickShopMoiQuaVong && !truoc && sau)
                s.IsSelected = false;
        }
        ThongBaoTomTatShopGanVideo();
    }

    private static bool KhopTapKhoaShop(GanVideoShopItem s, HashSet<string> tap, HashSet<string> tenDuyNhat)
    {
        if (tap.Contains(s.ShopLogin)) return true;
        if (!string.IsNullOrWhiteSpace(s.ShopIdText) && tap.Contains(s.ShopIdText.Trim())) return true;
        var ten = s.DisplayName.Trim();
        return ten.Length > 0 && tenDuyNhat.Contains(ten) && tap.Contains(ten);
    }

    private (IReadOnlyCollection<string> DaXong, IReadOnlyDictionary<string, string> BiTuChoi) DocVongGanVideoAnToan(long accountId)
    {
        try
        {
            if (_moShop is IAutoProductMan auto)
                return auto.DocVongGanVideo(accountId);
        }
        catch { /* đọc vòng lỗi thì coi như trống */ }
        return (Array.Empty<string>(), new Dictionary<string, string>());
    }

    private void CapNhatChanGanVideo()
    {
        if (SelectedGanVideoAccount is { LoginType: PmLoginType.VaoThang })
        {
            GanVideoChan = CauChanGanVideoVaoThang;
        }
        else if (_videoServerFailed)
        {
            GanVideoChan = CauChanGanVideoMayChu;
        }
        else
        {
            GanVideoChan = "";
        }
        ChayGanVideoCommand.NotifyCanExecuteChanged();
        ResetVongGanVideoCommand.NotifyCanExecuteChanged();
    }

    private void LocDanhSachShopGanVideo()
    {
        var q = (GanVideoShopSearchText ?? "").Trim();
        FilteredGanVideoShops.Clear();
        foreach (var s in _allGanVideoShops)
        {
            if (q.Length == 0
                || s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ShopLogin.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ShopIdText.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredGanVideoShops.Add(s);
            }
        }
    }

    private void ThongBaoTomTatShopGanVideo()
    {
        OnPropertyChanged(nameof(GanVideoCoShopLuu));
        OnPropertyChanged(nameof(GanVideoSelectionSummaryText));
        OnPropertyChanged(nameof(GanVideoNutChay));
        ChayGanVideoCommand.NotifyCanExecuteChanged();
        ResetVongGanVideoCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SelectAllGanVideoShops()
    {
        foreach (var s in FilteredGanVideoShops) s.IsSelected = true;
        ThongBaoTomTatShopGanVideo();
    }

    [RelayCommand]
    private void SelectUnfinishedGanVideoShops()
    {
        foreach (var s in _allGanVideoShops)
            s.IsSelected = !s.DaQuaVong && !s.BiTuChoiVong;
        ThongBaoTomTatShopGanVideo();
    }

    [RelayCommand]
    private void ClearGanVideoShops()
    {
        foreach (var s in FilteredGanVideoShops) s.IsSelected = false;
        ThongBaoTomTatShopGanVideo();
    }

    private bool CoTheResetVongGanVideo()
        => !GanVideoDangChay
           && !GanVideoDangTaiNguon
           && !HostDangChayTuDong
           && SelectedGanVideoAccount is { LoginType: PmLoginType.Subaccount };

    [RelayCommand(CanExecute = nameof(CoTheResetVongGanVideo))]
    private void ResetVongGanVideo()
    {
        if (!CoTheResetVongGanVideo() || SelectedGanVideoAccount is not { } acc) return;
        if (_moShop is not IAutoProductMan auto)
        {
            GanVideoTrangThai = AutoRunResult.NoCheckOrders;
            return;
        }
        int kq;
        try { kq = auto.XoaVongGanVideo(acc.Id); }
        catch (Exception ex)
        {
            GanVideoTrangThai = "Lỗi: " + ex.Message;
            return;
        }
        if (kq < 0)
        {
            GanVideoTrangThai = "Đang chạy lượt tự động — dừng lượt trước khi reset vòng.";
            return;
        }
        CapNhatCoVongTrenDanhSachShopGanVideo(acc.Id, boTickShopMoiQuaVong: false);
        foreach (var s in _allGanVideoShops)
        {
            s.DaXongLuotNay = false;
            s.DangLam = false;
            s.TomTatTienDo = "";
            s.IsSelected = true;
        }
        ThongBaoTomTatShopGanVideo();
        GanVideoTrangThai = kq > 0
            ? $"Đã reset vòng gắn video của {acc.Email} — đã chọn lại toàn bộ shop."
            : $"{acc.Email} hiện không có vòng gắn video đang dở.";
    }

    private bool CoTheChayGanVideo()
        => !GanVideoDangChay
           && !GanVideoDangTaiNguon
           && !HostDangChayTuDong
           && !_videoServerFailed
           && SelectedGanVideoAccount is { LoginType: PmLoginType.Subaccount }
           && (_allGanVideoShops.Count == 0 || _allGanVideoShops.Any(s => s.IsSelected));

    [RelayCommand(CanExecute = nameof(CoTheChayGanVideo))]
    private async Task ChayGanVideoAsync()
    {
        if (!CoTheChayGanVideo() || SelectedGanVideoAccount is not { } acc) return;
        if (_moShop is not IAutoProductMan auto)
        {
            GanVideoTrangThai = AutoRunResult.NoCheckOrders;
            return;
        }
        if (!DocBaOGanVideo(GanVideoSoTienTrinhText, GanVideoSoTabMoiShopText, GanVideoSoSpMoiTienTrinhText, out var m, out var kTab, out var lSp, out var loiO))
        {
            GanVideoTrangThai = loiO!;
            GhiLogTuDong("[Tự động] " + loiO);
            return;
        }

        var cts = new CancellationTokenSource();
        _ganVideoCts = cts;
        var daQuaKiemTraNguon = false;
        try
        {
            if (VideoSourceReader.NormalizeSourceText(GanVideoNguonPath).Length > 0)
            {
                GanVideoDangTaiNguon = true;
                GanVideoTrangThai = "Đang kiểm tra nguồn SKU gắn video…";
                try
                {
                    var map = await _videoSource.ReloadAsync(GanVideoNguonPath, GanVideoNguonSheet, cts.Token);
                    cts.Token.ThrowIfCancellationRequested();
                    if (!string.Equals(GanVideoNguonSheet.Trim(), map.ActualSheetName, StringComparison.Ordinal))
                    {
                        _dangNapNguonGanVideo = true;
                        try { GanVideoNguonSheet = map.ActualSheetName; }
                        finally { _dangNapNguonGanVideo = false; }
                        _uiState.SaveGanVideoSource(GanVideoNguonPath, GanVideoNguonSheet);
                        _videoSource.Configure(GanVideoNguonPath, GanVideoNguonSheet);
                    }
                    GanVideoNguonBiLoi = false;
                    GanVideoNguonDaNap = true;
                    GanVideoNguonTomTat = "✓ " + map.SummaryText;
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    GanVideoTrangThai = "Đã dừng.";
                    return;
                }
                catch (Exception ex)
                {
                    GanVideoNguonBiLoi = true;
                    GanVideoNguonDaNap = false;
                    GanVideoNguonTomTat = ex.Message;
                    GanVideoTrangThai = "Lỗi nguồn SKU: " + ex.Message;
                    GhiLogTuDong("[Tự động] Lỗi nguồn SKU gắn video: " + ex.Message);
                    return;
                }
                finally
                {
                    GanVideoDangTaiNguon = false;
                }
            }
            else
            {
                _videoSource.Configure("", GanVideoNguonSheet);
            }
            daQuaKiemTraNguon = true;
        }
        finally
        {
            if (!daQuaKiemTraNguon)
            {
                if (ReferenceEquals(_ganVideoCts, cts)) _ganVideoCts = null;
                cts.Dispose();
            }
        }

        try { auto.GhiNhoCauHinhGanVideo(m, kTab, lSp); } catch { /* nhớ là phụ */ }
        if (!UploadNhieuShopDangChay)
            UploadNhieuShopSoTienTrinhText = m.ToString(CultureInfo.InvariantCulture);

        List<string>? chiChay = _allGanVideoShops.Count == 0
            ? null
            : _allGanVideoShops.Where(s => s.IsSelected).Select(s => s.ShopLogin).ToList();

        _ganVideoNguoiChon = true;
        _ganVideoKhoaChon = acc;
        GanVideoDangChay = true;
        foreach (var s in _allGanVideoShops)
        {
            s.DangLam = false;
            s.DaXongLuotNay = false;
            s.TomTatTienDo = "";
        }
        GanVideoCacTienTrinh.Clear();
        var slot = 0;
        for (var p = 1; p <= m; p++)
        {
            for (var t = 1; t <= kTab; t++)
            {
                slot++;
                var nhan = NhanSlotGanVideo(m, kTab, p, t);
                GanVideoCacTienTrinh.Add(new GanVideoTienTrinhRow(
                    slot,
                    slot == 1 ? "Đang chuẩn bị" : "Chờ khởi động",
                    "—",
                    slot == 1 ? "Đang mở list shop…" : "Chờ đọc danh sách shop…",
                    nhan));
            }
        }
        GanVideoBangTienDo.Clear();
        ThongBaoBangGanVideo();
        var moTaLuong = kTab > 1 ? $"{m} profile × {kTab} tab/shop" : $"{m} tiến trình";
        GanVideoTomTatBang = $"{acc.Email} — Đang mở list shop… ({moTaLuong}{(lSp is int kk ? $", {kk} SP/tab" : ", chia đều")})";

        try
        {
            var r = await auto.RunAutoVideoAsync(
                acc.Id,
                p =>
                {
                    try { _ui(() => GanVideoTrangThai = p ?? ""); }
                    catch { /* UI đã tắt */ }
                },
                cts.Token,
                m,
                kTab,
                lSp,
                chiChay);
            GanVideoTrangThai = r.Message ?? "";
        }
        catch (OperationCanceledException)
        {
            GanVideoTrangThai = "Đã dừng.";
        }
        catch (Exception ex)
        {
            GanVideoTrangThai = "Lỗi: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_ganVideoCts, cts)) _ganVideoCts = null;
            cts.Dispose();
            try
            {
                _ui(() =>
                {
                    foreach (var s in _allGanVideoShops) s.DangLam = false;
                    var coVongTruocKet = _allGanVideoShops.Any(s => s.DaQuaVong || s.BiTuChoiVong || s.DaXongLuotNay)
                        || GanVideoBangTienDo.Any(d => d.LoaiTrangThai is TrangThaiShopTienDo.Xong or TrangThaiShopTienDo.DaChayTruoc or TrangThaiShopTienDo.TuChoi);
                    var canLamMoi = _ganVideoChoLamMoi;
                    _ganVideoChoLamMoi = false;
                    GanVideoDangChay = false;
                    if (canLamMoi)
                        LamMoiDanhSachGanVideo();
                    CapNhatCoVongTrenDanhSachShopGanVideo(acc.Id, boTickShopMoiQuaVong: true, coVongTruocGhiDe: coVongTruocKet);
                });
            }
            catch
            {
                GanVideoDangChay = false;
            }
        }
    }

    private bool CoTheDungGanVideo() => GanVideoDangChay || GanVideoDangTaiNguon || HostDangChayTuDong || UploadNhieuShopXoaTuDongDangChay;

    [RelayCommand(CanExecute = nameof(CoTheDungGanVideo))]
    private void DungGanVideo()
    {
        try { _ganVideoCts?.Cancel(); } catch { /* đã huỷ */ }
        if (_moShop is not IAutoProductMan auto) return;
        try { auto.CloseListShop(); } catch { /* đóng là best-effort */ }
    }

    internal void HuyGanVideoKhiThoat()
    {
        try { _ganVideoCts?.Cancel(); } catch { /* đang thoát */ }
    }

    private void NhanBanTienDoGanVideo(TienDoVongTuDong? ban)
    {
        if (ban is null) return;
        if (!string.Equals(ban.TenViec, "Gắn video", StringComparison.OrdinalIgnoreCase)) return;

        GanVideoTomTatBang = TaoTomTatBangGanVideo(ban);

        GanVideoCacTienTrinh.Clear();
        if (ban.CacTienTrinh is { Count: > 0 } slots)
        {
            foreach (var st in slots)
                GanVideoCacTienTrinh.Add(new GanVideoTienTrinhRow(st.Slot, st.TrangThai, st.TenShop, st.ChiTiet, st.Nhan));
        }
        else
        {
            var n = Math.Max(1, ban.SoTienTrinh);
            for (var i = 1; i <= n; i++)
                GanVideoCacTienTrinh.Add(new GanVideoTienTrinhRow(i, ban.DangChay ? "Đang chạy" : "Hoàn tất", "—", ban.Cau ?? ""));
        }

        GanVideoBangTienDo.Clear();
        var theoKhoa = new Dictionary<string, GanVideoShopItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _allGanVideoShops)
        {
            theoKhoa[s.ShopLogin] = s;
            if (!string.IsNullOrWhiteSpace(s.ShopIdText))
                theoKhoa.TryAdd(s.ShopIdText.Trim(), s);
        }
        var theoTenDuyNhat = _allGanVideoShops
            .Where(s => !string.IsNullOrWhiteSpace(s.DisplayName))
            .GroupBy(s => s.DisplayName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var tapDangLam = new HashSet<GanVideoShopItem>();
        foreach (var d in ban.Dong ?? Array.Empty<DongTienDoShop>())
        {
            GanVideoBangTienDo.Add(new GanVideoTienDoShopRow(
                d.Stt,
                d.TenShop,
                d.KhoaShop,
                d.TrangThai,
                ChuTrangThaiShopTienDo(d.TrangThai),
                d.TienTrinh ?? "",
                d.TomTat ?? ""));

            GanVideoShopItem? item = null;
            if (!string.IsNullOrWhiteSpace(d.KhoaShop))
                theoKhoa.TryGetValue(d.KhoaShop.Trim(), out item);
            if (item is null && !string.IsNullOrWhiteSpace(d.TenShop))
                theoTenDuyNhat.TryGetValue(d.TenShop.Trim(), out item);

            if (item is not null)
            {
                if (d.TrangThai == TrangThaiShopTienDo.DangLam) tapDangLam.Add(item);
                if (d.TrangThai == TrangThaiShopTienDo.Xong) item.DaXongLuotNay = true;
                if (!string.IsNullOrWhiteSpace(d.TomTat)) item.TomTatTienDo = d.TomTat;
            }
        }
        foreach (var s in _allGanVideoShops)
            s.DangLam = tapDangLam.Contains(s);
        ThongBaoBangGanVideo();
    }

    private void ThongBaoBangGanVideo()
    {
        OnPropertyChanged(nameof(CoGanVideoCacTienTrinh));
        OnPropertyChanged(nameof(ChuaCoGanVideoCacTienTrinh));
        OnPropertyChanged(nameof(CoGanVideoBangTienDo));
        OnPropertyChanged(nameof(ChuaCoGanVideoBangTienDo));
    }

    internal static string TaoTomTatBangGanVideo(TienDoVongTuDong ban)
    {
        if (ban.Dong is not { Count: > 0 })
            return string.IsNullOrWhiteSpace(ban.TenTaiKhoan) ? (ban.Cau ?? "") : $"{ban.TenTaiKhoan} — {ban.Cau}";
        var dau = string.IsNullOrWhiteSpace(ban.TenTaiKhoan) ? ban.Cau : $"{ban.TenTaiKhoan} — {ban.Cau}";
        var (xong, tuChoi, loi, dang, chua) = ban.Dem();
        return $"{dau} · Xong {xong} · Đang làm {dang} · Từ chối {tuChoi} · Lỗi {loi} · Chưa tới {chua}";
    }

    internal static string ChuTrangThaiShopTienDo(TrangThaiShopTienDo t) => t switch
    {
        TrangThaiShopTienDo.ChuaToi => "Chưa tới lượt",
        TrangThaiShopTienDo.DangLam => "Đang làm",
        TrangThaiShopTienDo.Xong => "Xong",
        TrangThaiShopTienDo.Loi => "Lỗi",
        TrangThaiShopTienDo.TuChoi => "Shopee từ chối",
        TrangThaiShopTienDo.DaChayTruoc => "Đã chạy từ lượt trước",
        _ => t.ToString(),
    };

    internal static string? NhanSlotGanVideo(int soProfile, int soTabMoiShop, int profileSlot, int tabSlot)
    {
        if (soTabMoiShop <= 1) return null;
        return soProfile <= 1 ? $"Tab {tabSlot}" : $"P{profileSlot} · Tab {tabSlot}";
    }

    internal static bool DocBaOGanVideo(
        string? chuProfile,
        string? chuTab,
        string? chuSp,
        out int soProfile,
        out int soTabMoiShop,
        out int? soSpMoiTab,
        out string? loi)
    {
        soTabMoiShop = 1;
        soSpMoiTab = null;
        if (!DocSoTienTrinh(chuProfile, out soProfile, out loi))
            return false;

        var rawTab = (chuTab ?? "").Trim();
        if (!int.TryParse(rawTab, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kTab)
            || kTab < 1 || kTab > 6)
        {
            loi = "Số tab / shop phải là số nguyên từ 1 đến 6.";
            return false;
        }
        soTabMoiShop = kTab;

        if (soProfile * soTabMoiShop > 16)
        {
            loi = $"Tổng số luồng (Số profile {soProfile} × Số tab/shop {soTabMoiShop} = {soProfile * soTabMoiShop}) vượt trần 16 — giảm bớt để tránh Shopee giới hạn tần suất (429) và nghẽn RAM.";
            return false;
        }

        var rawSp = (chuSp ?? "").Trim();
        if (rawSp.Length == 0) return true;
        if (!int.TryParse(rawSp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lSp) || lSp < 1)
        {
            loi = "SP / tab để trống (chia đều) hoặc là số nguyên từ 1 trở lên.";
            return false;
        }
        soSpMoiTab = lSp;
        return true;
    }

    internal static bool DocHaiOGanVideo(string? chuN, string? chuK, out int soTienTrinh, out int? soSpMoiTienTrinh, out string? loi)
        => DocBaOGanVideo(chuN, "1", chuK, out soTienTrinh, out _, out soSpMoiTienTrinh, out loi);
}
