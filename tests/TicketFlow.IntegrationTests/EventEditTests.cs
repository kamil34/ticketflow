using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Application.Reservations;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public sealed class EventEditTests(ApiFactory factory) : IAsyncDisposable
{
    private readonly CapturingEmailSender _mail = new();
    private WebApplicationFactory<Program>? _host;

    private WebApplicationFactory<Program> Host => _host ??= factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(_mail)));

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Edit_AsCustomer_Returns403()
    {
        var map = await CreateEventAsync(factory);
        using var customer = await factory.CreateAuthenticatedClientAsync();

        var response = await customer.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("x", "y", map.StartsAt), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Edit_AsAdmin_ShowsOnTheSeatMapAtOnce_AndQueuesRescheduledOnlyWhenTheEventMoved()
    {
        var map = await CreateEventAsync(factory);
        using var admin = await factory.CreateAdminClientAsync();
        var later = map.StartsAt.AddDays(3);

        var titleOnly = await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("Renamed", map.Venue, map.StartsAt), Ct);
        var afterTitle = await CountRescheduledAsync(map.Id);
        var moved = await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("Renamed", "Bigger hall", later), Ct);
        var seatMap = await factory.CreateClient().GetFromJsonAsync<EventSeatMapDto>($"/api/events/{map.Id}/seats", ApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.NoContent, titleOnly.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        Assert.Equal(0, afterTitle);
        Assert.Equal(1, await CountRescheduledAsync(map.Id));
        Assert.Equal(("Renamed", "Bigger hall", later), (seatMap!.Title, seatMap.Venue, seatMap.StartsAt));
    }

    [Fact]
    public async Task Edit_IsRefused_ForInvalidInput_AndACancelledEvent()
    {
        var map = await CreateEventAsync(factory);
        using var admin = await factory.CreateAdminClientAsync();

        var past = await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("t", "v", DateTimeOffset.UtcNow.AddHours(-1)), Ct);
        var lineBreak = await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("a\nb", "v", map.StartsAt), Ct);
        (await admin.PostAsJsonAsync($"/api/events/{map.Id}/cancel", new CancelEventRequest("off"), Ct)).EnsureSuccessStatusCode();
        var cancelled = await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("t", "v", map.StartsAt), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, lineBreak.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        Assert.Contains("Event.Cancelled", await cancelled.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Edit_FromAStaleForm_Returns409_InsteadOfOverwriting()
    {
        var map = await CreateEventAsync(factory);
        using var admin = await factory.CreateAdminClientAsync();
        var seen = (await admin.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{map.Id}/seats", ApiFactory.Json, Ct))!.Version;

        var otherAdmin = await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("First edit", map.Venue, map.StartsAt, seen), Ct);
        var stale = await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("Second edit", map.Venue, map.StartsAt, seen), Ct);

        Assert.Equal(HttpStatusCode.NoContent, otherAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("Event.ConcurrentUpdate", await stale.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task RescheduleEmails_GoToBuyersWithPaidReservations_Only()
    {
        var map = await CreateEventAsync(factory);
        var buyerEmail = $"buyer-{Guid.NewGuid():N}@test.local";
        var holderEmail = $"holder-{Guid.NewGuid():N}@test.local";
        using var buyer = await factory.CreateAuthenticatedClientAsync(buyerEmail);
        using var holder = await factory.CreateAuthenticatedClientAsync(holderEmail);
        var paid = await (await buyer.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, [map.Seats[0].Id]), Ct)).ReadAsync<ReservationDto>();
        (await buyer.PostAsync($"/api/reservations/{paid.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        (await holder.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(map.Id, [map.Seats[1].Id]), Ct)).EnsureSuccessStatusCode();
        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest(map.Title, "Bigger hall", map.StartsAt.AddDays(1)), Ct))
            .EnsureSuccessStatusCode();

        // What the worker does on EventRescheduled.
        await using var scope = Host.Services.CreateAsyncScope();
        var sent = await scope.ServiceProvider.GetRequiredService<ICommandHandler<SendRescheduleEmailsCommand, int>>()
            .Handle(new SendRescheduleEmailsCommand(map.Id, map.StartsAt, map.Venue), Ct);

        Assert.Equal(1, sent.Value);
        var mail = Assert.Single(_mail.Sent, m => m.To == buyerEmail);
        Assert.Contains("Bigger hall", mail.Body);
        Assert.DoesNotContain(_mail.Sent, m => m.To == holderEmail);
    }

    private async Task<int> CountRescheduledAsync(Guid eventId) =>
        (await factory.WithDbAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            db.OutboxMessages.Where(m => m.RoutingKey == "event.rescheduled.v1").Select(m => m.Payload), Ct)))
        .Count(p => p.Contains(eventId.ToString(), StringComparison.Ordinal));
}
