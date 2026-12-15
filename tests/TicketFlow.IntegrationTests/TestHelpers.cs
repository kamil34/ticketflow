using System.Net.Http.Json;
using TicketFlow.Application.Common;
using TicketFlow.Application.Events;
using TicketFlow.Domain.Events;

namespace TicketFlow.IntegrationTests;

internal static class TestHelpers
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Creates a fresh event so tests never compete for the same seats.</summary>
    public static async Task<EventSeatMapDto> CreateEventAsync(ApiFactory factory, int seats = 10, decimal price = 50m)
    {
        using var admin = await factory.CreateAdminClientAsync();
        var command = new CreateEventCommand(
            $"Test event {Guid.NewGuid():N}", "Test venue", DateTimeOffset.UtcNow.AddDays(7), [new SeatRowDefinition("A", seats, price)]);

        var created = await admin.PostAsJsonAsync("/api/events", command, ApiFactory.Json, Ct);
        created.EnsureSuccessStatusCode();
        var body = await created.Content.ReadFromJsonAsync<CreatedResponse>(ApiFactory.Json, Ct);

        return (await admin.GetFromJsonAsync<EventSeatMapDto>($"/api/events/{body!.Id}/seats", ApiFactory.Json, Ct))!;
    }

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json, Ct))!;

    public static Task<PagedResult<EventSummaryDto>?> GetEventsAsync(this HttpClient client, string query = "") =>
        client.GetFromJsonAsync<PagedResult<EventSummaryDto>>($"/api/events{query}", ApiFactory.Json, Ct);

    public static Task<Problem> ReadProblemAsync(this HttpResponseMessage response) => response.ReadAsync<Problem>();

    internal sealed record Problem(string Code, string Detail);

    private sealed record CreatedResponse(Guid Id);
}
