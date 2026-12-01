using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Orders;

namespace Bepthaymao.Application.Orders;

public enum ReceiptPrinterMode { Browser, Lan, Usb }
public enum ReceiptCopy { Customer, Kitchen, Both }

public sealed record ReceiptPrinterSettings(ReceiptPrinterMode Mode, int Width, ReceiptCopy Copy, string? Target, bool PrintOnPayment);
public sealed record ReceiptPrinterConfiguration(ReceiptPrinterSettings Settings, bool HasDeviceKey, DateTimeOffset? LastBridgeSeenAt = null);
public sealed record ReceiptPrinterDeviceKey(string Key);
public sealed record ReceiptLookupQr(string? ImageUrl);
public sealed record ReceiptPrintPacket(Guid Id, ReceiptPrinterMode Mode, string Target, byte[] Content);

public interface IReceiptPrinting
{
    Task<ReceiptPrinterConfiguration> GetAsync(Guid branchId, CancellationToken token);
    Task<ReceiptPrinterConfiguration> SaveAsync(Guid branchId, ReceiptPrinterSettings settings, CancellationToken token);
    Task<ReceiptPrinterDeviceKey> RotateKeyAsync(Guid branchId, CancellationToken token);
    Task QueueTestAsync(Guid branchId, CancellationToken token);
    /// <summary>Ảnh PNG đúng như phiếu ESC/POS sẽ in, với đơn mẫu; cài đặt chưa lưu cũng xem được.</summary>
    Task<byte[]> PreviewAsync(Guid branchId, int width, ReceiptCopy copy, CancellationToken token);
    Task<ReceiptLookupQr> GetLookupQrAsync(Guid orderId, CancellationToken token);
    Task QueueOrderAsync(Guid orderId, ReceiptCopy copy, CancellationToken token);
    Task QueueAutomaticAsync(Guid eventId, Order order, Branch branch, CancellationToken token);
    Task<ReceiptPrintPacket?> ClaimAsync(Guid branchId, string key, CancellationToken token);
    Task AcknowledgeAsync(Guid branchId, string key, Guid jobId, bool sent, CancellationToken token);
}
