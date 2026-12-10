using System.Windows;
using System.Windows.Threading;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.MassUpload.Video;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>Tuỳ chọn dựng <see cref="ProductManModule"/>. Mặc định = chạy thật trong Suite; test ghi đè từng phần.</summary>
public sealed class ProductManModuleOptions
{
    /// <summary>Cửa sổ Xem của check đơn (Mở shop + mở trang SP). null = không có (nút Mở shop báo "check đơn chưa chạy", link SP mở trình duyệt mặc định).</summary>
    public IMoCuaSoXem? MoCuaSoXem { get; init; }

    /// <summary>Tên mutex dữ liệu. Mặc định <see cref="UploadSingleInstance.DefaultMutexName"/> = cùng mutex exe ShopeeUpload.exe cũ trên cùng kho dữ liệu.</summary>
    public Func<string>? MutexName { get; init; }

    /// <summary>File cấu hình cổng máy chủ video. Mặc định <see cref="ProductManPaths.VideoServerFile"/>.</summary>
    public string? VideoServerSettingsPath { get; init; }

    /// <summary>Token Hub cho máy chủ video. Mặc định token của <see cref="CoordinationRuntime"/> (Hub chung của app).</summary>
    public Func<string?>? ApiToken { get; init; }

    /// <summary>Hub client. Mặc định <see cref="CoordinationRuntime.Client"/> (đọc tươi mỗi lần — Reconnect đổi giữa chừng vẫn đúng).</summary>
    public Func<HubClient?>? Hub { get; init; }

    /// <summary>Cấu hình Hub hiện hành của app (để so với Hub cũ). Mặc định <see cref="HubClientConfigStore.Shared"/>.</summary>
    public Func<HubClientConfig>? CurrentHubConfig { get; init; }

    /// <summary>File Hub cũ để so. Mặc định <see cref="ProductManPaths.OldHubConfigFile"/>.</summary>
    public string? OldHubConfigPath { get; init; }

    /// <summary>false = không mở máy chủ video (test không muốn đụng cổng).</summary>
    public bool StartVideoServer { get; init; } = true;

    /// <summary>false = không chạy nhịp nền 5 phút (test).</summary>
    public bool StartBackgroundSync { get; init; } = true;

    /// <summary>Cửa sổ chủ cho hộp thoại (mặc định cửa sổ chính của app).</summary>
    public Func<Window?>? Owner { get; init; }
}

/// <summary>
/// Product Man chạy như một module của Suite (thay <c>App.xaml.cs</c> của exe cũ). Shell gọi <see cref="Init"/> sau khi cửa sổ chính hiện (rẻ: mutex + dựng
/// ViewModel + máy chủ video), <see cref="ConfirmClose"/> lúc đóng cửa sổ, <see cref="Shutdown"/> lúc thoát. Mọi lỗi nuốt lại thành thông báo ở tab —
/// KHÔNG bao giờ ném ra làm sập Suite.
/// <list type="bullet">
/// <item>Mutex <c>Global\ShopeeUpload-{hash kho dữ liệu}</c> = mutex của exe cũ → app cũ và tab này không chạy cùng lúc trên cùng dữ liệu. Bị giữ thì tab báo + "Thử lại".</item>
/// <item>Hub = Hub chung của app (<see cref="CoordinationRuntime"/>); module KHÔNG đặt <c>ClientOnly</c>/<c>ClientStore</c>, không ghi file Hub nào.</item>
/// <item>VideoServer 127.0.0.1:17890 chạy suốt đời app (extension seller-sync trong cửa sổ Xem gọi). Cổng bị chiếm → thông báo ở tab, không sập.</item>
/// </list>
/// </summary>
public sealed class ProductManModule
{
    private readonly ProductManModuleOptions _o;
    private readonly Dispatcher _dispatcher;
    private Mutex? _mutex;
    private ExportService? _export;
    private VideoServer? _videoServer;
    private DispatcherTimer? _syncTimer;
    private bool _shutdown;

    public ProductManModule(ProductManModuleOptions? options = null)
    {
        _o = options ?? new ProductManModuleOptions();
        _dispatcher = Dispatcher.CurrentDispatcher;
        Tab = new ProductManTabViewModel(Retry, RestartVideoServer);
    }

    /// <summary>ViewModel của tab (dựng ngay, <see cref="ProductManTabViewModel.Main"/> điền sau <see cref="Init"/>).</summary>
    public ProductManTabViewModel Tab { get; }

    /// <summary>Đã giữ mutex dữ liệu (đang chạy thật).</summary>
    public bool IsRunning => _mutex is not null && Tab.Main is not null;

    /// <summary>Máy chủ video đang nghe? (test)</summary>
    internal bool VideoServerRunning => _videoServer is not null;

