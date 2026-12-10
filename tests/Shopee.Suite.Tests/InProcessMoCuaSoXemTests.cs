using Shopee.ProductMan.XemLane;
using Shopee.Suite.Infrastructure;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace Shopee.Suite.Tests;

/// <summary>GĐ3: cầu nối trong tiến trình Product Man ↔ module check đơn thay named pipe — cùng ngữ nghĩa kết quả (windowOpen / stopsCheck / pendingRun / running…).</summary>
public sealed class InProcessMoCuaSoXemTests
{
    private sealed class FakeXuLy : IMoShopXuLy
    {
        public MoShopYeuCau? LastQuery, LastOpen;
        public Func<MoShopYeuCau, Action<string>, CancellationToken, Task<MoShopTraLoi>> OnOpen = (_, _, _) => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "ok"));
        public Func<MoShopYeuCau, Task<MoShopTraLoi>> OnQuery = _ => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "rảnh"));
        public CancellationToken OpenToken;

        public Task<MoShopTraLoi> HoiAsync(MoShopYeuCau yeuCau, CancellationToken ct) { LastQuery = yeuCau; return OnQuery(yeuCau); }

        public Task<MoShopTraLoi> MoAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
        {
            LastOpen = yeuCau;
            OpenToken = ct;
            return OnOpen(yeuCau, tienDo, ct);
        }
    }

    private static InProcessMoCuaSoXem Make(FakeXuLy x, Func<string, long, Task<bool>>? moTrang = null) => new(x, moTrang ?? ((_, _) => Task.FromResult(true)));

    [Fact]
    public void AnhXaYeuCau_NhuPipe_TrimChuoi_ChiNhanIntentXoaSp_VaShopIdPhaiDuong()
    {
        var (ok, loi) = InProcessMoCuaSoXem.AnhXaYeuCau(MoShopRequest.Open(123, "  sub.a ", " ", MoShopRequest.IntentDeleteProducts));
        Assert.Null(loi);
        Assert.Equal(new MoShopYeuCau("open", 123, "sub.a", null, MoShopYeuCau.YDinhXoaSp), ok);

        var (q, _) = InProcessMoCuaSoXem.AnhXaYeuCau(MoShopRequest.Query(5, null, "Shop A"));
        Assert.Equal(new MoShopYeuCau("query", 5, null, "Shop A", null), q);

        var (lạ, _) = InProcessMoCuaSoXem.AnhXaYeuCau(new MoShopRequest("open", 9, null, null, "kieu-la"));
        Assert.Null(lạ!.YDinh);   // intent lạ → bỏ, mở shop như cũ

        Assert.NotNull(InProcessMoCuaSoXem.AnhXaYeuCau(MoShopRequest.Open(0, null, null)).Loi);
        Assert.NotNull(InProcessMoCuaSoXem.AnhXaYeuCau(MoShopRequest.Open(-3, null, null)).Loi);
        Assert.NotNull(InProcessMoCuaSoXem.AnhXaYeuCau(new MoShopRequest("xoa", 3, null, null)).Loi);
    }

    [Fact]
    public void AnhXaKetQua_TungTruong_PendingRunChiNhanHHmm_UrlBiCatQuery()
    {
        var kq = InProcessMoCuaSoXem.AnhXaKetQua(new MoShopTraLoi(true, "ok", "Đã mở https://banhang.shopee.vn/x?token=SECRET xong", MoShopLoiVao.Subacc, "acc1",
            StopsCheck: true, ClosesWindow: true, WindowOpen: false, PendingRun: "9:05", Running: true));
        Assert.True(kq.Ok);
        Assert.Equal("ok", kq.Code);
        Assert.DoesNotContain("SECRET", kq.Message);
        Assert.Equal(MoShopResult.EntrySubAccount, kq.Entry);
        Assert.Equal("acc1", kq.Account);
        Assert.True(kq.StopsCheck);
        Assert.True(kq.ClosesWindow);
        Assert.False(kq.WindowOpen);
        Assert.Equal("9:05", kq.PendingRun);
        Assert.True(kq.Running);

        var xau = InProcessMoCuaSoXem.AnhXaKetQua(MoShopTraLoi.Tao(MoShopMa.Busy, "b") with { PendingRun = "sáng mai", Running = null, WindowOpen = null });
        Assert.False(xau.Ok);
        Assert.Null(xau.PendingRun);
        Assert.Null(xau.Running);
        Assert.Null(xau.WindowOpen);
    }

    [Fact]
    public void AnhXaKetQua_MoiMaCuaHopDong_GiuNguyenCodeVaOk()
    {
        foreach (var code in MoShopMa.TatCa)
        {
            var r = InProcessMoCuaSoXem.AnhXaKetQua(MoShopTraLoi.Tao(code, "m"));
            Assert.Equal(code, r.Code);
            Assert.Equal(MoShopMa.LaThanhCong(code), r.Ok);
        }
    }

    [Fact]
    public async Task Query_GoiXuLyHoi_TraKetQuaDaAnhXa()
    {
        var x = new FakeXuLy { OnQuery = _ => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "rảnh", MoShopLoiVao.TrucTiep, "u", stopsCheck: false, closesWindow: true)) };
        var r = await Make(x).QueryAsync(MoShopRequest.Query(77, "u", "n"));

        Assert.Equal(77, x.LastQuery!.SellerShopId);
        Assert.Null(x.LastOpen);
        Assert.True(r.Ok);
        Assert.True(r.ClosesWindow);
        Assert.Equal(MoShopResult.EntryDirect, r.Entry);
    }

    [Fact]
    public async Task Open_TienDoDiQuaCallback_KetQuaCuoi()
    {
        var x = new FakeXuLy
        {
            OnOpen = (_, tienDo, _) => { tienDo("buoc 1"); tienDo("buoc 2 https://a.vn/p?k=v"); return Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Highlighted, "to sang", windowOpen: true)); },
        };
        var tienDo = new List<string>();
        var r = await Make(x).OpenAsync(MoShopRequest.Open(7, "u", "n", MoShopRequest.IntentDeleteProducts), tienDo.Add);

        Assert.Equal(MoShopYeuCau.YDinhXoaSp, x.LastOpen!.YDinh);
        Assert.Equal(["buoc 1", "buoc 2 https://a.vn/p"], tienDo);
        Assert.Equal(MoShopCodes.Highlighted, r.Code);
        Assert.True(r.Ok);
        Assert.True(r.WindowOpen);
    }

    [Fact]
    public async Task Open_ContinuationMuonCuaLuotCu_KhongXoaCoCuaLuotMoi()
    {
        for (var i = 0; i < 60; i++)
        {
            var phase = 0;
            var tcs2 = new TaskCompletionSource<MoShopTraLoi>();
            var x = new FakeXuLy { OnOpen = (_, _, _) => phase++ == 0 ? Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "xong")) : tcs2.Task };
            var c = Make(x);
            Assert.True((await c.OpenAsync(MoShopRequest.Open(1, null, null), null)).Ok);   // lượt 1 xong, nhả cờ trong finally
            using var cts = new CancellationTokenSource();
            var second = c.OpenAsync(MoShopRequest.Open(2, null, null), null, cts.Token);    // lượt 2 giữ cờ (việc thật chưa xong)
            await Task.Delay(5);                                                              // continuation muộn của lượt 1 (nếu có) đã kịp chạy
            Assert.Equal(MoShopCodes.Busy, (await c.OpenAsync(MoShopRequest.Open(3, null, null), null)).Code);
            tcs2.SetResult(MoShopTraLoi.Tao(MoShopMa.Ok, "xong"));
            await second;
        }
    }

    [Fact]
    public async Task Open_YeuCauSai_BadRequestCucBo_KhongGoiXuLy()
    {
        var x = new FakeXuLy();
        var r = await Make(x).OpenAsync(MoShopRequest.Open(0, null, null), null);
        Assert.Equal(MoShopCodes.BadRequest, r.Code);
        Assert.Null(x.LastOpen);
    }

    [Fact]
    public async Task Open_MotLuotMotLuc_LuotHaiBusy_ChoToiKhiViecThatXong_DuClientDaThoiCho()
    {
        var tcs = new TaskCompletionSource<MoShopTraLoi>();
        var x = new FakeXuLy { OnOpen = (_, _, _) => tcs.Task };
        var c = Make(x);
        using var cts = new CancellationTokenSource();

        var first = c.OpenAsync(MoShopRequest.Open(1, null, null), null, cts.Token);
        var second = await c.OpenAsync(MoShopRequest.Open(2, null, null), null);
        Assert.Equal(MoShopCodes.Busy, second.Code);
        Assert.Equal(1, x.LastOpen!.SellerShopId);

        cts.Cancel();   // client thôi chờ: chỉ ném huỷ, việc thật VẪN chạy (cửa sổ là của người dùng) nên cờ bận giữ
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(x.OpenToken.IsCancellationRequested);
        Assert.Equal(MoShopCodes.Busy, (await c.OpenAsync(MoShopRequest.Open(3, null, null), null)).Code);

        tcs.SetResult(MoShopTraLoi.Tao(MoShopMa.Ok, "xong"));
        for (var i = 0; i < 100 && (await c.OpenAsync(MoShopRequest.Open(4, null, null), null)).Code == MoShopCodes.Busy; i++) await Task.Delay(20);
        Assert.Equal(4, x.LastOpen!.SellerShopId);   // đã nhận được lượt mới
    }

    [Fact]
    public async Task Open_QuaHan_Timeout_ViecVanChayTiep()
    {
        var tcs = new TaskCompletionSource<MoShopTraLoi>();
        var x = new FakeXuLy { OnOpen = (_, _, _) => tcs.Task };
        var c = Make(x);
        c.OpenTimeout = TimeSpan.FromMilliseconds(50);

        var r = await c.OpenAsync(MoShopRequest.Open(1, null, null), null);

        Assert.Equal(MoShopCodes.Timeout, r.Code);
        Assert.False(r.Ok);
        tcs.SetResult(MoShopTraLoi.Tao(MoShopMa.Ok, "xong"));
    }

    [Fact]
    public async Task Query_QuaHan_Timeout()
    {
        var x = new FakeXuLy { OnQuery = _ => new TaskCompletionSource<MoShopTraLoi>().Task };
        var c = Make(x);
        c.QueryTimeout = TimeSpan.FromMilliseconds(50);
        Assert.Equal(MoShopCodes.Timeout, (await c.QueryAsync(MoShopRequest.Query(1, null, null))).Code);
    }

    [Fact]
    public async Task XuLyNem_ThanhMaError_KhongNem_VaCoHuyThiNemHuy()
    {
        var x = new FakeXuLy { OnQuery = _ => throw new InvalidOperationException("hỏng") };
        var r = await Make(x).QueryAsync(MoShopRequest.Query(1, null, null));
        Assert.Equal(MoShopCodes.Error, r.Code);

        var x2 = new FakeXuLy { OnOpen = (_, _, _) => Task.FromException<MoShopTraLoi>(new InvalidOperationException("hỏng")) };
        var c2 = Make(x2);
        Assert.Equal(MoShopCodes.Error, (await c2.OpenAsync(MoShopRequest.Open(1, null, null), null)).Code);
        Assert.Equal(MoShopCodes.Error, (await c2.OpenAsync(MoShopRequest.Open(1, null, null), null)).Code);   // cờ bận đã nhả sau lỗi

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Make(new FakeXuLy()).QueryAsync(MoShopRequest.Query(1, null, null), cts.Token));
    }

    [Fact]
    public async Task MoTrang_UyQuyenChoOrders_VaNuotLoiThanhFalse()
    {
        var urls = new List<(string, long)>();
        var c = Make(new FakeXuLy(), (u, s) => { urls.Add((u, s)); return Task.FromResult(true); });
        Assert.True(await c.MoTrangAsync("https://shopee.vn/p/1", 77));
        Assert.Equal([("https://shopee.vn/p/1", 77L)], urls);

        Assert.False(await Make(new FakeXuLy(), (_, _) => Task.FromResult(false)).MoTrangAsync("https://shopee.vn/p/1", 77));
        Assert.False(await Make(new FakeXuLy(), (_, _) => throw new InvalidOperationException("x")).MoTrangAsync("https://shopee.vn/p/1", 77));
    }
}
