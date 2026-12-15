using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Auth;
using TicketFlow.Infrastructure.Persistence;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class RefreshTokenTests(ApiFactory factory)
{
    private const string CookieName = "ticketflow_refresh";
    private const string CsrfHeader = "X-Requested-With";

    [Fact]
    public async Task Login_SetsHttpOnlySecureStrictCookieScopedToAuthPath()
    {
        using var client = CreateClient();
        var email = await RegisterAsync(client);

        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, Password), Ct);

        response.EnsureSuccessStatusCode();
        var setCookie = GetSetCookie(response)!.ToLowerInvariant();
        Assert.Contains("httponly", setCookie);
        Assert.Contains("secure", setCookie);
        Assert.Contains("samesite=strict", setCookie);
        Assert.Contains("path=/api/auth", setCookie);

        var token = ReadCookieValue(response)!;
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(token, body); // refresh token never reaches JavaScript
        Assert.False(string.IsNullOrEmpty((await response.ReadAsync<AuthResponse>()).AccessToken));
    }

    [Fact]
    public async Task Refresh_RotatesTokenAndReturnsWorkingAccessToken()
    {
        using var client = CreateClient();
        var first = await LoginAsync(client);

        var response = await RefreshAsync(client, first);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = ReadCookieValue(response);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);

        var auth = await response.ReadAsync<AuthResponse>();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/reservations/mine");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request, Ct)).StatusCode);

        var (old, successor) = await factory.WithDbAsync(async db => (
            await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == Hash(first), Ct),
            await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == Hash(second), Ct)));
        Assert.NotNull(old.RevokedAt);
        Assert.Equal(successor.Id, old.ReplacedByTokenId);
        Assert.Equal(old.FamilyId, successor.FamilyId);
        Assert.Null(successor.RevokedAt);
    }

    [Fact]
    public async Task Refresh_ReusingRotatedTokenAfterGracePeriod_RevokesWholeFamily()
    {
        using var client = CreateClient();
        var first = await LoginAsync(client);
        var second = ReadCookieValue(await RefreshAsync(client, first))!;

        // Pretend the rotation happened long ago, so the replay cannot be a concurrent tab refresh.
        await factory.WithDbAsync(db => db.RefreshTokens
            .Where(t => t.TokenHash == Hash(first))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow.AddMinutes(-5)), Ct));

        var replay = await RefreshAsync(client, first);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        // The legitimate successor dies too - the thief and the user are both forced to sign in again.
        var successor = await RefreshAsync(client, second);
        Assert.Equal(HttpStatusCode.Unauthorized, successor.StatusCode);

        var familyId = await factory.WithDbAsync(db => db.RefreshTokens.Where(t => t.TokenHash == Hash(first)).Select(t => t.FamilyId).SingleAsync(Ct));
        var active = await factory.WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.FamilyId == familyId && t.RevokedAt == null, Ct));
        Assert.Equal(0, active);
    }

    [Fact]
    public async Task Refresh_SameTokenTwiceWithinGracePeriod_ReturnsAccessTokenWithoutRotatingAgain()
    {
        using var client = CreateClient();
        var first = await LoginAsync(client);
        var second = ReadCookieValue(await RefreshAsync(client, first))!;

        // Second tab, same (old) cookie, a moment later.
        var concurrent = await RefreshAsync(client, first);

        Assert.Equal(HttpStatusCode.OK, concurrent.StatusCode);
        Assert.Null(GetSetCookie(concurrent)); // keeps the cookie the winner just set
        Assert.False(string.IsNullOrEmpty((await concurrent.ReadAsync<AuthResponse>()).AccessToken));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(client, second)).StatusCode); // family still alive
    }

    [Fact]
    public async Task Refresh_ParallelRequestsWithSameToken_NeitherFailsAndOnlyOneRotates()
    {
        using var client = CreateClient();
        var first = await LoginAsync(client);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RefreshAsync(client, first)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Single(responses, r => GetSetCookie(r) is not null);
        var familyId = await factory.WithDbAsync(db => db.RefreshTokens.Where(t => t.TokenHash == Hash(first)).Select(t => t.FamilyId).SingleAsync(Ct));
        Assert.Equal(2, await factory.WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.FamilyId == familyId, Ct)));
    }

    [Fact]
    public async Task Logout_RevokesFamilyAndClearsCookie()
    {
        using var client = CreateClient();
        var first = await LoginAsync(client);
        var second = ReadCookieValue(await RefreshAsync(client, first))!;

        var logout = await LogoutAsync(client, second);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Contains("expires=thu, 01 jan 1970", GetSetCookie(logout)!.ToLowerInvariant());
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(client, second)).StatusCode);
    }

    [Fact]
    public async Task Logout_WhileTheTokenIsBeingRotated_RevokesTheSuccessorToo()
    {
        using var client = CreateClient();
        var token = await LoginAsync(client);
        var successorHash = Hash(Guid.NewGuid().ToString());

        // A rotation that has written both rows but not committed yet.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();
        await using var rotation = await db.Database.BeginTransactionAsync(Ct);
        var current = await db.RefreshTokens.SingleAsync(t => t.TokenHash == Hash(token), Ct);
        var now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(current.Rotate(successorHash, now, TimeSpan.FromDays(7), now.AddDays(30), null, null));
        await db.SaveChangesAsync(Ct);

        var logout = LogoutAsync(client, token);
        await WaitForBlockedQueryAsync("%UPDATE%refresh_tokens%");
        await rotation.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.NoContent, (await logout).StatusCode);
        Assert.NotNull(await factory.WithDbAsync(d => d.RefreshTokens.Where(t => t.TokenHash == successorHash).Select(t => t.RevokedAt).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Login_WhileThePasswordIsBeingChanged_DoesNotStartASessionWithTheOldOne()
    {
        using var client = CreateClient();
        var email = await RegisterAsync(client);

        // A password change that hasn't committed yet.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketFlowDbContext>();
        await using var change = await db.Database.BeginTransactionAsync(Ct);
        await db.Users.Where(u => u.Email == email).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, "another hash"), Ct);

        var login = client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, Password), Ct);
        await WaitForBlockedQueryAsync("%FOR SHARE%");
        await change.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, (await login).StatusCode);
        var sessions = await factory.WithDbAsync(d => d.RefreshTokens.CountAsync(t => d.Users.Any(u => u.Id == t.UserId && u.Email == email), Ct));
        Assert.Equal(1, sessions); // only the one from registering
    }

    [Fact]
    public async Task Refresh_WithExpiredToken_Returns401()
    {
        using var client = CreateClient();
        var token = await LoginAsync(client);
        await factory.WithDbAsync(db => db.RefreshTokens
            .Where(t => t.TokenHash == Hash(token))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));

        var response = await RefreshAsync(client, token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_NearTheMaximumSessionAge_IssuesATokenThatEndsWithTheSession()
    {
        using var client = CreateClient();
        var first = await LoginAsync(client);
        var second = ReadCookieValue(await RefreshAsync(client, first))!;
        var signedInAt = DateTimeOffset.UtcNow.AddDays(-29);
        await SetCreatedAtAsync(first, signedInAt); // only the first token of the family counts

        var response = await RefreshAsync(client, second);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var third = ReadCookieValue(response)!;
        var expiresAt = await factory.WithDbAsync(db => db.RefreshTokens.Where(t => t.TokenHash == Hash(third)).Select(t => t.ExpiresAt).SingleAsync(Ct));
        Assert.Equal(signedInAt.AddDays(30), expiresAt, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Refresh_PastTheMaximumSessionAge_Returns401()
    {
        using var client = CreateClient();
        var first = await LoginAsync(client);
        var second = ReadCookieValue(await RefreshAsync(client, first))!;
        await SetCreatedAtAsync(first, DateTimeOffset.UtcNow.AddDays(-31));

        var response = await RefreshAsync(client, second);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("expires=thu, 01 jan 1970", GetSetCookie(response)!.ToLowerInvariant());
    }

    [Fact]
    public async Task Refresh_WithUnknownToken_Returns401()
    {
        using var client = CreateClient();

        var response = await RefreshAsync(client, "not-a-real-token");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_WithoutCsrfHeader_Returns403()
    {
        using var client = CreateClient();
        var token = await LoginAsync(client);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("Cookie", $"{CookieName}={token}");
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_WithCookieJarOverHttps_BehavesLikeBrowser()
    {
        // Secure cookies are only sent back over https - like a browser.
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        var email = await RegisterAsync(client);
        (await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, Password), Ct)).EnsureSuccessStatusCode();

        for (var i = 0; i < 2; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
            request.Headers.Add(CsrfHeader, "XMLHttpRequest");
            var response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); // second iteration uses the rotated cookie
        }
    }

    // ---------- helpers ----------

    private static async Task<HttpResponseMessage> LogoutAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("Cookie", $"{CookieName}={token}");
        request.Headers.Add(CsrfHeader, "XMLHttpRequest");
        return await client.SendAsync(request, Ct);
    }

    /// <summary>Until a connection running such a query waits for a lock.</summary>
    private async Task WaitForBlockedQueryAsync(string pattern)
    {
        for (var i = 0; i < 100; i++)
        {
            var blocked = await factory.WithDbAsync(db => db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE {pattern}").SingleAsync(Ct));
            if (blocked > 0)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail($"no query like {pattern} waited for a lock");
    }

    private Task<int> SetCreatedAtAsync(string token, DateTimeOffset createdAt) => factory.WithDbAsync(db => db.RefreshTokens
        .Where(t => t.TokenHash == Hash(token))
        .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, createdAt), Ct));

    private const string Password = "Passw0rd!";

    private HttpClient CreateClient() => factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private static async Task<string> RegisterAsync(HttpClient client)
    {
        var email = $"refresh-{Guid.NewGuid():N}@test.local";
        (await client.PostAsJsonAsync("/api/auth/register", new RegisterCommand(email, Password, "Refresh"), Ct)).EnsureSuccessStatusCode();
        return email;
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var email = await RegisterAsync(client);
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, Password), Ct);
        response.EnsureSuccessStatusCode();
        return ReadCookieValue(response)!;
    }

    private static async Task<HttpResponseMessage> RefreshAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("Cookie", $"{CookieName}={token}");
        request.Headers.Add(CsrfHeader, "XMLHttpRequest");
        return await client.SendAsync(request, Ct);
    }

    private static string? GetSetCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(v => v.StartsWith($"{CookieName}=", StringComparison.Ordinal))
            : null;

    private static string? ReadCookieValue(HttpResponseMessage response) =>
        GetSetCookie(response)?.Split(';')[0][(CookieName.Length + 1)..] is { Length: > 0 } value ? value : null;

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
