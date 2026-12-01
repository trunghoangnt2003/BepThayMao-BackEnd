using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Infrastructure.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bepthaymao.Infrastructure.Notifications;

public sealed class TelegramOptions
{
    public string Mode { get; set; } = "Fake";
    public string? BotToken { get; set; }
    public string? WebhookSecret { get; set; }
    public string? WebhookUrl { get; set; }
    public string? BotUsername { get; set; }
    public string? AdminBaseUrl { get; set; }
    public string ApiBaseUrl { get; set; } = "https://api.telegram.org";
}

/// <summary>Nút inline: <paramref name="CallbackData"/> hoặc <paramref name="Url"/>, không dùng cả hai.</summary>
public sealed record TelegramButton(string Text, string? CallbackData = null, string? Url = null, TelegramButtonStyle? Style = null);

/// <summary>Màu nút inline (Bot API <c>style</c>); không đặt thì app dùng màu mặc định. App cũ hơn 09/02/2026 bỏ qua màu.</summary>
public enum TelegramButtonStyle
{
    Success,
    Danger
}

public sealed record TelegramKeyboard(IReadOnlyList<IReadOnlyList<TelegramButton>> Rows)
{
    public static TelegramKeyboard Row(params TelegramButton[] buttons) => new([buttons]);
}

public sealed record TelegramSentMessage(long ChatId, string Text, DateTimeOffset SentAt, long MessageId = 0, TelegramKeyboard? Keyboard = null);

public sealed record TelegramEditedMessage(long ChatId, long MessageId, string Text, TelegramKeyboard? Keyboard);

public sealed record TelegramCallbackAnswer(string CallbackQueryId, string? Text, bool ShowAlert);

public sealed class FakeTelegramRecorder
{
    private readonly ConcurrentQueue<TelegramSentMessage> _messages = new();
    private readonly ConcurrentQueue<TelegramEditedMessage> _edits = new();
    private readonly ConcurrentQueue<TelegramCallbackAnswer> _answers = new();
    private readonly ConcurrentDictionary<long, int> _failures = new();
    private long _nextMessageId = 1000;

    public IReadOnlyList<TelegramSentMessage> Messages => [.. _messages];
    public IReadOnlyList<TelegramEditedMessage> Edits => [.. _edits];
    public IReadOnlyList<TelegramCallbackAnswer> Answers => [.. _answers];
    public string? WebhookUrl { get; set; }

    public long Record(long chatId, string text, DateTimeOffset at, TelegramKeyboard? keyboard = null)
    {
        long id = Interlocked.Increment(ref _nextMessageId);
        _messages.Enqueue(new(chatId, text, at, id, keyboard));
        return id;
    }

    public void RecordEdit(long chatId, long messageId, string text, TelegramKeyboard? keyboard) =>
        _edits.Enqueue(new(chatId, messageId, text, keyboard));

    public void RecordAnswer(string callbackQueryId, string? text, bool showAlert) =>
        _answers.Enqueue(new(callbackQueryId, text, showAlert));

    /// <summary>Giả lập Telegram trả lỗi HTTP <paramref name="statusCode"/> mọi lần gửi/sửa tới <paramref name="chatId"/>.</summary>
    public void FailChat(long chatId, int statusCode) => _failures[chatId] = statusCode;

    public void ThrowIfFailing(long chatId)
    {
        if (_failures.TryGetValue(chatId, out int code))
            throw new TelegramPermanentException(code, $"Telegram API lỗi cấu hình ({code}).");
    }

    public void Clear()
    {
        _messages.Clear();
        _edits.Clear();
        _answers.Clear();
        _failures.Clear();
    }
}

public sealed class TelegramPermanentException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class TelegramTransientException(string message, Exception? inner = null)
    : TransientDeliveryException(message, inner);

public interface ITelegramSender
{
    Task SendHtmlAsync(long chatId, string htmlText, CancellationToken cancellationToken);

    /// <summary>Gửi tin kèm inline keyboard; trả <c>message_id</c> để sửa tin sau này.</summary>
    Task<long> SendWithKeyboardAsync(long chatId, string htmlText, TelegramKeyboard? keyboard, CancellationToken cancellationToken);

