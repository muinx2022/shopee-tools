using System.Windows;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Cửa sổ "Tự động Product Man" (tiến độ + kết quả theo shop + nhật ký làn Xem) — KHÔNG modal, đóng không dừng lượt (VM sống ở <see cref="XemLaneHost"/>). Toàn bộ trạng thái + lệnh nằm ở <see cref="QuanLySpViewModel"/>.
/// </summary>
public partial class QuanLySpWindow : Window
{
    public QuanLySpWindow()
    {
        InitializeComponent();
    }

    public QuanLySpWindow(QuanLySpViewModel vm) : this()
    {
        DataContext = vm;
    }
}
