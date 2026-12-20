using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.App.ViewModels;
using XuLyDonShopee.App.Views;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// 10/12/2026 (plans/2026-12-10-bo-dong-bo-sp-khoi-check-don.md) — "Đồng bộ SP" KHÔNG còn ở vòng check đơn (chỉ còn ở Product Man, ribbon Tự động → Đồng bộ):
/// (1) vòng shop không gửi lệnh đọc SP nào xuống extension; (2) màn Tài khoản không còn nút "Đồng bộ SP ngay" / cột đồng bộ SP.
/// </summary>
public class BoDongBoSpKhoiCheckDonTests
{
    private const string Tinh = "Thanh Hóa";

    /// <summary>Mọi lệnh của bộ "Đồng bộ SP" cũ (và lệnh huỷ của nó) — cấm xuất hiện trong vòng shop.</summary>
    private static readonly string[] LenhDongBoSpCu = { "readSyncShop", "readProductPage", "checkProduct", "cancelSyncProducts", "syncProducts" };

    /// <summary>Extension giả tối giản: trả lời đọc đơn + đọc số SP, ghi lại MỌI lệnh nhận được (kể cả lệnh đọc SP nếu có ai gửi — nó cũng được trả lời, để lỗi nếu có là lỗi của test).</summary>
    private sealed class ExtMini : IAsyncDisposable
    {
        private readonly BridgeTestRig _rig;
        private readonly CancellationTokenSource _dung = new();
        private readonly ConcurrentQueue<string> _lenh = new();

        public ExtMini(BridgeTestRig rig)
        {
            _rig = rig;
            _ = Task.Run(VongAsync);
        }

        public string[] Actions => _lenh.ToArray();

        private async Task VongAsync()
        {
            try
            {
                while (!_dung.IsCancellationRequested)
                {
                    using var doc = await _rig.NhanLenhAsync(TimeSpan.FromMinutes(5), boQuaPing: true);
                    var goc = doc.RootElement.Clone();
                    var action = goc.GetProperty("action").GetString()!;
                    _lenh.Enqueue(action);
                    switch (action)
                    {
                        case "syncOrders":
                            await _rig.GuiAsync(new { action = "pageData", kind = "orders", data = "[]" });
                            break;
                        case "readProductCount":
                            await _rig.GuiAsync(new { action = "pageData", kind = "productCount", data = "{\"tongSp\": 5, \"gioiHanSp\": 1000}" });
                            break;
                        case "readSyncShop":
                            await _rig.GuiJsonAsync("{\"action\":\"pageData\",\"kind\":\"productShop\",\"token\":\"" + goc.GetProperty("token").GetString() + "\",\"data\":{\"ok\":true,\"shopId\":777,\"shopName\":\"shop1\"}}");
                            break;
                    }
                }
            }
            catch { /* rig đóng */ }
        }

        public ValueTask DisposeAsync()
        {
            try { _dung.Cancel(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task VongShop_KhongGuiLenhDongBoSpNaoXuongExtension()
    {
        await using var rig = await BridgeTestRig.StartAsync();
        await using var ext = new ExtMini(rig);
        var flow = new ShopFlowRunner(rig.Channel, rig.Log, null, Tinh, null, null, null, null, null, null);

        var kq = await flow.RunShopOrdersAsync("id", "shop1", 0, CancellationToken.None);
        await Task.Delay(300); // lệnh gửi muộn (nếu có ai gửi) kịp tới hàng đợi của extension giả

        Assert.Equal((0, 0), kq);
        var actions = ext.Actions;
        Assert.Contains("syncOrders", actions);        // vòng shop CÓ chạy (không phải test rỗng)
        Assert.Contains("readProductCount", actions);  // bước "đọc số SP + giới hạn" ngoài phạm vi — vẫn còn
        Assert.Empty(actions.Intersect(LenhDongBoSpCu));
    }

    [Fact]
    public void ShopFlowRunnerVaOrdersBridgeSession_KhongConThamSoDongBoSp()
    {
        static string[] TenThamSo(ConstructorInfo c) => c.GetParameters().Select(p => p.Name ?? "").ToArray();
        var cacTen = typeof(ShopFlowRunner).GetConstructors().Concat(typeof(OrdersBridgeSession).GetConstructors()).SelectMany(TenThamSo).ToArray();

        Assert.NotEmpty(cacTen);
        Assert.DoesNotContain(cacTen, t => t.Contains("DongBoSp", StringComparison.OrdinalIgnoreCase) || t.Contains("GheSp", StringComparison.OrdinalIgnoreCase)
                                           || t.Contains("ViecKeTiep", StringComparison.OrdinalIgnoreCase) || t.Contains("KetQuaViecSp", StringComparison.OrdinalIgnoreCase));
    }

    [StaFact]
    public void AccountsView_KhongConNutDongBoSpNgay_VaKhongConCotDongBoSp()
    {
        using var temp = new TempDatabase();
        var vm = new AccountsViewModel(new AppServices(temp.Path));
        var view = new AccountsView { DataContext = vm };

        // Không có nút x:Name cũ, không command cũ trên VM.
        Assert.Null(typeof(AccountsView).GetField("DongBoSpNgayButton", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public));
        Assert.Null(typeof(AccountsViewModel).GetProperty("DongBoSpNgayCommand"));

        // Không nút / ô / cột nào trên cây giao diện mang chữ "Đồng bộ SP" (nút, tiêu đề cột "Đồng bộ SP", "Trạng thái SP").
        var chu = TatCaChu(view).ToArray();
        Assert.Contains(chu, c => c.Contains("Tổng đã chuẩn bị hàng", StringComparison.Ordinal));   // cây có duyệt tới tab Shops (không phải test rỗng)
        Assert.DoesNotContain(chu, c => c.Contains("Đồng bộ SP", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(chu, c => c.Equals("Trạng thái SP", StringComparison.OrdinalIgnoreCase));
    }

    private static System.Collections.Generic.IEnumerable<string> TatCaChu(DependencyObject goc)
    {
        foreach (var con in LogicalTreeHelper.GetChildren(goc).OfType<object>())
        {
            switch (con)
            {
                case TextBlock tb when !string.IsNullOrEmpty(tb.Text):
                    yield return tb.Text;
                    break;
                case ContentControl cc when cc.Content is string s:
                    yield return s;
                    break;
                case DataGrid dg:
                    foreach (var col in dg.Columns)
                    {
                        if (col.Header is string h) { yield return h; }
                        else if (col.Header is DependencyObject d) { foreach (var t in TatCaChu(d)) { yield return t; } }
                    }
                    break;
            }

            if (con is DependencyObject dep)
            {
                foreach (var t in TatCaChu(dep)) { yield return t; }
            }
        }
    }
}