    /// <summary>Sửa tin; "message is not modified" và "message to edit not found" coi như đã xong.</summary>
    Task EditMessageAsync(long chatId, long messageId, string htmlText, TelegramKeyboard? keyboard, CancellationToken cancellationToken);

    Task AnswerCallbackAsync(string callbackQueryId, string? text, bool showAlert, CancellationToken cancellationToken);

    Task SetWebhookAsync(string url, string secret, CancellationToken cancellationToken);
}

internal sealed partial class FakeTelegramSender(FakeTelegramRecorder recorder, TimeProvider clock, ILogger<FakeTelegramSender> logger) : ITelegramSender
{
    public Task SendHtmlAsync(long chatId, string htmlText, CancellationToken cancellationToken)
    {
        recorder.ThrowIfFailing(chatId);
        recorder.Record(chatId, htmlText, clock.GetUtcNow());
        LogFakeSent(logger, htmlText.Length);
        return Task.CompletedTask;
    }

    public Task<long> SendWithKeyboardAsync(long chatId, string htmlText, TelegramKeyboard? keyboard, CancellationToken cancellationToken)
    {
        recorder.ThrowIfFailing(chatId);
        long id = recorder.Record(chatId, htmlText, clock.GetUtcNow(), keyboard);
        LogFakeSent(logger, htmlText.Length);
        return Task.FromResult(id);
    }

    public Task EditMessageAsync(long chatId, long messageId, string htmlText, TelegramKeyboard? keyboard, CancellationToken cancellationToken)
    {
        recorder.ThrowIfFailing(chatId);
        recorder.RecordEdit(chatId, messageId, htmlText, keyboard);
        return Task.CompletedTask;
    }

    public Task AnswerCallbackAsync(string callbackQueryId, string? text, bool showAlert, CancellationToken cancellationToken)
    {
        recorder.RecordAnswer(callbackQueryId, text, showAlert);
        return Task.CompletedTask;
    }

    public Task SetWebhookAsync(string url, string secret, CancellationToken cancellationToken)
    {
        recorder.WebhookUrl = url;
        return Task.CompletedTask;
    }

    [LoggerMessage(LogLevel.Information, "Telegram Fake sent message ({Length} chars)")]
    private static partial void LogFakeSent(ILogger logger, int length);
}

