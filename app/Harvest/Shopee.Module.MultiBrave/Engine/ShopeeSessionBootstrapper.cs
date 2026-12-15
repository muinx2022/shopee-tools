using System.Net.WebSockets;
using System.Text.Json;
using Shopee.Core.Accounts;
using Shopee.Core.Cdp;

namespace OpenMultiBraveLauncherV3;

internal enum ShopeeLoginOutcome
{
    LoggedIn,
    /// <summary>Tài khoản không đăng nhập được (sai định dạng, sai tài khoản/mật khẩu, bị khóa, vướng OTP/captcha…).</summary>
    LoginFailed,
    /// <summary>Shopee chặn traffic/IP trên trang đăng nhập (/verify/traffic) — lỗi IP, KHÔNG đánh dấu hỏng tk.</summary>
    TrafficBlocked,
    /// <summary>Lỗi tạm/hạ tầng (Brave tắt, CDP chưa sẵn sàng, proxy/mạng lỗi) — KHÔNG đánh dấu hỏng tk.</summary>
    TransientError,
}

internal readonly record struct ShopeeLoginResult(ShopeeLoginOutcome Outcome, string Reason = "");

internal enum LoginPageProbeKind
{
    Unknown,
    NetworkError,
    TrafficBlocked,
    WrongCredentials,
    AccountLocked,
    VerifyOrCaptcha,
}

internal readonly record struct LoginPageProbeResult(LoginPageProbeKind Kind, string Detail = "");

