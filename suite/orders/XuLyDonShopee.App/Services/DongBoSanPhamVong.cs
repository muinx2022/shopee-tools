using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Data;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.Services;

/// <summary>
/// <b>"Đồng bộ SP" ĐỌC DẦN sau check đơn — phần App của MỘT VÒNG check đơn</b> (plans/2026-11-30-dong-bo-sp-sau-check-don.md + plans/2026-12-01-doc-dan-sp-theo-luot-check-don.md).
/// Một thể hiện sống đúng một vòng (<see cref="AccountSession"/> dựng cùng <c>OrdersBridgeSession</c> của vòng đó, TRONG vòng <c>while</c>) nên trạng thái "của cả vòng" nằm gọn ở đây: cờ tắt-hết-vòng,
/// phanh của tài khoản, bộ đếm lỗi lặp, danh sách seller shop đã hỏi Hub. Runner (<c>ShopFlowRunner</c>, dựng LẠI khi mở lại trình duyệt) gọi các hàm:
/// <list type="bullet">
/// <item><see cref="DuocDongBoAsync"/> — "lượt ghé này có đọc SP của shop không": xét tick / phanh / lịch / yêu cầu / cờ vòng / Hub, ghi lần thử (lượt MỚI), làm việc không đụng Shopee (so Hub, tự ghép lại). Trả kế hoạch (K việc) hoặc null.</item>
/// <item><see cref="XacMinhShopAsync"/> — shop_info ĐẦU lượt ghé: shop đang mở có đúng shop này không. Từ chối ⇒ đóng lượt ghé (lỗi của shop).</item>
/// <item><see cref="ViecKeTiepAsync"/> / <see cref="NhanKetQuaViecAsync"/> — từng việc (một trang / một lần kiểm): App chọn việc, nhận kết cục, nói tiếp / dừng-và-chốt / dừng-hẳn (429, chặn, đăng nhập).</item>
/// <item><see cref="KetThucGheAsync"/> — hết việc: xác minh lại (shop_info cuối) → đẩy Hub MỘT phần tạm → commit tiến độ → (đủ điều kiện) CHỐT bằng LỆNH CHỐT RIÊNG của Hub (đánh mất đúng các id đã kiểm "không còn", <c>last_sync_at</c> = lúc lượt đọc bắt đầu) → tự ghép.</item>
/// <item><see cref="HuyAsync"/> — lượt ghé bị bỏ giữa chừng (Dừng / quá hạn): hoàn lần thử (người dùng huỷ) hoặc đóng bằng lỗi shop (runner bỏ) + hạ cờ UI.</item>
/// </list>
/// <para><b>NGUYÊN TẮC:</b> không chắc thì KHÔNG ĐẨY, KHÔNG GHÉP, KHÔNG CHỐT — đẩy SP vào nhầm shop / chốt thiếu là Hub đánh dấu SP thật là "không còn" và bộ lọc SP ế xoá nhầm hàng; phần tạm đẩy dữ liệu đọc từ trước
/// khi người dùng xoá là làm sống lại SP đã xoá (nên phần tạm mang <c>observedAt</c> để Hub bỏ qua SP mất / gỡ cứng sau lúc đọc). Đường xử đơn là chính: mọi hàm ở đây không được ném (trừ huỷ của người dùng) và không được kéo dài vòng khi Hub treo (<see cref="HanDayHub"/>).</para>
/// <para><b>SỔ LẦN THỬ — không có đường thứ ba.</b> Một lượt ghé MỞ (<see cref="DuocDongBoAsync"/> trả kế hoạch) PHẢI được đóng qua đúng MỘT cửa (<c>DongLuot</c>) với đúng một <see cref="KetCuc"/>: <c>TienTrien</c>
/// (đã đẩy Hub + commit), <c>ThanhCong</c> (chốt xong), <c>LoiShop</c> (ghi lỗi; lượt MỚI thì tính lần thử, lượt dở thì tính lỗi liên tiếp của lượt) hoặc <c>Hoan</c> (người dùng huỷ / không làm được việc nào: hoàn lần thử của lượt
/// mới). Lượt ghé đã đóng thì mọi lần đóng sau là no-op nên "kết quả về muộn sau khi runner đã báo huỷ" không ghi đè gì; DB chỉ được ghi SAU cửa này (và SAU khi Hub nhận phần tạm).</para>
/// <para><b>ĐÃ ĐỌC ĐƯỢC SP từ Shopee thì lỗi đẩy Hub KHÔNG BAO GIỜ hoàn lần thử</b> (vòng sửa 2, T1): đọc lại Shopee mỗi vòng mà sổ không đổi là đúng cái làm Shopee trả 429.</para>
/// </summary>
public sealed partial class DongBoSanPhamVong
{
    /// <summary>Hạn TỔNG cho phần việc nói chuyện với Hub trong callback KẾT THÚC (đẩy phần tạm + chốt + tự ghép dùng CHUNG một hạn): tab shop không bị giữ lâu hơn chừng này vì Hub treo.</summary>
    internal static readonly TimeSpan HanDayHub = TimeSpan.FromMinutes(3);

    /// <summary>Hạn cho MỘT lần hỏi Hub nhẹ (danh sách seller shop / shop check đơn / PUT ghép) — vòng sửa 1, S4: <b>15 giây</b>.</summary>
    internal static readonly TimeSpan HanHoiHub = TimeSpan.FromSeconds(15);

    /// <summary>Hạn cho MỘT lần đọc MỌI SP của shop từ Hub (nhiều trang 2.000 SP): rộng hơn <see cref="HanHoiHub"/> nhưng vẫn nằm trong hạn runner hỏi (45 giây).</summary>
    internal static readonly TimeSpan HanDocSpHub = TimeSpan.FromSeconds(40);

    /// <summary>Hạn chung cho việc tự ghép chạy TRONG callback "được ghé không" (nhánh bỏ qua) — nhỏ hơn <see cref="ShopFlowRunner.HanHoiApp"/> (45 giây) để App tự cắt trước khi runner phải cắt hộ.</summary>
    internal static readonly TimeSpan HanGhepTrongHoi = TimeSpan.FromSeconds(40);

    /// <summary>Số shop LIÊN TIẾP gặp lỗi <c>khac</c> / <c>qua-gio</c> (<see cref="DongBoSanPham.LaLoiLapThiTatVong"/>) thì tắt vòng (vòng sửa 2, T8).</summary>
    internal const int SoLoiLapDeTatVong = 2;

    /// <summary>Kết cục DUY NHẤT mà một lượt ghé đã mở được phép có — xem ghi chú "sổ lần thử" ở đầu lớp.</summary>
    internal enum KetCuc
    {
        /// <summary>Đã đẩy Hub xong phần tạm + commit tiến độ (lượt đọc CHƯA xong): lỗi liên tiếp về 0.</summary>
        TienTrien,

        /// <summary>Chốt xong (Hub báo <c>finalized</c>): lượt đọc kết thúc, ghi <c>sp_sync_at</c>, xoá yêu cầu của nút.</summary>
        ThanhCong,

        /// <summary>Lỗi: ghi <c>sp_sync_loi</c>; lượt MỚI thì tính lần thử + lỗi liên tiếp, lượt dở thì tính lỗi liên tiếp của lượt (đủ 3 thì bỏ lượt).</summary>
        LoiShop,

        /// <summary>NGƯỜI DÙNG huỷ, hoặc lượt ghé không làm được việc nào (hết ngân sách): HOÀN lần thử của lượt MỚI; không ghi lỗi.</summary>
        Hoan,
    }

