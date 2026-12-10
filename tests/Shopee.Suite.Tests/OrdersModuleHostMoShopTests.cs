using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text;
using Shopee.Suite.Infrastructure;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.Suite.Tests;

/// <summary>
/// <b>Chỗ nối "Mở shop" ở <c>OrdersModuleHost</c></b> (plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md S5): dựng server pipe, dừng ở <c>DonDepKhiThoatAsync</c> (đường thoát app thật),
/// lỗi dựng pipe chỉ trả <c>false</c> (app vẫn chạy). <b>Luôn dùng tên pipe RIÊNG của test</b> — không bao giờ pipe thật của người dùng; không Brave, không Hub, không cổng mạng.
/// Hệ thống đo ở tầng host bằng PIPE THẬT; việc marshal UI thread / luật S1–S6 nằm trong <c>XuLyDonShopee.Tests</c>.
/// </summary>
public class OrdersModuleHostMoShopTests : IDisposable
{
    private readonly List<string> _dbPaths = [];
    private readonly List<AppServices> _services = [];

    private static string TenRieng() => "ShopeeCheckDon.MoShop.TEST." + Guid.NewGuid().ToString("N");

    private sealed class XuLyGia : IMoShopXuLy
    {
        public int SoLanHoi;
        public Task<MoShopTraLoi> HoiAsync(MoShopYeuCau yeuCau, CancellationToken ct)
        {
            Interlocked.Increment(ref SoLanHoi);
            return Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "hỏi " + yeuCau.SellerShopId, "subacc", "acc"));
        }
        public Task<MoShopTraLoi> MoAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
            => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "mở"));
    }

    private AppServices DungMay()
    {
        var path = Path.Combine(Path.GetTempPath(), $"suite_moshop_{Guid.NewGuid():N}.db");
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

    private static async Task<string> HoiPipeAsync(string ten, long id = 7)
    {
        using var c = new NamedPipeClientStream(".", ten, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await c.ConnectAsync(2000);
        var b = Encoding.UTF8.GetBytes(MoShopGiaoThuc.DongYeuCau(new MoShopYeuCau("query", id, null, null)) + "\n");
        await c.WriteAsync(b);
        await c.FlushAsync();
        using var sr = new StreamReader(c, new UTF8Encoding(false));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return (await sr.ReadLineAsync(cts.Token))!;
    }

    [Fact]
    public async Task KhoiDong_TraLoiQuaPipeRieng_VaDungMoShopAsync_LamPipeBienMat()
    {
        var ten = TenRieng();
        var xl = new XuLyGia();

        Assert.True(OrdersModuleHost.KhoiDongMoShop(xl, ten));
        Assert.True(OrdersModuleHost.MoShopDangNghe);

        var dong = await HoiPipeAsync(ten, 77);
        Assert.Equal("hỏi 77", MoShopGiaoThuc.PhanTichDongTraLoi(dong).KetQua!.Message);
        Assert.Equal(1, xl.SoLanHoi);

        await OrdersModuleHost.DungMoShopAsync();
        Assert.False(OrdersModuleHost.MoShopDangNghe);
        using var c = new NamedPipeClientStream(".", ten, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Assert.ThrowsAnyAsync<Exception>(() => c.ConnectAsync(400));
        await OrdersModuleHost.DungMoShopAsync();   // idempotent
    }

    /// <summary>
    /// <b>Đường THOÁT APP thật phải dừng server pipe</b> — bỏ dòng gọi <c>DungMoShopAsync</c> khỏi <c>DonDepKhiThoatAsync</c> thì pipe sống tiếp sau khi app đã dọn xong
    /// (nhận yêu cầu mở shop giữa lúc đang đóng). Cùng khuôn <c>KmVongBonTests.DonDepKhiThoat_ThiDungNhipHoSoKm</c>.
    /// </summary>
    [Fact]
    public async Task DonDepKhiThoat_ThiDungServerPipeMoShop()
    {
        var ten = TenRieng();
        Assert.True(OrdersModuleHost.KhoiDongMoShop(new XuLyGia(), ten));
        Assert.StartsWith("hỏi", MoShopGiaoThuc.PhanTichDongTraLoi(await HoiPipeAsync(ten)).KetQua!.Message);

        await OrdersModuleHost.DonDepKhiThoatAsync(DungMay(), null);

        Assert.False(OrdersModuleHost.MoShopDangNghe);
        using var c = new NamedPipeClientStream(".", ten, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Assert.ThrowsAnyAsync<Exception>(() => c.ConnectAsync(400));
    }

    [Fact]
    public async Task LoiDungPipe_ChiTraFalse_KhongNem_ServerKiaKhongBiDung()
    {
        var ten = TenRieng();
        await using var chiem = new MoShopPipeServer(ten, new XuLyGia());   // ai đó (app thứ hai cùng user) đã giữ tên này
        chiem.Start();

        var ok = OrdersModuleHost.KhoiDongMoShop(new XuLyGia(), ten);   // không được ném

        Assert.False(ok);
        Assert.False(OrdersModuleHost.MoShopDangNghe);
        Assert.StartsWith("hỏi", MoShopGiaoThuc.PhanTichDongTraLoi(await HoiPipeAsync(ten)).KetQua!.Message);   // bên giữ tên vẫn phục vụ
    }

    /// <summary>
    /// <b>X7 — pipe dựng hỏng (bản thứ hai đang chạy) thì THỬ LẠI theo nhịp</b>: bản đầu tắt đi thì bản này tự nhận pipe, không phải khởi động lại app. Nhịp production 30 giây
    /// (khoá riêng bên dưới); test rút ngắn rồi trả lại.
    /// </summary>
    [Fact]
    public async Task X7_LoiDungPipe_HenThuLai_BanDauTatThiTuNhanPipe()
    {
        var ten = TenRieng();
        var nhipCu = OrdersModuleHost.NhipThuLaiMoShop;
        OrdersModuleHost.NhipThuLaiMoShop = TimeSpan.FromMilliseconds(80);
        var chiem = new MoShopPipeServer(ten, new XuLyGia());
        chiem.Start();
        try
        {
            Assert.False(OrdersModuleHost.KhoiDongMoShop(new XuLyGia(), ten));
            Assert.False(OrdersModuleHost.MoShopDangNghe);
            Assert.True(OrdersModuleHost.MoShopDangHenThuLai, "dựng hỏng phải hẹn thử lại");

            await chiem.DisposeAsync();                        // "app thứ nhất" tắt đi
            var han = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < han && !OrdersModuleHost.MoShopDangNghe) { await Task.Delay(40); }

            Assert.True(OrdersModuleHost.MoShopDangNghe, "lần thử lại phải dựng được pipe sau khi bản đầu tắt");
            Assert.False(OrdersModuleHost.MoShopDangHenThuLai, "dựng được rồi thì thôi hẹn");
            Assert.StartsWith("hỏi", MoShopGiaoThuc.PhanTichDongTraLoi(await HoiPipeAsync(ten)).KetQua!.Message);
        }
        finally
        {
            OrdersModuleHost.NhipThuLaiMoShop = nhipCu;
            await chiem.DisposeAsync();
            await OrdersModuleHost.DungMoShopAsync();
        }
    }

    [Fact]
    public async Task X7_DungMoShop_HuyHenThuLai_KhongDungServerSauKhiDong()
    {
        var ten = TenRieng();
        var nhipCu = OrdersModuleHost.NhipThuLaiMoShop;
        OrdersModuleHost.NhipThuLaiMoShop = TimeSpan.FromMilliseconds(60);
        await using var chiem = new MoShopPipeServer(ten, new XuLyGia());
        chiem.Start();
        try
        {
            Assert.False(OrdersModuleHost.KhoiDongMoShop(new XuLyGia(), ten));
            Assert.True(OrdersModuleHost.MoShopDangHenThuLai);

            await OrdersModuleHost.DungMoShopAsync();          // app đang thoát
            Assert.False(OrdersModuleHost.MoShopDangHenThuLai);

            await chiem.DisposeAsync();                        // tên pipe trống — nhưng hẹn đã huỷ nên KHÔNG ai dựng lại
            await Task.Delay(500);                             // > 8 nhịp: nếu hẹn còn sống thì đã dựng xong
            Assert.False(OrdersModuleHost.MoShopDangNghe);
        }
        finally
        {
            OrdersModuleHost.NhipThuLaiMoShop = nhipCu;
            await OrdersModuleHost.DungMoShopAsync();
        }
    }

    [Fact]
    public void X7_NhipThuLaiMacDinh_La30Giay()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), OrdersModuleHost.NhipThuLaiMoShop);
    }

    [Fact]
    public async Task KhoiDongLanHai_ThayLanMot_KhongRoRoServerCu()
    {
        var ten1 = TenRieng(); var ten2 = TenRieng();
        Assert.True(OrdersModuleHost.KhoiDongMoShop(new XuLyGia(), ten1));
        Assert.True(OrdersModuleHost.KhoiDongMoShop(new XuLyGia(), ten2));

        using var c = new NamedPipeClientStream(".", ten1, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Assert.ThrowsAnyAsync<Exception>(() => c.ConnectAsync(400));   // server cũ đã dừng
        Assert.StartsWith("hỏi", MoShopGiaoThuc.PhanTichDongTraLoi(await HoiPipeAsync(ten2)).KetQua!.Message);
    }

    [Fact]
    public void TenPipeCuaNguoiDung_LaTenTheoSidHienTai_DungDinhDang()
    {
        var ten = OrdersModuleHost.TenPipeMoShopCuaNguoiDung();
        Assert.NotNull(ten);
        Assert.Matches("^ShopeeCheckDon\\.MoShop\\.v1\\.[0-9A-F]{16}$", ten!);
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        Assert.Equal(MoShopGiaoThuc.TenPipe(sid), ten);
    }

    /// <summary>
    /// <b>Chỗ nối trong <c>TryCreate</c></b>: <c>TryCreate</c> mở DB/AppData THẬT nên không gọi được trong test, chỉ khoá trên NGUỒN — sau <c>new MainViewModel</c> phải có
    /// <c>KhoiDongMoShop(vm.AccountsVm.BoXuLyMoShop)</c> (S5: "dựng sau MainViewModel"), và nó nằm TRƯỚC <c>return vm</c>. Bỏ dòng đó là Product Man nói chuyện với một pipe không ai nghe.
    /// </summary>
    [Fact]
    public void TryCreate_NoiServerMoShop_SauMainViewModel_NenNguon()
    {
        var thuMuc = Path.GetDirectoryName(Nguon())!;
        var src = File.ReadAllText(Path.Combine(thuMuc, "OrdersModuleHost.cs"));
        var a = src.IndexOf("var vm = new MainViewModel(Services);", StringComparison.Ordinal);
        var b = src.IndexOf("KhoiDongMoShop(vm.AccountsVm.BoXuLyMoShop)", StringComparison.Ordinal);
        var c = src.IndexOf("return vm;", StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a && c > b, "KhoiDongMoShop phải nằm SAU new MainViewModel và TRƯỚC return vm trong TryCreate");

        var stop = src.IndexOf("internal static async Task DonDepKhiThoatAsync", StringComparison.Ordinal);
        Assert.True(stop > 0 && src.IndexOf("DungMoShopAsync()", stop, StringComparison.Ordinal) > stop, "DonDepKhiThoatAsync phải gọi DungMoShopAsync");
    }

    private static string Nguon([CallerFilePath] string? p = null)
        => Path.Combine(Path.GetDirectoryName(p!)!, "..", "..", "app", "Shopee.App", "Infrastructure", "OrdersModuleHost.cs");
}
