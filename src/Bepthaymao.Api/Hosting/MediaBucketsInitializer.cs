using Bepthaymao.Infrastructure.Media;

namespace Bepthaymao.Api.Hosting;

/// <summary>Khởi tạo bucket, policy và vòng đời MinIO khi api chạy (ADR-0022); bỏ qua khi chưa cấu hình Media:S3.</summary>
internal sealed partial class MediaBucketsInitializer(IMediaBootstrap bootstrap, ILogger<MediaBucketsInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!bootstrap.IsConfigured) return;
        await bootstrap.EnsureBucketsAsync(cancellationToken);
        LogReady(logger);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Media buckets ready")]
    private static partial void LogReady(ILogger logger);
}
