using Shopee.Core.Infrastructure;

namespace Shopee.Core.Tests;

public sealed class ErrorRedactionTests
{
    [Fact]
    public void Apply_ChayMoiBoChe_GoBoThiThoi_BoCheHongBiBoQua()
    {
        const string a = "test-a", b = "test-b", bad = "test-bad";
        try
        {
            ErrorRedaction.Set(a, t => t.Replace("KEY1", "***"));
            ErrorRedaction.Set(b, t => t.Replace("PW2", "***"));
            ErrorRedaction.Set(bad, _ => throw new InvalidOperationException("hỏng"));

            Assert.Equal("lỗi *** và ***", ErrorRedaction.Apply("lỗi KEY1 và PW2"));

            ErrorRedaction.Remove(a);
            Assert.Equal("lỗi KEY1 và ***", ErrorRedaction.Apply("lỗi KEY1 và PW2"));

            ErrorRedaction.Set(b, t => t.Replace("PW3", "***"));   // đăng ký lại cùng chủ = thay
            Assert.Equal("PW2 ***", ErrorRedaction.Apply("PW2 PW3"));
        }
        finally { ErrorRedaction.Remove(a); ErrorRedaction.Remove(b); ErrorRedaction.Remove(bad); }

        Assert.Equal("", ErrorRedaction.Apply(null));
        Assert.Equal("giữ nguyên", ErrorRedaction.Apply("giữ nguyên"));
    }
}
