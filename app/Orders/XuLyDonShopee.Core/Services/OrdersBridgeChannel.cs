using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Shopee.Toolkit.Ws;

namespace XuLyDonShopee.Core.Services;

/// <summary>
/// Chặng chờ dở bị CẦU NỐI RỚT GIỮA CHỪNG: lệnh đã bay sang extension rồi WebSocket mới đứt ⇒ lệnh đó mất hẳn
/// (extension nối lại nhưng C# <b>KHÔNG tự gửi lại</b> — <c>prepareNextOrder</c> là thao tác THẬT, gửi lại có
/// thể chuẩn bị nhầm thêm một đơn). Khác hẳn timeout thường, nơi extension vẫn cầm lệnh mà làm chậm.
/// <para>Kế thừa <see cref="TimeoutException"/> cố ý: mọi chỗ đang <c>catch (TimeoutException)</c> best-effort
/// (set địa chỉ khác, tải lại phiếu thiếu, đóng tab shop) giữ NGUYÊN hành vi cũ; ai cần phân biệt thì bắt
/// riêng kiểu này TRƯỚC nhánh <see cref="TimeoutException"/>.</para>
/// </summary>
internal sealed class CauNoiRotGiuaChangException : TimeoutException
{
    public CauNoiRotGiuaChangException(string message) : base(message) { }
}

/// <summary>Extension không báo NHẬN lệnh <c>sellerApp</c> trong hạn (bản extension cũ không biết lệnh, hoặc chưa nạp lại): ném từ <see cref="OrdersBridgeChannel.AwaitSellerAppAsync"/> khi có <c>hanNhan</c>.</summary>
internal sealed class ExtensionKhongNhanLenhException : TimeoutException
{
    public ExtensionKhongNhanLenhException(TimeSpan han) : base($"Quản lý SP: extension Đơn hàng không nhận lệnh sellerApp sau {han.TotalSeconds:0} giây (bản extension cũ?).") { }
}

/// <summary>
/// Nhớ chặng TCS ĐANG được await để khi extension báo <c>error</c> ta CHỈ fault đúng chặng đó — không fault
/// hàng loạt TCS không ai await (11 chặng → 10 exception mồ côi → <c>UnobservedTaskException</c>). Các chặng
/// không được await được để NGUYÊN (pending → GC lặng, KHÔNG raise unobserved) rồi
/// <see cref="OrdersBridgeChannel.ResetStages"/> thay mới.
/// <para>Cũng là chỗ RÚT NGẮN hạn của chặng đang chờ khi socket đứt — xem <see cref="RutNganHanKhiDut"/>.</para>
/// <para>Lớp riêng (internal) để test được cơ chế mà không cần mở trình duyệt.</para>
/// </summary>
internal sealed class StageWaiter
{
    private volatile Action<Exception>? _faultCurrent;
    private volatile ChangDangCho? _changHienTai;

    /// <summary>Await <paramref name="tcs"/> (kèm timeout + ct) đồng thời ĐĂNG KÝ nó là "chặng hiện tại":
    /// <see cref="FaultCurrent"/> sẽ fault ĐÚNG tcs này, <see cref="RutNganHanKhiDut"/> rút đúng hạn của nó.
    /// Khôi phục chặng trước ở finally (các flow tuần tự nên thường là null giữa hai chặng).</summary>
    public async Task<T> AwaitAsync<T>(TaskCompletionSource<T> tcs, TimeSpan timeout, CancellationToken ct)
    {
        var prevFault = _faultCurrent;
        var prevChang = _changHienTai;
        using var chang = new ChangDangCho(timeout);
        _faultCurrent = ex => tcs.TrySetException(ex);
        _changHienTai = chang;
        try { return await chang.ChoAsync(tcs.Task, ct).ConfigureAwait(false); }
        finally { _faultCurrent = prevFault; _changHienTai = prevChang; }
    }

    /// <summary>Fault CHỈ chặng đang chờ (nếu có). Không có ai chờ → no-op (không tạo task mồ côi).</summary>
    public void FaultCurrent(Exception ex) => _faultCurrent?.Invoke(ex);

    /// <summary>
    /// Socket vừa ĐỨT trong lúc một chặng đang chờ ⇒ RÚT NGẮN hạn còn lại của chặng đó xuống tối đa
    /// <paramref name="choNoiLai"/> tính từ BÂY GIỜ.
    /// <para><b>Cố ý KHÔNG fault ngay</b>: ngày 10/08/2026 có 15 nhịp đứt trong một giờ mà 14 nhịp vô hại
    /// (extension nối lại trong 1 giây và vẫn trả lời đúng). Fault ngay là giết oan 14 lượt để cứu 1.</para>
    /// </summary>
    /// <returns><c>true</c> nếu ĐANG có chặng chờ dở (để caller ghi nhật ký); không có ai chờ → no-op.</returns>
    public bool RutNganHanKhiDut(TimeSpan choNoiLai)
    {
        var chang = _changHienTai;
        if (chang is null) { return false; }
        chang.RutNganHan(choNoiLai);
        return true;
    }

    /// <summary>
    /// HẠN của MỘT chặng đang được await — rút ngắn được giữa chừng. Hạn gốc dài (Prepare 300s) là ngân sách
    /// cho extension LÀM VIỆC; khi socket đứt sau lúc lệnh đã bay thì lệnh mất hẳn, chờ nốt hạn gốc chỉ là chờ
    /// mù (13:32 → 13:37 ngày 10/08/2026: trọn 300s im lặng rồi mới ném, cả vòng chết theo).
    /// </summary>
    private sealed class ChangDangCho : IDisposable
    {
        private readonly CancellationTokenSource _hanCts = new();

        /// <summary>Hạn UTC hiện hành (ticks) — đọc/ghi qua <see cref="Interlocked"/> vì lượt rút hạn đến từ
        /// thread nhận WebSocket, không phải thread đang await.</summary>
        private long _hanTicks;

        /// <summary>Đã có lượt socket đứt TRONG lúc chặng này chờ dở — quyết định ném kiểu ngoại lệ nào.</summary>
        private volatile bool _rotGiuaChang;

        public ChangDangCho(TimeSpan han)
        {
            _hanTicks = (DateTime.UtcNow + han).Ticks;
            _hanCts.CancelAfter(han);
        }

        /// <summary>Kéo hạn về <c>bây giờ + <paramref name="conLai"/></c>. CHỈ RÚT NGẮN, không bao giờ NỚI:
        /// chặng vốn ngắn hơn (đọc DOM 30s) phải giữ nguyên hạn gốc của nó.</summary>
        public void RutNganHan(TimeSpan conLai)
        {
            _rotGiuaChang = true;
            var ticksMoi = (DateTime.UtcNow + conLai).Ticks;
            long cu;
            do
            {
                cu = Interlocked.Read(ref _hanTicks);
                if (ticksMoi >= cu) { return; }
            }
            while (Interlocked.CompareExchange(ref _hanTicks, ticksMoi, cu) != cu);

            // Chặng có thể vừa xong + Dispose xen giữa — hạn không còn ý nghĩa nữa, bỏ qua.
            try { _hanCts.CancelAfter(conLai); } catch (ObjectDisposedException) { }
        }

        /// <summary>Chờ <paramref name="task"/> tới khi xong / hết hạn / user Dừng.</summary>
        public async Task<T> ChoAsync<T>(Task<T> task, CancellationToken ct)
        {
            using var gop = CancellationTokenSource.CreateLinkedTokenSource(_hanCts.Token, ct);
            try
            {
                return await task.WaitAsync(gop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Hết hạn chặng — KHÔNG phải user bấm Dừng (nhánh đó để OperationCanceledException đi tiếp như cũ).
                throw _rotGiuaChang
                    ? new CauNoiRotGiuaChangException(
                        "Cầu nối rớt giữa chặng — lệnh đã gửi bị mất, không chờ thêm (KHÔNG tự gửi lại).")
                    : new TimeoutException("Hết thời gian chờ phản hồi từ extension.");
            }
        }

        public void Dispose() => _hanCts.Dispose();
    }
}

/// <summary>
/// <b>KÊNH LỆNH của một phiên cầu nối</b>: giữ <see cref="WebSocketServer"/> trên cổng loopback, nhận message
/// extension gửi về và HOÀN TẤT đúng "chặng" đang chờ. Tách khỏi <see cref="OrdersBridgeSession"/> (đợt dọn
/// 2026-07-30) vì phần này KHÔNG đụng trình duyệt — chạy được trên cổng bất kỳ với một client WebSocket giả làm
/// extension, nên test được cả fan-out captcha/lỗi lẫn timeout từng chặng.
/// <para>
/// Message đến xử lý ĐỒNG BỘ trong handler — rút mọi giá trị cần thiết ra (dạng chuỗi) rồi mới đẩy vào
/// <see cref="TaskCompletionSource"/>, KHÔNG giữ tham chiếu <see cref="JsonDocument"/> qua ranh giới async.
/// </para>
/// <para>
/// Quy ước dùng: chặng nào gửi lệnh rồi mới chờ thì gọi <c>Arm…()</c> (tạo TCS MỚI) NGAY TRƯỚC khi
/// <see cref="SendAsync"/>, rồi <see cref="AwaitAsync"/> chính TCS đó; chặng dùng lại TCS của
/// <see cref="ResetStages"/> (lát cắt đầu phiên) thì await thẳng property tương ứng.
/// </para>
/// </summary>
internal sealed class OrdersBridgeChannel : IDisposable
{
    /// <summary>Cổng cầu nối CỐ ĐỊNH — extension dùng cổng này khi hash <c>#_od_ws</c> bị rụng lúc Shopee redirect
    /// trang đăng nhập (khớp <c>DEFAULT_PORT</c> trong extension). Một phiên/lần test nên cố định là đủ.</summary>
    public const int BridgePort = 47821;

    /// <summary>Mốc chuỗi nhận diện lỗi "MẤT NGỮ CẢNH TAB SHOP" mà extension báo về khi service worker vừa bị
    /// dựng lại (PHẢI là một phần của <c>LOI_MAT_TAB_SHOP</c> trong <c>extensions/shopee-orders/core.js</c> — có
    /// test khoá khớp, đổi một bên là gãy). <see cref="OrdersBridgeSession.LaLoiCauNoi"/> dùng mốc này để xếp
    /// lỗi đó vào nhóm "rơi oan vì cầu nối": trang Seller Centre không hỏng, chỉ là hạ tầng cầu nối vừa chết đi
    /// sống lại — shop xứng đáng một lượt thử lại cuối vòng thay vì mất trọn vòng.</summary>
    internal const string MocLoiMatTabShop = "mất ngữ cảnh tab shop";

    /// <summary>Mốc chuỗi nhận diện lỗi "bấm Chi tiết rồi chờ hết hạn mà tab shop không mở" mà extension báo về
    /// (PHẢI là một phần của câu lỗi 30s trong <c>extensions/shopee-orders/flow-shop.js</c> — có test khoá khớp,
    /// đổi một bên là gãy).
    /// <para>Nhật ký 11–17/08/2026: 18 lần lỗi này, gom thành 6 chuỗi ĐÚNG 3 shop liên tiếp, mỗi chuỗi giết trọn
    /// một vòng. Bản chất là hạ tầng cầu nối (tab shop mồ côi + service worker MV3 chết theo chu kỳ) chứ KHÔNG
    /// phải trang Seller Centre hỏng — nên <see cref="OrdersBridgeSession.LaLoiCauNoi"/> xếp nó vào nhóm "rơi oan
    /// vì cầu nối" và shop dính nó được một lượt thử lại cuối vòng.</para>
    /// <para>An toàn với ràng buộc sống còn "không chạy lại shop đã in phiếu": lỗi này rơi ở bước ĐẦU TIÊN của
    /// shop (<c>openShopDetail</c>), chưa hề gửi <c>prepareNextOrder</c>; và
    /// <see cref="OrdersBridgeSession.NenThuLaiShopRoiOan"/> vẫn xét <c>DaGuiChuanBiHang</c> TRƯỚC mọi thứ.</para></summary>
    internal const string MocLoiKhongMoDuocTabShop = "chưa thấy tab shop mở";

