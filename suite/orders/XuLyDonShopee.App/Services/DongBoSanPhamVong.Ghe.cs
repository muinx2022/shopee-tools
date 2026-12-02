using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.Services;

// Phần "LƯỢT GHÉ" của DongBoSanPhamVong: chọn việc → nhận kết cục từng việc → kết thúc lượt ghé (xác minh lại, đẩy Hub phần tạm, commit, chốt).
public sealed partial class DongBoSanPhamVong
{
    // ══════════════════════════════════════════════ 6. VIỆC KẾ TIẾP ══════════════════════════════════════════════

    /// <summary>
    /// Việc kế tiếp của lượt ghé (một trang / một lần kiểm) hoặc null = hết việc / đủ K / lượt ghé đã lỗi. CHỈ NHÌN: gọi lại trả đúng việc đó cho tới khi <see cref="NhanKetQuaViecAsync"/> ghi kết cục
    /// (runner có thể bỏ việc vì hết ngân sách thời gian). Pha đối chiếu: việc ĐẦU là kiểm một SP đối chứng (SP vừa thấy ở lượt đọc) — phải ra "còn" thì các kết quả kiểm còn lại của lượt ghé mới được tin.
    /// </summary>
    public async Task<ViecGheSp?> ViecKeTiepAsync(string shopLogin, CancellationToken ct)
    {
        var nhan = (shopLogin ?? string.Empty).Trim();
        if (GheDangMoCua(nhan) is not { } ghe || ghe.TienDo is null || ghe.LoiLuot is not null)
        {
            return null;
        }

        try
        {
            var t = ghe.TienDo;
            switch (t.Pha)
            {
                case DocDanSp.PhaLive:
                case DocDanSp.PhaDraft:
                case DocDanSp.PhaXacNhanLive:
                case DocDanSp.PhaXacNhanDraft:
                    if (ghe.SoViecXong >= ghe.K)
                    {
                        return null;
                    }

                    // C1: pha XÁC NHẬN (đọc lại trang 1 của danh sách vừa đọc hết) chỉ chạy ở lượt ghé SAU lượt ghé đã đọc hết danh sách — tức lượt ghé BẮT ĐẦU đã ở đúng pha này. Ngay trong lượt ghé vừa đọc hết thì dừng ở đây
                    // (cùng một thời điểm thì không xác nhận được gì: Shopee cắt cụt trang 1 sẽ cắt cụt y hệt).
                    // D1: "bắt đầu đúng ở pha này" CHƯA ĐỦ — lượt ghé bắt đầu ở xn-* mà xác nhận thấy thiếu thì đọc LẠI danh sách NGAY trong lượt ghé đó, và nếu danh sách cụt hết ngay thì pha lại về đúng xn-* (cùng pha lúc bắt
                    // đầu): xác nhận lần nữa trong cùng một thời điểm là tự xác nhận mình (ca PbC_B: chốt với 40/200 SP). Nên chỉ xác nhận khi lượt ghé này CHƯA đọc trang nào của danh sách (cờ DaDocDanhSachTrongGhe).
                    if (DocDanSp.LaPhaXacNhan(t.Pha) && (!string.Equals(ghe.TienDoGoc?.Pha, t.Pha, StringComparison.Ordinal) || ghe.DaDocDanhSachTrongGhe))
                    {
                        return null;
                    }

                    // B2 + C2: mốc "đã đọc" (tuổi gửi Hub) = lúc chọn việc đọc trang ĐẦU TIÊN của lượt ghé — trước khi runner nghỉ + gửi request ⇒ không muộn hơn lúc đọc thật.
                    ghe.QuanSatLuc ??= Now();
                    return DocDanSp.ViecDocTrangKeTiep(t);

                case DocDanSp.PhaDoiChieu:
                    return await ViecKiemKeTiepAsync(ghe, ct).ConfigureAwait(false);

                default:
                    return null;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ghe.LoiLuot = "lỗi khi chọn việc kế tiếp: " + ex.Message;
            ghe.LoaiLoi = LoaiLoiRiengLuot;
            _log("Đồng bộ SP: lỗi khi chọn việc kế tiếp — " + ex);
            return null;
        }
    }

    /// <summary>
    /// Việc kế tiếp của pha KIỂM (vòng sửa 1 phần B, B4). Thứ tự cố định: (1) đối chứng TRƯỚC — một SP vừa thấy ở lượt đọc, hỏi đúng <c>is_draft</c> của nó, PHẢI ra "còn"; (2) loạt kiểm — mỗi SP nghi vấn hỏi
    /// <c>is_draft</c> theo nghi vấn trước, chưa ra "còn" thì hỏi tiếp <c>is_draft</c> ngược lại (cùng một lần kiểm); (3) đối chứng SAU — cùng SP, phải ra "còn". Kết quả của loạt chỉ được áp (vào nghi vấn) khi
    /// CẢ HAI đối chứng đạt; một trong hai hỏng ⇒ cả loạt bỏ (thành "không biết").
    /// <para><b>NHIỀU SP trong cùng một cặp đối chứng</b> (vòng sửa 2, C4): loạt tiếp tục sang SP kế chừng nào còn chỗ — về SỐ REQUEST (trần của lượt ghé là <see cref="Ghe.TranKiem"/> ≤ <see cref="DocDanSp.TranViecKiemMotLuotGhe"/>)
    /// và về THỜI GIAN (cổng ngân sách C5: bắt đầu một SP chỉ khi còn đủ thời gian cho các câu hỏi của nó + đối chứng SAU, mỗi việc tính theo nghỉ TỐI ĐA — <see cref="DocDanSp.DuNganSachChoSpKiem"/>). Luôn chừa chỗ cho đối chứng SAU.</para>
    /// </summary>
    private async Task<ViecGheSp?> ViecKiemKeTiepAsync(Ghe ghe, CancellationToken ct)
    {
        if (!await DamBaoNghiVanAsync(ghe, ct).ConfigureAwait(false))
        {
            return null;
        }

        var nghiVan = NghiVanHienTai(ghe);
        if (DocDanSp.DaKiemXong(nghiVan))
        {
            return null;   // hết nghi vấn chưa kết luận ⇒ chốt ở bước kết thúc
        }

        // Trần việc của lượt ghé: bắt đầu ở pha kiểm thì ít nhất SoViecKiemToiThieu (đối chứng trước + một SP hai câu + đối chứng sau), kể cả khi phanh hạ K xuống 1; nhiều nhất TranViecKiemMotLuotGhe (C4).
        if (ghe.DoiChungId is null)
        {
            var tran = ghe.SoViecXong == 0 ? DocDanSp.SoViecKiemToiDa(ghe.K) : ghe.K;
            if (tran - ghe.SoViecXong < DocDanSp.SoViecKiemToiThieu)
            {
                return null;   // còn quá ít việc để kiểm có đối chứng — để lượt ghé sau
            }

            // C5: cả cặp đối chứng + một SP hai câu phải kịp trong ngân sách thời gian (nghỉ TỐI ĐA mỗi việc) — không thì không mở loạt (mở ra mà bị cắt trước đối chứng SAU là bỏ phí request).
            if (!DocDanSp.DuNganSachChoSpKiem(DaDungHienTai(ghe), DocDanSp.SoCauHoiToiDaMotSp + 1, ghe.NganSach))
            {
                _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — không đủ thời gian cho một loạt kiểm có đối chứng (đã dùng ≈ {DaDungHienTai(ghe).TotalSeconds:0}s, ngân sách {ghe.NganSach.TotalSeconds:0}s, mỗi việc tính tới {DocDanSp.ChiPhiToiDaMotViec.TotalSeconds:0}s) — để lượt ghé sau.");
                return null;
            }

            ghe.TranKiem = tran;
            var daThay = DaThayHienTai(ghe);
            if (daThay.Count == 0)
            {
                ghe.LoiLuot = "không có SP nào đã thấy để làm đối chứng khi kiểm SP — dừng, không kết luận 'không còn'.";
                ghe.LoaiLoi = LoaiLoiRiengLuot;
                ghe.LoiNang = true;
                return null;
            }

            var chon = daThay.ElementAt(_rng.Next(daThay.Count));
            ghe.DoiChungId = chon.Key;
            ghe.DoiChungIsDraft = string.Equals(chon.Value, "draft", StringComparison.Ordinal);
        }

        if (ghe.DoiChungTruocOk is null)
        {
            return new ViecKiemSp(ghe.DoiChungId!.Value, ghe.DoiChungIsDraft, true);
        }

        if (ghe.KiemDangDo is { } nua)
        {
            return new ViecKiemSp(nua.ItemId, !nua.IsDraftDau, false);   // câu hỏi THỨ HAI của lần kiểm (is_draft ngược lại)
        }

        if (ghe.DoiChungSauOk is not null)
        {
            return null;   // loạt đã đóng (đối chứng SAU đã hỏi) — mỗi lượt ghé một loạt
        }

        var conLai = ghe.TranKiem - ghe.SoViecXong;
        // Một SP có thể cần HAI request + còn một chỗ cho đối chứng SAU — cả về số request lẫn thời gian (C4 + C5): SP kế chỉ bắt đầu khi cả hai còn đủ.
        if (conLai >= DocDanSp.SoCauHoiToiDaMotSp + 1 && DocDanSp.DuNganSachChoSpKiem(DaDungHienTai(ghe), DocDanSp.SoCauHoiToiDaMotSp, ghe.NganSach))
        {
            var ke = DocDanSp.ChonNghiVanCanKiem(nghiVan, ghe.DaKiemTrongGhe, 1).FirstOrDefault();
            if (ke is not null)
            {
                return new ViecKiemSp(ke.ItemId, ke.IsDraft, false);
            }
        }

        // Hết chỗ / hết SP cần kiểm trong lượt ghé này: đã có kết quả loạt thì hỏi đối chứng SAU để được tin; chưa có gì thì thôi (không đốt request vô ích).
        return ghe.KetQuaLoat.Count > 0 ? new ViecKiemSp(ghe.DoiChungId!.Value, ghe.DoiChungIsDraft, true) : null;
    }

    /// <summary>Thời gian lượt ghé đã dùng (đồng hồ của App từ lúc mở lượt ghé), TỐI THIỂU một request (shop_info ĐẦU, <see cref="DocDanSp.UocLuongMotViec"/>) — để cổng ngân sách C5 không bao giờ coi lượt ghé là "chưa tốn gì".</summary>
    private TimeSpan DaDungHienTai(Ghe ghe)
    {
        var d = Now() - ghe.BatDau;
        return d > DocDanSp.UocLuongMotViec ? d : DocDanSp.UocLuongMotViec;
    }

    /// <summary>Nghi vấn hiện hành của lượt ghé: dòng đã lưu, ĐÈ bằng kết quả kiểm của lượt ghé này.</summary>
    private static List<NghiVanSp> NghiVanHienTai(Ghe ghe)
        => (ghe.NghiVan ?? []).Select(n => ghe.NghiVanDoi.TryGetValue(n.ItemId, out var d) ? d : n).ToList();

    /// <summary>
    /// Số id KHÁC NHAU đã thấy của MỘT danh sách (<paramref name="list"/> "live" | "draft") — đã lưu + vừa thấy ở lượt ghé này + các SP của trang vừa đọc (<paramref name="itemsTrang"/>, chưa gộp vào lượt ghé).
    /// Id nháp trùng với id đã thấy ở live được tính cho live (A4) nên KHÔNG tính vào nháp — xấp xỉ có chủ đích (thiếu vài SP thì còn ngưỡng max(5, 0,5%) bù).
    /// </summary>
    private int DemSpDaThayCuaDanhSach(Ghe ghe, string list, IReadOnlyList<SanPhamAnhChup> itemsTrang)
    {
        var daThay = DaThayHienTai(ghe);
        var n = daThay.Count(kv => string.Equals(kv.Value, list, StringComparison.Ordinal));
        return n + itemsTrang.Where(i => !daThay.ContainsKey(i.ItemId)).Select(i => i.ItemId).Distinct().Count();
    }

    /// <summary>
    /// Số SP trên trang vừa đọc mà lượt đọc CHƯA từng thấy (cả hai danh sách; đã lưu + vừa thấy ở lượt ghé này) — pha xác nhận dùng để biết trang 1 đọc lại có id sót không (C1).
    /// D4: KHÔNG kể SP đăng SAU lúc lượt đọc bắt đầu (<see cref="DocDanSp.LaSpMoiDang"/>) — đó là SP mới chứ không phải bằng chứng đọc cụt; shop đăng SP đều đặn mà không loại thì không bao giờ chốt được.
    /// </summary>
    private int DemSpMoiTrenTrang(Ghe ghe, IReadOnlyList<SanPhamAnhChup> itemsTrang)
    {
        var daThay = DaThayHienTai(ghe);
        return DocDanSp.DemSpLaKhongPhaiMoiDang(itemsTrang, daThay.ContainsKey, (ghe.TienDo ?? ghe.TienDoGoc)?.BatDauUtc ?? ghe.BatDau);
    }

    /// <summary>MỌI SP đã thấy của lượt (đã lưu + vừa thấy ở lượt ghé này).</summary>
    private Dictionary<long, string> DaThayHienTai(Ghe ghe)
    {
        var kq = ghe.TienDoGoc is null ? new Dictionary<long, string>() : _services.Results.GetDaThay(_accountId, ghe.Nhan);
        foreach (var (id, st) in ghe.DaThayMoi) { kq[id] = st; }
        return kq;
    }

    /// <summary>
    /// Đảm bảo có danh sách NGHI VẤN (vào pha đối chiếu): đọc TƯƠI mọi SP Hub đang giữ, nghi vấn = SP còn (chưa gone, live / draft) mà lượt đọc KHÔNG thấy. Quá max(50, 5% số SP Hub giữ) ⇒ KHÔNG chốt, lượt kết thúc ở
    /// trạng thái lỗi (hai con số). Hub không trả lời ⇒ lỗi đường truyền (tắt vòng). Trả false = lượt ghé đã có lỗi, người gọi dừng.
    /// </summary>
    private async Task<bool> DamBaoNghiVanAsync(Ghe ghe, CancellationToken ct)
    {
        if (ghe.NghiVan is not null)
        {
            return true;
        }

        if (!long.TryParse(ghe.TienDo?.ShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var shopId))
        {
            ghe.LoiLuot = "shop_id của lượt đọc không hợp lệ — không đối chiếu được.";
            ghe.LoiNang = true;
            return false;
        }

        using var han = CancellationTokenSource.CreateLinkedTokenSource(ct);
        han.CancelAfter(HanDocSpHub + TimeSpan.FromSeconds(1));
        var hub = await HoiSpHubAsync(shopId, ct, han.Token, HanDocSpHub).ConfigureAwait(false);
        if (hub is null)
        {
            ghe.LoiLuot = "không đọc được danh sách SP Hub đang giữ để đối chiếu — thử lại ở lượt ghé sau.";
            ghe.LoaiLoi = LoaiLoiHub;
            _vongDaTat = true;
            return false;
        }

        var nghiVan = DocDanSp.DungNghiVan(hub, DaThayHienTai(ghe));
        var ly = DocDanSp.LyDoQuaNhieuNghiVan(nghiVan.Count, DocDanSp.DemSpHubDangGiu(hub));
        if (ly is not null)
        {
            ghe.LoiLuot = ly;
            ghe.LoaiLoi = LoaiLoiRiengLuot;
            ghe.LoiNang = true;
            return false;
        }

        _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — vào pha ĐỐI CHIẾU: Hub đang giữ {DocDanSp.DemSpHubDangGiu(hub)} SP, lượt đọc thấy {DaThayHienTai(ghe).Count}, nghi vấn (Hub giữ mà không thấy) {nghiVan.Count}.");
        ghe.NghiVan = nghiVan;
        ghe.NghiVanMoiTinh = true;
        return true;
    }

    /// <summary>Loại lỗi nội bộ của App (không phải của extension): Hub không trả lời — đường truyền, tắt vòng.</summary>
    private const string LoaiLoiHub = "hub";

    private Task<IReadOnlyList<SanPhamTrenHub>?> HoiSpHubAsync(long shopId, CancellationToken ct, CancellationToken hanChung, TimeSpan han)
        => _services.LaySanPhamShopTuHub is null
            ? Task.FromResult<IReadOnlyList<SanPhamTrenHub>?>(null)
            : HoiHubAsync(c => _services.LaySanPhamShopTuHub(shopId, c), ct, hanChung, han);

    // ══════════════════════════════════════════════ 7. NHẬN KẾT CỤC MỘT VIỆC ══════════════════════════════════════════════

    /// <summary>
    /// Nhận kết cục MỘT việc và nói tiếp thế nào. 429 / chặn / đăng nhập ⇒ <see cref="HuongSauViec.DungKhongGhiThem"/> + phanh + tắt vòng (KHÔNG gửi thêm request nào, kể cả shop_info cuối; dữ liệu của lượt ghé BỎ, tiến độ
    /// đã commit giữ nguyên). <c>con-tro</c> ở việc ĐẦU ⇒ dừng (lượt ghé sau thử lại đúng con trỏ đó); ở việc SAU ⇒ giữ con trỏ tốt gần nhất, dừng-và-chốt. Lỗi khác ⇒ dừng, bỏ dữ liệu lượt ghé.
    /// Trang đọc được ⇒ áp vào tiến độ làm việc (chốt chất lượng cộng dồn). Kiểm: đối chứng không ra "còn" ⇒ bỏ MỌI kết quả kiểm của lượt ghé.
    /// </summary>
    public Task<HuongSauViec> NhanKetQuaViecAsync(string shopLogin, KetQuaViecSp kq, CancellationToken ct)
    {
        var nhan = (shopLogin ?? string.Empty).Trim();
        if (GheDangMoCua(nhan) is not { } ghe)
        {
            return Task.FromResult(HuongSauViec.DungKhongGhiThem);
        }

        try
        {
            return Task.FromResult(NhanKetQuaViec(ghe, kq));
        }
        catch (Exception ex)
        {
            ghe.LoiLuot ??= "lỗi khi nhận kết quả việc: " + ex.Message;
            ghe.LoaiLoi ??= DongBoSanPham.LoiKhac;
            _log("Đồng bộ SP: lỗi khi nhận kết quả việc — " + ex);
            return Task.FromResult(HuongSauViec.DungKhongGhiThem);
        }
    }

    private HuongSauViec NhanKetQuaViec(Ghe ghe, KetQuaViecSp kq)
    {
        ghe.SoViecXong++;
        if (kq.Loi)
        {
            var loai = DongBoSanPham.ChuanLoai(kq.Loai);
            ghe.LoaiLoi = loai;
            ghe.LoiLuot = $"{DongBoSanPham.MoTaLoi(loai)} [{loai}]: {kq.LoiChu}";
            if (loai == DongBoSanPham.LoiTamBeo)
            {
                Ghi429();
                _vongDaTat = true;
            }
            else if (loai is DongBoSanPham.LoiBiChan or DongBoSanPham.LoiCaptcha or DongBoSanPham.LoiChanBot)
            {
                GhiChan(loai);
                _vongDaTat = true;
            }
            else if (loai == DongBoSanPham.LoiDangNhap)
            {
                _biChanTrongVong = true;
                _vongDaTat = true;
            }
            else if (loai == DongBoSanPham.LoiConTro)
            {
                if (ghe.SoViecXong == 1 && kq.Viec is ViecTrangSp)
                {
                    ghe.ConTroDau = true;
                    _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — con trỏ trang ĐẦU của lượt ghé không dùng được ({kq.LoiChu}); dừng, thử lại đúng con trỏ đó ở lượt ghé sau.");
                    return HuongSauViec.DungKhongGhiThem;
                }

                // Request SAU việc đầu: giữ con trỏ tốt gần nhất (các trang đã đọc vẫn dùng được), dừng-và-chốt lượt ghé.
                ghe.LoiLuot = null;
                ghe.LoaiLoi = null;
                _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — con trỏ hỏng ở việc thứ {ghe.SoViecXong} ({kq.LoiChu}); giữ con trỏ tốt gần nhất, dừng lượt ghé ở đây.");
                return HuongSauViec.DungVaChot;
            }

            return HuongSauViec.DungKhongGhiThem;
        }

        if (kq.Trang is { Ok: true } tr && kq.Viec is ViecTrangSp viec)
        {
            var laTrangDau = viec.List == "live" ? viec.Cursor is null : viec.Page == 1;
            var phaTruoc = ghe.TienDo!.Pha;
            var laXacNhan = DocDanSp.LaPhaXacNhan(phaTruoc);
            var soMoiTrenTrang = laXacNhan ? DemSpMoiTrenTrang(ghe, tr.Items) : 0;   // đếm TRƯỚC khi gộp trang vào lượt ghé (sau đó mọi id đều đã "thấy")
            var totalMaxTruoc = viec.List == "live" ? ghe.TienDo!.TotalMaxLive : ghe.TienDo!.TotalMaxDraft;   // E4: để log gọn khi total của trang này KHÁC total các trang trước
            // B3: hết một danh sách thì ApDungTrang so số id đã thấy của danh sách đó với total (đếm LÚC CẦN — chỉ ở trang cuối, kể cả trang vừa đọc): thiếu thì đọc lại từ đầu (tối đa hai lần đọc), vẫn thiếu thì lỗi.
            // C1: pha xác nhận (trang 1 đọc lại) dùng cùng luật, thêm số SP trên trang mà lượt đọc chưa từng thấy.
            var moi = DocDanSp.ApDungTrang(ghe.TienDo!, tr, laTrangDau, () => DemSpDaThayCuaDanhSach(ghe, viec.List, tr.Items), () => DemSpMoiTrenTrang(ghe, tr.Items), out var loi, out var docLai, out var loiTam);
            var daCo = ghe.CreatedAtTheoDanhSach.GetValueOrDefault(viec.List);
            ghe.CreatedAtTheoDanhSach[viec.List] = (daCo.SoSp + tr.Items.Count, daCo.KhongCoCreatedAt + tr.Items.Count(i => i.CreatedAt is null));
            if (!laXacNhan) { ghe.DaDocDanhSachTrongGhe = true; }   // D1: từ đây lượt ghé này đã đọc (một phần) danh sách ⇒ không được "xác nhận" ngay trong chính lượt ghé này
            // C6: ghi page_info của trang ĐẦU, của trang đầu tiên của lượt ghé, và của TRANG CUỐI mỗi danh sách (để xem Shopee thật trả gì khi hết danh sách).
            _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — {viec.List} {(laXacNhan ? "trang 1 (XÁC NHẬN, đọc lại ở lượt ghé sau)" : "trang " + (viec.List == "live" ? ghe.TienDo!.SoTrang + 1 : viec.Page))}: {tr.SoDong} dòng ({tr.Items.Count} SP đọc được)"
                 + (tr.Total is { } tong ? $", total {tong}{(totalMaxTruoc is { } truoc && truoc != tong ? $" (≠ {truoc} lớn nhất các trang trước)" : string.Empty)}" : string.Empty)
                 + $", cỡ {tr.Size}, còn trang sau: {(tr.Tiep is null ? "không" : "có")}"
                 + (laTrangDau || ghe.SoViecXong == 1 || tr.Tiep is null ? $"; page_info{(tr.Tiep is null ? " (TRANG CUỐI)" : string.Empty)}: {tr.PageInfo}" : string.Empty) + ".");
            if (loi is not null)
            {
                ghe.LoiLuot = loi;
                ghe.LoaiLoi = LoaiLoiRiengLuot;
                ghe.LoiNang = !loiTam;   // D7: trang 1 xác nhận rỗng là lỗi TẠM — thử lại ở lượt ghé sau (đủ SoGheLoiDeBoLuot lượt ghé liên tiếp lỗi mới bỏ lượt), không bỏ ngay cả lượt đọc nhiều ngày
                return HuongSauViec.DungKhongGhiThem;
            }

            // A4: cùng một item_id nằm ở CẢ HAI tab (live và nháp) ⇒ live thắng. Trang nháp KHÔNG được đẩy lại id đã thấy ở live (trong lượt ghé này hay các lượt ghé trước) thành draft: Hub sẽ lật status
            // live → draft (rồi lần sau draft → live lại đặt lại first_seen_at). Bỏ qua = không vào ItemsMoi, không vào DaThayMoi ⇒ da_thay giữ "live". Id trùng ngay trong lượt ghé này (live đọc trước nháp)
            // thì để TryAdd bên dưới chặn: bản đầu (live) thắng.
            var boQuaNhapTrungLive = 0;
            foreach (var item in tr.Items)
            {
                if (viec.List == "draft" && DaThayOLive(ghe, item.ItemId))
                {
                    boQuaNhapTrungLive++;
                    continue;
                }

                if (ghe.DaThayMoi.TryAdd(item.ItemId, item.Status ?? viec.List))
                {
                    ghe.ItemsMoi.Add(item);
                }
            }

            if (boQuaNhapTrungLive > 0)
            {
                _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — {boQuaNhapTrungLive} SP ở trang nháp đã thấy ở tab LIVE — giữ live, không đẩy thành nháp.");
            }

            if (docLai)
            {
                _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — {(laXacNhan ? "XÁC NHẬN trang 1 của" : "đọc HẾT")} {(viec.List == "live" ? "danh sách SP đang bán" : "danh sách bản nháp")} mà số SP đã thấy THIẾU so với total {(viec.List == "live" ? moi.TotalLive : moi.TotalDraft)} "
                     + $"(đã thấy {DemSpDaThayCuaDanhSach(ghe, viec.List, tr.Items)}{(laXacNhan ? $", trang 1 có {soMoiTrenTrang} SP chưa từng thấy" : string.Empty)}) — ĐỌC LẠI danh sách từ đầu (lần {moi.LanDoc}/{DocDanSp.SoLanDocToiDaMoiDanhSach}), giữ id đã thấy.");
            }
            else if (laXacNhan && loi is null)
            {
                _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — XÁC NHẬN {(viec.List == "live" ? "danh sách SP đang bán" : "danh sách bản nháp")} ĐẠT (trang 1 đọc lại không cho thấy thiếu so với total {(viec.List == "live" ? moi.TotalLive : moi.TotalDraft)}) — sang {(moi.Pha == DocDanSp.PhaDraft ? "bản nháp" : "đối chiếu")}.");
            }

            ghe.TienDo = moi;
            return HuongSauViec.TiepTuc;
        }

