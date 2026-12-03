using XuLyDonShopee.Core.Models;

namespace XuLyDonShopee.Core.Services;

/// <summary>Quyết định sau bước "đặt địa chỉ lấy hàng" (xem <see cref="ShopFlowRunner.QuyetDinhSauDatDiaChi"/>).</summary>
internal enum SauDatDiaChi
{
    /// <summary>Đã đặt được địa chỉ → chạy tiếp vòng Chuẩn bị hàng (in phiếu).</summary>
    XuDon,

    /// <summary>Rơi vào captcha/verify → dừng shop này (hành vi cũ, không đổi).</summary>
    DungViCaptcha,

    /// <summary>KHÔNG đặt được địa chỉ lấy hàng → dừng SHOP này (không in phiếu); vòng ngoài vẫn chạy shop kế.</summary>
    DungViDiaChi,
}

/// <summary>Có chạy bước "đặt địa chỉ lấy hàng" trong lượt này không, và chạy để LÀM GÌ
/// (xem <see cref="ShopFlowRunner.QuyetDinhBuocDiaChi"/>).</summary>
internal enum BuocDiaChi
{
    /// <summary>Không chạy bước địa chỉ (shop không có đơn chờ lấy hàng và cũng không có cảnh báo nào cần gỡ).</summary>
    Bo,

    /// <summary>Có đơn Chờ Lấy Hàng + có thư mục phiếu → đặt địa chỉ RỒI xử đơn (in phiếu) như xưa nay.</summary>
    DatRoiXuDon,

    /// <summary>Shop đang có BANNER lỗi địa chỉ mà lượt này không xử đơn được → vẫn chạy bước địa chỉ, nhưng CHỈ
    /// để biết shop còn lỗi hay không (đặt được thì vòng ngoài tự gỡ banner + báo Hub). Không chuẩn bị hàng,
    /// không in phiếu.</summary>
    ThuLaiChoCanhBao,
}

/// <summary>Quyết định sau khi ĐỌC xong trang trả hàng, TRƯỚC khi chạy luật đếm
/// (xem <see cref="ShopFlowRunner.QuyetDinhLuotTraHang"/>).</summary>
internal enum SauDocTraHang
{
    /// <summary>Không đọc được số yêu cầu (trang chưa render / đổi giao diện) → bỏ lượt, mốc GIỮ NGUYÊN.</summary>
    BoLuotKhongCoSo,

    /// <summary>Đọc được số nhưng KHÔNG chọn được tab "Đơn Trả hàng Hoàn tiền" → số đang là của tab "Tất cả" →
    /// bỏ lượt, mốc GIỮ NGUYÊN.</summary>
    BoLuotSaiTab,

    /// <summary>Số đọc được là của ĐÚNG tab trả hàng → chạy luật đếm + chốt mốc.</summary>
    XuLy,
}

/// <summary>Kết quả <see cref="ShopFlowRunner.QuyetDinhLuotTraHang"/>: nhánh xử lý + số yêu cầu đọc được
/// (0 ở nhánh <see cref="SauDocTraHang.BoLuotKhongCoSo"/>).</summary>
internal readonly record struct LuotDocTraHang(SauDocTraHang Nhanh, int SoMoi);

/// <summary>
/// Kết quả lượt đưa trang chọn shop (<c>/portal/shop</c>) về trạng thái SẴN SÀNG — xem
/// <see cref="ShopFlowRunner.DongTabShopAsync"/>. Hai lối hỏng phải TÁCH ĐÔI vì người trực chữa hai kiểu, và vì
/// vòng chạy quyết định khác nhau (mở lại trình duyệt cứu được ca cầu nối, không cứu được trang hỏng).
/// </summary>
internal enum KetQuaVePicker
{
    /// <summary>Trang chọn shop đã sẵn sàng cho shop kế.</summary>
    VeDuoc,

    /// <summary>KHÔNG lượt thử nào gửi đi được vì cầu nối không sống lại ⇒ <b>chưa có bằng chứng nào</b> nói trang
    /// chọn shop hỏng. Bệnh nằm ở WebSocket/trình duyệt.</summary>
    CauNoiChet,

    /// <summary>Có ít nhất một lượt gửi đi được lúc cầu nối đang sống mà extension vẫn không đưa được trang chọn
    /// shop về trạng thái sạch (trả <c>ok=false</c>, hoặc im lặng tới hết hạn chặng).</summary>
    PickerHong,

    /// <summary>(Chỉ kiểu vào thẳng) Extension báo trình duyệt đang ở shop KHÁC shop vừa chạy
    /// (<see cref="OrdersBridgeChannel.MocLoiKhacShopKhiDongTab"/>). Không phải bệnh picker/cầu nối: KHÔNG gửi lại, vòng phải
    /// dừng hẳn (<c>KhacShopDaLuu</c>). Lý do nguyên văn ở <see cref="ShopFlowRunner.LoiKhacShopKhiDongTab"/>.</summary>
    KhacShop,
}

/// <summary>
/// <b>FLOW của MỘT shop trên tab đang mở</b>: đọc đơn tab "Tất cả" → lấy "Số tiền cuối cùng" → callback lưu
/// DB/GSheet/hub → (nếu có đơn Chờ Lấy Hàng) đặt địa chỉ lấy hàng + Chuẩn bị hàng từng đơn + in phiếu + revert địa
/// chỉ → bước BÙ: tự tải lại phiếu THIẾU của shop (<see cref="TaiLaiPhieuThieuAsync"/>) → bước PHỤ cuối: check đơn
/// trả hàng. Kèm hai thao tác lẻ trên cùng tab đó: đóng tab shop về picker
/// (<see cref="DongTabShopAsync"/>) và tải lại phiếu một đơn (<see cref="RedownloadSlipAsync"/>).
/// <para>
/// Tách khỏi <see cref="OrdersBridgeSession"/> (đợt dọn 2026-07-30): phiên chỉ còn lo vòng đời (đăng nhập → SSO →
/// lặp shop → nghỉ), còn mọi thứ xảy ra BÊN TRONG một shop nằm ở đây. Trao đổi với extension đi qua
/// <see cref="OrdersBridgeChannel"/> nên test được bằng client WebSocket giả (không cần trình duyệt).
/// </para>
/// </summary>
internal sealed partial class ShopFlowRunner
{
    private readonly OrdersBridgeChannel _ch;
    private readonly Action<string>? _log;
    private readonly string? _invoiceDir;
    private readonly string _province;
    // Callback do App rót — gọi sau khi đọc xong đơn MỖI shop để App lưu DB/GSheet/hub (Core không ref App).
    private readonly Func<string, string, IReadOnlyList<SyncedOrder>, CancellationToken, Task>? _syncCallback;
    // App rót tập order_sn ĐÃ có "Số tiền cuối cùng" trong DB → bỏ qua, không mở lại chi tiết mỗi chu kỳ. null → không lọc.
    private readonly Func<IReadOnlySet<string>>? _finalDoneSns;
    // Tab "Shops": gọi mỗi khi chuẩn bị xong 1 đơn (nhãn shop, MÃ ĐƠN) → App +1 prepare_daily + đánh dấu đơn đó.
    private readonly Action<string, string>? _onOrderPrepared;
    // Bước CUỐI flow shop — check đơn trả hàng (callback do App rót vì Core không biết accountId). Null → bỏ hẳn bước.
    private readonly Func<string, int?>? _returnCountLast;
    private readonly Action<string, int>? _saveReturnCount;
    private readonly Func<IReadOnlyList<YeuCauTraHang>, string>? _saveReturnCodes;
    // Đếm mã CHƯA có trong kho `return_codes` — tín hiệu quyết định còn lật trang trả hàng nữa hay không
    // (Core không biết accountId nên App rót vào). Null → KHÔNG lật trang, chỉ đọc trang đầu.
    private readonly Func<IReadOnlyList<YeuCauTraHang>, int>? _demMaTraChuaBiet;
    // CỜ "CÒN SÓT" bền theo shop (account_shops.tra_hang_con_sot) — đọc đầu lượt, ghi cuối lượt. Bật ⇒ lượt này
    // chạy "chế độ rút tồn đọng" (lật trang cả khi trang đầu toàn mã cũ). Null → coi như không shop nào còn sót
    // ⇒ hành vi y hệt trước 11/08/2026 (đường "Chạy thử" không rót). Đường GHI mang kèm LÝ DO (LyDoSot*, cột
    // tra_hang_sot_ly_do) — đường ĐỌC vẫn chỉ bool vì chế độ rút tồn đọng không phụ thuộc lý do.
    private readonly Func<string, bool>? _conSotTraHang;
    private readonly Action<string, bool, string>? _luuConSotTraHang;

    // LÝ DO còn sót — giá trị cột account_shops.tra_hang_sot_ly_do, hằng có tên để runner/repo/test dùng chung
    // một bảng chữ. Phân đôi về bản chất: `tran` tự hết khi danh sách vơi; nhóm còn lại là trang/selector có
    // vấn đề, cờ sẽ đứng im qua các lượt và người vận hành cần nhìn thấy điều đó trong nhật ký.
    internal const string LyDoSotTran = "tran";          // chạm trần dòng/trang một lượt
    internal const string LyDoSotSapXep = "sap_xep";     // không đổi được sắp xếp
    internal const string LyDoSotLatTruot = "lat_truot"; // lật trang trượt (bấm không ăn / danh sách không vẽ lại)
    internal const string LyDoSotDocHong = "doc_hong";   // ô tổng có số mà 0 dòng — selector dòng có thể đã đổi

    /// <summary>Lời người-đọc-được cho mã lý do còn sót — dùng ở câu log "GIỮ NGUYÊN mốc" cuối lượt check.
    /// Nhánh mặc định CỐ Ý tự tố: hàm này chỉ nhận giá trị do chính <c>CheckDonTraHangAsync</c> gán, nên rơi vào
    /// đó nghĩa là có điểm hạ <c>docDuSau</c> mới quên gán lý do — phải LỘ ra trong nhật ký chứ không im lặng in
    /// chuỗi rỗng (phản biện 11/08/2026).</summary>
    internal static string MoTaLyDoSot(string lyDo) => lyDo switch
    {
        LyDoSotTran => "chạm trần một lượt — danh sách vơi bớt sẽ tự đọc được phần sâu hơn",
        LyDoSotSapXep => "không đổi được sắp xếp — cần xem selector/giao diện nút sắp xếp",
        LyDoSotLatTruot => "lật trang trượt — tạm thời, lượt sau thử lại",
        LyDoSotDocHong => "ô tổng có số mà không đọc được dòng nào — selector dòng có thể đã đổi",
        _ => $"không rõ lý do '{lyDo}' — điểm hạ cờ mới chưa gán lý do (lỗi code, báo dev)",
    };
    // TỰ TẢI LẠI PHIẾU THIẾU: App trả danh sách order_sn của ĐÚNG shop đang mở đang có mã vận đơn NHƯNG thiếu file
    // PDF hợp lệ, đã xếp MỚI NHẤT TRƯỚC (Core không biết accountId/thư mục phiếu của App). Null → bỏ HẲN bước —
    // đó cũng là đường "Chạy thử" (RunSliceCoreAsync): nó chỉ đọc, không lưu, nên không được kéo theo bước này.
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<string>>>? _layDonThieuPhieu;
    // Shop này có đang treo BANNER lỗi địa chỉ trên tab Shops không (App rót — Core không biết accountId/DB).
    // Null → coi như không shop nào có banner ⇒ hành vi y hệt trước 10/08/2026 (đường "Chạy thử" không rót).
    private readonly Func<string, bool>? _dangCoCanhBaoDiaChi;
    // Callback thông báo khi đọc được số lượng sản phẩm và hạn mức của shop (shopLogin, tongSp, gioiHanSp).
    private readonly Action<string, int?, int?>? _onProductCountRead;

    // Tập rỗng dùng khi _finalDoneSns null (tránh cấp phát mỗi shop).
    private static readonly IReadOnlySet<string> EmptyFinalSet = new HashSet<string>();

    /// <summary>
    /// CHỐT CHẶN số đơn Chuẩn bị hàng trong MỘT lượt của MỘT shop — vòng <c>prepareNextOrder</c> dừng theo tín hiệu
    /// "hết đơn" của extension, hằng này chỉ là dây bảo hiểm để một extension kẹt (luôn trả đơn) KHÔNG quay vô tận.
    /// Để thấp (50) vì mỗi đơn tốn tới <see cref="OrdersBridgeChannel.ChoChang.Prepare"/>: shop nhiều đơn hơn thì
    /// lượt sau xử tiếp, chứ không ngồi một shop cả buổi trong khi các shop khác chưa được sờ tới.
    /// <para>KHÁC <c>OrderPersistPipeline.HubPushBatchSize</c> (200): đó là cỡ LÔ đẩy đơn lên hub — thao tác HTTP
    /// thuần, rẻ, nên chia to cho ít lượt gọi. Hai con số ở hai tầng khác nhau, KHÔNG liên quan.</para>
    /// </summary>
    private const int TranDonMoiLuotShop = 50;

    /// <summary>
    /// CHỐT CHẶN số đơn TỰ TẢI LẠI PHIẾU trong MỘT lượt của MỘT shop. Mỗi lượt <c>redownloadSlip</c> là một vòng
    /// điều hướng THẬT trên Seller Centre (về danh sách "Tất cả" → duyệt trang tìm card → bấm In phiếu giao → chờ
    /// tab phiếu), tốn tới <see cref="OrdersBridgeChannel.ChoChang.Redownload"/> mỗi đơn — lần đầu bật tính năng có
    /// thể tồn đọng hàng trăm đơn thiếu phiếu, tải hết trong một vòng là shop này ngốn cả buổi còn shop khác chưa
    /// được sờ tới. Lấy <b>MỚI NHẤT TRƯỚC</b> (xem <see cref="ChiaTheoTranTaiLaiPhieu"/>), phần còn lại để vòng sau
    /// và LOG rõ số bỏ lại — cấm im lặng cắt.
    /// <para>Thấp hơn <see cref="TranDonMoiLuotShop"/> (50) vì đây là việc BÙ (đơn đáng lẽ đã có phiếu từ vòng
    /// trước), không phải việc chính của lượt.</para>
    /// </summary>
    private const int TranTaiLaiPhieuMoiShop = 20;

    // ── "Đồng bộ SP" ĐỌC DẦN sau check đơn mỗi shop (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md) ─────────────────────────────────────────────────
    // Sáu callback do App rót (Core không biết DB/Hub). `duocDongBoSp` + `ketThucGheSp` null ⇒ BỎ HẲN bước (đường "Chạy thử", KM/Combo/Flash): chuỗi lệnh gửi xuống extension y hệt trước khi có tính năng này.
    //  · _duocDongBoSp(shopLogin, nganSach, ct): "lượt ghé này có đọc SP của shop không" — App xét tick / phanh / lịch / yêu cầu / cờ vòng / Hub, ghi lần thử (lượt MỚI), và làm việc không đụng Shopee.
    //    Trả KeHoachGheSp (K việc tối đa, có cần Shopee không) hoặc null. Ném/hết hạn ⇒ coi như KHÔNG (phía an toàn).
    //  · _xacMinhShopSp(shopLogin, shopId, shopName, ct): shop_info ĐẦU lượt ghé đọc xong — App xác minh đây có đúng shop không. false ⇒ App đã tự đóng lượt (ghi lỗi của shop): runner dừng, KHÔNG đọc trang nào.
    //  · _viecKeTiepSp(shopLogin, ct): việc kế tiếp (một trang / một lần kiểm) hoặc null = hết việc / đủ K. Chỉ NHÌN (không tính gì): runner có thể bỏ việc đó vì hết ngân sách.
    //  · _nhanKetQuaViecSp(shopLogin, ketQua, ct): App nhận kết cục của MỘT việc và nói tiếp / dừng-và-chốt / dừng-hẳn (429, chặn, đăng nhập: không gửi thêm request nào, kể cả shop_info cuối).
    //  · _ketThucGheSp(shopLogin, ketQuaCuoi, ct): hết việc — kết quả shop_info CUỐI (hoặc không đọc) — App xác minh lại, đẩy Hub MỘT phần tạm, commit tiến độ (hoặc bỏ dữ liệu lượt ghé), chốt nếu đủ điều kiện.
    //  · _huyDongBoSp(shopLogin, nguoiDungHuy): lượt ghé BỊ BỎ giữa chừng. nguoiDungHuy = ct đã huỷ (người dùng Dừng / khung ngoài) ⇒ App HOÀN lần thử; false = runner tự bỏ callback
    //    (quá hạn / lỗi lạ) ⇒ App đóng bằng LỖI SHOP (vòng sửa 2, T3). Hạ cờ "đang đồng bộ…" cả hai. KHÔNG nhận ct (ct có thể đã huỷ): đây là việc dọn dẹp, phải chạy được cả khi người dùng vừa bấm Dừng.
    private readonly Func<string, TimeSpan, CancellationToken, Task<KeHoachGheSp?>>? _duocDongBoSp;
    private readonly Func<string, long, string?, CancellationToken, Task<bool>>? _xacMinhShopSp;
    private readonly Func<string, CancellationToken, Task<ViecGheSp?>>? _viecKeTiepSp;
    private readonly Func<string, KetQuaViecSp, CancellationToken, Task<HuongSauViec>>? _nhanKetQuaViecSp;
    private readonly Func<string, KetQuaCuoiGhe, CancellationToken, Task>? _ketThucGheSp;
    private readonly Func<string, bool, Task>? _huyDongBoSp;

