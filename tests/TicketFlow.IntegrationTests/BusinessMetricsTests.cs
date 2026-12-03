using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using TicketFlow.Application.Reservations;
using TicketFlow.Infrastructure.Telemetry;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>The counters move with real requests through the API.</summary>
public sealed class BusinessMetricsTests : IDisposable
{
    private readonly ApiFactory _factory;
    private readonly MeterListener _listener = new();
    private readonly ConcurrentBag<(string Name, double Value, string? Status)> _measurements = [];

    public BusinessMetricsTests(ApiFactory factory)
    {
        _factory = factory;
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == BusinessMetrics.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Add(i.Name, v, tags));
        _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Add(i.Name, v, tags));
        _listener.Start();
    }

    public void Dispose() => _listener.Dispose();

    private void Add(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        string? status = null;
        foreach (var tag in tags)
        {
            if (tag.Key == "status")
            {
                status = tag.Value as string;
            }
        }

        _measurements.Add((name, value, status));
    }

    [Fact]
    public async Task ReserveAndPay_CountTheReservationAndTheRevenue()
    {
        var map = await CreateEventAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var seat = map.Seats[0];

        var reservation = await (await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, [seat.Id]), Ct)).ReadAsync<ReservationDto>();
        (await client.PostAsync($"/api/reservations/{reservation.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();

        Assert.Contains(_measurements, m => m is { Name: "ticketflow.reservations", Status: "created" });
        Assert.Contains(_measurements, m => m is { Name: "ticketflow.reservations", Status: "confirmed" });
        Assert.Contains(_measurements, m => m.Name == "ticketflow.revenue" && m.Value == (double)seat.Price);
    }
}
