namespace XuLyDonShopee.Core.Services;

// Bước PHỤ của một lượt shop: nếu Hub có yêu cầu xoá SP đang bán của shop này MÀ người dùng đã gõ xác nhận số lượng ở Product Man, check đơn tự xoá DẦN qua các lượt ghé (xem IXoaSpTheoYeuCauHub,
// plans/2026-12-03-xoa-nhieu-sp-qua-check-don.md). Cùng khuôn an toàn với DongBoSanPhamAsync: bước phụ, KHÔNG ném (trừ huỷ của người dùng), không đổi kết quả shop / cờ captcha, bỏ qua khi captcha hoặc thân shop chưa
// chạy trọn, có hạn cứng.
//
// KHÔNG BAO GIỜ đọc trọn danh sách SP (live / bản nháp) ở bước này — trước cũng như sau khi xoá: mỗi lượt ghé chỉ một loại tải nặng lên Shopee. Trước xoá chỉ: shop_info (xác minh shop) → Hub lọc lại → giữ chỗ → hỏi Hub trước mỗi lô.
// Sau mỗi lô coi theo gói trả về của Shopee (200 + code 0 = đã xoá; từ chối rõ = chưa xoá; không rõ = attempted) và BÁO HUB NGAY (/progress). Xác nhận lại yêu cầu unconfirmed chỉ kiểm từng SP, có trần và cách quãng.
internal sealed partial class ShopFlowRunner
{
    private readonly IXoaSpTheoYeuCauHub? _xoaSpHub;

