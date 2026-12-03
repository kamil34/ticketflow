using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketFlow.Infrastructure.Persistence;

namespace TicketFlow.Infrastructure.Idempotency;

/// <summary>A request made with an Idempotency-Key: in progress until <see cref="CompletedAt"/>, then the stored response.</summary>
internal sealed class IdempotencyRecord
{
    public const int KeyMaxLength = 100;

    public Guid UserId { get; init; }
    public required string Key { get; init; }
    public required string RequestHash { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int? StatusCode { get; set; }
    public string? ContentType { get; set; }
    public string? Location { get; set; }
    public byte[]? Body { get; set; }
}

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("idempotency_keys");
        builder.HasKey(r => new { r.UserId, r.Key }); // a key is per user: two users may pick the same one
        builder.Property(r => r.Key).HasMaxLength(IdempotencyRecord.KeyMaxLength);
        builder.Property(r => r.RequestHash).HasMaxLength(64);
        builder.Property(r => r.ContentType).HasMaxLength(128);
        builder.Property(r => r.Location).HasMaxLength(500);
        builder.HasIndex(r => r.CreatedAt); // retention
    }
}

public enum IdempotencyClaim
{
    /// <summary>First request with this key: go ahead, then <see cref="IdempotencyStore.CompleteAsync"/>.</summary>
    Claimed,

    /// <summary>Same key and same request, already answered: replay the stored response.</summary>
    Completed,

    /// <summary>Same key and same request, still being handled by another call.</summary>
    InProgress,

    /// <summary>Same key, different request: a client bug, refused.</summary>
    Mismatch,
}

public sealed record StoredResponse(int StatusCode, string? ContentType, string? Location, byte[] Body);

/// <summary>Idempotency-Key bookkeeping in PostgreSQL. The primary key makes claiming a key atomic.</summary>
public sealed class IdempotencyStore(TicketFlowDbContext db, TimeProvider clock)
{
    public const int KeyMaxLength = IdempotencyRecord.KeyMaxLength;
    public static readonly TimeSpan KeyLifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// A claim older than this without a response was abandoned (the process died mid-request): the next request
    /// with the same key may take it over instead of getting "in progress" until the key expires.
    /// </summary>
    public static readonly TimeSpan AbandonedAfter = TimeSpan.FromMinutes(2);

    public async Task<(IdempotencyClaim Claim, StoredResponse? Response)> ClaimAsync(
        Guid userId, string key, string requestHash, CancellationToken cancellationToken)
    {
        // INSERT ... ON CONFLICT DO NOTHING: exactly one of two parallel requests with the same key inserts the row.
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO idempotency_keys ("UserId", "Key", "RequestHash", "CreatedAt")
            VALUES ({userId}, {key}, {requestHash}, {clock.GetUtcNow()})
            ON CONFLICT ("UserId", "Key") DO NOTHING
            """, cancellationToken);
        if (inserted == 1)
        {
            return (IdempotencyClaim.Claimed, null);
        }

        var now = clock.GetUtcNow();
        var takenOver = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE idempotency_keys SET "CreatedAt" = {now}
            WHERE "UserId" = {userId} AND "Key" = {key} AND "RequestHash" = {requestHash}
              AND "CompletedAt" IS NULL AND "CreatedAt" < {now - AbandonedAfter}
            """, cancellationToken);
        if (takenOver == 1)
        {
            return (IdempotencyClaim.Claimed, null);
        }

        var existing = await db.Set<IdempotencyRecord>().AsNoTracking()
            .SingleAsync(r => r.UserId == userId && r.Key == key, cancellationToken);
        if (existing.RequestHash != requestHash)
        {
            return (IdempotencyClaim.Mismatch, null);
        }

        return existing.CompletedAt is null
            ? (IdempotencyClaim.InProgress, null)
            : (IdempotencyClaim.Completed, new StoredResponse(existing.StatusCode!.Value, existing.ContentType, existing.Location, existing.Body ?? []));
    }

    public Task CompleteAsync(Guid userId, string key, StoredResponse response, CancellationToken cancellationToken) =>
        db.Set<IdempotencyRecord>()
            .Where(r => r.UserId == userId && r.Key == key)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.CompletedAt, clock.GetUtcNow())
                .SetProperty(r => r.StatusCode, response.StatusCode)
                .SetProperty(r => r.ContentType, response.ContentType)
                .SetProperty(r => r.Location, response.Location)
                .SetProperty(r => r.Body, response.Body), cancellationToken);

    /// <summary>Forget a claimed key (server error): the client may retry with the same key.</summary>
    public Task ReleaseAsync(Guid userId, string key, CancellationToken cancellationToken) =>
        db.Set<IdempotencyRecord>().Where(r => r.UserId == userId && r.Key == key).ExecuteDeleteAsync(cancellationToken);
}
