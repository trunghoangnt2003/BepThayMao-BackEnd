using Bepthaymao.Infrastructure.Printing;

namespace Bepthaymao.Worker;

internal sealed class ReceiptJobPurgeWorker(ReceiptJobPurgeSweeper sweeper) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => sweeper.RunAsync(stoppingToken);
}
