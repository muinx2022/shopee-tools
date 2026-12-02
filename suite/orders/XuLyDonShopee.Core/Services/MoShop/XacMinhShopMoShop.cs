namespace XuLyDonShopee.Core.Services.MoShop;

/// <summary>
/// Nhịp của bước <b>xác minh shop sau <c>openShopDetail</c></b> (X6): đọc <c>shop_info</c> LẶP tới khi chắc, thay vì một lần.
/// Production = <see cref="MacDinh"/> (cách 1,5 giây, tối đa 12 giây, chờ ≥ 5 giây kể từ lần đọc ĐẦU rồi mới kết luận SAI shop); test rút ngắn bằng cách gán vào phiên.
/// <para>Vì sao không một lần: ngay sau khi tab shop mở, <c>shop_info</c> có thể còn là của phiên TRƯỚC (shop sticky) hoặc chưa chuyển sang shop mới — một lần đọc ra "ok" nhầm
/// (mở nhầm shop = hỏng nặng nhất) hoặc "sai" nhầm (đóng oan tab).</para>
/// </summary>
internal sealed record TuyChonXacMinhShop(TimeSpan Nhip, TimeSpan Tran, TimeSpan ChoKetLuanSai)
{
    public static readonly TuyChonXacMinhShop MacDinh = new(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(5));
}

/// <summary>Kết luận của <see cref="XacMinhShopMoShop.Quyet"/> sau mỗi lần đọc.</summary>
internal enum KetLuanXacMinhShop
{
    /// <summary>Chưa chắc — đọc tiếp (nếu còn hạn).</summary>
    DocTiep,
    /// <summary>HAI lần đọc liên tiếp đều ra đúng shop yêu cầu.</summary>
    DungShop,
    /// <summary>HAI lần đọc liên tiếp đều ra CÙNG MỘT shop khác, và đã quá <see cref="TuyChonXacMinhShop.ChoKetLuanSai"/> kể từ lần đọc đầu.</summary>
    SaiShop,
}

/// <summary>Hàm THUẦN của X6 — test ma trận không cần cầu nối.</summary>
internal static class XacMinhShopMoShop
{
    /// <summary>
    /// <paramref name="cacLan"/> = các lần đọc theo thứ tự (thời điểm kể từ lúc bắt đầu xác minh, kết quả). Chỉ nhìn HAI lần cuối:
    /// cả hai <c>Ok</c> và cùng id = <paramref name="sellerShopId"/> → <see cref="KetLuanXacMinhShop.DungShop"/>; cả hai <c>Ok</c>, cùng một id KHÁC, và lần cuối cách lần ĐẦU TIÊN ≥ <c>ChoKetLuanSai</c> →
    /// <see cref="KetLuanXacMinhShop.SaiShop"/>; còn lại (một lần lỗi, hai id khác nhau, chưa đủ hai lần, chưa đủ thời gian chờ) → <see cref="KetLuanXacMinhShop.DocTiep"/>.
    /// <para><b>Z5</b> — <paramref name="chonTheoNhan"/>: dòng picker được chọn theo NHÃN (không có dòng nào mang đúng rowKey = shop_id yêu cầu) là bằng chứng YẾU hơn: shop_id của phiên TRƯỚC (sticky) có thể
    /// CHÍNH LÀ shop yêu cầu trong khi dòng bấm nhầm mở shop khác, nên hai lần đọc khớp ngay sau khi mở chưa đủ — kết luận ĐÚNG cũng phải qua mốc <c>ChoKetLuanSai</c> (cùng mốc với kết luận SAI) và hai lần liên tiếp.
    /// Chọn theo rowKey thì như cũ (rowKey = shop_id đã là bằng chứng).</para>
    /// </summary>
    public static KetLuanXacMinhShop Quyet(
        IReadOnlyList<(TimeSpan Luc, KetQuaDocShop Ket)> cacLan, long sellerShopId, TuyChonXacMinhShop tuyChon, bool chonTheoNhan = false)
    {
        if (cacLan.Count < 2) { return KetLuanXacMinhShop.DocTiep; }
        var cuoi = cacLan[^1];
        var truoc = cacLan[^2];
        if (!cuoi.Ket.Ok || !truoc.Ket.Ok || cuoi.Ket.ShopId != truoc.Ket.ShopId) { return KetLuanXacMinhShop.DocTiep; }
        if (cuoi.Ket.ShopId == sellerShopId)
        {
            return chonTheoNhan && cuoi.Luc - cacLan[0].Luc < tuyChon.ChoKetLuanSai ? KetLuanXacMinhShop.DocTiep : KetLuanXacMinhShop.DungShop;
        }
        return cuoi.Luc - cacLan[0].Luc >= tuyChon.ChoKetLuanSai ? KetLuanXacMinhShop.SaiShop : KetLuanXacMinhShop.DocTiep;
    }
}
