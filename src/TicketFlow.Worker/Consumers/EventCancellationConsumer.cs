using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Worker.Jobs;

namespace TicketFlow.Worker.Consumers;

/// <summary>
/// EventCancelled -> close the waitlist, cancel pending reservations and refund paid ones (<see cref="EventCancellationProcessor"/>).
/// No inbox: the work is defined by what is still active in the database, so a redelivered message just finds less
/// to do - and an inbox row would wrongly mark the message done while some reservations still need a retry.
/// Lost races make the message retry; whatever is left after that is finished by <see cref="CancellationReconciliationService"/>.
/// </summary>
internal sealed class EventCancellationConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<EventCancellationConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.EventCancellationQueue;

    protected override bool UseInbox => false;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not EventCancelledV1 cancelled)
        {
            return;
        }

        var progress = await services.GetRequiredService<EventCancellationProcessor>().ProcessAsync(cancelled.EventId, cancellationToken);

        logger.LogInformation("Event {EventId} cancelled: {Waitlist} waitlist entries closed, {Released} of {Total} reservations released",
            cancelled.EventId, progress.WaitlistClosed, progress.Released, progress.Total);

        if (progress.LostRaces > 0)
        {
            throw new InvalidOperationException($"{progress.LostRaces} reservations changed concurrently - retrying them");
        }
    }
}
