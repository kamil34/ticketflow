using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Infrastructure.Auth;
using TicketFlow.Infrastructure.Caching;
using TicketFlow.Infrastructure.Email;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Outbox;
using TicketFlow.Infrastructure.Persistence;
using TicketFlow.Infrastructure.Tickets;

namespace TicketFlow.Infrastructure;

public static class DependencyInjection
{
    public const string ReadyTag = "ready";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Connection string 'Postgres' is not configured.");

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<DomainEventsToOutboxInterceptor>();
        services.AddDbContext<TicketFlowDbContext>((sp, options) => options
            .UseNpgsql(connectionString, npgsql => npgsql.ConfigureDataSource(dataSource => dataSource.ConfigureTracing(tracing =>
                // Only trace SQL that is part of a request/message trace - keeps polling loops out of Jaeger.
                tracing.ConfigureCommandFilter(_ => Activity.Current is not null))))
            .AddInterceptors(sp.GetRequiredService<DomainEventsToOutboxInterceptor>()));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<TicketFlowDbContext>());
        services.AddScoped<DbSeeder>();

        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddOptions<ReservationOptions>().Bind(configuration.GetSection(ReservationOptions.SectionName));
        services.AddOptions<WaitlistOptions>().Bind(configuration.GetSection(WaitlistOptions.SectionName));
        services.AddOptions<SmtpOptions>().Bind(configuration.GetSection(SmtpOptions.SectionName));
        services.AddSingleton<IEmailSender, SmtpEmailSender>();

        var health = services.AddHealthChecks()
            .AddDbContextCheck<TicketFlowDbContext>("postgres", tags: [ReadyTag]);

        services.AddTicketFlowCaching(configuration, health);

        var rabbitSection = configuration.GetSection(RabbitMqOptions.SectionName);
        services.AddOptions<RabbitMqOptions>().Bind(rabbitSection);
        if (rabbitSection.GetValue("Enabled", defaultValue: true))
        {
            services.AddSingleton<RabbitMqConnection>();
            services.AddSingleton<IMessagePublisher, RabbitMqPublisher>();
            services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxOptions.SectionName));
            services.AddScoped<OutboxProcessor>();
            services.AddSingleton<OutboxSignal>();
            services.AddOptions<RetentionOptions>().Bind(configuration.GetSection(RetentionOptions.SectionName));
            services.AddScoped<MessageRetention>();
            health.AddCheck<RabbitMqHealthCheck>("rabbitmq", HealthStatus.Unhealthy, [ReadyTag]);
        }

        return services;
    }

    /// <summary>
    /// Ticket QR signing. Opt-in (only the API calls it) so the worker does not need - and cannot leak - the key.
    /// The key is validated at startup: a missing secret must fail the deployment, not the first gate scan.
    /// </summary>
    public static IServiceCollection AddTicketTokens(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TicketTokenOptions>()
            .Bind(configuration.GetSection(TicketTokenOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<ITicketTokenService, TicketTokenService>();
        return services;
    }

    /// <summary>Applies pending EF Core migrations. Fine for a demo; in production run migrations as a separate job.</summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider services, bool seed, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();
        await db.Database.MigrateAsync(cancellationToken);

        if (seed)
        {
            await scope.ServiceProvider.GetRequiredService<DbSeeder>().SeedAsync(cancellationToken);
        }
    }
}
