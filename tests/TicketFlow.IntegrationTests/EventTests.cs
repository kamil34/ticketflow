using System.Net;
using System.Net.Http.Json;
using TicketFlow.Application.Events;
using TicketFlow.Domain.Events;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class EventTests(ApiFactory factory)
{
    [Fact]
    public async Task GetEvents_Anonymous_ReturnsSeededEvents()
    {
        var page = await factory.CreateClient().GetEventsAsync();

        Assert.NotNull(page);
        Assert.True(page.TotalCount >= 3);
        Assert.All(page.Items, e => Assert.True(e.AvailableSeats <= e.TotalSeats));
    }

    [Fact]
    public async Task GetEvents_WithSearch_FiltersCaseInsensitively()
    {
        var page = await factory.CreateClient().GetEventsAsync("?search=STAND-UP");

        Assert.NotNull(page);
        Assert.Single(page.Items);
    }

    [Theory]
    [InlineData("%")]
    [InlineData("_")]
    public async Task GetEvents_WildcardCharactersInSearch_AreMatchedLiterally(string search)
    {
        var page = await factory.CreateClient().GetEventsAsync($"?search={Uri.EscapeDataString(search)}");

        Assert.NotNull(page);
        Assert.Empty(page.Items); // no event title or venue contains % or _
    }

    [Fact]
    public async Task GetEvents_PageOutOfRange_Returns400()
    {
        var response = await factory.CreateClient().GetAsync("/api/events?page=50000000", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateEvent_TitleWithLineBreak_Returns400()
    {
        using var admin = await factory.CreateAdminClientAsync();
        var command = new CreateEventCommand("Line\r\nBreak", "Hall", DateTimeOffset.UtcNow.AddDays(1), [new SeatRowDefinition("A", 1, 1)]);

        var response = await admin.PostAsJsonAsync("/api/events", command, ApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("control characters", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task CreateEvent_AsCustomer_Returns403()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        var command = new CreateEventCommand("Nope", "Nowhere", DateTimeOffset.UtcNow.AddDays(1), [new SeatRowDefinition("A", 1, 1)]);

        var response = await client.PostAsJsonAsync("/api/events", command, ApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CreateEvent_AsAdmin_CreatesSeatMap()
    {
        var map = await CreateEventAsync(factory, seats: 12);

        Assert.Equal(12, map.Seats.Count);
        Assert.All(map.Seats, s => Assert.Equal(SeatStatus.Available, s.Status));
    }
}
