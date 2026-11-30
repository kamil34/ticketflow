using System.Text;
using RabbitMQ.Client;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.UnitTests.Infrastructure;

public class MessageRetryHeadersTests
{
    [Fact]
    public void FirstDelivery_HasNoRetryAttempt_AndKeepsItsOwnRoutingKey()
    {
        var properties = new BasicProperties();

        Assert.Equal(0, MessageRetryHeaders.ReadAttempt(properties));
        Assert.Equal("tickets.issued.v1", MessageRetryHeaders.ReadRoutingKey(properties, "tickets.issued.v1"));
    }

    [Fact]
    public void ForRetry_CopiesIdAndTraceContext_DropsBrokerHeaders_AndAddsTheRetryHeaders()
    {
        var original = new BasicProperties
        {
            MessageId = "m-1",
            ContentType = "application/json",
            Headers = new Dictionary<string, object?>
            {
                ["traceparent"] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01",
                ["x-death"] = new List<object?>(),
                ["x-first-death-queue"] = Encoding.UTF8.GetBytes("ticketflow.retry.5s"),
            },
        };

        var retry = MessageRetryHeaders.ForRetry(original, "tickets.issued.v1", attempt: 2);

        Assert.Equal("m-1", retry.MessageId);
        Assert.Equal("application/json", retry.ContentType);
        Assert.True(retry.Persistent);
        Assert.Equal(original.Headers["traceparent"], retry.Headers!["traceparent"]);
        Assert.False(retry.Headers.ContainsKey("x-death"));
        Assert.False(retry.Headers.ContainsKey("x-first-death-queue"));
        Assert.Equal(2, MessageRetryHeaders.ReadAttempt(retry));
        Assert.Equal("tickets.issued.v1", MessageRetryHeaders.ReadRoutingKey(retry, "worker.ticket-email"));
    }

    [Fact]
    public void Headers_AsTheBrokerDeliversThem_AreRead()
    {
        // Over the wire AMQP strings arrive as byte arrays and numbers may come back as long.
        var delivered = new BasicProperties
        {
            Headers = new Dictionary<string, object?>
            {
                [MessageRetryHeaders.Attempt] = 3L,
                [MessageRetryHeaders.OriginalRoutingKey] = Encoding.UTF8.GetBytes("reservation.refunded.v1"),
            },
        };

        Assert.Equal(3, MessageRetryHeaders.ReadAttempt(delivered));
        Assert.Equal("reservation.refunded.v1", MessageRetryHeaders.ReadRoutingKey(delivered, "worker.refund-payment"));
    }

    [Theory]
    [InlineData(5_000, "ticketflow.retry.5s")]
    [InlineData(600_000, "ticketflow.retry.600s")]
    [InlineData(1_500, "ticketflow.retry.1500ms")]
    public void RetryTierName_ContainsTheDelay(int milliseconds, string expected)
    {
        Assert.Equal(expected, RabbitMqTopology.RetryTierName(TimeSpan.FromMilliseconds(milliseconds)));
    }

    [Fact]
    public void RetryDelays_DefaultToFourTiers_ButConfiguredOnesReplaceThem()
    {
        Assert.Equal(4, new RabbitMqOptions().EffectiveRetryDelays.Count);
        Assert.Equal([TimeSpan.FromSeconds(1)], new RabbitMqOptions { RetryDelays = [TimeSpan.FromSeconds(1)] }.EffectiveRetryDelays);
    }
}