    /// <summary>Mốc chuỗi nhận diện lỗi "về trang chủ nhưng SHOP ĐANG ĐĂNG NHẬP KHÁC shop đang chạy" mà extension báo khi
    /// <c>closeShopTab</c> direct (PHẢI là một phần của câu lỗi trong <c>doCloseShopTabDirect</c> ở
    /// <c>extensions/shopee-orders/flow-shop.js</c> — có test khoá khớp). <see cref="ShopFlowRunner.DongTabShopAsync"/> nhận ra nó
    /// và trả <see cref="KetQuaVePicker.KhacShop"/>: KHÔNG gửi lại, vòng dừng hẳn như đường đọc shop.</summary>
    internal const string MocLoiKhacShopKhiDongTab = "khác shop đang chạy";

    /// <summary>
    /// TRẦN CHỜ của từng chặng cầu nối. Gom về đây (lớp sở hữu các chặng) vì trước đây là số trần rải khắp
    /// <see cref="OrdersBridgeSession"/> + <see cref="ShopFlowRunner"/> — sửa hạn một chặng phải đi tìm, và
    /// hai chỗ cùng chặng dễ lệch nhau. Mỗi tên khớp ĐÚNG một chặng (<c>Arm…</c>/property cùng tên).
    /// <para>Giá trị GIỮ NGUYÊN như trước khi đặt tên — đợt này chỉ đặt tên, KHÔNG nới/siết chặng nào.</para>
    /// </summary>
    internal static class ChoChang
    {
        /// <summary>Extension nối cầu sau khi trình duyệt mở (chặng <see cref="OrdersBridgeChannel.Ready"/>).</summary>
        internal static readonly TimeSpan Ready = TimeSpan.FromSeconds(45);

        /// <summary>SSO "Kênh Người bán" → về trang chọn shop: đi qua nhiều lần redirect của Shopee nên rộng nhất
        /// trong nhóm điều hướng.</summary>
        internal static readonly TimeSpan AtSeller = TimeSpan.FromSeconds(120);

        /// <summary>
        /// Tài khoản "vào thẳng banhang": TỔNG thời gian ĐỨNG CHỜ người dùng tự đăng nhập (mật khẩu, mã xác minh,
        /// captcha) trên banhang.shopee.vn. App không điền gì hộ nên hạn phải đủ cho người ngồi gõ mã; 15 phút khớp
        /// hạn chờ nhập mã bên đường subaccount. Hết hạn mà chưa vào được ⇒ báo lỗi, người dùng bấm Chạy lại.
        /// <para>Hạn này KHÔNG phải một chặng chờ liền mạch: <see cref="OrdersBridgeSession.VaoThangQuaCauNoiAsync"/>
        /// cắt nó thành các lát <see cref="LatChoDangNhapTay"/> — xem lý do ở hằng đó.</para>
        /// </summary>
        internal static readonly TimeSpan DangNhapTay = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Một LÁT của <see cref="DangNhapTay"/>: mỗi lệnh <c>gotoSellerHome</c> chỉ nhờ extension dò đăng nhập
        /// trong chừng này, hết lát C# gửi lại.
        /// <para><b>Vì sao cắt lát thay vì một chặng 15 phút:</b> cầu nối đứt đều đặn (~240s/lần, nối lại sau 1–10s)
        /// và MỖI lần đứt giữa chặng, <c>StageWaiter.RutNganHanKhiDut</c> kéo hạn chặng đang chờ xuống còn
        /// <see cref="ChoNoiLai"/> (90s) — kể cả khi extension nối lại ngay. Một chặng 15 phút sẽ chết oan ở lần đứt
        /// đầu tiên, giữa lúc người dùng đang gõ mã. Cắt lát thì lần đứt chỉ làm hỏng MỘT lát (≤ 60s) và vòng gửi
        /// lại tiếp tục từ đúng chỗ đó (lệnh <c>gotoSellerHome</c> idempotent, bên extension lệnh mới thay lệnh cũ).</para>
        /// </summary>
        internal static readonly TimeSpan LatChoDangNhapTay = TimeSpan.FromSeconds(60);

        /// <summary>Biên cộng vào hạn chặng của MỘT lát <see cref="LatChoDangNhapTay"/> (extension dò đủ lát rồi mới
        /// im; cộng biên để phản hồi thành công ở sát cuối lát vẫn tới kịp, không bị tính là hết lát).</summary>
        internal static readonly TimeSpan BienLatChoDangNhapTay = TimeSpan.FromSeconds(20);

        /// <summary>Đọc bảng shop ở <c>/portal/shop</c>: extension phân trang qua mọi trang (tới
        /// <c>MAX_SHOP_PAGES</c>) rồi về trang 1; nới 30s → 120s (cùng mức <see cref="Orders"/>) để tài khoản nhiều
        /// trang không hết hạn giữa chừng. Ở chế độ vào thẳng, lệnh <c>readShopList</c> có <c>direct:true</c> và đọc
        /// API <c>shop_info</c> (poll ≤15s) — vẫn nằm gọn trong hạn này.</summary>
        internal static readonly TimeSpan ShopList = TimeSpan.FromSeconds(120);

        /// <summary>Mở "Chi tiết" một shop (có thể phải lật trang trên <c>/portal/shop</c> tìm đúng dòng + trusted
        /// click + chờ tab shop lên). Nới 45s → 90s cho trường hợp cần nhảy/quét qua nhiều trang trước khi bấm.</summary>
        internal static readonly TimeSpan Detail = TimeSpan.FromSeconds(90);

        /// <summary>Đọc số "Chờ Lấy Hàng" trên tab shop (chỉ quét DOM).</summary>
        internal static readonly TimeSpan ToShip = TimeSpan.FromSeconds(30);

        /// <summary>Đọc đơn tab "Tất cả": extension phân trang tới <c>MAX_ORDER_PAGES</c> trang.</summary>
        internal static readonly TimeSpan Orders = TimeSpan.FromSeconds(120);

        /// <summary>
        /// Đặt địa chỉ lấy hàng (mở modal "Sửa Địa chỉ" + chọn tỉnh + Lưu).
        /// <para>Nới 90s → 240s ngày 08/08/2026: extension nay dọn modal thông báo CHẮN trang rồi THỬ LẠI đúng
        /// một lượt (xem <c>flow-address.js/doSetPickupAddress</c>), tức ngân sách phải ôm HAI lượt.</para>
        /// <para>Ngân sách XẤU NHẤT của MỘT lượt ≈ <b>72s</b>: điều hướng ≤20s + sleep 1s + dọn modal ~5s +
        /// tìm tab "Địa Chỉ" ≤10s + sleep 1,2s + tìm địa chỉ khớp tỉnh ≤15s + chờ modal ≤10s + sleep 0,8s +
        /// vòng tick checkbox 8×~1,1s ≈ 9s + Lưu 1,2s + hộp xác nhận 1s. Hai lượt + lượt dọn xen giữa ≈
        /// <b>150s</b>.</para>
        /// <para>Vì sao 240s chứ không phải 180s (biên 30s là quá mỏng): quá hạn ở chặng này KHÔNG chỉ hỏng một
        /// shop — <c>AwaitAsync</c> ném <see cref="TimeoutException"/> → <c>OrdersBridgeSession</c> catch ở
        /// ngoài vòng shop ⇒ <b>cả vòng dừng, KHÔNG ghi banner, KHÔNG gửi cảnh báo</b>, tệ hơn hẳn hành vi cũ.
        /// Cái giá của biên rộng chỉ là: shop hỏng THẬT giữ chỗ lâu hơn trong đúng vòng đó.</para>
        /// </summary>
        internal static readonly TimeSpan Pickup = TimeSpan.FromSeconds(240);

        /// <summary>Trả địa chỉ lấy hàng về "địa chỉ khác" sau khi xử xong (cùng modal, ít bước hơn
        /// <see cref="Pickup"/>).</summary>
        internal static readonly TimeSpan PickupOther = TimeSpan.FromSeconds(60);

        /// <summary>Chuẩn bị hàng MỘT đơn: extension chờ Shopee tạo vận đơn (≤90s) TRƯỚC khi in, rồi chờ tab
        /// phiếu (≤120s) — nới hạn cho đủ cả hai.</summary>
        internal static readonly TimeSpan Prepare = TimeSpan.FromSeconds(300);

        /// <summary>Đóng tab shop, về lại trang chọn shop.</summary>
        internal static readonly TimeSpan CloseShop = TimeSpan.FromSeconds(30);

        /// <summary>"Mở shop" — lệnh <c>highlightShopRow</c>: extension về picker (<c>ensureShopPicker</c> ≤ 30s) rồi dò dòng shop tới 10s để tô sáng. 60s &gt; 30 + 10 +
        /// biên, để gói <c>ok:false</c> của extension tới nơi TRƯỚC khi C# bỏ cuộc (hết giờ chỉ là lưới dự phòng).</summary>
        internal static readonly TimeSpan HighlightShop = TimeSpan.FromSeconds(60);

        /// <summary>Tải LẠI phiếu một đơn: về danh sách "Tất cả" → định vị đơn → in → tải PDF.</summary>
        internal static readonly TimeSpan Redownload = TimeSpan.FromSeconds(180);

        /// <summary>Đọc trang đơn trả hàng (bước phụ cuối vòng).</summary>
        internal static readonly TimeSpan Returns = TimeSpan.FromSeconds(90);

        /// <summary>Đọc số lượng và hạn mức sản phẩm của shop (bước phụ cuối vòng).</summary>
        internal static readonly TimeSpan ProductCount = TimeSpan.FromSeconds(60);

        /// <summary>
        /// "KM của Shop" — lát cắt DÒ DOM (nút chẩn đoán).
        /// <para><b>CÙNG ngân sách với <see cref="KmChay"/>, và bắt buộc phải vậy:</b> nút dò chạy CHÍNH chuỗi 9
        /// bước của luồng thật (<c>flow-km.js/doDumpKm</c> gọi thẳng <c>chayKmChoTabDangMo</c>), kể cả chặng lật
        /// tới <c>TRAN_TRANG_MODAL</c> trang trong modal. Để 240s như bản trước thì lượt dò trên shop nhiều sản
        /// phẩm hết hạn giữa chừng và trả về "hết thời gian chờ" thay vì bản dump — đúng lúc người ta cần nó
        /// nhất (Shopee đổi DOM). Sửa một chỗ mà quên chỗ kia là hai hằng trôi lệch, nên hai xmldoc trỏ vào
        /// nhau — và có test <c>HanChang_KmDump_BangVoi_KmChay</c> khoá đẳng thức này.</para>
        /// </summary>
        internal static readonly TimeSpan KmDump = TimeSpan.FromSeconds(1800);

        /// <summary>
        /// "KM của Shop" — TẠO chương trình cho MỘT shop: 9 bước bằng DOM thuần, mỗi bước còn chờ Vue render.
        /// <para><b>Ngân sách XẤU NHẤT, tính lại 19/08/2026</b> (bản trước để 240s — NGẮN HƠN THẬT gần 4 lần,
        /// tức shop lớn nào cũng hết hạn giữa chừng và bị ghi HỎNG oan):</para>
        /// <list type="bullet">
        /// <item>b1 chờ sidebar ≤20s + chờ điều hướng ≤15s = <b>35s</b></item>
        /// <item>b2 ≈3s · b3 gõ 150 ký tự kiểu người ≈<b>23s</b></item>
        /// <item>b4, b5 mỗi ô: mở picker + chuyển tháng (≤8 lần × ≤5s) + chọn ngày/giờ/phút ≈ <b>23s</b> mỗi ô</item>
        /// <item><b>b6 là chặng chi phối:</b> trần <c>TRAN_TRANG_MODAL</c> trang, mỗi trang ≈ tick 0,9s + chờ
        /// bảng đổi ≤6s ⇒ <b>≈7s/trang</b> ở ca xấu nhất</item>
        /// <item>b7 ≤15s · b8 ≈4s · b9 cuộn + chờ rời trang ≈<b>25s</b></item>
        /// </list>
        /// <para><b>Tính lại 27/08/2026 khi trần trang nới 105 → 200.</b> Phần ngoài b6 cộng lại ≈150s; b6 ở ca
        /// xấu nhất 200 × 7s = 1400s ⇒ tổng ≈ <b>1550s</b> ⇒ đặt <b>1800s</b>. (Số đo THẬT đêm 27/08 nhẹ hơn
        /// nhiều — 4,25s/trang, tức 200 trang ≈ 850s — nhưng ngân sách phải theo ca xấu nhất, vì ca xấu là ca
        /// bảng lắng chậm và phải nhặt bù từng dòng.)</para>
        /// <para>Cái giá của biên rộng chỉ là: một shop hỏng THẬT giữ chỗ lâu hơn. Cái giá của biên hẹp thì nặng
        /// hơn hẳn — chương trình ĐÃ TẠO trên Shopee mà app ghi "hỏng", lượt sau chạy lại là tạo trùng.</para>
        /// <para><b>RÀNG BUỘC HAI CHIỀU với <c>TRAN_TRANG_MODAL</c> ở <c>flow-combo.js</c></b> (xmldoc bên đó trỏ
        /// ngược về đây): nới trần trang mà quên nới hạn này là shop lớn bị ghi HỎNG oan sau khi đã tạo thật.</para>
        /// <para><see cref="KmDump"/> dùng CÙNG con số này (nút dò chạy chính chuỗi 9 bước) — đổi thì đổi cả hai.</para>
        /// </summary>
        internal static readonly TimeSpan KmChay = TimeSpan.FromSeconds(1800);