    /// <summary>Một nửa lần kiểm: câu trả lời đầu (<see cref="KetQuaDau"/>, hỏi với <c>is_draft</c> = <see cref="IsDraftDau"/>) chưa ra "còn".</summary>
    private sealed record KiemMotNua(long ItemId, bool IsDraftDau, KetQuaKiemSp KetQuaDau);

    /// <summary>MỘT lượt ghé đang mở (tối đa một: runner tuần tự).</summary>
    private sealed class Ghe
    {
        public required string Nhan { get; init; }
        public required string Id { get; init; }
        public required string? YeuCau { get; init; }
        public required DateTime? ThuAtTruoc { get; init; }
        public required DateTime BatDau { get; init; }
        public required int K { get; init; }

        /// <summary>Ngân sách thời gian của lượt ghé (runner truyền lúc hỏi) — pha kiểm dùng để chỉ bắt đầu một SP khi còn đủ thời gian cho các câu hỏi của nó + đối chứng SAU (vòng sửa 2, C5).</summary>
        public required TimeSpan NganSach { get; init; }
        public required bool CanShopee { get; init; }
        public required string HubUrl { get; init; }
        public bool DaDong { get; set; }

        /// <summary>Lượt MỚI: đã tính một lần thử (<c>BatDauThuDongBoSp</c>) — hoàn được khi người dùng huỷ.</summary>
        public bool LaKhoiDauMoi { get; set; }

        /// <summary>Dòng <c>sp_doc_dan</c> lúc mở (null = lượt MỚI, chưa có dòng).</summary>
        public TienDoDocDan? TienDoGoc { get; set; }

        /// <summary>Bản LÀM VIỆC của tiến độ (cập nhật theo từng trang đọc; chỉ ghi DB lúc commit).</summary>
        public TienDoDocDan? TienDo { get; set; }

        public string? ShopIdDoc { get; set; }
        public string? ShopTenDoc { get; set; }
        public bool TenKhop { get; set; }
        public int SoViecXong { get; set; }

        /// <summary>Lượt ghé này ĐÃ đọc ít nhất một trang của danh sách (pha live / draft, không kể xác nhận): đã đọc / đọc lại danh sách thì không được "xác nhận" ngay trong cùng lượt ghé (vòng sửa 3, D1).</summary>
        public bool DaDocDanhSachTrongGhe { get; set; }

        /// <summary>E4: số SP đọc được / số SP KHÔNG có <c>createdAt</c> của từng danh sách ("live" / "draft") ở lượt ghé này — ghi log một dòng mỗi danh sách để biết luật SP-mới-đăng (D4) có tác dụng với Shopee thật không.</summary>
        public Dictionary<string, (int SoSp, int KhongCoCreatedAt)> CreatedAtTheoDanhSach { get; } = new(StringComparer.Ordinal);

        public List<SanPhamAnhChup> ItemsMoi { get; } = new();
        public Dictionary<long, string> DaThayMoi { get; } = new();

        /// <summary>Id đã thấy ở tab LIVE ở các lượt ghé TRƯỚC của lượt đọc (đọc từ <c>sp_doc_dan_da_thay</c> một lần, lười) — để trang NHÁP không đẩy lại id đó thành draft (vòng sửa 1, A4).</summary>
        public HashSet<long>? LiveCuaGheTruoc { get; set; }
        public List<NghiVanSp>? NghiVan { get; set; }
        public Dictionary<long, NghiVanSp> NghiVanDoi { get; } = new();
        public HashSet<long> DaKiemTrongGhe { get; } = new();
        public bool NghiVanMoiTinh { get; set; }
        public long? DoiChungId { get; set; }
        public bool DoiChungIsDraft { get; set; }

        /// <summary>Đối chứng TRƯỚC loạt kiểm đạt ("còn")? null = chưa hỏi (vòng sửa 1 phần B, B4).</summary>
        public bool? DoiChungTruocOk { get; set; }

        /// <summary>Đối chứng SAU loạt kiểm đạt? null = chưa hỏi. Một trong hai hỏng ⇒ cả loạt thành "không biết" (bỏ hết kết quả của loạt).</summary>
        public bool? DoiChungSauOk { get; set; }

        /// <summary>Cả hai lần đối chứng đều đạt — loạt kiểm của lượt ghé này được tin.</summary>
        public bool DoiChungDat => DoiChungTruocOk == true && DoiChungSauOk == true;

        /// <summary>Lần kiểm DỞ: SP đã hỏi câu thứ nhất (<c>is_draft</c> theo nghi vấn) mà chưa ra "còn" — chờ câu thứ hai (<c>is_draft</c> ngược lại). Bỏ dở (hết ngân sách) thì bỏ luôn, không kết luận.</summary>
        public KiemMotNua? KiemDangDo { get; set; }

        /// <summary>Kết quả TẠM của loạt kiểm (item_id → còn / không còn / không biết): CHỈ áp vào nghi vấn khi đối chứng SAU đạt.</summary>
        public Dictionary<long, bool?> KetQuaLoat { get; } = new();

        /// <summary>Lúc App chọn việc ĐỌC TRANG đầu tiên của lượt ghé (trước khi runner nghỉ + gửi request) = <c>observedAt</c> gửi Hub cùng phần tạm: SỚM HƠN lúc đọc thật ⇒ phía an toàn (B2).</summary>
        public DateTime? QuanSatLuc { get; set; }

        // ── kết cục lỗi do NhanKetQuaViecAsync ghi lại, KetThucGheAsync đọc ──
        public string? LoiLuot { get; set; }
        public string? LoaiLoi { get; set; }
        public bool ConTroDau { get; set; }       // request ĐẦU của lượt ghé gặp con-tro
        public bool LoiNang { get; set; }         // vi phạm chốt chất lượng ⇒ BỎ LƯỢT (không thử lại)
        public bool DoiChungHong { get; set; }    // SP đối chứng không ra "còn"

        /// <summary>Trần số việc của lượt ghé ở pha KIỂM (đặt lúc chọn SP đối chứng): bắt đầu ở pha kiểm thì ít nhất <see cref="DocDanSp.SoViecKiemToiThieu"/>.</summary>
        public int TranKiem { get; set; }
    }

    private readonly AppServices _services;
    private readonly long _accountId;
    private readonly Action<string> _log;
    private readonly Func<DateTime> _dongHo;
    private readonly TimeSpan _hanDayHub;
    private readonly TimeSpan _hanHoiHub;
    private readonly Random _rng;
    private readonly object _khoa = new();

    // ── Trạng thái CỦA VÒNG ──
    private volatile bool _vongDaTat;
    private int _soLoiLapLienTiep;
    private bool _daHoiSellerShops;
    private IReadOnlyList<SellerShopTrenHub>? _sellerShopsDauVong;
    private bool _phanhDaNap;
    private PhanhSp? _phanh;

    /// <summary>Đọc phanh từ DB LỖI (vòng sửa 1, A6): không biết tài khoản có đang bị chặn 24 giờ hay không ⇒ coi như ĐANG CHẶN cho hết vòng — không request Shopee nào cho bước đọc SP.</summary>
    private bool _phanhDocLoi;
    private bool _da429TrongVong;
    private bool _biChanTrongVong;
    private bool _coDocShopeeTrongVong;
    private bool _daBaoChan;

    /// <summary>Đã ghi log "Hub chưa hỗ trợ chống sống lại SP vừa xoá" trong vòng này chưa (C7: một lần mỗi vòng).</summary>
    private bool _daBaoHubCuKhongSkipped;

    /// <summary>Lượt ghé đang mở (tối đa một: runner tuần tự). null = không có.</summary>
    private Ghe? _ghe;

