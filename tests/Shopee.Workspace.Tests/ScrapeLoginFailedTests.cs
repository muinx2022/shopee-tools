using System.Text.Json;
using OpenMultiBraveLauncherV3;
using Shopee.Core.Accounts;
using Shopee.Core.Harvest;
using Shopee.Modules.MultiBrave;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Modules.Accounts;
using Shopee.Workspace.Modules.Scrape;

namespace Shopee.Workspace.Tests;

/// <summary>Kiểm thử luồng đánh dấu Failed và loại bỏ khỏi list acc khi đăng nhập Shopee thất bại trong Scrape.</summary>
public sealed class ScrapeLoginFailedTests : IDisposable
{
    private readonly string _dir;

    public ScrapeLoginFailedTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ShopeeLoginFailedTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string Path_(string name) => Path.Combine(_dir, name);

    // ── AccountStore.MarkFailed ───────────────────────────────────────────────

    [Fact]
    public void AccountStore_MarkFailed_DisablesPersistsClearsCaptchaAndRaisesChanged()
    {
        var file = Path_("accounts.json");
        var store = new AccountStore(file);
        var acc1 = new ShopeeAccount { Id = "a1", Label = "acc1", ShopeeAccountLogin = "u1|p1|.shopee.vn=SPC_F=x", CaptchaUrl = "https://shopee.vn/verify" };
        var acc2 = new ShopeeAccount { Id = "a2", Label = "acc2", ShopeeAccountLogin = "u2|p2|.shopee.vn=SPC_F=y" };
        Assert.True(store.Add(acc1));
        Assert.True(store.Add(acc2));

        var changedCount = 0;
        store.Changed += () => changedCount++;

        Assert.True(store.MarkFailed("a1", "Failed: Sai tài khoản/mật khẩu"));
        Assert.Equal(1, changedCount);

        // Không còn trong danh sách "Còn dùng được" (!Disabled)
        var active = store.Accounts.Where(a => !a.Disabled).Select(a => a.Id).ToList();
        Assert.Equal(["a2"], active);

        // Nạp lại từ đĩa → vẫn giữ trạng thái Failed bền vững
        var reopened = new AccountStore(file);
        var failedAcc = reopened.Find("a1");
        Assert.NotNull(failedAcc);
        Assert.True(failedAcc!.Disabled);
        Assert.Equal("Failed: Sai tài khoản/mật khẩu", failedAcc.LastError);
        Assert.Null(failedAcc.CaptchaUrl);

        var okAcc = reopened.Find("a2");
        Assert.NotNull(okAcc);
        Assert.False(okAcc!.Disabled);
    }

    [Fact]
    public void AccountStore_MarkFailed_UnknownOrEmptyId_ReturnsFalseWithoutRaisingChanged()
    {
        var store = new AccountStore(Path_("accounts.json"));
        Assert.True(store.Add(new ShopeeAccount { Id = "a1", Label = "acc1" }));

        var changed = false;
        store.Changed += () => changed = true;

        Assert.False(store.MarkFailed("", "Failed"));
        Assert.False(store.MarkFailed("missing", "Failed"));
        Assert.False(changed);
    }

    // ── ShopeeSessionBootstrapper.ClassifyLoginPageState ──────────────────────

    [Theory]
    [InlineData("chrome-error://chromewebdata/", "", nameof(LoginPageProbeKind.NetworkError))]
    [InlineData("https://shopee.vn/verify/traffic/error?foo=1", "", nameof(LoginPageProbeKind.TrafficBlocked))]
    [InlineData("https://shopee.vn/verify/traffic", "Vui lòng thử lại", nameof(LoginPageProbeKind.TrafficBlocked))]
    [InlineData("https://shopee.vn/buyer/login", "Tên tài khoản của bạn hoặc Mật khẩu không đúng, vui lòng thử lại", nameof(LoginPageProbeKind.WrongCredentials))]
    [InlineData("https://shopee.vn/buyer/login", "Your account and/or password is incorrect, please try again", nameof(LoginPageProbeKind.WrongCredentials))]
    [InlineData("https://shopee.vn/buyer/login", "Mật khẩu sai, vui lòng thử lại", nameof(LoginPageProbeKind.WrongCredentials))]
    [InlineData("https://shopee.vn/buyer/login", "Tài khoản của bạn đã bị khóa", nameof(LoginPageProbeKind.AccountLocked))]
    [InlineData("https://shopee.vn/buyer/login", "This account has been banned.", nameof(LoginPageProbeKind.AccountLocked))]
    [InlineData("https://shopee.vn/verify/captcha", "", nameof(LoginPageProbeKind.VerifyOrCaptcha))]
    [InlineData("https://shopee.vn/buyer/login", "Vui lòng nhập mã xác minh OTP", nameof(LoginPageProbeKind.VerifyOrCaptcha))]
    [InlineData("https://shopee.vn/buyer/login", "", nameof(LoginPageProbeKind.Unknown))]
    public void ClassifyLoginPageState_DistinguishesAccountFailuresFromInfraAndTraffic(
        string url, string alert, string expectedName)
    {
        var expected = Enum.Parse<LoginPageProbeKind>(expectedName);
        var res = ShopeeSessionBootstrapper.ClassifyLoginPageState(url, alert);
        Assert.Equal(expected, res.Kind);
    }

