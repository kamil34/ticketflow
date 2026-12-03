using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Users;

/// <summary>
/// One-time password reset token. Only its SHA-256 hash is stored: the raw token exists only in the e-mail, so a
/// database leak doesn't let anyone reset passwords.
/// </summary>
public sealed class PasswordResetToken : Entity
{
    public const int TokenHashLength = 64; // SHA-256 as lowercase hex
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private PasswordResetToken(Guid id, Guid userId, string tokenHash, DateTimeOffset createdAt) : base(id)
    {
        UserId = userId;
        TokenHash = tokenHash;
        CreatedAt = createdAt;
        ExpiresAt = createdAt + Lifetime;
    }

    private PasswordResetToken() { }

    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? UsedAt { get; private set; }

    public static PasswordResetToken Issue(Guid userId, string tokenHash, DateTimeOffset now) =>
        new(Guid.CreateVersion7(), userId, tokenHash, now);
}

public static class PasswordResetErrors
{
    /// <summary>One message for unknown, used and expired tokens - nothing to learn by guessing.</summary>
    public static readonly Error InvalidToken = Error.Validation(
        "PasswordReset.InvalidToken", "This reset link is invalid or has expired. Please ask for a new one.");
}
