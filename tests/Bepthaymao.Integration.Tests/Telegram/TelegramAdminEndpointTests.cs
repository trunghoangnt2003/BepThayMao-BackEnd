using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Telegram;
using Bepthaymao.Infrastructure.Persistence;
using Bepthaymao.Integration.Tests.Infrastructure;
using Bepthaymao.Integration.Tests.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bepthaymao.Integration.Tests.Telegram;

[Collection(SharedInfrastructure.Name)]
public sealed class TelegramAdminEndpointTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private const long _chat = -1002000000001;
    private PaymentWorld _world = null!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _world = await PaymentWorld.CreateAsync(infrastructure);
    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    private async Task DiscoverAsync(long chatId, string title = "Bếp A")
    {
        using IServiceScope scope = _world.OpenScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.TelegramDiscoveredChats.Add(new TelegramDiscoveredChat
        {
            ChatId = chatId,
            Title = title,
            BotStatus = "member",
            DiscoveredAt = _world.Clock.GetUtcNow(),
            UpdatedAt = _world.Clock.GetUtcNow()
        });
        await db.SaveChangesAsync(Token);
    }

    private static string BranchPath(Guid id, string suffix = "") => $"/api/v1/owner/branches/{id}/telegram{suffix}";

    [Fact]
    public async Task ManagerCannotUseOwnerTelegramRoutes()
    {
        using HttpClient manager = await _world.LoginAsync("manager-a");

        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/v1/owner/telegram/connections", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync(BranchPath(_world.BranchA), new { chatId = _chat }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/v1/owner/telegram/users", Token)).StatusCode);
    }

    [Fact]
    public async Task OwnerLinksDiscoveredGroupAndItLeavesTheWaitingList()
    {
        await DiscoverAsync(_chat);
        using HttpClient owner = await _world.LoginAsync("owner-a");

        using HttpResponseMessage response = await owner.PutAsJsonAsync(BranchPath(_world.BranchA), new { chatId = _chat }, Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement dto = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal("Connected", dto.GetProperty("status").GetString());
        Assert.Equal("Bếp A", dto.GetProperty("chatTitle").GetString());
        JsonElement waiting = await owner.GetFromJsonAsync<JsonElement>("/api/v1/owner/telegram/discovered-chats", Token);
        Assert.Equal(0, waiting.GetArrayLength());
        JsonElement connections = await owner.GetFromJsonAsync<JsonElement>("/api/v1/owner/telegram/connections", Token);
        Assert.Equal(_chat, connections.EnumerateArray().Single(c => c.GetProperty("branchId").GetGuid() == _world.BranchA).GetProperty("chatId").GetInt64());
    }

    [Fact]
    public async Task LinkRejectsUnknownGroupDuplicateGroupAndForeignBranch()
    {
        await DiscoverAsync(_chat);
        await DiscoverAsync(_chat - 1, "Bếp B");
        using HttpClient owner = await _world.LoginAsync("owner-a");

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(BranchPath(_world.BranchA), new { chatId = -999 }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(BranchPath(_world.BranchA), new { chatId = _chat }, Token)).StatusCode);
        await DiscoverAsync(_chat);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(BranchPath(_world.BranchB), new { chatId = _chat }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync(BranchPath(_world.BranchZ), new { chatId = _chat - 1 }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(BranchPath(_world.BranchA), new { chatId = _chat, extra = 1 }, Token)).StatusCode);
    }

    [Fact]
    public async Task UnlinkClearsConnectionAndTestRequestNeedsALinkedGroup()
    {
        await DiscoverAsync(_chat);
        using HttpClient owner = await _world.LoginAsync("owner-a");
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync(BranchPath(_world.BranchA, "/test"), null, Token)).StatusCode);
        await owner.PutAsJsonAsync(BranchPath(_world.BranchA), new { chatId = _chat }, Token);

        Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsync(BranchPath(_world.BranchA, "/test"), null, Token)).StatusCode);
        using (IServiceScope scope = _world.OpenScope())
            Assert.Single(await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxMessages.Where(m => m.Type == "telegram.test_requested").ToListAsync(Token));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(BranchPath(_world.BranchA), Token)).StatusCode);
        using IServiceScope check = _world.OpenScope();
        Branch branch = await check.ServiceProvider.GetRequiredService<AppDbContext>().Branches.AsNoTracking().SingleAsync(b => b.Id == _world.BranchA, Token);
        Assert.Equal((null, null, null), (branch.TelegramChatId, branch.TelegramStatus, branch.TelegramChatTitle));
    }

    [Fact]
    public async Task LinkCodeIsHashedAtRestNewCodeReplacesOldAndDeepLinkPointsAtBot()
    {
        using HttpClient manager = await _world.LoginAsync("manager-a");

        JsonElement first = await (await manager.PostAsync("/api/v1/me/telegram/link-code", null, Token)).Content.ReadFromJsonAsync<JsonElement>(Token);
        JsonElement second = await (await manager.PostAsync("/api/v1/me/telegram/link-code", null, Token)).Content.ReadFromJsonAsync<JsonElement>(Token);

        string code = second.GetProperty("code").GetString()!;
        Assert.Equal(22, code.Length);
        Assert.NotEqual(first.GetProperty("code").GetString(), code);
        Assert.Equal($"https://t.me/bep_test_bot?start={code}", second.GetProperty("deepLink").GetString());
        using IServiceScope scope = _world.OpenScope();
        List<string> hashes = await scope.ServiceProvider.GetRequiredService<AppDbContext>().TelegramLinkCodes.Select(c => c.CodeHash).ToListAsync(Token);
        Assert.Equal([Bepthaymao.Infrastructure.Telegram.TelegramLinkService.HashCode(code)], hashes);
    }

    [Fact]
    public async Task OwnerSeesAndRemovesManagerLinksButOnlyInOwnScope()
    {
        using (IServiceScope scope = _world.OpenScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Guid managerId = await db.Users.Where(u => u.UserName == "manager-a").Select(u => u.Id).SingleAsync(Token);
            db.TelegramUserLinks.Add(new TelegramUserLink { UserId = managerId, TelegramUserId = 5001, TelegramUsername = "minh", LinkedAt = _world.Clock.GetUtcNow() });
            await db.SaveChangesAsync(Token);
        }
        using HttpClient owner = await _world.LoginAsync("owner-a");
        using HttpClient stranger = await _world.LoginAsync("owner-z");

        JsonElement mine = await owner.GetFromJsonAsync<JsonElement>("/api/v1/owner/telegram/users", Token);
        JsonElement theirs = await stranger.GetFromJsonAsync<JsonElement>("/api/v1/owner/telegram/users", Token);
        Assert.Equal("manager-a", Assert.Single(mine.EnumerateArray()).GetProperty("userName").GetString());
        Assert.Equal(0, theirs.GetArrayLength());

        Guid userId = mine[0].GetProperty("userId").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync($"/api/v1/owner/telegram/users/{userId}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/owner/telegram/users/{userId}", Token)).StatusCode);
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>("/api/v1/owner/telegram/users", Token)).GetArrayLength());
    }

    [Fact]
    public async Task MyLinkStatusReflectsLinkAndCanBeRemoved()
    {
        using HttpClient manager = await _world.LoginAsync("manager-a");
        Assert.False((await manager.GetFromJsonAsync<JsonElement>("/api/v1/me/telegram/link", Token)).GetProperty("linked").GetBoolean());
        using (IServiceScope scope = _world.OpenScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Guid managerId = await db.Users.Where(u => u.UserName == "manager-a").Select(u => u.Id).SingleAsync(Token);
            db.TelegramUserLinks.Add(new TelegramUserLink { UserId = managerId, TelegramUserId = 5002, LinkedAt = _world.Clock.GetUtcNow() });
            await db.SaveChangesAsync(Token);
        }

        Assert.True((await manager.GetFromJsonAsync<JsonElement>("/api/v1/me/telegram/link", Token)).GetProperty("linked").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await manager.DeleteAsync("/api/v1/me/telegram/link", Token)).StatusCode);
        Assert.False((await manager.GetFromJsonAsync<JsonElement>("/api/v1/me/telegram/link", Token)).GetProperty("linked").GetBoolean());
    }

    [Fact]
    public async Task AnonymousCallersAreRejected()
    {
        using HttpClient anonymous = _world.Factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/owner/telegram/connections", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/v1/me/telegram/link-code", null, Token)).StatusCode);
    }
}
