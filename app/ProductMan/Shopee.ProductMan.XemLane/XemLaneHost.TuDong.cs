using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace Shopee.ProductMan.XemLane;

/// <summary>
/// <b>"Tự động Product Man"</b> của host làn Xem (ribbon Product Man → nhóm "Tự động") — Đồng bộ SP / Gắn video / Xoá bản nháp lần lượt từng shop của tài khoản được chọn qua CỬA SỔ XEM
/// (plans/2026-12-09-quan-ly-sp-qua-cua-so-xem.md, plans/2026-12-10-auto-product-man-ribbon.md): đóng cửa sổ xem cũ → chờ lượt xem cũ thoát hẳn → mở lại list shop trên hồ sơ xem → vòng shop
/// (<see cref="OrdersBridgeSession.ChayQuanLySpMoiShopAsync"/>). Không dừng check đơn, không mượn hồ sơ chính, không xin khoá xuyên máy.
/// </summary>
public sealed partial class XemLaneHost
{
    /// <summary>Trạng thái (không giao diện) của lượt tự động đang / vừa chạy; null = chưa chạy lượt nào. Tiến độ + kết quả từng shop + tổng kết đi vào log Product Man (<see cref="NhatKyTuDong"/>), KHÔNG còn cửa sổ tiến độ.</summary>
    private LuotTuDong? _luotTuDong;

    /// <summary>Lượt tự động hiện có (chỉ để test soi).</summary>
    internal LuotTuDong? LuotTuDongHienTai => _luotTuDong;

    /// <summary>
    /// CHỖ NỐI TEST (bản CŨ, giữ chữ ký vì nhiều test gán nó): thân việc Quản lý SP trên phiên cầu nối làn Xem, KHÔNG nhận hàm chọn shop theo vòng.
    /// Mặc định <c>null</c> ⇒ host dùng <see cref="ThanQuanLySpTheoVong"/> (đường thật: phóng Brave, chạy extension). Gán khác null ⇒ thân giả chạy thay, bỏ qua phần chọn shop theo vòng
    /// (kết quả từng shop vẫn được ghi vào vòng). Test PHẢI thay một trong hai bằng bản giả.
    /// Tham số: phiên, login, việc, khoá điều khiển, callback tiến độ, callback kết quả từng shop, token huỷ.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ViecQuanLySp, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, CancellationToken, Task<KetQuaQuanLySp>>? ThanQuanLySp { get; set; }

    /// <summary>
    /// CHỖ NỐI TEST (mặc định = đường THẬT): như <see cref="ThanQuanLySp"/> nhưng có thêm hàm chọn shop theo vòng (<c>chonShop</c> — null với việc không có vòng) mà thân PHẢI truyền xuống
    /// <see cref="OrdersBridgeSession.ChayQuanLySpMoiShopAsync"/>. Test vòng thay bằng bản giả áp <c>chonShop</c> lên danh sách shop giả (test <c>MacDinhTruyenChonShopXuongCore</c> khoá nguồn mặc định).
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, ViecQuanLySp, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, Func<IReadOnlyList<ShopListItem>, IReadOnlyList<ShopListItem>>?, CancellationToken, Task<KetQuaQuanLySp>> ThanQuanLySpTheoVong { get; set; }
        = (phien, login, viec, khoa, tienDo, khiXong, khiXacMinh, chonShop, ct) => phien.ChayQuanLySpMoiShopAsync(login, viec, khoa, tienDo, ct, khiXong, khiXacMinh, chonShop: chonShop);

    // ═════════ Vòng chạy tiếp (plans/2026-12-11-tu-dong-chay-tiep-theo-vong.md) ═════════

    private KhoVongTuDong? _khoVong;

    private KhoVongTuDong KhoVong => LazyInitializer.EnsureInitialized(ref _khoVong, () => new KhoVongTuDong(() => _svc.ThuMucTrangThai, m => Log(null, m)))!;

