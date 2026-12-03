namespace XuLyDonShopee.Core.Services;

// "Check đơn TỰ XOÁ SP đang bán" theo yêu cầu đã được người dùng GÕ XÁC NHẬN SỐ LƯỢNG ở Product Man (Hub giữ yêu cầu). PHẦN THUẦN + hợp đồng với Hub của module Đơn hàng — module này KHÔNG tham chiếu
// `Shopee.Core` nên mọi kiểu ở đây là bản RIÊNG; shell Suite (OrdersModuleHost.XoaSp.cs) dịch sang DTO / HubClient. Token Hub KHÔNG BAO GIỜ vào trình duyệt: C# làm mọi việc với Hub, extension chỉ là tay chân Shopee.

/// <summary>Yêu cầu xoá đang chờ của MỘT shop (Hub): <see cref="SoDaGo"/> = số SP người dùng đã gõ xác nhận (&gt; 0; yêu cầu cũ không có số này bị bỏ qua ở phía tìm), <see cref="SellerShopId"/> = shop_id Shopee.</summary>
public sealed record YeuCauXoaSp(long RequestId, long SellerShopId, string Mode, int SoDaGo);

/// <summary>Nội dung báo Hub (POST …/result). <see cref="DaXacNhan"/> = đọc lại đủ (live + bản nháp) nên biết từng id; false = đã gửi lệnh xoá mà không kết luận được (Hub giữ yêu cầu ở "unconfirmed").</summary>
public sealed record KetQuaBaoXoaSp(
    IReadOnlyList<long> DaXoa, IReadOnlyList<long> ChuaXoa, IReadOnlyList<long> DaGui, bool DaXacNhan, bool DungGiuaChung, string? ThongDiep);

/// <summary>
/// Đường của check đơn tới Hub cho việc xoá SP. MỌI hàm KHÔNG ném lỗi mạng ra ngoài (trả null / false) — runner coi "không biết" là "không làm gì" (phía an toàn).
/// </summary>
public interface IXoaSpTheoYeuCauHub
{
    /// <summary>Ghi nhận (best-effort, fire-and-forget, KHÔNG ném) check đơn VỪA GHÉ shop <paramref name="shopLogin"/> trọn vẹn — Hub dùng làm cờ "shop đang trong vòng check đơn" cho Product Man chọn đường xoá.</summary>
    void BaoGheShop(string shopLogin);

    /// <summary>Yêu cầu xoá ĐANG CHỜ của shop check đơn <paramref name="shopLogin"/> (qua seller shop ghép với shop này), hoặc null: không có / chưa ghép / yêu cầu CŨ không có số đã gõ / Hub lỗi.</summary>
    Task<YeuCauXoaSp?> TimYeuCauAsync(string shopLogin, CancellationToken ct);

    /// <summary>Id SP CÒN ĐỦ ĐIỀU KIỆN xoá của yêu cầu (Hub lọc lại lúc hỏi), hoặc null khi không lấy được.</summary>
    Task<IReadOnlyList<long>?> LayDanhSachXoaAsync(YeuCauXoaSp yeuCau, CancellationToken ct);

    /// <summary>Nhận / GIA HẠN giữ chỗ yêu cầu (status vẫn pending). false = bên khác đang giữ / yêu cầu không còn pending / Hub lỗi ⇒ KHÔNG xoá.</summary>
    Task<bool> GiuChoAsync(YeuCauXoaSp yeuCau, CancellationToken ct);

    /// <summary>Hỏi lại Hub NGAY TRƯỚC mỗi lô: yêu cầu còn là chính nó, còn pending, không bị bên khác giữ chỗ. false ⇒ dừng (đã huỷ / hết hạn / thay yêu cầu / bên khác giữ).</summary>
    Task<bool> VanDuocXoaAsync(YeuCauXoaSp yeuCau, CancellationToken ct);

    /// <summary>Báo kết quả (kèm tên bên thực thi). false = Hub không nhận (409 bị bên khác giữ / lỗi mạng).</summary>
    Task<bool> BaoKetQuaAsync(YeuCauXoaSp yeuCau, KetQuaBaoXoaSp ketQua, CancellationToken ct);

