namespace TicketFlow.Infrastructure.Messaging;

/// <summary>
/// Inbox row: message X has been handled by consumer Y. Makes database side effects effectively-once.
/// Side effects outside the database (e.g. sending an e-mail) remain at-least-once: if the commit fails
/// after the e-mail was sent, a redelivery sends it again. That trade-off is accepted here.
/// </summary>
internal sealed class ProcessedMessage
{
    public Guid MessageId { get; init; }
    public required string Consumer { get; init; }
    public DateTimeOffset ProcessedAt { get; init; }
}
