using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Events;

public sealed class Event : AggregateRoot
{
    public const int MaxSeats = 2_000;
    public const int TitleMaxLength = 200;
    public const int VenueMaxLength = 200;
    public const int CancellationReasonMaxLength = 500;

    private Event(Guid id, string title, string venue, DateTimeOffset startsAt, DateTimeOffset createdAt)
        : base(id)
    {
        Title = title;
        Venue = venue;
        StartsAt = startsAt;
        CreatedAt = createdAt;
    }

    private Event() { }

    public string Title { get; private set; } = null!;
    public string Venue { get; private set; } = null!;
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public EventStatus Status { get; private set; } = EventStatus.Scheduled;
    public DateTimeOffset? CancelledAt { get; private set; }
    public string? CancellationReason { get; private set; }

    /// <summary>Set once every consequence of the cancellation is done (nothing pending, paid or waiting is left).</summary>
    public DateTimeOffset? CancellationCompletedAt { get; private set; }
    public uint Version { get; private set; }

    public bool HasStarted(DateTimeOffset now) => now >= StartsAt;

    public bool IsCancelled => Status == EventStatus.Cancelled;

    /// <summary>
    /// The organiser calls the event off. Only the decision is recorded here; its consequences (pending reservations
    /// cancelled, paid ones refunded, the waitlist closed, e-mails) are carried out by the worker from the
    /// EventCancelled message, one reservation at a time.
    /// </summary>
    public Result Cancel(string reason, DateTimeOffset now)
    {
        if (IsCancelled)
        {
            return EventErrors.AlreadyCancelled;
        }

        if (HasStarted(now))
        {
            return EventErrors.AlreadyStarted;
        }

        Status = EventStatus.Cancelled;
        CancelledAt = now;
        CancellationReason = reason.Trim();
        Raise(new EventCancelledDomainEvent(Id, CancellationReason, now));
        return Result.Success();
    }

    /// <summary>
    /// Admin edit of the event's details. Moving it (another start or venue) raises EventRescheduled, so buyers are
    /// told; a title fix alone doesn't. Seats and prices can't change here - they are part of what people paid for.
    /// </summary>
    public Result Update(string title, string venue, DateTimeOffset startsAt, DateTimeOffset now)
    {
        if (IsCancelled)
        {
            return EventErrors.Cancelled;
        }

        if (HasStarted(now))
        {
            return EventErrors.AlreadyStarted;
        }

        if (startsAt <= now)
        {
            return EventErrors.StartsInPast;
        }

        var (oldStartsAt, oldVenue) = (StartsAt, Venue);
        Title = title.Trim();
        Venue = venue.Trim();
        StartsAt = startsAt;

        if (StartsAt != oldStartsAt || Venue != oldVenue)
        {
            Raise(new EventRescheduledDomainEvent(Id, oldStartsAt, StartsAt, oldVenue, Venue, now));
        }

        return Result.Success();
    }

    /// <summary>
    /// Marks the cancellation as fully carried out, so the reconciliation job stops looking at this event.
    /// Returns false when it was already marked. The caller checks that nothing is active any more.
    /// </summary>
    public Result<bool> MarkCancellationCompleted(DateTimeOffset now)
    {
        if (!IsCancelled)
        {
            return Result<bool>.Failure(EventErrors.NotCancelled);
        }

        if (CancellationCompletedAt is not null)
        {
            return false;
        }

        CancellationCompletedAt = now;
        return true;
    }

    /// <summary>
    /// Creates an event together with its seats. Seats are separate aggregates (each seat is its own
    /// concurrency boundary), so they are returned alongside the event instead of being nested in it.
    /// </summary>
    public static Result<(Event Event, IReadOnlyList<Seat> Seats)> Create(
        string title,
        string venue,
        DateTimeOffset startsAt,
        IReadOnlyCollection<SeatRowDefinition> layout,
        DateTimeOffset now)
    {
        if (startsAt <= now)
        {
            return EventErrors.StartsInPast;
        }

        if (layout.Count == 0)
        {
            return EventErrors.EmptyLayout;
        }

        if (layout.Any(r => string.IsNullOrWhiteSpace(r.Row) || r.SeatCount is < 1 or > 100 || r.Price < 0))
        {
            return EventErrors.InvalidRow;
        }

        if (layout.Select(r => r.Row.Trim().ToUpperInvariant()).Distinct().Count() != layout.Count)
        {
            return EventErrors.DuplicateRow;
        }

        if (layout.Sum(r => r.SeatCount) > MaxSeats)
        {
            return EventErrors.TooManySeats;
        }

        var @event = new Event(Guid.CreateVersion7(), title.Trim(), venue.Trim(), startsAt, now);

        var seats = layout
            .SelectMany(row => Enumerable.Range(1, row.SeatCount)
                .Select(number => Seat.Create(@event.Id, row.Row.Trim().ToUpperInvariant(), number, row.Price)))
            .ToList();

        return (@event, seats);
    }
}