        /// <summary>
        /// "Flash Sale Của Shop" — lát cắt <b>DÒ DOM</b> (chẩn đoán, CHỈ ĐỌC).
        /// <para><b>NGẮN hơn hẳn <see cref="KmDump"/> (1800s) và đó là chủ đích, không phải quên nới.</b> Lượt dò
        /// Flash Sale không lật trang modal sản phẩm lần nào: nó mở đúng MỘT trang rồi bấm sắp xếp hai lượt và
        /// HỦY. Chặng chi phối của <see cref="KmDump"/> — vòng lật tới 200 trang, ~7s/trang — hoàn toàn không có
        /// ở đây.</para>
        /// <para>Ngân sách XẤU NHẤT: b1 chờ sidebar ≤30s + điều hướng ≤15s = 45s · b2 ≤30s · b3 ≤30s ·
        /// b5 ≤30s · b6 ≈2s · b7 ≤32s · b8 ≤30s · b9 hai cú bấm sắp xếp, mỗi cú chờ bảng vẽ lại ≤12s ⇒ ≈30s ·
        /// b10 ≤8s. Riêng b4 nay là <b>chặng đắt thứ hai</b>: ba lượt CHỜ LỊCH LẮNG, mỗi lượt trần
        /// <c>LANG_TRAN_NHIP × LANG_NHIP_MS</c> = 30 × 400ms = <b>12s</b>, cộng hai lượt chờ đổi tháng ≤8s ⇒
        /// ≈44s. Bước 5 còn có thể lật thêm 2 tháng, mỗi lần lại một lượt chờ lắng ⇒ +24s.</para>
        /// <para><b>NỚI 180s → 300s</b> (thêm vòng chờ lịch lắng) rồi <b>300s → 480s ngày 27/08/2026</b> khi
        /// thêm ba vòng chờ nữa: chờ THÂN TRANG danh sách render (20s), chờ ô khung giờ của TRANG TẠO (30s),
        /// và chờ BẢNG SẢN PHẨM lắng (12s).</para>
        /// <para>Cộng lại ca xấu nhất: b1 45s · b2 <b>80s</b> (20+30+30) · b3 30s · b4 44s · b5 52s · b6 2s ·
        /// b7 32s · b8 30s · b10 8s.</para>
        /// <para><b>b9 nay là chặng ĐẮT NHẤT — tính lại 27/08/2026</b> khi thêm hai tầng chờ sau mỗi cú bấm
        /// sắp xếp: mỗi cú = chờ lớp phủ HIỆN (13×400ms ≈ 5,2s) + chờ nó TẮT (75×400ms = 30s) + chờ bảng lắng
        /// (12s) ≈ <b>47s</b>; ba cú (2 thật + 1 chỉ để ĐO) ⇒ ≈ <b>141s</b>, cộng mốc M0 12s ⇒ ≈ <b>153s</b>.
        /// Nhánh dự phòng "chờ đổi" RẺ HƠN (5,2 + 8 + 12 ≈ 25s/cú) nên không phải ca xấu nhất.</para>
        /// <para>Tổng ca xấu nhất ≈ <b>476s</b> ⇒ <b>NỚI 480s → 600s</b>. 480s không còn biên nào, mà chạm hạn
        /// nghĩa là mất trắng bản dump đúng lúc cần nó nhất.</para>
        /// <para><b>Luồng thật sau này chỉ 2 cú bấm</b> (không có cú ĐO), nên rẻ hơn ~47s.</para>
        /// <para>Đường xanh vẫn rẻ và đó mới là con số thường gặp: mỗi vòng chờ thoát ngay khi có tín hiệu —
        /// thân trang thường render trong 1–2 nhịp, tháng có ngày đỏ lắng sau ~3 nhịp (1,2s). Chỉ ca RỖNG thật
        /// mới phải chờ đủ <c>LANG_NHIP_TOI_THIEU_KHI_RONG</c> ≈ 4,8s.</para>
        /// <para><b>Vì sao PHẢI nới cùng lúc với bản vá</b>: giữ hạn cũ thì chính bản vá làm lượt dò hết hạn
        /// giữa chừng, và nhật ký sẽ báo "hết thời gian chờ" thay vì bản dump — đúng lúc người ta cần nó nhất.
        /// Ràng buộc hai chiều với <c>LANG_TRAN_NHIP</c> và <c>THAN_TRANG_TRAN_NHIP</c> ở
        /// <c>flow-flashsale.js</c> — kể cả <c>LOP_PHU_TAT_TRAN_NHIP</c>: thêm/nới một vòng chờ mà quên nới
        /// hạn này là lượt dò chết câm.</para>
        /// <para>Cái giá của biên rộng ở đây RẺ: lượt dò này KHÔNG tạo gì, nên hết hạn chỉ mất một bản dump —
        /// không có chuyện "đã tạo thật trên Shopee mà app ghi hỏng" như bên <see cref="KmChay"/>.</para>
        /// </summary>
        internal static readonly TimeSpan FlashDump = TimeSpan.FromSeconds(600);

        /// <summary>
        /// "Flash Sale Của Shop" — <b>TẠO THẬT</b> mọi khung giờ của NGÀY ĐÍCH cho MỘT shop.
        /// <para><b>PHÉP CỘNG, tính 28/08/2026</b> — chặng này ôm TRỌN 8 chương trình chứ không phải một, nên nó
        /// là chặng dài nhất của cả cầu nối:</para>
        /// <list type="bullet">
        /// <item>Một CHƯƠNG TRÌNH ≈ <b>50s</b> (đơn giá plan §4, suy từ nhịp đo thật của lượt combo 27/08): về
        /// danh sách + bấm Tạo ~8s · modal khung giờ (mở → chờ lịch lắng → chọn ngày → chờ khung lắng → Xác
        /// nhận) ~10s · modal sản phẩm (mở + 2 cú sắp xếp, mỗi cú chờ lớp phủ hiện rồi tắt) ~16s · lật trang
        /// (trung bình 3,5 trang × 3,6s) ~13s · Xác nhận tạo + chờ rời form ~5s.</item>
        /// <item>× <b>8 khung/ngày</b> (số đo lượt dò 11) = <b>400s</b>.</item>
        /// <item>+ BIÊN cho ca xấu: mỗi chương trình có thể chạm trần chờ lớp phủ (30s) và chờ rời form (60s).
        /// Lấy biên <b>×2</b> ⇒ <b>800s</b>, làm tròn <b>900s</b>.</item>
        /// </list>
        /// <para><b>Vì sao KHÔNG dùng chung <see cref="KmChay"/> (1800s)</b>: chặng chi phối của luồng KM là vòng
        /// lật tới 200 trang modal, hoàn toàn không có ở đây (Flash chỉ lật tối đa 8 trang). Mượn ngân sách của
        /// nhau là một trong hai luồng luôn sai — và sai theo hướng RỘNG thì một shop hỏng THẬT giữ chỗ 30 phút
        /// trong một khung chỉ dài 2h45.</para>
        /// <para><b>KHÔNG CÒN TRẦN SỐ KHUNG (03/09/2026)</b> — trần cũ 8 khung/shop đã gỡ khỏi cả
        /// <c>flow-flashsale.js</c> lẫn <c>ThamSoFlashSale</c>: shop lấy HẾT khung Shopee mở cho ngày đích, vòng
        /// dừng ở <c>hetKhung</c>. Cái còn lại bên JS là <c>TRAN_VONG_KHUNG_KY_THUAT</c> = 24, chốt chống vòng
        /// vô tận chứ không phải trần nghiệp vụ.</para>
        /// <para><b>Vậy hạn này giờ chặn cái gì</b>: 2700s ÷ (~210–270s/khung, sau khi vòng chờ dialog ở bước
        /// K*.7 trả về 2 phút — xem <c>CHO_DIALOG_TAO_NHIP</c>) ≈ <b>10–12 khung</b>. Ngày nào Shopee mở nhiều
        /// hơn thế thì shop chạm hạn ở khung đang dở và bị ghi HỎNG — <b>chấp nhận có chủ đích</b>: các chương
        /// trình đã tạo VẪN còn trên Shopee, shop KHÔNG được tính là xong, nên gói sau mở lại shop đó và làm
        /// tiếp phần còn lại (khung đã dùng bị Shopee khoá ⇒ <c>khungChuaDung</c> tự bỏ qua, không tạo trùng).
        /// Nới hạn này thay vì chịu ca đó sẽ phá biên 45 phút của
        /// <c>KmLichTuDong.PhutChotShopMoiTruocCuoiKhe</c>.</para>
        /// </summary>
        /// <para><b>900s → 1800s (31/08/2026, đo thật 19:10–19:25)</b>: form flash MỚI của Shopee thêm chuỗi
        /// "điền bulk → Xác nhận thanh đáy → modal Kích hoạt hàng loạt" cho TỪNG khung (~2–2,5 phút/khung sau
        /// khi đã tinh gọn) — lượt 8 khung chết oan ở phút 15 SAU KHI đã tạo thật 4 chương trình, đúng ca
        /// xmldoc trên cảnh báo. 8 khung × 2,5' + mở shop ≈ 21–22 phút ⇒ 30 phút có biên.</para>
        /// <para><b>1800s → 2700s (01/09/2026)</b>: đo thật cả đêm 31/08 cho ra <b>4–4,5 phút/khung</b>, không
        /// phải 2–2,5 — một shop đủ 8 khung mất 32–36 phút, tức lượt chậm SUÝT vượt 1800s. Vượt hạn ở đây là ca
        /// hỏng đắt nhất của cả luồng (xmldoc trên: chương trình đã tạo THẬT nhưng C# không biết ⇒ lượt sau tạo
        /// TRÙNG), nên biên phải rộng. Khớp với <c>KmLichTuDong.PhutChotShopMoiTruocCuoiKhe</c> = 45 phút: gói
        /// không bắt đầu shop mới khi khe còn ít hơn đúng khoảng đó.</para>
        internal static readonly TimeSpan FlashChay = TimeSpan.FromSeconds(2700);

        /// <summary>
        /// "Quản lý SP" — hạn IM LẶNG của MỘT shop khi đồng bộ SP: extension báo tiến độ (<c>sellerAppTienDo</c>) làm mới hạn; im quá chừng này ⇒ shop hỏng, sang shop kế.
        /// Không phải hạn tổng (xem <see cref="SellerAppTranDongBo"/>): đồng bộ một shop lớn đọc hàng trăm trang, mỗi trang đều có chữ tiến độ.
        /// </summary>
        internal static readonly TimeSpan SellerAppImDongBo = TimeSpan.FromMinutes(10);

        /// <summary>"Quản lý SP" — hạn im lặng khi gắn video (chuyển trang liên tục, nghỉ 60–120 giây giữa đợt; extension vẫn báo tiến độ mỗi vài chục giây).</summary>
        internal static readonly TimeSpan SellerAppImVideo = TimeSpan.FromMinutes(15);

        /// <summary>"Quản lý SP" — TRẦN tổng một shop khi đồng bộ SP (dù tiến độ vẫn nhảy).</summary>
        internal static readonly TimeSpan SellerAppTranDongBo = TimeSpan.FromMinutes(45);

        /// <summary>"Quản lý SP" — TRẦN tổng một shop khi gắn video (chuỗi tối đa 30 đợt × 100 SP, vài giờ là thường).</summary>
        internal static readonly TimeSpan SellerAppTranVideo = TimeSpan.FromHours(24);

