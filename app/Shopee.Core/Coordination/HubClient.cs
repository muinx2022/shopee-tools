using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;

namespace Shopee.Core.Coordination;

/// <summary>
/// Client HTTP gọi tới Hub (qua Cloudflare Tunnel). Gửi sẵn header X-Api-Token + X-Machine-Id.
/// Timeout ngắn để phát hiện offline nhanh; lỗi mạng → ném exception cho lớp trên xử lý (chặn việc).
/// </summary>
public sealed partial class HubClient : IDisposable
{
    private readonly HttpClient _http;
    /// <summary>Client riêng cho endpoint TẢI/ĐẨY dữ liệu KHỐI LỚN (kho gộp Search) — timeout dài, vì 8s của
    /// _http là để phát hiện offline nhanh cho control-plane, không đủ cho vài MB JSON qua tunnel.</summary>
    private readonly HttpClient _bulkHttp;
    private readonly string _machineId;
    public string BaseUrl { get; }

    public HubClient(HubClientConfig cfg, string machineId) : this(cfg, machineId, null) { }

    /// <summary>Cho TEST: mọi request đi qua <paramref name="handler"/> giả (null = handler mặc định như bản thường).
    /// Handler dùng chung cho 2 client nên không để HttpClient tự dispose nó.</summary>
    internal HubClient(HubClientConfig cfg, string machineId, HttpMessageHandler? handler)
    {
        BaseUrl = (cfg.BaseUrl ?? "").TrimEnd('/');
        _machineId = machineId ?? "";
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = new Uri(BaseUrl);
        _http.Timeout = TimeSpan.FromSeconds(8);
        _bulkHttp = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _bulkHttp.BaseAddress = new Uri(BaseUrl);
        _bulkHttp.Timeout = TimeSpan.FromMinutes(5);
        if (!string.IsNullOrWhiteSpace(cfg.ApiToken))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Token", cfg.ApiToken);
            _bulkHttp.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Token", cfg.ApiToken);
        }
        if (!string.IsNullOrWhiteSpace(machineId))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Machine-Id", machineId);
            _bulkHttp.DefaultRequestHeaders.TryAddWithoutValidation("X-Machine-Id", machineId);
        }
    }

    /// <summary>Báo Hub xoá một suất khỏi danh sách máy (khi người dùng chủ động Ngắt kết nối).
    /// <paramref name="slotId"/> = id suất (<c>&lt;id-máy&gt;:orders</c>); bỏ trống → id máy.</summary>
    public Task LeaveAsync(string? slotId = null, CancellationToken ct = default)
        => PostAsync(HubRoutes.MachineLeave, new MachineLeaveRequest(string.IsNullOrEmpty(slotId) ? _machineId : slotId), ct);

    /// <summary>Báo Hub xoá máy này khỏi danh sách (khi người dùng chủ động Ngắt kết nối) — id máy, không phải id suất.</summary>
    public Task LeaveAsync(CancellationToken ct) => LeaveAsync(null, ct);

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        try { return (await _http.GetAsync(HubRoutes.Health, ct)).IsSuccessStatusCode; }
        catch { return false; }
    }

    // ── Khoá tài khoản ──
    public async Task<AccountReserveResponse> ReserveAccountsAsync(AccountReserveRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.AccountsReserve, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<AccountReserveResponse>(ct) ?? new AccountReserveResponse([], []);
    }
    public Task ReleaseAccountsAsync(AccountReleaseRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsRelease, req, ct);
    public Task HeartbeatAccountsAsync(AccountReleaseRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.AccountsHeartbeat, req, ct);

    // ── Nhịp máy + bảng ──
    /// <summary>Gửi nhịp máy; TRẢ VỀ phản hồi (kênh Hub đẩy lệnh xuống client, vd lệnh update app). Lỗi HTTP/mạng
    /// GIỮ NÉM (EnsureSuccessStatusCode) — PollAsync dựa vào catch để giữ đúng hành vi offline cũ. Nhưng body RỖNG
    /// (Hub CŨ chưa nâng cấp trả 200 body rỗng) / JSON hỏng → trả null trong try/catch riêng, KHÔNG ném: không có
    /// lệnh, chứ không phải mất kết nối (kẻo nuốt luôn heartbeat vừa gửi THÀNH CÔNG thành "offline").</summary>
    public async Task<MachineHeartbeatResponse?> MachineHeartbeatAsync(MachineHeartbeatRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.MachineHeartbeat, req, ct);
        r.EnsureSuccessStatusCode();
        try { return await r.Content.ReadFromJsonAsync<MachineHeartbeatResponse>(ct); }
        catch { return null; }
    }
    /// <summary>Client báo tiến trình/kết quả tự-update app về Hub (lỗi mạng → ném theo convention PostAsync;
    /// chỗ gọi ở HttpCoordinationHub tự nuốt).</summary>
    public Task AckUpdateAsync(UpdateAckRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.MachineUpdateAck, req, ct);
    public async Task<FleetSnapshot> FleetAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<FleetSnapshot>(HubRoutes.Fleet, ct) ?? new FleetSnapshot();

    /// <summary>+1 "Đã bán" theo SKU khớp tuyệt đối (mọi shop) trên kho hub. Trả true = hub nhận OK (2xx);
    /// EnsureSuccessStatusCode ném khi lỗi → caller (wire ở OrdersModuleHost) bắt và trả false để lượt sync sau
    /// thử lại (đơn CHƯA đánh cờ sold_counted_at).</summary>
    public async Task<bool> MarkProductsSoldBySkuAsync(IReadOnlyList<string> skus, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.ProductsMarkSoldBySku, new ProductMarkSoldBySkuRequest(skus), ct);
        r.EnsureSuccessStatusCode();
        return true;
    }

    // ── Log tập trung (tab Log gom log nhiều máy) ──
    public Task AppendLogAsync(AppendLogRequest req, CancellationToken ct = default) => PostAsync(HubRoutes.Logs, req, ct);
    public async Task<List<LogEntry>> LogsAsync(long after, int max, CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<LogEntry>>($"{HubRoutes.Logs}?after={after}&max={max}", ct) ?? [];
    public async Task ClearLogsAsync(CancellationToken ct = default)
    { var r = await _http.PostAsync(HubRoutes.LogsClear, null, ct); r.EnsureSuccessStatusCode(); }

    // ── Cấu hình dùng chung module Đơn hàng (khối GSheet) ──
    // Dùng _http (control-plane 8s): payload chỉ 2 chuỗi. GET trả null khi hub CŨ chưa có route (404 →
    // GetFromJsonAsync ném) hoặc body rỗng → caller (HubOrdersConfig) nuốt lỗi và KHÔNG đụng cấu hình local.
    public async Task<OrdersSharedConfig?> GetOrdersConfigAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<OrdersSharedConfig>(HubRoutes.OrdersConfig, ct);

    /// <summary>Đẩy cấu hình GSheet của máy này lên hub (hub CHỈ nhận field khác trống, KHÔNG xoá field kia).
    /// Trả true = hub nhận OK (2xx); lỗi mạng/hub cũ 404 → EnsureSuccessStatusCode ném, caller (hook ở
    /// OrdersModuleHost) bắt và trả false để màn Cài đặt báo "Hub chưa kết nối".</summary>
    public async Task<bool> PostOrdersConfigAsync(OrdersSharedConfig cfg, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.OrdersConfig, cfg, ct);
        r.EnsureSuccessStatusCode();
        return true;
    }

    // ── Gương danh bạ tài khoản Đơn hàng + ack lệnh hub giao ──
    // Dùng _http (control-plane 8s): payload là danh sách login + shop của MỘT máy (vài KB), và nhịp đẩy chậm
    // (3s gộp / 60s nền) nên không cần timeout dài. Hub CŨ chưa có route → 404 → EnsureSuccessStatusCode ném,
    // caller (worker ở OrdersModuleHost) nuốt và thử lại lượt sau.

    /// <summary>Đẩy GƯƠNG danh bạ tài khoản Đơn hàng của máy này lên hub (hub thay TOÀN BỘ danh bạ của máy đó).
    /// KHÔNG mang mật khẩu/cookie — xem <see cref="OrdersAccountsPushRequest"/>.</summary>
    public Task PushOrdersAccountsAsync(OrdersAccountsPushRequest req, CancellationToken ct = default)
        => PostAsync(HubRoutes.OrdersAccounts, req, ct);

    /// <summary>Báo kết quả thực thi một lệnh hub giao cho suất đơn hàng.</summary>
    public Task AckOrdersCommandAsync(OrdersCommandAckRequest req, CancellationToken ct = default)
        => PostAsync(HubRoutes.OrdersCommandsAck, req, ct);

    /// <summary>
    /// Đẩy HỒ SƠ KM của các tài khoản trên máy này lên hub. Hub GỘP từng dòng theo <c>KmHoSoGop</c> (không thay
    /// trọn bảng) nên lượt đẩy mang bản cũ hơn là vô hại. Hub CŨ chưa có route → 404 →
    /// <c>EnsureSuccessStatusCode</c> ném, caller (worker KmSync) nuốt và thử lượt sau.
    /// <para><b>Trả BẢN ĐÃ GỘP</b> để caller ghi đè <c>km_config</c> của chính máy này — xem
    /// <see cref="KmProfilesPushResponse"/>. Trả <c>null</c> = hub nhận OK nhưng KHÔNG đọc được bản gộp (hub CŨ
    /// trả body khác, body rỗng, JSON lạ): caller phải coi đó là "không có gì để áp" và <b>không đổi gì</b>,
    /// tuyệt đối không ném — deploy lệch bản hai phía là chuyện bình thường.</para>
    /// </summary>
    public async Task<List<KmProfileItem>?> PushKmProfilesAsync(KmProfilesPushRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.KmProfiles, req, ct);
        r.EnsureSuccessStatusCode();   // hub CŨ 404 / hub lỗi → ném, y hành vi trước: lượt sau đẩy lại
        return DocBanGopKm(await r.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// XIN KHUNG cho một lượt KM: hub tra ai đang giữ khoá <c>orders:&lt;login&gt;</c> và tự ra lệnh Dừng cho
    /// máy đó. Ném khi hub cũ (404) / hub lỗi — nơi gọi degrade thành "chạy như một máy".
    /// </summary>
    public async Task<KmXinKhungResponse?> XinKhungKmAsync(KmKhungRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.KmXinKhung, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<KmXinKhungResponse>(ct);
    }

    /// <summary>TRẢ KHUNG sau lượt KM: hub ra lệnh Chạy lại cho các máy đã bị dừng vì lượt này.</summary>
    public Task TraKhungKmAsync(KmKhungRequest req, CancellationToken ct = default)
        => PostAsync(HubRoutes.KmTraKhung, req, ct);

    /// <summary>
    /// (THUẦN) Đọc bản đã gộp trong body phản hồi <c>POST /orders/km</c>. <c>null</c> = KHÔNG đọc được ⇒ nơi
    /// gọi bỏ qua, KHÔNG đổi gì.
    /// <para>Tách khỏi lượt gọi mạng để cái nhánh QUAN TRỌNG NHẤT ở đây — "hub cũ / body lạ thì tuyệt đối không
    /// được ném" — khoá được bằng test mà không phải dựng HTTP. Hub cũ trả <c>{"profiles": n}</c>, một tunnel
    /// hỏng trả trang HTML: cả hai đều phải ra <c>null</c>/rỗng chứ không phải một exception làm chết nhịp đồng
    /// bộ.</para>
    /// </summary>
    internal static List<KmProfileItem>? DocBanGopKm(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return null; }
        try
        {
            return System.Text.Json.JsonSerializer
                .Deserialize<KmProfilesPushResponse>(json, JsonWeb)?.HoSoDaGop;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Cấu hình JSON khớp mặc định của ASP.NET (camelCase) — hub ghi body bằng <c>Results.Json</c>.</summary>
    private static readonly System.Text.Json.JsonSerializerOptions JsonWeb =
        new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>Kéo TOÀN BỘ hồ sơ KM trên hub. Trả <c>null</c> = KHÔNG lấy được (offline / timeout / hub CŨ chưa
    /// có route) — caller PHẢI phân biệt với list rỗng ("hub chưa có hồ sơ nào"): <c>null</c> nghĩa là "không
    /// biết" ⇒ giữ nguyên <c>km_config</c> cục bộ, degrade như một máy.</summary>
    public async Task<List<KmProfileItem>?> GetKmProfilesAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<KmProfileItem>>(HubRoutes.KmProfiles, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // huỷ CHỦ ĐỘNG → cho xuyên
        catch { return null; }
    }

    /// <summary>Kéo DANH BẠ sub-acc Đơn hàng GỘP TỪ MỌI MÁY trên Hub (login + shop; KHÔNG mật khẩu/cookie) — máy
    /// MỚI dùng để tạo sẵn bản ghi tài khoản rỗng-mật-khẩu. Trả <c>null</c> = KHÔNG lấy được (offline / timeout /
    /// hub CŨ chưa có route) để caller phân biệt với "danh bạ rỗng" (list rỗng). Dùng _http (control-plane 8s).</summary>
    public async Task<List<OrdersDirectoryAccount>?> GetOrdersAccountsDirectoryAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<OrdersDirectoryAccount>>(HubRoutes.OrdersAccountsDirectory, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // huỷ CHỦ ĐỘNG → cho xuyên
        catch { return null; }
    }

    /// <summary>App check đơn báo số SP đang đăng / hạn mức của một shop (<c>POST orders/shop-product-count</c>). Lỗi HTTP ném HttpRequestException (404 = Hub cũ chưa có route).
    /// Body nhỏ nên dùng _http (timeout ngắn).</summary>
    public async Task<OrdersShopProductCountResult?> PushShopProductCountAsync(OrdersShopProductCountRequest req, CancellationToken ct = default)
    {
        var r = await _http.PostAsJsonAsync(HubRoutes.OrdersShopProductCount, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<OrdersShopProductCountResult>(ct);
    }

    // ── Đơn hàng: client đẩy lô đơn đã sync của 1 shop lên hub (hub tự đăng ký shop theo username) ──
    // Dùng _bulkHttp (timeout dài): lô đơn 1 lượt sync có thể lớn (nhiều KB JSON qua tunnel).
    public async Task<OrdersPushResult?> PushOrdersAsync(OrdersPushRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.OrdersPush, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<OrdersPushResult>(ct);
    }

    // ── Kho dữ liệu SP Harvest: hỏi SP nào ĐÃ có dữ liệu còn hạn (app Harvest bỏ qua, không mở trang) ──
    /// <summary>Hỏi <see cref="HubRoutes.HarvestedProductsKnown"/>: tự khử trùng + bỏ id ≤ 0, chia lô
    /// <see cref="HarvestedKnownLimits.MaxItems"/>, gộp kết quả (itemId → mốc lấy gần nhất). id không có trong kết quả = Hub
    /// chưa có hoặc đã quá hạn <paramref name="maxAgeDays"/>. Dùng _http (body nhỏ, không raw). Lỗi: non-2xx →
    /// HttpRequestException; body không đọc được → InvalidOperationException. Một lô hỏng là ném cả lời gọi — caller (Harvest)
    /// khi đó chỉ dựa vào dữ liệu cục bộ, không được coi phần đã hỏi được là đủ.</summary>
    public async Task<Dictionary<long, DateTimeOffset>> GetHarvestedKnownAsync(IEnumerable<long> itemIds, int maxAgeDays,
        CancellationToken ct = default)
    {
        var known = new Dictionary<long, DateTimeOffset>();
        foreach (var lo in itemIds.Where(i => i > 0).Distinct().Chunk(HarvestedKnownLimits.MaxItems))
        {
            using var r = await _http.PostAsJsonAsync(HubRoutes.HarvestedProductsKnown, new HarvestedKnownRequest([.. lo], maxAgeDays), ct);
            r.EnsureSuccessStatusCode();
            var body = await r.Content.ReadFromJsonAsync<HarvestedKnownResponse>(ct)
                       ?? throw new InvalidOperationException("Hub trả body rỗng cho known.");
            foreach (var it in body.Items ?? []) known[it.ItemId] = it.HarvestedAt;
        }
        return known;
    }

    // ── Kho dữ liệu SP Harvest: đẩy lô SP đã cào (outbox → Hub) ──
    // Dùng _bulkHttp (timeout dài): lô ≤50 SP × 60–120 KB JSON ≈ vài MB qua tunnel. KHÔNG ném theo mã HTTP — worker
    // outbox cần phân biệt 400 batch-too-large / 400 khác / 413 / 500 / 503 / 401 để chọn hành động; chỉ lỗi MẠNG
    // (HttpRequestException) và timeout (TaskCanceledException khi ct chưa huỷ) mới ném.
    /// <summary>POST lô lên <see cref="HubRoutes.HarvestedProductsBatch"/>. Trả mã HTTP; <c>Body</c> = phản hồi đã parse
    /// khi 2xx (null nếu body không đọc được); <c>ErrorCode</c> = trường <c>error</c> trong body JSON của phản hồi lỗi
    /// (vd <c>batch-too-large</c>, <c>client-now</c>, <c>pg-not-ready</c>) nếu có.</summary>
    public async Task<(HttpStatusCode Status, HarvestedProductBatchResponse? Body, string? ErrorCode)> PostHarvestedBatchAsync(
        HarvestedProductBatchRequest request, CancellationToken ct = default)
    {
        using var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.HarvestedProductsBatch, request, ct);
        if (r.IsSuccessStatusCode)
        {
            try { return (r.StatusCode, await r.Content.ReadFromJsonAsync<HarvestedProductBatchResponse>(ct), null); }
            catch (JsonException) { return (r.StatusCode, null, null); }
            catch (NotSupportedException) { return (r.StatusCode, null, null); }
        }
        string? code = null;
        try
        {
            var text = await r.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                code = e.GetString();
        }
        catch (JsonException) { /* body không phải JSON (proxy/Cloudflare) → không có mã */ }
        return (r.StatusCode, null, code);
    }

    // ── Kho dữ liệu SP Harvest: ĐỌC theo itemId (đường bước đăng SP lên Shopee dùng) ──
    /// <summary>Đọc SP đã harvest theo danh sách itemId qua <see cref="HubRoutes.HarvestedProductsByItems"/>: tự khử trùng,
    /// chia lô <see cref="HarvestedProductLimits.MaxByItems"/>, gộp kết quả (theo thứ tự id đầu vào, đã khử trùng). id chưa
    /// có dữ liệu thì không có trong kết quả — caller tự đánh "chưa harvest". Dùng _bulkHttp (mỗi lô ~4 MB raw). Lỗi:
    /// non-2xx → HttpRequestException (StatusCode phân biệt 503 pg-not-ready / 400 với mất mạng); body không đọc được →
    /// InvalidOperationException. Một lô hỏng là ném cả lời gọi (không trả kết quả thiếu âm thầm).</summary>
    public async Task<List<HarvestedItemData>> GetHarvestedByItemsAsync(IEnumerable<long> itemIds, CancellationToken ct = default)
    {
        var all = new List<HarvestedItemData>();
        foreach (var lo in itemIds.Distinct().Chunk(HarvestedProductLimits.MaxByItems))
        {
            using var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.HarvestedProductsByItems, new HarvestedByItemsRequest([.. lo]), ct);
            r.EnsureSuccessStatusCode();
            var body = await r.Content.ReadFromJsonAsync<HarvestedByItemsResponse>(ct)
                       ?? throw new InvalidOperationException("Hub trả body rỗng cho by-items.");
            all.AddRange(body.Items ?? []);
        }
        return all;
    }

    // ── Kho ảnh CÔNG KHAI có hạn: đẩy 1 ảnh (JPG/PNG ≤ 2 MB) để Shopee kéo qua URL không token ──
    /// <summary>PUT 1 ảnh lên <see cref="HubRoutes.PublicMedia"/>. KHÔNG ném theo mã HTTP (caller phân biệt 507
    /// <c>media-quota-exceeded</c> / <c>disk-low</c> → dừng lượt, 503 <c>public-base-url-missing</c> → Hub cấu hình thiếu,
    /// 413 <c>too-large</c>, 415 <c>unsupported-type</c>, 401); chỉ lỗi mạng / timeout mới ném.
    /// <para>Trả <c>Body</c> khác null CHỈ KHI thành công trọn vẹn: 2xx + body đọc được + <c>Url</c> là URL https công
    /// khai (host không phải localhost / loopback / IP riêng). KHÔNG tự ghép <see cref="BaseUrl"/> (địa chỉ client dùng
    /// có thể là LAN/tunnel nội bộ mà Shopee không kéo được). 2xx mà không đạt các điều kiện trên → client tự gán
    /// <see cref="HttpStatusCode.BadGateway"/> + <c>ErrorCode</c> <c>bad-response</c> (body null/JSON hỏng),
    /// <c>url-missing</c> hoặc <c>url-not-public</c> — LUÔN có ErrorCode.</para>
    /// <para>502 cũng có thể đến THẬT từ Cloudflare khi tunnel/origin lỗi (body HTML, không có mã). Phân biệt bằng
    /// <c>ErrorCode</c>: 502 CÓ mã = cấu hình hỏng, ảnh CÓ THỂ đã được lưu trên Hub (nằm tới khi hết hạn) — KHÔNG thử lại,
    /// dừng lượt và báo; 502 KHÔNG mã = lỗi tạm thời đường truyền — thử lại được.</para></summary>
    public async Task<(HttpStatusCode Status, PublicMediaUploadResponse? Body, string? ErrorCode)> UploadPublicMediaAsync(
        byte[] image, CancellationToken ct = default)
    {
        using var content = new ByteArrayContent(image);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var r = await _bulkHttp.PutAsync(HubRoutes.PublicMedia, content, ct);
        if (r.IsSuccessStatusCode)
        {
            PublicMediaUploadResponse? body;
            try { body = await r.Content.ReadFromJsonAsync<PublicMediaUploadResponse>(ct); }
            catch (JsonException) { body = null; }
            catch (NotSupportedException) { body = null; }
            if (body is null) return (HttpStatusCode.BadGateway, null, "bad-response");
            if (string.IsNullOrWhiteSpace(body.Url)) return (HttpStatusCode.BadGateway, null, "url-missing");
            if (!IsPublicHttpsUrl(body.Url)) return (HttpStatusCode.BadGateway, null, "url-not-public");
            return (r.StatusCode, body, null);
        }
        string? code = null;
        try
        {
            var text = await r.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                code = e.GetString();
        }
        catch (JsonException) { /* body không phải JSON (proxy/Cloudflare) → không có mã */ }
        return (r.StatusCode, null, code);
    }

    /// <summary>URL Shopee kéo được: tuyệt đối, https, host là tên miền có ít nhất một dấu chấm (không phải tên một nhãn
    /// kiểu <c>hub</c>), không phải <c>localhost</c> / <c>*.localhost</c> (kể cả dấu chấm cuối), không phải IP không định
    /// tuyến công khai: IPv4 0/8, 10/8, 100.64/10, 127/8, 169.254/16, 172.16/12, 192.168/16; IPv6 <c>::</c>, <c>::1</c>,
    /// fe80::/10, fc00::/7 (IPv4 nhúng trong IPv6 xét theo IPv4).</summary>
    internal static bool IsPublicHttpsUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return false;
        var host = u.IdnHost.Trim('[', ']').TrimEnd('.');
        if (host.Length == 0 || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return false;
        if (!IPAddress.TryParse(host, out var ip)) return host.Contains('.');
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return !(ip.Equals(IPAddress.IPv6Any) || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) || (b[0] & 0xFE) == 0xFC);
        return !(b[0] == 0 || b[0] == 10 || (b[0] == 100 && (b[1] & 0xC0) == 64) || (b[0] == 169 && b[1] == 254)
                 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168));
    }

    /// <summary>Xoá 1 ảnh ở kho công khai theo <c>Path</c> Hub trả lúc upload (vd <c>/api/media/…jpg</c>). 200 và 404 đều
    /// là xong (404 = đã không còn: đã xoá / job dọn đã dọn). Path không thuộc kho ảnh → false, không gọi Hub. Mã khác hoặc
    /// lỗi mạng → false, không ném (như <see cref="DeleteFileAsync"/>); huỷ của caller thì ném tiếp. Dùng _http.</summary>
    public async Task<bool> DeletePublicMediaAsync(string path, CancellationToken ct = default)
    {
        var prefix = HubRoutes.PublicMedia + "/";
        if (string.IsNullOrEmpty(path) || !path.StartsWith(prefix, StringComparison.Ordinal)
            || path.Length == prefix.Length || path.IndexOf('/', prefix.Length) >= 0) return false;
        try
        {
            using var r = await _http.DeleteAsync(prefix + Uri.EscapeDataString(path[prefix.Length..]), ct);
            return r.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    // ── Kho ẢNH GỐC trên Hub (GĐ9): Harvest đẩy ảnh lúc cào, Upload lấy link ảnh đổi MD5 theo shop ──
    /// <summary>Hỏi <see cref="HubRoutes.SourceImagesMissing"/> những id kho gốc CHƯA có: khử trùng, chia lô
    /// <see cref="SourceImageLimits.MaxIdsPerCall"/>, gộp theo thứ tự đầu vào. id sai luật
    /// (<see cref="SourceImageLimits.IsValidId"/>) → ArgumentException TRƯỚC khi gọi Hub (Hub sẽ 400 cả lô). Dùng _http.
    /// Lỗi: non-2xx → HttpRequestException; body không đọc được → InvalidOperationException; một lô hỏng là ném cả lời
    /// gọi.</summary>
    public async Task<List<string>> GetMissingSourceImagesAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var all = DistinctValidSourceIds(ids);
        var missing = new List<string>();
        foreach (var lo in all.Chunk(SourceImageLimits.MaxIdsPerCall))
        {
            using var r = await _http.PostAsJsonAsync(HubRoutes.SourceImagesMissing, new SourceImageIdsRequest([.. lo]), ct);
            r.EnsureSuccessStatusCode();
            var body = await r.Content.ReadFromJsonAsync<SourceImageMissingResponse>(ct)
                       ?? throw new InvalidOperationException("Hub trả body rỗng cho source-images/missing.");
            missing.AddRange(body.Missing ?? []);
        }
        return missing;
    }

    /// <summary>PUT 1 ảnh gốc (JPEG/PNG ≤ <see cref="SourceImageLimits.MaxBytes"/>) lên
    /// <see cref="HubRoutes.SourceImages"/>/<paramref name="id"/>. Idempotent: id đã có ảnh dùng được → 200
    /// <c>Existed=true</c>, Hub không ghi lại; có file hỏng → Hub THAY, <c>Replaced=true</c>. KHÔNG ném theo mã HTTP (caller
    /// phân biệt 507 <c>source-quota-exceeded</c> / <c>disk-low</c> → dừng đẩy; 413 <c>too-large</c> / 415
    /// <c>unsupported-type</c> (WebP…) / 400 <c>corrupt-image</c> → bỏ ảnh đó; 401); chỉ lỗi mạng / timeout mới ném. id sai
    /// luật → ArgumentException. 2xx mà body hỏng → (502, null, <c>bad-response</c>). Dùng _bulkHttp.</summary>
    public async Task<(HttpStatusCode Status, SourceImagePutResponse? Body, string? ErrorCode)> PutSourceImageAsync(
        string id, byte[] image, CancellationToken ct = default)
    {
        if (!SourceImageLimits.IsValidId(id)) throw new ArgumentException($"mã ảnh sai luật: '{id}'", nameof(id));
        using var content = new ByteArrayContent(image);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var r = await _bulkHttp.PutAsync(HubRoutes.SourceImages + "/" + id, content, ct);
        if (!r.IsSuccessStatusCode) return (r.StatusCode, null, await ReadErrorCodeAsync(r, ct));
        SourceImagePutResponse? body;
        try { body = await r.Content.ReadFromJsonAsync<SourceImagePutResponse>(ct); }
        catch (JsonException) { body = null; }
        catch (NotSupportedException) { body = null; }
        return body is null ? (HttpStatusCode.BadGateway, null, "bad-response") : (r.StatusCode, body, null);
    }

    /// <summary>Lấy link công khai ảnh ĐỔI MD5 theo shop (<see cref="HubRoutes.SourceImagesLinks"/>): khử trùng, chia lô
    /// <see cref="SourceImageLimits.MaxIdsPerCall"/>, gộp <c>Items</c> + <c>Missing</c> theo thứ tự đầu vào. Link không hạn
    /// (Hub đổi MD5 lúc Shopee đến lấy), sống chừng nào ảnh gốc còn đúng bytes đó; <c>Missing</c> = chưa có hoặc ảnh gốc hỏng
    /// (dự phòng: tải CDN). id sai luật hoặc shopKey rỗng / dài quá
    /// <see cref="SourceImageLimits.MaxShopKeyLength"/> → ArgumentException. KHÔNG ném theo mã HTTP: lô đầu tiên non-2xx →
    /// trả (mã, null, mã lỗi Hub, vd 503 <c>public-base-url-missing</c>) và bỏ kết quả các lô trước (gọi lại là ra y hệt,
    /// Hub không ghi gì). 2xx mà body hỏng → (502, null, <c>bad-response</c>); có URL không phải https công khai
    /// (<see cref="IsPublicHttpsUrl"/>) → (502, null, <c>url-not-public</c>). Dùng _http.</summary>
    public async Task<(HttpStatusCode Status, SourceImageLinksResponse? Body, string? ErrorCode)> GetSourceImageLinksAsync(
        string shopKey, IEnumerable<string> ids, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(shopKey) || shopKey.Length > SourceImageLimits.MaxShopKeyLength)
            throw new ArgumentException($"shopKey phải dài 1..{SourceImageLimits.MaxShopKeyLength} ký tự", nameof(shopKey));
        var all = DistinctValidSourceIds(ids);
        var items = new List<SourceImageLink>();
        var missing = new List<string>();
        foreach (var lo in all.Chunk(SourceImageLimits.MaxIdsPerCall))
        {
            using var r = await _http.PostAsJsonAsync(HubRoutes.SourceImagesLinks, new SourceImageLinksRequest(shopKey, [.. lo]), ct);
            if (!r.IsSuccessStatusCode) return (r.StatusCode, null, await ReadErrorCodeAsync(r, ct));
            SourceImageLinksResponse? body;
            try { body = await r.Content.ReadFromJsonAsync<SourceImageLinksResponse>(ct); }
            catch (JsonException) { body = null; }
            catch (NotSupportedException) { body = null; }
            if (body?.Items is null || body.Missing is null) return (HttpStatusCode.BadGateway, null, "bad-response");
            if (body.Items.Any(i => !IsPublicHttpsUrl(i.Url)))
                return (HttpStatusCode.BadGateway, null, "url-not-public");
            items.AddRange(body.Items);
            missing.AddRange(body.Missing);
        }
        return (HttpStatusCode.OK, new SourceImageLinksResponse(items, missing), null);
    }

    /// <summary>Lấy link công khai ảnh ĐỔI MD5 theo nhiều <c>(shopKey, ids)</c> trong một/vài lần gọi
    /// (<see cref="HubRoutes.SourceImagesLinksBatch"/>): tự chia lô theo <see cref="SourceImageLimits.MaxBatchGroups"/> /
    /// <see cref="SourceImageLimits.MaxBatchTotalIds"/> và gộp kết quả theo từng <c>shopKey</c>. Dùng <c>_bulkHttp</c> (payload lớn).
    /// Nếu Hub cũ chưa có route này (trả 404 hoặc 405 do khớp route <c>/api/source-images/{id}</c>), tự rơi về
    /// <see cref="GetSourceImageLinksAsync"/> song song (tối đa 8 luồng) cho từng nhóm — vẫn ra đúng MD5 riêng.</summary>
    public async Task<(HttpStatusCode Status, SourceImageLinksBatchResponse? Body, string? ErrorCode)> GetSourceImageLinksBatchAsync(
        IReadOnlyList<(string ShopKey, IEnumerable<string> Ids)> requests, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        // Validate + gom các nhóm cùng shopKey (giữ thứ tự xuất hiện đầu tiên) + tách nhóm > MaxIdsPerCall thành lô con.
        var order = new List<string>();
        var byShop = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var seenByShop = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (shopKey, ids) in requests)
        {
            if (string.IsNullOrEmpty(shopKey) || shopKey.Length > SourceImageLimits.MaxShopKeyLength)
                throw new ArgumentException($"shopKey phải dài 1..{SourceImageLimits.MaxShopKeyLength} ký tự", nameof(requests));
            var valid = DistinctValidSourceIds(ids);
            if (!byShop.TryGetValue(shopKey, out var list))
            {
                order.Add(shopKey);
                byShop[shopKey] = list = [];
                seenByShop[shopKey] = new HashSet<string>(StringComparer.Ordinal);
            }
            var seen = seenByShop[shopKey];
            foreach (var id in valid)
                if (seen.Add(id)) list.Add(id);
        }
        if (order.Count == 0) return (HttpStatusCode.OK, new SourceImageLinksBatchResponse([]), null);

        var subGroups = new List<SourceImageLinksRequest>();
        foreach (var shop in order)
        {
            var ids = byShop[shop];
            if (ids.Count == 0) continue;
            foreach (var lo in ids.Chunk(SourceImageLimits.MaxIdsPerCall))
                subGroups.Add(new SourceImageLinksRequest(shop, [.. lo]));
        }
        if (subGroups.Count == 0)
            return (HttpStatusCode.OK, new SourceImageLinksBatchResponse(order.Select(s => new SourceImageLinksBatchGroup(s, [], [])).ToList()), null);

        var mergedItems = order.ToDictionary(s => s, _ => new List<SourceImageLink>(), StringComparer.Ordinal);
        var mergedMissing = order.ToDictionary(s => s, _ => new List<string>(), StringComparer.Ordinal);
        var fallbackSingle = false;
        var idx = 0;
        while (idx < subGroups.Count && !fallbackSingle)
        {
            var chunk = new List<SourceImageLinksRequest>();
            var count = 0;
            while (idx < subGroups.Count
                   && chunk.Count < SourceImageLimits.MaxBatchGroups
                   && count + subGroups[idx].Ids!.Count <= SourceImageLimits.MaxBatchTotalIds)
            {
                chunk.Add(subGroups[idx]);
                count += subGroups[idx].Ids!.Count;
                idx++;
            }
            using var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.SourceImagesLinksBatch, new SourceImageLinksBatchRequest(chunk), ct);
            if (r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                fallbackSingle = true;
                break;
            }
            if (!r.IsSuccessStatusCode) return (r.StatusCode, null, await ReadErrorCodeAsync(r, ct));
            SourceImageLinksBatchResponse? body;
            try { body = await r.Content.ReadFromJsonAsync<SourceImageLinksBatchResponse>(ct); }
            catch (JsonException) { body = null; }
            catch (NotSupportedException) { body = null; }
            if (body?.Groups is null || body.Groups.Count != chunk.Count)
                return (HttpStatusCode.BadGateway, null, "bad-response");
            for (var i = 0; i < body.Groups.Count; i++)
            {
                var g = body.Groups[i];
                if (g?.Items is null || g.Missing is null || !string.Equals(g.ShopKey, chunk[i].ShopKey, StringComparison.Ordinal))
                    return (HttpStatusCode.BadGateway, null, "bad-response");
                if (g.Items.Any(x => !IsPublicHttpsUrl(x.Url)))
                    return (HttpStatusCode.BadGateway, null, "url-not-public");
                mergedItems[g.ShopKey].AddRange(g.Items);
                mergedMissing[g.ShopKey].AddRange(g.Missing);
            }
        }

        if (fallbackSingle)
        {
            foreach (var shop in order)
            {
                mergedItems[shop].Clear();
                mergedMissing[shop].Clear();
            }
            using var gate = new SemaphoreSlim(8, 8);
            var results = await Task.WhenAll(order.Select(async shop =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var res = await GetSourceImageLinksAsync(shop, byShop[shop], ct).ConfigureAwait(false);
                    return (Shop: shop, res.Status, res.Body, res.ErrorCode);
                }
                finally { gate.Release(); }
            })).ConfigureAwait(false);
            foreach (var (shop, status, body, error) in results)
            {
                if (body is null) return (status, null, error);
                mergedItems[shop].AddRange(body.Items);
                mergedMissing[shop].AddRange(body.Missing);
            }
        }

        return (HttpStatusCode.OK, new SourceImageLinksBatchResponse(
            order.Select(s => new SourceImageLinksBatchGroup(s, mergedItems[s], mergedMissing[s])).ToList()), null);
    }

    /// <summary>Xoá 1 ảnh gốc (DELETE <see cref="HubRoutes.SourceImages"/>/<paramref name="id"/>). true = đã xoá; false = Hub
    /// không có ảnh đó (404). id sai luật → ArgumentException; mã khác → HttpRequestException. Link đã phát của ảnh đó hỏng.
    /// Dùng _http.</summary>
    public async Task<bool> DeleteSourceImageAsync(string id, CancellationToken ct = default)
    {
        if (!SourceImageLimits.IsValidId(id)) throw new ArgumentException($"mã ảnh sai luật: '{id}'", nameof(id));
        using var r = await _http.DeleteAsync(HubRoutes.SourceImages + "/" + id, ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return false;
        r.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>Dung lượng Hub (<see cref="HubRoutes.SourceImagesStats"/>): ổ đĩa, kho gốc, kho ảnh tạm. Lỗi: non-2xx →
    /// HttpRequestException; body không đọc được → InvalidOperationException. Dùng _http.</summary>
    public async Task<SourceImageStatsResponse> GetSourceImageStatsAsync(CancellationToken ct = default) =>
        await _http.GetFromJsonAsync<SourceImageStatsResponse>(HubRoutes.SourceImagesStats, ct)
        ?? throw new InvalidOperationException("Hub trả body rỗng cho source-images/stats.");

    /// <summary>Xoá SẠCH kho ảnh gốc trên Hub (DELETE <see cref="HubRoutes.SourceImages"/>, tự gửi chuỗi xác nhận
    /// <see cref="SourceImageLimits.DeleteAllConfirm"/>) — gọi viên phải hỏi người dùng TRƯỚC: link ảnh của các file đã xuất
    /// mà chưa đẩy lên Shopee sẽ hỏng. Không đụng kho ảnh tạm. <c>Remaining</c> = số Hub đếm lại sau khi xoá (khác 0 = còn
    /// file không xoá được). Lỗi: non-2xx → HttpRequestException. Dùng _bulkHttp (xoá vài chục nghìn file có thể lâu).</summary>
    public async Task<SourceImageDeleteAllResponse> DeleteAllSourceImagesAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, HubRoutes.SourceImages)
        {
            Content = JsonContent.Create(new SourceImageDeleteAllRequest(SourceImageLimits.DeleteAllConfirm)),
        };
        using var r = await _bulkHttp.SendAsync(req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SourceImageDeleteAllResponse>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho DELETE source-images.");
    }

    // ── "SP trên Shopee" của từng shop — CHỈ phần app check đơn (suite) cần: đẩy ảnh chụp sau check đơn + tự ghép shop (plans/2026-11-30-dong-bo-sp-sau-check-don.md).
    //    Bản đầy đủ (đọc SP, by-sku, sales, yêu cầu xoá…) nằm ở workspace/src/Shopee.Core/Coordination/HubClient.cs (app Product Man). ──

    /// <summary>Gửi MỘT phần ảnh chụp của lượt đồng bộ (<see cref="HubRoutes.SellerShops"/>/{shopId}/sync). Lỗi: non-2xx (400 body hỏng, 409 <c>sync-incomplete</c>…) →
    /// HttpRequestException (kèm <c>StatusCode</c>). Dùng _bulkHttp (body vài trăm KB qua tunnel).</summary>
    public async Task<SellerShopSyncResponse> SyncSellerShopAsync(long shopId, SellerShopSyncRequest request, CancellationToken ct = default)
    {
        // Encoder NỚI (vòng sửa 1, H5): mặc định của System.Text.Json thoát MỌI ký tự ngoài ASCII thành \\uXXXX — tiếng Việt phình gấp ~6 lần và <c>variations</c> (đo bằng ký tự
        // JSON thô) có thể vượt trần 64KB của Hub dù extension gửi dưới trần. UnsafeRelaxedJsonEscaping giữ nguyên chữ có dấu (body là JSON, không phải HTML).
        using var r = await _bulkHttp.PostAsJsonAsync(SellerShopUrl(shopId, "/sync"), request, SyncJsonOptions, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopSyncResponse>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops sync.");
    }

    /// <summary>
    /// Lệnh CHỐT RIÊNG của "đọc dần" (<c>POST {shopId}/doc-dan-chot</c>, xem <see cref="SellerShopDocDanChotRequest"/>). Phân loại phản hồi: 2xx ⇒ <see cref="SellerShopDocDanChotKetCuc.ThanhCong"/> (body không phải JSON của lệnh
    /// ⇒ <see cref="SellerShopDocDanChotKetCuc.HubChuaHoTro"/>); 409 <c>hub-newer</c> ⇒ HubMoiHon kèm mốc; 404 <c>shop-unknown</c> ⇒ ShopChuaCo; 404 / 405 / 501 KHÔNG kèm mã lỗi nhận ra ⇒ HubChuaHoTro (Hub chưa deploy);
    /// còn lại non-2xx ⇒ HttpRequestException kèm <c>StatusCode</c> (400 = Hub từ chối riêng dữ liệu, 5xx / 401 / 403 / 408 / 429 = đường truyền). Dùng _bulkHttp.
    /// </summary>
    public async Task<SellerShopDocDanChotKq> ChotDocDanSellerShopAsync(long shopId, SellerShopDocDanChotRequest request, CancellationToken ct = default)
    {
        using var r = await _bulkHttp.PostAsJsonAsync(SellerShopUrl(shopId, "/doc-dan-chot"), request, SyncJsonOptions, ct);
        if (r.IsSuccessStatusCode)
        {
            try
            {
                var ph = await r.Content.ReadFromJsonAsync<SellerShopDocDanChotResponse>(SyncJsonOptions, ct);
                return ph is { SyncId: not null } ? new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.ThanhCong, ph) : new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubChuaHoTro);
            }
            catch (JsonException) { return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubChuaHoTro); }
            catch (NotSupportedException) { return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubChuaHoTro); }
        }

        var (ma, goc) = await ReadErrorBodyAsync(r, ct);
        if (r.StatusCode == HttpStatusCode.Conflict && ma == SellerShopDocDanChotErrors.HubNewer)
        {
            DateTimeOffset? moc = goc is { } g && g.TryGetProperty("lastSyncAt", out var l) && l.ValueKind == JsonValueKind.String && l.TryGetDateTimeOffset(out var t) ? t : null;
            return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubMoiHon, null, moc);
        }

        if (r.StatusCode == HttpStatusCode.NotFound && ma == SellerShopDocDanChotErrors.ShopUnknown)
        {
            return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.ShopChuaCo);
        }

        if (r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented && ma is null)
        {
            return new SellerShopDocDanChotKq(SellerShopDocDanChotKetCuc.HubChuaHoTro);
        }

        throw new HttpRequestException($"Hub từ chối lệnh chốt đọc dần ({(int)r.StatusCode} {ma ?? r.ReasonPhrase}).", null, r.StatusCode);
    }

    /// <summary>Mã <c>error</c> + gốc JSON của body lỗi; body không phải JSON object ⇒ (null, null).</summary>
    private static async Task<(string? Ma, JsonElement? Goc)> ReadErrorBodyAsync(HttpResponseMessage r, CancellationToken ct)
    {
        try
        {
            var text = await r.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var goc = doc.RootElement.Clone();
                return (goc.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null, goc);
            }
        }
        catch (JsonException) { }
        return (null, null);
    }

    /// <summary>Các shop đã đồng bộ (GET <see cref="HubRoutes.SellerShops"/>). Lỗi: non-2xx → HttpRequestException. Dùng _http.</summary>
    public async Task<List<SellerShopInfo>> GetSellerShopsAsync(CancellationToken ct = default) =>
        (await _http.GetFromJsonAsync<SellerShopListResponse>(HubRoutes.SellerShops, ct)
         ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops.")).Shops ?? [];

    /// <summary>HẾT SP của shop (lặp các trang <c>products</c>, mỗi trang ≤ <see cref="SellerShopLimits.MaxProductsPage"/>), xếp itemId tăng.
    /// <paramref name="status"/> null/rỗng = mọi trạng thái; <paramref name="includeGone"/> = kèm SP đã mất. Hub trả con trỏ không tiến →
    /// InvalidOperationException. Dùng _bulkHttp.</summary>
    public async Task<List<SellerShopProduct>> GetSellerShopProductsAsync(long shopId, string? status = null, bool includeGone = false,
        CancellationToken ct = default)
    {
        var all = new List<SellerShopProduct>();
        long after = 0;
        while (true)
        {
            var url = SellerShopUrl(shopId, "/products") + $"?includeGone={(includeGone ? "true" : "false")}"
                      + $"&afterItemId={after.ToString(CultureInfo.InvariantCulture)}"
                      + (string.IsNullOrWhiteSpace(status) ? "" : "&status=" + Uri.EscapeDataString(status.Trim()));
            var page = await _bulkHttp.GetFromJsonAsync<SellerShopProductsPage>(url, ct)
                       ?? throw new InvalidOperationException("Hub trả trang rỗng (null) cho seller-shops products.");
            all.AddRange(page.Items ?? []);
            if (page.NextAfterItemId is not { } next) return all;
            if (next <= after) throw new InvalidOperationException("Hub trả con trỏ trang không tiến.");
            after = next;
        }
    }

    /// <summary>SP của shop (mọi trạng thái, KỂ CẢ SP đã mất) có SKU sản phẩm khớp một trong <paramref name="skus"/> (<c>by-sku</c>, không
    /// phân biệt hoa thường): trim + khử trùng (không phân biệt hoa thường),
    /// chia lô <see cref="SellerShopLimits.MaxSkusPerCall"/>, gộp kết quả (khử trùng theo itemId). <c>Synced</c> / <c>LastSyncAt</c> lấy từ
    /// lần gọi đầu (hoặc một lần gọi rỗng khi không có SKU). Một lô lỗi là ném cả lời gọi — KHÔNG trả kết quả thiếu (chống trùng thiếu là
    /// xuất trùng âm thầm): non-2xx → HttpRequestException; body không đọc được → InvalidOperationException. Dùng _http.</summary>
    public async Task<SellerShopBySkuResponse> GetSellerShopBySkuAsync(long shopId, IEnumerable<string> skus, CancellationToken ct = default)
    {
        var list = skus.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var items = new List<SellerShopProduct>();
        var seen = new HashSet<long>();
        SellerShopBySkuResponse? first = null;
        var lots = list.Count == 0 ? [Array.Empty<string>()] : list.Chunk(SellerShopLimits.MaxSkusPerCall).ToArray();
        foreach (var lo in lots)
        {
            using var r = await _http.PostAsJsonAsync(SellerShopUrl(shopId, "/by-sku"), new SellerShopBySkuRequest([.. lo]), ct);
            r.EnsureSuccessStatusCode();
            var body = await r.Content.ReadFromJsonAsync<SellerShopBySkuResponse>(ct)
                       ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops by-sku.");
            first ??= body;
            foreach (var p in body.Items ?? []) if (seen.Add(p.ItemId)) items.Add(p);
        }
        return new SellerShopBySkuResponse(first!.Synced, first.LastSyncAt, items);
    }

    /// <summary>Tra SKU → dòng Product Man của MỌI shop (<see cref="HubRoutes.ProductsBySkus"/>): chuẩn hoá (trim, bỏ rỗng, khử trùng không phân biệt hoa thường), chia lô 2000, nối kết quả.
    /// Một lô lỗi là ném cả lời gọi (không trả thiếu): non-2xx → HttpRequestException; body rỗng → InvalidOperationException. Dùng _http.</summary>
    public async Task<List<ProductSkuRow>> FindProductsBySkusAsync(IEnumerable<string> skus, CancellationToken ct = default)
    {
        var list = skus.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var items = new List<ProductSkuRow>();
        foreach (var lo in list.Chunk(SellerShopLimits.MaxSkusPerCall))
        {
            using var r = await _http.PostAsJsonAsync(HubRoutes.ProductsBySkus, new ProductBySkusRequest([.. lo]), ct);
            r.EnsureSuccessStatusCode();
            var body = await r.Content.ReadFromJsonAsync<ProductBySkusResponse>(ct)
                       ?? throw new InvalidOperationException("Hub trả body rỗng cho products by-skus.");
            items.AddRange(body.Items ?? []);
        }
        return items;
    }

    // ── GĐ15 "Shopee Product Man": ghép shop bán ↔ shop check đơn, "bán gần nhất" của SP ──

    /// <summary>Các shop bên app check đơn (bảng <c>shops</c> của Hub; chỉ id / tên / username) để ghép với shop bán
    /// (<see cref="HubRoutes.SellerShopOrdersShops"/>). Lỗi: non-2xx → HttpRequestException. Dùng _http.</summary>
    public async Task<List<SellerShopOrdersShop>> GetSellerShopOrdersShopsAsync(CancellationToken ct = default) =>
        (await _http.GetFromJsonAsync<SellerShopOrdersShopListResponse>(HubRoutes.SellerShopOrdersShops, ct)
         ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops orders-shops.")).Shops ?? [];

    /// <summary>Check Đơn báo các shop đã mất khỏi tài khoản (<c>POST /api/seller-shops/orders-shops/prune</c>).
    /// Hub cũ chưa có route (404 / 405 / 501) → trả <c>null</c>; mã lỗi khác → <see cref="HttpRequestException"/>.</summary>
    public async Task<SellerShopPruneResponse?> PruneOrdersShopsAsync(SellerShopPruneRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var r = await _http.PostAsJsonAsync(HubRoutes.SellerShopOrdersShopsPrune, request, ct);
        if (r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopPruneResponse>(ct);
    }

    /// <summary>Xoá cứng kho SP của shop <paramref name="shopId"/> trên Hub (<c>DELETE /api/seller-shops/{shopId}</c>).
    /// <c>2xx</c> chỉ trả <c>true</c> khi body JSON đúng <see cref="SellerShopDeleteShopResponse"/> khớp <paramref name="shopId"/>;
    /// <c>404</c> chỉ trả <c>true</c> khi body có <c>error = "shop-not-found"</c> (route lạ trên Hub cũ chưa deploy trả <c>404</c> rỗng → <c>false</c>);
    /// <c>405/501/409</c> → <c>false</c>; mã lỗi khác → ném <see cref="HttpRequestException"/>.</summary>
    public async Task<bool> DeleteSellerShopAsync(long shopId, CancellationToken ct = default)
    {
        if (shopId <= 0) throw new ArgumentOutOfRangeException(nameof(shopId), "shop_id phải > 0");
        using var r = await _http.DeleteAsync(SellerShopUrl(shopId, ""), ct);
        if (r.StatusCode == HttpStatusCode.NotFound)
        {
            var (ma, _) = await ReadErrorBodyAsync(r, ct);
            return string.Equals(ma, "shop-not-found", StringComparison.Ordinal);
        }
        if (r.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented or HttpStatusCode.Conflict) return false;
        r.EnsureSuccessStatusCode();
        try
        {
            var body = await r.Content.ReadFromJsonAsync<SellerShopDeleteShopResponse>(ct);
            return body is not null && body.ShopId == shopId;
        }
        catch (JsonException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    /// <summary>Ghép shop bán <paramref name="shopId"/> với shop check đơn <paramref name="ordersShopId"/> (null = bỏ ghép) —
    /// <c>PUT {shopId}/orders-shop</c>. Lỗi: 400 <c>orders-shop-not-found</c> / 404 <c>shop-not-found</c> → HttpRequestException kèm mã
    /// lỗi của Hub trong message. Dùng _http.</summary>
    public async Task<SellerShopOrdersShopResponse> SetSellerShopOrdersShopAsync(long shopId, long? ordersShopId, CancellationToken ct = default)
    {
        using var r = await _http.PutAsJsonAsync(SellerShopUrl(shopId, "/orders-shop"), new SellerShopOrdersShopRequest(ordersShopId), ct);
        if (!r.IsSuccessStatusCode)
            throw new HttpRequestException($"Hub từ chối ghép shop ({(int)r.StatusCode} {await ReadErrorCodeAsync(r, ct) ?? r.ReasonPhrase}).", null, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<SellerShopOrdersShopResponse>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops orders-shop.");
    }

    // ── Xoá SP đang bán theo yêu cầu của Product Man — phía APP CHECK ĐƠN tự thực thi (token Hub không rời process; extension chỉ nói chuyện với Shopee) ──

    /// <summary>App check đơn báo vừa ghé shop <paramref name="req"/> (<c>POST orders/shop-visit</c>). Lỗi HTTP ném (404 = Hub cũ). Dùng _http.</summary>
    public async Task<bool> PushOrdersShopVisitAsync(OrdersShopVisitRequest req, CancellationToken ct = default)
    {
        using var r = await _http.PostAsJsonAsync(HubRoutes.OrdersShopVisit, req, ct);
        r.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>"Bán gần nhất" + số đơn của từng SP chưa mất của shop (<c>GET {shopId}/sales</c>). <b>null</b> = shop CHƯA ghép shop check
    /// đơn (409 <c>orders-shop-not-linked</c>). <paramref name="days"/> (1..3650) = cửa sổ N ngày để Hub tính khoảng trống đơn + tỉ lệ khớp. Lỗi khác (404, 5xx) → HttpRequestException. Dùng _bulkHttp (quét hết đơn của shop).</summary>
    public async Task<SellerShopSalesResponse?> GetSellerShopSalesAsync(long shopId, int? days = null, CancellationToken ct = default)
    {
        var url = SellerShopUrl(shopId, "/sales") + (days is { } n ? "?days=" + n.ToString(CultureInfo.InvariantCulture) : "");
        using var r = await _bulkHttp.GetAsync(url, ct);
        if (r.StatusCode == HttpStatusCode.Conflict && await ReadErrorCodeAsync(r, ct) == "orders-shop-not-linked") return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopSalesResponse>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops sales.");
    }

    // ── GĐ15 đợt 2: yêu cầu xoá SP đang hoạt động (app tạo → extension xoá trên Seller Centre → Hub gỡ dòng SP) ──

    /// <summary>Tạo yêu cầu xoá <paramref name="itemIds"/> của shop (<c>POST {shopId}/delete-requests</c>): Hub lọc lại bằng số liệu bán mới với
    /// <paramref name="days"/> ngày, chỉ lưu SP còn đủ điều kiện (<see cref="SellerShopDeleteRequestInfo.RequestedCount"/>; số bị loại ở
    /// <see cref="SellerShopDeleteRequestInfo.ExcludedCount"/>) và huỷ yêu cầu pending cũ của shop. Hub từ chối (400 body sai / id không thuộc shop,
    /// 404 shop, 409 <c>orders-shop-not-linked</c> / <c>no-eligible-items</c>) → HttpRequestException kèm mã lỗi của Hub trong message và
    /// <see cref="HttpRequestException.StatusCode"/>. <paramref name="mode"/> = <see cref="SellerShopDeleteModes"/> (null = <c>unsold</c>; <c>manual</c> = xoá thủ công, <paramref name="days"/> nên = 0). Dùng _http.</summary>
    public async Task<SellerShopDeleteRequestInfo> CreateSellerShopDeleteRequestAsync(long shopId, IReadOnlyList<long> itemIds, int days, string? mode = null, CancellationToken ct = default, int? confirmedCount = null, bool mergeWithPending = false, bool autoDelete = false)
    {
        // confirmedCount = số người dùng ĐÃ GÕ xác nhận trên Product Man (phải bằng itemIds.Count; với mergeWithPending = TỔNG của tập gộp: SP mới + SP còn lại của yêu cầu đang chờ): check đơn tự xoá chỉ khi có số này, và không bao giờ xoá nhiều hơn.
        using var r = await _http.PostAsJsonAsync(SellerShopUrl(shopId, "/delete-requests"), new SellerShopDeleteCreateRequest(itemIds, days, mode, confirmedCount, mergeWithPending, autoDelete ? true : null), ct);
        if (!r.IsSuccessStatusCode)
        {
            // 409 sales-data-warning: Hub tự chặn vì dữ liệu đơn xấu — đưa chữ của từng cảnh báo vào message để user thấy VÌ SAO.
            var (code, warnings) = await ReadErrorAndWarningsAsync(r, ct);
            throw new HttpRequestException($"Hub từ chối tạo yêu cầu xoá ({(int)r.StatusCode} {code ?? r.ReasonPhrase})." +
                                           (warnings.Count > 0 ? " " + string.Join(" ", warnings) : ""), null, r.StatusCode);
        }
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops delete-requests.");
    }

    /// <summary>Yêu cầu xoá MỚI NHẤT của shop, mọi trạng thái (<c>GET {shopId}/delete-requests/current</c>). <b>null</b> = shop chưa có yêu cầu nào
    /// (404 <c>no-delete-request</c>). Lỗi khác (404 khác, 5xx) → HttpRequestException. Dùng _http.</summary>
    public async Task<SellerShopDeleteRequestInfo?> GetSellerShopDeleteCurrentAsync(long shopId, CancellationToken ct = default)
    {
        using var r = await _http.GetAsync(SellerShopUrl(shopId, "/delete-requests/current"), ct);
        if (r.StatusCode == HttpStatusCode.NotFound && await ReadErrorCodeAsync(r, ct) == "no-delete-request") return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops delete-requests/current.");
    }

    /// <summary>Mọi yêu cầu xoá <c>pending</c> của mọi shop (<c>GET seller-shops/pending-delete-requests</c>). <b>null</b> = Hub CŨ chưa có route (404 không có mã lỗi) — người gọi coi như "không biết". Lỗi khác ném. Dùng _http.</summary>
    public async Task<IReadOnlyList<SellerShopDeleteRequestInfo>?> GetSellerShopPendingDeleteRequestsAsync(CancellationToken ct = default)
    {
        using var r = await _http.GetAsync(HubRoutes.SellerShopPendingDeleteRequests, ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        var body = await r.Content.ReadFromJsonAsync<SellerShopPendingDeleteListResponse>(ct);
        return body?.Requests;   // thân rỗng / không có "requests" (null, {}) ⇒ KHÔNG biết danh sách ⇒ null (người gọi không dọn gì); chỉ mảng thật (kể cả rỗng) mới là danh sách
    }

    /// <summary>Yêu cầu <c>unconfirmed</c> gần nhất của shop + id đã gửi lệnh xoá (<c>GET delete-requests/unconfirmed</c>); null = không có (404). Lỗi khác ném. Dùng _http.</summary>
    public async Task<SellerShopDeleteUnconfirmed?> GetSellerShopDeleteUnconfirmedAsync(long shopId, CancellationToken ct = default)
    {
        using var r = await _http.GetAsync(SellerShopUrl(shopId, "/delete-requests/unconfirmed"), ct);
        if (r.StatusCode == System.Net.HttpStatusCode.NotFound && await ReadErrorCodeAsync(r, ct) == "no-unconfirmed-delete-request") return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteUnconfirmed>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops delete-requests/unconfirmed.");
    }

    /// <summary>Yêu cầu <c>pending</c> của shop, Hub LỌC LẠI ngay lúc gọi (<c>GET delete-requests/pending</c>). null = không có (404) hoặc Hub CHẶN giao (409: dữ liệu đơn xấu / đổi ghép shop / days-too-short) — bên tự động coi như "không xoá".
    /// Lỗi khác (5xx, mạng) ném. Dùng _http.</summary>
    public async Task<SellerShopDeletePending?> GetSellerShopDeletePendingAsync(long shopId, CancellationToken ct = default)
    {
        using var r = await _http.GetAsync(SellerShopUrl(shopId, "/delete-requests/pending"), ct);
        if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeletePending>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops delete-requests/pending.");
    }

    /// <summary>Nhận (giữ chỗ) yêu cầu xoá (<c>POST delete-requests/{id}/claim</c>) — cùng <paramref name="executor"/> gọi lại = gia hạn. Trả null khi bị bên KHÁC giữ chỗ / yêu cầu không còn pending (409), hoặc không có (404).
    /// Lỗi khác ném. Dùng _http.</summary>
    public async Task<SellerShopDeleteClaimResponse?> ClaimSellerShopDeleteAsync(long shopId, long requestId, string executor, int? leaseMinutes = null, CancellationToken ct = default)
    {
        using var r = await _http.PostAsJsonAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture) + "/claim"),
            new SellerShopDeleteClaimRequest(executor, leaseMinutes), ct);
        if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteClaimResponse>(ct);
    }

    /// <summary>NHẢ giữ chỗ yêu cầu xoá của CHÍNH <paramref name="executor"/> (<c>DELETE delete-requests/{id}/claim?executor=</c>). true = đã nhả; false = không phải chỗ của mình / không còn pending. Lỗi khác ném. Dùng _http.</summary>
    public async Task<bool> ReleaseSellerShopDeleteClaimAsync(long shopId, long requestId, string executor, CancellationToken ct = default)
    {
        using var r = await _http.DeleteAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture) + "/claim?executor=" + Uri.EscapeDataString(executor)), ct);
        if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict) return false;
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct)).TryGetProperty("released", out var v) && v.GetBoolean();
    }

    /// <summary>Báo kết quả xoá (<c>POST delete-requests/{id}/result</c>). 409 <c>delete-request-claimed</c> (bên khác đang giữ chỗ) → trả null. Lỗi khác ném. Dùng _bulkHttp (body có thể tới nghìn id).</summary>
    public async Task<SellerShopDeleteResultResponse?> PostSellerShopDeleteResultAsync(long shopId, long requestId, SellerShopDeleteResultRequest body, CancellationToken ct = default)
    {
        using var r = await _bulkHttp.PostAsJsonAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture) + "/result"), body, ct);
        if (r.StatusCode == System.Net.HttpStatusCode.Conflict) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteResultResponse>(ct);
    }

    /// <summary>Báo kết quả MỘT LÔ xoá (<c>POST delete-requests/{id}/progress</c>) — yêu cầu vẫn <c>pending</c> (Hub tự chốt khi mọi SP đã có kết quả). 409 (bên khác giữ chỗ / không còn pending) hoặc 404 → null.
    /// Lỗi khác ném. Dùng _http (body nhỏ: ≤ 20 id).</summary>
    public async Task<SellerShopDeleteProgressResponse?> PostSellerShopDeleteProgressAsync(long shopId, long requestId, SellerShopDeleteProgressRequest body, CancellationToken ct = default)
    {
        using var r = await _http.PostAsJsonAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture) + "/progress"), body, ct);
        if (r.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteProgressResponse>(ct);
    }
    private static readonly JsonSerializerOptions SyncJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Huỷ yêu cầu xoá đang pending (<c>DELETE {shopId}/delete-requests/{requestId}</c>); trả bản yêu cầu sau khi huỷ. 404
    /// <c>delete-request-not-found</c> / 409 <c>delete-request-not-pending</c> (extension đã xong / yêu cầu đã bị thay) → HttpRequestException kèm mã lỗi
    /// và status. Dùng _http.</summary>
    public async Task<SellerShopDeleteRequestInfo> CancelSellerShopDeleteRequestAsync(long shopId, long requestId, CancellationToken ct = default)
    {
        if (requestId <= 0) throw new ArgumentOutOfRangeException(nameof(requestId), "requestId phải > 0");
        using var r = await _http.DeleteAsync(SellerShopUrl(shopId, "/delete-requests/" + requestId.ToString(CultureInfo.InvariantCulture)), ct);
        if (!r.IsSuccessStatusCode)
            throw new HttpRequestException($"Hub từ chối huỷ yêu cầu xoá ({(int)r.StatusCode} {await ReadErrorCodeAsync(r, ct) ?? r.ReasonPhrase}).", null, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<SellerShopDeleteRequestInfo>(ct)
               ?? throw new InvalidOperationException("Hub trả body rỗng cho seller-shops delete-requests (huỷ).");
    }

    private static string SellerShopUrl(long shopId, string tail) =>
        shopId > 0 ? $"{HubRoutes.SellerShops}/{shopId.ToString(CultureInfo.InvariantCulture)}{tail}"
            : throw new ArgumentOutOfRangeException(nameof(shopId), "shop_id phải > 0");

    /// <summary>Khử trùng (giữ thứ tự) + kiểm luật id; id sai → ArgumentException.</summary>
    private static List<string> DistinctValidSourceIds(IEnumerable<string> ids)
    {
        var all = ids.Distinct(StringComparer.Ordinal).ToList();
        var bad = all.FirstOrDefault(i => !SourceImageLimits.IsValidId(i));
        if (bad is not null || all.Contains(null!)) throw new ArgumentException($"mã ảnh sai luật: '{bad}'", nameof(ids));
        return all;
    }

    /// <summary>Mã <c>error</c> + chữ các cảnh báo (<c>warnings[].text</c>, 409 <c>sales-data-warning</c>) trong body JSON; body không đọc được → (null, rỗng).</summary>
    private static async Task<(string? Code, List<string> Warnings)> ReadErrorAndWarningsAsync(HttpResponseMessage r, CancellationToken ct)
    {
        var warnings = new List<string>();
        try
        {
            var text = await r.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, warnings);
            string? code = doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            if (doc.RootElement.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array)
                foreach (var x in w.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } s)
                        warnings.Add(s);
            // 400 confirmed-count khi GỘP: Hub nói tổng thực tế của tập gộp (SP trùng chỉ tính một lần) để người dùng gõ lại đúng.
            if (code == "confirmed-count" && doc.RootElement.TryGetProperty("expected", out var ex) && ex.ValueKind == JsonValueKind.Number && ex.TryGetInt32(out var soDung))
                warnings.Add($"Số SP thực tế của yêu cầu là {soDung:N0} (SP trùng chỉ tính một lần) — gõ đúng số đó hoặc chọn lại.");
            return (code, warnings);
        }
        catch (JsonException) { return (null, warnings); }
    }

    /// <summary>Trường <c>error</c> trong body JSON của phản hồi lỗi; body không phải JSON (proxy/Cloudflare) → null.</summary>
    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage r, CancellationToken ct)
    {
        try
        {
            var text = await r.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                return e.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    /// <summary>Dữ liệu thống kê đơn dùng chung từ Hub cho khoảng <c>[fromUtc, toUtcExclusive)</c> — hai MỐC UTC
    /// client tính SẴN từ ngày địa phương người dùng, gửi dạng ISO-8601 "o" (hub không suy diễn múi giờ). Trả null
    /// nếu hub không phản hồi / route chưa có / hub CŨ chỉ hiểu ?from=&amp;to= (BadRequest); client sẽ fallback
    /// local. Huỷ CHỦ ĐỘNG (ct) thì ném tiếp. Dùng _http vì payload nhỏ.</summary>
    public async Task<SharedOrderStatistics?> GetOrderStatisticsAsync(DateTime fromUtc, DateTime toUtcExclusive, string? shopLogin, CancellationToken ct = default)
    {
        try
        {
            var url = $"{HubRoutes.OrdersStats}?fromUtc={Uri.EscapeDataString(fromUtc.ToString("o", CultureInfo.InvariantCulture))}"
                + $"&toUtc={Uri.EscapeDataString(toUtcExclusive.ToString("o", CultureInfo.InvariantCulture))}";
            if (!string.IsNullOrWhiteSpace(shopLogin))
            {
                url += $"&shop={Uri.EscapeDataString(shopLogin)}";
            }
            return await _http.GetFromJsonAsync<SharedOrderStatistics>(url, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>Số đơn ĐÃ "chuẩn bị hàng" theo shop trong ĐÚNG một ngày (<paramref name="day"/> = <c>yyyy-MM-dd</c>
    /// giờ địa phương của máy chuẩn bị đơn) — nguồn cho cột "Chuẩn bị hàng" tab "Kết quả". Trả list RỖNG = hub bảo
    /// ngày đó chưa shop nào có đơn; trả null = KHÔNG lấy được (offline / timeout / hub CŨ chưa có route) → caller
    /// GIỮ số cục bộ. Dùng _http (control-plane 8s) như các truy vấn UI khác, KHÔNG _bulkHttp.</summary>
    public async Task<IReadOnlyList<PrepareStatItem>?> GetPrepareStatsAsync(string day, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<PrepareStatItem>>(
                $"{HubRoutes.PrepareStats}?day={Uri.EscapeDataString(day)}", ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } // huỷ CHỦ ĐỘNG → cho xuyên
        catch { return null; }
    }

    // ── Phiếu in: client đẩy LÔ file phiếu PDF (base64, ≤5) của các đơn ĐÃ lên hub → hub lưu đĩa + set slip_at.
    // Dùng _bulkHttp (timeout dài): lô ≤5 PDF ~1,5MB qua tunnel. Hub CŨ (chưa có route) → 404 →
    // EnsureSuccessStatusCode ném → hook OrdersModuleHost bắt trả null → không mark, thử lại lượt sau (an toàn).
    public async Task<OrdersSlipPushResult?> PushOrderSlipsAsync(OrdersSlipPushRequest req, CancellationToken ct = default)
    {
        var r = await _bulkHttp.PostAsJsonAsync(HubRoutes.OrdersSlip, req, ct);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<OrdersSlipPushResult>(ct);
    }

    /// <summary>Báo sự kiện lỗi app (vd. không đặt địa chỉ) → Hub gửi webhook. Hub cũ chưa có route → ném → caller fallback local.</summary>
    public Task ReportOrdersAppAlertAsync(OrdersAppAlertRequest req, CancellationToken ct = default)
        => PostAsync(HubRoutes.OrdersAppAlert, req, ct);

    /// <summary>Upsert banner lỗi địa chỉ (hiện lại nếu đã dismiss). Trả <c>rev</c> Hub vừa cấp. Hub cũ → ném.</summary>
    public Task<long> UpsertPickupAlertAsync(OrdersPickupAlertRequest req, CancellationToken ct = default)
        => PostLayRevAsync(HubRoutes.OrdersPickupAlertsUpsert, req, ct);

    /// <summary>Dismiss banner lỗi địa chỉ (bấm X). Trả <c>rev</c> Hub vừa cấp. Hub cũ → ném.</summary>
    public Task<long> DismissPickupAlertAsync(OrdersPickupAlertRequest req, CancellationToken ct = default)
        => PostLayRevAsync(HubRoutes.OrdersPickupAlertsDismiss, req, ct);

    /// <summary>Kéo mọi banner của tài khoản (kể cả đã dismiss) để merge local. Hub cũ → null.</summary>
    public async Task<List<OrdersPickupAlertItem>?> GetPickupAlertsAsync(string accountLogin, CancellationToken ct = default)
    {
        try
        {
            var url = $"{HubRoutes.OrdersPickupAlerts}?accountLogin={Uri.EscapeDataString(accountLogin ?? "")}";
            return await _http.GetFromJsonAsync<List<OrdersPickupAlertItem>>(url, ct) ?? [];
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    // ── File-sync ──
    public async Task<List<FileManifestEntry>> ManifestAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<List<FileManifestEntry>>(HubRoutes.Manifest, ct) ?? [];

    public async Task<byte[]?> DownloadAsync(string name, CancellationToken ct = default)
    {
        // _bulkHttp (5') CHỨ KHÔNG _http (8s): workbook Excel vài MB tải qua Cloudflare Tunnel thường > 8s →
        // trước đây TimeoutException bị nuốt ở PullAccountsAsync → WorkbookPath KHÔNG rebase (giữ đường máy Hub)
        // → client ở XA scrape lỗi, dù client cùng LAN (tải nhanh) vẫn chạy. 8s chỉ hợp control-plane JSON nhỏ.
        var r = await _bulkHttp.GetAsync(HubRoutes.Files + EncodePath(name), ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>
    /// Tải file từ Hub thẳng xuống <paramref name="destPath"/> qua Stream (không buffer trong RAM).
    /// 404 → trả false. Thành công → ghi atomic qua .part rồi Move, trả true.
    /// Mọi lỗi mạng / HTTP khác → ném exception cho caller xử lý.
    /// </summary>
    public async Task<bool> DownloadToFileAsync(
        string name, string destPath, CancellationToken ct = default)
    {
        using var r = await _bulkHttp.GetAsync(
            HubRoutes.Files + EncodePath(name),
            HttpCompletionOption.ResponseHeadersRead, ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return false;
        r.EnsureSuccessStatusCode();

        var part = destPath + "." + Guid.NewGuid().ToString("N") + ".part";
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        try
        {
            await using (var src = await r.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write,
                             FileShare.None, 81920, useAsync: true))
                await src.CopyToAsync(dst, ct);
            File.Move(part, destPath, overwrite: true);
            return true;
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    /// <summary>Hạn "không có byte mới" khi tải video Hub cho Product Man (<see cref="DownloadToFileLimitedAsync"/>).</summary>
    public static readonly TimeSpan LimitedDownloadIdleTimeout = TimeSpan.FromSeconds(20);
    /// <summary>Hạn TỔNG của một lượt tải video Hub cho Product Man — dưới 120 giây extension chờ file.</summary>
    public static readonly TimeSpan LimitedDownloadTotalTimeout = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Tải file từ Hub xuống <paramref name="destPath"/> qua Stream, CÓ TRẦN: <paramref name="maxBytes"/> cắt GIỮA luồng (header khai bao nhiêu cũng không tin; vượt là dừng, xoá
    /// file dở, ném <see cref="InvalidDataException"/>); <paramref name="idleTimeout"/> = hạn không nhận thêm byte nào; <paramref name="totalTimeout"/> = hạn cả lượt kể từ lúc
    /// gửi request. Hết hạn (không phải do <paramref name="ct"/> huỷ) → <see cref="TimeoutException"/>. 404 → false. Mọi lỗi khác → ném, file dở bị xoá. Hàm RIÊNG, không đổi
    /// <see cref="DownloadToFileAsync"/> (workflow app cũ / scrape dùng hàm đó với file lớn hơn nhiều). Ghi thẳng vào <paramref name="destPath"/> (người gọi đưa đường dẫn tạm
    /// riêng của mình rồi đổi tên sau khi kiểm). Dùng _bulkHttp.
    /// </summary>
    public async Task<bool> DownloadToFileLimitedAsync(string name, string destPath, long maxBytes, TimeSpan idleTimeout, TimeSpan totalTimeout, CancellationToken ct = default)
    {
        using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
        total.CancelAfter(totalTimeout);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var created = false;
        try
        {
            idle.CancelAfter(totalTimeout);   // lúc chờ header: chỉ hạn tổng
            using var r = await _bulkHttp.GetAsync(HubRoutes.Files + EncodePath(name), HttpCompletionOption.ResponseHeadersRead, idle.Token);
            if (r.StatusCode == HttpStatusCode.NotFound) return false;
            r.EnsureSuccessStatusCode();
            if (r.Content.Headers.ContentLength is { } declared && declared > maxBytes)
                throw new InvalidDataException($"Hub khai {declared} byte, vượt trần {maxBytes}.");
            await using var src = await r.Content.ReadAsStreamAsync(idle.Token);
            await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            created = true;
            var buffer = new byte[81920];
            long sum = 0;
            while (true)
            {
                idle.CancelAfter(idleTimeout);
                var n = await src.ReadAsync(buffer, idle.Token);
                if (n == 0) break;
                sum += n;
                if (sum > maxBytes) throw new InvalidDataException($"Hub gửi quá trần {maxBytes} byte.");
                await dst.WriteAsync(buffer.AsMemory(0, n), idle.Token);
            }
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            DeletePartial(destPath, created);
            throw new TimeoutException("Hub không gửi đủ file trong thời hạn.");
        }
        catch
        {
            DeletePartial(destPath, created);
            throw;
        }

        static void DeletePartial(string path, bool created)
        {
            if (created) try { File.Delete(path); } catch { }
        }
    }

    /// <summary>
    /// Tải một file NHỎ (meta video ≤ 1 MB) từ Hub vào bộ nhớ, CÓ TRẦN: <paramref name="maxBytes"/> cắt GIỮA luồng (header khai bao nhiêu cũng không tin; vượt → <see cref="InvalidDataException"/>),
    /// <paramref name="idleTimeout"/> = hạn không nhận thêm byte, <paramref name="totalTimeout"/> = hạn cả lượt. Hết hạn (không phải do <paramref name="ct"/> huỷ) → <see cref="TimeoutException"/>.
    /// 404 → null. Hàm RIÊNG, không đổi <see cref="DownloadAsync"/>. Dùng _bulkHttp.
    /// </summary>
    public async Task<byte[]?> DownloadBytesLimitedAsync(string name, int maxBytes, TimeSpan idleTimeout, TimeSpan totalTimeout, CancellationToken ct = default)
    {
        using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
        total.CancelAfter(totalTimeout);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
        try
        {
            idle.CancelAfter(totalTimeout);   // lúc chờ header: chỉ hạn tổng
            using var r = await _bulkHttp.GetAsync(HubRoutes.Files + EncodePath(name), HttpCompletionOption.ResponseHeadersRead, idle.Token);
            if (r.StatusCode == HttpStatusCode.NotFound) return null;
            r.EnsureSuccessStatusCode();
            if (r.Content.Headers.ContentLength is { } declared && declared > maxBytes)
                throw new InvalidDataException($"Hub khai {declared} byte, vượt trần {maxBytes}.");
            await using var src = await r.Content.ReadAsStreamAsync(idle.Token);
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            while (true)
            {
                idle.CancelAfter(idleTimeout);
                var n = await src.ReadAsync(buffer, idle.Token);
                if (n == 0) break;
                if (ms.Length + n > maxBytes) throw new InvalidDataException($"Hub gửi quá trần {maxBytes} byte.");
                ms.Write(buffer, 0, n);
            }
            return ms.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Hub không gửi đủ file trong thời hạn.");
        }
    }

    public async Task<FilePutResponse> UploadAsync(string name, byte[] data, int? ifMatch, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, HubRoutes.Files + EncodePath(name)) { Content = new ByteArrayContent(data) };
        if (ifMatch.HasValue) req.Headers.TryAddWithoutValidation("If-Match", ifMatch.Value.ToString());
        // _bulkHttp (5'): đẩy workbook vài MB qua tunnel cũng cần timeout dài (Hub đẩy lên localhost thì nhanh,
        // nhưng client đẩy Search/handoff qua tunnel thì 8s không đủ). Đối xứng với DownloadAsync.
        var r = await _bulkHttp.SendAsync(req, ct);
        // 200 (ok) và 409 (conflict) đều trả JSON FilePutResponse; còn lại (401/5xx) body là text → trả lỗi
        // HTTP rõ ràng thay vì để ReadFromJsonAsync ném JsonException khó hiểu.
        if (!r.IsSuccessStatusCode && r.StatusCode != HttpStatusCode.Conflict)
            return new FilePutResponse(false, 0, $"http-{(int)r.StatusCode}");
        return await r.Content.ReadFromJsonAsync<FilePutResponse>(ct) ?? new FilePutResponse(false, 0, "no-response");
    }

    /// <summary>
    /// PUT nội dung file tại <paramref name="path"/> bằng stream (<see cref="FileShare.Read"/>, có Content-Length) —
    /// không nạp cả file vào RAM. Cùng route, timeout (<c>_bulkHttp</c>) và cách đọc phản hồi như <see cref="UploadAsync"/>:
    /// 200/409 đọc JSON, mã khác → <c>FilePutResponse(false, 0, "http-xxx")</c>.
    /// </summary>
    public async Task<FilePutResponse> UploadFileAsync(string name, string path, CancellationToken ct = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var content = new StreamContent(stream, 81920);
        content.Headers.ContentLength = stream.Length;
        using var req = new HttpRequestMessage(HttpMethod.Put, HubRoutes.Files + EncodePath(name)) { Content = content };
        using var r = await _bulkHttp.SendAsync(req, ct);
        if (!r.IsSuccessStatusCode && r.StatusCode != HttpStatusCode.Conflict)
            return new FilePutResponse(false, 0, $"http-{(int)r.StatusCode}");
        return await r.Content.ReadFromJsonAsync<FilePutResponse>(ct) ?? new FilePutResponse(false, 0, "no-response");
    }

    /// <summary>Xóa một file trên hub. 200 và 404 đều là xong (404 = đã không còn). Mã khác hoặc lỗi mạng → false,
    /// không ném — vòng xóa video bỏ qua file đó rồi đi tiếp. Hủy của caller thì ném tiếp; timeout của
    /// <c>_http</c> (không phải hủy) cũng trả false để một file treo không cắt cả lượt quét.</summary>
    public async Task<bool> DeleteFileAsync(string name, CancellationToken ct = default)
    {
        try
        {
            using var r = await _http.DeleteAsync(HubRoutes.Files + EncodePath(name), ct);
            return r.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private async Task PostAsync<T>(string path, T body, CancellationToken ct)
    {
        var r = await _http.PostAsJsonAsync(path, body, ct);
        r.EnsureSuccessStatusCode();
    }

    /// <summary>POST rồi đọc <c>rev</c> trong body. Hub đời cũ trả body rỗng/khác dạng → 0 (coi như chưa biết
    /// rev, client sẽ nhận rev thật ở lượt GET kế) chứ KHÔNG coi là lỗi đẩy.</summary>
    private async Task<long> PostLayRevAsync<T>(string path, T body, CancellationToken ct)
    {
        var r = await _http.PostAsJsonAsync(path, body, ct);
        r.EnsureSuccessStatusCode();
        try
        {
            var ack = await r.Content.ReadFromJsonAsync<OrdersPickupAlertAck>(ct);
            return ack?.Rev ?? 0;
        }
        catch (JsonException) { return 0; }
        catch (NotSupportedException) { return 0; }
    }

    /// <summary>Encode từng đoạn tên (giữ '/') để URL an toàn với tên có dấu cách/ký tự lạ.</summary>
    private static string EncodePath(string name) =>
        string.Join('/', name.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));

    /// <summary>Giải phóng 2 HttpClient nội bộ (mỗi client là instance RIÊNG, không chia sẻ) — gọi khi
    /// <see cref="CoordinationRuntime.Reconnect"/> tráo sang cấu hình mới, tránh rò handler/socket.</summary>
    public void Dispose()
    {
        _http.Dispose();
        _bulkHttp.Dispose();
    }}
