using Bepthaymao.Domain.Orders;

namespace Bepthaymao.Domain.Payments;

/// <summary>Sổ nhận tiền bền vững; giao dịch không xác định đơn vẫn được giữ để Owner đối chiếu.</summary>
public sealed class Payment
{
    public Guid Id { get; set; }
    public Guid? OrderId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? OwnerId { get; set; }
    public long? SePayTransactionId { get; set; }
    public string Method { get; set; } = "QR_SEPAY";
    public string Status { get; set; } = "Unmatched";
    public long Amount { get; set; }
    public long OverpaidAmount { get; set; }
    public string Reason { get; set; } = "";
    public bool ActionRequired { get; set; }
    public string PayloadHash { get; set; } = "";
    public string RawPayload { get; set; } = "{}";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public Guid? ConfirmedByUserId { get; set; }
    /// <summary>Kênh xác nhận thủ công; null với giao dịch SePay và bản ghi trước khi có cột này.</summary>
    public StatusChangeSource? ConfirmedVia { get; set; }
    /// <summary>Vai trò người xác nhận tại thời điểm bấm (Owner, BranchManager); giữ đúng dù vai trò đổi về sau.</summary>
    public string? ConfirmedByRole { get; set; }
    /// <summary>Username Telegram tại lúc bấm (không bắt buộc, có thể đổi); chỉ để hiển thị, danh tính là ConfirmedByUserId.</summary>
    public string? ConfirmedTelegramUsername { get; set; }
    public string? Note { get; set; }
}

public sealed class PaymentAudit
{
    public Guid Id { get; set; }
    public Guid? OrderId { get; set; }
    public Guid? ActorId { get; set; }
    public string Action { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
}
