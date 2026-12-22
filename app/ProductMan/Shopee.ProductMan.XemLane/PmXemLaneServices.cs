using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Cài <see cref="IXemLaneServices"/> trên kho tài khoản RIÊNG của Product Man (<see cref="PmAccountStore"/> — <c>&lt;Workspace&gt;\upload\pm-accounts.db</c>),
/// độc lập hoàn toàn với Check Đơn.
/// <para>Hồ sơ Brave nằm riêng ở <c>&lt;Workspace&gt;\upload\profiles\xem\&lt;pmAccountId&gt;-&lt;kind&gt;</c>, không đụng hồ sơ Check Đơn hay Marketing.</para>
/// </summary>
public sealed class PmXemLaneServices : IXemLaneServices
{
    private readonly PmAccountStore _store;
    private readonly Func<long?>? _taiKhoanDangChon;
    private readonly Func<HubExtensionConfig?>? _layCauHinhHub;
    private readonly Func<long, bool>? _taiKhoanDangChayMarketing;
    private readonly Func<UploadCatalog?>? _layCauHinhUploadSp;
    private readonly Func<AutoUploadPlan, IAutoUploadRunner?>? _taoBoXuatAutoUpload;
    private readonly Func<Shopee.Core.Proxy.SharedProxyConfig?>? _layCauHinhProxyGanVideo;
    private readonly string? _thuMucNhatKy;
    private readonly string? _thuMucTrangThai;

    public PmXemLaneServices(
        PmAccountStore store,
        Func<long?>? taiKhoanDangChon = null,
        Func<HubExtensionConfig?>? layCauHinhHub = null,
        string? thuMucNhatKy = null,
        string? thuMucTrangThai = null,
        Func<long, bool>? taiKhoanDangChayMarketing = null,
        Func<UploadCatalog?>? layCauHinhUploadSp = null,
        Func<AutoUploadPlan, IAutoUploadRunner?>? taoBoXuatAutoUpload = null,
        Func<Shopee.Core.Proxy.SharedProxyConfig?>? layCauHinhProxyGanVideo = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _taiKhoanDangChon = taiKhoanDangChon;
        _layCauHinhHub = layCauHinhHub;
        _thuMucNhatKy = thuMucNhatKy;
        _thuMucTrangThai = thuMucTrangThai;
        _taiKhoanDangChayMarketing = taiKhoanDangChayMarketing;
        _layCauHinhUploadSp = layCauHinhUploadSp;
        _taoBoXuatAutoUpload = taoBoXuatAutoUpload;
        _layCauHinhProxyGanVideo = layCauHinhProxyGanVideo;
    }

    public string BaseDir => _store.BaseDir;

    public string InvoiceDir => Path.Combine(_store.BaseDir, "invoices");

    public Account? GetAccount(long id) => _store.AccountsRepo.GetById(id);

    public IReadOnlyList<Account> GetAccounts() => _store.AccountsRepo.GetAll();

    public long? DefaultAccountId => _taiKhoanDangChon?.Invoke() ?? _store.AccountsRepo.GetAll().FirstOrDefault()?.Id;

    public ResultsRepository Results => _store.ResultsRepo;

    public void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
        => _store.NotifyShopListRead(accountId, shops, danhSachDayDu);

    public void OnProductCount(long accountId, string shopLogin, int? tongSp, int? gioiHanSp, Action<string>? log)
        => _store.NotifyProductCount(accountId, shopLogin, tongSp, gioiHanSp);

    public string? OnShopVerified(long accountId, string shopLogin, string spShopId, string? tenShop, bool khopTheoTenThoi = false)
        => _store.NotifyShopVerified(accountId, shopLogin, spShopId, tenShop, khopTheoTenThoi);

    public string? ThuMucNhatKy => _thuMucNhatKy;

    public string? ThuMucTrangThai => _thuMucTrangThai ?? _store.BaseDir;

    public HubExtensionConfig? LayCauHinhHub()
    {
        try { return _layCauHinhHub?.Invoke(); }
        catch { return null; }
    }

    public bool TaiKhoanDangChayMarketing(long accountId)
    {
        try { return _taiKhoanDangChayMarketing?.Invoke(accountId) == true; }
        catch { return false; }
    }

    public UploadCatalog? LayCauHinhUploadSp()
    {
        try { return _layCauHinhUploadSp?.Invoke(); }
        catch { return null; }
    }

    public IAutoUploadRunner? TaoBoXuatAutoUpload(AutoUploadPlan plan)
    {
        try { return _taoBoXuatAutoUpload?.Invoke(plan); }
        catch { return null; }
    }

    public Shopee.Core.Proxy.SharedProxyConfig? LayCauHinhProxyGanVideo()
        => _layCauHinhProxyGanVideo?.Invoke();
}
