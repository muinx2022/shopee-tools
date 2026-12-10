using Shopee.Core.MassUpload.Seller;
using Shopee.Upload.Forms;
using Shopee.Upload.Import;
using static Shopee.Upload.Tests.ImportFixtures;

namespace Shopee.Upload.Tests;

/// <summary>Nút nhập mật khẩu GĐ5c trên màn chính, với hộp thoại GIẢ.</summary>
public sealed class MainViewModelImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-import-tests-" + Guid.NewGuid().ToString("N"));

    public MainViewModelImportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string FilePath => Path.Combine(_dir, "seller-accounts.json");

    private sealed class FakePrompts : IImportPrompts
    {
        public bool ConfirmResult = true;
        public string? File;
        public OverwriteChoice Choice = OverwriteChoice.FillEmptyOnly;
        public int AskCalls;
        public List<string> Summaries { get; } = [];
        public bool LastIsError;

        public string? PickPasswordFile() => File;

        public OverwriteChoice AskOverwrite(int accounts, int fields)
        {
            AskCalls++;
            return Choice;
        }

        public void ShowSummary(string title, string text, bool isError = false)
        {
            Summaries.Add(text);
            LastIsError = isError;
        }
    }

    private MainViewModel NewVm(FakePrompts prompts) =>
        new(new SellerAccountStore(FilePath, Path.Combine(_dir, "profiles")), a => a(), _ => true, null, prompts);

    // ─────────────── nhập mật khẩu ───────────────

    private MainViewModel VmWithShops(FakePrompts prompts, Action<MainViewModel>? edit = null)
    {
        var vm = NewVm(prompts);
        foreach (var label in new[] { "Shop Bé Xinh", "Shop A", "Không có trong file" })
        {
            vm.AddCommand.Execute(null);
            vm.Selected!.Label = label;
        }
        vm.Accounts[1].ShopeeLogin = "SHOP-A.LOGIN";
        edit?.Invoke(vm);
        Assert.True(vm.TrySave(), string.Join("; ", vm.Errors));
        return NewVm(prompts);
    }

    [Fact]
    public void NhapMatKhau_DienDung_KhongHoiKhiKhongXungDot_LuuMoLaiThayDu()
    {
        var prompts = new FakePrompts { File = WriteSample(_dir) };
        var vm = VmWithShops(prompts);

        vm.ImportPasswordsCommand.Execute(null);

        Assert.Equal(0, prompts.AskCalls);
        var xinh = vm.Accounts.Single(x => x.Label == "Shop Bé Xinh");
        Assert.Equal(("Shop Bé Xinh", PassB, "b@hotmail.com", MailPassB),
            (xinh.ShopeeLogin, xinh.ShopeePassword, xinh.VerifyEmail, xinh.VerifyEmailPassword));
        var a = vm.Accounts.Single(x => x.Label == "Shop A");
        Assert.Equal(("SHOP-A.LOGIN", PassA, "a@hotmail.com", MailPassA),
            (a.ShopeeLogin, a.ShopeePassword, a.VerifyEmail, a.VerifyEmailPassword));
        var none = vm.Accounts.Single(x => x.Label == "Không có trong file");
        Assert.Equal(("", ""), (none.ShopeeLogin, none.ShopeePassword));
        Assert.True(vm.IsDirty);

        var summary = Assert.Single(prompts.Summaries);
        Assert.Contains("Đã điền 2 tài khoản", summary);
        Assert.Contains("Không tìm thấy trong file: 1 tài khoản (Không có trong file)", summary);
        Assert.Contains("không khớp tài khoản nào: 1", summary);

        Assert.True(vm.TrySave(), string.Join("; ", vm.Errors));
        var again = NewVm(prompts);
        var a2 = again.Accounts.Single(x => x.Label == "Shop A");
        Assert.Equal((PassA, MailPassA), (a2.ShopeePassword, a2.VerifyEmailPassword));
    }

    [Fact]
    public void NhapMatKhau_ChiDienOTrong_HoiMotLan_KhongGhiDe_KhongLotMatKhauVaoLog()
    {
        var prompts = new FakePrompts { File = WriteSample(_dir), Choice = OverwriteChoice.FillEmptyOnly };
        var vm = VmWithShops(prompts, v =>
        {
            v.Accounts[0].ShopeeLogin = "shop be xinh";       // cùng ACC sau chuẩn hoá → không phải ô khác
            v.Accounts[0].ShopeePassword = "Cu#XinhPass";     // khác file
            v.Accounts[1].VerifyEmail = "a@hotmail.com";
            v.Accounts[1].VerifyEmailPassword = "Cu#AMail";   // khác file
        });

        vm.ImportPasswordsCommand.Execute(null);

        Assert.Equal(1, prompts.AskCalls);
        Assert.Equal("Cu#XinhPass", vm.Accounts[0].ShopeePassword);
        Assert.Equal(MailPassB, vm.Accounts[0].VerifyEmailPassword);   // ô trống thì vẫn điền
        Assert.Equal("Cu#AMail", vm.Accounts[1].VerifyEmailPassword);
        Assert.Equal(PassA, vm.Accounts[1].ShopeePassword);

        // Mật khẩu trong file mà KHÔNG lên form (giữ ô cũ / dòng không khớp) thì Redact không biết để che — phải không bao giờ được viết ra.
        var all = vm.LogText + string.Join("", prompts.Summaries);
        foreach (var s in new[] { PassA, MailPassA, PassB, MailPassB, PassUnmatched, "Cu#XinhPass", "Cu#AMail" })
            Assert.DoesNotContain(s, all);
    }

    [Fact]
    public void NhapMatKhau_GhiDeTatCa()
    {
        var prompts = new FakePrompts { File = WriteSample(_dir), Choice = OverwriteChoice.OverwriteAll };
        var vm = VmWithShops(prompts, v =>
        {
            v.Accounts[0].ShopeeLogin = "Shop Bé Xinh";
            v.Accounts[0].ShopeePassword = "Cu#XinhPass";
        });

        vm.ImportPasswordsCommand.Execute(null);

        Assert.Equal(1, prompts.AskCalls);
        Assert.Equal(PassB, vm.Accounts[0].ShopeePassword);
    }

    [Fact]
    public void NhapMatKhau_HuyKhiHoi_KhongGhiGi()
    {
        var prompts = new FakePrompts { File = WriteSample(_dir), Choice = OverwriteChoice.Cancel };
        var vm = VmWithShops(prompts, v =>
        {
            v.Accounts[0].ShopeeLogin = "Shop Bé Xinh";
            v.Accounts[0].ShopeePassword = "Cu#XinhPass";
        });

        vm.ImportPasswordsCommand.Execute(null);

        Assert.False(vm.IsDirty);
        Assert.Equal("Cu#XinhPass", vm.Accounts[0].ShopeePassword);
        Assert.Equal("", vm.Accounts[1].ShopeePassword);
        Assert.Contains("Đã huỷ", Assert.Single(prompts.Summaries));
    }

    [Fact]
    public void NhapMatKhau_FileThieuCot_BaoLoi_KhongGhiGi()
    {
        var path = Path.Combine(_dir, "thieu.xlsx");
        using (var wb = new ClosedXML.Excel.XLWorkbook())
        {
            var ws = wb.AddWorksheet("Trang tính1");
            Row(ws, 1, "ACC", "Pass", "mail");
            Row(ws, 2, "Shop A", "Thieu#Cot1", "a@x.vn");
            wb.SaveAs(path);
        }
        var prompts = new FakePrompts { File = path };
        var vm = VmWithShops(prompts);

        vm.ImportPasswordsCommand.Execute(null);

        Assert.False(vm.IsDirty);
        Assert.All(vm.Accounts, x => Assert.Equal("", x.ShopeePassword));
        Assert.True(prompts.LastIsError);
        Assert.Contains("pass Mail", Assert.Single(prompts.Summaries));
    }

    [Fact]
    public void NhapMatKhau_KhongChonFile_KhongLamGi()
    {
        var prompts = new FakePrompts { File = null };
        var vm = VmWithShops(prompts);
        vm.ImportPasswordsCommand.Execute(null);
        Assert.False(vm.IsDirty);
        Assert.Empty(prompts.Summaries);
    }
}
