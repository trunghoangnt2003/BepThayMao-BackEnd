using Bepthaymao.Infrastructure.Menu;

namespace Bepthaymao.Worker;

internal sealed class StockReenableWorker(StockReenableSweeper sweeper) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => sweeper.RunAsync(stoppingToken);
}
