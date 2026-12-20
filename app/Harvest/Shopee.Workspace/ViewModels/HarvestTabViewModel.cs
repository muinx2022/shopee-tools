using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Shopee.Workspace.ViewModels;

/// <summary>
/// ViewModel của TAB "Harvest" trong Suite: vỏ bao quanh <see cref="HarvestMainViewModel"/>. Có vỏ riêng vì module có thể KHÔNG chạy được
/// (app Harvest cũ <c>ShopeeHarvest.exe</c> đang giữ mutex dữ liệu → <see cref="BlockedMessage"/> + nút "Thử lại") và vì các thông báo cấp module
/// (Hub cũ khác Hub của app, cập nhật đang hoãn) không thuộc màn con. Dựng MỘT lần, sống suốt đời app.
/// </summary>
public sealed partial class HarvestTabViewModel : ObservableObject
{
    private readonly Action _retry;

    public HarvestTabViewModel(Action retry) => _retry = retry;

    /// <summary>Màn Harvest thật. null cho tới khi module khởi động xong, hoặc khi bị chặn (<see cref="BlockedMessage"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMain))]
    private HarvestMainViewModel? _main;

    /// <summary>Khác null = module KHÔNG chạy (ví dụ app Harvest cũ đang mở). Hiện câu này + nút "Thử lại" thay cho màn.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlocked))]
    private string? _blockedMessage;

    /// <summary>Một dòng báo Hub cũ (<c>harvest\hub-client.json</c>) khác Hub của app; rỗng = không có.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice), nameof(NoticeText))]
    private string? _hubNotice;

    /// <summary>Lỗi lúc khởi động một phần (vd không mở được kho lưu <c>harvest-outbox.db</c>); rỗng = ổn.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice), nameof(NoticeText))]
    private string? _startupNotice;

    /// <summary>Một dòng báo cập nhật app (Hub đẩy) đang HOÃN vì Harvest đang lấy dữ liệu; rỗng = không.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FooterText), nameof(HasFooter))]
    private string? _updateNotice;

    /// <summary>Harvest đang chạy lượt lấy dữ liệu (cho thanh trạng thái của Suite — thấy được cả khi đang ở tab khác).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FooterText), nameof(HasFooter))]
    private bool _isRunning;

    /// <summary>Đang khởi động nền (quét Brave mồ côi, dò cổng, mở kho lưu, nạp kho tài khoản) — màn chưa dựng; tab hiện "Đang khởi động…".</summary>
    [ObservableProperty]
    private bool _isStarting;

    public bool HasMain => Main is not null;

    public bool IsBlocked => !string.IsNullOrEmpty(BlockedMessage);

    public bool HasNotice => !string.IsNullOrEmpty(HubNotice) || !string.IsNullOrEmpty(StartupNotice);

    public string NoticeText => string.Join("  ·  ", new[] { StartupNotice, HubNotice }.Where(x => !string.IsNullOrEmpty(x)));

    /// <summary>Đoạn ngắn cho THANH TRẠNG THÁI của Suite: đang lấy dữ liệu / cập nhật đang hoãn.</summary>
    public string FooterText => string.Join("  ·  ", new[]
    {
        IsRunning ? "Scrape Data: đang lấy dữ liệu" : null,
        string.IsNullOrEmpty(UpdateNotice) ? null : "Cập nhật chờ: " + UpdateNotice,
    }.Where(s => s is not null));

    public bool HasFooter => IsRunning || !string.IsNullOrEmpty(UpdateNotice);

    [RelayCommand]
    private void Retry() => _retry();
}
