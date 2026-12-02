using System.Text.Json;
using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Messaging;
using Bepthaymao.Application.Auth;
using Bepthaymao.Application.Orders;
using Bepthaymao.Application.Orders.ChangeOrderStatus;
using Bepthaymao.Application.Payments;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Domain.Telegram;
using Bepthaymao.Infrastructure.Identity;
using Bepthaymao.Infrastructure.Messaging;
using Bepthaymao.Infrastructure.Notifications;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;

namespace Bepthaymao.Infrastructure.Telegram;

/// <summary>
/// Tiêu thụ <c>telegram-in.q</c>: nút Đã nhận tiền (xác nhận tiền thủ công)/Hủy đơn, nút Nhận của tin cũ, liên kết tài khoản bằng mã, group chờ liên kết và group nâng cấp.
/// Mọi quyết định quyền nằm ở backend; <c>callback_data</c> chỉ dùng để tìm đơn.
/// </summary>
public sealed class TelegramUpdateConsumer(
    AppDbContext db,
    ITelegramSender sender,
    IUserAuthenticator authenticator,
    UserManager<AppUser> users,
    ICommandHandler<ChangeOrderStatusCommand, OrderDto> changeStatus,
    IPaymentOperations payments,
    DelegatedCurrentUser actor,
    TelegramLinkService links,
    TelegramOrderMessenger messenger,
    TelegramCallbackRateLimiter limiter,
    TimeProvider clock)
{
    private const string _noPermission = "Bạn không có quyền với đơn này.";
    private const string _notLinked = "Chưa liên kết tài khoản. Vào Web Admin → Liên kết Telegram.";

    public Task<bool> ConsumeOneAsync(IChannel channel, CancellationToken token) =>
        QueueDeliveryHelper.ConsumeOneAsync(db, clock, channel, MessagingTopology.TelegramInQueue, ProcessAsync, token);

    public async Task ProcessAsync(ReadOnlyMemory<byte> body, int attempt, CancellationToken token)
    {
        EventEnvelope envelope = JsonSerializer.Deserialize<EventEnvelope>(body.Span, JsonSerializerOptions.Web) ?? throw new JsonException();
        if (envelope.Version != 1 || envelope.EventId == Guid.Empty || envelope.Data.ValueKind != JsonValueKind.Object)
            throw new FormatException("Sự kiện Telegram không hợp lệ.");
        if (envelope.Type is not (TelegramWebhookIngest.EventType or TelegramAdminService.TestEventType))
        {
            await MarkInboxAsync(envelope.EventId, token);
            return;
        }

        db.ChangeTracker.Clear();
        if (await db.InboxMessages.AnyAsync(v => v.Consumer == MessagingTopology.TelegramInQueue && v.EventId == envelope.EventId, token)) return;

        if (envelope.Type == TelegramAdminService.TestEventType)
        {
            await HandleTestMessageAsync(envelope.Data, token);
            await MarkInboxAsync(envelope.EventId, token);
            return;
        }

        TelegramInbound update = envelope.Data.Deserialize<TelegramInbound>(TelegramJson.Options) ?? throw new JsonException();
        switch (update.Kind)
        {
            case TelegramInboundKind.CallbackQuery:
                await HandleCallbackAsync(update, token);
                break;
            case TelegramInboundKind.LinkAttempt:
                await HandleLinkAttemptAsync(update, token);
                break;
            case TelegramInboundKind.BotMembership:
                await HandleMembershipAsync(update, token);
                break;
            case TelegramInboundKind.GroupMigrated:
                await HandleMigrationAsync(update, token);
                break;
        }
        await MarkInboxAsync(envelope.EventId, token);
    }

    /// <summary>Xóa bản ghi chống trùng <c>telegram_updates</c> quá 7 ngày (Telegram không gửi lại update cũ hơn).</summary>
    public async Task CleanupOldUpdatesAsync(CancellationToken token)
    {
        DateTimeOffset cutoff = clock.GetUtcNow().AddDays(-7);
        await db.TelegramUpdates.Where(u => u.ReceivedAt < cutoff).ExecuteDeleteAsync(token);
    }

    private async Task HandleCallbackAsync(TelegramInbound update, CancellationToken token)
    {
        string callbackId = update.CallbackQueryId ?? "";
        if (!limiter.TryAcquire(update.FromId, clock.GetUtcNow()))
        {
            await AnswerAsync(callbackId, "Thao tác quá nhanh. Thử lại sau vài giây.", token);
            return;
        }
        TelegramCallback? callback = TelegramCallbackData.Decode(update.CallbackData);
        if (callback is null)
        {
            await AnswerAsync(callbackId, "Nút không hợp lệ.", token);
            return;
        }

        db.ChangeTracker.Clear();
        Order? order = await db.Orders.Include(o => o.Items).AsNoTracking().SingleOrDefaultAsync(o => o.Id == callback.OrderId, token);
        Branch? branch = order is null ? null : await db.Branches.AsNoTracking().SingleOrDefaultAsync(b => b.Id == order.BranchId, token);
        if (order is null || branch is null)
        {
            await AnswerAsync(callbackId, _noPermission, token);
            return;
        }
        // Nút ở group cũ hoặc group khác không còn hiệu lực sau khi đổi liên kết.
        if (branch.TelegramChatId != update.ChatId)
        {
            await AnswerAsync(callbackId, "Nút này không còn hiệu lực.", token);
            return;
        }

        TelegramUserLink? link = await db.TelegramUserLinks.AsNoTracking().SingleOrDefaultAsync(l => l.TelegramUserId == update.FromId, token);
        if (link is null)
        {
            await AnswerAsync(callbackId, _notLinked, token);
            return;
        }
        AuthenticatedUser? user = await ActiveUserAsync(link.UserId, token);
        if (user is null)
        {
            await AnswerAsync(callbackId, "Tài khoản không còn hoạt động.", token);
            return;
        }
        if (!CanAct(user, branch))
        {
            await AnswerAsync(callbackId, _noPermission, token);
            return;
        }

        actor.Set(user);
        try
        {
            string? answer = await ApplyAsync(callback, order, branch, update, token);
            await AnswerAsync(callbackId, answer, token);
        }
        catch (Exception ex) when (ex is NotFoundException or ForbiddenException)
        {
            await AnswerAsync(callbackId, _noPermission, token);
        }
        catch (ConflictException)
        {
            db.ChangeTracker.Clear();
            OrderStatus current = await db.Orders.AsNoTracking().Where(o => o.Id == order.Id).Select(o => o.Status).SingleAsync(token);
            await AnswerAsync(callbackId, $"Đơn đã được xử lý (trạng thái: {TelegramOrderPresenter.StatusLabel(current)}).", token);
            await RefreshSafelyAsync(order.Id, token);
        }
        finally
        {
            actor.Clear();
        }
    }

    private async Task<string?> ApplyAsync(TelegramCallback callback, Order order, Branch branch, TelegramInbound update, CancellationToken token)
    {
        switch (callback.Action)
        {
            case TelegramOrderAction.Accept:
                await changeStatus.Handle(new ChangeOrderStatusCommand(order.Id, OrderStatus.Accepted, null, null, StatusChangeSource.Telegram), token);
                await RefreshSafelyAsync(order.Id, token);
                return "Đã nhận đơn.";
            case TelegramOrderAction.ConfirmPayment:
                // Chỉ đơn còn chờ thanh toán; đơn đã trả, đã hủy hay hết hạn thì báo đã xử lý và sửa lại tin.
                if (order.Status != OrderStatus.PendingPayment) throw new ConflictException("status", "Đơn không còn chờ thanh toán.");
                await payments.ConfirmAsync(order.Id, null, StatusChangeSource.Telegram, SafeUsername(update.FromUsername), token);
                await RefreshSafelyAsync(order.Id, token);
                return "Đã xác nhận khách đã thanh toán.";
            case TelegramOrderAction.Cancel:
                await changeStatus.Handle(new ChangeOrderStatusCommand(order.Id, OrderStatus.Cancelled,
                    (CancelReasonCode)callback.ReasonCode!.Value, null, StatusChangeSource.Telegram), token);
                await RefreshSafelyAsync(order.Id, token);
                return "Đã hủy đơn.";
            case TelegramOrderAction.CancelMenu:
                if (order.Status is not (OrderStatus.PendingPayment or OrderStatus.Paid or OrderStatus.Accepted)) throw new ConflictException("status", "Đơn không còn hủy được.");
                await messenger.ShowCancelMenuAsync(order, branch, update.ChatId, update.MessageId, token);
                return null;
            default:
                await RefreshSafelyAsync(order.Id, token);
                return null;
        }
    }

    private async Task HandleLinkAttemptAsync(TelegramInbound update, CancellationToken token)
    {
        (TelegramLinkResult result, Guid? userId) = await links.RedeemAsync(update.LinkCandidate ?? "", update.FromId, update.FromUsername, token);
        string text = result switch
        {
            TelegramLinkResult.Linked => "Đã liên kết tài khoản. Bạn có thể nhận hoặc hủy đơn ngay trong group của cơ sở.",
            TelegramLinkResult.TelegramAccountInUse => "Telegram này đã liên kết với tài khoản khác. Hủy liên kết cũ trên Web Admin trước.",
            _ => "Mã không hợp lệ."
        };
        _ = userId;
        await ReplySafelyAsync(update.ChatId, text, token);
    }

    private async Task HandleTestMessageAsync(JsonElement data, CancellationToken token)
    {
        if (!data.TryGetProperty("branchId", out JsonElement idElement) || !idElement.TryGetGuid(out Guid branchId)) throw new FormatException("Thiếu branchId.");
        db.ChangeTracker.Clear();
        Branch? branch = await db.Branches.SingleOrDefaultAsync(b => b.Id == branchId, token);
        if (branch?.TelegramChatId is not long chatId) return;
        try
        {
            await sender.SendHtmlAsync(chatId, "Tin thử từ hệ thống đặt xôi: kết nối Telegram hoạt động.", token);
            branch.MarkTelegramConnected();
            await db.SaveChangesAsync(token);
        }
        catch (TelegramPermanentException ex)
        {
            await messenger.MarkErrorAsync(branch, ex.Message, null, null, token);
        }
    }

    private async Task HandleMembershipAsync(TelegramInbound update, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        DateTimeOffset now = clock.GetUtcNow();
        Branch? linked = await db.Branches.SingleOrDefaultAsync(b => b.TelegramChatId == update.ChatId, token);
        bool present = update.BotStatus is "member" or "administrator";

        if (present)
        {
            if (linked is not null)
            {
                linked.MarkTelegramConnected();
                await db.SaveChangesAsync(token);
                return;
            }
            TelegramDiscoveredChat? chat = await db.TelegramDiscoveredChats.SingleOrDefaultAsync(c => c.ChatId == update.ChatId, token);
            if (chat is null)
            {
                db.TelegramDiscoveredChats.Add(new TelegramDiscoveredChat
                {
                    ChatId = update.ChatId,
                    Title = update.ChatTitle ?? "",
                    BotStatus = update.BotStatus!,
                    DiscoveredAt = now,
                    UpdatedAt = now
                });
            }
            else
            {
                chat.Title = update.ChatTitle ?? chat.Title;
                chat.BotStatus = update.BotStatus!;
                chat.UpdatedAt = now;
            }
            await db.SaveChangesAsync(token);
            return;
        }

        // Bot bị xóa hoặc bị hạn chế.
        await db.TelegramDiscoveredChats.Where(c => c.ChatId == update.ChatId).ExecuteDeleteAsync(token);
        if (linked is not null)
        {
            string reason = update.BotStatus is "left" or "kicked" ? "Bot đã bị xóa khỏi group." : "Bot bị hạn chế quyền trong group.";
            await messenger.MarkErrorAsync(linked, reason, null, null, token);
        }
    }

    private async Task HandleMigrationAsync(TelegramInbound update, CancellationToken token)
    {
        if (update.MigrateToChatId is not long newChatId) return;
        db.ChangeTracker.Clear();
        await db.TelegramDiscoveredChats.Where(c => c.ChatId == update.ChatId).ExecuteDeleteAsync(token);
        Branch? branch = await db.Branches.SingleOrDefaultAsync(b => b.TelegramChatId == update.ChatId, token);
        if (branch is null) return;
        branch.MigrateTelegramChat(newChatId);
        await db.SaveChangesAsync(token);
    }

    private async Task<AuthenticatedUser?> ActiveUserAsync(Guid userId, CancellationToken token)
    {
        AppUser? identity = await users.FindByIdAsync(userId.ToString());
        if (identity is null || await users.IsLockedOutAsync(identity)) return null;
        return await authenticator.FindByIdAsync(userId, token);
    }

    private static bool CanAct(AuthenticatedUser user, Branch branch) => user.Role switch
    {
        UserRole.BranchManager => user.BranchId == branch.Id,
        UserRole.Owner => user.OwnerId == branch.OwnerId,
        _ => false
    };

    private async Task RefreshSafelyAsync(Guid orderId, CancellationToken token)
    {
        try { await messenger.RefreshAsync(orderId, token); }
        catch (Exception ex) when (ex is TelegramTransientException or TelegramPermanentException)
        {
            // Tin sẽ được sửa lại khi sự kiện order.status_changed qua notifier.q; không làm hỏng thao tác đã thành công.
        }
    }

    private async Task AnswerAsync(string callbackId, string? text, CancellationToken token)
    {
        try { await sender.AnswerCallbackAsync(callbackId, text, showAlert: text is not null, token); }
        catch (Exception ex) when (ex is TelegramTransientException or TelegramPermanentException)
        {
            // Callback quá hạn hoặc lỗi mạng: chỉ là phản hồi giao diện, không retry.
        }
    }

    private async Task ReplySafelyAsync(long chatId, string text, CancellationToken token)
    {
        try { await sender.SendHtmlAsync(chatId, text, token); }
        catch (Exception ex) when (ex is TelegramTransientException or TelegramPermanentException)
        {
            // Người dùng chặn bot hoặc lỗi mạng: liên kết đã xử lý xong, không retry.
        }
    }

    private async Task MarkInboxAsync(Guid eventId, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        DateTimeOffset now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO inbox_messages (consumer, event_id, processed_at) VALUES ({MessagingTopology.TelegramInQueue}, {eventId}, {now}) ON CONFLICT DO NOTHING", token);
    }

    /// <summary>Username Telegram chỉ gồm chữ Latin, số và gạch dưới (5–32 ký tự); giá trị khác bị bỏ thay vì lưu nguyên văn.</summary>
    private static string? SafeUsername(string? username) =>
        username is { Length: >= 5 and <= 32 } && username.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? username : null;
}
