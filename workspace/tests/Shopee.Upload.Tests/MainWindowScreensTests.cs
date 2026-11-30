using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>GĐ10b: dựng <see cref="MainWindow"/> THẬT (STA) với Hub giả, chuyển qua lại ba tab "Đồng bộ Shopee" / "Xuất Excel" /
/// "Cấu hình": không lỗi XAML, không lỗi binding (bắt qua <see cref="PresentationTraceSources.DataBindingSource"/>), mỗi màn hiện đúng phần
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

        public Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default) =>
            Task.FromResult<SellerShopDeleteRequestInfo?>(null);

        public Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default) =>
            throw new NotSupportedException();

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
                Assert.False(Visible(w, "Trạng thái máy chủ video"));   // GĐ11a: dòng trạng thái chỉ ở màn Đồng bộ Shopee
                Assert.False(Visible(w, "Ảnh bảng size"));          // phần cấu hình đã chuyển sang tab Cấu hình
                Assert.False(Visible(w, "Danh sách lượt xuất"));
                Assert.True(Visible(w, "Màn Đồng bộ Shopee"));       // thanh tab đủ ba tab
                Assert.True(Visible(w, "Màn Xuất Excel"));
                Assert.True(Visible(w, "Màn Cấu hình"));

                vm.ViewLinkedShopeeShopCommand.Execute(null);      // nút "Xem" → màn 1, đúng shop
                w.UpdateLayout();
                Assert.Equal(AppScreen.ShopeeSync, vm.Screen);
                Assert.Equal(7, vm.SelectedHubShop!.ShopId);
                Assert.True(Visible(w, "SP trên Shopee"));
                Assert.True(Visible(w, "Trạng thái máy chủ video"));
                Assert.False(Visible(w, "Xuất xlsx"));
                Assert.Equal(2, vm.ShopeeProducts.Count);   // tab Tất cả = SP còn (SP thứ 3 đã mất)

                vm.IsShopeeTabGone = true;
                vm.ShopeeSearch = "x";
                w.UpdateLayout();
                vm.IsConfigScreen = true;
                w.UpdateLayout();
                Assert.True(Visible(w, "Xuất xlsx"));
                Assert.False(Visible(w, "Ảnh bảng size"));

                vm.IsSettingsScreen = true;                          // tab Cấu hình
                w.UpdateLayout();
                Assert.Equal(AppScreen.Settings, vm.Screen);
                Assert.True(Visible(w, "Ảnh bảng size"));
                Assert.True(Visible(w, "Danh sách lượt xuất"));
                Assert.False(Visible(w, "Xuất xlsx"));
                Assert.False(Visible(w, "Danh sách file mẫu"));
                Assert.False(Visible(w, "SP trên Shopee"));

                vm.IsSyncScreen = true;
                w.UpdateLayout();
                Assert.False(Visible(w, "Ảnh bảng size"));
                KiemManLocKhongBan(dir);                              // GĐ15 đợt 2: cửa sổ thứ hai, màn lọc + yêu cầu xoá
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

    /// <summary>Hub giả cho màn lọc "không bán được" + yêu cầu xoá: shop 7 đã ghép shop check đơn, 3 SP đang hoạt động chưa có đơn, một yêu cầu xoá pending.</summary>
    private sealed class FakeShopeeBan : IShopeeShopsService
    {
        public string? HubProblem => null;

        public Task<IReadOnlyList<SellerShopInfo>> ListShopsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SellerShopInfo>>([new(7, "ngxuanmui", null, DateTimeOffset.Now, ["live"], new() { ["live"] = 3 }, 0, 0, 1)]);

        public Task<IReadOnlyList<SellerShopProduct>> ListProductsAsync(long shopId, CancellationToken ct = default)
        {
            var cu = DateTimeOffset.Now.AddDays(-100);
            return Task.FromResult<IReadOnlyList<SellerShopProduct>>(Enumerable.Range(1, 3).Select(i =>
                new SellerShopProduct(i, "SP " + i, "B" + i, "live", 1000, 1000, 5, null, null, DateTimeOffset.Now, null, null, null, cu)).ToList());
        }

        public Task<IReadOnlyDictionary<string, long>> ReadSourceSkusAsync(string workbookPath, string sheet, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());

        public Task<IReadOnlyList<SellerShopOrdersShop>> ListOrdersShopsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SellerShopOrdersShop>>([new(1, "ngxuanmui", "ngxuanmui")]);

        public Task SetOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<SellerShopSalesResponse?> GetSalesAsync(long shopId, int? days, CancellationToken ct = default)
        {
            var now = DateTimeOffset.UtcNow;
            return Task.FromResult<SellerShopSalesResponse?>(new SellerShopSalesResponse(1, now.AddDays(-200),
                Enumerable.Range(1, 3).Select(i => new SellerShopSaleItem(i, null, 0)).ToList(), now, now.AddHours(-1),
                new SellerShopOrderGap(now.AddDays(-3), now), new SellerShopOrderMatch(100, 90, 80), days));
        }

        public SellerShopDeleteRequestInfo? Current { get; set; } =
            new(41, 7, "pending", DateTimeOffset.Now.AddHours(-1), 30, 2, 0, null, null, null, null, null);

        public Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, CancellationToken ct = default) =>
            Task.FromResult(Current = new SellerShopDeleteRequestInfo(42, shopId, "pending", DateTimeOffset.Now, days, itemIds.Count, 0, null, null, null, null, null));

        public Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default) => Task.FromResult(Current);

        public Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default) =>
            Task.FromResult((Current = Current! with { Status = "cancelled" })!);

        public void OpenUrl(string url) { }
    }

    /// <summary>GĐ15 đợt 2: dựng thêm cửa sổ THẬT ở màn "Đồng bộ Shopee" với lọc "không bán được" đang áp được — cột ô tick (độ rộng 0 ↔ 40 qua
    /// <see cref="BindingProxy"/>), khối chọn / nút "Yêu cầu xoá", khối trạng thái yêu cầu, ô tick từng dòng. Chạy TRONG luồng STA của test trên (cùng một
    /// <c>Application</c>, cửa sổ đầu còn mở nên app không tự tắt); lỗi XAML / binding do test trên bắt.</summary>
    private static void KiemManLocKhongBan(string dir)
    {
        var store = new SellerAccountStore(Path.Combine(dir, "b.json"), Path.Combine(dir, "q"));
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: new FakeShopeeBan());
        var w = new MainWindow(vm) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000 };
        w.Show();
        vm.IsSyncScreen = true;
        vm.SelectedHubShop = vm.HubShops.Single();
        w.UpdateLayout();
        var luoi = All(w).OfType<ListView>().Single(l => System.Windows.Automation.AutomationProperties.GetName(l) == "SP trên Shopee");
        var cot = ((GridView)luoi.View).Columns[0];

        Assert.True(Visible(w, "Chọn SP để yêu cầu xoá"));          // lọc chưa bật → chế độ THỦ CÔNG (đợt 2b): vẫn có cột + khối chọn
        Assert.True(Visible(w, "Trạng thái yêu cầu xoá"));          // khối trạng thái hiện vì shop có yêu cầu pending
        Assert.Equal(40, cot.Width);
        Assert.Contains("Xoá thủ công", vm.DeleteModeText);

        vm.UnsoldFilterOn = true;
        w.UpdateLayout();
        Dispatch(w);
        Assert.Equal(3, vm.ShopeeProducts.Count);
        Assert.True(Visible(w, "Chọn SP để yêu cầu xoá"));
        Assert.True(Visible(w, "Yêu cầu xoá SP đã chọn"));
        Assert.Equal(40, cot.Width);

        vm.ShopeeProducts[0].IsSelected = true;                     // đúng đường user tick
        vm.SelectAllUnsoldCommand.Execute(null);
        w.UpdateLayout();
        Dispatch(w);
        Assert.Equal(3, vm.SelectedCount);
        Assert.True(vm.RequestDeleteCommand.CanExecute(null));
        var nCheck = All(w).OfType<CheckBox>().Count(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Chọn SP để xoá");
        Assert.True(nCheck >= 3, "số ô tick = " + nCheck + ", dòng lưới = " + luoi.Items.Count + ", ActualHeight = " + luoi.ActualHeight + ", visible = " + luoi.IsVisible);

        Assert.DoesNotContain(All(w).OfType<CheckBox>(), c => System.Windows.Automation.AutomationProperties.GetName(c) == "Shop bán chậm vẫn cho xoá");   // T1: ô "shop bán chậm" đã bị bỏ hẳn

        vm.UnsoldFilterOn = false;
        w.UpdateLayout();
        Dispatch(w);
        Assert.True(Visible(w, "Chọn SP để yêu cầu xoá"));          // tắt lọc: lại là chế độ thủ công
        Assert.Equal(40, cot.Width);
        vm.SelectedHubShop = null;                                  // không có shop: ẩn cột + khối chọn
        w.UpdateLayout();
        Dispatch(w);
        Assert.False(Visible(w, "Chọn SP để yêu cầu xoá"));
        Assert.Equal(0, cot.Width);
        w.Close();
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
