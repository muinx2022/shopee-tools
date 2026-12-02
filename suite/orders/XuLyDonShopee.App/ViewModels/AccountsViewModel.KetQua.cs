using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// <b>Tab "Shops"</b> của màn Tài khoản: lưới Shop | số đơn Chuẩn bị hàng theo NGÀY (số CỤC BỘ của máy, đè
/// bằng số CHUNG lấy từ Hub khi hỏi được), cột tiến độ (vòng quay / dấu tick theo shop phiên đang check) và
/// nhịp tự sang ngày lúc qua nửa đêm.
/// <para>Là phần <c>partial</c> của <see cref="AccountsViewModel"/> — property công khai vẫn nằm trên VM chính
/// (XAML bind thẳng <c>ResultRows</c>/<c>ResultDate</c>/<c>TongChuanBiHang</c>/<c>DangDungSoHub</c>).</para>
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Tab "Shops" (cột tiến độ): shop mà phiên của TỪNG tài khoản đang/vừa check — nhãn shop + có
    /// đang check hay không. Nhớ theo tài khoản (không phải một ô duy nhất) để chuyển qua lại giữa nhiều tài
    /// khoản đang chạy vẫn thấy đúng chấm của tài khoản đang mở. Chỉ ghi/đọc trên UI thread (xem
    /// <see cref="OnShopCheckChanged"/> đã marshal qua <see cref="RunOnUi"/>) nên không cần khóa.</summary>
    private readonly Dictionary<long, (string ShopLabel, bool IsChecking)> _shopCheck = new();

    /// <summary>Tab "Shops" (cột tiến độ): NHÃN các shop đã kiểm tra XONG trong LƯỢT CHẠY hiện tại của từng tài
    /// khoản — nguồn của dấu tick. Trạng thái của lượt chạy nên chỉ sống trong bộ nhớ (KHÔNG lưu DB) và bị xóa
    /// sạch khi lượt mới bắt đầu. So khớp nhãn không phân biệt hoa/thường. Chỉ ghi/đọc trên UI thread (xem
    /// <see cref="OnShopCheckChanged"/>/<see cref="OnShopListChanged"/> đã marshal qua <see cref="RunOnUi"/>) nên
    /// không cần khóa.</summary>
    private readonly Dictionary<long, HashSet<string>> _shopDaCheck = new();

    /// <summary>Tab "Shops" (ba cột KM | Combo | Flash Sale): shop mà vòng KM/Combo của TỪNG tài khoản đang/vừa
    /// xử — nhãn shop + LOẠI chương trình + có đang chạy hay không. Riêng với <see cref="_shopCheck"/> vì cột tiến
    /// độ chỉ cần biết "shop nào", còn ba ô số cần biết ĐIỀN VÀO Ô NÀO. Chỉ ghi/đọc trên UI thread (xem
    /// <see cref="OnShopProgramChanged"/> đã marshal qua <see cref="RunOnUi"/>) nên không cần khóa.</summary>
    private readonly Dictionary<long, (string ShopLabel, LoaiChuongTrinh Loai, bool DangChay)> _shopChuongTrinh = new();

    /// <summary>Tab "Shops" (cột "Đồng bộ SP"): shop mà bước đồng bộ SP của TỪNG tài khoản đang đọc/đẩy — nhãn shop + có đang chạy hay không. Chỉ ghi/đọc
    /// trên UI thread (xem <see cref="OnShopSpSyncChanged"/> đã marshal qua <see cref="RunOnUi"/>) nên không cần khóa.</summary>
    private readonly Dictionary<long, (string ShopLabel, bool DangChay)> _shopSpSync = new();

    /// <summary>Tab "Shops": NGÀY đang lọc (mặc định hôm nay). Đổi ngày → <see cref="LoadResults"/> nạp lại số
    /// chuẩn bị hàng của ngày đó. DatePicker trả <c>DateTimeOffset?</c> — dùng kiểu KHÔNG null nên xóa trắng lịch
    /// KHÔNG ghi được về đây (giữ giá trị cũ).</summary>
    [ObservableProperty]
    private DateTimeOffset _resultDate = DateTimeOffset.Now;

    /// <summary>Ngày mà ô lọc của tab "Shops" coi là HÔM NAY ở lần dò gần nhất. Dùng để phân biệt "người dùng đang xem
    /// hôm nay" (→ tự chuyển sang ngày mới lúc qua nửa đêm) với "người dùng chủ động chọn ngày cũ để xem lại"
    /// (→ TUYỆT ĐỐI không giật ngày khỏi tay họ). Chỉ đụng trên UI thread (xem <see cref="KiemTraSangNgay"/>).</summary>
    private DateTime _ngayCoiLaHomNay = DateTimeOffset.Now.Date;

    /// <summary>Nhịp dò "đã sang ngày mới chưa" — 60s: đủ nhạy để số của ngày mới hiện gần như tức thì mà gần
    /// như không tốn gì (chỉ so hai <c>DateTime</c>, không đụng DB/hub khi ngày chưa đổi).</summary>
    private static readonly TimeSpan NhipDoSangNgay = TimeSpan.FromSeconds(60);

    /// <summary>Khoảng cách kéo banner lỗi địa chỉ từ Hub khi đang mở tab Shops (lan dismiss/upsert đa máy).</summary>
    private static readonly TimeSpan KhoangSyncPickupAlerts = TimeSpan.FromSeconds(60);

    /// <summary>Đồng hồ dò sang ngày (chạy trên thread nền → callback marshal về UI thread). Dựng ở ctor, dọn ở
    /// <see cref="Dispose"/> (shell gọi khi thoát app — <c>OrdersModuleHost.StopAsync</c>).</summary>
    private readonly System.Threading.Timer _timerSangNgay;

    /// <summary>Đồng hồ kéo Hub pickup-alerts khi tab Shops đang mở + có tài khoản chọn. Dựng ở ctor, dọn ở Dispose.</summary>
    private readonly System.Threading.Timer _timerSyncPickupAlerts;

    /// <summary>0/1 — có một lượt <see cref="SyncAddressAlertsFromHubAsync"/> đang chạy.</summary>
    private int _syncPickupAlertsBusy;

    /// <summary>0/1 — có nơi gọi sync trong lúc đang bận → chạy lại đúng một lượt nữa khi lượt này xong.</summary>
    private int _syncPickupAlertsPending;

    /// <summary>Tab "Shops": các dòng Shop | số Chuẩn bị hàng của NGÀY đang lọc — MỌI shop của tài khoản (kể cả
    /// shop 0 đơn). Dựng lại trong <see cref="LoadResults"/> khi đổi tài khoản chọn / đổi ngày.</summary>
    public ObservableCollection<ShopPrepareRow> ResultRows { get; } = new();

    /// <summary>Banner lỗi địa chỉ đang hiện (mỗi shop một dòng). Độc lập <see cref="ResultDate"/> — chỉ đổi khi
    /// chọn tài khoản / ghi alert / bấm X / kéo Hub.</summary>
    public ObservableCollection<PickupAlertRow> AddressAlertRows { get; } = new();

    /// <summary>TỔNG số đơn "Chuẩn bị hàng" của MỌI shop đang hiện ở tab Shops (ngày đang lọc). Bám ĐÚNG cột
    /// trong lưới: hub áp số của nó vào từng dòng thì tổng này cũng là số hub — không tính riêng một đường khác,
    /// kẻo tổng nói một đằng các dòng nói một nẻo.</summary>
    [ObservableProperty]
    private int _tongChuanBiHang;

    /// <summary>Cộng lại tổng từ chính <see cref="ResultRows"/>. Gọi ở MỌI chỗ vừa dựng lại dòng hoặc vừa gán lại
    /// <see cref="ShopPrepareRow.PreparedCount"/> — hai chỗ đó là toàn bộ đường số đi vào lưới.</summary>
    private void CapNhatTongChuanBiHang()
    {
        var tong = 0;
        foreach (var row in ResultRows)
        {
            tong += row.PreparedCount;
        }
        TongChuanBiHang = tong;
    }

    /// <summary>Tab "Shops": số đang hiện là số CHUNG TOÀN HỆ THỐNG lấy từ Hub (true) hay số CỤC BỘ của riêng máy
    /// này (false — chưa hỏi được Hub / bản chạy không có Hub). Ghi chú cạnh ô lọc ngày bám cờ này để người dùng
    /// biết mình đang xem con số nào. Bật ở <see cref="RefreshHubCountsAsync"/> khi hub trả lời được; hạ ở
    /// <see cref="ApplyHubCounts"/> khi không còn số hub nào áp được cho bối cảnh đang xem.</summary>
    [ObservableProperty]
    private bool _dangDungSoHub;

    /// <summary>Lượt hỏi Hub gần nhất của <see cref="RefreshHubCountsAsync"/> — lượt mới HỦY lượt cũ (khỏi tốn
    /// request cho ngày/tài khoản người dùng đã rời).</summary>
    private System.Threading.CancellationTokenSource? _hubCountsCts;

    /// <summary>Số thứ tự lượt hỏi Hub (chỉ đụng trên UI thread). Kết quả về mang số CŨ thì bỏ — chống lượt chậm
    /// ghi đè kết quả của lượt mới hơn.</summary>
    private int _hubCountsSeq;

    /// <summary>
    /// Số HUB lấy được ở lượt gần nhất (map <c>shop_login → số đơn</c>, khóa KHÔNG phân biệt hoa/thường) kèm bối
    /// cảnh của nó (<see cref="_hubCountsAccountId"/> + <see cref="_hubCountsDay"/>). null = chưa lấy được lần nào.
    /// <para><b>Vì sao phải nhớ:</b> <see cref="LoadResults"/> chạy lại sau MỖI đơn arrange xong
    /// (<see cref="OnPrepareCountChanged"/>) và dựng dòng bằng số CỤC BỘ. Không áp lại map này thì máy chạy SAU
    /// (cục bộ = 0, hub = 2) sẽ thấy số tụt về 0 giữa lượt rồi mới về 2 lúc xong shop — đúng triệu chứng cần sửa.</para>
    /// </summary>
    private IReadOnlyDictionary<string, int>? _hubCounts;

    /// <summary>Tài khoản mà <see cref="_hubCounts"/> thuộc về (chỉ áp khi trùng tài khoản đang mở).</summary>
    private long _hubCountsAccountId;

    /// <summary>Ngày (<c>yyyy-MM-dd</c>) mà <see cref="_hubCounts"/> thuộc về (chỉ áp khi trùng ngày đang lọc).</summary>
    private string? _hubCountsDay;

    /// <summary>Đổi NGÀY lọc ở tab "Shops" → nạp lại số chuẩn bị hàng của ngày mới (cục bộ trước, hub sau).</summary>
    partial void OnResultDateChanged(DateTimeOffset value)
    {
        LoadResults();
        _ = RefreshHubCountsAsync();
    }

    /// <summary>
    /// Quy tắc TỰ kéo ô ngày tab "Shops" sang ngày mới — hàm THUẦN (không đụng state, test được; đừng test
    /// bằng cách chờ timer). <paramref name="dangXem"/> = ngày ô lọc đang hiển thị, <paramref name="coiLaHomNay"/>
    /// = ngày mà lần dò TRƯỚC coi là hôm nay, <paramref name="homNay"/> = ngày của đồng hồ máy lúc dò.
    /// <list type="bullet">
    /// <item>Ngày chưa sang (<c>homNay == coiLaHomNay</c>) → không làm gì.</item>
    /// <item>Ngày đã sang và người dùng đang xem đúng "hôm nay (cũ)" → CHUYỂN sang <paramref name="homNay"/>.</item>
    /// <item>Ngày đã sang nhưng người dùng đang mở một ngày CŨ để đối chiếu → KHÔNG chuyển (giật ngày khỏi tay
    /// họ còn tệ hơn chính lỗi đang sửa). Mốc "coi là hôm nay" vẫn phải cập nhật ở bên gọi.</item>
    /// </list>
    /// Đồng hồ bị chỉnh LÙI (<c>homNay &lt; coiLaHomNay</c>) xử y hệt: đi theo đồng hồ máy, chuyển ĐÚNG MỘT lần
    /// rồi thôi — bên gọi cập nhật mốc ngay nên lần dò kế đã bằng nhau, không có vòng đổi qua đổi lại.
    /// </summary>
    public static (bool Chuyen, DateTime NgayMoi) QuyetDinhSangNgay(
        DateTime dangXem, DateTime coiLaHomNay, DateTime homNay)
    {
        var xem = dangXem.Date;
        var moc = coiLaHomNay.Date;
        var nay = homNay.Date;

        var chuyen = nay != moc && xem == moc;
        return (chuyen, chuyen ? nay : xem);
    }

    /// <summary>
    /// Dò sang ngày rồi áp kết quả của <see cref="QuyetDinhSangNgay"/>: kéo <see cref="ResultDate"/> sang
    /// <paramref name="homNay"/> khi người dùng đang xem "hôm nay", và LUÔN cập nhật mốc
    /// <see cref="_ngayCoiLaHomNay"/> (kể cả nhánh không chuyển — không thì hôm sau lần dò kế lại hiểu nhầm ngày
    /// người dùng chọn là "hôm nay").
    /// <para>Trả <c>true</c> khi ĐÃ đổi <see cref="ResultDate"/> — bên gọi biết lưới vừa được nạp lại rồi (setter
    /// kích <see cref="OnResultDateChanged"/> → <see cref="LoadResults"/> + <see cref="RefreshHubCountsAsync"/>)
    /// nên KHÔNG gọi lại tay, kẻo nạp hai lần và tốn thừa một lượt hỏi hub qua tunnel.</para>
    /// Nhận <paramref name="homNay"/> từ bên gọi (thay vì tự đọc đồng hồ) để test mô phỏng được lúc qua nửa đêm.
    /// Chỉ chạy trên UI thread (mọi bên gọi đã marshal qua <see cref="RunOnUi"/>).
    /// </summary>
    internal bool KiemTraSangNgay(DateTime homNay)
    {
        var nay = homNay.Date;
        if (nay == _ngayCoiLaHomNay)
        {
            return false; // chưa sang ngày → đường nóng, không đụng gì
        }

        var (chuyen, ngayMoi) = QuyetDinhSangNgay(ResultDate.Date, _ngayCoiLaHomNay, nay);

        // Cập nhật mốc TRƯỚC khi gán ResultDate: setter chạy ĐỒNG BỘ (LoadResults + có thể kéo theo sự kiện
        // khác), mọi đường chạy sau đó phải thấy mốc đã đúng ngày mới.
        _ngayCoiLaHomNay = nay;

        if (!chuyen)
        {
            return false; // người dùng đang mở ngày cũ để đối chiếu → KHÔNG giật ngày khỏi tay họ
        }

        // Gán mới KÍCH OnResultDateChanged (tự nạp lưới + hỏi hub) — cố ý không gọi LoadResults() ở đây.
        ResultDate = new DateTimeOffset(ngayMoi, DateTimeOffset.Now.Offset);
        return true;
    }

    /// <summary>Một nhịp của <see cref="_timerSangNgay"/> (THREAD NỀN) → marshal về UI thread rồi dò sang ngày.
    /// Nuốt lỗi: ngoại lệ lọt ra khỏi callback <see cref="System.Threading.Timer"/> sẽ GIẾT tiến trình, mà nhịp
    /// này chỉ là tiện ích (vd đang tắt app, không có dispatcher) — bỏ một nhịp thì nhịp sau dò lại.</summary>
    private void NhipSangNgay()
    {
        try
        {
            RunOnUi(() => KiemTraSangNgay(DateTimeOffset.Now.Date));

            // Cùng nhịp 60 giây, kiểm luôn LỊCH KM TỰ ĐỘNG. Dùng chung đồng hồ thay vì dựng cái thứ hai: hai
            // đồng hồ 60 giây trên cùng một VM là hai chỗ phải nhớ dọn khi thoát app, quên một cái thì VM bị giữ
            // lại (rò bộ nhớ) — lỗi im lặng đúng kiểu khó lần.
            //
            // ⚠ `_ = NhipLichKmAsync(...)` TRẦN là một task KHÔNG AI QUAN SÁT: ngoại lệ trong lượt KM tự động
            // (cả vòng 12 shop chạy lúc 2h sáng) sẽ rơi vào TaskScheduler.UnobservedTaskException — không nhật
            // ký, không dấu vết, người dùng chỉ thấy "đêm qua KM không chạy". Bọc lại để lỗi RA NHẬT KÝ.
            RunOnUi(() => _ = ChayNhipLichKmAsync(DateTime.Now));
        }
        catch
        {
            // bỏ nhịp này
        }
    }

    /// <summary>Đồng hồ đọc LẠI cho KM/Combo sau khi nhịp flash chạy xong — production đọc <c>DateTime.Now</c>;
    /// test rót mốc cố định để đo được "KM nhận đồng hồ tươi, không phải <c>bayGio</c> cũ" mà không phải chờ
    /// một gói flash thật chạy hàng giờ. Xem khối "ĐỌC LẠI ĐỒNG HỒ" trong <see cref="ChayNhipLichKmAsync"/>.</summary>
    internal Func<DateTime> DongHoNhipLich { get; set; } = () => DateTime.Now;

    /// <summary>CHỖ NỐI TEST: ghi lại mốc mà <c>NhipLichKmAsync</c>/<c>NhipLichComboAsync</c> THẬT SỰ nhận
    /// ("KM"/"Combo", mốc). Đo giá trị chảy xuống hai nhịp, không đếm số lần đọc đồng hồ — phép đếm vẫn xanh khi
    /// đọc xong rồi vứt (phản biện 04/09/2026, VỪA-E).</summary>
    internal Action<string, DateTime>? MocNhipDaNhanChoTest { get; set; }

    /// <summary>
    /// Bọc ba nhịp lịch tự động: ngoại lệ ĐI RA NHẬT KÝ thay vì chìm vào một task không ai await.
    /// <para>Không ném lại: đây là một nhịp đồng hồ nền, ném ra là không ai bắt.</para>
    ///
    /// <para><b>⚠ THỨ TỰ LÀ FLASH → KM → COMBO, và đó là một QUYẾT ĐỊNH</b> (người dùng chốt 03/09/2026:
    /// <i>"ưu tiên flash sale, nếu flash sale đang chạy, không chạy các flow khác"</i>). Ba nhịp gọi NỐI ĐUÔI
    /// trong cùng một tick, và mỗi nhịp lùi khi <c>_bridgeRunning</c> hoặc khi một cờ vòng khác đang bật — nên
    /// nhịp gọi TRƯỚC là nhịp thắng khi hai vòng cùng tới hạn trong một tick.
    /// <para>Khung flash nay là CẢ NGÀY [0,23) (01/09/2026) nên nó TRÙM hai khung kia (02–04h và 06–08h): với
    /// thứ tự cũ (KM → Combo → Flash) thì mọi đêm KM tới hạn đều đẩy gói flash của tick đó sang tick sau, tức
    /// đúng chiều ngược với ưu tiên người dùng vừa chốt. Đổi lại thứ tự là đủ; không cần cờ mới.</para></para>
    /// </summary>
    internal async Task ChayNhipLichKmAsync(DateTime bayGio)
    {
        try
        {
            // KM & Combo ĐI TRƯỚC — người dùng chốt 08/09/2026: KM và Combo chạy 3 ngày 1 lần trong khung
            // 01:00–04:00 nên được ưu tiên chạy trước, không để Flash Sale chiếm cầu nối.
            await NhipLichKmAsync(bayGio);
            var bayGioCombo = DongHoNhipLich();
            await NhipLichComboAsync(bayGioCombo);
            var bayGioFlash = DongHoNhipLich();
            await NhipLichFlashAsync(bayGioFlash);
        }
        catch (System.OperationCanceledException)
        {
            // Lượt bị huỷ (người dùng bấm Dừng / thoát app) — không phải lỗi.
        }
        catch (Exception ex)
        {
            try { _services.Log.Append(BatchLogSource, "Lịch KM tự động LỖI: " + ex.ToString()); }
            catch { /* ghi log mà cũng hỏng thì thôi — không được làm chết nhịp đồng hồ */ }
        }
    }

    /// <summary>
    /// Dựng lại <see cref="ResultRows"/> cho tab "Shops": MỌI shop của tài khoản đang chọn (từ
    /// <c>account_shops</c>) LEFT JOIN số đơn chuẩn bị hàng của <see cref="ResultDate"/> (từ <c>prepare_daily</c>) —
    /// shop không có đơn trong ngày → 0. Shop CÓ đơn trong ngày nhưng CHƯA có trong danh sách shop (lỡ đọc shop-list)
    /// → vẫn thêm để không sót. Chưa chọn tài khoản → lưới rỗng. Chạy trên UI thread (gọi từ setter/OnSelectedRowChanged).
    /// </summary>
    private void LoadResults()
    {
        // Bối cảnh vừa đổi (chọn tài khoản khác / đổi ngày lọc) → QUÊN số hub của bối cảnh cũ, kẻo áp nhầm.
        ClearHubCountsIfContextChanged();

        ResultRows.Clear();
        if (SelectedRow?.Id is not long accountId)
        {
            DangDungSoHub = false;
            CapNhatTongChuanBiHang();   // lưới rỗng → tổng phải về 0, đừng giữ số của tài khoản vừa xem
            LoadAddressAlertsFromLocal(); // clear banners khi bỏ chọn
            return;
        }

        var day = ResultDayKey;
        var shops = _services.Results.GetShops(accountId);
        var counts = _services.Results.GetPreparedByDay(accountId, day);
        var productCounts = _services.Results.GetProductCounts(accountId);
        // MỘT lượt đọc cho cả tài khoản (y khuôn GetPreparedByDay) — hàm này chạy lại sau MỖI đơn arrange xong,
        // truy vấn theo từng dòng lưới là 12 lượt đọc mỗi đơn.
        var soSp = _services.Results.GetChuongTrinhByDay(accountId, day);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (shopLogin, shopName) in shops)
        {
            seen.Add(shopLogin);
            var name = string.IsNullOrWhiteSpace(shopName) ? shopLogin : shopName;
            var (pCount, pLimit) = productCounts.GetValueOrDefault(shopLogin);
            ResultRows.Add(new ShopPrepareRow(name, shopLogin, counts.GetValueOrDefault(shopLogin, 0),
                SoSanPhamCua(soSp, shopLogin, LoaiChuongTrinh.ChuongTrinhShop),
                SoSanPhamCua(soSp, shopLogin, LoaiChuongTrinh.Combo),
                SoSanPhamCua(soSp, shopLogin, LoaiChuongTrinh.FlashSale),
                pCount, pLimit));
        }

        // Shop có đơn nhưng chưa nằm trong account_shops → UNION thêm (nhãn = chính shop_login) để không sót đếm.
        foreach (var kv in counts)
        {
            if (!seen.Contains(kv.Key))
            {
                var (pCount, pLimit) = productCounts.GetValueOrDefault(kv.Key);
                ResultRows.Add(new ShopPrepareRow(kv.Key, kv.Key, kv.Value,
                    SoSanPhamCua(soSp, kv.Key, LoaiChuongTrinh.ChuongTrinhShop),
                    SoSanPhamCua(soSp, kv.Key, LoaiChuongTrinh.Combo),
                    SoSanPhamCua(soSp, kv.Key, LoaiChuongTrinh.FlashSale),
                    pCount, pLimit));
            }
        }

        if (!_shopDaCheck.ContainsKey(accountId))
        {
            KhoiPhucShopDaCheckNeuCo(accountId);
        }

        // Dòng vừa dựng lại là dòng MỚI (cờ tiến độ về mặc định) → áp lại tick/vòng quay. Bắt buộc: hàm này chạy
        // sau MỖI đơn chuẩn bị xong (PrepareCountChanged), thiếu bước này là tick nhấp nháy/biến mất khi đang chạy.
        ApplyShopCheckFlags();
        // Cùng lý do, cho chữ "đang chạy…" của ba cột chương trình: bỏ lượt này là chữ đó nhấp nháy rồi biến mất
        // giữa lượt chạy.
        ApplyShopProgramFlags();
        ApplyAddressErrorFlags();
        // Cột "Đồng bộ SP": đọc lại DB (mốc / lỗi / yêu cầu chờ) + chữ "đang đồng bộ…" của phiên. Cùng lý do với hai dòng trên: lưới dựng lại sau MỖI đơn.
        ApplySpSyncFlags(accountId);

        // Số vừa dựng ở trên là số CỤC BỘ → áp ĐÈ lại số HUB đã lấy được (nếu còn đúng bối cảnh). Bắt buộc vì
        // cùng lý do với ApplyShopCheckFlags: hàm này chạy sau MỖI đơn, thiếu bước này là số nhảy về số của máy.
        ApplyHubCounts();
    }

    /// <summary>
    /// Gắn cột "Đồng bộ SP" lên các dòng đang hiển thị: mốc / lỗi / "chờ lượt" từ <c>account_shops</c> (khóa <c>shop_login</c>), "đang đồng bộ…" từ
    /// phiên (<see cref="_shopSpSync"/>). Chạy trên UI thread. Dòng chỉ có trong "shop có đơn mà chưa nằm account_shops" thì không có dữ liệu → <c>—</c>.
    /// </summary>
    private void ApplySpSyncFlags(long accountId)
    {
        Dictionary<string, XuLyDonShopee.Core.Data.TrangThaiDongBoSp> theoShop;
        try
        {
            theoShop = _services.Results.GetDongBoSpTheoTaiKhoan(accountId)
                .GroupBy(s => s.ShopLogin, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        }
        catch
        {
            return; // cột phụ: đọc DB hỏng thì để nguyên (không được làm hỏng việc dựng lưới)
        }

        // Đọc DẦN: tiến độ lượt dở của MỌI shop + phanh của tài khoản (một lần cho cả lưới); số SP nghi vấn chưa kết luận chỉ đọc cho shop đang ở pha đối chiếu.
        Dictionary<string, XuLyDonShopee.Core.Data.TienDoDocDan> tienDo;
        XuLyDonShopee.Core.Data.PhanhSp? phanh;
        try
        {
            tienDo = _services.Results.GetTienDoDocDanTheoTaiKhoan(accountId).ToDictionary(t => t.ShopLogin, StringComparer.Ordinal);
            phanh = _services.Results.GetPhanh(accountId);
        }
        catch
        {
            return;
        }

        var tran = _services.Settings.GetSpTrangMoiLuot();
        var coState = _shopSpSync.TryGetValue(accountId, out var state);
        var laSubaccount = _services.Accounts.GetById(accountId)?.KieuDangNhap == XuLyDonShopee.Core.Models.KieuDangNhap.Subaccount;
        foreach (var row in ResultRows)
        {
            theoShop.TryGetValue(row.ShopLogin, out var d);
            row.DangNapSp = true;
            try { row.SpBat = d?.SpBat ?? false; }
            finally { row.DangNapSp = false; }
            row.SpCoTienDo = tienDo.TryGetValue(row.ShopLogin, out var td);
            row.SpPha = td?.Pha;
            row.SpTong = (td?.TotalLive ?? 0) + (td?.TotalDraft ?? 0);
            row.SpDaThay = td is null ? 0 : _services.Results.DemDaThay(accountId, row.ShopLogin);
            row.SpNghiVanConLai = td is { Pha: "doi-chieu" } ? _services.Results.GetNghiVan(accountId, row.ShopLogin).Count(n => n.KetLuan is null) : 0;
            row.SpSoGhe = td?.SoGhe ?? 0;
            row.SpSoTrang = td?.SoTrang ?? 0;
            row.SpTrangMoiLuot = XuLyDonShopee.Core.Services.DocDanSp.TrangHieuLuc(phanh, tran);
            row.SpChanToi = phanh?.ChanToiUtc;
            row.SpChanLyDo = phanh?.LyDo;
            row.SpBatDoi = DoiSpBatCuaDong;
            row.SpSyncAt = d?.SpSyncAt;
            row.SpLoi = d?.SpSyncLoi;
            row.SpChoLuot = d?.SpYeuCau is not null;
            row.SpYeuCauLuc = d?.SpYeuCauLuc;
            // T5: đã đồng bộ được, chưa ghép (Hub chưa báo ghép / chưa tự ghép) và tên không khớp ⇒ "chưa ghép". Tên đang so: nhãn đăng nhập; subaccount thêm tên hiển thị
            // (vào thẳng KHÔNG so tên hiển thị — nó chính là shop_info.name đã đọc).
            // U3: "chưa ghép" = đã đồng bộ được (sp_sync_at + sp_shop_id) và chưa có cờ đã-ghép — BẤT KỂ tên khớp hay không (tên khớp mà chưa ghép được cũng cần người dùng biết).
            row.SpChuaGhep = d is { SpSyncAt: not null, SpShopId: not null, SpDaTuGhep: false };
            row.SpTenKhop = d?.SpTenKhop ?? false;
            row.SpShopTen = d?.SpShopTen;
            row.SpShopId = d?.SpShopId;
            row.SpTenDangSo = $"nhãn đăng nhập \"{row.ShopLogin}\""
                              + (laSubaccount && !string.IsNullOrWhiteSpace(d?.ShopName) && !string.Equals(d.ShopName, row.ShopLogin, StringComparison.Ordinal)
                                  ? $" hoặc tên hiển thị \"{d.ShopName}\" (nếu duy nhất)"
                                  : string.Empty);
            row.SpDangDongBo = coState && state.DangChay && MatchesShopLabel(row, state.ShopLabel);
        }

        CapNhatSpTatCaTick();
    }

    /// <summary>
    /// Bước "Đồng bộ SP" của một shop vừa BẮT ĐẦU / XONG / ĐỔI trạng thái trong DB. Nhớ cho MỌI tài khoản, chỉ vẽ lại khi đúng tài khoản đang mở.
    /// Từ THREAD NỀN của phiên → marshal về UI thread trước khi đụng <c>ResultRows</c>.
    /// </summary>
    private void OnShopSpSyncChanged(long accountId, string shopLabel, bool dangChay) => RunOnUi(() =>
    {
        if (string.IsNullOrWhiteSpace(shopLabel))
        {
            return;
        }

        _shopSpSync[accountId] = (shopLabel, dangChay);
        if (SelectedRow?.Id == accountId)
        {
            LoadResults();
        }
    });

    /// <summary>
    /// Số sản phẩm của MỘT ô (shop × loại chương trình) trong ngày đang lọc — <c>null</c> khi map KHÔNG có khóa
    /// đó, tức hôm đó shop này KHÔNG chạy loại này (ô hiện <c>—</c>). Dòng có số 0 vẫn trả về 0, không phải null:
    /// đó là ca "đã chạy mà không tạo được sản phẩm nào". Xem <c>ResultsRepository.GetChuongTrinhByDay</c>.
    /// </summary>
    private static int? SoSanPhamCua(
        Dictionary<(string ShopLogin, LoaiChuongTrinh Loai), int> map, string shopLogin, LoaiChuongTrinh loai)
        => map.TryGetValue((shopLogin, loai), out var so) ? so : null;

    /// <summary>
    /// Áp cờ <see cref="ShopPrepareRow.LoaiDangChay"/> lên các dòng đang hiển thị theo shop mà vòng KM/Combo của
    /// TÀI KHOẢN ĐANG MỞ đang xử. Không có tài khoản đang mở / tài khoản đó chưa chạy chương trình nào / lượt đã
    /// xong shop → xóa sạch cờ (mọi dòng về <c>null</c>). Chạy trên UI thread.
    /// <para>Khớp nhãn bằng chính <see cref="MatchesShopLabel"/> của cột tiến độ — một quy tắc so khớp cho cả hai
    /// đường, đã lo hoa/thường + khoảng trắng thừa.</para>
    /// </summary>
    private void ApplyShopProgramFlags()
    {
        (string ShopLabel, LoaiChuongTrinh Loai, bool DangChay) state = default;
        var hasState = false;
        if (SelectedRow?.Id is long accountId)
        {
            hasState = _shopChuongTrinh.TryGetValue(accountId, out state);
        }

        foreach (var row in ResultRows)
        {
            row.LoaiDangChay = hasState && state.DangChay && MatchesShopLabel(row, state.ShopLabel)
                ? state.Loai
                : null;
        }
    }

    /// <summary>
    /// Vòng KM/Combo vừa BẮT ĐẦU (<paramref name="dangChay"/> = true) hoặc XONG (false) việc tạo chương trình
    /// <paramref name="loai"/> cho shop <paramref name="shopLabel"/> của tài khoản <paramref name="accountId"/>.
    /// <list type="bullet">
    /// <item>bắt đầu → ĐÚNG ô của loại đó trên ĐÚNG một dòng hiện chữ "đang chạy…"; hai ô kia không đổi;</item>
    /// <item>xong → tắt chữ đó rồi nạp lại lưới để ô hiện SỐ vừa ghi vào <c>km_program_daily</c>.</item>
    /// </list>
    /// Nhớ cho MỌI tài khoản nhưng chỉ vẽ lại lưới khi đúng tài khoản đang mở. Sự kiện đến từ THREAD NỀN của
    /// phiên → marshal về UI thread trước khi đụng <c>ResultRows</c>.
    /// <para>Số KHÔNG lấy từ <paramref name="soSanPham"/> mà đọc lại từ DB qua <see cref="LoadResults"/>: dòng DB
    /// là chỗ CỘNG DỒN, nên gán thẳng số của lượt này sẽ nuốt mất số của lượt trước trong cùng ngày.</para>
    /// </summary>
    private void OnShopProgramChanged(
        long accountId, string shopLabel, LoaiChuongTrinh loai, bool dangChay, int soSanPham) => RunOnUi(() =>
    {
        if (string.IsNullOrWhiteSpace(shopLabel))
        {
            return;
        }

        if (dangChay)
        {
            _shopChuongTrinh[accountId] = (shopLabel, loai, true);
        }
        else
        {
            // Xong shop: GIỮ nhãn + loại đang nhớ (để không dòng nào còn chữ "đang chạy…"), chỉ hạ cờ.
            _shopChuongTrinh[accountId] = (shopLabel, loai, false);
        }

        if (SelectedRow?.Id != accountId)
        {
            return;
        }

        if (dangChay)
        {
            ApplyShopProgramFlags();  // DB chưa đổi → khỏi dựng lại cả lưới
        }
        else
        {
            LoadResults();            // số vừa ghi DB → dựng lại dòng (đã kèm ApplyShopProgramFlags)
        }
    });

    /// <summary>
    /// Gắn <see cref="ShopPrepareRow.CoLoiDiaChi"/> theo banner lỗi địa chỉ còn active của tài khoản đang mở.
    /// Gọi sau LoadResults / sau nạp banner / sau dismiss X.
    /// </summary>
    private void ApplyAddressErrorFlags()
    {
        HashSet<string>? alertShops = null;
        if (SelectedRow?.Id is long accountId)
        {
            try
            {
                alertShops = new HashSet<string>(
                    _services.PickupAlerts.ListActive(accountId).Select(a => a.ShopLogin),
                    StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                // Best-effort: DB lỗi thì không gắn cờ X — banner vẫn hiện từ AddressAlertRows nếu đã nạp được.
            }
        }

        foreach (var row in ResultRows)
        {
            row.CoLoiDiaChi = alertShops is not null && alertShops.Contains(row.ShopLogin);
        }
    }

    /// <summary>Ngày đang lọc ở tab "Shops" dưới dạng KHÓA <c>yyyy-MM-dd</c> — dùng chung cho <c>prepare_daily</c>,
    /// câu hỏi gửi hub và bộ nhớ <see cref="_hubCountsDay"/> (một chỗ định dạng, không lệch nhau).</summary>
    private string ResultDayKey
        => ResultDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Áp map hub đã nhớ (<see cref="_hubCounts"/>) lên <see cref="ResultRows"/> khi nó còn ĐÚNG tài khoản đang mở
    /// + ĐÚNG ngày đang lọc: shop KHÔNG có trong map → <b>0</b> (hub là nguồn sự thật, không phải "không biết").
    /// Giữ nguyên <see cref="DangDungSoHub"/> ở nhánh áp được (cờ do <see cref="RefreshHubCountsAsync"/> quyết);
    /// không có map / lệch bối cảnh → để nguyên số cục bộ và hạ cờ. Chạy trên UI thread.
    /// </summary>
    private void ApplyHubCounts()
    {
        if (_hubCounts is not { } map
            || SelectedRow?.Id != _hubCountsAccountId
            || !string.Equals(_hubCountsDay, ResultDayKey, StringComparison.Ordinal))
        {
            DangDungSoHub = false;
            CapNhatTongChuanBiHang();   // giữ số cục bộ vừa dựng ở LoadResults → tổng phải khớp lại
            return;
        }

        foreach (var row in ResultRows)
        {
            row.PreparedCount = map.TryGetValue(row.ShopLogin.Trim(), out var soDon) ? soDon : 0;
        }
        CapNhatTongChuanBiHang();
    }

    /// <summary>Quên map hub đã nhớ khi bối cảnh KHÔNG còn khớp (đổi tài khoản / đổi ngày lọc / bỏ chọn). Chỉ dọn
    /// khi thật sự lệch — chọn lại ĐÚNG tài khoản đang xem thì giữ map, khỏi nháy về số cục bộ rồi mới về số hub.</summary>
    private void ClearHubCountsIfContextChanged()
    {
        if (_hubCounts is null)
        {
            return;
        }
        if (SelectedRow?.Id != _hubCountsAccountId
            || !string.Equals(_hubCountsDay, ResultDayKey, StringComparison.Ordinal))
        {
            _hubCounts = null;
            _hubCountsAccountId = 0;
            _hubCountsDay = null;
        }
    }

    /// <summary>
    /// Hỏi HUB số đơn "chuẩn bị hàng" CHUNG TOÀN HỆ THỐNG của ngày đang lọc rồi đổ vào lưới — hub đếm từ bảng đơn
    /// nên máy A chạy trước, máy B chạy sau vẫn thấy CÙNG một con số.
    /// <list type="bullet">
    /// <item>Có kết quả → NHỚ map (<see cref="_hubCounts"/>) rồi gán lại <see cref="ShopPrepareRow.PreparedCount"/>;
    /// shop KHÔNG có trong map → <b>0</b> (hub là nguồn sự thật, không phải "không biết").
    /// <see cref="DangDungSoHub"/> = true.</item>
    /// <item>Trả <c>null</c> (chưa kết nối / hub lỗi / hook chưa rót) → KHÔNG đụng lưới, chỉ hạ
    /// <see cref="DangDungSoHub"/>. Map đã nhớ được GIỮ (xem chú thích trong thân hàm).</item>
    /// </list>
    /// Gọi ở ĐÚNG 4 mốc (chọn tài khoản · đổi ngày lọc · phiên đọc xong danh sách shop · xong MỘT shop) — KHÔNG
    /// gọi theo từng đơn (<see cref="OnPrepareCountChanged"/>) kẻo spam hub. Chạy nền; kết quả marshal về UI thread
    /// và chỉ áp khi vẫn là lượt MỚI NHẤT (xem <see cref="_hubCountsSeq"/>) và bối cảnh chưa đổi.
    /// </summary>
    public async Task RefreshHubCountsAsync()
    {
        if (_services.QueryPrepareStats is not { } hook)
        {
            return; // bản chạy KHÔNG có hub (hook chưa rót) → giữ nguyên hành vi cũ, số của máy
        }
        if (SelectedRow?.Id is not long accountId)
        {
            return; // chưa chọn tài khoản → lưới rỗng, khỏi phiền hub
        }

        var day = ResultDayKey;

        // Lượt MỚI hủy lượt CŨ + tăng số thứ tự. Cả hai chỉ đụng ở đây (trước await) nên vẫn trên UI thread.
        var cts = new System.Threading.CancellationTokenSource();
        var truoc = _hubCountsCts;
        _hubCountsCts = cts;
        if (truoc is not null)
        {
            try { truoc.Cancel(); } catch { /* lượt cũ đã xong/đã dispose */ }
            truoc.Dispose();
        }
        var seq = ++_hubCountsSeq;

        IReadOnlyDictionary<string, int>? map;
        try
        {
            map = await hook(day, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // lượt sau đã đè lượt này → bỏ hẳn, KHÔNG đụng lưới
        }
        catch
        {
            map = null; // hub lỗi ngoài dự kiến → coi như "không hỏi được", giữ số cục bộ
        }

        RunOnUi(() =>
        {
            if (seq != _hubCountsSeq)
            {
                return; // đã có lượt mới hơn → không để kết quả cũ ghi đè kết quả mới
            }
            if (SelectedRow?.Id != accountId || !string.Equals(ResultDayKey, day, StringComparison.Ordinal))
            {
                return; // người dùng đã đổi tài khoản / đổi ngày trong lúc chờ → kết quả không còn đúng lưới
            }

            if (map is null)
            {
                // KHÔNG hỏi được hub → giữ số đang hiện + ghi chú cho người dùng biết. CỐ Ý không xoá
                // _hubCounts: hub chớp tắt giữa lượt mà quên số đã lấy thì lượt LoadResults kế lại kéo lưới
                // về số cục bộ (0 trên máy chạy sau) — đúng cái đang phải sửa.
                DangDungSoHub = false;
                return;
            }

            // Nhớ lại để LoadResults (chạy sau MỖI đơn) áp đè lên số cục bộ, khỏi nhảy số giữa lượt.
            // Khóa chuẩn hóa KHÔNG phân biệt hoa/thường ngay tại đây — không tin comparer của bên gọi.
            _hubCounts = ChuanHoaKhoaShop(map);
            _hubCountsAccountId = accountId;
            _hubCountsDay = day;
            DangDungSoHub = true;
            ApplyHubCounts();
        });
    }

    /// <summary>
    /// Dựng lại map hub thành từ điển khóa <see cref="StringComparer.OrdinalIgnoreCase"/> (khóa đã Trim). Nhãn shop
    /// giữa <c>account_shops</c> của máy và <c>shops.username</c> trên hub có thể lệch HOA/thường; tra theo
    /// <see cref="StringComparer.Ordinal"/> sẽ ra 0 một cách LẶNG (không lỗi, không log) — loại sai khó phát hiện
    /// nhất. Cùng quy tắc so khớp với <see cref="MatchesShopLabel"/>.
    /// <para>Khóa trùng nhau sau khi bỏ hoa/thường → CỘNG DỒN, không phải "bản sau thắng": hai dòng hub lệch
    /// HOA/thường là CÙNG một shop vật lý bị tách đôi, lấy mỗi bản sau là MẤT số của bản kia. Vẫn giữ phép cộng
    /// này kể cả khi hub đã gộp shop trùng — client có thể đang nói chuyện với hub chưa nâng cấp.</para>
    /// </summary>
    private static Dictionary<string, int> ChuanHoaKhoaShop(IReadOnlyDictionary<string, int> map)
    {
        var chuan = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key))
            {
                var khoa = kv.Key.Trim();
                chuan.TryGetValue(khoa, out var dangCo);
                chuan[khoa] = dangCo + kv.Value;
            }
        }
        return chuan;
    }

    /// <summary>
    /// Áp cờ cột tiến độ (<see cref="ShopPrepareRow.IsChecking"/>/<see cref="ShopPrepareRow.DaKiemTra"/>) lên các
    /// dòng đang hiển thị theo shop mà phiên của TÀI KHOẢN ĐANG MỞ đang check + tập shop đã check xong lượt này.
    /// Không có tài khoản đang mở / tài khoản đó chưa chạy shop nào → xóa sạch cờ. Chạy trên UI thread.
    /// </summary>
    private void ApplyShopCheckFlags()
    {
        (string ShopLabel, bool IsChecking) state = default;
        HashSet<string>? daCheck = null;
        var hasState = false;
        if (SelectedRow?.Id is long accountId)
        {
            hasState = _shopCheck.TryGetValue(accountId, out state);
            _shopDaCheck.TryGetValue(accountId, out daCheck);
        }

        foreach (var row in ResultRows)
        {
            var current = hasState && MatchesShopLabel(row, state.ShopLabel);
            row.IsChecking = current && state.IsChecking;
            row.DaKiemTra = DaKiemTraShop(daCheck, row);
        }
    }

    /// <summary>
    /// Dòng lưới có nằm trong tập shop ĐÃ kiểm tra xong của lượt chạy (<paramref name="daCheck"/>) không. Phải
    /// DUYỆT tập rồi khớp bằng <see cref="MatchesShopLabel"/> (không tra khóa trực tiếp): nhãn phiên gửi về có thể
    /// lệch hoa/thường - khoảng trắng so với <c>account_shops</c>, và dòng lưới còn khớp được qua tên hiển thị.
    /// Tài khoản chưa có tập nào → false cho mọi dòng.
    /// </summary>
    private static bool DaKiemTraShop(HashSet<string>? daCheck, ShopPrepareRow row)
    {
        if (daCheck is null)
        {
            return false;
        }

        foreach (var label in daCheck)
        {
            if (MatchesShopLabel(row, label))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Dòng lưới có ứng với nhãn shop <paramref name="label"/> phiên báo về không. Nhãn phiên gửi là KHÓA shop
    /// (<c>LoginName</c>, rỗng thì <c>ShopName</c>) nên khớp <see cref="ShopPrepareRow.ShopLogin"/> là chính; vẫn
    /// nhận cả <see cref="ShopPrepareRow.ShopName"/> phòng dữ liệu cũ lưu lệch. So sánh bỏ khoảng trắng thừa +
    /// KHÔNG phân biệt hoa/thường (nhãn từ phiên và tên trong <c>account_shops</c> có thể lệch hoa/thường).
    /// </summary>
    private static bool MatchesShopLabel(ShopPrepareRow row, string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        return Same(row.ShopLogin, label) || Same(row.ShopName, label);

        static bool Same(string? a, string? b)
            => !string.IsNullOrWhiteSpace(a)
               && string.Equals(a.Trim(), b!.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Phiên vừa đọc được danh sách shop của một tài khoản → dựng lại lưới tab "Shops" nếu ĐÚNG tài khoản
    /// đang mở. KHÔNG lọc theo ngày (khác <see cref="OnPrepareCountChanged"/>): danh sách shop không phụ thuộc
    /// ngày, xem ngày cũ vẫn phải thấy đủ shop.
    /// <para>Cũng là mốc RESET dấu tick — <b>nhưng CHỈ khi <paramref name="luotChayMoi"/></b>: đọc xong danh sách
    /// shop vì một lượt chạy sắp lặp qua từng shop thì xóa tập shop "đã kiểm tra" để lượt mới không kế thừa tick
    /// của lượt trước. Nút "Mở list shop" cũng đọc danh sách y hệt nhưng DỪNG luôn tại đó (không chạy shop nào)
    /// nên truyền <c>false</c>: coi nó là lượt mới thì vừa bấm một nút "chỉ xem" là mất sạch tick của cả 12
    /// shop, âm thầm.</para>
    /// </summary>
    private void OnShopListChanged(long accountId, bool luotChayMoi) => RunOnUi(() =>
    {
        if (luotChayMoi)
        {
            _shopDaCheck.Remove(accountId);
            KhoiPhucShopDaCheckNeuCo(accountId);
        }

        // Phiên vừa ghim shop (lần đầu) / vừa đọc lại shop: dòng "Shop đã lưu" của form phải theo ngay, không đợi chọn lại tài khoản.
        if (_editingId == accountId)
        {
            NapShopDaLuu();
        }

        if (SelectedRow is not null && SelectedRow.Id == accountId)
        {
            LoadResults();
            _ = RefreshHubCountsAsync(); // lượt chạy mới bắt đầu → xin số chung mới nhất từ hub
        }
    });

    /// <summary>
    /// Khôi phục tập shop "đã kiểm tra" (<see cref="_shopDaCheck"/>) từ DB nếu tài khoản đang có mốc
    /// <c>last_checked_shop_login</c> dở dang: nạp tất cả các shop từ đầu danh sách cho đến shop mốc.
    /// </summary>
    internal void KhoiPhucShopDaCheckNeuCo(long accountId)
    {
        var lastChecked = _services.Accounts.GetLastCheckedShop(accountId);
        if (string.IsNullOrWhiteSpace(lastChecked))
        {
            return;
        }

        var shops = _services.Results.GetShops(accountId);
        var daCheck = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (shopLogin, shopName) in shops)
        {
            daCheck.Add(shopLogin);
            if (string.Equals(shopLogin, lastChecked, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(shopName) && string.Equals(shopName, lastChecked, StringComparison.OrdinalIgnoreCase)))
            {
                break;
            }
        }

        if (daCheck.Count > 0)
        {
            _shopDaCheck[accountId] = daCheck;
        }
    }

    /// <summary>
    /// Số "chuẩn bị hàng" của một tài khoản vừa tăng → nạp lại lưới tab "Shops" nếu ĐÚNG tài khoản đang mở.
    /// Tài khoản khác thì bỏ qua (đang chạy nhiều tk cùng lúc mà nạp hết là phí). Sự kiện đến từ THREAD NỀN của
    /// phiên → marshal về UI thread trước khi đụng <c>ResultRows</c>.
    /// <para>Dò sang ngày (<see cref="KiemTraSangNgay"/>) TRƯỚC mọi điều kiện: đơn vừa chuẩn bị luôn thuộc hôm
    /// nay, nên máy chạy xuyên đêm thì chính đơn ĐẦU TIÊN của ngày mới đã kéo ô ngày sang — không phải chờ hết
    /// một nhịp timer. Kéo được rồi thì thoát luôn: setter <see cref="ResultDate"/> đã nạp lưới + hỏi hub.</para>
    /// <para>Còn lại vẫn chỉ nạp khi ngày đang lọc là HÔM NAY: người dùng chủ động mở ngày cũ thì lưới của họ
    /// không đổi — nạp lại chỉ tổ nháy màn.</para>
    /// </summary>
    private void OnPrepareCountChanged(long accountId) => RunOnUi(() =>
    {
        if (KiemTraSangNgay(DateTimeOffset.Now.Date))
        {
            return; // ô ngày vừa sang ngày mới → OnResultDateChanged đã nạp lưới + hỏi hub, khỏi làm lại
        }

        if (SelectedRow is null || SelectedRow.Id != accountId)
        {
            return;
        }
        if (ResultDate.Date != DateTimeOffset.Now.Date)
        {
            return;
        }
        LoadResults();
    });

    /// <summary>
    /// Phiên vừa BẮT ĐẦU (<paramref name="checking"/> = true) hoặc XONG (false) việc check shop
    /// <paramref name="shopLabel"/> của tài khoản <paramref name="accountId"/> → cập nhật cột tiến độ tab "Shops".
    /// <list type="bullet">
    /// <item>bắt đầu → nhớ shop mới ⇒ vòng quay CHUYỂN sang shop đó ngay;</item>
    /// <item>xong → tắt vòng quay + ghi nhãn shop vào tập "đã kiểm tra" của lượt chạy ⇒ shop đó nhận dấu tick và
    /// GIỮ tick tới hết lượt (kể cả shop lỗi/captcha/bỏ qua — vẫn tính là đã kiểm tra qua).</item>
    /// </list>
    /// Nhớ cho MỌI tài khoản nhưng chỉ vẽ lại lưới khi đúng tài khoản đang mở. Sự kiện đến từ THREAD NỀN của
    /// phiên → marshal về UI thread trước khi đụng <c>ResultRows</c>.
    /// </summary>
    private void OnShopCheckChanged(long accountId, string shopLabel, bool checking) => RunOnUi(() =>
    {
        if (string.IsNullOrWhiteSpace(shopLabel))
        {
            return;
        }

        if (checking)
        {
            _shopCheck[accountId] = (shopLabel, true);
        }
        else if (_shopCheck.TryGetValue(accountId, out var prev))
        {
            // Xong shop: GIỮ nhãn đang nhớ, chỉ hạ cờ đang-check.
            _shopCheck[accountId] = (prev.ShopLabel, false);
        }
        else
        {
            _shopCheck[accountId] = (shopLabel, false);
        }

        if (!checking)
        {
            // Shop vừa xong → vào tập "đã kiểm tra" của lượt chạy (nguồn dấu tick), tạo tập nếu tài khoản chưa có.
            if (!_shopDaCheck.TryGetValue(accountId, out var daCheck))
            {
                daCheck = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _shopDaCheck[accountId] = daCheck;
            }
            daCheck.Add(shopLabel);
        }

        if (SelectedRow?.Id == accountId)
        {
            ApplyShopCheckFlags();
            if (!checking)
            {
                // XONG một shop = đúng nhịp người dùng mong đợi thấy số mới → hỏi hub một lần. KHÔNG hỏi lúc
                // BẮT ĐẦU (số chưa đổi) và tuyệt đối không hỏi theo từng đơn (spam hub).
                _ = RefreshHubCountsAsync();
            }
        }
    });

    /// <summary>Phiên vừa ghi/đóng banner địa chỉ → nạp lại nếu đúng tài khoản đang mở.</summary>
    private void OnAddressAlertsChanged(long accountId) => RunOnUi(() =>
    {
        if (SelectedRow?.Id == accountId)
        {
            LoadAddressAlertsFromLocal();
        }
    });

    /// <summary>Phiên vừa đọc được số lượng và hạn mức sản phẩm của shop → cập nhật trực tiếp lên dòng shop tương ứng.</summary>
    private void OnProductCountChanged(long accountId, string shopLogin, int? tongSp, int? gioiHanSp) => RunOnUi(() =>
    {
        if (SelectedRow?.Id != accountId || string.IsNullOrWhiteSpace(shopLogin))
        {
            return;
        }

        var row = ResultRows.FirstOrDefault(r => MatchesShopLabel(r, shopLogin));
        if (row != null)
        {
            row.TongSoSp = tongSp;
            row.GioiHanSp = gioiHanSp;
        }
    });

    /// <summary>Đọc banner active từ SQLite local vào <see cref="AddressAlertRows"/> (không đụng ResultDate).</summary>
    private void LoadAddressAlertsFromLocal()
    {
        AddressAlertRows.Clear();
        if (SelectedRow?.Id is not long accountId)
        {
            return;
        }

        foreach (var a in _services.PickupAlerts.ListActive(accountId))
        {
            AddressAlertRows.Add(new PickupAlertRow(a.ShopLogin));
        }

        ApplyAddressErrorFlags();
    }

    /// <summary>
    /// Kéo Hub rồi merge — lối vào DUY NHẤT cho mọi nơi gọi (chọn tài khoản, đổi tab, nhịp 60s).
    /// <para>Đang chạy dở thì KHÔNG chạy chồng: đánh dấu "có lượt mới" rồi chạy lại đúng một lần sau khi lượt
    /// hiện tại xong — đổi tài khoản giữa chừng vẫn được sync (lượt đang chạy sẽ bỏ qua vì khác accountId).</para>
    /// </summary>
    private async Task SyncAddressAlertsFromHubAsync()
    {
        if (Interlocked.CompareExchange(ref _syncPickupAlertsBusy, 1, 0) != 0)
        {
            Volatile.Write(ref _syncPickupAlertsPending, 1);
            return;
        }

        try
        {
            do
            {
                Volatile.Write(ref _syncPickupAlertsPending, 0);
                await SyncAddressAlertsOnceAsync().ConfigureAwait(false);
            }
            while (Volatile.Read(ref _syncPickupAlertsPending) == 1);
        }
        finally
        {
            Volatile.Write(ref _syncPickupAlertsBusy, 0);
        }
    }

    /// <summary>
    /// Một lượt kéo + merge theo <see cref="PickupAlertMerge.QuyetDinh"/>. Best-effort — Hub null/offline giữ local.
    /// </summary>
    private async Task SyncAddressAlertsOnceAsync()
    {
        if (SelectedRow?.Id is not long accountId)
        {
            return;
        }

        var accountLogin = SelectedRow.Email?.Trim() ?? "";
        var fetch = _services.FetchPickupAlertsFromHub;
        if (fetch is null || accountLogin.Length == 0)
        {
            // Nhịp 60s gọi từ thread nền → phải marshal: AddressAlertRows đang bind, sửa ngoài UI thread là ném.
            RunOnUi(LoadAddressAlertsFromLocal);
            return;
        }

        IReadOnlyList<PickupAlertHubDong>? hub;
        try
        {
            hub = await fetch(accountLogin, default).ConfigureAwait(false);
        }
        catch
        {
            hub = null;
        }

        RunOnUi(() =>
        {
            if (SelectedRow?.Id != accountId)
            {
                return;
            }

            if (hub is not null)
            {
                MergeVaDayOutbox(accountId, accountLogin, hub);
            }

            LoadAddressAlertsFromLocal();
        });
    }

    /// <summary>
    /// Merge một lượt: mỗi shop trong (Hub ∪ hàng đợi outbox local) → nhận Hub hoặc đẩy local lên Hub.
    /// <para>Phải xét CẢ shop chỉ có trong outbox: dòng local chưa từng lên Hub sẽ không nằm trong danh sách
    /// Hub trả về, bỏ sót là nó kẹt cờ <c>cho_day</c> vĩnh viễn.</para>
    /// <para>Chạy TRONG callback UI, và mọi lệnh đẩy bắn ngay tại đây — <c>RunOnUi</c> là
    /// <c>BeginInvoke</c> nên gom vào biến rồi đọc sau khối callback thì luôn đọc phải giá trị rỗng.</para>
    /// </summary>
    private void MergeVaDayOutbox(long accountId, string accountLogin, IReadOnlyList<PickupAlertHubDong> hub)
    {
        // Khóa bảng local là (account_id, shop_login) collation BINARY nên VỀ LÝ THUYẾT có hai dòng khác
        // hoa/thường → gom bằng TryAdd (ListAll sắp created_at DESC ⇒ giữ dòng mới nhất) thay vì ToDictionary
        // (ném ArgumentException giữa callback UI).
        var localByShop = new Dictionary<string, PickupAddressAlert>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in _services.PickupAlerts.ListAll(accountId))
        {
            localByShop.TryAdd(a.ShopLogin, a);
        }

        var hubByShop = new Dictionary<string, PickupAlertHubDong>(StringComparer.OrdinalIgnoreCase);
        foreach (var dong in hub)
        {
            if (!string.IsNullOrWhiteSpace(dong.ShopLogin))
            {
                hubByShop.TryAdd(dong.ShopLogin, dong);
            }
        }

        var canXet = new HashSet<string>(hubByShop.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var a in _services.PickupAlerts.ListChoDay(accountId))
        {
            canXet.Add(a.ShopLogin);
        }

        foreach (var shop in canXet)
        {
            localByShop.TryGetValue(shop, out var local);
            var coHub = hubByShop.TryGetValue(shop, out var dong);
            // Ghi local phải dùng ĐÚNG chuỗi shop của dòng local (khớp không phân biệt hoa/thường ở trên,
            // nhưng SQL so BINARY) — lấy chuỗi của Hub sẽ trượt sang dòng khác/không dòng nào.
            var shopLocal = local?.ShopLogin ?? shop;

            switch (PickupAlertMerge.QuyetDinh(
                localCoDong: local is not null,
                localChoDay: local?.ChoDay == true,
                localHubRev: local?.HubRev ?? 0,
                hubCoDong: coHub,
                hubRev: coHub ? dong.Rev : 0))
            {
                case MergePickupAlertAction.TheoHub when coHub:
                    _services.PickupAlerts.ApDungTuHub(
                        accountId, shopLocal, dong.Province, dong.Dismissed, dong.Rev);
                    break;

                case MergePickupAlertAction.DayLenHub when local is not null:
                    DayLenHub(accountId, accountLogin, local);
                    break;
            }
        }
    }

    /// <summary>
    /// Fire-and-forget đẩy trạng thái local của MỘT shop lên Hub (đang hiện banner → upsert; đã bấm X →
    /// dismiss). Đẩy được mới hạ cờ <c>cho_day</c> + nhớ <c>rev</c>; hỏng thì GIỮ cờ để lượt sync sau thử lại
    /// — đây chính là chỗ chịu được Hub chết/mất mạng mà không mất cảnh báo. Nối đuôi theo shop qua
    /// <see cref="PickupAlertHubGate"/> để upsert và dismiss cùng shop không chồng nhau.
    /// </summary>
    private void DayLenHub(long accountId, string accountLogin, PickupAddressAlert local)
    {
        var shop = local.ShopLogin;
        var daDismiss = local.DismissedAt is not null;
        var province = local.Province;
        var upsertHub = _services.UpsertPickupAlertToHub;
        var dismissHub = _services.DismissPickupAlertToHub;
        if (accountLogin.Length == 0 || (daDismiss ? dismissHub is null : upsertHub is null))
        {
            return;
        }

        // Cờ cho_day chỉ hạ khi Hub nhận được, nên nhịp 60s sẽ thấy dòng này "còn chờ đẩy" ở mọi lượt cho tới
        // lúc đó — không giữ chỗ thì mỗi lượt lại xếp thêm một lệnh cho cùng shop.
        if (!PickupAlertHubGate.GiuCho(accountLogin, shop))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var rev = await PickupAlertHubGate.RunAsync(accountLogin, shop, () => daDismiss
                    ? dismissHub!(accountLogin, shop, default)
                    : upsertHub!(accountLogin, shop, province, default)).ConfigureAwait(false);

                if (rev is null)
                {
                    Trace.WriteLine($"[AccountsViewModel] Đẩy pickup-alert Hub chưa được shop={shop} — giữ cờ, thử lại lượt sau");
                    return;
                }

                RunOnUi(() => _services.PickupAlerts.DanhDauDaDay(accountId, shop, rev.Value, daDismiss));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[AccountsViewModel] Đẩy pickup-alert Hub lỗi shop={shop}: {ex.Message}");
            }
            finally
            {
                PickupAlertHubGate.NhaCho(accountLogin, shop);
            }
        });
    }

    /// <summary>
    /// Bấm X trên một dòng banner — đóng local NGAY (đặt cờ chờ đẩy) rồi đẩy lên Hub; chỉ dòng đó biến mất.
    /// Hub chết thì cờ ở lại và mỗi lượt sync sau tự đẩy lại, nên lần bấm X không bao giờ mất.
    /// </summary>
    [RelayCommand]
    private void DismissAddressAlert(PickupAlertRow? row)
    {
        if (row is null || SelectedRow?.Id is not long accountId)
        {
            return;
        }

        GoBannerVaBaoHub(accountId, row);
    }

    /// <summary>
    /// Gỡ MỘT banner: đóng local (đặt cờ chờ đẩy) → bỏ khỏi lưới → đẩy lên Hub để máy khác cũng gỡ.
    /// <para>
    /// Dùng chung cho <b>hai</b> đường: người dùng bấm ✕ Đóng, và lượt "Check" kết luận shop đã ĐẶT ĐƯỢC địa chỉ
    /// (<see cref="CheckAddressAlertCommand"/>). Cố ý MỘT đường: luật rev/tombstone của banner đã cắn hai lần
    /// (v1.6.3, v1.7.16), viết đường gỡ thứ hai là mời nó cắn lần ba.
    /// </para>
    /// </summary>
    private void GoBannerVaBaoHub(long accountId, PickupAlertRow row)
    {
        _services.PickupAlerts.DismissTaiCho(accountId, row.ShopLogin);
        AddressAlertRows.Remove(row);
        ApplyAddressErrorFlags();

        var accountLogin = SelectedRow?.Email?.Trim() ?? "";
        var local = _services.PickupAlerts.ListAll(accountId)
            .FirstOrDefault(a => string.Equals(a.ShopLogin, row.ShopLogin, StringComparison.OrdinalIgnoreCase));
        if (local is not null)
        {
            DayLenHub(accountId, accountLogin, local);
        }
    }

    /// <summary>Bật/tắt nhịp kéo Hub pickup-alerts: chỉ khi tab Shops (index 1) + có tài khoản chọn.</summary>
    private void CapNhatTimerSyncPickupAlerts()
    {
        try
        {
            if (DetailTabIndex == 1 && SelectedRow is not null)
            {
                _timerSyncPickupAlerts.Change(KhoangSyncPickupAlerts, KhoangSyncPickupAlerts);
            }
            else
            {
                _timerSyncPickupAlerts.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
        catch
        {
            // timer đã dispose lúc thoát
        }
    }

    /// <summary>Nhịp 60s trên thread nền → sync banner địa chỉ (chống chồng lượt nằm trong chính hàm sync).</summary>
    private void NhipSyncPickupAlerts()
    {
        if (DetailTabIndex != 1 || SelectedRow is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await SyncAddressAlertsFromHubAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("[AccountsViewModel] Sync pickup-alerts Hub (timer) lỗi: " + ex.Message);
            }
        });
    }

}
