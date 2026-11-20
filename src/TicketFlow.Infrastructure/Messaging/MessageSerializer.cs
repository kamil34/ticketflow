using System.Text.Json;
using TicketFlow.Contracts;

namespace TicketFlow.Infrastructure.Messaging;

public static class MessageSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize(IntegrationEvent message) => JsonSerializer.Serialize(message, message.GetType(), Options);

    public static IntegrationEvent? Deserialize(ReadOnlySpan<byte> body, Type type) =>
        JsonSerializer.Deserialize(body, type, Options) as IntegrationEvent;

    /// <summary>Null for a body that is not valid JSON for the type - the consumer dead-letters it instead of crashing.</summary>
    public static IntegrationEvent? TryDeserialize(ReadOnlySpan<byte> body, Type type)
    {
        try
        {
            return Deserialize(body, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
