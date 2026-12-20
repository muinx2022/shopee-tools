using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shopee.Suite.Services;
using Shopee.Upload.Services;

namespace Shopee.Suite.ViewModels;

/// <summary>
/// Nhóm ribbon <b>"Tự động"</b> của tab Product Man: ô chọn tài khoản Product Man + các nút <b>Mở list shop</b>, <b>Đồng bộ</b>, <b>Xoá bản nháp</b>, <b>Dừng</b>, <b>Đóng list shop</b>, <b>Reset vòng</b> và ô <b>Trạng thái</b>.
/// <para><b>Upload nhiều shop</b> và <b>Gắn video</b> nằm trên các màn riêng bên trong Product Man (kèm cấu hình số tiến trình và bảng tiến độ trực tiếp — không còn nút Gắn video / Tiến độ / ô số tiến trình trên ribbon).</para>
/// <para>Một lượt một lúc: đang chạy ⇒ mọi nút tắt trừ <b>Dừng</b>. <b>Xoá bản nháp</b> hỏi xác nhận MỘT lần trước khi mở gì (Huỷ ⇒ không mở gì, không đổi trạng thái).</para>
/// </summary>
public sealed partial class AutoProductManRibbon : ObservableObject
{
    /// <summary>Tên nhóm trên ribbon.</summary>
    public const string TenNhom = "Tự động";

    /// <summary>Hộp xác nhận: (câu hỏi, tiêu đề) → true = đồng ý.</summary>
    private readonly Func<string, string, Task<bool>> _xacNhan;

    /// <summary>Kiểm điều kiện TRƯỚC khi chạy một việc: trả câu lý do (không chạy) hoặc null (chạy được). Mặc định không kiểm gì.</summary>
    private readonly Func<AutoJob, string?> _kiemTruoc;

    /// <summary>Báo một câu (lý do từ chối / lỗi) — Shell rót vào ô log Product Man, KHÔNG hộp thoại. Mặc định bỏ qua.</summary>
    private readonly Action<string> _thongBao;

    private readonly IAutoProductMan _auto;

    /// <summary>Đưa một việc về UI thread (Shell rót Dispatcher). Mặc định chạy ngay tại chỗ (test).</summary>
    private readonly Action<Action> _veUi;
    private CancellationTokenSource? _cts;