/// <summary>
/// ĐƯA PROFILE VÀO TRẠNG THÁI ĐÃ ĐĂNG NHẬP SHOPEE trước khi scrape: ưu tiên import nguyên session từ
/// profile đã đăng nhập (khỏi điền form — login lại nhiều lần từ IP khác nhau CHÍNH là nguyên nhân dính
/// captcha), rồi mới nạp cookie SPC_F + mở trang login + điền form bằng JS gõ-như-người.
/// Tách khỏi <see cref="BraveInstanceSession"/>; JS <c>typeHuman</c> giữ NGUYÊN XI (vùng anti-bot).
/// </summary>
internal sealed class ShopeeSessionBootstrapper(
    CdpClient cdpClient,
    CookieService cookieService,
    Func<InstanceConfig?> config,
    Func<bool> isRunning,
    Func<CancellationToken, Task<bool>> waitForCdpReady,
    Action<string> log,
    Action onLoginFlagsCleared)
{
    private string? _sessionProfileDir;

    /// <summary>Thư mục profile (Edge) ĐÃ đăng nhập Shopee của tk này — để import nguyên session (SPC_ST/
    /// SPC_EC…) sang Brave, khỏi điền form. Trống/không hợp lệ → bỏ qua, login thường.</summary>
    public void SetSessionProfileDir(string? dir) => _sessionProfileDir = dir;

    /// <summary>
    /// Kiểm tra cookie phiên Shopee (SPC_ST / SPC_EC) — có giá trị thật nghĩa là đã đăng nhập.
    /// </summary>
    private async Task<bool> IsLoggedInAsync()
    {
        try
        {
            var cookies = await cookieService.GetShopeeCookiesAsync().ConfigureAwait(false);
            return cookies.Any(c => ShopeeAuth.IsSessionCookie(
                c.TryGetValue("domain", out var d) ? d?.ToString() ?? "" : "",
                c.TryGetValue("name", out var n) ? n?.ToString() ?? "" : "",
                c.TryGetValue("value", out var v) ? v?.ToString() ?? "" : ""));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Đảm bảo profile đã đăng nhập Shopee trước khi scrape.
    /// Chưa đăng nhập + có chuỗi tài khoản → tự mở trang login và điền form,
    /// rồi chờ cookie phiên xuất hiện (tối đa ~90s), phân tách rõ lỗi tài khoản (<see cref="ShopeeLoginOutcome.LoginFailed"/>)
    /// với lỗi hạ tầng/mạng/traffic (<see cref="ShopeeLoginOutcome.TransientError"/> / <see cref="ShopeeLoginOutcome.TrafficBlocked"/>).
    /// </summary>
    public async Task<ShopeeLoginResult> EnsureLoggedInAsync(CancellationToken cancellationToken = default)
    {
        var cfg = config();
        if (cfg is null || !isRunning())
            return new(ShopeeLoginOutcome.TransientError, "Profile chưa chạy hoặc đã đóng trước khi đăng nhập.");

        // Không có chuỗi tài khoản → giữ hành vi cũ (profile đã login thủ công từ trước).
        if (string.IsNullOrWhiteSpace(cfg.ShopeeAccountLogin))
            return new(ShopeeLoginOutcome.LoggedIn);

        if (!await waitForCdpReady(cancellationToken).ConfigureAwait(false))
        {
            log("Shopee: CDP chưa sẵn sàng — không kiểm tra được đăng nhập.");
            return new(ShopeeLoginOutcome.TransientError, "CDP chưa sẵn sàng — không kiểm tra được đăng nhập.");
        }

        // Import session đã đăng nhập của tk (từ profile Edge của tab "Kiểm tra tài khoản") sang Brave →
        // IsLoggedInAsync thấy SPC_ST/SPC_EC → KHỎI điền form. Login lại nhiều lần từ IP khác nhau
        // chính là nguyên nhân dính captcha; import cookie tránh được điều đó.
        try
        {
            var injected = await InjectSessionCookiesAsync(cancellationToken).ConfigureAwait(false);
            if (injected > 0)
                log($"Shopee: import {injected} cookie từ profile đã đăng nhập (khỏi điền form).");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { log("Shopee: import cookie session lỗi (sẽ thử login thường): " + ex.Message); }

        // Thử vài nhịp trước khi kết luận "chưa đăng nhập": cookie store có thể chưa nạp xong từ đĩa
        // ngay sau khi CDP ready → tránh login lại THỪA (login liên tục là nguyên nhân dính captcha).
        for (var i = 0; i < 5; i++)
        {
            if (await IsLoggedInAsync().ConfigureAwait(false))
            {
                log("Shopee: đã đăng nhập sẵn (giữ cookie từ phiên trước).");
                ClearLoginPendingFlag();
                return new(ShopeeLoginOutcome.LoggedIn);
            }
            if (i < 4) await Task.Delay(800, cancellationToken).ConfigureAwait(false);
        }

        log("Shopee: chưa đăng nhập — tự đăng nhập bằng tài khoản đã lưu…");
        var open = await OpenAccountLoginAsync(cancellationToken).ConfigureAwait(false);
        if (open.Status == OpenLoginStatus.AlreadyLoggedIn)
        {
            log("Shopee: đã đăng nhập sẵn (chuyển hướng khỏi trang đăng nhập).");
            ClearLoginPendingFlag();
            return new(ShopeeLoginOutcome.LoggedIn);
        }
        if (open.Status == OpenLoginStatus.LoginFailed)
            return new(ShopeeLoginOutcome.LoginFailed, open.Reason);
        if (open.Status == OpenLoginStatus.TrafficBlocked)
            return new(ShopeeLoginOutcome.TrafficBlocked, open.Reason);
        if (open.Status == OpenLoginStatus.TransientError)
            return new(ShopeeLoginOutcome.TransientError, open.Reason);

        var verifyHits = 0;
        for (var i = 0; i < 30; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(3000, cancellationToken).ConfigureAwait(false);
            if (!isRunning())
                return new(ShopeeLoginOutcome.TransientError, "Trình duyệt đã đóng trong lúc chờ đăng nhập Shopee.");

            if (await IsLoggedInAsync().ConfigureAwait(false))
            {
                log("Shopee: đăng nhập thành công.");
                ClearLoginPendingFlag();
                return new(ShopeeLoginOutcome.LoggedIn);
            }

            var (pageUrl, alert) = await ReadLoginPageStateAsync(cancellationToken).ConfigureAwait(false);
            var probe = ClassifyLoginPageState(pageUrl, alert);
            switch (probe.Kind)
            {
                case LoginPageProbeKind.NetworkError:
                    log("Shopee: trang đăng nhập bị lỗi mạng/proxy — không đánh dấu hỏng tài khoản.");
                    return new(ShopeeLoginOutcome.TransientError, "Lỗi mạng/proxy khi đăng nhập Shopee.");
                case LoginPageProbeKind.TrafficBlocked:
                    log("Shopee: chặn traffic ở trang đăng nhập — đổi tài khoản (không đánh dấu hỏng tk).");
                    return new(ShopeeLoginOutcome.TrafficBlocked, "Shopee chặn traffic khi đăng nhập — đổi tài khoản.");
                case LoginPageProbeKind.WrongCredentials:
                case LoginPageProbeKind.AccountLocked:
                    log($"Shopee: đăng nhập thất bại ({probe.Detail}).");
                    return new(ShopeeLoginOutcome.LoginFailed, probe.Detail);
                case LoginPageProbeKind.VerifyOrCaptcha:
                    if (++verifyHits >= 2)
                    {
                        log($"Shopee: đăng nhập thất bại ({probe.Detail}).");
                        return new(ShopeeLoginOutcome.LoginFailed, probe.Detail);
                    }
                    break;
                default:
                    verifyHits = 0;
                    break;
            }
        }

        if (!isRunning())
            return new(ShopeeLoginOutcome.TransientError, "Trình duyệt đã đóng trong lúc chờ đăng nhập Shopee.");
        if (await IsLoggedInAsync().ConfigureAwait(false))
        {
            log("Shopee: đăng nhập thành công.");
            ClearLoginPendingFlag();
            return new(ShopeeLoginOutcome.LoggedIn);
        }

        var (lastUrl, lastAlert) = await ReadLoginPageStateAsync(cancellationToken).ConfigureAwait(false);
        var lastProbe = ClassifyLoginPageState(lastUrl, lastAlert);
        if (lastProbe.Kind == LoginPageProbeKind.NetworkError)
            return new(ShopeeLoginOutcome.TransientError, "Lỗi mạng/proxy khi đăng nhập Shopee.");
        if (lastProbe.Kind == LoginPageProbeKind.TrafficBlocked)
            return new(ShopeeLoginOutcome.TrafficBlocked, "Shopee chặn traffic khi đăng nhập — đổi tài khoản.");

        var timeoutReason = !string.IsNullOrWhiteSpace(lastProbe.Detail)
            ? lastProbe.Detail
            : !string.IsNullOrWhiteSpace(lastAlert)
                ? $"Không đăng nhập được Shopee: {TrimAlert(lastAlert)}"
                : "Không đăng nhập được Shopee sau 90s";
        log($"Shopee: {timeoutReason}.");
        return new(ShopeeLoginOutcome.LoginFailed, timeoutReason);
    }

    private enum OpenLoginStatus { Submitted, AlreadyLoggedIn, LoginFailed, TrafficBlocked, TransientError }
    private readonly record struct OpenLoginResult(OpenLoginStatus Status, string Reason = "");

    private void ClearLoginPendingFlag()
    {
        var cfg = config();
        if (cfg is null)
            return;

        var changed = cfg.OpenWithShopeeAccount || cfg.CreateNewProfileOnNextStart;
        cfg.OpenWithShopeeAccount = false;
        cfg.CreateNewProfileOnNextStart = false;
        if (changed)
            onLoginFlagsCleared();
    }

    private async Task<OpenLoginResult> OpenAccountLoginAsync(CancellationToken cancellationToken)
    {
        var cfg = config();
        if (cfg is null || !isRunning())
            return new(OpenLoginStatus.TransientError, "Profile đã đóng trước khi mở trang đăng nhập.");

        try
        {
            var login = ShopeeAuth.ParseLoginLine(cfg.ShopeeAccountLogin, ShopeeLoginLineOptions.Strict);
            if (!login.Ok)
            {
                log($"Shopee login: {login.Error}");
                return new(OpenLoginStatus.LoginFailed, $"Sai định dạng tài khoản: {login.Error}");
            }

            var cdpReady = false;
            for (var i = 0; i < 20 && isRunning(); i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    _ = await GetBrowserWebSocketUrlAsync().ConfigureAwait(false);
                    cdpReady = true;
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch
                {
                    await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                }
            }

            if (!cdpReady || !isRunning())
            {
                log("Shopee login: CDP không sẵn sàng — profile có thể đã đóng.");
                return new(OpenLoginStatus.TransientError, "CDP không sẵn sàng khi mở trang đăng nhập.");
            }

            await SetSpcFCookieAsync(login, cancellationToken).ConfigureAwait(false);
            if (!isRunning())
                return new(OpenLoginStatus.TransientError, "Profile đã đóng sau khi nạp cookie SPC_F.");

            await OpenLoginPageAsync(cancellationToken).ConfigureAwait(false);
            if (!isRunning())
                return new(OpenLoginStatus.TransientError, "Profile đã đóng sau khi mở trang đăng nhập.");

            var (filled, fillError) = await FillLoginFormAsync(login, cancellationToken).ConfigureAwait(false);
            if (filled)
            {
                log($"Shopee login: đã mở trang đăng nhập và điền tài khoản {login.Username}.");
                return new(OpenLoginStatus.Submitted);
            }

            // Form không xuất hiện sau 20s: có thể đã đăng nhập sẵn (redirect home), bị chặn traffic/proxy, hoặc dính verify.
            if (await IsLoggedInAsync().ConfigureAwait(false))
                return new(OpenLoginStatus.AlreadyLoggedIn);

            var (pageUrl, alert) = await ReadLoginPageStateAsync(cancellationToken).ConfigureAwait(false);
            var probe = ClassifyLoginPageState(pageUrl, alert);
            if (probe.Kind == LoginPageProbeKind.TrafficBlocked)
                return new(OpenLoginStatus.TrafficBlocked, "Shopee chặn traffic khi mở trang đăng nhập — đổi tài khoản.");
            if (probe.Kind is LoginPageProbeKind.AccountLocked or LoginPageProbeKind.VerifyOrCaptcha)
                return new(OpenLoginStatus.LoginFailed, probe.Detail);

            var err = string.IsNullOrWhiteSpace(fillError) ? "Không tìm thấy form đăng nhập Shopee (lỗi mạng/proxy)." : fillError;
            log($"Shopee login: {err}");
            return new(OpenLoginStatus.TransientError, err);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log($"Shopee login lỗi: {ex.Message}");
            return new(OpenLoginStatus.TransientError, $"Lỗi khi mở trang đăng nhập Shopee: {ex.Message}");
        }
    }

    /// <summary>Phân loại trạng thái trang đăng nhập Shopee (hàm thuần để test được không cần Brave/CDP).
    /// Thứ tự ưu tiên: lỗi mạng (<c>chrome-error://</c>) → chặn traffic IP (<c>/verify/traffic</c>) → sai tài khoản/mật khẩu
    /// → tài khoản bị khóa/không tồn tại → OTP/verify/captcha.</summary>
    internal static LoginPageProbeResult ClassifyLoginPageState(string? url, string? alert)
    {
        var u = (url ?? "").Trim();
        var aRaw = (alert ?? "").Trim();
        var a = aRaw.ToLowerInvariant();

        if (u.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase))
            return new(LoginPageProbeKind.NetworkError, "Trang đăng nhập không tải được (lỗi mạng/proxy)");

        // Trang /verify/traffic/error là chặn IP/traffic — PHẢI đứng trước luật "/verify" để không đánh dấu hỏng tk.
        if (u.Contains("/verify/traffic", StringComparison.OrdinalIgnoreCase))
            return new(LoginPageProbeKind.TrafficBlocked, "Shopee chặn traffic khi đăng nhập");

        if (a.Length > 0)
        {
            if (a.Contains("incorrect") || a.Contains("wrong password")
                || a.Contains("không chính xác") || a.Contains("khong chinh xac")
                || a.Contains("không đúng") || a.Contains("khong dung")
                || a.Contains("sai mật khẩu") || a.Contains("sai mat khau")
                || a.Contains("mật khẩu sai") || a.Contains("mat khau sai")
                || a.Contains("sai tài khoản") || a.Contains("sai tai khoan")
                || a.Contains("tài khoản sai") || a.Contains("tai khoan sai")
                || a.Contains("sai tên đăng nhập") || a.Contains("sai ten dang nhap")
                || a.Contains("bị sai") || a.Contains("bi sai")
                || a.Contains("account and/or password") || a.Contains("username or password"))
                return new(LoginPageProbeKind.WrongCredentials, "Sai tài khoản/mật khẩu");

            if (a.Contains("bị khóa") || a.Contains("bi khoa")
                || a.Contains("tạm khóa") || a.Contains("tam khoa")
                || a.Contains("bị cấm") || a.Contains("bi cam")
                || a.Contains("vô hiệu hóa") || a.Contains("vo hieu hoa")
                || a.Contains("không tồn tại") || a.Contains("khong ton tai")
                || a.Contains("banned") || a.Contains("frozen")
                || a.Contains("suspended") || a.Contains("locked")
                || a.Contains("does not exist") || a.Contains("not exist"))
                return new(LoginPageProbeKind.AccountLocked, $"Tài khoản bị khóa / không hợp lệ ({TrimAlert(aRaw)})");
        }

        if (u.Contains("/verify", StringComparison.OrdinalIgnoreCase)
            || u.Contains("captcha", StringComparison.OrdinalIgnoreCase)
            || a.Contains("otp") || a.Contains("mã xác") || a.Contains("ma xac")
            || a.Contains("xác minh") || a.Contains("xac minh") || a.Contains("captcha"))
            return new(LoginPageProbeKind.VerifyOrCaptcha, "Vướng OTP/xác minh/captcha khi đăng nhập");

        return new(LoginPageProbeKind.Unknown);
    }

    internal static (bool Filled, string? Error) ParseFillFormResult(JsonElement evalResult)
    {
        if (evalResult.TryGetProperty("exceptionDetails", out _))
            return (false, "Lỗi JS khi điền form đăng nhập.");
        if (evalResult.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Object)
        {
            var ok = v.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
            var msg = v.TryGetProperty("message", out var msgProp) && msgProp.ValueKind == JsonValueKind.String
                ? msgProp.GetString()
                : null;
            return (ok, msg);
        }
        return (false, "Không đọc được kết quả điền form đăng nhập.");
    }

    private static string TrimAlert(string alert)
    {
        var single = alert.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= 140 ? single : single[..140] + "…";
    }

    private async Task<(string Url, string Alert)> ReadLoginPageStateAsync(CancellationToken cancellationToken)
    {
        try
        {
            var targets = await CdpClient.TryListTargetsAsync(cdpClient.Port, cancellationToken, timeoutMs: 4000).ConfigureAwait(false);
            var target = targets.FirstOrDefault(t => t.IsPage && t.HasWsUrl &&
                    (t.Url.StartsWith(ShopeeAuth.LoginUrlPrefix, StringComparison.OrdinalIgnoreCase) ||
                     t.Url.StartsWith("https://shopee.vn/", StringComparison.OrdinalIgnoreCase)))
                ?? targets.FirstOrDefault(t => t.IsPage && t.Url.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase));
            if (target is null)
                return ("", "");
            if (target.Url.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase))
                return (target.Url, "");
            if (!target.HasWsUrl)
                return (target.Url, "");

            const string js =
                "(() => {" +
                "  const alerts = Array.from(document.querySelectorAll('[role=\"alert\"]'));" +
                "  const seen = new Set();" +
                "  const parts = [];" +
                "  for (const a of alerts) {" +
                "    const t = (a.innerText || '').trim();" +
                "    if (t && !seen.has(t)) { seen.add(t); parts.push(t); }" +
                "  }" +
                "  return JSON.stringify({ url: location.href, alert: parts.join(' | ') });" +
                "})()";

            using var page = new ClientWebSocket();
            await page.ConnectAsync(new Uri(target.WsUrl!), cancellationToken).ConfigureAwait(false);
            var res = await CdpClient.SendAsync(page, 735, "Runtime.evaluate", new
            {
                expression = js,
                returnByValue = true,
            }, cancellationToken, receiveTimeoutMs: 5000).ConfigureAwait(false);

            if (res.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String)
            {
                var raw = v.GetString() ?? "";
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                var url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                var alert = root.TryGetProperty("alert", out var a) ? a.GetString() ?? "" : "";
                return (url, alert);
            }
            return (target.Url, "");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return ("", "");
        }
    }

    /// <summary>Đọc + giải mã cookie shopee từ profile đã đăng nhập rồi inject vào Brave qua CDP. Trả số
    /// cookie đã nạp (0 = không có profile / không giải mã được → caller login thường).</summary>
    private async Task<int> InjectSessionCookiesAsync(CancellationToken cancellationToken)
    {
        var dir = _sessionProfileDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return 0;

        var cookies = ChromiumCookieReader.ReadCookies(dir, "shopee");
        if (cookies.Count == 0)
            return 0;

        var payloads = cookies.Select(c =>
        {
            var d = new Dictionary<string, object?>
            {
                ["name"] = c.Name,
                ["value"] = c.Value,
                ["domain"] = c.Domain,
                ["path"] = string.IsNullOrEmpty(c.Path) ? "/" : c.Path,
                ["secure"] = c.Secure,
                ["httpOnly"] = c.HttpOnly,
            };
            // sameSite="None" bắt buộc secure=true; nếu không, bỏ sameSite để CDP không từ chối cả batch.
            if (c.SameSite is not null && !(c.SameSite == "None" && !c.Secure)) d["sameSite"] = c.SameSite;
            if (c.ExpiresUnix is not null) d["expires"] = c.ExpiresUnix.Value;
            return d;
        }).ToArray();

        using var browser = new ClientWebSocket();
        await browser.ConnectAsync(new Uri(await GetBrowserWebSocketUrlAsync().ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
        await CdpClient.SendAsync(browser, 716, "Storage.setCookies", new { cookies = payloads }, cancellationToken).ConfigureAwait(false);
        return payloads.Length;
    }

    private async Task SetSpcFCookieAsync(ShopeeLoginLine login, CancellationToken cancellationToken)
    {
        var payload = ShopeeAuth.BuildSpcFCookie(login.CookieDomain, login.SpcF);

        using var browser = new ClientWebSocket();
        await browser.ConnectAsync(new Uri(await GetBrowserWebSocketUrlAsync().ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
        await CdpClient.SendAsync(browser, 710, "Storage.setCookies", new { cookies = new[] { payload } }, cancellationToken).ConfigureAwait(false);
    }

    private async Task OpenLoginPageAsync(CancellationToken cancellationToken)
    {
        var wsUrl = await cdpClient.EnsurePageTargetAsync(
            url => url.StartsWith(ShopeeAuth.LoginUrlPrefix, StringComparison.OrdinalIgnoreCase),
            ShopeeAuth.LoginUrl).ConfigureAwait(false);

        using var page = new ClientWebSocket();
        await page.ConnectAsync(new Uri(wsUrl), cancellationToken).ConfigureAwait(false);
        await CdpClient.SendAsync(page, 721, "Page.navigate", new { url = ShopeeAuth.LoginUrl }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(bool Filled, string? Error)> FillLoginFormAsync(ShopeeLoginLine login, CancellationToken cancellationToken)
    {
        var usernameJson = JsonSerializer.Serialize(login.Username);
        var passwordJson = JsonSerializer.Serialize(login.Password);
        var expression =
            "(async () => {" +
            $"const username = {usernameJson};" +
            $"const password = {passwordJson};" +
            "const sleep = ms => new Promise(r => setTimeout(r, ms));" +
            "const rand = (a, b) => a + Math.floor(Math.random() * (b - a + 1));" +
            "const nativeSet = (el, value) => {" +
            "  const proto = Object.getPrototypeOf(el);" +
            "  const desc = Object.getOwnPropertyDescriptor(proto, 'value') || Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value');" +
            "  desc.set.call(el, value);" +
            "};" +
            // Gõ từng ký tự với delay ngẫu nhiên + sự kiện bàn phím cho giống người gõ, không paste thẳng.
            "const typeHuman = async (el, text) => {" +
            "  el.focus();" +
            "  el.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));" +
            "  el.dispatchEvent(new MouseEvent('mouseup', { bubbles: true }));" +
            "  el.click();" +
            "  nativeSet(el, '');" +
            "  el.dispatchEvent(new Event('input', { bubbles: true }));" +
            "  await sleep(rand(150, 400));" +
            "  let cur = '';" +
            "  for (const ch of text) {" +
            "    el.dispatchEvent(new KeyboardEvent('keydown', { key: ch, bubbles: true }));" +
            "    cur += ch;" +
            "    nativeSet(el, cur);" +
            "    el.dispatchEvent(new InputEvent('input', { bubbles: true, data: ch, inputType: 'insertText' }));" +
            "    el.dispatchEvent(new KeyboardEvent('keyup', { key: ch, bubbles: true }));" +
            "    await sleep(rand(45, 160));" +
            "  }" +
            "  el.dispatchEvent(new Event('change', { bubbles: true }));" +
            "  el.dispatchEvent(new Event('blur', { bubbles: true }));" +
            "};" +
            "for (let i = 0; i < 80; i++) {" +
            "  const u = document.querySelector('input[name=\"loginKey\"]');" +
            "  const p = document.querySelector('input[name=\"password\"]');" +
            "  if (u && p) {" +
            "    await typeHuman(u, username);" +
            "    await sleep(rand(300, 700));" +
            "    await typeHuman(p, password);" +
            "    await sleep(rand(500, 1000));" +
            "    const buttons = [...document.querySelectorAll('button')];" +
            "    const loginButton = buttons.find(b => /log\\s*in|đăng\\s*nhập/i.test((b.textContent || '').trim())) || buttons.find(b => b.type === 'submit') || buttons.at(-1);" +
            "    if (loginButton) { loginButton.removeAttribute('disabled'); loginButton.click(); }" +
            "    return { ok: true };" +
            "  }" +
            "  await sleep(250);" +
            "}" +
            "return { ok: false, message: 'Không tìm thấy form login Shopee.' };" +
            "})()";

        Exception? lastError = null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var wsUrl = await cdpClient.FindPageWebSocketUrlAsync(url =>
                    url.StartsWith(ShopeeAuth.LoginUrlPrefix, StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("https://shopee.vn/", StringComparison.OrdinalIgnoreCase)).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(wsUrl))
                {
                    await Task.Delay(700, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                using var page = new ClientWebSocket();
                await page.ConnectAsync(new Uri(wsUrl), cancellationToken).ConfigureAwait(false);
                await CdpClient.SendAsync(page, 730, "Runtime.enable", null, cancellationToken).ConfigureAwait(false);
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                var res = await CdpClient.SendAsync(page, 731, "Runtime.evaluate", new
                {
                    expression,
                    awaitPromise = true,
                    returnByValue = true,
                }, cancellationToken, receiveTimeoutMs: 45000).ConfigureAwait(false);
                return ParseFillFormResult(res);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (CdpErrors.IsTransientNavigationError(ex))
            {
                lastError = ex;
                await Task.Delay(900, cancellationToken).ConfigureAwait(false);
            }
        }

        if (lastError is not null)
            throw lastError;

        return (false, "Không tìm thấy tab trang đăng nhập Shopee.");
    }

    private Task<string> GetBrowserWebSocketUrlAsync() => cdpClient.GetBrowserWebSocketUrlAsync();
}
