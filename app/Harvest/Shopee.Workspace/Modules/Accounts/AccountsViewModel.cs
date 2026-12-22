using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Accounts;
using Shopee.Core.Browser;
using Shopee.Core.Infrastructure;
using Shopee.Core.Proxy;
using Shopee.Modules.CheckAccount;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Modules.CheckAccount;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.Modules.Accounts;

/// <summary>
/// Mục "Tài khoản & Proxy" dùng chung. Quản lý kho <see cref="AccountStore"/>: thêm/xóa/sửa
/// tài khoản Shopee + cấu hình proxy + profile. Scrape và Search đều đọc cùng kho này.
/// </summary>
public sealed partial class AccountsViewModel : ObservableObject
{
    public ObservableCollection<AccountItemViewModel> Items { get; } = [];

    public string[] RegionOptions { get; } = ["random", "bac", "trung", "nam"];
    public string[] ProxyTypeOptions { get; } = ["http", "socks5"];

    // Bộ lọc hiển thị: MẶC ĐỊNH chỉ hiện tk còn dùng được; chọn "Bị lỗi/captcha" mới hiện tk đã bị
    // đánh dấu (Disabled) khi dính captcha lúc Scrape/Search — để xử lý sau.
    public string[] FilterOptions { get; } = ["Còn dùng được", "Bị lỗi / captcha", "Tất cả"];

    public const string ErrorFilter = "Bị lỗi / captcha";

    [ObservableProperty] private string _selectedFilter = "Còn dùng được";
    partial void OnSelectedFilterChanged(string value)
    {
        Reload();
        OnPropertyChanged(nameof(IsErrorFilter));
        OpenForCheckCommand.NotifyCanExecuteChanged();   // double-click mở giải captcha CHỈ ở bộ lọc "Bị lỗi/captcha"
    }

    /// <summary>Chỉ true khi đang xem bộ lọc "Bị lỗi / captcha" — nút "Kiểm tra tk lỗi" chỉ hiện lúc đó.</summary>
    public bool IsErrorFilter => SelectedFilter == ErrorFilter;

