using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Auth;
using TicketFlow.Application.Reservations;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class DataExportTests(ApiFactory factory)
{
    [Fact]
    public async Task Export_IsADownload_OfTheUsersOwnData_Only()
    {
        var @event = await CreateEventAsync(factory);
        var email = $"export-{Guid.NewGuid():N}@test.local";
        using var client = await factory.CreateAuthenticatedClientAsync(email);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Exporter/1.0");
        await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(@event.Id, [@event.Seats[0].Id]), Ct);
        using var other = await factory.CreateAuthenticatedClientAsync();
        await other.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(@event.Id, [@event.Seats[1].Id]), Ct);

        var response = await client.GetAsync("/api/account/export", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.StartsWith("ticketflow-data-", response.Content.Headers.ContentDisposition.FileNameStar ?? response.Content.Headers.ContentDisposition.FileName);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal(email, data.GetProperty("account").GetProperty("email").GetString());
        var reservation = Assert.Single(data.GetProperty("reservations").EnumerateArray());
        Assert.Equal(@event.Title, reservation.GetProperty("event").GetString());
        Assert.Equal("Pending", reservation.GetProperty("status").GetString());
        Assert.Equal($"{@event.Seats[0].Row}{@event.Seats[0].Number}", reservation.GetProperty("seats")[0].GetProperty("seatLabel").GetString());
        Assert.Single(data.GetProperty("sessions").EnumerateArray());
    }

    [Fact]
    public async Task Export_HasNoQrTokens_NorAnythingSecret()
    {
        var email = $"export-{Guid.NewGuid():N}@test.local";
        using var client = await factory.CreateAuthenticatedClientAsync(email);
        var hash = await factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.PasswordHash).SingleAsync(Ct));
        var tokenHash = await factory.WithDbAsync(db => db.RefreshTokens.Where(t => db.Users.Any(u => u.Id == t.UserId && u.Email == email)).Select(t => t.TokenHash).SingleAsync(Ct));

        var body = await client.GetStringAsync("/api/account/export", Ct);

        Assert.DoesNotContain(hash, body);
        Assert.DoesNotContain(tokenHash, body);
        Assert.DoesNotContain("qrToken", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Export_NeedsSignIn()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/account/export", Ct)).StatusCode);
    }
}
