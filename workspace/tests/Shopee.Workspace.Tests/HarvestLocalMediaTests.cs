using Shopee.Core.Harvest;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Modules.Harvest;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.Tests;

/// <summary>GĐ8 — màn Cài đặt Harvest "Lưu ảnh &amp; video trên máy" (thư mục, dung lượng ổ, cảnh báo ngưỡng) và việc gắn dịch vụ ảnh / video
/// vào <see cref="HarvestRuntime"/> (hàng đợi bền cạnh outbox, dòng ảnh / video ở bảng tổng kết).</summary>
public sealed class HarvestLocalMediaTests : IDisposable
{
    private const long Gb = 1024L * 1024 * 1024;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harvest-media-ui-" + Guid.NewGuid().ToString("N"));

    public HarvestLocalMediaTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeDisk : IDiskSpace
    {
        public Dictionary<string, long?> FreeByRoot { get; } = new(StringComparer.OrdinalIgnoreCase);
        public long? Default = 100 * Gb;
        public long? FreeBytes(string path) =>
            FreeByRoot.TryGetValue(Path.GetPathRoot(Path.GetFullPath(path)) ?? "", out var v) ? v : Default;
    }

    private sealed class FakePicker : IFilePickerService
    {
        public Queue<string?> Folders { get; } = new();
        public List<string> Titles { get; } = [];
        public Task<string?> PickFolderAsync(string title) { Titles.Add(title); return Task.FromResult(Folders.Count > 0 ? Folders.Dequeue() : null); }
        public Task<string?> OpenFileAsync(string title, string filter) => Task.FromResult<string?>(null);
        public Task<string[]> OpenFilesAsync(string title, string filter) => Task.FromResult(Array.Empty<string>());
        public Task<string?> SaveFileAsync(string title, string filter, string? defaultFileName = null, bool overwritePrompt = true) => Task.FromResult<string?>(null);
    }

    private LocalMediaSettingsStore Store() => new(Path.Combine(_dir, "shared", "local-media.json"));

    private (HarvestLocalMediaViewModel Vm, FakeDisk Disk, FakePicker Picker, List<string> Opened) NewVm(Action<LocalMediaSettingsStore>? seed = null)
    {
        var store = Store();
        seed?.Invoke(store);
        var disk = new FakeDisk();
        var picker = new FakePicker();
        var opened = new List<string>();
        return (new HarvestLocalMediaViewModel(store, disk, picker, opened.Add), disk, picker, opened);
    }

    [Fact]
    public void MoMan_HienThuMucDaLuu_HoacMacDinh_VaDungLuongOConTrong()
    {
        var (vm, _, _, _) = NewVm();
        Assert.Equal(@"D:\shopee-images", vm.ImagesDir);
        Assert.Equal(@"D:\shopee-videos", vm.VideosDir);
        Assert.Contains("Còn trống 100,0 GB", vm.ImagesFree);
        Assert.Equal("", vm.Warning);
        Assert.Contains("5,0 GB", vm.ThresholdText);
        Assert.EndsWith("local-media.json", vm.ConfigPath);

        var (saved, _, _, _) = NewVm(s => s.Save(new LocalMediaSettings(@"E:\a", @"F:\v")));
        Assert.Equal((@"E:\a", @"F:\v"), (saved.ImagesDir, saved.VideosDir));
    }

    [Fact]
    public void Luu_GhiVaoFileChung_ApUploadDocDuocNgay()
    {
        var (vm, _, _, _) = NewVm();
        vm.ImagesDir = @"E:\anh-moi";
        vm.VideosDir = @"E:\video-moi";
        vm.Save();
        var other = Store().Load();                                        // bản đọc độc lập (như app Upload)
        Assert.Equal((@"E:\anh-moi", @"E:\video-moi"), (other.ImagesDir, other.VideosDir));
        Assert.StartsWith("Đã lưu.", vm.Status);
    }

