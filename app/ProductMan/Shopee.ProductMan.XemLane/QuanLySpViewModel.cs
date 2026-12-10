using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>Một dòng của bảng kết quả Quản lý SP: shop · việc · kết quả.</summary>
public sealed record DongKetQuaQuanLySp(string Shop, string Viec, string KetQua, bool Ok);

/// <summary>
/// Cửa sổ <b>"Tự động Product Man"</b> (mở khi bấm một việc auto ở ribbon Product Man → nhóm "Tự động"): nút <b>Dừng</b>, dòng trạng thái và bảng kết quả theo shop. Các nút việc (Đồng bộ / Gắn video / Xoá bản nháp) nằm ở RIBBON.
/// <para><b>Không có logic nghiệp vụ ở đây</b>: VM chỉ giữ trạng thái hiển thị; việc thật do <see cref="XemLaneHost"/> làm (đóng cửa sổ xem cũ → đợi nó thoát → mở lại list shop → vòng shop trên extension). Delegate Dừng rót từ ngoài.
/// Cửa sổ KHÔNG modal, đóng cửa sổ KHÔNG dừng lượt (có nút Dừng); VM sống suốt app (do <c>XemLaneHost</c> giữ) nên đóng / mở lại vẫn thấy tiến độ lượt đang chạy.</para>
/// </summary>
public partial class QuanLySpViewModel : ObservableObject
{
    /// <summary>Tiêu đề hiển thị của cửa sổ.</summary>
    public const string TenHienThi = "Tự động Product Man";

    /// <summary>Ghi chú dưới bảng kết quả — nói thẳng điều người dùng hay quên về gắn video và xoá bản nháp.</summary>
    public const string GhiChu = "Gắn video cần Product Man đã khởi động xong (máy chủ video 127.0.0.1:17890); bản nháp gắn video xong sẽ được ĐĂNG. Xoá bản nháp xoá TOÀN BỘ bản nháp của mọi shop — không hoàn tác.";

    private readonly Action _dung;

    public QuanLySpViewModel(long accountId, string tenTaiKhoan, int soShop, Action dung)
    {
        AccountId = accountId;
        TenTaiKhoan = tenTaiKhoan;
        SoShop = soShop;
        _dung = dung;
        TrangThai = "Chọn việc ở ribbon Product Man (nhóm Tự động) để chạy lần lượt từng shop của tài khoản.";
    }

    /// <summary>Tài khoản của form này.</summary>
    public long AccountId { get; }

    public string TenTaiKhoan { get; }

    public int SoShop { get; private set; }

    /// <summary>Tiêu đề hiện trên cửa sổ.</summary>
    public string TieuDe => $"{TenHienThi} — {TenTaiKhoan}";

    /// <summary>Dòng mô tả dưới tiêu đề: tên tài khoản + số shop đã biết (0 = chưa đọc list shop lần nào).</summary>
    public string MoTa => SoShop > 0 ? $"{TenTaiKhoan} · {SoShop} shop" : $"{TenTaiKhoan} · chưa đọc list shop";

    /// <summary>Ghi chú dưới bảng kết quả (cho binding).</summary>
    public string GhiChuText => GhiChu;

    /// <summary>Nhật ký làn Xem (phía Product Man — KHÔNG vào ActivityLog check đơn): dòng mới nhất ở cuối, giữ tối đa <see cref="TranNhatKy"/> dòng.</summary>
    public ObservableCollection<string> NhatKy { get; } = new();

    /// <summary>Số dòng nhật ký tối đa giữ trong cửa sổ.</summary>
    public const int TranNhatKy = 300;

    /// <summary>Thêm một dòng nhật ký (gọi từ luồng bất kỳ).</summary>
    internal void GhiNhatKy(string dong)
    {
        XemLaneUi.Chay(() =>
        {
            NhatKy.Add($"{DateTime.Now:HH:mm:ss}  {dong}");
            while (NhatKy.Count > TranNhatKy) { NhatKy.RemoveAt(0); }
        });
    }

    /// <summary>Bảng kết quả theo shop của lượt gần nhất.</summary>
    public ObservableCollection<DongKetQuaQuanLySp> KetQua { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DungCommand))]
    private bool _dangChay;

    /// <summary>Dòng trạng thái: "Shop 3/12 · Tên shop · tiến độ extension" khi đang chạy; câu tổng kết khi xong.</summary>
    [ObservableProperty]
    private string _trangThai = string.Empty;

    /// <summary>Việc của lượt đang chạy / gần nhất (null = chưa chạy lượt nào).</summary>
    public ViecQuanLySp? ViecHienTai { get; private set; }

    [RelayCommand(CanExecute = nameof(DangChay))]
    private void Dung() => _dung();

    // ── Phần XemLaneHost gọi (có thể từ luồng nền → về UI thread) ─────────────────────────

    /// <summary>Bắt đầu lượt: xoá bảng kết quả, nút mờ, dòng trạng thái ban đầu.</summary>
    internal void BatDau(ViecQuanLySp viec, int soShop)
    {
        XemLaneUi.Chay(() =>
        {
            ViecHienTai = viec;
            if (soShop > 0) { SoShop = soShop; OnPropertyChanged(nameof(MoTa)); }
            KetQua.Clear();
            TrangThai = $"{viec.TenViec()}: đóng cửa sổ xem cũ, mở lại list shop...";
            DangChay = true;
        });
    }

    /// <summary>Tiến độ của shop đang chạy.</summary>
    internal void CapNhatTienDo(TienDoQuanLySp t)
    {
        XemLaneUi.Chay(() =>
        {
            if (!DangChay) { return; }
            if (t.TongShop > 0 && t.TongShop != SoShop) { SoShop = t.TongShop; OnPropertyChanged(nameof(MoTa)); }
            TrangThai = $"Shop {t.ShopSo}/{t.TongShop} · {t.ShopName} · {t.Text}";
        });
    }

    /// <summary>Thêm một dòng kết quả của một shop.</summary>
    internal void GhiKetQuaShop(ViecQuanLySp viec, KetQuaQuanLySpMotShop mot)
    {
        XemLaneUi.Chay(() => KetQua.Add(new DongKetQuaQuanLySp(mot.ShopName, viec.TenViec(), mot.TomTat, mot.Ok)));
    }

    /// <summary>Kết thúc lượt (xong / dừng / lỗi): nút sáng lại, dòng trạng thái = <paramref name="cau"/> nếu có.</summary>
    internal void KetThuc(string? cau)
    {
        XemLaneUi.Chay(() =>
        {
            DangChay = false;
            if (!string.IsNullOrWhiteSpace(cau)) { TrangThai = cau!; }
        });
    }
}
