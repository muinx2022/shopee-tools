using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.Proxy;

namespace Shopee.Core.Workspace.Tests.Proxy;

public sealed class SharedProxyLeaseManagerTests
{
    private sealed class FakeClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan d) => UtcNow += d;
    }

    private sealed class FakeKiotHandler : HttpMessageHandler
    {
        public Func<string, string, FakeClock, HttpResponseMessage> Responder { get; set; } =
            (_, _, _) => Json(new { success = false, error = "UNSET", message = "unset" });

        public FakeClock Clock { get; set; } = new();
        public ConcurrentQueue<(string Action, string Key)> Calls { get; } = new();

        public int CountCalls(string action, string? key = null) =>
            Calls.Count(c => c.Action == action && (key is null || c.Key == key));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var action = uri.AbsolutePath.EndsWith("/new", StringComparison.OrdinalIgnoreCase) ? "new" : "current";
            var key = "";
            foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2 && kv[0] == "key")
                    key = Uri.UnescapeDataString(kv[1]);
            }
            Calls.Enqueue((action, key));
            var resp = Responder(action, key, Clock);
            resp.Headers.Date = Clock.UtcNow;
            return Task.FromResult(resp);
        }

        public static HttpResponseMessage Json(object payload, HttpStatusCode code = HttpStatusCode.OK) =>
            new(code)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            };

        public static HttpResponseMessage OkProxy(string host, int port, string ip, long nextMs, int? ttl = null)
        {
            var data = new Dictionary<string, object?>
            {
                ["host"] = host,
                ["httpPort"] = port,
                ["socks5Port"] = port + 1,
                ["http"] = $"{host}:{port}",
                ["socks5"] = $"{host}:{port + 1}",
                ["realIpAddress"] = ip,
                ["nextRequestAt"] = nextMs,
            };
            if (ttl is not null) data["ttl"] = ttl.Value;
            return Json(new { success = true, data });
        }
    }

    private static (SharedProxyLeaseManager Mgr, FakeClock Clock, FakeKiotHandler Handler) Create(
        IEnumerable<string> entries,
        Func<string, string, FakeClock, HttpResponseMessage> responder,
        SharedProxyLeaseOptions? options = null)
    {
        var clock = new FakeClock();
        var handler = new FakeKiotHandler { Clock = clock, Responder = responder };
        var http = new HttpClient(handler);
        var api = new SellerKiotApi(http);
        var mgr = new SharedProxyLeaseManager(
            new SharedProxyConfig { Entries = entries.ToList(), Region = "random", ProxyType = "http" },
            api,
            options ?? new SharedProxyLeaseOptions { MonitorInterval = TimeSpan.FromMilliseconds(50) },
            clock: () => clock.UtcNow,
            delay: (_, _) => Task.CompletedTask);
        return (mgr, clock, handler);
    }

    [Fact]
    public async Task XoayVongShop_GiuIpConHan_KhongChoCooldown()
    {
        var seq = new Dictionary<string, int>();
        var (mgr, clock, handler) = Create(["KEY_ONE", "KEY_TWO"], (action, key, clk) =>
        {
            var next = (clk.UtcNow + TimeSpan.FromMinutes(3)).ToUnixTimeMilliseconds();
            if (action == "current")
                return FakeKiotHandler.OkProxy(key == "KEY_ONE" ? "1.1.1.1" : "2.2.2.2", 8080, key == "KEY_ONE" ? "1.1.1.1" : "2.2.2.2", next, ttl: 1500);

            seq[key] = seq.GetValueOrDefault(key) + 1;
            return FakeKiotHandler.OkProxy("9.9.9.9", 8080, "9.9.9.9", next, ttl: 1800);
        });
        using var _ = mgr;

        var picks = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            var r = await mgr.AcquireNextShopSlotAsync();
            Assert.True(r.Ok, r.Error);
            picks.Add(r.SlotIndex);
        }

        Assert.Equal([0, 1, 0, 1, 0], picks);
        Assert.Equal(1, handler.CountCalls("current", "KEY_ONE"));
        Assert.Equal(1, handler.CountCalls("current", "KEY_TWO"));
        Assert.Equal(0, handler.CountCalls("new"));
    }

    [Fact]
    public async Task LanDauCurrentQuaCooldownKhongTtl_GoiNewNgay_ConTrongCooldownThiGiuCurrent()
    {
        var (mgr, clock, handler) = Create(["KEY_OLD", "KEY_FRESH"], (action, key, clk) =>
        {
            if (key == "KEY_OLD")
            {
                var past = (clk.UtcNow - TimeSpan.FromMinutes(10)).ToUnixTimeMilliseconds();
                var future = (clk.UtcNow + TimeSpan.FromMinutes(5)).ToUnixTimeMilliseconds();
                return action == "current"
                    ? FakeKiotHandler.OkProxy("1.0.0.1", 8080, "1.0.0.1", past)
                    : FakeKiotHandler.OkProxy("1.0.0.2", 8080, "1.0.0.2", future);
            }
            else
            {
                var future = (clk.UtcNow + TimeSpan.FromMinutes(3)).ToUnixTimeMilliseconds();
                return FakeKiotHandler.OkProxy("2.0.0.1", 8080, "2.0.0.1", future);
            }
        });
        using var _ = mgr;

        var rOld = await mgr.AcquireNextShopSlotAsync();
        Assert.True(rOld.Ok);
        Assert.Equal("1.0.0.2", rOld.Lease!.Host);
        Assert.Equal(1, handler.CountCalls("new", "KEY_OLD"));

        var rFresh = await mgr.AcquireNextShopSlotAsync();
        Assert.True(rFresh.Ok);
        Assert.Equal("2.0.0.1", rFresh.Lease!.Host);
        Assert.Equal(0, handler.CountCalls("new", "KEY_FRESH"));
    }

    [Fact]
    public async Task TuDongRenewPhut27_VaPhatSlotLeaseUpdated()
    {
        var n = 0;
        var (mgr, clock, handler) = Create(["KEY_30M"], (action, _, clk) =>
        {
            var next = (clk.UtcNow - TimeSpan.FromMinutes(1)).ToUnixTimeMilliseconds();
            if (action == "current")
                return FakeKiotHandler.Json(new { success = false, error = "PROXY_NOT_FOUND_BY_KEY", message = "not found" });

            n++;
            return FakeKiotHandler.OkProxy($"10.0.0.{n}", 8080, $"10.0.0.{n}", next);
        });
        using var _ = mgr;

        var events = new List<(int Slot, string Host)>();
        mgr.SlotLeaseUpdated += (s, l) => events.Add((s, l.Host));

        var first = await mgr.AcquireNextShopSlotAsync();
        Assert.True(first.Ok);
        Assert.Equal("10.0.0.1", first.Lease!.Host);

        // Phut 26 (con 4 phut > 3 phut) -> chua renew
        clock.Advance(TimeSpan.FromMinutes(26));
        var still = await mgr.EnsureSlotLeaseAsync(0);
        Assert.True(still.Ok);
        Assert.Equal("10.0.0.1", still.Lease!.Host);
        Assert.Equal(1, handler.CountCalls("new"));

        // Phut 27 (con 3 phut <= 3 phut) -> renew sang IP moi
        clock.Advance(TimeSpan.FromMinutes(1));
        var renewed = await mgr.EnsureSlotLeaseAsync(0);
        Assert.True(renewed.Ok);
        Assert.Equal("10.0.0.2", renewed.Lease!.Host);
        Assert.Equal(2, handler.CountCalls("new"));
        Assert.Contains(events, e => e.Slot == 0 && e.Host == "10.0.0.2");
    }

    [Fact]
    public async Task KeyChet_BoQuaSangKeySong_ToanBoChetBaoLoiKhongLoFullKey()
    {
        var (mgr1, _, _) = Create(["SECRET_DEAD_KEY_1234", "ALIVE_KEY_5678"], (action, key, clk) =>
        {
            if (key == "SECRET_DEAD_KEY_1234")
                return FakeKiotHandler.Json(new { success = false, error = "KEY_EXPIRED", message = "Key đã hết hạn" });

            return FakeKiotHandler.OkProxy("3.3.3.3", 8080, "3.3.3.3", (clk.UtcNow + TimeSpan.FromMinutes(2)).ToUnixTimeMilliseconds(), ttl: 1600);
        });
        using var _1 = mgr1;

        var ok = await mgr1.AcquireNextShopSlotAsync();
        Assert.True(ok.Ok);
        Assert.Equal(1, ok.SlotIndex);
        Assert.Equal("3.3.3.3", ok.Lease!.Host);

        var (mgr2, _, _) = Create(["SUPER_FULL_KEY_ABCD"], (_, _, _) =>
            FakeKiotHandler.Json(new { success = false, error = "KEY_EXPIRED", message = "Key đã hết hạn" }));
        using var _2 = mgr2;

        var fail = await mgr2.AcquireNextShopSlotAsync();
        Assert.False(fail.Ok);
        Assert.NotNull(fail.Error);
        Assert.DoesNotContain("SUPER_FULL_KEY_ABCD", fail.Error);
        Assert.Contains("…ABCD", fail.Error);
    }

    [Fact]
    public async Task TryRenewOnFailureAsync_DongThoiNhieuLuong_ChiGoiNewDungMotLan()
    {
        var n = 0;

        // Dung handler co delay nho de ep cac luong cung vao cua TryRenewOnFailureAsync
        var realClock = new FakeClock();
        var realHandler = new FakeKiotHandler
        {
            Clock = realClock,
            Responder = (action, _, clk) =>
            {
                if (action == "current")
                {
                    if (n == 0)
                        return FakeKiotHandler.OkProxy("4.4.4.1", 8080, "4.4.4.1", (clk.UtcNow - TimeSpan.FromMinutes(1)).ToUnixTimeMilliseconds(), ttl: 1000);
                    return FakeKiotHandler.OkProxy("4.4.4.2", 8080, "4.4.4.2", (clk.UtcNow + TimeSpan.FromMinutes(5)).ToUnixTimeMilliseconds(), ttl: 1800);
                }
                Thread.Sleep(50);
                Interlocked.Increment(ref n);
                return FakeKiotHandler.OkProxy("4.4.4.2", 8080, "4.4.4.2", (clk.UtcNow + TimeSpan.FromMinutes(5)).ToUnixTimeMilliseconds(), ttl: 1800);
            }
        };
        using var http = new HttpClient(realHandler);
        using var realMgr = new SharedProxyLeaseManager(
            new SharedProxyConfig { Entries = ["KEY_CONC"] },
            new SellerKiotApi(http),
            clock: () => realClock.UtcNow,
            delay: (_, _) => Task.CompletedTask);

        var init = await realMgr.AcquireNextShopSlotAsync();
        Assert.True(init.Ok);
        var failedLease = init.Lease!;

        var tasks = Enumerable.Range(0, 6)
            .Select(_ => realMgr.TryRenewOnFailureAsync(0, failedLease))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal("4.4.4.2", r?.Host));
        Assert.Equal(1, realHandler.CountCalls("new", "KEY_CONC"));
    }

    [Fact]
    public async Task TtcCooldown120s_KhongDuocXemLaTtl_Ttl1700DuocDungDung()
    {
        var (mgr, clock, handler) = Create(["KEY_TTC", "KEY_TTL"], (action, key, clk) =>
        {
            var futureCooldown = (clk.UtcNow + TimeSpan.FromSeconds(120)).ToUnixTimeMilliseconds();
            var data = new Dictionary<string, object?>
            {
                ["host"] = key == "KEY_TTC" ? "5.5.5.1" : "6.6.6.1",
                ["httpPort"] = 8080,
                ["socks5Port"] = 8081,
                ["http"] = key == "KEY_TTC" ? "5.5.5.1:8080" : "6.6.6.1:8080",
                ["socks5"] = key == "KEY_TTC" ? "5.5.5.1:8081" : "6.6.6.1:8081",
                ["realIpAddress"] = key == "KEY_TTC" ? "5.5.5.1" : "6.6.6.1",
                ["nextRequestAt"] = futureCooldown,
                ["ttc"] = 120,
            };
            if (key == "KEY_TTL") data["ttl"] = 1700;
            return FakeKiotHandler.Json(new { success = true, data });
        });
        using var _ = mgr;

        var rTtc = await mgr.AcquireNextShopSlotAsync();
        Assert.True(rTtc.Ok);
        var rTtl = await mgr.AcquireNextShopSlotAsync();
        Assert.True(rTtl.Ok);

        // Sau 5 phút: KEY_TTC (chỉ có ttc=120, dùng hạn bảo thủ 24 phút) vẫn còn sống, KHÔNG gọi /new.
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await mgr.EnsureSlotLeaseAsync(0)).Ok);
        Assert.True((await mgr.EnsureSlotLeaseAsync(1)).Ok);
        Assert.Equal(0, handler.CountCalls("new"));

        // Sau 26 phút tổng: KEY_TTL (1700s = 28m20s, còn 2m20s <= 3m) đã tới vùng renew; KEY_TTC (24m) cũng hết hạn.
        clock.Advance(TimeSpan.FromMinutes(21));
        Assert.True((await mgr.EnsureSlotLeaseAsync(1)).Ok);
        Assert.Equal(1, handler.CountCalls("new", "KEY_TTL"));
    }

    [Fact]
    public async Task MonitorTick_Slot0CooldownKhongChanSlot1_VaKhongBlockEnsureSlot0()
    {
        var n0 = 0;
        var n1 = 0;
        var (mgr, clock, handler) = Create(["KEY_S0", "KEY_S1"], (action, key, clk) =>
        {
            if (action == "current")
                return FakeKiotHandler.Json(new { success = false, error = "PROXY_NOT_FOUND_BY_KEY", message = "not found" });

            if (key == "KEY_S0")
            {
                n0++;
                // Lần đầu cấp: đặt nextRequestAt xa 29 phút để tại phút 27 vẫn còn cooldown 2 phút.
                var next0 = (clk.UtcNow + (n0 == 1 ? TimeSpan.FromMinutes(29) : TimeSpan.FromMinutes(2))).ToUnixTimeMilliseconds();
                return FakeKiotHandler.OkProxy($"7.0.0.{n0}", 8080, $"7.0.0.{n0}", next0);
            }
            n1++;
            var next1 = (clk.UtcNow - TimeSpan.FromMinutes(1)).ToUnixTimeMilliseconds();
            return FakeKiotHandler.OkProxy($"8.0.0.{n1}", 8080, $"8.0.0.{n1}", next1);
        });
        using var _ = mgr;

        Assert.True((await mgr.EnsureSlotLeaseAsync(0)).Ok);
        Assert.True((await mgr.EnsureSlotLeaseAsync(1)).Ok);

        clock.Advance(TimeSpan.FromMinutes(27));
        await mgr.RunMonitorTickAsync();

        // Slot 1 được gia hạn ngay mà không bị cooldown của Slot 0 chặn.
        Assert.Equal(2, handler.CountCalls("new", "KEY_S1"));
        Assert.Equal(1, handler.CountCalls("new", "KEY_S0"));

        // EnsureSlotLeaseAsync(0) trả ngay lease hiện hành còn sống của Slot 0 (không ngủ chờ 2 phút).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var s0 = await mgr.EnsureSlotLeaseAsync(0);
        sw.Stop();
        Assert.True(s0.Ok);
        Assert.Equal("7.0.0.1", s0.Lease!.Host);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
    }
}
