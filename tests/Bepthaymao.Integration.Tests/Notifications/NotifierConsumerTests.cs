using System.Globalization;
using System.Text.Json;
using Bepthaymao.Application.Orders;
using Bepthaymao.Domain.Events;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Infrastructure.Notifications;
using Bepthaymao.Infrastructure.Persistence;
using Bepthaymao.Integration.Tests.Infrastructure;
using Bepthaymao.Integration.Tests.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bepthaymao.Integration.Tests.Notifications;

[Collection(SharedInfrastructure.Name)]
public sealed class NotifierConsumerTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private PaymentWorld _world = null!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _world = await PaymentWorld.CreateAsync(infrastructure);
    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    private sealed class StubSender(Exception? failure = null) : ITelegramSender
    {
        public List<(long ChatId, string Html)> Sent { get; } = [];
        public Task SendHtmlAsync(long chatId, string htmlText, CancellationToken cancellationToken)
        {
            if (failure is not null) throw failure;
            Sent.Add((chatId, htmlText));
            return Task.CompletedTask;
        }

        public List<TelegramKeyboard?> Keyboards { get; } = [];
        public List<(long ChatId, long MessageId, string Html)> Edits { get; } = [];
        public List<TelegramKeyboard?> EditKeyboards { get; } = [];

        public Task<long> SendWithKeyboardAsync(long chatId, string htmlText, TelegramKeyboard? keyboard, CancellationToken cancellationToken)
        {
            if (failure is not null) throw failure;
            Sent.Add((chatId, htmlText));
            Keyboards.Add(keyboard);
            return Task.FromResult(500L + Sent.Count);
        }

        public Task EditMessageAsync(long chatId, long messageId, string htmlText, TelegramKeyboard? keyboard, CancellationToken cancellationToken)
        {
            if (failure is not null) throw failure;
            Edits.Add((chatId, messageId, htmlText));
            EditKeyboards.Add(keyboard);
            return Task.CompletedTask;
        }

        public Task AnswerCallbackAsync(string callbackQueryId, string? text, bool showAlert, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetWebhookAsync(string url, string secret, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Dựng phiếu luôn lỗi (font hỏng...); các thao tác khác không dùng trong consumer.</summary>
    private sealed class BrokenPrinting : IReceiptPrinting
    {
        public Task QueueAutomaticAsync(Guid eventId, Order order, Bepthaymao.Domain.Branches.Branch branch, CancellationToken token) =>
            throw new InvalidOperationException("font hỏng");
        public Task<ReceiptPrinterConfiguration> GetAsync(Guid branchId, CancellationToken token) => throw new NotSupportedException();
        public Task<ReceiptPrinterConfiguration> SaveAsync(Guid branchId, ReceiptPrinterSettings settings, CancellationToken token) => throw new NotSupportedException();
        public Task<ReceiptPrinterDeviceKey> RotateKeyAsync(Guid branchId, CancellationToken token) => throw new NotSupportedException();
        public Task QueueTestAsync(Guid branchId, CancellationToken token) => throw new NotSupportedException();
        public Task<byte[]> PreviewAsync(Guid branchId, int width, ReceiptCopy copy, CancellationToken token) => throw new NotSupportedException();
        public Task<ReceiptLookupQr> GetLookupQrAsync(Guid orderId, CancellationToken token) => throw new NotSupportedException();
        public Task QueueOrderAsync(Guid orderId, ReceiptCopy copy, CancellationToken token) => throw new NotSupportedException();
        public Task<ReceiptPrintPacket?> ClaimAsync(Guid branchId, string key, CancellationToken token) => throw new NotSupportedException();
        public Task AcknowledgeAsync(Guid branchId, string key, Guid jobId, bool sent, CancellationToken token) => throw new NotSupportedException();
    }

    private static byte[] Envelope(Guid eventId, string type, object data) =>
        JsonSerializer.SerializeToUtf8Bytes(new { eventId, type, occurredAt = DateTimeOffset.UtcNow, version = 1, data }, JsonSerializerOptions.Web);

    private async Task ProcessAsync(ITelegramSender sender, byte[] body)
    {
        using IServiceScope scope = _world.OpenScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await new NotifierConsumer(db, sender, _world.Clock).ProcessAsync(body, 0, Token);
    }

    private async Task<List<Notification>> NotificationsAsync(Guid orderId)
    {
        using IServiceScope scope = _world.OpenScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
            .Where(n => n.OrderId == orderId).OrderBy(n => n.CreatedAt).ToListAsync(Token);
    }

    [Fact]
    public async Task PaidEventSendsOneMessageAndDuplicateDeliveryIsIgnored()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        StubSender sender = new();
        byte[] body = Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id });

        await ProcessAsync(sender, body);
        await ProcessAsync(sender, body);

        (long chatId, string html) = Assert.Single(sender.Sent);
        Assert.Equal(NotificationWorld.ChatId, chatId);
        Assert.Contains(order.Code, html, StringComparison.Ordinal);
        Notification saved = Assert.Single(await NotificationsAsync(order.Id));
        Assert.Equal((NotificationType.OrderNew, NotificationStatus.Sent), (saved.Type, saved.Status));
    }

    [Fact]
    public async Task PaidEventStillSendsTelegramWhenAutomaticPrintingFails()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        StubSender sender = new();
        BrokenPrinting printing = new();

        using IServiceScope scope = _world.OpenScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await new NotifierConsumer(db, sender, _world.Clock, printing)
            .ProcessAsync(Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id }), 0, Token);

        Assert.Contains(order.Code, Assert.Single(sender.Sent).Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PaidEventWithoutCardSendsCardWithoutButtonsAndStoresMessageId()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        StubSender sender = new();

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id }));

        Assert.Null(Assert.Single(sender.Keyboards));
        Assert.Contains("Đã thanh toán", Assert.Single(sender.Sent).Html, StringComparison.Ordinal);
        using IServiceScope scope = _world.OpenScope();
        Bepthaymao.Domain.Telegram.TelegramMessage stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .TelegramMessages.AsNoTracking().SingleAsync(m => m.OrderId == order.Id, Token);
        Assert.Equal((NotificationWorld.ChatId, 501L), (stored.ChatId, stored.MessageId));
    }

    [Fact]
    public async Task CreatedEventSendsPendingCardWithCompleteAndCancelButtons()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await _world.PlaceAsync();
        StubSender sender = new();

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.created", new { orderId = order.Id }));

        TelegramKeyboard keyboard = Assert.Single(sender.Keyboards)!;
        Assert.Equal(["✅ Đã nhận tiền", "❌ Hủy"], keyboard.Rows[0].Select(b => b.Text));
        string html = Assert.Single(sender.Sent).Html;
        Assert.Contains("Chờ thanh toán", html, StringComparison.Ordinal);
        Assert.Contains(order.ItemsTotal.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '.') + " đ", html, StringComparison.Ordinal);
        using IServiceScope scope = _world.OpenScope();
        Bepthaymao.Domain.Telegram.TelegramMessage stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .TelegramMessages.AsNoTracking().SingleAsync(m => m.OrderId == order.Id, Token);
        Assert.Equal(501L, stored.MessageId);
    }

    [Fact]
    public async Task PaymentAfterPendingCardRemovesButtonsAndSendsNewPaidNotice()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await _world.PlaceAsync();
        StubSender sender = new();
        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.created", new { orderId = order.Id }));
        using (IServiceScope scope = _world.OpenScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Order tracked = await db.Orders.SingleAsync(o => o.Id == order.Id, Token);
            Assert.True(tracked.ReceivePayment(tracked.ItemsTotal, _world.Clock.GetUtcNow(), _world.Clock.GetUtcNow()));
            await db.SaveChangesAsync(Token);
        }

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id, method = "QR_SEPAY" }));

        (long chatId, long messageId, string edited) = Assert.Single(sender.Edits);
        Assert.Equal((NotificationWorld.ChatId, 501L), (chatId, messageId));
        Assert.Null(Assert.Single(sender.EditKeyboards));
        Assert.Contains("Đã thanh toán", edited, StringComparison.Ordinal);
        Assert.Equal(2, sender.Sent.Count);
        Assert.Contains("KHÁCH ĐÃ THANH TOÁN", sender.Sent[1].Html, StringComparison.Ordinal);
        Assert.DoesNotContain("thủ công", sender.Sent[1].Html, StringComparison.Ordinal);
        Assert.Single(sender.Keyboards); // tin báo đã thanh toán gửi không kèm nút
        Assert.Equal(2, (await NotificationsAsync(order.Id)).Count);
    }

    [Fact]
    public async Task CreatedEventForAlreadyPaidOrderSendsNothing()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        StubSender sender = new();

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.created", new { orderId = order.Id }));

        Assert.Empty(sender.Sent);
        Assert.Empty(await NotificationsAsync(order.Id));
    }

    [Fact]
    public async Task ExpiredEventEditsPendingCardAndRemovesButtons()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await _world.PlaceAsync(minutesAgo: 16);
        StubSender sender = new();
        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.created", new { orderId = order.Id }));
        await _world.ExpireAsync(order);

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.expired", new { orderId = order.Id }));

        Assert.Single(sender.Sent);
        Assert.Contains("Hết hạn thanh toán", Assert.Single(sender.Edits).Html, StringComparison.Ordinal);
        Assert.Null(Assert.Single(sender.EditKeyboards));
    }

    [Fact]
    public async Task StatusChangeEditsStoredMessageWithoutSendingNewOne()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        StubSender sender = new();
        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id }));
        using (IServiceScope scope = _world.OpenScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Order tracked = await db.Orders.SingleAsync(o => o.Id == order.Id, Token);
            DateTimeOffset now = _world.Clock.GetUtcNow();
            tracked.Accept(now);
            // Nhận tay luôn đi qua ChangeOrderStatusFeature, nơi ghi audit kèm người bấm.
            Guid managerId = await db.Users.Where(u => u.UserName == "manager-a").Select(u => u.Id).SingleAsync(Token);
            db.OrderStatusChanges.Add(new OrderStatusChange
            {
                Id = Guid.CreateVersion7(),
                OrderId = order.Id,
                ActorUserId = managerId,
                Source = StatusChangeSource.Telegram,
                From = OrderStatus.Paid,
                To = OrderStatus.Accepted,
                At = now
            });
            await db.SaveChangesAsync(Token);
        }

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.status_changed", new { orderId = order.Id, from = "Paid", to = "Accepted" }));

        Assert.Single(sender.Sent);
        (long chatId, long messageId, string html) = Assert.Single(sender.Edits);
        Assert.Equal((NotificationWorld.ChatId, 501L), (chatId, messageId));
        Assert.Contains("Nhận bởi manager-a", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Tự nhận", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PaidEventForAutoAcceptedOrderShowsSystemAcceptance()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world, autoAccept: true);
        StubSender sender = new();

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id }));

        string html = Assert.Single(sender.Sent).Html;
        Assert.Contains("Tự nhận lúc", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Nhận bởi", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BranchWithoutChatIdIsSkippedWithoutSending()
    {
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        StubSender sender = new();

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id }));

        Assert.Empty(sender.Sent);
        Assert.Equal(NotificationStatus.Skipped, Assert.Single(await NotificationsAsync(order.Id)).Status);
    }

    [Fact]
    public async Task PermanentTelegramErrorRecordsFailureAndInAppMisconfiguredAlert()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);

        await ProcessAsync(new StubSender(new TelegramPermanentException(403, "Telegram API lỗi cấu hình (403).")),
            Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id }));

        List<Notification> saved = await NotificationsAsync(order.Id);
        Assert.Contains(saved, n => n is { Channel: NotificationChannel.Telegram, Status: NotificationStatus.Failed });
        Assert.Contains(saved, n => n is { Type: NotificationType.TelegramMisconfigured, Channel: NotificationChannel.InApp });
    }

    [Fact]
    public async Task TransientTelegramErrorPropagatesForRetryAndWritesNothing()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);

        await Assert.ThrowsAsync<TelegramTransientException>(() => ProcessAsync(
            new StubSender(new TelegramTransientException("Telegram API tạm lỗi (503).")),
            Envelope(Guid.NewGuid(), "order.paid", new { orderId = order.Id })));

        Assert.Empty(await NotificationsAsync(order.Id));
    }

    [Fact]
    public async Task OnlyCancellationFromPaidOrAcceptedNotifies()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        StubSender sender = new();

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.status_changed", new { orderId = order.Id, from = "Paid", to = "Accepted" }));
        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.status_changed", new { orderId = order.Id, from = "PendingPayment", to = "Cancelled" }));
        Assert.Empty(sender.Sent);

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.status_changed", new { orderId = order.Id, from = "Accepted", to = "Cancelled" }));
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task AbandonedEventSendsAlertWithWaitedMinutes()
    {
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, NotificationWorld.ChatId);
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        StubSender sender = new();

        await ProcessAsync(sender, Envelope(Guid.NewGuid(), "order.abandoned", new { orderId = order.Id, waitedMinutes = 12 }));

        Assert.Contains("12", Assert.Single(sender.Sent).Html, StringComparison.Ordinal);
        Notification saved = Assert.Single(await NotificationsAsync(order.Id));
        Assert.Equal((NotificationType.AbandonedAlert, 12), (saved.Type, saved.WaitedMinutes));
    }

    [Fact]
    public async Task MalformedEnvelopeIsRejected()
    {
        await Assert.ThrowsAsync<FormatException>(() => ProcessAsync(new StubSender(),
            Envelope(Guid.Empty, "order.paid", new { orderId = Guid.NewGuid() })));
    }
}
