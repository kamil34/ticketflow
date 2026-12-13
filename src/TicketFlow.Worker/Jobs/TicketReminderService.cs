using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Tickets;

namespace TicketFlow.Worker.Jobs;

/// <summary>Periodically queues reminders for holders of tickets to events that start within a day.</summary>
internal sealed class TicketReminderService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<TicketReminderService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(configuration.GetValue("Jobs:ReminderInterval", TimeSpan.FromMinutes(5)));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var reminded = await RunAsync(stoppingToken);
                if (reminded > 0)
                {
                    logger.LogInformation("Queued {Count} event reminders", reminded);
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
                logger.LogError(ex, "Event reminder iteration failed");
            }
        }
    }

    private async Task<int> RunAsync(CancellationToken ct)
    {
        IReadOnlyList<HolderToRemind> holders;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            holders = (await scope.ServiceProvider.GetRequiredService<IQueryHandler<GetHoldersToRemindQuery, IReadOnlyList<HolderToRemind>>>()
                .Handle(new GetHoldersToRemindQuery(), ct)).Value;
        }

        var reminded = 0;
        foreach (var holder in holders)
        {
            // Fresh scope (= fresh DbContext) per holder: a conflict on one cannot poison the others.
            await using var scope = scopeFactory.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<ICommandHandler<RemindTicketHolderCommand, bool>>()
                .Handle(new RemindTicketHolderCommand(holder.EventId, holder.UserId), ct);
            if (result is { IsSuccess: true, Value: true })
            {
                reminded++;
            }
        }

        return reminded;
    }
}
