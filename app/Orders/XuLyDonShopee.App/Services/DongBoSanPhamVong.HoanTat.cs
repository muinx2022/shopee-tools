using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.Services;

// Phần HOÀN TẤT lượt ghé của DongBoSanPhamVong: đẩy phần tạm lên Hub → commit tiến độ → (pha chốt) gửi LỆNH CHỐT RIÊNG cho Hub → ghi sổ.
public sealed partial class DongBoSanPhamVong
{
    /// <summary>Loại lỗi nội bộ: lỗi RIÊNG của lượt này (Hub từ chối riêng dữ liệu shop — 4xx khác 401/403/408/429 hoặc lỗi dữ liệu khi dựng yêu cầu —, vi phạm chốt chất lượng, chốt bị từ chối, đối chứng hỏng) — tính vào lỗi liên tiếp của lượt, KHÔNG tắt vòng, KHÔNG tính vào bộ đếm lỗi lặp của Shopee.</summary>
    private const string LoaiLoiRiengLuot = "hub-tu-choi";

    private enum KetCucChot
    {
        /// <summary>Hub báo <c>finalized</c>.</summary>
        ThanhCong,

        /// <summary>Hub có lượt đồng bộ MỚI HƠN lúc lượt đọc bắt đầu (Product Man / máy khác) ⇒ BỎ lượt, KHÔNG chốt.</summary>
        HubDaDongBo,

        /// <summary>Không chốt vì luật (quá nhiều nghi vấn / số live giữ quá thấp) ⇒ lượt kết thúc ở trạng thái lỗi.</summary>
        TuChoi,

        /// <summary>Hub lỗi giữa chừng ⇒ không chốt; lượt ghé sau làm lại pha chốt.</summary>
        LoiHub,

        /// <summary>Hub CHƯA deploy lệnh chốt đọc dần (404 / route lạ) ⇒ KHÔNG chốt, KHÔNG tính lỗi lượt, giữ tiến độ (H5): app mới chạy với Hub cũ phải an toàn.</summary>
        HubChuaHoTro,
    }

    /// <summary>Kế hoạch chốt đã tính + gửi (E2): <see cref="SyncId"/> và danh sách id mất (đã ghi dạng chuỗi) — lưu vào tiến độ để lượt ghé sau gửi lại ĐÚNG kế hoạch này.</summary>
    private sealed record KeHoachGuiChot(string SyncId, string IdMat);

    private sealed record KqChot(KetCucChot Loai, string? Loi = null, DateTime? Moc = null, bool DuongTruyen = false, int SoMat = 0, KeHoachGuiChot? KeHoach = null);

