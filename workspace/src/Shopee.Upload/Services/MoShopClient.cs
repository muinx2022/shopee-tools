using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shopee.Upload.Services;

/// <summary>Mã kết quả của hợp đồng "Mở shop" giữa Product Man và app check đơn (plan 2026-12-01 mục 3). Bốn mã cuối do CLIENT tự đặt khi không
/// có (hoặc không đọc được) kết quả từ server — không bao giờ nằm trên dây.</summary>
public static class MoShopCodes
{
    public const string Ok = "ok";
    public const string OpenedUnverified = "opened-unverified";
    public const string Highlighted = "highlighted";
    public const string AtPicker = "at-picker";
    public const string NotFound = "not-found";
    public const string Ambiguous = "ambiguous";
    public const string WrongShop = "wrong-shop";
    public const string Busy = "busy";
    public const string Flash = "flash";
    public const string Captcha = "captcha";
    public const string NeedLogin = "need-login";
    public const string Cancelled = "cancelled";
    public const string Error = "error";
    public const string BadRequest = "bad-request";

    /// <summary>Client: không nối được tới app check đơn (chưa mở app, hoặc pipe thuộc user khác).</summary>
    public const string NotRunning = "not-running";

    /// <summary>Client: nối được nhưng app check đơn đóng kết nối khi chưa trả kết quả.</summary>
    public const string NoReply = "no-reply";

    /// <summary>Client: dòng trả lời hỏng / quá 8 KB / khác phiên bản.</summary>
    public const string BadReply = "bad-reply";

    /// <summary>Client: quá hạn chờ (query 10 giây, open 20 phút).</summary>
    public const string Timeout = "timeout";
}

/// <summary>Yêu cầu gửi app check đơn. <paramref name="Op"/> = <see cref="MoShopRequest.Query"/> hoặc <see cref="MoShopRequest.Open"/>.
/// <c>OrdersUsername/OrdersName</c> lấy từ shop check đơn đã ghép trên Hub (không ghép thì null).</summary>
public sealed record MoShopRequest(string Op, long SellerShopId, string? OrdersUsername, string? OrdersName, string? Intent = null)
{
    public const string QueryOp = "query";
    public const string OpenOp = "open";

    /// <summary>Giá trị của <see cref="Intent"/>: "Mở shop để xoá" — app check đơn mở đúng shop rồi chuyển cửa sổ sang danh sách SP đang bán kèm cờ cho extension (xoá SP theo yêu cầu).</summary>
    public const string IntentDeleteProducts = "xoa-sp";

    public static MoShopRequest Query(long sellerShopId, string? ordersUsername, string? ordersName) =>
        new(QueryOp, sellerShopId, ordersUsername, ordersName);

    public static MoShopRequest Open(long sellerShopId, string? ordersUsername, string? ordersName, string? intent = null) =>
        new(OpenOp, sellerShopId, ordersUsername, ordersName, intent);
}

/// <summary>Dòng kết quả cuối (hoặc kết quả do client tự dựng — xem <see cref="MoShopCodes"/>). <paramref name="Entry"/> = <c>truc-tiep</c> / <c>subacc</c> / null.</summary>
public sealed record MoShopResult(bool Ok, string Code, string Message, string? Entry = null, string? Account = null,
    bool StopsCheck = false, bool ClosesWindow = false, bool? WindowOpen = null, string? PendingRun = null, bool? Running = null)
{
    public const string EntryDirect = "truc-tiep";
    public const string EntrySubAccount = "subacc";

    /// <summary>Kết quả client tự dựng (không có dòng result nào từ server).</summary>
    public static MoShopResult Local(string code, string message) => new(false, code, message);
}

/// <summary>Client của hợp đồng "Mở shop". App thật: <see cref="MoShopClient"/>; test tiêm bản giả. Mọi lỗi đường truyền trả về
/// <see cref="MoShopResult"/> mã client (không ném); chỉ ném <see cref="OperationCanceledException"/> khi người gọi huỷ.</summary>
public interface IMoShopClient
{
    /// <summary>Hỏi app check đơn mở shop này được không (không đổi gì trên máy). Hạn 10 giây.</summary>
    Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default);

    /// <summary>Nhờ app check đơn mở shop. <paramref name="onProgress"/> nhận các dòng tiến độ (gọi từ luồng nền). Hạn 20 phút.
    /// Huỷ / đứt kết nối không dừng việc bên server — cửa sổ là của user.</summary>
    Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default);
}

/// <summary>Bản rỗng (test cũ / chưa nối): luôn báo app check đơn chưa mở. KHÔNG chạm pipe thật.</summary>
public sealed class DisabledMoShopClient : IMoShopClient
{
    public static readonly DisabledMoShopClient Instance = new();

