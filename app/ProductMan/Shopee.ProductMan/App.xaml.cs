using System.Windows;
using System.Windows.Threading;
using Shopee.Core.Coordination;
using Shopee.Core.Harvest;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.MassUpload.Video;
using Shopee.Upload.Services;

namespace Shopee.Upload;

public partial class App : Application
{
    private MainViewModel? _vm;
    private VideoServer? _videoServer;
    private DispatcherTimer? _syncTimer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        try
        {
            var store = new SellerAccountStore(log: msg => Dispatcher.BeginInvoke(() => _vm?.Log(msg)));
            // GĐ8: nối Hub như app Harvest (chỉ client, cấu hình Hub riêng của Harvest). Lỗi init không chặn cửa sổ — panel xuất tự báo
            // "chưa nối Hub".
            ExportService.UseHarvestHubConfig();
            try { CoordinationRuntime.InitForCurrentMode(); }
            catch (Exception ex) { ExportService.HubInitError = ex.Message; }   // HubProblem báo kèm lý do khi bấm Xuất
            var export = new ExportService(log: msg => Dispatcher.BeginInvoke(() => _vm?.Log(msg)));
            _vm = new MainViewModel(
                store,
                ui: action => Dispatcher.BeginInvoke(action),
                confirm: message => MessageBox.Show(message, "Shopee Product Man", MessageBoxButton.YesNo, MessageBoxImage.Question)
                                    == MessageBoxResult.Yes,
                export: export,
                showBrowserFeatures: UploadFeatures.ShowBrowserFeatures,
                shopeeShops: new ShopeeShopsService(),
                uiState: new UploadUiState(UploadUiState.DefaultPath()),
                moShop: new MoShopClient(),
                autoThemShopCheckDon: true,
                typedConfirm: (question, count) => TypedCountDialog.Ask(question, count, MainWindow),
                mergeConfirm: (question, moi, conLai) => MergeDeleteDialog.Ask(question, moi, conLai, MainWindow));   // nút "Mở shop": pipe cục bộ tới app check đơn (chỉ nối khi user bấm)
            if (ExportService.HubInitError is { } hubError) _vm.Log($"Không nối được Hub lúc mở app: {hubError}");
            var window = new MainWindow(_vm);
            MainWindow = window;
            window.Show();
            StartBackgroundSync();
            StartVideoServer(export);
        }
        catch (Exception ex)
        {
            // Không dựng được cửa sổ: báo rồi THOÁT HẲN. Không thoát thì tiến trình sống không cửa sổ, giữ Mutex — mở lại app chỉ thấy
            // "đang chạy". (DispatcherUnhandledException bên dưới cũng nuốt lỗi nên phải bắt ngay ở đây.) Chưa có key nào lên form nên
            // không cần che.
            MessageBox.Show($"Không mở được Shopee Product Man: {ex.Message}", "Shopee Product Man — lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>GĐ11a: bật máy chủ video cục bộ cho extension (127.0.0.1:cổng). Chưa cấu hình Hub / cổng bị chiếm / lỗi gì khác thì chỉ báo ở dòng trạng
    /// thái (màn "Đồng bộ Shopee") — không bao giờ làm app sập.</summary>
    private void StartVideoServer(ExportService export)
    {
        VideoServerStatus status;
        try
        {
            var (port, warning) = VideoServerSettings.Load(VideoServerSettings.DefaultPath());
            if (warning is not null) _vm?.Log(warning);
            Action<string> log = msg => Dispatcher.BeginInvoke(() => _vm?.Log(msg));
            // Máy xuất không có ổ video của máy cào: SP không có bản cục bộ thì lấy video từ Hub (kho đệm riêng upload\video-cache).
            var service = new VideoService(export.Store, () => LocalMediaSettingsStore.Shared.Load(), FetchFromHubAsync, log,
                hubVideos: new HubVideoSource(() => CoordinationRuntime.Client), hubSkuLookup: LookupSkusOnHubAsync);
            _ = Task.Run(() => { try { service.CleanCache(); } catch { /* dọn kho đệm là việc phụ */ } });
            (_videoServer, status) = VideoServerStarter.TryStart(service, () => CoordinationRuntime.HarvestHubAccess()?.ApiToken, port,
                $"chưa cấu hình Hub nên không mở — cấu hình Hub ở app Harvest (file {ExportService.HarvestHubConfigPath}) rồi mở lại app.", log);
        }
        catch (Exception ex)
        {
            status = VideoServerStatus.Failed(VideoServer.DefaultPort, ex.Message);
        }
        _vm?.SetVideoServerStatus(status);
    }

    private static async Task<IReadOnlyList<HarvestedItemData>> FetchFromHubAsync(IReadOnlyList<long> itemIds, CancellationToken ct) =>
        CoordinationRuntime.Client is { } hub
            ? await hub.GetHarvestedByItemsAsync(itemIds, ct)
            : throw new InvalidOperationException("Chưa nối Hub.");

    /// <summary>Gắn video: SKU trượt sổ đã xuất cục bộ thì tra Product Man trên Hub (mọi shop).</summary>
    private static async Task<IReadOnlyList<ProductSkuRow>> LookupSkusOnHubAsync(IReadOnlyList<string> skus, CancellationToken ct) =>
        CoordinationRuntime.Client is { } hub
            ? await hub.FindProductsBySkusAsync(skus, ct)
            : throw new InvalidOperationException("Chưa nối Hub.");

    /// <summary>Mỗi 5 phút: thử đọc lại danh sách shop Hub nếu lần trước lỗi, và tự thêm shop mới của app check đơn (<see cref="MainViewModel.TickDongBoNenAsync"/>).</summary>
    private void StartBackgroundSync()
    {
        _syncTimer = new DispatcherTimer { Interval = MainViewModel.ChuKyDongBoNen };
        _syncTimer.Tick += async (_, _) =>
        {
            if (_vm is { } vm) await vm.TickDongBoNenAsync();
        };
        _syncTimer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _syncTimer?.Stop(); } catch { /* đang thoát */ }
        _syncTimer = null;
        try { _videoServer?.Dispose(); } catch { /* đang thoát */ }
        base.OnExit(e);
    }

    /// <summary>Lỗi lọt ra UI: báo (đã che key/mật khẩu) và giữ app sống (Brave đang mở vẫn được đóng khi tắt app).</summary>
    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        var message = e.Exception.Message;
        try { if (_vm is not null) message = _vm.Redact(message); }
        catch { message = "(lỗi không hiện được nội dung)"; }
        MessageBox.Show(message, "Shopee Product Man — lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        // Lỗi lọt ra khi chưa có cửa sổ nào hiện → thoát, không để tiến trình mồ côi giữ Mutex.
        if (MainWindow is not { IsVisible: true }) Shutdown(1);
    }
}
