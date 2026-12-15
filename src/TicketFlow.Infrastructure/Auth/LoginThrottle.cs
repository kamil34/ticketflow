using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Users;
using TicketFlow.Infrastructure.Persistence;

namespace TicketFlow.Infrastructure.Auth;

public sealed class LoginThrottleOptions
{
    public const string SectionName = "LoginThrottle";

    /// <summary>Retention deletes older rows, so no window may be longer.</summary>
    public static readonly TimeSpan MaxWindow = TimeSpan.FromDays(1);

    /// <summary>Failed attempts per account within <see cref="Window"/>; the next one is refused without checking the password.</summary>
    public int MaxFailures { get; set; } = 10;

    /// <summary>Counted from the first failure and not extended by attempts made while blocked.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>Keyed by a hash of the e-mail: people also type passwords and other people's addresses into that field.</summary>
internal sealed class LoginAttempts
{
    public required string EmailHash { get; init; }
    public int Failures { get; init; }
    public DateTimeOffset WindowStartedAt { get; init; }
}

internal sealed class LoginAttemptsConfiguration : IEntityTypeConfiguration<LoginAttempts>
{
    public void Configure(EntityTypeBuilder<LoginAttempts> builder)
    {
        builder.ToTable("login_attempts");
        builder.HasKey(a => a.EmailHash);
        builder.Property(a => a.EmailHash).HasMaxLength(64);
        builder.HasIndex(a => a.WindowStartedAt); // retention
    }
}

/// <summary>In PostgreSQL, so every API replica counts together and a restart forgets nothing.</summary>
internal sealed class LoginThrottle(
    TicketFlowDbContext db,
    IOptions<LoginThrottleOptions> options,
    TimeProvider clock,
    ILogger<LoginThrottle> logger) : ILoginThrottle
{
    public async Task<TimeSpan?> BeginAttemptAsync(string email, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var cutoff = now - settings.Window;
        var hash = Hash(email);

        // One atomic statement: of any number of parallel attempts each gets its own number.
        var row = (await db.Database.SqlQuery<AttemptRow>($"""
            INSERT INTO login_attempts AS a ("EmailHash", "Failures", "WindowStartedAt") VALUES ({hash}, 1, {now})
            ON CONFLICT ("EmailHash") DO UPDATE SET
                "Failures" = CASE WHEN a."WindowStartedAt" <= {cutoff} THEN 1 ELSE a."Failures" + 1 END,
                "WindowStartedAt" = CASE WHEN a."WindowStartedAt" <= {cutoff} THEN {now} ELSE a."WindowStartedAt" END
            RETURNING "Failures", "WindowStartedAt"
            """).ToListAsync(cancellationToken)).Single();
        if (row.Failures <= settings.MaxFailures)
        {
            return null;
        }

        if (row.Failures == settings.MaxFailures + 1) // once per window
        {
            logger.LogWarning("Sign-in blocked after {Failures} failed attempts for one account, e-mail hash {EmailHash}", settings.MaxFailures, hash);
        }

        var left = row.WindowStartedAt + settings.Window - now;
        return left > TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1);
    }

    public Task ClearAsync(string email, CancellationToken cancellationToken)
    {
        var hash = Hash(email);
        return db.Set<LoginAttempts>().Where(a => a.EmailHash == hash).ExecuteDeleteAsync(cancellationToken);
    }

    private static string Hash(string email) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(User.NormalizeEmail(email))));

    private sealed record AttemptRow(int Failures, DateTimeOffset WindowStartedAt);
}
