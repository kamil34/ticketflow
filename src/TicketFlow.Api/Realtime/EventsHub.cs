using Microsoft.AspNetCore.SignalR;

namespace TicketFlow.Api.Realtime;

/// <summary>Strongly typed client contract - method names are checked at compile time.</summary>
public interface IEventsClient
{
    Task SeatsChanged(SeatsChangedNotification notification);
    Task ReservationChanged(ReservationChangedNotification notification);
    Task WaitlistOfferReceived(WaitlistOfferNotification notification);
    Task EventCancelled(EventCancelledNotification notification);
}

/// <summary>Sent to everyone watching the event's seat map.</summary>
public sealed record EventCancelledNotification(Guid EventId, string Reason);

public sealed record SeatsChangedNotification(Guid EventId, IReadOnlyList<Guid> SeatIds, string Status);

public sealed record ReservationChangedNotification(Guid ReservationId, string Status, int? TicketCount = null);

/// <summary>Sent to the waitlisted user only: seats are now held for them in <see cref="ReservationId"/>.</summary>
public sealed record WaitlistOfferNotification(Guid EventId, Guid ReservationId, int SeatCount, DateTimeOffset ExpiresAt);

/// <summary>
/// WebSocket hub. Anonymous clients may watch a seat map; authenticated users additionally receive
/// notifications about their own reservations (addressed via Clients.User).
/// </summary>
public sealed class EventsHub : Hub<IEventsClient>
{
    public static string GroupFor(Guid eventId) => $"event:{eventId}";

    /// <summary>A page watches one seat map; a handful covers tabs switching events. Anonymous clients may connect, so cap it.</summary>
    public const int MaxEventsPerConnection = 10;

    public async Task JoinEvent(Guid eventId)
    {
        var joined = JoinedEvents();
        if (!joined.Contains(eventId) && joined.Count >= MaxEventsPerConnection)
        {
            throw new HubException($"A connection can watch at most {MaxEventsPerConnection} events.");
        }

        joined.Add(eventId);
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(eventId));
    }

    public async Task LeaveEvent(Guid eventId)
    {
        JoinedEvents().Remove(eventId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(eventId));
    }

    private HashSet<Guid> JoinedEvents() =>
        Context.Items.TryGetValue(nameof(JoinedEvents), out var value) && value is HashSet<Guid> set
            ? set
            : (HashSet<Guid>)(Context.Items[nameof(JoinedEvents)] = new HashSet<Guid>());
}
