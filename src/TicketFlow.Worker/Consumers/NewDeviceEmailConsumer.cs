using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>NewDeviceSignIn -> an e-mail, so the owner notices a sign-in that wasn't theirs.</summary>
internal sealed class NewDeviceEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<NewDeviceEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.NewDeviceEmailQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not NewDeviceSignInV1 signIn)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<SendNewDeviceEmailCommand, bool>>()
            .Handle(new SendNewDeviceEmailCommand(signIn.UserId, signIn.SessionTokenId), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"New device e-mail failed: {result.Error!.Code}");
        }
    }
}
