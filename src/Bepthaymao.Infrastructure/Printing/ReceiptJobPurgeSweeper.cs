using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bepthaymao.Infrastructure.Printing;

/// <summary>
/// Xóa nội dung phiếu (tên, số điện thoại, địa chỉ khách) của lệnh in quá hạn mà không có xác nhận đã in, ví dụ khi
/// cầu nối tắt. Lệnh đã xác nhận được xóa nội dung ngay lúc xác nhận; ở đây chỉ dọn phần bị bỏ dở.
/// </summary>
public sealed partial class ReceiptJobPurgeSweeper(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ReceiptJobPurgeSweeper> logger)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    /// <summary>Bằng cửa sổ claim của cầu nối: quá mốc này lệnh không còn được in.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(12);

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
            DateTimeOffset cutoff = clock.GetUtcNow() - Retention;
            int purged = await db.ReceiptPrintJobs.IgnoreQueryFilters([AppDbContext.BranchScope])
                .Where(job => job.CreatedAt < cutoff && job.Content.Length > 0)
                .ExecuteUpdateAsync(update => update.SetProperty(job => job.Content, Array.Empty<byte>()), cancellationToken);
            if (purged > 0) LogPurged(logger, purged);
            return purged;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return 0; }
        catch (Exception exception)
        {
            LogPurgeFailed(logger, exception);
            return 0;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Đã xóa nội dung {Count} lệnh in quá hạn.")]
    private static partial void LogPurged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dọn lệnh in quá hạn thất bại.")]
    private static partial void LogPurgeFailed(ILogger logger, Exception exception);
}
