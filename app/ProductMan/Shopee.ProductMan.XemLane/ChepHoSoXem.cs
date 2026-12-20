using System;
using System.IO;

namespace Shopee.ProductMan.XemLane;

/// <summary>Chép hồ sơ xem đã đăng nhập sang hồ sơ worker. Chỉ gọi SAU khi Brave chính đã thoát. Bỏ file khoá Chromium.</summary>
internal static class ChepHoSoXem
{
    internal static void Chep(string nguon, string dich)
    {
        if (string.IsNullOrWhiteSpace(nguon) || !Directory.Exists(nguon))
            throw new DirectoryNotFoundException("Không thấy hồ sơ xem để chép: " + nguon);
        if (string.IsNullOrWhiteSpace(dich))
            throw new ArgumentException("Đường hồ sơ đích trống.", nameof(dich));

        var dichDay = Path.GetFullPath(dich);
        var cha = Path.GetDirectoryName(dichDay);
        if (string.IsNullOrEmpty(cha))
            throw new InvalidOperationException("Không xác định được thư mục cha của hồ sơ đích: " + dich);
        Directory.CreateDirectory(cha);

        var tam = dichDay + ".chep-tam-" + Guid.NewGuid().ToString("N");
        var cu = dichDay + ".chep-cu-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(tam);
            ChepThuMuc(nguon, tam);
            ThayHoSoDich(tam, dichDay, cu);
        }
        catch
        {
            XoaThuMucNeuCo(tam);
            throw;
        }
        finally
        {
            XoaThuMucNeuCo(tam);
        }
    }

    /// <summary>Đưa bản chép tạm vào đích. Đích cũ chỉ bị thay sau khi bản tạm đã đủ; lỗi thì trả lại bản cũ.</summary>
    private static void ThayHoSoDich(string tam, string dich, string cu)
    {
        var daCatCu = false;
        if (Directory.Exists(dich))
        {
            Directory.Move(dich, cu);
            daCatCu = true;
        }
        try
        {
            Directory.Move(tam, dich);
        }
        catch
        {
            if (daCatCu && !Directory.Exists(dich) && Directory.Exists(cu))
            {
                try { Directory.Move(cu, dich); } catch { /* trả lại bản cũ là best-effort */ }
            }
            throw;
        }
        if (daCatCu) XoaThuMucNeuCo(cu);
    }

    private static void XoaThuMucNeuCo(string duong)
    {
        try { if (Directory.Exists(duong)) Directory.Delete(duong, recursive: true); } catch { /* dọn tạm best-effort */ }
    }

    private static void ChepThuMuc(string nguon, string dich)
    {
        Directory.CreateDirectory(dich);
        foreach (var tep in Directory.GetFiles(nguon))
        {
            var ten = Path.GetFileName(tep);
            if (BoQua(ten)) continue;
            File.Copy(tep, Path.Combine(dich, ten), overwrite: true);
        }
        foreach (var con in Directory.GetDirectories(nguon))
        {
            var ten = Path.GetFileName(con);
            if (BoQua(ten)) continue;
            ChepThuMuc(con, Path.Combine(dich, ten));
        }
    }

    internal static bool BoQua(string ten)
    {
        if (string.IsNullOrEmpty(ten)) return true;
        if (ten.StartsWith("Singleton", StringComparison.OrdinalIgnoreCase)) return true;
        if (ten.Equals("lockfile", StringComparison.OrdinalIgnoreCase)) return true;
        if (ten.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
