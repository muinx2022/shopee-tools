using System;
using System.Collections.Generic;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using Shopee.Marketing;

namespace Shopee.Marketing.Tests;

/// <summary>Bản giả <see cref="IMarketingServices"/> trên SQLite tạm — không chạm DB thật, không phóng Brave.</summary>
internal sealed class FakeMarketingServices : IMarketingServices, IDisposable
{
    public XuLyDonShopee.Tests.TempDatabase TempDb { get; }
    public Database Db { get; }
    public MarketingAccountStore Store { get; }
    public AccountRepository Accounts { get; }
    public ResultsRepository Results { get; }
    public KmConfigRepository KmConfig { get; }

    public string BaseDir => Path.GetDirectoryName(TempDb.Path) ?? Path.GetTempPath();
    public string InvoiceDir => BaseDir;
    public string? ThuMucNhatKy { get; set; }
    public string? ThuMucTrangThai { get; set; }

    public string MayNayValue { get; set; } = "";
    public Dictionary<string, string> TenMayMap { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<long> TaiKhoanBanProductMan { get; } = new();
    public int SoLuongSongSong { get; set; } = 1;
    public int SoLanBaoKmConfigDoi { get; private set; }
    public List<(long AccountId, LoaiChuongTrinh Loai, string Shop, bool DangChay, int? SoSp)> ChuongTrinhEvents { get; } = new();

    public FakeMarketingServices(
        Func<CheckDonMarketingSnapshot?>? checkDonSource = null,
        Func<long, bool>? isBusyCheck = null)
    {
        TempDb = new XuLyDonShopee.Tests.TempDatabase();
        Db = TempDb.Open();
        Store = new MarketingAccountStore(TempDb.Path, checkDonSource, isBusyCheck);
        Accounts = Store.AccountsRepo;
        Results = Store.ResultsRepo;
        KmConfig = Store.KmConfigRepo;
    }

    public Account ThemTaiKhoan(string email, KieuDangNhap kieu = KieuDangNhap.Subaccount)
    {
        var acc = new Account { Email = email, Password = "pw", KieuDangNhap = kieu };
        Accounts.Insert(acc);
        return acc;
    }

    public Account? GetAccount(long id) => Accounts.GetById(id);
    public IReadOnlyList<Account> GetAccounts() => Accounts.GetAll();

    public void OnShopListRead(long accountId, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
    {
        var kieu = Accounts.GetById(accountId)?.KieuDangNhap ?? KieuDangNhap.Subaccount;
        Results.UpsertShopsTheoKieu(accountId, shops, kieu, xoaShopKhongCon: danhSachDayDu);
    }

    public void OnShopProgram(long accountId, LoaiChuongTrinh loai, string shopLabel, bool dangChay, int? soSp)
    {
        ChuongTrinhEvents.Add((accountId, loai, shopLabel, dangChay, soSp));
        if (!dangChay && soSp is int n)
        {
            Results.CongSoSanPhamChuongTrinh(accountId, shopLabel, DateTime.Now.ToString("yyyy-MM-dd"), loai, n);
        }
    }

    public void OnKmConfigChanged() => SoLanBaoKmConfigDoi++;
    public string MayNay() => MayNayValue;
    public string? TraTenMay(string machineId) => TenMayMap.TryGetValue(machineId, out var ten) ? ten : null;
    public bool TaiKhoanDangBanBenProductMan(long accountId) => TaiKhoanBanProductMan.Contains(accountId);

    public MarketingChonChay GetSelection(long accountId) => Store.GetSelection(accountId);
    public void SaveSelection(MarketingChonChay selection) => Store.SaveSelection(selection);
    public int GetSoLuongSongSong() => SoLuongSongSong;
    public void SaveSoLuongSongSong(int soLuong) => SoLuongSongSong = Math.Clamp(soLuong, MarketingAccountStore.SoLuongSongSongToiThieu, MarketingAccountStore.SoLuongSongSongToiDa);
    public bool CanManageAccounts => true;
    public MarketingAccountSaveResult SaveAccount(MarketingAccountInput input) => Store.SaveAccount(input);
    public string? DeleteAccount(long accountId) => Store.DeleteAccount(accountId);
    public bool CanImportFromCheckDon => Store.CanImportFromCheckDon;
    public IReadOnlyList<MarketingCheckDonPreviewItem> PreviewImportFromCheckDon() => Store.PreviewImportFromCheckDon();
    public MarketingImportCheckDonResult ImportFromCheckDon() => Store.ImportFromCheckDon();

    public void Dispose() => TempDb.Dispose();
}
