using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using RabbitMQ.Client;

namespace Bepthaymao.Api.Health;

internal static class HealthSetup
{
    public static IServiceCollection AddApiHealthChecks(this IServiceCollection services, IConfiguration configuration)
    {
        var checks = services.AddHealthChecks();
        var postgres = configuration.GetConnectionString("Default");
        var redis = configuration.GetConnectionString("Redis");
        var rabbit = configuration.GetConnectionString("RabbitMq");
        checks.AddCheck("configuration", () =>
            string.IsNullOrWhiteSpace(postgres) || string.IsNullOrWhiteSpace(redis) || string.IsNullOrWhiteSpace(rabbit)
                ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy("Required infrastructure configuration is missing.")
                : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(), tags: ["ready"]);
        if (!string.IsNullOrWhiteSpace(postgres)) checks.AddNpgSql(postgres, name: "postgres", tags: ["ready"]);
        if (!string.IsNullOrWhiteSpace(redis)) checks.AddRedis(redis, name: "redis", tags: ["ready"]);
        if (!string.IsNullOrWhiteSpace(rabbit))
            checks.AddRabbitMQ(async _ => await new ConnectionFactory { Uri = new Uri(rabbit) }.CreateConnectionAsync(), name: "rabbitmq", tags: ["ready"]);
        var minio = configuration["Media:S3:ServiceUrl"];
        if (!string.IsNullOrWhiteSpace(minio))
            checks.AddAsyncCheck("minio", async token =>
            {
                using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(3) };
                using HttpResponseMessage live = await http.GetAsync(new Uri(new Uri(minio), "/minio/health/live"), token);
                return live.IsSuccessStatusCode
                    ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy()
                    : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy("MinIO is not live.");
            }, tags: ["ready"]);
        return services;
    }

    public static IEndpointRouteBuilder MapApiHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false })
            .ExcludeFromDescription().AllowAnonymous();
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready"),
        }).ExcludeFromDescription().AllowAnonymous();
        return endpoints;
    }
}
