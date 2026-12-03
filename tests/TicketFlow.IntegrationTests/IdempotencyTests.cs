using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Reservations;
using TicketFlow.Infrastructure.Outbox;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class IdempotencyTests(ApiFactory factory)
{
    [Fact]
    public async Task SameKeyTwice_ReplaysTheFirstResponse_AndCreatesOneReservation()
    {
        var map = await CreateEventAsync(factory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var command = new CreateReservationCommand(map.Id, [map.Seats[0].Id]);
        var key = Guid.NewGuid().ToString();

        var first = await PostAsync(client, command, key);
        var retry = await PostAsync(client, command, key); // e.g. the first response was lost on the way

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode); // not 409 "seat taken" - the same answer
        Assert.True(retry.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(first.Headers.Location, retry.Headers.Location); // a replayed 201 keeps its Location
        var firstId = (await first.ReadAsync<ReservationDto>()).Id;
        Assert.Equal(firstId, (await retry.ReadAsync<ReservationDto>()).Id);
        Assert.Equal(1, await factory.WithDbAsync(db => db.Reservations.CountAsync(r => r.EventId == map.Id, Ct)));
    }

    [Fact]
    public async Task SameKey_WithADifferentRequest_Returns422()
    {
        var map = await CreateEventAsync(factory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var key = Guid.NewGuid().ToString();

        await PostAsync(client, new CreateReservationCommand(map.Id, [map.Seats[0].Id]), key);
        var other = await PostAsync(client, new CreateReservationCommand(map.Id, [map.Seats[1].Id]), key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, other.StatusCode);
        Assert.Contains("Idempotency.KeyReused", await other.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task KeysArePerUser()
    {
        var map = await CreateEventAsync(factory);
        using var alice = await factory.CreateAuthenticatedClientAsync();
        using var bob = await factory.CreateAuthenticatedClientAsync();
        var key = "same-key-" + Guid.NewGuid();

        var forAlice = await PostAsync(alice, new CreateReservationCommand(map.Id, [map.Seats[0].Id]), key);
        var forBob = await PostAsync(bob, new CreateReservationCommand(map.Id, [map.Seats[1].Id]), key);

        Assert.Equal(HttpStatusCode.Created, forAlice.StatusCode);
        Assert.Equal(HttpStatusCode.Created, forBob.StatusCode);
        Assert.False(forBob.Headers.Contains("Idempotent-Replayed"));
    }

    [Fact]
    public async Task ParallelRequests_WithTheSameKey_CreateOneReservation()
    {
        var map = await CreateEventAsync(factory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var command = new CreateReservationCommand(map.Id, [map.Seats[0].Id]);
        var key = Guid.NewGuid().ToString();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostAsync(client, command, key)));

        // One handled it; the others got the stored answer or "still in progress", never a second reservation.
        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        Assert.Equal(1, await factory.WithDbAsync(db => db.Reservations.CountAsync(r => r.EventId == map.Id, Ct)));
    }

    [Fact]
    public async Task WithoutAKey_RequestsBehaveAsBefore()
    {
        var map = await CreateEventAsync(factory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var command = new CreateReservationCommand(map.Id, [map.Seats[0].Id]);

        var first = await client.PostAsJsonAsync("/api/reservations", command, Ct);
        var second = await client.PostAsJsonAsync("/api/reservations", command, Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode); // the seat is taken now
    }

    [Fact]
    public async Task AnAbandonedClaim_CanBeTakenOver_ButARunningOneCannot()
    {
        var userId = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<TicketFlow.Infrastructure.Idempotency.IdempotencyStore>();

        var first = await store.ClaimAsync(userId, "k", "hash", Ct);
        var whileRunning = await store.ClaimAsync(userId, "k", "hash", Ct);
        // The process that claimed it died: no response for longer than the takeover limit.
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE idempotency_keys SET "CreatedAt" = now() - interval '3 minutes' WHERE "UserId" = {userId}""", Ct));
        var afterCrash = await store.ClaimAsync(userId, "k", "hash", Ct);

        Assert.Equal(TicketFlow.Infrastructure.Idempotency.IdempotencyClaim.Claimed, first.Claim);
        Assert.Equal(TicketFlow.Infrastructure.Idempotency.IdempotencyClaim.InProgress, whileRunning.Claim);
        Assert.Equal(TicketFlow.Infrastructure.Idempotency.IdempotencyClaim.Claimed, afterCrash.Claim);
    }

    [Fact]
    public async Task Retention_DeletesKeysOlderThan24Hours()
    {
        Guid userId = Guid.NewGuid(), otherUser = Guid.NewGuid();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO idempotency_keys ("UserId", "Key", "RequestHash", "CreatedAt") VALUES
                ({userId}, 'old', 'h', now() - interval '25 hours'),
                ({otherUser}, 'fresh', 'h', now() - interval '1 hour')
            """, Ct));

        await factory.WithDbAsync(db => new MessageRetention(db, TimeProvider.System).PurgeAsync(new RetentionOptions(), Ct));

        var left = await factory.WithDbAsync(db => db.Database
            .SqlQuery<string>($"""SELECT "Key" AS "Value" FROM idempotency_keys WHERE "UserId" IN ({userId}, {otherUser})""").ToListAsync(Ct));
        Assert.Equal(["fresh"], left);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, CreateReservationCommand command, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/reservations") { Content = JsonContent.Create(command) };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request, Ct);
    }
}
