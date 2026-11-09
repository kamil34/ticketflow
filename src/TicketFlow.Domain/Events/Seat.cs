using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Events;

/// <summary>
/// A single seat is the unit of contention: two users clicking the same seat must never both win.
/// The <see cref="Version"/> property is mapped to PostgreSQL's xmin system column and used as an
/// optimistic concurrency token, so a lost race surfaces as a DbUpdateConcurrencyException.
/// </summary>
public sealed class Seat : AggregateRoot
{
    private Seat(Guid id, Guid eventId, string row, int number, decimal price) : base(id)
    {
        EventId = eventId;
        Row = row;
        Number = number;
        Price = price;
        Status = SeatStatus.Available;
    }

    private Seat() { }

    public Guid EventId { get; private set; }
    public string Row { get; private set; } = null!;
    public int Number { get; private set; }
    public decimal Price { get; private set; }
    public SeatStatus Status { get; private set; }
    public Guid? ReservationId { get; private set; }
    public uint Version { get; private set; }

    public string Label => $"{Row}{Number}";

    internal static Seat Create(Guid eventId, string row, int number, decimal price) =>
        new(Guid.CreateVersion7(), eventId, row, number, price);

    internal Result Hold(Guid reservationId)
    {
        if (Status != SeatStatus.Available)
        {
            return SeatErrors.NotAvailable(Label);
        }

        Status = SeatStatus.Held;
        ReservationId = reservationId;
        return Result.Success();
    }

    internal Result Sell(Guid reservationId)
    {
        if (Status != SeatStatus.Held || ReservationId != reservationId)
        {
            return SeatErrors.NotHeldByReservation(Label);
        }

        Status = SeatStatus.Sold;
        return Result.Success();
    }

    internal Result Release(Guid reservationId)
    {
        if (Status != SeatStatus.Held || ReservationId != reservationId)
        {
            return SeatErrors.NotHeldByReservation(Label);
        }

        Status = SeatStatus.Available;
        ReservationId = null;
        return Result.Success();
    }
}

public static class SeatErrors
{
    public static Error NotAvailable(string label) =>
        Error.Conflict("Seat.NotAvailable", $"Seat {label} is no longer available.");

    public static Error NotHeldByReservation(string label) =>
        Error.Conflict("Seat.NotHeldByReservation", $"Seat {label} is not held by this reservation.");

    public static readonly Error NotFound = Error.NotFound("Seat.NotFound", "One or more seats do not exist for this event.");

    public static readonly Error ConcurrentUpdate =
        Error.Conflict("Seat.ConcurrentUpdate", "Someone else has just reserved one of the selected seats. Please pick again.");
}
