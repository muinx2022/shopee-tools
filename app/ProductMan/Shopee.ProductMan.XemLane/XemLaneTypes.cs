namespace Shopee.ProductMan.XemLane;

/// <summary>Loại kết cục của một lượt trên khung xem (<see cref="XemLaneHost.MoTrenHoSoXemAsync"/>).</summary>
internal enum KieuKetCuc
{
    /// <summary>Không có tài khoản để chạy (không chỉ định, không có mặc định / tài khoản đã xoá).</summary>
    KhongCoTaiKhoan,
    /// <summary>Bị chặn ở cửa vào vì tính năng chưa hỗ trợ cho tài khoản vào thẳng.</summary>
    BiChanTinhNang,
    /// <summary>Một lượt xem khác đang mở dở — khung TỪ CHỐI im lặng (không đụng gì).</summary>
    DangBan,
    /// <summary>Thân lệnh chạy xong (kết quả chi tiết do thân tự ghi).</summary>
    HoanTat,
    /// <summary>Bị huỷ giữa chừng (Dừng / Đóng list shop).</summary>
    BiHuy,
    /// <summary>Thân lệnh (hoặc khung) ném lỗi.</summary>
    Loi,
}

/// <summary>Kết cục một lượt khung xem. <see cref="ThongDiep"/>: tên việc đang giữ cửa sổ (DangBan), câu tổng kết (HoanTat) hoặc lỗi (Loi).</summary>
internal sealed record KetCuc(KieuKetCuc Kieu, string? ThongDiep);

/// <summary>Kết luận thân lệnh: dòng ghi nhật ký + dòng ô trạng thái.</summary>
internal sealed record KetLuan(string Nhat, string TrangThai)
{
    public static KetLuan Chung(string cau) => new(cau, cau);
}
