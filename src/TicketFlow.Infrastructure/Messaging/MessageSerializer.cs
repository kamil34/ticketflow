using System.Text.Json;
using TicketFlow.Contracts;

namespace TicketFlow.Infrastructure.Messaging;

public static class MessageSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize(IntegrationEvent message) => JsonSerializer.Serialize(message, message.GetType(), Options);

    public static IntegrationEvent? Deserialize(ReadOnlySpan<byte> body, Type type) =>
        JsonSerializer.Deserialize(body, type, Options) as IntegrationEvent;
}
