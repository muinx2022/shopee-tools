using System;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>Log của "Tự động Product Man"</b>: từ 11/12/2026 không còn cửa sổ tiến độ — mọi dòng nhật ký của làn Xem (đóng / mở list shop, tiến độ từng shop, KẾT QUẢ từng shop, tổng kết lượt, lỗi, lượt tự xoá SP)
/// được phát qua <see cref="NhatKyTuDong"/> để ô log của Product Man (<c>MainViewModel.LogText</c>) hiện. Tệp nhật ký xem-lane (<c>XemLaneFileLog</c>) vẫn ghi y như cũ trong <see cref="Log"/>.
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>Tiền tố mọi dòng của việc tự động trong log Product Man.</summary>
    internal const string TienToLogTuDong = "[Tự động]";

    /// <summary>Tiền tố dòng của làn Xem KHÔNG thuộc việc tự động (Mở shop, đóng cửa sổ list shop…) trong log Product Man.</summary>
    internal const string TienToLogXem = "[Cửa sổ xem]";

    /// <summary>Một dòng log đã định dạng cho log Product Man (luồng bất kỳ — người nghe tự chuyển về UI thread, nên gom lô).</summary>
    public event Action<string>? NhatKyTuDong;

    /// <summary>Nhịp tối thiểu giữa hai dòng TIẾN ĐỘ cùng một shop (chữ tiến độ của extension đổi theo từng SP — không đẩy hết vào log). Test đặt 0.</summary>
    internal TimeSpan NhipLogTienDo { get; set; } = TimeSpan.FromSeconds(5);

    private readonly object _khoaLogTienDo = new();
    private string _tienDoLogCuoi = string.Empty;
    private int _shopLogCuoi = -1;
    private long _lucLogTienDo;

    /// <summary>PURE — dòng log Product Man từ một dòng nhật ký xem-lane: dòng của việc tự động / tự xoá mang <c>[Tự động]</c>, còn lại mang <c>[Cửa sổ xem]</c>; tên tài khoản (nếu có) ngay sau tiền tố.</summary>
    internal static string DinhDangLogTuDong(string? taiKhoan, string cau)
    {
        const string cu = "[Tự động Product Man]";
        var thuocTuDong = cau.StartsWith(cu, StringComparison.Ordinal) || cau.StartsWith("[Tự xoá SP đang bán]", StringComparison.Ordinal);
        var than = cau.StartsWith(cu, StringComparison.Ordinal) ? cau[cu.Length..].TrimStart() : cau;
        var tk = string.IsNullOrWhiteSpace(taiKhoan) ? string.Empty : $"[{taiKhoan}] ";
        return $"{(thuocTuDong ? TienToLogTuDong : TienToLogXem)} {tk}{than}";
    }

    private void PhatNhatKyTuDong(string? taiKhoan, string cau)
    {
        var h = NhatKyTuDong;
        if (h is null) { return; }
        try { h(DinhDangLogTuDong(taiKhoan, cau)); } catch { /* người nghe hỏng không được làm vỡ khung */ }
    }

    /// <summary>
    /// Ghi một dòng TIẾN ĐỘ vào log Product Man: shop mới ⇒ ghi ngay; cùng shop thì chỉ khi chữ đổi VÀ đã qua <see cref="NhipLogTienDo"/> kể từ dòng tiến độ trước.
    /// Kết quả từng shop + tổng kết đã ghi riêng qua <see cref="Log"/> (không qua nhịp này).
    /// </summary>
    private void GhiTienDoVaoLog(string email, TienDoQuanLySp p)
    {
        var chu = ChuTienDoTuDong(p);
        lock (_khoaLogTienDo)
        {
            var bay = Environment.TickCount64;
            var shopMoi = p.ShopSo != _shopLogCuoi;
            if (!shopMoi && (chu == _tienDoLogCuoi || bay - _lucLogTienDo < (long)NhipLogTienDo.TotalMilliseconds)) { return; }
            _tienDoLogCuoi = chu;
            _shopLogCuoi = p.ShopSo;
            _lucLogTienDo = bay;
        }
        PhatNhatKyTuDong(email, "[Tự động Product Man] " + chu);
    }
}
