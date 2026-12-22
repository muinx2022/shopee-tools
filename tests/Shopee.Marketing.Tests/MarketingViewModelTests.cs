using System;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace Shopee.Marketing.Tests;

public sealed class MarketingViewModelTests
{
    [Fact]
    public void NapTaiKhoan_VaBang4Cot_HienThiDungSoLieuTheoNgay()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("mkt@shop.vn");
        svc.Results.UpsertShops(acc.Id, new[]
        {
            new ShopListItem("101", "Shop Một", "shop1"),
            new ShopListItem("102", "Shop Hai", "shop2"),
        });
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        svc.Results.CongSoSanPhamChuongTrinh(acc.Id, "shop1", today, LoaiChuongTrinh.ChuongTrinhShop, 15);
        svc.Results.CongSoSanPhamChuongTrinh(acc.Id, "shop1", today, LoaiChuongTrinh.Combo, 6);
        svc.Results.CongSoSanPhamChuongTrinh(acc.Id, "shop2", today, LoaiChuongTrinh.FlashSale, 10);

        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        Assert.Single(vm.Accounts);
        Assert.NotNull(vm.SelectedRow);
        Assert.Equal(2, vm.ShopRows.Count);

        var r1 = vm.ShopRows[0];
        Assert.Equal("Shop Một", r1.ShopName);
        Assert.Equal("15", r1.KmHienThi);
        Assert.True(r1.ShowTickKm);
        Assert.Equal("6", r1.ComboHienThi);
        Assert.True(r1.ShowTickCombo);
        Assert.Equal("—", r1.FlashHienThi);
        Assert.False(r1.ShowTickFlash);