    /// <summary>
    /// Trần CHỜ callback "được ghé không" / "xác minh shop" / "việc kế tiếp" / "nhận kết quả" của App (vòng sửa 1, S4: <b>45 giây</b>). Bên trong App còn có hạn riêng cho từng lần hỏi Hub (15 giây);
    /// trần này là LƯỚI DỰ PHÒNG khi callback bỏ qua <c>ct</c> mà treo. Quá hạn ⇒ coi như "không" (phía an toàn) và gọi callback huỷ.
    /// </summary>
    internal static readonly TimeSpan HanHoiApp = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Trần CHỜ callback KẾT THÚC lượt ghé (xác minh lại + đẩy Hub + ghi DB + chốt + tự ghép): <b>4 phút</b>. App tự cắt ở 3 phút (<c>DongBoSanPhamVong.HanDayHub</c>, dùng chung cho đẩy + chốt + ghép) nên
    /// trần này CAO HƠN một nhịp — runner chỉ cắt khi callback bỏ qua token mà treo. Hub treo KHÔNG được kéo dài vòng check đơn quá hạn này.
    /// </summary>
    internal static readonly TimeSpan HanGoiApp = TimeSpan.FromMinutes(4);

    /// <summary>Hạn của callback huỷ (<c>huyDongBoSp</c>) — thuần DB/UI nên ngắn.</summary>
    internal static readonly TimeSpan HanHuyApp = TimeSpan.FromSeconds(10);

    /// <summary>Hạn chờ gói <c>productPage</c> — mặc định = <see cref="OrdersBridgeChannel.ChoChang.ProductPage"/>; CHỈ test đổi (rút ngắn).</summary>
    internal TimeSpan HanChoDocTrang { get; set; } = OrdersBridgeChannel.ChoChang.ProductPage;

    /// <summary>Hạn chờ gói <c>productCheck</c> — mặc định = <see cref="OrdersBridgeChannel.ChoChang.ProductCheck"/>; CHỈ test đổi (rút ngắn).</summary>
    internal TimeSpan HanChoKiemSp { get; set; } = OrdersBridgeChannel.ChoChang.ProductCheck;

    /// <summary>Hạn chờ gói <c>productShop</c> (shop_info) — mặc định <see cref="OrdersBridgeChannel.ChoChang.ProductShop"/>; CHỈ test đổi (rút ngắn).</summary>
    internal TimeSpan HanChoDocShop { get; set; } = OrdersBridgeChannel.ChoChang.ProductShop;

    /// <summary>Hạn chờ callback KẾT THÚC — mặc định <see cref="HanGoiApp"/>; CHỈ test đổi (rút ngắn).</summary>
    internal TimeSpan HanChoGoiApp { get; set; } = HanGoiApp;

    /// <summary>Hạn chờ callback HỎI / XÁC MINH / VIỆC KẾ / NHẬN KẾT QUẢ — mặc định <see cref="HanHoiApp"/>; CHỈ test đổi (rút ngắn).</summary>
    internal TimeSpan HanChoHoiApp { get; set; } = HanHoiApp;

    /// <summary>
    /// NGÂN SÁCH thời gian của lượt ghé của shop SẮP chạy: phiên đặt TRƯỚC mỗi shop (<see cref="DocDanSp.NganSachLuotGhe"/>: lớn nhất của (quãng nghỉ tối thiểu − 30 giây) và 150 giây — D10).
    /// Mặc định (mọi caller khác) = hạn cứng <see cref="DocDanSp.HanCungLuotGhe"/>. Runner không gửi một việc nào mà (đã dùng + nghỉ sắp bốc + dự kiến) vượt ngân sách.
    /// </summary>
    internal TimeSpan NganSachGheSp { get; set; } = DocDanSp.HanCungLuotGhe;

    /// <summary>HẠN CỨNG của cả lượt ghé đồng bộ SP (mặc định <see cref="DocDanSp.HanCungLuotGhe"/> = 4 phút): quá thì mọi chặng đang chờ bị cắt, dữ liệu của lượt ghé bị bỏ. CHỈ test rút ngắn (không ai chờ 4 phút thật).</summary>
    internal TimeSpan HanCungGheSp { get; set; } = DocDanSp.HanCungLuotGhe;

    /// <summary>Thời gian lượt ghé đồng bộ SP của shop VỪA CHẠY đã tiêu (từ lúc bắt đầu bước tới lúc xong; 0 = bước không chạy). Phiên đọc để TRỪ vào quãng nghỉ giữa hai shop.</summary>
    internal TimeSpan ThoiGianGheSpCuoi { get; private set; }

    // ── CHỖ NỐI TEST (production để mặc định): đồng hồ, nghỉ giữa việc, bộ bốc số — để test không ngủ thật. ──

    /// <summary>Đồng hồ của bước đồng bộ SP (đo thời gian lượt ghé, ngân sách, hạn cứng). Production = giờ thật.</summary>
    internal Func<DateTime> DongHoGhe { get; set; } = () => DateTime.UtcNow;

    /// <summary>Nghỉ TRƯỚC mỗi việc (15–25 giây). Production = <c>Task.Delay</c>; test tiêm bản không ngủ và ghi lại các khoảng nghỉ.</summary>
    internal Func<TimeSpan, CancellationToken, Task> NghiGiuaViecSp { get; set; } = (d, ct) => Task.Delay(d, ct);

    /// <summary>Bộ bốc khoảng nghỉ ngẫu nhiên giữa các việc. Test tiêm bản có hạt giống.</summary>
    internal Random RngGhe { get; set; } = Random.Shared;

    /// <summary><see cref="ThanShopAsync"/> đã chạy tới CUỐI (không rơi vào 3 nhánh <c>return</c> sớm: captcha khi đọc đơn / captcha khi đặt địa chỉ /
    /// không đặt được địa chỉ). Reset ở đầu <see cref="RunShopOrdersAsync"/>. Bước đồng bộ SP chỉ chạy khi cờ này bật.</summary>
    private bool _thanShopChayTron;

    public ShopFlowRunner(
        OrdersBridgeChannel channel,
        Action<string>? log,
        string? invoiceDir,
        string province,
        Func<string, string, IReadOnlyList<SyncedOrder>, CancellationToken, Task>? syncCallback,
        Func<IReadOnlySet<string>>? finalDoneSns,
        Action<string, string>? onOrderPrepared,
        Func<string, int?>? returnCountLast,
        Action<string, int>? saveReturnCount,
        Func<IReadOnlyList<YeuCauTraHang>, string>? saveReturnCodes,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>>? layDonThieuPhieu = null,
        Func<IReadOnlyList<YeuCauTraHang>, int>? demMaTraChuaBiet = null,
        Func<string, bool>? dangCoCanhBaoDiaChi = null,
        Func<string, bool>? conSotTraHang = null,
        Action<string, bool, string>? luuConSotTraHang = null,
        Action<string, int?, int?>? onProductCountRead = null,
        Func<string, TimeSpan, CancellationToken, Task<KeHoachGheSp?>>? duocDongBoSp = null,
        Func<string, KetQuaCuoiGhe, CancellationToken, Task>? ketThucGheSp = null,
        Func<string, long, string?, CancellationToken, Task<bool>>? xacMinhShopSp = null,
        Func<string, bool, Task>? huyDongBoSp = null,
        Func<string, CancellationToken, Task<ViecGheSp?>>? viecKeTiepSp = null,
        Func<string, KetQuaViecSp, CancellationToken, Task<HuongSauViec>>? nhanKetQuaViecSp = null,
        IXoaSpTheoYeuCauHub? xoaSpHub = null)
    {
        _ch = channel;
        _log = log;
        _invoiceDir = invoiceDir;
        _province = province;
        _syncCallback = syncCallback;
        _finalDoneSns = finalDoneSns;
        _onOrderPrepared = onOrderPrepared;
        _returnCountLast = returnCountLast;
        _saveReturnCount = saveReturnCount;
        _saveReturnCodes = saveReturnCodes;
        _layDonThieuPhieu = layDonThieuPhieu;
        _demMaTraChuaBiet = demMaTraChuaBiet;
        _dangCoCanhBaoDiaChi = dangCoCanhBaoDiaChi;
        _conSotTraHang = conSotTraHang;
        _luuConSotTraHang = luuConSotTraHang;
        _onProductCountRead = onProductCountRead;
        _duocDongBoSp = duocDongBoSp;
        _ketThucGheSp = ketThucGheSp;
        _xacMinhShopSp = xacMinhShopSp;
        _huyDongBoSp = huyDongBoSp;
        _viecKeTiepSp = viecKeTiepSp;
        _nhanKetQuaViecSp = nhanKetQuaViecSp;
        _xoaSpHub = xoaSpHub;
    }

    /// <summary>Nhãn shop KHÔNG đặt được địa chỉ lấy hàng (null = chưa dính). Cùng khuôn cờ với
    /// <see cref="OrdersBridgeChannel.CaptchaSeen"/>: <see cref="RunShopOrdersAsync"/> đặt, vòng ngoài (phiên) đọc
    /// để BỎ QUA shop này (không in phiếu) rồi sang shop kế — KHÔNG đẻ kênh sự kiện thứ hai.</summary>
    public string? PickupFailedShop { get; set; }

    /// <summary>Nhãn shop ĐẶT ĐƯỢC địa chỉ lấy hàng trong lượt này (null = chưa/không chạy bước đặt địa chỉ).
    /// Đối xứng <see cref="PickupFailedShop"/> — vòng ngoài (phiên) đọc để TỰ GỠ banner lỗi địa chỉ cũ của shop
    /// đó. CHỈ đặt khi bước đặt địa chỉ THỰC SỰ chạy và trả ok: shop 0 đơn chờ lấy hàng không chạy bước này nên
    /// KHÔNG được coi là "đã hết lỗi" (chưa chứng minh được gì).</summary>
    public string? PickupOkShop { get; set; }

    /// <summary>
    /// <b>Shop đang chạy ĐÃ GỬI lệnh <c>prepareNextOrder</c> lần nào chưa.</b> Bật NGAY TRƯỚC mỗi lần gửi (không
    /// phải sau khi nhận trả lời): lệnh bay sang extension rồi cầu nối mới đứt cũng vẫn là "đã gửi" — chính là ca
    /// <see cref="CauNoiRotGiuaChangException"/>, nơi ta KHÔNG biết extension đã chuẩn bị hàng tới đâu.
    /// <para><b>Vì sao có cờ này:</b> vòng ngoài (<see cref="OrdersBridgeSession.RunAllShopsAsync"/>) cho shop rơi
    /// vì cầu nối một lượt CHẠY LẠI cuối vòng. Chạy lại một shop đã gửi <c>prepareNextOrder</c> là CHUẨN BỊ HÀNG +
    /// IN PHIẾU thêm lần nữa trên đơn THẬT (đếm trùng, phiếu trùng) — cờ này là chốt chặn duy nhất của ràng buộc đó.</para>
    /// <para><b>Reset ở ĐẦU mỗi shop</b> — cả ở <see cref="RunShopOrdersAsync"/> (mọi caller) lẫn ở đầu mỗi vòng
    /// lặp shop phía phiên (shop có thể hỏng TRƯỚC khi tới đây, vd ngay ở <c>openShopDetail</c>). Quên reset là
    /// shop sau thừa hưởng cờ của shop trước — đúng lớp lỗi đã cắn với <see cref="PickupOkShop"/>.</para>
    /// </summary>
    public bool DaGuiChuanBiHang { get; set; }

    /// <summary>
    /// Phiên đang chạy kiểu <see cref="Models.KieuDangNhap.VaoThang"/> (vào thẳng banhang, không có trang chọn shop):
    /// <see cref="DongTabShopAsync"/> gửi <c>closeShopTab</c> kèm <c>direct:true</c> — extension KHÔNG đóng tab (nó là
    /// tab DUY NHẤT), chỉ điều hướng về trang chủ banhang. <b>PHIÊN đặt</b> (<c>OrdersBridgeSession.DatKieuDangNhap</c>) ở
    /// đầu mỗi đường vào; mặc định false ⇒ mọi chỗ dựng runner độc lập (test, KM) giữ nguyên gói tin subaccount.
    /// </summary>
    public bool VaoThang { get; set; }

    /// <summary>shop_id của shop ĐANG chạy (chỉ kiểu vào thẳng; phiên đặt ở đầu mỗi shop, null = không biết): đính vào
    /// <c>closeShopTab</c> để extension kiểm lại shop ngay khi về trang chủ — xem <c>VaoThangBanHang.LenhDongTabShop</c>.</summary>
    public string? ShopIdVaoThang { get; set; }

    /// <summary>Nguyên văn lỗi của extension khi <see cref="DongTabShopAsync"/> trả <see cref="KetQuaVePicker.KhacShop"/>.</summary>
    public string? LoiKhacShopKhiDongTab { get; private set; }

    private void L(string m) => _log?.Invoke(m);

    /// <summary>
    /// HÀM THUẦN (test được, không cần trình duyệt) — quyết định làm gì sau khi extension trả lời bước
    /// <c>setPickupAddress</c>:
    /// <list type="bullet">
    /// <item><paramref name="captchaSeen"/> → <see cref="SauDatDiaChi.DungViCaptcha"/> (ưu tiên: captcha nuốt luôn
    /// <c>pickupOk=false</c>, thông điệp phải là captcha kẻo người trực xử nhầm).</item>
    /// <item><paramref name="pickupOk"/> = false → <see cref="SauDatDiaChi.DungViDiaChi"/>: dừng SHOP, KHÔNG in phiếu;
    /// vòng ngoài vẫn chạy shop kế. Bài học 28/07: app biết chưa đặt được địa chỉ mà vẫn in phiếu + giao đơn
    /// ⇒ shipper tới sai chỗ lấy hàng.</item>
    /// <item>còn lại → <see cref="SauDatDiaChi.XuDon"/>.</item>
    /// </list>
    /// </summary>
    internal static SauDatDiaChi QuyetDinhSauDatDiaChi(bool pickupOk, bool captchaSeen)
        => captchaSeen ? SauDatDiaChi.DungViCaptcha
            : pickupOk ? SauDatDiaChi.XuDon
            : SauDatDiaChi.DungViDiaChi;

    /// <summary>
    /// HÀM THUẦN (test được, không cần trình duyệt) — lượt này có chạy bước "đặt địa chỉ lấy hàng" không, và
    /// chạy để LÀM GÌ:
    /// <list type="bullet">
    /// <item>Có đơn Chờ Lấy Hàng VÀ có thư mục lưu phiếu → <see cref="BuocDiaChi.DatRoiXuDon"/> (luật cũ, không đổi).</item>
    /// <item>Không xử đơn được, NHƯNG shop đang treo banner lỗi địa chỉ → <see cref="BuocDiaChi.ThuLaiChoCanhBao"/>.
    /// Đây là lỗ hổng vá ngày 10/08/2026: banner chỉ tự hết khi bước địa chỉ CHẠY và trả ok, mà bước đó xưa nay chỉ
    /// chạy khi có đơn chờ lấy hàng ⇒ shop ít đơn (vd <c>piko.store1</c>, 0 đơn suốt nhiều vòng) treo banner vĩnh
    /// viễn dù địa chỉ có thể đã đặt được từ lâu.</item>
    /// <item>Còn lại → <see cref="BuocDiaChi.Bo"/>. Shop không lỗi thì tuyệt đối KHÔNG đụng vào địa chỉ của nó —
    /// mỗi lượt đặt địa chỉ là một thao tác GHI thật trên Seller Centre.</item>
    /// </list>
    /// <para>Có đơn mà THIẾU thư mục phiếu (in phiếu không nổi) + đang có banner ⇒ vẫn
    /// <see cref="BuocDiaChi.ThuLaiChoCanhBao"/>: không in được phiếu không phải lý do để bỏ luôn cơ hội gỡ banner.</para>
    /// </summary>
    internal static BuocDiaChi QuyetDinhBuocDiaChi(int toShip, bool coThuMucPhieu, bool dangCoCanhBao)
        => toShip > 0 && coThuMucPhieu ? BuocDiaChi.DatRoiXuDon
            : dangCoCanhBao ? BuocDiaChi.ThuLaiChoCanhBao
            : BuocDiaChi.Bo;

