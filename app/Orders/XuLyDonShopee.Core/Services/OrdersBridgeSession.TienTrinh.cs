using System.Text.Json;
using XuLyDonShopee.Core.Models;

namespace XuLyDonShopee.Core.Services;

/// <summary>Một SP còn cần gắn video, do lệnh <c>videoList</c> trả về (mang trọn dữ liệu <c>VideoJob</c> nếu extension mới hỗ trợ).</summary>
public sealed record SpCanGanVideo(
    string Kind,
    string ProductId,
    string? Sku = null,
    string? Name = null,
    long? ItemIdGoc = null,
    long? Bytes = null,
    double? DurationSec = null)
{
    public const long TranBytesVideoPreplanned = 30L * 1024L * 1024L;
    public const long MaxSafeJsInt = 9_007_199_254_740_991L;

    public string KhoaSp => $"{(Kind == "draft" ? "draft" : "live")}:{ProductId}";

    public bool CoDuLieuPreplanned =>
        Kind is "live" or "draft"
        && !string.IsNullOrWhiteSpace(Sku)
        && ItemIdGoc is > 0 and <= MaxSafeJsInt
        && Bytes is > 0 and <= TranBytesVideoPreplanned
        && (DurationSec is null || (double.IsFinite(DurationSec.Value) && DurationSec.Value >= 0))
        && long.TryParse(ProductId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pid)
        && pid is > 0 and <= MaxSafeJsInt;
}

/// <summary>Gói kế hoạch gắn video đã nạp sẵn trong bộ đệm để gửi thẳng xuống extension (0 quét lại danh sách).</summary>
public sealed record KeHoachGanVideoPreplanned(long ShopId, string? ShopName, IReadOnlyList<SpCanGanVideo> Items);

/// <summary>Kết quả đếm SP cần gắn video của MỘT shop.</summary>
public sealed record KetQuaDemSpGanVideo(
    bool Ok,
    IReadOnlyList<SpCanGanVideo> Items,
    string? Loi,
    string? Loai,
    bool Captcha,
    int SoLoiDoc = 0,
    bool VePickerOk = true,
    long? ShopIdNumeric = null,
    string? ShopName = null,
    int? TongSpDangBan = null,
    int? SoBoQua = null);

/// <summary>Một SP trong kết quả gắn video (đã gắn / lỗi / bỏ qua).</summary>
public sealed record SpGanVideoKetQua(string Kind, string ProductId, string? LyDo = null)
{
    /// <summary>Khoá <c>kind:productId</c> khớp <c>itemIds</c> gửi xuống extension.</summary>
    public string KhoaSp => $"{(Kind == "draft" ? "draft" : "live")}:{ProductId}";

