using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.Tests;

// ══════════════════════════════════════════════════════════════════════════════════════════════════════════════════════
// BỘ ĐỒ NGHỀ cho test "Đồng bộ SP ĐỌC DẦN" (plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md): một Seller Centre GIẢ có phân trang thật, một Hub GIẢ mô phỏng ĐÚNG SQL của
// server/Shopee.Hub.Web/Data/ProductDb.SellerShops.cs (upsert / gone / first_seen / parts / MaxParts), đồng hồ giả và bộ chạy MỘT lượt ghé như runner (không nghỉ thật).
// Không Brave, không cổng 47821, không Hub / Shopee thật, không %APPDATA%.
// ══════════════════════════════════════════════════════════════════════════════════════════════════════════════════════

/// <summary>Đồng hồ giả dùng chung cho App + Hub giả + Shopee giả.</summary>
internal sealed class DongHoGia
{
    public DateTime Now { get; set; } = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);

    public DateTime Utc() => Now;

    public void Tien(TimeSpan d) => Now += d;
}

/// <summary>Một SP thật trên Seller Centre giả. <see cref="Tab"/>: "live" | "draft" | "hidden" (ẩn / vi phạm — KHÔNG nằm ở hai tab mà extension quét).</summary>
internal sealed class SpGia
{
    public long Id;
    public string Ten = "";
    public string Sku = "";
    public string Tab = "live";
    public long Gia = 1000;
    public long Ton = 5;
    public DateTime Tao;
    public DateTime Sua;

    /// <summary>Lúc SP VÀO danh sách hiện tại (đăng mới / đổi tab) — để canh "SP ổn định (có trước lượt đọc) mà lượt đọc không thấy" (B8).</summary>
    public DateTime VaoLuc;
}

/// <summary>
/// Seller Centre giả: danh sách live theo CON TRỎ (offset trong danh sách HIỆN TẠI — chèn SP lên đầu / xoá SP ở giữa giữa hai lượt ghé làm trang xáo: lặp / sót đúng như thật),
/// bản nháp theo page_number, <c>get_product_info</c>. Có chế độ chặn (429…), hạn sống của con trỏ, và một móc chạy TRƯỚC mỗi request (để test chen sự kiện).
/// </summary>
internal sealed class ShopeeGia
{
    public long ShopId = 777001;
    public string Ten = "shop-a";
    public readonly List<SpGia> Live = new();
    public readonly List<SpGia> Draft = new();
    public readonly List<SpGia> An = new();   // tab chưa quét
    public string CheDo = "ok";                // ok | 429 | 403 | captcha | dang-nhap | khac
    public int Co = 48;                        // cỡ trang Shopee chấp nhận ở live
    public TimeSpan? HanCursor;                // != null: con trỏ cũ hơn chừng này ⇒ con-tro
    public Func<long, bool>? KheTrangThaiCheckHong;  // != null && true cho id ⇒ get_product_info của id đó trả null (không biết)
    public Func<bool, int, int?>? CatDuoiLive;   // != null: với MỖI request live, (laTrangDau, tổng) → số SP đầu danh sách mà Shopee "thấy" (cụt) — null = đầy đủ. Chỉ là KHUNG NHÌN của request đó, không đổi danh sách thật (ca A: danh sách cụt GIỮA chừng — trang đầu cụt mà total khớp thì không ai phân biệt được với shop thật sự ít SP)
    public Func<bool, int, int?>? CatDuoiNhap;   // như CatDuoiLive cho bản nháp: (laTrangDau, tổng) → số SP đầu danh sách Shopee "thấy" ở request đó (vòng sửa 3, D1: cắt cụt GIỐNG NHAU trong cả một lượt ghé — cả live lẫn nháp)
    public bool KhongBaoTotal;                  // true: mọi trang (live + nháp) trả total = null (vòng sửa 3, D5)
    public bool TrangDauRongMaCoTotal;          // true: request TRANG ĐẦU live trả 0 dòng nhưng total = số SP thật (Shopee trả trang rỗng thoáng qua — vòng sửa 3, D7)
    public Func<long, bool?>? GhiDeKiem;       // != null: ghi đè kết quả kiểm theo id (true / false / null = không ghi đè) — áp cho CẢ HAI câu hỏi is_draft
    public Func<long, bool, int>? MaKhongTonTai;         // != null: mã code trả khi SP không tồn tại (id, isDraft); mặc định 4 cho cả hai câu
    public readonly List<(long Id, DateTime Luc)> DaXoa = new();
    public readonly List<(long Id, bool IsDraft)> KiemDaHoi = new();   // mọi câu get_product_info đã hỏi (item_id, is_draft), theo thứ tự
    public readonly List<ViecTrangSp> TrangDaHoi = new();               // mọi request trang đã nhận (list, cursor, page, size), theo thứ tự — để canh "xác nhận đọc lại trang 1" (vòng sửa 2, C1)
    public Action<string>? TruocYeuCau;        // móc chen sự kiện: "shop" | "trang" | "kiem"
    public DongHoGia Dh = new();
    public int SoTrang, SoKiem, SoShop;
    public readonly List<DateTime> MocYeuCau = new();
    public readonly Dictionary<long, DateTime> LanDocCuoi = new();   // item_id → lần cuối được TRẢ cho App (để phân loại race)

    public IEnumerable<SpGia> TatCa => Live.Concat(Draft).Concat(An);

