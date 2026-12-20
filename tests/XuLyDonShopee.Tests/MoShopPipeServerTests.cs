using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Tests;

/// <summary>
/// SERVER pipe "Mở shop" trên PIPE THẬT (tên RIÊNG của từng test — không bao giờ là pipe thật của người dùng, không cổng mạng, không Brave/Hub/Shopee):
/// client xấu (dòng hỏng, quá 8 KB, im lặng, đứt giữa chừng) không treo server; <c>open</c> thứ hai → <c>busy</c>; client đứt giữa <c>open</c> thì việc VẪN chạy nốt;
/// nhiều kết nối nối tiếp; <c>query</c> không bị <c>open</c> đang chạy chặn; dừng server thì pipe biến mất.
/// </summary>
public class MoShopPipeServerTests
{
    /// <summary>Hạn đọc yêu cầu của server TRONG test: rộng. Hạn thật là 5 giây ngay từ lúc nối — mà cả bộ test chạy song song, nhiều lớp chặn thread pool nên phần tiếp sau
    /// <c>await Connect</c> của client có thể bị trễ quá 5 giây (đo thật: nối xong rồi 6,5 giây sau mới ghi) ⇒ server hết hạn đọc, trả bad-request và đóng, client ghi gặp "Pipe is broken".
    /// Đó là nhiễu của bộ test, không phải luật cần đo; hạn 5 giây được đo riêng ở <see cref="ClientIm_HetHanDoc_BadRequest_VaServerVanNhanKetNoiKe"/> (truyền hạn ngắn) và <c>MoShopGiaoThucTests.HanClient_DungHopDong</c>.</summary>
    private static readonly TimeSpan HanDocRongRai = TimeSpan.FromSeconds(60);

    private static string TenRieng() => "ShopeeCheckDon.MoShop.TEST." + Guid.NewGuid().ToString("N");

