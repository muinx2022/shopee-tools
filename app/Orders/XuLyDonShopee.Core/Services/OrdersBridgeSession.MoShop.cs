using System.Text.Json;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Core.Services;

/// <summary>Kết quả phần việc "mở đúng một shop" của <see cref="OrdersBridgeSession.MoShopAsync"/>: <see cref="Code"/> ∈ <see cref="MoShopMa"/> + câu nói người dùng đọc.</summary>
/// <param name="CuaSoConMo">Sau lượt này còn cửa sổ Brave SỐNG để lại cho người dùng không (X7: câu nói "cửa sổ để ở…" / "check đơn còn dừng tới khi đóng cửa sổ" chỉ đúng khi còn). Mặc định <c>true</c>.</param>
public sealed record KetQuaMoShop(string Code, string Message, bool CuaSoConMo = true, long? DiscoveredShopId = null, string? DiscoveredShopName = null);

// Phần "MỞ SHOP" (Product Man nhờ app check đơn mở một shop Shopee cụ thể bằng hồ sơ Brave của app) — plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md §4 (S3/S4).
// Khung (mượn hồ sơ, khoá xuyên máy, đóng cửa sổ cũ, để cửa sổ lại cho người dùng) là của `AccountsViewModel.ChayLatCatAsync`; file này chỉ là THÂN lệnh.
public sealed partial class OrdersBridgeSession
{
    /// <summary>Mốc đầu câu lỗi "đăng nhập subaccount chưa xong" — MỘT nguồn cho chỗ sinh lỗi (<c>LoginAndReachPickerAsync</c>) và bộ phân loại <see cref="PhanLoaiLoiMoDanhSach"/>.</summary>
    internal const string TienToLoiSubChuaDangNhap = "Đăng nhập subaccount chưa xong";

    /// <summary>Mốc đầu câu lỗi "chưa đăng nhập banhang trong 15 phút" (kiểu vào thẳng) — cùng lý do với <see cref="TienToLoiSubChuaDangNhap"/>.</summary>
    internal const string TienToLoiVaoThangChuaDangNhap = "Chưa đăng nhập banhang.shopee.vn xong";

    /// <summary>Hạn chờ cầu nối sống lại cho các lệnh GỬI của S3 (đọc shop_info, tô sáng). Cầu nối đã chết = người dùng đóng cửa sổ: báo ngay, đừng đợi 90 giây.</summary>
    internal static readonly TimeSpan HanNoiLaiMoShop = TimeSpan.FromSeconds(10);

    /// <summary>Mốc trong câu `wrong-shop` của tài khoản phụ khi KHÔNG đóng được tab shop sai — VM nhận ra nó (cửa sổ còn đứng trong shop sai) để nhắc check đơn còn dừng.</summary>
    public const string MocKhongDongDuocTab = "KHÔNG đóng được tab shop";

    /// <summary>Tuỳ chọn xác minh shop (X6) của phiên này — test rút ngắn; production dùng <see cref="TuyChonXacMinhShop.MacDinh"/>.</summary>
    internal TuyChonXacMinhShop TuyChonXacMinh { get; set; } = TuyChonXacMinhShop.MacDinh;

    private Action<string>? _tienDoMoShop;

    /// <summary>Còn cửa sổ trình duyệt SỐNG của phiên này không (X7). Đọc lỗi → coi như không còn.</summary>
    private bool ConCuaSoSong()
    {
        try { return Process is { HasExited: false }; }
        catch { return false; }
    }

    /// <summary>Gửi một câu tiến độ cho lượt "Mở shop" đang chạy (nếu có). Không bao giờ ném.</summary>
    private void TienDoMoShop(string m)
    {
        try { _tienDoMoShop?.Invoke(m); } catch { /* tiến độ là phụ — client đứt không được làm hỏng lượt mở */ }
    }

