using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>Một dòng ô chọn tài khoản trên tab Upload nhiều shop.</summary>
public sealed class UploadNhieuShopAccountOption
{
    public UploadNhieuShopAccountOption(long id, string email, PmLoginType loginType, int shopCount)
    {
        Id = id;
        Email = email;
        LoginType = loginType;
        ShopCount = shopCount;
    }

    public long Id { get; }
    public string Email { get; }
    public PmLoginType LoginType { get; }
    public int ShopCount { get; }

    /// <summary>Email + kiểu (Subaccount / Vào thẳng) + số shop.</summary>
    public string Display =>
        $"{Email} · {(LoginType == PmLoginType.VaoThang ? "Vào thẳng" : "Subaccount")} · {ShopCount} shop";

    public override string ToString() => Display;
}

public sealed partial class MainViewModel
{
    /// <summary>Câu chặn tài khoản vào thẳng — cùng câu Shell dùng khi nút ribbon còn mở form.</summary>
    public const string CauChanUploadVaoThang =
        "Tài khoản \"vào thẳng banhang\" chỉ có MỘT shop — chưa hỗ trợ Auto Upload sản phẩm theo list shop.";

    /// <summary>Câu hoãn cập nhật app khi có lượt tự động (ribbon hoặc tab này). Cùng câu <c>AutoProductManRibbon.LyDoHoanCapNhat</c>.</summary>
    public const string CauHoanCapNhatTuDong =
        "Product Man đang chạy tự động (mở list shop / đồng bộ / upload sản phẩm / gắn video / xoá bản nháp) — cập nhật sẽ làm đứt lượt này; chờ xong hoặc bấm Dừng rồi mới cập nhật.";

    public ObservableCollection<UploadNhieuShopAccountOption> UploadNhieuShopAccounts { get; } = [];

