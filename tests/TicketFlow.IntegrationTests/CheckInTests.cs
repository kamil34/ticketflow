using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Application.Reservations;
using TicketFlow.Application.Tickets;
using TicketFlow.Domain.Events;
using TicketFlow.Infrastructure.Persistence;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class CheckInTests(ApiFactory factory)
{
    [Fact]
    public async Task CheckIn_ValidTicket_Returns200WithSeatHolderAndEvent_AndUpdatesCounter()
    {
        var eventId = await CreateEventStartingSoonAsync();
        var tickets = await BuyTicketsAsync(eventId, seats: 2);
        using var gate = await CreateStaffClientAsync();

        var response = await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(tickets[0].QrToken, eventId), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.ReadAsync<CheckInResultDto>();
        Assert.Equal(tickets[0].Id, result.TicketId);
        Assert.Equal(tickets[0].SeatLabel, result.SeatLabel);
        Assert.Equal("Test User", result.HolderName);
        Assert.Equal(eventId, result.EventId);

        var stats = await gate.GetFromJsonAsync<CheckInStatsDto>($"/api/events/{eventId}/check-in-stats", ApiFactory.Json, Ct);
        Assert.Equal(new CheckInStatsDto(eventId, CheckedIn: 1, Total: 2), stats);
    }

    [Fact]
    public async Task CheckIn_SameTicketTwice_Returns409WithTimeOfFirstEntry()
    {
        var eventId = await CreateEventStartingSoonAsync();
        var ticket = (await BuyTicketsAsync(eventId))[0];
        using var gate = await CreateStaffClientAsync();
        var first = await (await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, eventId), Ct))
            .ReadAsync<CheckInResultDto>();

        var second = await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, eventId), Ct);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var problem = await second.ReadAsync<JsonElement>();
        Assert.Equal("Ticket.AlreadyCheckedIn", problem.GetProperty("code").GetString());
        Assert.Equal(first.CheckedInAt, problem.GetProperty("checkedInAt").GetDateTimeOffset(), TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task CheckIn_SameTicketAtSeveralGatesSimultaneously_ExactlyOneIsAdmitted()
    {
        var eventId = await CreateEventStartingSoonAsync();
        var ticket = (await BuyTicketsAsync(eventId))[0];
        const int gates = 8;
        var clients = await Task.WhenAll(Enumerable.Range(0, gates).Select(_ => CreateStaffClientAsync()));

        var responses = await Task.WhenAll(clients.Select(c =>
            c.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, eventId), Ct)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(gates - 1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var checkedIn = await factory.WithDbAsync(db => db.Tickets.CountAsync(t => t.Id == ticket.Id && t.CheckedInAt != null, Ct));
        Assert.Equal(1, checkedIn);

        foreach (var client in clients)
        {
            client.Dispose();
        }
    }

    [Fact]
    public async Task CheckIn_TamperedToken_Returns400()
    {
        var eventId = await CreateEventStartingSoonAsync();
        var token = (await BuyTicketsAsync(eventId))[0].QrToken;
        var tampered = string.Concat(token[..5], token[5] == 'A' ? 'B' : 'A', token[6..]);
        using var gate = await CreateStaffClientAsync();

        var response = await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(tampered, eventId), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Ticket.InvalidToken", (await response.ReadAsync<JsonElement>()).GetProperty("code").GetString());
        var checkedIn = await factory.WithDbAsync(db => db.Tickets.CountAsync(t => t.EventId == eventId && t.CheckedInAt != null, Ct));
        Assert.Equal(0, checkedIn);
    }

    [Fact]
    public async Task CheckIn_TicketForAnotherEvent_Returns409WrongEvent()
    {
        var eventId = await CreateEventStartingSoonAsync();
        var otherEventId = await CreateEventStartingSoonAsync();
        var ticket = (await BuyTicketsAsync(eventId))[0];
        using var gate = await CreateStaffClientAsync();

        var response = await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, otherEventId), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Ticket.WrongEvent", (await response.ReadAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task CheckIn_DaysBeforeEvent_Returns409NotOpenYet()
    {
        var map = await CreateEventAsync(factory); // starts in 7 days
        var ticket = (await BuyTicketsAsync(map.Id))[0];
        using var gate = await CreateStaffClientAsync();

        var response = await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, map.Id), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Ticket.CheckInNotOpen", (await response.ReadAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task CheckIn_AsCustomer_Returns403()
    {
        using var customer = await factory.CreateAuthenticatedClientAsync();

        var checkIn = await customer.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand("x.y", Guid.NewGuid()), Ct);
        var stats = await customer.GetAsync($"/api/events/{Guid.NewGuid()}/check-in-stats", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, checkIn.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, stats.StatusCode);
    }

    [Fact]
    public async Task CheckIn_Anonymous_Returns401()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(
            "/api/check-in", new CheckInTicketCommand("x.y", Guid.NewGuid()), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CheckInEvents_IncludesEventWithOpenGate()
    {
        var eventId = await CreateEventStartingSoonAsync();
        using var gate = await CreateStaffClientAsync();

        var events = await gate.GetFromJsonAsync<List<CheckInEventDto>>("/api/check-in/events", ApiFactory.Json, Ct);

        Assert.True(events!.Single(e => e.Id == eventId).IsOpen);
    }

    private Task<HttpClient> CreateStaffClientAsync() =>
        factory.CreateAuthenticatedClientAsync(DbSeeder.StaffEmail, DbSeeder.StaffPassword);

    /// <summary>Event inside the check-in window (events cannot be created in the past, so it starts shortly).</summary>
    private async Task<Guid> CreateEventStartingSoonAsync()
    {
        using var admin = await factory.CreateAdminClientAsync();
        var command = new CreateEventCommand(
            $"Gate test {Guid.NewGuid():N}", "Test venue", DateTimeOffset.UtcNow.AddHours(1), [new SeatRowDefinition("A", 10, 50m)]);
        var created = await admin.PostAsJsonAsync("/api/events", command, ApiFactory.Json, Ct);
        created.EnsureSuccessStatusCode();
        return (await created.ReadAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Reserve + pay through the API, then issue tickets by invoking the handler the worker would run
    /// on ReservationConfirmed (RabbitMQ and the worker are not part of this test host).
    /// </summary>
    private async Task<IReadOnlyList<TicketDto>> BuyTicketsAsync(Guid eventId, int seats = 1)
    {
        using var customer = await factory.CreateAuthenticatedClientAsync();
        var map = await customer.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);
        var reservation = await (await customer.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(eventId, [.. map!.Seats.Take(seats).Select(s => s.Id)]), Ct))
            .ReadAsync<ReservationDto>();
        (await customer.PostAsync($"/api/reservations/{reservation.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var issued = await scope.ServiceProvider
                .GetRequiredService<ICommandHandler<IssueTicketsCommand, int>>()
                .Handle(new IssueTicketsCommand(reservation.Id), Ct);
            Assert.Equal(seats, issued.Value);
        }

        return (await customer.GetFromJsonAsync<List<TicketDto>>(
            $"/api/reservations/{reservation.Id}/tickets", ApiFactory.Json, Ct))!;
    }
}
