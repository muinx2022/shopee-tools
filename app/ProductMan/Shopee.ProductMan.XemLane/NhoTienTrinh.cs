using System;
using System.IO;
using System.Text.Json;

namespace Shopee.ProductMan.XemLane;

/// <summary>Nhớ cấu hình số tiến trình / số tab mỗi shop vào <c>tu-dong-tien-trinh.json</c>. Đọc hỏng ⇒ mặc định.</summary>
internal static class NhoTienTrinh
{
    internal const string TenTep = "tu-dong-tien-trinh.json";

    private sealed class Ban
    {
        public int SoTienTrinh { get; set; } = 1;
        public int SoTabMoiShop { get; set; } = 1;
        public int? SoSpMoiTienTrinh { get; set; }
    }

    internal static (int SoTienTrinh, int SoTabMoiShop, int? SoSpMoiTienTrinh) KepCauHinhGanVideo(
        int soTienTrinh,
        int soTabMoiShop,
        int? soSpMoiTienTrinh)
    {
        var m = soTienTrinh is >= 1 and <= ChiaViecTienTrinh.TranTienTrinh ? soTienTrinh : 1;
        var kTab = soTabMoiShop is >= 1 and <= ChiaViecTienTrinh.TranTabMoiShop ? soTabMoiShop : 1;
        if (m * kTab > ChiaViecTienTrinh.TranTongLuongGanVideo)
            kTab = Math.Max(1, ChiaViecTienTrinh.TranTongLuongGanVideo / m);
        int? lSp = soSpMoiTienTrinh is int x && x >= 1 ? x : null;
        return (m, kTab, lSp);
    }

    internal static (int SoTienTrinh, int? SoSpMoiTienTrinh) Doc(string? thuMuc)
    {
        var (n, _, k) = DocCauHinhGanVideo(thuMuc);
        return (n, k);
    }

    internal static (int SoTienTrinh, int SoTabMoiShop, int? SoSpMoiTienTrinh) DocCauHinhGanVideo(string? thuMuc)
    {
        if (string.IsNullOrWhiteSpace(thuMuc)) return (1, 1, null);
        try
        {
            var p = Path.Combine(thuMuc, TenTep);
            if (!File.Exists(p)) return (1, 1, null);
            var b = JsonSerializer.Deserialize<Ban>(File.ReadAllText(p));
            if (b is null) return (1, 1, null);
            return KepCauHinhGanVideo(b.SoTienTrinh, b.SoTabMoiShop, b.SoSpMoiTienTrinh);
        }
        catch { return (1, 1, null); }
    }

    internal static void GhiCauHinhGanVideo(string? thuMuc, int soTienTrinh, int soTabMoiShop, int? soSpMoiTienTrinh)
    {
        if (string.IsNullOrWhiteSpace(thuMuc)) return;
        try
        {
            Directory.CreateDirectory(thuMuc);
            var (m, kTab, lSp) = KepCauHinhGanVideo(soTienTrinh, soTabMoiShop, soSpMoiTienTrinh);
            var b = new Ban
            {
                SoTienTrinh = m,
                SoTabMoiShop = kTab,
                SoSpMoiTienTrinh = lSp,
            };
            File.WriteAllText(Path.Combine(thuMuc, TenTep), JsonSerializer.Serialize(b));
        }
        catch { /* nhớ là phụ */ }
    }

    internal static void Ghi(string? thuMuc, int soTienTrinh, int? soSpMoiTienTrinh)
    {
        if (string.IsNullOrWhiteSpace(thuMuc)) return;
        var (_, tabCu, _) = DocCauHinhGanVideo(thuMuc);
        GhiCauHinhGanVideo(thuMuc, soTienTrinh, tabCu, soSpMoiTienTrinh);
    }
}
