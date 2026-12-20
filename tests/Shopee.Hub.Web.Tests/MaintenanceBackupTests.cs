using Shopee.Hub.Web.Services;

namespace Shopee.Hub.Web.Tests;

/// <summary>
/// Backup đêm của MaintenanceService: không chép files/videos (bộ đệm video chuyển giữa máy, hàng chục GB) và
/// luật "giữ 7 bản" chỉ xét thư mục tên yyyyMMdd — pg, pre-*... do cron/người ghi vào backups/ không được đụng.
/// </summary>
public sealed class MaintenanceBackupTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "hub-backup-" + Guid.NewGuid().ToString("N"));

    private string Touch(string rel, string content = "x")
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void CopyDir_BoQuaVideosCap1_VanChepThuMucKhacVaFileGoc()
    {
        Touch("files/root.txt");
        Touch("files/videos/a.mp4");
        Touch("files/videos/sub/b.mp4");
        Touch("files/config/accounts.json");
        Touch("files/cookies/c.json");
        Touch("files/images/i.jpg");

        MaintenanceService.CopyDir(Path.Combine(_root, "files"), Path.Combine(_root, "out"), boQuaThuMucCap1: "videos");

        var out_ = Path.Combine(_root, "out");
        Assert.False(Directory.Exists(Path.Combine(out_, "videos")));
        Assert.True(File.Exists(Path.Combine(out_, "root.txt")));
        Assert.True(File.Exists(Path.Combine(out_, "config", "accounts.json")));
        Assert.True(File.Exists(Path.Combine(out_, "cookies", "c.json")));
        Assert.True(File.Exists(Path.Combine(out_, "images", "i.jpg")));
    }

    [Fact]
    public void CopyDir_VideosLongSauHonCap1_VanDuocChep()
    {
        Touch("files/videos/a.mp4");
        Touch("files/workbooks/videos/x");
        Touch("files/workbooks/y.xlsx");

        MaintenanceService.CopyDir(Path.Combine(_root, "files"), Path.Combine(_root, "out"), boQuaThuMucCap1: "videos");

        var out_ = Path.Combine(_root, "out");
        Assert.False(Directory.Exists(Path.Combine(out_, "videos")));
        Assert.True(File.Exists(Path.Combine(out_, "workbooks", "videos", "x")));
        Assert.True(File.Exists(Path.Combine(out_, "workbooks", "y.xlsx")));
    }

    [Fact]
    public void CopyDir_KhongTruyenBoQua_ChepTatCa()
    {
        Touch("files/videos/a.mp4");

        MaintenanceService.CopyDir(Path.Combine(_root, "files"), Path.Combine(_root, "out"));

        Assert.True(File.Exists(Path.Combine(_root, "out", "videos", "a.mp4")));
    }

    [Fact]
    public void ChonBanNgayCanXoa_Giu7BanNgayMoiNhat_KhongDungThuMucKhac()
    {
        var backups = Path.Combine(_root, "backups");
        var ngay = new[]
        {
            "20261101", "20261102", "20261103", "20261104", "20261105",
            "20261106", "20261107", "20261108", "20261109",
        };
        var khac = new[] { "pg", "pre-slot-20260727", "20261399" };
        var tatCa = ngay.Concat(khac).Select(n => Path.Combine(backups, n)).ToArray();
        foreach (var d in tatCa) Directory.CreateDirectory(d);

        var xoa = MaintenanceService.ChonBanNgayCanXoa(Directory.GetDirectories(backups), 7);

        Assert.Equal(
            new[] { "20261101", "20261102" },
            xoa.Select(d => Path.GetFileName(d)).OrderBy(n => n, StringComparer.Ordinal).ToArray());

        // Áp đúng như Backup(): xoá phần được chọn → còn lại 7 bản ngày + 3 thư mục khác nguyên vẹn.
        foreach (var d in xoa) Directory.Delete(d, recursive: true);
        var con = Directory.GetDirectories(backups).Select(d => Path.GetFileName(d)).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(10, con.Count);
        foreach (var k in khac) Assert.Contains(k, con);
        Assert.DoesNotContain("20261101", con);
        Assert.DoesNotContain("20261102", con);
    }

    [Fact]
    public void ChonBanNgayCanXoa_IT_HonGiongNhau_KhongXoaGi()
    {
        var backups = Path.Combine(_root, "backups");
        foreach (var n in new[] { "20261101", "pg", "pre-x" }) Directory.CreateDirectory(Path.Combine(backups, n));

        Assert.Empty(MaintenanceService.ChonBanNgayCanXoa(Directory.GetDirectories(backups), 7));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
