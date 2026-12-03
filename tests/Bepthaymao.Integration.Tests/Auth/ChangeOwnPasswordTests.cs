using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Bepthaymao.Integration.Tests.Auth;

[Collection(SharedInfrastructure.Name)]
public sealed class ChangeOwnPasswordTests(InfrastructureFixture infrastructure)
{
    private const string _path = "/api/v1/me/password";
    private const string _newPassword = "mat-khau-tu-doi-12";

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string identifier, string password) =>
        await client.PostAsJsonAsync("/api/v1/auth/login", new { identifier, password }, TestContext.Current.CancellationToken);

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    [Fact]
    public Task OwnerChangesOwnPassword() => ChangesOwnPasswordAndRevokesEverySession(AuthSubject.Owner1);

    [Fact]
    public Task ManagerChangesOwnPassword() => ChangesOwnPasswordAndRevokesEverySession(AuthSubject.ManagerA1);

    private async Task ChangesOwnPasswordAndRevokesEverySession(AuthSubject subject)
    {
        await using AuthWorld world = await AuthWorld.CreateAsync(infrastructure);
        using HttpClient self = await world.ClientForAsync(subject);
        using HttpClient anonymous = world.Factory.CreateClient();
        string name = AuthWorld.IdentifierOf(subject);
        Guid userId = await world.WithDbAsync(db => db.Users.Where(user => user.UserName == name).Select(user => user.Id).SingleAsync(TestContext.Current.CancellationToken));

        using HttpResponseMessage change = await self.PostAsJsonAsync(_path,
            new { currentPassword = AuthWorld.Password, newPassword = _newPassword }, TestContext.Current.CancellationToken);
        Assert.True(change.StatusCode == HttpStatusCode.NoContent, $"Mong 204 nhưng nhận {(int)change.StatusCode}: {await BodyAsync(change)}");

        using HttpResponseMessage staleJwt = await self.GetAsync("/api/v1/me/access", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, staleJwt.StatusCode);
        Assert.All(await world.WithDbAsync(db => db.RefreshTokens.Where(token => token.UserId == userId).ToArrayAsync(TestContext.Current.CancellationToken)),
            token => Assert.NotNull(token.RevokedAt));
        using HttpResponseMessage oldPassword = await LoginAsync(anonymous, name, AuthWorld.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        using HttpResponseMessage newPassword = await LoginAsync(anonymous, name, _newPassword);
        Assert.Equal(HttpStatusCode.OK, newPassword.StatusCode);
        Assert.True(await world.WithDbAsync(db => db.StaffAccessAudits.AnyAsync(audit => audit.TargetId == userId && audit.Action == "account.password-change", TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task WrongCurrentPasswordIsRejectedAndKeepsTheSession()
    {
        await using AuthWorld world = await AuthWorld.CreateAsync(infrastructure);
        using HttpClient self = await world.ClientForAsync(AuthSubject.ManagerA1);

        using HttpResponseMessage wrong = await self.PostAsJsonAsync(_path,
            new { currentPassword = "sai-mat-khau-hien-tai", newPassword = _newPassword }, TestContext.Current.CancellationToken);
        string text = await BodyAsync(wrong);
        Assert.True(wrong.StatusCode == HttpStatusCode.BadRequest, $"Mong 400 nhưng nhận {(int)wrong.StatusCode}: {text}");
        using JsonDocument problem = JsonDocument.Parse(text);
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("currentPassword", out _), "Thiếu khóa lỗi currentPassword.");

        using HttpResponseMessage stillIn = await self.GetAsync("/api/v1/me/access", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, stillIn.StatusCode);
    }

    [Fact]
    public async Task RejectsShortSameOrAnonymous()
    {
        await using AuthWorld world = await AuthWorld.CreateAsync(infrastructure);
        using HttpClient self = await world.ClientForAsync(AuthSubject.ManagerA1);
        using HttpClient anonymous = world.Factory.CreateClient();

        using HttpResponseMessage tooShort = await self.PostAsJsonAsync(_path,
            new { currentPassword = AuthWorld.Password, newPassword = "123456789" }, TestContext.Current.CancellationToken);
        string shortText = await BodyAsync(tooShort);
        Assert.True(tooShort.StatusCode == HttpStatusCode.BadRequest, $"Mong 400 nhưng nhận {(int)tooShort.StatusCode}: {shortText}");
        using JsonDocument problem = JsonDocument.Parse(shortText);
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("newPassword", out _), "Thiếu khóa lỗi newPassword.");

        using HttpResponseMessage same = await self.PostAsJsonAsync(_path,
            new { currentPassword = AuthWorld.Password, newPassword = AuthWorld.Password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);

        using HttpResponseMessage noToken = await anonymous.PostAsJsonAsync(_path,
            new { currentPassword = AuthWorld.Password, newPassword = _newPassword }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
    }
}
