using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace TicketFlow.Infrastructure.Caching;

internal static class CachingExtensions
{
    /// <summary>
    /// HybridCache = in-process L1 (always) + Redis L2 (only when ConnectionStrings:Redis is set).
    /// Without Redis (tests, IDE runs) every replica simply caches in memory.
    /// </summary>
    public static IServiceCollection AddTicketFlowCaching(this IServiceCollection services, IConfiguration configuration, IHealthChecksBuilder health)
    {
        services.AddHybridCache(options =>
        {
            options.MaximumPayloadBytes = 1024 * 1024;
            options.DefaultEntryOptions = new() { Expiration = TimeSpan.FromMinutes(1), LocalCacheExpiration = TimeSpan.FromMinutes(1) };
        });

        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(redisConnectionString))
        {
            return services;
        }

        // One multiplexer shared by the cache and the health check. AbortOnConnectFail=false: the API starts and
        // keeps reconnecting while Redis is down. FailFast backlog: while disconnected, cache calls fail immediately
        // (HybridCache then falls back to the database) instead of queueing up and stalling requests.
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(redisConnectionString);
            options.AbortOnConnectFail = false;
            options.BacklogPolicy = BacklogPolicy.FailFast;
            return ConnectionMultiplexer.Connect(options);
        });

        services.AddStackExchangeRedisCache(options => options.InstanceName = "ticketflow:");
        services.AddOptions<RedisCacheOptions>().Configure<IServiceProvider>((options, sp) =>
            options.ConnectionMultiplexerFactory = () => Task.FromResult(sp.GetRequiredService<IConnectionMultiplexer>()));

        // Degraded, not Unhealthy: the API is fully functional without its cache (just slower). Failing readiness
        // would take every replica out of the load balancer and turn a cache outage into a full outage.
        health.AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, [DependencyInjection.ReadyTag]);

        return services;
    }
}

internal sealed class RedisHealthCheck(IConnectionMultiplexer redis) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var latency = await redis.GetDatabase().PingAsync().WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
            return HealthCheckResult.Healthy($"PING {latency.TotalMilliseconds:F1} ms");
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "Redis unreachable", ex);
        }
    }
}
