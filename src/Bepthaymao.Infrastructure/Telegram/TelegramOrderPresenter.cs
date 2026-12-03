using Bepthaymao.Domain.Orders;
using Bepthaymao.Infrastructure.Notifications;

namespace Bepthaymao.Infrastructure.Telegram;

/// <summary>Dựng nút bấm và dòng trạng thái của tin đơn theo trạng thái hiện tại (thiết kế mục 4).</summary>
public static class TelegramOrderPresenter
{
    private static readonly TimeSpan _vietnamOffset = TimeSpan.FromHours(7);

    /// <summary>
    /// Chỉ đơn chờ thanh toán có nút: "✅ Đã nhận tiền" (xác nhận tiền thủ công) và "❌ Hủy" (mở danh sách lý do), cùng một
    /// hàng, màu mặc định; biểu tượng phân biệt hai nút nên không phụ thuộc app có hỗ trợ màu nút hay không. Khi đơn đã thanh toán
    /// hoặc kết thúc, tin không còn nút; nhận, chuẩn bị, giao làm trên Web Admin (ADR-0020).
    /// </summary>
    public static TelegramKeyboard? KeyboardFor(OrderStatus status, Guid orderId) => status switch
    {
        OrderStatus.PendingPayment => TelegramKeyboard.Row(
            new TelegramButton("✅ Đã nhận tiền", TelegramCallbackData.Encode(TelegramOrderAction.ConfirmPayment, orderId)),
            new TelegramButton("❌ Hủy", TelegramCallbackData.Encode(TelegramOrderAction.CancelMenu, orderId))),
        _ => null
    };

    /// <summary>Nhãn ngắn trên nút (vừa nửa hàng trên điện thoại); lý do lưu vào đơn vẫn là nhãn đầy đủ của <see cref="CancelReasonCodes"/>.</summary>
    private static string ReasonButtonText(CancelReasonCode code) => code switch
    {
        CancelReasonCode.OutOfStock => "🍚 Hết món",
        CancelReasonCode.CustomerRequested => "🙅 Khách hủy",
        CancelReasonCode.CustomerUnreachable => "📵 Không gọi được",
        CancelReasonCode.OutOfDeliveryArea => "📍 Ngoài vùng",
        _ => CancelReasonCodes.Label(code)
    };

    /// <param name="orderId">Đơn đang hủy.</param>
    /// <param name="orderUrl">Liên kết mở đơn trên Web Admin cho lý do "Khác"; null thì bỏ nút này.</param>
    public static TelegramKeyboard CancelReasonsKeyboard(Guid orderId, string? orderUrl)
    {
        // Lưới 2×2 lý do (đỏ: bấm là hủy ngay), hàng cuối "Khác" + "Quay lại".
        List<IReadOnlyList<TelegramButton>> rows = [];
        for (int code = 0; code <= TelegramCallbackData.MaxReasonCode; code += 2)
        {
            rows.Add([ReasonButton(orderId, code), ReasonButton(orderId, code + 1)]);
        }
        TelegramButton back = new("← Quay lại", TelegramCallbackData.Encode(TelegramOrderAction.Back, orderId));
        rows.Add(orderUrl is null ? [back] : [new("✏️ Khác…", Url: orderUrl), back]);
        return new(rows);
    }

    private static TelegramButton ReasonButton(Guid orderId, int code) =>
        new(ReasonButtonText((CancelReasonCode)code), TelegramCallbackData.Encode(TelegramOrderAction.Cancel, orderId, code), Style: TelegramButtonStyle.Danger);

    /// <summary>Chỉ thoát <c>&amp; &lt; &gt;</c> như Telegram HTML yêu cầu, giữ nguyên chữ có dấu.</summary>
    public static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>Dòng trạng thái đã an toàn cho Telegram HTML; <paramref name="actorName"/> là người nhận hoặc hủy.</summary>
    public static string StatusLine(Order order, string? actorName)
    {
        string actor = string.IsNullOrWhiteSpace(actorName) ? "nhân viên" : Escape(actorName);
        return order.Status switch
        {
            OrderStatus.PendingPayment => $"Trạng thái: Chờ thanh toán (hạn {Format(order.ExpiresAt)})",
            OrderStatus.Paid => $"Trạng thái: Đã thanh toán lúc {Format(order.PaidAt)}, chờ nhận",
            OrderStatus.Cancelled when order.CancellationKind == CancellationKind.Expired => "Trạng thái: Hết hạn thanh toán",
            OrderStatus.Cancelled when order.CancellationKind == CancellationKind.ByCustomer => "Trạng thái: Khách đã hủy",
            // Thanh toán trong giờ mở cửa thì hệ thống tự nhận, không có người bấm (ADR-0026).
            OrderStatus.Accepted when string.IsNullOrWhiteSpace(actorName) => $"Tự nhận lúc {Format(order.AcceptedAt)} (thanh toán trong giờ mở cửa)",
            OrderStatus.Accepted => $"Nhận bởi {actor} lúc {Format(order.AcceptedAt)}",
            OrderStatus.Preparing => "Trạng thái: Đang chuẩn bị",
            OrderStatus.Delivering => "Trạng thái: Đang giao",
            OrderStatus.Completed => "Trạng thái: Hoàn tất",
            OrderStatus.Cancelled => $"Đã hủy bởi {actor}: {(string.IsNullOrWhiteSpace(order.CancelReason) ? "không có lý do" : Escape(order.CancelReason))}",
            _ => "Trạng thái: " + order.Status
        };
    }

    public static string StatusLabel(OrderStatus status) => status switch
    {
        OrderStatus.PendingPayment => "Chờ thanh toán",
        OrderStatus.Paid => "Đã thanh toán, chờ nhận",
        OrderStatus.Accepted => "Đã nhận",
        OrderStatus.Preparing => "Đang chuẩn bị",
        OrderStatus.Delivering => "Đang giao",
        OrderStatus.Completed => "Hoàn tất",
        OrderStatus.Cancelled => "Đã hủy",
        _ => status.ToString()
    };

    private static string Format(DateTimeOffset? at) =>
        at is null ? "--:--" : at.Value.ToOffset(_vietnamOffset).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
