using System.IO;

namespace Shopee.Suite.Services;

/// <summary>
/// File log lỗi của Suite (<c>%TEMP%\shopeesuite-crash.log</c>) có GIỚI HẠN: xoay file khi vượt <see cref="MaxBytes"/> (file cũ → <c>.1</c>, giữ đúng 1 file cũ)
/// và chặn lặp — cùng chữ ký lỗi (loại + thông báo + khung đầu stack) chỉ ghi đầy đủ LẦN ĐẦU, sau đó nhiều nhất mỗi <see cref="RepeatWindow"/> một dòng đếm.
/// Bản lỗi: một XamlParseException ném lại mỗi lượt layout làm file phình 1,8 GB trong 40 giây.
/// </summary>
internal sealed class CrashLog
{
    public static CrashLog Shared { get; } = new(Path.Combine(Path.GetTempPath(), "shopeesuite-crash.log"));

    public long MaxBytes { get; }
    public TimeSpan RepeatWindow { get; }

    /// <summary>Một mục log đầy đủ dài hơn mức này bị cắt (stack của lỗi lồng nhau có thể rất dài).</summary>
    private const int MaxEntryChars = 16_000;
    private const int MaxSignatures = 256;

    private sealed class Seen
    {
        public DateTimeOffset LastReport;
        public int Suppressed;
    }

    private readonly string _path;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Seen> _seen = new(StringComparer.Ordinal);

    public CrashLog(string path, long maxBytes = 5 * 1024 * 1024, TimeSpan? repeatWindow = null, Func<DateTimeOffset>? clock = null)
    {
        _path = path;
        MaxBytes = maxBytes;
        RepeatWindow = repeatWindow ?? TimeSpan.FromMinutes(1);
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>Chữ ký chống lặp: loại ngoại lệ + thông báo + dòng đầu của stack (ngoại lệ trong cùng nếu có lồng).</summary>
    internal static string Signature(Exception? ex)
    {
        if (ex is null) return "(null)";
        var root = ex;
        while (root.InnerException is not null) root = root.InnerException;
        var top = (root.StackTrace ?? "").Split('\n', 2)[0].Trim();
        return $"{ex.GetType().FullName}|{ex.Message}|{root.GetType().FullName}|{root.Message}|{top}";
    }

    public void Write(string source, Exception? ex)
    {
        try
        {
            lock (_gate)
            {
                var now = _clock();
                var sig = Signature(ex);
                if (_seen.TryGetValue(sig, out var seen))
                {
                    seen.Suppressed++;
                    if (now - seen.LastReport < RepeatWindow) return;
                    Append($"=== {source} @ {now:o} === (lặp lại {seen.Suppressed} lần kể từ lần ghi trước: {Truncate(ex?.GetType().Name + ": " + ex?.Message, 300)})\n\n");
                    seen.Suppressed = 0;
                    seen.LastReport = now;
                    return;
                }
                if (_seen.Count >= MaxSignatures) _seen.Clear();
                _seen[sig] = new Seen { LastReport = now };
                var text = Shopee.Core.Infrastructure.ErrorRedaction.Apply(ex?.ToString()) ?? "";
                Append($"=== {source} @ {now:o} ===\n{Truncate(text, MaxEntryChars)}\n\n");
            }
        }
        catch { /* log hỏng không được làm hỏng app */ }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + " …(cắt)";

    private void Append(string text)
    {
        try
        {
            var info = new FileInfo(_path);
            if (info.Exists && info.Length >= MaxBytes)
            {
                var old = _path + ".1";
                if (File.Exists(old)) File.Delete(old);
                File.Move(_path, old);
            }
        }
        catch { /* xoay lỗi (file đang bị khoá) → vẫn ghi tiếp */ }
        File.AppendAllText(_path, text);
    }
}