    public static SpGia Moi(long id, string tab = "live")
        => new() { Id = id, Ten = "SP " + id, Sku = "SKU" + id, Tab = tab, Tao = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), Sua = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc) };

    /// <param name="moiDang">true = SP VỪA ĐĂNG (createdAt = lúc này; vòng sửa 3, D4: shop đăng SP đều đặn); false (mặc định) = SP đã có từ lâu (createdAt cũ) — kể cả khi thêm vào danh sách giữa lượt để mô phỏng "xáo trang".</param>
    public void Them(long id, string tab = "live", bool len_dau = false, bool moiDang = false)
    {
        var sp = Moi(id, tab);
        if (moiDang) { sp.Tao = Dh.Now; sp.Sua = Dh.Now; }
        sp.VaoLuc = Dh.Now;
        var ds = tab == "live" ? Live : tab == "draft" ? Draft : An;
        if (len_dau) { ds.Insert(0, sp); } else { ds.Add(sp); }
    }

    public bool Xoa(long id)
    {
        var co = Live.RemoveAll(s => s.Id == id) + Draft.RemoveAll(s => s.Id == id) + An.RemoveAll(s => s.Id == id) > 0;
        if (co) { DaXoa.Add((id, Dh.Now)); }
        return co;
    }

    public bool CoThat(long id) => TatCa.Any(s => s.Id == id);

    public bool LaLiveHoacNhap(long id) => Live.Any(s => s.Id == id) || Draft.Any(s => s.Id == id);

    private (string? Loai, string Loi)? Chan()
        => CheDo switch
        {
            "429" => (DongBoSanPham.LoiTamBeo, "HTTP 429"),
            "403" => (DongBoSanPham.LoiBiChan, "HTTP 403"),
            "captcha" => (DongBoSanPham.LoiCaptcha, "verify"),
            "dang-nhap" => (DongBoSanPham.LoiDangNhap, "login"),
            "khac" => (DongBoSanPham.LoiKhac, "lỗi lạ"),
            _ => null,
        };

    private void Ghi(string loai)
    {
        MocYeuCau.Add(Dh.Now);
        TruocYeuCau?.Invoke(loai);
    }

    public KetQuaDocShop DocShop()
    {
        SoShop++;
        Ghi("shop");
        if (Chan() is { } c) { return new KetQuaDocShop(false, c.Loai, c.Loi, 0, null); }
        return new KetQuaDocShop(true, null, null, ShopId, Ten);
    }

    private static SanPhamAnhChup Anh(SpGia s, string status)
        => new(s.Id, s.Ten, s.Sku, status, s.Gia, s.Gia, s.Ton, null, null, s.Tao == default ? null : new DateTimeOffset(s.Tao, TimeSpan.Zero), s.Sua == default ? null : new DateTimeOffset(s.Sua, TimeSpan.Zero));

    public KetQuaTrangSp DocTrang(ViecTrangSp v)
    {
        SoTrang++;
        TrangDaHoi.Add(v);
        Ghi("trang");
        if (Chan() is { } c) { return DongBoSanPham.LoiTrang(c.Loai, c.Loi); }
        if (v.List == "live")
        {
            var offset = 0;
            if (v.Cursor is not null)
            {
                var m = Regex.Match(v.Cursor, @"^c(\d+)@(\d+)$");
                if (!m.Success) { return DongBoSanPham.LoiTrang(DongBoSanPham.LoiConTro, "cursor lạ"); }
                offset = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var phat = new DateTime(long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), DateTimeKind.Utc);
                if (HanCursor is { } han && Dh.Now - phat > han) { return DongBoSanPham.LoiTrang(DongBoSanPham.LoiConTro, "cursor hết hạn (code 5)"); }
            }

            var co = v.Size > 0 ? v.Size : Co;
            if (TrangDauRongMaCoTotal && v.Cursor is null)
            {
                return new KetQuaTrangSp(true, null, null, [], null, KhongBaoTotal ? null : Live.Count, co, 0, 0, 0, "{\"total\":" + Live.Count + "}");
            }

            var nguon = CatDuoiLive?.Invoke(v.Cursor is null, Live.Count) is { } cat ? Live.Take(cat).ToList() : Live;
            var trang = nguon.Skip(offset).Take(co).ToList();
            foreach (var s in trang) { LanDocCuoi[s.Id] = Dh.Now; }
            var tiep = offset + co < nguon.Count ? $"c{offset + co}@{Dh.Now.Ticks}" : null;
            return new KetQuaTrangSp(true, null, null, trang.Select(s => Anh(s, "live")).ToList(), tiep, KhongBaoTotal ? null : nguon.Count, co, trang.Count, 0, 0, "{\"total\":" + nguon.Count + "}");
        }
        else
        {
            var co = v.Size > 0 ? v.Size : 48;
            var nguonNhap = CatDuoiNhap?.Invoke(v.Page <= 1, Draft.Count) is { } catNhap ? Draft.Take(catNhap).ToList() : Draft;
            var trang = nguonNhap.Skip((Math.Max(1, v.Page) - 1) * co).Take(co).ToList();
            foreach (var s in trang) { LanDocCuoi[s.Id] = Dh.Now; }
            var tiep = trang.Count > 0 && trang.Count >= co ? (Math.Max(1, v.Page) + 1).ToString(CultureInfo.InvariantCulture) : null;
            return new KetQuaTrangSp(true, null, null, trang.Select(s => Anh(s, "draft")).ToList(), tiep, KhongBaoTotal ? null : nguonNhap.Count, co, trang.Count, 0, 0, "{\"total\":" + nguonNhap.Count + "}");
        }
    }

    public KetQuaKiemSp Kiem(ViecKiemSp v)
    {
        SoKiem++;
        KiemDaHoi.Add((v.ItemId, v.IsDraft));
        Ghi("kiem");
        if (Chan() is { } c) { return DongBoSanPham.LoiKiem(c.Loai, c.Loi); }
        if (KheTrangThaiCheckHong?.Invoke(v.ItemId) == true) { return new KetQuaKiemSp(true, null, null, null, null); }
        if (GhiDeKiem?.Invoke(v.ItemId) is { } ghiDe) { return new KetQuaKiemSp(true, null, null, ghiDe, ghiDe ? 0 : MaKhongTonTai?.Invoke(v.ItemId, v.IsDraft) ?? 4); }
        // get_product_info XÉT is_draft (vòng sửa 1 phần B, B4): SP đã đăng (live HOẶC ẩn) chỉ "còn" với is_draft=false; bản nháp chỉ "còn" với is_draft=true; SP đã xoá thì cả hai câu đều "không tồn tại".
        var ton = v.IsDraft ? Draft.Any(s => s.Id == v.ItemId) : Live.Any(s => s.Id == v.ItemId) || An.Any(s => s.Id == v.ItemId);
        return new KetQuaKiemSp(true, null, null, ton, ton ? 0 : MaKhongTonTai?.Invoke(v.ItemId, v.IsDraft) ?? 4);
    }
}