        /// <summary>"Tự động Product Man" — hạn im lặng khi xoá bản nháp (xoá theo lô 20 có nghỉ 1–2 giây; extension báo tiến độ theo lô).</summary>
        internal static readonly TimeSpan SellerAppImXoaNhap = TimeSpan.FromMinutes(10);

        /// <summary>"Tự động Product Man" — TRẦN tổng một shop khi xoá bản nháp (vài nghìn bản nháp cũng chỉ vài chục phút).</summary>
        internal static readonly TimeSpan SellerAppTranXoaNhap = TimeSpan.FromHours(2);

        /// <summary>"Tự động Product Man" — hạn im lặng khi XOÁ SP ĐANG BÁN theo yêu cầu (đọc hết SP + xoá theo lô 20 có nghỉ; extension báo tiến độ theo lô).</summary>
        internal static readonly TimeSpan SellerAppImXoaLive = TimeSpan.FromMinutes(10);

        /// <summary>"Tự động Product Man" — TRẦN tổng một shop khi xoá SP đang bán (tối đa 1.000 SP / yêu cầu, vài chục phút là cùng).</summary>
        internal static readonly TimeSpan SellerAppTranXoaLive = TimeSpan.FromHours(2);

        /// <summary>"Tự động Product Man" — hạn im lặng khi tải bản mẫu nâng cao (.xlsx).</summary>
        internal static readonly TimeSpan SellerAppImTaiBanMau = TimeSpan.FromMinutes(3);

        /// <summary>"Tự động Product Man" — TRẦN tổng bước tải bản mẫu nâng cao một shop.</summary>
        internal static readonly TimeSpan SellerAppTranTaiBanMau = TimeSpan.FromMinutes(5);

        /// <summary>"Tự động Product Man" — hạn im lặng khi Upload sản phẩm (extension báo tiến độ định kỳ khi chờ Shopee xử lý file).</summary>
        internal static readonly TimeSpan SellerAppImUploadSp = TimeSpan.FromMinutes(15);

        /// <summary>"Tự động Product Man" — TRẦN tổng một shop khi Upload sản phẩm (nhiều file, tối đa 5 file xử lý song song).</summary>
        internal static readonly TimeSpan SellerAppTranUploadSp = TimeSpan.FromHours(6);

        /// <summary>"Tự động Product Man" — hạn im lặng khi Hiển thị bản nháp sau Upload.</summary>
        internal static readonly TimeSpan SellerAppImHienThiNhap = TimeSpan.FromMinutes(15);

        /// <summary>"Tự động Product Man" — TRẦN tổng bước Hiển thị bản nháp một shop.</summary>
        internal static readonly TimeSpan SellerAppTranHienThiNhap = TimeSpan.FromHours(3);

        /// <summary>"Quản lý SP" — mỗi vòng chờ không dài hơn chừng này (rồi đối chiếu lại hạn im lặng / trần). Cũng là độ trễ tối đa để thấy cờ huỷ.</summary>
        internal static readonly TimeSpan SellerAppNhipCho = TimeSpan.FromSeconds(30);

        /// <summary>
        /// "Mở shop" đọc <c>shop_info</c> (<c>readSyncShop</c>, chỉ đọc <c>shop_info</c> — một request): hạn chặng chờ gói <c>productShop</c>. <b>45 giây, và PHẢI lớn hơn
        /// <see cref="ProductShopExtensionMax"/> (30 giây)</b> mà trang tự áp cho request (có test khoá) — trang dừng ở 30 giây rồi extension trả gói lỗi <c>qua-gio</c>, C# chờ thêm 15 giây
        /// cho gói đó tới nơi (gói muộn không được lạc sang shop kế). LƯU Ý: nếu trang treo CỨNG (không tự dừng được) thì service worker chỉ bỏ
        /// cuộc ở 30 + 15 = 45 giây (<c>HAN_DONG_BO.bienChoTrangMs</c>) — trùng hạn của C#; hai bên cùng hết giờ cũng đều đóng lượt bằng lỗi <c>qua-gio</c>, gói muộn bị lọc theo token.
        /// </summary>
        internal static readonly TimeSpan ProductShop = TimeSpan.FromSeconds(45);

        /// <summary>Hạn tổng extension tự áp cho pha 1 (<c>HAN_DONG_BO.docShopMs</c> trong <c>flow-product-sync.js</c>). Nhỏ hơn <see cref="ProductShop"/>.</summary>
        internal static readonly TimeSpan ProductShopExtensionMax = TimeSpan.FromSeconds(30);

        /// <summary>Nền + mỗi đơn (giây) của <see cref="Finals"/>: extension mở TUẦN TỰ từng tab chi tiết nên hạn
        /// phải co giãn theo số đơn, không cố định được.</summary>
        private const int FinalsNenGiay = 20, FinalsMoiDonGiay = 20;

        /// <summary>Trần CỨNG của <see cref="Finals"/> — dài hơn nữa thì coi như extension kẹt, thà bỏ bước final
        /// (best-effort) còn hơn treo cả vòng shop.</summary>
        private const int FinalsTranGiay = 300;

        /// <summary>Hạn chặng "Số tiền cuối cùng" cho <paramref name="soDon"/> đơn cần mở chi tiết:
        /// <c>20s + 20s/đơn</c>, trần cứng 300s.</summary>
        internal static TimeSpan Finals(int soDon)
            => TimeSpan.FromSeconds(Math.Min(FinalsTranGiay, FinalsNenGiay + (FinalsMoiDonGiay * soDon)));
    }

    private readonly Action<string>? _log;
    private WebSocketServer? _ws;

    /// <summary>Nhịp bắn gói giữ-sống cho service worker MV3 — xem <see cref="NhipGiuSong"/>.</summary>
    private System.Threading.Timer? _giuSong;

    // Chặng đang chờ (để extension báo "error" CHỈ fault đúng chặng đó). Xem OnMessage case "error".
    private readonly StageWaiter _waiter = new();

    /// <summary>GĐ3: kết quả extension "chuẩn bị hàng" 1 đơn (mã đơn + phiếu base64 + mã vận đơn). null qua TCS = hết đơn.</summary>
    internal sealed record PrepareResult(string OrderCode, string SlipBase64, string? Tracking);

    // Cờ hoàn tất từng chặng — tạo mới mỗi lần chạy; RunContinuationsAsynchronously để continuation KHÔNG chạy
    // trên thread nhận WebSocket (tránh nghẽn vòng nhận / deadlock).
    private TaskCompletionSource<bool> _readyTcs = NewTcs<bool>();
    private TaskCompletionSource<bool> _atSellerTcs = NewTcs<bool>();          // bản sạch: SSO về trang chọn shop
    private TaskCompletionSource<string?> _shopListTcs = NewTcs<string?>();
    private volatile bool _shopListComplete = true;                             // gói shopList gần nhất có quét đủ mọi trang không (false = lật trượt/cắt giữa chừng → KHÔNG xoá shop cũ)
    private TaskCompletionSource<string> _detailTcs = NewTcs<string>();        // "ok" | "captcha"
    private TaskCompletionSource<string?> _toShipTcs = NewTcs<string?>();
    private TaskCompletionSource<string?> _ordersTcs = NewTcs<string?>();      // GĐ3: JSON mảng đơn
    private TaskCompletionSource<string?> _finalsTcs = NewTcs<string?>();      // GĐ4: JSON mảng {orderSn, finalText} (Số tiền cuối cùng)
    private TaskCompletionSource<string?> _kmDumpTcs = NewTcs<string?>();      // PHA 1 KM: JSON bản đồ DOM form tạo chương trình
    private TaskCompletionSource<string?> _flashDumpTcs = NewTcs<string?>();   // Flash Sale: JSON bản đồ DOM lượt dò (CHỈ ĐỌC)
    private TaskCompletionSource<string?> _kmChayTcs = NewTcs<string?>();      // KM pha 3: JSON kết quả tạo chương trình cho MỘT shop

    private TaskCompletionSource<string?> _flashChayTcs = NewTcs<string?>();   // Flash Sale: kết quả TẠO THẬT một shop

    // "Mở shop" đọc shop_info (readSyncShop): chặng RIÊNG + nhãn việc. Mọi truy cập qua
    // _productSyncKhoa: gói tới từ thread nhận WebSocket, runner đọc từ thread của vòng.
    private readonly object _productSyncKhoa = new();
    private TaskCompletionSource<string?> _productShopTcs = NewTcs<string?>();    // readSyncShop → productShop
    private string? _productSyncToken;   // nhãn của VIỆC đang chờ (mỗi việc một token mới) — gói mang token khác / không token / không có việc nào chờ đều BỊ BỎ

    /// <summary>Nhãn lượt KM đang chờ (thường là <c>shopId</c>) — xem <see cref="ArmKmChay"/>. null = không lọc.</summary>
    private string? _kmChayToken;

    /// <summary>Nhãn lượt FLASH đang chờ — xem <see cref="ArmFlashChay"/>. null = không lọc.</summary>
    private string? _flashChayToken;

    // "Quản lý SP": chặng RIÊNG (hạn im lặng + trần, không phải một hạn cố định) + nhãn lượt + mốc hoạt động cuối (gói tiến độ / kết quả). Gói tới từ thread nhận WebSocket, vòng đọc ở thread khác.
    // Hỗ trợ nhiều token chạy song song trên cùng một kênh (gắn video đa tab trong cùng một cửa sổ shop), vẫn giữ tương thích ngược với các thuộc tính đơn luồng cũ.
    private sealed class PhienChoSellerApp
    {
        public PhienChoSellerApp(string token, TaskCompletionSource<string?> tcs, long hoatDongTicks, Action<string>? tienDo)
        {
            Token = token;
            Tcs = tcs;
            HoatDongTicks = hoatDongTicks;
            TienDo = tienDo;
        }

        public string Token { get; }
        public TaskCompletionSource<string?> Tcs { get; }
        public long HoatDongTicks;
        public volatile bool DaNhan;
        public volatile bool DangAwait;
        public Action<string>? TienDo { get; }
    }

    private readonly ConcurrentDictionary<string, PhienChoSellerApp> _sellerAppTheoToken = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<TaskCompletionSource<string?>, PhienChoSellerApp> _sellerAppTheoTcs = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> _workerTabsClosedTheoToken = new(StringComparer.Ordinal);

    private TaskCompletionSource<string?> _sellerAppTcs = NewTcs<string?>();
    private string? _sellerAppToken;
    private long _sellerAppHoatDongTicks = DateTime.UtcNow.Ticks;
    private volatile Action<string>? _sellerAppTienDo;
    private volatile bool _sellerAppDaNhan;

    /// <summary>Extension đã báo NHẬN lệnh của lượt đang chờ (gói tiến độ có <c>nhan</c> hoặc đã có kết quả). Bản extension cũ không biết lệnh <c>sellerApp</c> thì không bao giờ báo.</summary>
    public bool SellerAppDaNhanLenh => _sellerAppDaNhan;

    /// <summary>Nhãn của lượt Quản lý SP đang chờ (token đã <see cref="ArmSellerApp"/>); null = chưa có lượt.</summary>
    public string? TokenSellerAppDangCho => _sellerAppToken;

    /// <summary>Nhận chữ tiến độ do extension báo (<c>sellerAppTienDo</c>) cho lượt đang chờ. Gọi từ thread nhận WebSocket — chỗ nhận phải nhanh và không ném (lỗi bị nuốt).</summary>
    public Action<string>? SellerAppTienDo { get => _sellerAppTienDo; set => _sellerAppTienDo = value; }

    private volatile Action<string?>? _onFlashSkuTienDo;

