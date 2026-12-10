using System;
using System.Collections.Generic;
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
        Assert.True(r.DongListShopCommand.CanExecute(null));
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

        Assert.Equal(["Đang chạy một việc khác."], bao);
        Assert.False(r.DangChay);
    }

    // ═════════════ móc sang module check đơn ═════════════

    [Fact]
    public void ViecCuaModule_AnhXaDuBaViec()
    {
        Assert.Equal(ViecQuanLySp.DongBo, AutoHooks.ViecCuaModule(AutoJob.Sync));
        Assert.Equal(ViecQuanLySp.Video, AutoHooks.ViecCuaModule(AutoJob.Video));
        Assert.Equal(ViecQuanLySp.XoaNhap, AutoHooks.ViecCuaModule(AutoJob.DeleteDrafts));
    }

    [Fact]
    public async Task InProcessMoCuaSoXem_PhanTuDong_ChuyenThangSangMoc_KhongCoMocThiBiTuChoi()
    {
        var goi = new List<string>();
        var hooks = new AutoHooks(
            () => [new AutoAccount(5, "x")], () => 5,
            (id, ct) => { goi.Add("open" + id); return Task.FromResult(new AutoRunResult(true, "m")); },
            (id, job, p, ct) => { goi.Add($"run{id}:{job}"); return Task.FromResult(new AutoRunResult(true, "r")); },
            () => goi.Add("close"));
        var xem = new InProcessMoCuaSoXem(null!, (_, _) => Task.FromResult(false), hooks);

        Assert.Equal(5, xem.ListAccounts().Single().Id);
        Assert.Equal(5L, xem.DefaultAccountId);
        await xem.OpenListShopAsync(5);
        await xem.RunAutoAsync(5, AutoJob.DeleteDrafts, null);
        xem.CloseListShop();
        Assert.Equal(new[] { "open5", "run5:DeleteDrafts", "close" }, goi);

        var trong = new InProcessMoCuaSoXem(null!, (_, _) => Task.FromResult(false));
        Assert.Empty(trong.ListAccounts());
        Assert.False((await trong.RunAutoAsync(5, AutoJob.Sync, null)).Started);
        trong.CloseListShop();
    }
}
