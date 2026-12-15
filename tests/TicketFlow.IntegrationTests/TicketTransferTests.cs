using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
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

public sealed class TicketTransferTests(ApiFactory factory) : IAsyncDisposable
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
    public async Task Transfer_GivesTheFriendAWorkingTicket_AndTheOldQrCodeStopsWorking()
    {
        var (eventId, buyer, ticket) = await BuyTicketAsync();
        var friendEmail = $"friend-{Guid.NewGuid():N}@test.local";
        using var friend = await factory.CreateAuthenticatedClientAsync(friendEmail);
        await factory.ConfirmEmailAsync(friendEmail);

        var transfer = await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(friendEmail.ToUpperInvariant()), Ct);
        var friendTickets = await friend.GetFromJsonAsync<List<MyTicketDto>>("/api/tickets/mine", ApiFactory.Json, Ct);
        var buyerTickets = await buyer.GetFromJsonAsync<List<MyTicketDto>>("/api/tickets/mine", ApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.NoContent, transfer.StatusCode);
        var received = Assert.Single(friendTickets!, t => t.EventId == eventId);
        Assert.Equal((ticket.SeatLabel, "Test User"), (received.SeatLabel, received.ReceivedFrom));
        Assert.DoesNotContain(buyerTickets!, t => t.EventId == eventId);

        using var gate = await factory.CreateAuthenticatedClientAsync(DbSeeder.StaffEmail, DbSeeder.StaffPassword);
        var oldQr = await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, eventId), Ct);
        var newQr = await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(received.QrToken, eventId), Ct);
        var stats = await gate.GetFromJsonAsync<JsonElement>($"/api/events/{eventId}/check-in-stats", Ct);

        Assert.Equal(HttpStatusCode.Conflict, oldQr.StatusCode);
        Assert.Contains("Ticket.Transferred", await oldQr.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, newQr.StatusCode);
        Assert.Equal(1, stats.GetProperty("total").GetInt32()); // the passed-on ticket isn't counted twice
    }

    [Fact]
    public async Task ReservationTickets_ShowThePassedOnTicket_WithoutAQrCode()
    {
        var (_, buyer, ticket) = await BuyTicketAsync();
        var friendEmail = $"friend-{Guid.NewGuid():N}@test.local";
        using var _ = await factory.CreateAuthenticatedClientAsync(friendEmail);
        await factory.ConfirmEmailAsync(friendEmail);
        (await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(friendEmail), Ct)).EnsureSuccessStatusCode();

        var reservationId = await factory.WithDbAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
            db.Tickets.Where(t => t.Id == ticket.Id).Select(t => t.ReservationId), Ct));
        var tickets = await buyer.GetFromJsonAsync<List<TicketDto>>($"/api/reservations/{reservationId}/tickets", ApiFactory.Json, Ct);

        var shown = Assert.Single(tickets!);
        Assert.NotNull(shown.TransferredAt);
        Assert.Equal("", shown.QrToken);
    }

    [Fact]
    public async Task Transfer_IsRefused_ToSelf_ToAnUnknownEmail_ForSomeoneElsesTicket_AndAfterCheckIn()
    {
        var (eventId, buyer, ticket) = await BuyTicketAsync(buyerEmail: $"self-{Guid.NewGuid():N}@test.local");
        using var stranger = await factory.CreateAuthenticatedClientAsync();
        var buyerEmail = (await buyer.GetFromJsonAsync<List<MyTicketDto>>("/api/tickets/mine", ApiFactory.Json, Ct))!.Count > 0
            ? await factory.WithDbAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                db.Tickets.Where(t => t.Id == ticket.Id).Join(db.Users, t => t.UserId, u => u.Id, (t, u) => u.Email), Ct))
            : throw new InvalidOperationException();

        var toSelf = await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(buyerEmail), Ct);
        var unknown = await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest($"nobody-{Guid.NewGuid():N}@test.local"), Ct);
        var notMine = await stranger.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(buyerEmail), Ct);
        using (var gate = await factory.CreateAuthenticatedClientAsync(DbSeeder.StaffEmail, DbSeeder.StaffPassword))
        {
            (await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, eventId), Ct)).EnsureSuccessStatusCode();
        }

        var friendEmail = $"friend-{Guid.NewGuid():N}@test.local";
        using var friend = await factory.CreateAuthenticatedClientAsync(friendEmail);
        await factory.ConfirmEmailAsync(friendEmail);
        var afterScan = await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(friendEmail), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, toSelf.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("Ticket.RecipientNotFound", await unknown.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, notMine.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, afterScan.StatusCode);
    }

    [Fact]
    public async Task Transfer_ToAnUnconfirmedAddress_IsRefused_LikeAnUnknownOne()
    {
        var (_, buyer, ticket) = await BuyTicketAsync();
        var friendEmail = $"friend-{Guid.NewGuid():N}@test.local";
        using var impostor = await factory.CreateAuthenticatedClientAsync(friendEmail);

        var unconfirmed = await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(friendEmail), Ct);
        var unknown = await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest($"nobody-{Guid.NewGuid():N}@test.local"), Ct);

        Assert.Equal(HttpStatusCode.NotFound, unconfirmed.StatusCode);
        var (first, second) = (await unconfirmed.ReadProblemAsync(), await unknown.ReadProblemAsync());
        Assert.Equal((second.Code, second.Detail), (first.Code, first.Detail));
        Assert.Empty((await impostor.GetFromJsonAsync<List<MyTicketDto>>("/api/tickets/mine", ApiFactory.Json, Ct))!);
    }

    [Fact]
    public async Task Transfer_WhileTheRecipientDeletesTheAccount_IsRefused_AndTheBuyerKeepsTheTicket()
    {
        var (_, buyer, ticket) = await BuyTicketAsync();
        var friendEmail = $"friend-{Guid.NewGuid():N}@test.local";
        using var _ = await factory.CreateAuthenticatedClientAsync(friendEmail);
        await factory.ConfirmEmailAsync(friendEmail);

        // A deletion that holds the account and hasn't committed yet.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();
        await using var deletion = await db.Database.BeginTransactionAsync(Ct);
        var friendId = await db.Users.Where(u => u.Email == friendEmail).Select(u => u.Id).SingleAsync(Ct);
        Assert.True(await db.LockActiveUserAsync(friendId, UserRowLock.Exclusive, Ct));
        await db.Users.Where(u => u.Id == friendId).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, DateTimeOffset.UtcNow), Ct);

        var transfer = buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(friendEmail), Ct);
        await factory.WaitForBlockedQueryAsync("%FOR SHARE%");
        await deletion.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.NotFound, (await transfer).StatusCode);
        Assert.Contains((await buyer.GetFromJsonAsync<List<MyTicketDto>>("/api/tickets/mine", ApiFactory.Json, Ct))!, t => t.TicketId == ticket.Id);
    }

    [Fact]
    public async Task TheRecipient_GetsAnEmail()
    {
        var (_, buyer, ticket) = await BuyTicketAsync();
        var friendEmail = $"friend-{Guid.NewGuid():N}@test.local";
        using var _ = await factory.CreateAuthenticatedClientAsync(friendEmail);
        await factory.ConfirmEmailAsync(friendEmail);
        (await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(friendEmail), Ct)).EnsureSuccessStatusCode();
        var newTicketId = await factory.WithDbAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
            db.Tickets.Where(t => t.TransferredFromTicketId == ticket.Id).Select(t => t.Id), Ct));

        await using var scope = Host.Services.CreateAsyncScope();
        var sent = await scope.ServiceProvider.GetRequiredService<ICommandHandler<SendTicketTransferredEmailCommand, bool>>()
            .Handle(new SendTicketTransferredEmailCommand(newTicketId), Ct);

        Assert.True(sent.Value);
        var mail = Assert.Single(_mail.Sent, m => m.To == friendEmail);
        Assert.Contains(ticket.SeatLabel, mail.Body);
    }

    [Fact]
    public async Task TheRecipient_IsToldWhenTheEventMoves()
    {
        var (eventId, buyer, ticket) = await BuyTicketAsync();
        var friendEmail = $"friend-{Guid.NewGuid():N}@test.local";
        using var _ = await factory.CreateAuthenticatedClientAsync(friendEmail);
        await factory.ConfirmEmailAsync(friendEmail);
        (await buyer.PostAsJsonAsync($"/api/tickets/{ticket.Id}/transfer", new TransferTicketRequest(friendEmail), Ct)).EnsureSuccessStatusCode();
        using var admin = await factory.CreateAdminClientAsync();
        var map = await admin.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);
        (await admin.PutAsJsonAsync($"/api/events/{eventId}", new UpdateEventRequest(map!.Title, "Other hall", map.StartsAt.AddDays(1)), Ct))
            .EnsureSuccessStatusCode();

        await using var scope = Host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICommandHandler<SendRescheduleEmailsCommand, int>>()
            .Handle(new SendRescheduleEmailsCommand(eventId, map.StartsAt, map.Venue), Ct);

        Assert.Contains(_mail.Sent, m => m.To == friendEmail && m.Body.Contains("Other hall", StringComparison.Ordinal));
    }

    /// <summary>A paid seat with its ticket issued, for an event inside the check-in window.</summary>
    private async Task<(Guid EventId, HttpClient Buyer, TicketDto Ticket)> BuyTicketAsync(string? buyerEmail = null)
    {
        using var admin = await factory.CreateAdminClientAsync();
        var created = await admin.PostAsJsonAsync("/api/events", new CreateEventCommand(
            $"Transfer test {Guid.NewGuid():N}", "Test venue", DateTimeOffset.UtcNow.AddHours(1), [new SeatRowDefinition("A", 2, 50m)]), ApiFactory.Json, Ct);
        var eventId = (await created.ReadAsync<JsonElement>()).GetProperty("id").GetGuid();

        var buyer = await factory.CreateAuthenticatedClientAsync(buyerEmail);
        var map = await buyer.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);
        var reservation = await (await buyer.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(eventId, [map!.Seats[0].Id]), Ct)).ReadAsync<ReservationDto>();
        (await buyer.PostAsync($"/api/reservations/{reservation.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandHandler<IssueTicketsCommand, int>>().Handle(new IssueTicketsCommand(reservation.Id), Ct);
        }

        var ticket = (await buyer.GetFromJsonAsync<List<TicketDto>>($"/api/reservations/{reservation.Id}/tickets", ApiFactory.Json, Ct))![0];
        return (eventId, buyer, ticket);
    }
}
