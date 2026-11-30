using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Application.Reservations;
using TicketFlow.Application.Tickets;
using TicketFlow.Application.Waitlist;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;
using TicketFlow.Infrastructure.Persistence;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>
/// Admin cancels an event. The API records the decision; the steps the worker runs on EventCancelled
/// (EventCancellationConsumer) are invoked here directly, in the same order, because the test host has no broker.
/// </summary>
[Collection(ReconciliationCollection.Name)]
public class EventCancellationTests(ApiFactory factory)
{
    [Fact]
    public async Task CancelEvent_AsCustomer_Returns403()
    {
        var map = await CreateEventAsync(factory);
        using var customer = await factory.CreateAuthenticatedClientAsync();

        var response = await customer.PostAsJsonAsync($"/api/events/{map.Id}/cancel", new CancelEventRequest("no"), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CancelEvent_AsAdmin_HidesItFromTheList_ShowsTheReason_AndBlocksNewReservations()
    {
        var map = await CreateEventAsync(factory);
        using var admin = await factory.CreateAdminClientAsync();
        using var customer = await factory.CreateAuthenticatedClientAsync();

        var cancelled = await admin.PostAsJsonAsync($"/api/events/{map.Id}/cancel", new CancelEventRequest("Artist is ill"), Ct);
        var again = await admin.PostAsJsonAsync($"/api/events/{map.Id}/cancel", new CancelEventRequest("again"), Ct);
        var seatMap = await customer.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{map.Id}/seats", ApiFactory.Json, Ct);
        var reserve = await customer.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, [map.Seats[0].Id]), Ct);
        var list = await customer.GetEventsAsync($"?search={Uri.EscapeDataString(map.Title)}");

        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(EventStatus.Cancelled, seatMap!.Status);
        Assert.Equal("Artist is ill", seatMap.CancellationReason);
        Assert.Equal(HttpStatusCode.Conflict, reserve.StatusCode);
        Assert.Contains("Event.Cancelled", await reserve.Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain(list!.Items, e => e.Id == map.Id);
        Assert.Equal(1, await CountOutboxAsync("event.cancelled.v1", map.Id));
    }

    [Fact]
    public async Task CancellationSteps_CancelPending_RefundPaid_CloseWaitlist_AndInvalidateTickets_Idempotently()
    {
        var eventId = await CreateEventStartingSoonAsync(seats: 2);
        using var holder = await factory.CreateAuthenticatedClientAsync();
        using var buyer = await factory.CreateAuthenticatedClientAsync();
        using var waiter = await factory.CreateAuthenticatedClientAsync();
        var map = await holder.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);

        var pending = await ReserveAsync(holder, eventId, map!.Seats[0].Id);
        var paid = await ReserveAsync(buyer, eventId, map.Seats[1].Id);
        (await buyer.PostAsync($"/api/reservations/{paid.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        await HandleAsync<IssueTicketsCommand, int>(new IssueTicketsCommand(paid.Id));
        var ticket = (await buyer.GetFromJsonAsync<List<TicketDto>>($"/api/reservations/{paid.Id}/tickets", ApiFactory.Json, Ct))![0];
        (await waiter.PostAsJsonAsync($"/api/events/{eventId}/waitlist", new JoinWaitlistRequest(1), Ct)).EnsureSuccessStatusCode(); // sold out

        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/events/{eventId}/cancel", new CancelEventRequest("Venue flooded"), Ct)).EnsureSuccessStatusCode();
        var payAfterCancel = await holder.PostAsync($"/api/reservations/{pending.Id}/confirm", null, Ct);

        var (closed, released) = await RunCancellationStepsAsync(eventId);
        var (closedAgain, releasedAgain) = await RunCancellationStepsAsync(eventId); // redelivered message

        Assert.Equal(HttpStatusCode.Conflict, payAfterCancel.StatusCode);
        Assert.Equal((1, 2), (closed, released));
        Assert.Equal((0, 0), (closedAgain, releasedAgain));
        Assert.Equal(ReservationStatus.Cancelled, await StatusAsync(pending.Id));
        Assert.Equal(ReservationStatus.Refunded, await StatusAsync(paid.Id));
        Assert.Equal(WaitlistStatus.EventCancelled, await factory.WithDbAsync(db =>
            db.WaitlistEntries.Where(w => w.EventId == eventId).Select(w => w.Status).SingleAsync(Ct)));
        Assert.Equal(1, await CountOutboxAsync("reservation.refunded.v1", paid.Id));

        // The seat released by the pending reservation is not offered to anybody: the event is off.
        Assert.Equal(0, (await HandleAsync<MakeWaitlistOffersCommand, int>(new MakeWaitlistOffersCommand(eventId))).Value);

        using var gate = await factory.CreateAuthenticatedClientAsync(DbSeeder.StaffEmail, DbSeeder.StaffPassword);
        var checkIn = await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, eventId), Ct);
        Assert.Equal(HttpStatusCode.Conflict, checkIn.StatusCode);
        Assert.Contains("Event.Cancelled", await checkIn.Content.ReadAsStringAsync(Ct));

        // Simulated payment: nothing to refund at a provider, but the refund step is still safe to run.
        Assert.False((await HandleAsync<RefundPaymentCommand, bool>(new RefundPaymentCommand(paid.Id))).Value);
    }

    [Fact]
    public async Task IssueTickets_ForARefundedReservation_IsSkipped()
    {
        var eventId = await CreateEventStartingSoonAsync(seats: 1);
        using var buyer = await factory.CreateAuthenticatedClientAsync();
        var map = await buyer.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);
        var paid = await ReserveAsync(buyer, eventId, map!.Seats[0].Id);
        (await buyer.PostAsync($"/api/reservations/{paid.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/events/{eventId}/cancel", new CancelEventRequest("off"), Ct)).EnsureSuccessStatusCode();
        await RunCancellationStepsAsync(eventId);

