using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Application.Events;
using TicketFlow.Application.Reservations;
using TicketFlow.Application.Tickets;
using TicketFlow.Application.Waitlist;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Users;
using TicketFlow.Domain.Waitlist;
using TicketFlow.Infrastructure.Persistence;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class DeleteAccountTests(ApiFactory factory)
{
    private const string Password = "Passw0rd!";

    [Fact]
    public async Task Delete_RemovesEverythingPersonal_AndEndsEverySession()
    {
        var (client, email, userId) = await RegisterAsync();
        await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginCommand(email, Password), Ct); // another device

        var response = await DeleteAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains("expires=thu, 01 jan 1970", response.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant());
        var row = await factory.WithDbAsync(db => db.Database.SqlQuery<string>(
            $"""SELECT u::text AS "Value" FROM users u WHERE "Id" = {userId}""").SingleAsync(Ct));
        Assert.DoesNotContain(email, row);
        Assert.DoesNotContain("Test User", row);
        Assert.Equal(0, await factory.WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == userId, Ct)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email)).StatusCode);
    }

    [Fact]
    public async Task AfterDeleting_TheAddressCanRegisterAgain_AsANewAccount()
    {
        var (client, email, userId) = await RegisterAsync();
        await DeleteAsync(client);

        var again = await factory.CreateClient().PostAsJsonAsync("/api/auth/register", new RegisterCommand(email, Password, "Again"), Ct);

        Assert.NotEqual(userId, (await again.ReadAsync<AuthResponse>()).User.Id);
    }

    [Fact]
    public async Task NobodyCanRegisterAnAddressOfADeletedAccount()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/register", new RegisterCommand($" deleted-{Guid.NewGuid():N}@DELETED.invalid", Password, "X"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Delete_NeedsThePassword_AndTheCsrfHeader()
    {
        var (client, email, _) = await RegisterAsync();

        var wrong = await DeleteAsync(client, "Wrong123!");
        var noHeader = await client.PostAsJsonAsync("/api/auth/delete-account", new DeleteAccountCommand(Password), Ct);

        Assert.Equal("Account.WrongPassword", (await wrong.ReadProblemAsync()).Code);
        Assert.Equal(HttpStatusCode.Forbidden, noHeader.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email)).StatusCode);
    }

    [Fact]
    public async Task AnAccessTokenFromBefore_CannotChangeOrBuyAnything()
    {
        var @event = await CreateEventAsync(factory);
        var soldOut = await CreateEventAsync(factory, seats: 1);
        var (client, _, userId) = await RegisterAsync();
        await DeleteAsync(client);

        HttpResponseMessage[] responses =
        [
            await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileCommand("Back again"), Ct),
            await client.PostAsync("/api/account/email-verification", null, Ct),
            await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(@event.Id, [@event.Seats[0].Id]), Ct),
            await client.PostAsJsonAsync($"/api/events/{soldOut.Id}/waitlist", new JoinWaitlistRequest(1), Ct),
            await DeleteAsync(client),
        ];

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        Assert.Equal("Deleted account", await factory.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Delete_IsRefused_WhileSomethingIsOpen()
    {
        var @event = await CreateEventAsync(factory);
        var (client, _, userId) = await RegisterAsync();
        var reservation = await (await client.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(@event.Id, [@event.Seats[0].Id]), Ct)).ReadAsync<ReservationDto>();
        Assert.Equal("Account.HasPendingReservations", await RefusalAsync(client));

        (await client.PostAsync($"/api/reservations/{reservation.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Account.HasOpenPayments", await RefusalAsync(client)); // paid, tickets not issued yet

        await IssueAsync(reservation.Id);
        Assert.Equal("Account.HasUpcomingTickets", await RefusalAsync(client));

        await factory.WithDbAsync(db => db.Events.Where(e => e.Id == @event.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, EventStatus.Cancelled), Ct));
        Assert.Equal("Account.HasOpenPayments", await RefusalAsync(client)); // the refund hasn't been made yet

        await factory.WithDbAsync(db => db.Events.Where(e => e.Id == @event.Id).ExecuteUpdateAsync(s => s
            .SetProperty(e => e.Status, EventStatus.Scheduled).SetProperty(e => e.StartsAt, DateTimeOffset.UtcNow.AddDays(-1)), Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(client)).StatusCode); // the event is over
        Assert.Equal(1, await factory.WithDbAsync(db => db.Tickets.CountAsync(t => t.UserId == userId, Ct))); // the venue's books stay
    }

    [Fact]
    public async Task Delete_IsRefused_WhileARefundIsOnItsWay()
    {
        var @event = await CreateEventAsync(factory);
        var (client, _, _) = await RegisterAsync();
        var reservation = await (await client.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(@event.Id, [@event.Seats[0].Id]), Ct)).ReadAsync<ReservationDto>();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync(
            $"""UPDATE reservations SET "Status" = 'Refunded', "PaymentId" = 'pi_1', "RefundIssuedAt" = NULL WHERE "Id" = {reservation.Id}""", Ct));
        Assert.Equal("Account.HasOpenPayments", await RefusalAsync(client));

        await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync(
            $"""UPDATE reservations SET "RefundIssuedAt" = now() WHERE "Id" = {reservation.Id}""", Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(client)).StatusCode);
    }

    [Fact]
    public async Task Delete_LeavesTheWaitlist()
    {
        var soldOut = await CreateEventAsync(factory, seats: 1);
        var (buyer, _, _) = await RegisterAsync();
        await buyer.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(soldOut.Id, [soldOut.Seats[0].Id]), Ct);
        var (client, _, userId) = await RegisterAsync();
        (await client.PostAsJsonAsync($"/api/events/{soldOut.Id}/waitlist", new JoinWaitlistRequest(1), Ct)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(client)).StatusCode);

        Assert.Equal(WaitlistStatus.Left, await factory.WithDbAsync(db => db.WaitlistEntries.Where(w => w.UserId == userId).Select(w => w.Status).SingleAsync(Ct)));
    }

    [Fact]
    public async Task StaffAndAdmins_CannotDeleteThemselves()
    {
        using var staff = await factory.CreateAuthenticatedClientAsync(DbSeeder.StaffEmail, DbSeeder.StaffPassword);

        var response = await DeleteAsync(staff, DbSeeder.StaffPassword);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Account.NotDeletable", (await response.ReadProblemAsync()).Code);
    }

    [Fact]
    public async Task Delete_WaitsForAReservationInProgress_AndThenSeesIt()
    {
        var @event = await CreateEventAsync(factory);
        var (client, _, userId) = await RegisterAsync();
        var reservation = await (await client.PostAsJsonAsync(
            "/api/reservations", new CreateReservationCommand(@event.Id, [@event.Seats[0].Id]), Ct)).ReadAsync<ReservationDto>();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""UPDATE reservations SET "Status" = 'Cancelled' WHERE "Id" = {reservation.Id}""", Ct));

        // Something that holds the account in a transaction (like a reservation being made) and makes a hold appear on commit.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();
        await using var other = await db.Database.BeginTransactionAsync(Ct);
        Assert.True(await db.LockActiveUserAsync(userId, UserRowLock.Share, Ct));
        await db.Database.ExecuteSqlAsync($"""UPDATE reservations SET "Status" = 'Pending' WHERE "Id" = {reservation.Id}""", Ct);

        var delete = DeleteAsync(client);
        await factory.WaitForBlockedQueryAsync("%FOR NO KEY UPDATE%");
        await other.CommitAsync(Ct);

        var response = await delete;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Account.HasPendingReservations", (await response.ReadProblemAsync()).Code);
    }

    [Fact]
    public async Task AReservation_WhileTheAccountIsBeingDeleted_IsRefused()
    {
        var @event = await CreateEventAsync(factory);
        var (client, _, userId) = await RegisterAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();
        await using var deletion = await db.Database.BeginTransactionAsync(Ct);
        Assert.True(await db.LockActiveUserAsync(userId, UserRowLock.Exclusive, Ct));
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, DateTimeOffset.UtcNow), Ct);

        var reserve = client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(@event.Id, [@event.Seats[0].Id]), Ct);
        await factory.WaitForBlockedQueryAsync("%FOR SHARE%");
        await deletion.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, (await reserve).StatusCode);
        Assert.Equal(0, await factory.WithDbAsync(d => d.Reservations.CountAsync(r => r.UserId == userId, Ct)));
    }

    [Fact]
    public async Task Delete_WhileATokenIsBeingRotated_DeletesTheSuccessorToo()
    {
        var (client, _, userId) = await RegisterAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();
        await using var rotation = await db.Database.BeginTransactionAsync(Ct);
        var current = await db.RefreshTokens.SingleAsync(t => t.UserId == userId, Ct);
        var now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(current.Rotate(Guid.NewGuid().ToString("N"), now, TimeSpan.FromDays(7), now.AddDays(30), null, null));
        await db.SaveChangesAsync(Ct);

        var delete = DeleteAsync(client);
        await factory.WaitForBlockedQueryAsync("DELETE FROM refresh_tokens%");
        await rotation.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.NoContent, (await delete).StatusCode);
        Assert.Equal(0, await factory.WithDbAsync(d => d.RefreshTokens.CountAsync(t => t.UserId == userId, Ct)));
    }

    private async Task<(HttpClient Client, string Email, Guid UserId)> RegisterAsync()
    {
        var email = $"delete-{Guid.NewGuid():N}@test.local";
        var client = await factory.CreateAuthenticatedClientAsync(email, Password);
        return (client, email, await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct)));
    }

    private Task<HttpResponseMessage> LoginAsync(string email) =>
        factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginCommand(email, Password), Ct);

    private static async Task<HttpResponseMessage> DeleteAsync(HttpClient client, string password = Password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/delete-account") { Content = JsonContent.Create(new DeleteAccountCommand(password)) };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return await client.SendAsync(request, Ct);
    }

    private static async Task<string> RefusalAsync(HttpClient client)
    {
        var response = await DeleteAsync(client);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        return (await response.ReadProblemAsync()).Code;
    }

    private async Task IssueAsync(Guid reservationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICommandHandler<IssueTicketsCommand, int>>().Handle(new IssueTicketsCommand(reservationId), Ct);
    }
}
