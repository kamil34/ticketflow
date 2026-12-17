using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Tickets;

namespace TicketFlow.Application.Tickets;

public sealed record CheckInResultDto(
    Guid TicketId,
    string Code,
    string SeatLabel,
    string HolderName,
    Guid EventId,
    string EventTitle,
    DateTimeOffset CheckedInAt);

public sealed record CheckInStatsDto(Guid EventId, int CheckedIn, int Total);

public sealed record CheckInEventDto(
    Guid Id, string Title, string Venue, DateTimeOffset StartsAt, DateTimeOffset CheckInOpensAt, DateTimeOffset CheckInClosesAt, bool IsOpen);

// ---------- Check a ticket in at the gate (staff) ----------

/// <summary>Admits a ticket at the gate: valid signature, right event, entry window open, not used yet.</summary>
/// <param name="Token">Payload scanned from the QR code.</param>
/// <param name="EventId">Event the gate is admitting to - a valid ticket for another event must not get in.</param>
public sealed record CheckInTicketCommand(string Token, Guid EventId);

public sealed class CheckInTicketCommandValidator : AbstractValidator<CheckInTicketCommand>
{
    public CheckInTicketCommandValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(200);
        RuleFor(x => x.EventId).NotEmpty();
    }
}

internal sealed class CheckInTicketCommandHandler(
    IAppDbContext db, ITicketTokenService tokens, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<CheckInTicketCommand, CheckInResultDto>
{
    public async Task<Result<CheckInResultDto>> Handle(CheckInTicketCommand command, CancellationToken cancellationToken)
    {
        // Signature first: forged or mistyped codes never reach the database.
        if (!tokens.TryValidate(command.Token.Trim(), out var claims))
        {
            return TicketErrors.InvalidToken;
        }

        if (claims.EventId != command.EventId)
        {
            return TicketErrors.WrongEvent;
        }

        var ticket = await db.Tickets.SingleOrDefaultAsync(t => t.Id == claims.TicketId, cancellationToken);
        if (ticket is null)
        {
            return TicketErrors.NotFound;
        }

        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == ticket.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        // Refunded tickets of a cancelled event must not open the gate.
        if (@event.IsCancelled)
        {
            return EventErrors.Cancelled;
        }

        var checkIn = ticket.CheckIn(@event, currentUser.UserId, clock.GetUtcNow());
        if (checkIn.IsFailure)
        {
            return checkIn.Error;
        }

        try
        {
            // UPDATE ... WHERE "Id" = @id AND xmin = @version - affects 0 rows if another gate was faster.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another gate was faster, or the holder passed the ticket on at this very moment.
            var winner = await db.Tickets.AsNoTracking()
                .Where(t => t.Id == ticket.Id)
                .Select(t => new { t.CheckedInAt, t.TransferredAt })
                .SingleAsync(cancellationToken);
            return winner.TransferredAt is not null && winner.CheckedInAt is null
                ? TicketErrors.Transferred
                : TicketErrors.AlreadyCheckedIn(winner.CheckedInAt ?? clock.GetUtcNow());
        }

        var holderName = await db.Users.AsNoTracking()
            .Where(u => u.Id == ticket.UserId)
            .Select(u => u.DisplayName)
            .SingleAsync(cancellationToken);

        return new CheckInResultDto(
            ticket.Id, ticket.Code, ticket.SeatLabel, holderName, @event.Id, @event.Title, ticket.CheckedInAt!.Value);
    }
}

// ---------- Live counter for the gate ----------

public sealed record GetCheckInStatsQuery(Guid EventId);

internal sealed class GetCheckInStatsQueryHandler(IAppDbContext db) : IQueryHandler<GetCheckInStatsQuery, CheckInStatsDto>
{
    public async Task<Result<CheckInStatsDto>> Handle(GetCheckInStatsQuery query, CancellationToken cancellationToken)
    {
        // One round trip; the null result doubles as the "event does not exist" check.
        var stats = await db.Events.AsNoTracking()
            .Where(e => e.Id == query.EventId)
            .Select(e => new
            {
                Total = db.Tickets.Count(t => t.EventId == e.Id && t.TransferredAt == null), // a passed-on ticket is replaced, not added
                CheckedIn = db.Tickets.Count(t => t.EventId == e.Id && t.CheckedInAt != null),
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (stats is null)
        {
            return EventErrors.NotFound;
        }

        return new CheckInStatsDto(query.EventId, stats.CheckedIn, stats.Total);
    }
}

// ---------- Events a gate can be opened for ----------

/// <summary>
/// The public event list hides events that already started, but gates keep admitting people for a few hours
/// after the start, so staff get their own list: everything whose check-in has not closed yet.
/// </summary>
public sealed record GetCheckInEventsQuery;

internal sealed class GetCheckInEventsQueryHandler(IAppDbContext db, TimeProvider clock)
    : IQueryHandler<GetCheckInEventsQuery, IReadOnlyList<CheckInEventDto>>
{
    private const int MaxEvents = 50;

    public async Task<Result<IReadOnlyList<CheckInEventDto>>> Handle(GetCheckInEventsQuery query, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var startedAfter = now - Ticket.CheckInClosesAfterStart;

        var events = await db.Events.AsNoTracking()
            .Where(e => e.StartsAt >= startedAfter && e.Status == EventStatus.Scheduled)
            .OrderBy(e => e.StartsAt)
            .Take(MaxEvents)
            .Select(e => new { e.Id, e.Title, e.Venue, e.StartsAt })
            .ToListAsync(cancellationToken);

        return events
            .Select(e => new CheckInEventDto(
                e.Id,
                e.Title,
                e.Venue,
                e.StartsAt,
                e.StartsAt - Ticket.CheckInOpensBeforeStart,
                e.StartsAt + Ticket.CheckInClosesAfterStart,
                Ticket.IsCheckInOpen(e.StartsAt, now)))
            .ToList();
    }
}