    /// <summary>Hỏi App "shop này có đang treo banner lỗi địa chỉ không". Callback đọc SQLite trên thread nền của
    /// phiên nên phải bọc kín: hỏng thì coi như KHÔNG có banner — thà bỏ một lượt thử lại còn hơn làm chết cả shop.</summary>
    private bool DangCoCanhBaoDiaChi(string shopLogin)
    {
        if (_dangCoCanhBaoDiaChi is null || string.IsNullOrWhiteSpace(shopLogin))
        {
            return false;
        }
        try { return _dangCoCanhBaoDiaChi(shopLogin); }
        catch (Exception ex)
        {
            L("Không đọc được danh sách cảnh báo địa chỉ: " + ex.ToString() + " — coi như shop không có cảnh báo.");
            return false;
        }
    }

    /// <summary>
    /// BƯỚC ĐẶT ĐỊA CHỈ LẤY HÀNG trên tab shop ĐANG MỞ — tách riêng để HAI nhánh của
    /// <see cref="ThanShopAsync"/> dùng CHUNG: nhánh có đơn (đặt địa chỉ rồi xử đơn) và nhánh
    /// <see cref="BuocDiaChi.ThuLaiChoCanhBao"/> (shop treo banner mà lượt này không xử đơn). Hai nơi tự gửi
    /// lệnh riêng là hai luật trôi lệch — mà bên trong extension bước này còn có dọn modal chắn + thử lại một
    /// lượt, càng không được chép đôi.
    /// </summary>
    private async Task<SauDatDiaChi> DatDiaChiAsync(CancellationToken ct)
    {
        var pickupTcs = _ch.ArmPickup();
        await _ch.SendAsync(new { action = "setPickupAddress", province = _province }).ConfigureAwait(false);
        var pickupOk = await _ch.AwaitAsync(pickupTcs, OrdersBridgeChannel.ChoChang.Pickup, ct).ConfigureAwait(false);
        return QuyetDinhSauDatDiaChi(pickupOk, _ch.CaptchaSeen);
    }

    /// <summary>
    /// TRẢ ĐỊA CHỈ LẤY HÀNG VỀ ĐỊA CHỈ KHÁC — giữ tag "trả hàng" ở địa chỉ mặc định. Chạy sau MỌI lượt đặt địa chỉ
    /// THÀNH CÔNG, kể cả lượt chỉ chạy để gỡ banner (<see cref="BuocDiaChi.ThuLaiChoCanhBao"/>): đặt xong mà không
    /// trả về là shop bị treo tag lấy hàng ở địa chỉ tỉnh, lệch với mọi shop chạy trọn vòng bình thường.
    /// <para>Best-effort: hết giờ thì bỏ qua (đã đặt được địa chỉ rồi, đó mới là việc chính của bước này).</para>
    /// </summary>
    private async Task TraDiaChiVeKhacAsync(CancellationToken ct)
    {
        L("Set địa chỉ lấy hàng về địa chỉ khác (hoàn tất flow shop)...");
        var pickupOtherTcs = _ch.ArmPickupOther();
        await _ch.SendAsync(new { action = "setPickupAddressToOther" }).ConfigureAwait(false);
        try { await _ch.AwaitAsync(pickupOtherTcs, OrdersBridgeChannel.ChoChang.PickupOther, ct).ConfigureAwait(false); }
        catch (TimeoutException) { L("Set địa chỉ khác: quá hạn — bỏ qua."); }
        catch (InvalidOperationException ex)
        {
            // Extension trả `error` cho chặng này (vd mất ngữ cảnh tab shop sau khi service worker khởi động
            // lại). Vẫn là best-effort y như quá hạn: việc chính (đặt địa chỉ + xử đơn) ĐÃ xong — để lỗi này
            // xuyên ra là shop chạy trọn bị đếm "HỎNG giữa chừng", mất tổng kết + mất lượt check trả hàng,
            // 3 shop liên tiếp như vậy còn dừng cả vòng tài khoản.
            L("Set địa chỉ khác: " + ex.Message + " — bỏ qua.");
        }
    }

    // ── GĐ3: đọc đơn (Phần A) + xử đơn (Phần B) trên tab shop đang mở ───────────────────────────────────

