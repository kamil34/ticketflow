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
    public const string PasswordResetQueue = "worker.password-reset";
    public const string EmailVerificationQueue = "worker.email-verification";
    public const string NewDeviceEmailQueue = "worker.new-device-email";
    public const string PasswordChangedQueue = "worker.password-changed";
    public const string RescheduleEmailQueue = "worker.reschedule-email";
    public const string TransferEmailQueue = "worker.transfer-email";
    public const string ReminderEmailQueue = "worker.reminder-email";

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
        [PasswordResetQueue] = [MessageTopology.RoutingKeyFor<PasswordResetRequestedV1>()],
        [EmailVerificationQueue] = [MessageTopology.RoutingKeyFor<EmailVerificationRequestedV1>()],
        [NewDeviceEmailQueue] = [MessageTopology.RoutingKeyFor<NewDeviceSignInV1>()],
        [PasswordChangedQueue] = [MessageTopology.RoutingKeyFor<PasswordChangedV1>()],
        [RescheduleEmailQueue] = [MessageTopology.RoutingKeyFor<EventRescheduledV1>()],
        [TransferEmailQueue] = [MessageTopology.RoutingKeyFor<TicketTransferredV1>()],
        [ReminderEmailQueue] = [MessageTopology.RoutingKeyFor<TicketReminderDueV1>()],
    };

    /// <summary>
    /// Name of the retry exchange and queue for one delay, e.g. "ticketflow.retry.30s". The delay is part of the name
    /// because a queue's TTL can't change once declared: a new delay simply gets a new queue.
    /// </summary>
    public static string RetryTierName(TimeSpan delay) =>
        delay.Ticks % TimeSpan.TicksPerSecond == 0
            ? $"ticketflow.retry.{(long)delay.TotalSeconds}s"
            : $"ticketflow.retry.{(long)delay.TotalMilliseconds}ms";

    /// <summary>Declares the exchanges, queues, retry tiers and dead-letter queues (idempotent).</summary>
    /// <param name="retryDelays">Delays of the delayed-retry tiers; default <see cref="RabbitMqOptions.DefaultRetryDelays"/>.</param>
    public static async Task DeclareAsync(IChannel channel, CancellationToken ct, IReadOnlyList<TimeSpan>? retryDelays = null)
    {
        await channel.ExchangeDeclareAsync(MessageTopology.EventsExchange, ExchangeType.Topic, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(MessageTopology.DeadLetterExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);

        // Delayed retries, one tier per delay, shared by all queues. A consumer publishes the failed message to the
        // tier's fanout exchange with the routing key = its own queue's name. The tier queue holds it for the TTL and
        // then dead-letters it to the default exchange, which routes by queue name - straight back to that queue.
        foreach (var delay in retryDelays ?? RabbitMqOptions.DefaultRetryDelays)
        {
            var tier = RetryTierName(delay);
            await channel.ExchangeDeclareAsync(tier, ExchangeType.Fanout, durable: true, cancellationToken: ct);
            var tierArguments = new Dictionary<string, object?>
            {
                ["x-message-ttl"] = (int)delay.TotalMilliseconds,
                ["x-dead-letter-exchange"] = "", // the default exchange; the message keeps its routing key (= target queue)
            };
            await channel.QueueDeclareAsync(tier, durable: true, exclusive: false, autoDelete: false, tierArguments, cancellationToken: ct);
            await channel.QueueBindAsync(tier, tier, routingKey: "", cancellationToken: ct);
        }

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
