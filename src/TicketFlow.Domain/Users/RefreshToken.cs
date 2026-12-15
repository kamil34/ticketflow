using System.Text;
using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Users;

/// <summary>
/// One link in a refresh token chain. Every login starts a new family; every refresh revokes the presented
/// token and issues its successor in the same family. Only a SHA-256 hash of the token is stored, so a database
/// leak does not hand out usable sessions. <see cref="Version"/> maps to PostgreSQL's xmin and makes rotation
/// optimistic-concurrency safe: two parallel refreshes of the same token cannot both succeed.
/// </summary>
public sealed class RefreshToken : Entity
{
    public const int TokenHashLength = 64; // SHA-256 as lowercase hex
    public const int IpAddressMaxLength = 45; // IPv6 text form
    public const int UserAgentMaxLength = 256;

    private RefreshToken(Guid id, Guid userId, string tokenHash, Guid familyId, DateTimeOffset createdAt, DateTimeOffset expiresAt, string? createdByIp, string? userAgent)
        : base(id)
    {
        UserId = userId;
        TokenHash = tokenHash;
        FamilyId = familyId;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        CreatedByIp = Truncate(createdByIp);
        UserAgent = Clean(userAgent);
    }

    private RefreshToken() { }

    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = null!;
    public Guid FamilyId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public Guid? ReplacedByTokenId { get; private set; }
    public string? CreatedByIp { get; private set; }

    /// <summary>What the browser called itself, to help the owner recognise a session. Never used for a decision.</summary>
    public string? UserAgent { get; private set; }

    public uint Version { get; private set; }

    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && !IsExpired(now);

    /// <summary>Starts a new token family (login / register).</summary>
    public static RefreshToken Issue(Guid userId, string tokenHash, DateTimeOffset now, TimeSpan lifetime, string? createdByIp, string? userAgent) =>
        new(Guid.CreateVersion7(), userId, tokenHash, Guid.CreateVersion7(), now, now.Add(lifetime), createdByIp, userAgent);

    /// <summary>
    /// Revokes this token and returns its successor in the same family. The successor never outlives
    /// <paramref name="sessionEndsAt"/>, so a session can't be renewed forever.
    /// </summary>
    public RefreshToken Rotate(string newTokenHash, DateTimeOffset now, TimeSpan lifetime, DateTimeOffset sessionEndsAt, string? createdByIp, string? userAgent)
    {
        if (!IsActive(now))
        {
            throw new InvalidOperationException("Only an active refresh token can be rotated.");
        }

        if (sessionEndsAt <= now)
        {
            throw new InvalidOperationException("The session has reached its maximum age.");
        }

        var expiresAt = now.Add(lifetime) < sessionEndsAt ? now.Add(lifetime) : sessionEndsAt;
        var successor = new RefreshToken(Guid.CreateVersion7(), UserId, newTokenHash, FamilyId, now, expiresAt, createdByIp, userAgent);
        RevokedAt = now;
        ReplacedByTokenId = successor.Id;
        return successor;
    }

    /// <summary>
    /// True when this token was rotated only moments ago - the typical footprint of two browser tabs refreshing
    /// with the same cookie at once, as opposed to a stolen token replayed later.
    /// </summary>
    public bool WasRotatedWithin(TimeSpan gracePeriod, DateTimeOffset now) =>
        ReplacedByTokenId is not null && RevokedAt is { } revokedAt && now - revokedAt <= gracePeriod;

    private static string? Truncate(string? ip) => ip is { Length: > IpAddressMaxLength } ? ip[..IpAddressMaxLength] : ip;

    /// <summary>The header is whatever the client sends: no control characters, only valid Unicode (PostgreSQL refuses the rest), cut to fit.</summary>
    public static string? CleanUserAgent(string? userAgent) => Clean(userAgent);

    private static string? Clean(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var rune in userAgent.EnumerateRunes())
        {
            if (text.Length + rune.Utf16SequenceLength > UserAgentMaxLength)
            {
                break;
            }

            if (!Rune.IsControl(rune))
            {
                text.Append(rune.ToString());
            }
        }

        return text.ToString();
    }
}

public static class RefreshTokenErrors
{
    /// <summary>Unknown, already ended and someone else's: one answer.</summary>
    public static readonly Error SessionNotFound = Error.NotFound("Auth.SessionNotFound", "This session has already ended.");

    // One deliberately vague error for unknown, expired, revoked and reused tokens.
    public static readonly Error Invalid = Error.Unauthorized("Auth.InvalidRefreshToken", "The session has expired. Please sign in again.");
}
