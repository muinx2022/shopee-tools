using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shopee.Core.Coordination;
using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Các test dựng cửa sổ WPF dùng chung một <see cref="Application"/> — không chạy song song (luồng STA khác nhau giành ScaleTransform).</summary>
[CollectionDefinition("ProductManWpf")]
public sealed class ProductManWpfCollection { }

/// <summary>GĐ10b: dựng <see cref="ProductManView"/> THẬT (trong một Window thử) (STA) với Hub giả, chuyển qua lại ba tab "Đồng bộ Shopee" / "Xuất Excel" /
/// "Cấu hình": không lỗi XAML, không lỗi binding (bắt qua <see cref="PresentationTraceSources.DataBindingSource"/>), mỗi màn hiện đúng phần
/// của nó.</summary>
[Collection("ProductManWpf")]
public sealed class MainWindowScreensTests
{
    /// <summary>Chốt chặn tab Product Man dựng được trong Suite: <see cref="ProductManTabView"/> (kể cả <see cref="ProductManView"/> lồng bên trong, đang ẩn) áp template + layout
    /// trên Application THẬT của Suite không ném XamlParseException (thiếu key resource…). Xem thêm ProductManSuiteResourceTests (quét tĩnh key).</summary>
    [Fact]
    public void TabView_DungTrongSuite_KhongLoiXaml()
    {
        Exception? err = null;
        TestHost.Run(() =>
        {
            try
            {
                TestHost.EnsureApp();
                var tab = new ProductManTabView { DataContext = new ProductManTabViewModel(() => { }, () => { }) { BlockedMessage = "x" } };
                var w = new Window { Content = tab, Width = 1500, Height = 940, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000 };
                try
                {
                    w.Show();
                    w.ApplyTemplate();
                    w.Measure(new Size(1500, 940));
                    w.Arrange(new Rect(0, 0, 1500, 940));
                    w.UpdateLayout();
                }
                finally { w.Close(); }
            }
            catch (Exception ex) { err = ex; }
        });
        if (err is not null) throw new AggregateException(err);
    }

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

