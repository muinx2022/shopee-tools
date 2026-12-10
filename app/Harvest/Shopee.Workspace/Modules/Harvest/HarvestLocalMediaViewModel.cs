using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Harvest;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.Modules.Harvest;

/// <summary>
/// Nhóm "Lưu ảnh &amp; video trên máy" của màn Cài đặt Harvest (GĐ8): hai thư mục lưu ảnh gốc / video của SP đã cào, ghi vào
/// <c>%AppData%\ShopeeBackend\Workspace\shared\local-media.json</c> (app Upload đọc cùng file), dung lượng ổ còn trống và cảnh báo khi
/// dưới ngưỡng <see cref="LocalMediaDisk.MinFreeBytes"/> (lúc đó Harvest ngừng tải ảnh / video, vẫn cào JSON). Không phụ thuộc WPF:
/// hộp chọn thư mục / mở thư mục / đo ổ truyền vào để test.
/// </summary>
public sealed partial class HarvestLocalMediaViewModel : ObservableObject
{
    private readonly LocalMediaSettingsStore _store;
    private readonly IDiskSpace _disk;
    private readonly IFilePickerService? _picker;
    private readonly Action<string> _openFolder;
    private readonly long _minFree;

    public HarvestLocalMediaViewModel(LocalMediaSettingsStore? store = null, IDiskSpace? disk = null, IFilePickerService? picker = null,
        Action<string>? openFolder = null, long minFreeBytes = LocalMediaDisk.MinFreeBytes)
    {
        _store = store ?? LocalMediaSettingsStore.Shared;
        _disk = disk ?? SystemDiskSpace.Instance;
        _picker = picker;
        _openFolder = openFolder ?? ShellOpener.OpenFolder;
        _minFree = minFreeBytes;
        var s = _store.Load();
        _imagesDir = s.ImagesDir;
        _videosDir = s.VideosDir;
        RefreshDisk();
    }

    public string ConfigPath => _store.FilePath;

    public string Hint =>
        "Ảnh gốc và video của SP nằm trên ổ máy này, KHÔNG đẩy lên Hub. Ảnh: <thư mục ảnh>\\<itemId>\\p01…, v1-01…, manifest.json. "
        + "Video: <thư mục video>\\<itemId>.mp4 + <itemId>.json; SP không có video (hoặc video bỏ hẳn) thì có <itemId>.none.json thay cho cặp đó. "
        + "App Upload (cập nhật SP) phải chạy trên máy này hoặc đọc được hai thư mục.";

    [ObservableProperty] private string _imagesDir;
    [ObservableProperty] private string _videosDir;
    /// <summary>"Còn trống 123,4 GB (ổ D:\)" hoặc lý do không đo được.</summary>
    [ObservableProperty] private string _imagesFree = "";
    [ObservableProperty] private string _videosFree = "";
    /// <summary>Dòng đỏ khi ổ dưới ngưỡng; rỗng = đủ chỗ.</summary>
    [ObservableProperty] private string _warning = "";
    [ObservableProperty] private string _status = "";

    public string ThresholdText => $"Ngưỡng cảnh báo: còn dưới {LocalMediaDisk.Format(_minFree)} thì ngừng tải ảnh / video (vẫn cào JSON).";

    /// <summary>Đo lại ổ của hai thư mục ĐANG HIỆN trong ô (chưa cần Lưu).</summary>
    [RelayCommand]
    public void RefreshDisk()
    {
        var img = _disk.FreeBytes(ImagesDir);
        var vid = _disk.FreeBytes(VideosDir);
        ImagesFree = FreeText(ImagesDir, img);
        VideosFree = FreeText(VideosDir, vid);
        var warns = new List<string>();
        if (LocalMediaDisk.LowMessage(ImagesDir, img, _minFree) is { } a) warns.Add(a);
        if (LocalMediaDisk.LowMessage(VideosDir, vid, _minFree) is { } b && !(warns.Count > 0 && SameDrive(ImagesDir, VideosDir))) warns.Add(b);
        Warning = string.Join("\n", warns);
    }

    private static string FreeText(string dir, long? free)
    {
        if (free is null) return "Không đo được dung lượng ổ (đường dẫn mạng hoặc lỗi đọc).";
        string root;
        try { root = Path.GetPathRoot(Path.GetFullPath(dir)) ?? ""; } catch { root = ""; }
        return free.Value == 0 ? $"Ổ {root} không sẵn sàng." : $"Còn trống {LocalMediaDisk.Format(free.Value)} (ổ {root})";
    }

    private static bool SameDrive(string a, string b)
    {
        try { return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>Ghi hai thư mục đang hiện trong ô. Ô trống / không phải đường dẫn đầy đủ → dùng mặc định của ô đó (báo rõ).</summary>
    [RelayCommand]
    public void Save()
    {
        var typed = new LocalMediaSettings(ImagesDir, VideosDir);
        if (!_store.Save(typed, m => Status = m))
        {
            if (string.IsNullOrEmpty(Status)) Status = "Không ghi được local-media.json.";
            return;
        }
        var saved = _store.Load();
        var changed = !string.Equals(saved.ImagesDir, ImagesDir?.Trim(), StringComparison.Ordinal)
                      || !string.Equals(saved.VideosDir, VideosDir?.Trim(), StringComparison.Ordinal);
        ImagesDir = saved.ImagesDir;
        VideosDir = saved.VideosDir;
        Status = changed
            ? "Đã lưu — ô trống hoặc không phải đường dẫn đầy đủ (vd D:\\shopee-images) thì dùng mặc định."
            : "Đã lưu. Lượt chạy kế tiếp dùng thư mục mới (SP đã tải ở thư mục cũ không tự chuyển sang).";
        RefreshDisk();
    }

    [RelayCommand]
    private async Task PickImagesAsync()
    {
        if (await (_picker ?? FilePicker.Service).PickFolderAsync("Chọn thư mục lưu ảnh gốc").ConfigureAwait(true) is { Length: > 0 } dir)
        {
            ImagesDir = dir;
            Save();
        }
    }

    [RelayCommand]
    private async Task PickVideosAsync()
    {
        if (await (_picker ?? FilePicker.Service).PickFolderAsync("Chọn thư mục lưu video").ConfigureAwait(true) is { Length: > 0 } dir)
        {
            VideosDir = dir;
            Save();
        }
    }

    [RelayCommand] private void OpenImages() => Open(ImagesDir);
    [RelayCommand] private void OpenVideos() => Open(VideosDir);

    private void Open(string dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            Directory.CreateDirectory(dir);
            _openFolder(dir);
        }
        catch (Exception ex)
        {
            Status = $"Không mở được thư mục: {ex.Message}";
        }
    }
}
