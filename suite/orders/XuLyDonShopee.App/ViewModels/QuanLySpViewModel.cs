using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>Một dòng của bảng kết quả Quản lý SP: shop · việc · kết quả.</summary>
public sealed record DongKetQuaQuanLySp(string Shop, string Viec, string KetQua, bool Ok);

/// <summary>
/// Form <b>"Quản lý SP"</b> (ribbon Shopee → Sản phẩm): hai nút việc <b>Đồng bộ SP</b> / <b>Sync video</b> + <b>Dừng</b>, dòng trạng thái và bảng kết quả theo shop.
/// <para><b>Không có logic nghiệp vụ ở đây</b>: VM chỉ giữ trạng thái hiển thị; việc thật do <see cref="AccountsViewModel"/> làm (đóng cửa sổ xem cũ → mở lại list shop → vòng shop trên extension). Hai delegate rót từ ngoài.
/// Form KHÔNG modal và VM sống suốt app (do <c>AccountsViewModel</c> giữ) nên đóng / mở lại form vẫn thấy tiến độ lượt đang chạy.</para>
/// </summary>
public partial class QuanLySpViewModel : ViewModelBase
{
    /// <summary>Ghi chú dưới nút "Sync video" — nói thẳng hai điều người dùng hay quên.</summary>
    public const string GhiChuVideo = "Cần mở app Shopee Upload. Bản nháp gắn video xong sẽ được ĐĂNG.";

    private readonly Func<ViecQuanLySp, Task> _chay;
    private readonly Action _dung;

    public QuanLySpViewModel(long accountId, string tenTaiKhoan, int soShop, Func<ViecQuanLySp, Task> chay, Action dung)
    {
        AccountId = accountId;
        TenTaiKhoan = tenTaiKhoan;
        SoShop = soShop;
        _chay = chay;
        _dung = dung;
        TrangThai = "Chọn việc để chạy lần lượt từng shop của tài khoản.";
    }

    /// <summary>Tài khoản của form này.</summary>
    public long AccountId { get; }

    public string TenTaiKhoan { get; }

    public int SoShop { get; private set; }

    /// <summary>Tiêu đề hiện trên cửa sổ.</summary>
    public string TieuDe => $"Quản lý SP — {TenTaiKhoan}";

    /// <summary>Dòng mô tả dưới tiêu đề: tên tài khoản + số shop đã biết (0 = chưa đọc list shop lần nào).</summary>
    public string MoTa => SoShop > 0 ? $"{TenTaiKhoan} · {SoShop} shop" : $"{TenTaiKhoan} · chưa đọc list shop";

    /// <summary>Ghi chú dưới nút Sync video (cho binding).</summary>
    public string GhiChuVideoText => GhiChuVideo;

    /// <summary>Bảng kết quả theo shop của lượt gần nhất.</summary>
    public ObservableCollection<DongKetQuaQuanLySp> KetQua { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoTheBam))]
    [NotifyCanExecuteChangedFor(nameof(DongBoCommand), nameof(SyncVideoCommand), nameof(DungCommand))]
    private bool _dangChay;

    /// <summary>Dòng trạng thái: "Shop 3/12 · Tên shop · tiến độ extension" khi đang chạy; câu tổng kết khi xong.</summary>
    [ObservableProperty]
    private string _trangThai = string.Empty;

    /// <summary>Việc của lượt đang chạy / gần nhất (null = chưa chạy lượt nào).</summary>
    public ViecQuanLySp? ViecHienTai { get; private set; }

    /// <summary>Hai nút việc bấm được khi KHÔNG có lượt đang chạy.</summary>
    public bool CoTheBam => !DangChay;

    public static string TenViec(ViecQuanLySp v) => v == ViecQuanLySp.DongBo ? "Đồng bộ SP" : "Sync video";

    [RelayCommand(CanExecute = nameof(CoTheBam))]
    private Task DongBoAsync() => _chay(ViecQuanLySp.DongBo);

    [RelayCommand(CanExecute = nameof(CoTheBam))]
    private Task SyncVideoAsync() => _chay(ViecQuanLySp.Video);

    [RelayCommand(CanExecute = nameof(DangChay))]
    private void Dung() => _dung();

    // ── Phần AccountsViewModel gọi (có thể từ luồng nền → về UI thread) ─────────────────────────

    /// <summary>Bắt đầu lượt: xoá bảng kết quả, nút mờ, dòng trạng thái ban đầu.</summary>
    internal void BatDau(ViecQuanLySp viec, int soShop)
    {
        UiDispatch.Run(() =>
        {
            ViecHienTai = viec;
            if (soShop > 0) { SoShop = soShop; OnPropertyChanged(nameof(MoTa)); }
            KetQua.Clear();
            TrangThai = $"{TenViec(viec)}: đóng cửa sổ xem cũ, mở lại list shop...";
            DangChay = true;
        });
    }

    /// <summary>Tiến độ của shop đang chạy.</summary>
    internal void CapNhatTienDo(TienDoQuanLySp t)
    {
        UiDispatch.Run(() =>
        {
            if (!DangChay) { return; }
            if (t.TongShop > 0 && t.TongShop != SoShop) { SoShop = t.TongShop; OnPropertyChanged(nameof(MoTa)); }
            TrangThai = $"Shop {t.ShopSo}/{t.TongShop} · {t.ShopName} · {t.Text}";
        });
    }

    /// <summary>Thêm một dòng kết quả của một shop.</summary>
    internal void GhiKetQuaShop(ViecQuanLySp viec, KetQuaQuanLySpMotShop mot)
    {
        UiDispatch.Run(() => KetQua.Add(new DongKetQuaQuanLySp(mot.ShopName, TenViec(viec), mot.TomTat, mot.Ok)));
    }

    /// <summary>Kết thúc lượt (xong / dừng / lỗi): nút sáng lại, dòng trạng thái = <paramref name="cau"/> nếu có.</summary>
    internal void KetThuc(string? cau)
    {
        UiDispatch.Run(() =>
        {
            DangChay = false;
            if (!string.IsNullOrWhiteSpace(cau)) { TrangThai = cau!; }
        });
    }
}
