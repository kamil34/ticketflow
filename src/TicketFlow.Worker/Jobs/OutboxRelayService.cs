using Microsoft.Extensions.Options;
using TicketFlow.Infrastructure.Outbox;

namespace TicketFlow.Worker.Jobs;

/// <summary>
/// Relays pending outbox messages to RabbitMQ. Woken by PostgreSQL NOTIFY as soon as a new row is committed
/// (<see cref="OutboxNotificationListener"/>); the polling interval is only the fallback.
/// </summary>
internal sealed class OutboxRelayService(
    IServiceScopeFactory scopeFactory,
    OutboxSignal signal,
    IOptions<OutboxOptions> options,
    ILogger<OutboxRelayService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        try
        {
            while (true)
            {
                await RelayPendingAsync(settings, stoppingToken);

                // A notification that arrives while we relay is kept by the signal, so the next wait returns at once.
                await signal.WaitAsync(settings.PollingInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }

    private async Task RelayPendingAsync(OutboxOptions settings, CancellationToken stoppingToken)
    {
        try
        {
            int published;
            do
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
                published = await processor.ProcessBatchAsync(settings, stoppingToken);
                if (published > 0)
                {
                    logger.LogDebug("Relayed {Count} outbox messages", published);
                }
            }
            while (published == settings.BatchSize); // drain the backlog before waiting again
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // keep the relay alive across transient DB/broker failures
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Outbox relay iteration failed");
        }
    }
}
