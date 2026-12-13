using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using TicketFlow.Api.Realtime;

namespace TicketFlow.IntegrationTests;

public class EventsHubLimitTests
{
    [Fact]
    public async Task AConnection_CanWatchALimitedNumberOfEvents_AndLeavingFreesASlot()
    {
        var groups = new CountingGroups();
        var hub = new EventsHub { Context = new FakeContext(), Groups = groups };
        var events = Enumerable.Range(0, EventsHub.MaxEventsPerConnection).Select(_ => Guid.NewGuid()).ToList();

        foreach (var id in events)
        {
            await hub.JoinEvent(id);
        }

        await hub.JoinEvent(events[0]); // re-joining one already watched is fine
        await Assert.ThrowsAsync<HubException>(() => hub.JoinEvent(Guid.NewGuid()));
        await hub.LeaveEvent(events[0]);
        await hub.JoinEvent(Guid.NewGuid());

        Assert.Equal(EventsHub.MaxEventsPerConnection + 2, groups.Added);
    }

    private sealed class CountingGroups : IGroupManager
    {
        public int Added { get; private set; }

        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Added++;
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeContext : HubCallerContext
    {
        public override string ConnectionId => "c1";
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort()
        {
        }
    }
}