        public Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, int? confirmedCount = null, bool mergeWithPending = false, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default) =>
            Task.FromResult<SellerShopDeleteRequestInfo?>(null);

        public Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void OpenUrl(string url) { }
    }

    [Fact]
    public void DungCuaSo_ChuyenQuaLaiHaiMan_KhongLoiBinding()
    {
        Exception? err = null;
        var errors = new BindingErrors();
        TestHost.Run(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "upload-window-" + Guid.NewGuid().ToString("N"));
            try
            {
                TestHost.EnsureApp();   // theme của Suite (brush/font/h1…) — ProductManView không còn tự mang theme
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

                Directory.CreateDirectory(dir);
                var store = new SellerAccountStore(Path.Combine(dir, "a.json"), Path.Combine(dir, "p"));
                store.Save(new SellerAccountsData { Accounts = [new SellerAccount { Id = "seller-1", Label = "Shop A", ShopeeShopId = 7 }] },
                    browserChecks: false);
                var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: new FakeShopee());
                var w = TestHost.Make(vm);
                w.Show();
                w.UpdateLayout();
                Assert.Equal(AppScreen.Config, vm.Screen);
                Assert.True(Visible(w, "Xuất xlsx"));
                Assert.False(Visible(w, "SP trên Shopee"));
                Assert.False(Visible(w, "Trạng thái máy chủ video"));   // GĐ11a: dòng trạng thái chỉ ở màn Đồng bộ Shopee
                Assert.False(Visible(w, "Ảnh bảng size"));          // phần cấu hình đã chuyển sang tab Cấu hình
                Assert.False(Visible(w, "Danh sách lượt xuất"));
                Assert.True(Visible(w, "Màn Đồng bộ Shopee"));       // thanh tab
                Assert.True(Visible(w, "Màn Xuất Excel"));
                Assert.True(Visible(w, "Màn Upload nhiều shop"));
                Assert.True(Visible(w, "Màn Gắn video"));
                Assert.True(Visible(w, "Màn Cấu hình"));
                Assert.False(Visible(w, "Danh sách shop"));          // tab Upload nhiều shop đang ẩn
                Assert.False(Visible(w, "Auto Upload nhiều shop"));
                Assert.False(Visible(w, "Bắt đầu Gắn video"));       // tab Gắn video đang ẩn

                vm.ViewLinkedShopeeShopCommand.Execute(null);      // nút "Xem" → màn 1, đúng shop
                w.UpdateLayout();
                Assert.Equal(AppScreen.ShopeeSync, vm.Screen);
                Assert.Equal(7, vm.SelectedHubShop!.ShopId);
                Assert.True(Visible(w, "SP trên Shopee"));
                Assert.True(Visible(w, "Trạng thái máy chủ video"));
                Assert.False(Visible(w, "Xuất xlsx"));
                vm.IsShopeeTabAll = true;                   // mặc định là tab "Đang hoạt động"
                Assert.Equal(2, vm.ShopeeProducts.Count);   // tab Tất cả = SP còn (SP thứ 3 đã mất)

                vm.IsShopeeTabGone = true;
                vm.ShopeeNameFilter = "x";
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

                vm.IsMultiUploadScreen = true;
                w.UpdateLayout();
                Dispatch(w);
                Assert.Equal(AppScreen.MultiUpload, vm.Screen);
                Assert.True(Visible(w, "Danh sách shop"));
                Assert.True(Visible(w, "Auto Upload nhiều shop"));
                Assert.True(Visible(w, "Dừng Upload nhiều shop"));
                Assert.True(Visible(w, "Số tiến trình Upload nhiều shop"));
                Assert.False(Visible(w, "Xuất xlsx"));
                Assert.False(Visible(w, "Ảnh bảng size"));
                Assert.False(Visible(w, "Bắt đầu Gắn video"));

                vm.IsAttachVideoScreen = true;
                w.UpdateLayout();
                Dispatch(w);
                Assert.Equal(AppScreen.AttachVideo, vm.Screen);
                Assert.True(Visible(w, "Danh sách shop Gắn video"));
                Assert.True(Visible(w, "Bảng tiến độ Gắn video"));
                Assert.True(Visible(w, "Bắt đầu Gắn video"));
                Assert.True(Visible(w, "Dừng Gắn video"));
                Assert.False(Visible(w, "Auto Upload nhiều shop"));
                Assert.False(Visible(w, "Xuất xlsx"));
                Assert.False(Visible(w, "Ảnh bảng size"));

                vm.IsSyncScreen = true;
                w.UpdateLayout();
                Assert.False(Visible(w, "Danh sách shop"));
                Assert.False(Visible(w, "Auto Upload nhiều shop"));
                Assert.False(Visible(w, "Bắt đầu Gắn video"));
                Assert.False(Visible(w, "Ảnh bảng size"));
                KiemManLocKhongBan(dir);                              // GĐ15 đợt 2: cửa sổ thứ hai, màn lọc + yêu cầu xoá
                KiemManGopShop(dir);                                  // plan 2026-12-01: danh sách gộp + nút Mở shop + màn Xuất Excel gọn
                KiemListBoxThat(dir);                                 // vòng sửa 1 (X9): ListBox thật — nhóm 2 → nhóm 1 không mất chọn, xoá không nhảy, tiêu đề theo nhãn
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

        public Task<SellerShopDeleteRequestInfo> CreateDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, int? confirmedCount = null, bool mergeWithPending = false, CancellationToken ct = default) =>
            Task.FromResult(Current = new SellerShopDeleteRequestInfo(42, shopId, "pending", DateTimeOffset.Now, days, itemIds.Count, 0, null, null, null, null, null));

        public Task<SellerShopDeleteRequestInfo?> GetDeleteCurrentAsync(long shopId, CancellationToken ct = default) => Task.FromResult(Current);

        public Task<SellerShopDeleteRequestInfo> CancelDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default) =>
            Task.FromResult((Current = Current! with { Status = "cancelled" })!);

        public Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void OpenUrl(string url) { }
    }

    /// <summary>GĐ15 đợt 2: dựng thêm cửa sổ THẬT ở màn "Đồng bộ Shopee" với lọc "không bán được" đang áp được — cột ô tick (độ rộng 0 ↔ 40 qua
    /// <see cref="BindingProxy"/>), khối chọn / nút "Yêu cầu xoá", khối trạng thái yêu cầu, ô tick từng dòng. Chạy TRONG luồng STA của test trên (cùng một
    /// <c>Application</c>, cửa sổ đầu còn mở nên app không tự tắt); lỗi XAML / binding do test trên bắt.</summary>
    private static void KiemManLocKhongBan(string dir)
    {
        var store = new SellerAccountStore(Path.Combine(dir, "b.json"), Path.Combine(dir, "q"));
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: new FakeShopeeBan());
        var w = TestHost.Make(vm);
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

        // Checkbox check_all ở tiêu đề cột chọn: toggle thật qua AutomationPeer (true → false → true, và một phần null → false → true)
        var checkAll = All(w).OfType<CheckBox>().Single(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "check_all");
        Assert.True(checkAll.IsVisible);
        Assert.True(checkAll.IsEnabled);
        Assert.Equal(true, checkAll.IsChecked);                                            // 3/3 đã chọn từ SelectAllUnsoldCommand ở trên
        var toggle = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(checkAll)
            .GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)!;
        toggle.Toggle();                                                                   // true → false (bỏ chọn hết)
        Dispatch(w);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal(false, checkAll.IsChecked);
        toggle.Toggle();                                                                   // false → true (chọn hết)
        Dispatch(w);
        Assert.Equal(3, vm.SelectedCount);
        Assert.Equal(true, checkAll.IsChecked);
        vm.ShopeeProducts[0].IsSelected = false;                                           // 2/3 → một phần (null)
        Dispatch(w);
        Assert.Null(checkAll.IsChecked);
        toggle.Toggle();                                                                   // một phần (null) → false (bỏ chọn hết)
        Dispatch(w);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal(false, checkAll.IsChecked);
        toggle.Toggle();                                                                   // false → true (chọn hết lại)
        Dispatch(w);
        Assert.Equal(3, vm.SelectedCount);
        Assert.Equal(true, checkAll.IsChecked);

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
        Assert.False(Visible(w, "Chọn tất cả SP trong lưới"));
        Assert.False(checkAll.IsEnabled);
        Assert.Equal(0, cot.Width);
        w.Close();
    }

    private static SellerAccountStore StoreWith(string dir, string file, bool browser, params SellerAccount[] accounts)
    {
        var store = new SellerAccountStore(Path.Combine(dir, file + ".json"), Path.Combine(dir, file + "-p"));
        store.Save(new SellerAccountsData { Accounts = accounts.ToList() }, browserChecks: browser);
        return store;
    }

    private static Button VisibleButton(DependencyObject root, string name) =>
        All(root).OfType<Button>().First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name && b.IsVisible);

    /// <summary>Plan 2026-12-01: màn Đồng bộ có danh sách gộp (hai nhóm) + 4 nút + nút "Mở shop"; dòng nhóm 2 có "Thêm vào danh sách" và KHÔNG có ô sửa;
    /// màn Xuất Excel không còn Thêm / Xoá / Bật-Tắt / nhập, có dòng "Sửa shop ở tab Đồng bộ Shopee". Chạy trong luồng STA của test trên.</summary>
    private static void KiemManGopShop(string dir)
    {
        var store = StoreWith(dir, "gop", false,
            new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }, new SellerAccount { Id = "a2", Label = "Shop B" });
        var hub = new FakeHub();
        hub.Shops.Add(new SellerShopInfo(7, "ngxuanmui", null, DateTimeOffset.Now, ["live"], new() { ["live"] = 1 }, 0));
        hub.Shops.Add(new SellerShopInfo(9, "Chỉ có trên Hub", null, DateTimeOffset.Now, ["live"], new() { ["live"] = 1 }, 0));
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub, moShop: new FakeMoShop());
        var w = TestHost.Make(vm);
        w.Show();
        vm.IsSyncScreen = true;
        w.UpdateLayout();
        Dispatch(w);

        var list = All(w).OfType<ListBox>().Single(l => System.Windows.Automation.AutomationProperties.GetName(l) == "Danh sách shop đồng bộ");
        Assert.Equal(3, list.Items.Count);                                           // A, B, shop Hub 9
        Assert.Equal(2, list.Items.Groups!.Count);                                   // hai nhóm có tiêu đề
        Assert.Same(vm.SelectedSyncRow, list.SelectedItem);                          // mở app: dòng chọn = shop đầu (A)
        Assert.Equal("Shop A", vm.SelectedSyncRow!.Account!.Label);
        foreach (var name in new[] { "Thêm shop", "Bật hoặc tắt shop", "Xoá shop khỏi danh sách", "Mở shop", "Sửa shop trong danh sách",
                                     "Nhãn shop", "shop_id Shopee", "Shop Shopee đã đồng bộ", "Bật shop" })
            Assert.True(Visible(w, name), name);
        Assert.False(Visible(w, "Thêm vào danh sách"));
        Assert.True(VisibleButton(w, "Mở shop").IsEnabled);                          // A có shop_id

        list.SelectedItem = vm.SyncRows.Single(r => r.IsHubOnly);                    // user bấm dòng nhóm 2
        w.UpdateLayout();
        Dispatch(w);
        Assert.True(vm.IsHubOnlyRowSelected);
        Assert.Same(vm.Accounts[0], vm.Selected);                                    // `Selected` không đổi
        Assert.True(Visible(w, "Thêm vào danh sách"));
        Assert.False(Visible(w, "Sửa shop trong danh sách"));                        // ô sửa khoá (ẩn)
        Assert.True(Visible(w, "Mở shop"));
        Assert.True(VisibleButton(w, "Mở shop").IsEnabled);

        list.SelectedItem = vm.SyncRows.First(r => r.Account?.Label == "Shop B");    // dòng chưa gắn
        w.UpdateLayout();
        Dispatch(w);
        Assert.Same(vm.Accounts[1], vm.Selected);
        Assert.False(VisibleButton(w, "Mở shop").IsEnabled);                         // chưa có shop_id hợp lệ
        Assert.True(Visible(w, "Sửa shop trong danh sách"));
        Assert.False(Visible(w, "Thêm vào danh sách"));

        VisibleButton(w, "Thêm shop").Command.Execute(null);                        // Thêm ở màn Đồng bộ → chọn dòng mới
        w.UpdateLayout();
        Dispatch(w);
        Assert.Equal(4, list.Items.Count);
        Assert.Same(vm.SelectedSyncRow, list.SelectedItem);
        Assert.Same(vm.Accounts.Last(), vm.Selected);

        vm.IsConfigScreen = true;                                                    // màn Xuất Excel gọn
        w.UpdateLayout();
        Dispatch(w);
        foreach (var name in new[] { "Thêm shop", "Bật hoặc tắt shop", "Xoá shop khỏi danh sách", "Nhãn shop", "Mở shop" })
            Assert.False(Visible(w, name), name);
        Assert.True(Visible(w, "Sửa shop ở tab Đồng bộ Shopee"));
        Assert.True(Visible(w, "Xuất xlsx"));
        vm.Selected = vm.Accounts[0];
        VisibleButton(w, "Sửa shop ở tab Đồng bộ Shopee").Command.Execute(null);
        w.UpdateLayout();
        Assert.Equal(AppScreen.ShopeeSync, vm.Screen);
        Assert.Equal("Shop A", vm.SelectedSyncRow!.Account!.Label);
        vm.IsDirty = false;                                                          // đã Thêm shop: không để OnClosing hiện hộp hỏi lưu (chặn test)
        w.Close();
    }

    /// <summary>Vòng sửa 1 (X9) — ListBox THẬT: không tự đồng bộ CurrentItem; dòng nhóm 2 đang chọn được gắn thành nhóm 1 (tự gắn theo tên lúc Làm mới) thì lựa chọn
    /// sang dòng nhóm 1 cùng shop Hub (ListBox không được bỏ chọn); xoá shop không nhảy sang shop kế; sửa nhãn thì tiêu đề đổi theo; "Thêm vào danh sách" giữ chọn.</summary>
    private static void KiemListBoxThat(string dir)
    {
        static SellerShopInfo Hs(long id, string name) => new(id, name, null, DateTimeOffset.Now, ["live"], new() { ["live"] = 1 }, 0);

        // ── (1) nhóm 2 → nhóm 1 bằng tự gắn theo tên; (2) tiêu đề theo nhãn ──
        var store = StoreWith(dir, "lb1", false,
            new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }, new SellerAccount { Id = "a2", Label = "Shop Chín" });
        var hub = new FakeHub();
        hub.Shops.Add(Hs(7, "Shop Bảy"));
        hub.Shops.Add(Hs(9, "Chín khác"));
        hub.Products[9] = [new SellerShopProduct(31, "SP 31", "S31", "live", 1000, 1000, 5, null, null, DateTimeOffset.Now, null)];
        var vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub);
        var w = TestHost.Make(vm);
        w.Show();
        vm.IsSyncScreen = true;
        w.UpdateLayout();
        Dispatch(w);
        var list = All(w).OfType<ListBox>().Single(l => System.Windows.Automation.AutomationProperties.GetName(l) == "Danh sách shop đồng bộ");
        Assert.Equal(false, list.IsSynchronizedWithCurrentItem);

        list.SelectedItem = vm.SyncRows.Single(r => r.IsHubOnly);                    // user bấm dòng nhóm 2 (shop 9 "Chín khác")
        w.UpdateLayout();
        Dispatch(w);
        Assert.True(vm.IsHubOnlyRowSelected);
        Assert.Equal(9, vm.SelectedHubShop!.ShopId);
        vm.ShopeeProducts.Single().IsSelected = true;                                // đang tick SP của shop 9
        Assert.Equal(1, vm.SelectedCount);

        hub.Shops[1] = Hs(9, "Shop Chín");                                           // Hub đổi tên → lần Làm mới tự gắn "Shop Chín" ↔ shop 9
        vm.RefreshShopeeShopsCommand.Execute(null);
        w.UpdateLayout();
        Dispatch(w);

        var chin = vm.SyncRows.Single(r => r.Account?.Label == "Shop Chín");
        Assert.Equal("9", chin.Account!.ShopeeShopId);                               // đã tự gắn
        Assert.DoesNotContain(vm.SyncRows, r => r.IsHubOnly);                        // dòng nhóm 2 đã chuyển thành nhóm 1
        Assert.Equal(2, list.Items.Count);
        Assert.Same(chin, vm.SelectedSyncRow);                                       // lựa chọn sang dòng nhóm 1 cùng shop Hub, KHÔNG mất
        Assert.Same(chin, list.SelectedItem);                                        // ListBox thật cũng đang chọn nó
        Assert.Single(list.SelectedItems);
        Assert.Same(vm.Accounts[1], vm.Selected);
        Assert.Equal(9, vm.SelectedHubShop!.ShopId);
        Assert.Equal(0, vm.SelectedCount);                                           // shop Hub làm mới thành đối tượng mới → bỏ tick (an toàn)
        Assert.True(vm.IsAppRowSelected);

        list.SelectedItem = vm.SyncRows.Single(r => r.Account?.Label == "Shop A");   // tiêu đề chi tiết theo nhãn
        w.UpdateLayout();
        Dispatch(w);
        var title = All(w).OfType<TextBlock>().First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Tên shop đang chọn");
        Assert.Equal("Shop A", title.Text);
        vm.Accounts[0].Label = "A đã đổi tên";
        Dispatch(w);
        Assert.Equal("A đã đổi tên", title.Text);
        vm.IsDirty = false;
        w.Close();

        // ── (3) xoá shop không nhảy sang shop kế; (4) "Thêm vào danh sách" giữ chọn ──
        store = StoreWith(dir, "lb2", false,
            new SellerAccount { Id = "a1", Label = "Shop A", ShopeeShopId = 7 }, new SellerAccount { Id = "a2", Label = "Shop B" }, new SellerAccount { Id = "a3", Label = "Shop C" });
        hub = new FakeHub();
        hub.Shops.Add(Hs(7, "Shop Bảy"));
        hub.Products[7] = [new SellerShopProduct(1, "SP 1", "S1", "live", 1000, 1000, 5, null, null, DateTimeOffset.Now, null)];
        vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub);
        w = TestHost.Make(vm);
        w.Show();
        vm.IsSyncScreen = true;
        w.UpdateLayout();
        Dispatch(w);
        list = All(w).OfType<ListBox>().Single(l => System.Windows.Automation.AutomationProperties.GetName(l) == "Danh sách shop đồng bộ");
        Assert.Equal("Shop A", vm.SelectedSyncRow!.Account!.Label);
        vm.ShopeeProducts.Single().IsSelected = true;

        VisibleButton(w, "Xoá shop khỏi danh sách").Command.Execute(null);          // xoá shop A (đã đồng bộ)
        w.UpdateLayout();
        Dispatch(w);
        var roi = vm.SyncRows.Single(r => r.IsHubOnly);                              // shop 7 roi về nhóm 2
        Assert.Same(roi, vm.SelectedSyncRow);                                        // chọn dòng nhóm 2 vừa roi, không phải shop B
        Assert.Same(roi, list.SelectedItem);
        Assert.Equal("Shop B", vm.Selected!.Label);                                  // tab Xuất Excel vẫn chọn shop kế
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        Assert.Equal(0, vm.SelectedCount);

        list.SelectedItem = vm.SyncRows.Single(r => r.Account?.Label == "Shop C");   // xoá shop C (chưa gắn): không có dòng nhóm 2 nào roi
        w.UpdateLayout();
        Dispatch(w);
        Assert.Same(vm.Accounts[1], vm.Selected);
        VisibleButton(w, "Xoá shop khỏi danh sách").Command.Execute(null);
        w.UpdateLayout();
        Dispatch(w);
        Assert.Equal(["Shop B"], vm.Accounts.Select(a => a.Label));
        Assert.Null(vm.SelectedSyncRow);                                             // bỏ chọn, KHÔNG nhảy sang shop B
        Assert.Null(list.SelectedItem);
        Assert.Equal("Shop B", vm.Selected!.Label);

        list.SelectedItem = vm.SyncRows.Single(r => r.IsHubOnly);                    // bấm lại dòng nhóm 2 rồi "Thêm vào danh sách"
        w.UpdateLayout();
        Dispatch(w);
        VisibleButton(w, "Thêm vào danh sách").Command.Execute(null);
        w.UpdateLayout();
        Dispatch(w);
        var moi = vm.SyncRows.Single(r => r.Account?.Label == "Shop Bảy");
        Assert.Same(moi, vm.SelectedSyncRow);
        Assert.Same(moi, list.SelectedItem);                                         // ListBox thật chọn dòng nhóm 1 vừa tạo
        Assert.DoesNotContain(vm.SyncRows, r => r.IsHubOnly);
        Assert.Equal(7, vm.SelectedHubShop!.ShopId);
        vm.IsDirty = false;
        w.Close();

        // ── (5) đổi thứ tự dòng (Move) lúc dòng đang chọn bị dời: ListBox thật không được làm mất lựa chọn ──
        store = StoreWith(dir, "lb3", false);
        hub = new FakeHub();
        hub.Shops.Add(Hs(8, "Aaa"));
        hub.Shops.Add(Hs(9, "Bbb"));
        vm = new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false, shopeeShops: hub);
        w = TestHost.Make(vm);
        w.Show();
        vm.IsSyncScreen = true;
        w.UpdateLayout();
        Dispatch(w);
        list = All(w).OfType<ListBox>().Single(l => System.Windows.Automation.AutomationProperties.GetName(l) == "Danh sách shop đồng bộ");
        Assert.Equal([8L, 9], vm.SyncRows.Select(r => r.Hub!.ShopId));
        var chon = vm.SyncRows[1];
        list.SelectedItem = chon;                                                    // shop 9 "Bbb"
        Dispatch(w);
        Assert.Same(chon, vm.SelectedSyncRow);

        hub.Shops[0] = Hs(8, "Ccc");                                                 // sắp xếp theo tên: 9 lên trước 8 → các dòng bị Move
        vm.RefreshShopeeShopsCommand.Execute(null);
        w.UpdateLayout();
        Dispatch(w);
        Assert.Equal([9L, 8], vm.SyncRows.Select(r => r.Hub!.ShopId));
        Assert.Same(chon, vm.SelectedSyncRow);
        Assert.Same(chon, list.SelectedItem);                                        // ListBox vẫn đang chọn đúng dòng đó
        Assert.Equal(9, vm.SelectedHubShop!.ShopId);
        vm.IsDirty = false;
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

/// <summary>Chỗ dựng view Product Man thật trong một cửa sổ thử, với theme của Suite làm tài nguyên Application (đúng môi trường tab trong Suite).</summary>
internal static class TestHost
{
    public static void EnsureApp() => Shopee.TestSupport.SuiteTestHost.EnsureApp();

    /// <summary>Mọi cửa sổ thử cùng một luồng STA (Application + UiZoom không chịu được luồng thứ hai).</summary>
    public static void Run(Action body) => Shopee.TestSupport.SuiteTestHost.RunOnUi(body);

    public static Window Make(MainViewModel vm) => new()
    {
        Content = new ProductManView(),
        DataContext = vm,
        Width = 1320,
        Height = 880,
        ShowActivated = false,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Left = -5000,
    };
}