    /// <summary>Bỏ qua vì SP đã có video — tính xong, không giao lại.</summary>
    public bool LaDaCoVideo =>
        !string.IsNullOrWhiteSpace(LyDo)
        && LyDo.Contains("đã có video", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Kết quả gắn video MỘT shop trên phiên đang mở (không phóng lại Brave).</summary>
public sealed record KetQuaGanVideoMotShop(
    bool Ok,
    string TomTat,
    string? Loai,
    bool Captcha,
    IReadOnlyList<SpGanVideoKetQua> DaGan,
    IReadOnlyList<SpGanVideoKetQua> LoiSp,
    IReadOnlyList<SpGanVideoKetQua> BoQua,
    IReadOnlyList<SpGanVideoKetQua>? ChuaXacMinh = null,
    bool VePickerOk = true,
    bool CoDanhSach = false)
{
    public IReadOnlyList<SpGanVideoKetQua> ChuaXacMinhSp => ChuaXacMinh ?? Array.Empty<SpGanVideoKetQua>();

    public KetQuaQuanLySpMotShop ThanhMotShop(string shopLogin, string shopName)
        => new(shopLogin, shopName, Ok, TomTat, Loai);
}

/// <summary>Kết quả chạy MỘT shop trên phiên đang mở (Đồng bộ / Xoá bản nháp / Auto Upload nhiều tiến trình — không phóng lại Brave).</summary>
public sealed record KetQuaMotShopTrenPhien(
    KetQuaQuanLySpMotShop Mot,
    string? Loai,
    string? DungCaLuot,
    bool Captcha,
    bool VePickerOk);

public sealed partial class OrdersBridgeSession
{
    /// <summary>Chờ ngắn trước khi mở lại tab shop 1 lần khi vừa vào shop gặp ngay HTTP 403 ở <c>/api/selleraccount/shop_info/</c>.</summary>
    internal static readonly TimeSpan ChoThuLaiMoShop403 = TimeSpan.FromSeconds(3);

    /// <summary>PURE — lỗi HTTP 403 ngay ở bước đọc <c>shop_info</c> đầu tiên (thường do tab mới mở từ Subaccount chưa hoàn tất bắt tay <c>cnsc_shop_id</c>).</summary>
    internal static bool LaLoi403ShopInfo(string? loai, string? thongDiep)
        => loai == "forbidden"
           && !string.IsNullOrWhiteSpace(thongDiep)
           && thongDiep.Contains("/api/selleraccount/shop_info/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Đăng nhập, vào trang chọn shop, đọc danh sách shop. Không chạy việc trên shop.
    /// Dùng cho lượt nhiều tiến trình: cửa sổ chính đọc shop rồi đóng, worker kế thừa cookie.
    /// </summary>
    public async Task<(IReadOnlyList<ShopListItem> Shops, string? Loi, bool Captcha)> ChuanBiVaDocShopQuanLySpAsync(
        OrdersLoginParams login, string khoa, bool choPhepXoaNhap, CancellationToken ct = default)
    {
        if (login.KieuDangNhap == KieuDangNhap.VaoThang)
        {
            return (Array.Empty<ShopListItem>(), "Tài khoản \"vào thẳng banhang\" chỉ có MỘT shop — chưa hỗ trợ Quản lý SP theo list shop.", false);
        }

        _napProductMan = true;
        _appDriveKey = khoa;
        _choPhepXoaNhap = choPhepXoaNhap;
        _choPhepXoaLive = false;
        try
        {
            DatKieuDangNhap(login);
            var err = await LoginAndReachPickerAsync(login, ct).ConfigureAwait(false);
            if (_channel.CaptchaSeen)
            {
                return (Array.Empty<ShopListItem>(), "Rơi vào trang verify/captcha khi vào Seller Centre.", true);
            }
            if (err is not null)
            {
                return (Array.Empty<ShopListItem>(), err, false);
            }

            var shops = await DocShopQuanLySpCoThuLaiAsync(login, ct).ConfigureAwait(false);
            if (_channel.CaptchaSeen)
            {
                return (Array.Empty<ShopListItem>(), "Rơi vào trang verify/captcha khi đọc danh sách shop.", true);
            }
            return (shops, shops.Count == 0 ? "Không đọc được shop nào." : null, false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (Array.Empty<ShopListItem>(), ex.Message, _channel.CaptchaSeen);
        }
    }

    /// <summary>
    /// Vào một shop, lệnh <c>videoList</c> (không gắn gì): mọi SP còn cần gắn. Không cắt ở <c>maxPlanItems</c>.
    /// Khi có <paramref name="khiXacMinhShop"/>, chờ đọc <c>shop_info</c> ổn định (<see cref="XacMinhShopTruocXoaAsync"/>) trước khi gửi lệnh như lượt 1 tiến trình;
    /// nếu vẫn gặp HTTP 403 tạm ở <c>/api/selleraccount/shop_info/</c> thì đóng tab về picker, nghỉ ngắn rồi mở lại Chi tiết thử lại 1 lần.
    /// </summary>
    public async Task<KetQuaDemSpGanVideo> DemSpGanVideoMotShopAsync(
        ShopListItem shop,
        string khoa,
        CancellationToken ct = default,
        Action<string>? tienDo = null,
        Action<ShopListItem, string, string?>? khiXacMinhShop = null)
    {
        _napProductMan = true;
        _appDriveKey = khoa;
        KetQuaDemSpGanVideo kq = new(false, Array.Empty<SpCanGanVideo>(), "chưa chạy đếm SP", "other", false);
        var boQuaDongTab = false;
        var daGuiLenh = false;
        try
        {
            for (var lanThu = 0; lanThu < 2; lanThu++)
            {
                var token = TokenSellerAppCoNonce(shop.ShopId);
                string? shopIdDaXacMinh = null;
                var d = await MoChiTietShopAsync(_channel, shop.ShopId, false, ct).ConfigureAwait(false);
                if (_channel.CaptchaSeen || d == "captcha")
                {
                    boQuaDongTab = true;
                    kq = new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "rơi captcha khi mở Chi tiết shop", "captcha", true);
                    break;
                }

                if (khiXacMinhShop is not null)
                {
                    var xm = await XacMinhShopTruocXoaAsync(shop, ct).ConfigureAwait(false);
                    if (xm.Captcha || _channel.CaptchaSeen)
                    {
                        boQuaDongTab = true;
                        kq = new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), "rơi captcha khi xác minh shop", "captcha", true);
                        break;
                    }
                    if (xm.ShopId is not null)
                    {
                        shopIdDaXacMinh = xm.ShopId;
                        xm.GhiNhanShop(khiXacMinhShop, shop);
                    }
                    else
                    {
                        L($"[Gắn video — đếm SP] {shop.ShopName}: không xác minh chắc được shop ({xm.LyDo}) — KHÔNG ghi sp_shop_id, vẫn đếm.");
                    }
                }

                void GuiTienDo(string text)
                {
                    try { tienDo?.Invoke(text); } catch { /* tiến độ là phụ */ }
                }
                _channel.SellerAppTienDo = tienDo is null ? null : GuiTienDo;

                var tcs = _channel.ArmSellerApp(token);
                object lenhDem = shopIdDaXacMinh is not null
                    ? new { action = "sellerApp", token, viec = "videoList", khoa, shopId = shopIdDaXacMinh }
                    : new { action = "sellerApp", token, viec = "videoList", khoa };
                await _channel.SendAsync(lenhDem).ConfigureAwait(false);
                daGuiLenh = true;
                var json = await _channel.AwaitSellerAppAsync(tcs,
                    OrdersBridgeChannel.ChoChang.SellerAppImVideo, OrdersBridgeChannel.ChoChang.SellerAppTranVideo, ct,
                    hanNhan: HanNhanLenhQuanLySp).ConfigureAwait(false);
                daGuiLenh = false;

                var items = DocDanhSachSpVideoList(
                    json, out var ok, out var loi, out var loai, out var soLoiDoc,
                    out var shopIdNumeric, out var shopName, out var tongSpDangBan, out var soBoQua);
                if (shopIdNumeric is null
                    && long.TryParse(shopIdDaXacMinh, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var xmShopId)
                    && xmShopId > 0)
                {
                    shopIdNumeric = xmShopId;
                }
                if (_channel.CaptchaSeen || loai == "captcha")
                {
                    boQuaDongTab = true;
                    kq = new KetQuaDemSpGanVideo(false, items, loi ?? "captcha", "captcha", true, soLoiDoc,
                        ShopIdNumeric: shopIdNumeric, ShopName: shopName, TongSpDangBan: tongSpDangBan, SoBoQua: soBoQua);
                    break;
                }
                if (ok && soLoiDoc > 0)
                {
                    kq = new KetQuaDemSpGanVideo(false, items, loi ?? $"không đọc được thông tin {soLoiDoc} SP", loai ?? "other", false, soLoiDoc,
                        ShopIdNumeric: shopIdNumeric, ShopName: shopName, TongSpDangBan: tongSpDangBan, SoBoQua: soBoQua);
                    break;
                }
                kq = new KetQuaDemSpGanVideo(ok, items, loi, loai, false, soLoiDoc,
                    ShopIdNumeric: shopIdNumeric, ShopName: shopName, TongSpDangBan: tongSpDangBan, SoBoQua: soBoQua);

                if (lanThu == 0 && !kq.Ok && LaLoi403ShopInfo(kq.Loai, kq.Loi))
                {
                    _channel.SellerAppTienDo = null;
                    KetQuaVePicker veThu;
                    try { veThu = await _flow.DongTabShopAsync(ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch { veThu = KetQuaVePicker.PickerHong; }
                    if (veThu != KetQuaVePicker.VeDuoc)
                    {
                        return kq with { VePickerOk = false };
                    }
                    L($"[Gắn video — đếm SP] {shop.ShopName}: gặp HTTP 403 ở shop_info ngay sau khi mở tab — nghỉ ngắn rồi mở lại Chi tiết thử lại 1 lần...");
                    GuiTienDo("Tab shop chưa kịp chuyển quyền (403) — đang mở lại Chi tiết…");
                    await ChoQuanLySpAsync(ChoThuLaiMoShop403, ct).ConfigureAwait(false);
                    continue;
                }
                break;
            }
        }
        catch (OperationCanceledException)
        {
            if (daGuiLenh)
            {
                try { await GuiHuySellerAppAsync("videoList").ConfigureAwait(false); } catch { /* bỏ qua */ }
            }
            throw;
        }
        catch (ExtensionKhongNhanLenhException ex)
        {
            if (daGuiLenh)
            {
                try { await GuiHuySellerAppAsync("videoList").ConfigureAwait(false); } catch { /* bỏ qua */ }
            }
            kq = new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), ex.Message, "no-ext", false);
        }
        catch (Exception ex)
        {
            if (daGuiLenh)
            {
                try { await GuiHuySellerAppAsync("videoList").ConfigureAwait(false); } catch { /* bỏ qua */ }
            }
            kq = new KetQuaDemSpGanVideo(false, Array.Empty<SpCanGanVideo>(), ex.Message, "other", _channel.CaptchaSeen);
        }
        finally
        {
            _channel.SellerAppTienDo = null;
        }

        var vePickerOk = true;
        if (!boQuaDongTab)
        {
            try
            {
                var ve = await _flow.DongTabShopAsync(ct).ConfigureAwait(false);
                vePickerOk = ve == KetQuaVePicker.VeDuoc;
            }
            catch (OperationCanceledException) { throw; }
            catch { vePickerOk = false; }
        }
        return kq with { VePickerOk = vePickerOk };
    }

    /// <summary>
    /// Gắn video MỘT shop trên phiên ĐANG MỞ: không đăng nhập lại, không phóng Brave, không đọc lại list shop.
    /// Mở Chi tiết → (xác minh <c>shop_info</c> ổn định nếu có <paramref name="khiXacMinhShop"/>) → <c>sellerApp</c> video (kèm <paramref name="itemIds"/>) → chờ kết quả → về picker.
    /// <paramref name="khiDaGuiLenhGanVideo"/> gọi tối đa MỘT lần ngay sau <c>SendAsync</c>.
    /// Nếu chưa gắn SP nào mà gặp ngay HTTP 403 ở <c>/api/selleraccount/shop_info/</c> thì đóng tab về picker, nghỉ ngắn rồi mở lại Chi tiết thử lại 1 lần.
    /// </summary>
    public async Task<KetQuaGanVideoMotShop> GanVideoMotShopTrenPhienDangMoAsync(
        ShopListItem shop,
        string khoa,
        IReadOnlyList<string>? itemIds,
        CancellationToken ct = default,
        Action<string>? tienDo = null,
        Action? khiDaGuiLenhGanVideo = null,
        bool canHanNhanLenh = false,
        Action<ShopListItem, string, string?>? khiXacMinhShop = null,
        bool skipSync = false,
        KeHoachGanVideoPreplanned? preplanned = null)
    {
        _napProductMan = true;
        _appDriveKey = khoa;
        var trong = Array.Empty<SpGanVideoKetQua>();
        KetQuaGanVideoMotShop Loi(string tomTat, string? loai, bool captcha)
            => new(false, tomTat, loai, captcha, trong, trong, trong);

        var daGuiLenh = false;
        var daGoiMocGan = false;
        var boQuaDongTab = false;
        KetQuaGanVideoMotShop kq = Loi("chưa chạy gắn video", "other", false);

        try
        {
            for (var lanThu = 0; lanThu < 2; lanThu++)
            {
                var token = TokenSellerAppCoNonce(shop.ShopId);
                string? shopIdDaXacMinh = null;
                var d = await MoChiTietShopAsync(_channel, shop.ShopId, false, ct).ConfigureAwait(false);
                if (_channel.CaptchaSeen || d == "captcha")
                {
                    boQuaDongTab = true;
                    kq = Loi("rơi captcha khi mở Chi tiết shop", "captcha", true);
                    break;
                }

                void GuiTienDo(string text)
                {
                    try { tienDo?.Invoke(text); } catch { /* tiến độ là phụ */ }
                }
                _channel.SellerAppTienDo = tienDo is null ? null : GuiTienDo;
                GuiTienDo(lanThu == 0 ? "Đang mở shop..." : "Đang mở lại shop...");

                if (khiXacMinhShop is not null)
                {
                    var xm = await XacMinhShopTruocXoaAsync(shop, ct).ConfigureAwait(false);
                    if (xm.Captcha || _channel.CaptchaSeen)
                    {
                        boQuaDongTab = true;
                        kq = Loi("rơi captcha khi xác minh shop", "captcha", true);
                        break;
                    }
                    if (xm.ShopId is not null)
                    {
                        shopIdDaXacMinh = xm.ShopId;
                        xm.GhiNhanShop(khiXacMinhShop, shop);
                    }
                    else
                    {
                        L($"[Gắn video] {shop.ShopName}: không xác minh chắc được shop ({xm.LyDo}) — KHÔNG ghi sp_shop_id, vẫn gắn.");
                    }
                }

                var tcs = _channel.ArmSellerApp(token);
                var coIds = itemIds is { Count: > 0 };
                var coPreplanned = preplanned is { ShopId: > 0 and <= SpCanGanVideo.MaxSafeJsInt, Items.Count: > 0 }
                    && preplanned.Items.All(it => it.CoDuLieuPreplanned);
                if (coPreplanned
                    && shopIdDaXacMinh is not null
                    && long.TryParse(shopIdDaXacMinh, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var xmId)
                    && xmId != preplanned!.ShopId)
                {
                    L($"[Gắn video] {shop.ShopName}: bỏ gói preplanned vì lệch shopId (bộ đệm {preplanned.ShopId}, shop_info {xmId}) — dùng đường itemIds.");
                    coPreplanned = false;
                }
                var goiLenh = new Dictionary<string, object?>
                {
                    ["action"] = "sellerApp",
                    ["token"] = token,
                    ["viec"] = "video",
                    ["khoa"] = khoa,
                };
                if (shopIdDaXacMinh is not null) goiLenh["shopId"] = shopIdDaXacMinh;
                if (coIds) goiLenh["itemIds"] = itemIds;
                if (skipSync) goiLenh["skipSync"] = true;
                if (coPreplanned)
                {
                    goiLenh["preplanned"] = new
                    {
                        shopId = preplanned!.ShopId,
                        shopName = !string.IsNullOrWhiteSpace(preplanned.ShopName) ? preplanned.ShopName : (shop.ShopName ?? ""),
                        items = preplanned.Items.Select(it => new
                        {
                            kind = it.Kind == "draft" ? "draft" : "live",
                            productId = long.Parse(it.ProductId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture),
                            sku = it.Sku!.Trim(),
                            name = it.Name ?? "",
                            itemIdGoc = it.ItemIdGoc!.Value,
                            bytes = it.Bytes!.Value,
                            durationSec = it.DurationSec,
                        }).ToList(),
                    };
                }
                object lenh = goiLenh;
                await _channel.SendAsync(lenh).ConfigureAwait(false);
                daGuiLenh = true;
                if (!daGoiMocGan)
                {
                    daGoiMocGan = true;
                    try { khiDaGuiLenhGanVideo?.Invoke(); } catch { /* mốc mở tiến trình sau là phụ */ }
                }

                var json = await _channel.AwaitSellerAppAsync(tcs,
                    OrdersBridgeChannel.ChoChang.SellerAppImVideo, OrdersBridgeChannel.ChoChang.SellerAppTranVideo, ct,
                    hanNhan: canHanNhanLenh ? HanNhanLenhQuanLySp : null).ConfigureAwait(false);
                daGuiLenh = false;

                kq = DocKetQuaGanVideoMotShop(json);
                if (_channel.CaptchaSeen || kq.Loai == "captcha" || kq.Captcha)
                {
                    boQuaDongTab = true;
                    kq = kq with { Ok = false, Loai = "captcha", Captcha = true, TomTat = string.IsNullOrWhiteSpace(kq.TomTat) ? "captcha" : kq.TomTat };
                    break;
                }

                if (lanThu == 0 && !kq.Ok && kq.DaGan.Count == 0 && LaLoi403ShopInfo(kq.Loai, kq.TomTat))
                {
                    _channel.SellerAppTienDo = null;
                    KetQuaVePicker veThu;
                    try { veThu = await _flow.DongTabShopAsync(ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch { veThu = KetQuaVePicker.PickerHong; }
                    if (veThu != KetQuaVePicker.VeDuoc)
                    {
                        return kq with { VePickerOk = false };
                    }
                    L($"[Gắn video] {shop.ShopName}: gặp HTTP 403 ở shop_info ngay sau khi mở tab — nghỉ ngắn rồi mở lại Chi tiết thử lại 1 lần...");
                    GuiTienDo("Tab shop chưa kịp chuyển quyền (403) — đang mở lại Chi tiết…");
                    await ChoQuanLySpAsync(ChoThuLaiMoShop403, ct).ConfigureAwait(false);
                    continue;
                }
                break;
            }
        }
        catch (OperationCanceledException)
        {
            if (daGuiLenh)
            {
                try { await GuiHuySellerAppAsync("video").ConfigureAwait(false); } catch { /* bỏ qua */ }
            }
            throw;
        }
        catch (ExtensionKhongNhanLenhException ex)
        {
            if (daGuiLenh)
            {
                try { await GuiHuySellerAppAsync("video").ConfigureAwait(false); } catch { /* bỏ qua */ }
            }
            kq = Loi(ex.Message, "no-ext", false);
        }
        catch (Exception ex)
        {
            if (daGuiLenh)
            {
                try { await GuiHuySellerAppAsync("video").ConfigureAwait(false); } catch { /* bỏ qua */ }
            }
            kq = Loi(ex.Message, "other", _channel.CaptchaSeen);
        }
        finally
        {
            _channel.SellerAppTienDo = null;
        }

        var vePickerOk = true;
        if (!boQuaDongTab)
        {
            try
            {
                var ve = await _flow.DongTabShopAsync(ct).ConfigureAwait(false);
                vePickerOk = ve == KetQuaVePicker.VeDuoc;
            }
            catch (OperationCanceledException) { throw; }
            catch { vePickerOk = false; }
        }
        return kq with { VePickerOk = vePickerOk };
    }

    /// <summary>Token lệnh sellerApp: shopId + nonce, gói muộn của shop trước không khớp chặng đang chờ.</summary>
    internal static string TokenSellerAppCoNonce(string shopId)
        => shopId + ":" + Guid.NewGuid().ToString("N");

    /// <summary>Nghỉ giữa shop cho worker: mỗi lần gọi chỉ một shop nên vòng Core không nghỉ sau shop cuối.</summary>
    public Task NghiGiuaShopQuanLySpChoWorkerAsync(ViecQuanLySp viec, CancellationToken ct)
        => NghiGiuaShopQuanLySpAsync(viec, ct);

    /// <summary>
    /// Chạy MỘT shop (Đồng bộ / Xoá bản nháp / Auto Upload 4 bước) trên phiên ĐANG MỞ ở trang chọn shop:
    /// không đăng nhập lại, không phóng lại Brave, không đọc lại list shop.
    /// Mở Chi tiết → xác minh → thực thi việc → đóng tab về picker.
    /// </summary>
    public async Task<KetQuaMotShopTrenPhien> ChayMotShopTrenPhienDangMoAsync(
        ShopListItem shop,
        ViecQuanLySp viec,
        string khoa,
        AutoUploadShopPipeline? uploadPipeline = null,
        Action<TienDoQuanLySp>? tienDo = null,
        Action<ShopListItem, string, string?>? khiXacMinhShop = null,
        bool canHanNhanLenh = false,
        CancellationToken ct = default)
    {
        _napProductMan = true;
        _appDriveKey = khoa;
        _choPhepXoaNhap = viec == ViecQuanLySp.XoaNhap;
        _choPhepXoaLive = false;
        KetCucMotShopQlsp kc;
        try
        {
            kc = await ChayMotShopQuanLySpAsync(
                new[] { shop }, 0, laThuLai: false, viec, khoa, viec.TenViec(),
                tienDo, khiXacMinhShop, mucTieuXoaLive: null, fileUploadTheoShop: null,
                uploadPipeline, ct, khiDaGuiLenhGanVideo: null,
                dungNonceToken: true, canHanNhanLenhOverride: canHanNhanLenh).ConfigureAwait(false);
        }
        finally
        {
            _channel.SellerAppTienDo = null;
        }

        var captcha = kc.BoQuaDongTab || kc.Loai == "captcha" || _channel.CaptchaSeen;
        var vePickerOk = true;
        if (!kc.BoQuaDongTab)
        {
            try
            {
                var ve = await _flow.DongTabShopAsync(ct).ConfigureAwait(false);
                vePickerOk = ve == KetQuaVePicker.VeDuoc;
            }
            catch (OperationCanceledException) { throw; }
            catch { vePickerOk = false; }
        }
        return new KetQuaMotShopTrenPhien(kc.Mot, kc.Loai, kc.DungCaLuot, captcha, vePickerOk);
    }

    /// <summary>PURE — đọc mảng <c>items</c> của gói <c>videoList</c>. Thiếu <c>items</c> khi ok là lỗi.</summary>
    internal static IReadOnlyList<SpCanGanVideo> DocDanhSachSpVideoList(string? json, out bool ok, out string? loi, out string? loai)
        => DocDanhSachSpVideoList(json, out ok, out loi, out loai, out _, out _, out _, out _, out _);

    internal static IReadOnlyList<SpCanGanVideo> DocDanhSachSpVideoList(string? json, out bool ok, out string? loi, out string? loai, out int soLoiDoc)
        => DocDanhSachSpVideoList(json, out ok, out loi, out loai, out soLoiDoc, out _, out _, out _, out _);

    internal static IReadOnlyList<SpCanGanVideo> DocDanhSachSpVideoList(
        string? json,
        out bool ok,
        out string? loi,
        out string? loai,
        out int soLoiDoc,
        out long? shopIdNumeric,
        out string? shopName,
        out int? tongSpDangBan,
        out int? soBoQua)
    {
        ok = false;
        loi = null;
        loai = null;
        soLoiDoc = 0;
        shopIdNumeric = null;
        shopName = null;
        tongSpDangBan = null;
        soBoQua = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            loi = "extension không trả kết quả";
            return Array.Empty<SpCanGanVideo>();
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            ok = r.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
            if (r.TryGetProperty("soLoiDoc", out var sld) && sld.ValueKind == JsonValueKind.Number && sld.TryGetInt32(out var nDoc))
                soLoiDoc = nDoc;
            shopIdNumeric = DocLongDuong(r, "shopId");
            if (r.TryGetProperty("shopName", out var sn) && sn.ValueKind == JsonValueKind.String)
                shopName = sn.GetString();
            if (r.TryGetProperty("totalLiveCount", out var tlc) && tlc.ValueKind == JsonValueKind.Number && tlc.TryGetInt32(out var nLive) && nLive >= 0)
                tongSpDangBan = nLive;
            if (r.TryGetProperty("skippedCount", out var sc) && sc.ValueKind == JsonValueKind.Number && sc.TryGetInt32(out var nSkip) && nSkip >= 0)
                soBoQua = nSkip;
            if (!ok)
            {
                loi = r.TryGetProperty("tomTat", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : "không đếm được SP";
                if (r.TryGetProperty("loai", out var l) && l.ValueKind == JsonValueKind.String) loai = l.GetString();
                loai = PhanLoaiTheoTomTat(loai, loi ?? "");
                return Array.Empty<SpCanGanVideo>();
            }
            if (!r.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                ok = false;
                loi = "đếm SP không trả danh sách";
                loai = "other";
                return Array.Empty<SpCanGanVideo>();
            }
            var ds = new List<SpCanGanVideo>();
            foreach (var el in arr.EnumerateArray())
            {
                var kind = el.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() ?? "live" : "live";
                string? pid = null;
                if (el.TryGetProperty("productId", out var p))
                {
                    pid = p.ValueKind == JsonValueKind.String ? p.GetString()
                        : p.ValueKind == JsonValueKind.Number ? p.GetRawText() : null;
                }
                if (string.IsNullOrWhiteSpace(pid)) continue;
                var sku = el.TryGetProperty("sku", out var skuEl) && skuEl.ValueKind == JsonValueKind.String ? skuEl.GetString()?.Trim() : null;
                if (string.IsNullOrEmpty(sku)) sku = null;
                var name = el.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String ? nameEl.GetString() : null;
                var itemIdGoc = DocLongDuong(el, "itemIdGoc");
                var bytes = DocLongDuong(el, "bytes");
                double? durationSec = null;
                if (el.TryGetProperty("durationSec", out var durEl) && durEl.ValueKind == JsonValueKind.Number && durEl.TryGetDouble(out var dVal) && double.IsFinite(dVal))
                    durationSec = dVal;
                ds.Add(new SpCanGanVideo(kind == "draft" ? "draft" : "live", pid!, sku, name, itemIdGoc, bytes, durationSec));
            }
            return ds;
        }
        catch (JsonException)
        {
            loi = "extension trả kết quả không đọc được";
            return Array.Empty<SpCanGanVideo>();
        }
    }

    private static long? DocLongDuong(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n) && n > 0) return n;
        if (el.ValueKind == JsonValueKind.String
            && long.TryParse(el.GetString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var s)
            && s > 0)
            return s;
        return null;
    }

    /// <summary>PURE — đọc gói <c>sellerAppKetQua</c> của việc video, gồm danh sách SP đã gắn / lỗi / bỏ qua nếu extension gửi.</summary>
    internal static KetQuaGanVideoMotShop DocKetQuaGanVideoMotShop(string? json)
    {
        var trong = Array.Empty<SpGanVideoKetQua>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return new KetQuaGanVideoMotShop(false, "extension không trả kết quả", "other", false, trong, trong, trong);
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var ok = r.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
            var tomTat = r.TryGetProperty("tomTat", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty;
            string? loai = null;
            if (!ok && r.TryGetProperty("loai", out var l) && l.ValueKind == JsonValueKind.String) loai = l.GetString();
            if (tomTat.Length == 0) tomTat = ok ? "xong" : "không rõ lý do";
            if (!ok) loai = PhanLoaiTheoTomTat(loai, tomTat);
            var captcha = loai == "captcha";
            var daGan = DocDanhSachSpGanVideo(r, "attachedItems", "daGan");
            var loiSp = DocDanhSachSpGanVideo(r, "failedItems", "loiSp");
            var boQua = DocDanhSachSpGanVideo(r, "skippedItems", "boQua");
            var chuaXacMinh = DocDanhSachSpGanVideo(r, "unverifiedItems", "chuaXacMinh");
            var coDanhSach = CoMangSp(r, "attachedItems", "daGan")
                || CoMangSp(r, "failedItems", "loiSp")
                || CoMangSp(r, "skippedItems", "boQua")
                || CoMangSp(r, "unverifiedItems", "chuaXacMinh");
            return new KetQuaGanVideoMotShop(ok, tomTat, ok ? null : loai, captcha, daGan, loiSp, boQua, chuaXacMinh, CoDanhSach: coDanhSach);
        }
        catch (JsonException)
        {
            return new KetQuaGanVideoMotShop(false, "extension trả kết quả không đọc được", "other", false, trong, trong, trong);
        }
    }

    private static bool CoMangSp(JsonElement r, params string[] ten)
    {
        foreach (var n in ten)
        {
            if (r.TryGetProperty(n, out var arr) && arr.ValueKind == JsonValueKind.Array) return true;
        }
        return false;
    }

    private static IReadOnlyList<SpGanVideoKetQua> DocDanhSachSpGanVideo(JsonElement r, params string[] ten)
    {
        JsonElement arr = default;
        var thay = false;
        foreach (var n in ten)
        {
            if (r.TryGetProperty(n, out arr) && arr.ValueKind == JsonValueKind.Array) { thay = true; break; }
        }
        if (!thay) return Array.Empty<SpGanVideoKetQua>();
        var ds = new List<SpGanVideoKetQua>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString() ?? "";
                var cat = s.IndexOf(':');
                if (cat <= 0 || cat >= s.Length - 1) continue;
                ds.Add(new SpGanVideoKetQua(s[..cat] == "draft" ? "draft" : "live", s[(cat + 1)..]));
                continue;
            }
            if (el.ValueKind != JsonValueKind.Object) continue;
            var kind = el.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() ?? "live" : "live";
            string? pid = null;
            if (el.TryGetProperty("productId", out var p))
            {
                pid = p.ValueKind == JsonValueKind.String ? p.GetString()
                    : p.ValueKind == JsonValueKind.Number ? p.GetRawText() : null;
            }
            if (string.IsNullOrWhiteSpace(pid) && el.TryGetProperty("id", out var idEl))
            {
                pid = idEl.ValueKind == JsonValueKind.String ? idEl.GetString()
                    : idEl.ValueKind == JsonValueKind.Number ? idEl.GetRawText() : null;
            }
            if (string.IsNullOrWhiteSpace(pid)) continue;
            string? lyDo = null;
            if (el.TryGetProperty("reason", out var rs) && rs.ValueKind == JsonValueKind.String) lyDo = rs.GetString();
            else if (el.TryGetProperty("lyDo", out var ld) && ld.ValueKind == JsonValueKind.String) lyDo = ld.GetString();
            ds.Add(new SpGanVideoKetQua(kind == "draft" ? "draft" : "live", pid!, lyDo));
        }
        return ds;
    }
}
