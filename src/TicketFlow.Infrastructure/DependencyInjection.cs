using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stripe;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Infrastructure.Auth;
using TicketFlow.Infrastructure.Caching;
using TicketFlow.Infrastructure.Email;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Outbox;
using TicketFlow.Infrastructure.Payments;
using TicketFlow.Infrastructure.Persistence;
using TicketFlow.Infrastructure.Tickets;

namespace TicketFlow.Infrastructure;

public static class DependencyInjection
{
    public const string ReadyTag = "ready";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = PostgresConnectionString.From(configuration).ConnectionString;

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<DomainEventsToOutboxInterceptor>();
        services.AddSingleton<MetricsTransactionInterceptor>();
        services.AddDbContext<TicketFlowDbContext>((sp, options) => options
            .UseNpgsql(connectionString, npgsql => npgsql.ConfigureDataSource(dataSource => dataSource.ConfigureTracing(tracing =>
                // Only trace SQL that is part of a request/message trace - keeps polling loops out of Jaeger.
                tracing.ConfigureCommandFilter(_ => Activity.Current is not null))))
            .AddInterceptors(sp.GetRequiredService<DomainEventsToOutboxInterceptor>(), sp.GetRequiredService<MetricsTransactionInterceptor>())
            // EF logs a failed commit/rollback as an error before throwing, also when the client went away and the
            // request was cancelled (the transaction is rolled back, nothing is lost). Real failures still reach the
            // exception handler of the API or the consumer and are logged there, so this copy is only a warning.
            .ConfigureWarnings(warnings => warnings.Log((RelationalEventId.TransactionError, LogLevel.Warning))));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<TicketFlowDbContext>());
        services.AddScoped<DbSeeder>();
        services.AddSingleton<DatabaseAppUser>();
        services.AddSingleton<PostgresAdvisoryLock>();
        services.AddScoped<Idempotency.IdempotencyStore>();

        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddOptions<LoginThrottleOptions>().Bind(configuration.GetSection(LoginThrottleOptions.SectionName))
            .Validate(o => o.MaxFailures > 0 && o.Window > TimeSpan.Zero && o.Window <= LoginThrottleOptions.MaxWindow,
                "LoginThrottle:MaxFailures and LoginThrottle:Window must be positive, the window at most a day.")
            .ValidateOnStart();
        services.AddScoped<ILoginThrottle, LoginThrottle>();
        services.AddOptions<ReservationOptions>().Bind(configuration.GetSection(ReservationOptions.SectionName));
        services.AddOptions<WaitlistOptions>().Bind(configuration.GetSection(WaitlistOptions.SectionName));
        services.AddOptions<AppOptions>().Bind(configuration.GetSection(AppOptions.SectionName))
            .Validate(o => TimeZoneInfo.TryFindSystemTimeZoneById(o.TimeZone, out _), "App:TimeZone is not a known time zone (e.g. Europe/Warsaw).")
            .ValidateOnStart();
        services.AddOptions<SmtpOptions>().Bind(configuration.GetSection(SmtpOptions.SectionName));
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddPayments(configuration);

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

    private static void AddPayments(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PaymentOptions>().Bind(configuration.GetSection(PaymentOptions.SectionName));
        var provider = configuration.GetSection(PaymentOptions.SectionName).GetValue("Provider", PaymentProvider.Simulated);
        if (provider != PaymentProvider.Stripe)
        {
            services.AddSingleton<IPaymentGateway, DisabledPaymentGateway>();
            services.AddSingleton<IPaymentWebhookParser, DisabledPaymentWebhookParser>();
            return;
        }

        // A missing key must fail the deployment, not the first customer's checkout.
        services.AddOptions<StripeOptions>()
            .Bind(configuration.GetSection(StripeOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IStripeClient>(sp => new StripeClient(sp.GetRequiredService<IOptions<StripeOptions>>().Value.SecretKey));
        services.AddSingleton<IPaymentGateway, StripePaymentGateway>();
        services.AddSingleton<IPaymentWebhookParser, StripeWebhookParser>();
    }

    /// <summary>
    /// Stripe webhooks are received by the API only, so only the API requires the endpoint secret
    /// (the worker needs just the API key to close checkouts).
    /// </summary>
    public static IServiceCollection AddPaymentWebhooks(this IServiceCollection services, IConfiguration configuration)
    {
        if (configuration.GetSection(PaymentOptions.SectionName).GetValue("Provider", PaymentProvider.Simulated) == PaymentProvider.Stripe)
        {
            services.AddOptions<StripeOptions>()
                .Validate(o => !string.IsNullOrWhiteSpace(o.WebhookSecret), "Payments:Stripe:WebhookSecret is required to receive Stripe webhooks.")
                .ValidateOnStart();
        }

        return services;
    }

    /// <summary>Applies pending EF Core migrations and prepares the app's own database account. In production run it as a separate job.</summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider services, bool seed, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();

        // On an empty database EF reads the history table before creating it and logs that failed query as an error,
        // which looks like a broken first start. Creating it first is what MigrateAsync would do anyway.
        await db.GetService<IHistoryRepository>().CreateIfNotExistsAsync(cancellationToken);
        await db.Database.MigrateAsync(cancellationToken);

        if (seed)
        {
            await scope.ServiceProvider.GetRequiredService<DbSeeder>().SeedAsync(cancellationToken);
        }

        await scope.ServiceProvider.GetRequiredService<DatabaseAppUser>().ProvisionAsync(cancellationToken);
    }
}
