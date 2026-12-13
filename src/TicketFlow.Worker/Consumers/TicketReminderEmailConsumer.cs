using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Tickets;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>TicketReminderDue -> e-mail to the ticket holder.</summary>
internal sealed class TicketReminderEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<TicketReminderEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.ReminderEmailQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not TicketReminderDueV1 reminder)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<SendTicketReminderEmailCommand, bool>>()
            .Handle(new SendTicketReminderEmailCommand(reminder.EventId, reminder.UserId, reminder.StartsAt), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Reminder e-mail failed: {result.Error!.Code}");
        }
    }
}