        var r2 = vm.ShopRows[1];
        Assert.Equal("Shop Hai", r2.ShopName);
        Assert.Equal("—", r2.KmHienThi);
        Assert.Equal("10", r2.FlashHienThi);
        Assert.True(r2.ShowTickFlash);
    }

    [Fact]
    public void KiemTraSangNgay_KeoNgayKhiDangXemHomNay_GiuNguyenKhiXemNgayCu()
    {
        using var svc = new FakeMarketingServices();
        svc.ThemTaiKhoan("mkt@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var homNay = new DateTime(2026, 12, 15, 23, 59, 0);
        host.GioHienTai = () => homNay;

        using var vm = new MarketingViewModel(svc, host);
        Assert.Equal(new DateTime(2026, 12, 15), vm.ResultDate.Date);

        // Qua nửa đêm -> tự sang ngày mới
        Assert.True(vm.KiemTraSangNgay(new DateTime(2026, 12, 16, 0, 1, 0)));
        Assert.Equal(new DateTime(2026, 12, 16), vm.ResultDate.Date);

        // Người dùng chọn ngày cũ -> qua nửa đêm hôm sau KHÔNG giật khỏi tay họ
        vm.ResultDate = new DateTimeOffset(new DateTime(2026, 12, 10));
        Assert.False(vm.KiemTraSangNgay(new DateTime(2026, 12, 17, 0, 1, 0)));
        Assert.Equal(new DateTime(2026, 12, 10), vm.ResultDate.Date);
    }

    [Fact]
    public async Task ChonChuongTrinh_VaLichTuDong_DongBoHaiChieuVoiKmConfig()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("auto@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        var bayGio = new DateTime(2026, 12, 15, 10, 0, 0);
        host.GioHienTai = () => bayGio;

        using var vm = new MarketingViewModel(svc, host);
        Assert.Equal("3", vm.SoNgayText);

        vm.ChonKm = true;
        vm.ChonCombo = true;
        vm.ChonFlash = false;
        vm.LichTuDong = true;

        var cf = svc.KmConfig.Get(acc.Id);
        Assert.True(cf.TuDong);
        Assert.True(cf.ComboBat);
        Assert.False(cf.FlashBat);
        Assert.Equal(3, cf.SoNgay);

        var daChay = new List<LoaiChuongTrinh>();
        host.ChayVongTuDongChoTest = (_, loai) =>
        {
            daChay.Add(loai);
            return Task.CompletedTask;
        };
        await host.ChayNhipLichKmAsync(bayGio);
        Assert.Equal(new[] { LoaiChuongTrinh.ChuongTrinhShop }, daChay);

        // Tắt lịch tự động -> tắt cả 3 cờ trong KmConfig, nhưng giữ nguyên 3 dấu tick khi dựng lại VM
        vm.LichTuDong = false;
        var cfOff = svc.KmConfig.Get(acc.Id);
        Assert.False(cfOff.TuDong);
        Assert.False(cfOff.ComboBat);
        Assert.False(cfOff.FlashBat);

        using var vm2 = new MarketingViewModel(svc, host);
        Assert.True(vm2.ChonKm);
        Assert.True(vm2.ChonCombo);
        Assert.False(vm2.ChonFlash);
        Assert.False(vm2.LichTuDong);
        Assert.True(vm2.CanChayDaChon);
    }

    [StaFact]
    public void DungThatMarketingViewVaMarketingAccountDialog_KhongThieuResource()
    {
        var view = new MarketingView();
        view.Measure(new System.Windows.Size(1200, 700));
        view.Arrange(new System.Windows.Rect(0, 0, 1200, 700));
        view.UpdateLayout();

        var dlg = new MarketingAccountDialog(new MarketingAccountDialogViewModel(null));
        dlg.Measure(new System.Windows.Size(480, 500));
        dlg.Arrange(new System.Windows.Rect(0, 0, 480, 500));
        dlg.UpdateLayout();
        dlg.Close();
    }

    [Fact]
    public void SoNgayText_KhongHopLe_KhongGhiDb_VaOnKmConfigChangedKhongXoaChuDangGo()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("val@shop.vn");
        var gocLuc = new DateTime(2026, 12, 10, 8, 0, 0);
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc.Id) with { SoNgay = 4, CfgUpdatedAt = gocLuc });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);
        Assert.Equal("4", vm.SoNgayText);
        var soLanBaoTruoc = svc.SoLanBaoKmConfigDoi;

        foreach (var bad in new[] { "", "0", "abc", "366" })
        {
            vm.SoNgayText = bad;
            Assert.NotNull(vm.LoiChuKy);
            var cf = svc.KmConfig.Get(acc.Id);
            Assert.Equal(4, cf.SoNgay);
            Assert.Equal(gocLuc, cf.CfgUpdatedAt);
            Assert.Equal(soLanBaoTruoc, svc.SoLanBaoKmConfigDoi);
        }

        // Đang lỗi gõ dở ("abc") -> OnKmConfigChanged KHÔNG được ghi đè SoNgayText hoặc xóa LoiChuKy
        vm.SoNgayText = "abc";
        svc.KmConfig.Save(svc.KmConfig.Get(acc.Id) with { SoNgay = 7 });
        var method = typeof(MarketingViewModel).GetMethod(
            "OnKmConfigChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        method!.Invoke(vm, new object[] { acc.Id });
        Assert.Equal("abc", vm.SoNgayText);
        Assert.NotNull(vm.LoiChuKy);

        // Nhập hợp lệ -> xóa lỗi và lưu DB
        vm.SoNgayText = "5";
        Assert.Null(vm.LoiChuKy);
        Assert.Equal(5, svc.KmConfig.Get(acc.Id).SoNgay);
        Assert.Equal(soLanBaoTruoc + 1, svc.SoLanBaoKmConfigDoi);
    }

    [StaFact]
    public void DungThatMarketingView_OMinWidth1024x640_KhongLoi()
    {
        var view = new MarketingView();
        view.Measure(new System.Windows.Size(1024, 640));
        view.Arrange(new System.Windows.Rect(0, 0, 1024, 640));
        view.UpdateLayout();
        Assert.True(view.DesiredSize.Width >= 0);
    }

    [StaFact]
    public void CacNutCamVaNutLog_KhiHover_KhongBiBienThanhNenSangMatChu()
    {
        var view = new MarketingView();
        view.Measure(new System.Windows.Size(1200, 700));
        view.Arrange(new System.Windows.Rect(0, 0, 1200, 700));
        view.UpdateLayout();

        var accDlg = new MarketingAccountDialog(new MarketingAccountDialogViewModel(null));
        var kmDlg = new KmDialog(new KmDialogViewModel());
        try
        {
            var accContent = (System.Windows.FrameworkElement)accDlg.Content;
            accContent.Measure(new System.Windows.Size(480, 500));
            accContent.Arrange(new System.Windows.Rect(0, 0, 480, 500));
            accContent.UpdateLayout();

            var nutKm = new List<System.Windows.Controls.Button>();
            var daGap = new HashSet<System.Windows.DependencyObject>();
            for (var i = 0; i < kmDlg.KmTabs.Items.Count; i++)
            {
                kmDlg.KmTabs.SelectedIndex = i;
                var than = (System.Windows.FrameworkElement)kmDlg.Content;
                than.Measure(new System.Windows.Size(900, 800));
                than.Arrange(new System.Windows.Rect(0, 0, 900, 800));
                than.UpdateLayout();
                foreach (var b in TimTatCaButton(than))
                {
                    if (daGap.Add(b)) { nutKm.Add(b); }
                }
            }

            var nutView = TimTatCaButton(view).ToList();
            var nutAcc = TimTatCaButton(accContent).ToList();

            var cacNutCam = new[]
            {
                TimNutTheoNhan(nutAcc, "Lưu"),
                TimNutTheoNhan(nutView, "▶ Chạy đã chọn"),
                TimNutTheoNhan(nutKm, "Chạy chương trình"),
                TimNutTheoNhan(nutKm, "Chạy Combo"),
                TimNutTheoNhan(nutKm, "Chạy Flash Sale"),
            };

            foreach (var (nhan, btn) in cacNutCam)
            {
                Assert.True(btn.Style != null, $"Nút '{nhan}' phải có Style tự định nghĩa.");
                Assert.NotNull(btn.Template);
                Assert.NotNull(btn.Template.FindName("PART_bd", btn));
                var hoverBorder = btn.Template.FindName("PART_hover", btn) as System.Windows.Controls.Border;
                Assert.NotNull(hoverBorder);
                Assert.False(hoverBorder!.IsHitTestVisible, $"Nút '{nhan}': PART_hover phải có IsHitTestVisible=false.");

                var parentGrid = System.Windows.Media.VisualTreeHelper.GetParent(hoverBorder) as System.Windows.Controls.Grid;
                Assert.NotNull(parentGrid);
                var presenter = parentGrid!.Children.OfType<System.Windows.Controls.ContentPresenter>().FirstOrDefault();
                Assert.NotNull(presenter);
                Assert.True(parentGrid.Children.IndexOf(hoverBorder) < parentGrid.Children.IndexOf(presenter!),
                    $"Nút '{nhan}': PART_hover phải nằm trước ContentPresenter trong Grid.");

                AssertKhongGanButtonHoverBrush(nhan, btn);

                foreach (var prop in new[]
                {
                    System.Windows.UIElement.IsMouseOverProperty,
                    System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty
                })
                {
                    var trigger = TimTriggerDon(btn.Template, prop, true);
                    Assert.True(trigger != null, $"Nút '{nhan}' thiếu trigger {prop.Name}.");

                    Assert.DoesNotContain(trigger!.Setters.OfType<System.Windows.Setter>(),
                        s => s.TargetName == "PART_bd" && s.Property == System.Windows.Controls.Border.BackgroundProperty);

                    var hoverSetter = trigger.Setters.OfType<System.Windows.Setter>()
                        .FirstOrDefault(s => s.TargetName == "PART_hover" && s.Property == System.Windows.Controls.Border.BackgroundProperty);
                    Assert.NotNull(hoverSetter);
                    var scb = Assert.IsType<System.Windows.Media.SolidColorBrush>(hoverSetter!.Value);
                    Assert.True(scb.Color.R == 0 && scb.Color.G == 0 && scb.Color.B == 0 && scb.Color.A > 0 && scb.Color.A < 128,
                        $"Nút '{nhan}' ({prop.Name}): PART_hover.Background phải là đen bán trong suốt, thực tế={scb.Color}.");

                    var fgSetter = trigger.Setters.OfType<System.Windows.Setter>()
                        .FirstOrDefault(s => s.Property == System.Windows.Controls.Control.ForegroundProperty);
                    Assert.NotNull(fgSetter);
                    Assert.Equal(System.Windows.Media.Colors.White,
                        ((System.Windows.Media.SolidColorBrush)fgSetter!.Value).Color);
                }
            }

            var cacNutLog = new[]
            {
                TimNutTheoNhan(nutView, "Copy"),
                TimNutTheoNhan(nutView, "Xóa"),
            };

            foreach (var (nhan, btn) in cacNutLog)
            {
                Assert.True(btn.Style != null, $"Nút log '{nhan}' phải có Style tự định nghĩa.");
                Assert.NotNull(btn.Template);
                Assert.NotNull(btn.Template.FindName("PART_bd", btn));
                AssertKhongGanButtonHoverBrush(nhan, btn);

                var hoverTrigger = TimTriggerDon(btn.Template, System.Windows.UIElement.IsMouseOverProperty, true);
                Assert.True(hoverTrigger != null, $"Nút log '{nhan}' thiếu trigger IsMouseOver.");

                var bgSetter = hoverTrigger!.Setters.OfType<System.Windows.Setter>()
                    .FirstOrDefault(s => s.Property == System.Windows.Controls.Border.BackgroundProperty && s.TargetName == "PART_bd");
                Assert.NotNull(bgSetter);
                Assert.Equal(System.Windows.Media.Color.FromRgb(0x2E, 0x33, 0x3D),
                    ((System.Windows.Media.SolidColorBrush)bgSetter!.Value).Color);

                var fgSetter = hoverTrigger.Setters.OfType<System.Windows.Setter>()
                    .FirstOrDefault(s => s.Property == System.Windows.Controls.Control.ForegroundProperty);
                Assert.NotNull(fgSetter);
                Assert.Equal(System.Windows.Media.Colors.White,
                    ((System.Windows.Media.SolidColorBrush)fgSetter!.Value).Color);

                var pressedTrigger = TimTriggerDon(btn.Template, System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, true);
                Assert.True(pressedTrigger != null, $"Nút log '{nhan}' thiếu trigger IsPressed.");
                var bgPressed = pressedTrigger!.Setters.OfType<System.Windows.Setter>()
                    .FirstOrDefault(s => s.Property == System.Windows.Controls.Border.BackgroundProperty && s.TargetName == "PART_bd");
                Assert.NotNull(bgPressed);
                Assert.Equal(System.Windows.Media.Color.FromRgb(0x3A, 0x40, 0x4D),
                    ((System.Windows.Media.SolidColorBrush)bgPressed!.Value).Color);
            }
        }
        finally
        {
            accDlg.Close();
            kmDlg.Close();
        }
    }

    private static (string Nhan, System.Windows.Controls.Button Nut) TimNutTheoNhan(
        List<System.Windows.Controls.Button> buttons, string nhan)
    {
        var found = buttons.FirstOrDefault(b =>
            string.Equals(b.Content as string, nhan, StringComparison.Ordinal)
            || (b.Content is System.Windows.Controls.TextBlock tb && string.Equals(tb.Text, nhan, StringComparison.Ordinal)));
        Assert.True(found != null, $"Không tìm thấy nút '{nhan}'.");
        return (nhan, found!);
    }

    private static IEnumerable<System.Windows.Controls.Button> TimTatCaButton(System.Windows.DependencyObject root)
    {
        var n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.Button b)
            {
                yield return b;
            }
            foreach (var sub in TimTatCaButton(child))
            {
                yield return sub;
            }
        }
    }

    private static void AssertKhongGanButtonHoverBrush(string nhan, System.Windows.Controls.Button btn)
    {
        foreach (var t in btn.Template.Triggers.OfType<System.Windows.Trigger>())
        {
            foreach (var s in t.Setters.OfType<System.Windows.Setter>())
            {
                if (s.Property != System.Windows.Controls.Control.BackgroundProperty
                    && s.Property != System.Windows.Controls.Border.BackgroundProperty)
                {
                    continue;
                }
                if (s.Value is System.Windows.DynamicResourceExtension dre)
                {
                    var key = dre.ResourceKey?.ToString();
                    Assert.False(key is "ButtonHoverBrush" or "ButtonPressedBrush",
                        $"Nút '{nhan}' không được gán {key} lên Background.");
                }
                else if (s.Value is System.Windows.Media.SolidColorBrush scb)
                {
                    // #FAF8F6 = ButtonHoverBrush, #F2EFEC = ButtonPressedBrush
                    var hex = $"#{scb.Color.R:X2}{scb.Color.G:X2}{scb.Color.B:X2}";
                    Assert.False(hex is "#FAF8F6" or "#F2EFEC",
                        $"Nút '{nhan}' không được gán nền sáng {hex} trong trigger.");
                }
            }
        }
    }

    private static System.Windows.Trigger? TimTriggerDon(
        System.Windows.Controls.ControlTemplate template,
        System.Windows.DependencyProperty property,
        object value)
    {
        return template.Triggers.OfType<System.Windows.Trigger>()
            .FirstOrDefault(t => t.Property == property && Equals(t.Value, value));
    }
}
