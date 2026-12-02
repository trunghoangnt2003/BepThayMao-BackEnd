using Bepthaymao.Application.Orders;
using Bepthaymao.Domain.Orders;

namespace Bepthaymao.Application.Payments;

public sealed record SePayTransfer(long Id, string? Gateway, string? TransactionDate, string? AccountNumber,
    string? Content, string? TransferType, long TransferAmount, string? Code = null);
public sealed record PaymentView(Guid Id, Guid? OrderId, Guid? BranchId, string Method, string Status, long Amount,
    long OverpaidAmount, string Reason, bool ActionRequired, DateTimeOffset OccurredAt, DateTimeOffset ReceivedAt,
    Guid? ConfirmedByUserId, string? Note, long? TransactionId = null, string? OrderCode = null,
    string? ConfirmedByName = null, string? ConfirmedByRole = null, StatusChangeSource? ConfirmedVia = null,
    string? ConfirmedTelegramUsername = null);
public interface IPaymentOperations
{
    Task ReceiveAsync(SePayTransfer transfer, string payload, CancellationToken cancellationToken);
    /// <summary>Xác nhận thủ công đã nhận tiền cho đơn chờ thanh toán; lưu người, vai trò và kênh xác nhận.</summary>
    /// <param name="orderId">Đơn cần xác nhận.</param>
    /// <param name="note">Ghi chú tùy chọn, tối đa 500 ký tự.</param>
    /// <param name="via">Kênh người dùng bấm xác nhận.</param>
    /// <param name="telegramUsername">Username Telegram của người bấm khi <paramref name="via"/> là Telegram; null nếu không có.</param>
    /// <param name="cancellationToken">Hủy thao tác.</param>
    Task<OrderDto> ConfirmAsync(Guid orderId, string? note, StatusChangeSource via, string? telegramUsername, CancellationToken cancellationToken);
    Task<IReadOnlyList<PaymentView>> ListAsync(int page, CancellationToken cancellationToken);
}
