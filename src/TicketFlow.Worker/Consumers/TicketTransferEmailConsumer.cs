using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Tickets;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>TicketTransferred -> e-mail to the recipient.</summary>
internal sealed class TicketTransferEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<TicketTransferEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.TransferEmailQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not TicketTransferredV1 transferred)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<SendTicketTransferredEmailCommand, bool>>()
            .Handle(new SendTicketTransferredEmailCommand(transferred.NewTicketId), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Transfer e-mail failed: {result.Error!.Code}");
        }
    }
}