    public int ErroredCount => AccountStore.Shared.Accounts.Count(a => a.Disabled);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand), nameof(ReenableCommand))]
    private AccountItemViewModel? _selected;

    public bool HasSelection => Selected is not null;

    [ObservableProperty] private string _status = "";

    private readonly Action? _openProxySettings;

    /// <summary>Tóm tắt trạng thái kho Proxy dùng chung (cấu hình tại Cài đặt → Proxy).</summary>
    [ObservableProperty] private string _sharedProxySummary = "";

    public bool HasOpenProxySettings => _openProxySettings is not null;

    /// <summary>Form "Check tài khoản" — giữ 1 instance để phiên check đang chạy không mất khi đóng/mở lại cửa sổ.</summary>
    public CheckAccountViewModel CheckAccount { get; } = new();
    private CheckAccountWindow? _checkWindow;

    // Chiếu kho Shopee (đã lọc theo SelectedFilter) → Items, giữ Selected theo Id (idiom Store.Changed→Reload
    // gom vào ObservableProjection). KHÔNG guard id-set: Reload còn tính lại số hiển thị/tổng/lỗi mỗi lần.
    private readonly ObservableProjection<ShopeeAccount, AccountItemViewModel> _projection;

    public AccountsViewModel(Action? openProxySettings = null)
    {
        _openProxySettings = openProxySettings;
        _projection = new ObservableProjection<ShopeeAccount, AccountItemViewModel>(
            Items, FilteredAccounts, a => new AccountItemViewModel(a),
            x => x.Model.Id, a => a.Id, () => Selected, v => Selected = v);
        Reload();
        RefreshSharedProxySummary();
        // Kho proxy dùng chung đổi → cập nhật dòng tóm tắt.
        SharedProxyConfigStore.Shared.Changed += () => UiThread.Post(RefreshSharedProxySummary);
        // Tự làm mới khi kho chung thay đổi (vd: Check Shopee Account lưu tk mới vào).
        AccountStore.Shared.Changed += () => UiThread.Post(Reload);
        // Cột "Tình trạng" cập nhật khi Scrape/Search bắt đầu/kết thúc/mượn/nhả tk — chỉ refresh cột, không reload cả list.
        ShopeeAccountUsage.Shared.Changed += () => UiThread.Post(RefreshUsageColumn);
    }

    private void RefreshUsageColumn()
    {
        foreach (var it in Items) it.RefreshUsage();
    }

    private void RefreshSharedProxySummary()
    {
        var count = SharedProxyConfigStore.Shared.Count;
        var cfg = SharedProxyConfigStore.Shared.Current;
        SharedProxySummary = count == 0
            ? "Chưa cấu hình proxy dùng chung — bấm \"Cấu hình Proxy…\" để thiết lập (dùng chung với Gắn video)."
            : $"Đang có {count} proxy dùng chung (vùng: {cfg.Region}, loại mặc định: {cfg.ProxyType}) — dùng chung với Gắn video.";
    }

    [RelayCommand]
    private void OpenProxySettings() => _openProxySettings?.Invoke();

    private bool SaveStore(string success, string failure)
    {
        if (AccountStore.Shared.Save())
        {
            Status = success;
            return true;
        }

        Status = failure;
        return false;
    }

    /// <summary>Nguồn hiển thị theo bộ lọc: mặc định chỉ tk còn dùng được; "Bị lỗi/captcha" = tk Disabled; "Tất cả".</summary>
    private IEnumerable<ShopeeAccount> FilteredAccounts() => SelectedFilter switch
    {
        "Bị lỗi / captcha" => AccountStore.Shared.Accounts.Where(a => a.Disabled),
        "Tất cả" => AccountStore.Shared.Accounts,
        _ => AccountStore.Shared.Accounts.Where(a => !a.Disabled),   // "Còn dùng được" (mặc định)
    };

    private void Reload()
    {
        _projection.Rebuild();   // dựng lại Items theo bộ lọc + giữ Selected theo Id
        var total = AccountStore.Shared.Accounts.Count;
        var err = ErroredCount;
        Status = err > 0
            ? $"{Items.Count} hiển thị · {total} tổng · ⚠ {err} bị lỗi/failed (lọc \"Bị lỗi\" để xem)."
            : $"{Items.Count} hiển thị · {total} tổng.";
        OnPropertyChanged(nameof(ErroredCount));
        OnPropertyChanged(nameof(ImportNotice));
        OnPropertyChanged(nameof(HasImportNotice));
        OnPropertyChanged(nameof(CanReimport));
        ReimportCommand.NotifyCanExecuteChanged();
    }

    // ── Nhập MỘT LẦN từ ShopeeBackend hỏng / chưa đủ: kho vẫn ghi được; báo + nút nhập lại (chỉ khi kho chưa lưu gì) ──
    /// <summary>Lý do lần nhập từ ShopeeBackend cũ hỏng / chưa đủ (null = ổn).</summary>
    public string? ImportNotice => AccountStore.Shared.ImportNotice;
    public bool HasImportNotice => ImportNotice is not null;
    /// <summary>Còn nhập lại được (kho chưa có file đã lưu) — không bao giờ ghi đè phần đã sửa.</summary>
    public bool CanReimport => AccountStore.Shared.CanReimport;

    [RelayCommand(CanExecute = nameof(CanReimport))]
    private void Reimport()
    {
        var (_, message) = AccountStore.Shared.Reimport();
        Status = message;
    }

    // Account đã xử lý xong (vd vừa re-verify) → bật lại để đưa về rotation Scrape/Search.
    [RelayCommand(CanExecute = nameof(CanReenable))]
    private void Reenable()
    {
        if (Selected is null) return;
        // Lấy tên TRƯỚC khi Save(): Save → Changed → Reload đồng bộ; nếu đang lọc "Bị lỗi" thì tk vừa bật
        // hết Disabled → biến mất khỏi danh sách → Selected thành null → dùng Selected sau đó sẽ NRE.
        var name = Selected.DisplayName;
        var id = Selected.Model.Id;                       // giữ TRƯỚC Save (Save→Reload có thể null Selected)
        var prevCaptcha = Selected.Model.CaptchaUrl;
        Selected.Model.Disabled = false;
        Selected.Model.LastError = null;
        Selected.Model.CaptchaUrl = null;                 // đã ổn → xoá luôn link captcha cũ
        if (!SaveStore(
                $"Đã bật lại \"{name}\" → quay về rotation.",
                $"Không lưu được thay đổi của \"{name}\"."))
        {
            Selected.Model.Disabled = true;
            Selected.Model.LastError ??= "Khôi phục trạng thái lỗi do lưu thất bại.";
            Selected.Model.CaptchaUrl = prevCaptcha;
            return;
        }
        // Client: bật lại = acc đã ổn → GỠ báo trên Hub (như "Đóng và lưu"), tránh Hub xoá nhầm acc đang tốt.
        // App local: không báo Hub (standalone).

    }

    private bool CanReenable() => Selected?.Model.Disabled == true;

    private static async Task<string?> ResolveProxyAsync(ShopeeAccount a)
    {
        if (!string.IsNullOrWhiteSpace(a.ManualProxy))
            return a.ManualProxy.Contains("://") ? a.ManualProxy.Trim() : "http://" + a.ManualProxy.Trim();
        if (!string.IsNullOrWhiteSpace(a.KiotProxyKey))
        {
            // ƯU TIÊN /current để IP lúc kiểm tra/đăng nhập TRÙNG IP lúc scrape (cùng key, sống ~30').
            // CHỈ /new khi /current chưa có proxy (key chưa kích hoạt / hết hạn) — gán IP mới một lần,
            // các lần sau /current dùng lại. KHÔNG /new mỗi lần (sẽ xoay IP → scrape sau IP khác → captcha).
            var r = await KiotProxyClient.FetchCurrentAsync(a.KiotProxyKey, default, a.ProxyType);
            if (r.Proxy is null)
                r = await KiotProxyClient.FetchNewAsync(a.KiotProxyKey, default, a.ProxyType);
            return r.Proxy;
        }
        return null;
    }

    // ── Vai trò máy: client chỉ-xem + xử-lý-captcha; Hub/standalone full quản lý ──
    /// <summary>Client (đã nối Hub, KHÔNG phải máy Hub) → khóa quản lý danh sách (thêm/import/xóa/sửa/proxy).</summary>
    /// <summary>true khi file kho (harvest\accounts.json) đọc hỏng → khoá ghi để khỏi ghi đè.</summary>
    public bool IsReadOnlyMode => AccountStore.Shared.LoadError is not null;
    /// <summary>Sửa tài khoản/proxy được khi file kho đọc ổn.</summary>
    public bool IsFullEditMode => !IsReadOnlyMode;
    /// <summary>Lý do khoá ghi (null = ghi được).</summary>
    public string? ReadOnlyReason => AccountStore.Shared.LoadError;
    // ── Xử lý captcha THỦ CÔNG (double-click mở Brave bằng ĐÚNG profile acc, giải rồi đóng) ──
    private BrowserLauncher? _checkLauncher;
    private string? _checkingId;
    private string _checkingName = "";
    /// <summary>Đang mở 1 Brave để giải captcha → bật các nút "Đóng và …".</summary>
    public bool IsCheckOpen => _checkLauncher is not null;

    /// <summary>Double-click 1 acc (CHỈ ở bộ lọc "Bị lỗi/captcha") → mở Brave bằng profile acc tại trang captcha
    /// (hoặc trang chủ) để GIẢI TAY, để MỞ. Giới hạn ở filter lỗi để luôn có nút "Đóng và…" mà đóng lại (khỏi rò Brave).</summary>
    [RelayCommand(CanExecute = nameof(IsErrorFilter))]
    private async Task OpenForCheck(AccountItemViewModel? row)
    {
        var acc = row?.Model ?? Selected?.Model;
        if (acc is null || !IsErrorFilter) return;
        CloseCheckBrowser();
        BrowserLauncher? launcher = null;
        try
        {
            var proxy = await ResolveProxyAsync(acc);
            var profileDir = Path.Combine(SuitePaths.WorkspaceModuleDir("shared"), "profiles", acc.Id);
            Directory.CreateDirectory(profileDir);
            var url = !string.IsNullOrWhiteSpace(acc.CaptchaUrl) ? acc.CaptchaUrl! : "https://shopee.vn";
            var hasLogin = !string.IsNullOrWhiteSpace(acc.ShopeeAccountLogin);

            // MỞ cửa sổ + GÁN _checkLauncher ĐỒNG BỘ (KHÔNG await xen giữa) → cửa sổ vừa mở là ĐÃ kill được
            // ngay: KillCheckBrowser/CloseCheckBrowser (rời màn / đóng app / bấm "Đóng và…") LUÔN với tới,
            // KHÔNG rò cửa sổ có phiên login kể cả khi auto-login còn đang chạy (có thể lâu).
            launcher = new BrowserLauncher(BrowserKind.Brave);
            _checkLauncher = launcher; _checkingId = acc.Id; _checkingName = acc.DisplayName;
            launcher.Launch(profileDir, proxy, hasLogin ? ShopeeAccountChecker.LoginUrl : url);
            OnCheckStateChanged();
            Status = $"Đang mở & tự đăng nhập \"{acc.DisplayName}\" trước khi giải captcha…";

            // TỰ ĐĂNG NHẬP trước (nếu chưa có phiên) rồi mở URL lỗi trên CHÍNH cửa sổ đó — GIỐNG "Check Shopee Account".
            await new ShopeeAccountChecker().LoginThenNavigateAsync(launcher, acc.ShopeeAccountLogin, url, CancellationToken.None);

            // Giữa lúc auto-login, user có thể đã bấm "Đóng và…" / rời màn (CloseCheckBrowser đã kill+null)
            // → đừng ghi đè status/thao tác đó.
            if (!ReferenceEquals(_checkLauncher, launcher)) return;
            Status = $"Đã mở \"{acc.DisplayName}\" (đã tự đăng nhập) — giải captcha xong bấm \"Đóng và lưu\""
                     + " (hoặc \"Đóng và xóa tk\").";
        }
        catch (Exception ex)
        {
            if (launcher is not null && ReferenceEquals(_checkLauncher, launcher)) CloseCheckBrowser();
            Status = "Không mở được trình duyệt: " + ex.Message;
        }
    }

    private void CloseCheckBrowser()
    {
        try { _checkLauncher?.Kill(); } catch { }
        _checkLauncher = null; _checkingId = null; _checkingName = "";
        OnCheckStateChanged();
    }

    /// <summary>Đóng Brave check đang mở — gọi khi rời màn Tài khoản / đóng app (khỏi rò cửa sổ có phiên login).</summary>
    public void KillCheckBrowser() => CloseCheckBrowser();

    private void OnCheckStateChanged()
    {
        OnPropertyChanged(nameof(IsCheckOpen));
        CloseAndSaveCommand.NotifyCanExecuteChanged();
        CloseAndReportFailedCommand.NotifyCanExecuteChanged();
        CloseAndDeleteCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Đã sửa OK: đóng Brave + bật lại acc (bỏ Disabled/lỗi/captcha) + lưu + gỡ báo trên Hub.</summary>
    [RelayCommand(CanExecute = nameof(IsCheckOpen))]
    private void CloseAndSave()
    {
        var id = _checkingId; var name = _checkingName;
        CloseCheckBrowser();
        if (id is null) return;
        var acc = AccountStore.Shared.Accounts.FirstOrDefault(a => a.Id == id);
        if (acc is not null) { acc.Disabled = false; acc.LastError = null; acc.CaptchaUrl = null; AccountStore.Shared.Save(); }
        // App local: không báo Hub.

    }

    /// <summary>CLIENT không sửa được: đóng Brave, GIỮ acc tắt, báo Hub "failed" để Hub quyết giữ/xóa.</summary>
    [RelayCommand(CanExecute = nameof(IsCheckOpen))]
    private void CloseAndReportFailed()
    {
        var id = _checkingId; var name = _checkingName;
        var acc = AccountStore.Shared.Accounts.FirstOrDefault(a => a.Id == id);
        var reason = acc?.LastError ?? "Client không sửa được captcha";
        var captchaUrl = acc?.CaptchaUrl;
        CloseCheckBrowser();
        if (id is null) return;
        // App local: không báo Hub.

    }

    /// <summary>HUB/standalone: đóng Brave + XÓA acc khỏi kho (mirror gỡ mọi client) + gỡ báo.</summary>
    [RelayCommand(CanExecute = nameof(IsCheckOpen))]
    private void CloseAndDelete()
    {
        var id = _checkingId; var name = _checkingName;
        CloseCheckBrowser();
        if (id is null) return;
        AccountStore.Shared.Remove(id);
        // App local: không báo Hub.

    }

    // ── Đồng bộ acc + proxy từ Hub (chỉ hiện khi máy này là client của một Hub) ──
    // (Hub client concept removed.)
    // (App local: no Hub.)
    // (Hub client removed — App local.)


    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    // [Hub bỏ]
    [RelayCommand]
    private void Add()
    {
        var model = new ShopeeAccount { Label = "Tài khoản mới" };
        if (AccountStore.Shared.Add(model))
        {
            Selected = Items.FirstOrDefault(x => x.Model.Id == model.Id) ?? Selected;
            Status = $"{Items.Count} tài khoản.";
        }
        else
        {
            Status = "Không thêm được tài khoản mới.";
        }
    }

    /// <summary>
    /// Xóa các tài khoản đang chọn. Nhận danh sách chọn (DataGrid.SelectedItems) qua CommandParameter
    /// để xóa NHIỀU acc cùng lúc; nếu không có thì xóa acc đang Selected. Xóa hàng loạt bằng 1 lần
    /// ReplaceAll (ghi file + Reload 1 lần) thay vì Remove từng cái (mỗi cái 1 lần ghi → giật).
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task DeleteAsync(object? selectedItems)
    {
        var targets = (selectedItems as System.Collections.IList)?
                          .Cast<AccountItemViewModel>().ToList()
                      ?? [];
        if (targets.Count == 0 && Selected is not null)
            targets.Add(Selected);
        if (targets.Count == 0) return;

        var msg = targets.Count == 1
            ? $"Xóa tài khoản \"{targets[0].DisplayName}\"?"
            : $"Xóa {targets.Count} tài khoản đã chọn?";
        if (!await Dialogs.ConfirmAsync(msg, "Xóa tài khoản"))
            return;

        var ids = targets.Select(t => t.Model.Id).ToHashSet(StringComparer.Ordinal);
        // ReplaceAll → Save → Changed → Reload tự dựng lại Items (không cần Items.Remove thủ công).
        if (AccountStore.Shared.ReplaceAll(AccountStore.Shared.Accounts.Where(a => !ids.Contains(a.Id))))
        {
            Status = $"Đã xóa {ids.Count} tài khoản · còn {AccountStore.Shared.Accounts.Count}.";
            // Gỡ luôn báo lỗi (nếu có) của các acc vừa xóa → panel "Acc client báo lỗi" không còn dòng mồ côi.
        // App local: không báo Hub.
        }
        else
            Status = $"Không xóa được {ids.Count} tài khoản đã chọn.";
    }

    [RelayCommand]
    private void Save()
    {
        // Kho lưu chung 1 file accounts.json (toàn bộ tk) → mỗi lần lưu ghi lại cả file (tk vừa sửa +
        // các tk khác giữ nguyên). Báo "đã lưu thay đổi" cho rõ thay vì "đã lưu N tk" (gây hiểu nhầm).
        var name = Selected?.DisplayName;
        SaveStore(
            string.IsNullOrWhiteSpace(name) ? "Đã lưu thay đổi." : $"Đã lưu thay đổi \"{name}\".",
            string.IsNullOrWhiteSpace(name) ? "Không lưu được thay đổi." : $"Không lưu được thay đổi của \"{name}\".");
    }

    /// <summary>Mở form Check tài khoản trong cửa sổ riêng (không chặn màn Tài khoản). Đã mở thì kích hoạt lại.</summary>
    [RelayCommand]
    private void OpenCheckAccount()
    {
        if (_checkWindow is not null) { _checkWindow.Activate(); return; }
        var win = new CheckAccountWindow { DataContext = CheckAccount };
        win.Closed += (_, _) => _checkWindow = null;
        _checkWindow = win;
        WindowHost.Show(win);
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var dlg = new ImportAccountsWindow();
        if (await WindowHost.ShowDialogAsync(dlg) != true) return;

        var logins = SplitLines(dlg.Logins);
        var proxies = SplitLines(dlg.ProxyKeys);

        if (logins.Count == 0 && proxies.Count == 0)
        {
            await Dialogs.InfoAsync("Chưa nhập gì.", "Import");
            return;
        }

        // CHỈ nhập proxy → dàn đều (xoay vòng) cho các tài khoản hiện có: acc1-proxy1, acc2-proxy2,
        // … accX-proxy(X mod N).
        if (logins.Count == 0)
        {
            var accs = AccountStore.Shared.Accounts.ToList();
            if (accs.Count == 0)
            {
                await Dialogs.InfoAsync("Chưa có tài khoản nào để gán proxy. Hãy nhập tài khoản trước.",
                    "Import proxy");
                return;
            }
            for (var i = 0; i < accs.Count; i++)
                AssignProxy(accs[i], proxies[i % proxies.Count]);
            SaveStore(
                $"Đã gán {proxies.Count} proxy (xoay vòng) cho {accs.Count} tài khoản.",
                $"Không lưu được gán proxy cho {accs.Count} tài khoản.");
            return;
        }

        // Có tài khoản → tạo mới; nếu có proxy thì gán xoay vòng theo từng tài khoản.
        var added = 0;
        for (var i = 0; i < logins.Count; i++)
        {
            var model = new ShopeeAccount { ShopeeAccountLogin = logins[i] };
            if (proxies.Count > 0) AssignProxy(model, proxies[i % proxies.Count]);
            if (!AccountStore.Shared.Add(model))
            {
                Status = $"Import dừng lại: không lưu được tài khoản thứ {i + 1}.";
                return;
            }
            added++;
        }
        Selected = Items.LastOrDefault();
        Status = $"Đã import {added} tài khoản ({proxies.Count} proxy).";
    }

    /// <summary>Gán proxy cho tài khoản: nếu là proxy trực tiếp (host:port / scheme://) thì đặt
    /// ManualProxy, ngược lại coi là kiotproxy key.</summary>
    private static void AssignProxy(ShopeeAccount a, string proxy)
    {
        if (Shopee.Core.Proxy.ProxyPool.IsDirectProxy(proxy)) { a.ManualProxy = proxy; a.KiotProxyKey = ""; }
        else { a.KiotProxyKey = proxy; a.ManualProxy = ""; }
    }


    /// <summary>Gọi khi cửa sổ app được kích hoạt. Đang chạy job thì không nạp đè.</summary>
    public void ReloadFromDbIfIdle(bool jobRunning)
    {
        if (jobRunning)
        {
            Status = "Kho có thể đã đổi, bấm Nạp lại sau khi dừng job.";
            return;
        }
        ReloadFromDb();
    }

    /// <summary>Nạp lại tài khoản và proxy từ file kho của Harvest (nút "Nạp lại").</summary>
    [RelayCommand]
    private void ReloadFromDb()
    {
        AccountStore.Shared.Reload();
        SharedProxyConfigStore.Shared.Reload();
        Reload();  // Rebuild Items
        RefreshSharedProxySummary();
        // Cập nhật banner ReadOnlyReason
        OnPropertyChanged(nameof(IsReadOnlyMode));
        OnPropertyChanged(nameof(IsFullEditMode));
        OnPropertyChanged(nameof(ReadOnlyReason));
        Status = $"Đã nạp lại: {AccountStore.Shared.Accounts.Count} tài khoản, {SharedProxyConfigStore.Shared.Count} proxy dùng chung.";
    }
    private static List<string> SplitLines(string text) => (text ?? "")
        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
}
