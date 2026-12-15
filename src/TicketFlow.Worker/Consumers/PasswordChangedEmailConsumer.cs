using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>PasswordChanged -> an e-mail, so the owner notices a change that wasn't theirs.</summary>
internal sealed class PasswordChangedEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<PasswordChangedEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.PasswordChangedQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not PasswordChangedV1 changed)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<SendPasswordChangedEmailCommand, bool>>()
            .Handle(new SendPasswordChangedEmailCommand(changed.UserId, changed.OccurredAt), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Password changed e-mail failed: {result.Error!.Code}");
        }
    }
}
