using Bepthaymao.Application.Orders;
using Bepthaymao.Domain.Common;

namespace Bepthaymao.Infrastructure.Printing;

internal sealed class BranchReceiptPrinter : IBranchScoped
{
    public Guid BranchId { get; init; }
    public ReceiptPrinterMode Mode { get; set; }
    public int Width { get; set; } = 80;
    public ReceiptCopy Copy { get; set; } = ReceiptCopy.Both;
    public string? Target { get; set; }
    public bool PrintOnPayment { get; set; }
    public string? KeyHash { get; set; }

    public ReceiptPrinterConfiguration ToConfiguration() => new(new(Mode, Width, Copy, Target, PrintOnPayment), KeyHash is not null);
}

internal sealed class ReceiptPrintJob : IBranchScoped
{
    public Guid Id { get; init; }
    public Guid BranchId { get; init; }
    public Guid? PaymentEventId { get; init; }
    public ReceiptPrinterMode Mode { get; init; }
    public string Target { get; init; } = "";
    public byte[] Content { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public bool? Sent { get; set; }
}
