using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketFlow.Application.Audit;
using TicketFlow.Application.Common;
using TicketFlow.Application.Events;
using TicketFlow.Domain.Audit;
using TicketFlow.Infrastructure.Outbox;
using TicketFlow.Infrastructure.Persistence;
using static TicketFlow.IntegrationTests.TestHelpers;

namespace TicketFlow.IntegrationTests;

public class AuditLogTests(ApiFactory factory)
{
    [Fact]
    public async Task CreateEditAndCancel_AreRecordedWithTheAdmin()
    {
        var map = await CreateEventAsync(factory);
        using var admin = await factory.CreateAdminClientAsync();
        (await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest("New title", map.Venue, map.StartsAt), ApiFactory.Json, Ct))
            .EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/events/{map.Id}/cancel", new CancelEventRequest("Flooded hall"), Ct)).EnsureSuccessStatusCode();

        var entries = await EntriesOfAsync(map.Id);

        Assert.Equal([AuditActions.EventCreated, AuditActions.EventUpdated, AuditActions.EventCancelled], entries.Select(e => e.Action));
        Assert.Contains("10 seats", entries[0].Details, StringComparison.Ordinal);
        Assert.Equal($"title: {map.Title} -> New title", entries[1].Details);
        Assert.Equal("New title: Flooded hall", entries[2].Details);

