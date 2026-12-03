using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>PasswordResetRequested -> one-time token (only its hash is stored) and the e-mail with the link.</summary>
internal sealed class PasswordResetEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<PasswordResetEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.PasswordResetQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not PasswordResetRequestedV1 requested)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<SendPasswordResetEmailCommand, bool>>()
            .Handle(new SendPasswordResetEmailCommand(requested.UserId), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Password reset e-mail failed: {result.Error!.Code}");
        }
    }
}
