using System.Text.Json;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.Core.Services;

/// <summary>Việc "Tự động Product Man" chạy lần lượt từng shop (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md, plans/2026-12-10-auto-product-man-ribbon.md).</summary>
public enum ViecQuanLySp
{
    /// <summary>Đồng bộ SP (đọc SP đang bán của shop rồi đẩy lên Hub) — việc của nút "Đồng bộ SP" của extension Product Man.</summary>
    DongBo,

    /// <summary>Gắn video (gắn video vào SP; chuỗi đợt tự chạy tới hết) — việc của "Gắn video" của extension Product Man. Bản nháp gắn xong được ĐĂNG.</summary>
    Video,

    /// <summary>Xoá TOÀN BỘ bản nháp của shop (không hoàn tác) — lõi <c>prepareDelete</c> + <c>confirmDelete</c> của extension Product Man, tự xác nhận bằng chính số đếm + planId của kế hoạch. App phải hỏi người dùng MỘT lần trước khi chạy.</summary>
    XoaNhap,
}

/// <summary>Tên hiển thị / tên gọi lệnh của <see cref="ViecQuanLySp"/>.</summary>
public static class ViecQuanLySpExt
{
    /// <summary>Tên hiển thị trên ribbon / bảng kết quả / nhật ký.</summary>
    public static string TenViec(this ViecQuanLySp v) => v switch
    {
        ViecQuanLySp.DongBo => "Đồng bộ SP",
        ViecQuanLySp.Video => "Gắn video",
        ViecQuanLySp.XoaNhap => "Xoá bản nháp",
        _ => v.ToString(),
    };

    /// <summary>Giá trị trường <c>viec</c> của lệnh <c>sellerApp</c> gửi extension Đơn hàng.</summary>
    public static string TenLenh(this ViecQuanLySp v) => v switch
    {
        ViecQuanLySp.DongBo => "sync",
        ViecQuanLySp.Video => "video",
        ViecQuanLySp.XoaNhap => "deleteDrafts",
        _ => "sync",
    };
}

/// <summary>Một câu tiến độ của lượt Quản lý SP: shop thứ <paramref name="ShopSo"/>/<paramref name="TongShop"/> đang chạy và chữ extension báo.</summary>
public sealed record TienDoQuanLySp(int ShopSo, int TongShop, string ShopName, string Text);

/// <summary>Kết quả Quản lý SP của MỘT shop (<paramref name="Ok"/> = extension báo xong không lỗi).</summary>
public sealed record KetQuaQuanLySpMotShop(string ShopLogin, string ShopName, bool Ok, string TomTat);

/// <summary>
/// Kết quả cả lượt Quản lý SP.
/// </summary>
/// <param name="Shops">Các shop ĐÃ chạy (kể cả shop lỗi), theo thứ tự.</param>
/// <param name="TongShop">Tổng số shop của tài khoản (0 nếu chưa đọc được).</param>
/// <param name="Captcha">Rơi captcha — lượt dừng.</param>
/// <param name="LyDoDung">Lý do DỪNG SỚM cả lượt khi còn shop chưa chạy (captcha, phiên đăng nhập hỏng, Product Man chưa sẵn sàng, Shopee giới hạn tốc độ, không về được trang chọn shop); null = chạy hết danh sách.</param>
/// <param name="Loi">Lỗi trước khi chạy được shop nào (đăng nhập, đọc shop…); null = không có.</param>
public sealed record KetQuaQuanLySp(
    IReadOnlyList<KetQuaQuanLySpMotShop> Shops, int TongShop, bool Captcha, string? LyDoDung, string? Loi)
{
    /// <summary>PURE — câu tổng kết một dòng, vd "Đồng bộ xong 11/12 shop, lỗi 1: Shop A (429 ...)". Không có shop nào chạy mà có lỗi ⇒ trả chính lỗi.</summary>
    public string CauTongKet(ViecQuanLySp viec)
    {
        var ten = viec.TenViec();
        if (Shops.Count == 0 && Loi is not null) { return $"{ten}: không chạy được — {Loi}"; }
        var ok = Shops.Count(s => s.Ok);
        var hong = Shops.Where(s => !s.Ok).ToList();
        var tong = TongShop > 0 ? TongShop : Shops.Count;
        var cau = $"{ten} xong {ok}/{tong} shop";
        if (hong.Count > 0)
        {
            cau += $", lỗi {hong.Count}: " + string.Join("; ", hong.Take(3).Select(s => $"{s.ShopName} ({s.TomTat})"))
                + (hong.Count > 3 ? $"; … (+{hong.Count - 3})" : string.Empty);
        }
        if (LyDoDung is not null) { cau += $". DỪNG SỚM: {LyDoDung}"; }
        else if (Loi is not null) { cau += $". Lỗi: {Loi}"; }
        return cau;
    }
}