    /// <summary>
    /// Flow MỘT shop = <see cref="ThanShopAsync"/> (đọc đơn → địa chỉ → chuẩn bị hàng → in phiếu → bù phiếu
    /// thiếu) + mắt xích CUỐI là bước PHỤ <see cref="CheckDonTraHangAsync"/>.
    /// <para>
    /// <b>Vì sao bước phụ nằm ở ĐÂY chứ không ở cuối thân:</b> thân có 3 nhánh <c>return</c> sớm (captcha khi
    /// đọc đơn, captcha khi đặt địa chỉ, KHÔNG đặt được địa chỉ lấy hàng). Đặt ở cuối thân thì shop nào dính lỗi
    /// địa chỉ — lỗi thường trực, có hẳn banner riêng — <b>không bao giờ</b> được check trả hàng. Trang trả hàng
    /// chẳng liên quan gì tới địa chỉ lấy hàng, không có lý do gì bỏ theo.
    /// </para>
    /// <para>
    /// Ngoại lệ NÉM ra từ thân (cầu nối chết / hết giờ / hủy) thì KHÔNG chạy bước phụ: lúc đó gửi thêm lệnh chỉ
    /// là ngồi chờ hết hạn. Captcha thì <see cref="CheckDonTraHangAsync"/> tự bỏ (trang đang là <c>/verify</c>).
    /// </para>
    /// </summary>
    public async Task<(int Orders, int Slips)> RunShopOrdersAsync(string shopId, string shopLogin, int toShip, CancellationToken ct)
    {
        // Shop MỚI bắt đầu ⇒ chưa gửi lệnh chuẩn bị hàng nào. Reset ở đây để MỌI caller (vòng chính, hàng đợi
        // thử lại, đường "Chạy thử") đều sạch cờ, không ai phải nhớ tự dọn — xem xmldoc của DaGuiChuanBiHang.
        DaGuiChuanBiHang = false;
        _thanShopChayTron = false;
        ThoiGianGheSpCuoi = TimeSpan.Zero;

        var kq = await ThanShopAsync(shopId, shopLogin, toShip, ct).ConfigureAwait(false);

        // Bọc kín: lỗi/timeout/captcha ở bước phụ KHÔNG được phá phần chuẩn bị hàng + in phiếu đã xong ở trên,
        // cũng KHÔNG được dừng vòng shop. Chạy cả khi toShip = 0 (yêu cầu trả hàng không liên quan đơn chờ lấy hàng).
        if (_returnCountLast is not null && _saveReturnCount is not null && _saveReturnCodes is not null
            && !string.IsNullOrWhiteSpace(shopLogin))
        {
            var captchaTruocBuoc = _ch.CaptchaSeen;
            try
            {
                await CheckDonTraHangAsync(shopLogin, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                L("Check đơn trả hàng lỗi: " + ex.ToString() + " — bỏ qua bước này, phần đã xong không bị ảnh hưởng.");
            }
            finally
            {
                // Captcha ở bước PHỤ này KHÔNG được dừng cả vòng (phần chính của shop đã xong xuôi) → trả cờ về
                // đúng như trước bước. Captcha THẬT vẫn lộ ngay ở shop kế: openShopDetail rơi /verify → dừng vòng
                // đúng chỗ, không mất mát gì.
                _ch.CaptchaSeen = captchaTruocBuoc;
            }
        }

        // Bước phụ: Đọc số lượng sản phẩm hiện có và hạn mức sản phẩm của shop
        if (!string.IsNullOrWhiteSpace(shopLogin))
        {
            var captchaTruocBuocSp = _ch.CaptchaSeen;
            try
            {
                await LaySoLuongVaGioiHanSpAsync(shopLogin, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                L("Đọc số sp shop lỗi: " + ex.ToString() + " — bỏ qua bước này, phần đã xong không bị ảnh hưởng.");
            }
            finally
            {
                _ch.CaptchaSeen = captchaTruocBuocSp;
            }
        }

        // Bước phụ: QUYẾT ĐỊNH lượt ghé này có việc xoá SP không (yêu cầu đã gõ xác nhận số lượng ở Product Man còn phần chưa xoá, hoặc cần xác nhận lại) — CHƯA đụng Shopee. Có việc xoá ⇒ đồng bộ SP NHƯỜNG lượt:
        // mỗi lượt ghé chỉ một loại tải nặng lên Shopee (đọc dần giữ nguyên con trỏ, lượt sau đọc tiếp). Không bao giờ ném (trừ huỷ của người dùng).
        var viecXoa = await TimViecXoaSpAsync(shopLogin, ct).ConfigureAwait(false);

        // Bước PHỤ: một LƯỢT GHÉ đọc dần danh sách SP của shop đang mở (vài trang) rồi đẩy Hub. Đứng SAU trả hàng và TRƯỚC khi phiên gọi DongTabShopAsync.
        // Không bao giờ ném (trừ huỷ của người dùng) và không bao giờ đổi `kq` / tín hiệu captcha / địa chỉ — xem DongBoSanPhamAsync.
        if (viecXoa is null) { await DongBoSanPhamAsync(shopLogin, ct).ConfigureAwait(false); }
        else if (_duocDongBoSp is not null && _ketThucGheSp is not null) { L("Đồng bộ SP: nhường lượt cho xoá SP."); }

        // Bước phụ SAU CÙNG: xoá SP đang bán theo yêu cầu (mỗi lượt ghé một phần, quota) / xác nhận lại yêu cầu chưa kết luận. Cùng luật an toàn: không ném (trừ huỷ), không đổi `kq` / cờ captcha.
        if (viecXoa is not null) { await XoaSpTheoYeuCauAsync(shopLogin, viecXoa, ct).ConfigureAwait(false); }

        return kq;
    }

    /// <summary>
    /// <b>Bước "Đồng bộ SP" ĐỌC DẦN của MỘT shop (một LƯỢT GHÉ)</b> — cuối flow shop, trước khi phiên đóng tab. Extension CHỈ GET, không điều hướng/bấm; App quyết định, xác minh, đẩy Hub.
    /// <para><b>Một lượt ghé:</b> App cho phép (<c>duocDongBoSp</c> → K việc tối đa) → <c>readSyncShop</c> (shop_info ĐẦU) + App xác minh (<c>xacMinhShopSp</c>) → tối đa K việc, mỗi việc là MỘT
    /// <c>readProductPage</c> hoặc MỘT <c>checkProduct</c>, <b>nghỉ ngẫu nhiên 15–25 giây TRƯỚC mỗi việc</b> (kể cả việc đầu) → <c>readSyncShop</c> LẦN NỮA (shop_info CUỐI) → App xác minh lại, đẩy Hub MỘT phần
    /// tạm, commit tiến độ (<c>ketThucGheSp</c>). 429 / chặn / đăng nhập ở bất kỳ việc nào ⇒ App trả <see cref="HuongSauViec.DungKhongGhiThem"/>: KHÔNG gửi thêm request nào (kể cả shop_info cuối).</para>
    /// <para><b>Ngân sách thời gian</b> (<see cref="NganSachGheSp"/>): không gửi việc nào mà <c>đã dùng + nghỉ sắp bốc + dự kiến</c> vượt ngân sách; hạn cứng <see cref="DocDanSp.HanCungLuotGhe"/> (4 phút) cho cả lượt ghé.
    /// Thời gian đã dùng (<see cref="ThoiGianGheSpCuoi"/>) được phiên TRỪ vào quãng nghỉ giữa hai shop (sàn 30 giây); lượt ghé dài hơn quãng đã bốc thì vòng check đơn dài thêm đúng phần vượt (D10).</para>
    /// <para><b>RÀNG BUỘC:</b> bước này là việc PHỤ — đường xử đơn là chính. Mọi lỗi (cầu nối, hết giờ, Hub treo, App ném) bị NUỐT + ghi log; shop vẫn "xong", không vào hàng đợi thử lại,
    /// <see cref="OrdersBridgeRunResult"/> không đổi. Ngoại lệ DUY NHẤT được thoát ra là <see cref="OperationCanceledException"/> của <paramref name="ct"/> (người dùng bấm Dừng).
    /// <see cref="OrdersBridgeChannel.CaptchaSeen"/> được TRẢ VỀ như trước bước (cùng khuôn khối trả hàng): captcha ở bước phụ này không được dừng cả vòng.</para>
    /// <para><b>Lọc gói lạc lượt:</b> MỖI VIỆC một <c>token</c> ngẫu nhiên (xem <see cref="OrdersBridgeChannel.ArmProductPage"/>); hết lượt ghé gọi <see cref="OrdersBridgeChannel.DongProductSync"/>
    /// nên gói muộn của shop này không lọt sang chặng của shop kế.</para>
    /// <para><b>Sổ lượt:</b> sau khi App trả kế hoạch (lượt ghé đã MỞ), lượt PHẢI được đóng: hoặc App đóng nó qua <c>xacMinhShopSp</c> (từ chối) / <c>ketThucGheSp</c>, hoặc runner gọi <c>huyDongBoSp</c> ở
    /// <c>finally</c> (Dừng giữa chừng, callback quá hạn / ném, lỗi lạ) — để App đóng lượt (HOÀN nếu người dùng huỷ, LỖI SHOP nếu runner bỏ callback) + hạ cờ UI.</para>
    /// </summary>
    private async Task DongBoSanPhamAsync(string shopLogin, CancellationToken ct)
    {
        var duoc = _duocDongBoSp;
        var ketThuc = _ketThucGheSp;
        if (duoc is null || ketThuc is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        if (_ch.CaptchaSeen)
        {
            return;
        }

        if (!_thanShopChayTron)
        {
            L("Đồng bộ SP: bỏ qua — thân flow shop chưa chạy trọn (captcha / lỗi địa chỉ).");
            return;
        }

        var t0 = DongHoGhe();
        var captchaTruocBuoc = _ch.CaptchaSeen;
        var luotMo = false;           // App đã trả kế hoạch mà lượt CHƯA được đóng
        Task<KeHoachGheSp?>? taskHoi = null;   // U1: task `duoc` — giữ lại để, nếu runner bỏ bước hỏi mà task xong muộn với một kế hoạch, vẫn có người đóng lượt đó
        var hoiNhanDuoc = false;
        string? tokenCuoi = null;     // token của việc gần nhất đang bay (để gửi huỷ best-effort)
        try
        {
            var nganSach = NganSachGheSp;
            var hoi = await ChayCoHanAsync(c => { taskHoi = duoc(shopLogin, nganSach, c); return taskHoi; }, HanChoHoiApp, ct, "hỏi lịch đồng bộ SP").ConfigureAwait(false);
            hoiNhanDuoc = hoi.Xong;
            if (!hoi.Xong || hoi.KetQua is not { } keHoach)
            {
                return; // App nói không (chưa tick / chưa tới hạn / bị chặn / vòng đã tắt / Hub chưa nối…) hoặc hỏi lỗi ⇒ phía an toàn: không đọc Shopee
            }

            luotMo = true;
            // HẠN CỨNG của cả lượt ghé: quá thì mọi chặng đang chờ bị cắt, dữ liệu của lượt ghé bị bỏ.
            using var hanGhe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hanGhe.CancelAfter(HanCungGheSp);
            KetQuaDocShop? shopCuoi = null;
            KetQuaDocShop? loiShopDau = null;
            var hetGio = false;
            try
            {
                if (keHoach.CanDocShopee)
                {
                    // ── shop_info ĐẦU: xác minh shop trước khi đụng trang nào ──
                    if (_xacMinhShopSp is not { } xacMinh)
                    {
                        L("Đồng bộ SP: thiếu callback xác minh shop — KHÔNG đọc SP (phía an toàn).");
                    }
                    else
                    {
                        var kqShop = await DocShopInfoAsync(hanGhe.Token, t => tokenCuoi = t).ConfigureAwait(false);
                        if (!kqShop.Ok)
                        {
                            // Không đọc được shop_info đầu ⇒ KHÔNG đọc trang nào; App đóng lượt đúng loại lỗi (429 / đăng nhập / captcha…) qua kết thúc.
                            loiShopDau = kqShop;
                        }
                        else
                        {
                            var xm = await ChayCoHanAsync(c => xacMinh(shopLogin, kqShop.ShopId, kqShop.ShopName, c), HanChoHoiApp, ct, "xác minh shop").ConfigureAwait(false);
                            if (!xm.Xong)
                            {
                                return; // luotMo còn mở ⇒ finally gọi huỷ với cờ: người dùng huỷ ⇒ App hoàn lần thử; xác minh QUÁ HẠN / lỗi lạ ⇒ App đóng bằng lỗi shop (tính lần thử)
                            }

                            if (!xm.KetQua)
                            {
                                luotMo = false; // App từ chối ⇒ ĐÃ tự đóng lượt (ghi lỗi của shop)
                                L("Đồng bộ SP: shop bị TỪ CHỐI ở bước xác minh — không đọc trang nào.");
                                return;
                            }

                            var (daGui, huong) = await ChayCacViecAsync(shopLogin, t0, nganSach, hanGhe.Token, ct, t => tokenCuoi = t).ConfigureAwait(false);
                            // shop_info CUỐI: chỉ khi đã gửi ít nhất một việc và App không bảo dừng hẳn.
                            if (daGui && huong != HuongSauViec.DungKhongGhiThem)
                            {
                                shopCuoi = await DocShopInfoAsync(hanGhe.Token, t => tokenCuoi = t).ConfigureAwait(false);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && hanGhe.IsCancellationRequested)
            {
                hetGio = true;
                L($"Đồng bộ SP: lượt ghé quá hạn cứng {HanCungGheSp.TotalMinutes:0.##} phút — dừng, bỏ dữ liệu của lượt ghé.");
                if (tokenCuoi is not null) { await HuyDongBoSpBestEffortAsync(tokenCuoi).ConfigureAwait(false); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Hết giờ chặng / cầu nối rớt / extension báo error (gói `error` fault chặng đang chờ): KHÔNG làm hỏng shop.
                L((ex is TimeoutException ? "Đồng bộ SP: hết giờ chờ extension — " : "Đồng bộ SP lỗi: ") + ex.Message + " — bỏ qua bước này, shop vẫn xong.");
                if (tokenCuoi is not null) { await HuyDongBoSpBestEffortAsync(tokenCuoi).ConfigureAwait(false); }
                shopCuoi = null;
                hetGio = true;
            }

            var daDung = DongHoGhe() - t0;
            var hanLuu = TimeSpan.FromTicks(Math.Min(HanChoGoiApp.Ticks, Math.Max(TimeSpan.FromSeconds(30).Ticks, (HanCungGheSp - daDung).Ticks)));
            var luuXong = await ChayCoHanAsync(async c => { await ketThuc(shopLogin, new KetQuaCuoiGhe(shopCuoi, hetGio, loiShopDau), c).ConfigureAwait(false); return true; },
                hanLuu, ct, "kết thúc lượt ghé (đẩy Hub / ghi DB)").ConfigureAwait(false);
            if (luuXong.Xong)
            {
                luotMo = false; // callback chạy hết (kể cả khi nó tự ghi lỗi) ⇒ App đã đóng lượt
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (tokenCuoi is not null)
            {
                await HuyDongBoSpBestEffortAsync(tokenCuoi).ConfigureAwait(false);
            }

            throw;
        }
        catch (Exception ex)
        {
            L("Đồng bộ SP lỗi: " + ex + " — bỏ qua bước này, phần đã xong không bị ảnh hưởng.");
            if (tokenCuoi is not null)
            {
                await HuyDongBoSpBestEffortAsync(tokenCuoi).ConfigureAwait(false);
            }
        }
        finally
        {
            ThoiGianGheSpCuoi = DongHoGhe() - t0;
            _ch.DongProductSync();
            // Captcha ở bước phụ này KHÔNG được dừng cả vòng (phần chính của shop đã xong) — trả cờ về đúng như trước bước,
            // cùng khuôn khối check trả hàng. Captcha THẬT vẫn lộ ngay ở shop kế (openShopDetail rơi /verify).
            _ch.CaptchaSeen = captchaTruocBuoc;
            if (luotMo)
            {
                // Vòng sửa 2, T3: HOÀN chỉ khi người dùng / khung ngoài thật sự huỷ (ct đã huỷ). Runner bỏ callback vì quá hạn / lỗi lạ thì App đóng bằng lỗi shop.
                await GoiHuyAppAsync(shopLogin, ct.IsCancellationRequested).ConfigureAwait(false);
            }
            else if (taskHoi is not null && !hoiNhanDuoc)
            {
                // U1: runner KHÔNG nhận được kết quả bước hỏi (huỷ / quá hạn / ném) — nếu task đó xong (hoặc xong SAU) với một kế hoạch thì App đã MỞ một lượt mà không ai biết: phải có người đóng nó.
                // Cờ = ct đã huỷ TẠI LÚC runner bỏ. (Không đi cùng nhánh `luotMo` ở trên: luotMo chỉ bật khi runner ĐÃ nhận kế hoạch.)
                await HuyLuotMoMuonAsync(taskHoi, shopLogin, ct.IsCancellationRequested).ConfigureAwait(false);
            }
        }
    }

    /// <summary>shop_info (lệnh <c>readSyncShop</c>) — MỘT request, không nghỉ trước (nhịp 15–25 giây chỉ áp cho "việc"). Không ném (trừ huỷ / hạn cứng): hết giờ / lỗi cầu nối thành kết quả lỗi.</summary>
    private async Task<KetQuaDocShop> DocShopInfoAsync(CancellationToken ct, Action<string> datToken)
    {
        var token = Guid.NewGuid().ToString("N");
        datToken(token);
        var tcs = _ch.ArmProductShop(token);
        await _ch.SendAsync(new { action = "readSyncShop", token }).ConfigureAwait(false);
        string? json;
        try
        {
            json = await _ch.AwaitAsync(tcs, HanChoDocShop, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            return new KetQuaDocShop(false, DongBoSanPham.LoiQuaGio, ex.Message, 0, null);
        }
        catch (InvalidOperationException ex)
        {
            return new KetQuaDocShop(false, DongBoSanPham.LoiKhac, ex.Message, 0, null);
        }

        return json is null && _ch.CaptchaSeen
            ? new KetQuaDocShop(false, DongBoSanPham.LoiCaptcha, "trang xác minh/captcha hiện ra giữa lúc đọc shop_info", 0, null)
            : DongBoSanPham.PhanTichShop(json);
    }

    /// <summary>
    /// VÒNG VIỆC của lượt ghé: hỏi App việc kế tiếp → bốc khoảng nghỉ 15–25 giây → kiểm ngân sách → nghỉ → gửi MỘT lệnh → chờ → đưa kết quả cho App → tiếp tục theo hướng App nói.
    /// Trả (đã gửi ít nhất một việc, hướng cuối). Hết ngân sách / hết hạn cứng ⇒ dừng TRƯỚC khi gửi (việc đó vẫn còn nguyên ở App cho lượt ghé sau).
    /// </summary>
    private async Task<(bool DaGui, HuongSauViec Huong)> ChayCacViecAsync(
        string shopLogin, DateTime t0, TimeSpan nganSach, CancellationToken hanGhe, CancellationToken ct, Action<string> datToken)
    {
        var daGui = false;
        var huong = HuongSauViec.TiepTuc;
        if (_viecKeTiepSp is not { } viecKe || _nhanKetQuaViecSp is not { } nhan)
        {
            return (false, HuongSauViec.DungVaChot);
        }

        while (true)
        {
            hanGhe.ThrowIfCancellationRequested();
            var hoiViec = await ChayCoHanAsync(c => viecKe(shopLogin, c), HanChoHoiApp, ct, "hỏi việc kế tiếp").ConfigureAwait(false);
            if (!hoiViec.Xong)
            {
                return (daGui, HuongSauViec.DungKhongGhiThem);   // App không trả lời việc kế ⇒ không biết trạng thái ⇒ dừng hẳn, không chạm Shopee thêm
            }

            if (hoiViec.KetQua is not { } viec)
            {
                return (daGui, huong);   // hết việc / đủ K
            }

            var nghi = TimeSpan.FromMilliseconds(RngGhe.Next((int)DocDanSp.NghiViecToiThieu.TotalMilliseconds, (int)DocDanSp.NghiViecToiDa.TotalMilliseconds + 1));
            var daDung = DongHoGhe() - t0;
            if (daDung >= HanCungGheSp || !DocDanSp.DuNganSachChoViec(daDung, nghi, nganSach))
            {
                L($"Đồng bộ SP: hết ngân sách thời gian của lượt ghé (đã dùng {daDung.TotalSeconds:0}s + nghỉ {nghi.TotalSeconds:0}s + dự kiến {DocDanSp.UocLuongMotViec.TotalSeconds:0}s > {nganSach.TotalSeconds:0}s) — dừng ở đây, việc kế để lượt ghé sau.");
                return (daGui, huong);
            }

            await NghiGiuaViecSp(nghi, hanGhe).ConfigureAwait(false);
            var kq = await GuiMotViecAsync(viec, hanGhe, datToken).ConfigureAwait(false);
            daGui = true;
            var nhanXong = await ChayCoHanAsync(c => nhan(shopLogin, kq, c), HanChoHoiApp, ct, "nhận kết quả việc").ConfigureAwait(false);
            if (!nhanXong.Xong)
            {
                return (daGui, HuongSauViec.DungKhongGhiThem);
            }

            huong = nhanXong.KetQua;
            if (huong != HuongSauViec.TiepTuc)
            {
                return (daGui, huong);
            }
        }
    }

    /// <summary>Gửi MỘT việc (trang / kiểm) xuống extension và chờ gói kết quả đúng token. Lỗi chặng (hết giờ / cầu nối rớt / extension báo error) thành kết quả LỖI (không ném); huỷ / hạn cứng thì ném.</summary>
    private async Task<KetQuaViecSp> GuiMotViecAsync(ViecGheSp viec, CancellationToken ct, Action<string> datToken)
    {
        var token = Guid.NewGuid().ToString("N");
        datToken(token);
        try
        {
            if (viec is ViecTrangSp p)
            {
                var tcs = _ch.ArmProductPage(token);
                await _ch.SendAsync(new
                {
                    action = "readProductPage",
                    token,
                    list = p.List,
                    cursor = p.List == "live" ? p.Cursor : null,
                    page = p.List == "draft" ? p.Page : (int?)null,
                    size = p.Size > 0 ? p.Size : (int?)null,
                }).ConfigureAwait(false);
                var json = await _ch.AwaitAsync(tcs, HanChoDocTrang, ct).ConfigureAwait(false);
                var kq = json is null && _ch.CaptchaSeen
                    ? DongBoSanPham.LoiTrang(DongBoSanPham.LoiCaptcha, "trang xác minh/captcha hiện ra giữa lúc đọc trang SP")
                    : DongBoSanPham.PhanTichTrang(json);
                return new KetQuaViecSp(viec, kq, null);
            }

            var k = (ViecKiemSp)viec;
            var tcsK = _ch.ArmProductCheck(token);
            await _ch.SendAsync(new { action = "checkProduct", token, itemId = k.ItemId, isDraft = k.IsDraft }).ConfigureAwait(false);
            var jsonK = await _ch.AwaitAsync(tcsK, HanChoKiemSp, ct).ConfigureAwait(false);
            var kqK = jsonK is null && _ch.CaptchaSeen
                ? DongBoSanPham.LoiKiem(DongBoSanPham.LoiCaptcha, "trang xác minh/captcha hiện ra giữa lúc kiểm SP")
                : DongBoSanPham.PhanTichKiem(jsonK);
            return new KetQuaViecSp(viec, null, kqK);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var hetGio = ex is TimeoutException;
            L((hetGio ? "Đồng bộ SP: hết giờ chờ extension — " : "Đồng bộ SP lỗi: ") + ex.Message);
            await HuyDongBoSpBestEffortAsync(token).ConfigureAwait(false);
            var loai = hetGio ? DongBoSanPham.LoiQuaGio : DongBoSanPham.LoiKhac;
            // Lỗi chặng của MỘT việc kiểm không phải bằng chứng "SP không còn": thành lỗi (App xử như lỗi của lượt ghé), không bao giờ thành ton=false.
            return viec is ViecTrangSp
                ? new KetQuaViecSp(viec, DongBoSanPham.LoiTrang(loai, ex.Message), null)
                : new KetQuaViecSp(viec, null, DongBoSanPham.LoiKiem(loai, ex.Message));
        }
    }

    /// <summary>
    /// Báo App lượt đồng bộ SP của <paramref name="shopLogin"/> BỊ BỎ: <paramref name="nguoiDungHuy"/> = người dùng Dừng ⇒ App hoàn lần thử; ngược lại (callback quá hạn / lỗi lạ)
    /// App đóng bằng lỗi shop. Hạ cờ UI cả hai. Cố ý KHÔNG nhận <c>ct</c> — người dùng vừa bấm Dừng thì <c>ct</c> đã huỷ mà việc dọn vẫn phải chạy. Hạn <see cref="HanHuyApp"/>, không ném.
    /// </summary>
    private async Task GoiHuyAppAsync(string shopLogin, bool nguoiDungHuy)
    {
        var huy = _huyDongBoSp;
        if (huy is null)
        {
            return;
        }

        await ChayCoHanAsync(async _ => { await huy(shopLogin, nguoiDungHuy).ConfigureAwait(false); return true; },
            HanHuyApp, CancellationToken.None, "báo huỷ lượt đồng bộ SP").ConfigureAwait(false);
    }

    /// <summary>
    /// U1 — lưới cho lượt "mở muộn": runner đã bỏ bước hỏi (<paramref name="taskHoi"/> chưa xong / bị huỷ / quá hạn), nhưng App vẫn có thể trả <c>true</c> (và đã tính một lần thử, mở lượt) SAU đó.
    /// Task đã xong sẵn ⇒ gọi huỷ NGAY và chờ (đang ở <c>finally</c>); chưa xong ⇒ gắn continuation, KHÔNG chờ, không để exception rơi. Task trả <c>false</c> / ném ⇒ không gọi gì.
    /// </summary>
    internal async Task HuyLuotMoMuonAsync(Task<KeHoachGheSp?> taskHoi, string shopLogin, bool nguoiDungHuy)
    {
        if (taskHoi.IsCompleted)
        {
            if (taskHoi.IsCompletedSuccessfully && taskHoi.Result is not null)
            {
                L($"Đồng bộ SP: bước hỏi của shop \"{shopLogin}\" đã mở lượt dù runner bỏ — báo huỷ lượt đó.");
                await GoiHuyAppAsync(shopLogin, nguoiDungHuy).ConfigureAwait(false);
            }
            else
            {
                _ = taskHoi.Exception;   // quan sát exception (nếu có)
            }

            return;
        }

        _ = taskHoi.ContinueWith(async t =>
        {
            try
            {
                if (t.IsCompletedSuccessfully && t.Result is not null)
                {
                    L($"Đồng bộ SP: bước hỏi của shop \"{shopLogin}\" xong MUỘN và đã mở lượt sau khi runner bỏ — báo huỷ lượt đó.");
                    await GoiHuyAppAsync(shopLogin, nguoiDungHuy).ConfigureAwait(false);
                }
                else
                {
                    _ = t.Exception;
                }
            }
            catch (Exception ex)
            {
                try { L("Đồng bộ SP: báo huỷ lượt mở muộn lỗi — " + ex.Message); } catch { /* log cũng hỏng — thôi */ }
            }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Gửi <c>cancelSyncProducts</c> cho extension (huỷ request đang chạy, pha nào cũng được). BEST-EFFORT: <c>choNoiLai = 0</c> để cầu nối đã chết không
    /// kéo thêm 90s chờ nối lại; không ném.</summary>
    private async Task HuyDongBoSpBestEffortAsync(string token)
    {
        try
        {
            await _ch.SendAsync(new { action = "cancelSyncProducts", token }, TimeSpan.Zero).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            L("Đồng bộ SP: không gửi được lệnh huỷ cho extension (" + ex.Message + ") — bỏ qua.");
        }
    }

    /// <summary>
    /// Chạy <paramref name="viec"/> với hạn <paramref name="han"/>. Trả <c>(Xong, KetQua)</c>: <c>Xong = false</c> khi hết hạn / việc ném (ghi log) —
    /// người gọi coi đó là "không". Người dùng Dừng (<paramref name="ct"/>) thì NÉM <see cref="OperationCanceledException"/>.
    /// Có LƯỚI DỰ PHÒNG: việc bỏ qua token huỷ mà treo thì vẫn bị bỏ đi sau <paramref name="han"/> + 5s (task treo được "quan sát" để không sinh
    /// unobserved exception).
    /// </summary>
    private async Task<(bool Xong, T? KetQua)> ChayCoHanAsync<T>(
        Func<CancellationToken, Task<T>> viec, TimeSpan han, CancellationToken ct, string ten)
    {
        using var het = CancellationTokenSource.CreateLinkedTokenSource(ct);
        het.CancelAfter(han);
        Task<T> tacVu;
        try { tacVu = viec(het.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { L($"Đồng bộ SP: {ten} — quá {han.TotalSeconds:0}s, bỏ."); return (false, default); }
        catch (Exception ex) { L($"Đồng bộ SP: {ten} lỗi — {ex.Message}"); return (false, default); }

        using var dongHo = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lanDuPhong = Task.Delay(han + TimeSpan.FromSeconds(5), dongHo.Token);
        var xong = await Task.WhenAny(tacVu, lanDuPhong).ConfigureAwait(false);
        dongHo.Cancel(); // việc đã xong (hoặc đã bỏ) — thôi đếm giờ dự phòng
        if (xong != tacVu)
        {
            ct.ThrowIfCancellationRequested();
            _ = tacVu.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            L($"Đồng bộ SP: {ten} — không phản hồi trong {han.TotalSeconds:0}s, bỏ.");
            return (false, default);
        }

        try
        {
            return (true, await tacVu.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            L($"Đồng bộ SP: {ten} — quá {han.TotalSeconds:0}s, bỏ.");
            return (false, default);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            L($"Đồng bộ SP: {ten} lỗi — {ex.Message}");
            return (false, default);
        }
    }

    /// <summary>THÂN flow shop — mọi thứ TRỪ bước phụ check trả hàng (xem <see cref="RunShopOrdersAsync"/>).
    /// Có 3 nhánh <c>return</c> sớm; đó chính là lý do bước phụ không được đặt ở cuối hàm này.</summary>
    private async Task<(int Orders, int Slips)> ThanShopAsync(string shopId, string shopLogin, int toShip, CancellationToken ct)
    {
        // Phần A — đọc đơn tab "Tất cả" (test được ngay, kể cả shop 0 đơn chờ).
        var ordersTcs = _ch.ArmOrders();
        await _ch.SendAsync(new { action = "syncOrders" }).ConfigureAwait(false);
        var ordersJson = await _ch.AwaitAsync(ordersTcs, OrdersBridgeChannel.ChoChang.Orders, ct).ConfigureAwait(false);
        if (_ch.CaptchaSeen)
        {
            L("PHÁT HIỆN captcha khi đọc đơn.");
            return (0, 0);
        }
        var orders = ShopeeLoginService.ParseOrdersJson(ordersJson);
        L($"Đọc được {orders.Count} đơn (Tất cả).");

        // Lấy "Số tiền cuối cùng" (cột Ước tính) cho đơn ĐANG chuẩn bị CHƯA có final: mở CHI TIẾT từng đơn (extension) →
        // đọc [type='FinalAmount'] .amount + DANH SÁCH SẢN PHẨM (SKU/phân loại thật) trong CÙNG lần mở đó →
        // MERGE vào DTO TRƯỚC callback persist (một lần upsert). finalDoneSns = tập
        // order_sn ĐÃ có final trong DB (App rót) → bỏ, không mở lại mỗi chu kỳ. Best-effort: lỗi/timeout/captcha → vẫn lưu phần đã có.
        var done = _finalDoneSns?.Invoke() ?? EmptyFinalSet;
        // Nhóm CHÍNH (đang chuẩn bị) + nhóm BÙ (đã rời trạng thái mà vẫn thiếu ước tính, ≤7 ngày, trần 5 đơn) —
        // xem UocTinhDon.ChonDonLayUocTinh. BÙ xếp SAU chính: extension cắt trần 30 đơn/lượt từ cuối nên phần bị cắt là bù.
        var (chinhFinal, buFinal) = UocTinhDon.ChonDonLayUocTinh(orders, done, DateTime.Now);
        var needFinal = chinhFinal.Concat(buFinal).ToList();
        if (needFinal.Count > 0)
        {
            try
            {
                var finalsTcs = _ch.ArmFinals();
                await _ch.SendAsync(new
                {
                    action = "syncOrderFinals",
                    orders = needFinal.Select(o => new { orderSn = o.OrderSn, shopeeOrderId = o.ShopeeOrderId }),
                }).ConfigureAwait(false);
                // Đủ thời gian mở tuần tự nhiều tab chi tiết (20s/đơn), trần cứng 300s.
                var timeout = OrdersBridgeChannel.ChoChang.Finals(needFinal.Count);
                var finalsJson = await _ch.AwaitAsync(finalsTcs, timeout, ct).ConfigureAwait(false);
                if (_ch.CaptchaSeen)
                {
                    L("PHÁT HIỆN captcha khi mở chi tiết lấy Số tiền cuối cùng — bỏ bước final (vẫn lưu phần đã có).");
                }
                else
                {
                    UocTinhDon.MergeFinalAmounts(orders, finalsJson, L);
                    // Đếm SAU khi merge: cả hai nhóm đều được chọn với FinalAmount là null nên khác null = vừa lấy được.
                    if (chinhFinal.Count > 0)
                    {
                        L($"Lấy Số tiền cuối cùng: {chinhFinal.Count(o => o.FinalAmount is not null)}/{chinhFinal.Count} đơn.");
                    }
                    if (buFinal.Count > 0)
                    {
                        L($"Lấy bù Số tiền cuối cùng (đơn đã rời trạng thái chuẩn bị): {buFinal.Count(o => o.FinalAmount is not null)}/{buFinal.Count} đơn.");
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { L("Lấy Số tiền cuối cùng lỗi: " + ex.ToString() + " — vẫn lưu phần đã có."); }
        }

        // GĐ4: App lưu DB/GSheet/hub cho shop này (callback do App rót; null ở đường "Chạy thử" → chỉ đọc, không lưu).
        if (_syncCallback is not null)
        {
            try { await _syncCallback(shopId, shopLogin, orders, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { L("Lưu đơn (DB/GSheet/hub) lỗi: " + ex.ToString()); }
        }

        // Phần B — chỉ khi có đơn Chờ Lấy Hàng VÀ có thư mục lưu phiếu; shop KHÔNG xử đơn được mà đang treo banner
        // lỗi địa chỉ thì vẫn chạy riêng bước địa chỉ để banner có đường tự hết (xem QuyetDinhBuocDiaChi).
        var slips = 0;
        var buocDiaChi = QuyetDinhBuocDiaChi(toShip, !string.IsNullOrWhiteSpace(_invoiceDir), DangCoCanhBaoDiaChi(shopLogin));
        if (buocDiaChi == BuocDiaChi.DatRoiXuDon)
        {
            L($"Có {toShip} đơn Chờ Lấy Hàng — đặt địa chỉ lấy hàng ({_province}) rồi xử từng đơn...");
            var quyetDinh = await DatDiaChiAsync(ct).ConfigureAwait(false);
            if (quyetDinh == SauDatDiaChi.DungViCaptcha)
            {
                L("PHÁT HIỆN captcha khi đặt địa chỉ lấy hàng.");
                return (orders.Count, 0);
            }
            if (quyetDinh == SauDatDiaChi.DungViDiaChi)
            {
                // KHÔNG chạy prepareNextOrder: in phiếu lúc này = phiếu sai địa chỉ lấy hàng, shipper tới sai chỗ
                // và không ai biết. Thà không giao đơn còn hơn giao sai địa chỉ (người dùng đã chốt 28/07).
                // KHÔNG revert (setPickupAddressToOther): các lối ok=false của extension hoặc CHƯA bấm "Lưu"
                // (địa chỉ còn NGUYÊN, không có gì để trả về), hoặc — riêng nhánh xác-minh-tag của T1 (11/08) —
                // ĐÃ bấm Lưu (cả hai lượt) mà tag không hiện: lúc đó địa chỉ CÓ THỂ đã là tỉnh gửi, nhưng vì
                // không in phiếu nên không có hàng nào đi từ đó trong vòng này, và vòng sau bước địa chỉ chạy
                // lại từ đầu (idempotent); chạy revert ngay chỉ là một lượt GHI nữa vào đúng màn hình đang hỏng.
                // Nhãn shop có thể RỖNG (picker không đọc được tên) — vẫn phải là chuỗi KHÁC null, kẻo tín hiệu
                // lỗi địa chỉ (null = không lỗi) mất theo cái nhãn.
                PickupFailedShop = string.IsNullOrWhiteSpace(shopLogin) ? "(không rõ shop)" : shopLogin;
                L($"⛔ Không đặt được địa chỉ lấy hàng ({_province}) — BỎ QUA shop này, sang shop kế (nếu còn), KHÔNG in phiếu (tránh phiếu sai địa chỉ).");
                return (orders.Count, 0);
            }

            // Lọt qua cả hai nhánh dừng ⇒ bước đặt địa chỉ ĐÃ CHẠY và trả ok. Đây là tín hiệu duy nhất chứng
            // minh shop này KHÔNG còn lỗi địa chỉ — vòng ngoài đọc để tự gỡ banner cũ. Nhãn shop có thể RỖNG
            // (picker không đọc được tên) → vẫn phải là chuỗi KHÁC null, y như PickupFailedShop.
            PickupOkShop = string.IsNullOrWhiteSpace(shopLogin) ? "(không rõ shop)" : shopLogin;

            // Lặp Chuẩn bị hàng tới khi hết đơn / chạm chốt chặn / captcha. Mã vận đơn bắt NGAY tại modal
            // "Thông Tin Chi Tiết" (extension đọc trước khi in phiếu) → gom theo mã đơn để cập nhật DB same-cycle.
            _ch.PrepareBlockedSeen = false; // cờ theo TỪNG lượt shop — không để shop sau đọc nhầm cờ của shop trước
            var capturedTracking = new Dictionary<string, string>(StringComparer.Ordinal);
            var guard = 0;
            while (guard++ < TranDonMoiLuotShop)
            {
                ct.ThrowIfCancellationRequested();
                var prepareTcs = _ch.ArmPrepare();
                // BẬT TRƯỚC KHI GỬI, không phải sau khi nhận: lệnh này CHUẨN BỊ HÀNG + IN PHIẾU trên đơn THẬT, nên
                // hễ nó đã rời khỏi C# là shop này VĨNH VIỄN mất quyền được chạy lại trong vòng (dù cầu nối có rớt
                // ngay sau đó và ta không bao giờ biết extension làm tới đâu). Xem DaGuiChuanBiHang.
                DaGuiChuanBiHang = true;
                await _ch.SendAsync(new { action = "prepareNextOrder" }).ConfigureAwait(false);
                // 300s: extension chờ Shopee tạo vận đơn (≤90s) TRƯỚC khi in, rồi chờ tab phiếu (≤120s) — nới hạn cho đủ.
                var prep = await _ch.AwaitAsync(prepareTcs, OrdersBridgeChannel.ChoChang.Prepare, ct).ConfigureAwait(false);
                if (_ch.CaptchaSeen)
                {
                    L("PHÁT HIỆN captcha khi xử đơn — dừng.");
                    break;
                }
                if (prep is null)
                {
                    if (_ch.PrepareBlockedSeen)
                    {
                        // KHÔNG được in "Hết đơn" ở ca này (phản biện 11/08): selector hỏng cả fleet mà nhật ký
                        // in y hệt shop khỏe thì không ai biết bước chuẩn bị hàng đã ngừng chạy.
                        L("⛔ DỪNG bước chuẩn bị hàng: extension KHÔNG đọc được mã đơn trên card có nút "
                          + "'Chuẩn bị hàng' (.order-sn đổi markup?) — KHÔNG phải hết đơn; đơn của shop này chưa "
                          + "được xử, vòng sau thử lại.");
                    }
                    else
                    {
                        L("Hết đơn cần Chuẩn bị hàng.");
                    }
                    break;
                }

                // PHÒNG LỚP HAI của T3 (extension nay đã tự chặn Ở NGUỒN — không bấm khi thiếu mã): kết quả
                // không kèm mã đơn mà vẫn đi tiếp là +1 đếm chuẩn bị cho chuỗi rỗng, phiếu ghi đè lẫn nhau vào
                // "phieu.pdf" (SanitizeFileName trả "phieu" cho chuỗi rỗng) và log "lưu phiếu OK" — toàn dấu vết
                // SAI. Extension đời cũ có thể còn gửi kiểu này. DỪNG hẳn vòng: với extension cũ, mỗi lượt lặp
                // nữa là thêm một đơn thật bị arrange mù.
                if (string.IsNullOrWhiteSpace(prep.OrderCode))
                {
                    L("⚠ Extension trả kết quả chuẩn bị hàng KHÔNG kèm mã đơn (.order-sn đổi markup?) — DỪNG bước "
                      + "chuẩn bị hàng của shop này; phiếu KHÔNG lưu (tránh ghi đè lẫn nhau), lượt không đếm.");
                    break;
                }

                // Tab "Shops": mỗi prep = 1 đơn arrange xong → App +1 đếm theo (shop, ngày) VÀ đánh dấu ĐÚNG đơn
                // (prep.OrderCode = order_sn — cùng khóa đang dùng cho capturedTracking/tên file phiếu) đã chuẩn bị
                // hàng, để hub đếm chung. Đếm theo ĐƠN (không theo phiếu) nên đặt TRƯỚC TrySaveSlip: phiếu lưu lỗi
                // vẫn tính đã chuẩn bị. Null-safe, không đổi luồng.
                _onOrderPrepared?.Invoke(shopLogin, prep.OrderCode);

                var saved = TrySaveSlip(prep.SlipBase64, prep.OrderCode, _invoiceDir!);
                if (saved) slips++;
                if (!string.IsNullOrWhiteSpace(prep.Tracking) && !string.IsNullOrWhiteSpace(prep.OrderCode))
                {
                    capturedTracking[prep.OrderCode] = prep.Tracking!;
                }
                L($"Đã chuẩn bị đơn {prep.OrderCode} — {(saved ? "lưu phiếu OK" : "CHƯA lưu được phiếu (kiểm tra tay)")}"
                  + (string.IsNullOrWhiteSpace(prep.Tracking) ? "" : $", mã vận đơn {prep.Tracking}") + ".");
            }
            L($"Xử đơn xong: {slips} phiếu đã lưu.");

            // Mã vận đơn bắt được NGAY lúc chuẩn bị hàng → cập nhật DTO + LƯU LẠI (DB tracking + GSheet "vận đơn mới" +
            // hub) SAME-CYCLE, khỏi chờ chu kỳ sync sau. Best-effort (lỗi không phá flow revert địa chỉ bên dưới).
            if (capturedTracking.Count > 0 && _syncCallback is not null)
            {
                var updated = 0;
                foreach (var o in orders)
                {
                    if (capturedTracking.TryGetValue(o.OrderSn, out var tn) && !string.IsNullOrWhiteSpace(tn))
                    {
                        o.TrackingNumber = tn;
                        updated++;
                    }
                }
                if (updated > 0)
                {
                    L($"Cập nhật {updated} mã vận đơn (lúc chuẩn bị hàng) → lưu lại + đẩy GSheet/hub.");
                    try { await _syncCallback(shopId, shopLogin, orders, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { L("Lưu lại mã vận đơn lỗi: " + ex.ToString()); }
                }
            }

            // Hết đơn → set địa chỉ lấy hàng VỀ ĐỊA CHỈ KHÁC (giữ tag "trả hàng" ở địa chỉ mặc định) — hoàn tất 1 flow shop.
            await TraDiaChiVeKhacAsync(ct).ConfigureAwait(false);
        }
        else if (buocDiaChi == BuocDiaChi.ThuLaiChoCanhBao)
        {
            // Shop đang treo banner lỗi địa chỉ mà lượt này không xử đơn được (thường là 0 đơn Chờ Lấy Hàng).
            // Vẫn chạy ĐÚNG bước địa chỉ của vòng thường — bên trong extension bước này tự dọn modal chắn trang
            // (TOS/tour) rồi thử lại một lượt, nên "fix lỗi khi modal mở ra" đi kèm sẵn, không phải viết lại.
            var nhan = string.IsNullOrWhiteSpace(shopLogin) ? "(không rõ shop)" : shopLogin;
            L($"Shop {nhan} đang treo cảnh báo lỗi địa chỉ mà lượt này không xử đơn — vẫn thử lại bước đặt địa chỉ "
              + $"({_province}) để cảnh báo có đường TỰ hết...");
            var quyetDinh = await DatDiaChiAsync(ct).ConfigureAwait(false);
            if (quyetDinh == SauDatDiaChi.DungViCaptcha)
            {
                L("PHÁT HIỆN captcha khi thử lại địa chỉ — KHÔNG kết luận được, giữ nguyên cảnh báo.");
                return (orders.Count, 0);
            }
            if (quyetDinh == SauDatDiaChi.XuDon)
            {
                PickupOkShop = nhan;
                L($"✓ Shop {nhan} ĐẶT ĐƯỢC địa chỉ lấy hàng ({_province}) — cuối vòng sẽ gỡ cảnh báo, báo Hub và gỡ ở máy khác.");
                await TraDiaChiVeKhacAsync(ct).ConfigureAwait(false);
            }
            else
            {
                // CỐ Ý không đặt PickupFailedShop: banner đã treo sẵn rồi. Đặt cờ ở đây là đếm một shop khỏe
                // thành shop hỏng, bắn lại tin Slack và đẩy Hub một lượt vô ích ở MỖI vòng. Không có đơn nào để
                // in nên cũng chẳng có gì để "bỏ qua" — im lặng giữ nguyên hiện trạng là đúng.
                L($"⛔ Thử lại: shop {nhan} VẪN không đặt được địa chỉ lấy hàng ({_province}) — giữ cảnh báo. "
                  + "Lượt này không xử đơn nên không ảnh hưởng việc in phiếu.");
            }
        }

        // ── Bước BÙ: TỰ TẢI LẠI PHIẾU THIẾU của shop này ────────────────────────────────────────────────
        // Chạy SAU cả Phần B và SAU mọi lượt _syncCallback: danh sách "thiếu phiếu" do App tính trên DB, phải là DB
        // VỪA cập nhật (mã vận đơn bắt lúc chuẩn bị hàng đã lưu ở trên) — chạy trước thì sót đúng những đơn vừa
        // arrange. Cũng chạy khi toShip = 0: đơn thiếu phiếu là DI SẢN của vòng/máy trước, không liên quan đơn chờ
        // lấy hàng của lượt này. Bọc kín như bước check trả hàng: hỏng ở đây KHÔNG được phá phần đã xong.
        try
        {
            await TaiLaiPhieuThieuAsync(shopLogin, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            L("Tự tải lại phiếu thiếu lỗi: " + ex.ToString() + " — bỏ qua bước này, phần đã xong không bị ảnh hưởng.");
        }

        // Tới đây = thân shop chạy TRỌN (không qua 3 nhánh return sớm ở trên) — điều kiện để chạy bước đồng bộ SP.
        _thanShopChayTron = true;
        return (orders.Count, slips);
    }

    /// <summary>
    /// HÀM THUẦN (test được, không cần trình duyệt) — chia danh sách đơn thiếu phiếu của MỘT shop (App đã lọc +
    /// xếp <b>MỚI NHẤT TRƯỚC</b>) thành phần LÀM NGAY (tối đa <paramref name="tran"/> đơn đầu = mới nhất) và số đơn
    /// ĐỂ LẠI vòng sau. Bỏ mã rỗng + trùng lặp (giữ lần xuất hiện đầu = bản mới nhất) trước khi cắt, kẻo trần bị
    /// một mã lặp ăn mất suất.
    /// <para><paramref name="tran"/> ≤ 0 → không tải đơn nào, cả danh sách tính là "còn lại" (không nuốt số).</para>
    /// </summary>
    internal static (IReadOnlyList<string> CanTai, int ConLai) ChiaTheoTranTaiLaiPhieu(
        IReadOnlyList<string>? ds, int tran)
    {
        if (ds is null || ds.Count == 0)
        {
            return (Array.Empty<string>(), 0);
        }

        var sach = ds
            .Where(sn => !string.IsNullOrWhiteSpace(sn))
            .Select(sn => sn.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (tran <= 0)
        {
            return (Array.Empty<string>(), sach.Count);
        }

        var canTai = sach.Take(tran).ToList();
        return (canTai, sach.Count - canTai.Count);
    }

    /// <summary>
    /// <b>Bước BÙ của flow shop — TỰ TẢI LẠI PHIẾU THIẾU.</b> Hỏi App danh sách <c>order_sn</c> của ĐÚNG shop đang
    /// mở đang có mã vận đơn nhưng thiếu file PDF hợp lệ (đã xếp mới nhất trước), cắt theo
    /// <see cref="TranTaiLaiPhieuMoiShop"/> rồi gọi <see cref="RedownloadSlipAsync"/> cho từng mã trên chính tab
    /// shop này (extension quét danh sách trên tab đang mở nên chỉ ở đây mới tải được).
    /// <list type="bullet">
    /// <item>BỎ HẲN bước khi: chưa rót callback (đường "Chạy thử"), không có thư mục lưu phiếu, nhãn shop rỗng, đã
    /// thấy captcha, hoặc <paramref name="ct"/> đã hủy.</item>
    /// <item><b>KHÔNG thử lại trong CÙNG vòng:</b> mỗi mã đúng MỘT lượt. Đơn quá cũ đã rơi khỏi danh sách "Tất cả"
    /// thì extension trả rỗng mãi mãi — thử lại chỉ đốt thời gian của shop khác.</item>
    /// <item>Hết giờ chờ extension → DỪNG cả bước (extension không phản hồi thì các đơn sau cũng vậy, mỗi lượt
    /// chờ tốn <see cref="OrdersBridgeChannel.ChoChang.Redownload"/>); lỗi lẻ khác → log rồi đi tiếp đơn kế.</item>
    /// </list>
    /// </summary>
    internal async Task TaiLaiPhieuThieuAsync(string shopLogin, CancellationToken ct)
    {
        if (_layDonThieuPhieu is null || string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(_invoiceDir))
        {
            L("Tải lại phiếu thiếu: chưa cấu hình thư mục lưu phiếu — bỏ bước này.");
            return;
        }
        if (_ch.CaptchaSeen)
        {
            L("Tải lại phiếu thiếu: đã dính captcha từ bước trước — bỏ bước này (để vòng sau).");
            return;
        }
        ct.ThrowIfCancellationRequested();

        IReadOnlyList<string>? ds;
        try
        {
            ds = await _layDonThieuPhieu(shopLogin, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            L("Tải lại phiếu thiếu: không đọc được danh sách đơn thiếu phiếu: " + ex.ToString());
            return;
        }

        var (canTai, conLai) = ChiaTheoTranTaiLaiPhieu(ds, TranTaiLaiPhieuMoiShop);
        if (canTai.Count == 0)
        {
            // conLai > 0 chỉ xảy ra khi trần ≤ 0 (không có ở production) — vẫn log để không im lặng cắt.
            if (conLai > 0)
            {
                L($"Tải lại phiếu thiếu shop {shopLogin}: 0/0 thành công (còn {conLai} đơn để vòng sau).");
            }
            return;
        }

        L($"Tải lại phiếu thiếu shop {shopLogin}: {canTai.Count} đơn trong lượt này (mới nhất trước)"
          + (conLai > 0 ? $", để lại {conLai} đơn cho vòng sau (trần {TranTaiLaiPhieuMoiShop})." : "."));

        var ok = 0;
        var thu = 0;
        foreach (var sn in canTai)
        {
            ct.ThrowIfCancellationRequested();
            if (_ch.CaptchaSeen)
            {
                L("Tải lại phiếu thiếu: gặp captcha — dừng bước này, các đơn còn lại để vòng sau.");
                break;
            }

            thu++;
            try
            {
                if (await RedownloadSlipAsync(sn, ct).ConfigureAwait(false))
                {
                    ok++;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (TimeoutException)
            {
                L($"Tải lại phiếu thiếu: quá hạn chờ extension ở đơn {sn} — dừng bước này (các đơn sau cũng sẽ chờ vô ích).");
                break;
            }
            catch (InvalidOperationException ex)
            {
                // Cầu nối chưa khởi động / extension rụng kết nối (fail-fast của SendAsync) — mọi đơn sau cũng thế.
                L("Tải lại phiếu thiếu: cầu nối/extension không sẵn sàng (" + ex.Message + ") — dừng bước này.");
                break;
            }
            catch (Exception ex)
            {
                L($"Tải lại phiếu đơn {sn} lỗi: " + ex.ToString() + " — đi tiếp đơn kế.");
            }
        }

        // "còn k đơn" = số đơn CHƯA THỬ trong lượt này (phần vượt trần + phần bị cắt vì captcha/hết giờ). Đơn đã
        // thử mà trượt thì m-n ở vế trước đã nói, và nó vẫn thiếu phiếu nên vòng sau tự gặp lại.
        L($"Tải lại phiếu thiếu shop {shopLogin}: {ok}/{thu} thành công "
          + $"(còn {canTai.Count - thu + conLai} đơn chưa thử — để vòng sau).");
    }

    /// <summary>
    /// HÀM THUẦN (test được, không cần trình duyệt) — lượt đọc trang trả hàng vừa rồi có DÙNG ĐƯỢC để chạy luật
    /// đếm + chốt mốc không.
    /// <para>
    /// <b>Vì sao <c>tabTraHang</c> = false cũng phải BỎ LƯỢT</b> (chứ không chỉ cảnh báo như bản đầu): số đọc được
    /// lúc đó là của tab "Tất cả" — gộp cả Đơn Hủy / Giao hàng không thành công — nên LỚN HƠN hẳn số thật. Ghi nó
    /// vào mốc là ĐẦU ĐỘC mốc: lượt sau chọn được tab, số thật NHỎ hơn mốc rác ⇒ rơi nhánh
    /// <see cref="LuatSoYeuCau.Giam"/> "chỉ cập nhật mốc" ⇒ mọi yêu cầu phát sinh giữa chừng bị NUỐT vĩnh viễn
    /// (không vào <c>return_codes</c>, không lên Google Sheet). Bỏ lượt thì cùng lắm chậm một vòng.
    /// </para>
    /// </summary>
    internal static LuotDocTraHang QuyetDinhLuotTraHang(KetQuaDocTraHang doc)
    {
        if (doc?.SoYeuCau is not int soMoi)
        {
            return new LuotDocTraHang(SauDocTraHang.BoLuotKhongCoSo, 0);
        }
        return new LuotDocTraHang(doc.TabTraHang ? SauDocTraHang.XuLy : SauDocTraHang.BoLuotSaiTab, soMoi);
    }

    /// <summary>
    /// <b>Bước CUỐI flow shop — check ĐƠN TRẢ HÀNG.</b> Gửi <c>readReturnRequests</c>: extension mở trang
    /// "Trả hàng/Hoàn tiền/Hủy" của shop đang mở, CHỌN TAB "Đơn Trả hàng Hoàn tiền" (không chọn được thì ô tổng là
    /// của tab "Tất cả" — gộp cả Đơn Hủy / Đơn Giao hàng không thành công, hai loại KHÔNG có mã yêu cầu trả hàng →
    /// BỎ LƯỢT, xem <see cref="QuyetDinhLuotTraHang"/>), đổi
    /// sắp xếp sang "Ngày yêu cầu (Mới - Cũ)" (mặc định trang là "Ngày đến hạn" — không đổi thì luật "N dòng đầu"
    /// bỏ sót ÂM THẦM), rồi trả text ô tổng + HTML đầu mỗi dòng.
    /// C# parse (<see cref="TraHangParser"/>), so số với MỐC lần trước của shop để biết check bao nhiêu dòng ĐẦU,
    /// ghép cặp (mã đơn, mã yêu cầu), LỌC theo cửa sổ <see cref="TraHangParser.SoNgayCuaSoTraHang"/> ngày (theo
    /// NGÀY YÊU CẦU suy từ mã yêu cầu) rồi lưu. Cập nhật mốc ở CUỐI, kể cả lượt không check dòng nào.
    /// <para>
    /// KHÔNG ném ra ngoài phần thân — caller đã bọc try/catch; ở đây chỉ return sớm + log khi không đọc được.
    /// </para>
    /// </summary>
    internal async Task CheckDonTraHangAsync(string shopLogin, CancellationToken ct)
    {
        // ĐÃ dính captcha TRƯỚC bước này (vòng chuẩn bị hàng vừa break vì captcha) → bỏ hẳn, đừng gửi lệnh rồi
        // ngồi chờ 90s vô ích: trang đang là /verify nên extension không đọc được gì, mà mỗi shop tốn thêm 90s.
        if (_ch.CaptchaSeen)
        {
            L("Check đơn trả hàng: đã dính captcha từ bước trước — bỏ bước này (mốc giữ nguyên).");
            return;
        }

        var mocCu = _returnCountLast!(shopLogin);

        var returnsTcs = _ch.ArmReturns();
        await _ch.SendAsync(new { action = "readReturnRequests" }).ConfigureAwait(false);
        // 90s: điều hướng sang trang trả hàng (≤20s) + đổi sắp xếp + chờ danh sách vẽ lại.
        var json = await _ch.AwaitAsync(returnsTcs, OrdersBridgeChannel.ChoChang.Returns, ct).ConfigureAwait(false);
        if (_ch.CaptchaSeen)
        {
            L("Check đơn trả hàng: gặp captcha/verify — bỏ bước này (mốc giữ nguyên), đi tiếp.");
            return;
        }

        var doc = TraHangParser.ParseKetQua(json);
        var luot = QuyetDinhLuotTraHang(doc);
        if (luot.Nhanh == SauDocTraHang.BoLuotKhongCoSo)
        {
            L("Check đơn trả hàng: KHÔNG đọc được số yêu cầu (trang chưa render / Shopee đổi giao diện) — bỏ lượt, mốc giữ nguyên.");
            // 4 dấu hiệu extension thu ngay lúc bỏ lượt: phân biệt hết-giờ-THẬT / lạc-trang / sai-selector. Không
            // có nó thì nới thời gian chờ chỉ là đoán mò (xem pageChanDoanTraHang bên extension).
            if (!string.IsNullOrEmpty(doc.ChanDoan))
            {
                L("Check đơn trả hàng — chẩn đoán trang: " + doc.ChanDoan);
            }
            return;
        }
        if (luot.Nhanh == SauDocTraHang.BoLuotSaiTab)
        {
            L($"⚠ Check đơn trả hàng [{shopLogin}]: KHÔNG chọn được tab \"Đơn Trả hàng Hoàn tiền\" — {luot.SoMoi} là số của "
              + "tab \"Tất cả\" (gộp Đơn Hủy / Giao không thành công) → BỎ LƯỢT, mốc giữ nguyên.");
            VotMaThatLuotBo(doc.Dong, "không chọn được tab");
            return;
        }
        if (!doc.SortApplied)
        {
            L("⚠ Check đơn trả hàng: KHÔNG đổi được sắp xếp sang 'Ngày yêu cầu (Mới - Cũ)' — 'N dòng đầu' có thể sót.");
        }

        // CHỐT THEO DỮ LIỆU, không tin lời extension. Extension báo "đang ở tab Đơn Trả hàng/Hoàn tiền" mà đọc ra
        // toàn ĐƠN HỦY thì nó đang đứng nhầm tab — dù cờ tabTraHang=true. Ca thật 10/08/2026: alina99.store báo
        // đúng tab nhưng 33/33 dòng đều là đơn hủy, và số 33 (của tab "Tất cả") bị ghi thẳng vào mốc ⇒ từ đó mọi
        // yêu cầu trả hàng mới của shop bị nuốt vĩnh viễn. Nhận diện markup tab là cuộc rượt đuổi với Shopee;
        // luật này KHÔNG phụ thuộc markup nên còn đúng cả khi họ đổi giao diện lần nữa.
        if (TraHangParser.NghiSaiTabTheoDuLieu(doc.Dong))
        {
            var soHuy = TraHangParser.GhepCap(doc.Dong).BoQuaDonHuy;
            L($"⚠ Check đơn trả hàng [{shopLogin}]: extension báo đúng tab nhưng {soHuy}/{doc.Dong.Count} dòng đọc "
              + $"được là ĐƠN HỦY (tab trả hàng đúng thì phải là 0) — {luot.SoMoi} nhiều khả năng là số của tab "
              + "khác → BỎ LƯỢT, mốc giữ nguyên.");
            VotMaThatLuotBo(doc.Dong, "nghi sai tab theo dữ liệu");
            return;
        }

        var soMoi = luot.SoMoi;
        var quyetDinh = TraHangParser.QuyetDinhCheck(mocCu, soMoi);
        var mocCuText = mocCu?.ToString() ?? "chưa có";
        switch (quyetDinh.Luat)
        {
            case LuatSoYeuCau.LanDau:
                L($"Check đơn trả hàng [{shopLogin}]: {soMoi} yêu cầu — LẦN ĐẦU của shop này, quét sâu rồi ghi mốc.");
                break;
            case LuatSoYeuCau.KhongDoi:
                L($"Check đơn trả hàng [{shopLogin}]: {soMoi} yêu cầu — không đổi so với mốc {mocCuText} (số không đổi KHÔNG có nghĩa là không có mã mới).");
                break;
            case LuatSoYeuCau.Giam:
                L($"Check đơn trả hàng [{shopLogin}]: {soMoi} yêu cầu — GIẢM so với mốc {mocCuText} (có yêu cầu đã xử xong, rớt khỏi danh sách).");
                break;
            default:
                L($"Check đơn trả hàng [{shopLogin}]: {soMoi} yêu cầu — TĂNG {quyetDinh.SoDongMoiUocTinh} so với mốc {mocCuText}.");
                break;
        }

        // ĐỌC THÊM TRANG SÂU — độ sâu do DỮ LIỆU quyết định, KHÔNG do mốc: lật tiếp chừng nào trang vừa đọc còn
        // ra mã MỚI so với kho `return_codes`. Hết cái mới thì dừng.
        //
        // Vì sao KHÔNG suy độ sâu từ mốc (bản đầu 09/08 làm vậy và hỏng): mốc chỉ null ở lần check ĐẦU TIÊN của
        // mỗi shop, mà mốc được ghi ở cuối MỌI lượt từ 29/07 và không có migration nào reset ⇒ mọi shop đang
        // chạy đều có mốc ≠ null ⇒ nhóm shop TỒN ĐỌNG (nhóm duy nhất cần quét sâu) không bao giờ được quét sâu.
        //
        // Chi phí: lượt thường trang đầu không có mã mới ⇒ KHÔNG lật trang nào, đúng bằng chi phí trước đây.
        // Shop tồn đọng ⇒ lật cho tới khi hết mã mới, tự rút cạn qua một hai lượt rồi vào nếp.
        var dong = new List<DongTraHang>(doc.Dong);
        var trangDaLat = 0;
        var docDuSau = true;   // false = lượt này BIẾT là còn sót (chạm trần / lật trượt / captcha) ⇒ giữ nguyên mốc
        var lyDoConSot = string.Empty; // đi đôi với docDuSau: điểm nào hạ docDuSau thì gán lý do (LyDoSot*)
        var coTrangSau = doc.CoTrangSau;
        // CỜ CÒN SÓT của lượt TRƯỚC (bền theo shop). Lượt trước chạm trần bỏ lại phần đuôi nằm SAU dải-đã-biết:
        // phần đuôi đó KHÔNG BAO GIỜ xuất hiện ở trang đầu, nên luật "trang đầu còn mã mới thì mới lật" không với
        // tới nó, và tới lúc nó trôi lên thì đã quá cửa sổ 20 ngày ⇒ mất vĩnh viễn. Cờ bật ⇒ RÚT TỒN ĐỌNG.
        var conSot = _conSotTraHang is not null && _conSotTraHang(shopLogin);
        if (!doc.SortApplied && coTrangSau)
        {
            // Thứ tự không tin được ⇒ lật trang chỉ là nhặt ngẫu nhiên trong lịch sử. Đọc trang đầu rồi thôi,
            // nhưng phải coi là ĐỌC THIẾU: mốc không được nhảy, kẻo lượt sau tưởng đã đọc hết.
            L("Check đơn trả hàng: KHÔNG đổi được sắp xếp — chỉ đọc trang đầu, KHÔNG lật trang (mốc giữ nguyên).");
            docDuSau = false;
            lyDoConSot = LyDoSotSapXep;
        }
        else if (coTrangSau && _demMaTraChuaBiet is not null && (MaMoiTrong(doc.Dong) > 0 || conSot))
        {
            if (conSot && MaMoiTrong(doc.Dong) == 0)
            {
                L("Check đơn trả hàng: trang đầu KHÔNG có mã mới nhưng lượt trước CÒN SÓT — chạy chế độ RÚT TỒN "
                  + "ĐỌNG: vẫn lật trang cho tới khi đọc tới đáy hoặc chạm trần.");
            }
            while (trangDaLat < TraHangParser.TranTrangTraHang)
            {
                // Trần DÒNG áp cho CẢ LƯỢT (gộp mọi trang) — extension chỉ kẹp trần trong phạm vi MỘT lệnh nên
                // nếu ở đây không kẹp thì lật 10 trang có thể vượt xa TranDongMoiLuot.
                if (dong.Count >= TraHangParser.TranDongMoiLuot)
                {
                    // Nói THẬT về giới hạn: chế độ rút tồn đọng chỉ quét lại được cửa sổ TranDongMoiLuot dòng
                    // đầu mỗi lượt — phần sâu hơn CHỈ tới lượt khi danh sách vơi bớt (yêu cầu phía trước được
                    // xử lý xong và rớt khỏi trang). Hứa "lượt sau đọc tiếp" trống không là lặp lại đúng cái
                    // bẫy lời-hứa-suông mà vòng phản biện 09/08 đã bắt.
                    L($"Check đơn trả hàng: chạm trần {TraHangParser.TranDongMoiLuot} dòng/lượt — dừng lật, còn sót. "
                      + $"Lượt sau quét LẠI {TraHangParser.TranDongMoiLuot} dòng đầu; phần sâu hơn chỉ đọc được khi danh sách vơi bớt (cần xử lý bớt yêu cầu đang mở).");
                    docDuSau = false;
                    lyDoConSot = LyDoSotTran;
                    break;
                }
                var them = await DocThemTrangTraHangAsync(1, ct).ConfigureAwait(false);
                if (them.Dong.Count == 0)
                {
                    // Hết trang thật thì `CoTrangSau` đã false ở lượt trước; tới đây mà rỗng là lật TRƯỢT
                    // (bấm nhầm nút / danh sách không vẽ lại) hoặc captcha ⇒ còn sót, đừng chốt mốc.
                    L($"Check đơn trả hàng: lật sang trang {trangDaLat + 2} KHÔNG đọc được dòng nào — dừng lật, coi như còn sót.");
                    docDuSau = false;
                    lyDoConSot = LyDoSotLatTruot;
                    break;
                }
                trangDaLat++;
                dong.AddRange(them.Dong);
                var maMoi = MaMoiTrong(them.Dong);
                L($"Check đơn trả hàng: trang {trangDaLat + 1} → thêm {them.Dong.Count} dòng ({maMoi} mã mới), tổng {dong.Count}.");
                if (maMoi == 0 && !conSot)
                {
                    break; // trang này không còn gì mới ⇒ các trang sau (cũ hơn) cũng vậy
                }
                // Chế độ RÚT TỒN ĐỌNG: trang toàn mã cũ KHÔNG được dừng — phần đuôi lượt trước bỏ lại nằm SAU
                // dải-đã-biết, tức phải đi XUYÊN QUA vùng mã cũ mới tới. Các đường dừng khác (trần dòng, trần
                // trang, hết trang, lật trượt) vẫn nguyên nên chi phí mỗi lượt vẫn có trần.
                coTrangSau = them.CoTrangSau;
                if (!coTrangSau)
                {
                    break; // hết trang thật — đã đọc tới đáy
                }
                if (trangDaLat >= TraHangParser.TranTrangTraHang)
                {
                    L($"Check đơn trả hàng: chạm trần {TraHangParser.TranTrangTraHang} trang mà chưa tới đáy — còn sót. "
                      + $"Lượt sau quét LẠI {TraHangParser.TranTrangTraHang} trang đầu; phần sâu hơn chỉ đọc được khi danh sách vơi bớt (cần xử lý bớt yêu cầu đang mở).");
                    docDuSau = false;
                    lyDoConSot = LyDoSotTran;
                }
            }
        }

        // Ô TỔNG nói CÓ mà đọc được 0 DÒNG = hỏng THẬT, không phải shop sạch. Bản trước để `dong.Count > 0` bỏ
        // nguyên khối lưu mà không log, còn mốc thì vẫn chốt ⇒ selector dòng đổi (hoặc mọi dòng thiếu khối đầu
        // dòng) là mọi shop "trông khỏe" trong khi KHÔNG mã nào được đọc, lặp lại mọi vòng. Ca soMoi == 0 GIỮ
        // NGUYÊN hành vi (shop sạch thật, mốc 0 ghi bình thường).
        if (soMoi > 0 && dong.Count == 0)
        {
            docDuSau = false;
            // Đè được cả `sap_xep` (hỏng sắp xếp + 0 dòng thì "không đọc được dòng nào" là chẩn đoán sắc hơn).
            lyDoConSot = LyDoSotDocHong;
            L($"⚠ Check đơn trả hàng [{shopLogin}]: ô tổng báo {soMoi} yêu cầu mà KHÔNG đọc được dòng nào — "
              + "selector dòng/khối đầu dòng có thể đã đổi. GIỮ NGUYÊN mốc, đánh dấu shop còn sót.");
            if (!string.IsNullOrEmpty(doc.ChanDoan))
            {
                L("Check đơn trả hàng — chẩn đoán trang: " + doc.ChanDoan);
            }
        }

        // Parse HẾT dòng đọc được, MỌI nhánh luật — kể cả KhongDoi/Giam. Bản trước cắt theo hiệu số rồi vẫn ghi
        // mốc: "+3 mới, −3 xử xong" ra số y hệt nên 3 mã mới bị vứt VĨNH VIỄN. Đọc thừa không hại: chống trùng
        // nằm ở ReturnCodesRepository.LuuMaTraHang (mã cũ không đụng dòng ⇒ không đẩy lại, không notify lại).
        if (dong.Count > 0)
        {
            var ghep = TraHangParser.GhepCap(dong);
            var phanDonHuy = ghep.BoQuaDonHuy > 0 ? $", bỏ {ghep.BoQuaDonHuy} dòng vì href là ĐƠN HỦY" : string.Empty;
            L($"Check đơn trả hàng: đọc {dong.Count} dòng → {ghep.Cap.Count} cặp đủ hai mã, {ghep.ThieuMaYeuCau.Count} dòng THIẾU mã yêu cầu{phanDonHuy}.");
            // In nguyên văn tối đa 3 dòng thiếu (kèm nhãn + HTML thô): nếu luật nhận diện theo nhãn trượt thì
            // nhật ký lần chạy thật lộ ngay class/nhãn thật — class khối mã yêu cầu tới giờ vẫn CHƯA xác nhận.
            foreach (var mo in ghep.ThieuMaYeuCau.Take(3))
            {
                L("Check đơn trả hàng — dòng thiếu mã yêu cầu → " + mo);
            }

            // Một đơn có TỪ HAI yêu cầu: giữ mã mới nhất (user chốt 09/08), mã còn lại chỉ ghi nhật ký — kho mã
            // khoá theo (tài khoản, mã đơn) và cột trên sheet cũng chỉ có MỘT ô mỗi đơn. In tối đa 3 dòng: số
            // này lớn bất thường nghĩa là nhiều đơn đang có nhiều yêu cầu cùng lúc, lúc đó mới cần bàn cách chứa.
            var trung = ghep.TrungMaDon ?? Array.Empty<string>();
            if (trung.Count > 0)
            {
                L($"Check đơn trả hàng: {trung.Count} đơn có NHIỀU HƠN MỘT yêu cầu — giữ mã mới nhất, bỏ phần còn lại.");
                foreach (var mo in trung.Take(3))
                {
                    L("Check đơn trả hàng — đơn nhiều yêu cầu → " + mo);
                }
            }

            // Chặn theo THỜI GIAN trên NGÀY YÊU CẦU (suy từ mã yêu cầu), cửa sổ TraHangParser.SoNgayCuaSoTraHang
            // = 15 ngày chính sách Shopee + biên. CỐ Ý không dùng SoNgayBuUocTinh (7 ngày, đo trên ngày ĐẶT ĐƠN,
            // cho việc lấy bù "Số tiền cuối cùng") — khác trục, khác ý nghĩa.
            var loc = TraHangParser.LocTheoCuaSo(ghep.Cap, DateTime.Now, TraHangParser.SoNgayCuaSoTraHang);
            if (loc.BoQuaViCu > 0 || loc.GiuViKhongRoNgay > 0)
            {
                var themPhan = loc.GiuViKhongRoNgay > 0
                    ? $", GIỮ {loc.GiuViKhongRoNgay} mã không đọc được ngày yêu cầu (thà thừa còn hơn mất)"
                    : string.Empty;
                L($"Check đơn trả hàng: bỏ {loc.BoQuaViCu} dòng vì yêu cầu cũ hơn {TraHangParser.SoNgayCuaSoTraHang} ngày{themPhan} — còn {loc.GiuLai.Count} mã để lưu.");
            }

            if (loc.GiuLai.Count > 0)
            {
                L("Check đơn trả hàng — lưu mã: " + _saveReturnCodes!(loc.GiuLai));
            }
        }

        // Cập nhật mốc — CHỈ khi lượt này đọc đủ sâu. Lượt BIẾT là còn sót (không đổi được sắp xếp / lật trượt /
        // chạm trần / captcha giữa chừng) mà vẫn chốt mốc thì lượt sau nhìn vào mốc tưởng "không đổi" rồi thôi —
        // đúng cái bẫy mốc-nhảy-khi-chưa-đọc-hết mà cả đợt này đi vá. Giữ mốc cũ thì cùng lắm chậm một vòng.
        //
        // CỜ CÒN SÓT đi CÙNG quyết định đó, không phải cơ chế thứ hai: đọc đủ sâu ⇒ tắt cờ (đã rút cạn tồn đọng);
        // chưa đủ sâu ⇒ bật cờ để lượt sau chạy chế độ rút tồn đọng — giờ câu "để lượt sau đọc tiếp" mới là THẬT.
        if (docDuSau)
        {
            _saveReturnCount!(shopLogin, soMoi);
            _luuConSotTraHang?.Invoke(shopLogin, false, string.Empty);
        }
        else
        {
            L($"Check đơn trả hàng [{shopLogin}]: lượt này đọc CHƯA đủ sâu ({MoTaLyDoSot(lyDoConSot)}) — GIỮ NGUYÊN mốc {mocCuText} để lượt sau đọc tiếp.");
            _luuConSotTraHang?.Invoke(shopLogin, true, lyDoConSot);
        }
    }

    /// <summary>
    /// VỚT MÃ THẬT ở lượt BỎ vì sai tab / nghi sai tab theo dữ liệu (T2, review 11/08): hai chốt đó chỉ được
    /// phép bảo vệ MỐC — dòng <c>laTraHang=true</c> đã ghép sạch (đủ mã đơn + mã yêu cầu) là dữ liệu THẬT
    /// extension cào được, vứt theo lượt là mất tới khi nó trôi khỏi cửa sổ 20 ngày. Đi ĐÚNG đường lưu thường
    /// (GhepCap → LocTheoCuaSo → <c>_saveReturnCodes</c>; chống trùng nằm sẵn ở
    /// <c>ReturnCodesRepository.LuuMaTraHang</c>). KHÔNG đụng mốc, KHÔNG đụng cờ còn-sót — lượt vẫn tính là BỎ.
    /// Dòng đơn hủy bị GhepCap loại theo cờ <c>laTraHang=false</c> (href); client ĐỜI CŨ không gửi cờ
    /// (<c>null</c>) thì tầng chặn còn lại là <c>TachMa</c> — dòng đơn hủy không có khối mã yêu cầu nên rơi vào
    /// ThieuMaYeuCau chứ không thành cặp, tức không vớt nhầm nhưng lưới mỏng hơn một lớp.
    /// </summary>
    private void VotMaThatLuotBo(IReadOnlyList<DongTraHang> dong, string lyDoBoLuot)
    {
        if (_saveReturnCodes is null || dong.Count == 0)
        {
            return;
        }
        var cap = TraHangParser.GhepCap(dong).Cap;
        if (cap.Count == 0)
        {
            return;
        }
        var giu = TraHangParser.LocTheoCuaSo(cap, DateTime.Now, TraHangParser.SoNgayCuaSoTraHang).GiuLai;
        if (giu.Count == 0)
        {
            return;
        }
        L($"Check đơn trả hàng: lượt BỎ ({lyDoBoLuot}) nhưng vẫn VỚT {giu.Count} mã trả hàng THẬT đã cào được — "
          + _saveReturnCodes(giu));
    }

    /// <summary>
    /// Số mã trong <paramref name="dong"/> là MỚI với kho <c>return_codes</c> — tín hiệu quyết định còn lật trang
    /// nữa hay không. Đi qua ĐÚNG đường xử lý thật (ghép cặp → lọc cửa sổ ngày) rồi mới đếm: một trang toàn mã
    /// CŨ HƠN cửa sổ thì dù chưa có trong kho cũng không đáng lật tiếp — chúng sẽ bị lọc bỏ ở bước lưu.
    /// <para>Chưa rót callback (đường "Chạy thử") → 0 ⇒ không lật trang nào.</para>
    /// </summary>
    private int MaMoiTrong(IReadOnlyList<DongTraHang> dong)
    {
        if (_demMaTraChuaBiet is null || dong.Count == 0)
        {
            return 0;
        }
        var cap = TraHangParser.GhepCap(dong).Cap;
        var giu = TraHangParser.LocTheoCuaSo(cap, DateTime.Now, TraHangParser.SoNgayCuaSoTraHang).GiuLai;
        return giu.Count == 0 ? 0 : _demMaTraChuaBiet(giu);
    }

    /// <summary>
    /// Lượt ĐỌC THÊM của bước check trả hàng: bảo extension lật tiếp tối đa <paramref name="soTrangThem"/> trang
    /// TRÊN CHÍNH trang đang mở (không điều hướng, không chọn lại tab, không đổi lại sắp xếp) rồi trả các dòng
    /// đọc thêm. Chỉ dùng phần <see cref="KetQuaDocTraHang.Dong"/> của phản hồi — ô tổng/tab/sắp xếp đã chốt ở
    /// lượt đầu.
    /// <para>
    /// <b>KHÔNG bao giờ ném:</b> hết giờ / extension đời cũ không biết lệnh này / captcha giữa chừng đều trả
    /// danh sách RỖNG. Phần trang đầu đã đọc được là thứ phải giữ bằng mọi giá — thà thiếu phần sâu còn hơn
    /// mất cả lượt vì một lệnh mở rộng.
    /// </para>
    /// </summary>
    private async Task<(IReadOnlyList<DongTraHang> Dong, bool CoTrangSau)> DocThemTrangTraHangAsync(
        int soTrangThem, CancellationToken ct)
    {
        try
        {
            var tcs = _ch.ArmReturns();
            await _ch.SendAsync(new { action = "readReturnRequestsMore", maxPages = soTrangThem }).ConfigureAwait(false);
            var json = await _ch.AwaitAsync(tcs, OrdersBridgeChannel.ChoChang.Returns, ct).ConfigureAwait(false);
            if (_ch.CaptchaSeen)
            {
                L("Check đơn trả hàng: gặp captcha khi lật thêm trang — giữ phần trang đầu, bỏ phần sâu.");
                return (Array.Empty<DongTraHang>(), false);
            }
            var kq = TraHangParser.ParseKetQua(json);
            return (kq.Dong, kq.CoTrangSau);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            L("Check đơn trả hàng: lật thêm trang lỗi: " + ex.ToString() + " — giữ phần trang đầu.");
            return (Array.Empty<DongTraHang>(), false);
        }
    }

    /// <summary>
    /// Bước CUỐI flow shop: extension gọi API nội bộ Seller Centre (<c>get_product_count_limit</c>) ngay trên tab shop
    /// để đọc số sp đang có / tổng hạn mức — KHÔNG mở trang Quản lý sản phẩm (trang đó bật cả loạt popup chặn).
    /// </summary>
    internal async Task LaySoLuongVaGioiHanSpAsync(string shopLogin, CancellationToken ct)
    {
        if (_ch.CaptchaSeen)
        {
            L("Đọc số sp: đã dính captcha từ bước trước — bỏ bước này.");
            return;
        }

        var tcs = _ch.ArmProductCount();
        await _ch.SendAsync(new { action = "readProductCount" }).ConfigureAwait(false);
        var json = await _ch.AwaitAsync(tcs, OrdersBridgeChannel.ChoChang.ProductCount, ct).ConfigureAwait(false);
        if (_ch.CaptchaSeen)
        {
            L("Đọc số sp: gặp captcha/verify — bỏ bước này, đi tiếp.");
            return;
        }

        var doc = SanPhamParser.ParseKetQua(json);
        if (doc.TongSoSp.HasValue || doc.GioiHanSp.HasValue)
        {
            var vi = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");
            var spStr = doc.TongSoSp.HasValue ? doc.TongSoSp.Value.ToString("N0", vi) : "—";
            var ghStr = doc.GioiHanSp.HasValue ? doc.GioiHanSp.Value.ToString("N0", vi) : "—";
            L($"Số sản phẩm shop {shopLogin}: {spStr} / {ghStr}.");
            _onProductCountRead?.Invoke(shopLogin, doc.TongSoSp, doc.GioiHanSp);
        }
        else
        {
            L($"Không đọc được số lượng sản phẩm shop {shopLogin}" + (!string.IsNullOrWhiteSpace(doc.RawText) ? $" (chuỗi: '{doc.RawText}')" : "") + ".");
        }
    }

    /// <summary>
    /// Số lần gửi <c>closeShopTab</c> tối đa cho MỘT shop. Nới 2 → 3 ngày 10/08/2026: trình duyệt của vòng chạy bị
    /// dựng lại network service đều đặn ~240s/lần, nên một lượt thử rất dễ rơi TRÚNG cú đứt và chết tức khắc —
    /// 16:17:15 lượt 2/2 không hề chạy trọn, vòng tuyên bố "không về được picker" rồi bỏ nốt shop cuối.
    /// </summary>
    internal const int SoLanThuDongTabShop = 3;

    /// <summary>
    /// Hạn chờ CẦU NỐI sống lại TRƯỚC mỗi lượt <c>closeShopTab</c>. Ngắn hơn
    /// <see cref="OrdersBridgeChannel.ChoNoiLai"/> (90s) vì ở đây có tới <see cref="SoLanThuDongTabShop"/> lượt:
    /// 3×45s chờ nối + 3×30s hạn chặng ≈ 225s, vẫn nằm dưới nhịp dựng lại network service (~240s) đo được — tức
    /// lượt thử cuối còn ở trong CÙNG cửa sổ sống với lượt đầu, không phải chờ sang chu kỳ đứt kế tiếp.
    /// <para>45s cũng rộng gấp rưỡi mức đo thật: extension nối lại trong 0–30s sau mỗi cú đứt.</para>
    /// </summary>
    internal static readonly TimeSpan ChoCauNoiTruocLuotDongTab = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Đóng tab shop rồi đưa picker <c>/portal/shop</c> về trạng thái SẴN SÀNG cho shop kế. Thử tối đa
    /// <see cref="SoLanThuDongTabShop"/> lượt, mỗi lượt CHỜ cầu nối sống lại trước
    /// (<see cref="ChoCauNoiTruocLuotDongTab"/>) rồi mới gửi — caller DỪNG vòng / mở lại trình duyệt kèm đúng lý do.
    /// <para>
    /// <b>Vì sao gửi LẠI chính <c>closeShopTab</c> làm bước hồi phục</b> (chứ không thêm lệnh mới): ở lượt sau,
    /// <c>shopTabId</c> bên extension đã null nên <c>doCloseShopTab</c> rơi vào nhánh khác hẳn — điều hướng THẲNG
    /// <c>listTabId</c> về <c>/portal/shop</c>, chờ tab load xong rồi <c>ensureShopPicker</c>. Đó đúng là "đưa
    /// picker về trạng thái sạch", dùng ngay đường đã có thay vì đẻ thêm một lệnh cầu nối phải nuôi.
    /// </para>
    /// <para>
    /// <b>Không lượt nào GỬI ĐI ĐƯỢC ⇒ <see cref="KetQuaVePicker.CauNoiChet"/>, KHÔNG phải picker hỏng.</b> Đổ oan
    /// cho picker là lần sửa sau đi nhầm chỗ (nhật ký 16:17:15 ngày 10/08/2026 nói "Không quay lại được trang chọn
    /// shop" trong khi thủ phạm là WebSocket vừa sập).
    /// </para>
    /// <para>Hết giờ (30s/lượt) KHÔNG ném ra ngoài — nó chỉ là một lượt trượt, cùng nghĩa với <c>ok=false</c>.</para>
    /// </summary>
    /// <param name="ct">Hủy của phiên (người dùng bấm Dừng) — vẫn ném <see cref="OperationCanceledException"/>.</param>
    /// <param name="choCauNoi">Hạn chờ cầu nối sống lại mỗi lượt; mặc định
    /// <see cref="ChoCauNoiTruocLuotDongTab"/>. CHỈ test rót hạn ngắn để khỏi chờ thật 45s.</param>
    public async Task<KetQuaVePicker> DongTabShopAsync(CancellationToken ct, TimeSpan? choCauNoi = null)
    {
        var han = choCauNoi ?? ChoCauNoiTruocLuotDongTab;

        // Chỉ còn true khi KHÔNG lượt nào gửi đi được — đó mới là ca "cầu nối chết".
        var chuaLuotNaoGuiDuoc = true;

        for (var lan = 1; lan <= SoLanThuDongTabShop; lan++)
        {
            if (!await _ch.ChoNoiLaiAsync(han, ct).ConfigureAwait(false))
            {
                L($"closeShopTab (lần {lan}/{SoLanThuDongTabShop}): cầu nối chưa sống lại sau "
                  + $"{han.TotalSeconds:0}s — KHÔNG đốt lượt thử này.");
                continue;
            }

            var closeTcs = _ch.ArmCloseShop();
            var ok = false;
            try
            {
                // TimeSpan.Zero: vừa chờ nối xong ngay trên kia rồi, để SendAsync chờ NỐT một hạn 90s nữa là kéo
                // dài lượt hỏng gấp ba. Socket chết trong kẽ hở giữa hai dòng thì ném ngay — bắt ở dưới.
                await _ch.SendAsync(VaoThangBanHang.LenhDongTabShop(VaoThang, ShopIdVaoThang), TimeSpan.Zero).ConfigureAwait(false);
                chuaLuotNaoGuiDuoc = false;
                ok = await _ch.AwaitAsync(closeTcs, OrdersBridgeChannel.ChoChang.CloseShop, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidOperationException ex)
                when (ex.Message.Contains(OrdersBridgeChannel.MocLoiKhacShopKhiDongTab, StringComparison.Ordinal))
            {
                // Extension ĐÃ trả lời (lệnh tới nơi, cầu nối sống): shop đang đăng nhập KHÁC shop vừa chạy. Đây không phải
                // "không gửi đi được" và gửi lại chỉ nhận lại đúng câu đó ba lần — báo thẳng lên để vòng dừng hẳn.
                LoiKhacShopKhiDongTab = ex.Message;
                L("⛔ closeShopTab: " + ex.Message);
                return KetQuaVePicker.KhacShop;
            }
            catch (InvalidOperationException ex)
            {
                // Socket chết đúng kẽ hở giữa lượt kiểm DaNoi và lúc gửi — vẫn là bệnh cầu nối, không phải picker.
                L($"closeShopTab (lần {lan}/{SoLanThuDongTabShop}) không gửi đi được: {ex.Message}");
                continue;
            }
            catch (TimeoutException)
            {
                // Gồm cả CauNoiRotGiuaChangException (kế thừa TimeoutException). Lệnh ĐÃ bay đi nên lượt này vẫn
                // tính là "gửi được": im lặng tới hết hạn là chuyện của extension/trang, không phải của socket.
                L($"closeShopTab quá hạn (lần {lan}/{SoLanThuDongTabShop}).");
            }

            if (ok)
            {
                return KetQuaVePicker.VeDuoc;
            }
            if (lan < SoLanThuDongTabShop)
            {
                L("closeShopTab báo CHƯA về được trang chọn shop — thử đưa picker về trạng thái sạch một lần nữa.");
            }
        }

        return chuaLuotNaoGuiDuoc ? KetQuaVePicker.CauNoiChet : KetQuaVePicker.PickerHong;
    }

    /// <summary>
    /// <b>Tải LẠI phiếu MỘT đơn qua cầu nối extension</b> (nút "Tải phiếu" màn Đơn hàng). Gửi action
    /// <c>redownloadSlip</c> (extension về danh sách "Tất cả" → định vị card theo <paramref name="orderSn"/> →
    /// bấm "In phiếu giao" → tải PDF trong tab awbprint → trả base64) rồi LƯU PDF vào thư mục phiếu đúng khuôn
    /// <see cref="TrySaveSlip"/> (tên file <c>SanitizeFileName(orderSn).pdf</c> — khớp chỗ
    /// <c>SlipFiles.TryReadSlipBase64</c>/<c>SlipFiles.SlipFileIsValidPdf</c> đọc, để cột "thiếu phiếu" tự hết đỏ). Trả
    /// <c>true</c> khi lưu được PDF hợp lệ. Ràng buộc mô hình cầu nối: phiên đang mở tab của shop nào thì tải lại
    /// được đơn của shop đó (extension quét danh sách trên tab đang mở) — đơn của shop khác/quá cũ → extension trả
    /// base64 rỗng → false.
    /// <para>
    /// FAIL-FAST: <see cref="OrdersBridgeChannel.SendAsync"/> ném <see cref="InvalidOperationException"/> khi
    /// extension chưa/không còn kết nối → NÉM ra ngoài cho caller (App) báo đúng "extension chưa kết nối", KHÔNG
    /// ngồi chờ timeout. Hủy chủ động (<paramref name="ct"/>) ném <see cref="OperationCanceledException"/>.
    /// </para>
    /// </summary>
    public async Task<bool> RedownloadSlipAsync(string orderSn, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(orderSn))
        {
            return false;
        }
        if (!_ch.Started)
        {
            throw new InvalidOperationException("Cầu nối chưa khởi động (chưa mở phiên cầu nối) — không tải lại được phiếu.");
        }
        if (string.IsNullOrWhiteSpace(_invoiceDir))
        {
            L("Chưa cấu hình thư mục lưu phiếu — bỏ tải lại phiếu.");
            return false;
        }

        var redownloadTcs = _ch.ArmRedownload();
        L($"Tải lại phiếu đơn {orderSn} qua cầu nối extension...");
        await _ch.SendAsync(new { action = "redownloadSlip", orderSn }).ConfigureAwait(false); // ném nếu extension chưa kết nối

        // 180s: extension có thể phải duyệt vài trang danh sách + chờ tab phiếu (~30s) + tải PDF (~25s).
        var b64 = await _ch.AwaitAsync(redownloadTcs, OrdersBridgeChannel.ChoChang.Redownload, ct).ConfigureAwait(false);
        if (_ch.CaptchaSeen)
        {
            L($"Gặp captcha khi tải lại phiếu đơn {orderSn} — dừng.");
            return false;
        }
        if (string.IsNullOrWhiteSpace(b64))
        {
            L($"Không nhận được phiếu đơn {orderSn} (không thấy đơn trong shop đang mở / chưa có nút In phiếu).");
            return false;
        }

        var ok = TrySaveSlip(b64, orderSn, _invoiceDir!);
        L(ok
            ? $"Đã lưu phiếu đơn {orderSn}."
            : $"Nhận được dữ liệu phiếu nhưng KHÔNG phải PDF hợp lệ (đơn {orderSn}).");
        return ok;
    }

    /// <summary>Ghi phiếu giao PDF từ <paramref name="slipBase64"/> (extension đã fetch NGAY TRONG tab awbprint —
    /// có cookie, same-origin blob — nên KHÔNG dùng HttpClient GET vô cookie như bản cũ). Kiểm magic <c>%PDF</c> rồi
    /// lưu <c>&lt;dir&gt;/&lt;SanitizeFileName(orderCode)&gt;.pdf</c>. Best-effort — mọi lỗi/không phải PDF → false.</summary>
    internal static bool TrySaveSlip(string? slipBase64, string orderCode, string dir)
    {
        if (string.IsNullOrWhiteSpace(slipBase64))
        {
            return false;
        }
        try
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(slipBase64); } catch { return false; }
            // Magic %PDF- — tránh lưu HTML/rác thành .pdf. Kiểm chung với phía đọc (SlipFiles) qua SlipMagic.
            if (!SlipMagic.LooksPdf(bytes))
            {
                return false;
            }
            System.IO.Directory.CreateDirectory(dir);
            var name = ShopeeShippingNav.SanitizeFileName(orderCode) + ".pdf";
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, name), bytes);
            return true;
        }
        catch { return false; }
    }
}
