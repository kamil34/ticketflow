using System.Text;
using RabbitMQ.Client;

namespace TicketFlow.Infrastructure.Messaging;

/// <summary>
/// Headers of a delayed retry. A retried message comes back to its queue through the default exchange, so its
/// routing key is then the queue name - the event's own routing key (which tells the consumer the message type)
/// travels in <see cref="OriginalRoutingKey"/>.
/// </summary>
public static class MessageRetryHeaders
{
    public const string Attempt = "x-retry-attempt";
    public const string OriginalRoutingKey = "x-original-routing-key";

    /// <summary>How many delayed retries the message has had (0 for the first delivery).</summary>
    public static int ReadAttempt(IReadOnlyBasicProperties properties) =>
        properties.Headers?.TryGetValue(Attempt, out var value) == true
            ? value switch
            {
                int i => i,
                long l => (int)l,
                byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
                _ => 0,
            }
            : 0;

    /// <summary>The event's routing key: from the retry header if present, otherwise the delivery's own.</summary>
    public static string ReadRoutingKey(IReadOnlyBasicProperties properties, string deliveryRoutingKey) =>
        properties.Headers?.TryGetValue(OriginalRoutingKey, out var value) == true
            ? value switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes), // AMQP strings arrive as bytes
                string text => text,
                _ => deliveryRoutingKey,
            }
            : deliveryRoutingKey;

    /// <summary>
    /// Properties for the retry copy: same id, content type and trace context, plus the retry headers. Broker-owned
    /// headers (x-death, x-first-death-*, ...) are not copied - the broker maintains them itself.
    /// </summary>
    public static BasicProperties ForRetry(IReadOnlyBasicProperties original, string originalRoutingKey, int attempt)
    {
        var headers = new Dictionary<string, object?>();
        foreach (var (key, value) in original.Headers ?? new Dictionary<string, object?>())
        {
            if (!key.StartsWith("x-", StringComparison.Ordinal))
            {
                headers[key] = value;
            }
        }

        headers[Attempt] = attempt;
        headers[OriginalRoutingKey] = originalRoutingKey;

        return new BasicProperties
        {
            MessageId = original.MessageId,
            ContentType = original.ContentType,
            Type = original.Type,
            Timestamp = original.Timestamp,
            Persistent = true,
            Headers = headers,
        };
    }
}
