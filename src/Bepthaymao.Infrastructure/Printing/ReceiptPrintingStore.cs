using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Orders;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using QRCoder;

namespace Bepthaymao.Infrastructure.Printing;

internal sealed class ReceiptPrintingStore(AppDbContext db, IConfiguration configuration, TimeProvider clock, ReceiptBridgePresence presence) : IReceiptPrinting
{
    public async Task<ReceiptPrinterConfiguration> GetAsync(Guid branchId, CancellationToken token)
    {
        await RequireBranchAsync(branchId, token);
        return (await LoadAsync(branchId, token) ?? new() { BranchId = branchId }).ToConfiguration(presence.LastSeen(branchId));
    }

    public async Task<ReceiptPrinterConfiguration> SaveAsync(Guid branchId, ReceiptPrinterSettings settings, CancellationToken token)
    {
        await RequireBranchAsync(branchId, token);
        string? target = settings.Target?.Trim();
        if (settings.Width is not (58 or 80) || !Enum.IsDefined(settings.Copy) || !Enum.IsDefined(settings.Mode))
            throw InvalidSettings("Chọn khổ 58 hoặc 80 mm, kiểu máy và loại phiếu hợp lệ.");
        if (settings.Mode == ReceiptPrinterMode.Lan && !ValidLocalIp(target))
            throw InvalidSettings("Nhập địa chỉ IPv4 nội bộ của máy in LAN, cổng 9100.");
        if (settings.Mode == ReceiptPrinterMode.Usb && (string.IsNullOrWhiteSpace(target) || target.Length > 250 || target.Contains('\\') || target.Any(char.IsControl)))
            throw InvalidSettings("Nhập tên máy in USB trong Windows.");
        BranchReceiptPrinter printer = await LoadOrCreateAsync(branchId, token);
        printer.Mode = settings.Mode;
        printer.Width = settings.Width;
        printer.Copy = settings.Copy;
        printer.Target = settings.Mode == ReceiptPrinterMode.Browser ? null : target;
        printer.PrintOnPayment = settings.Mode != ReceiptPrinterMode.Browser && settings.PrintOnPayment;
        await db.SaveChangesAsync(token);
        return printer.ToConfiguration(presence.LastSeen(branchId));
    }

    public async Task<ReceiptPrinterDeviceKey> RotateKeyAsync(Guid branchId, CancellationToken token)
    {
        await RequireBranchAsync(branchId, token);
        BranchReceiptPrinter printer = await LoadOrCreateAsync(branchId, token);
        string key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        printer.KeyHash = Hash(key);
        await db.SaveChangesAsync(token);
        return new(key);
    }

    public async Task QueueTestAsync(Guid branchId, CancellationToken token)
    {
        Branch branch = await RequireBranchAsync(branchId, token);
        BranchReceiptPrinter printer = await RequireEnabledAsync(branchId, token);
        await SaveJobAsync(printer, branch, null, ReceiptCopy.Customer, token);
    }

    public async Task<byte[]> PreviewAsync(Guid branchId, int width, ReceiptCopy copy, CancellationToken token)
    {
        Branch branch = await RequireBranchAsync(branchId, token);
        if (width is not (58 or 80) || !Enum.IsDefined(copy)) throw InvalidSettings("Chọn khổ 58 hoặc 80 mm và loại phiếu hợp lệ.");
        Order sample = EscPosReceipt.SampleOrder(clock.GetUtcNow());
        byte[] escpos = EscPosReceipt.Render(new(ReceiptPrinterMode.Lan, width, copy, null, false), branch.Name, sample,
            LookupUri(sample.Code), configuration["Receipts:LogoPath"], configuration["Receipts:FontPath"], branch.Address, branch.Phone);
        return EscPosPreview.ToPng(escpos, width == 58 ? 384 : 576);
    }

    public async Task<ReceiptLookupQr> GetLookupQrAsync(Guid orderId, CancellationToken token)
    {
        string code = await db.Orders.AsNoTracking().Where(value => value.Id == orderId)
            .Select(value => value.Code).SingleOrDefaultAsync(token) ?? throw new NotFoundException();
        Uri? lookup = LookupUri(code);
        if (lookup is null) return new(null);
        using QRCodeGenerator generator = new();
        using QRCodeData qr = generator.CreateQrCode(lookup.AbsoluteUri, QRCodeGenerator.ECCLevel.M);
        return new("data:image/png;base64," + Convert.ToBase64String(new PngByteQRCode(qr).GetGraphic(4)));
    }

    public async Task QueueOrderAsync(Guid orderId, ReceiptCopy copy, CancellationToken token)
    {
        if (!Enum.IsDefined(copy)) throw InvalidSettings("Loại phiếu không hợp lệ.");
        Order order = await db.Orders.Include(value => value.Items).SingleOrDefaultAsync(value => value.Id == orderId, token) ?? throw new NotFoundException();
        Branch branch = await RequireBranchAsync(order.BranchId, token);
        BranchReceiptPrinter printer = await RequireEnabledAsync(branch.Id, token);
        await SaveJobAsync(printer, branch, order, copy, token);
    }

