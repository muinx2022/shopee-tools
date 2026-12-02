using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.Services;

// Phần TỰ GHÉP của DongBoSanPhamVong (luật cũ của plan 2026-11-30, không đổi): ghép seller shop ↔ shop check đơn trên Hub khi biết chắc cả hai đầu. Chạy SAU lượt ghé đầu tiên đẩy được và SAU khi chốt xong.
public sealed partial class DongBoSanPhamVong
{
    /// <summary>
    /// Sau lượt ghé đầu tiên đẩy được / sau chốt: tên shop_info không khớp ⇒ KHÔNG tự ghép (ghép tay trong Product Man; U2: Hub của vòng báo shop ĐÃ ghép thì bật cờ đã-ghép ngay); khớp ⇒ thử tự ghép.
    /// Thời gian ghép nằm TRONG hạn callback kết thúc của runner (<see cref="ShopFlowRunner.HanGoiApp"/>, 4 phút) — tab shop vẫn bị giữ trong lúc ghép.
    /// </summary>
    private async Task SauThanhCongAsync(string nhan, string spShopIdChuoi, bool tenKhop, CancellationToken ct)
    {
        if (!long.TryParse(spShopIdChuoi, NumberStyles.None, CultureInfo.InvariantCulture, out var spShopId))
        {
            return;
        }

        if (!tenKhop)
        {
            _log($"Đồng bộ SP: tên shop_info KHÔNG khớp tên đăng nhập / tên hiển thị duy nhất của \"{nhan}\" — KHÔNG tự ghép; ghép tay trong Product Man.");
            // U2: danh sách seller shop CỦA VÒNG (đã hỏi ở đầu lượt, KHÔNG hỏi Hub thêm) cho thấy shop này ĐÃ có ghép (người dùng ghép tay từ trước) ⇒ bật cờ đã-ghép ngay.
            if (_sellerShopsDauVong?.FirstOrDefault(s => s.ShopId == spShopId)?.OrdersShopId is { } daGhepVoi)
            {
                _services.Results.DatDaTuGhep(_accountId, nhan);
                _log($"Đồng bộ SP: Hub báo shop \"{nhan}\" ĐÃ ghép với shop check đơn #{daGhepVoi} (ghép tay trong Product Man) — ghi nhận.");
            }

            return;
        }

        if (_services.Results.GetDongBoSp(_accountId, nhan) is { } moi)
        {
            using var hanGhep = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hanGhep.CancelAfter(_hanDayHub);
            await ThuGhepAsync(moi, spShopId, ct, hanGhep.Token).ConfigureAwait(false);
        }
    }

