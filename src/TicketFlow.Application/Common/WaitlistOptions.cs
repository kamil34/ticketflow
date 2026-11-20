namespace TicketFlow.Application.Common;

public sealed class WaitlistOptions
{
    public const string SectionName = "Waitlist";

    /// <summary>
    /// How long seats offered to a waitlisted user stay held. Shorter than a normal hold: the user did not pick the
    /// seats at that moment, and every minute an ignored offer waits is a minute the next person in line waits too.
    /// </summary>
    public TimeSpan OfferHoldDuration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Upper bound of waiting entries considered in one offer run (seats run out long before in practice).</summary>
    public int MaxEntriesPerRun { get; set; } = 500;
}