/// <summary>Một dòng <c>seller_shop_products</c> của Hub giả.</summary>
internal sealed class DongHub
{
    public long ItemId;
    public string? Name, ParentSku, CoverImage, Variations;
    public string Status = "live";
    public long? PriceMin, PriceMax, Stock;
    public DateTimeOffset? Tao, Sua;
    public DateTime SyncedAt;
    public DateTime? GoneAt;
    public DateTime? FirstSeenAt;
    public string LastSyncId = "";
}

/// <summary>Một lần Hub đánh mất SP bằng LỆNH CHỐT đọc dần (không phải <c>final</c> của sync) — để canh bất biến.</summary>
/// <summary><see cref="AsOf"/> = mốc Hub TỰ TÍNH từ tuổi app gửi (<c>now − tuổi</c>, đồng hồ Hub — vòng sửa 2, C2), không phải giờ app.</summary>
internal sealed record SuKienChot(long ShopId, string SyncId, DateTime AsOf, DateTime Luc, IReadOnlyList<long> IdYeuCau, IReadOnlyList<long> IdMat);

internal sealed class RunHub
{
    public DateTime StartedAt;
    public readonly HashSet<int> Parts = new();
    public DateTime? FinalizedAt;
}

/// <summary>Một sự kiện "Hub đánh dấu gone" (để test canh bất biến).</summary>
internal sealed record SuKienGone(long ShopId, long ItemId, DateTime Luc, string SyncId);

/// <summary>Một sự kiện "upsert" của một SP (để test canh bất biến "không làm sống lại SP đã xoá").</summary>
internal sealed record SuKienUpsert(long ShopId, long ItemId, DateTime Luc, string SyncId, bool Final, bool LaPhanCuoiRun);

