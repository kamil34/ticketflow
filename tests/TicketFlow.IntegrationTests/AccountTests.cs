using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using TicketFlow.Application.Auth;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class AccountTests(ApiFactory factory)
{
    private const string Password = "Passw0rd!";

    [Fact]
    public async Task UpdateProfile_RenamesTheUser()
    {
        using var client = await factory.CreateAuthenticatedClientAsync();

        var response = await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileCommand("  New Name  "), Ct);
        var lineBreak = await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileCommand("a\nb"), Ct);

        Assert.Equal("New Name", (await response.ReadAsync<UserDto>()).DisplayName);
        Assert.Equal(HttpStatusCode.BadRequest, lineBreak.StatusCode);
    }

    [Fact]
    public async Task ChangePassword_KeepsThisSession_AndEndsTheOtherDevices()
    {
        var email = $"account-{Guid.NewGuid():N}@test.local";
        using var laptop = Browser();
        await RegisterAsync(laptop, email);
        using var phone = Browser();
        await LoginAsync(phone, email, Password);

        var changed = await PostAuthAsync(laptop, "/api/auth/change-password", new ChangePasswordRequest(Password, "NewPassw0rd!"));

        Assert.Equal(1, (await changed.ReadAsync<PasswordChangedDto>()).EndedSessions);
        Assert.Equal(HttpStatusCode.OK, (await PostAuthAsync(laptop, "/api/auth/refresh")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAuthAsync(phone, "/api/auth/refresh")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginCommand(email, Password), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginCommand(email, "NewPassw0rd!"), Ct)).StatusCode);
    }

    [Fact]
    public async Task ChangePassword_WithAWrongCurrentPassword_Returns400_NotUnauthorized()
    {
        using var laptop = Browser();
        await RegisterAsync(laptop, $"account-{Guid.NewGuid():N}@test.local");

        var response = await PostAuthAsync(laptop, "/api/auth/change-password", new ChangePasswordRequest("Wrong1Password", "NewPassw0rd!"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Account.WrongPassword", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task LogoutEverywhere_EndsEverySession()
    {
        var email = $"account-{Guid.NewGuid():N}@test.local";
        using var laptop = Browser();
        await RegisterAsync(laptop, email);
        using var phone = Browser();
        await LoginAsync(phone, email, Password);

        var response = await PostAuthAsync(laptop, "/api/auth/logout-everywhere");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAuthAsync(laptop, "/api/auth/refresh")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAuthAsync(phone, "/api/auth/refresh")).StatusCode);
    }

    [Fact]
    public async Task Sessions_ListsEveryDevice_AndEndsTheChosenOne()
    {
        var email = $"account-{Guid.NewGuid():N}@test.local";
        using var laptop = Browser("Laptop/1.0");
        await RegisterAsync(laptop, email);
        using var phone = Browser("Phone/1.0");
        await LoginAsync(phone, email, Password);
        var before = await SessionsAsync(laptop);

        Assert.Equal(HttpStatusCode.OK, (await PostAuthAsync(phone, "/api/auth/refresh")).StatusCode);
        var sessions = await SessionsAsync(laptop);

        Assert.Equal(["Laptop/1.0", "Phone/1.0"], sessions.Select(s => s.UserAgent));
        Assert.Equal([true, false], sessions.Select(s => s.IsCurrent));
        Assert.Equal(before.Select(s => s.Id), sessions.Select(s => s.Id)); // a refresh doesn't make it another session
        Assert.Equal(before[1].SignedInAt, sessions[1].SignedInAt);
        Assert.True(sessions[1].LastUsedAt > before[1].LastUsedAt);

        Assert.Equal(HttpStatusCode.NoContent, (await EndSessionAsync(laptop, sessions[1].Id)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAuthAsync(phone, "/api/auth/refresh")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAuthAsync(laptop, "/api/auth/refresh")).StatusCode);
        Assert.Equal(sessions[0].Id, Assert.Single(await SessionsAsync(laptop)).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await EndSessionAsync(laptop, sessions[1].Id)).StatusCode); // already ended
    }

    [Fact]
    public async Task Sessions_OfAnotherUser_AreNeitherListedNorEnded()
    {
        using var owner = Browser();
        await RegisterAsync(owner, $"account-{Guid.NewGuid():N}@test.local");
        using var stranger = Browser();
        await RegisterAsync(stranger, $"account-{Guid.NewGuid():N}@test.local");
        var session = Assert.Single(await SessionsAsync(owner));

        var response = await EndSessionAsync(stranger, session.Id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual(session.Id, Assert.Single(await SessionsAsync(stranger)).Id);
        Assert.Equal(HttpStatusCode.OK, (await PostAuthAsync(owner, "/api/auth/refresh")).StatusCode);
    }

    [Fact]
    public async Task Sessions_AreNotCached_AndEndingOneNeedsTheCsrfHeader()
    {
        using var client = Browser();
        await RegisterAsync(client, $"account-{Guid.NewGuid():N}@test.local");

        var list = await client.GetAsync("/api/auth/sessions", Ct);
        var session = Assert.Single(await list.ReadAsync<List<SessionDto>>());
        var withoutHeader = await client.DeleteAsync($"/api/auth/sessions/{session.Id}", Ct);

        Assert.True(list.Headers.CacheControl!.NoStore);
        Assert.Equal(HttpStatusCode.Forbidden, withoutHeader.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAuthAsync(client, "/api/auth/refresh")).StatusCode);
    }

    [Fact]
    public async Task AccountEndpoints_RequireSignIn()
    {
        var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync("/api/account/profile", new UpdateProfileCommand("x"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAuthAsync(anonymous, "/api/auth/logout-everywhere")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/auth/sessions", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await EndSessionAsync(anonymous, Guid.NewGuid())).StatusCode);
    }

    /// <summary>Like a browser: https (the refresh cookie is Secure) and a cookie jar.</summary>
    private HttpClient Browser(string userAgent = "Test/1.0")
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return client;
    }

    private static async Task<List<SessionDto>> SessionsAsync(HttpClient client) =>
        await (await client.GetAsync("/api/auth/sessions", Ct)).ReadAsync<List<SessionDto>>();

    private static async Task<HttpResponseMessage> EndSessionAsync(HttpClient client, Guid id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/auth/sessions/{id}");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return await client.SendAsync(request, Ct);
    }

    private static async Task RegisterAsync(HttpClient client, string email) =>
        UseToken(client, await (await client.PostAsJsonAsync("/api/auth/register", new RegisterCommand(email, Password, "Account"), Ct)).ReadAsync<AuthResponse>());

    private static async Task LoginAsync(HttpClient client, string email, string password) =>
        UseToken(client, await (await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, password), Ct)).ReadAsync<AuthResponse>());

    private static void UseToken(HttpClient client, AuthResponse auth) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

    private static async Task<HttpResponseMessage> PostAuthAsync(HttpClient client, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return await client.SendAsync(request, Ct);
    }
}
