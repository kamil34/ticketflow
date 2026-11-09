using Microsoft.Extensions.Options;
using TicketFlow.Infrastructure.Outbox;

namespace TicketFlow.Worker.Jobs;

/// <summary>Polls the outbox table and relays pending messages to RabbitMQ.</summary>
internal sealed class OutboxRelayService(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    ILogger<OutboxRelayService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        using var timer = new PeriodicTimer(settings.PollingInterval);

        do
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
                while (published == settings.BatchSize); // drain backlog without waiting for the next tick
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // keep the relay alive across transient DB/broker failures
            catch (Exception ex)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "Outbox relay iteration failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
