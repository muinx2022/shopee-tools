using Shopee.Core.Coordination;
using Shopee.Hub.Web.Components;

namespace Shopee.Hub.Web.Tests;

public sealed class DispatchViewLogicTests
{
    [Theory]
    [InlineData(OrdersSessionStates.Running, "run", "▶ Đang chạy")]
    [InlineData(OrdersSessionStates.Opening, "run", "▶ Đang mở")]
    [InlineData(OrdersSessionStates.Queued, "queued", "⏱ Chờ đến lượt")]
    [InlineData(OrdersSessionStates.Stopping, "warn", "■ Đang dừng")]
    [InlineData("unknown", "idle", "— Dừng")]
    public void OrdersSessionPresentation_MapsStateConsistently(string state, string css, string label)
    {
        Assert.Equal(css, DispatchViewLogic.OrdersStateCss(state));
        Assert.Equal(label, DispatchViewLogic.OrdersStateLabel(state));
    }

    [Fact]
    public void OrdersActionLabel_ChayVaDung()
    {
        Assert.Equal("▶ Chạy", DispatchViewLogic.OrdersActionLabel(OrdersCommandActions.Run));
        Assert.Equal("✖ Dừng", DispatchViewLogic.OrdersActionLabel(OrdersCommandActions.Stop));
    }

    /// <summary>
    /// Nhãn của SÁU hành động lệnh Đơn hàng. Nhãn là thứ hiện trên NÚT, trong dòng "⏳ đã gửi lệnh …" và trong
    /// câu báo kết quả — một hành động thiếu nhãn sẽ rơi về nhánh <c>_ => action</c> và người vận hành nhìn thấy
    /// nút tên "run-flash".
    /// <para><b><c>stop</c> và <c>stop-all</c> là HAI HÀNH ĐỘNG khác nhau nhưng CÙNG NHÃN "✖ Dừng"</b> (từ
    /// 04/09/2026): <c>stop</c> là công cụ NỘI BỘ của tự động hoá khung (người dùng KHÔNG bao giờ thấy nút đó),
    /// còn <c>stop-all</c> — nay chỉ dừng ĐÚNG một tài khoản, không phải "tất cả" — là nút DUY NHẤT người dùng
    /// thấy. Người dùng chỉ thấy một trong hai nên cùng nhãn không gây nhầm; chuỗi hành động vẫn phải khác nhau
    /// (xem <see cref="SauHanhDong_LaSauChuoiKhacNhau"/>).</para>
    /// </summary>
    [Theory]
    [InlineData(OrdersCommandActions.Run, "▶ Chạy")]
    [InlineData(OrdersCommandActions.Stop, "✖ Dừng")]
    [InlineData(OrdersCommandActions.StopAll, "✖ Dừng")]
    [InlineData(OrdersCommandActions.RunKm, "▶ KM")]
    [InlineData(OrdersCommandActions.RunCombo, "▶ Combo")]
    [InlineData(OrdersCommandActions.RunFlash, "▶ Flash")]
    [InlineData("run-teleport", "run-teleport")]
    public void OrdersActionLabel_CoNhanRiengChoTungHanhDong(string action, string nhan)
        => Assert.Equal(nhan, DispatchViewLogic.OrdersActionLabel(action));

    /// <summary>Bốn hành động MỚI phải là bốn chuỗi KHÁC NHAU và khác hai hành động cũ — trùng một chuỗi là
    /// lệnh idempotent theo (máy, login, hành động) gộp nhầm hai việc khác hẳn nhau thành một.</summary>
    [Fact]
    public void SauHanhDong_LaSauChuoiKhacNhau()
    {
        string[] tatCa =
        [
            OrdersCommandActions.Run, OrdersCommandActions.Stop, OrdersCommandActions.StopAll,
            OrdersCommandActions.RunKm, OrdersCommandActions.RunCombo, OrdersCommandActions.RunFlash,
        ];

        Assert.Equal(tatCa.Length, tatCa.Distinct().Count());
    }
}
