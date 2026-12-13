using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExplicitTransaction_CountsOnCommitOnly(bool commit)
    {
        var map = await CreateEventAsync(_factory, seats: 1, price: commit ? 71.31m : 71.32m); // the listener sees the whole process, so a price no other test uses
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var seat = map.Seats[0];
        var dto = await (await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, [seat.Id]), Ct)).ReadAsync<ReservationDto>();

        await _factory.WithDbAsync(async db =>
        {
            await using (var transaction = await db.BeginTransactionAsync(Ct))
            {
                var reservation = await db.Reservations.Include(r => r.Items).SingleAsync(r => r.Id == dto.Id, Ct);
                var seats = await db.Seats.Where(s => s.Id == seat.Id).ToListAsync(Ct);
                Assert.True(reservation.Confirm(seats, DateTimeOffset.UtcNow).IsSuccess);
                await db.SaveChangesAsync(Ct);
                Assert.Equal(0, RevenueOf(seat.Price)); // saved, but a later step may still fail

                if (commit)
                {
                    await transaction.CommitAsync(Ct);
                }
                else
                {
                    await transaction.RollbackAsync(Ct);
                }
            }

            // The next transaction on the same context must not count the first one's leftovers (again).
            await using var next = await db.BeginTransactionAsync(Ct);
            await next.CommitAsync(Ct);
            return true;
        });

        Assert.Equal(commit ? 1 : 0, RevenueOf(seat.Price));
    }

    private int RevenueOf(decimal price) =>
        _measurements.Count(m => m.Name == "ticketflow.revenue" && m.Value == (double)price);
}
