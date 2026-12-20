using CommunityToolkit.Mvvm.ComponentModel;
using Shopee.Core.MassUpload.Video;

namespace Shopee.Upload;

/// <summary>GĐ11a — dòng trạng thái máy chủ video cục bộ (extension "Shopee Seller Sync" lấy video qua đó) ở màn "Đồng bộ Shopee".</summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private string _videoServerText = "Phục vụ video cho extension: chưa khởi động.";
    private bool _videoServerFailed;

    /// <summary>App báo kết quả mở máy chủ (gọi trên luồng UI).</summary>
    public void SetVideoServerStatus(VideoServerStatus status)
    {
        VideoServerText = status.Text;
        _videoServerFailed = !status.IsRunning;
        CapNhatChanGanVideo();
    }
}
