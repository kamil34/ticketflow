using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using TicketFlow.Domain.Users;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public sealed partial class EmailVerificationTests(ApiFactory factory) : IAsyncDisposable
{
    private const string Password = "Passw0rd!";
    private readonly CapturingEmailSender _mail = new();
    private WebApplicationFactory<Program>? _host;

    private WebApplicationFactory<Program> Host => _host ??= factory.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("App:PublicWebUrl", "https://tickets.test");
        builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(_mail));
    });

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Registering_QueuesTheEmail_AndTheLinkConfirmsTheAddress()
    {
        var (client, email, userId) = await RegisterAsync();
        Assert.Equal(1, await CountRequestsAsync(userId));
        Assert.False((await LoginAsync(email)).User.EmailVerified);
        var token = await SendAndReadTokenAsync(userId, email);

        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmAsync(client, token)).StatusCode);

        Assert.True((await LoginAsync(email)).User.EmailVerified);
        Assert.Equal(HttpStatusCode.BadRequest, (await ConfirmAsync(client, token)).StatusCode); // used up
    }

    [Fact]
    public async Task TheLink_DoesNothing_WithoutASessionOfThatAccount()
    {
        var (_, email, userId) = await RegisterAsync();
        var (stranger, strangerEmail, _) = await RegisterAsync();
        var token = await SendAndReadTokenAsync(userId, email);

        var anonymous = await ConfirmAsync(factory.CreateClient(), token);
        var other = await ConfirmAsync(stranger, token);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Equal("EmailVerification.InvalidToken", (await other.ReadProblemAsync()).Code);
        Assert.False((await LoginAsync(email)).User.EmailVerified);
        Assert.False((await LoginAsync(strangerEmail)).User.EmailVerified);
    }

    [Fact]
    public async Task OnlyTheNewestLink_Works_AndNotAfterItExpires()
    {
        var (client, email, userId) = await RegisterAsync();
        var first = await SendAndReadTokenAsync(userId, email);
        var second = await SendAndReadTokenAsync(userId, email);
        Assert.Equal(HttpStatusCode.BadRequest, (await ConfirmAsync(client, first)).StatusCode);

        await factory.WithDbAsync(db => db.EmailVerifications.Where(v => v.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));

        Assert.Equal(HttpStatusCode.BadRequest, (await ConfirmAsync(client, second)).StatusCode);
    }

    [Fact]
    public async Task Resend_RespectsTheCooldown_AlsoForParallelRequests_AndStopsOnceConfirmed()
    {
        var (client, email, userId) = await RegisterAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await ResendAsync(client)).StatusCode);
        Assert.Equal(1, await CountRequestsAsync(userId)); // the one from registering, a moment ago

        await EndCooldownAsync(userId);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ResendAsync(client)));
        Assert.Equal(2, await CountRequestsAsync(userId));

        await factory.ConfirmEmailAsync(email);
        await EndCooldownAsync(userId);
        Assert.Equal(HttpStatusCode.Accepted, (await ResendAsync(client)).StatusCode);
        Assert.Equal(2, await CountRequestsAsync(userId));
        Assert.False(await SendAsync(userId)); // a message still in the queue sends nothing either
    }

    [Fact]
    public async Task ResettingThePassword_ConfirmsTheAddress()
    {
        var (_, email, userId) = await RegisterAsync();
        var token = Guid.NewGuid().ToString("N");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
        await factory.WithDbAsync(db =>
        {
            db.PasswordResetTokens.Add(PasswordResetToken.Issue(userId, hash, DateTimeOffset.UtcNow));
            return db.SaveChangesAsync(Ct);
        });

        (await factory.CreateClient().PostAsJsonAsync("/api/auth/password-reset/confirm", new ResetPasswordCommand(token, Password), Ct)).EnsureSuccessStatusCode();

        Assert.True((await LoginAsync(email)).User.EmailVerified);
    }

    [Fact]
    public async Task ChangingThePassword_DoesNotConfirmTheAddress()
    {
        var (client, email, _) = await RegisterAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/change-password")
        {
            Content = JsonContent.Create(new ChangePasswordRequest(Password, Password)),
        };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");

        (await client.SendAsync(request, Ct)).EnsureSuccessStatusCode();

        Assert.False((await LoginAsync(email)).User.EmailVerified);
    }

    private async Task<(HttpClient Client, string Email, Guid UserId)> RegisterAsync()
    {
        var email = $"verify-{Guid.NewGuid():N}@test.local";
        var client = await factory.CreateAuthenticatedClientAsync(email, Password);
        return (client, email, await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct)));
    }

    private async Task<AuthResponse> LoginAsync(string email) =>
        await (await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginCommand(email, Password), Ct)).ReadAsync<AuthResponse>();

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, string token) =>
        client.PostAsJsonAsync("/api/account/email-verification/confirm", new VerifyEmailCommand(token), Ct);

    private static Task<HttpResponseMessage> ResendAsync(HttpClient client) => client.PostAsync("/api/account/email-verification", null, Ct);

    private Task<int> EndCooldownAsync(Guid userId) => factory.WithDbAsync(db => db.Users.Where(u => u.Id == userId)
        .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailVerificationRequestedAt, DateTimeOffset.UtcNow.AddMinutes(-3)), Ct));

    private async Task<bool> SendAsync(Guid userId)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ICommandHandler<SendEmailVerificationCommand, bool>>()
            .Handle(new SendEmailVerificationCommand(userId), Ct)).Value;
    }

    private async Task<string> SendAndReadTokenAsync(Guid userId, string email)
    {
        Assert.True(await SendAsync(userId));
        var match = Link().Match(_mail.Sent.Last(m => m.To == email).Body);
        Assert.True(match.Success, "the e-mail contains the link");
        return Uri.UnescapeDataString(match.Groups["token"].Value);
    }

    private async Task<int> CountRequestsAsync(Guid userId) =>
        (await factory.WithDbAsync(db => db.OutboxMessages.Where(m => m.RoutingKey == "user.email-verification-requested.v1").Select(m => m.Payload).ToListAsync(Ct)))
        .Count(p => p.Contains(userId.ToString(), StringComparison.Ordinal));

    [GeneratedRegex("https://tickets\\.test/verify-email\\?token=(?<token>[^\"&<]+)")]
    private static partial Regex Link();
}
