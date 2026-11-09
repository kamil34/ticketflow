using Microsoft.AspNetCore.SignalR;

namespace TicketFlow.Api.Realtime;

/// <summary>Strongly typed client contract - method names are checked at compile time.</summary>
public interface IEventsClient
{
    Task SeatsChanged(SeatsChangedNotification notification);
    Task ReservationChanged(ReservationChangedNotification notification);
}

public sealed record SeatsChangedNotification(Guid EventId, IReadOnlyList<Guid> SeatIds, string Status);

public sealed record ReservationChangedNotification(Guid ReservationId, string Status, int? TicketCount = null);

/// <summary>
/// WebSocket hub. Anonymous clients may watch a seat map; authenticated users additionally receive
/// notifications about their own reservations (addressed via Clients.User).
/// </summary>
public sealed class EventsHub : Hub<IEventsClient>
{
    public static string GroupFor(Guid eventId) => $"event:{eventId}";

    public Task JoinEvent(Guid eventId) => Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(eventId));

    public Task LeaveEvent(Guid eventId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(eventId));
}
