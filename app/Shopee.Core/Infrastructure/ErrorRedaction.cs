namespace Shopee.Core.Infrastructure;

/// <summary>
/// Sổ đăng ký bộ che bí mật cho thông báo lỗi cấp app. Module nào giữ bí mật riêng (Product Man: key Kiot / mật khẩu proxy trên form)
/// đăng ký một hàm che; chỗ nào hiện/ghi lỗi toàn app (hộp thoại lỗi UI, <c>shopeesuite-crash.log</c>) chạy <see cref="Apply"/> trước khi hiện/ghi.
/// Hàm che ném thì bỏ qua hàm đó (không bao giờ làm hỏng đường báo lỗi).
/// </summary>
public static class ErrorRedaction
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Func<string, string>> Redactors = new(StringComparer.Ordinal);

    /// <summary>Đăng ký (hoặc thay) bộ che của <paramref name="owner"/>.</summary>
    public static void Set(string owner, Func<string, string> redact)
    {
        lock (Gate) Redactors[owner] = redact;
    }

    /// <summary>Gỡ bộ che của <paramref name="owner"/>.</summary>
    public static void Remove(string owner)
    {
        lock (Gate) Redactors.Remove(owner);
    }

    /// <summary>Chạy mọi bộ che đã đăng ký lên <paramref name="text"/>.</summary>
    public static string Apply(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        Func<string, string>[] list;
        lock (Gate) list = Redactors.Values.ToArray();
        foreach (var r in list)
        {
            try { text = r(text); }
            catch { /* bộ che hỏng → bỏ qua, vẫn phải báo được lỗi */ }
        }
        return text;
    }
}
