using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>
/// Plan 2026-12-01 mục 3 — nửa CLIENT của hợp đồng "Mở shop": tên pipe, dòng yêu cầu, đọc dòng trả lời (cùng bộ JSON mẫu <c>MauMoShop/mo-shop-v1.json</c> với
/// phía app check đơn), và client thật nói chuyện với một server pipe GIẢ có TÊN RIÊNG (không bao giờ dùng tên pipe thật của app check đơn).
/// </summary>
public sealed class MoShopClientTests
{
    private static JsonNode Sample()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "MauMoShop", "mo-shop-v1.json");
        return JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))!;
    }

    private static IEnumerable<(string Name, JsonObject Json)> Items(string key) =>
        Sample()[key]!.AsArray().Select(n => (n!["name"]!.GetValue<string>(), n["json"]!.AsObject()));

    // ─────────────── bộ JSON mẫu: tên pipe, yêu cầu, tiến độ, kết quả ───────────────

    [Fact]
    public void TenPipe_TheoSid_KhopMau_VaDungKhuon()
    {
        foreach (var n in Sample()["pipe"]!.AsArray())
        {
            var sid = n!["sid"]!.GetValue<string>();
            var expect = n["pipeName"]!.GetValue<string>();
            Assert.Equal(expect, MoShopWire.PipeNameFor(sid));
            Assert.Matches(@"^ShopeeCheckDon\.MoShop\.v1\.[0-9A-F]{16}$", expect);
        }
        Assert.NotEqual(MoShopWire.PipeNameFor("S-1-5-21-1-2-3-1001"), MoShopWire.PipeNameFor("S-1-5-21-1-2-3-1002"));
    }

    [Fact]
    public void YeuCau_GhiDungTungTruong_KhopMau()
    {
        var any = false;
        foreach (var (name, json) in Items("requests"))
        {
            any = true;
            var req = new MoShopRequest(json["op"]!.GetValue<string>(), json["sellerShopId"]!.GetValue<long>(),
                json["ordersUsername"]?.GetValue<string>(), json["ordersName"]?.GetValue<string>());
            var line = MoShopWire.SerializeRequest(req);
            Assert.DoesNotContain('\n', line);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(line), json), $"{name}: {line}");
            // Trường null phải ghi rõ "null" (không bỏ qua) như hợp đồng.
            foreach (var key in new[] { "ordersUsername", "ordersName" })
                Assert.True(JsonNode.Parse(line)!.AsObject().ContainsKey(key), $"{name}: thiếu {key}");
        }
        Assert.True(any);
    }

    [Fact]
    public void YeuCau_FactoryQueryVaOpen_DatDungOp()
    {
        Assert.Equal("query", MoShopRequest.Query(5, "u", "n").Op);
        Assert.Equal("open", MoShopRequest.Open(5, null, null).Op);
        var o = JsonNode.Parse(MoShopWire.SerializeRequest(MoShopRequest.Open(5, null, null)))!.AsObject();
        Assert.Equal(1, o["v"]!.GetValue<int>());
        Assert.Null(o["ordersUsername"]);
    }

    [Fact]
    public void KetQua_DocDungTungTruong_KhopMau_TruongLaBiBoQua()
    {
        var n = 0;
        foreach (var (name, json) in Items("results"))
        {
            n++;
            var (kind, _, r) = MoShopWire.ParseLine(json.ToJsonString());
            Assert.Equal(MoShopWire.LineKind.Result, kind);
            Assert.NotNull(r);
            Assert.Equal(json["ok"]!.GetValue<bool>(), r!.Ok);
            Assert.Equal(json["code"]!.GetValue<string>(), r.Code);
            Assert.Equal(json["message"]?.GetValue<string>() ?? "", r.Message);
            Assert.Equal(json["entry"]?.GetValue<string>(), r.Entry);
            Assert.Equal(json["account"]?.GetValue<string>(), r.Account);
            Assert.Equal(json["stopsCheck"]?.GetValue<bool>() ?? false, r.StopsCheck);
            Assert.Equal(json["closesWindow"]?.GetValue<bool>() ?? false, r.ClosesWindow);
            // windowOpen: true / false khi đúng kiểu bool; thiếu, null hoặc sai kiểu → null ("không rõ", xử lý như cũ).
            bool? wo = json["windowOpen"] is JsonValue jv && jv.TryGetValue<bool>(out var b) ? b : null;
            Assert.True(wo == r.WindowOpen, $"{name}: windowOpen {r.WindowOpen} ≠ {wo}");
            // pendingRun: chuỗi "HH:mm" đúng dạng; running: bool — thiếu / null / sai kiểu / sai dạng → null (như server cũ).
            string? pr = json["pendingRun"] is JsonValue pv && pv.TryGetValue<string>(out var ps) && System.Text.RegularExpressions.Regex.IsMatch(ps, @"^\d{1,2}:\d{2}$") ? ps : null;
            Assert.Equal(pr, r.PendingRun);
            bool? run = json["running"] is JsonValue rv && rv.TryGetValue<bool>(out var rb) ? rb : null;
            Assert.True(run == r.Running, $"{name}: running {r.Running} ≠ {run}");
            _ = name;
        }
        Assert.True(n >= 14);
    }

    [Fact]
    public void WindowOpen_MauPhuDuBaGiaTri_ThieuVaNullDeuLaKhongRo()
    {
        var by = Items("results").ToDictionary(i => i.Name, i => MoShopWire.ParseLine(i.Json.ToJsonString()).Result!);
        Assert.True(by["ok-truc-tiep"].WindowOpen);
        Assert.False(by["ok-cua-so-da-dong"].WindowOpen);
        Assert.False(by["wrong-shop"].WindowOpen);
        Assert.Null(by["cancelled"].WindowOpen);                                          // null tường minh
        Assert.Null(by["busy"].WindowOpen);                                               // thiếu trường
        Assert.Null(by["toi-thieu-chi-co-bat-buoc"].WindowOpen);
        Assert.Null(by["window-open-sai-kieu-bi-coi-la-khong-ro"].WindowOpen);            // sai kiểu: không ném, coi như không rõ
    }

    [Fact]
    public void PendingRunVaRunning_MauPhuDuCacTruongHop_ServerCuHoacSaiKieuThiNhuCu()
    {
        var by = Items("results").ToDictionary(i => i.Name, i => MoShopWire.ParseLine(i.Json.ToJsonString()).Result!);
        Assert.Equal(("14:30", false), (by["ok-query-chi-co-luot-hen"].PendingRun, by["ok-query-chi-co-luot-hen"].Running));
        Assert.Equal(("9:05", true), (by["ok-query-dang-chay-va-co-luot-hen"].PendingRun, by["ok-query-dang-chay-va-co-luot-hen"].Running));
        Assert.Equal((null, true), (by["ok-query-dang-chay-khong-hen"].PendingRun, by["ok-query-dang-chay-khong-hen"].Running));      // null tường minh
        Assert.Equal((null, false), (by["ok-query-khong-dung-gi"].PendingRun, by["ok-query-khong-dung-gi"].Running));
        Assert.Equal((null, null), (by["ok-query-server-cu-khong-co-hai-truong"].PendingRun, by["ok-query-server-cu-khong-co-hai-truong"].Running));   // thiếu
        Assert.Equal((null, null), (by["ok-query-hai-truong-sai-kieu-hoac-sai-dang"].PendingRun, by["ok-query-hai-truong-sai-kieu-hoac-sai-dang"].Running));   // sai kiểu: không ném
        Assert.Null(by["ok-query-gio-hen-sai-dang"].PendingRun);                                                                      // chuỗi lạ không được lọt vào giao diện
        Assert.False(by["ok-query-gio-hen-sai-dang"].Running);
    }

    [Fact]
    public void KetQuaMau_PhuDuMuoiBonMaCuaHopDong()
    {
        string[] contract =
        [
            "ok", "opened-unverified", "highlighted", "at-picker", "not-found", "ambiguous", "wrong-shop", "busy", "flash", "captcha",
            "need-login", "cancelled", "error", "bad-request",
        ];
        var codes = Items("results").Select(i => i.Json["code"]!.GetValue<string>()).ToHashSet();
        foreach (var c in contract) Assert.Contains(c, codes);
        // Hằng của client trùng đúng danh sách hợp đồng (không thừa, không thiếu).
        string[] constants =
        [
            MoShopCodes.Ok, MoShopCodes.OpenedUnverified, MoShopCodes.Highlighted, MoShopCodes.AtPicker, MoShopCodes.NotFound, MoShopCodes.Ambiguous,
            MoShopCodes.WrongShop, MoShopCodes.Busy, MoShopCodes.Flash, MoShopCodes.Captcha, MoShopCodes.NeedLogin, MoShopCodes.Cancelled,
            MoShopCodes.Error, MoShopCodes.BadRequest,
        ];
        Assert.Equal(contract.OrderBy(x => x), constants.OrderBy(x => x));
    }

    [Fact]
    public void TienDo_DocDungMessage_TruongLaBiBoQua()
    {
        foreach (var (_, json) in Items("progress"))
        {
            var (kind, message, r) = MoShopWire.ParseLine(json.ToJsonString());
            Assert.Equal(MoShopWire.LineKind.Progress, kind);
            Assert.Null(r);
            Assert.Equal(json["message"]!.GetValue<string>(), message);
        }
    }

    [Theory]
    [InlineData("không phải json")]
    [InlineData("[1,2]")]
    [InlineData("{\"type\":\"result\",\"ok\":true,\"code\":\"ok\"}")]                                 // thiếu v
    [InlineData("{\"v\":2,\"type\":\"result\",\"ok\":true,\"code\":\"ok\"}")]                         // v khác 1
    [InlineData("{\"v\":1,\"type\":\"result\",\"code\":\"ok\"}")]                                    // thiếu ok
    [InlineData("{\"v\":1,\"type\":\"result\",\"ok\":true}")]                                         // thiếu code
    [InlineData("{\"v\":1,\"type\":\"result\",\"ok\":\"true\",\"code\":\"ok\"}")]                     // ok không phải bool
    [InlineData("{\"v\":1,\"type\":\"la\",\"message\":\"x\"}")]                                       // type lạ
    [InlineData("{\"v\":1,\"message\":\"x\"}")]                                                       // thiếu type
    public void DongHong_BiTuChoi(string line) =>
        Assert.Throws<InvalidDataException>(() => MoShopWire.ParseLine(line));

    // ─────────────── client thật ↔ server pipe giả (tên riêng) ───────────────

    private static string NewPipeName() => "ShopeeUploadTest.MoShop." + Guid.NewGuid().ToString("N");

    private static MoShopClient NewClient(string pipe) => new(pipe)
    {
        ConnectTimeout = TimeSpan.FromMilliseconds(2000),
        QueryTimeout = TimeSpan.FromSeconds(5),
        OpenTimeout = TimeSpan.FromSeconds(5),
    };

    /// <summary>Server giả MỘT kết nối: nhận một dòng yêu cầu rồi chạy kịch bản.</summary>
    private sealed class FakeServer : IAsyncDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly CancellationTokenSource _cts = new();
        public Task Done { get; }
        public string? ReceivedLine { get; private set; }
        public byte[] ReceivedBytes { get; private set; } = [];

        public FakeServer(string name, Func<NamedPipeServerStream, Task> script)
        {
            _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            Done = Run(script);
        }

        private async Task Run(Func<NamedPipeServerStream, Task> script)
        {
            try
            {
                await _pipe.WaitForConnectionAsync(_cts.Token);
                var buf = new List<byte>();
                var one = new byte[1];
                while (await _pipe.ReadAsync(one, _cts.Token) == 1)
                {
                    buf.Add(one[0]);
                    if (one[0] == (byte)'\n') break;
                }
                ReceivedBytes = buf.ToArray();
                ReceivedLine = Encoding.UTF8.GetString(ReceivedBytes);
                await script(_pipe);
                _pipe.WaitForPipeDrain();                    // kịch bản xong = server đóng kết nối (sau khi client kịp nhận hết)
                _pipe.Disconnect();
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (InvalidOperationException) { }
        }

        public static Task Send(Stream s, string line) => s.WriteAsync(Encoding.UTF8.GetBytes(line + "\n")).AsTask();

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { await Done.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            _pipe.Dispose();
        }
    }

    [Fact]
    public async Task Query_GuiDungMotDongKetThucXuongDong_NhanKetQuaMau()
    {
        var pipe = NewPipeName();
        var (_, req) = Items("requests").First(i => i.Name == "query-ghep-day-du");
        var (_, res) = Items("results").First(i => i.Name == "ok-query-subacc-dung-check-don");
        await using var server = new FakeServer(pipe, s => FakeServer.Send(s, res.ToJsonString()));

        var r = await NewClient(pipe).QueryAsync(new MoShopRequest("query", req["sellerShopId"]!.GetValue<long>(), "sub.a", "Shop A"));

        Assert.EndsWith("\n", server.ReceivedLine);
        Assert.Equal(1, server.ReceivedBytes.Count(b => b == (byte)'\n'));                     // đúng MỘT dòng
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(server.ReceivedLine!.TrimEnd('\n')), req));
        Assert.True(server.ReceivedBytes.Length <= MoShopWire.MaxLineBytes + 1);
        Assert.True(r.Ok);
        Assert.Equal("ok", r.Code);
        Assert.Equal("subacc", r.Entry);
        Assert.Equal("sub.a", r.Account);
        Assert.True(r.StopsCheck);
        Assert.False(r.ClosesWindow);
    }

    [Fact]
    public async Task Open_TienDoDenTruocKetQua_DungThuTu_NhieuDongTrongMotLanGhi()
    {
        var pipe = NewPipeName();
        var progress = Items("progress").Select(i => i.Json.ToJsonString()).ToList();
        var (_, res) = Items("results").First(i => i.Name == "highlighted");
        await using var server = new FakeServer(pipe, s =>
            // Ba dòng dính liền trong một lần ghi: client phải tách đúng từng dòng.
            s.WriteAsync(Encoding.UTF8.GetBytes(string.Join("\n", progress.Append(res.ToJsonString())) + "\n")).AsTask());
        var got = new List<string>();

        var r = await NewClient(pipe).OpenAsync(MoShopRequest.Open(214522044, "sub.a", "Shop A"), got.Add);

        Assert.Equal(["Đang mượn hồ sơ Brave của app check đơn…", "Chờ đăng nhập \"sub.a\" (còn 14 phút)", "Đã tới trang chọn shop"], got);   // dòng message rỗng bị bỏ
        Assert.Equal("highlighted", r.Code);
        Assert.True(r.Ok);
        Assert.Contains("\"op\":\"open\"", server.ReceivedLine);
    }

    [Fact]
    public async Task KhongCoServer_NotRunning_NhanhTheoHanNoi()
    {
        var client = new MoShopClient(NewPipeName()) { ConnectTimeout = TimeSpan.FromMilliseconds(150) };
        var t0 = DateTime.UtcNow;

        var r = await client.QueryAsync(MoShopRequest.Query(1, null, null));

        Assert.Equal(MoShopCodes.NotRunning, r.Code);
        Assert.False(r.Ok);
        Assert.True(DateTime.UtcNow - t0 < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ServerGuiDongHong_BadReply()
    {
        var pipe = NewPipeName();
        await using var server = new FakeServer(pipe, s => FakeServer.Send(s, "đây không phải json"));
        var r = await NewClient(pipe).QueryAsync(MoShopRequest.Query(1, null, null));
        Assert.Equal(MoShopCodes.BadReply, r.Code);
        Assert.False(r.Ok);
    }

    [Fact]
    public async Task ServerGuiDongKhacPhienBan_BadReply()
    {
        var pipe = NewPipeName();
        await using var server = new FakeServer(pipe, s => FakeServer.Send(s, "{\"v\":2,\"type\":\"result\",\"ok\":true,\"code\":\"ok\"}"));
        var r = await NewClient(pipe).QueryAsync(MoShopRequest.Query(1, null, null));
        Assert.Equal(MoShopCodes.BadReply, r.Code);
    }

    [Fact]
    public async Task ServerGuiDongQua8KB_BadReply_KhongDocVoHan()
    {
        var pipe = NewPipeName();
        var big = "{\"v\":1,\"type\":\"progress\",\"message\":\"" + new string('x', MoShopWire.MaxLineBytes + 100) + "\"}";
        await using var server = new FakeServer(pipe, s => FakeServer.Send(s, big));
        var r = await NewClient(pipe).OpenAsync(MoShopRequest.Open(1, null, null), null);
        Assert.Equal(MoShopCodes.BadReply, r.Code);
    }

    [Fact]
    public async Task ServerGuiMotDongKhongCoXuongDongRoiDong_NoReply()
    {
        var pipe = NewPipeName();
        await using var server = new FakeServer(pipe, s => s.WriteAsync(Encoding.UTF8.GetBytes("{\"v\":1,\"type\":\"result\",\"ok\":true,\"code\":\"ok\"}")).AsTask());
        var r = await NewClient(pipe).QueryAsync(MoShopRequest.Query(1, null, null));
        Assert.Equal(MoShopCodes.NoReply, r.Code);
    }

    [Fact]
    public async Task ServerDongKhiChuaTraKetQua_NoReply_ChiCoTienDo()
    {
        var pipe = NewPipeName();
        await using var server = new FakeServer(pipe, s => FakeServer.Send(s, "{\"v\":1,\"type\":\"progress\",\"message\":\"đang làm\"}"));
        var got = new List<string>();
        var r = await NewClient(pipe).OpenAsync(MoShopRequest.Open(1, null, null), got.Add);
        Assert.Equal(["đang làm"], got);
        Assert.Equal(MoShopCodes.NoReply, r.Code);
    }

    [Fact]
    public async Task ServerIm_QuaHan_Timeout()
    {
        var pipe = NewPipeName();
        var hold = new TaskCompletionSource();
        await using var server = new FakeServer(pipe, _ => hold.Task);
        var client = new MoShopClient(pipe) { ConnectTimeout = TimeSpan.FromSeconds(2), QueryTimeout = TimeSpan.FromMilliseconds(300) };

        var r = await client.QueryAsync(MoShopRequest.Query(1, null, null));

        Assert.Equal(MoShopCodes.Timeout, r.Code);
        hold.SetResult();
    }

    [Fact]
    public async Task NguoiGoiHuy_NemOperationCanceled_KhongPhaiKetQua()
    {
        var pipe = NewPipeName();
        var hold = new TaskCompletionSource();
        await using var server = new FakeServer(pipe, _ => hold.Task);
        using var cts = new CancellationTokenSource();
        var client = NewClient(pipe);

        var task = client.OpenAsync(MoShopRequest.Open(1, null, null), null, cts.Token);
        await Task.Delay(100);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        hold.SetResult();
    }

    [Fact]
    public async Task YeuCauQuaDai_KhongGui_BadRequestCucBo()
    {
        var client = new MoShopClient(NewPipeName()) { ConnectTimeout = TimeSpan.FromMilliseconds(100) };
        var r = await client.QueryAsync(MoShopRequest.Query(1, null, new string('a', MoShopWire.MaxLineBytes + 10)));
        Assert.Equal(MoShopCodes.BadRequest, r.Code);          // không có server mà vẫn BadRequest (chưa hề nối)
    }

    [Fact]
    public async Task TruongLaVaDongRongKhongLamHongLuong()
    {
        var pipe = NewPipeName();
        var (_, res) = Items("results").First(i => i.Name == "truong-la-bi-bo-qua");
        await using var server = new FakeServer(pipe, async s =>
        {
            await FakeServer.Send(s, "{\"v\":1,\"type\":\"progress\",\"message\":\"một\",\"zzz\":1}");
            await FakeServer.Send(s, res.ToJsonString());
        });
        var r = await NewClient(pipe).OpenAsync(MoShopRequest.Open(1, null, null), null);
        Assert.Equal("ok", r.Code);
        Assert.Equal("xong", r.Message);
    }

    [Fact]
    public async Task MoiKetNoiMotDong_NhieuLanNoiTiep()
    {
        var pipe = NewPipeName();
        for (var i = 0; i < 3; i++)
        {
            await using var server = new FakeServer(pipe, s => FakeServer.Send(s, "{\"v\":1,\"type\":\"result\",\"ok\":false,\"code\":\"busy\"}"));
            var r = await NewClient(pipe).QueryAsync(MoShopRequest.Query(5 + i, null, null));
            Assert.Equal("busy", r.Code);
            Assert.Contains($"\"sellerShopId\":{5 + i}", server.ReceivedLine);
        }
    }

    [Fact]
    public async Task ClientMacDinhDungTenPipeCuaUser_NhungTestKhongNoi()
    {
        // Chỉ kiểm tên được dựng đúng khuôn từ SID của user hiện tại — KHÔNG kết nối (tên thật thuộc app check đơn của user).
        Assert.Matches(@"^ShopeeCheckDon\.MoShop\.v1\.[0-9A-F]{16}$", MoShopWire.CurrentUserPipeName());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task DisabledClient_LuonNotRunning_KhongChamPipe()
    {
        var r1 = await DisabledMoShopClient.Instance.QueryAsync(MoShopRequest.Query(1, null, null));
        var r2 = await DisabledMoShopClient.Instance.OpenAsync(MoShopRequest.Open(1, null, null), null);
        Assert.Equal(MoShopCodes.NotRunning, r1.Code);
        Assert.Equal(MoShopCodes.NotRunning, r2.Code);
    }

    [Fact]
    public void DongJsonYeuCau_DuoiTamKB_VoiTenDaiHopLe()
    {
        var line = MoShopWire.SerializeRequest(MoShopRequest.Open(1, new string('u', 200), new string('é', 200)));
        Assert.True(Encoding.UTF8.GetByteCount(line) < MoShopWire.MaxLineBytes);
        using var doc = JsonDocument.Parse(line);
        Assert.Equal(200, doc.RootElement.GetProperty("ordersName").GetString()!.Length);
    }
}
