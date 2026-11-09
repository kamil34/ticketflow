using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Events;

public sealed class Event : AggregateRoot
{
    public const int MaxSeats = 2_000;
    public const int TitleMaxLength = 200;
    public const int VenueMaxLength = 200;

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

    public bool HasStarted(DateTimeOffset now) => now >= StartsAt;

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