    /// <summary>Nhận gói tiến độ giữa chặng <c>flashSkuTienDo</c> của Flash Sale chế độ Theo SKU. Không resolve/fault <c>_flashChayTcs</c>; lỗi callback bị nuốt.</summary>
    public Action<string?>? OnFlashSkuTienDo { get => _onFlashSkuTienDo; set => _onFlashSkuTienDo = value; }
    private TaskCompletionSource<bool> _pickupTcs = NewTcs<bool>();            // GĐ3: đặt địa chỉ lấy hàng xong
    private TaskCompletionSource<bool> _pickupOtherTcs = NewTcs<bool>();       // GĐ3: set địa chỉ VỀ địa chỉ khác xong
    private TaskCompletionSource<PrepareResult?> _prepareTcs = NewTcs<PrepareResult?>(); // GĐ3: 1 đơn (null=hết)
    private TaskCompletionSource<bool> _closeShopTcs = NewTcs<bool>();         // GĐ4: đóng tab shop, về picker xong
    private TaskCompletionSource<string?> _highlightShopTcs = NewTcs<string?>(); // "Mở shop": tô sáng dòng shop (pageData shopHighlighted {ok, reason?})
    private TaskCompletionSource<string?> _redownloadTcs = NewTcs<string?>();  // Tải lại phiếu 1 đơn (base64; ""/null=không lấy được)
    private TaskCompletionSource<string?> _returnsTcs = NewTcs<string?>();     // Bước cuối: JSON trang trả hàng
    private TaskCompletionSource<string?> _productCountTcs = NewTcs<string?>();  // Bước cuối: JSON số lượng sp và hạn mức

    public OrdersBridgeChannel(Action<string>? log = null) => _log = log;

    /// <summary>True khi cổng WebSocket đã mở (<see cref="Start"/> đã chạy) — chưa mở thì không gửi lệnh được.</summary>
    public bool Started => _ws is not null;

    /// <summary>Extension đã báo rơi vào trang verify/captcha trong phiên này. Đặt được từ ngoài để bước PHỤ
    /// (check đơn trả hàng) trả cờ về đúng như trước bước — xem <see cref="ShopFlowRunner"/>.</summary>
    public bool CaptchaSeen { get; set; }

    /// <summary>Lý do <c>shop_info</c> chưa đọc được ở lần dò GẦN NHẤT trong lúc CHỜ ĐĂNG NHẬP TAY (kiểu vào thẳng) —
    /// extension gửi gói <c>loginWait</c> mỗi lát. Chỉ để câu lỗi cuối "chưa đăng nhập xong trong 15 phút" nói được
    /// VÌ SAO (vd <c>code=… tài khoản bị khoá</c>), không quyết định gì. Xoá ở <see cref="ResetStages"/>.</summary>
    public string? LyDoChoDangNhap { get; private set; }

    /// <summary>Extension báo <c>prepareBlocked</c>: card CÓ nút "Chuẩn bị hàng" nhưng KHÔNG đọc được mã đơn
    /// (<c>.order-sn</c> đổi markup?) nên nó DỪNG bước chuẩn bị hàng thay vì thao tác mù (T3, review 11/08).
    /// Đi kèm <c>TrySetResult(null)</c> trên chặng Prepare — cờ này để <see cref="ShopFlowRunner"/> phân biệt
    /// với "hết đơn" THẬT mà log cho đúng (selector hỏng cả fleet mà nhật ký in "Hết đơn" y shop khỏe là không
    /// ai biết). Reset đầu mỗi lượt shop (cùng chỗ reset PickupOkShop).</summary>
    public bool PrepareBlockedSeen { get; set; }

    // ── Các chặng dùng lại TCS của ResetStages (không tự Arm trước khi gửi) ─────────────────────────────
    public TaskCompletionSource<bool> Ready => _readyTcs;
    public TaskCompletionSource<string?> ShopList => _shopListTcs;
    public TaskCompletionSource<string> Detail => _detailTcs;
    public TaskCompletionSource<string?> ToShip => _toShipTcs;

    /// <summary>Gói <c>shopList</c> gần nhất có quét ĐẦY ĐỦ mọi trang picker hay không (<c>complete</c> từ
    /// extension; mặc định <c>true</c> cho extension đời cũ / test mock không gửi trường này). Khi <c>false</c>
    /// (lật trang trượt / không về được trang 1 / chạm trần trang) thì App KHÔNG được xoá shop cũ khỏi DB.</summary>
    public bool ShopListComplete => _shopListComplete;

    /// <summary>Khôi phục cờ <c>ShopListComplete</c> (vd khi lần thử đọc lại bị lỗi sau khi <see cref="ArmShopList"/> đã tạm đặt lại <c>true</c>).</summary>
    internal void KhoiPhucShopListComplete(bool complete) => _shopListComplete = complete;

    // ── Arm: tạo chặng MỚI ngay trước khi gửi lệnh (trả về chính TCS đó để caller await) ────────────────
    public TaskCompletionSource<bool> ArmAtSeller() => _atSellerTcs = NewTcs<bool>();
    public TaskCompletionSource<string?> ArmShopList()
    {
        _shopListComplete = true;
        return _shopListTcs = NewTcs<string?>();
    }
    public TaskCompletionSource<string> ArmDetail() => _detailTcs = NewTcs<string>();
    public TaskCompletionSource<string?> ArmToShip() => _toShipTcs = NewTcs<string?>();
    public TaskCompletionSource<string?> ArmOrders() => _ordersTcs = NewTcs<string?>();
    public TaskCompletionSource<string?> ArmFinals() => _finalsTcs = NewTcs<string?>();
    public TaskCompletionSource<bool> ArmPickup() => _pickupTcs = NewTcs<bool>();
    public TaskCompletionSource<bool> ArmPickupOther() => _pickupOtherTcs = NewTcs<bool>();
    public TaskCompletionSource<PrepareResult?> ArmPrepare() => _prepareTcs = NewTcs<PrepareResult?>();
    public TaskCompletionSource<bool> ArmCloseShop() => _closeShopTcs = NewTcs<bool>();
    /// <summary>Chặng "tô sáng dòng shop" ("Mở shop"): <c>Arm</c> NGAY TRƯỚC <c>SendAsync(highlightShopRow)</c>. Kết quả là JSON <c>{ok, reason?}</c> của gói <c>pageData</c> kind <c>shopHighlighted</c>.</summary>
    public TaskCompletionSource<string?> ArmHighlightShop() => _highlightShopTcs = NewTcs<string?>();
    public TaskCompletionSource<string?> ArmRedownload() => _redownloadTcs = NewTcs<string?>();
    public TaskCompletionSource<string?> ArmReturns() => _returnsTcs = NewTcs<string?>();
    public TaskCompletionSource<string?> ArmProductCount() => _productCountTcs = NewTcs<string?>();
    public TaskCompletionSource<string?> ArmKmDump() => _kmDumpTcs = NewTcs<string?>();

    /// <summary>
    /// Chặng "dò DOM Flash Sale" — chặng RIÊNG, cố ý KHÔNG dùng lại <see cref="ArmKmDump"/>.
    /// <para>Hai lý do: (a) hạn chặng khác hẳn nhau (<see cref="ChoChang.FlashDump"/> 600s so với
    /// <see cref="ChoChang.KmDump"/> 1800s) — gộp chung là một trong hai lượt phải mượn ngân sách sai;
    /// (b) gói của extension đi về <c>kind:"flashDump"</c> riêng, nên một gói <c>kmDump</c> tới muộn của lượt
    /// dò KM trước không thể bị tính thành kết quả của lượt dò Flash Sale đang chờ.</para>
    /// </summary>
    public TaskCompletionSource<string?> ArmFlashDump() => _flashDumpTcs = NewTcs<string?>();

    /// <summary>
    /// Chặng "tạo chương trình KM cho một shop" — <c>Arm</c> NGAY TRƯỚC <c>SendAsync</c>.
    /// <para><paramref name="token"/> là NHÃN CỦA LƯỢT (dùng <c>shopId</c>): extension trả lại y nguyên trong
    /// gói <c>kmKetQua</c>, và chặng chỉ nhận gói khớp nhãn. Không có chốt này thì một gói tới MUỘN của shop
    /// trước — chuyện thường gặp khi shop trước vừa hết hạn chờ — sẽ được tính là kết quả của shop ĐANG chạy:
    /// nhật ký ghi "tạo được 240 sản phẩm" cho một shop chưa làm gì.</para>
    /// </summary>
    public TaskCompletionSource<string?> ArmKmChay(string? token = null)
    {
        _kmChayToken = token;
        return _kmChayTcs = NewTcs<string?>();
    }

    /// <summary>
    /// Chặng <b>"tạo Flash Sale THẬT cho một shop"</b> — chặng RIÊNG, cố ý KHÔNG dùng lại
    /// <see cref="ArmKmChay"/>, đúng khuôn và đúng lý do đã ghi ở <see cref="ArmFlashDump"/>:
    /// <list type="number">
    /// <item>hạn chặng khác hẳn nhau (<see cref="ChoChang.FlashChay"/> 2700s so với
    /// <see cref="ChoChang.KmChay"/> 1800s) — gộp chung là một trong hai lượt phải mượn ngân sách sai;</item>
    /// <item>gói của extension đi về <c>kind:"flashKetQua"</c> riêng, nên một gói <c>kmKetQua</c> tới muộn của
    /// lượt KM/Combo trước KHÔNG thể bị tính thành kết quả của lượt Flash Sale đang chờ. Ba luồng cùng ghi vào
    /// một ô lưới <c>km_program_daily</c>, nên một gói lạc ở đây là một con số THẬT của luồng khác nằm nhầm ô
    /// — không lỗi, không log.</item>
    /// </list>
    /// <para><paramref name="token"/> (dùng <c>shopId</c>) lọc gói LẠC LƯỢT y hệt <see cref="ArmKmChay"/>.</para>
    /// </summary>
    public TaskCompletionSource<string?> ArmFlashChay(string? token = null)
    {
        _flashChayToken = token;
        return _flashChayTcs = NewTcs<string?>();
    }

    /// <summary>
    /// Chặng <b>"Quản lý SP chạy MỘT shop"</b> (<c>sellerApp</c> → gói <c>sellerAppKetQua</c>) — <c>Arm</c> NGAY TRƯỚC <c>SendAsync</c>, đúng khuôn <see cref="ArmKmChay"/>. <paramref name="token"/> là nhãn lượt (dùng
    /// <c>shopId</c> hoặc <c>shopId:nonce</c>): gói kết quả / tiến độ mang token khác (của shop trước tới muộn) bị bỏ. Đặt lại mốc hoạt động để hạn im lặng tính từ BÂY GIỜ.
    /// <para>Hỗ trợ nhiều <paramref name="token"/> chạy đồng thời trên cùng kênh (đa tab/shop): mỗi <paramref name="token"/> giữ <see cref="PhienChoSellerApp"/> và callback <paramref name="tienDo"/> riêng.</para>
    /// <para>Chờ bằng <see cref="AwaitSellerAppAsync"/> (hạn im lặng + trần), KHÔNG dùng <see cref="AwaitAsync"/> với hạn cố định.</para>
    /// </summary>
    public TaskCompletionSource<string?> ArmSellerApp(string token) => ArmSellerApp(token, null);

    public TaskCompletionSource<string?> ArmSellerApp(string token, Action<string>? tienDo)
    {
        var now = DateTime.UtcNow.Ticks;
        var hanDon = TimeSpan.FromMinutes(5).Ticks;
        foreach (var kv in _sellerAppTheoToken)
        {
            var cu = kv.Value;
            if (!cu.DangAwait && (cu.Tcs.Task.IsCompleted || now - Interlocked.Read(ref cu.HoatDongTicks) > hanDon))
            {
                if (_sellerAppTheoToken.TryRemove(KeyValuePair.Create(kv.Key, cu)))
                    _sellerAppTheoTcs.TryRemove(cu.Tcs, out _);
            }
        }
        var tcs = NewTcs<string?>();
        var phien = new PhienChoSellerApp(token, tcs, now, tienDo);
        if (!string.IsNullOrEmpty(token))
        {
            if (_sellerAppTheoToken.TryRemove(token, out var cu))
                _sellerAppTheoTcs.TryRemove(cu.Tcs, out _);
            _sellerAppTheoToken[token] = phien;
        }
        _sellerAppTheoTcs[tcs] = phien;

        _sellerAppToken = token;
        _sellerAppDaNhan = false;
        Interlocked.Exchange(ref _sellerAppHoatDongTicks, now);
        _sellerAppTcs = tcs;
        return tcs;
    }

    public void HuyArmSellerApp(TaskCompletionSource<string?> tcs)
    {
        if (_sellerAppTheoTcs.TryRemove(tcs, out var phien) && !string.IsNullOrEmpty(phien.Token))
        {
            _sellerAppTheoToken.TryRemove(KeyValuePair.Create(phien.Token, phien));
        }
    }