    [Fact]
    public void ParseFillFormResult_HandlesOkFailureAndException()
    {
        using var okDoc = JsonDocument.Parse("""{"result":{"value":{"ok":true}}}""");
        var ok = ShopeeSessionBootstrapper.ParseFillFormResult(okDoc.RootElement);
        Assert.True(ok.Filled);
        Assert.Null(ok.Error);

        using var failDoc = JsonDocument.Parse("""{"result":{"value":{"ok":false,"message":"Không tìm thấy form login Shopee."}}}""");
        var fail = ShopeeSessionBootstrapper.ParseFillFormResult(failDoc.RootElement);
        Assert.False(fail.Filled);
        Assert.Equal("Không tìm thấy form login Shopee.", fail.Error);

        using var exDoc = JsonDocument.Parse("""{"exceptionDetails":{"text":"Uncaught"}}""");
        var ex = ShopeeSessionBootstrapper.ParseFillFormResult(exDoc.RootElement);
        Assert.False(ex.Filled);
        Assert.False(string.IsNullOrWhiteSpace(ex.Error));
    }

    // ── ScrapeRunner.Classify & ScrapeFailurePolicy.Decide ───────────────────

    [Theory]
    [InlineData("Sai tài khoản/mật khẩu")]
    [InlineData("Vướng OTP/xác minh/captcha khi đăng nhập")]
    [InlineData("Không đăng nhập được Shopee sau 90s (verify)")]
    public void Classify_LoginFailed_ProducesFailAccountEvenWhenMessageMentionsCaptchaOrVerify(string message)
    {
        var cfg = new InstanceConfig
        {
            LoginFailed = true,
            RunnerPhase = "error",
            LastRunnerMessage = message,
        };

        var chunk = ScrapeRunner.Classify(cfg);
        Assert.True(chunk.Errored);
        Assert.True(chunk.IsLoginFailed);
        Assert.False(chunk.IsCaptcha);
        Assert.Equal(ScrapeFailureAction.FailAccount,
            ScrapeFailurePolicy.Decide(chunk.Errored, chunk.IsCaptcha, chunk.IsLoginFailed, chunk.Reason));
        Assert.Equal("✘ Đăng nhập thất bại", ScrapeRunner.RowStatus(cfg));
    }

    [Fact]
    public void Classify_FleetWideProxyOrSinkFailure_StillStopsJobEvenIfLoginFailedFlagged()
    {
        var proxyCfg = new InstanceConfig
        {
            LoginFailed = true,
            RunnerPhase = "error",
            LastRunnerMessage = "KEY_EXPIRED: key hết hạn",
        };
        var proxyChunk = ScrapeRunner.Classify(proxyCfg);
        Assert.Equal(ScrapeFailureAction.StopJob,
            ScrapeFailurePolicy.Decide(proxyChunk.Errored, proxyChunk.IsCaptcha, proxyChunk.IsLoginFailed, proxyChunk.Reason));

        var sinkCfg = new InstanceConfig
        {
            LoginFailed = true,
            RunnerPhase = "error",
            LastRunnerMessage = HarvestSinkFailure.Prefix + " ổ đĩa đầy",
        };
        var sinkChunk = ScrapeRunner.Classify(sinkCfg);
        Assert.Equal(ScrapeFailureAction.StopJob,
            ScrapeFailurePolicy.Decide(sinkChunk.Errored, sinkChunk.IsCaptcha, sinkChunk.IsLoginFailed, sinkChunk.Reason));
    }

    [Fact]
    public void Classify_TransientLoginErrorOrTraffic_DoesNotFailAccount()
    {
        var netCfg = new InstanceConfig
        {
            LoginFailed = false,
            RunnerPhase = "error",
            LastRunnerMessage = "Lỗi mạng/proxy khi đăng nhập Shopee.",
        };
        var netChunk = ScrapeRunner.Classify(netCfg);
        Assert.False(netChunk.IsLoginFailed);
        Assert.Equal(ScrapeFailureAction.Cooldown,
            ScrapeFailurePolicy.Decide(netChunk.Errored, netChunk.IsCaptcha, netChunk.IsLoginFailed, netChunk.Reason));

        var trafficCfg = new InstanceConfig
        {
            LoginFailed = false,
            RunnerPhase = "traffic-switch",
            LastRunnerMessage = "Shopee chặn traffic khi đăng nhập — đổi tài khoản.",
        };
        var trafficChunk = ScrapeRunner.Classify(trafficCfg);
        Assert.False(trafficChunk.IsLoginFailed);
        Assert.False(trafficChunk.IsCaptcha);
        Assert.Equal(ScrapeFailureAction.Cooldown,
            ScrapeFailurePolicy.Decide(trafficChunk.Errored, trafficChunk.IsCaptcha, trafficChunk.IsLoginFailed, trafficChunk.Reason));
    }