    /// <summary>Khởi động (gọi trên luồng UI, idempotent). Không ném.</summary>
    public void Init()
    {
        if (_shutdown || _mutex is not null) return;
        try
        {
            var name = (_o.MutexName ?? UploadSingleInstance.DefaultMutexName)();
            _mutex = UploadSingleInstance.TryAcquire(name);
            if (_mutex is null)
            {
                Tab.BlockedMessage = "Product Man đang mở ở app cũ — tắt app cũ rồi bấm Thử lại.";
                return;
            }
            Tab.BlockedMessage = null;
            StartCore();
        }
        catch (Exception ex)
        {
            try { _mutex?.Dispose(); } catch { /* bỏ qua */ }
            _mutex = null;
            Tab.Main = null;
            Tab.BlockedMessage = $"Không khởi động được Product Man: {ex.Message}";
        }
    }

    private void Retry()
    {
        if (_shutdown) return;
        Init();
    }

    private void StartCore()
    {
        Action<string> log = msg => { try { _dispatcher.BeginInvoke(() => Tab.Main?.Log(msg)); } catch { /* đang thoát */ } };
        var store = new SellerAccountStore(log: log);
        var export = new ExportService(log: log, hub: _o.Hub);
        _export = export;
        var xem = _o.MoCuaSoXem;
        var vm = new MainViewModel(
            store,
            ui: action => _dispatcher.BeginInvoke(action),
            confirm: message => MessageBox.Show(message, "Shopee Product Man", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
            export: export,
            showBrowserFeatures: false,
            shopeeShops: new ShopeeShopsService(_o.Hub, xem, log),
            uiState: new UploadUiState(UploadUiState.DefaultPath()),
            moShop: xem ?? (IMoShopClient)DisabledMoShopClient.Instance,
            autoThemShopCheckDon: true,
            typedConfirm: (question, count) => TypedCountDialog.Ask(question, count, Owner()),
            mergeConfirm: (question, moi, conLai) => MergeDeleteDialog.Ask(question, moi, conLai, Owner()));
        Tab.Main = vm;

        var notice = HubMismatchNotice(
            File.Exists(_o.OldHubConfigPath ?? ProductManPaths.OldHubConfigFile) ? new HubClientConfigStore(_o.OldHubConfigPath ?? ProductManPaths.OldHubConfigFile).Current : null,
            (_o.CurrentHubConfig ?? (() => HubClientConfigStore.Shared.Current))());
        if (notice is not null)
        {
            Tab.HubNotice = notice;
            vm.Log(notice);
        }

        if (_o.StartBackgroundSync) StartBackgroundSync();
        if (_o.StartVideoServer) StartVideoServer();
    }

    private Window? Owner() => _o.Owner is { } f ? f() : Application.Current?.MainWindow;

    /// <summary>Một dòng báo khi <c>harvest\hub-client.json</c> CŨ (Hub của app Harvest/Product Man cũ) trỏ URL khác Hub của app; null = giống nhau / không có file / một bên chưa bật.
    /// Chỉ báo — không file nào bị ghi đè.</summary>
    public static string? HubMismatchNotice(HubClientConfig? old, HubClientConfig current)
    {
        if (old is null || !old.IsConfigured || !current.IsConfigured) return null;
        static string Norm(string u) => u.Trim().TrimEnd('/').ToLowerInvariant();
        if (Norm(old.BaseUrl) == Norm(current.BaseUrl)) return null;
        return $"Hub cũ của Product Man ({old.BaseUrl.Trim()}) khác Hub của app ({current.BaseUrl.Trim()}) — app dùng Hub của app; không sửa file nào.";
    }

    // ───────────────────────── máy chủ video ─────────────────────────

    /// <summary>Mở (hoặc mở lại) máy chủ video. Không ném: chưa có Hub / cổng bị chiếm (app cũ đang chạy) → thông báo ở tab + dòng trạng thái màn Đồng bộ.</summary>
    private void StartVideoServer()
    {
        VideoServerStatus status;
        try
        {
            var (port, warning) = VideoServerSettings.Load(_o.VideoServerSettingsPath ?? ProductManPaths.VideoServerFile);
            Action<string> log = msg => { try { _dispatcher.BeginInvoke(() => Tab.Main?.Log(msg)); } catch { /* đang thoát */ } };
            if (warning is not null) log(warning);
            var hub = _o.Hub ?? (() => CoordinationRuntime.Client);
            var token = _o.ApiToken ?? (() => CoordinationRuntime.HarvestHubAccess()?.ApiToken);
            // Máy xuất không có ổ video của máy cào: SP không có bản cục bộ thì lấy video từ Hub (kho đệm riêng upload\video-cache).
            var media = new LocalMediaSettingsStore(ProductManPaths.LocalMediaFile);   // shared\local-media.json CŨ (Workspace), chung với Harvest
            var service = new VideoService(_export!.Store, () => media.Load(),
                (ids, ct) => FetchFromHubAsync(hub, ids, ct), log,
                hubVideos: new HubVideoSource(hub), hubSkuLookup: (skus, ct) => LookupSkusOnHubAsync(hub, skus, ct));
            _ = Task.Run(() => { try { service.CleanCache(); } catch { /* dọn kho đệm là việc phụ */ } });
            (_videoServer, status) = VideoServerStarter.TryStart(service, token, port,
                $"chưa cấu hình Hub nên không mở — cấu hình Hub ở Cài đặt của app rồi bấm \"Thử lại máy chủ video\" (file {HubClientConfigStore.Shared.FilePath}).", log);
        }
        catch (Exception ex)
        {
            status = VideoServerStatus.Failed(VideoServer.DefaultPort, ex.Message);
        }
        Tab.Main?.SetVideoServerStatus(status);
        Tab.VideoNotice = status.IsRunning ? null : status.Text;
    }

    /// <summary>Nút "Thử lại máy chủ video" của tab: dừng bản cũ (nếu có) rồi mở lại.</summary>
    public void RestartVideoServer()
    {
        if (_shutdown || _export is null || !_o.StartVideoServer) return;
        try { _videoServer?.Dispose(); } catch { /* bỏ qua */ }
        _videoServer = null;
        StartVideoServer();
    }

    private static async Task<IReadOnlyList<HarvestedItemData>> FetchFromHubAsync(Func<HubClient?> hub, IReadOnlyList<long> itemIds, CancellationToken ct) =>
        hub() is { } h ? await h.GetHarvestedByItemsAsync(itemIds, ct) : throw new InvalidOperationException("Chưa nối Hub.");

    /// <summary>Gắn video: SKU trượt sổ đã xuất cục bộ thì tra Product Man trên Hub (mọi shop).</summary>
    private static async Task<IReadOnlyList<ProductSkuRow>> LookupSkusOnHubAsync(Func<HubClient?> hub, IReadOnlyList<string> skus, CancellationToken ct) =>
        hub() is { } h ? await h.FindProductsBySkusAsync(skus, ct) : throw new InvalidOperationException("Chưa nối Hub.");

    // ───────────────────────── nhịp nền ─────────────────────────

    /// <summary>Mỗi 5 phút: thử đọc lại danh sách shop Hub nếu lần trước lỗi, và tự thêm shop mới của app check đơn.</summary>
    private void StartBackgroundSync()
    {
        _syncTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = MainViewModel.ChuKyDongBoNen };
        _syncTimer.Tick += async (_, _) =>
        {
            try { if (Tab.Main is { } vm) await vm.TickDongBoNenAsync(); }
            catch { /* nhịp nền: lỗi để lượt sau */ }
        };
        _syncTimer.Start();
    }

