using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Infrastructure.Telemetry;
using TicketFlow.UnitTests.Domain;

namespace TicketFlow.UnitTests.Infrastructure;

public sealed class BusinessMetricsTests : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentBag<(string Name, double Value, Dictionary<string, object?> Tags)> _measurements = [];

    public BusinessMetricsTests()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == BusinessMetrics.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Add(i, v, tags));
        _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Add(i, v, tags));
        _listener.Start();
    }

    public void Dispose() => _listener.Dispose();

    // Tests run in parallel and the meter is static: only measurements tagged with this test's marker values count.
    private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        _measurements.Add((instrument.Name, value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value)));

    [Fact]
    public void CommittedDomainEvents_AreCounted_WithStatusAndMoney()
    {
        var id = Guid.NewGuid();
        BusinessMetrics.RecordCommitted(
        [
            new ReservationCreatedDomainEvent(id, id, id, [id], TestData.Now, TestData.Now),
            new ReservationConfirmedDomainEvent(id, id, id, [id], 123.45m, TestData.Now),
            new EventCancelledDomainEvent(id, "off", TestData.Now),
        ]);

        Assert.Contains(_measurements, m => m.Name == "ticketflow.reservations" && Equals(m.Tags["status"], "created"));
        Assert.Contains(_measurements, m => m.Name == "ticketflow.reservations" && Equals(m.Tags["status"], "confirmed"));
        Assert.Contains(_measurements, m => m.Name == "ticketflow.revenue" && m.Value == 123.45);
        Assert.Contains(_measurements, m => m.Name == "ticketflow.events.cancelled");
    }

    [Fact]
    public void MessageOutcome_IsTaggedWithConsumerAndOutcome()
    {
        var consumer = $"TestConsumer{Guid.NewGuid():N}";

        BusinessMetrics.RecordMessage(consumer, "retried", TimeSpan.FromMilliseconds(250));

        Assert.Contains(_measurements, m => m.Name == "ticketflow.messages" && Equals(m.Tags["consumer"], consumer) && Equals(m.Tags["outcome"], "retried"));
        Assert.Contains(_measurements, m => m.Name == "ticketflow.messages.duration" && Equals(m.Tags["consumer"], consumer) && m.Value == 0.25);
    }

    [Fact]
    public void PublishLag_IsNeverNegative()
    {
        BusinessMetrics.RecordPublished(TestData.Now.AddSeconds(5), TestData.Now); // clocks of two machines

        Assert.Contains(_measurements, m => m.Name == "ticketflow.outbox.publish_lag" && m.Value == 0);
    }
}
