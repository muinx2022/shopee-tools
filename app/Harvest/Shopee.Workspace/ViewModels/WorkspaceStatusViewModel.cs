using CommunityToolkit.Mvvm.ComponentModel;
using Shopee.Core.Accounts;
using Shopee.Core.Proxy;
using Shopee.Workspace.Services;

namespace Shopee.Workspace.ViewModels;

/// <summary>
/// ViewModel đoạn trạng thái ở footer cấp shell: counter chỉ ĐỌC-HIỂN THỊ từ các kho dùng
/// chung (acc Shopee · proxy · trình duyệt). Không thêm nghiệp vụ; chỉ đếm.
/// </summary>
public sealed partial class WorkspaceStatusViewModel : ObservableObject
{
    [ObservableProperty] private string _shopeeAccountText = "";
    [ObservableProperty] private string _proxyText = "";
    [ObservableProperty] private string _browserText = "Trình duyệt: Brave";
    public string MachineText => $"{ShopeeAccountText} · {ProxyText}";

    public WorkspaceStatusViewModel()
    {
        Refresh();
        AccountStore.Shared.Changed += () => UiThread.Post(Refresh);
        SharedProxyConfigStore.Shared.Changed += () => UiThread.Post(Refresh);
    }

    /// <summary>Đọc lại số liệu từ các kho dùng chung. Best-effort.</summary>
    public void Refresh()
    {
        try
        {
            var all = AccountStore.Shared.Accounts;
            var active = all.Count(a => !a.Disabled);
            var failed = all.Count - active;
            ShopeeAccountText = failed > 0
                ? $"{active}/{all.Count} acc Shopee ({failed} failed)"
                : $"{all.Count} acc Shopee";
            ProxyText = $"{SharedProxyConfigStore.Shared.Count} proxy";
            OnPropertyChanged(nameof(MachineText));
        }
        catch { }
    }
}
