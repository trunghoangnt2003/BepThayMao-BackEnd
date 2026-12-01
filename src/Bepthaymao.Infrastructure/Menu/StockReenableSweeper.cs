using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bepthaymao.Infrastructure.Menu;

/// <summary>Bật lại món đã tới giờ hẹn (<c>reenable_at</c>) ở mọi cơ sở; chạy mỗi phút trong worker.</summary>
public sealed partial class StockReenableSweeper(IServiceScopeFactory scopes, TimeProvider clock, ILogger<StockReenableSweeper> logger)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await SweepOnceAsync(stoppingToken);
            try { await Task.Delay(Interval, clock, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<int> SweepOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using IServiceScope scope = scopes.CreateScope();
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            DateTimeOffset now = clock.GetUtcNow();
            // SQL thô: không qua filter BranchScope (worker không có danh tính cơ sở).
            int reenabled = await db.Database.ExecuteSqlAsync($"""
                UPDATE branch_dishes SET is_available = true, reenable_at = NULL, updated_at = {now}
                WHERE is_available = false AND reenable_at IS NOT NULL AND reenable_at <= {now}
                """, cancellationToken);
            if (reenabled > 0) LogReenabled(logger, reenabled);
            return reenabled;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return 0; }
        catch (Exception exception)
        {
            LogSweepFailed(logger, exception);
            return 0;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Bật lại {Count} món tới giờ hẹn.")]
    private static partial void LogReenabled(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Vòng bật lại món theo giờ hẹn thất bại.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
