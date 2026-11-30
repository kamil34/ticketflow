using Microsoft.AspNetCore.SignalR;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Api.Realtime;

/// <summary>
/// Bridges RabbitMQ -> SignalR. Each API replica has its own temporary queue, so a client connected
/// to any replica receives every update. This is a lightweight alternative to a SignalR Redis backplane.
/// </summary>
internal sealed class RealtimeNotificationsConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    IHubContext<EventsHub, IEventsClient> hub,
    ILogger<RealtimeNotificationsConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => "api.realtime";

    protected override IReadOnlyCollection<string> RoutingKeys =>
        ["reservation.*.v1", "tickets.issued.v1", MessageTopology.RoutingKeyFor<WaitlistOfferMadeV1>(), MessageTopology.RoutingKeyFor<EventCancelledV1>()];

    protected override bool PerInstanceQueue => true;

    protected override bool UseInbox => false;

    protected override Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken) =>
        message switch
        {
            ReservationCreatedV1 e => NotifyAsync(e.EventId, e.SeatIds, "Held", e.UserId, e.ReservationId, "Pending"),
            ReservationConfirmedV1 e => NotifyAsync(e.EventId, e.SeatIds, "Sold", e.UserId, e.ReservationId, "Confirmed"),
            ReservationExpiredV1 e => NotifyAsync(e.EventId, e.SeatIds, "Available", e.UserId, e.ReservationId, "Expired"),
            ReservationCancelledV1 e => NotifyAsync(e.EventId, e.SeatIds, "Available", e.UserId, e.ReservationId, "Cancelled"),
            TicketsIssuedV1 e => hub.Clients.User(e.UserId.ToString())
                .ReservationChanged(new ReservationChangedNotification(e.ReservationId, "TicketsIssued", e.TicketCount)),
            ReservationRefundedV1 e => hub.Clients.User(e.UserId.ToString())
                .ReservationChanged(new ReservationChangedNotification(e.ReservationId, "Refunded")),
            EventCancelledV1 e => hub.Clients.Group(EventsHub.GroupFor(e.EventId))
                .EventCancelled(new EventCancelledNotification(e.EventId, e.Reason)),
            WaitlistOfferMadeV1 e => hub.Clients.User(e.UserId.ToString())
                .WaitlistOfferReceived(new WaitlistOfferNotification(e.EventId, e.ReservationId, e.SeatIds.Count, e.ExpiresAt)),
            _ => Task.CompletedTask,
        };

    private async Task NotifyAsync(Guid eventId, IReadOnlyList<Guid> seatIds, string seatStatus, Guid userId, Guid reservationId, string reservationStatus)
    {
        await hub.Clients.Group(EventsHub.GroupFor(eventId)).SeatsChanged(new SeatsChangedNotification(eventId, seatIds, seatStatus));
        await hub.Clients.User(userId.ToString()).ReservationChanged(new ReservationChangedNotification(reservationId, reservationStatus));
    }
}
