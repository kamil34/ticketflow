using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using TicketFlow.Infrastructure.Persistence;

namespace TicketFlow.Infrastructure.Outbox;

/// <summary>
/// LISTENs on <see cref="Channel"/>. A statement-level trigger on outbox_messages sends NOTIFY, and PostgreSQL
/// delivers it only when the inserting transaction commits, so the relay never wakes up for a row it can't see yet.
/// Notifications are a latency optimisation only: anything missed while the connection is down is picked up by
/// polling, and the relay is woken once after every (re)connect.
/// Needs a session-level connection - it won't work through a PgBouncer in transaction pooling mode.
/// </summary>
public sealed class OutboxNotificationListener(
    IConfiguration configuration,
    OutboxSignal signal,
    IOptions<OutboxOptions> options,
    ILogger<OutboxNotificationListener> logger) : BackgroundService
{
    public const string Channel = "outbox_messages";

    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.ListenForNotifications)
        {
            return;
        }

        // Own connection outside the pool: it stays open for the lifetime of the worker. The keepalive makes a
        // silently dropped connection fail WaitAsync instead of waiting forever.
        var builder = PostgresConnectionString.From(configuration);
        builder.Pooling = false;
        builder.KeepAlive = 30;
        var connectionString = builder.ConnectionString;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(connectionString, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // any connection problem: fall back to polling and reconnect
            catch (Exception ex)
#pragma warning restore CA1031
            {
                logger.LogWarning(ex, "Outbox notifications unavailable, the relay polls until the listener reconnects");
            }

            try
            {
                await Task.Delay(ReconnectDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ListenAsync(string connectionString, CancellationToken stoppingToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(stoppingToken);
        connection.Notification += (_, _) => signal.Notify();

        await using (var listen = new NpgsqlCommand($"LISTEN {Channel}", connection))
        {
            await listen.ExecuteNonQueryAsync(stoppingToken);
        }

        logger.LogInformation("Listening for outbox notifications on channel {Channel}", Channel);
        signal.Notify(); // rows committed while nobody was listening

        while (true)
        {
            await connection.WaitAsync(stoppingToken);
        }
    }
}