// Phần "TỰ ĐỘNG PRODUCT MAN" — app tự chạy Đồng bộ SP / Gắn video / Xoá bản nháp lần lượt từng shop trong CỬA SỔ XEM (làn Xem, extension Product Man được nạp).
// Khung (đóng cửa sổ cũ, mượn hồ sơ xem, để cửa sổ lại) là của `AccountsViewModel.MoTrenHoSoXemAsync`; file này chỉ là THÂN lệnh.
public sealed partial class OrdersBridgeSession
{
    /// <summary>Nghỉ giữa hai shop của Quản lý SP — cận DƯỚI. Ngắn hơn nhiều so với check đơn (3–5 phút): mỗi shop ĐÃ tốn từ vài phút tới vài giờ, và không có đơn nào để tránh dồn dập.</summary>
    internal static readonly TimeSpan NghiQuanLySpToiThieu = TimeSpan.FromSeconds(10);

    /// <summary>Nghỉ giữa hai shop của Quản lý SP — cận TRÊN.</summary>
    internal static readonly TimeSpan NghiQuanLySpToiDa = TimeSpan.FromSeconds(20);

    /// <summary>Hạn extension Đơn hàng phải báo NHẬN lệnh <c>sellerApp</c> ở shop ĐẦU TIÊN — bản extension cũ không biết lệnh thì im lặng; quá hạn ⇒ dừng cả lượt (no-ext) thay vì chờ 10–15 phút mỗi shop. Test chỉnh được.</summary>
    internal static TimeSpan HanNhanLenhQuanLySp = TimeSpan.FromSeconds(60);

    /// <summary>Câu dừng cả lượt khi extension Product Man / Đơn hàng không đáp lệnh — nói rõ cách sửa.</summary>
    internal const string LyDoDungNoExt = "extension Product Man không phản hồi — publish lại Suite (publish-suite.cmd) rồi thử lại";

