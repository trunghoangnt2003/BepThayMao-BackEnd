using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace Bepthaymao.Integration.Tests.Infrastructure;

public sealed class InfrastructureFixture : IAsyncLifetime
{
    public Task<string> CreateDatabaseAsync()
    {
        Npgsql.NpgsqlConnectionStringBuilder builder = new(PostgresConnectionString)
        {
            Database = "test_" + Guid.NewGuid().ToString("N"),
            MaxPoolSize = 5,
        };
        return Task.FromResult(builder.ConnectionString);
    }
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18.6-alpine")
        .WithCommand("-c", "max_connections=500")
        .Build();
    private readonly RedisContainer _redis = new RedisBuilder("redis:8.10.3-alpine").Build();
    private readonly IContainer _rabbit = new ContainerBuilder("rabbitmq:4.4-management-alpine")
        .WithPortBinding(5672, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(5672))
        .Build();
    public const string MinioImage = "cgr.dev/chainguard/minio@sha256:fdbc0d5b977a24ad86a8525f49c6bec64fe869742f92b9009957e67f80729ae4";
    public const string MinioUser = "minio-test";
    public const string MinioPassword = "minio-test-password";
    private readonly IContainer _minio = new ContainerBuilder(MinioImage)
        .WithCommand("server", "/data")
        .WithEnvironment("MINIO_ROOT_USER", MinioUser)
        .WithEnvironment("MINIO_ROOT_PASSWORD", MinioPassword)
        .WithPortBinding(9000, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(9000).ForPath("/minio/health/live")))
        .Build();

    public string PostgresConnectionString => _postgres.GetConnectionString();
    public string RedisConnectionString => _redis.GetConnectionString();
    public string RabbitConnectionString => $"amqp://guest:guest@{_rabbit.Hostname}:{_rabbit.GetMappedPublicPort(5672)}/";
    public string MinioEndpoint => $"http://{_minio.Hostname}:{_minio.GetMappedPublicPort(9000)}";
    public Task StopMinioAsync() => _minio.StopAsync(TestContext.Current.CancellationToken);
    public Task StartMinioAsync() => _minio.StartAsync(TestContext.Current.CancellationToken);

    /// <summary>Cấu hình Media:S3 trỏ vào container MinIO; mỗi test truyền bucket riêng để không đụng nhau.</summary>
    public IReadOnlyDictionary<string, string?> MediaSettings(string prefix) => new Dictionary<string, string?>
    {
        ["Media:S3:ServiceUrl"] = MinioEndpoint,
        ["Media:S3:PublicBaseUrl"] = MinioEndpoint,
        ["Media:S3:AccessKey"] = MinioUser,
        ["Media:S3:SecretKey"] = MinioPassword,
        ["Media:S3:MediaBucket"] = prefix + "-media",
        ["Media:S3:StagingBucket"] = prefix + "-staging",
    };

    public Task StopPostgresAsync() => _postgres.StopAsync(TestContext.Current.CancellationToken);
    public Task StartPostgresAsync() => _postgres.StartAsync(TestContext.Current.CancellationToken);

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync(TestContext.Current.CancellationToken);
        await _redis.StartAsync(TestContext.Current.CancellationToken);
        await _rabbit.StartAsync(TestContext.Current.CancellationToken);
        await _minio.StartAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _minio.DisposeAsync();
        await _rabbit.DisposeAsync();
        await _redis.DisposeAsync();
        await _postgres.DisposeAsync();
    }
}