        if (kq.Kiem is { Ok: true } kiem && kq.Viec is ViecKiemSp k)
        {
            // Ghi log MỌI mã gặp (mã "không tồn tại" thật của get_product_info chưa quan sát được trên Shopee — cần dữ liệu thật để biết).
            _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — kiểm SP {k.ItemId} (is_draft={k.IsDraft}{(k.LaDoiChung ? ", ĐỐI CHỨNG " + (ghe.DoiChungTruocOk is null ? "TRƯỚC" : "SAU") : string.Empty)}): ton={(kiem.Ton is null ? "null" : kiem.Ton.Value ? "true" : "false")}, code={(kiem.Code is { } c ? c.ToString(CultureInfo.InvariantCulture) : "null")}.");
            if (k.LaDoiChung)
            {
                var truoc = ghe.DoiChungTruocOk is null;
                var dat = kiem.Ton == true;
                if (truoc) { ghe.DoiChungTruocOk = dat; } else { ghe.DoiChungSauOk = dat; }
                if (!dat)
                {
                    ghe.DoiChungHong = true;
                    ghe.KetQuaLoat.Clear();   // cả loạt thành "không biết": bỏ hết kết quả tạm, không áp gì vào nghi vấn
                    ghe.KiemDangDo = null;
                    ghe.LoiLuot = $"SP đối chứng {k.ItemId} (vừa thấy ở lượt đọc) KHÔNG ra 'còn' {(truoc ? "TRƯỚC" : "SAU")} loạt kiểm bằng get_product_info (ton={(kiem.Ton is null ? "null" : "false")}, code={kiem.Code}) — bỏ mọi kết quả kiểm của lượt ghé này, không kết luận gì.";
                    ghe.LoaiLoi = LoaiLoiRiengLuot;
                    return HuongSauViec.DungKhongGhiThem;
                }

                if (!truoc)
                {
                    // Đối chứng SAU đạt (và TRƯỚC đã đạt) ⇒ loạt được tin: áp từng kết quả vào dòng nghi vấn.
                    foreach (var (id, ton) in ghe.KetQuaLoat)
                    {
                        var dong = NghiVanHienTai(ghe).FirstOrDefault(n => n.ItemId == id);
                        if (dong is not null)
                        {
                            ghe.NghiVanDoi[id] = DocDanSp.ApDungKiem(dong, ton, ghe.Id);
                        }
                    }

                    ghe.KetQuaLoat.Clear();
                }

                return HuongSauViec.TiepTuc;
            }

            ghe.DaKiemTrongGhe.Add(k.ItemId);
            if (ghe.KiemDangDo is { } nua && nua.ItemId == k.ItemId)
            {
                // Câu thứ HAI của lần kiểm: kết luận từ cả hai câu (cùng mã ≠ 0 ngoài nhóm chặn ⇒ 'không còn').
                ghe.KiemDangDo = null;
                ghe.KetQuaLoat[k.ItemId] = DocDanSp.KetLuanMotLanKiem(nua.KetQuaDau, kiem);
            }
            else if (kiem.Ton == true)
            {
                ghe.KetQuaLoat[k.ItemId] = true;   // ra "còn" ngay câu đầu ⇒ khỏi hỏi câu thứ hai
            }
            else
            {
                ghe.KiemDangDo = new KiemMotNua(k.ItemId, k.IsDraft, kiem);
            }

            return HuongSauViec.TiepTuc;
        }

