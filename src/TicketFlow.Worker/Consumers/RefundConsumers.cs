using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>ReservationRefunded -> money back through the payment provider (idempotency key per checkout).</summary>
internal sealed class RefundPaymentConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<RefundPaymentConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.RefundPaymentQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not ReservationRefundedV1 refunded)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<RefundPaymentCommand, bool>>()
            .Handle(new RefundPaymentCommand(refunded.ReservationId), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Refund failed: {result.Error!.Code}");
        }
    }
}

/// <summary>ReservationRefunded -> "the event is cancelled, your money is coming back" e-mail.</summary>
internal sealed class RefundEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<RefundEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.RefundEmailQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not ReservationRefundedV1 refunded)
        {
            return;
        }

        var result = await services.GetRequiredService<ICommandHandler<SendRefundEmailCommand, bool>>()
            .Handle(new SendRefundEmailCommand(refunded.ReservationId), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Refund e-mail failed: {result.Error!.Code}");
        }
    }
}