    /// <summary>
    /// Hàm log cho vòng chờ đăng nhập tay: <see cref="_log"/> y như cũ; khi có lượt "Mở shop" thì chuyển thêm cho nó (các câu của hàm đó chỉ nói
    /// "chờ extension nối / đang chờ bạn đăng nhập / captcha" — không chứa URL hay dữ liệu nhạy cảm). Không có lượt "Mở shop" → trả thẳng <see cref="_log"/>.
    /// </summary>
    private Action<string>? LogCoTienDoMoShop()
    {
        var tienDo = _tienDoMoShop;
        if (tienDo is null) { return _log; }
        return m =>
        {
            _log?.Invoke(m);
            TienDoMoShop(m);
        };
    }

    /// <summary>
    /// PURE — phân loại câu lỗi của <see cref="MoDenDanhSachShopAsync"/> (khi nó trả <c>Error</c>) thành code của hợp đồng:
    /// shop đang đăng nhập khác shop đã lưu → <c>wrong-shop</c>; chưa đăng nhập xong (cả hai kiểu) → <c>need-login</c>; còn lại → <c>error</c>.
    /// </summary>
    internal static string PhanLoaiLoiMoDanhSach(string? loi)
    {
        if (string.IsNullOrEmpty(loi)) { return MoShopMa.Error; }
        if (loi.Contains(VaoThangBanHang.HuongDanGoKhacShop, StringComparison.Ordinal)) { return MoShopMa.WrongShop; }
        if (loi.StartsWith(TienToLoiSubChuaDangNhap, StringComparison.Ordinal)
            || loi.StartsWith(TienToLoiVaoThangChuaDangNhap, StringComparison.Ordinal))
        {
            return MoShopMa.NeedLogin;
        }
        return MoShopMa.Error;
    }

    /// <summary>"Mở shop để xoá": bật thì SAU KHI mở đúng shop (<c>ok</c> / <c>opened-unverified</c>) phiên chuyển tab shop sang danh sách SP đang bán kèm cờ <c>#shopee-tools=xoa-sp</c> (lệnh <c>openProductList</c>) để extension Product Man mở sẵn bảng xoá. Mặc định tắt.</summary>
    public bool MoTrangXoaSp { get; set; }