    [Fact]
    public void ComputeNextStall_DoesNotIncrementOnFailAccount()
    {
        Assert.Equal(0, ScrapeRunner.ComputeNextStall(progressed: false, ScrapeFailureAction.FailAccount, currentStall: 0));
        Assert.Equal(2, ScrapeRunner.ComputeNextStall(progressed: false, ScrapeFailureAction.FailAccount, currentStall: 2));
        Assert.Equal(1, ScrapeRunner.ComputeNextStall(progressed: false, ScrapeFailureAction.Quarantine, currentStall: 0));
        Assert.Equal(1, ScrapeRunner.ComputeNextStall(progressed: false, ScrapeFailureAction.Cooldown, currentStall: 0));
        Assert.Equal(0, ScrapeRunner.ComputeNextStall(progressed: true, ScrapeFailureAction.Cooldown, currentStall: 2));
    }

    // ── SessionAccountPool.FailAccount ────────────────────────────────────────

    [Fact]
    public async Task SessionAccountPool_FailAccount_PermanentlyExcludesEvenAcrossWrapAroundAndReplaces()
    {
        var acc1 = new ShopeeAccount { Id = "p1", Label = "bad-login" };
        var acc2 = new ShopeeAccount { Id = "p2", Label = "captcha-acc" };
        var repl = new ShopeeAccount { Id = "p3", Label = "replacement" };
        var replaced = false;

        var pool = new ScrapeViewModel.SessionAccountPool(
            "Sheet1",
            [acc1, acc2],
            acquireReplacement: (exclude, _) =>
            {
                if (replaced || exclude.Contains(repl.Id)) return Task.FromResult<ShopeeAccount?>(null);
                replaced = true;
                return Task.FromResult<ShopeeAccount?>(repl);
            });

        // 1) Mượn p1 → login failed → loại vĩnh viễn + đánh dấu Disabled
        var s1 = await pool.BorrowAsync(CancellationToken.None);
        Assert.NotNull(s1);
        Assert.Equal("p1", s1!.Id);
        pool.FailAccount(s1);
        Assert.True(acc1.Disabled);
        Assert.DoesNotContain("p1", pool.ActiveFrameIds());

        // 2) Khung thiếu → BorrowAsync bù p3 từ kho (LastUsedTick=0) và cấp p3/p2
        var sNext = await pool.BorrowAsync(CancellationToken.None);
        Assert.NotNull(sNext);
        Assert.NotEqual("p1", sNext!.Id);
        pool.Quarantine(sNext);

        var sThird = await pool.BorrowAsync(CancellationToken.None);
        Assert.NotNull(sThird);
        Assert.NotEqual("p1", sThird!.Id);
        pool.Quarantine(sThird);

        // 3) Hết acc trong khung → _dropped.Clear() xoay vòng lại các acc bị Quarantine (p2/p3),
        //    NHƯNG p1 (FailAccount) KHÔNG BAO GIỜ được chọn lại.
        for (var i = 0; i < 4; i++)
        {
            var picked = await pool.BorrowAsync(CancellationToken.None);
            Assert.NotNull(picked);
            Assert.NotEqual("p1", picked!.Id);
            pool.Release(picked);
        }
    }

    [Fact]
    public async Task SessionAccountPool_AllAccountsFailLogin_ReturnsNull()
    {
        var acc1 = new ShopeeAccount { Id = "only1", Label = "dead1" };
        var pool = new ScrapeViewModel.SessionAccountPool("Sheet1", [acc1]);

        var s1 = await pool.BorrowAsync(CancellationToken.None);
        Assert.NotNull(s1);
        pool.FailAccount(s1!);

        var s2 = await pool.BorrowAsync(CancellationToken.None);
        Assert.Null(s2);
    }

    // ── AccountItemViewModel ──────────────────────────────────────────────────

    [Fact]
    public void AccountItemViewModel_DisabledAccount_ShowsFailedStatusInDangerColor()
    {
        var acc = new ShopeeAccount { Id = "vm1", Label = "bad", Disabled = true, LastError = "Failed: Sai mật khẩu" };
        var vm = new AccountItemViewModel(acc);

        Assert.Equal("Failed", vm.UsageStatus);
        Assert.Same(AppBrushes.Danger, vm.UsageStatusBrush);

        vm.Disabled = false;
        Assert.NotEqual("Failed", vm.UsageStatus);
    }
}
