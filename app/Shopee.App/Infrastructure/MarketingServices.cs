using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Shopee.Marketing;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Infrastructure;

/// <summary>
/// Cài <see cref="IMarketingServices"/> (cổng phụ thuộc của tab Marketing) trên <see cref="AppServices"/> của
/// module Đơn hàng và guard per-tài-khoản của Product Man (<c>XemLaneHost</c>).
/// </summary>
public sealed class MarketingServices : IMarketingServices
{
    private readonly AppServices _services;
    private readonly Func<long, bool>? _taiKhoanDangBanBenProductMan;
    private readonly string? _thuMucNhatKy;

    /// <param name="services">Bộ dịch vụ dùng chung của module Đơn hàng.</param>
    /// <param name="taiKhoanDangBanBenProductMan">Hỏi Product Man (làn Xem) có đang mở/chạy đúng tài khoản này không (chống race Shopee).</param>
    /// <param name="thuMucNhatKy">Thư mục nhật ký bền; null = <c>&lt;Workspace&gt;\logs</c> (test truyền thư mục tạm).</param>
    public MarketingServices(
        AppServices services,
        Func<long, bool>? taiKhoanDangBanBenProductMan = null,
        string? thuMucNhatKy = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _taiKhoanDangBanBenProductMan = taiKhoanDangBanBenProductMan;
        _thuMucNhatKy = thuMucNhatKy;
    }

    public string BaseDir => Path.GetDirectoryName(_services.Database.Path) ?? ".";

    public string InvoiceDir => _services.Settings.GetInvoiceFolder();

    public Account? GetAccount(long id) => _services.Accounts.GetById(id);

    public IReadOnlyList<Account> GetAccounts() => _services.Accounts.GetAll();

    public ResultsRepository Results => _services.Results;

    public KmConfigRepository KmConfig => _services.KmConfig;

    public void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
    {
        // luotChayMoi=false: giữ nguyên dấu tick tiến độ check đơn ở tab Shopee.
        var email = _services.Accounts.GetById(accountId)?.Email;
        _services.GhiDanhSachShopDocDuoc(accountId, shops, luotChayMoi: false,
            string.IsNullOrWhiteSpace(email) ? null : m => _services.Log.Append(email, m),
            danhSachDayDu: danhSachDayDu);
    }

    public void OnShopProgram(long accountId, LoaiChuongTrinh loai, string shopLabel, bool dangChay, int? soSp)
    {
        if (!dangChay && soSp is int so)
        {
            _services.Results.CongSoSanPhamChuongTrinh(
                accountId,
                shopLabel,
                DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                loai,
                so);
        }
    }

    public void OnKmConfigChanged() => _services.KmHoSoDaDoi?.Invoke();

    public string MayNay() => _services.MayNay?.Invoke() ?? "";

    public string? TraTenMay(string machineId) => _services.TenMay?.Invoke(machineId);

    public bool TaiKhoanDangBanBenProductMan(long accountId)
    {
        try { return _taiKhoanDangBanBenProductMan?.Invoke(accountId) == true; }
        catch { return false; }
    }

    public string? ThuMucNhatKy => _thuMucNhatKy ?? Shopee.Core.Infrastructure.SuitePaths.WorkspaceModuleDir("logs");

    public string? ThuMucTrangThai => _thuMucNhatKy ?? BaseDir;
}
