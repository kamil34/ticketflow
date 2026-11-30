using RabbitMQ.Client;
using TicketFlow.Contracts;

namespace TicketFlow.Infrastructure.Messaging;

public interface IMessagePublisher
{
    Task PublishAsync(
        string routingKey, Guid messageId, ReadOnlyMemory<byte> body, IDictionary<string, object?>? headers, CancellationToken cancellationToken);
}

/// <summary>
/// Publishes with publisher confirms enabled: BasicPublishAsync completes only after the broker
/// has persisted the message, so the outbox row is marked as processed only when it is safe.
/// </summary>
internal sealed class RabbitMqPublisher(RabbitMqConnection connection, TimeProvider clock) : IMessagePublisher, IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1); // IChannel is not thread-safe for publishing
    private IChannel? _channel;

    public async Task PublishAsync(
        string routingKey, Guid messageId, ReadOnlyMemory<byte> body, IDictionary<string, object?>? headers, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var channel = await GetChannelAsync(cancellationToken);
            var properties = new BasicProperties
            {
                MessageId = messageId.ToString(),
                Type = routingKey,
                ContentType = "application/json",
                DeliveryMode = DeliveryModes.Persistent,
                Timestamp = new AmqpTimestamp(clock.GetUtcNow().ToUnixTimeSeconds()),
                Headers = headers,
            };

            await channel.BasicPublishAsync(
                MessageTopology.EventsExchange, routingKey, mandatory: false, properties, body, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        var conn = await connection.GetAsync(cancellationToken);

        // While the connection is being recovered, keep the channel - the library will reopen it.
        // Only a channel closed on its own (channel-level error, connection still fine) is replaced.
        if (_channel is not null && (_channel.IsOpen || !conn.IsOpen))
        {
            return _channel;
        }

        if (_channel is not null)
        {
            await _channel.DisposeAsync();
        }

        _channel = await conn.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await RabbitMqTopology.DeclareAsync(_channel, cancellationToken, connection.Options.EffectiveRetryDelays);
        return _channel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
        }

        _lock.Dispose();
    }
}