/// <summary>
/// Hub giả MÔ PHỎNG ĐÚNG <c>ProductDb.SyncSellerShopAsync</c>: validate (syncId, part &lt; MaxParts, ≤ MaxItemsPerPart, final cần completeStatuses), mốc bắt đầu lượt = lúc nhận phần đầu, upsert
/// (khử trùng itemId trong phần — bản đầu giữ; <c>parent_sku</c> COALESCE; <c>first_seen_at</c> đặt lại khi gone→hiện hoặc status khác live→live; <c>synced_at = now</c>, <c>gone_at = NULL</c>),
/// phần cuối đủ 0..part thì chốt: gone mọi SP chưa gone, status ∈ completeStatuses, <c>synced_at &lt; started_at</c> của lượt; thiếu phần ⇒ 409 (Incomplete); lượt đã chốt thì không chốt lại.
/// Thêm: đọc SP (kể cả gone), danh sách seller shop (Counts theo trạng thái, chỉ SP chưa gone), tiêm lỗi theo thao tác, "đóng băng" (mô phỏng app chết).
/// </summary>
internal sealed class HubGia
{
    public const int MaxParts = 50;
    public const int MaxItemsPerPart = 10_000;
    private static readonly Regex SyncIdRule = new(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex StatusRule = new(@"^[a-z0-9_-]{1,40}$", RegexOptions.CultureInvariant);

    private readonly DongHoGia _dh;
    public readonly object Khoa = new();
    public readonly Dictionary<long, string?> TenShop = new();
    public readonly Dictionary<long, DateTime?> LastSyncAt = new();
    public readonly Dictionary<long, long?> OrdersShopId = new();
    public readonly Dictionary<(long Shop, long Item), DongHub> Sp = new();
    public readonly Dictionary<(long Shop, string SyncId), RunHub> Runs = new();
    public readonly List<SuKienGone> Gone = new();
    public readonly List<SuKienUpsert> Upsert = new();
    public readonly List<SuKienChot> Chot = new();
    public readonly Dictionary<long, string?> LastSyncId = new();
    public readonly Dictionary<(long Shop, long Item), DateTime> GoCungLuc = new();   // dòng SP bị Product Man gỡ CỨNG lúc nào (yêu cầu xoá kết thúc)

    /// <summary>true = mô phỏng Hub CŨ chưa deploy lệnh chốt đọc dần (404 không kèm mã lỗi).</summary>
    public bool ChotChuaHoTro;

    /// <summary>true = mô phỏng Hub CŨ chưa có luật chống sống lại (phản hồi phần tạm KHÔNG có <c>skipped</c>) — vòng sửa 2, C7. Hub cũ cũng bỏ qua tuổi đọc (không bỏ qua SP nào).</summary>
    public bool KhongBaoSkipped;

    /// <summary>Móc chạy NGAY TRƯỚC khi lệnh chốt có hiệu lực (sau mọi kiểm body / hub-newer) — mô phỏng canh bất biến "không chốt khi lượt đọc thiếu quá ngưỡng". Tham số thứ ba = asOf Hub tự tính (now − tuổi).</summary>
    public Action<long, YeuCauChotDocDan, DateTime>? TruocKhiChotCoHieuLuc;

    /// <summary>Tuổi tối đa của mốc đọc dần (khớp <c>SellerShopLimits.MaxDocDanTuoiMs</c> = 150 ngày).</summary>
    public static readonly long MaxTuoiMs = 150L * 24 * 60 * 60 * 1000;

    /// <summary>Số SP phần tạm bị bỏ qua nhờ <c>observedAt</c> (cộng dồn).</summary>
    public int DaBoQuaTong;
    public readonly List<string> NhatKy = new();
    public readonly List<ShopCheckDonTrenHub> ShopCheckDon = new();
    public readonly List<(long Seller, long Orders)> DaGhep = new();

    /// <summary>Tiêm lỗi: (tên thao tác, số thứ tự lần gọi thao tác đó) → có lỗi không. Thao tác: sync | chot | sellers | products | orders | ghep.</summary>
    public Func<string, int, bool>? Loi;

    /// <summary>
    /// Độ trễ mạng app → Hub (vòng sửa 3, D2): mỗi lệnh <c>sync</c> / <c>doc-dan-chot</c> TỚI Hub sau chừng này kể từ lúc app đo tuổi và gửi — Hub tính <c>now() − tuổi</c> theo lúc NHẬN nên mốc của nó luôn muộn hơn mốc app một chút
    /// (bản trước Hub giả dùng đúng giờ app ⇒ không bao giờ lộ lỗi so mốc "bằng nhau" của chính lệnh chốt của ta). Mặc định 20–420 ms, bốc theo seed cố định; test cần độ trễ khác thì gán lại.
    /// </summary>
    public Func<TimeSpan> DoTre { get; set; }

    private readonly Random _rngTre = new(20261202);

    /// <summary>Lỗi do Hub từ chối RIÊNG dữ liệu (4xx) thay vì đường truyền — khi <see cref="Loi"/> bắn ở thao tác sync.</summary>
    public bool LoiLaTuChoiRieng;

    /// <summary>Móc chạy TRƯỚC mỗi thao tác (tên thao tác) — test chen sự kiện (user xoá SP, Product Man chốt…).</summary>
    public Action<string>? TruocThaoTac;

    /// <summary>Móc chạy SAU khi thao tác ĐÃ có hiệu lực ở Hub, TRƯỚC khi phản hồi về App (mô phỏng app chết đúng lúc Hub đã nhận mà app chưa kịp ghi DB).</summary>
    public Action<string>? SauThaoTac;

    /// <summary>Sim: SP này có ĐANG BÁN THẬT (live / draft) trên Shopee ngay lúc này không — để canh "đánh gone nhầm".</summary>
    public Func<long, bool>? DangBanThat;

    /// <summary>Sim: người dùng đã xoá SP này (qua Product Man) lúc nào — để canh "làm sống lại SP đã xoá".</summary>
    public Func<long, DateTime?>? NguoiDungDaXoaLuc;

    public readonly List<string> ViPhamGone = new();         // SP đang bán thật bị Hub đánh gone bởi lượt của TA
    public readonly List<string> ViPhamSongLaiChat = new();  // SP người dùng đã xoá mà phần TẠM của ta (đọc trước lúc xoá) vẫn làm sống lại dù có tuổi đọc, hoặc phần có final (Product Man giả) gửi lại SP đang gone
    public readonly List<string> CuaSoHo = new();            // SP bị xoá GIỮA lúc ta đọc và lúc ta đẩy mà phần tạm KHÔNG mang tuổi đọc (đường cũ / Hub cũ) — với tuổi đọc (observedAgeMs) cửa sổ này đã đóng nên phải rỗng

    /// <summary>Hub đã "chết cùng app" (mô phỏng tắt app): mọi thao tác sau đó bị chặn bằng ngoại lệ — tiến trình cũ không còn tác dụng phụ nào lên Hub.</summary>
    public bool DongBang;

    private readonly Dictionary<string, int> _dem = new();
    public int Dem(string thaoTac) => _dem.GetValueOrDefault(thaoTac);

    public HubGia(DongHoGia dh)
    {
        _dh = dh;
        DoTre = () => TimeSpan.FromMilliseconds(20 + _rngTre.Next(0, 400));
    }

    private bool Hong(string thaoTac)
    {
        if (DongBang) { throw new OperationCanceledException("Hub đóng băng (app đã chết)"); }
        _dem[thaoTac] = Dem(thaoTac) + 1;
        TruocThaoTac?.Invoke(thaoTac);
        _dh.Tien(TimeSpan.FromMilliseconds(3));
        return Loi?.Invoke(thaoTac, _dem[thaoTac]) == true;
    }

    // ── POST sync ──
    public KetQuaDayPhanSp Sync(long shopId, PhanDaySanPham r)
    {
        lock (Khoa)
        {
            if (!DongBang) { _dh.Tien(DoTre()); }   // D2: độ trễ mạng — Hub nhận SAU lúc app đo tuổi
            var denLuc = _dh.Now;   // lúc yêu cầu TỚI Hub (Hong() sau đó tiến đồng hồ 3 ms mô phỏng độ trễ xử lý) — mốc "tuổi" tính từ đây, như Hub thật tính now() − tuổi lúc nhận
            if (Hong("sync"))
            {
                return LoiLaTuChoiRieng ? new KetQuaDayPhanSp(false, false, "400 bad-item", LoiDuongTruyen: false) : new KetQuaDayPhanSp(false, false, "HTTP 503", LoiDuongTruyen: true);
            }

            if (!SyncIdRule.IsMatch(r.SyncId ?? string.Empty)) { return new KetQuaDayPhanSp(false, false, "400 sync-id"); }
            if (r.Part is < 0 or >= MaxParts) { return new KetQuaDayPhanSp(false, false, "400 part"); }
            if (r.Items.Count > MaxItemsPerPart) { return new KetQuaDayPhanSp(false, false, "400 too-many-items"); }
            if (r.TuoiQuanSatMs is { } tuoiDoc && (tuoiDoc < 0 || tuoiDoc > MaxTuoiMs)) { return new KetQuaDayPhanSp(false, false, "400 observed-age"); }
            if (r.Final && (r.CompleteStatuses is not { Count: > 0 } cs || cs.Any(s => !StatusRule.IsMatch(s)))) { return new KetQuaDayPhanSp(false, false, "400 complete-statuses"); }
            foreach (var it in r.Items)
            {
                if (it.ItemId <= 0 || !StatusRule.IsMatch(it.Status ?? string.Empty) || (it.ParentSku?.Length ?? 0) > 200)
                {
                    return new KetQuaDayPhanSp(false, false, "400 bad-item");
                }
            }

            var now = _dh.Now;
            // observedAt = now − tuổi (đồng hồ HUB, vòng sửa 2 C2). Hub cũ (KhongBaoSkipped) bỏ qua tuổi.
            DateTime? obs = !KhongBaoSkipped && r.TuoiQuanSatMs is { } tuoiMs ? denLuc - TimeSpan.FromMilliseconds(tuoiMs) : null;
            var khoa = (shopId, r.SyncId!);
            if (!Runs.TryGetValue(khoa, out var run)) { Runs[khoa] = run = new RunHub { StartedAt = now }; }
            run.Parts.Add(r.Part);
            var daChot = run.FinalizedAt is not null;

            // sqlShop
            if (!TenShop.ContainsKey(shopId)) { TenShop[shopId] = null; LastSyncAt[shopId] = null; OrdersShopId[shopId] = null; }
            if (!string.IsNullOrWhiteSpace(r.ShopName)) { TenShop[shopId] = r.ShopName; }

            // khử trùng itemId trong phần (bản đầu giữ)
            var thay = new HashSet<long>();
            var daBoQua = 0;
            foreach (var it in r.Items)
            {
                if (!thay.Add(it.ItemId)) { continue; }
                var khoaSp = (shopId, it.ItemId);
                var coCu = Sp.TryGetValue(khoaSp, out var cu);
                // observedAt (H2): SP mất SAU lúc app đọc (gone_at >= observedAt) hoặc bị gỡ CỨNG sau lúc đó (không còn dòng; mốc gỡ >= observedAt) thì BỎ QUA, không upsert.
                if (obs is { } obs0
                    && ((coCu && cu!.GoneAt is { } g0 && g0 >= obs0) || (!coCu && GoCungLuc.TryGetValue(khoaSp, out var goLuc) && goLuc >= obs0)))
                {
                    daBoQua++;
                    continue;
                }

                if (!r.SyncId!.StartsWith("pm", StringComparison.Ordinal))
                {
                    if (NguoiDungDaXoaLuc?.Invoke(it.ItemId) is { } xoaLuc)
                    {
                        // Bất biến (B8 + C2): phần TẠM có tuổi đọc mà người dùng xoá SP SAU lúc đọc thì Hub PHẢI đã bỏ qua — còn tới đây là sống lại thật (cửa sổ hở đã được đóng).
                        if (obs is { } obs2 && xoaLuc >= obs2) { ViPhamSongLaiChat.Add($"item {it.ItemId} xoá lúc {xoaLuc:HH:mm:ss.fff} SAU observedAt {obs2:HH:mm:ss.fff} mà phần tạm vẫn làm sống lại (syncId={r.SyncId})"); }
                        // "Làm sống lại" = phần có final (Product Man giả) đưa một SP đang gone / không có dòng trên Hub trở lại. Nếu Hub ĐANG giữ SP đó (chưa gone) vì một phần TẠM không có tuổi đọc (đường cũ) đã làm sống lại
                        // từ trước thì phần final chỉ MANG THEO — đã được đếm ở cửa sổ hở, không đếm hai lần. (Chốt đọc dần không gửi lại bản ghi nào nên không bao giờ rơi vào đây.)
                        var hubDangGiu = coCu && cu!.GoneAt is null;
                        var dong = $"item {it.ItemId} xoá lúc {xoaLuc:HH:mm:ss.fff}, upsert lúc {now:HH:mm:ss.fff}, final={r.Final}, syncId={r.SyncId}";
                        if (r.Final && !hubDangGiu) { ViPhamSongLaiChat.Add(dong); }
                        else { CuaSoHo.Add(r.Final ? "(chốt mang theo SP đã sống lại do phần tạm) " + dong : dong); }
                    }

                    if (r.Final && coCu && cu!.GoneAt is not null)
                    {
                        ViPhamSongLaiChat.Add($"item {it.ItemId} đang GONE mà phần chốt vẫn gửi lại (syncId={r.SyncId})");
                    }
                }

                var moi = new DongHub
                {
                    ItemId = it.ItemId, Name = it.Name, ParentSku = it.ParentSku, Status = it.Status!, PriceMin = it.PriceMin, PriceMax = it.PriceMax, Stock = it.Stock,
                    CoverImage = it.CoverImage, Variations = it.VariationsJson, Tao = it.CreatedAt, Sua = it.ModifiedAt, SyncedAt = now, GoneAt = null, LastSyncId = r.SyncId!,
                };
                if (coCu)
                {
                    // parent_sku = COALESCE(NULLIF(btrim(EXCLUDED.parent_sku),''), cũ)
                    moi.ParentSku = string.IsNullOrWhiteSpace(it.ParentSku) ? cu!.ParentSku : it.ParentSku.Trim();
                    // first_seen_at: gone cũ ⇒ now; status cũ ≠ live và mới = live ⇒ now; còn lại giữ (COALESCE)
                    moi.FirstSeenAt = cu!.GoneAt is not null ? now
                        : cu.Status != "live" && moi.Status == "live" ? now
                        : cu.FirstSeenAt ?? now;
                }
                else
                {
                    moi.FirstSeenAt = now;
                    moi.ParentSku = string.IsNullOrWhiteSpace(it.ParentSku) ? null : it.ParentSku.Trim();
                }

                Sp[khoaSp] = moi;
                Upsert.Add(new SuKienUpsert(shopId, it.ItemId, now, r.SyncId!, r.Final, false));
            }

            var finalized = false;
            if (r.Final)
            {
                var thieu = Enumerable.Range(0, r.Part + 1).Where(p => !run.Parts.Contains(p)).ToList();
                if (thieu.Count > 0) { return new KetQuaDayPhanSp(false, false, "409 sync-incomplete"); }
                if (!daChot)
                {
                    var trangThai = r.CompleteStatuses!.Distinct(StringComparer.Ordinal).ToHashSet();
                    foreach (var d in Sp.Where(k => k.Key.Shop == shopId).Select(k => k.Value))
                    {
                        if (d.GoneAt is null && trangThai.Contains(d.Status) && d.SyncedAt < run.StartedAt)
                        {
                            d.GoneAt = now;
                            Gone.Add(new SuKienGone(shopId, d.ItemId, now, r.SyncId!));
                            if (!r.SyncId!.StartsWith("pm", StringComparison.Ordinal) && DangBanThat?.Invoke(d.ItemId) == true)
                            {
                                ViPhamGone.Add($"item {d.ItemId} (status {d.Status}) đang bán thật mà bị gone bởi syncId={r.SyncId} lúc {now:HH:mm:ss.fff}");
                            }
                        }
                    }

                    run.FinalizedAt = now;
                    LastSyncAt[shopId] = now;
                    LastSyncId[shopId] = r.SyncId;
                }

                finalized = true;
            }

            DaBoQuaTong += daBoQua;
            return new KetQuaDayPhanSp(true, finalized, null, DaBoQua: KhongBaoSkipped ? null : daBoQua);
        }
    }

    // ── POST doc-dan-chot (mô phỏng ProductDb.ChotDocDanSellerShopAsync) ──
    public KetQuaChotDocDan ChotDocDan(long shopId, YeuCauChotDocDan yc)
    {
        lock (Khoa)
        {
            if (!DongBang) { _dh.Tien(DoTre()); }   // D2: độ trễ mạng — Hub nhận SAU lúc app đo tuổi (xem Sync)
            var denLuc = _dh.Now;   // lúc yêu cầu TỚI Hub (xem Sync)
            if (ChotChuaHoTro) { return new KetQuaChotDocDan(KetCucChotTrenHub.HubChuaHoTro); }
            if (Hong("chot"))
            {
                return LoiLaTuChoiRieng ? new KetQuaChotDocDan(KetCucChotTrenHub.LoiRieng, Loi: "400 bad") : new KetQuaChotDocDan(KetCucChotTrenHub.LoiDuongTruyen, Loi: "HTTP 503");
            }

            // kiểm body (H1 + C2: tuổi ≥ 0 và ≤ 150 ngày)
            if (!SyncIdRule.IsMatch(yc.SyncId ?? string.Empty) || yc.IdMat.Count > 5000 || yc.IdMat.Any(i => i <= 0) || yc.TrangThaiDaQuet.Count == 0 || yc.TrangThaiDaQuet.Any(x => !StatusRule.IsMatch(x))
                || yc.TuoiBatDauMs < 0 || yc.TuoiBatDauMs > MaxTuoiMs)
            {
                return new KetQuaChotDocDan(KetCucChotTrenHub.LoiRieng, Loi: "400 body");
            }

            if (!TenShop.ContainsKey(shopId)) { return new KetQuaChotDocDan(KetCucChotTrenHub.ShopChuaCo); }
            if (LastSyncId.TryGetValue(shopId, out var lid) && string.Equals(lid, yc.SyncId, StringComparison.Ordinal)) { return new KetQuaChotDocDan(KetCucChotTrenHub.ThanhCong); }
            var asOf = denLuc - TimeSpan.FromMilliseconds(yc.TuoiBatDauMs);   // C2: Hub TỰ tính mốc bằng đồng hồ của Hub
            if (LastSyncAt[shopId] is { } moc && moc > asOf) { return new KetQuaChotDocDan(KetCucChotTrenHub.HubMoiHon, MocHubUtc: moc); }
            TruocKhiChotCoHieuLuc?.Invoke(shopId, yc, asOf);
            var now = _dh.Now;
            var trangThai = yc.TrangThaiDaQuet.ToHashSet(StringComparer.Ordinal);
            var mat = new List<long>();
            foreach (var id in yc.IdMat.Distinct())
            {
                if (Sp.TryGetValue((shopId, id), out var d) && d.GoneAt is null && trangThai.Contains(d.Status) && d.SyncedAt < asOf)
                {
                    d.GoneAt = now;
                    mat.Add(id);
                    Gone.Add(new SuKienGone(shopId, id, now, yc.SyncId!));
                    if (DangBanThat?.Invoke(id) == true) { ViPhamGone.Add($"item {id} (status {d.Status}) đang bán thật mà bị gone bởi lệnh chốt syncId={yc.SyncId} lúc {now:HH:mm:ss.fff}"); }
                }
            }

            LastSyncAt[shopId] = asOf;
            LastSyncId[shopId] = yc.SyncId;
            Chot.Add(new SuKienChot(shopId, yc.SyncId!, asOf, now, yc.IdMat.ToList(), mat));
            return new KetQuaChotDocDan(KetCucChotTrenHub.ThanhCong, mat.Count);
        }
    }

    // ── GET seller-shops ──
    public IReadOnlyList<SellerShopTrenHub>? Sellers()
    {
        lock (Khoa)
        {
            if (Hong("sellers")) { return null; }
            return TenShop.Keys.OrderBy(k => k).Select(id =>
            {
                var counts = Sp.Where(k => k.Key.Shop == id && k.Value.GoneAt is null).GroupBy(k => k.Value.Status).ToDictionary(g => g.Key, g => (long)g.Count());
                return new SellerShopTrenHub(id, TenShop[id], LastSyncAt[id] is { } m ? new DateTimeOffset(m, TimeSpan.Zero) : null, OrdersShopId[id], counts.Values.Sum(), counts);
            }).ToList();
        }
    }

    // ── GET products (kể cả gone) ──
    public IReadOnlyList<SanPhamTrenHub>? Products(long shopId)
    {
        lock (Khoa)
        {
            if (Hong("products")) { return null; }
            return Sp.Where(k => k.Key.Shop == shopId).Select(k => k.Value).OrderBy(d => d.ItemId).Select(d => new SanPhamTrenHub(
                d.ItemId, d.Name, d.ParentSku, d.Status, d.PriceMin, d.PriceMax, d.Stock, d.CoverImage, d.Variations,
                new DateTimeOffset(d.SyncedAt, TimeSpan.Zero), d.GoneAt is { } g ? new DateTimeOffset(g, TimeSpan.Zero) : null, d.Tao, d.Sua,
                d.FirstSeenAt is { } f ? new DateTimeOffset(f, TimeSpan.Zero) : null)).ToList();
        }
    }

    public IReadOnlyList<ShopCheckDonTrenHub>? ShopsCheckDon()
    {
        lock (Khoa)
        {
            if (Hong("orders")) { return null; }
            return ShopCheckDon.ToList();
        }
    }

    public bool Ghep(long seller, long orders)
    {
        lock (Khoa)
        {
            if (Hong("ghep")) { return false; }
            DaGhep.Add((seller, orders));
            OrdersShopId[seller] = orders;
            return true;
        }
    }

    /// <summary>Gắn các hook của <see cref="AppServices"/> vào Hub giả này.</summary>
    public void Gan(AppServices sv, Func<string?> url)
    {
        sv.UrlHubHienTai = url;
        sv.DaySanPhamLenHub = (shopId, phan, ct) => { var r = Sync(shopId, phan); SauThaoTac?.Invoke("sync"); return Task.FromResult(r); };
        sv.ChotDocDanLenHub = (shopId, yc, ct) => { var r = ChotDocDan(shopId, yc); SauThaoTac?.Invoke("chot"); return Task.FromResult(r); };
        sv.LaySellerShopsTuHub = ct => { var r = Sellers(); SauThaoTac?.Invoke("sellers"); return Task.FromResult(r); };
        sv.LaySanPhamShopTuHub = (shopId, ct) => { var r = Products(shopId); SauThaoTac?.Invoke("products"); return Task.FromResult(r); };
        sv.LayShopCheckDonTuHub = ct => Task.FromResult(ShopsCheckDon());
        sv.TuGhepShopCheckDon = (s, o, ct) => Task.FromResult(Ghep(s, o));
    }

    // ── Hành động của "người dùng / Product Man" (không đi qua App, không bị tiêm lỗi) ──

    /// <summary>Product Man chốt một lượt ĐẦY ĐỦ: upsert đúng các SP đang live + draft thật rồi chốt (gone mọi SP Hub giữ mà không có trong lượt).</summary>
    public void ProductManChot(long shopId, ShopeeGia shopee)
    {
        lock (Khoa)
        {
            _dh.Tien(TimeSpan.FromMilliseconds(5));
            var items = shopee.Live.Select(s => new SanPhamAnhChup(s.Id, s.Ten, s.Sku, "live", s.Gia, s.Gia, s.Ton, null, null, null, null))
                .Concat(shopee.Draft.Select(s => new SanPhamAnhChup(s.Id, s.Ten, s.Sku, "draft", s.Gia, s.Gia, s.Ton, null, null, null, null))).ToList();
            var syncId = "pm" + Guid.NewGuid().ToString("N")[..12];
            var thuong = DongBang;
            DongBang = false;
            var tamLoi = Loi; Loi = null;
            var tamMoc = TruocThaoTac; TruocThaoTac = null;
            try { Sync(shopId, new PhanDaySanPham(syncId, 0, true, "pm", null, ["live", "draft"], items)); }
            finally { Loi = tamLoi; TruocThaoTac = tamMoc; DongBang = thuong; }
        }
    }

    /// <summary>Người dùng xoá SP qua Product Man: Hub gỡ cứng dòng (R7) hoặc đặt gone (ngẫu nhiên do người gọi chọn). Trả true nếu có dòng để xoá.</summary>
    public bool NguoiDungXoa(long shopId, long itemId, bool goCung)
    {
        lock (Khoa)
        {
            if (!Sp.TryGetValue((shopId, itemId), out var d)) { return false; }
            if (goCung) { Sp.Remove((shopId, itemId)); GoCungLuc[(shopId, itemId)] = _dh.Now; }
            else { d.GoneAt = _dh.Now; }
            return true;
        }
    }

    public DongHub? Dong(long shopId, long itemId) => Sp.TryGetValue((shopId, itemId), out var d) ? d : null;

    public IEnumerable<DongHub> ConSong(long shopId) => Sp.Where(k => k.Key.Shop == shopId && k.Value.GoneAt is null).Select(k => k.Value);
}

/// <summary>
/// Nền một test App-level: DB thật (SQLite tạm), Hub giả, Shopee giả, đồng hồ giả, và <see cref="ChayGhe"/> chạy MỘT lượt ghé đúng theo thứ tự runner gọi App
/// (hỏi → shop_info đầu + xác minh → việc / kết quả … → shop_info cuối → kết thúc) nhưng KHÔNG nghỉ thật.
/// </summary>
internal sealed class GheKit : IDisposable
{
    public readonly TempDatabase Temp = new();
    public AppServices Sv;
    public long Acc;
    public readonly DongHoGia Dh = new();
    public readonly HubGia Hub;
    public readonly ShopeeGia Shopee;
    public readonly List<string> Logs = new();
    public readonly List<(string Nhan, bool Dang)> SuKien = new();
    public bool HubNoi = true;

