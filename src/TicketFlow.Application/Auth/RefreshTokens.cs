using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Auth;

public sealed class RefreshTokenOptions
{
    public const string SectionName = "RefreshTokens";

    /// <summary>Lifetime of a single refresh token. Every rotation issues a new one, so an active user stays signed in.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// How long a session may live from sign-in, however often it is refreshed. Without it a stolen token that the
    /// owner never uses again could be renewed forever.
    /// </summary>
    public TimeSpan MaxSessionAge { get; set; } = TimeSpan.FromDays(30);

    /// <summary>
    /// A token rotated less than this long ago is treated as a concurrent refresh (two tabs, one cookie)
    /// instead of a replay: the caller gets an access token but no new refresh token, and the family survives.
    /// </summary>
    public TimeSpan ReuseGracePeriod { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// 256 bits from the CSPRNG. A fast unsalted SHA-256 is the right hash here (unlike for passwords):
/// the input has full entropy, so there is nothing to brute-force, and the lookup must be deterministic.
/// </summary>
internal static class RefreshTokenSecret
{
    public static string Generate() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

internal static class RefreshTokenQueries
{
    public static Task<bool> IsFamilyActiveAsync(this IAppDbContext db, Guid familyId, DateTimeOffset now, CancellationToken ct) =>
        db.RefreshTokens.AnyAsync(t => t.FamilyId == familyId && t.RevokedAt == null && t.ExpiresAt > now, ct);

    public static Task<int> RevokeFamilyAsync(this IAppDbContext db, Guid familyId, DateTimeOffset now, CancellationToken ct) =>
        db.RefreshTokens.Where(t => t.FamilyId == familyId).RevokeAllAsync(now, ct);

    /// <summary>
    /// Revokes every token of <paramref name="tokens"/> that isn't yet. One UPDATE is not enough: when it waits for a
    /// rotation in progress, it doesn't see the successor that rotation inserts, and the session would survive.
    /// The next statement sees it, so this repeats until nothing is left.
    /// </summary>
    public static async Task<int> RevokeAllAsync(this IQueryable<RefreshToken> tokens, DateTimeOffset now, CancellationToken ct)
    {
        var active = tokens.Where(t => t.RevokedAt == null);
        var revoked = 0;
        do
        {
            revoked += await active.ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        }
        while (await active.AnyAsync(ct));

        return revoked;
    }

    /// <summary>The session family of this browser's refresh cookie - only when it belongs to the user.</summary>
    public static async Task<Guid> FamilyOfAsync(this IAppDbContext db, string? refreshToken, Guid userId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return Guid.Empty;
        }

        var hash = RefreshTokenSecret.Hash(refreshToken);
        return await db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.UserId == userId)
            .Select(t => t.FamilyId)
            .SingleOrDefaultAsync(ct);
    }
}

// ---------- Refresh (rotation + reuse detection) ----------

public sealed record RefreshSessionCommand(string? RefreshToken);

internal sealed class RefreshSessionCommandHandler(
    IAppDbContext db,
    ITokenService tokenService,
    IClientContext client,
    IOptions<RefreshTokenOptions> options,
    TimeProvider clock,
    ILogger<RefreshSessionCommandHandler> logger) : ICommandHandler<RefreshSessionCommand, AuthSession>
{
    public async Task<Result<AuthSession>> Handle(RefreshSessionCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            return RefreshTokenErrors.Invalid;
        }

        var now = clock.GetUtcNow();
        var hash = RefreshTokenSecret.Hash(command.RefreshToken);
        var current = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (current is null || current.IsExpired(now))
        {
            return RefreshTokenErrors.Invalid;
        }

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == current.UserId && u.DeletedAt == null, cancellationToken);
        if (user is null)
        {
            return RefreshTokenErrors.Invalid;
        }

        if (current.RevokedAt is not null)
        {
            return await HandleRevokedTokenAsync(current, user, now, cancellationToken);
        }

        // The first token of the family was issued at sign-in; a family is only deleted as a whole.
        var signedInAt = await db.RefreshTokens
            .Where(t => t.FamilyId == current.FamilyId)
            .MinAsync(t => t.CreatedAt, cancellationToken);
        var sessionEndsAt = signedInAt + options.Value.MaxSessionAge;
        if (sessionEndsAt <= now)
        {
            return RefreshTokenErrors.Invalid; // issued before the limit existed, or the limit was lowered
        }

        var secret = RefreshTokenSecret.Generate();
        var successor = current.Rotate(RefreshTokenSecret.Hash(secret), now, options.Value.Lifetime, sessionEndsAt, client.IpAddress, client.UserAgent);
        db.RefreshTokens.Add(successor);

        try
        {
            // UPDATE ... WHERE id = @id AND xmin = @version - only one of two parallel rotations can match.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A parallel request (another tab) rotated this token between our read and write. Its response carries
            // the new cookie; this caller only needs an access token - unless the family was revoked meanwhile (logout).
            return await db.IsFamilyActiveAsync(current.FamilyId, now, cancellationToken)
                ? AuthSessionFactory.Create(user, tokenService, refreshToken: null)
                : RefreshTokenErrors.Invalid;
        }

        return AuthSessionFactory.Create(user, tokenService, new IssuedRefreshToken(secret, successor.ExpiresAt));
    }

    private async Task<Result<AuthSession>> HandleRevokedTokenAsync(RefreshToken token, User user, DateTimeOffset now, CancellationToken ct)
    {
        // Rotated a moment ago and the family is still alive: two tabs refreshed with the same cookie.
        if (token.WasRotatedWithin(options.Value.ReuseGracePeriod, now) && await db.IsFamilyActiveAsync(token.FamilyId, now, ct))
        {
            return AuthSessionFactory.Create(user, tokenService, refreshToken: null);
        }

        // An already rotated token came back: either the legitimate client or an attacker holds a stale copy,
        // and we cannot tell which. Kill the whole family so the thief's successor token dies as well.
        var revoked = await db.RevokeFamilyAsync(token.FamilyId, now, ct);
        if (token.ReplacedByTokenId is not null)
        {
            logger.LogWarning(
                "Refresh token reuse detected for user {UserId}, family {FamilyId}: revoked {Count} active token(s)",
                token.UserId, token.FamilyId, revoked);
        }

        return RefreshTokenErrors.Invalid;
    }
}

// ---------- Logout ----------

public sealed record LogoutCommand(string? RefreshToken);

/// <summary>Revokes the whole token family of the presented cookie. Idempotent; returns whether anything was revoked.</summary>
internal sealed class LogoutCommandHandler(IAppDbContext db, TimeProvider clock) : ICommandHandler<LogoutCommand, bool>
{
    public async Task<Result<bool>> Handle(LogoutCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            return false;
        }

        var hash = RefreshTokenSecret.Hash(command.RefreshToken);
        var familyId = await db.RefreshTokens
            .Where(t => t.TokenHash == hash)
            .Select(t => (Guid?)t.FamilyId)
            .SingleOrDefaultAsync(cancellationToken);

        return familyId is { } id && await db.RevokeFamilyAsync(id, clock.GetUtcNow(), cancellationToken) > 0;
    }
}
