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
        var trigger = template.Triggers.OfType<System.Windows.Trigger>()
            .FirstOrDefault(t => t.Property == property && Equals(t.Value, value));
        return trigger;
    }

    [Fact]
    public void TickNhieuTaiKhoan_DongBoChonTatCa_GiuTickQuaSearch_VaDonKhiXoa()
    {
        using var svc = new FakeMarketingServices();
        var acc1 = svc.ThemTaiKhoan("alpha@shop.vn");
        var acc2 = svc.ThemTaiKhoan("beta@shop.vn");
        var acc3 = svc.ThemTaiKhoan("gamma@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        Assert.Equal(0, vm.SelectedTickCount);
        Assert.False(vm.HasSelectedTicks);
        Assert.Equal(string.Empty, vm.SelectedTickSummary);
        Assert.False(vm.IsAllVisibleSelected);
        Assert.True(vm.CanChonTatCa);
        Assert.False(vm.CanChayCacTaiKhoanDaChon);

        // Tick từng dòng
        vm.Accounts[0].IsSelected = true;
        Assert.Equal(1, vm.SelectedTickCount);
        Assert.True(vm.HasSelectedTicks);
        Assert.Equal("Đã chọn 1/3", vm.SelectedTickSummary);
        Assert.False(vm.IsAllVisibleSelected);
        Assert.True(vm.CanChayCacTaiKhoanDaChon);

        // SearchText ẩn alpha -> giữ tick bền trong bộ nhớ và báo rõ số tick đang ẩn
        vm.SearchText = "beta";
        Assert.Single(vm.Accounts);
        Assert.Equal(acc2.Id, vm.Accounts[0].Id);
        Assert.Equal(0, vm.SelectedTickCount);
        Assert.Equal(1, vm.HiddenTickCount);
        Assert.True(vm.HasSelectedTicks);
        Assert.Equal("+1 đã chọn đang ẩn", vm.SelectedTickSummary);
        Assert.False(vm.IsAllVisibleSelected);
        Assert.False(vm.CanChayCacTaiKhoanDaChon);

        // IsAllVisibleSelected set true -> chỉ tick các dòng đang hiển thị (beta), báo "(+1 ẩn)"
        vm.IsAllVisibleSelected = true;
        Assert.Equal(1, vm.SelectedTickCount);
        Assert.Equal(1, vm.HiddenTickCount);
        Assert.Equal("Đã chọn 1/1 (+1 ẩn)", vm.SelectedTickSummary);
        Assert.True(vm.IsAllVisibleSelected);
        Assert.True(vm.Accounts[0].IsSelected);

        // Xóa search -> cả alpha (nhớ từ trước) lẫn beta đều còn tick, không còn tick ẩn
        vm.SearchText = string.Empty;
        Assert.Equal(3, vm.Accounts.Count);
        Assert.Equal(2, vm.SelectedTickCount);
        Assert.Equal(0, vm.HiddenTickCount);
        Assert.True(vm.Accounts.First(r => r.Id == acc1.Id).IsSelected);
        Assert.True(vm.Accounts.First(r => r.Id == acc2.Id).IsSelected);
        Assert.False(vm.Accounts.First(r => r.Id == acc3.Id).IsSelected);
        Assert.Equal("Đã chọn 2/3", vm.SelectedTickSummary);

        // ChonTatCaCommand lần 1: tick hết cả 3; lần 2: bỏ hết cả 3
        vm.ChonTatCaCommand.Execute(null);
        Assert.Equal(3, vm.SelectedTickCount);
        Assert.True(vm.IsAllVisibleSelected);
        Assert.Equal("Đã chọn 3/3", vm.SelectedTickSummary);

        vm.ChonTatCaCommand.Execute(null);
        Assert.Equal(0, vm.SelectedTickCount);
        Assert.False(vm.IsAllVisibleSelected);
        Assert.False(vm.HasSelectedTicks);

        // IsAllVisibleSelected = false khi đang tick 1 vài dòng -> bỏ hết
        vm.Accounts[0].IsSelected = true;
        vm.Accounts[2].IsSelected = true;
        vm.IsAllVisibleSelected = false;
        Assert.Equal(0, vm.SelectedTickCount);

        // Xóa tài khoản đang tick -> dọn sạch khỏi _tickedAccountIds
        vm.Accounts[0].IsSelected = true;
        vm.SelectedRow = vm.Accounts[0];
        vm.XacNhan = (_, _) => true;
        vm.XoaTaiKhoanCommand.Execute(null);
        Assert.Equal(2, vm.Accounts.Count);
        Assert.Equal(0, vm.SelectedTickCount);
        Assert.False(vm.CanChayCacTaiKhoanDaChon);
    }

    [Fact]
    public async Task ChayCacTaiKhoanDaChonCommand_CanhBaoKhiChuaTickMuc_VaChayDungThuTu()
    {
        using var svc = new FakeMarketingServices();
        var acc1 = svc.ThemTaiKhoan("one@shop.vn");
        var acc2 = svc.ThemTaiKhoan("two@shop.vn");
        svc.SaveSelection(new MarketingChonChay(acc1.Id, false, false, false, false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, false, false, false, false));

        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        var thongBao = new List<(string Msg, string Title, bool IsError)>();
        vm.ThongBao = (m, t, e) => thongBao.Add((m, t, e));

        vm.Accounts[0].IsSelected = true;
        vm.Accounts[1].IsSelected = true;

        var daMo = new List<string>();
        bool? canChayNhieuTrongLucChay = null;
        bool? canChayDonTrongLucChay = null;
        host.ThanChayKm = (_, login, ts, _, _, _) =>
        {
            canChayNhieuTrongLucChay = vm.CanChayCacTaiKhoanDaChon;
            canChayDonTrongLucChay = vm.CanChayDaChon;
            daMo.Add($"{login.User}:KM:{ts.PhanTram}");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };
        host.ThanChayCombo = (_, login, ts, _, _, _) =>
        {
            daMo.Add($"{login.User}:Combo:{ts.Giam}");
            return Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));
        };

        // Chưa acc nào tick chương trình -> cảnh báo qua ThongBao, không mở Brave
        await vm.ChayCacTaiKhoanDaChonCommand.ExecuteAsync(null);
        var tb = Assert.Single(thongBao);
        Assert.True(tb.IsError);
        Assert.Contains("chưa tick chương trình", tb.Msg, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(daMo);

        // Thiết lập chương trình riêng cho từng acc -> chạy đúng thứ tự hiển thị
        svc.SaveSelection(new MarketingChonChay(acc1.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, ChonKm: false, ChonCombo: true, ChonFlash: false, LichTuDong: false));
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc1.Id) with { PhanTram = 18 });
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc2.Id) with { ComboLoai = 2, ComboMuaSl = 2, ComboGiam = 22, ComboGioiHan = 30 });
        vm.SelectedRow = vm.Accounts[0];
        vm.ChonKm = true;
        Assert.True(vm.CanChayCacTaiKhoanDaChon);
        Assert.True(vm.CanChayDaChon);

        await vm.ChayCacTaiKhoanDaChonCommand.ExecuteAsync(null);
        Assert.False(canChayNhieuTrongLucChay);
        Assert.False(canChayDonTrongLucChay);
        Assert.True(vm.CanChayCacTaiKhoanDaChon);
        Assert.True(vm.CanChayDaChon);
        Assert.Equal(new[] { "one@shop.vn:KM:18", "two@shop.vn:Combo:22" }, daMo);
        Assert.False(host.DangBanChay);
    }

    [StaFact]
    public void DungThatMarketingView_CoCheckBoxChonTatCaVaTungDong_O1024x640()
    {
        using var svc = new FakeMarketingServices();
        svc.ThemTaiKhoan("first@shop.vn");
        svc.ThemTaiKhoan("second@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        var view = new MarketingView { DataContext = vm };
        view.Measure(new System.Windows.Size(1024, 640));
        view.Arrange(new System.Windows.Rect(0, 0, 1024, 640));
        view.UpdateLayout();

        var allCheckBoxes = TimTatCaCheckBox(view).ToList();
        var chonTatCaCb = allCheckBoxes.FirstOrDefault(cb => string.Equals(cb.Content as string, "Chọn tất cả", StringComparison.Ordinal));
        Assert.NotNull(chonTatCaCb);

        var rowCheckBoxes = allCheckBoxes.Where(cb => cb.DataContext is MarketingAccountRow).ToList();
        Assert.Equal(2, rowCheckBoxes.Count);

        var rowTextBlocks = TimTatCaVisual<System.Windows.Controls.TextBlock>(view)
            .Where(tb => tb.DataContext is MarketingAccountRow)
            .ToList();
        foreach (var row in vm.Accounts)
        {
            var emailTb = rowTextBlocks.FirstOrDefault(tb =>
                ReferenceEquals(tb.DataContext, row) && string.Equals(tb.Text, row.Email, StringComparison.Ordinal));
            Assert.NotNull(emailTb);
            Assert.IsType<System.Windows.Controls.Grid>(System.Windows.Media.VisualTreeHelper.GetParent(emailTb!));
            Assert.Equal(row.Email, emailTb.ToolTip);

            var summaryTb = rowTextBlocks.FirstOrDefault(tb =>
                ReferenceEquals(tb.DataContext, row) && string.Equals(tb.Text, row.ActiveSummary, StringComparison.Ordinal));
            Assert.NotNull(summaryTb);
            Assert.Equal(row.ActiveSummary, summaryTb!.ToolTip);
        }
    }

    [Fact]
    public void FlashCheDo_MacDinh_LuuXuongKmConfig_VaDoiTaiKhoanKhongGhiDe()
    {
        using var svc = new FakeMarketingServices();
        var acc1 = svc.ThemTaiKhoan("flash1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("flash2@shop.vn");
        svc.KmConfig.Save(KmConfigRepository.MacDinh(acc2.Id) with { FlashCheDo = KmConfig.FlashCheDoSku });

        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        // Mặc định của acc1 là Theo doanh số
        Assert.Equal(acc1.Id, vm.SelectedRow!.Id);
        Assert.True(vm.FlashCheDoDoanhSo);
        Assert.False(vm.FlashCheDoSku);
        Assert.Contains("Theo doanh số", vm.ConfigSummaryText, StringComparison.Ordinal);

        // Đổi sang Theo SKU -> lưu xuống KmConfig và cập nhật tóm tắt
        var baoTruoc = svc.SoLanBaoKmConfigDoi;
        vm.FlashCheDoSku = true;
        Assert.True(vm.FlashCheDoSku);
        Assert.False(vm.FlashCheDoDoanhSo);
        Assert.Equal(KmConfig.FlashCheDoSku, svc.KmConfig.Get(acc1.Id).FlashCheDo);
        Assert.Contains("Theo SKU", vm.ConfigSummaryText, StringComparison.Ordinal);
        Assert.Equal(baoTruoc + 1, svc.SoLanBaoKmConfigDoi);

        // Đưa acc1 về Theo doanh số
        vm.FlashCheDoDoanhSo = true;
        Assert.Equal(KmConfig.FlashCheDoDoanhSo, svc.KmConfig.Get(acc1.Id).FlashCheDo);

        // Đổi sang acc2 -> nạp đúng FlashCheDo = Theo SKU, không lưu đè acc1 hay acc2
        var baoTruocDoi = svc.SoLanBaoKmConfigDoi;
        vm.SelectedRow = vm.Accounts.First(r => r.Id == acc2.Id);
        Assert.True(vm.FlashCheDoSku);
        Assert.False(vm.FlashCheDoDoanhSo);
        Assert.Contains("Theo SKU", vm.ConfigSummaryText, StringComparison.Ordinal);
        Assert.Equal(KmConfig.FlashCheDoDoanhSo, svc.KmConfig.Get(acc1.Id).FlashCheDo);
        Assert.Equal(KmConfig.FlashCheDoSku, svc.KmConfig.Get(acc2.Id).FlashCheDo);
        Assert.Equal(baoTruocDoi, svc.SoLanBaoKmConfigDoi);

        // Tick ChonFlash trên acc2 không làm mất chế độ Theo SKU
        vm.ChonFlash = true;
        Assert.Equal(KmConfig.FlashCheDoSku, svc.KmConfig.Get(acc2.Id).FlashCheDo);

        // Quay lại acc1 -> nạp lại Theo doanh số
        vm.SelectedRow = vm.Accounts.First(r => r.Id == acc1.Id);
        Assert.True(vm.FlashCheDoDoanhSo);
        Assert.False(vm.FlashCheDoSku);
        Assert.Equal(KmConfig.FlashCheDoSku, svc.KmConfig.Get(acc2.Id).FlashCheDo);
    }

    [StaFact]
    public void DungThatMarketingView_CoCumRadioFlashCheDo_O1024x640()
    {
        using var svc = new FakeMarketingServices();
        svc.ThemTaiKhoan("radio@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        var view = new MarketingView { DataContext = vm };
        view.Measure(new System.Windows.Size(1024, 640));
        view.Arrange(new System.Windows.Rect(0, 0, 1024, 640));
        view.UpdateLayout();

        var flashCb = TimTatCaCheckBox(view)
            .FirstOrDefault(cb => string.Equals(cb.Content as string, "Flash sale:", StringComparison.Ordinal));
        Assert.NotNull(flashCb);

        Assert.NotNull(view.FlashCheDoSkuRadio);
        Assert.NotNull(view.FlashCheDoDoanhSoRadio);
        Assert.Equal("Theo SKU", view.FlashCheDoSkuRadio.Content);
        Assert.Equal("Theo Doanh số", view.FlashCheDoDoanhSoRadio.Content);
        Assert.Equal("MktFlashCheDoGroup", view.FlashCheDoSkuRadio.GroupName);
        Assert.Equal("MktFlashCheDoGroup", view.FlashCheDoDoanhSoRadio.GroupName);
        Assert.True(view.FlashCheDoSkuRadio.IsEnabled);
        Assert.True(view.FlashCheDoDoanhSoRadio.IsEnabled);
        Assert.False(view.FlashCheDoSkuRadio.IsChecked);
        Assert.True(view.FlashCheDoDoanhSoRadio.IsChecked);

        vm.FlashCheDoSku = true;
        Assert.True(view.FlashCheDoSkuRadio.IsChecked);
        Assert.False(view.FlashCheDoDoanhSoRadio.IsChecked);
    }

    [Fact]
    public void SoLuongSongSong_NapLuuVaKepBien()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 3 };
        svc.ThemTaiKhoan("par@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        Assert.Equal(new[] { 1, 2, 3, 4 }, vm.DanhSachSoLuongSongSong);
        Assert.Equal(3, vm.SoLuongSongSong);

        vm.SoLuongSongSong = 4;
        Assert.Equal(4, svc.SoLuongSongSong);

        vm.SoLuongSongSong = 9;
        Assert.Equal(4, vm.SoLuongSongSong);
        Assert.Equal(4, svc.SoLuongSongSong);

        vm.SoLuongSongSong = 0;
        Assert.Equal(1, vm.SoLuongSongSong);
        Assert.Equal(1, svc.SoLuongSongSong);
    }

    [Fact]
    public async Task IsRunning_BatDongThoiNhieuTaiKhoan_KhiChaySongSong()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("r1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("r2@shop.vn");
        var acc3 = svc.ThemTaiKhoan("r3@shop.vn");
        foreach (var a in new[] { acc1, acc2, acc3 })
        {
            svc.SaveSelection(new MarketingChonChay(a.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        }

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        using var vm = new MarketingViewModel(svc, host);

        var vao1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vao2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var choTha = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        host.ThanChayKm = async (_, login, _, _, _, _) =>
        {
            if (login.User == acc1.Email) { vao1.TrySetResult(true); }
            if (login.User == acc2.Email) { vao2.TrySetResult(true); }
            await choTha.Task;
            return new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null);
        };

        var taskRun = host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id });
        await Task.WhenAll(vao1.Task, vao2.Task).WaitAsync(TimeSpan.FromSeconds(5));

        var row1 = vm.Accounts.First(r => r.Id == acc1.Id);
        var row2 = vm.Accounts.First(r => r.Id == acc2.Id);
        var row3 = vm.Accounts.First(r => r.Id == acc3.Id);
        Assert.True(row1.IsRunning);
        Assert.True(row2.IsRunning);
        Assert.False(row3.IsRunning);

        choTha.TrySetResult(true);
        await taskRun.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(row1.IsRunning);
        Assert.False(row2.IsRunning);
        Assert.False(row3.IsRunning);
    }

    [StaFact]
    public void DungThatMarketingView_CoComboChaySongSong()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        svc.ThemTaiKhoan("combo@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        using var vm = new MarketingViewModel(svc, host);

        var view = new MarketingView { DataContext = vm };
        view.Measure(new System.Windows.Size(1024, 640));
        view.Arrange(new System.Windows.Rect(0, 0, 1024, 640));
        view.UpdateLayout();

        Assert.NotNull(view.SoLuongSongSongCombo);
        Assert.Equal(2, view.SoLuongSongSongCombo.SelectedItem);
        Assert.Equal(new[] { 1, 2, 3, 4 }, view.SoLuongSongSongCombo.Items.Cast<int>().ToArray());

        vm.SoLuongSongSong = 4;
        Assert.Equal(4, view.SoLuongSongSongCombo.SelectedItem);
    }

    [Fact]
    public async Task AC4_CanCloseWindow_TrueKhiConHoSoDeMoCanDon_VaTatSauDongCuaTaiKhoan()
    {
        using var svc = new FakeMarketingServices();
        var acc = svc.ThemTaiKhoan("ac4-vm@shop.vn");
        using var host = new MarketingHost(svc, batLichTuDong: false);
        host.GiaiPhongHoSoDeMo = (_, _) => { };
        host.ThanDoDomKm = (_, _, _, _) => Task.FromResult(new KetQuaDoDomKm("1", null, false, null));

        using var vm = new MarketingViewModel(svc, host);
        Assert.False(vm.CanCloseWindow);

        await host.DoDomKmAsync(acc.Id);
        Assert.True(host.CoHoSoDeMoCanDon);
        Assert.True(vm.CanCloseWindow);

        host.DongCuaTaiKhoan(acc.Id);
        Assert.False(host.CoHoSoDeMoCanDon);
        Assert.False(vm.CanCloseWindow);
    }

    [Fact]
    public async Task AC6_LogTongKetLo_HienTrenSelectedAccVaKhiKhongChonAcc_ClearLogKhongXoaAcc_VaKhongCongDoiSoSpLive()
    {
        using var svc = new FakeMarketingServices { SoLuongSongSong = 2 };
        var acc1 = svc.ThemTaiKhoan("ac6-vm1@shop.vn");
        var acc2 = svc.ThemTaiKhoan("ac6-vm2@shop.vn");
        svc.Results.UpsertShops(acc1.Id, new[] { new ShopListItem("1", "Shop 1", "shop1") });
        svc.SaveSelection(new MarketingChonChay(acc1.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));
        svc.SaveSelection(new MarketingChonChay(acc2.Id, ChonKm: true, ChonCombo: false, ChonFlash: false, LichTuDong: false));

        using var host = new MarketingHost(svc, batLichTuDong: false)
        {
            GianKhoiDongSongSong = TimeSpan.Zero,
        };
        var t0 = DateTime.Now.Date.AddHours(10);
        host.GioHienTai = () => t0;
        host.ThanChayKm = (_, _, _, _, _, _) =>
            Task.FromResult(new KetQuaKm(Array.Empty<KetQuaKmMotShop>(), false, null));

        using var vm = new MarketingViewModel(svc, host);
        vm.SelectedRow = vm.Accounts.First(r => r.Id == acc1.Id);

        await host.ChayNhieuTaiKhoanAsync(new[] { acc1.Id, acc2.Id });
        Assert.Contains("Chạy 2 Subaccount kết thúc", vm.LogText, StringComparison.Ordinal);

        vm.SelectedRow = null;
        Assert.Contains("Chạy 2 Subaccount kết thúc", vm.LogText, StringComparison.Ordinal);

        // Kiểm LogText cập nhật live khi SelectedRow == null và có AppendBatch mới
        host.LogStore.AppendBatch(new[] { acc1.Email }, "Dòng lô mới");
        Assert.Contains("Dòng lô mới", vm.LogText, StringComparison.Ordinal);

        // Kiểm ClearLog khi SelectedRow == null CHỈ xóa nguồn "Marketing", KHÔNG xóa log acc1
        Assert.Contains(host.LogStore.Snapshot(acc1.Email), l => l.Contains("Dòng lô mới", StringComparison.Ordinal));
        vm.ClearLogCommand.Execute(null);
        Assert.Empty(host.LogStore.Snapshot(null));
        Assert.Equal(string.Empty, vm.LogText);
        Assert.Contains(host.LogStore.Snapshot(acc1.Email), l => l.Contains("Dòng lô mới", StringComparison.Ordinal));

        // Kiểm tái hiện race DB -> LoadShopRows() -> OnShopProgramChanged trễ:
        // _svc.OnShopProgram ghi SQLite trước (10 + 5 = 15), LoadShopRows đọc 15, rồi handler đến sau PHẢI giữ nguyên 15 (KHÔNG cộng đôi thành 20)
        vm.SelectedRow = vm.Accounts.First(r => r.Id == acc1.Id);
        var method = typeof(MarketingViewModel).GetMethod(
            "OnShopProgramChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);

        svc.OnShopProgram(acc1.Id, LoaiChuongTrinh.ChuongTrinhShop, "shop1", false, 10);
        svc.OnShopProgram(acc1.Id, LoaiChuongTrinh.ChuongTrinhShop, "shop1", false, 5);
        // Ép LoadShopRows() xen vào giữa lúc ghi DB và lúc Dispatcher giao event
        var acc1Row = vm.SelectedRow;
        vm.SelectedRow = null;
        vm.SelectedRow = acc1Row;
        Assert.Equal(15, vm.ShopRows[0].KmSoSp);

        // Event trễ / trùng đến sau
        method!.Invoke(vm, new object?[] { acc1.Id, "shop1", LoaiChuongTrinh.ChuongTrinhShop, false, 5 });
        Assert.Equal(15, vm.ShopRows[0].KmSoSp);
        Assert.False(vm.ShopRows[0].KmDangChay);

        // Khi dangChay == true thì chỉ bật cờ, KHÔNG đổi số SP
        method.Invoke(vm, new object?[] { acc1.Id, "shop1", LoaiChuongTrinh.ChuongTrinhShop, true, 99 });
        Assert.Equal(15, vm.ShopRows[0].KmSoSp);
        Assert.True(vm.ShopRows[0].KmDangChay);

        // Combo & Flash đọc tổng chuẩn từ DB (không cộng đôi)
        svc.OnShopProgram(acc1.Id, LoaiChuongTrinh.Combo, "shop1", false, 3);
        svc.OnShopProgram(acc1.Id, LoaiChuongTrinh.Combo, "shop1", false, 4);
        method.Invoke(vm, new object?[] { acc1.Id, "shop1", LoaiChuongTrinh.Combo, false, 4 });
        method.Invoke(vm, new object?[] { acc1.Id, "shop1", LoaiChuongTrinh.Combo, false, 4 });
        Assert.Equal(7, vm.ShopRows[0].ComboSoSp);

        svc.OnShopProgram(acc1.Id, LoaiChuongTrinh.FlashSale, "shop1", false, 10);
        svc.OnShopProgram(acc1.Id, LoaiChuongTrinh.FlashSale, "shop1", false, 6);
        method.Invoke(vm, new object?[] { acc1.Id, "shop1", LoaiChuongTrinh.FlashSale, false, 6 });
        method.Invoke(vm, new object?[] { acc1.Id, "shop1", LoaiChuongTrinh.FlashSale, false, 6 });
        Assert.Equal(16, vm.ShopRows[0].FlashSoSp);
    }

    private static IEnumerable<System.Windows.Controls.CheckBox> TimTatCaCheckBox(System.Windows.DependencyObject root)
        => TimTatCaVisual<System.Windows.Controls.CheckBox>(root);

    private static IEnumerable<T> TimTatCaVisual<T>(System.Windows.DependencyObject root)
        where T : System.Windows.DependencyObject
    {
        var n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T matched)
            {
                yield return matched;
            }
            foreach (var sub in TimTatCaVisual<T>(child))
            {
                yield return sub;
            }
        }
    }
}
