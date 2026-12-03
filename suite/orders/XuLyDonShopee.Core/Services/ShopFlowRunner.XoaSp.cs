namespace XuLyDonShopee.Core.Services;

// Bước PHỤ CUỐI của một lượt shop: nếu Hub có yêu cầu xoá SP đang bán của shop này MÀ người dùng đã gõ xác nhận số lượng ở Product Man, check đơn tự xoá (xem IXoaSpTheoYeuCauHub).
// Cùng khuôn an toàn với DongBoSanPhamAsync: bước phụ, KHÔNG ném (trừ huỷ của người dùng), không đổi kết quả shop / cờ captcha, bỏ qua khi captcha hoặc thân shop chưa chạy trọn, có hạn cứng.
internal sealed partial class ShopFlowRunner
{
    private readonly IXoaSpTheoYeuCauHub? _xoaSpHub;

    /// <summary>HẠN CỨNG của cả bước xoá (đọc live + tối đa 50 lô + đọc lại): quá thì dừng, báo "không xác nhận được" nếu đã gửi lệnh xoá.</summary>
    internal TimeSpan HanCungXoaSp { get; set; } = TimeSpan.FromMinutes(25);

    /// <summary>Nghỉ giữa hai lần chạm Shopee của bước xoá (đọc trang, gửi lô, đọc lại). Production = <c>Task.Delay</c>; test tiêm bản không ngủ và ghi lại.</summary>
    internal Func<TimeSpan, CancellationToken, Task> NghiXoaSp { get; set; } = (d, ct) => Task.Delay(d, ct);

    /// <summary>Hạn chờ gói <c>productDelete</c> — mặc định <see cref="OrdersBridgeChannel.ChoChang.ProductDelete"/>; CHỈ test rút ngắn.</summary>
    internal TimeSpan HanChoXoaSp { get; set; } = OrdersBridgeChannel.ChoChang.ProductDelete;

    /// <summary>TRẦN CỨNG số trang mỗi lần đọc danh sách (chặn vòng lặp vô tận khi con trỏ lặp). Trần thật của một lần đọc suy từ Total + cỡ trang của trang đầu (<see cref="SoTrangUocTinh"/> + <see cref="TrangDuPhongDocXoa"/>),
    /// không vượt trần này — shop tối đa 3000 SP / 48 mỗi trang = 63 trang vẫn lọt.</summary>
    internal const int TranCungTrangDocXoa = 120;

    /// <summary>Số trang dư cho phép ngoài ceil(Total / cỡ trang) (SP mới thêm / xoá giữa lúc đọc làm Total lệch).</summary>
    internal const int TrangDuPhongDocXoa = 3;

    /// <summary>Cỡ trang live mặc định của Seller Centre khi gói trả không nói cỡ trang.</summary>
    internal const int CoTrangLiveMacDinh = 48;

    /// <summary>Số trang ước tính của danh sách DRAFT khi chưa đọc (bản nháp thường rất ít) — cộng vào số trang đọc-hết để so với số id khi chọn kiểm từng SP sau khi xoá.</summary>
    internal const int TrangDraftUocTinh = 1;

    /// <summary>Ước số trang của một danh sách: ceil(total / cỡ trang) (≥ 1; cỡ trang ≤ 0 → <see cref="CoTrangLiveMacDinh"/>).</summary>
    internal static int SoTrangUocTinh(long? total, int coTrang)
    {
        var size = coTrang > 0 ? coTrang : CoTrangLiveMacDinh;
        return total is > 0 ? (int)Math.Min(int.MaxValue / 2, (total.Value + size - 1) / size) : 1;
    }

    /// <summary>Bước xoá đã gặp lỗi chặn / 429 / đăng nhập / captcha / hết giờ ở một lần đọc hay kiểm: KHÔNG gửi thêm request Shopee nào nữa trong bước (tương đương <see cref="HuongSauViec.DungKhongGhiThem"/>).</summary>
    private bool _xoaDung;

