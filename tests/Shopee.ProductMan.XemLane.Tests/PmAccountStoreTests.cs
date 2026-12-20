using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Shopee.ProductMan.XemLane;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane.Tests;

public sealed class PmAccountStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pm-acc-store-" + Guid.NewGuid().ToString("N"));

    public PmAccountStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private PmAccountStore CreateStore(Func<CheckDonImportSnapshot?>? checkDon = null, Func<long, bool>? isBusy = null)
        => new(Path.Combine(_dir, "pm-accounts.db"), checkDon, isBusy);

    [Fact]
    public void CrudTaiKhoan_SubaccountVaVaoThang_KiemTrungEmailVaMatKhau()
    {
        var store = CreateStore();
        Assert.False(store.SaveAccount(new PmAccountRecord(0, "", "pw", "", "", PmLoginType.Subaccount)).Ok);
        Assert.False(store.SaveAccount(new PmAccountRecord(0, "acc1", "", "", "", PmLoginType.Subaccount)).Ok);

        var r1 = store.SaveAccount(new PmAccountRecord(0, "acc1@shop.vn", "secret123", "v@hotmail.com", "vpw", PmLoginType.Subaccount, "Ghi chú 1"));
        Assert.True(r1.Ok);
        Assert.NotNull(r1.Account);
        Assert.True(r1.Account!.Id > 0);

        // Vào thẳng không bắt buộc mật khẩu
        var r2 = store.SaveAccount(new PmAccountRecord(0, "shop-rieng", "", "", "", PmLoginType.VaoThang));
        Assert.True(r2.Ok);
        Assert.Equal(PmLoginType.VaoThang, r2.Account!.LoginType);

        // Trùng email (không phân biệt hoa thường) bị từ chối
        var dup = store.SaveAccount(new PmAccountRecord(0, "ACC1@SHOP.VN", "x", "", "", PmLoginType.Subaccount));
        Assert.False(dup.Ok);

        // Cập nhật ghi chú
        var upd = store.SaveAccount(r1.Account with { Note = "Đã sửa" });
        Assert.True(upd.Ok);
        Assert.Equal("Đã sửa", store.GetAccount(r1.Account.Id)!.Note);

        // Xoá
        Assert.Null(store.DeleteAccount(r2.Account.Id));
        Assert.Single(store.ListAccounts());
    }

    [Fact]
    public void DangMoCuaSoXem_TuChoiXoaVaDoiKieuDangNhap()
    {
        var busyId = 0L;
        var store = CreateStore(isBusy: id => id == busyId);
        var acc = store.SaveAccount(new PmAccountRecord(0, "sub1", "pw", "", "", PmLoginType.Subaccount)).Account!;
        busyId = acc.Id;

        Assert.NotNull(store.DeleteAccount(acc.Id));
        Assert.NotNull(store.GetAccount(acc.Id));

        var changeType = store.SaveAccount(acc with { LoginType = PmLoginType.VaoThang });
        Assert.False(changeType.Ok);
    }

    [Fact]
    public void MotTaiKhoan_NhieuShop_DocListShop_XacMinh_SoSp_ThemVaGoTay()
    {
        var store = CreateStore();
        var acc = store.SaveAccount(new PmAccountRecord(0, "sub-multi", "pw", "", "", PmLoginType.Subaccount)).Account!;
        var events = new List<(long AccId, int Count)>();
        store.AccountShopsUpdated += (id, list) => events.Add((id, list.Count));

        var xemSvc = new PmXemLaneServices(store);
        xemSvc.OnShopListRead(acc.Id, [
            new ShopListItem("r1", "Shop A", "shop.a"),
            new ShopListItem("r2", "Shop B", "shop.b"),
            new ShopListItem("r3", "Shop C", "shop.c"),
        ]);

        var shops = store.ListShops(acc.Id);
        Assert.Equal(3, shops.Count);
        Assert.Equal(["shop.a", "shop.b", "shop.c"], shops.Select(s => s.ShopLogin));

        // Xác minh shop_id & cập nhật số SP
        Assert.Null(xemSvc.OnShopVerified(acc.Id, "shop.b", "778899", "Shop B"));
        xemSvc.OnProductCount(acc.Id, "shop.b", 120, 3000, null);
        var shopB = store.ListShops(acc.Id).Single(s => s.ShopLogin == "shop.b");
        Assert.Equal("778899", shopB.ResolvedShopId);
        Assert.Equal(120, shopB.ProductCount);
        Assert.Equal(3000, shopB.ProductLimit);

        // Thêm tay & gỡ 1 shop
        Assert.Null(store.AddManualShop(acc.Id, "shop.d", "Shop D", "990011"));
        Assert.Equal(4, store.ListShops(acc.Id).Count);
        store.RemoveShop(acc.Id, "shop.a");
        Assert.Equal(3, store.ListShops(acc.Id).Count);
        Assert.True(events.Count >= 4);
    }

    [Fact]
    public void NhapTuCheckDon_SaoChepAccVaNhieuShop_KhongGhiDeMatKhauDaCo()
    {
        var snap = new CheckDonImportSnapshot(
            [
                new Account { Id = 10, Email = "acc-cd-1", Password = "pw1", VerifyEmail = "v1@live.com", VerifyEmailPassword = "vp1", KieuDangNhap = KieuDangNhap.Subaccount, Note = "CD1" },
                new Account { Id = 20, Email = "acc-cd-2", Password = "pw2", KieuDangNhap = KieuDangNhap.Subaccount },
            ],
            [
                new AccountShopChiTiet(10, "s1.one", "Shop 1", 0, null, "1001", 50, 1000, null),
                new AccountShopChiTiet(10, "s1.two", "Shop 2", 1, null, "1002", 80, 1000, null),
                new AccountShopChiTiet(20, "s2.one", "Shop 3", 0, null, "2001", null, null, null),
            ]);

        var store = CreateStore(checkDon: () => snap);
        // acc-cd-1 đã có sẵn trong Product Man với mật khẩu riêng và mới có 1 shop
        var existing = store.SaveAccount(new PmAccountRecord(0, "acc-cd-1", "pm-custom-pw", "", "", PmLoginType.Subaccount)).Account!;
        Assert.Null(store.AddManualShop(existing.Id, "s1.one", "Shop 1", "1001"));

        var preview = store.PreviewImportFromCheckDon();
        Assert.Equal(2, preview.Count);
        Assert.True(preview.Single(x => x.Email == "acc-cd-1").AlreadyInProductMan);
        Assert.False(preview.Single(x => x.Email == "acc-cd-2").AlreadyInProductMan);

        var res = store.ImportFromCheckDon();
        Assert.Equal(1, res.AddedAccounts);
        Assert.Equal(1, res.UpdatedAccounts);
        Assert.Equal(2, res.AddedShops); // s1.two + s2.one

        // Không ghi đè mật khẩu của acc-cd-1
        Assert.Equal("pm-custom-pw", store.GetAccount(existing.Id)!.Password);
        Assert.Equal(2, store.ListShops(existing.Id).Count);

        var imported2 = store.ListAccounts().Single(a => a.Email == "acc-cd-2");
        Assert.Equal("pw2", imported2.Password);
        var s3 = Assert.Single(store.ListShops(imported2.Id));
        Assert.Equal("2001", s3.ResolvedShopId);
    }

    [Fact]
    public async Task MoShopTrucTiepBangPmAccountId_KhongCanShopId_TuGhiSpShopIdKhiMoXong()
    {
        var store = CreateStore();
        var acc = store.SaveAccount(new PmAccountRecord(0, "hoangdh:muinx2", "pw", "", "", PmLoginType.Subaccount)).Account!;
        Assert.Null(store.AddManualShop(acc.Id, "beberena.store", "beberena.store", null));

        var host = new XemLaneHost(new PmXemLaneServices(store));
        host.ThanMoShop = (_, _, _, _, _, _) =>
            System.Threading.Tasks.Task.FromResult(new KetQuaMoShop(XuLyDonShopee.Core.Services.MoShop.MoShopMa.Ok, "Đã mở", true, 998877, "Beberena Store"));

        var req = MoShopRequest.Query(0, "beberena.store", "beberena.store", acc.Id);
        var q = await host.QueryAsync(req);
        Assert.True(q.Ok);
        Assert.Equal(MoShopCodes.Ok, q.Code);
        Assert.Equal("hoangdh:muinx2", q.Account);

        var r = await host.OpenAsync(MoShopRequest.Open(0, "beberena.store", "beberena.store", null, acc.Id), null);
        Assert.True(r.Ok);
        Assert.Equal(MoShopCodes.Ok, r.Code);

        // Tự động ghi nhận sp_shop_id vừa đọc được vào pm-accounts.db!
        var updatedShop = store.ListShops(acc.Id).Single(s => s.ShopLogin == "beberena.store");
        Assert.Equal("998877", updatedShop.ResolvedShopId);
    }

    [Fact]
    public void NotifyShopListRead_DayDuMoiPhatAccountShopListSyncedKemShopeeShopId_VaBaoToanDoiHoaThuong()
    {
        var store = CreateStore();
        var acc = store.SaveAccount(new PmAccountRecord(0, "sub-sync", "pw", "", "", PmLoginType.Subaccount)).Account!;
        store.NotifyShopListRead(acc.Id, [
            new ShopListItem("r1", "Shop A", "ShopA.Store"),
            new ShopListItem("r2", "Shop B", "shopb.store"),
        ], danhSachDayDu: true);
        Assert.Null(store.NotifyShopVerified(acc.Id, "ShopA.Store", "111222", "Shop A"));
        Assert.Null(store.NotifyShopVerified(acc.Id, "shopb.store", "333444", "Shop B"));

        var syncedEvents = new List<(long AccId, IReadOnlyList<PmAccountShopRecord> Current, IReadOnlyList<PmRemovedShopInfo> Removed)>();
        store.AccountShopListSynced += (id, cur, rem) => syncedEvents.Add((id, cur, rem));

        // Đọc thiếu trang → không phát AccountShopListSynced, giữ nguyên cả 2 shop.
        store.NotifyShopListRead(acc.Id, [new ShopListItem("r1", "Shop A", "shopa.store")], danhSachDayDu: false);
        Assert.Empty(syncedEvents);
        Assert.Equal(2, store.ListShops(acc.Id).Count);

        // Đọc đầy đủ chỉ còn shopa.store (đổi hoa/thường) → bảo toàn sp_shop_id 111222, chỉ shopb.store bị coi là xoá (333444).
        store.NotifyShopListRead(acc.Id, [new ShopListItem("r1", "Shop A", "shopa.store")], danhSachDayDu: true);
        var ev = Assert.Single(syncedEvents);
        Assert.Equal(acc.Id, ev.AccId);
        var kept = Assert.Single(ev.Current);
        Assert.Equal("shopa.store", kept.ShopLogin);
        Assert.Equal("111222", kept.ResolvedShopId);
        var gone = Assert.Single(ev.Removed);
        Assert.Equal("shopb.store", gone.ShopLogin);
        Assert.Equal(333444L, gone.ShopeeShopId);
    }
}
