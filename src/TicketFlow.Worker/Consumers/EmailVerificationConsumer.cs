using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>EmailVerificationRequested -> one-time token (only its hash is stored) and the e-mail with the link.</summary>
internal sealed class EmailVerificationConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<EmailVerificationConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.EmailVerificationQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not EmailVerificationRequestedV1 requested)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<SendEmailVerificationCommand, bool>>()
            .Handle(new SendEmailVerificationCommand(requested.UserId), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Confirmation e-mail failed: {result.Error!.Code}");
        }
    }
}