    /// <summary>Số trang live ước tính (từ trang đầu của lần đọc trước khi xoá) — căn cứ chọn "kiểm từng SP" thay vì đọc hết danh sách.</summary>
    private int _xoaSoTrangLive = 1;

    /// <summary>Nghỉ giữa các lô xoá / các trang đọc: ngẫu nhiên trong [<see cref="NghiXoaToiThieu"/>, <see cref="NghiXoaToiDa"/>].</summary>
    internal static readonly TimeSpan NghiXoaToiThieu = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan NghiXoaToiDa = TimeSpan.FromSeconds(6);

    /// <summary>Chờ cho Shopee cập nhật trước khi đọc lại sau khi xoá (khớp <c>settleMs</c> của lõi seller-sync) và số lần đọc lại tối đa (<c>settleTries</c>).</summary>
    internal static readonly TimeSpan ChoSauXoa = TimeSpan.FromSeconds(3);
    internal const int SoLanDocLaiSauXoa = 2;

    private Task NghiNgauNhienXoaAsync(CancellationToken ct)
        => NghiXoaSp(TimeSpan.FromMilliseconds(RngGhe.Next((int)NghiXoaToiThieu.TotalMilliseconds, (int)NghiXoaToiDa.TotalMilliseconds + 1)), ct);

