using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Application.Reservations;
using TicketFlow.Application.Waitlist;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>
/// Waitlist API + the offer flow. RabbitMQ is disabled in tests, so the worker's consumer is simulated by calling
/// the same Application handlers it calls (ResolveWaitlistOffer + MakeWaitlistOffers).
/// </summary>
public class WaitlistTests(ApiFactory factory)
{
    [Fact]
    public async Task Join_WhenSeatsAreStillAvailable_Returns409()
    {
        var map = await CreateEventAsync(factory, seats: 2);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.PostAsJsonAsync(WaitlistUrl(map.Id), new JoinWaitlistRequest(1), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Join_WithInvalidSeatCount_Returns400()
    {
        var map = await CreateEventAsync(factory, seats: 1);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.PostAsJsonAsync(WaitlistUrl(map.Id), new JoinWaitlistRequest(WaitlistEntry.MaxRequestedSeats + 1), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Join_WithoutToken_Returns401()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(WaitlistUrl(Guid.NewGuid()), new JoinWaitlistRequest(1), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task JoinPositionAndLeave_FollowFifoOrder()
    {
        var map = await CreateEventAsync(factory, seats: 2);
        using var holder = await factory.CreateAuthenticatedClientAsync();
        await ReserveAsync(holder, map.Id, map.Seats);
        using var first = await factory.CreateAuthenticatedClientAsync();
        using var second = await factory.CreateAuthenticatedClientAsync();

        var joined = await first.PostAsJsonAsync(WaitlistUrl(map.Id), new JoinWaitlistRequest(2), Ct);
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        Assert.Equal(1, (await joined.ReadAsync<WaitlistEntryDto>()).Position);
        await JoinAsync(second, map.Id, 1);

        var duplicate = await first.PostAsJsonAsync(WaitlistUrl(map.Id), new JoinWaitlistRequest(1), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var secondEntry = await GetMyEntryAsync(second, map.Id);
        Assert.Equal(WaitlistStatus.Waiting, secondEntry!.Status);
        Assert.Equal(2, secondEntry.Position);
        Assert.Equal(2, secondEntry.WaitingCount);

        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync(WaitlistUrl(map.Id), Ct)).StatusCode);
        Assert.Null(await GetMyEntryAsync(first, map.Id));
        Assert.Equal(1, (await GetMyEntryAsync(second, map.Id))!.Position);

        // After leaving, the user may join again (the unique index only covers active entries) - at the back of the queue.
        var rejoined = await first.PostAsJsonAsync(WaitlistUrl(map.Id), new JoinWaitlistRequest(1), Ct);
        Assert.Equal(2, (await rejoined.ReadAsync<WaitlistEntryDto>()).Position);
    }

    [Fact]
    public async Task ReleasedSeats_AreOfferedToFirstInLine_AndPassedOnWhenTheOfferExpires()
    {
        var map = await CreateEventAsync(factory, seats: 3);
        using var holderA = await factory.CreateAuthenticatedClientAsync();
        using var holderB = await factory.CreateAuthenticatedClientAsync();
        var reservationA = await ReserveAsync(holderA, map.Id, map.Seats.Take(2));
        await ReserveAsync(holderB, map.Id, map.Seats.Skip(2));

        using var wantsTwo = await factory.CreateAuthenticatedClientAsync();
        using var wantsOneFirst = await factory.CreateAuthenticatedClientAsync();
        using var wantsOneSecond = await factory.CreateAuthenticatedClientAsync();
        await JoinAsync(wantsTwo, map.Id, 2);
        await JoinAsync(wantsOneFirst, map.Id, 1);
        await JoinAsync(wantsOneSecond, map.Id, 1);

        // A's hold runs out -> 2 seats released -> the first person in line (who wants exactly 2) gets them.
        Assert.Equal(1, await ExpireAndProcessReleaseAsync(reservationA.Id, map.Id));

        var offer = await GetMyEntryAsync(wantsTwo, map.Id);
        Assert.Equal(WaitlistStatus.Offered, offer!.Status);
        Assert.Null(offer.Position);
        var offered = Assert.Single(await wantsTwo.GetFromJsonAsync<List<ReservationDto>>("/api/reservations/mine", ApiFactory.Json, Ct) ?? []);
        Assert.Equal(offer.OfferedReservationId, offered.Id);
        Assert.Equal(ReservationStatus.Pending, offered.Status);
        Assert.True(offered.FromWaitlist);
        Assert.Equal(reservationA.Items.Select(i => i.SeatId).Order(), offered.Items.Select(i => i.SeatId).Order());
        Assert.Equal(1, (await GetMyEntryAsync(wantsOneFirst, map.Id))!.Position);

        // Offered seats are Held - nobody can buy them directly in the meantime.
        Assert.DoesNotContain(await GetSeatsAsync(map.Id), s => s.Status == SeatStatus.Available);

        // The offer is ignored -> it expires -> entry Expired, seats go to the next two people in line.
        Assert.Equal(2, await ExpireAndProcessReleaseAsync(offered.Id, map.Id));

        Assert.Null(await GetMyEntryAsync(wantsTwo, map.Id));
        Assert.Equal(WaitlistStatus.Expired, await factory.WithDbAsync(db =>
            db.WaitlistEntries.Where(w => w.OfferedReservationId == offered.Id).Select(w => w.Status).SingleAsync(Ct)));
        Assert.Equal(WaitlistStatus.Offered, (await GetMyEntryAsync(wantsOneFirst, map.Id))!.Status);
        Assert.Equal(WaitlistStatus.Offered, (await GetMyEntryAsync(wantsOneSecond, map.Id))!.Status);

        // Payload is jsonb (no LIKE in PostgreSQL), so filter the few matching rows in memory.
        var offerPayloads = await factory.WithDbAsync(db => db.OutboxMessages
            .Where(m => m.RoutingKey == "waitlist.offer-made.v1").Select(m => m.Payload).ToListAsync(Ct));
        Assert.Equal(1, offerPayloads.Count(p => p.Contains(offered.Id.ToString(), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ReleaseMissedByTheOfferRun_IsFoundByTheSweep_AndOffered()
    {
        var map = await CreateEventAsync(factory, seats: 1);
        using var holder = await factory.CreateAuthenticatedClientAsync();
        var reservation = await ReserveAsync(holder, map.Id, map.Seats);
        using var waiting = await factory.CreateAuthenticatedClientAsync();
        await JoinAsync(waiting, map.Id, 1);
        Assert.DoesNotContain(map.Id, await EventsWithMissedOffersAsync());

        // The seat is released, but the offer run never sees the entry (the join raced it): nothing is offered.
        await ExpireAsync(reservation.Id);
        await ResolveAsync(reservation.Id);
        Assert.Equal(WaitlistStatus.Waiting, (await GetMyEntryAsync(waiting, map.Id))!.Status);
        Assert.Contains(map.Id, await EventsWithMissedOffersAsync());

        // What WaitlistSweepService does for every event it finds.
        Assert.Equal(1, await MakeOffersAsync(map.Id));
        Assert.Equal(WaitlistStatus.Offered, (await GetMyEntryAsync(waiting, map.Id))!.Status);
        Assert.DoesNotContain(map.Id, await EventsWithMissedOffersAsync());
    }

    [Fact]
    public async Task ConfirmingAnOffer_FulfilsTheEntry_AndResolveIsIdempotent()
    {
        var map = await CreateEventAsync(factory, seats: 1);
        using var holder = await factory.CreateAuthenticatedClientAsync();
        var held = await ReserveAsync(holder, map.Id, map.Seats);
        using var waiting = await factory.CreateAuthenticatedClientAsync();
        await JoinAsync(waiting, map.Id, 1);
        await ExpireAndProcessReleaseAsync(held.Id, map.Id);
        var offer = (await GetMyEntryAsync(waiting, map.Id))!;

        var leave = await waiting.DeleteAsync(WaitlistUrl(map.Id), Ct);
        Assert.Equal(HttpStatusCode.Conflict, leave.StatusCode); // decline = cancel the reservation, not leave

        var confirm = await waiting.PostAsync($"/api/reservations/{offer.OfferedReservationId}/confirm", null, Ct);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.True((await confirm.ReadAsync<ReservationDto>()).FromWaitlist);

        Assert.True(await ResolveAsync(offer.OfferedReservationId!.Value));
        Assert.False(await ResolveAsync(offer.OfferedReservationId!.Value)); // redelivered message: no-op

        var status = await factory.WithDbAsync(db => db.WaitlistEntries.Where(w => w.Id == offer.Id).Select(w => w.Status).SingleAsync(Ct));
        Assert.Equal(WaitlistStatus.Fulfilled, status);
    }

    [Fact]
    public async Task ConcurrentOfferRuns_NeverOfferTheSameSeatOrEntryTwice()
    {
        const int seatCount = 4;
        const int waiters = 7;
        const int replicas = 4;

        var map = await CreateEventAsync(factory, seats: seatCount);
        using var holder = await factory.CreateAuthenticatedClientAsync();
        var held = await ReserveAsync(holder, map.Id, map.Seats);

        var clients = new List<HttpClient>();
        for (var i = 0; i < waiters; i++)
        {
            var client = await factory.CreateAuthenticatedClientAsync();
            await JoinAsync(client, map.Id, 1);
            clients.Add(client);
        }

        await ExpireAsync(held.Id);

        // Several worker replicas handle releases for the same event at the same moment.
        var results = await Task.WhenAll(Enumerable.Range(0, replicas).Select(_ => Task.Run(() => MakeOffersAsync(map.Id), Ct)));

        Assert.Equal(seatCount, results.Sum());
        var (entries, pending) = await factory.WithDbAsync(async db => (
            await db.WaitlistEntries.AsNoTracking().Where(w => w.EventId == map.Id).OrderBy(w => w.JoinedAt).ToListAsync(Ct),
            await db.Reservations.AsNoTracking().Where(r => r.EventId == map.Id && r.Status == ReservationStatus.Pending).ToListAsync(Ct)));

        var offeredEntries = entries.Where(e => e.Status == WaitlistStatus.Offered).ToList();
        Assert.Equal(seatCount, offeredEntries.Count);
        Assert.Equal(entries.Take(seatCount).Select(e => e.Id), offeredEntries.Select(e => e.Id)); // FIFO kept under contention
        Assert.Equal(seatCount, pending.Count);
        Assert.Equal(seatCount, pending.SelectMany(r => r.SeatIds).Distinct().Count());
        Assert.Equal(offeredEntries.Select(e => e.OfferedReservationId!.Value).Order(), pending.Select(r => r.Id).Order());
        Assert.All(entries.Skip(seatCount), e => Assert.Equal(WaitlistStatus.Waiting, e.Status));

        foreach (var client in clients)
        {
            client.Dispose();
        }
    }

    private static string WaitlistUrl(Guid eventId) => $"/api/events/{eventId}/waitlist";

    private static async Task<ReservationDto> ReserveAsync(HttpClient client, Guid eventId, IEnumerable<SeatDto> seats)
    {
        var response = await client.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(eventId, [.. seats.Select(s => s.Id)]), Ct);
        response.EnsureSuccessStatusCode();
        return await response.ReadAsync<ReservationDto>();
    }

    private static async Task JoinAsync(HttpClient client, Guid eventId, int seats) =>
        (await client.PostAsJsonAsync(WaitlistUrl(eventId), new JoinWaitlistRequest(seats), Ct)).EnsureSuccessStatusCode();

    private static async Task<WaitlistEntryDto?> GetMyEntryAsync(HttpClient client, Guid eventId)
    {
        var response = await client.GetAsync($"{WaitlistUrl(eventId)}/me", Ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.ReadAsync<WaitlistEntryDto>();
    }

    private async Task<IReadOnlyList<SeatDto>> GetSeatsAsync(Guid eventId) =>
        (await factory.CreateClient().GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct))!.Seats;

    private async Task ExpireAsync(Guid reservationId)
    {
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE reservations SET "ExpiresAt" = now() - interval '1 minute' WHERE "Id" = {reservationId}""", Ct));

        await using var scope = factory.Services.CreateAsyncScope();
        var expired = await scope.ServiceProvider.GetRequiredService<ICommandHandler<ExpireReservationCommand, bool>>()
            .Handle(new ExpireReservationCommand(reservationId), Ct);
        Assert.True(expired.Value);
    }

    /// <summary>What WaitlistOfferConsumer does for ReservationExpiredV1.</summary>
    private async Task<int> ExpireAndProcessReleaseAsync(Guid reservationId, Guid eventId)
    {
        await ExpireAsync(reservationId);
        await ResolveAsync(reservationId);
        return await MakeOffersAsync(eventId);
    }

    private async Task<bool> ResolveAsync(Guid reservationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandHandler<ResolveWaitlistOfferCommand, bool>>()
            .Handle(new ResolveWaitlistOfferCommand(reservationId), Ct);
        return result.Value;
    }

    private async Task<IReadOnlyList<Guid>> EventsWithMissedOffersAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IQueryHandler<GetEventsWithMissedOffersQuery, IReadOnlyList<Guid>>>()
            .Handle(new GetEventsWithMissedOffersQuery(BatchSize: 10_000), Ct);
        return result.Value;
    }

    private async Task<int> MakeOffersAsync(Guid eventId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandHandler<MakeWaitlistOffersCommand, int>>()
            .Handle(new MakeWaitlistOffersCommand(eventId), Ct);
        return result.Value;
    }
}
