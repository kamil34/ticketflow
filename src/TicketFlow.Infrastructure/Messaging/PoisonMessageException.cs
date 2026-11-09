namespace TicketFlow.Infrastructure.Messaging;

/// <summary>
/// Thrown by a handler when a message can never be processed successfully (business rule violation,
/// missing data). The consumer dead-letters it immediately instead of wasting retries.
/// </summary>
public sealed class PoisonMessageException(string message) : Exception(message);
