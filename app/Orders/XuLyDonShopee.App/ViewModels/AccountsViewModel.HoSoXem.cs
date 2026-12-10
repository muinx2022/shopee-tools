using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// <b>Cửa sổ XEM</b> ("Mở list shop" / Product Man "Mở shop") chạy trên hồ sơ Brave THỨ HAI của tài khoản
/// (<see cref="BrowserProfilePaths.ForAccountXem"/>) và làn cầu nối thứ hai (<see cref="LanCauNoi.Xem"/>, cổng 47822),
/// SONG SONG với check đơn và các lát cắt KM/Combo/Flash (plans/2026-12-09-ho-so-xem-rieng-cho-mo-shop.md).
/// <para>Ngăn trạng thái này TÁCH HẲN khỏi ngăn chính (<c>_bridgeRunning</c>, <c>_bridgeCts</c>, <c>_bridgeSession</c>,
/// <c>_pocProcess</c>, <c>_pocAccountId</c>): khung xem không bao giờ huỷ/giết thứ gì của ngăn chính và ngăn chính
/// (<c>DongCuaSoCuLai</c>, <c>finally</c> của <see cref="ChayLatCatAsync"/>, <c>Run</c>/<c>RunSelected</c>/<c>TruyCapTk</c>)
/// không bao giờ giết cửa sổ xem.</para>
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Phiên cầu nối (làn Xem) của lượt xem đang chạy; null = không có.</summary>
    private OrdersBridgeSession? _xemPhien;

    /// <summary>Nguồn huỷ của lượt xem đang chạy ("Đóng cửa sổ" / các nút Dừng → cancel).</summary>
    private CancellationTokenSource? _xemCts;

    /// <summary>Đang chạy khung xem (từ lúc nhận lệnh tới khi thân lệnh xong) → chặn mở đúp. Chỉ ngăn xem này đọc nó.</summary>
    private bool _xemDangMo;

    /// <summary>Hoàn tất khi lượt xem đang chạy THOÁT HẲN (cuối <c>finally</c> của <see cref="MoTrenHoSoXemAsync"/>) — "Tự động Product Man" huỷ lượt cũ rồi chờ nó thoát trước khi mở lượt mới (kẻo bị trả <c>DangBan</c>). null = chưa có lượt nào.</summary>
    private TaskCompletionSource? _xemThoatTcs;

    /// <summary>Tên việc của lượt xem đang chạy — câu "đang bận" của lượt bấm đúp / Mở shop dùng.</summary>
    private string? _xemTenViec;

    /// <summary>Tài khoản của cửa sổ xem đang mở / đang mở dở; null = không có. Đặt TRƯỚC khi phóng trình duyệt.</summary>
    private long? _xemTaiKhoan;

    /// <summary>Shop Product Man (<c>sellerShopId</c>) mà "Mở shop" vừa đưa cửa sổ xem tới; null = cửa sổ không do "Mở shop" mở thành công
    /// (Mở list shop / đang mở dở / không có). Xoá mỗi lượt xem mới. Product Man chỉ được mở link SP lên cửa sổ xem khi khớp shop này.</summary>
    private long? _xemSellerShopId;

    /// <summary>Tiến trình Brave của cửa sổ xem còn để lại cho người dùng thao tác (hồ sơ xem, KHÔNG phải <c>_pocProcess</c>).</summary>
    private System.Diagnostics.Process? _xemCuaSo;

    /// <summary>
    /// Còn cửa sổ Brave của hồ sơ xem đang sống hay không. Nuốt lỗi như <see cref="CuaSoXemDangMo"/> (property BINDING đọc,
    /// ném là vỡ cả màn hình).
    /// </summary>
    public bool CuaSoHoSoXemDangMo
    {
        get
        {
            try { return _xemCuaSo is { HasExited: false }; }
            catch { return false; }
        }
    }

    /// <summary>Khung xem đang chạy (đang mở dở / chờ đăng nhập / chờ nhập mã) — chưa chắc đã có cửa sổ.</summary>
    internal bool DangMoHoSoXem => _xemDangMo;

    /// <summary>Tài khoản đang giữ cửa sổ xem (hoặc đang mở dở nó); null = không ai.</summary>
    internal long? TaiKhoanCuaSoHoSoXem => _xemTaiKhoan;

    /// <summary>Ngăn xem đang có thứ gì cần đóng không: cửa sổ còn sống HOẶC khung đang mở dở.</summary>
    private bool NganXemDangDung => CuaSoHoSoXemDangMo || _xemDangMo;

    /// <summary>Cửa sổ xem hiện thuộc về <paramref name="accountId"/> (và còn sống / đang mở dở).</summary>
    private bool CuaSoHoSoXemThuocTaiKhoan(long accountId)
        => _xemTaiKhoan == accountId && NganXemDangDung;

    /// <summary>
    /// CHỖ NỐI TEST: thân việc "Mở list shop" trên phiên cầu nối làn Xem. Mặc định = đường THẬT, phóng Brave. Test PHẢI thay
    /// bằng bản giả — khung dựng phiên nhưng chỉ <c>MoDenDanhSachShopAsync</c> mới phóng trình duyệt.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, CancellationToken, Task<OrdersBridgeSliceResult>> ThanMoListShop { get; set; }
        = (phien, login, ct) => phien.MoDenDanhSachShopAsync(login, napProductMan: true, ct);

    /// <summary>
    /// CHỖ NỐI TEST: đưa cửa sổ Brave của hồ sơ xem ra trước (khôi phục nếu đang thu nhỏ). Mặc định = <see cref="WindowFocus.BringToFront"/>
    /// — cùng helper mà ngăn chính dùng khi nhảy tới cửa sổ shop. Test thay bằng bản đếm để khỏi đụng API cửa sổ thật.
    /// </summary>
    internal Action<System.Diagnostics.Process?> DuaCuaSoXemLenTruoc { get; set; } = WindowFocus.BringToFront;

    /// <summary>
    /// Đã TỪNG có lượt xem chạy trong VM này (đặt khi vào khung). Dọn bản chép tạm làn Xem chỉ khi cờ này bật: gốc tạm
    /// <c>od-ho-so-xem-*</c> là của CẢ MÁY — một VM chưa từng mở cửa sổ xem (VM test, Dispose lúc thoát khi chưa mở gì) mà xoá
    /// nó thì có thể xoá bản chép của một cửa sổ xem đang chạy ở tiến trình khác.
    /// </summary>
    private bool _xemTungChay;

    /// <summary>Cửa sổ xem hiện có được mở RIÊNG cho một lượt "Xoá bản nháp" (app-config của nó có cờ <c>deleteDrafts</c> + khoá điều khiển còn hiệu lực) — cửa sổ đó KHÔNG BAO GIỜ được dùng lại cho việc khác
    /// (Mở list shop chỉ "đưa lên trước" khi cờ này false) và bị ĐÓNG ngay khi lượt xoá kết thúc. Đặt khi thân lệnh Xoá bản nháp bắt đầu; xoá khi cửa sổ bị đóng / quên chủ.</summary>
    private bool _xemChoXoaNhap;

    /// <summary>Cửa sổ xem hiện có đang mang quyền xoá bản nháp không (chỉ để test soi).</summary>
    internal bool CuaSoXemChoXoaNhap => _xemChoXoaNhap;

    /// <summary>
    /// CHỖ NỐI TEST: dọn bản chép extension tạm của làn Xem (có token Hub) — mặc định xoá thật dưới %TEMP%. Tham số = mốc UTC lúc
    /// lên lịch dọn: chỉ xoá thư mục tạo TRƯỚC mốc (lượt mở xen vào giữa tạo bản chép mới thì không bị xoá).
    /// </summary>
    internal Action<DateTime> DonTamLanXem { get; set; } = moc => OrdersBridgeSession.DonBanChepTamCuaLan(LanCauNoi.Xem, moc);

    /// <summary>
    /// <b>Khung xem</b>: mở một lượt trên hồ sơ xem + làn Xem rồi để cửa sổ lại cho người dùng.
    /// <para><b>KHÔNG mượn hồ sơ chính</b> (không <c>MuonHoSoAsync</c>, không dừng phiên nào), <b>KHÔNG xin khoá xuyên máy</b>
    /// <c>orders:&lt;login&gt;</c>, KHÔNG <c>_bridgeRunning</c>/<c>TenLatCatDangChay</c>/<c>LatCatDoi</c>, KHÔNG <c>TraHoSo</c>.
    /// Lý do (plan 2026-12-09 §1 quyết định 5–6, cuộc thử tay cùng ngày): hai hồ sơ + hai cổng nên không tranh gì với check
    /// đơn; xin khoá là SAI vì phiên check đơn cùng máy đang giữ cùng khoá — hub cấp lại cho cùng <c>machine_id</c> rồi lượt
    /// nhả của bên đi trước xoá dòng của bên kia (lỗi đã cắn ba lần, xem <c>finally</c> của <see cref="ChayLatCatAsync"/>).</para>
    /// <para>Chỉ chốt trong chính ngăn xem: đang có lượt xem khác ⇒ <see cref="KieuKetCucLatCat.DangBan"/>. Mở cho tài khoản
    /// khác khi cửa sổ cũ còn ⇒ cửa sổ cũ bị đóng (cả máy một cửa sổ xem, cổng cố định).</para>
    /// <para><paramref name="dungLaiCuaSoCungTaiKhoan"/> (chỉ "Mở list shop"): cửa sổ xem còn sống và đúng của tài khoản này ⇒ chỉ đưa nó lên trước,
    /// không phóng lại, không giết. Tài khoản khác / cửa sổ đã thoát ⇒ mở như thường.</para>
    /// <para>Chỗ móc cho việc gắn video sau này: <see cref="LanCauNoi.Xem"/>, tham số <paramref name="than"/>, <see cref="DangMoHoSoXem"/>.</para>
    /// </summary>
    internal async Task MoTrenHoSoXemAsync(
        string tenViec,
        string cauBatDau,
        string trangThaiBatDau,
        Func<OrdersBridgeSession, OrdersLoginParams, CancellationToken, Task<KetLuanLatCat>> than,
        bool doVaoLuoiShops = false,
        long? accountIdChiDinh = null,
        Action<KetCucLatCat>? baoKetCuc = null,
        bool dungLaiCuaSoCungTaiKhoan = false)
    {
        if ((accountIdChiDinh ?? _editingId) is not long accountId)
        {
            BaoKetCucLatCat(baoKetCuc, new KetCucLatCat(KieuKetCucLatCat.KhongCoTaiKhoan, "chưa chọn tài khoản"));
            return;
        }

        var acc = _services.Accounts.GetById(accountId);
        if (acc is null && accountIdChiDinh is not null)
        {
            // Tài khoản được CHỈ ĐỊNH (ô chọn ở ribbon) mà không còn trong danh sách (đã xoá sau khi chọn): TỪ CHỐI, không rơi về EditEmail (sẽ mở nhầm tài khoản đang gõ dở).
            const string khongCon = "Tài khoản đã chọn không còn trong danh sách (đã bị xoá?) — chọn lại tài khoản ở ô chọn rồi bấm lại.";
            BusyStatus = khongCon;
            BaoKetCucLatCat(baoKetCuc, new KetCucLatCat(KieuKetCucLatCat.KhongCoTaiKhoan, khongCon));
            return;
        }
        var email = acc?.Email ?? EditEmail;

        if (_xemDangMo)
        {
            _services.Log.Append(email, $"Đang {ThuongHoaChuDau(_xemTenViec ?? tenViec)} rồi — đợi xong hoặc bấm 'Đóng cửa sổ'.");
            BaoKetCucLatCat(baoKetCuc, new KetCucLatCat(KieuKetCucLatCat.DangBan, _xemTenViec));
            return;
        }

        // Chỉ "Mở list shop" bật cờ này. Cửa sổ xem của CHÍNH tài khoản này còn sống ⇒ KHÔNG phóng lại (phóng lại = giết nó): người dùng hay
        // dùng cửa sổ xem cho việc thủ công dài (gắn video bằng extension), bấm nhầm lần nữa mà mất cửa sổ là mất việc đang làm dở.
        // "Mở shop" (Product Man) KHÔNG bật cờ: nó phải điều hướng tới đúng shop nên cần phiên cầu nối mới.
        if (dungLaiCuaSoCungTaiKhoan && CuaSoHoSoXemDangMo && _xemTaiKhoan == accountId && !_xemChoXoaNhap)
        {
            DuaCuaSoXemLenTruoc(_xemCuaSo);
            const string nhat = "Cửa sổ xem của tài khoản này đang mở — đưa lên trước, KHÔNG mở lại (muốn mở mới thì bấm 'Đóng cửa sổ' trước).";
            _services.Log.Append(email, nhat);
            BusyStatus = nhat;
            BaoKetCucLatCat(baoKetCuc, new KetCucLatCat(KieuKetCucLatCat.HoanTat, nhat));
            return;
        }

        _xemDangMo = true;
        _xemThoatTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thoatTcs = _xemThoatTcs;
        _xemTungChay = true;
        _xemTenViec = tenViec;
        _xemSellerShopId = null;
        var cts = new CancellationTokenSource();
        _xemCts = cts;
        BaoCoDoiCuaSoXem();

        OrdersBridgeSession? session = null;
        var ketCuc = new KetCucLatCat(KieuKetCucLatCat.Loi, "lượt xem kết thúc mà không rõ lý do");
        try
        {
            // Cửa sổ xem CŨ (cả máy chỉ một cửa sổ xem): đóng, quên chủ — KHÔNG huỷ token (token vừa tạo là của lượt này).
            DongCuaSoHoSoXemCu();

            // Đặt TRƯỚC khi phóng: từ giây này cửa sổ "thuộc về" accountId và các nút Dừng/Đóng/đổi kiểu đăng nhập thấy nó.
            _xemTaiKhoan = accountId;

            void DocXongPicker(IReadOnlyList<ShopListItem> shops)
            {
                DoDanhSachShopVaoLuoi(accountId, shops, luotChayMoi: false);
            }

            session = TaoPhienCauNoi(accountId, acc?.PickupAddress, email,
                doVaoLuoiShops ? DocXongPicker : null, LanCauNoi.Xem);
            _xemPhien = session;

            _services.Log.Append(email, cauBatDau);
            BusyStatus = trangThaiBatDau;

            var login = acc is null
                ? new OrdersLoginParams(EditEmail, string.Empty, null, null)
                : VaoThangBanHang.DungLoginChoVong(acc, _services.Results);

            KetLuanLatCat ketLuan;
            try
            {
                ketLuan = await than(session, login, cts.Token);
            }
            finally
            {
                if (cts.IsCancellationRequested)
                {
                    // Chỉ `DongCuaSoHoSoXem` huỷ token này: người dùng đã bấm Đóng/Dừng giữa lúc đang phóng. `DongCuaSoHoSoXemCu` chỉ giết
                    // được tiến trình ĐÃ gán vào phiên lúc bấm; Brave vừa phóng xong sau đó (Process gán muộn) sẽ sống sót. KHÔNG nhận nó làm
                    // cửa sổ để lại — giết luôn, để lượt bị huỷ không bao giờ để cửa sổ và kết cục không thành "đã đóng" mà WindowOpen=true.
                    try { if (session.Process is { HasExited: false } p) { p.Kill(entireProcessTree: true); } }
                    catch { /* bỏ qua */ }
                }
                else
                {
                    // Gán lại CẢ CẶP (cùng lý do với ngăn chính): đóng giữa lúc đang phóng thì Cu đã xoá chủ mà Process vừa được gán.
                    _xemCuaSo = session.Process;
                    _xemTaiKhoan = accountId;
                    TheoDoiCuaSoHoSoXemThoat(_xemCuaSo);
                }
                BaoCoDoiCuaSoXem();
            }

            _services.Log.Append(email, ketLuan.Nhat);
            BusyStatus = ketLuan.TrangThai;
            ketCuc = new KetCucLatCat(KieuKetCucLatCat.HoanTat, ketLuan.Nhat);
        }
        catch (OperationCanceledException)
        {
            _services.Log.Append(email, $"Đã hủy {ThuongHoaChuDau(tenViec)}.");
            BusyStatus = $"Đã hủy {ThuongHoaChuDau(tenViec)}.";
            ketCuc = new KetCucLatCat(KieuKetCucLatCat.BiHuy, null);
        }
        catch (Exception ex)
        {
            _services.Log.Append(email, $"Lỗi {ThuongHoaChuDau(tenViec)}: " + ex.Message);
            BusyStatus = $"Lỗi {ThuongHoaChuDau(tenViec)}: " + ex.Message;
            ketCuc = new KetCucLatCat(KieuKetCucLatCat.Loi, ex.Message);
        }
        finally
        {
            // Nhả cổng 47822 (kênh WS chết dù cửa sổ còn sống; extension cửa sổ xem chỉ nối lại lúc lượt sau mở cổng).
            try { session?.Dispose(); } catch { /* bỏ qua */ }
            _xemPhien = null;
            try { cts.Dispose(); } catch { /* bỏ qua */ }
            if (ReferenceEquals(_xemCts, cts)) { _xemCts = null; }

            _xemDangMo = false;
            _xemTenViec = null;
            if (!CuaSoHoSoXemDangMo)
            {
                // Không còn cửa sổ nào (lỗi trước lúc mở / bị đóng giữa chừng): quên chủ + dọn bản chép tạm.
                _xemCuaSo = null;
                _xemTaiKhoan = null;
                _xemChoXoaNhap = false;
                DonTamLanXemNenSau();
            }
            BaoCoDoiCuaSoXem();

            // CUỐI CÙNG, sau mọi dọn dẹp.
            BaoKetCucLatCat(baoKetCuc, ketCuc);
            thoatTcs.TrySetResult();
        }
    }

    /// <summary>Hạn chờ lượt xem cũ thoát hẳn sau khi huỷ — <see cref="ChoLuotXemThoatAsync"/>. Lượt bị huỷ thoát trong vài giây (thân lệnh tôn trọng token); quá hạn là có gì đó kẹt.</summary>
    internal static TimeSpan HanChoLuotXemThoat { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Chờ lượt xem đang chạy (nếu có) THOÁT HẲN. Trả <c>true</c> = không còn lượt nào (hoặc vừa thoát); <c>false</c> = quá <see cref="HanChoLuotXemThoat"/> mà vẫn chưa thoát.
    /// Gọi sau <see cref="DongCuaSoHoSoXem"/> (huỷ token) — chờ mà không huỷ thì chờ cả lượt.
    /// </summary>
    internal async Task<bool> ChoLuotXemThoatAsync(CancellationToken ct = default)
    {
        if (!_xemDangMo || _xemThoatTcs is not { } tcs) { return true; }
        // ct huỷ (người dùng bấm Dừng lúc đang chờ): thôi chờ ngay, trả false — caller đọc token để biết là bị huỷ.
        var xong = await Task.WhenAny(tcs.Task, Task.Delay(HanChoLuotXemThoat, ct)).ConfigureAwait(true);
        return ReferenceEquals(xong, tcs.Task) || !_xemDangMo;
    }

    /// <summary>
    /// <b>Huỷ lượt xem đang chạy + đóng cửa sổ xem</b> — đường của nút "Đóng cửa sổ" (khi ngăn xem đang dùng) và các nút Dừng.
    /// KHÔNG đụng ngăn chính. Dọn bản chép extension tạm của làn Xem (nền, best-effort) để token Hub không nằm lại.
    /// </summary>
    internal void DongCuaSoHoSoXem()
    {
        try { _xemCts?.Cancel(); } catch { /* bỏ qua */ }
        DongCuaSoHoSoXemCu();
        DonTamLanXemNenSau();
    }

    /// <summary>
    /// <b>CHỈ đóng cửa sổ xem còn sót</b> rồi quên chủ — không huỷ token (khung xem cần đúng phần này lúc mở lượt mới: token
    /// vừa tạo là của lượt sắp chạy). Giết cả tiến trình đang mở dở (<c>_xemPhien.Process</c>) lẫn cửa sổ để lại.
    /// </summary>
    private void DongCuaSoHoSoXemCu()
    {
        var dangMo = _xemPhien?.Process;
        try { if (dangMo is { HasExited: false }) dangMo.Kill(entireProcessTree: true); }
        catch { /* bỏ qua */ }

        try { if (_xemCuaSo is { HasExited: false }) _xemCuaSo.Kill(entireProcessTree: true); }
        catch { /* bỏ qua */ }
        _xemCuaSo = null;
        _xemTaiKhoan = null;
        _xemChoXoaNhap = false;   // cửa sổ mang quyền xoá đã bị đóng / quên chủ: lượt xem kế tiếp phải mở bản mới (không cờ)
        BaoCoDoiCuaSoXem();
    }

    /// <summary>
    /// Dọn bản chép tạm làn Xem trong nền, best-effort. Bỏ qua khi lượt xem khác đang mở / cửa sổ còn sống: dọn lúc đó là xoá
    /// bản chép của chính cửa sổ đang chạy.
    /// </summary>
    private void DonTamLanXemNenSau()
    {
        // QUYẾT ĐỊNH TRÊN LUỒNG UI (nơi các trường này được ghi), không phải trên thread-pool: quyết định muộn thì một lượt mở vừa
        // bắt đầu giữa chừng đã tạo bản chép `ext-<guid>` mới mà bước dọn vẫn xoá. VM chưa từng chạy lượt xem thì không đụng gốc tạm
        // dùng chung của cả máy. Mốc `moc` chặn nốt khe còn lại: lượt mở xen vào SAU lúc này tạo thư mục mới hơn mốc ⇒ sống sót.
        if (!_xemTungChay || _xemDangMo || CuaSoHoSoXemDangMo) { return; }
        var don = DonTamLanXem;
        var moc = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try { don(moc); }
            catch { /* best-effort */ }
        });
    }

    /// <summary>
    /// Theo dõi cửa sổ xem: người dùng tự bấm X ⇒ quên nó, báo đổi nút, dọn bản chép tạm. KHÔNG <c>TraHoSo</c> — cửa sổ xem
    /// không mượn hồ sơ chính nên không có gì để trả. Chốt danh tính: chỉ dọn khi <see cref="_xemCuaSo"/> VẪN là tiến trình vừa
    /// thoát (lượt mở kế đã thay cửa sổ khác thì sự kiện muộn của cửa sổ cũ không được xoá cửa sổ mới / dọn bản chép của nó).
    /// </summary>
    private void TheoDoiCuaSoHoSoXemThoat(System.Diagnostics.Process? p)
    {
        if (p is null) { return; }
        try
        {
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => RunOnUi(() =>
            {
                if (!ReferenceEquals(_xemCuaSo, p)) { return; }
                _xemCuaSo = null;
                if (!_xemDangMo) { _xemTaiKhoan = null; _xemChoXoaNhap = false; }
                BaoCoDoiCuaSoXem();
                DonTamLanXemNenSau();
            });
        }
        catch { /* tiến trình có thể đã chết / không gắn được */ }
    }
}