    /// <summary>Đồng hồ của APP lệch so với đồng hồ chung (Hub / Shopee giả) chừng này (vòng sửa 2, C2: máy app nhanh / chậm vài phút so với Hub). Mặc định 0. Chỉ áp cho <see cref="Vong"/>.</summary>
    public TimeSpan LechDongHoApp = TimeSpan.Zero;
    public string HubUrl = "https://hub.test";
    public string Email = "tk@mail.com";

    public GheKit(KieuDangNhap kieu = KieuDangNhap.Subaccount)
    {
        Hub = new HubGia(Dh);
        Shopee = new ShopeeGia { Dh = Dh };
        Sv = new AppServices(Temp.Path);
        Sv.Accounts.Insert(new Account { Email = Email, Password = "p", KieuDangNhap = kieu });
        Acc = Sv.Accounts.GetAll().Single().Id;
        Gan();
    }

    /// <summary>Gắn Hub giả + sự kiện UI vào <see cref="Sv"/> hiện tại.</summary>
    public void Gan()
    {
        Hub.Gan(Sv, () => HubNoi ? HubUrl : null);
        Sv.ShopSpSyncChanged += (_, nhan, dang) => { lock (SuKien) { SuKien.Add((nhan, dang)); } };
    }

    /// <summary>MÔ PHỎNG TẮT APP: dựng lại <see cref="AppServices"/> trên cùng file DB (đã commit đến đâu giữ đến đó).</summary>
    public void KhoiDongLai()
    {
        Sv = new AppServices(Temp.Path);
        Gan();
    }

