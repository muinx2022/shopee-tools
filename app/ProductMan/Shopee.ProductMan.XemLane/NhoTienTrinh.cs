using System;
using System.IO;
using System.Text.Json;

namespace Shopee.ProductMan.XemLane;

/// <summary>Nhớ hai ô ribbon số tiến trình vào <c>tu-dong-tien-trinh.json</c>. Đọc hỏng ⇒ mặc định (1, null).</summary>
internal static class NhoTienTrinh
{
    internal const string TenTep = "tu-dong-tien-trinh.json";

    private sealed class Ban
    {
        public int SoTienTrinh { get; set; } = 1;
        public int? SoSpMoiTienTrinh { get; set; }
    }

    internal static (int SoTienTrinh, int? SoSpMoiTienTrinh) Doc(string? thuMuc)
    {
        if (string.IsNullOrWhiteSpace(thuMuc)) return (1, null);
        try
        {
            var p = Path.Combine(thuMuc, TenTep);
            if (!File.Exists(p)) return (1, null);
            var b = JsonSerializer.Deserialize<Ban>(File.ReadAllText(p));
            if (b is null) return (1, null);
            var n = b.SoTienTrinh is >= 1 and <= 8 ? b.SoTienTrinh : 1;
            int? k = b.SoSpMoiTienTrinh is int x && x >= 1 ? x : null;
            return (n, k);
        }
        catch { return (1, null); }
    }

    internal static void Ghi(string? thuMuc, int soTienTrinh, int? soSpMoiTienTrinh)
    {
        if (string.IsNullOrWhiteSpace(thuMuc)) return;
        try
        {
            Directory.CreateDirectory(thuMuc);
            var b = new Ban
            {
                SoTienTrinh = soTienTrinh is >= 1 and <= 8 ? soTienTrinh : 1,
                SoSpMoiTienTrinh = soSpMoiTienTrinh is int k && k >= 1 ? k : null,
            };
            File.WriteAllText(Path.Combine(thuMuc, TenTep), JsonSerializer.Serialize(b));
        }
        catch { /* nhớ là phụ */ }
    }
}
