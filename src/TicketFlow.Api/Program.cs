using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Scalar.AspNetCore;
using Serilog;
using TicketFlow.Api;
using TicketFlow.Api.Common;
using TicketFlow.Api.Endpoints;
using TicketFlow.Api.Realtime;
using TicketFlow.Application;
using TicketFlow.Infrastructure;
using TicketFlow.Infrastructure.Telemetry;

Log.Logger = new LoggerConfiguration().WriteTo.Console(formatProvider: System.Globalization.CultureInfo.InvariantCulture).CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.AddServerHeader = false; // don't advertise the server software
        kestrel.Limits.MaxRequestBodySize = 1024 * 1024; // the largest real request (an event layout) is a few KB
    });

    builder.Host.UseSerilog((context, services, logger) => logger
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext(),
        preserveStaticLogger: true); // the static one stays the bootstrap logger: hosts in one process (tests) must not share it

    builder.Services
        .AddApplication()
        .AddInfrastructure(builder.Configuration)
        .AddTicketFlowTelemetry(builder.Configuration, "ticketflow-api")
        .AddApi(builder.Configuration);

    var app = builder.Build();

    app.UseForwardedHeaders();
    app.UseSecurityHeaders();
    app.UseExceptionHandler();
    app.UseStatusCodePages();
    app.UseSerilogRequestLogging(options => options.Logger = app.Services.GetRequiredService<Serilog.ILogger>());
    app.UseClientAborts();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
        app.MapScalarApiReference(); // interactive API docs at /scalar
    }

    app.UseCors(ApiServiceCollectionExtensions.CorsPolicy);
    app.UseAuthentication();
    app.UseAuthorization();
    app.UseRateLimiter();
    app.UseIdempotency();

    app.MapAuthEndpoints();
    app.MapEventEndpoints();
    app.MapReservationEndpoints();
    app.MapCheckInEndpoints();
    app.MapWaitlistEndpoints();
    app.MapPaymentEndpoints();
    app.MapAdminEndpoints();
    app.MapAccountEndpoints();
    app.MapTicketEndpoints();
    app.MapHub<EventsHub>("/hubs/events");

    // Liveness: the process is up. Readiness: dependencies (Postgres, RabbitMQ) are reachable; Redis only degrades it.
    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
    app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains(TicketFlow.Infrastructure.DependencyInjection.ReadyTag) });

    var migrateOnly = args.Contains("--migrate-only"); // used by the Kubernetes db-migrate Job
    if (migrateOnly || app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
    {
        await app.Services.MigrateDatabaseAsync(seed: app.Configuration.GetValue<bool>("Database:Seed"));
        if (migrateOnly)
        {
            Log.Information("Migrations applied, exiting (--migrate-only)");
            return;
        }
    }

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    // Not rethrown: an unhandled exception aborts the process, and as PID 1 of a container .NET then spins forever
    // instead of exiting, so nothing would restart it (and a failed migration would never be reported).
    Log.Fatal(ex, "API terminated unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Exposed for WebApplicationFactory in integration tests.</summary>
public partial class Program;
