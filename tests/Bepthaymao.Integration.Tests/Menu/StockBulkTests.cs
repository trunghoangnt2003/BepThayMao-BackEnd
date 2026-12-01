using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Infrastructure.Menu;
using Bepthaymao.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bepthaymao.Integration.Tests.Menu;

/// <summary>Còn món hàng loạt: theo nhóm, theo cơ sở; hẹn tự bật lại; bật tay hủy hẹn; worker bật khi tới giờ.</summary>
[Collection(SharedInfrastructure.Name)]
public sealed class StockBulkTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private AuthWorld _world = null!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _world = await AuthWorld.CreateAsync(infrastructure);
    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    [Fact]
    public async Task OwnerTurnsOffACategoryUntilNextOpeningAndManualEnableClearsTheSchedule()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        (Guid man, Guid ngot) = await CategoriesAsync(owner);
        Guid xeo = await DishAsync(owner, "Xôi xéo", man);
        Guid ga = await DishAsync(owner, "Xôi gà", man);
        Guid xoai = await DishAsync(owner, "Xôi xoài", ngot);

        JsonElement result = await PostAsync(owner, $"/api/v1/owner/branches/{_world.BranchA1}/dishes/availability",
            new { isAvailable = false, categoryId = man, reenable = "NextOpening" });
        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        DateTimeOffset reenableAt = result.GetProperty("reenableAt").GetDateTimeOffset();
        Assert.True(reenableAt > DateTimeOffset.UtcNow && reenableAt - DateTimeOffset.UtcNow <= TimeSpan.FromDays(1));

        JsonElement[] stock = await StockAsync(owner, _world.BranchA1);
        Assert.False(Find(stock, xeo).GetProperty("isAvailable").GetBoolean());
        Assert.Equal(reenableAt, Find(stock, ga).GetProperty("reenableAt").GetDateTimeOffset());
        Assert.True(Find(stock, xoai).GetProperty("isAvailable").GetBoolean());
        Assert.True(Find(await StockAsync(owner, _world.BranchA2), xeo).GetProperty("isAvailable").GetBoolean());

        using HttpResponseMessage single = await owner.PutAsJsonAsync($"/api/v1/owner/branches/{_world.BranchA1}/dishes/{xeo}/availability",
            new { isAvailable = true }, Token);
        Assert.Equal(HttpStatusCode.OK, single.StatusCode);
        Assert.Equal(JsonValueKind.Null, Find(await StockAsync(owner, _world.BranchA1), xeo).GetProperty("reenableAt").ValueKind);
    }

    [Fact]
    public async Task WholeBranchOffWithTimeIsReenabledByTheSweeperWhenDue()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        (Guid man, _) = await CategoriesAsync(owner);
        Guid xeo = await DishAsync(owner, "Xôi xéo", man);
        DateTimeOffset at = DateTimeOffset.UtcNow.AddHours(2);
        JsonElement result = await PostAsync(owner, $"/api/v1/owner/branches/{_world.BranchA1}/dishes/availability",
            new { isAvailable = false, reenable = "At", reenableAt = at });
        Assert.True(result.GetProperty("changed").GetInt32() >= 1);

        StockReenableSweeper sweeper = new(_world.Factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<StockReenableSweeper>.Instance);
        Assert.Equal(0, await sweeper.SweepOnceAsync(Token));
        Assert.False(Find(await StockAsync(owner, _world.BranchA1), xeo).GetProperty("isAvailable").GetBoolean());

        await _world.WithDbAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE branch_dishes SET reenable_at = {DateTimeOffset.UtcNow.AddMinutes(-1)} WHERE branch_id = {_world.BranchA1}", Token));
        Assert.True(await sweeper.SweepOnceAsync(Token) >= 1);
        JsonElement enabled = Find(await StockAsync(owner, _world.BranchA1), xeo);
        Assert.True(enabled.GetProperty("isAvailable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, enabled.GetProperty("reenableAt").ValueKind);
        Assert.Equal(0, await sweeper.SweepOnceAsync(Token));
    }

    [Fact]
    public async Task InvalidScheduleOrForeignDishIsRejectedAndManagerOnlyTouchesOwnBranch()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        (Guid man, _) = await CategoriesAsync(owner);
        Guid xeo = await DishAsync(owner, "Xôi xéo", man);
        string path = $"/api/v1/owner/branches/{_world.BranchA1}/dishes/availability";
        using HttpResponseMessage past = await owner.PostAsJsonAsync(path,
            new { isAvailable = false, reenable = "At", reenableAt = DateTimeOffset.UtcNow.AddMinutes(-5) }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        using HttpResponseMessage foreign = await owner.PostAsJsonAsync(path, new { isAvailable = false, dishIds = new[] { Guid.NewGuid() } }, Token);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        HttpClient manager = await _world.ClientForAsync(AuthSubject.ManagerA1);
        JsonElement result = await PostAsync(manager, "/api/v1/manager/dishes/availability", new { isAvailable = false, dishIds = new[] { xeo } });
        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.False(Find(await StockAsync(owner, _world.BranchA1), xeo).GetProperty("isAvailable").GetBoolean());
        Assert.True(Find(await StockAsync(owner, _world.BranchA2), xeo).GetProperty("isAvailable").GetBoolean());
    }

    [Fact]
    public async Task AnonymousManagerAndAnotherOwnerCannotBulkUpdateAnOwnersBranch()
    {
        string path = $"/api/v1/owner/branches/{_world.BranchA1}/dishes/availability";
        foreach ((AuthSubject subject, HttpStatusCode expected) in new[]
        {
            (AuthSubject.Anonymous, HttpStatusCode.Unauthorized),
            (AuthSubject.ManagerA1, HttpStatusCode.Forbidden),
            (AuthSubject.Owner2, HttpStatusCode.NotFound),
        })
        {
            HttpClient client = await _world.ClientForAsync(subject);
            using HttpResponseMessage response = await client.PostAsJsonAsync(path, new { isAvailable = false }, Token);
            Assert.Equal(expected, response.StatusCode);
        }
    }

    private static async Task<(Guid Man, Guid Ngot)> CategoriesAsync(HttpClient owner)
    {
        using JsonDocument json = JsonDocument.Parse(await owner.GetStringAsync("/api/v1/owner/menu/categories", Token));
        Guid Id(string name) => json.RootElement.EnumerateArray().First(c => c.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();
        return (Id("Xôi mặn"), Id("Xôi ngọt"));
    }

    private static async Task<Guid> DishAsync(HttpClient owner, string name, Guid categoryId)
    {
        JsonElement dish = await PostAsync(owner, "/api/v1/owner/dishes",
            new { name, price = 30000, category = "XoiMan", categoryId, isFeatured = false, sortOrder = 0 }, HttpStatusCode.Created);
        return dish.GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> PostAsync(HttpClient client, string path, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(path, body, Token);
        string text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        using JsonDocument json = JsonDocument.Parse(text);
        return json.RootElement.Clone();
    }

    private static async Task<JsonElement[]> StockAsync(HttpClient owner, Guid branchId)
    {
        using JsonDocument json = JsonDocument.Parse(await owner.GetStringAsync($"/api/v1/owner/branches/{branchId}/dishes", Token));
        return [.. json.RootElement.EnumerateArray().Select(e => e.Clone())];
    }

    private static JsonElement Find(JsonElement[] stock, Guid dishId) => stock.First(d => d.GetProperty("dishId").GetGuid() == dishId);
}
