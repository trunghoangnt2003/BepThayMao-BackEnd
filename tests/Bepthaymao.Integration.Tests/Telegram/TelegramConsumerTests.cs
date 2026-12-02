using System.Text.Json;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Events;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Domain.Telegram;
using Bepthaymao.Infrastructure.Identity;
using Bepthaymao.Infrastructure.Notifications;
using Bepthaymao.Infrastructure.Persistence;
using Bepthaymao.Infrastructure.Telegram;
using Bepthaymao.Integration.Tests.Infrastructure;
using Bepthaymao.Integration.Tests.Notifications;
using Bepthaymao.Integration.Tests.Payments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bepthaymao.Integration.Tests.Telegram;

[Collection(SharedInfrastructure.Name)]
public sealed class TelegramConsumerTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private const long _groupA = NotificationWorld.ChatId;
    private const long _managerTelegramId = 1001;
    private const long _ownerTelegramId = 1002;
    private PaymentWorld _world = null!;
    private long _updateId = 100;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _world = await PaymentWorld.CreateAsync(infrastructure);
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, _groupA);
    }

    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    private async Task<Guid> UserIdAsync(string userName)
    {
        using IServiceScope scope = _world.OpenScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(userName))!.Id;
    }

    private async Task LinkAsync(string userName, long telegramUserId)
    {
        Guid userId = await UserIdAsync(userName);
        using IServiceScope scope = _world.OpenScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.TelegramUserLinks.Add(new TelegramUserLink { UserId = userId, TelegramUserId = telegramUserId, LinkedAt = _world.Clock.GetUtcNow() });
        await db.SaveChangesAsync(Token);
    }

    private async Task<Order> PaidOrderAsync()
    {
        Order order = await NotificationWorld.PlacePaidAsync(_world);
        using IServiceScope scope = _world.OpenScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.TelegramMessages.Add(new TelegramMessage { Id = Guid.CreateVersion7(), OrderId = order.Id, ChatId = _groupA, MessageId = 77, SentAt = _world.Clock.GetUtcNow() });
        await db.SaveChangesAsync(Token);
        return order;
    }

    private async Task<Order> PendingOrderAsync()
    {
        Order order = await _world.PlaceAsync();
        using IServiceScope scope = _world.OpenScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.TelegramMessages.Add(new TelegramMessage { Id = Guid.CreateVersion7(), OrderId = order.Id, ChatId = _groupA, MessageId = 77, SentAt = _world.Clock.GetUtcNow() });
        await db.SaveChangesAsync(Token);
        return order;
    }

    private async Task<List<Bepthaymao.Domain.Payments.Payment>> PaymentsAsync(Order order)
    {
        using IServiceScope scope = _world.OpenScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Payments.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.OrderId == order.Id).ToListAsync(Token);
    }

    private async Task SendAsync(TelegramInbound inbound)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventId = Guid.NewGuid(),
            type = "telegram.update_received",
            occurredAt = DateTimeOffset.UtcNow,
            version = 1,
            data = inbound
        }, TelegramJson.Options);
        using IServiceScope scope = _world.OpenScope();
        await scope.ServiceProvider.GetRequiredService<TelegramUpdateConsumer>().ProcessAsync(body, 0, Token);
    }

    private TelegramInbound Click(Order order, TelegramOrderAction action, long fromId = _managerTelegramId, long chatId = _groupA, int? reason = null,
        string? username = null) =>
        new(++_updateId, TelegramInboundKind.CallbackQuery, chatId, FromId: fromId, FromUsername: username, MessageId: 77, CallbackQueryId: "cb" + _updateId,
            CallbackData: TelegramCallbackData.Encode(action, order.Id, reason));

    private FakeTelegramRecorder Recorder()
    {
        using IServiceScope scope = _world.OpenScope();
        return scope.ServiceProvider.GetRequiredService<FakeTelegramRecorder>();
    }

    private string LastAnswer() => Recorder().Answers[^1].Text ?? "";

    private async Task<Order> ReloadAsync(Order order)
    {
        using IServiceScope scope = _world.OpenScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id, Token);
    }

    private async Task<List<OrderStatusChange>> AuditAsync(Order order)
    {
        using IServiceScope scope = _world.OpenScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().OrderStatusChanges.AsNoTracking()
            .Where(c => c.OrderId == order.Id).ToListAsync(Token);
    }

    [Fact]
    public async Task LinkedManagerAcceptsOrderAndAuditRecordsTelegramSource()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        Order order = await PaidOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.Accept));

        Assert.Equal(OrderStatus.Accepted, (await ReloadAsync(order)).Status);
        OrderStatusChange audit = Assert.Single(await AuditAsync(order));
        Assert.Equal(StatusChangeSource.Telegram, audit.Source);
        Assert.Equal(await UserIdAsync("manager-a"), audit.ActorUserId);
        Assert.Equal("Đã nhận đơn.", LastAnswer());
        TelegramEditedMessage edit = Assert.Single(Recorder().Edits, e => e.ChatId == _groupA);
        Assert.Null(edit.Keyboard);
    }

    [Fact]
    public async Task OwnerOfBranchCanAcceptAndCancelWithReason()
    {
        await LinkAsync("owner-a", _ownerTelegramId);
        Order order = await PaidOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.Cancel, _ownerTelegramId, reason: 0));

        Order saved = await ReloadAsync(order);
        Assert.Equal(OrderStatus.Cancelled, saved.Status);
        Assert.Equal(CancelReasonCode.OutOfStock, saved.CancelReasonCode);
        OrderStatusChange audit = Assert.Single(await AuditAsync(order));
        Assert.Equal((StatusChangeSource.Telegram, CancelReasonCode.OutOfStock), (audit.Source, audit.ReasonCode));
        Assert.Equal("Đã hủy đơn.", LastAnswer());
    }

    [Fact]
    public async Task ManagerCompleteButtonConfirmsPaymentManuallyAndRemovesButtons()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        Order order = await PendingOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.ConfirmPayment, username: "bep_quanly"));

        Assert.Equal(OrderStatus.Accepted, (await ReloadAsync(order)).Status);
        Bepthaymao.Domain.Payments.Payment payment = Assert.Single(await PaymentsAsync(order));
        Assert.Equal(("MANUAL", (Guid?)await UserIdAsync("manager-a")), (payment.Method, payment.ConfirmedByUserId));
        Assert.Equal((StatusChangeSource.Telegram, "BranchManager", "bep_quanly"),
            (payment.ConfirmedVia, payment.ConfirmedByRole, payment.ConfirmedTelegramUsername));
        Assert.Null(payment.Note);
        Assert.Equal("Đã xác nhận khách đã thanh toán.", LastAnswer());
        Assert.Null(Assert.Single(Recorder().Edits, e => e.ChatId == _groupA).Keyboard);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("bad<script>name")]
    public async Task TelegramUsernameIsStoredOnlyWhenItHasTelegramShape(string? username)
    {
        await LinkAsync("owner-a", _ownerTelegramId);
        Order order = await PendingOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.ConfirmPayment, _ownerTelegramId, username: username));

        Bepthaymao.Domain.Payments.Payment payment = Assert.Single(await PaymentsAsync(order));
        Assert.Equal((StatusChangeSource.Telegram, "Owner"), (payment.ConfirmedVia, payment.ConfirmedByRole));
        Assert.Null(payment.ConfirmedTelegramUsername);
    }

    [Fact]
    public async Task CompleteButtonOnAlreadyPaidOrderIsConflictAndRecordsNoPayment()
    {
        await LinkAsync("owner-a", _ownerTelegramId);
        Order order = await PaidOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.ConfirmPayment, _ownerTelegramId));

        Assert.Empty(await PaymentsAsync(order));
        Assert.Contains("trạng thái: Đã thanh toán", LastAnswer(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManagerOfAnotherBranchCannotConfirmPayment()
    {
        await LinkAsync("manager-b", _managerTelegramId);
        Order order = await PendingOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.ConfirmPayment));

        Assert.Equal(OrderStatus.PendingPayment, (await ReloadAsync(order)).Status);
        Assert.Empty(await PaymentsAsync(order));
        Assert.Equal("Bạn không có quyền với đơn này.", LastAnswer());
    }

    [Fact]
    public async Task PendingOrderCanBeCancelledFromTelegramWithReason()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        Order order = await PendingOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.CancelMenu));
        Assert.Contains(Assert.Single(Recorder().Edits).Keyboard!.Rows, row => row.Any(b => TelegramCallbackData.Decode(b.CallbackData) is { Action: TelegramOrderAction.Cancel, ReasonCode: (int)CancelReasonCode.OutOfStock }));
        await SendAsync(Click(order, TelegramOrderAction.Cancel, reason: 0));

        Assert.Equal(OrderStatus.Cancelled, (await ReloadAsync(order)).Status);
        Assert.Equal("Đã hủy đơn.", LastAnswer());
    }

    [Fact]
    public async Task UnlinkedTelegramUserIsToldToLinkAndOrderIsUntouched()
    {
        Order order = await PaidOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.Accept, fromId: 999));

        Assert.Equal(OrderStatus.Paid, (await ReloadAsync(order)).Status);
        Assert.Contains("Liên kết Telegram", LastAnswer(), StringComparison.Ordinal);
        Assert.True(Recorder().Answers[^1].ShowAlert);
        Assert.Empty(await AuditAsync(order));
    }

    [Fact]
    public async Task ManagerOfAnotherBranchGetsGenericNoPermission()
    {
        await LinkAsync("manager-b", _managerTelegramId);
        Order order = await PaidOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.Accept));

        Assert.Equal(OrderStatus.Paid, (await ReloadAsync(order)).Status);
        Assert.Equal("Bạn không có quyền với đơn này.", LastAnswer());
    }

    [Fact]
    public async Task ButtonFromOldGroupIsRejectedAfterRelink()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        Order order = await PaidOrderAsync();
        await NotificationWorld.SetChatIdAsync(_world, _world.BranchA, -1009999999999);

        await SendAsync(Click(order, TelegramOrderAction.Accept, chatId: _groupA));

        Assert.Equal(OrderStatus.Paid, (await ReloadAsync(order)).Status);
        Assert.Equal("Nút này không còn hiệu lực.", LastAnswer());
    }

    [Fact]
    public async Task SecondAcceptSeesAlreadyProcessedMessage()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        await LinkAsync("owner-a", _ownerTelegramId);
        Order order = await PaidOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.Accept));
        await SendAsync(Click(order, TelegramOrderAction.Accept, _ownerTelegramId));

        Assert.Single(await AuditAsync(order));
        Assert.Contains("Đơn đã được xử lý (trạng thái: Đã nhận)", LastAnswer(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AcceptOnCancelledOrderIsConflictAndRefreshesMessage()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        Order order = await PaidOrderAsync();
        await SendAsync(Click(order, TelegramOrderAction.Cancel, reason: 1));

        await SendAsync(Click(order, TelegramOrderAction.Accept));

        Assert.Equal(OrderStatus.Cancelled, (await ReloadAsync(order)).Status);
        Assert.Contains("trạng thái: Đã hủy", LastAnswer(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LockedAccountCannotActEvenIfStillLinked()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        using (IServiceScope scope = _world.OpenScope())
        {
            UserManager<AppUser> users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            AppUser user = (await users.FindByNameAsync("manager-a"))!;
            await users.SetLockoutEnabledAsync(user, true);
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddDays(1));
        }
        Order order = await PaidOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.Accept));

        Assert.Equal(OrderStatus.Paid, (await ReloadAsync(order)).Status);
        Assert.Equal("Tài khoản không còn hoạt động.", LastAnswer());
    }

    [Fact]
    public async Task EleventhCallbackInWindowIsRateLimited()
    {
        Order order = await PaidOrderAsync();

        for (int i = 0; i < TelegramCallbackRateLimiter.Limit + 1; i++)
            await SendAsync(Click(order, TelegramOrderAction.Accept, fromId: 4242));

        Assert.Equal("Thao tác quá nhanh. Thử lại sau vài giây.", LastAnswer());
    }

    [Fact]
    public async Task CancelMenuShowsReasonKeyboardOnlyToAuthorizedUser()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        Order order = await PaidOrderAsync();

        await SendAsync(Click(order, TelegramOrderAction.CancelMenu, fromId: 555));
        Assert.Empty(Recorder().Edits);

        await SendAsync(Click(order, TelegramOrderAction.CancelMenu));
        TelegramEditedMessage edit = Assert.Single(Recorder().Edits);
        Assert.Contains(edit.Keyboard!.Rows, row => row.Any(b => TelegramCallbackData.Decode(b.CallbackData) is { Action: TelegramOrderAction.Cancel, ReasonCode: (int)CancelReasonCode.OutOfStock }));
        Assert.Equal(OrderStatus.Paid, (await ReloadAsync(order)).Status);
    }

    [Fact]
    public async Task ValidLinkCodeLinksOnceAndReuseIsRejected()
    {
        Guid managerId = await UserIdAsync("manager-a");
        string code;
        using (IServiceScope scope = _world.OpenScope())
            (code, _) = await scope.ServiceProvider.GetRequiredService<TelegramLinkService>().CreateCodeAsync(managerId, Token);

        await SendAsync(LinkAttempt(code, 3001));
        Assert.Contains("Đã liên kết", Recorder().Messages[^1].Text, StringComparison.Ordinal);
        await SendAsync(LinkAttempt(code, 3002));
        Assert.Contains("Mã không hợp lệ", Recorder().Messages[^1].Text, StringComparison.Ordinal);

        using IServiceScope check = _world.OpenScope();
        TelegramUserLink link = await check.ServiceProvider.GetRequiredService<AppDbContext>().TelegramUserLinks.AsNoTracking().SingleAsync(Token);
        Assert.Equal((managerId, 3001L), (link.UserId, link.TelegramUserId));
        string stored = await check.ServiceProvider.GetRequiredService<AppDbContext>().TelegramLinkCodes.Select(c => c.CodeHash).SingleAsync(Token);
        Assert.NotEqual(code, stored);
    }

    [Fact]
    public async Task ExpiredAndWrongCodesAreRejected()
    {
        Guid managerId = await UserIdAsync("manager-a");
        string code;
        using (IServiceScope scope = _world.OpenScope())
            (code, _) = await scope.ServiceProvider.GetRequiredService<TelegramLinkService>().CreateCodeAsync(managerId, Token);

        await SendAsync(LinkAttempt("AAAAAAAAAAAAAAAAAAAAAA", 3001));
        _world.Clock.Advance(TelegramLinkService.CodeLifetime + TimeSpan.FromSeconds(1));
        await SendAsync(LinkAttempt(code, 3001));

        Assert.All(Recorder().Messages, m => Assert.Contains("Mã không hợp lệ", m.Text, StringComparison.Ordinal));
        using IServiceScope check = _world.OpenScope();
        Assert.Empty(await check.ServiceProvider.GetRequiredService<AppDbContext>().TelegramUserLinks.ToListAsync(Token));
    }

    [Fact]
    public async Task TelegramAccountAlreadyLinkedToAnotherUserIsRefused()
    {
        await LinkAsync("owner-a", 3001);
        Guid managerId = await UserIdAsync("manager-a");
        string code;
        using (IServiceScope scope = _world.OpenScope())
            (code, _) = await scope.ServiceProvider.GetRequiredService<TelegramLinkService>().CreateCodeAsync(managerId, Token);

        await SendAsync(LinkAttempt(code, 3001));

        Assert.Contains("đã liên kết với tài khoản khác", Recorder().Messages[^1].Text, StringComparison.Ordinal);
        using IServiceScope check = _world.OpenScope();
        Assert.Equal(await UserIdAsync("owner-a"),
            (await check.ServiceProvider.GetRequiredService<AppDbContext>().TelegramUserLinks.AsNoTracking().SingleAsync(Token)).UserId);
    }

    private TelegramInbound LinkAttempt(string candidate, long telegramId) =>
        new(++_updateId, TelegramInboundKind.LinkAttempt, telegramId, FromId: telegramId, LinkCandidate: candidate);

    private TelegramInbound Membership(long chatId, string status, string title = "Bếp mới") =>
        new(++_updateId, TelegramInboundKind.BotMembership, chatId, title, BotStatus: status);

    [Fact]
    public async Task BotAddedToUnlinkedGroupIsDiscoveredThenForgottenWhenRemoved()
    {
        await SendAsync(Membership(-2001, "member"));
        using (IServiceScope scope = _world.OpenScope())
        {
            TelegramDiscoveredChat chat = await scope.ServiceProvider.GetRequiredService<AppDbContext>().TelegramDiscoveredChats.AsNoTracking().SingleAsync(Token);
            Assert.Equal((-2001L, "Bếp mới"), (chat.ChatId, chat.Title));
        }

        await SendAsync(Membership(-2001, "kicked"));

        using IServiceScope check = _world.OpenScope();
        Assert.Empty(await check.ServiceProvider.GetRequiredService<AppDbContext>().TelegramDiscoveredChats.ToListAsync(Token));
    }

    [Fact]
    public async Task BotRemovedFromLinkedGroupMarksBranchErrorAndAlertsOwner()
    {
        await SendAsync(Membership(_groupA, "kicked"));

        using IServiceScope scope = _world.OpenScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Branch branch = await db.Branches.AsNoTracking().SingleAsync(b => b.Id == _world.BranchA, Token);
        Assert.Equal(TelegramConnectionStatus.Error, branch.TelegramStatus);
        Assert.Equal(_groupA, branch.TelegramChatId);
        Assert.False(string.IsNullOrWhiteSpace(branch.TelegramLastError));
        Assert.Single(await db.Notifications.Where(n => n.Type == NotificationType.TelegramMisconfigured).ToListAsync(Token));

        await SendAsync(Membership(_groupA, "administrator"));
        Branch recovered = await db.Branches.AsNoTracking().SingleAsync(b => b.Id == _world.BranchA, Token);
        Assert.Equal(TelegramConnectionStatus.Connected, recovered.TelegramStatus);
        Assert.Null(recovered.TelegramLastError);
    }

    [Fact]
    public async Task GroupUpgradedToSupergroupMovesBranchToNewChatId()
    {
        await SendAsync(new(++_updateId, TelegramInboundKind.GroupMigrated, _groupA, MigrateToChatId: -1007777777777));

        using IServiceScope scope = _world.OpenScope();
        Branch branch = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Branches.AsNoTracking().SingleAsync(b => b.Id == _world.BranchA, Token);
        Assert.Equal(-1007777777777, branch.TelegramChatId);
    }

    private async Task SendTestRequestAsync()
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventId = Guid.NewGuid(),
            type = "telegram.test_requested",
            occurredAt = DateTimeOffset.UtcNow,
            version = 1,
            data = new { branchId = _world.BranchA }
        }, TelegramJson.Options);
        using IServiceScope scope = _world.OpenScope();
        await scope.ServiceProvider.GetRequiredService<TelegramUpdateConsumer>().ProcessAsync(body, 0, Token);
    }

    [Fact]
    public async Task TestRequestSendsMessageAndRecoversConnectionStatus()
    {
        using (IServiceScope scope = _world.OpenScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Branch branch = await db.Branches.SingleAsync(b => b.Id == _world.BranchA, Token);
            branch.MarkTelegramError("Bot bị hạn chế quyền trong group.");
            await db.SaveChangesAsync(Token);
        }

        await SendTestRequestAsync();

        Assert.Equal(_groupA, Recorder().Messages[^1].ChatId);
        using IServiceScope check = _world.OpenScope();
        Branch saved = await check.ServiceProvider.GetRequiredService<AppDbContext>().Branches.AsNoTracking().SingleAsync(b => b.Id == _world.BranchA, Token);
        Assert.Equal((TelegramConnectionStatus.Connected, (string?)null), (saved.TelegramStatus, saved.TelegramLastError));
    }

    [Fact]
    public async Task TestRequestFailureMarksBranchErrorWithoutThrowing()
    {
        Recorder().FailChat(_groupA, 403);

        await SendTestRequestAsync();

        using IServiceScope scope = _world.OpenScope();
        Branch saved = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Branches.AsNoTracking().SingleAsync(b => b.Id == _world.BranchA, Token);
        Assert.Equal(TelegramConnectionStatus.Error, saved.TelegramStatus);
        Assert.Contains("403", saved.TelegramLastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CleanupRemovesOnlyUpdatesOlderThanSevenDays()
    {
        using (IServiceScope scope = _world.OpenScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            DateTimeOffset now = _world.Clock.GetUtcNow();
            db.TelegramUpdates.AddRange(
                new TelegramUpdate { UpdateId = 1, Type = "CallbackQuery", ReceivedAt = now.AddDays(-8) },
                new TelegramUpdate { UpdateId = 2, Type = "CallbackQuery", ReceivedAt = now.AddDays(-6) });
            await db.SaveChangesAsync(Token);
        }

        using (IServiceScope scope = _world.OpenScope())
            await scope.ServiceProvider.GetRequiredService<TelegramUpdateConsumer>().CleanupOldUpdatesAsync(Token);

        using IServiceScope check = _world.OpenScope();
        Assert.Equal([2L], await check.ServiceProvider.GetRequiredService<AppDbContext>().TelegramUpdates.Select(u => u.UpdateId).ToListAsync(Token));
    }

    [Fact]
    public async Task DuplicateEventIsProcessedOnce()
    {
        await LinkAsync("manager-a", _managerTelegramId);
        Order order = await PaidOrderAsync();
        Guid eventId = Guid.NewGuid();
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventId,
            type = "telegram.update_received",
            occurredAt = DateTimeOffset.UtcNow,
            version = 1,
            data = Click(order, TelegramOrderAction.Accept)
        }, TelegramJson.Options);

        for (int i = 0; i < 2; i++)
        {
            using IServiceScope scope = _world.OpenScope();
            await scope.ServiceProvider.GetRequiredService<TelegramUpdateConsumer>().ProcessAsync(body, 0, Token);
        }

        Assert.Single(await AuditAsync(order));
        Assert.Single(Recorder().Answers);
    }
}
