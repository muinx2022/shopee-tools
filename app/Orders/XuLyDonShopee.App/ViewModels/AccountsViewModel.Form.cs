using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using XuLyDonShopee.App.Services;
using XuLyDonShopee.Core.Models;
using XuLyDonShopee.Core.Services;

namespace XuLyDonShopee.App.ViewModels;

/// <summary>
/// <b>Form Chi tiết</b> của màn Tài khoản (panel phải): các ô nhập, danh sách lựa chọn cố định, và ba thao tác
/// ghi dữ liệu — Lưu / Hủy (khôi phục) / nạp-xóa form.
/// <para>Là phần <c>partial</c> của <see cref="AccountsViewModel"/> — property công khai vẫn nằm trên VM chính
/// (XAML bind thẳng <c>EditEmail</c>/<c>EditPassword</c>/… và <c>SaveCommand</c>/<c>CancelCommand</c>).</para>
/// </summary>
public partial class AccountsViewModel
{
    /// <summary>Các lựa chọn trạng thái cho ComboBox.</summary>
    public static AccountStatus[] StatusOptions { get; } =
    {
        AccountStatus.ChuaKiemTra,
        AccountStatus.HoatDong,
        AccountStatus.BiKhoa
    };

    /// <summary>Một lựa chọn trong ComboBox "Kiểu đăng nhập": giá trị + nhãn tiếng Việt hiện trên form.</summary>
    public sealed record LuaChonKieuDangNhap(KieuDangNhap Kieu, string Nhan);

    /// <summary>Các lựa chọn kiểu đăng nhập cho ComboBox (thứ tự = thứ tự hiện; đầu tiên là mặc định).</summary>
    public static LuaChonKieuDangNhap[] KieuDangNhapOptions { get; } =
    {
        new(KieuDangNhap.Subaccount, "Subaccount (qua Nền tảng tài khoản phụ)"),
        new(KieuDangNhap.VaoThang, "Vào thẳng banhang.shopee.vn (shop riêng, tự đăng nhập)"),
    };

    /// <summary>Giá trị mặc định của địa chỉ lấy hàng khi tài khoản chưa chọn.</summary>
    public const string DefaultPickupAddress = "Thanh Hóa";

    /// <summary>Danh sách cố định địa chỉ lấy hàng cho ComboBox trên form.</summary>
    public static string[] PickupAddressOptions { get; } = ["Hà Nội", "TP Hồ Chí Minh", "Thanh Hóa"];

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private bool _isNew;

    /// <summary>Kiểu đăng nhập đang chọn trên form (lưu ở <c>accounts.login_type</c>). Mặc định
    /// <see cref="KieuDangNhap.Subaccount"/> — tài khoản mới và tài khoản cũ chạy y như trước.</summary>
    [ObservableProperty]
    private KieuDangNhap _editKieuDangNhap = KieuDangNhap.Subaccount;

    /// <summary>Form đang chọn kiểu "vào thẳng banhang": mật khẩu + email xác minh KHÔNG dùng (người dùng tự đăng
    /// nhập) nên XAML ẩn chúng và hiện dòng giải thích.</summary>
    public bool EditLaVaoThang => EditKieuDangNhap == KieuDangNhap.VaoThang;

    /// <summary>Nghịch đảo của <see cref="EditLaVaoThang"/> — cho XAML ẩn ô mật khẩu/email xác minh.</summary>
    public bool EditLaSubaccount => !EditLaVaoThang;

    partial void OnEditKieuDangNhapChanged(KieuDangNhap value)
    {
        OnPropertyChanged(nameof(EditLaVaoThang));
        OnPropertyChanged(nameof(EditLaSubaccount));
    }

    /// <summary>Dòng "Shop đã lưu" của tài khoản vào thẳng trên form: <c>tên (id …)</c>, hoặc <c>(chưa có)</c> — lần chạy
    /// kế sẽ ghim shop đang đăng nhập. Nhiều shop_id KHÁC NHAU (dữ liệu bất thường) thì nói thẳng, liệt kê hết.</summary>
    [ObservableProperty]
    private string _shopDaLuuText = "(chưa có)";

    /// <summary>Kiểu đăng nhập ĐÃ LƯU của tài khoản đang nạp trong form (null = form trống / tạo mới). Khác
    /// <see cref="EditKieuDangNhap"/> (ô combo, có thể đang sửa dở chưa lưu): shop_id chỉ có ý nghĩa với tài khoản ĐÃ là
    /// vào thẳng trong DB, nên nút "Quên shop đã lưu" bám vào cái này, không bám vào combo.</summary>
    private KieuDangNhap? _kieuDaLuuDangMo;