    [Fact]
    public void Luu_OTrongHoacDuongDanTuongDoi_DungMacDinh_BaoRo()
    {
        var (vm, _, _, _) = NewVm();
        vm.ImagesDir = "anh\\tuong-doi";
        vm.VideosDir = "   ";
        vm.Save();
        Assert.Equal(LocalMediaSettings.DefaultImagesDir, vm.ImagesDir);
        Assert.Equal(LocalMediaSettings.DefaultVideosDir, vm.VideosDir);
        Assert.Contains("dùng mặc định", vm.Status);
    }

    [Fact]
    public async Task NutChon_ChonThuMuc_LuuNgay_HuyHopThoaThiGiuNguyen()
    {
        var (vm, _, picker, _) = NewVm();
        picker.Folders.Enqueue(@"G:\kho-anh");
        picker.Folders.Enqueue(null);                                      // người dùng huỷ hộp chọn video
        await vm.PickImagesCommand.ExecuteAsync(null);
        await vm.PickVideosCommand.ExecuteAsync(null);
        Assert.Equal(@"G:\kho-anh", vm.ImagesDir);
        Assert.Equal(LocalMediaSettings.DefaultVideosDir, vm.VideosDir);
        Assert.Equal(@"G:\kho-anh", Store().Load().ImagesDir);             // ghi ngay, không cần bấm Lưu
        Assert.Equal(["Chọn thư mục lưu ảnh gốc", "Chọn thư mục lưu video"], picker.Titles);
    }

    [Fact]
    public void NutMo_TaoThuMucNeuChuaCo_RoiMo()
    {
        var target = Path.Combine(_dir, "anh", "chua-co");
        var (vm, _, _, opened) = NewVm();
        vm.ImagesDir = target;
        vm.OpenImagesCommand.Execute(null);
        Assert.Equal([target], opened);
        Assert.True(Directory.Exists(target));
        vm.VideosDir = _dir;
        vm.OpenVideosCommand.Execute(null);
        Assert.Equal([target, _dir], opened);
    }

