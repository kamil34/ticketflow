using System.Security.Cryptography;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Domain.Tickets;

public sealed class Ticket : AggregateRoot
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

    /// <summary>Set when the holder passed the ticket on: this one is void, <see cref="TransferredToTicketId"/> replaces it.</summary>
    public DateTimeOffset? TransferredAt { get; private set; }
    public Guid? TransferredToTicketId { get; private set; }

    /// <summary>The ticket this one was transferred from (null for a ticket issued from a reservation).</summary>
    public Guid? TransferredFromTicketId { get; private set; }

    public bool IsTransferred => TransferredAt is not null;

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

        if (IsTransferred)
        {
            return TicketErrors.Transferred; // the old QR code of a ticket that was passed on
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

    /// <summary>
    /// Passes the ticket on to another account. The recipient gets a new ticket (new id, new code, so a new QR code)
    /// for the same seat; this one stays as history and is refused at the gate. The person who gave it away can't
    /// keep a working copy - a screenshot of the old QR code is worthless.
    /// </summary>
    public Result<Ticket> TransferTo(Guid recipientUserId, Event @event, DateTimeOffset now)
    {
        if (@event.Id != EventId)
        {
            return Result<Ticket>.Failure(TicketErrors.WrongEvent);
        }

        if (IsTransferred)
        {
            return Result<Ticket>.Failure(TicketErrors.Transferred);
        }

        if (CheckedInAt is { } checkedInAt)
        {
            return Result<Ticket>.Failure(TicketErrors.AlreadyCheckedIn(checkedInAt));
        }

        if (@event.IsCancelled)
        {
            return Result<Ticket>.Failure(EventErrors.Cancelled);
        }

        if (@event.HasStarted(now))
        {
            return Result<Ticket>.Failure(EventErrors.AlreadyStarted);
        }

        if (recipientUserId == UserId)
        {
            return Result<Ticket>.Failure(TicketErrors.TransferToSelf);
        }

        var transferred = new Ticket(Guid.CreateVersion7(), ReservationId, EventId, recipientUserId, SeatId, SeatLabel, Price, GenerateCode(), now)
        {
            TransferredFromTicketId = Id,
        };
        TransferredAt = now;
        TransferredToTicketId = transferred.Id;
        Raise(new TicketTransferredDomainEvent(Id, transferred.Id, EventId, UserId, recipientUserId, now));
        return transferred;
    }
}

public sealed record TicketTransferredDomainEvent(
    Guid TicketId, Guid NewTicketId, Guid EventId, Guid FromUserId, Guid ToUserId, DateTimeOffset OccurredAt) : IDomainEvent;
