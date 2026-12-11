using Shopee.ProductMan.XemLane;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Shopee.Suite.Infrastructure;
using Shopee.Suite.ViewModels;
using Shopee.Upload.Services;
using XuLyDonShopee.Core.Services;

namespace Shopee.Suite.Tests;

/// <summary>
/// Nhóm ribbon "Tự động" của tab Product Man (plan 2026-12-10): ô chọn tài khoản + 6 nút, bật/tắt theo đang chạy, xác nhận xoá bản nháp MỘT lần, kiểm Product Man sẵn sàng cho Gắn video, móc sang module check đơn.
/// Test factory / lớp mỏng như <see cref="RibbonKmTests"/> — dựng cả <c>ShellViewModel</c> là khởi động module + database thật.
/// </summary>
public class RibbonTuDongTests
{
    private sealed class LenhGia : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { }
    }

    private sealed class AutoGia : IAutoProductMan
    {
        public List<AutoAccount> Acc { get; } = [new(1, "a@mail.com"), new(2, "b@mail.com")];
        public long? Mac { get; set; } = 2;
        public List<(long Id, AutoJob Job)> Chay { get; } = [];
        public List<long> Mo { get; } = [];
        public int Dong;
        public TaskCompletionSource<AutoRunResult>? Cho { get; set; }

        public IReadOnlyList<AutoAccount> ListAccounts() => Acc;
        public long? DefaultAccountId => Mac;
        public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct = default)
        {
            Mo.Add(accountId);
            return Cho?.Task ?? Task.FromResult(new AutoRunResult(true, "Đã mở list shop."));
        }
        public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default)
        {
            Chay.Add((accountId, job));
            return Cho?.Task ?? Task.FromResult(new AutoRunResult(true, "xong"));
        }
        public void CloseListShop() => Dong++;
        public bool Co { get; set; }
        public bool CoCuaSoListShop => Co;
        public event Action? CuaSoListShopDoi;
        public void Phat() => CuaSoListShopDoi?.Invoke();
        public bool XoaTuDong { get; set; }
        public bool DangXoaSpTuDong => XoaTuDong;
        public event Action<AutoDeleteLiveStatus>? AutoDeleteLiveStatusChanged;
        public void PhatXoa(AutoDeleteLiveStatus s) => AutoDeleteLiveStatusChanged?.Invoke(s);
    }

    private static (AutoProductManRibbon R, AutoGia A, List<string> Hoi, List<string> Bao) Dung(bool dongY = true, Func<AutoJob, string?>? kiem = null)
    {
        var a = new AutoGia();
        var hoi = new List<string>();
        var bao = new List<string>();
        var r = new AutoProductManRibbon(a, (cau, tieuDe) => { hoi.Add(cau); return Task.FromResult(dongY); }, kiem, bao.Add);
        return (r, a, hoi, bao);
    }

    // ═════════════ factory nhóm ═════════════

    [Fact]
    public void TaoNhomTuDong_DungTen_OChonTruoc_SauDoSauNut_DungThuTuVaCommand()
    {
        var combo = new RibbonComboItem("Tài khoản");
        var l = Enumerable.Range(0, 6).Select(_ => new LenhGia()).ToArray();

        var nhom = AutoProductManRibbon.TaoNhomTuDong(combo, l[0], l[1], l[2], l[3], l[4], l[5]);

        Assert.Equal("Tự động", nhom.Title);
        Assert.Same(combo, nhom.Items[0]);
        var nut = nhom.Items.Skip(1).Cast<RibbonActionItem>().ToList();
        Assert.Equal(new[] { "Mở list shop", "Đồng bộ", "Gắn video", "Xoá bản nháp", "Dừng", "Đóng list shop" }, nut.Select(n => n.Title).ToArray());
        for (var i = 0; i < 6; i++) { Assert.Same(l[i], nut[i].Command); }
        Assert.True(nhom.IsEnabled);
    }

    [Fact]
    public void TaoNhomTuDong_CoDongTrangThaiCuoiNhom_VaNhanTrangThaiLanXemHienRa()
    {
        var (r, _, _, _) = Dung();
        Assert.Same(r.TrangThaiItem, r.Group.Items[^1]);
        Assert.IsType<RibbonTextItem>(r.Group.Items[^1]);

        r.NhanTrangThaiLanXem("Đang mở list shop trên hồ sơ riêng — vài phút...");
        Assert.Equal("Đang mở list shop trên hồ sơ riêng — vài phút...", r.TrangThaiItem.Text);
        Assert.Equal(r.TrangThaiItem.Text, r.TrangThaiItem.ToolTip);

        r.NhanTrangThaiLanXem("   ");   // rỗng KHÔNG xoá câu đang có
        Assert.Equal("Đang mở list shop trên hồ sơ riêng — vài phút...", r.TrangThaiItem.Text);
    }

    [Fact]
    public async Task TienDoCuaLuot_VaTongKet_CungHienOODongTrangThai()
    {
        var (r, a, _, _) = Dung();
        await r.DongBoCommand.ExecuteAsync(null);
        Assert.Equal("xong", r.TrangThaiItem.Text);
    }

    [Fact]
    public void MainWindowXaml_CoDataTemplateChoRibbonTextItem()
    {
        var dir = AppContext.BaseDirectory;
        string? xaml = null;
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
        {
            var f = Path.Combine(d.FullName, "app", "Shopee.App", "MainWindow.xaml");
            if (File.Exists(f)) { xaml = File.ReadAllText(f); break; }
        }
        Assert.NotNull(xaml);
        Assert.Contains("DataType=\"{x:Type vm:RibbonTextItem}\"", xaml);
    }

    [StaFact]
    public void TaoNhomTuDong_MoiIconTraRaHinhThat()
    {
        var app = System.Windows.Application.Current ?? new System.Windows.Application();
        var uri = new Uri("pack://application:,,,/ShopeeSuite;component/Themes/Icons.xaml", UriKind.Absolute);
        if (!app.Resources.MergedDictionaries.Any(d => d.Source == uri))
        {
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = uri });
        }
        var l = new LenhGia();
        var nhom = AutoProductManRibbon.TaoNhomTuDong(new RibbonComboItem("x"), l, l, l, l, l, l);
        Assert.All(nhom.Items.OfType<RibbonActionItem>(), n => Assert.NotNull(n.Icon));
    }

    [Fact]
    public void ComboItem_SetOptions_GiuLuaChonCu_KhongThiLayUuTien_KhongCoThiTrong()
    {
        var c = new RibbonComboItem("t");
        c.SetOptions([new RibbonChoice(1L, "a"), new RibbonChoice(2L, "b")], 2L);
        Assert.Equal(2L, c.SelectedValue);
        c.Selected = c.Options[0];
        c.SetOptions([new RibbonChoice(1L, "a"), new RibbonChoice(3L, "c")], 3L);   // 1 còn ⇒ giữ
        Assert.Equal(1L, c.SelectedValue);
        c.SetOptions([new RibbonChoice(3L, "c")], 9L);                              // 1 mất, ưu tiên 9 không có ⇒ trống
        Assert.Null(c.SelectedValue);
        c.SetOptions([new RibbonChoice(3L, "c")], 3L);
        Assert.Equal(3L, c.SelectedValue);
    }

    // ═════════════ lớp mỏng ═════════════

    [Fact]
    public void MacDinh_LaTaiKhoanDangChonBenCheckDon_VaNutBamDuoc()
    {
        var (r, _, _, _) = Dung();
        Assert.Equal(2L, r.TaiKhoan.SelectedValue);
        Assert.Equal(2, r.TaiKhoan.Options.Count);
        Assert.True(r.DongBoCommand.CanExecute(null));
        Assert.True(r.MoListShopCommand.CanExecute(null));
        Assert.False(r.DongListShopCommand.CanExecute(null));   // chưa có cửa sổ list shop ⇒ nút tắt
        Assert.False(r.DungCommand.CanExecute(null));   // chưa chạy
    }

    [Fact]
    public void KhongCoTaiKhoan_MoiNutViecTat()
    {
        var a = new AutoGia { Mac = null };
        a.Acc.Clear();
        var r = new AutoProductManRibbon(a, (_, _) => Task.FromResult(true));
        Assert.Null(r.TaiKhoan.SelectedValue);
        Assert.False(r.DongBoCommand.CanExecute(null));
        Assert.False(r.GanVideoCommand.CanExecute(null));
        Assert.False(r.XoaNhapCommand.CanExecute(null));
        Assert.False(r.MoListShopCommand.CanExecute(null));
    }

    [Fact]
    public async Task BamDongBo_ChayDungTaiKhoanDaChon_KhongHoiXacNhan()
    {
        var (r, a, hoi, _) = Dung();
        r.TaiKhoan.Selected = r.TaiKhoan.Options[0];

        await r.DongBoCommand.ExecuteAsync(null);

        Assert.Equal([(1L, AutoJob.Sync)], a.Chay);
        Assert.Empty(hoi);
        Assert.False(r.DangChay);
    }

    [Fact]
    public void DongListShop_ChiBatKhiCoCuaSo_TheoSuKienCuaSoDoi_KeCaNguoiDungTuDongBrave()
    {
        var (r, a, _, _) = Dung();
        var doi = 0;
        r.DongListShopCommand.CanExecuteChanged += (_, _) => doi++;
        Assert.False(r.DongListShopCommand.CanExecute(null));

        a.Co = true; a.Phat();                         // cửa sổ mở
        Assert.True(r.DongListShopCommand.CanExecute(null));
        Assert.True(doi >= 1);

        var truoc = doi;
        a.Co = false; a.Phat();                        // người dùng tự đóng Brave (process exit) hoặc sau CloseListShop
        Assert.False(r.DongListShopCommand.CanExecute(null));
        Assert.True(doi > truoc);
        Assert.Contains("đóng", r.TrangThai, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SuKienCuaSoDoi_TuLuongNen_DuocChuyenVeUiThread()
    {
        var a = new AutoGia();
        var hang = new List<Action>();
        var r = new AutoProductManRibbon(a, (_, _) => Task.FromResult(true), veUi: hang.Add);
        var doi = 0;
        r.DongListShopCommand.CanExecuteChanged += (_, _) => doi++;

        a.Co = true;
        a.Phat();
        Assert.Equal(0, doi);          // chưa chạy trên UI thread thì chưa notify
        Assert.Single(hang);
        hang[0]();
        Assert.Equal(1, doi);
        Assert.True(r.DongListShopCommand.CanExecute(null));
    }

    [Fact]
    public async Task DongListShop_SauKhiBam_NutTatKhiHostBaoDong()
    {
        var (r, a, _, _) = Dung();
        a.Co = true; a.Phat();
        Assert.True(r.DongListShopCommand.CanExecute(null));
        r.DongListShopCommand.Execute(null);
        Assert.Equal(1, a.Dong);
        a.Co = false; a.Phat();                        // host phát sự kiện sau khi giết Brave
        Assert.False(r.DongListShopCommand.CanExecute(null));
        await r.MoListShopCommand.ExecuteAsync(null);  // vẫn mở lại được
        Assert.Equal([2L], a.Mo);
    }

    [Fact]
    public async Task BamGanVideo_ChayVideo_VaMoListShopGoiDungHam()
    {
        var (r, a, _, _) = Dung();
        await r.GanVideoCommand.ExecuteAsync(null);
        await r.MoListShopCommand.ExecuteAsync(null);
        Assert.Equal([(2L, AutoJob.Video)], a.Chay);
        Assert.Equal([2L], a.Mo);
        r.DongListShopCommand.Execute(null);
        Assert.Equal(1, a.Dong);
    }

    [Fact]
    public async Task XoaNhap_HoiXacNhanMotLan_NeuRoTaiKhoanVaKhongHoanTac_HuyThiKhongMoGi()
    {
        var (r, a, hoi, _) = Dung(dongY: false);
        await r.XoaNhapCommand.ExecuteAsync(null);

        var cau = Assert.Single(hoi);
        Assert.Contains("b@mail.com", cau);
        Assert.Contains("TOÀN BỘ", cau);
        Assert.Contains("MỌI shop", cau);
        Assert.Contains("KHÔNG thể hoàn tác", cau);
        Assert.Empty(a.Chay);
        Assert.Empty(a.Mo);
        Assert.Equal(0, a.Dong);
        Assert.False(r.DangChay);

        var (r2, a2, hoi2, _) = Dung(dongY: true);
        await r2.XoaNhapCommand.ExecuteAsync(null);
        Assert.Single(hoi2);
        Assert.Equal([(2L, AutoJob.DeleteDrafts)], a2.Chay);
    }

    [Fact]
    public async Task DangChay_MoiNutTatTruDung_DungHuyVaDongListShop_XongThiBatLai()
    {
        var (r, a, _, _) = Dung();
        a.Cho = new TaskCompletionSource<AutoRunResult>();

        var chay = r.DongBoCommand.ExecuteAsync(null);
        Assert.True(r.DangChay);
        Assert.False(r.DongBoCommand.CanExecute(null));
        Assert.False(r.GanVideoCommand.CanExecute(null));
        Assert.False(r.XoaNhapCommand.CanExecute(null));
        Assert.False(r.MoListShopCommand.CanExecute(null));
        Assert.False(r.DongListShopCommand.CanExecute(null));
        Assert.True(r.DungCommand.CanExecute(null));

        // Bấm thêm một việc khi đang chạy (đường tắt qua Execute): không chạy lượt thứ hai.
        await r.GanVideoCommand.ExecuteAsync(null);
        Assert.Single(a.Chay);

        r.DungCommand.Execute(null);
        Assert.Equal(1, a.Dong);
        a.Cho.SetResult(new AutoRunResult(true, "Đã dừng."));
        await chay;

        Assert.False(r.DangChay);
        Assert.True(r.DongBoCommand.CanExecute(null));
        Assert.False(r.DungCommand.CanExecute(null));
        Assert.Equal("Đã dừng.", r.TrangThai);
    }

    [Fact]
    public async Task GanVideo_ProductManChuaSanSang_BiTuChoiVoiCauMoi_KhongNhacAppShopeeUpload_KhongChay()
    {
        var (r, a, _, bao) = Dung(kiem: job => job == AutoJob.Video ? ShellViewModel.KiemSanSangGanVideo(false) : null);

        await r.GanVideoCommand.ExecuteAsync(null);
        await r.DongBoCommand.ExecuteAsync(null);

        var cau = Assert.Single(bao);
        Assert.Contains("Product Man chưa sẵn sàng", cau);
        Assert.Contains("17890", cau);
        Assert.DoesNotContain("Shopee Upload", cau);
        Assert.Equal([(2L, AutoJob.Sync)], a.Chay);          // chỉ Đồng bộ chạy; Gắn video bị chặn
        Assert.Null(ShellViewModel.KiemSanSangGanVideo(true));
    }

    [Fact]
    public async Task ViecBiTuChoi_BaoLyDo_VaNhaTrangThaiDangChay()
    {
        var a = new AutoGia { Cho = new TaskCompletionSource<AutoRunResult>() };
        var bao = new List<string>();
        var r = new AutoProductManRibbon(a, (_, _) => Task.FromResult(true), null, bao.Add);
        a.Cho.SetResult(new AutoRunResult(false, "Đang chạy một việc khác."));

        await r.DongBoCommand.ExecuteAsync(null);

        Assert.Empty(bao);                                                  // host đã ghi lý do vào log Product Man: ribbon không báo lần hai
        Assert.Equal("Đang chạy một việc khác.", r.TrangThai);
        Assert.False(r.DangChay);
    }

    // ═════════════ móc sang module check đơn ═════════════

    [Fact]
    public void ViecCuaModule_AnhXaDuBaViec()
    {
        Assert.Equal(ViecQuanLySp.DongBo, XemLaneHost.ViecCuaModule(AutoJob.Sync));
        Assert.Equal(ViecQuanLySp.Video, XemLaneHost.ViecCuaModule(AutoJob.Video));
        Assert.Equal(ViecQuanLySp.XoaNhap, XemLaneHost.ViecCuaModule(AutoJob.DeleteDrafts));
    }

    private sealed class AutoNoiGia : IAutoProductMan
    {
        public List<string> Goi { get; } = new();
        public IReadOnlyList<AutoAccount> ListAccounts() => [new AutoAccount(5, "x")];
        public long? DefaultAccountId => 5;
        public Task<AutoRunResult> OpenListShopAsync(long accountId, CancellationToken ct) { Goi.Add("open" + accountId); return Task.FromResult(new AutoRunResult(true, "m")); }
        public Task<AutoRunResult> RunAutoAsync(long accountId, AutoJob job, Action<string>? onProgress, CancellationToken ct = default) { Goi.Add($"run{accountId}:{job}"); return Task.FromResult(new AutoRunResult(true, "r")); }
        public void CloseListShop() => Goi.Add("close");
        public bool CoCuaSoListShop => false;
        public event Action? CuaSoListShopDoi { add { } remove { } }
    }

    [Fact]
    public async Task InProcessMoCuaSoXem_PhanTuDong_ChuyenThangSangMoc_KhongCoMocThiBiTuChoi()
    {
        var auto = new AutoNoiGia();
        var xem = new InProcessMoCuaSoXem(null!, (_, _) => Task.FromResult(false), auto);

        Assert.Equal(5, xem.ListAccounts().Single().Id);
        Assert.Equal(5L, xem.DefaultAccountId);
        await xem.OpenListShopAsync(5);
        await xem.RunAutoAsync(5, AutoJob.DeleteDrafts, null);
        xem.CloseListShop();
        Assert.Equal(new[] { "open5", "run5:DeleteDrafts", "close" }, auto.Goi);

        var trong = new InProcessMoCuaSoXem(null!, (_, _) => Task.FromResult(false));
        Assert.Empty(trong.ListAccounts());
        Assert.False((await trong.RunAutoAsync(5, AutoJob.Sync, null)).Started);
        trong.CloseListShop();
    }

    // ═════════════ Vòng sửa phản biện (2026-12-10) ═════════════

    private sealed class HopThoaiGia : Shopee.Suite.Services.IDialogService
    {
        public List<(string Text, string Caption, bool MacDinhKhong)> Hoi { get; } = [];
        public Task<bool> ConfirmAsync(string text, string caption = "", Shopee.Suite.Services.DialogIcon icon = Shopee.Suite.Services.DialogIcon.Question, bool macDinhKhong = false)
        {
            Hoi.Add((text, caption, macDinhKhong));
            return Task.FromResult(false);
        }
        public Task InfoAsync(string text, string caption = "", Shopee.Suite.Services.DialogIcon icon = Shopee.Suite.Services.DialogIcon.Info) => Task.CompletedTask;
        public void Notify(string text, string caption = "", Shopee.Suite.Services.DialogIcon icon = Shopee.Suite.Services.DialogIcon.Info) { }
    }

    [Fact]
    public async Task L_a_XacNhanXoaNhap_DiQuaHopThoaiVoiNutMacDinhLaKhong()
    {
        var cu = Dialogs.Service;
        var gia = new HopThoaiGia();
        Dialogs.Service = gia;
        try
        {
            var a = new AutoGia();
            var r = new AutoProductManRibbon(a, AutoProductManRibbon.HoiXacNhanPhaHuy);
            await r.XoaNhapCommand.ExecuteAsync(null);
            var hoi = Assert.Single(gia.Hoi);
            Assert.True(hoi.MacDinhKhong, "hộp xác nhận xoá bản nháp phải mặc định 'Không' (Enter không đồng ý)");
            Assert.Equal("Xoá bản nháp", hoi.Caption);
            Assert.Empty(a.Chay);                                  // hộp trả false (Không) ⇒ không chạy gì
        }
        finally { Dialogs.Service = cu; }
    }

    [Fact]
    public void L_a_ShellDungHoiXacNhanPhaHuy_VaDialogsKhacKhongDoiMacDinh()
    {
        var shell = File.ReadAllText(NguonApp("ViewModels", "ShellViewModel.cs"));
        Assert.Contains("xacNhan: AutoProductManRibbon.HoiXacNhanPhaHuy", shell);
        var dlg = File.ReadAllText(NguonApp("Services", "IDialogService.cs"));
        Assert.Contains("bool macDinhKhong = false", dlg);         // mặc định false: các hộp xác nhận khác giữ nguyên "Có" là mặc định
        var msg = File.ReadAllText(NguonApp("MessageDialog.xaml.cs"));
        Assert.Contains("isDefault: macDinhKhong, isCancel: true", msg);
        Assert.Contains("isDefault: !macDinhKhong", msg);
    }

    private static string NguonApp(params string[] phan)
    {
        var d = AppContext.BaseDirectory;
        while (d is not null && !File.Exists(Path.Combine(d, "ShopeeTools.sln"))) d = Path.GetDirectoryName(d);
        return Path.Combine(new[] { d!, "app", "Shopee.App" }.Concat(phan).ToArray());
    }

    [Fact]
    public async Task L_b_DangChayTuDong_LaLyDoHoanCapNhatTuXa_XongThiHetChan()
    {
        Assert.Null(AutoProductManRibbon.LyDoHoanCapNhat(false));
        Assert.Contains("Product Man đang chạy tự động", AutoProductManRibbon.LyDoHoanCapNhat(true));

        var (r, a, _, _) = Dung();
        a.Cho = new TaskCompletionSource<AutoRunResult>();
        var chay = r.DongBoCommand.ExecuteAsync(null);
        Assert.Contains("đang chạy tự động", AutoProductManRibbon.LyDoHoanCapNhat(r.DangChay));
        a.Cho.SetResult(new AutoRunResult(true, "xong"));
        await chay;
        Assert.Null(AutoProductManRibbon.LyDoHoanCapNhat(r.DangChay));
    }

    [Fact]
    public void L_b_GopLyDoHoanCapNhat_ThuTuUuTien_VaShellNoiVaoUpdateGate()
    {
        Assert.Equal("pm", ShellViewModel.GopLyDoHoanCapNhat("pm", "auto", "hv"));
        Assert.Equal("auto", ShellViewModel.GopLyDoHoanCapNhat(null, "auto", "hv"));
        Assert.Equal("hv", ShellViewModel.GopLyDoHoanCapNhat(null, null, "hv"));
        Assert.Null(ShellViewModel.GopLyDoHoanCapNhat(null, null, null));
        var shell = File.ReadAllText(NguonApp("ViewModels", "ShellViewModel.cs"));
        Assert.Contains("UpdateGate.RemoteBlocker = () => GopLyDoHoanCapNhat(ProductMan.UpdateBlockReason, _autoRibbon is { } ar ? AutoProductManRibbon.LyDoHoanCapNhat(ar.DangChay || ar.XoaTuDongDangChay) : null, Harvest!.UpdateBlockReason);", shell);
    }

    [Fact]
    public void L_d_TaiKhoanDaChonBiXoa_LamMoiBoChon_NutViecTat_VaShellNgheDanhSachDoi()
    {
        var (r, a, _, _) = Dung();
        r.TaiKhoan.Selected = r.TaiKhoan.Options[0];               // chọn tài khoản 1
        Assert.True(r.DongBoCommand.CanExecute(null));
        a.Acc.RemoveAll(x => x.Id == 1);                           // tài khoản 1 bị xoá bên check đơn
        a.Mac = null;

        r.LamMoiTaiKhoan();

        Assert.Null(r.TaiKhoan.SelectedValue);
        Assert.False(r.DongBoCommand.CanExecute(null));
        Assert.False(r.XoaNhapCommand.CanExecute(null));
        Assert.False(r.MoListShopCommand.CanExecute(null));
        var shell = File.ReadAllText(NguonApp("ViewModels", "ShellViewModel.cs"));
        Assert.Contains("ordersVm.AccountsVm.DanhSachTaiKhoanDoi += () => _autoRibbon?.LamMoiTaiKhoan();", shell);
    }

    [Fact]
    public async Task MoListShopChuaMo_BaoLyDoRaNguoiDung_KhongGiaVoDaMo()
    {
        // Hook trả Started=false (vd cửa sổ xem đang bận): ribbon đặt đúng câu lý do ở dòng trạng thái (host ghi log), không coi là đã mở.
        var a = new AutoGia { Cho = new TaskCompletionSource<AutoRunResult>() };
        var bao = new List<string>();
        var r = new AutoProductManRibbon(a, (_, _) => Task.FromResult(true), null, bao.Add);
        a.Cho.SetResult(new AutoRunResult(false, "Cửa sổ xem đang bận (Tự động Product Man — Đồng bộ SP)"));
        await r.MoListShopCommand.ExecuteAsync(null);
        Assert.Empty(bao);                                   // host đã ghi lý do vào log Product Man: ribbon KHÔNG báo lần hai
        Assert.Equal("Cửa sổ xem đang bận (Tự động Product Man — Đồng bộ SP)", r.TrangThai);
    }

    [Fact]
    public void DungBat_KhiHostTuXoaSpDangChay_KhongCanLuotCuaRibbon_VaDungDongListShop()
    {
        var (r, a, _, _) = Dung();
        Assert.False(r.DungCommand.CanExecute(null));
        var doi = 0;
        r.DungCommand.CanExecuteChanged += (_, _) => doi++;

        a.XoaTuDong = true;                                      // lượt tự xoá do HOST tự chạy (nhịp nền / sau khi tạo yêu cầu): ribbon không có DangChay
        a.PhatXoa(new AutoDeleteLiveStatus("Bắt đầu tự xoá SP đang bán của 1 shop...", false));
        Assert.False(r.DangChay);
        Assert.True(r.DungCommand.CanExecute(null));
        Assert.True(doi > 0);

        r.DungCommand.Execute(null);                             // cùng đường Dừng của host (CloseListShop ⇒ ghi dấu "người dùng Dừng" theo yêu cầu)
        Assert.Equal(1, a.Dong);

        a.XoaTuDong = false;
        a.PhatXoa(new AutoDeleteLiveStatus("Xong", true));
        Assert.False(r.DungCommand.CanExecute(null));
    }

    [Fact]
    public void ShellBaoCauTuDong_CoProductMan_VaoLog_KhongHopThoai_MainNull_ThiHopThoai()
    {
        var hop = new List<string>();
        var nguon = File.ReadAllText(NguonApp("ViewModels", "ShellViewModel.cs"));
        Assert.Contains("thongBao: cau => BaoCauTuDong(ProductMan.Tab.Main, cau,", nguon);      // dây nối thật của Shell dùng đúng hàm này

        ShellViewModel.BaoCauTuDong(null, "lý do A", hop.Add);                                  // Product Man bị chặn / chưa khởi động
        Assert.Equal(["lý do A"], hop);

        var hang = new List<Action>();
        var dir = Path.Combine(Path.GetTempPath(), "shopee-pm-shell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new Shopee.Core.MassUpload.Seller.SellerAccountStore(Path.Combine(dir, "a.json"), Path.Combine(dir, "p"));
            var vm = new Shopee.Upload.MainViewModel(store, hang.Add, _ => true, showBrowserFeatures: false);
            hang.Clear();
            ShellViewModel.BaoCauTuDong(vm, "lý do B", hop.Add);
            foreach (var h in hang.ToArray()) h();
            Assert.Equal(["lý do A"], hop);                                                     // có Product Man: KHÔNG hộp thoại
            Assert.Contains("[Tự động] lý do B", vm.LogText);
        }
        finally { try { File.Delete(Path.Combine(dir, "a.json")); } catch { } try { Directory.Delete(dir); } catch { } }
    }
}