    /// <summary>Arm chờ gói <c>pageData</c> <c>kind:"workerTabsClosed"</c> theo <paramref name="token"/>.</summary>
    public TaskCompletionSource<string?> ArmWorkerTabsClosed(string token)
    {
        var tcs = NewTcs<string?>();
        _workerTabsClosedTheoToken[token] = tcs;
        return tcs;
    }

    /// <summary>Huỷ đăng ký chờ <c>workerTabsClosed</c> theo <paramref name="token"/>.</summary>
    public void HuyArmWorkerTabsClosed(string token)
    {
        if (!string.IsNullOrEmpty(token))
            _workerTabsClosedTheoToken.TryRemove(token, out _);
    }

    /// <summary>
    /// Chờ gói kết quả của <see cref="ArmSellerApp(string, Action{string}?)"/> với HAI hạn: <paramref name="hanIm"/> (không có gói tiến độ / kết quả nào liền chừng đó ⇒ <see cref="TimeoutException"/> "im lặng") và <paramref name="hanTran"/> (tổng, tính từ lúc gọi).
    /// Chạy từng vòng ≤ <see cref="ChoChang.SellerAppNhipCho"/> mà không ghi đè <see cref="StageWaiter"/> đơn luồng để nhiều tab chờ song song không đá nhau. Kết quả <c>null</c> = captcha (đã bắn).
    /// </summary>
    public async Task<string?> AwaitSellerAppAsync(
        TaskCompletionSource<string?> tcs, TimeSpan hanIm, TimeSpan hanTran, CancellationToken ct, Func<DateTime>? dongHo = null, TimeSpan? hanNhan = null)
    {
        _sellerAppTheoTcs.TryGetValue(tcs, out var phien);
        if (phien is not null) phien.DangAwait = true;
        try
        {
            var nay = dongHo ?? (() => DateTime.UtcNow);
            var batDau = nay();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var t = nay();
                var conTran = hanTran - (t - batDau);
                if (conTran <= TimeSpan.Zero)
                {
                    throw new TimeoutException($"Quản lý SP: quá trần {hanTran.TotalMinutes:0} phút cho một shop.");
                }
                var daNhan = phien is not null ? phien.DaNhan : _sellerAppDaNhan;
                if (hanNhan is { } hn && !daNhan && !tcs.Task.IsCompleted && t - batDau >= hn)
                {
                    throw new ExtensionKhongNhanLenhException(hn);
                }
                var hoatDongTicks = phien is not null
                    ? Interlocked.Read(ref phien.HoatDongTicks)
                    : Interlocked.Read(ref _sellerAppHoatDongTicks);
                var conIm = hanIm - (t - new DateTime(hoatDongTicks, DateTimeKind.Utc));
                if (conIm <= TimeSpan.Zero)
                {
                    throw new TimeoutException($"Quản lý SP: extension im lặng quá {hanIm.TotalMinutes:0} phút (không có tiến độ nào).");
                }
                var lat = new[] { conTran, conIm, ChoChang.SellerAppNhipCho }.Min();
                if (hanNhan is { } hn2 && !daNhan)
                {
                    lat = new[] { lat, hn2 - (t - batDau) }.Min();
                    if (lat < TimeSpan.FromMilliseconds(1)) { lat = TimeSpan.FromMilliseconds(1); }
                }
                try
                {
                    return await tcs.Task.WaitAsync(lat, ct).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // hết một vòng — đối chiếu lại hạn ở đầu vòng sau
                }
            }
        }
        finally
        {
            if (phien is not null)
            {
                phien.DangAwait = false;
                // Khi bị huỷ bởi ct mà TCS chưa hoàn tất: giữ lại trong _sellerAppTheoToken để luồng Xoá SP đang bán
                // (ChoLuotXoaDungXongAsync) vẫn nhận được gói sellerAppKetQua «đã dừng theo yêu cầu» sau sellerAppStop.
                if (tcs.Task.IsCompleted || !ct.IsCancellationRequested)
                {
                    _sellerAppTheoTcs.TryRemove(tcs, out _);
                    if (!string.IsNullOrEmpty(phien.Token))
                        _sellerAppTheoToken.TryRemove(KeyValuePair.Create(phien.Token, phien));
                }
            }
        }
    }

    /// <summary>
    /// Chặng đọc <c>shop_info</c> (<c>readSyncShop</c> → gói <c>productShop</c>): <c>Arm</c> NGAY TRƯỚC <c>SendAsync</c>. Gói không token / token khác việc đang chờ / không có việc nào chờ ⇒ BỊ BỎ (gói muộn của lượt trước).
    /// </summary>
    public TaskCompletionSource<string?> ArmProductShop(string token)
    {
        lock (_productSyncKhoa)
        {
            _productSyncToken = token;
            return _productShopTcs = NewTcs<string?>();
        }
    }

    /// <summary>Hết việc đọc shop_info (xong, lỗi hay hết giờ): quên nhãn. Gói muộn tới sau đó bị bỏ.</summary>
    public void DongProductSync()
    {
        lock (_productSyncKhoa)
        {
            _productSyncToken = null;
        }
    }

    private static TaskCompletionSource<T> NewTcs<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void L(string m) => _log?.Invoke(m);

    /// <summary>
    /// NHỊP GIỮ SỐNG service worker của extension. Service worker MV3 bị trình duyệt GIẾT sau ~30s không có
    /// hoạt động nào, và Chromium tính hoạt động WebSocket là hoạt động của service worker — nên chỉ cần bắn
    /// một gói đều đặn DƯỚI 30s là nó sống suốt phiên.
    /// <para>
    /// Vì sao cần: giữa hai shop, vòng chạy NGHỈ ~3 phút. Trong lúc nghỉ không có lệnh nào ⇒ service worker
    /// chết ⇒ WebSocket đóng theo ⇒ lệnh đầu tiên của shop kế ném "Cầu nối extension chưa kết nối" và CẢ VÒNG
    /// dừng (đã xảy ra thật 10/08/2026: shop 1/12 xong, nghỉ 3', shop 2/12 chết ngay lệnh mở Chi tiết).
    /// Service worker chết rồi thì KHÔNG tự nối lại được — <c>scheduleReconnect</c> của ws-bridge chết theo nó;
    /// nó chỉ sống lại khi có sự kiện (vd content.js gửi 'wake' lúc trang load), mà lúc nghỉ thì không có.
    /// </para>
    /// <para>20s: dưới mốc 30s một khoảng đủ rộng để lỡ một nhịp (máy nghẽn, GC) vẫn chưa chạm hạn.</para>
    /// </summary>
    internal static readonly TimeSpan NhipGiuSong = TimeSpan.FromSeconds(20);

    public int ActivePort { get; private set; } = BridgePort;

    /// <summary>Nhịp giữ-sống mà <see cref="Start"/> ĐÃ dùng (chưa Start = nhịp production <see cref="NhipGiuSong"/>). CHỈ để test khoá nhịp mặc định của rig — không ai trong production đọc.</summary>
    internal TimeSpan NhipGiuSongDangDung { get; private set; } = NhipGiuSong;

    /// <summary>Mở cổng WebSocket tại <paramref name="port"/> (mặc định <see cref="BridgePort"/>), rồi nối handler
    /// và bật nhịp giữ sống (<paramref name="nhipGiuSong"/>, mặc định <see cref="NhipGiuSong"/> — chỉ test mới
    /// truyền giá trị khác). <paramref name="choNoiLai"/> (mặc định <see cref="ChoNoiLai"/>, cũng chỉ test rót
    /// giá trị khác) là hạn chờ extension nối lại — dùng cho cả <see cref="SendAsync"/> lẫn lượt rút hạn chặng.
    /// Thử 5 lần, nếu vẫn không mở được thì NÉM.</summary>
    public void Start(int port = BridgePort, TimeSpan? nhipGiuSong = null, TimeSpan? choNoiLai = null)
    {
        _choNoiLai = choNoiLai ?? ChoNoiLai;
        WebSocketServer? ws = null;

        for (var attempt = 0; attempt < 5 && ws is null; attempt++)
        {
            try
            {
                var s = new WebSocketServer(port);
                s.Start();
                ws = s;
                ActivePort = port;
                break;
            }
            catch (HttpListenerException) when (attempt == 4)
            {
                throw;
            }
            catch when (attempt < 4)
            {
                System.Threading.Thread.Sleep(400);
            }
        }
        _ws = ws ?? throw new InvalidOperationException(
            $"Không mở được cổng cầu nối {port} (đang bận? đóng các phiên cũ rồi thử lại).");
        _ws.MessageReceived += OnMessage;

        // Ghi ĐÚNG GIÂY socket nối/đứt. Không có hai dòng này thì chỉ biết "lúc gửi lệnh đã đứt" — không phân
        // biệt được service worker chết ngay 30s đầu kỳ nghỉ (nhịp đánh thức của content script không chạy) với
        // socket chập chờn nối lại được vài lần rồi mới thua. Đúng hai giả thuyết cần tách ở ca 10/08/2026 (hai
        // vòng liền chết ở shop 6). Lượng dòng nhỏ: bình thường mỗi vòng đúng một lần nối.
        _ws.Connected += () => L($"Cầu nối: extension NỐI vào lúc {DateTime.Now:HH:mm:ss}.");

        // Dùng DutVoiLyDo (KHÔNG phải Disconnected) để câu log nói luôn AI đóng socket. Không có phần lý do thì
        // chỉ biết "đứt lúc mấy giờ", không phân biệt được client chủ động đóng với server/http.sys ngắt — mà cả
        // ngày 10/08/2026 đổ oan cho Chromium chính vì thiếu con số này.
        _ws.DutVoiLyDo += lyDo =>
        {
            L($"Cầu nối: extension ĐỨT lúc {DateTime.Now:HH:mm:ss} — {lyDo}.");
            RutNganChangDangCho();
        };

        var nhip = nhipGiuSong ?? NhipGiuSong;
        NhipGiuSongDangDung = nhip;
        _giuSong = new System.Threading.Timer(_ => GuiGiuSong(), null, nhip, nhip);
    }

