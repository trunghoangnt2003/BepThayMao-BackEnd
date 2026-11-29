using Bepthaymao.Domain.Orders;
using Bepthaymao.Infrastructure.Notifications;

namespace Bepthaymao.Infrastructure.Telegram;

/// <summary>Dựng nút bấm và dòng trạng thái của tin đơn theo trạng thái hiện tại (thiết kế mục 4).</summary>
public static class TelegramOrderPresenter
{
    private static readonly TimeSpan _vietnamOffset = TimeSpan.FromHours(7);

    public static TelegramKeyboard? KeyboardFor(OrderStatus status, Guid orderId) => status switch
    {
        OrderStatus.Paid => TelegramKeyboard.Row(
            new TelegramButton("Nhận đơn", TelegramCallbackData.Encode(TelegramOrderAction.Accept, orderId)),
            new TelegramButton("Hủy", TelegramCallbackData.Encode(TelegramOrderAction.CancelMenu, orderId))),
        OrderStatus.Accepted => TelegramKeyboard.Row(
            new TelegramButton("Hủy", TelegramCallbackData.Encode(TelegramOrderAction.CancelMenu, orderId))),
        _ => null
    };

    /// <param name="orderId">Đơn đang hủy.</param>
    /// <param name="orderUrl">Liên kết mở đơn trên Web Admin cho lý do "Khác"; null thì bỏ nút này.</param>
    public static TelegramKeyboard CancelReasonsKeyboard(Guid orderId, string? orderUrl)
    {
        List<IReadOnlyList<TelegramButton>> rows = [];
        for (int code = 0; code <= TelegramCallbackData.MaxReasonCode; code++)
        {
            rows.Add([new(CancelReasonCodes.Label((CancelReasonCode)code), TelegramCallbackData.Encode(TelegramOrderAction.Cancel, orderId, code))]);
        }
        if (orderUrl is not null) rows.Add([new("Khác (mở Web Admin)", Url: orderUrl)]);
        rows.Add([new("Quay lại", TelegramCallbackData.Encode(TelegramOrderAction.Back, orderId))]);
        return new(rows);
    }

    /// <summary>Chỉ thoát <c>&amp; &lt; &gt;</c> như Telegram HTML yêu cầu, giữ nguyên chữ có dấu.</summary>
    public static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>Dòng trạng thái đã an toàn cho Telegram HTML; <paramref name="actorName"/> là người nhận hoặc hủy.</summary>
    public static string StatusLine(Order order, string? actorName)
    {
        string actor = string.IsNullOrWhiteSpace(actorName) ? "nhân viên" : Escape(actorName);
        return order.Status switch
        {
            OrderStatus.Paid => "Trạng thái: Chờ nhận",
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
        OrderStatus.Paid => "Chờ nhận",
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
