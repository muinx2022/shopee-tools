using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

/// <summary>
/// Kiểm chứng AC5: <see cref="OrdersBridgeSession.KhoaDangNhapPlaywright"/> tuần tự hoá bước đăng nhập lại Playwright
/// khi nhiều phiên cùng hết hạn cookie, cho phép huỷ phiên đang xếp hàng mà không làm vỡ khoá của phiên đang giữ,
/// và vẫn giữ bước SSO cookie song song khi cookie còn hạn.
/// </summary>
public sealed class OrdersBridgeLoginLockTests
{
    private static async Task ChayGiaLapExtensionAsync(
        BridgeTestRig rig,
        bool hetHanLanDau,
        CancellationToken ct,
        TaskCompletionSource<bool>? khiNhanSso = null,
        Task? choTruocKhiTraSso = null)
    {
        var soLanSso = 0;
        while (!ct.IsCancellationRequested)
        {
            using var lenh = await rig.NhanLenhAsync(TimeSpan.FromSeconds(10), boQuaPing: true).WaitAsync(ct);
            var action = lenh.RootElement.TryGetProperty("action", out var a) ? a.GetString() : null;
            if (action == "gotoSellerCentre")
            {
                soLanSso++;
                khiNhanSso?.TrySetResult(true);
                if (choTruocKhiTraSso is not null)
                {
                    await choTruocKhiTraSso.WaitAsync(ct);
                }
                if (hetHanLanDau && soLanSso == 1)
                {
                    await rig.GuiAsync(new { action = "error", message = "bản sạch gặp trang đăng nhập subaccount (cookie hết hạn)" });
                }
                else
                {
                    await rig.GuiAsync(new { action = "atSellerCentre" });
                }
            }
            else if (action == "readShopList")
            {
                await rig.GuiAsync(new { action = "pageData", kind = "shopList", data = "[]" });
                return;
            }
        }
    }

    private static OrdersBridgeSession TaoPhien(
        string userDataDir,
        BridgeTestRig rig,
        SemaphoreSlim khoaLogin,
        Func<OrdersLoginParams, CancellationToken, Task<bool>> dangNhapGia)
    {
        var phien = new OrdersBridgeSession(userDataDir, rig.Log);
        phien.KhoaDangNhapPlaywright = khoaLogin;
        phien.DangNhapPlaywrightChoTest = dangNhapGia;
        phien.DungChoTest(
            rig.Channel,
            launcher: _url =>
            {
                _ = rig.GuiAsync(new { action = "ready" });
                return null;
            },
            nghi: _ => Task.CompletedTask);
        return phien;
    }

    private static ThamSoKm ThamSoKmGia()
        => new("KM test", new DateTime(2026, 12, 16), new DateTime(2026, 12, 20), "09:00", 10);