    /// <summary>Bắn một gói giữ-sống. BEST-EFFORT tuyệt đối: chưa nối thì BỎ QUA im lặng (mỗi 20s một dòng log
    /// sẽ ngập nhật ký người dùng). Extension BỎ QUA action lạ (<c>switch</c> trong <c>background.js</c> không có
    /// nhánh <c>ping</c> và cũng không có <c>default</c>) nên gói này không sinh phản hồi, không đụng chặng nào.
    /// <para>
    /// ⚠ Gói này KHÔNG phải lưới an toàn: vòng 06:50 ngày 10/08/2026 cho thấy service worker vẫn bị giết trong
    /// lúc nghỉ dù ping đều 20s. Đường cứu THẬT là <c>chrome.alarms</c> bên extension dựng service worker dậy,
    /// cộng với <see cref="ChoNoiLai"/> ở <see cref="SendAsync"/>. Giữ ping lại vì nó rẻ và vẫn có ích khi
    /// trình duyệt CÓ tính hoạt động WebSocket vào hạn nhàn rỗi.
    /// </para>
    /// <para>Gửi THẲNG qua <c>_ws</c>, KHÔNG qua <see cref="SendAsync"/>: đường kia nay CHỜ nối lại tới 90s,
    /// mà nhịp giữ sống thì phải trả ngay để không xếp hàng chồng nhau.</para></summary>
    private void GuiGiuSong()
    {
        try
        {
            var ws = _ws;
            if (ws is null || !ws.IsConnected) { return; }
            _ = ws.SendAsync(new { action = "ping" })
                .ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
        catch { /* vừa rớt giữa chừng — nhịp sau thử lại */ }
    }

    /// <summary>
    /// Hạn CHỜ EXTENSION NỐI LẠI trước khi coi là đứt hẳn. Service worker MV3 bị trình duyệt giết trong lúc vòng
    /// chạy nghỉ giữa hai shop; extension tự dựng dậy bằng <c>chrome.alarms</c> (nhịp ~30–60s) rồi nối lại. Nếu
    /// C# ném NGAY khi thấy socket đóng thì cả vòng chết oan đúng lúc extension sắp quay lại — đã xảy ra thật
    /// 10/08/2026 ở shop 2 rồi shop 3.
    /// <para>90s = ôm trọn một nhịp alarm kể cả khi trình duyệt kẹp chu kỳ lên 1 phút, cộng biên cho máy chậm.</para>
    /// </summary>
    internal static readonly TimeSpan ChoNoiLai = TimeSpan.FromSeconds(90);

    /// <summary>Hạn chờ nối lại ĐANG DÙNG của phiên này (<see cref="Start"/> rót vào; chỉ test đổi khác
    /// <see cref="ChoNoiLai"/>).</summary>
    private TimeSpan _choNoiLai = ChoNoiLai;

    /// <summary>Extension đang nối cầu hay không (cổng chưa mở cũng tính là chưa nối).</summary>
    public bool DaNoi => _ws?.IsConnected == true;

    /// <summary>Nhịp hỏi lại <see cref="DaNoi"/> trong lúc chờ extension nối lại. 500ms: đủ dày để không phí giây
    /// nào của hạn chờ, đủ thưa để vòng chờ không đốt CPU (bằng nhịp <see cref="SendAsync"/> vẫn dùng).</summary>
    internal static readonly TimeSpan NhipHoiDaNoi = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// CHỜ extension nối (lại) cầu: trả <c>true</c> ngay khi <see cref="DaNoi"/>, trả <c>false</c> nếu hết
    /// <paramref name="han"/> (mặc định hạn chờ nối lại của phiên — xem <see cref="ChoNoiLai"/>) mà vẫn chưa nối.
    /// Người dùng bấm Dừng vẫn ném <see cref="OperationCanceledException"/> như mọi chỗ khác.
    /// <para>
    /// <b>Vì sao cần đường chờ RIÊNG thay vì để <see cref="SendAsync"/> tự chờ:</b> đường hồi phục trang chọn shop
    /// (<c>ShopFlowRunner.DongTabShopAsync</c>) phải BIẾT cầu nối có sống lại hay không mới nói đúng nguyên nhân —
    /// "cầu nối đang gãy" và "picker hỏng" là hai bệnh, chữa hai kiểu, mà <see cref="SendAsync"/> nuốt câu trả lời
    /// đó vào trong. Ngoài ra gửi lệnh lúc socket đang đứt là đốt một lượt thử vô ích.
    /// </para>
    /// </summary>
    public async Task<bool> ChoNoiLaiAsync(TimeSpan? han = null, CancellationToken ct = default)
    {
        if (DaNoi) { return true; }

        var hetHan = DateTime.UtcNow + (han ?? _choNoiLai);
        while (!DaNoi)
        {
            var conLai = hetHan - DateTime.UtcNow;
            if (conLai <= TimeSpan.Zero) { break; }
            await Task.Delay(conLai < NhipHoiDaNoi ? conLai : NhipHoiDaNoi, ct).ConfigureAwait(false);
        }
        return DaNoi;
    }

    /// <summary>
    /// Socket vừa ĐỨT: nếu đang có chặng chờ dở thì hạ hạn còn lại của nó xuống tối đa <see cref="_choNoiLai"/>.
    /// Lệnh của chặng đó đã bay đi rồi nên coi như MẤT — chờ nốt hạn gốc (Prepare tới 300s) là chờ mù, mà quá
    /// hạn ở đó thì ném ra tận ngoài vòng shop và giết cả vòng (13:32→13:37 ngày 10/08/2026, mất 6 shop cuối).
    /// <para>Đứt của socket CŨ vừa bị socket MỚI thay chỗ thì <b>không</b> rút: <c>WebSocketServer</c> raise
    /// <c>Connected</c> của cái mới TRƯỚC <c>Disconnected</c> của cái cũ, mà lúc đó cầu nối vẫn đang nối nên
    /// chặng đang chờ chưa chắc mất lệnh — rút hạn ở đây là giết oan một chặng còn sống.</para>
    /// </summary>
    private void RutNganChangDangCho()
    {
        if (DaNoi) { return; }
        if (_waiter.RutNganHanKhiDut(_choNoiLai))
        {
            L($"Cầu nối rớt GIỮA một chặng đang chờ — lệnh đó coi như mất, chỉ chờ thêm tối đa {_choNoiLai.TotalSeconds:0}s.");
        }
    }

    /// <summary>Gửi lệnh cho extension. Cổng chưa mở → ném NGAY (lỗi lập trình, chờ vô ích). Extension chưa/không
    /// còn kết nối → CHỜ nó nối lại tới <paramref name="choNoiLai"/> (mặc định hạn của phiên, xem
    /// <see cref="ChoNoiLai"/>) rồi mới
    /// gửi; hết hạn vẫn chưa có thì để <see cref="WebSocketServer.SendAsync"/> ném như cũ (caller phân biệt được
    /// "extension chưa kết nối" với "extension kẹt").</summary>
    public async Task SendAsync(object message, TimeSpan? choNoiLai = null)
    {
        var ws = _ws ?? throw new InvalidOperationException(
            "Cầu nối chưa khởi động (chưa mở cổng WebSocket) — không gửi được lệnh.");

        if (!ws.IsConnected)
        {
            var han = choNoiLai ?? _choNoiLai;
            // KHÔNG đoán nguyên nhân trong câu này nữa. Bản cũ ghi "(service worker ngủ trong lúc nghỉ?)" và câu
            // đó đổ oan suốt buổi sáng 10/08/2026 — hoá ra có lượt CẢ TRÌNH DUYỆT đã thoát, chẳng liên quan MV3.
            // Nguyên nhân thật đọc ở hai dòng mốc "Cầu nối: extension ĐỨT/NỐI" và dòng "Trình duyệt sạch đã THOÁT".
            L($"Cầu nối rớt — chờ extension nối lại tối đa {han.TotalSeconds:0}s...");
            var dl = DateTime.UtcNow + han;
            while (DateTime.UtcNow < dl && !ws.IsConnected)
            {
                await Task.Delay(500).ConfigureAwait(false);
            }
            L(ws.IsConnected ? "Extension đã nối lại — chạy tiếp." : "Extension KHÔNG nối lại trong hạn chờ.");
        }

        await ws.SendAsync(message).ConfigureAwait(false);
    }

    /// <summary>Chờ một chặng (kèm timeout + ct) qua <see cref="StageWaiter"/> — extension báo lỗi lúc đang chờ
    /// thì CHỈ chặng này bị fault.</summary>
    public Task<T> AwaitAsync<T>(TaskCompletionSource<T> tcs, TimeSpan timeout, CancellationToken ct)
        => _waiter.AwaitAsync(tcs, timeout, ct);

    /// <summary>Thay MỚI toàn bộ chặng + xóa cờ captcha — gọi ở đầu mỗi lần chạy (chặng cũ pending để GC lặng).</summary>
    public void ResetStages()
    {
        _readyTcs = NewTcs<bool>();
        _atSellerTcs = NewTcs<bool>();
        _shopListTcs = NewTcs<string?>();
        _shopListComplete = true;
        _detailTcs = NewTcs<string>();
        _toShipTcs = NewTcs<string?>();
        _ordersTcs = NewTcs<string?>();
        _finalsTcs = NewTcs<string?>();
        _pickupTcs = NewTcs<bool>();
        _pickupOtherTcs = NewTcs<bool>();
        _prepareTcs = NewTcs<PrepareResult?>();
        _closeShopTcs = NewTcs<bool>();
        _highlightShopTcs = NewTcs<string?>();
        _redownloadTcs = NewTcs<string?>();
        _returnsTcs = NewTcs<string?>();
        _productCountTcs = NewTcs<string?>();
        _kmDumpTcs = NewTcs<string?>();
        _flashDumpTcs = NewTcs<string?>();
        _kmChayTcs = NewTcs<string?>();
        _kmChayToken = null;
        _flashChayTcs = NewTcs<string?>();
        _flashChayToken = null;
        _sellerAppTcs = NewTcs<string?>();
        _sellerAppToken = null;
        _sellerAppDaNhan = false;
        _sellerAppTheoToken.Clear();
        _sellerAppTheoTcs.Clear();
        _workerTabsClosedTheoToken.Clear();
        DongProductSync();
        lock (_productSyncKhoa) { _productShopTcs = NewTcs<string?>(); }
        CaptchaSeen = false;
        PrepareBlockedSeen = false;
        LyDoChoDangNhap = null;
    }

    // Xử lý ĐỒNG BỘ: rút mọi giá trị (chuỗi) ra khỏi doc NGAY, rồi mới hoàn tất TCS. Dispose doc ở cuối.
    private void OnMessage(JsonDocument doc)
    {
        try
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("action", out var actEl))
            {
                return;
            }
            var action = actEl.GetString();
            switch (action)
            {
                case "ready":
                    _readyTcs.TrySetResult(true);
                    break;

                case "atSellerCentre":
                    _atSellerTcs.TrySetResult(true);
                    break;

                case "shopOpened":
                    _detailTcs.TrySetResult("ok");
                    break;

                case "pageData":
                {
                    var kind = root.TryGetProperty("kind", out var k) ? k.GetString() : null;
                    var data = ReadDataAsString(root);
                    if (kind == "shopList")
                    {
                        _shopListComplete = !(root.TryGetProperty("complete", out var cmp)
                            && cmp.ValueKind == JsonValueKind.False);
                        _shopListTcs.TrySetResult(data);
                    }
                    else if (kind == "toShip")
                    {
                        _toShipTcs.TrySetResult(data);
                    }
                    else if (kind == "shopHighlighted")
                    {
                        _highlightShopTcs.TrySetResult(data);
                    }
                    else if (kind == "orders")
                    {
                        _ordersTcs.TrySetResult(data);
                    }
                    else if (kind == "finals")
                    {
                        _finalsTcs.TrySetResult(data);
                    }
                    else if (kind == "returns")
                    {
                        _returnsTcs.TrySetResult(data);
                    }
                    else if (kind == "productCount")
                    {
                        _productCountTcs.TrySetResult(data);
                    }
                    else if (kind == "kmDump")
                    {
                        _kmDumpTcs.TrySetResult(data);
                    }
                    else if (kind == "flashDump")
                    {
                        _flashDumpTcs.TrySetResult(data);
                    }
                    else if (kind == "kmKetQua")
                    {
                        NhanGoiTheoToken(root, data, "kmKetQua", _kmChayToken, _kmChayTcs);
                    }
                    else if (kind == "flashKetQua")
                    {
                        NhanGoiTheoToken(root, data, "flashKetQua", _flashChayToken, _flashChayTcs);
                    }
                    else if (kind == "flashSkuTienDo")
                    {
                        var tokenTienDo = root.TryGetProperty("token", out var tkTd) && tkTd.ValueKind == JsonValueKind.String
                            ? tkTd.GetString()
                            : null;
                        if (tokenTienDo is not null && _flashChayToken is not null
                            && !string.Equals(tokenTienDo, _flashChayToken, StringComparison.Ordinal))
                        {
                            L($"Cầu nối: BỎ gói flashSkuTienDo lạc lượt (token '{tokenTienDo}', đang chờ '{_flashChayToken}').");
                        }
                        else
                        {
                            try { _onFlashSkuTienDo?.Invoke(data); }
                            catch { /* nuốt lỗi callback */ }
                        }
                    }
                    else if (kind == "sellerAppKetQua")
                    {
                        var tokenKq = root.TryGetProperty("token", out var tkKq) && tkKq.ValueKind == JsonValueKind.String ? tkKq.GetString() : null;
                        if (tokenKq is null)
                        {
                            L("Cầu nối: gói sellerAppKetQua KHÔNG có token (extension cũ?) — vẫn nhận.");
                            _sellerAppTcs.TrySetResult(data);
                        }
                        else if (_sellerAppTheoToken.TryRemove(tokenKq, out var phien))
                        {
                            _sellerAppTheoTcs.TryRemove(phien.Tcs, out _);
                            var now = DateTime.UtcNow.Ticks;
                            Interlocked.Exchange(ref phien.HoatDongTicks, now);
                            phien.DaNhan = true;
                            if (string.Equals(tokenKq, _sellerAppToken, StringComparison.Ordinal))
                            {
                                Interlocked.Exchange(ref _sellerAppHoatDongTicks, now);
                                _sellerAppDaNhan = true;
                            }
                            phien.Tcs.TrySetResult(data);
                        }
                        else
                        {
                            L($"Cầu nối: BỎ gói sellerAppKetQua lạc lượt (token '{tokenKq}', đang chờ '{_sellerAppToken ?? "(không có lượt)"}').");
                        }
                    }
                    else if (kind == "sellerAppTienDo")
                    {
                        NhanTienDoSellerApp(root, data);
                    }
                    else if (kind == "workerTabsClosed")
                    {
                        var tokenWt = root.TryGetProperty("token", out var tkWt) && tkWt.ValueKind == JsonValueKind.String ? tkWt.GetString() : null;
                        if (!string.IsNullOrEmpty(tokenWt) && _workerTabsClosedTheoToken.TryRemove(tokenWt, out var wTcs))
                        {
                            wTcs.TrySetResult(data);
                        }
                    }
                    else if (kind == "productShop")
                    {
                        NhanGoiProductSync(root, data, kind);
                    }
                    break;
                }

                case "pickupDone":
                {
                    var ok = root.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
                    _pickupTcs.TrySetResult(ok);
                    break;
                }

                case "pickupOtherDone":
                {
                    var ok = root.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
                    _pickupOtherTcs.TrySetResult(ok);
                    break;
                }

                case "orderPrepared":
                {
                    var code = root.TryGetProperty("orderCode", out var oc) ? (oc.GetString() ?? string.Empty) : string.Empty;
                    var b64 = root.TryGetProperty("slipBase64", out var sb) ? (sb.GetString() ?? string.Empty) : string.Empty;
                    var trk = root.TryGetProperty("tracking", out var tk) ? tk.GetString() : null;
                    _prepareTcs.TrySetResult(new PrepareResult(code, b64, trk));
                    break;
                }

                case "noOrder":
                    _prepareTcs.TrySetResult(null);
                    break;

                case "prepareBlocked":
                    PrepareBlockedSeen = true;
                    _prepareTcs.TrySetResult(null);
                    break;

                case "shopTabClosed":
                {
                    var ok = root.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
                    _closeShopTcs.TrySetResult(ok);
                    break;
                }

                case "slipRedownloaded":
                {
                    // base64 phiếu ("" khi không thấy đơn / chưa có nút In phiếu). Rút chuỗi ra ngay (không giữ doc).
                    var b64 = root.TryGetProperty("slipBase64", out var sb) ? sb.GetString() : null;
                    _redownloadTcs.TrySetResult(b64);
                    break;
                }

                case "loginWait":
                {
                    // Không hoàn tất chặng nào — chỉ ghi nhớ lý do mới nhất (xem LyDoChoDangNhap).
                    var reason = root.TryGetProperty("reason", out var rs) && rs.ValueKind == JsonValueKind.String ? rs.GetString() : null;
                    var url = root.TryGetProperty("url", out var us) && us.ValueKind == JsonValueKind.String ? us.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(reason))
                    {
                        LyDoChoDangNhap = string.IsNullOrWhiteSpace(url) ? reason : $"{reason} · tab: {url}";
                    }
                    break;
                }

                case "progress":
                {
                    var m = root.TryGetProperty("message", out var mm) ? mm.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(m))
                    {
                        L("extension: " + m);
                    }
                    break;
                }

