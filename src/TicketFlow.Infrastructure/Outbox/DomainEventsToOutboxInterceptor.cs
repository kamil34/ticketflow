using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TicketFlow.Contracts;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Telemetry;

namespace TicketFlow.Infrastructure.Outbox;

/// <summary>Before every SaveChanges: drain domain events from tracked aggregates into outbox rows.</summary>
internal sealed class DomainEventsToOutboxInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is not null)
        {
            WriteOutboxMessages(eventData.Context);
        }

        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not null)
        {
            WriteOutboxMessages(eventData.Context);
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    internal static void WriteOutboxMessages(DbContext context)
    {
        var aggregates = context.ChangeTracker.Entries<AggregateRoot>()
            .Select(e => e.Entity)
            .Where(a => a.DomainEvents.Count > 0)
            .ToList();

        var (traceParent, traceState) = MessagingTelemetry.CaptureCurrentContext();
        var messages = new List<OutboxMessage>();
        foreach (var aggregate in aggregates)
        {
            foreach (var integrationEvent in aggregate.DomainEvents.Select(IntegrationEventMapper.Map).OfType<IntegrationEvent>())
            {
                messages.Add(new OutboxMessage
                {
                    Id = integrationEvent.Id,
                    RoutingKey = MessageTopology.RoutingKeyFor(integrationEvent.GetType()),
                    Payload = MessageSerializer.Serialize(integrationEvent),
                    OccurredAt = integrationEvent.OccurredAt,
                    TraceParent = traceParent,
                    TraceState = traceState,
                });
            }

            aggregate.ClearDomainEvents();
        }

        context.Set<OutboxMessage>().AddRange(messages);
    }
}
