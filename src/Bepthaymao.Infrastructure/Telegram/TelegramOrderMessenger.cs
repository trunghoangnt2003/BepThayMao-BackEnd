using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Events;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Domain.Telegram;
using Bepthaymao.Infrastructure.Notifications;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bepthaymao.Infrastructure.Telegram;

/// <summary>Gửi tin đơn kèm nút và sửa tin theo trạng thái hiện tại của đơn (nguồn sự thật là PostgreSQL).</summary>
public sealed class TelegramOrderMessenger(AppDbContext db, ITelegramSender sender, TimeProvider clock, IOptions<TelegramOptions>? options = null)
{
    private string? OrderUrl => string.IsNullOrWhiteSpace(options?.Value.AdminBaseUrl)
        ? null
        : options.Value.AdminBaseUrl.TrimEnd('/') + "/orders";

    /// <summary>Nội dung tin đơn đầy đủ: thân tin đơn + dòng trạng thái.</summary>
    public async Task<string> RenderAsync(Order order, Branch branch, CancellationToken cancellationToken)
    {
        string? actor = await ActorNameAsync(order, cancellationToken);
        string body = TelegramMessageFormatter.FormatOrderCard(order, branch, restoredFromExpiry: false, latePayment: order.LatePayment);
        return body + "\n\n" + TelegramOrderPresenter.StatusLine(order, actor);
    }

    /// <summary>Gửi thẻ đơn kèm nút theo trạng thái hiện tại; trả <c>message_id</c> để sửa tin về sau.</summary>
    public async Task<long> SendOrderCardAsync(Order order, Branch branch, long chatId, bool restoredFromExpiry, bool latePayment, CancellationToken cancellationToken)
    {
        string html = TelegramMessageFormatter.FormatOrderCard(order, branch, restoredFromExpiry, latePayment)
            + "\n\n" + TelegramOrderPresenter.StatusLine(order, null);
        return await sender.SendWithKeyboardAsync(chatId, html, TelegramOrderPresenter.KeyboardFor(order.Status, order.Id), cancellationToken);
    }

    /// <summary>Đơn đã có thẻ trong group <paramref name="chatId"/> chưa.</summary>
    public Task<bool> HasCardAsync(Guid orderId, long chatId, CancellationToken cancellationToken) =>
        db.TelegramMessages.AsNoTracking().AnyAsync(m => m.OrderId == orderId && m.ChatId == chatId, cancellationToken);

    /// <summary>Sửa tin của đơn theo trạng thái hiện tại. Không có tin đã gửi thì bỏ qua. Lỗi 403 đánh dấu cơ sở <c>Error</c>.</summary>
    public async Task RefreshAsync(Guid orderId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        Order? order = await db.Orders.Include(o => o.Items).AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null) return;
        Branch? branch = await db.Branches.SingleOrDefaultAsync(b => b.Id == order.BranchId, cancellationToken);
        if (branch?.TelegramChatId is not long chatId) return;
        TelegramMessage? message = await db.TelegramMessages.SingleOrDefaultAsync(m => m.OrderId == orderId && m.ChatId == chatId, cancellationToken);
        if (message is null) return;

        string html = await RenderAsync(order, branch, cancellationToken);
        try
        {
            await sender.EditMessageAsync(chatId, message.MessageId, html, TelegramOrderPresenter.KeyboardFor(order.Status, order.Id), cancellationToken);
            message.LastEditedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (TelegramPermanentException ex) when (ex.StatusCode is 401 or 403 or 404)
        {
            await MarkErrorAsync(branch, ex.Message, order.Id, order.Code, cancellationToken);
        }
    }

    /// <summary>Hiện danh sách lý do hủy ngay trên tin đang bấm (chỉ đổi keyboard, giữ nguyên nội dung).</summary>
    public async Task ShowCancelMenuAsync(Order order, Branch branch, long chatId, long messageId, CancellationToken cancellationToken)
    {
        string html = await RenderAsync(order, branch, cancellationToken);
        await sender.EditMessageAsync(chatId, messageId, html, TelegramOrderPresenter.CancelReasonsKeyboard(order.Id, OrderUrl), cancellationToken);
    }

    /// <summary>Đưa cơ sở sang <c>Error</c> kèm mô tả đã làm sạch và cảnh báo in-app cho Owner.</summary>
    public async Task MarkErrorAsync(Branch branch, string error, Guid? orderId, string? orderCode, CancellationToken cancellationToken)
    {
        string clean = error.Length > 300 ? error[..300] : error;
        branch.MarkTelegramError(clean);
        db.Notifications.Add(new Notification
        {
            Id = Guid.CreateVersion7(),
            Type = NotificationType.TelegramMisconfigured,
            Channel = NotificationChannel.InApp,
            Status = NotificationStatus.Sent,
            Attempts = 1,
            BranchId = branch.Id,
            OrderId = orderId,
            OrderCode = orderCode,
            LastError = clean,
            CreatedAt = clock.GetUtcNow(),
            SentAt = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<string?> ActorNameAsync(Order order, CancellationToken cancellationToken)
    {
        if (order.Status is not (OrderStatus.Accepted or OrderStatus.Cancelled)) return null;
        Guid? actorId = await db.OrderStatusChanges.AsNoTracking()
            .Where(c => c.OrderId == order.Id && c.To == order.Status)
            .OrderByDescending(c => c.At).Select(c => (Guid?)c.ActorUserId).FirstOrDefaultAsync(cancellationToken);
        if (actorId is null) return null;
        return await db.Users.AsNoTracking().Where(u => u.Id == actorId).Select(u => u.UserName).FirstOrDefaultAsync(cancellationToken);
    }
}
