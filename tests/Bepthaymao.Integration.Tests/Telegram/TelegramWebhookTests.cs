using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Bepthaymao.Infrastructure.Persistence;
using Bepthaymao.Integration.Tests.Infrastructure;
using Bepthaymao.Integration.Tests.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bepthaymao.Integration.Tests.Telegram;

[Collection(SharedInfrastructure.Name)]
public sealed class TelegramWebhookTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private const string _callback = """{"update_id":%ID%,"callback_query":{"id":"cb","from":{"id":111},"message":{"message_id":5,"chat":{"id":-1001,"type":"supergroup"}},"data":"a:AAAAAAAAAAAAAAAAAAAAAQ"}}""";
    private PaymentWorld _world = null!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _world = await PaymentWorld.CreateAsync(infrastructure);
    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    private async Task<HttpResponseMessage> PostAsync(string body, string? secret = PaymentWorld.TelegramSecret)
    {
        using HttpClient client = _world.Factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/webhooks/telegram")
        {
            Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
        };
        if (secret is not null) request.Headers.Add("X-Telegram-Bot-Api-Secret-Token", secret);
        return await client.SendAsync(request, Token);
    }

    private async Task<(int Updates, int Outbox)> CountsAsync()
    {
        using IServiceScope scope = _world.OpenScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.TelegramUpdates.CountAsync(Token), await db.OutboxMessages.CountAsync(m => m.Type == "telegram.update_received", Token));
    }

    [Theory]
    [InlineData("wrong-secret-wrong-secret")]
    [InlineData(null)]
    [InlineData("")]
    public async Task WrongOrMissingSecretReturns401AndWritesNothing(string? secret)
    {
        using HttpResponseMessage response = await PostAsync(_callback.Replace("%ID%", "1"), secret);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal((0, 0), await CountsAsync());
    }

    [Fact]
    public async Task ValidUpdateIsStoredOnceWithOutboxAndDuplicateStillReturns200()
    {
        string body = _callback.Replace("%ID%", "42");

        using HttpResponseMessage first = await PostAsync(body);
        using HttpResponseMessage duplicate = await PostAsync(body);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal((1, 1), await CountsAsync());
        using IServiceScope scope = _world.OpenScope();
        string payload = await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxMessages
            .Where(m => m.Type == "telegram.update_received").Select(m => m.Payload).SingleAsync(Token);
        Assert.Contains("CallbackQuery", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("callback_query", payload, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"update_id":7,"edited_message":{}}""")]
    [InlineData("""{"update_id":"x"}""")]
    public async Task BrokenOrUnsupportedBodyReturns200WithoutStoring(string body)
    {
        using HttpResponseMessage response = await PostAsync(body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((0, 0), await CountsAsync());
    }

    [Fact]
    public async Task OversizedBodyIsRejected()
    {
        using HttpResponseMessage response = await PostAsync(new string('x', 70_000));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal((0, 0), await CountsAsync());
    }
}