        // ReservationConfirmed was still in the queue when the event was cancelled.
        var issued = await HandleAsync<IssueTicketsCommand, int>(new IssueTicketsCommand(paid.Id));

        Assert.True(issued.IsSuccess);
        Assert.Equal(0, issued.Value);
        Assert.Equal(0, await factory.WithDbAsync(db => db.Tickets.CountAsync(t => t.ReservationId == paid.Id, Ct)));
    }

    [Fact]
    public async Task Reconciliation_FinishesACancellationWhoseMessageWasLost()
    {
        var eventId = await CreateEventStartingSoonAsync(seats: 2);
        using var holder = await factory.CreateAuthenticatedClientAsync();
        using var buyer = await factory.CreateAuthenticatedClientAsync();
        var map = await holder.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);
        var pending = await ReserveAsync(holder, eventId, map!.Seats[0].Id);
        var paid = await ReserveAsync(buyer, eventId, map.Seats[1].Id);
        (await buyer.PostAsync($"/api/reservations/{paid.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/events/{eventId}/cancel", new CancelEventRequest("Lost message"), Ct)).EnsureSuccessStatusCode();

        // The worker never handled EventCancelled (dead-lettered, or down at the time).
        await factory.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE events SET "CancelledAt" = now() - interval '10 minutes' WHERE "Id" = {eventId}""", Ct));

        await PaymentTests.CreateReconciliation(factory.Services).RunOnceAsync(Ct);

        Assert.Equal(ReservationStatus.Cancelled, await StatusAsync(pending.Id));
        Assert.Equal(ReservationStatus.Refunded, await StatusAsync(paid.Id));
        // Marked as completed, so later runs don't look at this event any more.
        Assert.NotNull(await factory.WithDbAsync(db =>
            db.Events.Where(e => e.Id == eventId).Select(e => e.CancellationCompletedAt).SingleAsync(Ct)));
    }

    [Fact]
    public async Task AdvisoryLock_IsHeldByOneProcessAtATime()
    {
        var locks = factory.Services.GetRequiredService<PostgresAdvisoryLock>();
        var name = $"test-lock-{Guid.NewGuid():N}";

        var first = await locks.TryAcquireAsync(name, Ct);
        var whileHeld = await locks.TryAcquireAsync(name, Ct);
        await first!.DisposeAsync();
        await using var afterRelease = await locks.TryAcquireAsync(name, Ct);

        Assert.NotNull(first);
        Assert.Null(whileHeld);
        Assert.NotNull(afterRelease);
    }

    /// <summary>What EventCancellationConsumer does: close the waitlist, then release reservations one by one.</summary>
    private async Task<(int Closed, int Released)> RunCancellationStepsAsync(Guid eventId)
    {
        var closed = (await HandleAsync<CloseWaitlistOfCancelledEventCommand, int>(new CloseWaitlistOfCancelledEventCommand(eventId))).Value;

        IReadOnlyList<Guid> ids;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            ids = (await scope.ServiceProvider.GetRequiredService<IQueryHandler<GetActiveReservationsOfEventQuery, IReadOnlyList<Guid>>>()
                .Handle(new GetActiveReservationsOfEventQuery(eventId), Ct)).Value;
        }

        var released = 0;
        foreach (var id in ids)
        {
            var result = await HandleAsync<ReleaseReservationOfCancelledEventCommand, bool>(new ReleaseReservationOfCancelledEventCommand(id));
            released += result.Value ? 1 : 0;
        }

        return (closed, released);
    }

    private async Task<TicketFlow.Domain.Abstractions.Result<TResult>> HandleAsync<TCommand, TResult>(TCommand command)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICommandHandler<TCommand, TResult>>().Handle(command, Ct);
    }

    private static async Task<ReservationDto> ReserveAsync(HttpClient client, Guid eventId, Guid seatId) =>
        await (await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(eventId, [seatId]), Ct)).ReadAsync<ReservationDto>();

    private Task<ReservationStatus> StatusAsync(Guid reservationId) =>
        factory.WithDbAsync(db => db.Reservations.Where(r => r.Id == reservationId).Select(r => r.Status).SingleAsync(Ct));

    private async Task<int> CountOutboxAsync(string routingKey, Guid id) =>
        (await factory.WithDbAsync(db => db.OutboxMessages.Where(m => m.RoutingKey == routingKey).Select(m => m.Payload).ToListAsync(Ct)))
        .Count(p => p.Contains(id.ToString(), StringComparison.Ordinal));

    /// <summary>Starts within the check-in window, so a ticket could otherwise be admitted.</summary>
    private async Task<Guid> CreateEventStartingSoonAsync(int seats)
    {
        using var admin = await factory.CreateAdminClientAsync();
        var command = new CreateEventCommand(
            $"Cancel test {Guid.NewGuid():N}", "Test venue", DateTimeOffset.UtcNow.AddHours(1), [new SeatRowDefinition("A", seats, 50m)]);
        var created = await admin.PostAsJsonAsync("/api/events", command, ApiFactory.Json, Ct);
        created.EnsureSuccessStatusCode();
        return (await created.ReadAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}

/// <summary>
/// Tests that run the reconciliation job. The job takes a cluster-wide lock, so two test classes running it at the
/// same moment would make one of them skip its run - they share a collection and run one after another.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ReconciliationCollection
{
    public const string Name = "Reconciliation";
}
