using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Reservations;

namespace TicketFlow.Worker.Jobs;

/// <summary>Periodically expires reservations whose hold time has elapsed and frees their seats.</summary>
internal sealed class ReservationExpiryService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ReservationExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = configuration.GetValue("Jobs:ReservationExpiryInterval", TimeSpan.FromSeconds(15));
        using var timer = new PeriodicTimer(interval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var expired = await ExpireBatchAsync(stoppingToken);
                if (expired > 0)
                {
                    logger.LogInformation("Expired {Count} reservations", expired);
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
                logger.LogError(ex, "Reservation expiry iteration failed");
            }
        }
    }

    private async Task<int> ExpireBatchAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> ids;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var query = scope.ServiceProvider.GetRequiredService<IQueryHandler<GetExpiredReservationIdsQuery, IReadOnlyList<Guid>>>();
            ids = (await query.Handle(new GetExpiredReservationIdsQuery(), ct)).Value;
        }

        var expired = 0;
        foreach (var id in ids)
        {
            // Fresh scope (= fresh DbContext) per reservation: a conflict on one cannot poison the others.
            await using var scope = scopeFactory.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<ExpireReservationCommand, bool>>();
            var result = await handler.Handle(new ExpireReservationCommand(id), ct);

            if (result.IsFailure)
            {
                logger.LogInformation("Reservation {ReservationId} not expired: {Error}", id, result.Error.Code);
            }
            else if (result.Value)
            {
                expired++;
            }
        }

        return expired;
    }
}
