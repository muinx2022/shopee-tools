using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Workspace.Modules.Accounts;
using Shopee.Workspace.Modules.Harvest;
using Shopee.Workspace.Modules.Scrape;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.ViewModels;

/// <summary>Một mục điều hướng trong tab Harvest (Lấy dữ liệu | Tài khoản &amp; Proxy | Cài đặt).</summary>
public sealed partial class HarvestNavItem : ObservableObject
{
    public HarvestNavItem(string title, object screen, string? toolTip = null)
    {
        Title = title;
        Screen = screen;
        ToolTip = toolTip;
    }

    public string Title { get; }
    public object Screen { get; }
    public string? ToolTip { get; }

    [ObservableProperty] private bool _isActive;
}

/// <summary>
/// Nội dung của tab Harvest (thay <c>ShellViewModel</c> của exe cũ — không còn ribbon / cửa sổ riêng): giữ MỘT bộ ViewModel suốt đời app
/// (chuyển tab của Suite KHÔNG dừng việc), thanh điều hướng 3 mục, nút Dừng jobs, dòng trạng thái job.
/// </summary>
public sealed partial class HarvestMainViewModel : ObservableObject
{
    public ScrapeViewModel Scrape { get; }
    public AccountsViewModel Accounts { get; }
    public HarvestViewModel Harvest { get; }
    public HarvestSettingsViewModel Settings { get; }
    public WorkspaceStatusViewModel Status { get; }

    public ObservableCollection<HarvestNavItem> Pages { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentScreen))]
    private HarvestNavItem? _selectedPage;

    /// <summary>ViewModel màn đang hiển thị (DataTemplate ở HarvestTabView chọn view theo kiểu).</summary>
    public object? CurrentScreen => SelectedPage?.Screen;

    [ObservableProperty] private string _jobStatusText = "Rảnh — không có job";

    public HarvestMainViewModel(string? hubMismatchNotice = null, Action? openAppSettings = null, Action? openProxySettings = null)
    {
        Scrape = new ScrapeViewModel();
        Accounts = new AccountsViewModel(openProxySettings);
        Status = new WorkspaceStatusViewModel();
        Harvest = new HarvestViewModel(Scrape);
        Settings = new HarvestSettingsViewModel(new HarvestHubViewModel(mismatchNotice: hubMismatchNotice) { OpenAppSettings = openAppSettings });
        Settings.General.OpenProxySettings = openProxySettings;
        Harvest.OpenHubSettings = openAppSettings;

        Pages.Add(new HarvestNavItem("Lấy dữ liệu", Harvest, "Chọn file Excel danh sách link · lấy dữ liệu SP Shopee · lưu lên Hub"));
        Pages.Add(new HarvestNavItem("Tài khoản & Proxy", Accounts, "Kho tài khoản Shopee · proxy · trạng thái"));
        Pages.Add(new HarvestNavItem("Cài đặt", Settings, "Kết nối Hub · Hiệu năng · Kho tài khoản & Proxy · Extension"));
        Select(Pages[0]);

        Scrape.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ScrapeViewModel.IsBusy)) UiThread.Post(RefreshJobStatus);
        };
        RefreshJobStatus();
    }

    /// <summary>Đang chạy lượt lấy dữ liệu (đọc từ UI thread).</summary>
    public bool IsBusy => Scrape.IsBusy;

    [RelayCommand]
    private void SelectPage(HarvestNavItem? item)
    {
        if (item is not null) Select(item);
    }

    private void Select(HarvestNavItem item)
    {
        foreach (var p in Pages) p.IsActive = ReferenceEquals(p, item);
        SelectedPage = item;
    }

    /// <summary>Dừng lượt đang chạy (nút "Dừng jobs").</summary>
    [RelayCommand]
    private void StopJobs()
    {
        if (Scrape.IsBusy && Scrape.StopCommand.CanExecute(null))
            Scrape.StopCommand.Execute(null);
    }

    private void RefreshJobStatus() =>
        JobStatusText = Scrape.IsBusy ? "Đang chạy — 1 job" : "Rảnh — không có job";
}