    /// <summary>CHỖ NỐI TEST: đồng hồ của vòng (UTC) — giờ bắt đầu vòng.</summary>
    internal Func<DateTime> GioVongTuDong { get; set; } = () => DateTime.UtcNow;

    /// <summary>Vòng đang dở của (tài khoản, việc) — bản sao (test soi); null = chưa có vòng. <c>DaXong</c> = các shop ĐÃ TỚI LƯỢT (<c>Ok</c>, hoặc Shopee từ chối 429/403 — xem <see cref="VongTuDong.TinhLaDaToiLuot"/>; lỗi thường không tính).</summary>
    internal VongDo? VongDangDo(long accountId, ViecQuanLySp viec) => KhoVong.Doc(accountId, viec);

    /// <summary>Kho vòng của host (test soi / giả lập lỗi ghi tệp).</summary>
    internal KhoVongTuDong KhoVongChoTest => KhoVong;

    /// <summary>Hàm chọn shop của lượt (truyền xuống Core): đọc vòng, bỏ shop đã tới lượt, ghi dòng log đầu lượt, mở (và ghi) vòng mới nếu cần.</summary>
    private VongTuDong.KetQuaChon ChonShopChoVong(long accountId, string email, ViecQuanLySp viec, IReadOnlyList<ShopListItem> shops)
    {
        var chon = VongTuDong.ChonVaGhiVong(KhoVong, accountId, viec, shops, GioVongTuDong(), out var dong);
        Log(email, "[Tự động Product Man] " + dong);
        return chon;
    }

    /// <summary>Lượt có đánh dấu thêm shop nào (không kể shop gây dừng, vì nó bị bỏ dấu cuối lượt) không.</summary>
    private static bool DaDanhDauThem(HashSet<string> daDanhDau, string? shopGayDung)
    {
        lock (daDanhDau) { return daDanhDau.Any(k => !string.Equals(k, shopGayDung, StringComparison.Ordinal)); }
    }

    /// <summary>
    /// Cuối lượt có vòng: <paramref name="shopGayDung"/> (shop mà KẾT QUẢ làm dừng cả lượt — từ <see cref="KetQuaQuanLySp.ShopGayDung"/>, hoặc <c>OrdersBridgeSession.ShopGayDungLuotNay</c> khi lượt bị huỷ) được bỏ khỏi các shop đã tới lượt — lượt sau bắt đầu lại ở đó.
    /// Chốt chống kẹt: lượt DỪNG SỚM (LyDoDung / Loi / captcha, có hay không shop gây dừng; người dùng Dừng thì không) mà không đánh dấu thêm shop nào (<paramref name="daDanhDauThem"/> = false) tăng bộ đếm; tới <see cref="VongTuDong.NguongKetVong"/> thì kết thúc vòng.
    /// <paramref name="ketThuc"/> (theo <see cref="VongTuDong.QuyetDinhSauLuot"/>): hết vòng thì xoá trạng thái. Còn dở: số "còn N shop" lấy từ CHÍNH hàm chọn shop của lượt sau (<see cref="VongTuDong.ChonShopTheoVong"/>),
    /// nên luôn khớp dòng đầu lượt sau; nếu hàm đó cho "vòng mới" thì cũng xoá trạng thái (đúng như câu log). <paramref name="kq"/> null khi lượt bị huỷ.
    /// </summary>
    private void KetThucLuotVong(long accountId, string email, ViecQuanLySp viec, IReadOnlyList<ShopListItem> shopHienCo, bool ketThuc, string? shopGayDung, bool daDanhDauThem, KetQuaQuanLySp? kq, bool nguoiDungHuy = false)
        => Log(email, "[Tự động Product Man] " + VongTuDong.KetThucLuot(KhoVong, accountId, viec, shopHienCo, ketThuc, shopGayDung, daDanhDauThem, kq, nguoiDungHuy));


