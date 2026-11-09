using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Reservations;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class ReservationTests(ApiFactory factory)
{
    [Fact]
    public async Task Reserve_WithoutToken_Returns401()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(Guid.NewGuid(), [Guid.NewGuid()]), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Reserve_WithNoSeats_Returns400()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(Guid.NewGuid(), []), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Reserve_HoldsSeats_AndWritesOutboxMessageInSameTransaction()
    {
        var map = await CreateEventAsync(factory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var seatIds = map.Seats.Take(2).Select(s => s.Id).ToList();

        var response = await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, seatIds), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var reservation = await response.ReadAsync<ReservationDto>();
        Assert.Equal(ReservationStatus.Pending, reservation.Status);
        Assert.Equal(100m, reservation.TotalPrice);

        var (heldSeats, outboxCount) = await factory.WithDbAsync(async db => (
            await db.Seats.CountAsync(s => seatIds.Contains(s.Id) && s.Status == SeatStatus.Held, Ct),
            (await db.OutboxMessages.Where(m => m.RoutingKey == "reservation.created.v1").Select(m => m.Payload).ToListAsync(Ct))
                .Count(payload => payload.Contains(reservation.Id.ToString(), StringComparison.Ordinal))));
        Assert.Equal(2, heldSeats);
        Assert.Equal(1, outboxCount);
    }

    [Fact]
    public async Task Reserve_SameSeatConcurrently_ExactlyOneUserWins()
    {
        var map = await CreateEventAsync(factory);
        var seatId = map.Seats[0].Id;
        const int contenders = 8;

        var clients = await Task.WhenAll(Enumerable.Range(0, contenders).Select(_ => factory.CreateAuthenticatedClientAsync()));
        var responses = await Task.WhenAll(clients.Select(c =>
            c.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, [seatId]), Ct)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(contenders - 1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        foreach (var client in clients)
        {
            client.Dispose();
        }
    }

    [Fact]
    public async Task Confirm_PendingReservation_SellsSeats()
    {
        var map = await CreateEventAsync(factory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var created = await (await client.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(map.Id, [map.Seats[3].Id]), Ct)).ReadAsync<ReservationDto>();

        var response = await client.PostAsync($"/api/reservations/{created.Id}/confirm", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ReservationStatus.Confirmed, (await response.ReadAsync<ReservationDto>()).Status);
        var seats = await client.GetFromJsonAsync<Application.Events.EventSeatMapDto>($"/api/events/{map.Id}/seats", ApiFactory.Json, Ct);
        Assert.Equal(SeatStatus.Sold, seats!.Seats.Single(s => s.Id == map.Seats[3].Id).Status);
    }

    [Fact]
    public async Task Cancel_ReleasesSeats_SoAnotherUserCanReserveThem()
    {
        var map = await CreateEventAsync(factory);
        var seatId = map.Seats[5].Id;
        using var first = await factory.CreateAuthenticatedClientAsync();
        using var second = await factory.CreateAuthenticatedClientAsync();
        var reservation = await (await first.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(map.Id, [seatId]), Ct)).ReadAsync<ReservationDto>();

        await first.PostAsync($"/api/reservations/{reservation.Id}/cancel", null, Ct);
        var retry = await second.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, [seatId]), Ct);

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
    }

    [Fact]
    public async Task Confirm_SomeoneElsesReservation_Returns404()
    {
        var map = await CreateEventAsync(factory);
        using var owner = await factory.CreateAuthenticatedClientAsync();
        using var intruder = await factory.CreateAuthenticatedClientAsync();
        var reservation = await (await owner.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(map.Id, [map.Seats[1].Id]), Ct)).ReadAsync<ReservationDto>();

        var response = await intruder.PostAsync($"/api/reservations/{reservation.Id}/confirm", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Reserve_WithMissingSeatIds_Returns400NotServerError()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.PostAsJsonAsync("/api/reservations", new { eventId = Guid.NewGuid() }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Reserve_SameUserInParallelTabs_OnlyOnePendingReservationIsCreated()
    {
        var map = await CreateEventAsync(factory);
        using var client = await factory.CreateAuthenticatedClientAsync();

        // Different seats, same user: only the partial unique index can stop this race.
        var responses = await Task.WhenAll(map.Seats.Take(5).Select(seat =>
            client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, [seat.Id]), Ct)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    }
}