    private async Task HoanTatGheAsync(Ghe ghe, CancellationToken ct)
    {
        var nhan = ghe.Nhan;
        var tienDo = ghe.TienDo ?? ghe.TienDoGoc;
        if (tienDo is null)
        {
            DongVaGhi(ghe, KetCuc.Hoan, () => HoanGhe(ghe));
            return;
        }

        using var hanHub = CancellationTokenSource.CreateLinkedTokenSource(ct);
        hanHub.CancelAfter(_hanDayHub);
        var dong = _services.Results.GetDongBoSp(_accountId, nhan);
        var tenShop = ghe.ShopTenDoc ?? dong?.SpShopTen;

        // ── (4) đẩy Hub MỘT phần tạm (upsert, KHÔNG chốt): Hub lỗi ⇒ KHÔNG lưu vị trí, lần sau đọc lại đúng các trang đó ──
        if (ghe.ItemsMoi.Count > 0)
        {
            if (!long.TryParse(tienDo.ShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var hubShopId))
            {
                DongLoi(ghe, "shop_id của lượt đọc không hợp lệ — không đẩy.", DongBoSanPham.LoiKhacShop, boLuot: true);
                return;
            }

            var day = await DayPhanTamAsync(ghe, hubShopId, tenShop, ct, hanHub.Token).ConfigureAwait(false);
            if (!day.Ok)
            {
                // T1: SP ĐÃ được đọc từ Shopee ⇒ KHÔNG hoàn (hoàn là đọc lại Shopee mỗi vòng mà sổ không đổi). Đường truyền thì tắt vòng; Hub từ chối riêng dữ liệu shop thì không.
                DongLoi(ghe, day.Loi ?? "đẩy Hub thất bại", day.LoiDuongTruyen ? LoaiLoiHub : LoaiLoiRiengLuot);
                return;
            }
        }

        // E4: tỷ lệ SP không có createdAt của từng danh sách đọc ở lượt ghé này (D4 dựa vào createdAt để không coi SP mới đăng là "id lạ").
        foreach (var (danhSach, (soSp, khongCo)) in ghe.CreatedAtTheoDanhSach)
        {
            _log($"Đồng bộ SP: shop \"{nhan}\" — danh sách {(danhSach == "live" ? "SP đang bán" : "bản nháp")}: {khongCo}/{soSp} SP đọc ở lượt ghé này KHÔNG có createdAt (SP không có createdAt coi là SP cũ ở luật SP-mới-đăng).");
        }

        // ── (5a) vào pha đối chiếu mà chưa có danh sách nghi vấn (trang cuối vừa hết việc của lượt ghé) ⇒ tính ngay — KHÔNG BAO GIỜ commit pha 'doi-chieu' mà thiếu nghi vấn ──
        if (tienDo.Pha == DocDanSp.PhaDoiChieu && ghe.NghiVan is null)
        {
            if (!await DamBaoNghiVanAsync(ghe, ct).ConfigureAwait(false))
            {
                DongLoi(ghe, ghe.LoiLuot ?? "không dựng được danh sách nghi vấn", ghe.LoaiLoi ?? LoaiLoiRiengLuot, boLuot: ghe.LoiNang);
                return;
            }
        }

        // ── (5b) tiến độ mới ──
        var nghiVan = NghiVanHienTai(ghe);
        var goc = ghe.TienDoGoc;
        var moi = tienDo with
        {
            SoGhe = tienDo.SoGhe + 1,
            LoiLienTiep = 0,
            ConTroHong = ghe.SoViecXong > 0 ? 0 : tienDo.ConTroHong,
            DoiChungHong = ghe.DoiChungDat ? 0 : tienDo.DoiChungHong,
            ShopId = ghe.ShopIdDoc ?? tienDo.ShopId,
            HubUrl = ghe.TienDoGoc is null ? ghe.HubUrl : tienDo.HubUrl,
            CapNhatUtc = Now(),
        };
        // B5: lượt ghé CẦN Shopee mà không đọc thêm được gì (không trang mới, không đổi pha / lần đọc, không áp kết quả kiểm) mở đầu / kéo dài chuỗi "không tiến triển"; có tiến triển thì xoá mốc.
        // Lượt ghé chỉ làm việc phía Hub (chốt) giữ nguyên mốc — Hub chưa hỗ trợ không được làm mất công đọc nhiều ngày.
        var coTienTrien = ghe.DaThayMoi.Count > 0 || ghe.ItemsMoi.Count > 0 || ghe.NghiVanDoi.Count > 0 || ghe.NghiVanMoiTinh
                          || (goc is not null && (moi.Pha != goc.Pha || moi.SoTrang != goc.SoTrang || moi.LanDoc != goc.LanDoc));
        if (ghe.CanShopee)
        {
            moi = moi with { KhongTienTrienTuUtc = coTienTrien ? null : tienDo.KhongTienTrienTuUtc ?? Now() };
        }

        if (moi.Pha == DocDanSp.PhaDoiChieu && DocDanSp.DaKiemXong(nghiVan))
        {
            moi = moi with { Pha = DocDanSp.PhaChot };
        }

        // ── (6) pha CHỐT: LỆNH CHỐT RIÊNG của Hub (đánh mất đúng các id đã kiểm, last_sync_at = lúc lượt đọc bắt đầu) ──
        KqChot? chot = null;
        if (moi.Pha == DocDanSp.PhaChot)
        {
            chot = await ChotAsync(ghe, moi, nghiVan, tenShop, ct, hanHub.Token).ConfigureAwait(false);
            // E2: kế hoạch chốt đã gửi (hoặc đã định gửi) đi vào tiến độ — lượt ghé sau (mất phản hồi / Hub lỗi giữa chừng) gửi lại ĐÚNG kế hoạch này, không tính lại luật cục bộ.
            if (chot.KeHoach is { } khGui)
            {
                moi = moi with { ChotDaGui = true, ChotSyncId = khGui.SyncId, ChotIdMat = khGui.IdMat };
            }
        }

        // ── (7) ghi sổ: MỘT cửa ──
        var tenKhop = ghe.CanShopee ? ghe.TenKhop : dong?.SpTenKhop ?? false;
        if (chot is { Loai: KetCucChot.ThanhCong })
        {
            if (DongVaGhi(ghe, KetCuc.ThanhCong, () =>
                {
                    _services.Results.GhiDongBoSpThanhCong(_accountId, nhan, moi.ShopId, Now(), ghe.YeuCau, tenKhop, tenShop);
                    _services.Results.XoaTienDoDocDan(_accountId, nhan);
                }))
            {
                CapNhatDemLoiLap(false, false);
                _log($"Đồng bộ SP: XONG shop \"{nhan}\" — đã CHỐT lượt đọc dần (shop_id {moi.ShopId}, {moi.SoGhe} lượt ghé, từ {moi.BatDauUtc.ToLocalTime():dd/MM HH:mm}; Hub đánh mất {chot.SoMat} SP).");
                await SauThanhCongAsync(nhan, moi.ShopId, tenKhop, ct).ConfigureAwait(false);
            }

            return;
        }

        if (chot is { Loai: KetCucChot.HubDaDongBo })
        {
            if (DongVaGhi(ghe, KetCuc.ThanhCong, () => GhiNhanHubDaDongBo(_services.Results.GetDongBoSp(_accountId, nhan) ?? dong, chot.Moc!.Value)))
            {
                _log($"Đồng bộ SP: shop \"{nhan}\" — Hub có lượt đồng bộ lúc {chot.Moc!.Value.ToLocalTime():dd/MM HH:mm}, SAU khi lượt đọc này bắt đầu — BỎ lượt, KHÔNG chốt, ghi nhận mốc đó.");
            }

            return;
        }

        if (chot is { Loai: KetCucChot.TuChoi })
        {
            DongLoi(ghe, chot.Loi!, LoaiLoiRiengLuot, boLuot: true);
            return;
        }

        // Hub CHƯA hỗ trợ chốt (H5) hoặc lỗi giữa chừng khi chốt: GIỮ tiến độ (đã đẩy + đọc xong), lượt ghé sau làm lại pha chốt.
        //  · Hub chưa hỗ trợ / lỗi ĐƯỜNG TRUYỀN (B6, T4): KHÔNG cộng LoiLienTiep — không phải lỗi của lượt, chờ Hub là xong; cộng thì 3 lượt ghé sau lượt đọc nhiều ngày bị bỏ oan.
        //  · Hub từ chối RIÊNG dữ liệu (4xx): vẫn cộng, đủ 3 lượt ghé thì bỏ lượt (không lặp mãi một yêu cầu bị từ chối).
        var loiChot = chot is { Loai: KetCucChot.LoiHub or KetCucChot.HubChuaHoTro } ? chot : null;
        if (loiChot is not null)
        {
            if (loiChot.Loai == KetCucChot.LoiHub && !loiChot.DuongTruyen)
            {
                moi = moi with { LoiLienTiep = tienDo.LoiLienTiep + 1 };
                if (moi.LoiLienTiep >= DocDanSp.SoGheLoiDeBoLuot)
                {
                    DongLoi(ghe, loiChot.Loi!, LoaiLoiRiengLuot, boLuot: true);
                    return;
                }
            }
        }

        var daThay = ghe.DaThayMoi.Select(kv => (kv.Key, kv.Value)).ToList();
        IReadOnlyCollection<NghiVanSp>? ghiNghiVan = ghe.NghiVanMoiTinh ? nghiVan : ghe.NghiVanDoi.Values.ToList();
        var laLuotMoi = ghe.TienDoGoc is null;
        if (!DongVaGhi(ghe, KetCuc.TienTrien, () =>
            {
                _services.Results.LuuGheSp(_accountId, moi, laLuotMoi, daThay, ghiNghiVan, Now());
                if (ghe.CanShopee && ghe.SoViecXong > 0)
                {
                    _services.Results.GhiDongBoSpTienTrien(_accountId, nhan, moi.ShopId, tenKhop, tenShop);
                }

                if (loiChot is not null)
                {
                    _services.Results.GhiDongBoSpLoi(_accountId, nhan, loiChot.Loi!, tinhLanLoi: false);
                }
            }))
        {
            return;
        }

        CapNhatDemLoiLap(false, false);
        _log($"Đồng bộ SP: shop \"{nhan}\" — lượt ghé thứ {moi.SoGhe} xong: pha {moi.Pha}, đã thấy thêm {ghe.DaThayMoi.Count} SP"
             + (ghe.NghiVanDoi.Count > 0 ? $", kiểm xong {ghe.NghiVanDoi.Count} SP nghi vấn" : string.Empty)
             + (loiChot is not null ? $"; CHỐT chưa được ({loiChot.Loi}) — lượt ghé sau thử lại." : "."));

        // Tự ghép (luật cũ) thử NGAY sau lượt ghé đầu tiên đẩy được — không đợi đọc hết.
        if (ghe.ItemsMoi.Count > 0 && moi.SoGhe == 1)
        {
            await SauThanhCongAsync(nhan, moi.ShopId, tenKhop, ct).ConfigureAwait(false);
        }
    }

