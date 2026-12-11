using System;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// Trạng thái (KHÔNG giao diện) của lượt <b>"Tự động Product Man"</b> đang / vừa chạy: tài khoản, việc, đang chạy hay không, câu tiến độ gần nhất.
/// Từ 11/12/2026 không còn cửa sổ tiến độ: mọi dòng tiến độ / kết quả từng shop / tổng kết đi vào ô log của Product Man (<see cref="XemLaneHost.NhatKyTuDong"/>);
/// lớp này chỉ để host biết "đang có lượt nào" (chặn chạy đúp) và để test soi. Giữ suốt đời host (một lượt một lúc).
/// </summary>
internal sealed class LuotTuDong
{
    private volatile bool _dangChay;
    private volatile string _trangThai = string.Empty;
    private ViecQuanLySp? _viec;

    public LuotTuDong(long accountId, string tenTaiKhoan)
    {
        AccountId = accountId;
        TenTaiKhoan = tenTaiKhoan;
    }

    /// <summary>Tài khoản check đơn của lượt.</summary>
    public long AccountId { get; }

    public string TenTaiKhoan { get; }

    /// <summary>Đang chạy (kể cả lúc còn chờ lượt xem cũ thoát).</summary>
    public bool DangChay => _dangChay;

    /// <summary>Việc của lượt đang chạy / gần nhất (null = chưa chạy lượt nào).</summary>
    public ViecQuanLySp? ViecHienTai => _viec;

    /// <summary>Câu tiến độ / tổng kết gần nhất (chỉ để test soi — người dùng đọc ở log Product Man).</summary>
    public string TrangThai => _trangThai;

    internal void BatDau(ViecQuanLySp viec)
    {
        _viec = viec;
        _trangThai = $"{viec.TenViec()}: đóng cửa sổ xem cũ, mở lại list shop...";
        _dangChay = true;
    }

    internal void CapNhatTienDo(TienDoQuanLySp t)
    {
        if (!_dangChay) { return; }
        _trangThai = $"Shop {t.ShopSo}/{t.TongShop} · {t.ShopName} · {t.Text}";
    }

    internal void KetThuc(string? cau)
    {
        _dangChay = false;
        if (!string.IsNullOrWhiteSpace(cau)) { _trangThai = cau!; }
    }
}
