using System.Net;
using System.Net.Http;
using ClosedXML.Excel;
using Shopee.Core.MassUpload.Seller;
using Shopee.Core.MassUpload.Video;
using Shopee.Upload.Services;

namespace Shopee.Upload.Tests;

/// <summary>Màn «Gắn video» riêng: nhớ màn, chọn tài khoản, tự bỏ tick shop đã qua vòng, reset vòng, truyền N/K/shop đã tick, cập nhật trực tiếp các tiến trình + bảng tiến độ từng shop.</summary>
[Collection("ProductManWpf")]
public sealed class MainViewModelGanVideoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pm-gan-video-" + Guid.NewGuid().ToString("N"));

    public MainViewModelGanVideoTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* thư mục tạm */ }
    }

    [Fact]
    public void NhoMan_AttachVideo_MoLaiDungMan_KhongHienThanhXuat()
    {
        var ui = new UploadUiState(Path.Combine(_dir, "ui.json"));
        var vm = TaoVm(ui);
        Assert.NotEqual(AppScreen.AttachVideo, vm.Screen);
        vm.IsAttachVideoScreen = true;
        Assert.Equal(AppScreen.AttachVideo, vm.Screen);
        Assert.False(vm.ShowExportPanel);
        Assert.False(vm.ShowWarningsPanel);

        var lai = TaoVm(ui);
        Assert.Equal(AppScreen.AttachVideo, lai.Screen);
        Assert.True(lai.IsAttachVideoScreen);
        Assert.False(lai.ShowExportPanel);
    }

    [Fact]
    public void TaiKhoanSubaccount_TuBoTickShopDaQuaVong_VaResetVongChonLaiTatCa()
    {
        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");
        pm.AddManualShop(sub, "shop.b", "Shop B", "102");
        pm.AddManualShop(sub, "shop.c", "Shop C", "103");

        var mo = new MoVideoGia
        {
            NhoSoTienTrinh = 4,
            NhoSoSp = 30,
        };
        mo.DaXongVong.Add("shop.a");
        mo.BiTuChoiVong["shop.c"] = "Shop C";

        var vm = TaoVm(pm: pm, mo: mo);
        Assert.Equal("4", vm.GanVideoSoTienTrinhText);
        Assert.Equal(sub, vm.SelectedGanVideoAccount!.Id);
        Assert.Equal(3, vm.FilteredGanVideoShops.Count);

        var shopA = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.a");
        var shopB = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b");
        var shopC = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.c");
        Assert.False(shopA.IsSelected);
        Assert.Equal("Đã qua vòng", shopA.BadgeText);
        Assert.True(shopB.IsSelected);
        Assert.False(shopB.HasBadge);
        Assert.False(shopC.IsSelected);
        Assert.Equal("429/403 vòng này", shopC.BadgeText);

        mo.KetQuaReset = 2;
        vm.ResetVongGanVideoCommand.Execute(null);
        Assert.Equal([sub], mo.ResetDaGoi);
        Assert.All(vm.FilteredGanVideoShops, s =>
        {
            Assert.True(s.IsSelected);
            Assert.False(s.HasBadge);
        });
        Assert.Contains("Đã reset vòng gắn video", vm.GanVideoTrangThai);
    }

    [Fact]
    public async Task ChayGanVideo_TruyenNVaKVaShopTick_CapNhatTienTrinhVaBangTienDo_DungHuyLuot()
    {
        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");
        pm.AddManualShop(sub, "shop.b", "Shop B", "102");

        var mo = new MoVideoGia { Cho = new TaskCompletionSource<AutoRunResult>() };
        var vm = TaoVm(pm: pm, mo: mo);
        vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.a").IsSelected = false;
        vm.GanVideoSoTienTrinhText = "2";

        var chay = vm.ChayGanVideoCommand.ExecuteAsync(null);
        Assert.True(vm.GanVideoDangChay);
        Assert.False(vm.CoTheSuaCauHinhGanVideo);
        Assert.Equal(2, vm.GanVideoCacTienTrinh.Count);
        Assert.Equal((sub, 2, (int?)null), Assert.Single(mo.LuotVideo));
        Assert.Equal(["shop.b"], Assert.Single(mo.ChiChayKhoaShops)!);
        Assert.Equal(2, mo.NhoSoTienTrinh);
        Assert.Null(mo.NhoSoSp);
        Assert.DoesNotContain("SP/tab", vm.GanVideoTomTatBang);
        Assert.DoesNotContain("chia đều", vm.GanVideoTomTatBang);

        // Bản tiến độ của việc khác (Đồng bộ SP) không được ghi đè màn Gắn video
        mo.PhatBan(new TienDoVongTuDong(true, "Đồng bộ SP", "sub@x.com", "Đang đồng bộ", [
            new DongTienDoShop(1, "Shop Khác", "shop.khac", TrangThaiShopTienDo.DangLam, "đang đọc"),
        ]));
        Assert.Empty(vm.GanVideoBangTienDo);

        // Bản tiến độ Gắn video cập nhật cả danh sách tiến trình, bảng tiến độ, và dòng shop bên trái
        mo.PhatBan(new TienDoVongTuDong(
            DangChay: true,
            TenViec: "Gắn video",
            TenTaiKhoan: "sub@x.com",
            Cau: "2 tiến trình · gắn xong 5/20 SP",
            Dong:
            [
                new DongTienDoShop(1, "Shop B", "shop.b", TrangThaiShopTienDo.DangLam, "gắn 5/20 SP", TienTrinh: "1, 2"),
            ],
            SoTienTrinh: 2,
            CacTienTrinh:
            [
                new TrangThaiMotTienTrinh(1, "Đang gắn video", "Shop B", "Lô 12 SP (đã gắn 3/20 SP)"),
                new TrangThaiMotTienTrinh(2, "Đang gắn video", "Shop B", "Lô 8 SP (đã gắn 2/20 SP)"),
            ]));

        Assert.Equal(2, vm.GanVideoCacTienTrinh.Count);
        Assert.Equal("Tiến trình 1", vm.GanVideoCacTienTrinh[0].TenTienTrinh);
        Assert.Equal("Đang gắn video", vm.GanVideoCacTienTrinh[0].TrangThai);
        Assert.Equal("Shop B", vm.GanVideoCacTienTrinh[0].TenShop);
        Assert.Single(vm.GanVideoBangTienDo);
        Assert.Equal("1, 2", vm.GanVideoBangTienDo[0].TienTrinh);
        Assert.True(vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b").DangLam);

        // Bấm Dừng: huỷ token và đóng list shop
        Assert.True(vm.DungGanVideoCommand.CanExecute(null));
        vm.DungGanVideoCommand.Execute(null);
        Assert.Equal(1, mo.Dong);
        Assert.True(mo.Token.IsCancellationRequested);

        mo.Cho.TrySetCanceled();
        await chay;
        Assert.False(vm.GanVideoDangChay);
        Assert.Equal("Đã dừng.", vm.GanVideoTrangThai);
    }

    [Fact]
    public void VaoThang_HoacMayChuVideoLoi_HienBannerChan_VaTatNutChay()
    {
        var pm = new FakePm();
        var vao = pm.Them("vao@x.com", PmLoginType.VaoThang);
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", null);
        var mo = new MoVideoGia();
        var vm = TaoVm(pm: pm, mo: mo);

        Assert.True(vm.ChayGanVideoCommand.CanExecute(null));
        Assert.Equal("", vm.GanVideoChan);

        vm.SelectedGanVideoAccount = vm.GanVideoAccounts.Single(a => a.Id == vao);
        Assert.Equal(MainViewModel.CauChanGanVideoVaoThang, vm.GanVideoChan);
        Assert.False(vm.ChayGanVideoCommand.CanExecute(null));

        vm.SelectedGanVideoAccount = vm.GanVideoAccounts.Single(a => a.Id == sub);
        Assert.Equal("", vm.GanVideoChan);
        Assert.True(vm.ChayGanVideoCommand.CanExecute(null));

        vm.SetVideoServerStatus(Shopee.Core.MassUpload.Video.VideoServerStatus.PortBusy(17890, "cổng 17890 bận"));
        Assert.Equal(MainViewModel.CauChanGanVideoMayChu, vm.GanVideoChan);
        Assert.False(vm.ChayGanVideoCommand.CanExecute(null));

        vm.SetVideoServerStatus(Shopee.Core.MassUpload.Video.VideoServerStatus.Running(17890));
        Assert.Equal("", vm.GanVideoChan);
        Assert.True(vm.ChayGanVideoCommand.CanExecute(null));
    }

    [Fact]
    public async Task DoiTaiKhoan_CapNhatCanExecuteResetVong_VaHoanTatVongTuTickLaiTatCa_KhongNhayTaiKhoan()
    {
        var pm = new FakePm();
        var vao = pm.Them("vao@x.com", PmLoginType.VaoThang);
        var sub1 = pm.Them("sub1@x.com", PmLoginType.Subaccount);
        var sub2 = pm.Them("sub2@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub1, "shop.a", "Shop A", "101");
        pm.AddManualShop(sub1, "shop.b", "Shop B", "102");
        pm.AddManualShop(sub2, "shop.c", "Shop C", "103");

        var mo = new MoVideoGia();
        mo.DaXongVong.Add("shop.a");
        var vm = TaoVm(pm: pm, mo: mo);

        // Chuyển qua Vào thẳng -> Reset vòng phải tắt; chuyển lại Subaccount -> Reset vòng phải bật lại ngay
        Assert.True(vm.ResetVongGanVideoCommand.CanExecute(null));
        vm.SelectedGanVideoAccount = vm.GanVideoAccounts.Single(a => a.Id == vao);
        Assert.False(vm.ResetVongGanVideoCommand.CanExecute(null));
        vm.SelectedGanVideoAccount = vm.GanVideoAccounts.Single(a => a.Id == sub1);
        Assert.True(vm.ResetVongGanVideoCommand.CanExecute(null));

        // Tạo VM mới để kiểm kịch bản người dùng giữ nguyên tài khoản mặc định (_ganVideoNguoiChon ban đầu false)
        var mo2 = new MoVideoGia { Cho = new TaskCompletionSource<AutoRunResult>() };
        mo2.DaXongVong.Add("shop.a");
        var vm2 = TaoVm(pm: pm, mo: mo2);
        Assert.Equal(sub1, vm2.SelectedGanVideoAccount!.Id);
        Assert.False(vm2.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.a").IsSelected);
        Assert.True(vm2.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b").IsSelected);

        // Chạy nốt shop.b (tập con cuối của vòng)
        var chay = vm2.ChayGanVideoCommand.ExecuteAsync(null);
        // Giữa lúc chạy: người dùng bấm sang sub2 ở tab Tài khoản + host báo cập nhật shop + vòng hoàn tất nên tự xoá trên đĩa
        vm2.SelectedPmAccount = vm2.FilteredPmAccounts.Single(a => a.Id == sub2);
        pm.PhatShopsUpdated(sub1);
        mo2.DaXongVong.Clear();
        mo2.Cho.SetResult(new AutoRunResult(true, "Gắn video xong 1/1 shop."));
        await chay;

        // Không được tự nhảy sang sub2, và cả 2 shop của sub1 đều được tự tick lại cho vòng mới!
        Assert.Equal(sub1, vm2.SelectedGanVideoAccount!.Id);
        Assert.All(vm2.FilteredGanVideoShops, s =>
        {
            Assert.True(s.IsSelected);
            Assert.False(s.HasBadge);
        });
    }

    [Fact]
    public async Task ChayGanVideo_GiuaLuotPhatShopsUpdated_HetLuotVanGiuDauHoanTatVaTomTatVaBoTickShopVuaXong()
    {
        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");
        pm.AddManualShop(sub, "shop.b", "Shop B", "102");

        var mo = new MoVideoGia { Cho = new TaskCompletionSource<AutoRunResult>() };
        var vm = TaoVm(pm: pm, mo: mo);
        // Chỉ tick chạy shop.a, bỏ tick shop.b (vòng chưa hết hoàn toàn sau lượt)
        vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b").IsSelected = false;

        var chay = vm.ChayGanVideoCommand.ExecuteAsync(null);
        // Giả lập đường chạy thật: đọc picker phát AccountShopsUpdated -> _ganVideoChoLamMoi = true
        pm.PhatShopsUpdated(sub);
        // Bản tiến độ cuối lượt báo shop.a xong ("gắn 8/8 SP"), và tệp vòng lưu theo sp_shop_id "101"
        mo.PhatBan(new TienDoVongTuDong(
            DangChay: false,
            TenViec: "Gắn video",
            TenTaiKhoan: "sub@x.com",
            Cau: "Gắn video xong 1/1 shop.",
            Dong: [new DongTienDoShop(1, "Shop A", "shop.a", TrangThaiShopTienDo.Xong, "gắn 8/8 SP")]));
        mo.DaXongVong.Add("101");
        mo.Cho.SetResult(new AutoRunResult(true, "Gắn video xong 1/1 shop."));
        await chay;

        var shopA = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.a");
        var shopB = vm.FilteredGanVideoShops.Single(s => s.ShopLogin == "shop.b");
        Assert.True(shopA.DaXongLuotNay, "dấu ✓ hoàn tất của lượt vừa chạy không được bị mất khi refresh danh sách shop");
        Assert.Equal("gắn 8/8 SP", shopA.TomTatTienDo);
        Assert.True(shopA.DaQuaVong);
        Assert.False(shopA.IsSelected);
        Assert.False(shopB.DaQuaVong);
    }

    [Fact]
    public void UploadUiState_LuuVaDocBenNguonGanVideo_KhongLamMatCacTruongKhac()
    {
        var uiPath = Path.Combine(_dir, "ui-full.json");
        var ui1 = new UploadUiState(uiPath);
        ui1.SaveScreen(nameof(AppScreen.AttachVideo));
        ui1.SavePageSize(200);
        ui1.AddDeletedOrdersShopId(11);
        ui1.AddAutoLinkedSellerShopIds([22, 23]);
        ui1.AddPendingDeleteSellerShopIds([33]);
        ui1.SetExportedExcelShopId("shop-1", true);
        ui1.SaveAutoUploadCategory("Giày Dép Nam");
        ui1.SaveGanVideoSource("  https://docs.google.com/spreadsheets/d/abc123/edit  ", "  Tổng  ");

        var ui2 = new UploadUiState(uiPath);
        Assert.Equal(nameof(AppScreen.AttachVideo), ui2.LoadScreen());
        Assert.Equal(200, ui2.LoadPageSize());
        Assert.Equal([11L], ui2.LoadDeletedOrdersShopIds());
        Assert.Equal([22L, 23L], ui2.LoadAutoLinkedSellerShopIds().OrderBy(x => x).ToArray());
        Assert.Equal([33L], ui2.LoadPendingDeleteSellerShopIds());
        Assert.Equal(["shop-1"], ui2.LoadExportedExcelShopIds());
        Assert.Equal("Giày Dép Nam", ui2.LoadAutoUploadCategory());
        Assert.Equal(("https://docs.google.com/spreadsheets/d/abc123/edit", "Tổng"), ui2.LoadGanVideoSource());

        var provider = new VideoSourceProvider();
        var vm = TaoVm(ui: ui2, videoSource: provider);
        Assert.Equal("https://docs.google.com/spreadsheets/d/abc123/edit", vm.GanVideoNguonPath);
        Assert.Equal("Tổng", vm.GanVideoNguonSheet);
        Assert.Equal(("https://docs.google.com/spreadsheets/d/abc123/edit", "Tổng"), provider.CurrentConfig);

        // Xoá trắng nguồn trên VM → lưu về (null, null) nhưng vẫn bảo toàn các trường khác
        vm.GanVideoNguonPath = "   ";
        vm.GanVideoNguonSheet = "";
        var ui3 = new UploadUiState(uiPath);
        Assert.Equal((null, null), ui3.LoadGanVideoSource());
        Assert.Equal("Giày Dép Nam", ui3.LoadAutoUploadCategory());
        Assert.Equal(200, ui3.LoadPageSize());
    }

    [Fact]
    public async Task NguonGanVideo_KiemTraVaChonFile_NapDanhSachSheetVaTomTat_ChayGanVideoChanSomKhiNguonLoi()
    {
        var wbPath = Path.Combine(_dir, "nguon-video.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws1 = wb.Worksheets.Add("Nháp");
            ws1.Cell(1, 1).Value = "Link";
            ws1.Cell(1, 2).Value = "SKU";
            ws1.Cell(2, 1).Value = "https://shopee.vn/sp-i.1.9001";
            ws1.Cell(2, 2).Value = "D0001";

            var ws2 = wb.Worksheets.Add("Tổng");
            ws2.Cell(1, 1).Value = "Link";
            ws2.Cell(1, 2).Value = "SKU";
            ws2.Cell(2, 1).Value = "https://shopee.vn/sp-i.1.5001";
            ws2.Cell(2, 2).Value = "N0001";
            ws2.Cell(3, 1).Value = "https://shopee.vn/sp-i.1.5002";
            ws2.Cell(3, 2).Value = "N0001";
            ws2.Cell(4, 1).Value = "https://shopee.vn/sp-i.1.5003";
            ws2.Cell(4, 2).Value = "N0038";
            wb.SaveAs(wbPath);
        }

        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");
        var mo = new MoVideoGia();
        var provider = new VideoSourceProvider();
        var prompts = new FakePrompts { PickedWorkbook = wbPath };
        var ui = new UploadUiState(Path.Combine(_dir, "ui-src.json"));
        var vm = TaoVm(ui: ui, pm: pm, mo: mo, videoSource: provider, prompts: prompts);

        // 1. Khi để trống → báo dùng sổ / Hub như cũ
        await vm.KiemTraNguonGanVideoCommand.ExecuteAsync(null);
        Assert.False(vm.GanVideoNguonBiLoi);
        Assert.Contains("Đang để trống", vm.GanVideoNguonTomTat);

        // 2. Chọn file có 2 sheet nhưng chưa chọn tên sheet → nạp danh sách sheet, nhắc chọn sheet, và Bắt đầu gắn video PHẢI chặn sớm
        await vm.ChonFileNguonGanVideoCommand.ExecuteAsync(null);
        Assert.Equal(wbPath, vm.GanVideoNguonPath);
        Assert.Equal(["Nháp", "Tổng"], vm.GanVideoNguonSheets);
        Assert.False(vm.GanVideoNguonBiLoi);
        Assert.Contains("Đã tải 2 sheet", vm.GanVideoNguonTomTat);

        await vm.ChayGanVideoCommand.ExecuteAsync(null);
        Assert.Empty(mo.LuotVideo);   // TUYỆT ĐỐI không mở Brave khi chưa chọn sheet trên file nhiều sheet!
        Assert.True(vm.GanVideoNguonBiLoi);
        Assert.Contains("Lỗi nguồn SKU:", vm.GanVideoTrangThai);

        // 3. Gõ tên sheet chữ thường "tổng" → Kiểm tra chuẩn hoá thành "Tổng", hiện tóm tắt và nạp sẵn cache
        vm.GanVideoNguonSheet = "tổng";
        await vm.KiemTraNguonGanVideoCommand.ExecuteAsync(null);
        Assert.False(vm.GanVideoNguonBiLoi);
        Assert.True(vm.GanVideoNguonDaNap);
        Assert.Equal("Tổng", vm.GanVideoNguonSheet);
        Assert.Contains("Sheet \"Tổng\": 2 mã SKU · 3 ID SP gốc (3 dòng)", vm.GanVideoNguonTomTat);

        var state = await provider.GetStateAsync();
        Assert.Equal(VideoSkuSourceKind.Active, state.Kind);
        Assert.Equal("N0038", state.Map!.Resolve("N0038-MELXB")!.Value.GroupKey);

        // 4. Bắt đầu gắn video khi nguồn hợp lệ → cho phép mở Brave chạy bình thường
        await vm.ChayGanVideoCommand.ExecuteAsync(null);
        Assert.Single(mo.LuotVideo);
        Assert.Equal("xong gắn video", vm.GanVideoTrangThai);

        // 5. Đường dẫn nguồn hỏng → chặn sớm, không gọi RunAutoVideoAsync thêm lần nào
        vm.GanVideoNguonPath = Path.Combine(_dir, "khong-co.xlsx");
        await vm.ChayGanVideoCommand.ExecuteAsync(null);
        Assert.Single(mo.LuotVideo);
        Assert.True(vm.GanVideoNguonBiLoi);
        Assert.Contains("Không tìm thấy file nguồn", vm.GanVideoTrangThai);

        // 6. Đổi tên sheet khi đã có thông báo cũ → xoá ngay dòng tóm tắt / cờ lỗi cũ; gõ tên sheet NFD vẫn khớp NFC
        vm.GanVideoNguonPath = wbPath;
        vm.GanVideoNguonSheet = "To\u0302\u0309ng";   // NFD
        await vm.KiemTraNguonGanVideoCommand.ExecuteAsync(null);
        Assert.True(vm.GanVideoNguonDaNap);
        Assert.False(vm.GanVideoNguonBiLoi);
        Assert.Equal("Tổng", vm.GanVideoNguonSheet);

        vm.GanVideoNguonSheet = "Nháp";
        Assert.Equal("", vm.GanVideoNguonTomTat);
        Assert.False(vm.GanVideoNguonDaNap);
        Assert.False(vm.GanVideoNguonBiLoi);
    }

    [Fact]
    public async Task DangTaiGoogleSheet_KhoaCauHinhChongRace_VaBamDungHuyNgayBuocTaiNguon()
    {
        var batDauTai = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TreoHttpHandler(async ct =>
        {
            batDauTai.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var provider = new VideoSourceProvider(new VideoSourceReader(handler));

        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");
        var mo = new MoVideoGia();
        var vm = TaoVm(pm: pm, mo: mo, videoSource: provider);

        vm.GanVideoNguonPath = "https://docs.google.com/spreadsheets/d/slow_sheet_123/edit";
        vm.GanVideoNguonSheet = "Tổng";

        var luot = vm.ChayGanVideoCommand.ExecuteAsync(null);
        await batDauTai.Task;

        // Trong lúc đang tải Google Sheet: toàn bộ cấu hình bị khoá, nút Chạy/Reset/Kiểm tra tắt, nút Dừng BẬT
        Assert.True(vm.GanVideoDangTaiNguon);
        Assert.False(vm.CoTheSuaCauHinhGanVideo);
        Assert.False(vm.ChayGanVideoCommand.CanExecute(null));
        Assert.False(vm.ResetVongGanVideoCommand.CanExecute(null));
        Assert.False(vm.KiemTraNguonGanVideoCommand.CanExecute(null));
        Assert.False(vm.ChonFileNguonGanVideoCommand.CanExecute(null));
        Assert.True(vm.DungGanVideoCommand.CanExecute(null));

        // Bấm Dừng → huỷ ngay bước tải Google Sheet, không báo lỗi nguồn, không mở Brave
        vm.DungGanVideoCommand.Execute(null);
        await luot;

        Assert.False(vm.GanVideoDangTaiNguon);
        Assert.False(vm.GanVideoDangChay);
        Assert.True(vm.CoTheSuaCauHinhGanVideo);
        Assert.False(vm.GanVideoNguonBiLoi);
        Assert.Equal("Đã dừng.", vm.GanVideoTrangThai);
        Assert.Empty(mo.LuotVideo);
    }

    [Fact]
    public async Task HaiOGanVideo_DocNho2O_ChanNgoai1Den6HoacVuotTran16_KhongConSpTab_VaKhoiTaoNhanSlotDungLuat()
    {
        var pm = new FakePm();
        var sub = pm.Them("sub@x.com", PmLoginType.Subaccount);
        pm.AddManualShop(sub, "shop.a", "Shop A", "101");

        // 1) Đọc sẵn số profile / số tab đã nhớ từ host (bỏ qua số SP/tab cũ)
        var mo = new MoVideoDaTabGia
        {
            NhoProfile = 2,
            NhoTabMoiShop = 3,
            NhoSpMoiTab = 15,
        };
        var vm = TaoVm(pm: pm, mo: mo);
        Assert.Equal("2", vm.GanVideoSoTienTrinhText);
        Assert.Equal("3", vm.GanVideoSoTabMoiShopText);

        // 2) Chặn Số tab/shop ngoài 1..6
        foreach (var saiTab in new[] { "0", "7", "-1", "abc", "" })
        {
            vm.GanVideoSoTienTrinhText = "2";
            vm.GanVideoSoTabMoiShopText = saiTab;
            await vm.ChayGanVideoCommand.ExecuteAsync(null);
            Assert.Empty(mo.LuotDaTab);
            Assert.Contains("Số tab / shop phải là số nguyên từ 1 đến 6", vm.GanVideoTrangThai);
        }

        // 3) Chặn tổng luồng M * K > 16 (4 × 5 = 20 > 16)
        vm.GanVideoSoTienTrinhText = "4";
        vm.GanVideoSoTabMoiShopText = "5";
        await vm.ChayGanVideoCommand.ExecuteAsync(null);
        Assert.Empty(mo.LuotDaTab);
        Assert.Contains("20", vm.GanVideoTrangThai);
        Assert.Contains("vượt trần 16", vm.GanVideoTrangThai);

        // 4) M = 1, K = 3 => 3 dòng trạng thái với nhãn "Tab 1", "Tab 2", "Tab 3", soSpMoiTienTrinh luôn null
        mo.Cho = new TaskCompletionSource<AutoRunResult>();
        vm.GanVideoSoTienTrinhText = "1";
        vm.GanVideoSoTabMoiShopText = "3";
        var chay1 = vm.ChayGanVideoCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.GanVideoCacTienTrinh.Count);
        Assert.Equal(["Tab 1", "Tab 2", "Tab 3"], vm.GanVideoCacTienTrinh.Select(r => r.TenTienTrinh).ToArray());
        Assert.Equal((sub, 1, 3, (int?)null), Assert.Single(mo.LuotDaTab));
        Assert.Equal((1, 3, (int?)null), (mo.NhoProfile, mo.NhoTabMoiShop, mo.NhoSpMoiTab));
        Assert.DoesNotContain("SP/tab", vm.GanVideoTomTatBang);
        Assert.DoesNotContain("chia đều", vm.GanVideoTomTatBang);
        mo.Cho.SetResult(new AutoRunResult(true, "xong M1K3"));
        await chay1;

        // 5) M = 2, K = 2 => 4 dòng trạng thái với nhãn "P1 · Tab 1" .. "P2 · Tab 2", soSpMoiTienTrinh vẫn luôn null
        mo.Cho = new TaskCompletionSource<AutoRunResult>();
        vm.GanVideoSoTienTrinhText = "2";
        vm.GanVideoSoTabMoiShopText = "2";
        var chay2 = vm.ChayGanVideoCommand.ExecuteAsync(null);
        Assert.Equal(4, vm.GanVideoCacTienTrinh.Count);
        Assert.Equal(
            ["P1 · Tab 1", "P1 · Tab 2", "P2 · Tab 1", "P2 · Tab 2"],
            vm.GanVideoCacTienTrinh.Select(r => r.TenTienTrinh).ToArray());
        Assert.Equal((sub, 2, 2, (int?)null), mo.LuotDaTab[^1]);
        Assert.DoesNotContain("SP/tab", vm.GanVideoTomTatBang);
        Assert.DoesNotContain("chia đều", vm.GanVideoTomTatBang);

        mo.PhatBan(new TienDoVongTuDong(
            DangChay: true,
            TenViec: "Gắn video",
            TenTaiKhoan: "sub@x.com",
            Cau: "2 profile × 2 tab",
            Dong: [new DongTienDoShop(1, "Shop A", "shop.a", TrangThaiShopTienDo.DangLam, "gắn 2/10 SP", TienTrinh: "P1 (2 tab)")],
            SoTienTrinh: 4,
            CacTienTrinh:
            [
                new TrangThaiMotTienTrinh(1, "Đang gắn video", "Shop A", "Lô 5 SP", "P1 · Tab 1"),
                new TrangThaiMotTienTrinh(2, "Đang gắn video", "Shop A", "Lô 5 SP", "P1 · Tab 2"),
                new TrangThaiMotTienTrinh(3, "Chờ shop kế", "—", "Không còn shop", "P2 · Tab 1"),
                new TrangThaiMotTienTrinh(4, "Chờ shop kế", "—", "Không còn shop", "P2 · Tab 2"),
            ]));
        Assert.Equal(
            ["P1 · Tab 1", "P1 · Tab 2", "P2 · Tab 1", "P2 · Tab 2"],
            vm.GanVideoCacTienTrinh.Select(r => r.TenTienTrinh).ToArray());
        Assert.Equal("P1 (2 tab)", vm.GanVideoBangTienDo.Single().TienTrinh);

        mo.Cho.SetResult(new AutoRunResult(true, "xong M2K2"));
        await chay2;
    }

    private sealed class MoVideoDaTabGia : IMoCuaSoXem
    {
        public int NhoProfile { get; set; } = 1;
        public int NhoTabMoiShop { get; set; } = 1;
        public int? NhoSpMoiTab { get; set; }
        public List<(long AccountId, int M, int K, int? L)> LuotDaTab { get; } = [];
        public TaskCompletionSource<AutoRunResult>? Cho { get; set; }
        public event Action<TienDoVongTuDong>? TienDoVongDoi;
        public void PhatBan(TienDoVongTuDong ban) => TienDoVongDoi?.Invoke(ban);

        public (int SoTienTrinh, int SoTabMoiShop, int? SoSpMoiTienTrinh) DocNhoCauHinhGanVideo()
            => (NhoProfile, NhoTabMoiShop, NhoSpMoiTab);

        public void GhiNhoCauHinhGanVideo(int soTienTrinh, int soTabMoiShop, int? soSpMoiTienTrinh)
        {
            NhoProfile = soTienTrinh;
            NhoTabMoiShop = soTabMoiShop;
            NhoSpMoiTab = soSpMoiTienTrinh;
        }

        public Task<AutoRunResult> RunAutoVideoAsync(
            long accountId,
            Action<string>? onProgress,
            CancellationToken ct,
            int soTienTrinh,
            int soTabMoiShop,
            int? soSpMoiTienTrinh,
            IReadOnlyCollection<string>? chiChayKhoaShop = null)
        {
            LuotDaTab.Add((accountId, soTienTrinh, soTabMoiShop, soSpMoiTienTrinh));
            return Cho?.Task ?? Task.FromResult(new AutoRunResult(true, "ok"));
        }

        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default) => Task.FromResult(false);
        public IReadOnlyList<AutoAccount> ListAccounts() => [];
        public long? DefaultAccountId => null;
        public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default)
            => Task.FromResult(new AutoRunResult(false, ""));
        public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null)
            => Task.FromResult(new AutoRunResult(false, ""));
        public void CloseListShop() { }
        public bool CoCuaSoListShop => false;
        public event Action? CuaSoListShopDoi { add { } remove { } }
    }

    private sealed class TreoHttpHandler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(cancellationToken);
    }

    private MainViewModel TaoVm(
        UploadUiState? ui = null,
        FakePm? pm = null,
        IMoShopClient? mo = null,
        VideoSourceProvider? videoSource = null,
        IExportPrompts? prompts = null)
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "seller.json"), Path.Combine(_dir, "profiles"));
        return new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false,
            export: new MainViewModelExportTests.FakeExport(),
            exportPrompts: prompts,
            uiState: ui ?? new UploadUiState(null),
            moShop: mo ?? new MoVideoGia(),
            pmAccounts: pm,
            videoSource: videoSource);
    }

    private sealed class FakePrompts : IExportPrompts
    {
        public string? PickedWorkbook { get; set; }
        public string? PickWorkbook(string? current) => PickedWorkbook;
        public IReadOnlyList<string> PickTemplates() => [];
        public string? PickImage(string? current) => null;
        public string? PickFolder(string? current) => null;
        public bool Confirm(string title, string message) => true;
        public bool ConfirmDefaultYes(string title, string message) => true;
        public bool ConfirmTyped(string title, string message, string requiredText) => true;
        public void OpenFolder(string path) { }
    }

    private sealed class FakePm : IPmAccountService
    {
        private long _next = 1;
        private readonly List<PmAccountRecord> _accounts = [];
        private readonly List<PmAccountShopRecord> _shops = [];

        public long Them(string email, PmLoginType loai)
        {
            var id = _next++;
            _accounts.Add(new PmAccountRecord(id, email, "x", "", "", loai));
            return id;
        }

        public event Action? AccountsChanged { add { } remove { } }
        public event Action<long, IReadOnlyList<PmAccountShopRecord>>? AccountShopsUpdated;
        public event Action<long, IReadOnlyList<PmAccountShopRecord>, IReadOnlyList<PmRemovedShopInfo>>? AccountShopListSynced { add { } remove { } }
        public void PhatShopsUpdated(long id) => AccountShopsUpdated?.Invoke(id, ListShops(id));
        public IReadOnlyList<PmAccountRecord> ListAccounts() => _accounts.ToList();
        public PmAccountRecord? GetAccount(long id) => _accounts.FirstOrDefault(a => a.Id == id);
        public PmAccountSaveResult SaveAccount(PmAccountRecord account) => new(false, null, "không dùng");
        public string? DeleteAccount(long id) => null;
        public string? ForgetPinnedShop(long accountId) => null;
        public IReadOnlyList<PmAccountShopRecord> ListShops(long accountId) => _shops.Where(s => s.AccountId == accountId).ToList();
        public IReadOnlyList<PmAccountShopRecord> ListAllShops() => _shops.ToList();
        public string? AddManualShop(long accountId, string shopLogin, string? shopName, string? spShopId)
        {
            _shops.Add(new PmAccountShopRecord(accountId, shopLogin, shopName, _shops.Count, null, spShopId, null, null, null));
            return null;
        }
        public void RemoveShop(long accountId, string shopLogin) { }
        public bool CanImportFromCheckDon => false;
        public IReadOnlyList<PmCheckDonAccountSummary> PreviewImportFromCheckDon() => [];
        public PmImportCheckDonResult ImportFromCheckDon() => new(0, 0, 0, [], "");
    }

    private sealed class MoVideoGia : IMoCuaSoXem
    {
        public List<(long AccountId, int N, int? K)> LuotVideo { get; } = [];
        public List<IReadOnlyCollection<string>?> ChiChayKhoaShops { get; } = [];
        public HashSet<string> DaXongVong { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> BiTuChoiVong { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<long> ResetDaGoi { get; } = [];
        public int KetQuaReset { get; set; } = 1;
        public int NhoSoTienTrinh { get; set; } = 1;
        public int? NhoSoSp { get; set; }
        public int Dong;
        public CancellationToken Token;
        public TaskCompletionSource<AutoRunResult>? Cho;
        public AutoRunResult KetQua { get; set; } = new(true, "xong gắn video");

        public bool DangChayTuDong => false;
        public event Action? TuDongDoi { add { } remove { } }
        public event Action<TienDoVongTuDong>? TienDoVongDoi;
        public void PhatBan(TienDoVongTuDong ban) => TienDoVongDoi?.Invoke(ban);

        public (int SoTienTrinh, int? SoSpMoiTienTrinh) DocNhoTienTrinh() => (NhoSoTienTrinh, NhoSoSp);
        public void GhiNhoTienTrinh(int soTienTrinh, int? soSpMoiTienTrinh) { NhoSoTienTrinh = soTienTrinh; NhoSoSp = soSpMoiTienTrinh; }

        public (IReadOnlyCollection<string> DaXong, IReadOnlyDictionary<string, string> BiTuChoi) DocVongGanVideo(long accountId)
            => (DaXongVong.ToList(), new Dictionary<string, string>(BiTuChoiVong, StringComparer.OrdinalIgnoreCase));

        public int XoaVongGanVideo(long accountId)
        {
            ResetDaGoi.Add(accountId);
            DaXongVong.Clear();
            BiTuChoiVong.Clear();
            return KetQuaReset;
        }

        public Task<AutoRunResult> RunAutoVideoAsync(
            long accountId,
            Action<string>? onProgress,
            CancellationToken ct = default,
            int soTienTrinh = 1,
            int? soSpMoiTienTrinh = null,
            IReadOnlyCollection<string>? chiChayKhoaShop = null)
        {
            LuotVideo.Add((accountId, soTienTrinh, soSpMoiTienTrinh));
            ChiChayKhoaShops.Add(chiChayKhoaShop);
            Token = ct;
            onProgress?.Invoke("Đang mở list shop…");
            return Cho?.Task ?? Task.FromResult(KetQua);
        }

        public Task<MoShopResult> QueryAsync(MoShopRequest request, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<MoShopResult> OpenAsync(MoShopRequest request, Action<string>? onProgress, CancellationToken ct = default)
            => Task.FromResult(MoShopResult.Local(MoShopCodes.NotRunning, ""));
        public Task<bool> MoTrangAsync(string url, long sellerShopId, CancellationToken ct = default) => Task.FromResult(false);
        public IReadOnlyList<AutoAccount> ListAccounts() => [];
        public long? DefaultAccountId => null;
        public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default)
            => Task.FromResult(new AutoRunResult(false, ""));
        public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default, int soTienTrinh = 1, int? soSpMoiTienTrinh = null)
            => Task.FromResult(new AutoRunResult(false, ""));
        public void CloseListShop() => Dong++;
        public bool CoCuaSoListShop => false;
        public event Action? CuaSoListShopDoi { add { } remove { } }
    }
}
