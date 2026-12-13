using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Reservations;
using TicketFlow.Application.Tickets;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public sealed class TicketReminderTests(ApiFactory factory) : IAsyncDisposable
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
    public async Task Holder_IsRemindedOnce_WithOneEmailForAllSeats()
    {
        var (holder, email, seats) = await BuyTicketsAsync(startsInHours: 20, issuedDaysAgo: 3);
        Assert.Contains(holder, await HoldersAsync());

        Assert.True(await RemindAsync(holder));
        Assert.False(await RemindAsync(holder)); // a second run (or another replica) finds nothing
        Assert.DoesNotContain(holder, await HoldersAsync());
        Assert.Equal(1, await factory.WithDbAsync(db => OutboxRowsAsync(db, holder)));

        Assert.True(await SendAsync(holder, await StartOfAsync(holder)));
        var mail = Assert.Single(_mail.Sent, m => m.To == email);
        Assert.All(seats, seat => Assert.Contains(seat, mail.Body, StringComparison.Ordinal));
        Assert.Contains("/tickets", mail.Body, StringComparison.Ordinal);
        var start = TimeZoneInfo.ConvertTime(await StartOfAsync(holder), TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw"));
        Assert.Contains(start.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), mail.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoReplicasAtOnce_QueueOneReminder()
    {
        var (holder, _, _) = await BuyTicketsAsync(startsInHours: 20, issuedDaysAgo: 3);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RemindAsync(holder)));

        Assert.Single(results, sent => sent);
        Assert.Equal(1, await factory.WithDbAsync(db => OutboxRowsAsync(db, holder)));
    }

    [Theory]
    [InlineData(30, 3)] // not yet
    [InlineData(5, 3)] // the gates are open
    [InlineData(20, 0)] // bought today
    public async Task Holder_IsNotListed_WhenNoReminderIsDue(int startsInHours, int issuedDaysAgo)
    {
        var (holder, _, _) = await BuyTicketsAsync(startsInHours, issuedDaysAgo);

        Assert.DoesNotContain(holder, await HoldersAsync());
        Assert.False(await RemindAsync(holder));
    }

    [Fact]
    public async Task MovedEvent_GetsANewReminder_AndTheOldMessageSendsNothing()
    {
        var (holder, email, _) = await BuyTicketsAsync(startsInHours: 20, issuedDaysAgo: 3);
        Assert.True(await RemindAsync(holder));
        var oldStart = await StartOfAsync(holder);

        await factory.WithDbAsync(db => db.Events.Where(e => e.Id == holder.EventId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.StartsAt, DateTimeOffset.UtcNow.AddHours(22)), Ct));

        Assert.False(await SendAsync(holder, oldStart));
        Assert.DoesNotContain(_mail.Sent, m => m.To == email);
        Assert.Contains(holder, await HoldersAsync());
        Assert.True(await RemindAsync(holder));
    }

    [Fact]
    public async Task CancelledEvent_SendsNothing()
    {
        var (holder, email, _) = await BuyTicketsAsync(startsInHours: 20, issuedDaysAgo: 3);
        Assert.True(await RemindAsync(holder));
        var start = await StartOfAsync(holder);
        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/events/{holder.EventId}/cancel", new { reason = "Flood" }, Ct)).EnsureSuccessStatusCode();

        Assert.False(await SendAsync(holder, start));
        Assert.DoesNotContain(_mail.Sent, m => m.To == email);
    }

    private async Task<(HolderToRemind Holder, string Email, string[] Seats)> BuyTicketsAsync(int startsInHours, int issuedDaysAgo)
    {
        var map = await CreateEventAsync(factory);
        var email = $"holder-{Guid.NewGuid():N}@test.local";
        using var client = await factory.CreateAuthenticatedClientAsync(email);
        var reservation = await (await client.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(map.Id, [map.Seats[0].Id, map.Seats[1].Id]), Ct)).ReadAsync<ReservationDto>();
        (await client.PostAsync($"/api/reservations/{reservation.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandHandler<IssueTicketsCommand, int>>().Handle(new IssueTicketsCommand(reservation.Id), Ct);
        }

        var userId = await factory.WithDbAsync(async db =>
        {
            await db.Events.Where(e => e.Id == map.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.StartsAt, DateTimeOffset.UtcNow.AddHours(startsInHours)), Ct);
            await db.Tickets.Where(t => t.EventId == map.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.IssuedAt, DateTimeOffset.UtcNow.AddDays(-issuedDaysAgo)), Ct);
            return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct);
        });
        return (new HolderToRemind(map.Id, userId), email, [.. reservation.Items.Select(i => i.SeatLabel)]);
    }

    private async Task<IReadOnlyList<HolderToRemind>> HoldersAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IQueryHandler<GetHoldersToRemindQuery, IReadOnlyList<HolderToRemind>>>()
            .Handle(new GetHoldersToRemindQuery(1000), Ct)).Value;
    }

    private async Task<bool> RemindAsync(HolderToRemind holder)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ICommandHandler<RemindTicketHolderCommand, bool>>()
            .Handle(new RemindTicketHolderCommand(holder.EventId, holder.UserId), Ct)).Value;
    }

    private async Task<bool> SendAsync(HolderToRemind holder, DateTimeOffset startsAt)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ICommandHandler<SendTicketReminderEmailCommand, bool>>()
            .Handle(new SendTicketReminderEmailCommand(holder.EventId, holder.UserId, startsAt), Ct)).Value;
    }

    private Task<DateTimeOffset> StartOfAsync(HolderToRemind holder) =>
        factory.WithDbAsync(db => db.Events.Where(e => e.Id == holder.EventId).Select(e => e.StartsAt).SingleAsync(Ct));

    private static async Task<int> OutboxRowsAsync(Infrastructure.Persistence.TicketFlowDbContext db, HolderToRemind holder)
    {
        var payloads = await db.OutboxMessages.Where(m => m.RoutingKey == "ticket.reminder-due.v1").Select(m => m.Payload).ToListAsync(Ct);
        return payloads.Count(p => p.Contains(holder.UserId.ToString(), StringComparison.Ordinal));
    }
}
