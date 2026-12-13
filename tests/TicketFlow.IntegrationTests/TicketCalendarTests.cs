using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Application.Reservations;
using TicketFlow.Application.Tickets;
using TicketFlow.Domain.Events;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class TicketCalendarTests(ApiFactory factory)
{
    [Fact]
    public async Task Calendar_ForMyTicket_IsAValidIcsFile()
    {
        var (eventId, buyer, ticket) = await BuyTicketAsync("Koncert; z, przecinkiem");

        var response = await buyer.GetAsync($"/api/tickets/{ticket.Id}/calendar.ics", Ct);
        var ics = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/calendar", response.Content.Headers.ContentType!.MediaType);
        Assert.EndsWith(".ics", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        Assert.StartsWith("BEGIN:VCALENDAR\r\n", ics);
        Assert.Contains($"UID:{ticket.Id}@ticketflow\r\n", ics);
        Assert.Contains(@"SUMMARY:Koncert\; z\, przecinkiem", ics);
        Assert.Contains("STATUS:CONFIRMED", ics);
        Assert.Contains(ticket.Code, ics.Replace("\r\n ", "", StringComparison.Ordinal));
        Assert.EndsWith("END:VCALENDAR\r\n", ics);

        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/events/{eventId}/cancel", new CancelEventRequest("off"), Ct)).EnsureSuccessStatusCode();
        var afterCancel = await buyer.GetStringAsync($"/api/tickets/{ticket.Id}/calendar.ics", Ct);
        Assert.Contains("STATUS:CANCELLED", afterCancel); // re-importing updates the entry
    }

    [Fact]
    public async Task Calendar_OfSomeoneElsesTicket_Returns404()
    {
        var (_, _, ticket) = await BuyTicketAsync("Private");
        using var stranger = await factory.CreateAuthenticatedClientAsync();

        var response = await stranger.GetAsync($"/api/tickets/{ticket.Id}/calendar.ics", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<(Guid EventId, HttpClient Buyer, TicketDto Ticket)> BuyTicketAsync(string title)
    {
        using var admin = await factory.CreateAdminClientAsync();
        var created = await admin.PostAsJsonAsync("/api/events", new CreateEventCommand(
            $"{title} {Guid.NewGuid():N}"[..Math.Min(60, title.Length + 33)], "Hala, Wrocław", DateTimeOffset.UtcNow.AddDays(3), [new SeatRowDefinition("A", 1, 50m)]),
            ApiFactory.Json, Ct);
        var eventId = (await created.ReadAsync<JsonElement>()).GetProperty("id").GetGuid();
        var buyer = await factory.CreateAuthenticatedClientAsync();
        var map = await buyer.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);
        var reservation = await (await buyer.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(eventId, [map!.Seats[0].Id]), Ct)).ReadAsync<ReservationDto>();
        (await buyer.PostAsync($"/api/reservations/{reservation.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandHandler<IssueTicketsCommand, int>>().Handle(new IssueTicketsCommand(reservation.Id), Ct);
        }

        var ticket = (await buyer.GetFromJsonAsync<List<TicketDto>>($"/api/reservations/{reservation.Id}/tickets", ApiFactory.Json, Ct))![0];
        return (eventId, buyer, ticket);
    }
}