    // ══════════════════════════════════════════════ ĐẨY HUB ══════════════════════════════════════════════

    /// <summary>
    /// TUỔI (mili giây) của lúc đọc trang SỚM NHẤT của lượt ghé (<see cref="Ghe.QuanSatLuc"/>), đo bằng đồng hồ của App tại thời điểm gửi — Hub tự trừ vào đồng hồ của Hub (C2: lệch đồng hồ app ↔ Hub không ảnh hưởng). null = chưa đọc trang nào.
    /// Độ trễ đường truyền (vài trăm mili giây) làm mốc Hub tính MUỘN hơn thật chừng đó, nhưng <see cref="Ghe.QuanSatLuc"/> đã sớm hơn lúc đọc thật ít nhất một quãng nghỉ 15–25 giây nên dư xa.
    /// </summary>
    private long? TuoiQuanSatMs(Ghe ghe)
        => ghe.QuanSatLuc is { } q ? (long)(Now() - q).TotalMilliseconds : null;

    /// <summary>
    /// Câu lỗi khi đồng hồ máy bị chỉnh LÙI (vòng sửa 3, D6): tuổi của lúc đọc / lúc lượt đọc bắt đầu âm. KHÔNG kẹp về 0 — tuổi 0 nói với Hub "vừa đọc xong, SP nào mất trước giờ này mới tính" trong khi thật ra không biết đọc lúc nào,
    /// kẹp thì lượt ghé đó có thể làm SP vừa xoá sống lại / đánh mất theo mốc sai. Không đẩy / không chốt lượt ghé đó; Hub vẫn từ chối tuổi âm.
    /// </summary>
    internal const string LoiDongHoLui = "đồng hồ máy bị chỉnh lùi (tuổi của mốc đọc âm) — không đẩy / không chốt lượt ghé này; chỉnh lại đồng hồ máy rồi lượt ghé sau sẽ thử lại.";

