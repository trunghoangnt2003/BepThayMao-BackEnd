namespace Bepthaymao.Domain.Orders;

/// <summary>Kênh thao tác đổi trạng thái đơn.</summary>
public enum StatusChangeSource
{
    Web,
    Telegram
}

/// <summary>Audit mỗi lần nhân viên đổi trạng thái đơn, chung cho Web Admin và Telegram; không lưu PII khách.</summary>
public sealed class OrderStatusChange
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public Guid ActorUserId { get; set; }
    public StatusChangeSource Source { get; set; }
    public OrderStatus From { get; set; }
    public OrderStatus To { get; set; }
    public CancelReasonCode? ReasonCode { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset At { get; set; }
}
