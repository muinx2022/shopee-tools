using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Web;

namespace Shopee.Core.MassUpload.Video;

/// <summary>
/// GĐ11a — máy chủ HTTP cục bộ phục vụ extension "Shopee Seller Sync" (CHỈ background của extension gọi, nên không có CORS).
/// <list type="bullet">
/// <item>Chỉ nghe <c>http://127.0.0.1:&lt;cổng&gt;/</c> (không phải mọi giao diện mạng).</item>
/// <item>Mọi request phải có <c>X-Api-Token</c> = token Hub app đang dùng; sai / thiếu / app chưa có token → 401 (kiểm TRƯỚC khi xét đường dẫn).</item>
/// <item><c>POST /api/video/plan</c>: body <c>{ shopId, items:[{ productId, sku, kind }] }</c> (≤ 1000 dòng) → <c>{ items:[…] }</c> (<see cref="VideoPlanRow"/>).</item>
/// <item><c>GET /api/video/file?shopId=&amp;itemId=</c>: 200 <c>video/mp4</c> (đã đổi MD5 theo shop) hoặc 409 <c>{ "reason": … }</c> khi không còn đạt.</item>
/// </list>
/// Lỗi chung: <c>{ "error": … }</c> với 400 (body / tham số sai), 401, 403 (kết nối không đến từ chính máy này), 404, 405, 413 (body &gt; 4 MB), 500.
/// </summary>
public sealed class VideoServer : IDisposable
{
    public const int DefaultPort = 17890;
    public const int MaxPlanItems = 1000;
    public const string TokenHeader = "X-Api-Token";
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly VideoService _service;
    private readonly Func<string?> _apiToken;
    private readonly Action<string>? _log;
    private readonly VideoKnownStore _known;
    private readonly CancellationTokenSource _cts = new();
    /// <summary>Mỗi lúc tối đa 8 file video nằm trong bộ nhớ (trần số tiến trình gắn video). Chỉ bao bước đọc + gửi, KHÔNG bao bước kiểm / tải từ Hub.</summary>
    internal const int TranFileDongThoi = 8;
    private readonly SemaphoreSlim _fileGate = new(TranFileDongThoi, TranFileDongThoi);
    /// <summary>Chỉ cho test: chạy NGAY SAU khi file đã nằm trong bộ nhớ (còn giữ cổng <see cref="_fileGate"/>), trước khi gửi — để đo số file trong bộ nhớ cùng lúc.</summary>
    internal Func<Task>? AfterReadForTest { get; set; }
    private HttpListener? _listener;
    private Task? _loop;
    private int _disposed;

    public int Port { get; }

    /// <summary>Địa chỉ nghe — luôn là 127.0.0.1.</summary>
    public string Prefix => $"http://127.0.0.1:{Port}/";

    public bool IsRunning => _listener is { IsListening: true };

    /// <param name="apiToken">Token Hub hiện hành (đọc lại mỗi request). null / rỗng → không request nào qua được.</param>
    public VideoServer(VideoService service, Func<string?> apiToken, int port = DefaultPort, Action<string>? log = null, VideoKnownStore? knownStore = null)
    {
        _service = service;
        _apiToken = apiToken;
        Port = port;
        _log = log;
        _known = knownStore ?? new VideoKnownStore();
    }

