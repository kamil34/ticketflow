using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Application.Payments;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Application.Reservations;

/// <summary>
/// Simulated payment (Payments:Provider = Simulated): confirming stands in for a successful payment. With a real
/// provider the reservation is confirmed by the provider's webhook instead, so this command is refused.
/// </summary>
public sealed record ConfirmReservationCommand(Guid ReservationId);

public sealed record CancelReservationCommand(Guid ReservationId);

internal sealed class ConfirmReservationCommandHandler(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider clock,
    IOptions<PaymentOptions> paymentOptions,
    ILogger<ConfirmReservationCommandHandler> logger) : ICommandHandler<ConfirmReservationCommand, ReservationDto>
{
    public async Task<Result<ReservationDto>> Handle(ConfirmReservationCommand command, CancellationToken cancellationToken)
    {
        if (paymentOptions.Value.Provider != PaymentProvider.Simulated)
        {
            return PaymentErrors.CheckoutRequired; // otherwise anyone could skip paying
        }

        var loaded = await ReservationLoader.LoadOwnedAsync(db, currentUser, command.ReservationId, cancellationToken);
        if (loaded is null)
        {
            return ReservationErrors.NotFound;
        }

        var (reservation, seats, @event, fromWaitlist) = loaded.Value;
        var now = clock.GetUtcNow();

        if (@event.IsCancelled)
        {
            return EventErrors.Cancelled; // the worker cancels this reservation shortly
        }

        if (reservation.IsHoldExpired(now))
        {
            // The expiry job has not picked it up yet - expire eagerly so the seats are freed right away.
            // Best effort: if this fails (e.g. the job got there first) the user still gets "expired".
            var expire = reservation.Expire(seats, now);
            var expireSaved = expire.IsSuccess ? await ReservationLoader.TrySaveAsync(db, cancellationToken) : expire;
            if (expireSaved.IsFailure)
            {
                logger.LogInformation("Eager expiry of {ReservationId} skipped: {Error}", reservation.Id, expireSaved.Error.Code);
            }

            return ReservationErrors.Expired;
        }

        var result = reservation.Confirm(seats, now);
        if (result.IsFailure)
        {
            return result.Error;
        }

        var saved = await ReservationLoader.TrySaveAsync(db, cancellationToken);
        return saved.IsSuccess ? reservation.ToDto(@event.Title, @event.StartsAt, fromWaitlist) : saved.Error;
    }
}

internal sealed class CancelReservationCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<CancelReservationCommand, ReservationDto>
{
    public async Task<Result<ReservationDto>> Handle(CancelReservationCommand command, CancellationToken cancellationToken)
    {
        var loaded = await ReservationLoader.LoadOwnedAsync(db, currentUser, command.ReservationId, cancellationToken);
        if (loaded is null)
        {
            return ReservationErrors.NotFound;
        }

        var (reservation, seats, @event, fromWaitlist) = loaded.Value;
        var result = reservation.Cancel(seats, clock.GetUtcNow());
        if (result.IsFailure)
        {
            return result.Error;
        }

        var saved = await ReservationLoader.TrySaveAsync(db, cancellationToken);
        return saved.IsSuccess ? reservation.ToDto(@event.Title, @event.StartsAt, fromWaitlist) : saved.Error;
    }
}

internal static class ReservationLoader
{
    public static async Task<(Reservation Reservation, List<Seat> Seats, Event Event, bool FromWaitlist)?> LoadOwnedAsync(
        IAppDbContext db, ICurrentUser currentUser, Guid reservationId, CancellationToken cancellationToken)
    {
        // Returning NotFound (not Forbidden) for someone else's reservation avoids leaking that it exists.
        var reservation = await db.Reservations.SingleOrDefaultAsync(
            r => r.Id == reservationId && r.UserId == currentUser.UserId, cancellationToken);
        if (reservation is null)
        {
            return null;
        }

        var seatIds = reservation.SeatIds;
        var seats = await db.Seats.Where(s => seatIds.Contains(s.Id)).ToListAsync(cancellationToken);
        var @event = await db.Events.SingleAsync(e => e.Id == reservation.EventId, cancellationToken);
        var fromWaitlist = await db.WaitlistEntries.AnyAsync(w => w.OfferedReservationId == reservationId, cancellationToken);
        return (reservation, seats, @event, fromWaitlist);
    }

    public static async Task<Result> TrySaveAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return ReservationErrors.ConcurrentUpdate;
        }
    }
}
