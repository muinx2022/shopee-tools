using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;
using XuLyDonShopee.Core.Services.MoShop;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// <b>"Mở shop"</b> — Product Man (app Upload) nhờ app check đơn mở một shop Shopee cụ thể bằng cửa sổ Brave có hồ sơ của tài khoản check đơn
/// (plans/2026-12-01-product-man-gop-shop-va-nut-mo-shop.md §3–§4, phần S).
/// <para>Hai việc, cả hai do <see cref="MoShopPipeServer"/> gọi từ luồng pipe và <b>marshal về UI thread</b> ở đây (mọi việc chạm ViewModel nằm trên UI thread):</para>
/// <list type="bullet">
/// <item><c>query</c> (<see cref="HoiMoShop"/>): CHỈ ĐỌC — tìm tài khoản (S1) + xem cầu nối có rảnh không + hai cờ <c>stopsCheck</c>/<c>closesWindow</c>. Không đổi gì trên máy.</item>
/// <item><c>open</c> (<see cref="MoMoShopAsync"/>): đi ĐÚNG <see cref="ChayLatCatAsync"/> (tenViec "Mở shop") — KHÔNG có đường mượn hồ sơ thứ hai, không đổi thứ tự
/// ba bước dừng-check-đơn → khoá xuyên máy → đóng cửa sổ cũ, KHÔNG đóng cửa sổ khi xong (cửa sổ là của người dùng). Thân lệnh là
/// <see cref="OrdersBridgeSession.MoShopAsync"/>; kết cục của khung nhận qua <c>baoKetCuc</c> nên MỌI lối ra (kể cả khung từ chối im lặng) đều ra ĐÚNG MỘT kết quả.</item>
/// </list>
/// Không đụng lịch KM/Combo/Flash, không bật cờ nhường: Flash đang chạy → <c>flash</c>, lát cắt khác → <c>busy</c> (kèm tên việc).
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Tên việc của lát cắt "Mở shop" — hiện trong nhật ký và trong câu "đang giữ cầu nối" của lệnh khác.</summary>
    internal const string TenViecMoShop = "Mở shop";

    private IMoShopXuLy? _boXuLyMoShop;

    /// <summary>
    /// CHỖ NỐI TEST: thân việc "mở shop" trên phiên cầu nối. Mặc định = <see cref="OrdersBridgeSession.MoShopAsync"/> — đường THẬT, phóng Brave. Test PHẢI thay bằng bản giả:
    /// khung (<see cref="ChayLatCatAsync"/>) dựng phiên cầu nối nhưng chỉ <c>MoShopAsync</c> mới phóng trình duyệt, nên thay đúng chỗ này là test được toàn bộ phần còn lại
    /// (S1, bận/Flash, mượn hồ sơ, khoá xuyên máy, kết cục) mà không mở Brave.
    /// </summary>
    internal Func<OrdersBridgeSession, OrdersLoginParams, long, string?, Action<string>?, CancellationToken, Task<KetQuaMoShop>> ThanMoShop { get; set; }
        = (phien, login, idShop, nhan, tienDo, ct) => phien.MoShopAsync(login, idShop, nhan, tienDo, ct);

    /// <summary>Cầu nối cho server pipe (<see cref="MoShopPipeServer"/>): marshal về UI thread rồi gọi <see cref="HoiMoShop"/> / <see cref="MoMoShopAsync"/>.</summary>
    public IMoShopXuLy BoXuLyMoShop => _boXuLyMoShop ??= new BoXuLyMoShopQuaVm(this);

    private sealed class BoXuLyMoShopQuaVm(AccountsViewModel vm) : IMoShopXuLy
    {
        public Task<MoShopTraLoi> HoiAsync(MoShopYeuCau yeuCau, CancellationToken ct)
            => vm.TrenUiAsync(() => Task.FromResult(vm.HoiMoShop(yeuCau)));

        public Task<MoShopTraLoi> MoAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
            => vm.TrenUiAsync(() => vm.MoMoShopAsync(yeuCau, tienDo, ct));
    }

    /// <summary>
    /// Chạy <paramref name="viec"/> trên UI thread (ngay nếu đã ở đó). Mọi ngoại lệ thành code <c>error</c> — hàm này KHÔNG ném (server pipe không được chết vì lỗi
    /// của VM). <paramref name="viec"/> trả khi nào thì TRẢ KHI ĐÓ: với <c>open</c> nó trả sau khi lượt đã xong (kết quả chờ ở callback kết cục).
    /// </summary>
    private Task<MoShopTraLoi> TrenUiAsync(Func<Task<MoShopTraLoi>> viec)
    {
        var tcs = new TaskCompletionSource<MoShopTraLoi>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Chay()
        {
            try
            {
                viec().ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully) { tcs.TrySetResult(t.Result); }
                    else { tcs.TrySetResult(LoiNoiBo(t.Exception?.GetBaseException())); }
                }, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(LoiNoiBo(ex));
            }
        }

        if (UiCoQuyen()) { Chay(); }
        else { UiXepHang(Chay); }
        return tcs.Task;
    }

    private static MoShopTraLoi LoiNoiBo(Exception? ex)
        => MoShopTraLoi.Tao(MoShopMa.Error, "Lỗi nội bộ app check đơn: " + (ex?.Message ?? "không rõ"));

    /// <summary>
    /// PURE (đọc trạng thái) — cầu nối đang bận gì? <c>null</c> = rảnh. Gói Flash Sale đang chạy → <c>flash</c>; lát cắt khác (kể cả một lượt "Mở shop" đang chạy) → <c>busy</c> kèm TÊN việc.
    /// Dùng CHUNG luật <see cref="LaGoiFlashDangGiuCauNoi"/> với lệnh hub — không có bản chép thứ hai.
    /// </summary>
    private (string Code, string Message)? CauNoiDangBan()
    {
        if (!DangChayFlashHoacCauNoi()) { return null; }
        if (LaGoiFlashDangGiuCauNoi()) { return (MoShopMa.Flash, CauTuChoiViUuTienFlash); }
        return (MoShopMa.Busy,
            $"Lượt '{TenLatCatDangChay}' đang giữ cầu nối — đợi nó xong (hoặc bấm 'Đóng cửa sổ' ở app check đơn) rồi thử lại.");
    }

    /// <summary>
    /// <b>X1</b> — mở shop có ĐỘNG TỚI check đơn không (<c>stopsCheck</c>): có phiên check đơn đang chạy / xếp hàng (mở shop sẽ DỪNG chúng) <b>HOẶC</b> có một lượt HOÃN chạy lại check đơn đang sống của bất kỳ
    /// tài khoản nào (sau Flash / lệnh Chạy từ hub / nhường khung đêm: check đơn đang NGỦ chờ tới mốc rồi mới mở lại). Chỉ ĐỌC các tập sẵn có (phiên đang chạy, tập `_dsTkDaDung`, lượt hoãn). Từ Y1 (vòng sửa 2) lượt hoãn tới mốc mà còn cửa sổ để lại thì CHUYỂN GIAO id sang `_dsTkDaDung` (không còn trong từ điển lượt hoãn),
    /// nên `stopsCheck` phải tính cả tập đó (<see cref="DangCoPhienThatSuDung"/>).
    /// </summary>
    private bool DangCoPhienCheckDon() => DangCoPhienThatSuDung() || DangCoLuotHoanChayLaiCheckDon();

    /// <summary>
    /// Check đơn ĐANG bị dừng thật: có phiên đang chạy / xếp hàng, hoặc có tài khoản bị một lượt mượn hồ sơ dừng và chờ chạy lại khi đóng cửa sổ (<c>_dsTkDaDung</c> — Y1: lượt hoãn tới mốc lúc cửa sổ còn mở thì
    /// bàn giao id vào đó, KHÔNG còn nằm trong <c>_dsTkDangHoanChayLai</c>; thiếu dòng này thì <c>stopsCheck</c> nói "không dừng gì" đúng lúc check đơn đang chờ cửa sổ). Gọi trên UI thread (HashSet của UI).
    /// </summary>
    private bool DangCoPhienThatSuDung() => _services.Sessions.Active.Count > 0 || _dsTkDaDung.Count > 0;

    /// <summary>Có lượt hoãn chạy lại check đơn đang SỐNG của tài khoản nào không (<c>_dsTkDangHoanChayLai</c> — sống từ lúc lên lịch tới lối ra thật của lượt, kể cả lúc đang nhường).</summary>
    private bool DangCoLuotHoanChayLaiCheckDon()
    {
        lock (_khoaHoan) { return _dsTkDangHoanChayLai.Count > 0; }
    }

    /// <summary>Câu nói thêm vào <c>query</c> khi có lượt hẹn chạy lại check đơn: "check đơn đang hẹn chạy lại lúc HH:mm". Rỗng khi không có lượt hoãn (hoặc chưa biết mốc).</summary>
    internal string CauLuotHenCheckDon()
    {
        if (!DangCoLuotHoanChayLaiCheckDon()) { return string.Empty; }
        // Z1: câu phải khớp hành vi Y1 — tới mốc mà cửa sổ còn mở thì chờ; đóng sớm hơn thì vẫn chạy ĐÚNG mốc (TraHoSo nhường cho lượt hẹn, không mở đúp). Đừng nói "dừng tới khi đóng cửa sổ" ở đây:
        // lượt hẹn này chưa dừng phiên nào.
        return MocHoanChayLaiDangCho is DateTime moc
            ? $" Check đơn đang hẹn chạy lại lúc {moc:HH:mm}. Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy lúc {moc:HH:mm}."
            : " Check đơn đang có lượt hẹn chạy lại. Nếu tới lúc đó cửa sổ còn mở thì chờ bạn đóng; đóng sớm hơn thì vẫn chạy đúng giờ hẹn.";
    }

    /// <summary><c>query</c>: S1 → rảnh/bận → cờ. KHÔNG đổi gì trên máy. Gọi trên UI thread.</summary>
    internal MoShopTraLoi HoiMoShop(MoShopYeuCau yeuCau)
    {
        var tim = TimTaiKhoanMoShop.Tim(yeuCau.SellerShopId, yeuCau.OrdersUsername, _services.Results.LayShopChoMoShop());
        if (tim.Code != MoShopMa.Ok)
        {
            return MoShopTraLoi.Tao(tim.Code, tim.Message);
        }

        var stops = DangCoPhienCheckDon();
        var closes = CuaSoXemDangMo;
        var hen = GioHenChayLai();              // N5/N11
        var chay = DangCoPhienThatSuDung();
        if (CauNoiDangBan() is { } ban)
        {
            return MoShopTraLoi.Tao(ban.Code, ban.Message, tim.Entry, tim.Account, stops, closes, pendingRun: hen, running: chay);
        }

        return MoShopTraLoi.Tao(MoShopMa.Ok, tim.Message + CauLuotHenCheckDon(), tim.Entry, tim.Account, stops, closes, pendingRun: hen, running: chay);
    }

    /// <summary>
    /// <b>N5/N11</b> — giờ <c>"HH:mm"</c> check đơn đang HẸN chạy lại: có lượt hoãn sống VÀ biết mốc; không thì <c>null</c> (không có lượt, hoặc chưa biết mốc — người nhận không đoán giờ). Gọi trên UI thread.
    /// </summary>
    internal string? GioHenChayLai()
        => DangCoLuotHoanChayLaiCheckDon() && MocHoanChayLaiDangCho is DateTime moc
            ? moc.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : null;

    /// <summary>
    /// <c>open</c>: S1 → rảnh/bận → <see cref="ChayLatCatAsync"/>. Trả khi lượt đã KẾT THÚC (kết cục của khung + thân lệnh gộp thành ĐÚNG MỘT kết quả). Gọi trên UI thread.
    /// <para><c>stopsCheck</c>/<c>closesWindow</c> của kết quả là điều lượt này đã làm / phải làm, đo NGAY TRƯỚC khi mượn hồ sơ (cùng nghĩa với <c>query</c>).</para>
    /// </summary>
    /// <param name="ct">Token của server pipe (= app đang đóng). <b>Cố ý chưa nối vào khung</b>: client đứt KHÔNG được huỷ lượt (cửa sổ là của người dùng), còn app đóng thì Job Object
    /// <c>KILL_ON_JOB_CLOSE</c> giết Brave và khung tự dọn qua đường huỷ sẵn có (<see cref="DongCuaSoXem"/> / Dừng).</param>
    internal Task<MoShopTraLoi> MoMoShopAsync(MoShopYeuCau yeuCau, Action<string> tienDo, CancellationToken ct)
    {
        var tim = TimTaiKhoanMoShop.Tim(yeuCau.SellerShopId, yeuCau.OrdersUsername, _services.Results.LayShopChoMoShop());
        if (tim.Code != MoShopMa.Ok || tim.AccountId is not long accountId)
        {
            return Task.FromResult(MoShopTraLoi.Tao(tim.Code == MoShopMa.Ok ? MoShopMa.Error : tim.Code, tim.Message));
        }

        // N5: `stopsCheck` của KẾT QUẢ open chỉ tính phiên THẬT SỰ bị dừng; lượt hẹn chưa dừng gì nên không tính (query vẫn tính cả lượt hẹn qua DangCoPhienCheckDon).
        var stops = DangCoPhienThatSuDung();
        var closes = CuaSoXemDangMo;
        // Z1: chỉ có lượt hẹn (chưa dừng phiên nào) ⇒ câu nhắc phải là câu hẹn, không phải "đang tạm dừng". Câu nhắc vẫn cần khi chỉ có lượt hẹn (nó sẽ chờ cửa sổ này đóng) nên dùng `coGiDeNhac`, không dùng `stops`.
        var coGiDeNhac = stops || DangCoLuotHoanChayLaiCheckDon();
        var cauHoan = stops ? null : CauLuotHenCheckDon();
        if (CauNoiDangBan() is { } ban)
        {
            // Không làm gì: cửa sổ (nếu có) vẫn y nguyên ⇒ windowOpen = closes (Z3).
            return Task.FromResult(ChotCuaSoSauLuot(MoShopTraLoi.Tao(ban.Code, ban.Message, tim.Entry, tim.Account, stops, closes), closes));
        }

        var tcs = new TaskCompletionSource<MoShopTraLoi>(TaskCreationOptions.RunContinuationsAsynchronously);
        MoShopTraLoi? ketQuaThan = null;
        var idShop = yeuCau.SellerShopId;

        var chay = ChayLatCatAsync(
            tenViec: TenViecMoShop,
            cauBatDau: $"Mở shop {idShop}: mở Brave sạch + extension bằng hồ sơ của tài khoản {tim.Account} (Product Man nhờ) → vào shop → để cửa sổ cho bạn thao tác.",
            trangThaiBatDau: $"Đang mở shop {idShop} — cookie hết hạn thì phải đăng nhập lại, có thể vài phút...",
            than: async (phien, login, c) =>
            {
                // Tài khoản vào thẳng CHƯA lưu shop_id: ép "shop đã lưu" = shop được yêu cầu để phiên từ chối shop đăng nhập khác TRƯỚC khi ghi DB. Không thì
                // một lần đăng nhập nhầm shop sẽ bị coi là "lần đầu" và GHIM shop sai làm shop của tài khoản (lần sau Mở shop sẽ tin nó).
                var loginMo = login.KieuDangNhap == KieuDangNhap.VaoThang && string.IsNullOrWhiteSpace(login.ShopIdDaLuu)
                    ? login with { ShopIdDaLuu = idShop.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                    : login;

                phien.MoTrangXoaSp = yeuCau.YDinh == MoShopYeuCau.YDinhXoaSp;   // "Mở shop để xoá": sau khi mở đúng shop, phiên chuyển cửa sổ sang danh sách SP + cờ cho extension
                var kq = await ThanMoShop(phien, loginMo, idShop, tim.ShopLogin, tienDo, c);
                ketQuaThan = MoShopTraLoi.Tao(kq.Code, kq.Message + NhacCheckDonConDung(kq, coGiDeNhac, tim.Entry, cauHoan), tim.Entry, tim.Account, stops, closes);
                return KetLuanLatCat.Chung($"Mở shop {idShop}: [{kq.Code}] {kq.Message}");
            },
            doVaoLuoiShops: true,
            accountIdChiDinh: accountId,
            choPhepVaoThang: true,
            // Z3: đo cửa sổ SAU khi khung đã dọn xong (callback này chạy CUỐI CÙNG): còn cửa sổ để lại ⇒ windowOpen=true, stopsCheck giữ; hết cửa sổ ⇒ lượt trả hồ sơ đã chạy lại check đơn ⇒ stopsCheck=false.
            baoKetCuc: ketCuc => tcs.TrySetResult(ChotCuaSoSauLuot(GhepKetQuaMoShop(ketCuc, ketQuaThan, tim.Entry, tim.Account, stops, closes), CuaSoXemDangMo)));

        // Khung ném ra ngoài (không nên: nó tự bắt) ⇒ vẫn phải có MỘT kết quả, không để client chờ 20 phút.
        chay.ContinueWith(t =>
        {
            if (t.IsFaulted) { tcs.TrySetResult(LoiNoiBo(t.Exception?.GetBaseException())); }
        }, TaskScheduler.Default);

        return tcs.Task;
    }

    /// <summary>
    /// <b>Z3</b> — chốt hai cờ của kết quả <c>open</c> THEO CỬA SỔ CÒN LẠI SAU LƯỢT: <c>windowOpen</c> = có cửa sổ Brave để lại không; <c>stopsCheck</c> = check đơn CÒN đang bị dừng vì cửa sổ đó
    /// (<c>stopsCheck</c> đo trước khi mượn hồ sơ AND còn cửa sổ — không còn cửa sổ thì <c>TraHoSo</c> đã chạy lại check đơn). PURE.
    /// </summary>
    internal static MoShopTraLoi ChotCuaSoSauLuot(MoShopTraLoi kq, bool conCuaSo)
        => kq with { WindowOpen = conCuaSo, StopsCheck = kq.StopsCheck && conCuaSo };

    /// <summary>
    /// <b>X7</b> — câu nhắc "check đơn còn dừng tới khi đóng cửa sổ" cho các lối ra mà cửa sổ ở lại mà người dùng dễ tưởng việc đã kết thúc: <c>at-picker</c>, <c>captcha</c>, <c>need-login</c>, và <c>wrong-shop</c>
    /// khi cửa sổ còn đứng trong shop sai (vào thẳng, hoặc tài khoản phụ KHÔNG đóng được tab sai). Chỉ khi lượt này ĐÃ dừng check đơn (<paramref name="stops"/>) VÀ còn cửa sổ SỐNG
    /// (<see cref="KetQuaMoShop.CuaSoConMo"/>): không còn cửa sổ thì khung đã trả hồ sơ, check đơn đã chạy lại — nói "còn dừng" lúc đó là nói sai.
    /// </summary>
    internal static string NhacCheckDonConDung(KetQuaMoShop kq, bool stops, string? entry, string? cauHoan = null)
    {
        if (!stops || !kq.CuaSoConMo) { return string.Empty; }
        var can = kq.Code switch
        {
            MoShopMa.AtPicker or MoShopMa.Captcha or MoShopMa.NeedLogin => true,
            MoShopMa.WrongShop => entry == MoShopLoiVao.TrucTiep
                || kq.Message.Contains(OrdersBridgeSession.MocKhongDongDuocTab, StringComparison.Ordinal),
            _ => false,
        };
        if (!can) { return string.Empty; }
        // Z1: lượt này CHƯA dừng phiên nào (chỉ có lượt hẹn) ⇒ nói đúng câu hẹn, không nói "đang tạm dừng".
        return !string.IsNullOrWhiteSpace(cauHoan)
            ? cauHoan
            : " Check đơn đang tạm dừng cho tới khi bạn đóng cửa sổ Brave này (nút 'Đóng cửa sổ' ở app check đơn) — lúc đó nó tự chạy lại.";
    }

    /// <summary>
    /// PURE — gộp kết cục của KHUNG với kết quả của THÂN lệnh thành đúng một kết quả. Khung chạy xong (<see cref="KieuKetCucLatCat.HoanTat"/>) và thân có kết quả ⇒ dùng kết quả
    /// của thân. Mọi lối ra khác (từ chối im lặng / không mượn được hồ sơ / huỷ / lỗi) thành code của hợp đồng, kèm câu giải thích.
    /// </summary>
    internal static MoShopTraLoi GhepKetQuaMoShop(
        KetCucLatCat ketCuc, MoShopTraLoi? ketQuaThan, string? entry, string? account, bool stops, bool closes)
    {
        if (ketCuc.Kieu == KieuKetCucLatCat.HoanTat && ketQuaThan is not null)
        {
            return ketQuaThan;
        }

        return ketCuc.Kieu switch
        {
            KieuKetCucLatCat.DangBan => MoShopTraLoi.Tao(MoShopMa.Busy,
                $"Lượt '{ketCuc.ThongDiep}' đang giữ cầu nối — đợi nó xong rồi thử lại.", entry, account),
            KieuKetCucLatCat.KhongMuonDuocHoSo => MoShopTraLoi.Tao(MoShopMa.Busy,
                (string.IsNullOrWhiteSpace(ketCuc.ThongDiep)
                    ? "Không mượn được hồ sơ của tài khoản (máy khác đang giữ, hoặc phiên check đơn chưa chịu dừng)"
                    : ketCuc.ThongDiep)
                // X2: "chưa mở gì" trơn là NÓI SAI khi đang còn cửa sổ để lại của lần mở trước — khung từ chối TRƯỚC khi đóng cửa sổ cũ nên nó VẪN MỞ, và nó thuộc về một tài khoản
                // (có thể là tài khoản khác với tài khoản vừa nhờ) mà máy khác có thể đang chạy.
                + (closes
                    ? " — chưa mở shop mới. Cửa sổ Brave của tài khoản trước vẫn còn mở (không bị đóng) và vẫn giữ khoá chạy của nó (máy khác chưa vào được tài khoản đó); đóng cửa sổ đó (hoặc chờ máy kia xong) rồi thử lại."
                    : " — chưa mở gì, thử lại sau."),
                entry, account, stops, closes),
            KieuKetCucLatCat.BiHuy => MoShopTraLoi.Tao(MoShopMa.Cancelled,
                "Lượt mở shop bị huỷ (đóng cửa sổ / dừng) — cửa sổ đã đóng.", entry, account, stops, closes),
            KieuKetCucLatCat.BiChanTinhNang => MoShopTraLoi.Tao(MoShopMa.Error,
                ketCuc.ThongDiep ?? "Tính năng này chưa hỗ trợ cho tài khoản đó.", entry, account),
            _ => MoShopTraLoi.Tao(MoShopMa.Error,
                "Lỗi khi mở shop: " + (string.IsNullOrWhiteSpace(ketCuc.ThongDiep) ? "không rõ" : ketCuc.ThongDiep), entry, account, stops, closes),
        };
    }
}