    /// <summary>NHẢ giữ chỗ của chính mình khi bỏ giữa chừng TRƯỚC khi gửi lệnh xoá nào — để extension seller-sync claim được ngay. Best-effort: false = không nhả được (lease tự hết sau vài chục phút).</summary>
    Task<bool> NhaChoAsync(YeuCauXoaSp yeuCau, CancellationToken ct);
}

/// <summary>Kết cục MỘT lô xoá gửi xuống extension.</summary>
public enum KetCucLoXoa
{
    /// <summary>Shopee nhận (200 + code 0).</summary>
    Ok,
    /// <summary>Shopee từ chối RÕ (chắc chắn chưa xoá lô này).</summary>
    TuChoi,
    /// <summary>Đã gửi nhưng không kết luận được (mạng rớt, 5xx, JSON lạ…): lô CÓ THỂ đã xoá.</summary>
    KhongRo,
    /// <summary>Extension chưa gửi POST nào (tab sai / thiếu cookie / id sai…): chắc chắn chưa xoá.</summary>
    ChuaGui,
}

/// <summary>Luật thuần của bước xoá SP (test không cần trình duyệt / Hub).</summary>
public static class XoaSpTheoYeuCau
{
    /// <summary>Số SP mỗi lô gửi extension (khớp <c>LIMITS.deleteBatch</c> của lõi seller-sync và <c>TRAN_ID_MOI_LENH</c> của extension).</summary>
    public const int SoSpMoiLo = 20;

    /// <summary>Tự động chỉ được xoá khi có số đã gõ và số SP còn đủ điều kiện KHÔNG vượt số đó (không bao giờ xoá nhiều hơn người dùng đã gõ).</summary>
    public static bool DuocXoaTuDong(int soDaGo, int soConDuDieuKien) => soDaGo > 0 && soConDuDieuKien > 0 && soConDuDieuKien <= soDaGo;

    /// <summary>Chia id thành các lô ≤ <see cref="SoSpMoiLo"/>, giữ thứ tự, bỏ trùng.</summary>
    public static IReadOnlyList<IReadOnlyList<long>> ChiaLo(IEnumerable<long> ids)
    {
        var lo = new List<IReadOnlyList<long>>();
        var cur = new List<long>();
        foreach (var id in ids.Distinct())
        {
            cur.Add(id);
            if (cur.Count == SoSpMoiLo) { lo.Add(cur); cur = new List<long>(); }
        }

        if (cur.Count > 0) { lo.Add(cur); }
        return lo;
    }

    /// <summary>Đọc gói <c>productDelete</c> của extension: <c>{ok:true, ketCuc:"ok|tu-choi|khong-ro"}</c> hoặc <c>{ok:false}</c> (chưa gửi). Gói thiếu / hỏng ⇒ <see cref="KetCucLoXoa.KhongRo"/> (đã chờ gói = có thể đã gửi).</summary>
    public static (KetCucLoXoa KetCuc, string? LyDo) PhanTichGoiXoa(string? duLieu)
    {
        if (string.IsNullOrWhiteSpace(duLieu)) { return (KetCucLoXoa.KhongRo, "extension không trả gói kết quả xoá"); }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(duLieu);
            var g = doc.RootElement;
            if (g.ValueKind != System.Text.Json.JsonValueKind.Object) { return (KetCucLoXoa.KhongRo, "gói kết quả xoá không phải object"); }
            string? Chuoi(string k) => g.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
            var ok = g.TryGetProperty("ok", out var o) && o.ValueKind == System.Text.Json.JsonValueKind.True;
            if (!ok) { return (KetCucLoXoa.ChuaGui, Chuoi("error") ?? Chuoi("loai") ?? "extension không gửi được lệnh xoá"); }
            return (Chuoi("ketCuc") switch
            {
                "ok" => KetCucLoXoa.Ok,
                "tu-choi" => KetCucLoXoa.TuChoi,
                _ => KetCucLoXoa.KhongRo,
            }, Chuoi("ly_do"));
        }
        catch (Exception ex)
        {
            return (KetCucLoXoa.KhongRo, "gói kết quả xoá không đọc được: " + ex.Message);
        }
    }
}