    /// <summary>HẠN CỨNG của cả bước xoá (quota ngân sách 3 phút + chờ Hub): quá thì dừng; lô đang bay thì báo "không rõ" (attempted) nếu còn báo được.</summary>
    internal TimeSpan HanCungXoaSp { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Nghỉ giữa hai lần chạm Shopee của bước xoá (giữa các lô / các lần kiểm). Production = <c>Task.Delay</c>; test tiêm bản không ngủ và ghi lại.</summary>
    internal Func<TimeSpan, CancellationToken, Task> NghiXoaSp { get; set; } = (d, ct) => Task.Delay(d, ct);

    /// <summary>Hạn chờ gói <c>productDelete</c> — mặc định <see cref="OrdersBridgeChannel.ChoChang.ProductDelete"/>; CHỈ test rút ngắn.</summary>
    internal TimeSpan HanChoXoaSp { get; set; } = OrdersBridgeChannel.ChoChang.ProductDelete;

    /// <summary>QUOTA mỗi lượt ghé: tối đa chừng này SP (5 lô × 20) — hết cái này HOẶC <see cref="NganSachXoaMoiLuotGhe"/> trước thì dừng, phần còn lại để lượt ghé sau. Ước lượng an toàn, chưa biết ngưỡng 429 của API xoá — chỉnh sau khi chạy thật.</summary>
    internal const int TranSpXoaMoiLuotGhe = 100;

    /// <summary>NGÂN SÁCH thời gian của phần xoá trong một lượt ghé: không bắt đầu lô mới khi đã dùng chừng này (kể từ lúc bắt đầu gửi lô đầu của bước).</summary>
    internal static readonly TimeSpan NganSachXoaMoiLuotGhe = TimeSpan.FromMinutes(3);

    /// <summary>Ngân sách thời gian đang áp dụng (mặc định <see cref="NganSachXoaMoiLuotGhe"/>); CHỈ test rút ngắn.</summary>
    internal TimeSpan NganSachXoa { get; set; } = NganSachXoaMoiLuotGhe;

    /// <summary>Số lượt ghé kế tiếp của shop mà bước xoá bị BỎ QUA sau khi gặp 429 / 403 / chặn / captcha / đăng nhập ở lệnh xoá hoặc lúc kiểm. Lượt ghé thứ 3 sau đó xoá tiếp.</summary>
    internal const int LuotNghiSauPhanhXoa = 2;

    /// <summary>Yêu cầu có TỪNG này SP trở xuống thì kiểm từng SP (<c>get_product_info</c>) TRƯỚC khi xoá — chỉ để bỏ SP "đã mất trước khi xoá" (ton=false). Nhiều hơn thì không kiểm gì (không đọc danh sách, không kiểm từng SP).</summary>
    internal const int TranSpKiemTungSpTruocXoa = 5;

    /// <summary>Xác nhận lại yêu cầu <c>unconfirmed</c>: kiểm TỐI ĐA chừng này SP mỗi lần (mỗi SP một lần hỏi live, ton=false mới hỏi thêm bản nháp) — KHÔNG đọc danh sách.</summary>
    internal const int TranIdXacNhanLaiMoiLuot = 10;

    /// <summary>Xác nhận lại cùng MỘT yêu cầu cách nhau ít nhất chừng này (theo bộ nhớ của phiên; khởi động lại thì được thử lại).</summary>
    internal static readonly TimeSpan GianCachXacNhanLai = TimeSpan.FromHours(6);

    /// <summary>Nghỉ giữa các lô xoá / các lần kiểm: ngẫu nhiên trong [<see cref="NghiXoaToiThieu"/>, <see cref="NghiXoaToiDa"/>].</summary>
    internal static readonly TimeSpan NghiXoaToiThieu = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan NghiXoaToiDa = TimeSpan.FromSeconds(6);

    /// <summary>Bước xoá đã gặp lỗi chặn / 429 / đăng nhập / captcha / hết giờ ở một lần đọc hay kiểm: KHÔNG gửi thêm request Shopee nào nữa trong bước (tương đương <see cref="HuongSauViec.DungKhongGhiThem"/>).</summary>
    private bool _xoaDung;

    /// <summary>Nhãn shop của bước xoá đang chạy (để đặt phanh).</summary>
    private string _xoaShop = "";

    /// <summary>Phanh theo shop: số lượt ghé kế tiếp còn phải bỏ bước xoá (đặt <see cref="LuotNghiSauPhanhXoa"/> khi dính 429 / chặn).</summary>
    private readonly Dictionary<string, int> _phanhXoa = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sổ xác nhận lại theo yêu cầu: lần thử cuối, các id đã kiểm (không kiểm lại), các id đã kết luận "đã xoá".</summary>
    private sealed class SoXacNhanLai
    {
        public DateTime LanCuoi = DateTime.MinValue;
        public readonly HashSet<long> DaKiem = new();
        public readonly HashSet<long> DaXoa = new();
    }

    private readonly Dictionary<long, SoXacNhanLai> _xacNhanLai = new();

    /// <summary>Việc xoá của lượt ghé này (đã quyết TRƯỚC khi đồng bộ SP để đồng bộ nhường lượt): yêu cầu pending còn phần chưa xoá, hoặc yêu cầu unconfirmed cần xác nhận lại (kèm các id sẽ kiểm lượt này).</summary>
    private sealed record ViecXoaSp(YeuCauXoaSp? Xoa, YeuCauXacNhanLaiXoaSp? XacNhanLai, IReadOnlyList<long> IdKiem);

    private Task NghiNgauNhienXoaAsync(CancellationToken ct)
        => NghiXoaSp(TimeSpan.FromMilliseconds(RngGhe.Next((int)NghiXoaToiThieu.TotalMilliseconds, (int)NghiXoaToiDa.TotalMilliseconds + 1)), ct);

    private void DatPhanhXoa(string lyDo)
    {
        if (string.IsNullOrWhiteSpace(_xoaShop)) { return; }
        _phanhXoa[_xoaShop] = LuotNghiSauPhanhXoa;
        L($"Xoá SP: {lyDo} — phanh: bỏ bước xoá {LuotNghiSauPhanhXoa} lượt ghé kế của shop này.");
    }

    /// <summary>QUYẾT ĐỊNH (không đụng Shopee) lượt ghé này có việc xoá không — gọi TRƯỚC <see cref="DongBoSanPhamAsync"/>: có việc ⇒ đồng bộ SP nhường lượt (mỗi lượt ghé chỉ một loại tải nặng).
    /// Có việc khi: (a) yêu cầu <c>pending</c> còn SP chưa xoá, hoặc (b) yêu cầu <c>unconfirmed</c> còn id phải xác nhận lại VÀ chưa bị cách quãng chặn (xác nhận lại luôn gửi ít nhất một request Shopee). Shop đang phanh ⇒ không có việc
    /// (và trừ một lượt phanh). Báo Hub "vừa ghé shop" ở đây. Không ném (trừ huỷ của người dùng).</summary>
    private async Task<ViecXoaSp?> TimViecXoaSpAsync(string shopLogin, CancellationToken ct)
    {
        var hub = _xoaSpHub;
        if (hub is null || string.IsNullOrWhiteSpace(shopLogin)) { return null; }
        if (_ch.CaptchaSeen) { return null; }
        if (!_thanShopChayTron)
        {
            L("Xoá SP: bỏ qua — thân flow shop chưa chạy trọn (captcha / lỗi địa chỉ).");
            return null;
        }

        try { hub.BaoGheShop(shopLogin); } catch (Exception ex) { L("Xoá SP: báo ghé shop lỗi — " + ex.Message); }
        try
        {
            if (_phanhXoa.TryGetValue(shopLogin, out var con) && con > 0)
            {
                _phanhXoa[shopLogin] = con - 1;
                L($"Xoá SP: bỏ qua lượt ghé này — đang phanh sau 429 / chặn (còn {con - 1} lượt nghỉ nữa).");
                return null;
            }

            var tim = await ChayCoHanAsync(c => hub.TimYeuCauAsync(shopLogin, c), HanChoHoiApp, ct, "tìm yêu cầu xoá SP").ConfigureAwait(false);
            if (tim.Xong && tim.KetQua is { SoDaGo: > 0 } yc) { return new ViecXoaSp(yc, null, []); }

            var timXn = await ChayCoHanAsync(c => hub.TimYeuCauChuaXacNhanAsync(shopLogin, c), HanChoHoiApp, ct, "tìm yêu cầu xoá chưa xác nhận").ConfigureAwait(false);
            if (timXn.Xong && timXn.KetQua is { } xn && xn.IdDaGui.Count > 0)
            {
                var ids = ChonIdXacNhanLai(xn);
                if (ids.Count > 0) { return new ViecXoaSp(null, xn, ids); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            L("Xoá SP: tìm việc xoá lỗi — " + ex.Message + " — bỏ qua bước này.");
        }

        return null;
    }

    /// <summary>Các id sẽ kiểm ở lần xác nhận lại này: chưa kiểm lần nào, tối đa <see cref="TranIdXacNhanLaiMoiLuot"/>; rỗng nếu cùng yêu cầu vừa được thử trong <see cref="GianCachXacNhanLai"/> hoặc đã kiểm hết.</summary>
    private List<long> ChonIdXacNhanLai(YeuCauXacNhanLaiXoaSp xn)
    {
        if (_xacNhanLai.TryGetValue(xn.YeuCau.RequestId, out var so) && DongHoGhe() - so.LanCuoi < GianCachXacNhanLai) { return []; }
        so ??= new SoXacNhanLai();
        return xn.IdDaGui.Distinct().Where(i => !so.DaKiem.Contains(i)).Take(TranIdXacNhanLaiMoiLuot).ToList();
    }

    private async Task XoaSpTheoYeuCauAsync(string shopLogin, ViecXoaSp viec, CancellationToken ct)
    {
        var hub = _xoaSpHub;
        if (hub is null) { return; }
        _xoaDung = false;
        _xoaShop = shopLogin;
        var t0 = DongHoGhe();
        var captchaTruocBuoc = _ch.CaptchaSeen;
        string? tokenCuoi = null;
        try
        {
            using var han = CancellationTokenSource.CreateLinkedTokenSource(ct);
            han.CancelAfter(HanCungXoaSp);
            try
            {
                if (viec.XacNhanLai is { } xn) { await XacNhanLaiXoaSpAsync(hub, xn, viec.IdKiem, han.Token, ct, t => tokenCuoi = t).ConfigureAwait(false); }
                else if (viec.Xoa is { } yc) { await ChayXoaSpAsync(hub, yc, han.Token, ct, t => tokenCuoi = t).ConfigureAwait(false); }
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
            ThoiGianGheSpCuoi += DongHoGhe() - t0;   // thời gian xoá trừ vào quãng nghỉ giữa hai shop như đồng bộ SP (nhịp vòng không dài thêm)
            _ch.DongProductSync();
            _ch.CaptchaSeen = captchaTruocBuoc;
        }
    }

    /// <summary>Xác nhận lại yêu cầu <c>unconfirmed</c> (lần xoá trước đã gửi lệnh mà chưa kết luận): KHÔNG đọc danh sách, chỉ kiểm TỪNG SP (<paramref name="idKiem"/> ≤ <see cref="TranIdXacNhanLaiMoiLuot"/>): id chỉ coi là đã xoá khi
    /// <c>get_product_info</c> báo <c>ton=false</c> ở CẢ live lẫn bản nháp (<c>ton=true</c> / không biết ⇒ chưa kết luận — Shopee có thể vẫn trả product_info cho SP đã xoá). Chỉ khi MỌI id của yêu cầu đã kết luận "đã xoá" mới báo Hub
    /// (verified); còn lại yêu cầu vẫn unconfirmed. Mỗi id kiểm tối đa một lần cho mỗi yêu cầu (theo phiên). Ghi nhật ký trạng thái product_info để học giá trị "đã xoá". Không ném (trừ huỷ / hạn cứng).</summary>
    private async Task XacNhanLaiXoaSpAsync(IXoaSpTheoYeuCauHub hub, YeuCauXacNhanLaiXoaSp xn, IReadOnlyList<long> idKiem, CancellationToken han, CancellationToken ct, Action<string> datToken)
    {
        var yc = xn.YeuCau;
        if (!_xacNhanLai.TryGetValue(yc.RequestId, out var so)) { _xacNhanLai[yc.RequestId] = so = new SoXacNhanLai(); }
        so.LanCuoi = DongHoGhe();
        var tatCa = xn.IdDaGui.Distinct().ToList();
        L($"Xoá SP: yêu cầu #{yc.RequestId} đang chờ xác nhận ({tatCa.Count} SP đã gửi lệnh xoá) — kiểm {idKiem.Count} SP (không đọc danh sách).");

        var kqShop = await DocShopInfoAsync(han, datToken).ConfigureAwait(false);
        if (!kqShop.Ok)
        {
            L($"Xoá SP: không đọc được shop_info ({DongBoSanPham.MoTaLoi(kqShop.Loai)}) — không xác nhận lại.");
            if (DongBoSanPham.LaLoiTatVongNgay(kqShop.Loai)) { DatPhanhXoa("shop_info bị chặn / 429"); }
            return;
        }

        if (kqShop.ShopId != yc.SellerShopId)
        {
            L($"Xoá SP: shop đang mở (id {kqShop.ShopId}) KHÁC shop của yêu cầu (id {yc.SellerShopId}) — không xác nhận lại.");
            return;
        }

        var dau = true;
        foreach (var id in idKiem)
        {
            if (!dau) { await NghiNgauNhienXoaAsync(han).ConfigureAwait(false); }
            dau = false;
            var live = await KiemMotSpAsync(id, false, han, datToken, "xác nhận lại").ConfigureAwait(false);
            if (!live.Ok) { return; }
            so.DaKiem.Add(id);
            if (live.Ton != false) { continue; }   // ton=true / không biết ⇒ chưa kết luận
            await NghiNgauNhienXoaAsync(han).ConfigureAwait(false);
            var nhap = await KiemMotSpAsync(id, true, han, datToken, "xác nhận lại").ConfigureAwait(false);
            if (!nhap.Ok) { return; }
            if (nhap.Ton == false) { so.DaXoa.Add(id); }
        }

        if (tatCa.All(so.DaXoa.Contains))
        {
            var bao = new KetQuaBaoXoaSp(tatCa, [], tatCa, true, false, $"check đơn xác nhận lại: đã xoá {tatCa.Count}/{tatCa.Count} (kiểm từng SP, ton=false ở live và bản nháp)");
            await BaoXoaAsync(hub, yc, bao, ct).ConfigureAwait(false);
            return;
        }

        L($"Xoá SP: yêu cầu #{yc.RequestId} CHƯA kết luận hết ({so.DaXoa.Count}/{tatCa.Count} SP đã xác nhận xoá, {so.DaKiem.Count} SP đã kiểm) — giữ nguyên chờ xác nhận.");
    }

    private async Task ChayXoaSpAsync(IXoaSpTheoYeuCauHub hub, YeuCauXoaSp yc, CancellationToken han, CancellationToken ct, Action<string> datToken)
    {
        // 1) Đúng shop? shop_id Shopee đọc được PHẢI bằng shop_id của yêu cầu (seller shop id = shop_id Shopee).
        var kqShop = await DocShopInfoAsync(han, datToken).ConfigureAwait(false);
        if (!kqShop.Ok)
        {
            L($"Xoá SP: không đọc được shop_info ({DongBoSanPham.MoTaLoi(kqShop.Loai)}) — không xoá.");
            if (DongBoSanPham.LaLoiTatVongNgay(kqShop.Loai)) { DatPhanhXoa("shop_info bị chặn / 429"); }
            return;
        }

        if (kqShop.ShopId != yc.SellerShopId)
        {
            L($"Xoá SP: shop đang mở (id {kqShop.ShopId}) KHÁC shop của yêu cầu (id {yc.SellerShopId}) — không xoá.");
            return;
        }

        // 2) Phần CÒN LẠI đủ điều kiện (Hub lọc lại; SP đã có kết quả ở các lượt trước không trả lại) — KHÔNG BAO GIỜ nhiều hơn số người dùng đã gõ.
        var hoi = await ChayCoHanAsync(c => hub.LayDanhSachXoaAsync(yc, c), HanChoHoiApp, ct, "lấy danh sách SP cần xoá").ConfigureAwait(false);
        if (!hoi.Xong || hoi.KetQua is not { Count: > 0 } ds) { return; }
        var duDieuKien = ds.Distinct().ToList();
        if (!XoaSpTheoYeuCau.DuocXoaTuDong(yc.SoDaGo, duDieuKien.Count))
        {
            L($"Xoá SP: yêu cầu #{yc.RequestId} còn {duDieuKien.Count} SP đủ điều kiện nhưng người dùng chỉ gõ xác nhận {yc.SoDaGo} — KHÔNG xoá tự động (xoá bằng extension).");
            return;
        }

        // 3) Giữ chỗ (extension seller-sync không được xoá song song). Luôn NHẢ khi hết lượt ghé (còn phần chưa xoá thì lượt sau / extension giữ được; Hub đã chốt thì nhả không làm gì).
        var giu = await ChayCoHanAsync(c => hub.GiuChoAsync(yc, c), HanChoHoiApp, ct, "giữ chỗ yêu cầu xoá").ConfigureAwait(false);
        if (!giu.Xong || !giu.KetQua) { L($"Xoá SP: không giữ chỗ được yêu cầu #{yc.RequestId} (bên khác đang xử lý / không còn chờ) — không xoá."); return; }

        try
        {
            await XoaTheoPhanAsync(hub, yc, duDieuKien, han, ct, datToken).ConfigureAwait(false);
        }
        finally
        {
            var nha = await ChayCoHanAsync(c => hub.NhaChoAsync(yc, c), HanChoHoiApp, CancellationToken.None, "nhả giữ chỗ yêu cầu xoá").ConfigureAwait(false);
            L(nha.Xong && nha.KetQua ? $"Xoá SP: đã nhả giữ chỗ yêu cầu #{yc.RequestId}." : $"Xoá SP: không nhả được giữ chỗ yêu cầu #{yc.RequestId} (đã chốt / tự hết hạn sau vài chục phút).");
        }
    }

    private async Task XoaTheoPhanAsync(IXoaSpTheoYeuCauHub hub, YeuCauXoaSp yc, List<long> duDieuKien, CancellationToken han, CancellationToken ct, Action<string> datToken)
    {
        var t0 = DongHoGhe();
        var canXoa = duDieuKien;

        // 4) Yêu cầu ít SP (≤ TranSpKiemTungSpTruocXoa): kiểm từng SP, CHỈ để bỏ SP không còn đang bán (ton=false) / không biết (null) — báo "chưa xoá", không gửi lệnh xoá cho chúng.
        if (duDieuKien.Count <= TranSpKiemTungSpTruocXoa)
        {
            canXoa = [];
            var khongXoa = new List<long>();
            var dau = true;
            foreach (var id in duDieuKien)
            {
                if (!dau) { await NghiNgauNhienXoaAsync(han).ConfigureAwait(false); }
                dau = false;
                var k = await KiemMotSpAsync(id, false, han, datToken, "trước xoá").ConfigureAwait(false);
                if (!k.Ok) { L("Xoá SP: kiểm SP lỗi — dừng, không xoá gì."); return; }
                if (k.Ton == true) { canXoa.Add(id); } else { khongXoa.Add(id); }   // false = không còn đang bán; null = không biết ⇒ KHÔNG đụng tới
            }

            L($"Xoá SP: yêu cầu #{yc.RequestId} — {duDieuKien.Count} SP đủ điều kiện, {canXoa.Count} đang bán, {khongXoa.Count} không còn đang bán / chưa rõ.");
            if (khongXoa.Count > 0 && !await BaoTienDoAsync(hub, yc, new TienDoXoaSp([], khongXoa, []), ct).ConfigureAwait(false)) { return; }
        }

        if (canXoa.Count == 0) { return; }

        // 5) QUOTA mỗi lượt ghé; từng lô (≤ 20): hỏi Hub lại + gia hạn giữ chỗ → xoá → BÁO HUB NGAY → nghỉ. Hết quota / ngân sách thì dừng, phần còn lại để lượt ghé sau.
        var phanNay = canXoa.Take(TranSpXoaMoiLuotGhe).ToList();
        if (canXoa.Count > phanNay.Count) { L($"Xoá SP: quota {TranSpXoaMoiLuotGhe} SP mỗi lượt ghé — {canXoa.Count - phanNay.Count} SP còn lại để lượt ghé sau."); }
        var lo = XoaSpTheoYeuCau.ChiaLo(phanNay);
        int daXoa = 0, chuaXoa = 0, khongRo = 0, soLoDaGui = 0;
        string? dungVi = null;
        for (var i = 0; i < lo.Count; i++)
        {
            han.ThrowIfCancellationRequested();
            if (i > 0)
            {
                await NghiNgauNhienXoaAsync(han).ConfigureAwait(false);
                if (DongHoGhe() - t0 >= NganSachXoa) { dungVi = $"hết ngân sách thời gian {NganSachXoa.TotalMinutes:0.##} phút của lượt ghé"; break; }
            }

            var van = await ChayCoHanAsync(async c => await hub.VanDuocXoaAsync(yc, c).ConfigureAwait(false) && await hub.GiuChoAsync(yc, c).ConfigureAwait(false), HanChoHoiApp, ct, "hỏi Hub trước lô xoá").ConfigureAwait(false);
            if (!van.Xong || !van.KetQua) { dungVi = $"Hub không còn cho xoá trước lô {i + 1} (đã huỷ / bên khác giữ / không hỏi được)"; break; }

            XoaSpTheoYeuCau.GoiXoa goi;
            try { goi = await GuiMotLoXoaAsync(lo[i], han, datToken).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                // Huỷ / hạn cứng giữa lúc gửi: lệnh CÓ THỂ đã tới Shopee ⇒ báo Hub "không rõ" (best-effort, không phụ thuộc ct đã huỷ) để lô không bị gửi lại mù.
                await ChayCoHanAsync(c => hub.BaoTienDoAsync(yc, new TienDoXoaSp([], [], lo[i]), c), HanChoHoiApp, CancellationToken.None, "báo Hub lô đang bay").ConfigureAwait(false);
                throw;
            }

            if (goi.KetCuc == KetCucLoXoa.ChuaGui) { dungVi = $"lô {i + 1} chưa gửi được: {goi.LyDo}"; break; }
            soLoDaGui++;
            if (goi.LaChanTanSuat)
            {
                // 429 / 403: lô này CHƯA xoá nhưng sẽ thử lại ⇒ KHÔNG báo gì (Hub giữ chưa có kết quả), dừng ngay và phanh.
                dungVi = $"lô {i + 1}: Shopee giới hạn / chặn ({goi.LyDo})";
                _xoaDung = true;
                DatPhanhXoa("lệnh xoá bị Shopee giới hạn / chặn");
                break;
            }

            var captcha = _ch.CaptchaSeen;   // trang xác minh hiện ra giữa lúc xoá: lô CÓ THỂ đã xoá ⇒ báo "không rõ", rồi dừng và phanh
            var td = captcha ? new TienDoXoaSp([], [], lo[i]) : PhanLoaiLo(lo[i], goi);
            daXoa += td.DaXoa.Count; chuaXoa += td.ChuaXoa.Count; khongRo += td.DaGui.Count;
            if (!await BaoTienDoAsync(hub, yc, td, ct).ConfigureAwait(false)) { dungVi = $"không báo được Hub tiến độ lô {i + 1}"; break; }
            if (captcha) { dungVi = $"lô {i + 1}: trang xác minh / captcha"; _xoaDung = true; DatPhanhXoa("captcha giữa lúc xoá"); break; }
            if (goi.KetCuc is KetCucLoXoa.TuChoi or KetCucLoXoa.KhongRo) { dungVi = $"lô {i + 1}: {(goi.KetCuc == KetCucLoXoa.TuChoi ? "Shopee từ chối" : "không rõ kết quả")} ({goi.LyDo})"; break; }
        }

        L($"Xoá SP: yêu cầu #{yc.RequestId} — lượt ghé này gửi {soLoDaGui} lô: đã xoá {daXoa}, chưa xoá {chuaXoa}, không rõ {khongRo}" + (dungVi is null ? "." : "; dừng: " + dungVi + "."));
    }

    /// <summary>Chia kết cục của MỘT lô thành tiến độ báo Hub: ok ⇒ đã xoá cả lô; lỗi theo id đọc được ⇒ id lỗi chưa xoá, còn lại đã xoá; Shopee từ chối rõ ⇒ chưa xoá cả lô; không rõ (kể cả lỗi theo id không phân biệt được) ⇒ attempted cả lô.</summary>
    internal static TienDoXoaSp PhanLoaiLo(IReadOnlyList<long> lo, XoaSpTheoYeuCau.GoiXoa goi)
    {
        switch (goi.KetCuc)
        {
            case KetCucLoXoa.Ok:
                return new TienDoXoaSp(lo, [], []);
            case KetCucLoXoa.MotPhan when goi.IdLoi is { Count: > 0 } loi && loi.All(lo.Contains):
                return new TienDoXoaSp(lo.Where(i => !loi.Contains(i)).ToList(), loi, []);
            case KetCucLoXoa.TuChoi:
                return new TienDoXoaSp([], lo, []);
            default:
                return new TienDoXoaSp([], [], lo);
        }
    }

    /// <summary>Báo Hub tiến độ một lô (thử hai lần). false = không báo được (dừng bước: kết quả đã xoá chưa ghi nhận thì Hub còn coi là chưa xoá và lượt sau sẽ gửi lại — Shopee từ chối id đã mất thì ghi "chưa xoá", vô hại).</summary>
    private async Task<bool> BaoTienDoAsync(IXoaSpTheoYeuCauHub hub, YeuCauXoaSp yc, TienDoXoaSp td, CancellationToken ct)
    {
        for (var lan = 0; lan < 2; lan++)
        {
            var r = await ChayCoHanAsync(c => hub.BaoTienDoAsync(yc, td, c), HanChoGoiApp, ct, "báo tiến độ xoá SP").ConfigureAwait(false);
            if (r.Xong && r.KetQua)
            {
                L($"Xoá SP: đã báo Hub tiến độ yêu cầu #{yc.RequestId} (xoá {td.DaXoa.Count}, chưa xoá {td.ChuaXoa.Count}, không rõ {td.DaGui.Count}).");
                return true;
            }
        }

        L($"Xoá SP: BÁO TIẾN ĐỘ THẤT BẠI cho yêu cầu #{yc.RequestId} (xoá {td.DaXoa.Count}, chưa xoá {td.ChuaXoa.Count}, không rõ {td.DaGui.Count}) — dừng bước.");
        return false;
    }

    private async Task BaoXoaAsync(IXoaSpTheoYeuCauHub hub, YeuCauXoaSp yc, KetQuaBaoXoaSp bao, CancellationToken ct)
    {
        var r = await ChayCoHanAsync(c => hub.BaoKetQuaAsync(yc, bao, c), HanChoGoiApp, ct, "báo kết quả xoá SP").ConfigureAwait(false);
        L(r.Xong && r.KetQua
            ? $"Xoá SP: đã báo Hub yêu cầu #{yc.RequestId} ({(bao.DaXacNhan ? $"xoá {bao.DaXoa.Count}, chưa xoá {bao.ChuaXoa.Count}" : "CHƯA xác nhận")})."
            : $"Xoá SP: BÁO HUB THẤT BẠI cho yêu cầu #{yc.RequestId} — kết quả: xoá {bao.DaXoa.Count}, đã gửi {bao.DaGui.Count}, xác nhận={bao.DaXacNhan}.");
    }

    /// <summary>Gửi MỘT lô xuống extension (<c>deleteLiveItems</c>) và chờ gói <c>productDelete</c> đúng token. Lỗi chặng (hết giờ / cầu nối rớt) ⇒ <see cref="KetCucLoXoa.KhongRo"/> (đã có thể gửi). Huỷ / hạn cứng thì ném.</summary>
    private async Task<XoaSpTheoYeuCau.GoiXoa> GuiMotLoXoaAsync(IReadOnlyList<long> ids, CancellationToken han, Action<string> datToken)
    {
        var token = Guid.NewGuid().ToString("N");
        datToken(token);
        try
        {
            var tcs = _ch.ArmProductDelete(token);
            await _ch.SendAsync(new { action = "deleteLiveItems", token, ids }).ConfigureAwait(false);
            var json = await _ch.AwaitAsync(tcs, HanChoXoaSp, han).ConfigureAwait(false);
            if (json is null && _ch.CaptchaSeen) { return new XoaSpTheoYeuCau.GoiXoa(KetCucLoXoa.KhongRo, "trang xác minh/captcha hiện ra giữa lúc xoá"); }
            return XoaSpTheoYeuCau.PhanTichGoiXoa(json);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            L("Xoá SP: lỗi chặng gửi lô — " + ex.Message);
            await HuyDongBoSpBestEffortAsync(token).ConfigureAwait(false);
            return new XoaSpTheoYeuCau.GoiXoa(KetCucLoXoa.KhongRo, ex.Message);
        }
    }

    /// <summary>MỘT việc kiểm tới extension, có phanh: lỗi bất kỳ (429, chặn, đăng nhập, captcha, hết giờ…) ⇒ đặt <see cref="_xoaDung"/> (từ đó MỌI việc kế tiếp trả lỗi NGAY, không gửi gì tới Shopee) và, với lỗi chặn / 429, đặt phanh của shop.</summary>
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
            L($"Xoá SP: {DongBoSanPham.MoTaLoi(kq.Loai)} khi kiểm Shopee ({kq.LoiChu}) — dừng bước, không gửi thêm request nào.");
            if (DongBoSanPham.LaLoiTatVongNgay(kq.Loai) || _ch.CaptchaSeen) { DatPhanhXoa("kiểm SP bị chặn / 429"); }
        }

        return kq;
    }

    /// <summary>Kiểm MỘT SP (<c>checkProduct</c>): Ok=false ⇒ lỗi (đã dừng bước); Ton true = còn, false = không còn, null = không biết (KHÔNG BAO GIỜ coi là đã xoá). GHI NHẬT KÝ mọi lần kiểm (ton / code / trạng thái product_info)
    /// — để học giá trị trạng thái "đã xoá" của Shopee (get_product_info có thể vẫn trả product_info cho SP đã xoá). <paramref name="boiCanh"/> = "trước xoá" / "xác nhận lại".</summary>
    private async Task<(bool Ok, bool? Ton)> KiemMotSpAsync(long itemId, bool laDraft, CancellationToken han, Action<string> datToken, string boiCanh)
    {
        var kq = await GuiViecXoaAsync(new ViecKiemSp(itemId, laDraft, false), han, datToken).ConfigureAwait(false);
        if (kq.Kiem is { Ok: true } k)
        {
            L($"Xoá SP: kiểm {itemId}{(laDraft ? " (nháp)" : "")} {boiCanh} → ton={(k.Ton is { } t ? (t ? "true" : "false") : "null")}, code={(k.Code is { } c ? c.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null")}, trạng thái {k.TrangThai ?? "(không có)"}");
            return (true, k.Ton);
        }

        return (false, null);
    }
}
