using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Infrastructure.Persistence;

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
    PostgresAdvisoryLock locks,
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

    /// <returns>How many events and refunds were picked up (not necessarily finished); (0, 0) when another replica runs.</returns>
    internal async Task<(int Events, int Refunds)> RunOnceAsync(CancellationToken cancellationToken)
    {
        // Several worker replicas: only one reconciles at a time (the work is idempotent, this just avoids
        // duplicate Stripe calls and conflicting updates).
        await using var lease = await locks.TryAcquireAsync(nameof(CancellationReconciliationService), cancellationToken);
        if (lease is null)
        {
            return (0, 0);
        }

        UnfinishedCancellations work;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var now = clock.GetUtcNow();
            work = (await scope.ServiceProvider.GetRequiredService<IQueryHandler<GetUnfinishedCancellationsQuery, UnfinishedCancellations>>()
                .Handle(new GetUnfinishedCancellationsQuery(now - options.Value.Grace, now), cancellationToken)).Value;
        }

        foreach (var eventId in work.EventIds)
        {
            var progress = await TryAsync(() => processor.ProcessAsync(eventId, cancellationToken), "event", eventId, cancellationToken);
            if (progress is { Total: > 0 })
            {
                logger.LogWarning("Reconciliation finished cancelled event {EventId}: {Released} of {Total} reservations released, {Waitlist} waitlist entries closed",
                    eventId, progress.Released, progress.Total, progress.WaitlistClosed);
            }
        }

        foreach (var reservationId in work.UnsentRefundIds)
        {
            var sent = await TryAsync(async () =>
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var refunded = await scope.ServiceProvider.GetRequiredService<ICommandHandler<RefundPaymentCommand, bool>>()
                    .Handle(new RefundPaymentCommand(reservationId), cancellationToken);
                return refunded.IsSuccess
                    ? new RefundOutcome(refunded.Value)
                    : throw new InvalidOperationException($"Refund failed: {refunded.Error!.Code}");
            }, "refund", reservationId, cancellationToken);

            if (sent is null)
            {
                await BackOffRefundAsync(reservationId, cancellationToken);
            }
            else if (sent.Sent)
            {
                logger.LogWarning("Reconciliation sent the missing refund of reservation {ReservationId}", reservationId);
            }
        }

        return (work.EventIds.Count, work.UnsentRefundIds.Count);
    }

    private async Task BackOffRefundAsync(Guid reservationId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var exhausted = await scope.ServiceProvider.GetRequiredService<ICommandHandler<RecordFailedRefundCommand, bool>>()
            .Handle(new RecordFailedRefundCommand(reservationId), cancellationToken);
        if (exhausted is { IsSuccess: true, Value: true })
        {
            logger.LogCritical("Refund of reservation {ReservationId} failed {Attempts} times - giving up, it needs a manual refund in the Stripe dashboard",
                reservationId, Reservation.MaxRefundAttempts);
        }
    }

    /// <summary>
    /// One failing item (e.g. Stripe still down) must not stop the rest - it's retried later. Returns null on failure.
    /// Only our own shutdown cancels the run: a Stripe HTTP timeout also surfaces as TaskCanceledException.
    /// </summary>
    private async Task<T?> TryAsync<T>(Func<Task<T>> action, string kind, Guid id, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await action();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Reconciliation of {Kind} {Id} failed, retrying on a later run", kind, id);
            return null;
        }
    }

    private sealed record RefundOutcome(bool Sent);
}
