using Shopee.Core.Coordination;
using Shopee.Hub;
using XuLyDonShopee.Core.Services;

namespace Shopee.Hub.Web.Services;

/// <summary>
/// Đọc/ghi các file cấu hình dùng chung QUA kho file của Hub (bảng files + blob) — web-hub là NGUỒN SỰ THẬT.
/// Client kéo về qua /manifest + /files như cũ; mỗi lần lưu bump version → client tự pull trong ≤3 phút.
///
/// QUAN TRỌNG về JSON: các store WPF ghi bằng <c>JsonSerializer.Serialize(list, {WriteIndented=true})</c> =
/// PascalCase (tên property C# nguyên bản). Phải GIỮ ĐÚNG kiểu đó (khác camelCase của API /fleet) để client
/// đọc lại được. Đọc thì case-insensitive + strip BOM (store WPF ghi UTF-8 CÓ BOM).
/// </summary>
public sealed class FileStoreConfigService
{
    /// <summary>Cấu hình DÙNG CHUNG của module Đơn hàng (khối Google Sheet) — client kéo/đẩy qua route
    /// <c>/orders-config</c> (KHÔNG qua PUT /files/config/* nên không dính chặn AllowClientConfigPush).</summary>
    public const string OrdersFile = "config/orders.json";

    // Khớp store WPF: PascalCase + indented. KHÔNG dùng web defaults (camelCase) ở đây.
    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions ReadOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly HubDatabase _db;
    public FileStoreConfigService(HubDatabase db) => _db = db;

    /// <summary>Version manifest hiện tại của 1 file (0 nếu chưa có) — dùng làm If-Match khi lưu.</summary>
    public int VersionOf(string name) =>
        _db.ListFiles().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal))?.Version ?? 0;

    /// <summary>Ghi 1 object cấu hình với optimistic concurrency. Trả (ok, version, conflict). conflict != null
    /// (thường "version-conflict") = có client vừa đẩy chen giữa → UI báo tải lại.</summary>
    public FilePutResponse Save(string name, object value, int ifMatch)
    {
        var json = JsonSerializer.Serialize(value, value.GetType(), WriteOpts);
        var bytes = new UTF8Encoding(false).GetBytes(json);   // KHÔNG BOM
        return _db.PutFile(name, bytes, ifMatch, "hub-web");
    }

    // ── Đọc cấu hình dùng chung (bản sao — sửa xong gọi Save để ghi lại) ──
    public OrdersSharedConfig Orders()
    {
        var bytes = _db.ReadFile(OrdersFile);
        if (bytes is null || bytes.Length == 0) return new OrdersSharedConfig();
        try { return JsonSerializer.Deserialize<OrdersSharedConfig>(NoBom(bytes), ReadOpts) ?? new OrdersSharedConfig(); }
        catch { return new OrdersSharedConfig(); }
    }

    /// <summary>Gộp cấu hình GSheet client đẩy lên (endpoint <c>POST /orders-config</c>) theo luật ĐỐI XỨNG với
    /// chiều kéo — "khối GSheet là MỘT đơn vị" (<see cref="GsheetConfigSync.QuyetDinhNhanBanClient"/>): URL client
    /// gửi lên RỖNG → KHÔNG ghi gì (máy chưa cấu hình không được xoá cấu hình của cả fleet); URL NON-EMPTY → ghi
    /// CẢ url LẪN tab LẪN sheet2, kể cả khi tab/sheet2 rỗng (= "tự động theo tháng" / "không ghi file phụ" — nhờ
    /// vậy xoá được override từ client). Không có gì đổi thật → KHÔNG Save (khỏi bump version làm cả fleet
    /// re-pull). Thử lại tối đa 3 lần nếu dính version-conflict (máy khác đẩy chen). Trả true = đã lưu / không
    /// cần lưu.</summary>
    public bool MergeOrdersConfig(OrdersSharedConfig incoming)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var cur = Orders();
            var quyet = GsheetConfigSync.QuyetDinhNhanBanClient(
                incoming.GsheetWebAppUrl, incoming.GsheetTabName, incoming.GsheetSheet2,
                cur.GsheetWebAppUrl, cur.GsheetTabName, cur.GsheetSheet2);
            if (!quyet.Ap) return true;   // client rỗng (không đè) hoặc trùng bản đang có → không Save, không bump version

            cur.GsheetWebAppUrl = quyet.Url;
            cur.GsheetTabName = quyet.Tab;
            cur.GsheetSheet2 = quyet.Sheet2;
            if (Save(OrdersFile, cur, VersionOf(OrdersFile)).Ok) return true;
            // version-conflict → vòng lặp đọc lại bản mới rồi gộp lại.
        }
        return false;
    }

    /// <summary>Bỏ BOM UTF-8 đầu file (store WPF ghi CÓ BOM; System.Text.Json ném lỗi nếu còn BOM).</summary>
    private static string NoBom(byte[] bytes)
    {
        var s = Encoding.UTF8.GetString(bytes);
        return s.Length > 0 && s[0] == '﻿' ? s[1..] : s;
    }
}
