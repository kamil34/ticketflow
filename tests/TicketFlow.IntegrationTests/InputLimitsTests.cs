using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using TicketFlow.Application.Auth;
using TicketFlow.Application.Events;
using TicketFlow.Domain.Events;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>Limits and validation that keep abuse cheap for the server.</summary>
public class InputLimitsTests(ApiFactory factory)
{
    [Fact]
    public async Task Login_WithAHugePassword_IsRefusedBeforeHashing()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/login", new LoginCommand("someone@test.local", new string('x', 10_000)), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Register_WithALineBreakInTheName_Returns400()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/register", new RegisterCommand($"r-{Guid.NewGuid():N}@test.local", "Passw0rd!", "Evil\r\nBcc: x"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateEvent_WithTooManyRows_Returns400()
    {
        using var admin = await factory.CreateAdminClientAsync();
        var rows = Enumerable.Range(0, CreateEventCommandValidator.MaxRows + 1).Select(i => new SeatRowDefinition($"R{i}", 1, 10m)).ToList();

        var response = await admin.PostAsJsonAsync(
            "/api/events", new CreateEventCommand("Rows", "Hall", DateTimeOffset.UtcNow.AddDays(1), rows), ApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AccessToken_CarriesNoEmail()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(
            "/api/auth/register", new RegisterCommand($"jwt-{Guid.NewGuid():N}@test.local", "Passw0rd!", "Jwt"), Ct);
        var auth = await response.ReadAsync<AuthResponse>();

        var token = new JwtSecurityTokenHandler().ReadJwtToken(auth.AccessToken);

        Assert.DoesNotContain(token.Claims, c => c.Type == "email");
        Assert.Contains(token.Claims, c => c.Type == "sub");
    }
}
