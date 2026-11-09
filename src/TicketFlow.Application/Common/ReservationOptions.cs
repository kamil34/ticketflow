namespace TicketFlow.Application.Common;

public sealed class ReservationOptions
{
    public const string SectionName = "Reservations";

    /// <summary>How long selected seats stay held before the reservation expires.</summary>
    public TimeSpan HoldDuration { get; set; } = TimeSpan.FromMinutes(10);
}
