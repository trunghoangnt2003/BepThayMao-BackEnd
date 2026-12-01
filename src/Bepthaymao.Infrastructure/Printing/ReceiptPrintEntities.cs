using System.Collections.Concurrent;
using Bepthaymao.Application.Orders;
using Bepthaymao.Domain.Common;

namespace Bepthaymao.Infrastructure.Printing;

internal sealed class ReceiptBridgePresence
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _seen = new();

    public void Touch(Guid branchId, DateTimeOffset at) => _seen[branchId] = at;

    public DateTimeOffset? LastSeen(Guid branchId) => _seen.TryGetValue(branchId, out DateTimeOffset at) ? at : null;
}

internal sealed class BranchReceiptPrinter : IBranchScoped
{
    public Guid BranchId { get; init; }
    public ReceiptPrinterMode Mode { get; set; }
    public int Width { get; set; } = 80;
    public ReceiptCopy Copy { get; set; } = ReceiptCopy.Both;
    public string? Target { get; set; }
    public bool PrintOnPayment { get; set; }
    public string? KeyHash { get; set; }

    public ReceiptPrinterConfiguration ToConfiguration(DateTimeOffset? lastBridgeSeenAt = null) =>
        new(new(Mode, Width, Copy, Target, PrintOnPayment), KeyHash is not null, lastBridgeSeenAt);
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
