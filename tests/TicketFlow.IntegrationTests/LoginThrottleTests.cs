using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Auth;
using TicketFlow.Infrastructure.Outbox;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class LoginThrottleTests(ApiFactory factory)
{
    private const string Password = "Passw0rd!";
    private const int Limit = 10;

    [Fact]
    public async Task Login_AfterTenFailures_IsBlocked_EvenWithTheRightPassword()
    {
        var email = await RegisterAsync();
        for (var i = 0; i < Limit; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email, "Wrong123!")).StatusCode);
        }

        var blocked = await LoginAsync($"  {email.ToUpperInvariant()} ", Password); // spelled differently, same account

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        var problem = JsonDocument.Parse(await blocked.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal("User.TooManyAttempts", problem.GetProperty("code").GetString());
        Assert.InRange(problem.GetProperty("retryAfterSeconds").GetInt32(), 800, 900);
        Assert.False(blocked.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Login_OfAnUnknownEmail_IsBlockedTheSameWay()
    {
        var email = $"nobody-{Guid.NewGuid():N}@test.local";
        for (var i = 0; i < Limit; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email, "Wrong123!")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(email, "Wrong123!")).StatusCode);
    }

    [Fact]
    public async Task Login_ParallelGuesses_DoNotSlipUnderTheLimit()
    {
        var email = await RegisterAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => LoginAsync(email, "Wrong123!")));

        Assert.Equal(Limit, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
        Assert.Equal(20, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Login_Success_ForgetsTheFailures()
    {
        var email = await RegisterAsync();
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < Limit - 1; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email, "Wrong123!")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, Password)).StatusCode);
        }
    }

    [Fact]
    public async Task Login_WorksAgainAfterTheWindow_WhichFurtherAttemptsDoNotExtend()
    {
        var email = await RegisterAsync();
        for (var i = 0; i < Limit + 5; i++)
        {
            await LoginAsync(email, "Wrong123!");
        }

        await MoveWindowAsync(email, TimeSpan.FromMinutes(14));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(email, Password)).StatusCode);
        await MoveWindowAsync(email, TimeSpan.FromMinutes(2));

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email, "Wrong123!")).StatusCode); // counts from one again
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, Password)).StatusCode);
    }

    [Fact]
    public async Task ChangePassword_IsCountedTogetherWithSigningIn()
    {
        var email = $"throttle-{Guid.NewGuid():N}@test.local";
        using var client = await factory.CreateAuthenticatedClientAsync(email);
        for (var i = 0; i < Limit; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await ChangePasswordAsync(client, "Wrong123!")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await ChangePasswordAsync(client, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(email, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/reservations/mine", Ct)).StatusCode); // signed-in devices keep working
    }

    [Fact]
    public async Task ChangePassword_Success_ForgetsTheFailures()
    {
        var email = $"throttle-{Guid.NewGuid():N}@test.local";
        using var client = await factory.CreateAuthenticatedClientAsync(email);
        for (var i = 0; i < Limit - 1; i++)
        {
            await ChangePasswordAsync(client, "Wrong123!");
        }

        Assert.Equal(HttpStatusCode.OK, (await ChangePasswordAsync(client, Password)).StatusCode);

        Assert.Equal(0, await CountRowsAsync(email));
    }

    [Fact]
    public async Task Retention_DeletesOldWindows_AndTheEmailIsNeverStored()
    {
        string old = await RegisterAsync(), recent = await RegisterAsync();
        await LoginAsync(old, "Wrong123!");
        await LoginAsync(recent, "Wrong123!");
        await MoveWindowAsync(old, TimeSpan.FromHours(25));

        await factory.WithDbAsync(db => new MessageRetention(db, TimeProvider.System).PurgeAsync(new RetentionOptions(), Ct));

        Assert.Equal(0, await CountRowsAsync(old));
        Assert.Equal(1, await CountRowsAsync(recent));
        Assert.Equal(0, await factory.WithDbAsync(db => db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM login_attempts a WHERE a::text LIKE '%@%'""").SingleAsync(Ct)));
    }

    private async Task<string> RegisterAsync()
    {
        var email = $"throttle-{Guid.NewGuid():N}@test.local";
        (await factory.CreateClient().PostAsJsonAsync("/api/auth/register", new RegisterCommand(email, Password, "Throttle"), Ct)).EnsureSuccessStatusCode();
        return email;
    }

    private Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginCommand(email, password), Ct);

    private static async Task<HttpResponseMessage> ChangePasswordAsync(HttpClient client, string current)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/change-password")
        {
            Content = JsonContent.Create(new ChangePasswordRequest(current, "NewPassw0rd!")),
        };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return await client.SendAsync(request, Ct);
    }

    private Task<int> MoveWindowAsync(string email, TimeSpan back) => factory.WithDbAsync(db => db.Database.ExecuteSqlAsync(
        $"""UPDATE login_attempts SET "WindowStartedAt" = "WindowStartedAt" - {back} WHERE "EmailHash" = {Hash(email)}""", Ct));

    private Task<int> CountRowsAsync(string email) => factory.WithDbAsync(db => db.Database.SqlQuery<int>(
        $"""SELECT count(*)::int AS "Value" FROM login_attempts WHERE "EmailHash" = {Hash(email)}""").SingleAsync(Ct));

    private static string Hash(string email) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(email)));
}