    /// <param name="auto">Cầu sang host làn Xem của Product Man.</param>
    /// <param name="xacNhan">Hộp xác nhận (Shell rót <c>Dialogs.ConfirmAsync</c>).</param>
    /// <param name="kiemTruoc">Điều kiện trước khi chạy (mặc định không kiểm gì).</param>
    /// <param name="thongBao">Ghi lý do từ chối / lỗi (vào log Product Man).</param>
    /// <param name="veUi">Chuyển một việc về UI thread (sự kiện cửa sổ list shop đổi phát từ luồng bất kỳ); null = chạy ngay.</param>
    public AutoProductManRibbon(IAutoProductMan auto, Func<string, string, Task<bool>> xacNhan,
        Func<AutoJob, string?>? kiemTruoc = null, Action<string>? thongBao = null, Action<Action>? veUi = null)
    {
        _auto = auto;
        _veUi = veUi ?? (a => a());
        _xacNhan = xacNhan;
        _kiemTruoc = kiemTruoc ?? (_ => null);
        _thongBao = thongBao ?? (_ => { });

        TaiKhoan = new RibbonComboItem("Tài khoản", "Tài khoản Product Man dùng cho các việc tự động (quản lý ở tab Tài khoản của Product Man)");
        TaiKhoan.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RibbonComboItem.Selected)) NotifyCanExecute();
        };

        MoListShopCommand = new AsyncRelayCommand(MoListShopAsync, CoTheBam);
        DongBoCommand = new AsyncRelayCommand(() => ChayAsync(AutoJob.Sync), CoTheBam);
        XoaNhapCommand = new AsyncRelayCommand(() => ChayAsync(AutoJob.DeleteDrafts), CoTheBam);
        DungCommand = new RelayCommand(Dung, () => DangChay || XoaTuDongDangChay || HostDangChayTuDong());   // Dừng cả lượt của tab Upload nhiều shop / Gắn video và lượt TỰ XOÁ do host tự chạy
        DongListShopCommand = new RelayCommand(() => _auto.CloseListShop(), CoTheDongListShop);
        ResetVongCommand = new RelayCommand(ResetVong, CoTheBam);
        _auto.CuaSoListShopDoi += KhiCuaSoListShopDoi;
        _auto.TuDongDoi += () => _veUi(NotifyCanExecute);   // lượt tự động (tab hoặc ribbon) bắt đầu / kết thúc ⇒ làm mới nút
        _auto.AutoDeleteLiveStatusChanged += _ => _veUi(NotifyCanExecute);   // lượt tự xoá bắt đầu / kết thúc ⇒ làm mới nút Dừng (UI thread)

        TrangThaiItem = new RibbonTextItem("Trạng thái", "Trạng thái của cửa sổ list shop (mở list shop / đăng nhập / từng shop)");

        LamMoiTaiKhoan();
        Group = TaoNhomTuDong(this);
    }

    /// <summary>Nhóm ribbon đã dựng (gắn vào tab Product Man).</summary>
    public RibbonGroup Group { get; }

    /// <summary>Ô chọn tài khoản Product Man.</summary>
    public RibbonComboItem TaiKhoan { get; }

    /// <summary>Dòng chữ trạng thái của nhóm: câu tiến độ / tổng kết của lượt, và trạng thái của làn Xem (<see cref="NhanTrangThaiLanXem"/>).</summary>
    public RibbonTextItem TrangThaiItem { get; }

    public IAsyncRelayCommand MoListShopCommand { get; }
    public IAsyncRelayCommand DongBoCommand { get; }
    public IAsyncRelayCommand XoaNhapCommand { get; }
    public IRelayCommand DungCommand { get; }
    public IRelayCommand DongListShopCommand { get; }
    public IRelayCommand ResetVongCommand { get; }

    /// <summary>Đang có lượt (mở list shop / một việc tự động) chạy.</summary>
    [ObservableProperty] private bool _dangChay;

    /// <summary>Câu tiến độ / tổng kết gần nhất (cho tooltip / test).</summary>
    [ObservableProperty] private string _trangThai = string.Empty;

    partial void OnDangChayChanged(bool value) => NotifyCanExecute();

    partial void OnTrangThaiChanged(string value)
    {
        TrangThaiItem.Text = value;
        TrangThaiItem.ToolTip = string.IsNullOrWhiteSpace(value) ? "Trạng thái của cửa sổ list shop (mở list shop / đăng nhập / từng shop)" : value;
    }

    /// <summary>
    /// Nhận câu trạng thái của làn Xem (<c>XemLaneHost.TrangThaiDoi</c>: đăng nhập / chờ mã / captcha / kết cục Mở list shop · Mở shop) — Shell chuyển về UI thread rồi gọi.
    /// Câu rỗng bị bỏ (không xoá câu đang có).
    /// </summary>
    public void NhanTrangThaiLanXem(string? cau)
    {
        if (!string.IsNullOrWhiteSpace(cau)) TrangThai = cau!;
    }

    /// <summary>Nút "Đóng list shop": chỉ bật khi có cửa sổ list shop (đang mở / mở dở) và không có lượt do ribbon chạy (lượt đó dừng bằng nút Dừng).</summary>
    private bool CoTheDongListShop()
    {
        if (DangChay || HostDangChayTuDong()) return false;
        try { return _auto.CoCuaSoListShop; }
        catch { return false; }
    }

    private bool _daCoCuaSo;

    /// <summary>Cửa sổ list shop mở / đóng / người dùng tự đóng Brave ⇒ làm mới nút trên UI thread. Cửa sổ vừa đóng khi rảnh ⇒ cập nhật dòng trạng thái cho khớp nút.</summary>
    private void KhiCuaSoListShopDoi()
    {
        _veUi(() =>
        {
            var co = CoTheDongListShopThoDuoc();
            if (_daCoCuaSo && !co && !DangChay) TrangThai = "Đã đóng cửa sổ list shop.";
            _daCoCuaSo = co;
            NotifyCanExecute();
        });
    }

    /// <summary>Host đang tự xoá SP đang bán theo yêu cầu (không phải lượt của ribbon) — Shell hoãn cập nhật tự động.</summary>
    public bool XoaTuDongDangChay { get { try { return _auto.DangXoaSpTuDong; } catch { return false; } } }

    private bool CoTheDongListShopThoDuoc()
    {
        try { return _auto.CoCuaSoListShop; }
        catch { return false; }
    }

    private bool HostDangChayTuDong()
    {
        try { return _auto.DangChayTuDong; }
        catch { return false; }
    }

    /// <summary>Host đang giữ chỗ hoặc đang chạy lượt (đọc Excel, mở list shop, Brave). Shell đưa vào <see cref="LyDoHoanCapNhat"/>.</summary>
    internal bool HostDangGiuCho => HostDangChayTuDong();

    private bool CoTheBam() => !DangChay && !HostDangChayTuDong() && TaiKhoan.SelectedValue is long;

    private void NotifyCanExecute()
    {
        foreach (var c in new[] { MoListShopCommand, DongBoCommand, XoaNhapCommand })
            c.NotifyCanExecuteChanged();
        DungCommand.NotifyCanExecuteChanged();
        DongListShopCommand.NotifyCanExecuteChanged();
        ResetVongCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Nạp lại danh sách tài khoản Product Man (gọi khi mở tab Product Man). Giữ lựa chọn cũ nếu còn; không thì chọn tài khoản mặc định.</summary>
    public void LamMoiTaiKhoan()
    {
        IReadOnlyList<AutoAccount> ds;
        try { ds = _auto.ListAccounts(); }
        catch { ds = Array.Empty<AutoAccount>(); }
        TaiKhoan.SetOptions(ds.Select(a => new RibbonChoice(a.Id, a.Name)), _auto.DefaultAccountId);
        NotifyCanExecute();
    }

    private (long Id, string Ten)? TaiKhoanDaChon()
        => TaiKhoan.Selected is { Value: long id } c ? (id, c.Label) : null;

    private async Task MoListShopAsync()
    {
        if (DangChay || HostDangChayTuDong() || TaiKhoanDaChon() is not { } acc) return;
        await ChayLuotAsync(ct => _auto.OpenListShopAsync(acc.Id, ct));
    }

    private async Task ChayAsync(AutoJob job)
    {
        if (DangChay || HostDangChayTuDong() || TaiKhoanDaChon() is not { } acc) return;

        var lyDo = _kiemTruoc(job);
        if (lyDo is not null)
        {
            TrangThai = lyDo;
            _thongBao(lyDo);
            return;
        }

        if (job == AutoJob.DeleteDrafts)
        {
            // MỘT lần xác nhận cho cả lượt (mọi shop của tài khoản); Huỷ ⇒ không mở gì.
            var dongY = await _xacNhan(CauXacNhanXoaNhap(acc.Ten), "Xoá bản nháp");
            if (!dongY) return;
        }

        await ChayLuotAsync(ct => _auto.RunAutoAsync(acc.Id, job, p => TrangThai = p, ct));
    }

    private async Task ChayLuotAsync(Func<CancellationToken, Task<AutoRunResult>> chay)
    {
        if (DangChay) return;
        DangChay = true;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            var r = await chay(cts.Token);
            TrangThai = r.Message;
            // Từ chối (r.Started = false): host đã ghi dòng vào log Product Man — ribbon chỉ đặt dòng trạng thái, KHÔNG báo lần hai.
        }
        catch (OperationCanceledException)
        {
            TrangThai = "Đã dừng.";
        }
        catch (Exception ex)
        {
            TrangThai = "Lỗi: " + ex.Message;
            _thongBao(TrangThai);
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
            DangChay = false;
        }
    }

    /// <summary>Nút Dừng: huỷ lượt của ribbon (qua token) VÀ gọi "Đóng list shop" của host làn Xem — chính đường Dừng host dùng cho lượt tự động và tự xoá SP đang bán.</summary>
    private void Dung()
    {
        try { _cts?.Cancel(); } catch { /* bỏ qua */ }
        _auto.CloseListShop();
    }

    /// <summary>Nút «Reset vòng»: xoá vòng dở của tài khoản đang chọn. Không đụng <c>videoKnown</c> — chỉ xoá danh sách shop đã xong của vòng.</summary>
    private void ResetVong()
    {
        if (DangChay || HostDangChayTuDong() || TaiKhoanDaChon() is not { } acc) return;
        int kq;
        try { kq = _auto.XoaVongTuDong(acc.Id); }
        catch (Exception ex)
        {
            TrangThai = "Lỗi: " + ex.Message;
            _thongBao(TrangThai);
            return;
        }
        TrangThai = kq > 0
            ? $"Đã reset vòng của {acc.Ten} — lần chạy kế sẽ bắt đầu lại từ đầu."
            : kq == 0
                ? $"{acc.Ten} hiện không có vòng đang dở."
                : "Đang chạy lượt tự động — dừng lượt trước khi reset vòng.";
    }

    /// <summary>Hộp xác nhận cho việc phá huỷ (Shell rót vào <c>xacNhan</c>): nút mặc định là "Không" — Enter / Esc KHÔNG đồng ý xoá.</summary>
    internal static Task<bool> HoiXacNhanPhaHuy(string cau, string tieuDe)
        => Dialogs.ConfirmAsync(cau, tieuDe, DialogIcon.Warning, macDinhKhong: true);

    /// <summary>PURE — lý do HOÃN cập nhật tự động khi đang có lượt tự động chạy (null = không chặn). Gắn vào <c>UpdateGate.RemoteBlocker</c> ở Shell.</summary>
    internal static string? LyDoHoanCapNhat(bool dangChay)
        => dangChay ? Shopee.Upload.MainViewModel.CauHoanCapNhatTuDong : null;

    /// <summary>PURE — câu hỏi xác nhận của "Xoá bản nháp": nói rõ phạm vi (MỌI shop của tài khoản) và không hoàn tác.</summary>
    internal static string CauXacNhanXoaNhap(string tenTaiKhoan)
        => $"Xoá bản nháp sẽ xoá TOÀN BỘ bản nháp của MỌI shop thuộc tài khoản \"{tenTaiKhoan}\" — KHÔNG thể hoàn tác.\n\nTiếp tục?";

    /// <summary>
    /// Dựng nhóm ribbon "Tự động": ô chọn tài khoản + các nút việc (Mở list shop · Đồng bộ · Xoá bản nháp · Dừng · Đóng list shop · Reset vòng), rồi dòng Trạng thái.
    /// <b>Factory <c>internal static</c> để TEST được</b>: chỉ cần các <see cref="ICommand"/> / ô chọn giả.
    /// Icon theo bảng ánh xạ ở <c>Themes/Icons.xaml</c>: Mở list shop = IconOpenExternal, Đồng bộ = IconSync, Xoá bản nháp = IconDelete, Dừng = IconStop, Đóng list shop = IconClose, Reset vòng = IconRefresh.
    /// <paramref name="resetVong"/> null ⇒ nhóm không có nút Reset vòng (test factory cơ bản).
    /// </summary>
    internal static RibbonGroup TaoNhomTuDong(RibbonComboItem taiKhoan, ICommand moListShop, ICommand dongBo,
        ICommand xoaNhap, ICommand dung, ICommand dongListShop, RibbonTextItem? trangThai = null,
        ICommand? resetVong = null)
    {
        var items = new List<object>
        {
            taiKhoan,
            new RibbonActionItem("Mở list shop", "IconOpenExternal", moListShop,
                "Mở Brave (hồ sơ riêng cho xem) tới trang chọn shop của tài khoản đã chọn rồi để nguyên cho bạn thao tác. Check đơn vẫn chạy, KHÔNG bị dừng."),
            new RibbonActionItem("Đồng bộ", "IconSync", dongBo,
                "Đóng cửa sổ xem cũ → mở lại list shop → lần lượt từng shop: đọc SP đang bán rồi đẩy lên Hub"),
            new RibbonActionItem("Xoá bản nháp", "IconDelete", xoaNhap,
                "Xoá TOÀN BỘ bản nháp của MỌI shop thuộc tài khoản đã chọn — KHÔNG hoàn tác (hỏi xác nhận một lần trước khi chạy)"),
            new RibbonActionItem("Dừng", "IconStop", dung,
                "Dừng lượt đang chạy và đóng cửa sổ xem"),
            new RibbonActionItem("Đóng list shop", "IconClose", dongListShop,
                "Đóng cửa sổ Brave của list shop (cửa sổ xem)"),
        };
        if (resetVong is not null)
            items.Add(new RibbonActionItem("Reset vòng", "IconRefresh", resetVong,
                "Xoá vòng tự động đang dở của tài khoản đã chọn — lần chạy kế bắt đầu lại từ đầu. Không gắn đè video đã có trên Shopee."));
        if (trangThai is not null) items.Add(trangThai);
        return new RibbonGroup(TenNhom, items);
    }

    private static RibbonGroup TaoNhomTuDong(AutoProductManRibbon r)
        => TaoNhomTuDong(r.TaiKhoan, r.MoListShopCommand, r.DongBoCommand, r.XoaNhapCommand, r.DungCommand, r.DongListShopCommand, r.TrangThaiItem, r.ResetVongCommand);
}