    /// <summary>Shop đã đồng bộ được mà chưa ghép + chưa tự ghép + lượt đọc gần nhất KHỚP TÊN ⇒ thử ghép lại, tối đa một lần/24 giờ, KHÔNG đụng Shopee.</summary>
    private async Task ThuGhepLaiAsync(TrangThaiDongBoSp dong, DateTime now, CancellationToken ct)
    {
        var daDongBo = dong.SpSyncAt is not null && long.TryParse(dong.SpShopId, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        if (!LichDongBoSp.NenThuGhepLai(daDongBo, dong.SpDaTuGhep, dong.SpTenKhop, dong.SpGhepThuAt, now)
            || !long.TryParse(dong.SpShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var spShopId))
        {
            return;
        }

        await ThuGhepTrongHoiAsync(dong, spShopId, ct).ConfigureAwait(false);
    }

    private async Task ThuGhepTrongHoiAsync(TrangThaiDongBoSp dong, long sellerShopId, CancellationToken ct)
    {
        using var han = CancellationTokenSource.CreateLinkedTokenSource(ct);
        han.CancelAfter(HanGhepTrongHoi);
        await ThuGhepAsync(dong, sellerShopId, ct, han.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// TỰ GHÉP seller shop <paramref name="sellerShopId"/> với shop check đơn trên Hub (luật: <see cref="DongBoSanPham.QuyetDinhTuGhep"/>) — CHỈ gọi khi lượt đọc khớp TÊN
    /// (<c>sp_ten_khop</c>; vòng sửa 1, S1). Đọc TƯƠI hai danh sách. Lỗi KHÔNG làm lượt đồng bộ thành lỗi — chỉ log, lần sau thử lại. Mỗi lần gọi Hub hạn
    /// <see cref="HanHoiHub"/>, tất cả nằm trong <paramref name="hanChung"/>.
    /// <list type="bullet">
    /// <item>Đọc tươi thấy shop ĐÃ có ghép (của người dùng hay lần trước) ⇒ bật <c>sp_da_tu_ghep</c>: người dùng bỏ ghép sau đó thì máy này không ghép lại (S2).</item>
    /// <item>PUT lỗi / hết giờ (không rõ Hub đã lưu chưa) ⇒ đọc lại danh sách MỘT lần; thấy đã ghép thì bật cờ (S2).</item>
    /// </list>
    /// </summary>
    private async Task ThuGhepAsync(TrangThaiDongBoSp dong, long sellerShopId, CancellationToken ct, CancellationToken hanChung)
    {
        var nhan = dong.ShopLogin;
        if (!dong.SpTenKhop)
        {
            _log($"Đồng bộ SP: shop \"{nhan}\" chưa có lượt đọc nào KHỚP TÊN — không tự ghép (ghép tay trong Product Man).");
            return;
        }

        if (_services.LaySellerShopsTuHub is null || _services.LayShopCheckDonTuHub is null || _services.TuGhepShopCheckDon is null)
        {
            return;
        }

        // Ghi mốc THỬ ngay từ đầu, bất kể kết cục: "tối đa một lần mỗi 24 giờ" phải đúng cả khi Hub lỗi, khi ghép đã có sẵn, và khi ném giữa chừng.
        _services.Results.GhiMocThuGhep(_accountId, nhan, Now());

        try
        {
            // Dữ liệu TƯƠI (không dùng bản nhớ đầu vòng): người dùng có thể vừa ghép tay giữa chừng.
            // T2: Hub hỏng ở BẤT KỲ chỗ nào của nhánh ghép ⇒ tắt vòng và DỪNG NGAY (không hỏi tiếp danh sách thứ hai).
            var sellerShops = await HoiHubAsync(c => _services.LaySellerShopsTuHub(c), ct, hanChung, _hanHoiHub).ConfigureAwait(false);
            if (sellerShops is null)
            {
                TatVongVeHubHong($"đọc danh sách seller shop để tự ghép \"{nhan}\"");
                return;
            }

            var ordersShops = await HoiHubAsync(c => _services.LayShopCheckDonTuHub(c), ct, hanChung, _hanHoiHub).ConfigureAwait(false);
            if (ordersShops is null)
            {
                TatVongVeHubHong($"đọc danh sách shop check đơn để tự ghép \"{nhan}\"");
                return;
            }

            var q = DongBoSanPham.QuyetDinhTuGhep(sellerShopId, dong.SpDaTuGhep, nhan, sellerShops, ordersShops);
            switch (q.Kq)
            {
                case KetQuaTuGhep.Ghep:
                {
                    var ok = await GhepHubAsync(sellerShopId, q.OrdersShopId!.Value, ct, hanChung).ConfigureAwait(false);
                    if (ok == true)
                    {
                        _services.Results.DatDaTuGhep(_accountId, nhan);
                        _log($"Đã tự ghép \"{nhan}\" với shop check đơn trên Hub (shop_id Shopee {sellerShopId} ↔ shop check đơn #{q.OrdersShopId}).");
                    }
                    else
                    {
                        // Không rõ Hub đã lưu chưa (PUT lỗi / hết giờ / trả false): đọc lại MỘT lần — đã ghép rồi thì bật cờ, kẻo lần sau PUT lại một thứ đã có.
                        var lai = await HoiHubAsync(c => _services.LaySellerShopsTuHub(c), ct, hanChung, _hanHoiHub).ConfigureAwait(false);
                        if (lai is null)
                        {
                            TatVongVeHubHong($"đọc lại danh sách seller shop sau khi ghép \"{nhan}\" không rõ kết quả");
                        }
                        else if (lai.FirstOrDefault(s => s.ShopId == sellerShopId)?.OrdersShopId is not null)
                        {
                            _services.Results.DatDaTuGhep(_accountId, nhan);
                            _log($"Đồng bộ SP: ghép \"{nhan}\" — PUT báo không chắc nhưng đọc lại thấy Hub ĐÃ ghép; ghi nhận.");
                        }
                        else
                        {
                            _log($"Đồng bộ SP: ghép \"{nhan}\" chưa được — lần sau thử lại.");
                        }
                    }

                    break;
                }

                case KetQuaTuGhep.DaCoGhep:
                    _services.Results.DatDaTuGhep(_accountId, nhan);   // S2: kể cả do người dùng ghép tay — họ bỏ ghép thì KHÔNG ghép lại
                    break;

                case KetQuaTuGhep.ChuaCoDongTrenHub:
                    _log($"Đồng bộ SP: Hub chưa có shop check đơn mang tên \"{nhan}\" (báo danh chạy nền chưa xong?) — chưa ghép, lần sau thử lại.");
                    break;

                case KetQuaTuGhep.NhieuUngVien:
                    _log($"Đồng bộ SP: Hub có NHIỀU shop check đơn mang tên \"{nhan}\" — không đoán, KHÔNG ghép (ghép tay trong Product Man).");
                    break;

                case KetQuaTuGhep.UngVienDaCoNguoiGhep:
                    _log($"Đồng bộ SP: shop check đơn \"{nhan}\" đang được một shop bán KHÁC ghép — KHÔNG giành (kiểm tra trong Product Man).");
                    break;

                default:
                    break; // đã tự ghép / không thấy seller shop: không làm gì, không ồn
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"Đồng bộ SP: tự ghép \"{nhan}\" lỗi — {ex.Message}; lần sau thử lại.");
        }
    }

    private void TatVongVeHubHong(string viec)
    {
        _vongDaTat = true;
        _log($"Đồng bộ SP: Hub không trả lời khi {viec} — TẮT bước này cho hết vòng (không hỏi thêm; lần sau thử lại).");
    }

    /// <summary>PUT ghép. <c>true</c> = Hub đã lưu; <c>false</c> = Hub từ chối; <c>null</c> = lỗi / hết giờ (KHÔNG rõ Hub đã lưu chưa). Huỷ của người dùng ⇒ ném.</summary>
    private async Task<bool?> GhepHubAsync(long sellerShopId, long ordersShopId, CancellationToken ct, CancellationToken hanChung)
    {
        try
        {
            using var het = CancellationTokenSource.CreateLinkedTokenSource(ct, hanChung);
            het.CancelAfter(_hanHoiHub);
            return await _services.TuGhepShopCheckDon!(sellerShopId, ordersShopId, het.Token).WaitAsync(het.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"Đồng bộ SP: PUT ghép lỗi — {ex.Message}");
            return null;
        }
    }
}
