using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Bepthaymao.Infrastructure.Telegram;

public static class TelegramJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerOptions.Web) { Converters = { new JsonStringEnumConverter() } };
}

public enum TelegramInboundKind
{
    CallbackQuery,
    LinkAttempt,
    BotMembership,
    GroupMigrated
}

/// <summary>
/// Phần tối thiểu của update Telegram cần xử lý. Đây là nội dung duy nhất đi vào outbox: không giữ payload thô.
/// <see cref="LinkCandidate"/> chỉ có khi tin nhắn riêng, và chỉ là chuỗi mã đã cắt ngắn.
/// </summary>
public sealed record TelegramInbound(
    long UpdateId,
    TelegramInboundKind Kind,
    long ChatId,
    string? ChatTitle = null,
    long FromId = 0,
    string? FromUsername = null,
    long MessageId = 0,
    string? CallbackQueryId = null,
    string? CallbackData = null,
    string? LinkCandidate = null,
    string? BotStatus = null,
    long? MigrateToChatId = null);

public static partial class TelegramUpdateParser
{

    [GeneratedRegex(@"^/start(?:@\w+)?\s+(?<code>\S+)$", RegexOptions.CultureInvariant)]
    private static partial Regex StartCommand();

    [GeneratedRegex("^[A-Za-z0-9_-]{22}$")]
    private static partial Regex CodeShape();

    /// <summary>Trả null khi update không thuộc loại hỗ trợ hoặc thiếu trường bắt buộc (webhook vẫn trả 200).</summary>
    public static TelegramInbound? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !TryLong(root, "update_id", out long updateId)) return null;

        if (root.TryGetProperty("callback_query", out JsonElement callback) && callback.ValueKind == JsonValueKind.Object)
            return ParseCallback(updateId, callback);
        if (root.TryGetProperty("my_chat_member", out JsonElement member) && member.ValueKind == JsonValueKind.Object)
            return ParseMembership(updateId, member);
        if (root.TryGetProperty("message", out JsonElement message) && message.ValueKind == JsonValueKind.Object)
            return ParseMessage(updateId, message);
        return null;
    }

    private static TelegramInbound? ParseCallback(long updateId, JsonElement callback)
    {
        if (!callback.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.String) return null;
        if (!callback.TryGetProperty("from", out JsonElement from) || !TryLong(from, "id", out long fromId)) return null;
        if (!callback.TryGetProperty("message", out JsonElement message) || message.ValueKind != JsonValueKind.Object) return null;
        if (!TryLong(message, "message_id", out long messageId)) return null;
        if (!message.TryGetProperty("chat", out JsonElement chat) || !TryLong(chat, "id", out long chatId)) return null;
        string? data = callback.TryGetProperty("data", out JsonElement dataEl) && dataEl.ValueKind == JsonValueKind.String ? dataEl.GetString() : null;
        return new(updateId, TelegramInboundKind.CallbackQuery, chatId, null, fromId, Username(from), messageId, idEl.GetString(), Cut(data, 64));
    }

    private static TelegramInbound? ParseMembership(long updateId, JsonElement member)
    {
        if (!member.TryGetProperty("chat", out JsonElement chat) || !TryLong(chat, "id", out long chatId)) return null;
        string? type = chat.TryGetProperty("type", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        if (type is not ("group" or "supergroup")) return null;
        if (!member.TryGetProperty("new_chat_member", out JsonElement created) || created.ValueKind != JsonValueKind.Object) return null;
        string? status = created.TryGetProperty("status", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        if (status is null) return null;
        return new(updateId, TelegramInboundKind.BotMembership, chatId, Cut(Title(chat), 255), BotStatus: Cut(status, 32));
    }

    private static TelegramInbound? ParseMessage(long updateId, JsonElement message)
    {
        if (!message.TryGetProperty("chat", out JsonElement chat) || !TryLong(chat, "id", out long chatId)) return null;
        string? type = chat.TryGetProperty("type", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

        if (message.TryGetProperty("migrate_to_chat_id", out JsonElement migrate) && migrate.ValueKind == JsonValueKind.Number && migrate.TryGetInt64(out long newChatId))
            return new(updateId, TelegramInboundKind.GroupMigrated, chatId, MigrateToChatId: newChatId);

        if (type != "private") return null;
        if (!message.TryGetProperty("from", out JsonElement from) || !TryLong(from, "id", out long fromId)) return null;
        if (!message.TryGetProperty("text", out JsonElement text) || text.ValueKind != JsonValueKind.String) return null;
        string raw = (text.GetString() ?? "").Trim();
        if (raw.Length == 0) return null;
        Match start = StartCommand().Match(raw);
        string candidate = start.Success ? start.Groups["code"].Value : raw;
        long messageId = TryLong(message, "message_id", out long mid) ? mid : 0;
        return new(updateId, TelegramInboundKind.LinkAttempt, chatId, null, fromId, Username(from), messageId, LinkCandidate: CodeShape().IsMatch(candidate) ? candidate : "");
    }

    private static string? Title(JsonElement chat) =>
        chat.TryGetProperty("title", out JsonElement title) && title.ValueKind == JsonValueKind.String ? title.GetString() : null;

    private static string? Username(JsonElement user) =>
        user.TryGetProperty("username", out JsonElement name) && name.ValueKind == JsonValueKind.String ? Cut(name.GetString(), 64) : null;

    private static string? Cut(string? value, int max) => value is null ? null : value.Length > max ? value[..max] : value;

    private static bool TryLong(JsonElement element, string name, out long value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement property)
            && property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out value);
    }
}
