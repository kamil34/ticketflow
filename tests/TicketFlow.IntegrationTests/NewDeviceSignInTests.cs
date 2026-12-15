using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Auth;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public sealed class NewDeviceSignInTests(ApiFactory factory) : IAsyncDisposable
{
    private const string Password = "Passw0rd!";
    private const string Laptop = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";
    private const string Phone = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1";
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
    public async Task OnlyASignInFromAnUnusedBrowser_IsReported_AndOnlyOnce()
    {
        var (email, userId) = await RegisterAsync(Laptop);

        await LoginAsync(email, Laptop);
        Assert.Empty(await MessagesAsync(userId));

        await LoginAsync(email, Phone);
        await LoginAsync(email, Phone);
        await LoginAsync(email, "Wrong123!", Phone); // a failed attempt says nothing

        Assert.Single(await MessagesAsync(userId));
    }

    [Fact]
    public async Task ASignIn_ToAnAccountUnusedForAMonth_IsReported()
    {
        var (email, userId) = await RegisterAsync(Laptop);
        await factory.WithDbAsync(db => db.RefreshTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(Ct)); // what retention leaves

        await LoginAsync(email, Laptop);

        Assert.Single(await MessagesAsync(userId));
    }

    [Fact]
    public async Task TheMessage_CarriesIdsOnly_NoAddressOrDevice()
    {
        var (email, userId) = await RegisterAsync(Laptop);
        await LoginAsync(email, Phone);

        var payload = Assert.Single(await MessagesAsync(userId));

        Assert.DoesNotContain("iPhone", payload);
        Assert.DoesNotContain(email, payload);
    }

    [Fact]
    public async Task Email_NamesTheDevice_WithoutTheRawHeader_AndLinksToTheAccount()
    {
        const string Hostile = "<img src=x onerror=alert(1)> iPhone Safari/604.1";
        var (email, userId) = await RegisterAsync(Laptop);
        await LoginAsync(email, Hostile);
        var tokenId = await factory.WithDbAsync(db => db.RefreshTokens.Where(t => t.UserId == userId).OrderByDescending(t => t.CreatedAt).Select(t => t.Id).FirstAsync(Ct));

        Assert.True(await SendAsync(userId, tokenId));

        var (to, subject, body) = Assert.Single(_mail.Sent);
        Assert.Equal(email, to);
        Assert.Equal("New sign-in to your TicketFlow account", subject);
        Assert.Contains("Safari, iPhone", body);
        Assert.DoesNotContain("<img", body);
        Assert.DoesNotContain("onerror", body);
        Assert.Contains("href=\"https://tickets.test/account\"", body);
        Assert.Contains("href=\"https://tickets.test/forgot-password\"", body);
        Assert.Contains("(UTC+01:00)", body);
    }

    [Fact]
    public async Task Email_IsSkipped_WhenTheAccountOrTheSessionIsGone()
    {
        var (_, userId) = await RegisterAsync(Laptop);

        Assert.False(await SendAsync(userId, Guid.NewGuid()));
        Assert.False(await SendAsync(Guid.NewGuid(), Guid.NewGuid()));
        Assert.Empty(_mail.Sent);
    }

    private async Task<(string Email, Guid UserId)> RegisterAsync(string userAgent)
    {
        var email = $"device-{Guid.NewGuid():N}@test.local";
        using var client = Client(userAgent);
        (await client.PostAsJsonAsync("/api/auth/register", new RegisterCommand(email, Password, "Device"), Ct)).EnsureSuccessStatusCode();
        return (email, await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct)));
    }

    private async Task LoginAsync(string email, string userAgent) => await LoginAsync(email, Password, userAgent);

    private async Task LoginAsync(string email, string password, string userAgent)
    {
        using var client = Client(userAgent);
        await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, password), Ct);
    }

    private HttpClient Client(string userAgent)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        return client;
    }

    private async Task<List<string>> MessagesAsync(Guid userId) =>
        (await factory.WithDbAsync(db => db.OutboxMessages.Where(m => m.RoutingKey == "user.new-device-sign-in.v1").Select(m => m.Payload).ToListAsync(Ct)))
        .Where(p => p.Contains(userId.ToString(), StringComparison.Ordinal)).ToList();

    private async Task<bool> SendAsync(Guid userId, Guid tokenId)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ICommandHandler<SendNewDeviceEmailCommand, bool>>()
            .Handle(new SendNewDeviceEmailCommand(userId, tokenId), Ct)).Value;
    }
}
