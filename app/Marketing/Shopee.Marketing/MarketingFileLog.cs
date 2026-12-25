using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Shopee.Marketing;

/// <summary>
/// Nhật ký BỀN theo ngày của Tab Marketing (<c>marketing-yyyy-MM-dd.log</c> trong <see cref="IMarketingServices.ThuMucNhatKy"/>)
/// kết hợp bộ đệm theo tài khoản để hiển thị trực tiếp trên ô Nhật ký của <see cref="MarketingView"/>.
/// Không bao giờ ném — ghi log là phụ.
/// </summary>
public sealed class MarketingFileLog
{
    internal const long TranByte = 4 * 1024 * 1024;
    internal const int GiuNgay = 30;
    internal const int MaxLinesPerSource = 500;
    private const string Mau = "marketing-*.log*";
    internal const string GeneralSource = "Marketing";

    private readonly object _fileLock = new();
    private readonly object _bufLock = new();
    private readonly Dictionary<string, List<string>> _buffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _thuMuc;
    private readonly Func<DateTime> _bayGio;
    private bool _daDon;

    public MarketingFileLog(string? thuMuc, Func<DateTime>? bayGio = null)
    {
        _thuMuc = string.IsNullOrWhiteSpace(thuMuc) ? null : thuMuc;
        _bayGio = bayGio ?? (() => DateTime.Now);
    }

    /// <summary>Bắn khi một nguồn (email hoặc "Marketing") có dòng mới hoặc vừa bị xóa hiển thị.</summary>
    public event Action<string>? SourceUpdated;

    /// <summary>Đường dẫn file log hôm nay (rỗng nếu chưa cấu hình thư mục).</summary>
    public string CurrentLogPath => _thuMuc is null ? string.Empty : Path.Combine(_thuMuc, TenFile(_bayGio()));

    internal static string TenFile(DateTime ngay) => $"marketing-{ngay:yyyy-MM-dd}.log";

    internal static string DinhDang(DateTime luc, string? email, string noiDung)
    {
        var e = (email ?? string.Empty).Trim();
        var dau = luc.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        if (e.Length == 0 || noiDung.StartsWith("[" + e + "]", StringComparison.Ordinal))
        {
            return $"{dau} {noiDung}";
        }
        return $"{dau} [{e}] {noiDung}";
    }

    internal static bool DaQuaHan(string tenFile, DateTime homNay)
    {
        if (!tenFile.StartsWith("marketing-", StringComparison.Ordinal)
            || tenFile.Length < "marketing-yyyy-MM-dd.log".Length)
        {
            return false;
        }
        if (!DateTime.TryParseExact(tenFile.Substring(10, 10), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var ngay))
        {
            return false;
        }
        return (homNay.Date - ngay.Date).TotalDays > GiuNgay;
    }

    public void Append(string? source, string message)
    {
        var src = string.IsNullOrWhiteSpace(source) ? GeneralSource : source.Trim();
        var bay = _bayGio();
        var display = $"{bay:HH:mm:ss} {message}";

        lock (_bufLock)
        {
            if (!_buffers.TryGetValue(src, out var list))
            {
                list = new List<string>();
                _buffers[src] = list;
            }
            list.Add(display);
            if (list.Count > MaxLinesPerSource)
            {
                list.RemoveRange(0, list.Count - MaxLinesPerSource);
            }
        }

        GhiFile(bay, src, message);
        try { SourceUpdated?.Invoke(src); } catch { /* người nghe hỏng không được làm vỡ ghi log */ }
    }

    /// <summary>
    /// Ghi một dòng log cấp lô đúng 1 lần xuống file đĩa (<c>"Marketing"</c>), đồng thời đưa vào bộ đệm hiển thị
    /// của nguồn chung <c>"Marketing"</c> và từng email trong lô (khử trùng không phân biệt hoa/thường).
    /// </summary>
    public void AppendBatch(IEnumerable<string?>? accountEmails, string message)
    {
        var bay = _bayGio();
        var display = $"{bay:HH:mm:ss} {message}";
        var updatedSources = new List<string> { GeneralSource };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { GeneralSource };

        if (accountEmails is not null)
        {
            foreach (var raw in accountEmails)
            {
                if (string.IsNullOrWhiteSpace(raw)) { continue; }
                var email = raw.Trim();
                if (seen.Add(email))
                {
                    updatedSources.Add(email);
                }
            }
        }

        lock (_bufLock)
        {
            foreach (var src in updatedSources)
            {
                if (!_buffers.TryGetValue(src, out var list))
                {
                    list = new List<string>();
                    _buffers[src] = list;
                }
                list.Add(display);
                if (list.Count > MaxLinesPerSource)
                {
                    list.RemoveRange(0, list.Count - MaxLinesPerSource);
                }
            }
        }

        GhiFile(bay, GeneralSource, message);
        foreach (var src in updatedSources)
        {
            try { SourceUpdated?.Invoke(src); } catch { /* người nghe hỏng không được làm vỡ ghi log */ }
        }
    }

    public IReadOnlyList<string> Snapshot(string? source)
    {
        lock (_bufLock)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return _buffers.TryGetValue(GeneralSource, out var gen)
                    ? gen.ToList()
                    : Array.Empty<string>();
            }
            return _buffers.TryGetValue(source.Trim(), out var list)
                ? list.ToList()
                : Array.Empty<string>();
        }
    }

    public void Clear(string? source = null)
    {
        lock (_bufLock)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                _buffers.Clear();
            }
            else
            {
                _buffers.Remove(source.Trim());
            }
        }
        try { SourceUpdated?.Invoke(string.IsNullOrWhiteSpace(source) ? GeneralSource : source.Trim()); }
        catch { /* bỏ qua */ }
    }

    private void GhiFile(DateTime bay, string email, string noiDung)
    {
        if (_thuMuc is null) { return; }
        try
        {
            var dong = DinhDang(bay, email, noiDung) + Environment.NewLine;
            lock (_fileLock)
            {
                Directory.CreateDirectory(_thuMuc);
                var file = Path.Combine(_thuMuc, TenFile(bay));
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > TranByte)
                    {
                        var cu = file + ".1";
                        if (File.Exists(cu)) { File.Delete(cu); }
                        File.Move(file, cu);
                    }
                }
                catch { /* không xoay được thì cứ nối tiếp */ }
                File.AppendAllText(file, dong, Encoding.UTF8);
                if (!_daDon) { _daDon = true; DonFileCu(bay); }
            }
        }
        catch { /* ghi file là phụ */ }
    }

    private void DonFileCu(DateTime homNay)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_thuMuc!, Mau))
            {
                if (DaQuaHan(Path.GetFileName(f), homNay))
                {
                    try { File.Delete(f); } catch { /* bỏ qua */ }
                }
            }
        }
        catch { /* bỏ qua */ }
    }
}