        ghe.LoiLuot = "kết quả việc sai dạng (không khớp loại việc).";
        ghe.LoaiLoi = LoaiLoiRiengLuot;
        return HuongSauViec.DungKhongGhiThem;
    }

    /// <summary>
    /// Id này đã được thấy ở tab LIVE ở các lượt ghé TRƯỚC của lượt đọc chưa (<c>sp_doc_dan_da_thay</c>, đọc một lần cho cả lượt ghé). CHỈ các lượt ghé trước: trùng ngay trong lượt ghé này
    /// đã có <c>ghe.DaThayMoi.TryAdd</c> chặn (live đọc trước nháp, bản đầu thắng) nên không cần kiểm lại ở đây.
    /// </summary>
    private bool DaThayOLive(Ghe ghe, long itemId)
    {
        ghe.LiveCuaGheTruoc ??= ghe.TienDoGoc is null
            ? new HashSet<long>()
            : _services.Results.GetDaThay(_accountId, ghe.Nhan).Where(kv => string.Equals(kv.Value, "live", StringComparison.Ordinal)).Select(kv => kv.Key).ToHashSet();
        return ghe.LiveCuaGheTruoc.Contains(itemId);
    }

    // ══════════════════════════════════════════════ 8. KẾT THÚC LƯỢT GHÉ ══════════════════════════════════════════════

    /// <summary>
    /// Hết việc: (1) lỗi phía Shopee thì đóng lượt ghé đúng loại (dữ liệu của lượt ghé bỏ); (2) không có việc nào ⇒ hoàn; (3) xác minh LẠI bằng shop_info CUỐI (shop_id phải đúng, sai / không đọc được ⇒ bỏ dữ liệu, không đẩy, không lưu
    /// vị trí); (4) đẩy Hub MỘT phần tạm; (5) commit tiến độ (một transaction, SAU khi Hub nhận); (6) pha chốt thì gửi LỆNH CHỐT RIÊNG cho Hub (id đích danh); (7) tự ghép sau lượt ghé đầu / sau chốt. Không ném (trừ huỷ).
    /// </summary>
    public async Task KetThucGheAsync(string shopLogin, KetQuaCuoiGhe cuoi, CancellationToken ct)
    {
        var nhan = (shopLogin ?? string.Empty).Trim();
        if (GheDangMoCua(nhan) is not { } ghe)
        {
            _log($"Đồng bộ SP: nhận kết thúc lượt ghé của shop \"{nhan}\" nhưng không có lượt ghé nào đang mở (đã huỷ / đã đóng) — bỏ.");
            BaoDoi(nhan, false);
            return;
        }

        try
        {
            await KetThucGheLoiAsync(ghe, cuoi, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // T3: KHÔNG đóng lượt ở đây. `ct` này là token mà runner đã nối thêm hạn giờ — nó có thể đã huỷ vì runner BỎ callback quá hạn chứ không phải người dùng bấm Dừng; chỉ runner (giữ `ct` ngoài)
            // phân biệt được. Lượt còn mở ⇒ runner gọi HuyAsync(shop, nguoiDungHuy) ngay sau: HOÀN nếu người dùng huỷ, LỖI SHOP nếu quá hạn.
            throw;
        }
        catch (Exception ex)
        {
            // Lưới cuối: bước này KHÔNG được làm hỏng shop. Lượt vẫn phải đóng — ghi lỗi (tính) để người dùng thấy.
            _log("Đồng bộ SP lỗi không lường trước: " + ex);
            try { DongVaGhi(ghe, KetCuc.LoiShop, () => GhiLoiGhe(ghe, "lỗi không lường trước: " + ex.Message, null, boLuot: false)); } catch { /* DB cũng hỏng — thôi */ }
        }
        finally
        {
            BaoDoi(nhan, false);
        }
    }

    /// <summary>Phân loại lỗi để đóng lượt ghé: (tắt vòng ngay, lỗi lặp, giữ đếm, có tính vào lỗi liên tiếp của lượt).</summary>
    private static (bool TatNgay, bool LoiLap, bool GiuDem, bool TinhVaoLuot) PhanLoaiLoiGhe(string? loai)
    {
        var tatNgay = DongBoSanPham.LaLoiTatVongNgay(loai) || loai == LoaiLoiHub;
        var loiLap = DongBoSanPham.LaLoiLapThiTatVong(loai);
        var giu = DongBoSanPham.LaLoiGiuNguyenDem(loai);
        // Không tính vào "lỗi liên tiếp của lượt": lỗi chặn (có phanh riêng), mất tab / ngoài seller (không phải lỗi của lượt), con trỏ (có bộ đếm riêng), Hub không trả lời (đường truyền, thử lại).
        var tinh = !(DongBoSanPham.LaLoiTatVongNgay(loai) || giu || loai == DongBoSanPham.LoiConTro || loai == LoaiLoiHub);
        return (tatNgay, loiLap, giu, tinh);
    }

    /// <summary>Đóng lượt ghé bằng LỖI (đúng một lần) theo loại; cập nhật bộ đếm lỗi lặp + tắt vòng.</summary>
    private void DongLoi(Ghe ghe, string loi, string? loai, bool boLuot = false, int soLanLoiThem = 1, bool tangConTro = false, bool tangDoiChung = false, bool xoaYeuCau = false)
    {
        var (tatNgay, loiLap, giu, tinh) = PhanLoaiLoiGhe(loai);
        var tat = tatNgay || (loiLap && _soLoiLapLienTiep + 1 >= SoLoiLapDeTatVong);
        if (!DongVaGhi(ghe, KetCuc.LoiShop, () =>
            {
                GhiLoiGhe(ghe, loi, loai, boLuot, tinh, soLanLoiThem, tangConTro, tangDoiChung);
                if (xoaYeuCau) { _services.Results.BoYeuCauDongBoSp(_accountId, ghe.Nhan, ghe.YeuCau); }
            }))
        {
            return;
        }

        if (tat) { _vongDaTat = true; }
        CapNhatDemLoiLap(loiLap, giu);
        _log($"Đồng bộ SP: shop \"{ghe.Nhan}\" — lượt ghé THẤT BẠI ({loai}): {loi}");
        if (tat)
        {
            _log("Đồng bộ SP: TẮT bước này cho hết vòng (các shop sau không đụng Shopee / Hub nữa; yêu cầu của nút được giữ cho vòng sau).");
        }
        else if (loiLap)
        {
            _log($"Đồng bộ SP: lỗi lạ / quá giờ lần {_soLoiLapLienTiep} liên tiếp trong vòng — gặp thêm ở shop kế mới tắt vòng.");
        }
    }

    private async Task KetThucGheLoiAsync(Ghe ghe, KetQuaCuoiGhe cuoi, CancellationToken ct)
    {
        var nhan = ghe.Nhan;

        // ── (1) lỗi phía Shopee ──
        if (cuoi.LoiShopDau is { Ok: false } ld)
        {
            var loai = DongBoSanPham.ChuanLoai(ld.Loai);
            var loi = $"{DongBoSanPham.MoTaLoi(loai)} [{loai}] khi đọc shop_info đầu lượt ghé: {ld.Loi}";
            if (loai == DongBoSanPham.LoiTamBeo) { Ghi429(); _vongDaTat = true; }
            else if (loai is DongBoSanPham.LoiBiChan or DongBoSanPham.LoiCaptcha or DongBoSanPham.LoiChanBot) { GhiChan(loai); _vongDaTat = true; }
            else if (loai == DongBoSanPham.LoiDangNhap) { _biChanTrongVong = true; _vongDaTat = true; }
            DongLoi(ghe, loi, loai);
            return;
        }

        if (ghe.LoiLuot is not null)
        {
            var loai = ghe.LoaiLoi;
            if (ghe.ConTroDau)
            {
                await DongConTroDauAsync(ghe).ConfigureAwait(false);
                return;
            }

            if (ghe.DoiChungHong)
            {
                var goc = ghe.TienDoGoc;
                var du = goc is not null && goc.DoiChungHong + 1 >= DocDanSp.SoGheDoiChungHongDeDung;
                DongLoi(ghe, du ? ghe.LoiLuot + $" (đối chứng hỏng {DocDanSp.SoGheDoiChungHongDeDung} lượt ghé liên tiếp — dừng lượt, không tin được get_product_info)" : ghe.LoiLuot, loai,
                    boLuot: du, tangDoiChung: true);
                return;
            }

            DongLoi(ghe, ghe.LoiLuot, loai, boLuot: ghe.LoiNang, soLanLoiThem: 1);
            return;
        }

        if (cuoi.HetGioLuotGhe)
        {
            DongLoi(ghe, "lượt ghé quá hạn / chặng rớt giữa chừng — đã bỏ dữ liệu của lượt ghé này.", DongBoSanPham.LoiQuaGio);
            return;
        }

        var coDuLieu = ghe.ItemsMoi.Count > 0 || ghe.NghiVanDoi.Count > 0 || ghe.SoViecXong > 0;

        // ── (2) không việc nào chạy ──
        if (ghe.CanShopee && ghe.SoViecXong == 0)
        {
            if (DongVaGhi(ghe, KetCuc.Hoan, () => HoanGhe(ghe)))
            {
                _log($"Đồng bộ SP: shop \"{nhan}\" — lượt ghé không làm được việc nào (hết ngân sách thời gian / hết việc) — HOÀN lần thử, không ghi lỗi.");
            }

            return;
        }

        // ── (3) xác minh LẠI bằng shop_info CUỐI ──
        if (ghe.CanShopee && coDuLieu)
        {
            var sc = cuoi.ShopCuoi;
            if (sc is null)
            {
                DongLoi(ghe, "không đọc được shop_info CUỐI lượt ghé — bỏ dữ liệu của lượt ghé, không đẩy, không lưu vị trí.", DongBoSanPham.LoiQuaGio);
                return;
            }

            if (!sc.Ok)
            {
                var loai = DongBoSanPham.ChuanLoai(sc.Loai);
                if (loai == DongBoSanPham.LoiTamBeo) { Ghi429(); _vongDaTat = true; }
                else if (loai is DongBoSanPham.LoiBiChan or DongBoSanPham.LoiCaptcha or DongBoSanPham.LoiChanBot) { GhiChan(loai); _vongDaTat = true; }
                else if (loai == DongBoSanPham.LoiDangNhap) { _biChanTrongVong = true; _vongDaTat = true; }
                DongLoi(ghe, $"shop_info CUỐI lượt ghé lỗi — {DongBoSanPham.MoTaLoi(loai)} [{loai}]: {sc.Loi} — bỏ dữ liệu của lượt ghé.", loai);
                return;
            }

            var idCuoi = sc.ShopId.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(idCuoi, ghe.ShopIdDoc, StringComparison.Ordinal))
            {
                DongLoi(ghe, $"shop_info CUỐI báo shop_id {idCuoi} KHÁC shop_id {ghe.ShopIdDoc} lúc đầu lượt ghé (tab đổi shop giữa chừng) — bỏ dữ liệu của lượt ghé, không đẩy, không lưu vị trí.", DongBoSanPham.LoiKhacShop);
                return;
            }

            var xm = XacMinh(nhan, sc.ShopId, sc.ShopName);
            if (!xm.DuocPhep)
            {
                DongLoi(ghe, xm.Loi!, DongBoSanPham.LoiKhacShop);
                return;
            }

            ghe.TenKhop = xm.TenKhop;
        }

        _coDocShopeeTrongVong |= ghe.CanShopee && ghe.SoViecXong > 0;
        await HoanTatGheAsync(ghe, ct).ConfigureAwait(false);
    }

    /// <summary>Hai lượt ghé LIÊN TIẾP gặp con-tro ở việc ĐẦU ⇒ DỪNG LƯỢT (KHÔNG tự đọc lại từ trang 1 vô hạn: tự động chờ hết N ngày — nút thì người dùng bấm lại); lần đầu ⇒ giữ lượt, đếm.</summary>
    private async Task DongConTroDauAsync(Ghe ghe)
    {
        var goc = ghe.TienDoGoc;
        var lan = (goc?.ConTroHong ?? 0) + 1;
        if (goc is null || lan >= DocDanSp.SoGheConTroHongDeDung)
        {
            DongLoi(ghe, "Shopee không cho đọc tiếp sau vài giờ (con trỏ trang đã hết hạn — lượt ghé " + lan + " liên tiếp), cần đổi cách đọc — dừng lượt, KHÔNG tự đọc lại từ trang 1 "
                         + $"(tự động: chờ {_services.Settings.GetSpSyncNgay()} ngày; nút \"Đồng bộ SP ngay\": bấm lại để bắt đầu lại). {ghe.LoiLuot}", DongBoSanPham.LoiConTro,
                boLuot: true, soLanLoiThem: 20, xoaYeuCau: true);
            await Task.CompletedTask.ConfigureAwait(false);
            return;
        }

        DongLoi(ghe, $"con trỏ trang không dùng được (lần {lan}/{DocDanSp.SoGheConTroHongDeDung}) — thử lại đúng con trỏ đó ở lượt ghé sau. {ghe.LoiLuot}", DongBoSanPham.LoiConTro, tangConTro: true);
    }
}
