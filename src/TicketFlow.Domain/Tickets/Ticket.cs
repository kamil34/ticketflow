using System.Security.Cryptography;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Domain.Tickets;

public sealed class Ticket : Entity
{
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I ambiguity
    public const int CodeLength = 12;

    /// <summary>Gates open this long before the event starts...</summary>
    public static readonly TimeSpan CheckInOpensBeforeStart = TimeSpan.FromHours(6);

    /// <summary>...and accept tickets until this long after the start (late arrivals, multi-hour events).</summary>
    public static readonly TimeSpan CheckInClosesAfterStart = TimeSpan.FromHours(6);

    private Ticket(Guid id, Guid reservationId, Guid eventId, Guid userId, Guid seatId, string seatLabel, decimal price, string code, DateTimeOffset issuedAt)
        : base(id)
    {
        ReservationId = reservationId;
        EventId = eventId;
        UserId = userId;
        SeatId = seatId;
        SeatLabel = seatLabel;
        Price = price;
        Code = code;
        IssuedAt = issuedAt;
    }

    private Ticket() { }

    public Guid ReservationId { get; private set; }
    public Guid EventId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid SeatId { get; private set; }
    public string SeatLabel { get; private set; } = null!;
    public decimal Price { get; private set; }
    public string Code { get; private set; } = null!;
    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset? CheckedInAt { get; private set; }

    /// <summary>Id of the staff member who scanned the ticket.</summary>
    public Guid? CheckedInBy { get; private set; }

    /// <summary>
    /// Mapped to PostgreSQL's xmin: when two gates scan the same ticket at the same moment, both pass
    /// <see cref="CheckIn"/> in memory, but only the first UPDATE matches the row version.
    /// </summary>
    public uint Version { get; private set; }

    public bool IsCheckedIn => CheckedInAt is not null;

    public static bool IsCheckInOpen(DateTimeOffset eventStartsAt, DateTimeOffset now) =>
        now >= eventStartsAt - CheckInOpensBeforeStart && now <= eventStartsAt + CheckInClosesAfterStart;

    public static IReadOnlyList<Ticket> IssueFor(Reservation reservation, DateTimeOffset now) =>
        [.. reservation.Items.Select(item => new Ticket(
            Guid.CreateVersion7(),
            reservation.Id,
            reservation.EventId,
            reservation.UserId,
            item.SeatId,
            item.SeatLabel,
            item.Price,
            GenerateCode(),
            now))];

    /// <summary>Admits the ticket holder. A ticket can be used exactly once, only for its own event and only around the event start.</summary>
    public Result CheckIn(Event @event, Guid staffUserId, DateTimeOffset now)
    {
        if (@event.Id != EventId)
        {
            return TicketErrors.WrongEvent;
        }

        // Checked before the time window: "already used" is the most useful answer for the gate operator.
        if (CheckedInAt is { } checkedInAt)
        {
            return TicketErrors.AlreadyCheckedIn(checkedInAt);
        }

        if (now < @event.StartsAt - CheckInOpensBeforeStart)
        {
            return TicketErrors.CheckInNotOpenYet(@event.StartsAt - CheckInOpensBeforeStart);
        }

        if (now > @event.StartsAt + CheckInClosesAfterStart)
        {
            return TicketErrors.CheckInClosed;
        }

        CheckedInAt = now;
        CheckedInBy = staffUserId;
        return Result.Success();
    }

    private static string GenerateCode() => RandomNumberGenerator.GetString(CodeAlphabet, CodeLength);
}