    private sealed class XuLyGia : IMoShopXuLy
    {
        public Func<MoShopYeuCau, MoShopTraLoi> Hoi { get; set; } = yc => MoShopTraLoi.Tao(MoShopMa.Ok, "hoi " + yc.SellerShopId, "subacc", "acc", true, false);
        public Func<MoShopYeuCau, Action<string>, CancellationToken, Task<MoShopTraLoi>> Mo { get; set; } =
            (yc, td, ct) => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "mo " + yc.SellerShopId, "subacc", "acc"));

        public int SoLanMo;
        public int SoLanHoi;

        public Task<MoShopTraLoi> HoiAsync(MoShopYeuCau yeuCau, CancellationToken ct)
        {
            Interlocked.Increment(ref SoLanHoi);
            return Task.FromResult(Hoi(yeuCau));
        }

        public Task<MoShopTraLoi> MoAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
        {
            Interlocked.Increment(ref SoLanMo);
            return Mo(yeuCau, tienDo, ct);
        }
    }

    private static async Task<NamedPipeClientStream> NoiAsync(string ten)
    {
        var c = new NamedPipeClientStream(".", ten, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        // Nối trên LUỒNG RIÊNG (không phải ConnectAsync = Task.Run(Connect) trên thread pool): cả bộ test chạy song song, nhiều lớp chặn thread pool, và một lượt nối bị trễ hàng giây ở đó
        // làm bài đo đỏ vì hạ tầng chứ không vì server. Hạn rộng (30s) cho cùng lý do — hạn client THẬT (2s) được khoá riêng ở MoShopGiaoThucTests.HanClient_DungHopDong.
        await Task.Factory.StartNew(() => c.Connect(30_000), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return c;
    }

    private static async Task GuiAsync(Stream s, string dong, bool kemXuongDong = true)
    {
        var b = Encoding.UTF8.GetBytes(dong + (kemXuongDong ? "\n" : string.Empty));
        await s.WriteAsync(b);
        await s.FlushAsync();
    }

    /// <summary>Đọc mọi dòng server trả tới khi server đóng (EOF). Hết giờ → ném (test thấy ngay thay vì treo).</summary>
    private static async Task<List<string>> DocHetAsync(Stream s, TimeSpan? han = null)
    {
        using var cts = new CancellationTokenSource(han ?? TimeSpan.FromSeconds(60));
        using var sr = new StreamReader(s, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        var ds = new List<string>();
        while (true)
        {
            var dong = await sr.ReadLineAsync(cts.Token);
            if (dong is null) { return ds; }
            ds.Add(dong);
        }
    }

    private static MoShopTraLoi Result(string dong)
    {
        var (td, kq) = MoShopGiaoThuc.PhanTichDongTraLoi(dong);
        Assert.Null(td);
        return kq!;
    }

    private static async Task<List<string>> MotLanAsync(string ten, string dong, bool kemXuongDong = true)
    {
        using var c = await NoiAsync(ten);
        await GuiAsync(c, dong, kemXuongDong);
        return await DocHetAsync(c);
    }

    private static string Query(long id = 1) => MoShopGiaoThuc.DongYeuCau(new MoShopYeuCau("query", id, "u", "n"));
    private static string Open(long id = 1) => MoShopGiaoThuc.DongYeuCau(new MoShopYeuCau("open", id, "u", "n"));

    // ═════════════ đường thường ═════════════

    [Fact]
    public async Task Query_MotDongResult_RoiServerDong()
    {
        var ten = TenRieng();
        var xl = new XuLyGia();
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        var ds = await MotLanAsync(ten, Query(42));
        var kq = Assert.Single(ds);
        Assert.Equal(new MoShopTraLoi(true, "ok", "hoi 42", "subacc", "acc", true, false), Result(kq));
        Assert.Equal(1, xl.SoLanHoi);
        Assert.Equal(0, xl.SoLanMo);
    }

    [Fact]
    public async Task Open_TienDoRoiDungMotResult_DungThuTu()
    {
        var ten = TenRieng();
        var xl = new XuLyGia
        {
            Mo = (yc, td, ct) =>
            {
                td("buoc 1"); td("buoc 2 \"nháy\" tiếng Việt");
                return Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Highlighted, "xong", "subacc", "a", true, true));
            },
        };
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        var ds = await MotLanAsync(ten, Open());
        Assert.Equal(3, ds.Count);
        Assert.Equal("buoc 1", MoShopGiaoThuc.PhanTichDongTraLoi(ds[0]).TienDo);
        Assert.Equal("buoc 2 \"nháy\" tiếng Việt", MoShopGiaoThuc.PhanTichDongTraLoi(ds[1]).TienDo);
        var kq = Result(ds[2]);
        Assert.True(kq.Ok);
        Assert.Equal("highlighted", kq.Code);
        Assert.True(kq.StopsCheck && kq.ClosesWindow);
        Assert.Equal(1, ds.Count(d => d.Contains("\"type\":\"result\"")));   // ĐÚNG MỘT result
    }

    [Fact]
    public async Task NhieuKetNoiNoiTiep_DeuDuocPhucVu()
    {
        var ten = TenRieng();
        var xl = new XuLyGia();
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        for (var i = 1; i <= 12; i++)
        {
            var ds = await MotLanAsync(ten, Query(i));
            Assert.Equal("hoi " + i, Result(Assert.Single(ds)).Message);
        }
        Assert.Equal(12, xl.SoLanHoi);
    }

    [Fact]
    public async Task XuLyNem_ThanhError_ServerSongTiep()
    {
        var ten = TenRieng();
        var xl = new XuLyGia
        {
            Hoi = _ => throw new InvalidOperationException("hỏng hóc bất ngờ"),
            Mo = (_, _, _) => throw new InvalidOperationException("mở hỏng"),
        };
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        var q = Result(Assert.Single(await MotLanAsync(ten, Query())));
        Assert.Equal("error", q.Code); Assert.False(q.Ok);
        Assert.Contains("hỏng hóc bất ngờ", q.Message);

        var o = Result(Assert.Single(await MotLanAsync(ten, Open())));
        Assert.Equal("error", o.Code);

        // server vẫn nghe: và open sau lỗi KHÔNG bị kẹt cờ "một open một lúc"
        xl.Hoi = yc => MoShopTraLoi.Tao(MoShopMa.Ok, "lanh");
        xl.Mo = (yc, td, ct) => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "lanh"));
        Assert.Equal("ok", Result(Assert.Single(await MotLanAsync(ten, Query()))).Code);
        Assert.Equal("ok", Result(Assert.Single(await MotLanAsync(ten, Open()))).Code);
    }

    // ═════════════ client xấu ═════════════

    [Fact]
    public async Task DongHong_BoMauBadRequests_DeuBadRequest_VaKhongGoiXuLy()
    {
        var ten = TenRieng();
        var xl = new XuLyGia();
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        using var mau = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MauMoShop", "mo-shop-v1.json"), Encoding.UTF8));
        foreach (var dong in mau.RootElement.GetProperty("badRequests").EnumerateArray().Select(e => e.GetString()!))
        {
            var kq = Result(Assert.Single(await MotLanAsync(ten, dong)));
            Assert.Equal("bad-request", kq.Code);
            Assert.False(kq.Ok);
            Assert.False(string.IsNullOrWhiteSpace(kq.Message));
        }

        Assert.Equal(0, xl.SoLanHoi + xl.SoLanMo);
        Assert.Equal("ok", Result(Assert.Single(await MotLanAsync(ten, Query()))).Code);   // vẫn sống
    }

    [Fact]
    public async Task QuaTran8KB_CoXuongDong_BadRequest()
    {
        var ten = TenRieng();
        var xl = new XuLyGia();
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        var dai = "{\"v\":1,\"op\":\"query\",\"sellerShopId\":1,\"ordersName\":\"" + new string('a', 9000) + "\"}";
        var kq = Result(Assert.Single(await MotLanAsync(ten, dai)));
        Assert.Equal("bad-request", kq.Code);
        Assert.Contains("8 KB", kq.Message);
        Assert.Equal(0, xl.SoLanHoi);
    }

    [Fact]
    public async Task QuaTran8KB_KhongCoXuongDong_BadRequest_KhongDoiHetHan()
    {
        var ten = TenRieng();
        var xl = new XuLyGia();
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: TimeSpan.FromSeconds(30));   // hạn dài: phải trả lời nhờ TRẦN BYTE chứ không nhờ hết giờ
        sv.Start();

        using var c = await NoiAsync(ten);
        await GuiAsync(c, new string('x', 20_000), kemXuongDong: false);
        var ds = await DocHetAsync(c, TimeSpan.FromSeconds(60));
        var kq = Result(Assert.Single(ds));
        Assert.Equal("bad-request", kq.Code);
        Assert.Contains("8 KB", kq.Message);
    }

    [Fact]
    public async Task ClientIm_HetHanDoc_BadRequest_VaServerVanNhanKetNoiKe()
    {
        var ten = TenRieng();
        var xl = new XuLyGia();
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: TimeSpan.FromMilliseconds(400));
        sv.Start();

        using (var im = await NoiAsync(ten))
        {
            // không gửi gì: sau hạn đọc server trả bad-request rồi đóng
            var ds = await DocHetAsync(im, TimeSpan.FromSeconds(60));
            var kq = Result(Assert.Single(ds));
            Assert.Equal("bad-request", kq.Code);
            Assert.Contains("hết hạn", kq.Message);
        }

        // client gửi DỞ (không có xuống dòng) rồi im: cũng hết hạn đọc
        using (var dang = await NoiAsync(ten))
        {
            await GuiAsync(dang, "{\"v\":1,\"op\":\"que", kemXuongDong: false);
            var kq = Result(Assert.Single(await DocHetAsync(dang, TimeSpan.FromSeconds(60))));
            Assert.Equal("bad-request", kq.Code);
        }

        // hai client im LẶNG cùng lúc không chặn client tử tế
        using var im1 = await NoiAsync(ten);
        using var im2 = await NoiAsync(ten);
        Assert.Equal("ok", Result(Assert.Single(await MotLanAsync(ten, Query()))).Code);
        Assert.Equal(1, xl.SoLanHoi);
    }

    [Fact]
    public async Task ClientDongMaKhongGuiGi_KhongAiTraLoi_ServerSong()
    {
        var ten = TenRieng();
        var xl = new XuLyGia();
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        using (var c = await NoiAsync(ten)) { /* nối rồi đóng */ }
        Assert.Equal("ok", Result(Assert.Single(await MotLanAsync(ten, Query()))).Code);
        Assert.Equal(0, xl.SoLanMo);
    }

    // ═════════════ một open một lúc + client đứt ═════════════

    [Fact]
    public async Task OpenThuHai_Busy_ConOpenDauVanXongBinhThuong_RoiMoiLaiDuoc()
    {
        var ten = TenRieng();
        var cho = new TaskCompletionSource<MoShopTraLoi>(TaskCreationOptions.RunContinuationsAsynchronously);
        var daBatDau = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var xl = new XuLyGia { Mo = (yc, td, ct) => { daBatDau.TrySetResult(); return cho.Task; } };
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        using var c1 = await NoiAsync(ten);
        await GuiAsync(c1, Open(1));
        await daBatDau.Task.WaitAsync(TimeSpan.FromSeconds(60));

        // open thứ hai (shop khác) khi open đầu còn chạy → busy, KHÔNG gọi xử lý lần hai
        var kq2 = Result(Assert.Single(await MotLanAsync(ten, Open(2))));
        Assert.Equal("busy", kq2.Code);
        Assert.False(kq2.Ok);
        Assert.Equal(1, xl.SoLanMo);

        // query KHÔNG bị open đang chạy chặn (đi đường riêng)
        Assert.Equal("ok", Result(Assert.Single(await MotLanAsync(ten, Query()))).Code);

        cho.SetResult(MoShopTraLoi.Tao(MoShopMa.Ok, "xong lượt một"));
        var kq1 = Result(Assert.Single(await DocHetAsync(c1)));
        Assert.Equal("xong lượt một", kq1.Message);

        // xong rồi thì open mới lại được
        xl.Mo = (yc, td, ct) => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "lượt ba"));
        Assert.Equal("lượt ba", Result(Assert.Single(await MotLanAsync(ten, Open(3)))).Message);
        Assert.Equal(2, xl.SoLanMo);
    }

    [Fact]
    public async Task ClientDutGiuaOpen_ServerVanLamNot_VaCoOpenGiuNguyenToiKhiXong()
    {
        var ten = TenRieng();
        var cho = new TaskCompletionSource<MoShopTraLoi>(TaskCreationOptions.RunContinuationsAsynchronously);
        var daBatDau = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tienDoCuaLuot = (Action<string>?)null;
        bool? tokenBiHuyLucXong = null;
        var xl = new XuLyGia
        {
            Mo = async (yc, td, ct) =>
            {
                tienDoCuaLuot = td; daBatDau.TrySetResult();
                var kq = await cho.Task;
                tokenBiHuyLucXong = ct.IsCancellationRequested;   // client đứt KHÔNG được làm huỷ việc của người dùng
                return kq;
            },
        };
        await using var sv = new MoShopPipeServer(ten, xl, hanDoc: HanDocRongRai);
        sv.Start();

        var c = await NoiAsync(ten);
        await GuiAsync(c, Open(1));
        await daBatDau.Task.WaitAsync(TimeSpan.FromSeconds(60));
        tienDoCuaLuot!("trước khi đứt");
        c.Dispose();                                   // client ĐỨT giữa open (đóng Product Man)

        // việc VẪN đang chạy: open mới vẫn là busy, và gửi tiến độ sau khi đứt không làm sập gì
        tienDoCuaLuot("sau khi đứt 1"); tienDoCuaLuot("sau khi đứt 2");
        Assert.Equal("busy", Result(Assert.Single(await MotLanAsync(ten, Open(2)))).Code);

        var daLamNot = false;
        xl.Mo = (yc, td, ct) => Task.FromResult(MoShopTraLoi.Tao(MoShopMa.Ok, "lượt ba"));
        cho.SetResult(MoShopTraLoi.Tao(MoShopMa.Ok, "đã làm nốt"));
        daLamNot = true;

        // sau khi lượt bị bỏ rơi xong, cờ phải được nhả: chờ có hạn (không sleep mù)
        var han = DateTime.UtcNow.AddSeconds(60);
        string? code = null;
        while (DateTime.UtcNow < han)
        {
            code = Result(Assert.Single(await MotLanAsync(ten, Open(3)))).Code;
            if (code != "busy") { break; }
            await Task.Delay(50);
        }
        Assert.True(daLamNot);
        Assert.Equal("ok", code);
        Assert.Equal(false, tokenBiHuyLucXong);   // việc chạy tới hết với token CÒN SỐNG — client đứt không huỷ nó (cửa sổ là của người dùng)
        Assert.Equal(2, xl.SoLanMo);   // lượt 1 (bị bỏ rơi) + lượt 3; lượt 2 bị busy chặn trước khi tới xử lý
    }

    // ═════════════ vòng đời ═════════════

    [Fact]
    public async Task Dung_ThiPipeBienMat_VaDungHaiLanKhongSao()
    {
        var ten = TenRieng();
        var sv = new MoShopPipeServer(ten, new XuLyGia(), hanDoc: HanDocRongRai);
        sv.Start();
        Assert.Equal("ok", Result(Assert.Single(await MotLanAsync(ten, Query()))).Code);

        await sv.StopAsync();
        await sv.StopAsync();
        using var c = new NamedPipeClientStream(".", ten, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Assert.ThrowsAnyAsync<Exception>(() => c.ConnectAsync(500));   // hết giờ nối — không còn server
        await sv.DisposeAsync();
    }

    /// <summary>
    /// <b>Pipe chỉ cho CHÍNH user này</b> (<c>PipeOptions.CurrentUserOnly</c>) — kể cả cùng máy, user khác / tiến trình không phải user này không được nối (không có cổng mạng nào khác).
    /// Đo bằng ACL THẬT của pipe: mọi ACE "cho phép" chỉ được trỏ tới SID của user hiện tại; không có Everyone / Users / Authenticated Users. Bỏ cờ <c>CurrentUserOnly</c> thì ACL mặc định của
    /// pipe có thêm các nhóm đó và test này đỏ.
    /// </summary>
    [Fact]
    public async Task Pipe_ChiChoUserHienTai_AclKhongCoNhomKhac()
    {
        var ten = TenRieng();
        await using var sv = new MoShopPipeServer(ten, new XuLyGia(), hanDoc: HanDocRongRai);
        sv.Start();

        using var c = new NamedPipeClientStream(".", ten, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);   // GENERIC_READ gồm READ_CONTROL ⇒ đọc được DACL
        await c.ConnectAsync(2000);

        var toi = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var ace = c.GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
            .Cast<System.IO.Pipes.PipeAccessRule>()
            .Where(r => r.AccessControlType == System.Security.AccessControl.AccessControlType.Allow)
            .ToList();
        Assert.NotEmpty(ace);
        Assert.All(ace, r => Assert.Equal(toi, r.IdentityReference));
        Assert.DoesNotContain(ace, r => r.IdentityReference.Value is "S-1-1-0" or "S-1-5-11" or "S-1-5-32-545");   // Everyone · Authenticated Users · BUILTINUsers
    }

    [Fact]
    public async Task HaiServerCungTen_CaiThaiHaiKhongDungDuoc_AppThuHaiChayTiepKhongCoMoShop()
    {
        var ten = TenRieng();
        await using var thu1 = new MoShopPipeServer(ten, new XuLyGia(), hanDoc: HanDocRongRai);
        thu1.Start();

        await using var thu2 = new MoShopPipeServer(ten, new XuLyGia(), hanDoc: HanDocRongRai);
        Assert.ThrowsAny<Exception>(() => thu2.Start());   // FirstPipeInstance: nơi gọi (OrdersModuleHost) ghi log, không chết
        Assert.Equal("ok", Result(Assert.Single(await MotLanAsync(ten, Query()))).Code);   // server thứ nhất không bị ảnh hưởng
    }
}
