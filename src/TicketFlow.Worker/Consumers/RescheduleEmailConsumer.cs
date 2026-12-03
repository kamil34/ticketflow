using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>
/// EventRescheduled -> e-mail to every buyer. E-mail stays at-least-once: if sending stops halfway, the retry sends
/// the whole batch again and the first recipients get the e-mail twice - acceptable for a notice like this.
/// </summary>
internal sealed class RescheduleEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<RescheduleEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.RescheduleEmailQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not EventRescheduledV1 moved)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<SendRescheduleEmailsCommand, int>>()
            .Handle(new SendRescheduleEmailsCommand(moved.EventId, moved.OldStartsAt, moved.OldVenue), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Reschedule e-mails failed: {result.Error!.Code}");
        }
    }
}
