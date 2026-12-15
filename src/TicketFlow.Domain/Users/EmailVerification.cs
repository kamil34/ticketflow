using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Domain.Users;

/// <summary>The newest confirmation link of an account, at most one. Only the token's SHA-256 hash is stored.</summary>
public sealed class EmailVerification
{
    public const int TokenHashLength = 64; // SHA-256 as lowercase hex
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private EmailVerification() { }

    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = null!;
    public DateTimeOffset ExpiresAt { get; private set; }

    public static EmailVerification Issue(Guid userId, string tokenHash, DateTimeOffset now) =>
        new() { UserId = userId, TokenHash = tokenHash, ExpiresAt = now + Lifetime };
}

public static class EmailVerificationErrors
{
    /// <summary>One message for unknown, expired and replaced links, and for a link of another account.</summary>
    public static readonly Error InvalidToken = Error.Validation(
        "EmailVerification.InvalidToken", "This link is invalid, has expired or belongs to another account. Please ask for a new one.");
}
