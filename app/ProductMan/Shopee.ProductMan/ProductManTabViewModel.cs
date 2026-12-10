using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Shopee.Upload;

/// <summary>
/// ViewModel của TAB "Product Man" trong Suite: vỏ bao quanh <see cref="MainViewModel"/>. Có vỏ riêng vì module có thể KHÔNG chạy được
/// (app cũ ShopeeUpload.exe đang giữ mutex dữ liệu → <see cref="BlockedMessage"/> + nút "Thử lại"), và vì các thông báo cấp module
/// (Hub cũ khác Hub của app, cổng video bị chiếm) không thuộc <see cref="MainViewModel"/>. Dựng MỘT lần, sống suốt đời app.
/// </summary>
public sealed partial class ProductManTabViewModel : ObservableObject
{
    private readonly Action _retry;
    private readonly Action _retryVideo;

    public ProductManTabViewModel(Action retry, Action retryVideo)
    {
        _retry = retry;
        _retryVideo = retryVideo;
    }

    /// <summary>Màn Product Man thật. null cho tới khi module khởi động xong, hoặc khi bị chặn (<see cref="BlockedMessage"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMain))]
    private MainViewModel? _main;

    /// <summary>Khác null = module KHÔNG chạy (ví dụ app cũ đang mở). Hiện câu này + nút "Thử lại" thay cho màn.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlocked))]
    private string? _blockedMessage;

    /// <summary>Một dòng báo Hub cũ (<c>harvest\hub-client.json</c>) khác Hub của app; rỗng = không có.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice), nameof(NoticeText))]
    private string? _hubNotice;

    /// <summary>Một dòng báo máy chủ video không chạy (cổng bị chiếm, chưa cấu hình Hub…); rỗng = ổn.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice), nameof(NoticeText), nameof(HasVideoNotice))]
    private string? _videoNotice;

    public bool HasMain => Main is not null;

    public bool IsBlocked => !string.IsNullOrEmpty(BlockedMessage);

    public bool HasVideoNotice => !string.IsNullOrEmpty(VideoNotice);

    public bool HasNotice => !string.IsNullOrEmpty(HubNotice) || !string.IsNullOrEmpty(VideoNotice);

    public string NoticeText => string.Join("  ·  ", new[] { HubNotice, VideoNotice }.Where(s => !string.IsNullOrEmpty(s)));

    [RelayCommand]
    private void Retry() => _retry();

    [RelayCommand]
    private void RetryVideo() => _retryVideo();
}
