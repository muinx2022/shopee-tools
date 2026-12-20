using System;
using System.Collections.Generic;
using System.IO;
using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Infrastructure;

/// <summary>
/// Cài <see cref="IXemLaneServices"/> (cổng phụ thuộc của cửa sổ list shop của Product Man) trên <see cref="AppServices"/> của check đơn. Mỗi callback là ĐÚNG đường cũ của
/// <c>AccountsViewModel</c> trước khi chuyển (lưới Shops · báo danh Hub · số SP · cấu hình Hub cho extension) — mất một cái là lưới / Hub lệch âm thầm.
/// </summary>
public sealed class XemLaneServices : IXemLaneServices
{
    private readonly AppServices _services;
    private readonly Func<long?> _taiKhoanDangChon;
    private readonly Func<long, bool>? _taiKhoanDangChayMarketing;
    private readonly Func<UploadCatalog?>? _layCauHinhUploadSp;

    /// <param name="taiKhoanDangChon">Tài khoản đang chọn ở màn Tài khoản của check đơn (<c>AccountsViewModel.TaiKhoanDangChon</c>) — chỉ làm gợi ý mặc định.</param>
    /// <param name="thuMucNhatKy">Thư mục nhật ký bền; null = <c>&lt;Workspace&gt;\logs</c> (test truyền thư mục tạm).</param>
    /// <param name="taiKhoanDangChayMarketing">Chốt chống race Shopee: tab Marketing có đang chạy đúng tài khoản này không.</param>
    /// <param name="layCauHinhUploadSp">Chụp cấu hình xuất của Product Man (thư mục xuất + danh sách shop) cho việc "Upload sản phẩm".</param>
    public XemLaneServices(
        AppServices services,
        Func<long?> taiKhoanDangChon,
        string? thuMucNhatKy = null,
        Func<long, bool>? taiKhoanDangChayMarketing = null,
        Func<UploadCatalog?>? layCauHinhUploadSp = null)
    {
        _thuMucNhatKy = thuMucNhatKy;
        _services = services;
        _taiKhoanDangChon = taiKhoanDangChon;
        _taiKhoanDangChayMarketing = taiKhoanDangChayMarketing;
        _layCauHinhUploadSp = layCauHinhUploadSp;
    }

    public string BaseDir => Path.GetDirectoryName(_services.Database.Path) ?? ".";

    public string InvoiceDir => _services.Settings.GetInvoiceFolder();

    public Account? GetAccount(long id) => _services.Accounts.GetById(id);

    public IReadOnlyList<Account> GetAccounts() => _services.Accounts.GetAll();

    public long? DefaultAccountId => _taiKhoanDangChon();

    public ResultsRepository Results => _services.Results;

    public void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
    {
        // luotChayMoi=false: "chỉ xem" — không được xoá tick tiến độ của check đơn.
        var email = _services.Accounts.GetById(accountId)?.Email;
        _services.GhiDanhSachShopDocDuoc(accountId, shops, luotChayMoi: false,
            string.IsNullOrWhiteSpace(email) ? null : m => _services.Log.Append(email, m),
            danhSachDayDu: danhSachDayDu);
    }

    public void OnProductCount(long accountId, string shopLogin, int? tongSp, int? gioiHanSp, Action<string>? log)
        => _services.GhiSoSpShopDocDuoc(accountId, shopLogin, tongSp, gioiHanSp, log);

    public string? OnShopVerified(long accountId, string shopLogin, string spShopId, string? tenShop, bool khopTheoTenThoi = false)
    {
        if (string.IsNullOrWhiteSpace(spShopId)) { return null; }   // không bao giờ ghi đè bằng rỗng
        // Luật an toàn của XacMinhShop cũ (không ghi đè id khác / id của dòng khác / tên không duy nhất) nằm TRONG GhiSpShopId.
        _services.Results.GhiSpShopId(accountId, shopLogin, spShopId, tenShop, khopTheoTenThoi, out var lyDo);
        return lyDo;
    }

    /// <summary>Nhật ký bền của làn Xem nằm cạnh log của Harvest: <c>&lt;Workspace&gt;\logs\xem-lane-yyyy-MM-dd.log</c> (cùng gốc dữ liệu với Product Man).</summary>
    public string? ThuMucNhatKy => _thuMucNhatKy ?? Shopee.Core.Infrastructure.SuitePaths.WorkspaceModuleDir("logs");

    /// <summary>Trạng thái bền của tự xoá SP: cạnh DB check đơn (cùng thư mục dữ liệu); test truyền thư mục nhật ký tạm thì dùng luôn thư mục đó (không đụng thư mục thật).</summary>
    public string? ThuMucTrangThai => _thuMucNhatKy ?? BaseDir;

    private readonly string? _thuMucNhatKy;

    public HubExtensionConfig? LayCauHinhHub() => _services.LayCauHinhHubChoExtension?.Invoke();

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
}
