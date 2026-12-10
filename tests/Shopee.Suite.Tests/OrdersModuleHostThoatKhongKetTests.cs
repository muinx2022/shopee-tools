using System.Collections.Concurrent;
using System.IO;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Services.MoShop;
using Shopee.Suite.Infrastructure;

namespace Shopee.Suite.Tests;

/// <summary>
/// <b>Lưới cho lỗi "ShopeeSuite luôn treo khi đóng"</b>: <c>RunShutdownHooks</c> chạy trên UI thread và chặn chờ <c>StopAsync</c>; <c>DonDepKhiThoatAsync</c> từng <c>await</c> KHÔNG
/// <c>ConfigureAwait(false)</c> nên continuation (sau khi server pipe "Mở shop" dừng xong bất đồng bộ) bị đẩy về dispatcher đang bị chặn → kẹt vĩnh viễn.
/// Test dựng một "UI thread" giả (một luồng + SynchronizationContext chỉ chạy việc khi luồng KHÔNG đang bị chặn — giống dispatcher WPF), rồi chặn nó đúng kiểu RunShutdownHooks.
/// Mọi chỗ chờ đều có hạn để test đỏ chứ không treo cả lượt chạy.
/// </summary>
public class OrdersModuleHostThoatKhongKetTests : IDisposable
{
    private readonly List<string> _dbPaths = [];
    private readonly List<AppServices> _services = [];

    private AppServices DungMay()
    {
        var path = Path.Combine(Path.GetTempPath(), $"suite_thoat_{Guid.NewGuid():N}.db");
        _dbPaths.Add(path);
        var s = new AppServices(path);
        _services.Add(s);
        return s;
    }

    public void Dispose()
    {
        OrdersModuleHost.DungMoShopAsync().GetAwaiter().GetResult();
        foreach (var s in _services) { try { s.Log.Dispose(); } catch { } }
        foreach (var p in _dbPaths)
        {
            foreach (var f in new[] { p, p + "-wal", p + "-shm" }) { try { File.Delete(f); } catch { } }
        }
    }

    /// <summary>SynchronizationContext một luồng: Post xếp hàng, chỉ chạy khi luồng bơm quay lại vòng lặp (bị chặn thì không chạy).</summary>
    private sealed class BomMotLuong : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Cb, object? State)> _hang = new();
        public override void Post(SendOrPostCallback d, object? state) { try { _hang.Add((d, state)); } catch (InvalidOperationException) { } }
        public void Bom()
        {
            foreach (var (cb, st) in _hang.GetConsumingEnumerable()) { cb(st); }
        }
        public void Dong() => _hang.CompleteAdding();
    }

    /// <summary>Chạy <paramref name="viec"/> trên "UI thread" giả; trả true nếu xong trong <paramref name="han"/>. Luồng bị kẹt là luồng nền nên không giữ tiến trình test.</summary>
    private static bool ChayTrenUiGia(Action viec, TimeSpan han, out Exception? loi)
    {
        Exception? e = null;
        var bom = new BomMotLuong();
        var xong = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(bom);
            bom.Post(_ =>
            {
                try { viec(); } catch (Exception ex) { e = ex; }
                finally { xong.Set(); bom.Dong(); }
            }, null);
            bom.Bom();
        }) { IsBackground = true, Name = "UiGia" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        var ok = xong.Wait(han);
        loi = e;
        return ok;
    }

    private sealed class XuLyGia : IMoShopXuLy
    {
        public Task<MoShopTraLoi> HoiAsync(MoShopYeuCau yeuCau, CancellationToken ct) => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "hỏi"));
        public Task<MoShopTraLoi> MoAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct) => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "mở"));
    }

    private static readonly TimeSpan HanTest = TimeSpan.FromSeconds(15);

    /// <summary>Đúng khuôn <c>RunShutdownHooks</c>: chặn UI thread chờ dọn dẹp thoát. Bản cũ (không ConfigureAwait(false)) kẹt vĩnh viễn ở <c>await DungMoShopAsync()</c>.</summary>
    [Fact]
    public void DonDepKhiThoat_ChanTrenUiThread_KhongKet()
    {
        var svc = DungMay();
        Assert.True(OrdersModuleHost.KhoiDongMoShop(new XuLyGia(), "ShopeeCheckDon.MoShop.TEST." + Guid.NewGuid().ToString("N")));

#pragma warning disable xUnit1031 // cố ý chặn đồng bộ: tái hiện đúng RunShutdownHooks
        var xong = ChayTrenUiGia(() => OrdersModuleHost.DonDepKhiThoatAsync(svc, null).GetAwaiter().GetResult(), HanTest, out var loi);
#pragma warning restore xUnit1031

        Assert.True(xong, "DonDepKhiThoatAsync chặn trên UI thread bị kẹt (continuation bị đẩy về dispatcher đang bị chặn).");
        Assert.Null(loi);
        Assert.False(OrdersModuleHost.MoShopDangNghe);
    }

    /// <summary>Đường thật của app: <c>DungDongBoCoHan</c> chạy việc dừng trên thread-pool, UI thread chỉ chờ có hạn — dù việc dừng có dính context hay không.</summary>
    [Fact]
    public void DungDongBoCoHan_TrenUiThread_XongTrongHan()
    {
        var svc = DungMay();
        Assert.True(OrdersModuleHost.KhoiDongMoShop(new XuLyGia(), "ShopeeCheckDon.MoShop.TEST." + Guid.NewGuid().ToString("N")));

        bool? ketQua = null;
        var xong = ChayTrenUiGia(() => ketQua = OrdersModuleHost.DungDongBoCoHan(() => OrdersModuleHost.DonDepKhiThoatAsync(svc, null), TimeSpan.FromSeconds(10)), HanTest, out var loi);

        Assert.True(xong);
        Assert.Null(loi);
        Assert.True(ketQua);
        Assert.False(OrdersModuleHost.MoShopDangNghe);
    }

    /// <summary>Việc dừng treo thật (không bao giờ xong) thì <c>DungDongBoCoHan</c> trả false đúng hạn, KHÔNG chặn UI thread vô hạn.</summary>
    [Fact]
    public void DungDongBoCoHan_ViecTreo_TraFalseDungHan()
    {
        var treo = new TaskCompletionSource();
        bool? ketQua = null;
        var xong = ChayTrenUiGia(() => ketQua = OrdersModuleHost.DungDongBoCoHan(() => treo.Task, TimeSpan.FromMilliseconds(300)), HanTest, out var loi);
        treo.TrySetResult();

        Assert.True(xong);
        Assert.Null(loi);
        Assert.False(ketQua);
    }
}
