using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Core.Infrastructure;
using Shopee.Workspace.Infrastructure;
using Shopee.Workspace.Modules.Accounts;
using Shopee.Workspace.Modules.Harvest;
using Shopee.Workspace.Modules.Scrape;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.ViewModels;

/// <summary>
/// ViewModel gốc của shell app Shopee Harvest: 3 tab Lấy dữ liệu | Tài khoản &amp; Proxy | Cài đặt.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly ScrapeViewModel _scrape;
    private readonly AccountsViewModel _accounts;
    private readonly HarvestViewModel _harvest;

    public string WindowTitle => WorkspaceAppConfig.WindowTitle;
    public string WindowIcon => WorkspaceAppConfig.WindowIcon;
    /// <summary>Màn chính của app Harvest.</summary>
    public HarvestViewModel Harvest => _harvest;
    /// <summary>Nhóm Kết nối Hub trong màn Cài đặt.</summary>
    public HarvestHubViewModel? HarvestHub { get; private set; }
    /// <summary>Màn Cài đặt riêng của app Harvest.</summary>
    public HarvestSettingsViewModel? HarvestSettings { get; private set; }

    public ObservableCollection<RibbonTab> Tabs { get; } = new();

    public string TabShortcutHint => Tabs.Count <= 1
        ? "Ctrl + 1 để chuyển tab"
        : $"Ctrl + 1–{Tabs.Count} để chuyển tab";

    [ObservableProperty] private RibbonTab? _selectedTab;

    private readonly Dictionary<RibbonTab, object> _screenByTab = new();

    private RibbonTab? _workspaceTab;
    private RibbonScreenItem? _workspaceHomeScreen;

    public object? CurrentScreen =>
        SelectedTab is not null && _screenByTab.TryGetValue(SelectedTab, out var vm) ? vm : null;

    partial void OnSelectedTabChanged(RibbonTab? value)
    {
        OnPropertyChanged(nameof(CurrentScreen));
        WorkspaceStatus?.Refresh();
    }

    public bool ShowShopeeStatus => false;
    public bool ShowWorkspaceStatus => true;
    public bool ShowStatusSeparator => false;
    public bool ShowOrdersBrowserStatus => false;
    public object? ShopeeStatusVm => null;

    public WorkspaceStatusViewModel? WorkspaceStatus { get; }

    public string AppVersionText => $"v{AppInfo.Version}";

    [ObservableProperty] private string _jobStatusText = "Rảnh — không có job";

    public string ZoomText => $"Thu phóng {UiZoom.PercentText}";
    public bool ShowZoom => Math.Abs(UiZoom.Current - 1.0) > 1e-6;

    public ShellViewModel()
    {
        _scrape = new ScrapeViewModel();
        _accounts = new AccountsViewModel();
        WorkspaceStatus = new WorkspaceStatusViewModel();
        _harvest = new HarvestViewModel(_scrape);
        BuildHarvestShell(_harvest);
    }

    /// <summary>3 tab — Lấy dữ liệu (chọn file Excel, sheet, chạy) | Tài khoản &amp; Proxy (kho tk Shopee mở trang) | Cài đặt.</summary>
    private void BuildHarvestShell(HarvestViewModel harvest)
    {
        var harvestScreen = new RibbonScreenItem("Lấy dữ liệu", AppIcons.CloudDownload, harvest,
            toolTip: "Chọn file Excel danh sách link · lấy dữ liệu SP Shopee · lưu lên Hub");
        var harvestTab = new RibbonTab("Lấy dữ liệu", new List<RibbonGroup>
        {
            new RibbonGroup("Màn hình", new object[] { harvestScreen }),
            new RibbonGroup("Hành động", new object[]
            {
                new RibbonActionItem("Dừng jobs", "IconStop", StopWorkspaceJobsCommand, "Dừng lượt lấy dữ liệu đang chạy"),
            }),
        });
        _workspaceTab = harvestTab;
        _workspaceHomeScreen = harvestScreen;

        var accScreen = new RibbonScreenItem("Tài khoản & Proxy", AppIcons.People, _accounts,
            toolTip: "Kho tài khoản Shopee · proxy · trạng thái");
        var accountsTab = new RibbonTab("Tài khoản & Proxy", new List<RibbonGroup>
        {
            new RibbonGroup("Màn hình", new object[] { accScreen }),
        });

        // MỘT màn Cài đặt: Kết nối Hub (đầu) · Hiệu năng · Thu phóng · Kho tài khoản & Proxy · Extension.
        HarvestSettings = new HarvestSettingsViewModel();
        HarvestHub = HarvestSettings.Hub;
        var setScreen = new RibbonScreenItem("Cài đặt", AppIcons.Settings, HarvestSettings,
            toolTip: "Kết nối Hub · Hiệu năng · Thu phóng · Kho tài khoản & Proxy · Extension");
        var settingsTab = new RibbonTab("Cài đặt", new List<RibbonGroup>
        {
            new RibbonGroup("Màn hình", new object[] { setScreen }),
        });

        Tabs.Add(harvestTab);
        Tabs.Add(accountsTab);
        Tabs.Add(settingsTab);
        WireScreens();
        SelectedTab = harvestTab;

        // Màn Lấy dữ liệu báo trạng thái Hub + nút đi tới Kết nối Hub; lưu Hub xong thì cập nhật ngay.
        harvest.OpenHubSettings = () =>
        {
            SelectedTab = settingsTab;
            ActivateScreen(setScreen);   // nhóm Kết nối Hub ở đầu màn Cài đặt
        };
        HarvestHub.Saved += harvest.OnHubSaved;

        _scrape.PropertyChanged += OnJobStateChanged;
        RefreshJobStatus();
        WireZoom();
    }

    private void WireScreens()
    {
        // Gán lệnh điều hướng cho mọi RibbonScreenItem
        foreach (var tab in Tabs)
            foreach (var scr in tab.Groups.SelectMany(g => g.Items).OfType<RibbonScreenItem>())
            {
                scr.OwnerTab = tab;
                var s = scr;
                s.ActivateCommand = new RelayCommand(() => ActivateScreen(s));
            }

        // Mặc định: mỗi tab mở màn đầu tiên
        foreach (var tab in Tabs)
        {
            var first = tab.Groups.SelectMany(g => g.Items).OfType<RibbonScreenItem>().FirstOrDefault();
            if (first is not null) { _screenByTab[tab] = first.ScreenVm; first.IsActive = true; }
        }
    }

    private void WireZoom()
    {
        // Zoom text
        UiZoom.Changed += () =>
        {
            OnPropertyChanged(nameof(ZoomText));
            OnPropertyChanged(nameof(ShowZoom));
        };
    }

    private void ActivateScreen(RibbonScreenItem item)
    {
        var tab = item.OwnerTab;
        if (tab is null) return;
        _screenByTab[tab] = item.ScreenVm;
        foreach (var s in tab.Groups.SelectMany(g => g.Items).OfType<RibbonScreenItem>())
            s.IsActive = ReferenceEquals(s, item);
        if (ReferenceEquals(tab, SelectedTab)) OnPropertyChanged(nameof(CurrentScreen));
    }

    private void OnJobStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScrapeViewModel.IsBusy))
            UiThread.Post(RefreshJobStatus);
    }

    private void RefreshJobStatus()
    {
        SetJobStatus(_scrape.IsBusy ? 1 : 0);
    }

    private void SetJobStatus(int n)
    {
        JobStatusText = n > 0 ? $"Đang chạy — {n} job" : "Rảnh — không có job";
    }

    [RelayCommand]
    private void SelectTabAt(string? index)
    {
        if (!int.TryParse(index, out var i) || i < 0 || i >= Tabs.Count) return;
        SelectedTab = Tabs[i];
    }

    [RelayCommand]
    private void StopWorkspaceJobs()
    {
        if (_scrape.IsBusy && _scrape.StopCommand.CanExecute(null))
            _scrape.StopCommand.Execute(null);
    }

    /// <summary>Cửa sổ được kích hoạt lại: nạp lại kho tk Shopee (app khác có thể vừa sửa) khi không chạy.</summary>
    public void OnWindowActivated()
    {
        _accounts.ReloadFromDbIfIdle(_scrape.IsBusy);
    }

    [RelayCommand]
    private void GoHome()
    {
        if (_workspaceTab is null) return;
        SelectedTab = _workspaceTab;
        if (_workspaceHomeScreen is not null) ActivateScreen(_workspaceHomeScreen);
    }
}
