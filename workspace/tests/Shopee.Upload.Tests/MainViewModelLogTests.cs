using System.ComponentModel;
using Shopee.Core.MassUpload.Seller;

namespace Shopee.Upload.Tests;

/// <summary>Ô log: gọi theo lô chỉ đặt <c>LogText</c> một lần (không dựng lại ô log từng dòng), vẫn cắt về <c>MaxLogLines</c>,
/// và báo cáo kết quả xuất chỉ đưa tối đa <c>MaxResultLogLines</c> dòng chi tiết vào log.</summary>
public sealed class MainViewModelLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "upload-vm-log-" + Guid.NewGuid().ToString("N"));

    public MainViewModelLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private MainViewModel NewVm()
    {
        var store = new SellerAccountStore(Path.Combine(_dir, "a.json"), Path.Combine(_dir, "p"));
        return new MainViewModel(store, a => a(), _ => true, showBrowserFeatures: false);
    }

    private static int CountLogTextChanges(MainViewModel vm, Action act)
    {
        var n = 0;
        PropertyChangedEventHandler h = (_, e) => { if (e.PropertyName == nameof(MainViewModel.LogText)) n++; };
        vm.PropertyChanged += h;
        act();
        vm.PropertyChanged -= h;
        return n;
    }

    [Fact]
    public void Log_theo_lo_chi_dat_LogText_mot_lan()
    {
        var vm = NewVm();
        var changes = CountLogTextChanges(vm, () => vm.Log(Enumerable.Range(0, 500).Select(i => $"dòng {i}")));
        Assert.Equal(1, changes);
        Assert.Equal(500, vm.LogText.Split(Environment.NewLine).Length);
    }

    [Fact]
    public void Log_mot_dong_van_dat_LogText_mot_lan_va_lo_rong_khong_dat()
    {
        var vm = NewVm();
        Assert.Equal(1, CountLogTextChanges(vm, () => vm.Log("một dòng")));
        Assert.Equal(0, CountLogTextChanges(vm, () => vm.Log(Array.Empty<string>())));
    }

    [Fact]
    public void Log_theo_lo_van_cat_ve_MaxLogLines_va_giu_dong_cuoi()
    {
        var vm = NewVm();
        vm.Log(Enumerable.Range(0, MainViewModel.MaxLogLines + 300).Select(i => $"dòng {i}"));
        var lines = vm.LogText.Split(Environment.NewLine);
        Assert.Equal(MainViewModel.MaxLogLines, lines.Length);
        Assert.EndsWith($"dòng {MainViewModel.MaxLogLines + 299}", lines[^1]);
        Assert.EndsWith("dòng 300", lines[0]);
    }

    [Fact]
    public void LogLinesOfResult_du_dong_thi_cat_va_them_dong_con_N()
    {
        var detail = Enumerable.Range(0, 3441).Select(i => $"Đã có trên Shopee — dòng {i}").ToList();
        var res = MainViewModel.LogLinesOfResult("tóm tắt", detail);
        Assert.Equal(MainViewModel.MaxResultLogLines + 2, res.Count);
        Assert.Equal("tóm tắt", res[0]);
        Assert.Equal("  Đã có trên Shopee — dòng 0", res[1]);
        Assert.Equal($"  … còn {3441 - MainViewModel.MaxResultLogLines} dòng nữa — xem đầy đủ ở ô kết quả xuất.", res[^1]);
    }

    [Fact]
    public void LogLinesOfResult_it_dong_thi_giu_nguyen_khong_them_dong_con()
    {
        var res = MainViewModel.LogLinesOfResult("tóm tắt", ["a", "b"]);
        Assert.Equal(["tóm tắt", "  a", "  b"], res);
    }
}