    /// <summary>Nút "Quên shop đã lưu" CHỈ hiện cho tài khoản ĐÃ LƯU là vào thẳng (không phải form tạo mới, không phải combo chưa lưu).</summary>
    public bool CoTheQuenShop => _kieuDaLuuDangMo == KieuDangNhap.VaoThang && IsEditing && !IsNew;

    /// <summary>PURE — dựng dòng <see cref="ShopDaLuuText"/> từ các shop đã có shop_id.</summary>
    internal static string DungShopDaLuuText(IReadOnlyList<(string ShopId, string? ShopName)> shops)
    {
        var rieng = shops.GroupBy(s => s.ShopId, StringComparer.Ordinal).Select(g => g.First()).ToList();
        string Mot((string ShopId, string? ShopName) s)
            => string.IsNullOrWhiteSpace(s.ShopName) ? $"id {s.ShopId}" : $"{s.ShopName} (id {s.ShopId})";
        return rieng.Count switch
        {
            0 => "(chưa có)",
            1 => Mot(rieng[0]),
            _ => "BẤT THƯỜNG — " + string.Join("; ", rieng.Select(Mot)) + " (bấm \"Quên shop đã lưu\" rồi chạy lại)",
        };
    }

    /// <summary>Nạp lại <see cref="ShopDaLuuText"/> từ DB cho tài khoản đang nạp trong form.</summary>
    private void NapShopDaLuu()
        => ShopDaLuuText = _editingId is long id ? DungShopDaLuuText(_services.Results.LayShopDaLuu(id)) : "(chưa có)";

    [ObservableProperty]
    private string _editEmail = string.Empty;

    [ObservableProperty]
    private string _editPassword = string.Empty;

    [ObservableProperty]
    private string _editCookie = string.Empty;

    /// <summary>Địa chỉ lấy hàng mặc định của tài khoản (chọn từ <see cref="PickupAddressOptions"/>).</summary>
    [ObservableProperty]
    private string _editPickupAddress = DefaultPickupAddress;

    /// <summary>Email xác minh (hộp thư Hotmail/Outlook nhận mail xác minh Shopee — để trống = không dùng).</summary>
    [ObservableProperty]
    private string _editVerifyEmail = string.Empty;

    /// <summary>Mật khẩu hộp thư email xác minh (để trống = không dùng).</summary>
    [ObservableProperty]
    private string _editVerifyEmailPassword = string.Empty;

    [ObservableProperty]
    private AccountStatus _editStatus = AccountStatus.ChuaKiemTra;

    [ObservableProperty]
    private string? _createdAtText;

    [ObservableProperty]
    private string? _updatedAtText;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _showPassword;

    /// <summary>Hiện/ẩn mật khẩu email xác minh (nút 👁 riêng của card "EMAIL XÁC MINH").</summary>
    [ObservableProperty]
    private bool _showVerifyEmailPassword;

    /// <summary>Panel phải hiện chữ mờ khi không ở chế độ xem/sửa.</summary>
    public bool ShowPlaceholder => !IsEditing;

    /// <summary>True nếu tài khoản đang có cookie đăng nhập — dùng để hiện trạng thái gọn ("đã có/chưa có")
    /// thay cho ô hiển thị chuỗi cookie thô (đỡ dài form).</summary>
    public bool HasCookie => !string.IsNullOrWhiteSpace(EditCookie);

    /// <summary>Id của tài khoản đang được nạp trong form (null = form trống / tạo mới).</summary>
    private long? _editingId;

