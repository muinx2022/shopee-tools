using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>GĐ10b: dựng <see cref="MainWindow"/> THẬT (STA) với Hub giả, chuyển qua lại hai màn "Đồng bộ Shopee" / "Cấu hình &amp; xuất
/// Excel": không lỗi XAML, không lỗi binding (bắt qua <see cref="PresentationTraceSources.DataBindingSource"/>), mỗi màn hiện đúng phần
/// của nó.</summary>
public sealed class MainWindowScreensTests
{
    private sealed class BindingErrors : TraceListener
    {
        public List<string> Lines { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { lock (Lines) Lines.Add(message ?? ""); }
    }

    private sealed class FakeShopee : IShopeeShopsService
    {
        private static readonly DateTimeOffset At = new(2026, 11, 20, 3, 0, 0, TimeSpan.Zero);
        public string? HubProblem => null;

        public Task<IReadOnlyList<SellerShopInfo>> ListShopsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SellerShopInfo>>([
                new(7, "ngxuanmui", null, At, ["live", "draft"], new() { ["live"] = 3 }, 1, 1),
                new(8, "khác", null, null, null, new(), 0)]);

        public Task<IReadOnlyList<SellerShopProduct>> ListProductsAsync(long shopId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SellerShopProduct>>([
                new(1119166713, "Chân váy chữ A", "N0027", "live", 150000, 199000, 100, null, null, At, null, At.AddDays(-3), At),
                new(1119166714, "Áo thun", "n0027", "draft", 99000, 99000, 10, null, null, At, null),
                new(1119166715, "Quần jean", "B00002", "live", 250000, 250000, 3, null, null, At, At)]);

        public Task<IReadOnlyDictionary<string, long>> ReadSourceSkusAsync(string workbookPath, string sheet, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());

        public Task<IReadOnlyList<SellerShopOrdersShop>> ListOrdersShopsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SellerShopOrdersShop>>([new(1, "ngxuanmui", "ngxuanmui"), new(2, "Shop kiểm đơn", "kd")]);

        public Task SetOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<SellerShopSalesResponse?> GetSalesAsync(long shopId, int? days, CancellationToken ct = default) =>
            Task.FromResult<SellerShopSalesResponse?>(null);

        public void OpenUrl(string url) { }
    }

    [Fact]
    public void DungCuaSo_ChuyenQuaLaiHaiMan_KhongLoiBinding()
    {
        Exception? err = null;
        var errors = new BindingErrors();
        var t = new Thread(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "upload-window-" + Guid.NewGuid().ToString("N"));
            try
            {
                // Test chạy trong testhost: pack://application:,,, (icon của cửa sổ) phải trỏ về assembly app.
                typeof(Application).GetField("_resourceAssembly", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .SetValue(null, typeof(App).Assembly);
                var app = Application.Current as App ?? new App();
                app.InitializeComponent();
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

                Directory.CreateDirectory(dir);
                var store = new SellerAccountStore(Path.Combine(dir, "a.json"), Path.Combine(dir, "p"));
                store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "seller-1", Label = "Shop A", ShopeeShopId = 7 }] },
                    browserChecks: false);
                var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: new FakeShopee());
                var w = new MainWindow(vm) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000 };
                w.Show();
                w.UpdateLayout();
                Assert.Equal(AppScreen.Config, vm.Screen);
                Assert.True(Visible(w, "Xuất xlsx"));
                Assert.False(Visible(w, "SP trên Shopee"));

                vm.ViewLinkedShopeeShopCommand.Execute(null);      // nút "Xem" → màn 1, đúng shop
                w.UpdateLayout();
                Assert.Equal(AppScreen.ShopeeSync, vm.Screen);
                Assert.Equal(7, vm.SelectedHubShop!.ShopId);
                Assert.True(Visible(w, "SP trên Shopee"));
                Assert.False(Visible(w, "Xuất xlsx"));
                Assert.Equal(2, vm.ShopeeProducts.Count);   // tab Tất cả = SP còn (SP thứ 3 đã mất)

                vm.IsShopeeTabGone = true;
                vm.ShopeeSearch = "x";
                w.UpdateLayout();
                vm.IsConfigScreen = true;
                w.UpdateLayout();
                vm.IsSyncScreen = true;
                w.UpdateLayout();
                Dispatch(w);
                w.Close();
            }
            catch (Exception ex) { err = ex; }
            finally
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(err);
        Assert.Empty(errors.Lines);
    }

    /// <summary>Phần tử có AutomationProperties.Name đúng tên đang hiện trên màn (cả chuỗi cha đều Visible).</summary>
    private static bool Visible(DependencyObject root, string automationName) =>
        All(root).OfType<FrameworkElement>().Any(e => System.Windows.Automation.AutomationProperties.GetName(e) == automationName && e.IsVisible);

    private static IEnumerable<DependencyObject> All(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            yield return c;
            foreach (var d in All(c)) yield return d;
        }
    }

    /// <summary>Chạy hết việc đang chờ của Dispatcher (binding cập nhật trễ).</summary>
    private static void Dispatch(Window w) =>
        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
}