    private async Task XoaSpTheoYeuCauAsync(string shopLogin, CancellationToken ct)
    {
        var hub = _xoaSpHub;
        if (hub is null || string.IsNullOrWhiteSpace(shopLogin)) { return; }
        if (_ch.CaptchaSeen) { return; }
        if (!_thanShopChayTron)
        {
            L("Xoá SP: bỏ qua — thân flow shop chưa chạy trọn (captcha / lỗi địa chỉ).");
            return;
        }

        _xoaDung = false;
        _xoaSoTrangLive = 1;
        var captchaTruocBuoc = _ch.CaptchaSeen;
        string? tokenCuoi = null;
        try
        {
            try { hub.BaoGheShop(shopLogin); } catch (Exception ex) { L("Xoá SP: báo ghé shop lỗi — " + ex.Message); }
            var tim = await ChayCoHanAsync(c => hub.TimYeuCauAsync(shopLogin, c), HanChoHoiApp, ct, "tìm yêu cầu xoá SP").ConfigureAwait(false);
            if (!tim.Xong || tim.KetQua is not { } yc) { return; }
            if (yc.SoDaGo <= 0) { return; }

            using var han = CancellationTokenSource.CreateLinkedTokenSource(ct);
            han.CancelAfter(HanCungXoaSp);
            try
            {
                await ChayXoaSpAsync(hub, yc, shopLogin, han.Token, ct, t => tokenCuoi = t).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && han.IsCancellationRequested)
            {
                L($"Xoá SP: quá hạn cứng {HanCungXoaSp.TotalMinutes:0.##} phút — dừng.");
                if (tokenCuoi is not null) { await HuyDongBoSpBestEffortAsync(tokenCuoi).ConfigureAwait(false); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (tokenCuoi is not null) { await HuyDongBoSpBestEffortAsync(tokenCuoi).ConfigureAwait(false); }
            throw;
        }
        catch (Exception ex)
        {
            L("Xoá SP lỗi: " + ex.Message + " — bỏ qua bước này, phần đã xong không bị ảnh hưởng.");
            if (tokenCuoi is not null) { await HuyDongBoSpBestEffortAsync(tokenCuoi).ConfigureAwait(false); }
        }
        finally
        {
            _ch.DongProductSync();
            _ch.CaptchaSeen = captchaTruocBuoc;
        }
    }

    private async Task ChayXoaSpAsync(IXoaSpTheoYeuCauHub hub, YeuCauXoaSp yc, string shopLogin, CancellationToken han, CancellationToken ct, Action<string> datToken)
    {
        // 1) Đúng shop? shop_id Shopee đọc được PHẢI bằng shop_id của yêu cầu (seller shop id = shop_id Shopee).
        var kqShop = await DocShopInfoAsync(han, datToken).ConfigureAwait(false);
        if (!kqShop.Ok) { L($"Xoá SP: không đọc được shop_info ({DongBoSanPham.MoTaLoi(kqShop.Loai)}) — không xoá."); return; }
        if (kqShop.ShopId != yc.SellerShopId)
        {
            L($"Xoá SP: shop đang mở (id {kqShop.ShopId}) KHÁC shop của yêu cầu (id {yc.SellerShopId}) — không xoá.");
            return;
        }

        // 2) Danh sách đủ điều kiện (Hub lọc lại) — KHÔNG BAO GIỜ nhiều hơn số người dùng đã gõ.
        var hoi = await ChayCoHanAsync(c => hub.LayDanhSachXoaAsync(yc, c), HanChoHoiApp, ct, "lấy danh sách SP cần xoá").ConfigureAwait(false);
        if (!hoi.Xong || hoi.KetQua is not { Count: > 0 } ds) { return; }
        var duDieuKien = ds.Distinct().ToList();
        if (!XoaSpTheoYeuCau.DuocXoaTuDong(yc.SoDaGo, duDieuKien.Count))
        {
            L($"Xoá SP: yêu cầu #{yc.RequestId} còn {duDieuKien.Count} SP đủ điều kiện nhưng người dùng chỉ gõ xác nhận {yc.SoDaGo} — KHÔNG xoá tự động (xoá bằng extension).");
            return;
        }

        // 3) Giữ chỗ (extension seller-sync không được xoá song song).
        var giu = await ChayCoHanAsync(c => hub.GiuChoAsync(yc, c), HanChoHoiApp, ct, "giữ chỗ yêu cầu xoá").ConfigureAwait(false);
        if (!giu.Xong || !giu.KetQua) { L($"Xoá SP: không giữ chỗ được yêu cầu #{yc.RequestId} (bên khác đang xử lý / không còn chờ) — không xoá."); return; }

        // Từ đây tới lúc gửi lệnh xoá ĐẦU TIÊN: bỏ giữa chừng (lỗi đọc, 429, huỷ, hạn cứng, Hub không cho) thì phải NHẢ giữ chỗ để user xoá bằng extension ngay (không bị khoá tới hết lease).
        var canNha = true;
        try
        {
            await XoaSauKhiGiuChoAsync(hub, yc, duDieuKien, han, ct, datToken, () => canNha = false).ConfigureAwait(false);
        }
        finally
        {
            if (canNha)
            {
                var nha = await ChayCoHanAsync(c => hub.NhaChoAsync(yc, c), HanChoHoiApp, CancellationToken.None, "nhả giữ chỗ yêu cầu xoá").ConfigureAwait(false);
                L(nha.Xong && nha.KetQua ? $"Xoá SP: đã nhả giữ chỗ yêu cầu #{yc.RequestId} (chưa xoá gì)." : $"Xoá SP: KHÔNG nhả được giữ chỗ yêu cầu #{yc.RequestId} — tự hết hạn sau vài chục phút.");
            }
        }
    }

    private async Task XoaSauKhiGiuChoAsync(IXoaSpTheoYeuCauHub hub, YeuCauXoaSp yc, List<long> duDieuKien, CancellationToken han, CancellationToken ct, Action<string> datToken, Action daGuiLenh)
    {
        // 4) Đang bán thật? Trang live ĐẦU cho biết Total + cỡ trang ⇒ ước số trang đọc-hết; ít id hơn số trang thì kiểm từng SP (checkProduct) rẻ hơn.
        var kqTrang0 = await GuiViecXoaAsync(new ViecTrangSp("live", null, 0, 0), han, datToken).ConfigureAwait(false);
        if (kqTrang0.Trang is not { Ok: true, SoKhongDocDuoc: 0 } trang0)
        {
            L($"Xoá SP: không đọc được trang danh sách đang bán ({kqTrang0.LoiChu ?? "dữ liệu không dùng được"}) — không xoá gì.");
            return;
        }

        _xoaSoTrangLive = SoTrangUocTinh(trang0.Total, trang0.Size > 0 ? trang0.Size : trang0.Items.Count);
        var canXoa = new List<long>();
        var khongConLive = new List<long>();
        if (!string.IsNullOrEmpty(trang0.Tiep) && duDieuKien.Count <= _xoaSoTrangLive)
        {
            L($"Xoá SP: {duDieuKien.Count} SP ≤ ~{_xoaSoTrangLive} trang danh sách — kiểm từng SP thay vì đọc hết.");
            var trangDau = trang0.Items.Select(i => i.ItemId).ToHashSet();
            var first = true;
            foreach (var id in duDieuKien)
            {
                if (trangDau.Contains(id)) { canXoa.Add(id); continue; }
                if (!first) { await NghiNgauNhienXoaAsync(han).ConfigureAwait(false); }
                first = false;
                var k = await KiemMotSpAsync(id, false, han, datToken).ConfigureAwait(false);
                if (!k.Ok) { L("Xoá SP: kiểm SP lỗi — dừng, không xoá gì."); return; }
                if (k.Ton == true) { canXoa.Add(id); } else { khongConLive.Add(id); }   // false = không còn đang bán; null = không biết ⇒ KHÔNG đụng tới
            }
        }
        else
        {
            var live = await DocHetDanhSachAsync("live", han, datToken, trang0).ConfigureAwait(false);
            if (live is null) { L("Xoá SP: không đọc đủ danh sách đang bán — không xoá gì."); return; }
            canXoa.AddRange(duDieuKien.Where(live.Contains));
            khongConLive.AddRange(duDieuKien.Where(i => !live.Contains(i)));
        }

        L($"Xoá SP: yêu cầu #{yc.RequestId} — {duDieuKien.Count} SP đủ điều kiện, {canXoa.Count} đang bán, {khongConLive.Count} không còn đang bán / chưa rõ.");

        if (canXoa.Count == 0)
        {
            await BaoXoaAsync(hub, yc, new KetQuaBaoXoaSp([], khongConLive, [], true, false, $"không có SP nào còn đang bán trong {duDieuKien.Count} SP của yêu cầu"), ct).ConfigureAwait(false);
            daGuiLenh();
            return;
        }

        // 5) Từng lô (≤ 20): hỏi Hub lại + gia hạn giữ chỗ → xoá → nghỉ.
        var daGui = new List<long>();
        var lo2KetCuc = new Dictionary<long, KetCucLoXoa>();
        string? dungVi = null;
        var lo = XoaSpTheoYeuCau.ChiaLo(canXoa);
        for (var i = 0; i < lo.Count; i++)
        {
            han.ThrowIfCancellationRequested();
            if (i > 0) { await NghiNgauNhienXoaAsync(han).ConfigureAwait(false); }
            var van = await ChayCoHanAsync(async c => await hub.VanDuocXoaAsync(yc, c).ConfigureAwait(false) && await hub.GiuChoAsync(yc, c).ConfigureAwait(false), HanChoHoiApp, ct, "hỏi Hub trước lô xoá").ConfigureAwait(false);
            if (!van.Xong || !van.KetQua) { dungVi = $"Hub không còn cho xoá trước lô {i + 1} (đã huỷ / bên khác giữ / không hỏi được)"; break; }

            KetCucLoXoa kc; string? lyDo;
            try { (kc, lyDo) = await GuiMotLoXoaAsync(lo[i], han, datToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { daGuiLenh(); throw; }       // huỷ giữa lúc gửi: lệnh CÓ THỂ đã tới Shopee ⇒ không nhả giữ chỗ
            if (kc != KetCucLoXoa.ChuaGui) { daGuiLenh(); }                  // từ đây lệnh xoá CÓ THỂ đã tới Shopee: không nhả giữ chỗ nữa, báo kết quả thật
            if (kc == KetCucLoXoa.ChuaGui) { dungVi = $"lô {i + 1} chưa gửi được: {lyDo}"; break; }
            daGui.AddRange(lo[i]);
            foreach (var id in lo[i]) { lo2KetCuc[id] = kc; }
            if (kc != KetCucLoXoa.Ok) { dungVi = $"lô {i + 1}: {(kc == KetCucLoXoa.TuChoi ? "Shopee từ chối" : "không rõ kết quả")} ({lyDo})"; break; }
        }

        if (daGui.Count == 0)
        {
            L("Xoá SP: không gửi được lô nào — " + dungVi + ". Yêu cầu vẫn chờ.");
            return;
        }

        // 6) Xác nhận: ít id thì kiểm từng SP (live + bản nháp), nhiều thì đọc lại cả danh sách. Id chỉ coi là mất khi vắng ở CẢ HAI; không biết ⇒ chưa xác nhận.
        var conLai = await DocLaiSauXoaAsync(daGui, han, datToken).ConfigureAwait(false);
        KetQuaBaoXoaSp bao;
        if (conLai is null)
        {
            bao = new KetQuaBaoXoaSp([], [], daGui, false, dungVi is not null,
                $"chưa xác nhận được kết quả xoá (đã gửi {daGui.Count} id)" + (dungVi is null ? "" : "; dừng: " + dungVi) + " — xác nhận lại sau");
        }
        else
        {
            var chuaKetLuan = conLai.Where(id => lo2KetCuc.GetValueOrDefault(id) is KetCucLoXoa.Ok or KetCucLoXoa.KhongRo).ToList();
            if (chuaKetLuan.Count > 0)
            {
                bao = new KetQuaBaoXoaSp([], [], daGui, false, dungVi is not null,
                    $"chưa kết luận: {chuaKetLuan.Count} SP Shopee báo đã xoá nhưng vẫn còn hiện / chưa kiểm được sau khi chờ" + (dungVi is null ? "" : "; dừng: " + dungVi) + " — xác nhận lại sau vài phút");
            }
            else
            {
                var daXoa = daGui.Where(id => !conLai.Contains(id)).ToList();
                var chua = conLai.Concat(khongConLive).Distinct().ToList();
                var chuaGuiHet = canXoa.Count > daGui.Count;
                bao = new KetQuaBaoXoaSp(daXoa, chua, daGui, true, dungVi is not null || chuaGuiHet,
                    $"check đơn: đã xoá {daXoa.Count}/{duDieuKien.Count}; còn {chua.Count} chưa xoá" + (dungVi is null ? "" : "; dừng: " + dungVi));
            }
        }

        await BaoXoaAsync(hub, yc, bao, ct).ConfigureAwait(false);
    }

    private async Task BaoXoaAsync(IXoaSpTheoYeuCauHub hub, YeuCauXoaSp yc, KetQuaBaoXoaSp bao, CancellationToken ct)
    {
        var r = await ChayCoHanAsync(c => hub.BaoKetQuaAsync(yc, bao, c), HanChoGoiApp, ct, "báo kết quả xoá SP").ConfigureAwait(false);
        L(r.Xong && r.KetQua
            ? $"Xoá SP: đã báo Hub yêu cầu #{yc.RequestId} ({(bao.DaXacNhan ? $"xoá {bao.DaXoa.Count}, chưa xoá {bao.ChuaXoa.Count}" : "CHƯA xác nhận")})."
            : $"Xoá SP: BÁO HUB THẤT BẠI cho yêu cầu #{yc.RequestId} — kết quả: xoá {bao.DaXoa.Count}, đã gửi {bao.DaGui.Count}, xác nhận={bao.DaXacNhan}.");
    }

    /// <summary>Gửi MỘT lô xuống extension (<c>deleteLiveItems</c>) và chờ gói <c>productDelete</c> đúng token. Lỗi chặng (hết giờ / cầu nối rớt) ⇒ <see cref="KetCucLoXoa.KhongRo"/> (đã có thể gửi). Huỷ / hạn cứng thì ném.</summary>
    private async Task<(KetCucLoXoa KetCuc, string? LyDo)> GuiMotLoXoaAsync(IReadOnlyList<long> ids, CancellationToken han, Action<string> datToken)
    {
        var token = Guid.NewGuid().ToString("N");
        datToken(token);
        try
        {
            var tcs = _ch.ArmProductDelete(token);
            await _ch.SendAsync(new { action = "deleteLiveItems", token, ids }).ConfigureAwait(false);
            var json = await _ch.AwaitAsync(tcs, HanChoXoaSp, han).ConfigureAwait(false);
            if (json is null && _ch.CaptchaSeen) { return (KetCucLoXoa.KhongRo, "trang xác minh/captcha hiện ra giữa lúc xoá"); }
            return XoaSpTheoYeuCau.PhanTichGoiXoa(json);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            L("Xoá SP: lỗi chặng gửi lô — " + ex.Message);
            await HuyDongBoSpBestEffortAsync(token).ConfigureAwait(false);
            return (KetCucLoXoa.KhongRo, ex.Message);
        }
    }

    /// <summary>MỘT việc đọc / kiểm tới extension, có phanh: lỗi bất kỳ (429, chặn, đăng nhập, captcha, hết giờ…) ⇒ đặt <see cref="_xoaDung"/> và từ đó MỌI việc kế tiếp trả lỗi NGAY, không gửi gì tới Shopee.</summary>
    private async Task<KetQuaViecSp> GuiViecXoaAsync(ViecGheSp viec, CancellationToken han, Action<string> datToken)
    {
        if (_xoaDung)
        {
            return viec is ViecTrangSp
                ? new KetQuaViecSp(viec, DongBoSanPham.LoiTrang(DongBoSanPham.LoiKhac, "bước xoá đã dừng sau lỗi trước đó"), null)
                : new KetQuaViecSp(viec, null, DongBoSanPham.LoiKiem(DongBoSanPham.LoiKhac, "bước xoá đã dừng sau lỗi trước đó"));
        }

        var kq = await GuiMotViecAsync(viec, han, datToken).ConfigureAwait(false);
        if (kq.Loi || _ch.CaptchaSeen)
        {
            _xoaDung = true;
            L($"Xoá SP: {DongBoSanPham.MoTaLoi(kq.Loai)} khi đọc / kiểm Shopee ({kq.LoiChu}) — dừng bước, không gửi thêm request nào.");
        }

        return kq;
    }

    /// <summary>Kiểm MỘT SP (<c>checkProduct</c>): Ok=false ⇒ lỗi (đã dừng bước); Ton true = còn, false = không còn, null = không biết (KHÔNG BAO GIỜ coi là đã xoá).</summary>
    private async Task<(bool Ok, bool? Ton)> KiemMotSpAsync(long itemId, bool laDraft, CancellationToken han, Action<string> datToken)
    {
        var kq = await GuiViecXoaAsync(new ViecKiemSp(itemId, laDraft, false), han, datToken).ConfigureAwait(false);
        return kq.Kiem is { Ok: true } k ? (true, k.Ton) : (false, null);
    }

    /// <summary>Đọc HẾT một danh sách (<c>live</c> theo con trỏ / <c>draft</c> theo số trang), mỗi trang một lệnh, nghỉ ngẫu nhiên giữa các trang. <paramref name="trangDauSan"/> = trang đầu đã đọc (live) — không đọc lại.
    /// Trần số trang = ceil(Total / cỡ trang) + <see cref="TrangDuPhongDocXoa"/> (từ trang đầu), không vượt <see cref="TranCungTrangDocXoa"/>. null = không đọc đủ (lỗi trang, dòng không đọc được id, vượt trần trang, tổng không khớp).</summary>
    private async Task<HashSet<long>?> DocHetDanhSachAsync(string list, CancellationToken han, Action<string> datToken, KetQuaTrangSp? trangDauSan = null)
    {
        var ids = new HashSet<long>();
        string? tiep = null;
        long? tong = null;
        var tran = TranCungTrangDocXoa;
        for (var trang = 0; trang < tran; trang++)
        {
            KetQuaTrangSp? t;
            if (trang == 0 && trangDauSan is not null) { t = trangDauSan; }
            else
            {
                if (trang > 0) { await NghiNgauNhienXoaAsync(han).ConfigureAwait(false); }
                var viec = list == "live"
                    ? new ViecTrangSp("live", tiep, 0, 0)
                    : new ViecTrangSp("draft", null, trang + 1, 0);
                t = (await GuiViecXoaAsync(viec, han, datToken).ConfigureAwait(false)).Trang;
            }

            if (t is null || !t.Ok)
            {
                L($"Xoá SP: đọc danh sách {list} lỗi — {t?.Loi ?? "không có dữ liệu"}.");
                return null;
            }

            if (t.SoKhongDocDuoc > 0) { L($"Xoá SP: danh sách {list} có {t.SoKhongDocDuoc} dòng không đọc được id — không tin."); return null; }
            foreach (var sp in t.Items) { ids.Add(sp.ItemId); }
            if (tong is null)
            {
                tong = t.Total;
                if (t.Total is > 0) { tran = Math.Min(TranCungTrangDocXoa, SoTrangUocTinh(t.Total, t.Size > 0 ? t.Size : t.Items.Count) + TrangDuPhongDocXoa); }
            }

            if (list == "live")
            {
                tiep = t.Tiep;
                if (string.IsNullOrEmpty(tiep)) { return TongKhop(ids, tong) ? ids : null; }
            }
            else if (t.Items.Count == 0 || (tong is { } n && ids.Count >= n))
            {
                return ids;
            }
        }

        L($"Xoá SP: danh sách {list} dài quá {tran} trang — không đọc đủ.");
        return null;
    }

    private static bool TongKhop(HashSet<long> ids, long? tong) => tong is not { } n || ids.Count >= n;

    /// <summary>Sau khi xoá: chờ rồi xác nhận (tối đa <see cref="SoLanDocLaiSauXoa"/> lần cho tới khi hết id còn lại). Ít id (≤ số trang live ước tính + <see cref="TrangDraftUocTinh"/>) ⇒ kiểm TỪNG SP (live rồi bản nháp);
    /// nhiều ⇒ đọc lại cả live + bản nháp. Trả các id ĐÃ GỬI mà còn hiện HOẶC chưa biết (không bao giờ coi "không biết" là đã xoá); null = đọc / kiểm lỗi (đã dừng bước).</summary>
    private async Task<List<long>?> DocLaiSauXoaAsync(IReadOnlyList<long> daGui, CancellationToken han, Action<string> datToken)
    {
        var tungSp = daGui.Count <= _xoaSoTrangLive + TrangDraftUocTinh;
        List<long>? con = null;
        var conLai = daGui.ToList();
        for (var lan = 0; lan < SoLanDocLaiSauXoa; lan++)
        {
            await NghiXoaSp(ChoSauXoa, han).ConfigureAwait(false);
            if (tungSp)
            {
                var tiep = new List<long>();
                var dau = true;
                foreach (var id in conLai)
                {
                    if (!dau) { await NghiNgauNhienXoaAsync(han).ConfigureAwait(false); }
                    dau = false;
                    var live = await KiemMotSpAsync(id, false, han, datToken).ConfigureAwait(false);
                    if (!live.Ok) { return null; }
                    if (live.Ton == true) { tiep.Add(id); continue; }
                    await NghiNgauNhienXoaAsync(han).ConfigureAwait(false);
                    var nhap = await KiemMotSpAsync(id, true, han, datToken).ConfigureAwait(false);
                    if (!nhap.Ok) { return null; }
                    if (live.Ton is null || nhap.Ton is not false) { tiep.Add(id); }
                }

                conLai = tiep;
                con = tiep;
            }
            else
            {
                var live = await DocHetDanhSachAsync("live", han, datToken).ConfigureAwait(false);
                if (live is null) { return null; }
                await NghiNgauNhienXoaAsync(han).ConfigureAwait(false);
                var nhap = await DocHetDanhSachAsync("draft", han, datToken).ConfigureAwait(false);
                if (nhap is null) { return null; }
                con = daGui.Where(id => live.Contains(id) || nhap.Contains(id)).ToList();
            }

            if (con.Count == 0) { return con; }
        }

        return con;
    }
}