internal sealed partial class LiveTelegramSender(
    IOptions<TelegramOptions> options,
    ILogger<LiveTelegramSender> logger) : ITelegramSender, IDisposable
{
    private static readonly string[] _allowedUpdates = ["callback_query", "message", "my_chat_member"];
    private static readonly string[] _ignorableEditErrors = ["message is not modified", "message to edit not found", "MESSAGE_ID_INVALID"];

    private readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    public void Dispose() => _httpClient.Dispose();

    public Task SendHtmlAsync(long chatId, string htmlText, CancellationToken cancellationToken) =>
        SendWithKeyboardAsync(chatId, htmlText, null, cancellationToken);

    public async Task<long> SendWithKeyboardAsync(long chatId, string htmlText, TelegramKeyboard? keyboard, CancellationToken cancellationToken)
    {
        using JsonDocument result = await CallAsync("sendMessage", MessagePayload(chatId, null, htmlText, keyboard), cancellationToken);
        return result.RootElement.TryGetProperty("message_id", out JsonElement id) && id.TryGetInt64(out long value) ? value : 0;
    }

    public async Task EditMessageAsync(long chatId, long messageId, string htmlText, TelegramKeyboard? keyboard, CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument _ = await CallAsync("editMessageText", MessagePayload(chatId, messageId, htmlText, keyboard), cancellationToken);
        }
        catch (TelegramPermanentException ex) when (ex.StatusCode == 400 && _ignorableEditErrors.Any(e => ex.Message.Contains(e, StringComparison.OrdinalIgnoreCase)))
        {
            // Tin không đổi hoặc đã bị xóa: coi như xong, không retry.
        }
    }

    public async Task AnswerCallbackAsync(string callbackQueryId, string? text, bool showAlert, CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument _ = await CallAsync("answerCallbackQuery",
                new Dictionary<string, object?> { ["callback_query_id"] = callbackQueryId, ["text"] = text, ["show_alert"] = showAlert }, cancellationToken);
        }
        catch (TelegramPermanentException ex) when (ex.StatusCode == 400)
        {
            // Callback quá hạn trả lời: chỉ bỏ qua.
        }
    }

    public async Task SetWebhookAsync(string url, string secret, CancellationToken cancellationToken)
    {
        using JsonDocument _ = await CallAsync("setWebhook", new Dictionary<string, object?>
        {
            ["url"] = url,
            ["secret_token"] = secret,
            ["allowed_updates"] = _allowedUpdates
        }, cancellationToken);
    }

    internal static Dictionary<string, object?> MessagePayload(long chatId, long? messageId, string html, TelegramKeyboard? keyboard)
    {
        Dictionary<string, object?> payload = new()
        {
            ["chat_id"] = chatId,
            ["text"] = html,
            ["parse_mode"] = "HTML",
            ["disable_web_page_preview"] = true
        };
        if (messageId is long id) payload["message_id"] = id;
        if (keyboard is not null)
        {
            payload["reply_markup"] = new
            {
                inline_keyboard = keyboard.Rows.Select(row => row.Select(ButtonPayload).ToArray()).ToArray()
            };
        }
        return payload;
    }

    private static Dictionary<string, string> ButtonPayload(TelegramButton button)
    {
        Dictionary<string, string> payload = new() { ["text"] = button.Text };
        if (button.Url is not null) payload["url"] = button.Url;
        else payload["callback_data"] = button.CallbackData ?? "";
        if (button.Style is TelegramButtonStyle style)
            payload["style"] = style == TelegramButtonStyle.Success ? "success" : "danger";
        return payload;
    }

    /// <summary>Gọi Bot API; trả <c>result</c> của phản hồi. Không log URL, token hay payload.</summary>
    private async Task<JsonDocument> CallAsync(string method, Dictionary<string, object?> payload, CancellationToken cancellationToken)
    {
        TelegramOptions config = options.Value;
        if (string.IsNullOrWhiteSpace(config.BotToken))
            throw new TelegramPermanentException(401, "Thiếu Telegram BotToken.");

        string endpoint = $"{config.ApiBaseUrl.TrimEnd('/')}/bot{config.BotToken}/{method}";
        try
        {
            using HttpResponseMessage response = await _httpClient.PostAsJsonAsync(endpoint, payload, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                return doc.RootElement.TryGetProperty("result", out JsonElement result)
                    ? JsonDocument.Parse(result.GetRawText())
                    : JsonDocument.Parse("{}");
            }

            int code = (int)response.StatusCode;
            if (code is 400 or 401 or 403 or 404)
            {
                LogPermanentError(logger, method, code);
                string description = ReadDescription(body);
                throw new TelegramPermanentException(code, $"Telegram API lỗi cấu hình ({code}): {description}");
            }
            LogTransientError(logger, method, code);
            throw new TelegramTransientException($"Telegram API tạm lỗi ({code}).");
        }
        catch (TelegramPermanentException) { throw; }
        catch (TelegramTransientException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Không log message gốc của HttpRequestException vì có thể chứa URL/BotToken.
            LogNetworkError(logger, ex.GetType().Name);
            throw new TelegramTransientException("Lỗi mạng khi gọi Telegram API.");
        }
    }

    private static string ReadDescription(string body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            string text = doc.RootElement.TryGetProperty("description", out JsonElement d) ? d.GetString() ?? "" : "";
            return text.Length > 150 ? text[..150] : text;
        }
        catch (JsonException)
        {
            return "";
        }
    }

    [LoggerMessage(LogLevel.Warning, "Telegram API {Method} returned permanent error status {StatusCode}")]
    private static partial void LogPermanentError(ILogger logger, string method, int statusCode);

    [LoggerMessage(LogLevel.Warning, "Telegram API {Method} returned transient error status {StatusCode}")]
    private static partial void LogTransientError(ILogger logger, string method, int statusCode);

    [LoggerMessage(LogLevel.Warning, "Telegram API network error ({ErrorType})")]
    private static partial void LogNetworkError(ILogger logger, string errorType);
}