    /// <summary>
    /// CHỖ NỐI TEST: thân việc "Xoá SP đang bán" (có thêm bảng mục tiêu: nhãn shop picker → shop_id Shopee của yêu cầu xoá). Tách riêng khỏi <see cref="ThanQuanLySp"/> để không đổi chữ ký cũ.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, IReadOnlyDictionary<string, string>, CancellationToken, Task<KetQuaQuanLySp>> ThanXoaSpDangBan { get; set; }
        = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) => phien.ChayQuanLySpMoiShopAsync(login, ViecQuanLySp.XoaSpDangBan, khoa, tienDo, ct, khiXong, khiXacMinh, mucTieu);

    /// <summary>
    /// Chuẩn bị lượt tự động cho tài khoản <paramref name="accountId"/> (ribbon Product Man chọn tài khoản trong ô chọn): kiểm tài khoản còn, không có lượt khác đang chạy, tài khoản không "vào thẳng banhang" (chỉ có MỘT shop, chưa hỗ trợ — như KM / Combo / Flash).
    /// Trả <c>null</c> = sẵn sàng; khác null = lý do KHÔNG chạy (đã ghi log Product Man + trạng thái).
    /// </summary>
    internal string? ChuanBiLuotTuDong(long accountId)
    {
        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            // Tài khoản đã chọn ở ô chọn không còn (bị xoá sau khi chọn): TỪ CHỐI rõ ràng.
            Log(null, "[Tự động Product Man] " + KhongConTaiKhoan);
            DatTrangThai(KhongConTaiKhoan);
            return KhongConTaiKhoan;
        }
        var email = acc.Email;

        if (_luotTuDong is { DangChay: true } dangChay)
        {
            if (dangChay.AccountId != accountId)
            {
                var cau = $"Tự động Product Man đang chạy cho tài khoản {dangChay.TenTaiKhoan} — đợi xong hoặc bấm Dừng.";
                Log(null, "[Tự động Product Man] " + cau);
                DatTrangThai(cau);
                return cau;
            }
            return null;
        }

        if (VaoThangBanHang.CauChanTinhNang(acc.KieuDangNhap, "Tự động Product Man") is { } cauChan)
        {
            Log(email, cauChan);
            DatTrangThai(cauChan);
            return cauChan;
        }

        if (_luotTuDong is null || _luotTuDong.AccountId != accountId)
        {
            _luotTuDong = new LuotTuDong(accountId, email);
        }
        return null;
    }

    /// <summary>Có lượt tự động nào đang chạy (kể cả lúc còn chờ lượt xem cũ thoát)?</summary>
    public bool DangChayTuDong => _luotTuDong is { DangChay: true };

    /// <summary>
    /// Đường vào của ribbon Product Man: chạy MỘT việc tự động cho tài khoản. Một lượt một lúc: đang có lượt ⇒ không chạy, trả câu lý do. <paramref name="ct"/> huỷ ⇒ đường Dừng sẵn có.
    /// Trả (đã chạy?, câu tổng kết / lý do).
    /// </summary>
    public async Task<(bool DaChay, string Cau)> ChayTuDongAsync(long accountId, ViecQuanLySp viec, CancellationToken ct = default, Action<string>? tienDo = null)
    {
        if (_luotTuDong is { DangChay: true } dang)
        {
            var cau = $"Đang chạy {(dang.ViecHienTai?.TenViec() ?? "một việc tự động")} cho tài khoản {dang.TenTaiKhoan} — chỉ chạy một lượt một lúc; đợi xong hoặc bấm Dừng.";
            Log(null, "[Tự động Product Man] " + cau);
            DatTrangThai(cau);
            return (false, cau);
        }
        if (ct.IsCancellationRequested) { return (false, "Đã dừng — chưa chạy gì."); }
        var loi = ChuanBiLuotTuDong(accountId);
        if (loi is not null) { return (false, loi); }

        using var dangKy = ct.Register(DungQuanLySp);
        _tienDoTuDong = tienDo;
        string? tongKet;
        try { tongKet = await ChayQuanLySpAsync(accountId, viec); }
        finally { _tienDoTuDong = null; }
        return (true, tongKet ?? string.Empty);
    }

    /// <summary>"Đóng list shop" của ribbon: đóng cửa sổ xem (Brave của list shop) và huỷ lượt tự động đang chạy nếu có (nó chạy NGAY trên cửa sổ đó nên không thể ở lại).</summary>
    public void DongListShop()
    {
        DungCoChoXoaLive();   // đang giữa lượt xoá SP đang bán thì chờ extension báo kết thúc rồi mới đóng; còn lại đóng ngay
        Log(EmailCua(null), CauDaDongCuaSoXem);
    }

    /// <summary>Câu báo đã đóng cửa sổ list shop.</summary>
    internal const string CauDaDongCuaSoXem = "Đã đóng cửa sổ list shop.";

    /// <summary>Nút "Dừng" của ribbon: huỷ lượt qua đường đóng cửa sổ xem sẵn có (huỷ token + giết Brave của hồ sơ xem). Không đụng ngăn chính.</summary>
    internal void DungQuanLySp() => DungCoChoXoaLive();

    /// <summary>Nơi nhận câu tiến độ THẬT của lượt đang chạy (ribbon Product Man); null = không ai nghe.</summary>
    private Action<string>? _tienDoTuDong;

    /// <summary>PURE — dòng picker được xác minh CHỈ theo tên (shop_id của dòng khác shop_id đọc từ shop_info) ⇒ ghi sp_shop_id phải kiểm tên duy nhất.</summary>
    internal static bool KhopChiTheoTen(ShopListItem dong, string spShopId)
        => !string.Equals(dong.ShopId?.Trim(), spShopId?.Trim(), StringComparison.Ordinal);

    /// <summary>PURE — một câu tiến độ ngắn cho ribbon từ <see cref="TienDoQuanLySp"/>.</summary>
    internal static string ChuTienDoTuDong(TienDoQuanLySp p) => $"[{p.ShopSo}/{p.TongShop}] {p.ShopName}: {p.Text}";

    /// <summary>Token riêng của lượt Quản lý SP đang chạy (kể cả lúc còn CHỜ lượt xem cũ thoát — chưa có khung xem nào mang token). Null = không có lượt.</summary>
    private CancellationTokenSource? _quanLySpCts;
    private long? _quanLySpAccountId;

    /// <summary>
    /// Huỷ lượt Quản lý SP (nếu có; <paramref name="accountId"/> khác null ⇒ chỉ khi nó là của tài khoản đó). Mọi đường Dừng của Product Man (nút Dừng của ribbon, "Đóng list shop", thoát app, guard hồ sơ) gọi vào đây (check đơn KHÔNG còn gọi):
    /// riêng <see cref="DongCuaSoHoSoXem"/> không đủ vì lượt còn đang CHỜ lượt xem cũ thoát thì chưa có token / cửa sổ nào để huỷ.
    /// </summary>
    internal void HuyQuanLySp(long? accountId = null)
    {
        var cts = _quanLySpCts;
        if (cts is null) { return; }
        if (accountId is long id && _quanLySpAccountId != id) { return; }
        try { cts.Cancel(); } catch { /* bỏ qua */ }
        // Khung xem đang mang lượt của ta (Brave có thể đang phóng): huỷ token khung để nó giết Brave thay vì giữ làm cửa sổ để lại.
        try { _xemCts?.Cancel(); } catch { /* bỏ qua */ }
    }

    /// <summary>
    /// Chạy MỘT việc Quản lý SP cho tài khoản <paramref name="accountId"/> (phải đã <see cref="ChuanBiLuotTuDong"/>). Không ném.
    /// </summary>
    internal async Task<string?> ChayQuanLySpAsync(long accountId, ViecQuanLySp viec, IReadOnlyDictionary<string, string>? mucTieuXoaLive = null)
    {
        var vm = _luotTuDong;
        if (vm is null || vm.AccountId != accountId)
        {
            // Lượt chưa chuẩn bị / của tài khoản khác: nói rõ thay vì im lặng không làm gì.
            var cau = "Lượt Tự động Product Man này thuộc tài khoản khác với tài khoản đang chọn — bấm lại nút trên ribbon Product Man.";
            DatTrangThai(cau);
            Log(EmailCua(accountId), "[Tự động Product Man] " + cau);
            return cau;
        }
        if (vm.DangChay)
        {
            return null;
        }

        var acc = _svc.GetAccount(accountId);
        if (acc is null)
        {
            Log(null, "[Tự động Product Man] " + KhongConTaiKhoan);
            DatTrangThai(KhongConTaiKhoan);
            return KhongConTaiKhoan;
        }
        var email = acc.Email;
        var ten = viec.TenViec();
        vm.BatDau(viec);
        _viecDangChay = viec;
        Log(email, $"[Tự động Product Man] {ten}: đóng cửa sổ xem cũ (nếu có), mở lại list shop rồi chạy lần lượt từng shop.", vaoLogProductMan: false);   // dòng mở lượt vào log Product Man là cauBatDau bên dưới (một lần)

        string? cauCuoi = null;
        var moChoXoaNhap = false;       // đã gọi khung xem cho lượt Xoá bản nháp / Xoá SP đang bán (cửa sổ sinh ra mang cờ xoá ⇒ phải đóng khi xong)
        var khungDangBan = false;       // khung từ chối vì lượt xem KHÁC đang chạy / không có tài khoản (cửa sổ đó không phải của ta ⇒ không đóng)
        using var cts = new CancellationTokenSource();
        _quanLySpCts = cts;
        _quanLySpAccountId = accountId;
        try
        {
            // Đóng cửa sổ xem cũ (kể cả của "Mở list shop") và CHỜ lượt xem cũ thoát hẳn: mở lượt mới khi lượt cũ còn trong `finally` sẽ bị trả DangBan.
            DongCuaSoHoSoXem();
            var thoat = await ChoLuotXemThoatAsync(cts.Token);
            if (cts.IsCancellationRequested)
            {
                // Người dùng bấm Dừng trong lúc chờ: KHÔNG mở gì nữa.
                cauCuoi = $"Đã dừng {ten}.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }
            if (!thoat)
            {
                cauCuoi = "Lượt xem cũ chưa thoát được — đợi vài giây rồi bấm lại.";
                Log(email, "[Tự động Product Man] " + cauCuoi);
                return cauCuoi;
            }

            var khoa = OrdersBridgeSession.SinhKhoaDieuKhien();
            KetCuc? ketCuc = null;
            moChoXoaNhap = viec is ViecQuanLySp.XoaNhap or ViecQuanLySp.XoaSpDangBan;
            await MoTrenHoSoXemAsync(
                tenViec: $"Tự động Product Man — {ten}",
                cauBatDau: $"[Tự động Product Man] {ten}: mở list shop trên hồ sơ riêng cho xem (song song với check đơn, không dừng gì) rồi chạy từng shop.",
                trangThaiBatDau: $"Tự động Product Man — {ten}: đang mở list shop trên hồ sơ riêng...",
                than: async (phien, login, ctKhung) =>
                {
                    // Cửa sổ xem này được mở RIÊNG cho lượt Xoá bản nháp (launcher ghi cờ deleteDrafts): đánh dấu để không dùng lại cho việc khác + để đóng khi xong.
                    _xemChoXoaNhap = viec is ViecQuanLySp.XoaNhap or ViecQuanLySp.XoaSpDangBan;
                    // Token của khung xem (đóng cửa sổ / Dừng của khung) VÀ token riêng của lượt Quản lý SP (mọi nút Dừng).
                    using var lienKet = CancellationTokenSource.CreateLinkedTokenSource(ctKhung, cts.Token);
                    var ct = lienKet.Token;
                    ct.ThrowIfCancellationRequested();   // Dừng đúng lúc khung đang dựng: không phóng Brave
                    Action<TienDoQuanLySp> baoTienDo =
                        p =>
                        {
                            vm.CapNhatTienDo(p);
                            try { _tienDoTuDong?.Invoke(ChuTienDoTuDong(p)); } catch { /* tiến độ là phụ */ }
                            if (viec == ViecQuanLySp.XoaSpDangBan) { _xoaLiveDaCoTienDo = true; BaoTrangThaiXoaLive(ChuTienDoTuDong(p), false, vaoLog: false); }   // nhịp tiến độ: chỉ dòng trạng thái, không vào log
                        };
                    // Vòng chạy tiếp (Đồng bộ / Gắn video / Xoá bản nháp): hàm chọn shop truyền xuống Core; kết quả của shop được ghi vào vòng NGAY theo <c>VongTuDong.GhiKetQuaShop</c> (Ok, hoặc Shopee từ chối 429/403; lỗi thường không ghi; kể cả kết quả thử lại cuối lượt).
                    var coVong = VongTuDong.CoVong(viec);
                    IReadOnlyList<ShopListItem>? shopHienCo = null;
                    var soBoQuaLuot = 0;
                    var daDanhDauLuot = new HashSet<string>(StringComparer.Ordinal);   // khoá shop MỚI được đánh dấu ở lượt này (chốt chống kẹt)
                    Func<IReadOnlyList<ShopListItem>, IReadOnlyList<ShopListItem>>? chonShop = !coVong ? null : shops =>
                    {
                        shopHienCo = shops;
                        var chon = ChonShopChoVong(accountId, email, viec, shops);
                        soBoQuaLuot = chon.SoBoQua;
                        return chon.Chay;
                    };
                    Action<KetQuaQuanLySpMotShop> baoShop =
                        mot =>
                        {
                            Log(email, $"[Tự động Product Man] {mot.ShopName}: " + (mot.Ok ? "xong — " : "LỖI — ") + mot.TomTat);
                            if (coVong)
                            {
                                try
                                {
                                    if (VongTuDong.GhiKetQuaShop(KhoVong, accountId, viec, mot, GioVongTuDong())) { lock (daDanhDauLuot) { daDanhDauLuot.Add(mot.ShopLogin); } }
                                }
                                catch { /* ghi vòng là phụ */ }
                            }
                            if (viec == ViecQuanLySp.XoaSpDangBan) { try { _khiXongShopXoaLive?.Invoke(mot); } catch { /* ghi nhận kết quả là phụ */ } }
                        };
                    // Đã đọc chắc shop_info của shop vừa mở ⇒ ghi account_shops.sp_shop_id (cho đúng dòng picker; không bao giờ rỗng).
                    Action<ShopListItem, string, string?> baoXacMinh =
                        (dong, spShopId, tenShop) =>
                        {
                            var lyDo = _svc.OnShopVerified(accountId, OrdersBridgeSession.KhoaShop(dong), spShopId, tenShop, KhopChiTheoTen(dong, spShopId));
                            if (lyDo is not null) { Log(email, $"[Tự động Product Man] {dong.ShopName}: KHÔNG ghi sp_shop_id — {lyDo}"); }
                        };
                    KetQuaQuanLySp kq;
                    try
                    {
                        kq = viec == ViecQuanLySp.XoaSpDangBan && mucTieuXoaLive is { Count: > 0 }
                            ? await ThanXoaSpDangBan(phien, login, khoa, baoTienDo, baoShop, baoXacMinh, mucTieuXoaLive, ct)
                            : ThanQuanLySp is { } thanCu
                                ? await thanCu(phien, login, viec, khoa, baoTienDo, baoShop, baoXacMinh, ct)
                                : await ThanQuanLySpTheoVong(phien, login, viec, khoa, baoTienDo, baoShop, baoXacMinh, chonShop, ct);
                    }
                    catch (OperationCanceledException) when (coVong && shopHienCo is not null)
                    {
                        // Dừng / huỷ giữa vòng: GIỮ những gì đã ghi; chỉ shop gây dừng (từ <c>phien.ShopGayDungLuotNay</c>, nếu có) bị bỏ dấu; huỷ không tăng bộ đếm chống kẹt; ghi dòng cho người dùng.
                        var gay = phien.ShopGayDungLuotNay;   // huỷ giữa bước đóng tab sau kết quả gây dừng: không có KetQuaQuanLySp nhưng Core đã ghi shop gây dừng
                        KetThucLuotVong(accountId, email, viec, shopHienCo, false, gay, DaDanhDauThem(daDanhDauLuot, gay), null);
                        throw;
                    }
                    if (coVong && shopHienCo is not null)
                    {
                        KetThucLuotVong(accountId, email, viec, shopHienCo, VongTuDong.QuyetDinhSauLuot(ct.IsCancellationRequested, kq), kq.ShopGayDung, DaDanhDauThem(daDanhDauLuot, kq.ShopGayDung), kq, ct.IsCancellationRequested);
                    }
                    cauCuoi = kq.CauTongKet(viec);
                    if (soBoQuaLuot > 0) { cauCuoi += $" (chạy tiếp vòng dở: bỏ qua {soBoQuaLuot} shop đã chạy từ lượt trước)"; }
                    return KetLuan.Chung("[Tự động Product Man] " + cauCuoi + (kq.Captcha ? " Xác minh xong thì chạy lại." : string.Empty));
                },
                accountIdChiDinh: accountId,
                baoKetCuc: k => ketCuc = k);

            khungDangBan = ketCuc?.Kieu is KieuKetCuc.DangBan or KieuKetCuc.KhongCoTaiKhoan or KieuKetCuc.BiChanTinhNang;
            cauCuoi ??= ketCuc?.Kieu switch
            {
                KieuKetCuc.BiHuy => $"Đã dừng {ten}.",
                KieuKetCuc.Loi => $"Lỗi {ten}: {ketCuc.ThongDiep}",
                KieuKetCuc.DangBan => $"Cửa sổ xem đang bận ({ketCuc.ThongDiep}) — đợi xong rồi bấm lại.",
                _ => $"{ten} kết thúc.",
            };
        }
        catch (Exception ex)
        {
            cauCuoi = $"Lỗi {ten}: {ex.Message}";
            Log(email, "[Tự động Product Man] " + cauCuoi);
        }
        finally
        {
            // XOÁ BẢN NHÁP xong (thành công / lỗi / dừng): ĐÓNG cửa sổ xem — cửa sổ mang quyền xoá không được nằm lại cho người dùng duyệt tay hay cho "Mở list shop" dùng lại. Lượt kế mở cửa sổ mới (không cờ).
            if (moChoXoaNhap && !khungDangBan)   // Xoá bản nháp / Xoá SP đang bán
            {
                try { DongCuaSoHoSoXem(); } catch { /* đóng là best-effort */ }
            }
            if (ReferenceEquals(_quanLySpCts, cts)) { _quanLySpCts = null; _quanLySpAccountId = null; }
            _viecDangChay = null;
            var biDung = cts.IsCancellationRequested;
            _luotCuoiBiDung = biDung;
            vm.KetThuc(cauCuoi);
            if (viec != ViecQuanLySp.XoaSpDangBan) { TiepTucHangXoaLiveSauViec(biDung); }
        }
        return cauCuoi;
    }
}
