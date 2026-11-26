using Microsoft.Extensions.Options;
using TicketFlow.Infrastructure.Outbox;

namespace TicketFlow.Worker.Jobs;

/// <summary>Deletes old relayed outbox rows and old inbox rows once per <see cref="RetentionOptions.Interval"/>.</summary>
internal sealed class MessageRetentionService(
    IServiceScopeFactory scopeFactory,
    IOptions<RetentionOptions> options,
    ILogger<MessageRetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        using var timer = new PeriodicTimer(settings.Interval);

        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var (outbox, inbox) = await scope.ServiceProvider.GetRequiredService<MessageRetention>().PurgeAsync(settings, stoppingToken);
                if (outbox + inbox > 0)
                {
                    logger.LogInformation("Retention deleted {Outbox} outbox and {Inbox} inbox rows", outbox, inbox);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // try again on the next tick
            catch (Exception ex)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "Message retention run failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
