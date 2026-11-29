using Bepthaymao.Infrastructure.Messaging;
using Bepthaymao.Infrastructure.Telegram;
using RabbitMQ.Client;

namespace Bepthaymao.Worker;

internal sealed partial class TelegramInWorker(
    IServiceScopeFactory scopes,
    RabbitBroker broker,
    ILogger<TelegramInWorker> logger) : BackgroundService
{
    private DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using IChannel channel = await broker.CreateConfirmChannelAsync(stoppingToken);
                for (int i = 0; i < 20 && !stoppingToken.IsCancellationRequested; i++)
                {
                    using IServiceScope scope = scopes.CreateScope();
                    TelegramUpdateConsumer consumer = scope.ServiceProvider.GetRequiredService<TelegramUpdateConsumer>();
                    if (!await consumer.ConsumeOneAsync(channel, stoppingToken)) break;
                }
                if (DateTimeOffset.UtcNow - _lastCleanup > TimeSpan.FromHours(1))
                {
                    using IServiceScope cleanup = scopes.CreateScope();
                    await cleanup.ServiceProvider.GetRequiredService<TelegramUpdateConsumer>().CleanupOldUpdatesAsync(stoppingToken);
                    _lastCleanup = DateTimeOffset.UtcNow;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                // Không ghi exception broker/DB: có thể chứa URI credential hoặc BotToken.
                LogTelegramInBatchFailure(logger, exception.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }

    [LoggerMessage(LogLevel.Error, "Telegram inbound batch failed ({FailureType}); pending messages will be retried")]
    private static partial void LogTelegramInBatchFailure(ILogger logger, string failureType);
}