    [ObservableProperty] private UploadNhieuShopAccountOption? _selectedUploadNhieuShopAccount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UploadNhieuShopNutChay))]
    [NotifyCanExecuteChangedFor(nameof(ChayUploadNhieuShopCommand))]
    private AutoUploadDialogViewModel? _uploadNhieuShopForm;

    [ObservableProperty] private string _uploadNhieuShopChan = "";

    [ObservableProperty] private string _uploadNhieuShopTrangThai = "";

    /// <summary>Số tiến trình (1–8) chạy song song các shop trên tab Upload nhiều shop.</summary>
    [ObservableProperty] private string _uploadNhieuShopSoTienTrinhText = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoTheDoiTaiKhoanUploadNhieuShop))]
    [NotifyCanExecuteChangedFor(nameof(ChayUploadNhieuShopCommand), nameof(DungUploadNhieuShopCommand))]
    private bool _uploadNhieuShopDangChay;

    /// <summary>Chữ nút chạy (theo form); khi chưa có form thì «Auto Upload».</summary>
    public string UploadNhieuShopNutChay => UploadNhieuShopForm?.StartButtonText ?? "Auto Upload";

    /// <summary>Combo tài khoản và form cấu hình tắt khi đang chạy tự động.</summary>
    public bool CoTheDoiTaiKhoanUploadNhieuShop => !UploadNhieuShopDangChay && !UploadNhieuShopHostDangChay;

    /// <summary>Tồn kho mỗi phân loại của tab này trong phiên. Không ghi ui-state, không ghi seller.json. Còn khi form bị bỏ.</summary>
    private string _tonKhoUploadNhieuShop = "3369";

    private bool _dangNapUploadNhieuShop;
    private bool _uploadNhieuShopNguoiChon;
    private bool _uploadNhieuShopChoLamMoi;
    private int _dangLamMoiUpload;
    private CancellationTokenSource? _uploadNhieuShopCts;
    private AutoUploadDialogViewModel? _uploadNhieuShopFormNghe;
    private UploadNhieuShopAccountOption? _uploadNhieuShopKhoaChon;

    private bool UploadNhieuShopHostDangChay
    {
        get
        {
            try { return _moShop is IAutoProductMan auto && auto.DangChayTuDong; }
            catch { return false; }
        }
    }

    private bool UploadNhieuShopXoaTuDongDangChay
    {
        get
        {
            try { return _moShop is IAutoProductMan auto && auto.DangXoaSpTuDong; }
            catch { return false; }
        }
    }

    /// <summary>Host đang giữ chỗ hoặc đang chạy lượt tự động (đọc Excel, mở list shop, Brave).</summary>
    public bool HostDangChayTuDong => UploadNhieuShopHostDangChay;

    private void NoiUploadNhieuShop()
    {
        if (_moShop is not IAutoProductMan auto) return;
        try
        {
            var nho = auto.DocNhoTienTrinh();
            UploadNhieuShopSoTienTrinhText = nho.SoTienTrinh.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { /* đọc hỏng giữ mặc định 1 */ }
        auto.TuDongDoi += () =>
        {
            try
            {
                _ui(() =>
                {
                    OnPropertyChanged(nameof(CoTheDoiTaiKhoanUploadNhieuShop));
                    ChayUploadNhieuShopCommand.NotifyCanExecuteChanged();
                    DungUploadNhieuShopCommand.NotifyCanExecuteChanged();
                });
            }
            catch { /* UI đã tắt */ }
        };
        auto.AutoDeleteLiveStatusChanged += _ =>
        {
            try { _ui(() => DungUploadNhieuShopCommand.NotifyCanExecuteChanged()); }
            catch { /* UI đã tắt */ }
        };
    }

    /// <summary>Làm mới ô tài khoản. Đang chạy thì hoãn tới khi lượt tab xong — không dựng lại form giữa chừng.</summary>
    private void YeuCauLamMoiUploadNhieuShop()
    {
        if (UploadNhieuShopDangChay)
        {
            _uploadNhieuShopChoLamMoi = true;
            return;
        }
        LamMoiDanhSachUploadNhieuShop();
    }

    private void LamMoiDanhSachUploadNhieuShop()
    {
        if (_dangLamMoiUpload > 0) return;
        _dangLamMoiUpload++;
        try
        {
            var records = _pmAccounts.ListAccounts();
            var counts = _pmAccounts.ListAllShops()
                .GroupBy(s => s.AccountId)
                .ToDictionary(g => g.Key, g => g.Count());
            var giu = SelectedUploadNhieuShopAccount?.Id;

            _dangNapUploadNhieuShop = true;
            UploadNhieuShopAccountOption? chon;
            try
            {
                UploadNhieuShopAccounts.Clear();
                foreach (var r in records)
                {
                    var cnt = counts.TryGetValue(r.Id, out var c) ? c : 0;
                    UploadNhieuShopAccounts.Add(new UploadNhieuShopAccountOption(r.Id, r.Email, r.LoginType, cnt));
                }

                chon = null;
                if (_uploadNhieuShopNguoiChon && giu is long id)
                    chon = UploadNhieuShopAccounts.FirstOrDefault(a => a.Id == id);
                if (chon is null)
                {
                    _uploadNhieuShopNguoiChon = false;
                    chon = ChonMacDinhUploadNhieuShop();
                }
                SelectedUploadNhieuShopAccount = chon;
            }
            finally { _dangNapUploadNhieuShop = false; }

            ApDungTaiKhoanUploadNhieuShop(batBuoc: false);
        }
        finally { _dangLamMoiUpload--; }
    }

    /// <summary>Tài khoản đang chọn ở tab Tài khoản nếu là Subaccount; không thì Subaccount đầu tiên; không có thì để trống.</summary>
    private UploadNhieuShopAccountOption? ChonMacDinhUploadNhieuShop()
    {
        if (SelectedPmAccount is { LoginType: PmLoginType.Subaccount } cur)
        {
            var same = UploadNhieuShopAccounts.FirstOrDefault(a => a.Id == cur.Id);
            if (same is not null) return same;
        }
        return UploadNhieuShopAccounts.FirstOrDefault(a => a.LoginType == PmLoginType.Subaccount);
    }

    /// <summary>Chưa tự chọn trên combo tab này thì bám tài khoản tab Tài khoản. Gọi khi lựa chọn bên tab Tài khoản đổi.</summary>
    private void DongBoMacDinhUploadNhieuShop()
    {
        if (_uploadNhieuShopNguoiChon || UploadNhieuShopDangChay || UploadNhieuShopAccounts.Count == 0) return;
        var chon = ChonMacDinhUploadNhieuShop();
        if (ReferenceEquals(chon, SelectedUploadNhieuShopAccount))
        {
            if (UploadNhieuShopForm is null && chon is { LoginType: PmLoginType.Subaccount })
                ApDungTaiKhoanUploadNhieuShop(batBuoc: false);
            return;
        }
        _dangNapUploadNhieuShop = true;
        try { SelectedUploadNhieuShopAccount = chon; }
        finally { _dangNapUploadNhieuShop = false; }
        ApDungTaiKhoanUploadNhieuShop(batBuoc: false);
    }

    partial void OnSelectedUploadNhieuShopAccountChanged(UploadNhieuShopAccountOption? value)
    {
        if (_dangNapUploadNhieuShop) return;
        if (UploadNhieuShopDangChay)
        {
            if (!ReferenceEquals(value, _uploadNhieuShopKhoaChon))
            {
                _dangNapUploadNhieuShop = true;
                try { SelectedUploadNhieuShopAccount = _uploadNhieuShopKhoaChon; }
                finally { _dangNapUploadNhieuShop = false; }
            }
            return;
        }
        _uploadNhieuShopNguoiChon = true;
        ApDungTaiKhoanUploadNhieuShop(batBuoc: true);
    }

    partial void OnUploadNhieuShopDangChayChanged(bool value)
    {
        if (value) return;
        if (!_uploadNhieuShopChoLamMoi) return;
        _uploadNhieuShopChoLamMoi = false;
        LamMoiDanhSachUploadNhieuShop();
    }

    partial void OnUploadNhieuShopFormChanged(AutoUploadDialogViewModel? value)
    {
        if (_uploadNhieuShopFormNghe is not null)
            _uploadNhieuShopFormNghe.PropertyChanged -= KhiFormUploadNhieuShopDoi;
        _uploadNhieuShopFormNghe = value;
        if (value is not null)
            value.PropertyChanged += KhiFormUploadNhieuShopDoi;
    }

    /// <param name="batBuoc">true khi người dùng đổi tài khoản trên combo — dựng form mới, không chép ô Excel/sheet/dòng/danh mục của tài khoản cũ. Ô tồn kho mỗi phân loại giữ theo form cũ nếu còn; form đã bị bỏ thì lấy số nhớ trong phiên.</param>
    private void ApDungTaiKhoanUploadNhieuShop(bool batBuoc)
    {
        if (UploadNhieuShopDangChay) return;
        var acc = SelectedUploadNhieuShopAccount;
        if (acc is null)
        {
            UploadNhieuShopForm = null;
            UploadNhieuShopChan = "";
            return;
        }
        if (acc.LoginType == PmLoginType.VaoThang)
        {
            UploadNhieuShopForm = null;
            UploadNhieuShopChan = CauChanUploadVaoThang;
            return;
        }
        var cu = UploadNhieuShopForm;
        if (!batBuoc && cu is not null && FormUploadKhongDoi(cu, acc))
        {
            if (UploadNhieuShopChan.Length > 0) UploadNhieuShopChan = "";
            LamMoiDieuKienVaCoExportUploadNhieuShop();
            return;
        }
        UploadNhieuShopChan = "";
        var moi = CreateAutoUploadDialogViewModel(acc.Id, acc.Email);
        if (!batBuoc && cu is not null && cu.AccountId == acc.Id)
            moi.ChepODaChonTu(cu);
        else if (cu is not null)
            moi.StockPerVariationText = cu.StockPerVariationText;
        UploadNhieuShopForm = moi;
    }

    /// <summary>
    /// Cùng tài khoản, cùng số shop, và cùng tập <c>AccountFormId</c> cùng nhãn / login / shop_id / tên Hub / sheet đã lưu.
    /// Cờ đã export không tính — đường không đổi chỉ làm mới cờ đó.
    /// </summary>
    private bool FormUploadKhongDoi(AutoUploadDialogViewModel form, UploadNhieuShopAccountOption acc)
    {
        if (form.AccountId != acc.Id) return false;
        if (!string.Equals(form.AccountEmail, acc.Email, StringComparison.Ordinal)) return false;
        if (form.TotalShopCount != acc.ShopCount) return false;
        return form.TrungKhopDanhSachShop(ChupShopChoFormUpload(acc.Id));
    }

    /// <summary>Làm mới câu điều kiện tiên quyết và cờ đã export trên form đang có. Không dựng lại form.</summary>
    private void LamMoiDieuKienVaCoExportUploadNhieuShop()
    {
        if (UploadNhieuShopForm is not { } form) return;
        form.CapNhatCoExportVaDieuKien(CoExportTheoForm(form.AccountId), CheckAutoUploadPrerequisites());
    }

    private Dictionary<string, bool> CoExportTheoForm(long accountId)
    {
        var d = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in Accounts)
        {
            if (a.PmAccountId != accountId) continue;
            d[a.Id] = a.IsExcelExported;
        }
        return d;
    }

    private void KhiFormUploadNhieuShopDoi(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AutoUploadDialogViewModel.StockPerVariationText)
            && sender is AutoUploadDialogViewModel form)
            _tonKhoUploadNhieuShop = form.StockPerVariationText;
        if (e.PropertyName is nameof(AutoUploadDialogViewModel.CanStart))
            ChayUploadNhieuShopCommand.NotifyCanExecuteChanged();
        if (e.PropertyName is nameof(AutoUploadDialogViewModel.StartButtonText))
            OnPropertyChanged(nameof(UploadNhieuShopNutChay));
    }

    private bool CoTheChayUploadNhieuShop()
        => !UploadNhieuShopDangChay
           && !UploadNhieuShopHostDangChay
           && UploadNhieuShopForm is { CanStart: true };

    [RelayCommand(CanExecute = nameof(CoTheChayUploadNhieuShop))]
    private async Task ChayUploadNhieuShopAsync()
    {
        if (!CoTheChayUploadNhieuShop() || UploadNhieuShopForm is not { } form) return;
        var plan = form.BuildPlan();
        if (plan is null) return;
        if (_moShop is not IAutoProductMan auto)
        {
            UploadNhieuShopTrangThai = AutoRunResult.NoCheckOrders;
            return;
        }
        if (!DocSoTienTrinh(UploadNhieuShopSoTienTrinhText, out var n, out var loiSoTienTrinh))
        {
            UploadNhieuShopTrangThai = loiSoTienTrinh!;
            GhiLogTuDong("[Tự động] " + loiSoTienTrinh);
            return;
        }
        try { auto.GhiNhoTienTrinh(n, auto.DocNhoTienTrinh().SoSpMoiTienTrinh); } catch { /* nhớ là phụ */ }
        if (!GanVideoDangChay)
        {
            GanVideoSoTienTrinhText = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try { GanVideoSoTabMoiShopText = auto.DocNhoCauHinhGanVideo().SoTabMoiShop.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch { /* phụ */ }
        }

        _uploadNhieuShopNguoiChon = true;
        _uploadNhieuShopKhoaChon = SelectedUploadNhieuShopAccount;
        UploadNhieuShopDangChay = true;
        form.XoaTienDoUpload();
        var cts = new CancellationTokenSource();
        _uploadNhieuShopCts = cts;
        try
        {
            var r = await auto.RunAutoUploadAsync(plan, p =>
            {
                try
                {
                    _ui(() =>
                    {
                        if (!form.NhanTinTienDo(p)) UploadNhieuShopTrangThai = p ?? "";
                    });
                }
                catch { /* UI đã tắt */ }
            }, cts.Token, n);
            UploadNhieuShopTrangThai = r.Message ?? "";
        }
        catch (OperationCanceledException)
        {
            UploadNhieuShopTrangThai = "Đã dừng.";
        }
        catch (Exception ex)
        {
            UploadNhieuShopTrangThai = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_uploadNhieuShopCts, cts)) _uploadNhieuShopCts = null;
            cts.Dispose();
            try
            {
                _ui(() =>
                {
                    form.DungQuayUpload();
                    LamMoiDieuKienVaCoExportUploadNhieuShop();
                    UploadNhieuShopDangChay = false;
                });
            }
            catch
            {
                UploadNhieuShopDangChay = false;
            }
        }
    }

    private bool CoTheDungUploadNhieuShop()
        => UploadNhieuShopDangChay || UploadNhieuShopHostDangChay || UploadNhieuShopXoaTuDongDangChay;

    [RelayCommand(CanExecute = nameof(CoTheDungUploadNhieuShop))]
    private void DungUploadNhieuShop()
    {
        try { _uploadNhieuShopCts?.Cancel(); }
        catch { /* đã huỷ */ }
        if (_moShop is not IAutoProductMan auto) return;
        try { auto.CloseListShop(); }
        catch { /* đóng là best-effort */ }
    }

    internal void HuyUploadNhieuShopKhiThoat()
    {
        try { _uploadNhieuShopCts?.Cancel(); }
        catch { /* đang thoát */ }
    }

    internal static bool DocSoTienTrinh(string? chu, out int soTienTrinh, out string? loi)
    {
        var raw = (chu ?? "").Trim();
        if (!int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out soTienTrinh)
            || soTienTrinh < 1 || soTienTrinh > 8)
        {
            soTienTrinh = 1;
            loi = "Số tiến trình phải là số nguyên từ 1 đến 8.";
            return false;
        }
        loi = null;
        return true;
    }
}
