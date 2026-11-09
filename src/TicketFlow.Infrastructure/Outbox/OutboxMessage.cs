namespace TicketFlow.Infrastructure.Outbox;

/// <summary>
/// Transactional Outbox: integration events are stored in the same transaction as the business change,
/// then relayed to RabbitMQ by <see cref="OutboxProcessor"/>. No "saved to DB but message lost" (or vice versa).
/// </summary>
internal sealed class OutboxMessage
{
    public Guid Id { get; init; }
    public required string RoutingKey { get; init; }
    public required string Payload { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }

    /// <summary>W3C trace context of the operation that produced the event, continued by the relay.</summary>
    public string? TraceParent { get; init; }
    public string? TraceState { get; init; }
}
