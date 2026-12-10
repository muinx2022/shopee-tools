using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Upload.Services;

namespace Shopee.Upload;

/// <summary>
/// Plan 2026-12-01 W4 — nút "Mở shop": nhờ app check đơn (named pipe cục bộ, <see cref="IMoShopClient"/>) mở shop đang chọn bằng hồ sơ Brave của nó.
/// Bấm: <c>query</c> (không đổi gì trên máy) → có chặn thì hiện lý do; được thì (nếu sẽ dừng check đơn / đóng cửa sổ đang mở) hỏi xác nhận → <c>open</c> chạy nền,
/// hiện tiến độ + kết quả (ghi rõ tên shop). Mỗi lúc MỘT lượt: đang chạy thì nút khoá cho mọi shop; đổi dòng KHÔNG huỷ lượt đang chạy.
/// Không log nội dung trả lời của app check đơn ngoài mã kết quả.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly IMoShopClient _moShop;
    private CancellationTokenSource? _moShopCts;

    /// <summary>Lần <c>query</c> gần nhất (để hiện "lối vào" của đúng shop đó).</summary>
    private (long ShopId, MoShopResult Result)? _lastMoShopQuery;

    /// <summary>Đang hỏi / nhờ app check đơn mở shop (nút "Mở shop" khoá).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenShopCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenShopForDeleteCommand))]
    private bool _isOpeningShop;

    /// <summary>Tiến độ lượt đang chạy (có tên shop); rỗng khi không chạy.</summary>
    [ObservableProperty] private string _openShopProgressText = "";

    /// <summary>Kết quả lượt gần nhất (có tên shop).</summary>
    [ObservableProperty] private string _openShopResultText = "";

    /// <summary>Kết quả lượt gần nhất là thất bại / cần cảnh giác (đỏ).</summary>
    [ObservableProperty] private bool _openShopResultIsProblem;

    /// <summary>"Lối vào" của shop đang chọn theo lần <c>query</c> gần nhất: "Trực tiếp" / "Qua tài khoản phụ …"; rỗng nếu chưa hỏi (hoặc lần hỏi là của shop khác).</summary>
    public string OpenShopEntryText
    {
        get
        {
            if (_lastMoShopQuery is not { } q || SelectedSyncRow?.ShopId != q.ShopId) return "";
            return q.Result.Entry switch
            {
                MoShopResult.EntryDirect => "Lối vào: trực tiếp" + (Acct(q.Result) is { Length: > 0 } a ? $" (tài khoản {a})" : ""),
                MoShopResult.EntrySubAccount => "Lối vào: qua tài khoản phụ" + (Acct(q.Result) is { Length: > 0 } b ? $" {b}" : ""),
                _ => "",
            };
        }
    }

    private static string Acct(MoShopResult r) => r.Account?.Trim() ?? "";

    private bool CanOpenShop() => !IsOpeningShop && SelectedSyncRow?.ShopId is > 0;

    /// <summary>Nút "Mở shop" ở đầu chi tiết. Xem mô tả lớp.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenShop))]
    internal Task OpenShopAsync() => OpenShopCoreAsync(null);

    /// <summary>Nút "Mở shop để xoá" (khối xoá SP, shop check đơn KHÔNG chạy): như "Mở shop" nhưng kèm ý định <see cref="MoShopRequest.IntentDeleteProducts"/> — check đơn mở shop rồi chuyển sang danh sách SP đang bán
    /// kèm cờ để extension seller-sync tự kiểm + chuẩn bị xoá (user vẫn tự bấm xoá trong extension). Chỉ cho shop đang xem ở khối xoá.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenShopForDelete))]
    internal Task OpenShopForDeleteAsync() => CanOpenShopForDelete() ? OpenShopCoreAsync(MoShopRequest.IntentDeleteProducts) : Task.CompletedTask;

    private async Task OpenShopCoreAsync(string? intent)
    {
        if (!CanOpenShop() || SelectedSyncRow is not { } row || row.ShopId is not { } id) return;
        var label = $"{row.Title} (shop_id {id.ToString(CultureInfo.InvariantCulture)})";
        var (username, ordersName, link) = OrdersPairOf(row);
        if (link == OrdersLink.Unresolved)
        {
            // Dòng đã ghép shop check đơn nhưng danh sách shop check đơn chưa tải / tải lỗi → không biết username / tên: hỏi app check đơn lúc này dễ cho kết quả sai. Không chạm pipe.
            // (Danh sách ĐÃ tải mà id ghép không còn trong đó thì khác: gửi null — xem OrdersLink.Gone.)
            var why = _ordersShopsLoadFailed ? "danh sách shop check đơn tải lỗi" : "danh sách shop check đơn chưa tải lần nào";
            OpenShopResultText = $"{label}: chưa tra được shop check đơn đã ghép ({why}) — bấm \"Làm mới\" rồi bấm \"Mở shop\" lại.";
            OpenShopResultIsProblem = true;
            return;
        }
        var cts = _moShopCts = new CancellationTokenSource();
        var ct = cts.Token;
        var finished = false;
        IsOpeningShop = true;
        OpenShopResultText = "";
        OpenShopResultIsProblem = false;
        OpenShopProgressText = $"{label}: đang hỏi app check đơn…";
        try
        {
            var q = await _moShop.QueryAsync(MoShopRequest.Query(id, username, ordersName), ct);
            _lastMoShopQuery = (id, q);
            OnPropertyChanged(nameof(OpenShopEntryText));
            if (!(q.Ok && q.Code == MoShopCodes.Ok))
            {
                ShowOpenShopResult(label, q, link == OrdersLink.Gone);
                return;
            }
            // Chỉ gửi `open` cho ĐÚNG shop đã hỏi (id, username, tên chụp lúc bấm — đổi dòng không đổi chúng). Nhưng nếu shop_id của CHÍNH dòng này đã bị sửa
            // trong lúc query treo hoặc hộp xác nhận mở thì câu trả lời của `query` không còn đúng với dòng nữa → không mở.
            if (row.ShopId != id)
            {
                ShopIdChangedWhileOpening(label);
                return;
            }
            if ((q.StopsCheck || q.ClosesWindow) && !_confirm(OpenShopConfirmText(label, q)))
            {
                OpenShopResultText = $"{label}: đã huỷ — chưa mở shop.";
                return;
            }
            if (row.ShopId != id)
            {
                ShopIdChangedWhileOpening(label);
                return;
            }

            OpenShopProgressText = $"{label}: đang nhờ app check đơn mở shop…";
            var r = await _moShop.OpenAsync(MoShopRequest.Open(id, username, ordersName, intent),
                msg => _ui(() => { if (!finished) OpenShopProgressText = $"{label}: {msg}"; }), ct);
            ShowOpenShopResult(label, r, link == OrdersLink.Gone);
        }
        catch (OperationCanceledException)
        {
            OpenShopResultText = $"{label}: đã thôi chờ (app tắt) — nếu app check đơn đã bắt đầu mở thì cửa sổ Brave vẫn ở đó.";
            OpenShopResultIsProblem = true;
        }
        catch (Exception ex)
        {
            OpenShopResultText = $"{label}: lỗi khi gọi app check đơn — {ex.Message}";
            OpenShopResultIsProblem = true;
        }
        finally
        {
            finished = true;
            _moShopCts = null;
            cts.Dispose();
            OpenShopProgressText = "";
            IsOpeningShop = false;
        }
    }

    private void ShopIdChangedWhileOpening(string label)
    {
        OpenShopResultText = $"{label}: shop_id vừa đổi, bấm lại.";
        OpenShopResultIsProblem = true;
        Log($"Mở shop {label}: shop_id vừa đổi — không gửi open.");
    }

    private void ShowOpenShopResult(string label, MoShopResult r, bool ordersLinkGone = false)
    {
        var text = DescribeMoShop(r, label);
        // Đã ghép shop check đơn nhưng shop đó không còn trên Hub (ta gửi null) → app check đơn không tìm ra là điều dễ hiểu: nhắc ghép lại.
        if (ordersLinkGone && r.Code == MoShopCodes.NotFound && !text.Contains("ghép lại", StringComparison.OrdinalIgnoreCase))
            text += " Shop check đơn đã ghép không còn trên Hub — ghép lại ở khung \"Shop bên check đơn\".";
        OpenShopResultText = $"{label}: {text}";
        OpenShopResultIsProblem = !r.Ok || r.Code is MoShopCodes.OpenedUnverified or MoShopCodes.Highlighted;
        Log($"Mở shop {label}: {r.Code}.");
    }

    /// <summary>Username + tên shop check đơn đã ghép trên Hub với dòng này (không ghép → null, null).</summary>
    private enum OrdersLink
    {
        /// <summary>Dòng không ghép shop check đơn: gửi null là đúng.</summary>
        None,
        /// <summary>Đã ghép và tra được username / tên.</summary>
        Found,
        /// <summary>Đã ghép nhưng danh sách shop check đơn ĐÃ tải mà id không còn trong đó: gửi null (app check đơn tự tìm theo shop_id), nếu <c>not-found</c> thì nhắc ghép lại.</summary>
        Gone,
        /// <summary>Đã ghép nhưng danh sách shop check đơn chưa tải / tải lỗi: không biết đúng hay sai — không gọi pipe.</summary>
        Unresolved,
    }

    private (string? Username, string? Name, OrdersLink Link) OrdersPairOf(ShopListRow row)
    {
        if (HubOfRow(row)?.OrdersShopId is not { } oid) return (null, null, OrdersLink.None);
        if (OrdersShops.FirstOrDefault(o => o.Id == oid)?.Shop is not { } s)
            return (null, null, _ordersShopsLoadedOnce && !_ordersShopsLoadFailed ? OrdersLink.Gone : OrdersLink.Unresolved);
        return (Blank(s.Username), Blank(s.Name), OrdersLink.Found);
        static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    internal static string OpenShopConfirmText(string label, MoShopResult q)
    {
        var lines = new List<string> { $"Nhờ app Shopee Check Đơn mở shop {label}?", "" };
        // Chỉ có lượt hẹn (server mới: có `pendingRun` mà `running` = false): check đơn KHÔNG đang chạy nên không bị dừng — nói giờ hẹn thay cho câu "sẽ DỪNG".
        // Server cũ (không có hai trường) hoặc đang có phiên thật (running = true / thiếu): giữ câu cũ.
        var onlyPending = q.Running == false && q.PendingRun is not null;
        if (q.StopsCheck && !onlyPending) lines.Add("• Check đơn đang chạy sẽ DỪNG cho tới khi bạn đóng cửa sổ Brave vừa mở.");
        else if (q.StopsCheck && !CleanServerMessage(q.Message).Contains("hẹn", StringComparison.OrdinalIgnoreCase))   // server đã nói giờ hẹn trong message thì không nhắc lại
            lines.Add($"• Check đơn đang hẹn chạy lại lúc {q.PendingRun}. Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy lúc {q.PendingRun}.");
        if (q.ClosesWindow) lines.Add("• Cửa sổ Brave đang mở (từ lần mở trước) sẽ bị ĐÓNG.");
        // Message của `query` (vd lượt hẹn chạy lại check đơn lúc mấy giờ): đã làm sạch dòng mới, tối đa 400 ký tự.
        if (CleanServerMessage(q.Message) is { Length: > 0 } note) lines.Add("• App check đơn nói: " + note);
        if (q.Entry == MoShopResult.EntrySubAccount) lines.Add("• Vào qua tài khoản phụ" + (Acct(q) is { Length: > 0 } a ? $" {a}" : "") + ".");
        else if (q.Entry == MoShopResult.EntryDirect) lines.Add("• Vào trực tiếp" + (Acct(q) is { Length: > 0 } b ? $" (tài khoản {b})" : "") + ".");
        return string.Join("\n", lines);
    }

    /// <summary>Làm sạch một message của server trước khi đưa vào hộp thoại: ký tự điều khiển / xuống dòng → dấu cách, gộp khoảng trắng, tối đa <paramref name="max"/> ký tự (cắt thì thêm "…").</summary>
    internal static string CleanServerMessage(string? text, int max = 400)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        var lastSpace = true;
        foreach (var c in text)
        {
            var space = char.IsWhiteSpace(c) || char.IsControl(c) || c == (char)0x2028 || c == (char)0x2029;
            if (space)
            {
                if (!lastSpace) sb.Append(' ');
                lastSpace = true;
            }
            else
            {
                sb.Append(c);
                lastSpace = false;
            }
        }
        var s = sb.ToString().TrimEnd();
        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>Câu tiếng Việt cho mỗi mã kết quả: ưu tiên message của server, có câu dự phòng khi rỗng; mã mà user PHẢI làm gì đó thì kèm câu việc cần làm (bỏ qua nếu message
    /// server đã có đúng ý đó — không nhắc trùng). <see cref="MoShopResult.WindowOpen"/> = false: cửa sổ Brave không còn nên không nói "tìm shop trong cửa sổ", "check đơn còn dừng",
    /// "nhìn tên shop trên cửa sổ"; thiếu / null thì như cũ.</summary>
    internal static string DescribeMoShop(MoShopResult r, string label)
    {
        var m = r.Message.Trim();
        var windowGone = r.WindowOpen == false;
        string Pick(string fallback) => m.Length > 0 ? m : fallback;
        string Add(string sentence, string key) => m.Contains(key, StringComparison.OrdinalIgnoreCase) ? "" : " " + sentence;
        // Cửa sổ đã đóng: một câu nói thẳng việc còn lại (không nhắc trùng nếu server đã nói "đã đóng").
        var closedNote = Add("Cửa sổ Brave đã đóng — bấm \"Mở shop\" lại khi cần.", "đã đóng");
        // Cửa sổ Brave còn lại sau các mã này; nếu check đơn đang bị dừng thì nó dừng tới khi user đóng cửa sổ (không nhắc lại nếu server đã nói "dừng").
        var stopNote = !windowGone && r.StopsCheck && (r.Code is MoShopCodes.Ok or MoShopCodes.OpenedUnverified or MoShopCodes.Highlighted or MoShopCodes.AtPicker) && !m.Contains("dừng", StringComparison.OrdinalIgnoreCase)
            ? " Check đơn vẫn dừng cho tới khi bạn đóng cửa sổ Brave này."
            : "";
        switch (r.Code)
        {
            case MoShopCodes.Ok:
                return windowGone
                    ? Pick("Đã mở shop, tên shop khớp đúng.") + closedNote
                    : Pick("Đã mở shop, tên shop khớp đúng. Cửa sổ Brave nằm sẵn đó để bạn thao tác.") + stopNote;
            case MoShopCodes.OpenedUnverified:
                return windowGone
                    ? Pick("Đã mở shop nhưng app không đọc được tên shop để xác minh.") + closedNote
                    : Pick("Đã mở shop nhưng app không đọc được tên shop để xác minh.") +
                      Add($"Hãy tự nhìn tên shop trên cửa sổ Brave cho đúng {label} trước khi xoá SP.", "tự nhìn tên shop") + stopNote;
            case MoShopCodes.Highlighted:
                return windowGone
                    ? Pick("App chưa tự bấm vào shop được.") + closedNote
                    : Pick("App chưa tự bấm vào shop được; dòng shop đã được tô sáng trong cửa sổ Brave.") +
                      Add("Bạn bấm \"Chi tiết\" ở dòng được tô sáng để vào shop, rồi nhìn tên shop cho đúng trước khi xoá SP.", "Chi tiết") + stopNote;
            case MoShopCodes.AtPicker:
                return windowGone
                    ? Pick("App không tô sáng được dòng shop.") + closedNote
                    : Pick("Cửa sổ Brave đang ở trang chọn shop nhưng app không tô sáng được dòng shop.") +
                      Add("Bạn tự tìm shop trong danh sách, bấm \"Chi tiết\", rồi nhìn tên shop cho đúng trước khi xoá SP.", "Chi tiết") + stopNote;
            case MoShopCodes.WrongShop:
                // Vào thẳng (cửa sổ còn): app không có tab nào để đóng — cửa sổ ĐANG ở shop khác và vẫn mở. Qua tài khoản phụ / cửa sổ đã đóng: app không dùng nó nữa.
                return r.Entry == MoShopResult.EntryDirect && !windowGone
                    ? Pick("Cửa sổ Brave ĐANG ở shop khác (không phải shop này).") +
                      Add("Cửa sổ vẫn mở — đừng xoá SP ở đó; kiểm lại shop_id và ghép shop check đơn.", "xoá SP")
                    : Pick("Cửa sổ vừa mở là shop KHÁC với shop này.") +
                      Add("App đã không dùng cửa sổ đó — đừng xoá SP ở đó; kiểm lại shop_id và ghép shop check đơn.", "xoá SP");
            case MoShopCodes.NotFound:
                return Pick("App check đơn chưa biết shop này. Chạy check đơn tài khoản chứa shop đó một lần, hoặc ghép đúng shop check đơn ở khung \"Shop bên check đơn\", rồi bấm lại.");
            case MoShopCodes.Ambiguous:
                return Pick("Có nhiều tài khoản bên check đơn cùng khớp shop này nên app không dám chọn. Kiểm lại ghép shop (mỗi shop chỉ một tài khoản) rồi bấm lại.");
            case MoShopCodes.Busy:
                return Pick("App check đơn đang bận việc khác. Đợi nó xong (hoặc dừng việc đó bên app check đơn) rồi bấm lại.");
            case MoShopCodes.Flash:
                return Pick("App check đơn đang chạy gói Flash. Đợi chạy xong rồi bấm lại.");
            case MoShopCodes.Captcha:
                return windowGone
                    ? Pick("Shopee đòi xác minh (captcha).") + Add("Cửa sổ Brave đã đóng — bấm \"Mở shop\" lại rồi tự giải xác minh.", "giải xác minh")
                    : Pick("Shopee đòi xác minh (captcha).") + Add("Mở cửa sổ Brave, tự giải xác minh rồi bấm \"Mở shop\" lại.", "giải xác minh");
            case MoShopCodes.NeedLogin:
                return windowGone
                    ? Pick("Tài khoản chưa đăng nhập.") + Add("Cửa sổ Brave đã đóng — bấm \"Mở shop\" lại rồi đăng nhập tài khoản đó.", "đăng nhập tài khoản đó")
                    : Pick("Tài khoản chưa đăng nhập.") + Add("Đăng nhập tài khoản đó trong cửa sổ Brave rồi bấm \"Mở shop\" lại.", "đăng nhập tài khoản đó");
            case MoShopCodes.Cancelled:
                return Pick("Việc mở shop đã bị huỷ bên app check đơn.");
            case MoShopCodes.Error:
                return Pick("App check đơn báo lỗi khi mở shop. Thử lại; nếu vẫn lỗi, xem log của app check đơn.");
            case MoShopCodes.BadRequest:
                return Pick("App check đơn không hiểu yêu cầu — hai app có thể khác phiên bản. Cập nhật cả hai app rồi thử lại.");
            case MoShopCodes.NotRunning:
                return "Mở app Shopee Check Đơn rồi bấm lại" + (m.Length > 0 ? ", hoặc " + m : "") + ".";   // m (nếu có) = lý do quyền do client báo
            case MoShopCodes.NoReply:
                return "App check đơn đóng kết nối khi chưa trả kết quả. Xem cửa sổ Brave (có thể shop đã mở — tự nhìn tên shop cho đúng trước khi xoá SP) rồi thử lại." +
                       (m.Length > 0 ? " (" + m + ")" : "");
            case MoShopCodes.BadReply:
                return "Không đọc được trả lời của app check đơn — hai app có thể khác phiên bản." + (m.Length > 0 ? " (" + m + ")" : "");
            case MoShopCodes.Timeout:
                return "App check đơn không trả lời kịp. Xem cửa sổ Brave (có thể shop đã mở — tự nhìn tên shop cho đúng trước khi xoá SP) hoặc bấm lại." +
                       (m.Length > 0 ? " (" + m + ")" : "");
            default:
                return $"Kết quả lạ từ app check đơn ({r.Code}) — không coi là đã mở được." + (m.Length > 0 ? " " + m : "");
        }
    }

    /// <summary>Tắt app: thôi chờ lượt đang chạy (không treo). App check đơn vẫn làm tiếp việc đã nhận — cửa sổ là của user.</summary>
    private void CancelOpenShopWait()
    {
        try { _moShopCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
