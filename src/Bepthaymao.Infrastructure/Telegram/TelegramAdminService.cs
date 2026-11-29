using System.Text.Json;
using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Telegram;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Events;
using Bepthaymao.Domain.Telegram;
using Bepthaymao.Infrastructure.Notifications;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bepthaymao.Infrastructure.Telegram;

internal sealed class TelegramAdminService(
    AppDbContext db,
    ICurrentUser currentUser,
    TelegramLinkService links,
    TimeProvider clock,
    IOptions<TelegramOptions> options) : ITelegramAdmin
{
    public const string TestEventType = "telegram.test_requested";

    private Guid OwnerId => currentUser.OwnerId ?? throw new ForbiddenException();
    private Guid UserId => currentUser.UserId ?? throw new ForbiddenException();

    public async Task<IReadOnlyList<TelegramConnectionDto>> ListConnectionsAsync(CancellationToken cancellationToken)
    {
        Guid owner = OwnerId;
        List<Branch> branches = await db.Branches.AsNoTracking().Where(b => b.OwnerId == owner).OrderBy(b => b.Name).ToListAsync(cancellationToken);
        return [.. branches.Select(ToDto)];
    }

    public async Task<IReadOnlyList<DiscoveredChatDto>> ListDiscoveredChatsAsync(CancellationToken cancellationToken)
    {
        _ = OwnerId;
        return await db.TelegramDiscoveredChats.AsNoTracking().OrderByDescending(c => c.UpdatedAt)
            .Select(c => new DiscoveredChatDto(c.ChatId, c.Title, c.DiscoveredAt)).ToListAsync(cancellationToken);
    }

    public async Task<TelegramConnectionDto> LinkBranchAsync(Guid branchId, long chatId, CancellationToken cancellationToken)
    {
        Branch branch = await OwnedBranchAsync(branchId, cancellationToken);
        TelegramDiscoveredChat chat = await db.TelegramDiscoveredChats.SingleOrDefaultAsync(c => c.ChatId == chatId, cancellationToken)
            ?? throw new ValidationException(new Dictionary<string, string[]> { ["chatId"] = ["Group chưa được bot nhận diện. Thêm bot vào group trước."] });
        if (await db.Branches.IgnoreQueryFilters([AppDbContext.BranchScope]).AnyAsync(b => b.TelegramChatId == chatId && b.Id != branchId, cancellationToken))
            throw new ConflictException("chatId", "Group này đã gắn với cơ sở khác.");

        branch.LinkTelegram(chat.ChatId, chat.Title);
        db.TelegramDiscoveredChats.Remove(chat);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(branch);
    }

    public async Task UnlinkBranchAsync(Guid branchId, CancellationToken cancellationToken)
    {
        Branch branch = await OwnedBranchAsync(branchId, cancellationToken);
        branch.UnlinkTelegram();
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RequestTestMessageAsync(Guid branchId, CancellationToken cancellationToken)
    {
        Branch branch = await OwnedBranchAsync(branchId, cancellationToken);
        if (branch.TelegramChatId is null) throw new ConflictException("telegram", "Cơ sở chưa liên kết group Telegram.");
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Type = TestEventType,
            Payload = JsonSerializer.Serialize(new { branchId }, JsonSerializerOptions.Web),
            OccurredAt = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TelegramLinkCodeDto> CreateLinkCodeAsync(CancellationToken cancellationToken)
    {
        (string code, DateTimeOffset expiresAt) = await links.CreateCodeAsync(UserId, cancellationToken);
        string? bot = options.Value.BotUsername?.Trim().TrimStart('@');
        return new(code, expiresAt, string.IsNullOrEmpty(bot) ? null : $"https://t.me/{bot}?start={code}");
    }

    public async Task<TelegramLinkStatusDto> GetMyLinkAsync(CancellationToken cancellationToken)
    {
        Guid userId = UserId;
        TelegramUserLink? link = await db.TelegramUserLinks.AsNoTracking().SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken);
        return link is null ? new(false, null, null) : new(true, link.TelegramUsername, link.LinkedAt);
    }

    public async Task UnlinkMineAsync(CancellationToken cancellationToken)
    {
        Guid userId = UserId;
        await db.TelegramUserLinks.Where(l => l.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.TelegramLinkCodes.Where(c => c.UserId == userId).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TelegramLinkedUserDto>> ListLinkedUsersAsync(CancellationToken cancellationToken)
    {
        Guid owner = OwnerId;
        return await (from link in db.TelegramUserLinks.AsNoTracking()
                      join user in db.Users.AsNoTracking() on link.UserId equals user.Id
                      join branch in db.Branches.AsNoTracking() on user.BranchId equals branch.Id into branches
                      from branch in branches.DefaultIfEmpty()
                      where user.OwnerId == owner || (branch != null && branch.OwnerId == owner)
                      orderby link.LinkedAt descending
                      select new TelegramLinkedUserDto(user.Id, user.UserName ?? "", user.BranchId == null ? "Owner" : "BranchManager",
                          user.BranchId, branch == null ? null : branch.Name, link.TelegramUsername, link.LinkedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task UnlinkUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        Guid owner = OwnerId;
        bool inScope = await (from user in db.Users.AsNoTracking()
                              join branch in db.Branches.AsNoTracking() on user.BranchId equals branch.Id into branches
                              from branch in branches.DefaultIfEmpty()
                              where user.Id == userId && (user.OwnerId == owner || (branch != null && branch.OwnerId == owner))
                              select user.Id).AnyAsync(cancellationToken);
        if (!inScope) throw new NotFoundException();
        await db.TelegramUserLinks.Where(l => l.UserId == userId).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<Branch> OwnedBranchAsync(Guid branchId, CancellationToken cancellationToken)
    {
        Guid owner = OwnerId;
        return await db.Branches.SingleOrDefaultAsync(b => b.Id == branchId && b.OwnerId == owner, cancellationToken) ?? throw new NotFoundException();
    }

    private static TelegramConnectionDto ToDto(Branch b) =>
        new(b.Id, b.Name, b.TelegramChatId, b.TelegramChatTitle, b.TelegramStatus?.ToString(), b.TelegramLastError);
}
