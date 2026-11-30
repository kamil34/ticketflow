using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;

namespace TicketFlow.Worker.Jobs;

public sealed class ReconciliationOptions
{
    public const string SectionName = "Reconciliation";

    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Head start for the message-driven path: only work older than this is picked up.</summary>
    public TimeSpan Grace { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// Safety net for money: messages retry only a few times before they are dead-lettered, but a cancelled event must end
/// up fully released and every refund must reach the provider - even after an outage of Stripe, the database or the
/// worker itself. Periodically re-drives what the consumers didn't finish. Idempotent like the consumers it backs up.
/// </summary>
internal sealed class CancellationReconciliationService(
    IServiceScopeFactory scopeFactory,
    EventCancellationProcessor processor,
    IOptions<ReconciliationOptions> options,
    TimeProvider clock,
    ILogger<CancellationReconciliationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // try again on the next tick
            catch (Exception ex)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "Cancellation reconciliation run failed");
            }
        }
    }

    /// <returns>How many events and refunds were picked up (not necessarily finished).</returns>
    internal async Task<(int Events, int Refunds)> RunOnceAsync(CancellationToken cancellationToken)
    {
        UnfinishedCancellations work;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            work = (await scope.ServiceProvider.GetRequiredService<IQueryHandler<GetUnfinishedCancellationsQuery, UnfinishedCancellations>>()
                .Handle(new GetUnfinishedCancellationsQuery(clock.GetUtcNow() - options.Value.Grace), cancellationToken)).Value;
        }

        foreach (var eventId in work.EventIds)
        {
            var progress = await TryAsync(() => processor.ProcessAsync(eventId, cancellationToken), "event", eventId);
            if (progress is not null)
            {
                logger.LogWarning("Reconciliation finished cancelled event {EventId}: {Released} of {Total} reservations released, {Waitlist} waitlist entries closed",
                    eventId, progress.Released, progress.Total, progress.WaitlistClosed);
            }
        }

        foreach (var reservationId in work.UnsentRefundIds)
        {
            await TryAsync(async () =>
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var refunded = await scope.ServiceProvider.GetRequiredService<ICommandHandler<RefundPaymentCommand, bool>>()
                    .Handle(new RefundPaymentCommand(reservationId), cancellationToken);
                if (refunded.IsSuccess && refunded.Value)
                {
                    logger.LogWarning("Reconciliation sent the missing refund of reservation {ReservationId}", reservationId);
                }

                return refunded;
            }, "refund", reservationId);
        }

        return (work.EventIds.Count, work.UnsentRefundIds.Count);
    }

    /// <summary>One failing item (e.g. Stripe still down) must not stop the rest - it's retried on the next tick.</summary>
    private async Task<T?> TryAsync<T>(Func<Task<T>> action, string kind, Guid id) where T : class
    {
        try
        {
            return await action();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Reconciliation of {Kind} {Id} failed, retrying on the next run", kind, id);
            return null;
        }
    }
}