    [Fact]
    public async Task HaiPhienHetHanCookie_PlaywrightChayTuanTu_KhongDongThoi()
    {
        var dir1 = Path.Combine(Path.GetTempPath(), "login-lock-1-" + Guid.NewGuid().ToString("N"));
        var dir2 = Path.Combine(Path.GetTempPath(), "login-lock-2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);
        try
        {
            await using var rig1 = await BridgeTestRig.StartAsync();
            await using var rig2 = await BridgeTestRig.StartAsync();
            using var khoa = new SemaphoreSlim(1, 1);

            var dangTrongPlaywright = 0;
            var maxDongThoi = 0;
            var soLanGoi = 0;
            var vao1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tha1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<bool> DangNhapGia(OrdersLoginParams login, CancellationToken ct)
            {
                var cur = Interlocked.Increment(ref dangTrongPlaywright);
                Interlocked.Increment(ref soLanGoi);
                while (true)
                {
                    var old = maxDongThoi;
                    if (cur <= old || Interlocked.CompareExchange(ref maxDongThoi, cur, old) == old) { break; }
                }
                try
                {
                    if (login.User == "u1@shop.vn")
                    {
                        vao1.TrySetResult(true);
                        await tha1.Task.WaitAsync(ct);
                    }
                    else
                    {
                        await Task.Delay(50, ct);
                    }
                    return true;
                }
                finally
                {
                    Interlocked.Decrement(ref dangTrongPlaywright);
                }
            }

            using var phien1 = TaoPhien(dir1, rig1, khoa, DangNhapGia);
            using var phien2 = TaoPhien(dir2, rig2, khoa, DangNhapGia);

            using var ctsExt = new CancellationTokenSource();
            var ext1 = ChayGiaLapExtensionAsync(rig1, hetHanLanDau: true, ctsExt.Token);
            var ext2 = ChayGiaLapExtensionAsync(rig2, hetHanLanDau: true, ctsExt.Token);

            var task1 = phien1.ChayKmMoiShopAsync(new OrdersLoginParams("u1@shop.vn", "pw", null, null), ThamSoKmGia());
            await vao1.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var task2 = phien2.ChayKmMoiShopAsync(new OrdersLoginParams("u2@shop.vn", "pw", null, null), ThamSoKmGia());
            Assert.True(await rig2.ChoLogAsync("Đang chờ khoá đăng nhập Playwright", TimeSpan.FromSeconds(5)));
            Assert.Equal(0, khoa.CurrentCount);
            Assert.Equal(1, Volatile.Read(ref dangTrongPlaywright));

            tha1.TrySetResult(true);
            var kq1 = await task1.WaitAsync(TimeSpan.FromSeconds(10));
            var kq2 = await task2.WaitAsync(TimeSpan.FromSeconds(10));
            ctsExt.Cancel();
            try { await Task.WhenAll(ext1, ext2); } catch { }

            Assert.Equal("Không đọc được shop nào.", kq1.Loi);
            Assert.Equal("Không đọc được shop nào.", kq2.Loi);
            Assert.Equal(2, soLanGoi);
            Assert.Equal(1, maxDongThoi);
            Assert.Equal(1, khoa.CurrentCount);
        }
        finally
        {
            try { Directory.Delete(dir1, true); } catch { }
            try { Directory.Delete(dir2, true); } catch { }
        }
    }

    [Fact]
    public async Task HuyPhienDangXepHangChoKhoa_ThoatBiHuy_KhongLamHongKhoaPhien1()
    {
        var dir1 = Path.Combine(Path.GetTempPath(), "login-lock-c1-" + Guid.NewGuid().ToString("N"));
        var dir2 = Path.Combine(Path.GetTempPath(), "login-lock-c2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);
        try
        {
            await using var rig1 = await BridgeTestRig.StartAsync();
            await using var rig2 = await BridgeTestRig.StartAsync();
            using var khoa = new SemaphoreSlim(1, 1);

            var vao1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tha1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var phien2DaVaoLogin = false;

            async Task<bool> DangNhapGia(OrdersLoginParams login, CancellationToken ct)
            {
                if (login.User == "u1@shop.vn")
                {
                    vao1.TrySetResult(true);
                    await tha1.Task.WaitAsync(ct);
                    return true;
                }
                phien2DaVaoLogin = true;
                return true;
            }

            using var phien1 = TaoPhien(dir1, rig1, khoa, DangNhapGia);
            using var phien2 = TaoPhien(dir2, rig2, khoa, DangNhapGia);

            using var ctsExt = new CancellationTokenSource();
            using var cts2 = new CancellationTokenSource();
            var ext1 = ChayGiaLapExtensionAsync(rig1, hetHanLanDau: true, ctsExt.Token);
            var ext2 = ChayGiaLapExtensionAsync(rig2, hetHanLanDau: true, ctsExt.Token);

            var task1 = phien1.ChayKmMoiShopAsync(new OrdersLoginParams("u1@shop.vn", "pw", null, null), ThamSoKmGia());
            await vao1.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var task2 = phien2.ChayKmMoiShopAsync(new OrdersLoginParams("u2@shop.vn", "pw", null, null), ThamSoKmGia(), ct: cts2.Token);
            Assert.True(await rig2.ChoLogAsync("Đang chờ khoá đăng nhập Playwright", TimeSpan.FromSeconds(5)));

            // Huỷ phiên 2 khi đang xếp hàng -> không được Release thừa, phiên 1 vẫn giữ khoá (CurrentCount == 0)
            cts2.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await task2.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(phien2DaVaoLogin);
            Assert.Equal(0, khoa.CurrentCount);

            tha1.TrySetResult(true);
            var kq1 = await task1.WaitAsync(TimeSpan.FromSeconds(10));
            ctsExt.Cancel();
            try { await Task.WhenAll(ext1, ext2); } catch { }

            Assert.Equal("Không đọc được shop nào.", kq1.Loi);
            Assert.Equal(1, khoa.CurrentCount);
        }
        finally
        {
            try { Directory.Delete(dir1, true); } catch { }
            try { Directory.Delete(dir2, true); } catch { }
        }
    }

    [Fact]
    public async Task HaiPhienConHanCookie_ChaySsoSongSong_KhongDungKhoaPlaywright()
    {
        var dir1 = Path.Combine(Path.GetTempPath(), "login-lock-ok1-" + Guid.NewGuid().ToString("N"));
        var dir2 = Path.Combine(Path.GetTempPath(), "login-lock-ok2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);
        try
        {
            await using var rig1 = await BridgeTestRig.StartAsync();
            await using var rig2 = await BridgeTestRig.StartAsync();
            using var khoa = new SemaphoreSlim(1, 1);

            var soLanLogin = 0;
            Task<bool> DangNhapGia(OrdersLoginParams _, CancellationToken __)
            {
                Interlocked.Increment(ref soLanLogin);
                return Task.FromResult(true);
            }

            using var phien1 = TaoPhien(dir1, rig1, khoa, DangNhapGia);
            using var phien2 = TaoPhien(dir2, rig2, khoa, DangNhapGia);

            using var ctsExt = new CancellationTokenSource();
            var sso1Vao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sso2Vao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thaSso = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ext1 = ChayGiaLapExtensionAsync(rig1, hetHanLanDau: false, ctsExt.Token, sso1Vao, thaSso.Task);
            var ext2 = ChayGiaLapExtensionAsync(rig2, hetHanLanDau: false, ctsExt.Token, sso2Vao, thaSso.Task);

            var task1 = phien1.ChayKmMoiShopAsync(new OrdersLoginParams("ok1@shop.vn", "pw", null, null), ThamSoKmGia());
            var task2 = phien2.ChayKmMoiShopAsync(new OrdersLoginParams("ok2@shop.vn", "pw", null, null), ThamSoKmGia());

            // Barrier xác định cả 2 lệnh SSO thực sự vào đồng thời trước khi trả atSellerCentre
            await Task.WhenAll(sso1Vao.Task, sso2Vao.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, khoa.CurrentCount);
            thaSso.TrySetResult(true);

            var kq1 = await task1.WaitAsync(TimeSpan.FromSeconds(10));
            var kq2 = await task2.WaitAsync(TimeSpan.FromSeconds(10));
            ctsExt.Cancel();
            try { await Task.WhenAll(ext1, ext2); } catch { }

            Assert.Equal("Không đọc được shop nào.", kq1.Loi);
            Assert.Equal("Không đọc được shop nào.", kq2.Loi);
            Assert.Equal(0, soLanLogin);
            Assert.Equal(1, khoa.CurrentCount);
        }
        finally
        {
            try { Directory.Delete(dir1, true); } catch { }
            try { Directory.Delete(dir2, true); } catch { }
        }
    }
}
