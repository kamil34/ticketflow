using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>
/// Request (API) -> PasswordResetRequested in the outbox -> token + e-mail (the worker's handler, run here directly,
/// with a capturing e-mail sender) -> reset (API).
/// </summary>
public sealed partial class PasswordResetTests(ApiFactory factory) : IAsyncDisposable
{
    private const string RoutingKey = "user.password-reset-requested.v1";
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
    public async Task Request_ForAnUnknownEmail_Answers202_AndSendsNothing()
    {
        var before = await CountRequestsAsync();

        var response = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset", new RequestPasswordResetCommand($"nobody-{Guid.NewGuid():N}@test.local"), Ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(before, await CountRequestsAsync());
    }

    [Fact]
    public async Task Request_Twice_WithinTheCooldown_QueuesOneEmail()
    {
        var (email, _) = await RegisterAsync();
        var client = factory.CreateClient();

        var first = await client.PostAsJsonAsync("/api/auth/password-reset", new RequestPasswordResetCommand(email.ToUpperInvariant()), Ct);
        var second = await client.PostAsJsonAsync("/api/auth/password-reset", new RequestPasswordResetCommand(email), Ct);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var userId = await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));
        Assert.Equal(1, await CountRequestsAsync(userId));
    }

    [Fact]
    public async Task ParallelRequests_PassTheCooldownOnce()
    {
        var (email, _) = await RegisterAsync();

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset", new RequestPasswordResetCommand(email), Ct)));

        var userId = await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));
        Assert.Equal(1, await CountRequestsAsync(userId)); // xmin on the user: one e-mail, not five
    }

    [Fact]
    public async Task Reset_WithTheEmailedLink_ChangesThePassword_AndEndsAllSessions()
    {
        // A browser-like client (https + cookie jar) that stays logged in while the password is reset elsewhere.
        using var browser = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        var email = $"reset-{Guid.NewGuid():N}@test.local";
        (await browser.PostAsJsonAsync("/api/auth/register", new RegisterCommand(email, "Passw0rd!", "Reset"), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(browser)).StatusCode);
        var token = await RequestAndReadTokenAsync(email);

        var reset = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset/confirm", new ResetPasswordCommand(token, "NewPassw0rd!"), Ct);
        var oldLogin = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginCommand(email, "Passw0rd!"), Ct);
        var newLogin = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginCommand(email, "NewPassw0rd!"), Ct);
        var reused = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset/confirm", new ResetPasswordCommand(token, "OtherPassw0rd!"), Ct);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);
        Assert.Contains("PasswordReset.InvalidToken", await reused.Content.ReadAsStringAsync(Ct));

        // The session that was open during the reset is over: its refresh cookie no longer works.
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(browser)).StatusCode);
    }

    [Fact]
    public async Task Reset_LetsTheOwnerSignIn_WhileGuessingHasBlockedTheAccount()
    {
        var (email, _) = await RegisterAsync();
        var client = factory.CreateClient();
        for (var i = 0; i < 11; i++)
        {
            await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, "Wrong123!"), Ct);
        }

        var blocked = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, "Passw0rd!"), Ct);
        var token = await RequestAndReadTokenAsync(email);
        await client.PostAsJsonAsync("/api/auth/password-reset/confirm", new ResetPasswordCommand(token, "NewPassw0rd!"), Ct);
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, "NewPassw0rd!"), Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Reset_WithAnExpiredOrUnknownToken_Fails()
    {
        var (email, _) = await RegisterAsync();
        var token = await RequestAndReadTokenAsync(email);
        await factory.WithDbAsync(db => db.PasswordResetTokens
            .Where(t => t.UsedAt == null && db.Users.Any(u => u.Id == t.UserId && u.Email == email))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));

        var expired = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset/confirm", new ResetPasswordCommand(token, "NewPassw0rd!"), Ct);
        var unknown = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset/confirm", new ResetPasswordCommand("not-a-real-token", "NewPassw0rd!"), Ct);
        var weak = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset/confirm", new ResetPasswordCommand(token, "weak"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
    }

    [Fact]
    public async Task OnlyTheNewestLink_Works()
    {
        var (email, _) = await RegisterAsync();
        var first = await RequestAndReadTokenAsync(email);
        var userId = await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));
        var second = await SendEmailAndReadTokenAsync(userId, email); // the worker handled a second request

        var withFirst = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset/confirm", new ResetPasswordCommand(first, "NewPassw0rd!"), Ct);
        var withSecond = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/password-reset/confirm", new ResetPasswordCommand(second, "NewPassw0rd!"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, withFirst.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, withSecond.StatusCode);
    }

    private static async Task<HttpResponseMessage> RefreshAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest"); // CSRF guard of the refresh endpoint
        return await client.SendAsync(request, Ct);
    }

    private async Task<(string Email, HttpClient Client)> RegisterAsync()
    {
        var email = $"reset-{Guid.NewGuid():N}@test.local";
        var client = await factory.CreateAuthenticatedClientAsync(email);
        return (email, client);
    }

    /// <summary>API request, then what the worker does on PasswordResetRequested; returns the token from the e-mail.</summary>
    private async Task<string> RequestAndReadTokenAsync(string email)
    {
        (await factory.CreateClient().PostAsJsonAsync("/api/auth/password-reset", new RequestPasswordResetCommand(email), Ct))
            .EnsureSuccessStatusCode();
        var userId = await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));
        Assert.Equal(1, await CountRequestsAsync(userId));
        return await SendEmailAndReadTokenAsync(userId, email);
    }

    private async Task<string> SendEmailAndReadTokenAsync(Guid userId, string email)
    {
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var sent = await scope.ServiceProvider.GetRequiredService<ICommandHandler<SendPasswordResetEmailCommand, bool>>()
                .Handle(new SendPasswordResetEmailCommand(userId), Ct);
            Assert.True(sent.Value);
        }

        var mail = _mail.Sent.Last(m => m.To == email);
        var match = ResetLink().Match(mail.Body);
        Assert.True(match.Success, "the e-mail contains the reset link");
        return Uri.UnescapeDataString(match.Groups["token"].Value);
    }

    private async Task<int> CountRequestsAsync(Guid? userId = null) =>
        (await factory.WithDbAsync(db => db.OutboxMessages.Where(m => m.RoutingKey == RoutingKey).Select(m => m.Payload).ToListAsync(Ct)))
        .Count(p => userId is null || p.Contains(userId.Value.ToString(), StringComparison.Ordinal));

    [GeneratedRegex("https://tickets\\.test/reset-password\\?token=(?<token>[^\"&<]+)")]
    private static partial Regex ResetLink();
}

internal sealed class CapturingEmailSender : IEmailSender
{
    public ConcurrentQueue<(string To, string Subject, string Body)> Sent { get; } = new();

    public Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken)
    {
        Sent.Enqueue((to, subject, htmlBody));
        return Task.CompletedTask;
    }
}