    /// <summary>
    /// Đẩy các SP VỪA ĐỌC của lượt ghé lên Hub bằng MỘT phần tạm: <c>syncId</c> MỚI cho mỗi lượt ghé, <c>part</c> 0, <c>final:false</c> (chỉ upsert, KHÔNG chốt), kèm TUỔI của <see cref="Ghe.QuanSatLuc"/>
    /// (<see cref="TuoiQuanSatMs"/> — lúc đọc trang SỚM NHẤT của lượt ghé; Hub bỏ qua SP đã mất / bị gỡ cứng SAU lúc đó: dữ liệu đọc trước khi người dùng xoá không được làm SP sống lại).
    /// SP nhiều hơn một phần (không xảy ra với K ≤ 5 trang) thì chia phần nối tiếp, vẫn không có phần cuối. Phần nào lỗi thì DỪNG. Phản hồi KHÔNG có <c>skipped</c> ⇒ Hub cũ: ghi log MỘT lần mỗi vòng (C7).
    /// </summary>
    private async Task<KetQuaDayPhanSp> DayPhanTamAsync(Ghe ghe, long hubShopId, string? tenShop, CancellationToken ct, CancellationToken hanChung)
    {
        var phan = DongBoSanPham.ChiaPhanDayHub(ghe.ItemsMoi);
        var syncId = Guid.NewGuid().ToString("N");
        KetQuaDayPhanSp ket = new(true, false, null);
        var daBoQua = 0;
        var hubCuKhongSkipped = false;
        for (var i = 0; i < phan.Count; i++)
        {
            var tuoi = TuoiQuanSatMs(ghe);
            if (tuoi is < 0)
            {
                return new KetQuaDayPhanSp(false, false, LoiDongHoLui);
            }

            var req = new PhanDaySanPham(syncId, i, false, tenShop, null, null, phan[i], tuoi);
            ket = await GuiMotPhanAsync(hubShopId, req, i, phan.Count, ct, hanChung).ConfigureAwait(false);
            if (!ket.Ok)
            {
                return ket;
            }

            daBoQua += ket.DaBoQua ?? 0;
            hubCuKhongSkipped |= req.TuoiQuanSatMs is not null && ket.DaBoQua is null;
        }

        BaoHubCuKhongChongSongLai(hubCuKhongSkipped);
        if (daBoQua > 0)
        {
            _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — Hub BỎ QUA {daBoQua} SP của phần tạm (đã bị xoá / đánh mất SAU lúc app đọc — không cho sống lại).");
        }

        return ket;
    }

