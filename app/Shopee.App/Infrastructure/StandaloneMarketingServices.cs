using System;
using System.Collections.Generic;
using System.Globalization;
using Shopee.Core.Coordination;
using Shopee.Core.Infrastructure;
using Shopee.Marketing;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Infrastructure;

/// <summary>
/// Cài <see cref="IMarketingServices"/> độc lập hoàn toàn trên <see cref="MarketingAccountStore"/>
/// (<c>&lt;Workspace&gt;\marketing\marketing-accounts.db</c>), KHÔNG phụ thuộc <c>AppServices</c> của Check Đơn.
/// </summary>
public sealed class StandaloneMarketingServices : IMarketingServices
{
    private readonly MarketingAccountStore _store;
    private readonly Func<long, bool>? _taiKhoanDangBanBenProductMan;
    private readonly Action<long>? _onCleanProgress;
    private readonly string? _thuMucNhatKy;

    public StandaloneMarketingServices(
        MarketingAccountStore store,
        Func<long, bool>? taiKhoanDangBanBenProductMan = null,
        string? thuMucNhatKy = null,
        Action<long>? onCleanProgress = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _taiKhoanDangBanBenProductMan = taiKhoanDangBanBenProductMan;
        _thuMucNhatKy = thuMucNhatKy;
        _onCleanProgress = onCleanProgress;
    }

    public string BaseDir => _store.BaseDir;

    public string InvoiceDir => _store.Database.DefaultInvoiceDir();

    public Account? GetAccount(long id) => _store.AccountsRepo.GetById(id);

    public IReadOnlyList<Account> GetAccounts() => _store.AccountsRepo.GetAll();

    public ResultsRepository Results => _store.ResultsRepo;

    public KmConfigRepository KmConfig => _store.KmConfigRepo;

    public void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
        => _store.NotifyShopListRead(accountId, shops, danhSachDayDu);

    public void OnShopProgram(long accountId, LoaiChuongTrinh loai, string shopLabel, bool dangChay, int? soSp)
    {
        if (!dangChay && soSp is int so)
        {
            _store.ResultsRepo.CongSoSanPhamChuongTrinh(
                accountId,
                shopLabel,
                DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                loai,
                so);
        }
    }

    public void OnKmConfigChanged()
    {
        // Kho Marketing độc lập, không đẩy cấu hình ngược sang đồng bộ Check Đơn.
    }

    public string MayNay()
        => CoordinationRuntime.Client is not null
            ? MachineSlots.SlotId(MachineIdentity.Shared.MachineId, MachineSlots.Orders)
            : "";

    public string? TraTenMay(string machineId)
        => CoordinationRuntime.Client is not null
            ? OrdersModuleHost.TraTenMay(machineId)
            : null;

    public bool TaiKhoanDangBanBenProductMan(long accountId)
    {
        try { return _taiKhoanDangBanBenProductMan?.Invoke(accountId) == true; }
        catch { return false; }
    }

    public string? ThuMucNhatKy => _thuMucNhatKy ?? SuitePaths.WorkspaceModuleDir("logs");

    public string? ThuMucTrangThai => _thuMucNhatKy ?? _store.BaseDir;

    public MarketingChonChay GetSelection(long accountId) => _store.GetSelection(accountId);

    public void SaveSelection(MarketingChonChay selection) => _store.SaveSelection(selection);

    public int GetSoLuongSongSong() => _store.GetSoLuongSongSong();

    public void SaveSoLuongSongSong(int soLuong) => _store.SaveSoLuongSongSong(soLuong);

    public bool CanManageAccounts => true;

    public MarketingAccountSaveResult SaveAccount(MarketingAccountInput input) => _store.SaveAccount(input, _onCleanProgress);

    public string? DeleteAccount(long accountId) => _store.DeleteAccount(accountId, _onCleanProgress);

    public bool CanImportFromCheckDon => _store.CanImportFromCheckDon;

    public IReadOnlyList<MarketingCheckDonPreviewItem> PreviewImportFromCheckDon()
        => _store.PreviewImportFromCheckDon();

    public MarketingImportCheckDonResult ImportFromCheckDon() => _store.ImportFromCheckDon();
}