    /// <summary>Mở cổng. Không ném: cổng bị chiếm / không có quyền → <see cref="VideoServerState.PortBusy"/> / <see cref="VideoServerState.Error"/>.</summary>
    public VideoServerStatus Start()
    {
        if (_listener is not null) return IsRunning ? VideoServerStatus.Running(Port) : VideoServerStatus.Failed(Port, "đã dừng");
        var listener = new HttpListener();
        listener.Prefixes.Add(Prefix);
        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            listener.Close();
            // 183 = tên đã tồn tại (đã có HttpListener khác giữ prefix), 32 = vi phạm chia sẻ (cổng bị tiến trình khác giữ).
            return ex.ErrorCode is 183 or 32
                ? VideoServerStatus.PortBusy(Port, $"cổng {Port} đang bị chương trình khác dùng — đổi cổng trong {VideoServerSettings.FileName} (app) và ở Cài đặt extension")
                : VideoServerStatus.Failed(Port, $"không mở được cổng {Port}: {ex.Message}");
        }
        catch (Exception ex)
        {
            listener.Close();
            return VideoServerStatus.Failed(Port, $"không mở được cổng {Port}: {ex.Message}");
        }
        _listener = listener;
        _loop = Task.Run(AcceptLoopAsync);
        return VideoServerStatus.Running(Port);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;   // gọi nhiều lần cũng được
        _cts.Cancel();
        var listener = _listener;
        try { listener?.Close(); } catch { /* đóng khi đang nhận */ }
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* vòng nhận kết thúc bằng ngoại lệ do đóng listener */ }
        _cts.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        var listener = _listener!;
        while (listener.IsListening && !_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception ex)
            {
                if (!listener.IsListening || _cts.IsCancellationRequested) break;   // đóng (Dispose): dừng vòng
                _log?.Invoke($"[video] lỗi nhận request: {ex.Message}");           // lỗi lẻ của một kết nối: nghe tiếp
                await Task.Delay(100).ConfigureAwait(false);
                continue;
            }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        try
        {
            // HttpListener (HTTP.sys) chọn đường theo header Host chứ không khoá socket vào 127.0.0.1: máy khác có thể gửi tới IP mạng của máy này
            // kèm "Host: 127.0.0.1". Nên tự chặn mọi kết nối không đến từ chính máy này, trước cả bước kiểm token.
            if (!IsLocalCaller(ctx.Request.RemoteEndPoint))
            {
                await WriteJsonAsync(ctx, 403, new { error = "chỉ nhận kết nối từ chính máy này" }).ConfigureAwait(false);
                return;
            }
            if (!TokenOk(ctx.Request))
            {
                await WriteJsonAsync(ctx, 401, new { error = "thiếu hoặc sai X-Api-Token" }).ConfigureAwait(false);
                return;
            }
            var path = ctx.Request.Url?.AbsolutePath.TrimEnd('/') ?? "";
            var method = ctx.Request.HttpMethod;
            switch (path)
            {
                case "/api/video/plan":
                    if (method != "POST") await MethodNotAllowedAsync(ctx, "POST").ConfigureAwait(false);
                    else await HandlePlanAsync(ctx).ConfigureAwait(false);
                    break;
                case "/api/video/file":
                    if (method != "GET") await MethodNotAllowedAsync(ctx, "GET").ConfigureAwait(false);
                    else await HandleFileAsync(ctx).ConfigureAwait(false);
                    break;
                case "/api/video/known":
                    if (method == "GET") await HandleKnownGetAsync(ctx).ConfigureAwait(false);
                    else if (method == "POST") await HandleKnownPostAsync(ctx).ConfigureAwait(false);
                    else await MethodNotAllowedAsync(ctx, "GET, POST").ConfigureAwait(false);
                    break;
                default:
                    await WriteJsonAsync(ctx, 404, new { error = "không có đường dẫn này" }).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            Abort(ctx);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[video] lỗi xử lý {ctx.Request.HttpMethod} {ctx.Request.Url?.AbsolutePath}: {ex.Message}");
            try { await WriteJsonAsync(ctx, 500, new { error = "lỗi máy chủ video: " + ex.Message }).ConfigureAwait(false); }
            catch { Abort(ctx); }
        }
    }

    /// <summary>Kết nối đến từ chính máy này (127.0.0.0/8, ::1, ::ffff:127.x). null = không rõ nguồn → không tin.</summary>
    internal static bool IsLocalCaller(IPEndPoint? remote) => remote is not null && IPAddress.IsLoopback(remote.Address);

    private bool TokenOk(HttpListenerRequest req)
    {
        var expected = _apiToken();
        var given = req.Headers[TokenHeader];
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(given)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));
    }

    // ── POST /api/video/plan ──────────────────────────────────────────────────────────────────────────────────────────

    private async Task HandlePlanAsync(HttpListenerContext ctx)
    {
        var body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
        if (body is null) { await WriteJsonAsync(ctx, 413, new { error = "body quá lớn" }).ConfigureAwait(false); return; }

        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { root = null; }
        if (root is null) { await WriteJsonAsync(ctx, 400, new { error = "body không phải đối tượng JSON" }).ConfigureAwait(false); return; }

        if (!TryLong(root["shopId"], out var shopId) || shopId <= 0)
        { await WriteJsonAsync(ctx, 400, new { error = "thiếu hoặc sai shopId" }).ConfigureAwait(false); return; }
        if (root["items"] is not JsonArray items)
        { await WriteJsonAsync(ctx, 400, new { error = "thiếu items" }).ConfigureAwait(false); return; }
        if (items.Count > MaxPlanItems)
        { await WriteJsonAsync(ctx, 400, new { error = $"tối đa {MaxPlanItems} dòng một lần" }).ConfigureAwait(false); return; }

        var inputs = new List<VideoPlanInput>(items.Count);
        foreach (var node in items)
        {
            if (node is not JsonObject o) { await WriteJsonAsync(ctx, 400, new { error = "items phải là mảng đối tượng" }).ConfigureAwait(false); return; }
            inputs.Add(new VideoPlanInput(o["productId"]?.DeepClone(), AsString(o["sku"]), AsString(o["kind"])));
        }

        var rows = await _service.PlanAsync(shopId, inputs, _cts.Token).ConfigureAwait(false);
        _log?.Invoke($"[video] kế hoạch shop {shopId}: {rows.Count(r => r.Status == VideoPlanRow.Ready)}/{rows.Count} SP sẵn sàng.");
        await WriteJsonAsync(ctx, 200, new { items = rows }).ConfigureAwait(false);
    }

    private static string? AsString(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Số nguyên dương dạng số JSON hoặc chuỗi số.</summary>
    private static bool TryLong(JsonNode? n, out long value)
    {
        value = 0;
        if (n is not JsonValue v) return false;
        if (v.TryGetValue<long>(out value)) return true;
        return v.TryGetValue<string>(out var s)
            && long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    private static async Task<string?> ReadBodyAsync(HttpListenerRequest req)
    {
        if (req.ContentLength64 > MaxBodyBytes) return null;
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int n;
        while ((n = await req.InputStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + n > MaxBodyBytes) return null;
            ms.Write(buffer, 0, n);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    // ── GET /api/video/file ───────────────────────────────────────────────────────────────────────────────────────────

    private async Task HandleFileAsync(HttpListenerContext ctx)
    {
        var query = HttpUtility.ParseQueryString(ctx.Request.Url?.Query ?? "");
        if (!long.TryParse(query["shopId"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var shopId) || shopId <= 0
            || !long.TryParse(query["itemId"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var itemId) || itemId <= 0)
        {
            await WriteJsonAsync(ctx, 400, new { error = "thiếu hoặc sai shopId / itemId" }).ConfigureAwait(false);
            return;
        }
        var productId = query["productId"]?.Trim();
        if (string.IsNullOrEmpty(productId)) productId = null;

        // Cả lần lấy file (meta + chờ khe tải + tải mp4 + chờ cổng bộ nhớ + đọc) chung MỘT ngân sách < 120 giây extension chờ: quá thì trả lý do thử lại thay vì để extension hết giờ.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        budget.CancelAfter(_service.FileBudget);

        // Bước 1 KHÔNG giữ cổng bộ nhớ: kiểm + (SP lấy từ Hub) tải mp4 về kho đệm có hạn. Một lượt tải Hub treo chỉ giữ chính yêu cầu đó — SP có file cục bộ vẫn được phục vụ.
        VideoFileTicket ticket;
        try { ticket = await _service.ResolveFileAsync(itemId, budget.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested)
        {
            ticket = new VideoFileTicket(VideoReasons.HubFetching, null, null, true);   // ngân sách của máy chủ hết trước khi dịch vụ kịp trả lý do
        }
        if (!ticket.Ready)
        {
            _log?.Invoke($"[video] không phát video SP gốc {itemId} (shop {shopId}): {ticket.Reason}");
            await WriteJsonAsync(ctx, 409, new { reason = ticket.Reason }).ConfigureAwait(false);
            return;
        }

        // Bước 2: chỉ khi cần đưa file (≤ 30 MB) vào bộ nhớ và gửi mới giữ cổng — tối đa 2 file trong bộ nhớ cùng lúc.
        try { await _fileGate.WaitAsync(budget.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested)
        {
            _log?.Invoke($"[video] không phát video SP gốc {itemId} (shop {shopId}): chờ cổng bộ nhớ quá ngân sách.");
            await WriteJsonAsync(ctx, 409, new { reason = VideoReasons.HubFetching }).ConfigureAwait(false);
            return;
        }
        try
        {
            VideoFileResult result;
            try { result = await _service.ReadFileAsync(ticket, shopId, itemId, budget.Token, productId).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!_cts.IsCancellationRequested)
            {
                await WriteJsonAsync(ctx, 409, new { reason = VideoReasons.HubFetching }).ConfigureAwait(false);
                return;
            }
            if (AfterReadForTest is not null) await AfterReadForTest().ConfigureAwait(false);
            if (!result.Ready)
            {
                _log?.Invoke($"[video] không phát video SP gốc {itemId} (shop {shopId}): {result.Reason}");
                await WriteJsonAsync(ctx, 409, new { reason = result.Reason }).ConfigureAwait(false);
                return;
            }
            var res = ctx.Response;
            res.StatusCode = 200;
            res.ContentType = "video/mp4";
            res.ContentLength64 = result.Content!.Length;
            await res.OutputStream.WriteAsync(result.Content, _cts.Token).ConfigureAwait(false);
            res.Close();
            _log?.Invoke($"[video] đã phát video SP gốc {itemId} cho shop {shopId} ({result.Content.Length:N0} byte).");
        }
        finally
        {
            _fileGate.Release();
        }
    }

    // ── GET / POST /api/video/known ──────────────────────────────────────────────────────────────────────────────────

    private async Task HandleKnownGetAsync(HttpListenerContext ctx)
    {
        var query = HttpUtility.ParseQueryString(ctx.Request.Url?.Query ?? "");
        if (!long.TryParse(query["shopId"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var shopId) || shopId <= 0)
        {
            await WriteJsonAsync(ctx, 400, new { error = "thiếu hoặc sai shopId" }).ConfigureAwait(false);
            return;
        }
        await WriteJsonAsync(ctx, 200, new { ids = _known.Get(shopId) }).ConfigureAwait(false);
    }

    private async Task HandleKnownPostAsync(HttpListenerContext ctx)
    {
        var body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
        if (body is null) { await WriteJsonAsync(ctx, 413, new { error = "body quá lớn" }).ConfigureAwait(false); return; }

        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { root = null; }
        if (root is null) { await WriteJsonAsync(ctx, 400, new { error = "body không phải đối tượng JSON" }).ConfigureAwait(false); return; }

        if (!TryLong(root["shopId"], out var shopId) || shopId <= 0)
        { await WriteJsonAsync(ctx, 400, new { error = "thiếu hoặc sai shopId" }).ConfigureAwait(false); return; }
        if (root["ids"] is not JsonArray arr)
        { await WriteJsonAsync(ctx, 400, new { error = "thiếu ids" }).ConfigureAwait(false); return; }
        if (arr.Count > VideoKnownStore.MaxIdsPerShop)
        { await WriteJsonAsync(ctx, 400, new { error = $"tối đa {VideoKnownStore.MaxIdsPerShop} id một lần" }).ConfigureAwait(false); return; }

        var ids = new List<long>(arr.Count);
        foreach (var node in arr)
        {
            if (!TryLong(node, out var id) || id <= 0)
            { await WriteJsonAsync(ctx, 400, new { error = "ids phải là mảng số nguyên dương" }).ConfigureAwait(false); return; }
            ids.Add(id);
        }

        var count = _known.Add(shopId, ids);
        await WriteJsonAsync(ctx, 200, new { ok = true, count }).ConfigureAwait(false);
    }

    // ── tiện ích ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static Task MethodNotAllowedAsync(HttpListenerContext ctx, string allow)
    {
        ctx.Response.AddHeader("Allow", allow);
        return WriteJsonAsync(ctx, 405, new { error = $"chỉ nhận {allow}" });
    }

    private static async Task WriteJsonAsync<T>(HttpListenerContext ctx, int status, T payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOpts);
        var res = ctx.Response;
        res.StatusCode = status;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        res.Close();
    }

    private static void Abort(HttpListenerContext ctx)
    {
        try { ctx.Response.Abort(); } catch { }
    }
}