    /// <param name="dongHoUtc">Đồng hồ (UTC) — CHỈ test rót khác.</param>
    /// <param name="hanDayHub">Hạn tổng cho đẩy Hub + chốt + tự ghép trong callback kết thúc (mặc định <see cref="HanDayHub"/>) — CHỈ test rút ngắn.</param>
    /// <param name="hanHoiHub">Hạn một lần hỏi Hub nhẹ (mặc định <see cref="HanHoiHub"/>) — CHỈ test rút ngắn.</param>
    /// <param name="rng">Bộ bốc số (chọn SP đối chứng) — CHỈ test rót hạt giống.</param>
    public DongBoSanPhamVong(AppServices services, long accountId, Action<string>? log = null, Func<DateTime>? dongHoUtc = null,
        TimeSpan? hanDayHub = null, TimeSpan? hanHoiHub = null, Random? rng = null)
    {
        _services = services;
        _accountId = accountId;
        _log = log ?? (_ => { });
        _dongHo = dongHoUtc ?? (() => DateTime.UtcNow);
        _hanDayHub = hanDayHub ?? HanDayHub;
        _hanHoiHub = hanHoiHub ?? HanHoiHub;
        _rng = rng ?? Random.Shared;
    }

    /// <summary>Cờ "tắt đồng bộ SP cho hết vòng này" (bật khi gặp 429 / 403 / captcha / đăng nhập / chặn bot, hai shop liên tiếp lỗi lạ / quá giờ, hoặc Hub lỗi đường truyền — kể cả hỏi Hub hỏng ở nhánh đối chiếu / ghép).</summary>
    internal bool VongDaTat => _vongDaTat;

    /// <summary>Số shop liên tiếp vừa gặp lỗi <c>khac</c> / <c>qua-gio</c> (chỉ để test).</summary>
    internal int SoLoiLapLienTiep => _soLoiLapLienTiep;

    /// <summary>Có lượt ghé đang mở không (chỉ để test).</summary>
    internal bool CoLuotDangMo { get { lock (_khoa) { return _ghe is { DaDong: false }; } } }

    /// <summary>Phanh hiện hành của vòng (đã nạp từ DB; chỉ để test).</summary>
    internal PhanhSp? PhanhHienTai => _phanh;

    private void BaoDoi(string nhan, bool dangChay) => _services.RaiseShopSpSyncChanged(_accountId, nhan, dangChay);

    private DateTime Now() => _dongHo();

    private string HubUrlHienTai() => _services.UrlHubHienTai?.Invoke() ?? string.Empty;

    // ══════════════════════════════════════════════ PHANH ══════════════════════════════════════════════

    private PhanhSp? NapPhanh()
    {
        if (!_phanhDaNap)
        {
            _phanhDaNap = true;
            try { _phanh = _services.Results.GetPhanh(_accountId); }
            catch (Exception ex)
            {
                // KHÔNG coi là "chưa có phanh": phanh chính là thứ ngăn ta nã Shopee sau 429 / 403 — không đọc được thì không biết có đang bị chặn, phía an toàn là KHÔNG đọc SP vòng này.
                _phanhDocLoi = true;
                _log("Đồng bộ SP: LỖI không đọc được phanh — " + ex.Message + " — coi như tài khoản ĐANG BỊ CHẶN trong vòng này: không đọc SP của shop nào (không request Shopee nào cho bước này).");
            }
        }

        return _phanh;
    }

    private void GhiPhanh(PhanhSp p)
    {
        _phanh = p;
        try { _services.Results.GhiPhanh(_accountId, p); }
        catch (Exception ex) { _log("Đồng bộ SP: không ghi được phanh — " + ex.Message); }
    }

    /// <summary>429 (tính MỘT lần mỗi vòng): K về 1 từ vòng sau, hai vòng liền thì chặn 24 giờ.</summary>
    private void Ghi429()
    {
        _biChanTrongVong = true;
        if (_da429TrongVong) { return; }
        _da429TrongVong = true;
        var moi = DocDanSp.Sau429(NapPhanh(), Now());
        GhiPhanh(moi);
        _log($"Đồng bộ SP: 429 — vòng này không đọc SP thêm; từ vòng sau mỗi lượt ghé 1 việc"
              + (moi.ChanToiUtc is { } c && c > Now() ? $"; 429 ở {moi.Vong429LienTiep} vòng liên tiếp ⇒ CHẶN cả tài khoản tới {c.ToLocalTime():HH:mm dd/MM}." : "."));
    }

    /// <summary>403 / captcha / chặn bot MỘT lần ⇒ chặn 24 giờ cả tài khoản.</summary>
    private void GhiChan(string loai)
    {
        _biChanTrongVong = true;
        var moi = DocDanSp.SauChan(NapPhanh(), Now(), DongBoSanPham.MoTaLoi(loai));
        GhiPhanh(moi);
        _log($"Đồng bộ SP: {DongBoSanPham.MoTaLoi(loai)} — CHẶN đồng bộ SP của cả tài khoản tới {moi.ChanToiUtc!.Value.ToLocalTime():HH:mm dd/MM} (nút \"Đồng bộ SP ngay\" cũng không vượt được).");
    }

    /// <summary>
    /// Gọi khi vòng check đơn KẾT THÚC (bình thường, lỗi hay huỷ): vòng có đọc SP của Shopee mà KHÔNG gặp lỗi chặn ⇒ phanh ghi nhận "vòng sạch" (đủ 3 vòng liền thì K + 1, tới trần cấu hình;
    /// số vòng 429 liên tiếp về 0). Vòng không đọc gì (không shop nào tick / chưa tới hạn) KHÔNG đổi phanh.
    /// </summary>
    public void KetThucVong()
    {
        try
        {
            if (_coDocShopeeTrongVong && !_biChanTrongVong)
            {
                var truoc = NapPhanh();
                var moi = DocDanSp.SauVongSach(truoc, _services.Settings.GetSpTrangMoiLuot(), Now());
                GhiPhanh(moi);
                if (truoc is null || moi.TrangMoiLuot != truoc.TrangMoiLuot)
                {
                    _log($"Đồng bộ SP: vòng sạch — số trang mỗi lượt ghé nay là {moi.TrangMoiLuot}.");
                }
            }
        }
        catch (Exception ex)
        {
            _log("Đồng bộ SP: ghi phanh cuối vòng lỗi — " + ex.Message);
        }
    }

    // ══════════════════════════════════════════════ 1. HỎI: có ghé đọc SP của shop này không ══════════════════════════════════════════════

