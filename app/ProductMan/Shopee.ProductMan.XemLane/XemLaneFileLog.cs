using System;
using System.IO;
using System.Text;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Nhật ký BỀN của làn Xem (cửa sổ list shop): mỗi ngày một file <c>xem-lane-yyyy-MM-dd.log</c> trong thư mục <see cref="IXemLaneServices.ThuMucNhatKy"/>
/// (Shopee.App: <c>&lt;Workspace&gt;\logs</c>, cạnh log của Harvest). Trước khi chuyển sang Product Man các dòng này đi vào ActivityLog của check đơn (UI + file xoay vòng);
/// nay là file riêng để còn truy được "shop nào xoá nháp bao nhiêu / đăng nhập kẹt ở đâu". Mỗi dòng: <c>HH:mm:ss [email] nội dung</c>.
/// <para>Trần dung lượng: file vượt <see cref="TranByte"/> thì đổi tên thành <c>.1</c> (đè bản <c>.1</c> cũ) rồi ghi file mới. File của ngày cũ hơn <see cref="GiuNgay"/> bị dọn (chỉ file đúng mẫu tên).</para>
/// Không bao giờ ném — ghi log là phụ.
/// </summary>
internal sealed class XemLaneFileLog
{
    internal const long TranByte = 4 * 1024 * 1024;
    internal const int GiuNgay = 30;
    private const string Mau = "xem-lane-*.log*";

    private static readonly object Khoa = new();
    private readonly string? _thuMuc;
    private readonly Func<DateTime> _bayGio;
    private bool _daDon;

    public XemLaneFileLog(string? thuMuc, Func<DateTime>? bayGio = null)
    {
        _thuMuc = string.IsNullOrWhiteSpace(thuMuc) ? null : thuMuc;
        _bayGio = bayGio ?? (() => DateTime.Now);
    }

    /// <summary>Tên file của một ngày.</summary>
    internal static string TenFile(DateTime ngay) => $"xem-lane-{ngay:yyyy-MM-dd}.log";

    /// <summary>PURE — một dòng file: giờ + email (nếu có) + nội dung. Nội dung đã tự mang <c>[email]</c> thì không thêm lần nữa.</summary>
    internal static string DinhDang(DateTime luc, string? email, string noiDung)
    {
        var e = (email ?? string.Empty).Trim();
        var dau = luc.ToString("HH:mm:ss");
        if (e.Length == 0 || noiDung.StartsWith("[" + e + "]", StringComparison.Ordinal)) { return $"{dau} {noiDung}"; }
        return $"{dau} [{e}] {noiDung}";
    }

    /// <summary>PURE — file này đủ cũ để dọn không? (chỉ tên đúng mẫu <c>xem-lane-yyyy-MM-dd.log[.1]</c>).</summary>
    internal static bool DaQuaHan(string tenFile, DateTime homNay)
    {
        if (!tenFile.StartsWith("xem-lane-", StringComparison.Ordinal) || tenFile.Length < "xem-lane-yyyy-MM-dd.log".Length) { return false; }
        if (!DateTime.TryParseExact(tenFile.Substring(9, 10), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var ngay)) { return false; }
        return (homNay.Date - ngay.Date).TotalDays > GiuNgay;
    }

    public void Ghi(string? email, string noiDung)
    {
        if (_thuMuc is null) { return; }
        try
        {
            var bay = _bayGio();
            var dong = DinhDang(bay, email, noiDung) + Environment.NewLine;
            lock (Khoa)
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
                if (DaQuaHan(Path.GetFileName(f), homNay)) { try { File.Delete(f); } catch { /* bỏ qua */ } }
            }
        }
        catch { /* bỏ qua */ }
    }
}