    public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) =>
        Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));

    public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) =>
        Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
}

/// <summary>Dây của hợp đồng: tên pipe, dòng JSON, đọc dòng ≤ 8 KB. Tách riêng để test khoá cả hai phía bằng cùng bộ JSON mẫu.</summary>
public static class MoShopWire
{
    public const int Version = 1;

    /// <summary>Mỗi dòng (không tính ký tự xuống dòng) tối đa chừng này byte, cả hai chiều.</summary>
    public const int MaxLineBytes = 8 * 1024;

    public const string PipePrefix = "ShopeeCheckDon.MoShop.v1.";

    /// <summary>Tên pipe: tiền tố + 16 ký tự hex HOA đầu của SHA256(UTF-8(SID chuỗi của user Windows)).</summary>
    public static string PipeNameFor(string sid) =>
        PipePrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..16];

    /// <summary>Tên pipe của user Windows đang chạy app.</summary>
    public static string CurrentUserPipeName()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("Không đọc được SID của user Windows.");
        return PipeNameFor(sid);
    }

    /// <summary>Dòng JSON của yêu cầu (không có <c>\n</c>). Các trường nullable ghi rõ <c>null</c> như hợp đồng.</summary>
    public static string SerializeRequest(MoShopRequest r)
    {
        var o = new JsonObject
        {
            ["v"] = Version,
            ["op"] = r.Op,
            ["sellerShopId"] = r.SellerShopId,
            ["ordersUsername"] = r.OrdersUsername,
            ["ordersName"] = r.OrdersName,
        };
        if (r.Intent is not null) o["intent"] = r.Intent;   // chỉ ghi khi có — yêu cầu thường giữ nguyên từng chữ như hợp đồng cũ
        return o.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>Kiểu dòng trả lời đọc được.</summary>
    public enum LineKind { Progress, Result }

    /// <summary>Đọc MỘT dòng trả lời. Trường lạ bỏ qua. <c>v</c> khác 1, thiếu <c>type</c>, thiếu <c>ok</c> / <c>code</c> ở dòng result → ném
    /// <see cref="InvalidDataException"/>.</summary>
    public static (LineKind Kind, string Message, MoShopResult? Result) ParseLine(string line)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException ex) { throw new InvalidDataException("Dòng trả lời không phải JSON: " + ex.Message); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Dòng trả lời không phải đối tượng JSON.");
            if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var ver) || ver != Version)
                throw new InvalidDataException("Dòng trả lời khác phiên bản hợp đồng (v ≠ 1).");
            var type = Str(root, "type");
            switch (type)
            {
                case "progress":
                    return (LineKind.Progress, Str(root, "message") ?? "", null);
                case "result":
                    if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new InvalidDataException("Dòng result thiếu ok.");
                    var code = Str(root, "code");
                    if (string.IsNullOrWhiteSpace(code)) throw new InvalidDataException("Dòng result thiếu code.");
                    var res = new MoShopResult(ok.GetBoolean(), code!, Str(root, "message") ?? "", Str(root, "entry"), Str(root, "account"),
                        Bool(root, "stopsCheck"), Bool(root, "closesWindow"), BoolOrNull(root, "windowOpen"),
                        HourMinuteOrNull(root, "pendingRun"), BoolOrNull(root, "running"));
                    return (LineKind.Result, res.Message, res);
                default:
                    throw new InvalidDataException("Dòng trả lời có type lạ.");
            }
        }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool Bool(JsonElement o, string name) => o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    /// <summary>Chuỗi "HH:mm" (1–2 chữ số giờ, 2 chữ số phút) khi đúng dạng; thiếu / null / sai kiểu / sai dạng → null (như server cũ không có trường).</summary>
    private static string? HourMinuteOrNull(JsonElement o, string name) =>
        Str(o, name) is { } v && System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{1,2}:\d{2}$") ? v : null;

    /// <summary>true / false khi có đúng kiểu bool; thiếu hoặc null hoặc kiểu khác → null ("không rõ", xử lý như cũ).</summary>
    private static bool? BoolOrNull(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) ? p.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
}

/// <summary>Đọc từng dòng UTF-8 (kết thúc <c>\n</c>) từ luồng, mỗi dòng tối đa <see cref="MoShopWire.MaxLineBytes"/> byte.</summary>
internal sealed class MoShopLineReader(Stream stream)
{
    private readonly byte[] _buf = new byte[4096];
    private int _start, _end;

