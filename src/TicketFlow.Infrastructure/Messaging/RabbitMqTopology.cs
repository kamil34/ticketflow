using RabbitMQ.Client;
using TicketFlow.Contracts;

namespace TicketFlow.Infrastructure.Messaging;

/// <summary>
/// The complete broker topology, declared idempotently by every publisher and consumer on startup.
/// Durable queues must exist before the first publish - otherwise a message published while no consumer
/// has started yet would be routed nowhere and silently dropped.
/// </summary>
public static class RabbitMqTopology
{
    public const string TicketIssuanceQueue = "worker.ticket-issuance";
    public const string TicketEmailQueue = "worker.ticket-email";
    public const string WaitlistOffersQueue = "worker.waitlist-offers";
    public const string WaitlistEmailQueue = "worker.waitlist-email";
    public const string CheckoutCleanupQueue = "worker.checkout-cleanup";
    public const string EventCancellationQueue = "worker.event-cancellation";
    public const string RefundPaymentQueue = "worker.refund-payment";
    public const string RefundEmailQueue = "worker.refund-email";

    public static readonly IReadOnlyDictionary<string, string[]> DurableQueues = new Dictionary<string, string[]>
    {
        [TicketIssuanceQueue] = [MessageTopology.RoutingKeyFor<ReservationConfirmedV1>()],
        [TicketEmailQueue] = [MessageTopology.RoutingKeyFor<TicketsIssuedV1>()],
        // Released seats -> offer them to the waitlist; terminal reservation states -> resolve the offer's entry.
        [WaitlistOffersQueue] =
        [
            MessageTopology.RoutingKeyFor<ReservationExpiredV1>(),
            MessageTopology.RoutingKeyFor<ReservationCancelledV1>(),
            MessageTopology.RoutingKeyFor<ReservationConfirmedV1>(),
        ],
        [WaitlistEmailQueue] = [MessageTopology.RoutingKeyFor<WaitlistOfferMadeV1>()],
        // Released seats must not be payable any more: close the reservation's payment checkout.
        [CheckoutCleanupQueue] =
        [
            MessageTopology.RoutingKeyFor<ReservationExpiredV1>(),
            MessageTopology.RoutingKeyFor<ReservationCancelledV1>(),
        ],
        // A cancelled event: release / refund its reservations and close its waitlist.
        [EventCancellationQueue] = [MessageTopology.RoutingKeyFor<EventCancelledV1>()],
        // Money back through the payment provider, and the e-mail - separate queues, so an SMTP outage never delays a refund.
        [RefundPaymentQueue] = [MessageTopology.RoutingKeyFor<ReservationRefundedV1>()],
        [RefundEmailQueue] = [MessageTopology.RoutingKeyFor<ReservationRefundedV1>()],
    };

    public static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(MessageTopology.EventsExchange, ExchangeType.Topic, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(MessageTopology.DeadLetterExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);

        foreach (var (queue, routingKeys) in DurableQueues)
        {
            // Poison messages end up in "<queue>.dlq" for manual inspection instead of blocking the queue.
            await channel.QueueDeclareAsync($"{queue}.dlq", durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
            await channel.QueueBindAsync($"{queue}.dlq", MessageTopology.DeadLetterExchange, queue, cancellationToken: ct);

            var arguments = new Dictionary<string, object?>
            {
                ["x-dead-letter-exchange"] = MessageTopology.DeadLetterExchange,
                ["x-dead-letter-routing-key"] = queue,
            };
            await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments, cancellationToken: ct);

            foreach (var routingKey in routingKeys)
            {
                await channel.QueueBindAsync(queue, MessageTopology.EventsExchange, routingKey, cancellationToken: ct);
            }
        }
    }
}
