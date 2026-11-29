using System.Text.Json;
using Bepthaymao.Application.Telegram;
using Bepthaymao.Domain.Events;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Bepthaymao.Infrastructure.Telegram;

internal sealed class TelegramWebhookIngest(AppDbContext db, TimeProvider clock) : ITelegramWebhookIngest
{
    public const string EventType = "telegram.update_received";

    public async Task<bool> ReceiveAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        TelegramInbound? inbound;
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            inbound = TelegramUpdateParser.Parse(document.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
        if (inbound is null) return false;

        DateTimeOffset now = clock.GetUtcNow();
        string type = inbound.Kind.ToString();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(cancellationToken);
        int inserted = await db.Database.ExecuteSqlAsync(
            $"INSERT INTO telegram_updates (update_id, type, received_at) VALUES ({inbound.UpdateId}, {type}, {now}) ON CONFLICT (update_id) DO NOTHING",
            cancellationToken);
        if (inserted == 0)
        {
            await tx.RollbackAsync(cancellationToken);
            return false;
        }
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Type = EventType,
            Payload = JsonSerializer.Serialize(inbound, TelegramJson.Options),
            OccurredAt = now
        });
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }
}
