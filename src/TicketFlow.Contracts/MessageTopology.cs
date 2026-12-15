namespace TicketFlow.Contracts;

/// <summary>Single source of truth for exchange names and routing keys (topic exchange).</summary>
public static class MessageTopology
{
    public const string EventsExchange = "ticketflow.events";
    public const string DeadLetterExchange = "ticketflow.dlx";

    private static readonly Dictionary<Type, string> RoutingKeys = new()
    {
        [typeof(ReservationCreatedV1)] = "reservation.created.v1",
        [typeof(ReservationConfirmedV1)] = "reservation.confirmed.v1",
        [typeof(ReservationExpiredV1)] = "reservation.expired.v1",
        [typeof(ReservationCancelledV1)] = "reservation.cancelled.v1",
        [typeof(TicketsIssuedV1)] = "tickets.issued.v1",
        [typeof(TicketTransferredV1)] = "ticket.transferred.v1",
        [typeof(TicketReminderDueV1)] = "ticket.reminder-due.v1",
        [typeof(WaitlistOfferMadeV1)] = "waitlist.offer-made.v1",
        [typeof(ReservationRefundedV1)] = "reservation.refunded.v1",
        [typeof(EventCancelledV1)] = "event.cancelled.v1",
        [typeof(EventRescheduledV1)] = "event.rescheduled.v1",
        [typeof(PasswordResetRequestedV1)] = "user.password-reset-requested.v1",
        [typeof(EmailVerificationRequestedV1)] = "user.email-verification-requested.v1",
        [typeof(NewDeviceSignInV1)] = "user.new-device-sign-in.v1",
        [typeof(PasswordChangedV1)] = "user.password-changed.v1",
    };

    private static readonly Dictionary<string, Type> TypesByRoutingKey =
        RoutingKeys.ToDictionary(kv => kv.Value, kv => kv.Key);

    public static string RoutingKeyFor(Type eventType) =>
        RoutingKeys.TryGetValue(eventType, out var key)
            ? key
            : throw new InvalidOperationException($"No routing key registered for {eventType.Name}.");

    public static string RoutingKeyFor<TEvent>() where TEvent : IntegrationEvent => RoutingKeyFor(typeof(TEvent));

    public static Type? TypeFor(string routingKey) => TypesByRoutingKey.GetValueOrDefault(routingKey);
}
