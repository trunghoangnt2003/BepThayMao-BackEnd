using Bepthaymao.Application.Orders;
using System.Text.Json;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Events;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Domain.Telegram;
using Bepthaymao.Infrastructure.Telegram;
using Bepthaymao.Infrastructure.Messaging;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Bepthaymao.Infrastructure.Notifications;

/// <summary>Tiêu thụ hàng đợi <c>notifier.q</c>: gửi thẻ đơn Telegram khi đơn được tạo (chờ thanh toán), sửa thẻ và báo khi đã thanh toán, ghi sổ <c>notifications</c> và bảo vệ idempotent qua <c>inbox_messages</c>.</summary>
public sealed partial class NotifierConsumer(
    AppDbContext db,
    ITelegramSender telegramSender,
    TimeProvider clock,
    IReceiptPrinting? receipts = null,
    ILogger<NotifierConsumer>? logger = null)
{
    private static readonly JsonSerializerOptions _json = JsonSerializerOptions.Web;
    private readonly TelegramOrderMessenger _messenger = new(db, telegramSender, clock);

    public Task<bool> ConsumeOneAsync(IChannel channel, CancellationToken token) =>
        QueueDeliveryHelper.ConsumeOneAsync(db, clock, channel, MessagingTopology.NotifierQueue, ProcessAsync, token);

    public async Task ProcessAsync(ReadOnlyMemory<byte> body, int attempt, CancellationToken token)
    {
        EventEnvelope envelope = JsonSerializer.Deserialize<EventEnvelope>(body.Span, _json) ?? throw new JsonException();
        if (envelope.Version != 1 || envelope.EventId == Guid.Empty || envelope.Data.ValueKind != JsonValueKind.Object)
            throw new FormatException("Sự kiện thông báo không hợp lệ.");

        if (envelope.Type is not ("order.created" or "order.paid" or "order.status_changed" or "order.expired" or "order.abandoned"))
        {
            await MarkInboxOnlyAsync(envelope.EventId, token);
            return;
        }

        if (envelope.Type == "order.expired")
        {
            // Hết hạn thanh toán: chỉ sửa thẻ đơn (bỏ nút, ghi "Hết hạn thanh toán"), không gửi tin mới.
            if (envelope.Data.TryGetProperty("orderId", out JsonElement expiredId) && expiredId.TryGetGuid(out Guid expiredOrderId) && expiredOrderId != Guid.Empty)
                await _messenger.RefreshAsync(expiredOrderId, token);
            await MarkInboxOnlyAsync(envelope.EventId, token);
            return;
        }

        if (envelope.Type == "order.status_changed")
        {
            string? from = envelope.Data.TryGetProperty("from", out JsonElement fromEl) ? fromEl.GetString() : null;
            string? to = envelope.Data.TryGetProperty("to", out JsonElement toEl) ? toEl.GetString() : null;
            if (envelope.Data.TryGetProperty("orderId", out JsonElement changedId) && changedId.TryGetGuid(out Guid changedOrderId) && changedOrderId != Guid.Empty)
                await _messenger.RefreshAsync(changedOrderId, token);
            if (to != nameof(OrderStatus.Cancelled) || from is not (nameof(OrderStatus.Paid) or nameof(OrderStatus.Accepted)))
            {
                await MarkInboxOnlyAsync(envelope.EventId, token);
                return;
            }
        }

        if (!envelope.Data.TryGetProperty("orderId", out JsonElement orderIdEl) || !orderIdEl.TryGetGuid(out Guid orderId) || orderId == Guid.Empty)
            throw new FormatException("Thiếu orderId trong sự kiện.");

        db.ChangeTracker.Clear();
        if (await db.InboxMessages.AnyAsync(v => v.Consumer == MessagingTopology.NotifierQueue && v.EventId == envelope.EventId, token))
            return;

        Order? order = await db.Orders.Include(o => o.Items).AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, token);
        if (order is null)
        {
            await MarkInboxOnlyAsync(envelope.EventId, token);
            return;
        }

        Branch? branch = await db.Branches.AsNoTracking().SingleOrDefaultAsync(b => b.Id == order.BranchId, token);
        if (branch is null)
        {
            await MarkInboxOnlyAsync(envelope.EventId, token);
            return;
        }

        // Đơn đã thanh toán (hoặc đã hủy) trước khi kịp xử lý order.created: để order.paid gửi thẻ, tránh tin trùng.
        if (envelope.Type == "order.created" && order.Status != OrderStatus.PendingPayment)
        {
            await MarkInboxOnlyAsync(envelope.EventId, token);
            return;
        }

        if (envelope.Type == "order.paid" && receipts is not null)
        {
            // In tự động là phụ: lỗi dựng phiếu không được chặn tin Telegram báo đơn (nhân viên vẫn in lại tay được).
            try { await receipts.QueueAutomaticAsync(envelope.EventId, order, branch, token); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (logger is not null) LogAutoPrintFailed(logger, order.Code, exception);
            }
        }

        (NotificationType type, string html, int? waitedMinutes) = BuildMessage(envelope, order, branch);
        DateTimeOffset now = clock.GetUtcNow();

        if (branch.TelegramChatId is not long chatId)
        {
            await RecordResultAsync(envelope.EventId, new Notification
            {
                Id = Guid.CreateVersion7(),
                Type = type,
                Channel = NotificationChannel.Telegram,
                Status = NotificationStatus.Skipped,
                Attempts = attempt + 1,
                BranchId = branch.Id,
                OrderId = order.Id,
                OrderCode = order.Code,
                WaitedMinutes = waitedMinutes,
                CreatedAt = now
            }, extraAlert: null, token);
            return;
        }

        try
        {
            long? messageId = null;
            bool hasCard = envelope.Type is "order.created" or "order.paid" && await _messenger.HasCardAsync(order.Id, chatId, token);
            if (envelope.Type == "order.created")
            {
                if (hasCard)
                {
                    await MarkInboxOnlyAsync(envelope.EventId, token);
                    return;
                }
                messageId = await _messenger.SendOrderCardAsync(order, branch, chatId, restoredFromExpiry: false, latePayment: false, token);
            }
            else if (envelope.Type == "order.paid" && hasCard)
            {
                // Thẻ chờ thanh toán đã có: sửa thẻ để bỏ nút "Đã nhận tiền"/"Hủy đơn", rồi gửi tin mới báo khách đã thanh toán.
                await _messenger.RefreshAsync(order.Id, token);
                bool manual = envelope.Data.TryGetProperty("method", out JsonElement mEl) && mEl.GetString() == "MANUAL";
                await telegramSender.SendHtmlAsync(chatId, TelegramMessageFormatter.FormatPaymentReceived(order, branch, manual), token);
            }
            else if (envelope.Type == "order.paid")
            {
                bool restoredFlag = envelope.Data.TryGetProperty("restoredFromExpiry", out JsonElement rEl) && rEl.ValueKind == JsonValueKind.True;
                bool lateFlag = envelope.Data.TryGetProperty("latePayment", out JsonElement lEl) && lEl.ValueKind == JsonValueKind.True;
                messageId = await _messenger.SendOrderCardAsync(order, branch, chatId, restoredFlag, lateFlag, token);
            }
            else
            {
                await telegramSender.SendHtmlAsync(chatId, html, token);
            }
            await RecordResultAsync(envelope.EventId, new Notification
            {
                Id = Guid.CreateVersion7(),
                Type = type,
                Channel = NotificationChannel.Telegram,
                Status = NotificationStatus.Sent,
                Attempts = attempt + 1,
                BranchId = branch.Id,
                OrderId = order.Id,
                OrderCode = order.Code,
                WaitedMinutes = waitedMinutes,
                CreatedAt = now,
                SentAt = clock.GetUtcNow()
            }, extraAlert: null, token, messageId is long id && id > 0 ? new TelegramMessage
            {
                Id = Guid.CreateVersion7(),
                OrderId = order.Id,
                ChatId = chatId,
                MessageId = id,
                SentAt = clock.GetUtcNow()
            } : null);
        }
        catch (TelegramPermanentException ex)
        {
            string truncatedError = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
            Notification failed = new()
            {
                Id = Guid.CreateVersion7(),
                Type = type,
                Channel = NotificationChannel.Telegram,
                Status = NotificationStatus.Failed,
                Attempts = attempt + 1,
                BranchId = branch.Id,
                OrderId = order.Id,
                OrderCode = order.Code,
                WaitedMinutes = waitedMinutes,
                LastError = truncatedError,
                CreatedAt = now
            };
            Notification misconfigured = new()
            {
                Id = Guid.CreateVersion7(),
                Type = NotificationType.TelegramMisconfigured,
                Channel = NotificationChannel.InApp,
                Status = NotificationStatus.Sent,
                Attempts = 1,
                BranchId = branch.Id,
                OrderId = order.Id,
                OrderCode = order.Code,
                LastError = truncatedError,
                CreatedAt = now,
                SentAt = now
            };
            await RecordResultAsync(envelope.EventId, failed, misconfigured, token);
        }
    }

    private static (NotificationType Type, string Html, int? WaitedMinutes) BuildMessage(EventEnvelope envelope, Order order, Branch branch)
    {
        switch (envelope.Type)
        {
            case "order.created":
                return (NotificationType.OrderNew, TelegramMessageFormatter.FormatOrderCard(order, branch, restoredFromExpiry: false, latePayment: false), null);

            case "order.paid":
                bool restored = envelope.Data.TryGetProperty("restoredFromExpiry", out JsonElement rEl) && rEl.ValueKind == JsonValueKind.True;
                bool late = envelope.Data.TryGetProperty("latePayment", out JsonElement lEl) && lEl.ValueKind == JsonValueKind.True;
                return (NotificationType.OrderNew, TelegramMessageFormatter.FormatOrderCard(order, branch, restored, late), null);

            case "order.status_changed":
                string from = envelope.Data.TryGetProperty("from", out JsonElement fromEl) ? fromEl.GetString() ?? "" : "";
                return (NotificationType.OrderCancelled, TelegramMessageFormatter.FormatOrderCancelled(order, branch, from), null);

            case "order.abandoned":
                int waited = envelope.Data.TryGetProperty("waitedMinutes", out JsonElement wEl) && wEl.TryGetInt32(out int m) ? m : 10;
                return (NotificationType.AbandonedAlert, TelegramMessageFormatter.FormatOrderAbandoned(order, branch, waited), waited);

            default:
                throw new FormatException("Loại sự kiện không được hỗ trợ.");
        }
    }

    private async Task MarkInboxOnlyAsync(Guid eventId, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx = await db.Database.BeginTransactionAsync(token);
        string key = "notifier:" + eventId;
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", token);
        if (!await db.InboxMessages.AnyAsync(v => v.Consumer == MessagingTopology.NotifierQueue && v.EventId == eventId, token))
        {
            db.InboxMessages.Add(new() { Consumer = MessagingTopology.NotifierQueue, EventId = eventId, ProcessedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(token);
        }
        await tx.CommitAsync(token);
    }

    private async Task RecordResultAsync(Guid eventId, Notification main, Notification? extraAlert, CancellationToken token, TelegramMessage? sentMessage = null)
    {
        db.ChangeTracker.Clear();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx = await db.Database.BeginTransactionAsync(token);
        string key = "notifier:" + eventId;
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", token);
        if (!await db.InboxMessages.AnyAsync(v => v.Consumer == MessagingTopology.NotifierQueue && v.EventId == eventId, token))
        {
            db.InboxMessages.Add(new() { Consumer = MessagingTopology.NotifierQueue, EventId = eventId, ProcessedAt = clock.GetUtcNow() });
            db.Notifications.Add(main);
            if (extraAlert is not null) db.Notifications.Add(extraAlert);
            if (sentMessage is not null) db.TelegramMessages.Add(sentMessage);
            await db.SaveChangesAsync(token);
        }
        await tx.CommitAsync(token);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Không xếp được lệnh in tự động cho đơn {OrderCode}.")]
    private static partial void LogAutoPrintFailed(ILogger logger, string orderCode, Exception exception);
}