    /// <summary>Thời gian chờ extension chuyển trang xong rồi mới trả kết quả (trước khi khung nhả / dọn).</summary>
    internal TimeSpan ChoSauMoTrangXoa { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// <b>Mở đúng shop Shopee <paramref name="sellerShopId"/></b> bằng cửa sổ Brave của phiên này rồi ĐỂ CỬA SỔ LẠI (caller giữ <see cref="Process"/> + <c>Dispose</c> kênh
    /// như "Mở list shop"). Đi ĐÚNG <see cref="MoDenDanhSachShopAsync"/> (cùng thứ tự: sạch trước, Playwright chỉ khi cần; nạp Product Man) rồi:
    /// <list type="bullet">
    /// <item><b>vào thẳng (S4)</b>: shop đọc được từ shop_info phải có <c>shop_id</c> = <paramref name="sellerShopId"/>, khác → <c>wrong-shop</c>;</item>
    /// <item><b>qua tài khoản phụ (S3)</b>: <see cref="MoShopSauPickerAsync"/>.</item>
    /// </list>
    /// <para>MỌI lối ra mà cửa sổ ở lại cho người dùng đều NHẢ <c>chrome.debugger</c> (cả tab picker lẫn tab shop). HUỶ (người dùng bấm Dừng) thì ném
    /// <see cref="OperationCanceledException"/> — khung đóng cửa sổ.</para>
    /// <para>Không ném gì khác: mọi hỏng hóc thành <see cref="KetQuaMoShop"/> code <c>error</c>.</para>
    /// </summary>
    /// <param name="nhanTrenPicker">Nhãn shop (<c>account_shops.shop_login</c> khớp ở S1) — đường lui khi dòng picker không mang <c>rowKey</c> = shop_id.</param>
    /// <param name="tienDo">Nhận các câu tiến độ (client Product Man hiện dưới nút). Gọi từ mọi luồng.</param>
    public async Task<KetQuaMoShop> MoShopAsync(
        OrdersLoginParams login, long sellerShopId, string? nhanTrenPicker, Action<string>? tienDo, CancellationToken ct = default)
    {
        var kq = await MoShopCoreAsync(login, sellerShopId, nhanTrenPicker, tienDo, ct).ConfigureAwait(false);
        if (!MoTrangXoaSp || kq.Code is not (MoShopMa.Ok or MoShopMa.OpenedUnverified)) { return kq; }
        return await ChuyenSangDanhSachSpAsync(kq, ct).ConfigureAwait(false);
    }

    /// <summary>Gửi <c>openProductList</c> (extension tự dùng URL cố định) rồi chờ vài giây; không ném (lỗi ⇒ giữ kết quả cũ kèm câu báo). Huỷ thì ném.</summary>
    internal async Task<KetQuaMoShop> ChuyenSangDanhSachSpAsync(KetQuaMoShop kq, CancellationToken ct)
    {
        try
        {
            TienDoMoShop("Đang chuyển cửa sổ sang danh sách SP đang bán để xoá...");
            await _channel.SendAsync(new { action = "openProductList" }).ConfigureAwait(false);
            await Task.Delay(ChoSauMoTrangXoa, ct).ConfigureAwait(false);
            return kq with { Message = kq.Message + " Đã chuyển cửa sổ sang danh sách SP đang bán — bảng xoá SP của extension sẽ hiện sẵn (kiểm tra tóm tắt rồi bấm \"Xác nhận\" để xoá các SP đã chọn)." };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            L("Mở shop để xoá: không chuyển được sang danh sách SP: " + ex.Message);
            return kq with { Message = kq.Message + " (Không tự chuyển được sang danh sách SP đang bán — tự mở \"Sản phẩm\" trong Seller Centre rồi dùng extension.)" };
        }
    }

    private async Task<KetQuaMoShop> MoShopCoreAsync(
        OrdersLoginParams login, long sellerShopId, string? nhanTrenPicker, Action<string>? tienDo, CancellationToken ct)
    {
        _tienDoMoShop = tienDo;
        try
        {
            TienDoMoShop("Đang mở Brave bằng hồ sơ của tài khoản và vào Seller Centre...");
            var kq = await MoDenDanhSachShopAsync(login, napProductMan: true, ct).ConfigureAwait(false);
            var vaoThang = login.KieuDangNhap == KieuDangNhap.VaoThang;

            // X7: câu nói về "cửa sổ để nguyên" chỉ đúng khi còn tiến trình SỐNG (nhánh Playwright đóng Brave, hoặc Brave chết) — đo lúc dựng câu, và ghi vào kết quả.
            var con = ConCuaSoSong();

            if (kq.Captcha)
            {
                return Chot(new KetQuaMoShop(MoShopMa.Captcha, CauCaptcha(con)));
            }

            if (kq.Error is not null)
            {
                var ma = PhanLoaiLoiMoDanhSach(kq.Error);
                return Chot(ma switch
                {
                    MoShopMa.WrongShop => new KetQuaMoShop(ma,
                        (con ? "Cửa sổ đang đăng nhập shop KHÁC shop yêu cầu (" : "Đăng nhập shop KHÁC shop yêu cầu (") + kq.Error + ")"
                        + (con ? " — đừng thao tác trong cửa sổ đó." : ".")),
                    MoShopMa.NeedLogin => new KetQuaMoShop(ma, kq.Error + (con
                        ? " Cửa sổ Brave để nguyên: đăng nhập xong thì bấm Mở shop lại."
                        : " Bấm Mở shop lại để thử tiếp.")),
                    _ => new KetQuaMoShop(ma, kq.Error),
                });
            }

            if (vaoThang)
            {
                return Chot(DoiChieuShopVaoThang(kq.Shops, sellerShopId, con));
            }

            var shopLabel = sellerShopId > 0 ? sellerShopId.ToString(System.Globalization.CultureInfo.InvariantCulture) : (nhanTrenPicker ?? "(chưa rõ)");
            TienDoMoShop($"Đã vào trang chọn shop ({kq.Shops.Count} shop) — đang tìm shop {shopLabel}...");
            return Chot(await MoShopSauPickerAsync(
                _channel, c => _flow.DongTabShopAsync(c), kq.Shops, sellerShopId, nhanTrenPicker, _log, tienDo, ct,
                tuyChonXacMinh: TuyChonXacMinh, conCuaSo: ConCuaSoSong).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            L("Mở shop lỗi: " + ex);
            return new KetQuaMoShop(MoShopMa.Error, "Lỗi khi mở shop: " + ex.Message);
        }
        finally
        {
            _tienDoMoShop = null;
        }
    }

    /// <summary>Gắn <see cref="KetQuaMoShop.CuaSoConMo"/> theo tiến trình LÚC chốt kết quả.</summary>
    private KetQuaMoShop Chot(KetQuaMoShop kq) => kq with { CuaSoConMo = ConCuaSoSong() };

    /// <summary>Câu captcha dùng chung (nhiều chỗ). Nói "cửa sổ để nguyên" chỉ khi còn cửa sổ.</summary>
    internal static string CauCaptcha(bool conCuaSo)
        => conCuaSo
            ? "Shopee hiện trang xác minh/captcha — cửa sổ Brave để nguyên, hãy xác minh trong đó rồi bấm Mở shop lại."
            : "Shopee hiện trang xác minh/captcha — hãy thử Mở shop lại sau.";

    /// <summary>
    /// PURE — S4: kiểu vào thẳng. <paramref name="shops"/> là danh sách ĐÚNG MỘT shop đọc từ shop_info (<c>ShopId</c> = shop_id thật). Đúng shop → <c>ok</c>;
    /// khác → <c>wrong-shop</c> (cửa sổ đang đứng trong shop sai — nói rõ để người dùng không thao tác); không đọc được → <c>opened-unverified</c>.
    /// </summary>
    internal static KetQuaMoShop DoiChieuShopVaoThang(IReadOnlyList<ShopListItem> shops, long sellerShopId, bool conCuaSo = true)
    {
        var dau = shops.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.ShopId));
        if (dau is null)
        {
            return new KetQuaMoShop(MoShopMa.OpenedUnverified,
                "Đã vào banhang.shopee.vn nhưng không đọc được shop_info để xác minh — hãy tự kiểm tra tên shop " + (conCuaSo ? "trong cửa sổ " : "") + "trước khi thao tác.");
        }

        var dauIdText = dau.ShopId.Trim();
        long? parsedDauId = long.TryParse(dauIdText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var did) && did > 0 ? did : null;

        if (sellerShopId <= 0)
        {
            return new KetQuaMoShop(MoShopMa.Ok, $"Đã mở shop \"{dau.ShopName}\" (id {dauIdText}).", true, parsedDauId, dau.ShopName);
        }

        var id = sellerShopId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!string.Equals(dauIdText, id, StringComparison.Ordinal))
        {
            return new KetQuaMoShop(MoShopMa.WrongShop,
                (conCuaSo ? "Cửa sổ" : "Trình duyệt") + $" đang đăng nhập shop \"{dau.ShopName}\" (id {dauIdText}), KHÁC shop yêu cầu (id {id}). Đừng thao tác trong đó — "
                + "đăng xuất rồi đăng nhập đúng shop, hoặc đóng cửa sổ.");
        }