    // ───────────────────────── thoát ─────────────────────────

    /// <summary>Gọi lúc đóng cửa sổ chính Suite: có thay đổi chưa lưu thì hỏi như exe cũ. false = huỷ đóng.</summary>
    public bool ConfirmClose(Window? owner = null)
    {
        if (Tab.Main is not { } vm) return true;
        var parent = owner ?? Owner();
        return ExitGuard.MayClose(vm.IsDirty,
            ask: () =>
            {
                var answer = MessageBox.Show(parent ?? Application.Current.MainWindow, "Product Man: có thay đổi chưa lưu. Lưu trước khi thoát?", "Shopee Product Man",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                return answer switch { MessageBoxResult.Yes => ExitAnswer.Yes, MessageBoxResult.No => ExitAnswer.No, _ => ExitAnswer.Cancel };
            },
            trySave: vm.TrySave,
            saveFailed: () => MessageBox.Show(parent ?? Application.Current.MainWindow, "Product Man: chưa lưu được — còn lỗi (xem khung đỏ ở tab Product Man). Sửa rồi thoát lại.",
                "Shopee Product Man", MessageBoxButton.OK, MessageBoxImage.Warning));
    }

    /// <summary>Thoát: dừng nhịp nền + máy chủ video, huỷ việc đang chạy của VM (đợi tối đa <paramref name="wait"/>), nhả mutex. Idempotent, không ném.</summary>
    public void Shutdown(TimeSpan? wait = null)
    {
        if (_shutdown) return;
        _shutdown = true;
        try { _syncTimer?.Stop(); } catch { /* đang thoát */ }
        _syncTimer = null;
        try { _videoServer?.Dispose(); } catch { /* đang thoát */ }
        _videoServer = null;
        try
        {
            if (Tab.Main is { } vm)
                Task.Run(vm.ShutdownAsync).Wait(wait ?? TimeSpan.FromSeconds(8));   // chạy ngoài luồng UI: ShutdownAsync có await có thể muốn về dispatcher
        }
        catch { /* đang thoát */ }
        try { _mutex?.Dispose(); } catch { /* đang thoát */ }
        _mutex = null;
    }
}
