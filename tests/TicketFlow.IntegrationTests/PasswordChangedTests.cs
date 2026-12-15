using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Domain.Audit;
using TicketFlow.Domain.Users;
using TicketFlow.Infrastructure.Persistence;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>What else happens when a password changes: the e-mail, older reset links, the audit log, races.</summary>
public class PasswordChangedTests(ApiFactory factory)
{
    private const string Password = "Passw0rd!";
    private const string NewPassword = "NewPassw0rd!";

    [Fact]
    public async Task Change_QueuesOneEmail_AndAWrongPasswordNone()
    {
        var (client, user) = await RegisterAsync();

        await ChangeAsync(client, "Wrong123!", NewPassword);
        Assert.Equal(0, await CountEmailsAsync(user));
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(client, Password, NewPassword)).StatusCode);

        Assert.Equal(1, await CountEmailsAsync(user));
    }

    [Fact]
    public async Task Change_MakesAnEarlierResetLinkUseless()
    {
        var (client, user) = await RegisterAsync();
        var token = await IssueResetTokenAsync(user);

        await ChangeAsync(client, Password, NewPassword);
        var reset = await ResetAsync(token, "Attack3r!");

        Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
        Assert.Contains("PasswordReset.InvalidToken", await reset.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Reset_QueuesTheEmail_AndMakesOtherLinksUseless()
    {
        var (_, user) = await RegisterAsync();
        var first = await IssueResetTokenAsync(user);
        var second = await IssueResetTokenAsync(user);

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(first, NewPassword)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await ResetAsync(second, "Attack3r!")).StatusCode);
        Assert.Equal(1, await CountEmailsAsync(user));
    }

    [Fact]
    public async Task Change_TwiceAtOnce_OneWins_AndTheOtherGetsAConflict()
    {
        var (client, user) = await RegisterAsync();

        // A reset that hasn't committed yet: the change has checked the old password and waits for the row.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();
        await using var reset = await db.Database.BeginTransactionAsync(Ct);
        await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, "reset meanwhile"), Ct);

        var change = ChangeAsync(client, Password, NewPassword);
        await factory.WaitForBlockedQueryAsync("UPDATE users%");
        await reset.CommitAsync(Ct);

        var response = await change;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("User.ConcurrentUpdate", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("reset meanwhile", await factory.WithDbAsync(d => d.Users.Where(u => u.Id == user).Select(u => u.PasswordHash).SingleAsync(Ct)));
        Assert.Equal(0, await CountEmailsAsync(user));
    }

    [Fact]
    public async Task StaffPasswords_AreAudited_CustomersAreNot()
    {
        var (customer, customerId) = await RegisterAsync();
        await ChangeAsync(customer, Password, NewPassword);
        var (staff, staffId) = await RegisterAsync();
        await factory.WithDbAsync(db => db.Users.Where(u => u.Id == staffId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Staff), Ct));

        await ChangeAsync(staff, Password, NewPassword);
        await ResetAsync(await IssueResetTokenAsync(staffId), "Another1!");

        Assert.Equal([AuditActions.PasswordChanged, AuditActions.PasswordReset], await ActionsAsync(staffId));
        Assert.Empty(await ActionsAsync(customerId));
    }

    [Fact]
    public async Task Email_GoesToTheOwner_WithTheLocalTime_AndEscapesTheName()
    {
        var mail = new CapturingEmailSender();
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("App:PublicWebUrl", "https://tickets.test/");
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(mail));
        });
        var (client, user) = await RegisterAsync();
        await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileCommand("<b>Eve</b>"), Ct);

        await using var scope = host.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<SendPasswordChangedEmailCommand, bool>>();
        var sent = await handler.Handle(new SendPasswordChangedEmailCommand(user, new DateTimeOffset(2026, 12, 1, 18, 0, 0, TimeSpan.Zero)), Ct);
        var unknown = await handler.Handle(new SendPasswordChangedEmailCommand(Guid.NewGuid(), DateTimeOffset.UtcNow), Ct);

        Assert.True(sent.Value);
        Assert.False(unknown.Value);
        var (to, _, body) = Assert.Single(mail.Sent);
        Assert.Equal(await factory.WithDbAsync(db => db.Users.Where(u => u.Id == user).Select(u => u.Email).SingleAsync(Ct)), to);
        Assert.Contains("2026-12-01 19:00 (UTC+01:00)", body);
        Assert.Contains("href=\"https://tickets.test/forgot-password\"", body);
        Assert.Contains("&lt;b&gt;Eve", body);
        Assert.DoesNotContain("<b>", body);
    }

    private async Task<(HttpClient Client, Guid UserId)> RegisterAsync()
    {
        var email = $"changed-{Guid.NewGuid():N}@test.local";
        var client = await factory.CreateAuthenticatedClientAsync(email, Password);
        return (client, await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct)));
    }

    private static async Task<HttpResponseMessage> ChangeAsync(HttpClient client, string current, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/change-password")
        {
            Content = JsonContent.Create(new ChangePasswordRequest(current, password)),
        };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return await client.SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> ResetAsync(string token, string password) =>
        factory.CreateClient().PostAsJsonAsync("/api/auth/password-reset/confirm", new ResetPasswordCommand(token, password), Ct);

    private async Task<string> IssueResetTokenAsync(Guid userId)
    {
        var token = Guid.NewGuid().ToString("N");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
        await factory.WithDbAsync(db =>
        {
            db.PasswordResetTokens.Add(PasswordResetToken.Issue(userId, hash, DateTimeOffset.UtcNow));
            return db.SaveChangesAsync(Ct);
        });
        return token;
    }

    private async Task<int> CountEmailsAsync(Guid userId) =>
        (await factory.WithDbAsync(db => db.OutboxMessages.Where(m => m.RoutingKey == "user.password-changed.v1").Select(m => m.Payload).ToListAsync(Ct)))
        .Count(p => p.Contains(userId.ToString(), StringComparison.Ordinal));

    private Task<List<string>> ActionsAsync(Guid actor) => factory.WithDbAsync(db =>
        db.AuditEntries.Where(a => a.ActorId == actor).OrderBy(a => a.OccurredAt).Select(a => a.Action).ToListAsync(Ct));
}