    /// <summary>
    /// Trả kế hoạch = runner được phép ghé shop <paramref name="shopLogin"/> (lượt ghé đã MỞ; lượt MỚI thì đã tính một lần thử). null = không. Không ném (trừ huỷ).
    /// <paramref name="nganSach"/> = ngân sách thời gian của lượt ghé: không đủ cho MỘT việc Shopee nào thì không mở (lượt chỉ-Hub như chốt vẫn mở được).
    /// </summary>
    public async Task<KeHoachGheSp?> DuocDongBoAsync(string shopLogin, TimeSpan nganSach, CancellationToken ct)
    {
        var nhan = (shopLogin ?? string.Empty).Trim();
        if (nhan.Length == 0)
        {
            return null;
        }

        var now = Now();
        var dong = _services.Results.GetDongBoSp(_accountId, nhan);
        if (dong is null || !dong.SpBat)
        {
            return null;   // CHƯA TICK ⇒ không request Shopee nào, không làm gì (kể cả yêu cầu của nút)
        }

        var hubDaNoi = _services.HubDaNoiChoDongBoSp;
        var soNgay = _services.Settings.GetSpSyncNgay();
        var phanh = NapPhanh();
        var biChan = DocDanSp.DangBiChan(phanh, now) || _phanhDocLoi;
        if (biChan && !_daBaoChan)
        {
            _daBaoChan = true;
            _log(_phanhDocLoi
                ? "Đồng bộ SP: không đọc được phanh của tài khoản (lỗi DB) — coi như ĐANG BỊ CHẶN, không đọc SP của shop nào trong vòng này (kể cả yêu cầu của nút)."
                : $"Đồng bộ SP: tài khoản đang bị CHẶN tới {phanh!.ChanToiUtc!.Value.ToLocalTime():HH:mm dd/MM} ({phanh.LyDo}) — không đọc SP của shop nào (kể cả yêu cầu của nút).");
        }

        var tienDo = _services.Results.GetTienDoDocDan(_accountId, nhan);
        if (tienDo is not null && !biChan)
        {
            // Lượt đọc dở hết ý nghĩa: Hub đã đổi (Hub mới chưa có gì) hoặc đồng hồ máy lùi quá xa.
            if (!string.Equals(tienDo.HubUrl, HubUrlHienTai(), StringComparison.Ordinal) && hubDaNoi)
            {
                _log($"Đồng bộ SP: shop \"{nhan}\" — lượt đọc dở thuộc Hub khác ({tienDo.HubUrl}) — BỎ lượt dở, bắt đầu lại.");
                _services.Results.XoaTienDoDocDan(_accountId, nhan);
                _services.Results.XoaMocThuDongBoSp(_accountId, nhan);
                dong = _services.Results.GetDongBoSp(_accountId, nhan) ?? dong;
                tienDo = null;
            }
            else if (tienDo.BatDauUtc > now.AddDays(1))
            {
                _log($"Đồng bộ SP: shop \"{nhan}\" — lượt đọc dở có mốc bắt đầu ở TƯƠNG LAI ({tienDo.BatDauUtc.ToLocalTime():dd/MM HH:mm}; đồng hồ máy bị chỉnh lùi?) — BỎ lượt dở, bắt đầu lại.");
                _services.Results.XoaTienDoDocDan(_accountId, nhan);
                _services.Results.XoaMocThuDongBoSp(_accountId, nhan);
                dong = _services.Results.GetDongBoSp(_accountId, nhan) ?? dong;
                tienDo = null;
            }
            else if (DocDanSp.LuotQuaHan(tienDo, now) is { } quaHan)
            {
                // B5 (vòng sửa 1 phần B): hạn THEO TIẾN TRIỂN thay hạn cứng 21 ngày — shop 5.000 SP đọc 5–6 ngày vẫn qua, nhưng lượt không đọc thêm được gì 7 ngày liền, hoặc kéo quá 60 ngày, thì bỏ.
                // Bỏ vì hạn ⇒ ghi lỗi rõ + tính lần lỗi; KHÔNG xoá mốc thử (không bắt đầu lại NGAY ở lượt ghé này — chờ chu kỳ lịch thường) và không đụng gì Shopee.
                var ly = quaHan == DocDanSp.LyDoQuaHan.TongQuaHan
                    ? $"Lượt đọc dần SP đã kéo dài quá {DocDanSp.HanTongNgay(tienDo.Pha)} ngày (từ {tienDo.BatDauUtc.ToLocalTime():dd/MM HH:mm}, đang ở pha {tienDo.Pha}, đã {tienDo.SoGhe} lượt ghé) — BỎ lượt, lần sau đọc lại từ đầu."
                    : $"Lượt đọc dần SP không đọc thêm được gì suốt {DocDanSp.HanKhongTienTrienNgay} ngày (từ {tienDo.KhongTienTrienTuUtc!.Value.ToLocalTime():dd/MM HH:mm}, đang ở pha {tienDo.Pha}) — BỎ lượt, lần sau đọc lại từ đầu.";
                _log($"Đồng bộ SP: shop \"{nhan}\" — {ly}");
                _services.Results.XoaTienDoDocDan(_accountId, nhan);
                _services.Results.GhiDongBoSpLoi(_accountId, nhan, ly, tinhLanLoi: true);
                BaoDoi(nhan, false);
                return null;
            }
        }

        var coYeuCau = dong.SpYeuCau is not null;
        QuyetDinhDongBoSp quyet;
        if (tienDo is not null)
        {
            quyet = LichDongBoSp.QuyetDinhTiepLuotDo(dong.SpBat, biChan, hubDaNoi, _vongDaTat);
        }
        else
        {
            // T6/T5: đối chiếu Hub TRƯỚC khoảng chờ / lịch — shop đang có lỗi mà Hub đã có lượt đồng bộ mới hơn thì ghi nhận (hết lỗi); shop đã đồng bộ mà chưa ghép được mà Hub báo đã ghép thì bật cờ đã-ghép.
            dong = await DoiChieuHubTruocLichAsync(dong, coYeuCau, soNgay, now, ct).ConfigureAwait(false) ?? dong;
            quyet = LichDongBoSp.QuyetDinh(
                hubDaNoi, _vongDaTat, coYeuCau, dong.SpYeuCauLan, _services.Settings.GetSpSyncTuDong(),
                dong.SpSyncAt, dong.SpSyncThuAt, now, soNgay, dong.SpSyncLanLoi, dong.SpYeuCauLuc, dong.SpBat, biChan);
            if (quyet.BoYeuCau)
            {
                _services.Results.BoYeuCauDongBoSp(_accountId, nhan, dong.SpYeuCau);
                _log($"Đồng bộ SP: shop \"{nhan}\" — bỏ yêu cầu của nút ("
                     + (dong.SpYeuCauLan >= LichDongBoSp.TranLanThuYeuCau ? $"đã thử {dong.SpYeuCauLan} lần mà vẫn chưa được" : $"quá {LichDongBoSp.HanYeuCauNgay} ngày chưa tới lượt")
                     + ")" + (string.IsNullOrWhiteSpace(dong.SpSyncLoi) ? "." : $"; lỗi gần nhất: {dong.SpSyncLoi}."));
                BaoDoi(nhan, false);
            }
        }

        if (!quyet.Chay)
        {
            if (coYeuCau && tienDo is null && !quyet.BoYeuCau && quyet.LyDo is LyDoDongBoSp.VongDaTat or LyDoDongBoSp.HubChuaNoi or LyDoDongBoSp.DangBiChan)
            {
                _log($"Đồng bộ SP: shop \"{nhan}\" có yêu cầu của nút nhưng "
                     + (quyet.LyDo == LyDoDongBoSp.DangBiChan ? "tài khoản đang bị chặn — chờ hết chặn."
                         : quyet.LyDo == LyDoDongBoSp.VongDaTat ? "vòng này đã gặp lỗi (Shopee chặn / Hub hỏng) — để vòng sau." : "máy chưa nối Hub — chưa đồng bộ được."));
            }

            // Nhánh bỏ qua vẫn có thể có việc KHÔNG đụng Shopee: shop đã đồng bộ mà chưa ghép được ⇒ thử ghép lại (tối đa một lần/24 giờ, và CHỈ khi lượt đọc gần nhất khớp tên).
            // T2: KHÔNG chạy khi vòng đã tắt (Hub / Shopee đang hỏng).
            if (hubDaNoi && !_vongDaTat && tienDo is null && quyet.LyDo is LyDoDongBoSp.ChuaToiHan or LyDoDongBoSp.DaThuGanDay)
            {
                await ThuGhepLaiAsync(dong, now, ct).ConfigureAwait(false);
            }

            return null;
        }

        // S4: HỎI HUB TRƯỚC KHI ĐỤNG SHOPEE ở MỌI lượt ghé. Hub không trả lời ⇒ đọc Shopee xong cũng không đẩy được: tắt cho hết vòng, KHÔNG tính lần thử, KHÔNG báo lỗi shop.
        var ds = await LaySellerShopsDauVongAsync(ct).ConfigureAwait(false);
        if (ds is null)
        {
            _vongDaTat = true;
            _log("Đồng bộ SP: không hỏi được Hub (danh sách seller shop) — TẮT bước này cho hết vòng, không đọc Shopee, không tính lần thử.");
            return null;
        }

        if (tienDo is not null)
        {
            // Lượt đọc dở mà Hub có lastSyncAt MỚI HƠN bat_dau_utc (Product Man / máy khác đã chốt) ⇒ BỎ lượt dở, ghi nhận mốc đó (kiểm ở đầu MỖI lượt ghé).
            // D2: NGOẠI LỆ — lượt dở ĐÃ GỬI (hoặc đã định gửi) lệnh chốt thì KHÔNG thoát sớm theo so mốc. Lệnh chốt của CHÍNH ta có thể đã thành công trên Hub mà mất phản hồi; Hub tính asOf = now() − tuổi nên last_sync_at của lệnh đó luôn
            // lớn hơn bat_dau_utc của app đúng bằng độ trễ mạng ⇒ so mốc ở đây sẽ coi chính lệnh chốt của ta là "Hub mới hơn". Để Hub tự quyết khi nhận lại lệnh chốt cùng syncId (đã chốt ⇒ thành công, không ghi
            // gì thêm; có lượt khác chốt sau ⇒ hub-newer). E2: dựa vào cờ ChotDaGui của tiến độ, không suy từ pha 'chot' (pha chot mà chưa gửi — vd Hub không trả lời danh sách seller shop — vẫn phải thoát sớm khi Hub đã có lượt mới hơn).
            if (!tienDo.ChotDaGui
                && long.TryParse(tienDo.ShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var idDo)
                && ds.FirstOrDefault(s => s.ShopId == idDo)?.LastSyncAt is { } moc && moc.UtcDateTime > tienDo.BatDauUtc)
            {
                _log($"Đồng bộ SP: shop \"{nhan}\" — Hub đã có lượt đồng bộ lúc {moc.ToLocalTime():dd/MM HH:mm}, SAU khi lượt đọc dở này bắt đầu ({tienDo.BatDauUtc.ToLocalTime():dd/MM HH:mm}) — BỎ lượt dở, ghi nhận mốc đó.");
                GhiNhanHubDaDongBo(dong, moc.UtcDateTime);
                var sauDo = ds.FirstOrDefault(s => s.ShopId == idDo);
                if (sauDo?.OrdersShopId is not null) { _services.Results.DatDaTuGhep(_accountId, nhan); }
                return null;
            }
        }
        else if (quyet.LyDo == LyDoDongBoSp.TuDong && long.TryParse(dong.SpShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var spShopId) && spShopId > 0)
        {
            // Tự động với shop đã biết sp_shop_id: Hub có thể đã có lượt đồng bộ gần đây (máy khác / bấm tay) ⇒ khỏi đụng Shopee.
            var tren = ds.FirstOrDefault(s => s.ShopId == spShopId);
            if (tren is not null && LichDongBoSp.HubDaDongBoGanDay(tren.LastSyncAt, now, soNgay))
            {
                _services.Results.GhiSpSyncAtTuHub(_accountId, nhan, tren.LastSyncAt!.Value.UtcDateTime);
                _log($"Đồng bộ SP: Hub đã có lượt đồng bộ shop \"{nhan}\" lúc {tren.LastSyncAt.Value.ToLocalTime():dd/MM HH:mm} (máy khác hoặc bấm tay) — "
                     + "ghi nhận mốc đó, KHÔNG đọc Shopee.");
                BaoDoi(nhan, false);
                if (tren.OrdersShopId is not null)
                {
                    _services.Results.DatDaTuGhep(_accountId, nhan);   // S2: đã có ghép (của người dùng hay lần trước) ⇒ không bao giờ tự ghép lại
                }
                else if (_services.Results.GetDongBoSp(_accountId, nhan) is { } moi)
                {
                    await ThuGhepTrongHoiAsync(moi, spShopId, ct).ConfigureAwait(false);
                }

                return null;
            }
        }

        // Pha và việc: lượt dở ở pha CHỐT, hoặc đối chiếu đã có kết luận hết ⇒ lượt ghé này chỉ làm việc phía Hub (không đụng Shopee).
        // Pha đối chiếu mà KHÔNG có dòng nghi vấn nào là trạng thái không hợp lệ (không bao giờ commit pha này khi chưa dựng nghi vấn) ⇒ coi như chưa có, lượt ghé dựng lại từ Hub.
        // Nghi vấn nạp ở CẢ pha đối chiếu VÀ pha chốt: chốt (kể cả chốt thử lại ở lượt ghé sau khi Hub lỗi) cần các dòng 'khong-con' để biết đánh mất id nào.
        var nghiVanDb = tienDo is { Pha: DocDanSp.PhaDoiChieu or DocDanSp.PhaChot } ? _services.Results.GetNghiVan(_accountId, nhan) : null;
        if (nghiVanDb is { Count: 0 }) { nghiVanDb = null; }
        var canShopee = tienDo is null
            || DocDanSp.LaPhaDoc(tienDo.Pha)
            || (tienDo.Pha == DocDanSp.PhaDoiChieu && (nghiVanDb is null || !DocDanSp.DaKiemXong(nghiVanDb)));
        if (canShopee && !DocDanSp.DuNganSachChoViec(TimeSpan.Zero, DocDanSp.NghiViecToiThieu, nganSach))
        {
            var ly = $"ngân sách thời gian của lượt ghé ({nganSach.TotalSeconds:0}s) không đủ cho một việc (nghỉ ≥ {DocDanSp.NghiViecToiThieu.TotalSeconds:0}s + dự kiến) — cần quãng nghỉ giữa shop dài hơn, hoặc để shop này ở cuối vòng.";
            _log($"Đồng bộ SP: shop \"{nhan}\" — {ly} Bỏ lượt ghé này, không tính lần thử.");
            GhiLyDoKhongMoLuot(nhan, ly);
            return null;
        }

        if (canShopee && tienDo is { Pha: DocDanSp.PhaDoiChieu } && nganSach < DocDanSp.NganSachToiThieuPhaKiem)
        {
            // Pha kiểm cần ≥ SoViecKiemToiThieu việc, mỗi việc tính theo nghỉ TỐI ĐA (đối chứng trước + một SP hỏi hai câu + đối chứng sau): ít hơn thì loạt có thể bị cắt trước đối chứng SAU và mọi kết quả bị bỏ — mở ra cũng vô ích (C5).
            var ly = $"pha ĐỐI CHIẾU cần ít nhất {DocDanSp.SoViecKiemToiThieu} việc (≈ {DocDanSp.NganSachToiThieuPhaKiem.TotalSeconds:0}s, tính theo nghỉ tối đa {DocDanSp.NghiViecToiDa.TotalSeconds:0}s mỗi việc) mà ngân sách của lượt ghé chỉ {nganSach.TotalSeconds:0}s — cần quãng nghỉ giữa shop dài hơn, hoặc để shop này ở cuối vòng.";
            _log($"Đồng bộ SP: shop \"{nhan}\" — {ly} Bỏ lượt ghé này, không tính lần thử.");
            GhiLyDoKhongMoLuot(nhan, ly);
            return null;
        }

        // U1 (vòng sửa 3): `ct` đã huỷ (người dùng Dừng / runner bỏ vì quá hạn) thì KHÔNG mở lượt ghé — sau điểm này không còn chỗ nào bất đồng bộ giữa "ct còn sống" và "lượt đã mở".
        ct.ThrowIfCancellationRequested();

        // MỞ LƯỢT GHÉ: lượt MỚI thì tính lần thử NGAY (trước khi động tới Shopee) rồi báo UI "đang đồng bộ…".
        var laMoi = tienDo is null;
        var k = DocDanSp.TrangHieuLuc(phanh, _services.Settings.GetSpTrangMoiLuot());
        if (laMoi)
        {
            _services.Results.BatDauThuDongBoSp(_accountId, nhan, now);
        }

        var ghe = new Ghe
        {
            Nhan = nhan,
            Id = Guid.NewGuid().ToString("N"),
            YeuCau = dong.SpYeuCau,
            ThuAtTruoc = dong.SpSyncThuAt,
            BatDau = now,
            K = k,
            NganSach = nganSach,
            CanShopee = canShopee,
            HubUrl = HubUrlHienTai(),
            LaKhoiDauMoi = laMoi,
            TienDoGoc = tienDo,
            TienDo = tienDo,
        };
        if (tienDo is not null && nghiVanDb is not null) { ghe.NghiVan = nghiVanDb; }
        lock (_khoa) { _ghe = ghe; }

        _log(laMoi
            ? $"Đồng bộ SP: shop \"{nhan}\" — BẮT ĐẦU lượt đọc dần ({(quyet.LyDo == LyDoDongBoSp.YeuCau ? "theo yêu cầu của nút \"Đồng bộ SP ngay\"" : $"tới hạn tự động, mỗi {soNgay} ngày")}); lượt ghé này tối đa {k} việc."
            : $"Đồng bộ SP: shop \"{nhan}\" — ghé đọc tiếp (pha {tienDo!.Pha}, lượt ghé thứ {tienDo.SoGhe + 1}); tối đa {k} việc{(canShopee ? string.Empty : ", chỉ làm việc phía Hub")}.");
        BaoDoi(nhan, true);
        return new KeHoachGheSp(k, canShopee);
    }

    /// <summary>
    /// Lượt ghé KHÔNG MỞ vì thiếu ngân sách thời gian (vòng sửa 2, C5): ghi lý do vào <c>sp_sync_loi</c> (KHÔNG tính lần thử / lỗi liên tiếp) để CỘT TRẠNG THÁI của shop báo được, không chỉ để trong log.
    /// Câu bắt đầu bằng <see cref="DocDanSp.TienToThieuNganSach"/>; lượt ghé sau mở được và có tiến triển thì lỗi tự xoá. Không ném.
    /// </summary>
    private void GhiLyDoKhongMoLuot(string nhan, string lyDo)
    {
        try
        {
            _services.Results.GhiDongBoSpLoi(_accountId, nhan, DocDanSp.TienToThieuNganSach + lyDo, tinhLanLoi: false);
            BaoDoi(nhan, false);
        }
        catch (Exception ex)
        {
            _log("Đồng bộ SP: không ghi được lý do không mở lượt ghé — " + ex.Message);
        }
    }

    // ══════════════════════════════════════════════ 2. ĐÓNG LƯỢT GHÉ — MỘT CỬA DUY NHẤT ══════════════════════════════════════════════

    private Ghe? GheDangMoCua(string nhan)
    {
        lock (_khoa)
        {
            return _ghe is { DaDong: false } g && string.Equals(g.Nhan, nhan, StringComparison.Ordinal) ? g : null;
        }
    }

    /// <summary>Đánh dấu lượt ghé ĐÃ ĐÓNG. Trả false nếu đã đóng từ trước (huỷ / quá hạn) — người gọi KHÔNG được ghi gì nữa.</summary>
    private bool DongLuot(Ghe ghe)
    {
        lock (_khoa)
        {
            if (ghe.DaDong)
            {
                return false;
            }

            ghe.DaDong = true;
            if (ReferenceEquals(_ghe, ghe)) { _ghe = null; }
            return true;
        }
    }

    /// <summary>
    /// ĐÓNG lượt ghé đúng MỘT lần và chạy <paramref name="ghi"/> (các ghi DB của kết cục) CHỈ khi cửa mở: ĐÂY LÀ CỬA DUY NHẤT — không ai ghi sổ lần thử / tiến độ cho một lượt ghé đã mở mà không đi qua đây.
    /// Trả false nếu lượt đã được đóng trước đó (kết quả muộn bị bỏ, DB không đổi).
    /// </summary>
    private bool DongVaGhi(Ghe ghe, KetCuc kc, Action ghi)
    {
        if (!DongLuot(ghe))
        {
            _log($"Đồng bộ SP: lượt ghé của shop \"{ghe.Nhan}\" đã đóng từ trước (huỷ / quá hạn) — bỏ kết quả muộn ({kc}).");
            return false;
        }

        try
        {
            ghi();
        }
        catch (Exception ex)
        {
            _log($"Đồng bộ SP: ghi DB của shop \"{ghe.Nhan}\" lỗi ({kc}) — {ex.Message}");
        }

        BaoDoi(ghe.Nhan, false);
        return true;
    }

    /// <summary>
    /// Lượt ghé của <paramref name="shopLogin"/> bị BỎ giữa chừng. <paramref name="nguoiDungHuy"/> = <c>true</c> (người dùng Dừng / khung ngoài huỷ — <c>ct</c> của runner đã huỷ): HOÀN lần thử của lượt MỚI,
    /// KHÔNG ghi lỗi. <c>false</c> (runner tự bỏ callback vì quá hạn / lỗi lạ — khi đó SP có thể ĐÃ được đọc): đóng bằng LỖI SHOP. Cả hai hạ cờ "đang đồng bộ…". Không phụ thuộc <c>ct</c>. Không ném.
    /// </summary>
    public Task HuyAsync(string shopLogin, bool nguoiDungHuy)
    {
        var nhan = (shopLogin ?? string.Empty).Trim();
        try
        {
            if (GheDangMoCua(nhan) is { } ghe)
            {
                if (nguoiDungHuy)
                {
                    if (DongVaGhi(ghe, KetCuc.Hoan, () => HoanGhe(ghe)))
                    {
                        _log($"Đồng bộ SP: lượt ghé của shop \"{nhan}\" bị người dùng huỷ giữa chừng — HOÀN lần thử (không tính, không ghi lỗi); dữ liệu của lượt ghé bỏ.");
                    }
                }
                else
                {
                    // U4: runner bỏ callback vì quá hạn / lỗi lạ — cùng nhóm với "Shopee không trả lời bình thường": +1 bộ đếm, đủ hai thì tắt vòng (người dùng huỷ thì KHÔNG đụng bộ đếm).
                    var tat = _soLoiLapLienTiep + 1 >= SoLoiLapDeTatVong;
                    if (DongVaGhi(ghe, KetCuc.LoiShop, () => GhiLoiGhe(ghe, "bước đồng bộ SP bị bỏ giữa chừng (một bước của App quá hạn hoặc lỗi lạ) — đã tính một lần thử", DongBoSanPham.LoiQuaGio, boLuot: false)))
                    {
                        if (tat) { _vongDaTat = true; }
                        lock (_khoa) { _soLoiLapLienTiep++; }
                        _log($"Đồng bộ SP: lượt ghé của shop \"{nhan}\" bị runner BỎ giữa chừng (quá hạn / lỗi lạ, không phải người dùng huỷ) — đóng bằng LỖI SHOP"
                             + (tat ? "; hai lần liên tiếp ⇒ TẮT bước này cho hết vòng." : "."));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log("Đồng bộ SP: báo huỷ lỗi — " + ex.Message);
        }
        finally
        {
            BaoDoi(nhan, false);
        }

        return Task.CompletedTask;
    }

    /// <summary>Hoàn lần thử của lượt MỚI (lượt dở không tính gì lúc mở nên không có gì để hoàn). KHÔNG ghi lỗi, KHÔNG đụng tiến độ.</summary>
    private void HoanGhe(Ghe ghe)
    {
        if (ghe.LaKhoiDauMoi)
        {
            _services.Results.HoanThuDongBoSp(_accountId, ghe.Nhan, ghe.ThuAtTruoc, ghe.YeuCau);
        }
    }

    /// <summary>
    /// Ghi LỖI của lượt ghé. Lượt MỚI (chưa có dòng tiến độ): tính lần thử + lỗi liên tiếp như bản cũ. Lượt DỞ: lỗi hiện ở <c>sp_sync_loi</c>; nếu <paramref name="tinhVaoLuot"/> thì +1 lỗi liên tiếp của lượt
    /// (đủ <see cref="DocDanSp.SoGheLoiDeBoLuot"/> ⇒ BỎ lượt, tính lỗi để lịch giãn dần). <paramref name="boLuot"/> = bỏ lượt ngay (vi phạm chốt chất lượng / chốt bị từ chối).
    /// </summary>
    private void GhiLoiGhe(Ghe ghe, string loi, string? loai, bool boLuot, bool tinhVaoLuot = true, int soLanLoiThem = 1, bool tangConTro = false, bool tangDoiChung = false)
    {
        var nhan = ghe.Nhan;
        var goc = ghe.TienDoGoc;
        if (goc is null)
        {
            // Lượt MỚI hoặc lượt dở đã bị bỏ trong lượt ghé này.
            _services.Results.XoaTienDoDocDan(_accountId, nhan);
            _services.Results.GhiDongBoSpLoi(_accountId, nhan, loi, tinhLanLoi: true, soLanLoiThem: soLanLoiThem);
            return;
        }

        if (boLuot)
        {
            _services.Results.XoaTienDoDocDan(_accountId, nhan);
            _services.Results.GhiDongBoSpLoi(_accountId, nhan, loi, tinhLanLoi: true, soLanLoiThem: soLanLoiThem);
            return;
        }

        var m = goc with
        {
            LoiLienTiep = tinhVaoLuot ? goc.LoiLienTiep + 1 : goc.LoiLienTiep,
            ConTroHong = tangConTro ? goc.ConTroHong + 1 : goc.ConTroHong,
            DoiChungHong = tangDoiChung ? goc.DoiChungHong + 1 : goc.DoiChungHong,
            // B5: lượt ghé CẦN Shopee mà lỗi là một lượt ghé KHÔNG tiến triển — mở đầu (hoặc kéo dài) chuỗi "không tiến triển" (quá 7 ngày thì bỏ lượt). Lượt ghé chỉ làm việc Hub (chốt) không tính.
            KhongTienTrienTuUtc = ghe.CanShopee ? goc.KhongTienTrienTuUtc ?? Now() : goc.KhongTienTrienTuUtc,
        };
        if (m.LoiLienTiep >= DocDanSp.SoGheLoiDeBoLuot)
        {
            _log($"Đồng bộ SP: shop \"{nhan}\" — {m.LoiLienTiep} lượt ghé liên tiếp thất bại — BỎ lượt đọc dở, tính lỗi (lịch tự động giãn dần).");
            _services.Results.XoaTienDoDocDan(_accountId, nhan);
            _services.Results.GhiDongBoSpLoi(_accountId, nhan, loi, tinhLanLoi: true, soLanLoiThem: soLanLoiThem);
            return;
        }

        // Giữ lượt dở (chưa chạm trần): lưu bộ đếm lỗi vào dòng tiến độ — KHÔNG đổi con trỏ / pha / dữ liệu (lượt ghé này đã bị bỏ).
        _services.Results.LuuGheSp(_accountId, m with { CapNhatUtc = Now() }, batDauMoi: false, [], null, Now());
        _services.Results.GhiDongBoSpLoi(_accountId, nhan, loi, tinhLanLoi: false);
    }

    // ══════════════════════════════════════════════ 3. XÁC MINH SHOP (shop_info ĐẦU) ══════════════════════════════════════════════

    /// <summary>
    /// shop_info ĐẦU lượt ghé: shop đang mở có đúng shop này không. Từ chối ⇒ đóng lượt ghé bằng <see cref="KetCuc.LoiShop"/> và trả false — runner KHÔNG đọc trang nào. Lượt dở mà shop_id khác shop_id đã lưu của
    /// lượt ⇒ BỎ lượt dở và bắt đầu lại từ trang đầu (lượt dở của shop cũ vô nghĩa với shop này). Không ném (trừ huỷ).
    /// </summary>
    public Task<bool> XacMinhShopAsync(string shopLogin, long shopId, string? shopName, CancellationToken ct)
    {
        var nhan = (shopLogin ?? string.Empty).Trim();
        if (GheDangMoCua(nhan) is not { } ghe)
        {
            _log($"Đồng bộ SP: xác minh shop \"{nhan}\" nhưng không có lượt ghé nào đang mở — bỏ.");
            return Task.FromResult(false);
        }

        try
        {
            _log($"Đồng bộ SP: shop \"{nhan}\" — tab đang đứng ở shop_id {shopId}, tên shop_info \"{shopName ?? "(không có)"}\".");
            var xm = XacMinh(nhan, shopId, shopName);
            if (!xm.DuocPhep)
            {
                DongVaGhi(ghe, KetCuc.LoiShop, () => GhiLoiGhe(ghe, xm.Loi!, null, boLuot: false));
                DatLaiDemLoiLap();   // Shopee trả lời bình thường (chỉ là sai shop) ⇒ không còn "liên tiếp" lỗi lạ / quá giờ
                _log("Đồng bộ SP: TỪ CHỐI (shop_info đầu, chưa đọc trang nào) — " + xm.Loi);
                return Task.FromResult(false);
            }

            var id = shopId.ToString(CultureInfo.InvariantCulture);
            if (ghe.TienDoGoc is { } goc && !string.Equals(goc.ShopId, id, StringComparison.Ordinal))
            {
                _log($"Đồng bộ SP: shop \"{nhan}\" — lượt đọc dở là của shop_id {goc.ShopId} nhưng tab đang ở shop_id {id} — BỎ lượt dở, bắt đầu lại từ trang đầu.");
                _services.Results.XoaTienDoDocDan(_accountId, nhan);
                ghe.TienDoGoc = null;
                ghe.TienDo = null;
                ghe.NghiVan = null;
                if (!ghe.LaKhoiDauMoi)
                {
                    ghe.LaKhoiDauMoi = true;   // bắt đầu lượt MỚI ngay trong lượt ghé này ⇒ tính một lần thử như mọi lượt mới
                    _services.Results.BatDauThuDongBoSp(_accountId, nhan, Now());
                }
            }

            ghe.ShopIdDoc = id;
            ghe.ShopTenDoc = shopName;
            ghe.TenKhop = xm.TenKhop;
            ghe.TienDo ??= DocDanSp.LuotMoi(nhan, id, ghe.HubUrl, Now());
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            DongVaGhi(ghe, KetCuc.LoiShop, () => GhiLoiGhe(ghe, "lỗi khi xác minh shop: " + ex.Message, null, boLuot: false));
            _log("Đồng bộ SP: lỗi khi xác minh shop — " + ex);
            return Task.FromResult(false);
        }
    }

    private KetQuaXacMinhShop XacMinh(string nhan, long shopId, string? shopName)
    {
        var dong = _services.Results.GetDongBoSp(_accountId, nhan);
        var cacShop = _services.Results.GetDongBoSpTheoTaiKhoan(_accountId)
            .Select(s => new DongShopTaiKhoan(s.ShopLogin, s.ShopName, s.ShopId, s.SpShopId)).ToList();
        return DongBoSanPham.XacMinhShop(shopId, shopName, new DongShopTaiKhoan(nhan, dong?.ShopName, dong?.ShopId, dong?.SpShopId), cacShop);
    }

    // ══════════════════════════════════════════════ 4. BỘ ĐẾM LỖI LẶP (T8 / U4) ══════════════════════════════════════════════

    /// <summary>
    /// T8 + U4: lỗi <c>khac</c> / <c>qua-gio</c> ⇒ +1; <c>mat-tab</c> / <c>ngoai-seller</c> / <c>doc-thieu</c> ⇒ GIỮ NGUYÊN (không phải Shopee "trả lời bình thường"); mọi kết cục khác
    /// (thành công, <c>khac-shop</c>, xác minh / chốt live từ chối, lỗi đẩy Hub) ⇒ về 0 — "liên tiếp" là hai shop sát nhau mà Shopee không trả lời bình thường.
    /// </summary>
    private void CapNhatDemLoiLap(bool loiLap, bool giuDem)
    {
        lock (_khoa)
        {
            if (loiLap) { _soLoiLapLienTiep++; }
            else if (!giuDem) { _soLoiLapLienTiep = 0; }
        }
    }

    private void DatLaiDemLoiLap()
    {
        lock (_khoa) { _soLoiLapLienTiep = 0; }
    }

    // ══════════════════════════════════════════════ 5. HỎI HUB ══════════════════════════════════════════════

    /// <summary>Hỏi Hub MỘT việc nhẹ với hạn <paramref name="han"/> (và không vượt <paramref name="hanChung"/>). Lỗi / hết hạn / hook thiếu ⇒ null. Huỷ của người dùng ⇒ ném.</summary>
    private async Task<T?> HoiHubAsync<T>(Func<CancellationToken, Task<T?>> hoi, CancellationToken ct, CancellationToken hanChung, TimeSpan han) where T : class
    {
        try
        {
            using var het = CancellationTokenSource.CreateLinkedTokenSource(ct, hanChung);
            het.CancelAfter(han);
            return await hoi(het.Token).WaitAsync(het.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log("Đồng bộ SP: hỏi Hub lỗi — " + ex.Message);
            return null;
        }
    }

    /// <summary>Danh sách seller shop trên Hub, hỏi MỘT LẦN mỗi vòng (kể cả lần hỏi lỗi: không nã Hub chết 16 lần), hạn <see cref="HanHoiHub"/>.</summary>
    private async Task<IReadOnlyList<SellerShopTrenHub>?> LaySellerShopsDauVongAsync(CancellationToken ct)
    {
        if (!_daHoiSellerShops)
        {
            _daHoiSellerShops = true;
            _sellerShopsDauVong = _services.LaySellerShopsTuHub is null
                ? null
                : await HoiHubAsync(c => _services.LaySellerShopsTuHub(c), ct, CancellationToken.None, _hanHoiHub).ConfigureAwait(false);
        }

        return _sellerShopsDauVong;
    }

    /// <summary>Hub báo máy khác / Product Man đã đồng bộ lúc <paramref name="moc"/> ⇒ BỎ lượt dở (nếu có), ghi nhận mốc, xoá yêu cầu của nút đặt TRƯỚC mốc đó.</summary>
    private void GhiNhanHubDaDongBo(TrangThaiDongBoSp? dong, DateTime mocUtc)
    {
        if (dong is null) { return; }
        _services.Results.XoaTienDoDocDan(_accountId, dong.ShopLogin);
        _services.Results.GhiSpSyncAtTuHub(_accountId, dong.ShopLogin, mocUtc);
        if (dong.SpYeuCau is not null && (dong.SpYeuCauLuc is null || dong.SpYeuCauLuc <= mocUtc))
        {
            _services.Results.BoYeuCauDongBoSp(_accountId, dong.ShopLogin, dong.SpYeuCau);
        }

        BaoDoi(dong.ShopLogin, false);
    }

    /// <summary>
    /// ĐỐI CHIẾU HUB trước lịch (vòng sửa 2, T5 + T6), KHÔNG đụng Shopee, dùng danh sách seller shop của vòng (hỏi tối đa MỘT lần/vòng, hạn <see cref="HanHoiHub"/>).
    /// Chỉ khi shop ĐÃ biết <c>sp_shop_id</c>, KHÔNG có yêu cầu của nút, máy nối Hub và vòng chưa tắt:
    /// <list type="bullet">
    /// <item><b>T6:</b> shop đang có <c>sp_sync_loi</c> mà Hub có lượt đồng bộ MỚI HƠN <c>sp_sync_thu_at</c> và còn trong N ngày ⇒ ghi nhận mốc đó, xoá lỗi (máy khác / bấm tay đã đồng bộ hộ).</item>
    /// <item><b>T5 / U3:</b> shop đã đồng bộ, chưa có cờ đã-ghép mà Hub báo shop ĐÃ ghép ⇒ bật cờ đã-ghép (cột "Đồng bộ SP" hết hiện "chưa ghép").</item>
    /// </list>
    /// Hub không trả lời ⇒ tắt vòng (như mọi chỗ hỏi Hub hỏng) và trả nguyên <paramref name="dong"/>.
    /// </summary>
    private async Task<TrangThaiDongBoSp?> DoiChieuHubTruocLichAsync(TrangThaiDongBoSp? dong, bool coYeuCau, int soNgay, DateTime now, CancellationToken ct)
    {
        if (dong is null || coYeuCau || !_services.HubDaNoiChoDongBoSp || _vongDaTat)
        {
            return dong;
        }

        if (!long.TryParse(dong.SpShopId, NumberStyles.None, CultureInfo.InvariantCulture, out var spShopId) || spShopId <= 0)
        {
            return dong;
        }

        var canXoaLoi = !string.IsNullOrWhiteSpace(dong.SpSyncLoi);
        var canXemGhep = dong.SpSyncAt is not null && !dong.SpDaTuGhep;   // U3: BẤT KỂ tên khớp hay không — ghép tay xong thì cột hết "chưa ghép"
        if (!canXoaLoi && !canXemGhep)
        {
            return dong;
        }

        var ds = await LaySellerShopsDauVongAsync(ct).ConfigureAwait(false);
        if (ds is null)
        {
            _vongDaTat = true;
            _log($"Đồng bộ SP: không hỏi được Hub (danh sách seller shop) để đối chiếu shop \"{dong.ShopLogin}\" — TẮT bước này cho hết vòng.");
            return dong;
        }

        var tren = ds.FirstOrDefault(s => s.ShopId == spShopId);
        if (tren is null)
        {
            return dong;
        }

        var nhan = dong.ShopLogin;
        var doi = false;
        if (canXoaLoi && tren.LastSyncAt is { } moc && moc.UtcDateTime > (dong.SpSyncThuAt ?? DateTime.MinValue)
            && LichDongBoSp.HubDaDongBoGanDay(moc, now, soNgay))
        {
            _services.Results.GhiSpSyncAtTuHub(_accountId, nhan, moc.UtcDateTime);
            _log($"Đồng bộ SP: shop \"{nhan}\" đang có lỗi nhưng Hub đã có lượt đồng bộ MỚI HƠN lần thử gần nhất ({moc.ToLocalTime():dd/MM HH:mm}; máy khác hoặc bấm tay) — ghi nhận, xoá lỗi, KHÔNG đọc Shopee.");
            doi = true;
        }

        if (canXemGhep && tren.OrdersShopId is not null)
        {
            _services.Results.DatDaTuGhep(_accountId, nhan);
            _log($"Đồng bộ SP: Hub báo shop \"{nhan}\" ĐÃ ghép với shop check đơn #{tren.OrdersShopId} (ghép tay trong Product Man) — ghi nhận.");
            doi = true;
        }

        if (!doi)
        {
            return dong;
        }

        BaoDoi(nhan, false);
        return _services.Results.GetDongBoSp(_accountId, nhan);
    }
}