    /// <summary>
    /// C7: Hub trả lời phần tạm KHÔNG có trường <c>skipped</c> ⇒ Hub chưa deploy luật chống sống lại SP vừa xoá (tuổi lúc đọc bị bỏ qua) — ghi log MỘT lần mỗi vòng để người dùng biết cần cập nhật Hub
    /// (chốt vẫn an toàn vì chốt không bao giờ gửi lại bản ghi; chỉ phần tạm có thể làm SP vừa xoá giữa lúc đọc và lúc đẩy sống lại).
    /// </summary>
    private void BaoHubCuKhongChongSongLai(bool hubCu)
    {
        if (!hubCu || _daBaoHubCuKhongSkipped)
        {
            return;
        }

        _daBaoHubCuKhongSkipped = true;
        _log("Đồng bộ SP: Hub chưa hỗ trợ chống sống lại SP vừa xoá (phản hồi phần tạm không có \"skipped\") — cần cập nhật Hub; SP người dùng xoá đúng giữa lúc app đọc và lúc đẩy có thể hiện lại.");
    }

    /// <summary>Gọi hook đẩy MỘT phần với hạn chung (<paramref name="hanChung"/>). Phân loại lỗi: đường truyền (mạng / 5xx / 401 / 403 / 408 / 429 / hết giờ) khác lỗi riêng dữ liệu shop. Không ném (trừ huỷ của người dùng).</summary>
    private async Task<KetQuaDayPhanSp> GuiMotPhanAsync(long hubShopId, PhanDaySanPham req, int i, int tong, CancellationToken ct, CancellationToken hanChung)
    {
        var hook = _services.DaySanPhamLenHub;
        if (hook is null)
        {
            return new KetQuaDayPhanSp(false, false, "máy chưa nối Hub", LoiDuongTruyen: true);
        }

        using var het = CancellationTokenSource.CreateLinkedTokenSource(ct, hanChung);
        try
        {
            // WaitAsync: hook bỏ qua token mà treo thì vẫn bị cắt đúng hạn (Hub treo không được kéo dài vòng check đơn).
            var r = await hook(hubShopId, req, het.Token).WaitAsync(het.Token).ConfigureAwait(false);
            return r.Ok ? r : new KetQuaDayPhanSp(false, false, $"Hub từ chối phần {i + 1}/{tong}: {r.Loi}", r.LoiDuongTruyen);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new KetQuaDayPhanSp(false, false, $"Hub không trả lời trong hạn {_hanDayHub.TotalMinutes:0.##} phút (phần {i + 1}/{tong})", LoiDuongTruyen: true);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            // T1: lỗi DỮ LIỆU của riêng shop này (serialize được hay không) — không phải đường truyền, KHÔNG tắt vòng.
            return new KetQuaDayPhanSp(false, false, $"dữ liệu phần {i + 1}/{tong} không đẩy được: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new KetQuaDayPhanSp(false, false, $"đẩy phần {i + 1}/{tong} lỗi: {ex.Message}", LoiDuongTruyen: true);
        }
    }

    // ══════════════════════════════════════════════ CHỐT ══════════════════════════════════════════════

    /// <summary>TUỔI (mili giây) của lúc lượt đọc BẮT ĐẦU (<c>bat_dau_utc</c>), đo bằng đồng hồ của App lúc gửi lệnh chốt — Hub tính <c>asOf = now() − tuổi</c> bằng đồng hồ của Hub (C2). Đồng hồ lùi ⇒ âm (D6: KHÔNG kẹp về 0, người gọi coi là lỗi).</summary>
    internal long TuoiBatDauMs(DateTime batDauUtc) => (long)(Now() - batDauUtc).TotalMilliseconds;

    /// <summary>
    /// <b>CHỐT (vòng sửa 1 phần B, B1)</b> — KHÔNG "chạm" lại bản ghi Hub nữa: gửi LỆNH CHỐT RIÊNG (<see cref="AppServices.ChotDocDanLenHub"/>) với <c>asOf</c> = lúc lượt đọc bắt đầu (gửi dưới dạng TUỔI, C2) và <c>goneIds</c> = SP nghi vấn có kết luận
    /// <c>khong-con</c>. Hub tự kiểm <c>hub-newer</c> trong cùng transaction nên ở đây chỉ hỏi MỘT lần danh sách seller shop (rẻ) để lấy SỐ ĐẾM cho luật không-chốt (nghi vấn quá nhiều / số live giữ quá thấp) và thoát sớm khi Hub đã có
    /// lượt mới hơn. Shop chưa có dòng trên Hub (chưa đẩy gì — shop 0 SP) thì đẩy MỘT phần tạm RỖNG để Hub tạo dòng shop rồi chốt lại một lần. Hub chưa deploy lệnh chốt ⇒ <see cref="KetCucChot.HubChuaHoTro"/>.
    /// </summary>
    private async Task<KqChot> ChotAsync(Ghe ghe, TienDoDocDan moi, IReadOnlyList<NghiVanSp> nghiVan, string? tenShop, CancellationToken ct, CancellationToken hanChung)
    {
        if (!long.TryParse(moi.ShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var hubShopId))
        {
            return new KqChot(KetCucChot.TuChoi, "shop_id của lượt đọc không hợp lệ — không chốt.");
        }

        if (TuoiBatDauMs(moi.BatDauUtc) < 0)
        {
            // D6: đồng hồ máy bị chỉnh lùi quá mốc bắt đầu lượt đọc ⇒ không biết tuổi thật ⇒ KHÔNG chốt (Hub cũng sẽ từ chối tuổi âm). Lỗi tạm: chỉnh đồng hồ lại là chốt được, không cộng lỗi liên tiếp của lượt.
            return new KqChot(KetCucChot.LoiHub, "chốt: " + LoiDongHoLui, DuongTruyen: true);
        }

        if (_services.ChotDocDanLenHub is null)
        {
            _log("Đồng bộ SP: máy chưa có lệnh chốt đọc dần — Hub chưa hỗ trợ: KHÔNG chốt, giữ tiến độ.");
            return new KqChot(KetCucChot.HubChuaHoTro, "Hub chưa hỗ trợ chốt đọc dần — giữ tiến độ, chưa chốt");
        }

        // E2: lượt dở ĐÃ gửi (hoặc đã định gửi) lệnh chốt — lệnh chốt đã được gửi ở lượt ghé trước nhưng chưa ghi nhận được kết quả (mất phản hồi / app tắt) — thì gửi lại ĐÚNG kế hoạch đã lưu (cùng syncId, cùng
        // id mất) và KHÔNG tính lại gì cục bộ: không hỏi danh sách seller shop, không so mốc (D2: last_sync_at của chính lệnh chốt của ta lớn hơn bat_dau_utc đúng bằng độ trễ mạng), không áp lại ngưỡng
        // "quá nhiều nghi vấn" / "số live giữ quá thấp" theo số SP Hub giữ SAU lần chốt (ca PbD_P2: ngưỡng tính lại làm bỏ lượt dù Hub đã chốt). Để Hub tự xử: trùng syncId ⇒ thành công, có lượt khác chốt sau ⇒ hub-newer.
        IReadOnlyList<long> idMat;
        string syncId;
        KeHoachGuiChot keHoachGui;
        if (moi.ChotDaGui && !string.IsNullOrEmpty(moi.ChotSyncId))
        {
            idMat = DocDanSp.DocIdMat(moi.ChotIdMat);
            syncId = moi.ChotSyncId;
            keHoachGui = new KeHoachGuiChot(syncId, moi.ChotIdMat ?? string.Empty);
            _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — GỬI LẠI lệnh chốt theo ĐÚNG kế hoạch đã lưu từ lượt ghé trước (syncId {syncId}, {idMat.Count} id mất) — không tính lại luật chốt.");
        }
        else
        {
            var ds = _services.LaySellerShopsTuHub is null
                ? null
                : await HoiHubAsync(c => _services.LaySellerShopsTuHub(c), ct, hanChung, _hanHoiHub).ConfigureAwait(false);
            if (ds is null)
            {
                return new KqChot(KetCucChot.LoiHub, "không hỏi được Hub danh sách seller shop ngay trước khi chốt", DuongTruyen: true);
            }

            var tren = ds.FirstOrDefault(s => s.ShopId == hubShopId);
            if (tren?.LastSyncAt is { } moc && moc.UtcDateTime > moi.BatDauUtc)
            {
                return new KqChot(KetCucChot.HubDaDongBo, Moc: moc.UtcDateTime);
            }

            // Số đếm: shop chưa có dòng trên Hub ⇒ Hub giữ 0 SP; Hub không cho biết số theo trạng thái ⇒ số live = null (luật S3 từ chối: không đối chiếu được ⇒ không chốt).
            long? soLiveHub = tren is null ? 0 : tren.SoLive;
            var soSpHubGiu = tren?.SoTheoTrangThai is { } theo ? (int)(theo.GetValueOrDefault("live") + theo.GetValueOrDefault("draft")) : (int)(tren?.SoSpConLai ?? 0);
            var soLiveDaThay = DaThayHienTai(ghe).Count(kv => string.Equals(kv.Value, "live", StringComparison.Ordinal));
            var kh = DocDanSp.LapKeHoachChot(nghiVan, soLiveDaThay, soSpHubGiu, soLiveHub);
            if (kh.LyDoKhongChot is not null)
            {
                return new KqChot(KetCucChot.TuChoi, kh.LyDoKhongChot);
            }

            idMat = kh.IdMat;
            // syncId XÁC ĐỊNH theo lượt (bat_dau_utc): lệnh chốt mất phản hồi mà Hub đã chốt thì lượt ghé sau gửi lại ĐÚNG mã đó — Hub trả thành công như lần đầu, không ghi gì thêm (H1).
            syncId = "dd" + moi.BatDauUtc.Ticks.ToString("x", CultureInfo.InvariantCulture);
            keHoachGui = new KeHoachGuiChot(syncId, DocDanSp.GhiIdMat(idMat));
            // Lưu kế hoạch NGAY TRƯỚC khi gửi (không đợi commit cuối lượt ghé): app chết đúng lúc Hub đã nhận thì lượt ghé sau vẫn gửi lại đúng kế hoạch này. Chưa có dòng tiến độ (lượt mới) thì bỏ qua — commit cuối lo.
            if (ghe.TienDoGoc is not null)
            {
                _services.Results.LuuKeHoachChotDocDan(_accountId, ghe.Nhan, keHoachGui.SyncId, keHoachGui.IdMat);
            }
        }

        var yc = new YeuCauChotDocDan(syncId, TuoiBatDauMs(moi.BatDauUtc), idMat, ["live", "draft"]);
        var kq = await GuiChotAsync(hubShopId, yc, ct, hanChung).ConfigureAwait(false);
        if (kq.Loai == KetCucChotTrenHub.ShopChuaCo)
        {
            // Hub chưa có dòng shop (chưa đẩy phần nào — shop 0 SP): đẩy MỘT phần tạm RỖNG (tạo dòng shop, không đổi SP nào) rồi chốt lại ĐÚNG MỘT lần (cùng syncId: gửi lại vô hại).
            var rong = await GuiMotPhanAsync(hubShopId, new PhanDaySanPham(Guid.NewGuid().ToString("N"), 0, false, tenShop, null, null, [], TuoiQuanSatMs(ghe) is >= 0 and var tuoiRong ? tuoiRong : null), 0, 1, ct, hanChung).ConfigureAwait(false);
            if (!rong.Ok)
            {
                return new KqChot(KetCucChot.LoiHub, $"chốt: Hub chưa có dòng shop và phần tạm rỗng cũng lỗi — {rong.Loi}", DuongTruyen: rong.LoiDuongTruyen, KeHoach: keHoachGui);
            }

            kq = await GuiChotAsync(hubShopId, yc, ct, hanChung).ConfigureAwait(false);
        }

        switch (kq.Loai)
        {
            case KetCucChotTrenHub.ThanhCong:
                return new KqChot(KetCucChot.ThanhCong, SoMat: kq.SoMat, KeHoach: keHoachGui);
            case KetCucChotTrenHub.HubMoiHon:
                return new KqChot(KetCucChot.HubDaDongBo, Moc: kq.MocHubUtc ?? Now(), KeHoach: keHoachGui);
            case KetCucChotTrenHub.HubChuaHoTro:
                _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — Hub CHƯA hỗ trợ lệnh chốt đọc dần (cần cập nhật Hub): KHÔNG chốt, KHÔNG tính lỗi lượt, giữ tiến độ — các lượt ghé sau thử lại.");
                return new KqChot(KetCucChot.HubChuaHoTro, "Hub chưa hỗ trợ chốt đọc dần (cần cập nhật Hub) — giữ tiến độ, chưa chốt", KeHoach: keHoachGui);
            case KetCucChotTrenHub.LoiDuongTruyen:
                return new KqChot(KetCucChot.LoiHub, $"chốt: {kq.Loi}", DuongTruyen: true, KeHoach: keHoachGui);
            default:   // LoiRieng, hoặc ShopChuaCo lần hai (Hub vẫn không có dòng sau khi đẩy phần rỗng)
                return new KqChot(KetCucChot.LoiHub, $"chốt: {kq.Loi ?? "Hub chưa có dòng shop sau khi đẩy phần tạm rỗng"}", DuongTruyen: false, KeHoach: keHoachGui);
        }
    }

    /// <summary>Gọi hook chốt với hạn chung. Không ném (trừ huỷ của người dùng): hook ném / treo thành lỗi ĐƯỜNG TRUYỀN.</summary>
    private async Task<KetQuaChotDocDan> GuiChotAsync(long hubShopId, YeuCauChotDocDan yc, CancellationToken ct, CancellationToken hanChung)
    {
        var hook = _services.ChotDocDanLenHub!;
        using var het = CancellationTokenSource.CreateLinkedTokenSource(ct, hanChung);
        try
        {
            return await hook(hubShopId, yc, het.Token).WaitAsync(het.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new KetQuaChotDocDan(KetCucChotTrenHub.LoiDuongTruyen, Loi: $"Hub không trả lời lệnh chốt trong hạn {_hanDayHub.TotalMinutes:0.##} phút");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new KetQuaChotDocDan(KetCucChotTrenHub.LoiDuongTruyen, Loi: "lệnh chốt lỗi: " + ex.Message);
        }
    }
}
