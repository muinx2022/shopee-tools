using System.Text.Json;
using System.Text.Json.Nodes;
using Shopee.Core.Harvest;
using static Shopee.Core.Tests.LocalMediaTestKit;

namespace Shopee.Core.Tests;

/// <summary>GĐ8 — <c>local-media.json</c> (hai thư mục lưu ảnh / video, chung với app Upload), dung lượng ổ và ngưỡng cảnh báo.</summary>
public sealed class LocalMediaSettingsTests : IDisposable
{
    private readonly string _dir = NewDir();
    private string FilePath => Path.Combine(_dir, "shared", "local-media.json");
    private LocalMediaSettingsStore Store() => new(FilePath);

    public void Dispose() => HarvestTestData.TryDelete(_dir);

    [Fact]
    public void ThieuFile_DungMacDinh_DungTenHopDong()
    {
        var s = Store().Load();
        Assert.Equal(@"D:\shopee-images", s.ImagesDir);
        Assert.Equal(@"D:\shopee-videos", s.VideosDir);
        Assert.Equal(LocalMediaSettings.Default, s);
        Assert.False(File.Exists(FilePath));   // đọc không tự tạo file
    }

    [Fact]
    public void Luu_RoiDoc_GhiDungHaiKhoaHopDong_KhongBom_KhongDeLaiFileTam()
    {
        Assert.True(Store().Save(new LocalMediaSettings(@"E:\anh", @"F:\video")));

        var loaded = Store().Load();
        Assert.Equal(@"E:\anh", loaded.ImagesDir);
        Assert.Equal(@"F:\video", loaded.VideosDir);

        var bytes = File.ReadAllBytes(FilePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "UTF-8 không BOM: app khác đọc bằng byte cũng parse được");
        using var doc = JsonDocument.Parse(bytes);
        Assert.Equal(@"E:\anh", doc.RootElement.GetProperty("imagesDir").GetString());
        Assert.Equal(@"F:\video", doc.RootElement.GetProperty("videosDir").GetString());
        Assert.Equal(2, doc.RootElement.EnumerateObject().Count());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, "*.tmp"));   // ghi nguyên tử: không sót file tạm
    }

    [Fact]
    public void Luu_GiuNguyenKhoaLaCuaPhienKhac()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, """{ "imagesDir": "D:\\a", "videosDir": "D:\\b", "khoaLa": { "x": 1 } }""");
        Assert.True(Store().Save(new LocalMediaSettings(@"E:\moi", @"D:\b")));
        var root = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        Assert.Equal(@"E:\moi", (string?)root["imagesDir"]);
        Assert.Equal(1, (int?)root["khoaLa"]!["x"]);
    }

    [Fact]
    public void KhoaThieuRongHoacKhongTuyetDoi_DungMacDinhTungKhoa()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, """{ "imagesDir": "anh-tuong-doi", "videosDir": "G:\\video" }""");
        var s = Store().Load();
        Assert.Equal(LocalMediaSettings.DefaultImagesDir, s.ImagesDir);   // không tuyệt đối → không dùng (sẽ ghi vào thư mục làm việc của app)
        Assert.Equal(@"G:\video", s.VideosDir);

        File.WriteAllText(FilePath, """{ "imagesDir": "  ", "videosDir": 5 }""");
        Assert.Equal(LocalMediaSettings.Default, Store().Load());
    }

    [Theory]
    [InlineData(@"\shopee-images")]          // theo ổ hiện hành của app — không phải đường dẫn cố định
    [InlineData(@"D:shopee-images")]         // theo thư mục hiện hành của ổ D
    [InlineData(@"/shopee-images")]
    [InlineData(@"images\sub")]
    public void DuongDanThieuOHoacThuMuc_DungMacDinh(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(new { imagesDir = path, videosDir = path }));
        Assert.Equal(LocalMediaSettings.Default, Store().Load());
    }

    [Theory]
    [InlineData(@"E:\anh")]
    [InlineData(@"E:/anh")]
    [InlineData(@"\\nas\chia-se\anh")]
    public void DuongDanDayDu_DuocDung(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(new { imagesDir = path, videosDir = path }));
        Assert.Equal(new LocalMediaSettings(path, path), Store().Load());
    }

    /// <summary>Việc 8: file CÓ mà không đọc / parse được → Lưu KHÔNG ghi đè (ghi bản sạch sẽ làm mất khoá lạ của phiên khác); báo lý do cho UI. Người dùng
    /// sửa / xoá file thì lưu lại được.</summary>
    [Fact]
    public void FileHong_DungMacDinh_LuuKhongGhiDe_BaoLoi_SuaFileRoiLuuDuoc()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        const string broken = "{ không phải json";
        File.WriteAllText(FilePath, broken);
        Assert.Equal(LocalMediaSettings.Default, Store().Load());

        var log = new List<string>();
        Assert.False(Store().Save(new LocalMediaSettings(@"E:\anh", @"E:\video"), log.Add));
        Assert.Equal(broken, File.ReadAllText(FilePath));                          // không đụng tới file
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, "*.tmp"));
        var msg = Assert.Single(log);
        Assert.Contains("Chưa lưu", msg);
        Assert.Contains(FilePath, msg);                                            // nói rõ file nào để người dùng sửa / xoá

        File.WriteAllText(FilePath, """{ "imagesDir": "D:\\a", "khoaLa": 7 }""");   // sửa lại cho hợp lệ
        Assert.True(Store().Save(new LocalMediaSettings(@"E:\anh", @"E:\video"), log.Add));
        Assert.Equal(@"E:\anh", Store().Load().ImagesDir);
        Assert.Equal(7, (int?)JsonNode.Parse(File.ReadAllText(FilePath))!["khoaLa"]);
    }

    [Theory]
    [InlineData("")]                                                               // 0 byte (crash lúc ghi)
    [InlineData("[]")]                                                             // JSON hợp lệ nhưng không phải đối tượng
    public void FileKhongPhaiDoiTuongJson_LuuKhongGhiDe(string content)
    {
        WriteRaw(content);
        Assert.False(Store().Save(new LocalMediaSettings(@"E:\anh", @"E:\video")));
        Assert.Equal(content, File.ReadAllText(FilePath));
    }

    [Fact]
    public async Task Luu_FileBiKhoaTam_ThuLaiRoiGhiGiuKhoaLa_KhoaMaiThiKhongGhi()
    {
        WriteRaw("""{ "imagesDir": "D:\\a", "videosDir": "D:\\b", "khoaLa": 5 }""");

        var holder = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);   // diệt virus / app Upload đang giữ
        var release = Task.Run(async () => { await Task.Delay(30); holder.Dispose(); });
        Assert.True(Store().Save(new LocalMediaSettings(@"E:\anh", @"E:\video")));                // thử lại ngắn rồi đọc được
        await release;
        Assert.Equal(5, (int?)JsonNode.Parse(File.ReadAllText(FilePath))!["khoaLa"]);              // khoá lạ còn nguyên

        var log = new List<string>();
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(Store().Save(new LocalMediaSettings(@"G:\x", @"G:\y"), log.Add));         // khoá hết lần thử → không ghi bản sạch
        Assert.Single(log);
        Assert.Equal(@"E:\anh", Store().Load().ImagesDir);
    }

    [Fact]
    public void KhongCoFile_LuuGhiMoi()
    {
        Assert.False(File.Exists(FilePath));
        Assert.True(Store().Save(new LocalMediaSettings(@"E:\anh", @"E:\video")));
        Assert.Equal(@"E:\video", Store().Load().VideosDir);
    }

    // ── Đọc lỗi ≠ không có file (GĐ8.2) ─────────────────────────────────────────────────────────────────────────────

    private void WriteRaw(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, text);
    }

    [Fact]
    public void FileCoRoiDocLoi_DungCauHinhDocDuocGanNhat_MoiLanDoiTrangThaiBaoMotLan()
    {
        var store = Store();
        var log = new List<string>();
        Assert.True(store.Save(new LocalMediaSettings(@"E:\anh", @"F:\video")));
        Assert.Equal(new LocalMediaSettings(@"E:\anh", @"F:\video"), store.Load(log.Add));
        Assert.Empty(log);

        WriteRaw("{ đang sửa dở");                                               // người dùng / app khác ghi dở: KHÔNG được nhảy về D:\shopee-*
        Assert.Equal(new LocalMediaSettings(@"E:\anh", @"F:\video"), store.Load(log.Add));
        Assert.Equal(new LocalMediaSettings(@"E:\anh", @"F:\video"), store.Load(log.Add));
        var first = Assert.Single(log);                                           // hai lần gọi, một dòng log
        Assert.Contains("không đọc được", first);
        Assert.Contains("gần nhất", first);
        Assert.Contains(@"E:\anh", first);

        WriteRaw("""{ "imagesDir": "G:\\moi", "videosDir": "H:\\moi" }""");
        Assert.Equal(new LocalMediaSettings(@"G:\moi", @"H:\moi"), store.Load(log.Add));
        Assert.Equal(2, log.Count);
        Assert.Contains("đọc lại được", log[1]);

        WriteRaw("");                                                             // hỏng lần nữa = lần chuyển trạng thái mới
        Assert.Equal(new LocalMediaSettings(@"G:\moi", @"H:\moi"), store.Load(log.Add));
        Assert.Equal(3, log.Count);
    }

    [Fact]
    public void ChuaTungDocDuoc_DungMacDinh_BaoMotLan()
    {
        WriteRaw("{ không phải json");
        var log = new List<string>();
        var store = Store();
        Assert.Equal(LocalMediaSettings.Default, store.Load(log.Add));
        Assert.Equal(LocalMediaSettings.Default, store.Load(log.Add));
        var line = Assert.Single(log);
        Assert.Contains("mặc định", line);
    }

    [Fact]
    public void FileBiXoa_VeMacDinh_KhongGiuCauHinhCu_KhongBaoLoi()
    {
        var store = Store();
        var log = new List<string>();
        store.Save(new LocalMediaSettings(@"E:\anh", @"F:\video"));
        Assert.Equal(@"E:\anh", store.Load(log.Add).ImagesDir);
        File.Delete(FilePath);                                                    // không có file = người dùng muốn mặc định, không phải lỗi
        Assert.Equal(LocalMediaSettings.Default, store.Load(log.Add));
        Assert.Empty(log);
    }

    [Fact]
    public async Task FileBiKhoaTam_ThuLaiNganRoiDocDuoc_KhongBaoLoi()
    {
        var store = Store();
        var log = new List<string>();
        store.Save(new LocalMediaSettings(@"E:\anh", @"F:\video"));
        store.Save(new LocalMediaSettings(@"G:\moi", @"H:\moi"));
        var holder = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);   // diệt virus / app Upload đang giữ
        var release = Task.Run(async () => { await Task.Delay(15); holder.Dispose(); });
        var s = new LocalMediaSettingsStore(FilePath).Load(log.Add);              // bản mới chưa từng đọc: nếu không thử lại sẽ rơi về mặc định
        await release;
        Assert.Equal(new LocalMediaSettings(@"G:\moi", @"H:\moi"), s);
        Assert.Empty(log);
    }

    [Fact]
    public void FileBiKhoaMai_DungCauHinhGanNhat()
    {
        var store = Store();
        var log = new List<string>();
        store.Save(new LocalMediaSettings(@"E:\anh", @"F:\video"));
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(new LocalMediaSettings(@"E:\anh", @"F:\video"), store.Load(log.Add));
        Assert.Single(log);
        Assert.Equal(new LocalMediaSettings(@"E:\anh", @"F:\video"), store.Load(log.Add));   // hết khoá: đọc lại bình thường
    }

    [Fact]
    public void Luu_CatKhoangTrang_OTrongThanhMacDinh()
    {
        Assert.True(Store().Save(new LocalMediaSettings("  E:\\anh  ", "")));
        var s = Store().Load();
        Assert.Equal(@"E:\anh", s.ImagesDir);
        Assert.Equal(LocalMediaSettings.DefaultVideosDir, s.VideosDir);
    }

    [Fact]
    public void DuongDanTheoHopDong_ItemIdLamTenThuMucVaFile()
    {
        var s = new LocalMediaSettings(@"D:\shopee-images", @"D:\shopee-videos");
        Assert.Equal(@"D:\shopee-images\24395796182", s.ImageDirOf(24395796182));
        Assert.Equal(@"D:\shopee-videos\24395796182.mp4", s.VideoFileOf(24395796182));
        Assert.Equal(@"D:\shopee-videos\24395796182.json", s.VideoMetaOf(24395796182));
    }

    [Fact]
    public void DuongDanFileCauHinhMacDinh_NamTrongThuMucShared()
    {
        var p = LocalMediaSettingsStore.DefaultPath();
        Assert.Equal("local-media.json", Path.GetFileName(p));
        Assert.Equal("shared", Path.GetFileName(Path.GetDirectoryName(p)));
    }

    [Fact]
    public void NguongODia_5GB_DuoiNguongThiCanhBao()
    {
        Assert.Equal(5L * OneGb, LocalMediaDisk.MinFreeBytes);
        Assert.False(LocalMediaDisk.IsLow(5L * OneGb));        // đúng ngưỡng: còn đủ
        Assert.True(LocalMediaDisk.IsLow(5L * OneGb - 1));
        Assert.False(LocalMediaDisk.IsLow(null));              // không đo được → không chặn
        Assert.Null(LocalMediaDisk.LowMessage(@"D:\x", 50 * OneGb));
        var msg = LocalMediaDisk.LowMessage(@"D:\shopee-images", OneGb)!;
        Assert.Contains("D:\\shopee-images", msg);
        Assert.Contains("1,0 GB", msg);
        Assert.Contains("vẫn cào JSON", msg);
        Assert.Equal("850 MB", LocalMediaDisk.Format(850L * 1024 * 1024));
    }

    [Fact]
    public void SystemDiskSpace_DoDuocODiaThat_VaKhongDoDuocDuongDanMang()
    {
        Assert.True(SystemDiskSpace.Instance.FreeBytes(_dir) > 0);
        Assert.True(SystemDiskSpace.Instance.FreeBytes(Path.Combine(_dir, "chua", "co", "thu-muc")) > 0);   // thư mục chưa có: đo ổ chứa nó
        Assert.Null(SystemDiskSpace.Instance.FreeBytes(@"\\may-khac\chia-se\anh"));
    }
}
