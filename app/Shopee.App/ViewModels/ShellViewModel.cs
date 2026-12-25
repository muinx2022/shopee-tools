using System.Windows.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Browser;
using Shopee.Core.Infrastructure;
using Shopee.Suite.Infrastructure;
using Shopee.Suite.Modules.Settings;
using Shopee.Suite.Services;
using Shopee.Marketing;
using Shopee.ProductMan.XemLane;
using Shopee.Upload;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;
using HarvestModule = Shopee.Workspace.HarvestModule;
using HarvestModuleOptions = Shopee.Workspace.HarvestModuleOptions;
using HarvestTabViewModel = Shopee.Workspace.ViewModels.HarvestTabViewModel;
using OrdersMainViewModel = XuLyDonShopee.App.ViewModels.MainViewModel;

namespace Shopee.Suite.ViewModels;

/// <summary>
/// ViewModel gốc của shell: dải RIBBON kiểu Word/Excel gồm 2 tab (Shopee · Cài đặt). Tab Shopee (module đơn
/// hàng) chỉ có khi module khởi tạo được; tab Cài đặt LUÔN có. Mọi module ViewModel được khởi tạo MỘT LẦN và
/// giữ sống suốt vòng đời app; mỗi tab NHỚ màn đang chọn riêng nên quay lại tab thấy đúng màn cũ. Toàn bộ nút
/// hành động trên ribbon chỉ bind command CÓ SẴN của các ViewModel — không thêm logic nghiệp vụ mới ở đây.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject
{
    /// <summary>Các tab trên dải ribbon (Shopee nếu module đơn hàng chạy được · Cài đặt).</summary>
    public ObservableCollection<RibbonTab> Tabs { get; } = new();

    /// <summary>Chữ gợi ý phím tắt ở cuối dải tab — theo SỐ TAB THẬT (2 tab; 1 nếu module đơn hàng không
    /// khởi tạo được) chứ không ghi cứng "1…2". Tabs dựng xong trong constructor và không đổi
    /// nữa nên đọc trực tiếp là đủ, không cần thông báo thay đổi.</summary>
    public string TabShortcutHint => Tabs.Count <= 1
        ? "Ctrl + 1 để chuyển tab"
        : $"Ctrl + 1…{Tabs.Count} để chuyển tab";

    [ObservableProperty] private RibbonTab? _selectedTab;

    /// <summary>Màn đang chọn RIÊNG cho từng tab (quay lại tab thấy đúng màn cũ).</summary>
    private readonly Dictionary<RibbonTab, object> _screenByTab = new();

    /// <summary>ViewModel màn đang hiển thị của tab đang chọn (nội dung ContentControl chính).</summary>
    public object? CurrentScreen => RawScreen is ProductManTabViewModel or HarvestTabViewModel ? null : RawScreen;

    private object? RawScreen =>
        SelectedTab is not null && _screenByTab.TryGetValue(SelectedTab, out var vm) ? vm : null;

    /// <summary>Tab Product Man đang chọn? View của nó được MainWindow giữ SỐNG suốt đời app (chuyển tab chỉ ẩn/hiện, không dựng lại) nên
    /// <see cref="CurrentScreen"/> trả null cho nó — không đi qua ContentControl/DataTemplate.</summary>
    public bool IsProductManActive => RawScreen is ProductManTabViewModel;

    /// <summary>Tab Harvest đang chọn? Cùng cách với Product Man: view giữ SỐNG suốt đời app (việc đang chạy không dừng khi đổi tab).</summary>
    public bool IsHarvestActive => RawScreen is HarvestTabViewModel;

    /// <summary>Module Harvest (tab "Harvest"). <see cref="HarvestModule.Init"/> gọi sau khi cửa sổ hiện (App.OnStartup).</summary>
    public HarvestModule Harvest { get; }

    private readonly System.Windows.Threading.DispatcherTimer? _updateNoticeTimer;

    /// <summary>Gỡ dòng "Cập nhật chờ" của Product Man / Harvest khi cổng cập nhật không còn chặn nữa. Gọi trên UI thread. Không đặt dòng mới (việc đó của <c>RemoteUpdateService</c> lúc thật sự hoãn).</summary>
    internal void RefreshUpdateNotices()
    {
        try
        {
            if (ProductMan.Tab.UpdateNotice is null && Harvest.Tab.UpdateNotice is null) return;
            if (UpdateGate.RemoteBlockReason() is not null) return;
            ProductMan.Tab.UpdateNotice = null;
            Harvest.Tab.UpdateNotice = null;
        }
        catch { /* soát lại là phụ */ }
    }

    /// <summary>Module Product Man (tab "Product Man"). <see cref="ProductManModule.Init"/> gọi sau khi cửa sổ hiện (App.OnStartup).</summary>
    public ProductManModule ProductMan { get; }

    /// <summary>Kho tài khoản &amp; shop theo tài khoản RIÊNG của Product Man (<c>&lt;Workspace&gt;\upload\pm-accounts.db</c>), độc lập Check Đơn.</summary>
    public PmAccountStore PmAccounts { get; }

    /// <summary>Kho tài khoản Subaccount &amp; lựa chọn chương trình RIÊNG của Marketing (<c>&lt;Workspace&gt;\marketing\marketing-accounts.db</c>), độc lập Check Đơn.</summary>
    public MarketingAccountStore MarketingAccounts { get; }

    /// <summary>Host cửa sổ list shop (làn Xem) của Product Man (chạy trên tài khoản riêng của Product Man). Đóng ở đường thoát app (<see cref="DongCuaSoXemKhiThoat"/>).</summary>
    public XemLaneHost? XemLane { get; private set; }

    /// <summary>Host tab Marketing (làn riêng cổng 47823, chạy cả ngày KM/Combo/Flash trên kho tài khoản riêng).</summary>
    public MarketingHost? MarketingHost { get; private set; }

    /// <summary>ViewModel tab Marketing.</summary>
    public MarketingViewModel? MarketingVm { get; private set; }

    /// <summary>Thoát app / dừng-êm trước khi cập nhật: huỷ lượt tự động + đóng Brave làn Xem + dọn bản chép tạm (Job Object là lưới cuối). Idempotent, không ném.</summary>
    public void DongCuaSoXemKhiThoat()
    {
        try { XemLane?.Dispose(); } catch { /* bỏ qua khi thoát */ }
    }

    /// <summary>Thoát app / dừng-êm trước khi cập nhật: huỷ lượt KM/Combo/Flash + đóng Brave làn Marketing + dọn timer. Idempotent, không ném.</summary>
    public void DongMarketingKhiThoat()
    {
        try { MarketingVm?.Dispose(); } catch { /* bỏ qua khi thoát */ }
        try { MarketingHost?.Dispose(); } catch { /* bỏ qua khi thoát */ }
    }

    /// <summary>Thoát app / dừng-êm trước khi cập nhật (async): huỷ lượt KM/Combo/Flash, chờ thoát sạch rồi dispose. Idempotent, không ném.</summary>
    public async Task DongMarketingKhiThoatAsync()
    {
        try { MarketingVm?.Dispose(); } catch { /* bỏ qua khi thoát */ }
        try
        {
            if (MarketingHost is { } h)
            {
                await h.DungVaChoThoatAsync().ConfigureAwait(false);
                h.Dispose();
            }
        }
        catch { /* bỏ qua khi thoát */ }
    }

    /// <summary>Nhóm ribbon "Tự động" của tab Product Man (null chỉ trong lúc constructor đang dựng).</summary>
    private AutoProductManRibbon? _autoRibbon;

    private RibbonTab? _productManTab;
    private RibbonTab? _marketingTab;

    /// <summary>PURE — lý do hoãn cập nhật từ xa theo thứ tự ưu tiên: Product Man dở việc → lượt tự động Product Man → Marketing đang chạy → Harvest đang lấy dữ liệu. Tất cả null = được cập nhật.</summary>
    internal static string? GopLyDoHoanCapNhat(string? productMan, string? tuDong, string? harvest, string? marketing = null)
        => productMan ?? tuDong ?? marketing ?? harvest;

    /// <summary>Nhóm "Tự động" của tab Product Man (cho test / soi).</summary>
    internal AutoProductManRibbon? AutoRibbon => _autoRibbon;

    /// <summary>Báo một câu của ribbon "Tự động" (lý do từ chối / lỗi): có Product Man (<paramref name="main"/>) ⇒ ghi vào ô log (tiền tố <c>[Tự động]</c>), KHÔNG hộp thoại; Product Man bị chặn / chưa khởi động (null) ⇒ <paramref name="hopThoai"/> để câu không biến mất.</summary>
    internal static void BaoCauTuDong(Shopee.Upload.MainViewModel? main, string cau, Action<string> hopThoai)
    {
        if (main is not null) main.GhiLogTuDong("[Tự động] " + cau);
        else hopThoai(cau);
    }

    partial void OnSelectedTabChanged(RibbonTab? value)
    {
        // Mở tab Product Man / Marketing ⇒ nạp lại danh sách tài khoản check đơn.
        if (value is not null && ReferenceEquals(value, _productManTab)) _autoRibbon?.LamMoiTaiKhoan();
        if (value is not null && ReferenceEquals(value, _marketingTab)) MarketingVm?.Reload();
        OnPropertyChanged(nameof(CurrentScreen));
        OnPropertyChanged(nameof(IsProductManActive));
        OnPropertyChanged(nameof(IsHarvestActive));
    }

    // ══════════ Footer trạng thái (cấp shell): đoạn Shopee ══════════
    /// <summary>Hiện đoạn Shopee của footer (module đơn hàng dựng được).</summary>
    public bool ShowShopeeStatus { get; }
    /// <summary>Counter đoạn Shopee = MainViewModel đơn hàng (Status*Text). null nếu module không dựng được.</summary>
    public OrdersMainViewModel? ShopeeStatusVm { get; }

    /// <summary>Phiên bản app cho đoạn cuối thanh trạng thái ("v1.2.3") — đọc từ assembly (nướng lúc build
    /// từ <c>version.txt</c>), KHÔNG ghi cứng.</summary>
    public string AppVersionText => $"v{AppInfo.Version}";

    /// <summary>Mức thu phóng giao diện cho thanh trạng thái ("Thu phóng 125%").</summary>
    public string ZoomText => $"Thu phóng {UiZoom.PercentText}";

    /// <summary>Chỉ hiện đoạn thu phóng khi KHÁC 100% — ở mức mặc định thì đoạn này chỉ tổ chật thanh.</summary>
    public bool ShowZoom => Math.Abs(UiZoom.Current - 1.0) > 1e-6;

    public ShellViewModel()
    {
        var settings = new SettingsViewModel();

        // Module đơn hàng (phase 1b): mở SQLite riêng qua OrdersModuleHost. Init hỏng → TryCreate null → suite
        // vẫn chạy, chỉ ẩn tab Shopee + section Đơn hàng trong Cài đặt.
        var ordersVm = OrdersModuleHost.TryCreate();
        ShopeeStatusVm = ordersVm;   // footer đoạn Shopee bind qua VM này (Status*Text đã tính ở ctor MainViewModel)
        ShowShopeeStatus = ordersVm is not null;   // module dựng được mới hiện đoạn Shopee (tránh đoạn rỗng)

        // Màn Cài đặt GỘP: 1 màn (Giao diện + Đơn hàng + Hiệu năng/Đồng bộ + Phiên bản). Section Đơn hàng ẩn khi ordersVm null.
        var unifiedSettings = new UnifiedSettingsViewModel(settings, ordersVm?.SettingsVm);

        // ══════════ DỪNG ÊM trước khi Velopack restart ══════════
        // Module đơn hàng: kill hết phiên Brave trước khi restart.
        UpdateService.PrepareShutdownAsync = async () =>
        {
            // Đóng cửa sổ xem + làn Marketing TRƯỚC khi chờ module check đơn dừng: StopAsync có thể mất vài giây, lượt đang chạy phải dừng ngay.
            DongCuaSoXemKhiThoat();
            await DongMarketingKhiThoatAsync();
            await OrdersModuleHost.StopAsync();
            await Task.Run(() => ProductMan!.Shutdown());   // dừng VideoServer, nhả mutex dữ liệu; Product Man chưa lưu thì Velopack không hỏi (như bản cũ)
            await Harvest!.ShutdownAsync();   // dừng runner Harvest + đẩy nốt outbox (chạy trên UI thread, có hạn)
        };
        // Lệnh update từ Hub → cùng đường dừng-êm + restart như nút tay.
        Shopee.Core.Coordination.HubUpdateHook.UpdateRequested =
            (hub, requestedAt) => RemoteUpdateService.Shared.OnCommand(hub, requestedAt);

        // ── Tab 3: Shopee (đơn hàng — 3 màn con LÊN ribbon; chỉ dựng khi module khởi tạo được) ──
        RibbonTab? ordersTab = null;
        if (ordersVm is not null)
        {
            var acc = ordersVm.AccountsVm;
            var oAccounts = new RibbonScreenItem("Tài khoản", AppIcons.People, ordersVm, 0, "Tài khoản shop");
            var oOrders = new RibbonScreenItem("Đơn hàng", AppIcons.Receipt, ordersVm, 1, "Theo dõi & xử lý đơn · in phiếu");
            var oStatistics = new RibbonScreenItem("Thống kê", AppIcons.Analytics, ordersVm, 2,
                "Tổng quan đơn · doanh thu ước tính · trạng thái · shop · vận chuyển");
            // (Bỏ nút "Proxy" khỏi ribbon Shopee theo yêu cầu — màn proxy index 2 không còn điều hướng tới từ ribbon.)

            // Nhóm "Hành động" + "Tùy chọn" CHỈ có nghĩa ở màn "Tài khoản" (thao tác trên danh sách tài khoản).
            // Giữ tham chiếu để bật/tắt CẢ NHÓM theo màn đang chọn (làm mờ, không ẩn) — xem đoạn nối bên dưới.
            var oActionGroup = new RibbonGroup("Hành động", new object[]
            {
                new RibbonActionItem("Chọn tất cả", "IconCheckAll", acc.SelectAllCommand,
                    "Chọn / bỏ chọn toàn bộ tài khoản đang hiển thị"),
                new RibbonActionItem("Chạy đã chọn", "IconPlay", acc.RunSelectedCommand,
                    "Mở + đăng nhập + tự lặp shop cho các tài khoản đang tick"),
                new RibbonActionItem("Dừng đã chọn", "IconStop", acc.StopSelectedCommand,
                    "Dừng toàn bộ việc đang làm của các tài khoản đang tick"),
                new RibbonActionItem("Dừng tất cả", "IconStop", acc.StopAllCommand,
                    "Dừng mọi phiên đang chạy (đóng hết Brave)"),
            });
            var oOptionGroup = new RibbonGroup("Tùy chọn", new object[]
            {
                new RibbonToggleItem("Xóa profile và tạo lại", acc, nameof(acc.XoaProfileTaoLai),
                    () => acc.XoaProfileTaoLai, v => acc.XoaProfileTaoLai = v,
                    "Phiên mở mới sẽ xóa hồ sơ trình duyệt của tài khoản rồi tạo lại — phải đăng nhập lại. Áp cho mọi phiên mở mới."),
            });

            ordersTab = new RibbonTab("Shopee", new List<RibbonGroup>
            {
                new RibbonGroup("Màn hình", new object[] { oAccounts, oOrders, oStatistics }),
                oActionGroup,
                oOptionGroup,
            });

            // Nối bật/tắt 2 nhóm với màn đang chọn: CHỈ màn "Tài khoản" (SelectedNavIndex==0) → bật; các màn
            // Đơn hàng/Thống kê → làm mờ CẢ NHÓM (disable, KHÔNG ẩn). Gate ở mức NHÓM để ở màn Tài
            // khoản các nút vẫn theo CanExecute riêng của command, không bị đè.
            var ordersMain = ordersVm; // capture non-null cho closure
            void SyncOrdersActionGroups()
            {
                var onAccounts = ordersMain.SelectedNavIndex == 0;
                oActionGroup.IsEnabled = onAccounts;
                oOptionGroup.IsEnabled = onAccounts;
            }
            SyncOrdersActionGroups();
            ordersMain.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ordersMain.SelectedNavIndex)) SyncOrdersActionGroups();
            };
        }

        // ── Tab: Product Man — ĐỘC LẬP hoàn toàn với Check Đơn: kho tài khoản + shop + hồ sơ Brave riêng (<Workspace>\upload\pm-accounts.db).
        // Có nút "Nhập từ Check Đơn" đọc một chiều (chỉ đọc) từ OrdersModuleHost nếu module đơn hàng có sẵn. ──
        var ordersServices = OrdersModuleHost.Services;
        Func<CheckDonImportSnapshot?>? checkDonImport = ordersServices is null
            ? null
            : () => new CheckDonImportSnapshot(
                ordersServices.Accounts.GetAll(),
                ordersServices.Results.GetShopsChiTiet(null));

        PmAccounts = new PmAccountStore(ProductManPaths.AccountsDb, checkDonImport);

        // ── Tab: Marketing — ĐỘC LẬP 100% với Check Đơn: kho SQLite + shop + hồ sơ Brave riêng (<Workspace>\marketing\marketing-accounts.db).
        // Tự động migrate 1 lần các Subaccount từ Check Đơn nếu kho mới tinh; có nút "Nhập Check Đơn" 1 chiều. ──
        var marketingDir = SuitePaths.WorkspaceModuleDir("marketing");
        Func<CheckDonMarketingSnapshot?>? checkDonMarketingSource = ordersServices is null
            ? null
            : () => new CheckDonMarketingSnapshot(
                ordersServices.Accounts.GetAll(),
                ordersServices.Results.GetShopsChiTiet(null),
                ordersServices.KmConfig.GetAll());
        MarketingAccounts = new MarketingAccountStore(
            Path.Combine(marketingDir, "marketing-accounts.db"),
            checkDonMarketingSource);

        BrowserProcessStarter.Start ??= (exe, args) =>
            BraveJobObject.Start(exe, BrowserProcessStarter.JoinArguments(args), startMinimized: false);
        try
        {
            BraveFleet.AddManagedRoot(Path.Combine(MarketingAccounts.BaseDir, "profiles"), chiQuetLucKhoiDong: true);
            if (ordersVm is null)
            {
                try { BraveFleet.StartupSweep(); } catch { /* best-effort */ }
                _ = Task.Run(() =>
                {
                    try { OrdersBridgeSession.DonBanChepTamCuaLan(LanCauNoi.Marketing); }
                    catch { /* best-effort */ }
                    for (var slot = 1; slot <= MarketingAccountStore.SoLuongSongSongToiDa; slot++)
                    {
                        try { OrdersBridgeSession.DonBanChepTamCuaLan(LanCauNoi.MarketingWorker(slot)); }
                        catch { /* best-effort */ }
                    }
                });
            }
        }
        catch { /* best-effort */ }

        bool TaiKhoanPmDangChayMarketing(long pmAccountId)
        {
            if (MarketingHost is not { NganMarketingDangDung: true }) return false;
            var pmEmail = PmAccounts.GetAccount(pmAccountId)?.Email?.Trim();
            if (string.IsNullOrEmpty(pmEmail)) return false;
            foreach (var mktId in MarketingHost.CacTaiKhoanDangChay)
            {
                var mktEmail = MarketingAccounts.AccountsRepo.GetById(mktId)?.Email?.Trim();
                if (!string.IsNullOrEmpty(mktEmail) && string.Equals(pmEmail, mktEmail, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        static XuLyDonShopee.Core.Services.HubExtensionConfig? LayCauHinhHubExtension()
        {
            var client = Shopee.Core.Coordination.CoordinationRuntime.Client;
            if (client is null) return null;
            var srv = Shopee.Core.Coordination.HubServerConfigStore.Shared.Current;
            var saved = Shopee.Core.Coordination.HubClientConfigStore.Shared.Current;
            return XuLyDonShopee.Core.Services.HubExtensionConfig.ChonTuCauHinhDangDung(
                client.BaseUrl, srv.Enabled, srv.Port, srv.ApiToken, saved.BaseUrl, saved.ApiToken);
        }

        XemLane = new XemLaneHost(new PmXemLaneServices(
            PmAccounts,
            taiKhoanDangChon: () => ProductMan?.Tab.Main?.SelectedPmAccount?.Id,
            layCauHinhHub: LayCauHinhHubExtension,
            thuMucNhatKy: SuitePaths.WorkspaceModuleDir("logs"),
            thuMucTrangThai: ProductManPaths.UploadDir,
            taiKhoanDangChayMarketing: TaiKhoanPmDangChayMarketing,
            layCauHinhUploadSp: LayCauHinhUploadSp,
            taoBoXuatAutoUpload: TaoBoXuatAutoUpload,
            layCauHinhProxyGanVideo: () =>
            {
                var store = Shopee.Core.Proxy.SharedProxyConfigStore.Shared;
                var cfg = store.Load();
                if (store.LoadError is { Length: > 0 } err)
                    throw new InvalidOperationException(err);
                return cfg;
            }));
        PmAccounts.Guard = XemLane;

        var mktSvc = new StandaloneMarketingServices(
            MarketingAccounts,
            taiKhoanDangBanBenProductMan: mktAccId =>
            {
                var pmEmail = XemLane?.EmailTaiKhoanDangDung?.Trim();
                if (string.IsNullOrEmpty(pmEmail)) return false;
                var mktEmail = MarketingAccounts.AccountsRepo.GetById(mktAccId)?.Email?.Trim();
                return !string.IsNullOrEmpty(mktEmail) && string.Equals(pmEmail, mktEmail, StringComparison.OrdinalIgnoreCase);
            },
            onCleanProgress: id => MarketingHost?.XoaTienDoTaiKhoan(id));
        MarketingHost = new MarketingHost(mktSvc);
        MarketingAccounts.Guard = MarketingHost;
        MarketingAccounts.AccountsChanged += () =>
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d is null || d.CheckAccess()) MarketingVm?.Reload();
            else d.BeginInvoke(() => MarketingVm?.Reload());
        };
        MarketingHost.TaiKhoanXong += mktAccId =>
        {
            var mktEmail = MarketingAccounts.AccountsRepo.GetById(mktAccId)?.Email?.Trim();
            if (string.IsNullOrEmpty(mktEmail)) return;
            foreach (var pmAcc in PmAccounts.ListAccounts())
            {
                if (string.Equals(pmAcc.Email.Trim(), mktEmail, StringComparison.OrdinalIgnoreCase))
                    XemLane?.KhiMarketingXongTaiKhoan(pmAcc.Id);
            }
        };
        MarketingVm = new MarketingViewModel(mktSvc, MarketingHost);
        IMoCuaSoXem? moCuaSoXem = XemLane;
        ProductMan = new ProductManModule(new ProductManModuleOptions
        {
            MoCuaSoXem = moCuaSoXem,
            PmAccounts = PmAccounts,
        });
        // Cập nhật app: Hub/tự động đẩy mà Product Man còn chưa lưu / đang xuất → HOÃN (không mất việc); người dùng bấm tay → hỏi lưu như lúc đóng app.
        // + Marketing đang chạy KM/Combo/Flash + Harvest đang lấy dữ liệu.
        UpdateGate.RemoteBlocker = () => GopLyDoHoanCapNhat(
            ProductMan.UpdateBlockReason,
            _autoRibbon is { } ar ? AutoProductManRibbon.LyDoHoanCapNhat(ar.DangChay || ar.XoaTuDongDangChay || ar.HostDangGiuCho) : null,
            Harvest!.UpdateBlockReason,
            MarketingHost?.DangBanChay == true ? "Marketing đang chạy chương trình (KM / Combo / Flash Sale)." : null);
        UpdateGate.UserConfirm = () => ProductMan.ConfirmUpdate() && Harvest!.ConfirmUpdate();
        UpdateGate.DeferChanged += reason => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var harvest = reason is not null && reason.StartsWith("Scrape Data", StringComparison.Ordinal);
            ProductMan.Tab.UpdateNotice = harvest ? null : reason;
            Harvest!.Tab.UpdateNotice = harvest ? reason : null;
        });
        // Hub đổi cấu hình / kết nối lại (Cài đặt → Kết nối) → máy chủ video của Product Man chưa chạy thì dựng lại luôn + tính lại dòng báo Hub + soát lại dòng "Cập nhật chờ".
        Shopee.Core.Coordination.CoordinationRuntime.Reconnected += () =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { ProductMan.OnHubChanged(); RefreshUpdateNotices(); });
        // Dòng "Cập nhật chờ: …" chỉ được đặt khi lệnh Hub bị hoãn; hết việc dở (đã lưu / xuất xong) thì phải tự tắt — Hub chỉ đẩy lại lệnh ~12 giây một lần nên không dựa vào đó.
        _updateNoticeTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _updateNoticeTimer.Tick += (_, _) => RefreshUpdateNotices();
        _updateNoticeTimer.Start();
        // ── Tab: Harvest (GĐ4) — LUÔN có. Chạy chung tiến trình, ĐỘC LẬP với check đơn + Product Man: tab/cài đặt/dữ liệu/Brave riêng; chỉ dùng chung khung shell + Hub client. ──
        RibbonTab? settingsTabRef = null;
        Harvest = new HarvestModule(new HarvestModuleOptions
        {
            OpenAppSettings = () => { if (settingsTabRef is not null) SelectedTab = settingsTabRef; },
            OpenProxySettings = () =>
            {
                if (settingsTabRef is not null)
                {
                    unifiedSettings.Proxy.ChonTabProxy = true;
                    SelectedTab = settingsTabRef;
                }
            },
        });
        var hvScreen = new RibbonScreenItem("Scrape Data", AppIcons.CloudDownload, Harvest.Tab, toolTip: "Lấy dữ liệu SP Shopee từ file Excel danh sách link · lưu lên Hub");
        var harvestTab = new RibbonTab("Scrape Data", new List<RibbonGroup>
        {
            new RibbonGroup("Màn hình", new object[] { hvScreen }),
        });
        var pmScreen = new RibbonScreenItem("Product Man", AppIcons.Inventory, ProductMan.Tab, toolTip: "Xuất Excel đăng hàng loạt · đồng bộ SP với Shopee · danh sách shop");
        // Nhóm "Tự động": ô chọn tài khoản Product Man + Mở list shop / Đồng bộ / Xoá bản nháp / Dừng / Đóng list shop / Reset vòng. Upload nhiều shop và Gắn video nằm trên các màn riêng của Product Man.
        _autoRibbon = new AutoProductManRibbon(
            (IAutoProductMan?)moCuaSoXem ?? DisabledMoShopClient.Instance,
            xacNhan: AutoProductManRibbon.HoiXacNhanPhaHuy,
            kiemTruoc: job => job switch
            {
                AutoJob.Video => KiemSanSangGanVideo(ProductMan.VideoReady),
                AutoJob.UploadProducts => KiemSanSangUploadSp(LayCauHinhUploadSp()),
                _ => null,
            },
            thongBao: cau => BaoCauTuDong(ProductMan.Tab.Main, cau, c => Dialogs.Notify(c, "Tự động Product Man", DialogIcon.Warning)),   // vào ô log Product Man; Product Man chưa chạy (Main null) ⇒ hộp thoại như cũ
            veUi: viec => { var d = System.Windows.Application.Current?.Dispatcher; if (d is null || d.CheckAccess()) viec(); else d.BeginInvoke(viec); });
        // Trạng thái của làn Xem (đăng nhập / chờ mã / từng shop) hiện ở ô "Trạng thái" của nhóm "Tự động" (Product Man): host phát từ luồng bất kỳ ⇒ về UI thread.
        if (XemLane is { } xemLane)
            xemLane.TrangThaiDoi += cau => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _autoRibbon?.NhanTrangThaiLanXem(cau));
        // Danh sách tài khoản RIÊNG của Product Man đổi (thêm / sửa / xoá / nhập từ Check Đơn) ⇒ làm mới ô chọn trên ribbon Product Man ngay.
        PmAccounts.AccountsChanged += () =>
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d is null || d.CheckAccess()) _autoRibbon?.LamMoiTaiKhoan();
            else d.BeginInvoke(() => _autoRibbon?.LamMoiTaiKhoan());
        };
        var productManTab = new RibbonTab("Product Man", new List<RibbonGroup>
        {
            new RibbonGroup("Màn hình", new object[] { pmScreen }),
            _autoRibbon.Group,
        });
        _productManTab = productManTab;

        // ── Tab: Marketing (KM của Shop · Combo · Flash Sale — làn riêng cổng 47823, LUÔN độc lập Check Đơn) ──
        var mktScreen = new RibbonScreenItem("Marketing", AppIcons.Campaign, MarketingVm,
            toolTip: "KM của Shop · Combo Khuyến Mãi · Flash Sale (làn riêng chạy cả ngày, độc lập check đơn)");
        var mktStatus = new RibbonTextItem("Trạng thái", "Trạng thái làn Marketing (KM / Combo / Flash Sale)")
        {
            Text = "Sẵn sàng (tự động cả ngày)",
        };
        MarketingHost.TrangThaiDoi += cau =>
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d is null || d.CheckAccess()) mktStatus.Text = cau;
            else d.BeginInvoke(() => mktStatus.Text = cau);
        };
        var marketingTab = new RibbonTab("Marketing", new List<RibbonGroup>
        {
            new RibbonGroup("Màn hình", new object[] { mktScreen }),
            TaoNhomTaiKhoanMarketing(
                MarketingVm.ChonTatCaCommand,
                MarketingVm.ChayCacTaiKhoanDaChonCommand,
                MarketingVm.ThemTaiKhoanCommand,
                MarketingVm.SuaTaiKhoanCommand,
                MarketingVm.XoaTaiKhoanCommand),
            TaoNhomMarketing(MarketingVm.MoFormKmCommand, MarketingVm.DungCommand, MarketingVm.DongCuaSoCommand, mktStatus),
        });
        _marketingTab = marketingTab;

        // ── Tab 2: Cài đặt (gộp 2 màn cài đặt) — LUÔN có ──
        var setScreen = new RibbonScreenItem("Cài đặt", AppIcons.Settings, unifiedSettings,
            toolTip: "Giao diện · cấu hình Shopee Suite + Đơn hàng");
        // Nút cập nhật DUY NHẤT: nhãn đổi theo trạng thái ("Kiểm tra cập nhật" ⇄ "Cập nhật") — người dùng chốt
        // 08/08/2026, hai nút trong tab "Phiên bản & cập nhật" đã bỏ. RibbonActionItem nay phát INPC nên chỉ
        // cần gán lại Title/ToolTip là ribbon tự vẽ lại.
        var nutCapNhat = new RibbonActionItem(
            SettingsViewModel.NhanNutCapNhat(settings.UpdateReady), "IconUpgrade",
            settings.KiemTraHoacCapNhatCommand,
            SettingsViewModel.TipNutCapNhat(settings.UpdateReady));

        void DongBoNutCapNhat()
        {
            nutCapNhat.Title = SettingsViewModel.NhanNutCapNhat(settings.UpdateReady);
            nutCapNhat.ToolTip = SettingsViewModel.TipNutCapNhat(settings.UpdateReady);
        }
        // KHÔNG rò event: cả SettingsViewModel lẫn ShellViewModel đều sống suốt vòng đời app (xem chú thích
        // trong SettingsViewModel constructor). OnUpdateChanged bơm qua UiThread.Post nên PropertyChanged bắn
        // trên UI thread ⇒ gán Title an toàn cho binding.
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.UpdateReady)) DongBoNutCapNhat();
        };

        var settingsTab = new RibbonTab("Cài đặt", new List<RibbonGroup>
        {
            new RibbonGroup("Màn hình", new object[] { setScreen }),
            new RibbonGroup("Hành động", new object[] { nutCapNhat }),
        });

        // Thứ tự tab: Shopee → Product Man → Marketing → Scrape Data → Cài đặt (chỉ Shopee phụ thuộc module đơn hàng).
        settingsTabRef = settingsTab;
        if (ordersTab is not null) Tabs.Add(ordersTab);
        Tabs.Add(productManTab);
        Tabs.Add(marketingTab);
        Tabs.Add(harvestTab);
        Tabs.Add(settingsTab);

        // Ráp lệnh điều hướng + trạng thái active cho mọi nút màn (post-wire vì cần tham chiếu tab đã dựng xong).
        foreach (var tab in Tabs)
            foreach (var scr in tab.Groups.SelectMany(g => g.Items).OfType<RibbonScreenItem>())
            {
                scr.OwnerTab = tab;
                var s = scr;
                s.ActivateCommand = new RelayCommand(() => ActivateScreen(s));
            }

        // Mặc định mỗi tab mở màn ĐẦU TIÊN (được nhớ riêng cho từng tab).
        foreach (var tab in Tabs)
        {
            var first = tab.Groups.SelectMany(g => g.Items).OfType<RibbonScreenItem>().FirstOrDefault();
            if (first is not null) { _screenByTab[tab] = first.ScreenVm; first.IsActive = true; }
        }

        // Mặc định mở tab Shopee → (Cài đặt nếu module đơn hàng không dựng được). Không bao giờ null.
        SelectedTab = ordersTab ?? settingsTab;

        // Thu phóng đổi (Ctrl +/−/0 hoặc ô trong Cài đặt) → vẽ lại đoạn thu phóng ở thanh trạng thái.
        // Shell sống suốt vòng đời app nên không cần gỡ handler.
        UiZoom.Changed += () =>
        {
            OnPropertyChanged(nameof(ZoomText));
            OnPropertyChanged(nameof(ShowZoom));
        };
    }

    /// <summary>Chuyển màn đang hiển thị cho tab chứa nút. Với module đơn hàng: set SelectedNavIndex để giữ
    /// hành vi Reload() từng màn con như switch cũ; các màn khác (Cài đặt): đổi thẳng ScreenVm. Tô active đúng nút.</summary>
    private void ActivateScreen(RibbonScreenItem item)
    {
        var tab = item.OwnerTab;
        if (tab is null) return;

        if (item.NavIndex >= 0 && item.ScreenVm is OrdersMainViewModel orders)
            orders.SelectedNavIndex = item.NavIndex;   // Reload() + đổi CurrentViewModel bên trong MainView

        _screenByTab[tab] = item.ScreenVm;
        foreach (var s in tab.Groups.SelectMany(g => g.Items).OfType<RibbonScreenItem>())
            s.IsActive = ReferenceEquals(s, item);

        if (ReferenceEquals(tab, SelectedTab)) OnPropertyChanged(nameof(CurrentScreen));
    }

    /// <summary>Ctrl+1…5 (Shopee, Product Man, Marketing, Scrape Data, Cài đặt): chọn tab theo chỉ số (0-based). Chỉ số ngoài tập tab hiện có → bỏ qua.</summary>
    [RelayCommand]
    private void SelectTabAt(string? index)
    {
        if (!int.TryParse(index, out var i) || i < 0 || i >= Tabs.Count) return;
        SelectedTab = Tabs[i];
    }

    /// <summary>PURE — điều kiện của "Gắn video" tự động: Product Man phải đã khởi động xong và máy chủ video 127.0.0.1:17890 đang chạy (extension gọi máy chủ này). Trả câu lý do hoặc null (sẵn sàng).</summary>
    internal static string? KiemSanSangGanVideo(bool productManVideoSanSang)
        => productManVideoSanSang ? null
            : "Product Man chưa sẵn sàng: máy chủ video (127.0.0.1:17890) chưa chạy. Mở tab Product Man, đợi nó khởi động xong (hoặc kiểm tra cổng bị chiếm ở thanh trạng thái Product Man) rồi bấm lại \"Gắn video\".";

    /// <summary>PURE — điều kiện của "Upload sản phẩm" tự động: thư mục ghi file xuất của Product Man đã cấu hình, tồn tại và có ít nhất một file <c>.xlsx</c>.</summary>
    internal static string? KiemSanSangUploadSp(UploadCatalog? catalog)
        => UploadFileResolver.CheckReady(catalog?.ExportDirectory);

    /// <summary>Tạo bộ xuất / ghép Excel của Product Man cho lượt Auto Upload (chụp cấu hình trên UI thread).</summary>
    private IAutoUploadRunner? TaoBoXuatAutoUpload(AutoUploadPlan plan)
    {
        try
        {
            if (ProductMan?.Tab.Main is not { } main) return null;
            var disp = System.Windows.Application.Current?.Dispatcher;
            if (disp is null || disp.CheckAccess()) return main.CreateAutoUploadRunner(plan);
            return disp.Invoke(() => main.CreateAutoUploadRunner(plan));
        }
        catch { return null; }
    }

    /// <summary>Chụp cấu hình xuất của Product Man (thư mục xuất + danh sách shop kèm nhãn / sheet / shop_id). Ưu tiên form đang mở trên UI; chưa mở thì đọc trực tiếp file <c>seller-accounts.json</c>.</summary>
    private UploadCatalog? LayCauHinhUploadSp()
    {
        try
        {
            if (ProductMan?.Tab.Main is { } main)
            {
                var disp = System.Windows.Application.Current?.Dispatcher;
                if (disp is null || disp.CheckAccess()) return main.GetUploadCatalog();
                return disp.Invoke(() => main.GetUploadCatalog());
            }
            var data = new Shopee.Core.MassUpload.Seller.SellerAccountStore().Load();
            var dir = data.Settings.ExportDirectory?.Trim() ?? string.Empty;
            var shops = data.Accounts.Select(a => new UploadShopDescriptor(
                a.Id,
                a.Label?.Trim() ?? string.Empty,
                string.IsNullOrWhiteSpace(a.Source.Sheet) ? null : a.Source.Sheet.Trim(),
                string.IsNullOrWhiteSpace(a.ShopeeLogin) ? null : a.ShopeeLogin.Trim(),
                a.ShopeeShopId)).ToList();
            return new UploadCatalog(dir, shops);
        }
        catch { return null; }
    }

    /// <summary>
    /// Dựng nhóm ribbon "Tài khoản" của tab Marketing: Chọn tất cả · Chạy · Thêm · Sửa · Xóa.
    /// </summary>
    internal static RibbonGroup TaoNhomTaiKhoanMarketing(
        ICommand chonTatCa, ICommand chay, ICommand them, ICommand sua, ICommand xoa)
    {
        return new RibbonGroup("Tài khoản", new object[]
        {
            new RibbonActionItem("Chọn tất cả", "IconCheckAll", chonTatCa,
                "Chọn / bỏ chọn toàn bộ Subaccount Marketing đang hiển thị"),
            new RibbonActionItem("Chạy", "IconPlay", chay,
                "Chạy lần lượt các Subaccount đang tick theo cấu hình KM / Combo / Flash Sale riêng của từng tài khoản"),
            new RibbonActionItem("Thêm", "IconAdd", them,
                "Thêm Subaccount Marketing mới"),
            new RibbonActionItem("Sửa", "IconEdit", sua,
                "Sửa thông tin Subaccount Marketing đang chọn"),
            new RibbonActionItem("Xóa", "IconDelete", xoa,
                "Xóa Subaccount Marketing đang chọn"),
        });
    }

    /// <summary>
    /// Dựng nhóm ribbon "Khuyến mãi" của tab Marketing: KM của Shop · Dừng · Đóng cửa sổ · Trạng thái.
    /// Tách thành factory <c>internal static</c> để TEST được mà không phải khởi động cả suite.
    /// </summary>
    internal static RibbonGroup TaoNhomMarketing(
        ICommand moFormKm, ICommand dung, ICommand dongCuaSo, RibbonTextItem? trangThai = null)
    {
        var items = new List<object>
        {
            new RibbonActionItem("KM của Shop", "IconAdd", moFormKm,
                "Cấu hình và chạy KM của Shop / Combo Khuyến Mãi / Flash Sale cho tài khoản đang chọn"),
            new RibbonActionItem("Dừng", "IconStop", dung,
                "Dừng lượt KM / Combo / Flash Sale đang chạy trên làn Marketing"),
            new RibbonActionItem("Đóng cửa sổ", "IconClose", dongCuaSo,
                "Đóng cửa sổ Brave của làn Marketing (nếu đang mở)"),
        };
        if (trangThai is not null) items.Add(trangThai);
        return new RibbonGroup("Khuyến mãi", items);
    }
}
