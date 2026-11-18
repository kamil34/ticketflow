using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Events;
using TicketFlow.Domain.Events;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>
/// Runs alone: other test classes create events, and every creation invalidates the cached list,
/// which would make "served from cache" assertions flaky.
/// </summary>
[CollectionDefinition(nameof(EventCacheCollection), DisableParallelization = true)]
public sealed class EventCacheCollection;

[Collection(nameof(EventCacheCollection))]
public class EventCacheTests(ApiFactory factory)
{
    private const string Page = "?pageSize=100";

    [Fact]
    public async Task GetEvents_ServedFromCache_UntilAdminCreatesEvent()
    {
        var client = factory.CreateClient();
        var eventId = await CreateSoonEventAsync("Cache probe");
        var warm = await client.GetEventsAsync(Page); // fills the cache
        Assert.Contains(warm!.Items, e => e.Id == eventId);

        // Change the row behind the cache's back.
        await factory.WithDbAsync(db => db.Events.Where(e => e.Id == eventId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Title, "Renamed in DB"), Ct));

        var cached = await client.GetEventsAsync(Page);
        Assert.Equal("Cache probe", cached!.Items.Single(e => e.Id == eventId).Title);

        await CreateSoonEventAsync("Invalidator"); // admin action removes the "events" tag

        var fresh = await client.GetEventsAsync(Page);
        Assert.Equal("Renamed in DB", fresh!.Items.Single(e => e.Id == eventId).Title);
        Assert.Contains(fresh.Items, e => e.Title == "Invalidator");
    }

    [Fact]
    public async Task GetSeatMap_SeatStatusesAreNeverStale()
    {
        var map = await CreateEventAsync(factory, seats: 3);
        var seatId = map.Seats[0].Id;

        await factory.WithDbAsync(db => db.Seats.Where(s => s.Id == seatId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SeatStatus.Sold), Ct));

        var again = await factory.CreateClient().GetFromJsonAsync<EventSeatMapDto>($"/api/events/{map.Id}/seats", ApiFactory.Json, Ct);
        Assert.Equal(SeatStatus.Sold, again!.Seats.Single(s => s.Id == seatId).Status);
    }

    /// <summary>Starts within the hour, so it sorts onto the first page ahead of the seeded and other test events.</summary>
    private async Task<Guid> CreateSoonEventAsync(string title)
    {
        using var admin = await factory.CreateAdminClientAsync();
        var command = new CreateEventCommand(title, "Cache hall", DateTimeOffset.UtcNow.AddMinutes(30), [new SeatRowDefinition("A", 2, 10m)]);
        var response = await admin.PostAsJsonAsync("/api/events", command, ApiFactory.Json, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.ReadAsync<Created>()).Id;
    }

    private sealed record Created(Guid Id);
}
