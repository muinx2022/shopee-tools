using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shopee.Core.MassUpload.Export;
using Shopee.Upload.Services;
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
    /// <summary>Trạng thái (không giao diện) của lượt tự động đang / vừa chạy; null = chưa chạy lượt nào. Tiến độ + kết quả từng shop + tổng kết đi vào log Product Man (<see cref="NhatKyTuDong"/>). Bảng từng shop phát qua <see cref="TienDoVongDoi"/> (nút Tiến độ), không hộp thoại chặn.</summary>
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

    /// <summary>
    /// Xoá vòng tự động đang dở của <paramref name="accountId"/> để lần chạy kế bắt đầu lại từ đầu.
    /// Đang chạy lượt (<see cref="DangChayTuDong"/>) ⇒ không sửa tệp vòng, trả <c>-1</c>.
    /// <paramref name="viec"/> có giá trị và việc đó có vòng ⇒ chỉ xoá vòng của việc đó; <c>null</c> ⇒ mọi việc có vòng
    /// (<see cref="ViecQuanLySp.DongBo"/>, <see cref="ViecQuanLySp.Video"/>, <see cref="ViecQuanLySp.XoaNhap"/>, <see cref="ViecQuanLySp.UploadSp"/>).
    /// Trả số vòng thực sự đã xoá; <c>0</c> = tài khoản chưa có vòng dở nào (hoặc việc chỉ định không có vòng).
    /// </summary>
    public int XoaVongTuDong(long accountId, ViecQuanLySp? viec = null)
    {
        if (DangChayTuDong) return -1;

        ViecQuanLySp[] ds;
        if (viec is ViecQuanLySp v)
        {
            if (!VongTuDong.CoVong(v)) return 0;
            ds = new[] { v };
        }
        else
        {
            ds = new[] { ViecQuanLySp.DongBo, ViecQuanLySp.Video, ViecQuanLySp.XoaNhap, ViecQuanLySp.UploadSp };
        }

        var so = 0;
        foreach (var x in ds)
        {
            if (KhoVong.Doc(accountId, x) is null) continue;
            KhoVong.Xoa(accountId, x);
            so++;
        }
        if (so > 0)
        {
            Log(EmailCua(accountId), "[Tự động Product Man] Đã reset " + so + " vòng tự động — lần chạy kế sẽ bắt đầu lại từ đầu.");
        }
        return so;
    }

    /// <summary>Hàm chọn shop của lượt (truyền xuống Core): đọc vòng, bỏ shop đã tới lượt, ghi dòng log đầu lượt, mở (và ghi) vòng mới nếu cần.</summary>
    private VongTuDong.KetQuaChon ChonShopChoVong(long accountId, string email, ViecQuanLySp viec, IReadOnlyList<ShopListItem> shops, bool danhSachDayDu = true)
    {
        var chon = VongTuDong.ChonVaGhiVong(KhoVong, accountId, viec, shops, GioVongTuDong(), out var dong, danhSachDayDu);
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
    private void KetThucLuotVong(long accountId, string email, ViecQuanLySp viec, IReadOnlyList<ShopListItem> shopHienCo, bool ketThuc, string? shopGayDung, bool daDanhDauThem, KetQuaQuanLySp? kq, bool nguoiDungHuy = false, bool danhSachDayDu = true)
        => Log(email, "[Tự động Product Man] " + VongTuDong.KetThucLuot(KhoVong, accountId, viec, shopHienCo, ketThuc, shopGayDung, daDanhDauThem, kq, nguoiDungHuy, danhSachDayDu));


    /// <summary>
    /// CHỖ NỐI TEST: thân việc "Xoá SP đang bán" (có thêm bảng mục tiêu: nhãn shop picker → shop_id Shopee của yêu cầu xoá). Tách riêng khỏi <see cref="ThanQuanLySp"/> để không đổi chữ ký cũ.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, IReadOnlyDictionary<string, string>, CancellationToken, Task<KetQuaQuanLySp>> ThanXoaSpDangBan { get; set; }
        = (phien, login, khoa, tienDo, khiXong, khiXacMinh, mucTieu, ct) => phien.ChayQuanLySpMoiShopAsync(login, ViecQuanLySp.XoaSpDangBan, khoa, tienDo, ct, khiXong, khiXacMinh, mucTieu);

    /// <summary>
    /// CHỖ NỐI TEST: thân việc "Upload sản phẩm" (bản cũ tìm file sẵn có).
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, Func<IReadOnlyList<ShopListItem>, IReadOnlyList<ShopListItem>>?, Func<ShopListItem, IReadOnlyList<string>>, CancellationToken, Task<KetQuaQuanLySp>> ThanUploadSp { get; set; }
        = (phien, login, khoa, tienDo, khiXong, khiXacMinh, chonShop, timFileUpload, ct) => phien.ChayQuanLySpMoiShopAsync(login, ViecQuanLySp.UploadSp, khoa, tienDo, ct, khiXong, khiXacMinh, chonShop: chonShop, timFileUpload: timFileUpload);

    /// <summary>
    /// CHỖ NỐI TEST: thân việc "Auto Upload sản phẩm" 4 bước (tải bản mẫu nâng cao → ghép Excel → upload → hiển thị bản nháp).
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, string, Action<TienDoQuanLySp>, Action<KetQuaQuanLySpMotShop>, Action<ShopListItem, string, string?>, AutoUploadShopPipeline, CancellationToken, Task<KetQuaQuanLySp>> ThanAutoUploadPipeline { get; set; }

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

        if (_svc.TaiKhoanDangChayMarketing(accountId))
        {
            const string cauMkt = "Tài khoản này đang chạy Marketing (KM / Combo / Flash Sale) — chờ xong hoặc bấm Dừng ở tab Marketing để tránh xung đột trên Shopee.";
            Log(email, "[Tự động Product Man] " + cauMkt);
            DatTrangThai(cauMkt);
            return cauMkt;
        }

        if (_luotTuDong is null || _luotTuDong.AccountId != accountId)
        {
            _luotTuDong = new LuotTuDong(accountId, email);
        }
        return null;
    }

    /// <summary>Giữ chỗ từ trước lúc đọc Excel / suốt lúc mở list shop, trước khi <see cref="LuotTuDong.BatDau"/> bật <c>DangChay</c>. 0 = không giữ.</summary>
    private int _giuChoTuDong;

    /// <summary>Token của pha giữ chỗ đưa vào <c>PrepareAsync</c>. Nút Dừng huỷ token này kể cả khi <see cref="_quanLySpCts"/> còn null (chưa <c>BatDau</c>).</summary>
    private CancellationTokenSource? _giuChoCts;

    /// <summary>Tài khoản của <see cref="_giuChoCts"/> — <see cref="HuyQuanLySp"/> có lọc theo tài khoản thì chỉ huỷ khi khớp.</summary>
    private long? _giuChoAccountId;

    private bool DangGiuChoTuDong => Volatile.Read(ref _giuChoTuDong) != 0;

    /// <summary>Đang giữ chỗ (đọc Excel, mở list shop) hoặc lượt tự động đã <c>BatDau</c>.</summary>
    public bool DangChayTuDong => DangGiuChoTuDong || _luotTuDong is { DangChay: true };

    /// <summary>Phát khi giá trị gộp <see cref="DangChayTuDong"/> đổi. <c>BatDau</c> / <c>KetThuc</c> trong lúc vẫn giữ chỗ không phát lần hai. Từ chối không đổi cờ nên không phát.</summary>
    public event Action? TuDongDoi;

    private void PhatTuDongDoiNeuDoi(bool truoc)
    {
        if (truoc == DangChayTuDong) return;
        try { TuDongDoi?.Invoke(); }
        catch { /* người nghe hỏng không được làm vỡ lượt */ }
    }

    /// <summary>Giữ chỗ nếu chưa có chỗ và chưa có lượt đang chạy. false = đang bận (không đổi cờ).</summary>
    private bool ThuGiuChoTuDong()
    {
        if (DangChayTuDong) return false;
        if (Interlocked.CompareExchange(ref _giuChoTuDong, 1, 0) != 0) return false;
        if (_luotTuDong is { DangChay: true })
        {
            Volatile.Write(ref _giuChoTuDong, 0);
            return false;
        }
        PhatTuDongDoiNeuDoi(false);
        return true;
    }

    private void NhaGiuChoTuDong()
    {
        if (Volatile.Read(ref _giuChoTuDong) == 0) return;
        var truoc = DangChayTuDong;
        Volatile.Write(ref _giuChoTuDong, 0);
        PhatTuDongDoiNeuDoi(truoc);
    }

    /// <summary>Câu từ chối lượt thứ hai. Đang <c>BatDau</c> thì nêu đúng việc; đang giữ chỗ (chưa BatDau) thì «một việc tự động».</summary>
    private string CauMotLuotDangChay()
    {
        var dang = _luotTuDong;
        if (dang is { DangChay: true })
            return $"Đang chạy {(dang.ViecHienTai?.TenViec() ?? "một việc tự động")} cho tài khoản {dang.TenTaiKhoan} — chỉ chạy một lượt một lúc; đợi xong hoặc bấm Dừng.";
        if (dang is not null)
            return $"Đang chạy một việc tự động cho tài khoản {dang.TenTaiKhoan} — chỉ chạy một lượt một lúc; đợi xong hoặc bấm Dừng.";
        return "Đang chạy một việc tự động — chỉ chạy một lượt một lúc; đợi xong hoặc bấm Dừng.";
    }

    private void XoaTienDoNeuCuaLuot(Action<string>? tienDo)
    {
        if (ReferenceEquals(_tienDoTuDong, tienDo)) _tienDoTuDong = null;
    }

    /// <summary>
    /// Đường vào của ribbon Product Man: chạy MỘT việc tự động cho tài khoản. Một lượt một lúc: đang có lượt ⇒ không chạy, trả câu lý do. <paramref name="ct"/> huỷ ⇒ đường Dừng sẵn có.
    /// Trả (đã chạy?, câu tổng kết / lý do).
    /// </summary>
    public async Task<(bool DaChay, string Cau)> ChayTuDongAsync(
        long accountId,
        ViecQuanLySp viec,
        CancellationToken ct = default,
        Action<string>? tienDo = null,
        int soTienTrinh = 1,
        int? soSpMoiTienTrinh = null,
        IReadOnlyCollection<string>? chiChayKhoaShopVideo = null,
        int? soTabMoiShopVideo = null)
    {
        if (DangChayTuDong)
        {
            var cau = CauMotLuotDangChay();
            Log(null, "[Tự động Product Man] " + cau);
            DatTrangThai(cau);
            return (false, cau);
        }
        if (ct.IsCancellationRequested) { return (false, "Đã dừng — chưa chạy gì."); }
        var loi = ChuanBiLuotTuDong(accountId);
        if (loi is not null) { return (false, loi); }

        HashSet<string>? tapChon = viec == ViecQuanLySp.Video && chiChayKhoaShopVideo is not null
            ? TaoTapKhoaShopChon(accountId, chiChayKhoaShopVideo)
            : null;
        _soTienTrinhLuot = soTienTrinh;
        _soSpMoiTienTrinhLuot = soSpMoiTienTrinh;
        _soTabMoiShopLuot = null;
        _chiChayKhoaShopVideoLuot = tapChon;

        using var dangKy = ct.Register(DungQuanLySp);
        var luot = _luotTuDong;
        _tienDoTuDong = tienDo;
        string? tongKet;
        try
        {
            if (viec == ViecQuanLySp.Video && soTabMoiShopVideo is int rawK)
            {
                var (m, kTab, _) = NhoTienTrinh.KepCauHinhGanVideo(soTienTrinh, rawK, null);
                _soTienTrinhLuot = m;
                _soSpMoiTienTrinhLuot = null;
                _soTabMoiShopLuot = kTab;
                tongKet = await ChayGanVideoDaProfileDaTabAsync(accountId, m, kTab);
            }
            else
            {
                var nhieu = ChiaViecTienTrinh.CanNhieuTienTrinh(viec, _soTienTrinhLuot, _soSpMoiTienTrinhLuot);
                tongKet = nhieu
                    ? await ChayNhieuTienTrinhAsync(accountId, viec)
                    : await ChayQuanLySpAsync(accountId, viec);
            }
        }
        finally
        {
            _soTabMoiShopLuot = null;
            if (ReferenceEquals(_chiChayKhoaShopVideoLuot, tapChon))
                _chiChayKhoaShopVideoLuot = null;
            XoaTienDoNeuCuaLuot(tienDo);
        }
        if (tongKet is null || !ReferenceEquals(_luotTuDong, luot))
        {
            var cau = CauMotLuotDangChay();
            Log(EmailCua(accountId), "[Tự động Product Man] " + cau);
            DatTrangThai(cau);
            return (false, cau);
        }
        return (true, tongKet);
    }

    /// <summary>
    /// Đường vào của form Auto Upload sản phẩm: kiểm điều kiện, đọc sẵn file Excel nguồn, rồi mở list shop trên cửa sổ xem
    /// và chạy đường ống 4 bước cho đúng các shop đã chọn trên form.
    /// </summary>
    public async Task<(bool DaChay, string Cau)> ChayTuDongUploadAsync(AutoUploadPlan plan, CancellationToken ct = default, Action<string>? tienDo = null, int soTienTrinh = 1)
    {
        if (plan.Shops.Count == 0)
        {
            const string cau = "Chưa chọn shop nào để chạy Auto Upload.";
            Log(null, "[Tự động Product Man] " + cau);
            DatTrangThai(cau);
            return (false, cau);
        }
        if (DangChayTuDong)
        {
            var cau = CauMotLuotDangChay();
            Log(null, "[Tự động Product Man] " + cau);
            DatTrangThai(cau);
            return (false, cau);
        }
        if (ct.IsCancellationRequested) { return (false, "Đã dừng — chưa chạy gì."); }
        if (!ThuGiuChoTuDong())
        {
            var cau = CauMotLuotDangChay();
            Log(null, "[Tự động Product Man] " + cau);
            DatTrangThai(cau);
            return (false, cau);
        }

        // Nối với ct của lượt (nút Dừng trên tab) và với nút Dừng ribbon (HuyQuanLySp huỷ _giuChoCts khi chưa có _quanLySpCts).
        using var giuChoCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _giuChoCts = giuChoCts;
        _giuChoAccountId = plan.AccountId;
        string? ketBang = null;
        try
        {
            var loi = ChuanBiLuotTuDong(plan.AccountId);
            if (loi is not null) { return (false, loi); }

            var runner = _svc.TaoBoXuatAutoUpload(plan);
            if (runner is null)
            {
                const string cau = "Product Man chưa sẵn sàng để ghép file Excel cho Auto Upload — mở tab Product Man rồi thử lại.";
                Log(EmailCua(plan.AccountId), "[Tự động Product Man] " + cau);
                DatTrangThai(cau);
                return (false, cau);
            }

            if (giuChoCts.IsCancellationRequested) { ketBang = "Đã dừng."; return KetQuaDaDungUpload(plan.AccountId); }

            _soTienTrinhLuot = soTienTrinh;
            _soSpMoiTienTrinhLuot = null;   // Auto Upload bỏ qua ô SP / tiến trình
            _chiChayKhoaShopVideoLuot = null;

            // Gán trước Prepare để lượt từ chối không xóa nhầm callback này trong finally của nó.
            _tienDoTuDong = tienDo;
            BatDauBangTienDo(ViecQuanLySp.UploadSp.TenViec(), _luotTuDong?.TenTaiKhoan ?? EmailCua(plan.AccountId), BangTienDoVong.CauDangDocExcel, soTienTrinh);
            try { tienDo?.Invoke("Đang đọc file Excel nguồn cho Auto Upload…"); } catch { /* tiến độ là phụ */ }
            string? prepErr;
            try
            {
                prepErr = await runner.PrepareAsync(giuChoCts.Token);
            }
            catch (OperationCanceledException) when (giuChoCts.IsCancellationRequested)
            {
                ketBang = "Đã dừng.";
                return KetQuaDaDungUpload(plan.AccountId);
            }
            // Huỷ giữa lúc đọc (kể cả reader trả thành công ở sheet cuối): không mở Brave.
            if (giuChoCts.IsCancellationRequested) { ketBang = "Đã dừng."; return KetQuaDaDungUpload(plan.AccountId); }
            if (prepErr is not null)
            {
                Log(EmailCua(plan.AccountId), "[Tự động Product Man] Auto Upload: " + prepErr);
                DatTrangThai(prepErr);
                ketBang = prepErr;
                return (false, prepErr);
            }

            using var dangKy = ct.Register(DungQuanLySp);
            var luot = _luotTuDong;
            _uploadPlanLuot = plan;
            _uploadRunnerLuot = runner;
            string? tongKet;
            try
            {
                tongKet = ChiaViecTienTrinh.CanNhieuTienTrinh(ViecQuanLySp.UploadSp, _soTienTrinhLuot, null)
                    ? await ChayNhieuTienTrinhAsync(plan.AccountId, ViecQuanLySp.UploadSp)
                    : await ChayQuanLySpAsync(plan.AccountId, ViecQuanLySp.UploadSp, autoUploadPlan: plan, autoUploadRunner: runner);
            }
            finally
            {
                _uploadPlanLuot = null;
                _uploadRunnerLuot = null;
            }
            if (tongKet is null || !ReferenceEquals(_luotTuDong, luot))
            {
                var cau = CauMotLuotDangChay();
                Log(EmailCua(plan.AccountId), "[Tự động Product Man] " + cau);
                DatTrangThai(cau);
                ketBang = cau;
                return (false, cau);
            }
            ketBang = tongKet;
            return (true, tongKet);
        }
        finally
        {
            if (ReferenceEquals(_giuChoCts, giuChoCts))
            {
                _giuChoCts = null;
                _giuChoAccountId = null;
            }
            XoaTienDoNeuCuaLuot(tienDo);
            NhaGiuChoTuDong();
            // ChayQuanLySpAsync đã KetThuc thì đây là no-op. Lối ra khi còn đang đọc Excel thì đóng bảng bằng câu vừa ghi.
            KetThucBangTienDo(ketBang);
        }
    }

    /// <summary>Người dùng bấm Dừng trong lúc đọc Excel: không mở Brave.</summary>
    private (bool DaChay, string Cau) KetQuaDaDungUpload(long accountId)
    {
        const string cau = "Đã dừng.";
        Log(EmailCua(accountId), "[Tự động Product Man] " + cau);
        DatTrangThai(cau);
        return (false, cau);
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

    /// <summary>Bảng tiến độ từng shop. Phát bản sao; người nghe lỗi không làm hỏng lượt. Luồng bất kỳ.</summary>
    public event Action<TienDoVongTuDong>? TienDoVongDoi;

    private readonly object _khoaBang = new();
    private readonly object _khoaPhatTienDo = new();
    private long _phienBanTienDo;
    private long _phienBanDaPhat;
    private TienDoVongTuDong? _banTienDo;
    private List<ShopListItem> _shopSeChay = new();
    private readonly Dictionary<int, TrangThaiMotTienTrinh> _trangThaiSlot = new();
    internal HashSet<string>? _chiChayKhoaShopVideoLuot;

    private HashSet<string> TaoTapKhoaShopChon(long accountId, IEnumerable<string> chiChay)
    {
        var tap = new HashSet<string>(
            chiChay.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
            StringComparer.OrdinalIgnoreCase);
        try
        {
            var spShopIds = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
            foreach (var kv in spShopIds)
            {
                if (tap.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    tap.Add(kv.Value.Trim());
            }
            var chiTiet = _svc.Results.GetShopsChiTiet(accountId);
            var tenDuyNhat = chiTiet
                .Where(x => !string.IsNullOrWhiteSpace(x.ShopName))
                .GroupBy(x => x.ShopName!.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() == 1)
                .Select(g => g.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var s in chiTiet)
            {
                if (!tap.Contains(s.ShopLogin)) continue;
                if (!string.IsNullOrWhiteSpace(s.SpShopId)) tap.Add(s.SpShopId.Trim());
                if (!string.IsNullOrWhiteSpace(s.ShopId)) tap.Add(s.ShopId.Trim());
                if (!string.IsNullOrWhiteSpace(s.ShopName) && tenDuyNhat.Contains(s.ShopName.Trim()))
                    tap.Add(s.ShopName.Trim());
            }
        }
        catch { /* mở rộng từ DB là phụ */ }
        return tap;
    }

    internal static HashSet<string> TimTenShopTrungTrenPicker(IEnumerable<ShopListItem>? shops)
    {
        if (shops is null) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return shops
            .Where(s => !string.IsNullOrWhiteSpace(s.ShopName))
            .GroupBy(s => s.ShopName!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    internal static bool KhopKhoaShopChon(
        ShopListItem s,
        IReadOnlySet<string> tapChon,
        IReadOnlyDictionary<string, string>? spShopIds = null,
        IReadOnlySet<string>? tenPickerTrung = null)
    {
        var k = OrdersBridgeSession.KhoaShop(s);
        if (!string.IsNullOrWhiteSpace(k) && tapChon.Contains(k.Trim())) return true;
        if (spShopIds is not null && !string.IsNullOrWhiteSpace(k) && spShopIds.TryGetValue(k, out var spId) && !string.IsNullOrWhiteSpace(spId) && tapChon.Contains(spId.Trim()))
            return true;
        if (!string.IsNullOrWhiteSpace(s.LoginName) && tapChon.Contains(s.LoginName.Trim())) return true;
        if (!string.IsNullOrWhiteSpace(s.ShopId) && tapChon.Contains(s.ShopId.Trim())) return true;
        if (!string.IsNullOrWhiteSpace(s.ShopName))
        {
            var ten = s.ShopName.Trim();
            if ((tenPickerTrung is null || !tenPickerTrung.Contains(ten)) && tapChon.Contains(ten))
                return true;
        }
        return false;
    }

    private string? TimAccountFormIdUpload(
        long accountId,
        AutoUploadPlan? plan,
        string? shopName,
        string? khoaShop = null,
        ShopListItem? picker = null,
        IReadOnlyDictionary<string, string>? spShopIdsLuot = null)
    {
        if (plan is null) return null;
        try
        {
            var dong = picker ?? new ShopListItem(khoaShop ?? "", shopName ?? "", khoaShop ?? "");
            var k = OrdersBridgeSession.KhoaShop(dong);
            string? verifiedId = null;
            if (spShopIdsLuot is not null)
            {
                if (!string.IsNullOrWhiteSpace(k)) spShopIdsLuot.TryGetValue(k, out verifiedId);
                if (verifiedId is null && !string.IsNullOrWhiteSpace(khoaShop)) spShopIdsLuot.TryGetValue(khoaShop, out verifiedId);
            }
            if (verifiedId is null)
            {
                var spShopIds = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
                if (!string.IsNullOrWhiteSpace(k)) spShopIds.TryGetValue(k, out verifiedId);
                if (verifiedId is null && !string.IsNullOrWhiteSpace(khoaShop)) spShopIds.TryGetValue(khoaShop, out verifiedId);
            }
            return MatchAutoUploadShopTarget(plan.Shops, dong, verifiedId)?.AccountFormId;
        }
        catch { return null; }
    }

    /// <summary>Đồng bộ / Gắn video / Xoá bản nháp / Upload (kể cả Auto Upload). Không gồm Mở list shop và tự xoá SP đang bán.</summary>
    private static bool LaViecCoBangTienDo(ViecQuanLySp viec)
        => viec is ViecQuanLySp.DongBo or ViecQuanLySp.Video or ViecQuanLySp.XoaNhap or ViecQuanLySp.UploadSp;

    /// <summary>PURE — dòng picker được xác minh CHỈ theo tên (shop_id của dòng khác shop_id đọc từ shop_info) ⇒ ghi sp_shop_id phải kiểm tên duy nhất.</summary>
    internal static bool KhopChiTheoTen(ShopListItem dong, string spShopId)
        => !string.Equals(dong.ShopId?.Trim(), spShopId?.Trim(), StringComparison.Ordinal);

    /// <summary>PURE — một câu tiến độ ngắn cho ribbon từ <see cref="TienDoQuanLySp"/>.</summary>
    internal static string ChuTienDoTuDong(TienDoQuanLySp p) => $"[{p.ShopSo}/{p.TongShop}] {p.ShopName}: {p.Text}";

    /// <summary>Token riêng của lượt Quản lý SP đang chạy (kể cả lúc còn CHỜ lượt xem cũ thoát — chưa có khung xem nào mang token). Null = không có lượt.</summary>
    private CancellationTokenSource? _quanLySpCts;
    private long? _quanLySpAccountId;

    /// <summary>
    /// Huỷ lượt Quản lý SP (nếu có; <paramref name="accountId"/> khác null ⇒ chỉ khi nó là của tài khoản đó) và token pha giữ chỗ (đọc Excel, kể cả khi <see cref="_quanLySpCts"/> còn null).
    /// Mọi đường Dừng của Product Man (nút Dừng của ribbon, "Đóng list shop", thoát app, guard hồ sơ) gọi vào đây (check đơn KHÔNG còn gọi):
    /// riêng <see cref="DongCuaSoHoSoXem"/> không đủ vì lượt còn đang CHỜ lượt xem cũ thoát thì chưa có token / cửa sổ nào để huỷ.
    /// </summary>
    internal void HuyQuanLySp(long? accountId = null)
    {
        // Pha đọc Excel chưa có _quanLySpCts: vẫn huỷ token đưa vào PrepareAsync.
        HuyTokenGiuCho(accountId);

        var cts = _quanLySpCts;
        if (cts is null) { return; }
        if (accountId is long id && _quanLySpAccountId != id) { return; }
        try { cts.Cancel(); } catch { /* bỏ qua */ }
        // Khung xem đang mang lượt của ta (Brave có thể đang phóng): huỷ token khung để nó giết Brave thay vì giữ làm cửa sổ để lại.
        try { _xemCts?.Cancel(); } catch { /* bỏ qua */ }
        DongMoiWorkerTienTrinh();
    }

    /// <summary>Huỷ token pha giữ chỗ. <paramref name="accountId"/> khác null thì chỉ khi đúng tài khoản của pha đó.</summary>
    private void HuyTokenGiuCho(long? accountId)
    {
        var cts = _giuChoCts;
        if (cts is null) return;
        if (accountId is long id && _giuChoAccountId != id) return;
        try { cts.Cancel(); } catch { /* bỏ qua */ }
    }

    /// <summary>
    /// Chạy MỘT việc Quản lý SP cho tài khoản <paramref name="accountId"/> (phải đã <see cref="ChuanBiLuotTuDong"/>). Không ném.
    /// </summary>
    internal async Task<string?> ChayQuanLySpAsync(
        long accountId,
        ViecQuanLySp viec,
        IReadOnlyDictionary<string, string>? mucTieuXoaLive = null,
        AutoUploadPlan? autoUploadPlan = null,
        IAutoUploadRunner? autoUploadRunner = null)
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
        var dungPipelineAutoUpload = viec == ViecQuanLySp.UploadSp && autoUploadPlan is not null && autoUploadRunner is not null;
        UploadCatalog? uploadCatalog = null;
        if (viec == ViecQuanLySp.UploadSp && !dungPipelineAutoUpload && ThanQuanLySp is null)
        {
            uploadCatalog = _svc.LayCauHinhUploadSp();
            if (UploadFileResolver.CheckReady(uploadCatalog?.ExportDirectory) is { } loiThuMuc)
            {
                Log(email, "[Tự động Product Man] " + loiThuMuc);
                DatTrangThai(loiThuMuc);
                return loiThuMuc;
            }
        }
        var coTruoc = DangChayTuDong;
        vm.BatDau(viec);
        if (LaViecCoBangTienDo(viec)) BatDauBangTienDo(ten, email, BangTienDoVong.CauDangMoListShop);
        PhatTuDongDoiNeuDoi(coTruoc);
        _viecDangChay = viec;
        _giuCuaSoCaptcha = false;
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

            if (viec == ViecQuanLySp.Video)
            {
                var (proxyOk, proxyLoi) = await BatDauPhienProxyGanVideoAsync(email, 1, cts.Token);
                if (!proxyOk)
                {
                    cauCuoi = proxyLoi ?? "Không khởi tạo được proxy cho lượt Gắn video.";
                    Log(email, "[Tự động Product Man] " + cauCuoi);
                    return cauCuoi;
                }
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
                    if (viec == ViecQuanLySp.Video)
                    {
                        phien.TruocMoiShopQuanLySpAsync = async (shop, shopCt) =>
                        {
                            var (ok, loiProxy) = await ChonProxyChoShopGanVideoAsync(1, shop, email, shopCt);
                            return ok ? null : (loiProxy ?? $"Không có proxy hoạt động cho shop {shop.ShopName}.");
                        };
                    }
                    // Token của khung xem (đóng cửa sổ / Dừng của khung) VÀ token riêng của lượt Quản lý SP (mọi nút Dừng).
                    using var lienKet = CancellationTokenSource.CreateLinkedTokenSource(ctKhung, cts.Token);
                    var ct = lienKet.Token;
                    ct.ThrowIfCancellationRequested();   // Dừng đúng lúc khung đang dựng: không phóng Brave
                    var spShopIdsUpload = dungPipelineAutoUpload
                        ? new ConcurrentDictionary<string, string>(_svc.Results.DocSpShopIdTheoTaiKhoan(accountId), StringComparer.Ordinal)
                        : null;
                    Action<TienDoQuanLySp> baoTienDo =
                        p =>
                        {
                            vm.CapNhatTienDo(p);
                            try { _tienDoTuDong?.Invoke(ChuTienDoTuDong(p)); } catch { /* tiến độ là phụ */ }
                            if (dungPipelineAutoUpload && p.Text.Contains("đang mở shop", StringComparison.OrdinalIgnoreCase))
                            {
                                var formId = TimAccountFormIdUpload(accountId, autoUploadPlan, p.ShopName, spShopIdsLuot: spShopIdsUpload);
                                try { _tienDoTuDong?.Invoke(AutoUploadTienDoTin.DangShop(p.ShopName, null, formId)); } catch { /* icon quay là phụ */ }
                            }
                            if (viec == ViecQuanLySp.XoaSpDangBan) { _xoaLiveDaCoTienDo = true; BaoTrangThaiXoaLive(ChuTienDoTuDong(p), false, vaoLog: false); }   // nhịp tiến độ: chỉ dòng trạng thái, không vào log
                            if (LaViecCoBangTienDo(viec))
                            {
                                var trangThaiSlot1 = p.Text.StartsWith("Nghỉ", StringComparison.OrdinalIgnoreCase)
                                    ? "Đang nghỉ"
                                    : p.Text.Contains("chờ đến", StringComparison.OrdinalIgnoreCase)
                                        ? "Chờ nguội 429"
                                        : viec == ViecQuanLySp.Video ? "Đang gắn video" : "Đang chạy";
                                CapNhatSlotTienDo(1, trangThaiSlot1, p.ShopName, p.Text, phat: false);
                                DanhDauTienDo(p);
                            }
                        };
                    // Vòng chạy tiếp (Đồng bộ / Gắn video / Xoá bản nháp): khi chạy Auto Upload theo danh sách chọn trên form thì KHÔNG bỏ qua shop theo vòng cũ.
                    var coVong = VongTuDong.CoVong(viec) && !dungPipelineAutoUpload;
                    var tapChonVideo = viec == ViecQuanLySp.Video ? _chiChayKhoaShopVideoLuot : null;
                    var daLocTheoTick = false;
                    var rongDoChonShop = false;
                    IReadOnlyList<ShopListItem>? shopHienCo = null;
                    var soBoQuaLuot = 0;
                    var daDanhDauLuot = new HashSet<string>(StringComparer.Ordinal);   // khoá shop MỚI được đánh dấu ở lượt này (chốt chống kẹt)
                    Func<IReadOnlyList<ShopListItem>, IReadOnlyList<ShopListItem>>? chonShop = !coVong ? null : shops =>
                    {
                        shopHienCo = shops;
                        if (tapChonVideo is not null)
                        {
                            if (KhoVong.Doc(accountId, viec) is null)
                                KhoVong.BatDauVongMoi(accountId, viec, GioVongTuDong());
                            var vongHien = KhoVong.Doc(accountId, viec);
                            var daXongSet = new HashSet<string>(vongHien?.DaXong ?? Array.Empty<string>(), StringComparer.Ordinal);
                            var spShopIdsChon = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
                            var tenTrung = TimTenShopTrungTrenPicker(shops);
                            var chay = shops.Where(s => KhopKhoaShopChon(s, tapChonVideo, spShopIdsChon, tenTrung)).ToList();
                            daLocTheoTick = shops.Any(s => !KhopKhoaShopChon(s, tapChonVideo, spShopIdsChon, tenTrung) && !daXongSet.Contains(OrdersBridgeSession.KhoaShop(s)));
                            rongDoChonShop = chay.Count == 0;
                            soBoQuaLuot = 0;
                            Log(email, $"[Tự động Product Man] {ten}: chạy {chay.Count}/{shops.Count} shop đã chọn trên màn Gắn video.");
                            if (LaViecCoBangTienDo(viec))
                                GanDanhSachTienDo(chay, null, null, chay);
                            return chay;
                        }
                        var chon = ChonShopChoVong(accountId, email, viec, shops, phien.DanhSachShopDayDu);
                        rongDoChonShop = chon.Chay.Count == 0;
                        soBoQuaLuot = chon.SoBoQua;
                        if (LaViecCoBangTienDo(viec))
                        {
                            var vong = KhoVong.Doc(accountId, viec);
                            GanDanhSachTienDo(shops, vong?.DaXong, vong?.BiTuChoi.Keys, chon.Chay);
                        }
                        return chon.Chay;
                    };
                    Action<KetQuaQuanLySpMotShop> baoShop =
                        mot =>
                        {
                            Log(email, $"[Tự động Product Man] {mot.ShopName}: " + (mot.Ok ? "xong — " : "LỖI — ") + mot.TomTat);
                            if (dungPipelineAutoUpload)
                            {
                                var formId = TimAccountFormIdUpload(accountId, autoUploadPlan, mot.ShopName, mot.ShopLogin, spShopIdsLuot: spShopIdsUpload);
                                try { _tienDoTuDong?.Invoke(AutoUploadTienDoTin.XongShop(mot.Ok, mot.ShopName, mot.ShopLogin, formId, mot.TomTat)); } catch { /* dấu v là phụ */ }
                            }
                            if (coVong)
                            {
                                try
                                {
                                    if (VongTuDong.GhiKetQuaShop(KhoVong, accountId, viec, mot, GioVongTuDong())) { lock (daDanhDauLuot) { daDanhDauLuot.Add(mot.ShopLogin); } }
                                }
                                catch { /* ghi vòng là phụ */ }
                            }
                            if (viec == ViecQuanLySp.XoaSpDangBan) { try { _khiXongShopXoaLive?.Invoke(mot); } catch { /* ghi nhận kết quả là phụ */ } }
                            if (LaViecCoBangTienDo(viec))
                            {
                                CapNhatSlotTienDo(1, mot.Ok ? "Xong shop" : "Lỗi shop", mot.ShopName, mot.TomTat, phat: false);
                                GhiKetQuaTienDo(mot);
                            }
                        };
                    // Đã đọc chắc shop_info của shop vừa mở ⇒ ghi account_shops.sp_shop_id (cho đúng dòng picker; không bao giờ rỗng).
                    Action<ShopListItem, string, string?> baoXacMinh =
                        (dong, spShopId, tenShop) =>
                        {
                            var lyDo = _svc.OnShopVerified(accountId, OrdersBridgeSession.KhoaShop(dong), spShopId, tenShop, KhopChiTheoTen(dong, spShopId));
                            if (lyDo is null && spShopIdsUpload is not null && !string.IsNullOrWhiteSpace(spShopId))
                                spShopIdsUpload[OrdersBridgeSession.KhoaShop(dong)] = spShopId.Trim();
                            if (lyDo is not null) { Log(email, $"[Tự động Product Man] {dong.ShopName}: KHÔNG ghi sp_shop_id — {lyDo}"); }
                        };
                    KetQuaQuanLySp kq;
                    try
                    {
                        if (viec == ViecQuanLySp.XoaSpDangBan && mucTieuXoaLive is { Count: > 0 })
                        {
                            kq = await ThanXoaSpDangBan(phien, login, khoa, baoTienDo, baoShop, baoXacMinh, mucTieuXoaLive, ct);
                        }
                        else if (ThanQuanLySp is { } thanCu)
                        {
                            kq = await thanCu(phien, login, viec, khoa, baoTienDo, baoShop, baoXacMinh, ct);
                        }
                        else if (dungPipelineAutoUpload)
                        {
                            var tempTplRoot = Path.Combine(
                                string.IsNullOrWhiteSpace(autoUploadRunner!.ExportDirectory) ? Path.GetTempPath() : autoUploadRunner.ExportDirectory,
                                ".auto-upload-tpl",
                                $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");

                            AutoUploadShopTarget? KhopShop(ShopListItem picker, string? liveVerifiedId = null)
                            {
                                var k = OrdersBridgeSession.KhoaShop(picker);
                                string? verifiedId = null;
                                if (!string.IsNullOrWhiteSpace(liveVerifiedId))
                                {
                                    verifiedId = liveVerifiedId.Trim();
                                    if (!string.IsNullOrWhiteSpace(k)) spShopIdsUpload![k] = verifiedId;
                                }
                                else if (!string.IsNullOrWhiteSpace(k))
                                {
                                    spShopIdsUpload!.TryGetValue(k, out verifiedId);
                                }
                                return MatchAutoUploadShopTarget(autoUploadPlan!.Shops, picker, verifiedId);
                            }

                            var pipeline = new AutoUploadShopPipeline(
                                CategoryName: autoUploadPlan!.CategoryName,
                                TempTemplateRootDir: tempTplRoot,
                                MatchSelectedShop: s => KhopShop(s) is not null,
                                ExportForShopAsync: async (picker, tplPath, verifiedIdStr, onProg, shopCt) =>
                                {
                                    var target = KhopShop(picker, verifiedIdStr);
                                    if (target is null)
                                        return new AutoUploadExportOutcome(false, Array.Empty<string>(), $"Không tìm thấy cấu hình của shop {picker.ShopName} trong danh sách đã chọn.");
                                    long? verifiedShopId = long.TryParse(verifiedIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sid) && sid > 0
                                        ? sid
                                        : null;
                                    var expRes = await autoUploadRunner.ExportShopAsync(target, tplPath, verifiedShopId, onProg, shopCt).ConfigureAwait(false);
                                    return new AutoUploadExportOutcome(expRes.Ok, expRes.Files, expRes.Summary, expRes.NothingToUpload);
                                },
                                OnShopUploaded: picker =>
                                {
                                    if (KhopShop(picker) is { } target)
                                        autoUploadRunner.MarkShopUploaded(target.AccountFormId);
                                });

                            try
                            {
                                kq = await ThanAutoUploadPipeline(phien, login, khoa, baoTienDo, baoShop, baoXacMinh, pipeline, ct);
                            }
                            finally
                            {
                                try { if (Directory.Exists(tempTplRoot)) Directory.Delete(tempTplRoot, recursive: true); } catch { /* dọn tạm best-effort */ }
                            }
                        }
                        else if (viec == ViecQuanLySp.UploadSp)
                        {
                            var spShopIds = _svc.Results.DocSpShopIdTheoTaiKhoan(accountId);
                            Func<ShopListItem, IReadOnlyList<string>> timFile = s =>
                            {
                                spShopIds.TryGetValue(OrdersBridgeSession.KhoaShop(s), out var verifiedId);
                                return UploadFileResolver.FindShopFiles(uploadCatalog, s.ShopId, s.ShopName, s.LoginName, verifiedId);
                            };
                            kq = await ThanUploadSp(phien, login, khoa, baoTienDo, baoShop, baoXacMinh, chonShop, timFile, ct);
                        }
                        else
                        {
                            kq = await ThanQuanLySpTheoVong(phien, login, viec, khoa, baoTienDo, baoShop, baoXacMinh, chonShop, ct);
                        }
                    }
                    catch (OperationCanceledException) when (coVong && shopHienCo is not null)
                    {
                        // Dừng / huỷ giữa vòng: GIỮ những gì đã ghi; chỉ shop gây dừng (từ <c>phien.ShopGayDungLuotNay</c>, nếu có) bị bỏ dấu; huỷ không tăng bộ đếm chống kẹt; ghi dòng cho người dùng.
                        var gay = phien.ShopGayDungLuotNay;   // huỷ giữa bước đóng tab sau kết quả gây dừng: không có KetQuaQuanLySp nhưng Core đã ghi shop gây dừng
                        KetThucLuotVong(accountId, email, viec, shopHienCo, false, gay, DaDanhDauThem(daDanhDauLuot, gay), null, danhSachDayDu: phien.DanhSachShopDayDu);
                        throw;
                    }
                    if (coVong && shopHienCo is not null)
                    {
                        var ketThucVong = !daLocTheoTick && !rongDoChonShop && VongTuDong.QuyetDinhSauLuot(ct.IsCancellationRequested, kq);
                        var khongTinhDungSom = ct.IsCancellationRequested
                            || rongDoChonShop
                            || (daLocTheoTick && VongTuDong.QuyetDinhSauLuot(ct.IsCancellationRequested, kq));
                        KetThucLuotVong(accountId, email, viec, shopHienCo, ketThucVong, kq.ShopGayDung, DaDanhDauThem(daDanhDauLuot, kq.ShopGayDung), kq, khongTinhDungSom, phien.DanhSachShopDayDu);
                    }
                    if (rongDoChonShop && !phien.DanhSachShopDayDu)
                    {
                        cauCuoi = $"{ten}: bảng chọn shop chưa đọc đủ các trang ({shopHienCo?.Count ?? 0} shop) và chưa thấy shop cần chạy ở các trang vừa đọc — thử chạy lại.";
                    }
                    else
                    {
                        cauCuoi = kq.CauTongKet(viec);
                        if (soBoQuaLuot > 0) { cauCuoi += $" (chạy tiếp vòng dở: bỏ qua {soBoQuaLuot} shop đã chạy từ lượt trước)"; }
                    }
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
            if (viec == ViecQuanLySp.Video && !CuaSoHoSoXemDangMo && !_giuCuaSoCaptcha) KetThucPhienProxyGanVideo();
            if (ReferenceEquals(_quanLySpCts, cts)) { _quanLySpCts = null; _quanLySpAccountId = null; }
            _viecDangChay = null;
            var biDung = cts.IsCancellationRequested;
            _luotCuoiBiDung = biDung;
            var coTruocKet = DangChayTuDong;
            vm.KetThuc(cauCuoi);
            if (LaViecCoBangTienDo(viec)) KetThucBangTienDo(cauCuoi);
            PhatTuDongDoiNeuDoi(coTruocKet);
            if (viec != ViecQuanLySp.XoaSpDangBan) { TiepTucHangXoaLiveSauViec(biDung); }
        }
        return cauCuoi;
    }

    /// <summary>PURE — khớp 1 dòng shop trên picker với danh sách shop người dùng đã chọn trên form Auto Upload.</summary>
    internal static AutoUploadShopTarget? MatchAutoUploadShopTarget(
        IReadOnlyList<AutoUploadShopTarget> targets,
        ShopListItem picker,
        string? verifiedSpShopId)
    {
        if (targets.Count == 0) return null;

        // 1. Khớp chắc chắn theo shop_id Shopee (verifiedSpShopId hoặc picker.ShopId).
        foreach (var rawId in new[] { verifiedSpShopId, picker.ShopId })
        {
            if (long.TryParse((rawId ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sid) && sid > 0)
            {
                var byId = targets.FirstOrDefault(t => t.ShopeeShopId == sid);
                if (byId is not null) return byId;
            }
        }

        // 2. Khớp theo PmShopLogin / ShopeeLogin / KhoaShop.
        var pickerKeys = new[] { OrdersBridgeSession.KhoaShop(picker), picker.LoginName, picker.ShopName }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (pickerKeys.Count > 0)
        {
            var byLogin = targets.FirstOrDefault(t =>
                (!string.IsNullOrWhiteSpace(t.PmShopLogin) && pickerKeys.Contains(t.PmShopLogin.Trim()))
                || (!string.IsNullOrWhiteSpace(t.ShopeeLogin) && pickerKeys.Contains(t.ShopeeLogin.Trim())));
            if (byLogin is not null) return byLogin;
        }

        // 3. Khớp theo tên chuẩn hoá (giống BulkExportSheetMatcher).
        var pickerNorms = new[] { picker.ShopName, picker.LoginName }
            .Select(BulkExportSheetMatcher.Normalize)
            .Where(x => x.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (pickerNorms.Count > 0)
        {
            foreach (var t in targets)
            {
                if (new[] { t.Label, t.HubShopName, t.PmShopLogin, t.ShopeeLogin }
                    .Select(BulkExportSheetMatcher.Normalize)
                    .Any(n => n.Length > 0 && pickerNorms.Contains(n)))
                {
                    return t;
                }
            }
        }

        // 4. Khớp theo SafeFileName.
        var pickerSafes = new[] { picker.ShopName, picker.LoginName }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => MassUploadExporter.SafeFileName(x!, string.Empty))
            .Where(x => x.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (pickerSafes.Count > 0)
        {
            foreach (var t in targets)
            {
                if (new[] { t.Label, t.HubShopName, t.PmShopLogin, t.ShopeeLogin }
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => MassUploadExporter.SafeFileName(x!, string.Empty))
                    .Any(s => s.Length > 0 && pickerSafes.Contains(s)))
                {
                    return t;
                }
            }
        }

        return null;
    }

    /// <summary>Auto Upload: Core đã lọc shop được chọn rồi mới gọi hàm này. Mọi shop bắt đầu <see cref="TrangThaiShopTienDo.ChuaToi"/> (không có vòng). Trả nguyên danh sách.</summary>
    private IReadOnlyList<ShopListItem> ChonShopChoBangUpload(IReadOnlyList<ShopListItem> shops)
    {
        GanDanhSachTienDo(shops, null, null, shops);
        return shops;
    }

    private void BatDauBangTienDo(string tenViec, string tenTaiKhoan, string cau, int soTienTrinh = 1)
    {
        try
        {
            TienDoVongTuDong ban;
            lock (_khoaBang)
            {
                _shopSeChay = new List<ShopListItem>();
                var n = soTienTrinh < 1 ? 1 : soTienTrinh;
                _trangThaiSlot.Clear();
                _trangThaiSlot[1] = new TrangThaiMotTienTrinh(1, "Đang chuẩn bị", "—", cau ?? "");
                for (var s = 2; s <= n; s++)
                    _trangThaiSlot[s] = new TrangThaiMotTienTrinh(s, "Chờ khởi động", "—", "Chờ đọc danh sách shop…");
                ban = SaoBang_NoLock(BangTienDoVong.BatDau(tenViec, tenTaiKhoan, cau, n));
                _banTienDo = ban;
            }
            GoiTienDo(ban);
        }
        catch { /* bảng tiến độ là phụ */ }
    }

    internal void CapNhatSlotTienDo(int slot, string trangThai, string? tenShop, string? chiTiet, bool phat = true, string? nhan = null)
    {
        if (slot < 1) return;
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                _trangThaiSlot.TryGetValue(slot, out var cu);
                _trangThaiSlot[slot] = new TrangThaiMotTienTrinh(
                    slot,
                    trangThai ?? "",
                    string.IsNullOrWhiteSpace(tenShop) ? "—" : tenShop!.Trim(),
                    chiTiet ?? "",
                    nhan ?? cu?.Nhan);
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang_NoLock(hien);
                _banTienDo = ban;
            }
            if (phat && ban is not null) GoiTienDo(ban);
        }
        catch { /* bảng tiến độ là phụ */ }
    }

    internal void GioiHanSoSlotTienDo(int soSlot)
    {
        var max = Math.Max(1, soSlot);
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                foreach (var k in _trangThaiSlot.Keys.Where(k => k > max).ToList())
                    _trangThaiSlot.Remove(k);
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang_NoLock(hien with { SoTienTrinh = max });
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

    internal void DatSlot1VaPhuKhiNghiGiuaShop(string trangThaiSlot1, string chiTietSlot1, string trangThaiPhu, string chiTietPhu)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                var slotsSong = _trangThaiSlot.Keys.OrderBy(x => x)
                    .Where(x => _trangThaiSlot[x].TrangThai != "Tạm ngắt")
                    .ToList();
                var slotChinh = slotsSong.Contains(1) ? 1 : (slotsSong.Count > 0 ? slotsSong[0] : (int?)null);
                var chiTietPhuThuc = slotChinh is > 1
                    ? chiTietPhu.Replace("tiến trình 1", $"tiến trình {slotChinh}", StringComparison.Ordinal)
                    : chiTietPhu;
                foreach (var k in slotsSong)
                {
                    if (k == slotChinh)
                        _trangThaiSlot[k] = new TrangThaiMotTienTrinh(k, trangThaiSlot1, "—", chiTietSlot1);
                    else
                        _trangThaiSlot[k] = new TrangThaiMotTienTrinh(k, trangThaiPhu, "—", chiTietPhuThuc);
                }
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang_NoLock(hien);
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

    private void GanDanhSachTienDo(IReadOnlyList<ShopListItem> shops, IEnumerable<string>? daToiLuot, IEnumerable<string>? biTuChoi, IReadOnlyList<ShopListItem> seChay)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                _shopSeChay = seChay.ToList();
                ban = SaoBang(BangTienDoVong.NapDanhSach(hien, shops, daToiLuot, biTuChoi));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* bảng tiến độ là phụ */ }
    }

    private void DanhDauTienDo(TienDoQuanLySp p)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                string khoa;
                string ten;
                if (p.ShopSo >= 1 && p.ShopSo <= _shopSeChay.Count)
                {
                    var s = _shopSeChay[p.ShopSo - 1];
                    khoa = OrdersBridgeSession.KhoaShop(s);
                    ten = s.ShopName ?? "";
                }
                else
                {
                    khoa = "";
                    ten = p.ShopName ?? "";
                }
                var cauBang = _dangNhieuTienTrinh ? hien.Cau : ChuTienDoTuDong(p);
                var tien = _dangNhieuTienTrinh && !string.IsNullOrEmpty(khoa) ? ChuSlotShop(khoa) : null;
                ban = SaoBang(BangTienDoVong.DanhDauDangLam(hien, khoa, ten, cauBang, _dangNhieuTienTrinh, tomTat: null, tienTrinh: tien, moLaiLoi: _dangNhieuTienTrinh));
                _banTienDo = ban;
            }
            if (ban is not null && _dangNhieuTienTrinh)
            {
                string khoaAp = "";
                string tenAp = p.ShopName ?? "";
                lock (_khoaBang)
                {
                    if (p.ShopSo >= 1 && p.ShopSo <= _shopSeChay.Count)
                    {
                        var s = _shopSeChay[p.ShopSo - 1];
                        khoaAp = OrdersBridgeSession.KhoaShop(s);
                        tenAp = s.ShopName ?? "";
                    }
                }
                if (string.IsNullOrEmpty(khoaAp) && !_chiaShopLuot && !string.IsNullOrEmpty(_khoaShopDangGan))
                    khoaAp = _khoaShopDangGan;
                if (string.IsNullOrEmpty(khoaAp) && !string.IsNullOrEmpty(tenAp))
                {
                    lock (_khoaBang)
                    {
                        var theoId = _shopSeChay.FirstOrDefault(s => string.Equals(OrdersBridgeSession.KhoaShop(s), tenAp, StringComparison.Ordinal));
                        khoaAp = theoId is not null
                            ? OrdersBridgeSession.KhoaShop(theoId)
                            : _banTienDo?.Dong?.FirstOrDefault(d => string.Equals(d.KhoaShop, tenAp, StringComparison.Ordinal))?.KhoaShop ?? "";
                    }
                }
                var tomAp = _chiaShopLuot ? null : (string.IsNullOrEmpty(khoaAp) ? null : TomTatGanShop(khoaAp));
                var tienAp = string.IsNullOrEmpty(khoaAp) ? "" : ChuSlotShop(khoaAp);
                lock (_khoaBang)
                {
                    if (_banTienDo is { DangChay: true } h2)
                    {
                        ban = SaoBang(BangTienDoVong.CapNhatTomTat(h2, khoaAp, tenAp, tomAp, tienAp));
                        _banTienDo = ban;
                    }
                }
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* bảng tiến độ là phụ */ }
    }

    /// <summary>Test: ghi dòng shop lỗi để kiểm giao lại.</summary>
    internal void GhiLoiTienDoChoTest(string khoa, string ten, string tom)
        => GhiKetQuaTienDo(new KetQuaQuanLySpMotShop(khoa, ten, false, tom));

    private void GhiKetQuaTienDo(KetQuaQuanLySpMotShop mot)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang(BangTienDoVong.GhiKetQua(hien, mot.ShopLogin, mot.ShopName, mot.Ok, mot.Loai, mot.TomTat));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* bảng tiến độ là phụ */ }
    }

    /// <summary>Đóng bảng. Đã tắt <c>DangChay</c> thì không phát lại (giữ bảng cuối). <paramref name="cau"/> rỗng = giữ câu đang có.</summary>
    private void KetThucBangTienDo(string? cau)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                var daDung = _luotCuoiBiDung || (cau?.Contains("Đã dừng", StringComparison.OrdinalIgnoreCase) ?? false);
                var ttCuoi = daDung ? "Đã dừng" : "Hoàn tất";
                foreach (var k in _trangThaiSlot.Keys.ToList())
                {
                    var cur = _trangThaiSlot[k];
                    _trangThaiSlot[k] = cur with { TrangThai = ttCuoi, TenShop = "—", ChiTiet = string.IsNullOrWhiteSpace(cau) ? cur.ChiTiet : cau! };
                }
                ban = SaoBang_NoLock(BangTienDoVong.KetThuc(hien, cau));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* bảng tiến độ là phụ */ }
    }

    private TienDoVongTuDong SaoBang(TienDoVongTuDong ban)
    {
        lock (_khoaBang) return SaoBang_NoLock(ban);
    }

    private TienDoVongTuDong SaoBang_NoLock(TienDoVongTuDong ban)
    {
        _phienBanTienDo++;
        return ban with
        {
            Dong = (ban.Dong ?? Array.Empty<DongTienDoShop>()).ToArray(),
            CacTienTrinh = _trangThaiSlot.Count == 0
                ? ban.CacTienTrinh
                : _trangThaiSlot.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToArray(),
        };
    }

    private void GoiTienDo(TienDoVongTuDong ban)
    {
        var h = TienDoVongDoi;
        if (h is null) return;
        lock (_khoaPhatTienDo)
        {
            TienDoVongTuDong? moiNhat;
            long ver;
            lock (_khoaBang)
            {
                moiNhat = _banTienDo;
                ver = _phienBanTienDo;
            }
            if (moiNhat is not null && ver <= _phienBanDaPhat) return;
            if (moiNhat is not null) _phienBanDaPhat = ver;
            var gui = moiNhat ?? ban;
            foreach (var d in h.GetInvocationList())
            {
                try { ((Action<TienDoVongTuDong>)d)(gui); }
                catch { /* người nghe hỏng không được làm hỏng lượt */ }
            }
        }
    }

    /// <summary>Đổi câu bảng + ribbon + callback tiến độ. Dùng lúc đếm SP và lúc nhiều tiến trình.</summary>
    private void BaoCauTienDo(string cau)
    {
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                ban = SaoBang(BangTienDoVong.DatCau(hien, cau));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
        DatTrangThai(cau);
        try { _tienDoTuDong?.Invoke(cau); } catch { /* phụ */ }
    }

    /// <summary>Nạp lưới ngay sau khi đọc shop. Gọi được từ thân chuẩn bị giả (test đếm SP).</summary>
    internal void NapLuoiSauDocShop(long accountId, ViecQuanLySp viec, IReadOnlyList<ShopListItem> shopHienCo, IReadOnlyList<ShopListItem> shops)
    {
        if (!LaViecCoBangTienDo(viec) || shopHienCo is null) return;
        var coVong = VongTuDong.CoVong(viec) && !(viec == ViecQuanLySp.UploadSp && _uploadPlanLuot is not null);
        var boQuaCoVongTrenBang = viec == ViecQuanLySp.Video && _chiChayKhoaShopVideoLuot is not null;
        IEnumerable<string>? daToi = null;
        IEnumerable<string>? biTuChoi = null;
        if (coVong && !boQuaCoVongTrenBang)
        {
            var vong = KhoVong.Doc(accountId, viec);
            daToi = vong?.DaXong;
            biTuChoi = vong?.BiTuChoi.Keys;
        }
        var luoi = (viec == ViecQuanLySp.UploadSp || boQuaCoVongTrenBang) ? shops : shopHienCo;
        GanDanhSachTienDo(luoi, daToi, biTuChoi, shops);
        var n = Math.Clamp(_soTienTrinhLuot, 1, ChiaViecTienTrinh.TranTienTrinh);
        BaoCauTienDo(viec == ViecQuanLySp.Video
            ? "Đang đếm SP cần gắn video…"
            : $"{n} tiến trình · đang chạy");
        _daNapLuoiVaCoCauTienDo = true;
    }

    /// <summary>PURE — câu đầu / ribbon lúc đếm một shop.</summary>
    internal static string CauDemShop(int i, int n, string? tenShop, string? cauExt)
    {
        var dau = $"đếm shop {i}/{n} · {tenShop}";
        return string.IsNullOrWhiteSpace(cauExt) ? dau : dau + " · " + cauExt.Trim();
    }

    /// <summary>Một shop đang đếm: <see cref="TrangThaiShopTienDo.DangLam"/>, các shop khác giữ nguyên. Đếm một cửa sổ nên không bật nhiều shop đang làm.</summary>
    internal void BaoDangDemMotShop(int i, int nShop, ShopListItem shop, string? cauExt, int slotDem = 1)
    {
        var khoa = OrdersBridgeSession.KhoaShop(shop);
        var ten = shop.ShopName ?? "";
        var cau = CauDemShop(i, nShop, ten, cauExt);
        var tom = string.IsNullOrWhiteSpace(cauExt) ? "đang đếm SP" : cauExt.Trim();
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                _trangThaiSlot[slotDem] = new TrangThaiMotTienTrinh(slotDem, "Đang đếm SP", string.IsNullOrWhiteSpace(ten) ? "—" : ten, tom);
                foreach (var k in _trangThaiSlot.Keys.Where(x => x != slotDem).ToList())
                {
                    if (_trangThaiSlot[k].TrangThai != "Tạm ngắt")
                        _trangThaiSlot[k] = new TrangThaiMotTienTrinh(k, "Chờ đếm SP", string.IsNullOrWhiteSpace(ten) ? "—" : ten, $"Chờ tiến trình {slotDem} đếm xong shop {i}/{nShop}");
                }
                ban = SaoBang_NoLock(BangTienDoVong.DanhDauDangLam(hien, khoa, ten, cau, nhieuShopDangLam: false, tomTat: tom));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
        DatTrangThai(cau);
        try { _tienDoTuDong?.Invoke(cau); } catch { /* phụ */ }
    }

    /// <summary>Đếm xong một shop: K = 0 thì Xong; còn lại về Chưa tới với tóm tắt số SP. Không ghi vòng.</summary>
    internal void BaoXongDemMotShop(ShopListItem shop, int k, int slotDem = 1)
    {
        var khoa = OrdersBridgeSession.KhoaShop(shop);
        var ten = shop.ShopName ?? "";
        var tom = k <= 0 ? "không còn SP cần gắn" : $"cần gắn {k} SP";
        try
        {
            TienDoVongTuDong? ban = null;
            lock (_khoaBang)
            {
                if (_banTienDo is not { DangChay: true } hien) return;
                var tenHien = string.IsNullOrWhiteSpace(ten) ? "—" : ten;
                _trangThaiSlot[slotDem] = new TrangThaiMotTienTrinh(slotDem, "Đã đếm xong", tenHien, tom);
                foreach (var x in _trangThaiSlot.Keys.Where(s => s != slotDem).ToList())
                {
                    if (_trangThaiSlot[x].TrangThai == "Tạm ngắt") continue;
                    _trangThaiSlot[x] = k > 0
                        ? new TrangThaiMotTienTrinh(x, "Chuẩn bị gắn", tenHien, $"Đợi chia {k} SP từ bộ đệm…")
                        : new TrangThaiMotTienTrinh(x, "Chờ shop kế", "—", "Shop không còn SP cần gắn");
                }
                ban = k <= 0
                    ? SaoBang_NoLock(BangTienDoVong.GhiKetQua(hien, khoa, ten, true, null, tom))
                    : SaoBang_NoLock(BangTienDoVong.TraVeChuaToi(hien, khoa, ten, tom));
                _banTienDo = ban;
            }
            if (ban is not null) GoiTienDo(ban);
        }
        catch { /* phụ */ }
    }

}