        var log = await admin.GetFromJsonAsync<PagedResult<AuditEntryDto>>($"/api/admin/audit?action={AuditActions.EventCancelled}&pageSize=100", ApiFactory.Json, Ct);
        var shown = Assert.Single(log!.Items, e => e.SubjectId == map.Id);
        Assert.Equal(DbSeeder.AdminEmail, shown.ActorEmail);
        Assert.All(log.Items, e => Assert.Equal(AuditActions.EventCancelled, e.Action));
        Assert.Equal(log.Items.OrderByDescending(e => e.OccurredAt).Select(e => e.Id), log.Items.Select(e => e.Id));
    }

    [Fact]
    public async Task UnchangedAndRefusedEdits_LeaveNoEntry()
    {
        var map = await CreateEventAsync(factory);
        using var admin = await factory.CreateAdminClientAsync();

        var unchanged = await admin.PutAsJsonAsync($"/api/events/{map.Id}", new UpdateEventRequest(map.Title, map.Venue, map.StartsAt), ApiFactory.Json, Ct);
        var stale = await admin.PutAsJsonAsync(
            $"/api/events/{map.Id}", new UpdateEventRequest("Stale", map.Venue, map.StartsAt, map.Version + 1), ApiFactory.Json, Ct);

        Assert.Equal(HttpStatusCode.NoContent, unchanged.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal([AuditActions.EventCreated], (await EntriesOfAsync(map.Id)).Select(e => e.Action));
    }

    [Fact]
    public async Task SignIn_IsRecordedForStaffButNotForCustomers()
    {
        var email = $"user-{Guid.NewGuid():N}@test.local";
        using (await factory.CreateAuthenticatedClientAsync(email))
        using (await factory.CreateAuthenticatedClientAsync(email)) // registers, then signs in
        using (await factory.CreateAuthenticatedClientAsync(DbSeeder.StaffEmail, DbSeeder.StaffPassword))
        {
            var actors = await factory.WithDbAsync(db => db.AuditEntries
                .Where(e => e.Action == AuditActions.SignedIn)
                .Join(db.Users, e => e.ActorId, u => u.Id, (e, u) => u.Email)
                .Distinct().ToListAsync(Ct));

            Assert.Contains(DbSeeder.StaffEmail, actors);
            Assert.DoesNotContain(email, actors);
        }
    }

    [Fact]
    public async Task Log_IsForAdminsOnly()
    {
        using var anonymous = factory.CreateClient();
        using var customer = await factory.CreateAuthenticatedClientAsync();
        using var staff = await factory.CreateAuthenticatedClientAsync(DbSeeder.StaffEmail, DbSeeder.StaffPassword);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/audit", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/admin/audit", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/admin/audit", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    public async Task Log_ValidatesPaging(string query)
    {
        using var admin = await factory.CreateAdminClientAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/admin/audit?{query}", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("UPDATE audit_entries SET \"Details\" = 'x'")]
    [InlineData("DELETE FROM audit_entries")]
    [InlineData("TRUNCATE audit_entries")]
    public async Task Entries_CannotBeChangedOrDeleted(string sql)
    {
        await CreateEventAsync(factory);

        // The app's account has no right to do it, and the trigger stops even the owner.
        var asApp = await Assert.ThrowsAsync<PostgresException>(() => AppAccount.ExecuteAsync(factory.AppConnectionString, sql));
        var asOwner = await Assert.ThrowsAsync<PostgresException>(() => AppAccount.ExecuteAsync(factory.OwnerConnectionString, sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, asApp.SqlState);
        Assert.Contains("append-only", asOwner.MessageText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UPDATE audit_entries SET \"IpAddress\" = NULL WHERE \"Id\" = '{0}'")] // too young
    [InlineData("UPDATE audit_entries SET \"IpAddress\" = '10.6.6.6' WHERE \"Id\" = '{1}'")] // replaced, not cleared
    [InlineData("UPDATE audit_entries SET \"IpAddress\" = NULL, \"Details\" = 'x' WHERE \"Id\" = '{1}'")] // together with something else
    public async Task OnlyTheIpOfAnOldEntry_CanBeCleared_AndNothingElse(string sql)
    {
        var (recent, old) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AddEntryAsync(recent, DateTimeOffset.UtcNow.AddDays(-89));
        await AddEntryAsync(old, DateTimeOffset.UtcNow.AddDays(-91));

        var asOwner = await Assert.ThrowsAsync<PostgresException>(() =>
            AppAccount.ExecuteAsync(factory.OwnerConnectionString, string.Format(System.Globalization.CultureInfo.InvariantCulture, sql, recent, old)));
        await AppAccount.ExecuteAsync(factory.AppConnectionString, $"UPDATE audit_entries SET \"IpAddress\" = NULL WHERE \"Id\" = '{old}'");

        Assert.Contains("append-only", asOwner.MessageText, StringComparison.Ordinal);
        Assert.Null(await IpOfAsync(old));
        Assert.Equal("10.0.0.1", await IpOfAsync(recent));
    }

    [Fact]
    public async Task Retention_ClearsTheIpOfOldEntries_AndKeepsTheEntries()
    {
        var (recent, old) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AddEntryAsync(recent, DateTimeOffset.UtcNow.AddDays(-80));
        await AddEntryAsync(old, DateTimeOffset.UtcNow.AddDays(-100));

        await factory.WithDbAsync(db => new MessageRetention(db, TimeProvider.System).PurgeAsync(new RetentionOptions { BatchSize = 1 }, Ct));

        Assert.Null(await IpOfAsync(old));
        Assert.Equal("10.0.0.1", await IpOfAsync(recent));
        Assert.Equal(2, await factory.WithDbAsync(db => db.AuditEntries.CountAsync(e => e.Id == old || e.Id == recent, Ct)));
    }

    private Task<int> AddEntryAsync(Guid id, DateTimeOffset occurredAt) => AppAccount.ExecuteAsync(factory.AppConnectionString, string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"INSERT INTO audit_entries (\"Id\", \"ActorId\", \"Action\", \"Details\", \"IpAddress\", \"OccurredAt\") VALUES ('{id}', '{Guid.NewGuid()}', 'test', 'retention', '10.0.0.1', '{occurredAt:O}')"));

    private Task<string?> IpOfAsync(Guid id) =>
        factory.WithDbAsync(db => db.AuditEntries.Where(e => e.Id == id).Select(e => e.IpAddress).SingleAsync(Ct));

    private Task<List<AuditEntry>> EntriesOfAsync(Guid eventId) =>
        factory.WithDbAsync(db => db.AuditEntries.AsNoTracking().Where(e => e.SubjectId == eventId).OrderBy(e => e.OccurredAt).ToListAsync(Ct));
}
