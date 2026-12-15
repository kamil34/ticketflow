using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TicketFlow.Domain.Users;
using TicketFlow.Infrastructure.Messaging;
using TicketFlow.Infrastructure.Outbox;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

/// <summary>Outbox plumbing that runs in the worker: LISTEN/NOTIFY wake-ups and the retention job.</summary>
public class OutboxMaintenanceTests(ApiFactory factory)
{
    [Fact]
    public async Task CommittedOutboxRow_WakesTheRelayThroughListenNotify()
    {
        using var signal = new OutboxSignal();
        using var listener = new OutboxNotificationListener(
            factory.Services.GetRequiredService<IConfiguration>(), signal, Options.Create(new OutboxOptions()),
            NullLogger<OutboxNotificationListener>.Instance);
        await listener.StartAsync(Ct);
        try
        {
            // The listener wakes the relay once right after it connected (rows committed while nobody listened).
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), Ct), "listener connected");

            await factory.WithDbAsync(db =>
            {
                db.OutboxMessages.Add(NewMessage(Guid.CreateVersion7(), processedAt: null));
                return db.SaveChangesAsync(Ct);
            });

            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10), Ct), "NOTIFY from the outbox trigger");
        }
        finally
        {
            await listener.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Retention_DeletesOnlyOldRelayedOutboxRows_AndOldInboxRows()
    {
        var now = DateTimeOffset.UtcNow;
        Guid oldRelayed1 = Guid.CreateVersion7(), oldRelayed2 = Guid.CreateVersion7(), recentRelayed = Guid.CreateVersion7(),
            oldGaveUp = Guid.CreateVersion7(), oldInbox = Guid.CreateVersion7(), recentInbox = Guid.CreateVersion7();

        await factory.WithDbAsync(db =>
        {
            db.OutboxMessages.AddRange(
                NewMessage(oldRelayed1, now.AddDays(-10)),
                NewMessage(oldRelayed2, now.AddDays(-8)),
                NewMessage(recentRelayed, now.AddDays(-1)),
                NewMessage(oldGaveUp, processedAt: null, occurredAt: now.AddDays(-20), attempts: 10)); // needs manual action - kept
            db.ProcessedMessages.AddRange(
                new ProcessedMessage { MessageId = oldInbox, Consumer = "test", ProcessedAt = now.AddDays(-40) },
                new ProcessedMessage { MessageId = recentInbox, Consumer = "test", ProcessedAt = now.AddDays(-2) });
            return db.SaveChangesAsync(Ct);
        });

        var (outbox, inbox, _) = await factory.WithDbAsync(db =>
            new MessageRetention(db, TimeProvider.System).PurgeAsync(new RetentionOptions { BatchSize = 1 }, Ct)); // BatchSize 1: several rounds

        Assert.True(outbox >= 2);
        Assert.True(inbox >= 1);
        var (outboxLeft, inboxLeft) = await factory.WithDbAsync(async db => (
            await db.OutboxMessages.Where(m => new[] { oldRelayed1, oldRelayed2, recentRelayed, oldGaveUp }.Contains(m.Id)).Select(m => m.Id).ToListAsync(Ct),
            await db.ProcessedMessages.Where(m => m.MessageId == oldInbox || m.MessageId == recentInbox).Select(m => m.MessageId).ToListAsync(Ct)));
        Assert.Equivalent(new[] { recentRelayed, oldGaveUp }, outboxLeft);
        Assert.Equal([recentInbox], inboxLeft);
    }

    [Fact]
    public async Task Retention_DeletesSessionsThatEndedLongAgo_ButKeepsEveryTokenOfALiveOne()
    {
        var now = DateTimeOffset.UtcNow;
        var user = User.Create($"retention-{Guid.NewGuid():N}@test.local", "Retention", UserRole.Customer, now);
        var lifetime = TimeSpan.FromDays(7);

        RefreshToken Issue(int daysAgo) =>
            RefreshToken.Issue(user.Id, Guid.NewGuid().ToString("N"), now.AddDays(-daysAgo), lifetime, null, null);
        RefreshToken Rotate(RefreshToken token, int daysAgo) =>
            token.Rotate(Guid.NewGuid().ToString("N"), now.AddDays(-daysAgo), lifetime, now.AddDays(1), null, null);

        var ended = Issue(daysAgo: 50);
        var endedSuccessor = Rotate(ended, daysAgo: 45); // expired 38 days ago
        var recentlyEnded = Issue(daysAgo: 20);
        var first = Issue(daysAgo: 48); // expired 41 days ago, but its family lives
        var second = Rotate(first, daysAgo: 43);
        var live = Rotate(second, daysAgo: 37); // expired 30 days ago less an hour: still kept

        await factory.WithDbAsync(db =>
        {
            db.Users.Add(user);
            db.RefreshTokens.AddRange(ended, endedSuccessor, recentlyEnded, first, second, live);
            return db.SaveChangesAsync(Ct);
        });

        var (_, _, deleted) = await factory.WithDbAsync(db => new MessageRetention(db, TimeProvider.System)
            .PurgeAsync(new RetentionOptions { BatchSize = 1, SessionRetention = TimeSpan.FromDays(30).Add(TimeSpan.FromHours(1)) }, Ct));

        Assert.Equal(2, deleted);
        var left = await factory.WithDbAsync(db => db.RefreshTokens.Where(t => t.UserId == user.Id).Select(t => t.Id).ToListAsync(Ct));
        Assert.Equivalent(new[] { recentlyEnded.Id, first.Id, second.Id, live.Id }, left, strict: true);
    }

    private static OutboxMessage NewMessage(Guid id, DateTimeOffset? processedAt, DateTimeOffset? occurredAt = null, int attempts = 0) => new()
    {
        Id = id,
        RoutingKey = "test.retention",
        Payload = "{}",
        OccurredAt = occurredAt ?? processedAt ?? DateTimeOffset.UtcNow,
        ProcessedAt = processedAt,
        Attempts = attempts,
    };
}
