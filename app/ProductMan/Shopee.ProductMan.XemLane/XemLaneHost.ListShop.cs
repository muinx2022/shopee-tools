using System;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>"Mở list shop"</b> của host làn Xem (nút ribbon Product Man → nhóm "Tự động"): mở Brave SẠCH + extension bằng hồ sơ RIÊNG cho xem của tài khoản (<c>profiles/xem/&lt;id&gt;-&lt;kind&gt;</c>)
/// → SSO "Kênh Người bán" → trang chọn shop → đọc danh sách shop (đổ vào lưới Shops của check đơn qua <see cref="IXemLaneServices.OnShopListRead"/>) → <b>DỪNG</b>, không đóng cửa sổ.
/// <para>Bấm lại khi cửa sổ xem của CHÍNH tài khoản này còn sống ⇒ chỉ đưa lên trước, KHÔNG mở lại và KHÔNG giết. Cửa sổ để lại đóng khi: "Đóng list shop" · mở lượt xem cho tài khoản khác ·
/// bấm một việc tự động · thoát app · guard hồ sơ (<see cref="ICuaSoXemGuard"/>) · (trình duyệt nằm trong Job Object KILL_ON_JOB_CLOSE). Check đơn KHÔNG còn đóng nó.</para>
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>"Mở list shop" cho tài khoản CHỈ ĐỊNH (null = <see cref="IXemLaneServices.DefaultAccountId"/>), báo kết cục thật qua <paramref name="baoKetCuc"/>.</summary>
    internal Task MoListShopChoTaiKhoanAsync(long? accountId, Action<KetCuc>? baoKetCuc = null) => MoTrenHoSoXemAsync(
        tenViec: "Mở list shop",
        accountIdChiDinh: accountId,
        dungLaiCuaSoCungTaiKhoan: true,
        cauBatDau: "Mở list shop: mở Brave sạch + extension bằng hồ sơ RIÊNG cho xem của tài khoản này (song song với check đơn, không dừng gì) → SSO 'Kênh Người bán' → trang chọn shop, rồi DỪNG (cửa sổ để nguyên cho bạn xem).",
        trangThaiBatDau: "Đang mở list shop trên hồ sơ riêng — lần đầu phải đăng nhập + có thể chờ bạn nhập mã, vài phút...",
        than: async (phien, login, ct) =>
        {
            var result = await ThanMoListShop(phien, login, ct);
            if (result.Captcha)
            {
                return KetLuan.Chung(
                    "Mở list shop: PHÁT HIỆN captcha/verify" + DuoiCauTheoCuaSo(phien)
                    + " Xác minh xong thì bấm lại nút.");
            }
            if (result.Error is not null)
            {
                return new KetLuan(
                    "Mở list shop chưa xong: " + result.Error + DuoiCauTheoCuaSo(phien),
                    "Mở list shop: " + result.Error);
            }
            return KetLuan.Chung(
                $"Mở list shop OK: {result.Shops.Count} shop — cửa sổ Brave đang ở trang chọn shop, để nguyên cho bạn thao tác. "
                + "Bấm 'Đóng list shop' (ribbon Product Man) khi xem xong.");
        },
        baoKetCuc: baoKetCuc);

    /// <summary>Đường vào của ribbon Product Man cho "Mở list shop": chạy rồi ÁNH XẠ kết cục thật thành (đã mở?, câu). Không ném.</summary>
    public async Task<(bool DaMo, string Cau)> MoListShopChoTuDongAsync(long accountId)
    {
        KetCuc? kc = null;
        await MoListShopChoTaiKhoanAsync(accountId, k => kc = k);
        return AnhXaKetCucMoListShop(kc, TrangThai);
    }

    /// <summary>PURE — kết cục khung xem → (đã mở list shop?, câu cho người dùng). DangBan ⇒ KHÔNG bắt đầu, nói rõ việc đang giữ cửa sổ.</summary>
    internal static (bool DaMo, string Cau) AnhXaKetCucMoListShop(KetCuc? kc, string? trangThai)
    {
        var chuaRo = string.IsNullOrWhiteSpace(trangThai) ? "Đã mở list shop." : trangThai!;
        return kc?.Kieu switch
        {
            KieuKetCuc.DangBan => (false, $"Cửa sổ xem đang bận ({(string.IsNullOrWhiteSpace(kc.ThongDiep) ? "một lượt khác" : kc.ThongDiep)}) — đợi xong hoặc bấm 'Đóng list shop' rồi thử lại."),
            KieuKetCuc.KhongCoTaiKhoan => (false, string.IsNullOrWhiteSpace(kc.ThongDiep) ? "Chưa chọn tài khoản." : char.ToUpperInvariant(kc.ThongDiep![0]) + kc.ThongDiep[1..]),
            KieuKetCuc.BiChanTinhNang => (false, chuaRo),
            KieuKetCuc.BiHuy => (false, "Đã dừng — chưa mở list shop."),
            KieuKetCuc.Loi => (false, $"Lỗi mở list shop: {kc.ThongDiep}"),
            _ => (true, chuaRo),
        };
    }
}