    private string? _anhDb;

    /// <summary>Chụp file DB NGAY BÂY GIỜ (mọi ghi đã commit; không có giao dịch nào đang mở vì gọi từ móc của Hub giả) — để mô phỏng "app chết đúng lúc này".</summary>
    public void ChupDb()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _anhDb = Temp.Path + ".anh";
        File.Copy(Temp.Path, _anhDb, overwrite: true);
    }

    /// <summary>Khởi động lại app từ ảnh chụp DB (nếu có): những gì tiến trình "đã chết" ghi SAU lúc chụp mất đi như thật.</summary>
    public void KhoiDongLaiTuAnh()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (_anhDb is not null && File.Exists(_anhDb)) { File.Copy(_anhDb, Temp.Path, overwrite: true); }
        _anhDb = null;
        KhoiDongLai();
    }

    public void Dispose() => Temp.Dispose();

    public void Log(string m) { lock (Logs) { Logs.Add(m); } }

    public string TatCaLog() { lock (Logs) { return string.Join(Environment.NewLine, Logs); } }

    public bool CoLog(string phan) { lock (Logs) { return Logs.Any(l => l.Contains(phan, StringComparison.Ordinal)); } }

    public DongBoSanPhamVong Vong(TimeSpan? hanDay = null, TimeSpan? hanHoi = null, int seed = 7)
        => new(Sv, Acc, Log, () => Dh.Now + LechDongHoApp, hanDay, hanHoi, new Random(seed));

    public XuLyDonShopee.Core.Data.TrangThaiDongBoSp D(string login) => Sv.Results.GetDongBoSp(Acc, login)!;

    public XuLyDonShopee.Core.Data.TienDoDocDan? TienDo(string login) => Sv.Results.GetTienDoDocDan(Acc, login);

    /// <summary>Tạo shop + (tuỳ chọn) tick đồng bộ SP.</summary>
    public void Shops(bool tick = true, params string[] logins)
    {
        Sv.Results.UpsertShops(Acc, logins.Select(l => new ShopListItem("", "Tên " + l, l)).ToList());
        if (tick) { foreach (var l in logins) { Sv.Results.DatSpBat(Acc, l, true); } }
    }

    /// <summary>Số SP Hub giữ (chưa gone) của shop Shopee giả.</summary>
    public int HubConLai() => Hub.ConSong(Shopee.ShopId).Count();

    public static readonly TimeSpan NganSachMacDinh = TimeSpan.FromSeconds(150);

    public sealed record KqGhe(bool Mo, int SoViec, string? LoaiLoiShopee);

    /// <summary>
    /// Chạy MỘT lượt ghé như runner. <paramref name="chetSauBuoc"/>: dừng NGAY (không gọi gì nữa, không đóng lượt) sau bước thứ n — mô phỏng app chết; <c>Hub</c> bị đóng băng để tiến trình "đã chết" không còn
    /// tác dụng phụ. Trả có-mở-lượt-ghé hay không. <paramref name="khongShopInfoCuoi"/> mô phỏng shop_info cuối lỗi.
    /// </summary>
    public async Task<KqGhe> ChayGhe(DongBoSanPhamVong v, string shop, ShopeeGia? shopee = null, TimeSpan? nganSach = null, int chetSauBuoc = -1, Func<KetQuaDocShop, KetQuaDocShop>? suaShopCuoi = null,
        CancellationToken ct = default, Func<TimeSpan>? nghiRunner = null, Func<TimeSpan>? thoiGianRequest = null)
    {
        shopee ??= Shopee;
        var buoc = 0;
        bool Chet() => chetSauBuoc >= 0 && ++buoc > chetSauBuoc;
        var t0 = Dh.Now;
        var kh = await v.DuocDongBoAsync(shop, nganSach ?? NganSachMacDinh, ct);
        if (kh is null) { return new KqGhe(false, 0, null); }
        if (Chet()) { return new KqGhe(true, 0, null); }
        var soViec = 0;
        var cuoi = new KetQuaCuoiGhe(null, false);
        if (kh.CanDocShopee)
        {
            var s0 = shopee.DocShop();
            if (!s0.Ok)
            {
                await v.KetThucGheAsync(shop, new KetQuaCuoiGhe(null, false, s0), ct);
                return new KqGhe(true, 0, s0.Loai);
            }

            if (Chet()) { return new KqGhe(true, 0, null); }
            if (!await v.XacMinhShopAsync(shop, s0.ShopId, s0.ShopName, ct)) { return new KqGhe(true, 0, null); }
            if (Chet()) { return new KqGhe(true, 0, null); }
            var huong = HuongSauViec.TiepTuc;
            while (huong == HuongSauViec.TiepTuc)
            {
                var viec = await v.ViecKeTiepAsync(shop, ct);
                if (viec is null) { break; }
                if (Chet()) { return new KqGhe(true, soViec, null); }
                if (nghiRunner is null)
                {
                    Dh.Tien(TimeSpan.FromSeconds(20));
                }
                else
                {
                    // Nhịp của ShopFlowRunner.ChayCacViecAsync (vòng sửa 2, C5): bốc nghỉ, KHÔNG gửi việc nếu (đã dùng + nghỉ + dự kiến) vượt ngân sách, nghỉ rồi gửi; mỗi request tốn đúng ước lượng.
                    var nghi = nghiRunner();
                    var daDung = Dh.Now - t0;
                    if (daDung >= DocDanSp.HanCungLuotGhe || !DocDanSp.DuNganSachChoViec(daDung, nghi, nganSach ?? NganSachMacDinh)) { break; }
                    Dh.Tien(nghi);
                }

                var kq = viec is ViecTrangSp p ? new KetQuaViecSp(viec, shopee.DocTrang(p), null) : new KetQuaViecSp(viec, null, shopee.Kiem((ViecKiemSp)viec));
                if (nghiRunner is not null) { Dh.Tien(thoiGianRequest?.Invoke() ?? DocDanSp.UocLuongMotViec); }   // D8: thời gian MỖI request có thể biến thiên (nhanh / chậm hơn ước lượng 6 giây của cổng ngân sách)
                soViec++;
                huong = await v.NhanKetQuaViecAsync(shop, kq, ct);
                if (Chet()) { return new KqGhe(true, soViec, null); }
            }

            if (soViec > 0 && huong != HuongSauViec.DungKhongGhiThem)
            {
                var sc = shopee.DocShop();
                cuoi = new KetQuaCuoiGhe(suaShopCuoi is null ? sc : suaShopCuoi(sc), false);
            }
        }

        if (Chet()) { return new KqGhe(true, soViec, null); }
        await v.KetThucGheAsync(shop, cuoi, ct);
        return new KqGhe(true, soViec, null);
    }

    /// <summary>Chạy lượt ghé liên tiếp (vòng mới mỗi <paramref name="moiVong"/> lượt ghé) tới khi lượt đọc của shop kết thúc (hết tiến độ) hoặc đủ <paramref name="toiDa"/>. Trả số lượt ghé đã chạy.</summary>
    public async Task<int> ChayToiKhiXong(string shop, int toiDa = 400, int moiVong = 1, Action<int>? sauMoiGhe = null)
    {
        var n = 0;
        DongBoSanPhamVong? v = null;
        for (var i = 0; i < toiDa; i++)
        {
            if (i % moiVong == 0) { v?.KetThucVong(); v = Vong(seed: 100 + i); }
            Dh.Tien(TimeSpan.FromMinutes(20));
            var truoc = D(shop).SpSyncAt;
            var kq = await ChayGhe(v!, shop);
            if (kq.Mo) { n++; }
            sauMoiGhe?.Invoke(i);
            if (D(shop).SpSyncAt != truoc && TienDo(shop) is null) { break; }
            if (TienDo(shop) is null && D(shop).SpSyncAt is not null && !kq.Mo) { break; }
        }

        v?.KetThucVong();
        return n;
    }
}