    partial void OnIsEditingChanged(bool value)
    {
        OnPropertyChanged(nameof(CoTheQuenShop));
        OnPropertyChanged(nameof(ShowPlaceholder));
        OnPropertyChanged(nameof(CanStopSeller));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanRun));
    }

    partial void OnIsNewChanged(bool value)
    {
        OnPropertyChanged(nameof(CoTheQuenShop));
        OnPropertyChanged(nameof(CanStopSeller));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanRun));
    }

    partial void OnEditCookieChanged(string value) => OnPropertyChanged(nameof(HasCookie));

    [RelayCommand]
    private void Save()
    {
        // User đăng nhập: có thể là email HOẶC tên đăng nhập bất kỳ (vd shopee_user01).
        // Chỉ bắt buộc không rỗng và không trùng; KHÔNG ép định dạng email nữa.
        var user = EditEmail?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(user))
        {
            ErrorMessage = "Tên đăng nhập (user) không được để trống.";
            return;
        }

        // Kiểu "vào thẳng banhang": người dùng TỰ đăng nhập trên Brave nên mật khẩu KHÔNG bắt buộc (tên đăng nhập
        // vẫn bắt buộc + duy nhất — nó là NHÃN shop). Kiểu subaccount giữ nguyên luật cũ.
        if (EditKieuDangNhap == KieuDangNhap.Subaccount && string.IsNullOrEmpty(EditPassword))
        {
            ErrorMessage = "Mật khẩu không được để trống.";
            return;
        }

        var duplicated = _all.Any(a =>
            a.Id != (_editingId ?? -1) &&
            string.Equals(a.Email, user, StringComparison.OrdinalIgnoreCase));
        if (duplicated)
        {
            ErrorMessage = "Tài khoản này đã tồn tại ở một tài khoản khác.";
            return;
        }

        ErrorMessage = null;

        Account account;
        if (IsNew || _editingId is null)
        {
            // Phone/Note/ProxyKey KHÔNG có ô nhập trên form (đã bỏ) → tài khoản mới để null như mặc định model.
            account = new Account
            {
                Email = user,
                Password = EditPassword,
                Cookie = NullIfEmpty(EditCookie),
                PickupAddress = EditPickupAddress,
                VerifyEmail = EditVerifyEmail?.Trim() ?? "",
                VerifyEmailPassword = EditVerifyEmailPassword ?? "",
                KieuDangNhap = EditKieuDangNhap,
                Status = EditStatus
            };
            _services.Accounts.Insert(account);
        }
        else
        {
            var existing = _services.Accounts.GetById(_editingId.Value);
            if (existing is null)
            {
                // Đã bị xóa ở đâu đó — báo lỗi và làm mới danh sách.
                ErrorMessage = "Không tìm thấy tài khoản để cập nhật (có thể đã bị xóa).";
                Reload();
                return;
            }

            // ĐỔI KIỂU ĐĂNG NHẬP của tài khoản ĐÃ CÓ: hồ sơ Brave đang mang cookie của kiểu CŨ (cookie subaccount kéo vào
            // shop "sticky" sai ở kiểu mới, và ngược lại) nên phải dọn hồ sơ — mà dọn thì hồ sơ phải RẢNH. Phiên/lát cắt
            // của tài khoản này đang giữ hồ sơ ⇒ TỪ CHỐI lưu (chưa ghi gì), bắt dừng phiên trước.
            var doiKieu = existing.KieuDangNhap != EditKieuDangNhap;
            if (doiKieu)
            {
                var tuChoi = CauTuChoiDoiKieuDangNhap(
                    existing.KieuDangNhap, EditKieuDangNhap,
                    phienDangChay: _services.Sessions.IsRunning(existing.Id),
                    dangGiuHoSo: TaiKhoanDangGiuHoSo(existing.Id),
                    chiCuaSoListShopGiu: ChiCuaSoListShopDangGiu(existing.Id),
                    chiMarketingGiu: ChiMarketingDangGiu(existing.Id));
                if (tuChoi is not null)
                {
                    ErrorMessage = tuChoi;
                    return;
                }

                // DỌN HỒ SƠ TRƯỚC KHI LƯU, và dọn HỎNG thì KHÔNG lưu gì (giữ kiểu cũ + mọi ô sửa dở): hồ sơ còn cookie của kiểu
                // cũ mà kiểu mới đã được lưu thì lần chạy đầu sẽ chấp nhận shop "sticky" sai — đúng cái việc dọn sinh ra để
                // chặn. Báo lỗi ra UI để người dùng đóng cửa sổ Brave còn sót rồi bấm Lưu lại.
                if (!DonHoSoDeDoiKieuDangNhap(existing))
                {
                    return;
                }
            }

            // Nhãn shop của tài khoản vào thẳng = tên đăng nhập: sửa tên (kể cả đổi hoa/thường) thì CHUYỂN nhãn các dòng shop /
            // mốc check cuối sang nhãn mới sau khi lưu, kẻo mốc trả hàng, banner, đếm ngày tách đôi theo nhãn cũ/mới.
            var nhanCu = (existing.Email ?? string.Empty).Trim();
            var doiNhanShop = !doiKieu && existing.KieuDangNhap == KieuDangNhap.VaoThang
                              && !string.Equals(nhanCu, user, StringComparison.Ordinal);
            if (doiNhanShop)
            {
                // CHẶN khi phiên/lát cắt của tài khoản đang giữ hồ sơ — cùng điều kiện với đổi kiểu. Phiên đang chạy giữ `acc` CŨ
                // (tên cũ) và vẫn ghi dòng shop / mốc trả hàng / banner dưới nhãn cũ ⇒ nhãn tách đôi, cờ tra_hang_con_sot rơi về 0,
                // có thể mất mã trả hàng. Chưa ghi gì xuống DB ở thời điểm này.
                var tuChoiTen = CauTuChoiDoiTenDangNhap(
                    phienDangChay: _services.Sessions.IsRunning(existing.Id), dangGiuHoSo: TaiKhoanDangGiuHoSo(existing.Id),
                    chiCuaSoListShopGiu: ChiCuaSoListShopDangGiu(existing.Id),
                    chiMarketingGiu: ChiMarketingDangGiu(existing.Id));
                if (tuChoiTen is not null)
                {
                    ErrorMessage = tuChoiTen;
                    return;
                }
            }

            // Phone/Note/ProxyKey KHÔNG có ô nhập trên form → KHÔNG gán lại, giữ NGUYÊN giá trị vừa đọc từ DB
            // (existing đến từ GetById). Gán qua form rỗng sẽ XOÁ dữ liệu người dùng đã có trong bảng.
            existing.Email = user;
            existing.Password = EditPassword;
            existing.Cookie = NullIfEmpty(EditCookie);
            existing.PickupAddress = EditPickupAddress;
            existing.VerifyEmail = EditVerifyEmail?.Trim() ?? "";
            existing.VerifyEmailPassword = EditVerifyEmailPassword ?? "";
            existing.Status = EditStatus;
            existing.KieuDangNhap = EditKieuDangNhap;
            _services.Accounts.Update(existing);
            account = existing;
            if (doiKieu)
            {
                DonShopSauDoiKieuDangNhap(existing);
            }
            else if (doiNhanShop)
            {
                ChuyenNhanShopSangTenMoi(existing.Id, nhanCu, user);
            }
        }

        // Trạng thái nhất quán ngay sau khi ghi: form đang giữ đúng bản ghi vừa lưu.
        IsNew = false;
        _editingId = account.Id;

        // Nạp lại toàn bộ từ DB (lấy CreatedAt/UpdatedAt chuẩn).
        _all = _services.Accounts.GetAll();
        var saved = _all.FirstOrDefault(a => a.Id == account.Id);

        // Nếu bộ lọc hiện tại đang ẩn bản ghi vừa lưu → xóa từ khóa để nó luôn hiển thị và chọn được.
        if (saved != null && !PassesFilter(saved, SearchText))
        {
            _isRefreshing = true;
            SearchText = string.Empty;
            _isRefreshing = false;
        }

        RefreshList(account.Id);

        if (saved != null)
        {
            LoadIntoForm(saved);
            IsEditing = true;
        }
    }

    /// <summary>
    /// CHỖ NỐI: dọn (xoá + tạo lại rỗng) thư mục hồ sơ trình duyệt. Production = <see cref="ProfileJanitor.TryResetDirectory"/>;
    /// test rót hàm giả để KHÔNG xoá đĩa thật mà vẫn đo được "có gọi dọn không, với đường dẫn nào".
    /// Trả <c>false</c> khi dọn hỏng (hồ sơ đang bị giữ khoá, đường dẫn sai…).
    /// </summary>
    internal Func<string, Action<string>?, bool> DonHoSoTrinhDuyet { get; set; }
        = (dir, log) => ProfileJanitor.TryResetDirectory(dir, log);

    /// <summary>
    /// PURE — có từ chối lưu khi ĐỔI kiểu đăng nhập không. <c>null</c> = cho lưu (không đổi kiểu, hoặc hồ sơ đang rảnh).
    /// <para>Hồ sơ "đang bị giữ" khi phiên check đơn của tài khoản đang chạy, HOẶC một lát cắt cầu nối / cửa sổ "Mở list
    /// shop" của nó đang mở (<paramref name="dangGiuHoSo"/>). Dọn hồ sơ lúc đó là xoá thư mục dưới chân một Brave
    /// đang chạy — và nếu dọn hỏng thì kiểu mới đã lưu mà cookie cũ còn nguyên, đúng cái việc dọn sinh ra để tránh.</para>
    /// </summary>
    internal static string? CauTuChoiDoiKieuDangNhap(
        KieuDangNhap cu, KieuDangNhap moi, bool phienDangChay, bool dangGiuHoSo,
        bool chiCuaSoListShopGiu = false, bool chiMarketingGiu = false)
        => cu != moi && (phienDangChay || dangGiuHoSo)
            ? (!phienDangChay && chiMarketingGiu ? CauMarketingDangGiu("đổi kiểu đăng nhập")
                : !phienDangChay && chiCuaSoListShopGiu ? CauCuaSoListShopDangGiu("đổi kiểu đăng nhập")
                : "Dừng phiên của tài khoản này trước khi đổi kiểu đăng nhập.")
            : null;

    /// <summary>PURE — câu từ chối khi người giữ hồ sơ DUY NHẤT là cửa sổ list shop (làn Xem) của Product Man: nút "Đóng cửa sổ" / Dừng của check đơn KHÔNG đóng được nó (chốt 2026-12-10), phải đóng bên Product Man.</summary>
    internal static string CauCuaSoListShopDangGiu(string viecDinhLam)
        => $"Cửa sổ list shop của tài khoản này đang mở bên Product Man — bấm 'Đóng list shop' ở ribbon Product Man rồi thử lại ({viecDinhLam}).";

    /// <summary>PURE — câu từ chối khi tài khoản đang mở trình duyệt bên tab Marketing (hồ sơ riêng <c>profiles/marketing/</c>): phải dừng/đóng bên tab Marketing trước khi đổi hồ sơ.</summary>
    internal static string CauMarketingDangGiu(string viecDinhLam)
        => $"Tài khoản này đang chạy bên tab Marketing — bấm 'Dừng' hoặc 'Đóng cửa sổ' ở ribbon Marketing rồi thử lại ({viecDinhLam}).";

    /// <summary>PURE — từ chối đổi TÊN ĐĂNG NHẬP (= nhãn shop) của tài khoản vào thẳng khi phiên hoặc lát cắt/cửa sổ của nó đang giữ
    /// hồ sơ (cùng điều kiện với <see cref="CauTuChoiDoiKieuDangNhap"/>). <c>null</c> = cho đổi.</summary>
    internal static string? CauTuChoiDoiTenDangNhap(
        bool phienDangChay, bool dangGiuHoSo, bool chiCuaSoListShopGiu = false, bool chiMarketingGiu = false)
        => phienDangChay || dangGiuHoSo
            ? (!phienDangChay && chiMarketingGiu ? CauMarketingDangGiu("đổi tên đăng nhập")
                : !phienDangChay && chiCuaSoListShopGiu ? CauCuaSoListShopDangGiu("đổi tên đăng nhập")
                : "Dừng phiên của tài khoản này trước khi đổi tên đăng nhập.")
            : null;

    /// <summary>PURE — từ chối "Quên shop đã lưu". Câu NÓI ĐÚNG việc phải làm: phiên đang chạy thì dừng phiên; cửa sổ "Mở list
    /// shop" còn để lại thì ĐÓNG cửa sổ; lát cắt đang chạy thì đợi xong. <c>null</c> = cho quên.</summary>
    internal static string? CauTuChoiQuenShop(
        bool phienDangChay, bool latCatDangChay, bool cuaSoXemDangMo,
        bool cuaSoListShopDangMo = false, bool marketingDangMo = false)
        => phienDangChay ? "Dừng phiên của tài khoản này trước khi quên shop đã lưu."
            : cuaSoXemDangMo && !latCatDangChay ? "Đóng cửa sổ lát cắt của tài khoản này (nút 'Đóng cửa sổ') trước khi quên shop đã lưu."
            : latCatDangChay ? "Lát cắt (Chạy thử) của tài khoản này đang chạy — đợi xong hoặc bấm 'Đóng cửa sổ' rồi quên shop đã lưu."
            : cuaSoListShopDangMo ? CauCuaSoListShopDangGiu("quên shop đã lưu")
            : marketingDangMo ? CauMarketingDangGiu("quên shop đã lưu")
            : null;

    /// <summary>Tài khoản đang chọn ở màn Tài khoản (shell đưa cho Product Man làm mặc định của ô chọn tài khoản ở nhóm "Tự động"); null = chưa chọn / đang thêm mới.</summary>
    public long? TaiKhoanDangChon => _editingId;

    /// <summary>Cửa sổ list shop (làn Xem, Product Man) của <paramref name="accountId"/> đang giữ hồ sơ Brave? Hỏi qua <see cref="ICuaSoXemGuard"/> (chưa gắn ⇒ không).</summary>
    private bool CuaSoListShopDangGiu(long accountId)
    {
        try { return _services.CuaSoXemGuard?.ThuocTaiKhoan(accountId) == true; }
        catch { return false; }
    }

    /// <summary>Làn Marketing của <paramref name="accountId"/> đang giữ hồ sơ Brave? Hỏi qua <see cref="AppServices.MarketingGuard"/> (chưa gắn ⇒ không).</summary>
    private bool MarketingDangGiu(long accountId)
    {
        try { return _services.MarketingGuard?.ThuocTaiKhoan(accountId) == true; }
        catch { return false; }
    }

    /// <summary>Lý do từ chối "Quên shop đã lưu" ngay lúc này (đọc trạng thái THẬT mỗi lần gọi) — <c>null</c> = được.</summary>
    private string? TuChoiQuenShopLucNay(long accountId)
        => CauTuChoiQuenShop(
            _services.Sessions.IsRunning(accountId),
            LatCatDangChayThuocTaiKhoan(_bridgeRunning, TaiKhoanLatCatDangChay, accountId),
            CuaSoXemDangMo && _pocAccountId == accountId,
            CuaSoListShopDangGiu(accountId),
            MarketingDangGiu(accountId));

    /// <summary>Người giữ hồ sơ của <paramref name="accountId"/> CHỈ là cửa sổ list shop của Product Man (không phiên / lát cắt / cửa sổ lát cắt chính)? Khi đó nút của check đơn không đóng được nó.</summary>
    private bool ChiCuaSoListShopDangGiu(long accountId)
        => CuaSoListShopDangGiu(accountId)
           && !LatCatDangChayThuocTaiKhoan(_bridgeRunning, TaiKhoanLatCatDangChay, accountId)
           && !(CuaSoXemDangMo && _pocAccountId == accountId);

    /// <summary>Người giữ hồ sơ của <paramref name="accountId"/> CHỈ là làn Marketing (không phiên / lát cắt / cửa sổ lát cắt chính / Product Man)?</summary>
    private bool ChiMarketingDangGiu(long accountId)
        => MarketingDangGiu(accountId)
           && !LatCatDangChayThuocTaiKhoan(_bridgeRunning, TaiKhoanLatCatDangChay, accountId)
           && !(CuaSoXemDangMo && _pocAccountId == accountId)
           && !CuaSoListShopDangGiu(accountId);

    /// <summary>Lát cắt cầu nối, cửa sổ lát cắt để lại (hồ sơ chính), cửa sổ xem (Product Man) hoặc làn Marketing của
    /// <paramref name="accountId"/> đang giữ hồ sơ Brave.</summary>
    private bool TaiKhoanDangGiuHoSo(long accountId)
        => LatCatDangChayThuocTaiKhoan(_bridgeRunning, TaiKhoanLatCatDangChay, accountId)
           || (CuaSoXemDangMo && _pocAccountId == accountId)
           || CuaSoListShopDangGiu(accountId)
           || MarketingDangGiu(accountId);

    /// <summary>
    /// Dọn (xoá + tạo lại rỗng) hồ sơ Brave của <paramref name="acc"/> TRƯỚC khi lưu việc đổi kiểu đăng nhập — cookie của
    /// kiểu cũ kéo vào shop sai ở kiểu mới nên hồ sơ phải sạch. Trả <c>true</c> = đã dọn, được phép lưu. Dọn HỎNG ⇒
    /// <c>false</c> + <see cref="ErrorMessage"/> + nhật ký, và caller KHÔNG được lưu gì (không nuốt im).
    /// </summary>
    private bool DonHoSoDeDoiKieuDangNhap(Account acc)
    {
        var baseDir = System.IO.Path.GetDirectoryName(_services.Database.Path) ?? ".";
        var email = acc.Email;
        // Cookie kiểu cũ nằm ở CẢ BA hồ sơ (chính + hồ sơ xem Product Man + hồ sơ Marketing): dọn cả ba, một bên hỏng ⇒ không lưu.
        var dirChinh = BrowserProfilePaths.ForAccount(baseDir, acc.Id, BrowserLocator.LoaiHoSo);
        var dirXem = BrowserProfilePaths.ForAccountXem(baseDir, acc.Id, BrowserLocator.LoaiHoSo);
        var dirMkt = BrowserProfilePaths.ForAccountMarketing(baseDir, acc.Id, BrowserLocator.LoaiHoSo);
        string? dirHong = null;
        foreach (var d in new[] { dirChinh, dirXem, dirMkt })
        {
            bool dOk;
            try { dOk = DonHoSoTrinhDuyet(d, m => _services.Log.Append(email, m)); }
            catch (Exception ex)
            {
                _services.Log.Append(email, "Dọn hồ sơ Brave khi đổi kiểu đăng nhập lỗi: " + ex.ToString());
                dOk = false;
            }
            if (!dOk) { dirHong ??= d; }
        }

        if (dirHong is not null)
        {
            ErrorMessage = "KHÔNG dọn được hồ sơ trình duyệt của tài khoản nên CHƯA đổi kiểu đăng nhập (giữ kiểu cũ) — "
                           + $"đóng mọi cửa sổ Brave của tài khoản này rồi bấm Lưu lại; nếu vẫn lỗi hãy xoá thủ công thư mục: {dirHong}";
            _services.Log.Append(email, ErrorMessage);
            return false;
        }
        return true;
    }

    /// <summary>
    /// Tài khoản vào thẳng vừa ĐỔI tên đăng nhập (= nhãn shop): chuyển nhãn ở mọi bảng khoá theo nhãn
    /// (<see cref="Core.Data.ResultsRepository.DoiNhanShop"/>) và mốc "shop check cuối" nếu nó đang trỏ nhãn cũ.
    /// <b>shop_id đã lưu đi theo dòng</b> (và còn tra được theo tài khoản nữa) nên đổi tên không lách được việc kiểm shop.
    /// </summary>
    private void ChuyenNhanShopSangTenMoi(long accountId, string nhanCu, string nhanMoi)
    {
        _services.Results.DoiNhanShop(accountId, nhanCu, nhanMoi);
        var moc = _services.Accounts.GetLastCheckedShop(accountId);
        if (moc is not null && string.Equals(moc, nhanCu, StringComparison.OrdinalIgnoreCase))
        {
            _services.Accounts.SetLastCheckedShop(accountId, nhanMoi);
        }
        _services.Log.Append(nhanMoi, $"Đã đổi tên đăng nhập '{nhanCu}' → '{nhanMoi}': chuyển nhãn shop + mốc check cuối sang tên mới.");
        _services.RaiseShopListChanged(accountId, luotChayMoi: false);
    }

    /// <summary>CHỖ NỐI: hộp xác nhận "Quên shop đã lưu" — production là <see cref="DialogService.ConfirmAsync"/> (modal WPF).</summary>
    internal Func<string, Task<bool>> XacNhanQuenShop { get; set; }
        = msg => DialogService.ConfirmAsync("Quên shop đã lưu", msg);

    /// <summary>
    /// <b>"Quên shop đã lưu"</b> (chỉ tài khoản vào thẳng): xoá shop_id đã ghim để LẦN CHẠY KẾ coi là lần đầu và ghim shop đang
    /// đăng nhập. Đây là lối thoát khi shop ghim nhầm từ lần đầu (đăng nhập sai tài khoản) — thiếu nó, phiên dừng vì "khác
    /// shop đã lưu" sẽ KHÔNG CÓ cách gỡ. Có hỏi xác nhận; TỪ CHỐI khi phiên/lát cắt của tài khoản đang chạy (đang đọc/ghi shop_id).
    /// </summary>
    [RelayCommand]
    private async Task QuenShopDaLuu()
    {
        if (_editingId is not long id || _services.Accounts.GetById(id) is not { KieuDangNhap: KieuDangNhap.VaoThang } acc)
        {
            return;
        }

        if (TuChoiQuenShopLucNay(id) is { } tuChoi)
        {
            ErrorMessage = tuChoi;
            return;
        }

        var daLuu = _services.Results.LayShopDaLuu(id);
        // T9: thoát sớm CHỈ khi thật sự không còn gì để dọn — tài khoản không có shop_id mà còn sp_shop_id / cờ đã-tự-ghép của shop cũ thì "Quên shop" vẫn phải dọn các cột đó.
        if (daLuu.Count == 0 && !_services.Results.CoDauVetCanQuenShop(id))
        {
            ErrorMessage = null;
            BusyStatus = "Tài khoản chưa lưu shop nào — lần chạy tới sẽ ghim shop đang đăng nhập.";
            return;
        }

        var cau = $"Quên shop đã lưu của tài khoản {acc.Email}: {(daLuu.Count == 0 ? "(chưa có shop_id nào — chỉ dọn dấu vết đồng bộ SP còn lại)" : DungShopDaLuuText(daLuu))}?\n\n"
                  + "Lần chạy kế app sẽ coi shop ĐANG ĐĂNG NHẬP trong trình duyệt là shop của tài khoản này. "
                  + "Chỉ làm khi shop đã lưu là SAI (lần đầu đăng nhập nhầm tài khoản).\n\n"
                  + BoGhepNhac;
        if (!await XacNhanQuenShop(cau))
        {
            return;
        }

        // KIỂM LẠI sau khi chờ hộp xác nhận: hộp là modal, mở bao lâu tuỳ người dùng — trong lúc đó phiên có thể đã chạy lại / cửa
        // sổ "Mở list shop" đã mở, và xoá shop_id dưới chân một phiên đang đọc/ghi nó là đúng việc nút này bị cấm.
        if (TuChoiQuenShopLucNay(id) is { } tuChoiSauHoi)
        {
            ErrorMessage = tuChoiSauHoi;
            return;
        }

        var soDong = _services.Results.XoaShopIdCuaTaiKhoan(id);
        _services.Log.Append(acc.Email, $"Đã QUÊN shop đã lưu ({soDong} dòng) — lần chạy kế coi là lần đầu, ghim shop đang đăng nhập. "
            + "Đã xoá luôn mọi dấu vết đồng bộ SP của tài khoản này (shop_id đã xác minh, cờ đã-tự-ghép…). "
            + BoGhepNhac);
        ErrorMessage = null;
        NapShopDaLuu();
        UpdateSelectedSessionStatus();
        BusyStatus = "Đã quên shop đã lưu. " + BoGhepNhac;   // SAU UpdateSelectedSessionStatus (nó đặt lại BusyStatus theo phiên) — câu nhắc phải còn trên UI
    }

    /// <summary>Câu nhắc hiện NGAY trên UI (hộp xác nhận + dòng trạng thái) khi quên shop (vòng sửa 2, T9): app không tự gỡ ghép trên Hub.</summary>
    internal const string BoGhepNhac =
        "Nếu shop CŨ đã được ghép với một shop check đơn trong Product Man thì vào đó bấm \"Bỏ ghép\" — app KHÔNG tự gỡ ghép trên Hub.";

    /// <summary>
    /// Sau khi ĐỔI kiểu đăng nhập đã lưu: xoá các dòng <c>account_shops</c> của kiểu cũ (shop picker của subaccount, hoặc
    /// shop_id của lối vào thẳng — không còn ý nghĩa với kiểu mới, và shop_id cũ còn nằm đó thì lần chạy đầu sẽ bị so với
    /// một shop không phải của tài khoản) và xoá mốc "shop check cuối" (nhãn shop đổi theo kiểu).
    /// </summary>
    private void DonShopSauDoiKieuDangNhap(Account acc)
    {
        var soDong = _services.Results.XoaShopCuaTaiKhoan(acc.Id);
        _services.Accounts.SetLastCheckedShop(acc.Id, null);
        _services.RaiseShopListChanged(acc.Id);
        _services.Log.Append(acc.Email,
            $"Đã đổi kiểu đăng nhập sang {(acc.KieuDangNhap == KieuDangNhap.VaoThang ? "vào thẳng banhang" : "subaccount")} — "
            + $"đã dọn hồ sơ trình duyệt và xoá {soDong} dòng shop của kiểu cũ (lần chạy tới phải đăng nhập lại).");
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsNew)
        {
            IsNew = false;
            IsEditing = false;
            ClearForm();
        }
        else if (_editingId is long id)
        {
            var record = _all.FirstOrDefault(a => a.Id == id) ?? _services.Accounts.GetById(id);
            if (record != null)
            {
                LoadIntoForm(record);
            }
        }
    }

    [RelayCommand]
    private void ToggleShowPassword() => ShowPassword = !ShowPassword;

    [RelayCommand]
    private void ToggleShowVerifyEmailPassword() => ShowVerifyEmailPassword = !ShowVerifyEmailPassword;

    private void LoadIntoForm(Account a)
    {
        _editingId = a.Id;
        EditEmail = a.Email;
        EditPassword = a.Password;
        EditCookie = a.Cookie ?? string.Empty;
        // Giá trị lạ/null (bản ghi cũ hoặc ngoài danh sách) → về mặc định, tránh ComboBox trống.
        EditPickupAddress = PickupAddressOptions.Contains(a.PickupAddress ?? "")
            ? a.PickupAddress!
            : DefaultPickupAddress;
        EditVerifyEmail = a.VerifyEmail ?? string.Empty;
        EditVerifyEmailPassword = a.VerifyEmailPassword ?? string.Empty;
        EditKieuDangNhap = a.KieuDangNhap;
        _kieuDaLuuDangMo = a.KieuDangNhap;
        OnPropertyChanged(nameof(CoTheQuenShop));
        NapShopDaLuu();
        EditStatus = a.Status;
        CreatedAtText = FormatDate(a.CreatedAt);
        UpdatedAtText = FormatDate(a.UpdatedAt);
        ErrorMessage = null;
        ShowPassword = false;
        ShowVerifyEmailPassword = false;
        UpdateSelectedSessionStatus();
    }

    private void ClearForm()
    {
        _editingId = null;
        EditEmail = string.Empty;
        EditPassword = string.Empty;
        EditCookie = string.Empty;
        EditPickupAddress = DefaultPickupAddress;
        EditVerifyEmail = string.Empty;
        EditVerifyEmailPassword = string.Empty;
        EditKieuDangNhap = KieuDangNhap.Subaccount;
        _kieuDaLuuDangMo = null;
        OnPropertyChanged(nameof(CoTheQuenShop));
        ShopDaLuuText = "(chưa có)";
        EditStatus = AccountStatus.ChuaKiemTra;
        CreatedAtText = null;
        UpdatedAtText = null;
        ErrorMessage = null;
        ShowPassword = false;
        ShowVerifyEmailPassword = false;
        UpdateSelectedSessionStatus();
    }

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FormatDate(DateTime utc)
        => utc == default ? string.Empty : utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
}
