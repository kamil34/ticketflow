using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Domain.Reservations;
using TicketFlow.Infrastructure.Outbox;
using TicketFlow.Infrastructure.Persistence;
using TicketFlow.Infrastructure.Telemetry;
using TicketFlow.UnitTests.Domain;

namespace TicketFlow.UnitTests.Infrastructure;

public sealed class TracePropagationTests : IDisposable
{
    private readonly ActivityListener _listener = new()
    {
        ShouldListenTo = source => source.Name == MessagingTelemetry.ActivitySourceName,
        Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    public TracePropagationTests() => ActivitySource.AddActivityListener(_listener);

    public void Dispose() => _listener.Dispose();

    [Fact]
    public void Interceptor_CapturesCurrentTraceContextOnOutboxMessage()
    {
        // The provider never connects: rows are only tracked, not saved.
        using var db = new TicketFlowDbContext(new DbContextOptionsBuilder<TicketFlowDbContext>()
            .UseNpgsql("Host=unused").Options);
        var (@event, seats) = TestData.CreateEvent();
        db.Add(Reservation.Create(Guid.NewGuid(), @event, [seats[0]], TestData.Now, TestData.Hold).Value);

        using var request = StartW3CActivity("POST /reservations");
        request.TraceStateString = "vendor=value";
        DomainEventsToOutboxInterceptor.WriteOutboxMessages(db);

        var message = Assert.Single(db.ChangeTracker.Entries<OutboxMessage>()).Entity;
        Assert.Equal(request.Id, message.TraceParent);
        Assert.Equal("vendor=value", message.TraceState);
    }

    [Fact]
    public void CaptureCurrentContext_WithoutActivity_ReturnsNothing()
    {
        Activity.Current = null;

        Assert.Equal((null, null), MessagingTelemetry.CaptureCurrentContext());
    }

    [Fact]
    public void StartPublish_ContinuesTraceStoredOnOutboxRow()
    {
        string? traceParent;
        ActivityTraceId traceId;
        using (var request = StartW3CActivity("POST /confirm"))
        {
            (traceParent, _) = MessagingTelemetry.CaptureCurrentContext();
            traceId = request.TraceId;
        }

        // The relay runs later, in another process, without an ambient activity.
        Activity.Current = null;
        using var publish = MessagingTelemetry.StartPublish("reservation.confirmed.v1", Guid.NewGuid(), traceParent, null);

        Assert.NotNull(publish);
        Assert.Equal(ActivityKind.Producer, publish.Kind);
        Assert.Equal(traceId, publish.TraceId);
        Assert.Equal("rabbitmq", publish.GetTagItem("messaging.system"));
    }

    [Fact]
    public void InjectAndExtract_OverAmqpHeaders_RoundTripsTraceId()
    {
        using var producer = StartW3CActivity("publish");
        var headers = new Dictionary<string, object?>();
        MessagingTelemetry.InjectContext(producer, headers);

        // RabbitMQ hands string headers back to consumers as byte[].
        var received = headers.ToDictionary(h => h.Key, h => (object?)Encoding.UTF8.GetBytes((string)h.Value!));
        var context = MessagingTelemetry.ExtractContext(received);

        Assert.Equal(producer.TraceId, context.TraceId);
        Assert.Equal(producer.SpanId, context.SpanId);
        Assert.True(context.IsRemote);
    }

    [Fact]
    public void StartProcess_BecomesChildOfPublisherSpan()
    {
        using var producer = StartW3CActivity("publish");
        var headers = new Dictionary<string, object?>();
        MessagingTelemetry.InjectContext(producer, headers);
        Activity.Current = null;

        using var consumer = MessagingTelemetry.StartProcess("ticket-issuance", "reservation.confirmed.v1", "id-1", headers);

        Assert.NotNull(consumer);
        Assert.Equal(ActivityKind.Consumer, consumer.Kind);
        Assert.Equal(producer.TraceId, consumer.TraceId);
        Assert.Equal(producer.SpanId, consumer.ParentSpanId);
        Assert.Equal("id-1", consumer.GetTagItem("messaging.message.id"));
    }

    [Fact]
    public void CreatePublishHeaders_WithoutPublishSpan_ForwardsStoredContext()
    {
        const string traceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

        var headers = MessagingTelemetry.CreatePublishHeaders(null, traceParent, null);

        Assert.Equal(ActivityTraceId.CreateFromString("0af7651916cd43dd8448eb211c80319c"), MessagingTelemetry.ExtractContext(headers).TraceId);
    }

    private static Activity StartW3CActivity(string name) =>
        new Activity(name).SetIdFormat(ActivityIdFormat.W3C).Start();
}
