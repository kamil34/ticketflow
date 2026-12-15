using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Application.Reservations;

public sealed record CreateReservationCommand(Guid EventId, IReadOnlyList<Guid> SeatIds);

public sealed class CreateReservationCommandValidator : AbstractValidator<CreateReservationCommand>
{
    public CreateReservationCommandValidator()
    {
        RuleFor(x => x.EventId).NotEmpty();
        RuleFor(x => x.SeatIds).Cascade(CascadeMode.Stop).NotEmpty().Must(ids => ids.Count <= Reservation.MaxSeats)
            .WithMessage($"You can reserve at most {Reservation.MaxSeats} seats at once.");
    }
}

internal sealed class CreateReservationCommandHandler(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider clock,
    IOptions<ReservationOptions> options) : ICommandHandler<CreateReservationCommand, ReservationDto>
{
    internal static readonly Error PendingExists = Error.Conflict(
        "Reservation.PendingExists", "You already have a pending reservation for this event. Confirm or cancel it first.");

    public async Task<Result<ReservationDto>> Handle(CreateReservationCommand command, CancellationToken cancellationToken)
    {
        // An access token outlives a deleted account by up to 15 minutes; the lock makes a deletion at this moment wait.
        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        if (!await db.LockActiveUserAsync(currentUser.UserId, UserRowLock.Share, cancellationToken))
        {
            return AccountErrors.Deleted;
        }

        var @event = await db.Events.SingleOrDefaultAsync(e => e.Id == command.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        // Fast path for a friendly error; the partial unique index is what actually guarantees the rule under concurrency.
        var hasPending = await db.Reservations.AnyAsync(
            r => r.UserId == currentUser.UserId && r.EventId == command.EventId && r.Status == ReservationStatus.Pending,
            cancellationToken);
        if (hasPending)
        {
            return PendingExists;
        }

        var seatIds = command.SeatIds.Distinct().ToList();
        var seats = await db.Seats
            .Where(s => s.EventId == command.EventId && seatIds.Contains(s.Id))
            .ToListAsync(cancellationToken);
        if (seats.Count != seatIds.Count)
        {
            return SeatErrors.NotFound;
        }

        var now = clock.GetUtcNow();
        var result = Reservation.Create(currentUser.UserId, @event, seats, now, options.Value.HoldDuration);
        if (result.IsFailure)
        {
            return result.Error;
        }

        db.Reservations.Add(result.Value);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another request changed one of these seats between our read and our write (xmin mismatch).
            return SeatErrors.ConcurrentUpdate;
        }
        catch (UniqueConstraintViolationException)
        {
            return PendingExists; // two parallel requests from the same user (double click, two tabs)
        }

        await transaction.CommitAsync(cancellationToken);

        return result.Value.ToDto(@event.Title, @event.StartsAt);
    }
}
