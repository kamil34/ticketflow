using System.Net;
using System.Net.Http.Json;
using TicketFlow.Application.Auth;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class AuthTests(ApiFactory factory)
{
    [Fact]
    public async Task Register_WithWeakPassword_Returns400WithValidationErrors()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/register", new RegisterCommand("x@test.local", "weak", "X"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Password", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Register_SameEmailTwice_Returns409()
    {
        var client = factory.CreateClient();
        var command = new RegisterCommand($"dup-{Guid.NewGuid():N}@test.local", "Passw0rd!", "Dup");

        await client.PostAsJsonAsync("/api/auth/register", command, Ct);
        var second = await client.PostAsJsonAsync("/api/auth/register", command, Ct);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand("demo@ticketflow.local", "Wrong123!"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
