using Bepthaymao.Infrastructure.Notifications;
using Microsoft.Extensions.Options;

namespace Bepthaymao.Worker;

/// <summary>Đăng ký webhook với Telegram lúc khởi động (idempotent). Chế độ Fake hoặc thiếu URL/secret thì bỏ qua.</summary>
internal sealed partial class TelegramWebhookRegistrar(
    IOptions<TelegramOptions> options,
    ITelegramSender sender,
    ILogger<TelegramWebhookRegistrar> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TelegramOptions config = options.Value;
        if (!string.Equals(config.Mode, "Live", StringComparison.OrdinalIgnoreCase)) return;
        if (string.IsNullOrWhiteSpace(config.WebhookUrl) || string.IsNullOrWhiteSpace(config.WebhookSecret))
        {
            LogSkipped(logger);
            return;
        }

        for (int attempt = 1; attempt <= 5 && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                await sender.SetWebhookAsync(config.WebhookUrl, config.WebhookSecret, stoppingToken);
                LogRegistered(logger);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) when (exception is TelegramPermanentException or TelegramTransientException)
            {
                // Không ghi message: có thể chứa mô tả lỗi từ Telegram; chỉ ghi loại lỗi.
                LogFailed(logger, exception.GetType().Name, attempt);
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), stoppingToken);
            }
        }
    }

    [LoggerMessage(LogLevel.Warning, "Telegram webhook not registered: WebhookUrl or WebhookSecret missing")]
    private static partial void LogSkipped(ILogger logger);

    [LoggerMessage(LogLevel.Information, "Telegram webhook registered")]
    private static partial void LogRegistered(ILogger logger);

    [LoggerMessage(LogLevel.Warning, "Telegram setWebhook failed ({FailureType}), attempt {Attempt}")]
    private static partial void LogFailed(ILogger logger, string failureType, int attempt);
}