    /// <summary>null = hết luồng (kể cả còn dở một dòng chưa có <c>\n</c>). Dòng quá cỡ → <see cref="InvalidDataException"/>.</summary>
    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        var acc = new MemoryStream();
        while (true)
        {
            for (var i = _start; i < _end; i++)
            {
                if (_buf[i] != (byte)'\n') continue;
                acc.Write(_buf, _start, i - _start);
                _start = i + 1;
                if (acc.Length > MoShopWire.MaxLineBytes + 1) throw new InvalidDataException("Dòng trả lời quá 8 KB.");
                var bytes = acc.ToArray();
                var len = bytes.Length > 0 && bytes[^1] == (byte)'\r' ? bytes.Length - 1 : bytes.Length;
                if (len > MoShopWire.MaxLineBytes) throw new InvalidDataException("Dòng trả lời quá 8 KB.");
                return Encoding.UTF8.GetString(bytes, 0, len);
            }
            acc.Write(_buf, _start, _end - _start);
            _start = _end = 0;
            if (acc.Length > MoShopWire.MaxLineBytes + 1) throw new InvalidDataException("Dòng trả lời quá 8 KB.");
            var n = await stream.ReadAsync(_buf, ct).ConfigureAwait(false);
            if (n == 0) return null;
            _end = n;
        }
    }
}

/// <summary>Bản thật: named pipe cục bộ tới app check đơn (<see cref="PipeOptions.CurrentUserOnly"/>, không mở cổng mạng). Chỉ gửi
/// shop_id + tên / username shop check đơn; không có token, mật khẩu, cookie trong bất kỳ dòng nào, và không ghi nội dung dòng ra log.</summary>
public sealed class MoShopClient : IMoShopClient
{
    private readonly string? _pipeName;

    /// <summary>Lý do hiện cho user khi có pipe nhưng không vào được (chủ pipe khác user / khác quyền).</summary>
    public const string PermissionNote = "hai app chạy khác quyền (một bên quyền admin)";

    /// <summary>Nối 2 giây.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary><c>query</c>: 10 giây (tính từ lúc bắt đầu nối).</summary>
    public TimeSpan QueryTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary><c>open</c>: 20 phút (vào thẳng phải chờ user đăng nhập tới 15 phút).</summary>
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromMinutes(20);

    /// <param name="pipeName">null = pipe của user Windows hiện tại (<see cref="MoShopWire.CurrentUserPipeName"/>); test truyền tên riêng.</param>
    public MoShopClient(string? pipeName = null) => _pipeName = pipeName;

    public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default) =>
        RunAsync(request, null, QueryTimeout, ct);

    public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default) =>
        RunAsync(request, onProgress, OpenTimeout, ct);

    private async Task<MoShopResult> RunAsync(MoShopRequest request, Action<string>? onProgress, TimeSpan total, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var line = MoShopWire.SerializeRequest(request);
        var payload = Encoding.UTF8.GetBytes(line + "\n");
        if (payload.Length - 1 > MoShopWire.MaxLineBytes)
            return MoShopResult.Local(MoShopCodes.BadRequest, "Yêu cầu quá dài (hơn 8 KB) — không gửi.");

        string pipeName;
        try { pipeName = _pipeName ?? MoShopWire.CurrentUserPipeName(); }
        catch (Exception ex) { return MoShopResult.Local(MoShopCodes.NotRunning, "Không dựng được tên pipe: " + ex.Message); }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(total);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try { await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, limit.Token).ConfigureAwait(false); }
            catch (TimeoutException) { return MoShopResult.Local(MoShopCodes.NotRunning, ""); }
            await pipe.WriteAsync(payload, limit.Token).ConfigureAwait(false);
            await pipe.FlushAsync(limit.Token).ConfigureAwait(false);

            var reader = new MoShopLineReader(pipe);
            while (true)
            {
                var reply = await reader.ReadLineAsync(limit.Token).ConfigureAwait(false);
                if (reply is null)
                    return MoShopResult.Local(MoShopCodes.NoReply, "");
                var (kind, message, result) = MoShopWire.ParseLine(reply);
                if (kind == MoShopWire.LineKind.Progress)
                {
                    if (message.Length > 0) onProgress?.Invoke(message);
                    continue;
                }
                return result!;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return MoShopResult.Local(MoShopCodes.Timeout, ""); }
        catch (InvalidDataException ex) { return MoShopResult.Local(MoShopCodes.BadReply, ex.Message); }
        catch (UnauthorizedAccessException) { return MoShopResult.Local(MoShopCodes.NotRunning, PermissionNote); }
        catch (IOException) { return MoShopResult.Local(MoShopCodes.NoReply, "Mất kết nối giữa chừng."); }
    }
}