    public async Task QueueAutomaticAsync(Guid eventId, Order order, Branch branch, CancellationToken token)
    {
        BranchReceiptPrinter? printer = await LoadAsync(branch.Id, token);
        if (printer is not { KeyHash: not null, Target: not null, PrintOnPayment: true } || printer.Mode == ReceiptPrinterMode.Browser) return;
        if (await db.ReceiptPrintJobs.AnyAsync(value => value.PaymentEventId == eventId, token)) return;
        ReceiptPrintJob job = CreateJob(printer, branch, order, printer.Copy, eventId);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO receipt_print_jobs (id, branch_id, payment_event_id, mode, target, content, created_at)
            VALUES ({job.Id}, {job.BranchId}, {eventId}, {(int)job.Mode}, {job.Target}, {job.Content}, {job.CreatedAt})
            ON CONFLICT DO NOTHING
            """, token);
    }

    public async Task<ReceiptPrintPacket?> ClaimAsync(Guid branchId, string key, CancellationToken token)
    {
        await AuthenticateDeviceAsync(branchId, key, token);
        DateTimeOffset now = clock.GetUtcNow();
        presence.Touch(branchId, now);
        DateTimeOffset cutoff = now.AddHours(-12);
        IQueryable<ReceiptPrintJob> candidates = db.ReceiptPrintJobs.IgnoreQueryFilters([AppDbContext.BranchScope])
            .Where(value => value.BranchId == branchId && value.ClaimedAt == null && value.CreatedAt >= cutoff);
        ReceiptPrintJob? job = await candidates.AsNoTracking().OrderBy(value => value.CreatedAt).ThenBy(value => value.Id).FirstOrDefaultAsync(token);
        if (job is null) return null;
        int changed = await candidates.Where(value => value.Id == job.Id).ExecuteUpdateAsync(update => update.SetProperty(value => value.ClaimedAt, now), token);
        return changed == 1 ? new(job.Id, job.Mode, job.Target, job.Content) : null;
    }

    public async Task AcknowledgeAsync(Guid branchId, string key, Guid jobId, bool sent, CancellationToken token)
    {
        await AuthenticateDeviceAsync(branchId, key, token);
        await db.ReceiptPrintJobs.IgnoreQueryFilters([AppDbContext.BranchScope])
            .Where(value => value.Id == jobId && value.BranchId == branchId && value.ClaimedAt != null && value.Sent == null)
            .ExecuteUpdateAsync(update => update.SetProperty(value => value.Sent, sent).SetProperty(value => value.Content, Array.Empty<byte>()), token);
    }

    private async Task AuthenticateDeviceAsync(Guid branchId, string key, CancellationToken token)
    {
        if (key.Length != 64) throw new ForbiddenException();
        string? hash = await db.ReceiptPrinters.IgnoreQueryFilters([AppDbContext.BranchScope]).Where(value => value.BranchId == branchId && value.Mode != ReceiptPrinterMode.Browser)
            .Select(value => value.KeyHash).SingleOrDefaultAsync(token);
        if (hash is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(Hash(key))))
            throw new ForbiddenException();
    }

    private async Task<Branch> RequireBranchAsync(Guid branchId, CancellationToken token) =>
        await db.Branches.AsNoTracking().SingleOrDefaultAsync(value => value.Id == branchId, token) ?? throw new NotFoundException();

    private Task<BranchReceiptPrinter?> LoadAsync(Guid branchId, CancellationToken token) =>
        db.ReceiptPrinters.SingleOrDefaultAsync(value => value.BranchId == branchId, token);

    private async Task<BranchReceiptPrinter> LoadOrCreateAsync(Guid branchId, CancellationToken token) =>
        await LoadAsync(branchId, token) ?? db.ReceiptPrinters.Add(new() { BranchId = branchId }).Entity;

    private async Task<BranchReceiptPrinter> RequireEnabledAsync(Guid branchId, CancellationToken token)
    {
        BranchReceiptPrinter? printer = await LoadAsync(branchId, token);
        return printer is { KeyHash: not null, Target: not null } && printer.Mode != ReceiptPrinterMode.Browser
            ? printer : throw new ConflictException("printer", "Cấu hình máy in và tạo mã thiết bị trước.");
    }

    private async Task SaveJobAsync(BranchReceiptPrinter printer, Branch branch, Order? order, ReceiptCopy copy, CancellationToken token)
    {
        db.ReceiptPrintJobs.Add(CreateJob(printer, branch, order, copy));
        await db.SaveChangesAsync(token);
    }

    private Uri? LookupUri(string code) => Uri.TryCreate(configuration["Receipts:CustomerOrigin"], UriKind.Absolute, out Uri? origin)
        && origin.Scheme is "https" or "http" ? new(origin, $"/don/{Uri.EscapeDataString(code)}") : null;

    private ReceiptPrintJob CreateJob(BranchReceiptPrinter printer, Branch branch, Order? order, ReceiptCopy copy, Guid? eventId = null)
    {
        Uri? lookup = order is null ? null : LookupUri(order.Code);
        ReceiptPrinterSettings settings = printer.ToConfiguration().Settings with { Copy = copy };
        return new()
        {
            Id = Guid.CreateVersion7(),
            BranchId = printer.BranchId,
            PaymentEventId = eventId,
            Mode = printer.Mode,
            Target = printer.Target!,
            Content = EscPosReceipt.Render(settings, branch.Name, order, lookup, configuration["Receipts:LogoPath"], configuration["Receipts:FontPath"], branch.Address, branch.Phone),
            CreatedAt = clock.GetUtcNow(),
        };
    }

    private static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(key)));

    internal static bool ValidLocalIp(string? value)
    {
        if (!IPAddress.TryParse(value, out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != value) return false;
        byte[] octets = ip.GetAddressBytes();
        return octets[0] == 10 || (octets[0] == 192 && octets[1] == 168) || (octets[0] == 172 && octets[1] is >= 16 and <= 31);
    }

    private static ValidationException InvalidSettings(string message) => new(new Dictionary<string, string[]> { ["printer"] = [message] });
}