    /// <summary>Hạn gửi lệnh huỷ <c>sellerAppStop</c> (best-effort): cầu nối đã đứt thì thôi, đừng chờ nối lại 90 giây.</summary>
    internal static readonly TimeSpan HanGuiHuyQuanLySp = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <b>Quản lý SP — lần lượt từng shop.</b> Vào picker như <see cref="MoDenDanhSachShopAsync"/> (nạp Product Man + cấp khoá <paramref name="khoa"/>), đọc shop, rồi mỗi shop:
    /// <c>openShopDetail</c> → <c>sellerApp</c> (extension nhờ Product Man chạy <paramref name="viec"/>) → chờ gói kết quả (hạn IM LẶNG + trần, mỗi gói tiến độ làm mới hạn) → về picker → nghỉ ngắn → shop kế.
    /// <para><b>Dừng cả lượt</b> khi captcha, <c>loai</c> = login / no-app (Product Man chưa sẵn sàng — các shop sau cũng hỏng) / hub / no-ext (extension không đáp) / rate-limit, hoặc không về được picker. Lỗi khác ⇒ ghi shop lỗi rồi sang shop kế.
    /// Huỷ ⇒ gửi <c>sellerAppStop</c> rồi ném <see cref="OperationCanceledException"/> (cửa sổ do tầng App đóng).</para>
    /// <para>KHÔNG đóng trình duyệt ở bất kỳ lối ra nào (cửa sổ xem ở LẠI trang chọn shop cho người dùng); mọi lối ra không huỷ đều nhả <c>chrome.debugger</c>.</para>
    /// <para>Không ném gì khác ngoài huỷ: mọi hỏng hóc thành <see cref="KetQuaQuanLySp.Loi"/> / <see cref="KetQuaQuanLySp.LyDoDung"/>.</para>
    /// </summary>
    /// <param name="khoa">Khoá điều khiển (16–128 ký tự [0-9a-f]) — ghi vào app-config.json của bản chép Product Man và gửi kèm lệnh xuống extension Đơn hàng.</param>
    /// <param name="tienDo">Nhận chữ tiến độ (gọi từ mọi luồng; lỗi trong callback bị nuốt).</param>
    /// <param name="khiXongShop">Gọi NGAY khi mỗi shop có kết quả (xong / lỗi) — để form hiện bảng kết quả dần, không đợi hết lượt. Lỗi trong callback bị nuốt.</param>
    /// <param name="khiXacMinhShop">Gọi khi đã XÁC MINH CHẮC shop vừa mở: (dòng picker, shop_id đọc từ <c>shop_info</c>, tên shop_info). Khác null ⇒ MỖI shop (mọi việc) đọc <c>shop_info</c> lặp tới khi chắc (cùng luật xác minh của lượt Xoá bản nháp); không chắc ⇒ KHÔNG gọi (việc vẫn chạy). Null ⇒ không đọc thêm (hành vi cũ). Lỗi trong callback bị nuốt.</param>
    public async Task<KetQuaQuanLySp> ChayQuanLySpMoiShopAsync(
        OrdersLoginParams login, ViecQuanLySp viec, string khoa, Action<TienDoQuanLySp>? tienDo, CancellationToken ct = default,
        Action<KetQuaQuanLySpMotShop>? khiXongShop = null, Action<ShopListItem, string, string?>? khiXacMinhShop = null)
    {
        var ketQua = new List<KetQuaQuanLySpMotShop>();
        // Chặn SỚM, trước mọi việc (không đặt khoá, không phóng trình duyệt, không nhả debugger của một cầu nối chưa dùng).
        if (login.KieuDangNhap == KieuDangNhap.VaoThang)
        {
            return new KetQuaQuanLySp(ketQua, 0, false, null, "Tài khoản \"vào thẳng banhang\" chỉ có MỘT shop — chưa hỗ trợ Quản lý SP theo list shop.");
        }

        _napProductMan = true;
        _appDriveKey = khoa;
        _choPhepXoaNhap = viec == ViecQuanLySp.XoaNhap;   // chỉ cửa sổ mở cho lượt Xoá bản nháp mới có cờ xoá
        var tong = 0;
        var huy = false;
        try
        {
            DatKieuDangNhap(login);
            var err = await LoginAndReachPickerAsync(login, ct).ConfigureAwait(false);
            if (_channel.CaptchaSeen)
            {
                return new KetQuaQuanLySp(ketQua, 0, true, null, "Rơi vào trang verify/captcha khi vào Seller Centre.");
            }
            if (err is not null)
            {
                return new KetQuaQuanLySp(ketQua, 0, false, null, err);
            }

            var shops = await DocShopCuaPhienAsync(login, ct).ConfigureAwait(false);
            tong = shops.Count;
            if (shops.Count == 0)
            {
                return new KetQuaQuanLySp(ketQua, 0, false, null, "Không đọc được shop nào.");
            }

            var nhan = viec.TenViec();
            L($"[Quản lý SP — {nhan}] {shops.Count} shop — bắt đầu.");
            var lyDoDung = await ChayCacShopQuanLySpAsync(shops, viec, khoa, nhan, ketQua, tienDo, khiXongShop, khiXacMinhShop, ct).ConfigureAwait(false);
            return new KetQuaQuanLySp(ketQua, tong, _channel.CaptchaSeen && lyDoDung is not null && lyDoDung.StartsWith("captcha", StringComparison.OrdinalIgnoreCase), lyDoDung, null);
        }
        catch (OperationCanceledException) { huy = true; throw; }
        catch (TimeoutException)
        {
            L("Quản lý SP: hết thời gian chờ phản hồi từ extension.");
            return new KetQuaQuanLySp(ketQua, tong, false, null, "Hết thời gian chờ phản hồi từ extension.");
        }
        catch (Exception ex)
        {
            L("Quản lý SP lỗi: " + ex);
            return new KetQuaQuanLySp(ketQua, tong, false, null, ex.Message);
        }
        finally
        {
            // Cửa sổ ở lại cho người dùng ở MỌI lối ra (kể cả lỗi): nhả debugger cho sạch banner. HUỶ thì tầng App đóng cửa sổ — bỏ qua.
            if (!huy)
            {
                await ThuNhaDebuggerAsync(_channel, _log, CancellationToken.None, chiKhiDaNoi: true).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Vòng shop của <see cref="ChayQuanLySpMoiShopAsync"/>. Trả lý do dừng sớm (null = chạy hết).</summary>
    private async Task<string?> ChayCacShopQuanLySpAsync(
        IReadOnlyList<ShopListItem> shops, ViecQuanLySp viec, string khoa, string nhan,
        List<KetQuaQuanLySpMotShop> ketQua, Action<TienDoQuanLySp>? tienDo, Action<KetQuaQuanLySpMotShop>? khiXongShop,
        Action<ShopListItem, string, string?>? khiXacMinhShop, CancellationToken ct)
    {
        void ThemKetQua(KetQuaQuanLySpMotShop mot)
        {
            ketQua.Add(mot);
            try { khiXongShop?.Invoke(mot); } catch { /* bảng kết quả là phụ */ }
        }

        var (hanIm, hanTran) = viec switch
        {
            ViecQuanLySp.DongBo => (OrdersBridgeChannel.ChoChang.SellerAppImDongBo, OrdersBridgeChannel.ChoChang.SellerAppTranDongBo),
            ViecQuanLySp.XoaNhap => (OrdersBridgeChannel.ChoChang.SellerAppImXoaNhap, OrdersBridgeChannel.ChoChang.SellerAppTranXoaNhap),
            _ => (OrdersBridgeChannel.ChoChang.SellerAppImVideo, OrdersBridgeChannel.ChoChang.SellerAppTranVideo),
        };
        var viecGoi = viec.TenLenh();

        for (var i = 0; i < shops.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var shop = shops[i];
            var shopLogin = KhoaShop(shop);
            var token = shop.ShopId;
            var dem = $"[Quản lý SP — {nhan} {i + 1}/{shops.Count}] {shop.ShopName}";
            L($"{dem}: mở Chi tiết...");
            _channel.SellerAppTienDo = text =>
            {
                try { tienDo?.Invoke(new TienDoQuanLySp(i + 1, shops.Count, shop.ShopName, text)); } catch { /* tiến độ là phụ */ }
            };
            try { tienDo?.Invoke(new TienDoQuanLySp(i + 1, shops.Count, shop.ShopName, "Đang mở shop...")); } catch { /* tiến độ là phụ */ }

            string? dungCaLuot = null;
            var daGuiLenh = false;
            var daCoKetQua = false;
            try
            {
                var d = await MoChiTietShopAsync(_channel, shop.ShopId, false, ct).ConfigureAwait(false);
                if (_channel.CaptchaSeen || d == "captcha")
                {
                    ThemKetQua(new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, "rơi captcha khi mở Chi tiết shop"));
                    daCoKetQua = true;
                    return $"captcha khi mở Chi tiết shop {shop.ShopName}";
                }

                // XOÁ BẢN NHÁP không hoàn tác: TRƯỚC khi gửi lệnh phải chắc tab vừa mở ĐÚNG shop của dòng picker (shop_info đọc lặp khớp dòng đó); sai / không chắc ⇒ ghi shop lỗi, KHÔNG xoá, sang shop kế.
                string? shopIdDaXacMinh = null;
                var boQuaShop = false;
                if (viec == ViecQuanLySp.XoaNhap)
                {
                    L($"{dem}: xác minh shop trước khi xoá bản nháp...");
                    var xm = await XacMinhShopTruocXoaAsync(shop, ct).ConfigureAwait(false);
                    if (xm.Captcha || _channel.CaptchaSeen)
                    {
                        ThemKetQua(new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, "rơi captcha khi xác minh shop"));
                        daCoKetQua = true;
                        return $"captcha khi xác minh shop {shop.ShopName}";
                    }
                    if (xm.ShopId is null)
                    {
                        ThemKetQua(new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, xm.LyDo ?? "sai shop — không xoá"));
                        daCoKetQua = true;
                        L($"{dem}: HỎNG — {xm.LyDo}. Không xoá gì, đi tiếp.");
                        boQuaShop = true;
                    }
                    else { shopIdDaXacMinh = xm.ShopId; xm.GhiNhanShop(khiXacMinhShop, shop); }
                }
                else if (khiXacMinhShop is not null)
                {
                    // Đồng bộ / Gắn video: đọc shop_info chắc chắn để ghi sp_shop_id (map shop Product Man → tài khoản check đơn). KHÔNG chắc ⇒ bỏ qua ghi, việc vẫn chạy.
                    var xm = await XacMinhShopTruocXoaAsync(shop, ct).ConfigureAwait(false);
                    if (xm.Captcha || _channel.CaptchaSeen)
                    {
                        ThemKetQua(new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, "rơi captcha khi xác minh shop"));
                        daCoKetQua = true;
                        return $"captcha khi xác minh shop {shop.ShopName}";
                    }
                    if (xm.ShopId is not null) { xm.GhiNhanShop(khiXacMinhShop, shop); }
                    else { L($"{dem}: không xác minh chắc được shop ({xm.LyDo}) — KHÔNG ghi sp_shop_id, việc vẫn chạy."); }
                }

                if (!boQuaShop)
                {
                    var tcs = _channel.ArmSellerApp(token);
                    // Lệnh xoá mang shopId ĐÃ XÁC MINH: extension đối chiếu với tab (ping) và app-drive.js đối chiếu lần nữa với cnsc_shop_id trước khi xoá (một lần / shop).
                    object lenh = shopIdDaXacMinh is null
                        ? new { action = "sellerApp", token, viec = viecGoi, khoa }
                        : new { action = "sellerApp", token, viec = viecGoi, khoa, shopId = shopIdDaXacMinh };
                    await _channel.SendAsync(lenh).ConfigureAwait(false);
                    daGuiLenh = true;
                    var json = await _channel.AwaitSellerAppAsync(tcs, hanIm, hanTran, ct, hanNhan: i == 0 ? HanNhanLenhQuanLySp : null).ConfigureAwait(false);
                    daGuiLenh = false;
                    var mot = DocKetQuaQuanLySpMotShop(json, shopLogin, shop.ShopName, out var loai);
                    ThemKetQua(mot);
                    daCoKetQua = true;
                    L($"{dem}: " + (mot.Ok ? "XONG — " : "HỎNG — ") + mot.TomTat);

                    if (_channel.CaptchaSeen || loai == "captcha")
                    {
                        return $"captcha khi chạy shop {shop.ShopName}";
                    }
                    dungCaLuot = LyDoDungTheoLoai(loai, shop.ShopName, mot.TomTat);
                }
            }
            catch (OperationCanceledException)
            {
                if (daGuiLenh) { await GuiHuySellerAppAsync(viecGoi).ConfigureAwait(false); }
                throw;
            }
            catch (ExtensionKhongNhanLenhException ex)
            {
                // Shop ĐẦU TIÊN mà extension không nhận lệnh: mọi shop sau cũng vậy — ghi shop này lỗi rồi dừng cả lượt.
                if (daGuiLenh) { await GuiHuySellerAppAsync(viecGoi).ConfigureAwait(false); }
                if (!daCoKetQua) { ThemKetQua(new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, ex.Message)); }
                L($"{dem}: HỎNG — {ex.Message}");
                dungCaLuot = LyDoDungNoExt;
            }
            catch (Exception ex)
            {
                // Shop này hỏng (hết hạn im lặng / trần, gửi lệnh không được, ...) — GHI rồi đi tiếp: một shop không được giết cả lượt.
                if (daGuiLenh) { await GuiHuySellerAppAsync(viecGoi).ConfigureAwait(false); }
                if (!daCoKetQua)
                {
                    ThemKetQua(new KetQuaQuanLySpMotShop(shopLogin, shop.ShopName, false, ex.Message));
                }
                L($"{dem}: HỎNG — {ex.Message}. Bỏ qua shop này, đi tiếp.");
            }

