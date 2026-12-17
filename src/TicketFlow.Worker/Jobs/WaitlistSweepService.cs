using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Waitlist;

namespace TicketFlow.Worker.Jobs;

/// <summary>
/// Safety net for the waitlist: offers seats that stayed Available while people were waiting, which happens when
/// someone joins at the exact moment an offer run reads the queue. The message-driven path does the real work;
/// this only catches what it missed. Concurrent runs (another replica, a consumer) are safe: offers use xmin.
/// </summary>
internal sealed class WaitlistSweepService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<WaitlistSweepService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(configuration.GetValue("Jobs:WaitlistSweepInterval", TimeSpan.FromMinutes(1)));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var offers = await RunAsync(stoppingToken);
                if (offers > 0)
                {
                    logger.LogInformation("Waitlist sweep made {Count} missed offers", offers);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031
            catch (Exception ex)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "Waitlist sweep iteration failed");
            }
        }
    }

    private async Task<int> RunAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> events;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            events = (await scope.ServiceProvider.GetRequiredService<IQueryHandler<GetEventsWithMissedOffersQuery, IReadOnlyList<Guid>>>()
                .Handle(new GetEventsWithMissedOffersQuery(), ct)).Value;
        }

        var made = 0;
        foreach (var eventId in events)
        {
            // Fresh scope (= fresh DbContext) per event: a failure on one cannot poison the others.
            await using var scope = scopeFactory.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<ICommandHandler<MakeWaitlistOffersCommand, int>>()
                .Handle(new MakeWaitlistOffersCommand(eventId), ct);
            if (result.IsSuccess)
            {
                made += result.Value;
            }
        }

        return made;
    }
}
