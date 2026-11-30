using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Admin;
using TicketFlow.Application.Events;
using TicketFlow.Application.Reservations;
using TicketFlow.Application.Tickets;
using TicketFlow.Domain.Events;
using TicketFlow.Infrastructure.Persistence;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class AdminSalesTests(ApiFactory factory)
{
    [Fact]
    public async Task SalesEndpoints_AsCustomer_Return403()
    {
        using var customer = await factory.CreateAuthenticatedClientAsync();

        var overview = await customer.GetAsync("/api/admin/sales", Ct);
        var detail = await customer.GetAsync($"/api/admin/events/{Guid.NewGuid()}/sales", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, overview.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, detail.StatusCode);
    }

    [Fact]
    public async Task EventSales_UnknownEvent_Returns404()
    {
        using var admin = await factory.CreateAdminClientAsync();

        var response = await admin.GetAsync($"/api/admin/events/{Guid.NewGuid()}/sales", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task EventSales_CountSeatsMoneyReservationsAndCheckIns()
    {
        var eventId = await CreateEventStartingSoonAsync(seats: 5, price: 80m);
        using var buyer = await factory.CreateAuthenticatedClientAsync();
        using var holder = await factory.CreateAuthenticatedClientAsync();
        var map = await buyer.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);

        // Paid: 2 seats, one of them scanned at the gate. Pending: 1 seat held.
        var paid = await ReserveAsync(buyer, eventId, map!.Seats[0].Id, map.Seats[1].Id);
        (await buyer.PostAsync($"/api/reservations/{paid.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandHandler<IssueTicketsCommand, int>>()
                .Handle(new IssueTicketsCommand(paid.Id), Ct);
        }

        var ticket = (await buyer.GetFromJsonAsync<List<TicketDto>>($"/api/reservations/{paid.Id}/tickets", ApiFactory.Json, Ct))![0];
        using (var gate = await factory.CreateAuthenticatedClientAsync(DbSeeder.StaffEmail, DbSeeder.StaffPassword))
        {
            (await gate.PostAsJsonAsync("/api/check-in", new CheckInTicketCommand(ticket.QrToken, eventId), Ct)).EnsureSuccessStatusCode();
        }

        await ReserveAsync(holder, eventId, map.Seats[2].Id);
        using var admin = await factory.CreateAdminClientAsync();

        var sales = await admin.GetFromJsonAsync<EventSalesDto>($"/api/admin/events/{eventId}/sales", ApiFactory.Json, Ct);
        var overview = await admin.GetFromJsonAsync<List<SalesOverviewItemDto>>("/api/admin/sales", ApiFactory.Json, Ct);

        Assert.NotNull(sales);
        Assert.Equal((5, 2, 1, 2), (sales.TotalSeats, sales.SoldSeats, sales.HeldSeats, sales.AvailableSeats));
        Assert.Equal(160m, sales.Revenue);
        Assert.Equal(0m, sales.Refunded);
        Assert.Equal(new ReservationCountsDto(Pending: 1, Confirmed: 1, Expired: 0, Cancelled: 0, Refunded: 0), sales.Reservations);
        Assert.Equal(1, sales.CheckedIn);
        var day = Assert.Single(sales.SalesByDay);
        Assert.Equal((DateOnly.FromDateTime(DateTime.UtcNow), 2, 160m), (day.Date, day.Seats, day.Revenue));

        var row = Assert.Single(overview!, e => e.EventId == eventId);
        Assert.Equal((5, 2, 160m, 1), (row.TotalSeats, row.SoldSeats, row.Revenue, row.CheckedIn));
    }

    [Fact]
    public async Task EventSales_OfACancelledEvent_ShowTheRefundsAndNoRevenue()
    {
        var eventId = await CreateEventStartingSoonAsync(seats: 2, price: 50m);
        using var buyer = await factory.CreateAuthenticatedClientAsync();
        var map = await buyer.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{eventId}/seats", ApiFactory.Json, Ct);
        var paid = await ReserveAsync(buyer, eventId, map!.Seats[0].Id);
        (await buyer.PostAsync($"/api/reservations/{paid.Id}/confirm", null, Ct)).EnsureSuccessStatusCode();
        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/events/{eventId}/cancel", new CancelEventRequest("Storm warning"), Ct)).EnsureSuccessStatusCode();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandHandler<ReleaseReservationOfCancelledEventCommand, bool>>()
                .Handle(new ReleaseReservationOfCancelledEventCommand(paid.Id), Ct); // what the worker does
        }

        var sales = await admin.GetFromJsonAsync<EventSalesDto>($"/api/admin/events/{eventId}/sales", ApiFactory.Json, Ct);
        var overview = await admin.GetFromJsonAsync<List<SalesOverviewItemDto>>("/api/admin/sales", ApiFactory.Json, Ct);

        Assert.Equal(EventStatus.Cancelled, sales!.Status);
        Assert.Equal("Storm warning", sales.CancellationReason);
        Assert.Equal((0m, 50m), (sales.Revenue, sales.Refunded));
        Assert.Equal(1, sales.Reservations.Refunded);
        Assert.Empty(sales.SalesByDay);
        var row = Assert.Single(overview!, e => e.EventId == eventId);
        Assert.Equal((EventStatus.Cancelled, 0m), (row.Status, row.Revenue));
    }

    private static async Task<ReservationDto> ReserveAsync(HttpClient client, Guid eventId, params Guid[] seatIds) =>
        await (await client.PostAsJsonAsync("/api/reservations", new CreateReservationCommand(eventId, seatIds), Ct)).ReadAsync<ReservationDto>();

    /// <summary>Starts within the check-in window, so tickets can be scanned.</summary>
    private async Task<Guid> CreateEventStartingSoonAsync(int seats, decimal price)
    {
        using var admin = await factory.CreateAdminClientAsync();
        var command = new CreateEventCommand(
            $"Sales test {Guid.NewGuid():N}", "Test venue", DateTimeOffset.UtcNow.AddHours(1), [new SeatRowDefinition("A", seats, price)]);
        var created = await admin.PostAsJsonAsync("/api/events", command, ApiFactory.Json, Ct);
        created.EnsureSuccessStatusCode();
        return (await created.ReadAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