            if (dungCaLuot is not null)
            {
                // Dừng cả lượt: cố đưa cửa sổ về picker cho gọn (best-effort, không đổi lý do dừng).
                try { await _flow.DongTabShopAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch { /* bỏ qua */ }
                return dungCaLuot;
            }

            var ve = await _flow.DongTabShopAsync(ct).ConfigureAwait(false);
            if (ve != KetQuaVePicker.VeDuoc)
            {
                return $"không về được trang chọn shop sau shop {shop.ShopName}";
            }

            if (i < shops.Count - 1) { await NghiGiuaShopQuanLySpAsync(ct).ConfigureAwait(false); }
        }

        return null;
    }

    /// <summary>Kết quả <see cref="XacMinhShopTruocXoaAsync"/>: <c>ShopId</c> khác null = ĐÃ xác minh (shop_id dùng cho lệnh xoá); null = không xoá, <c>LyDo</c> là câu ghi cho shop.</summary>
    internal sealed record KetQuaXacMinhTruocXoa(string? ShopId, string? LyDo, bool Captcha, string? TenShop = null)
    {
        /// <summary>Báo callback xác minh (nuốt lỗi) — chỉ khi đã xác minh CHẮC (<see cref="ShopId"/> khác rỗng).</summary>
        internal void GhiNhanShop(Action<ShopListItem, string, string?>? khiXacMinhShop, ShopListItem dong)
        {
            if (khiXacMinhShop is null || string.IsNullOrWhiteSpace(ShopId)) { return; }
            try { khiXacMinhShop(dong, ShopId!, TenShop); } catch { /* ghi sp_shop_id là phụ */ }
        }
    }

    /// <summary>Kết luận của <see cref="DoiChieuShopTruocXoa"/>.</summary>
    internal enum KetLuanTruocXoa { DocTiep, Dung, Sai }

    /// <summary>
    /// PURE — đối chiếu các lần đọc <c>shop_info</c> của tab vừa mở với DÒNG PICKER (<paramref name="dong"/>) trước khi xoá bản nháp. Chỉ nhìn HAI lần đọc cuối (cả hai Ok, cùng một shop_id S), rồi:
    /// rowKey của dòng (shop_id) = S → ĐÚNG; rowKey khác S nhưng TÊN shop_info = tên dòng picker (không phân biệt hoa thường, cả hai không rỗng) và đã qua mốc chờ → ĐÚNG (rowKey chưa được đo khớp shop_id — plan 2026-12-09 mục 4;
    /// lệnh xoá vẫn mang S để extension đối chiếu cnsc_shop_id của tab); còn lại khác nhau → SAI sau mốc chờ (tránh kết luận oan trên shop_info còn cũ của phiên trước), chưa tới mốc → đọc tiếp.
    /// </summary>
    internal static (KetLuanTruocXoa KetLuan, string? ShopId) DoiChieuShopTruocXoa(
        IReadOnlyList<(TimeSpan Luc, KetQuaDocShop Ket)> cacLan, ShopListItem dong, TuyChonXacMinhShop tuyChon)
    {
        if (cacLan.Count < 2) { return (KetLuanTruocXoa.DocTiep, null); }
        var cuoi = cacLan[^1];
        var truoc = cacLan[^2];
        if (!cuoi.Ket.Ok || !truoc.Ket.Ok || cuoi.Ket.ShopId != truoc.Ket.ShopId || cuoi.Ket.ShopId <= 0) { return (KetLuanTruocXoa.DocTiep, null); }
        var s = cuoi.Ket.ShopId;
        var sStr = s.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var daCho = cuoi.Luc - cacLan[0].Luc >= tuyChon.ChoKetLuanSai;
        if (string.Equals(dong.ShopId?.Trim(), sStr, StringComparison.Ordinal)) { return (KetLuanTruocXoa.Dung, sStr); }
        var tenTab = cuoi.Ket.ShopName?.Trim();
        var tenDong = dong.ShopName?.Trim();
        var khopTen = !string.IsNullOrEmpty(tenTab) && !string.IsNullOrEmpty(tenDong) && string.Equals(tenTab, tenDong, StringComparison.OrdinalIgnoreCase);
        if (!daCho) { return (KetLuanTruocXoa.DocTiep, null); }
        return khopTen ? (KetLuanTruocXoa.Dung, sStr) : (KetLuanTruocXoa.Sai, sStr);
    }

    /// <summary>
    /// <b>M-b — xác minh shop trước khi XOÁ bản nháp</b>: đọc <c>shop_info</c> của tab shop vừa mở lặp (cùng nhịp với "Mở shop", <see cref="TuyChonXacMinh"/>) tới khi <see cref="DoiChieuShopTruocXoa"/> chắc.
    /// Không chắc / sai ⇒ <c>ShopId = null</c> + câu "sai shop — không xoá…". Không ném (trừ huỷ).
    /// </summary>
    internal async Task<KetQuaXacMinhTruocXoa> XacMinhShopTruocXoaAsync(ShopListItem dong, CancellationToken ct)
    {
        var xm = TuyChonXacMinh;
        var dongHo = System.Diagnostics.Stopwatch.StartNew();
        var cacLan = new List<(TimeSpan Luc, KetQuaDocShop Ket)>();
        var ketLuan = (KetLuan: KetLuanTruocXoa.DocTiep, ShopId: (string?)null);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var doc = await DocShopDangMoAsync(_channel, _log, null, ct).ConfigureAwait(false);
            if (doc.Loai == DongBoSanPham.LoiCaptcha || _channel.CaptchaSeen) { return new KetQuaXacMinhTruocXoa(null, null, true); }
            cacLan.Add((dongHo.Elapsed, doc));
            ketLuan = DoiChieuShopTruocXoa(cacLan, dong, xm);
            if (ketLuan.KetLuan != KetLuanTruocXoa.DocTiep || dongHo.Elapsed + xm.Nhip > xm.Tran) { break; }
            await Task.Delay(xm.Nhip, ct).ConfigureAwait(false);
        }

        var cuoi = cacLan[^1].Ket;
        if (ketLuan.KetLuan == KetLuanTruocXoa.Dung) { return new KetQuaXacMinhTruocXoa(ketLuan.ShopId, null, false, cuoi.ShopName); }
        if (ketLuan.KetLuan == KetLuanTruocXoa.Sai)
        {
            return new KetQuaXacMinhTruocXoa(null, $"sai shop — không xoá (dòng \"{NhanShop(dong)}\" id {dong.ShopId} mở ra shop {cuoi.ShopId} \"{cuoi.ShopName}\")", false);
        }
        var ly = cuoi.Ok ? $"shop_info chưa ổn định (lần cuối ra shop {cuoi.ShopId})" : cuoi.Loi ?? "không rõ lý do";
        return new KetQuaXacMinhTruocXoa(null, $"không xác minh chắc được shop — không xoá ({ly})", false);
    }

    /// <summary>Sinh khoá điều khiển mới cho một lượt Quản lý SP (32 hex ngẫu nhiên an toàn mật mã) — tầng App gọi, Core không lộ <c>ProductManExtension</c>.</summary>
    public static string SinhKhoaDieuKhien() => ProductManExtension.SinhKhoaDieuKhien();

    /// <summary>PURE — lý do dừng CẢ lượt theo <c>loai</c> lỗi của extension (null = không dừng, sang shop kế). captcha xử lý riêng ở caller.</summary>
    internal static string? LyDoDungTheoLoai(string? loai, string tenShop, string tomTat) => loai switch
    {
        "login" => $"phiên đăng nhập Shopee hỏng ở shop {tenShop} ({tomTat})",
        "no-app" => "Product Man chưa sẵn sàng (máy chủ video 127.0.0.1:17890 chưa chạy hoặc sai cổng) — mở tab Product Man, đợi nó khởi động xong rồi chạy lại; các shop sau cũng sẽ hỏng",
        "hub" => $"Hub không nhận (token hoặc kết nối Hub) ở shop {tenShop} ({tomTat}) — kiểm tra token Hub trong Cài đặt của Product Man rồi chạy lại",
        "no-ext" => LyDoDungNoExt,
        "rate-limit" => $"Shopee giới hạn tốc độ (429) ở shop {tenShop} — chờ một lúc rồi chạy lại",
        _ => null,
    };

    /// <summary>
    /// PURE — đọc gói <c>sellerAppKetQua</c> (<c>{ok, viec, tomTat, loai?}</c>) thành kết quả một shop. null / rỗng / hỏng JSON ⇒ shop lỗi "extension không trả kết quả".
    /// </summary>
    internal static KetQuaQuanLySpMotShop DocKetQuaQuanLySpMotShop(string? json, string shopLogin, string shopName, out string? loai)
    {
        loai = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return new KetQuaQuanLySpMotShop(shopLogin, shopName, false, "extension không trả kết quả");
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var ok = r.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
            var tomTat = r.TryGetProperty("tomTat", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty;
            if (!ok && r.TryGetProperty("loai", out var l) && l.ValueKind == JsonValueKind.String) { loai = l.GetString(); }
            if (tomTat.Length == 0) { tomTat = ok ? "xong" : "không rõ lý do"; }
            return new KetQuaQuanLySpMotShop(shopLogin, shopName, ok, tomTat);
        }
        catch (JsonException)
        {
            return new KetQuaQuanLySpMotShop(shopLogin, shopName, false, "extension trả kết quả không đọc được");
        }
    }

    /// <summary>Gửi <c>sellerAppStop</c> (không token = lượt hiện tại của shop đang chạy). Best-effort, không ném, không chờ nối lại lâu.</summary>
    private async Task GuiHuySellerAppAsync(string viecGoi)
    {
        try
        {
            await _channel.SendAsync(new { action = "sellerAppStop", token = _channel.TokenSellerAppDangCho, viec = viecGoi, khoa = _appDriveKey }, HanGuiHuyQuanLySp).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            L("Tự động Product Man: không gửi được lệnh huỷ cho extension (" + ex.GetType().Name + ").");
        }
    }

    /// <summary>Nghỉ ngắn giữa hai shop (<see cref="NghiQuanLySpToiThieu"/>–<see cref="NghiQuanLySpToiDa"/>); dùng chung chỗ nối test <c>_nghiChoTest</c> với nghỉ của vòng check đơn.</summary>
    private async Task NghiGiuaShopQuanLySpAsync(CancellationToken ct)
    {
        var ms = _rng.Next((int)NghiQuanLySpToiThieu.TotalMilliseconds, (int)NghiQuanLySpToiDa.TotalMilliseconds + 1);
        L($"Nghỉ ~{ms / 1000}s trước shop kế...");
        if (_nghiChoTest is not null)
        {
            await _nghiChoTest(ct).ConfigureAwait(false);
            return;
        }
        await Task.Delay(ms, ct).ConfigureAwait(false);
    }
}
