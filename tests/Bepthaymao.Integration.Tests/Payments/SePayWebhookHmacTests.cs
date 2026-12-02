using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bepthaymao.Api.Security;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bepthaymao.Integration.Tests.Payments;

public sealed partial class SePayWebhookTests
{
    private static readonly JsonSerializerOptions _rawUnicodeOptions = new(JsonSerializerDefaults.Web)
    { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Theory]
    [InlineData("missing-signature")]
    [InlineData("missing-timestamp")]
    [InlineData("invalid-timestamp")]
    [InlineData("overflow-timestamp")]
    [InlineData("max-timestamp")]
    [InlineData("duplicate-signature")]
    [InlineData("duplicate-timestamp")]
    [InlineData("invalid-hex")]
    [InlineData("wrong-prefix")]
    [InlineData("tampered-body")]
    [InlineData("tampered-timestamp")]
    [InlineData("expired")]
    [InlineData("future")]
    [InlineData("apikey-only")]
    public async Task InvalidHmacNeverWritesPayment(string scenario)
    {
        Order order = await PlaceAsync();
        int initialOutboxCount;
        using (IServiceScope initial = _factory.Services.CreateSystemScope())
            initialOutboxCount = await initial.ServiceProvider.GetRequiredService<AppDbContext>().OutboxMessages.CountAsync(Token);
        string raw = JsonSerializer.Serialize(Transfer(order), JsonSerializerOptions.Web);
        using HttpClient client = _factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/webhooks/sepay")
        { Content = new StringContent(raw, Encoding.UTF8, "application/json") };
        FakeTimeProvider signingClock = new(_clock.GetUtcNow().AddSeconds(scenario switch
        { "expired" => -301, "future" => 301, _ => 0 }));
        await SePaySigning.SignAsync(request, _key, signingClock, Token);
        switch (scenario)
        {
            case "missing-signature": request.Headers.Remove("X-SePay-Signature"); break;
            case "missing-timestamp": request.Headers.Remove("X-SePay-Timestamp"); break;
            case "invalid-timestamp": SetHeader("X-SePay-Timestamp", "invalid"); break;
            case "overflow-timestamp": SetHeader("X-SePay-Timestamp", "9223372036854775808"); break;
            case "max-timestamp": SetHeader("X-SePay-Timestamp", "9223372036854775807"); break;
            case "duplicate-signature": request.Headers.Add("X-SePay-Signature", "sha256=" + new string('0', 64)); break;
            case "duplicate-timestamp": request.Headers.Add("X-SePay-Timestamp", "1"); break;
            case "invalid-hex": SetHeader("X-SePay-Signature", "sha256=" + new string('z', 64)); break;
            case "wrong-prefix": SetHeader("X-SePay-Signature", "sha512=" + new string('0', 64)); break;
            case "tampered-body": request.Content.Dispose(); request.Content = new StringContent(raw + " ", Encoding.UTF8, "application/json"); break;
            case "tampered-timestamp": SetHeader("X-SePay-Timestamp", (_clock.GetUtcNow().ToUnixTimeSeconds() - 1).ToString(CultureInfo.InvariantCulture)); break;
            case "apikey-only":
                request.Headers.Remove("X-SePay-Timestamp"); request.Headers.Remove("X-SePay-Signature");
                request.Headers.Authorization = new("Apikey", _key); break;
        }
        using HttpResponseMessage response = await client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using IServiceScope scope = _factory.Services.CreateSystemScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.Payments.ToListAsync(Token));
        Assert.Equal(initialOutboxCount, await db.OutboxMessages.CountAsync(Token));
        Assert.Equal(OrderStatus.PendingPayment, (await db.Orders.SingleAsync(Token)).Status);

        void SetHeader(string name, string value)
        {
            request.Headers.Remove(name);
            request.Headers.Add(name, value);
        }
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(300)]
    public async Task SignedRawUnicodeAndWhitespaceAtClockBoundaryAreAccepted(int offset)
    {
        Order order = await PlaceAsync();
        string raw = "\n " + JsonSerializer.Serialize(Transfer(order) with { Content = order.Code + " chuyển tiền" }, _rawUnicodeOptions) + "\n";
        using HttpClient client = _factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/webhooks/sepay")
        { Content = new StringContent(raw, Encoding.UTF8, "application/json") };
        await SePaySigning.SignAsync(request, _key, new FakeTimeProvider(_clock.GetUtcNow().AddSeconds(offset)), Token);
        using HttpResponseMessage response = await client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using IServiceScope scope = _factory.Services.CreateSystemScope();
        Assert.Equal(OrderStatus.Accepted, (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Orders.SingleAsync(Token)).Status);
    }

    [Fact]
    public async Task IndependentKnownSignatureVectorIsAccepted()
    {
        _clock.SetUtcNow(DateTimeOffset.FromUnixTimeSeconds(4102444800));
        const string raw = "{\"id\":92704,\"gateway\":\"Vietcombank\",\"transactionDate\":\"2023-11-15 05:13:20\",\"accountNumber\":\"123456\",\"content\":\"unmatched\",\"transferType\":\"out\",\"transferAmount\":50000}";
        using HttpClient client = _factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/webhooks/sepay")
        { Content = new StringContent(raw, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-SePay-Timestamp", "4102444800");
        // Vector tính độc lập bằng Python hmac/hashlib, không dùng helper ký của test.
        request.Headers.Add("X-SePay-Signature", "sha256=d785ef8a31973997d634ac674fab2fb61358dcd23630c3c628d4b717eb903ee4");
        using HttpResponseMessage response = await client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("success").GetBoolean());
    }
}