        return new KetQuaMoShop(MoShopMa.Ok, $"Đã mở đúng shop \"{dau.ShopName}\" (id {id}).", true, parsedDauId, dau.ShopName);
    }

    /// <summary>PURE — chọn dòng picker của shop cần mở (S3): <c>ShopId</c> (rowKey) = shop_id yêu cầu (khi sellerShopId &gt; 0); không có thì theo NHÃN (login hoặc tên shop) — phải DUY NHẤT.</summary>
    internal static ShopListItem? TimDongPicker(IReadOnlyList<ShopListItem> shops, long sellerShopId, string? nhan)
    {
        if (sellerShopId > 0)
        {
            var id = sellerShopId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var theoId = shops.Where(s => string.Equals(s.ShopId?.Trim(), id, StringComparison.Ordinal)).ToList();
            if (theoId.Count == 1) { return theoId[0]; }
            if (theoId.Count > 1) { return null; } // hai dòng cùng rowKey: không đoán
        }

        var n = nhan?.Trim();
        if (string.IsNullOrEmpty(n)) { return null; }
        var theoNhan = shops.Where(s => string.Equals(NhanShop(s).Trim(), n, StringComparison.OrdinalIgnoreCase)).ToList();
        if (theoNhan.Count == 1) { return theoNhan[0]; }
        if (theoNhan.Count > 1) { return null; }
        var theoTen = shops.Where(s => string.Equals((s.ShopName ?? string.Empty).Trim(), n, StringComparison.OrdinalIgnoreCase)).ToList();
        return theoTen.Count == 1 ? theoTen[0] : null;
    }

    /// <summary>
    /// <b>S3 — sau khi đã tới picker (kiểu qua tài khoản phụ).</b> Tìm dòng → <c>openShopDetail</c> (đường cũ, trusted click) → đọc <c>shop_info</c> tab shop
    /// (<c>readSyncShop</c>) → đối chiếu shop_id:
    /// <list type="bullet">
    /// <item>khớp → <c>ok</c>; <b>khác → đóng tab shop (<paramref name="dongTabShop"/>) rồi <c>wrong-shop</c></b> (không để người dùng đứng trong shop sai); không đọc được → <c>opened-unverified</c>;</item>
    /// <item>mở không được (extension báo lỗi / hết giờ) → lệnh <c>highlightShopRow</c>: tô sáng dòng → <c>highlighted</c>; không tô được → <c>at-picker</c>;</item>
    /// <item>captcha ở bất kỳ bước nào → <c>captcha</c>, KHÔNG thử tiếp;</item>
    /// <item>không thấy dòng nào khớp → <c>at-picker</c> (không có gì để tô sáng).</item>
    /// </list>
    /// <b>Mọi lối ra (trừ huỷ) NHẢ <c>chrome.debugger</c></b> — tab shop vừa mở cũng bị gắn debugger, và <c>detachDebugger</c> phía extension nhả cả hai tab.
    /// <para><c>static</c> + nhận kênh: <c>BridgeTestRig</c> lái được trọn đường này bằng cầu nối thật trên cổng loopback, không phóng trình duyệt.</para>
    /// </summary>
    /// <param name="dongTabShop">Production: <c>ShopFlowRunner.DongTabShopAsync</c> (dùng lại, không viết đường đóng tab thứ hai).</param>
    /// <param name="hanDocShop">Hạn chờ gói <c>productShop</c> (mặc định <see cref="OrdersBridgeChannel.ChoChang.ProductShop"/>); chỉ test rút ngắn.</param>
    /// <param name="hanTo">Hạn chờ gói <c>shopHighlighted</c> (mặc định <see cref="OrdersBridgeChannel.ChoChang.HighlightShop"/>); chỉ test rút ngắn.</param>
    internal static async Task<KetQuaMoShop> MoShopSauPickerAsync(
        OrdersBridgeChannel channel,
        Func<CancellationToken, Task<KetQuaVePicker>> dongTabShop,
        IReadOnlyList<ShopListItem> shops, long sellerShopId, string? nhan,
        Action<string>? log, Action<string>? tienDo, CancellationToken ct,
        TimeSpan? hanDocShop = null, TimeSpan? hanTo = null,
        TuyChonXacMinhShop? tuyChonXacMinh = null, Func<bool>? conCuaSo = null)
    {
        void Tien(string m) { try { tienDo?.Invoke(m); } catch { /* phụ */ } }
        bool Con() { try { return conCuaSo?.Invoke() ?? true; } catch { return false; } }
        var xm = tuyChonXacMinh ?? TuyChonXacMinhShop.MacDinh;

        var dong = TimDongPicker(shops, sellerShopId, nhan);
        if (dong is null)
        {
            var shopDesc = sellerShopId > 0 ? sellerShopId.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"\"{nhan}\"";
            // Không có dòng để bấm cũng không có dòng để tô sáng. Debugger đã được `MoDenDanhSachShopAsync` nhả (không có gì mới attach).
            return new KetQuaMoShop(MoShopMa.AtPicker,
                $"Không thấy dòng của shop {shopDesc} trên trang chọn shop của tài khoản này ({shops.Count} shop)"
                + (Con() ? " — cửa sổ để ở trang chọn shop, hãy tự tìm shop." : "."));
        }

        // Z5: dòng được chọn theo NHÃN (rowKey không phải shop_id yêu cầu) ⇒ bằng chứng yếu hơn, kết luận ĐÚNG cũng phải qua mốc chờ (xem XacMinhShopMoShop.Quyet).
        var chonTheoNhan = sellerShopId <= 0 || !string.Equals(dong.ShopId.Trim(), sellerShopId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var huy = false;
        try
        {
            Tien($"Đang bấm \"Chi tiết\" của shop {NhanShop(dong)}...");
            string? loiMo = null;
            var captcha = false;
            try
            {
                var kqMo = await MoChiTietShopAsync(channel, dong.ShopId, vaoThang: false, ct).ConfigureAwait(false);
                captcha = kqMo == "captcha";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                loiMo = ex.Message;
                log?.Invoke("Mở shop: openShopDetail không mở được — " + ex.Message);
            }

            if (captcha || channel.CaptchaSeen)
            {
                return new KetQuaMoShop(MoShopMa.Captcha, CauCaptcha(Con()));
            }

            if (loiMo is not null)
            {
                return await ToSangDongAsync(channel, dong, loiMo, log, tienDo, hanTo, Con, ct).ConfigureAwait(false);
            }

            // Shop chưa biết shop_id (mở trực tiếp theo tài khoản Product Man + tên shop trên picker): đọc shop_info để lấy shop_id thật và báo về cho Product Man tự gắn.
            if (sellerShopId <= 0)
            {
                Tien("Đã mở tab shop — đang đọc shop_info để tự nhận shop_id...");
                KetQuaDocShop? docOk = null;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (var attempt = 0; attempt < 4; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    var doc = await DocShopDangMoAsync(channel, log, hanDocShop, ct).ConfigureAwait(false);
                    if (doc.Loai == DongBoSanPham.LoiCaptcha || channel.CaptchaSeen)
                    {
                        return new KetQuaMoShop(MoShopMa.Captcha, CauCaptcha(Con()));
                    }
                    if (doc.Ok && doc.ShopId > 0)
                    {
                        docOk = doc;
                        break;
                    }
                    if (sw.Elapsed + xm.Nhip > xm.Tran) { break; }
                    await Task.Delay(xm.Nhip, ct).ConfigureAwait(false);
                }

                if (docOk is not null)
                {
                    return new KetQuaMoShop(MoShopMa.Ok,
                        $"Đã mở shop \"{docOk.ShopName ?? NhanShop(dong)}\" (id {docOk.ShopId}) bằng tài khoản phụ.",
                        true, docOk.ShopId, docOk.ShopName ?? NhanShop(dong));
                }

                return new KetQuaMoShop(MoShopMa.OpenedUnverified,
                    $"Đã mở shop \"{NhanShop(dong)}\" nhưng chưa đọc được shop_id từ Shopee — cửa sổ Brave đang mở sẵn.");
            }

            // Tab shop đã mở. Đọc shop_info LẶP (X6) để chắc ĐÚNG shop — mở nhầm shop là hỏng nặng nhất, mà ngay sau khi mở shop_info có thể còn là của phiên trước:
            // chỉ "ok" khi HAI lần liên tiếp đều khớp; chỉ "sai" khi hai lần liên tiếp cùng ra MỘT shop khác và đã chờ đủ; còn lại là không chắc (opened-unverified).
            Tien("Đã mở tab shop — đang xác minh shop_id (đọc nhiều lần cho chắc)...");
            var dongHo = System.Diagnostics.Stopwatch.StartNew();
            var cacLan = new List<(TimeSpan Luc, KetQuaDocShop Ket)>();
            var ketLuan = KetLuanXacMinhShop.DocTiep;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var doc = await DocShopDangMoAsync(channel, log, hanDocShop, ct).ConfigureAwait(false);
                if (doc.Loai == DongBoSanPham.LoiCaptcha || channel.CaptchaSeen)
                {
                    return new KetQuaMoShop(MoShopMa.Captcha, CauCaptcha(Con()));
                }

                cacLan.Add((dongHo.Elapsed, doc));
                ketLuan = XacMinhShopMoShop.Quyet(cacLan, sellerShopId, xm, chonTheoNhan);
                if (ketLuan != KetLuanXacMinhShop.DocTiep || dongHo.Elapsed + xm.Nhip > xm.Tran) { break; }
                await Task.Delay(xm.Nhip, ct).ConfigureAwait(false);
            }

            var cuoi = cacLan[^1].Ket;
            if (ketLuan == KetLuanXacMinhShop.DungShop)
            {
                return new KetQuaMoShop(MoShopMa.Ok,
                    $"Đã mở đúng shop \"{cuoi.ShopName ?? NhanShop(dong)}\" (id {sellerShopId}) bằng tài khoản phụ.");
            }

            if (ketLuan == KetLuanXacMinhShop.SaiShop)
            {
                // SAI SHOP (hai lần đọc liên tiếp cùng một id khác): đóng tab shop ngay, đừng để người dùng đứng trong shop sai.
                Tien($"Shop mở ra là {cuoi.ShopId} — KHÁC shop yêu cầu {sellerShopId}; đang đóng tab shop...");
                KetQuaVePicker ve;
                try { ve = await dongTabShop(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    log?.Invoke("Mở shop: đóng tab shop sai lỗi — " + ex.Message);
                    ve = KetQuaVePicker.PickerHong;
                }

                var daDong = ve == KetQuaVePicker.VeDuoc;
                return new KetQuaMoShop(MoShopMa.WrongShop,
                    $"Dòng \"{NhanShop(dong)}\" mở ra shop id {cuoi.ShopId} (\"{cuoi.ShopName}\"), KHÁC shop yêu cầu {sellerShopId} — có thể ghép shop sai. "
                    + (daDong
                        ? (Con() ? "Đã đóng tab shop, cửa sổ ở lại trang chọn shop." : "Đã đóng tab shop.")
                        : MocKhongDongDuocTab + " — đừng thao tác trong tab đó, hãy đóng nó (hoặc cả cửa sổ)."));
            }

            // Không chắc: lần cuối lỗi, hoặc hai lần đọc ra hai shop khác nhau / chưa đủ hai lần giống nhau trong hạn. KHÔNG đóng tab (không đủ bằng chứng nó sai), KHÔNG báo ok.
            var lyDoKhongChac = cuoi.Ok
                ? $"shop_info chưa ổn định (lần cuối ra shop {cuoi.ShopId}, cần hai lần liên tiếp cùng một shop)"
                : cuoi.Loi ?? "không rõ lý do";
            return new KetQuaMoShop(MoShopMa.OpenedUnverified,
                $"Đã mở shop \"{NhanShop(dong)}\" nhưng không xác minh chắc được shop_id ({lyDoKhongChac}) — hãy tự kiểm tra tên shop trước khi thao tác.");
        }
        catch (OperationCanceledException)
        {
            huy = true; // người dùng bấm Dừng: khung đóng cả cửa sổ, không cần nhả debugger
            throw;
        }
        finally
        {
            if (!huy)
            {
                // Cửa sổ ở lại cho người dùng ở MỌI lối ra: nhả chrome.debugger (picker + tab shop). Best-effort tuyệt đối, không dùng `ct`.
                await ThuNhaDebuggerAsync(channel, log, CancellationToken.None, chiKhiDaNoi: true).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Đọc <c>shop_info</c> của tab shop vừa mở (pha 1 của "Đồng bộ SP": <c>readSyncShop</c>). Không ném (trừ huỷ): mọi hỏng hóc thành <see cref="KetQuaDocShop"/> <c>Ok=false</c>.</summary>
    private static async Task<KetQuaDocShop> DocShopDangMoAsync(
        OrdersBridgeChannel channel, Action<string>? log, TimeSpan? han, CancellationToken ct)
    {
        var token = Guid.NewGuid().ToString("N");
        var tcs = channel.ArmProductShop(token);
        try
        {
            await channel.SendAsync(new { action = "readSyncShop", token }, HanNoiLaiMoShop).ConfigureAwait(false);
            var json = await channel.AwaitAsync(tcs, han ?? OrdersBridgeChannel.ChoChang.ProductShop, ct).ConfigureAwait(false);
            if (json is null && channel.CaptchaSeen)
            {
                return new KetQuaDocShop(false, DongBoSanPham.LoiCaptcha, "trang xác minh/captcha hiện ra giữa lúc đọc shop_info", 0, null);
            }
            return DongBoSanPham.PhanTichShop(json);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            log?.Invoke("Mở shop: đọc shop_info không được — " + ex.Message);
            return new KetQuaDocShop(false, DongBoSanPham.LoiKhac, ex.Message, 0, null);
        }
        finally
        {
            channel.DongProductSync();
        }
    }

    /// <summary>Đường lui của S3: không bấm được "Chi tiết" → <c>highlightShopRow</c>. <c>ok</c> → <c>highlighted</c>; còn lại → <c>at-picker</c>; captcha → <c>captcha</c>.</summary>
    private static async Task<KetQuaMoShop> ToSangDongAsync(
        OrdersBridgeChannel channel, ShopListItem dong, string lyDoKhongMo, Action<string>? log, Action<string>? tienDo, TimeSpan? han, Func<bool> con, CancellationToken ct)
    {
        try { tienDo?.Invoke("Không tự bấm được \"Chi tiết\" — đang tô sáng dòng shop trên danh sách..."); } catch { /* phụ */ }
        var ok = false;
        string? lyDoTo = null;
        var tcs = channel.ArmHighlightShop();
        try
        {
            await channel.SendAsync(new { action = "highlightShopRow", rowKey = dong.ShopId }, HanNoiLaiMoShop).ConfigureAwait(false);
            var json = await channel.AwaitAsync(tcs, han ?? OrdersBridgeChannel.ChoChang.HighlightShop, ct).ConfigureAwait(false);
            (ok, lyDoTo) = DocKetQuaToSang(json);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            lyDoTo = ex.Message;
            log?.Invoke("Mở shop: tô sáng dòng không được — " + ex.Message);
        }

        if (channel.CaptchaSeen)
        {
            return new KetQuaMoShop(MoShopMa.Captcha, CauCaptcha(con()));
        }

        return ok
            ? new KetQuaMoShop(MoShopMa.Highlighted,
                $"Không tự bấm được \"Chi tiết\" ({TomLoi(lyDoKhongMo)}). Đã tô sáng dòng shop \"{NhanShop(dong)}\" trên trang chọn shop — hãy tự bấm \"Chi tiết\" ở dòng đó.")
            : new KetQuaMoShop(MoShopMa.AtPicker,
                $"Không tự bấm được \"Chi tiết\" ({TomLoi(lyDoKhongMo)}) và không tô sáng được dòng shop ({TomLoi(lyDoTo)})"
                + (con() ? $" — cửa sổ để ở trang chọn shop, hãy tự tìm shop \"{NhanShop(dong)}\"." : $"; hãy thử Mở shop lại (shop \"{NhanShop(dong)}\")."));
    }

    /// <summary>PURE — đọc JSON <c>{ok, reason?}</c> của gói <c>shopHighlighted</c>. Thiếu/hỏng → <c>(false, lý do)</c>.</summary>
    internal static (bool Ok, string? LyDo) DocKetQuaToSang(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return (false, "extension không trả kết quả"); }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var g = doc.RootElement;
            if (g.ValueKind != JsonValueKind.Object) { return (false, "kết quả tô sáng không phải đối tượng"); }
            var ok = g.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
            var lyDo = g.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            return (ok, lyDo);
        }
        catch (JsonException) { return (false, "kết quả tô sáng không đọc được"); }
    }

    private static string TomLoi(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) { return "không rõ lý do"; }
        s = s.Replace("Extension báo lỗi: ", string.Empty).Trim();
        return s.Length <= 160 ? s : s[..160] + "…";
    }
}
