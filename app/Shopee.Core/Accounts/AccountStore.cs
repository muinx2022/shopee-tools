using Shopee.Core.Infrastructure;

namespace Shopee.Core.Accounts;

/// <summary>
/// Kho tài khoản Shopee của Harvest: file RIÊNG <c>&lt;WorkspaceRoot&gt;\harvest\accounts.json</c> (xem <see cref="HarvestAccountRepo"/>;
/// lần đầu tự nhập MỘT LẦN từ DB ShopeeBackend cũ nếu có). Sửa thẳng ở màn Tài khoản &amp; Proxy.
/// API công khai: Accounts, Find, Add, Remove, ReplaceAll, Reload, Save, SaveOverlayOnly, Changed.
/// </summary>
public sealed class AccountStore
{
    private static readonly Lazy<AccountStore> _shared = new(() => new AccountStore(HarvestAccountRepo.Shared));
    public static AccountStore Shared => _shared.Value;

    private readonly HarvestAccountRepo _repo;
    private readonly object _lock = new();
    private readonly List<ShopeeAccount> _accounts = [];

    /// <summary>Phát khi danh sách thay đổi (thêm/xóa/lưu/nạp lại) để các ViewModel khác làm mới.</summary>
    public event Action? Changed;

    /// <summary>Lỗi nạp file (null = ổn). Có lỗi thì mọi thao tác ghi trả false, KHÔNG ghi đè file hỏng.</summary>
    public string? LoadError => _repo.LoadError;

    /// <summary>Lần nhập MỘT LẦN từ ShopeeBackend cũ hỏng / chưa đủ (kho vẫn ghi được). null = ổn. Xem <see cref="HarvestAccountRepo.ImportNotice"/>.</summary>
    public string? ImportNotice => _repo.ImportNotice;

    /// <summary>Còn bấm "Nhập lại từ ShopeeBackend" được (kho chưa lưu gì, DB cũ còn đó).</summary>
    public bool CanReimport => _repo.CanReimport;

    internal AccountStore(HarvestAccountRepo repo)
    {
        _repo = repo;
        Load();
        _repo.Reimported += () => { lock (_lock) LoadLocked(); };
    }

    /// <summary>Nhập lại từ ShopeeBackend cũ khi kho còn chưa lưu gì (không bao giờ ghi đè phần người dùng đã sửa). Phát <see cref="Changed"/>.</summary>
    public (bool Ok, string Message) Reimport()
    {
        var r = _repo.Reimport();
        Changed?.Invoke();
        return r;
    }

    /// <summary>Dựng kho dùng chung (đọc <c>accounts.json</c> hoặc nhập MỘT LẦN từ SQLite) TRÊN LUỒNG NỀN — gọi trước khi UI chạm <see cref="Shared"/> để không treo giao diện. Không ném.</summary>
    public static Task WarmUpAsync() => Task.Run(() =>
    {
        try { _ = Shared; _ = Shopee.Core.Proxy.KiotProxyPoolStore.Shared; } catch { /* lỗi sẽ hiện lúc dùng */ }
    });

    /// <summary>Constructor dành cho test (inject file kho + DB/overlay cũ để thử nhập một lần).</summary>
    public AccountStore(string accountsFile, string? legacyDbPath = null, string? legacyOverlayPath = null)
        : this(new HarvestAccountRepo(accountsFile, legacyDbPath ?? Path.Combine(Path.GetTempPath(), "no-such-shopee_data.db"), legacyOverlayPath)) { }

    public IReadOnlyList<ShopeeAccount> Accounts
    {
        get { lock (_lock) return _accounts.ToList(); }
    }

    public ShopeeAccount? Find(string id)
    {
        lock (_lock) return _accounts.FirstOrDefault(a => a.Id == id);
    }

    public bool Add(ShopeeAccount account)
    {
        account.EnsureProfilePath();
        lock (_lock)
        {
            _accounts.Add(account);
            if (SaveLocked()) return true;
            _accounts.Remove(account);
            return false;
        }
    }

    public bool Remove(string id)
    {
        lock (_lock)
        {
            var removed = _accounts.Where(a => a.Id == id).ToList();
            if (removed.Count == 0) return true;
            _accounts.RemoveAll(a => a.Id == id);
            if (SaveLocked()) return true;
            _accounts.AddRange(removed);
            return false;
        }
    }

    /// <summary>Thay toàn bộ danh sách (dùng khi import/sắp xếp lại) rồi lưu.</summary>
    public bool ReplaceAll(IEnumerable<ShopeeAccount> accounts)
    {
        var incoming = accounts.ToList();
        foreach (var a in incoming) a.EnsureProfilePath();
        lock (_lock)
        {
            var previous = _accounts.ToList();
            _accounts.Clear();
            _accounts.AddRange(incoming);
            if (SaveLocked()) return true;
            _accounts.Clear();
            _accounts.AddRange(previous);
            return false;
        }
    }

    /// <summary>Nạp lại từ file.</summary>
    public void Reload()
    {
        lock (_lock) { _repo.Reload(); LoadLocked(); }
        Changed?.Invoke();
    }

    /// <summary>Nạp lần đầu (gọi từ constructor).</summary>
    public void Load()
    {
        lock (_lock) LoadLocked();
    }

    public bool Save()
    {
        lock (_lock) return SaveLocked();
    }

    /// <summary>Đánh dấu tài khoản thất bại (Disabled = true, LastError = reason, xóa CaptchaUrl cũ), lưu file
    /// nguyên tử và phát <see cref="Changed"/> (ngoài khoá) để UI lập tức loại khỏi danh sách "Còn dùng được".
    /// Trả false nếu không tìm thấy tài khoản hoặc lưu file lỗi (tự hoàn tác trong bộ nhớ).</summary>
    public bool MarkFailed(string id, string reason)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        bool saved;
        lock (_lock)
        {
            var acc = _accounts.FirstOrDefault(a => a.Id == id);
            if (acc is null) return false;
            var prevDisabled = acc.Disabled;
            var prevError = acc.LastError;
            var prevCaptcha = acc.CaptchaUrl;
            acc.Disabled = true;
            acc.LastError = reason;
            acc.CaptchaUrl = null;
            try { saved = _repo.SaveAccounts(_accounts); }
            catch { saved = false; }
            if (!saved)
            {
                acc.Disabled = prevDisabled;
                acc.LastError = prevError;
                acc.CaptchaUrl = prevCaptcha;
                return false;
            }
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Ghi captcha / vòng xoay / Disabled (cùng file; giữ tên cũ cho chỗ gọi — không phát <see cref="Changed"/>).</summary>
    public bool SaveOverlayOnly()
    {
        lock (_lock) return _repo.SaveAccounts(_accounts);
    }

    private void LoadLocked()
    {
        _accounts.Clear();
        foreach (var a in _repo.GetAccounts()) { a.EnsureProfilePath(); _accounts.Add(a); }
    }

    private bool SaveLocked()
    {
        try
        {
            var ok = _repo.SaveAccounts(_accounts);
            if (ok) Changed?.Invoke();
            return ok;
        }
        catch { return false; }
    }
}
