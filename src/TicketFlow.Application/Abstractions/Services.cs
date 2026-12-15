using TicketFlow.Domain.Users;

namespace TicketFlow.Application.Abstractions;

public interface ICurrentUser
{
    Guid UserId { get; }
    bool IsAdmin { get; }
}

public interface IPasswordHasher
{
    string Hash(User user, string password);
    /// <summary>Pass null for an unknown user: a dummy hash is still verified so response time does not reveal whether the account exists.</summary>
    bool Verify(User? user, string password);
}

public interface ITokenService
{
    AccessToken CreateToken(User user);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

/// <summary>Facts about the calling client that are not part of the request body.</summary>
public interface IClientContext
{
    /// <summary>Client IP (already resolved from X-Forwarded-For by the API), null outside an HTTP request.</summary>
    string? IpAddress { get; }

    /// <summary>The User-Agent header as sent, null when missing.</summary>
    string? UserAgent { get; }
}

/// <summary>
/// Limits guesses of one account's password, whatever addresses they come from (the rate limiter only counts per address).
/// Works the same for e-mails without an account, so it doesn't tell which ones exist.
/// </summary>
public interface ILoginThrottle
{
    /// <summary>
    /// Counts the attempt before the password is checked, so parallel guesses can't all slip under the limit.
    /// Null: go ahead. Otherwise how long sign-in stays blocked.
    /// </summary>
    Task<TimeSpan?> BeginAttemptAsync(string email, CancellationToken cancellationToken);

    /// <summary>The right password was given (or a new one set): forget the failures.</summary>
    Task ClearAsync(string email, CancellationToken cancellationToken);
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken);
}

/// <summary>
/// Issues and verifies the tamper-proof payload encoded in a ticket's QR code.
/// Verification is offline (no database hit), so forged codes are rejected before any lookup.
/// </summary>
public interface ITicketTokenService
{
    string CreateToken(Guid ticketId, Guid eventId);

    bool TryValidate(string? token, out TicketTokenClaims claims);
}

public readonly record struct TicketTokenClaims(Guid TicketId, Guid EventId);
