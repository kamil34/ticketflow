using System.Diagnostics.Metrics;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Infrastructure.Telemetry;

/// <summary>
/// Business metrics of TicketFlow (meter "TicketFlow"), exported with the technical ones through OpenTelemetry.
/// Domain counters come from the domain events of a successfully saved transaction, so a rolled-back change counts
/// nothing and no handler has to remember to record anything.
/// </summary>
public static class BusinessMetrics
{
    public const string MeterName = "TicketFlow";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Reservations = Meter.CreateCounter<long>(
        "ticketflow.reservations", "{reservation}", "Reservation state changes, by status");

    private static readonly Counter<double> Revenue = Meter.CreateCounter<double>(
        "ticketflow.revenue", "{PLN}", "Money of confirmed reservations");

    private static readonly Counter<double> Refunded = Meter.CreateCounter<double>(
        "ticketflow.refunded", "{PLN}", "Money of refunded reservations");

    private static readonly Counter<long> EventsCancelled = Meter.CreateCounter<long>(
        "ticketflow.events.cancelled", "{event}", "Events called off");

    private static readonly Counter<long> TicketsTransferred = Meter.CreateCounter<long>(
        "ticketflow.tickets.transferred", "{ticket}", "Tickets passed on to another account");

    private static readonly Counter<long> WaitlistOffers = Meter.CreateCounter<long>(
        "ticketflow.waitlist.offers", "{offer}", "Seats offered to the waitlist");

    private static readonly Counter<long> CheckIns = Meter.CreateCounter<long>(
        "ticketflow.checkins", "{scan}", "Gate scans, by result (admitted or the error code)");

    private static readonly Histogram<double> OutboxLag = Meter.CreateHistogram<double>(
        "ticketflow.outbox.publish_lag", "s", "Time from the business change to the message being published");

    private static readonly Counter<long> Messages = Meter.CreateCounter<long>(
        "ticketflow.messages", "{message}", "Messages handled by consumers, by consumer and outcome");

    private static readonly Histogram<double> MessageDuration = Meter.CreateHistogram<double>(
        "ticketflow.messages.duration", "s", "Time to handle one delivery, by consumer");

    /// <summary>Called after a successful SaveChanges with the domain events it raised.</summary>
    public static void RecordCommitted(IEnumerable<IDomainEvent> domainEvents)
    {
        foreach (var domainEvent in domainEvents)
        {
            switch (domainEvent)
            {
                case ReservationCreatedDomainEvent:
                    Reservations.Add(1, new KeyValuePair<string, object?>("status", "created"));
                    break;
                case ReservationConfirmedDomainEvent e:
                    Reservations.Add(1, new KeyValuePair<string, object?>("status", "confirmed"));
                    Revenue.Add((double)e.TotalPrice);
                    break;
                case ReservationExpiredDomainEvent:
                    Reservations.Add(1, new KeyValuePair<string, object?>("status", "expired"));
                    break;
                case ReservationCancelledDomainEvent:
                    Reservations.Add(1, new KeyValuePair<string, object?>("status", "cancelled"));
                    break;
                case ReservationRefundedDomainEvent e:
                    Reservations.Add(1, new KeyValuePair<string, object?>("status", "refunded"));
                    Refunded.Add((double)e.TotalPrice);
                    break;
                case EventCancelledDomainEvent:
                    EventsCancelled.Add(1);
                    break;
                case TicketTransferredDomainEvent:
                    TicketsTransferred.Add(1);
                    break;
                case WaitlistOfferMadeDomainEvent:
                    WaitlistOffers.Add(1);
                    break;
            }
        }
    }

    /// <summary>Counts one gate scan by its result.</summary>
    /// <param name="result">"admitted" or the error code (e.g. Ticket.AlreadyCheckedIn) - a small, fixed set.</param>
    public static void RecordCheckIn(string result) => CheckIns.Add(1, new KeyValuePair<string, object?>("result", result));

    public static void RecordPublished(DateTimeOffset occurredAt, DateTimeOffset publishedAt) =>
        OutboxLag.Record(Math.Max(0, (publishedAt - occurredAt).TotalSeconds));

    /// <summary>Counts one consumed message and records how long handling it took.</summary>
    /// <param name="outcome">handled, retried, dead_lettered or poison.</param>
    public static void RecordMessage(string consumer, string outcome, TimeSpan duration)
    {
        var consumerTag = new KeyValuePair<string, object?>("consumer", consumer);
        Messages.Add(1, consumerTag, new KeyValuePair<string, object?>("outcome", outcome));
        MessageDuration.Record(duration.TotalSeconds, consumerTag);
    }
}
