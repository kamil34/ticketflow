using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Application.Waitlist;

/// <summary>The current user's place on an event's waitlist.</summary>
/// <param name="Position">1-based place among waiting entries (FIFO by join time); null once an offer was made.</param>
/// <param name="WaitingCount">How many people are waiting for this event in total.</param>
public sealed record WaitlistEntryDto(
    Guid Id,
    Guid EventId,
    WaitlistStatus Status,
    int RequestedSeats,
    DateTimeOffset JoinedAt,
    int? Position,
    int WaitingCount,
    Guid? OfferedReservationId,
    DateTimeOffset? OfferExpiresAt);

// ---------- Join ----------

/// <summary>Request body of POST /api/events/{eventId}/waitlist (the event id comes from the route).</summary>
public sealed record JoinWaitlistRequest(int RequestedSeats);

public sealed class JoinWaitlistRequestValidator : AbstractValidator<JoinWaitlistRequest>
{
    public JoinWaitlistRequestValidator() =>
        RuleFor(x => x.RequestedSeats).InclusiveBetween(1, WaitlistEntry.MaxRequestedSeats);
}

public sealed record JoinWaitlistCommand(Guid EventId, int RequestedSeats);

internal sealed class JoinWaitlistCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<JoinWaitlistCommand, WaitlistEntryDto>
{
    public async Task<Result<WaitlistEntryDto>> Handle(JoinWaitlistCommand command, CancellationToken cancellationToken)
    {
        // An access token outlives a deleted account by up to 15 minutes; the lock makes a deletion at this moment wait.
        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        if (!await db.LockActiveUserAsync(currentUser.UserId, UserRowLock.Share, cancellationToken))
        {
            return AccountErrors.Deleted;
        }

        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == command.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        // Fast path for a friendly error; the partial unique index guarantees the rule under concurrency.
        if (await WaitlistQueries.ActiveEntryOf(db, currentUser.UserId, command.EventId).AnyAsync(cancellationToken))
        {
            return WaitlistErrors.AlreadyJoined;
        }

        var available = await db.Seats.CountAsync(
            s => s.EventId == command.EventId && s.Status == SeatStatus.Available, cancellationToken);

        var joined = WaitlistEntry.Join(currentUser.UserId, @event, command.RequestedSeats, available, clock.GetUtcNow());
        if (joined.IsFailure)
        {
            return joined.Error;
        }

        db.WaitlistEntries.Add(joined.Value);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            return WaitlistErrors.AlreadyJoined; // double click / two tabs
        }

        await transaction.CommitAsync(cancellationToken);

        return await WaitlistQueries.ToDtoAsync(db, joined.Value, cancellationToken);
    }
}

// ---------- Leave ----------

public sealed record LeaveWaitlistCommand(Guid EventId);

internal sealed class LeaveWaitlistCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<LeaveWaitlistCommand, bool>
{
    public async Task<Result<bool>> Handle(LeaveWaitlistCommand command, CancellationToken cancellationToken)
    {
        var entry = await WaitlistQueries.ActiveEntryOf(db, currentUser.UserId, command.EventId).SingleOrDefaultAsync(cancellationToken);
        if (entry is null)
        {
            return WaitlistErrors.NotFound;
        }

        var left = entry.Leave(clock.GetUtcNow());
        if (left.IsFailure)
        {
            return left.Error;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return WaitlistErrors.ConcurrentUpdate; // an offer was made at the same moment - the user should look at it
        }
    }
}

// ---------- My entry ----------

public sealed record GetMyWaitlistEntryQuery(Guid EventId);

internal sealed class GetMyWaitlistEntryQueryHandler(IAppDbContext db, ICurrentUser currentUser)
    : IQueryHandler<GetMyWaitlistEntryQuery, WaitlistEntryDto>
{
    public async Task<Result<WaitlistEntryDto>> Handle(GetMyWaitlistEntryQuery query, CancellationToken cancellationToken)
    {
        var entry = await WaitlistQueries.ActiveEntryOf(db, currentUser.UserId, query.EventId)
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

        return entry is null ? WaitlistErrors.NotFound : await WaitlistQueries.ToDtoAsync(db, entry, cancellationToken);
    }
}

internal static class WaitlistQueries
{
    public static IQueryable<WaitlistEntry> ActiveEntryOf(IAppDbContext db, Guid userId, Guid eventId) =>
        db.WaitlistEntries.Where(w => w.UserId == userId && w.EventId == eventId
            && (w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered));

    public static async Task<WaitlistEntryDto> ToDtoAsync(IAppDbContext db, WaitlistEntry entry, CancellationToken cancellationToken)
    {
        var waiting = db.WaitlistEntries.AsNoTracking().Where(w => w.EventId == entry.EventId && w.Status == WaitlistStatus.Waiting);
        var waitingCount = await waiting.CountAsync(cancellationToken);
        int? position = entry.Status == WaitlistStatus.Waiting
            ? await waiting.CountAsync(w => w.JoinedAt < entry.JoinedAt, cancellationToken) + 1
            : null;

        return new WaitlistEntryDto(
            entry.Id, entry.EventId, entry.Status, entry.RequestedSeats, entry.JoinedAt, position, waitingCount,
            entry.OfferedReservationId, entry.OfferExpiresAt);
    }
}