    [Fact]
    public void CanhBao_ODuoiNguong_HienDongDo_DuNguongThiTat_MoiODuocDoRieng()
    {
        var (vm, disk, _, _) = NewVm(s => s.Save(new LocalMediaSettings(@"E:\anh", @"F:\video")));
        disk.FreeByRoot[@"E:\"] = 2 * Gb;
        disk.FreeByRoot[@"F:\"] = 80 * Gb;
        vm.RefreshDisk();
        Assert.Contains("Còn trống 2,0 GB (ổ E:\\)", vm.ImagesFree);
        Assert.Contains("Còn trống 80,0 GB", vm.VideosFree);
        Assert.Contains(@"E:\anh", vm.Warning);
        Assert.Contains("dưới 5,0 GB", vm.Warning);
        Assert.DoesNotContain(@"F:\video", vm.Warning);

        disk.FreeByRoot[@"E:\"] = 5 * Gb;                                  // đúng ngưỡng: đủ
        vm.RefreshDisk();
        Assert.Equal("", vm.Warning);

        disk.FreeByRoot[@"E:\"] = 1 * Gb;
        disk.FreeByRoot[@"F:\"] = 1 * Gb;
        vm.RefreshDisk();
        Assert.Contains(@"E:\anh", vm.Warning);
        Assert.Contains(@"F:\video", vm.Warning);
    }

    [Fact]
    public void CanhBao_HaiThuMucCungOD_ChiMotDong()
    {
        var (vm, disk, _, _) = NewVm(s => s.Save(new LocalMediaSettings(@"E:\anh", @"E:\video")));
        disk.FreeByRoot[@"E:\"] = 1 * Gb;
        vm.RefreshDisk();
        Assert.Single(vm.Warning.Split('\n'));
    }

    [Fact]
    public void KhongDoDuocO_HoacOKhongSanSang_NoiRo()
    {
        var (vm, disk, _, _) = NewVm(s => s.Save(new LocalMediaSettings(@"E:\anh", @"F:\video")));
        disk.FreeByRoot[@"E:\"] = null;
        disk.FreeByRoot[@"F:\"] = 0;
        vm.RefreshDisk();
        Assert.Contains("Không đo được", vm.ImagesFree);
        Assert.Contains("không sẵn sàng", vm.VideosFree);
        Assert.Contains(@"F:\video", vm.Warning);                         // ổ không sẵn sàng (0 byte) cũng cảnh báo
        Assert.DoesNotContain(@"E:\anh", vm.Warning);                     // không đo được → không chặn / không cảnh báo
    }

    private static string SourceFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
            candidate = Path.Combine(dir.FullName, "workspace", relative);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(relative);
    }

    [Fact]
    public void ManCaiDat_CoNhomLuuAnhVideoTrenMay_NamSauKetNoiHub_DuLieuBinding()
    {
        Assert.NotNull(typeof(HarvestSettingsViewModel).GetProperty(nameof(HarvestSettingsViewModel.LocalMedia)));
        var xaml = File.ReadAllText(SourceFile(Path.Combine("src", "Shopee.Workspace", "Modules", "Harvest", "HarvestSettingsView.xaml")));
        var hub = xaml.IndexOf("x:Name=\"HubGroup\"", StringComparison.Ordinal);
        var media = xaml.IndexOf("Lưu ảnh &amp; video trên máy", StringComparison.Ordinal);
        var perf = xaml.IndexOf("Text=\"Hiệu năng\"", StringComparison.Ordinal);
        Assert.True(hub >= 0 && media > hub && perf > media, $"thứ tự nhóm: hub={hub} media={media} perf={perf}");
        foreach (var binding in new[] { "ImagesDir", "VideosDir", "PickImagesCommand", "PickVideosCommand", "OpenImagesCommand", "OpenVideosCommand", "SaveCommand", "Warning" })
            Assert.Contains("{Binding " + binding, xaml);
    }

    [Fact]
    public void ManLayDuLieu_HienDongAnhVideoTrenMay_KhongConChuKhoAnhHub()
    {
        var xaml = File.ReadAllText(SourceFile(Path.Combine("src", "Shopee.Workspace", "Modules", "Harvest", "HarvestView.xaml")));
        Assert.Contains("{Binding MediaLine}", xaml);
        Assert.Contains("{Binding MediaLowDisk}", xaml);
        foreach (var gone in new[] { "SourcePushed", "SourceMissing", "SourceHubFull", "kho ảnh gốc Hub", "Hub hết chỗ" })
            Assert.DoesNotContain(gone, xaml);
    }

    // ── HarvestRuntime ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Runtime_CoDichVuMedia_HangDoiBenCanhOutbox_DongTongKetCoDongAnhVideo()
    {
        var rt = new HarvestRuntime(Path.Combine(_dir, "outbox.db"), () => null);
        var changed = 0;
        rt.StatsChanged += () => Interlocked.Increment(ref changed);
        Assert.NotNull(rt.Media);

        // SP có ảnh mã đủ luật → xếp việc, hàng đợi ghi bền CẠNH outbox (không phải thư mục dữ liệu thật của app).
        Assert.True(rt.Media.Enqueue(
            "{\"error\":null,\"data\":{\"item\":{\"item_id\":424242,\"shop_id\":7,\"title\":\"SP\"},\"product_images\":{\"images\":[\"vn-11134207-img0001\"],\"video\":null}}}"));
        Assert.True(File.Exists(Path.Combine(_dir, "media-queue.json")));
        Assert.True(changed >= 1);

        var line = await rt.HubStatusLineAsync(CancellationToken.None);
        var parts = line!.Split('\n');
        Assert.StartsWith("Hub: đã nhận 0", parts[0]);
        Assert.StartsWith("Ảnh trên máy: đã lưu 0 SP (0 ảnh) · chờ 1 SP · video: đã lưu 0", parts[1]);
        await rt.ShutdownAsync(TimeSpan.FromSeconds(1));
    }
}
