using System.Security.Cryptography;
using System.Text;
using Bepthaymao.Application.Telegram;
using Microsoft.AspNetCore.Mvc;

namespace Bepthaymao.Api.Endpoints.Telegram;

public static class TelegramWebhookEndpoints
{
    public const int MaxBodyBytes = 65536;
    public const string SecretHeader = "X-Telegram-Bot-Api-Secret-Token";

    public static RouteGroupBuilder MapTelegramWebhookEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/webhooks/telegram", async (HttpContext context, [FromServices] IConfiguration config,
            [FromServices] ITelegramWebhookIngest ingest, CancellationToken token) =>
        {
            string expected = config["Telegram:WebhookSecret"] ?? "";
            string supplied = context.Request.Headers[SecretHeader].ToString();
            byte[] suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
            byte[] expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
            // Secret sai hoặc thiếu: 401 và không ghi gì. Secret quá ngắn coi như chưa cấu hình.
            if (expected.Length < 16 || !CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash))
                return Results.Unauthorized();
            if (context.Request.ContentLength > MaxBodyBytes) return Results.StatusCode(413);
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = MaxBodyBytes;

            using MemoryStream buffer = new();
            byte[] chunk = new byte[4096];
            int read;
            while ((read = await context.Request.Body.ReadAsync(chunk, token)) != 0)
            {
                if (buffer.Length + read > MaxBodyBytes) return Results.StatusCode(413);
                buffer.Write(chunk, 0, read);
            }
            // Body hỏng, loại update không hỗ trợ hoặc trùng update_id: vẫn 200 để Telegram không gửi lại.
            await ingest.ReceiveAsync(buffer.ToArray(), token);
            return Results.Ok();
        }).AllowAnonymous().WithName("receiveTelegramWebhook").WithTags("Webhooks").WithSummary("Nhận update từ Telegram")
            .WithDescription("Xác thực header X-Telegram-Bot-Api-Secret-Token, ghi update bền vững rồi trả 200; Worker xử lý bất đồng bộ.")
            .Produces(200).Produces(401).Produces(413);
        return v1;
    }
}