                case "captcha":
                {
                    CaptchaSeen = true;
                    // Hoàn tất mọi chặng ĐANG chờ (bất kể pha nào) để C# thoát nhanh + kiểm CaptchaSeen.
                    _atSellerTcs.TrySetResult(false);
                    _shopListTcs.TrySetResult(null);
                    _detailTcs.TrySetResult("captcha");
                    _ordersTcs.TrySetResult(null);
                    _finalsTcs.TrySetResult(null);
                    _pickupTcs.TrySetResult(false);
                    _pickupOtherTcs.TrySetResult(false);
                    _prepareTcs.TrySetResult(null);
                    _closeShopTcs.TrySetResult(false);
                    _redownloadTcs.TrySetResult(null);
                    _returnsTcs.TrySetResult(null);
                    _productCountTcs.TrySetResult(null);
                    // Hai chặng KM cũng phải được hoàn tất: hạn của chúng là 900s/240s, không đánh thức thì
                    // vòng KM đứng chờ cả 15 phút cho một trang verify đã hiện ra từ giây thứ nhất.
                    _kmChayTcs.TrySetResult(null);
                    _kmDumpTcs.TrySetResult(null);
                    // Lượt dò Flash Sale cũng phải được đánh thức: hạn của nó là 600s, và ngồi chờ hết 10 phút
                    // cho một trang verify đã hiện ra từ giây thứ nhất là 3 phút mù.
                    _flashDumpTcs.TrySetResult(null);
                    // Và LUỒNG THẬT của Flash Sale — hạn 2700s. Quên chặng này là mỗi shop đứng chờ 45 phút cho
                    // một trang verify đã hiện từ giây đầu — nuốt trọn cả khe nghỉ dành cho gói đó.
                    _flashChayTcs.TrySetResult(null);
                    // "Quản lý SP": hạn im lặng tới 15 phút — captcha hiện ra thì thoát ngay trên mọi tab đang chờ.
                    _sellerAppTcs.TrySetResult(null);
                    foreach (var kv in _sellerAppTheoToken)
                    {
                        if (_sellerAppTheoToken.TryRemove(kv.Key, out var p))
                            p.Tcs.TrySetResult(null);
                    }
                    foreach (var p in _sellerAppTheoTcs.Values)
                    {
                        p.Tcs.TrySetResult(null);
                    }
                    foreach (var kv in _workerTabsClosedTheoToken)
                    {
                        if (_workerTabsClosedTheoToken.TryRemove(kv.Key, out var wt))
                            wt.TrySetResult(null);
                    }
                    // Và chặng đọc shop_info của "Mở shop": captcha hiện ra thì thoát ngay, không ngồi chờ hết hạn.
                    lock (_productSyncKhoa) { _productShopTcs.TrySetResult(null); }
                    // "Mở shop": lệnh tô sáng dòng cũng phải được đánh thức (hạn 60s) — captcha lúc về picker thì C# báo captcha ngay, không chờ hết hạn.
                    _highlightShopTcs.TrySetResult(null);
                    break;
                }

                case "error":
                {
                    var m = root.TryGetProperty("message", out var mm) ? mm.GetString() : "lỗi extension";
                    L("extension LỖI: " + m);
                    var ex = new InvalidOperationException("Extension báo lỗi: " + m);
                    // CHỈ fault chặng ĐANG được await (StageWaiter) để phiên thoát sớm — KHÔNG fault hàng loạt TCS
                    // không ai await (trước đây fault cả 11 → 10 exception mồ côi → UnobservedTaskException). Các chặng
                    // không await được để NGUYÊN (pending → ResetStages thay mới ở vòng sau; task pending KHÔNG raise unobserved).
                    _waiter.FaultCurrent(ex);
                    foreach (var p in _sellerAppTheoTcs.Values)
                    {
                        if (p.DangAwait)
                            p.Tcs.TrySetException(ex);
                    }
                    break;
                }
            }
        }
        catch { /* message lạ — bỏ qua, để timeout xử lý */ }
        finally
        {
            doc.Dispose();
        }
    }

    /// <summary>
    /// Nhận một gói kết quả "tạo chương trình" vào ĐÚNG chặng của nó, sau khi lọc <b>GÓI LẠC LƯỢT</b>.
    /// <para>Token khác nhãn của lượt đang chờ ⇒ đây là kết quả của shop TRƯỚC tới muộn (chuyện thường gặp khi
    /// shop trước vừa hết hạn chờ). Ghi log rồi BỎ — nhận nó là gán kết quả shop này cho shop kia, và nhật ký
    /// sẽ ghi "tạo được 240 sản phẩm" cho một shop chưa làm gì.</para>
    /// <para>Token <c>null</c> (bản extension cũ chưa gửi token) thì vẫn NHẬN, chỉ ghi log: chốt này sinh ra để
    /// chặn gói LẠC, không phải để làm chết cả lượt chạy khi bản cài chưa đồng bộ.</para>
    /// <para><b>MỘT thân cho cả hai kind</b> (<c>kmKetQua</c> · <c>flashKetQua</c>): hai bản chép của cùng phép
    /// lọc là hai luật trôi lệch nhau, mà triệu chứng của lệch chỉ là một con số nằm nhầm ô lưới.</para>
    /// </summary>
    private void NhanGoiTheoToken(
        JsonElement root, string? data, string kind, string? tokenDangCho, TaskCompletionSource<string?> tcs)
    {
        var token = root.TryGetProperty("token", out var tk) && tk.ValueKind == JsonValueKind.String
            ? tk.GetString()
            : null;
        if (token is null)
        {
            L($"Cầu nối: gói {kind} KHÔNG có token (extension cũ?) — vẫn nhận.");
            tcs.TrySetResult(data);
            return;
        }
        if (tokenDangCho is not null && !string.Equals(token, tokenDangCho, StringComparison.Ordinal))
        {
            L($"Cầu nối: BỎ gói {kind} lạc lượt (token '{token}', đang chờ '{tokenDangCho}').");
            return;
        }
        tcs.TrySetResult(data);
    }

    /// <summary>
    /// Nhận gói tiến độ <c>sellerAppTienDo</c> (<c>data = {text}</c>): CHỈ khi token khớp một phiên đang chờ trong <see cref="_sellerAppTheoToken"/> thì làm mới mốc hoạt động (hạn im lặng) và chuyển chữ cho callback tiến độ riêng của token đó (hoặc <see cref="SellerAppTienDo"/> mặc định).
    /// Gói lạc lượt / không token bị bỏ — nó không được kéo dài hạn của một shop/tab khác. Không bao giờ ném.
    /// </summary>
    private void NhanTienDoSellerApp(JsonElement root, string? data)
    {
        var token = root.TryGetProperty("token", out var tk) && tk.ValueKind == JsonValueKind.String ? tk.GetString() : null;
        if (string.IsNullOrEmpty(token) || !_sellerAppTheoToken.TryGetValue(token, out var phien))
        {
            L($"Cầu nối: BỎ gói sellerAppTienDo lạc lượt (token '{token}', đang chờ '{_sellerAppToken ?? "(không có lượt)"}').");
            return;
        }
        var now = DateTime.UtcNow.Ticks;
        Interlocked.Exchange(ref phien.HoatDongTicks, now);
        phien.DaNhan = true;
        if (string.Equals(token, _sellerAppToken, StringComparison.Ordinal))
        {
            Interlocked.Exchange(ref _sellerAppHoatDongTicks, now);
            _sellerAppDaNhan = true;
        }
        try
        {
            string? text = null;
            if (!string.IsNullOrEmpty(data))
            {
                using var d = JsonDocument.Parse(data);
                if (d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    text = t.GetString();
                }
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                (phien.TienDo ?? _sellerAppTienDo)?.Invoke(text!);
            }
        }
        catch { /* tiến độ là phụ — gói lạ hay người nhận lỗi không được làm hỏng luồng nhận */ }
    }

    /// <summary>
    /// Nhận gói <c>productShop</c> của lệnh <c>readSyncShop</c> ("Mở shop"). <b>Gói không token, hoặc token KHÁC việc đang chờ, hoặc không có việc nào đang chờ ⇒ BỎ</b> (ghi log):
    /// đó là gói muộn của việc / shop trước. Gói đúng token hoàn tất chặng tương ứng.
    /// </summary>
    private void NhanGoiProductSync(JsonElement root, string? data, string kind)
    {
        var token = root.TryGetProperty("token", out var tk) && tk.ValueKind == JsonValueKind.String ? tk.GetString() : null;
        lock (_productSyncKhoa)
        {
            if (string.IsNullOrEmpty(token))
            {
                L($"Cầu nối: BỎ gói {kind} KHÔNG có token.");
                return;
            }

            if (_productSyncToken is null || !string.Equals(token, _productSyncToken, StringComparison.Ordinal))
            {
                L($"Cầu nối: BỎ gói {kind} lạc lượt (token '{token}', đang chờ '{_productSyncToken ?? "(không có lượt)"}').");
                return;
            }

            _productShopTcs.TrySetResult(data);
        }
    }

    /// <summary>Đọc trường <c>data</c>: chuỗi → lấy nguyên; object/array → JSON thô (để hàm parse thuần xử lý). Không có → null.</summary>
    private static string? ReadDataAsString(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var d))
        {
            return null;
        }
        return d.ValueKind == JsonValueKind.String ? d.GetString() : d.GetRawText();
    }

    public void Dispose()
    {
        // Dừng nhịp giữ-sống TRƯỚC khi bỏ server: timer còn chạy sẽ gọi SendAsync trên _ws vừa dispose.
        try { _giuSong?.Dispose(); } catch { }
        _giuSong = null;
        try { _ws?.Dispose(); } catch { }
        _ws = null;
    }
}
